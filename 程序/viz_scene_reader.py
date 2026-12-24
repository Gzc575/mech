"""Read-only Viz scene bridge. No motion, project editing, IO or startup calls.

Uses the installed Suite Json service; meshes are sent once and poses are polled.
Every service is matched to the selected mmind_viz.exe PID through its own sockets (Hub discovery is optional).
"""
import json
import os
import sys
import time
import math
import re

READ_CALLS = frozenset(('getCurrentProjectPath', 'getExecutionState',
    'getRobotGeometry', 'getRobotConfig', 'getLinkMesh', 'getEndEffectorMesh',
    'getSceneObjects', 'getSceneObjectMesh', 'getProjectJson', 'getPlanHistory',
    'getWorkobjectMesh', 'getVisionRecords', 'getVisionRecordPoses', 'readProperties'))
_request_id = 0


class UnsupportedVizFunction(ValueError):
    def __init__(self, function, original):
        self.function, self.original = function, str(original)
        super().__init__('当前 Viz 版本未提供 '+function+' 接口，该接口不可用于当前版本；请查看该功能的兼容读取结果与诊断。')


class UnsupportedVizProperty(ValueError):
    def __init__(self, property_name, original):
        self.property_name, self.original = property_name, str(original)
        super().__init__('当前 Viz 未开放 '+property_name+' 属性。未读取保存文件中的旧值；当前工程和修改保持不变。')

def emit(kind, **data):
    print(json.dumps(dict(event=kind, request_id=_request_id, **data), ensure_ascii=False, separators=(',', ':')), flush=True)

def normalized(path):
    return os.path.normcase(os.path.normpath(path.replace('/', '\\')))


def project_folder(path):
    value = normalized(path)
    return os.path.dirname(value) if os.path.splitext(value)[1].lower() in ('.viz', '.json') else value


def same_project(a, b):
    a, b = project_folder(a), project_folder(b)
    if a == b:return True
    try:return os.path.samefile(a, b)
    except OSError:return False

def points(project):
    result = []
    def visit(task, parent=''):
        if not isinstance(task, dict): return
        name = task.get('objectName', '')
        path = parent + (' / ' if parent else '') + name
        if task.get('type') == 'move':
            kind = task.get('move_target_type', -1)
            result.append(dict(guid=task.get('guid', ''), name=name, path=path,
                target_type=kind, semantic={0:'关节角',1:'TCP',2:'工件位姿'}.get(kind,'未知'),
                target=task.get('target', []), global_variable=task.get('globalVariableName', '')
                    if task.get('useGlobalVariable') else '',
                task_id=task.get('taskID')))
        for child in task.get('tasks', []): visit(child, path)
    visit(project.get('mission', {}))
    return result

