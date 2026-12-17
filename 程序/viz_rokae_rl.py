"""Export a local RL draft from a saved Viz workflow. Never connects to a controller."""
import argparse
import hashlib
import json
import math
import re
import sys
import tempfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from robot_program_export import Document, inspect_workflow, project_file, publish_move
from native_robot_profiles import motions, write


def active_scope(mission):
    """Descend only through sole entry groups without an outer continuation."""
    outer = {}
    while True:
        tasks = mission['tasks']
        edges = mission['transitions']
        entry = mission['entry']['guid']
        starts = [e['dest_guid'] for e in edges if e['source_guid'] == entry]
        nodes = {x['guid']: x for x in tasks}
        if len(nodes) != len(tasks) or entry in nodes or outer.keys() & nodes.keys():
            raise ValueError('步骤 GUID 重复。')
        group = nodes.get(starts[0]) if len(starts) == 1 else None
        if not group or group['type'] != 'procedure':
            return mission, outer
        if group.get('skipExec') or any(e['source_guid'] == group['guid'] for e in edges):
            raise ValueError('入口组合已跳过或含外层后续连线，无法独立展开。')
        outer.update(nodes)
        mission = group


def inspect(path):
    path = path.resolve(strict=True)
    source = project_file(path.parent, path.name, '.viz')
    if not source or source.suffix.lower() not in ('.viz', '.json'):
        raise ValueError('请先在 Viz 保存工程，或直接选择唯一的工程文件。')
    doc = Document(source)
    robots = doc.obj.get('robots', [])
    if len(robots) != 1 or not re.match(r'^(ROKAE|珞石)(?:[_ .-]|$)', robots[0].get('robot_type',''), re.I):
        raise ValueError('工程必须有且仅有一台明确标识为 ROKAE 的机器人。')
    mission, outer = active_scope(doc.obj['mission'])
    nodes = {x['guid']: x for x in mission['tasks']}
    if len(nodes) != len(mission['tasks']):
        raise ValueError('步骤 GUID 重复。')
    entry = mission['entry']['guid']
    edges = {}
    for edge in mission['transitions']:
        edges.setdefault(edge['source_guid'], []).append(edge)
    ordered, seen, todo = [], {entry}, [entry]
    while todo:
        src = todo.pop(0)
        for edge in sorted(edges.get(src, []), key=lambda e:e['out_port']):
            dest = edge['dest_guid']
            if dest in seen:
                continue
            if dest not in nodes:
                raise ValueError('流程连线缺少目标。')
            seen.add(dest)
            todo.append(dest)
            ordered.append(nodes[dest])
    if not ordered:
        raise ValueError('Viz 入口没有连接到任务。')
    if any(x['type'] == 'procedure' for x in ordered):
        raise ValueError('暂不支持流程中途调用步骤组合。')
    points, vision = [], None
    if any(x['type'] in ('visual_look','visual_move') for x in ordered):
        services = list(dict.fromkeys(x['vision_name'] for x in ordered if x.get('vision_name')))
        if not any(x['type'] in ('move','visual_move') and x.get('sendTarget') and not x.get('skipExec') for x in ordered):
            raise ValueError('没有启用发送目标的移动步骤，请核对 Viz 设置。')
        vision = {'vision_service':' / '.join(services)}
        for x in ordered:
            ports = {}
            for e in edges.get(x['guid'],[]):
                ports.setdefault(str(e['out_port']), []).append(nodes.get(e['dest_guid'], mission['entry'])['taskID'])
            points.append(dict(step=x['taskID'], name=x.get('objectName',''), motion=x['type'],
                               ports=ports, service=x.get('vision_name'), send=x.get('sendTarget'),
                               skipped=x.get('skipExec'), target=x.get('target'),kind=x.get('move_target_type'),
                               motion_type=x.get('motion_type'), parameters={k:v for k,v in x.items()
                               if k not in ('scene_pos','guid','objectName','taskID','type','target','tasks')}))
    else:
        points, vision = inspect_workflow(dict(doc.obj, mission=mission))
    if any(type(p['step']) is not int for p in points):
        raise ValueError('步骤编号无效。')
    if len({p['step'] for p in points}) != len(points):
        raise ValueError('定点编号重复。')
    for _, p, joints in motions([] if vision else points):
        if not all(math.isfinite(float(x)) for x in joints):
            raise ValueError('关节角超出数值范围。')
    return dict(type='result', workflow=str(source), robot=robots[0]['robot_type'],
                digest=hashlib.sha256(doc.raw).hexdigest(), points=points, visual=bool(vision),
                service=vision['vision_service'] if vision else '')


