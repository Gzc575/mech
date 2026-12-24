"""PLC sequence worker. Hardware is contacted only on explicit connect/run commands."""
import argparse
import json
import math
import os
from pathlib import Path
import queue
import re
import sys
import threading
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))
from solution_export import Document


def parse_signals(text):
    if isinstance(text, list):
        result = []
        for p in text:
            if not re.fullmatch(r'\d+', str(p['port'])): raise ValueError('PLC 位号须为非负整数。')
            result.append(dict(port=int(p['port']), value=p['value']))
    else:
        result = []
        for token in re.split(r'[,;，；\s]+', re.sub(r'\s*=\s*', '=', str(text).strip())):
            if not token: continue
            match = re.fullmatch(r'(?:(?:DI|DO)\s*)?(\d+)\s*=\s*([01])', token, re.I)
            if not match: raise ValueError('信号格式应为 32=1;33=0，当前内容：' + token)
            result.append(dict(port=int(match[1]), value=int(match[2])))
    ports = set()
    for p in result:
        if p['port'] < 0 or p['value'] not in (0, 1, False, True):
            raise ValueError('点位须为非负整数，信号值只能是 0 或 1。')
        if p['port'] in ports: raise ValueError('同一步内不能重复设置同一个点位。')
        ports.add(p['port']); p['value'] = int(p['value'])
    if not result: raise ValueError('至少填写一个信号。')
    return result


def signals_text(signals):
    return ';'.join(str(p['port']) + '=' + str(int(p['value'])) for p in signals)


def finite_number(raw, name, minimum=0):
    value = float(raw)
    if not math.isfinite(value) or value < minimum: raise ValueError(name + '数值无效。')
    return value


def validate_plan(plan, di_length, do_length, spaces=None):
    if not re.fullmatch(r'\d+', str(plan.get('repeat', 1))): raise ValueError('循环次数须为非负整数。')
    repeat = int(plan.get('repeat', 1))
    if repeat < 0: raise ValueError('循环次数不能为负数。')
    interval = finite_number(plan.get('interval', 0), '循环间隔')
    blocks = {}
    for block in plan.get('blocks') or []:
        key = str(block.get('id', ''))
        if not key or key in blocks: raise ValueError('动作块标识缺失或重复。')
        blocks[key] = block
    def compile_steps(raw_steps, stack=(), allow_empty=False):
        if len(stack) > 32: raise ValueError('动作块嵌套超过 32 层，请简化。')
        steps = []
        for n, raw in enumerate(raw_steps or [], 1):
            step = compile_step(raw, n, stack)
            steps.append(step)
        if not steps and not allow_empty: raise ValueError('流程或动作块不能为空。')
        return steps
    def compile_step(raw, n, stack):
        kind = raw.get('kind')
        step = dict(kind=kind, name=str(raw.get('name') or '步骤 ' + str(n)),step_id=str(raw.get('id','')))
        if kind == 'block':
            key = str(raw.get('block_id', ''))
            if key not in blocks: raise ValueError('引用的动作块不存在：' + key)
            if key in stack: raise ValueError('动作块存在循环引用：' + ' → '.join(blocks[k].get('name', k) for k in stack + (key,)))
            if not re.fullmatch(r'[1-9]\d*', str(raw.get('repeat', 1))): raise ValueError('动作块的执行次数应为正整数。')
            step.update(name=blocks[key].get('name', step['name']), block_id=key, repeat=int(raw.get('repeat', 1)),
                        steps=compile_steps(blocks[key].get('steps'), stack + (key,)))
        elif kind in ('do', 'di','condition'):
            space=raw.get('port_space','plc')
            if space!='plc' and (not spaces or space not in spaces):
                raise ValueError(step['name'] + ' 仍为 Viz 点号，须先核对并转换为 PLC 实际位。')
            step['port_space']=space
            step['signals'] = parse_signals(raw.get('signals', ''))
            state=(spaces or {}).get(space,{})
            length=state.get('do_length' if kind=='do' else 'di_length',do_length if kind=='do' else di_length)
            valid=state.get('valid_do_ports' if kind=='do' else 'valid_di_ports')
            for signal in step['signals']:
                if signal['port'] >= length or valid is not None and signal['port'] not in valid:
                    raise ValueError('%s：%s%d 超出 PLC 实际范围 0～%d。' %
                                     (step['name'], kind.upper(), signal['port'], length - 1))
            if kind=='do':
                step['signals'].sort(key=lambda signal:signal['value'])
                step['write_timeout']=finite_number(raw.get('write_timeout',4),'DO 读回超时')
            if kind in ('di','condition'):
                step['logic'] = raw.get('logic', 'all')
                if step['logic'] not in ('all', 'any'): raise ValueError('DI 条件应选择全部满足或任一满足。')
                step['timeout'] = finite_number(raw.get('timeout', 10), 'DI 等待超时')
                if kind=='di':step['on_timeout']=compile_steps(raw.get('on_timeout'),stack,True)
                else:
                    step['on_true']=compile_steps(raw.get('on_true'),stack,True)
                    step['on_false']=compile_steps(raw.get('on_false'),stack,True)
        elif kind=='loop':
            if not re.fullmatch(r'\d+',str(raw.get('repeat',1))):raise ValueError('循环次数须为非负整数；0 表示连续。')
            step.update(repeat=int(raw.get('repeat',1)),steps=compile_steps(raw.get('body'),stack),seconds=finite_number(raw.get('seconds',0),'循环间隔'))
        elif kind == 'delay':
            step['seconds'] = finite_number(raw.get('seconds', 1), '延时')
        else: raise ValueError('未知步骤类型：' + str(kind))
        return step
    steps = compile_steps(plan.get('steps'))
    return dict(steps=steps, repeat=repeat, interval=interval)


class Stopped(Exception): pass


