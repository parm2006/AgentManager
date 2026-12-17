// Observer hooks. Interactive permissions only when explicitly installed with --interactive.
const fs=require('node:fs'), path=require('node:path'), os=require('node:os'), crypto=require('node:crypto');
const home=process.env.USERPROFILE||os.homedir();
const data=path.join(home,'AppData','Local','AgentRelay');
const rawProvider=process.argv[2];
const provider=rawProvider==='VSCode'?'VS Code':rawProvider;
const interactive=process.argv.includes('--interactive');
const clean=v=>String(v||'').replace(/[\x00-\x1f]/g,' ').slice(0,120);
const sleep=ms=>new Promise(resolve=>setTimeout(resolve,ms));
const atomic=(file,content)=>{const tmp=file+'.'+process.pid+'.tmp';fs.writeFileSync(tmp,content,'utf8');fs.renameSync(tmp,file);};
async function main(){
  if(!['Codex','Claude','Cursor','VS Code','Gemini','Antigravity','OpenCode','Other agent'].includes(provider))return;
  let input='';for await(const chunk of process.stdin){input+=chunk;if(input.length>8e6)return;}
  const e=JSON.parse(input),event=e.hook_event_name||e.event||e.eventName||e.hookEventName;
  if(e.is_subagent||e.isSidechain||e.parent_session_id||e.parentSessionId||e.parent_conversation_id||e.parentConversationId||e.agent_name||e.agentName||e.subagent_id||e.subagentId||(typeof e.nesting_depth==='number'&&e.nesting_depth>0))return;
  const sid=String(e.session_id||e.sessionId||e.conversation_id||e.conversationId||e.thread_id||e.threadId||'');
  if(!sid)return;
  const id=provider+':'+sid;
  const events=path.join(data,'events'),requests=path.join(data,'requests'),responses=path.join(data,'responses');
  for(const p of [events,requests,responses])fs.mkdirSync(p,{recursive:true});
  const file=path.join(events,crypto.createHash('sha256').update(id).digest('hex')+'.json');
  const cwd=e.cwd||(Array.isArray(e.workspacePaths)?e.workspacePaths[0]:'')||(Array.isArray(e.workspace_roots)?e.workspace_roots[0]:'')||'';
  const project=clean(cwd?path.basename(cwd):'Session');
  const toolName=String(e.tool_name||e.toolCall?.name||'');
  const toolInput=e.tool_input!==undefined?e.tool_input:e.toolCall?.args;
  let status=({PreInvocation:'running',SessionStart:'unknown',UserPromptSubmit:'running',PreToolUse:'running',PostToolUse:'running',PermissionRequest:'waiting',Notification:'waiting',Stop:'done',SessionEnd:'done',Interrupt:'stopped',beforeSubmitPrompt:'running',beforeShellExecution:'running',beforeMCPExecution:'running',afterAgentResponse:'done',stop:'done'})[event];
  if(!status)return;
  if(event==='Stop'&&(e.terminationReason==='USER_CANCELED'||e.terminationReason==='ERROR'))status='stopped';
  const questions=toolInput?.questions||e.questions;
  const form=require('./forms.cjs')(questions);
  const isQuestionTool=/^(AskUserQuestion|ask_question|request_user_input|vscode_askQuestions|ask_questions)$/i.test(toolName);
  const ask=provider==='Claude'&&event==='PreToolUse'&&toolName==='AskUserQuestion'&&form.length>0;
  const passiveQuestion=event==='PreToolUse'&&isQuestionTool&&provider!=='Claude';
  if(event==='PreToolUse'&&!ask&&!passiveQuestion&&provider!=='VS Code')return;
  if(passiveQuestion)status='waiting';
  const full=Array.isArray(questions)?questions.map((q,i)=>{
    const options=(q?.options||[]).map(o=>typeof o==='string'?o:[o.label,o.description].filter(Boolean).join(' — '));
    return [String(i+1)+'. '+(q?.question||q?.text||q),...options.map(o=>'    • '+o)].join('\n');
  }).join('\n\n'):String(e.message||toolInput?.question||e.question||e.command||'');
  const inferredReply=(isQuestionTool||Array.isArray(questions)||/question|elicitation/i.test(e.notification_type||e.type||''))?'answer':'permission';
  const emit=(state,extra={})=>{
    const entry={id,provider,status:state,project,cwd,tool:state==='running'||state==='waiting'?clean(toolName):'',detail:clean(full||toolName||e.lastUserInput||e.prompt),updated:Date.now(),...extra};
    if(state==='waiting'&&!entry.reply)entry.reply=inferredReply;
    if(state==='waiting'&&full){
      let prior=[],previous=[];
      try{const old=JSON.parse(fs.readFileSync(file,'utf8'));if(old.status==='waiting'&&entry.updated-old.updated<1200000){prior=old.questions||[];previous=old.forms||[];}}catch{}
      entry.questions=[...prior,full].slice(-32);
      entry.forms=[...previous,...form].slice(-128);
    }
    atomic(file,JSON.stringify(entry));
    if(extra.request)atomic(path.join(events,'pending-'+extra.request+'.json'),JSON.stringify(entry));
  };
  if(provider==='Antigravity'&&(event==='PreToolUse'||event==='PostToolUse')){
    emit(status,status==='waiting'?{reply:'answer'}:{});
    console.log('{}');return;
  }
  if(provider==='VS Code'&&event==='PreToolUse'){
    emit(status,status==='waiting'?{reply:'answer'}:{});
    console.log('{}');return;
  }
  if(provider==='Cursor'&&(event==='beforeShellExecution'||event==='beforeMCPExecution')){
    emit('running');
    console.log('{}');return;
  }
  if((event!=='PermissionRequest'&&!ask)||!interactive||!['Codex','Claude'].includes(provider)){
    if(event==='Notification'&&!/permission|question|elicitation/i.test(e.notification_type||e.type||''))return;
    emit(status);return;
  }
  // Do not answer tool questions or plans as ordinary one-shot permission grants.
  if(!ask&&(!e.tool_name||!Object.hasOwn(e,'tool_input')||/AskUserQuestion|ExitPlanMode|request_user_input/i.test(e.tool_name))){emit('waiting',{reply:/AskUserQuestion|request_user_input/i.test(e.tool_name||'')?'answer':'permission'});return;}
  try{if(Date.now()-fs.statSync(path.join(data,'state.tsv')).mtimeMs>18000){emit('waiting');return;}}catch{emit('waiting');return;}
  let verifier;
  try{
    const jwk=JSON.parse(fs.readFileSync(path.join(data,'review-key.json'),'utf8'));
    verifier=crypto.createPublicKey({key:jwk,format:'jwk'});
  }catch{}
  if(ask&&(!verifier||form.length!==questions.length||new Set(form.map(q=>q.text)).size!==form.length)){emit('waiting',{reply:'answer'});return;}
  const request=crypto.randomBytes(16).toString('hex');
  const expires=Date.now()+(ask?110000:45000);
  const prompt=JSON.stringify({provider,project,session:sid,cwd,tool:e.tool_name,input:e.tool_input,form:ask?form:[],expires});
  if(prompt.length>(ask?32000:3400)){emit('waiting');return;}
  const reqFile=path.join(requests,request+'.txt'),resFile=path.join(responses,request+'.txt');
  atomic(reqFile,prompt);emit('waiting',{request,expires,reply:ask?'answer':'permission'});
  try{
    while(Date.now()<expires){
      let raw;try{raw=fs.readFileSync(resFile,'utf8').trim()}catch{await sleep(180);continue}
      let action,answers;
      if(raw==='deny'&&!ask)action='deny';
      else try{
        const {signature,payload}=JSON.parse(raw);
        if(!verifier||!crypto.verify('sha256',Buffer.from(request+'\n'+prompt+'\n'+payload),verifier,Buffer.from(signature,'base64')))break;
        ({action,answers}=JSON.parse(payload));
      }catch{break}
      if(Date.now()>=expires)break;
      if(ask&&action==='answer'&&Array.isArray(answers)&&answers.length===form.length&&answers.every(x=>typeof x==='string'&&x.trim())){
        const updatedInput={...e.tool_input,answers:Object.fromEntries(form.map((q,i)=>[q.text,answers[i]]))};
        console.log(JSON.stringify({hookSpecificOutput:{hookEventName:'PreToolUse',permissionDecision:'allow',updatedInput}}));
        emit('running');return;
      }
      if(!ask&&['allow','deny'].includes(action)){
        console.log(JSON.stringify({hookSpecificOutput:{hookEventName:'PermissionRequest',decision:{behavior:action}}}));
        emit(action==='allow'?'running':'unknown');return;
      }
      break;
    }
    emit('waiting');
  }finally{for(const f of [reqFile,resFile,path.join(events,'pending-'+request+'.json')])try{fs.unlinkSync(f);}catch{}}
}
main().catch(()=>{}); // fail open to the provider's normal prompt, never automatically allow.
