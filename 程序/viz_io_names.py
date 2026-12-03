"""Read and update individual Mech-Viz IO comments without contacting equipment."""
import copy
from contextlib import contextmanager
import hashlib
import json
import math
import os
from pathlib import Path
import sys
import tempfile
import uuid

sys.path.insert(0, str(Path(__file__).resolve().parent))
from solution_export import Document, identity, io_path, read, write


def inspect_points(project):
    mission = project.get('mission') if isinstance(project, dict) else None
    if not isinstance(mission, dict) or not isinstance(mission.get('tasks'), list):
        raise ValueError('没有找到可识别的 Viz 工程流程。')

    def walk(group, path=('mission',), groups=()):
        for index, task in enumerate(group.get('tasks') or []):
            if not isinstance(task, dict):
                continue
            route = path + ('tasks', str(index))
            step = str(task.get('objectName') or '未命名步骤')
            kind = {'set_do': 'DO', 'check_di': 'DI'}.get(task.get('type'))
            if kind and task.get('source', 0) == 0:
                for number, signal in enumerate(task.get('digital_list') or []):
                    if not isinstance(signal, dict):
                        continue
                    port = signal.get('port')
                    if isinstance(port, bool) or not str(port).isdigit():
                        continue
                    comment = signal.get('comment')
                    if comment is not None and not isinstance(comment, str):
                        continue
                    target = route + ('digital_list', str(number))
                    row = dict(id='/'.join(target), kind=kind, port=int(port),
                               name=comment or '', group=' / '.join(groups), step=step)
                    yield target, signal, row
            yield from walk(task, route, groups + (step,))

    return list(walk(mission))


def snapshot(doc):
    return dict(path=str(doc.path), revision=hashlib.sha256(doc.raw).hexdigest(),
                file_revision=hashlib.sha256(doc.raw).hexdigest(),
                rows=[row for _, _, row in inspect_points(doc.obj)])


def same_data(left, right):
    if type(left) is not type(right):
        return False
    if isinstance(left, dict):
        return left.keys() == right.keys() and all(same_data(value, right[key]) for key, value in left.items())
    if isinstance(left, list):
        return len(left) == len(right) and all(same_data(a, b) for a, b in zip(left, right))
    return left == right or isinstance(left, float) and math.isnan(left) and math.isnan(right)


def replace_comments(doc, request):
    if request.get('action') == 'batch':
        changes = {}
        for point in request['points']:
            key = (point['kind'], point['port'])
            if key in changes or key[0] not in ('DO', 'DI') or not isinstance(key[1], int):
                raise ValueError('重复或无效的点位。')
            changes[key] = point['name'].strip()
        revised = copy.deepcopy(doc.obj)
        fields = {}
        found = set()
        for route, signal, row in inspect_points(revised):
            key = (row['kind'], row['port'])
            if key in changes:
                found.add(key)
                if signal.get('comment', '') != changes[key]:
                    signal['comment'] = changes[key]
                    fields[route] = {'comment': changes[key]}
        if found != set(changes):
            raise ValueError('点位引用已变化，请重新读取 Viz。')
        return doc.rewrite(lambda value, _: value, text_fields=fields), revised, len(fields)
    expected = set(request['ids'])
    name = request['name'].strip()
    if not expected or not name:
        raise ValueError('请选择 Viz 引用并填写点位名称。')

    revised = copy.deepcopy(doc.obj)
    fields = {}
    for route, signal, row in inspect_points(revised):
        if row['id'] not in expected:
            continue
        if (row['kind'], row['port']) != (request['kind'], request['port']):
            raise ValueError('所选 Viz 引用与点位不一致，请刷新后重试。')
        expected.remove(row['id'])
        if signal.get('comment') != name:
            fields[route] = {'comment': name}
            signal['comment'] = name
    if expected:
        raise ValueError('Viz 引用已变化，请刷新后重新选择。')

    return doc.rewrite(lambda value, _: value, text_fields=fields), revised, len(fields)


@contextmanager
def project_write_lock(path):
    if os.name != 'nt':
        yield
        return

    import ctypes
    from ctypes import wintypes
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    create = kernel.CreateFileW
    create.argtypes = (wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, wintypes.LPVOID,
                       wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE)
    create.restype = wintypes.HANDLE
    close = kernel.CloseHandle
    close.argtypes = (wintypes.HANDLE,)
    lock = path.with_name('.'+path.name+'.gzc-sync.lock')
    # Exclusive handle with delete-on-close, including when the worker exits unexpectedly.
    handle = create(io_path(lock), 0x40010000, 0, None, 4, 0x04000000, None)
    if handle == wintypes.HANDLE(-1).value:
        error = ctypes.get_last_error()
        if error in (32, 33):
            raise ValueError('该 Viz 工程正在同步名称，请刷新后再试。')
        raise ctypes.WinError(error)
    try:
        yield
    finally:
        close(handle)


def replace_project_file(path, stage):
    if os.name != 'nt':
        os.replace(stage, path)
        return
    import ctypes
    from ctypes import wintypes
    replace = ctypes.WinDLL('kernel32', use_last_error=True).ReplaceFileW
    replace.argtypes = (wintypes.LPCWSTR, wintypes.LPCWSTR, wintypes.LPCWSTR, wintypes.DWORD,
                        wintypes.LPVOID, wintypes.LPVOID)
    replace.restype = wintypes.BOOL
    # Preserve the original project file's ACLs and attributes.
    if not replace(io_path(path), stage, None, 0, None, None):
        raise ctypes.WinError(ctypes.get_last_error())


