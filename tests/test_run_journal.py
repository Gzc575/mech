"""In-memory exchange only; no network or devices."""
import contextlib
import io
import json
import sys
import unittest
from pathlib import Path
from unittest.mock import Mock

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'程序'))
from rl_session import Vision


class Journal(unittest.TestCase):
    def setUp(self):
        self.v=Vision(dict(ip="192.0.2.1",timeout=2,port=50000,jobs=[dict(name="A",job=1)],job={"1":7}))
        self.v.sock=Mock()
        self.v.axes=[0]*6
        self.v.journal_enabled=True
        self.output=io.StringIO()

    def events(self):
        return [json.loads(line) for line in self.output.getvalue().splitlines()]

    def test_no_points(self):
        self.v.stream=io.BytesIO(b"101,1102\r102,1002\r")
        with contextlib.redirect_stdout(self.output):
            self.v.trigger("A")
            self.assertEqual(self.v.read("A"),[])
        events=self.events()
        self.assertEqual(len(events),5)
        self.assertTrue(all(e["source"]=="Vision" and e["reference"]=="7 · 本机批次 1" for e in events))
        self.assertEqual(events[-1]["kind"],"无点")
        self.assertEqual(self.v.sock.sendall.call_count,2)

    def test_viz_batches(self):
        self.v.stream=io.BytesIO(b"201,2103\r205,2100,1,1,1,1000,0,0,180,0,0,0,0\r")
        with contextlib.redirect_stdout(self.output):
            self.v.start_viz()
            self.v.plan(dict(plans={0:dict(sent=[12],pick=1)},branch=None),0,True)
        self.assertEqual(self.events()[-1]["kind"],"规划路径完整")
        self.assertTrue(all(e["source"]=="Viz" for e in self.events()))

    def test_timeout_no_retry(self):
        self.v.stream=Mock()
        self.v.stream.read.side_effect=TimeoutError("expired")
        with contextlib.redirect_stdout(self.output),self.assertRaises(TimeoutError):
            self.v.trigger("A")
        self.assertEqual(self.events()[-1]["kind"],"通信异常")
        self.v.sock.sendall.assert_called_once()

    def test_off_by_default(self):
        self.v.journal_enabled=False
        self.v.stream=io.BytesIO(b"101,1102\r")
        with contextlib.redirect_stdout(self.output):
            self.v.trigger("A")
        self.assertEqual(self.events(),[])


if __name__=="__main__":
    unittest.main()
