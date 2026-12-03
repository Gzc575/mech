"""Editable collision assemblies. Millimetre controls, metre CAD output, no device IO."""
import sys,json,hashlib,copy,math
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
import collision_model as c
import numpy as np

def number(value,label,positive=False):
 v=float(value)
 if not np.isfinite(v) or (positive and v<=0):raise ValueError(label+'须为有效'+('正数。' if positive else '数值。'))
 return v

def padded(mesh,op):
 amount=number(op.get('margin_mm',0),'加厚值')*.001
 if amount<0:raise ValueError('向外加厚值不能为负数。')
 if not amount:return mesh
 v=np.asarray(mesh.vertices)
 if op.get('mode','all')=='axis':
  axis={'x':0,'y':1,'z':2}.get(op.get('axis','z'))
  if axis is None:raise ValueError('请选择 X、Y 或 Z 方向。')
  delta=np.eye(3)[axis]*amount;side=op.get('side','both')
  if side not in ('both','positive','negative'):raise ValueError('加厚方向无效。')
  offsets=[delta,-delta] if side=='both' else [np.zeros(3),delta if side=='positive' else -delta]
  return c.hull_mesh(np.vstack([v+d for d in offsets]))
 # Parallel offset of every convex face, via the polar dual. No uniform scale:
 # each original supporting face moves out by exactly the requested distance.
 n,d=c.planes(mesh);center=v.mean(0);dist=d-n@center+amount
 dual=n/dist[:,None];cloud=c.o3d.geometry.PointCloud(c.o3d.utility.Vector3dVector(dual));hull,mapping=cloud.compute_convex_hull()
 points=[];mapping=np.array(mapping)
 for triangle in np.asarray(hull.triangles):
  ids=mapping[triangle];A=n[ids]
  if abs(np.linalg.det(A))<1e-12:continue
  point=np.linalg.solve(A,dist[ids])+center
  if (n@point-d<=amount+1e-8).all():points.append(point)
 if len(points)<4:raise ValueError('此凸包无法稳定向外加厚，请尝试指定方向。')
 result=c.hull_mesh(np.asarray(points))
 if not c.contains_union(v,[result]).all():raise ValueError('加厚结果没有完整包住原凸包。')
 return result

def cylinder(radius,length,segments=32):
 return c.o3d.geometry.TriangleMesh.create_cylinder(radius,length,resolution=segments,split=1)

def primitives(shape,cache,out):
 kind=shape.get('kind','box');p=shape.get('parameters',{})
 def mm(key,default):return number(p.get(key,default),key,True)*.001
 if kind=='stl':
  source=Path(shape.get('path',''))
  if not source.is_file():raise ValueError('补件 STL 不存在：'+str(source))
  expected=shape.get('source_sha256')
  if expected and hashlib.sha256(source.read_bytes()).hexdigest()!=expected:raise ValueError('补件 STL 已改变，请重新导入。')
  result=c.run(dict(stl=str(source),input_unit=shape.get('input_unit','mm'),tolerance_mm=shape.get('tolerance_mm',1),sheet_thickness_mm=shape.get('sheet_thickness_mm',.1),cache_root=cache,action='generate'),out)
  return [c.mesh_of(np.array(m['vertices']).reshape(-1,3),np.array(m['triangles']).reshape(-1,3)) for m in result['hulls']],result['source_sha256']
 if kind in ('box','cube'):
  x=mm('x',20);y=x if kind=='cube' else mm('y',20);z=x if kind=='cube' else mm('z',20)
  m=c.o3d.geometry.TriangleMesh.create_box(x,y,z);m.translate([-x/2,-y/2,-z/2]);return [m],''
 if kind=='cylinder':return [cylinder(mm('diameter',12)/2,mm('length',30))],''
 if kind=='sphere':return [c.o3d.geometry.TriangleMesh.create_sphere(mm('diameter',20)/2,resolution=12)],''
 if kind=='cone':
  h=mm('height',30);m=c.o3d.geometry.TriangleMesh.create_cone(mm('diameter',20)/2,h,resolution=32,split=1);m.translate([0,0,-h/2]);return [m],''
 if kind=='elbow':
  R=mm('bend_radius',20);r=mm('diameter',10)/2
  if r>=R:raise ValueError('弯头外径须小于弯曲半径的两倍。')
  rings=[]
  for angle in np.linspace(0,np.pi/2,13):
   radial=np.array([np.cos(angle),np.sin(angle),0]);center=R*radial
   rings.append(np.array([center+r*(radial*np.cos(a)+np.array([0,0,1])*np.sin(a)) for a in np.linspace(0,2*np.pi,24,endpoint=False)]))
  return [c.hull_mesh(np.vstack([rings[i],rings[i+1]])) for i in range(len(rings)-1)],''
 if kind in ('fitting','tee'):
  r=mm('diameter',12)/2;length=mm('length',30);parts=[cylinder(r,length)]
  collar=cylinder(r*1.35,length*.28,6);parts.append(collar)
  if kind=='tee':
   branch=cylinder(r,length*.7);branch.rotate(np.array([[0,0,1],[0,1,0],[-1,0,0]]),center=[0,0,0]);branch.translate([length*.25,0,0]);parts.append(branch)
  return parts,''
 raise ValueError('不支持的基础模型：'+kind)

