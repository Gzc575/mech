import math
import sys
import unittest
from pathlib import Path

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'程序'))
from rl_session import LocalVision, Vision, tcp_pose, apply_display, local_result
from vision_sim_points import collect_flow, flow_steps, capture_mode
from test_viz_flow import node


class Reconnect(unittest.TestCase):
    def setUp(self):
        self.session=LocalVision(dict(jobs=[dict(name='A',job=1)],
                                     job={'1':1},timeout=5))

    def test_registration_is_independent_of_paths(self):
        state=dict(solution_info=dict(path='other/folder'),projects_id={'7':'A','1':'B'})
        s=LocalVision(dict(job={'1':7},jobs=[dict(name='A',job=1)],timeout=5))
        self.assertEqual(s.registered('A',[(4,3,state)]),(4,3))
        with self.assertRaisesRegex(ValueError,'不符'):
            self.session.registered('A',[(4,3,state)])
        with self.assertRaisesRegex(ValueError,'多个'):
            s.registered('A',[(4,3,state),(5,9,state)])
        with self.assertRaisesRegex(ConnectionError,'未加载'):
            s.registered('A',[(4,3,dict(projects_id={'1':'A'}))])

    def test_remote_connects_only_on_capture(self):
        from unittest.mock import patch
        q=dict(ip='192.0.2.1',port=50000,timeout=5,jobs=[dict(name='A',job=1)],job={'1':7})
        with patch('rl_session.socket.create_connection',side_effect=TimeoutError()) as connect:
            s=Vision(q)
            connect.assert_not_called()
            s.axes=[0]*6
            with self.assertRaises(TimeoutError):
                s.trigger('A')
            connect.assert_called_once()

    def test_retry_before_dispatch(self):
        from unittest.mock import Mock,patch
        client=Mock()
        self.session.discover=Mock(side_effect=[ConnectionError('未启动'),TimeoutError(),((2,3,4),None,client)])
        with patch('rl_session.time.sleep'):
            self.assertIs(self.session.connect('A'),client)
        self.assertEqual(self.session.discover.call_count,3)
        client.async_call.assert_not_called()

    def test_no_retry_after_dispatch(self):
        from unittest.mock import Mock,patch
        client=Mock()
        client.async_call.side_effect=TimeoutError()
        self.session.discover=Mock(return_value=((2,3,4),None,client))
        self.session.wait_mode='continue'
        with patch.object(Path,'read_text',side_effect=AssertionError('unexpected file lookup')):
            with self.assertRaises(TimeoutError):
                self.session.trigger('A')
        self.assertEqual(client.async_call.call_count,1)

    def test_client_survives_until_result(self):
        import gc,json,weakref
        from types import SimpleNamespace
        from unittest.mock import patch
        class Client:
            def async_call(self,method,args):
                data=dict(vision_name='A',requestId=args['requestId'],poses=[])
                return SimpleNamespace(result=lambda timeout:SimpleNamespace(msg=json.dumps(data)))
        refs=[]
        def discover(name):
            client=Client()
            refs.append(weakref.ref(client))
            return (2,3,4),None,client
        s=self.session
        s.discover=discover
        s.wait_mode,s.wait_seconds,s.step='continue',5,1
        with patch.object(Path,'read_text',side_effect=AssertionError('unexpected file lookup')):
            s.trigger('A')
        gc.collect()
        self.assertIsNotNone(refs[0]())
        self.assertEqual(s.read('A'),[])
        gc.collect()
        self.assertIsNone(refs[0]())

    def test_diagnostics(self):
        from unittest.mock import Mock,patch
        for exc,detail in [(TimeoutError(),'连接超时'),
                           (ConnectionError('工程未加载'),'工程未加载'),(ValueError('多个实例'),'多个实例')]:
            self.session.discover=Mock(side_effect=exc)
            with patch('rl_session.time.monotonic',side_effect=[0,6]):
                with self.assertRaisesRegex(ValueError,detail):
                    self.session.connect('A')


