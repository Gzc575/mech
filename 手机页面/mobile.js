"use strict";
const $=id=>document.getElementById(id);
let token=sessionStorage.getItem('gzc-mobile-token')||'',state=null,currentTab='io',kind='DO',pending=false,pendingCount=0,polling=false,lastOk=0,nextPoll=0,sourceFilter='all',onlyFavorites=false,renderLimit=60,openSignal=null,reportKey='',lastEndId='',vizIdentity='',robotIdentity='',targetPending=null;
let desktopAppearanceKey='';let display={theme:'desktop',glass:'desktop',poll:500,layout:'compact'};try{display={...display,...JSON.parse(localStorage.getItem('gzc-mobile-display')||'{}')};}catch{}
if(display.layout!=='classic')display.layout='compact';
if(display.layout==='compact')currentTab='station';
let advancedFilters=false;
const signalNodes=new Map(),blockNodes=new Map(),linkNodes=new Map(),linkDiNodes=new Map();let localFavorites={};try{localFavorites=JSON.parse(localStorage.getItem('gzc-mobile-favorites')||'{}');}catch{}
const paint=(node,value)=>{const text=value==null?'—':String(value);if(node.textContent!==text)node.textContent=text;};const text=(id,value)=>paint($(id),value);
function paired(on){$('pairView').hidden=on;$('controlView').hidden=!on;$('unpair').hidden=!on;$('openStationDevices').hidden=!on;if(!on&&$('stationDevices').open)$('stationDevices').close();}
let noticeTimer=null,operationToast=null;
function notice(message,bad=false){text('operationResult',message);$('operationResult').classList.toggle('bad',bad);if(!operationToast){operationToast=document.createElement('div');operationToast.className='operationToast';operationToast.setAttribute('role','status');operationToast.setAttribute('aria-live','polite');document.body.append(operationToast);}paint(operationToast,message);operationToast.classList.toggle('bad',bad);operationToast.hidden=false;clearTimeout(noticeTimer);noticeTimer=setTimeout(()=>operationToast.hidden=true,6000);}
function lost(message){lastOk=0;if(state)renderWorkstationUpdates();document.querySelectorAll('[data-live]').forEach(b=>b.disabled=true);$('linkState').classList.remove('live');text('linkState',message);$('controlView').classList.add('stale');if(state)renderDesktopContext();if(currentTab==='links')renderLinks();}
async function request(path,data,timeout=9000){const requestToken=token,ctrl=new AbortController(),timer=setTimeout(()=>ctrl.abort(),timeout);try{const response=await fetch(path,{method:data?'POST':'GET',headers:{Authorization:'Bearer '+requestToken,...(data?{'Content-Type':'application/json'}:{})},body:data?JSON.stringify(data):undefined,signal:ctrl.signal,cache:'no-store'});const result=await response.json();if(response.status===401&&token===requestToken){sessionStorage.removeItem('gzc-mobile-token');token='';state=null;paired(false);lost('配对已失效');}if(!response.ok||result.ok===false)throw Error(result.message||'请求未完成');return result;}finally{clearTimeout(timer);}}
function newId(){const bytes=new Uint8Array(16);crypto.getRandomValues(bytes);return Array.from(bytes,x=>x.toString(16).padStart(2,'0')).join('');}
function accessOk(){return state?.access?.valid!==false;}
let accessDialogNeedsGrant=false;
function showAccess(){accessDialogNeedsGrant=!accessOk();text('accessError','');$('accessPassword').value='';if(!$('accessDialog').open)$('accessDialog').showModal();}
function fresh(){return !!(state&&state.desktop_fresh&&Date.now()-lastOk<Math.max(2200,Number(display.poll)+1200));}
async function command(action,extra={}){const priority=['io_stop','viz_stop','robot_lock','observe_stop'].includes(action)||action==='io_enable'&&extra.enabled===false;if(!accessOk()&&!priority){showAccess();return null;}if(pending&&!priority)return null;if(!fresh()){notice('状态未更新，请先等待读回。',true);return null;}pendingCount++;pending=true;renderAvailability();notice('正在请求：'+({io_toggle:'设置 DO',block_run:'执行动作',link_run:'执行联动',station_select_model:'切换工件型号',viz_run:'启动 Viz',viz_stop:'停止 Viz',io_stop:'停止动作流程'}[action]||'更新状态')+'…');try{const result=await request('/api/command',{request_id:newId(),action,context:state.context,...extra});if(action!=='io_toggle'||targetPending)notice(result.message||'请求已接收，等待实际读回。');await poll();return result;}catch(error){notice(error.name==='AbortError'?'请求结果未确认，请查看电脑记录；没有自动重发。':error.message,true);return null;}finally{pendingCount--;pending=pendingCount>0;renderAvailability();}}
async function poll(){if(!token||polling)return;polling=true;try{const value=await request('/api/state');state=value;if(!state.desktop_fresh){lost('电脑状态已过期');return;}lastOk=Date.now();$('controlView').classList.remove('stale');render();}catch(error){lost('连接中断 · 操作已停用');}finally{polling=false;nextPoll=Date.now()+Number(display.poll);}}
function liveButton(id,allowed,priority=false){const button=$(id);button.dataset.live='1';button.disabled=(!priority&&(pending||!accessOk()))||!fresh()||!allowed;}
function renderAvailability(){if(!state)return;renderDeviceActions();if(currentTab==='station')renderStationControl();const io=state.connected&&state.healthy,free=io&&!state.busy,viz=state.viz||{},robot=state.robot||{},caps=robot.capabilities||{};liveButton('connectIo',!state.connected);$('connectIo').hidden=!!state.connected;liveButton('robotReconnect',!robot.connected&&!robot.busy);$('robotReconnect').hidden=!!robot.connected;liveButton('ioArm',io&&!state.enable_pending&&!state.running,!!state.armed);liveButton('actionArm',io&&!state.enable_pending&&!state.running,!!state.armed);liveButton('linkArm',io&&!state.enable_pending&&!state.running,!!state.armed);for(const id of ['stopFlow','stopIoFlow','stopLinkFlow'])liveButton(id,io&&(state.running||state.busy||pending),true);liveButton('observeStart',io&&!state.observing);liveButton('observeStop',io&&state.observing,true);liveButton('vizAttach',true);const vizFresh=viz.connected&&viz.sampled_at!=null&&(viz.sample_age??Math.abs(Date.now()/1000-viz.sampled_at))<3.5;liveButton('vizRun',vizFresh&&viz.running===false);liveButton('vizStop',viz.connected,true);liveButton('vizApply',vizFresh);liveButton('robotArm',robot.fresh&&!robot.busy,!!robot.unlocked);liveButton('servoOn',robot.fresh&&robot.unlocked&&!robot.busy&&caps.servo?.supported===true);liveButton('servoOff',robot.fresh&&robot.unlocked&&!robot.busy&&caps.servo?.supported===true);liveButton('robotApply',robot.fresh&&robot.unlocked&&!robot.busy&&caps.auto_override?.supported===true);for(const button of signalNodes.values())button.disabled=kind==='DO'&&(!accessOk()||pending||!fresh()||!free||!state.armed||button._value==null||button._writable===false);for(const row of blockNodes.values())row.button.disabled=!accessOk()||pending||!fresh()||!free||!state.armed;for(const row of linkNodes.values()){row.runReason=linkRunReason(row);row.runDisabled=!!row.runReason;row.button.disabled=false;paint(row.code,row.item.executing?'DO · 写出中':!fresh()?'DO · 状态未更新':!state.connected?'DO · 未连接':!state.healthy?'DO · 连接异常':!state.armed?'DO · 未使能':row.runDisabled?'DO · 暂不可执行':'DO · 下次');row.button.classList.toggle('runLocked',!!row.runDisabled);row.button.setAttribute('aria-disabled',String(!!row.runDisabled));}}
function signalSource(row){return row.source||(row.address?.includes('机器人')?'robot':row.address?.includes('PLC')?'plc':'unknown');}
function favoriteKey(k,port){return (state?.station_key||state?.context||'')+'|'+k+port;}
function isFavorite(k,row){return localFavorites[favoriteKey(k,row.port)]??!!row.favorite;}
function showSignal(k,port){openSignal={kind:k,port,context:state?.context};renderSignalDetail();const row=((k==='DO'?state.do_signals:state.di_signals)||[]).find(x=>x.port===port);openSignal.nameEdit=row?.name_edit;$('signalNameEdit').value=row?.name_edit?.name??row?.name??'';if(!$('signalDialog').open)$('signalDialog').showModal();}
function renderSignalDetail(){if(!openSignal||!state)return;const k=openSignal.kind,row=((k==='DO'?state.do_signals:state.di_signals)||[]).find(x=>x.port===openSignal.port);if(!row){text('signalDetailTitle',k+openSignal.port);text('signalDetailStatus','来源已变化，请关闭后重新选择。');return;}text('signalDetailTitle',k+' '+row.port);text('signalDetailValue',fresh()?row.value:null);text('signalDetailName',row.name_edit?.available?(row.name_edit.name||'未命名'):(row.name||'未命名'));text('saveSignalName',row.name_edit?.local?'保存本站名称':'保存名称到待写入清单');$('saveSignalName').disabled=!fresh()||pending||!row.name_edit?.available||openSignal.context!==state.context;text('signalNameHint',row.name_edit?.available?(row.name_edit.pending?'有待写入修改':'保存后与电脑共用修改记录'):row.name_edit?.reason||'当前点位尚未核对映射');text('signalDetailAddress',row.address||'未提供映射信息');text('signalDetailStatus',!fresh()?'连接中断，保留最后信息，当前值未知。':row.caption||'');text('signalDetailCommand',row.command||row.change||'');text('favoriteSignal',isFavorite(k,row)?'取消常用':'设为常用');}
function renderSignals(){if(!state)return;const source=kind==='DO'?state.do_signals:state.di_signals;const filter=$('signalSearch').value.toLowerCase().replace(/\s+/g,''),from=$('rangeFrom').value.trim(),to=$('rangeTo').value.trim();const rows=(source||[]).filter(row=>(sourceFilter==='all'||signalSource(row)===sourceFilter)&&(!onlyFavorites||isFavorite(kind,row))&&(!filter||(kind+row.port+' '+row.name).toLowerCase().replace(/\s+/g,'').includes(filter))&&(!from||row.port>=Number(from))&&(!to||row.port<=Number(to)));const wanted=new Set();let index=0;for(const row of rows.slice(0,renderLimit)){const key=kind+row.port;wanted.add(key);let button=signalNodes.get(key);if(!button){const wrap=document.createElement('div');wrap.className='signalCard';button=document.createElement('button');button.className='signal';const code=document.createElement('span'),name=document.createElement('span'),value=document.createElement('b'),caption=document.createElement('span'),info=document.createElement('button');code.className='code';name.className='name';value.className='value';caption.className='caption';info.className='signalInfo';info.textContent='详情 / 常用';button.append(code,name,value,caption);wrap.append(button,info);button.wrap=wrap;button.parts={code,name,value,caption};button.onclick=async()=>{if(kind==='DI')return showSignal(kind,row.port);const current=(state.do_signals||[]).find(x=>x.port===row.port);if(!current||current.value==null)return;targetPending={port:current.port,target:1-current.value,context:state.context,until:Date.now()+7000};const result=await command('io_toggle',{port:current.port,expected:current.value,context:state.context});if(!result)targetPending=null;};info.onclick=()=>showSignal(kind,row.port);info.setAttribute('aria-label',kind+row.port+' 详情');signalNodes.set(key,button);$('signals').append(wrap);}if($('signals').children[index]!==button.wrap)$('signals').insertBefore(button.wrap,$('signals').children[index]||null);index++;button._value=row.value;button._writable=row.writable;paint(button.parts.code,(isFavorite(kind,row)?'★ ':'')+kind+' '+row.port+' · '+(signalSource(row)==='robot'?'机器人':signalSource(row)==='plc'?'PLC':'未确定来源'));paint(button.parts.name,row.name||'未命名');paint(button.parts.value,fresh()?row.value:null);paint(button.parts.caption,kind==='DO'?(row.caption||'暂无读回'):(row.changed?(row.change||'本次有变化'):'实时输入'));button.classList.toggle('on',row.value===1&&fresh());button.classList.toggle('unknown',row.value==null||!fresh());button.classList.toggle('changed',kind==='DI'&&row.changed);button.classList.toggle('readonly',kind==='DI');button.setAttribute('aria-label',kind+row.port+' '+(row.name||'')+' 当前 '+(row.value==null?'未知':row.value));}
for(const [key,button] of signalNodes)if(!wanted.has(key)){button.wrap.remove();signalNodes.delete(key);}text('signalCount',kind+' · 显示 '+Math.min(renderLimit,rows.length)+' / '+rows.length+' 点 · '+(source||[]).filter(r=>r.value!=null).length+' 点有读回');$('signalEmpty').hidden=rows.length>0;$('signalEmpty').textContent=(source||[]).length?'没有符合筛选的点位，可点“清除筛选”。':'请在电脑读取 IO 配置并连接。';$('moreSignals').hidden=rows.length<=renderLimit;paint($('moreSignals'),'加载更多（剩余 '+Math.max(0,rows.length-renderLimit)+' 点）');renderAvailability();}
function showBlock(block){text('blockDetailTitle',block.name);text('blockDetailMeta','v'+block.version+' · '+block.count+' 个主步骤 · 内容在电脑编辑保存');const rows=$('blockDetailSteps');rows.replaceChildren();for(const step of block.preview||[]){const div=document.createElement('div'),title=document.createElement('b'),detail=document.createElement('p');div.className='stepPreview';div.style.marginLeft=Math.min(4,step.depth||0)*12+'px';title.textContent=(step.branch?'['+step.branch+'] ':'')+(step.name||step.type||'步骤');detail.className='detail';detail.textContent=step.detail||step.type||'';div.append(title,detail);rows.append(div);}if(!rows.childElementCount){const p=document.createElement('p');p.textContent='电脑端尚未提供步骤预览。';rows.append(p);}$('blockDialog').showModal();}
function renderBlocks(){const wanted=new Set(),filter=$('blockSearch').value.toLowerCase().trim();for(const block of state.blocks||[]){if(filter&&!block.name.toLowerCase().includes(filter))continue;wanted.add(block.id);let row=blockNodes.get(block.id);if(!row){const wrap=document.createElement('div'),label=document.createElement('button'),name=document.createElement('b'),meta=document.createElement('small'),button=document.createElement('button');wrap.className='block';label.className='blockName';button.textContent='执行';label.append(name,meta);wrap.append(label,button);$('blocks').append(wrap);row={row:wrap,label,name,meta,button};blockNodes.set(block.id,row);}paint(row.name,block.name);paint(row.meta,(block.category==='action'?'动作':'动作块')+' · v'+block.version+' · '+block.count+' 步');row.label.onclick=()=>showBlock(block);row.button.onclick=()=>confirmAction('执行动作块',block.name+' · v'+block.version+'\n执行一次；块内部循环沿用已保存配置。',()=>command('block_run',{block_id:block.id,version:block.version,context:state.context}));}for(const [key,row] of blockNodes)if(!wanted.has(key)){row.row.remove();blockNodes.delete(key);}$('blockEmpty').hidden=wanted.size>0;}
function renderEnd(){const viz=state.viz||{},report=viz.last_end;$('endCollecting').hidden=!viz.end_collecting;if(!report)return;if(lastEndId!==report.id){lastEndId=report.id;$('endAlert').hidden=false;}text('endAlertTitle','Viz · '+report.title);text('endAlertText',(report.step&&report.step!=='未确认'?report.step+' · ':'')+report.reason);const key=report.id+'|'+report.revision+'|'+(report.logs||[]).length;if(reportKey===key)return;reportKey=key;$('vizEndPanel').hidden=false;text('endBadge',report.title);$('endBadge').className='badge '+(report.status==='error'?'bad':report.status==='completed'?'running':'');text('endTime',new Date(report.ended_at*1000).toLocaleString('zh-CN',{hour12:false})+(report.elapsed!=null?' · 用时 '+report.elapsed+' 秒':''));text('endStep','位置：'+(report.step||'未确认'));text('endStepBasis',report.step_basis||'');text('endReason',report.reason);const plans=$('endPlans');plans.replaceChildren();const heading=document.createElement('b');heading.textContent='本轮规划记录';plans.append(heading);if(!(report.planning||[]).length){const p=document.createElement('p');p.className='detail';p.textContent='本次没有取得可关联的规划记录。';plans.append(p);}for(const plan of report.planning||[]){const p=document.createElement('p');p.className='detail';p.textContent=(plan.is_success===true?'规划成功':plan.is_success===false?'规划失败':'结果未提供')+' · '+plan.tasks.join(' → ')+(plan.plan_consumed_time!=null?' · '+plan.plan_consumed_time+' ms':'');plans.append(p);}text('endLogs',(report.logs||[]).map(r=>r.line).join('\n')||'没有取得可归因到本轮工程的日志。');text('endRaw',(Object.keys(report.exit_info||{}).length?'Viz退出信息\n'+JSON.stringify(report.exit_info,null,2):'Viz未提供明确的退出信息。')+((report.planning_failure||[]).length?'\n失败规划详情\n'+JSON.stringify(report.planning_failure,null,2):''));text('endNotes',(report.evidence_notes||[]).join('\n'));}
function renderViz(){const v=state.viz||{},source=v.source||{},identity=JSON.stringify(source);text('vizBadge',!v.connected?'未连接':v.running===true?'运行中':v.running===false?'已停止':'状态待确认');$('vizBadge').classList.toggle('running',v.running===true);$('vizProjectCard').classList.toggle('is-running',v.connected&&v.running===true);text('vizProject',source.project?source.project.replace(/[\\/]+$/,'').split(/[\\/]/).pop():'请在电脑打开 Viz 工程');text('vizPath',source.project?source.project+' · PID '+source.pid:'');const redundantStatus=['Viz 已停止','Viz已停止','Viz 运行中','Viz运行中'].includes(v.message);
$('vizMessage').hidden=display.layout==='compact'&&(!v.message||redundantStatus);
text('vizMessage',v.message||'');text('vizActual',v.connected&&v.percent!=null?Number(v.percent).toFixed(1).replace(/\.0$/,'')+'%':'—');if(identity!==vizIdentity){vizIdentity=identity;if(v.percent!=null)$('vizSpeed').value=Number(v.percent).toFixed(1);}renderEnd();}
function renderStationControl(){
 const control=state.station_control||{}, models=control.models||[];
 const group=$('stationModels'), key=JSON.stringify([control.revision,models]);
 if(group.dataset.models!==key){
  group.dataset.models=key;
  group.replaceChildren();
  for(const model of models){
   const button=document.createElement('button');
   button.type='button';
   button.classList.add('glass-button');
   button.textContent=model.name;
   button.dataset.model=model.id;
   button.dataset.live='';
   button.onclick=()=>command('station_select_model',{model:model.id,revision:control.revision});
   group.append(button);
  }
 }
 for(const button of group.children){
  const selected=button.dataset.model===control.selected;
  button.classList.toggle('selected',selected);
  button.setAttribute('aria-pressed',String(selected));
  button.disabled=!fresh()||!accessOk()||pending||!!control.busy;
 }
 text('stationModelStatus',control.message||'在电脑选用含工件型号的工作站方案。');
}
function renderRobot(){const robot=state.robot||{},s=robot.state||{},caps=robot.capabilities||{},identity=s.session||s.identity||'';text('robotBadge',!robot.connected?'未连接':robot.fresh?'控制器在线':'状态已过期');text('robotIdentity',s.identity||'等待控制器');text('robotServo',robot.fresh?(s.servo===true?'ON':s.servo===false?'OFF':'—'):'—');text('robotMode',s.mode||'—');text('robotActual',robot.fresh&&s.auto_override!=null?s.auto_override+'%':'—');text('robotArm',robot.unlocked?'锁定机器人控制':'解锁机器人控制');text('robotLease',robot.unlocked?'解锁剩余 '+Number(s.unlock_remaining||0).toFixed(1)+' 秒':'机器人控制已锁定');text('servoReason',caps.servo?.supported?'伺服请求以控制器状态读回为准。':caps.servo?.reason||'等待控制器伺服能力。');const cap=caps.auto_override||{};text('robotSpeedReason',cap.supported?(s.override_readback_kind==='external_input'?'显示外部倍率输入通道读回；实际运行效果需现场核对。':'控制柜读回 · 范围 '+cap.minimum+'～'+cap.maximum+'% · 步长 '+(cap.step||1)+'%'):cap.reason||'等待控制器倍率能力。');if(cap.supported){$('robotSpeed').min=cap.minimum;$('robotSpeed').max=cap.maximum;$('robotSpeed').step=cap.step||1;}if(identity!==robotIdentity){robotIdentity=identity;if(s.auto_override!=null)$('robotSpeed').value=s.auto_override;}text('robotMessage',robot.message);}
function updateReadback(){if(!targetPending||!state)return;if(targetPending.context!==state.context){notice('IO来源已变化，上一请求的结果需在电脑核对。',true);targetPending=null;return;}const row=(state.do_signals||[]).find(x=>x.port===targetPending.port);if(fresh()&&row?.value===targetPending.target){notice('DO'+row.port+' 目标 '+targetPending.target+' · 当前读回 '+row.value+'；DI变化见下方记录。');targetPending=null;}else if(Date.now()>targetPending.until){notice('DO'+targetPending.port+' 目标 '+targetPending.target+' 尚未确认，请查看电脑记录；没有重发。',true);targetPending=null;}}
function render(){renderWorkstationUpdates();if($('trialDialog').open)renderTrial();renderAccess();renderDesktopContext();text('linkState','电脑在线'+(state.phone_count>1?' · '+state.phone_count+'台已配对':''));$('linkState').classList.add('live');text('sampleAge',new Date().toLocaleTimeString('zh-CN',{hour12:false}));text('ioConnection',state.connection);const armed=state.armed,lease=armed?(state.running?'流程执行中 · 计时暂停':Number(state.remaining).toFixed(1)+' 秒后锁定'):'空闲 '+state.idle_seconds+' 秒自动锁定';for(const id of ['ioArmLabel','actionArmLabel','linkArmLabel'])text(id,armed?'手动控制已使能':'手动控制已锁定');for(const id of ['ioLease','actionLease','linkLease'])text(id,lease);for(const id of ['ioArm','actionArm','linkArm'])text(id,armed?'锁定':'开启使能');$('ioArm').closest('.lease').classList.toggle('armed',!!armed);text('feedback',state.feedback||'操作 DO 后显示变化和用时。');text('independent',state.independent||'');$('independent').hidden=!state.observing&&!state.independent;text('execution',(state.execution_name||'')+'\n'+(state.execution||''));if(currentTab==='io')renderSignals();if(currentTab==='actions')renderBlocks();if(currentTab==='links')renderLinks();if(currentTab==='viz'||display.layout==='compact'&&currentTab==='station')renderViz();else renderEnd();if(currentTab==='robot')renderRobot();renderSignalDetail();updateReadback();renderAvailability();}
let confirmedAction=null;
function confirmAction(title,detail,callback,run=false){text('confirmTitle',title);text('confirmDetail',detail);$('runMode').hidden=!run;document.querySelectorAll('[name=mode]').forEach(r=>r.checked=false);$('confirmYes').disabled=run;$('confirmDialog').returnValue='';confirmedAction=callback;$('confirmDialog').showModal();}
function switchTab(name,scroll=true){
 const compact=display.layout==='compact';
 if(compact&&name==='viz')name='station';
 const changed=currentTab!==name;
 currentTab=name;
 $('controlView').dataset.page=name;
 for(const tab of ['io','links','actions','station','viz','robot'])
  $(tab+'Page').hidden=tab!==name&&!(compact&&name==='station'&&tab==='viz');
 const selected=compact&&name==='actions'?'io':name;
 const tabPosition={station:0,io:1,links:2,robot:3};
 if(compact)$('mobileTabs').style.setProperty('--active-tab',tabPosition[selected]??0);
 document.querySelectorAll('[data-tab]').forEach(button=>{
  const active=button.dataset.tab===selected;
  button.classList.toggle('selected',active);
  if(active)button.setAttribute('aria-current','page');
  else button.removeAttribute('aria-current');
 });
 if(changed&&scroll)window.scrollTo(0,0);
 if(fresh())render();
}
function renderFilters(){
 $('advancedFilters').hidden=display.layout==='compact'&&!advancedFilters;
 $('filterToggle').setAttribute('aria-expanded',String(advancedFilters));
 $('quickFavorites').setAttribute('aria-pressed',String(onlyFavorites));
 $('quickFavorites').classList.toggle('selected',onlyFavorites);
 const active=!!$('signalSearch').value.trim()||!!$('rangeFrom').value.trim()||
  !!$('rangeTo').value.trim()||sourceFilter!=='all'||onlyFavorites;
 $('resetActiveFilters').hidden=!active;
 $('filterToggle').classList.toggle('selected',!!$('rangeFrom').value.trim()||!!$('rangeTo').value.trim()||sourceFilter!=='all');
}
$('openActions').onclick=()=>switchTab('actions');
$('returnIo').onclick=()=>switchTab('io');
$('filterToggle').onclick=()=>{advancedFilters=!advancedFilters;renderFilters();};
$('quickFavorites').onclick=()=>$('favoritesOnly').click();
$('resetActiveFilters').onclick=()=>$('clearFilters').click();
for(const id of ['signalSearch','rangeFrom','rangeTo'])$(id).addEventListener('input',renderFilters);
for(const button of document.querySelectorAll('[data-source],#favoritesOnly,#clearFilters'))
 button.addEventListener('click',()=>queueMicrotask(renderFilters));

