"""Explicit camera-only operations in a stopped live Viz session; never saves it."""
import copy,hashlib,json,re,sys,uuid
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
from viz_scene_reader import Reader,same_project
from gzc_correction import matrix,pose
from camera_source import resolve
from camera_model_frames import is_camera_object
from scene_project_reader import captures
from scene_camera_viz import rpc

def equal(a,b):
    return max(abs(x-y) for ra,rb in zip(matrix(a),matrix(b)) for x,y in zip(ra,rb))<1e-6

def identity(r):return dict(pid=r.pid,created=r.created,project=r.project,port=r.port)

def guard_source(r,q):
    source=q.get('source') or {}
    if source and (source.get('pid')!=r.pid or source.get('created')!=r.created or not same_project(source.get('project',''),r.project)):
        raise ValueError('Viz 会话已变化，请重新读取当前工程。')

def camera_for_object(q,obj):
    """Match actual serial/IP in the selected name, not the last active camera."""
    def matches(camera):
        name=obj.get('name','')
        return (camera['serial'] and camera['serial'] in name) or (camera['ip'] and re.search(r'(?<![\d.])'+re.escape(camera['ip'])+r'(?![\d.])',name))
    options=[]
    if q.get('vision_path'):
        try:
            camera,cal=resolve(q['vision_path'])
            if matches(camera):options.append((camera,cal))
        except (OSError,ValueError):pass
    root=Path(q['project']);root=root.parent if root.suffix.lower() in ('.viz','.json') else root
    station=root.parent
    if not options:
        for folder in station.iterdir():
            if not folder.is_dir():continue
            for file in folder.glob('*.vis'):
                try:
                    for c in captures(file):
                        if matches(c):options.append(resolve(str(file),c['guid'],c['serial']))
                except (OSError,ValueError):continue
    unique={(c['serial'],c['model'],cal['sha256']):(c,cal) for c,cal in options}
    if len(unique)!=1:raise ValueError('所选相机没有唯一匹配的 Vision 采集与标定，请选择对应 Vision 工程；本次未修改。')
    return next(iter(unique.values()))

def journal(folder,r,operation,before,after):
    path=Path(folder);path.mkdir(parents=True,exist_ok=True)
    file=path/('camera-'+uuid.uuid4().hex+'.json')
    file.write_text(json.dumps(dict(schema='gzc-camera-operation/v1',source=identity(r),operation=operation,before=before,after=after),ensure_ascii=False,indent=2),encoding='utf8')
    return str(file)

def executable_object(obj,objects):
    keys=('guid','name','3dobj_type','series_model_name','sub_model_name','group_type','parent_guid','pose','model_name','model_path','collision_model_name','collision_model_path','visible','selectable','can_check_collision','model_transparency','is_camera_view_visible','camera_params')
    value={k:copy.deepcopy(obj[k]) for k in keys if k in obj}
    for name,path in (('model_name','model_path'),('collision_model_name','collision_model_path')):
        if value.get(path):value[name]=value[path]
    parent=next((v for v in objects if v['guid']==obj.get('parent_guid')),None)
    if parent and parent.get('3dobj_type')=='3dobj' and not parent.get('model_name') and parent.get('group_type')=='base':value.pop('parent_guid',None)
    return value

