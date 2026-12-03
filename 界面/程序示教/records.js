(() => {
  const DAY = 24;
  const MILLIS_PER_HOUR = 3600000;
  const settingsKey = 'mechgzc-simulation-retention';
  const cacheKey = 'mechgzc-program-simulation-v1';
  const fileName = 'simulation-tracks.json';

  function normalize(hours) {
    const n = Number(hours);
    return Number.isFinite(n) && n >= 1 && n <= 8760 ? n : DAY;
  }

  function recordsWithin(runs, hours, now = Date.now()) {
    return (Array.isArray(runs) ? runs : [])
      .filter(run => Number.isFinite(run?.date) && run.date >= now - hours * MILLIS_PER_HOUR &&
        typeof run.file === 'string' && Array.isArray(run.segments))
      .sort((a,b) => b.date - a.date);
  }

  function storageGet(key) {
    try {return localStorage.getItem(key);} catch {return null;}
  }

  function storageSet(key,value) {
    try {localStorage.setItem(key,value);} catch {}
  }

  function merge(first, second) {
    const keyed=new Map();
    for(const run of [...first,...second]) {
      const key=run.id || run.date + ':' + run.file;
      const previous=keyed.get(key);
      if(!previous || ((run.updated || run.date) >= (previous.updated || previous.date))) keyed.set(key,run);
    }
    return [...keyed.values()];
  }

  function mount(onChange, desktopSave) {
    let hours=normalize(storageGet(settingsKey)||DAY);
    let runs=[];
    try {runs=recordsWithin(JSON.parse(storageGet(cacheKey)||'[]'),hours);} catch {}
    let directory=null, desktopPath="", queue=Promise.resolve();
    const dialog=document.createElement('dialog');
    dialog.className='simulation-settings';
    dialog.setAttribute('aria-label','仿真记录设置');
    dialog.innerHTML='<form method="dialog"><div class="settings-title"><strong>仿真记录设置</strong><button type="submit" formnovalidate>关闭</button></div><label>保留时长 <input type="number" min="1" max="8760" step="1" inputmode="numeric" required> 小时</label><button type="button" data-retention>应用时长</button><p data-status role="status"></p><button type="button" data-directory>选择保存位置</button></form>';
    document.body.append(dialog);
    const input=dialog.querySelector('input'),status=dialog.querySelector('[data-status]');
    const locationText=()=>desktopSave?(desktopPath||'程序数据目录 / data / simulation-tracks.json'):directory?'保存到 data/'+fileName:'未选目录 · 暂存在浏览器';
    const publish=()=>onChange({hours,runs});
    const cache=()=>storageSet(cacheKey,JSON.stringify(runs));
    const setStatus=text=>{status.textContent=text;};

    function write() {
      if(desktopSave){desktopSave({hours,runs});return Promise.resolve();}
      if(!directory)return Promise.resolve();
      const target=directory;
      queue=queue.catch(()=>{}).then(async()=>{
        const file=await target.getFileHandle(fileName,{create:true});
        const writable=await file.createWritable();
        try {
          await writable.write(JSON.stringify({version:1,retentionHours:hours,runs},null,2));
          await writable.close();
        } catch(error) {
          await writable.abort().catch(()=>{});
          throw error;
        }
      });
      return queue.catch(error=>setStatus('写入失败 · '+error.message));
    }

    function prune() {
      const filtered=recordsWithin(runs,hours);
      if(filtered.length===runs.length)return;
      runs=filtered;
      cache();publish();write();
    }

    function update(next) {
      runs=recordsWithin(next,hours);
      cache();
      write();
    }

    dialog.querySelector('[data-retention]').onclick=()=>{
      if(!input.reportValidity())return;
      hours=normalize(input.value);
      storageSet(settingsKey,String(hours));
      runs=recordsWithin(runs,hours);
      cache();publish();write();
      setStatus('已设置为 '+hours+' 小时 · '+locationText());
    };

    dialog.querySelector('[data-directory]').hidden=!!desktopSave;
    dialog.querySelector('[data-directory]').onclick=async()=>{
      if(typeof window.showDirectoryPicker!=='function'){
        setStatus('当前浏览器没有开放目录写入，请用桌面版 Edge 打开预览。');return;
      }
      try {
        const parent=await window.showDirectoryPicker({mode:'readwrite',id:'mechgzc-simulation-data'});
        const target=parent.name.toLowerCase()==='data'?parent:await parent.getDirectoryHandle('data',{create:true});
        let previous=[];
        try {
          const handle=await target.getFileHandle(fileName);
          const loaded=JSON.parse(await (await handle.getFile()).text());
          if(loaded.version!==1||!Array.isArray(loaded.runs))throw Error('保存目录中的记录格式无法识别。');
          previous=loaded.runs;
        } catch(error) {if(error.name!=='NotFoundError')throw error;}
        await queue.catch(()=>{});
        directory=target;
        runs=recordsWithin(merge(previous,runs),hours);
        cache();publish();
        setStatus(locationText());
        await write();
      } catch(error) {if(error.name!=='AbortError')setStatus(error.message);}
    };
    function open() {
      input.value=String(hours);
      setStatus(locationText());
      if(!dialog.open)dialog.showModal();
    }
    prune();
    setInterval(prune,60000);
    function loadDesktop(data){
      desktopPath=data.path||desktopPath;
      hours=normalize(data.hours);
      runs=recordsWithin(data.runs,hours);
      cache();publish();
      if(dialog.open){input.value=String(hours);setStatus(locationText());}
    }
    return {open,update,publish,loadDesktop};
  }

  window.GzcSimulationData={mount,recordsWithin,normalize};
})();