def selected_target(project, config, selection):
    """Resolve an observed native task identity against fresh project data; never guess by name."""
    number = selection.get('task_number')
    if isinstance(number, bool) or not isinstance(number, int) or number < 0:
        raise ValueError('步骤编号无效。')
    tasks = []
    def visit(task, parent=''):
        if not isinstance(task, dict): return
        path = parent + (' / ' if parent else '') + str(task.get('objectName',''))
        if task.get('taskID') == number: tasks.append((task,path))
        for child in task.get('tasks',[]): visit(child,path)
    visit(project.get('mission',{}))
    if len(tasks) != 1: raise ValueError('当前步骤编号不唯一或已变化，等待重新点选。')
    task,path = tasks[0]
    if task.get('objectName','') != selection.get('name'):
        raise ValueError('原生步骤名与工程编号不一致，等待选择稳定。')
    identity = dict(name=task['objectName'],task_number=number,guid=task.get('guid',''),path=path)
    if task.get('type') != 'move':
        return dict(identity,status='not_fixed_move',message='当前选择不是定点移动。')
    kind = task.get('move_target_type')
    identity.update(target_type=kind,semantic={0:'关节角',1:'工具 TCP 位姿',2:'工件位姿'}.get(kind,'未知'),
        coordinate_frame='robot_base' if kind in (1,2) else 'joint_configuration',
        euler_convention=config.get('euler_convention',''),
        offsets={k:task.get(k,0) for k in ('xOffset','yOffset','zOffset')})
    if task.get('useGlobalVariable'):
        return dict(identity,status='global_variable',global_variable=task.get('globalVariableName',''),
            message='目标来自全局变量；不把静态保存值作为当前有效目标。')
    values = task.get('target')
    size = config.get('dof') if kind == 0 else 7 if kind in (1,2) else -1
    if not isinstance(values,list) or len(values) != size or not all(
            isinstance(x,(int,float)) and not isinstance(x,bool) and math.isfinite(x) for x in values):
        raise ValueError('所选定点的数值数量或内容无效。')
    display = list(values)
    if kind in (1,2):
        if abs(sum(x*x for x in values[3:])-1) > .001: raise ValueError('定点四元数不是有效单位四元数。')
        display[:3] = [x*1000 for x in display[:3]]
        units = ['mm']*3+['qw','qx','qy','qz']
    else:
        arrays = [config.get(k,[]) for k in ('soft_limits_lower','soft_limits_upper',
            'soft_limits_lower_display','soft_limits_upper_display')]
        if any(len(a)!=size for a in arrays): raise ValueError('Viz 未提供完整关节显示换算，不能猜测单位。')
        lo,hi,ld,hd=arrays;units=[]
        for i in range(size):
            if abs(hi[i]-lo[i]) < 1e-10: raise ValueError('Viz 关节显示范围无效。')
            scale=(hd[i]-ld[i])/(hi[i]-lo[i]);offset=ld[i]-scale*lo[i]
            if not math.isfinite(scale) or abs(scale)<1e-10: raise ValueError('Viz 关节显示换算无效。')
            current=config.get('joint_positions',[]);shown=config.get('joint_positions_display',[])
            if len(current)==size and len(shown)==size and abs(current[i]*scale+offset-shown[i])>1e-4:
                raise ValueError('此机器人使用特殊关节显示换算，不能猜测输出值。')
            display[i]=values[i]*scale+offset
            units.append('deg' if abs(abs(scale)-180/math.pi)<1e-4 else
                         'mm' if abs(abs(scale)-1000)<1e-3 else 'Viz 显示单位')
    return dict(identity,status='ready',target=values,display_values=display,units=units,
                source='selected_fixed_move_config',message='所选定点的配置值；未执行移动。')

def mesh_token(vertices,indices,shape):
    import hashlib
    import numpy as np
    digest=hashlib.sha256()
    if shape.get('3dobj_type')!='cuboid':
        digest.update(np.asarray(vertices,dtype='<f8').tobytes())
        digest.update(np.asarray(indices,dtype='<i8').tobytes())
    digest.update(json.dumps(shape,sort_keys=True,separators=(',',':')).encode())
    return digest.hexdigest()

def display_mesh(raw, budget=8000):
    """Bound preview IPC/render cost; raw native geometry stays unmodified."""
    if not raw.get('vertices') or not raw.get('indices'): return raw
    try:
        import numpy as np
    except ImportError:
        return raw
    vertices=np.asarray(raw['vertices'],dtype=np.float64).reshape(-1,3)
    faces=np.asarray(raw['indices'],dtype=np.int64).reshape(-1,3)
    used,remap=np.unique(faces.reshape(-1),return_inverse=True)
    vertices=vertices[used];faces=remap.reshape(-1,3)
    original_faces=len(faces)
    if original_faces>budget:
        low=vertices.min(axis=0);span=float(np.ptp(vertices,axis=0).max())
        cell=max(span/max(3,budget**.5),1e-12)
        for _ in range(16):
            _,cluster=np.unique(np.floor((vertices-low)/cell).astype(np.int64),axis=0,return_inverse=True)
            count=np.bincount(cluster)
            reduced=np.column_stack([np.bincount(cluster,weights=vertices[:,j])/count for j in range(3)])
            tri=cluster[faces]
            tri=tri[(tri[:,0]!=tri[:,1])&(tri[:,1]!=tri[:,2])&(tri[:,0]!=tri[:,2])]
            if len(tri):
                _,ids=np.unique(np.sort(tri,axis=1),axis=0,return_index=True);tri=tri[np.sort(ids)]
            if len(tri)<=budget: break
            cell*=1.4
        if len(tri):
            used,remap=np.unique(tri.reshape(-1),return_inverse=True)
            vertices=reduced[used];faces=remap.reshape(-1,3)
    return dict(vertices=vertices.reshape(-1).tolist(),indices=faces.reshape(-1).tolist(),source_faces=original_faces,preview_only=True)

