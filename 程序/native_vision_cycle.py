"""Build a fixed-camera Vision round with the installed vendor interface."""
from datetime import datetime
import hashlib
import ipaddress
import json
import math
from pathlib import Path
import re
import shutil
import sys
from tempfile import TemporaryDirectory

sys.path.insert(0, str(Path(__file__).resolve().parent))
from estun_program_export import PROGRAM, copy_interface, guard, write_program
from solution_export import publish_move


def integer(value, low, high, field):
    if type(value) is not int or not low <= value <= high:
        raise ValueError(f'{field}须在 {low} 至 {high} 之间。')
    return value


def read_pulse_points(source, names):
    return read_pulse_text(source.read_bytes().decode('ascii'), names)


def read_pulse_text(text, names):
    section = re.search(r'^//POS\s*\n(.*?)^//INST\s*$', text, re.M | re.S)
    if not section:
        raise ValueError('JBI 缺少位置或指令段。')
    position = section[1]
    header = re.findall(r'^///POSTYPE[ \t]+(\w+)', position, re.M)
    groups = re.findall(r'^///GROUP\d+[ \t]+([^\r\n]+)', text[section.end():], re.M)
    tool = re.findall(r'^///TOOL[ \t]+(\d+)[ \t]*\r?$', position, re.M)
    if header != ['PULSE'] or [group.strip() for group in groups] != ['RB1'] or len(tool) != 1:
        raise ValueError('请选择只有一个 RB1 控制组和一个工具号的 PULSE 作业。')
    points = []
    for name in names:
        if re.fullmatch(r'C\d{5}', name) is None:
            raise ValueError('位置编号格式应类似 C00000。')
        rows = re.findall(r'^' + name + r'[ \t]*=[ \t]*([-+\d, \t]+)\r?$', position, re.M)
        if len(rows) != 1:
            raise ValueError(f'作业中找不到唯一的 {name}。')
        coordinates = [int(value) for value in rows[0].split(',')]
        if len(coordinates) != 6 or any(not -2**31 <= value < 2**31 for value in coordinates):
            raise ValueError(f'{name} 不是六轴脉冲点。')
        points.append(coordinates)
    return int(tool[0]), points


def yaskawa_job(name, host, port, project, tool, vision_tool, points, count, speed, execute,
                *, wait=None, routes=()):
    if re.fullmatch(r'[A-Z][A-Z0-9_]{0,23}', name) is None:
        raise ValueError('安川作业名须以大写英文字母开头，最多 24 字符。')
    p = list(range(71, 71 + count))
    lines = ['/JOB', '//NAME ' + name, '//POS', f'///NPOS 2,0,0,{count},0,0', f'///TOOL {tool}',
             '///POSTYPE PULSE', '///PULSE']
    lines += [f'C{i:05d}=' + ','.join(map(str, values)) for i, values in enumerate(points)]
    lines += [f'P{index:05d}=0,0,0,0,0,0' for index in p]
    lines += ['//INST', '///DATE ' + datetime.now().strftime('%Y/%m/%d %H:%M'),
              '///ATTR SC,RW', '///GROUP1 RB1', 'NOP',
              f'MOVJ C00000 VJ={speed:.2f} PL=0']
    if wait:
        signal, value, timeout = wait
        lines += [f'WAIT {signal}={"ON" if value else "OFF"} T={timeout:.2f}', f'DIN B090 {signal}',
                  f'IFTHENEXP B090<>{value}', 'JUMP *GZC_WAITFAIL', 'ENDIF']
    lines += [f'CALL JOB:MM_INIT_SOCKET ARGF"{host};{port};1"', 'CALL JOB:MM_OPEN_SOCKET',
              'SET I080 0', 'SET I051 0', 'SET I052 0', 'SET I053 0',
              f'CALL JOB:MM_START_VIS ARGF"{project};0;2;30;80"', 'IFTHENEXP I080<>1102', 'JUMP *GZC_FAIL', 'ENDIF',
              f'CALL JOB:MM_GET_VISPATH ARGF"{project};1;51;52;53"']
    for condition in ('I053<>1103', f'I051<>{count}', 'I052<1', f'I052>{count}'):
        lines.extend([f'IFTHENEXP {condition}', 'JUMP *GZC_FAIL', 'ENDIF'])
    for offset, point in enumerate(p):
        label, returned_tool = 61 + offset * 2, 62 + offset * 2
        lines += [f'SET I{label:03d} -32768', f'SET I{returned_tool:03d} -32768', f'CALL JOB:MM_GET_JPS ARGF"{offset+1};{point};{label};{returned_tool}"',
                  f'IFTHENEXP I{returned_tool:03d}<>{vision_tool}', 'JUMP *GZC_FAIL', 'ENDIF']
    lines += ['CALL JOB:MM_CLOSE_SOCKET']
    if routes:
        for offset in range(count):
            lines += [f'IFTHENEXP I052={offset+1}', f'SET I050 I{61+offset*2:03d}', 'ENDIF']
        for label, _job in routes:
            lines += [f'IFTHENEXP I050={label}', 'JUMP *GZC_KNOWN', 'ENDIF']
        lines += ['JUMP *GZC_LABELFAIL', '*GZC_KNOWN']
    if execute:
        lines += [f'MOVJ P{index:03d} VJ={speed:.2f} PL=0' for index in p]
        for label, route in routes:
            lines += [f'IFTHENEXP I050={label}', f'CALL JOB:{route}', 'JUMP *GZC_EXIT', 'ENDIF']
        if routes:
            lines += ['*GZC_EXIT']
    lines += [f'MOVJ C00001 VJ={speed:.2f} PL=0', 'JUMP *GZC_DONE', '*GZC_FAIL',
              'CALL JOB:MM_CLOSE_SOCKET', "'Vision result rejected", 'PAUSE', 'JUMP *GZC_DONE']
    if wait:
        lines += ['*GZC_WAITFAIL', "'IO wait timed out", 'PAUSE', 'JUMP *GZC_DONE']
    if routes:
        lines += ['*GZC_LABELFAIL', "'No matching visual label", 'PAUSE']
    lines += ['*GZC_DONE', 'END']
    return ('\r\n'.join(lines) + '\r\n').encode('ascii')


