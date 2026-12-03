"""Resolve camera-management sources once, without device or project writes."""
import json,sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
from scene_project_reader import solution,captures
from viz_scene_reader import Reader

def context(q):
    preferred=q.get('vision_path','').strip();viz=q.get('project','').strip();root=q.get('solution','').strip();warning=''
    data=None
    if root and (Path(root)/'.msoln').is_file():data=solution(root)
    if not viz and data:viz=data.get('viz_project','')
    live=None;r=Reader()
    try:
        r.attach(viz,minimal=True)
        live=dict(pid=r.pid,created=r.created,project=r.project,port=r.port)
        viz=r.project
    except (ValueError,ImportError) as error:warning='Viz 通信环境未就绪。'+str(error)
    finally:r.close()
    if data is None:
        candidates=[]
        for path in [Path(preferred).parent if preferred else None,Path(viz) if viz else None]:
            if path is None:continue
            if path.suffix.lower() in ('.viz','.json'):path=path.parent
            candidates.extend([path,path.parent])
        manifest=next((p for p in candidates if (p/'.msoln').is_file()),None)
        if manifest:data=solution(manifest)
        else:
            station=(Path(viz).parent if Path(viz).suffix.lower() in ('.viz','.json') else Path(viz)).parent if viz else (Path(preferred).parent.parent if preferred else None)
            files=[]
            if station and station.is_dir():
                files=list(station.glob('*.vis'))+[p for f in station.iterdir() if f.is_dir() for p in f.glob('*.vis')]
            rows=[]
            for path in files:
                try:rows.append(dict(name=path.stem,path=str(path),cameras=captures(path),error=''))
                except (OSError,ValueError):continue
            data=dict(solution=str(station) if station else '',projects=rows,viz_project=viz,models=[],name=station.name if station else '')
    if preferred and Path(preferred).is_file() and not any(Path(p['path']).resolve()==Path(preferred).resolve() for p in data['projects'] if p.get('path')):
        data['projects'].append(dict(name=Path(preferred).stem,path=preferred,cameras=captures(Path(preferred)),error=''))
    available=[p for p in data['projects'] if p.get('cameras') and not p.get('error')]
    selected=next((p for p in available if preferred and Path(p['path']).resolve()==Path(preferred).resolve()),None)
    if selected is None and not preferred and len(available)==1:selected=available[0]
    # An explicit target stays bound even when no live session matches it.
    # Never silently fall through to a different open project.
    return dict(type='camera_context',solution=data,project=viz,selected_project=selected,source_info=live,warning=warning)

if __name__=='__main__':
    try:print(json.dumps(context(json.loads(Path(sys.argv[1]).read_text('utf-8-sig'))),ensure_ascii=False))
    except Exception as error:print(json.dumps(dict(type='error',message=str(error)),ensure_ascii=False));sys.exit(1)
