"""Read-only xCore external communication, using the configured TCP server."""
import json
import re
import socket
from time import monotonic


class RokaeXCore:
    name = '珞石 xCore TCP'
    brand = 'ROKAE'
    READ_COMMANDS = frozenset(('robot_running_state', 'motor_on_state', 'fault_state',
                               'current_prog', 'list_prog'))
    TERMINATORS = {'CR': b'\r', 'LF': b'\n', 'CRLF': b'\r\n'}

    def __init__(self, address, terminator='CR'):
        if terminator not in self.TERMINATORS:
            raise ValueError('珞石终止符须为 CR、LF 或 CRLF。')
        self.address = address
        self.terminator = self.TERMINATORS[terminator]
        self.sdk = None
        self.pending = b''
        self.capabilities = {
            key: dict(supported=False, reason='珞石 xCore 当前连接只读。')
            for key in ('servo', 'manual_speed', 'auto_override')
        }
        self.capabilities['program_projects'] = dict(supported=True)
        try:
            self.socket = socket.create_connection(address, timeout=2)
        except OSError as error:
            raise ConnectionError(f'珞石 TCP {address[0]}:{address[1]} 连接失败：{error}') from error

    def query(self, command):
        if command not in self.READ_COMMANDS:
            raise ValueError('珞石 xCore 当前只接受状态和工程查询。')
        deadline = monotonic() + 2
        self.socket.settimeout(2)
        try:
            self.socket.sendall(command.encode('ascii') + self.terminator)
            while self.terminator not in self.pending:
                remaining = deadline - monotonic()
                if remaining <= 0:
                    raise TimeoutError()
                self.socket.settimeout(remaining)
                chunk = self.socket.recv(4096)
                if not chunk:
                    raise ConnectionError('珞石 TCP 连接已断开。')
                self.pending += chunk
                if len(self.pending) > 65536:
                    raise ValueError('珞石 TCP 回包超过 64 KiB。')
            reply, self.pending = self.pending.split(self.terminator, 1)
            return reply.decode('utf-8-sig').strip()
        except (OSError, ValueError) as error:
            self.close()
            if isinstance(error, TimeoutError):
                raise TimeoutError(f'珞石 {command} 读回超时。核对外部通信的端口和终止符。') from error
            raise

    def flag(self, command):
        value = self.query(command).lower()
        if value not in ('true', 'false'):
            raise ValueError('珞石 xCore 状态回包无效。请核对外部通信端口和终止符。')
        return value == 'true'

    def current_project(self):
        value = self.query('current_prog')
        return '' if value.lower() == 'null' else value

    def projects(self):
        raw = self.query('list_prog')
        if raw.lower() == 'null':
            names = []
        elif raw.startswith('['):
            names = json.loads(raw)
            if not isinstance(names, list) or any(not isinstance(name, str) for name in names):
                raise ValueError('珞石工程列表格式不受支持。')
        else:
            names = re.split(r'[,;\r\n、]+', raw)
        names = list(dict.fromkeys(name.strip() for name in names if name.strip()))
        current = self.current_project()
        return dict(tasks=names, active_project=current, can_create=False, deployment='',
                    source='珞石 xCore · 只读工程列表')

    def state(self):
        info=None
        if self.sdk:
            try:
                info=self.sdk.request(dict(op='sample'))
            except Exception as exc:
                self.close_sdk()
                info=dict(disconnected=True,issue=str(exc))
        return dict(rl_sdk=info, identity='ROKAE xCore @%s:%s' % self.address, brand=self.brand,
                    controller='xCore 外部通信', running=self.flag('robot_running_state'),
                    servo=self.flag('motor_on_state'), alarm=self.flag('fault_state'),
                    mode='RL SDK' if self.sdk else '只读', remote=None)

    def close_sdk(self):
        sdk,self.sdk=self.sdk,None
        if sdk:
            sdk.close()

    def close(self):
        self.close_sdk()
        self.socket.close()
