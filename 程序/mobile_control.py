"""LAN-only paired phone UI; desktop remains the single IO/robot command owner."""
import concurrent.futures
import hashlib
import hmac
import ipaddress
import json
import secrets
import socket
import sys
import threading
import time
from collections import OrderedDict
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import urlsplit
sys.path.insert(0, str(Path(__file__).resolve().parent))

WRITE_ACTIONS = frozenset(('io_rename', 'io_enable', 'io_toggle', 'io_trial', 'block_run', 'link_run', 'link_save', 'io_stop', 'io_connect',
                          'observe_start', 'observe_stop', 'viz_attach', 'viz_run', 'viz_stop',
                          'viz_speed', 'robot_connect', 'robot_arm', 'robot_lock', 'robot_servo', 'robot_speed',
                          'station_select_model', 'device_reconnect'))

# Administrator login remains available alongside the user's optional access code.
# Digests avoid placing the configured passwords in status messages or snapshots.
ADMIN_PASSWORD_DIGESTS = ('729c237e53437917effe4e5580ef032808c3701bec131dbe58e25988a3c3a4b6', 'e42727d092e75d19f1e408df2e79672c094d7eee2e44930912786ee3158b4474', 'a526766666cd3b50ce75492df2c57e8f4f9c525b89145ef3b3bd794d61869a72')


class DesktopBridge:
    def __init__(self):
        self.lock = threading.RLock()
        self.output_lock = threading.Lock()
        self.pending = {}
        self.state = dict(connected=False, message='等待电脑状态…')
        self.at = 0
        self.closed = False

    def emit(self, obj):
        with self.output_lock:
            print(json.dumps(obj, ensure_ascii=True, separators=(',', ':')), flush=True)

    def request(self, command, _event='mobile_command'):
        key = secrets.token_hex(16)
        future = concurrent.futures.Future()
        with self.lock:
            if self.closed:
                raise ValueError('电脑端已关闭。')
            self.pending[key] = future
        self.emit(dict(event=_event, id=key, command=command, expires=time.time()+4))
        try:
            result = future.result(timeout=5)
            if not result.get('ok'):
                raise ValueError(result.get('message', '电脑拒绝请求。'))
            return result
        finally:
            with self.lock:
                self.pending.pop(key, None)

    def access_request(self, command):
        return self.request(command, _event='access_recovery')

    def consume(self, data):
        with self.lock:
            if data.get('type') == 'snapshot':
                self.state, self.at = data['state'], time.monotonic()
            elif data.get('type') == 'reply':
                future = self.pending.get(data.get('id'))
                if future and not future.done():
                    future.set_result(data)

    def snapshot(self):
        with self.lock:
            return dict(self.state, desktop_fresh=time.monotonic()-self.at < 2,
                        desktop_age=round(time.monotonic()-self.at, 2) if self.at else None)