class SequenceRunner:
    def __init__(self, adapter, emit, stop=None, adapters=None):
        self.adapter, self.emit = adapter, emit
        self.adapters=dict(adapters or {});self.adapters['plc']=adapter
        self.stop = stop or threading.Event()

    def checkpoint(self):
        if self.stop.is_set(): raise Stopped('已停止；不再发送新 DO，已写入信号保持当前值。')

    def sleep(self, seconds):
        if self.stop.wait(seconds): self.checkpoint()

    def run(self, plan):
        state = self.adapter.snapshot()
        spaces={space:device.snapshot() for space,device in self.adapters.items()}
        plan = validate_plan(plan, state['di_length'], state['do_length'],spaces)
        cycle = 0
        def execute(steps, prefix=''):
            for index, step in enumerate(steps, 1):
                self.checkpoint()
                self.emit('step', '第 %d 轮 / %s步骤 %d：%s' % (cycle, prefix, index, step['name']), cycle=cycle, index=index,step_id=step['step_id'],name=step['name'],step_kind=step['kind'])
                if step['kind'] in ('block','loop'):
                    if step['kind']=='block':self.emit('block_enter',step['name'],step_id=step['step_id'],block_id=step['block_id'],name=step['name'])
                    iteration=0
                    while step['repeat']==0 or iteration<step['repeat']:
                        self.checkpoint();iteration+=1;execute(step['steps'], prefix + step['name'] + ' / ')
                        if step['kind']=='loop' and (step['repeat']==0 or iteration<step['repeat']):self.sleep(max(.01,step['seconds']))
                    if step['kind']=='block':self.emit('block_exit',step['name'],step_id=step['step_id'],name=step['name'])
                    self.emit('step_done',step['name']+' 完成',step_id=step['step_id'])
                    continue
                execute_primitive(step,prefix)
                self.emit('step_done',step['name']+' 完成',step_id=step['step_id'])
        def check_inputs(step,device,wait_started=None):
            state=device.snapshot();valid=state.get('valid_di_ports')
            self.emit('sequence_sample',state=state,port_space=step.get('port_space','plc'))
            if valid is not None and any(s['port'] not in valid for s in step['signals']):raise ConnectionError('条件所用 DI 当前无有效读回')
            if wait_started is not None and time.monotonic()-step.get('_wait_report_at',0)>=.25:
                step['_wait_report_at']=time.monotonic()
                signals=[dict(port=s['port'],target=s['value'],actual=int(bool(state['di']>>s['port']&1))) for s in step['signals']]
                self.emit('sequence_wait',step['name'],step_id=step['step_id'],signals=signals,elapsed=time.monotonic()-wait_started,logic=step['logic'],port_space=step.get('port_space','plc'))
            checks=[int(bool(state['di']>>s['port']&1))==s['value'] for s in step['signals']]
            return all(checks) if step['logic']=='all' else any(checks)
        def execute_primitive(step,prefix):
            device=self.adapters.get(step.get('port_space','plc'),self.adapter)
            if step['kind'] == 'do':
                applied = []
                for signal in step['signals']:
                    self.checkpoint()
                    try:
                        device.write(signal['port'], signal['value'])
                        self.emit('sequence_output','DO%d 已发送目标 %d，等待读回'%(signal['port'],signal['value']),port=signal['port'],value=signal['value'],confirmed=False,step_id=step['step_id'],port_space=step.get('port_space','plc'))
                        deadline=time.monotonic()+step['write_timeout']
                        while True:
                            self.checkpoint();actual=device.snapshot();valid=actual.get('valid_do_ports')
                            if valid is not None and signal['port'] not in valid:raise ConnectionError('DO 读回无效')
                            if int(bool(actual['do']>>signal['port']&1))==signal['value']:break
                            if time.monotonic()>=deadline:raise RuntimeError('DO 读回未达到目标')
                            self.sleep(.05)
                        self.emit('sequence_sample',state=actual,port_space=step.get('port_space','plc'))
                        self.emit('sequence_output','DO%d 读回已确认：%d'%(signal['port'],signal['value']),port=signal['port'],value=signal['value'],confirmed=True,step_id=step['step_id'],port_space=step.get('port_space','plc'))
                    except Exception as e:
                        raise RuntimeError('写入失败；已完成 %s。未自动重发。原因：%s' % (signals_text(applied) if applied else '无', e))
                    applied.append(signal)
            elif step['kind'] == 'delay': self.sleep(step['seconds'])
            elif step['kind']=='condition':
                matched=check_inputs(step,device)
                self.emit('branch',step['name']+('：条件满足' if matched else '：条件不满足'),step_id=step['step_id'],matched=matched)
                execute(step['on_true'] if matched else step['on_false'],prefix+step['name']+' / ')
            else:
                wait_started=time.monotonic()
                deadline = time.monotonic() + step['timeout'] if step['timeout'] else None
                while True:
                    self.checkpoint()
                    if check_inputs(step,device,wait_started): break
                    if deadline is not None and time.monotonic() >= deadline:
                        if step['on_timeout']:
                            self.emit('timeout_branch',step['name']+' 超时，进入已配置的超时分支',step_id=step['step_id'])
                            execute(step['on_timeout'],prefix+step['name']+' 超时 / ');break
                        raise TimeoutError(step['name'] + ' 等待 DI 超时：' + signals_text(step['signals']))
                    self.sleep(0.05)
        while plan['repeat'] == 0 or cycle < plan['repeat']:
            self.checkpoint(); cycle += 1
            execute(plan['steps'])
            if plan['repeat'] == 0 or cycle < plan['repeat']: self.sleep(max(.01,plan['interval']))
        self.emit('sequence_done', '流程完成，共执行 %d 轮。' % cycle, cycles=cycle)


def load_ab_config(path):
    raw = json.loads(Path(path).read_text(encoding='utf-8-sig'))
    if raw.get('plc_type') != 'ab': raise ValueError('本功能按已确认的 AB PLC 配置接入，请选择 AB 配置。')
    section = raw.get('ab') or {}
    if not all(str(section.get(k, '')).strip() for k in ('ip', 'di_tag', 'do_tag', 'heartbeat_tag')):
        raise ValueError('AB 配置缺少 IP、DI、DO 或心跳标签。')
    return raw


def load_io_config(path, suite):
    from station_io_config import native_config, read_config, validate
    raw = read_config(Path(path))
    if raw.get('plc_type') == 'ab':
        return load_ab_config(path)
    return native_config(suite).normalize_config(validate(raw, suite))


