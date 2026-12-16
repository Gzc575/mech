import sys,json
from pathlib import Path
sys.path.insert(0,str(Path('runtime').resolve()))
from board_rpc import *
hub=grpc.server(ThreadPoolExecutor(max_workers=3))
registry={}
def mock(req,ctx):
    d=json.loads(req.msg)
    fn=d.pop('function')
    if fn=='registerService':registry[d['name']]=d
    elif fn=='unregisterService':registry.pop(d['name'])
    return Reply(msg=json.dumps(list(registry.values())).encode())
handler=grpc.unary_unary_rpc_method_handler(mock,request_deserializer=Request.FromString,response_serializer=Reply.SerializeToString)
hub.add_generic_rpc_handlers((grpc.method_handlers_generic_handler('mmind.rpc.Json',{'call':handler}),))
port=hub.add_insecure_port('127.0.0.1:0')
hub.start()
a,b=Bridge(None),Bridge(None)
try:
    a.register(port,'gzc_io')
    try:b.register(port,'gzc_io');assert False
    except ValueError:pass
    a.unregister()
    assert not registry
    b.register(port,'gzc_io')
    registry['gzc_io']['other_info']['owner']='other'
    b.unregister()
    assert registry
    print('PASS mock Hub register, collision rejection, unregister and owner isolation')
finally:a.stop();b.stop();hub.stop(0)
