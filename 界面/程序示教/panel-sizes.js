
(() => {
'use strict';
const teaching=document.querySelector('.work');
const editor=document.querySelector('.app');
if(!teaching&&!editor||document.body.classList.contains('program-stage'))return;
const storageKey=teaching?'gzc-teaching-panel-sizes-v1':'gzc-program-panel-sizes-v1';
let sizes={};
try{sizes=JSON.parse(localStorage.getItem(storageKey)||'{}')||{};}catch{}
const save=()=>{try{localStorage.setItem(storageKey,JSON.stringify(sizes));}catch{}};

function grip(axis,label){
 const button=document.createElement('button');
 button.type='button';
 button.className='panel-size-grip panel-size-'+axis;
 button.setAttribute('aria-label',label);
 button.title=label+'，双击恢复默认';
 return button;
}
function connect(button,axis,measure,resize,reset,done){
 const horizontal=axis==='horizontal';
 const point=event=>horizontal?event.clientX:event.clientY;
 let start=null;
 button.addEventListener('pointerdown',event=>{
  if(event.button!==0)return;
  button.setPointerCapture(event.pointerId);
  start={point:point(event),size:measure()};
 });
 button.addEventListener('pointermove',event=>{
  if(start&&button.hasPointerCapture(event.pointerId))resize(start.size+point(event)-start.point);
 });
 button.addEventListener('lostpointercapture',()=>{
  if(!start)return;
  start=null;
  done();
 });
 button.addEventListener('dblclick',()=>{reset();done();});
 button.addEventListener('keydown',event=>{
  if(event.key==='Home'){event.preventDefault();reset();done();return;}
  const keys=horizontal?['ArrowLeft','ArrowRight']:['ArrowUp','ArrowDown'];
  const direction=keys.indexOf(event.key);
  if(direction<0)return;
  event.preventDefault();
  resize(measure()+(direction===0?-1:1)*(event.shiftKey?48:16));
  done();
 });
}

function height(anchor,targets,active,label,minimum){
 const button=grip('vertical',label);
 anchor.after(button);
 const target=()=>targets.find(item=>item.key===active());
 const stored=key=>Number.isFinite(sizes[key])?sizes[key]:null;
 function apply(item,pixels){
  for(const node of item.nodes){
   if(pixels===null){
    node.style.removeProperty('height');
    node.style.removeProperty('min-height');
    node.style.removeProperty('max-height');
    node.removeAttribute('data-manual-height');
   }else{
    node.style.height='min('+pixels+'px, max('+minimum+'px, calc(100dvh - 80px)))';
    node.style.minHeight='0';
    node.style.maxHeight='none';
    node.setAttribute('data-manual-height','');
   }
  }
 }
 for(const item of targets)apply(item,stored(item.key));
 connect(button,'vertical',()=>{
  const item=target();
  return (item.nodes.find(node=>!node.hidden)||item.nodes[0]).getBoundingClientRect().height;
 },size=>{
  const item=target();
  sizes[item.key]=Math.max(minimum,Math.min(1600,Math.round(size)));
  apply(item,sizes[item.key]);
 },()=>{
  const item=target();
  delete sizes[item.key];
  apply(item,null);
 },save);
}
function singleHeight(anchor,node,key,label,minimum){
 height(anchor,[{key,nodes:[node]}],()=>key,label,minimum);
}

function split(layout,main,side){
 const button=grip('horizontal','调节左右面板宽度');
 layout.classList.add('resizable-panels');
 layout.append(button);
 function place(){
  const top=main.getBoundingClientRect().top-layout.getBoundingClientRect().top;
  button.style.top=Math.max(0,top)+'px';
 }
 const observe=new ResizeObserver(place);
 observe.observe(layout);
 observe.observe(main);
 const sideRatio=()=>side.getBoundingClientRect().width/layout.clientWidth;
 const apply=()=>{
  if(Number.isFinite(sizes.side))layout.style.setProperty('--manual-side',Math.max(.22,Math.min(.58,sizes.side))*100+'%');
  else layout.style.removeProperty('--manual-side');
 };
 apply();
 connect(button,'horizontal',()=>layout.clientWidth-side.getBoundingClientRect().width,width=>{
  sizes.side=(layout.clientWidth-width)/layout.clientWidth;
  apply();
 },()=>{delete sizes.side;apply();},()=>{
  if(side.getBoundingClientRect().width>0&&button.offsetWidth>0&&Number.isFinite(sizes.side))sizes.side=sideRatio();
  save();
 });
}
const get=id=>document.getElementById(id);
if(teaching){
 split(teaching,teaching.querySelector('.view'),teaching.querySelector('.right'));
 singleHeight(get('stage'),get('stage'),'stage','调节三维视图高度',220);
 for(const [id,label] of [['programPanel','程序步骤'],['teachingControls','工具和位姿'],['jointPanel','关节位置'],['livePosePanel','实机回读']]){
  singleHeight(get(id),get(id),id,'调节'+label+'高度',100);
 }
}else{
 split(editor,get('program'),get('inspector'));
 const tabs=document.querySelector('.program-tabs');
 height(tabs,[
  {key:'program-sheet',nodes:[get('source'),get('source-text')]},
  {key:'vision-results',nodes:[get('vision-results')]},
  {key:'track-history',nodes:[get('track-history')]}
 ],()=>tabs.querySelector('[aria-pressed=true]').dataset.sheet,'调节当前内容高度',140);
 const inspector=get('inspector');
 const inspectorBlock=document.createElement('div');
 inspectorBlock.className='resizable-inspector';
 inspector.before(inspectorBlock);inspectorBlock.append(inspector);
 singleHeight(inspector,inspector,'inspector','调节执行状态高度',110);
 const iframe=get('sim-stage');
 singleHeight(iframe,iframe,'simulation','调节三维仿真高度',180);
}
})();
