"""AUBO ARCS Lua program for a Script node and the Standard Interface."""
import math


PROFILE = ('遨博 AUBO ARCS 0.29.2+', 'Robot_Plugin', 'AUBO_CAP', 'TCP ASCII')
FILES = ('sample/sample2.lua', 'sample/sample2.pro')


def export(folder, points, options, write):
    lines = [
        'local socket = require("socket.core")',
        'local function move_wait(q, linear)',
        '  if linear then',
        '    local pose, rv = forwardKinematics(q)',
        '    if rv ~= 0 then error("GZC TCP kinematics failed") end',
        '    moveLine(pose,0.15,0.05,0,0)',
        '  else',
        '    moveJoint(q,0.2,0.15,0,0)',
        '  end',
        '  for tick=1,6000 do',
        '    sleep(0.02)',
        '    if getExecId() == -1 and getQueueSize() == 0 and isSteady() then',
        '      local actual = getJointPositions()',
        '      local near = #actual == 6',
        '      for i=1,#actual do near = near and math.abs(actual[i]-q[i]) < 0.002 end',
        '      if near then return end',
        '    end',
        '  end',
        '  error("GZC fixed point not reached")',
        'end',
        'local function request(tcp, command)',
        '  if not tcp:send(command.."\\r") then return nil end',
        '  local raw = {}',
        '  for i=1,8192 do',
        '    local char = tcp:receive(1)',
        '    if not char then return nil end',
        '    if char == "\\r" then',
        '      local row = {}',
        '      for field in (table.concat(raw)..","):gmatch("(.-),") do',
        '        local number = tonumber(field)',
        '        if not number or number ~= number or math.abs(number) == math.huge then return nil end',
        '        row[#row+1] = number',
        '      end',
        '      return row',
        '    end',
        '    raw[#raw+1] = char',
        '  end',
        '  return nil',
        'end',
        'local function read_round()',
        '  local q = getJointPositions()',
        '  local flange, rv = forwardToolKinematics(q)',
        '  if rv ~= 0 or #q ~= 6 or #flange ~= 6 then return nil end',
        '  local request_fields = {"201","1"}',
        '  for i=1,6 do request_fields[#request_fields+1] = string.format("%.6f",math.deg(q[i])) end',
        '  for i=1,6 do',
        '    local value = i <= 3 and flange[i]*1000 or math.deg(flange[i])',
        '    request_fields[#request_fields+1] = string.format("%.6f",value)',
        '  end',
        '  local tcp = socket.tcp()',
        '  if not tcp then return nil end',
        '  tcp:settimeout(15,"t")',
        f'  if not tcp:connect("{options.host}",{options.port}) then tcp:close(); return nil end',
        '  local function read_connected()',
        '    local ack = request(tcp,table.concat(request_fields,","))',
        '    if not ack or ack[1] ~= 201 or ack[2] ~= 2103 then return nil end',
        '    local path, complete, visual = {}, 0, 0',
        '    while complete == 0 do',
        '      local page = request(tcp,"205,1")',
        '      if not page or #page < 5 or page[1] ~= 205 or page[2] ~= 2100 then return nil end',
        '      complete = page[3]',
        '      local count = page[4]',
        '      if (complete ~= 0 and complete ~= 1) or count ~= math.floor(count) or count < 1 or',
        '         #path+count > 50 or #page ~= 5+count*8 then return nil end',
        '      if page[5] > 0 then visual = #path+page[5] end',
        '      for i=0,count-1 do',
        '        local start = 6+i*8',
    ]
    if options.execute_joint_path:
        lines.append(f'        if page[start+7] ~= {options.tool} then return nil end')
    lines += [
        '        local waypoint = {}',
        '        for axis=0,5 do waypoint[axis+1] = math.rad(page[start+axis]) end',
        '        path[#path+1] = waypoint',
        '      end',
        '    end',
    ]
    if options.require_visual:
        lines.append('    if visual < 1 or visual > #path then return nil end')
    lines += [
        '    return path',
        '  end',
        '  local path = read_connected()',
        '  tcp:close()',
        '  return path',
        'end',
        'local function gzc_run()',
    ]
    for point in points:
        angles = ','.join(f'{math.radians(angle):.9f}' for angle in point['degrees'])
        linear = 'true' if point['motion'] == 'MovL' else 'false'
        lines.append(f'  move_wait({{{angles}}},{linear})')
        if point['step'] != options.vision_after:
            continue
        lines += ['  local path = read_round()', '  if not path then error("GZC invalid Viz path") end',
                  '  textmsg("GZC received joint path "..#path)']
        if options.execute_joint_path:
            lines.append('  for i=1,#path do move_wait(path[i],false) end')
        else:
            break
    write(folder, 'GZCExport.lua', lines + ['end', 'gzc_run()'])
    write(folder, 'controller-setup.txt', [
        'Load GZCExport.lua in an AuboStudio Script node under Robot Programming.',
        'Configure the Mech-Mind Standard Interface in TCP Server / ASCII mode.',
        'Fixed linear moves use forward kinematics with the active controller TCP.',
    ])
