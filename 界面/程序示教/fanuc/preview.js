'use strict';
const el=id=>document.getElementById(id);
const zeros=[0,0,0,0,0,0];
const rad=Math.PI/180;
const toModel=joints=>[joints[0],joints[1],joints[2]-joints[1],...joints.slice(3)];
const pointNames=['接近','抓取','抬起','放置'];
let model;
const demonstration=[
 [0,-20,-4,0,-35,0],[0,-4,-14,0,-46,0],[5,-24,-3,0,-27,0],[50,-14,-8,0,-38,25]
];
function generateProgram(points,name){
 const instructions=points.flatMap((point,i)=>{
  const motion=['! '+pointNames[i]+' · '+point.name,'J P['+(i+1)+'] '+(i===1?5:10)+'% FINE'];
  if(i===1)motion.push('DO[1]=ON');
  if(i===3)motion.push('DO[1]=OFF');
  return motion;
 });
 return ['/PROG '+name,'/MN',...instructions.map((op,i)=>String(i+1).padStart(4)+' : '+op+' ;'),
 '/POS',...points.flatMap(({axes},i)=>[
  'P['+(i+1)+']{','   GP1:','    UF : 0, UT : 0,',
  '    '+axes.slice(0,3).map((v,j)=>'J'+(j+1)+'='+v+' deg').join(', ')+',',
  '    '+axes.slice(3).map((v,j)=>'J'+(j+4)+'='+v+' deg').join(', '),'};'
 ]),'/END'].join('\n');
}
const example=generateProgram(demonstration.map((axes,i)=>({axes,name:'P['+(i+1)+']'})),'GZC_DEMO');

function parseProgram(text){
 const lines=text.replace(/^\uFEFF/,'').split(/\r\n?|\n/);
 const marker=name=>lines.findIndex(line=>line.trim().toUpperCase()===name);
 const mn=marker('/MN'), pos=marker('/POS'), end=marker('/END');
 const issues=[], points=new Map(), steps=[];
 if(mn<0||pos<=mn||end<=pos)return {lines,steps,issues:[{row:0,message:'LS 缺少顺序正确的 /MN、/POS 或 /END。'}]};
 const pointsText=lines.slice(pos+1,end).join('\n');
 const invalidPoints=new Map();
 for(const [,number,body] of pointsText.matchAll(/P\s*\[\s*(\d+)\s*\](?:\s*:[^{}\n]+)?\s*\{([^{}]*)\}\s*;/gi)){
  const key=Number(number);
  const matches=[...body.matchAll(/\bJ([1-6])\s*=\s*([+-]?(?:\d+(?:\.\d*)?|\.\d+))\s*deg\b/gi)];
  const duplicate=points.has(key)||invalidPoints.has(key);
  const groups=[...body.matchAll(/\bGP(\d+)\s*:/gi)];
  const axes=Array.from({length:6},(_,i)=>Number(matches.find(m=>Number(m[1])===i+1)?.[2]));
  const cleanBody=body.replace(/\bGP1\s*:/gi,'')
   .replace(/\b(?:UF|UT)\s*:\s*\d+/gi,'')
   .replace(/\bJ[1-6]\s*=\s*[+-]?(?:\d+(?:\.\d*)?|\.\d+)\s*deg\b/gi,'').replace(/[\s,]/g,'');
  const supported=groups.length===1&&groups[0][1]==='1'&&matches.length===6&&axes.every(Number.isFinite)&&!cleanBody;
  const valid=supported&&(!model||toModel(axes).every((value,i)=>value>=model.joints[i].lower&&value<=model.joints[i].upper));
  if(duplicate)invalidPoints.set(key,'重复点位');
  else if(!supported)invalidPoints.set(key,'仅可预览 GP1 的六轴关节点');
  else if(!valid)invalidPoints.set(key,'关节超出预览模型限制');
  else points.set(key,axes);
 }
 let label='';
 for(let row=mn+1;row<pos;row++){
  const line=lines[row].trim();
  if(!line)continue;
  const record=line.match(/^\s*\d+\s*:\s*(.*?)\s*;\s*$/);
  if(!record){issues.push({row,message:'无法识别指令行。'});continue;}
  const op=record[1].trim();
  if(op.startsWith('!')){label=op.slice(1).trim();continue;}
  if(!op)continue;
  const move=op.match(/^J\s+P\[\s*(\d+)\s*\]\s+(\d+(?:\.\d+)?)\s*%\s+FINE$/i);
  const io=op.match(/^DO\[\s*(\d+)\s*\]\s*=\s*(ON|OFF)$/i);
  if(move){
   const key=Number(move[1]), speed=Number(move[2]);
   const error=invalidPoints.get(key)||(!points.has(key)?'缺少点位定义':speed<=0||speed>100?'速度必须在 0–100%（不含 0）':'');
   if(error)issues.push({row,message:'P['+key+'] '+error+'。'});
   else steps.push({row,axes:points.get(key),speed,label:label||'移动至 P['+key+']',detail:'P['+key+'] · '+speed+'% · FINE'});
  }else if(io&&Number(io[1])>0){
   steps.push({row,output:Number(io[1]),on:io[2].toUpperCase()==='ON',label:'虚拟 '+op,detail:'本地仿真 IO'});
  }else if(!/^U(?:FRAME|TOOL)_NUM\s*=\s*0$/i.test(op)){
   issues.push({row,message:'本页暂未支持：'+op});
  }
  label='';
 }
 if(!steps.length&&!issues.length)issues.push({row:mn,message:'没有可仿真的指令。'});
 return {lines,steps,issues};
}

