"""Select existing Viz scene geometry, then explicitly apply one reviewed pose.

Never saves a project, creates an object, starts a task, moves a robot or writes IO.
Meshes retain their native scene-object local origin and metres.
"""
import hashlib,json,math,struct,sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
from viz_scene_reader import Reader,normalized,mesh_token
from gzc_correction import matrix,mul,inverse,pose

def same(a,b,tol=1e-7):
    return max(abs(x-y) for ra,rb in zip(matrix(a),matrix(b)) for x,y in zip(ra,rb))<=tol

def validated(p):
    if not isinstance(p,list) or len(p)!=7 or any(isinstance(x,bool) or not isinstance(x,(int,float)) or not math.isfinite(x) for x in p):raise ValueError('位姿需要7个有限数值（m / qw qx qy qz）。')
    if abs(sum(x*x for x in p[3:])-1)>.001:raise ValueError('四元数不是单位四元数。')
    return p

def world_pose(obj):
    if 'pose_in_world' not in obj:raise ValueError('当前 Viz 没有返回物体世界位姿，不能推测父坐标转换。')
    return validated(obj['pose_in_world'])

def source(r):return dict(pid=r.pid,created=r.created,project=r.project,service_port=getattr(r,'port',0))

def attach(r,s):
    if not s or not s.get('pid') or not s.get('project'):raise ValueError('缺少已选择的 Viz 工程来源。')
    r.attach(s['project'],int(s['pid']),port=int(s.get('service_port',0)),minimal=True)
    if s.get('created') is not None and s['created']!=r.created:raise ValueError('Viz 进程已重新启动，请重新点选物体。')
    if normalized(s['project'])!=normalized(r.project):raise ValueError('Viz 工程已变化。')
    r.guard()

def stopped(r):
    r.guard()
    if r.call('getExecutionState').get('running') is not False:raise ValueError('请先停止 Viz 工程，再选择或更新物体位姿。')

def objects(r,guid):
    rows=r.call('getSceneObjects').get('scene_objects',[])
    matches=[o for o in rows if o.get('guid')==guid]
    if len(matches)!=1:raise ValueError('目标物体已删除或编号不唯一，请重新点选。')
    return rows,matches[0]

