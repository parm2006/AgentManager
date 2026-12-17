const fs=require('fs'),path=require('path');
const home=process.env.USERPROFILE,base=path.join(home,'AppData','Local','AgentRelay');
const remove=process.argv.includes('--remove'),interactive=process.argv.includes('--interactive');
const providers=[
 ['Codex',path.join(process.env.CODEX_HOME||path.join(home,'.codex'),'hooks.json')],
 ['Claude',path.join(process.env.CLAUDE_CONFIG_DIR||path.join(home,'.claude'),'settings.json')],
 ['Antigravity',path.join(home,'.gemini','config','hooks.json')],
 ['Cursor',path.join(home,'.cursor','hooks.json')],
 ['VSCode',path.join(home,'.copilot','hooks','agent-relay.json')]
];
const selected=process.argv.find(x=>x.startsWith('--only='))?.slice(7);
function paused(name){return fs.existsSync(path.join(base,name+'.paused'))}
function pause(name,value){
 const marker=path.join(base,name+'.paused');
 fs.mkdirSync(base,{recursive:true});
 if(value)fs.writeFileSync(marker,'Paused by Relay');else if(fs.existsSync(marker))fs.unlinkSync(marker);
}
function providerPresent(name,file){
 if(name==='VSCode')return fs.existsSync(path.join(home,'.copilot'))||fs.existsSync(path.join(home,'AppData','Roaming','Code'));
 return fs.existsSync(path.dirname(file));
}
function status(t3){
 const states=providers.map(([name,file])=>{
   if(paused(name))return [name,'Off'];
   if(!providerPresent(name,file))return [name,'Not found'];
   if(!fs.existsSync(file))return [name,'Available'];
   try{
     const cfg=JSON.parse(fs.readFileSync(file,'utf8').replace(/^\uFEFF/,''));
     if(name==='Antigravity'){
       const hooks=cfg.ParthAgentRelay;
       const command=hooks?.PreInvocation?.find(x=>x.command?.includes('/hook.cjs" '+name))?.command;
       return [name,!command||hooks?.enabled===false?'Available':'Configured'];
     }
     if(name==='Cursor'){
       const command=cfg.hooks?.beforeSubmitPrompt?.find(x=>x.command?.includes('/hook.cjs" Cursor'))?.command;
       return [name,command?'Configured':'Available'];
     }
     if(name==='VSCode'){
       const command=cfg.hooks?.Stop?.find(x=>x.command?.includes('/hook.cjs" VSCode'))?.command;
       return [name,command?'Configured':'Available'];
     }
     const entries=cfg.hooks?.PermissionRequest?.flatMap(x=>x.hooks||[]);
     const command=entries?.find(x=>x.command?.includes('/hook.cjs" '+name))?.command;
     return [name,!command?'Available':command.endsWith('--interactive')?'Interactive':'Configured'];
   }catch{return [name,'Check settings']}
 });
 states.push(['T3',paused('T3')?'Off':t3]);
 return states.map(a=>a.join('\t')).join('\n');
}
module.exports={status,paused};
if(require.main===module){
if(process.argv.includes('--upgrade')&&!status('').includes('Claude\tInteractive'))process.exit(0);
if(selected==='T3')pause('T3',remove);
for(const [provider,file] of providers){
 if(selected&&provider!==selected)continue;
 if(!providerPresent(provider,file)){if(selected)process.exitCode=2;continue}
 if(remove&&!fs.existsSync(file)){if(selected)pause(provider,true);continue}
 try{
 const localHook=path.join(__dirname,'hook.cjs');
 const hookPath=(fs.existsSync(localHook)?localHook:path.join(base,'hook.cjs')).replaceAll('\\','/');
 const cmd='node "'+hookPath+'" '+provider+(interactive&&(provider==='Codex'||provider==='Claude')?' --interactive':'');
 const handler={type:'command',command:cmd,timeout:provider==='Codex'||provider==='Claude'?55:30};
 if(provider==='VSCode'){
   if(remove){
     if(fs.existsSync(file))fs.unlinkSync(file);
     if(selected||!remove)pause(provider,true);
     console.log(provider,'unlinked',file);
     continue;
   }
   fs.mkdirSync(path.dirname(file),{recursive:true});
   const config={version:1,hooks:{UserPromptSubmit:[handler],PreToolUse:[handler],PostToolUse:[handler],Stop:[handler]}};
   const tmp=file+'.relay-'+process.pid;
   fs.writeFileSync(tmp,JSON.stringify(config,null,2)+'\n',{flag:'wx'});fs.renameSync(tmp,file);
   pause(provider,false);
   console.log(provider,'configured',file);
   continue;
 }
 const original=fs.existsSync(file)?fs.readFileSync(file,'utf8'):'{}';
 const config=JSON.parse(original.replace(/^\uFEFF/,''));
 if(provider==='Antigravity'){
   delete config.ParthAgentRelay;
   if(!remove){
     config.ParthAgentRelay={
       enabled:true,
       SessionStart:[handler],
       PreInvocation:[handler],
       PreToolUse:[{matcher:'ask_question',hooks:[handler]}],
       PostToolUse:[{matcher:'ask_question',hooks:[handler]}],
       Stop:[handler]
     };
   }
 }else if(provider==='Cursor'){
   config.version=config.version||1;
   const hooks=config.hooks??={};
   for(const e of ['beforeSubmitPrompt','beforeShellExecution','afterAgentResponse','stop']){
     const entries=(hooks[e]||[]).filter(h=>!(h.command?.includes('/hook.cjs" Cursor')));
     if(!remove)entries.push({command:cmd,timeout:30});
     if(entries.length)hooks[e]=entries;else delete hooks[e];
   }
 }else{
   const hooks=config.hooks??={};
   for(const e of ['UserPromptSubmit','PermissionRequest','PostToolUse','Stop',...(provider==='Claude'?['Notification','PreToolUse']:['Interrupt'])]){
     const entries=(hooks[e]||[]).filter(g=>!(g.hooks?.length===1&&g.hooks[0].command?.includes('/hook.cjs" '+provider)));
     if(e==='PreToolUse'){
       if(!remove&&interactive)entries.push({matcher:'^AskUserQuestion$',hooks:[{...handler,timeout:120}]});
     }else if(!remove)entries.push({hooks:[handler]});
     if(entries.length)hooks[e]=entries;else delete hooks[e];
   }
 }
 if(fs.existsSync(file))fs.copyFileSync(file,file+'.relay-backup-'+Date.now(),fs.constants.COPYFILE_EXCL);
 const tmp=file+'.relay-'+process.pid;
 fs.writeFileSync(tmp,JSON.stringify(config,null,2)+'\n',{flag:'wx'});fs.renameSync(tmp,file);
 if(selected||!remove)pause(provider,remove);
 console.log(provider,remove?'unlinked':'configured',file);
 }catch(e){console.error(provider,e.message);process.exitCode=1;}
}
}