function createViewport(){
 const host=el('viewport'), scene=new THREE.Scene();
 scene.background=new THREE.Color(0xddeaf7);
 const renderer=new THREE.WebGLRenderer({antialias:true});
 renderer.setPixelRatio(Math.min(devicePixelRatio,2));
 host.prepend(renderer.domElement);
 const camera=new THREE.PerspectiveCamera(37,1,.01,20);
 camera.up.set(0,0,1);
 const orbitCenter=new THREE.Vector3(.15,0,.43);
 let distance=1.62,yaw=-.96,pitch=.40,drag;
 function draw(){
  camera.position.copy(orbitCenter).add(new THREE.Vector3(Math.cos(yaw)*Math.cos(pitch),Math.sin(yaw)*Math.cos(pitch),Math.sin(pitch)).multiplyScalar(distance));
  camera.lookAt(orbitCenter);
  renderer.render(scene,camera);
 }
 new ResizeObserver(()=>{
  camera.aspect=host.clientWidth/Math.max(1,host.clientHeight);
  camera.updateProjectionMatrix();
  renderer.setSize(host.clientWidth,host.clientHeight,false);
  draw();
 }).observe(host);
 renderer.domElement.onpointerdown=event=>{
  drag=[event.clientX,event.clientY];renderer.domElement.setPointerCapture(event.pointerId);
 };
 renderer.domElement.onpointermove=event=>{
  if(!drag)return;
  yaw-=(event.clientX-drag[0])*.009;
  pitch=THREE.MathUtils.clamp(pitch+(event.clientY-drag[1])*.009,-.18,1.45);
  drag=[event.clientX,event.clientY];draw();
 };
 renderer.domElement.onpointerup=renderer.domElement.onlostpointercapture=()=>{drag=null;};
 renderer.domElement.addEventListener('wheel',event=>{
  event.preventDefault();distance=THREE.MathUtils.clamp(distance*Math.exp(event.deltaY*.001),.38,4);draw();
 },{passive:false});
 el('fit').onclick=()=>{distance=1.62;yaw=-.96;pitch=.40;draw();};
 scene.add(new THREE.HemisphereLight(0xf5fbff,0x718ba4,2.2));
 const sun=new THREE.DirectionalLight(0xfff4db,2.0);sun.position.set(2,-2,4);scene.add(sun);
 const grid=new THREE.GridHelper(2,20,0x819cb9,0xa9bed3);grid.rotation.x=Math.PI/2;scene.add(grid);
 const roots=[new THREE.Group()];
 scene.add(roots[0]);
 model.joints.forEach(joint=>{
  const frame=new THREE.Group();frame.position.fromArray(joint.origin);
  roots.at(-1).add(frame);roots.push(frame);
 });
 model.links.forEach((link,i)=>{
  const raw=Uint8Array.from(atob(link.mesh),c=>c.charCodeAt(0));
  const view=new DataView(raw.buffer), count=view.getUint32(80,true);
  if(raw.length!==84+count*50)throw Error('STL 文件长度异常。');
  const points=new Float32Array(count*9);
  for(let tri=0;tri<count;tri++)for(let v=0;v<9;v++)points[tri*9+v]=view.getFloat32(96+tri*50+v*4,true);
  const geometry=new THREE.BufferGeometry().setAttribute('position',new THREE.BufferAttribute(points,3));
  geometry.computeVertexNormals();
  const mesh=new THREE.Mesh(geometry,new THREE.MeshStandardMaterial({color:i===0?0x596775:i===6?0x303a41:0xffc32c,roughness:.52}));
  mesh.position.fromArray(link.origin);roots[i].add(mesh);
 });
 const flange=new THREE.AxesHelper(.105);roots.at(-1).add(flange);
 const plan=new THREE.Line(new THREE.BufferGeometry(),new THREE.LineBasicMaterial({color:0x179aaa}));
 const played=new THREE.Line(new THREE.BufferGeometry(),new THREE.LineBasicMaterial({color:0xfa7218}));
 scene.add(plan,played);
 const graphPoint=new THREE.Vector3();
 function place(joints){
  toModel(joints).forEach((value,i)=>roots[i+1].quaternion.setFromAxisAngle(new THREE.Vector3(...model.joints[i].axis),value*rad));
  return flange.getWorldPosition(graphPoint).clone();
 }
 function setLine(line,points){
  line.geometry.dispose();
  line.geometry=new THREE.BufferGeometry().setFromPoints(points);
 }
 el('path').onclick=()=>{
  plan.visible=played.visible=!plan.visible;
  el('path').setAttribute('aria-pressed',String(plan.visible));draw();
 };
 return {draw,place,plan:points=>setLine(plan,points),played:points=>setLine(played,points)};
}

