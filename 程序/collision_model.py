"""Read-only STL -> separate convex solids. Geometry is kept in its CAD frame."""
import os
os.environ.setdefault('OMP_NUM_THREADS','4')
import argparse,json,sys,time,hashlib
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
from scene_locator import o3d,local_geometry
import numpy as np
import coacd
coacd.set_log_level('off')

def emit(message):print(json.dumps(dict(type='progress',message=message),ensure_ascii=False),flush=True)
def mesh_of(v,f):
 m=o3d.geometry.TriangleMesh(o3d.utility.Vector3dVector(np.asarray(v,float)),o3d.utility.Vector3iVector(np.asarray(f,np.int32)));return m

def clean(m):
 v=np.asarray(m.vertices);f=np.asarray(m.triangles)
 if not len(f) or not np.isfinite(v).all():raise ValueError('STL 没有有效三角面，或包含非有限坐标。')
 m.remove_duplicated_vertices();m.remove_duplicated_triangles();m.remove_degenerate_triangles();m.remove_unreferenced_vertices()
 if len(m.triangles)==0:raise ValueError('模型只含退化三角面，不能生成实心凸包。')
 return m

def hull_volume(m):
 v=np.asarray(m.vertices);v=v-v.mean(0);f=np.asarray(m.triangles)
 return abs(float(np.einsum('ij,ij->i',v[f[:,0]],np.cross(v[f[:,1]],v[f[:,2]])).sum()/6))

def hull_mesh(v):
 v=np.asarray(v,float);center=(v.min(0)+v.max(0))/2;span=float(np.max(np.ptp(v,axis=0)))
 if not span>0:raise ValueError('模型没有三维尺寸。')
 # Condition the numerical hull solve only, then restore the exact CAD frame.
 q=np.unique(np.round((v-center)/span,10),axis=0)
 p=o3d.geometry.PointCloud(o3d.utility.Vector3dVector(q));m,_=p.compute_convex_hull();m.remove_degenerate_triangles();m.remove_duplicated_triangles();m.remove_unreferenced_vertices();m.orient_triangles()
 if not m.is_edge_manifold(False) or not m.is_vertex_manifold() or hull_volume(m)<=1e-15:raise ValueError('该网格不能形成闭合三维凸包，请检查薄片或退化面。')
 n,d=planes(m)
 if np.max(np.asarray(m.vertices)@n.T-d)>1e-7:raise ValueError('凸包半空间核对未通过。')
 m.vertices=o3d.utility.Vector3dVector(np.asarray(m.vertices)*span+center);vv=np.asarray(m.vertices);ff=np.asarray(m.triangles).copy();nn=np.cross(vv[ff[:,1]]-vv[ff[:,0]],vv[ff[:,2]]-vv[ff[:,0]]);flip=(nn*(vv[ff[:,0]]-vv.mean(0))).sum(1)<0;ff[flip]=ff[flip][:,[0,2,1]];m.triangles=o3d.utility.Vector3iVector(ff);m.compute_vertex_normals();return m

def planes(m):
 v=np.asarray(m.vertices);f=np.asarray(m.triangles);a=v[f[:,0]];n=np.cross(v[f[:,1]]-a,v[f[:,2]]-a);norm=np.linalg.norm(n,axis=1);valid=norm>1e-20;n=n[valid]/norm[valid,None];a=a[valid];c=v.mean(0);flip=(n*(a-c)).sum(1)<0;n[flip]*=-1
 return n,(n*a).sum(1)

def contains_union(points,parts,tol=1e-8):
 points=np.asarray(points);inside=np.zeros(len(points),bool)
 for part in parts:
  vertices=np.asarray(part.vertices);ids=np.flatnonzero(~inside & (points>=vertices.min(0)-tol).all(1)&(points<=vertices.max(0)+tol).all(1))
  if not len(ids):continue
  n,d=planes(part)
  for chunk in np.array_split(ids,max(1,int(np.ceil(len(ids)/2048)))):
   inside[chunk]=((points[chunk]@n.T-d)<=tol).all(1)
 return inside