document.querySelectorAll('[name=mode]').forEach(r=>r.onchange=()=>{$('confirmYes').disabled=false;});$('confirmDialog').addEventListener('close',()=>{const callback=confirmedAction;confirmedAction=null;if($('confirmDialog').returnValue==='apply'&&callback)callback();});
$('pairForm').onsubmit=async e=>{e.preventDefault();const button=$('pairForm').querySelector('button');button.disabled=true;try{const result=await request('/api/pair',{code:$('pairCode').value});token=result.token;sessionStorage.setItem('gzc-mobile-token',token);text('pairError','');$('pairCode').value='';paired(true);await poll();}catch(error){text('pairError',error.message);}finally{button.disabled=false;}};
$('unpair').onclick=async()=>{try{if(token)await request('/api/unpair',{});}catch{}token='';state=null;targetPending=null;sessionStorage.removeItem('gzc-mobile-token');paired(false);};document.querySelectorAll('[data-tab]').forEach(b=>b.onclick=()=>switchTab(b.dataset.tab));
function filterChanged(){renderLimit=60;renderSignals();}for(const k of ['Do','Di'])$('show'+k).onclick=()=>{kind=k.toUpperCase();$('showDo').classList.toggle('selected',kind==='DO');$('showDi').classList.toggle('selected',kind==='DI');filterChanged();};for(const field of ['signalSearch','rangeFrom','rangeTo'])$(field).oninput=filterChanged;document.querySelectorAll('[data-source]').forEach(b=>b.onclick=()=>{sourceFilter=b.dataset.source;document.querySelectorAll('[data-source]').forEach(x=>x.classList.toggle('selected',x===b));filterChanged();});$('favoritesOnly').onclick=()=>{onlyFavorites=!onlyFavorites;$('favoritesOnly').classList.toggle('selected',onlyFavorites);filterChanged();};$('clearFilters').onclick=()=>{sourceFilter='all';onlyFavorites=false;for(const id of ['signalSearch','rangeFrom','rangeTo'])$(id).value='';document.querySelectorAll('[data-source]').forEach(b=>b.classList.toggle('selected',b.dataset.source==='all'));$('favoritesOnly').classList.remove('selected');filterChanged();};$('moreSignals').onclick=()=>{renderLimit+=60;renderSignals();};$('blockSearch').oninput=renderBlocks;$('linkSearch').oninput=renderLinks;
$('robotReconnect').onclick=()=>command('robot_connect');$('connectIo').onclick=()=>command('io_connect');for(const id of ['ioArm','actionArm','linkArm'])$(id).onclick=()=>command('io_enable',{enabled:!state.armed});for(const id of ['stopFlow','stopIoFlow','stopLinkFlow'])$(id).onclick=()=>command('io_stop');$('observeStart').onclick=()=>command('observe_start');$('observeStop').onclick=()=>command('observe_stop');
$('vizAttach').onclick=()=>command('viz_attach',{pid:state.preferred_viz_pid||0,port:state.preferred_viz_port||0});$('vizRun').onclick=()=>{const source=state.viz?.source;confirmAction('启动 Viz 工程',source?.project||'未读取工程',()=>{const selected=document.querySelector('[name=mode]:checked');if(selected)command('viz_run',{source,simulate:selected.value==='simulation',confirmed:true});},true);};$('vizStop').onclick=()=>command('viz_stop',{source:state.viz?.source});$('vizApply').onclick=()=>{const source=state.viz?.source,percent=Number($('vizSpeed').value);if(!Number.isFinite(percent)||percent<=0||percent>100)return notice('Viz 倍率须大于0且不超过100%。',true);confirmAction('修改 Viz 执行倍率',source.project+'\n目标：'+percent+'%',()=>command('viz_speed',{source,percent,confirmed:true}));};$('robotArm').onclick=()=>command(state.robot.unlocked?'robot_lock':'robot_arm');for(const [id,value] of [['servoOn',true],['servoOff',false]])$(id).onclick=()=>{const session=state.robot.state?.session;confirmAction(value?'机器人伺服上电':'机器人伺服下电',state.robot.state?.identity||'',()=>command('robot_servo',{session,value}));};$('robotApply').onclick=()=>{const robot=state.robot,session=robot.state?.session,percent=Number($('robotSpeed').value),cap=robot.capabilities?.auto_override;if(!Number.isFinite(percent)||percent<cap.minimum||percent>cap.maximum)return notice('目标超出当前控制器倍率范围。',true);confirmAction('修改机器人实际倍率',(robot.state?.identity||'')+'\n目标：'+percent+'%',()=>command('robot_speed',{session,percent}));};
$('saveSignalName').onclick=async()=>{if(!openSignal)return;const selected=openSignal;const result=await command('io_rename',{context:selected.context,kind:selected.kind,port:selected.port,name_edit:selected.nameEdit,name:$('signalNameEdit').value});if(result&&openSignal===selected&&state?.context===selected.context){const row=((selected.kind==='DO'?state.do_signals:state.di_signals)||[]).find(x=>x.port===selected.port);selected.nameEdit=row?.name_edit;}};
$('closeSignalDetail').onclick=()=>{$('signalDialog').close();openSignal=null;};$('signalDialog').addEventListener('close',()=>openSignal=null);$('favoriteSignal').onclick=()=>{if(!openSignal)return;const rows=openSignal.kind==='DO'?state.do_signals:state.di_signals,row=rows.find(x=>x.port===openSignal.port);if(!row)return;localFavorites[favoriteKey(openSignal.kind,row.port)]=!isFavorite(openSignal.kind,row);localStorage.setItem('gzc-mobile-favorites',JSON.stringify(localFavorites));renderSignalDetail();renderSignals();};$('closeBlockDetail').onclick=()=>$('blockDialog').close();$('viewLatestEnd').onclick=()=>{switchTab('viz');$('endAlert').hidden=true;$('vizEndPanel').scrollIntoView({block:'start'});};$('copyEndReport').onclick=async()=>{const value=JSON.stringify(state.viz.last_end,null,2);try{if(navigator.clipboard&&window.isSecureContext)await navigator.clipboard.writeText(value);else{const area=document.createElement('textarea');area.value=value;document.body.append(area);area.select();const copied=document.execCommand('copy');area.remove();if(!copied)throw Error();}notice('已复制本次结束报告。');}catch{notice('浏览器不允许复制，可展开依据查看。',true);}};
for(const row of document.querySelectorAll('[data-speed-target]'))for(const button of row.querySelectorAll('button'))button.onclick=()=>{$(row.dataset.speedTarget).value=button.dataset.value;notice('目标已填入，点击应用并确认后才会发送。');};
function applyDisplay(){document.documentElement.dataset.layout=display.layout;let theme=display.theme;if(theme==='desktop')theme=state?.appearance?.dark===false?'light':'dark';if(theme==='system')theme=matchMedia('(prefers-color-scheme:light)').matches?'light':'dark';document.documentElement.dataset.theme=theme;document.documentElement.dataset.material=display.glass==='desktop'?(state?.appearance?.glass===false?'plain':'glass'):display.glass;document.documentElement.dataset.motion=state?.appearance?.motion===false?'off':'on';localStorage.setItem('gzc-mobile-display',JSON.stringify(display));document.querySelectorAll('[data-theme-choice]').forEach(b=>b.classList.toggle('selected',b.dataset.themeChoice===display.theme));document.querySelectorAll('[data-glass]').forEach(b=>b.classList.toggle('selected',b.dataset.glass===display.glass));document.querySelectorAll('[data-poll]').forEach(b=>b.classList.toggle('selected',Number(b.dataset.poll)===Number(display.poll)));}
document.querySelectorAll('[data-glass]').forEach(b=>b.onclick=()=>{display.glass=b.dataset.glass;applyDisplay();});$('pageSettings').onclick=()=>$('settingsDialog').showModal();$('closeSettings').onclick=()=>$('settingsDialog').close();document.querySelectorAll('[data-theme-choice]').forEach(b=>b.onclick=()=>{display.theme=b.dataset.themeChoice;applyDisplay();});document.querySelectorAll('[data-poll]').forEach(b=>b.onclick=()=>{display.poll=Number(b.dataset.poll);applyDisplay();nextPoll=0;});applyDisplay();
for(const button of document.querySelectorAll('[data-layout-choice]'))button.onclick=()=>{
 display.layout=button.dataset.layoutChoice;
 applyDisplay();
 updateLayout();
};
let appliedLayout='',compactVizSpeedOpen=false;
function updateLayout(){
 const compact=display.layout==='compact';
 if(display.layout!==appliedLayout){
  if(appliedLayout==='compact')compactVizSpeedOpen=$('vizSpeedPanel').open;
  if(compact){
   $('vizProjectCard').querySelector('.vizProjectTitle').append($('vizAttach'));
   $('vizProjectCard').insertBefore($('stationModelPanel'),$('vizActionRow'));
   $('settingsFooter').insertBefore($('unpair'),$('closeSettings'));
   $('linkControls').append($('stopLinkFlow'));
  }else{
   $('vizHeading').append($('vizAttach'));
   $('stationPage').append($('stationModelPanel'));
   $('mobileHeaderTools').append($('unpair'));
   $('linkPageTitle').append($('stopLinkFlow'));
  }
  $('vizSpeedPanel').open=compact?compactVizSpeedOpen:true;
  appliedLayout=display.layout;
 }
 for(const button of document.querySelectorAll('[data-layout-choice]')){
  const active=button.dataset.layoutChoice===display.layout;
  button.classList.toggle('selected',active);
  button.setAttribute('aria-pressed',String(active));
 }
 renderFilters();
 switchTab(currentTab,false);
}
updateLayout();
setInterval(()=>{if(token&&!document.hidden&&Date.now()>=nextPoll)poll();if(lastOk&&!fresh()){lost('连接中断 · 操作已停用');renderSignals();}if(targetPending)updateReadback();},200);document.addEventListener('visibilitychange',()=>{if(!document.hidden)poll();});paired(!!token);if(token)poll();

