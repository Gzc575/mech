"""Explicit model recommendation, custom geometry and editable manual relation."""
import sys,json,hashlib,uuid,os,math
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
from camera_source import resolve
from camera_model_frames import model_name,resolve_frame,read_registry
from gzc_correction import pose,matrix

def inspect_import(q):
    path=Path(q['visual']).resolve(strict=True);sidecar=path.with_suffix('.gzc-camera-model.json')
    if not sidecar.is_file():
        scale=.001;note=''
        if path.suffix.lower()=='.dae':
            from camera_dae_mesh import metadata
            _,_,scale,up=metadata(path);note=' 已读取 DAE 单位；'+up+' 将规范为 Z_UP。'
        return dict(type='camera_model_import',optical_frame=False,scale=scale,message='新模型没有附带光学关系，请核对单位和关系。'+note)
    data=json.loads(sidecar.read_text('utf-8-sig'))
    if data.get('schema')!='gzc-optical-model/v1' or data.get('frame')!='optical' or data.get('units')!='m':raise ValueError('模型坐标说明格式不匹配，请核对模型来源。')
    collision=(path.parent/data['collision']).resolve(strict=True)
    if collision.parent!=path.parent or hashlib.sha256(path.read_bytes()).hexdigest()!=data['visual_sha256'] or hashlib.sha256(collision.read_bytes()).hexdigest()!=data['collision_sha256']:raise ValueError('光学坐标模型与随附记录不匹配，请重新导入完整模型。')
    return dict(type='camera_model_import',optical_frame=True,scale=1,collision=str(collision),custom_geometry=True,actual_model=data['actual_model'],message=data['note'])

def dae_mesh(file,vertices,triangles):
    from xml.sax.saxutils import escape
    xyz=' '.join(format(float(v),'.12g') for p in vertices for v in p);indices=' '.join(str(int(i)) for t in triangles for i in t)
    file.write_text('<?xml version="1.0" encoding="utf-8"?><COLLADA xmlns="http://www.collada.org/2005/11/COLLADASchema" version="1.4.1"><asset><unit name="meter" meter="1"/><up_axis>Z_UP</up_axis></asset><library_geometries><geometry id="camera"><mesh><source id="positions"><float_array id="positions-array" count="'+str(len(vertices)*3)+'">'+xyz+'</float_array><technique_common><accessor source="#positions-array" count="'+str(len(vertices))+'" stride="3"><param name="X" type="float"/><param name="Y" type="float"/><param name="Z" type="float"/></accessor></technique_common></source><vertices id="vertices"><input semantic="POSITION" source="#positions"/></vertices><triangles count="'+str(len(triangles))+'"><input semantic="VERTEX" source="#vertices" offset="0"/><p>'+indices+'</p></triangles></mesh></geometry></library_geometries><library_visual_scenes><visual_scene id="Scene"><node id="camera-body"><instance_geometry url="#camera"/></node></visual_scene></library_visual_scenes><scene><instance_visual_scene url="#Scene"/></scene></COLLADA>',encoding='utf8')

