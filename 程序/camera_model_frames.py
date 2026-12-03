"""Model-file-specific optical-to-model transforms; no device or project writes."""
import copy
import hashlib
import json
import math
import os
import uuid
import sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
from gzc_correction import matrix, mul, inverse, pose

SCHEMA = 'mech-gzc-camera-model-frames/v1'


def model_name(value):
    return value.replace('Mech-Eye ', '').strip()


def model_files(suite, model):
    display = 'ULTRA M' if model_name(model) == 'ULTRA M-GL' else model_name(model)
    if not display or Path(display).name != display or any(c in display for c in '/\\:'):
        raise ValueError('相机型号无效。')
    from viz_installation import camera_library
    root = camera_library(suite) / display
    paths = {ext: root / (display + '.' + ext) for ext in ('dae', 'obj')}
    if not all(p.is_file() for p in paths.values()):
        raise ValueError('当前 Viz 缺少对应型号的显示或碰撞模型。')
    return display, paths, {ext: hashlib.sha256(p.read_bytes()).hexdigest() for ext, p in paths.items()}


def read_registry(path):
    if not path or not Path(path).exists():
        return dict(schema=SCHEMA, profiles=[])
    data = json.loads(Path(path).read_text('utf-8-sig'))
    if data.get('schema') != SCHEMA or not isinstance(data.get('profiles'), list):
        raise ValueError('模型坐标配置格式无效，未套用旧配置。')
    return data


def resolve_frame(path, suite, model, serial):
    for p in read_registry(path).get('manual_profiles',[]):
        if p.get('model')!=model_name(model) or p.get('serial')!=serial:continue
        files={k:Path(v) for k,v in p['files'].items()}
        if not all(f.is_file() and hashlib.sha256(f.read_bytes()).hexdigest()==p['hashes'][k] for k,f in files.items()):
            return dict(status='unverified',message='手动模型文件已变化，请重新选择模型。',display_model=p['display_model'],hashes={})
        return dict(status='manual_pending',message='光学坐标模型 · CAD反算候选，待现场核对' if p.get('optical_frame') else '手动模型关系 · 初始位置，待现场调整',display_model=p['display_model'],hashes=p['hashes'],files=p['files'],custom_geometry=p.get('custom_geometry',False),optical_frame=p.get('optical_frame',False),geometry_note=p.get('geometry_note',''),optical_to_model=pose(matrix(p['optical_to_model'])),source='用户选择的模型与手动关系')
    try:
        display, files, hashes = model_files(suite, model)
    except ValueError as error:
        return dict(status='unverified', message=str(error)+' 只显示光心和拍摄方向。', display_model=model_name(model), hashes={})
    valid = []
    for p in read_registry(path)['profiles']:
        if p.get('model') != model_name(model) or p.get('hashes') != hashes:
            continue
        samples = p.get('samples', [])
        own = next((s for s in samples if s.get('serial') == serial), None)
        if own:
            valid.append((2, own['optical_to_model'], 'camera_reference', '现场参考 · 仅当前序列号', p))
        elif p.get('status') == 'cross_checked' and len({s.get('serial') for s in samples}) >= 2:
            valid.append((1, p['optical_to_model'], 'cross_checked', '型号关系 · 两台相机交叉核验通过', p))
    if not valid:
        return dict(status='unverified', message='该型号与模型版本尚未验证光心到模型的关系，只显示光心和拍摄方向。', display_model=display, hashes=hashes)
    valid.sort(key=lambda v: v[0], reverse=True)
    _, transform, status, message, profile = valid[0]
    # Validate proper rigid geometry, finite values and a nonzero quaternion.
    transform = pose(matrix(transform))
    return dict(status=status, message=message, display_model=display, hashes=hashes,
                optical_to_model=transform, source=profile.get('source', ''), samples=len(profile.get('samples', [])))


def optical_pose(base, cal):
    result = mul(matrix(base), cal['matrix'])
    offset = cal.get('camera_intrinsics', {}).get('intrinsic_cam3d_pose_in_main')
    return mul(result, inverse(matrix(offset))) if offset else result

def is_camera_object(obj,registry=None):
    if obj.get('3dobj_type')=='camera':return True
    if obj.get('3dobj_type')!='3dobj' or not obj.get('name','').startswith('相机_'):return False
    # Custom camera bodies are ordinary Viz geometry, tied to an explicit local
    # camera profile and file hash, never guessed from a display name alone.
    data=read_registry(registry)
    for p in data.get('manual_profiles',[])+data.get('manual_history',[]):
        if not p.get('custom_geometry') or not p.get('serial') or p['serial'] not in obj['name']:continue
        path=Path(obj.get('model_path') or obj.get('model_name',''))
        if path.is_file() and hashlib.sha256(path.read_bytes()).hexdigest()==p.get('hashes',{}).get('dae'):return True
    return False


def model_pose(base, cal, frame):
    if frame.get('status') not in ('camera_reference', 'cross_checked', 'manual_pending'):
        raise ValueError(frame.get('message', '模型坐标关系未验证。'))
    return mul(optical_pose(base, cal), matrix(frame['optical_to_model']))