$('openStationDevices').onclick=()=>$('stationDevices').showModal();
const deviceControls={reconnectIo:'io',reconnectRobot:'robot',reconnectViz:'viz',reconnectCamera:'camera'};
function renderDeviceActions(){
 const ready=fresh()&&!state.device_reconnect?.busy;
 const idle=!state.armed&&!state.busy&&!state.robot?.unlocked&&state.robot?.state?.running!==true&&state.viz?.running!==true;
 for(const id of Object.keys(deviceControls))liveButton(id,ready&&idle);
}
for(const [id,device] of Object.entries(deviceControls))$(id).onclick=()=>{
 if(device==='viz'){
  const source=state.viz?.source||{};
  command('viz_attach',{project:state.preferred_viz_project||source.project||'',
   pid:state.preferred_viz_pid||source.pid||0,port:state.preferred_viz_port||source.port||0});
 }else command('device_reconnect',{device});
};

function renderDesktopContext(){
 const station=state.station||{};text('stationName',station.name||'电脑未选择方案');text('stationVision',station.vision?'Vision · '+station.vision:'');
 const devices=[['sharedIo',state.connected&&state.healthy,state.connected],['sharedRobot',state.robot?.fresh,state.robot?.connected],
  ['sharedViz',state.viz?.connected,false],['sharedCamera',station.camera_connected,false]];
 const available=fresh();
 for(const [id,online,linked] of devices){
  text(id,!available?'待更新':online?'在线':linked?'等待读回':'未连接');
  $(id).classList.toggle('online',available&&!!online);
 }
 text('openStationDevices',available?'设备 '+devices.filter(([,online])=>online).length+'/4':'设备');
 const update=available?state.device_reconnect:null;
 text('deviceReconnectStatus',update?.message||'');
 $('deviceReconnectStatus').hidden=!update?.message;
 const key=JSON.stringify(state.appearance||{});if(key!==desktopAppearanceKey){desktopAppearanceKey=key;applyDisplay();}
}