def enclose_samples(original,parts):
 # Keep every CAD vertex plus surface samples. Repair undercoverage locally;
 # never replace several separate solids with one global hull.
 original.compute_triangle_normals();samples=np.asarray(original.sample_points_uniformly(number_of_points=min(12000,max(800,len(original.triangles)))).points)
 points=np.vstack([np.asarray(original.vertices),samples]);missing=np.flatnonzero(~contains_union(points,parts));repaired=0
 if len(missing):
  scores=[]
  for part in parts:
   n,d=planes(part);chunks=[]
   for idx in np.array_split(missing,max(1,int(np.ceil(len(missing)/2048)))):chunks.append((points[idx]@n.T-d).max(1))
   scores.append(np.concatenate(chunks))
  assign=np.argmin(np.stack(scores),axis=0)
  for i,part in enumerate(parts):
   ids=missing[assign==i]
   if len(ids):parts[i]=hull_mesh(np.vstack([np.asarray(part.vertices),points[ids]]));repaired+=1
 covered=contains_union(points,parts)
 if not covered.all():raise ValueError('生成的凸包未能包覆检查样本，请提高模型质量后重试。')
 return parts,dict(samples=len(points),coverage=1.0,repaired_hulls=repaired,expanded_points=len(missing))

def surface_parts(mesh,thickness,tolerance):
 v=np.asarray(mesh.vertices);f=np.asarray(mesh.triangles);normals=np.cross(v[f[:,1]]-v[f[:,0]],v[f[:,2]]-v[f[:,0]]);weights=np.linalg.norm(normals,axis=1);valid=weights>1e-18;f=f[valid];normals=normals[valid];weights=weights[valid];normals/=weights[:,None]
 ray_scene=None;parents=list(range(len(f)));groups={i:set(t) for i,t in enumerate(f)};vectors={i:normals[i]*weights[i] for i in range(len(f))};lower={i:normals[i].copy() for i in range(len(f))};upper={i:normals[i].copy() for i in range(len(f))};edges={}
 for i,tri in enumerate(f):
  for j in range(3):edges.setdefault(tuple(sorted((int(tri[j]),int(tri[(j+1)%3])))),[]).append(i)
 boundaries={i:{tuple(sorted((int(t[j]),int(t[(j+1)%3])))) for j in range(3)} for i,t in enumerate(f)}
 pairs=[x for x in edges.values() if len(x)==2]
 def root(i):
  while parents[i]!=i:parents[i]=parents[parents[i]];i=parents[i]
  return i
 def polygon(points,ids):
  lookup={tuple(p):int(i) for p,i in zip(points,ids)};pts=sorted(lookup)
  def cross(a,b,c):return (b[0]-a[0])*(c[1]-a[1])-(b[1]-a[1])*(c[0]-a[0])
  lo=[]
  for x in pts:
   while len(lo)>1 and cross(lo[-2],lo[-1],x)<=0:lo.pop()
   lo.append(x)
  hi=[]
  for x in reversed(pts):
   while len(hi)>1 and cross(hi[-2],hi[-1],x)<=0:hi.pop()
   hi.append(x)
  boundary=lo[:-1]+hi[:-1];poly=np.asarray(boundary);area=abs((poly[:,0]*np.roll(poly[:,1],-1)-poly[:,1]*np.roll(poly[:,0],-1)).sum())/2 if len(poly)>2 else 0
  return area,{lookup[p] for p in boundary},[lookup[p] for p in boundary]
 def axes(n):
  a=np.cross(n,[1,0,0] if abs(n[0])<.8 else [0,1,0]);a/=np.linalg.norm(a);return np.stack([a,np.cross(n,a)],axis=1)
 changed=True
 while changed:
  changed=False
  for a,b in pairs:
   a,b=root(a),root(b)
   if a==b:continue
   summed=vectors[a]+vectors[b];length=np.linalg.norm(summed)
   if length<1e-15:continue
   n=summed/length;low=np.minimum(lower[a],lower[b]);high=np.maximum(upper[a],upper[b])
   if np.where(n>=0,low*n,high*n).sum()<.5:continue
   ids=groups[a]|groups[b];ids_list=list(ids);points=v[ids_list];depth=np.ptp(points@n)
   if depth>tolerance*.5:continue
   basis=axes(n);area,boundary,ordered=polygon((points-points.mean(0))@basis,ids_list);projected=np.dot(summed,n)/2
   merged_edges=boundaries[a]^boundaries[b]
   if abs(area-projected)>max(projected*1e-4,1e-16):
    # Check newly covered gaps against the original surface, including probes
    # across inner boundary edges. This avoids filling a large hole just
    # because its centre is absent from a coarse sampling pattern.
    poly=v[ordered];probes=[poly.mean(0)];probes.extend((poly+np.roll(poly,-1,axis=0))/2)
    for i,j in merged_edges:
     direction=np.cross(n,v[j]-v[i]);length=np.linalg.norm(direction)
     if length<1e-15:continue
     direction/=length;mid=(v[i]+v[j])/2
     for factor in (.5,.75,1):probes.extend([mid+direction*tolerance*factor,mid-direction*tolerance*factor])
    probes=np.asarray(probes);xy=probes@basis;outline=poly@basis;keep=np.ones(len(probes),bool)
    for k in range(len(outline)):
     edge=outline[(k+1)%len(outline)]-outline[k];d=xy-outline[k];keep&=(edge[0]*d[:,1]-edge[1]*d[:,0])>=-1e-12
    if ray_scene is None:
     ray_scene=o3d.t.geometry.RaycastingScene();ray_scene.add_triangles(o3d.t.geometry.TriangleMesh.from_legacy(mesh))
    distances=ray_scene.compute_distance(o3d.core.Tensor(probes[keep].astype(np.float32))).numpy() if keep.any() else np.array([0])
    if distances.max()>tolerance*.5:continue
   boundaries[a]=merged_edges;del boundaries[b];parents[b]=a;groups[a]=boundary if depth<max(1e-8,tolerance*1e-4) else ids;vectors[a]=summed;lower[a]=low;upper[a]=high;del groups[b];del vectors[b];del lower[b];del upper[b];changed=True
 result=[]
 for i,ids in groups.items():
  n=vectors[i]/np.linalg.norm(vectors[i]);points=v[list(ids)];result.append(hull_mesh(np.vstack([points+n*thickness/2,points-n*thickness/2])))
 return result

