"""Explicitly selected solution resources only. Scan/prepare never modifies a solution."""
import contextlib,ctypes,hashlib,json,os,shutil,sys,time,uuid
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
from solution_export import Exporter,identity,inside,io_path,files_under,GEOMETRY,MODELS

ASSETS={'.stl','.obj','.dae','.ply','.pcd','.cloud','.binvox','.png','.jpg','.jpeg','.bmp','.tif','.tiff','.exr','.npy','.npz','.onnx','.engine','.pt','.pth','.h5','.hdf5','.pb','.pkl','.pickle','.mat','.csv','.txt','.zip','.7z','.bak','.tmp'}
ASSETS|=(GEOMETRY-{'.mrob'})|MODELS
PROTECTED={'data','calibration','io','communication','config','logs','log','vision_records','.git','__pycache__'}
PROGRESS=False
def progress(message):
    if PROGRESS:print(json.dumps(dict(type='progress',message=message),ensure_ascii=False),flush=True)
def key(p):return os.path.normcase(os.path.abspath(str(p)))
def sha_file(p):
    h=hashlib.sha256()
    with open(io_path(p),'rb') as f:
        for b in iter(lambda:f.read(1024*1024),b''):h.update(b)
    return h.hexdigest()
def write(p,value):
    p=Path(p);p.parent.mkdir(parents=True,exist_ok=True);tmp=p.with_name(p.name+'.tmp')
    tmp.write_text(json.dumps(value,ensure_ascii=False,indent=2),'utf8');tmp.replace(p)
def guarded(root,relative,must_exist=True):
    relative=Path(relative)
    if relative.is_absolute() or '..' in relative.parts or relative.drive:raise ValueError('拒绝越界资源路径。')
    p=root/relative
    if not inside(p,root) or key(p)==key(root):raise ValueError('拒绝越界资源路径。')
    for parent in [p,*p.parents]:
        if key(parent)==key(root):break
        if parent.exists() and (parent.is_symlink() or getattr(parent.lstat(),'st_file_attributes',0)&0x400):raise ValueError('链接或重解析点不参与清理：'+str(relative))
    if must_exist and (not p.is_file()):raise ValueError('文件已不存在：'+str(relative))
    return p
def root_path(value):
    root=Path(value).absolute()
    if not root.is_dir() or not (root/'.msoln').is_file():raise ValueError('请选择直接包含 .msoln 的方案目录。')
    if root.is_symlink() or getattr(root.lstat(),'st_file_attributes',0)&0x400:raise ValueError('请使用方案真实目录，不扫描链接。')
    return root
def store_path(value,root):
    store=Path(value).absolute()
    if inside(store,root) or inside(root,store):raise ValueError('可恢复区必须位于方案目录之外。')
    store.mkdir(parents=True,exist_ok=True)
    return store
def eligible(p,root):
    rel=p.relative_to(root);parts=[x.casefold() for x in rel.parts]
    if p.suffix.casefold() not in ASSETS or any(x in PROTECTED or x.startswith('.') for x in parts[:-1]):return False
    return any(x in {'resource','model_library','models','templates','end_effectors'} for x in parts[:-1])
def analyze(source):
    root=root_path(source);progress('正在检查全部登记工程、配方和资源引用…');exporter=Exporter(root).plan()
    selected={identity(p) for p,_ in exporter.files.values()}
    roots=[]
    for base in [root,*exporter.projects]:
        for name in ('resource','model_library','models','templates','end_effectors'):
            if (base/name).is_dir() and not any(inside(base/name,r) for r in roots):roots.append(base/name)
    candidates={}
    for folder in roots:
        for p in files_under(folder,prune=True):
            if eligible(p,root):candidates[identity(p)]=p
    rows=[]
    for ident,p in sorted(candidates.items(),key=lambda x:str(x[1]).casefold()):
        rel=p.relative_to(root).as_posix();stat=p.stat();used=ident in selected
        reason='；'.join(sorted(exporter.selection_reasons.get(ident,set()))) if used else '已检查登记工程、全部配方和配置，未发现引用。'
        project=next((q.name for q in exporter.projects if inside(p,q)),'共享资源')
        refs=[dict(file=r.get('file',''),field=r.get('field','')) for r in exporter.references if str(r.get('dependency','')).replace('\\','/').casefold()==str(exporter.target(p)).replace('\\','/').casefold()]
        rid=hashlib.sha256((rel+'|'+str(stat.st_size)+'|'+str(stat.st_mtime_ns)).encode()).hexdigest()
        rows.append(dict(id=rid,relative=rel,bytes=stat.st_size,mtime_ns=stat.st_mtime_ns,project=project,referenced=used,reason=reason,references=refs))
    issues=list(exporter.problems)
    issues.extend(dict(reason=str(n.get('note','')),file=n.get('file','')) for n in exporter.notes if isinstance(n,dict) and '未做' in str(n))
    documents=[]
    for p,_ in exporter.files.values():
        if p.suffix.lower() in {'.vis','.viz','.json','.py','.msoln'} or p.name=='.msoln':
            stat=p.stat();documents.append(dict(path=str(p),bytes=stat.st_size,mtime_ns=stat.st_mtime_ns))
    return dict(schema='mech-gzc-resource-scan/v1',source=str(root),scanned_at=time.time(),projects=len(exporter.projects),rows=rows,issues=issues,documents=documents,
        static_analysis=True,warning='未发现引用不代表已证明无用；脚本动态路径和外部程序加载需要人工核对。',unused_count=sum(not r['referenced'] for r in rows),unused_bytes=sum(r['bytes'] for r in rows if not r['referenced']))

