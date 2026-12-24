'use strict';

function createSimulationLog(get, locateLine, revision){
 const rows=[];
 const batches=new Map();
 const batchFilter=get('logBatch'), resultFilter=get('logResult');
 const list=get('logRows'), preview=get('logPreview'), previewPanel=get('logExportPreview');
 let sequence=0,active;

 function filteredRows(){
  return rows.filter(row=>(!batchFilter.value||String(row.batch)===batchFilter.value)&&
   (!resultFilter.value||row.result===resultFilter.value));
 }
 function diagnosticJson(){
  return JSON.stringify({format:'gzc-simulation-diagnostics-v1',mode:'离线仿真',events:filteredRows()},null,2);
 }
 function render(){
  const filtered=filteredRows();
  list.replaceChildren(...filtered.slice().reverse().map(row=>{
   const item=document.createElement('li');
   const time=new Date(row.time).toLocaleTimeString('zh-CN',{hour12:false});
   item.textContent= time+' · '+row.operation+' · '+row.result+
    (row.output!==undefined?' · DO['+row.output+'] '+(row.on?'ON':'OFF'):'')+
    (row.duration_ms!==undefined?' · '+row.duration_ms+' ms':'');
   if(row.line!==undefined){
    const button=document.createElement('button');
    button.type='button';button.textContent='L'+String(row.line).padStart(3,'0');
    button.disabled=batches.get(row.batch)?.revision!==revision();
    if(button.disabled)button.title='此记录属于先前加载的程序';
    button.onclick=()=>locateLine(row.line);
    item.append(button);
   }
   return item;
  }));
  if(!filtered.length){
   const empty=document.createElement('li');empty.textContent='没有符合筛选条件的记录。';list.append(empty);
  }
  get('logDownload').disabled=!filtered.length;
  if(previewPanel.open)preview.textContent=diagnosticJson();
 }
 function preserveFilters(){
  const previous=batchFilter.value;
  batchFilter.replaceChildren(new Option('全部',''),...[...batches].reverse().map(([id,data])=>
   new Option(String(id).padStart(2,'0')+' · '+data.source,String(id))));
  batchFilter.value=batches.has(Number(previous))?previous:'';
 }
 function begin(source){
  active=++sequence;
  batches.set(active,{source,revision:revision()});
  preserveFilters();
 }
 function record(operation,result,{row,output,on,duration,source}={}){
  if(!active)return;
  const event={batch:active,source:source||batches.get(active).source,time:new Date().toISOString(),operation,result};
  if(Number.isInteger(row))event.line=row+1;
  if(Number.isInteger(output)){event.output=output;event.on=on;}
  if(Number.isFinite(duration))event.duration_ms=Math.max(0,Math.round(duration));
  rows.push(event);
  if(rows.length>150){
   rows.shift();
   const retained=new Set(rows.map(entry=>entry.batch));
   for(const id of batches.keys())if(id!==active&&!retained.has(id))batches.delete(id);
   preserveFilters();
  }
  render();
 }
 batchFilter.onchange=resultFilter.onchange=render;
 previewPanel.ontoggle=render;
 get('logDownload').onclick=()=>{
  if(!filteredRows().length)return;
  const url=URL.createObjectURL(new Blob([diagnosticJson()],{type:'application/json'}));
  const download=document.createElement('a');download.href=url;download.download='MECH-GZC-仿真诊断.json';
  download.click();setTimeout(()=>URL.revokeObjectURL(url),1000);
 };
 return {begin,record};
}
