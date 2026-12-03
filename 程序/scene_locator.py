"""STL-to-partial-scan registration. All numerical coordinates are metres.

Column-vector convention: T_parent_child maps child points into parent frame.
STL vertices retain their original CAD origin. No centre/scale fitting is used.
"""
import argparse
import itertools
import json
import math
import os
import re
import sys
import time
import tempfile
import shutil
import hashlib
from pathlib import Path

os.environ.setdefault('OMP_NUM_THREADS', '4')
sys.path.insert(0, str(Path(__file__).resolve().parent))
from gzc_storage import cache_path
from gzc_geometry import load
o3d = load()
import numpy as np


def emit(message):
    print(json.dumps({'message': message}, ensure_ascii=False), flush=True)


def rigid(value):
    a = np.asarray(value, dtype=float)
    if a.shape == (7,):
        q = a[3:]; n = np.linalg.norm(q)
        if not n > 1e-12: raise ValueError('四元数不能为零。')
        w,x,y,z = q / n
        r = [[1-2*(y*y+z*z),2*(x*y-z*w),2*(x*z+y*w)],
             [2*(x*y+z*w),1-2*(x*x+z*z),2*(y*z-x*w)],
             [2*(x*z-y*w),2*(y*z+x*w),1-2*(x*x+y*y)]]
        t = np.eye(4); t[:3,:3] = r; t[:3,3] = a[:3]; a = t
    if a.shape != (4,4) or not np.isfinite(a).all(): raise ValueError('位姿需为七数位姿或 4×4 矩阵。')
    if not np.allclose(a[3], [0,0,0,1], atol=1e-7) or not np.allclose(a[:3,:3].T@a[:3,:3], np.eye(3), atol=1e-5) or np.linalg.det(a[:3,:3]) < .999:
        raise ValueError('变换不是有效刚体位姿，不能包含缩放或镜像。')
    return a


def pose(t):
    r=t[:3,:3]; trace=np.trace(r)
    if trace > 0:
        s=math.sqrt(trace+1)*2; q=[s/4,(r[2,1]-r[1,2])/s,(r[0,2]-r[2,0])/s,(r[1,0]-r[0,1])/s]
    else:
        i=int(np.argmax(np.diag(r))); j=(i+1)%3; k=(i+2)%3
        s=math.sqrt(max(0,1+r[i,i]-r[j,j]-r[k,k]))*2
        q=[0.,0.,0.,0.];q[i+1]=s/4;q[0]=(r[k,j]-r[j,k])/s;q[j+1]=(r[j,i]+r[i,j])/s;q[k+1]=(r[k,i]+r[i,k])/s
    q=np.asarray(q);q/=np.linalg.norm(q)
    if q[0]<0:q=-q
    return np.r_[t[:3,3],q].tolist()


def euler(t):
    r=t[:3,:3]; y=math.asin(np.clip(-r[2,0],-1,1))
    if abs(math.cos(y))>1e-7:x,z=math.atan2(r[2,1],r[2,2]),math.atan2(r[1,0],r[0,0])
    else:x,z=math.atan2(-r[1,2],r[1,1]),0
    return np.degrees([x,y,z]).tolist()


def calibration(path):
    from camera_source import calibration as read_calibration
    return read_calibration(path)


def base_camera(cfg, cal):
    captured=(cfg.get('capture_snapshot') or {}).get('camera_capture',{})
    if cal.get('camera_serial') and captured.get('serial') and cal['camera_serial']!=captured['serial']:
        raise ValueError('本次相机序列号与外参不一致，请选择同一台相机的标定。')
    t=rigid(cal['matrix'])
    if cal['mode']=='fixed':return t
    snap=cfg.get('capture_snapshot')
    if not snap or not snap.get('paired'):raise ValueError('手上相机点云未配对拍照时的 Viz 位姿。请使用拍照按钮重新采集。')
    return rigid(snap['flange_in_base']) @ t


def kabsch(a,b):
    a=np.asarray(a,dtype=float);b=np.asarray(b,dtype=float)
    if a.shape!=b.shape or len(a)<3 or np.linalg.matrix_rank(a-a.mean(0),tol=1e-7)<2 or np.linalg.matrix_rank(b-b.mean(0),tol=1e-7)<2:
        raise ValueError('请选择至少三对不共线的对应点。')
    u,_,vh=np.linalg.svd((a-a.mean(0)).T@(b-b.mean(0)));r=vh.T@u.T
    if np.linalg.det(r)<0:vh[-1]*=-1;r=vh.T@u.T
    t=np.eye(4);t[:3,:3]=r;t[:3,3]=b.mean(0)-r@a.mean(0);return t


