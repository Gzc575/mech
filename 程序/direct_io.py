"""Device IO without a Viz project. Only explicit DO commands may write outputs."""
import copy
import json
from pathlib import Path
import socket
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))
from plc_io_tool import Worker, InstalledAdapter, load_ab_config
from robot_control import YaskawaHses, host
from ab_identity_session import AbIdentitySession


def port(value):
    if isinstance(value, bool) or not str(value).isdigit() or not 1 <= int(value) <= 65535:
        raise ValueError('端口须为 1～65535 整数。')
    return int(value)


class YaskawaIo:
    """Read GP IO using HSES; set OT1..OT64 with installed MotoPlus cmd=5.

    GZC bit 0 = IN1 / OT1. No servo, job, motion, or network-input writes.
    A TCP command is never repeated after an uncertain response.
    """
    def __init__(self, profile):
        self.host = host(profile.get('host', ''))
        self.command_port = port(profile.get('command_port', 11000))
        self.reader = YaskawaHses(dict(host=self.host, port=port(profile.get('read_port', 10040))))
        self.reader.sock.settimeout(.5)
        self.command = None
        self.mode = '机器人直连 · 安川 · ' + self.host

    def snapshot(self):
        started = time.monotonic()
        values = {}
        for kind, first in (('di', 1), ('do', 1001)):
            bits = 0
            for offset in range(8):
                bits |= self.reader.read_byte(first + offset) << (8 * offset)
                if time.monotonic() - started > 1:
                    raise ConnectionError('机器人 IO 读取超过 1 秒，本帧无效。')
            values[kind] = bits
        return dict(values, di_length=64, do_length=64, mode=self.mode, port_space='plc')

    def write(self, index, value):
        if type(index) is not int or not 0 <= index < 64 or type(value) is not int or value not in (0, 1):
            raise ValueError('安川原生 DO 位号为 0～63，目标值为 0 或 1。')
        try:
            if self.command is None:
                self.command = socket.create_connection((self.host, self.command_port), timeout=2)
                self.command.settimeout(2)
            self.command.sendall(('cmd=5;IOAddress=%d;Val=%d;' % (index, value)).encode('ascii'))
            # Installed native driver receives a fixed 128-byte reply. This only
            # confirms transport; Worker always verifies the actual output via HSES.
            reply = b''
            while len(reply) < 128:
                part = self.command.recv(128 - len(reply))
                if not part:
                    raise ConnectionError('机器人输出应答中断；未自动重发。')
                reply += part
        except Exception:
            if self.command is not None:
                self.command.close()
            self.command = None
            raise

    def close(self):
        self.reader.close()
        if self.command is not None:
            self.command.close()
            self.command = None


class DirectWorker(Worker):
    def command(self, data):
        action = data.get('action')
        if action == 'connect_direct':
            if self.adapter:
                raise ValueError('请先断开当前设备，再切换设备。')
            kind = data.get('device')
            if kind not in ('plc', 'robot', 'rokae'):
                raise ValueError('请选择 PLC 或机器人。')
            with self.adapter_lock:
                stage = '识别 AB PLC' if kind == 'plc' else '连接珞石' if kind == 'rokae' else '连接安川机器人'
                try:
                    if kind == 'plc' and data.get('identity_only') is True:
                        self.adapter = AbIdentitySession(data.get('host', ''))
                    elif kind == 'plc':
                        stage = '读取 AB PLC 配置'
                        config = copy.deepcopy(load_ab_config(data['path']))
                        if str(data.get('host', '')).strip():
                            config['ab']['ip'] = host(data['host'])
                        stage = '连接 AB PLC ' + config['ab']['ip']
                        self.adapter = InstalledAdapter(data['suite'], config)
                    elif kind == 'rokae':
                        from rokae_direct import RokaeIo
                        self.adapter = RokaeIo(data)
                    else:
                        self.adapter = YaskawaIo(data)
                    stage = '读取设备首帧数据'
                    state = self.adapter.snapshot()
                    self.manual.disarm()
                    self.emit('connected', '已连接；手动输出保持锁定。', device=kind, **state)
                except Exception as error:
                    if self.adapter:
                        try:
                            self.adapter.close()
                        except Exception:
                            pass
                    self.adapter = None
                    detail = str(error) or type(error).__name__
                    if detail.strip().lower() == 'failed to open a connection':
                        detail = '通信组件未能建立会话，请核对 PLC 地址和当前工作站网段（' + detail + '）'
                    raise ConnectionError(stage + '失败 · ' + detail) from error
            return
        if action not in ('manual_enable', 'manual_toggle', 'stop', 'disconnect', 'exit'):
            raise ValueError('IO 直连页不接受流程或 Viz 指令。')
        if getattr(self.adapter, 'read_only', False) and (
                action == 'manual_toggle' or action == 'manual_enable' and data.get('enabled')):
            raise ValueError('珞石 IO 仅支持读回。')
        if isinstance(self.adapter, AbIdentitySession) and (
                action == 'manual_toggle' or action == 'manual_enable' and data.get('enabled')):
            raise ValueError('当前为身份只读连接；请配置 DI/DO 标签后重新连接。')
        if action == 'manual_toggle':
            # Explicit compare with the value shown when the user clicked.
            with self.adapter_lock:
                if not self.adapter:
                    raise ValueError('设备未连接。')
                actual = self.adapter.snapshot()
                index = data.get('port')
                if type(index) is not int or not 0 <= index < actual['do_length']:
                    raise ValueError('DO 位号超出设备范围。')
                if data.get('expected') != ((actual['do'] >> index) & 1):
                    raise ValueError('该 DO 已变化，本次未发送，请按最新读回重新操作。')
                return super().command(data)
        return super().command(data)


if __name__ == '__main__':
    if hasattr(sys.stdin, 'reconfigure'):
        sys.stdin.reconfigure(encoding='utf-8', errors='strict')
        sys.stdout.reconfigure(encoding='utf-8', errors='replace')
    DirectWorker().main()
