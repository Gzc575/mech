"""Additional controller backends based on the installed vendor kits."""
import json
from pathlib import Path
import re
import shutil
import aubo_program_export
import cgxi_program_export
import pacscript_lua_profiles
import ur_program_export


PROFILES = {
    'kuka8': ('KUKA KSS 8.x', 'KUKA', 'KUKA_V8', 'TCP HEX 小端'),
    'kuka9': ('KUKA KSS 9.x', 'KUKA', 'KUKA_V9', 'TCP HEX 小端'),
    'kawasaki': ('川崎 E／F 系列', 'KAWASAKI', '.', 'TCP ASCII'),
    'rokae': ('珞石 XBC3', 'ROKAE', '.', 'TCP ASCII'),
    'topstar': ('拓斯达 X-View', 'TOPSTAR', 'USB', 'TCP ASCII'),
    'melfa': ('三菱 MELFA CR500／700／800', 'MELFA', '.', 'TCP ASCII'),
    **{f'fanuc{version}': (f'FANUC V{version}', 'FANUC', f'fanuc_V{version}',
                            'TCP HEX 小端' if version == 10 else 'TCP HEX 大端')
       for version in (7, 8, 9, 10)},
    **pacscript_lua_profiles.PROFILES,
    **ur_program_export.PROFILES,
    'aubo': aubo_program_export.PROFILE,
    'cgxi': cgxi_program_export.PROFILE,
}


def required(profile):
    if profile == 'aubo':
        return aubo_program_export.FILES
    if profile == 'cgxi':
        return cgxi_program_export.FILES
    if profile in ur_program_export.FILES:
        return ur_program_export.FILES[profile]
    if profile in pacscript_lua_profiles.FILES:
        return pacscript_lua_profiles.FILES[profile]
    if profile == 'rokae':
        return ('Task_List/MM_Module.mod', 'Variables_List/var.json')
    if profile == 'topstar':
        return ('MM_Module.lua', 'MM_S2_Viz_Basic.lua')
    if profile == 'melfa':
        return ('MMMODULE.prg', 'MMS2VizBasic.prg')
    if profile == 'kawasaki':
        return ('mm_module.as',)
    if profile.startswith('fanuc'):
        return ('mm_start_viz.pc', 'mm_get_viz.pc', 'mm_get_jps.pc',
                'mm_init_skt.pc', 'mm_close_skt.pc')
    if profile == 'kuka8':
        return ('mm_module.src', 'mm_module.dat', 'XML_Kuka_MMIND.xml')
    return ('MM_Module.src', 'MM_Module.dat', 'XML_KukaiiQ_MMIND.xml')


def write(folder, name, lines):
    (folder / name).write_bytes(('\r\n'.join(lines) + '\r\n').encode('ascii'))


def motions(points):
    for i, point in enumerate(points, 1):
        if point['motion'] != 'MovJ':
            raise ValueError(f"步骤 {point['step']} {point['name']}：此适配仅支持关节移动。")
        yield i, point, [f'{value:.6f}' for value in point['degrees']]


