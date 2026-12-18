"""Opt-in xCore RL session. No network traffic on import. No automatic power or mode change."""
import hashlib
import ipaddress
import json
import math
from pathlib import Path
import queue
import subprocess
import sys
import tempfile
import threading
import time
import zipfile


class Session:
    def __init__(self, robot, sdk):
        self.robot, self.sdk = robot, sdk
        self.bound = None
        self.last = None
        self.speed_run = None
        self.issue = ''
        self.prepared = None
        try:
            self.call('setEventWatcher', sdk.Event.rlExecution, self.event)
        except Exception as exc:
            self.issue = '行号订阅失败 · '+str(exc)

    def call(self, method, *args):
        ec = {}
        result = getattr(self.robot, method)(*args, ec)
        if ec.get('ec') != 0:
            raise ValueError(method+' · '+str(ec.get('message',ec)))
        return result

    def event(self, data):
        try:
            line = data['executeLine']
            if type(line) is not int or line < 1:
                self.last = None
                return
            self.last = (time.monotonic(), dict(task=str(data['taskName']), file=str(data['executeFile']),
                         line=line, ahead=str(data.get('lookaheadFile','')), next=int(data.get('lookaheadLine',0))))
        except (ValueError, KeyError, TypeError):
            self.last = None

    def state(self):
        out = dict(issue=self.issue)
        try:
            out['automatic']=self.call('operateMode')==self.sdk.OperateMode.automatic
        except Exception as exc:
            out['issue']+=' 模式读取失败 '+str(exc)
        if self.speed_run and self.call('operationState') != self.sdk.OperationState.rlProgram:
            self.speed_run = None
        last = self.last
        if last and time.monotonic()-last[0] < 2:
            out['pointer'] = last[1]
        for name, args, key in [('jointPos', (), 'axes'), ('posture', (self.sdk.CoordinateType.endInRef,), 'tcp')]:
            try:
                raw = list(self.call(name, *args))
                if len(raw) == 6 and all(math.isfinite(x) for x in raw):
                    out[key] = [round(v*1000 if key=='tcp' and i<3 else math.degrees(v), 3) for i,v in enumerate(raw)]
            except Exception as exc:
                out[key+'_error'] = str(exc)
        return out

    def projects(self):
        return [dict(project=i.name, task=t) for i in self.call('projectsInfo') for t in i.taskList]

    def command(self, q):
        op = q['op']
        if op=='sample':
            return self.state()
        if op=='list':
            return dict(items=self.projects())
        if op=='pause':
            self.speed_run = None
            self.call('pauseProject')
            return dict(message='已请求暂停，请核对控制器状态')
        if op=='rate':
            run, rate = self.speed_run, q.get('rate')
            if (not run or q.get('confirm') is not True or self.bound != run[:2]
                    or (q.get('project'),q.get('task')) != self.bound or q.get('active') != run[0]
                    or type(rate) is not int or not 1<=rate<=run[2]
                    or self.call('operateMode') != self.sdk.OperateMode.automatic
                    or self.call('powerState') != self.sdk.PowerState.on
                    or self.call('operationState') != self.sdk.OperationState.rlProgram):
                self.speed_run = None
                raise ValueError('请重新核对任务、运行状态和本次确认的倍率上限')
            self.speed_run = None
            self.call('setProjectRunningOpt',rate/100,run[3])
            self.speed_run = run
            return dict(message='已请求实机倍率 '+str(rate)+'%，以控制器为准')
        self.speed_run = None
        if op not in ('load','main','run','module','package') or q.get('confirm') is not True:
            raise ValueError('未确认操作或暂不支持此指令')
        if self.call('operationState') != self.sdk.OperationState.idle:
            raise ValueError('控制器未空闲，已取消操作')
        project,task = q.get('project',''),q.get('task','')
        if op!='package' and dict(project=project,task=task) not in self.projects():
            raise ValueError('工程或任务已变化，请刷新')
        plan=q.get('plan','')
        if plan not in ('','step','cycle','flow'):
            raise ValueError('未知柜内运行方式')
        if op!='run':
            self.prepared=None
        if op in ('module','package'):
            self.bound = None
            return self.upload(q,project,task)
        if op=='load':
            self.bound = self.last = None
            self.call('setMotionControlMode',self.sdk.MotionControlMode.NrtRLTask)
            self.call('loadProject',project,[task])
            self.bound = (project,task)
            return dict(message='已请求加载 '+project+' / '+task+'，请核对当前工程')
        if self.bound != (project,task) or q.get('active') != project:
            self.bound = None
            raise ValueError('请在本次会话加载目标任务并确认当前工程')
        if op=='main':
            def faults():
                return [(str(x.timestamp),str(x.id),str(x.content)) for x in
                        self.call('queryControllerLog',20,{self.sdk.LogInfoLevel.error})]
            before=faults() if plan else []
            self.call('ppToMain')
            if plan:
                errors=[row for row in faults() if row not in before]
                if errors:
                    raise ValueError('回 Main 期间控制柜报错 · '+errors[0][2])
                self.prepared=(project,task,plan)
                self.last=None
                return dict(prepared=True,message='回 Main 完成，未读到新增错误，请核对柜内指针')
            self.last = None
            return dict(message='已请求回到 Main，请核对编译日志')
        rate, loop = q['rate'],q['loop']
        if plan and (loop is not False or self.prepared!=(project,task,plan)):
            raise ValueError('请重新核对运行方式并回 Main，禁止外层重复启动')
        if type(rate) is not int or not 1<=rate<=100 or type(loop) is not bool:
            raise ValueError('速度应为 1 至 100 的整数')
        if self.call('operateMode') != self.sdk.OperateMode.automatic or self.call('powerState') != self.sdk.PowerState.on:
            raise ValueError('未处于自动且伺服已开启的状态')
        self.call('setProjectRunningOpt',rate/100,loop)
        if self.call('operationState') != self.sdk.OperationState.idle:
            raise ValueError('运行状态已变化')
        self.call('runProject')
        self.speed_run = (project,task,rate,loop)
        return dict(message='已请求运行，请核对运行状态',ceiling=rate)

    def upload(self,q,project,task):
        path=Path(q['path'])
        package=q['op']=='package'
        if not path.is_file() or path.suffix.lower()!=('.zip' if package else '.mod') or not 0<path.stat().st_size<10000000:
            raise ValueError('请使用小于 10 MB 的模块或工程 ZIP')
        raw=path.read_bytes()
        if hashlib.sha256(raw).hexdigest()!=q['sha']:
            raise ValueError('文件在确认后有改动，请重新比较')
        if any(x in ('','.','..') or any(c in x for c in '/\\:\r\n') for x in (project,task)) and not package:
            raise ValueError('工程或任务名称无效')
        with tempfile.TemporaryDirectory() as temp:
            src=Path(temp)/path.name
            src.write_bytes(raw)
            if package:
                with zipfile.ZipFile(src) as z:
                    names=[s.replace('\\','/') for s in z.namelist()]
                    if not any(s.lower().endswith('.mod') for s in names) or any('..' in s.split('/') or s.startswith('/') or ':' in s for s in names):
                        raise ValueError('非有效 RL 工程 ZIP')
                actual=self.call('importProject',str(src),False)
            else:
                actual=self.call('importFile',str(src),f'project/{project}/{task}/{path.name}',False)
        return dict(message='已导入 '+str(actual)+'，同名自动改名，请核对后加载')


