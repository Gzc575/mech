"""Shared Viz export entry point and controller-specific renderers."""
import argparse
import csv
import hashlib
import ipaddress
import json
from pathlib import Path
import re
import shutil
import sys
import tempfile
from string import Template

sys.path.insert(0, str(Path(__file__).resolve().parent))
from estun_program_export import export as export_estun
from solution_export import Document, publish_move
from scene_project_reader import project_file
from native_robot_profiles import PROFILES as MORE_PROFILES, export_native, required
from viz_round_export import inspect_workflow


PROFILES = {
    'estun': ('埃斯顿 RCS2', 'ESTUN', 'MM_Interface.er', 'TCP ASCII'),
    'abb6': ('ABB RobotWare 6', 'ABB', 'RobotWare 6', 'TCP HEX 小端'),
    'abb7': ('ABB RobotWare 7', 'ABB', 'RobotWare 7', 'TCP HEX 小端'),
    **MORE_PROFILES,
}
BRANDS = {
    'ABB', 'AUBO', 'CGXI', 'DENSO', 'DOBOT', 'EFORT', 'ELITE', 'ESTUN', 'FANUC',
    'FANUC CRX', 'HYUNDAI', 'INOVANCE', 'JAKA', 'KAWASAKI', 'KUKA', 'MELFA', 'ROKAE',
    'SIASUN', 'TM', 'TOPSTAR', 'UR', 'YASKAWA',
}
ABB_APIS = {
    'MM_Init_Socket': 3, 'MM_Open_Socket': 1, 'MM_Close_Socket': 0,
    'MM_Start_Viz': 3, 'MM_Get_VizData': 4, 'MM_Get_Jps': 4,
}


def catalog(interface):
    options = []
    for key, (name, brand, folder, protocol) in PROFILES.items():
        path = interface / brand / folder
        files = required(key) if key in MORE_PROFILES else ('sample2.erp' if key == 'estun' else 'MM_Module.mod',)
        ready = all((path / filename).is_file() for filename in files)
        options.append(dict(id=key, label=f'{name} · 原生程序' if ready else f'{name} · 缺少接口包',
                            brand=brand if brand != 'Robot_Plugin' else ('AUBO' if key == 'aubo' else 'UR'),
                            ready=ready, protocol=protocol, output='native',
                            tool_input='变量名称' if key.startswith('abb') or key in ('kawasaki', 'rokae', 'melfa')
                            else '工具编号' if key in MORE_PROFILES and key not in
                            ('topstar', 'denso', 'dobotcr', 'dobotcra', 'elitecs', 'siasun',
                             'urx', 'ur5', 'aubo', 'cgxi') else ''))
    options.append(dict(id='custom', label='其他控制器 · 导入程序模板',
                        ready=True, output='template'))
    installed = {p.name.upper() for p in interface.iterdir() if p.is_dir()} if interface.is_dir() else set()
    for brand in sorted(BRANDS | {'其他控制器'}):
        options.append(dict(id='plan:' + brand,
                            label=brand + ' · 点位与接口清单', ready=True,
                            installed=brand in installed, output='plan'))
    return options


