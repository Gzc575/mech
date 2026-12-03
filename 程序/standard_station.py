"""First-round commissioning for an explicitly selected Mech-Viz workcell."""
import hashlib
import ipaddress
import json
import math
import os
from pathlib import Path
import shutil
import socket
import struct
import sys
from tempfile import TemporaryDirectory, NamedTemporaryFile
from urllib.parse import urlsplit

sys.path.insert(0, str(Path(__file__).resolve().parent))
from camera_saved_edit import cbor
from robot_program_export import solution_workflow
from robot_program_upload import abb_identity, fields, model_key, one_text
from solution_export import Document, publish_move
from viz_round_export import inspect_workflow


def capture_state(controller, command):
    if not controller.adapter or command.get('session') != controller.session:
        raise ValueError('请先连接此工作站的机器人。')
    adapter = controller.adapter
    if adapter.brand != 'ABB' or not hasattr(adapter, 'put_file'):
        raise ValueError('此控制器的实际关节读回尚未接入。')
    source = solution_workflow(Path(command['solution']))
    doc = Document(source)
    robots = doc.obj.get('robots', [])
    if len(robots) != 1:
        raise ValueError('请在方案中配置唯一的六轴机器人。')
    expected = robots[0].get('robot_type', '')
    if urlsplit(adapter.base).hostname != str(doc.obj.get('robot_server', {}).get('ip', '')).strip():
        raise ValueError('机器人连接地址与当前方案不同。')
    identity = abb_identity(adapter)
    if not model_key(expected) or model_key(expected) != model_key(identity[2]):
        raise ValueError('实体机器人型号与当前 Viz 工程不同。')
    units = fields(adapter.request('/rw/motionsystem/mechunits'), 'ms-mechunit-li')
    robot_units = [u.get('title') for u in units if u.get('title', '').startswith('ROB_')]
    if robot_units != ['ROB_1']:
        raise ValueError('当前试拍仅支持唯一的 ROB_1 机械单元。')
    data = adapter.request('/rw/motionsystem/mechunits/ROB_1/jointtarget')
    joints = [float(one_text(fields(data, f'rax_{axis}'), f'J{axis}')) for axis in range(1, 7)]
    if any(not math.isfinite(value) for value in joints):
        raise ValueError('控制器返回无效的关节角。')
    return source, doc, identity, joints


def read_round(host, port, joints=None):
    """Read a fresh 201/205 cycle. 205 carries waypoint data and sends no motion command."""
    endpoint = str(ipaddress.IPv4Address(host)), int(port)
    with socket.create_connection(endpoint, timeout=4) as client:
        client.settimeout(20)
        with client.makefile('rb') as reader:
            def read(fmt):
                size = struct.calcsize(fmt)
                data = reader.read(size)
                if len(data) != size:
                    raise ValueError('标准接口回包未接收完整。')
                return struct.unpack(fmt, data)

            def exchange(packet, expected, status):
                client.sendall(packet)
                response, actual_status = read('<II')
                if response != expected:
                    raise ValueError(f'标准接口回包指令与 {expected} 不一致。')
                if actual_status != status:
                    raise ValueError(f'{expected} 返回状态码 {actual_status}。')

            exchange(struct.pack('<I52x', 901), 901, 9100)
            vision, viz, cameras = read('<III')
            if (vision, viz, cameras) != (1, 1, 1):
                raise ValueError(f'视觉未就绪：Vision {vision}，Viz {viz}，相机 {cameras}。')
            if joints is None:
                return dict(vision_ready=True)
            exchange(struct.pack('<II6f', 201, 2, *joints), 201, 2103)
            path = []
            visual = 0
            for _ in range(40):
                exchange(struct.pack('<II48x', 205, 1), 205, 2100)
                last, count, index = read('<III')
                if last not in (0, 1) or not 1 <= count <= 30 or index > count:
                    raise ValueError('205 路径长度或分包状态无效。')
                if index and not visual:
                    visual = len(path) + index
                for _point in range(count):
                    *angles, label, tool = read('<6fII')
                    if not all(map(math.isfinite, angles)):
                        raise ValueError('205 返回无效关节角。')
                    path.append(dict(joints_deg=angles, label=label, tool=tool))
                if last:
                    if not 1 <= visual <= len(path):
                        raise ValueError('本轮未取得有效视觉移动点。')
                    return dict(path=path, visual_index=visual, count=len(path), position_type='六轴关节角（度）')
    raise ValueError('205 路径分包超过本轮上限。')