def cloud(x):
    p=o3d.geometry.PointCloud();p.points=o3d.utility.Vector3dVector(x);return p


def selected_cloud(xyz,region):
    """Use the exact view frustum, not an axis-aligned bounding box."""
    if not region:return xyz
    origin=np.asarray(region['origin'],float);basis=np.asarray([region['right'],region['up'],region['forward']],float)
    limits=np.asarray(region['slopes'],float)
    if origin.shape!=(3,) or basis.shape!=(3,3) or limits.shape!=(4,) or not np.isfinite(np.r_[origin,basis.reshape(-1),limits]).all():raise ValueError('点云区域数据无效，请重新框选。')
    if not np.allclose(basis@basis.T,np.eye(3),atol=1e-5) or np.any(limits[:2]>=limits[2:]):raise ValueError('点云区域视角无效，请重新框选。')
    local=(xyz-origin)@basis.T;depth=local[:,2];den=np.maximum(depth,1e-12)
    x=local[:,0]/den;y=local[:,1]/den
    result=xyz[(depth>1e-5)&(x>=limits[0])&(x<=limits[2])&(y>=limits[1])&(y<=limits[3])]
    if len(result)<50:raise ValueError('所选点云区域有效点不足 50 个，请扩大区域。')
    return result


def selected_model(mesh,region):
    if not region:return mesh
    vertices=np.asarray(region.get('vertices',[]),float);indices=np.asarray(region.get('triangles',[]))
    if region.get('coordinate_frame')!='original_stl' or region.get('unit')!='m' or vertices.ndim!=1 or indices.ndim!=1 or vertices.size%3 or indices.size%3 or indices.size<3 or not np.isfinite(vertices).all():raise ValueError('STL 区域数据无效，请重新选择。')
    if not np.equal(indices,indices.astype(np.int64)).all() or indices.min()<0 or indices.max()>=vertices.size//3:raise ValueError('STL 区域的三角面索引无效。')
    patch=o3d.geometry.TriangleMesh(o3d.utility.Vector3dVector(vertices.reshape(-1,3)),o3d.utility.Vector3iVector(indices.reshape(-1,3).astype(np.int32)))
    patch.remove_unreferenced_vertices();patch.remove_degenerate_triangles();patch.compute_vertex_normals()
    if not len(patch.triangles) or patch.get_surface_area()<1e-10:raise ValueError('所选 STL 区域没有足够表面积。')
    # Coordinates remain in the original STL frame. Never centre the patch.
    return patch


def read_inputs(cfg):
    mesh=o3d.io.read_triangle_mesh(local_geometry(cfg['stl']))
    if len(mesh.triangles)==0:raise ValueError('STL 中没有可用的三角面。')
    mesh.scale(float(cfg.get('stl_scale',1)),center=[0,0,0]);mesh.compute_vertex_normals()
    if not cfg.get('cloud'):
        return mesh,np.empty((0,3))
    p=o3d.io.read_point_cloud(local_geometry(cfg['cloud']))
    xyz=np.asarray(p.points)*float(cfg.get('cloud_scale',1))
    valid=np.isfinite(xyz).all(1)&(np.linalg.norm(xyz,axis=1)>1e-8);xyz=xyz[valid]
    if cfg.get('roi'):
        bounds=np.asarray(cfg['roi'],float)
        if bounds.shape!=(2,3) or np.any(bounds[0]>=bounds[1]):raise ValueError('识别区域的最小值必须小于最大值。')
        xyz=xyz[((xyz>=bounds[0])&(xyz<=bounds[1])).all(1)]
    if len(xyz)<50:raise ValueError('有效目标点不足 50 个，请检查点云、单位和识别区域。')
    return mesh,xyz


