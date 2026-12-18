"""One desktop RL session. The only Viz mutation is a user-initiated display pose."""
import hashlib
import ipaddress
import json
import math
from pathlib import Path
import socket
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))
from vision_sim_points import flow_steps, load_graph


def tcp_pose(fields):
    # Mech-Mind 102 already supplies TCP (mm/deg). ROKAE SetRobABC uses fixed X,Y,Z.
    x,y,z,a,b,c = map(float,fields)
    if not all(map(math.isfinite,(x,y,z,a,b,c))):
        raise ValueError('视觉 TCP 数值无效')
    a,b,c = (math.radians(v)/2 for v in (a,b,c))
    ca,cb,cc = map(math.cos,(a,b,c))
    sa,sb,sc = map(math.sin,(a,b,c))
    return [x/1000,y/1000,z/1000,ca*cb*cc+sa*sb*sc,sa*cb*cc-ca*sb*sc,
            ca*sb*cc+sa*cb*sc,ca*cb*sc-sa*sb*cc]


class Vision:
    def __init__(self, q):
        ip=ipaddress.IPv4Address(q['ip'])
        if ip.is_multicast or ip.is_unspecified or ip.is_reserved:
            raise ValueError('请核对 Vision IPv4')
        self.timeout=int(q['timeout'])
        port=int(q['port'])
        if not 1<=port<=65535 or not 1<=self.timeout<=65535:
            raise ValueError('请核对 Vision 端口和超时')
        self.jobs={j['name']:int(q['job'][str(j['job'])]) for j in q['jobs']}
        if len(set(self.jobs.values()))!=len(self.jobs) or not all(1<=i<=999 for i in self.jobs.values()):
            raise ValueError('Vision 工程编号无效或重复')
        self.sock=socket.create_connection((str(ip),port),timeout=min(8,self.timeout))
        self.stream=self.sock.makefile('rb')
        self.fresh={}

    def exchange(self, cmd, *fields):
        data=','.join(map(str,(cmd,*fields)))+'\r'
        self.sock.settimeout(self.timeout)
        self.sock.sendall(data.encode('ascii'))
        buf=bytearray()
        deadline=time.monotonic()+self.timeout
        while len(buf)<65536:
            left=deadline-time.monotonic()
            if left<=0:
                raise ValueError('Vision 回包超时')
            self.sock.settimeout(left)
            ch=self.stream.read(1)
            if not ch:
                raise ValueError('Vision 已断开')
            if ch in (b'\r',b'\n'):
                if buf:
                    break
            else:
                buf.extend(ch)
        else:
            raise ValueError('Vision 回包过长')
        row=buf.decode('ascii').strip().rstrip(',').split(',')
        if len(row)<2 or int(row[0])!=cmd:
            raise ValueError('Vision 应答指令不匹配')
        return row

    def trigger(self, service):
        q=self.axes
        if len(q)!=6 or not all(map(math.isfinite,q)):
            raise ValueError('缺少拍照时仿真六轴')
        row=self.exchange(101,self.jobs[service],0,3,*(format(math.degrees(x),'.3f') for x in q))
        if int(row[1])!=1102:
            raise ValueError('Vision 触发失败 '+str(row[1]))

    def read(self, service):
        poses=[]
        for _ in range(128):
            row=self.exchange(102,self.jobs[service])
            if int(row[1])==1002 and not poses:
                break
            if int(row[1])!=1100 or len(row)<5:
                raise ValueError('Vision 取点失败 '+str(row[1]))
            last,count=map(int,row[2:4])
            if (last not in (0,1) or not 0<=count<=50 or len(row)!=5+8*count
                    or len(poses)+count>128 or (not last and not count)):
                raise ValueError('Vision 分包数或点位字段无效')
            poses.extend(tcp_pose(row[i:i+6]) for i in range(5,len(row),8))
            if last:
                break
        else:
            raise ValueError('Vision 分包超限')
        self.fresh[service]=poses
        return poses


