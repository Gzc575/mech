"""Loopback-only mmind.rpc.Json transport. Never impersonate a running workstation."""
from concurrent.futures import ThreadPoolExecutor
import json,threading,secrets
import grpc
from google.protobuf import descriptor_pb2,descriptor_pool,message_factory
schema=descriptor_pb2.FileDescriptorProto(name="gzc_io.proto",package="mmind.rpc",syntax="proto3")
for name,fields in [('Request',[('msg',9),('data',12)]),('Reply',[('msg',12)])]:
    message=schema.message_type.add(name=name)
    for num,(key,kind) in enumerate(fields,1):
        message.field.add(name=key,number=num,type=kind,label=1)
pool=descriptor_pool.DescriptorPool()
pool.Add(schema)
Request,Reply=[message_factory.GetMessageClass(pool.FindMessageTypeByName("mmind.rpc."+name)) for name in ('Request','Reply')]
method='/mmind.rpc.Json/call'
def invoke(channel,fn,**args):
    call=channel.unary_unary(method,request_serializer=Request.SerializeToString,response_deserializer=Reply.FromString)
    reply=call(Request(msg=json.dumps(dict(args,function=fn))),timeout=1.8)
    return json.loads(reply.msg) if reply.msg else None

class Bridge:
    def __init__(self,dispatch):
        self.dispatch=dispatch
        self.owner=secrets.token_hex(10)
        self.port=0
        self.hub_port=0;self.hub=None
        self.name=''
        self.guard=threading.Lock()
        self.server=grpc.server(ThreadPoolExecutor(max_workers=4),options=[('grpc.max_receive_message_length',65536)])
        handler=grpc.unary_unary_rpc_method_handler(self.call,request_deserializer=Request.FromString,response_serializer=Reply.SerializeToString)
        self.server.add_generic_rpc_handlers((grpc.method_handlers_generic_handler('mmind.rpc.Json',{'call':handler}),))
        self.port=self.server.add_insecure_port('127.0.0.1:0')
        self.server.start()
    def call(self,req,ctx):
        try:
            data=json.loads(req.msg)
            fn=data['function']
            if fn not in ('getDigitalIn','getDigitalOut','getDigitalIo','getPlcStatus','setDigitalOut','status'):
                raise NotImplementedError('Unsupported IO method')
            obj=self.dispatch(fn,data)
            return Reply(msg=json.dumps(obj,separators=(',',':'),ensure_ascii=False).encode())
        except PermissionError as e:ctx.abort(grpc.StatusCode.PERMISSION_DENIED,str(e))
        except NotImplementedError as e:ctx.abort(grpc.StatusCode.UNIMPLEMENTED,str(e))
        except (KeyError,TypeError) as e:ctx.abort(grpc.StatusCode.INVALID_ARGUMENT,str(e))
        except ValueError as e:ctx.abort(grpc.StatusCode.FAILED_PRECONDITION,str(e))
    def entries(self,channel,name):
        result=invoke(channel,'serviceStatuses',filter={'name':name})
        if not isinstance(result,list):raise ValueError('Hub 服务列表格式不匹配')
        return [a for a in result if a.get('name')==name]
    def own(self,items):
        return len(items)==1 and items[0].get('port')==self.port and (items[0].get('other_info') or {}).get('owner')==self.owner
    def register(self,port,name):
        import re
        if not re.fullmatch('gzc_io(?:_[a-zA-Z0-9]{1,18})?',name):raise ValueError('请使用 gzc_io 或 gzc_io_加字母数字的服务名')
        if not 1<=int(port)<=65535:raise ValueError('Hub 端口无效')
        with self.guard:
            if self.hub:raise ValueError('请先注销原服务')
            channel=grpc.insecure_channel('127.0.0.1:'+str(int(port)))
            try:
                if self.entries(channel,name):raise ValueError('服务名已占用，未覆盖')
                invoke(channel,'registerService',type='plc',name=name,port=self.port,other_info=dict(name=name,owner=self.owner,ip="127.0.0.1",plc_type='gzc_io'))
                if not self.own(self.entries(channel,name)):raise ValueError('Hub 未确认注册，注意核对服务列表')
                self.hub,self.name=channel,name;self.hub_port=int(port)
            except Exception:
                channel.close()
                raise
    def unregister(self):
        with self.guard:
            if self.hub:
                if self.own(self.entries(self.hub,self.name)):
                    invoke(self.hub,'unregisterService',name=self.name)
                    if self.own(self.entries(self.hub,self.name)):raise ValueError('Hub 尚未确认注销')
                self.hub.close()
                self.hub_port=0;self.hub=None;self.name=''
    def stop(self):
        try:self.unregister()
        finally:self.server.stop(.2)
