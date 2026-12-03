"""Binary preview geometry, cached independently from fresh live object poses."""
import array,hashlib,json,os,struct,sys,uuid
from pathlib import Path
MAGIC=b'GZCMESH1'

def shape_key(obj,source):
    shape={k:v for k,v in obj.items() if k not in ('pose','pose_in_world','visible','name','model_transparency','selectable','can_check_collision','is_camera_view_visible')}
    files=[]
    for key in ('model_path','collision_model_path'):
        path=Path(obj.get(key) or '__missing__')
        if path.is_file():
            st=path.stat();files.append((str(path.resolve()),st.st_size,st.st_mtime_ns))
    if not files:return None
    return hashlib.sha256(json.dumps(dict(shape=shape,files=files,source=source),sort_keys=True,ensure_ascii=False).encode()).hexdigest()

def write_mesh(folder,raw,key=None):
    vertices=array.array('d',raw['vertices']);indices=array.array('I',raw['indices'])
    if len(vertices)%3 or len(indices)%3 or (indices and max(indices)>=len(vertices)//3):raise ValueError('模型网格数据无效。')
    if sys.byteorder!='little':vertices.byteswap();indices.byteswap()
    header=MAGIC+struct.pack('<QQ',len(vertices),len(indices))
    if key is None:
        digest=hashlib.sha256(header);digest.update(vertices);digest.update(indices);key=digest.hexdigest()
    folder=Path(folder);folder.mkdir(parents=True,exist_ok=True);path=folder/(key+'.gzcmesh')
    if not valid(path):
        stage=path.with_name(path.name+'.'+uuid.uuid4().hex+'.tmp')
        with stage.open('wb') as f:f.write(header);vertices.tofile(f);indices.tofile(f)
        os.replace(stage,path)
    return str(path)

def valid(path):
    try:
        with Path(path).open('rb') as f:
            header=f.read(24)
        if len(header)!=24 or header[:8]!=MAGIC:return False
        vertices,indices=struct.unpack('<QQ',header[8:]);return vertices%3==0 and indices%3==0 and Path(path).stat().st_size==24+vertices*8+indices*4
    except OSError:return False

def externalize(report,folder):
    for item in report.get('meshes',[]):
        if item.get('mesh') is not None:item['mesh_file']=write_mesh(folder,item.pop('mesh'))
    return report