def local_result(reply, name, request):
    if not isinstance(reply,dict) or reply.get('vision_name')!=name:
        raise ValueError('Vision 返回了其他工程或无效结果')
    status=reply.get('exec_result',{})
    if not isinstance(status,dict):
        raise ValueError('Vision 执行状态无效')
    code=status.get('error_code')
    if code not in (None,'',0,'0','CV-E0000') or status.get('details') or reply.get('error'):
        raise ValueError(f"{name} · {code or '执行失败'} · {status.get('details') or reply.get('error') or 'Vision 未提供错误详情'}")
    if reply.get('requestId')!=request:
        raise ValueError(name+' · 结果与本次请求不匹配')
    # 2.2.2 may finish a branch with no ProcedureOut. Accept only a
    # correlated completed job, never an incomplete packet or moves-only job.
    if ('poses' not in reply and code=='CV-E0000' and type(reply.get('job_id')) is int
            and type(reply.get('noCloudInRoi')) is bool and 'moves' not in reply
            and set(reply)<=set(('vision_name','exec_result','job_id','requestId','stepInfo','noCloudInRoi'))):
        return []
    poses=reply.get('poses')
    if not isinstance(poses,list) or len(poses)>5000 or any(
            not isinstance(p,list) or len(p)!=7 or
            not all(type(x) in (float,int) and math.isfinite(x) for x in p)
            or abs(sum(x*x for x in p[3:])-1)>.001 for p in poses):
        raise ValueError(name+' · Vision 缺少有效的位姿列表')
    return poses


class Exposure:
    """Subscribe only for a single local capture, scoped by project and request."""
    def __init__(self,hub,name,request):
        import threading
        from unified_service.json_service import JsonService, start_server
        self.event=event=threading.Event()
        class Watch(JsonService):
            def call(self,req,context):
                from unified_service.json_msg_defs_pb2 import Reply
                data=json.loads(req.msg)
                if (data.get('function')=='event' and data.get('requestId')==request
                        and data.get('project_name')==name):
                    event.set()
                return Reply(msg=b'{}')
        self.hub=hub
        self.name='gzc_capture_'+request
        self.server,port=start_server(Watch(),'127.0.0.1:0')
        try:
            hub.register_service('event',self.name,port,{'event_names':['vision_capture_finished']},timeout=2)
        except Exception:
            self.server.stop(0)
            raise

    def close(self):
        try:
            self.hub.unregister_service(self.name,timeout=2)
        finally:
            self.server.stop(0)


