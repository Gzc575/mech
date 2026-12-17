import json
import sys
import unittest
import tempfile
from pathlib import Path
from types import SimpleNamespace

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'程序'))
from viz_rokae_rl import generate, inspect


class TestDraft(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        root = Path(tmp.name)
        self.file = root/'cell'/'cell.viz'
        self.file.parent.mkdir()
        self.nodes = [dict(guid=str(i), taskID=i, type='move', motion_type=0,
                           move_target_type=0,target=[i/10]*6) for i in [2,1]]
        self.edges = [dict(source_guid=str(i),dest_guid=str(i+1),out_port=0) for i in range(2)]
        self.args = SimpleNamespace(workflow=self.file.parent, output=root/'out', abb_tool='ToolA')
        self.save()

    def save(self, model='ROKAE_NB80_50_26'):
        self.file.write_text(json.dumps(dict(robots=[dict(robot_type=model)],
            mission=dict(entry=dict(guid='0',taskID=0), tasks=self.nodes, transitions=self.edges))))
        self.args.digest=__import__('hashlib').sha256(self.file.read_bytes()).hexdigest()

    def render(self):
        generate(self.args)
        return (self.args.output/'Task_List'/'GZC_Export.mod').read_text()

    def test_order(self):
        rl=self.render()
        self.assertLess(rl.index('5.729578'),rl.index('11.459156'))
        self.assertEqual(rl.count('MoveAbsJ'),2)
        self.assertNotIn('MM_Start_Viz',rl)
        with self.assertRaises(ValueError): self.render()

    def test_changed(self):
        self.file.write_bytes(self.file.read_bytes()+b' ')
        with self.assertRaises(ValueError): self.render()

    def test_brand(self):
        self.save('GP12')
        with self.assertRaises(ValueError): self.render()

    def test_linear(self):
        self.nodes[0]['motion_type']=1
        self.save()
        with self.assertRaises(ValueError): self.render()

    def test_entry_group(self):
        from vision_sim_points import load_graph
        self.nodes[1].update(type='visual_look',vision_name='left')
        self.nodes[0].update(type='visual_move',vision_name='left',sendTarget=True)
        reset=dict(guid='r',taskID=3,type='reset_task',taskList=[dict(guid='outside')])
        group=dict(guid='g',taskID=91,type='procedure',entry=dict(guid='0',taskID=0),
                   tasks=self.nodes+[reset],transitions=self.edges+[
                       dict(source_guid='2',dest_guid='r',out_port=0)])
        self.nodes=[group,dict(guid='outside',taskID=48,type='counter')]
        self.edges=[dict(source_guid='0',dest_guid='g',out_port=0)]
        self.save()
        graph=load_graph(self.file)
        self.assertEqual(graph['entry'],1)
        self.assertEqual([p['step'] for p in graph['points']],[1,2,3])
        self.assertEqual(graph['points'][2]['outer_reset'],[48])
        self.assertEqual(graph['points'][2]['reset'],[])
        self.edges.append(dict(source_guid='g',dest_guid='outside',out_port=0))
        self.save()
        with self.assertRaisesRegex(ValueError,'外层后续'):
            load_graph(self.file)

    def test_graph(self):
        self.nodes[1].update(type='visual_look',vision_name='left')
        self.nodes[0].update(type='visual_move',vision_name='left',sendTarget=True)
        self.edges.append(dict(source_guid='2',dest_guid='1',out_port=1))
        self.save()
        rl=self.render()
        self.assertIn('MM_Get_JPR',rl)
        self.assertNotIn('MoveAbsJ',rl)
        self.assertEqual(inspect(self.file)['points'][1]['ports'],{'1':[1]})

if __name__=='__main__':
    unittest.main()
