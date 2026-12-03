"""Separate controller-address discovery and explicit Viz runtime speed control.

No robot driver, motion, start, save or servo calls are exposed. The existing
scene reader remains strictly read-only. All runtime writes pin PID creation
time + project and change velScale only, preserving acceleration/collision data.
"""
import json
import math
from pathlib import Path
import sys
sys.path.insert(0, str(Path(__file__).resolve().parent))
from viz_scene_reader import Reader, normalized

def native(reader, function, params=None):
    if function not in ('getConfig', 'setConfig'):
        raise ValueError('接口不在倍率白名单中。')
    if function == 'setConfig' and set(params or {}) != {'velScale'}:
        raise ValueError('只能修改 Viz 运行速度倍率。')
    from unified_service.json_msg_defs_pb2 import Request
    reply = reader.stub.call(Request(msg=json.dumps(dict(params or {}, function=function))), timeout=5).msg
    return json.loads(reply) if reply and reply.strip() else {}

def saved_source(path):
    import cbor2
    path = Path(path)
    if path.is_dir():
        exact = path/(path.name+'.viz')
        choices = list(path.glob('*.viz'))
        path = exact if exact.is_file() else choices[0] if len(choices)==1 else None
    if path is None or not path.is_file():
        raise ValueError('当前工程目录中未找到唯一 Viz 文件，请从方案选择。')
    data = cbor2.loads(path.read_bytes())
    host = data.get('robot_server', {}).get('ip', '')
    if not isinstance(host,str) or not host.strip():
        raise ValueError('该 Viz 工程没有保存 robot_server.ip，不能猜测控制柜地址。')
    host=host.strip()
    return dict(host=host, source_file=str(path), address_source='saved robot_server.ip',
                simulation_address=host.lower() in ('127.0.0.1','localhost','::1','0.0.0.0'),
                note='这是 Viz 已保存的机器人连接地址；不是本机 Hub/RPC 端口。未连接控制柜。')

def token(reader):
    return dict(pid=reader.pid, created=reader.created, project=reader.project)

def execute(request, reader=None):
    action=request.get('action')
    if action=='source' and request.get('file'):
        return saved_source(request['file'])
    reader=reader or Reader()
    try:
        source=request.get('source') or {}
        reader.attach(source.get('project',''), int(source.get('pid',0)))
        if source and (source.get('created')!=reader.created or normalized(source.get('project',''))!=normalized(reader.project)):
            raise ValueError('Viz 来源进程或工程已变化，请重新读取。')
        reader.guard()
        if action=='source':
            result=saved_source(reader.project)
            reader.guard()
            return dict(result,source=token(reader))
        if action not in ('speed_read','speed_apply'):
            raise ValueError('未知请求。')
        before=native(reader,'getConfig')
        speed=before.get('velScale')
        if isinstance(speed,bool) or not isinstance(speed,(int,float)) or not math.isfinite(speed):
            raise ValueError('此 Viz 没有返回有效的运行速度倍率。')
        if action=='speed_apply':
            if not source:
                raise ValueError('应用前必须先读取并锁定 Viz 来源。')
            value=request.get('percent')
            if isinstance(value,bool) or not isinstance(value,(int,float)) or not math.isfinite(value) or not 0<value<=100:
                raise ValueError('Viz 速度目标须大于 0 且不超过 100%。')
            reader.guard()
            native(reader,'setConfig',{'velScale':value/100.0})
            reader.guard()
            after=native(reader,'getConfig')
            if not math.isclose(after.get('velScale',-1),value/100.0,abs_tol=1e-8):
                raise ValueError('已发送一次，但 Viz 倍率读回不一致。请核对；不会自动重发。')
            changed={k for k in set(before)|set(after) if before.get(k)!=after.get(k)}
            if changed-{'velScale'}:
                raise ValueError('读取期间其他 Viz 配置发生变化，请核对当前配置；不会自动回写或重试。')
            speed=after['velScale']
        reader.guard()
        return dict(source=token(reader),percent=speed*100,confirmed=action=='speed_apply',
                    scope='viz_execution',acceleration_percent=before.get('accScale',0)*100,
                    note='Viz 执行倍率；控制柜全局倍率独立。未启动运行、未保存工程。')
    finally:
        reader.close()

if __name__=='__main__':
    try:
        request=json.loads(Path(sys.argv[1]).read_text('utf-8-sig'))
        print(json.dumps(dict(type='result',**execute(request)),ensure_ascii=True),flush=True)
    except Exception as ex:
        print(json.dumps(dict(type='error',message=str(ex)),ensure_ascii=True),flush=True)
        sys.exit(1)