def pose_parts(parts,shape):
 v=np.vstack([np.asarray(m.vertices) for m in parts]);origin=np.asarray(shape['_center_offset_m']) if '_center_offset_m' in shape else ((v.min(0)+v.max(0))/2 if shape.get('centered',True) else np.zeros(3))
 pose=np.array(shape.get('pose',[0]*6),float)
 if pose.shape!=(6,) or not np.isfinite(pose).all():raise ValueError('补件位置需要 XYZ 毫米和 Rx/Ry/Rz 度六个数。')
 x,y,z=np.deg2rad(pose[3:]);cx,sx=np.cos(x),np.sin(x);cy,sy=np.cos(y),np.sin(y);cz,sz=np.cos(z),np.sin(z)
 R=np.array([[cz,-sz,0],[sz,cz,0],[0,0,1]])@np.array([[cy,0,sy],[0,1,0],[-sy,0,cy]])@np.array([[1,0,0],[0,cx,-sx],[0,sx,cx]])
 result=[]
 for mesh in parts:result.append(c.hull_mesh((np.asarray(mesh.vertices)-origin)@R.T+pose[:3]*.001))
 return result

def blank():
 return dict(schema='mech-gzc-convex/v1',source='',source_sha256='',input_unit='mm',internal_unit='m',bounds_m=[[0]*3,[0]*3],original_faces=0,source_watertight=True,original=dict(vertices=[],triangles=[]),components=[],hulls=[],hull_component_ids=[],hull_keys=[],generated=True,thin_components=0,sheet_thickness_mm=.1,checks=[],tolerance_mm=1)

