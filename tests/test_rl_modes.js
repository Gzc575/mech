// Run with node tests/test_rl_modes.js. Synthetic graph, no controller or IO.
const assert=require('node:assert/strict');
const path=require('node:path');
const fs=require('node:fs');
const src=fs.readFileSync(path.join(__dirname,'../界面/程序示教/rl-project.js'),'utf8');
const compile=require('node:vm').runInNewContext(src+'\nrlModules');
const nodes=[{id:1,kind:'branch_by_msg'},{id:2,kind:'move',release:true},{id:3,kind:'move',release:true}];
const raw=[{t:'GOTO S1;'},{id:1,t:'stepId=1;'},{id:1,t:'GOTO S2;'}];
for(const id of [2,3]){
 for(const t of ['stepId='+id+';','SetDO(grip,false);','WaitUntil(released==true);','holding=false;','GOTO S1;']){
  raw.push({id,t,key:t.startsWith('SetDO')?'grip':''});
 }
}
function program(cabRun){
 return compile({nodes},raw,['locked'],{map:{},cabRun}).map(r=>r.t.trim()).join('\n');
}
for(const [mode,count] of [['step',1],['cycle',2],['flow',0]]){
 const rl=program(mode);
 assert.match(rl,/RETURN;\n\/\/ GZC execution:/);
 assert.equal(rl.split('Pause;').length-1,count);
 if(mode==='step')assert.match(rl,/IF \(stepId>0\)\nPause;\nENDIF\nENDWHILE/);
 if(mode==='cycle')assert.equal(rl.split('GzcRelease();\nIF (gripOK!=true)\nRETURN;\nENDIF\nstepId=1;\nPause;').length-1,2);
}
assert.throws(()=>program('bad'));
console.log('RL modes PASS');
