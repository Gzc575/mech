"""Temporary matching geometry. All vertices stay in the original metre frame."""
import hashlib
from pathlib import Path
import numpy as np
import open3d as o3d

SCHEMA='mech-gzc-match-crop/v1'

def fingerprint(path):
    h=hashlib.sha256()
    with Path(path).open('rb') as f:
        for b in iter(lambda:f.read(1048576),b''):h.update(b)
    return h.hexdigest()

def cropped(record,path,scale,kind):
    if not record or record.get('schema')!=SCHEMA:return None
    if record.get('kind')!=kind or str(Path(record['source']).absolute()).casefold()!=str(Path(path).absolute()).casefold() or abs(record['scale']-scale)>1e-12 or record['source_sha256']!=fingerprint(path):
        raise ValueError('裁剪所对应的原始文件或单位已改变，请重新选区。')
    file=Path(record['working_path'])
    if not file.is_file() or fingerprint(file)!=record['working_sha256']:
        raise ValueError('临时裁剪数据已丢失或改变，请重新选区；原始文件未改动。')
    if record.get('empty'):
        if kind=='model':return o3d.geometry.PointCloud() if record.get('representation')=='pointcloud' else o3d.geometry.TriangleMesh()
        return np.empty((0,3))
    if kind=='model' and record.get('representation')!='pointcloud':
        mesh=o3d.io.read_triangle_mesh(str(file))
        if not len(mesh.triangles):raise ValueError('裁剪模型没有三角面。')
        mesh.compute_vertex_normals();return mesh
    points=o3d.io.read_point_cloud(str(file))
    return points if kind=='model' else np.asarray(points.points)

def effective(mesh,xyz,cfg):
    m=cropped(cfg.get('model_region'),cfg['stl'],float(cfg.get('stl_scale',1)),'model')
    p=cropped(cfg.get('cloud_region'),cfg['cloud'],float(cfg.get('cloud_scale',1)),'cloud') if cfg.get('cloud') else None
    return (mesh if m is None else m,xyz if p is None else p)

def shape(q):
    origin=np.asarray(q['origin'],float);basis=np.asarray([q['right'],q['up'],q['forward']],float);poly=np.asarray(q['polygon'],float)
    if origin.shape!=(3,) or basis.shape!=(3,3) or poly.ndim!=2 or poly.shape[1]!=2 or not 3<=len(poly)<=200 or not np.isfinite(np.r_[origin,basis.ravel(),poly.ravel()]).all() or not np.allclose(basis@basis.T,np.eye(3),atol=1e-5):raise ValueError('选区或观察方向无效，请重新绘制。')
    triangles=triangulate(poly)
    return origin,basis,poly,triangles

def cross(a,b,c):
    x=b-a;y=c-a;return float(x[0]*y[1]-x[1]*y[0])

def triangulate(poly):
    # Ear clipping permits concave, simple polygons. Reject self intersections.
    n=len(poly)
    for i in range(n):
        a,b=poly[i],poly[(i+1)%n]
        if np.linalg.norm(b-a)<1e-10:raise ValueError('多边形存在重叠顶点，请重画。')
        for j in range(i+1,n):
            if j==i or j==(i+1)%n or (j+1)%n==i:continue
            c,d=poly[j],poly[(j+1)%n]
            if cross(a,b,c)*cross(a,b,d)<=0 and cross(c,d,a)*cross(c,d,b)<=0 and np.all(np.maximum(np.minimum(a,b),np.minimum(c,d))<=np.minimum(np.maximum(a,b),np.maximum(c,d))+1e-12):
                raise ValueError('多边形边线相交，请按顺序点选边界。')
    area=sum(poly[i,0]*poly[(i+1)%n,1]-poly[(i+1)%n,0]*poly[i,1] for i in range(n))
    if abs(area)<1e-12:raise ValueError('选区面积太小。')
    ids=list(range(n)) if area>0 else list(reversed(range(n)));out=[]
    while len(ids)>3:
        found=False
        for k,b in enumerate(ids):
            a,c=ids[k-1],ids[(k+1)%len(ids)]
            if cross(poly[a],poly[b],poly[c])<=1e-14:continue
            if any(min(cross(poly[a],poly[b],poly[t]),cross(poly[b],poly[c],poly[t]),cross(poly[c],poly[a],poly[t]))>=-1e-14 for t in ids if t not in (a,b,c)):continue
            out.append(poly[[a,b,c]]);ids.pop(k);found=True;break
        if not found:raise ValueError('多边形无法闭合，请避免重复点或相交边。')
    out.append(poly[ids]);return out

