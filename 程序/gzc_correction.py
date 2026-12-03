"""MECH-GZC correction math for Vision. No camera, robot, PLC or network actions.

All global poses: metres, robot base, [x,y,z,qw,qx,qy,qz].
tool_in_flange is the TCP frame relative to the flange, NOT a base-frame pose.
"""
import math
import json
from pathlib import Path

def matrix(p):
    p=[float(v) for v in p]
    if len(p)!=7 or not all(math.isfinite(v) for v in p): raise ValueError('Pose requires seven finite values.')
    q=p[3:];scale=max(abs(v) for v in q)
    if scale==0: raise ValueError('Zero quaternion.')
    q=[v/scale for v in q];n=math.sqrt(sum(v*v for v in q));w,x,y,z=[v/n for v in q]
    return [[1-2*(y*y+z*z),2*(x*y-z*w),2*(x*z+y*w),p[0]],
            [2*(x*y+z*w),1-2*(x*x+z*z),2*(y*z-x*w),p[1]],
            [2*(x*z-y*w),2*(y*z+x*w),1-2*(x*x+y*y),p[2]],
            [0.,0.,0.,1.]]

def mul(a,b):return [[sum(a[i][k]*b[k][j] for k in range(4)) for j in range(4)] for i in range(4)]
def inverse(a):return [[a[j][i] for j in range(3)]+[-sum(a[k][i]*a[k][3] for k in range(3))] for i in range(3)]+[[0.,0.,0.,1.]]

def pose(a):
    if not all(math.isfinite(v) for row in a for v in row):raise ValueError('Non-finite correction result; check input units and magnitudes.')
    trace=sum(a[i][i] for i in range(3))
    if trace>0:
        s=math.sqrt(trace+1)*2;q=[s/4,(a[2][1]-a[1][2])/s,(a[0][2]-a[2][0])/s,(a[1][0]-a[0][1])/s]
    else:
        i=max(range(3),key=lambda i:a[i][i])
        if i==0:
            s=math.sqrt(max(0,1+a[0][0]-a[1][1]-a[2][2]))*2;q=[(a[2][1]-a[1][2])/s,s/4,(a[0][1]+a[1][0])/s,(a[0][2]+a[2][0])/s]
        elif i==1:
            s=math.sqrt(max(0,1+a[1][1]-a[0][0]-a[2][2]))*2;q=[(a[0][2]-a[2][0])/s,(a[0][1]+a[1][0])/s,s/4,(a[1][2]+a[2][1])/s]
        else:
            s=math.sqrt(max(0,1+a[2][2]-a[0][0]-a[1][1]))*2;q=[(a[1][0]-a[0][1])/s,(a[0][2]+a[2][0])/s,(a[1][2]+a[2][1])/s,s/4]
    n=math.sqrt(sum(v*v for v in q));sign=1 if q[0]>=0 else -1
    return [a[i][3] for i in range(3)]+[sign*v/n for v in q]

def single(values,name):
    if len(values)!=1: raise ValueError(name+' requires exactly one Pose.')
    return matrix(values[0])

def gzc_dual_correct(reference_photo_flange,reference_object,reference_slot,reference_place_flange,current_photo_flange,current_object,current_slots):
    """7 Pose[] -> 1 Pose[] of corrected FLANGE poses. Empty slots -> empty output."""
    f0=single(reference_photo_flange,'reference_photo_flange');o0=single(reference_object,'reference_object')
    s0=single(reference_slot,'reference_slot');p0=single(reference_place_flange,'reference_place_flange')
    f=single(current_photo_flange,'current_photo_flange');o=single(current_object,'current_object')
    h0=mul(inverse(f0),o0);h=mul(inverse(f),o);k=mul(mul(inverse(s0),p0),h0)
    return [pose(mul(mul(matrix(s),k),inverse(h))) for s in current_slots]

def gzc_fixed_correct(reference_photo_flange,reference_object,current_photo_flange,current_object,reference_place_flanges):
    """5 Pose[] -> 1 Pose[] of corrected FLANGE poses, for fixed placement targets."""
    h0=mul(inverse(single(reference_photo_flange,'reference_photo_flange')),single(reference_object,'reference_object'))
    h=mul(inverse(single(current_photo_flange,'current_photo_flange')),single(current_object,'current_object'))
    return [pose(mul(mul(matrix(p),h0),inverse(h))) for p in reference_place_flanges]