def abb_program(points, after, host, port, execute, tool_id, tool_name, require_visual=False):
    if re.fullmatch(r'[A-Za-z][A-Za-z0-9_]{0,31}', tool_name or '') is None:
        raise ValueError('ABB 导出需要填写控制器中已定义的 RAPID tooldata 名称。')
    axes = '[9E+9,9E+9,9E+9,9E+9,9E+9,9E+9]'
    lines = ['MODULE GZC_Export']
    for index, point in enumerate(points, 1):
        joints = ','.join(f'{value:.6f}' for value in point['degrees'])
        lines.append(f'    LOCAL CONST jointtarget GzcP{index}:=[[{joints}],{axes}];')
    lines += ['    PROC GZC_Run()', '        VAR num status:=0;',
              '        VAR num pointCount:=0;', '        VAR num visualIndex:=0;',
              '        VAR num pointIndex;', '        VAR jointtarget startAxes;',
              '        VAR jointtarget pathAxes{100};', '        VAR num receivedTool;',
              '        VAR num receivedLabel;', f'        MM_Init_Socket "{host}",{port},10;',
              '        MM_Open_Socket status;']

    def abort(condition, reason, indent='        '):
        lines.extend([f'{indent}IF {condition} THEN', f'{indent}    TPWrite "{reason}";',
                      f'{indent}    MM_Close_Socket;', f'{indent}    RETURN;', f'{indent}ENDIF'])

    abort('status<>0', 'GZC socket open failed')
    for index, point in enumerate(points, 1):
        if point['motion'] == 'MovJ':
            lines.append(f'        MoveAbsJ GzcP{index},v50,fine,{tool_name};')
        else:
            lines.append(f'        MoveL CalcRobT(GzcP{index},{tool_name}),v50,fine,{tool_name};')
        if point['step'] != after:
            continue
        lines.extend(['        startAxes:=CJointT();', '        status:=0;',
                      '        MM_Start_Viz 1,startAxes,status;'])
        abort('status<>2103', 'GZC Viz start rejected')
        lines.extend(['        status:=0;', '        pointCount:=0;',
                      '        MM_Get_VizData 1,pointCount,visualIndex,status;'])
        abort('status<>2100 OR pointCount<1 OR pointCount>100 OR pointCount<>Trunc(pointCount)',
              'GZC invalid path reply')
        if require_visual:
            abort('visualIndex<1 OR visualIndex>pointCount', 'GZC visual waypoint missing')
        lines.extend(['        FOR pointIndex FROM 1 TO pointCount DO',
                      '            pathAxes{pointIndex}:=startAxes;',
                      f'            pathAxes{{pointIndex}}.extax:={axes};',
                      '            receivedTool:=-999;',
                      '            MM_Get_Jps pointIndex,pathAxes{pointIndex},receivedLabel,receivedTool;'])
        abort('receivedTool=-999', 'GZC missing waypoint', '            ')
        if execute:
            abort(f'receivedTool<>{tool_id}', 'GZC returned tool mismatch', '            ')
        lines.append('        ENDFOR')
        if execute:
            lines.extend(['        FOR pointIndex FROM 1 TO pointCount DO',
                          f'            MoveAbsJ pathAxes{{pointIndex}},v50,fine,{tool_name};',
                          '        ENDFOR'])
        else:
            lines.append('        TPWrite "GZC path received: "+NumToStr(pointCount,0);')
            break
    return '\r\n'.join(lines + ['        MM_Close_Socket;', '    ENDPROC', 'ENDMODULE', ''])


def write_plan(folder, options, points, vision=None):
    with (folder / '固定点.csv').open('w', encoding='utf-8-sig', newline='') as stream:
        rows = csv.writer(stream)
        rows.writerow(['Viz 步骤', '名称', '运动方式', 'J1 (°)', 'J2 (°)', 'J3 (°)',
                       'J4 (°)', 'J5 (°)', 'J6 (°)'])
        for point in points:
            rows.writerow([point['step'], point['name'], '关节' if point['motion'] == 'MovJ' else '直线',
                           *point['degrees']])
    transport = dict(server=options.host, port=options.port, transport='TCP',
                     framing='按控制器选 ASCII 或 HEX 字节序',
                     steps=[dict(command=201, action='从当前关节角及法兰位姿启动 Viz', expected_status=2103),
                            dict(command=205, action='读取本轮关节路径，核对状态与发送完成标志',
                                 position_type=1, expected_status=2100, requires_visual_waypoint=bool(vision))])
    if vision:
        transport['vision_binding'] = vision
        (folder / '运行工程.txt').write_text(
            f'自动加载的 Viz 工程应与导出时选择的文件一致：{options.workflow.name}\n'
            f'拍照位 #{vision["capture"]["step"]} → 视觉识别 #{vision["recognition"]["step"]}'
            f' → 视觉移动 #{vision["visual_move"]["step"]}\n'
            f'视觉服务：{vision["vision_service"]}\n'
            '控制器到达拍照位后启动 Viz 并读取当轮规划路径。程序到此结束。\n',
            encoding='utf-8')
    (folder / '标准接口调用.json').write_text(json.dumps(transport, ensure_ascii=False, indent=2), 'utf-8')


