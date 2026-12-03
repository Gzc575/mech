"""Read-only camera comparison using live Viz data or the saved workflow."""
import hashlib
import json
import math
import time
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from camera_source import resolve, calibration
from solution_export import Document
from scene_camera_viz import model_world_pose
from camera_model_frames import resolve_frame, optical_pose,is_camera_object
from viz_scene_reader import Reader, UnsupportedVizFunction
from gzc_correction import matrix, mul, pose, inverse

IDENTITY = [0, 0, 0, 1, 0, 0, 0]


def world_poses(objects):
    index = {o['guid']: o for o in objects}
    if len(index) != len(objects):raise ValueError('Viz 场景物体标识重复，无法唯一核对父节点。')
    result = {}
    def world(key, stack=()):
        if key in stack:raise ValueError('Viz 场景父节点形成循环。')
        if key in result:return result[key]
        obj = index[key]
        parent = obj.get('parent_guid')
        if parent in index:
            value = mul(world(parent, stack+(key,)), matrix(obj['pose']))
        else:
            if parent and 'pose_in_world' not in obj:
                raise ValueError('场景父节点未返回世界位姿，不能把局部坐标当作世界坐标。')
            value = matrix(obj.get('pose_in_world', obj['pose']))
        result[key] = value
        return value
    for key in index:world(key)
    return result


def obj_mesh(path):
    vertices, faces = [], []
    for line in Path(path).read_text('utf8', errors='replace').splitlines():
        fields = line.split()
        if not fields:continue
        if fields[0] == 'v' and len(fields) >= 4:
            vertices.append([float(v) for v in fields[1:4]])
        elif fields[0] == 'f' and len(fields) >= 4:
            ids = [int(v.split('/')[0]) for v in fields[1:]]
            ids = [v-1 if v > 0 else len(vertices)+v for v in ids]
            if any(v < 0 or v >= len(vertices) for v in ids):raise ValueError('OBJ 顶点索引无效。')
            faces.extend([[ids[0], ids[i], ids[i+1]] for i in range(1, len(ids)-1)])
    if not vertices or not faces:raise ValueError('OBJ 模型没有有效三角面。')
    # Keep connected surfaces. Picking every nth face creates visible holes;
    # the native viewer performs geometric reduction when needed.
    used = sorted({v for face in faces for v in face});remap = {v: i for i, v in enumerate(used)}
    return dict(vertices=[v for i in used for v in vertices[i]], indices=[remap[i] for face in faces for i in face])


def mesh_path(obj, project, suite):
    name = obj.get('collision_model_name', '')
    if not name:return None
    paths = [project.parent/'model_library'/'OBJ'/Path(name).name,
        project.parent/'model_library'/Path(name).name,
        Path(obj.get('collision_model_path') or '__missing__')]
    if obj.get('3dobj_type') == 'camera':
        model = obj.get('series_model_name', '')
        paths.insert(0, __import__('viz_installation').camera_library(suite)/model/(model+'.obj'))
    return next((p for p in paths if p.is_file()), None)