@contextlib.contextmanager
def locked_file(path,delete_access=False):
    """On Windows deny concurrent writers/deleters and delete this exact handle."""
    if os.name!='nt':
        with open(path,'rb') as f:yield f,lambda:Path(path).unlink()
        return
    import msvcrt
    from ctypes import wintypes as W
    kernel=ctypes.WinDLL('kernel32',use_last_error=True)
    kernel.CreateFileW.argtypes=[W.LPCWSTR,W.DWORD,W.DWORD,W.LPVOID,W.DWORD,W.DWORD,W.HANDLE];kernel.CreateFileW.restype=W.HANDLE
    handle=kernel.CreateFileW(io_path(path),0x80000000|(0x10000 if delete_access else 0),1,None,3,0x00200000|0x08000000,None)
    if handle==ctypes.c_void_p(-1).value:raise ctypes.WinError(ctypes.get_last_error())
    fd=None
    try:
        kernel.GetFinalPathNameByHandleW.argtypes=[W.HANDLE,W.LPWSTR,W.DWORD,W.DWORD]
        buffer=ctypes.create_unicode_buffer(32768)
        n=kernel.GetFinalPathNameByHandleW(handle,buffer,len(buffer),0)
        if not n or n>=len(buffer):raise OSError('无法核对文件真实位置。')
        final=buffer.value
        if final.startswith('\\\\?\\UNC\\'):final='\\\\'+final[8:]
        elif final.startswith('\\\\?\\'):final=final[4:]
        if key(final)!=key(path):raise ValueError('资源真实路径已变化，拒绝处理。')
        class Attr(ctypes.Structure):_fields_=[('attributes',W.DWORD),('tag',W.DWORD)]
        attrs=Attr();kernel.GetFileInformationByHandleEx.argtypes=[W.HANDLE,ctypes.c_int,W.LPVOID,W.DWORD]
        if not kernel.GetFileInformationByHandleEx(handle,9,ctypes.byref(attrs),ctypes.sizeof(attrs)):raise ctypes.WinError(ctypes.get_last_error())
        if attrs.attributes&0x400:raise ValueError('拒绝处理链接文件。')
        fd=msvcrt.open_osfhandle(handle,os.O_RDONLY|os.O_BINARY)
        with os.fdopen(fd,'rb') as stream:
            fd=-1
            def remove():
                if not delete_access:raise ValueError('未申请删除权限。')
                flag=W.BOOL(True);kernel.SetFileInformationByHandle.argtypes=[W.HANDLE,ctypes.c_int,W.LPVOID,W.DWORD]
                if not kernel.SetFileInformationByHandle(handle,4,ctypes.byref(flag),ctypes.sizeof(flag)):raise ctypes.WinError(ctypes.get_last_error())
            yield stream,remove
    finally:
        if fd is None:kernel.CloseHandle.argtypes=[W.HANDLE];kernel.CloseHandle(handle)
        elif fd>=0:os.close(fd)

def stream_hash(f):
    f.seek(0);h=hashlib.sha256()
    for b in iter(lambda:f.read(1024*1024),b''):h.update(b)
    f.seek(0);return h.hexdigest()
def load_record(store,kind,record_id):
    if not isinstance(record_id,str) or len(record_id)!=32 or any(c not in '0123456789abcdef' for c in record_id):raise ValueError('无效的检索记录。')
    p=store/kind/(record_id+'.json')
    return p,json.loads(p.read_text('utf8'))
