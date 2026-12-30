function installProgram(DATA,scene,state){
const {draw,rad}=scene;
let device=null,readingVars=false;
const names=Object.fromEntries(DATA.nodes.map(x=>[x.id,x.name])),rates={5:1,10:3,25:5,30:5,40:5,50:8,60:8,80:8,100:10};
const defs={GzcGrip:'夹具 DO',GzcGripped:'抓取到位 DI',GzcReleased:'释放到位 DI',GzcTool:'工具坐标系',GzcBase:'工件坐标系 · 基座',GzcCellReady:'运行许可 DI'};
const branchNode=DATA.nodes.find(n=>n.kind==='branch_by_msg');
if(branchNode)Object.assign(defs,{GzcRouteA:'PLC · DI A',GzcRouteB:'PLC · DI B'});
for(const ref of DATA.bindings){
 const m=ref.match(/^Gzc(Notify|Ack|DO|DI)(\d+)$/);
 if(m)defs[ref]=({Notify:'通知 DO',Ack:'应答 DI',DO:'输出 DO',DI:'输入 DI'})[m[1]]+' · '+m[2];
}
for(const k of Object.keys(defs))if(!DATA.bindings.includes(k))delete defs[k];
for(const ref of new Set(DATA.source.match(/GzcRef\d+/g)))defs[ref]='构型参考点 · '+names[ref.slice(6)]+' / '+ref.slice(6);
const waitNames={continue:'触发后立即继续',exposure:'曝光完成后继续',finish:'等待识别完成'};
const defaultCaptures=Object.fromEntries(DATA.nodes.filter(n=>n.kind==='visual_look').map(n=>[n.id,{mode:'exposure',timeout:5}]));
let cfg={captures:defaultCaptures,locks:DATA.locks,ip:'',port:50000,timeout:30,wait:5,active:1,speed:{},map:{},extra:[],job:Object.fromEntries(DATA.jobs.map(x=>[x.job,x.job]))},edits=[],vars=null,modified=null;
let lines=[],rows=[],steps=[],selected=0,fold=true,pos=-1,running=false,held=false,anim=null,continuous=false,historyList=[],outputs={},actual=-1;
if(state){
 cfg=state.cfg;cfg.captures??={};vars=state.vars;fold=state.fold;
 $('rate').value=state.rate;
 for(const id of state.hidden)$(id).click();
}
const runNames={step:'流程单步',cycle:'单循环',flow:'连续运行'};
if(!Object.hasOwn(runNames,cfg.cabRun))cfg.cabRun='step';
$('cabRun').onchange=e=>{
 const v=e.target.value;
 if(change(()=>cfg.cabRun=v)){
  select(0);
  say((v==='step'?'每个 Viz 步骤完成后暂停':v==='cycle'?'确认放料后暂停，再启动时继续原流程':'按工程分支持续执行')+' · 请重新导出并核对柜内程序');
 }
 $('cabRun').value=cfg.cabRun;
};
cfg.source??='vision';cfg.scheme??='pair';cfg.signal??='manual';
const sourceKey=()=>cfg.source==='vision'?DATA:DATA.variants?.[cfg.source];
function syncSources(){
 $('pickSource').value=cfg.source;
 $('signal').value=cfg.signal;
 $('scheme').value=cfg.scheme;
 $('portA').value=cfg.portA??'';$('portB').value=cfg.portB??'';
 $('labelA').textContent=cfg.scheme==='pair'?'A · 出口 0':'A · 触发';
 $('labelB').textContent=cfg.scheme==='pair'?'B · 出口 1':'B · 选择';
 $('route').hidden=!branchNode||cfg.signal!=='manual'||embedded||mode!=='live';
 $('routeSettings').hidden=$('plc-config').hidden=!branchNode;
 $('pickSource').hidden=embedded||mode!=='live';
 if(branchNode){
  $('plc-title').textContent=branchNode.name+' · '+branchNode.id;
  for(let i=0;i<2;i++){
   const dest=branchNode.ports[i]?.[0];
   $('route').options[i+1].textContent='模拟 '+i+' → '+(names[dest]||dest);
  }
 }
}
const captureKey='gzc.rl.capture.'+DATA.project+'.'+DATA.digest;
if(!embedded){
 try{
  const saved=JSON.parse(localStorage.getItem(captureKey)||'{}');
  for(const n of DATA.nodes){
   const x=saved[n.id];
   if(n.kind==='visual_look'&&x&&['viz',...Object.keys(waitNames)].includes(x.mode)&&
      !(n.eyeInHand&&x.mode==='continue')&&Number.isInteger(x.timeout)&&x.timeout>=1&&x.timeout<=65535)
    cfg.captures[n.id]=x;
  }
 }catch{}
}
function rememberCaptures(){
 if(!embedded)try{localStorage.setItem(captureKey,JSON.stringify(cfg.captures))}
 catch{say('仅本次有效，未能记住拍照设置')}
}
const vendorVars=()=>JSON.parse(new TextDecoder().decode(vendorBytes(DATA,'Variables_List/var.json')));
const fmt=i=>(lines[i]?.file==='main.mod'?'':(lines[i]?.file||'').replace('.mod','')+' ')+'L'+String(lines[i]?.no||i+1).padStart(3,'0'),esc=s=>String(s).replaceAll('&','&amp;').replaceAll('<','&lt;').replaceAll('>','&gt;').replaceAll('"','&quot;');
const label=(t,field)=>'<label>'+t+'</label>'+field;
function input(id,val,placeholder=''){return '<input id="'+id+'" value="'+esc(val)+'" placeholder="'+esc(placeholder)+'" autocomplete="off">'}
function choice(id,a,v){return '<select id="'+id+'">'+Object.entries(a).map(([k,t])=>'<option value="'+k+'" '+(v==k?'selected':'')+'>'+esc(t)+'</option>').join('')+'</select>'}
function log(t){let li=document.createElement('li');li.textContent=t;$('log').prepend(li);historyList.unshift(t);if(historyList.length>500)historyList.pop();if($('log').children.length>20)$('log').lastChild.remove()}
const ident=s=>/^[A-Za-z_][A-Za-z0-9_]{0,30}$/.test(s);
const review=DATA.source.match(/\/\/ GZC_OFFLINE_ONLY (.+)/)?.[1];
function missing(){
 let m=Object.keys(defs).filter(k=>!cfg.map[k]).map(k=>defs[k]);
 if(!/^(\d{1,3}\.){3}\d{1,3}$/.test(cfg.ip)||cfg.ip.split('.').some(x=>+x>255||String(+x)!==x)||[0,127].includes(+cfg.ip.split('.')[0])||+cfg.ip.split('.')[0]>=224)m.unshift('Vision IPv4');
 if(!DATA.vendor)m.push('厂家 2.2.2 接口');
 const used=Object.values(cfg.map).filter(Boolean).map(v=>v.toLowerCase());
 if(new Set(used).size!==used.length||cfg.extra.some(x=>used.includes(x.name.toLowerCase())))m.push('信号或参考点重名');
 if(cfg.cabRun==='cycle'&&!DATA.nodes.some(n=>n.release))m.push('未识别到放料步骤，无法单循环');
 if(review)m.unshift(review);
 return m;
}
function build(){
 let blocked=missing(),a=[],id=0,lock=0,entryGuard=false;
 const put=(...v)=>v.forEach(t=>a.push({id,t:'    '+t}));
 const reject=t=>put('IF ('+t+')','    GOTO Failed;','ENDIF');
 function verifyPath(){
  for(let j=0;j<6;j++)reject('sol.robax['+(j+1)+']<'+(DATA.limits[0][j]/rad).toFixed(6)+' || sol.robax['+(j+1)+']>'+(DATA.limits[1][j]/rad).toFixed(6));
  if(!cfg.locks.some(Boolean))return;
  put('sampleIndex=0;','WHILE (sampleIndex<=32)');
  for(const j of [2,3,5])put('    gq'+j+'=(axes.robax['+j+']+(sol.robax['+j+']-axes.robax['+j+'])*sampleIndex/32.0)*0.0174532925199433;');
  const tests=['0.2-1.17*sin(gq2)+1.216*cos(gq3-gq2)+0.17*sin(gq3-gq2)','sin(gq3+1.4318939649)','sin(gq5)'];
  cfg.locks.forEach((rule,j)=>{
   if(!rule)return;
   const b='branch'+j;
   put('    IF (sampleIndex==0)','        '+b+'='+tests[j]+';','    ENDIF','    IF ('+(rule===1?'holding==true && ':'')+b+'*('+tests[j]+')<=0)','        GOTO Failed;','    ENDIF');
  });
  put('    sampleIndex=sampleIndex+1;','ENDWHILE');
 }
 for(let line of sourceKey().source.split('\n')){
  let tag=line.match(/^\s*S(\d+):/);
  if(tag)id=+tag[1];
  if(/Failed:|Done:/.test(line))id=0;
  if(line.startsWith('//'))continue;
  if(line.includes('REVIEW ONLY')){entryGuard=true;a.push({id:0,t:'    // '+(blocked.length?'配置不完整 · 入口锁定':'待柜内编译及现场验证')});continue}
  if(entryGuard){
   if(line.trim()!=='RETURN;')throw Error('柜内模板入口与版本不匹配');
   entryGuard=false;
   if(!blocked.length)continue;
  }
  if(DATA.bindings.includes('GzcGrip')&&line.includes('holding=false;')&&!id){
   a.push({id,t:'    IF (GzcReleased!=true || GzcGripped==true)'},{id,t:'        RETURN;'},{id,t:'    ENDIF'});
  }
  if(line.includes('VAR int packets;'))put('VAR int sampleIndex;',...['gq2','gq3','gq5','branch0','branch1','branch2'].map(n=>'VAR double '+n+';'));
  if(line.includes('sol=CalcJointT')){put(line.trim());const begin=a.length;verifyPath();for(let k=begin;k<a.length;k++)a[k].key='check';continue}

  if(DATA.bindings.includes('GzcGrip')&&line.includes('IF (GzcCellReady!=true)')&&id)reject('holding==true && (GzcGripped!=true || GzcReleased==true)');
  if(line.includes('sin(')&&line.includes('axes.robax')){
    lock=2;continue;
  }
  if(lock){lock--;continue}
  if(tag)line+='  // '+String(names[id]).replace(/[\r\n\u2028\u2029]/g,' ');
  line=line.replace('MM_Init_Socket("MM_Socket",10)','MM_Init_Socket("MM_Socket",'+cfg.timeout+')').replaceAll('GzcTimeout',cfg.wait)
    .replace(/MM_(Start_Vis|Get_VisData)\((\d+)/g,(_,fn,j)=>'MM_'+fn+'('+cfg.job[j])
    .replace(',v50,',',v'+(cfg.speed[id]||50)+',');
  if(line.includes('MM_Status!=1102'))line=line.replace('MM_Status!=1102','MM_CMD!=101 || MM_Status!=1102');
  const grip=line.includes('SetDO(GzcGrip,');
  if(grip&&!cfg.active)line=line.replace(/true|false/,x=>x==='true'?'false':'true');
  if(grip||line.includes('SetDO(GzcNotify')&&line.includes(',true)')||/^\s*Move/.test(line))a.push({id,t:'    IF (GzcCellReady!=true)'},{id,t:'        GOTO Failed;'},{id,t:'    ENDIF'});
  if(grip){
   let grab=line.includes(cfg.active?'true':'false');
   a.push({id,t:'    IF ('+(grab?'GzcReleased!=true || GzcGripped==true':'GzcGripped!=true || GzcReleased==true')+')'},{id,t:'        GOTO Failed;'},{id,t:'    ENDIF'});
  }
  const key=/IF \(idx\d+>total\d+\)/.test(line)?'empty':grip?'grip':/^\s*Move/.test(line)?'move':line.includes('MM_Start_Vis(')?'look':line.includes('MM_Get_VisData(')?'read':line.includes('stepId=')?'logic':line.includes('MM_Init')?'ip':'';
  a.push({id,t:line,key});
  if(key==='logic'&&id)for(const ex of cfg.extra.filter(x=>x.id===id)){
   reject('GzcCellReady!=true');a.push({id,key:'do',ex,t:'    SetDO('+ex.name+','+ex.value+');'});
  }
 }
 for(const l of a)l.t=l.t.replace(/\bGzc\w+\b/g,x=>cfg.map[x]||x);
 return rlModules(DATA,a,blocked,cfg)
}
const src=$('source');
let mode=embedded?'strict':'live',repeat=-1,round=1,token=0,pending=false,liveCount=0,onlineRows=[],fresh={},failed=false;
$('playMode').value=mode;
const sequence=()=>mode==='live'?onlineRows:mode==='traverse'?DATA.traversal:DATA.seq;
function mapSteps(){
 steps=[];repeat=-1;
 const find=(id,key)=>lines.findIndex(l=>l.id===id&&l.key===key);
 const locate=(id,i)=>fold?find(id,'call'):i;
 let number=0;
 for(const [id,name,q,kind] of sequence()){
  if(mode==='strict'&&number===DATA.repeat)repeat=steps.length;
  number++;
  const grip=name==='GRAB'||name==='DROP';
  if(!grip)lines.forEach((l,i)=>{if(l.id===id&&l.ex)steps.push({id,name:l.t.trim(),line:locate(id,i),ex:l.ex})});
  const key=grip?'grip':kind==='empty'?'empty':q?'move':kind==='visual_look'?'look':kind==='check_look'?'read':'logic';
  let line=find(id,key);if(line<0)throw Error('步骤缺少映射 '+id);
  steps.push({id,name,kind,q:q?.map(x=>x*rad),line:locate(id,line)});
 }
}
function render(keep=true){
 $('cabRun').value=cfg.cabRun;
 lines=build();
 if(!keep)onlineRows=[];
 mapSteps();
 const find=(id,key)=>lines.findIndex(l=>l.id===id&&l.key===key);
 const frag=document.createDocumentFragment();
 rows=lines.map(({id,t,key},i)=>{
  if(fold&&lines[i].file!=='main.mod')return null;
  const row=document.createElement('div');row.className='row';
  let text=esc(t).replace(/^(\s*)(GLOBAL PROC|VAR|IF|WHILE|GOTO|RETURN|MoveAbsJ|MoveL|SetDO|WaitUntil|MM_\w+)/,'$1<span class="kw">$2</span>').replace(/(\/\/.*)$/,'<span class="arg">$1</span>');
  row.title=lines[i].file+' · '+fmt(i);
  row.innerHTML='<span class="gutter">'+lines[i].no+'</span><button class="code">'+text+'</button>';row.onclick=()=>select(i);row.ondblclick=()=>seek(i);frag.append(row);return row;
 });
 src.replaceChildren(frag);
 $('line-count').textContent=(fold?lines.filter(l=>l.file==='main.mod').length:lines.length)+' 行 · '+(mode==='live'?'实时取点':repeat>=0?'循环回放':steps.length+' 步');$('format').textContent='RL · '+(fold?'主程序':'全部生成模块');
 $('fold').textContent=fold?'完整正文':'主程序';$('undo').disabled=!edits.length;
 $('missing').textContent=missing().length?'柜内待配置 '+missing().length+' 项':'待柜内编译验证';
 if(review){
  $('missing').textContent='仅离线 · 核对 Viz 组合引用';
  $('missing').title=review;
 }
 $('report').textContent=missing().length?'尚缺 '+missing().join('、'):'变量已填写。需核对模块版本、信号、参考构型及路径。';
 if(!keep)reset();
 selected=Math.max(0,Math.min(selected,lines.length-1));
 if(fold&&!rows[selected])selected=Math.max(0,find(lines[selected].id,'call'));
 if(keep&&actual>=0)actual=steps[pos+(anim?1:0)]?.line??-1;
 highlight();
}
function highlight(){
 src.querySelectorAll('.located,.current').forEach(r=>r.classList.remove('current','located'));
 $('tab').textContent=lines[actual>=0?actual:selected]?.file||'main.mod';
 rows[selected]?.classList.add('located');rows[actual]?.classList.add('current');
 $('counter').textContent=actual<0?'—':fmt(actual);
}
function showLine(i){const r=rows[i];if(!r)return;let a=r.getBoundingClientRect(),b=src.getBoundingClientRect();if(a.top<b.top||a.bottom>b.bottom)src.scrollTop+=a.top-b.top-b.height*.32}
function say(t){$('detail').textContent=t}
function change(fn){if(device)return false;if(running||pending||anim||modified!==null){say('请先复位并结束正文编辑');return false}edits.push(structuredClone(cfg));fn();render(false);return true}
function select(i){
 selected=i;const l=lines[i],id=l.id;
 $('tab').textContent=l.file;
 highlight();$('motion-line').textContent=fmt(i);$('instruction-meaning').hidden=false;
 const out=$('fields');out.innerHTML='';
 let title=names[id]||'程序设置',help='根据已保存的 Viz 工程连线执行。';
 const nodeInfo=DATA.nodes.find(x=>x.id===id);
 if(nodeInfo?.kind==='branch_by_msg'){
  title=nodeInfo.name;help='等待 PLC 选择。没有信号时不会默认走出口 0。';
  out.innerHTML='<button id="openPLC">配置分支</button>';
  $('openPLC').onclick=()=>$('routeSettings').click();
 }else if(nodeInfo?.kind==='vision_result_used_up'){
  title=nodeInfo.name;help='检查 '+names[nodeInfo.selected]+' 的本批可用点。未用尽 → '+(names[nodeInfo.ports[0]?.[0]]||'结束')+'，用尽 → '+(names[nodeInfo.ports[1]?.[0]]||'结束');
 }else if(l.key==='ip'||l.t.includes('MM_Socket')){
  title=cfg.source==='vision'?'Vision 通信设置':'Viz 标准接口';help='仿真留空使用本机 Vision，填写 IP 后使用标准接口。柜内需配置通信地址。另存变量文件后，IP 和端口写入 MM_Socket。';
  if(cfg.source!=='vision')help='201 启动 Viz，按消息分支发送 203，205 获取工具位姿。'+sourceKey().plans.map((p,i)=>'出口 '+i+' · 步骤 '+p.sent.join('、')).join(' / ');
  out.innerHTML=label('标准接口地址',input('ip',cfg.ip,cfg.source==='vision'?'留空使用本机 Vision':'填写 Viz 接口 IP'))+'<div class="fields"><div>'+label('端口',input('port',cfg.port))+'</div><div>'+label('MTime',input('timeout',cfg.timeout))+'</div></div><button id="apply">更新指令</button>';
  $('apply').onclick=()=>{let ip=$('ip').value.trim(),port=+$('port').value,timeout=+$('timeout').value;if(![port,timeout].every(x=>Number.isInteger(x)&&x>0&&x<=65535))return say('端口与超时应为有效正整数');if(change(()=>Object.assign(cfg,{ip,port,timeout})))log('已更新通信配置')};
 }else if(!l.ex&&lines.some(x=>x.id===id&&['look','read'].includes(x.key))){

  const line=lines.find(x=>x.id===id&&['look','read'].includes(x.key));
  const j=line.job??+Object.keys(cfg.job).find(k=>cfg.job[k]===Number(line.t.match(/\((\d+)/)[1]));
  const job=DATA.jobs.find(x=>x.job===j);
  title=line.key==='look'?'触发拍照':'获取视觉结果';help='柜内通过 '+(line.key==='look'?'MM_Start_Vis 触发':'MM_Get_VisData 读取')+' Mech-Vision 工程 '+cfg.job[j]+(mode==='live'?(cfg.ip?'。按 101 / 102 获取新结果。':'。仿真直接运行本机 Vision 工程。'):mode==='strict'?'。每次重拍从本轮第 1 点开始。':'。遍历本批 '+job.poses.length+' 点。');
  const capture=line.key==='look',node=DATA.nodes.find(n=>n.id===id),option=cfg.captures[id]||{mode:'viz',timeout:5};
  const modes={viz:'跟随 Viz · '+waitNames[node.waitMode||'continue'],...waitNames};
  if(node.eyeInHand)delete modes.continue;
  if(capture)help=cfg.ip?'标准接口以 1102 为准，曝光后继续需在 Vision 开启拍照完成再返回。':'按登记号调用本机 Vision，工程名须匹配。曝光后可先移动，检查或接近抓取点时再取结果。';
  out.innerHTML=(capture?label('拍照等待方式',choice('captureMode',modes,option.mode))+label('本机等待超时（秒）',input('captureTimeout',option.timeout)):'')+
    label('Vision 工程',choice('vision',{[j]:job.name},j))+label('登记编号',input('job',cfg.job[j]))+'<button id="apply">更新指令</button>';
  if(capture){
   const apply=$('apply');
   apply.style.marginTop='8px';
   $('captureTimeout').after(apply);
  }
  $('apply').onclick=()=>{
    const n=+$('job').value;
    if(!Number.isInteger(n)||n<1||n>999||Object.keys(cfg.job).some(k=>+k!==j&&cfg.job[k]===n))return say('请核对左右工程编号');
    const timeout=capture?+$('captureTimeout').value:5;
    if(!Number.isInteger(timeout)||timeout<1||timeout>65535)return say('等待超时应为 1 至 65535 秒的整数');
    const measure=capture?$('captureMode').value:'viz';
    if(change(()=>{cfg.job[j]=n;if(capture)cfg.captures[id]={mode:measure,timeout}})){
      select(lines.findIndex(x=>x.id===id&&x.key===l.key));
      if(capture){
       const message=names[id]+' · '+modes[measure]+' · '+timeout+' 秒';
       log(message);say('已更新 '+message);rememberCaptures();
      }
    }
  };
 }else if(l.key==='grip'||(l.key!=='call'&&l.t.includes('SetDO'))||l.ex){
  title='夹具与输出';help='夹具动作需等待实际 DI 反馈。未设置输出及反馈点位时不生成可执行模块。';
  if(l.ex){out.innerHTML='<button id="remove">删除此 DO</button>';$('remove').onclick=()=>{if(change(()=>cfg.extra=cfg.extra.filter(x=>x!==l.ex)))select(selected)}}
  else $('io').open=true;
 }else if(lines.some(x=>x.id===id&&x.key==='move')){
  help=(cfg.source==='vision'?'':nodeInfo.send?'Viz 返回 · ':'RL 生成 · ')+'Viz 步骤 '+id+' · 修改速度会作用于此节点的每次执行。构型由柜内示教参考点指定。';
  out.innerHTML=label('运动速度',choice('speed',Object.fromEntries(Object.keys(rates).map(x=>[x,'v'+x+' · 关节 '+rates[x]+'%'])),cfg.speed[id]||50))+label('参考点 robtarget',input('ref',cfg.map['GzcRef'+id]||'','GzcRef'+id))+'<button id="apply">更新指令</button>';
  $('apply').onclick=()=>{const sp=+$('speed').value,r=$('ref').value.trim();if(r&&!ident(r))return say('参考点名称无效');if(change(()=>{cfg.speed[id]=sp;cfg.map['GzcRef'+id]=r})){settings();log('步骤 '+id+' 已更新')}};
 }
 $('inspect-title').textContent=title;$('meaning-text').textContent=help;
}
function settings(){
 syncSources();
 $('rules').innerHTML=['不翻肩','不翻肘','不翻腕'].map((t,i)=>label(t,choice('lock'+i,['不限制','持有工件时','整个执行过程'],cfg.locks[i]))).join('')+'<p>运动前分 32 段检查关节插值构型。直线中间路径和碰撞仍需控制柜验证。</p>';
 for(let i=0;i<3;i++)$('lock'+i).onchange=e=>{let v=+e.target.value;if(!change(()=>cfg.locks[i]=v))e.target.value=cfg.locks[i];else log('已更新关节约束')};
 $('gripper').innerHTML=label('抓取有效电平',choice('polarity',['低电平','高电平'],cfg.active))+label('反馈超时 · 秒',input('wait',cfg.wait))+'<p>单路保持型夹具 · 两路到位反馈高有效</p>';
 $('bind').innerHTML='<button id="endpoint">设置 Vision 通信</button>';
 $('endpoint').onclick=()=>{let i=lines.findIndex(l=>l.key==='ip');select(i);showLine(i);$('inspector').scrollTop=0};
 for(const [k,t] of Object.entries(defs)){
  const box=/Grip|Released/.test(k)?$('gripper'):$('bind');
  box.insertAdjacentHTML('beforeend',label(t,input(k,cfg.map[k]||'',k)));
  $(k).onchange=e=>{let val=e.target.value.trim();if(val&&(!ident(val)||Object.keys(cfg.map).some(n=>n!==k&&cfg.map[n].toLowerCase()===val.toLowerCase())||cfg.extra.some(x=>x.name.toLowerCase()===val.toLowerCase()))){say('信号名无效或重复');e.target.value=cfg.map[k]||'';return}if(!change(()=>cfg.map[k]=val))e.target.value=cfg.map[k]||''};
 }
 $('wait').onchange=e=>{let n=+e.target.value;if(!Number.isInteger(n)||n<1||n>600||!change(()=>cfg.wait=n))e.target.value=cfg.wait};
 $('polarity').onchange=e=>{let v=+e.target.value;if(!change(()=>cfg.active=v))e.target.value=cfg.active};
}
$('routeSettings').onclick=()=>{$('cab').open=true;$('plc-config').scrollIntoView({block:'nearest'})};
for(const key of ['signal','scheme','portA','portB'])$(key).onchange=e=>{
 const value=e.target.value.trim();
 if(key.startsWith('port')&&value&&!/^\d{1,5}$/.test(value)){say('请填写 DI 点号');syncSources();return}
 if(change(()=>cfg[key]=value)){$('route').value='0';select(selected)}
 syncSources();
};
$('pickSource').onchange=e=>{
 const source=e.target.value;
 const variant=source==='vision'?DATA:DATA.variants?.[source];
 if(!variant?.source){say(variant?.error||'请重新读取 Viz 工程');syncSources();return}
 if(change(()=>cfg.source=source)){
  log('取点来源 · '+$('pickSource').selectedOptions[0].textContent);
  select(Math.max(0,lines.findIndex(l=>l.key==='ip')));
  if(source!=='vision')$('inspector').scrollTop=0;
 }
 syncSources();
};
$('setup').onclick=()=>{$('cab').open=true;$('cab').scrollIntoView({block:'nearest'});$('inspector').scrollTop=$('cab').offsetTop-$('inspector').offsetTop};
$('insert').onclick=()=>{
 if(running||pending||anim||modified!==null)return say('请复位后插入');
 const id=lines[selected].id||DATA.seq[0][0];
 $('inspector').scrollTop=0;$('inspect-title').textContent='插入指令';$('meaning-text').textContent='DO 在所选 Viz 节点入口执行，每次经过此节点都会执行。抓取和释放已随工程生成，可修改映射。';
 $('fields').innerHTML=label('指令',choice('kind',['设置 DO','夹具控制','Vision 通信','关节约束'],0))+label('执行节点',choice('where',names,id))+label('柜内 DO 名称',input('pin','','例如 do8'))+label('输出值',choice('level',['0','1'],1))+'<button id="add">插入 DO</button>';
 $('kind').onchange=e=>{const n=+e.target.value;if(!n)return;if(n===2){$('endpoint').click();return}select(selected);const el=$(n===1?'io':'locks');el.open=true;el.scrollIntoView({block:'nearest'})};
 $('add').onclick=()=>{let name=$('pin').value.trim(),id=+$('where').value,value=!!+$('level').value;
 if(!ident(name)||Object.values(cfg.map).some(x=>x.toLowerCase()===name.toLowerCase())||Object.keys(defs).some(x=>x.toLowerCase()===name.toLowerCase()))return say('请填写独立的 DO 信号名');
 const ex={name,id,value};if(change(()=>cfg.extra.push(ex))){fold=false;render();select(lines.findIndex(l=>l.ex===ex));showLine(selected);log('已插入 '+name)}};
};
window.pauseBoard=()=>{if(device){restoreSimulation(true);return}if(running)stop();if(mode==='live')reset()};
function reset(){
 $('detail').style.color='';
 cancelAnimationFrame(frameId);
 if(!embedded)tell('stop-live');
 token++;pending=false;round=1;liveCount=0;failed=false;fresh={};
 if(mode==='live'){onlineRows=[];steps=[]}
 scene.setPlan(sequence());
 running=false;anim=null;continuous=false;pos=actual=-1;held=false;outputs={};scene.clear();$('tag').textContent='Viz · NB80-50/2.6';draw(DATA.start);$('state').textContent='就绪';$('run').textContent='运行仿真';$('stop').disabled=true;$('step').disabled=false;
 say(mode==='live'?(cfg.source!=='vision'?'Viz 标准接口 · '+(cfg.ip||'请配置通信地址'):cfg.ip?'实时 Vision · 标准接口 '+cfg.ip:'实时 Vision · 运行本机工程，虚拟图像请在 Vision 中确认'):DATA.noSnapshot?'无匹配快照 · 请选择实时 Vision 或重新读取 Viz':mode==='traverse'?'遍历测试 · 逐点消耗快照':repeat>=0?'按 Viz 流程 · 重拍后从快照第 1 点开始，循环至暂停':'按 Viz 流程 · 离线快照');highlight()
}
function stop(){
 cancelAnimationFrame(frameId);
 running=continuous=false;$('state').textContent='已停止';$('stop').disabled=true;$('step').disabled=false;$('run').textContent='运行仿真';
}
function branch(q){let b=q[1],c=q[2],t=c-b;return [.2-1.17*Math.sin(b)+1.216*Math.cos(t)+.17*Math.sin(t),Math.sin(c+Math.atan2(1.216,.17)),Math.sin(q[4])]}
function check(a,b){
 const signs=branch(a);
 for(let j=1;j<=32;j++){
  const q=a.map((x,i)=>x+(b[i]-x)*j/32),f=branch(q);
  for(let k=0;k<3;k++)if((cfg.locks[k]===2||cfg.locks[k]===1&&held)&&signs[k]*f[k]<=0)return '不翻'+'肩肘腕'[k]+'约束';
  if(q.some((x,i)=>x<DATA.limits[0][i]-1e-7||x>DATA.limits[1][i]+1e-7))return '关节超限';
 }
}
function progress(){
 return mode==='live'?'实时 · '+(liveCount+pos+1)+' 步':repeat>=0?'第 '+round+' 轮':(pos+1)+' / '+steps.length;
}
function reflect(x){
 if(x.name==='GRAB'||x.name==='DROP'){held=x.name==='GRAB';outputs[cfg.map.GzcGrip||'夹具']=held?cfg.active:1-cfg.active}
 if(x.ex)outputs[x.ex.name]=Number(x.ex.value);
}
function seek(i){
 if(device)return;
 if(modified!==null||pending)return;
 stop();
 const row=lines[i],id=row.id;
 if(mode==='live'){say('实时模式只定位源码，不跳过拍照和前置动作');showLine(i);return}
 let at=steps.findIndex(x=>x.line===i);
 if(at<0&&id)at=steps.findIndex(x=>x.id===id);
 if(at<0){say('当前分支未经过此行，可切换到遍历测试');showLine(i);return}
 reset();let q=DATA.start;
 for(let j=0;j<=at;j++){const x=steps[j];reflect(x);if(x.q)q=x.q}
 pos=at;actual=steps[at].line;draw(q);highlight();showLine(actual);
 $('state').textContent='已定位';$('tag').textContent=held?'已持件':'空夹具';
 say('定位至 '+fmt(actual)+' · '+steps[at].name+' · 运行从下一步继续');
}
function requestNext(){
 if(pending||failed)return;
 pending=true;liveCount+=steps.length;
 onlineRows=[];steps=[];pos=-1;actual=-1;
 $('state').textContent='实时运行';
 if(!liveCount)say(cfg.source==='vision'?'正在连接 Vision':'等待 Viz 规划路径');
 tell('next',{source:cfg.source,scheme:cfg.scheme,signal:branchNode?cfg.signal:'manual',route:+$('route').value,a:cfg.portA?+cfg.portA:-1,b:cfg.portB?+cfg.portB:-1,token:++token,digest:DATA.digest,ip:cfg.ip,port:cfg.port,timeout:cfg.timeout,job:cfg.job,captures:cfg.captures,axes:scene.getJoints(),held,locks:cfg.locks});
}
window.boardReply=m=>{
 if(m.token!==token)return;
 pending=false;
 if(m.error){
  stop();failed=failed||mode==='live'&&m.op==='next';
  const key=fold?'call':m.motion==='visual_look'?'look':m.motion==='check_look'?'read':'move';
  if(m.step){
   fresh={};
   document.querySelector('.program-tabs button').click();
   actual=lines.findIndex(l=>l.id===m.step&&l.key===key);
   if(actual<0)actual=lines.findIndex(l=>l.id===m.step&&l.key==='call');
   if(actual>=0){select(actual);showLine(actual)}
  }
  const reason=(m.step?'Viz '+m.step+' · ':'')+m.error;
  $('detail').style.color=m.step?'#be2439':'';
  $('state').textContent=m.step?'执行出错':'已停止';
  say(reason);log(reason);return
 }
 if(m.pose){say('已更新 Viz 显示姿态 · 六轴读回一致，未写工程');return}
 if(!m.seq?.length){stop();failed=true;$('state').textContent='已完成';say('实时流程结束，点击重新运行可从头开始');return}
 for(const [name,poses] of Object.entries(m.fresh||{}))fresh[name]={name,poses,time:new Date().toLocaleTimeString()};
 const resultTab=document.querySelectorAll('.program-tabs button')[1];
 if(resultTab.getAttribute('aria-pressed')==='true')resultTab.click();
 if(m.seq[0][3]==='waiting'&&cfg.signal==='manual'){
  stop();$('state').textContent='等待分支信号';say('请在顶部选择出口，再点单步或运行');return
 }
 if(m.seq[0][3]==='branch_by_msg')$('route').value='0';
 onlineRows=m.seq;
 try{mapSteps();scene.setPlan(onlineRows,scene.getJoints())}catch(e){stop();failed=true;say(e.message);tell('stop-live');return}
 if(running){advance();last=performance.now();if(running&&anim)frameId=requestAnimationFrame(tick)}
};
$('playMode').onchange=e=>{
 const next=e.target.value;
 if(modified!==null||pending){e.target.value=mode;return say('请先结束编辑或复位')}
 if(DATA.noSnapshot&&next!=='live'){e.target.value=mode;return say('没有匹配的离线快照')}
 if(next==='traverse'&&!DATA.traversal?.length){e.target.value=mode;return say(DATA.traversalError||'无遍历快照')}
 if(next!=='live'&&cfg.source!=='vision'){e.target.value=mode;return say('离线快照只用于 Vision 直取，请先切回 Vision')}
 mode=next;syncSources();render(false);select(selected);
 document.querySelector('.program-tabs button').click();
};
$('restart').onclick=()=>{if(modified===null){reset();start(true)}};
$('applyViz').onclick=()=>{
 if(pending||modified!==null)return;
 if(running)stop();
 pending=true;say('正在更新 Viz 显示姿态…');
 tell('pose',{token:++token,digest:DATA.digest,axes:scene.getJoints()})
};
$('reloadViz').onclick=()=>{
 if((modified!==null||edits.length||vars)&&!confirm('重新读取会替换本页的编辑和仿真进度，继续？'))return;
 if(pending)return say('请等待当前请求结束或复位');
 stop();tell('reload',{token:++token})
};
function advance(){
 if(pos+1>=steps.length){
  if(mode==='live'){requestNext();return}
  if(repeat>=0){pos=repeat-1;round++}
 }
 const x=steps[pos+1];
 if(!x){stop();$('state').textContent='已完成';return}
 actual=x.line;highlight();showLine(actual);
 const err=x.q&&check(scene.getJoints(),x.q);
 if(err){stop();say(fmt(actual)+' · '+err+'，已阻止运动');return}
 if(mode==='live'&&x.kind==='visual_look'){
  pos++;log(fmt(actual)+' · '+x.name);say(x.name);
  if(continuous)advance();else{stop();$('state').textContent='已到位'}
  return
 }
 const duration=x.q?Math.max(.12,Math.max(...x.q.map((a,i)=>Math.abs(scene.getJoints()[i]-a)))/(DATA.max*rates[cfg.speed[x.id]||50]*.01)):.21;
 anim={x,a:scene.getJoints().slice(),duration,t:0};
 $('state').textContent=continuous?'连续仿真':'单步仿真';
 say((mode==='live'?'实时 · '+(liveCount+pos+2)+' 步':repeat>=0?'第 '+round+' 轮':(pos+2)+' / '+steps.length)+' · '+x.name+' · '+(held?'已持件':'空夹具'));
}
let last=0,frameId=0;
function tick(now){
 if(!running)return;
 const a=anim;if(!a)return;
 a.t+=Math.min(.1,(now-last)/1000)*Number($('rate').value);last=now;
 const u=Math.min(1,a.t/a.duration),x=a.x;
 if(x.q)draw(a.a.map((v,i)=>v+(x.q[i]-v)*u),true);
 if(u===1){
  reflect(x);
  pos++;anim=null;
  $('tag').textContent=(held?'已持件':'空夹具')+'　'+Object.entries(outputs).map(([k,v])=>k+'='+v).join('  ');
  log(fmt(actual)+' · '+x.name);
  if(!embedded)tell('sim-event',{detail:fmt(actual)+' · '+x.name+' · '+(held?'持件':'空夹具'),mode,project:DATA.project});
  const more=pos+1<steps.length||repeat>=0||mode==='live';
  if(continuous&&more)advance();else{stop();$('state').textContent=more?'已到位':'已完成';say(progress()+' · '+x.name+' · '+(held?'已持件':'空夹具'))}
 }
 if(running&&anim)frameId=requestAnimationFrame(tick)
}
function start(all){
 if(device)return;
 if(modified!==null)return say('请先结束正文编辑');
 if(cfg.source!=='vision'&&!cfg.ip){$('endpoint').click();return say('请先设置 Viz 标准接口地址')}
 if(DATA.noSnapshot&&mode!=='live')return say('没有匹配的快照，请选择实时 Vision 或重新读取 Viz');
 if(running){stop();return}
 if(pending)return say('等待应答，或点击复位取消');
 if(mode==='live'&&failed)return say('请点击重新运行 · '+(historyList[0]||'本轮已结束'));

 if(mode!=='live'&&repeat<0&&pos===steps.length-1)reset();
 continuous=all;running=true;$('stop').disabled=false;$('run').textContent='暂停';$('step').disabled=true;
 if(!anim)advance();else $('state').textContent='恢复仿真';
 last=performance.now();if(running&&anim)frameId=requestAnimationFrame(tick)
}
$('run').onclick=()=>start(true);$('step').onclick=()=>start(false);$('stop').onclick=stop;$('reset').onclick=()=>{reset();$('tag').textContent='Viz · NB80-50/2.6';src.scrollTop=0};
$('rate').oninput=e=>$('factor').textContent=(+e.target.value).toFixed(1)+'×';
$('fold').onclick=()=>{const pointer=actual;fold=!fold;render();if(device)actual=pointer;select(selected);showLine(actual>=0?actual:selected)};
$('undo').onclick=()=>{if(!edits.length||running||anim||modified!==null)return;cfg=edits.pop();render(false);settings();select(selected);rememberCaptures();log('已撤回')};
const text=()=>lines.map(l=>l.t).join('\n');
$('copy-source').onclick=async()=>{try{await navigator.clipboard.writeText(lines.filter(l=>l.file===$('tab').textContent).map(l=>l.t).join('\n'));log('已复制 '+$('tab').textContent)}catch{say('请在编辑正文中复制')}};
function edit(v){
 $('source-edit-tools').hidden=$('source-text').hidden=!v;src.hidden=v;modified=v?text():null;
 for(let k of ['insert','run','step','export','fold','edit-source'])$(k).disabled=v;
 if(v){$('source-text').value=modified;$('source-edit-status').textContent='可修改运动速度。其他文本可另存审核稿。';$('source-text').focus()}
}
$('edit-source').onclick=()=>{if(!running&&!anim){if(fold){fold=false;render()}edit(true)}else say('请先复位')};
$('cancel-source').onclick=()=>edit(false);
$('apply-source').onclick=()=>{
 const a=$('source-text').value.split('\n'),ss={};
 if(a.length!==lines.length||a.some((t,i)=>{if(t===lines[i].t)return false;let m=t.match(/,v(\d+),/);if(!m||!rates[m[1]]||lines[i].key!=='move'||t.replace(m[0],',v,')!==lines[i].t.replace(/,v\d+,/,',v,'))return true;ss[lines[i].id]=+m[1]})){$('source-edit-status').textContent='无法仿真任意修改，可另存审核稿';return}
 edit(false);change(()=>Object.assign(cfg.speed,ss));select(selected);
};
$('save-project').onclick=async function(){
 if(modified!==null)return say('请先应用或取消正文修改，再保存工程');
 if(vars&&!confirm('工程将包含厂家变量文件副本及通信配置，请仅分享给可信人员。继续保存？'))return;
 this.disabled=true;
 try{
  const hidden=['env','planned','walked','trail'].filter(id=>$(id).getAttribute('aria-pressed')==='false');
  const snapshot=JSON.stringify({format:'GZC-RL-1',data:DATA,state:{cfg,vars,fold,selected,rate:$('rate').value,view:scene.view(),hidden,rl:text()}});
  const file=await portableFile(snapshot);
  save(DATA.project+'-珞石RL.html',file);
  say('已请求保存离线工程 · 拷贝 HTML 文件即可打开');
 }catch(error){say('保存失败 · '+error.message)}
 finally{this.disabled=false}
};
function save(name,body){const a=document.createElement('a');a.href=URL.createObjectURL(body instanceof Blob?body:new Blob([body],{type:'text/plain;charset=utf-8'}));a.download=name;a.click();setTimeout(()=>URL.revokeObjectURL(a.href),1000)}
$('source-edit-tools').insertAdjacentHTML('beforeend','<button id="draft">另存审核稿</button>');$('draft').onclick=()=>save('GzcCell.rl.txt',$('source-text').value);
$('varFile').onchange=async e=>{
 if(device||readingVars)return;
 readingVars=true;vars=null;const f=e.target.files[0];
 try{let v=JSON.parse((await f.text()).replace(/^\uFEFF/,''));let a=v.variables.filter(x=>x.name==='mechmind_socket'&&x.type==='socketconn');if(a.length!==1||a[0].value['[0][0][0]'][2]!=='MM_Socket')throw Error();
 vars=v;log('已读取 MM_Socket 变量副本')}catch{say('变量文件未匹配 2.2.2 的 MM_Socket')}finally{readingVars=false}render()
};
function saveVars(){
 if((!vars&&!DATA.vendor)||missing().includes('Vision IPv4'))return say('请先核对厂家文件，并配置 Vision IPv4');
 const v=structuredClone(vars||vendorVars()),a=v.variables.find(x=>x.name==='mechmind_socket').value['[0][0][0]'];a[0]=cfg.ip;a[1]=cfg.port;save('var.json',JSON.stringify(v,null,2));
}
$('saveVars').onclick=saveVars;
function projectFiles(){
  if(modified!==null)throw Error('请先结束正文编辑');
  const unresolved=missing(),locked=unresolved.length>0;
  const v=vendorVars(),socket=v.variables.find(x=>x.name==='mechmind_socket').value['[0][0][0]'];
  if(vars){
   const copy=vars.variables.find(x=>x.name==='mechmind_socket').value['[0][0][0]'];
   if(copy[2]!==socket[2]||copy.length!==socket.length)throw Error('通信变量版本不符');
   socket.splice(3,socket.length-3,...copy.slice(3));
  }
  socket[0]=unresolved.includes('Vision IPv4')?'0.0.0.0':cfg.ip;socket[1]=cfg.port;
  const files={
   'Task_List/MM_Module.mod':vendorBytes(DATA,'Task_List/MM_Module.mod'),
   'Points_List/point.json':vendorBytes(DATA,'Points_List/point.json'),
   'Variables_List/var.json':JSON.stringify(v,null,2),
   'GZC/review.txt':['柜内运行方式 · '+runNames[cfg.cabRun],'ROKAE · Mech-Mind 2.2.2 · '+DATA.project,locked?'仅离线审核。main 入口 RETURN 已锁定。':'待柜内编译验证，未下发。',
    ...unresolved.map(t=>'待核对 · '+t),
    '柜内 101 等待 1102 应答。曝光后继续需在 Vision 标准接口开启拍照完成再返回 1102。该选项全局生效。本机等待超时不覆盖柜内通信超时。',
    '核对 xCore 版本、原生任务导入结构、TCP、基座和参考构型、联锁与轨迹。点位表为厂家通信缓存，固定位置在 Motion.mod。参考构型须由现场示教。',
    '按 Viz 工件或 TCP 语义核对抓取变换，避免对 Vision 输出重复施加工具偏移。离线 Vision 批次不用于柜内。'].join('\r\n'),
   'GZC/project.json':JSON.stringify({version:1,vendor:'2.2.2',digest:DATA.digest,project:DATA.project,locked,unresolved,cfg,tcp:DATA.tcp,limits:DATA.limits,
    steps:DATA.nodes.map(n=>({...n,mainLine:lines.find(l=>l.id===n.id&&l.key==='call').no}))},null,2)
  };
  for(const l of lines){
   const path='Task_List/'+l.file;
   files[path]=(files[path]||'')+l.t.trimEnd()+'\r\n';
  }
  return {files,locked}
}
$('export').onclick=()=>{
 try{
  const {files,locked}=projectFiles();
  save(DATA.project+'-RL-2.2.2-'+runNames[cfg.cabRun]+(locked?'-审核':'')+'.zip',rlZip(files));
  say(locked?'已请求导出审核工程 · 入口锁定，详见 GZC/review.txt':'已请求导出 RL 工程 · 待柜内编译验证，未下发');
 }catch(error){say('未导出 · '+error.message)}
};
function leaveBoard(op){stop();if(mode==='live')reset();tell(op)}
function deviceLock(on){
 document.body.classList.toggle('device-mode',on);
 $('cabRun').disabled=on;
 for(const id of ['fields','locks','io','cab','setup','edit-source','undo','insert','desktop-read','reloadViz','applyViz'])$(id).inert=on;
 $('sim-mode').setAttribute('aria-pressed',String(!on));
 $('real-mode').setAttribute('aria-pressed',String(on));
}
$('real-mode').onclick=async()=>{
 if(device||embedded)return;
 if(readingVars)return say('请等待变量文件读入');
 if(modified!==null)return say('请先应用或取消正文编辑');
 if(pending)return say('请等待当前 Vision 应答后切换');
 if(running)stop();
 const current=device={q:scene.getJoints().slice(),actual,fold,scroll:src.scrollTop,selected,
  state:$('state').textContent,detail:$('detail').textContent,tag:$('tag').textContent};
 deviceLock(true);
 actual=-1;highlight();
 $('robot-link-state').textContent='实机 · 等待控制柜';
 $('state').textContent='实机未连接';
 $('tag').textContent='保留仿真姿态';
 say('程序保留在本机，切换模式不会上传或启动机器人。');
 const hashes={};
 let reason=missing().length?'当前为审核稿，请返回仿真核对柜内配置。':'';
 try{
  if(!reason){
   const {files,locked}=projectFiles();
   if(locked)throw Error('当前程序入口已锁定');
   for(const [name,value] of Object.entries(files)){
    if(name.startsWith('GZC/'))continue;
    const bytes=typeof value==='string'?new TextEncoder().encode(value):value;
    const digest=await crypto.subtle.digest('SHA-256',bytes);
    hashes[name]=Array.from(new Uint8Array(digest),x=>x.toString(16).padStart(2,'0')).join('');
   }
  }
 }catch(e){reason=e.message}
 if(current===device)tell('device',{enabled:true,hashes,reason,cabRun:cfg.cabRun});
};
window.deviceAxes=q=>{
 if(!device)return;
 if(q){draw(q);device.measured=true;$('tag').textContent='实机六轴回读'}
 else $('tag').textContent=device.measured?'回读中断 · 末次姿态':'保留仿真姿态';
};
window.deviceStatus=m=>{
 if(!device)return;
 device.running=m.running;
 $('robot-link-state').textContent='实机 · '+m.state;
 $('state').textContent=m.state;
 say(m.detail);
 const ptr=m.pointer;
 const target=ptr&&m.checked?lines.findIndex(l=>l.file.toLowerCase()===ptr.file.toLowerCase()&&l.no===ptr.line):-1;
 if(target===actual&&(target<0||rows[target]))return;
 actual=target;
 if(actual>=0&&!rows[actual]){fold=false;render();actual=target}
 highlight();
 if(actual>=0)showLine(actual);
};
function restoreSimulation(hidden=false){
 const prev=device;if(!prev)return;
 if(!hidden&&prev.running&&!confirm('实机仍在运行。切回仿真不会暂停机器人，确认切换？'))return;
 device=null;deviceLock(false);tell('device',{enabled:false});
 if(prev.fold!==fold){fold=prev.fold;render()}
 actual=prev.actual;select(prev.selected);highlight();src.scrollTop=prev.scroll;
 draw(prev.q);$('state').textContent=prev.state;$('tag').textContent=prev.tag;say(prev.detail);
 $('robot-link-state').textContent=window.vizConnected?'本地仿真':'本机场景 · Viz 未连接';
 $('applyViz').disabled=!window.vizConnected;
}
$('desktop-read').onclick=()=>leaveBoard('native');
$('sim-mode').onclick=()=>{if(device)return restoreSimulation();say(mode==='live'?'实时拍照，仅仿真运动':'仿真使用 Vision 快照，未向设备写入')};
document.querySelectorAll('.program-tabs button').forEach((b,i)=>b.onclick=()=>{
 document.querySelectorAll('.program-tabs button').forEach(x=>x.setAttribute('aria-pressed',x===b));
 $('program-sheet').hidden=i!==0;const r=$('results');r.hidden=i===0;
 r.innerHTML=i===1?(mode==='live'?Object.values(fresh):DATA.jobs).map(j=>'<h3>'+esc(j.name)+' · '+j.poses.length+' 点</h3>'+esc(j.time)+(mode==='live'?(cfg.ip?' · 实时 TCP / mm':' · 本机实时 XYZ / mm'):' · 快照 XYZ / mm')+j.poses.map((v,n)=>'<p>'+(n+1)+'　'+v.slice(0,3).map(a=>(a*1000).toFixed(2)).join('　')+'</p>').join('')).join(''):historyList.map(t=>'<p>'+esc(t)+'</p>').join('')
});
$('tab').textContent='main.mod';$('robot-link-state').textContent='本地仿真';$('full-sim').hidden=true;
render(false);settings();
if(state&&state.rl!==text())throw Error('RL 正文校验失败');
$('rate').dispatchEvent(new Event('input'));
const firstLook=lines.find(l=>l.key==='look');
select(state?.selected??Math.max(0,lines.findIndex(l=>l.key==='call'&&l.id===firstLook?.id)));log(DATA.project+' · 已读取 Viz 模型与流程');if(review)log(review);if(mode!=='live')log('Vision 快照 · '+DATA.jobs.map(j=>j.name+' '+j.poses.length+' 点').join(' / '));
}
