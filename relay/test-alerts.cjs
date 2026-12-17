const fs=require('fs'),os=require('os'),path=require('path'),cp=require('child_process'),assert=require('assert/strict');
const root=fs.mkdtempSync(path.join(os.tmpdir(),'relay-alerts-'));
const env={...process.env,USERPROFILE:root,CODEX_HOME:path.join(root,'.codex'),CLAUDE_CONFIG_DIR:path.join(root,'.claude'),T3CODE_HOME:path.join(root,'.t3')};
const dir=path.join(root,'AppData/Local/AgentRelay');
const run=(script,args,input)=>cp.execFileSync(process.execPath,[path.join(__dirname,script),...args],{env,input:JSON.stringify(input),windowsHide:true});
const read=()=>{run('monitor.cjs',['--once'],{});return JSON.parse(fs.readFileSync(path.join(dir,'state.json'))).agents};
const evt={session_id:'chat',hook_event_name:'PermissionRequest',tool_name:'AskUserQuestion',tool_input:{questions:[{question:'A'.repeat(300)+'?'},{question:'Second question?',options:[{label:'Yes'}]}]}};
for(let i=0;i<2;i++)run('hook.cjs',['Claude','--interactive'],evt);
assert.equal(read().length,1);
let q=Buffer.from(fs.readFileSync(path.join(dir,'state.tsv'),'utf8').split('\t')[10],'base64').toString();
assert.equal(q.match(/Second question/g).length,2);assert.ok(q.includes('A'.repeat(300)));assert.ok(q.includes('Yes'));
async function verify(){
 const workers=[];
 try{
 for(let i=0;i<2;i++){
 const job=cp.spawn(process.execPath,[path.join(__dirname,'hook.cjs'),'Codex','--interactive'],{env,windowsHide:true});
 const done=new Promise(resolve=>job.on('close',resolve));
 workers.push({job,done});
 job.stdin.end(JSON.stringify({...evt,session_id:'parallel',tool_name:'Bash',tool_input:{command:'echo '+i}}));
 }
 const ids=()=>read().find(a=>a.id==='Codex:parallel')?.requests||[];
 for(let i=0;i<25&&ids().length<2;i++)await new Promise(r=>setTimeout(r,75));
 const pair=ids();assert.equal(pair.length,2);
 fs.writeFileSync(path.join(dir,'responses',pair[0]+'.txt'),'deny');
 await Promise.race(workers.map(w=>w.done));assert.deepEqual(ids(),[pair[1]]);
 fs.writeFileSync(path.join(dir,'responses',pair[1]+'.txt'),'deny');
 await Promise.all(workers.map(w=>w.done));assert.deepEqual(ids(),[]);
 console.log('Passed repeated long questions, parallel permissions, and independent dismissal.');
 }finally{for(const w of workers)if(w.job.exitCode===null)w.job.kill()}
}
verify().catch(e=>{console.error(e);process.exitCode=1});
