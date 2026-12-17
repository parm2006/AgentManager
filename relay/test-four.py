import sys,tempfile,sqlite3,json,subprocess,os
from pathlib import Path
from datetime import datetime,timezone
here=Path(__file__).resolve().parent
with tempfile.TemporaryDirectory() as tmp:
 root=Path(tmp)
 env=dict(os.environ,T3_SYNC_PYTHON=sys.executable,USERPROFILE=tmp,T3CODE_HOME=str(root/'.t3'),CODEX_HOME=str(root/'.codex'),CLAUDE_CONFIG_DIR=str(root/'.claude'))
 folder=root/'.t3/userdata'
 folder.mkdir(parents=True)
 (folder/'environment-id').write_text('test-env')
 db=sqlite3.connect(folder/'statev2.sqlite')
 db.executescript("""
 CREATE TABLE projection_projects(project_id,title);
 INSERT INTO projection_projects VALUES('p','Test');
 CREATE TABLE orchestration_v2_projection_threads(thread_id,title,updated_at,default_provider,project_id,active_provider_thread_id,archived_at,deleted_at);
 INSERT INTO orchestration_v2_projection_threads VALUES('import:codex:abc','Task',NULL,'codex','p','provider',NULL,NULL);
 CREATE TABLE orchestration_v2_projection_provider_threads(provider_thread_id,provider,payload_json);
 CREATE TABLE orchestration_v2_projection_runs(run_id,thread_id,ordinal,status,requested_at,completed_at);
 CREATE TABLE orchestration_v2_projection_runtime_requests(runtime_request_id,thread_id,resolved_at,status,kind,created_at);
 """)
 now=datetime.now(timezone.utc).isoformat()
 db.execute('insert into orchestration_v2_projection_provider_threads values(?,?,?)',('provider','codex',json.dumps(dict(nativeThreadRef=dict(nativeId='abc',strength='strong'),contextUsage=dict(usedTokens=25,maxTokens=100)))))
 db.execute("insert into orchestration_v2_projection_runs values(1,'import:codex:abc',1,'running',?,NULL)",(now,))
 db.execute("insert into orchestration_v2_projection_runtime_requests values(1,'import:codex:abc',NULL,'pending','user_input',?)",(now,))
 db.commit()
 def emit(provider,sid,event):
  subprocess.run(['node',here/'hook.cjs',provider],env=env,input=json.dumps(dict(session_id=sid,hook_event_name=event)),text=True,check=True)
 def read():
  subprocess.run(['node',here/'monitor.cjs','--once'],env=env,check=True)
  return json.loads((root/'AppData/Local/AgentRelay/state.json').read_text())['agents']
 emit('Codex','abc','UserPromptSubmit')
 emit('Codex','other','UserPromptSubmit')
 emit('Claude','claude','UserPromptSubmit')
 emit('Antigravity','ag','PreInvocation')
 rows=read()
 assert len(rows)==4 and {r['provider'] for r in rows}=={'Claude','T3','Antigravity','Codex'}
 assert rows[0]['environment']=='test-env' and rows[0]['status']=='waiting' and '25% context' in rows[0]['source']
 db.execute("update orchestration_v2_projection_runtime_requests set status='resolved'")
 db.commit()
 assert all(r['status']=='running' for r in read())
 db.execute("update orchestration_v2_projection_threads set archived_at=?",(now,))
 db.commit()
 assert all(r['provider']!='T3' for r in read())
 db.close()
 print('Passed four providers, pending question, duplicate suppression, context, resolution and archive.')
