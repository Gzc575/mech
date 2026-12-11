"""Robot pose workbench. FK/IK previews run only in an owned blank Viz session.

The source session has one permitted mutation: explicit apply -> setJointPositions.
No IO, robot driver, run, save, tool selection or source project writes are exposed.
Internal units: metres, radians, [x,y,z,qw,qx,qy,qz].
"""
import copy
import json
import math
import os
import re
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import uuid
sys.path.insert(0, str(Path(__file__).resolve().parent))
from gzc_storage import cache_path
from viz_scene_reader import Reader, normalized, points, UnsupportedVizFunction
from gzc_correction import matrix, mul, inverse, pose


def rpc(reader, function, params=None, timeout=8):
    from unified_service.json_msg_defs_pb2 import Request
    raw = reader.stub.call(Request(msg=json.dumps(dict(params or {}, function=function))), timeout=timeout).msg
    return json.loads(raw) if raw and raw.strip() else {}


def valid_joints(values, config):
    values = [float(x) for x in values]
    if len(values) != config['dof'] or not all(math.isfinite(x) for x in values):
        raise ValueError('关节数量或数值不正确。')
    lo, hi = config['soft_limits_lower'], config['soft_limits_upper']
    for i, (v, a, b) in enumerate(zip(values, lo, hi)):
        if v < a-1e-8 or v > b+1e-8:
            raise ValueError('J%d 超出当前 Viz 机器人软限位。' % (i+1))
    return values


class MultiInstancePreference:
    """Temporarily allow the approved preview instance; restore just our setting.

    Preserve concurrent edits to all other keys. This is a normal application
    preference, not a license/security override. A failed license still fails.
    """
    def __init__(self): self.edits=[]
    def enable(self):
        base=Path(os.environ.get('APPDATA',str(Path.home()/'AppData/Roaming')))/'Mmind'
        for name in ('Mmind2.ini','Viz2.ini'):
            path=base/name
            if not path.exists():continue
            original=path.read_bytes();text=original.decode('utf-8-sig')
            match=re.search(r'^allowMultipleAppInstances=(.*)$',text,re.M)
            if match and match.group(1).strip().lower()=='true':continue
            modified=re.sub(r'^allowMultipleAppInstances=.*$', 'allowMultipleAppInstances=true',text,flags=re.M) if match else text.replace('[General]','[General]\nallowMultipleAppInstances=true',1)
            if modified==text:continue
            path.write_text(modified,encoding='utf8')
            self.edits.append((path,original,modified.encode('utf8'),match.group(0) if match else None))
    def restore(self):
        for path,original,modified,oldline in self.edits:
            try:
                current=path.read_bytes()
                if current==modified:path.write_bytes(original)
                else:
                    text=current.decode('utf-8-sig')
                    text=re.sub(r'^allowMultipleAppInstances=true\r?\n?',(oldline+'\n') if oldline else '',text,count=1,flags=re.M)
                    path.write_text(text,encoding='utf8')
            except OSError:pass
        self.edits=[]


def error_vector(actual, target):
    """Spatial translation + logarithm of target_R actual_R^T (radians)."""
    import numpy as np
    a, b = np.asarray(actual), np.asarray(target)
    r = b[:3, :3] @ a[:3, :3].T
    angle = math.acos(float(np.clip((np.trace(r)-1)/2, -1, 1)))
    v = np.array([r[2, 1]-r[1, 2], r[0, 2]-r[2, 0], r[1, 0]-r[0, 1]])
    if angle < 1e-7:
        v *= 0.5
    elif math.pi-angle < 1e-5:
        w, vectors = np.linalg.eigh((r+np.eye(3))/2)
        v = vectors[:, np.argmax(w)]*angle
    else:
        v *= angle/(2*math.sin(angle))
    return np.r_[b[:3, 3]-a[:3, 3], v]


