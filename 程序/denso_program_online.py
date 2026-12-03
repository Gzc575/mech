"""PACScript file access for DENSO RC8 through documented ORiN b-CAP operations."""
from contextlib import contextmanager
import hashlib
import math
import re
import socket
import struct
import time


PCS = re.compile(r'[A-Za-z0-9_][A-Za-z0-9_.-]{0,78}\.pcs', re.IGNORECASE)
MAX_FRAME = 2 * 1024 * 1024
HEADER = struct.Struct('<BIHHiH')


def encode_arg(value):
    if value is None:
        data = struct.pack('<HI', 0, 1)
    elif isinstance(value, str):
        text = value.encode('utf-16le')
        data = struct.pack('<HII', 8, 1, len(text)) + text
    elif isinstance(value, int):
        data = struct.pack('<HII', 3 if value < 2**31 else 19, 1, value)
    else:
        raise ValueError('不支持的 b-CAP 参数。')
    return struct.pack('<I', len(data)) + data


def decode_arg(data):
    kind, count = struct.unpack_from('<HI', data)
    if kind in (3, 19) and count == 1 and len(data) == 10:
        return struct.unpack_from('<i' if kind == 3 else '<I', data, 6)[0]
    if kind in (0x2004, 0x2005) and 1 <= count <= 16:
        scalar = 'f' if kind == 0x2004 else 'd'
        return list(struct.unpack('<' + scalar * count, data[6:]))
    if kind not in (8, 0x2008) or count > 10000 or (kind == 8 and count != 1):
        raise ValueError('RC8 返回了此编辑器不支持的 b-CAP 值类型。')
    cursor = 6
    values = []
    for _ in range(count):
        size = struct.unpack_from('<I', data, cursor)[0]
        cursor += 4
        values.append(data[cursor:cursor+size].decode('utf-16le'))
        cursor += size
    if cursor != len(data):
        raise ValueError('RC8 返回了不完整的 b-CAP 字符串。')
    return values[0] if kind == 8 else values


class Bcap:
    def __init__(self, address):
        self.socket = socket.create_connection(address, timeout=3)
        self.reader = self.socket.makefile('rb')
        self.serial = 0

    def close(self):
        self.reader.close()
        self.socket.close()

    def read(self, size):
        data = self.reader.read(size)
        if len(data) != size:
            raise ValueError('RC8 在 b-CAP 回包完成前断开。')
        return data

    def call(self, function, *args):
        self.serial = self.serial % 65535 + 1
        data = b''.join(encode_arg(value) for value in args)
        self.socket.sendall(HEADER.pack(1, HEADER.size+len(data)+1, self.serial, 0, function, len(args)) + data + b'\x04')
        deadline = time.monotonic() + 10
        while time.monotonic() < deadline:
            start, length, serial, _version, status, count = HEADER.unpack(self.read(HEADER.size))
            if start != 1 or not HEADER.size < length <= MAX_FRAME or serial != self.serial:
                raise ValueError('RC8 b-CAP 回包长度或请求序号异常。')
            body = self.read(length-HEADER.size)
            if body[-1:] != b'\x04':
                raise ValueError('RC8 b-CAP 回包缺少结束标记。')
            if status == 2304:
                continue
            if status < 0:
                raise ValueError(f'RC8 拒绝 b-CAP 请求 {function}: {status & 0xffffffff:08X}。')
            if count == 0 and len(body) == 1:
                return None
            if count == 1 and len(body) >= 5 and struct.unpack_from('<I', body)[0] == len(body)-5:
                return decode_arg(body[4:-1])
            raise ValueError('RC8 b-CAP 回包参数不符合预期。')
        raise TimeoutError('RC8 b-CAP 调用超时。')


