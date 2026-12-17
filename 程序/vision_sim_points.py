"""Read completed Mech-Vision ProcedureOut records only. Never launch a job."""
import json
import math
import os
from pathlib import Path
import re
import sys


def norm(p):
    return os.path.normcase(os.path.normpath(str(p)))


def parse(log, projects):
    paths, results = {}, {}
    job = None
    for raw in log:
        line = re.sub(r'\x1b\[[0-9;]*m', '', raw).strip()
        if 'Project is loaded in ' in line:
            folder = line.split('Project is loaded in ',1)[1].rstrip('.')
            name = Path(folder).name
            paths[name] = norm(folder)
            results.pop(name,None)
            job=None
        start = re.search(r'工程\((.*?)\)开始执行',line)
        if start:
            job = start[1]
            results.pop(job,None)
        if '执行结束' in line:
            job=None
        if not job or job not in projects or paths.get(job)!=norm(projects[job][0]):
            continue
        if '输出 (' not in line or 'QJsonObject(' not in line:
            continue
        values, _ = json.JSONDecoder().raw_decode(line.split('QJsonObject(',1)[1])
        if 'poses' not in values:
            continue
        poses=values['poses']
        if not isinstance(poses,list) or not poses or len(poses)>5000:
            continue
        if any(not isinstance(p,list) or len(p)!=7 or not all(type(v) in (int,float) and math.isfinite(v) for v in p)
               or abs(sum(v*v for v in p[3:])-1)>0.001 for p in poses):
            continue
        results[job]=dict(name=job, job=projects[job][1], time=line[:23], poses=poses)
        job=None
    return list(results.values())


def main(viz,log):
    viz=Path(viz).resolve(strict=True)
    if viz.is_file():
        viz=viz.parent
    root=viz.parent
    solution=json.loads((root/'.msoln').read_text(encoding='utf-8-sig'))
    if solution['viz_project']!=viz.name:
        raise ValueError('方案与当前 Viz 工程不匹配')
    projects={name:(root/name,index) for name,index in solution['vis_projects'].items()
              if Path(name).name==name and (root/name).is_dir()}
    with Path(log).open('rb') as f:
        if f.seek(0,2)>64*1024*1024:
            raise ValueError('Vision 日志超过 64 MiB，请选择较小的本轮记录')
        f.seek(0)
        rows=parse((line.decode('utf8',errors='replace') for line in f),projects)
    if not rows:
        raise ValueError('没有匹配本方案的 Vision 输出。请检查已加载的工程和输出记录。')
    return dict(type='result',jobs=sorted(rows,key=lambda row:row['job']))


if __name__=='__main__':
    try:
        print(json.dumps(main(*sys.argv[1:])))
    except Exception as e:
        print(json.dumps(dict(type='error',message=str(e))))
        sys.exit(1)