def estun_lines(project, vision_tool, execute):
    lines = ['Start:', 'MovJ{P=t_l.APOS1}', 'Wait{T=1}', 'CALL MM_INIT_SKT', 'CALL MM_OPEN_SOCKET']
    guard(lines, 't_p.SOCKET_RET.value ~= 0', 'GZC socket open failed', close=False)
    lines += [f't_p.PROJECT_NUM.value = {project}', 't_p.NEED_POINT_NUM.value = 0',
              't_p.SEND_ROBOT_DATA_TYPE.value = 1', 't_p.MM_STATUS.value = 0', 't_p.MM_CMD.value = 0',
              'CALL MM_START_VIS']
    guard(lines, 't_p.SOCKET_RET.value ~= 0', 'GZC start transport failed')
    guard(lines, 't_p.MM_CMD.value ~= 101', 'GZC start reply mismatch')
    guard(lines, 't_p.MM_STATUS.value ~= 1102', 'GZC Vision start rejected')
    lines += ['t_p.POS_JPS.value = 1', 't_p.GET_ALL_POSE.value = 0', 't_p.PATH_NUM.value = 0',
              't_p.VISUAL_MOVE_IN_PATH.value = 0', 't_p.RECV_MSG_NUM.value = 0', 't_p.MM_CMD.value = 0',
              't_p.MM_STATUS.value = 0', 'CALL MM_GET_VIS_PATH']
    for condition, message in (
        ('t_p.SOCKET_RET.value ~= 0', 'GZC path transport failed'),
        ('t_p.MM_CMD.value ~= 105', 'GZC path reply mismatch'),
        ('t_p.MM_STATUS.value ~= 1103', 'GZC path rejected'),
        ('t_p.GET_ALL_POSE.value ~= 1', 'GZC path was split'),
        ('t_p.PATH_NUM.value < 1', 'GZC path empty'),
        ('t_p.PATH_NUM.value > 4', 'GZC path exceeds four points'),
        ('t_p.RECV_MSG_NUM.value ~= ( 5 + t_p.PATH_NUM.value * 8 )', 'GZC incomplete path payload'),
        ('t_p.VISUAL_MOVE_IN_PATH.value < 1', 'GZC visual waypoint missing'),
        ('t_p.VISUAL_MOVE_IN_PATH.value > t_p.PATH_NUM.value', 'GZC invalid visual waypoint'),
    ):
        guard(lines, condition, message)
    loop = ['FOR t_l.INT0.value = 1 , t_l.INT0.value <= t_p.PATH_NUM.value , t_l.INT0.value = t_l.INT0.value + 1 DO',
            't_p.USE_NUM.value = t_l.INT0.value', 'CALL MM_GET_JPS']
    lines.extend(loop)
    guard(lines, f't_p.USE_TOOLID.value ~= {vision_tool}', 'GZC returned tool mismatch')
    lines += ['ENDFOR', 'CALL MM_CLOSE_SOCKET']
    if execute:
        lines += loop + ['MovJ{P=t_p.USE_JPS}', 'ENDFOR']
    return lines + ['MovJ{P=t_l.APOS2}', 'End;']