function renderWorkstationUpdates(){
 const online=fresh(), waiting=online&&state.waiting;
 $('waitingCard').hidden=!waiting;
 text('waitingStatus',waiting?state.execution:'');
 const ports=waiting?state.waiting_ports||[]:[];
 $('showWaitingDi').hidden=ports.length===0;
 if($('waitingDiDialog').open){
  const rows=ports.map(port=>(state.di_signals||[]).find(signal=>signal.port===port)||{port});
  const messages=rows.map(row=>'DI'+row.port+(row.name?' · '+row.name:'')+
   ' · '+(row.value==null?'暂无读回':row.value));
  if(!messages.length)messages.push(online?'当前等待已经结束。':'电脑连接中断。');
  const list=$('waitingDiList');
  if(JSON.stringify(messages)!==list.dataset.messages){
   list.dataset.messages=JSON.stringify(messages);
   list.replaceChildren(...messages.map(value=>{const item=document.createElement('li');item.textContent=value;return item;}));
  }
 }
 const upload=online?state.program_upload:null;
 $('programUpload').hidden=!upload;
 if(!upload)return;
 text('programUploadStatus',({sending:'正在上传机器人程序',verified:'程序已上传并回读核验',
  error:'程序上传未核验'})[upload.status]||'程序上传');
 text('programUploadDetail',[upload.model,upload.version,upload.folder,upload.message].filter(Boolean).join(' · '));
}
$('showWaitingDi').onclick=()=>{
 if(!fresh()||!state.waiting)return;
 $('waitingDiDialog').showModal();
 renderWorkstationUpdates();
};

