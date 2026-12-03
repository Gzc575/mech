"""Edit the camera section of a closed Viz working copy, with exact undo."""
import copy
import hashlib
import json
import math
import os
from pathlib import Path
import shutil
import struct
import sys
import tempfile
import uuid
sys.path.insert(0, str(Path(__file__).resolve().parent))

from camera_model_frames import is_camera_object, resolve_frame
from camera_position_report import world_poses
from gzc_correction import inverse, matrix, mul, pose
from solution_export import Document, cbor_head, identity
from viz_io_names import project_write_lock, replace_project_file
from viz_scene_reader import local_project, same_project


def digest(data):
    return hashlib.sha256(data).hexdigest()


def cbor(value):
    if value is None:
        return b'\xf6'
    if isinstance(value, bool):
        return b'\xf5' if value else b'\xf4'
    if isinstance(value, int):
        return cbor_head(0, value) if value >= 0 else cbor_head(1, -1-value)
    if isinstance(value, float) and math.isfinite(value):
        return b'\xfb' + struct.pack('>d', value)
    if isinstance(value, str):
        data = value.encode('utf8')
        return cbor_head(3, len(data)) + data
    if isinstance(value, list):
        return cbor_head(4, len(value)) + b''.join(cbor(entry) for entry in value)
    if isinstance(value, dict) and all(isinstance(key, str) for key in value):
        return cbor_head(5, len(value)) + b''.join(cbor(key) + cbor(item) for key, item in value.items())
    raise ValueError('相机对象含有无法保留的值。')


def write_scene(document, objects):
    if document.node is None:
        updated = copy.deepcopy(document.obj)
        updated['scene_objects'] = objects
        return json.dumps(updated, ensure_ascii=False, allow_nan=False, indent=2).encode(document.encoding)
    root = document.node
    if root.major != 5:
        raise ValueError('Viz 工作流根节点不是映射。')
    entries = list(zip(root.children[::2], root.children[1::2]))
    sections = [node for key, node in entries if key.plain() == 'scene_objects']
    if len(sections) != 1 or sections[0].major != 4:
        raise ValueError('Viz 场景区无法唯一识别。')
    scene = sections[0]
    old = {}
    for node in scene.children:
        obj = node.plain()
        if obj['guid'] in old:
            raise ValueError('场景对象 GUID 重复。')
        old[obj['guid']] = (obj, node.raw)
    def serialized(obj):
        previous = old.get(obj['guid'])
        return previous[1] if previous and previous[0] == obj else cbor(obj)
    prefix = scene.prefix if scene.indefinite else cbor_head(4, len(objects))
    replacement = prefix + b''.join(serialized(obj) for obj in objects) + (b'\xff' if scene.indefinite else b'')
    return (root.prefix + b''.join(key.raw + (replacement if node is scene else node.raw)
                                   for key, node in entries) + (b'\xff' if root.indefinite else b''))


def guard_closed(project):
    import psutil
    for process in psutil.process_iter(['name']):
        if (process.info['name'] or '').lower() != 'mmind_viz.exe':
            continue
        try:
            current = local_project(process.pid)
        except psutil.NoSuchProcess:
            continue
        if current and same_project(current, str(project)):
            raise ValueError('此副本正在 Viz 中打开。关闭这份副本后再编辑文件。')


def finite_pose(values):
    if (not isinstance(values, list) or len(values) != 7 or
            any(type(x) not in (int, float) or not math.isfinite(x) for x in values) or
            abs(sum(x*x for x in values[3:])-1) > .001):
        raise ValueError('相机位姿必须为 XYZ（米）及有效的 WXYZ 四元数。')
    return matrix(values)


def working_copy(path):
    project = Path(path).resolve(strict=True)
    location = str(project)
    marker = project.parent / '.gzc-camera-working-copy.json'
    if project.suffix.lower() != '.viz' or location.startswith('\\\\') or not marker.is_file():
        return False
    try:
        record = json.loads(marker.read_text('utf-8-sig'))
    except (OSError, ValueError):
        return False
    return record.get('schema') == 'gzc-camera-copy/v1' and identity(project) == identity(record.get('project', ''))


