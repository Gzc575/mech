import unittest
import sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'程序'))
from rokae_cabinet import compile_flow, export


def node(i,k,ports,**d):
    return dict(step=i,motion=k,service='A',skipped=False,parameters=d,
                ports={str(j):[p] for j,p in enumerate(ports)},motion_type=1)


class Cabinet(unittest.TestCase):
    def setUp(self):
        self.graph=dict(entry=1,constraints=[2,1,1],points=[
            node(1,'visual_look',[2]),node(2,'check_look',[3,5]),
            node(3,'visual_move',[4,5]),node(4,'counter',[3,5],count=2),
            node(5,'stop_execution',[])])
    def test_cached_program_without_project_directory(self):
        self.graph['digest']='test'
        for n in self.graph['points']:
            n['name']=str(n['step'])
        result=export(dict(graph=self.graph,jobs=[dict(name='A',job=7)],digest='test'))
        self.assertIn('MM_Start_Vis(7,0,3,axes)',result['source'])
        with self.assertRaisesRegex(ValueError,'变化'):
            export(dict(graph=self.graph,jobs=[],digest='changed'))

    def test_runtime(self):
        text,refs=compile_flow(self.graph,{'A':3})
        for value in ('MM_Start_Vis(3,0,3,axes)','MM_Get_VisData(3)','MM_CMD!=102',
                      'idx3>total3','MM_Pos_Num>50','total3+MM_Pos_Num>128',
                      'MM_Status==1002','SetDO(GzcGrip,true)','WaitUntil(GzcGripped',
                      'cnt4>2','holding==true &&','GOTO Failed;'):
            self.assertIn(value,text)
        self.assertLess(text.index('RETURN;'),text.index('MM_Init_Socket'))
        self.assertIn('GzcRef3',refs)
        self.assertNotIn('MM_Start_Viz',text)
    def test_group_review_guard(self):
        check=self.graph['points'][1]
        check['ports']['3']=[5]
        self.graph['points'].append(dict(node(6,'reset_task',[]),reset=[],outer_reset=[48]))
        text,_=compile_flow(self.graph,{'A':3})
        self.assertIn('GZC_OFFLINE_ONLY',text)
        self.assertIn('重置外层 48',text)
        self.assertIn('RETURN;',text.split('GZC_OFFLINE_ONLY')[1].split('holding=false;')[0])
        check['ports']['3']=[4]
        with self.assertRaises(ValueError):compile_flow(self.graph,{'A':3})

    def test_reject(self):
        with self.assertRaises(ValueError):compile_flow(self.graph,{})
        self.graph['points'][0]['ports']['0'].append(3)
        with self.assertRaises(ValueError):compile_flow(self.graph,{'A':1})
    def test_io(self):
        self.graph['points'].append(node(6,'set_do',[],digital_list=[dict(port=7,value=False)]))
        text,refs=compile_flow(self.graph,{'A':2})
        self.assertIn('SetDO(GzcDO7,false);',text)
        self.assertIn('GzcDO7',refs)


if __name__=='__main__':unittest.main()
