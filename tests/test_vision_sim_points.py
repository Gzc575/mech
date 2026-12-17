"""Regression tests for the offline Vision output reader, with no camera or Viz calls."""
import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'程序'))
from vision_sim_points import main

class VisionTest(unittest.TestCase):
    def setUp(self):
        tmp=tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root=Path(tmp.name)
        self.viz=self.root/'Scene'
        self.viz.mkdir()
        (self.root/'Left').mkdir()
        (self.root/'.msoln').write_text(json.dumps(dict(viz_project='Scene',vis_projects={'Left':1})))
        self.log=self.root/'vision.log'
        self.job='2026-12-17T09:42:11.475[I] 工程(Left)开始执行。'
        self.start='Project is loaded in '+str(self.root/'Left')+'.'
        self.pose=[-.69,1.2,.475,1,0,0,0]
    def output(self,p):
        return '2026-12-17T09:42:11.480[I] 输出 (1) : QJsonObject('+json.dumps(dict(poses=[p],offsets=[[0,0,.05,1,0,0,0]]))+')'
    def read(self,*rows):
        self.log.write_text('\n'.join(rows),encoding='utf8')
        return main(self.viz,self.log)['jobs']
    def test_raw(self):
        row=self.read(self.start,self.job,self.output(self.pose))[0]
        self.assertEqual(row['poses'],[self.pose])
        self.assertEqual(row['job'],1)
    def test_other_solution(self):
        with self.assertRaises(ValueError):
            self.read('Project is loaded in '+str(self.root/'Other'/'Left')+'.',self.job,self.output(self.pose))
    def test_no_reuse(self):
        with self.assertRaises(ValueError):
            self.read(self.start,self.job,self.output(self.pose),self.job)
    def test_failed_output_not_snapshot(self):
        error='[E] [ Left ] 输出_1: 输入长度不匹配'
        for rows in ((self.output(self.pose),error),(error,self.output(self.pose))):
            with self.assertRaises(ValueError):
                self.read(self.start,self.job,*rows)
    def test_invalid(self):
        for p in [[1]*7,[1]*6,[float('nan'),1,2,1,0,0,0]]:
            with self.assertRaises(ValueError): self.read(self.start,self.job,self.output(p))

if __name__=='__main__':unittest.main()
