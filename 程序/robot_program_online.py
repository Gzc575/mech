"""Read and update the controller's loaded program through its vendor interface."""
from datetime import datetime, timezone
import difflib
import hashlib
import ipaddress
import json
import math
import os
import queue
from pathlib import Path
import re
import shutil
import subprocess
import struct
import threading
import time
from urllib.parse import quote, urlencode
from uuid import uuid4
from xml.etree.ElementTree import ParseError, parse

from robot_program_upload import abb_identity, fields, one_text
from denso_program_online import DensoProgram, DensoRc8
from rokae_xcore import RokaeXCore
from ur_program_online import UrScriptProgram, UrDashboard
from yaskawa_program_files import FileTransfer, JOB_NAME, active_job, checked_name, select_job
from native_vision_cycle import integer, read_pulse_text, yaskawa_job


def canonical_text(text):
    return text.replace('\r\n', '\n').replace('\r', '\n').strip('\n')


class AbbRapidProgram:
    def __init__(self, connection):
        self.connection = connection
        self.system, self.version, self.model = abb_identity(connection)
        self.identity = f'{self.model} · RobotWare {self.version}'

    def status(self):
        return dict(identity=self.identity, edit_target='已加载的 RAPID 模块')

    def tasks(self):
        xml = self.connection.request('/rw/rapid/tasks')
        return [row.get('title') for row in fields(xml, 'rap-task-li') if row.get('title')]

    def modules(self, task):
        if task not in self.tasks():
            raise ValueError('控制器当前任务已变化，请重新读取。')
        xml = self.connection.request('/rw/rapid/modules?' + urlencode({'task': task}))
        return [dict(name=child_text(row, 'name'), editable=child_text(row, 'type') == 'ProgMod')
                for row in fields(xml, 'rap-module-info-li')]

    def read(self, task, module):
        item = next((row for row in self.modules(task) if row['name'] == module), None)
        if item is None:
            raise ValueError('控制器当前模块已变化，请重新读取。')
        path = module_path(task, module, resource='module-text')
        xml = self.connection.request(path)
        values = fields(xml, 'module-text')
        if len(values) != 1 or not values[0].text:
            raise ValueError('控制器将此模块返回为文件引用，当前在线编辑器需要完整模块正文。')
        text = canonical_text(values[0].text)
        count = one_text(fields(xml, 'change-count'), '模块版本号')
        revision = hashlib.sha256(('\0'.join((self.system, task, module, count, text))).encode()).hexdigest()
        return dict(task=task, module=module, text=text, revision=revision, editable=item['editable'])

    def require_stopped(self):
        xml = self.connection.request('/rw/rapid/execution')
        if one_text(fields(xml, 'ctrlexecstate'), '运行状态') != 'stopped':
            raise ValueError('控制器尚未停止，请在示教器停止后提交。')

    def execution(self, task, include_pose=True, stream=False):
        rows = fields(self.connection.request('/rw/rapid/tasks'), 'rap-task-li')
        active = [row for row in rows if child_text(row, 'active').lower() == 'on']
        names = [row.get('title') for row in rows]
        if task not in names:
            raise ValueError('控制器当前任务已变化。')
        state = self.connection.state()
        status = self.connection.value('/rw/rapid/execution', 'ctrlexecstate')
        pointers = {}
        for row in fields(self.connection.request('/rw/rapid/tasks/' + quote(task, safe='') + '/pcp'), 'pcp-info'):
            kind = row.get('title')
            if kind not in ('progpointer', 'motionpointer'):
                continue
            position, module, routine = '', '', ''
            for field in row.iter():
                names = field.get('class', '').split()
                if 'beginposition' in names:
                    position = (field.text or '').split(',', 1)[0]
                if 'modulename' in names or 'modulemame' in names:
                    module = field.text or ''
                if 'routinename' in names:
                    routine = field.text or ''
            if kind in ('progpointer', 'motionpointer') and module and position.isdecimal() and int(position) > 0:
                pointers[kind] = dict(module=module, line=int(position), routine=routine)
        ready = (status == 'stopped' and str(state.get('mode', '')).upper() == 'AUTO' and
                 state.get('servo') is True and state.get('alarm') is False and
                 len(active) == 1 and active[0].get('title') == task and
                 child_text(active[0], 'motiontask').lower() == 'true')
        stopped_pose = None
        joint_values = None
        single_arm = task == 'T_ROB1' and len(rows) == 1 and child_text(rows[0], 'motiontask').lower() == 'true'
        if (stream or include_pose and status == 'stopped') and single_arm:
            try:
                joints = fields(self.connection.request('/rw/motionsystem/mechunits/ROB_1/jointtarget'), 'ms-jointtarget')
                if len(joints) == 1 and joints[0].get('title') == 'ROB_1':
                    values = [float(child_text(joints[0], 'rax_' + str(i))) for i in range(1, 7)]
                    if all(map(math.isfinite, values)):
                        joint_values = values
                        if status == 'stopped' and include_pose:
                            stopped_pose = dict(label='ROB_1 关节角 (°)', values=values)
            except (OSError, RuntimeError, ValueError, ParseError):
                pass
        actual = None
        if stream and single_arm:
            try:
                data = self.connection.request('/rw/motionsystem/mechunits/ROB_1/robtarget?coordinate=Base')
                targets = fields(data, 'ms-robtargets')
                if len(targets) == 1 and targets[0].get('title') == 'ROB_1':
                    xyz = [float(child_text(targets[0], axis)) for axis in ('x', 'y', 'z')]
                    if all(map(math.isfinite, xyz)):
                        actual = dict(xyz_mm=xyz, frame='ABB ROB_1 Base · 当前工具')
                        try:
                            rotation = [float(child_text(targets[0], 'q' + str(i))) for i in range(1, 5)]
                            if all(map(math.isfinite, rotation)) and abs(sum(q*q for q in rotation)-1) < 0.01:
                                actual['qwxyz'] = rotation
                        except ValueError:
                            pass
            except (OSError, RuntimeError, ValueError, ParseError):
                pass
            if joint_values is not None:
                actual = actual or dict(frame='ABB ROB_1')
                actual['joint_native'] = joint_values
        return dict(task=task, execution=status, alarm=state.get('alarm'), actual_pose=actual,
                    ready=ready and 'progpointer' in pointers, stopped_pose=stopped_pose, **pointers)

    def execute(self, mode):
        endpoint = '/rw/rapid/execution'
        if mode == 'stop':
            self.connection.request(endpoint + '?action=stop', {'stopmode': 'stop', 'usetsp': 'normal'})
            return
        self.connection.request(endpoint + '?action=start',
                                dict(regain='continue', execmode='stepin' if mode == 'step' else 'continue',
                                     cycle='once', condition='none', stopatbp='enabled', alltaskbytsp='false'))

    def compile_task(self, task):
        """Build the loaded RAPID task and require an explicit build error readback."""
        endpoint = '/rw/rapid/tasks/' + quote(task, safe='')
        self.connection.request(endpoint + '?action=build', {}, timeout=30)
        xml = self.connection.request(endpoint + '/program/builderror?start=1&limit=30')
        try:
            errors = fields(xml, 'rap-builderrs')
            valid = fields(xml, 'state')
        except ParseError as error:
            raise ValueError('RAPID 编译错误列表格式无法核对。') from error
        if errors:
            messages = []
            for row in errors[:3]:
                details = {node.get('class'): node.text for node in row}
                messages.append(' '.join(str(details.get(key) or '') for key in
                                         ('ModuleName', 'row', 'column', 'error')).strip())
            raise ValueError('RAPID 编译未通过：' + '；'.join(messages))
        if not valid:
            raise ValueError('RAPID 编译错误列表格式无法核对。')

    def apply(self, task, module, revision, draft, compile_program=False):
        self.require_stopped()
        self.connection.request('/rw/mastership/rapid?action=request', {})
        result = None
        try:
            self.require_stopped()
            before, updated = compare_draft(self, task, module, revision, draft)
            backup = store_backup(task, module, before['text'])
            try:
                self.connection.request(module_path(task, module, action='set-module-text'), {'text': updated})
                if compile_program:
                    self.compile_task(task)
                after = self.read(task, module)
                if after['text'] != updated:
                    raise ValueError('运行任务中的模块回读与草稿不一致。')
            except (ValueError, OSError) as error:
                recovery = ''
                if compile_program:
                    try:
                        self.require_stopped()
                        observed = self.read(task, module)
                        if observed['text'] == updated:
                            self.connection.request(module_path(task, module, action='set-module-text'),
                                                    {'text': before['text']})
                        if self.read(task, module)['text'] == before['text']:
                            recovery = '原程序已恢复并读回。'
                    except (ValueError, OSError):
                        pass
                raise ValueError(f'写回未核验。{recovery}请先重新读取。备份 {backup}。{error}') from error
            result = dict(after, backup=str(backup), loaded_verified=True, compiled=compile_program)
        finally:
            try:
                self.connection.request('/rw/mastership/rapid?action=release', {})
            except (OSError, ValueError):
                if result is not None:
                    result['warning'] = '当前任务正文已核验，控制权释放未确认，请在控制器核对。'
        return result

    def validate_draft(self, module, draft):
        match = re.search(r'^\s*MODULE\s+([A-Za-z][A-Za-z_0-9]*)\b', draft, re.MULTILINE | re.IGNORECASE)
        if not match or match[1].casefold() != module.casefold() or not re.search(
                r'^\s*ENDMODULE\s*$', draft, re.MULTILINE | re.IGNORECASE):
            raise ValueError('草稿必须包含同名 MODULE 和 ENDMODULE。')
        if len(urlencode({'text': draft}).encode()) >= 100_000:
            raise ValueError('草稿超过控制器模块文本接口的请求大小。')

    def create(self, task, module, draft, compile_program=False):
        if not isinstance(module, str) or not re.fullmatch(r'[A-Za-z][A-Za-z_0-9]{0,31}', module):
            raise ValueError('RAPID 模块名须以英文字母开头，最多 32 个字符。')
        if not isinstance(draft, str) or '\0' in draft:
            raise ValueError('草稿内容无效。')
        text = canonical_text(draft)
        self.validate_draft(module, text)
        self.require_stopped()
        self.connection.request('/rw/mastership/rapid?action=request', {})
        result = None
        try:
            self.require_stopped()
            if any(row['name'].casefold() == module.casefold() for row in self.modules(task)):
                raise ValueError('任务已有同名模块，请换名或读取已有模块。')
            folder = 'GZC' + uuid4().hex[:16]
            self.connection.create_program_folder(folder)
            file = f'{folder}/{module}.mod'
            endpoint = '/fileservice/$home/' + file
            payload = (text.replace('\n', '\r\n') + '\r\n').encode('utf-8')
            self.connection.put_file(endpoint, payload)
            if self.connection.request(endpoint) != payload:
                raise ValueError('暂存文件读回不一致。')
            self.require_stopped()
            endpoint_task = '/rw/rapid/tasks/' + quote(task, safe='')
            loaded = False
            try:
                self.connection.request(endpoint_task + '?action=loadmod',
                                        {'modulepath': '$HOME/' + file, 'replace': 'false'})
                loaded = True
                if compile_program:
                    self.compile_task(task)
                after = self.read(task, module)
                if after['text'] != text:
                    raise ValueError('当前任务中新模块的正文与草稿不一致。')
            except (ValueError, OSError) as error:
                recovery = ''
                if compile_program and loaded:
                    try:
                        self.require_stopped()
                        if self.read(task, module)['text'] == text:
                            self.connection.request(endpoint_task + '?action=unloadmod', {'module': module})
                            if all(row['name'].casefold() != module.casefold() for row in self.modules(task)):
                                recovery = '本次新增模块已卸载。'
                    except (ValueError, OSError):
                        pass
                raise ValueError(f'新增结果未核验。{recovery}请刷新任务后核对。暂存文件 $HOME/{file}。{error}') from error
            result = dict(after, loaded_verified=True, compiled=compile_program)
        finally:
            try:
                self.connection.request('/rw/mastership/rapid?action=release', {})
            except (OSError, ValueError):
                if result is not None:
                    result['warning'] = '新模块已读回，控制权释放未确认，请在控制器核对。'
        return result