class Playback(unittest.TestCase):
    def setUp(self):
        self.g=dict(entry=1,points=[
            node(1,'visual_look',2,service='A'),
            node(2,'check_look',3,4,service='A'),
            node(3,'visual_move',1,service='A'),
            node(4,'stop_execution')])
        self.jobs=[dict(name='A',poses=[[1],[2]])]

    def test_local_error_not_empty(self):
        row=dict(vision_name='A',requestId='new',poses=[],
                 exec_result=dict(error_code='CV-EXXXX',details='输入长度不匹配'))
        with self.assertRaisesRegex(ValueError,'输入长度不匹配'):
            local_result(row,'A','new')
        del row['exec_result']
        self.assertEqual(local_result(row,'A','new'),[])
        with self.assertRaises(ValueError):local_result(row,'A','old')
        with self.assertRaises(ValueError):local_result(row,'B','new')
        del row['poses']
        with self.assertRaises(ValueError):local_result(row,'A','new')

    def test_success_without_output(self):
        row=dict(vision_name='A',requestId='new',job_id=24,noCloudInRoi=False,
                 exec_result=dict(error_code='CV-E0000',details=''))
        self.assertEqual(local_result(row,'A','new'),[])
        for other in (dict(moves=[1]),dict(requestId='old'),dict(job_id=None),
                      dict(exec_result=dict(error_code='CV-EXXXX'))):
            with self.assertRaises(ValueError):local_result({**row,**other},'A','new')
        row['poses']=[[0,0,0,1,0,0,0]]
        self.assertEqual(local_result(row,'A','new'),row['poses'])

    def test_left_to_right(self):
        graph=dict(entry=22,points=[
            node(22,'visual_look',53,service='L'),node(53,'visual_look',14,service='R'),
            node(14,'check_look',27,29,service='L'),node(27,'visual_move',8,service='L'),
            node(8,'visual_look',14,service='L'),node(29,'check_look',77,31,service='R'),
            node(77,'visual_move',38,service='R'),node(38,'visual_look',29,service='R'),
            node(31,'stop_execution')])
        class Cameras:
            captures=[]
            batches={'L':iter([[[1],[9]],[[2],[9]],[]]),'R':iter([[[3],[9]],[[4],[9]],[]])}
            def trigger(self,name):self.captures.append(name)
            def read(self,name):return next(self.batches[name])
        camera=Cameras()
        rows=list(flow_steps(graph,[],'live',camera))
        self.assertEqual(camera.captures,list('LRLLRR'))
        self.assertEqual([(r['id'],r['target']) for r in rows if 'target' in r],
                         [(27,[1]),(27,[2]),(77,[3]),(77,[4])])
        self.assertEqual(rows[-1]['id'],31)

    def test_capture_policy(self):
        self.assertEqual(capture_mode({}),'continue')
        self.assertEqual(capture_mode(dict(waitForCameraExposureFinished=True)),'exposure')
        self.assertEqual(capture_mode(dict(is_eye_in_hand=True)),'exposure')
        self.assertEqual(capture_mode(dict(waitForVisionProjectFinished=True)),'finish')

    def test_read_boundary(self):
        for mode in ('viz','continue','exposure','finish'):
            calls=[]
            class Local:
                options={'1':dict(mode=mode,timeout=7)}
                def trigger(self,name):calls.append(self.wait_mode)
                def read(self,name):
                    calls.append('result')
                    return [[1]]
            v=Local()
            flow=flow_steps(self.g,[],'live',v)
            next(flow)
            self.assertEqual(calls[0],mode if mode!='viz' else 'continue')
            self.assertEqual(v.wait_seconds,7)
            self.assertEqual(len(calls),2 if mode=='finish' else 1)
            next(flow)
            next(flow)
            self.assertEqual(calls.count('result'),1)

    def test_camera_on_arm(self):
        class Local:
            options={'1':dict(mode='continue')}
            def trigger(self,name):raise AssertionError('unexpected capture')
        self.g['points'][0]['parameters']['is_eye_in_hand']=True
        with self.assertRaises(ValueError):next(flow_steps(self.g,[],'live',Local()))

    def test_local_fresh_pose(self):
        pose=[.1,.2,.3,1,0,0,0]
        class Local:
            tcp=False
            def trigger(self,name):
                self.capture=getattr(self,'capture',0)+1
                if self.capture==2:raise ValueError('失败')
            def read(self,name):
                return local_result(dict(vision_name=name,requestId='one',poses=[pose]),name,'one')
        local=Local()
        flow=flow_steps(self.g,[],'live',local)
        next(flow)
        next(flow)
        pick=next(flow)
        self.assertEqual(pick['target'],pose)
        self.assertFalse(pick['tcpResult'])
        with self.assertRaisesRegex(ValueError,'失败'):next(flow)
        self.assertEqual(local.step,1)

    def test_repeat(self):
        r=collect_flow(self.g,self.jobs,'strict')
        self.assertGreaterEqual(r['repeat'],0)
        self.assertEqual({s['target'][0] for s in r['flow'] if 'target' in s},{1})
        r=collect_flow(self.g,self.jobs,'traverse')
        self.assertEqual([s['target'][0] for s in r['flow'] if 'target' in s],[1,2])
        self.assertEqual(r['repeat'],-1)

    def test_new_result(self):
        class Service:
            def trigger(self, name):
                self.count+=1
            def read(self, name):
                return [[self.count],[99]] if self.count<3 else []
        v=Service()
        v.count=0
        rows=list(flow_steps(self.g,[],'live',v))
        self.assertEqual([s['target'] for s in rows if 'target' in s],[[1],[2]])
        self.assertEqual(rows[-1]['kind'],'stop_execution')

    def test_packets(self):
        v=Vision.__new__(Vision)
        v.jobs={'A':1}
        v.fresh={}
        packets=iter([[102,1100,b,1,0,1000,0,0,180,0,0,0,0] for b in (0,1)])
        v.exchange=lambda *a:next(packets)
        rows=v.read('A')
        self.assertEqual(len(rows),2)
        self.assertEqual(rows[0][0],1)
        self.assertAlmostEqual(rows[0][4],1)
        for invalid in ([102,1100,1,2,0],[102,1100,0,0,0],[102,1001]):
            v.exchange=lambda *a:invalid
            with self.assertRaises(ValueError):v.read('A')
        with self.assertRaises(ValueError):tcp_pose([math.nan]*6)

    def test_display_only(self):
        class Source:
            axes=[0]*6
            running=False
            def guard(self):pass
            def call(self,name):
                return {'getRobotConfig':dict(robot_type='ROKAE_NB80_50_26',tcp_in_flange=[],current_tool_index=1),
                        'getRobotGeometry':dict(joint_positions=self.axes,robot_base_pose=[]),
                        'getExecutionState':dict(running=self.running)}[name]
        s=Source()
        q=dict(axes=[.1]*6,before=[0]*6,tcp=[],tool=1,basePose=[])
        calls=[]
        def send(src,op,args):
            calls.append(op)
            src.axes=args['joint_positions']
        def run():return apply_display(s,q,send,lambda a,b:a)
        self.assertEqual(run()['axes'],q['axes'])
        with self.assertRaises(ValueError):run()
        q['before']=s.axes
        s.running=True
        with self.assertRaises(ValueError):run()
        self.assertEqual(calls,['setJointPositions'])


if __name__=='__main__':unittest.main()