let viewport;
let program,state,token=0,running=false, selectedPoint=null;
let programVersion=0, programSource='', fileRequest=0;
const activity=createSimulationLog(el,line=>{
 const source=el('source'), row=source.children[line-1];
 if(!row)return;
 source.querySelector('.inspected')?.classList.remove('inspected');
 row.classList.add('inspected');row.scrollIntoView({block:'nearest'});
},()=>programVersion);
let savedPoints=[];
const pointKey='gzc-fanuc-lrmate200id-preview-points';
try{
 const cached=JSON.parse(localStorage.getItem(pointKey)||'[]');
 if(Array.isArray(cached))savedPoints=cached.filter(point=>point&&typeof point.name==='string'&&Array.isArray(point.axes)&&point.axes.length===6&&
  point.axes.every(Number.isFinite));
}catch{}
const roleFields=pointNames.map(role=>{
 const label=document.createElement('label'), text=document.createElement('span'), select=document.createElement('select');
 text.textContent=role;select.setAttribute('aria-label',role+'保存点');label.append(text,select);
 el('pointRoles').append(label);
 return select;
});
function renderPoints(){
 roleFields.forEach(select=>{
  const previous=select.value;
  select.replaceChildren(new Option('请选择',''),...savedPoints.map((point,index)=>new Option(point.name,index)));
  select.value=previous;
  if(select.selectedIndex<0)select.selectedIndex=0;
 });
}
function refreshPointActions(){
 el('savePoint').disabled=running||!selectedPoint||!el('pointName').value.trim();
 el('assemble').disabled=running||roleFields.some(field=>field.value==='');
}
el('pointName').oninput=refreshPointActions;
roleFields.forEach(field=>field.onchange=refreshPointActions);
el('savePoint').onclick=()=>{
 if(el('savePoint').disabled)return;
 const name=el('pointName').value.trim();
 const index=savedPoints.findIndex(point=>point.name===name);
 if(index>=0){el('pointsStatus').textContent='此名称已使用，请换一个名称。';return;}
 savedPoints.push({name,axes:selectedPoint.axes.slice()});
 let message='已保存「'+name+'」，可在下方为各步骤选点。';
 try{localStorage.setItem(pointKey,JSON.stringify(savedPoints));}catch{message+=' 当前浏览环境仅保留本次会话。';}
 el('pointsStatus').textContent=message;el('pointName').value='';
 renderPoints();refreshPointActions();
};
el('assemble').onclick=()=>{
 if(el('assemble').disabled)return;
 const points=roleFields.map(field=>savedPoints[Number(field.value)]);
 if(points.some(point=>!point))return;
 load(generateProgram(points.map(point=>({...point,name:point.name.replace(/[;\r\n]/g,' ')})),'GZC_POINTS'),'GZC_POINTS.LS','保存点');
 el('pointsStatus').textContent='已按四个选中点生成新的离线程序，并重算轨迹。';
};
renderPoints();
const lerp=(from,to,t)=>from.map((v,i)=>v+(to[i]-v)*t);
const millimetres=new THREE.Vector3();

