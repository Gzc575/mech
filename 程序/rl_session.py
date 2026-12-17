"""One desktop RL session. The only Viz mutation is a user-initiated display pose."""
import hashlib
import ipaddress
import json
import math
from pathlib import Path
import socket
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))
from vision_sim_points import flow_steps, load_graph


def tcp_pose(fields):
    # Mech-Mind 102 already supplies TCP (mm/deg). ROKAE SetRobABC uses fixed X,Y,Z.
    x,y,z,a,b,c = map(float,fields)
    if not all(map(math.isfinite,(x,y,z,a,b,c))):
        raise ValueError('视觉 TCP 数值无效')
    a,b,c = (math.radians(v)/2 for v in (a,b,c))
    ca,cb,cc = map(math.cos,(a,b,c))
    sa,sb,sc = map(math.sin,(a,b,c))
    return [x/1000,y/1000,z/1000,ca*cb*cc+sa*sb*sc,sa*cb*cc-ca*sb*sc,
            ca*sb*cc+sa*cb*sc,ca*cb*sc-sa*sb*cc]


class Vision:
    def __init__(self, q):
        ip=ipaddress.IPv4Address(q['ip'])
        if ip.is_multicast or ip.is_unspecified or ip.is_reserved:
            raise ValueError('请核对 Vision IPv4')
        self.timeout=int(q['timeout'])
        port=int(q['port'])
        if not 1<=port<=65535 or not 1<=self.timeout<=65535:
            raise ValueError('请核对 Vision 端口和超时')
        self.jobs={j['name']:int(q['job'][str(j['job'])]) for j in q['jobs']}
        if len(set(self.jobs.values()))!=len(self.jobs) or not all(1<=i<=999 for i in self.jobs.values()):
            raise ValueError('Vision 工程编号无效或重复')
        self.sock=socket.create_connection((str(ip),port),timeout=min(8,self.timeout))
        self.stream=self.sock.makefile('rb')
        self.fresh={}

    def exchange(self, cmd, *fields):
        data=','.join(map(str,(cmd,*fields)))+'\r'
        self.sock.settimeout(self.timeout)
        self.sock.sendall(data.encode('ascii'))
        buf=bytearray()
        deadline=time.monotonic()+self.timeout
        while len(buf)<65536:
            left=deadline-time.monotonic()
            if left<=0:
                raise ValueError('Vision 回包超时')
            self.sock.settimeout(left)
            ch=self.stream.read(1)
            if not ch:
                raise ValueError('Vision 已断开')
            if ch in (b'\r',b'\n'):
                if buf:
                    break
            else:
                buf.extend(ch)
        else:
            raise ValueError('Vision 回包过长')
        row=buf.decode('ascii').strip().rstrip(',').split(',')
        if len(row)<2 or int(row[0])!=cmd:
            raise ValueError('Vision 应答指令不匹配')
        return row

    def trigger(self, service):
        q=self.axes
        if len(q)!=6 or not all(map(math.isfinite,q)):
            raise ValueError('缺少拍照时仿真六轴')
        row=self.exchange(101,self.jobs[service],0,3,*(format(math.degrees(x),'.3f') for x in q))
        if int(row[1])!=1102:
            raise ValueError('Vision 触发失败 '+str(row[1]))

    def read(self, service):
        poses=[]
        for _ in range(128):
            row=self.exchange(102,self.jobs[service])
            if int(row[1])==1002 and not poses:
                break
            if int(row[1])!=1100 or len(row)<5:
                raise ValueError('Vision 取点失败 '+str(row[1]))
            last,count=map(int,row[2:4])
            if (last not in (0,1) or not 0<=count<=50 or len(row)!=5+8*count
                    or len(poses)+count>128 or (not last and not count)):
                raise ValueError('Vision 分包数或点位字段无效')
            poses.extend(tcp_pose(row[i:i+6]) for i in range(5,len(row),8))
            if last:
                break
        else:
            raise ValueError('Vision 分包超限')
        self.fresh[service]=poses
        return poses


def apply_display(source,q,send,validate):
    source.guard()
    cfg=source.call('getRobotConfig')
    geo=source.call('getRobotGeometry')
    if (cfg['robot_type']!='ROKAE_NB80_50_26' or cfg['tcp_in_flange']!=q['tcp']
            or cfg['current_tool_index']!=q['tool'] or geo['robot_base_pose']!=q['basePose']):
        raise ValueError('Viz 机器人、工具或基座已变化，请重新读取')
    def matches(a,b):
        return len(a)==len(b)==6 and all(abs(x-y)<1e-6 for x,y in zip(a,b))
    if not matches(geo['joint_positions'],q['before']):
        raise ValueError('Viz 显示位姿已变化，请重新读取')
    axes=validate(q['axes'],cfg)
    if source.call('getExecutionState').get('running',True):
        raise ValueError('Viz 未确认停止，未更新')
    send(source,'setJointPositions',{'joint_positions':axes})
    if not matches(source.call('getRobotGeometry')['joint_positions'],axes):
        raise ValueError('Viz 显示位姿读回不符，请重新读取')
    return dict(type='result',axes=axes)


def display(q):
    from robot_pose_bridge import Reader, rpc, valid_joints
    source=Reader()
    try:
        source.attach(q['project'],pid=q['pid'],port=q['servicePort'],minimal=True)
        return apply_display(source,q,rpc,valid_joints)
    finally:
        source.close()


def serve():
    session=None
    for raw in sys.stdin.buffer:
        q=json.loads(raw.decode('utf-8-sig'))
        if q.get('exit'):
            break
        if session is None:
            graph=load_graph(q['project'])
            if q['digest']!=graph['digest']:
                raise ValueError('Viz 已改变，请重新读取')
            session=Vision(q)
            flow=flow_steps(graph,[],'live',session)
        if hashlib.sha256(Path(graph['workflow']).read_bytes()).hexdigest()!=graph['digest']:
            raise ValueError('Viz 已改变，请重新读取')
        session.axes=q['axes']
        step=next(flow,None)
        print(json.dumps(dict(type='result',flow=[step] if step else [],fresh=session.fresh)),flush=True)
        session.fresh.clear()
        if step is None:
            break


if __name__=='__main__':
    try:
        if len(sys.argv)==1:
            serve()
        else:
            print(json.dumps(display(json.loads(Path(sys.argv[1]).read_text('utf-8-sig')))))
    except Exception as exc:
        print(json.dumps(dict(type='error',message=str(exc))),flush=True)
        sys.exit(1)