def kuka(profile, folder, points, options):
    tool = int(options.abb_tool or '-1')
    if not 0 <= tool <= 16:
        raise ValueError('请填写 KUKA 控制器中已核对的运动工具号（0–16）。')
    xml = required(profile)[2]
    config = (folder / xml).read_text('utf-8-sig')
    if profile == 'kuka8':
        config, ip = re.subn(r'<IP>[^<]*</IP>', f'<IP>{options.host}</IP>', config)
        config, port = re.subn(r'<PORT>[^<]*</PORT>', f'<PORT>{options.port}</PORT>', config)
    else:
        config, ip = re.subn(r'PeerIp="[^"]*"', f'PeerIp="{options.host}"', config)
        config, port = re.subn(r'PeerPort="[^"]*"', f'PeerPort="{options.port}"', config)
    if (ip, port) != (1, 1):
        raise ValueError('无法唯一匹配 KUKA 厂家配置文件中的主机和端口。')
    (folder / xml).write_text(config, encoding='utf-8', newline='\r\n')
    lines = ['&ACCESS RVO', 'DEF GZC_EXPORT()', '  DECL E6AXIS actual,path[100]',
             '  DECL INT status,count,visual,idx,tag,toolReceived',
             f'  BAS(#TOOL,{tool})', '  BAS(#BASE,0)', '  BAS(#VEL_PTP,5)', '  $ADVANCE=0',
             f'  MM_Init_Socket("{Path(xml).stem}",873,871,10)']
    plan = ['DEFDAT GZC_EXPORT']
    for i, point, joints in motions(points):
        fields = ','.join(f'A{n} {value}' for n, value in enumerate(joints, 1))
        plan.append(f'  DECL E6AXIS GZCP{i}={{{fields},E1 0.0,E2 0.0,E3 0.0,E4 0.0,E5 0.0,E6 0.0}}')
        lines.append(f'  PTP GZCP{i}')
        if point['step'] != options.vision_after:
            continue
        lines += ['  actual=$AXIS_ACT', '  status=0', '  MM_Start_Viz(1,actual,status)',
                  '  IF status<>2103 THEN', '    MM_Close_Socket()', '    RETURN', '  ENDIF',
                  '  status=0', '  count=0', '  visual=0', '  MM_Get_VizData(1,count,visual,status)',
                  '  IF (status<>2100) OR (count<1) OR (count>100) THEN',
                  '    MM_Close_Socket()', '    RETURN', '  ENDIF']
        if options.require_visual:
            lines += ['  IF (visual<1) OR (visual>count) THEN',
                      '    MM_Close_Socket()', '    RETURN', '  ENDIF']
        lines += ['  FOR idx=1 TO count',
                  '    toolReceived=-999', '    MM_Get_Jps(idx,path[idx],tag,toolReceived)',
                  '    IF toolReceived==-999 THEN', '      MM_Close_Socket()',
                  '      RETURN', '    ENDIF']
        if options.execute_joint_path:
            lines += [f'    IF toolReceived<>{options.tool} THEN', '      MM_Close_Socket()',
                      '      RETURN', '    ENDIF', '  ENDFOR', '  FOR idx=1 TO count',
                      '    PTP path[idx]', '  ENDFOR']
        else:
            lines += ['  ENDFOR', '  MM_Close_Socket()', '  RETURN']
    write(folder, 'GZC_EXPORT.src', lines + ['  MM_Close_Socket()', 'END'])
    write(folder, 'GZC_EXPORT.dat', plan + ['ENDDAT'])


def fanuc(folder, points, options):
    tool = int(options.abb_tool or '-1')
    if not 0 <= tool <= 10:
        raise ValueError('请填写 FANUC 控制器中已核对的 UTOOL 号（0–10）。')
    ops = ['UFRAME_NUM=0', f'UTOOL_NUM={tool}',
           f"CALL MM_INIT_SKT('8','{options.host}',{options.port},5)"]
    positions = []
    for i, point, joints in motions(points):
        positions += [f'P[{i}]{{', '   GP1:', f'    UF : 0, UT : {tool},',
                      '    ' + ', '.join(f'J{n}={v} deg' for n, v in enumerate(joints[:3], 1)) + ',',
                      '    ' + ', '.join(f'J{n}={v} deg' for n, v in enumerate(joints[3:], 4)), '};']
        ops.append(f'J P[{i}] 5% FINE')
        if point['step'] != options.vision_after:
            continue
        ops += ['R[53]=0', 'CALL MM_START_VIZ(1,10,53)', 'IF (R[53]<>2103),JMP LBL[99]',
                'R[53]=0', 'R[51]=0', 'R[52]=0', 'CALL MM_GET_VIZ(1,51,52,53)',
                'IF (R[53]<>2100),JMP LBL[99]', 'IF (R[51]<1),JMP LBL[99]',
                'IF (R[51]>4),JMP LBL[99]']
        if options.require_visual:
            ops += ['IF (R[52]<1),JMP LBL[99]', 'IF (R[52]>R[51]),JMP LBL[99]']
        for j in range(4):
            ops += [f'IF (R[51]<{j + 1}),JMP LBL[80]',
                    f'R[{80+j}]=-999', f'CALL MM_GET_JPS({j + 1},{60+j},{70+j},{80+j})',
                    f'IF (R[{80+j}]=-999),JMP LBL[99]']
            if options.execute_joint_path:
                ops.append(f'IF (R[{80+j}]<>{options.tool}),JMP LBL[99]')
        ops += ['LBL[80]']
        if options.execute_joint_path:
            for j in range(4):
                ops += [f'IF (R[51]<{j + 1}),JMP LBL[81]', f'J PR[{60+j}] 5% FINE']
            ops += ['LBL[81]']
        else:
            ops += ['END']
    ops += ['END', 'LBL[99]', 'PAUSE', 'END']
    write(folder, 'GZC_EXP.LS', ['/PROG GZC_EXP', '/ATTR', 'OWNER = MNEDITOR;',
                                'COMMENT = "GZC Viz export";', f'LINE_COUNT = {len(ops)};',
                                'PROTECT = READ_WRITE;', 'DEFAULT_GROUP = 1,*,*,*,*;',
                                'CONTROL_CODE = 00000000 00000000;', '/MN',
                                *[f'{i:4}:  {op} ;' for i, op in enumerate(ops, 1)],
                                '/POS', *positions, '/END'])


