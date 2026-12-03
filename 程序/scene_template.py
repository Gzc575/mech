"""STL surface/feature-edge templates in original model coordinates, metres."""
from pathlib import Path
import hashlib,json
import numpy as np
import open3d as o3d
import scene_crop as crop
from gzc_storage import cache_path

def point_cloud(points,normals=None):
    p=o3d.geometry.PointCloud(o3d.utility.Vector3dVector(points))
    if normals is not None and len(normals)==len(points):p.normals=o3d.utility.Vector3dVector(normals)
    return p

def sharp_edges(mesh,spacing):
    verts=np.asarray(mesh.vertices);faces=np.asarray(mesh.triangles)
    if not len(faces):return np.empty((0,3))
    _,unique,remap=np.unique(np.round(verts,8),axis=0,return_index=True,return_inverse=True);weld=verts[unique];faces=remap[faces]
    normals=np.cross(weld[faces[:,1]]-weld[faces[:,0]],weld[faces[:,2]]-weld[faces[:,0]]);length=np.linalg.norm(normals,axis=1);normals/=np.maximum(length[:,None],1e-20)
    edges=np.concatenate([faces[:,[0,1]],faces[:,[1,2]],faces[:,[2,0]]]);edges.sort(axis=1)
    owners=np.tile(np.arange(len(faces)),3);order=np.lexsort((edges[:,1],edges[:,0]));edges=edges[order];owners=owners[order]
    begins=np.r_[0,np.flatnonzero((edges[1:]!=edges[:-1]).any(axis=1))+1];counts=np.diff(np.r_[begins,len(edges)]);chosen=counts!=2
    paired=np.flatnonzero(counts==2);at=begins[paired]
    chosen[paired]=np.abs(np.einsum('ij,ij->i',normals[owners[at]],normals[owners[at+1]]))<=np.cos(np.radians(30))
    edges=edges[begins[chosen]]
    parts=[]
    for a,b in edges:
        n=max(2,int(np.ceil(np.linalg.norm(weld[b]-weld[a])/spacing))+1);n=min(n,10000)
        parts.append(weld[a]+np.linspace(0,1,n)[:,None]*(weld[b]-weld[a]))
    if not parts:return np.empty((0,3))
    p=np.concatenate(parts);p=np.unique(np.round(p,8),axis=0)
    return p[np.linspace(0,len(p)-1,min(len(p),300000),dtype=int)]

def templates(mesh,cfg):
    spacing=float(cfg.get('template_spacing_mm',2))*.001
    if not .0002<=spacing<=.02:raise ValueError('模板点间距请设置为 0.2～20 mm。')
    key=hashlib.sha256((crop.fingerprint(cfg['stl'])+'|'+str(cfg.get('stl_scale',1))+'|'+str(spacing)+'|v1').encode()).hexdigest()
    file=cache_path('scene_templates')/(key+'.npz');file.parent.mkdir(parents=True,exist_ok=True)
    if file.is_file():
        with np.load(file,allow_pickle=False) as d:return point_cloud(d['face'],d['normals']),d['edges']
    o3d.utility.random.seed(20261118);count=max(3000,min(400000,int(mesh.get_surface_area()/spacing**2)))
    face=mesh.sample_points_uniformly(count);edges=sharp_edges(mesh,spacing)
    np.savez_compressed(file,face=np.asarray(face.points),normals=np.asarray(face.normals),edges=edges)
    return face,edges

def read_edges(record,baseline):
    if not record or record.get('representation')!='pointcloud':return baseline
    path=Path(record['edge_working_path'])
    if not path.is_file() or crop.fingerprint(path)!=record['edge_working_sha256']:raise ValueError('边缘模板缓存已变化，请重新编辑模板。')
    if record.get('edge_empty'):return np.empty((0,3))
    return np.asarray(o3d.io.read_point_cloud(str(path)).points)

