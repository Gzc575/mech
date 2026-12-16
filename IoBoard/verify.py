import sys,os,json,threading,time,subprocess,http.server,http.client,contextlib,socket,struct,tempfile
from pathlib import Path
sys.path.insert(0,str(Path('runtime').resolve()))
sys.argv.append('--test')
import service as s
from snap7.server import Server
from snap7.type import SrvArea
s7=Server()
s7.register_area(SrvArea.DB,124,bytearray([5,0,128,1]))
s7.register_area(SrvArea.DB,125,bytearray([10,1,2,3]))
s7.start_to('127.0.0.1',18102)
try:
    from snap7.client import Client
    conn=Client.connect
    Client.connect=lambda self,a,r,sl:conn(self,a,r,sl,18102)
    with contextlib.ExitStack() as st:
        values=s.s7(dict(di=124,do=125,slot=1,rack=0,start=0,length=32,plc='127.0.0.1'),st)()
        assert values[0][3][:3]==[1,0,1] and values[1][3][1]
    print('PASS Siemens S7 loopback')
finally:s7.stop()
u=socket.socket(socket.AF_INET,socket.SOCK_DGRAM);u.bind(('127.0.0.1',10040));u.settimeout(2)
def respond():
    for i in range(16):
        data,addr=u.recvfrom(64)
        assert data[24:26]==b'\x78\x00' and data[29]==14
        reply=bytearray(data);reply[6]=1;reply[10]=1;reply[24:]=bytes([142])+bytes(7)+bytes([5])
        u.sendto(reply,addr)
threading.Thread(target=respond,daemon=True).start()
with contextlib.ExitStack() as st:
    y=s.robot(dict(robot='127.0.0.1'),st)()
    assert y[0][3][:4]==[True,False,True,False] and y[1][3][-8]
u.close()
print('PASS Yaskawa HSES simulated UDP')
from unittest.mock import patch,MagicMock
with patch('pycomm3.LogixDriver') as d,contextlib.ExitStack() as st:
    a=d.return_value
    a.tags={'A':dict(dimensions=[2,0,0],data_type='DWORD'),'B':dict(dimensions=[2],data_type='DINT')}
    a.read.side_effect=[MagicMock(error=None,value=[True]*64),MagicMock(error=None,value=[1,-1])]
    val=s.ab(dict(di='A',do='B',slot=0,plc='127.0.0.1'),st)()
    assert val[0][3][63] and val[1][3][63] and not val[1][3][1]
    assert not a.write.called
print('PASS AB mock arrays')
class Mock(http.server.BaseHTTPRequestHandler):
    stale=False
    def log_message(self,*args):pass
    def do_GET(self):
        if self.path=='/api/config':
            x=dict(ok=True,config=dict(ip='127.0.0.1',plc_type='ab',ab=dict(di_tag="Mmind_DI",do_tag="Mmind_DO"),io_heartbeat=dict(enabled=True,di_point=1,do_point=1)))
        else:
            assert self.path=='/api/service/status'
            x=dict(ok=True,status=dict(connected=True,cache_age_ms=9000 if self.stale else 18),digital_in_bits=[i in (0,63,64,127,255) for i in range(256)],digital_out_bits=[False]*256)
        self.send_response(200);self.end_headers();self.wfile.write(json.dumps(x).encode())
srv=http.server.ThreadingHTTPServer(('127.0.0.1',0),Mock)
threading.Thread(target=srv.serve_forever,daemon=True).start()
with tempfile.TemporaryDirectory(dir='.') as tmp:
    path=Path(tmp)/'MECH-GZC-IO-12/test/endpoint.json'
    proc=subprocess.Popen([sys.executable,'-B','runtime/service.py','--test'],env=dict(os.environ,LOCALAPPDATA=str(Path(tmp).resolve())))
    try:
        for _ in range(50):
            if path.exists():break
            time.sleep(.1)
        ep=json.loads(path.read_text())
        def api(url,arg={},auth=True):
            c=http.client.HTTPConnection('127.0.0.1',ep['port'],timeout=2)
            c.request("POST","/"+url,json.dumps(arg),{'Authorization':'Bearer '+ep['token']} if auth else {})
            r=c.getresponse()
            if not auth:assert r.status==403;return
            return json.loads(r.read())
        api('snapshot',auth=False)
        cfg=dict(mode=1,port=srv.server_port,plc='')
        api('connect',dict(config=cfg));time.sleep(.65)
        x=api('snapshot')
        assert x['ready'] and len(x['rows'])==512 and x['rows'][1]['reserved']
        for i,row in enumerate(x['rows']):row['point']=row['bit'] if not row['reserved'] else -1
        x['rows'][0]['name']='test'
        x['rows'][2]['point']=0;assert not api('save',x)['ok']
        x['rows'][2]['point']=2;assert api('save',x)['ok']
        assert api('getDigitalIo')['digital_in']==[2**63+1,2**63+1,0,2**63]
        print('PASS StationRobot HTTP mock, 512 bits, reservations, duplicates, 64-bit, auth')
        import board_rpc as b
        with b.grpc.insecure_channel('127.0.0.1:'+str(x['rpc'])) as channel:
            try:b.invoke(channel,'setDigitalOut',port=0,value=1);assert False
            except b.grpc.RpcError as err:assert err.code()==b.grpc.StatusCode.PERMISSION_DENIED
        print('PASS station mode RPC denied output')
        assert not api('demo_group',dict(key=x['key'],rev=x['rev'],ports=[0],value=1))['ok']
        Mock.stale=True;time.sleep(.7)
        assert not api('getDigitalIo')['ok'] and api('snapshot')['rows'][0]['value'] is None
        Mock.stale=False;api('connect',dict(config=dict(mode=0)));time.sleep(.5)
        assert api('snapshot')['rows'][0]['name']!='test'
        api('disconnect');api('connect',dict(config=cfg));time.sleep(.5)
        assert api('snapshot')['rows'][0]['name']=='test'
        print('PASS stale rejection, station separation and restore')
        api('disconnect')
        api('connect',dict(config=dict(mode=0,di='Custom_DI',do='Test_Out')));time.sleep(.6)
        q=api('snapshot')
        assert q['rows'][0]['addr']=='Custom_DI[0]' and q['rows'][4]['addr']=='Test_Out[0]'
        q['rows'][4]['point']=4
        q['rows'][6]['point']=6
        q=api('save',q)
        def batch(ports,value):
            return api('demo_group',dict(key=q['key'],rev=q['rev'],ports=ports,value=value))
        assert batch([4,6],1)['ok']
        assert not batch([4,99],0)['ok']
        assert api('getDigitalIo')['digital_out'][0]==80
        assert batch([4,6],0)['ok'] and api('getDigitalIo')['digital_out'][0]==0
        print('PASS mock group write, no partial on invalid point, station denied')
        assert not api('register',dict(port=0,name='gzc_io'))['ok']
        print('PASS custom demo tags, no mock publish')
        api('stop');proc.wait(3)
    finally:
        if proc.poll() is None:proc.terminate();proc.wait()
srv.shutdown()