def numerical_ik(fk, target, seed, lower, upper, deadline_seconds=12):
    """Damped least squares using native Viz FK, near the current seed.

    Not an enumeration of all IK branches. Every accepted solution is checked by FK.
    Supports prismatic axes because perturbations are in native joint units.
    """
    import numpy as np
    q = np.clip(np.asarray(seed, dtype=float), lower, upper)
    lo, hi = np.asarray(lower), np.asarray(upper)
    began = time.monotonic()
    for iteration in range(65):
        if time.monotonic()-began > deadline_seconds:
            break
        a = fk(q.tolist())
        e = error_vector(a, target)
        if np.linalg.norm(e[:3]) < 0.0001 and np.linalg.norm(e[3:]) < 0.0003:
            return q.tolist(), iteration, float(np.linalg.norm(e[:3])), float(np.linalg.norm(e[3:]))
        jac = np.empty((6, len(q)))
        for j in range(len(q)):
            dq = min(0.0001, max(1e-7, float(hi[j]-lo[j])*1e-5))
            if q[j]+dq > hi[j]: dq = -dq
            probe = q.copy(); probe[j] += dq
            jac[:, j] = -error_vector(fk(probe.tolist()), a)/dq
        # Translation and rotation are both scaled consistently in metres / radians.
        damping = 0.002
        step = jac.T @ np.linalg.solve(jac @ jac.T + damping**2*np.eye(6), e)
        peak = float(np.max(np.abs(step)))
        if peak > 0.18: step *= 0.18/peak
        old_cost = float(e @ e)
        improved = False
        for fraction in (1, .4, .15):
            candidate = np.clip(q+fraction*step, lo, hi)
            trial = error_vector(fk(candidate.tolist()), target)
            if float(trial @ trial) < old_cost:
                q = candidate; improved = True; break
        if not improved: break
    raise ValueError('从当前姿态未找到满足精度的关节解。可换一个参考关节姿态后重试；这不代表已穷举所有逆解。')


def sanitized_project(project, robot_type, config=None, geometry=None):
    robots = [x for x in project.get('robots', []) if x.get('robot_type') == robot_type]
    if not robots and config is not None and geometry is not None:
        # getProjectJson omits scene-level robot definitions in this Viz build.
        # Reconstruct only the robot from the authoritative live read-only APIs.
        robots = [dict(robot_type=robot_type, robot_name=config.get('robot_name',robot_type),
                       guid=str(uuid.uuid4()), pose=geometry['robot_base_pose'],
                       softLimits=[config['soft_limits_lower_display'], config['soft_limits_upper_display']])]
    if len(robots) != 1: raise ValueError('当前机器人模型不唯一，无法建立独立计算副本。')
    return dict(robots=copy.deepcopy(robots), scene_objects=[], keep_exec_state=False,
                robot_server={'ip': '127.0.0.1'},
                euler_angles_convention=project.get('euler_angles_convention', 'XYZ_STATIC_RX,RY,RZ'),
                project_created_version='2.2.0', project_modified_version='2.2.0',
                mission=dict(type='procedure', objectName='MECH-GZC 独立计算', guid=str(uuid.uuid4()),
                             taskID=0, tasks=[], transitions=[],
                             entry=dict(type='procedure_entry', guid=str(uuid.uuid4()), taskID=1)))