def local_geometry(source):
    """Stage geometry at a plain local name: Windows Assimp rejects GBK UNC names.

    Open source through Python's Unicode Win32 file API. Never rewrite originals.
    Sanitizing a binary STL's unused 80-byte description also avoids Assimp's
    strict UTF-8 decoding of legacy CAD descriptions.
    """
    path=Path(source);stat=path.stat()
    if path.suffix.lower()!='.stl' and str(path).isascii() and not str(path).startswith('\\\\'):
        return str(path)
    cache=cache_path('geometry')
    cache.mkdir(exist_ok=True)
    key=hashlib.sha256((str(path.resolve())+':'+str(stat.st_mtime_ns)+':'+str(stat.st_size)).encode('utf8')).hexdigest()
    target=cache/(key+path.suffix.lower())
    if not target.exists():
        partial=target.with_name(target.name+'.'+str(os.getpid())+'.partial')
        with path.open('rb') as original, partial.open('wb') as copy:
            header=original.read(84)
            binary_stl=path.suffix.lower()=='.stl' and len(header)==84 and 84+int.from_bytes(header[80:84],'little')*50==stat.st_size
            if binary_stl:header=b'MECH-GZC original CAD coordinates'.ljust(80,b' ')+header[80:84]
            copy.write(header);shutil.copyfileobj(original,copy)
        os.replace(partial,target)
    # On non-ASCII Windows profiles, use the Win32 short form when available.
    text=str(target)
    if os.name=='nt' and not text.isascii():
        import ctypes
        buf=ctypes.create_unicode_buffer(32768)
        if ctypes.windll.kernel32.GetShortPathNameW(text,buf,len(buf)):text=buf.value
    return text


def preview(mesh,xyz,folder,cfg,fingerprint=""):
    display=mesh.simplify_quadric_decimation(18000) if len(mesh.triangles)>18000 else o3d.geometry.TriangleMesh(mesh)
    display.remove_unreferenced_vertices()
    # A fixed random sample avoids stripes in organized camera clouds. This is
    # display-only: registration and exported PLY retain the full cloud.
    ids=np.random.default_rng(20261109).choice(len(xyz),min(len(xyz),80000),replace=False) if len(xyz) else np.array([],dtype=int)
    model_bounds=[mesh.get_min_bound().tolist(),mesh.get_max_bound().tolist()] if len(mesh.vertices) else [[0,0,0],[0,0,0]]
    bounds=[xyz.min(0).tolist(),xyz.max(0).tolist()] if len(xyz) else model_bounds
    d=dict(stl_source_sha256=fingerprint,stl_source_scale=float(cfg.get('stl_scale',1)),cloud_source=str(cfg.get('cloud','')),cloud_scale=float(cfg.get('cloud_scale',1)),cloud_frame=cfg.get('cloud_frame','camera'),vertices=np.asarray(display.vertices).reshape(-1).tolist(),triangles=np.asarray(display.triangles).reshape(-1).tolist(),points=xyz[ids].round(7).reshape(-1).tolist(),
           point_count=len(xyz),triangle_count=len(mesh.triangles),bounds=bounds,model_bounds=model_bounds)
    f=folder/'preview.json';f.write_text(json.dumps(d,separators=(',',':')),encoding='utf8');return str(f)


def normal(p,v):
    p.estimate_normals(o3d.geometry.KDTreeSearchParamHybrid(radius=v*3,max_nn=45));return p


def distinct(a,b,v):
    delta=np.linalg.inv(a)@b
    ang=math.acos(np.clip((np.trace(delta[:3,:3])-1)/2,-1,1))
    return np.linalg.norm(delta[:3,3])>v*3 or ang>math.radians(8)


