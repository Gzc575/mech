"""Add or repair only a selected camera in the current stopped Viz session.

No saveProject, project reload, robot, joint, tool, IO or execution calls.
The add path is invoked only by the explicit native GUI 'add camera' button.
"""
import json
import sys
import uuid
import math
import re
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
from viz_scene_reader import Reader
from gzc_correction import matrix,mul,inverse,pose
from camera_model_frames import resolve_frame, model_pose,is_camera_object


def rpc(reader,fn,params=None):
    from unified_service.json_msg_defs_pb2 import Request
    if fn not in ('addSceneObject','removeSceneObject','setSceneObject'):raise ValueError('拒绝相机设置范围之外的操作。')
    if fn=='setSceneObject' and set(params or {})!={'guid','pose'}:raise ValueError('相机修正只允许修改指定物体位姿。')
    raw=reader.stub.call(Request(msg=json.dumps(dict(params or {},function=fn))),timeout=8).msg
    raw=raw.decode('utf8') if isinstance(raw,bytes) else raw
    result=json.loads(raw) if raw and raw.strip() else {}
    if fn=='addSceneObject' and params.get('guid'):
        # The 1125 API defers resource-tree insertion until a pose update.
        # Reapply only the exact returned local pose, also for replacement and
        # undo, and verify that every returned object property stays unchanged.
        reader.guard()
        obj=next((o for o in reader.call('getSceneObjects').get('scene_objects',[]) if o.get('guid')==params['guid']),None)
        if obj is not None:
            rpc(reader,'setSceneObject',{'guid':obj['guid'],'pose':obj['pose']})
            refreshed=next((o for o in reader.call('getSceneObjects').get('scene_objects',[]) if o.get('guid')==obj['guid']),None)
            if refreshed!=obj:raise ValueError('资源树刷新后相机属性不一致，请查看恢复记录。')
    return result


def model_rotation(degrees):
    values=[float(v) for v in (degrees or [0,0,0])]
    if len(values)!=3 or not all(math.isfinite(v) for v in values):raise ValueError('模型旋转需要三个有限角度。')
    x,y,z=[math.radians(v)/2 for v in values];cx,sx,cy,sy,cz,sz=math.cos(x),math.sin(x),math.cos(y),math.sin(y),math.cos(z),math.sin(z)
    return matrix([0,0,0,cz*cy*cx+sz*sy*sx,cz*cy*sx-sz*sy*cx,cz*sy*cx+sz*cy*sx,sz*cy*cx-cz*sy*sx])


def model_world_pose(base,cal,degrees=None,frame=None):
    # A model pose requires an explicit model-file-bound optical transform.
    # No inferred fixed 180-degree rotation or zero mechanical offset.
    return mul(model_pose(base,cal,frame or {}),model_rotation(degrees))


def repair_orientation(reader,objects,obj,world):
    old_pose=obj['pose'];old_world=matrix(obj.get('pose_in_world',old_pose))
    # An orientation repair keeps the position and all other object properties.
    for i in range(3):world[i][3]=old_world[i][3]
    if max(abs(old_world[i][j]-world[i][j]) for i in range(4) for j in range(4))<1e-5:
        return dict(type='camera_orientation_current',guid=obj['guid'],message='这台相机已经按 Viz 模型坐标系放置，不需要再翻转。')
    parent=next((o for o in objects if o.get('guid')==obj.get('parent_guid')),None)
    if parent is None:raise ValueError('没有找到相机父节点，本次未修改。')
    local=mul(inverse(matrix(parent.get('pose_in_world',parent['pose']))),world)
    reader.guard()
    if reader.call('getExecutionState').get('running'):raise ValueError('Viz 已开始执行，本次不修正相机。')
    rpc(reader,'setSceneObject',{'guid':obj['guid'],'pose':pose(local)});reader.guard()
    updated=next((o for o in reader.call('getSceneObjects').get('scene_objects',[]) if o.get('guid')==obj['guid']),None)
    if updated is None or max(abs(matrix(updated['pose_in_world'])[i][j]-world[i][j]) for i in range(4) for j in range(4))>1e-5:
        rpc(reader,'setSceneObject',{'guid':obj['guid'],'pose':old_pose})
        raise ValueError('Viz 返回的相机朝向不符合预期，已恢复修正前位姿。')
    return dict(type='camera_orientation_corrected',guid=obj['guid'],model_in_world=pose(world),position_preserved=True,
                message='已修正已有相机镜头朝向，位置与其他设置保持原值。外参未改，工程未保存。请在 Viz 查看镜头是否朝向拍摄区。')