class Session:
    def __init__(self, emit):
        self.emit = emit
        self.source = Reader(); self.clone = Reader()
        self.process = None; self.temp = None; self.preview_id = 0
        self.last_preview = None; self.held = None; self.config = None
        self.multi=MultiInstancePreference()

    def attach(self, project='', pid=0):
        self.close()
        data = self.attach_source(project,pid)
        if data['execution'].get('running'): raise ValueError('请先停止 Viz 流程，再连接位姿工作台。')
        self.config = data['config']; self.source_geometry = data['geometry']
        self.baseline_q = data['geometry']['joint_positions']
        self.tool = matrix(self.config['tcp_in_flange'])
        self.base = matrix(data['geometry']['robot_base_pose'])
        try:project_json = self.source.call('getProjectJson')
        except UnsupportedVizFunction:
            convention=self.config.get('euler_convention')
            if not convention:raise ValueError('当前 Viz 未提供机器人的欧拉角约定，不能猜测独立预览配置。')
            project_json=dict(euler_angles_convention=convention)
        import cbor2
        self.temp = tempfile.TemporaryDirectory(prefix='MECH_GZC_robot_',dir=str(cache_path('robot_preview')))
        folder = Path(self.temp.name)
        (folder/(folder.name+'.viz')).write_bytes(cbor2.dumps(sanitized_project(project_json, self.config['robot_type'], self.config, data['geometry'])))
        self.emit('status', message='正在启动独立 Viz 计算副本，首次连接需要稍候…')
        exe = __import__('psutil').Process(self.source.pid).exe()
        self.log = open(folder/'viz_preview.log', 'wb')
        self.multi.enable()
        self.process = subprocess.Popen([exe, '--workstation-host', '--show-mode', '1'], cwd=str(Path(exe).parent),
            stdin=subprocess.DEVNULL, stdout=self.log, stderr=self.log, creationflags=subprocess.CREATE_NO_WINDOW)
        end = time.monotonic()+60
        connected = False
        while time.monotonic() < end:
            if self.process.poll() is not None: raise ValueError('独立 Viz 启动失败，请检查软件许可或版本。')
            # Hub registration names can collide between simultaneous Viz
            # sessions. Probe only sockets owned by this exact child process.
            import psutil,grpc
            from unified_service.json_service_pb2 import JsonStub
            owned=psutil.Process(self.process.pid)
            ports=sorted({c.laddr.port for c in owned.connections('tcp') if c.status==psutil.CONN_LISTEN})
            for port in ports:
                channel=grpc.insecure_channel('127.0.0.1:%d' % port, options=(('grpc.max_receive_message_length', 256*1024*1024),))
                self.clone.channel,self.clone.stub=channel,JsonStub(channel)
                self.clone.pid,self.clone.created=self.process.pid,owned.create_time()
                try:
                    opened=rpc(self.clone,'openProject',{'project_dir':str(folder)},timeout=30)
                    if opened.get('ok') is not True:continue
                    self.clone.project=str(folder)
                    self.clone.guard();connected=True;break
                except Exception:pass
                finally:
                    if not connected:channel.close();self.clone.channel=self.clone.stub=None
            if connected:break
            time.sleep(.25)
        self.multi.restore()
        if not connected:
            self.log.flush()
            diagnostic=cache_path('logs')/'robot_preview_startup.log'
            diagnostic.parent.mkdir(parents=True,exist_ok=True)
            diagnostic.write_bytes((folder/'viz_preview.log').read_bytes())
            raise ValueError('独立 Viz 计算服务启动超时，请检查许可及通信组件。诊断：'+str(diagnostic))
        clone_config = self.clone.call('getRobotConfig')
        if clone_config['robot_type'] != self.config['robot_type']: raise ValueError('计算副本机器人型号不一致。')
        self.clone_tool = matrix(clone_config['tcp_in_flange'])
        _,native_flange=self.flange_geometry(self.baseline_q)
        source_flange=mul(matrix(data['geometry']['tcp_pose']),inverse(self.tool))
        baseline_error=error_vector(native_flange,source_flange)
        if sum(x*x for x in baseline_error)>1e-10:
            raise ValueError('计算副本与当前 Viz 的正解不一致。可能包含额外轴或专用模型配置，本次不开放应用。')
        self.reference = data
        self.emit('attached', config=self.config, project=data['project'], pid=self.source.pid,
                  points=data['points'], clone_pid=self.process.pid, created=self.source.created)
        g = data['geometry']
        for i, link in enumerate(g['links']):
            self.emit('mesh', item=dict(id='link:'+str(i), pose=link['pose'], color='#3E82B4', opacity=1,
                                       mesh=self.source.call('getLinkMesh', {'link':i}, timeout=20)))
        ee = self.source.call('getEndEffectorMesh', timeout=20) if self.config.get('current_tool_index',-1)>=0 else {}
        if ee.get('vertices'):
            self.emit('mesh', item=dict(id='ee', pose=g.get('ee_pose',g['tcp_pose']), color='#ADB8C2', opacity=1, mesh=ee))
        objects = g.get('runtime_workobjects', [])
        base_tcp = mul(inverse(self.base), matrix(g['tcp_pose']))
        self.available_held = []
        for obj in objects:
            if obj.get('workobject_in_robot'):
                relation = mul(inverse(base_tcp), matrix(obj['workobject_in_robot']))
                self.available_held.append(dict(name=obj.get('workobject_config_name','持有工件'), relation=pose(relation)))
        self.emit('relations', items=self.available_held)
        self.preview_joints(self.baseline_q)

    def attach_source(self, project, pid):
        if not pid:return self.source.attach(project)
        import grpc,psutil
        from unified_service.json_service_pb2 import JsonStub
        process=psutil.Process(pid)
        if process.name().lower()!='mmind_viz.exe':raise ValueError('所选进程不是 Viz，请重新选择。')
        for port in sorted({c.laddr.port for c in process.connections('tcp') if c.status==psutil.CONN_LISTEN}):
            channel=grpc.insecure_channel('127.0.0.1:%d'%port,options=(('grpc.max_receive_message_length',256*1024*1024),))
            self.source.channel,self.source.stub=channel,JsonStub(channel)
            accepted=False
            try:
                path=self.source.call('getCurrentProjectPath',timeout=2).get('project_dir','')
                if not path or (project and normalized(path)!=normalized(project)):continue
                self.source.pid,self.source.created,self.source.project=pid,process.create_time(),path
                self.source.guard()
                current_points,point_warning=self.source.workflow_points()
                data=dict(pid=pid,project=path,config=self.source.call('getRobotConfig'),
                            geometry=self.source.call('getRobotGeometry'),execution=self.source.call('getExecutionState'),
                            points=current_points,points_warning=point_warning)
                accepted=True
                return data
            except Exception:pass
            finally:
                if not accepted:self.source.close()
        self.source.close()
        raise ValueError('所选 Viz 没有可读取的已打开工程。请确认工程已经打开、通信服务可用。')

    def owned_call(self, function, params):
        if not self.process or self.process.poll() is not None: raise ValueError('独立计算副本已关闭，请重新连接。')
        if self.clone.pid != self.process.pid or function != 'setJointPositions': raise ValueError('拒绝计算副本范围以外的调用。')
        return rpc(self.clone, function, params)

    def flange_geometry(self, q):
        self.owned_call('setJointPositions', {'joint_positions':valid_joints(q,self.config)})
        g = self.clone.call('getRobotGeometry')
        # Clone has no tool; subtract even a non-identity default tool explicitly.
        flange_world = mul(matrix(g['tcp_pose']), inverse(self.clone_tool))
        return g, flange_world

    def result(self, g, flange_world):
        g['ee_pose'] = pose(flange_world)
        g['tcp_pose'] = pose(mul(flange_world, self.tool))
        base_flange = mul(inverse(self.base), flange_world)
        base_tcp = mul(base_flange, self.tool)
        result = dict(geometry=g, flange=pose(base_flange), tcp=pose(base_tcp),
                      workpiece=pose(mul(base_tcp,self.held)) if self.held is not None else None,
                      relation=pose(self.held) if self.held is not None else None)
        self.preview_id += 1
        result['preview_id'] = self.preview_id
        self.last_preview = copy.deepcopy(result)
        self.emit('preview', **result)
        return result

    def preview_joints(self, q):
        self.clone.guard()
        g,f = self.flange_geometry(q)
        return self.result(g,f)

    def preview_pose(self, kind, values, pick_relation=None):
        target = matrix(values)
        held = self.held if pick_relation is None else matrix(pick_relation)
        if kind == 'workpiece':
            if held is None: raise ValueError('请先读取 Viz 持有工件，或填写工件在 TCP 下的抓取关系。')
            target = mul(target,inverse(held))
        elif kind not in ('tcp','flange'): raise ValueError('位姿类型不正确。')
        target_flange_world = mul(self.base,target) if kind=='flange' else mul(mul(self.base,target),inverse(self.tool))
        self.clone.guard()
        seed = self.last_preview['geometry']['joint_positions']
        previous_held = self.held
        def fk(q): return self.flange_geometry(q)[1]
        try:
            q, iterations, pe, re = numerical_ik(fk,target_flange_world,seed,
                self.config['soft_limits_lower'],self.config['soft_limits_upper'])
            self.held = held
            result = self.preview_joints(q)
            self.emit('status', message='逆解完成：位置误差 %.3f mm，角度误差 %.4f°；以当前姿态为参考，未做碰撞检查。' % (pe*1000, math.degrees(re)))
            return result
        except Exception:
            self.held = previous_held
            self.flange_geometry(seed)
            raise

    def relation(self, values):
        self.held = matrix(values) if values is not None else None
        return self.preview_joints(self.last_preview['geometry']['joint_positions'])

    def apply(self, preview_id):
        if not self.last_preview or preview_id != self.preview_id or self.last_preview['preview_id']!=self.preview_id: raise ValueError('预览已经变化，请重新检查后应用。')
        self.source.guard()
        if self.source.call('getExecutionState').get('running'): raise ValueError('Viz 正在执行，本次未应用。')
        cfg = self.source.call('getRobotConfig'); g = self.source.call('getRobotGeometry')
        if cfg['robot_type'] != self.config['robot_type'] or cfg['tcp_in_flange'] != self.config['tcp_in_flange'] or cfg['current_tool_index'] != self.config['current_tool_index'] or g['robot_base_pose'] != self.source_geometry['robot_base_pose']:
            raise ValueError('Viz 的机器人、工具或基座已改变，请重新连接读取。')
        if max(abs(a-b) for a,b in zip(g['joint_positions'],self.baseline_q)) > 1e-5:
            raise ValueError('Viz 姿态已在其他位置改变，请先重新读取 Viz，避免覆盖新姿态。')
        q = valid_joints(self.last_preview['geometry']['joint_positions'],cfg)
        rpc(self.source,'setJointPositions',{'joint_positions':q})
        readback = self.source.call('getRobotGeometry')
        self.baseline_q = readback['joint_positions']
        if max(abs(a-b) for a,b in zip(self.baseline_q,q)) > 1e-6: raise ValueError('Viz 仿真关节读回与目标不一致，请检查当前 Viz 状态。')
        self.emit('applied', message='已更新 Viz 仿真机器人；未保存工程。', geometry=readback)

    def close(self):
        self.multi.restore()
        self.source.close();self.clone.close()
        if self.process:
            self.process.terminate()
            try:self.process.wait(timeout=5)
            except subprocess.TimeoutExpired:self.process.kill();self.process.wait(timeout=3)
            self.process = None
        if getattr(self,'log',None):self.log.close();self.log=None
        if self.temp:
            try:self.temp.cleanup()
            except OSError:pass
            self.temp = None
        self.last_preview = None; self.held = None


