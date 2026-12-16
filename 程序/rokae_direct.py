"""ROKAE xCore 0.7.1 read-only IO. The SDK runs in the bundled 3.12 interpreter."""
from contextlib import ExitStack
from pathlib import Path
import ipaddress

def require(value, message):
    if not value:
        raise ValueError(message)

def number(value, low, high):
    n = int(value)
    require(low <= n <= high, f'参数必须在 {low} 到 {high} 之间')
    return n

def ipv4(value):
    address = ipaddress.IPv4Address(value)
    require(not (address.is_multicast or address.is_unspecified or address.is_reserved), '请填写机器人 IPv4 地址')
    return str(address)

def rokae_conf(c):
    return (number(c.get('model',0),0,5),number(c.get('board',0),0,65535),number(c.get('first',0),0,65535),number(c.get('amount',4),1,128))
def rokae(c,stack):
    import subprocess,queue
    model,b,s,n=rokae_conf(c)
    require(s+n<=65536,'珞石端口范围无效')
    folder=Path(__file__).resolve().parent/'rokae'
    proc=subprocess.Popen([str(folder.parents[1]/'定位运行环境'/'python.exe'),'-E','-s','-B','-X','utf8','read_io.py',ipv4(c['robot']),str(model),str(b),str(s),str(n)],cwd=folder,stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,creationflags=subprocess.CREATE_NO_WINDOW)
    frames=queue.Queue()
    def receive():
        try:
            for line in proc.stdout:
                if line.startswith(b'GZC_FRAME '):frames.put(json.loads(line[10:]))
        finally:frames.put({'error':'SDK 进程已退出，请检查运行库和机型'})
    def shutdown():
        try:
            proc.stdin.close()
            proc.wait(1)
        except (OSError,subprocess.TimeoutExpired):
            proc.kill();proc.wait()
        proc.stdout.close()
    stack.callback(shutdown)
    threading.Thread(target=receive,daemon=True).start()
    first=True
    def scan():
        nonlocal first
        proc.stdin.write(b'read\n');proc.stdin.flush()
        try:frame=frames.get(timeout=8 if first else 1.4)
        except queue.Empty:raise TimeoutError('珞石读取超时，请核对 IP、SDK 服务和点数')
        first=False
        if 'error' in frame:raise ValueError('珞石 · '+frame['error'])
        bits=frame['bits']
        require(len(bits)==2 and all(len(a)==n and all(type(v)==bool for v in a) for a in bits),'珞石数据不完整')
        return [('机器人',kind,[f'B{b} · {kind}{i}' for i in range(s,s+n)],arr) for kind,arr in zip(('DI','DO'),bits)]
    return scan


class RokaeIo:
    read_only = True
    mode = '珞石 xCore · 只读'

    def __init__(self, data):
        self.stack = ExitStack()
        self.scan = rokae(dict(data, robot=data['host']), self.stack)

    def snapshot(self):
        state = dict(mode=self.mode, port_space='plc')
        for _, direction, _, bits in self.scan():
            key = direction.lower()
            state[key] = sum(int(bit) << i for i, bit in enumerate(bits))
            state[key + '_length'] = len(bits)
        return state

    def close(self):
        self.stack.close()
