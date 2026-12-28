import sys, json, struct, shutil, hashlib
from pathlib import Path
here=Path(__file__).resolve().parent
sys.path[:0]=[str(here),str(Path(sys.executable).parent.parent/'程序')]
from stl_face_thickness import thicken, mesh_of, o3d, np
from face_source import source_hash, load_stl

def write_view(tri):
    np.asarray(tri,dtype='<f4').tofile(here/'view.bin')

def write_display(tri):
    if len(tri)<=150000:
        write_view(tri)
        return
    lo=tri.min((0,1))
    size=float(max(tri.max((0,1))-lo))
    grid=160
    while True:
        cells=np.rint((tri-lo)*(grid/size)).astype(np.int32)
        ids=cells[:,:,0]+(grid+1)*(cells[:,:,1]+(grid+1)*cells[:,:,2])
        keep=(ids[:,0]!=ids[:,1])&(ids[:,0]!=ids[:,2])&(ids[:,1]!=ids[:,2])
        if keep.sum()<180000 or grid<=20:break
        grid//=2
    view=cells[keep].astype('f4')*(size/grid)+lo
    if not len(view):raise ValueError('模型跨度过大，请拆分后打开')
    write_view(view)

def load(path, view_only=False):
    global cache, face_ids, planes, reach, src, fingerprint, raw, mesh, tri, ray, groups, scale, large
    global base_file,base_key,recipe,preview_hash
    src=Path(path)
    base_file,base_key,recipe,preview_hash=src,None,None,None
    if src.suffix.lower()!='.stl': raise ValueError('请选择 STL 文件')
    fingerprint=source_hash(src)
    with src.open('rb') as f: header=f.read(84)
    count=int.from_bytes(header[80:84],'little')
    raw=None
    if count>50000 and count*50+84==src.stat().st_size:
        raw=True
    if raw is not None and count>50000:
        mesh=None
        tri=np.ascontiguousarray(np.memmap(src,mode='r',offset=84,dtype='3f4,(3,3)f4,u2')['f1'])
    else:
        mesh,identity=load_stl(src,'m')
        if identity!=fingerprint: raise ValueError('文件已变化')
        tri=np.asarray(mesh.vertices)[np.asarray(mesh.triangles)].astype('f4')
    if not len(tri) or not np.isfinite(tri).all():raise ValueError('模型坐标无效')
    large=len(tri)>50000
    lo=tri.min((0,1));hi=tri.max((0,1))
    size=float(max(hi-lo))
    if not size>0:raise ValueError('模型无有效尺寸')
    groups=[]
    if not view_only:
        cache = {}
        face_ids = np.full(len(tri), -1, dtype=np.int32)
        # Plane equations are measured from a shared origin to limit float error.
        global pivot
        pivot=(hi.astype(float)+lo)/2
        reach=float(np.linalg.norm(hi-lo))*.5
        planes=np.empty((4,len(tri)),dtype='f4')
        for start in range(0,len(tri),100000):
            t=tri[start:start+100000].astype(float)
            normal=np.cross(t[:,1]-t[:,0],t[:,2]-t[:,0])
            normal/=np.maximum(np.linalg.norm(normal,axis=1,keepdims=True),1e-30)
            planes[:3,start:start+len(t)]=normal.T
            planes[3,start:start+len(t)]=np.einsum('ij,ij->i',t[:,0]-pivot,normal)
        set_visible(np.ones(len(tri),dtype=bool))
    # Reduce display geometry only; precise picking still uses all triangles.
    write_display(tri)
    if source_hash(src)!=fingerprint:raise ValueError('文件已变化，请重开')
    return dict(count=len(tri),bounds=[*lo.tolist(),*hi.tolist()],large=large)

def set_visible(mask):
    global ray, visible, mapping
    ids=np.flatnonzero(mask)
    if not len(ids):raise ValueError('不能隐藏全部模型')
    scene=o3d.t.geometry.RaycastingScene()
    points=tri if len(ids)==len(tri) else tri[ids]
    scene.add_triangles(o3d.core.Tensor(points.reshape(-1,3)),o3d.core.Tensor(np.arange(len(ids)*3,dtype='uint32').reshape(-1,3)))
    scene.cast_rays(o3d.core.Tensor([[0.,0.,0.,0.,0.,1.]],dtype=o3d.core.Dtype.Float32))
    ray,visible,mapping=scene,mask,ids

