"""Offline standard-interface reply and saved-workflow preview."""
import hashlib
import json
import math
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from robot_program_export import solution_workflow
from solution_export import Document
from viz_round_export import inspect_workflow


def read_replies(text, source, representation):
    allowed = {'vision': {100, 102}, 'viz': {200, 205}}
    points, command, complete = [], None, False
    total_segments = 0
    for segment, line in enumerate((line for line in text.splitlines() if line.strip()), 1):
        total_segments = segment
        if complete or segment > 128:
            raise ValueError('存在多个批次或分段过多，请只导入一次取点结果。')
        row = [v.strip() for v in line.strip().rstrip(',').split(',')]
        if len(row) < 2:
            raise ValueError(f'第 {segment} 段缺少指令号或状态码。')
        cmd, status = map(int, row[:2])
        if cmd not in allowed[source] or (command is not None and cmd != command):
            raise ValueError(f'第 {segment} 段的指令与所选来源不一致。')
        command = cmd
        if source == 'vision' and status == 1002 and segment == 1:
            complete = True
            continue
        success = 1100 if source == 'vision' else 2100
        if status != success:
            raise ValueError(f'第 {segment} 段返回失败状态 {status}。')
        if len(row) < 5:
            raise ValueError(f'第 {segment} 段缺少分段或点数。')
        last, count, index = map(int, row[2:5])
        if last not in (0, 1) or not 0 <= count <= 50 or len(row) != 5+count*8:
            raise ValueError(f'第 {segment} 段的标志、点数或字段长度无效。')
        if count == 0 and (not last or source == 'viz'):
            raise ValueError(f'第 {segment} 段缺少有效路径点。')
        if source == 'vision' and index != 0:
            raise ValueError(f'第 {segment} 段的保留字段无效。仅支持工具位姿返回格式。')
        if source == 'viz' and index < 0:
            raise ValueError(f'第 {segment} 段的视觉移动位置无效。')
        for pos in range(count):
            fields = row[5+pos*8:13+pos*8]
            values = list(map(float,fields[:6]))
            if not all(map(math.isfinite,values)):
                raise ValueError(f'第 {segment} 段有无效坐标。')
            label,tool = map(int,fields[6:])
            points.append(dict(No=len(points)+1,Segment=segment,
                               Kind='关节角' if representation=='joint' else '工具位姿',
                               Values=' / '.join(format(v,'.9g') for v in values),
                               Label=label,Tool=tool,Hint=('本段视觉移动位置 '+str(index)) if source=='viz' else ''))
        complete = last==1
    if command is None or not complete:
        raise ValueError('没有完整批次。请核对最后一段及结束标志。')
    if source=='vision' and representation!='tcp':
        raise ValueError('Vision 预览仅支持工具位姿格式。')
    return dict(command=command,points=points,segments=total_segments)


def inspect_project(path, solution):
    source = solution_workflow(path) if solution else path.resolve(strict=True)
    doc = Document(source)
    rows, seen = [], set()

    def group(data, scope):
        entry = data['entry']['guid']
        nodes = {n['guid']:n for n in data['tasks']}
        if entry in nodes or len(nodes)!=len(data['tasks']) or seen.intersection(nodes):
            raise ValueError('工程有重复的节点标识。')
        seen.update(nodes)
        labels = {k:str(n['taskID']) for k,n in nodes.items()}
        by_source = {}
        for edge in data['transitions']:
            start, end = edge['source_guid'], edge['dest_guid']
            if (start!=entry and start not in nodes) or end not in nodes:
                raise ValueError('工程存在无法定位的连线。')
            by_source.setdefault(start,[]).append((edge['out_port'], end))
        reached, todo = set(), [entry]
        while todo:
            key = todo.pop(0)
            if key in reached:
                continue
            reached.add(key)
            todo.extend(end for _,end in by_source.get(key,()))
            if key not in nodes:
                continue
            n = nodes[key]
            rows.append(dict(No=labels[key],Scope=scope,Name=n.get('objectName') or "",
                             Kind=n['type'],Send='是' if n.get("sendTarget") else '否',
                             Links=' / '.join(f'{port} → {labels[end]}' for port,end in by_source.get(key,())),
                             Hint='跳过执行' if n.get('skipExec') else ''))
            if n['type']=='procedure' and not n.get('skipExec'):
                group(n,scope+"/"+labels[key])

    group(doc.obj['mission'],"主流程")
    try:
        points,binding = inspect_workflow(doc.obj)
        export = dict(allowed=True, reason=f'现有离线导出器可处理 {len(points)} 个定点。'
                      + ('仅识别一轮取路径链。' if binding else ''))
    except (ValueError, KeyError, TypeError) as exc:
        export = dict(allowed=False,reason=str(exc))
    robots=doc.obj.get('robots',[])
    return dict(source=str(source),digest=hashlib.sha256(doc.raw).hexdigest(),nodes=rows,
                model=robots[0].get('robot_type','') if len(robots)==1 else '',export=export)


if __name__ == '__main__':
    try:
        request = json.loads(Path(sys.argv[1]).read_text('utf-8-sig'))
        path = Path(request['path'])
        if request['kind']=='workflow':
            result = inspect_project(path,request['solution'])
        else:
            if path.stat().st_size>1024*1024:
                raise ValueError('回包文件超过 1 MiB。')
            result = read_replies(path.read_text('utf-8-sig'),request['kind'],request['representation'])
            result['source']=str(path)
        print(json.dumps(dict(type='result',**result),ensure_ascii=True))
    except (OSError, ValueError, TypeError, KeyError, RecursionError) as error:
        print(json.dumps(dict(type='error',message=str(error)),ensure_ascii=True))
        sys.exit(1)