class LocalVision:
    tcp=False

    def __init__(self,q):
        self.root=Path(q['project']).resolve().parent
        self.identity=None
        self.mapping={j['name']:int(q['job'][str(j['job'])]) for j in q['jobs']}
        self.timeout=int(q['timeout'])
        if not 1<=self.timeout<=65535 or len(set(self.mapping.values()))!=len(self.mapping):
            raise ValueError('请核对 Vision 超时和工程登记号')
        self.fresh={}
        self.pending={}

    def discover(self,name):
        import psutil
        from unified_service.caller import HubCaller, ServiceCaller
        from station_workpiece_runtime import StationTransport
        from open_station_projects import solution_root

        user=psutil.Process().username()
        hub=HubCaller(address='127.0.0.1:5308')
        def ports(service,kind=None):
            return {int(x['port']) for x in hub.find_services_by_name(service,timeout=2)
                    if x.get('ip')=='127.0.0.1' and (not kind or x.get('type')==kind)}
        def ensure_running():
            if not any((p.info['name'] or '').lower()=='mmind_vision.exe' and p.info['username']==user
                       for p in psutil.process_iter(['name','username'])):
                raise ConnectionError('本机 Vision 未启动，请打开方案 '+str(self.root))
        try:
            apps=ports('Mech-Vision')
        except Exception:
            ensure_running()
            raise
        # Query only owners of the registered listening ports on the hot path.
        pids={row.pid for row in psutil.net_connections(kind='tcp')
              if row.status=='LISTEN' and row.laddr.port in apps and row.pid}
        processes=[]
        for pid in pids:
            try:
                proc=psutil.Process(pid)
                if proc.name().lower()=='mmind_vision.exe' and proc.username()==user:
                    processes.append(proc)
            except psutil.NoSuchProcess:
                continue
        if not processes:
            ensure_running()
            raise ConnectionError('Vision 服务未就绪，请检查本机通信组件。')
        matches=[]
        roots=set()
        for proc in processes:
            listeners=StationTransport.ports(proc)
            for port in apps & listeners:
                app=ServiceCaller(address=f'127.0.0.1:{port}')
                state=json.loads(app.call('getAppStatus',{},timeout=2))
                root=solution_root((state.get('solution_info') or {}).get('path'))
                if root:
                    roots.add(root)
                    if Path(root)==self.root:
                        matches.append((proc,port,state))
        if not matches:
            if roots:
                raise ConnectionError(f'方案不匹配 · 场景 {self.root} · Vision {"、".join(sorted(roots))}。请打开同一方案，若场景来自副本请重新读取原 Viz。')
            raise ConnectionError('Vision 尚未加载方案，请打开 '+str(self.root))
        if len(matches)>1:
            raise ValueError('同一方案有多个 Vision 实例，请只保留一个。')
        proc,port,state=matches[0]
        if name not in (state.get('projects_id') or {}).values():
            raise ConnectionError(name+' · Vision 工程未加载，请在当前方案中打开该工程。')
        endpoints=ports(name,'vision3d') & StationTransport.ports(proc)
        if not endpoints:
            raise ConnectionError(name+' · 工程服务未就绪，请检查工程是否已加载。')
        if len(endpoints)>1:
            raise ValueError(name+' · 存在多个工程服务，已阻止重复拍照。')
        identity=(proc.pid,proc.create_time(),port)
        if self.pending and self.identity!=identity:
            raise ValueError('Vision 已重启，上一轮结果尚未取完，请重新运行。')
        return identity,hub,ServiceCaller(address=f'127.0.0.1:{endpoints.pop()}')

    def connect(self,name):
        # Retry read-only discovery only. Never resend a run with an unknown outcome.
        deadline=time.monotonic()+5
        while True:
            try:
                identity,hub,client=self.discover(name)
            except ValueError:
                raise
            except Exception as exc:
                remaining=deadline-time.monotonic()
                if remaining<=0:
                    reason=str(exc) if isinstance(exc,ConnectionError) else 'Vision 连接超时或通信异常 · '+type(exc).__name__
                    raise ValueError(reason+' · 自动重连未成功，请检查后重新运行。') from exc
                time.sleep(min(.35,remaining))
            else:
                self.identity,self.hub=identity,hub
                return client

    def trigger(self,service):
        import uuid
        if service in self.pending:
            raise ValueError(service+' · 上次拍照尚未取结果，禁止覆盖')
        solution=json.loads((self.root/'.msoln').read_text('utf-8-sig'))
        names=[n for n,i in solution['vis_projects'].items() if i==self.mapping[service]]
        if len(names)!=1 or Path(names[0]).name!=names[0]:
            raise ValueError(service+' · 当前方案没有对应的 Vision 登记号')
        name=names[0]
        client=self.connect(name)
        request=uuid.uuid4().hex
        watch=Exposure(self.hub,name,request) if self.wait_mode=='exposure' else None
        try:
            future=client.async_call('run',dict(wait_for='Finished',requestId=request))
            # ServiceCaller closes its gRPC channel on destruction, even after exposure.
            self.pending[service]=(future,name,request,self.wait_seconds,self.step,client)
            self.capture=name+' · 已触发，按需取结果'
            if watch:
                deadline=time.monotonic()+self.wait_seconds
                while not watch.event.wait(.01):
                    if future.done():
                        self.resolve(service)
                        self.capture=name+' · 已完成识别（未单独收到曝光事件）'
                        break
                    if time.monotonic()>=deadline:
                        future.cancel()
                        raise ValueError(name+' · 等待曝光超时')
                else:
                    self.capture=name+' · 曝光完成'
        finally:
            if watch:
                watch.close()

    def resolve(self,service):
        future,name,request,timeout,origin,client=self.pending[service]
        if future is None:
            return
        try:
            raw=future.result(timeout).msg
            reply=json.loads(raw)
            poses=local_result(reply,name,request)
        except Exception as exc:
            self.step,self.kind=origin,'visual_look'
            if isinstance(exc,ValueError):
                raise
            future.cancel()
            raise ValueError(name+' · Vision 未返回，检查虚拟图像确认弹窗或通信超时 · '+type(exc).__name__) from exc
        detail=f"{name} · 任务 {reply.get('job_id','—')} · {len(poses)} 点"
        self.pending[service]=(None,poses,detail,timeout,origin,None)

    def poll(self):
        for service,(future,*_) in self.pending.items():
            if future is not None and future.done():
                self.resolve(service)

    def read(self,service):
        self.resolve(service)
        _,poses,detail,_,_,_=self.pending.pop(service)
        self.fresh[service]=poses
        self.capture=detail
        self.received=detail
        return poses


