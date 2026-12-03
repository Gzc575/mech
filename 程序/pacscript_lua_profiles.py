"""Native project sources that use the installed Mech-Mind interface kit."""
import math
import io
import json
import shutil
import tarfile
import uuid


PROFILES = {
    'denso': ('DENSO RC8', 'DENSO', '.', 'TCP ASCII'),
    'dobotcr': ('DOBOT CR', 'DOBOT', 'CR', 'TCP ASCII'),
    'dobotcra': ('DOBOT CRA', 'DOBOT', 'CRA', 'TCP ASCII'),
    'elitecs': ('ELITE CS', 'ELITE', 'cs', 'TCP ASCII'),
    'siasun': ('新松 SIASUN GCR', 'SIASUN', '.', 'TCP ASCII'),
}

FILES = {
    'denso': ('MM_Module.pcs', 'MM.h', 'sample.pcs'),
    'dobotcr': ('global.lua',),
    'dobotcra': ('global.lua',),
    'elitecs': ('mm_module.script', 'sample/mm_s2_viz_basic.script'),
    'siasun': ('mm_siasun.script', 'mm.program'),
}


def denso(package, folder, points, options, write):
    for filename in ('MM_Module.pcs', 'MM.h'):
        shutil.copyfile(package / filename, folder / filename)
    lines = ["'!TITLE \"GZC Export\"", '#Include "MM_Module.pcs"', '', 'Sub Main',
             '    Dim FixedAxes As Joint', '    Dim PathAxes(49) As Joint', '    Dim idx As Integer',
             '    Dim count As Integer', '    TakeArm Keep = 0']
    for point in points:
        axes = ','.join(f'{angle:.6f}' for angle in point['degrees'])
        interpolation = 'P' if point['motion'] == 'MovJ' else 'L'
        lines += [f'    FixedAxes=({axes})', f'    Move {interpolation}, @E FixedAxes,speed=5']
        if point['step'] != options.vision_after:
            continue
        lines += ['    Open_socket', '    MM_Status=0', '    MM_Start_Viz 1,0',
                  '    If MM_Status<>2103 Then', '        GoTo GzcFail', '    End If',
                  '    I[2]=0', '    I[3]=0', '    MM_Get_VizData 1,1,2,3', '    count=I[1]',
                  '    If I[3]<>2100 Or count<1 Or count>50 Then', '        GoTo GzcFail', '    End If']
        if options.require_visual:
            lines += ['    If I[2]<1 Or I[2]>count Then', '        GoTo GzcFail', '    End If']
        lines += ['    For idx=1 To count', '        I[62]=-999', '        MM_Get_Jps idx,60,61,62']
        condition = f'I[62]<>{options.tool}' if options.execute_joint_path else 'I[62]=-999'
        lines += [f'        If {condition} Then', '            GoTo GzcFail', '        End If',
                  '        PathAxes(idx-1)=J[60]', '    Next',
                  '    PrintDbg "GZC received joint path:",count']
        if options.execute_joint_path:
            lines += ['    For idx=1 To count', '        Move P, @E PathAxes(idx-1),speed=5', '    Next']
        lines.append('    Close_socket')
        if not options.execute_joint_path:
            break
    lines += ['    GiveArm', '    Exit Sub', 'GzcFail:', '    Close_socket', '    GiveArm', 'End Sub']
    write(folder, 'GZCExport.pcs', lines)
    write(folder, 'controller-setup.txt', [
        f'RC8 communication port #8: TCP client, ASCII, remote endpoint {options.host}:{options.port}.',
        'Import GZCExport.pcs, MM_Module.pcs and MM.h into the RC8 project in WINCAPS III.',
        'Path results use I[1..3], I[61..62] and J[60]. Reserve those controller variables.',
    ])