def render_custom(profile, points, options, folder):
    if profile is None:
        raise ValueError('请选择该控制器的导出模板 JSON。')
    definition = json.loads(profile.read_text('utf-8-sig'))
    if definition.get('schema') != 'gzc-robot-template/v1':
        raise ValueError('程序模板版本不支持。')
    files = definition['files']
    if (not isinstance(files, dict) or not files or
            any(not isinstance(text, str) for text in files.values()) or
            not any('${program}' in text for text in files.values())):
        raise ValueError('至少一个程序文件应包含 ${program} 插入位置。')
    settings = dict(host=options.host, port=options.port, vision_after=options.vision_after)
    declarations, program = [], []
    for i, point in enumerate(points, 1):
        data = dict(settings, index=i, step=point['step'], point=f'GZCP{i}',
                    **{f'j{j}': f'{value:.6f}' for j, value in enumerate(point['degrees'], 1)})
        declarations.append(Template(definition['point']).substitute(data))
        key = 'joint_move' if point['motion'] == 'MovJ' else 'linear_move'
        program.append(Template(definition[key]).substitute(data))
        if point['step'] == options.vision_after:
            program.append(Template(definition['read_viz']).substitute(data))
    for name, template in files.items():
        if re.fullmatch(r'[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+', name) is None:
            raise ValueError('模板输出应使用独立的英文程序文件名。')
        text = Template(template).substitute(settings, points='\n'.join(declarations),
                                             program='\n'.join(program))
        (folder / name).write_bytes(text.encode(definition.get('encoding', 'utf-8')))


def run(options):
    workflow = options.workflow.resolve(strict=True)
    if options.solution_root is not None and solution_workflow(options.solution_root) != workflow:
        raise ValueError('方案登记的 Viz 工程已变更，请重新打开导出窗口。')
    interface = options.interface.resolve()
    output = options.output.resolve()
    if output.exists() or output.is_relative_to(workflow.parent) or output.is_relative_to(interface):
        raise ValueError('请选择原工程和安装目录之外的全新导出目录。')
    if options.execute_joint_path and (options.tool is None or options.tool < -1):
        raise ValueError('执行已确认全为关节运动的路径前，需要填写返回工具编号。')
    if not 1 <= options.port <= 65535:
        raise ValueError('端口范围为 1 至 65535。')
    options.host = str(ipaddress.IPv4Address(options.host))
    doc = Document(workflow)
    source_hash = hashlib.sha256(doc.raw).hexdigest()
    if options.source_sha256 is not None and options.source_sha256 != source_hash:
        raise ValueError('Viz 工程在核对后已保存修改，请重新打开导出窗口。')
    points, vision = inspect_workflow(doc.obj)
    options.require_visual = vision is not None
    if vision:
        capture = vision['capture']['step']
        if options.vision_after is not None and options.vision_after != capture:
            raise ValueError('手动指定的步骤与自动识别到的拍照位不一致。')
        if options.execute_joint_path:
            raise ValueError('自动识别模式在拍照后仅获取当轮路径。')
        options.vision_after = capture
    if sum(p['step'] == options.vision_after for p in points) != 1:
        raise ValueError('请填写唯一的取路径前 Viz 步骤编号。')
    key = options.profile
    plan_only = key.startswith('plan:')
    custom = key == 'custom'
    if plan_only and (key[5:] not in BRANDS | {'其他控制器'} or options.execute_joint_path):
        raise ValueError('清单模式仅导出数据和调用约定。')
    if custom and options.execute_joint_path:
        raise ValueError('自定义模板由模板定义取路径后的行为。')
    if vision and custom:
        raise ValueError('自动拍照取路径需要使用能够核对本轮视觉点的原生适配。')
    if not plan_only and not custom and key not in PROFILES:
        raise ValueError('请选择已有的控制器适配。')
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix='.robot-export-', dir=output.parent) as temp:
        staging = Path(temp) / 'export'
        if key == 'estun':
            _, brand, template, _ = PROFILES[key]
            export_estun(workflow, interface / brand / template, staging, options.host, options.port,
                          options.vision_after, options.execute_joint_path, options.tool,
                          points=points, require_visual=options.require_visual)
            generated = json.loads((staging / '导出记录.json').read_text('utf-8'))
            if generated['source_sha256'] != source_hash:
                raise ValueError('导出期间 Viz 文件已修改，请重新读取。')
        else:
            staging.mkdir()
        if key in ('abb6', 'abb7'):
            _, brand, template, _ = PROFILES[key]
            folder = interface / brand / template
            module = (folder / 'MM_Module.mod').read_bytes()
            for name, count in ABB_APIS.items():
                match = re.search(rb'\bPROC\s+' + name.encode() + rb'\s*\(([^)\r\n]*)\)', module, re.I)
                params = len(match[1].split(b',')) if match and match[1].strip() else 0
                if not match or params != count:
                    raise ValueError(f'厂家接口模块的 {name} 签名与导出适配不一致。')
            shutil.copyfile(folder / 'MM_Module.mod', staging / 'MM_Module.mod')
            text = abb_program(points, options.vision_after, options.host, options.port,
                               options.execute_joint_path, options.tool, options.abb_tool, options.require_visual)
            (staging / 'GZC_Export.mod').write_bytes(text.encode('ascii'))
        if custom:
            render_custom(options.template, points, options, staging)
        if key in MORE_PROFILES:
            _, brand, vendor, _ = PROFILES[key]
            export_native(key, interface / brand / vendor, staging, points, options)
        write_plan(staging, options, points, vision)
        (staging / '适配记录.json').write_text(json.dumps(dict(
            profile=key, output='plan' if plan_only else 'template' if custom else 'native',
            native_controller_import_verified=False,
            protocol=PROFILES[key][3] if key in PROFILES else '由目标控制器配置决定',
            source_sha256=source_hash, fixed_points=len(points),
            vision_binding=vision,
            vision_after=options.vision_after, executable_path=options.execute_joint_path,
            controller_motion_tool=options.abb_tool,
            controller_registers=('R51–53, R70–73, R80–83, PR60–63; socket 8'
                                  if key.startswith('fanuc') else
                                  'JPR10–13, JPR20, HR20–23, HR31–34; 使用当前工具'
                                  if key == 'topstar' else None),
            controller_network=('通过控制器 COM7 配置工控机 IP 和端口'
                                if key == 'melfa' else None),
        ), ensure_ascii=False, indent=2), 'utf-8')
        publish_move(staging, output)
    return dict(type='result', output=str(output), profile=key, plan=plan_only)


