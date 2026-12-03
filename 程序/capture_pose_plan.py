"""Geometry-only camera/fixture pose proposals. No device or Viz calls.

All transforms use metres, quaternion wxyz, robot-base coordinates. These are
pose candidates only: IK, camera FOV, collisions and connecting paths are not
validated by this module. A quick changer/extension belongs to flange->object,
not to an assumed TCP offset.
"""
import json, math, sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
from gzc_correction import matrix, inverse, mul, pose

def transform_point(transform,point):
    return [sum(transform[i][j]*point[j] for j in range(3))+transform[i][3] for i in range(3)]

def orbit(camera,pivot,x_deg,y_deg):
    """Rotate around the target pivot along the reference camera's X/Y axes."""
    x=math.radians(x_deg)/2;y=math.radians(y_deg)/2
    rx=matrix([0,0,0,math.cos(x),math.sin(x),0,0])
    ry=matrix([0,0,0,math.cos(y),0,math.sin(y),0])
    axes=[row[:] for row in camera]
    for i in range(3):axes[i][3]=pivot[i]
    return mul(mul(axes,mul(ry,rx)),inverse(axes))

def generate(config):
    mode=config.get('mode','eth')
    if mode not in ('eth','eih'):raise ValueError('相机安装方式必须是 ETH 或 EIH。')
    cal=config['calibration']
    if cal.get('mode')!=('fixed' if mode=='eth' else 'hand'):
        raise ValueError('所选安装方式与工程外参不一致，请切换到对应工程。')
    camera=cal['matrix']
    # Validate SE(3) input; do not silently accept reflection/scaling/transposed calibration.
    validate_transform(camera)
    current=matrix(config['current_flange_base']);tool=matrix(config['tcp_in_flange'])
    object_base=matrix(config['object_base'])
    pivot_local=config.get('pivot_local',[0,0,0])
    if len(pivot_local)!=3 or not all(isinstance(v,(int,float)) and not isinstance(v,bool) and math.isfinite(v) for v in pivot_local):
        raise ValueError('模型旋转中心需要三个有限数字，单位 m。')
    angle=config.get('angle_deg',10)
    if isinstance(angle,bool) or not isinstance(angle,(int,float)) or not math.isfinite(angle) or not 0<angle<90:
        raise ValueError('本功能生成局部拍照候选，角度须大于 0 且小于 90°。')
    if mode=='eth':
        capture=matrix(config['capture_flange_base'])
        relation=mul(inverse(capture),object_base)
        reference_object=mul(current,relation)
        reference_camera=camera
    else:
        relation=None
        reference_object=object_base
        reference_camera=mul(current,camera)
    pivot=transform_point(reference_object,pivot_local)
    offsets=[('参考姿态',0,0),('绕相机 X 正向',angle,0),('绕相机 X 反向',-angle,0),
             ('绕相机 Y 正向',0,angle),('绕相机 Y 反向',0,-angle)]
    if config.get('diagonals',False):
        offsets += [('斜向 %s/%s'%('+' if x>0 else '-','+' if y>0 else '-'),x,y)
                    for x in (angle,-angle) for y in (angle,-angle)]
    rows=[]
    for index,(name,x,y) in enumerate(offsets):
        delta=orbit(reference_camera,pivot,x,y)
        if mode=='eth':
            flange=mul(delta,current);obj=mul(flange,relation);cam=reference_camera
        else:
            cam=mul(delta,reference_camera);flange=mul(cam,inverse(camera));obj=reference_object
        rows.append(dict(index=index,name=name,x_deg=x,y_deg=y,flange_base=pose(flange),
                         tcp_base=pose(mul(flange,tool)),object_base=pose(obj),camera_base=pose(cam),
                         pivot_in_camera=transform_point(inverse(cam),pivot),
                         reachable=None,collision_checked=False,connecting_path_checked=False,fov_checked=False))
    return dict(schema='mech-gzc-capture-pose-plan/v1',mode=mode,translation_unit='m',
                quaternion_order='wxyz',coordinate_frame='robot_base',pivot_local=pivot_local,pivot_base=pivot,
                object_in_flange=pose(relation) if relation is not None else None,rows=rows,
                status='pose_candidates_only',physical_execution_supported=False,
                note='候选位姿不是已验证的运动轨迹；不会连接设备、移动机器人或触发拍照。')

def validate_transform(value):
    if not isinstance(value,list) or len(value)!=4 or any(not isinstance(row,list) or len(row)!=4 for row in value):
        raise ValueError('外参需要 4×4 矩阵。')
    if any(isinstance(v,bool) or not isinstance(v,(int,float)) or not math.isfinite(v) for row in value for v in row):
        raise ValueError('外参含无效数值。')
    if max(abs(value[3][i]-(1 if i==3 else 0)) for i in range(4))>1e-6:
        raise ValueError('外参最后一行无效。')
    if max(abs(sum(value[k][i]*value[k][j] for k in range(3))-(1 if i==j else 0)) for i in range(3) for j in range(3))>1e-4:
        raise ValueError('外参旋转部分不是正交矩阵。')
    a=value
    det=a[0][0]*(a[1][1]*a[2][2]-a[1][2]*a[2][1])-a[0][1]*(a[1][0]*a[2][2]-a[1][2]*a[2][0])+a[0][2]*(a[1][0]*a[2][1]-a[1][1]*a[2][0])
    if abs(det-1)>1e-4:raise ValueError('外参包含镜像或缩放，不是有效的刚体变换。')

if __name__=='__main__':
    try:
        request=json.loads(Path(sys.argv[1]).read_text('utf-8-sig'));result=generate(request)
        destination=Path(sys.argv[2]);destination.write_text(json.dumps(result,ensure_ascii=False,indent=2),'utf8')
        print(json.dumps(dict(type='result',path=str(destination)),ensure_ascii=True),flush=True)
    except Exception as ex:
        print(json.dumps(dict(type='error',message=str(ex)),ensure_ascii=True),flush=True);sys.exit(1)
