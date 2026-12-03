"""Identify a single capture and matching visual move in a saved Viz workflow."""
from collections import defaultdict

from estun_program_export import fixed_point, fixed_steps


def task_label(task):
    return dict(step=task['taskID'], guid=task['guid'], name=task.get('objectName') or None)


def inspect_workflow(project):
    group = project['mission']
    nodes = group['tasks']
    if not any(node['type'] in ('visual_look', 'visual_move') for node in nodes):
        return fixed_steps(project), None

    tasks = {node['guid']: node for node in nodes}
    if len(tasks) != len(nodes):
        raise ValueError('Viz 步骤标识重复。')
    entry = group['entry']['guid']
    outgoing = defaultdict(list)
    for edge in group['transitions']:
        outgoing[edge['source_guid']].append(edge)

    reached = set()
    pending = [edge['dest_guid'] for edge in outgoing[entry]]
    while pending:
        guid = pending.pop()
        if guid in reached:
            continue
        if guid not in tasks:
            raise ValueError('Viz 连线指向不存在的步骤。')
        reached.add(guid)
        pending.extend(edge['dest_guid'] for edge in outgoing[guid])
    reachable = [node for node in nodes if node['guid'] in reached]
    looks = [node for node in reachable if node['type'] == 'visual_look' and not node.get('skipExec')]
    moves = [node for node in reachable if node['type'] == 'visual_move' and not node.get('skipExec')]
    if len(looks) != 1 or len(moves) != 1:
        raise ValueError(f'自动识别需要一组视觉识别和视觉移动。当前找到 {len(looks)} 个视觉识别、'
                         f'{len(moves)} 个视觉移动。')
    look, move = looks[0], moves[0]
    service = look.get('vision_name')
    if not isinstance(service, str) or not service.strip() or move.get('vision_name') != service:
        raise ValueError(f'视觉识别 {look["taskID"]} 与视觉移动 {move["taskID"]} 需要绑定同一个视觉服务。')
    if move.get('reuseVisionResult') or move.get('shareVisionResult') or not move.get('sendTarget'):
        raise ValueError(f'视觉移动 {move["taskID"]} 需要发送本轮视觉目标。请核对复用视觉结果及发送目标设置。')

    def next_task(guid, unique=False):
        edges = outgoing[guid]
        forward = [edge for edge in edges if edge['out_port'] == 0]
        if len(forward) != 1 or (unique and len(edges) != 1):
            raise ValueError('无法确定唯一的拍照路径。请检查入口、拍照位和视觉步骤间的连线。')
        return forward[0]['dest_guid']

    guid = next_task(entry, unique=True)
    prefix = []
    visited = {entry}
    while guid != look['guid']:
        if guid in visited:
            raise ValueError('到拍照位之前存在回路。')
        visited.add(guid)
        prefix.append(fixed_point(tasks[guid]))
        guid = next_task(guid, unique=True)
    if not prefix or len({point['step'] for point in prefix}) != len(prefix):
        raise ValueError('请在视觉识别前连接有唯一编号的六轴定点作为拍照位。')

    guid = next_task(look['guid'])
    visited.add(look['guid'])
    while guid != move['guid']:
        if guid in visited:
            raise ValueError('视觉识别与视觉移动之间存在回路。')
        visited.add(guid)
        node = tasks[guid]
        if node['type'] == 'check_look' and node.get('vision_name') != service:
            raise ValueError(f'检查视觉结果步骤 {node["taskID"]} 使用了其他视觉服务。')
        if node['type'] not in ('check_look', 'tcp', 'move', 'relative_move', 'smart_path_in_bin'):
            raise ValueError(f'拍照到视觉移动之间的步骤 {node["taskID"]} 需要单独确认。')
        guid = next_task(guid)

    pending = [edge['dest_guid'] for edge in outgoing[look['guid']]]
    downstream = set()
    capture_prefix = {point['guid'] for point in prefix}
    while pending:
        guid = pending.pop()
        if guid in downstream:
            continue
        if guid == look['guid'] or guid in capture_prefix:
            raise ValueError('流程会重复到达拍照位或重新触发视觉识别，无法作为单轮取路径导出。')
        downstream.add(guid)
        pending.extend(edge['dest_guid'] for edge in outgoing[guid])

    return prefix, dict(capture=prefix[-1], recognition=task_label(look), visual_move=task_label(move),
                        vision_service=service)