def prepare(request):
    source = Path(request['project']).resolve(strict=True)
    document = Document(source)
    if source.suffix.lower() != '.viz' or not isinstance(document.obj.get('scene_objects'), list):
        raise ValueError('请选择已经保存的 .viz 场景。')
    root = Path(request['copy_root']).resolve()
    root.mkdir(parents=True, exist_ok=True)
    solution = Path(tempfile.mkdtemp(prefix='相机测试-', dir=root))
    folder = solution / source.parent.name
    folder.mkdir()
    project = folder / source.name
    project.write_bytes(document.raw)
    for robot in source.parent.glob('*.mrob'):
        shutil.copyfile(robot, folder / robot.name)
    models = folder / 'models'
    models.mkdir()
    for obj in document.obj['scene_objects']:
        for name_key, path_key in (('model_name','model_path'), ('collision_model_name','collision_model_path')):
            name = Path(obj.get(name_key) or '').name
            if not name or Path(name).suffix.lower() not in ('.dae','.obj','.stl'):
                continue
            stored = Path(obj.get(path_key) or '__missing__')
            paths = (source.parent/'models'/name, source.parent/'model_library'/Path(name).suffix[1:].upper()/name, stored)
            asset = next((candidate for candidate in paths if candidate.is_file()), None)
            target = models / name
            if asset:
                if target.exists() and digest(target.read_bytes()) != digest(asset.read_bytes()):
                    raise ValueError('副本中有同名但不同内容的模型：'+name)
                if not target.exists():
                    shutil.copyfile(asset, target)
    (solution/'.msoln').write_text(json.dumps(dict(version='2',vis_projects={},viz_project=folder.name),
        ensure_ascii=False),encoding='utf8')
    (folder/'.gzc-camera-working-copy.json').write_text(json.dumps(dict(schema='gzc-camera-copy/v1',
        project=str(project)),ensure_ascii=False),encoding='utf8')
    return dict(project=str(project),solution=str(solution),revision=digest(document.raw),working_copy=True)


def add_from_calibration(document, request):
    from camera_source import resolve
    from camera_collision import ensure_collision
    from scene_camera_viz import model_world_pose
    from viz_installation import camera_library

    camera, cal = resolve(request['vision_path'], request.get('capture_guid',''), request.get('camera_serial',''))
    serial = camera.get('serial') or cal.get('camera_serial')
    if not serial or cal.get('mode') != 'fixed':
        raise ValueError('需要绑定序列号和固定相机标定。')
    frame = resolve_frame(request.get('frames_path'), request['suite'], camera['model'], serial)
    if frame['status']=='unverified':
        raise ValueError(frame['message'])
    parents = [o for o in document.obj['scene_objects'] if o.get('3dobj_type')=='3dobj' and
        o.get('group_type')=='base' and not o.get('model_name') and not o.get('name')]
    robots = document.obj.get('robots',[])
    if len(parents)!=1 or len(robots)!=1:
        raise ValueError('相机必须对应唯一的场景根和机器人基座。')
    model=frame['display_model']
    assets=frame.get('files')
    folder=camera_library(request['suite'])/model
    visual=Path(assets['dae']) if assets else folder/(model+'.dae')
    collision=Path(assets['obj']) if assets else folder/(model+'.obj')
    if not visual.is_file() or digest(visual.read_bytes())!=frame['hashes'].get('dae'):
        raise ValueError('相机外形已变化，请重新核对型号。')
    models=document.path.parent/'models'
    models.mkdir(exist_ok=True)
    collision,_=ensure_collision(visual,collision,models)
    def install(asset):
        destination=models/(digest(asset.read_bytes())[:12]+'-'+asset.name)
        if not destination.exists():
            shutil.copyfile(asset,destination)
        if digest(destination.read_bytes())!=digest(asset.read_bytes()):
            raise ValueError('副本的相机模型资源未通过校验。')
        return destination
    visual,collision=install(visual),install(collision)
    item=dict(guid='{'+str(uuid.uuid4())+'}',name='相机_'+serial,
        parent_guid=parents[0]['guid'],series_model_name=model,group_type='base',
        model_name=visual.name,model_path=str(visual),collision_model_name=collision.name,
        collision_model_path=str(collision),can_check_collision=True,selectable=True,visible=True,
        model_transparency=1,is_camera_view_visible=False)
    item['3dobj_type']='3dobj' if frame.get('custom_geometry') else 'camera'
    world=pose(model_world_pose(robots[0]['pose'],cal,frame=frame))
    return dict(request,action='add',object=item,world_pose=world)