def solution_workflow(solution):
    root = solution.resolve()
    if root.is_file() and root.name.casefold() == '.msoln':
        root = root.parent
    manifest = root / '.msoln'
    if not manifest.is_file():
        raise ValueError('当前方案目录没有可读取的 .msoln，请检查所选方案。')
    name = Document(manifest).obj.get('viz_project')
    if not isinstance(name, str) or not name.strip():
        raise ValueError('当前方案未登记 Viz 工程。')
    declared = (root / name).resolve()
    if not declared.is_relative_to(root) or declared == root:
        raise ValueError('方案登记的 Viz 工程不在当前方案目录内。')
    source = project_file(root, name, '.viz')
    if not source or not source.resolve().is_relative_to(root) or source.suffix.casefold() not in ('.viz', '.json'):
        raise ValueError(f'当前方案登记的 Viz 工程 {name} 未找到，或没有唯一的已保存工程文件。')
    return source.resolve()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest='command', required=True)
    inspect = commands.add_parser('inspect')
    inspect.add_argument('workflow', type=Path)
    inspect.add_argument('interface', type=Path)
    inspect.add_argument('--solution', action='store_true')
    export = commands.add_parser('export')
    for name in ('workflow', 'interface', 'output'):
        export.add_argument(name, type=Path)
    export.add_argument('--profile', required=True)
    export.add_argument('--host', required=True)
    export.add_argument('--port', type=int, default=50000)
    export.add_argument('--vision-after', type=int)
    export.add_argument('--source-sha256')
    export.add_argument('--solution-root', type=Path)
    export.add_argument('--execute-joint-path', action='store_true')
    export.add_argument('--tool', type=int)
    export.add_argument('--abb-tool')
    export.add_argument('--template', type=Path)
    args = parser.parse_args()
    try:
        if args.command == 'inspect':
            source = solution_workflow(args.workflow) if args.solution else args.workflow.resolve(strict=True)
            doc = Document(source)
            points, vision = inspect_workflow(doc.obj)
            robots = doc.obj.get('robots', [])
            robot_model = robots[0].get('robot_type', '') if len(robots) == 1 else ''
            result = dict(type='result', points=points, vision_binding=vision, profiles=catalog(args.interface),
                          workflow=str(source), robot_model=robot_model,
                          source_sha256=hashlib.sha256(doc.raw).hexdigest())
        else:
            result = run(args)
        print(json.dumps(result, ensure_ascii=False))
    except (LookupError, ValueError, OSError, TypeError) as error:
        print(json.dumps(dict(type='error', message=str(error)), ensure_ascii=False))
        sys.exit(1)


if __name__ == '__main__':
    main()
