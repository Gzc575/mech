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
        scan.feedback={k:frame.get(k) for k in ('axes_deg','rl_trace')}
        bits=frame['bits']
        require(len(bits)==2 and all(len(a)==n and all(type(v)==bool for v in a) for a in bits),'珞石数据不完整')
        return [('机器人',kind,[f'B{b} · {kind}{i}' for i in range(s,s+n)],arr) for kind,arr in zip(('DI','DO'),bits)]
    return scan


def source(c):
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
        while True:
            parts=[item for f in calls for item in f()]
            yield ' + '.join(names),parts,getattr(calls[-1],'feedback',{})

lock=threading.RLock()
token=secrets.token_urlsafe(32)
generation=0
defaults=dict(mode=1,brand=0,arm=1,plc='',robot='',port='8088',slot='0',rack='0',di='Mmind_DI',do='Mmind_DO',start='0',length='256')
current=read(home/'last.json',defaults)
if current.get('mode') not in (1,2):current=defaults.copy()
state=dict(active=False,ready=False,rows=[],key='',error='',device='',rev=0)
last=0
def dataset(c,identity,parts,config):
    route=({'mode':1,'port':c['port']} if c['mode']==1 else {k:v for k,v in c.items() if k!='port'})
    k=hashlib.sha256(json.dumps([route,identity,[p[:3] for p in parts],config.get('io_heartbeat'),config.get('cycle_handshake')],sort_keys=True,ensure_ascii=False).encode()).hexdigest()[:24]
    return k
def load_rows(c,key,parts,config):
    saved=read(home/(key+'.json'),{})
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
            ident=dev+'|'+kind+'|'+addr
            name,point=saved.get(ident,['',-1])
            rows.append(dict(id=ident,dev=dev,dir=kind,addr=addr,bit=i+base,name=sysname or name,point=-1 if sysname else point,reserved=bool(sysname),value=arr[i],changes=0,rank=0))
    return rows
def capture(c,g):
    global last
    try:
        with contextlib.closing(source(c)) as stream:
            ticks=0;key=None;prev=None;last_seq=None;transition=0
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
                        rank=max((q['rank'] for q in state['rows']),default=0)+1
                        for row,v in zip(state['rows'],values):
                            if v!=row['value']:
                                row.update(value=v,rank=rank,changes=row['changes']+1)
                                logging.info('%s %s=%d',key,row['id'],v)
                    last=time.monotonic()-config.get("_age",0)/1000
                    state.update(axes_deg=config.get('axes_deg'),rl_trace=config.get('rl_trace'))
                    trace=state['rl_trace']
                    if not trace:
                        prev=None;state["rl_elapsed"]=None
                    elif trace[1]!=last_seq:
                        seq,step,cycle=map(int,trace[1:4])
                        elapsed=None
                        if prev is not None and seq==last_seq%999999+1:
                            elapsed=round(last-transition,2)
                            logging.info('RL %s cycle=%d step=%d observed=%.2fs',key,prev[1],prev[0],elapsed)
                        elif last_seq is not None:
                            logging.warning('RL %s gap or reset %d -> %d',key,last_seq,seq)
                        logging.info('RL %s seq=%d cycle=%d step=%d phase=%d vision=%d',key,seq,cycle,step,trace[15],trace[4])
                        prev=(step,cycle);last_seq=seq;transition=last
                        state['rl_elapsed']=elapsed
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
        mode=arg['config'].get('mode')
        require(type(mode) is int and mode in (1,2),'请选择 StationRobot 或设备直连')
        close()
        current=arg['config']
        save(home/'last.json',current)
        state.update(active=True,rows=[],device='',key='',rev=0,axes_deg=None,rl_trace=None,rl_elapsed=None)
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
    elif action not in ('snapshot','ping','getDigitalIo','getDigitalIn','getDigitalOut','getPlcStatus','status','setDigitalOut'):raise ValueError("未知操作")
    if action=='ping':return dict(ok=True)
    if state['ready'] and time.monotonic()-last>3:
        close();state['error']='数据超过 3 秒未刷新，已断开'
    sizes={k:max([sum(1 for r in state['rows'] if r['dir']==k)]+[r['point']+1 for r in state['rows'] if r['dir']==k]) for k in ('DI','DO')}
    if action in ('getPlcStatus','status'):
        return dict(ok=True,connected=state['ready'],cache_ok=state['ready'],active=state['active'],error=state['error'],device=state['device'],mode=current['mode'],cache_age_ms=int((time.monotonic()-last)*1000) if state['ready'] else None,di_length=sizes['DI'],do_length=sizes['DO'],simulated=False,read_only=True,service_name=bridge.name if bridge else '',revision=state['rev'])
    if action=='setDigitalOut':
        raise PermissionError('只读接口，不执行输出写入')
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
