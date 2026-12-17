"""Read the local T3 projection and Antigravity metadata without opening write connections."""
import json, os, sqlite3, sys, time, re, urllib.parse
from pathlib import Path
from datetime import datetime

def stamp(s):
    return int(datetime.fromisoformat(s.replace('Z','+00:00')).timestamp()*1000) if s else 0

def collect(root, now):
    env=(root/'environment-id').read_text(encoding='utf8').strip()
    if not re.fullmatch(r'[a-zA-Z0-9_-]{1,80}',env): raise ValueError('environment id')
    db=sqlite3.connect((root/'statev2.sqlite').as_uri()+'?mode=ro',uri=True,timeout=.25)
    db.row_factory=sqlite3.Row
    try:
        cols={r[1] for r in db.execute('PRAGMA table_info(orchestration_v2_projection_threads)')}
        tp='t.payload_json' if 'payload_json' in cols else "''"
        rows=db.execute(f"""
        SELECT t.thread_id,t.title,t.updated_at,{tp} thread_payload,coalesce(p.provider,t.default_provider) provider,
          p.payload_json, r.status, r.requested_at,r.completed_at,
          q.created_at waiting,q.kind, j.title project
        FROM orchestration_v2_projection_threads t
        LEFT JOIN projection_projects j ON j.project_id=t.project_id
        LEFT JOIN orchestration_v2_projection_provider_threads p ON p.provider_thread_id=t.active_provider_thread_id
        LEFT JOIN orchestration_v2_projection_runs r ON r.run_id=(
          SELECT run_id FROM orchestration_v2_projection_runs WHERE thread_id=t.thread_id ORDER BY ordinal DESC LIMIT 1)
        LEFT JOIN orchestration_v2_projection_runtime_requests q ON q.runtime_request_id=(
          SELECT runtime_request_id FROM orchestration_v2_projection_runtime_requests
          WHERE thread_id=t.thread_id AND resolved_at IS NULL AND status='pending'
          ORDER BY created_at LIMIT 1)
        WHERE t.archived_at IS NULL AND t.deleted_at IS NULL AND r.run_id IS NOT NULL
        ORDER BY q.created_at IS NULL, q.created_at, r.requested_at DESC LIMIT 150
        """).fetchall()
    finally: db.close()
    for row in rows:
        try:
            tdata=json.loads(row['thread_payload'] or '{}')
            lineage=tdata.get('lineage') or {}
            if lineage.get('parentThreadId') and lineage.get('relationshipToParent')!='fork': continue
            ts=stamp(row['waiting'] or row['completed_at'] or row['requested_at'])
            state=row['status']
            status='waiting' if row['waiting'] or state=='waiting' else ('running' if state in ('running','queued','starting','preparing') else 'done' if state=='completed' else 'stopped' if state in ('failed','interrupted','cancelled','rolled_back') else 'unknown')
            if now-ts > (86400000 if status in ('waiting','running') else 14400000): continue
            data=json.loads(row['payload_json'] or '{}')
            ref=data.get('nativeThreadRef') or {}
            driver=str(row['provider']).lower()
            provider={'codex':'Codex','antigravity':'Antigravity','claude':'Claude','claude-code':'Claude'}.get(driver,driver)
            native=ref.get('nativeId') if ref.get('strength')=='strong' else None
            usage=data.get('contextUsage') or {}
            label=''
            if usage.get('maxTokens') and usage.get('usedTokens') is not None:
                label='%d%% context'%round(100*usage['usedTokens']/usage['maxTokens'])
            reply=''
            if row['waiting'] or state=='waiting':
                reply='answer' if row['kind']=='user_input' else 'permission'
            yield dict(id='T3:'+row['thread_id'],provider='T3',project=row['project'] or 'T3',
                detail=row['title'],source=label,status=status,updated=ts,observed=ts,pid=0,
                native=provider+':'+native if native else '',environment=env,reply=reply,driver=provider)
        except (TypeError,ValueError,AttributeError): continue

def _uri_to_path(uri):
    try:
        p=urllib.parse.urlparse(uri)
        if p.scheme!='file': return ''
        out=urllib.parse.unquote(p.path)
        if len(out)>=3 and out[0]=='/' and out[2]==':': out=out[1:]
        return out.replace('/','\\').rstrip('\\')
    except Exception: return ''

def collect_ag(home):
    subagents=set()
    meta={}
    for name in ('antigravity','antigravity-ide','antigravity-cli'):
        db_path=home/'.gemini'/name/'conversation_summaries.db'
        if not db_path.exists(): continue
        try:
            db=sqlite3.connect(db_path.as_uri()+'?mode=ro',uri=True,timeout=.25)
            db.row_factory=sqlite3.Row
            try:
                try:
                    for r in db.execute('SELECT conversation_id FROM conversation_parents'):
                        if r[0]: subagents.add(r[0])
                except sqlite3.Error: pass
                for r in db.execute('SELECT conversation_id,title,preview,workspace_uris,agent_name,parent_conversation_id,nesting_depth,killed FROM conversation_summaries'):
                    cid=r['conversation_id'] or ''
                    if not cid: continue
                    if (r['agent_name'] or '') or (r['parent_conversation_id'] or '') or int(r['nesting_depth'] or 0)>0 or int(r['killed'] or 0)!=0:
                        subagents.add(cid)
                        continue
                    cwd=''
                    try:
                        uris=json.loads(r['workspace_uris'] or '[]')
                        if isinstance(uris,list) and uris: cwd=_uri_to_path(str(uris[0]))
                    except Exception: pass
                    meta[cid]=dict(title=str(r['title'] or ''),preview=str(r['preview'] or ''),cwd=cwd)
            finally: db.close()
        except sqlite3.Error: continue
    return dict(subagents=sorted(subagents),meta=meta)

if __name__=='__main__':
    home=Path(os.environ.get('USERPROFILE') or Path.home())
    root=Path(os.environ.get('T3CODE_HOME') or home/'.t3')/'userdata'
    if '--bundle' in sys.argv:
        t3_rows=list(collect(root,time.time()*1000)) if (root/'statev2.sqlite').exists() else []
        print(json.dumps(dict(t3=t3_rows,ag=collect_ag(home))))
    else:
        print(json.dumps(list(collect(root,time.time()*1000)) if (root/'statev2.sqlite').exists() else []))
