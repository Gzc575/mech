"""Loopback Dashboard and HSES tests plus an in-memory SFTP peer."""
import os
from pathlib import Path
import shlex
from socketserver import BaseRequestHandler, DatagramRequestHandler, ThreadingTCPServer, UDPServer
import struct
import sys
from tempfile import TemporaryDirectory
from threading import Thread
from types import SimpleNamespace

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / '程序'))
from robot_control import YaskawaHses
from robot_program_online import online_program
from ur_program_online import UrDashboard
from denso_program_online import DensoRc8


def running_server(server):
    Thread(target=server.serve_forever, daemon=True).start()
    return server.server_address[1]


def operate(adapter, action, **args):
    controller = SimpleNamespace(adapter=adapter, session='test')
    return online_program(controller, dict(action='program_online_' + action, session='test', **args))


def rejected(adapter, expected, **request):
    try:
        operate(adapter, 'apply', **request)
    except ValueError as error:
        assert expected in str(error), error
    else:
        raise AssertionError(expected)


def yaskawa():
    original = b'/JOB\r\n//NAME TEST\r\n//POS\r\n//INST\r\nNOP\r\nTIMER T=1.0\r\nEND\r\n'
    store = dict(body=original, staged=bytearray(), writes=0, active=True, requests=[])

    class JobState(DatagramRequestHandler):
        def finish(self):
            pass

        def handle(self):
            frame, sock = self.request
            command = struct.unpack_from('<H', frame, 24)[0]
            if command == 0x73:
                data = struct.pack('<32sIII', b'TEST', 4, 2, 100)
            elif command == 0x75:
                instance = struct.unpack_from('<H', frame, 26)[0]
                if instance == 101:
                    data = struct.pack('<13i', 16, 0, 1, 0, 0, 1000, 2000, 3000, 0, 0, 0, 0, 0)
                else:
                    assert instance == 1
                    data = struct.pack('<13i', 0, 0, 1, 0, 0, 10, 20, 30, 40, 50, 60, 0, 0)
            else:
                assert command == 0x72
                data = struct.pack('<II', 32 | (8 if store['active'] else 0), 0)
            sock.sendto(response(frame, frame[29], 0, data), self.client_address)

    class Files(DatagramRequestHandler):
        def finish(self):
            pass

        def handle(self):
            frame, sock = self.request
            command = frame[29]
            block = struct.unpack_from('<I', frame, 12)[0]
            payload = frame[32:]
            if command in (0x32, 0x16):
                if frame[10]:
                    return
                assert payload == (b'*.JBI' if command == 0x32 else b'TEST.JBI')
                data = b'TEST.JBI\r\n' if command == 0x32 else store['body']
                block = 0x80000000 if command == 0x32 else 0x80000001
            else:
                assert command == 0x15 and not store['active']
                data = b''
                if block == 0:
                    assert payload == b'TEST.JBI'
                    store['staged'].clear()
                    store['requests'].clear()
                else:
                    assert 1 <= len(payload) <= 479
                    store['requests'].append(block)
                    store['staged'].extend(payload)
                    if block & 0x80000000:
                        store['body'] = bytes(store['staged'])
                        store['writes'] += 1
            sock.sendto(response(frame, command, block, data), self.client_address)

    def response(frame, command, block, content):
        header = bytearray(frame[:32])
        struct.pack_into('<H', header, 6, len(content))
        header[10] = 1
        struct.pack_into('<I', header, 12, block)
        header[24:32] = bytes([command | 128]) + bytes(7)
        return bytes(header) + content

    with UDPServer(('127.0.0.1', 0), JobState) as control, UDPServer(('127.0.0.1', 0), Files) as files:
        adapter = YaskawaHses(dict(host='127.0.0.1', port=running_server(control),
                                   program_file_port=running_server(files)))
        try:
            motion = operate(adapter, 'execution', task='控制柜作业', stream=True)
            assert motion['execution'] == 'running' and motion['actual_pose']['xyz_mm'] == [1, 2, 3]
            assert motion['progpointer']['step'] == 2
            result = operate(adapter, 'tasks')
            task = result['tasks'][0]
            assert result['active'] == '主任务 TEST'
            assert operate(adapter, 'modules', task=task)['modules'][0]['name'] == 'TEST.JBI'
            target = dict(task=task, module='TEST.JBI')
            before = operate(adapter, 'read', **target)
            draft = before['text'].replace('TIMER T=1.0', 'TIMER T=2.0\n' + 'NOP\n' * 200).replace('\n\n', '\n')
            request = dict(target, revision=before['revision'], draft=draft, confirmed=True)
            assert 'TIMER T=2.0' in operate(adapter, 'preview', **request)['diff']
            rejected(adapter, '正常停止', **request)
            store['active'] = False
            taught = operate(adapter, 'teach', **target, revision=before['revision'])
            assert taught == dict(kind='pulses', values=(10, 20, 30, 40, 50, 60), tool=1)
            store['body'] = original.replace(b'1.0', b'3.0')
            rejected(adapter, '程序已变化', **request)
            store['body'] = original
            receipt = operate(adapter, 'apply', **request)
            assert receipt['file_verified'] and 'loaded_verified' not in receipt
            assert receipt['text'] == draft and Path(receipt['backup']).read_bytes() == original
            assert store['writes'] == 1 and store['requests'] == [1, 2, 0x80000003]
        finally:
            adapter.close()
            control.shutdown()
            files.shutdown()