def in_polygon(xy,poly):
    inside=np.zeros(len(xy),bool);x,y=xy.T
    for a,b in zip(poly,np.roll(poly,-1,axis=0)):
        if abs(b[1]-a[1])<1e-15:continue
        inside^=((a[1]>y)!=(b[1]>y))&(x<(b[0]-a[0])*(y-a[1])/(b[1]-a[1])+a[0])
    return inside

def cloud_selection(xyz,q):
    origin,basis,poly,_=shape(q);local=(xyz-origin)@basis.T;depth=local[:,2];uv=local[:,:2]/np.maximum(depth[:,None],1e-12)
    selected=(depth>1e-5)&in_polygon(uv,poly)
    if not q.get('through',False):
        width=max(8,min(2048,int(q['width'])));height=max(8,min(2048,int(q['height'])));scale=float(q['pixel_scale'])
        px=np.floor((width/2+uv[:,0]*scale)/2).astype(np.int64);py=np.floor((height/2-uv[:,1]*scale)/2).astype(np.int64)
        w=(width+1)//2;h=(height+1)//2;valid=(depth>1e-5)&(px>=0)&(px<w)&(py>=0)&(py<h)
        ids=py[valid]*w+px[valid];front=np.full(w*h,np.inf);np.minimum.at(front,ids,depth[valid])
        visible=np.zeros(len(xyz),bool);visible[valid]=depth[valid]<=front[ids]+float(q.get('surface_tolerance_mm',5))*.001
        selected&=visible
    return ~selected if q.get('invert',False) else selected

def planes(origin,basis,triangle):
    normals=[]
    for a,b in zip(triangle,np.roll(triangle,-1,axis=0)):
        dx,dy=b-a;n=-dy*basis[0]+dx*basis[1]+(dy*a[0]-dx*a[1])*basis[2];n/=np.linalg.norm(n);normals.append(np.r_[n,-n@origin])
    normals.append(np.r_[basis[2],-basis[2]@origin-1e-5]);return np.asarray(normals)

def half(poly,plane,positive=True):
    out=[];values=poly@plane[:3]+plane[3]
    if not positive:values=-values
    for a,b,da,db in zip(poly,np.roll(poly,-1,axis=0),values,np.roll(values,-1)):
        ia=da>=-1e-12;ib=db>=-1e-12
        if ia:out.append(a)
        if ia!=ib:out.append(a+(b-a)*(da/(da-db)))
    return np.asarray(out)

def fragments(tris,planes_,subtract=False):
    if not len(tris):return []
    values=tris@planes_[:,:3].T+planes_[:,3]
    outside=(values.max(axis=1)<-1e-12).any(axis=1);inside=(values.min(axis=1)>=-1e-12).all(axis=1)
    out=list(tris[outside if subtract else inside]);boundary=tris[~outside&~inside]
    for tri in boundary:
        poly=tri
        for p in planes_:
            if len(poly)<3:break
            if subtract:
                cut=half(poly,p,False)
                if len(cut)>=3:out.extend(np.asarray([cut[0],cut[j],cut[j+1]]) for j in range(1,len(cut)-1))
            poly=half(poly,p)
        if not subtract and len(poly)>=3:out.extend(np.asarray([poly[0],poly[j],poly[j+1]]) for j in range(1,len(poly)-1))
    return out