def run(cfg,out):
 out.mkdir(parents=True,exist_ok=True);edit=cfg.get('editor',{});source=cfg.get('source_request',{});base_path=Path(cfg.get('base_result',''))
 if source.get('stl'):
  source_file=Path(source['stl'])
  if not source_file.is_file():raise ValueError('原 STL 不存在，请重新选择。')
  expected=cfg.get('expected_source_sha256','')
  if expected and hashlib.sha256(source_file.read_bytes()).hexdigest()!=expected:raise ValueError('原 STL 与保存的编辑配置不一致，请重新选择，避免把加厚应用到错误零件。')
  if base_path.is_file():
   base=json.loads(base_path.read_text('utf8'))
   if hashlib.sha256(source_file.read_bytes()).hexdigest()!=base['source_sha256']:raise ValueError('原 STL 已改变，请重新载入后编辑。')
   desired=edit.get('component_thickness_mm',{})
   if base.get('source_request',{}).get('component_thickness_mm',{})!=desired:
    base=c.run(dict(source,action='generate',component_thickness_mm=desired),out/'regenerated')
    base_path=out/'base_result.json';base_path.write_text(json.dumps(base,ensure_ascii=False,separators=(',',':')),'utf8')
  else:
   base=c.run(dict(source,action='generate',component_thickness_mm=edit.get('component_thickness_mm',{})),out/'base')
   base_path=out/'base_result.json';base_path.write_text(json.dumps(base,ensure_ascii=False,separators=(',',':')),'utf8')
 else:base=blank();base_path=Path('')
 parts=[c.mesh_of(np.array(m['vertices']).reshape(-1,3),np.array(m['triangles']).reshape(-1,3)) for m in base['hulls']];ids=base.get('hull_component_ids',[]);keys=base.get('hull_keys',[])
 operations=sorted(edit.get('edits',[]),key=lambda op:0 if op.get('target')=='component' else 1)
 for op in operations:
  if op.get('target')=='hull' and str(op.get('id','')).startswith('addition:'):continue
  if op.get('target')=='component':indices=[i for i,cid in enumerate(ids) if cid==int(op['id'])]
  elif op.get('target')=='hull':indices=[i for i,key in enumerate(keys) if key==str(op['id'])]
  else:raise ValueError('加厚对象类型无效。')
  if not indices:raise ValueError('原零件或凸包已变化，无法匹配之前的加厚设置；请删除该设置并重新选择。')
  c.emit('正在加厚 %d 个凸包…'%len(indices))
  for order,index in enumerate(indices):
   parts[index]=padded(parts[index],op)
   if order and order%100==0:c.emit('加厚进度 %d / %d'%(order,len(indices)))
 base_count=len(parts);additions=[]
 for shape in edit.get('additions',[]):
  c.emit('正在创建补件：'+str(shape.get('name',shape.get('kind',''))))
  local,sha=primitives(shape,source.get('cache_root',str(out/'cache')),out/('addition_'+str(shape['id'])))
  local_keys=['addition:'+str(shape['id'])+':'+hashlib.sha256(np.unique(np.round(np.asarray(m.vertices),10),axis=0).tobytes()).hexdigest() for m in local]
  original_vertices=np.vstack([np.asarray(m.vertices) for m in local]);pivot=(original_vertices.min(0)+original_vertices.max(0))/2 if shape.get('centered',True) else np.zeros(3)
  if shape.get('padding'):local=[padded(m,shape['padding']) for m in local]
  placed=pose_parts(local,dict(shape,_center_offset_m=pivot));start=len(parts);parts.extend(placed);keys.extend(local_keys);ids.extend([-1]*len(placed))
  additions.append(dict(id=shape['id'],name=shape.get('name','补件'),start=start,count=len(placed),source_sha256=sha))

 for op in operations:
  if op.get('target')=='hull' and str(op.get('id','')).startswith('addition:'):
   indices=[i for i,key in enumerate(keys) if key==str(op['id'])]
   if not indices:raise ValueError('补件凸包已改变，请重新选择该凸包。')
   for index in indices:parts[index]=padded(parts[index],op)
 result=copy.deepcopy(base);result.update(hull_keys=keys,hull_component_ids=ids,hulls=[c.mesh_json(m) for m in parts],hull_count=len(parts),base_hull_count=base_count,output_faces=sum(len(m.triangles) for m in parts),addition_ranges=additions,editor=edit,generated=bool(parts),base_result=str(base_path) if source.get('stl') else '',source_request=source)
 output=out/'collision.obj';original=out/'collision_original_units.obj';c.write_obj(output,parts,notes=dict(editor=True,input_unit=base['input_unit']));c.write_obj(original,parts,1 if base['input_unit']=='m' else 1000)
 result.update(output_m=str(output),output_original=str(original),obj_object_count=len(parts))
 return result

if __name__=='__main__':
 import argparse
 p=argparse.ArgumentParser();p.add_argument('--request',required=True);p.add_argument('--output',required=True);a=p.parse_args()
 try:
  cfg=json.loads(Path(a.request).read_text('utf-8-sig'));out=Path(a.output);r=run(cfg,out);path=out/'result.json';path.write_text(json.dumps(r,ensure_ascii=False,separators=(',',':'),allow_nan=False),'utf8');print(json.dumps(dict(type='done',path=str(path)),ensure_ascii=False),flush=True)
 except Exception as e:print(json.dumps(dict(type='error',message=str(e)),ensure_ascii=False),flush=True);sys.exit(1)
