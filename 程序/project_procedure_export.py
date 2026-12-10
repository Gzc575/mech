"""Export an entire saved Viz or Vision workflow as a native JSON procedure."""
import argparse
import json
from pathlib import Path
import re
import sys
import tempfile
import uuid

sys.path.insert(0, str(Path(__file__).resolve().parent))
from solution_export import Document, IMPORTANT, io_path, publish_move
from scene_project_reader import project_file


REFERENCE_FIELDS = {
    'vision_name': 'Vision 工程', 'visionservicewhoselatestpclshouldbeusedinplanning': 'Vision 工程',
    'toolname': '工具', 'tool_name': '工具', 'end_effector_name': '工具',
    'model_name': '模型', 'modelpackagename': '模型包', 'workobject_name': '工件',
    'calibgroupname': '标定组', 'virtualcalibgroupname': '虚拟标定组', 'cameraid': '相机',
    'roifile': 'ROI 文件', 'roifilename': 'ROI 文件',
}
FILE_SUFFIXES = {'.py', '.json', '.vis', '.viz', '.stl', '.ply', '.pcd', '.obj', '.dlk'}
GUID = re.compile(r'^\{?[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\}?$')


def group_nodes(group, kind, nodes, references):
    child_key = 'tasks' if kind == 'viz' else 'steps'
    children = group.get(child_key)
    if not isinstance(children, list):
        raise ValueError('步骤组合缺少有效的子步骤。')
    nodes.append(group)
    local = set()
    if kind == 'viz':
        entry = group.get('entry')
        if not isinstance(entry, dict) or not entry.get('guid'):
            raise ValueError('Viz 步骤组合缺少入口。')
        nodes.append(entry)
        local.add(entry['guid'])
    for node in children:
        if not isinstance(node, dict) or not node.get('guid'):
            raise ValueError('工程包含缺少标识的步骤。')
        local.add(node['guid'])
        if node.get('type') == ('procedure' if kind == 'viz' else 'Procedure'):
            group_nodes(node, kind, nodes, references)
        else:
            nodes.append(node)
    if kind == 'viz':
        collections = (('transitions', ('source_guid', 'dest_guid')),)
    else:
        collections = (('data_flows', ('src_step', 'dest_step')),
                       ('ctrl_flows', ('src_step', 'dest_step')),
                       ('procedure_entries', ('step',)), ('procedure_ends', ('step',)))
    for key, fields in collections:
        for edge in group.get(key, []):
            for field in fields:
                endpoint = edge.get(field)
                if endpoint is not None and endpoint not in local:
                    references.add(f'组合外连线：{key} / {endpoint}')


def copy_with_ids(value, guid_map):
    if isinstance(value, dict):
        return {guid_map.get(key, key): copy_with_ids(child, guid_map)
                for key, child in value.items()}
    if isinstance(value, list):
        return [copy_with_ids(child, guid_map) for child in value]
    return guid_map.get(value, value) if isinstance(value, str) else value


def references_in(value, result, field='', step=''):
    if isinstance(value, dict):
        step = value.get('objectName') or step
        if isinstance(value.get('digital_list'), list) and value['digital_list']:
            direction = {'set_do': 'DO', 'check_di': 'DI'}.get(value.get('type'), 'IO')
            for point in value['digital_list']:
                if isinstance(point, dict) and type(point.get('port')) is int:
                    result.add(f'{direction}{point["port"]} · 核对目标工程映射')
        for key, child in value.items():
            references_in(child, result, key.lower(), step)
    elif isinstance(value, list):
        for child in value:
            references_in(child, result, field, step)
    elif isinstance(value, str) and value.strip() and not value.startswith('<resource>'):
        category = REFERENCE_FIELDS.get(field)
        if category is None and (field in IMPORTANT or 'path' in field or 'file' in field):
            if Path(value.replace('\\', '/')).suffix.lower() in FILE_SUFFIXES:
                category = '外部文件'
        if category:
            result.add(f'{category}：{value}' + (f' · {step}' if step else ''))


def load_project(source):
    source = source.resolve(strict=True)
    kind = source.suffix.lower().lstrip('.')
    if kind not in ('viz', 'vis'):
        raise ValueError('请选择 .viz 或 .vis 工程文件。')
    raw = Document(source).obj
    group = raw.get('mission') if kind == 'viz' else raw
    if not isinstance(group, dict) or group.get('type') != ('procedure' if kind == 'viz' else 'Procedure'):
        raise ValueError('文件中没有可识别的原生步骤组合。')
    if not group.get('tasks' if kind == 'viz' else 'steps'):
        raise ValueError('源工程没有步骤。')
    return source, kind, raw, group


def solution_projects(root):
    root = root.resolve(strict=True)
    manifest = root / '.msoln'
    if not manifest.is_file():
        raise ValueError('请选择直接包含 .msoln 的方案目录。')
    raw = Document(manifest).obj
    candidates = [('viz', raw.get('viz_project'))]
    vision = raw.get('vis_projects') or {}
    candidates.extend(('vis', name) for name in sorted(vision, key=lambda name: (
        vision[name] if isinstance(vision[name], (int, float)) else float('inf'), name)))
    projects, missing = [], []
    for kind, name in candidates:
        if not isinstance(name, str) or not name:
            continue
        path = project_file(root, name, '.'+kind)
        if path is not None and path.suffix.lower() == '.'+kind and root in path.resolve().parents:
            projects.append(dict(kind=kind, name=name, path=str(path)))
        else:
            missing.append(name)
    if not projects:
        raise ValueError('该方案没有可读取的 Viz 或 Vision 工程。')
    return dict(projects=projects, missing=missing)


