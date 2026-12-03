"""Create a local STL cache for selection; never modify the Viz project or original CAD."""
import json,sys,hashlib,shutil
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
from scene_locator import o3d,local_geometry
from surface_mesh import source_hash
import numpy as np

def execute(q):
    source=Path(q['tool']['model_file']);before=source_hash(source)
    scale=q['tool']['model_scale']
    mesh=o3d.io.read_triangle_mesh(local_geometry(source))
    if source_hash(source)!=before:raise ValueError('读取期间夹具文件改变，请重新选择。')
    vertices=np.asarray(mesh.vertices)
    faces=np.asarray(mesh.triangles)
    if not len(vertices) or not len(faces) or not np.isfinite(vertices).all():raise ValueError('夹具模型没有有效三角面。')
    vertices*=np.asarray(scale)
    mesh.remove_degenerate_triangles();mesh.compute_triangle_normals()
    key=hashlib.sha256((before+json.dumps(scale)).encode()).hexdigest()
    target=Path(q['cache'])/(key+'.stl');target.parent.mkdir(parents=True,exist_ok=True)
    if not target.is_file():
        temp=target.with_name(key+'.tmp.stl')
        if not o3d.io.write_triangle_mesh(str(temp),mesh,write_ascii=False):raise ValueError('未能生成夹具模型缓存。')
        temp.replace(target)
    result=dict(q,stl=str(target.resolve()),source_sha256=before,stl_sha256=source_hash(target),stl_scale=1,triangles=len(mesh.triangles))
    return result
if __name__=='__main__':
    try:
        q=json.loads(Path(sys.argv[1]).read_text('utf-8-sig'))
        result=execute(q);result['type']='done'
        print(json.dumps(result,ensure_ascii=False),flush=True)
    except Exception as ex:
        print(json.dumps(dict(type='error',message=str(ex)),ensure_ascii=False),flush=True);sys.exit(1)
