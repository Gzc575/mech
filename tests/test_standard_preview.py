import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'程序'))
from standard_preview import inspect_project, read_replies


class StandardPreview(unittest.TestCase):
    def test_tools_and_labels(self):
        result = read_replies('102,1100,1,1,0,200,1,2,3,4,5,21,7', 'vision', 'tcp')
        self.assertEqual(result['points'][0]['Values'],'200 / 1 / 2 / 3 / 4 / 5')
        self.assertEqual(result['points'][0]['Label'],21)
        self.assertEqual(result['points'][0]['Tool'],7)
        self.assertFalse(read_replies('102,1002','vision','tcp')['points'])

    def test_path_is_a_literal_record(self):
        result = read_replies('205,2100,0,1,0,1,2,3,4,5,6,7,8\n'
                              '205,2100,1,1,1,2,3,4,5,6,7,8,9','viz','joint')
        self.assertEqual(result['segments'],2)
        self.assertEqual(result['points'][1]['Segment'],2)
        self.assertEqual(result['points'][1]['Kind'],'关节角')

    def test_refuse_incomplete_or_wrong_source(self):
        for sample in ('102,1101','102,1100,0,1,0,1,1,1,1,1,1,1,1',
                       '205,2100,1,1,0,1,1,1,1,1,1,1,1',
                       '102,1100,1,1,0,NaN,1,1,1,1,1,1,1',
                       '102,1002\n102,1002'):
            with self.assertRaises(ValueError):
                read_replies(sample,'vision','tcp')

    def test_graph_keeps_loop_and_output_step(self):
        graph = dict(robots=[dict(robot_type='YASKAWA_GP12')],
                     mission=dict(entry=dict(guid='entry'),
                     tasks=[dict(guid='1',taskID=1,type='branch_by_msg'),
                            dict(guid='2',taskID=2,type='set_do')],
                     transitions=[dict(source_guid='entry',dest_guid='1',out_port=0),
                                  dict(source_guid='1',dest_guid='2',out_port=0),
                                  dict(source_guid='2',dest_guid='1',out_port=0)]))
        with tempfile.TemporaryDirectory() as folder:
            file=Path(folder)/'project.viz'
            file.write_text(json.dumps(graph),'utf8')
            result=inspect_project(file,False)
        self.assertEqual(result['nodes'][1]['Links'],'0 → 1')
        self.assertEqual(result['nodes'][1]['Kind'],'set_do')
        self.assertFalse(result['export']['allowed'])


if __name__=='__main__':
    unittest.main()
