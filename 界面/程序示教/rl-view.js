function createScene(DATA,MESH){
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
const track=new T.Line(new T.BufferGeometry(),new T.LineBasicMaterial({color:0x058785}));world.add(track);track.visible=false;
let az=-1.08,el=.41,dist=6.7,tracePoints=[],joints=DATA.start.slice(),tcp;
function paint(){renderer.render(world,camera)}
function orbit(){camera.up.set(0,0,1);camera.position.copy(target).add(V(Math.cos(az)*Math.cos(el),Math.sin(az)*Math.cos(el),Math.sin(el)).multiplyScalar(dist));camera.lookAt(target);paint()}
function draw(q,record=false){
 joints=q.slice();
 let a=matrix();
 const r=[matrix(),matrix().makeRotationZ(q[0]),matrix().makeRotationY(-q[1]).setPosition(.2,0,.636),matrix().makeRotationY(q[2]).setPosition(0,0,1.17),matrix().makeRotationX(q[3]).setPosition(0,0,.17),matrix().makeRotationY(q[4]).setPosition(1.216,0,0),matrix().makeRotationX(q[5]).setPosition(.1725,0,0),matrix().makeRotationY(pi/2)];
 r.forEach((m,i)=>{a.multiply(m);links[i].matrix.copy(a);links[i].matrixWorldNeedsUpdate=true});
 a.multiply(new T.Matrix4().fromArray(DATA.tcp));axes.position.setFromMatrixPosition(a);axes.quaternion.setFromRotationMatrix(a);tcp=axes.position.clone();
 if(record&&(!tracePoints.length||tracePoints.at(-1).distanceTo(tcp)>.035)){tracePoints.push(tcp);if(tracePoints.length>1800)tracePoints.shift();if(track.visible)track.geometry.setFromPoints(tracePoints)}
 $('readout').textContent='TCP mm　'+tcp.toArray().map(v=>(1000*v).toFixed(1)).join('　')+'\nJ °　'+q.map(v=>(v/rad).toFixed(1)).join('  ');
 paint();
}
new ResizeObserver(()=>{let w=canvas.clientWidth,h=canvas.clientHeight;if(w&&h){camera.aspect=w/h;camera.updateProjectionMatrix();renderer.setSize(w,h,false);orbit()}}).observe($('stage'));
canvas.oncontextmenu=e=>e.preventDefault();
canvas.onpointerdown=e=>{canvas.setPointerCapture(e.pointerId);canvas.onpointermove=t=>{
 if(e.button!==0||t.shiftKey){target.addScaledVector(V().setFromMatrixColumn(camera.matrixWorld,0),-t.movementX*dist/700);target.addScaledVector(V().setFromMatrixColumn(camera.matrixWorld,1),t.movementY*dist/700)}
 else {az-=t.movementX*.008;el=Math.max(-1.45,Math.min(1.55,el+t.movementY*.008))}orbit()};
 canvas.onlostpointercapture=()=>canvas.onpointermove=null};
canvas.onwheel=e=>{e.preventDefault();dist=Math.min(28,Math.max(.55,dist*Math.exp(.001*e.deltaY)));orbit()};
$('fit').onclick=()=>{az=-1.08;el=.41;target.set(0,0,.86);dist=Math.max(5.8,4.6/camera.aspect);orbit()};
$('env').onclick=()=>{$('env').setAttribute('aria-pressed',space.visible=!space.visible);paint()};
$('trail').onclick=()=>{$('trail').setAttribute('aria-pressed',track.visible=!track.visible);track.geometry.dispose();track.geometry=new T.BufferGeometry().setFromPoints(tracePoints);paint()};
$('stage-status').textContent='Viz · '+DATA.project;
$('stage').title='左键旋转 · 滚轮缩放 · 右键平移';orbit();draw(joints);
return {track,draw,T,rad,getJoints:()=>joints,clear:()=>{tracePoints=[]}};
}
