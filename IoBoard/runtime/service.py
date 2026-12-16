"""MECH-GZC IO local read-only acquisition service."""
import os, sys, json, time, socket, struct, secrets, hashlib, threading, ipaddress, re
from board_rpc import Bridge
import http.client, http.server, contextlib, logging, logging.handlers, msvcrt
from pathlib import Path
from contextlib import ExitStack
home=Path(os.environ["LOCALAPPDATA"])/"MECH-GZC-IO-12"/("test" if "--test" in sys.argv else "data")
home.mkdir(parents=True,exist_ok=True)
logging.basicConfig(level=logging.INFO,handlers=[logging.handlers.RotatingFileHandler(home/'service.log',maxBytes=1000000,backupCount=2,encoding="utf8")],format="%(asctime)s %(message)s")
def read(path,default):
    return json.loads(path.read_text(encoding='utf-8-sig')) if path.exists() else default
def save(path,obj):
    tmp=path.with_suffix('.tmp')
    tmp.write_text(json.dumps(obj,ensure_ascii=False,indent=2),encoding='utf8')
    os.replace(tmp,path)
def require(ok,msg):
    if not ok:raise ValueError(msg)
def number(x,low,high):
    n=int(x)
    require(low<=n<=high,f"请输入 {low} 至 {high} 范围内的参数")
    return n
def ipv4(x):
    a=ipaddress.IPv4Address(x)
    require(not(a.is_unspecified or a.is_multicast or a.is_reserved),"无效的设备 IP")
    return str(a)
