"""Explicit, pinned Viz runtime controls for the paired mobile operator.

The existing scene Reader stays read-only. No startup, robot, IO or save calls.
The paired phone follows the desktop-selected Viz source with read-only queries.
"""
import json
import math
import threading
import time
from pathlib import Path
import sys
sys.path.insert(0, str(Path(__file__).resolve().parent))
from viz_scene_reader import Reader, normalized
from mobile_viz_diagnostics import VizEndDiagnostics


class VizControl:
    def __init__(self, reader=None, report_dir=None, diagnostics=None):
        self.reader = reader or Reader()
        self.lock = threading.RLock()
        self.state = dict(connected=False, message='点击读取当前 Viz；不会启动工程。')
        self.future = None
        self.mode = None
        self.diagnostics=diagnostics or VizEndDiagnostics(report_dir)
        self.run_id=None

    def raw(self, function, params=None, future=False):
        if function not in ('getConfig', 'setConfig', 'run', 'stop'):
            raise ValueError('不支持的 Viz 操作。')
        if function == 'setConfig' and set(params or {}) != {'velScale'}:
            raise ValueError('只能修改 Viz 执行倍率。')
        from unified_service.json_msg_defs_pb2 import Request
        request = Request(msg=json.dumps(dict(params or {}, function=function)))
        if future:
            return self.reader.stub.call.future(request, timeout=86400)
        value = self.reader.stub.call(request, timeout=5).msg
        return json.loads(value) if value else {}

    def source(self):
        return dict(pid=self.reader.pid, created=self.reader.created, project=self.reader.project)

    def pin(self, source):
        if not source or source.get('pid') != self.reader.pid or source.get('created') != self.reader.created or normalized(source.get('project', '')) != normalized(self.reader.project):
            raise ValueError('Viz 工程或进程已经变化，请重新读取。')
        self.reader.guard()

    def history(self,params):
        self.reader.guard();value=self.reader.call("getPlanHistory",params,timeout=2);self.reader.guard();return value

    def poll(self):
        with self.lock:
            if not self.state.get('connected'):
                return dict(self.state)
            try:
                sample_at=time.time()
                self.reader.guard()
                execution = self.reader.call('getExecutionState', timeout=2)
                config = self.raw('getConfig')
                self.reader.guard()
                speed = config.get('velScale')
                percent = speed * 100 if isinstance(speed, (int, float)) and not isinstance(speed, bool) and math.isfinite(speed) else None
                self.state.update(source=self.source(), execution=execution, percent=percent,
                                  running=execution.get('running') if isinstance(execution.get('running'), bool) else None,
                                  sampled_at=time.time(), mode=self.mode)
                run_reply=None;reply_seen=False;request_error=""
                if self.future is not None and self.future.done():
                    f, self.future = self.future, None
                    try:
                        result = f.result().msg
                        run_reply=json.loads(result) if result else {};reply_seen=True
                        self.state['last_result'] = {k:run_reply[k] for k in ('exit_info','elapsed_time','plan_history_count') if k in run_reply}
                        self.state['message'] = 'Viz 执行请求已返回；以当前运行状态及 Viz 日志为准。'
                    except Exception as ex:
                        reply_seen=True;request_error=str(ex)
                        self.state['message'] = '运行请求结果未确认：' + str(ex) + '；没有重发。'
                try:
                    self.state.update(self.diagnostics.observe(execution,self.history,run_reply,reply_seen,request_error,self.run_id,sample_at))
                except Exception as ex:
                    self.state['end_monitor'] = '结束信息暂未完整读取：' + str(ex)
                return dict(self.state)
            except Exception as ex:
                try:
                    self.state.update(self.diagnostics.connection_lost(str(ex)))
                except Exception:
                    self.state['end_monitor'] = '连接中断，结束信息未确认。'
                self.state.update(connected=False, running=None, percent=None, message=str(ex))
                return dict(self.state)

    def command(self, action, request):
        with self.lock:
            deadline = request.get('_deadline', time.monotonic()+4)
            def check_deadline():
                if time.monotonic() >= deadline:
                    raise ValueError('请求已过期，本次未发送；请查看最新状态后操作。')
            check_deadline()
            if action == 'viz_attach':
                self.reader.attach(str(request.get('project') or ''), int(request.get('pid') or 0),port=int(request.get('port') or 0),minimal=True)
                self.state = dict(connected=True, message='已读取当前 Viz，尚未启动。')
                try:
                    self.diagnostics.bind(self.source());self.diagnostics.prime(self.history)
                except Exception as ex:
                    self.state['end_monitor'] = '结束信息监视暂不可用：' + str(ex)
                self.mode = None
                return self.poll()
            if not self.state.get('connected'):
                raise ValueError('请先读取当前 Viz。')
            self.pin(request.get('source'))
            if action == 'viz_run':
                simulate = request.get('simulate')
                if not isinstance(simulate, bool):
                    raise ValueError('每次启动须明确选择仿真或实际运行。')
                state = self.poll()
                if not state.get('connected'):
                    raise ValueError(state.get('message'))
                if state.get('running') is not False or self.future is not None:
                    raise ValueError('Viz 正在运行或上一启动结果未返回，不重复启动。')
                self.pin(request.get('source'))
                check_deadline()
                self.diagnostics.prime(self.history);check_deadline()
                self.run_id=self.diagnostics.begin(mode='simulation' if simulate else 'real',origin='phone')
                try:
                    self.future = self.raw('run', {'simulate': simulate, 'wait_for': 'Finished','return_elapsed_time':True,'return_plan_history_count':True}, future=True)
                except Exception as ex:
                    self.diagnostics.request_failed(self.run_id,str(ex))
                    raise
                self.mode = 'simulation' if simulate else 'real'
                self.state['message'] = '已发送一次启动请求，等待 Viz 运行状态。'
                return dict(accepted=True, message=self.state['message'])
            if action == 'viz_stop':
                check_deadline()
                self.diagnostics.stop_requested()
                self.raw('stop')
                self.state['message'] = '已发送停止请求，等待 Viz 状态更新。'
                return dict(accepted=True, message=self.state['message'])
            if action == 'viz_speed':
                value = request.get('percent')
                if isinstance(value, bool) or not isinstance(value, (int, float)) or not math.isfinite(value) or not 0 < value <= 100:
                    raise ValueError('Viz 倍率须大于0且不超过100%。')
                check_deadline()
                self.raw('setConfig', {'velScale': value / 100})
                after = self.raw('getConfig')
                if not math.isclose(after.get('velScale', -1), value / 100, abs_tol=1e-8):
                    raise ValueError('已发送一次，倍率读回未确认；不会自动重发。')
                return dict(confirmed=True, percent=after['velScale'] * 100, message='Viz 倍率读回已确认。')
            raise ValueError('未知 Viz 请求。')

    def close(self):
        # Do not stop the user's running project when the phone/server closes.
        self.diagnostics.close()
        self.reader.close()