def generate(args):
    result = inspect(args.workflow)
    if not args.output:
        return result
    if result['digest'] != args.digest:
        raise ValueError('工程已修改，请重新读取并核对点位。')
    source = Path(result['workflow'])
    output = args.output.resolve()
    if output.exists() or output.is_relative_to(source.parent):
        raise ValueError('请在工程外选择新的输出目录。')
    lines = ['GLOBAL PROC GZC_Export()', '    VAR jointtarget targetAxes;']
    if result['visual']:
        # Only Viz resolves branches, relative and workpiece targets. No inferred physical moves.
        lines.append('    // Viz source SHA256 ' + result['digest'])
        lines.append('    // Branches and targets stay in Viz. Read one complete packet only.')
        for point in result['points']:
            summary = json.dumps([point[k] for k in ('step','motion','ports')], ensure_ascii=True)
            lines.append('    // Step, type, output ports: ' + summary)
            target = point['target']
            if isinstance(target, list) and len(target) in (6, 7) and all(type(x) in (int, float) and math.isfinite(x) for x in target):
                lines.append('    // Viz raw target: ' + ', '.join(format(x,'.9g') for x in target))
        lines += ['    targetAxes=CJointT();', '    MM_Init_Socket("MM_Socket",10);',
                  '    MM_Socket_Close();','    MM_Socket_Open();','    MM_Status=0;',
                  '    MM_Start_Viz(1,targetAxes);','    IF (MM_Status!=2103)',
                  '        MM_Socket_Close();','        RETURN;','    ENDIF',
                  '    MM_Status=0;', '    MM_Last_Data=0;', '    MM_Pos_Num=0;',
                  '    MM_Get_VizData(1);','    MM_Socket_Close();',
                  '    IF (MM_Status!=2100 || MM_Last_Data!=1 || MM_Pos_Num<1 || MM_Pos_Num>20)',
                  '        RETURN;', '    ENDIF', '    For(int idx from 1 to MM_Pos_Num)',
                  '        MM_Get_JPR(idx);', '    ENDFOR']
        result['mode']='由已加载的同一 Viz 工程规划。仅解析单包完整路径，不执行运动。按 ports 追踪分支，列表顺序不是运动顺序。'
    else:
        if not re.fullmatch('[a-zA-Z][a-zA-Z0-9_]{0,30}', args.abb_tool or ''):
            raise ValueError('请填写控制器中已定义的工具变量名。')
        result['mode']='MoveAbsJ / v50 / fine / wobj0'
        result['tool']=args.abb_tool
        for _, p, joints in motions(result['points']):
            lines.append(f"    // Viz step {p['step']}")
            lines.append('    targetAxes=CJointT();')
            lines.extend(f'    targetAxes.robax[{n}]={v};' for n, v in enumerate(joints, 1))
            lines.append(f'    MoveAbsJ(targetAxes,v50,fine,{args.abb_tool},wobj0);')
    with tempfile.TemporaryDirectory(dir=output.parent) as tmp:
        stage = Path(tmp) / 'draft'
        (stage / 'Task_List').mkdir(parents=True)
        write(stage / 'Task_List', 'GZC_Export.mod', lines + ['ENDPROC'])
        (stage / '点位核对.json').write_text(json.dumps(dict(result, verified=False), ensure_ascii=False, indent=2), 'utf-8')
        if hashlib.sha256(source.read_bytes()).hexdigest() != args.digest:
            raise ValueError('工程已修改，请重新读取。')
        publish_move(stage, output)
    return dict(type='result', output=str(output))


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('workflow', type=Path)
    parser.add_argument('--output', type=Path)
    parser.add_argument('--digest')
    parser.add_argument('--abb-tool')
    try:
        print(json.dumps(generate(parser.parse_args()), ensure_ascii=False))
    except Exception as error:
        print(json.dumps(dict(type='error', message=str(error)), ensure_ascii=False))
        sys.exit(1)