def plane_seeds(model,target,v):
    """Generate rigid hypotheses from arbitrary pairs of measured planar faces.

    No upright axis, CAD height, fixed indices, or known table dimensions are
    assumed. Non-orthogonal plane pairs are especially useful on scene devices.
    """
    def planes(points,count):
        remaining=cloud(np.asarray(points.points)).voxel_down_sample(max(v,.006))
        result=[]
        for _ in range(count):
            if len(remaining.points)<120:break
            eq,ids=remaining.segment_plane(distance_threshold=max(.0015,v*.4),ransac_n=3,num_iterations=600)
            if len(ids)<100:break
            xyz=np.asarray(remaining.points)[ids]
            n=np.asarray(eq[:3]);n/=np.linalg.norm(n)
            result.append((n,float(-eq[3]),xyz.mean(0)))
            remaining=remaining.select_by_index(ids,invert=True)
        return result
    mp=planes(model,12);tp=planes(target,7)
    if min(len(mp),len(tp))<2:return []
    xyz=np.asarray(target.points);subset=cloud(xyz[np.linspace(0,len(xyz)-1,min(1800,len(xyz)),dtype=int)])
    ranked=[]
    def basis(a,b):
        u=b-(a@b)*a;u/=np.linalg.norm(u);return np.column_stack((a,u,np.cross(a,u)))
    for mi,mj in itertools.combinations(range(len(mp)),2):
        a,da,ca=mp[mi];b,db,cb=mp[mj]
        ma=math.acos(np.clip(abs(a@b),-1,1))
        if ma<math.radians(5) or ma>math.radians(70):continue
        # Right angles are common and ambiguous. FPFH/PCA already cover these;
        # retain the measured distinctive pairs first, then orthogonal pairs.
        for ti,tj in itertools.permutations(range(len(tp)),2):
            c,dc,cc=tp[ti];d,dd,cd=tp[tj]
            ta=math.acos(np.clip(abs(c@d),-1,1))
            if abs(ma-ta)>math.radians(2):continue
            for sa,sb in itertools.product((-1,1),repeat=2):
                aa=a*sa;bb=b*sb
                if abs(aa@bb-c@d)>.035:continue
                r=basis(c,d)@basis(aa,bb).T
                cross=np.cross(c,d);cross/=np.linalg.norm(cross)
                mat=np.vstack((c,d,cross))
                centre=(cc+cd-r@(ca+cb))/2
                tr=np.linalg.solve(mat,[dc-sa*da,dd-sb*db,cross@centre])
                for along in (-.08,0,.08):
                    transform=np.eye(4);transform[:3,:3]=r;transform[:3,3]=tr+cross*along
                    inverse=np.linalg.inv(transform)
                    moved=cloud(np.asarray(subset.points));moved.transform(inverse)
                    distances=np.asarray(moved.compute_point_cloud_distance(model))
                    good=distances<max(.015,v*3)
                    if good.mean()<.25:continue
                    score=float(good.mean())/(1+float(np.median(distances[good]))/max(v,.001))
                    ranked.append((score,transform))
    ranked.sort(key=lambda row:row[0],reverse=True)
    chosen=[]
    for score,transform in ranked:
        if all(distinct(transform,existing,v) for _,existing in chosen):chosen.append(('平面几何约束',transform))
        if len(chosen)>=10:break
    return chosen


def mesh_refine(initial,surface,points,v,camera_frame):
    """Robust point-to-triangle ICP; CAD sampling density does not bias the fit."""
    inverse=np.linalg.inv(initial)
    for limit in (max(.025,v*5),max(.012,v*2),max(.004,v*.8)):
        for iteration in range(22):
            local=points@inverse[:3,:3].T+inverse[:3,3]
            match=surface.compute_closest_points(o3d.core.Tensor(local.astype(np.float32)))
            closest=match['points'].numpy().astype(float);normals=match['primitive_normals'].numpy().astype(float)
            dist=np.linalg.norm(local-closest,axis=1);keep=dist<limit
            if camera_frame:
                origin=inverse[:3,3];length=np.linalg.norm(local-origin,axis=1)
                rays=np.c_[np.tile(origin,(len(local),1)),(local-origin)/length[:,None]].astype(np.float32)
                hit=surface.cast_rays(o3d.core.Tensor(rays))['t_hit'].numpy()
                visible=np.isfinite(hit)&(np.abs(hit-length)<limit)
                # Reject hidden CAD surfaces whenever an observable subset exists.
                if (keep&visible).sum()>=80:keep&=visible
            if keep.sum()<30:break
            p=local[keep];n=normals[keep];residual=np.einsum('ij,ij->i',p-closest[keep],n)
            weight=(1-np.clip(dist[keep]/limit,0,1)**2)**2
            jac=np.c_[np.cross(p,n),n];lhs=jac.T@(jac*weight[:,None]);rhs=jac.T@(residual*weight)
            # Small damping stabilizes unobservable planar directions.
            step=np.linalg.solve(lhs+np.eye(6)*max(1e-7,np.trace(lhs)*1e-9),-rhs)
            angle=np.linalg.norm(step[:3]);translation=np.linalg.norm(step[3:])
            if angle>.15:step[:3]*=.15/angle
            if translation>limit:step[3:]*=limit/translation
            angle=np.linalg.norm(step[:3]);delta=np.eye(4)
            if angle>1e-12:
                axis=step[:3]/angle;x,y,z=axis;skew=np.array([[0,-z,y],[z,0,-x],[-y,x,0]])
                delta[:3,:3]=np.eye(3)+math.sin(angle)*skew+(1-math.cos(angle))*(skew@skew)
            delta[:3,3]=step[3:];inverse=delta@inverse
            if np.linalg.norm(step)<1e-7:break
    return np.linalg.inv(inverse)


