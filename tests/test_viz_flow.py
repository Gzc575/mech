"""Offline graph tests. No controller or site assets required."""
import sys
import unittest
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'程序'))
from vision_sim_points import expand_flow


def node(step,kind,*ports,service=None,**params):
    return dict(step=step,name=str(step),motion=kind,parameters=params,
                ports={str(i):[p] for i,p in enumerate(ports)},skipped=False,
                service=service,motion_type=0,reset=[4])


def run(nodes, **jobs):
    return expand_flow(dict(entry=1,points=nodes),
                       [dict(name=name,poses=poses) for name,poses in jobs.items()])


class Flow(unittest.TestCase):
    def test_counter_and_reset(self):
        nodes=[node(1,'visual_look',2,service='A'),node(2,'relative_move',3,relative_to=3,
               relativeMoveTFType=1,pose=[0,0,.03,1,0,0,0]),
               node(3,'visual_move',4,service='A'),node(4,'counter',2,5,count=1),
               node(5,'reset_task',2)]
        trace=run(nodes[::-1],A=[[n] for n in range(4)])
        self.assertEqual([r['port'] for r in trace if r['id']==4],[0,1,0,1])
        self.assertEqual([r['target'] for r in trace if 'target' in r],[[i//2] for i in range(8)])
        self.assertEqual(trace[-1]['kind'],'empty')

    def test_no_material(self):
        nodes=[node(1,'check_look',4,2,service='L'),node(2,'notify',3,message='补料'),
               node(3,'stop_execution',exitReason='无料'),node(4,'visual_move',service='L')]
        self.assertEqual([r['id'] for r in run(nodes,L=[])],[1,2,3])
        with self.assertRaises(ValueError):run(nodes)
        self.assertEqual([r['id'] for r in run(nodes,L=[[1]])],[1,4])

    def test_failure_port(self):
        nodes=[node(1,'visual_move',2,3,service='L'),node(2,'stop_execution'),
               node(3,'visual_move',service='R')]
        trace=run(nodes,L=[],R=[[1]])
        self.assertEqual([r['id'] for r in trace],[1,3])
        self.assertEqual(trace[1]['target'],[1])

    def test_direct_io(self):
        sig=[dict(port=7,value=True)]
        n=[node(1,'set_do',2,digital_list=sig),
           node(2,'check_di',digital_list=sig,checkMode=1,needTimeout=True,timeout=500)]
        out=run(n)
        self.assertEqual(out[0]['signals'],sig)
        self.assertEqual(out[1]['timeout'],500)
        n[1]['ports']['1']=[1]
        with self.assertRaises(ValueError):run(n)
        n[0]['parameters']['source']=1
        with self.assertRaises(ValueError):run(n[:1])

    def test_guard(self):
        with self.assertRaises(ValueError):run([node(1,'notify',1,message='a')])
        with self.assertRaises(ValueError):run([node(1,'unknown')])

    def test_reference(self):
        nodes=[node(1,'relative_move',2,relative_to=2,relativeMoveTFType=1,pose=[0,0,.15]),
               node(2,'relative_move',relative_to=2,relativeMoveTFType=3,pose=[0,0,.62])]
        self.assertEqual([(x['z'],x['absolute']) for x in run(nodes)],[(.15,False),(.62,True)])


if __name__=='__main__':unittest.main()
