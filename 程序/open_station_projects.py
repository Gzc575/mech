"""Read the open local Vision/Viz projects to identify an existing solution."""
import argparse
import json
import sys
from pathlib import Path

# The desktop starts this worker in isolated mode.
sys.path.insert(0, str(Path(__file__).resolve().parent))


def solution_root(value):
    path = Path(value) if isinstance(value, str) and value else None
    if path is None or not path.is_absolute():
        return ''
    folder = path.parent if path.is_file() or path.suffix.lower() in ('.msoln', '.vis', '.viz') else path
    for candidate in (folder, *folder.parents):
        if (candidate / '.msoln').is_file():
            return str(candidate.resolve())
    return ''


def read_vision():
    import psutil
    from unified_service.caller import HubCaller, ServiceCaller
    from station_workpiece_runtime import StationTransport
    user = psutil.Process().username()
    ports = set()
    for process in psutil.process_iter(['name', 'username']):
        if (process.info['name'] or '').lower() != 'mmind_vision.exe' or process.info['username'] != user:
            continue
        try:
            ports.update(StationTransport.ports(process))
        except (psutil.Error, OSError):
            continue
    if not ports:
        raise ValueError('未找到本机已打开的 Vision 会话。')
    hub = HubCaller(address='127.0.0.1:5308')
    services = {int(row['port']) for row in hub.find_services_by_name('Mech-Vision', timeout=2)
                if row.get('ip') == '127.0.0.1' and int(row['port']) in ports}
    if len(services) != 1:
        raise ValueError('无法唯一确认当前 Vision 会话。')
    app = ServiceCaller(address=f'127.0.0.1:{next(iter(services))}')
    raw = app.call('getAppStatus', {}, timeout=3)
    state = json.loads(raw) if raw else {}
    root = solution_root((state.get('solution_info') or {}).get('path'))
    if not root:
        raise ValueError('Vision 未返回可辨认的方案路径。')
    projects = state.get('projects_id') or {}
    names = sorted({name for name in projects.values() if isinstance(name, str)}) if isinstance(projects, dict) else []
    return dict(solution=root, project='、'.join(names[:3])+(' 等' if len(names)>3 else ''))


def read_viz(excluded_pid):
    from viz_scene_reader import Reader
    reader = Reader()
    try:
        discover = reader.discover
        if excluded_pid:
            reader.discover = lambda: [row for row in discover() if row['pid'] != excluded_pid]
        info = reader.attach('', minimal=True)
        path = info['project']
        root = solution_root(path)
        if not root:
            raise ValueError('Viz 工程未找到所属的 .msoln 方案。')
        return dict(solution=root, project=Path(path).name)
    finally:
        reader.close()


def read(request):
    result = {}
    sources = [('vision', read_vision), ('viz', lambda: read_viz(request.get('exclude_viz_pid')))]
    for name, reader in sources:
        if request.get(name) is True:
            try:
                result[name] = reader()
            except Exception as exc:
                result[name] = dict(error=str(exc))
    return result


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('request', type=Path)
    args = parser.parse_args()
    print(json.dumps(read(json.loads(args.request.read_text(encoding='utf-8-sig'))), ensure_ascii=False))