class Reader:
    def __init__(self):
        self.channel = self.stub = None
        self.project = ''
        self.pid = None
        self.created = None
        self.runtime_meshes = set()
        self.scene_shapes = {}
        self.robot_shape = None
        self.metadata_at = float('-inf')
        self.cached_config = self.cached_objects = self.cached_execution = None

    def call(self, function, params=None, timeout=8):
        if function not in READ_CALLS: raise ValueError('Read-only bridge rejected: ' + function)
        from unified_service.json_msg_defs_pb2 import Request
        try:
            reply = self.stub.call(Request(msg=json.dumps(dict(params or {}, function=function))), timeout=timeout)
        except Exception as error:
            if ('No such function: ' + function) in str(error):
                raise UnsupportedVizFunction(function, error) from error
            match = re.search(r'No property [“"\']([^”"\']+)[”"\']', str(error))
            if function == 'readProperties' and match:
                raise UnsupportedVizProperty(match.group(1), error) from error
            raise
        raw = reply.msg
        return json.loads(raw.decode('utf-8') if isinstance(raw, bytes) else raw)

    def discover(self):
        import psutil
        from unified_service.caller import HubCaller
        hub = HubCaller(address='127.0.0.1:5308')
        try: services = hub.find_services_by_filter({'name':'executor'}, timeout=3)
        except Exception: services=[]
        result = []
        for process in psutil.process_iter(['pid','name','exe','create_time']):
            if (process.info['name'] or '').lower() != 'mmind_viz.exe': continue
            try:
                ports = {c.laddr.port for c in process.connections('tcp') if c.status == psutil.CONN_LISTEN}
                registered={int(s.get('port',-1)) for s in services}&ports
                for port in sorted(registered)+sorted(ports-registered):
                    result.append(dict(pid=process.pid,port=port,created=process.info['create_time'],exe=process.info['exe']))
            except (psutil.Error, OSError): continue
        return result

    def attach(self, expected, pid=0, port=0, minimal=False, allow_points_only=False):
        import grpc
        from unified_service.json_service_pb2 import JsonStub
        self.close()
        self.project_json_supported=None
        if pid and port:
            import psutil
            process = psutil.Process(pid)
            if process.name().lower() != 'mmind_viz.exe':
                raise ValueError('指定来源不是 Viz 进程。')
            listening = {c.laddr.port for c in process.connections('tcp') if c.status == psutil.CONN_LISTEN}
            if port not in listening: raise ValueError('Viz 服务地址已变化，请重新连接。')
            candidates = [dict(pid=pid,port=port,created=process.create_time())]
        else:
            candidates = self.discover()
        if pid: candidates = [c for c in candidates if c['pid'] == pid]
        matches = []
        opened = set()
        for candidate in candidates:
            ch = grpc.insecure_channel('127.0.0.1:%d' % candidate['port'],
                options=(('grpc.max_receive_message_length', 256*1024*1024),))
            self.stub = JsonStub(ch)
            try:
                path = self.call('getCurrentProjectPath',timeout=2).get('project_dir','')
                if path:opened.add((candidate['pid'], path))
                if path and (not expected or same_project(path, expected)):
                    matches.append((candidate, path))
            except Exception: pass
            finally: ch.close()
        if len(matches) != 1:
            self.stub = None
            details='；'.join('PID '+str(p)+'：'+path for p,path in sorted(opened))
            raise ValueError(('多个 Viz 服务匹配该工程，请指定进程。' if matches else '未匹配到所选工程的 Viz 会话。')+
                             ' 请求：'+str(expected or '当前工程')+'；'+('当前已打开：'+details if details else '未取得当前工程路径，请核对 Viz 与通信服务。'))
        info, path = matches[0]
        self.channel = grpc.insecure_channel('127.0.0.1:%d' % info['port'],
            options=(('grpc.max_receive_message_length', 256*1024*1024),))
        self.stub = JsonStub(self.channel)
        self.pid, self.created, self.project = info['pid'], info['created'], path
        self.port = info['port']
        self.guard()
        if minimal: return dict(pid=self.pid,project=path,service_port=self.port)
        try:
            config=self.call('getRobotConfig')
            geometry=self.call('getRobotGeometry')
            execution=self.call('getExecutionState')
        except UnsupportedVizFunction as error:
            if not allow_points_only or error.function not in ('getRobotConfig','getRobotGeometry','getExecutionState'):raise
            return dict(pid=self.pid,project=path,service_port=self.port,points_only=True)
        current_points,point_warning=self.workflow_points()
        return dict(pid=self.pid, project=path, service_port=self.port, config=config,
            geometry=geometry, execution=execution,
            points=current_points,points_warning=point_warning)

    def current_move(self,number,name):
        if getattr(self,'project_json_supported',None) is not False:
            try:
                project=self.call('getProjectJson');self.project_json_supported=True
                found=[]
                def walk(task):
                    if task.get('taskID')==number:found.append(task)
                    for child in task.get('tasks',[]):walk(child)
                walk(project.get('mission',{}))
                if len(found)!=1 or found[0].get('objectName')!=name or found[0].get('type')!='move':raise ValueError('当前定点身份不一致，请重新点选。')
                return found[0]
            except UnsupportedVizFunction:self.project_json_supported=False
        # Read the common identity/type first. Stock 2.2.2 has these properties,
        # but lacks the target/global-variable properties of development builds.
        # Requesting them as one batch prevented even the identity from loading.
        properties=['objectName','taskID','isJps','isTcp','xOffset','yOffset','zOffset']
        value=self.call('readProperties',dict(task_id=number,properties=properties))
        if value.get('taskID')!=number or value.get('objectName')!=name:raise ValueError('Viz 当前步骤与点选编号不一致，请重新点选。')
        if type(value.get('isJps')) is not bool or type(value.get('isTcp')) is not bool:raise ValueError('当前 Viz 没有返回可核对的定点类型。')
        if not value['isJps'] and value['isTcp']:raise ValueError('当前 Viz 未提供定点原始位姿接口，不能把工件显示位姿当作 TCP 目标。所选步骤：'+name+'；类型：工具 TCP 位姿。本次没有读取旧文件或保存当前工程。')
        # objPoseTarget is the original target only for an object-pose move.
        # For TCP moves the native getter converts its frame (verified against
        # raw targets in the isolated native fixture); never treat it as TCP.
        kind=0 if value['isJps'] else 2
        target_property='jpsTarget' if kind==0 else 'objPoseTarget'
        target_value=self.call('readProperties',dict(task_id=number,properties=[target_property,'useGlobalVariable','globalVariableName']))
        confirm=self.call('readProperties',dict(task_id=number,properties=properties))
        if confirm!=value:raise ValueError('读取期间所选定点的身份或类型已变化，请重新点选。')
        value.update(target_value)
        target=value.get(target_property)
        if not isinstance(target,list):raise ValueError('所选步骤没有可读取的定点目标。')
        return dict(value,type='move',move_target_type=kind,target=target)

    def workflow_points(self):
        try:return points(self.call('getProjectJson')),''
        except UnsupportedVizFunction:
            self.project_json_supported=False
            # Saved topology supplies discovery only. Never return saved targets
            # as live data: read each target through the stock task-property API.
            from pathlib import Path
            from scene_project_reader import project_file,document
            root=Path(self.project);file=project_file(root.parent,root.name,'.viz')
            if file is None:return [],'当前版本通过步骤属性读取目标；请在 Viz 点选定点以读取未保存数值。'
            result=[];warnings=[]
            for item in points(document(file)):
                try:
                    value=self.current_move(item.get('task_id'),item['name'])
                    item.update(target=value['target'],target_type=value['move_target_type'],semantic={0:'关节角',1:'TCP',2:'工件位姿'}[value['move_target_type']],global_variable=value.get('globalVariableName','') if value.get('useGlobalVariable') else '')
                    result.append(item)
                except Exception as error:warnings.append(item['name']+'：'+str(error))
            return result,'兼容通道：列表按已保存结构发现，目标值逐项读取当前 Viz；新步骤可直接在 Viz 点选。'+(' 未读取：'+'；'.join(warnings) if warnings else '')

    def guard(self):
        import psutil
        if self.stub is None: raise ValueError('尚未连接 Viz。')
        if psutil.Process(self.pid).create_time() != self.created: raise ValueError('Viz 进程已变化，请重新连接。')
        path = self.call('getCurrentProjectPath', timeout=3).get('project_dir','')
        if not same_project(path, self.project):
            raise ValueError('Viz 已切换工程，场景跟随已暂停；请重新选择工程并连接。')

    def close(self):
        if self.channel: self.channel.close()
        self.channel = self.stub = None
        self.project = ''
        self.runtime_meshes.clear()
        self.scene_shapes.clear()
        self.robot_shape = None
        self.metadata_at = float('-inf')
        self.cached_config = self.cached_objects = self.cached_execution = None

    @staticmethod
    def shape_key(obj):
        # Pose/visibility change without mesh download; appearance/shape reload once.
        keys = ('3dobj_type','model_name','half_lengths','geometry','scale','model_scale')
        return json.dumps({k:obj[k] for k in keys if k in obj},sort_keys=True)

    @staticmethod
    def robot_key(g,c):
        return json.dumps([c.get('robot_type'), c.get('current_tool_index'), c.get('tcp_in_flange'), len(g.get('links',[])), c.get('tools')],sort_keys=True)

    def object_mesh(self,obj,known_mesh_token=None):
        if not obj.get('model_name') and obj.get('3dobj_type') == '3dobj':return None
        item=dict(id='scene:'+obj['guid'],name=obj.get('name','场景物体'),pose=obj.get('pose_in_world',obj.get('pose')),color=obj.get('geometry_color','#969da8'),opacity=float(obj.get('model_transparency',1)))
        if obj.get('3dobj_type')=='cuboid' and obj.get('half_lengths'):
            item['half_lengths']=obj['half_lengths']
            shape={k:obj.get(k) for k in ('3dobj_type','model_name','model_scale','scale','geometry','half_lengths')}
            item['mesh_token']=mesh_token([],[],shape)
        else:
            raw=self.call('getSceneObjectMesh',{'guid':obj['guid']},timeout=30)
            shape={k:obj.get(k) for k in ('3dobj_type','model_name','model_scale','scale','geometry','half_lengths')}
            item['mesh_token']=mesh_token(raw.get('vertices',[]),raw.get('indices',[]),shape)
            if item['mesh_token']!=known_mesh_token:
                item['mesh']=display_mesh(raw)
        return item

    def scene(self, on_mesh=None):
        self.guard()
        self.runtime_meshes.clear()
        objects = self.call('getSceneObjects')['scene_objects']
        geometry = self.call('getRobotGeometry')
        config = self.call('getRobotConfig')
        meshes = []
        def add(item):
            if on_mesh is None: meshes.append(item)
            else: on_mesh(item)
        for i, link in enumerate(geometry['links']):
            mesh = self.call('getLinkMesh', {'link':i}, timeout=20)
            add(dict(id='link:'+str(i), name='机器人 '+str(i), pose=link['pose'],
                color='#2264b1', opacity=1, mesh=display_mesh(mesh)))
        ee = self.call('getEndEffectorMesh', timeout=20) if config.get('current_tool_index',-1)>=0 else {}
        if ee.get('vertices'):
            add(dict(id='ee',name='当前末端工具',pose=geometry['ee_pose'],
                color='#707e89',opacity=1,mesh=display_mesh(ee)))
        warnings = []
        self.scene_shapes.clear()
        for obj in objects:
            if obj.get('visible') is False or float(obj.get('model_transparency',1))<=0:continue
            try:
                item=self.object_mesh(obj)
                if item is not None:
                    add(item)
                    self.scene_shapes[obj['guid']]=self.shape_key(obj)
            except Exception as e:warnings.append(obj.get('name','场景物体')+': '+str(e)[:200])
        self.guard()
        if self.call('getRobotConfig').get('current_tool_index') != config.get('current_tool_index'):
            raise ValueError('读取模型期间 Viz 切换了工具，请刷新场景。')
        self.robot_shape=self.robot_key(geometry,config)
        execution=self.call('getExecutionState',timeout=3)
        self.cached_config,self.cached_objects,self.cached_execution=config,objects,execution
        self.metadata_at=time.monotonic()
        return dict(meshes=meshes, geometry=geometry, config=config, warnings=warnings, scene_objects=objects, execution=execution)

    def poll(self, metadata_ms=0, compact=False):
        started=time.perf_counter()
        self.guard()
        geometry = self.call('getRobotGeometry', timeout=3)
        assets = []
        for obj in geometry.get('runtime_workobjects', []):
            name = obj.get('workobject_config_name', '')
            key = 'model:'+name if name else json.dumps(obj.get('geometry',{}), sort_keys=True)
            obj['gzc_mesh_key'] = key
            if key in self.runtime_meshes: continue
            item = dict(id=key, pose=[0,0,0,1,0,0,0], color='#53a9d0',opacity=0.8)
            if name:
                item['mesh'] = display_mesh(self.call('getWorkobjectMesh', {'name':name}, timeout=10))
            elif obj.get('geometry',{}).get('type') == 3:
                item['half_lengths'] = [x/2 for x in obj['geometry']['dimension']]
            else: continue
            assets.append(item)
            self.runtime_meshes.add(key)
        metadata_due=self.cached_config is None or metadata_ms<=0 or (time.monotonic()-self.metadata_at)*1000>=metadata_ms
        if metadata_due:
            objects=self.call('getSceneObjects',timeout=3).get('scene_objects',[])
            config=self.call('getRobotConfig',timeout=3)
        else:
            objects,config=self.cached_objects,self.cached_config
        revision=self.robot_key(geometry,config)
        scene_meshes=[]
        warnings=[]
        if metadata_due:
            active={o['guid'] for o in objects}
            self.scene_shapes={k:v for k,v in self.scene_shapes.items() if k in active}
            for obj in objects:
                if obj.get('visible') is False or float(obj.get('model_transparency',1))<=0:continue
                key=self.shape_key(obj)
                if self.scene_shapes.get(obj['guid'])==key:continue
                try:
                    item=self.object_mesh(obj)
                    if item is not None:
                        scene_meshes.append(item)
                        self.scene_shapes[obj['guid']]=key
                except Exception as e:warnings.append(obj.get('name','场景物体')+': '+str(e)[:200])
            execution=self.call('getExecutionState',timeout=3)
            self.cached_config,self.cached_objects,self.cached_execution=config,objects,execution
            self.metadata_at=time.monotonic()
        else:execution=self.cached_execution
        self.guard()
        result=dict(geometry=geometry,runtime_meshes=assets,scene_meshes=scene_meshes,
            reload_required=self.robot_shape is not None and self.robot_shape!=revision,
            timing=dict(read_ms=(time.perf_counter()-started)*1000,metadata_update=metadata_due))
        if metadata_due or not compact:result.update(scene_objects=objects,execution=execution,config=config,warnings=warnings)
        return result

    def selected(self, selection):
        self.guard()
        if selection.get('pid') != self.pid: raise ValueError('步骤事件来自其他 Viz 进程。')
        ticks=int(selection.get('created_ticks',0))
        created=(ticks-621355968000000000)/10000000
        if abs(created-self.created)>.02: raise ValueError('步骤事件的 Viz 进程已变化。')
        try:project=self.call('getProjectJson')
        except UnsupportedVizFunction:
            self.project_json_supported=False
            native=selection.get('native_pose')
            if native:
                number,name=selection.get('task_number'),selection.get('name')
                seen=self.call('readProperties',dict(task_id=number,properties=['objectName','taskID','isJps','isTcp','xOffset','yOffset','zOffset']))
                if seen.get('objectName')!=name or seen.get('taskID')!=number or type(seen.get('isJps')) is not bool or type(seen.get('isTcp')) is not bool:
                    raise ValueError('Viz 未确认原生定点身份与类型。')
                kind=0 if seen['isJps'] else 1 if seen['isTcp'] else 2
                shown=native.get('values')
                if native.get('kind')!=kind or not isinstance(shown,list) or (len(shown)!=7 if kind else not 2<=len(shown)<=12) or any(
                    type(x) not in (int,float) or not math.isfinite(x) for x in shown):
                    raise ValueError('Viz 的界面目标和实时步骤类型不一致。')
                if kind==0:
                    self.guard()
                    return dict(name=name, path=name, task_number=number, guid='', target_type=0,
                                semantic='关节角', coordinate_frame='joint_configuration',
                                status='ready', display_values=shown, units=['Viz 显示单位']*len(shown),
                                source='native_displayed_target', message='Viz 当前参数区显示值，按界面精度读取。')
                task=dict(seen,type='move',move_target_type=kind,target=[x/1000 for x in shown[:3]]+shown[3:])
                result=selected_target(dict(mission=task),{},selection)
                result.update(source='native_displayed_target',message='Viz 当前参数区显示值，按界面精度读取。')
                self.guard()
                return result
            current=self.current_move(selection.get('task_number'),selection.get('name'))
            project=dict(mission=current)
        result=selected_target(project,self.call('getRobotConfig'),selection)
        self.guard()
        return result


