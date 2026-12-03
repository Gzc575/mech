"""Separate whole-body convex hull; never modify the original camera model."""
import hashlib,json,math,os,uuid,sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))

def valid_collision(path):
    try:
        vertices=[];faces=[]
        for line in Path(path).read_text('utf-8-sig').splitlines():
            if line.startswith('v '):
                point=list(map(float,line.split()[1:]));
                if len(point)!=3 or not all(math.isfinite(x) for x in point):return False
                vertices.append(point)
            elif line.startswith('f '):faces.append([int(x.split('/')[0]) for x in line.split()[1:]])
        return len(vertices)>=4 and len(faces)>=4 and all(len(f)>=3 and all(0<i<=len(vertices) for i in f) for f in faces)
    except (OSError,ValueError,UnicodeError):return False

def ensure_collision(visual,collision,cache):
    visual=Path(visual);collision=Path(collision)
    if valid_collision(collision):
        return collision,False
    if sys.version_info[:2]!=(3,12):
        import subprocess
        python=Path(__file__).resolve().parents[1]/'定位运行环境/python.exe'
        result=subprocess.run([str(python),'-I','-X','utf8','-B',str(Path(__file__).resolve()),str(visual),str(collision),str(cache)],capture_output=True,text=True,encoding='utf8',timeout=120,creationflags=getattr(subprocess,'CREATE_NO_WINDOW',0))
        if result.returncode:raise ValueError('生成相机整体凸包失败：'+result.stderr[-1000:])
        data=json.loads(result.stdout.strip().splitlines()[-1]);return Path(data['path']),bool(data['generated'])
    from gzc_geometry import load
    o3d=load()
    import numpy as np
    if visual.suffix.lower()=='.dae':
        import xml.etree.ElementTree as ET
        tree=ET.parse(visual);root=tree.getroot();ns={'c':root.tag.split('}')[0][1:]}
        unit=root.find('c:asset/c:unit',ns);scale=float(unit.get('meter','1')) if unit is not None else 1
        up=root.findtext('c:asset/c:up_axis',default='Y_UP',namespaces=ns)
        if up!='Z_UP':raise ValueError('相机 DAE 不是 Z_UP，需先确认导入轴向，再生成碰撞模型。')
        if not math.isfinite(scale) or scale<=0:raise ValueError('DAE 单位无效。')
        geometries={}
        for geometry in root.findall('c:library_geometries/c:geometry',ns):
            mesh=geometry.find('c:mesh',ns)
            if mesh is None:continue
            vertices=mesh.find('c:vertices',ns)
            if vertices is None:continue
            position=next((x for x in vertices if x.get('semantic')=='POSITION'),None)
            if position is None:continue
            source=next(x for x in mesh.findall('c:source',ns) if '#'+x.get('id','')==position.get('source'))
            accessor=source.find('c:technique_common/c:accessor',ns)
            array=source.find('c:float_array',ns)
            values=np.fromstring(array.text or '',sep=' ');stride=int(accessor.get('stride','3'));offset=int(accessor.get('offset','0'));count=int(accessor.get('count','0'))
            if stride<3 or count<1 or offset+count*stride>len(values):raise ValueError('DAE 顶点数组无效。')
            geometries['#'+geometry.get('id')]=values[offset:offset+count*stride].reshape(-1,stride)[:,:3]
        points=[]
        def visit(node,parent):
            transform=np.eye(4)
            for item in node:
                kind=item.tag.rsplit('}',1)[-1]
                if kind not in ('matrix','translate','rotate','scale'):continue
                values=np.fromstring(item.text or '',sep=' ');local=np.eye(4)
                if kind=='matrix':local=values.reshape(4,4).T
                elif kind=='translate':local[:3,3]=values
                elif kind=='scale':local[:3,:3]=np.diag(values)
                else:
                    axis=values[:3];norm=np.linalg.norm(axis)
                    if norm<1e-15:raise ValueError('DAE 旋转轴无效。')
                    axis=axis/norm;x,y,z=axis;angle=np.deg2rad(values[3]);cross=np.array([[0,-z,y],[z,0,-x],[-y,x,0]])
                    local[:3,:3]=np.eye(3)*np.cos(angle)+(1-np.cos(angle))*np.outer(axis,axis)+np.sin(angle)*cross
                transform=transform@local
            world=parent@transform
            if node.find('c:instance_controller',ns) is not None or node.find('c:instance_node',ns) is not None:raise ValueError('相机 DAE 含未支持的骨骼或实例引用，请先转换模型。')
            for instance in node.findall('c:instance_geometry',ns):
                v=geometries[instance.get('url')];points.append((v@world[:3,:3].T+world[:3,3])*scale)
            for child in node.findall('c:node',ns):visit(child,world)
        active=root.find('c:scene/c:instance_visual_scene',ns)
        scene=next((s for s in root.findall('c:library_visual_scenes/c:visual_scene',ns) if active is not None and '#'+s.get('id','')==active.get('url')),None)
        if scene is None:raise ValueError('DAE 缺少有效场景。')
        for node in scene.findall('c:node',ns):visit(node,np.eye(4))
        if not points:raise ValueError('DAE 没有可用相机顶点。')
        vertices=np.concatenate(points)
    else:
        mesh=o3d.io.read_triangle_mesh(str(visual));vertices=np.asarray(mesh.vertices)
    if len(vertices)<4 or not np.isfinite(vertices).all():raise ValueError('相机外形无法生成三维碰撞凸包。')
    cloud=o3d.geometry.PointCloud(o3d.utility.Vector3dVector(vertices));hull,_=cloud.compute_convex_hull()
    v=np.asarray(hull.vertices);f=np.asarray(hull.triangles).copy();center=v.mean(0)
    normals=np.cross(v[f[:,1]]-v[f[:,0]],v[f[:,2]]-v[f[:,0]]);flip=(normals*(v[f[:,0]]-center)).sum(1)<0;f[flip]=f[flip][:,[0,2,1]]
    normals=np.cross(v[f[:,1]]-v[f[:,0]],v[f[:,2]]-v[f[:,0]]);normals/=np.linalg.norm(normals,axis=1)[:,None];limits=(normals*v[f[:,0]]).sum(1)
    tolerance=max(float(np.ptp(vertices,axis=0).max())*1e-8,1e-10)
    for start in range(0,len(vertices),1024):
        if np.max(vertices[start:start+1024]@normals.T-limits)>tolerance:raise ValueError('整体凸包未包覆相机外形，未开启碰撞。')
    folder=Path(cache);folder.mkdir(parents=True,exist_ok=True)
    key=hashlib.sha256(visual.read_bytes()+b'camera-whole-hull-v1').hexdigest();target=folder/(key+'.obj')
    lines=['# mmind_convex 2.2.0-dev-03-20 1','o camera_whole_hull']+['v '+' '.join(format(float(x),'.17g') for x in p) for p in v]+['f '+' '.join(str(int(x)+1) for x in t) for t in f]
    stage=target.with_suffix('.tmp-'+uuid.uuid4().hex);stage.write_text('\n'.join(lines)+'\n',encoding='utf8');os.replace(stage,target)
    return target,True

if __name__=='__main__':
    path,generated=ensure_collision(*sys.argv[1:4]);print(json.dumps(dict(path=str(path),generated=generated)))
