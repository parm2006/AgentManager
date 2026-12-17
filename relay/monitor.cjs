// Agent Relay: local-only, dependency-free agent state collector.
const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');
const cp = require('node:child_process');
const crypto = require('node:crypto');
const HOME = process.env.USERPROFILE || os.homedir();
const arg = name => process.argv[process.argv.indexOf(name)+1];
const DATA = process.argv.includes('--data') ? path.resolve(arg('--data')) : path.join(HOME,'AppData','Local','AgentRelay');
const HOUR = 3600000;
const LIMIT = 384 * 1024;
const PROVIDERS = [
  ['T3', /^t3(?:[ -]?code)?(?: \((?:beta|alpha|nightly)\))?(?:\.exe)?$/i],
  ['Codex', /^(codex|openai\.codex|chatgpt)(\.exe)?$/i],
  ['Claude', /^(claude|claude-code)(\.exe)?$/i],
  ['Cursor', /^cursor(\.exe)?$/i],
  ['VS Code', /^code(\.exe)?$/i],
  ['Antigravity', /^antigravity(?:[ -](?:cli|ide))?(\.exe)?$/i],
  ['Gemini', /^gemini(\.exe)?$/i],
  ['OpenCode', /^opencode(\.exe)?$/i],
  ['Copilot', /^(copilot|github-copilot)(\.exe)?$/i],
  ['Windsurf', /^windsurf(\.exe)?$/i],
  ['Aider', /^aider(\.exe)?$/i],
  ['Cline/Roo', /^(cline|roo-code)(\.exe)?$/i],
  ['Other agent', /^(goose|grok|amp|qwen|kimi|kiro|droid|pi|trae|hermes|codebuddy|mistral-vibe|zed)(\.exe)?$/i]
];
const stateRank = {waiting:0,running:1,done:2,stopped:3,unknown:4};
const idHash = x => crypto.createHash('sha256').update(x).digest('hex').slice(0,24);
const clean = x => String(x || '').replace(/[\x00-\x1f\x7f]/g,' ').trim().slice(0,120);
function safeRead(file, offset, count) {
  let fd; try {
    fd=fs.openSync(file,'r'); const b=Buffer.alloc(count);
    return b.subarray(0,fs.readSync(fd,b,0,count,offset)).toString('utf8');
  } catch {return '';} finally {if(fd!==undefined)fs.closeSync(fd);}
}
function parseLines(text) {
  return text.split(/\r?\n/).flatMap(line=>{try{return [JSON.parse(line)];}catch{return [];}});
}
const gitCache=new Map();
function gitInfo(cwd) {
  if(!cwd)return '';
  const hit=gitCache.get(cwd);
  if(hit&&Date.now()-hit.t<10000)return hit.v;
  let dir=cwd,branch='';
  for(let i=0;i<6&&dir;i++){
    const dot=path.join(dir,'.git');
    try{
      const st=fs.statSync(dot);
      let headFile='',isWt=false;
      if(st.isDirectory())headFile=path.join(dot,'HEAD');
      else if(st.isFile()){
        const ref=fs.readFileSync(dot,'utf8').trim();
        const m=ref.match(/^gitdir:\s*(.+)$/i);
        if(m){headFile=path.resolve(dir,m[1].trim(),'HEAD');isWt=true;}
      }
      if(headFile){
        const head=fs.readFileSync(headFile,'utf8').trim();
        const bm=head.match(/^ref:\s*refs\/heads\/(.+)$/);
        branch=bm?bm[1]:head.slice(0,7);
        if(branch&&isWt)branch+=' (wt)';
      }
      break;
    }catch{}
    const parent=path.dirname(dir);if(parent===dir)break;dir=parent;
  }
  const v=clean(branch).slice(0,36);
  gitCache.set(cwd,{t:Date.now(),v});
  return v;
}
function parseRateLimitWindow(win, nowSec){
  if(!win||typeof win.used_percent!=='number')return null;
  if(typeof win.resets_at==='number'&&win.resets_at>0&&nowSec>=win.resets_at)return 0;
  return Math.max(0,Math.min(100,Math.round(win.used_percent)));
}
function recentFiles(root, predicate, depth=5, since=Date.now()-2*HOUR, cap=60) {
  const result=[]; const stack=[[root,0]];
  while(stack.length) {
    const [dir,d]=stack.pop(); let entries;
    try{entries=fs.readdirSync(dir,{withFileTypes:true});}catch{continue;}
    for(const item of entries) {
      const file=path.join(dir,item.name);
      if(item.isDirectory() && d<depth && !['node_modules','.git','subagents'].includes(item.name))stack.push([file,d+1]);
      else if(item.isFile() && predicate(item.name)) {
        try{const s=fs.statSync(file);if(s.mtimeMs>=since)result.push({file,size:s.size,mtime:s.mtimeMs});}catch{}
      }
    }
  }
  return result.sort((a,b)=>b.mtime-a.mtime).slice(0,cap);
}
function codexState(rows, initial={}) {
  let status=initial.status || 'unknown', updated=initial.updated || 0, meta=initial.meta || {};
  const nowSec=Date.now()/1000;
  for(const row of rows) {
    const p=row.payload||{};
    if(row.type==='session_meta'){
      const isSub=p.source==='subagent'||(p.source&&typeof p.source==='object'&&('subagent' in p.source))||p.is_subagent===true;
      meta={...meta,id:p.id,cwd:p.cwd,source:p.originator||p.source,isSubagent:meta.isSubagent||isSub};
    }
    if(row.type!=='event_msg')continue;
    const t=p.type;
    if(t==='user_message'&&typeof p.message==='string')meta.detail=clean(p.message);
    if(t==='token_count'){
      if(p.info?.model_context_window&&p.info?.last_token_usage?.total_tokens)meta.context=Math.round(100*p.info.last_token_usage.total_tokens/p.info.model_context_window)+'% context used';
      if(p.rate_limits){
        const rl=p.rate_limits;
        const p5=parseRateLimitWindow(rl.primary,nowSec);
        const w7=parseRateLimitWindow(rl.secondary,nowSec);
        if(p5!==null)meta.limit5h=p5;
        if(w7!==null)meta.limit7dRem=Math.max(0,100-w7);
        meta.limitTs=Date.parse(row.timestamp)||Date.now();
      }
    }
    if(t==='exec_command_begin'||t==='function_call')meta.tool=clean(p.name||p.call_id||'Bash');
    const s=({task_started:'running',turn_started:'running',task_complete:'done',turn_completed:'done',turn_aborted:'stopped',task_failed:'stopped',approval_requested:'waiting',request_user_input:'waiting'})[t];
    if(s){status=s;updated=Date.parse(row.timestamp)||updated;
      if(s!=='waiting'){delete meta.forms;delete meta.questions;delete meta.reply;}
      if(s==='done'||s==='stopped')delete meta.tool;
      if(s==='waiting'){
        meta.reply=t==='request_user_input'?'answer':'permission';
        if(Array.isArray(p.questions))meta.forms=require('./forms.cjs')(p.questions),meta.questions=p.questions.map((q,i)=>[String(i+1)+'. '+(q.question||q.text||q),...(q.options||[]).map(o=>'    • '+(o.label||o))].join('\n'));
      }
    }
  }
  return {status,updated,meta};
}
function claudeState(rows, initial={}) {
  let status=initial.status || 'unknown', updated=initial.updated || 0, meta=initial.meta || {};
  for(const row of rows) {
    if(row.isSidechain===true)meta={...meta,isSubagent:true};
    if(row.sessionId||row.cwd)meta={...meta,id:row.sessionId||meta.id,cwd:row.cwd||meta.cwd};
    if(row.type==='user'&&typeof row.message?.content==='string')meta.detail=clean(row.message.content);
    if(row.type==='assistant'&&row.message?.usage){
      const u=row.message.usage;
      const tot=(Number(u.input_tokens)||0)+(Number(u.cache_creation_input_tokens)||0)+(Number(u.cache_read_input_tokens)||0);
      if(tot>0){
        const win=/\[?1m\]?/i.test(String(row.message.model||''))?1000000:200000;
        meta.context=Math.min(100,Math.round(100*tot/win))+'% context';
      }
    }
    if(row.rate_limits?.five_hour&&typeof row.rate_limits.five_hour.used_percentage==='number'){
      meta.limit5h=Math.max(0,Math.min(100,Math.round(row.rate_limits.five_hour.used_percentage)));
      if(typeof row.rate_limits.seven_day?.used_percentage==='number')meta.limit7dRem=Math.max(0,100-Math.round(row.rate_limits.seven_day.used_percentage));
      meta.limitTs=Date.parse(row.timestamp)||Date.now();
    }
    let s;
    if(row.type==='user' && Array.isArray(row.message?.content) && row.message.content.some(x=>x.type==='tool_result'))s='running';
    else if(row.type==='user' && row.message && !row.isMeta)s='running';
    else if(row.type==='assistant' && row.message?.stop_reason==='end_turn')s='done';
    else if(row.type==='assistant' && row.message?.stop_reason==='tool_use')s='running';
    const anyTool=Array.isArray(row.message?.content)&&row.message.content.find(x=>x.type==='tool_use'&&x.name);
    if(anyTool)meta.tool=clean(anyTool.name);
    const askTool=Array.isArray(row.message?.content)&&row.message.content.find(x=>x.type==='tool_use'&&x.name==='AskUserQuestion');
    const planTool=Array.isArray(row.message?.content)&&row.message.content.find(x=>x.type==='tool_use'&&x.name==='ExitPlanMode');
    if(askTool?.input?.questions?.length){
      s='waiting';meta.reply='answer';meta.forms=require('./forms.cjs')(askTool.input.questions);meta.questions=askTool.input.questions.map((q,i)=>[String(i+1)+'. '+q.question,...(q.options||[]).map(o=>'    - '+(o.label||o))].join('\n'));
    }else if(planTool){
      s='waiting';meta.reply='permission';
    }
    if(s){status=s;updated=Date.parse(row.timestamp)||updated;if(s!=='waiting'){delete meta.forms;delete meta.questions;delete meta.reply;}if(s==='done'||s==='stopped')delete meta.tool;}
  }
  return {status,updated,meta};
}
const cache=new Map();
function readSession(info, provider, reducer) {
  const previous=cache.get(info.file);
  if(previous?.mtime===info.mtime&&previous?.size===info.size){
    const r={...previous.record};
    if(['running','waiting'].includes(r.status)&&Date.now()-info.mtime>20*60000)r.status='unknown';
    return r;
  }
  const first=parseLines(safeRead(info.file,0,Math.min(info.size,96*1024)).split('\n').slice(0,3).join('\n'));
  const offset=Math.max(0,info.size-LIMIT);
  const tail=safeRead(info.file,offset,Math.min(info.size,LIMIT));
  const rows=parseLines(offset ? tail.slice(tail.indexOf('\n')+1) : tail);
  const parsed=reducer(rows,previous?.parsed||reducer(first));
  const {meta}=parsed;
  const age=Date.now()-info.mtime;
  let status=parsed.status;
  if((status==='running'||status==='waiting')&&age>20*60000)status='unknown';
  const record={id:provider+':'+(meta.id||idHash(info.file)),provider,status,isSubagent:Boolean(meta.isSubagent),
    project:clean(meta.cwd ? path.basename(meta.cwd) : 'Session'),
    cwd:meta.cwd||'',branch:gitInfo(meta.cwd),tool:status==='running'||status==='waiting'?(meta.tool||''):'',
    limit5h:typeof meta.limit5h==='number'?meta.limit5h:null,limit7dRem:typeof meta.limit7dRem==='number'?meta.limit7dRem:null,limitTs:meta.limitTs||0,
    updated:parsed.updated||info.mtime,observed:info.mtime,source:meta.context||'session log',detail:meta.detail,reply:meta.reply||'',forms:meta.forms,questions:meta.questions,pid:0};
  cache.set(info.file,{mtime:info.mtime,size:info.size,parsed,record});
  return record;
}
const pairing=require('./setup.cjs');
const isPaused=provider=>pairing.paused(provider==='VS Code'?'VSCode':provider==='T3 Code'||provider==='T3'?'T3':provider);
let subagentIds=new Set();
let agInfo={subagents:[],meta:{}};
function scanLogs(){
  subagentIds=new Set((agInfo.subagents||[]).map(sid=>'Antigravity:'+sid));
  const codexHome=process.env.CODEX_HOME||path.join(HOME,'.codex');
  const claudeHome=process.env.CLAUDE_CONFIG_DIR||path.join(HOME,'.claude');
  const c=pairing.paused('Codex')?[]:recentFiles(path.join(codexHome,'sessions'),x=>/^rollout.*\.jsonl$/i.test(x),5,Date.now()-4*HOUR);
  const a=pairing.paused('Claude')?[]:recentFiles(path.join(claudeHome,'projects'),x=>/\.jsonl$/i.test(x)&&!/^agent-/i.test(x),4,Date.now()-4*HOUR);
  const raw=[...(pairing.paused('Antigravity')?[]:gravity()),...c.map(f=>readSession(f,'Codex',codexState)),...a.map(f=>readSession(f,'Claude',claudeState))];
  const out=[];
  for(const r of raw){
    if(r.isSubagent||subagentIds.has(r.id)){subagentIds.add(r.id);continue;}
    out.push(r);
  }
  return out;
}
// Process names, parent chains, and listening local dev ports.
// Command lines are examined in RAM only; they are never saved or displayed.
const procScript=String.raw`
$ErrorActionPreference='SilentlyContinue'
$heads=@{}; Get-Process | Where-Object MainWindowHandle -ne 0 | ForEach-Object {$heads[[int]$_.Id]=$_.MainWindowTitle}
$rows = @(Get-CimInstance Win32_Process | ForEach-Object {
    [pscustomobject]@{pid=[int]$_.ProcessId;parent=[int]$_.ParentProcessId;name=$_.Name;cmd=$_.CommandLine;title=$heads[[int]$_.ProcessId]}
})
if($rows.Count -eq 0){$rows=@(Get-Process | ForEach-Object {[pscustomobject]@{pid=$_.Id;parent=0;name=$_.Name;cmd='';title=$_.MainWindowTitle}})}
$procNames=@{}; foreach($r in $rows){$procNames[$r.pid]=$r.name}
$servers = @(Get-NetTCPConnection -State Listen | Where-Object {
  ($_.LocalAddress -eq '127.0.0.1' -or $_.LocalAddress -eq '::1' -or $_.LocalAddress -eq '0.0.0.0' -or $_.LocalAddress -eq '::') -and
  (($_.LocalPort -ge 3000 -and $_.LocalPort -le 9999) -or $_.LocalPort -eq 43771) -and
  $_.LocalPort -ne 3306 -and $_.LocalPort -ne 5432 -and $_.LocalPort -ne 5357 -and $_.LocalPort -ne 5040 -and $_.LocalPort -ne 3773
} | Sort-Object LocalPort -Unique | ForEach-Object {
  $n = $procNames[[int]$_.OwningProcess]
  if($n -and $n -notmatch '^(System|svchost|lsass|services|wininit|spoolsv|mysqld|postgres|httpd|vmms|StreamDeck|Elgato|OneDrive|T3 Code|SurfaceBroker)(\.exe)?$'){
    [pscustomobject]@{port=[int]$_.LocalPort;pid=[int]$_.OwningProcess;name=($n -replace '\.exe$','')}
  }
})
ConvertTo-Json -InputObject ([pscustomobject]@{procs=$rows;servers=$servers}) -Compress -Depth 4
`;
function providerOf(p){
  const direct=PROVIDERS.find(([_,r])=>r.test(p.name||''));
  if(direct)return direct[0];
  if(!/^(node|pythonw?|bun|deno)(\.exe)?$/i.test(p.name||''))return null;
  const m=String(p.cmd||'').match(/(?:[\\/]|\s)(@openai[\\/]codex|@anthropic-ai[\\/]claude-code|@google[\\/]gemini-cli|opencode(?:\.js)?|aider|cline|roo-code|antigravity-cli)(?:[\\/\s"']|$)/i);
  if(!m)return null;
  const v=m[1].toLowerCase();
  return v.includes('codex')?'Codex':v.includes('claude')?'Claude':v.includes('gemini')?'Gemini':v.includes('antigravity')?'Antigravity':v.includes('aider')?'Aider':v.includes('opencode')?'OpenCode':'Cline/Roo';
}
function processRecords(procs){
  const map=new Map(procs.map(p=>[p.pid,p]));
  const result=[];
  for(const p of procs){
    const provider=providerOf(p);if(!provider)continue;
    if(/--type=(renderer|gpu-process|utility|crashpad-handler)/.test(p.cmd||''))continue;
    // Keep independent CLI processes; collapse provider child processes under its visible app.
    let ancestor=map.get(p.parent),depth=0,duplicate=false,focus=p.title?p.pid:0;
    while(ancestor&&depth++<8){
      if(providerOf(ancestor)===provider){duplicate=true;break;}
      if(!focus&&ancestor.title)focus=ancestor.pid;
      ancestor=map.get(ancestor.parent);
    }
    if(duplicate&&!p.title)continue;
    result.push({id:'process:'+p.pid,provider,status:'unknown',project:p.title?clean(p.title):'CLI / background',updated:Date.now(),observed:Date.now(),source:p.title?'app detected':'process detected',pid:focus,processPid:p.pid});
  }
  return result;
}
let lastProcesses=[],lastServers=[],lastProcessScan=0,processBusy=false;
function refreshProcesses(){
  if(processBusy||Date.now()-lastProcessScan<12000)return;
  processBusy=true;lastProcessScan=Date.now();
  const enc=Buffer.from(procScript,'utf16le').toString('base64');
  cp.execFile('powershell.exe',['-NoProfile','-NonInteractive','-EncodedCommand',enc],{windowsHide:true,timeout:9000,maxBuffer:8*1024*1024},(err,out)=>{
    processBusy=false;if(err)return;
    try{
      const parsed=JSON.parse(out.replace(/^\uFEFF/,''));
      const procs=Array.isArray(parsed)?parsed:(Array.isArray(parsed?.procs)?parsed.procs:[]);
      const servers=Array.isArray(parsed?.servers)?parsed.servers:(parsed?.servers?[parsed.servers]:[]);
      lastProcesses=processRecords(procs);
      lastServers=servers.filter(s=>s&&Number.isInteger(s.port)&&s.port>0).slice(0,24);
    }catch{}
  });
}
function readHooks(){
  return recentFiles(path.join(DATA,'events'),x=>/\.json$/i.test(x),0,Date.now()-4*HOUR,100).flatMap(f=>{
    try{
      const o=JSON.parse(fs.readFileSync(f.file,'utf8'));if(!o.id||!o.provider||!(o.status in stateRank))return [];
      const ts=Number(o.updated)||f.mtime;
      if(path.basename(f.file).startsWith('pending-')&&!(o.expires>Date.now()))return [];
      const status=['running','waiting'].includes(o.status)&&Date.now()-ts>20*60000?'unknown':o.status;
      return [{id:clean(o.id),provider:clean(o.provider),status,project:clean(o.project||'Session'),cwd:o.cwd||'',branch:gitInfo(o.cwd),tool:status==='running'||status==='waiting'?clean(o.tool):'',updated:ts,observed:ts,source:'observer event',reply:o.reply||'',forms:o.forms,questions:Array.isArray(o.questions)?o.questions:[],detail:clean(o.detail),pid:Number(o.pid)||0,request:/^[a-f0-9]{32}$/.test(o.request||'')&&Number(o.expires)>Date.now()?o.request:''}];
    }catch{return [];}
  });
}
function merge(logs,hooks,processes){
  const providerLimits=new Map();
  for(const row of logs){
    if(typeof row.limit5h==='number'){
      const prev=providerLimits.get(row.provider);
      if(!prev||(row.limitTs||0)>=(prev.limitTs||0))providerLimits.set(row.provider,{limit5h:row.limit5h,limit7dRem:row.limit7dRem,limitTs:row.limitTs||0});
    }
  }
  const byId=new Map();
  for(const row of [...logs,...hooks]){
    const old=byId.get(row.id);
    if(!old||row.request||row.updated>=old.updated||(old.source==='Transcript'&&old.status==='unknown')){
      const genericProj=p=>!p||/^(Session|Desktop|IDE|CLI|Projects)$/i.test(p);
      const bestProj=(genericProj(row.project)&&old?.project&&!genericProj(old.project))?old.project:(row.project||old?.project||'Session');
      byId.set(row.id,{...row,project:bestProj,branch:row.branch||old?.branch||'',tool:(row.status==='running'||row.status==='waiting')?(row.tool||old?.tool||''):'',limit5h:typeof row.limit5h==='number'?row.limit5h:(typeof old?.limit5h==='number'?old.limit5h:null),limit7dRem:typeof row.limit7dRem==='number'?row.limit7dRem:(typeof old?.limit7dRem==='number'?old.limit7dRem:null),detail:row.detail||old?.detail,reply:row.status==='waiting'?(row.reply||old?.reply||''):'',source:row.source==='observer event'&&old?.source?.includes('context')?old.source:row.source});
    }
  }
  for(const t of [...byId.values()]){
    if((t.provider!=='T3'&&t.provider!=='T3 Code')||!t.native)continue;
    const n=byId.get(t.native);if(!n)continue;
    if(n.request||(n.status==='waiting'&&n.questions?.length)||(n.status==='waiting'&&t.status!=='waiting'&&n.updated>=t.updated)){
      byId.delete(t.id);
      byId.set(n.id,{...n,environment:t.environment,t3id:t.id});
    }else if(t.status==='waiting'||t.status==='running'||t.updated>=n.updated-30000||n.status==='unknown'){
      t.branch=t.branch||n.branch||'';
      t.tool=t.tool||n.tool||'';
      if(typeof n.limit5h==='number'){t.limit5h=n.limit5h;t.limit7dRem=n.limit7dRem;}
      byId.delete(n.id);
    }else byId.delete(t.id);
  }
  for(const h of hooks){
    if(!h.request)continue;
    const s=byId.get(h.id);
    if(!s)continue;
    s.requests=[...new Set([...(s.requests||[]),h.request])];
    s.request=s.requests[0];if(s.request===h.request)s.reply=h.reply;s.status='waiting';
  }
  const sessions=[...byId.values()];
  for(const s of sessions){
    const key=s.provider==='T3'&&s.driver?s.driver:s.provider;
    const lim=providerLimits.get(key);
    if(lim&&typeof s.limit5h!=='number'){s.limit5h=lim.limit5h;s.limit7dRem=lim.limit7dRem;}
    const matches=processes.filter(p=>p.provider===(s.t3id?'T3':s.provider)&&p.pid);
    if(!s.pid&&matches.length===1)s.pid=matches[0].pid;
    // App focus is a best-effort shortcut, not a verified session binding.
  }
  const rows=[...sessions,...processes.filter(p=>!sessions.some(s=>s.provider===p.provider&&s.pid===p.pid&&p.pid))].sort((a,b)=>stateRank[a.status]-stateRank[b.status]||(a.status==='waiting'?a.updated-b.updated:b.updated-a.updated));
  return rows.slice(0,100);
}
function atomicWrite(name,content){
  const target=path.join(DATA,name),tmp=target+'.'+process.pid+'.tmp';
  fs.writeFileSync(tmp,content,'utf8');fs.renameSync(tmp,target);
}
const t3root=path.join(process.env.T3CODE_HOME||path.join(HOME,'.t3'),'userdata');
let t3Rows=[],t3Busy=false,t3Error=false;
function t3Options(bundle){
  const candidates=[process.env.T3_SYNC_PYTHON,...['312','313','314','311','310'].map(v=>path.join(HOME,'AppData','Local','Programs','Python','Python'+v,'python.exe'))];
  return [candidates.find(p=>p&&fs.existsSync(p))||'python.exe',['-B',path.join(__dirname,'t3.py'),...(bundle?['--bundle']:[])],{windowsHide:true,timeout:4500,encoding:'utf8',maxBuffer:8*1024*1024}];
}
function refreshT3(sync,after){
  const hasT3=!pairing.paused('T3')&&fs.existsSync(path.join(t3root,'statev2.sqlite'));
  const hasAg=!pairing.paused('Antigravity')&&['antigravity','antigravity-ide','antigravity-cli'].some(n=>fs.existsSync(path.join(HOME,'.gemini',n,'conversation_summaries.db')));
  if(!hasT3&&!hasAg){t3Rows=[];agInfo={subagents:[],meta:{}};t3Error=false;if(after)after();return;}
  if(t3Busy){if(after)after();return;}
  const [bin,args,opts]=t3Options(true);
  const finish=(err,out)=>{
    t3Busy=false;
    try{
      if(err)throw err;
      const parsed=JSON.parse(out);
      t3Rows=hasT3&&Array.isArray(parsed?.t3)?parsed.t3:[];
      agInfo=parsed?.ag&&typeof parsed.ag==='object'?parsed.ag:{subagents:[],meta:{}};
      t3Error=false;
    }catch{t3Rows=[];t3Error=hasT3;}
    if(after)after();
  };
  if(sync){try{finish(null,cp.execFileSync(bin,args,opts));}catch(e){finish(e);}return;}
  t3Busy=true;cp.execFile(bin,args,opts,finish);
}
function snapshot(){
  fs.mkdirSync(DATA,{recursive:true});
  const logs=scanLogs();
  const agents=merge([...logs,...t3Rows],readHooks().filter(h=>!isPaused(h.provider)&&!subagentIds.has(h.id)),lastProcesses);
  atomicWrite('connections.tsv',pairing.status(t3Error?'Reader error':fs.existsSync(path.join(t3root,'statev2.sqlite'))?'Read only':'Not found'));
  atomicWrite('servers.tsv',lastServers.map(s=>[s.port,s.pid,clean(s.name),'http://127.0.0.1:'+s.port+'/'].join('\t')).join('\n'));
  if(t3Error)agents.push({provider:'T3',id:'t3-offline',status:'unknown',project:'Reader offline',source:'Check Python or T3 database'});
  const result={version:1,updated:Date.now(),agents,servers:lastServers};
  atomicWrite('state.json',JSON.stringify(result));
  atomicWrite('state.tsv',agents.map(a=>[a.status,a.provider,a.project,a.pid,a.source,a.id,a.request,a.detail,a.environment,a.t3id].map(clean).concat([
    Buffer.from(a.status==='waiting'?(a.questions||[]).join('\n\n'):'').toString('base64'),
    (a.requests||[]).join(','),
    a.status==='waiting'?a.updated:'',
    String(a.updated||0),
    a.reply||'',
    clean(a.branch),
    clean(a.tool),
    typeof a.limit5h==='number'?String(a.limit5h):'',
    typeof a.limit7dRem==='number'?String(a.limit7dRem):''
  ]).join('\t')).join('\n'));
  return result;
}
function autoPair(){
  const lines=pairing.status('Read only').split('\n').map(l=>l.split('\t'));
  for(const [name,state] of lines){
    if(name==='T3'||state!=='Available')continue;
    const args=[path.join(__dirname,'setup.cjs'),'--only='+name];
    if(name==='Codex'||name==='Claude')args.push('--interactive');
    try{cp.execFileSync(process.execPath,args,{windowsHide:true,timeout:5000});}catch{}
  }
}
function run(){
  fs.mkdirSync(DATA,{recursive:true});
  refreshT3(true);
  if(process.argv.includes('--once')){const s=snapshot();console.log(JSON.stringify({agents:s.agents.length,counts:s.agents.reduce((a,r)=>(a[r.status]=(a[r.status]||0)+1,a),{})}));return;}
  const lock=path.join(DATA,'monitor.pid');
  try{
    const prior=Number(fs.readFileSync(lock,'utf8'));if(prior>0&&prior!==process.pid){try{process.kill(prior,0);console.log('Agent Relay monitor already running.');return;}catch{}}
  }catch{}
  fs.writeFileSync(lock,String(process.pid));
  const close=()=>{try{if(fs.readFileSync(lock,'utf8')===String(process.pid))fs.unlinkSync(lock);}catch{};process.exit(0);};
  process.on('SIGINT',close);process.on('SIGTERM',close);
  let lastAutoPair=0;
  const tick=()=>{try{if(!process.argv.includes('--no-autopair')&&Date.now()-lastAutoPair>30000){lastAutoPair=Date.now();autoPair();}refreshProcesses();snapshot();}catch(e){console.error('Monitor refresh:',e.message);}};
  tick();setInterval(()=>{refreshT3(false,tick);},4500);fs.mkdirSync(path.join(DATA,'events'),{recursive:true});let refresh;fs.watch(path.join(DATA,'events'),()=>{clearTimeout(refresh);refresh=setTimeout(tick,120);});
}
if(require.main===module)run();
module.exports={codexState,claudeState,providerOf,processRecords,merge,clean,gravityStatus,autoPair,gitInfo};

function gravityStatus(last,age){
 if(!last)return 'unknown';
 if(['CANCELLED','ERROR','FAILED'].includes(last.status))return 'stopped';
 if(age>20*60000)return 'unknown';
 if(['WAITING_FOR_USER','PENDING_APPROVAL'].includes(last.status))return 'waiting';
 if(last.type==='PLANNER_RESPONSE'&&last.status==='DONE')return 'done';
 if(last.type==='USER_INPUT'||['RUNNING','IN_PROGRESS'].includes(last.status))return 'running';
 return 'unknown';
}
function gravity(){
 const out=[];
 const metaMap=agInfo.meta||{};
 // Fallback subagent discovery from parent .system_generated/subagents/*.json (works even without Python/SQLite).
 for(const name of ['antigravity','antigravity-ide','antigravity-cli']){
  const root=path.join(HOME,'.gemini',name,'brain');
  let dirs;try{dirs=fs.readdirSync(root);}catch{continue;}
  for(const sid of dirs){
   if(!/^[a-f0-9-]{32,36}$/i.test(sid))continue;
   try{
    for(const sf of fs.readdirSync(path.join(root,sid,'.system_generated','subagents'))){
     if(sf.endsWith('.json'))subagentIds.add('Antigravity:'+sf.slice(0,-5));
    }
   }catch{}
  }
 }
 for(const name of ['antigravity','antigravity-ide','antigravity-cli']){
 const root=path.join(HOME,'.gemini',name,'brain');
 let names;try{names=fs.readdirSync(root);}catch{continue;}
 for(const sid of names){
 if(!/^[a-f0-9-]{32,36}$/i.test(sid))continue;
 if(subagentIds.has('Antigravity:'+sid))continue;
 const file=path.join(root,sid,'.system_generated','logs','transcript.jsonl');
 try{
 const st=fs.statSync(file);if(Date.now()-st.mtimeMs>4*HOUR)continue;
 const rows=parseLines(safeRead(file,Math.max(0,st.size-LIMIT),Math.min(st.size,LIMIT)));
 const last=rows.at(-1),input=rows.findLast(x=>x.type==='USER_INPUT');
 const resp=rows.findLast(x=>typeof x.input_tokens==='number'||typeof x.cache_read_tokens==='number');
 const ctxTok=resp?(Number(resp.input_tokens)||0)+(Number(resp.cache_read_tokens)||0):0;
 const ctxLabel=ctxTok>=1000?Math.round(ctxTok/1000)+'k context':ctxTok>0?ctxTok+' context':'Transcript';
 const stVal=gravityStatus(last,Date.now()-st.mtimeMs);
 const reply=stVal==='waiting'?(last?.status==='PENDING_APPROVAL'?'permission':'answer'):'';
 const label=name==='antigravity-ide'?'IDE':name==='antigravity-cli'?'CLI':'Desktop';
 const info=metaMap[sid]||{};
 const cwd=info.cwd||'';
 const proj=clean(info.title||(cwd?path.basename(cwd):label));
 const rawDetail=typeof input?.content==='string'?input.content.replace(/^<USER_REQUEST>\s*/i,'').replace(/<\/USER_REQUEST>[\s\S]*$/i,''):(info.preview||'');
 const det=clean(rawDetail||(last?.type&&last.type!=='PLANNER_RESPONSE'?last.type:''));
 out.push({id:'Antigravity:'+sid,provider:'Antigravity',project:proj,cwd,branch:gitInfo(cwd),status:stVal,reply,source:ctxLabel,updated:st.mtimeMs,observed:st.mtimeMs,pid:0,detail:det});
 }catch{}
 }}
 return out;
}