def inspect(q):
    camera,cal=resolve(q['vision_path'],q.get('capture_guid',''),q.get('camera_serial',''))
    suite=q['suite'];from viz_installation import camera_library
    root=camera_library(suite);choices=[];actual=model_name(camera['model'])
    for folder in sorted(root.iterdir()) if root.is_dir() else []:
        visual=folder/(folder.name+'.dae');collision=folder/(folder.name+'.obj')
        if visual.is_file() and collision.is_file():choices.append(dict(name=folder.name,visual=str(visual),collision=str(collision)))
    recommended=next((c['name'] for c in choices if c['name']==actual),None)
    if recommended is None and actual.endswith('-GL'):
        # A recommendation is an explicit user choice, never an equivalence
        # assertion or an inherited optical transform.
        recommended=next((c['name'] for c in choices if c['name']==actual[:-3]),None)
    if recommended is None and actual=='ULTRA M-GL':recommended=next((c['name'] for c in choices if c['name']=='ULTRA M'),None)
    if recommended is None:
        family=actual.split(' ')[0]
        related=[c['name'] for c in choices if c['name'].split(' ')[0]==family]
        if len(related)==1:recommended=related[0]
    frame=resolve_frame(q['frames_path'],suite,actual,camera['serial'])
    if frame.get('files'):
        custom=dict(name='已保存：'+frame['display_model'],visual=frame['files']['dae'],collision=frame['files']['obj'],preview=frame['files'].get('preview',''));choices.insert(0,custom);recommended=custom['name']
    for choice in choices:
        current=(frame.get('files',{}).get('dae')==choice['visual']) or (not frame.get('files') and choice['name']==frame.get('display_model') and frame.get('status')!='unverified')
        choice['relation']=frame.get('optical_to_model',[0,0,0,1,0,0,0]) if current else [0,0,0,1,0,0,0]
        choice['optical_frame']=bool(current and frame.get('optical_frame'))
        choice['custom_geometry']=bool(current and frame.get('custom_geometry'))
        choice['note']=frame['message'] if current else '本机外形：'+choice['name']+'；光心关系需按该型号和模型版本核对，未套用其他型号偏移。'
    library=Path(__file__).parent/'optical_models'
    for sidecar in library.glob('*/*.gzc-camera-model.json') if library.is_dir() else []:
        path=sidecar.with_name(sidecar.name.removesuffix('.gzc-camera-model.json')+'.dae')
        if not path.is_file():continue
        meta=inspect_import(dict(visual=str(path)))
        if model_name(meta['actual_model'])!=actual:continue
        label=actual+' · 光学坐标候选（CAD反算）'
        choices.insert(0,dict(name=label,display_model=actual+' optical',visual=str(path),collision=meta['collision'],optical_frame=True,custom_geometry=True,relation=[0,0,0,1,0,0,0],note=meta['message']))
        if not frame.get('optical_frame'):recommended=label
    return dict(type='camera_model_choices',camera=camera,calibration=cal,choices=choices,recommended=recommended,frame=frame)

def prepare(q):
    camera,cal=resolve(q['vision_path'],q.get('capture_guid',''),q.get('camera_serial',''))
    visual=Path(q['visual']).resolve(strict=True);collision=Path(q.get('collision') or visual).resolve(strict=True)
    if visual.suffix.lower() not in ('.stl','.obj','.dae','.ply'):raise ValueError('请选择 STL、OBJ、DAE 或 PLY 模型。')
    scale=float(q.get('scale',1));values=list(map(float,q['optical_to_model_mm']))
    if scale not in (.001,1) or len(values)!=7 or not all(math.isfinite(v) for v in values):raise ValueError('请核对模型单位及 XYZ(mm)、qw qx qy qz 七个数值。')
    norm=sum(v*v for v in values[3:])**.5
    if abs(norm-1)>.02:raise ValueError('四元数应接近单位长度，顺序为 qw qx qy qz。')
    values[:3]=[v*.001 for v in values[:3]];transform=pose(matrix(values))
    # Imported files are normalized explicitly by the selected unit and copied
    # to durable local model storage. Source files are never overwritten.
    if q.get('custom'):
        from gzc_geometry import load
        o3d=load()
        if visual.suffix.lower()=='.dae':
            from camera_dae_mesh import load_mesh
            mesh=load_mesh(visual,scale,o3d)
        else:
            mesh=o3d.io.read_triangle_mesh(str(visual),enable_post_processing=True);mesh.scale(scale,center=[0,0,0])
        if mesh.is_empty() or not len(mesh.triangles):raise ValueError('模型没有有效三角面。')
        mesh.compute_vertex_normals();folder=Path(q['frames_path']).parent/'camera_models';folder.mkdir(parents=True,exist_ok=True)
        digest=hashlib.sha256(visual.read_bytes()+repr(scale).encode()).hexdigest();output=folder/(digest+'-preview.obj')
        if not o3d.io.write_triangle_mesh(str(output),mesh,write_triangle_uvs=False):raise ValueError('模型转换失败。')
        visual=folder/(digest+'.dae');dae_mesh(visual,list(mesh.vertices),list(mesh.triangles))
        try:hull,_=mesh.compute_convex_hull()
        except RuntimeError as error:raise ValueError('三维模型需要有立体外形，当前文件无法建立凸包。') from error
        collision=folder/(digest+'-collision.obj')
        # This is a computed convex hull, matching the installed Viz convex OBJ
        # interchange header, rather than relabelling a non-convex source mesh.
        lines=['# mmind_convex 2.2.0-dev-03-20 1','o geometry1']+['v '+' '.join(format(float(v),'.12g') for v in p) for p in hull.vertices]+['f '+' '.join(str(int(i)+1) for i in t) for t in hull.triangles]
        collision.write_text('\n'.join(lines)+'\n',encoding='utf8');q=dict(q,preview=str(output))
    from camera_position_report import obj_mesh
    geometry=obj_mesh(q.get('preview') or collision)
    files=dict(dae=str(visual),obj=str(collision));hashes={k:hashlib.sha256(Path(v).read_bytes()).hexdigest() for k,v in files.items()}
    if q.get('preview'):files['preview']=q['preview'];hashes['preview']=hashlib.sha256(Path(q['preview']).read_bytes()).hexdigest()
    current=resolve_frame(q['frames_path'],q['suite'],camera['model'],camera['serial'])
    same=current.get('hashes')==hashes and current.get('optical_to_model') and max(abs(a-b) for ra,rb in zip(matrix(current['optical_to_model']),matrix(transform)) for a,b in zip(ra,rb))<1e-7
    metadata=inspect_import(dict(visual=str(visual))) if q.get('optical_frame') else {}
    optical_frame=bool(metadata.get('optical_frame'))
    profile=dict(model=model_name(camera['model']),serial=camera['serial'],display_model=q.get('display_model') or model_name(camera['model']),files=files,hashes=hashes,optical_to_model=transform,custom_geometry=bool(q.get('custom_geometry')) or bool(q.get('custom')) or (current.get('custom_geometry',False) and current.get('files',{}).get('dae')==str(visual) and current.get('files',{}).get('obj')==str(collision)),optical_frame=optical_frame,geometry_note=metadata.get('message',''))
    token=Path(q['frames_path']).parent/'camera_model_previews'/(uuid.uuid4().hex+'.json');token.parent.mkdir(parents=True,exist_ok=True)
    original=Path(q['frames_path']).read_bytes() if Path(q['frames_path']).exists() else None
    token.write_text(json.dumps(dict(profile=profile,registry_sha256=hashlib.sha256(original).hexdigest() if original else None,preserve_current=bool(same)),ensure_ascii=False),encoding='utf8')
    return dict(type='camera_model_preview',mesh=geometry,transform=transform,token=str(token),message=current['message'] if same else metadata['message']+' 模型已是光学坐标，不再额外补 Y 轴旋转。' if optical_frame else '手动初始关系，待调整；保存后可先添加模型，不会冒充厂家参数。')