def dobot(profile, package, folder, points, options, motions, write):
    shutil.copyfile(package / 'global.lua', folder / 'global.lua')
    cra = profile == 'dobotcra'

    def move(target):
        if cra:
            return [f'  MovJ({target}, {{a=5,v=5,cp=0}})', '  Sync()']
        return [f'  MoveJ({target}, "CP=0 Speed=5 Accel=5 SYNC=1")']

    lines = ['local function gzc_run()']
    for _, point, axes in motions(points):
        lines += move('{joint={' + ','.join(axes) + '}}')
        if point['step'] != options.vision_after:
            continue
        lines += [f'  mm_init_skt("{options.host}", {options.port}, 10)',
                  '  mm_open_skt()', '  g_mm_cmd = 0', '  g_mm_status = 0',
                  '  mm_start_viz(1, {joint={0,0,0,0,0,0}})',
                  '  if g_mm_cmd ~= 201 or g_mm_status ~= 2103 then',
                  '    mm_close_skt()', '    print("GZC start failed")', '    return', '  end',
                  '  g_mm_cmd = 0', '  local status, count, visual = mm_get_viz_data(1)', '  mm_close_skt()',
                  '  if g_mm_cmd ~= 205 or status ~= 2100 or not count or count < 1 or count > 100 then',
                  '    print("GZC invalid path")', '    return', '  end']
        if options.require_visual:
            lines += ['  if not visual or visual < 1 or visual > count then',
                      '    print("GZC visual waypoint missing")', '    return', '  end']
        lines += [
                  '  local path = {}', '  for i=1,count do', '    local waypoint = {joint={}}',
                  '    local label, tool = mm_get_jps(i, waypoint)',
                  '    if label == nil or tool == nil or #waypoint.joint ~= 6 then',
                  '      print("GZC missing waypoint")', '      return', '    end',
                  '    for axis=1,6 do', '      local angle = waypoint.joint[axis]',
                  '      if type(angle) ~= "number" or angle ~= angle or math.abs(angle) == math.huge then',
                  '        print("GZC invalid joint value")', '        return', '      end', '    end']
        if options.execute_joint_path:
            lines += [f'    if tool ~= {options.tool} then',
                      '      print("GZC tool mismatch")', '      return', '    end']
        lines += ['    path[i] = waypoint', '  end', '  print("GZC received joint path", count, visual)']
        if options.execute_joint_path:
            lines += ['  for i=1,count do'] + ['  ' + line for line in move('path[i]')] + ['  end']
        else:
            break
    write(folder, 'main.lua', lines + ['end', 'gzc_run()'])


def elitecs(package, folder, points, options, motions, write):
    # A CS script node consumes a single file. Keep the OEM functions before the task.
    module = (package / 'mm_module.script').read_bytes()
    lines = ['', 'def gzc_run():']
    for _, point, _ in motions(points):
        axes = ','.join(f'{math.radians(value):.9f}' for value in point['degrees'])
        lines.append(f'  movej([{axes}],a=0.2,v=0.15,t=0,r=0)')
        if point['step'] != options.vision_after:
            continue
        lines += [f'  mm_init_socket("{options.host}",{options.port},"socket_0",10)',
                  '  mm_start_viz(1,[0]*6)', '  if MM_Status != 2103:', '    return False', '  end',
                  '  mm_get_viz_data(1)', '  if MM_Status != 2100 or MM_Pose_Num < 1 or MM_Pose_Num > 50:',
                  '    return False', '  end', '  count = MM_Pose_Num']
        if options.require_visual:
            lines += ['  if MM_VisPos_Idx < 1 or MM_VisPos_Idx > count:', '    return False', '  end']
        lines += [
                  '  path = [[0,0,0,0,0,0] for i in range(50)]',
                  '  for i in range(1,count+1):', '    global MM_ToolId = -999', '    mm_get_jps(i)']
        condition = f'MM_ToolId != {options.tool}' if options.execute_joint_path else 'MM_ToolId == -999'
        lines += [f'    if {condition}:', '      return False', '    end',
                  '    path[i-1] = MM_Target_Jps', '  end']
        if options.execute_joint_path:
            lines += ['  for i in range(count):', '    movej(path[i],a=0.2,v=0.15,t=0,r=0)', '  end']
        else:
            break
    write(folder, 'GZCExport.script', lines + ['  return True', 'end', 'gzcexport_ok = gzc_run()'])
    script = folder / 'GZCExport.script'
    script.write_bytes(module + b'\r\n' + script.read_bytes())


