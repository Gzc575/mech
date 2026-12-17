"""Explicit robot power/speed controls, separate from Viz simulation and PLC IO.

Connecting and polling only read. Program execution requires an explicit command.
Native adapters are protocol-specific; an unknown controller never inherits another
vendor's command mapping. Integration tests use local simulators only.
"""
import json,math,socket,struct,sys,time,uuid,urllib.request,urllib.parse,http.cookiejar
from xml.etree import ElementTree as ET
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
import yaskawa_override
from denso_program_online import DensoRc8
from rokae_xcore import RokaeXCore
from ur_program_online import UrDashboard

OPS=('servo','manual_speed','auto_override')
def no(reason):return dict(supported=False,reason=reason)
def number(value,low,high):
 if isinstance(value,bool):raise ValueError('速度必须是数值。')
 value=float(value)
 if not math.isfinite(value) or not low<=value<=high:raise ValueError('速度必须在 %s～%s 之间。'%(low,high))
 return value
def host(value):
 value=str(value).strip()
 if not value or any(c in value for c in '/\\:@\r\n\t '):raise ValueError('请填写机器人 IP 或主机名，不要填写 URL。')
 return value
def url(value):
 p=urllib.parse.urlsplit(str(value).strip())
 if p.scheme not in ('http','https') or not p.hostname or p.username or p.password or p.query or p.fragment:raise ValueError('服务地址须为 http(s) URL；账号密码请单独填写。')
 return str(value).rstrip('/')

class YaskawaHses:
 name='安川高速以太网';brand='YASKAWA'
 def __init__(self,p):
  port=number(p.get('port',10040),1,65535)
  if port!=int(port):raise ValueError('UDP 端口必须为整数。')
  self.address=(host(p.get('host','')),int(port))
  self.program_file_port=yaskawa_override.integer(p.get('program_file_port',10041),1,65535,'作业传输端口')
  self.override_route=yaskawa_override.route_profile(p.get('override_route'),self.address[0]);self.override_audit=None
  self.sock=socket.socket(socket.AF_INET,socket.SOCK_DGRAM);self.sock.settimeout(2);self.sock.connect(self.address);self.request_id=0
  self.capabilities=dict(servo=dict(supported=True),manual_speed=no('已核对的标准以太网命令集没有示教器档位写入接口，需控制柜扩展接口。'),auto_override=no('标准命令可读取原生倍率值；写入需按控制柜外部倍率配置接入。'))
  if self.override_route:self.capabilities['auto_override']=no('通道配置已载入；请先点击“核对倍率通道”，只读取控制柜配置。')
 def exchange(self,command,instance=1,attribute=0,service=1,payload=b''):
  self.request_id=(self.request_id+1)%256
  header=b'YERC'+struct.pack('<HHBBBBI8sHHBBH',32,len(payload),3,1,0,self.request_id,0,b'99999999',command,instance,attribute,service,0)
  self.sock.send(header+payload);reply=self.sock.recv(65535)
  if len(reply)<32 or reply[:4]!=b'YERC' or struct.unpack_from('<H',reply,4)[0]!=32 or reply[9]!=1 or reply[10]!=1 or reply[11]!=self.request_id or reply[24]!=(service|0x80):raise ValueError('机器人应答身份或协议不匹配。')
  size=struct.unpack_from('<H',reply,6)[0]
  if len(reply)!=32+size:raise ValueError('机器人应答长度错误。')
  if reply[25]:raise RuntimeError('控制器拒绝请求：状态 0x%02X，附加码 0x%04X。'%(reply[25],struct.unpack_from('<H',reply,28)[0]))
  return reply[32:]
 def state(self):
  raw=self.exchange(0x72)
  if len(raw)!=8:raise ValueError('安川状态长度错误。')
  a,b=struct.unpack('<II',raw)
  result=dict(identity='YASKAWA@%s:%s'%self.address,brand=self.brand,controller='YRC 高速以太网',servo=bool(b&64),
   mode='TEACH' if a&32 else 'PLAY' if a&64 else 'UNKNOWN',remote=bool(a&128),running=bool(a&8),alarm=bool(b&16),error=bool(b&32),
   manual_speed=None,auto_override=None,raw_status=[a,b])
  if self.override_route:
   network=self.read_byte(self.override_route['network_group']);gp=self.read_byte(self.override_route['input_group'])
   verified=bool(self.override_audit and self.override_audit['verified']);consistent=network==gp
   result['override_channel']=dict(network_value=network,input_value=gp,verified=verified,consistent=consistent,disconnect_policy='hold_last',physical_effect_verified=False)
   result['override_readback_kind']='external_input'
   if verified and consistent and 1<=gp<=255:result['auto_override']=gp
   if self.override_audit and self.override_audit.get('can_initialize') and consistent and 1<=gp<=255:result['override_initialize']=gp
  return result
 def read_byte(self,instance):
  raw=self.exchange(0x78,instance,1,0x0e)
  if len(raw)!=1:raise ValueError('安川 IO 字节读回长度错误。')
  return raw[0]
 def verify_override(self):
  self.override_audit=None
  self.capabilities['auto_override']=no('倍率通道尚未核对通过。')
  self.capabilities['override_initialize']=no('初始化通道尚未核对通过。')
  if not self.override_route:raise ValueError('请先载入本站已审阅的倍率通道配置并重新连接。')
  r=self.override_route
  prm=yaskawa_override.download(self.address[0],r['file_port'],'ALL.PRM')
  cio=yaskawa_override.download(self.address[0],r['file_port'],'CIOPRG.LST')
  self.override_audit=yaskawa_override.audit(r,prm,cio)
  if self.override_audit['verified']:
   self.capabilities['auto_override']=dict(supported=True,kind='percent',minimum=1,maximum=255,step=1,readback_kind='external_input',physical_effect_verified=False)
  else:self.capabilities['auto_override']=no('；'.join(self.override_audit['issues']))
  if self.override_audit.get('can_initialize'):
   self.capabilities['override_initialize']=dict(supported=True,kind='percent',minimum=1,maximum=255,step=1,required_mode='TEACH',readback_kind='external_input')
  return self.override_audit
 def apply(self,op,value):
  if op in ('auto_override','override_initialize'):
   allowed=self.override_audit and (self.override_audit['verified'] if op=='auto_override' else self.override_audit.get('can_initialize'))
   if not self.override_route or not allowed:raise ValueError('倍率通道尚未核对通过。')
   value=yaskawa_override.integer(value,1,255,'实际倍率')
   r=self.override_route
   if self.read_byte(r['network_group'])!=self.read_byte(r['input_group']):raise ValueError('网络字节与通用输入组读回不一致，未发送倍率。')
   self.exchange(0x78,r['network_group'],1,0x10,bytes([value]))
  elif op=='servo':self.exchange(0x83,2,1,0x10,struct.pack('<I',1 if value else 2))
  else:raise ValueError(self.capabilities[op]['reason'])
 def close(self):
  reader=getattr(self,'teach_read_session',None)
  try:
   if reader is not None:reader.close()
  finally:self.sock.close()