// The desktop owns both the configuration and alternating direction. No local action copy.
function linkTargets(link){return (link.outputs||[]).map(x=>'DO'+x.port+'='+x.target).join('；');}
let linkEditor=null;
function linkRunReason(row){if(!accessOk())return '请先验证密码。';if(!fresh())return '电脑状态未更新，请等待读回。';if(pending)return '上一个请求正在确认，请稍候。';if(!state.connected)return 'IO 未连接，请先连接。';if(!state.healthy)return 'IO 连接异常，请查看电脑连接状态。';if(!state.armed)return '请先点击联动页上方的“开启使能”。';if(state.busy||row.item.executing)return 'DO 写出尚未确认，请稍候。';if(!row.item.outputs?.length)return '此联动尚未配置 DO，请长按修改。';const unknown=row.item.outputs.filter(x=>x.actual==null);if(unknown.length)return '尚无实际读回：'+unknown.map(x=>'DO'+x.port).join('、')+'。';return ''; }
function bindLinkTile(row){
 const button=row.button;let timer=null,origin=null,suppress=false;
 const cancel=()=>{clearTimeout(timer);timer=null;};
 button.addEventListener('pointerdown',event=>{if(event.button!==0)return;cancel();suppress=false;origin={x:event.clientX,y:event.clientY};timer=setTimeout(()=>{timer=null;suppress=true;openLinkEditor(row.item);},650);});
 button.addEventListener('pointermove',event=>{if(origin&&Math.hypot(event.clientX-origin.x,event.clientY-origin.y)>10){cancel();suppress=true;}});
 button.addEventListener('pointerup',()=>{cancel();origin=null;});
 button.addEventListener('pointercancel',()=>{cancel();origin=null;suppress=true;});
 // Touch release emits pointerleave before click; only leaving an active press cancels it.
 button.addEventListener('pointerleave',()=>{if(!origin)return;cancel();origin=null;suppress=true;});
 button.addEventListener('contextmenu',event=>{event.preventDefault();cancel();suppress=true;openLinkEditor(row.item);});
 button.addEventListener('click',()=>{cancel();origin=null;if(suppress){suppress=false;return;}if(!accessOk())return showAccess();const reason=linkRunReason(row);if(reason)return notice(reason,true);const item=row.item;command('link_run',{link_id:item.id,revision:item.revision,context:state.context});});
 button.addEventListener('keydown',event=>{if(event.key==='ContextMenu'||event.key==='F10'&&event.shiftKey){event.preventDefault();openLinkEditor(row.item);}});
 row.cancelHold=()=>{cancel();origin=null;suppress=true;};
}
document.addEventListener('visibilitychange',()=>{if(document.hidden)for(const row of linkNodes.values())row.cancelHold();});
function renderLinks(){
 if(!state)return;const wanted=new Set(),filter=$('linkSearch').value.trim().toLowerCase();let index=0;
 for(const link of state.linkages||[]){
  if(filter&&!(link.name+' '+linkTargets(link)).toLowerCase().includes(filter))continue;wanted.add(link.id);let row=linkNodes.get(link.id);
  if(!row){const button=document.createElement('button'),code=document.createElement('span'),name=document.createElement('span'),targets=document.createElement('span'),actual=document.createElement('span');button.className='signal linkageTile';button.dataset.live='1';code.className='code';name.className='name';targets.className='linkTargets';actual.className='caption';button.append(name,code,targets,actual);row={card:button,button,code,name,targets,actual,item:link,runDisabled:true};bindLinkTile(row);linkNodes.set(link.id,row);$('linkages').append(button);}
  if($('linkages').children[index]!==row.card)$('linkages').insertBefore(row.card,$('linkages').children[index]||null);index++;row.item=link;
  paint(row.code,link.executing?'DO · 执行中':'DO · 下次');paint(row.name,link.name);paint(row.targets,linkTargets(link));paint(row.actual,'读回 '+(link.outputs||[]).map(x=>x.port+'='+(fresh()&&x.actual!=null?x.actual:'—')).join('；'));row.button.classList.toggle('executing',!!link.executing);row.button.setAttribute('aria-label',link.name+'，下次 '+linkTargets(link)+'，长按修改');
 }
 for(const [id,row] of linkNodes)if(!wanted.has(id)){row.cancelHold();row.card.remove();linkNodes.delete(id);}
 $('linkEmpty').hidden=wanted.size>0;paint($('linkEmpty'),filter?'没有匹配的联动。':'在电脑保存联动后自动显示。');renderLinkDi();renderAvailability();
}
function renderLinkDi(){
 const observation=state?.link_observation||{},wanted=new Set();text('linkDiTitle',[observation.name,observation.status].filter(Boolean).join(' · ')||'尚未执行');
 for(const signal of observation.signals||[]){wanted.add(signal.port);let row=linkDiNodes.get(signal.port);if(!row){const card=document.createElement('article'),code=document.createElement('span'),name=document.createElement('span'),value=document.createElement('b'),change=document.createElement('span');card.className='signal readonly changed linkedDiTile';code.className='code';name.className='name';value.className='value';change.className='caption';card.append(code,name,value,change);row={card,code,name,value,change};linkDiNodes.set(signal.port,row);$('linkDiCards').append(card);}paint(row.code,'DI '+signal.port);paint(row.name,signal.name||'');paint(row.value,fresh()?signal.value:null);paint(row.change,(signal.path||[]).slice(-5).join(' → ')+' · '+Number(signal.seconds||0).toFixed(2)+' s');}
 for(const [id,row] of linkDiNodes)if(!wanted.has(id)){row.card.remove();linkDiNodes.delete(id);}$('linkDiEmpty').hidden=wanted.size>0;text('linkDiEmpty',observation.collecting?'正在观察，尚无变化。':observation.name?'本次没有 DI 变化。':'仅显示本次变化。');
}
function addLinkEditRow(port='',value=0){
 const row=document.createElement('div'),label=document.createElement('label'),input=document.createElement('input'),choices=document.createElement('div'),remove=document.createElement('button');row.className='linkEditRow';label.textContent='DO';input.type='number';input.min='0';input.max='2147483647';input.step='1';input.required=true;input.value=port;input.setAttribute('aria-label','DO 编号');row._value=value;choices.className='segmented';for(const target of [0,1]){const button=document.createElement('button');button.type='button';button.textContent=target;button.classList.toggle('selected',target===value);button.setAttribute('aria-pressed',String(target===value));button.onclick=()=>{row._value=target;for(const other of choices.children){const on=Number(other.textContent)===target;other.classList.toggle('selected',on);other.setAttribute('aria-pressed',String(on));}};choices.append(button);}remove.type='button';remove.className='text small';remove.textContent='移除';remove.onclick=()=>row.remove();label.append(input);row.append(label,choices,remove);$('linkEditRows').append(row);
}
function openLinkEditor(item){
 if(!accessOk())return showAccess();if(!fresh())return notice('电脑状态未更新，请稍后修改。',true);if(state.busy)return notice('当前动作尚未结束，请稍后修改。',true);if($('linkEditDialog').open)return;
 linkEditor={id:item.id,revision:item.revision,context:state.context};$('linkEditName').value=item.name;$('linkEditSeconds').value=item.seconds;$('linkEditRows').replaceChildren();for(const signal of item.base_outputs||[])addLinkEditRow(signal.port,signal.value);text('linkEditError','');$('linkEditDialog').showModal();
}
$('linkEditAdd').onclick=()=>addLinkEditRow();$('linkEditCancel').onclick=()=>$('linkEditDialog').close();$('linkEditDialog').addEventListener('close',()=>linkEditor=null);
$('linkEditForm').onsubmit=async event=>{event.preventDefault();if(!linkEditor)return;const outputs=[...$('linkEditRows').children].map(row=>({port:Number(row.querySelector('input').value),value:row._value}));if(outputs.length<2||new Set(outputs.map(x=>x.port)).size!==outputs.length)return text('linkEditError','至少两个 DO，编号不能重复。');$('linkEditSave').disabled=true;const result=await command('link_save',{link_id:linkEditor.id,revision:linkEditor.revision,context:linkEditor.context,name:$('linkEditName').value,seconds:Number($('linkEditSeconds').value),outputs});$('linkEditSave').disabled=false;if(result)$('linkEditDialog').close();else text('linkEditError',$('operationResult').textContent);};

