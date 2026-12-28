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
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.folder=folder=Path(self.temp.name)
        for name in ('worker.py','face_source.py','stl_face_thickness.py'):
            shutil.copy(Path(__file__).with_name(name),folder)
        self.path=folder/'试件.stl'

    def start(self):
        self.proc=subprocess.Popen([sys.executable,'-I','-B','-u','worker.py'],
            cwd=self.folder,stdin=subprocess.PIPE,stdout=subprocess.PIPE,text=True)
        return self.proc

    def call(self,op,fail=False,**args):
        req=dict(op=op,path=str(self.path),scale=1,**args)
        self.proc.stdin.write(json.dumps(req)+'\n')
        self.proc.stdin.flush()
        data=json.loads(self.proc.stdout.readline())
        self.assertEqual('error' in data,fail,data)
        return data

    def model(self,faces):
        self.path.write_bytes(bytes(80)+struct.pack('<I',len(faces))+b''.join(
            struct.pack('<12fH',0,0,1,*f,0) for f in faces))

    def test_restart_and_restore(self):
        call,start,path,folder=self.call,self.start,self.path,self.folder
        original=bytes(80)+struct.pack('<I12fH',1,0,0,1,0,0,0,100,0,0,0,100,0,0)
        path.write_bytes(original)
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

    def test_reedit(self):
        call=self.call
        self.model([(x,0,0,x+10,0,0,x,10,0) for x in (0,20,40)])
        original=self.path.read_bytes()
        def heights():
            data=self.path.read_bytes()[84:]
            pts=[t[3:12] for t in struct.iter_unpack('<12fH',data)]
            return [round(max(p[2] for p in pts if x<=p[0]<=x+10),3) for x in (0,20,40)]
        with self.start():
            call('load')
            keys=[call('pick',origin=[x,1,50],direction=[0,0,-1],known=[])['key'] for x in (1,21,41)]
            call('preview',ids=keys,numbers=[1,2,3],amount=[2,4,6],reverse=False)
            call('apply')
            self.assertEqual(heights(),[2,4,6])
        with self.start():
            r=call('edit',key=call('load')['edit'])
            self.assertEqual(r['numbers'],[1,2,3])
            self.assertEqual(r['depths'],[2,4,6])
            call('preview',ids=r['keys'][::2],numbers=[1,3],amount=[3,6],reverse=False)
            call('apply')
            self.assertEqual(heights(),[3,0,6])
        with self.start():
            r=call('edit',key=call('load')['edit'])
            self.assertEqual(r['numbers'],[1,3])
            call('preview',ids=[],numbers=[],amount=[],reverse=False)
            call('apply')
            self.assertEqual(self.path.read_bytes(),original)

    def test_copy(self):
        self.model([(0,0,0,10,0,0,0,10,0)])
        dest=self.folder/'另存.stl'
        with self.start():
            self.call('load')
            k=self.call('pick',origin=[2,2,5],direction=[0,0,-1],known=[])['key']
            self.call('preview',ids=[k],numbers=[2],amount=[1],reverse=True)
            self.path=dest
            self.call('save')
            self.call('save',fail=True)
        with self.start():
            key=self.call('load')['edit']
            result=self.call('edit',key=key)
            self.assertEqual(result['numbers'],[2])
            self.assertTrue(result['reverse'])
            (self.folder/'GZC_STL_backup'/key/'groups.json').write_text('{}')
            self.call('load')
            self.call('edit',key=key,fail=True)

    def test_occlusion(self):
        self.model([(0,0,z,10,0,z,0,10,z) for z in (0,5)])
        box=dict(origin=[0,0,50],u=[1,0,0],v=[0,1,0],direction=[0,0,-1],size=[8,8])
        with self.start():
            self.call('load')
            self.assertEqual(self.call('box',**box)['keys'],[1])
            self.call('visible',hidden=[1])
            self.assertEqual(self.call('box',**box)['keys'],[0])
            self.call('visible',hidden=[1,0],fail=True)
            self.call('visible',hidden=[])
            self.assertEqual(self.call('box',**box)['keys'],[1])

    def test_smart(self):
        self.model([(0,0,0,1,0,0,0,1,0),(1,0,0,1,1,.01,0,1,0),(5,0,0,6,0,0,5,1,0)])
        ray=dict(origin=[.2,.2,5],direction=[0,0,-1],known=[])
        with self.start():
            self.call('load')
            self.assertEqual(self.call('pick',**ray)['triangles'],1)
            self.call('reset_regions',keep=[])
            key=self.call('pick',smart=True,**ray)
            self.assertEqual(key['triangles'],2)
            self.call('preview',ids=[key['key']],amount=[.1],reverse=False)


if __name__=='__main__':
    unittest.main()