def run(q):
    started=time.perf_counter();cache_hits=0;rpc_meshes=0;mesh_warnings=[]
    camera, cal = resolve(q['vision_path'], q.get('capture_guid', ''), q.get('camera_serial', ''))
    if cal['mode'] != 'fixed':raise ValueError('手上相机位置取决于机器人法兰，需提供配对法兰位姿；本页不会当作固定相机放置。')
    project = Path(q['project'])
    if project.is_dir():
        files = list(project.glob('*.viz'))
        if not files:files=[p for p in (project/(project.name+'.json'),project/'project.json') if p.is_file()]
        if len(files)==1:project=files[0]
        elif q.get('prefer_live'):project=project/'project.viz'
        else:raise ValueError('请选择唯一的 Viz 工程。')
    live=None;source_info=None;selection_source=None;source_warning='';live_unavailable_reason=''
    if q.get('prefer_live'):
        probe=Reader()
        try:probe.attach(str(project),int(q.get('live_pid') or 0),port=int(q.get('live_port') or 0),minimal=True)
        except ValueError as error:
            probe.close()
            if q.get('live_pid'):raise
            source_warning=str(error)+' 当前按已保存文件显示。'
        else:live=probe
    if live:
        try:
            if q.get('live_created') is not None and q['live_created']!=live.created:raise ValueError('Viz 会话已重新启动，请重新打开相机管理。')
            selection_source=dict(pid=live.pid,created=live.created,project=live.project,port=live.port)
            data={}
            data['scene_objects']=live.call('getSceneObjects')['scene_objects']
            data['robots']=[dict(pose=live.call('getRobotGeometry')['robot_base_pose'])]
            source_info=selection_source
            # Exporting JSON in the native GUI would save/convert the project.
            # This RPC only reads the current in-memory state, including unsaved edits.
            meshes_live={}
            from camera_mesh_cache import shape_key,valid,write_mesh
            cache_folder=Path(q['mesh_cache']) if q.get('mesh_cache') else None
            for obj in data['scene_objects']:
                if obj.get('visible') is False or (not obj.get('model_name') and not obj.get('half_lengths')):continue
                if not q.get('include_station',True) and not is_camera_object(obj,q.get('frames_path')):continue
                if obj.get('half_lengths') and not obj.get('model_name'):continue
                key=shape_key(obj,source_info) if cache_folder else None
                cached=cache_folder/(key+'.gzcmesh') if cache_folder and key else None
                if cached and valid(cached):meshes_live[obj['guid']]=dict(mesh_file=str(cached));cache_hits+=1;continue
                try:
                    raw_mesh=live.call('getSceneObjectMesh',dict(guid=obj['guid']),timeout=30);rpc_meshes+=1
                    meshes_live[obj['guid']]=dict(mesh_file=write_mesh(cache_folder,raw_mesh,key)) if cache_folder else dict(mesh=raw_mesh)
                except Exception as error:mesh_warnings.append(obj.get('name','模型')+'：外形读取未完成，'+str(error)[:160])
            live.guard()
            raw=json.dumps(data,sort_keys=True,ensure_ascii=False).encode('utf8')
        except UnsupportedVizFunction as error:
            if error.function not in ('getSceneObjects', 'getRobotGeometry') or not project.is_file():
                raise
            live.guard()
            import psutil
            q=dict(q,suite=str(Path(psutil.Process(live.pid).exe()).parent))
            source_info=None
            live_unavailable_reason='当前 Viz 版本不支持通过 GZC 实时编辑相机场景。'
            source_warning='当前 Viz 版本只显示已保存的相机场景。'
        finally:live.close()
    if not source_info:
        document=Document(project);data=document.obj;raw=document.raw;meshes_live={}
    if q.get('selected_guid'):
        selected=next((o for o in data.get('scene_objects',[]) if o.get('guid')==q['selected_guid'] and is_camera_object(o,q.get('frames_path'))),None)
        if selected:
            from camera_session import camera_for_object
            camera,cal=camera_for_object(dict(q,project=str(project)),selected)
    if source_info:
        import psutil
        q=dict(q,suite=str(Path(psutil.Process(source_info['pid']).exe()).parent))
    robots = data.get('robots', [])
    if len(robots) != 1:raise ValueError('当前定位外参尚未绑定多个机器人中的具体基座。')
    base = robots[0].get('pose', IDENTITY)
    optical = optical_pose(base, cal)
    frame = resolve_frame(q.get('frames_path'), q.get('suite', ''), camera['model'], camera['serial'])
    proposed = model_world_pose(base, cal, frame=frame) if frame['status'] != 'unverified' else None
    objects = data.get('scene_objects', [])
    poses = world_poses(objects)
    rows, meshes, warnings = [], [], ([source_warning] if source_warning else [])+mesh_warnings
    mesh_cache = {}
    def prepared_obj(path):
        nonlocal cache_hits
        if not q.get('mesh_cache'):return dict(mesh=obj_mesh(path))
        from camera_mesh_cache import valid,write_mesh
        path=Path(path);st=path.stat();key=hashlib.sha256(('file|'+str(path.resolve())+'|'+str(st.st_size)+'|'+str(st.st_mtime_ns)).encode()).hexdigest()
        cached=Path(q['mesh_cache'])/(key+'.gzcmesh')
        if valid(cached):cache_hits+=1;return dict(mesh_file=str(cached))
        return dict(mesh_file=write_mesh(q['mesh_cache'],obj_mesh(path),key))
    for obj in objects:
        current = poses[obj['guid']]
        actual = pose(current)
        if obj.get('pose_in_world'):
            cached = matrix(obj['pose_in_world'])
            if max(abs(cached[i][j]-current[i][j]) for i in range(4) for j in range(4)) > 1e-6:
                warnings.append(obj.get('name', '')+'：保存的世界位姿缓存与父子变换不一致，本页按父子链重算。')
        is_camera = is_camera_object(obj,q.get('frames_path'))
        if is_camera:
            import re
            name=obj.get('name','')
            matches=(camera['serial'] and camera['serial'] in name) or (camera['ip'] and re.search(r'(?<![\d.])'+re.escape(camera['ip'])+r'(?![\d.])',name))
            if matches and proposed:
                path=Path(obj.get('model_path') or '__missing__')
                if path.is_file() and hashlib.sha256(path.read_bytes()).hexdigest()!=frame.get('hashes',{}).get('dae'):
                    matches=False;warnings.append(obj.get('name','相机')+'：已有模型与当前模型坐标版不同，请先替换模型；不比较不同原点的位姿。')
            row_proposed=proposed if matches else None
            verified_geometry=False
            if row_proposed is not None:
                model_path=Path(obj.get('model_path') or '__missing__')
                if not model_path.is_file():
                    model_path=project.parent/'model_library'/'DAE'/Path(obj.get('model_name') or '__missing__').name
                verified_geometry=model_path.is_file() and hashlib.sha256(model_path.read_bytes()).hexdigest()==frame.get('hashes',{}).get('dae')
            delta = [(row_proposed[i][3]-current[i][3])*1000 for i in range(3)] if row_proposed else None
            dot = abs(sum(a*b for a, b in zip(actual[3:], pose(row_proposed)[3:]))) if row_proposed else None
            # Optical positions must not be matched to mechanical model origins.
            same_old = []
            rows.append(dict(guid=obj['guid'], name=obj.get('name', ''), pose=actual,
                xyz_mm=[v*1000 for v in actual[:3]], delta_mm=delta,
                distance_mm=math.sqrt(sum(v*v for v in delta)) if delta else None,
                angle_deg=math.degrees(2*math.acos(min(1, dot))) if row_proposed else None,
                matching_calibration=same_old[0]['path'] if len(same_old) == 1 else '',
                proposed_local_pose=pose(mul(inverse(poses[obj['parent_guid']]),row_proposed)) if row_proposed and obj.get('parent_guid') in poses else None,
                copy_world_target=pose(row_proposed) if verified_geometry else None,
                editor_world_target=pose(row_proposed) if verified_geometry and frame.get('status') in ('camera_reference','cross_checked') else None,
                editor_model=Path(obj.get('model_name') or str(model_path)).name if verified_geometry else '',
                local_pose=obj['pose'],
                collision_enabled=obj.get('can_check_collision'),
                parent_guid=obj.get('parent_guid', '')))
        if is_camera and q.get('include_collision'):
            path=mesh_path(obj,project,q.get('suite',''))
            if path is not None:
                try:meshes.append(dict(id=obj['guid']+'-collision',name=obj.get('name','')+' 碰撞模型',pose=actual,category='collision',color='#D887F5',opacity=.35,**prepared_obj(path)))
                except (ValueError,OSError) as error:warnings.append(obj.get('name','')+'：碰撞模型未读取，'+str(error))
            else:warnings.append(obj.get('name','')+'：没有可显示的碰撞模型。')
        if obj.get('visible') is False or (not q.get('include_station',True) and not is_camera):continue
        item = dict(id=obj['guid'], name=obj.get('name', ''), pose=actual,
            category='existing' if is_camera else 'station', color='#E8AA49' if is_camera else obj.get('geometry_color', '#88959E'),
            opacity=.8 if is_camera else .22)
        half = obj.get('half_lengths')
        if obj['guid'] in meshes_live:
            item.update(meshes_live[obj['guid']])
        elif half and len(half) == 3 and max(half) > .002:
            item['half_lengths'] = half
        else:
            path = mesh_path(obj, project, q.get('suite', ''))
            if path is None:
                if is_camera:warnings.append('缺少外形：'+obj.get('name', '相机'))
                continue
            try:
                key = str(path)
                if key not in mesh_cache:mesh_cache[key] = prepared_obj(path)
                item.update(mesh_cache[key])
            except (ValueError, OSError) as error:
                warnings.append(obj.get('name', '')+'：'+str(error));continue
        meshes.append(item)
    model = camera['model'].replace('Mech-Eye ', '').strip()
    display = model
    if model == 'ULTRA M-GL':display = 'ULTRA M'
    shape = __import__('viz_installation').camera_library(q.get('suite',''))/display/(display+'.obj')
    if frame.get('files'):
        display=frame['display_model'];shape=Path(frame['files'].get('preview') or frame['files']['obj'])
    if proposed and shape.is_file():
        meshes.append(dict(id='proposed-camera', name='当前标定计算位置', category='proposed', pose=pose(proposed), color='#29D69D', opacity=.85,**prepared_obj(shape)))
    elif not proposed:warnings.append(frame['message'])
    else:warnings.append('缺少当前相机外形，只显示计算坐标轴。')
    from camera_saved_edit import working_copy
    copy_editable=not selection_source and project.is_file() and working_copy(project)
    return dict(type='camera_position_report', source='Viz 当前会话（包含未保存修改）' if source_info else '本地相机测试副本' if copy_editable else '已保存的 Viz 文件', source_info=source_info,selection_source=selection_source,live_unavailable_reason=live_unavailable_reason,editable_camera_copy=copy_editable,
        project=str(project.resolve()), snapshot_sha256=hashlib.sha256(raw).hexdigest(),project_sha256=hashlib.sha256(raw).hexdigest() if not source_info else None,
        camera=camera, calibration=cal, robot_base=base, optical_pose=pose(optical), proposed_pose=pose(proposed) if proposed else None,
        model_frame=frame, xyz_mm=[optical[i][3]*1000 for i in range(3)],
        base_xyz_mm=[v*1000 for v in pose(mul(inverse(matrix(base)), optical))[:3]],
        rows=rows, meshes=meshes, warnings=warnings,performance=dict(seconds=round(time.perf_counter()-started,3),mesh_rpc_count=rpc_meshes,mesh_cache_hits=cache_hits),
        display_model=display, shape_substitution=display != model, files_modified=False, hardware_contacted=False)


if __name__ == '__main__':
    try:
        request = json.loads(Path(sys.argv[1]).read_text('utf-8-sig'))
        output = Path(sys.argv[2])
        from camera_mesh_cache import externalize
        result=run(request)
        output.write_text(json.dumps(externalize(result,request.get('mesh_cache') or output.parent/'meshes'), ensure_ascii=False,separators=(',',':')), encoding='utf8')
        print(json.dumps(dict(type='result', path=str(output)), ensure_ascii=False), flush=True)
    except Exception as error:
        print(json.dumps(dict(type='error', message=str(error)), ensure_ascii=False), flush=True)
        sys.exit(1)