def write_cloud(points,path):
    if not len(points):path=path.with_suffix('.json');path.write_text('{"count":0}','utf8')
    elif not o3d.io.write_point_cloud(str(path),point_cloud(points)):raise OSError('无法保存裁剪后的模板点云。')
    return path

def apply_model(face,edges,cfg,folder):
    q=cfg['crop_selection'];mode=cfg['crop_mode'];component=cfg.get('edit_component','surface')
    if mode not in ('keep','remove') or component not in ('surface','edge','all'):raise ValueError('请选择模板层和编辑方式。')
    xyz=np.asarray(face.points);before=len(xyz);before_edges=len(edges);selected=0
    if component in ('surface','all'):
        mask=crop.cloud_selection(xyz,q);selected+=int(mask.sum());xyz=xyz[mask if mode=='keep' else ~mask]
    if component in ('edge','all'):
        mask=crop.cloud_selection(edges,q);selected+=int(mask.sum());edges=edges[mask if mode=='keep' else ~mask]
    if not selected:raise ValueError('选区未选中当前模板层，未改动；请调整选区或开启穿透选择。')
    path=write_cloud(xyz,folder/'matching_surface.ply');edge_path=write_cloud(edges,folder/'matching_edges.ply')
    prior=cfg.get('model_region') or {};ops=list(prior.get('operations',[]));ops.append(dict(mode=mode,component=component,selection=q))
    record=dict(schema=crop.SCHEMA,kind='model',representation='pointcloud',source=cfg['stl'],source_sha256=crop.fingerprint(cfg['stl']),scale=float(cfg.get('stl_scale',1)),working_path=str(path),working_sha256=crop.fingerprint(path),empty=len(xyz)==0,count=len(xyz),edge_working_path=str(edge_path),edge_working_sha256=crop.fingerprint(edge_path),edge_empty=len(edges)==0,edge_count=len(edges),before_count=before,before_edge_count=before_edges,operations=ops,template_spacing_mm=float(cfg.get('template_spacing_mm',2)))
    return point_cloud(xyz),edges,record

def preview(mesh,xyz,model,edges,folder,cfg,fingerprint,preview_fn):
    path=Path(preview_fn(mesh,xyz,folder,cfg,fingerprint));d=json.loads(path.read_text('utf8'));points=np.asarray(model.points);rng=np.random.default_rng(19)
    ids=rng.choice(len(points),min(len(points),80000),replace=False) if len(points) else []
    eid=np.linspace(0,len(edges)-1,min(len(edges),50000),dtype=int) if len(edges) else []
    d.update(model_as_points=True,model_points=points[ids].reshape(-1).tolist() if len(ids) else [],model_edge_points=edges[eid].reshape(-1).tolist() if len(eid) else [],model_point_count=len(points),model_edge_point_count=len(edges))
    if len(points):d['model_bounds']=[points.min(0).tolist(),points.max(0).tolist()]
    path.write_text(json.dumps(d,separators=(',',':')),encoding='utf8');return str(path)

def edit(mesh,xyz,cfg,folder,preview_fn):
    face,edges=templates(mesh,cfg);old=cfg.get('model_region')
    saved=crop.cropped(old,cfg['stl'],float(cfg.get('stl_scale',1)),'model')
    if isinstance(saved,o3d.geometry.PointCloud):face=saved;edges=read_edges(old,edges)
    cloud=crop.cropped(cfg.get('cloud_region'),cfg['cloud'],float(cfg.get('cloud_scale',1)),'cloud')
    if cloud is not None:xyz=cloud
    regions=dict(cloud_region=cfg.get('cloud_region'),model_region=old)
    if cfg['action']=='crop':
        if cfg['crop_side']=='model':face,edges,regions['model_region']=apply_model(face,edges,cfg,folder)
        else:_,xyz,regions['cloud_region']=crop.apply(mesh,xyz,cfg,folder)
    return dict(preview=preview(mesh,xyz,face,edges,folder,cfg,crop.fingerprint(cfg['stl']),preview_fn),**regions)