def revised_scene(document, request):
    objects = copy.deepcopy(document.obj['scene_objects'])
    by_guid = {entry['guid']: entry for entry in objects}
    if len(by_guid) != len(objects):
        raise ValueError('场景对象 GUID 重复。')
    action = request['action']
    frames = request.get('frames_path')
    if action == 'add':
        supplied = request['object']
        if not is_camera_object(supplied, frames):
            raise ValueError('只接受经过核对的相机模型。')
        item = copy.deepcopy(supplied)
        uuid.UUID(item['guid'].strip('{}'))
        if item['guid'] in by_guid or any(row.get('name') == item['name'] for row in objects):
            raise ValueError('同名或同 GUID 相机已存在。')
        if not all(Path(item[key]).is_file() for key in ('model_path', 'collision_model_path')):
            raise ValueError('显示模型或碰撞模型文件缺失。')
        item['can_check_collision'] = True
        objects.append(item)
    else:
        item = by_guid.get(request.get('guid'))
        if item is None or not is_camera_object(item, frames):
            raise ValueError('指定 GUID 不是该工程中的相机。')
        if any(row.get('parent_guid') == item['guid'] for row in objects):
            raise ValueError('相机包含子对象，需先解除子对象关联。')
        if action == 'delete':
            objects.remove(item)
            return objects
        if action != 'locate':
            raise ValueError('不支持的相机操作。')
    world = finite_pose(request['world_pose'])
    parent = world_poses(list(by_guid.values())).get(item.get('parent_guid'))
    if parent is None:
        raise ValueError('相机的父级位置无法核对。')
    item.update(pose=pose(mul(inverse(parent), world)), pose_in_world=pose(world))
    return objects


def execute(request):
    if request['action'] == 'prepare':
        return prepare(request)
    project = Path(request['project']).resolve(strict=True)
    if not working_copy(project):
        raise ValueError('相机文件修改只允许在登记的本地编辑副本中进行。')
    guard_closed(project)
    with project_write_lock(project):
        document = Document(project)
        before = digest(document.raw)
        if request.get('revision') != before:
            raise ValueError('工程在读取后已变化，请重新核对。')
        folder = project.parent / '.gzc-camera-history'
        if request['action'] == 'undo':
            token = uuid.UUID(request['token'])
            record = json.loads((folder / (str(token)+'.json')).read_text('utf8'))
            payload = (folder / (str(token)+'.viz.bak')).read_bytes()
            if record.get('after') != before or record.get('before') != digest(payload):
                raise ValueError('相机操作后的工程已改变，无法安全撤回。')
            expected = None
        else:
            if request['action']=='add_from_calibration':
                request=add_from_calibration(document,request)
            expected = revised_scene(document, request)
            payload = write_scene(document, expected)
        if payload == document.raw:
            return dict(revision=before, changed=False)
        fd, stage = tempfile.mkstemp(prefix='.gzc-camera-', suffix='.tmp', dir=project.parent)
        try:
            with os.fdopen(fd, 'wb') as stream:
                stream.write(payload)
                stream.flush()
                os.fsync(stream.fileno())
            staged = Document(Path(stage))
            if expected is not None:
                want = dict(document.obj, scene_objects=expected)
                if staged.obj != want or bool(staged.node) != bool(document.node):
                    raise ValueError('相机文件预检失败，未写入。')
            guard_closed(project)
            if project.read_bytes() != document.raw:
                raise ValueError('工程在应用前已变化。')
            folder.mkdir(exist_ok=True)
            token = str(uuid.uuid4())
            (folder / (token+'.viz.bak')).write_bytes(document.raw)
            after = digest(payload)
            (folder / (token+'.json')).write_text(json.dumps(dict(before=before, after=after)), encoding='utf8')
            replace_project_file(project, stage)
            if project.read_bytes() != payload:
                raise ValueError('相机保存后文件已变化，请检查副本。')
            return dict(revision=after, changed=True, token=token,
                        guid=request.get('guid') or request.get('object',{}).get('guid',''))
        finally:
            Path(stage).unlink(missing_ok=True)


if __name__ == '__main__':
    try:
        request = json.loads(Path(sys.argv[1]).read_text('utf-8-sig'))
        print(json.dumps(dict(type='result', **execute(request)), ensure_ascii=False))
    except Exception as error:
        print(json.dumps(dict(type='error', message=str(error)), ensure_ascii=False))
        sys.exit(1)
