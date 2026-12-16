"""Hardware-free checks for the IO worker and sampled RL transitions."""
import ast
import contextlib
import logging
import math
from pathlib import Path
import threading
import unittest
from types import SimpleNamespace
from unittest.mock import Mock

ROOT=Path(__file__).resolve().parents[1]
reader={"__name__":"reader"}
exec(compile((ROOT/"程序/rokae/read_io.py").read_text(encoding="utf-8-sig"),"read_io.py","exec"),reader)

def frame(seq=5):
    return [8401,seq,121212,2,1100,1,200,-50,400,1,0,0,0,1,1,2]

class Robot:
    def __init__(self):
        self.trace=frame()
        self.q=[0,math.pi/2,0,0,0,0]
    def jointPos(self,ec):
        ec["ec"]=0
        return self.q
    def readRegister(self,name,index,buf,ec):
        assert name=="GZCTrace" and index==0
        ec["ec"]=0
        buf.content=lambda:self.trace[:]

class FeedbackTests(unittest.TestCase):
    def setUp(self):
        self.robot=Robot()
        self.read=lambda:reader["Feedback"]().read(self.robot,SimpleNamespace(PyTypeVectorFloat=SimpleNamespace))
    def test_axes(self):
        self.assertAlmostEqual(self.read()["axes_deg"][1],90)
        self.assertEqual(self.read()["rl_trace"],frame())
    def test_bad_axes(self):
        for q in ([float("inf")]*6,[1]*7,[0]*5,[200]*6):
            self.robot.q=q
            self.assertNotIn("axes_deg",self.read())
            self.assertIn("rl_trace",self.read())
    def test_invalid_frames(self):
        for i,v in [(0,0),(1,0),(2,-1),(6,float("nan")),(9,2),(4,1099),(14,2),(15,9)]:
            self.robot.trace=frame()
            self.robot.trace[i]=v
            self.assertNotIn("rl_trace",self.read())
        self.robot.trace=[]
        self.assertNotIn("rl_trace",self.read())
    def test_no_old_pose(self):
        self.robot.trace[5]=0
        self.robot.trace[15]=1
        self.assertEqual(self.read()["rl_trace"][6:13],[0]*7)
    def test_optional_register(self):
        self.robot.readRegister=Mock(side_effect=RuntimeError())
        self.assertIn("axes_deg",self.read())
    def test_observed_timing_and_gap(self):
        code=(ROOT/"IoBoard/runtime/service.py").read_text(encoding="utf-8-sig")
        tree=ast.parse(code)
        func=next(x for x in tree.body if isinstance(x,ast.FunctionDef) and x.name=="capture")
        observed=[]
        state={}
        clock=SimpleNamespace(now=0.)
        clock.monotonic=lambda:clock.now
        def sleep(_):
            observed.append(state.get("rl_elapsed"))
            clock.now+=.534
        clock.sleep=sleep
        def stream(c):
            for seq in (999999,1,3,4,None,6):
                yield "robot",[],dict(rl_trace=frame(seq) if seq else None,axes_deg=[1]*6)
            scope["generation"]+=1
            yield "robot",[],{}
        scope=dict(time=clock,state=state,contextlib=contextlib,logging=Mock(),generation=1,source=stream,
            lock=threading.RLock(),home=ROOT,dataset=lambda *a:"test",load_rows=lambda *a:[],require=lambda ok,msg:self.assertTrue(ok,msg))
        exec(compile(ast.Module(body=[func],type_ignores=[]),"service.py","exec"),scope)
        scope["capture"]({"mode":2},1)
        self.assertEqual(observed,[None,.53,None,.53,None,None])
        self.assertEqual(state["axes_deg"],[1]*6)

if __name__=="__main__":unittest.main()