def run(config):
    # Re-read the active Vision capture binding instead of trusting old UI cache.
    config=dict(config)
    cached=config.get('calibration') or {}
    if config.get('vision_path') and cached.get('source_field')!='matrix':
        from camera_source import resolve
        camera, current=resolve(config['vision_path'],cached.get('capture_guid',''),cached.get('camera_serial',''))
        if cached.get('camera_serial') != current.get('camera_serial') and any(abs(float(v))>1e-8 for v in config.get('model_rotation_deg',[])):
            raise ValueError('相机来源已变化，请重新选择当前工程后再调整模型朝向。')
        config.update(calibration=current,camera_model=camera['model'],camera_ip=camera['ip'])
    elif cached.get('path'):
        from camera_source import calibration
        config['calibration']=calibration(cached['path'])
    r=Reader()
    try:
        source=config.get('source') or {}
        attached=r.attach(config.get('project',''),int(source.get('pid') or 0),port=int(source.get('port') or 0));r.guard()
        if source and source.get('created')!=r.created:raise ValueError('Viz 会话已重新启动，请重新读取。')
        if attached['execution'].get('running'):raise ValueError('请先停止 Viz 仿真或执行，再添加相机模型。')
        objects=r.call('getSceneObjects').get('scene_objects',[])
        model=config.get('camera_model','').replace('Mech-Eye ','').strip()
        if not model:raise ValueError('工程没有明确的相机型号，请先在软件里选择对应工程。')
        cal=config['calibration'];captured=(config.get('capture_snapshot') or {}).get('camera_capture',{})
        serial=cal.get('camera_serial') or captured.get('serial') or config.get('camera_ip')
        if not serial:raise ValueError('缺少相机标识，请先选择工程或连接相机。')
        name=config.get('object_name') or '相机_'+serial
        existing=[o for o in objects if is_camera_object(o,config.get('frames_path')) and (o.get('name')==name or serial in o.get('name','') and serial!=model)]
        if config.get('target_guid'):
            existing=[o for o in existing if o['guid']==config['target_guid']]
        legacy=[]
        if not existing and config.get('camera_ip'):
            token=r'(?<![\d.])'+re.escape(config['camera_ip'])+r'(?![\d.])'
            legacy=[o for o in objects if is_camera_object(o,config.get('frames_path')) and re.search(token,o.get('name','')) and (not config.get('target_guid') or o['guid']==config['target_guid'])]
            # Old releases named objects by IP. Only explicit existing-model
            # actions may bind one uniquely named IP object; adding never
            # silently creates a second camera with a new serial-based name.
            if config['action'] in ('preview_orientation','correct_orientation','apply_frame'):
                if len(legacy)!=1:raise ValueError('没有唯一匹配当前相机 IP 的旧模型，请先核对对象名称。')
                existing=legacy
        if config['action']=='inspect':
            matches=[o.get('series_model_name') for o in objects if o.get('3dobj_type')=='camera' and o.get('series_model_name')==model]
            return dict(type='camera_candidates',candidates=[dict(label=model+(' · 当前工程已存在' if matches else ' · 请求 Viz 内置型号'),series_model_name=model)],existing=existing,
                        message='选择后由 Viz 内置模型解析器加载型号。若当前版本不支持该型号，会提示，不改用其他型号。')
        if config['action'] not in ('add','correct_orientation','preview_orientation','apply_frame'):raise ValueError('无效的相机操作。')
        if cal['mode']=='hand':raise ValueError('当前 Viz 的场景接口未提供已确认的法兰挂接对象。不能把手上相机当作固定场景物体添加；本次未修改 Viz。')
        rotation=config.get('model_rotation_deg',[0,0,0])
        import psutil
        suite=str(Path(psutil.Process(r.pid).exe()).parent)
        frame=resolve_frame(config.get('frames_path'),suite,model,serial)
        if existing and config['action'] in ('preview_orientation','correct_orientation','apply_frame'):
            # A reference is tied to the actual geometry, not only a display name.
            import hashlib
            for obj in existing:
                for field,ext,folder in (('model_path','dae','DAE'),('collision_model_path','obj','OBJ')):
                    path=Path(obj.get(field,''))
                    if not path.is_file():path=Path(r.project)/'model_library'/folder/Path(obj.get(field,'')).name
                    if not path.is_file() or hashlib.sha256(path.read_bytes()).hexdigest()!=frame.get('hashes',{}).get(ext):
                        raise ValueError('已有相机模型文件与已核验版本不一致，本次未修改。')
        world=model_world_pose(attached['geometry']['robot_base_pose'],cal,rotation,frame)
        if config['action']=='preview_orientation':
            if len(existing)!=1:raise ValueError('请先在 Viz 添加这台相机模型，再读取当前朝向。')
            obj=existing[0];current=matrix(obj.get('pose_in_world',obj['pose']))
            basis=model_world_pose(attached['geometry']['robot_base_pose'],cal,frame=frame)
            relative=mul(inverse(basis),current)
            for i in range(3):relative[i][3]=0;world[i][3]=current[i][3]
            return dict(type='camera_orientation_preview',guid=obj['guid'],mesh=r.call('getSceneObjectMesh',{'guid':obj['guid']},timeout=20),robot_base_in_world=attached['geometry']['robot_base_pose'],base_model_in_world=pose(basis),current_model_in_world=pose(current),model_in_world=pose(world),current_visual_rotation=pose(relative),message='已读取真实相机模型；这里的调整只用于预览，点击应用才修改 Viz。')
        if config['action']=='apply_frame':
            if len(existing)!=1:raise ValueError('未找到唯一的同序列号相机；旧的 IP 名称不会自动匹配，请先在 Viz 核对名称中的序列号。')
            obj=existing[0];parent=next((o for o in objects if o.get('guid')==obj.get('parent_guid')),None)
            if config.get('expected_pose'):
                expected=matrix(config['expected_pose']);actual=matrix(obj['pose'])
                if max(abs(actual[i][j]-expected[i][j]) for i in range(4) for j in range(4))>1e-6:raise ValueError('所选相机已变化，请重新读取。')
            if parent is None:raise ValueError('没有找到相机父节点，本次未修改。')
            local=mul(inverse(matrix(parent.get('pose_in_world',parent['pose']))),world)
            old_pose=obj['pose']
            if r.call('getExecutionState').get('running'):raise ValueError('Viz 已执行，本次未修改。')
            rpc(r,'setSceneObject',{'guid':obj['guid'],'pose':pose(local)});r.guard()
            updated=next((o for o in r.call('getSceneObjects').get('scene_objects',[]) if o.get('guid')==obj['guid']),None)
            if updated is None or max(abs(matrix(updated.get('pose_in_world',updated['pose']))[i][j]-world[i][j]) for i in range(4) for j in range(4))>1e-5:
                rpc(r,'setSceneObject',{'guid':obj['guid'],'pose':old_pose})
                raise ValueError('模型坐标应用未确认，已尝试恢复原位姿。')
            return dict(type='camera_frame_applied',message='已按'+frame['message']+'更新指定序列号相机的位置和朝向；未改外参，未保存 Viz。')
        if config['action']=='correct_orientation':
            if len(existing)!=1:raise ValueError('未找到唯一的同序列号相机模型，请先检查当前 Viz 场景。')
            return repair_orientation(r,objects,existing[0],world)
        candidate=config.get('candidate') or {}
        display_model=candidate.get('series_model_name')
        substituted=display_model!=model
        if substituted and not (frame.get('files') or (model=='ULTRA M-GL' and display_model=='ULTRA M' and candidate.get('use_family_shape_confirmed'))):
            raise ValueError('所选型号与工程型号不一致，请先确认外形模型替代。')
        if substituted and not config.get('object_name'):name+='（实际 '+model+'）'
        if existing or legacy:
            matches=existing or legacy
            return dict(type='camera_exists',guid=matches[0]['guid'] if len(matches)==1 else '',message='当前 Viz 已有对应序列号或 IP 的相机，未重复新增。选中该相机后可直接按外参定位。')
        intrinsics=cal.get('camera_intrinsics',{})
        roots=[o for o in objects if o.get('3dobj_type')=='3dobj' and not o.get('model_name') and o.get('group_type')=='base']
        if len(roots)!=1:raise ValueError('没有找到唯一的场景根节点，未添加相机。')
        root=roots[0]
        if config.get('parent_guid'):
            root=next((o for o in objects if o['guid']==config['parent_guid']),None)
            if root is None:raise ValueError('原相机父节点已变化，未替换模型。')
        local=mul(inverse(matrix(root.get('pose_in_world',root['pose']))),world)
        before={o['guid'] for o in objects};requested=config.get('new_guid') or '{'+str(uuid.uuid4())+'}'
        uuid.UUID(requested.strip('{}'))
        # The native scene root is returned by getSceneObjects but is not an
        # accepted parent_guid for addSceneObject. As in the installed editor,
        # omit parent_guid to attach directly to that scene root.
        parameters=dict(guid=requested,name=name,**{'3dobj_type':'camera'},series_model_name=display_model,group_type='base',pose=pose(local),
                        visible=True,selectable=True,can_check_collision=True,is_camera_view_visible=False)
        if root not in roots:parameters['parent_guid']=root['guid']
        if frame.get('custom_geometry'):
            parameters['3dobj_type']='3dobj';parameters.pop('series_model_name',None)
        elif not (__import__('viz_installation').camera_library(suite)/display_model/(display_model+'.dae')).is_file():
            raise ValueError('这个名称不是当前 Viz 的内置相机型号，请使用自定义模型导入。')
        # The JSON endpoint does not run the native camera picker, so explicitly
        # supply that installation's bundled visual/collision model paths.
        if getattr(r,'pid',None):
            import psutil
            folder=Path(psutil.Process(r.pid).exe()).parent/'resource/model_library/cameras'/display_model
            visual=folder/(display_model+'.dae');collision=folder/(display_model+'.obj')
            if frame.get('files'):
                visual=Path(frame['files']['dae']);collision=Path(frame['files']['obj'])
            if not visual.is_file():raise ValueError('当前 Viz 没有内置 '+display_model+' 的外形模型。未新增相机。')
            parameters.update(model_name=visual.as_posix(),model_path=visual.as_posix())
            from camera_collision import ensure_collision
            collision,generated=ensure_collision(visual,collision,Path(config.get('frames_path') or Path.home()/'.mech-gzc-camera-frames.json').parent/'camera_collision_hulls')
            parameters.update(collision_model_name=collision.as_posix(),collision_model_path=collision.as_posix())
        raw=intrinsics.get('intrinsic_2d_camera',{}).get('intrinsic',[])
        if len(raw)==4 and not frame.get('custom_geometry'):
            parameters['camera_params']=dict(intrinsics=dict(zip(('fx','fy','cx','cy'),raw)),
                intrinsic_cam3d_in_cam2d=intrinsics.get('intrinsic_cam3d_in_cam2d',[0,0,0,1,0,0,0]))
            if not captured.get('photo_width') and config.get('photo_path'):
                import struct
                with Path(config['photo_path']).open('rb') as stream:header=stream.read(24)
                if header[:8]==b'\x89PNG\r\n\x1a\n':
                    width,height=struct.unpack('>II',header[16:24]);captured=dict(captured,photo_width=width,photo_height=height)
            if captured.get('photo_width') and captured.get('photo_height'):
                parameters['camera_params']['image']={'resolution':{'width':captured['photo_width'],'height':captured['photo_height']}}
        # Native sample projects serialize the built-in camera identity using
        # series_model_name. External STL import is deliberately never used.
        if r.call('getExecutionState').get('running'):raise ValueError('Viz 已开始执行，本次不添加相机。')
        reply=rpc(r,'addSceneObject',parameters);r.guard()
        after=r.call('getSceneObjects').get('scene_objects',[])
        created=[o for o in after if o.get('guid') not in before and (o.get('name')==name or o.get('guid')==requested)]
        if len(created)!=1:raise ValueError('Viz 未返回新增的相机模型：'+str(reply)[:300])
        obj=created[0]
        if obj.get('can_check_collision') is not True:
            rpc(r,'removeSceneObject',{'guid':obj['guid']})
            raise ValueError('Viz 未确认相机碰撞默认开启，已撤销新增，请核对当前接口版本。')
        try:mesh=r.call('getSceneObjectMesh',{'guid':obj['guid']})
        except Exception as ex:
            rpc(r,'removeSceneObject',{'guid':obj['guid']})
            raise ValueError('Viz 没有载入这台相机的三维模型，已撤销本次新增。工程相机型号：'+model+'。'+str(ex)[:180]) from ex
        if (obj.get('3dobj_type')!=('3dobj' if frame.get('custom_geometry') else 'camera')) or (not frame.get('custom_geometry') and obj.get('series_model_name')!=display_model) or not mesh.get('vertices'):
            rpc(r,'removeSceneObject',{'guid':obj['guid']})
            raise ValueError('当前 Viz 接口没有按所选内置相机型号创建模型，已撤销本次新增；其他场景对象未修改。')
        actual=matrix(obj.get('pose_in_world',[]))
        if max(abs(actual[i][j]-world[i][j]) for i in range(4) for j in range(4))>1e-5:
            rpc(r,'removeSceneObject',{'guid':obj['guid']})
            raise ValueError('Viz 返回的相机位置与外参不一致，已撤销本次新增。')
        return dict(type='camera_added',guid=obj['guid'],actual_camera_model=model,display_camera_model=display_model,message=('已导入自定义相机外形 '+model+'。手动初始关系，待调整；' if frame.get('custom_geometry') else '已新增 Viz 内置相机 '+display_model+('（实际相机 '+model+'）' if substituted else '')+'。位置由外参与模型关系换算；')+'本工具未保存工程，请在 Viz 检查后保存。')
    finally:r.close()


if __name__=='__main__':
    try:
        q=json.loads(Path(sys.argv[1]).read_text('utf-8-sig'));result=run(q)
        if result.get('mesh'):
            from camera_mesh_cache import write_mesh
            result['mesh_file']=write_mesh(Path(q['frames_path']).parent/'camera_meshes_v1',result.pop('mesh'))
        print(json.dumps(result,ensure_ascii=False),flush=True)
    except Exception as ex:
        message=str(ex)
        if 'UNAVAILABLE' in message:message='没有连接到当前 Viz。请打开对应工程和通信组件后再试。'
        print(json.dumps(dict(type='error',message=message),ensure_ascii=False),flush=True);sys.exit(1)