def kawasaki(folder, points, options):
    tool = options.abb_tool or ''
    if re.fullmatch(r'[a-zA-Z][a-zA-Z0-9_]{0,20}', tool) is None:
        raise ValueError('请填写川崎控制器中已定义的工具位姿变量。')
    ip = options.host.replace('.', ',')
    lines = ['.PROGRAM gzc_export()', f'  TOOL {tool}', '  SPEED 5 ALWAYS',
             '  ACCURACY 1 ALWAYS', f'  CALL mm_init_skt({ip},{options.port})',
             '  CALL mm_open_socket']
    for i, point, joints in motions(points):
        lines.extend([f'  POINT #gzcp{i}=#PPOINT({",".join(joints)})',
                      f'  JMOVE #gzcp{i}', '  BREAK'])
        if point['step'] != options.vision_after:
            continue
        lines += [f'  POINT #gzcstart=#gzcp{i}', '  gzcstatus=0',
                  '  CALL mm_start_viz(1,#gzcstart,gzcstatus)',
                  '  IF gzcstatus<>2103 THEN', '    CALL mm_close_socket', '    RETURN', '  END',
                  '  gzcstatus=0', '  gzccount=0', '  gzcvisual=0',
                  '  CALL mm_get_vizdata(1,gzccount,gzcvisual,gzcstatus)',
                  '  IF gzcstatus<>2100 OR gzccount<1 OR gzccount>20 THEN',
                  '    CALL mm_close_socket', '    RETURN', '  END']
        if options.require_visual:
            lines += ['  IF gzcvisual<1 OR gzcvisual>gzccount THEN', '    CALL mm_close_socket',
                      '    RETURN', '  END']
        lines += ['  FOR gzcidx=1 TO gzccount',
                  '    gzctool=-999', '    CALL mm_get_jps(gzcidx,#gzcpath[gzcidx],gzclabel,gzctool)',
                  '    IF gzctool==-999 THEN', '      CALL mm_close_socket', '      RETURN', '    END']
        if options.execute_joint_path:
            lines += [f'    IF gzctool<>{options.tool} THEN', '      CALL mm_close_socket',
                      '      RETURN', '    END', '  END', '  FOR gzcidx=1 TO gzccount',
                      '    JMOVE #gzcpath[gzcidx]', '    BREAK', '  END']
        else:
            lines += ['  END', '  CALL mm_close_socket', '  RETURN']
    write(folder, 'gzc_export.as', lines + ['  CALL mm_close_socket', '.END'])