def scan(q):
    data=analyze(q['source']);root=Path(data['source']);store=store_path(q['store'],root);record_id=uuid.uuid4().hex
    data['id']=record_id;write(store/'scans'/(record_id+'.json'),data)
    return data
def prepare(q):
    root=root_path(q['source']);store=store_path(q['store'],root)
    _,old=load_record(store,'scans',q['scan_id'])
    if key(old['source'])!=key(root):raise ValueError('方案已切换，请重新扫描。')
    chosen=q.get('ids')
    if not isinstance(chosen,list) or not chosen or len(set(chosen))!=len(chosen):raise ValueError('请选择要处理的资源。')
    prior={r['id']:r for r in old['rows']};fresh=analyze(root);current={r['id']:r for r in fresh['rows']};rows=[]
    for index,rid in enumerate(chosen):
        progress('正在核对所选文件 '+str(index+1)+' / '+str(len(chosen)))
        if rid not in prior or prior[rid]['referenced'] or rid not in current or current[rid]['referenced']:raise ValueError('文件或引用已变化，请重新扫描后选择。')
        row=dict(current[rid]);p=guarded(root,row['relative'])
        with locked_file(p) as (f,_):
            stat=os.fstat(f.fileno())
            if stat.st_size!=row['bytes'] or stat.st_mtime_ns!=row['mtime_ns']:raise ValueError('文件已经变化，请重新扫描。')
            row['sha256']=stream_hash(f)
        rows.append(row)
    result=dict(schema='mech-gzc-resource-review/v1',id=uuid.uuid4().hex,source=str(root),rows=rows,issues=fresh['issues'],created=time.time(),bytes=sum(r['bytes'] for r in rows),consumed=False)
    write(store/'reviews'/(result['id']+'.json'),result)
    return result
def apply(q):
    if q.get('confirmed') is not True or q.get('mode') not in ('quarantine','delete'):raise ValueError('请先核对并确认处理方式。')
    root=root_path(q['source']);store=store_path(q['store'],root);review_path,review=load_record(store,'reviews',q['review_id'])
    if key(review['source'])!=key(root) or review['consumed'] or time.time()-review['created']>900:raise ValueError('确认记录已过期或已使用，请重新选择。')
    fresh=analyze(root);current={r['relative']:r for r in fresh['rows']}
    if any(r['relative'] not in current or current[r['relative']]['referenced'] for r in review['rows']):raise ValueError('所选资源现在已被引用，未处理，请重新扫描。')
    review['consumed']=True;write(review_path,review)
    sid=uuid.uuid4().hex;session=dict(schema='mech-gzc-resource-clean/v1',id=sid,source=str(root),mode=q['mode'],created=time.time(),rows=[])
    folder=store/'sessions'/sid;folder.mkdir(parents=True)
    write(folder/'session.json',session)
    journal=folder/'journal.jsonl'
    for index,original in enumerate(review['rows']):
        if q.get('stop_file') and Path(q['stop_file']).exists():break
        progress(('正在移出 ' if q['mode']=='quarantine' else '正在删除 ')+str(index+1)+' / '+str(len(review['rows']))+' · '+original['relative'])
        row=dict(original,status='pending')
        try:
            for document in fresh['documents']:
                stat=Path(document['path']).stat()
                if stat.st_size!=document['bytes'] or stat.st_mtime_ns!=document['mtime_ns']:raise ValueError('工程或脚本已变化，本项未处理，请重新扫描。')
            p=guarded(root,row['relative']);backup=guarded(folder/'files',row['relative'],False)
            with locked_file(p,True) as (f,remove):
                if stream_hash(f)!=row['sha256']:raise ValueError('文件内容已改变，未处理。')
                with journal.open('a',encoding='utf8') as log:log.write(json.dumps(dict(row,phase='prepared'),ensure_ascii=False)+'\n');log.flush();os.fsync(log.fileno())
                if q['mode']=='quarantine':
                    backup.parent.mkdir(parents=True,exist_ok=True)
                    with backup.open('xb') as target:shutil.copyfileobj(f,target,1024*1024);target.flush();os.fsync(target.fileno())
                    if sha_file(backup)!=row['sha256']:raise ValueError('可恢复副本校验失败，原文件保留。')
                remove()
            row['status']='done'
        except Exception as ex:row['status']='failed';row['error']=str(ex)
        session['rows'].append(row)
        with journal.open('a',encoding='utf8') as log:log.write(json.dumps(dict(row,phase='result'),ensure_ascii=False)+'\n')
    write(folder/'session.json',session)
    notes=['MECH-GZC 资源处理记录','方案：'+str(root),'方式：'+('移出方案，可恢复' if q['mode']=='quarantine' else '永久删除')]
    notes.extend(('完成：' if r['status']=='done' else '未完成：')+r['relative']+(' · '+r.get('error','') if r.get('error') else '') for r in session['rows'])
    (folder/'处理记录.txt').write_text('\n'.join(notes),'utf-8-sig')
    return dict(session_id=sid,done=sum(r['status']=='done' for r in session['rows']),failed=sum(r['status']!='done' for r in session['rows']),skipped=len(review['rows'])-len(session['rows']),note=str(folder/'处理记录.txt'),rows=session['rows'])