def register_template(template,xyz,cfg):
    reg=o3d.pipelines.registration;v=float(cfg.get('voxel_mm',6))*.001
    if not .0002<=v<=.1:raise ValueError('采样间距需为 0.2～100 mm。')
    model=normal(template.voxel_down_sample(v),v);target=normal(cloud(xyz).voxel_down_sample(v),v)
    if min(len(model.points),len(target.points))<30:raise ValueError('模板或实拍点云不足，请撤销裁剪或减小采样间距。')
    seeds=[];pairs=cfg.get('point_pairs',{})
    if pairs.get('model') and pairs.get('cloud'):seeds.append(('对应点',kabsch(pairs['model'],pairs['cloud'])))
    if cfg.get('initial'):seeds.append(('初始位姿',rigid(cfg['initial'])))
    if not seeds or cfg.get('global_search',True):
        coarse=max(v*2,.008);source=normal(model.voxel_down_sample(coarse),coarse);dest=normal(target.voxel_down_sample(coarse),coarse)
        sf=reg.compute_fpfh_feature(source,o3d.geometry.KDTreeSearchParamHybrid(radius=coarse*5,max_nn=80));tf=reg.compute_fpfh_feature(dest,o3d.geometry.KDTreeSearchParamHybrid(radius=coarse*5,max_nn=80))
        for seed in (13,29,67):
            emit('正在搜索表面模板方向…');o3d.utility.random.seed(seed)
            result=reg.registration_ransac_based_on_feature_matching(source,dest,sf,tf,True,coarse*1.8,reg.TransformationEstimationPointToPoint(False),3,[reg.CorrespondenceCheckerBasedOnEdgeLength(.85),reg.CorrespondenceCheckerBasedOnDistance(coarse*1.8)],reg.RANSACConvergenceCriteria(45000,.995))
            if result.fitness>0:seeds.append(('模板特征',result.transformation))
        a=np.asarray(model.points);b=np.asarray(target.points);_,ma=np.linalg.eigh(np.cov(a.T));_,ta=np.linalg.eigh(np.cov(b.T))
        for signs in itertools.product((-1,1),repeat=3):
            r=ta@np.diag(signs)@ma.T
            if np.linalg.det(r)<0:continue
            seed=np.eye(4);seed[:3,:3]=r;seed[:3,3]=b.mean(0)-r@a.mean(0);seeds.append(('模板几何方向',seed))
        seeds.extend(plane_seeds(model,target,v))
    candidates=[]
    for index,(method,initial) in enumerate(seeds):
        emit('正在匹配表面点云 %d / %d…'%(index+1,len(seeds)))
        inverse=np.linalg.inv(initial)
        for distance in (v*4,v*2,max(v,.002)):
            fit=reg.registration_icp(target,model,distance,inverse,reg.TransformationEstimationPointToPlane(reg.TukeyLoss(k=max(.003,v*2))),reg.ICPConvergenceCriteria(max_iteration=65));inverse=fit.transformation
        transform=np.linalg.inv(inverse)
        if not all(distinct(transform,np.asarray(c['matrix']),v) for c in candidates):continue
        moved=cloud(np.asarray(target.points));moved.transform(inverse);dist=np.asarray(moved.compute_point_cloud_distance(model));inliers=dist<max(.003,v*1.5)
        if not inliers.any():continue
        coverage=float(inliers.mean());median=float(np.median(dist[inliers]));candidates.append(dict(matrix=transform.tolist(),pose_camera=pose(transform),method=method,coverage=coverage,median_mm=median*1000,score=coverage/(1+median/max(v,.001))))
    if not candidates:raise ValueError('模板未形成有效匹配，请扩大特征区域或补充侧面。')
    candidates.sort(key=lambda c:c['score'],reverse=True);candidates=candidates[:5];ambiguous=len(candidates)>1 and candidates[1]['score']>candidates[0]['score']*.9
    low=candidates[0]['coverage']<.6;eig=np.linalg.eigvalsh(np.cov(np.asarray(target.points).T));planar=bool(eig[0]<eig[-1]*.002)
    warning=('当前贴合较差。' if low else '')+('选区接近平面，面内位置可能不唯一。' if planar else '')+('存在接近的方向候选。' if ambiguous else '')+'请检查完整 STL 的叠加方向。'
    return candidates,dict(template_matching=True,template_component='surface',ambiguous=ambiguous,planar=planar,low_quality=low,warning=warning)