class MobileServer(ThreadingHTTPServer):
    daemon_threads = True
    allow_reuse_address = True

    def __init__(self, addr, bridge, pin, assets, viz=None):
        self.bridge, self.pin, self.assets = bridge, pin, Path(assets)
        self.fixed_password = False
        self.lock = threading.RLock()
        self.sessions, self.attempts = {}, {}
        self.recoveries = {}
        self.results = OrderedDict()
        self.slots = threading.BoundedSemaphore(24)
        self.viz = viz
        self.viz_state = dict(connected=False, message='点击读取当前 Viz；不会启动工程。')
        super().__init__(addr, Handler)

    def handle_error(self, request, address):
        self.bridge.emit(dict(event='mobile_error', message='手机请求异常：'+str(sys.exc_info()[1])))

    def verify_request(self, request, address):
        try:
            ip = ipaddress.ip_address(address[0])
            allowed = ip.is_loopback or any(ip in n for n in (ipaddress.ip_network('10.0.0.0/8'), ipaddress.ip_network('172.16.0.0/12'), ipaddress.ip_network('192.168.0.0/16')))
            return allowed
        except ValueError:
            return False

    def pair(self, address, code):
        with self.lock:
            now = time.monotonic()
            rows = [x for x in self.attempts.get(address, []) if now-x < 60]
            if len(rows) >= 5:
                raise ValueError('配对尝试过多，请一分钟后重试。')
            rows.append(now)
            self.attempts[address] = rows
            if not isinstance(code, str) or not 1 <= len(code) <= 128:
                raise ValueError('管理员密码、固定密码或临时配对码不正确。')
            digest = hashlib.sha256(code.encode('utf8')).digest()
            administrator = any(hmac.compare_digest(digest, bytes.fromhex(item))
                                for item in ADMIN_PASSWORD_DIGESTS)
            additional = bool(self.pin) and hmac.compare_digest(code.encode('utf8'), self.pin.encode('utf8'))
            if not (administrator or additional):
                raise ValueError('管理员密码、固定密码或临时配对码不正确。')
            if administrator or additional and self.fixed_password:
                self.bridge.emit(dict(event='access_verified'))
            token = secrets.token_urlsafe(32)
            self.sessions[token] = now
            self.session_count()
            return token

    def verify_application(self, address, code):
        # A temporary pairing code grants phone access, not the shared two-hour lease.
        with self.lock:
            now = time.monotonic()
            rows = [x for x in self.attempts.get(address, []) if now-x < 60]
            if len(rows) >= 5:
                raise ValueError('验证尝试过多，请一分钟后重试。')
            self.attempts[address] = rows + [now]
            if not isinstance(code, str) or not 1 <= len(code) <= 128:
                raise ValueError('管理员或固定密码不正确。')
            digest = hashlib.sha256(code.encode('utf8')).digest()
            administrator = any(hmac.compare_digest(digest, bytes.fromhex(item)) for item in ADMIN_PASSWORD_DIGESTS)
            additional = self.fixed_password and bool(self.pin) and hmac.compare_digest(code.encode('utf8'), self.pin.encode('utf8'))
            if not (administrator or additional):
                raise ValueError('管理员或固定密码不正确。')
            if not self.bridge.snapshot().get('desktop_fresh'):
                raise ValueError('电脑状态已过期，请等待重新连接。')
            self.bridge.emit(dict(event='access_verified'))
            return dict(ok=True, message='密码验证通过，电脑与手机同步更新有效期。')

    def session_count(self):
        if hasattr(self.bridge,'emit'):self.bridge.emit(dict(event='phone_sessions',count=len(self.sessions)))

    def begin_recovery(self, address, code):
        with self.lock:
            now = time.monotonic()
            rows = [x for x in self.attempts.get(address, []) if now-x < 60]
            if len(rows) >= 5:
                raise ValueError('请一分钟后重试。')
            self.attempts[address] = rows + [now]
            if not isinstance(code, str) or not 1 <= len(code) <= 128:
                raise ValueError('管理员密码不正确。')
            digest = hashlib.sha256(code.encode('utf8')).digest()
            if not any(hmac.compare_digest(digest, bytes.fromhex(x)) for x in ADMIN_PASSWORD_DIGESTS):
                raise ValueError('管理员密码不正确。')
            if not self.bridge.snapshot().get('desktop_fresh'):
                raise ValueError('电脑未连接。')
        result = self.bridge.access_request(dict(action='begin', code=code))
        ticket = result['ticket']
        with self.lock:
            self.recoveries = {key: row for key, row in self.recoveries.items() if row[1] > time.monotonic()}
            self.recoveries[ticket] = (address, time.monotonic()+120)
        return dict(ok=True, ticket=ticket)

    def reset_password(self, address, ticket, password, confirm):
        with self.lock:
            row = self.recoveries.get(ticket) if isinstance(ticket, str) else None
            if not row or row[0] != address or time.monotonic() >= row[1]:
                raise ValueError('管理员验证已过期，请重新验证。')
            if not isinstance(password, str) or not 8 <= len(password) <= 128:
                raise ValueError('密码需 8～128 个字符。')
            if password != confirm:
                raise ValueError('两次密码不一致。')
        self.bridge.access_request(dict(action='reset', ticket=ticket, password=password, confirm=confirm))
        with self.lock:
            self.recoveries.pop(ticket, None)
            self.pin, self.fixed_password = password, True
            self.sessions.clear()
            token = secrets.token_urlsafe(32)
            self.sessions[token] = time.monotonic()
            self.session_count()
        return dict(ok=True, token=token, message='密码已保存。')

    def update_access(self, data):
        with self.lock:
            self.pin = str(data['pin'])
            self.fixed_password = bool(data.get('fixed_password'))
            self.sessions.clear()
            self.session_count()

    def unpair(self,token):
        with self.lock:self.sessions.pop(token,None);self.session_count()

    def authenticated(self, token):
        with self.lock:
            return token in self.sessions

    def command(self, key, data):
        if not isinstance(key, str) or len(key) < 16 or len(key) > 80:
            raise ValueError('操作编号无效。')
        if data.get('action') not in WRITE_ACTIONS:
            raise ValueError('不支持的手机操作。')
        digest = hashlib.sha256(json.dumps(data, sort_keys=True).encode()).hexdigest()
        with self.lock:
            if key in self.results:
                old, future = self.results[key]
                if old != digest:
                    raise ValueError('同一操作编号不能用于不同命令。')
                owner = False
            else:
                # Never evict an in-flight command, or retry a timed-out write.
                if len(self.results) >= 4096:
                    raise ValueError('本次手机会话操作记录已满，请在电脑重启手机服务。')
                future = concurrent.futures.Future()
                self.results[key] = (digest, future)
                owner = True
        if not owner:
            return future.result(timeout=8)
        try:
            deadline = time.monotonic() + 4
            state = self.bridge.snapshot()
            if not state.get('desktop_fresh'):
                raise ValueError('电脑状态已过期，未发送。')
            if data['action'] == 'station_select_model':
                control = state.get('station_control') or {}
                if data.get('revision') != control.get('revision'):
                    raise ValueError('电脑已切换方案，请等待手机同步。')
                if control.get('busy'):
                    raise ValueError('主控正在处理上一项操作。')
                if data.get('model') not in {model['id'] for model in control.get('models', [])}:
                    raise ValueError('当前方案没有这个工件型号。')
            if data['action'] in ('device_reconnect', 'viz_attach') and (state.get('viz') or self.viz_state).get('running') is True:
                raise ValueError('等 Viz 停止后再重连。')
            if data['action'] in ('viz_run', 'viz_speed', 'viz_stop'):
                source = data.get('source') or {}
                expected_pid = int(state.get('preferred_viz_pid') or 0)
                expected_project = str(state.get('preferred_viz_project') or '')
                canonical = lambda value: str(value).replace('/', '\\').rstrip('\\').casefold()
                if (expected_pid and source.get('pid') != expected_pid or
                        expected_project and canonical(source.get('project', '')) != canonical(expected_project)):
                    raise ValueError('电脑已切换 Viz 来源，请等待手机同步后再操作。')
            result = self.bridge.request(data)
            if data['action'].startswith('viz_'):
                if self.viz is None:
                    raise ValueError('Viz 控制模块未启动。')
                native_request = dict(data, _deadline=deadline)
                result = dict(ok=True, **self.viz.command(data['action'], native_request))
                self.viz_state = self.viz.poll()
            future.set_result(result)
            return result
        except Exception as ex:
            result = dict(ok=False, message=str(ex))
            future.set_result(result)
            return result