def rokae(folder, points, options):
    tool = options.abb_tool or ''
    if re.fullmatch(r'[a-zA-Z][a-zA-Z0-9_]{0,30}', tool) is None:
        raise ValueError('请填写珞石控制器中已定义的工具变量。')
    var_file = folder / 'Variables_List/var.json'
    data = json.loads(var_file.read_text('utf-8-sig'))
    matches = [v for v in data['variables'] if v['name'] == 'mechmind_socket' and v['type'] == 'socketconn']
    if len(matches) != 1 or matches[0]['value']['[0][0][0]'][2] != 'MM_Socket':
        raise ValueError('未找到厂家 MM_Socket 变量。')
    matches[0]['value']['[0][0][0]'][:2] = [options.host, options.port]
    var_file.write_text(json.dumps(data, ensure_ascii=False, indent=4), 'utf-8')
    lines = ['GLOBAL PROC GZC_Export()', '    VAR jointtarget targetAxes;',
             '    MM_Init_Socket("MM_Socket",10);', '    MM_Socket_Close();', '    MM_Socket_Open();']

    def guard(condition):
        lines.extend([f'    IF ({condition})', '        MM_Socket_Close();', '        RETURN;', '    ENDIF'])

    for i, point, joints in motions(points):
        lines += ['    targetAxes=CJointT();',
                  *[f'    targetAxes.robax[{n}]={v};' for n, v in enumerate(joints, 1)],
                  f'    MoveAbsJ(targetAxes,v50,fine,{tool},wobj0);']
        if point['step'] != options.vision_after:
            continue
        lines += ['    targetAxes=CJointT();', '    MM_Status=0;',
                  '    MM_Start_Viz(1,targetAxes);']
        guard('MM_Status!=2103')
        lines += ['    MM_Status=0;', '    MM_Pos_Num=0;', '    MM_Last_Data=0;', '    MM_Get_VizData(1);']
        guard('MM_Status!=2100 || MM_Last_Data!=1 || MM_Pos_Num<1 || MM_Pos_Num>20')
        if options.require_visual:
            guard('MM_VisPosNum<1 || MM_VisPosNum>MM_Pos_Num')
        lines += ['    For(int idx from 1 to MM_Pos_Num)', '        MM_Get_JPR(idx);']
        if options.execute_joint_path:
            lines += [f'        IF (MM_ToolId[idx]!={options.tool})', '            MM_Socket_Close();',
                      '            RETURN;', '        ENDIF', '    ENDFOR',
                      '    For(int idx from 1 to MM_Pos_Num)',
                      f'        MoveAbsJ(MM_Pick_Jps[idx],v50,fine,{tool},wobj0);', '    ENDFOR']
        else:
            lines += ['    ENDFOR', '    MM_Socket_Close();', '    RETURN;']
    write(folder / 'Task_List', 'GZC_Export.mod', lines + ['    MM_Socket_Close();', 'ENDPROC'])


def topstar(folder, points, options):
    lines = ['require("MM_Module")', 'local function gzc_export()',
             f'  MM_Init_Socket("{options.host}",{options.port},10)',
             '  MM_Close_Socket()', '  MM_Open_Socket()']
    for i, point, joints in motions(points):
        lines += [*[f'  JPR[20].j{n} = {v}' for n, v in enumerate(joints, 1)],
                  '  MovJ(JPR[20],{cnt=-1})']
        if point['step'] != options.vision_after:
            continue
        lines += ['  local status = MM_Start_Viz(1)', '  if status ~= 2103 then',
                  '    MM_Close_Socket()', '    return', '  end',
                  '  local result,complete,count,visual = MM_Get_VizData(1)',
                  '  if result ~= 2100 or complete ~= 1 or not count or count < 1 or count > 4 then',
                  '    MM_Close_Socket()', '    return', '  end']
        if options.require_visual:
            lines += ['  if not visual or visual < 1 or visual > count then',
                      '    MM_Close_Socket()', '    return', '  end']
        lines += ['  for i=1,count do',
                  '    HR[30+i] = -999', '    MM_Get_JPR(i,9+i,19+i,30+i)',
                  '    if HR[30+i] == -999 then', '      MM_Close_Socket()', '      return', '    end']
        if options.execute_joint_path:
            lines += [f'    if HR[30+i] ~= {options.tool} then', '      MM_Close_Socket()',
                      '      return', '    end', '  end', '  for i=1,count do',
                      '    MovJ(JPR[9+i],{cnt=-1})', '  end']
        else:
            lines += ['  end']
            break
    write(folder, 'GZC_Export.lua', lines + ['  MM_Close_Socket()', 'end', 'gzc_export()'])