def main():
    global _request_id
    reader = Reader()
    failures = None
    sample_sequence = 0
    try:
        for line in sys.stdin:
            command = {}
            try:
                command = json.loads(line)
                _request_id = command.get('request_id',0)
                action = command.get('action')
                if action == 'exit': break
                if action == 'attach':
                    if failures is not None:
                        failures.close()
                        failures = None
                    emit('attached', **reader.attach(command.get('project',''), int(command.get('pid',0)),allow_points_only=True))
                elif action == 'scene':
                    emit('scene_begin', count=0)
                    scene = reader.scene(on_mesh=lambda mesh:emit('mesh',item=mesh))
                    sample_sequence += 1
                    emit('scene_ready', sample_sequence=sample_sequence, geometry=scene['geometry'],config=scene['config'], scene_objects=scene['scene_objects'],execution=scene['execution'],warnings=scene['warnings'])
                elif action == 'poll':
                    sample = reader.poll(max(0,min(2000,float(command.get('metadata_ms',0)))), compact=bool(command.get('compact',False)))
                    sample_sequence += 1
                    emit('frame', sample_sequence=sample_sequence, **sample)
                elif action == 'points':
                    reader.guard();current,warning=reader.workflow_points();emit('points',points=current,message=warning)
                elif action == 'selected_target':
                    try: result=reader.selected(command.get('selection',{}))
                    except Exception as e: result=dict(status='unavailable',message=str(e))
                    emit('selected_target',selection_request_id=command.get('selection_request_id',0),
                         selection=command.get('selection',{}),result=result)
                elif action == 'records':
                    reader.guard();emit('records', **reader.call('getVisionRecords'))
                elif action == 'record':
                    reader.guard()
                    emit('record', request=command, data=reader.call('getVisionRecordPoses',
                        {k:command[k] for k in ('vision_name','date','timestamp') if k in command}))
                elif action == 'failure_diagnostics':
                    try:
                        if failures is None:
                            from desktop_viz_failures import DesktopVizFailures
                            failures = DesktopVizFailures(reader)
                        emit('failure_diagnostics', **failures.poll())
                    except Exception as e:
                        emit('failure_diagnostics', issues=[], message='当前 Viz 诊断暂不可读：'+str(e)[:220])
                elif action == 'detach': reader.close();emit('detached')
                else: raise ValueError('不支持的只读操作。')
            except Exception as e: emit('error', message=str(e), action=command.get('action') if isinstance(command,dict) else '')
    finally:
        if failures is not None:
            failures.close()
        reader.close()

