"""Local Viz display synchronization for the offline GP12 cloud preview."""
import hashlib
import json
import math
from pathlib import Path
import sys


def workflow_hash(project):
    path = Path(project)
    if path.is_dir():
        candidates = [f for f in path.glob('*.viz') if f.is_file()]
        if len(candidates) != 1:
            raise ValueError('未找到唯一的 Viz 工程文件，显示同步未执行。')
        path = candidates[0]
    if not path.is_file() or path.suffix.lower() != '.viz':
        raise ValueError('无法核对 Viz 工程文件。')
    return hashlib.sha256(path.read_bytes()).hexdigest()


def near(a,b,tol=1e-6):
    return len(a)==len(b) and all(abs(x-y)<tol for x,y in zip(a,b))


def same_pose(a,b):
    return len(a)==len(b)==7 and near(a[:3],b[:3]) and (near(a[3:],b[3:]) or near(a[3:],[-x for x in b[3:]]))


def preview_tcp(fields):
    if not isinstance(fields,list) or len(fields)!=6 or not all(type(v) in (int,float) and math.isfinite(v) for v in fields):
        raise ValueError('预览 TCP 数据无效。')
    x,y,z,r,p,w=fields
    ca,cb,cc=[math.cos(math.radians(t)/2) for t in (r,p,w)]
    sa,sb,sc=[math.sin(math.radians(t)/2) for t in (r,p,w)]
    return [x/1000,y/1000,z/1000,ca*cb*cc+sa*sb*sc,sa*cb*cc-ca*sb*sc,
            ca*sb*cc+sa*cb*sc,ca*cb*sc-sa*sb*cc]


def controller_state(reader):
    reader.guard()
    cfg=reader.call('getRobotConfig')
    geom=reader.call('getRobotGeometry')
    if cfg.get('robot_type')!='YASKAWA_GP12' or cfg.get('dof')!=6:
        raise ValueError('当前 Viz 机器人不是同型号的安川 GP12。')
    if reader.call('getExecutionState').get('running') is not False:
        raise ValueError('Viz 未处于停止状态。')
    if not same_pose(geom['robot_base_pose'],[0,0,0,1,0,0,0]):
        raise ValueError('Viz 基座并非此预览使用的单位位姿，无法核对显示。')
    return dict(project=reader.project,pid=reader.pid,service_port=reader.port,
                base=geom['robot_base_pose'],tool=cfg['current_tool_index'],tcp=cfg['tcp_in_flange'],
                joints=geom['joint_positions'],model=cfg['robot_type']),cfg


def project_point_candidates(items,model):
    matches=model=='YASKAWA_GP12'
    candidates=[]
    for point in items:
        name=point['name'] or '定点 '+str(point['task_id'])
        target=point['target']
        reason=''
        if not matches:
            reason='工程机器人 '+(model or '未确认')+'，本页是 GP12'
        elif point['global_variable']:
            reason='由变量提供'
        elif point['target_type']!=0:
            reason=point['semantic']+'，需另行核对工具或工件坐标'
        elif not isinstance(target,list) or len(target)!=6 or not all(
                type(v) in (int,float) and math.isfinite(v) for v in target):
            reason='关节数据无效'
        candidates.append(dict(name=name,label=f"{point['path']} · #{point['task_id']}",reason=reason,
            joints_deg=None if reason else [math.degrees(v) for v in target]))
    return candidates


def read_project_points(repo, filename):
    """Return static fixed targets for user selection without editing the project."""
    sys.path.insert(0,str(Path(repo)/'程序'))
    from scene_project_reader import document
    from viz_scene_reader import points
    path=Path(filename)
    if not path.is_file() or path.suffix.lower()!='.viz':
        raise ValueError('请选择已保存的 .viz 工程。')
    project=document(path)
    robots=project.get('robots',[])
    model=robots[0].get('robot_type','') if len(robots)==1 else ''
    candidates=project_point_candidates(points(project),model)
    return dict(ready=True,points=candidates,
        message=f'已保存文件 · {path.name} · {len(candidates)} 个定点。请勾选要导入的点。')


