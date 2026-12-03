"""Native CGXi K20 Lua script for a controller Script instruction."""


PROFILE = ('长广溪 CGXi G6／K20', 'CGXI', 'mm', 'TCP ASCII')
FILES = ('mm_sample_2.crp', 'mm_open_socket.crscript', 'mm_start_viz.crscript',
         'mm_get_viz_data.crscript', 'mm_close_socket.crscript')


def export(folder, points, options, motions, write):
    script = [
        'local socket_id=8',
        'local function move_wait(joints)',
        '  movej(joints,5,10,0)',
        '  local stable=0',
        '  for tick=1,6000 do',
        '    wait(20)',
        '    local actual=get_actual_joint_positions()',
        '    local near=#actual==6',
        '    for i=1,#actual do near=near and math.abs(actual[i]-joints[i])<0.05 end',
        '    if near then stable=stable+1 else stable=0 end',
        '    if stable>=3 then return true end',
        '  end',
        '  print("GZC fixed point not reached")',
        '  return false',
        'end',
        'local function request(cmd)',
        '  socket_send_string(socket_id,cmd.."\\r")',
        '  local reply=socket_read_string(socket_id,0)',
        '  if type(reply)~="string" or reply=="" then return nil end',
        '  local result={}',
        '  for field in (reply:gsub("[\\r\\n]+$","")..","):gmatch("(.-),") do',
        '    local value=tonumber(field)',
        '    if not value or value~=value or math.abs(value)==math.huge then return nil end',
        '    result[#result+1]=value',
        '  end',
        '  return result',
        'end',
        'local function read_path()',
        '  local joints=get_actual_joint_positions()',
        '  local flange=forward_kine(joints)',
        '  local euler=rotvec2euler({flange[4],flange[5],flange[6]})',
        '  local values={"201","1"}',
        '  for i=1,6 do values[#values+1]=string.format("%.6f",joints[i]) end',
        '  for i=1,3 do values[#values+1]=string.format("%.6f",flange[i]) end',
        '  for i=1,3 do values[#values+1]=string.format("%.6f",euler[i]) end',
        '  local ack=request(table.concat(values,","))',
        '  if not ack or ack[1]~=201 or ack[2]~=2103 then return nil end',
        '  local path,last,visual={},0,0',
        '  while last==0 do',
        '    local page=request("205,1")',
        '    if not page or #page<5 or page[1]~=205 or page[2]~=2100 then return nil end',
        '    last=page[3]',
        '    local count=page[4]',
        '    if (last~=0 and last~=1) or count~=math.floor(count) or count<1 or',
        '       #path+count>100 or #page~=5+count*8 then return nil end',
        '    if page[5]>0 then visual=#path+page[5] end',
        '    for i=0,count-1 do',
        '      local start=6+i*8',
    ]
    if options.execute_joint_path:
        script.append(f'      if page[start+7]~={options.tool} then return nil end')
    script += [
        '      local q={}',
        '      for axis=0,5 do q[axis+1]=page[start+axis] end',
        '      path[#path+1]=q',
        '    end',
        '  end',
    ]
    if options.require_visual:
        script.append('  if visual<1 or visual>#path then return nil end')
    script += [
        '  return path',
        'end',
        'local function gzc_run()',
    ]
    for _, point, angles in motions(points):
        script.append('  if not move_wait({' + ','.join(angles) + '}) then return end')
        if point['step'] != options.vision_after:
            continue
        script += [
            '  socket_disconnect(socket_id)',
            '  wait(10)',
            f'  socket_connect("tcp","{options.host}",socket_id,{options.port})',
            f'  socket_open("tcp",socket_id,{options.port})',
            '  wait(10)',
            '  if get_socket_connect_status(socket_id)~=0 then',
            '    socket_disconnect(socket_id)',
            '    print("GZC socket open failed")',
            '    return',
            '  end',
            '  local path=read_path()',
            '  socket_close(socket_id)',
            '  socket_disconnect(socket_id)',
            '  if not path then print("GZC invalid Viz path"); return end',
            '  print("GZC received joint path",#path)',
        ]
        if options.execute_joint_path:
            script += ['  for i=1,#path do if not move_wait(path[i]) then return end end']
        else:
            break
    write(folder, 'GZCExport.crscript', script + ['end', 'gzc_run()'])
    write(folder, 'controller-setup.txt', [
        'K20: load GZCExport.crscript as a Script instruction in the robot program.',
        'Mech-Mind Standard Interface: TCP server, ASCII. Reserve robot socket 8.',
    ])