def axes(text):
    values = [float(value) for value in re.split(r'[\s,，]+', text.strip())]
    if len(values) != 6 or any(not math.isfinite(value) or abs(value) > 720 for value in values):
        raise ValueError('埃斯顿拍照位和退出位各需填写六个有效关节角（度）。')
    return values


def build(request):
    host = str(ipaddress.IPv4Address(request['host']))
    port = integer(request['port'], 1, 65535, '端口')
    project = integer(request['project'], 1, 9999, 'Vision 工程编号')
    tool = integer(request['tool'], 0, 32767, '视觉工具号')
    adapter, execution = request['adapter'], request.get('execute') is True
    interface = Path(request['interface']).resolve(strict=True)
    folder = Path(request['output']).resolve()
    if folder.exists() or folder.is_relative_to(interface):
        raise ValueError('请选择独立的新输出目录。')
    if request.get('solution'):
        current = Path(request['solution']).resolve()
        if current.is_file():
            current = current.parent
        if folder.is_relative_to(current):
            raise ValueError('输出目录需要位于当前方案之外。')
    if adapter == 'yaskawa_hses':
        source = Path(request['source']).resolve(strict=True)
        if source.stat().st_size > 1024*1024:
            raise ValueError('JBI 超过 1 MiB。')
        pulse_tool, points = read_pulse_points(source, [request['capture'], request['exit']])
        count = integer(request['count'], 1, 8, '预期路径点数')
        speed = integer(request['speed'], 1, 100, '关节速度百分比')
        family = request['family']
        if family not in ('yrc1000', 'dx200'):
            raise ValueError('请选择原厂 YRC1000 系列或 DX200 后台程序。')
        name = request['name']
        main = f'{name}.JBI'
        payload = yaskawa_job(name, host, port, project, pulse_tool, tool, points, count, speed, execution)
        dependencies = interface / 'YASKAWA' / 'JBI'
        background = interface / 'YASKAWA' / f'mm_module_{family}.out'
    elif adapter == 'estun_rcs2':
        template = interface / 'ESTUN' / 'MM_Interface.er'
        points = [dict(degrees=axes(request[field])) for field in ('capture','exit')]
        main = f'{template.name}/{PROGRAM}.erp'
        count = 4
    else:
        raise ValueError('请选择安川或埃斯顿。')
    with TemporaryDirectory(prefix='.gzc-vision-', dir=folder.parent) as temporary:
        stage = Path(temporary) / folder.name
        stage.mkdir()
        if adapter == 'yaskawa_hses':
            shutil.copytree(dependencies, stage / 'JBI')
            shutil.copy2(background, stage / background.name)
            (stage / main).write_bytes(payload)
            source_sha = hashlib.sha256(source.read_bytes()).hexdigest()
        else:
            for file in ('MM_START_VIS.erp', 'MM_GET_VIS_PATH.erp', 'MM_GET_JPS.erp', 'MM_CLOSE_SOCKET.erp'):
                if not (template / file).is_file():
                    raise ValueError(f'埃斯顿原厂接口缺少 {file}。')
            project_folder = copy_interface(template, stage, host, port)
            write_program(project_folder, points, estun_lines(project, tool, execution))
            source_sha = hashlib.sha256((template / 'sample3.erp').read_bytes()).hexdigest()
        (stage / '生成记录.json').write_text(json.dumps(dict(adapter=adapter, entry=main,
            vision_project=project, vision_tool=tool, host=host, port=port,
            execute_path=execution, path_points=count, source_sha256=source_sha,
            path_motion='joint', camera='fixed', yaskawa_packet_limit_min=count+1 if adapter=='yaskawa_hses' else None),
            ensure_ascii=False, indent=2), encoding='utf-8')
        publish_move(stage, folder)
    return dict(type='result', output=str(folder), entry=main)


if __name__ == '__main__':
    try:
        print(json.dumps(build(json.loads(Path(sys.argv[1]).read_text(encoding='utf-8-sig'))), ensure_ascii=False))
    except (OSError, ValueError, KeyError, TypeError) as error:
        print(json.dumps(dict(type='error', message=str(error)), ensure_ascii=False))
        sys.exit(1)