def mesh_json(mesh,limit=None):
 m=mesh.simplify_quadric_decimation(limit) if limit and len(mesh.triangles)>limit else mesh
 return dict(vertices=np.asarray(m.vertices).reshape(-1).tolist(),triangles=np.asarray(m.triangles).reshape(-1).tolist())

def write_obj(path,parts,scale=1,notes=None):
 offset=0
 with Path(path).open('w',encoding='utf8',newline='\n') as file:
  file.write('# MECH-GZC separate convex solids; original CAD axes and origin retained\n# units: '+('m' if scale==1 else 'mm')+'\n')
  if notes:
   for key,value in notes.items():file.write('# '+key+': '+str(value)+'\n')
  for i,m in enumerate(parts):
   file.write('o convex_%04d\ng convex_%04d\n'%(i+1,i+1))
   for v in np.asarray(m.vertices)*scale:file.write('v %.12g %.12g %.12g\n'%tuple(v))
   for f in np.asarray(m.triangles)+offset+1:file.write('f %d %d %d\n'%tuple(f))
   offset+=len(m.vertices)

def run(cfg,out):
 source=Path(cfg['stl']);unit=cfg.get('input_unit','mm');factor={'mm':.001,'m':1.0}[unit]
 emit('正在读取 STL，保留原始坐标系…');mesh=clean(o3d.io.read_triangle_mesh(local_geometry(source)));mesh.scale(factor,center=[0,0,0]);mesh.compute_vertex_normals();original_hash=hashlib.sha256(source.read_bytes()).hexdigest()
 out.mkdir(parents=True,exist_ok=True)
 thin_count=0
 result=dict(schema='mech-gzc-convex/v1',source=str(source),source_sha256=original_hash,input_unit=unit,internal_unit='m',bounds_m=[mesh.get_min_bound().tolist(),mesh.get_max_bound().tolist()],original_faces=len(mesh.triangles),source_watertight=mesh.is_watertight(),original=mesh_json(mesh,24000),hulls=[],generated=False)
 labels,counts,_=mesh.cluster_connected_triangles();labels=np.asarray(labels);component_meshes=[];components=[]
 for index,count in enumerate(counts):
  part=mesh_of(np.asarray(mesh.vertices),np.asarray(mesh.triangles)[labels==index]);part.remove_unreferenced_vertices();component_meshes.append(part)
  preview=mesh_json(part,max(12,int(24000*count/len(mesh.triangles))))
  components.append(dict(id=index,name='零件 %d'%(index+1),faces=int(count),mesh=preview,bounds_m=[part.get_min_bound().tolist(),part.get_max_bound().tolist()]))
 result.update(components=components,source_request={k:cfg[k] for k in ('stl','input_unit','tolerance_mm','sheet_thickness_mm','cache_root','component_thickness_mm','mode') if k in cfg})
 if cfg.get('action')=='preview':return result
 tolerance=float(cfg.get('tolerance_mm',1));
 if not np.isfinite(tolerance) or tolerance<=0:raise ValueError('贴合细节尺寸须为大于 0 的毫米数。')
 parts=[];checks=[];component_ids=[]
 def add_local(local,index,thin=False):
  parts.extend(local);component_ids.extend([index]*len(local));components[index]['open_mesh']=bool(thin)
 key=hashlib.sha256(json.dumps(dict(source=original_hash,unit=unit,tolerance=tolerance,sheet=cfg.get('sheet_thickness_mm',.1),mode=cfg.get('mode','decompose'),algorithm=5),sort_keys=True).encode()).hexdigest();cache=Path(cfg.get('cache_root',str(out/'component_cache')))/key;cache.mkdir(parents=True,exist_ok=True)
 emit('已识别 %d 个独立网格，开始分解凸包…'%len(counts));o3d.utility.random.seed(20261111)
 for index,count in enumerate(counts):
  emit('正在处理第 %d / %d 个网格（%d 个三角面）…'%(index+1,len(counts),count))
  override=cfg.get('component_thickness_mm',{}).get(str(index));sheet_value=float(override if override is not None else cfg.get('sheet_thickness_mm',.1))
  if not np.isfinite(sheet_value) or sheet_value<=0:raise ValueError('零件补厚值须大于 0。')
  cached=cache/(('%05d'%index)+(('_sheet_'+str(sheet_value)) if override is not None else '')+'.json')
  if cached.exists():
   try:
    saved=json.loads(cached.read_text('utf8'));local=[hull_mesh(np.asarray(m['vertices']).reshape(-1,3)) for m in saved['parts']];add_local(local,index,saved['thin']);checks.append(saved['check']);thin_count+=int(saved['thin']);continue
   except (ValueError,RuntimeError,KeyError):pass
  def remember(local,check,thin=False):
   temp=cached.with_suffix('.partial');temp.write_text(json.dumps(dict(parts=[mesh_json(m) for m in local],check=check,thin=thin),separators=(',',':')),'utf8');os.replace(temp,cached)
  component=component_meshes[index]
  v=np.asarray(component.vertices);f=np.asarray(component.triangles);singular=np.linalg.svd(v-v.mean(0),compute_uv=False)
  if singular[-1]<=max(singular[0]*1e-9,1e-12):
   thickness=sheet_value*.001
   if not np.isfinite(thickness) or thickness<=0:raise ValueError('模型包含无厚度面，请设置大于 0 的薄面补厚尺寸。')
   local=surface_parts(component,thickness,tolerance*.001);local,check=enclose_samples(component,local);add_local(local,index,True);checks.append(check);thin_count+=1;remember(local,check,True);continue
  closed=component.is_watertight()
  if not closed:
   thickness=sheet_value*.001
   if not np.isfinite(thickness) or thickness<=0:raise ValueError('开放表面补厚尺寸须大于 0。')
   component.orient_triangles();local=surface_parts(component,thickness,tolerance*.001);local,check=enclose_samples(component,local);add_local(local,index,True);checks.append(check);thin_count+=1;remember(local,check,True);continue
  hull=hull_mesh(v);convex=False
  if component.is_edge_manifold(False) and component.is_vertex_manifold():
   try:
    component.orient_triangles();convex=abs(hull_volume(component)/hull_volume(hull)-1)<1e-7
   except RuntimeError:pass
  if convex or cfg.get('mode')=='whole':local=[hull]
  else:
   raw=coacd.run_coacd(coacd.Mesh(v,f),threshold=tolerance*.001,real_metric=True,max_convex_hull=-1,preprocess_mode='off',preprocess_resolution=80,resolution=1500,mcts_nodes=10,mcts_iterations=30,mcts_max_depth=2,decimate=True,max_ch_vertex=128,pca=False,seed=20261111)
   if not raw:raise ValueError('凸包分解没有返回有效网格。')
   local=[hull_mesh(x[0]) for x in raw]
  local,check=enclose_samples(component,local);add_local(local,index);checks.append(check);remember(local,check)
 if cfg.get('mode')=='whole':parts=[hull_mesh(np.asarray(mesh.vertices))];component_ids=[-1]
 emit('分解完成，正在核对凸性、包覆与 OBJ 分块…')
 notes=dict(input_unit=unit,open_surface_components=thin_count,sheet_thickness_mm=float(cfg.get('sheet_thickness_mm',.1)),source_sha256=original_hash)
 full=out/'collision.obj';write_obj(full,parts,notes=notes)
 original_output=out/'collision_original_units.obj';write_obj(original_output,parts,1/factor,notes=notes)
 partdir=out/'convex_parts';partdir.mkdir(exist_ok=True)
 part_original=out/'convex_parts_original_units';part_original.mkdir(exist_ok=True)
 if cfg.get('write_parts',False):
  for i,part in enumerate(parts):
   write_obj(partdir/('convex_%04d.obj'%(i+1)),[part]);write_obj(part_original/('convex_%04d.obj'%(i+1)),[part],1/factor)
 result.update(hull_component_ids=component_ids,hull_keys=[hashlib.sha256(np.unique(np.round(np.asarray(m.vertices),10),axis=0).tobytes()).hexdigest() for m in parts],thin_components=thin_count,sheet_thickness_mm=float(cfg.get('sheet_thickness_mm',.1)),generated=True,tolerance_mm=tolerance,mode=cfg.get('mode','decompose'),hulls=[mesh_json(m) for m in parts],hull_count=len(parts),output_faces=sum(len(m.triangles) for m in parts),checks=checks,output_m=str(full),output_original=str(original_output),parts_directory=str(partdir),parts_original_directory=str(part_original),obj_object_count=len(parts),origin_preserved=True)
 return result

if __name__=='__main__':
 p=argparse.ArgumentParser();p.add_argument('--request',required=True);p.add_argument('--output',required=True);a=p.parse_args()
 try:
  cfg=json.loads(Path(a.request).read_text('utf-8-sig'));out=Path(a.output);result=run(cfg,out);target=out/'result.json';target.write_text(json.dumps(result,ensure_ascii=False,separators=(',',':'),allow_nan=False),'utf8');print(json.dumps(dict(type='done',path=str(target)),ensure_ascii=False),flush=True)
 except Exception as e:print(json.dumps(dict(type='error',message=str(e)),ensure_ascii=False),flush=True);sys.exit(1)