function presentPose(axes){
 const xyz=viewport?.place(axes).sub(millimetres).multiplyScalar(1000).toArray();
 el('flange').textContent=xyz?'基座法兰 XYZ mm  '+xyz.map(value=>value.toFixed(1)).join(' / '):'法兰 —';
 el('axes').textContent='J °  '+axes.map(value=>value.toFixed(1)).join(' / ');
 viewport?.draw();
}
function syncStatus(message,step,detail){
 el('state').textContent=message;
 el('line').textContent=step?'L'+String(step.row+1).padStart(3,'0'):'';
 el('stepDetail').textContent=detail;
 const code=el('source').children;
 el('source').querySelector('.current')?.classList.remove('current');
 if(step){
  code[step.row]?.classList.add('current');
  code[step.row]?.scrollIntoView({block:'nearest'});
 }
 [...el('steps').querySelectorAll('button')].forEach((button,i)=>button.setAttribute('aria-pressed',String(program.steps[i]===step)));
}
function renderOutput(){
 el('io').replaceChildren(...[...state.io].map(([id,value])=>{
  const tag=document.createElement('span');tag.textContent='DO['+id+'] '+(value?'ON':'OFF');
  tag.classList.toggle('on',value);return tag;
 }));
 if(!state.io.size)el('io').textContent='等待虚拟输出';
}
function refreshActions(){
 const ready=!!viewport&&!program.issues.length&&program.steps.length>0;
 el('step').disabled=el('run').disabled=!ready||running||state.index===program.steps.length;
 el('restart').disabled=!ready;
 el('stop').disabled=!running;
 el('copy').disabled=!program.lines.length;
 el('sample').disabled=!viewport;
 refreshPointActions();
}
function reset(){
 token++;running=false;
 state={axes:zeros.slice(),index:0,io:new Map(),trace:viewport?[viewport.place(zeros)]:[]};
 viewport?.played(state.trace);presentPose(state.axes);renderOutput();refreshActions();
}
function samplePlan(){
 if(!viewport)return;
 let start=zeros;
 const path=[viewport.place(start)];
 if(!program.issues.length)for(const {axes} of program.steps){
  if(!axes)continue;
  for(let i=1;i<=16;i++)path.push(viewport.place(lerp(start,axes,i/16)));
  start=axes;
 }
 viewport.plan(path);
}
function load(text,name,source,empty=false){
 fileRequest++;
 if(running)activity.record('更换程序','已停止',{row:program.steps[state.index]?.row});
 programVersion++;
 programSource=source;
 activity.begin(source);
 const start=performance.now();
 selectedPoint=null;
 program=empty?{lines:[],steps:[],issues:[]}:parseProgram(text);
 el('fileName').textContent=name;
 el('programCount').textContent=program.lines.length+' 行 · '+program.steps.length+' 步';
 el('source').replaceChildren(...program.lines.map((line,i)=>{
  const row=document.createElement('div'), gutter=document.createElement('span');
  row.className='code';gutter.textContent=i+1;
  row.append(gutter,line);return row;
 }));
 el('steps').replaceChildren(...program.steps.map(step=>{
  const row=document.createElement('li'), btn=document.createElement('button');
  btn.textContent=step.label;btn.title=step.detail;
  btn.onclick=()=>{
   if(running||program.issues.length)return;
   selectedPoint=step.axes?step:null;
   refreshPointActions();
   presentPose(step.axes||state.axes);
   syncStatus('步骤预览',step,step.detail);
  };
  row.append(btn);return row;
 }));
 el('issue').textContent=program.issues.length?program.issues.map(i=>'第 '+(i.row+1)+' 行 '+i.message).join('  /  '):'本页支持的指令检查通过';
 program.issues.forEach(i=>el('source').children[i.row]?.classList.add('blocked'));
 samplePlan();reset();
 syncStatus(program.issues.length?'程序待核对':!viewport?'请载入模型':empty?'请打开 LS':'就绪',program.issues[0],
  program.issues.length?'请先处理导入检查中的问题。':!viewport?'载入 LR Mate 200iD 模型 JSON 后可运行离线仿真。':empty?'可打开本地程序。':'可点选步骤，或开始离线仿真。');
 if(!empty)activity.record('程序校验',program.issues.length?'已拦截':'完成',
  {row:program.issues[0]?.row,duration:performance.now()-start});
}
function move(step,currentToken){
 const from=state.axes.slice(), initial=toModel(from), target=toModel(step.axes);
 const duration=Math.max(.18,...target.map((angle,i)=>Math.abs(angle-initial[i])/model.joints[i].velocity/(step.speed/100)));
 let elapsed=0,last;
 return new Promise(resolve=>{
  function tick(now){
   if(currentToken!==token){resolve(false);return;}
   if(last!==undefined)elapsed+=Math.min(.05,(now-last)/1000)*el('rate').valueAsNumber;
   last=now;
   const t=Math.min(1,elapsed/duration);
   state.axes=lerp(from,step.axes,t);
   state.trace.push(viewport.place(state.axes));viewport.played(state.trace);
   presentPose(state.axes);
   if(t===1)resolve(true);
   else requestAnimationFrame(tick);
  }
  requestAnimationFrame(tick);
 });
}
async function simulate(continuous){
 if(el('step').disabled)return;
 const currentToken=++token;
 const start=performance.now(),operation=continuous?'连续仿真':'单步仿真';
 activity.record(operation,'开始',{row:program.steps[state.index]?.row});
 running=true;refreshActions();
 presentPose(state.axes);
 do{
  const step=program.steps[state.index];
  const stepStart=performance.now();
  syncStatus('执行中',step,step.detail);
  if(step.axes){
   if(!await move(step,currentToken))return;
  }else{
   await new Promise(resolve=>setTimeout(resolve,Math.max(120,240/el('rate').valueAsNumber)));
   if(currentToken!==token)return;
   state.io.set(step.output,step.on);renderOutput();
  }
  const finished=++state.index===program.steps.length;
  activity.record(step.axes?'关节移动':'虚拟 DO','完成',
   {row:step.row,output:step.output,on:step.on,duration:performance.now()-stepStart});
  syncStatus(finished?'已完成':'已执行',step,step.detail);
 }while(continuous&&state.index<program.steps.length);
 running=false;refreshActions();
 activity.record(operation,'完成',{row:program.steps[state.index-1]?.row,duration:performance.now()-start});
}
el('step').onclick=()=>simulate(false);
el('run').onclick=()=>simulate(true);
el('restart').onclick=()=>{
 if(running)activity.record('重新运行','已停止',{row:program.steps[state.index]?.row});
 reset();activity.begin(programSource);simulate(true);
};
el('stop').onclick=()=>{
 token++;running=false;
 syncStatus('已停止',program.steps[state.index],'保留当前仿真姿态。再次运行继续当前步骤。');
 activity.record('停止仿真','已停止',{row:program.steps[state.index]?.row});
 refreshActions();
};
el('rate').oninput=()=>{el('rateLabel').textContent=el('rate').valueAsNumber.toFixed(2).replace(/0$/,'')+'×';};
el('file').onchange=async event=>{
 const file=event.target.files[0];event.target.value='';
 if(!file)return;
 const request=++fileRequest;
 try{
  if(file.size>1024*1024)throw Error('LS 文件超过 1 MiB。');
  const bytes=await file.arrayBuffer();
  if(request!==fileRequest)return;
  let text;
  try{text=new TextDecoder('utf-8',{fatal:true}).decode(bytes);}
  catch{text=new TextDecoder('shift_jis').decode(bytes);}
  if(text.split(/\r\n?|\n/).length>10000)throw Error('本页最多预览 10,000 行 LS。');
  load(text,file.name,'本地 LS');
 }catch(error){
  if(request!==fileRequest)return;
  el('stepDetail').textContent=error.message;
  activity.record('打开本地 LS','已拦截',{source:'本地 LS'});
 }
};
el('sample').onclick=()=>load(example,'GZC_DEMO.LS','示例');
el('modelFile').onchange=async event=>{
 const file=event.target.files[0];event.target.value='';
 if(!file||viewport)return;
 try{
  if(file.size>12*1024*1024)throw Error('模型文件超过 12 MiB。');
  const data=JSON.parse(await file.text());
  const vector=value=>Array.isArray(value)&&value.length===3&&value.every(Number.isFinite);
  const limits=entry=>Number.isFinite(entry.lower)&&Number.isFinite(entry.upper)&&entry.lower<entry.upper&&
   Number.isFinite(entry.velocity)&&entry.velocity>0;
  if(data.model!=='FANUC_LR_MATE_200ID'||!vector(data.base)||data.joints?.length!==6||
   !data.joints.every(entry=>vector(entry.origin)&&vector(entry.axis)&&limits(entry))||
   data.links?.length!==7||!data.links.every(link=>vector(link.origin)&&typeof link.mesh==='string'))
   throw Error('请选择含六轴结构及七段网格的 LR Mate 200iD 模型 JSON。');
  model=data;
  viewport=createViewport();
  millimetres.fromArray(model.base);
  event.target.parentElement.hidden=true;
  const name=el('fileName').textContent;
  load(program.lines.join('\n'),name,programSource,!program.lines.length);
 }catch(error){
  if(!viewport)el('viewport').querySelector('canvas')?.remove();
  el('stepDetail').textContent=error.message;
  activity.record('载入三维模型','已拦截');
 }
};
el('copy').onclick=async()=>{
 try{await navigator.clipboard.writeText(program.lines.join('\n'));el('stepDetail').textContent='已复制 LS 正文。';}
 catch{window.getSelection().selectAllChildren(el('source'));el('stepDetail').textContent='已选中正文，可按 Ctrl+C 复制。';}
};
load('','程序','未打开程序',true);