def show_faces(hidden):
    mask=np.ones(len(tri),dtype=bool)
    for key in hidden:mask[cache[key]]=False
    if not mask.any():raise ValueError('不能隐藏全部模型')
    write_display(tri[mask])
    set_visible(mask)
    return {}

def pick(origin,direction,smart=False):
    hit=ray.cast_rays(o3d.core.Tensor([origin+direction],dtype=o3d.core.Dtype.Float32))
    index=int(hit['primitive_ids'].numpy()[0])
    if index>=len(mapping):raise ValueError('未点中原始表面，请放大后重试')
    return region(mapping[index],smart)

def region(seed,smart):
    if face_ids[seed]>=0:
        return int(face_ids[seed])
    a,b,c=tri[seed].astype(float)
    n=np.cross(b-a,c-a)
    n/=np.linalg.norm(n)
    # Use physical tolerance so tiny facets do not fragment an otherwise planar sheet.
    tol=(.04 if smart else .02)/scale
    angle=.035 if smart else .00448
    axis=np.argmax(abs(n))
    mask=np.abs(planes[axis]-n[axis])<angle
    mask &= np.abs(planes[3]-np.dot(a-pivot,n)) < reach*angle+tol
    mask &= (face_ids<0)&visible
    ids=np.flatnonzero(mask)
    ids=ids[(n@planes[:3,ids])>(.999389 if smart else .999989)]
    t=tri[ids].astype(float)
    ids=ids[np.max(abs((t-a)@n),axis=1)<=tol]
    t=tri[ids].astype(float)
    normals=np.cross(t[:,1]-t[:,0],t[:,2]-t[:,0])
    ids=ids[(normals@n)>np.linalg.norm(normals,axis=1)*(.99939 if smart else .99999)]
    if seed not in ids:raise ValueError('无法识别平面')
    patch=compact(tri[ids])
    labels=np.asarray(patch.cluster_connected_triangles()[0])
    group=ids[labels==labels[np.searchsorted(ids,seed)]]
    key=int(group.min())
    cache[key]=group
    face_ids[group]=key
    return key