class YaskawaTeachReader:
    """One read-only vendor SDK session for the controller that owns the program adapter."""

    def __init__(self, address):
        dotnet = shutil.which('dotnet')
        helper = Path(__file__).resolve().parent / 'YMConnect' / 'ReadYaskawaTeachState.dll'
        host, port = address
        if not dotnet or not helper.is_file() or port != 10040:
            raise ValueError('六轴回读需要 .NET 8 和安川标准 HSES 端口 10040。')
        self.lines = queue.Queue()
        self.process = subprocess.Popen(
            [dotnet, str(helper), host, '--stream'], stdin=subprocess.PIPE,
            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, encoding='utf-8',
            creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
        threading.Thread(target=self._pump, daemon=True).start()

    def _pump(self):
        try:
            for line in self.process.stdout:
                self.lines.put(line)
        finally:
            self.lines.put(None)

    def read(self, tool):
        self.process.stdin.write(('' if tool is None else str(tool)) + '\n')
        self.process.stdin.flush()
        try:
            line = self.lines.get(timeout=2.5)
        except queue.Empty as error:
            raise ValueError('安川六轴回读超时。') from error
        if line is None:
            raise ValueError('安川六轴回读服务已退出。')
        try:
            values = json.loads(line)
        except ValueError as error:
            raise ValueError(line.strip()) from error
        if tool is None:
            values = {'joints': values}
        required = ('joints',) if tool is None else ('joints', 'tcp')
        if not isinstance(values, dict):
            raise ValueError('控制器没有返回有效的位姿。')
        for key in required:
            vector = values.get(key)
            if (not isinstance(vector, list) or len(vector) != 6 or
                    any(type(value) not in (int, float) or not math.isfinite(value) for value in vector)):
                raise ValueError('控制器没有返回有效的位姿。')
        return values

    def close(self):
        if self.process.poll() is None:
            self.process.terminate()
        try:
            self.process.wait(timeout=.5)
        except subprocess.TimeoutExpired:
            self.process.kill()
            self.process.wait()
        finally:
            self.process.stdin.close()
            self.process.stdout.close()


def read_yaskawa_base_tcp(connection):
    raw = connection.exchange(0x75, 101, 0, 1)
    if len(raw) != 52 or struct.unpack_from('<I', raw)[0] != 16:
        raise ValueError('控制器未返回安川 R1 基座 TCP。')
    fields_r1 = struct.unpack_from('<6i', raw, 20)
    values = [value / scale for value, scale in zip(fields_r1, (1000, 1000, 1000, 10000, 10000, 10000))]
    tool = struct.unpack_from('<I', raw, 8)[0]
    return dict(xyzrxyz=values, frame=f'安川 R1 Base · 工具 {tool}')


def read_yaskawa_teach_state(connection, tool):
    now = time.monotonic()
    if getattr(connection, 'teach_read_retry', 0) > now:
        raise ValueError(connection.teach_read_error)
    try:
        reader = getattr(connection, 'teach_read_session', None)
        if reader is None:
            reader = YaskawaTeachReader(connection.address)
            connection.teach_read_session = reader
        return reader.read(tool)
    except (OSError, ValueError) as error:
        if getattr(connection, 'teach_read_session', None) is not None:
            connection.teach_read_session.close()
            connection.teach_read_session = None
        connection.teach_read_retry = now + 8
        connection.teach_read_error = str(error)
        raise ValueError(str(error)) from error


class YaskawaJobProgram:
    task_name = '控制柜作业'

    def __init__(self, connection):
        self.connection = connection
        self.files = FileTransfer((connection.address[0], connection.program_file_port))

    def status(self):
        try:
            job = active_job(self.connection)
            active = job['name'] or '未选中'
        except (RuntimeError, OSError, ValueError):
            active = '未能读取'
        return dict(identity=f'安川 · {self.connection.address[0]}', active='主任务 '+active,
                    active_module=(active.upper() if active.upper().endswith('.JBI') else active.upper()+'.JBI')
                    if active.isascii() else '',
                    edit_target='控制柜 JBI 文件')

    def tasks(self):
        return [self.task_name]

    def modules(self, task):
        self.require_task(task)
        names = sorted({word for word in re.split(rb'[\r\n\x00\t ]+', self.files.download()) if word})
        entries = [raw.decode('ascii', errors='replace') for raw in names]
        return [dict(name=name, editable=True) for name in entries if JOB_NAME.fullmatch(name)]

    def read(self, task, module):
        self.require_task(task)
        raw = self.files.download(module)
        if not raw:
            raise ValueError('控制柜返回了空作业。')
        revision = hashlib.sha256(checked_name(module) + b'\0' + raw).hexdigest()
        return dict(task=task, module=module, text=canonical_text(raw.decode('ascii', errors='backslashreplace')),
                    revision=revision, editable=raw.isascii(), raw=raw)

    def require_task(self, task):
        if task != self.task_name:
            raise ValueError('请选择安川控制柜作业。')

    def require_stopped(self):
        state = self.connection.state()
        if state['running'] is not False or state['alarm'] or state['error']:
            raise ValueError('控制柜未处于正常停止状态，请在示教器核对。')

    def validate_draft(self, module, draft):
        checked_name(module)
        if not draft.isascii():
            raise ValueError('目前可写回 ASCII 作业。带本地编码的文件可查看。')
        lines = [line.strip() for line in draft.split('\n')]
        names = [(index, line.split()[1:]) for index, line in enumerate(lines)
                 if line.split()[:1] == ['//NAME']]
        if (lines[0] != '/JOB' or lines[-1] != 'END' or len(names) != 1 or
                names[0][1] != [module[:-4]] or lines.count('//INST') != 1 or
                not 0 < names[0][0] < lines.index('//INST') < len(lines) - 1):
            raise ValueError('JBI 作业头、名称或结束行不完整。')

    def apply(self, task, module, revision, draft, require_remote=False):
        ready = self.require_remote_stopped if require_remote else self.require_stopped
        ready()
        before, updated = compare_draft(self, task, module, revision, draft)
        original_file = before['raw']
        backup = store_backup(task, module[:-4], original_file, '.JBI')
        ready()
        compare_draft(self, task, module, revision, draft)
        separator = '\r\n' if b'\r\n' in original_file else '\n'
        terminal = separator if original_file.endswith(b'\n') else ''
        payload = (updated.replace('\n', separator) + terminal).encode('ascii')
        try:
            self.files.upload(module, payload)
            after = self.read(task, module)
            if after['text'] != updated:
                raise ValueError('JBI 文件回读与草稿不一致。')
        except (ValueError, OSError) as error:
            raise ValueError(f'作业写回未核验。请先重新读取。备份 {backup}。{error}') from error
        return dict(after, **self.status(), backup=str(backup), file_verified=True)

    def require_remote_stopped(self):
        state = self.connection.state()
        if (state.get('running') is not False or state.get('alarm') is not False or
                state.get('error') is not False or state.get('remote') is not True):
            raise ValueError('安川控制柜须处于远程、正常停止状态。')

    def execution(self, task, include_pose=True, stream=False, sync_joints=False, sync_tool=None):
        self.require_task(task)
        state = self.connection.state()
        job = active_job(self.connection)
        a, b = state['raw_status']
        cycle = {1: 'step', 2: 'once'}.get(a & 7)
        name = job['name'].upper()
        if name and not name.endswith('.JBI'):
            name += '.JBI'
        ready = (state['remote'] is True and state['running'] is False and
                 state['servo'] is True and not b & 0x3e and cycle is not None)
        stopped_pose = None
        actual = None
        if stream or (include_pose and not state['running']):
            try:
                reading = read_yaskawa_base_tcp(self.connection)
                values = reading['xyzrxyz']
                if not state['running']:
                    stopped_pose = dict(label='R1 基座 XYZ (mm) / Rx Ry Rz (°)', values=values)
                actual = dict(xyz_mm=values[:3], rxyz_deg=values[3:], frame=reading['frame'])
            except (OSError, RuntimeError, ValueError):
                pass
        if actual is not None and sync_joints:
            if type(sync_tool) is not int or not 0 <= sync_tool <= 63:
                sync_tool = None
            try:
                pose = read_yaskawa_teach_state(self.connection, sync_tool)
                actual['joints_deg'] = pose['joints']
                actual['model'] = 'GP12'
                if sync_tool is not None:
                    actual.update(xyz_mm=pose['tcp'][:3], rxyz_deg=pose['tcp'][3:],
                                  frame=f'安川 R1 Base · 工具 {sync_tool}')
            except (OSError, ValueError) as error:
                actual['joint_error'] = str(error)
        return dict(task=task, execution='running' if state['running'] else 'stopped',
                    alarm=state['alarm'], ready=ready, cycle=cycle, stopped_pose=stopped_pose, actual_pose=actual, hold=bool(b & 8),
                    hold_release_ready=state['remote'] and not state['running'] and (b & 0x7e) == 8,
                    progpointer=dict(module=name, line=job['line'], step=job['step']))

    def execute(self, mode):
        if mode == 'stop':
            self.connection.exchange(0x83, 1, 1, 0x10, b'\1\0\0\0')
            return
        self.connection.exchange(0x86, 1, 1, 0x10, b'\1\0\0\0')

    def release_command_hold(self, task, module, line, step):
        before = self.execution(task, include_pose=False)
        if before['progpointer'] != dict(module=module, line=line, step=step):
            raise ValueError('当前作业或行号已变化，请重新核对。')
        if not before['hold_release_ready']:
            raise ValueError('请确认控制柜处于远程停止、伺服关闭、无报警且只有 PC 指令保持。')
        self.connection.exchange(0x83, 1, 1, 0x10, struct.pack('<I', 2))
        for delay in (0, 0.1, 0.2):
            time.sleep(delay)
            after = self.execution(task, include_pose=False)
            if not after['hold']:
                return dict(after, requested='release_hold')
        raise ValueError('已发送解除指令，但未读回保持解除。请核对控制柜状态。')

    def publish_job(self, task, module, revision, draft):
        self.require_remote_stopped()
        previous = active_job(self.connection)
        result = self.apply(task, module, revision, draft, require_remote=True)
        return self.verify_selection(task, module, previous, result)

    def publish_new_cycle(self, task, module, source, source_revision, draft):
        self.require_remote_stopped()
        if source is not None and self.read(task, source)['revision'] != source_revision:
            raise ValueError('来源作业已变化，请重新读取并生成。')
        self.validate_draft(module, draft)
        installed = {job['name'] for job in self.modules(task)}
        if module in installed or module == source:
            raise ValueError('柜内已有同名作业，请换一个新作业名。')
        required = {name + '.JBI' for name in re.findall(r'(?m)^[ \t]*CALL JOB:([A-Z0-9_+-]+)(?=[ \t\r\n]|$)', draft)}
        missing = required - installed
        if missing:
            raise ValueError('控制柜缺少子作业：' + '、'.join(sorted(missing)))
        previous = active_job(self.connection)
        self.require_remote_stopped()
        if module in {job['name'] for job in self.modules(task)}:
            raise ValueError('作业名称已被使用，请重新生成。')
        self.files.upload(module, (draft.replace('\n', '\r\n') + '\r\n').encode('ascii'))
        result = self.read(task, module)
        if result['text'] != draft:
            raise ValueError('新作业上传后正文读回不一致，未选择为主任务。')
        return self.verify_selection(task, module, previous, dict(result, file_verified=True))

    def verify_selection(self, task, module, previous, result):
        selection_attempted = False
        try:
            if self.read(task, module)['revision'] != result['revision']:
                raise ValueError('作业在传输后发生变化。')
            self.require_remote_stopped()
            if active_job(self.connection) != previous:
                raise ValueError('主任务作业或执行位置已变化，请重新核对。')
            selection_attempted = True
            select_job(self.connection, module)
            deadline = time.monotonic() + 1.5
            while active_job(self.connection)['name'].upper() not in (module, module[:-4]):
                if time.monotonic() >= deadline:
                    raise ValueError('控制器当前选中作业与提交目标不一致。')
                time.sleep(0.15)
            if self.read(task, module)['revision'] != result['revision']:
                raise ValueError('选择作业后重新读取的正文与上传版本不一致。')
            self.require_remote_stopped()
            if active_job(self.connection)['name'].upper() not in (module, module[:-4]):
                raise ValueError('核对正文期间，主任务选中了其他作业。')
        except (OSError, RuntimeError, ValueError) as error:
            step = '已请求选择作业，最终状态未核验' if selection_attempted else '未发送作业选择指令'
            backup = '备份 ' + result['backup'] + '。' if result.get('backup') else ''
            raise ValueError(f'JBI 上传后已读回。{step}。{backup}{error}') from error
        return dict(result, loaded_verified=True, interpreted_job=True, active='主任务 ' + module[:-4])


def apply_file_program(adapter, task, module, revision, draft):
    adapter.require_stopped()
    before, updated = compare_draft(adapter, task, module, revision, draft)
    name, extension = module.rsplit('.', 1)
    backup = store_backup(task, name, before['raw'], '.' + extension)
    separator = '\r\n' if b'\r\n' in before['raw'] else '\n'
    terminal = separator if before['raw'].endswith(b'\n') else ''
    payload = (updated.replace('\n', separator) + terminal).encode('utf-8')

    def recheck():
        adapter.require_stopped()
        compare_draft(adapter, task, module, revision, draft)

    try:
        adapter.publish(module, payload, recheck)
        after = adapter.read(task, module)
        if after['raw'] != payload:
            raise ValueError('控制器文件与提交内容不一致。')
    except (ValueError, OSError, subprocess.TimeoutExpired) as error:
        raise ValueError(f'程序文件提交未核验。请先重新读取。备份 {backup}。{error}') from error
    return dict(after, **adapter.status(), backup=str(backup), file_verified=True)


def module_path(task, module, **params):
    if not re.fullmatch(r'[A-Za-z][A-Za-z_0-9]*', module):
        raise ValueError('模块标识无效。')
    return '/rw/rapid/modules/' + module + '?' + urlencode(dict(task=task, **params))


def child_text(row, name):
    return one_text([child for child in row.iter() if name in child.get('class', '').split()], name)


def compare_draft(adapter, task, module, revision, draft):
    current = adapter.read(task, module)
    if not current['editable']:
        raise ValueError('这个程序对象当前只能读取。')
    if not revision or current['revision'] != revision:
        raise ValueError('控制器中的程序已变化，请保留草稿并重新核对在线原文。')
    if not isinstance(draft, str) or '\0' in draft:
        raise ValueError('草稿内容无效。')
    updated = canonical_text(draft)
    if current['text'] == updated:
        raise ValueError('草稿还没有修改。')
    adapter.validate_draft(module, updated)
    return current, updated


def store_backup(task, module, content, extension='.mod'):
    root = Path(os.environ['LOCALAPPDATA'], 'MECH-GZC-Scene-Preview', 'robot_program_backups')
    root.mkdir(parents=True, exist_ok=True)
    stamp = datetime.now(timezone.utc).strftime('%Y%m%dT%H%M%SZ')
    safe_task = re.sub(r'[^A-Za-z0-9_-]', '_', task)
    backup = root / f'{stamp}-{safe_task}-{module}-{uuid4().hex[:10]}{extension}'
    with backup.open('xb') as stream:
        stream.write(content.encode('utf-8') if isinstance(content, str) else content)
        stream.flush()
        os.fsync(stream.fileno())
    return backup


def online_program(controller, command):
    if controller.adapter is None or command.get('session') != controller.session:
        raise ValueError('控制器连接已变化，请重新读取。')
    transport = controller.adapter
    action = command['action']
    if isinstance(transport, RokaeXCore):
        if action == 'program_online_tasks':
            return transport.projects()
        raise ValueError('珞石连接只能读取工程列表。请打开本机 RL 模块编辑。')
    if action == 'program_online_pose':
        if not isinstance(transport, (UrDashboard, DensoRc8)):
            raise ValueError('该控制器尚未接入独立的实机位姿读取。')
        return dict(actual_pose=transport.pose())
    if transport.brand == 'ABB' and hasattr(transport, 'put_file'):
        adapter = AbbRapidProgram(transport)
    elif transport.brand == 'YASKAWA' and hasattr(transport, 'program_file_port'):
        adapter = YaskawaJobProgram(transport)
    elif isinstance(transport, UrDashboard):
        adapter = UrScriptProgram(transport)
    elif isinstance(transport, DensoRc8):
        adapter = DensoProgram(transport)
    else:
        raise ValueError('当前连接尚未接入在线程序管理。原生导出入口仍可使用。')
    task, module = command.get('task'), command.get('module')
    if action == 'program_online_generate_cycle' and isinstance(adapter, YaskawaJobProgram):
        return generate_yaskawa_cycle(adapter, command, task, module)
    if action == 'program_online_test_point' and isinstance(adapter, YaskawaJobProgram):
        adapter.require_task(task)
        slot = integer(command.get('slot'), 0, 2, '采样点序号')
        pose = read_yaskawa_teach_state(transport, None)
        point = read_yaskawa_pulse_point(adapter)
        if pose['joints'] != read_yaskawa_teach_state(transport, None)['joints']:
            raise ValueError('采样期间实机关节有变化，请停稳后再加入定点。')
        if slot:
            points = getattr(transport, 'gzc_test_points', {})
            points[slot] = point
            transport.gzc_test_points = points
            transport.gzc_test_draft = None
        return dict(point, joints_deg=pose['joints'])
    if action == 'program_online_generate_test' and isinstance(adapter, YaskawaJobProgram):
        adapter.require_task(task)
        points = getattr(transport, 'gzc_test_points', {})
        if set(points) != {1, 2}:
            raise ValueError('请在本次连接分别采样两个实机定点。')
        text = build_yaskawa_test_job(module, points[1], points[2], command.get('speed'))
        transport.gzc_test_draft = (module, text)
        return dict(module=module, task=task, text=text)
    if action in ('program_online_teach', 'program_online_visual', 'program_online_model_teach'):
        return capture_program_point(controller, adapter, command, task, module)
    if action in ('program_online_execution', 'program_online_execute'):
        if not isinstance(adapter, (AbbRapidProgram, YaskawaJobProgram)):
            raise ValueError('该连接暂未接入原生程序执行。')
        if action == 'program_online_execution':
            if isinstance(adapter, YaskawaJobProgram):
                return adapter.execution(task, stream=command.get('stream') is True,
                                         sync_joints=command.get('sync_joints') is True,
                                         sync_tool=command.get('sync_tool'))
            return adapter.execution(task, stream=command.get('stream') is True)
        return execute_online_program(controller, adapter, command, task, module)
    if action == 'program_online_tasks':
        return dict(tasks=adapter.tasks(), can_create=hasattr(adapter, 'create'),
                    deployment='compile' if isinstance(adapter, AbbRapidProgram) else
                    'job' if isinstance(adapter, YaskawaJobProgram) else '', **adapter.status())
    if action == 'program_online_modules':
        return dict(modules=adapter.modules(task), task=task)
    if action == 'program_online_create' and command.get('confirmed') is True and hasattr(adapter, 'create'):
        result = adapter.create(task, module, command.get('draft'))
        result.pop('raw', None)
        return result
    if action == 'program_online_read':
        result = adapter.read(task, module)
        result.pop('raw', None)
        return result
    if action == 'program_online_deploy' and command.get('confirmed') is True:
        draft, revision = command.get('draft'), command.get('revision')
        if isinstance(adapter, AbbRapidProgram):
            return (adapter.apply(task, module, revision, draft, compile_program=True) if revision else
                    adapter.create(task, module, draft, compile_program=True))
        if isinstance(adapter, YaskawaJobProgram) and revision:
            result = adapter.publish_job(task, module, revision, draft)
            result.pop('raw', None)
            return result
        if isinstance(adapter, YaskawaJobProgram) and command.get('source_revision'):
            result = adapter.publish_new_cycle(task, module, command.get('source_module'),
                                               command['source_revision'], canonical_text(draft))
            result.pop('raw', None)
            return result
        if isinstance(adapter, YaskawaJobProgram) and command.get('test_job') is True:
            draft = canonical_text(draft)
            if (module, draft) != getattr(transport, 'gzc_test_draft', None):
                raise ValueError('两点测试草稿已变动或连接已切换，请重新生成。')
            result = adapter.publish_new_cycle(task, module, None, None, draft)
            result.pop('raw', None)
            return result
        raise ValueError('当前控制器或程序类型尚未接入编译与加载流程。')
    if action == 'program_online_preview':
        before, updated = compare_draft(adapter, task, module, command.get('revision'), command.get('draft'))
        diff = '\n'.join(difflib.unified_diff(before['text'].splitlines(), updated.splitlines(),
                                             fromfile='控制器原文', tofile='GZC 草稿', lineterm=''))
        return dict(diff=diff, task=task, module=module)
    if action == 'program_online_apply' and command.get('confirmed') is True:
        args = task, module, command.get('revision'), command.get('draft')
        result = apply_file_program(adapter, *args) if hasattr(adapter, 'publish') else adapter.apply(*args)
        result.pop('raw', None)
        return result
    raise ValueError('当前操作需要明确确认。')


def generate_yaskawa_cycle(adapter, command, task, module):
    source = adapter.read(task, module)
    if not source['editable'] or source['revision'] != command.get('revision'):
        raise ValueError('当前作业已变化或不能按 ASCII 解析，请重新读取。')
    settings = command['settings']
    host = str(ipaddress.IPv4Address(settings['host']))
    name = settings['name']
    if re.fullmatch(r'[A-Z][A-Z0-9_]{0,23}', name) is None:
        raise ValueError('新作业名须以大写英文字母开头，最多 24 字符。')
    if any(job['name'] == name + '.JBI' for job in adapter.modules(task)):
        raise ValueError('控制柜已有同名作业。')
    tool, points = read_pulse_text(source['text'], [settings['capture'], settings['exit']])
    wait = None
    if settings.get('wait_port'):
        port = integer(settings['wait_port'], 1, 4096, '等待端口')
        kind = settings.get('wait_kind')
        if kind not in ('IN', 'OT'):
            raise ValueError('请选择 DI 或 DO。')
        wait = (f'{kind}#({port})', integer(settings['wait_value'], 0, 1, '等待值'),
                integer(settings['timeout'], 1, 300, '等待超时（秒）'))
    routes = []
    for entry in filter(None, re.split(r'[,，\r\n]+', settings.get('routes', '').strip())):
        match = re.fullmatch(r'\s*(-?\d+)\s*:\s*([A-Z][A-Z0-9_+-]{0,31})\s*', entry)
        if not match:
            raise ValueError('分类格式为 1:JOB_A,2:JOB_B。')
        label = integer(int(match[1]), -32767, 32767, '视觉标签')
        if label in {number for number, _ in routes} or match[2] == name:
            raise ValueError('分类标签重复，或分类子程序指向新生成作业本身。')
        routes.append((label, match[2]))
    if len(routes) > 20:
        raise ValueError('最多配置 20 条标签分支。')
    job = yaskawa_job(name, host, integer(settings['port'], 1, 65535, '端口'),
                      integer(settings['project'], 1, 9999, 'Vision 工程编号'), tool,
                      integer(settings['tool'], 0, 32767, '视觉工具号'), points,
                      integer(settings['count'], 1, 8, '预期路径点数'),
                      integer(settings['speed'], 1, 100, '速度'), settings.get('execute') is True,
                      wait=wait, routes=routes)
    return dict(task=task, module=name + '.JBI', text=canonical_text(job.decode('ascii')),
                source_module=module, source_revision=source['revision'])


def capture_program_point(controller, adapter, command, task, module):
    if not isinstance(adapter, (AbbRapidProgram, YaskawaJobProgram)):
        raise ValueError('当前控制器暂不支持把实机采样转换为程序定点。')
    draft_trial = (command['action'] == 'program_online_visual' and not command.get('revision')
                   and command.get('vision_project') is not None)
    if not draft_trial:
        current = adapter.read(task, module)
        if not current['editable'] or current['revision'] != command.get('revision'):
            raise ValueError('控制器正文已变化或为只读，请重新读取当前程序。')
    state = adapter.execution(task, include_pose=True)
    if state['execution'] != 'stopped' or state.get('alarm') is not False:
        raise ValueError('请在控制器正常停止且无报警时采样。')
    if command['action'] == 'program_online_model_teach' and not isinstance(adapter, YaskawaJobProgram):
        raise ValueError('当前三维示教模型为 GP12，只能用于已核对型号的安川控制器。')
    if command['action'] == 'program_online_visual':
        if not isinstance(adapter, AbbRapidProgram):
            raise ValueError('视觉关节结果写入仅接入 ABB RAPID。')
        from standard_station import commission_round, read_vision_planned_round
        if command.get('vision_project') is not None:
            if command.get('confirmed_loaded') is not True:
                raise ValueError('请先核对 Vision 工程、相机和当前机器人型号。')
            axes = (state.get('stopped_pose') or {}).get('values')
            if not axes or len(axes) != 6:
                raise ValueError('未读到开始规划所需的六轴关节角。')
            result = read_vision_planned_round(command['vision_host'], command['vision_port'], command['vision_project'], axes)
        else:
            result = commission_round(controller, dict(command, action='standard_round'))
        index = result['visual_index'] - 1
        point = result['path'][index]
        return dict(kind='joints', values=point['joints_deg'], visual_index=index + 1,
                    tool=point['tool'], label=point['label'], count=result['count'], vision_service=result['vision_service'])
    if isinstance(adapter, AbbRapidProgram):
        values = (state.get('stopped_pose') or {}).get('values')
        if not values:
            raise ValueError('未读到 ROB_1 六轴关节角。')
        return dict(kind='joints', values=values)
    point = read_yaskawa_pulse_point(adapter)
    if command['action'] == 'program_online_model_teach':
        point['values'] = gp12_pulses(adapter.connection, command.get('joints'), point['tool'])
        adapter.require_stopped()
    return point


def read_yaskawa_pulse_point(adapter):
    adapter.require_stopped()
    raw = adapter.connection.exchange(0x75, 1, 0, 1)
    if len(raw) not in (44, 52) or struct.unpack_from('<I', raw)[0] != 0:
        raise ValueError('控制器没有返回 R1 脉冲坐标。')
    if len(raw) == 52 and any(struct.unpack_from('<2i', raw, 44)):
        raise ValueError('当前脉冲数据包含附加轴。')
    tool = struct.unpack_from('<I', raw, 8)[0]
    values = struct.unpack_from('<6i', raw, 20)
    time.sleep(0.10)
    if adapter.connection.exchange(0x75, 1, 0, 1) != raw:
        raise ValueError('两次脉冲回读不同，请等机器人停稳后重新采样。')
    adapter.require_stopped()
    return dict(kind='pulses', values=values, tool=tool)


def build_yaskawa_test_job(module, point_a, point_b, speed):
    from datetime import datetime

    checked_name(module)
    speed = integer(speed, 1, 5, '测试关节速度百分比')
    tool = integer(point_a['tool'], 0, 63, '工具号')
    if point_b['tool'] != tool:
        raise ValueError('两个定点的工具号不同，请切换统一工具后重新采样。')
    if point_a['values'] == point_b['values']:
        raise ValueError('两个采样点的实机脉冲相同，请在另一个位置重新采样。')
    lines = ['/JOB', '//NAME ' + module[:-4], '//POS', '///NPOS 2,0,0,0,0,0',
             f'///TOOL {tool}', '///POSTYPE PULSE', '///PULSE']
    lines += [f'C{index:05d}=' + ','.join(map(str, point['values']))
              for index, point in enumerate((point_a, point_b))]
    lines += ['//INST', '///DATE ' + datetime.now().strftime('%Y/%m/%d %H:%M'),
              '///ATTR SC,RW', '///GROUP1 RB1', 'NOP',
              f'MOVJ C00000 VJ={speed:.2f} PL=0', f'MOVJ C00001 VJ={speed:.2f} PL=0', 'END']
    return '\n'.join(lines)


def gp12_pulses(connection, joints, tool):
    if (not isinstance(joints, list) or len(joints) != 6 or any(
            type(value) not in (int, float) or not math.isfinite(value) for value in joints)):
        raise ValueError('未收到有效的 GP12 六轴角度。')
    app = Path(__file__).resolve().parent.parent
    model = parse(app / '离线机器人模型' / 'GP12' / 'gp12.urdf')
    bounds = model.findall('joint[@type="revolute"]/limit')
    if len(bounds) != 6 or any(not math.degrees(float(limit.get('lower'))) - 1e-5 <= value <=
                              math.degrees(float(limit.get('upper'))) + 1e-5 for value, limit in zip(joints, bounds)):
        raise ValueError('示教点超过 GP12 模型关节限位。')
    dotnet = shutil.which('dotnet')
    helper = app / '程序' / 'YMConnect' / 'ConvertGp12Pulses.dll'
    host, port = connection.address
    if not dotnet or not helper.is_file() or port != 10040:
        raise ValueError('GP12 脉冲转换需要 .NET 8 以上运行环境和控制器标准 HSES 端口 10040。')
    try:
        result = subprocess.run([dotnet, str(helper), host, str(tool), *map(str, joints)],
                                capture_output=True, text=True, encoding='utf-8', timeout=8,
                                creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
        if result.returncode:
            raise ValueError((result.stderr or result.stdout).strip() or 'YMConnect 转换失败。')
        values = json.loads(result.stdout.strip().splitlines()[-1])
        if not isinstance(values, list) or len(values) != 6 or any(type(value) is not int for value in values):
            raise ValueError('YMConnect 未返回有效的六轴脉冲。')
        return values
    except (OSError, subprocess.TimeoutExpired, IndexError) as error:
        raise ValueError('GP12 控制器角度转换失败：' + str(error)) from error


def execute_online_program(controller, adapter, command, task, module):
    mode = command.get('mode')
    if mode == 'release_hold' and isinstance(adapter, YaskawaJobProgram) and command.get('confirmed') is True:
        controller.armed_until = 0
        return adapter.release_command_hold(task, module, command.get('line'), command.get('step'))
    if command.get('confirmed') is not True or mode not in ('step', 'once', 'stop'):
        raise ValueError('请选择并确认程序执行方式。')
    if mode == 'stop':
        try:
            adapter.execute(mode)
            return dict(adapter.execution(task), requested=mode)
        except (OSError, RuntimeError, ValueError, ParseError) as error:
            raise ValueError(f'停止请求发出后未完成核对，请读取控制器实际状态。{error}') from error
    if time.monotonic() >= controller.armed_until:
        raise ValueError('请先解锁机器人控制。')
    current = adapter.read(task, module)
    if not command.get('revision') or current['revision'] != command['revision']:
        raise ValueError('柜内程序已变化，请重新读取后执行。')
    status = adapter.execution(task, include_pose=False)
    pointer = status.get('progpointer', {})
    if (not status['ready'] or pointer.get('module') != module or
            pointer.get('line') != command.get('line') or
            pointer.get('routine') != command.get('routine')):
        raise ValueError('执行位置或控制器状态已变化，请重新读取执行位置。')
    if isinstance(adapter, YaskawaJobProgram) and (status.get('cycle') != mode or
                                                  pointer.get('step') != command.get('step')):
        raise ValueError('安川须处于对应的 1-STEP 或 1 CYCLE，且执行位置须一致。')
    if time.monotonic() >= controller.armed_until:
        raise ValueError('控制解锁已超时。')
    try:
        adapter.execute(mode)
        result = adapter.execution(task)
    except (OSError, RuntimeError, ValueError, ParseError) as error:
        raise ValueError(f'执行请求发出后未完成核对，请读取控制器实际状态。{error}') from error
    controller.armed_until = time.monotonic() + controller.idle_seconds
    return dict(result, requested=mode)
