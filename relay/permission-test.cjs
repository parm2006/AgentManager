const assert = require('node:assert/strict');
const fs = require('node:fs'), path = require('node:path'), cp = require('node:child_process');
const root = fs.mkdtempSync(path.join(require('node:os').tmpdir(),'relay-permissions-'));
const data = path.join(root,'AppData','Local','AgentRelay');
const env = {...process.env, USERPROFILE:root, CODEX_HOME:path.join(root,'.codex'), CLAUDE_CONFIG_DIR:path.join(root,'.claude')};
const hook = path.join(__dirname,'hook.cjs');
const event = {session_id:'demo',hook_event_name:'PermissionRequest',tool_name:'Bash',tool_input:{command:'echo test'}};
async function test(){
  const run = e=>cp.execFileSync(process.execPath,[hook,'Claude','--interactive'],{env,input:JSON.stringify(e),encoding:'utf8'});
  assert.equal(run(event),'');
  fs.writeFileSync(path.join(data,'state.tsv'),'');
  for(const e of [{...event,tool_name:'AskUserQuestion'},{...event,tool_input:undefined},{...event,tool_input:{command:'x'.repeat(4000)}}]){
    assert.equal(run(e),'');
    assert.equal(fs.readdirSync(path.join(data,'requests')).length,0);
  }
  for(const provider of ['Claude','Codex']){
    const job=cp.spawn(process.execPath,[hook,provider,'--interactive'],{env,windowsHide:true});
    let out='';
    job.stdout.on('data',b=>out+=b);
    const done=new Promise(resolve=>job.on('close',resolve));
    job.stdin.end(JSON.stringify(event));
    try{
      let name;
      for(let i=0;i<100&&!name;i++){
        await new Promise(r=>setTimeout(r,50));
        name=fs.readdirSync(path.join(data,'requests')).find(x=>x.endsWith('.txt'));
      }
      assert.match(name,/^[a-f0-9]{32}\.txt$/);
      assert.ok(fs.readFileSync(path.join(data,'requests',name),'utf8').includes('echo test'));
      fs.writeFileSync(path.join(data,'responses',name),'deny');
      assert.equal(await done,0);
      assert.equal(JSON.parse(out).hookSpecificOutput.decision.behavior,'deny');
      assert.equal(fs.readdirSync(path.join(data,'requests')).length,0);
      assert.equal(fs.readdirSync(path.join(data,'responses')).length,0);
    }finally{if(job.exitCode===null)job.kill()}
  }
  console.log('Passed simulated Claude and Codex denials, cleanup, offline, question, incomplete and oversized fallbacks.');
}
test().catch(e=>{console.error(e);process.exitCode=1});