def display_mapping(data, *, verify_live=False):
    """Read numbering metadata only. Never connect or modify the selected IO map."""
    path = data.get('path') or data.get('config_path')
    from station_io_config import mapping_candidates, mapping_folder
    directory=mapping_folder(path)
    candidates = mapping_candidates(directory)
    if not data.get('mapping_path') and not candidates:
        return dict(path='', segments=None,config_path=str(path),hub_address=data.get('hub_address'),
                    message='实时面板使用 PLC 实际位号。')
    from viz_block_export import load_mapping
    chosen=data.get('mapping_path')
    if not chosen and len(candidates)>1 and (directory.parent.parent/'.msoln').is_file():
        from station_inspect import inspect_station
        inspection=inspect_station({'solution':str(directory.parent.parent),'config_path':str(path)})
        address=inspection['robot'].get('host')
        matches=[row['path'] for row in inspection['maps'] if address and row['robot_ip']==address]
        valid=inspection['maps']
        if len(matches)==1:chosen=matches[0]
        elif len(valid)==1 and (not address or not valid[0]['robot_ip']):chosen=valid[0]['path']
    mapping = load_mapping(data['suite'], path, chosen, require_service_match=not verify_live)
    return dict(path=mapping['path'], segments=mapping['segments'],
                robot_ip=mapping['config'].get('robot_ip'), plc_service=mapping['config']['plc_service'],
                configured_service=mapping['configured_service'],config_path=str(path),hub_address=str(data.get('hub_address') or '').strip(),
                message='实时面板使用连接文件编号；动作流程仍使用 PLC 实际位。')


class OnlinePlcReadback:
    """Direct readback with a verified device identity, independent of an unverified IO map."""
    mode = '工作站在线 PLC · 实际位号 · 只读'
    read_only = True

    def __init__(self, caller, kind, ip, expected=None, identity=None):
        self.caller, self.kind, self.ip, self.expected = caller, kind, ip, expected
        self.identity = identity

    @staticmethod
    def discover(suite, data, config, verified_writes=False):
        from workstation_panel import WorkstationPanel
        sys.path.insert(0, str(Path(suite) / 'Communication Component/src'))
        from unified_service.caller import HubCaller, ServiceCaller
        from station_io_config import match_plc
        kind = config['plc_type']
        ip = config[kind]['ip']
        endpoints = WorkstationPanel.endpoints(data)
        for endpoint in reversed(endpoints):
            try:
                hub = HubCaller(endpoint)
                rows = json.loads(WorkstationPanel.bounded_call(hub, 'serviceStatuses', {'filter':{'type':'plc'}}).decode()) or []
            except Exception:
                continue
            matches = []
            for row in rows:
                remote = endpoint.rsplit(':',1)[0]
                host = row['ip'] if row['ip'] not in ('127.0.0.1','localhost','0.0.0.0','::') else remote
                caller = ServiceCaller(address=host+':'+str(row['port']))
                device = OnlinePlcReadback(caller,kind,ip)
                try:
                    state = device.call('getPlcStatus')
                except Exception:
                    continue
                if device.matches(state):
                    matches.append((device, state))
            if len(matches)>1:
                raise ValueError('同一工作站返回多个同地址 PLC 服务，请确认服务。')
            if matches:
                device, state = matches[0]
                if (verified_writes and endpoint=='127.0.0.1:5308' and match_plc(state,config)
                        and state.get('cache_ok') is True and state.get('cache_age_ms') is not None):
                    return InstalledAdapter(suite,config,caller=device.caller)
                return device
        return None

    def call(self, method):
        from workstation_panel import WorkstationPanel
        return json.loads(WorkstationPanel.bounded_call(self.caller,method,{}).decode())

    def matches(self, status):
        return status.get('plc_type')==self.kind and status.get('ip')==self.ip and status.get('connected') is True

    @staticmethod
    def decode(value, length):
        if isinstance(value,list):
            if len(value)==1 and length<=64:
                value=int(value[0]) & ((1 << length)-1)
            elif len(value)==length and all(bit in (0,1) for bit in value):
                value=sum(int(bit)<<index for index,bit in enumerate(value))
            else:
                raise ValueError('PLC 服务返回了无法确认的点位编码。')
        value=int(value)
        if value<0 or value.bit_length()>length:
            raise ValueError('PLC 读回值超出工作站公布的点位范围。')
        return value

    def snapshot(self):
        status = self.call('getPlcStatus')
        if not self.matches(status):
            raise ConnectionError('在线 PLC 地址、类型或连接状态已变化。')
        if self.expected is not None:
            from station_io_config import verify_plc_sample
            verify_plc_sample(status, self.expected)
        if self.identity is not None:
            from station_io_config import center_service_sample
            if center_service_sample(status) != self.identity:
                raise ConnectionError('Center PLC 参数已变化，请重新读取和选择。')
        age=status.get('cache_age_ms')
        if status.get('cache_ok') is False or age is not None and age>1000:
            raise ConnectionError('工作站 PLC 读回已过期。')
        sample = self.call('getDigitalIo')
        lengths = {kind:int(status[kind+'_length']) for kind in ('di','do')}
        if any(not 0<=length<=65536 for length in lengths.values()):
            raise ValueError('PLC 服务提供的点位范围无效。')
        return dict(di=self.decode(sample['digital_in'],lengths['di']),
                    do=self.decode(sample['digital_out'],lengths['do']),
                    di_length=lengths['di'],do_length=lengths['do'],mode=self.mode,read_only=True)

    def close(self):
        pass

    def write(self, port, value):
        raise ValueError('当前是工作站 PLC 只读连接。')