def flange_to_tcp(flange_poses,tool_in_flange):
    """2 Pose[] -> 1 Pose[] of TCP poses. tool_in_flange contains one LOCAL pose."""
    tool=single(tool_in_flange,'tool_in_flange')
    return [pose(mul(matrix(p),tool)) for p in flange_poses]

def tcp_to_flange(tcp_poses,tool_in_flange):
    """2 Pose[] -> flange Pose[]. LOCAL TCP-in-flange must be explicit."""
    tool=inverse(single(tool_in_flange,'tool_in_flange'))
    return [pose(mul(matrix(p),tool)) for p in tcp_poses]

def gzc_dual_tcp(reference_photo_tcp,reference_object,reference_slot,reference_place_tcp,current_photo_tcp,current_object,current_slots):
    """7 Pose[] -> corrected TCP Pose[]. Never connect to a workpiece-pose consumer."""
    return gzc_dual_correct(reference_photo_tcp,reference_object,reference_slot,reference_place_tcp,current_photo_tcp,current_object,current_slots)

def gzc_fixed_tcp(reference_photo_tcp,reference_object,current_photo_tcp,current_object,reference_place_tcps):
    """5 Pose[] -> corrected TCP Pose[]. All captures must use the same tool frame."""
    return gzc_fixed_correct(reference_photo_tcp,reference_object,current_photo_tcp,current_object,reference_place_tcps)

def gzc_target_workpieces(reference_photo_tcp,reference_object,reference_slot,reference_place_tcp,current_slots):
    """5 Pose[] -> target WORKPIECE poses. Viz must hold the measured current grasp relation."""
    h0=mul(inverse(single(reference_photo_tcp,'reference_photo_tcp')),single(reference_object,'reference_object'))
    k=mul(mul(inverse(single(reference_slot,'reference_slot')),single(reference_place_tcp,'reference_place_tcp')),h0)
    return [pose(mul(matrix(s),k)) for s in current_slots]

def _snapshot():
    data=json.loads(Path(__file__).with_name('correction_inputs.json').read_text(encoding='utf-8-sig'))
    if data.get('translation_unit')!='m' or data.get('coordinate_frame')!='robot_base':raise ValueError('Snapshot must declare metres and robot_base.')
    return data

def snapshot_dual_inputs():
    """No inputs -> seven Pose[] outputs, read ONLY the explicitly exported offline snapshot."""
    return _dual_ports(_snapshot())

def _dual_ports(c):
    return tuple([[c[key]] for key in ('reference_photo_flange','reference_object','reference_slot','reference_place_flange','current_photo_flange','current_object')]+[c['current_slots']])

def snapshot_fixed_inputs():
    """No inputs -> five Pose[] outputs for an offline fixed-target snapshot."""
    return _fixed_ports(_snapshot())

def _fixed_ports(c):
    return tuple([[c[key]] for key in ('reference_photo_flange','reference_object','current_photo_flange','current_object')]+[c.get('fixed_place_flanges') or [c['reference_place_flange']]])

def snapshot_tool_in_flange():
    c=_snapshot()
    if not c.get('tool_in_flange'):raise ValueError('No TCP-in-flange configuration. Do not treat flange as TCP.')
    return [c['tool_in_flange']]

def preview_snapshot_flange():
    """No input -> one Pose[] output. Offline snapshot only; no image acquisition."""
    c=_snapshot()
    result=_run_snapshot(c)
    if c.get('robot_pose_type','flange')=='tcp':
        if not c.get('tool_in_flange'):raise ValueError('TCP input needs an explicit local tool transform to output flange.')
        return tcp_to_flange(result,[c['tool_in_flange']])
    return result

def _run_snapshot(c):
    return gzc_fixed_correct(*_fixed_ports(c)) if c.get('mode')=='fixed' else gzc_dual_correct(*_dual_ports(c))

def preview_snapshot_tcp():
    """No input -> one TCP Pose[] output. Offline snapshot only."""
    c=_snapshot()
    if c.get('robot_pose_type','flange')=='tcp':return _run_snapshot(c)
    if not c.get('tool_in_flange'):raise ValueError('No TCP-in-flange configuration.')
    return flange_to_tcp(_run_snapshot(c),[c['tool_in_flange']])