def local_project(pid, models=False):
    """Resolve the project of one known Viz process without attaching to equipment."""
    from concurrent.futures import ThreadPoolExecutor
    import grpc
    import psutil
    from unified_service.json_service_pb2 import JsonStub

    process = psutil.Process(pid)
    if process.name().lower() != 'mmind_viz.exe':
        raise ValueError('Viz 进程已变化。')
    ports = {c.laddr.port for c in process.connections('tcp') if c.status == psutil.CONN_LISTEN}

    def probe(port):
        with grpc.insecure_channel('127.0.0.1:%d' % port) as channel:
            reader = Reader()
            reader.stub = JsonStub(channel)
            try:
                result = reader.call('getCurrentProjectPath', timeout=1)
                if isinstance(result.get('project_dir'), str):
                    if models and result['project_dir']:
                        rows=reader.call('getSceneObjects', timeout=2).get('scene_objects', [])
                        objects=[{k:row.get(k,'') for k in ('name','model_path','model_name')} for row in rows]
                        return json.dumps(dict(project=result['project_dir'],objects=objects),sort_keys=True)
                    return result['project_dir']
                # The stock executor acknowledges the request but has no project.
                # An unrelated local service returns {}, not this explicit response.
                if result == {'error_msg': ''}:
                    return ''
                return None
            except (grpc.RpcError, ValueError):
                return None

    with ThreadPoolExecutor(max_workers=8) as pool:
        paths = {path for path in pool.map(probe, ports) if isinstance(path, str)}
    opened = [path for path in paths if path]
    if len(opened) == 1:
        return opened[0]
    if not opened and '' in paths:
        return ''
    raise ValueError('无法唯一核对该 Viz 实例的工程。')


if __name__ == '__main__':
    if len(sys.argv) == 3 and sys.argv[1] in ('--local-project','--local-models'):
        try:
            if sys.argv[1]=='--local-models':
                emit('result', **json.loads(local_project(int(sys.argv[2]),True) or '{}'))
            else:
                emit('result', project=local_project(int(sys.argv[2])))
        except Exception as error:
            emit('error', message=str(error))
            sys.exit(1)
    else:
        main()