def recover_session(folder):
    file=folder/'session.json';record=json.loads(file.read_text('utf8'))
    rows={r['relative']:r for r in record['rows']}
    if (folder/'journal.jsonl').is_file():
        for line in (folder/'journal.jsonl').read_text('utf8').splitlines():
            try:r=json.loads(line)
            except ValueError:continue
            previous=rows.get(r['relative'])
            if previous and previous.get('status')=='restored':continue
            if r.get('phase')=='result' or previous is None:rows[r['relative']]=r
    for r in rows.values():
        if r.get('status')=='pending' and record['mode']=='quarantine':
            backup=guarded(folder/'files',r['relative'],False);original=guarded(Path(record['source']),r['relative'],False)
            if backup.is_file() and not original.exists() and sha_file(backup)==r['sha256']:r['status']='done'
    record['rows']=list(rows.values());write(file,record);return record
def sessions(q):
    root=root_path(q['source']);store=store_path(q['store'],root);items=[]
    for file in (store/'sessions').glob('*/session.json'):
        row=recover_session(file.parent)
        if key(row['source'])==key(root) and row['mode']=='quarantine':
            remaining=[r for r in row['rows'] if r['status']=='done' and (file.parent/'files'/r['relative']).is_file()]
            if remaining:items.append(dict(id=row['id'],created=row['created'],count=len(remaining),bytes=sum(r['bytes'] for r in remaining)))
    return dict(sessions=sorted(items,key=lambda x:x['created'],reverse=True))
def restore(q):
    if q.get('confirmed') is not True:raise ValueError('请先确认恢复。')
    root=root_path(q['source']);store=store_path(q['store'],root)
    sid=q.get('session_id','')
    if len(sid)!=32 or any(c not in '0123456789abcdef' for c in sid):raise ValueError('无效的恢复记录。')
    folder=store/'sessions'/sid;record=recover_session(folder)
    if key(record['source'])!=key(root) or record['mode']!='quarantine':raise ValueError('恢复记录不属于此方案。')
    done=0;failed=[];pending=sum(r['status']=='done' for r in record['rows'])
    for row in record['rows']:
        if q.get('stop_file') and Path(q['stop_file']).exists():break
        if row['status']!='done':continue
        try:
            backup=guarded(folder/'files',row['relative']);target=guarded(root,row['relative'],False)
            if target.exists():raise ValueError('原位置已有文件，未覆盖。')
            with locked_file(backup) as (f,_):
                if stream_hash(f)!=row['sha256']:raise ValueError('恢复副本已改变，未恢复。')
                target.parent.mkdir(parents=True,exist_ok=True)
                with target.open('xb') as dest:shutil.copyfileobj(f,dest,1024*1024)
            if sha_file(target)!=row['sha256']:raise ValueError('恢复校验未通过，请保留副本。')
            os.utime(target,ns=(row['mtime_ns'],row['mtime_ns']))
            row['status']='restored';done+=1
        except Exception as ex:failed.append(dict(relative=row['relative'],reason=str(ex)))
    write(folder/'session.json',record)
    return dict(done=done,failed=len(failed),skipped=pending-done-len(failed),errors=failed)
def execute(q):
    functions=dict(scan=scan,prepare=prepare,apply=apply,sessions=sessions,restore=restore)
    if q.get('action') not in functions:raise ValueError('未知资源检索操作。')
    return functions[q['action']](q)
if __name__=='__main__':
    try:
        PROGRESS=True
        q=json.loads(Path(sys.argv[1]).read_text('utf-8-sig'));result=execute(q);write(Path(sys.argv[2]),result)
        print(json.dumps(dict(type='done',path=str(Path(sys.argv[2]).absolute())),ensure_ascii=False),flush=True)
    except Exception as ex:
        print(json.dumps(dict(type='error',message=str(ex)),ensure_ascii=False),flush=True);sys.exit(1)
