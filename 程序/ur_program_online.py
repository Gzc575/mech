"""PolyScope Dashboard status and independent URScript files via OpenSSH SFTP."""
import hashlib
import math
from pathlib import Path, PurePosixPath
import re
import shutil
import socket
import struct
import subprocess
import time
from tempfile import TemporaryDirectory
from uuid import uuid4


SCRIPT_NAME = re.compile(r'[A-Za-z0-9_][A-Za-z0-9_.-]{0,100}\.script')
FILE_LIMIT = 1024 * 1024


class UrDashboard:
    brand = 'UR'
    name = 'UR Dashboard'

    def __init__(self, address, username):
        self.address = address
        self.username = username.strip()
        if self.username and not re.fullmatch(r'[A-Za-z0-9_][A-Za-z0-9_.-]*', self.username):
            raise ValueError('SSH 用户名格式无效。')
        self.capabilities = {}

    def query(self, *commands):
        def line(stream):
            response = stream.readline(4096)
            if not response.endswith(b'\n'):
                raise ValueError('UR Dashboard 未返回完整状态。')
            return response.decode('utf-8').strip()

        with socket.create_connection(self.address, timeout=2) as channel, channel.makefile('rb') as stream:
            if line(stream) != 'Connected: Universal Robots Dashboard Server':
                raise ValueError('此地址未返回 UR Dashboard 标识。')
            values = []
            for command in commands:
                channel.sendall(command.encode('ascii') + b'\n')
                values.append(line(stream))
            return values

    def program_state(self):
        name, execution = self.query('get loaded program', 'programState')
        if name == 'No program loaded':
            path = ''
        elif name.startswith('Loaded program: ') and name[16:]:
            path = name[16:]
        else:
            raise ValueError('UR 未返回当前加载的程序。')
        state = execution.split(' ', 1)[0]
        if state not in ('STOPPED', 'PLAYING', 'PAUSED'):
            raise ValueError('UR 未返回明确的程序运行状态。')
        return path, state

    def state(self):
        path, state = self.program_state()
        return dict(identity=f'UR@{self.address[0]}:{self.address[1]}', brand=self.brand,
                    controller='PolyScope Dashboard', running=state == 'PLAYING',
                    mode=state, active_program=path)

    def close(self):
        pass

    def pose(self):
        with socket.create_connection((self.address[0], 30004), timeout=1.5) as channel, channel.makefile('rb') as stream:
            deadline = time.monotonic() + 2

            def receive(expected):
                while time.monotonic() < deadline:
                    header = stream.read(3)
                    if len(header) != 3:
                        break
                    size, kind = struct.unpack('!HB', header)
                    if not 3 <= size <= 4096:
                        raise ValueError('UR RTDE 回包长度无效。')
                    body = stream.read(size - 3)
                    if len(body) != size - 3:
                        break
                    if kind == expected:
                        return body
                raise ValueError('UR RTDE 未返回完整的姿态采样。')

            def exchange(kind, body=b''):
                channel.sendall(struct.pack('!HB', len(body) + 3, kind) + body)
                return receive(kind)

            if exchange(86, struct.pack('!H', 2)) != b'\x01':
                raise ValueError('控制器未启用兼容的 UR RTDE v2。')
            recipe = exchange(79, struct.pack('!d', 10) + b'actual_q,actual_TCP_pose')
            if len(recipe) < 2 or recipe[1:] != b'VECTOR6D,VECTOR6D':
                raise ValueError('UR RTDE 未提供实际关节角和 TCP。')
            if exchange(83) != b'\x01':
                raise ValueError('控制器未启动 RTDE 只读输出。')
            data = receive(85)
        if len(data) != 97 or data[:1] != recipe[:1]:
            raise ValueError('UR RTDE 的实际位姿与订阅格式不一致。')
        values = struct.unpack('!12d', data[1:])
        if not all(map(math.isfinite, values)):
            raise ValueError('UR RTDE 返回无效的位姿。')
        vector = values[9:]
        angle = math.hypot(*vector)
        factor = math.sin(angle / 2) / angle if angle else 0
        return dict(frame='UR Base · 当前工具', joints_deg=list(map(math.degrees, values[:6])),
                    xyz_mm=[value * 1000 for value in values[6:9]],
                    qwxyz=[math.cos(angle / 2), *(value * factor for value in vector)])

    def sftp(self, commands):
        binary = shutil.which('sftp.exe') or shutil.which('sftp')
        if binary is None or not self.username:
            raise ValueError('读取 URScript 文件需要本机 OpenSSH SFTP 和配置好的 SSH 用户名、密钥。')
        result = subprocess.run(
            [binary, '-o', 'BatchMode=yes', '-o', 'StrictHostKeyChecking=yes',
             '-o', 'ConnectTimeout=4', '-b', '-', f'{self.username}@{self.address[0]}'],
            input=('\n'.join(commands) + '\n').encode('utf-8'), capture_output=True, timeout=18,
            creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
        if result.returncode:
            details = result.stderr.decode('utf-8', 'replace').strip()[:260]
            raise ValueError('UR 文件传输失败，请核对 SSH 密钥、已知主机和文件权限。' + details)
        return result.stdout.decode('utf-8', 'replace')


class UrScriptProgram:
    task_name = '独立 URScript 文件'

    def __init__(self, connection):
        self.connection = connection

    def status(self):
        path, state = self.connection.program_state()
        return dict(identity='Universal Robots', active=f'{path or "未加载程序"} · {state}',
                    edit_target='独立 URScript 文件')

    def tasks(self):
        return [self.task_name]

    def directory(self):
        output = self.connection.sftp(['ls -1 /programs'])
        return {PurePosixPath(row.strip()).name for row in output.splitlines()
                if row.strip() and not row.lstrip().startswith('sftp>')}

    def modules(self, task):
        self.require_task(task)
        files = self.directory()
        return [dict(name=name, editable=not self.has_project(name, files)) for name in sorted(files)
                if SCRIPT_NAME.fullmatch(name)]

    def require_task(self, task):
        if task != self.task_name:
            raise ValueError('请选择独立 URScript 文件。')

    @staticmethod
    def has_project(name, files):
        buddies = {PurePosixPath(name).stem.casefold() + extension for extension in ('.urp', '.urpx')}
        return any(file.casefold() in buddies for file in files)

    def read(self, task, module):
        self.require_task(task)
        if not isinstance(module, str) or not SCRIPT_NAME.fullmatch(module):
            raise ValueError('URScript 文件名无效。')
        files = self.directory()
        if module not in files:
            raise ValueError('控制器上的脚本已移动，请重新读取。')
        with TemporaryDirectory(prefix='gzc-ur-') as folder:
            self.connection.sftp([f'get /programs/{module} {local_path(folder)}'])
            destination = Path(folder, 'program.script')
            if destination.stat().st_size > FILE_LIMIT:
                raise ValueError('URScript 超过 1 MiB。')
            raw = destination.read_bytes()
        text = raw.decode('utf-8')
        return dict(task=task, module=module, text=normalize(text),
                    revision=hashlib.sha256(raw).hexdigest(),
                    editable=not self.has_project(module, files), raw=raw)

    def validate_draft(self, module, draft):
        if not draft.strip() or len(draft.encode('utf-8')) >= FILE_LIMIT:
            raise ValueError('草稿为空或超过 1 MiB。')

    def require_stopped(self):
        if self.connection.program_state()[1] != 'STOPPED':
            raise ValueError('请先确认 UR 程序已停止。')

    def publish(self, module, raw, recheck):
        self.stage_and_publish(module, raw, recheck, 'rename')

    def create(self, task, module, draft):
        self.require_task(task)
        if not isinstance(module, str) or not SCRIPT_NAME.fullmatch(module):
            raise ValueError('URScript 文件名无效。')
        if not isinstance(draft, str) or '\0' in draft:
            raise ValueError('草稿内容无效。')
        text = normalize(draft)
        self.validate_draft(module, text)
        payload = (text + '\n').encode('utf-8')

        def check():
            self.require_stopped()
            files = self.directory()
            if any(name.casefold() == module.casefold() for name in files) or self.has_project(module, files):
                raise ValueError('控制器已有同名脚本或工程。')

        check()
        try:
            self.stage_and_publish(module, payload, check, 'ln')
            after = self.read(task, module)
            if after['raw'] != payload:
                raise ValueError('控制器文件与提交内容不一致。')
        except (ValueError, OSError, subprocess.TimeoutExpired) as error:
            raise ValueError(f'新脚本未核验。请刷新列表核对，部分控制器的 SFTP 不支持硬链接。{error}') from error
        return dict(after, file_verified=True, **self.status())

    def stage_and_publish(self, module, raw, recheck, operation):
        # Rename the verified temporary file in the same folder. An unsupported rename must not
        # fall back to deleting or truncating the original script.
        temporary = '/programs/.gzc-' + uuid4().hex + '.tmp'
        with TemporaryDirectory(prefix='gzc-ur-') as folder:
            source = Path(folder, 'program.script')
            source.write_bytes(raw)
            self.connection.sftp([f'put {local_path(folder)} {temporary}'])
            try:
                self.connection.sftp([f'get {temporary} {local_path(folder)}'])
                if source.read_bytes() != raw:
                    raise ValueError('UR 暂存文件回读不一致。')
                recheck()
                self.connection.sftp([f'{operation} {temporary} /programs/{module}'])
            finally:
                try:
                    self.connection.sftp([f'-rm {temporary}'])
                except (ValueError, OSError, subprocess.TimeoutExpired):
                    pass


def normalize(text):
    return text.replace('\r\n', '\n').replace('\r', '\n').strip('\n')


def local_path(folder):
    return '"' + (Path(folder, 'program.script').as_posix()) + '"'
