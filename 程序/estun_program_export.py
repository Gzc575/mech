"""Export a supported Viz test workflow into an isolated ESTUN interface project."""
import argparse
import hashlib
import ipaddress
import json
import math
from pathlib import Path
import re
import shutil
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
from solution_export import Document, publish_move


PROGRAM = 'GZC_EXPORT'
PROJECT = 'MM_Interface'


def fixed_point(node):
    name = f"{node.get('taskID')} {node.get('objectName', '')}"
    target = node.get('target')
    unsupported = ('skipExec', 'useGlobalVariable', 'approachEnabled', 'departureEnabled',
                   'avoidanceMode', 'planFailureOutPort', 'xOffset', 'yOffset', 'zOffset', 'pick_place')
    if (node['type'] != 'move' or node.get('move_target_type') != 0 or
            node.get('motion_type') not in (0, 1) or any(node.get(k) for k in unsupported) or
            not isinstance(target, list) or len(target) != 6 or
            any(type(v) not in (int, float) or not math.isfinite(v) for v in target)):
        raise ValueError(f'步骤 {name} 无法作为固定点导出。需要六轴关节目标的定点移动。')
    return dict(step=node['taskID'], name=node.get('objectName', ''), guid=node['guid'],
                motion=('MovJ', 'MovL')[node['motion_type']],
                degrees=[math.degrees(value) for value in target])


def fixed_steps(project):
    mission = project['mission']
    tasks = {step['guid']: step for step in mission['tasks']}
    if len(tasks) != len(mission['tasks']):
        raise ValueError('Viz 步骤标识重复。')
    edges = {}
    for edge in mission['transitions']:
        edges.setdefault(edge['source_guid'], []).append(edge)
    current = mission['entry']['guid']
    seen = {current}
    points = []
    while current in edges:
        outgoing = edges[current]
        if len(outgoing) != 1 or outgoing[0]['out_port'] != 0:
            raise ValueError('首版仅支持无分支的定点链，请在本地测试工程中提取需要导出的直线流程。')
        current = outgoing[0]['dest_guid']
        if current in seen or current not in tasks:
            raise ValueError('步骤连线包含循环或缺失的目标。')
        seen.add(current)
        node = tasks[current]
        if node['type'] == 'procedure_exit' and current not in edges:
            break
        points.append(fixed_point(node))
    if not points or len(seen - {mission['entry']['guid']}) != len(tasks):
        raise ValueError('未找到完整的固定点链，或存在未连接的步骤。')
    return points


def crlf(path, lines):
    path.write_bytes(('\r\n'.join(lines) + '\r\n').encode('ascii'))


def guard(lines, condition, message, close=True):
    lines.extend([f'IF ( {condition} ) THEN',
                  f'SetRtWarning{{msg="{message}",eid=80001}}'])
    if close:
        lines.append('CALL MM_CLOSE_SOCKET')
    lines.extend(['RETURN', 'ENDIF'])