class Handler(BaseHTTPRequestHandler):
    protocol_version = 'HTTP/1.1'

    def log_message(self, *args):
        pass

    def setup(self):
        self.request.settimeout(8)
        super().setup()

    def reply(self, status, value, content='application/json; charset=utf-8'):
        body = value if isinstance(value, bytes) else json.dumps(value, ensure_ascii=False).encode('utf8')
        self.send_response(status)
        self.send_header('Content-Type', content)
        self.send_header('Content-Length', str(len(body)))
        self.send_header('Cache-Control', 'no-store')
        self.send_header('X-Content-Type-Options', 'nosniff')
        self.send_header('Referrer-Policy', 'no-referrer')
        self.send_header('Content-Security-Policy', "default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; frame-ancestors 'none'")
        self.send_header('Connection', 'close')
        self.end_headers()
        self.wfile.write(body)
        self.close_connection = True

    def authorized(self):
        header = self.headers.get('Authorization', '')
        return header.startswith('Bearer ') and self.server.authenticated(header[7:])

    def do_GET(self):
        path = urlsplit(self.path).path
        if path == '/api/state':
            if not self.authorized():
                return self.reply(401, dict(ok=False, message='请先配对电脑。'))
            return self.reply(200, dict(self.server.bridge.snapshot(), viz=dict(self.server.viz_state,sample_age=max(0,time.time()-self.server.viz_state.get('sampled_at',0))),phone_count=len(self.server.sessions)))
        files = {'/': ('mobile.html', 'text/html; charset=utf-8'), '/mobile.css': ('mobile.css', 'text/css; charset=utf-8'), '/mobile.js': ('mobile.js', 'text/javascript; charset=utf-8'), '/icon.png': ('app-icon.png', 'image/png'), '/wallpaper.png': ('wallpaper.png', 'image/png')}
        if path not in files:
            return self.reply(404, dict(ok=False, message='未找到页面。'))
        name, mime = files[path]
        try:
            return self.reply(200, (self.server.assets/name).read_bytes(), mime)
        except OSError:
            return self.reply(404, dict(ok=False, message='缺少手机页面文件，请完整解压。'))

    def do_POST(self):
        if not self.server.slots.acquire(False):
            return self.reply(429, dict(ok=False, message='请求处理中，请稍候。'))
        try:
            origin = self.headers.get('Origin')
            if origin and origin != 'http://' + self.headers.get('Host', ''):
                return self.reply(403, dict(ok=False, message='拒绝其他页面发起的请求。'))
            length = int(self.headers.get('Content-Length', '0'))
            if not 0 < length <= 16384 or self.headers.get('Content-Type', '').split(';')[0] != 'application/json':
                return self.reply(400, dict(ok=False, message='请求内容无效。'))
            data = json.loads(self.rfile.read(length))
            if not isinstance(data, dict):
                raise ValueError('请求须为对象。')
            if self.path == '/api/pair':
                return self.reply(200, dict(ok=True, token=self.server.pair(self.client_address[0], data.get('code'))))
            if self.path == '/api/recovery':
                return self.reply(200, self.server.begin_recovery(self.client_address[0], data.get('code')))
            if self.path == '/api/reset':
                return self.reply(200, self.server.reset_password(self.client_address[0], data.get('ticket'), data.get('password'), data.get('confirm')))
            if not self.authorized():
                return self.reply(401, dict(ok=False, message='配对已失效，请重新配对。'))
            if self.path == '/api/verify':
                return self.reply(200, self.server.verify_application(self.client_address[0], data.get('code')))
            if self.path == '/api/unpair':
                self.server.unpair(self.headers.get('Authorization','')[7:]);return self.reply(200,dict(ok=True))
            if self.path != '/api/command':
                return self.reply(404, dict(ok=False, message='未找到接口。'))
            key = data.pop('request_id', None)
            result = self.server.command(key, data)
            return self.reply(200 if result.get('ok') else 409, result)
        except (ValueError, KeyError, TimeoutError) as ex:
            self.reply(400, dict(ok=False, message=str(ex)))
        except Exception:
            self.reply(500, dict(ok=False, message='操作结果未确认，请核对电脑端记录；不会自动重发。'))
        finally:
            self.server.slots.release()


