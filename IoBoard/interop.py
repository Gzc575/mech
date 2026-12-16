import json,os,urllib.request,grpc
from unified_service.caller import ServiceCaller
e=json.load(open(os.path.join(os.environ['LOCALAPPDATA'],'MECH-GZC-IO-12','test','endpoint.json')))
def post(op,**d):
    req=urllib.request.Request('http://127.0.0.1:%s/%s'%(e['port'],op),json.dumps(d).encode(),{'Authorization':'Bearer '+e['token'],'Content-Type':'application/json'})
    return json.load(urllib.request.build_opener(urllib.request.ProxyHandler({})).open(req,timeout=3))
s=post('snapshot')
assert s['config']['mode'] in (1,2) and s['ready']
c=ServiceCaller(address='127.0.0.1:'+str(s['rpc']))
def call(f,**d):return json.loads(c.call(f,d,timeout=2))
assert call('getPlcStatus')['read_only']
io=call('getDigitalIo')
assert io['digital_in']==call('getDigitalIn')['value']
assert io['digital_out']==call('getDigitalOut')['value']
print('PASS ServiceCaller read-only IO')
