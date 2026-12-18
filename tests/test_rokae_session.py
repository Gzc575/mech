"""No network, real SDK, hardware or robot files."""
from pathlib import Path
import sys, unittest, tempfile, hashlib, zipfile
from types import SimpleNamespace as Obj
from unittest.mock import Mock
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'程序'))
from rokae_session import Session, dispatch
from rokae_xcore import RokaeXCore


class Offline(unittest.TestCase):
    def setUp(self):
        self.api=Mock()
        self.api.side_effect=None
        self.mode='idle'
        self.power='on'
        self.auto='auto'
        self.calls=[]
        self.sdk=Obj(Event=Obj(rlExecution=1),OperationState=Obj(idle='idle',rlProgram='rl'),
                     PowerState=Obj(on='on'),OperateMode=Obj(automatic='auto'),
                     MotionControlMode=Obj(NrtRLTask='rl'),CoordinateType=Obj(endInRef=0))
        self.robot=Session(self.api,self.sdk)
        self.robot.call=self.call
        self.q=dict(project='Cell1',task='Main',active='Cell1',confirm=True,rate=10,loop=False)
        self.fail=''

    def call(self,method,*a):
        self.calls.append((method,a))
        if method==self.fail: raise ValueError('offline')
        return dict(projectsInfo=[Obj(name='Cell1',taskList=['Main'])],operationState=self.mode,
                    powerState=self.power,operateMode=self.auto,jointPos=[0.1]*6,
                    posture=[0.1]*6,importFile='copy.mod',importProject='copy').get(method)

    def command(self,name,**opts):
        return self.robot.command(dict(self.q,op=name,**opts))

    def test_state(self):
        self.robot.event(dict(taskName='A',executeLine=3,executeFile='a.mod',lookaheadLine=9,lookaheadFile='b.mod'))
        state=self.command('sample')
        self.assertEqual(state['pointer']['line'],3)
        self.assertEqual(state['pointer']['next'],9)
        self.assertEqual(state['tcp'][0],100)
        self.assertEqual(state['axes'][0],5.73)
        self.robot.last=(0,self.robot.last[1])
        self.assertNotIn('pointer',self.command('sample'))

    def test_board_modes(self):
        self.sdk.LogInfoLevel=Obj(error=2)
        self.robot.call=lambda method,*args: [] if method=='queryControllerLog' else self.call(method,*args)
        for plan in ('step','cycle','flow'):
            self.command('load')
            with self.assertRaises(ValueError):
                self.command('run',plan=plan)
            self.assertTrue(self.command('main',plan=plan)['prepared'])
            with self.assertRaises(ValueError):
                self.command('run',plan=plan,loop=True)
            with self.assertRaises(ValueError):
                self.command('run',plan='cycle' if plan=='step' else 'step')
            self.command('run',plan=plan)
            self.assertIn(('setProjectRunningOpt',(0.1,False)),self.calls)
            self.assertEqual(self.calls[-1],('runProject',()))
            self.command('pause')
            self.assertEqual(self.calls[-1],('pauseProject',()))
            self.command('run',plan=plan)
            self.assertEqual(self.calls[-1],('runProject',()))

    def test_compile_fault(self):
        self.sdk.LogInfoLevel=Obj(error=2)
        batches=iter([[],[Obj(timestamp='now',id=4,content='syntax error')]])
        self.robot.call=lambda method,*args: next(batches) if method=='queryControllerLog' else self.call(method,*args)
        self.command('load')
        with self.assertRaisesRegex(ValueError,'syntax error'):
            self.command('main',plan='step')
        with self.assertRaises(ValueError):
            self.command('run',plan='step')
        self.assertNotIn(('runProject',()),self.calls)

    def test_bound(self):
        with self.assertRaises(ValueError): self.command('run')
        self.command('load')
        with self.assertRaises(ValueError): self.command('main',active='Other')
        with self.assertRaises(ValueError): self.command('run')
        self.assertNotIn(('runProject',()),self.calls)

    def test_live_rate(self):
        for invalid in [dict(rate=11),dict(rate=0),dict(rate=True),dict(active='Other'),dict(task='Changed')]:
            self.mode='idle'
            self.command('load')
            self.command('run')
            self.mode='rl'
            self.command('rate',rate=4,loop=True)
            self.assertEqual(self.calls[-1],('setProjectRunningOpt',(0.04,False)))
            with self.assertRaises(ValueError): self.command('rate',**invalid)
            with self.assertRaises(ValueError): self.command('rate',rate=3)
        self.mode='idle'
        self.command('run')
        self.command('sample')
        self.mode='rl'
        with self.assertRaises(ValueError): self.command('rate',rate=3)

    def test_controls(self):
        self.command('load')
        self.command('main')
        self.command('run',loop=True)
        self.assertIn(('setProjectRunningOpt',(0.1,True)), self.calls)
        self.assertEqual(self.calls[-1],('runProject',()))
        self.mode='moving'
        self.command('pause')
        self.assertEqual(self.calls[-1],('pauseProject',()))

    def test_guards(self):
        self.command('load')
        for opts in (dict(confirm=False),dict(rate=0),dict(rate=True),dict(rate=101),dict(task='other'),dict(loop='false')):
            with self.assertRaises(ValueError): self.command('run',**opts)
        self.auto='manual'
        with self.assertRaises(ValueError): self.command('run')
        self.auto='auto'
        self.power='off'
        with self.assertRaises(ValueError): self.command('run')
        self.power='on'
        self.mode='moving'
        with self.assertRaises(ValueError): self.command('run')
        with self.assertRaises(ValueError): self.command('step')
        self.assertNotIn(('runProject',()),self.calls)

    def test_failed_speed(self):
        self.command('load')
        self.fail='setProjectRunningOpt'
        with self.assertRaises(ValueError): self.command('run')
        self.assertNotIn(('runProject',()),self.calls)

    def test_import(self):
        with tempfile.TemporaryDirectory() as tmp:
            for op,name in [('module','test.mod'),('package','test.zip')]:
                path=Path(tmp)/name
                if op=='module': path.write_text('test')
                else:
                    with zipfile.ZipFile(path,'w') as z:z.writestr('Task_List/test.mod','test')
                with self.assertRaises(ValueError): self.command(op,path=str(path),sha='changed')
                self.command(op,path=str(path),sha=hashlib.sha256(path.read_bytes()).hexdigest())
                self.assertIs(self.calls[-1][1][-1],False)
                self.assertIsNone(self.robot.bound)

    def test_dispatch(self):
        a=object.__new__(RokaeXCore)
        a.sdk=Mock()
        a.flag=Mock(return_value=True)
        c=Obj(adapter=a,session='new')
        with self.assertRaises(ValueError):dispatch(c,dict(session='old',op='pause'))
        with self.assertRaises(ValueError):dispatch(c,dict(session='new',op='run',at=1,confirm=True))
        with self.assertRaises(ValueError):dispatch(c,dict(session='new',op='load',at=__import__('time').time(),confirm=True))
        a.sdk.request.assert_not_called()

if __name__=='__main__':unittest.main()
