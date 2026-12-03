"""Comment-only updates through the installed Viz executor, with verified undo."""
import copy
import hashlib
import json
from pathlib import Path
import uuid

from viz_scene_reader import Reader
from unified_service.json_msg_defs_pb2 import Request
from viz_io_names import inspect_points, snapshot, project_write_lock
from solution_export import Document, write

from viz_name_transport import NameTransport

from io_name_state import SCHEMA, tasks, io_data, revision, load_journal, restore_comments, by_guid


def propagated_comments(actual, before, after, allowed_ports):
    """Accept only this transaction's already-issued shared-port comment updates."""
    if not isinstance(actual, list) or len(actual) != len(before):
        return False
    for value, old, new in zip(actual, before, after):
        if value == old:
            continue
        if old.get('port') not in allowed_ports or value != new:
            return False
    return True


def names_by_port(steps):
    names = {}
    for step in steps:
        for signal in step.get('digital_list', []):
            names.setdefault((step['type'], signal['port']), set()).add(signal.get('comment', ''))
    return names


def result(reader, path, project):
    disk=Document(path)
    try:restore_comments(disk.obj,project);requires_save=False
    except ValueError:requires_save=True
    return dict(path=str(path), revision=revision(project),file_io_revision=revision(disk.obj),
        requires_project_save=requires_save,can_save_project=getattr(reader,'name_protocol','')=='extended-project-api',
        file_revision=snapshot(disk)['revision'],
        rows=[row for _, _, row in inspect_points(project)],
        live_source=dict(pid=reader.pid, created=reader.created, port=reader.port, protocol=getattr(reader,'name_protocol','')))