def selected_group(group, kind, route, selected):
    child_key = 'tasks' if kind == 'viz' else 'steps'
    for guid in route:
        group = next((step for step in group[child_key]
                      if step.get('guid') == guid and child_key in step), None)
        if group is None:
            raise ValueError('所选步骤组合已变化，请重新打开工程。')
    if not selected:
        return group, 0
    selected = set(selected)
    steps = [step for step in group[child_key] if step.get('guid') in selected]
    if len(steps) != len(selected):
        raise ValueError('所选步骤已变化，请重新打开工程。')
    if len(steps) == 1 and child_key in steps[0]:
        return steps[0], 0
    if kind == 'vis':
        picked = dict(group, steps=steps, property_groups=[])
        cuts = 0
        for key in ('data_flows','ctrl_flows'):
            edges = group.get(key, [])
            picked[key] = [edge for edge in edges if edge['src_step'] in selected and edge['dest_step'] in selected]
            cuts += sum((edge['src_step'] in selected)!=(edge['dest_step'] in selected) for edge in edges)
        for key in ('procedure_entries','procedure_ends'):
            picked[key] = [port for port in group.get(key, []) if port['step'] in selected]
        return picked, cuts
    entry = group['entry']['guid']
    existing = group.get('transitions', [])
    connections = [edge for edge in existing if edge['source_guid'] in (selected | {entry})
                   and edge['dest_guid'] in selected]
    incoming = {edge['dest_guid'] for edge in existing if edge['dest_guid'] in selected
                and edge['source_guid'] not in selected}
    if not incoming:
        incoming = selected - {edge['dest_guid'] for edge in connections}
    if len(incoming)==1 and not any(edge['source_guid'] == entry for edge in connections):
        connections.insert(0, dict(source_guid=entry, dest_guid=next(iter(incoming)), out_port=0))
    cuts = sum((edge['source_guid'] in selected) != (edge['dest_guid'] in selected)
               and edge['source_guid'] != entry for edge in existing)
    return dict(group, tasks=steps, transitions=connections), cuts


def export(source, destination, route=(), selected=()):
    source, kind, raw, group = load_project(source)
    destination = destination.resolve()
    if destination.suffix.lower() != '.json' or destination.exists():
        raise ValueError('请为步骤组合选择一个尚未存在的 JSON 文件。')
    group, cuts = selected_group(group, kind, route, selected)

    nodes, references = [], set()
    group_nodes(group, kind, nodes, references)
    guid_map = {}
    for node in nodes:
        key = node.get('guid')
        if not isinstance(key, str) or not GUID.fullmatch(key) or key in guid_map:
            raise ValueError('工程存在空白、无效或重复的步骤标识。')
        generated = str(uuid.uuid4())
        guid_map[key] = '{'+generated+'}' if key.startswith('{') else generated
    references_in(group, references)
    if cuts:
        references.add(f'{cuts} 条连接指向未选步骤，导入后按需重新接线。')
    if kind=='viz' and selected and not any(edge['source_guid']==group['entry']['guid'] for edge in group['transitions']):
        references.add('所选步骤没有唯一入口，导入后在组合内接上入口。')
    if kind == 'viz':
        for key, label in (('robots','机器人与坐标系'), ('model_library','场景模型库'),
                           ('global_tool_action_info','工具动作')):
            if raw.get(key):
                references.add('目标工程需核对：'+label)
    if any((folder/'parameter_recipe_config.json').is_file() for folder in (source.parent, source.parent.parent)):
        references.add('工程参数配方：parameter_recipe_config.json')
    name = group.get('objectName') or source.stem if route or selected else source.stem
    result = copy_with_ids(group, guid_map)
    result['objectName'] = name
    result['template_trTypes'] = {**result.get('template_trTypes', {}), 'zh': name, 'en': name}
    if kind == 'vis':
        result.setdefault('version', raw.get('project_modified_version', '2.2.2'))
        result.setdefault('template_type', name)
        result.setdefault('procedure_entries', [])
        result.setdefault('procedure_ends', [])
    # Serialize before touching the destination; leave no half-written import file.
    material = json.dumps(result, ensure_ascii=False, indent=2, allow_nan=False)
    with tempfile.TemporaryDirectory(prefix='.gzc-procedure-', dir=destination.parent) as scratch:
        staged = Path(scratch)/destination.name
        staged.write_text(material, encoding='utf-8')
        publish_move(staged, destination)
    return dict(path=str(destination), kind=kind, steps=len(nodes)-1-
                (sum(isinstance(node.get('entry'),dict) for node in nodes) if kind=='viz' else 0),
                references=sorted(references))


def main():
    args = argparse.ArgumentParser()
    args.add_argument('source', type=Path)
    args.add_argument('destination', type=Path, nargs='?')
    args.add_argument('--route', action='append', default=[])
    args.add_argument('--select', action='append', default=[])
    args.add_argument('--projects', action='store_true')
    request = args.parse_args()
    try:
        if request.projects:
            result = solution_projects(request.source)
        elif request.destination is None:
            _, kind, _, group = load_project(request.source)
            result = dict(kind=kind, group=group)
        else:
            result = export(request.source, request.destination, request.route, request.select)
        print(json.dumps(dict(type='result', **result), ensure_ascii=True))
    except Exception as error:
        print(json.dumps(dict(type='error', message=str(error)), ensure_ascii=True))
        return 1
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
