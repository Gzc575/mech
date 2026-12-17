import math
import sys
import unittest
from pathlib import Path

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'程序'))
from rl_session import Vision, tcp_pose, apply_display
from vision_sim_points import collect_flow, flow_steps
from test_viz_flow import node


class Playback(unittest.TestCase):
    def setUp(self):
        self.g=dict(entry=1,points=[
            node(1,'visual_look',2,service='A'),
            node(2,'check_look',3,4,service='A'),
            node(3,'visual_move',1,service='A'),
            node(4,'stop_execution')])
        self.jobs=[dict(name='A',poses=[[1],[2]])]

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
