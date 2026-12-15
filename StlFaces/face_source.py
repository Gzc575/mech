"""Original-resolution STL/point-cloud preview for measurement. Source is never written."""
import hashlib,sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
from scene_locator import local_geometry,o3d
import numpy as np

def source_hash(path):
 digest=hashlib.sha256()
 with Path(path).open('rb') as stream:
  for block in iter(lambda:stream.read(1024*1024),b''):digest.update(block)
 return digest.hexdigest()
def load_stl(path, unit):
 if unit not in ('m','mm'):raise ValueError('请选择 STL 实际单位。')
 fingerprint=source_hash(path)
 mesh=o3d.io.read_triangle_mesh(local_geometry(path))
 if source_hash(path)!=fingerprint:raise ValueError('读取期间 STL 文件发生变化，请重新载入。')
 mesh.remove_duplicated_vertices();mesh.remove_degenerate_triangles();mesh.remove_duplicated_triangles()
 mesh.remove_unreferenced_vertices()
 if not len(mesh.triangles) or not np.isfinite(np.asarray(mesh.vertices)).all():
  raise ValueError('STL 没有可用的有效三角面。')
 if unit=='mm':mesh.scale(.001,center=(0,0,0))
 return mesh,fingerprint