class InstalledAdapter:
    """Reuse matching running Center service; otherwise explicitly connect its existing backend."""
    def __init__(self, suite, config, caller=None, force_direct=False):
        src = Path(suite) / 'Communication Component/src'
        if not src.is_dir(): raise ValueError('找不到通信组件源目录，请检查软件安装位置。')
        sys.path.insert(0, str(src))
        # Added source directory supplies modules; use the installed communication Python for dependencies.
        from unified_service.caller import HubCaller, ServiceCaller
        from plc_io_service.plc_io_backend import create_backend
        self.config, self.backend, self.caller = config, None, caller
        self.lock = threading.RLock()
        services = []
        if self.caller is None and not force_direct:
            try: services = HubCaller('127.0.0.1:5308').find_services_by_type('plc', timeout=2)
            except Exception: pass
        for service in services:
            candidate = ServiceCaller(address=service['ip'] + ':' + str(service['port']))
            status = json.loads(candidate.call('getPlcStatus', {}, timeout=2).decode())
            from station_io_config import match_plc
            if match_plc(status, config):
                self.caller = candidate; break
        if self.caller:
            self.mode = '复用当前通信组件 PLC 服务'
        else:
            self.backend = create_backend(config)
            if not self.backend.connect():
                message = self.backend.last_error
                self.backend.close(); raise ConnectionError(message or 'PLC 连接失败。')
            self.backend.start()  # Same heartbeat and poll implementation as the installed workstation.
            self.mode = '直接连接 PLC（沿用原配置心跳）'

    def call(self, function, message=None):
        raw = self.caller.call(function, message or {}, timeout=2)
        return json.loads(raw.decode()) if raw else None

    def snapshot(self):
        with self.lock:
            if self.backend:
                di, do = self.backend.get_digital_io()
                status = self.backend.get_status()
            else:
                state = self.call('getDigitalIo')
                di, do = int(state['digital_in']), int(state['digital_out'])
                status = self.call('getPlcStatus')
            if not status.get('connected'): raise ConnectionError('PLC 已断开。')
            if not status.get('cache_ok') or status.get('cache_age_ms') is None or status['cache_age_ms'] > 1000:
                raise ConnectionError('PLC IO 数据未刷新，已停止使用旧状态。')
            return dict(di=int(di), do=int(do), di_length=int(status['di_length']), do_length=int(status['do_length']),
                        status=status, mode=self.mode)

    def write(self, port, value):
        with self.lock:
            self.snapshot()  # Fail before a new write if connection/data is stale.
            if self.backend: ok = self.backend.set_digital_out(port, value)
            else: ok = self.call('setDigitalOut', dict(port=port, value=value))
            if ok is not True: raise RuntimeError('PLC 未确认写入成功。')

    def close(self):
        if self.backend:
            self.backend.stop(); self.backend.close()
        # A reused workstation service belongs to the workstation and is never stopped here.


def import_viz_relations(path, mapping=None):
    mission = Document(Path(path)).obj.get('mission', {})
    relations = []
    def walk(group, names=()):
        tasks = group.get('tasks', [])
        by_guid = {t.get('guid'): t for t in tasks if isinstance(t, dict)}
        for edge in group.get('transitions', []):
            source, dest = by_guid.get(edge.get('source_guid'), {}), by_guid.get(edge.get('dest_guid'), {})
            if source.get('type') == 'set_do' and dest.get('type') == 'check_di' and source.get('digital_list') and dest.get('digital_list'):
                relations.append(dict(name=source.get('objectName', ''), do=signals_text(source['digital_list']),
                                      di=signals_text(dest['digital_list']), logic='all',
                                      timeout=float(dest.get('timeout', 0)) / 1000 if dest.get('needTimeout') else 0,
                                      confirmed=False, source='Viz 点号，须核对 PLC 实际位',
                                      original_logic=dest.get('logicalCondition'), path=' / '.join(names),
                                      do_labels=';'.join(str(p.get('comment', '')) for p in source['digital_list']),
                                      di_labels=';'.join(str(p.get('comment', '')) for p in dest['digital_list'])))
        for t in tasks:
            if isinstance(t, dict): walk(t, names + (str(t.get('objectName', '')),))
    walk(mission)
    unique = {}
    for relation in relations:
        key = (relation['do'], relation['di'], relation['timeout'], relation['original_logic'])
        unique.setdefault(key, relation)
    result = list(unique.values())
    if mapping:
        for relation in result:
            converted = {}
            try:
                for kind in ('do', 'di'):
                    signals = parse_signals(relation[kind])
                    for signal in signals:
                        matches = [s['from'] + signal['port'] - s['virtual']
                                   for s in mapping['segments'][kind]
                                   if s['source']=='plc' and s['virtual'] <= signal['port'] < s['virtual']+s['count']]
                        if len(matches) != 1: raise ValueError('not uniquely PLC mapped')
                        signal['port'] = matches[0]
                    converted[kind] = signals_text(signals)
                relation.update(converted, source='已按原工程映射换算为 PLC 实际位；须确认动作含义', port_space='plc',
                                logic='all' if relation['original_logic']==1 else 'any')
            except ValueError:
                relation['port_space'] = 'viz'
    return result


class ManualGate:
    """The worker owns the user-configured idle timeout, independent of UI timers."""
    def __init__(self, seconds=10, clock=time.monotonic):
        self.seconds, self.clock, self.deadline = seconds, clock, None
        self.held=False

    def arm(self): self.held=False;self.deadline = self.clock() + self.seconds
    def hold(self): self.require();self.held=True
    def disarm(self): self.held=False;self.deadline = None

    def expire(self):
        if not self.held and self.deadline is not None and self.clock() >= self.deadline:
            self.disarm(); return True
        return False

    def remaining(self):
        if self.held:return self.seconds
        self.expire()
        return max(0, self.deadline - self.clock()) if self.deadline is not None else 0

    def require(self):
        if self.remaining() <= 0: raise ValueError('手动使能已关闭，请重新开启。')


