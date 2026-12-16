import json,os,urllib.request,grpc
from unified_service.caller import ServiceCaller
e=json.load(open(os.path.join(os.environ['LOCALAPPDATA'],'MECH-GZC-IO-12','test','endpoint.json')))
def post(op,**d):
    req=urllib.request.Request('http://127.0.0.1:%s/%s'%(e['port'],op),json.dumps(d).encode(),{'Authorization':'Bearer '+e['token'],'Content-Type':'application/json'})
    return json.load(urllib.request.build_opener(urllib.request.ProxyHandler({})).open(req,timeout=3))
s=post('snapshot')
assert s['config']['mode']==0 and s['ready']
c=ServiceCaller(address='127.0.0.1:'+str(s['rpc']))
def call(f,**d):return json.loads(c.call(f,d,timeout=2))
assert call('getPlcStatus')['simulated']
rows=s['rows']
rows[4]['point']=127
rows[0]['point']=255
post('save',rows=rows,key=s['key'],rev=s['rev'])
for v in (0,1,0):
    assert call('setDigitalOut',port=127,value=v)['simulated']
    io=call('getDigitalIo')
    assert io['digital_out'][1]==v<<63 and len(io['digital_in'])==4
    assert call('getDigitalOut')['value'][1]==v<<63 and len(call('getDigitalIn')['value'])==4
try:call('setDigitalOut',port=511,value=1);assert False
except grpc.RpcError as err:assert err.code()==grpc.StatusCode.FAILED_PRECONDITION
print('PASS Mech-Mind ServiceCaller DI255 DO127 read/write, unmapped rejected')