class DensoRc8:
    brand = 'DENSO'
    name = 'DENSO RC8 b-CAP'

    def __init__(self, address):
        self.address = address
        self.capabilities = {}

    @contextmanager
    def controller(self):
        bcap = Bcap(self.address)
        handle = None
        try:
            bcap.call(1, '')
            handle = bcap.call(3, '', 'CaoProv.DENSO.VRC', 'localhost', '')
            if type(handle) is not int or handle <= 0:
                raise ValueError('RC8 未确认会话句柄。')
            yield bcap, handle
        finally:
            try:
                if handle:
                    bcap.call(4, handle)
                    bcap.call(2)
            except (OSError, ValueError, struct.error):
                pass
            finally:
                bcap.close()

    def state(self):
        with self.controller() as (bcap, handle):
            name = bcap.call(21, handle)
            if not isinstance(name, str) or not name.strip():
                raise ValueError('RC8 没有返回控制器名称。')
        return dict(identity=f'DENSO@{self.address[0]}:{self.address[1]}:{name}', brand=self.brand,
                    controller='RC8 b-CAP')

    def close(self):
        pass

    def pose(self):
        with self.controller() as (bcap, controller):
            arm = bcap.call(7, controller, 'Arm', '')
            if type(arm) is not int or arm <= 0:
                raise ValueError('电装控制器未返回有效的 Arm 句柄。')
            try:
                joints = bcap.call(64, arm, 'HighCurJntEx', None)
            finally:
                bcap.call(84, arm)
        if not isinstance(joints, list) or not 4 <= len(joints) <= 8 or not all(map(math.isfinite, joints)):
            raise ValueError('电装控制器未返回有效的关节数据。')
        return dict(frame='DENSO RC8 · 控制器原生轴值', joint_native=joints)


class DensoProgram:
    task_name = 'RC8 PACScript 文件'

    def __init__(self, connection):
        self.connection = connection

    def tasks(self):
        return [self.task_name]

    def status(self):
        return dict(identity=self.connection.name, edit_target=self.task_name)

    def modules(self, task):
        self.require_task(task)
        with self.connection.controller() as (bcap, handle):
            names = bcap.call(12, handle, '')
        if not isinstance(names, list):
            raise ValueError('RC8 文件列表格式无效。')
        return [dict(name=name, editable=True) for name in names if PCS.fullmatch(name)]

    def require_task(self, task):
        if task != self.task_name:
            raise ValueError('请选择 RC8 PACScript 文件。')

    def read(self, task, module):
        self.require_task(task)
        if not isinstance(module, str) or not PCS.fullmatch(module):
            raise ValueError('PACScript 文件名无效。')
        with self.connection.controller() as (bcap, controller):
            file = bcap.call(6, controller, module, '')
            text = bcap.call(52, file)
        if not isinstance(text, str) or not text:
            raise ValueError('RC8 没有返回可编辑的 PACScript 正文。')
        raw = text.encode('utf-8')
        normalized = text.replace('\r\n', '\n').replace('\r', '\n').strip('\n')
        return dict(task=task, module=module, text=normalized, raw=raw, editable=True,
                    revision=hashlib.sha256(raw).hexdigest())

    def validate_draft(self, module, draft):
        if not draft.strip() or len(draft.encode('utf-16le')) > MAX_FRAME - 1024:
            raise ValueError('PACScript 草稿为空或超过允许长度。')

    def require_stopped(self):
        with self.connection.controller() as (bcap, handle):
            names = bcap.call(14, handle, '')
            if not isinstance(names, list):
                raise ValueError('RC8 未返回可核验的任务列表。')
            for name in names:
                task = bcap.call(8, handle, name, '')
                if bcap.call(87, task, 'GetStatus', None) != 2:
                    raise ValueError(f'RC8 任务 {name} 未处于 Ready，请在示教器核对。')
                bcap.call(99, task)

    def publish(self, module, raw, recheck):
        recheck()
        with self.connection.controller() as (bcap, controller):
            file = bcap.call(6, controller, module, '')
            bcap.call(53, file, raw.decode('utf-8'))