def universal_robots():
    original = b'def test():\n  sync()\nend\n'
    files = {'/programs/demo.script': original, '/programs/robot.urp': b'binary',
             '/programs/robot.script': original}
    state = dict(mode='PAUSED', reject_rename=False)

    class Dashboard(BaseRequestHandler):
        def handle(self):
            self.request.sendall(b'Connected: Universal Robots Dashboard Server\n')
            with self.request.makefile('rb') as stream:
                for command in stream:
                    if command == b'get loaded program\n':
                        self.request.sendall(b'Loaded program: /programs/robot.urp\n')
                    else:
                        assert command == b'programState\n'
                        self.request.sendall((state['mode'] + ' robot.urp\n').encode())

    def sftp(commands):
        cmd, *args = shlex.split(commands[0])
        if cmd == 'ls':
            return '\n'.join(files)
        if cmd == 'get':
            Path(args[1]).write_bytes(files[args[0]])
        elif cmd == 'put':
            files[args[1]] = Path(args[0]).read_bytes()
        elif cmd == 'rename':
            if state['reject_rename']:
                raise ValueError('rename unsupported')
            files[args[1]] = files.pop(args[0])
        elif cmd == 'ln':
            if args[1] in files:
                raise ValueError('already exists')
            files[args[1]] = files[args[0]]
        elif cmd == '-rm':
            files.pop(args[0], None)
        else:
            raise AssertionError(commands)

    with ThreadingTCPServer(('127.0.0.1', 0), Dashboard) as server:
        adapter = UrDashboard(('127.0.0.1', running_server(server)), 'robot')
        adapter.sftp = sftp
        try:
            result = operate(adapter, 'tasks')
            assert result['active'] == '/programs/robot.urp · PAUSED'
            task = result['tasks'][0]
            modules = operate(adapter, 'modules', task=task)['modules']
            assert modules == [dict(name='demo.script', editable=True), dict(name='robot.script', editable=False)]
            target = dict(task=task, module='demo.script')
            before = operate(adapter, 'read', **target)
            request = dict(target, revision=before['revision'], draft=before['text'].replace('sync()', 'sleep(1)'), confirmed=True)
            rejected(adapter, '已停止', **request)
            state['mode'] = 'STOPPED'
            state['reject_rename'] = True
            rejected(adapter, '提交未核验', **request)
            assert files['/programs/demo.script'] == original
            state['reject_rename'] = False
            saved = operate(adapter, 'apply', **request)
            assert saved['file_verified'] and saved['active'] == '/programs/robot.urp · STOPPED'
            assert Path(saved['backup']).read_bytes() == original
            assert files['/programs/demo.script'] == b'def test():\n  sleep(1)\nend\n'
            assert files['/programs/robot.script'] == original
            fresh = dict(task=task, module='new.script', draft='def new():\n  sync()\nend', confirmed=True)
            assert operate(adapter, 'create', **fresh)['file_verified']
            assert files['/programs/new.script'] == (fresh['draft'] + '\n').encode()
            for duplicate in ('new.script', 'robot.script'):
                try:
                    operate(adapter, 'create', **dict(fresh, module=duplicate))
                except ValueError as error:
                    assert '已有同名' in str(error)
                else:
                    raise AssertionError('create replaced an existing file')
            assert all('.gzc-' not in name for name in files)
        finally:
            server.shutdown()