def geometry(r,obj):
    if obj.get('3dobj_type')=='cuboid' and obj.get('half_lengths'):
        h=obj['half_lengths']
        if len(h)!=3 or any(isinstance(x,bool) or not isinstance(x,(int,float)) or not math.isfinite(x) or x<=0 for x in h):raise ValueError('方块尺寸无效。')
        v=[x for z in (-1,1) for y in (-1,1) for a in (-1,1) for x in (a*h[0],y*h[1],z*h[2])]
        idx=[0,2,3,0,3,1,4,5,7,4,7,6,0,1,5,0,5,4,2,6,7,2,7,3,0,4,6,0,6,2,1,3,7,1,7,5]
    else:
        mesh=r.call('getSceneObjectMesh',{'guid':obj['guid']},timeout=30)
        v,idx=mesh.get('vertices',[]),mesh.get('indices',[])
    if not v or not idx or len(v)%3 or len(idx)%3 or any(isinstance(x,bool) or not isinstance(x,(int,float)) or not math.isfinite(x) for x in v):raise ValueError('这个物体没有可用于匹配的三角模型；分组节点请点具体子物体。')
    if any(isinstance(i,bool) or not isinstance(i,(int,float)) or int(i)!=i or i<0 or i>=len(v)//3 for i in idx):raise ValueError('Viz 模型三角形索引无效。')
    idx=[int(i) for i in idx]
    shape={k:obj.get(k) for k in ('3dobj_type','model_name','model_scale','scale','geometry','half_lengths')}
    digest=hashlib.sha256(json.dumps(dict(vertices=v,indices=idx,shape=shape),sort_keys=True,separators=(',',':')).encode()).hexdigest()
    return v,idx,digest,mesh_token(v,idx,shape)

def write_stl(path,v,idx):
    path.parent.mkdir(parents=True,exist_ok=True)
    with path.open('wb') as stream:
        stream.write(b'MECH-GZC Viz local origin / metres'.ljust(80,b'\0'));stream.write(struct.pack('<I',len(idx)//3))
        try:
            import numpy as np
        except ImportError:
            np = None
        if np is not None:
            vertices=np.asarray(v,dtype=np.float64).reshape(-1,3)
            faces=np.asarray(idx,dtype=np.int64).reshape(-1,3)
            record=np.zeros(len(faces),dtype=[('normal','<f4',(3,)),('vertices','<f4',(3,3)),('attribute','<u2')])
            tri=vertices[faces]
            n=np.cross(tri[:,1]-tri[:,0],tri[:,2]-tri[:,0]);length=np.linalg.norm(n,axis=1)
            valid=length>0;n[valid]/=length[valid,None]
            record['normal']=n;record['vertices']=tri
            stream.write(record.tobytes())
            return
        for i in range(0,len(idx),3):
            points=[v[3*n:3*n+3] for n in idx[i:i+3]]
            ab=[points[1][j]-points[0][j] for j in range(3)];ac=[points[2][j]-points[0][j] for j in range(3)]
            normal=[ab[1]*ac[2]-ab[2]*ac[1],ab[2]*ac[0]-ab[0]*ac[2],ab[0]*ac[1]-ab[1]*ac[0]];length=math.sqrt(sum(x*x for x in normal))
            if length:normal=[x/length for x in normal]
            stream.write(struct.pack('<12fH',*(normal+sum(points,[])),0))

def parent_world(obj):
    return mul(matrix(world_pose(obj)),inverse(matrix(validated(obj.get('pose')))))

def descriptor(r,obj,digest):
    return dict(source=source(r),guid=obj['guid'],name=obj.get('name','场景物体'),parent_guid=obj.get('parent_guid'),
                shape_sha256=digest,pose_world=world_pose(obj),
                pose_local=validated(obj.get('pose')),coordinate_frame='viz_scene_object_local',unit='m')

def rpc_pose(r,guid,local):
    from unified_service.json_msg_defs_pb2 import Request
    raw=r.stub.call(Request(msg=json.dumps(dict(function='setSceneObject',guid=guid,pose=local))),timeout=8).msg
    result=json.loads(raw) if raw else {}
    if result is False or isinstance(result,dict) and result.get('ok') is False:raise ValueError('Viz 拒绝本次位姿更新。')

def source_stl(project, obj):
    path=obj.get('model_path')
    if not isinstance(path,str) or not path or Path(path).suffix.lower()!='.stl':
        raise ValueError('该 Viz 物体未报告可核对的原始 STL。')
    project=Path(project).resolve(strict=True)
    if not project.is_dir():
        project=project.parent
    original=(project/path).resolve(strict=True)
    if not original.is_relative_to(project) or not original.is_file():
        raise ValueError('原始 STL 不在当前 Viz 工程内，不能原位替换。')
    return original

def execute(q,r=None,writer=None):
    r=r or Reader();writer=writer or rpc_pose
    try:
        action=q.get('action');binding=q.get('binding') or {}
        attach(r,q.get('source') if action=='select' else binding.get('source'))
        if action=='apply':stopped(r)
        guid=q.get('guid') if action=='select' else binding.get('guid')
        if action=='source_stl':
            stopped(r)
            _,obj=objects(r,guid)
            if obj.get('name')!=binding.get('name'):
                raise ValueError('Viz 物体标识已变化，请重新点选。')
            original=source_stl(r.project,obj)
            r.guard()
            return dict(stl=str(original))
        if action=='display_mesh':
            _,obj=objects(r,guid)
            if obj.get('name')!=binding.get('name'):
                raise ValueError('Viz 物体标识已变化，请重新点选。')
            item=r.object_mesh(obj,q.get('known_mesh_token'))
            r.guard()
            if item is None:
                raise ValueError('所选物体没有可显示的网格。')
            return dict(item=item)
        rows,obj=objects(r,guid);v,idx,digest,token=geometry(r,obj)
        if action=='select':
            path=Path(q['cache'])/(hashlib.sha256((normalized(r.project)+'|'+guid).encode()).hexdigest()[:16]+'_'+digest[:16]+'.stl')
            write_stl(path,v,idx);r.guard()
            current=objects(r,guid)[1]
            if not same(current['pose'],obj['pose']):raise ValueError('读取模型期间物体位姿改变，请重新点选。')
            b=descriptor(r,current,digest);b.update(mesh_token=token,stl=str(path),stl_sha256=hashlib.sha256(path.read_bytes()).hexdigest())
            return dict(binding=b,stl=str(path),robot_base_world=validated(r.call('getRobotGeometry')['robot_base_pose']),triangles=len(idx)//3)
        if action not in ('review','apply'):raise ValueError('未知请求。')
        if digest!=binding.get('shape_sha256'):raise ValueError('Viz 物体的模型、尺寸或缩放已变化，请重新点选后匹配。')
        stl=Path(binding.get('stl',''))
        if not stl.is_file() or hashlib.sha256(stl.read_bytes()).hexdigest()!=binding.get('stl_sha256'):raise ValueError('匹配使用的模型缓存已变化，请重新点选。')
        target_base=validated(q.get('target_base'))
        base=validated(r.call('getRobotGeometry')['robot_base_pose'])
        target_world=pose(mul(matrix(base),matrix(target_base)))
        parent=parent_world(obj);local=pose(mul(inverse(parent),matrix(target_world)))
        current=descriptor(r,obj,digest)
        if action=='review':
            review=dict(binding=current,before_world=current['pose_world'],before_local=current['pose_local'],parent_world=pose(parent),base_world=base,target_base=target_base,target_world=target_world,target_local=local,
                        children=sum(o.get('parent_guid')==guid for o in rows))
            return dict(review=review,message='只预览本物体位姿变化，尚未写入 Viz。')
        review=q.get('review') or {}
        previous=review.get('binding') or {}
        if previous.get('guid')!=guid or previous.get('source')!=source(r) or previous.get('shape_sha256')!=digest:raise ValueError('预览与目标物体来源不一致，请重新预览。')
        if previous.get('parent_guid')!=obj.get('parent_guid') or not same(review.get('before_local'),obj['pose']) or not same(review.get('before_world'),current['pose_world']) or not same(review.get('parent_world'),pose(parent)) or not same(review.get('base_world'),base):raise ValueError('预览后物体、父节点或机器人基座已变化，请重新预览。')
        if not same(review.get('target_base'),target_base) or not same(review.get('target_world'),target_world):raise ValueError('匹配结果已改变，请重新预览。')
        stopped(r)
        # Exactly one property write. Never rollback/retry a timed-out request.
        try:
            writer(r,guid,local);r.guard()
            updated=objects(r,guid)[1]
        except Exception as ex:
            raise ValueError('已发送一次位姿更新请求，结果未确认；请查看实际场景，不会自动重发。'+str(ex)) from ex
        if not same(world_pose(updated),target_world,2e-6):raise ValueError('已发送一次，但 Viz 位姿读回未确认。请查看实际场景；不会自动重发。')
        new=descriptor(r,updated,digest);new.update(stl=str(stl),stl_sha256=binding['stl_sha256'])
        return dict(binding=new,confirmed=True,before_world=review['before_world'],after_world=new['pose_world'],project_saved=False,message='已更新所选物体位姿，读回已确认。工程尚未保存。')
    finally:r.close()

if __name__=='__main__':
    try:
        q=json.loads(Path(sys.argv[1]).read_text('utf-8-sig'));print(json.dumps(dict(type='result',**execute(q)),ensure_ascii=True),flush=True)
    except Exception as ex:
        print(json.dumps(dict(type='error',message=str(ex)),ensure_ascii=True),flush=True);sys.exit(1)
