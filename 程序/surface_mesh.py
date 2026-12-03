"""Original-resolution STL/point-cloud preview for measurement. Source is never written."""
import hashlib,json,sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
from scene_locator import local_geometry,o3d
import numpy as np

def source_hash(path):
 digest=hashlib.sha256()
 with Path(path).open('rb') as stream:
  for block in iter(lambda:stream.read(1024*1024),b''):digest.update(block)
 return digest.hexdigest()
def run(cfg):
 path=Path(cfg['path'])
 if cfg.get('action')=='cloud':
  cloud=o3d.io.read_point_cloud(local_geometry(path));points=np.asarray(cloud.points);points=points[np.isfinite(points).all(axis=1)]
  if not len(points):raise ValueError('点云没有有效坐标。')
  indexes=np.linspace(0,len(points)-1,min(len(points),20000),dtype=int)
  return dict(points=points[indexes].reshape(-1).tolist(),point_count=len(points))
 unit=cfg.get('unit','mm')
 if unit not in ('m','mm'):raise ValueError('请选择 STL 实际单位。')
 fingerprint=source_hash(path)
 mesh=o3d.io.read_triangle_mesh(local_geometry(path))
 if source_hash(path)!=fingerprint:raise ValueError('读取期间 STL 文件发生变化，请重新载入。')
 mesh.remove_duplicated_vertices();mesh.remove_degenerate_triangles();mesh.remove_duplicated_triangles()
 vertices=np.asarray(mesh.vertices)*(.001 if unit=='mm' else 1);triangles=np.asarray(mesh.triangles)
 if not len(triangles) or not np.isfinite(vertices).all():raise ValueError('STL 没有可测量的有效三角面。')
 return dict(vertices=vertices.reshape(-1).tolist(),triangles=triangles.reshape(-1).tolist(),unit='m',source_unit=unit,triangle_count=len(triangles),original_resolution=True,source_sha256=fingerprint)
if __name__=='__main__':
 try:
  cfg=json.loads(Path(sys.argv[1]).read_text('utf-8-sig'));out=Path(sys.argv[2]);out.parent.mkdir(parents=True,exist_ok=True);out.write_text(json.dumps(run(cfg),allow_nan=False),'utf8');print(json.dumps(dict(type='done',path=str(out))),flush=True)
 except Exception as exc:print(json.dumps(dict(type='error',message=str(exc)),ensure_ascii=False),flush=True);sys.exit(1)