def read_vision_planned_round(host, port, project, joints):
    """Start one fixed-camera Vision project and read only its 105 result."""
    if type(project) is not int or not 1 <= project <= 0xffffffff:
        raise ValueError('Mech-Vision 工程编号无效。')
    endpoint = str(ipaddress.IPv4Address(host)), int(port)
    with socket.create_connection(endpoint, timeout=4) as client:
        client.settimeout(20)
        with client.makefile('rb') as reader:
            def read(fmt):
                size = struct.calcsize(fmt)
                data = reader.read(size)
                if len(data) != size:
                    raise ValueError('Mech-Vision 回包未接收完整。')
                return struct.unpack(fmt, data)

            def exchange(packet, expected, status):
                client.sendall(packet)
                response, actual_status = read('<II')
                if response != expected or actual_status != status:
                    raise ValueError(f'Mech-Vision {expected} 回包：指令 {response}，状态 {actual_status}。')

            exchange(struct.pack('<I52x', 901), 901, 9100)
            vision, _viz, cameras = read('<III')
            if vision != 1 or cameras != 1:
                raise ValueError(f'Mech-Vision 或相机未就绪：Vision {vision}，相机 {cameras}。')
            exchange(struct.pack('<IIII6f', 101, project, 0, 3, *joints), 101, 1102)
            path = []
            visual = 0
            for _ in range(40):
                exchange(struct.pack('<III44x', 105, project, 1), 105, 1103)
                last, count, index = read('<III')
                if last not in (0, 1) or not 1 <= count <= 30 or index > 1200:
                    raise ValueError('105 路径长度或分包状态无效。')
                if index and not visual:
                    visual = len(path) + index
                for _point in range(count):
                    *angles, label, tool = read('<6fII')
                    if not all(map(math.isfinite, angles)):
                        raise ValueError('105 返回无效关节角。')
                    path.append(dict(joints_deg=angles, label=label, tool=tool))
                if last:
                    if not 1 <= visual <= len(path):
                        raise ValueError('本轮路径缺少视觉移动点。请核对 Vision 路径规划和输出。')
                    return dict(path=path, visual_index=visual, count=len(path), vision_service=f'Mech-Vision #{project}')
    raise ValueError('105 路径分包超过本轮上限。')


def commission_round(controller, command):
    if command['action'] == 'standard_vision':
        return read_round(command['vision_host'], command['vision_port'])
    source, doc, identity, joints = capture_state(controller, command)
    _, vision = inspect_workflow(doc.obj)
    if not vision:
        raise ValueError('当前方案需要包含已绑定视觉服务的拍照和视觉移动。')
    if command['action'] == 'standard_teach':
        if command.get('write_copy'):
            root = station_root(command['solution'])
            if not (root / STATION_MARKER).is_file():
                raise ValueError('写入拍照位需要先创建独立联调方案。')
            index = next(i for i, task in enumerate(doc.obj['mission']['tasks'])
                         if task['guid'] == vision['capture']['guid'])
            update_capture(source, doc, index, joints)
            doc = Document(source)
        return dict(model=identity[2], joints_deg=joints,
                    source_sha256=hashlib.sha256(doc.raw).hexdigest())
    if not command.get('confirmed_loaded'):
        raise ValueError('请确认视觉工控机已加载当前联调方案并连接相机。')
    if hashlib.sha256(doc.raw).hexdigest() != command.get('source_sha256'):
        raise ValueError('Viz 工程已保存修改，请重新记录拍照位。')
    taught = command.get('joints_deg')
    if not isinstance(taught, list) or len(taught) != 6 or any(
            not math.isfinite(float(x)) or abs(float(x)-y)>0.1 for x, y in zip(taught, joints)):
        raise ValueError('机器人当前关节角与刚记录的拍照位不一致。')
    target = vision['capture']['degrees']
    if any(abs(x-y)>0.1 for x,y in zip(target,joints)):
        raise ValueError('实体拍照位与 Viz 拍照定点不同，请在新工程内核对该定点后重新记录。')
    tasks = doc.obj['mission']['tasks']
    safe_preview_types = {'move', 'relative_move', 'move_along_line', 'visual_look', 'visual_move',
                          'check_look', 'stop_execution', 'procedure_exit'}
    if any(task['type'] not in safe_preview_types for task in tasks):
        raise ValueError('试拍工程含其他动作。请在新工程保留定点、视觉识别和视觉移动。')
    recognition = next(task for task in tasks if task['guid']==vision['recognition']['guid'])
    if recognition.get('is_eye_in_hand') is not False:
        raise ValueError('当前试拍支持固定相机。眼在手上需要读取并验证同一时刻的法兰位姿。')
    return dict(vision_service=vision['vision_service'], **read_round(command['vision_host'], command['vision_port'], joints))