def compact(t):
    m=mesh_of(t.reshape(-1,3),np.arange(t.size//3).reshape(-1,3))
    m.remove_duplicated_vertices()
    return m

def preview(amount,reverse):
    amount=np.asarray(amount,dtype=float)
    if len(amount)!=len(groups) or not np.isfinite(amount).all() or (amount<=0).any():raise ValueError("请填写正数厚度")
    if not groups:raise ValueError('请点选平面')
    if source_hash(src)!=fingerprint:raise ValueError('源文件已变化，请重新打开')
    if large:
        pieces=[]
        for g,depth in zip(groups,amount):
            patch=compact(tri[g])
            v,k,extra,_=thicken(np.asarray(patch.vertices)*scale/1000,np.asarray(patch.triangles),[list(range(len(g)))],depth/1000,reverse)
            pieces.append(v[np.concatenate([k,extra])]*1000/scale)
        added=np.concatenate(pieces)
        result=None if raw else np.concatenate([tri,added])
        remains=True
    else:
        v,k,extra,remains=thicken(np.asarray(mesh.vertices)*scale/1000,np.asarray(mesh.triangles),[g.tolist() for g in groups],amount/1000,reverse)
        added=v[extra]*1000/scale
        result=v[np.concatenate([k,extra])]*1000/scale
    rounded=added.astype('f4')
    if not np.isfinite(rounded).all() or np.max(abs(rounded-added))*scale>amount.min()*.1:
        raise ValueError('超出 STL 精度，请增大厚度')
    out=here/'copy.stl'
    with out.open('wb') as f:
        f.write(b'GZC STL'.ljust(80)+struct.pack('<I',len(tri)+len(added) if raw else len(result)))
        if large and raw is not None:
            with base_file.open('rb') as original:
                original.seek(84)
                shutil.copyfileobj(original,f)
            result=added
        for start in range(0,len(result),100000):
            t=result[start:start+100000].astype('f4')
            data=np.zeros(len(t),dtype='3f4,(3,3)f4,u2')
            data['f1']=t
            n=np.cross(t[:,1]-t[:,0],t[:,2]-t[:,0])
            data['f0']=n/np.maximum(np.linalg.norm(n,axis=1,keepdims=True),1e-30)
            data.tofile(f)
    if source_hash(src)!=fingerprint:raise ValueError('源文件已变化，请重新打开')
    write_view(added)
    return dict(open=remains)

def box(q):
    # Ray test in the current orthographic camera; never select through a wall.
    origin,u,v,d=(np.asarray(q[k],dtype=float) for k in ('origin','u','v','direction'))
    w,h=q['size']
    centers=tri[mapping].mean(axis=1)-origin
    x,y=centers@u,centers@v
    inside=np.flatnonzero((x>=0)&(x<=w)&(y>=0)&(y<=h))
    # A small rectangle can lie entirely inside a large triangle.
    sx,sy=np.meshgrid(np.linspace(.05*w,.95*w,12),np.linspace(.05*h,.95*h,12))
    xx=np.r_[x[inside],sx.ravel()]
    yy=np.r_[y[inside],sy.ravel()]
    starts=origin+xx[:,None]*u+yy[:,None]*v
    rays=np.column_stack((starts,np.broadcast_to(d,starts.shape)))
    hits=ray.cast_rays(o3d.core.Tensor(rays,dtype=o3d.core.Dtype.Float32))['primitive_ids'].numpy()
    keys=set()
    for seed in mapping[np.unique(hits[hits<len(mapping)])]:
        if face_ids[seed]<0 and len(keys)>=128:raise ValueError('单次最多框选 128 片平面，请缩小范围')
        keys.add(region(seed,q.get('smart',False)))
    if not keys:raise ValueError('框内未命中可见面')
    return dict(keys=sorted(keys))

def mesh_id():
    return hashlib.sha256(memoryview(tri).cast('B')).hexdigest()

def recipe_key():
    try:
        for row in versions():
            if row.get('after')==fingerprint and (backup_root()/row['key']/'groups.json').is_file():
                return row['key']
    except (OSError,ValueError):
        pass
    return None

def reopen(key):
    global src,fingerprint,base_file,base_key,scale
    if key!=recipe_key() or source_hash(src)!=fingerprint:raise ValueError('源文件已变化，请重新打开')
    folder=backup_root()/key
    meta=json.loads((folder/'history.json').read_text(encoding='utf8'))
    if source_hash(folder/'groups.json')!=meta.get('groupsHash'):raise ValueError('分组记录已损坏，请使用加厚历史')
    data=json.loads((folder/'groups.json').read_text(encoding='utf8'))
    if data['base'] not in {r['key'] for r in versions()}:raise ValueError('缺少分组原件，请保留完整备份目录')
    original=backup_root()/data['base']/(src.name+'.bak')
    copy=here/'base.stl'
    shutil.copyfile(original,copy)
    if source_hash(copy)!=data['hash']:raise ValueError('原件校验失败，不能复用分组')
    current,identity=src,fingerprint
    try:
        result=load(copy)
    finally:
        src,fingerprint=current,identity
    if mesh_id()!=data['mesh']:raise ValueError('网格顺序变化，无法复用分组')
    base_file,base_key,scale=copy,data['base'],data['scale']
    keys=[]
    for ids in data['faces']:
        group=np.asarray(ids,dtype=np.int64)
        if group.ndim!=1 or not len(group) or group.min()<0 or group.max()>=len(tri) or (face_ids[group]>=0).any():
            raise ValueError('分组面索引异常')
        k=int(group.min())
        face_ids[group]=k
        cache[k]=group
        keys.append(k)
    return dict(result,keys=keys,numbers=data['numbers'],depths=data['depths'],reverse=data['reverse'],scale=scale)

def backup_root(model=None):
    parent=(model or src).parent
    root=parent/'GZC_STL_backup'
    if root.resolve()!=parent.resolve()/root.name:raise ValueError('备份目录指向外部位置')
    return root

def versions():
    import re
    root=backup_root()
    rows=[]
    if not root.is_dir():return rows
    for folder in root.iterdir():
        key=folder.name
        if not re.fullmatch('[0-9]{8}_[0-9]{6}_[a-f0-9]{8}',key):continue
        file=folder/(src.name+'.bak')
        if not file.is_file() or file.resolve()!=root.resolve()/key/file.name:continue
        meta=folder/'history.json'
        row=dict(key=key,kind='旧版',order=0)
        if meta.exists():
            try:
                info=json.loads(meta.read_text(encoding='utf8'))
                if info['kind'] not in ('加厚前','恢复前'):raise ValueError()
                row.update(kind=info['kind'],order=int(info['order']),before=info['before'],after=info['after'])
            except (ValueError,KeyError,TypeError):
                row['kind']='记录损坏'
        rows.append(row)
    return sorted(rows,key=lambda r:(r['order'],r['key']),reverse=True)

def history():
    rows=versions()
    undo=next((i for i,r in enumerate(rows) if r['kind']=='加厚前' and r['after']==fingerprint),-1)
    if rows and rows[0]['kind']=='旧版':undo=0
    return dict(keys=[r['key'] for r in rows],kinds=[r['kind'] for r in rows],undo=undo)

selected=None

def inspect_version(key):
    global selected
    selected=None
    row=next((r for r in versions() if r['key']==key),None)
    if not row or row['kind']=='记录损坏':raise ValueError('该版本缺失或记录损坏')
    file=backup_root()/key/(src.name+'.bak')
    target=here/'restore.stl'
    shutil.copyfile(file,target)
    model,digest=load_stl(target,'m')
    if digest!=row.get('before',digest) or source_hash(file)!=digest:
        raise ValueError('备份内容已变化，无法恢复')
    points=np.asarray(model.vertices)[np.asarray(model.triangles)].astype('f4')
    if not np.isfinite(points).all() or not np.ptp(points.reshape(-1,3),axis=0).max()>0:
        raise ValueError('历史网格无效')
    write_display(points)
    selected=(key,digest)
    return dict(same=digest==fingerprint)

def save_groups(folder,meta,base):
    record=dict(recipe,base=base)
    file=folder/'groups.json'
    file.write_text(json.dumps(record,separators=(',',':')),encoding='utf8')
    meta['groupsHash']=source_hash(file)

def save_copy(path):
    import os,time,uuid
    from datetime import datetime
    output=here/'copy.stl'
    target=Path(path)
    if target.suffix.lower()!='.stl' or target.exists():raise ValueError('请使用新的 STL 文件名')
    if not preview_hash or source_hash(output)!=preview_hash:raise ValueError('请重新预览')
    if recipe:
        key=datetime.now().strftime('%Y%m%d_%H%M%S_')+uuid.uuid4().hex[:8]
        folder=backup_root(target)/key
        folder.mkdir(parents=True,exist_ok=False)
        tmp=folder/'base.pending'
        shutil.copyfile(base_file,tmp)
        if source_hash(tmp)!=recipe['hash']:raise ValueError('原件已变化，请重新打开')
        meta=dict(before=recipe['hash'],after=preview_hash,order=time.time_ns(),kind='加厚前')
        save_groups(folder,meta,key)
        (folder/'history.json').write_text(json.dumps(meta),encoding='utf8')
        tmp.rename(folder/(target.name+'.bak'))
    created=False
    try:
        with output.open('rb') as inp,target.open('xb') as out:
            created=True
            shutil.copyfileobj(inp,out)
            out.flush()
            os.fsync(out.fileno())
        if source_hash(target)!=preview_hash:raise ValueError('副本校验失败')
    except Exception:
        if created:target.unlink(missing_ok=True)
        raise
    return {}

def apply_original(path,restore=None):
    import os, tempfile, uuid, time
    from datetime import datetime
    global preview_hash, selected
    if Path(path)!=src or src.is_symlink() or source_hash(src)!=fingerprint:
        raise ValueError('原文件已变化，请重新打开')
    if restore is not None:
        if not selected or selected[0]!=restore:raise ValueError('请先预览要恢复的版本')
        expected=selected[1]
        if source_hash(backup_root()/restore/(src.name+'.bak'))!=expected:
            raise ValueError('备份已变化，请重新预览')
        output=here/'restore.stl'
    else:
        expected=preview_hash
        output=here/'copy.stl'
    if not expected or source_hash(output)!=expected:raise ValueError('预览失效，请重新预览')
    key=datetime.now().strftime('%Y%m%d_%H%M%S_')+uuid.uuid4().hex[:8]
    backup=backup_root()/key/(src.name+'.bak')
    backup.parent.mkdir(parents=True,exist_ok=False)
    saved=backup.with_suffix('.pending')
    with src.open('rb') as old, saved.open('xb') as dest:
        shutil.copyfileobj(old,dest)
        dest.flush()
        os.fsync(dest.fileno())
    if source_hash(saved)!=fingerprint:raise ValueError('备份校验失败，未更新原文件')
    meta=dict(before=fingerprint,after=expected,order=time.time_ns(),kind='恢复前' if restore else '加厚前')
    if restore is None and recipe:
        if base_key and source_hash(backup_root()/base_key/(src.name+'.bak'))!=recipe['hash']:
            raise ValueError('分组原件已变化，请重新打开')
        save_groups(backup.parent,meta,base_key or key)
    (backup.parent/'history.json').write_text(json.dumps(meta),encoding='utf8')
    saved.rename(backup)
    staged=None
    try:
        with tempfile.NamedTemporaryFile(dir=src.parent,delete=False,suffix='.tmp') as stage:
            staged=Path(stage.name)
            with output.open('rb') as data:shutil.copyfileobj(data,stage)
            stage.flush()
            os.fsync(stage.fileno())
        if source_hash(staged)!=expected or source_hash(src)!=fingerprint:
            raise ValueError('模型已变化，未更新原文件')
        os.replace(staged,src)
        selected=None
        preview_hash=None
        return dict(backup=str(backup))
    finally:
        if staged is not None and staged.exists():staged.unlink()

preview_hash=None

def dispatch(q):
    global scale, groups, preview_hash, selected, recipe, base_key, base_file
    op=q['op']
    if op in ('load','preview','clear','view'):preview_hash=None
    if op=='load':selected=None
    scale=q['scale']
    if op=='view':return load(q['path'],True)
    if op=='load':
        result=load(q['path'])
        base_file,base_key,recipe=src,None,None
        return dict(result,edit=recipe_key())
    if op=='edit':
        preview_hash=None
        return reopen(q['key'])
    if op=='visible':return show_faces(q['hidden'])
    if op=='box':return box(q)
    if op=='face':
        part=tri[cache[q['key']]]
        write_display(part)
        return dict(triangles=len(part))
    if op=='reset_regions':
        for k in set(cache)-set(q['keep']):
            face_ids[cache.pop(k)]=-1
        return {}
    if op=='save':return save_copy(q['path'])
    if op=='history':return history()
    if op=='inspect':return inspect_version(q['key'])
    if op=='restore':return apply_original(q['path'],q['key'])
    if op=='apply':return apply_original(q['path'])
    if op=='clear':
        face_ids.fill(-1)
        cache.clear()
        return {}
    if op=='preview':
        groups=[cache[k] for k in q['ids']]
        if groups and len(np.unique(np.concatenate(groups)))!=sum(map(len,groups)):
            raise ValueError('选面重叠，请重新选择')
        if not groups and base_key:
            shutil.copyfile(base_file,here/'copy.stl')
            write_display(tri)
            result=dict(open=False)
            recipe=None
        else:
            result=preview(q['amount'],q['reverse'])
            recipe=dict(hash=source_hash(base_file),mesh=mesh_id(),scale=scale,reverse=q['reverse'],
                        numbers=q.get('numbers',list(range(1,len(groups)+1))),depths=q['amount'],
                        faces=[g.tolist() for g in groups])
        preview_hash=source_hash(here/'copy.stl')
        return result
    if op=='pick':
        key=pick(q['origin'],q['direction'],q.get('smart',False))
        if key not in q['known']:
            write_display(tri[cache[key]])
        return dict(key=key,triangles=len(cache[key]))
    raise ValueError('未知动作')

if __name__=='__main__':
    for line in sys.stdin.buffer:
        try:res=dispatch(json.loads(line.decode('utf-8-sig')))
        except Exception as exc:res=dict(error=str(exc))
        print(json.dumps(res),flush=True)