def denso():
    initial = 'Sub Main\r\n  Delay 10\r\nEnd Sub\r\n'
    cabinet = dict(text=initial, task=3, writes=0)

    def pack_string(value):
        content = value.encode('utf-16le')
        return struct.pack('<I', len(content)) + content

    class Rc8(BaseRequestHandler):
        def handle(self):
            with self.request.makefile('rb') as stream:
                while True:
                    header = stream.read(15)
                    if not header:
                        return
                    tag, size, serial, version, function, count = struct.unpack('<BIHHiH', header)
                    body = stream.read(size-15)
                    assert tag == 1 and body[-1] == 4 and version == 0
                    payload = b''
                    if function == 3:
                        assert count == 4 and 'CaoProv.DENSO.VRC'.encode('utf-16le') in body
                        payload = struct.pack('<HII', 19, 1, 100)
                    elif function in (6, 8):
                        assert count == 3 and 'Pro1'.encode('utf-16le') in body
                        payload = struct.pack('<HII', 19, 1, 101)
                    elif function in (12, 14):
                        payload = struct.pack('<HI', 0x2008, 1) + pack_string('Pro1.pcs' if function == 12 else 'Pro1')
                    elif function == 21:
                        payload = struct.pack('<HI', 8, 1) + pack_string('Local RC8')
                    elif function == 52:
                        payload = struct.pack('<HI', 8, 1) + pack_string(cabinet['text'])
                    elif function == 53:
                        assert count == 2 and cabinet['task'] == 2
                        second = body[14:-1]
                        length, kind, elements, string_size = struct.unpack_from('<IHII', second)
                        assert length == len(second)-4 and kind == 8 and elements == 1
                        assert string_size == len(second)-14
                        cabinet['text'] = second[14:].decode('utf-16le')
                        cabinet['writes'] += 1
                    elif function == 87:
                        assert 'GetStatus'.encode('utf-16le') in body
                        payload = struct.pack('<HII', 3, 1, cabinet['task'])
                    else:
                        assert function in (1, 2, 4, 99)
                    data = (struct.pack('<I', len(payload)) + payload if payload else b'') + b'\x04'
                    response = struct.pack('<BIHHiH', 1, 15+len(data), serial, 0, 0, int(bool(payload))) + data
                    self.request.sendall(response[:10])
                    self.request.sendall(response[10:])

    with ThreadingTCPServer(('127.0.0.1', 0), Rc8) as server:
        adapter = DensoRc8(('127.0.0.1', running_server(server)))
        try:
            assert 'Local RC8' in adapter.state()['identity']
            task = operate(adapter, 'tasks')['tasks'][0]
            assert operate(adapter, 'modules', task=task)['modules'] == [dict(name='Pro1.pcs', editable=True)]
            target = dict(task=task, module='Pro1.pcs')
            snapshot = operate(adapter, 'read', **target)
            request = dict(target, revision=snapshot['revision'],
                           draft=snapshot['text'].replace('Delay 10', 'Delay 20'), confirmed=True)
            rejected(adapter, '未处于 Ready', **request)
            cabinet['task'] = 2
            cabinet['text'] = initial.replace('10', '15')
            rejected(adapter, '程序已变化', **request)
            cabinet['text'] = initial
            receipt = operate(adapter, 'apply', **request)
            assert receipt['file_verified']
            assert cabinet['writes'] == 1 and cabinet['text'] == initial.replace('10', '20')
            assert Path(receipt['backup']).read_bytes() == initial.encode()
        finally:
            server.shutdown()


if __name__ == '__main__':
    with TemporaryDirectory() as temp:
        os.environ['LOCALAPPDATA'] = temp
        yaskawa()
        universal_robots()
        denso()
    print('MULTIBRAND_PROGRAM_ONLINE_PASS')