def run(q):
    r=Reader()
    try:
        source=q.get('source') or {}
        r.attach(q.get('project',''),int(source.get('pid') or q.get('live_pid') or 0),port=int(source.get('port') or 0),minimal=True)
        guard_source(r,q)
        if q['action']=='identity':return dict(type='camera_identity',source=identity(r))
        objects=r.call('getSceneObjects')['scene_objects']
        action=q['action']
        if action=='read':return dict(type='camera_session',source=identity(r),objects=objects,robot_base=r.call('getRobotGeometry')['robot_base_pose'])
        if r.call('getExecutionState').get('running') is not False:raise ValueError('请先停止 Viz 仿真或执行，再操作相机。')
        folder=q['journal_dir']
        if action=='undo':
            path=Path(q['journal']).resolve(strict=True)
            if path.parent!=Path(folder).resolve():raise ValueError('相机撤回记录路径不匹配。')
            saved=json.loads(path.read_text('utf8'))
            if saved.get('schema')!='gzc-camera-operation/v1':raise ValueError('相机撤回记录格式无效。')
            guard_source(r,dict(source=saved['source']))
            before,after=saved['before'],saved['after']
            key=(after or before)['guid'];current=next((o for o in objects if o['guid']==key),None)
            if after is None:
                if current is not None:raise ValueError('原相机编号已被占用，未覆盖。')
                rpc(r,'addSceneObject',executable_object(before,objects))
                expected=before
            else:
                if current is None or not equal(current['pose'],after['pose']) or any(current.get(k)!=after.get(k) for k in ('name','parent_guid','3dobj_type','model_name','collision_model_name')):
                    raise ValueError('相机已被其他操作修改，不能覆盖撤回。')
                if before is None:
                    if any(o.get('parent_guid')==key for o in objects):raise ValueError('相机已有子物体，不能撤回新增。')
                    rpc(r,'removeSceneObject',dict(guid=key));expected=None
                elif any(before.get(k)!=after.get(k) for k in ('3dobj_type','model_name','collision_model_name','series_model_name')):
                    if any(o.get('parent_guid')==key for o in objects):raise ValueError('相机已有子物体，不能撤回模型替换。')
                    rpc(r,'removeSceneObject',dict(guid=key))
                    try:rpc(r,'addSceneObject',executable_object(before,objects))
                    except Exception:
                        rpc(r,'addSceneObject',executable_object(current,objects));raise
                    expected=before
                else:rpc(r,'setSceneObject',dict(guid=key,pose=before['pose']));expected=before
            r.guard();updated=r.call('getSceneObjects')['scene_objects'];now=next((o for o in updated if o['guid']==key),None)
            if (expected is None and now is not None) or (expected is not None and (now is None or not equal(now['pose'],expected['pose']))):
                raise ValueError('撤回结果尚未确认，请重新读取；未保存工程。')
            token=journal(folder,r,'inverse',after,now)
            return dict(type='camera_done',guid=key,source=identity(r),journal=token,message='已撤回相机操作；未保存 Viz。')
        target=None
        if action!='add':
            matches=[o for o in objects if o.get('guid')==q.get('target_guid') and is_camera_object(o,q.get('frames_path'))]
            if len(matches)!=1:raise ValueError('请选择当前会话中的一个相机模型。')
            target=copy.deepcopy(matches[0])
            if q.get('expected_pose') is None or not equal(target['pose'],q['expected_pose']):raise ValueError('选中后相机位姿已变化，请重新读取再操作。')
        if action=='delete':
            if any(o.get('parent_guid')==target['guid'] for o in objects):raise ValueError('相机下挂有其他物体，请先处理子物体；本次未删除。')
            token=journal(folder,r,'delete',target,None)
            rpc(r,'removeSceneObject',dict(guid=target['guid']));r.guard()
            if any(o['guid']==target['guid'] for o in r.call('getSceneObjects')['scene_objects']):raise ValueError('删除未确认，请重新读取。')
            return dict(type='camera_done',source=identity(r),journal=token,message='已删除选中相机模型，可撤回；外参和其他模型未改，Viz 未保存。')
        if action not in ('add','locate','replace'):raise ValueError('不支持的相机操作。')
        from scene_camera_viz import run as change
        config=copy.deepcopy(q)
        if target:
            camera,cal=camera_for_object(q,target)
            config.update(vision_path=cal['vision_path'],calibration=cal,camera_model=camera['model'],camera_ip=camera['ip'])
        else:
            camera,cal=resolve(q['vision_path'],q.get('capture_guid',''),q.get('camera_serial',''));config.update(calibration=cal,camera_model=camera['model'],camera_ip=camera['ip'])
        display='ULTRA M' if camera['model'].replace('Mech-Eye ','')=='ULTRA M-GL' else camera['model'].replace('Mech-Eye ','')
        from camera_model_frames import resolve_frame
        import psutil
        frame=resolve_frame(q.get('frames_path'),str(Path(psutil.Process(r.pid).exe()).parent),camera['model'],camera['serial'])
        display=frame.get('display_model') or display
        config.update(action='apply_frame' if target and action!='replace' else 'add',model_rotation_deg=[0,0,0],candidate=dict(series_model_name=display,use_family_shape_confirmed=True))
        if action=='replace':
            if any(o.get('parent_guid')==target['guid'] for o in objects):raise ValueError('相机挂有子物体，未替换模型。')
            token=journal(folder,r,'replace_prepared',target,target)
            r.guard();fresh=next((o for o in r.call('getSceneObjects')['scene_objects'] if o['guid']==target['guid']),None)
            if fresh is None or not equal(fresh['pose'],target['pose']) or fresh.get('model_name')!=target.get('model_name'):raise ValueError('替换前模型已变化，请重新读取。')
            config.update(new_guid=target['guid'],parent_guid=target.get('parent_guid'),object_name=target.get('name',''))
            config.pop('target_guid',None);config.pop('expected_pose',None)
            rpc(r,'removeSceneObject',dict(guid=target['guid']))
            try:result=change(config)
            except Exception as error:
                try:
                    r.guard();left=r.call('getSceneObjects')['scene_objects']
                    if any(o['guid']==target['guid'] for o in left):rpc(r,'removeSceneObject',dict(guid=target['guid']))
                    rpc(r,'addSceneObject',executable_object(target,objects))
                except Exception as restore:raise ValueError('替换未完成，未保存工程；恢复记录：'+token+'；'+str(restore)) from error
                raise ValueError('替换未完成，已恢复原模型；'+str(error)) from error
        else:result=change(config)
        if result['type']=='camera_exists':
            current=next((o for o in objects if o['guid']==result.get('guid')),None)
            desired=frame.get('files',{}).get('dae')
            if q.get('replace_existing') and current and desired and Path(current.get('model_path') or current.get('model_name','')).resolve()!=Path(desired).resolve():
                return run(dict(q,action='replace',target_guid=current['guid'],expected_pose=current['pose']))
            return result
        r.guard();updated=r.call('getSceneObjects')['scene_objects'];key=target['guid'] if target else result['guid'];after=next(o for o in updated if o['guid']==key)
        token=journal(folder,r,action,target,after)
        return dict(type='camera_done',guid=key,source=identity(r),journal=token,message=result['message']+' 可撤回。')
    finally:r.close()

if __name__=='__main__':
    try:print(json.dumps(run(json.loads(Path(sys.argv[1]).read_text('utf-8-sig'))),ensure_ascii=False))
    except Exception as e:print(json.dumps(dict(type='error',message=str(e)),ensure_ascii=False));sys.exit(1)