function renderAccess(){const access=state?.access;$('accessBanner').hidden=!access?.enabled;text('accessLabel',access?.valid?'使用验证 · 剩余 '+Math.ceil(Number(access.remaining||0)/60)+' 分钟':'验证已到期 · 停止仍可用');text('verifyAccess',access?.valid?'重新验证':'验证');$('accessStopIo').disabled=!fresh()||!state?.connected;$('accessStopViz').disabled=!fresh()||!state?.viz?.connected;const active=!!(state?.connected&&(state.running||state.busy)||state?.viz?.connected&&state.viz.running!==false);$('accessStopRow').hidden=!active;$('recoveryStopRow').hidden=!active;$('recoveryStopIo').disabled=!fresh()||!state?.connected;$('recoveryStopViz').disabled=!fresh()||!state?.viz?.connected;if(accessDialogNeedsGrant&&access?.valid&&$('accessDialog').open)$('accessDialog').close();}
$('verifyAccess').onclick=showAccess;$('closeAccess').onclick=()=>$('accessDialog').close();$('accessDialog').addEventListener('close',()=>$('accessPassword').value='');$('accessForm').onsubmit=async event=>{event.preventDefault();$('submitAccess').disabled=true;try{await request('/api/verify',{code:$('accessPassword').value});$('accessPassword').value='';await poll();if(accessOk())$('accessDialog').close();else text('accessError','密码已通过，正在等待电脑同步。');}catch(error){text('accessError',error.message);}finally{$('accessPassword').value='';$('submitAccess').disabled=false;}};

