"""Run with the GZC geometry runtime. All models and writes stay in a temp folder."""
import json
import shutil
import struct
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


class History(unittest.TestCase):
    def test_restart_and_restore(self):
        with tempfile.TemporaryDirectory() as d:
            folder=Path(d)
            for name in ('worker.py','face_source.py','stl_face_thickness.py'):
                shutil.copy(Path(__file__).with_name(name),folder)
            path=folder/'试件.stl'
            original=bytes(80)+struct.pack('<I12fH',1,0,0,1,0,0,0,100,0,0,0,100,0,0)
            path.write_bytes(original)

            def call(op,fail=False,**args):
                req=dict(op=op,path=str(path),scale=1,**args)
                proc.stdin.write(json.dumps(req)+'\n')
                proc.stdin.flush()
                data=json.loads(proc.stdout.readline())
                self.assertEqual('error' in data,fail,data)
                return data

            def start():
                return subprocess.Popen([sys.executable,'-I','-B','-u','worker.py'],
                    cwd=folder,stdin=subprocess.PIPE,stdout=subprocess.PIPE,text=True)

            with start() as proc:
                call('load')
                self.assertFalse(call('history')['keys'])
                key=call('pick',origin=[20,20,50],direction=[0,0,-1],known=[])['key']
                call('preview',ids=[key],amount=[2],reverse=False)
                call('apply')
                changed=path.read_bytes()
                self.assertNotEqual(original,changed)
            with start() as proc:
                call('load')
                h=call('history')
                self.assertEqual(h['undo'],0)
                k=h['keys'][0]
                call('restore',key=k,fail=True)
                call('inspect',key='../',fail=True)
                call('inspect',key=k)
                self.assertEqual(path.read_bytes(),changed)
                path.write_bytes(original)
                call('restore',key=k,fail=True)
                path.write_bytes(changed)
                call('restore',key=k)
                self.assertEqual(path.read_bytes(),original)
                call('load')
                h=call('history')
                self.assertEqual(h['kinds'],['恢复前','加厚前'])
                call('inspect',key=h['keys'][0])
                call('restore',key=h['keys'][0])
                self.assertEqual(path.read_bytes(),changed)
                call('load')
                root=folder/'GZC_STL_backup'
                (root/k/(path.name+'.bak')).write_bytes(changed)
                call('inspect',key=k,fail=True)
                legacy=root/'20260101_000000_1234abcd'
                legacy.mkdir()
                (legacy/(path.name+'.bak')).write_bytes(original)
                self.assertEqual(call('history')['kinds'][-1],'旧版')
                call('inspect',key=legacy.name)
                call('restore',key=legacy.name)
                self.assertEqual(path.read_bytes(),original)


if __name__=='__main__':
    unittest.main()