def update(path, request):
    with project_write_lock(path):
        return update_locked(path, request)


def update_locked(path, request):
    doc = Document(path)
    expected_revision = request['revision']
    if str(expected_revision).startswith('live:'):
        from io_name_state import revision as io_revision
        if request.get('file_revision') != snapshot(doc)['revision'] or io_revision(doc.obj) != expected_revision:
            raise ValueError('Viz 关闭后的文件与上次读取不一致，请重新读取核对。')
        expected_revision = request['file_revision']
    if snapshot(doc)['revision'] != expected_revision:
        raise ValueError('Viz 工程在预览后已保存或被修改。请刷新，对照两个名称后重新确认。')
    if request.get('action') == 'restore':
        backup = Path(request['backup']).resolve(strict=True)
        backup_root = Path(request['backups']).resolve(strict=True)
        if backup.suffix == '.json':
            from io_name_state import load_journal, tasks, restore_comments, by_guid
            journal = load_journal(request, path)
            if journal.get('after_file_revision') != snapshot(doc)['revision']:
                raise ValueError('在线保存后的文件已经改变，请重新读取。')
            target = copy.deepcopy(doc.obj)
            current_tasks = tasks(target)
            for item in journal['changes']:
                step = by_guid(target).get(item['guid']) if item.get('guid') else current_tasks.get(item['task_id'])
                if step is None or step.get('digital_list') != item['after']:
                    raise ValueError('IO 步骤或备注已经变化，不能撤回。')
                step['digital_list'] = item['before']
            expected = restore_comments(doc.obj, target)
            names = {row['id']: signal.get('comment', '') for _, signal, row in inspect_points(expected)}
            fields = {route: {'comment': names[row['id']]} for route, signal, row in inspect_points(doc.obj)
                      if signal.get('comment', '') != names[row['id']]}
            payload, count = doc.rewrite(lambda value, _: value, text_fields=fields), len(fields)
        else:
            if backup.parent != backup_root or backup.suffix != '.bak':
                raise ValueError('撤回备份位置无效。')
            old = Document(backup)
            if hashlib.sha256(old.raw).hexdigest() != request['backup_revision']:
                raise ValueError('撤回备份已改变。')
            from io_name_state import restore_comments
            expected = restore_comments(doc.obj, old.obj)
            if same_data(expected, old.obj):
                payload, count = old.raw, 1
            else:
                names = {row['id']: signal.get('comment', '') for _, signal, row in inspect_points(expected)}
                fields = {route: {'comment': names[row['id']]} for route, signal, row in inspect_points(doc.obj)
                          if signal.get('comment', '') != names[row['id']]}
                payload, count = doc.rewrite(lambda value, _: value, text_fields=fields), len(fields)
    else:
        payload, expected, count = replace_comments(doc, request)
    if not count:
        return dict(snapshot(doc), changed=0, backup='')

    backup_root = Path(request['backups']).resolve()
    backup = backup_root / (path.stem + '-' + uuid.uuid4().hex + '.viz.bak')
    fd, stage = tempfile.mkstemp(prefix='.gzc-viz-names-', suffix='.tmp', dir=io_path(path.parent))
    try:
        with os.fdopen(fd, 'wb') as stream:
            stream.write(payload)
            stream.flush()
            os.fsync(stream.fileno())
        staged = Document(Path(stage))
        if not same_data(staged.obj, expected) or staged.encoding != doc.encoding or bool(staged.node) != bool(doc.node):
            raise ValueError('写回预检失败，无法确认仅点位备注发生变化。')
        write(backup, doc.raw)
        if read(path) != doc.raw:
            raise ValueError('Viz 工程在写入前已变化，请刷新并重新确认。')
        replace_project_file(path, stage)
        confirmed = Document(path)
        if confirmed.raw != payload:
            raise ValueError('Viz 文件保存后又发生变化，请刷新核对。原文件备份：'+str(backup))
        return dict(snapshot(confirmed), changed=count, backup=str(backup), backup_revision=hashlib.sha256(doc.raw).hexdigest())
    finally:
        if os.path.exists(stage):
            os.unlink(stage)


def main():
    with open(sys.argv[1], encoding='utf-8-sig') as stream:
        request = json.load(stream)
    path = Path(request['project']).resolve(strict=True)
    if path.suffix.lower() not in ('.viz', '.json') or identity(path) != identity(request['project']):
        raise ValueError('请选择实际的 Viz 工作流文件。')
    if path.suffix.lower() == '.json' and not isinstance(Document(path).obj.get('mission'), dict):
        raise ValueError('所选 JSON 不包含 Viz 工作流。')
    if request.get('live_pid'):
        from live_io_names import execute
        result = execute(path, request)
    elif request['action'] == 'read':
        result = snapshot(Document(path))
    elif request['action'] in ('rename', 'batch', 'restore'):
        result = update(path, request)
    else:
        raise ValueError('不支持的 IO 名称操作。')
    print(json.dumps(dict(result, type='result'), ensure_ascii=False))


if __name__ == '__main__':
    try:
        main()
    except Exception as error:
        print(json.dumps(dict(type='error', message=str(error)), ensure_ascii=False))
        sys.exit(1)