class Worker:
    def __init__(self):
        self.adapter = None; self.config = None
        self.panel_adapter = None
        self.stop = threading.Event(); self.done = threading.Event()
        self.sequence = None; self.output_lock = threading.Lock(); self.adapter_lock = threading.RLock()
        self.manual = ManualGate()
        self.pending_write = None
        self.numbering = {}; self.probe_thread = None; self.probe_stop = threading.Event(); self.probe_active = False

    def manual_status(self, message=''):
        self.emit('manual_status', message, enabled=self.manual.remaining() > 0,
                  remaining=self.manual.remaining(), idle_seconds=self.manual.seconds)

    def panel_snapshot(self):
        return (self.panel_adapter or self.adapter).snapshot()

    def probing(self):
        return self.probe_active

    def probe_preflight(self, data):
        from io_mapping_probe import probe_rows
        if not self.adapter: raise ValueError('请先连接 IO，再核对当前实际点位。')
        space = data.get('port_space', 'workstation')
        if space == 'workstation' and self.panel_adapter is None:
            raise ValueError('工作站统一 IO 服务尚未接入；可选择 PLC 实际位核对直连点位。')
        adapter = self.panel_adapter if space == 'workstation' else self.adapter
        state = adapter.snapshot()
        layout = self.panel_adapter.snapshot()['layout_segments'] if self.panel_adapter else self.numbering.get('segments') or {}
        rows = probe_rows(parse_signals(data.get('signals','')), space, state, layout.get('do', []))
        return adapter, rows, space

    def run_probe(self, data, adapter, rows, space):
        previous = None;changes = [];message = '';success = False
        request_id = str(data.get('request_id',''))
        def check():
            if self.probe_stop.is_set(): raise Stopped('核对已停止；不再写出后续点位，已写出的值保持不变。')
        def sample():
            nonlocal previous
            state = self.panel_snapshot()
            if previous is not None:
                valid=set(state.get('valid_di_ports',range(state['di_length']))) & set(previous.get('valid_di_ports',range(previous['di_length'])))
                for p in sorted(valid):
                    a=int(bool(previous['di']>>p&1));b=int(bool(state['di']>>p&1))
                    if a!=b:
                        change=dict(port=p,before=a,after=b,at=time.strftime('%H:%M:%S'),port_space='workstation' if self.panel_adapter else 'plc')
                        changes.append(change);self.emit('probe_di',request_id=request_id,**change)
            previous = state
            return state
        try:
            with self.adapter_lock: sample()
            order=sorted(rows,key=lambda r:r['value']) if data.get('order','zero_first')=='zero_first' else list(rows)
            for index,row in enumerate(order,1):
                check()
                with self.adapter_lock:
                    self.manual.require();state=adapter.snapshot()
                    if row['port']>=state['do_length'] or ('valid_do_ports' in state and row['port'] not in state['valid_do_ports']):
                        raise ValueError('DO%d 当前失去有效读回，后续输出未发送。'%row['port'])
                    row['sequence']=index
                    current=int(bool(state['do']>>row['port']&1))
                    if current!=row['value']:
                        row['status']='写入请求处理中';row['sent']=True
                        adapter.write(row['port'],row['value'])
                    else: row['status']='已经是目标值，未重复写出'
                    self.manual.arm();actual=adapter.snapshot();row['actual']=int(bool(actual['do']>>row['port']&1))
                    if row['actual']==row['value']: row['status']='DO 读回已确认' if row['sent'] else '已经是目标值，未重复写出'
                    elif row['sent']:row['status']='已发出，等待读回'
                    self.emit('probe_step',request_id=request_id,rows=rows)
                    sample()
            deadline=self.manual.clock()+2;readback_until=time.monotonic()+2;observe_until=time.monotonic()+data.get('observe_seconds',3)
            while time.monotonic()<observe_until or time.monotonic()<readback_until and any(r['actual']!=r['value'] for r in rows):
                check()
                with self.adapter_lock:
                    state=adapter.snapshot()
                    for row in rows:
                        valid=row['port']<state['do_length'] and ('valid_do_ports' not in state or row['port'] in state['valid_do_ports'])
                        row['actual']=int(bool(state['do']>>row['port']&1)) if valid else None
                        if valid and row['actual']==row['value']: row['status']='DO 读回已确认' if row['sent'] else '已经是目标值，未重复写出'
                        elif self.manual.clock()>=deadline: row['status']='未达到目标或读回未知；未重发'
                    sample();self.emit('probe_step',request_id=request_id,rows=rows)
                if self.probe_stop.wait(.1): check()
            success=all(r['actual']==r['value'] for r in rows)
            message='本次 DO 目标均已读回确认；DI 变化已列出。' if success else '部分输出未达到目标；请查看各行实际读回。'
        except Exception as exc:
            message=str(exc)
            for row in rows:
                if 'sequence' not in row:row['status']='未发送'
                elif row['status']=='写入请求处理中':row['status']='请求结果未确认，未重发';row['actual']=None
        finally:
            with self.adapter_lock:
                self.probe_active = False
                if not success:self.manual_lock('本次核对未完成，手动使能已关闭；已写出的值保持不变。')
            self.emit('probe_done',message,request_id=request_id,rows=rows,di_changes=changes,success=success,port_space=space)

    def observe_manual_readback(self, state):
        pending = self.pending_write
        if not pending: return
        valid = 'valid_do_ports' not in state or pending['port'] in state['valid_do_ports']
        actual = int(bool(state['do'] >> pending['port'] & 1)) if valid else None
        confirmed = actual == pending['requested'] if valid else False
        timed_out = self.manual.clock() >= pending['deadline']
        if confirmed or timed_out or not valid:
            self.pending_write = None
            if not confirmed: self.manual_lock('输出未达到目标，已锁定；未自动重发。')
            self.emit('manual_result', ('DO%d 读回已确认：%d。' % (pending['port'], actual)) if confirmed else
                      ('DO%d 请求已发出，但设备读回未达到目标；未自动重发。' % pending['port']),
                      port=pending['port'], requested=pending['requested'], actual=actual,
                      request_id=pending['request_id'], confirmed=confirmed, timed_out=timed_out)

    def load_panel_relations(self, config_path):
        source = Path(config_path).parent.parent
        candidates = list((source / 'Viz-Workflow').glob('*.viz'))
        if len(candidates) == 1:
            try:
                relations = import_viz_relations(candidates[0])
                names = {}
                def collect(node):
                    if isinstance(node, dict):
                        if node.get('type') == 'set_do' and node.get('source', 0) == 0:
                            for signal in node.get('digital_list') or []:
                                label = str(signal.get('comment', '')).strip()
                                if label:
                                    values = names.setdefault(str(signal['port']), [])
                                    if label not in values: values.append(label)
                        for child in node.values(): collect(child)
                    elif isinstance(node, list):
                        for child in node: collect(child)
                collect(Document(candidates[0]).obj.get('mission', {}))
                self.emit('panel_relations', '已读取原流程中的 DO→DI 候选关系。', relations=relations,
                          path=str(candidates[0]), port_space='workstation', output_names={p: ' / '.join(v) for p,v in names.items()})
            except Exception as exc:
                self.emit('panel_relations', '原流程关系读取失败：' + str(exc), relations=[])
        else:
            self.emit('panel_relations', '未找到唯一原流程，可用动作示教记录对应关系。', relations=[])

    def manual_lock(self, message=''):
        self.manual.disarm(); self.manual_status(message)

    def emit(self, kind, message='', **fields):
        for key in ('di', 'do'):
            if key in fields: fields[key] = str(fields[key])
        with self.output_lock:
            print(json.dumps(dict(type=kind, message=message, **fields), ensure_ascii=False), flush=True)

    def poll(self):
        while not self.done.wait(.1):
            with self.adapter_lock:
                if self.manual.expire(): self.manual_status('%g 秒无手动操作，已自动锁定；DO 保持原值。' % self.manual.seconds)
                if self.adapter:
                    try:
                        state = self.panel_snapshot()
                        self.observe_manual_readback(state)
                        self.emit('state', manual_enabled=self.manual.remaining() > 0,
                                  manual_remaining=self.manual.remaining(), **state)
                    except Exception as e:
                        self.manual_lock('通信异常，手动控制已锁定。')
                        self.stop.set(); self.emit('io_error', str(e))

    def run_sequence(self, plan):
        def forward(kind,message='',**data):
            if kind=='sequence_sample':
                with self.adapter_lock:
                    snapshot=self.panel_snapshot()
                    self.emit('state',manual_enabled=self.manual.remaining()>0,manual_remaining=self.manual.remaining(),**snapshot)
            else:self.emit(kind,message,**data)
        try:
            SequenceRunner(self.adapter, forward, self.stop,{'workstation':self.panel_adapter} if self.panel_adapter else None).run(plan)
            with self.adapter_lock:
                if not self.stop.is_set() and self.manual.held:self.manual.arm();self.manual_status('执行完成，开始使能空闲倒计时。')
                else:self.manual_lock('已停止，手动使能保持锁定。')
        except Stopped as e:
            with self.adapter_lock:self.manual_lock('已停止，手动使能已锁定；输出保持。')
            self.emit('sequence_stopped', str(e))
        except Exception as e:
            self.stop.set()
            with self.adapter_lock:self.manual_lock('执行失败，手动使能已锁定；输出保持。')
            self.emit('sequence_error', str(e))

    def disconnect(self):
        self.stop.set()
        self.probe_stop.set()
        if self.probe_thread and self.probe_thread.is_alive(): self.probe_thread.join(5)
        if self.probe_thread and self.probe_thread.is_alive(): raise RuntimeError('正在等待本次点位核对通信返回，请稍后断开。')
        if self.sequence and self.sequence.is_alive(): self.sequence.join(5)
        if self.sequence and self.sequence.is_alive(): raise RuntimeError('正在等待当前通信返回，请稍后断开。')
        with self.adapter_lock:
            self.manual_lock()
            if self.pending_write:
                pending = self.pending_write; self.pending_write = None
                self.emit('manual_result', '已断开；上次请求的输出读回未确认。',
                          port=pending['port'], requested=pending['requested'], actual=None,
                          request_id=pending['request_id'], confirmed=False, timed_out=False)
            if self.panel_adapter: self.panel_adapter.close(); self.panel_adapter = None
            if self.adapter: self.adapter.close(); self.adapter = None
        self.emit('disconnected', '已断开；未将 DO 自动清零。')

    def connect_center_service(self, data):
        from station_io_config import (hub_services, service_address, center_service_sample,
                                       native_clients, solution, validate, read_config, match_plc)
        from workstation_panel import WorkstationPanel, WorkstationPlcView

        selected = data['center_pick']
        endpoint, services, caller = hub_services(data['suite'], data)
        matches = [row for row in services('plc') if row.get('name') == selected['name']
                   and service_address(endpoint,row) == selected['address']]
        if endpoint != selected['hub_address'] or len(matches) != 1:
            raise ValueError('所选 PLC 服务已变化，请重新读取 Center。')
        plc = OnlinePlcReadback(caller(matches[0]), selected['plc_type'], selected['ip'],
                                identity=selected['identity'])
        state = plc.snapshot()
        mapping = dict(path='',segments=None,message='Center PLC · 实际位号 · 只读')
        detail = '未核对原生 IO 映射'
        panel = None
        if data.get('scheme_root') and data.get('mapping_path'):
            try:
                _, path, _ = solution({'root':data['scheme_root']})
                cfg = validate(read_config(path),data['suite'])
                _, scheme_services, _ = native_clients(data['suite'],data,path)
                status = plc.call('getPlcStatus')
                if center_service_sample(status) != selected['identity'] or not match_plc(status,cfg):
                    raise ValueError('所选 PLC 与当前方案参数不一致')
                if cfg['service_name'] != selected['name'] or not any(
                    row.get('name') == selected['name'] and service_address(endpoint,row) == selected['address']
                    for row in scheme_services('plc')):
                    raise ValueError('所选服务与当前方案不同')
                meta = display_mapping(dict(data,path=str(path)),verify_live=True)
                if meta.get('plc_service') != selected['name']:
                    raise ValueError('IO 映射的 PLC 服务与所选服务不同')
                panel = WorkstationPanel.discover(data['suite'], meta, cfg, strict_plc=True)
                if panel is None:
                    raise ValueError('未找到可用的原生 IO 映射')
                state = panel.snapshot()
                panel.assert_control_route(state)
                mapping = panel.numbering(state)
                self.config = cfg
            except (ValueError, ConnectionError, OSError, TimeoutError) as exc:
                if panel is not None:
                    panel.close()
                panel = None
                detail = str(exc)
                state = plc.snapshot()
        if panel is None:
            state['read_only_reason'] = detail
        else:
            self.panel_adapter = panel
        self.adapter = WorkstationPlcView(panel) if panel else plc
        self.numbering = mapping
        self.emit('io_mapping', **mapping)
        self.emit('connected','已复用 Center PLC · '+('实际位号只读' if panel is None else '已核对原生 IO 映射'),
                  **state)

    def command(self, data):
        action = data.get('action')
        if action == 'config':
            self.config = load_io_config(data['path'], data['suite']); self.emit('config', '已读取 PLC 配置。', config=self.config)
            self.numbering = display_mapping(data,verify_live=True);self.emit('io_mapping', **self.numbering)
        elif action == 'read_viz_do':
            from io_mapping_probe import extract_viz_do
            self.emit('viz_do_list','已只读列出全部设置 DO 步骤；尚未导入或写出。',rows=extract_viz_do(data['path']),path=data['path'])
        elif action == 'read_viz_names':
            from io_mapping_probe import extract_viz_signal_names
            self.emit('viz_signal_names', '已读取 DO / DI 后的备注。', rows=extract_viz_signal_names(data['path']), path=data['path'])
        elif action == 'probe_preview':
            with self.adapter_lock:
                _,rows,space=self.probe_preflight(data)
            self.emit('probe_preview','映射已解析，尚未发送输出。',rows=rows,port_space=space,request_id=str(data.get('request_id','')))
        elif action == 'manual_probe':
            from io_mapping_probe import validate_probe_rows
            with self.adapter_lock:
                if self.probing() or self.pending_write or self.sequence and self.sequence.is_alive(): raise ValueError('当前操作尚未结束，请先核对结果。')
                self.manual.require()
                if data.get('order','zero_first') not in ('zero_first','input'): raise ValueError('写出顺序无效。')
                data=dict(data,observe_seconds=finite_number(data.get('observe_seconds',3),'DI 观察时间'))
                adapter,rows,space=self.probe_preflight(data);validate_probe_rows(rows)
                self.probe_stop.clear()
                self.probe_active = True
                self.emit('probe_started','多点核对开始；不保存为动作，输出逐位发送。',rows=rows,request_id=str(data.get('request_id','')),port_space=space)
                self.probe_thread=threading.Thread(target=self.run_probe,args=(data,adapter,rows,space),daemon=True);self.probe_thread.start()
        elif action == 'probe_stop':
            self.probe_stop.set();self.emit('probe_stopping','正在停止本次核对；已写出的输出保持原值。')
        elif action == 'import_viz':
            mapping = None
            if data.get('config_path'):
                from viz_block_export import load_mapping
                mapping = load_mapping(data['suite'], data['config_path'], data.get('mapping_path'))
            self.emit('relations', '已提取候选 DO→DI 关系，须核对 PLC 实际点位和条件。', relations=import_viz_relations(data['path'], mapping))
        elif action == 'export_viz':
            from viz_block_export import load_mapping, export_blocks
            mapping = load_mapping(data['suite'], data['config_path'], data.get('mapping_path'))
            result = export_blocks(data['plan'], data.get('block_ids') or [data['block_id']], data['path'], mapping)
            message = '已导出独立 Viz 步骤组合：' + result['path'] + '。点位换算：' + '; '.join(result['ports'])
            if result['offline_policy']=='zero':
                message += '。注意：原映射的 PLC 断线策略为置零，等待 DI=0 时须核对断线行为；原配置未改动。'
            self.emit('viz_exported', message, result=result)
        elif action == 'connect':
            if self.adapter: raise ValueError('已经连接，请先断开。')
            if data.get('center_pick'):
                with self.adapter_lock:
                    self.connect_center_service(data)
                return
            if data.get('force_direct') is True:
                from station_io_config import read_config, validate
                config=validate(read_config(Path(data['path'])),data['suite'])
                with self.adapter_lock:
                    adapter=InstalledAdapter(data['suite'],config,force_direct=True)
                    try:
                        state=adapter.snapshot()
                    except Exception:
                        adapter.close()
                        raise
                    self.config=config
                    self.adapter=adapter
                    self.numbering=dict(path='',segments=None,message='PLC 直连 · 实际位号')
                    self.emit('io_mapping', **self.numbering)
                    self.emit('connected','PLC 直连已读回 · 输出保持锁定。',**state)
                return
            self.config = load_io_config(data['path'], data['suite'])
            mapping_error = None
            reuse = data.get('scheme_root')
            plc_reader = None
            if reuse:
                from station_io_config import solution, native_clients, native_plc_service, validate, read_config
                from workstation_panel import WorkstationPanel
                _, scheme_path, _ = solution({'root': reuse})
                if scheme_path.resolve() != Path(data['path']).resolve():
                    raise ValueError('所选 PLC 文件不属于当前方案。')
                self.config = validate(read_config(scheme_path),data['suite'])
                endpoint = WorkstationPanel.endpoints(dict(config_path=str(scheme_path),hub_address=data.get('hub_address')))[0]
                data = dict(data,hub_address=endpoint)
                _, services, caller = native_clients(data['suite'],data,scheme_path)
                row = native_plc_service(services,self.config)
                kind = self.config['plc_type']
                plc_reader = OnlinePlcReadback(caller(row),kind,self.config[kind]['ip'],expected=self.config)
            try:
                numbering = display_mapping(data,verify_live=True)
            except ValueError as error:
                mapping_error = error
                numbering = dict(config_path=data['path'],hub_address=data.get('hub_address'))
            with self.adapter_lock:
                from workstation_panel import WorkstationPanel,WorkstationPlcView
                try:
                    if not mapping_error:
                        try:
                            self.panel_adapter=WorkstationPanel.discover(data['suite'],numbering,self.config,strict_plc=bool(reuse))
                        except (ValueError,ConnectionError) as error:
                            mapping_error=error
                    if self.panel_adapter:self.adapter=WorkstationPlcView(self.panel_adapter)
                    else:
                        if numbering.get('plc_service')!=numbering.get('configured_service') and not mapping_error:
                            mapping_error=ValueError('IO 映射服务名称不同，在线路由尚未确认。')
                        self.adapter=plc_reader if reuse else OnlinePlcReadback.discover(data['suite'],numbering,self.config,not mapping_error)
                        if getattr(self.adapter,'read_only',False):
                            numbering=dict(path='',segments=None,message='在线 PLC 只读 · 显示实际位号。')
                        elif mapping_error:
                            raise mapping_error
                        elif self.adapter is None:
                            self.adapter=InstalledAdapter(data['suite'],self.config)
                    if reuse and self.panel_adapter:
                        plc_reader.snapshot()
                    state=self.panel_snapshot()
                    if state.get('read_only'):
                        state['read_only_reason']='PLC 有读回 · '+(str(mapping_error) if mapping_error else '未确认可写路由')
                    if self.panel_adapter:numbering=self.panel_adapter.numbering(state)
                    elif numbering.get('robot_ip'):
                        state['mode']+=' · 仅 PLC；机器人 IO 未接通'
                        self.emit('routing_warning','当前只有 PLC 通道，机器人 DO 不会改成 PLC 点号。请在连接配置填写 Viz 工作站服务地址，例如 192.168.1.2:5308。')
                    self.numbering=numbering;self.emit('io_mapping',**numbering)
                except Exception:
                    if self.panel_adapter:self.panel_adapter.close()
                    if self.adapter:self.adapter.close()
                    self.panel_adapter=None;self.adapter=None;raise
            self.load_panel_relations(data['path'])
            self.emit('connected', 'PLC 已读取 · 只读观察。' if state.get('read_only') else 'IO 已连接。', **state)
        elif action == 'run':
            try:
                if not self.adapter: raise ValueError('请先连接 IO。')
                if self.probing(): raise ValueError('多点核对仍在进行，请先结束。')
                if self.pending_write: raise ValueError('上次手动输出仍在等待读回，请先核对结果。')
                if self.sequence and self.sequence.is_alive(): raise ValueError('流程正在执行。')
                self.manual.require()
                state = self.adapter.snapshot()
                spaces={'workstation':self.panel_adapter.snapshot()} if self.panel_adapter else None
                validate_plan(data['plan'], state['di_length'], state['do_length'],spaces)
                with self.adapter_lock:self.manual.hold();self.manual_status('执行中暂停使能空闲计时。')
                self.stop.clear(); self.sequence = threading.Thread(target=self.run_sequence, args=(data['plan'],), daemon=True)
                self.emit('running', '流程开始。'); self.sequence.start()
            except Exception:
                self.stop.set()
                with self.adapter_lock:self.manual_lock('执行请求未完成，已锁定使能。')
                raise
        elif action == 'manual_enable':
            with self.adapter_lock:
                if data.get('enabled') is not True:
                    if self.probing(): self.probe_stop.set()
                    self.manual_lock('手动控制已锁定；DO 保持原值。'); return
                if not self.adapter: raise ValueError('请先连接 IO。')
                if getattr(self.adapter,'read_only',False): raise ValueError('当前 PLC 会话只读。')
                if self.sequence and self.sequence.is_alive(): raise ValueError('请先停止流程，再开启手动使能。')
                seconds=finite_number(data.get('idle_seconds',self.manual.seconds),'使能空闲秒数')
                if seconds<=0:raise ValueError('使能空闲秒数须大于 0。')
                try:
                    state=self.panel_snapshot()
                    if self.panel_adapter:self.panel_adapter.assert_control_route(state)
                except Exception:
                    self.manual_lock('IO 数据异常，手动控制已锁定。'); raise
                self.manual.seconds=seconds
                self.manual.arm(); self.manual_status('手动使能已开启；%g 秒无操作自动锁定。' % seconds)
        elif action == 'manual_toggle':
            with self.adapter_lock:
                if not self.adapter: raise ValueError('请先连接 IO。')
                if self.probing(): raise ValueError('多点核对仍在进行，请先结束。')
                if self.pending_write: raise ValueError('上次 DO 请求仍在等待读回；没有重复发送。')
                if self.sequence and self.sequence.is_alive(): raise ValueError('流程执行中，不能手动写入。')
                if self.manual.expire(): self.manual_status('手动使能已超时。')
                self.manual.require()
                if not re.fullmatch(r'\d+', str(data.get('port', ''))): raise ValueError('DO 位号须为非负整数。')
                port = int(data['port'])
                if data.get('port_space', 'plc') != ('workstation' if self.panel_adapter else 'plc'):
                    raise ValueError('面板编号来源已变化，请重新连接。')
                try: state = self.panel_snapshot()
                except Exception:
                    self.manual_lock('IO 数据异常，手动控制已锁定。'); raise
                if port >= state['do_length']: raise ValueError('DO 位号超出实际范围。')
                if 'valid_do_ports' in state and port not in state['valid_do_ports']:
                    raise ValueError('DO%d 的设备当前没有有效读回。' % port)
                # A UI target is fixed at click time. If another source already reached
                # it, do not turn that output back off; legacy commands toggle readback.
                previous = int(bool(state['do'] >> port & 1))
                if 'expected' in data and data['expected'] != previous:
                    raise ValueError('该 DO 已变化，本次未发送，请按最新读回重新操作。')
                value = data.get('target', 1 - previous)
                if value not in (0, 1) or not isinstance(value, int): raise ValueError('输出目标只能为 0 或 1。')
                self.manual.arm()
                try:
                    if previous != value:
                        (self.panel_adapter or self.adapter).write(port, value)
                        actual = self.panel_snapshot()
                    else: actual = state  # Already at the requested target; do not toggle it back.
                except Exception as e:
                    self.manual_lock('写入或读回失败，手动控制已锁定；没有自动重发。')
                    self.emit('manual_error', str(e), port=port, request_id=str(data.get('request_id', ''))); return
                actual_value = int(bool(actual['do'] >> port & 1))
                confirmed = actual_value == value
                if not confirmed:
                    self.pending_write = dict(port=port, requested=value, request_id=str(data.get('request_id', '')),
                                              deadline=self.manual.clock() + 2)
                self.emit('manual_write', 'DO%d 已请求 %d→%d，以设备读回显示为准。' % (port, previous, value),
                          port=port, previous=previous, requested=value,
                          actual=actual_value, confirmed=confirmed, request_id=str(data.get('request_id', '')))
                self.emit('state', manual_enabled=self.manual.remaining() > 0,
                          manual_remaining=self.manual.remaining(), **actual)
        elif action == 'stop':
            self.stop.set()
            with self.adapter_lock:self.manual_lock('停止并锁定使能；已写入 DO 保持当前值。')
            self.emit('stopping', '停止发送后续信号；已写入 DO 保持当前值。')
        elif action == 'disconnect': self.disconnect()
        elif action == 'exit': self.disconnect(); self.done.set()
        else: raise ValueError('未知指令。')

    def main(self):
        threading.Thread(target=self.poll, daemon=True).start()
        self.emit('ready', '未连接 PLC。')
        try:
            for line in sys.stdin:
                data = {}
                try:
                    data = json.loads(line); self.command(data)
                except Exception as e: self.emit('error', str(e), action=data.get('action') if isinstance(data,dict) else '', request_id=data.get('request_id','') if isinstance(data,dict) else '')
                if self.done.is_set(): break
        finally:
            self.done.set(); self.disconnect()


if __name__ == '__main__':
    if hasattr(sys.stdin, 'reconfigure'): sys.stdin.reconfigure(encoding='utf-8', errors='strict')
    if hasattr(sys.stdout, 'reconfigure'): sys.stdout.reconfigure(encoding='utf-8', errors='replace')
    Worker().main()