$('accessStopIo').onclick=()=>command('io_stop');$('accessStopViz').onclick=()=>command('viz_stop',{source:state?.viz?.source});

let recoveryTicket='',recoverySource='pair',recoveryBusy=false;
function clearRecovery(){recoveryTicket='';for(const id of ['recoveryAdmin','recoveryNew','recoveryConfirm'])$(id).value='';text('recoveryError','');}
function openRecovery(source){clearRecovery();recoverySource=source;if($('accessDialog').open)$('accessDialog').close();$('recoveryAdmin').hidden=false;$('recoveryAdmin').required=true;$('recoveryNewFields').hidden=true;for(const id of ['recoveryNew','recoveryConfirm'])$(id).required=false;text('recoveryTitle','管理员验证');text('recoverySubmit','下一步');$('recoveryDialog').showModal();$('recoveryAdmin').focus();}
$('forgotPair').onclick=()=>openRecovery('pair');$('forgotAccess').onclick=()=>openRecovery('access');$('recoveryDialog').addEventListener('close',clearRecovery);$('recoveryBack').onclick=()=>{if(recoveryTicket){const source=recoverySource;$('recoveryDialog').close();openRecovery(source);}else{$('recoveryDialog').close();if(recoverySource==='access')showAccess();}};
$('recoveryForm').onsubmit=async event=>{event.preventDefault();if(recoveryBusy)return;text('recoveryError','');recoveryBusy=true;$('recoverySubmit').disabled=true;try{if(!recoveryTicket){const result=await request('/api/recovery',{code:$('recoveryAdmin').value});recoveryTicket=result.ticket;$('recoveryAdmin').value='';$('recoveryAdmin').hidden=true;$('recoveryAdmin').required=false;$('recoveryNewFields').hidden=false;for(const id of ['recoveryNew','recoveryConfirm'])$(id).required=true;text('recoveryTitle','设置新密码');text('recoverySubmit','保存');$('recoveryNew').focus();}else{if($('recoveryNew').value!==$('recoveryConfirm').value)throw Error('两次密码不一致。');const result=await request('/api/reset',{ticket:recoveryTicket,password:$('recoveryNew').value,confirm:$('recoveryConfirm').value});token=result.token;sessionStorage.setItem('gzc-mobile-token',token);$('recoveryDialog').close();$('pairCode').value='';paired(true);await poll();notice('密码已保存。');}}catch(error){text('recoveryError',error.message);$('recoveryAdmin').value='';}finally{recoveryBusy=false;$('recoverySubmit').disabled=false;}};
$('recoveryStopIo').onclick=()=>command('io_stop');$('recoveryStopViz').onclick=()=>command('viz_stop',{source:state?.viz?.source});