def apply_display(source,q,send,validate):
    source.guard()
    cfg=source.call('getRobotConfig')
    geo=source.call('getRobotGeometry')
    if (cfg['robot_type']!='ROKAE_NB80_50_26' or cfg['tcp_in_flange']!=q['tcp']
            or cfg['current_tool_index']!=q['tool'] or geo['robot_base_pose']!=q['basePose']):
        raise ValueError('Viz 机器人、工具或基座已变化，请重新读取')
    def matches(a,b):
        return len(a)==len(b)==6 and all(abs(x-y)<1e-6 for x,y in zip(a,b))
    if not matches(geo['joint_positions'],q['before']):
        raise ValueError('Viz 显示位姿已变化，请重新读取')
    axes=validate(q['axes'],cfg)
    if source.call('getExecutionState').get('running',True):
        raise ValueError('Viz 未确认停止，未更新')
    send(source,'setJointPositions',{'joint_positions':axes})
    if not matches(source.call('getRobotGeometry')['joint_positions'],axes):
        raise ValueError('Viz 显示位姿读回不符，请重新读取')
    return dict(type='result',axes=axes)


def display(q):
    from robot_pose_bridge import Reader, rpc, valid_joints
    source=Reader()
    try:
        source.attach(q['project'],pid=q['pid'],port=q['servicePort'],minimal=True)
        return apply_display(source,q,rpc,valid_joints)
    finally:
        source.close()


def serve():
    session=None
    for raw in sys.stdin.buffer:
        q=json.loads(raw.decode('utf-8-sig'))
        if q.get('exit'):
            break
        if session is None:
            graph=load_graph(q['project'])
            if q['digest']!=graph['digest']:
                raise ValueError('Viz 已改变，请重新读取')
            session=Vision(q) if q['ip'] else LocalVision(q)
            session.options=q.get("captures") or {}
            flow=flow_steps(graph,[],'live',session)
        if hashlib.sha256(Path(graph['workflow']).read_bytes()).hexdigest()!=graph['digest']:
            raise ValueError('Viz 已改变，请重新读取')
        session.axes=q['axes']
        try:
            if isinstance(session,LocalVision):
                session.received=''
                session.poll()
            step=next(flow,None)
            if step and isinstance(session,LocalVision) and session.received and step['kind']!='visual_look':
                step['detail']=step.get('detail','')+' · '+session.received
        except Exception as exc:
            print(json.dumps(dict(type='error',message=str(exc),step=getattr(session,'step',0),
                                  motion=getattr(session,'kind',''))),flush=True)
            return
        print(json.dumps(dict(type='result',flow=[step] if step else [],fresh=session.fresh)),flush=True)
        session.fresh.clear()
        if step is None:
            break


if __name__=='__main__':
    try:
        if len(sys.argv)==1:
            serve()
        else:
            print(json.dumps(display(json.loads(Path(sys.argv[1]).read_text('utf-8-sig')))))
    except Exception as exc:
        print(json.dumps(dict(type='error',message=str(exc))),flush=True)
        sys.exit(1)