class NoRedirect(urllib.request.HTTPRedirectHandler):
 def redirect_request(self,*args,**kwargs):raise ValueError('控制器请求发生重定向，请填写设备的最终服务地址。')

class HttpSession:
 def __init__(self,p):
  self.base=url(p.get('url',''));self.password=str(p.get('password',''))
  password=urllib.request.HTTPPasswordMgrWithDefaultRealm();password.add_password(None,self.base,str(p.get('username','')),self.password)
  self.opener=urllib.request.build_opener(urllib.request.ProxyHandler({}),NoRedirect(),urllib.request.HTTPDigestAuthHandler(password),urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
 def request(self,path,body=None,json_body=False,timeout=2):
  headers={'Accept':'application/json' if json_body else 'application/xhtml+xml','Cache-Control':'no-cache'}
  if body is not None:
   data=json.dumps(body,ensure_ascii=True).encode() if json_body else urllib.parse.urlencode(body).encode()
   headers['Content-Type']='application/json' if json_body else 'application/x-www-form-urlencoded'
  else:data=None
  with self.opener.open(urllib.request.Request(self.base+path,data=data,headers=headers),timeout=timeout) as response:return response.read(1024*1024)
 def close(self):pass

class AbbRws(HttpSession):
 name='ABB RWS 1.x';brand='ABB'
 def __init__(self,p):
  super().__init__(p)
  self.capabilities=dict(servo=dict(supported=True),manual_speed=no('此 RWS 接口不提供示教器手动速度档位写入。'),auto_override=dict(supported=True,kind='percent',minimum=0,maximum=100,required_mode='AUTO'))
 def value(self,path,key):
  root=ET.fromstring(self.request(path))
  values=[x.text for x in root.iter() if key in x.attrib.get('class','').split()]
  if len(values)!=1:raise ValueError('ABB 返回的 %s 不明确；请检查 RWS 版本及账号权限。'%key)
  return values[0]
 def state(self):
  state=self.value('/rw/panel/ctrlstate','ctrlstate');mode=self.value('/rw/panel/opmode','opmode')
  ratio=number(self.value('/rw/panel/speedratio','speedratio'),0,100)
  return dict(identity='ABB@'+self.base,brand=self.brand,controller='ABB RWS 1.x',servo=True if state=='motoron' else False if state=='motoroff' else None,
   mode=mode,remote=None,running=None,alarm=state in ('emergencystop','guardstop','sysfail'),error=state=='sysfail',manual_speed=None,auto_override=ratio,controller_state=state)
 def create_program_folder(self,name):
  data=urllib.parse.urlencode({'fs-action':'create','fs-newname':name}).encode()
  request=urllib.request.Request(self.base+'/fileservice/$home/',data=data)
  with self.opener.open(request,timeout=5) as response:
   if response.status!=201:raise ValueError('控制器没有确认创建新的上传目录。')
 def put_file(self,path,data):
  request=urllib.request.Request(self.base+path,data=data,method='PUT',
                                 headers={'Content-Type':'application/octet-stream'})
  with self.opener.open(request,timeout=15) as response:
   if response.status not in (200,201):raise ValueError('控制器未确认收到程序文件。')
 def apply(self,op,value):
  if op=='servo':self.request('/rw/panel/ctrlstate?action=setctrlstate',{'ctrl-state':'motoron' if value else 'motoroff'})
  elif op=='auto_override':self.request('/rw/panel/speedratio?action=setspeedratio',{'speed-ratio':str(int(value))})
  else:raise ValueError(self.capabilities[op]['reason'])

class Gateway(HttpSession):
 name='通用机器人控制服务';brand=''
 def __init__(self,p):
  super().__init__(p);doc=json.loads(self.request('/capabilities',json_body=True))
  if doc.get('protocol')!='gzc.robot-control.v1':raise ValueError('服务没有声明 gzc.robot-control.v1，不能按通用控制协议调用。')
  self.identity=str(doc.get('identity',''));self.brand=str(doc.get('brand',''));self.controller=str(doc.get('controller',''))
  if not self.identity or not self.brand or not self.controller:raise ValueError('服务没有返回明确的设备身份。')
  expected=str(p.get('expected_brand','')).strip()
  if expected and expected.casefold()!=self.brand.casefold():raise ValueError('服务品牌与连接配置不一致。')
  self.capabilities={}
  for op in OPS:
   cap=doc.get('capabilities',{}).get(op,no('此服务尚未接入该功能。'))
   if cap.get('supported') is True:
    if op=='manual_speed':
     if cap.get('kind')=='levels':
      if not cap.get('levels'):raise ValueError('示教档位须返回原生选项。')
      values=[x.get('value') for x in cap['levels']]
      if any(not isinstance(x,str) or not x for x in values) or len(set(values))!=len(values):raise ValueError('示教档位编码无效。')
     elif cap.get('kind')=='numeric':
      number(cap.get('minimum'),0,float('inf'));number(cap.get('maximum'),cap['minimum'],float('inf'))
      if number(cap.get('step',1),0,float('inf'))<=0 or not isinstance(cap.get('unit'),str) or not cap['unit'].strip():raise ValueError('示教速度需明确控制器原生单位及步长。')
     else:raise ValueError('示教速度应明确为控制器原生档位或原生单位数值。')
    if op=='auto_override':
     if cap.get('kind')!='percent':raise ValueError('自动倍率须使用百分比语义，不能将其他速度单位混用。')
     number(cap.get('minimum'),0,float('inf'));number(cap.get('maximum'),cap['minimum'],float('inf'))
     if number(cap.get('step',1),0,float('inf'))<=0:raise ValueError('服务的倍率步长无效。')
   self.capabilities[op]=cap
 def state(self):
  result=json.loads(self.request('/state',json_body=True))
  if result.get('identity')!=self.identity:raise ValueError('服务连接的机器人已变化，请重新连接。')
  try:number(result.get('age_ms'),0,2000)
  except (TypeError,ValueError):raise ValueError('服务的设备状态已过期，或没有提供数据年龄 age_ms。')
  if result.get('servo') is not None and type(result['servo']) is not bool:raise ValueError('伺服状态格式错误。')
  for key in ('alarm','error','running','remote'):
   if result.get(key) is not None and type(result[key]) is not bool:raise ValueError('服务返回的 %s 状态格式错误。'%key)
  if result.get('manual_speed') is not None:
   if self.capabilities.get('manual_speed',{}).get('kind')=='numeric':result['manual_speed']=number(result['manual_speed'],0,float('inf'))
   elif not isinstance(result['manual_speed'],str):raise ValueError('示教档位读回应使用控制柜的原生编码。')
  if result.get('auto_override') is not None:result['auto_override']=number(result['auto_override'],0,float('inf'))
  result.update(brand=self.brand,controller=self.controller)
  return result
 def apply(self,op,value):
  command_id=str(uuid.uuid4())
  result=json.loads(self.request('/commands',dict(protocol='gzc.robot-control.v1',identity=self.identity,command_id=command_id,operation=op,value=value),True))
  if result.get('identity')!=self.identity or result.get('command_id')!=command_id or result.get('accepted') is not True:raise ValueError('控制请求未被对应机器人接受：'+str(result.get('reason','应答身份不匹配'))[:200])

def connect_ur(p):
 port=number(p.get('port',29999),1,65535)
 if port!=int(port):raise ValueError('TCP 端口须为整数。')
 return UrDashboard((host(p.get('host','')),int(port)),str(p.get('username','')))

def connect_denso(p):
 port=number(p.get('port',5007),1,65535)
 if port!=int(port):raise ValueError('TCP 端口须为整数。')
 return DensoRc8((host(p.get('host','')),int(port)))

def connect_rokae(p):
 port=p.get('port')
 if type(port) is not int or not 1<=port<=65535:raise ValueError('填写珞石外部通信的 TCP 端口（1～65535）。')
 return RokaeXCore((host(p.get('host','')),port),p.get('terminator','CR'))

ADAPTERS={'yaskawa_hses':YaskawaHses,'abb_rws':AbbRws,'ur_dashboard':connect_ur,
          'denso_bcap':connect_denso,'rokae_xcore':connect_rokae,'gateway':Gateway}
class Controller:
 def __init__(self):self.adapter=None;self.last=None;self.sample_at=0;self.armed_until=0;self.idle_seconds=10;self.session=''
 def disconnect(self):
  self.armed_until=0;self.last=None;self.session=''
  if self.adapter:
   try:self.adapter.close()
   finally:self.adapter=None
 def connect(self,p):
  self.disconnect();key=p.get('adapter')
  if key not in ADAPTERS:raise ValueError('该协议还没有直连适配器；请选择已有适配器或通用控制服务。')
  try:
   self.adapter=ADAPTERS[key](p);self.session=str(uuid.uuid4());state=self.poll()
   return dict(session=self.session,adapter=self.adapter.name,capabilities=self.adapter.capabilities,state=state,verification='接口已连接；本软件未据此宣称该控制柜已完成实机核验。')
  except Exception:self.disconnect();raise
 def poll(self, read_tcp=False):
  if self.adapter is None:raise ValueError('机器人尚未连接。')
  try:
   state=self.adapter.state()
   if self.last and state.get('identity')!=self.last.get('identity'):raise ValueError('机器人身份变化，请重新连接。')
   if read_tcp:
    if isinstance(self.adapter,YaskawaHses):
     from robot_program_online import read_yaskawa_base_tcp
     try:state['pose_readback']=read_yaskawa_base_tcp(self.adapter)
     except (OSError, RuntimeError, ValueError) as error:state['pose_readback_error']=str(error)
    else:state['pose_readback_error']='当前适配器未提供实机 TCP。'
   self.last=state;self.sample_at=time.monotonic()
   return dict(state,session=self.session,sampled_at=time.time(),unlocked=self.armed_until>time.monotonic(),unlock_remaining=max(0,self.armed_until-time.monotonic()))
  except Exception:self.disconnect();raise
 def arm(self,seconds=10):
  if isinstance(self.adapter,RokaeXCore):raise ValueError('珞石连接为只读。')
  seconds=number(seconds,1,float('inf'));self.poll();self.idle_seconds=seconds;self.armed_until=time.monotonic()+seconds;return self.poll()
 def verify_override(self,session):
  self.armed_until=0
  if not self.adapter or not session or session!=self.session:raise ValueError('连接会话已变化，请重新连接。')
  if not hasattr(self.adapter,'verify_override'):raise ValueError('当前适配器不使用安川外部倍率通道。')
  try:
   audit=self.adapter.verify_override()
   return dict(override_audit=audit,capabilities=self.adapter.capabilities,state=self.poll())
  except Exception:
   self.adapter.override_audit=None
   self.adapter.capabilities['auto_override']=no('倍率核对失败，请重新核对通道。')
   self.adapter.capabilities['override_initialize']=no('倍率核对失败，请重新核对通道。')
   raise
 def apply(self,op,value,session):
  if not self.adapter or not session or session!=self.session:raise ValueError('连接会话已变化，请重新连接。')
  if time.monotonic()>=self.armed_until:raise ValueError('请先解锁机器人控制。')
  try:
   cap=self.adapter.capabilities.get(op,no('不支持的控制操作。'))
   if cap.get('supported') is not True:raise ValueError(cap.get('reason','尚未接入此功能。'))
   state=self.poll()
   if op=='servo':
    if not isinstance(value,bool):raise ValueError('伺服指令必须明确为开或关。')
    if value and (state.get('alarm') is True or state.get('error') is True):raise ValueError('控制器有报警或故障，请先在机器人侧处理。')
   elif op=='manual_speed':
    if cap.get('kind')=='levels':
     if value not in [x['value'] for x in cap['levels']]:raise ValueError('请使用当前控制柜返回的原生示教档位。')
    else:
     value=number(value,cap['minimum'],cap['maximum']);steps=(value-cap['minimum'])/cap.get('step',1)
     if not math.isclose(steps,round(steps),rel_tol=0,abs_tol=1e-7):raise ValueError('当前示教速度步长为 %s %s。'%(cap.get('step',1),cap['unit']))
   elif op in ('auto_override','override_initialize'):
    value=number(value,cap['minimum'],cap['maximum'])
    step=cap.get('step',1);steps=(value-cap['minimum'])/step
    if not math.isclose(steps,round(steps),rel_tol=0,abs_tol=1e-7):raise ValueError('当前控制器的倍率步长为 %s%%。'%step)
    if cap.get('required_mode') and state.get('mode')!=cap['required_mode']:raise ValueError('当前模式不允许修改自动运行倍率。')
    if op=='override_initialize' and (state.get('servo') is not False or state.get('running') is not False or state.get('alarm') is not False or state.get('error') is not False):raise ValueError('初始化通道要求示教模式、伺服关闭、未运行且无报警。')
   else:raise ValueError('不支持的操作。')
   if time.monotonic()>=self.armed_until:raise ValueError('操作解锁已超时。')
   self.adapter.apply(op,value)  # Exactly once: a timeout never causes a write retry.
   deadline=time.monotonic()+2;actual=None
   while True:
    actual=self.poll()
    if actual.get(op)==value:
     self.armed_until=time.monotonic()+self.idle_seconds
     actual['unlocked']=True;actual['unlock_remaining']=self.idle_seconds
     return dict(confirmed=True,operation=op,target=value,state=actual,confirmation_kind='external_input' if op in ('auto_override','override_initialize') and actual.get('override_readback_kind')=='external_input' else 'controller_state')
    if time.monotonic()>=deadline:raise ValueError('请求已发送，但状态读回未确认；已锁定，请核对机器人。')
    time.sleep(.1)
  except Exception:self.armed_until=0;raise

def main():
 controller=Controller()
 for line in sys.stdin:
  command={}
  try:
   command=json.loads(line);action=command.get('action');result={}
   if action=='exit':controller.disconnect();break
   if action=='connect':result=controller.connect(command.get('profile',{}))
   elif action=='state':result=dict(state=controller.poll(command.get('read_tcp') is True))
   elif action=='arm':result=dict(state=controller.arm(command.get('seconds',10)))
   elif action=='verify_override':result=controller.verify_override(command.get('session'))
   elif action=='program_online_rl':
    from rokae_session import dispatch
    result=dict(program=dispatch(controller,command))
   elif action=='upload_program':
    from robot_program_upload import upload_program
    result=dict(upload=upload_program(controller,command))
   elif action in ('standard_vision','standard_teach','standard_round'):
    from standard_station import commission_round
    result=dict(commission=commission_round(controller,command))
   elif action in ('program_online_tasks','program_online_modules','program_online_read',
                   'program_online_preview','program_online_apply','program_online_create','program_online_deploy',
                   'program_online_execution','program_online_execute','program_online_teach','program_online_visual',
                   'program_online_model_teach','program_online_generate_cycle','program_online_test_point',
                   'program_online_generate_test','program_online_pose'):
    from robot_program_online import online_program
    result=dict(program=online_program(controller,command))
   elif action=='lock':controller.armed_until=0;result=dict(state=controller.poll())
   elif action=='apply':result=controller.apply(command.get('operation'),command.get('value'),command.get('session'))
   elif action=='disconnect':controller.disconnect()
   else:raise ValueError('不支持的机器人控制请求。')
   print(json.dumps(dict(event='result',request_id=command.get('request_id'),action=action,**result),ensure_ascii=True),flush=True)
  except Exception as ex:
   controller.armed_until=0
   print(json.dumps(dict(event='error',request_id=command.get('request_id'),action=command.get('action'),message=str(ex)[:500],connected=controller.adapter is not None,capabilities=controller.adapter.capabilities if controller.adapter else None),ensure_ascii=True),flush=True)
 controller.disconnect()
if __name__=='__main__':main()