def read_current_points():
    from viz_scene_reader import Reader, UnsupportedVizFunction
    reader=Reader()
    try:
        reader.attach('',minimal=True)
        try:
            model=reader.call('getRobotConfig').get('robot_type','')
        except UnsupportedVizFunction:
            model=''
        items,warning=reader.workflow_points()
        reader.guard()
        if not reader.project:
            raise ValueError('未取得当前 Viz 工程。')
        candidates=project_point_candidates(items,model)
        message=f'当前 Viz · {Path(reader.project).name} · {len(candidates)} 个定点。请勾选要导入的点。'
        if warning:
            message+=' '+warning
        return dict(ready=True,points=candidates,message=message)
    finally:
        reader.close()


def run(repo, suite, request):
    if request['op']=='project_points':
        return read_project_points(repo,request['path'])
    sys.path.insert(0,str(Path(suite)/'Communication Component/src'))
    sys.path.insert(0,str(Path(repo)/'程序'))
    if request['op']=='current_points':
        return read_current_points()
    from robot_pose_bridge import Reader, rpc, valid_joints
    source=Reader()
    try:
        op=request['op']
        if op=='read':
            source.attach('',minimal=True)
            snap,_=controller_state(source)
            snap['digest']=workflow_hash(snap['project'])
            return dict(ready=True,snapshot=snap,tool=snap['tcp'],message='Viz GP12 已核对 · 停止 · 工具 '+str(snap['tool']))
        if op!='sync':
            raise ValueError('不支持此请求。')
        before=request['snapshot']
        source.attach(before['project'],pid=before['pid'],port=before['service_port'],minimal=True)
        snap,cfg=controller_state(source)
        digest=workflow_hash(snap['project'])
        if digest!=before['digest'] or not same_pose(snap['base'],before['base']) or snap['tool']!=before['tool'] or not same_pose(snap['tcp'],before['tcp']):
            raise ValueError('Viz 工程、基座或工具有变化，请重新读取。')
        if not near(snap['joints'],before['joints']):
            raise ValueError('Viz 当前显示姿态已变化，请重新读取。')
        frame=request['frame']
        if frame not in ('tcp','flange'):
            raise ValueError('请指定 TCP 或法兰。')
        if frame=='tcp' and not same_pose(preview_tcp(request['tcp']),snap['tcp']):
            raise ValueError('预览 TCP 与 Viz 工具不一致，请采用 Viz 工具后重新预览。')
        degrees=request['joints_deg']
        if not isinstance(degrees,list) or len(degrees)!=6 or not all(type(x) in (int,float) and math.isfinite(x) for x in degrees):
            raise ValueError('预览六轴数据无效。')
        axes=valid_joints([math.radians(x) for x in degrees],cfg)
        source.guard()
        if source.call('getExecutionState').get('running') is not False:
            raise ValueError('Viz 执行状态已变化。')
        rpc(source,'setJointPositions',{'joint_positions':axes})
        current=source.call('getRobotGeometry')['joint_positions']
        if not near(current,axes):
            raise ValueError('Viz 显示关节读回不一致。')
        if workflow_hash(snap['project'])!=digest:
            raise ValueError('显示同步期间检测到工程文件变化，请核对。')
        snap.update(digest=digest,joints=current)
        return dict(ready=True,snapshot=snap,tool=snap['tcp'],message='Viz 六轴显示姿态读回一致，工程摘要一致。')
    finally:
        source.close()


if __name__=='__main__':
    try:
        request=json.loads(Path(sys.argv[1]).read_text("utf-8-sig"))
        repo=Path(__file__).resolve().parent.parent
        print(json.dumps(run(repo,request['suite'],request),ensure_ascii=True))
    except Exception as exc:
        print(json.dumps(dict(type='error',ready=False,message=str(exc)),ensure_ascii=True))
        sys.exit(2)