def execute(path, q):
    reader = Reader()
    try:
        reader.attach(str(path.parent), int(q['live_pid']), minimal=True)
        def raw(function, **params):
            data = reader.stub.call(Request(msg=json.dumps(dict(params, function=function))), timeout=8).msg
            value = json.loads(data) if data else {}
            if isinstance(value, dict) and value.get('error_msg'):
                raise ValueError(value['error_msg'])
            return value
        reader.guard()
        transport = NameTransport(reader, path, raw)
        transport.full_save=bool(q.get('save_current_project'))
        reader.name_protocol = transport.protocol
        before = transport.initial
        if q['action'] == 'read':
            return result(reader, path, before)
        transport.check_write()
        with project_write_lock(path):
            disk = Document(path)
            current = revision(before)
            if q['revision'] != current:
                if q['revision'] != snapshot(disk)['revision'] or io_data(before) != io_data(disk.obj):
                    raise ValueError('Viz 当前工程已有修改，请先读取 Viz，再核对名称。')
            expected = copy.deepcopy(before)
            old = tasks(before)
            new = tasks(expected)
            undo = q['action'] == 'restore'
            if undo:
                if Path(q['backup']).suffix == '.json':
                    journal = load_journal(q, path)
                    for item in journal['changes']:
                        step = by_guid(expected).get(item['guid']) if item.get('guid') else new.get(item['task_id'])
                        if step is None or step.get('digital_list') != item['after']:
                            raise ValueError('步骤备注已被其他操作修改，不能撤回。')
                        step['digital_list'] = item['before']
                else:
                    backup = Path(q['backup']).resolve(strict=True)
                    if backup.parent != Path(q['backups']).resolve() or backup.suffix != '.bak':
                        raise ValueError('撤回备份位置无效。')
                    original = Document(backup)
                    if snapshot(original)['revision'] != q['backup_revision']:
                        raise ValueError('撤回备份已改变。')
                    expected = restore_comments(before, original.obj)
                    new = tasks(expected)
            else:
                names = {}
                for point in q['points']:
                    key = (point['kind'], point['port'])
                    if key in names or key[0] not in ('DO', 'DI'):
                        raise ValueError('无效或重复的点位。')
                    names[key] = point['name'].strip()
                found = set()
                for step in new.values():
                    kind = 'DO' if step['type'] == 'set_do' else 'DI'
                    for signal in step.get('digital_list', []):
                        key = (kind, signal['port'])
                        if key in names:
                            signal['comment'] = names[key]
                            found.add(key)
                if found != set(names):
                    raise ValueError('部分点位已经移除，请重新读取。')
            edited = set()
            for key, step in new.items():
                for a, b in zip(old[key].get('digital_list', []), step.get('digital_list', [])):
                    if a.get('comment', '') != b.get('comment', ''):
                        edited.add((step['type'], a['port']))
            old_names = names_by_port(old.values())
            new_names = names_by_port(new.values())
            conflicts = [('%s%d' % ('DO' if kind == 'set_do' else 'DI', port))
                         for kind, port in sorted(edited)
                         if max(len(old_names[(kind, port)]), len(new_names[(kind, port)])) > 1]
            if conflicts:
                points = '、'.join(conflicts[:8])
                if len(conflicts) > 8:
                    points += '等 %d 个点位' % len(conflicts)
                raise ValueError(points + ' 存在备注冲突，Viz 在线会把同端口备注统一。'
                                 '请关闭该工程后在 GZC ' + ('撤回' if undo else '保存名称') + '，以便逐处恢复。')
            transport.prepare(before, expected, disk)
            changes = [dict(task_id=key, guid=step['guid'], before=old[key].get('digital_list', []),
                            after=step.get('digital_list', []))
                       for key, step in new.items() if step != old[key]]
            if not changes:
                return dict(result(reader, path, before), changed=0, backup='')
            folder = Path(q['backups'])
            folder.mkdir(parents=True, exist_ok=True)
            journal_path = folder / ('live-io-' + uuid.uuid4().hex + '.json')
            journal = dict(schema=SCHEMA, project=str(path), changes=changes,
                           before_revision=current, after_revision=revision(expected),
                           before_file_revision=snapshot(disk)['revision'])
            write(journal_path, json.dumps(journal, ensure_ascii=False, indent=2).encode('utf8'))
            write(journal_path.with_suffix('.viz.bak'), disk.raw)
            issued = {'set_do': set(), 'check_di': set()}
            try:
                for item in changes:
                    reader.guard()
                    transport.check_write()
                    actual = raw('readProperties', task_id=item['task_id'], properties=['digital_list'])
                    kind = new[item['task_id']]['type']
                    if not propagated_comments(actual.get('digital_list'), item['before'], item['after'], issued[kind]):
                        raise ValueError('步骤在写入前已改变。')
                    if actual.get('digital_list') == item['after']:
                        continue
                    # Viz propagates a comment to other steps using the same port.
                    # Record before issuing RPC: even a lost reply may have applied it.
                    issued[kind].update(a['port'] for a, b in zip(item['before'], item['after']) if a != b)
                    raw('setTaskProperties', task_id=item['task_id'], values={'digital_list': item['after']})
                    if raw('readProperties', task_id=item['task_id'], properties=['digital_list']).get('digital_list') != item['after']:
                        raise ValueError('在线备注写入未确认。')
                reader.guard()
                after = transport.project()
                if revision(after) != revision(expected):
                    raise ValueError('Viz 在更新时发生其他修改，请核对工程。')
                transport.persist(before, expected, disk, q['backups'])
                persisted=transport.project()
                if io_data(persisted)!=io_data(after) or not transport.file_matches(before, after):
                    raise ValueError('Viz 的文件保存尚未确认。')
                after=persisted
            except Exception as error:
                rollback = True
                # Shared-port propagation can also touch steps not yet visited.
                for item in reversed(changes):
                    try:
                        reader.guard()
                        actual = raw('readProperties', task_id=item['task_id'], properties=['digital_list']).get('digital_list')
                        kind = new[item['task_id']]['type']
                        if actual == item['before']:
                            continue
                        if propagated_comments(actual, item['before'], item['after'], issued[kind]):
                            raw('setTaskProperties', task_id=item['task_id'], values={'digital_list': item['before']})
                        else:
                            rollback = False
                    except Exception:
                        rollback = False
                try:
                    rollback = rollback and io_data(transport.project()) == io_data(before)
                except Exception:
                    rollback = False
                raise ValueError(str(error) + (' 本轮内存备注已恢复；文件状态请重新读取核对。' if rollback else ' 部分结果未确认，请查看记录。') +
                                 ' 恢复记录：' + str(journal_path)) from error
            journal['after_file_revision'] = snapshot(Document(path))['revision']
            journal['after_revision']=revision(after)
            write(journal_path, json.dumps(journal, ensure_ascii=False, indent=2).encode('utf8'))
            return dict(result(reader, path, after), changed=len(changes), backup=str(journal_path))
    finally:
        reader.close()