def melfa(folder, points, options):
    tool = options.abb_tool or ''
    if re.fullmatch(r'[Pp][A-Za-z0-9_]{1,15}', tool) is None:
        raise ValueError('请填写三菱控制器中已定义的工具位置变量。')
    lines = ['#Include "MMMODULE"', 'Dim MM_Result(30,8)', 'MM_DROP_COM()',
             'Mcomnum=7', 'MM_INIT_COM(Mcomnum)', f'Tool {tool}', 'Ovrd 5']
    declarations = ['JntSend=(+0.00,+0.00,+0.00,+0.00,+0.00,+0.00)']
    for i, point in enumerate(points, 1):
        angles = ','.join(f'{v:+.6f}' for v in point['degrees'])
        declarations.append(f'JGZC{i}=({angles})')
        instruction = 'Mov' if point['motion'] == 'MovJ' else 'Mvs'
        lines.extend([f'{instruction} JGZC{i}', 'Fine 0,P'])
        if point['step'] != options.vision_after:
            continue
        lines += ['MM_Status=0', 'MM_START_VIZ(1,JntSend,MM_Status)',
                  'If MM_Status <> 2103 Then', '    GoTo *GZCFAIL', 'EndIf',
                  'MM_Status=0', 'MM_WayPt_Num=0',
                  'MM_GET_VIZ(1,5,MM_Status,MM_WayPt_Num,MM_VPos_Num,MM_Result)',
                  'If MM_Status <> 2100 Then', '    GoTo *GZCFAIL', 'EndIf',
                  'If MM_WayPt_Num < 1 Then', '    GoTo *GZCFAIL', 'EndIf',
                  'If MM_WayPt_Num > 4 Then', '    GoTo *GZCFAIL', 'EndIf']
        if options.require_visual:
            lines += ['If MM_VPos_Num < 1 Then', '    GoTo *GZCFAIL', 'EndIf',
                      'If MM_VPos_Num > MM_WayPt_Num Then', '    GoTo *GZCFAIL', 'EndIf']
        for j in range(1, 5):
            declarations.append(f'JGV{j}=(+0.00,+0.00,+0.00,+0.00,+0.00,+0.00)')
            lines += [f'If MM_WayPt_Num >= {j} Then', '    MM_ToolID=-999',
                      f'    MM_GET_JNT(MM_Result,{j},JGV{j},MM_Label,MM_ToolID)']
            expected = options.tool if options.execute_joint_path else -999
            operator = '<>' if options.execute_joint_path else '='
            lines += [f'    If MM_ToolID {operator} {expected} Then',
                      '        GoTo *GZCFAIL', '    EndIf', 'EndIf']
        if options.execute_joint_path:
            for j in range(1, 5):
                lines += [f'If MM_WayPt_Num >= {j} Then', f'    Mov JGV{j}', '    Fine 0,P', 'EndIf']
        else:
            break
    lines += ['MM_DROP_COM()', 'End', '*GZCFAIL', 'MM_DROP_COM()', 'Hlt', 'End']
    write(folder, 'GZCEXP.prg', [f'{i} {line}' for i, line in enumerate(lines, 1)] + declarations)


def export_native(profile, package, folder, points, options):
    for filename in required(profile):
        if not (package / filename).is_file():
            raise ValueError(f'缺少厂家接口文件 {filename}。')
    if profile == 'aubo':
        aubo_program_export.export(folder, points, options, write)
        return
    if profile == 'cgxi':
        cgxi_program_export.export(folder, points, options, motions, write)
        return
    if profile in ur_program_export.PROFILES:
        ur_program_export.export(profile, folder, points, options, write)
        return
    if profile in pacscript_lua_profiles.PROFILES:
        pacscript_lua_profiles.export(profile, package, folder, points, options, motions, write)
        return
    if profile == 'rokae':
        for name in ('Task_List', 'Variables_List', 'Points_List'):
            shutil.copytree(package / name, folder / name)
        rokae(folder, points, options)
        return
    for path in package.iterdir():
        if path.is_file():
            shutil.copyfile(path, folder / path.name)
    if profile.startswith('kuka'):
        kuka(profile, folder, points, options)
    elif profile.startswith('fanuc'):
        fanuc(folder, points, options)
    elif profile == 'topstar':
        topstar(folder, points, options)
    elif profile == 'melfa':
        melfa(folder, points, options)
    else:
        kawasaki(folder, points, options)