let trialScope='',trialSelected=new Set(),trialValues=new Map();const trialNodes=new Map();
function openTrial(){if(!accessOk())return showAccess();trialScope=state.context;trialSelected=new Set();trialValues=new Map();for(const row of $('linkEditRows').children){const port=Number(row.querySelector('input').value);if(row.querySelector('input').value!==''){trialSelected.add(port);trialValues.set(port,row._value);}}$('trialSearch').value='';$('trialDialog').showModal();renderTrial();}
function renderTrial(){
 if(!state)return;const scopeOk=trialScope===state.context,filter=$('trialSearch').value.trim().toLowerCase(),wanted=new Set();text('trialEnableLabel',state.armed?'使能已开启':'未使能');text('trialEnable',state.armed?'锁定':'开启使能');$('trialEnable').disabled=!fresh()||!state.connected||state.enable_pending||state.running;$('trialApply').disabled=!scopeOk;$('trialStop').disabled=!fresh()||!state.connected;
 for(const signal of state.do_signals||[]){if(filter&&!(signal.port+' '+signal.name).toLowerCase().includes(filter))continue;wanted.add(signal.port);let row=trialNodes.get(signal.port);if(!row){const wrap=document.createElement('div'),button=document.createElement('button'),code=document.createElement('span'),name=document.createElement('span'),value=document.createElement('b'),label=document.createElement('label'),check=document.createElement('input');wrap.className='trialTile';button.type='button';button.className='signal';code.className='code';name.className='name';value.className='value';button.append(code,name,value);check.type='checkbox';label.append(check,document.createTextNode('加入'));wrap.append(button,label);row={wrap,button,code,name,value,check,item:signal};check.onchange=()=>{if(check.checked)trialSelected.add(signal.port);else trialSelected.delete(signal.port);};button.onclick=()=>command('io_trial',{port:row.item.port,expected:row.item.value,context:trialScope,seconds:Number($('linkEditSeconds').value)});trialNodes.set(signal.port,row);$('trialDos').append(wrap);}row.item=signal;paint(row.code,'DO '+signal.port);paint(row.name,signal.name||'');paint(row.value,fresh()?signal.value:null);row.check.checked=trialSelected.has(signal.port);row.button.disabled=!scopeOk||!fresh()||!accessOk()||pending||!state.connected||!state.healthy||!state.armed||state.busy||signal.value==null;}
 for(const [port,row] of trialNodes)if(!wanted.has(port)){row.wrap.remove();trialNodes.delete(port);}const trial=state.io_trial||{};text('trialStatus',!scopeOk?'IO 来源已变化，请重新打开。':[trial.name,trial.status].filter(Boolean).join(' · ')||'尚未测试');$('trialDis').replaceChildren();for(const signal of trial.signals||[]){const card=document.createElement('article'),code=document.createElement('span'),name=document.createElement('span'),value=document.createElement('b'),path=document.createElement('span');card.className='signal readonly changed linkedDiTile';code.className='code';name.className='name';value.className='value';path.className='caption';code.textContent='DI '+signal.port;name.textContent=signal.name||'';value.textContent=fresh()&&signal.value!=null?signal.value:'—';path.textContent=(signal.path||[]).slice(-5).join(' → ')+' · '+Number(signal.seconds||0).toFixed(2)+' s';card.append(code,name,value,path);$('trialDis').append(card);}
}
$('linkTrialOpen').onclick=openTrial;$('trialSearch').oninput=renderTrial;$('trialCancel').onclick=()=>$('trialDialog').close();$('trialEnable').onclick=()=>command('io_enable',{enabled:!state.armed});$('trialStop').onclick=()=>command('io_stop');$('trialApply').onclick=()=>{if(trialScope!==state.context)return notice('IO 来源已变化。',true);$('linkEditRows').replaceChildren();for(const port of [...trialSelected].sort((a,b)=>a-b)){const signal=(state.do_signals||[]).find(x=>x.port===port);addLinkEditRow(port,trialValues.has(port)?trialValues.get(port):signal?.value??0);}$('trialDialog').close();};
document.addEventListener('wheel',event=>{const field=event.target;if(!(field instanceof HTMLInputElement)||document.activeElement!==field||field.disabled||field.readOnly||!(field.type==='number'||field.type==='range'||field.inputMode==='numeric'))return;const value=Number(field.value);if(field.value===''||!Number.isFinite(value)||event.deltaY===0)return;event.preventDefault();const integer=field.inputMode==='numeric'||field.step!=='any'&&Number.isInteger(Number(field.step||1));let step=field.step&&field.step!=='any'?Number(field.step):integer?1:.1;if(!Number.isFinite(step)||step<=0)step=1;const factor=event.shiftKey?0.1:event.ctrlKey?10:1;let next=value+(event.deltaY<0?1:-1)*(integer?Math.max(1,Math.round(step*factor)):step*factor);if(field.min!=='')next=Math.max(Number(field.min),next);if(field.max!=='')next=Math.min(Number(field.max),next);field.value=String(Number(next.toFixed(12)));field.dispatchEvent(new Event('input',{bubbles:true}));field.dispatchEvent(new Event('change',{bubbles:true}));},{passive:false});

const glassMotionPreference=matchMedia('(prefers-reduced-motion: reduce)');
function setGlassHighlight(event){
 const target=event.target instanceof Element&&event.target.closest('.glass-button:not(:disabled)');
 if(!target||!target.closest('[data-layout=compact][data-material=glass]')||
    glassMotionPreference.matches||document.documentElement.dataset.motion==='off')return;
 const rect=target.getBoundingClientRect();
 if(!rect.width||!rect.height)return;
 const fraction=(point,origin,size)=>Math.max(0,Math.min(100,(point-origin)*100/size));
 target.style.setProperty('--glass-x',fraction(event.clientX,rect.left,rect.width)+'%');
 target.style.setProperty('--glass-y',fraction(event.clientY,rect.top,rect.height)+'%');
}
document.addEventListener('pointermove',setGlassHighlight,{passive:true});
document.addEventListener('pointerdown',setGlassHighlight,{passive:true});
document.addEventListener('pointerout',event=>{
 const target=event.target instanceof Element&&event.target.closest('.glass-button');
 if(!target||event.relatedTarget instanceof Node&&target.contains(event.relatedTarget))return;
 target.style.removeProperty('--glass-x');
 target.style.removeProperty('--glass-y');
},{passive:true});
