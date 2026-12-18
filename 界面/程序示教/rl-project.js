// Compile the board's configured RL rows into one task. Branches never jump between procedures.
function rlModules(data,raw,missing,cfg){
 const files=new Map(),main='main.mod',motion='Motion.mod',init='Startup.mod';
 function emit(file,t,meta={}){
  if(!files.has(file))files.set(file,[]);
  const rows=files.get(file);
  rows.push({...meta,t,file,no:rows.length+1});
 }
 const top=(t,m)=>emit(main,t,m);
 const line=(file,t,m)=>emit(file,'    '+t,m);
 const clean=s=>String(s).replace(/[\r\n\u2028\u2029]/g,' ');
 const fetchJobs=new Map();
 for(const r of raw){
  const job=r.t.match(/^\s*idx(\d+)=1;/);
  if(job&&(!cfg.source||cfg.source==="vision"))fetchJobs.set(+job[1],cfg.job[job[1]]);
 }
 const groups=new Map(data.nodes.map(n=>[n.id,[]]));
 let before=true;
 const startup=[];
 for(const row of raw){
  if(row.id){
   before=false;
   groups.get(row.id).push(row);
  }else if(before)startup.push(row);
 }
 const entry=startup.at(-1).t.match(/GOTO S(\d+);/);
 if(!entry||!groups.has(+entry[1]))throw Error('Viz 入口无效');
 top('GLOBAL PROC main()');
 if(missing.length){
  top('    // OFFLINE ONLY - see GZC/review.txt');
  top('    RETURN;');
 }
 const runMode=cfg.cabRun||'step';
 if(!['step','cycle','flow'].includes(runMode))throw Error('未知柜内运行方式');
 top('    // GZC execution: '+runMode);
 top('    GzcInit();',{key:'ip',id:0});
 top('    WHILE (stepId>0)');
 top('        cycleStep=stepId;');
 top('        stepId=-1;');
 // A step that exits before selecting its next node terminates the loop as a fault.
 for(const r of startup)if(/^\s*VAR /.test(r.t))emit(init,'GLOBAL '+r.t.trim());
 for(const v of ['int cycleStep','bool pathOK','bool gripOK','bool socketReady'])emit(init,'GLOBAL VAR '+v+';');
 for(const j of fetchJobs.keys())emit(init,'GLOBAL VAR bool pending'+j+';');
 emit(init,'GLOBAL VAR bool readOK;');
 const hasBranch=data.nodes.some(n=>n.kind==='branch_by_msg');
 if(hasBranch)emit(init,'GLOBAL VAR bool routeLatched;');
 emit(init,'GLOBAL PROC GzcInit()');
 if(hasBranch)line(init,'routeLatched=false;');
 for(const j of fetchJobs.keys())line(init,'pending'+j+'=false;');
 for(const t of ['socketReady=false;','cycleStep=0;','stepId=-1;'])line(init,t);
 let started=false;
 for(const r of startup){
  const t=r.t.trim();
  if(t==='holding=false;'||t.startsWith('IF (')&&t.includes('!=true ||'))started=true;
  if(!started||t==='stepId=0;'||t.startsWith('GOTO S'))continue;
  line(init,t==='GOTO Failed;'?'RETURN;':t,r);
  if(t==='MM_Socket_Open();')line(init,'socketReady=true;');
 }
 line(init,'stepId='+entry[1]+';');emit(init,'ENDPROC');
 let checkBody=null;
 const grips=new Map();
 for(const n of data.nodes){
  const id=n.id,rows=groups.get(id);
  const move=rows.find(r=>r.key==='move'),vision=rows.find(r=>['look','read'].includes(r.key));
  const kind=move?move.t.trim().split('(')[0]:vision?(vision.key==='look'?'Capture':'Read'):({notify:'Notify',set_do:'Output',check_di:'Input',reset_task:'Reset',counter:'Count',stop_execution:'Stop'}[n.kind]||'Step');
  const proc='Gzc'+kind+id,file=move?motion:vision?'Vision.mod':'IO.mod';
  const hint=move?move.t.match(/,v\d+,/)[0].slice(1,-1):vision?'Vision '+vision.t.match(/\((\d+)/)[1]:'';
  const configured=cfg.captures?.[id]?.mode||'viz';
  const wait=configured==='viz'?n.waitMode:configured;
  const extra=rows.filter(r=>r.ex).map(r=>r.t.trim()).join(' ');
  top('        IF (cycleStep=='+id+')');
  top('            '+proc+'();  // '+clean(n.name)+' '+hint+' '+extra,{id,key:'call'});
  top('        ENDIF');
  emit(file,'GLOBAL PROC '+proc+'()');
  const put=(t,m)=>line(file,t,{id,...m});
  const guard=flag=>{put('IF ('+flag+'!=true)');put('    RETURN;');put('ENDIF')};
  for(let k=0;k<rows.length;k++){
   const r=rows[k],t=r.t.trim();
   if(/^S\d+:/.test(t))continue;
   if(/^stepId=/.test(t)){put('// Viz '+id+' '+clean(n.name),{key:'logic'});continue}
   // A branch may return from a new capture straight to the approach node
   // without an explicit check_look. Fetch once per trigger, never reuse stale poses.
   if(r.key==='look'){
    const j=rows.find(l=>/^\s*idx\d+=1;/.test(l.t)).t.match(/idx(\d+)/)[1];
    put(t,r);put('pending'+j+'=true;');continue;
   }
   if(vision?.key==='look'&&/^total[0-9]+=0;/.test(t)){
    put(t,r);
    if(wait==='finish'){
     put('GzcFetch'+t.match(/total(\d+)/)[1]+'();');guard('readOK');
    }else if(wait==='exposure')put('// 1102 must acknowledge camera exposure in Mech-Vision.');
    continue;
   }
   if(t==='packets=0;'){
    const read=rows.find(l=>l.key==='read');
    const j=rows.find(l=>/^\s*IF \(total\d+==0\)/.test(l.t)).t.match(/total(\d+)/)[1];
    put('GzcFetch'+j+'();',{key:'read',job:+j});guard('readOK');
    put('IF (idx'+j+'>total'+j+')');
    k=rows.findIndex(l=>l.t.trim()==='IF (total'+j+'==0)');
    if(!read||k<0)throw Error('缺少视觉分支');
    continue;
   }
   if(r.key==='empty'){
    const j=t.match(/idx(\d+)/)[1];
    put('GzcFetch'+j+'();');guard('readOK');
   }
   if(r.key==='check'){
    const block=[];
    while(rows[k]?.key==='check')block.push(rows[k++].t.trim());
    k--;
    if(checkBody&&checkBody.join('\n')!==block.join('\n'))throw Error('运动约束不一致');
    checkBody=block;put('GzcCheckPath();');guard('pathOK');continue;
   }
   if(r.key==='grip'){
    const block=[];
    while(k<rows.length){
     const b=rows[k++].t.trim();
     block.push(b);
     if(/^holding=/.test(b))break;
    }
    k--;
    if(!/^holding=/.test(block.at(-1)))throw Error('夹具反馈缺失');
    const name=block.at(-1)==='holding=true;'?'GzcGrab':'GzcRelease';
    grips.set(name,block);put(name+'();',{key:'grip'});guard('gripOK');continue;
   }
   const jump=t.match(/^GOTO (Done|Failed|S\d+);$/);
   if(jump){
    const dest=jump[1];
    if(dest==='Done')put('stepId=0;');
    else if(dest!=='Failed'){
     const next=+dest.slice(1);
     if(!groups.has(next))throw Error('缺少目标 '+next);
     put('stepId='+next+';');
     if(runMode==='cycle'&&n.release){
      if(!rows.some(l=>l.key==='grip'))throw Error('缺少释放确认 '+id);
      put('Pause;');
     }
    }
    put('RETURN;');continue;
   }
   if(t.includes('GOTO '))throw Error('未知跳转');
   // An identical adjacent permit test need only be evaluated once.
   if(t.startsWith('IF (')&&rows[k-3]?.t.trim()===t&&rows[k-2]?.t.trim()==='GOTO Failed;'&&rows[k-1]?.t.trim()==='ENDIF'){
    k+=2;continue;
   }
   put(t,r);
  }
  emit(file,'ENDPROC');
 }
 // Pause only after the complete node, including motion and any gripper handshake.
 // Failed nodes leave stepId negative and go directly to GzcFinish.
 if(runMode==='step'){
  top('        IF (stepId>0)');
  top('            Pause;');
  top('        ENDIF');
 }
 top('    ENDWHILE');
 top('    GzcFinish();');
 top('ENDPROC');
 for(const [j,job] of fetchJobs){
  if(!Number.isInteger(job)||job<1)throw Error('Vision 工程编号无效');
  const f='Vision.mod';
  emit(f,'GLOBAL PROC GzcFetch'+j+'()');
  const code=[
   'readOK=false;','IF (pending'+j+'==false)','readOK=true;','RETURN;','ENDIF',
   'packets=0;','MM_Last_Data=0;','WHILE (MM_Last_Data==0)',
   'packets=packets+1;','IF (packets>128)','RETURN;','ENDIF',
   'MM_Status=0;','MM_Pos_Num=0;','MM_Get_VisData('+job+');',
   'IF (MM_CMD!=102)','RETURN;','ENDIF',
   'IF (MM_Status==1002 && total'+j+'==0)','pending'+j+'=false;','readOK=true;','RETURN;','ENDIF',
   'IF (MM_Status!=1100 || (MM_Last_Data!=0 && MM_Last_Data!=1))','RETURN;','ENDIF',
   'IF (MM_Pos_Num<0 || MM_Pos_Num>50 || total'+j+'+MM_Pos_Num>128)','RETURN;','ENDIF',
   'IF (MM_Pos_Num==0 && MM_Last_Data==0)','RETURN;','ENDIF',
   'serial=1;','WHILE (serial<=MM_Pos_Num)','MM_Get_Pose(serial);',
   'total'+j+'=total'+j+'+1;','buf'+j+'[total'+j+']=MM_Pick_Pos[serial];',
   'serial=serial+1;','ENDWHILE','ENDWHILE','pending'+j+'=false;','readOK=true;'
  ];
  for(const t of code)line(f,t);
  emit(f,'ENDPROC');
 }
 if(checkBody){
  emit(motion,'GLOBAL PROC GzcCheckPath()');
  line(motion,'pathOK=false;');
  for(const t of checkBody)line(motion,t==='GOTO Failed;'?'RETURN;':t);
  line(motion,'pathOK=true;');emit(motion,'ENDPROC');
 }
 for(const [name,block] of grips){
  const f='Gripper.mod';
  emit(f,'GLOBAL PROC '+name+'()');line(f,'gripOK=false;');
  for(const t of block)line(f,t==='GOTO Failed;'?'RETURN;':t);
  line(f,'gripOK=true;');emit(f,'ENDPROC');
 }
 if(data.nodes.some(n=>n.kind==='branch_by_msg')){
  const f='IO.mod',a=cfg.map.GzcRouteA||'GzcRouteA',b=cfg.map.GzcRouteB||'GzcRouteB';
  const pair=cfg.scheme!=='trigger';
  const ready=pair?a+'==true || '+b+'==true':a+'==true';
  const released=pair?a+'==false && '+b+'==false':a+'==false';
  emit(f,'GLOBAL PROC GzcSelectBranch()');
  const commands=['gzcBranch=-1;','IF (routeLatched==true)','WaitUntil('+released+');','routeLatched=false;','ENDIF',
    'WaitUntil('+ready+');'];
  commands.push('IF ('+(cfg.map.GzcCellReady||'GzcCellReady')+'!=true)','RETURN;','ENDIF');
  if(pair)commands.push('IF ('+a+'=='+b+')','RETURN;','ENDIF');
  else commands.push('IF ('+a+'!=true)','RETURN;','ENDIF');
  commands.push('IF ('+b+'==true)','gzcBranch=1;','ELSE','gzcBranch=0;','ENDIF','routeLatched=true;');
  for(const t of commands)line(f,t);
  emit(f,'ENDPROC');
 }
 const f='Error.mod';
 emit(f,'GLOBAL PROC GzcFinish()');
 for(const t of ['IF (stepId<0)','Print("GZC fault at ",IntToStr(cycleStep));','ENDIF','IF (socketReady==true)','MM_Socket_Close();','ENDIF'])line(f,t);
 emit(f,'ENDPROC');
 for(const [name,rows] of files){
  let depth=0;
  for(const r of rows){
   const t=r.t.trim();
   if(/^(ENDIF|ENDWHILE|ENDPROC)\b/.test(t))depth--;
   if(depth<0)throw Error(name+' 结束语句不匹配');
   r.t='    '.repeat(depth)+t;
   if(/^(GLOBAL PROC|IF|WHILE)\b/.test(t))depth++;
  }
  if(depth)throw Error(name+' 控制块未闭合');
 }
 return Array.from(files.values()).flat();
}

function vendorBytes(data,path){
 const encoded=data.vendor?.[path];
 if(!encoded)throw Error('未找到匹配的 2.2.2 珞石接口文件，请核对软件目录');
 return Uint8Array.from(atob(encoded),c=>c.charCodeAt(0));
}

// Store-only ZIP, UTF-8 file names. No network or external compression library.
function rlZip(entries){
 const enc=new TextEncoder(),local=[],central=[];
 const table=Uint32Array.from({length:256},(_,n)=>{
  for(let k=0;k<8;k++)n=n&1?0xedb88320^(n>>>1):n>>>1;
  return n;
 });
 let offset=0,size=0;
 const word=n=>[n&255,n>>>8&255],long=n=>[...word(n),...word(n>>>16)];
 for(const [path,content] of Object.entries(entries)){
  const name=enc.encode(path),body=typeof content==='string'?enc.encode(content):content;
  let crc=-1;
  for(const b of body)crc=table[(crc^b)&255]^(crc>>>8);
  const fields=[...word(20),...word(2048),0,0,0,0,33,0,...long(~crc),...long(body.length),...long(body.length),...word(name.length),0,0];
  const head=Uint8Array.of(80,75,3,4,...fields,...name);
  const dir=Uint8Array.of(80,75,1,2,20,0,...fields,0,0,0,0,0,0,0,0,0,0,...long(offset),...name);
  local.push(head,body);central.push(dir);
  offset+=head.length+body.length;size+=dir.length;
 }
 const count=central.length;
 return new Blob([...local,...central,Uint8Array.of(80,75,5,6,0,0,0,0,...word(count),...word(count),...long(size),...long(offset),0,0)],{type:'application/zip'});
}
