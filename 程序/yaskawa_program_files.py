"""Motoman HSES job file transfer and current master task status."""
import re
import secrets
import socket
import struct
import time


END_BLOCK = 0x80000000
MAX_CONTENT = 1024 * 1024
LINE_PAYLOAD = 479
JOB_NAME = re.compile(r'[A-Z0-9_+-]{1,32}\.JBI')


def file_header(service, request, block, ack, size):
    return b'YERC' + struct.pack('<HHBBBBI8sHHBBH', 32, size, 3, 2, ack, request,
                                block, b'99999999', 0, 0, 0, service, 0)


class FileTransfer:
    def __init__(self, address):
        self.address = address

    def session(self):
        channel = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            channel.connect(self.address)
        except OSError:
            channel.close()
            raise
        return channel

    @staticmethod
    def receive(channel, service, request, deadline):
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            raise TimeoutError('控制柜作业传输超时。')
        channel.settimeout(min(4, remaining))
        reply = channel.recv(65535)
        if (len(reply) < 32 or reply[:4] != b'YERC' or
                struct.unpack_from('<H', reply, 4)[0] != 32 or
                reply[8:12] != bytes((3, 2, 1, request)) or reply[24] != service | 0x80 or
                len(reply) != 32 + struct.unpack_from('<H', reply, 6)[0]):
            raise ValueError('控制柜作业文件应答与本次请求不匹配。')
        if reply[25]:
            detail = struct.unpack_from('<H', reply, 28)[0]
            hint = '。请核对该柜是否允许同名作业覆盖' if detail in (0x4030, 0x4020) else ''
            raise ValueError(f'控制柜拒绝文件操作 {reply[25]:02X}/{detail:04X}{hint}。')
        return struct.unpack_from('<I', reply, 12)[0], reply[32:]

    def download(self, name=None):
        service = 0x32 if name is None else 0x16
        selector = b'*.JBI' if name is None else checked_name(name)
        request = secrets.randbelow(256)
        deadline = time.monotonic() + 25
        output = bytearray()
        previous = None
        sequence = 0
        with self.session() as channel:
            channel.send(file_header(service, request, 0, 0, len(selector)) + selector)
            while True:
                block, payload = self.receive(channel, service, request, deadline)
                if (block, payload) == previous:
                    channel.send(file_header(service, request, block, 1, 0))
                    continue
                number = block & (END_BLOCK - 1)
                if number != sequence + 1 and not (name is None and previous is None and block == END_BLOCK):
                    raise ValueError('控制柜作业文件分包顺序错误。')
                output.extend(payload)
                if len(output) > MAX_CONTENT:
                    raise ValueError('单个作业文件或作业列表超过 1 MiB。')
                channel.send(file_header(service, request, block, 1, 0))
                if block & END_BLOCK:
                    return bytes(output)
                sequence = number
                previous = (block, payload)

    def upload(self, name, content):
        selector = checked_name(name)
        if not content or len(content) > MAX_CONTENT:
            raise ValueError('作业文件为空或超过 1 MiB。')
        service = 0x15
        request = secrets.randbelow(256)
        deadline = time.monotonic() + 25
        with self.session() as channel:
            channel.send(file_header(service, request, 0, 0, len(selector)) + selector)
            if self.receive(channel, service, request, deadline) != (0, b''):
                raise ValueError('控制柜没有确认开始接收作业。')
            for number, offset in enumerate(range(0, len(content), LINE_PAYLOAD), 1):
                payload = content[offset:offset + LINE_PAYLOAD]
                block = number | END_BLOCK if offset + len(payload) == len(content) else number
                channel.send(file_header(service, request, block, 1, len(payload)) + payload)
                if self.receive(channel, service, request, deadline) != (block, b''):
                    raise ValueError('控制柜没有确认收到对应作业分包。')


def checked_name(name):
    if not isinstance(name, str) or not JOB_NAME.fullmatch(name):
        raise ValueError('作业名须为控制柜支持的 ASCII 大写 JBI 文件名。')
    return name.encode('ascii')


def active_job(connection):
    reply = connection.exchange(0x73, 1, 0, 0x01)
    if len(reply) != 44:
        raise ValueError('安川主任务当前作业应答长度异常。')
    name = reply[:32].split(b'\0', 1)[0].rstrip().decode('ascii', errors='replace')
    line, step, _override = struct.unpack_from('<III', reply, 32)
    return dict(name=name, line=line, step=step)


def select_job(connection, name):
    job = checked_name(name)[:-4].ljust(32, b'\0')
    response = connection.exchange(0x87, 1, 0, 0x02, job + struct.pack('<I', 0))
    if response:
        raise ValueError('安川作业选择返回了无法确认的内容。')