def program_lines(points, after, execute_path, tool, require_visual=False):
    lines = ['Start:', 'CALL MM_INIT_SKT', 'CALL MM_OPEN_SOCKET']
    guard(lines, 't_p.SOCKET_RET.value ~= 0', 'GZC socket open failed', close=False)
    for number, point in enumerate(points, 1):
        lines.append(f'{point["motion"]}{{P=t_l.APOS{number}}}')
        if point['step'] != after:
            continue
        lines.extend(['t_p.SEND_ROBOT_DATA_TYPE.value = 1', 't_p.MM_STATUS.value = 0',
                      't_p.MM_CMD.value = 0', 'CALL MM_START_VIZ'])
        guard(lines, 't_p.SOCKET_RET.value ~= 0', 'GZC start transport failed')
        guard(lines, 't_p.MM_CMD.value ~= 201', 'GZC start reply mismatch')
        guard(lines, 't_p.MM_STATUS.value ~= 2103', 'GZC Viz start rejected')
        lines.extend(['t_p.POS_JPS.value = 1', 't_p.GET_ALL_POSE.value = 0',
                      't_p.PATH_NUM.value = 0', 't_p.RECV_MSG_NUM.value = 0',
                      't_p.MM_STATUS.value = 0', 't_p.MM_CMD.value = 0'])
        if require_visual:
            lines.append('t_p.VISUAL_MOVE_IN_PATH.value = 0')
        lines.append('CALL MM_GET_VIZ_DATA')
        guard(lines, 't_p.SOCKET_RET.value ~= 0', 'GZC path transport failed')
        guard(lines, 't_p.MM_CMD.value ~= 205', 'GZC path reply mismatch')
        guard(lines, 't_p.MM_STATUS.value ~= 2100', 'GZC path rejected')
        guard(lines, 't_p.GET_ALL_POSE.value ~= 1', 'GZC path was split')
        guard(lines, 't_p.PATH_NUM.value < 1', 'GZC path empty')
        guard(lines, 't_p.PATH_NUM.value > 4', 'GZC path exceeds four points')
        guard(lines, 't_p.RECV_MSG_NUM.value ~= ( 5 + t_p.PATH_NUM.value * 8 )',
              'GZC incomplete path payload')
        if require_visual:
            guard(lines, 't_p.VISUAL_MOVE_IN_PATH.value < 1', 'GZC visual waypoint missing')
            guard(lines, 't_p.VISUAL_MOVE_IN_PATH.value > t_p.PATH_NUM.value', 'GZC invalid visual waypoint')
        if execute_path:
            # Check every tool ID before executing the first returned point.
            lines.extend(['FOR t_l.INT0.value = 1 , t_l.INT0.value <= t_p.PATH_NUM.value , '
                          't_l.INT0.value = t_l.INT0.value + 1 DO',
                          't_p.USE_NUM.value = t_l.INT0.value', 'CALL MM_GET_JPS'])
            guard(lines, f't_p.USE_TOOLID.value ~= {tool}', 'GZC returned tool mismatch')
            lines.extend(['ENDFOR'])
        lines.extend(['FOR t_l.INT0.value = 1 , t_l.INT0.value <= t_p.PATH_NUM.value , '
                      't_l.INT0.value = t_l.INT0.value + 1 DO',
                      't_p.USE_NUM.value = t_l.INT0.value', 'CALL MM_GET_JPS'])
        if execute_path:
            lines.append('MovJ{P=t_p.USE_JPS}')
        lines.append('ENDFOR')
        if not execute_path:
            lines.extend(['CALL MM_CLOSE_SOCKET', 'RETURN'])
            break
    return lines + ['CALL MM_CLOSE_SOCKET', 'End;']


def write_program(folder, points, lines):
    crlf(folder / f'{PROGRAM}.erp', lines)
    declarations = ['INT0={_type="INT",value=0,saveflag=true}']
    for number, point in enumerate(points, 1):
        values = point['degrees'] + [0] * 10
        fields = ','.join(f'a{i}={value:.6f}' for i, value in enumerate(values, 1))
        declarations.append(f'APOS{number}={{_type="APOS",{fields}}}')
    crlf(folder / f'{PROGRAM}.erd', declarations)
    used = dict.fromkeys(f'{scope}:{name}' for line in lines
                         for scope, name in re.findall(r'\bt_([lp])\.(\w+)', line))
    crlf(folder / f'{PROGRAM}.mk', ['##'.join(used) + '##'])
    index = []
    for number, line in enumerate(lines[1:], 2):
        references = [f'{PROJECT}|{PROGRAM}|{name}' if scope == 'l' else f'{PROJECT}|{name}'
                      for scope, name in re.findall(r'\bt_([lp])\.(\w+)', line)]
        calls = re.findall(r'^CALL (\w+)$', line)
        references.extend(f'{PROJECT}|@{name}' for name in calls)
        index.append(f'{number}={{{",".join(references) + "," if references else ""}}}')
    crlf(folder / 'VarE' / f'{PROGRAM}.var', index)
    references = re.findall(r'\bt_l\.(\w+)', '\n'.join(lines))
    pointer = f'{PROJECT}|{PROGRAM},'
    crlf(folder / 'VarC' / f'{PROGRAM}.var',
         [f'{name}={{{pointer * references.count(name)}}}' for name in sorted(set(references))])
    reverse = folder / f'{PROJECT}.var'
    source = reverse.read_bytes()
    references = re.findall(r'^CALL (\w+)$|\bt_p\.(\w+)', '\n'.join(lines), re.M)
    names = ['@' + call if call else variable for call, variable in references]
    for name in sorted(set(names)):
        marker = rb'^(' + name.encode('ascii') + rb'=\{[^\r\n}]*)(\})'
        addition = f'{PROJECT}|{PROGRAM},'.encode('ascii') * names.count(name)
        source, count = re.subn(marker, lambda m: m[1] + addition + m[2], source, count=1, flags=re.M)
        if not count:
            source += name.encode('ascii') + b'={' + addition + b'}\r\n'
    reverse.write_bytes(source)


