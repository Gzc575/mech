"""Universal Robots native URScript for the Mech-Mind TCP ASCII interface."""
import math


PROFILES = {
    'urx': ('UR PolyScope X 10.11+', 'Robot_Plugin', 'UR_URCAP/PolyscopeX', 'TCP ASCII'),
    'ur5': ('UR PolyScope 5.21+', 'Robot_Plugin', 'UR_URCAP/Polyscope', 'TCP ASCII'),
}
FILES = {
    'urx': ('mminterface-1.0.0.urcapx', 'sample/sample_2.urpx'),
    'ur5': ('MECH-MIND-1.5.4.urcap',),
}
PATH_LIMIT = 50


def export(profile, folder, points, options, write):
    lines = [
        'def gzc_parse_row(reply, fields):',
        '  values = [0,0,0,0,0,0,0,0]',
        '  i = 0',
        '  while i < fields:',
        '    if str_len(reply) == 0:',
        '      return struct(ok=False,values=values,rest="")',
        '    end',
        '    comma = str_find(reply,",",0)',
        '    if comma == 0:',
        '      return struct(ok=False,values=values,rest="")',
        '    elif comma < 0:',
        '      values[i] = to_num(reply)',
        '      reply = ""',
        '    else:',
        '      values[i] = to_num(str_sub(reply,0,comma))',
        '      if comma+1 < str_len(reply):',
        '        reply = str_sub(reply,comma+1,str_len(reply)-comma-1)',
        '      else:',
        '        return struct(ok=False,values=values,rest="")',
        '      end',
        '    end',
        '    i = i+1',
        '  end',
        '  return struct(ok=True,values=values,rest=reply)',
        'end',
        'def gzc_request(message):',
        '  if not socket_send_string(message,"gzc_viz"):',
        '    return ""',
        '  end',
        '  return socket_read_string("gzc_viz",suffix="\\r",interpret_escape=True,timeout=15)',
        'end',
        'def gzc_read_path():',
        f'  if not socket_open("{options.host}",{options.port},"gzc_viz"):',
        '    textmsg("GZC cannot connect")',
        '    return False',
        '  end',
        '  joint = get_actual_joint_positions()',
        '  flange = get_actual_tool_flange_pose()',
        '  message = "201,1"',
        '  i = 0',
        '  while i < 6:',
        '    message = str_cat(str_cat(message,","),to_str(r2d(joint[i])))',
        '    i = i+1',
        '  end',
        '  i = 0',
        '  while i < 6:',
        '    if i < 3:',
        '      value = flange[i]*1000',
        '    else:',
        '      value = r2d(flange[i])',
        '    end',
        '    message = str_cat(str_cat(message,","),to_str(value))',
        '    i = i+1',
        '  end',
        '  ack = gzc_parse_row(gzc_request(message),2)',
        '  if not ack.ok or ack.values[0] != 201 or ack.values[1] != 2103:',
        '    socket_close("gzc_viz")',
        '    textmsg("GZC start failed")',
        '    return False',
        '  end',
        '  empty = [0,0,0,0,0,0]',
        '  path = ['+','.join(['empty'] * PATH_LIMIT)+']',
        '  path_count = 0',
        '  visual_index = 0',
        '  last = 0',
        '  while last == 0:',
        '    header = gzc_parse_row(gzc_request("205,1"),5)',
        '    if not header.ok or header.values[0] != 205 or header.values[1] != 2100:',
        '      socket_close("gzc_viz")',
        '      textmsg("GZC path reply failed")',
        '      return False',
        '    end',
        '    last = header.values[2]',
        '    count = header.values[3]',
        f'    if (last != 0 and last != 1) or count != floor(count) or count < 1 or path_count+count > {PATH_LIMIT}:',
        '      socket_close("gzc_viz")',
        '      textmsg("GZC invalid path length")',
        '      return False',
        '    end',
        '    if header.values[4] > 0:',
        '      visual_index = path_count + header.values[4]',
        '    end',
        '    left = header.rest',
        '    i = 0',
        '    while i < count:',
        '      point = gzc_parse_row(left,8)',
        '      if not point.ok:',
        '        socket_close("gzc_viz")',
        '        textmsg("GZC incomplete waypoint")',
        '        return False',
        '      end',
    ]
    if options.execute_joint_path:
        lines += [
            f'      if point.values[7] != {options.tool}:',
            '        socket_close("gzc_viz")',
            '        textmsg("GZC tool mismatch")',
            '        return False',
            '      end',
        ]
    lines += [
        '      q = [0.0,0.0,0.0,0.0,0.0,0.0]',
        '      axis = 0',
        '      while axis < 6:',
        '        q[axis] = d2r(point.values[axis])',
        '        axis = axis+1',
        '      end',
        '      path[path_count] = q',
        '      path_count = path_count+1',
        '      left = point.rest',
        '      i = i+1',
        '    end',
        '    if left != "":',
        '      socket_close("gzc_viz")',
        '      textmsg("GZC extra path values")',
        '      return False',
        '    end',
        '  end',
        '  socket_close("gzc_viz")',
    ]
    if options.require_visual:
        lines += ['  if visual_index < 1 or visual_index > path_count:',
                  '    textmsg("GZC visual waypoint missing")', '    return False', '  end']
    lines += ['  textmsg("GZC received joint path",path_count)']
    if options.execute_joint_path:
        lines += [
            '  i = 0',
            '  while i < path_count:',
            '    movej(path[i],a=0.2,v=0.15,r=0)',
            '    i = i+1',
            '  end',
        ]
    lines += ['  return True', 'end', 'def gzc_run():']
    for point in points:
        axes = '['+','.join(f'{math.radians(angle):.9f}' for angle in point['degrees'])+']'
        if point['motion'] == 'MovJ':
            lines.append(f'  movej({axes},a=0.2,v=0.15,r=0)')
        else:
            lines.append(f'  movel(get_forward_kin({axes}),a=0.15,v=0.05,r=0)')
        if point['step'] != options.vision_after:
            continue
        lines += ['  if not gzc_read_path():', '    return False', '  end']
        if not options.execute_joint_path:
            break
    write(folder, 'GZCExport.script', lines + ['  return True', 'end', 'gzc_result = gzc_run()'])
    instructions = [
        'PolyScope X 10.11 or later: import GZCExport.script in System Manager > Script Files.',
        'In the robot program, insert a Script command and import GZCExport.script.',
    ] if profile == 'urx' else [
        'PolyScope 5.21 or later: insert an Advanced > Script node, choose File, and load GZCExport.script.',
    ]
    write(folder, 'controller-setup.txt', instructions + [
        'Configure the Mech-Mind Standard Interface as TCP server, ASCII format.',
        'Fixed linear moves use forward kinematics with the active controller TCP.',
    ])