def commit(q):
    path=Path(q['frames_path']);token=Path(q['token']).resolve(strict=True)
    if token.parent!=(path.parent/'camera_model_previews').resolve():raise ValueError('模型预览来源不匹配。')
    preview=json.loads(token.read_text('utf8'));old=path.read_bytes() if path.exists() else None
    if preview['registry_sha256']!=(hashlib.sha256(old).hexdigest() if old else None):raise ValueError('模型关系已被修改，请重新预览。')
    profile=preview['profile']
    if any(hashlib.sha256(Path(v).read_bytes()).hexdigest()!=profile['hashes'][k] for k,v in profile['files'].items()):raise ValueError('预览后的模型文件已改变，请重新预览。')
    backup=''
    if not preview['preserve_current']:
        data=read_registry(path);profiles=data.setdefault('manual_profiles',[]);history=data.setdefault('manual_history',[])
        history.extend(p for p in profiles if (p['model'],p['serial'])==(profile['model'],profile['serial']))
        profiles[:]=[p for p in profiles if (p['model'],p['serial'])!=(profile['model'],profile['serial'])];profiles.append(profile)
        path.parent.mkdir(parents=True,exist_ok=True)
        if old is not None:backup=str(path.with_name(path.stem+'-'+uuid.uuid4().hex+'.bak'));Path(backup).write_bytes(old)
        stage=path.with_name(path.name+'.tmp-'+uuid.uuid4().hex);stage.write_text(json.dumps(data,ensure_ascii=False,indent=2),encoding='utf8');os.replace(stage,path)
    return dict(type='camera_model_saved',backup=backup,message='已保存所选模型与坐标关系，可继续添加；原工程与外参未修改。')

if __name__=='__main__':
    try:
        q=json.loads(Path(sys.argv[1]).read_text('utf-8-sig'));result=dict(inspect=inspect,inspect_import=inspect_import,prepare=prepare,commit=commit)[q['action']](q)
        if result.get('mesh'):
            from camera_mesh_cache import write_mesh
            result['mesh_file']=write_mesh(Path(q['frames_path']).parent/'camera_meshes_v1',result.pop('mesh'))
        print(json.dumps(result,ensure_ascii=False))
    except Exception as error:print(json.dumps(dict(type='error',message=str(error)),ensure_ascii=False));sys.exit(1)