class Bridge:
    def __init__(self,ip):
        runtime=Path(__file__).resolve().parents[1]/'IO总表/runtime/rokae'
        self.proc=subprocess.Popen([str(runtime/'python.exe'),'-I','-B','-X','utf8',str(Path(__file__).resolve()),str(ipaddress.IPv4Address(ip))],
             cwd=runtime,stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,creationflags=subprocess.CREATE_NO_WINDOW)
        self.frames=queue.Queue()
        threading.Thread(target=self.receive,daemon=True).start()

    def receive(self):
        try:
            for line in self.proc.stdout:
                if line.startswith(b'GZC_RL '):
                    self.frames.put(json.loads(line[7:]))
        finally:
            self.frames.put(dict(error='SDK 会话已断开，请检查服务、版本及地址'))

    def request(self,q):
        self.proc.stdin.write(json.dumps(q).encode()+b'\n')
        self.proc.stdin.flush()
        try:
            data=self.frames.get(timeout=3 if q['op']=='sample' else 18)
        except queue.Empty:
            self.close()
            raise ValueError('SDK 超时，结果未知，请先在示教器核对状态')
        if 'error' in data:
            raise ValueError(data['error'])
        return data

    def close(self):
        try:
            self.proc.stdin.close()
            self.proc.wait(timeout=1)
        except (OSError,subprocess.TimeoutExpired):
            self.proc.kill()


def dispatch(controller,q):
    from rokae_xcore import RokaeXCore
    a=controller.adapter
    if not isinstance(a,RokaeXCore) or not controller.session or q.get('session')!=controller.session:
        raise ValueError('珞石会话已变更')
    op=q['op']
    if op=='close':
        a.close_sdk()
        return dict(message='SDK 已断开，控制器运行状态不变')
    if op=='pause':
        if not a.sdk: raise ValueError('SDK 未连接')
        return a.sdk.request(q)
    if op not in ('open','list','load','main','run','rate','module','package'):
        raise ValueError('不支持此操作')
    timeout=1 if op=='rate' else 8
    if op!='list':
        if q.get('confirm') is not True or not abs(time.time()-float(q.get('at',0)))<=timeout:
            raise ValueError('操作确认已过期，请重试')
        if bool(a.flag('robot_running_state')) != (op=='rate') or a.flag('fault_state'):
            raise ValueError('运行状态不符或有报警，请在示教器核对')
    if op=='open':
        if a.sdk: raise ValueError('SDK 已连接')
        a.sdk=Bridge(a.address[0])
        try:
            return dict(a.sdk.request(dict(op='list')),message='已接入 SDK')
        except Exception:
            a.close_sdk()
            raise
    if not a.sdk: raise ValueError('请先接入 SDK')
    if op in ('main','run','rate'):
        q['active']=a.current_project()
        if op in ('run','rate') and not a.flag('motor_on_state'):
            raise ValueError('伺服未开启')
    if op!='list' and not abs(time.time()-float(q['at']))<=timeout:
        raise ValueError('检查状态后确认超时，请重新核对')
    return a.sdk.request(q)


if __name__=='__main__':
    import xCoreSDK_python as sdk
    robot=sdk.StandardRobot(sys.argv[1])
    try:
        session=Session(robot,sdk)
        for line in sys.stdin:
            try:
                result=session.command(json.loads(line))
            except Exception as exc:
                result=dict(error=str(exc))
            print('GZC_RL '+json.dumps(result),flush=True)
    finally:
        robot.disconnectFromRobot({})