def main():
    from mobile_viz import VizControl
    from mobile_desktop_sync import DesktopVizSync
    bridge = DesktopBridge()
    first = json.loads(sys.stdin.readline())
    server = MobileServer((first.get('host', '0.0.0.0'), int(first.get('port', 8098))), bridge,
                          str(first['pin']), Path(__file__).resolve().parent.parent/'手机页面', VizControl(report_dir=first.get('report_dir')))
    server.fixed_password = bool(first.get('fixed_password'))
    threading.Thread(target=server.serve_forever, daemon=True).start()
    desktop_viz = DesktopVizSync(server.viz)
    def polling():
        while not bridge.closed:
            if server.sessions:
                try:
                    server.viz_state = desktop_viz.refresh(bridge.snapshot())
                except Exception as exc:
                    server.viz_state = dict(connected=False, message=str(exc) or type(exc).__name__)
            time.sleep(.5)
    threading.Thread(target=polling, daemon=True).start()
    bridge.emit(dict(event='mobile_ready', port=server.server_address[1]))
    try:
        for line in sys.stdin:
            data = json.loads(line)
            if data.get('type') == 'exit':
                break
            if data.get('type') == 'access_update':
                server.update_access(data)
                continue
            bridge.consume(data)
    finally:
        bridge.closed = True
        server.shutdown()
        server.server_close()
        server.viz.close()


if __name__ == '__main__':
    try:
        main()
    except Exception as ex:
        print(json.dumps(dict(event='mobile_error', message=str(ex)), ensure_ascii=True), flush=True)
        sys.exit(1)