def bits(b,n):
    require(len(b)*8>=n,"响应字节数不足")
    return [bool(b[i//8]&(1<<(i%8))) for i in range(n)]
def local(port,path):
    h=http.client.HTTPConnection('127.0.0.1',number(port,1,65535),timeout=1.4)
    try:
        h.request('GET',path)
        resp=h.getresponse()
        require(resp.status==200,'StationRobot HTTP '+str(resp.status))
        x=json.loads(resp.read(2000000))
        require(x.get('ok') is True,'StationRobot 未就绪')
        return x
    finally:h.close()
def stations(c):
    config=local(c['port'],'/api/config')['config']
    while True:
        a=local(c['port'],'/api/service/status')
        st=a.get('status') or {}
        require(st.get('connected') and not a.get('io_error') and st.get('cache_ok',True),'StationRobot 尚未获得有效 IO')
        age=st.get('cache_age_ms')
        require(isinstance(age,(int,float)) and 0<=age<=1500,'StationRobot 采样时间未知或缓存已过期')
        info=a.get('connection') or {}
        kind=info.get('plc_type') or config.get('plc_type')
        ip=ipv4(info.get('ip') or config['ip'])
        require(kind in ('ab','siemens'),'无法确认 PLC 类型')
        if c.get('plc'):require(ip==c['plc'],'StationRobot 地址与所填 IP 不符')
        values=[]
        for k,field in [('di','digital_in_bits'),('do','digital_out_bits')]:
            arr=a[field]
            require(type(arr)==list and 0<len(arr)<=4096 and all(x in (0,1,True,False) for x in arr),'StationRobot 位数组无效')
            if kind=='ab': names=[config['ab'][k+'_tag']+'['+str(i)+']' for i in range(len(arr))]
            else:
                block=config['siemens'][k]
                names=dbnames(block['db_number'],block['start_byte'],len(arr))
            values.append(('PLC',k.upper(),names,list(map(bool,arr))))
        yield ip+' · '+kind.upper(),values,dict(config,_age=age)
def dbnames(db,start,n):
    return [f'DB{db}.DBX{start+i//8}.{i%8}' for i in range(n)]
def robot(c,stack):
    sock=stack.enter_context(socket.socket(socket.AF_INET,socket.SOCK_DGRAM))
    sock.settimeout(.6);sock.connect((ipv4(c['robot']),10040))
    seq=0
    def sample():
        nonlocal seq
        result=[]
        for k,base,prefix in [('DI',1,'IN'),('DO',1001,'OT')]:
            raw=bytearray()
            for i in range(8):
                seq=(seq+1)%256
                sock.send(b'YERC'+struct.pack('<HHBBBBI8sHHBBH',32,0,3,1,0,seq,0,b'99999999',0x78,base+i,1,14,0))
                r=sock.recv(4096)
                require(len(r)==33 and r[:8]==b'YERC\x20\x00\x01\x00' and r[9:12]==bytes([1,1,seq]) and r[24:26]==b'\x8e\x00','安川 HSES 读回失败')
                raw.append(r[32])
            result.append(('机器人',k,[prefix+str(i+1) for i in range(64)],bits(raw,64)))
        return result
    return sample
def ab(c,stack):
    from pycomm3 import LogixDriver
    pairs=[(x.strip(),kind) for kind in ('DI','DO') for x in c[kind.lower()].replace('，',',').split(',')]
    tags=[x for x,k in pairs]
    require(len(tags)<=16 and len(set(t.lower() for t in tags))==len(tags) and all(re.fullmatch('[a-zA-Z_][a-zA-Z_0-9]{0,79}',x) for x in tags),'请填写不同的 AB 控制器数组标签')
    plc=LogixDriver(ipv4(c['plc'])+'/'+str(number(c['slot'],0,255)),init_program_tags=False)
    stack.callback(plc.close)
    require(plc.open(),'AB 会话建立失败')
    specs=[]
    for tag,k in pairs:
        meta=plc.tags.get(tag)
        require(meta is not None,'找不到标签 '+tag+'，请检查高级参数')
        dims=[int(v) for v in meta.get('dimensions',[]) if v]
        typ=meta.get('data_type')
        require(len(dims)==1 and typ in ('DWORD','BOOL','DINT'),'只接受一维 BOOL 或 DINT 数组')
        n=number(dims[0]*(32 if typ!='BOOL' else 1),1,4096)
        specs.append((tag,k,n,typ,dims[0]))
    require(sum(x[2] for x in specs)<=8192,"总点数超过 8192")
    def sample():
        out=[]
        for tag,k,n,typ,count in specs:
            reply=plc.read(tag+'{'+str(count if typ=='DINT' else n)+'}')
            require(not reply.error,tag+' 读取失败 '+str(reply.error))
            v=reply.value if isinstance(reply.value,(list,tuple)) else [reply.value]
            if typ=='DINT':
                v=bits(b''.join(struct.pack('<i',a) for a in v),n)
                names=[f'{tag}[{i//32}].{i%32}' for i in range(n)]
            else:
                names=[f'{tag}[{i}]' for i in range(n)]
            require(len(v)==n and all(x in (0,1) for x in v),'AB 标签位数与读回不一致')
            out.append(('PLC',k,names,list(map(bool,v))))
        return out
    return sample
def s7(c,stack):
    from snap7.client import Client
    db=[number(c[k],1,65535) for k in ('di','do')]
    require(db[0]!=db[1],'请分别指定 DI 和 DO 数据块')
    n=number(c['length'],1,4096);start=number(c['start'],0,65535)
    plc=Client();stack.callback(plc.disconnect)
    plc.connect(ipv4(c['plc']),number(c['rack'],0,7),number(c['slot'],0,31))
    def sample():
        return [('PLC',k,dbnames(d,start,n),bits(plc.db_read(d,start,(n+7)//8),n)) for k,d in zip(('DI','DO'),db)]
    return sample
bridge=None
demo_out={}
def rokae_conf(c):
    return (number(c.get('model',0),0,5),number(c.get('board',0),0,65535),number(c.get('first',0),0,65535),number(c.get('amount',4),1,128))
def rokae(c,stack):
    import subprocess,queue
    model,b,s,n=rokae_conf(c)
    require(s+n<=65536,'珞石端口范围无效')
    folder=Path(__file__).resolve().parent/'rokae'
    proc=subprocess.Popen([str(folder/'python.exe'),'-B','-X','utf8','read_io.py',ipv4(c['robot']),str(model),str(b),str(s),str(n)],cwd=folder,stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,creationflags=subprocess.CREATE_NO_WINDOW)
    frames=queue.Queue()
    def receive():
        try:
            for line in proc.stdout:
                if line.startswith(b'GZC_FRAME '):frames.put(json.loads(line[10:]))
        finally:frames.put({'error':'SDK 进程已退出，请检查运行库和机型'})
    def shutdown():
        try:
            proc.stdin.close()
            proc.wait(1)
        except (OSError,subprocess.TimeoutExpired):
            proc.kill();proc.wait()
        proc.stdout.close()
    stack.callback(shutdown)
    threading.Thread(target=receive,daemon=True).start()
    first=True
    def scan():
        nonlocal first
        proc.stdin.write(b'read\n');proc.stdin.flush()
        try:frame=frames.get(timeout=8 if first else 2.8)
        except queue.Empty:raise TimeoutError('珞石读取超时，请核对 IP、SDK 服务和点数')
        first=False
        if 'error' in frame:raise ValueError('珞石 · '+frame['error'])
        bits=frame['bits']
        require(len(bits)==2 and all(len(a)==n and all(type(v)==bool for v in a) for a in bits),'珞石数据不完整')
        return [('机器人',kind,[f'B{b} · {kind}{i}' for i in range(s,s+n)],arr) for kind,arr in zip(('DI','DO'),bits)]
    return scan


def demo(c):
    rk=c.get('arm')==2
    if rk:_,board,first,_=rokae_conf(c)

    tags={kind:c.get(kind.lower(),'Mmind_'+kind) for kind in ('DI','DO')}
    require(len(set(t.lower() for t in tags.values()))==2 and all(re.fullmatch('[a-zA-Z_][a-zA-Z_0-9]{0,79}',t) for t in tags.values()),'模拟输入和输出各需一个不同的数组标签')

    val=[True,False,True,False,True,False,False,False]*2
    i=0
    while True:
        if i and i%6==0:
            index=[2,3,0,8,9,10,11][(i//6-1)%7]
            val[index]=not val[index]
        with lock:
            for index,v in demo_out.items():val[index]=v
        i+=1
        yield ('珞石模拟工作站' if rk else '模拟工作站'),[(dev,k,[(f'{tags[k]}[{j}]' if not idx else f'B{board} · {k}{first+j}' if rk else ('IN' if k=='DI' else 'OT')+str(j+1)) for j in range(4)],val[idx*8+q*4:idx*8+q*4+4]) for idx,dev in enumerate(('PLC','机器人')) for q,k in enumerate(('DI','DO'))],{}
def source(c):
    if c['mode']==0:yield from demo(c);return
    if c['mode']==1:yield from stations(c);return
    require(c['mode']==2,'无效的来源')
    with ExitStack() as stack:
        calls=[];names=[]
        if c['brand'] in (0,1):
            calls.append((ab if c['brand']==0 else s7)(c,stack));names.append(c['plc'])
        if c['arm']==0:
            calls.append(robot(c,stack));names.append(c['robot'])
        if c['arm']==2:
            calls.append(rokae(c,stack));names.append('珞石 '+c['robot'])
        require(calls,'请至少选择一台设备')
        while True:yield ' + '.join(names),[item for f in calls for item in f()],{}

lock=threading.RLock()
token=secrets.token_urlsafe(32)
generation=0
current=read(home/'last.json',dict(mode=0,brand=0,arm=1,plc='',robot='',port='8088',slot='0',rack='0',di='Mmind_DI',do='Mmind_DO',start='0',length='256'))
state=dict(active=False,ready=False,rows=[],key='',error='',device='',rev=0)
last=0
def dataset(c,identity,parts,config):
    route=({'mode':0} if c['mode']==0 else {'mode':1,'port':c['port']} if c['mode']==1 else {k:v for k,v in c.items() if k!='port'})
    k=hashlib.sha256(json.dumps([route,identity,[p[:3] for p in parts],config.get('io_heartbeat'),config.get('cycle_handshake')],sort_keys=True,ensure_ascii=False).encode()).hexdigest()[:24]
    return k
def load_rows(c,key,parts,config):
    saved=read(home/(key+'.json'),{})
    demo_names=['工件到位','IO 心跳','工位空闲','视觉请求','视觉就绪','IO 心跳','抓取完成','请求换盘','夹爪已闭合','真空检测','允许抓取','','夹爪打开','回原位完成','','循环完成']
    rows=[]
    starts={}
    for dev,kind,addresses,arr in parts:
        base=starts.get((dev,kind),0)
        starts[dev,kind]=base+len(addresses)
        for i,addr in enumerate(addresses):
            sysname=''
            hb=config.get('io_heartbeat',{})
            cycle=config.get('cycle_handshake',{})
            if dev=='PLC':
                if hb.get('enabled') and i==hb.get(kind.lower()+'_point'):sysname='IO 心跳'
                if cycle.get('enabled') and i in cycle.get(kind.lower(),{}).values():sysname='循环握手'
                if c['mode']==0 and i==1:sysname='IO 心跳'
            ident=dev+'|'+kind+'|'+addr
            name,point=saved.get(ident,[demo_names[len(rows)] if c['mode']==0 else '',-1])
            rows.append(dict(id=ident,dev=dev,dir=kind,addr=addr,bit=i+base,name=sysname or name,point=-1 if sysname else point,reserved=bool(sysname),value=arr[i],changes=0,rank=0))
    return rows
def capture(c,g):
    global last
    try:
        with contextlib.closing(source(c)) as stream:
            ticks=0;key=None
            while True:
                with lock:
                    if generation!=g:return
                begin=time.monotonic()
                device,parts,config=next(stream)
                if c['mode']==1 and ticks and ticks%10==0:
                    require(local(c['port'],'/api/config')['config']=={k:v for k,v in config.items() if k!='_age'},'主控配置变化，请重新连接')
                ticks+=1
                newkey=dataset(c,device,parts,config)
                require(key in (None,newkey),'设备或点位发生变化，请重新连接')
                fresh=load_rows(c,newkey,parts,config) if key is None else None
                with lock:
                    if g!=generation:return
                    if key is None:
                        key=newkey
                        state.update(device=device,ready=True,key=key,rows=fresh,rev=int((home/(key+'.json')).exists()))
                        logging.info("Connected %s %s",device,key)
                    else:
                        values=[v for _,_,_,vs in parts for v in vs]
                        require(len(values)==len(state['rows']),'点数变化')
                        if c['mode']==0:
                            for index,v in demo_out.items():values[index]=v
                        rank=max((q['rank'] for q in state['rows']),default=0)+1
                        for row,v in zip(state['rows'],values):
                            if v!=row['value']:
                                row.update(value=v,rank=rank,changes=row['changes']+1)
                                logging.info('%s %s=%d',key,row['id'],v)
                    last=time.monotonic()-config.get("_age",0)/1000
                time.sleep(max(.05,.5-(last-begin)))
    except Exception as e:
        logging.warning("Read interrupted: %s",e)
        with lock:
            if g==generation:
                state.update(active=False,ready=False,error='读取中断，请核对来源和参数后重连 · '+str(e)[:180])
                for row in state['rows']:row['value']=None
def close():
    global generation
    generation+=1
    state.update(active=False,ready=False,error='')
    for r in state['rows']:r['value']=None
def command(action,arg):
    global current
    if action=='connect':
        require(not bridge or not bridge.name,'请先注销 Hub 服务再切换工作站')
        require(not state['active'],'已有连接，请先断开')
        demo_out.clear()
        close()
        current=arg['config']
        save(home/'last.json',current)
        state.update(active=True,rows=[],device='',key='',rev=0)
        threading.Thread(target=capture,args=(current,generation),daemon=True).start()
    elif action in ('disconnect','stop'):close()
    elif action=='save':
        require(not bridge or not bridge.name,'请先注销 Hub 服务再修改映射')
        require(state['ready'] and time.monotonic()-last<3 and arg['key']==state['key'] and arg['rev']==state['rev'],'状态变化，请刷新后重试')
        byid={m['id']:m for m in arg['rows']}
        require(len(arg['rows'])==len(byid)==len(state['rows']),'点数不一致')
        seen=set();vals={}
        for r in state['rows']:
            m=byid[r['id']];v=number(m['point'],-1,4095)
            require(not r['reserved'] or v==-1,'系统保留点不可改')
            if v>=0:
                t=(r['dir'],v)
                require(t not in seen,'重复点位 '+r['dir']+' '+str(v))
                seen.add(t)
            vals[r['id']]=[r['name'] if r['reserved'] else str(m['name']).strip()[:80],v]
        path=home/(state['key']+'.json')
        if path.exists():save(path.with_suffix('.bak'),read(path,{}))
        save(path,vals)
        for r in state['rows']:r['name'],r['point']=vals[r['id']]
        state['rev']+=1
    elif action=='demo_group':
        require(current['mode']==0 and state['ready'] and time.monotonic()-last<3,'仅支持有效模拟会话')
        require(arg.get('key')==state['key'] and arg.get('rev')==state['rev'],'映射已变化，请重新选择')
        ports=arg.get('ports')
        value=arg.get('value')
        require(type(value) is int and value in (0,1) and isinstance(ports,list) and ports and
                all(type(p) is int and p>=0 for p in ports),'模拟值或点号无效')
        valid={r['point'] for r in state['rows'] if r['dir']=='DO' and not r['reserved']}
        require(len(set(ports))==len(ports) and set(ports)<=valid,'模拟点位未映射或重复')
        for point in ports:
            command('setDigitalOut',dict(port=point,value=value))
    elif action not in ('snapshot','ping','getDigitalIo','getDigitalIn','getDigitalOut','getPlcStatus','status','setDigitalOut'):raise ValueError("未知操作")
    if action=='ping':return dict(ok=True)
    if state['ready'] and time.monotonic()-last>3:
        close();state['error']='数据超过 3 秒未刷新，已断开'
    sizes={k:max([sum(1 for r in state['rows'] if r['dir']==k)]+[r['point']+1 for r in state['rows'] if r['dir']==k]) for k in ('DI','DO')}
    if action in ('getPlcStatus','status'):
        return dict(ok=True,connected=state['ready'],cache_ok=state['ready'],active=state['active'],error=state['error'],device=state['device'],mode=current['mode'],cache_age_ms=int((time.monotonic()-last)*1000) if state['ready'] else None,di_length=sizes['DI'],do_length=sizes['DO'],simulated=current['mode']==0,read_only=current['mode']!=0,service_name=bridge.name if bridge else '',revision=state['rev'])
    if action=='setDigitalOut':
        if current['mode']!=0:raise PermissionError('实机只读，不执行写入')
        require(state['ready'],'尚无有效读数')
        p,v=arg.get('port'),arg.get('value')
        require(type(p) is int and p>=0 and type(v) in (int,bool) and v in (0,1),'请传入非负整数 port 和 0/1 value')
        for idx,r in enumerate(state['rows']):
            if r['dir']=='DO' and r['point']==p and not r['reserved']:
                demo_out[idx]=bool(v)
                if r['value']!=bool(v):
                    r.update(value=bool(v),changes=r['changes']+1,rank=max(i['rank'] for i in state['rows'])+1)
                return dict(ok=True,port=p,value=int(v),simulated=True)
        raise ValueError('DO 未映射或系统占用')
    if action in ('getDigitalIo','getDigitalIn','getDigitalOut'):
        require(state['ready'],'没有有效采样')
        require(any(r['point']>=0 for r in state['rows']),'请先应用点表')
        result=dict(ok=True,key=state['key'],mode=current['mode'],age_ms=int((time.monotonic()-last)*1000))
        for kind,k in [('DI','digital_in'),('DO','digital_out')]:
            values=[r for r in state['rows'] if r['dir']==kind and r['point']>=0]
            if action==('getDigitalIn' if kind=='DI' else 'getDigitalOut'):require(values,'此方向没有已映射点号')
            size=sizes[kind]
            result[k]=[0]*((size+63)//64)
            result[k+'_bits']=[None]*size
            for row in values:
                p=row['point']
                result[k][p//64]|=int(row['value'])<<(p%64)
                result[k+'_bits'][p]=row['value']
        if action!='getDigitalIo':return {'value':result['digital_in' if action=='getDigitalIn' else 'digital_out']}
        return result
    return dict(state,config=current,hub_port=bridge.hub_port if bridge else 0,rpc=bridge.port if bridge else 0,hub=bridge.name if bridge else '',ok=True,age=int((time.monotonic()-last)*1000) if state['ready'] else -1)
def rpc_dispatch(fn,data):
    with lock:
        result=command(fn,data)
        if fn=='getDigitalIo':return {k:result[k] for k in ('digital_in','digital_out')}
        return result
admin=threading.Lock()
def http_call(action,arg):
    with admin:
        if action=='register':
            with lock:
                require(current['mode']!=0,'模拟数据禁止注册到实际 Hub')
                require(state['ready'] and time.monotonic()-last<3 and state['key']==arg['key'] and state['rev']==arg['rev'],'采样或点表已过期')
                require(any(r['point']>=0 for r in state['rows']),'请先应用点表')
            bridge.register(arg['port'],arg['name'])
            action='snapshot'
        if action in ('unregister','disconnect','stop') and bridge.name:
            try:bridge.unregister()
            except Exception:
                if action!='stop':raise
                logging.warning('Hub unavailable during stop')
        if action=='unregister':action='snapshot'
        with lock:return json.dumps(command(action,arg),ensure_ascii=False).encode()
class Handler(http.server.BaseHTTPRequestHandler):
    def log_message(self,*a):pass
    def do_POST(self):
        if self.headers.get('Origin') or not secrets.compare_digest(self.headers.get('Authorization',''),'Bearer '+token):
            self.send_error(403);return
        try:
            size=number(self.headers.get('Content-Length'),0,5000000)
            arg=json.loads(self.rfile.read(size))
            result=http_call(self.path[1:],arg)
        except Exception as e:result=json.dumps(dict(ok=False,error=str(e))).encode()
        self.send_response(200);self.send_header('Content-Type','application/json; charset=utf-8')
        self.send_header('Content-Length',str(len(result)));self.end_headers();self.wfile.write(result)
        if self.path=='/stop':threading.Thread(target=self.server.shutdown,daemon=True).start()
class Server(http.server.ThreadingHTTPServer):
    def get_request(self):
        sock,addr=super().get_request();sock.settimeout(4);return sock,addr
def main():
    global bridge
    guard=open(home/'guard','a+b')
    guard.seek(0)
    try:msvcrt.locking(guard.fileno(),msvcrt.LK_NBLCK,1)
    except OSError:return
    with Server(('127.0.0.1',0),Handler) as server:
        bridge=Bridge(rpc_dispatch)
        p=home/'endpoint.json'
        save(p,dict(port=server.server_port,token=token,pid=os.getpid(),rpc=bridge.port))
        logging.info("Backend started")
        try:server.serve_forever(.15)
        finally:
            p.unlink(missing_ok=True)
            bridge.stop()
            logging.info("Backend stopped")
if __name__=='__main__':main()