def copy_interface(template, staging, host, port):
    folder = shutil.copytree(template, staging / template.name)
    init = folder / 'MM_INIT_SKT.erp'
    data = init.read_bytes()
    for index, value in enumerate(host.split('.'), 1):
        token = rb'(t_p\.IP\.value\s*\[\s*' + str(index).encode() + rb'\s*\]\s*=\s*)\d+'
        data, count = re.subn(token, lambda match: match[1] + value.encode(), data)
        if count != 1:
            raise ValueError('未识别模板中的工控机 IP 字段。')
    data, count = re.subn(rb'(t_p\.PORT\.value\s*=\s*)\d+', lambda match: match[1] + str(port).encode(), data)
    if count != 1:
        raise ValueError('未识别模板中的视觉服务端口。')
    init.write_bytes(data)
    return folder


def export(workflow, template, output, host, port, after, execute_path=False, tool=None, *,
           points=None, require_visual=False):
    template, output = template.resolve(strict=True), output.resolve()
    if output.exists() or output.is_relative_to(workflow.resolve().parent) or output.is_relative_to(template):
        raise ValueError('请选择工程和安装目录之外的全新导出目录。')
    if template.name != f'{PROJECT}.er':
        raise ValueError('请选择安装包内的 ESTUN/MM_Interface.er 原厂模板。')
    if execute_path and (tool is None or tool < -1):
        raise ValueError('执行仅含关节移动的在线路径时，必须填写预期的返回工具编号。')
    host = str(ipaddress.IPv4Address(host))
    if not 1 <= port <= 65535:
        raise ValueError('端口范围为 1 至 65535。')
    doc = Document(workflow)
    if points is None:
        points = fixed_steps(doc.obj)
    if len({p['step'] for p in points}) != len(points) or after not in {p['step'] for p in points}:
        raise ValueError('请指定唯一的在线取路径起点，填写固定点的 Viz 步骤编号。')
    template_hash = hashlib.sha256((template / 'sample2.erp').read_bytes()).hexdigest()
    lines = program_lines(points, after, execute_path, tool, require_visual)
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix='.estun-', dir=output.parent) as temp:
        staging = Path(temp) / 'export'
        folder = copy_interface(template, staging, host, port)
        write_program(folder, points, lines)
        (staging / '导出记录.json').write_text(json.dumps(dict(
            source_sha256=hashlib.sha256(doc.raw).hexdigest(), template_sample_sha256=template_hash,
            host=host, port=port, vision_after_step=after, online_joint_execution=execute_path,
            expected_tool_id=tool, max_path_points=4, fixed_points=points,
            fixed_speed_tool_frame='按控制器当前运动设置，导入后需核对',
        ), ensure_ascii=False, indent=2), encoding='utf-8')
        publish_move(staging, output)
    return output


def main():
    if len(sys.argv) == 3 and sys.argv[1] == '--inspect':
        try:
            points = fixed_steps(Document(Path(sys.argv[2])).obj)
            print(json.dumps(dict(type='result', points=points), ensure_ascii=False))
        except (OSError, ValueError, KeyError) as exc:
            raise SystemExit(str(exc)) from None
        return
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('workflow', type=Path)
    parser.add_argument('template', type=Path)
    parser.add_argument('output', type=Path)
    parser.add_argument('--host', required=True)
    parser.add_argument('--port', type=int, default=50000)
    parser.add_argument('--vision-after', type=int, required=True)
    parser.add_argument('--execute-joint-path', action='store_true')
    parser.add_argument('--tool', type=int)
    args = parser.parse_args()
    try:
        output = export(args.workflow, args.template, args.output, args.host, args.port,
                        args.vision_after, args.execute_joint_path, args.tool)
        print(json.dumps(dict(type='result', output=str(output)), ensure_ascii=False))
    except (OSError, ValueError, KeyError) as exc:
        parser.exit(1, f'{exc}\n')


if __name__ == '__main__':
    main()