def visible_faces(mesh,q,origin,basis,poly):
    width=max(8,min(2048,int(q['width'])));height=max(8,min(2048,int(q['height'])));scale=float(q['pixel_scale'])
    xx,yy=np.meshgrid(np.arange(1,width,2),np.arange(1,height,2));uv=np.column_stack(((xx.ravel()-width/2)/scale,(height/2-yy.ravel())/scale));uv=uv[in_polygon(uv,poly)]
    # Include face centres and edge midpoints so small triangles aren't lost
    # simply because the preview pixels didn't hit them.
    verts=np.asarray(mesh.vertices);faces=np.asarray(mesh.triangles);tris=verts[faces]
    samples=np.concatenate([tris.mean(axis=1),(tris[:,0]+tris[:,1])/2,(tris[:,1]+tris[:,2])/2,(tris[:,2]+tris[:,0])/2])
    local=(samples-origin)@basis.T;front=local[:,2]>1e-5;extra=local[front,:2]/local[front,2,None];extra=extra[in_polygon(extra,poly)]
    uv=np.concatenate([uv,extra]);directions=uv[:,0,None]*basis[0]+uv[:,1,None]*basis[1]+basis[2]
    scene=o3d.t.geometry.RaycastingScene();scene.add_triangles(o3d.t.geometry.TriangleMesh.from_legacy(mesh))
    ids=[]
    for start in range(0,len(directions),150000):
        d=directions[start:start+150000];rays=np.concatenate([np.broadcast_to(origin,d.shape),d],axis=1).astype(np.float32)
        hit=scene.cast_rays(o3d.core.Tensor(rays))['primitive_ids'].numpy();ids.extend(hit[hit<len(faces)].tolist())
    result=np.zeros(len(faces),bool);result[np.unique(ids).astype(int)]=True;return result

def crop_mesh(mesh,q,keep):
    if q.get('invert',False):keep=not keep
    origin,basis,poly,triangles=shape(q);tri=np.asarray(mesh.vertices)[np.asarray(mesh.triangles)]
    visible=np.ones(len(tri),bool) if q.get('through',False) else visible_faces(mesh,q,origin,basis,poly)
    if keep:
        parts=[]
        for t in triangles:parts.extend(fragments(tri[visible],planes(origin,basis,t)))
    else:
        parts=list(tri[visible])
        for t in triangles:parts=fragments(np.asarray(parts),planes(origin,basis,t),True)
        parts.extend(tri[~visible])
    if not parts:return o3d.geometry.TriangleMesh()
    parts=np.asarray(parts)
    area=np.linalg.norm(np.cross(parts[:,1]-parts[:,0],parts[:,2]-parts[:,0]),axis=1)
    parts=parts[area>1e-16]
    if not len(parts):return o3d.geometry.TriangleMesh()
    points=parts.reshape(-1,3);faces=np.arange(len(points)).reshape(-1,3)
    result=o3d.geometry.TriangleMesh(o3d.utility.Vector3dVector(points),o3d.utility.Vector3iVector(faces));result.remove_degenerate_triangles();result.remove_duplicated_vertices();result.remove_unreferenced_vertices();result.compute_vertex_normals()
    if not len(result.triangles):raise ValueError('裁剪后没有有效表面。')
    return result

def apply(mesh,xyz,cfg,folder):
    side=cfg['crop_side'];mode=cfg.get('crop_mode')
    if mode not in ('keep','remove'):raise ValueError('未知裁剪方式。')
    keep=mode=='keep';q=cfg['crop_selection'];shape(q)
    if side=='cloud':
        before=len(xyz);mask=cloud_selection(xyz,q);selected=int(mask.sum())
        if not selected:raise ValueError('选区没有选中点云，本次未改动；请确认选区位置或切换穿透选择。')
        xyz=xyz[mask if keep else ~mask]
        path=folder/'matching_cloud.ply'
        if len(xyz):
            cloud=o3d.geometry.PointCloud(o3d.utility.Vector3dVector(xyz));ok=o3d.io.write_point_cloud(str(path),cloud)
        else:path=folder/'empty_cloud.json';path.write_text('{"count":0}','utf8');ok=True
        source=cfg['cloud'];scale=float(cfg.get('cloud_scale',1));count=len(xyz)
    elif side=='model':
        before=len(mesh.triangles);mesh=crop_mesh(mesh,q,keep);path=folder/'matching_model.ply'
        if len(mesh.triangles):ok=o3d.io.write_triangle_mesh(str(path),mesh)
        else:path=folder/'empty_model.json';path.write_text('{"count":0}','utf8');ok=True
        source=cfg['stl'];scale=float(cfg.get('stl_scale',1));count=len(mesh.triangles)
    else:raise ValueError('请选择点云或模型。')
    if not ok:raise OSError('无法写入本次裁剪缓存。')
    old=cfg.get(side+'_region') or {};ops=list(old.get('operations',[]));ops.append(dict(mode='keep' if keep else 'remove',selection=q))
    record=dict(schema=SCHEMA,kind=side,source=source,source_sha256=fingerprint(source),scale=scale,working_path=str(path),working_sha256=fingerprint(path),count=count,empty=count==0,before_count=before,operations=ops)
    return mesh,xyz,record
