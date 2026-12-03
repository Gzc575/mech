"""Check live RAPID module editing against a loopback RWS server."""
from html import escape
from http.server import BaseHTTPRequestHandler, HTTPServer
import os
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
from threading import Thread
from types import SimpleNamespace
from urllib.parse import parse_qs, urlsplit

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / '程序'))
from robot_control import AbbRws
from robot_program_online import online_program


def verify():
    before = 'MODULE MainModule\n    ! A & B\n    PROC main()\n        WaitTime 1;\n    ENDPROC\nENDMODULE'
    draft = before.replace('WaitTime 1', 'WaitTime 2')
    state = dict(text=before, count=1, running=False, lock=False, writes=0, corrupt=False, staged={}, added={})

    class Rws(BaseHTTPRequestHandler):
        def log_message(self, *_):
            pass

        def reply(self, status, body=''):
            data = ('<html>' + body + '</html>').encode() if body else b''
            self.send_response(status)
            self.send_header('Content-Length', len(data))
            self.end_headers()
            self.wfile.write(data)

        def do_GET(self):
            path = urlsplit(self.path)
            if path.path in state['staged']:
                data = state['staged'][path.path]
                self.send_response(200)
                self.send_header('Content-Length', len(data))
                self.end_headers()
                self.wfile.write(data)
            elif path.path == '/rw/system':
                self.reply(200, '<span class="sysid">virtual</span><span class="rwversion">6.15.0</span>')
            elif path.path == '/rw/cfg/moc/ROBOT/instances':
                self.reply(200, '<li class="cfg-dt-instance-li"><li title="use_robot_type">'
                           '<span class="value">IRB4600_60_205</span></li></li>')
            elif path.path == '/rw/rapid/tasks':
                self.reply(200, '<li class="rap-task-li" title="T_ROB1"><span class="active">On</span>'
                           '<span class="motiontask">true</span></li>')
            elif path.path == '/rw/rapid/tasks/T_ROB1/pcp':
                self.reply(200, '<li class="pcp-info" title="progpointer"><span class="modulename">MainModule</span>'
                           '<span class="beginposition">4,9</span><span class="routinename">main</span></li>')
            elif path.path == '/rw/motionsystem/mechunits/ROB_1/robtarget':
                assert parse_qs(path.query) == {'coordinate': ['Base']}
                self.reply(200, '<li class="ms-robtargets" title="ROB_1"><span class="x">300</span>'
                           '<span class="y">-25</span><span class="z">880.5</span></li>')
            elif path.path == '/rw/motionsystem/mechunits/ROB_1/jointtarget':
                body = ''.join(f'<span class="rax_{i}">{i}</span>' for i in range(1, 7))
                self.reply(200, f'<li class="ms-jointtarget" title="ROB_1">{body}</li>')
            elif path.path == '/rw/rapid/execution':
                value = 'running' if state['running'] else 'stopped'
                self.reply(200, f'<span class="ctrlexecstate">{value}</span>')
            elif self.path == '/rw/rapid/modules?task=T_ROB1':
                self.reply(200, ''.join(
                    f'<li class="rap-module-info-li"><span class="name">{name}</span>'
                    f'<span class="type">{kind}</span></li>'
                    for name, kind in [('MainModule', 'ProgMod'), ('BASE', 'SysMod')] +
                    [(name, 'ProgMod') for name in state['added']]))
            elif path.path in ('/rw/rapid/modules/MainModule', '/rw/rapid/modules/BASE'):
                query = parse_qs(path.query)
                assert query == {'resource': ['module-text'], 'task': ['T_ROB1']}
                self.reply(200, f'<span class="change-count">{state["count"]}</span>'
                           f'<span class="module-text">{escape(state["text"])}</span>')
            elif path.path.startswith('/rw/rapid/modules/') and path.path.rsplit('/', 1)[-1] in state['added']:
                module = path.path.rsplit('/', 1)[-1]
                self.reply(200, '<span class="change-count">1</span>'
                           f'<span class="module-text">{escape(state["added"][module])}</span>')
            else:
                self.reply(404)

        def do_POST(self):
            payload = parse_qs(self.rfile.read(int(self.headers['Content-Length'])).decode())
            if self.path == '/fileservice/$home/':
                assert state['lock'] and payload['fs-action'] == ['create']
                self.reply(201)
            elif self.path == '/rw/rapid/tasks/T_ROB1?action=loadmod':
                assert state['lock'] and not state['running'] and payload['replace'] == ['false']
                file = payload['modulepath'][0]
                content = state['staged']['/fileservice/$home/' + file.removeprefix('$HOME/')]
                state['added'][Path(file).stem] = content.decode().strip()
                self.reply(204)
            elif self.path == '/rw/mastership/rapid?action=request':
                assert not state['lock']
                state['lock'] = True
                self.reply(204)
            elif self.path == '/rw/mastership/rapid?action=release':
                assert state['lock']
                state['lock'] = False
                self.reply(204)
            elif self.path == '/rw/rapid/modules/MainModule?task=T_ROB1&action=set-module-text':
                assert state['lock'] and not state['running']
                state['writes'] += 1
                state['count'] += 1
                state['text'] = payload['text'][0] + ('\n! unexpected' if state['corrupt'] else '')
                self.reply(200)
            else:
                self.reply(404)

        def do_PUT(self):
            assert state['lock'] and self.path.startswith('/fileservice/$home/GZC')
            state['staged'][self.path] = self.rfile.read(int(self.headers['Content-Length']))
            self.reply(201)

    with TemporaryDirectory() as temp, HTTPServer(('127.0.0.1', 0), Rws) as server:
        thread = Thread(target=server.serve_forever)
        thread.start()
        original_localappdata = os.environ.get('LOCALAPPDATA')
        os.environ['LOCALAPPDATA'] = temp
        try:
            controller = SimpleNamespace(adapter=AbbRws({'url': f'http://127.0.0.1:{server.server_port}'}), session='local')
            params = dict(session='local', task='T_ROB1', module='MainModule')

            def run(action, **options):
                return online_program(controller, dict(params, action='program_online_' + action) | options)

            controller.adapter.state = lambda: dict(mode='AUTO', servo=True, alarm=False)
            state['running'] = True
            execution = run('execution', stream=True)
            assert execution['actual_pose']['xyz_mm'] == [300, -25, 880.5]
            assert execution['stopped_pose'] is None and execution['progpointer']['line'] == 4
            state['running'] = False
            assert run('teach', revision=run('read')['revision'])['values'] == [1, 2, 3, 4, 5, 6]

            def rejected(action, message, **options):
                try:
                    run(action, **options)
                except ValueError as error:
                    assert message in str(error), error
                else:
                    raise AssertionError(message)

            assert run('tasks')['tasks'] == ['T_ROB1']
            assert run('modules')['modules'][1] == dict(name='BASE', editable=False)
            active = run('read')
            assert active['text'] == before
            request = dict(revision=active['revision'], draft=draft, confirmed=True)
            assert '+        WaitTime 2;' in run('preview', **request)['diff']
            state['running'] = True
            rejected('apply', '尚未停止', **request)
            state['running'] = False
            state['count'] += 1
            rejected('apply', '程序已变化', **request)
            assert not state['lock'] and not state['writes']
            active = run('read')
            applied = run('apply', **dict(request, revision=active['revision']))
            assert applied['loaded_verified'] and applied['text'] == draft
            assert Path(applied['backup']).read_text('utf-8') == before
            state['corrupt'] = True
            rejected('apply', '写回未核验', revision=applied['revision'], draft=before, confirmed=True)
            assert state['writes'] == 2 and not state['lock']
            fresh = dict(module='NewModule', draft='MODULE NewModule\nENDMODULE', confirmed=True)
            state['running'] = True
            rejected('create', '尚未停止', **fresh)
            state['running'] = False
            created = run('create', **fresh)
            assert created['loaded_verified'] and created['text'] == fresh['draft']
            rejected('create', '已有同名模块', **fresh)
            assert len(state['staged']) == 1 and not state['lock']
        finally:
            server.shutdown()
            thread.join()
            if original_localappdata is None:
                del os.environ['LOCALAPPDATA']
            else:
                os.environ['LOCALAPPDATA'] = original_localappdata
    print('ROBOT_PROGRAM_ONLINE_PASS')


if __name__ == '__main__':
    verify()
