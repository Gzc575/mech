function createScene(DATA,MESH,view){
const T=THREE,world=new T.Scene(),camera=new T.PerspectiveCamera(37,1,.01,100);
const canvas=$('canvas'),renderer=new T.WebGLRenderer({canvas,antialias:true,alpha:true});
renderer.setPixelRatio(Math.min(2,devicePixelRatio));
const V=(...v)=>new T.Vector3(...v),links=[],space=new T.Group(),target=V(0,0,.86);
world.add(space,new T.HemisphereLight(0xffffff,0xc0cede,1.55));
for(const [x,y,z,p] of [[4,-5,7,2],[-4,3,5,1.2]]){const a=new T.DirectionalLight(0xffffff,p);a.position.set(x,y,z);world.add(a)}
const grid=new T.GridHelper(14,56,0x7094b8,0xa3bdd2);grid.rotation.x=Math.PI/2;grid.position.z=-.84;grid.material.transparent=true;grid.material.opacity=.42;world.add(grid);
const raw=Uint8Array.from(atob(MESH),a=>a.charCodeAt(0)).buffer;
for(let o=0;o<raw.byteLength;){
 const [id,n,m]=new Int32Array(raw,o,3);o+=12;
 const geom=new T.BufferGeometry();
 geom.setAttribute('position',new T.BufferAttribute(new Float32Array(raw,o,3*n),3));o+=12*n;
 if(m)geom.setIndex(new T.BufferAttribute(new Uint32Array(raw,o,m),1));o+=4*m;
 geom.computeVertexNormals();geom.computeBoundingBox();
 const model=new T.Mesh(geom,new T.MeshStandardMaterial({color:id<0?0x8da8bf:id===7?0x344d61:0x0964c0,metalness:.22,roughness:.53,flatShading:true,side:T.DoubleSide,transparent:id<0,opacity:id<0?.15:1,depthWrite:id>=0}));
 if(id<0){space.add(model);model.add(new T.LineSegments(new T.EdgesGeometry(geom,30),new T.LineBasicMaterial({color:0x6086a6,transparent:true,opacity:.36})))}
 else {links[id]=model;world.add(model);model.matrixAutoUpdate=false}
}
const matrix=()=>new T.Matrix4(),pi=Math.PI,rad=pi/180;
const axes=new T.AxesHelper(.22);world.add(axes);
let az=-1.08,el=.41,dist=6.7,joints=DATA.start.slice(),tcp;
function paint(){renderer.render(world,camera);paintPaths()}
function orbit(){camera.up.set(0,0,1);camera.position.copy(target).add(V(Math.cos(az)*Math.cos(el),Math.sin(az)*Math.cos(el),Math.sin(el)).multiplyScalar(dist));camera.lookAt(target);invalidate();paint()}
function forward(q,update=false){
 let a=matrix();
 const r=[matrix(),matrix().makeRotationZ(q[0]),matrix().makeRotationY(-q[1]).setPosition(.2,0,.636),matrix().makeRotationY(q[2]).setPosition(0,0,1.17),matrix().makeRotationX(q[3]).setPosition(0,0,.17),matrix().makeRotationY(q[4]).setPosition(1.216,0,0),matrix().makeRotationX(q[5]).setPosition(.1725,0,0),matrix().makeRotationY(pi/2)];
 r.forEach((m,i)=>{a.multiply(m);if(!update)return;links[i].matrix.copy(a);links[i].matrixWorldNeedsUpdate=true});
 a.multiply(new T.Matrix4().fromArray(DATA.tcp));if(!update)return V().setFromMatrixPosition(a);axes.position.setFromMatrixPosition(a);axes.quaternion.setFromRotationMatrix(a);tcp=axes.position.clone();
 return tcp;
}
// All three paths use the same base, flange and Viz TCP as the displayed robot.
const overlay=$('pathOverlay'),ctx=overlay.getContext('2d');
const layers=['planned','walked','measured'].map((id,i)=>{
 const button=$(id),color=['#008799','#f26518','#863de0'][i];
 button.style.setProperty('--stroke',color);
 const l={button,color,points:[],visible:true};
 button.onclick=()=>{button.setAttribute('aria-pressed',l.visible=!l.visible);paintPaths()};
 return l;
});
const [planned,walked,measured]=layers;
function invalidate(){for(const l of layers)l.path=null}
function append(l,point){
 l.points.push(point);
 l.button.dataset.samples=l.points.length;
}
function segment(l,a,b){
 // Resample in joint space so a fast frame never cuts across a curved motion.
 const n=Math.max(1,Math.ceil(Math.max(...b.map((v,i)=>Math.abs(v-a[i])))/(.035)));
 for(let j=1;j<=n;j++)append(l,forward(b.map((v,i)=>a[i]+(v-a[i])*j/n)));
}
function setPlan(seq,start=DATA.start){
empty(planned);let previous=start;
append(planned,forward(previous));
for(const step of seq)if(step[2]){
 const next=step[2].map(x=>x*rad);segment(planned,previous,next);previous=next;
}
}
setPlan(DATA.seq);
function paintPaths(){
 const w=canvas.width,h=canvas.height;
 if(overlay.width!==w||overlay.height!==h){overlay.width=w;overlay.height=h;invalidate()}
 ctx.clearRect(0,0,w,h);
 if($('paths').hidden)return;
 const scale=renderer.getPixelRatio();
 ctx.lineCap='round';ctx.lineJoin='round';
 for(const l of layers){
  if(!l.visible)continue;
  if(!l.path){l.path=new Path2D();l.count=0;l.pen=false}
  for(;l.count<l.points.length;l.count++){
   const p=l.points[l.count]?.clone().project(camera);
   if(!p||Math.abs(p.z)>1){l.pen=false;continue}
   const x=(p.x+1)*w/2,y=(1-p.y)*h/2;
   if(l.pen)l.path.lineTo(x,y);else l.path.moveTo(x,y);
   l.pen=true;l.x=x;l.y=y;
  }
  ctx.strokeStyle=l.color;ctx.lineWidth=(l===planned?2.5:l===walked?2.1:2.8)*scale;
  ctx.globalAlpha=l===planned ? .58 : 1;ctx.stroke(l.path);
  if(l!==planned&&l.pen){
   ctx.beginPath();ctx.arc(l.x,l.y,4*scale,0,2*pi);ctx.fillStyle=l.color;ctx.fill();
   ctx.strokeStyle='white';ctx.lineWidth=1.4*scale;ctx.stroke();
  }
 }
 ctx.globalAlpha=1;
}
function empty(l){l.points=[];l.path=null;l.button.dataset.samples=0}
let live=false;
window.boardAxes=(q,newSession)=>{
 if(!q){live=false;measured.button.textContent=measured.points.length?'实机已断开':'实机待回读';return}
 if(newSession)empty(measured);
 if(!live&&measured.points.length)append(measured,null);
 live=true;measured.button.textContent='实机回读';
 const point=forward(q);
 if(!measured.points.at(-1)||measured.points.at(-1).distanceTo(point)>.0005){
  append(measured,point);
  if(measured.points.length>50000){measured.points.splice(0,5000);measured.path=null}
  paintPaths();
 }
};
function draw(q,record=false){
 if(record){
  if(!walked.points.length)append(walked,forward(joints));
  segment(walked,joints,q);
  if(walked.points.length>50000){walked.points.splice(0,5000);walked.path=null}
 }
 joints=q.slice();forward(q,true);
 $('readout').textContent='TCP mm　'+tcp.toArray().map(v=>(1000*v).toFixed(1)).join('　')+'\nJ °　'+q.map(v=>(v/rad).toFixed(1)).join('  ');
 paint();
}
let fitted=true;
if(view&&!view.fitted){fitted=false;az=view.az;el=view.el;dist=view.dist;target.fromArray(view.target)}
$('env').onclick=()=>{space.visible=!space.visible;$('env').setAttribute('aria-pressed',space.visible);paint()};
function fitPaths(){
 fitted=true;az=-1.10;el=.44;
 const dir=V(Math.cos(az)*Math.cos(el),Math.sin(az)*Math.cos(el),Math.sin(el));
 const right=V().crossVectors(V(0,0,1),dir).normalize(),up=V().crossVectors(dir,right);
 const points=planned.points.concat([V(0,0,0),V(0,0,1.95)]);
 const bounds=new T.Box3();
 for(const v of points)bounds.expandByPoint(V(v.dot(right),v.dot(up),v.dot(dir)));
 const center=bounds.getCenter(V());
 target.copy(right).multiplyScalar(center.x).addScaledVector(up,center.y).addScaledVector(dir,center.z);
 const tan=Math.tan(camera.fov*rad/2),delta=V();
 dist=4;
 for(const v of points){
  delta.subVectors(v,target);
  dist=Math.max(dist,delta.dot(dir)+Math.max(Math.abs(delta.dot(right))/(camera.aspect*.91),Math.abs(delta.dot(up))/.60)/tan);
 }
 orbit();
}
new ResizeObserver(()=>{let w=canvas.clientWidth,h=canvas.clientHeight;if(w&&h){camera.setViewOffset(w,h,0,Math.min(40,h*.09),w,h);renderer.setSize(w,h,false);if(fitted)fitPaths();else orbit()}}).observe($('stage'));
canvas.oncontextmenu=e=>e.preventDefault();
canvas.onpointerdown=e=>{fitted=false;canvas.setPointerCapture(e.pointerId);canvas.onpointermove=t=>{
 if(e.button!==0||t.shiftKey){target.addScaledVector(V().setFromMatrixColumn(camera.matrixWorld,0),-t.movementX*dist/700);target.addScaledVector(V().setFromMatrixColumn(camera.matrixWorld,1),t.movementY*dist/700)}
 else {az-=t.movementX*.008;el=Math.max(-1.45,Math.min(1.55,el+t.movementY*.008))}orbit()};
 canvas.onlostpointercapture=()=>canvas.onpointermove=null};
canvas.onwheel=e=>{e.preventDefault();fitted=false;dist=Math.min(28,Math.max(.55,dist*Math.exp(.001*e.deltaY)));orbit()};
$('fit').onclick=fitPaths;
$('trail').onclick=()=>{$('paths').hidden=!$('paths').hidden;$('trail').setAttribute('aria-pressed',!$('paths').hidden);paintPaths()};
$('stage-status').textContent='Viz · '+DATA.project;
$('stage').title='左键旋转 · 滚轮缩放 · 右键平移';orbit();draw(joints);
return {setPlan:(seq,start)=>{setPlan(seq,start);if(fitted&&!start)fitPaths();else paint()},view:()=>({az,el,dist,fitted,target:target.toArray()}),draw,rad,getJoints:()=>joints,clear:()=>{empty(walked);empty(measured)}};
}
