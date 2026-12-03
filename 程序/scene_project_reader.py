"""Read only the declared solution/project; resolve capture camera and calibration."""
import json
import sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
from solution_export import Document


def document(path):return Document(Path(path)).obj


def project_file(root,name,suffix):
    p=root/name
    if p.is_file():return p
    exact=p/(p.name+suffix)
    if exact.is_file():return exact
    if suffix=='.viz':
        for candidate in (p/(p.name+'.json'),p/'project.json'):
            if candidate.is_file():return candidate
    choices=list(p.glob('*'+suffix)) if p.is_dir() else []
    return choices[0] if len(choices)==1 else None


def captures(project):
    result=[]
    def walk(value):
        if isinstance(value,dict):
            eye=value.get('MechEye')
            if isinstance(eye,dict) and ('cameraId' in eye or 'ip' in eye):
                serial=eye.get('cameraId','');group=eye.get('calibGroupName','')
                calibration=project.parent/'calibration'/group/'extri_param.json'
                candidates=[calibration] if calibration.is_file() else list((project.parent/'calibration').glob('*/extri_param.json'))
                if serial:
                    matched=[p for p in candidates if p.parent.name.startswith(serial+'-')]
                    if matched:candidates=matched
                result.append(dict(step=value.get('objectName') or value.get('type','相机采集'),guid=value.get('guid',''),ip=eye.get('ip',''),serial=serial,
                    model=eye.get('cameraModel',''),user_set=eye.get('configGroupName',''),calibration_group=group,
                    calibration=str(calibration) if calibration.is_file() else (str(candidates[0]) if len(candidates)==1 else ''),
                    calibration_choices=[str(p) for p in candidates],virtual=bool(eye.get('virtualMode',False))))
            for k,child in value.items():
                if k not in ('MechEye','data_flows','ctrl_flows'):walk(child)
        elif isinstance(value,list):
            for child in value:walk(child)
    walk(document(project));return result


def solution(folder):
    root=Path(folder);root=root.parent if root.is_file() else root
    manifest=root/'.msoln'
    if not manifest.is_file():raise ValueError('请选择直接包含 .msoln 的方案文件夹。')
    data=document(manifest);rows=[]
    for name,index in data.get('vis_projects',{}).items():
        path=project_file(root,name,'.vis')
        try:camera=captures(path) if path else [];error='' if path else '工程文件不存在'
        except Exception as exc:camera=[];error=str(exc)
        rows.append(dict(name=name,index=index,path=str(path) if path else '',cameras=camera,error=error))
    rows.sort(key=lambda row:int(row['index']) if isinstance(row['index'],(int,float)) else 99999)
    viz=project_file(root,data.get('viz_project',''),'.viz') if data.get('viz_project') else None
    models=[]
    if viz:
        library=viz.parent/'model_library'
        if library.is_dir():
            models=[dict(name=p.stem,path=str(p)) for p in sorted(library.rglob('*')) if p.is_file() and p.suffix.lower()=='.stl']
    return dict(solution=str(root),name=root.name,projects=rows,viz_project=str(viz.parent) if viz else '',models=models)


if __name__=='__main__':
    try:print(json.dumps(dict(type='solution',solution=solution(sys.argv[1])),ensure_ascii=False),flush=True)
    except Exception as exc:print(json.dumps(dict(type='error',message=str(exc)),ensure_ascii=False),flush=True);sys.exit(1)