def siasun(package, folder, points, options, motions, write):
    source = (package / 'mm_siasun.script').read_text('utf-8-sig')
    helpers, marker, _ = source.partition('--------------------------------main-------------------------------')
    if not marker:
        raise ValueError('新松厂家接口文件没有可识别的函数区。')
    lines = ['SOCKET_NAME = "gzc_viz"',
             f'ipc_ip = "{options.host}"', f'ipc_port = {options.port}', 'local function gzc_run()']
    for _, point, _ in motions(points):
        axes = ','.join(f'{math.radians(value):.9f}' for value in point['degrees'])
        lines.append(f'  movej2({{{axes}}},0.15,0.15,0,true)')
        if point['step'] != options.vision_after:
            continue
        lines += ['  local ack = send_and_recv(mm_trig_viz(1))',
                  '  if not is_valid(ack) or ack[1] ~= 201 or ack[2] ~= 2103 then',
                  '    message("GZC start failed")', '    return', '  end',
                  '  local path = {}', '  local last = 0', '  local visual = 0', '  while last == 0 do',
                  '    local page = send_and_recv(mm_get_viz(1))',
                  '    if not is_valid(page) or page[1] ~= 205 or page[2] ~= 2100 then',
                  '      message("GZC path failed")', '      return', '    end',
                  '    last = page[3]', '    local count = page[4]',
                  '    if (last ~= 0 and last ~= 1) or not is_valid(count) or count < 1 or',
                  '       count ~= math.floor(count) or #path + count > 100 then',
                  '      message("GZC invalid path length")', '      return', '    end',
                  '    if is_valid(page[5]) and page[5] > 0 then visual = #path + page[5] end',
                  '    for idx=0,count-1 do', '      local start = 8*idx+6', '      local q = {}',
                  '      for axis=0,5 do', '        if not is_valid(page[start+axis]) then',
                  '          message("GZC missing axis")', '          return', '        end',
                  '        q[axis+1] = deg2rad(page[start+axis])', '      end',
                  '      if not is_valid(page[start+6]) or not is_valid(page[start+7]) then',
                  '        message("GZC missing waypoint data")', '        return', '      end']
        if options.execute_joint_path:
            lines += [f'      if page[start+7] ~= {options.tool} then',
                      '        message("GZC tool mismatch")', '        return', '      end']
        lines += ['      path[#path+1] = q', '    end', '  end']
        if options.require_visual:
            lines += ['  if visual < 1 or visual > #path then',
                      '    message("GZC visual waypoint missing")', '    return', '  end']
        lines += ['  log("GZC path count",#path)']
        if options.execute_joint_path:
            lines += ['  for idx=1,#path do', '    movej2(path[idx],0.15,0.15,0,true)', '  end']
        else:
            break
    payload = ['function sleep(time) for i=0,time/100,1 do sleep_100() end end',
               helpers, *lines, 'end', 'gzc_run()']
    write(folder, 'GZCExport.script', payload)
    with tarfile.open(package / 'mm.program', 'r:gz') as sample:
        program = json.load(sample.extractfile('mm/program/mm/mmSample02.jspf'))
    main, thread = program['modules']
    start = main['tasks'][0]
    script = thread['tasks'][0]
    script['id'] = uuid.uuid4().hex[:12]
    script['params']['val'] = 'script.folder/GZCExport.script'
    main['tasks'] = [start, script]
    program.update(name='gzc/GZCExport.jspf', modules=[main], variables=[], plugins=[])
    wrapper = f'set_line_code("{script["id"]}")\nscript("script.folder/GZCExport.script")\n'
    files = {
        'gzc/program/script.folder/GZCExport.script': (folder / 'GZCExport.script').read_bytes(),
        'gzc/program/gzc/GZCExport.jspf': json.dumps(program, ensure_ascii=True).encode('utf-8'),
        'gzc/program/gzc/GZCExport.script': wrapper.encode('ascii'),
    }
    with tarfile.open(folder / 'GZCExport.program', 'w:gz', format=tarfile.USTAR_FORMAT) as archive:
        for name, contents in files.items():
            entry = tarfile.TarInfo(name)
            entry.size = len(contents)
            archive.addfile(entry, io.BytesIO(contents))


def export(profile, package, folder, points, options, motions, write):
    if profile == 'denso':
        denso(package, folder, points, options, write)
    elif profile == 'elitecs':
        elitecs(package, folder, points, options, motions, write)
    elif profile == 'siasun':
        siasun(package, folder, points, options, motions, write)
    else:
        dobot(profile, package, folder, points, options, motions, write)
