"""Apply named Station model recipes and start only after fresh Vision readbacks."""
import argparse
import json
from pathlib import Path
import sys
import time
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from robot_program_export import solution_workflow
from solution_export import Document
from viz_scene_reader import Reader, normalized


def read_json(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def project_directory(solution):
    path = Path(solution).resolve(strict=True)
    return path.parent if path.name.lower() == '.msoln' and path.is_file() else path


def models(root):
    base = root / 'station' / 'models'
    if not base.is_dir():
        return []
    result = []
    for path in sorted(base.glob('*/model.json')):
        model = read_json(path)
        if (model.get('id') == path.parent.name and isinstance(model.get('name'), str)
                and model['name'].strip() and model.get('status') == 'registered'):
            result.append(dict(id=model['id'], name=model['name']))
    return result


def recipe_plan(root, model):
    manifest = Document(root / '.msoln').obj
    projects = manifest.get('vis_projects') or {}
    config = read_json(root / 'station' / 'station_type.json')
    pick = read_json(root / 'station' / 'models' / model['id'] / 'pick.json').get('inputs', {})
    primary = pick.get('project')
    if primary not in projects:
        raise ValueError('所选型号未绑定已登记的抓取 Vision 工程。')
    fields = {}

    def register(name, parameter):
        if name in projects and isinstance(parameter, str) and parameter.strip():
            names = fields.setdefault(name, set())
            names.add(parameter)

    for key in ('vision_roles', 'vision_calls', 'pick_zones'):
        for binding in (config.get(key) or {}).values():
            register(binding.get('project'), (binding.get('parameters') or {}).get('workpiece'))
    for name, mapping in (config.get('vision_project_parameters') or {}).items():
        for label, role in mapping.items():
            if role == 'workpiece':
                register(name, label)
    if primary not in fields:
        raise ValueError(f'{primary} 未绑定 Station 工件名参数。')
    plan = []
    for name, labels in sorted(fields.items()):
        folder = (root / name).resolve()
        if folder.parent != root:
            raise ValueError('Vision 工程文件夹必须位于方案内。')
        if not (folder / 'parameter_recipe_config.json').is_file():
            raise ValueError(f'{name} 缺少参数配方，无法验证型号。')
        recipes = read_json(folder / 'parameter_recipe_config.json')
        properties = recipes.get('properties') or []
        indices = [i for i, field in enumerate(properties) if field.get('remark_name') in labels]
        if {properties[i]['remark_name'] for i in indices} != labels or len(indices) != len(labels):
            raise ValueError(f'{name} 的工件名参数缺失或重复。')
        names, values = recipes.get('recipeNames'), recipes.get('values')
        if not isinstance(names, list) or not isinstance(values, list) or len(names) != len(values):
            raise ValueError(f'{name} 的配方结构无法识别。')
        matched = [recipe for recipe, row in zip(names, values) if isinstance(recipe, str)
                   and isinstance(row, list) and all(i < len(row) and row[i] == model['name'] for i in indices)]
        if len(matched) != 1 or names.count(matched[0]) != 1:
            raise ValueError(f'{name} 缺少「{model["name"]}」唯一配方。')
        plan.append(dict(project=name, directory=str(folder), recipe=matched[0]))
    return plan


class StationTransport:
    def __init__(self, root):
        import psutil
        from unified_service.caller import HubCaller
        from unified_service.caller import ServiceCaller
        self.psutil = psutil
        self.caller = ServiceCaller
        self.hub = HubCaller(address='127.0.0.1:5308')
        self.root = root
        self.expected_viz = str(solution_workflow(root).parent)
        self.reader = Reader()
        try:
            self.reader.attach(self.expected_viz, minimal=True)
            process = psutil.Process(self.reader.pid)
            if process.username() != psutil.Process().username():
                raise ValueError('Station 的 Viz 会话由其他用户打开。')
            ports = self.ports(process)
            matches = [int(row['port']) for row in self.hub.find_services_by_name('Mech-Viz', timeout=2)
                       if int(row['port']) in ports]
            if len(set(matches)) != 1:
                raise ValueError('找不到与当前 Viz 同进程的 Station 接口。')
            self.app = ServiceCaller(address=f'127.0.0.1:{matches[0]}')
            host = self.call(self.app, 'getWorkstationHostState')
            if host.get('ok') is not True or host.get('hosted') is not True or host.get('workspace') != 'station':
                raise ValueError('请在选定方案的 Viz 中打开「工作站模式」。')
        except Exception:
            self.close()
            raise

    @staticmethod
    def ports(process):
        connections = getattr(process, 'net_connections', None) or process.connections
        return {row.laddr.port for row in connections(kind='tcp') if row.status == 'LISTEN'}

    @staticmethod
    def call(caller, method, args=None):
        raw = caller.call(method, args or {}, timeout=6)
        return json.loads(raw) if raw else {}

    def close(self):
        self.reader.close()

    def snapshot(self):
        self.reader.guard()
        result = self.call(self.app, 'webStationSnapshot')
        self.reader.guard()
        if result.get('ok') is not True:
            raise ValueError(self.error_message(result, 'Station 未返回有效运行状态。'))
        path = result.get('solution_dir')
        if not isinstance(path, str) or normalized(path) != normalized(str(self.root)):
            raise ValueError('Station 打开的方案与 GZC 所选方案不一致。')
        if result.get('ready') is not True or result.get('suspended') is True:
            raise ValueError('Station 当前未就绪。')
        return result

    def command(self, epoch, target, method, params):
        self.reader.guard()
        response = self.call(self.app, 'webStationCall', dict(target=target, method=method,
                             args=dict(params=params, epoch=epoch, client_id=str(uuid4()))))
        if response.get('ok') is not True:
            raise ValueError(self.error_message(response, 'Station 未接受请求。'))

    @staticmethod
    def error_message(response, fallback):
        error = response.get('error')
        return (error.get('message') if isinstance(error, dict) else error) or fallback

    def vision_client(self, row):
        expected = normalized(row['directory'])
        candidates = []
        for service in self.hub.find_services_by_name(row['project'], timeout=2):
            if service.get('type') != 'vision3d' or service.get('ip') != '127.0.0.1':
                continue
            metadata = service.get('other_info') or {}
            path = metadata.get('project_dir') or metadata.get('project_path')
            port = int(service['port'])
            client = self.caller(address=f'127.0.0.1:{port}')
            providers = [proc for proc in self.psutil.process_iter(['name', 'username'])
                         if (proc.info['name'] or '').lower() == 'mmind_vision.exe'
                         and proc.info['username'] == self.psutil.Process().username()
                         and port in self.ports(proc)]
            if len(providers) != 1:
                continue
            if isinstance(path, str) and Path(path).is_absolute():
                project = Path(path)
                if project.suffix.lower() in ('.vis', '.json'):
                    project = project.parent
                verified = normalized(str(project)) == expected
            else:
                verified = self.vision_app_contains(providers[0], row['project'])
            if verified:
                candidates.append(client)
        if len(candidates) != 1:
            raise ValueError(f'{row["project"]} 的 Vision 运行工程无法唯一核对。')
        return candidates[0]

    def vision_app_contains(self, process, name):
        ports = self.ports(process)
        apps = {int(row['port']) for row in self.hub.find_services_by_name('Mech-Vision', timeout=2)
                if row.get('ip') == '127.0.0.1' and int(row['port']) in ports}
        if len(apps) != 1:
            return False
        port = next(iter(apps))
        app = self.caller(address=f'127.0.0.1:{port}')
        state = self.call(app, 'getAppStatus')
        path = (state.get('solution_info') or {}).get('path')
        return (isinstance(path, str) and normalized(path) == normalized(str(self.root))
                and name in (state.get('projects_id') or {}).values())

    def current(self, client):
        reply = self.call(client, 'getRecipesInfo')
        name, recipes = reply.get('current_recipe_name'), reply.get('recipe_names')
        if not isinstance(name, str) or not isinstance(recipes, list) or (name and name not in recipes):
            raise ValueError('Vision 未提供有效的当前配方读回。')
        return name, recipes

    def switch(self, client, recipe):
        reply = client.call('setParameterRecipeByName', {'parameter_recipe_name': recipe}, timeout=6)
        if reply:
            decoded = reply.decode('utf-8') if isinstance(reply, bytes) else reply
            if decoded.strip() not in ('{}', ''):
                raise ValueError('Vision 配方切换返回：' + decoded[:180])


def station_context(transport, epoch=None, stopped=True):
    snapshot = transport.snapshot()
    value = snapshot.get('epoch')
    production = snapshot.get('production') or {}
    if value is None or (epoch is not None and epoch != value):
        raise ValueError('Station 会话已变化，请重新选择型号。')
    if stopped and production.get('runPhase') != 'idle':
        raise ValueError('Station 未处于待命状态。')
    return value, production


def prepare_vision(transport, plan):
    result = []
    for row in plan:
        client = transport.vision_client(row)
        current, choices = transport.current(client)
        if row['recipe'] not in choices:
            raise ValueError(f'{row["project"]} 的实时工程没有配方「{row["recipe"]}」。')
        result.append((row, client, current))
    return result


def verify_selected(transport, model, epoch):
    _, state = station_context(transport, epoch)
    if state.get('currentModelId') != model['id']:
        raise ValueError('Station 当前工件已经变化，请重新确认型号。')
    return state


def wait_for_station_update(transport, epoch, key, expected):
    deadline = time.monotonic() + 1.5
    while True:
        _, state = station_context(transport, epoch)
        if state.get(key) == expected:
            return
        if time.monotonic() >= deadline:
            raise ValueError('Station 未确认所选型号或运行模式。')
        time.sleep(0.1)


def apply_selection(transport, model, plan):
    epoch, previous = station_context(transport)
    sources = prepare_vision(transport, plan)
    if not previous.get('models'):
        transport.command(epoch, 'nav', 'goTo', ['simulation'])
        _, previous = station_context(transport, epoch)
    available = [row for row in previous.get('models', []) if row.get('id') == model['id']]
    if len(available) != 1 or available[0].get('configured') is not True:
        raise ValueError(f'「{model["name"]}」的 Station 处理台尚未配置。')
    previous_id = previous.get('currentModelId')
    changes = []
    try:
        if previous_id != model['id']:
            transport.command(epoch, 'production', 'selectModel', [model['id']])
            wait_for_station_update(transport, epoch, 'currentModelId', model['id'])
        verify_selected(transport, model, epoch)
        for row, client, original in sources:
            verify_selected(transport, model, epoch)
            if transport.current(client)[0] != original:
                raise ValueError(f'{row["project"]} 的配方被其他窗口更改。')
            if original != row['recipe']:
                changes.append((row, client, original))
                transport.switch(client, row['recipe'])
            if transport.current(client)[0] != row['recipe']:
                raise ValueError(f'{row["project"]} 配方读回不一致。')
        verify_selected(transport, model, epoch)
    except Exception as error:
        failed = []
        for row, client, original in reversed(changes):
            try:
                if transport.current(client)[0] == row['recipe']:
                    transport.switch(client, original)
                if transport.current(client)[0] != original:
                    failed.append(row['project'])
            except Exception:
                failed.append(row['project'])
        try:
            _, latest = station_context(transport, epoch)
            if previous_id != model['id'] and latest.get('currentModelId') == model['id']:
                if previous_id:
                    transport.command(epoch, 'production', 'selectModel', [previous_id])
                    wait_for_station_update(transport, epoch, 'currentModelId', previous_id)
                else:
                    failed.append('Station 型号（此前未选）')
        except Exception:
            failed.append('Station 型号')
        detail = '；恢复需核对：' + '、'.join(failed) if failed else ''
        raise ValueError(str(error) + detail) from error
    return dict(model=model, epoch=epoch, recipes=[dict(project=row['project'], recipe=row['recipe']) for row in plan])


def start_selected(transport, model, plan, epoch, mode, expected_recipes):
    if epoch is None or mode not in ('simulation', 'production'):
        raise ValueError('请先确认工件与 Vision 参数，再选择运行模式。')
    if expected_recipes != [dict(project=row['project'], recipe=row['recipe']) for row in plan]:
        raise ValueError('方案配方记录已变化，请重新应用工件型号。')
    state = verify_selected(transport, model, epoch)
    simulate = mode == 'simulation'
    if state.get('simulationPage') is not simulate:
        transport.command(epoch, 'nav', 'goTo', [mode])
        wait_for_station_update(transport, epoch, 'simulationPage', simulate)
    state = verify_selected(transport, model, epoch)
    if state.get('simulationPage') is not simulate:
        raise ValueError('Station 运行模式没有切换成功。')
    if not simulate and state.get('robotConnected') is not True:
        raise ValueError('Station 未确认机器人已连接。')
    if state.get('confirmShown') is True:
        raise ValueError('Station 有待处理的确认提示，请先查看提示。')
    for row, _client, current in prepare_vision(transport, plan):
        if current != row['recipe']:
            raise ValueError(f'{row["project"]} 实际配方已改变，请重新应用型号。')
    state = verify_selected(transport, model, epoch)
    if (state.get('simulationPage') is not simulate or state.get('confirmShown') is True
            or not simulate and state.get('robotConnected') is not True):
        raise ValueError('Station 运行模式或连接已变化。')
    transport.command(epoch, 'production', 'startSimulation' if simulate else 'startReal', [])
    _, latest = station_context(transport, epoch, stopped=False)
    message = (latest.get('confirmText') if latest.get('confirmShown') else latest.get('bannerText'))
    if not message and latest.get('runPhase') != 'idle':
        message = latest.get('runStatusText')
    return dict(message=message or '启动请求已送达，请查看 Station 运行状态。')


def run(request, transport_factory=StationTransport):
    root = project_directory(request['solution'])
    registered = models(root)
    action = request['action']
    if action == 'models':
        return dict(models=registered)
    model = next((row for row in registered if row['id'] == request.get('model')), None)
    if model is None and action != 'stop':
        raise ValueError('所选型号未在当前方案登记。')
    if action not in ('apply', 'start', 'stop'):
        raise ValueError('未知 Station 操作。')
    plan = recipe_plan(root, model) if action != 'stop' else None
    transport = transport_factory(root)
    try:
        if action == 'stop':
            epoch, _ = station_context(transport, request.get('epoch'), stopped=False)
            transport.command(epoch, 'production', 'stop', [])
            return dict(message='Station 已接受停止请求。')
        if action == 'apply':
            return apply_selection(transport, model, plan)
        return start_selected(transport, model, plan, request.get('epoch'), request.get('mode'), request.get('recipes'))
    finally:
        transport.close()


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('request', type=Path)
    args = parser.parse_args()
    try:
        print(json.dumps(dict(type='result', **run(read_json(args.request))), ensure_ascii=False))
    except Exception as exc:
        print(json.dumps(dict(type='error', message=str(exc)), ensure_ascii=False))
        sys.exit(1)