def register(mesh,xyz,cfg):
    if isinstance(mesh,o3d.geometry.PointCloud):return register_template(mesh,xyz,cfg)
    reg=o3d.pipelines.registration;o3d.utility.random.seed(19)
    v=float(cfg.get('voxel_mm',6))*.001
    if not .0002<=v<=.1:raise ValueError('采样间距需在 0.2～100 mm 范围。')
    model=normal(mesh.sample_points_uniformly(85000).voxel_down_sample(v),v)
    target=normal(cloud(xyz).voxel_down_sample(v),v)
    if min(len(model.points),len(target.points))<30:raise ValueError('降采样后点数不足，请减小采样间距。')
    seeds=[]
    pairs=cfg.get('point_pairs',{})
    if pairs.get('model') and pairs.get('cloud'):
        seeds.append(('对应点',kabsch(pairs['model'],pairs['cloud'])))
    if cfg.get('initial'):seeds.append(('上次确认 / 手动初始位姿',rigid(cfg['initial'])))
    if not seeds or cfg.get('global_search',True):
        emit('正在搜索模型方向，保留不同方向的候选…')
        coarse=max(v*2,.008);s=normal(model.voxel_down_sample(coarse),coarse);t=normal(target.voxel_down_sample(coarse),coarse)
        sf=reg.compute_fpfh_feature(s,o3d.geometry.KDTreeSearchParamHybrid(radius=coarse*5,max_nn=80))
        tf=reg.compute_fpfh_feature(t,o3d.geometry.KDTreeSearchParamHybrid(radius=coarse*5,max_nn=80))
        for seed in (13,29,67):
            o3d.utility.random.seed(seed)
            r=reg.registration_ransac_based_on_feature_matching(s,t,sf,tf,True,coarse*1.8,reg.TransformationEstimationPointToPoint(False),3,
                [reg.CorrespondenceCheckerBasedOnEdgeLength(.85),reg.CorrespondenceCheckerBasedOnDistance(coarse*1.8)],reg.RANSACConvergenceCriteria(45000,.995))
            if r.fitness>0:seeds.append(('全局搜索',r.transformation))
        # PCA supplies independent orientations; final fit is partial scan→CAD.
        a=np.asarray(model.points);b=np.asarray(target.points)
        _,ma=np.linalg.eigh(np.cov(a.T));_,ta=np.linalg.eigh(np.cov(b.T))
        for signs in itertools.product((-1,1),repeat=3):
            r=ta@np.diag(signs)@ma.T
            if np.linalg.det(r)<0:continue
            t0=np.eye(4);t0[:3,:3]=r;t0[:3,3]=b.mean(0)-r@a.mean(0);seeds.append(('几何方向',t0))
        emit('正在比较可见平面的角度与距离…')
        seeds.extend(plane_seeds(model,target,v))
    if not seeds:raise ValueError('没有找到初始对应关系，请框选目标或选择三对对应点。')
    results=[]
    surface=o3d.t.geometry.RaycastingScene()
    surface.add_triangles(o3d.t.geometry.TriangleMesh.from_legacy(mesh))
    for i,(method,initial) in enumerate(seeds):
        emit('正在细化候选 %d / %d…'%(i+1,len(seeds)))
        tr=mesh_refine(initial,surface,np.asarray(target.points),v,cfg.get('cloud_frame','camera')=='camera')
        inv=np.linalg.inv(tr)
        if not all(distinct(tr,np.asarray(r['matrix']),v) for r in results):continue
        local=np.asarray(target.points)@inv[:3,:3].T+inv[:3,3]
        dist=surface.compute_distance(o3d.core.Tensor(local.astype(np.float32))).numpy();inliers=dist<max(.003,v)
        if not inliers.any():continue
        coverage=float(inliers.mean());median=float(np.median(dist[inliers]))
        results.append(dict(matrix=tr.tolist(),pose_camera=pose(tr),method=method,coverage=coverage,median_mm=median*1000,score=coverage/(1+median/max(v,.001))))
    if not results:raise ValueError('候选均未形成有效匹配，请调整区域或手动初始位姿。')
    results.sort(key=lambda r:r['score'],reverse=True)
    # Ray consistency supplements nearest-neighbour scores for camera-frame scans.
    if cfg.get('cloud_frame','camera')=='camera':
        scene=surface
        sampled=xyz[np.linspace(0,len(xyz)-1,min(len(xyz),18000),dtype=int)]
        for result in results:
            inv=np.linalg.inv(np.asarray(result['matrix']));q=sampled@inv[:3,:3].T+inv[:3,3];origin=inv[:3,3]
            lengths=np.linalg.norm(q-origin,axis=1);dirs=(q-origin)/lengths[:,None]
            rays=np.c_[np.tile(origin,(len(q),1)),dirs].astype(np.float32)
            hit=scene.cast_rays(o3d.core.Tensor(rays))['t_hit'].numpy();valid=np.isfinite(hit)
            error=np.abs(hit[valid]-lengths[valid]);result['visible_ray_fraction']=float(valid.mean())
            result['ray_within_5mm']=float((error<.005).mean()) if len(error) else 0
            result['ray_median_mm']=float(np.median(error)*1000) if len(error) else None
            result['score']*=max(.1,result['ray_within_5mm'])*max(.1,float(valid.mean()))
        results.sort(key=lambda r:r['score'],reverse=True)
    results=results[:5]
    eig=np.linalg.eigvalsh(np.cov(np.asarray(target.points).T));planar=bool(eig[0]<eig[-1]*.002)
    ambiguous=len(results)>1 and results[1]['score']>results[0]['score']*.9
    low=results[0]['coverage']<.6 or results[0].get('ray_within_5mm',1)<.65
    warning=('当前匹配较差，请框选目标、增加对应点或补拍。' if low else '')+('可见表面接近平面，平面内方向或位置可能不唯一。' if planar else '')+('存在得分接近的不同位姿，请确认方向或补拍侧面。' if ambiguous else '候选排序不能代替现场方向确认。')
    return results,dict(ambiguous=ambiguous,planar=planar,low_quality=low,warning=warning)