def main():
    request_id=0
    def emit(event,**values):print(json.dumps(dict(event=event,request_id=request_id,**values),ensure_ascii=False,separators=(',',':')),flush=True)
    session=Session(emit)
    try:
        for line in sys.stdin:
            cmd={}
            try:
                cmd=json.loads(line);request_id=cmd.get('request_id',0);action=cmd.get('action')
                if action=='exit':break
                if action=='attach':session.attach(cmd.get('project',''),int(cmd.get('pid',0)))
                elif action=='joints':session.preview_joints(cmd['values'])
                elif action=='pose':session.preview_pose(cmd['kind'],cmd['values'],cmd.get('pick_relation'))
                elif action=='relation':session.relation(cmd.get('values'))
                elif action=='apply':session.apply(int(cmd['preview_id']))
                elif action=='detach':session.close();emit('detached')
                else:raise ValueError('不支持的位姿操作。')
            except Exception as e:
                if cmd.get('action')=='attach':session.close()
                elif cmd.get('action') in ('joints','pose','relation'):session.preview_id+=1
                message=str(e)
                if 'UNAVAILABLE' in message or 'Connection refused' in message:
                    message='当前 Viz 通信服务不可用。请确认 Viz 已打开工程，通信组件已启动。'
                elif isinstance(e,json.JSONDecodeError):
                    message='Viz 没有返回有效工程数据。请先在 Viz 打开工作站工程，再读取。'
                emit('error',message=message,action=cmd.get('action',''))
    finally:session.close()

if __name__=='__main__':main()
