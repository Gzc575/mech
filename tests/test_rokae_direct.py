"""Offline test, no controller connection or PLC required."""
import sys
from pathlib import Path
from unittest.mock import patch
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]/'程序'))
import direct_io
import rokae_direct
from rokae.read_io import sample

class Fake:
    def getDI(self, board, port, ec):
        ec['ec'] = 0 if board == 2 else 256
        return port == 8

    def getDO(self, board, port, ec):
        ec['ec'] = 0
        return port == 11

class TestDirect(unittest.TestCase):
    def test_worker(self):
        def factory(data, stack):
            model,b,s,n = rokae_direct.rokae_conf(data)
            return lambda: [('机器人', k, [], arr) for k,arr in zip(('DI','DO'),sample(Fake(),b,s,n))]
        worker = direct_io.DirectWorker()
        frames = []
        worker.emit = lambda kind,*args,**data: frames.append((kind,data))
        with patch.object(rokae_direct,'rokae',factory):
            cfg = dict(action='connect_direct',device='rokae',host='127.0.0.1',model=0,board=2,first=8,amount=4)
            with self.assertRaises(ConnectionError):
                worker.command(dict(cfg, board=9))
            self.assertIsNone(worker.adapter)
            worker.command(cfg)
            self.assertEqual(frames[-1][0], 'connected')
            self.assertEqual(worker.panel_snapshot(),dict(mode='珞石 xCore · 只读',port_space='plc',di=1,do=8,di_length=4,do_length=4))
            for command in [dict(action='manual_enable',enabled=True),dict(action='manual_toggle',port=0)]:
                with self.assertRaisesRegex(ValueError,'仅支持读回'):
                    worker.command(command)
            worker.command(dict(action='disconnect'))
            self.assertIsNone(worker.adapter)

if __name__=='__main__':
    unittest.main()