def stl_fingerprint(path):
    digest=hashlib.sha256()
    with Path(path).open('rb') as stream:
        for block in iter(lambda:stream.read(1024*1024),b''):digest.update(block)
    return digest.hexdigest()


def run(cfg,folder):
    import scene_crop as crop
    import scene_template as template
    folder.mkdir(parents=True,exist_ok=True)
    if cfg['action']=='calibration':return {'calibration':calibration(cfg['path'])}
    source_hash=stl_fingerprint(cfg['stl'])
    emit('正在读取 STL 和点云，保留模型原点…');mesh,xyz=read_inputs(cfg)
    if stl_fingerprint(cfg['stl'])!=source_hash:raise ValueError('读取期间 STL 文件发生变化，请重新载入。')
    if cfg['action']=='replay_crop':
        record=None
        for index,operation in enumerate(cfg.get('cloud_operations',[])):
            job=folder/str(index);job.mkdir(exist_ok=True);step=dict(cfg,crop_side='cloud',crop_mode=operation['mode'],crop_selection=operation['selection'],cloud_region=record)
            _,xyz,record=crop.apply(mesh,xyz,step,job)
        return dict(cloud_region=record)
    if cfg['action'] in ('crop','crop_preview') and cfg.get('template_mode')=='surface_cloud':return template.edit(mesh,xyz,cfg,folder,preview)
    if cfg['action'] in ('crop','crop_preview'):
        work_mesh,work_xyz=crop.effective(mesh,xyz,cfg)
        regions=dict(cloud_region=cfg.get('cloud_region'),model_region=cfg.get('model_region'))
        if cfg['action']=='crop':
            emit('正在按原始数据裁剪所选区域…')
            work_mesh,work_xyz,record=crop.apply(work_mesh,work_xyz,cfg,folder)
            regions[cfg['crop_side']+'_region']=record
        return dict(preview=preview(work_mesh,work_xyz,folder,cfg,source_hash),**regions)
    display_mesh,display_xyz=(crop.effective(mesh,xyz,cfg) if cfg['action']=='preview' else (mesh,xyz))
    if isinstance(display_mesh,o3d.geometry.PointCloud):
        _,edges=template.templates(mesh,cfg);edges=template.read_edges(cfg.get('model_region'),edges)
        return dict(preview=template.preview(mesh,display_xyz,display_mesh,edges,folder,cfg,source_hash,preview),stl_source_sha256=source_hash,stl_source_scale=float(cfg.get('stl_scale',1)))
    result={'preview':preview(display_mesh,display_xyz,folder,cfg,source_hash),'stl_source_sha256':source_hash,'stl_source_scale':float(cfg.get('stl_scale',1))}
    if cfg['action'] in ('preview','model_preview'):return result
    fit_mesh,fit_xyz=crop.effective(mesh,xyz,cfg)
    if not (cfg.get('cloud_region') or {}).get('schema')==crop.SCHEMA:fit_xyz=selected_cloud(fit_xyz,cfg.get('cloud_region'))
    if not (cfg.get('model_region') or {}).get('schema')==crop.SCHEMA:fit_mesh=selected_model(fit_mesh,cfg.get('model_region'))
    if len(fit_xyz)<50:raise ValueError('当前保留点云不足 50 个，不能匹配；请撤销、恢复或重新选区。')
    model_count=len(fit_mesh.points) if isinstance(fit_mesh,o3d.geometry.PointCloud) else len(fit_mesh.triangles)
    if not model_count:raise ValueError('当前模型匹配区域为空，请撤销、恢复或重新选区。')
    # Only the original STL is restored after matching. Deleted cloud points
    # stay absent from both the result display and subsequent registration.
    result['preview']=preview(mesh,fit_xyz,folder,cfg,source_hash)
    if cfg.get('cloud_region') or cfg.get('model_region'):emit('正在匹配所选实拍点云与模型模板…')
    candidates,quality=register(fit_mesh,fit_xyz,cfg)
    quality.update(selected_cloud_points=len(fit_xyz),selected_model_triangles=0 if isinstance(fit_mesh,o3d.geometry.PointCloud) else model_count,selected_model_points=model_count if isinstance(fit_mesh,o3d.geometry.PointCloud) else 0,two_region_matching=bool(cfg.get('cloud_region') and cfg.get('model_region')))
    result.update(candidates=candidates,quality=quality)
    transform=None
    if cfg.get('cloud_frame')=='robot_base':transform=np.eye(4)
    elif cfg.get('calibration'):transform=base_camera(cfg,cfg['calibration'])
    for c in candidates:
        c['pose_cloud']=c['pose_camera']
        if cfg.get('cloud_frame')=='robot_base':c.pop('pose_camera',None)
        if transform is not None:
            base=transform@rigid(c['matrix']);c.update(pose_base=pose(base),matrix_base=base.tolist(),euler_xyz_deg=euler(base),xyz_mm=(base[:3,3]*1000).tolist())
    result['coordinate_frame']='robot_base' if transform is not None else 'camera'
    result['input']=cfg;result['schema']='mech-gzc-scene-location/v1';result['created_unix']=time.time()
    return result


if __name__=='__main__':
    parser=argparse.ArgumentParser();parser.add_argument('--request',required=True);parser.add_argument('--output',required=True);args=parser.parse_args()
    try:
        config=json.loads(Path(args.request).read_text('utf-8-sig'));out=Path(args.output);res=run(config,out)
        out.mkdir(parents=True,exist_ok=True);path=out/'result.json';path.write_text(json.dumps(res,ensure_ascii=False,indent=2,allow_nan=False),encoding='utf8')
        print(json.dumps({'type':'done','path':str(path)},ensure_ascii=False),flush=True)
    except Exception as ex:
        print(json.dumps({'type':'error','message':str(ex)},ensure_ascii=False),flush=True);sys.exit(1)