STATION_MARKER = '.gzc-standard-station.json'


def station_root(solution):
    root = Path(solution).resolve(strict=True)
    return root.parent if root.is_file() else root


def create_station(seed, destination):
    root = station_root(seed)
    target = Path(destination).resolve()
    if target.exists() or target.is_relative_to(root) or str(target).startswith('\\\\'):
        raise ValueError('请选择本机尚不存在的新工作站目录。')
    _, vision = inspect_workflow(Document(solution_workflow(root)).obj)
    if not vision:
        raise ValueError('请使用已绑定拍照位、视觉识别和视觉移动的方案作为起点。')

    def reject_links(folder, names):
        for name in names:
            entry = Path(folder, name)
            if getattr(entry.lstat(), 'st_file_attributes', 0) & 0x400 or entry.is_symlink():
                raise ValueError(f'起点方案含链接目录或文件：{name}。')
        return {STATION_MARKER}

    with TemporaryDirectory(prefix='.gzc-station-', dir=target.parent) as temp:
        staged = Path(temp, 'station')
        shutil.copytree(root, staged, ignore=reject_links)
        solution_workflow(staged)
        (staged / STATION_MARKER).write_text(json.dumps({'version': 1}), encoding='utf-8')
        publish_move(staged, target)
    return dict(solution=str(target), vision_service=vision['vision_service'])


def replace_field(node, route, value):
    if node.major == 6:
        return node.prefix + replace_field(node.children[0], route, value)
    if not route:
        return value
    children = [child.raw for child in node.children]
    key = route[0]
    if node.major == 5:
        index, = (i + 1 for i in range(0, len(children), 2) if node.children[i].plain() == key)
    elif node.major == 4 and isinstance(key, int):
        index = key
    else:
        raise ValueError('不能识别 Viz 定点的存储格式。')
    children[index] = replace_field(node.children[index], route[1:], value)
    return node.prefix + b''.join(children) + (b'\xff' if node.indefinite else b'')


def update_capture(source, doc, index, joints):
    target = [math.radians(angle) for angle in joints]
    if doc.node is None:
        doc.obj['mission']['tasks'][index]['target'] = target
        payload = json.dumps(doc.obj, ensure_ascii=False, indent=2).encode(doc.encoding)
    else:
        payload = replace_field(doc.node, ('mission', 'tasks', index, 'target'), cbor(target))
    with NamedTemporaryFile(dir=source.parent, delete=False) as temporary:
        temporary.write(payload)
    scratch = Path(temporary.name)
    try:
        if source.read_bytes() != doc.raw:
            raise ValueError('Viz 工程刚被修改，请重新读取后示教。')
        os.replace(scratch, source)
    finally:
        scratch.unlink(missing_ok=True)


if __name__ == '__main__':
    import argparse
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('seed')
    parser.add_argument('destination')
    args = parser.parse_args()
    try:
        print(json.dumps(create_station(args.seed, args.destination), ensure_ascii=False))
    except (ValueError, OSError) as error:
        parser.exit(1, str(error) + '\n')