def register_reference(q):
    from camera_source import resolve
    from solution_export import Document
    camera, cal = resolve(q['vision_path'], q.get('capture_guid', ''), q.get('camera_serial', ''))
    if cal['mode'] != 'fixed':
        raise ValueError('手上相机需要参考时刻的配对法兰位姿，本次未建立转换。')
    project = Path(q['project']);base_source='已保存工程的机器人基座';live_source=q.get('source')
    if project.is_dir():
        from scene_project_reader import project_file
        found=project_file(project.parent,project.name,'.viz')
        if found is None:raise ValueError('没有找到唯一 Viz 工程。')
        project=found
    if live_source:
        from viz_scene_reader import Reader,same_project
        reader=Reader()
        try:
            reader.attach(str(project),int(live_source['pid']),port=int(live_source['port']),minimal=True)
            if reader.created!=live_source['created'] or not same_project(reader.project,live_source['project']):raise ValueError('Viz 会话已变化，请重新读取。')
            reader.guard();base=reader.call('getRobotGeometry')['robot_base_pose'];base_source='当前 Viz 会话的机器人基座（含未保存修改）'
        finally:reader.close()
    else:
        doc = Document(project);robots = doc.obj.get('robots', [])
        if len(robots) != 1:raise ValueError('请明确对应机器人的基座。')
        base=robots[0].get('pose', [0,0,0,1,0,0,0])
    serial = cal.get('camera_serial', '')
    if not serial:raise ValueError('缺少相机序列号，不能记录现场参考。')
    aligned = list(q['aligned_world_pose_mm'])
    if len(aligned) != 7 or not all(math.isfinite(float(v)) for v in aligned):
        raise ValueError('请输入世界坐标下 XYZ(mm) 和 qw qx qy qz，共七个有限数值。')
    aligned = [float(v) for v in aligned]
    norm = math.sqrt(sum(v*v for v in aligned[3:]))
    if abs(norm - 1) > .02:raise ValueError('四元数长度应接近 1，请核对顺序和数值。')
    aligned[:3] = [v * .001 for v in aligned[:3]]
    optical = optical_pose(base, cal)
    transform = pose(mul(inverse(optical), matrix(aligned)))
    model = model_name(camera['model'])
    current_frame=resolve_frame(q['frames_path'],q['suite'],model,serial)
    if current_frame.get('files'):
        display,files,hashes=current_frame['display_model'],current_frame['files'],current_frame['hashes']
    else:display, files, hashes = model_files(q['suite'], model)
    path = Path(q['frames_path']); data = read_registry(path)
    old_bytes = path.read_bytes() if path.exists() else None
    profile = next((p for p in data['profiles'] if p.get('model') == model and p.get('hashes') == hashes), None)
    if profile is None:
        profile = dict(model=model, display_model=display, hashes=hashes, samples=[], source='用户确认的现场模型位姿；非厂家参数')
        data['profiles'].append(profile)
    profile['samples'] = [s for s in profile['samples'] if s['serial'] != serial]
    profile['samples'].append(dict(serial=serial, optical_to_model=transform,
        calibration_sha256=cal['sha256'], calibration=cal['path'], project=str(project),
        aligned_world_pose=pose(matrix(aligned)),base_source=base_source))
    first = matrix(profile['samples'][0]['optical_to_model'])
    consistent = True; comparisons = []
    for sample in profile['samples'][1:]:
        delta = pose(mul(inverse(first), matrix(sample['optical_to_model'])))
        distance = math.sqrt(sum(v*v for v in delta[:3]))*1000
        angle = math.degrees(2*math.acos(min(1, abs(delta[3]))))
        comparisons.append(dict(serial=sample['serial'], distance_mm=distance, angle_deg=angle))
        consistent = consistent and distance <= 2 and angle <= 1
    profile['status'] = 'cross_checked' if len(profile['samples']) >= 2 and consistent else 'camera_reference'
    profile['optical_to_model'] = profile['samples'][0]['optical_to_model']
    profile['comparisons'] = comparisons
    if current_frame.get('files'):
        # Keep a manually selected/normalized body bound to its own geometry.
        # A field reference must not silently switch it back to a native body.
        manual=data.setdefault('manual_profiles',[]);history=data.setdefault('manual_history',[])
        history.extend(p for p in manual if (p['model'],p['serial'])==(model,serial))
        manual[:]=[p for p in manual if (p['model'],p['serial'])!=(model,serial)]
        manual.append(dict(model=model,serial=serial,display_model=display,files=files,hashes=hashes,
            optical_to_model=transform,custom_geometry=current_frame.get('custom_geometry',False),
            optical_frame=current_frame.get('optical_frame',False),geometry_note=current_frame.get('geometry_note','')+'；现场位姿参考，仅当前序列号。'))
    # Never modify external calibration, camera, Viz files or an unrelated config.
    if path.exists() and path.read_bytes() != old_bytes:raise ValueError('模型坐标配置已被其他操作修改，请重新读取。')
    path.parent.mkdir(parents=True, exist_ok=True)
    backup = ''
    if old_bytes is not None:
        backup = str(path.with_name(path.stem+'-'+uuid.uuid4().hex+'.bak'))
        Path(backup).write_bytes(old_bytes)
    stage = path.with_name(path.name+'.'+uuid.uuid4().hex+'.tmp')
    try:
        stage.write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding='utf8')
        os.replace(stage, path)
    finally:
        if stage.exists():stage.unlink()
    return dict(type='camera_frame_saved', frame=resolve_frame(str(path),q['suite'],model,serial),
        comparisons=comparisons, backup=backup, base_source=base_source, message='已记录当前相机现场参考。'+base_source+'。'+
        ('两台独立相机的固定转换在 2 mm / 1° 内一致，可供同型号同模型文件复用。' if profile['status']=='cross_checked' else
         '尚未通过两台相机交叉核验，仅按各自序列号使用，不推广给其他相机。'))


if __name__ == '__main__':
    import sys
    try:print(json.dumps(register_reference(json.loads(Path(sys.argv[1]).read_text('utf-8-sig'))),ensure_ascii=False))
    except Exception as error:
        print(json.dumps(dict(type='error',message=str(error)),ensure_ascii=False));sys.exit(1)
