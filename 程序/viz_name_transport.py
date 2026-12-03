"""Capability-selected IO comment transport for stock and extended Viz builds."""
import copy
from collections import Counter

from solution_export import Document
from io_name_state import tasks, by_guid, restore_comments
from viz_io_names import snapshot, update_locked


def unsupported(error, function):
    return getattr(error, 'function', None) == function or ('No such function: ' + function) in str(error)


def shape(signals):
    return [{k: v for k, v in signal.items() if k != 'comment'} for signal in signals]


class NameTransport:
    def __init__(self, reader, path, raw):
        self.reader, self.path, self.raw = reader, path, raw
        self.legacy = False
        self.full_save = False
        try:
            self.initial = reader.call('getProjectJson')
            if not isinstance(self.initial.get('mission'), dict):
                raise ValueError('Viz 没有返回有效工程，未修改名称。')
        except Exception as error:
            if not unsupported(error, 'getProjectJson'):
                raise
            self.legacy = True
            self.initial = self.project()

    def project(self):
        if not self.legacy:
            return self.reader.call('getProjectJson')
        # Stock Viz exposes task property reads/writes, but not project JSON.
        # The saved workflow supplies identities; every IO property is read live.
        doc = Document(self.path)
        result = copy.deepcopy(doc.obj)
        entries = list(tasks(result).values())
        counts = Counter(step.get('objectName', '') for step in entries)
        used = set()
        for step in entries:
            name = step.get('objectName', '')
            query = dict(task_id=step['taskID'], properties=['objectName', 'taskID', 'digital_list'])
            value = None
            try:
                candidate = self.raw('readProperties', **query)
                if candidate.get('objectName') == name and shape(candidate.get('digital_list', [])) == shape(step.get('digital_list', [])):
                    value = candidate
            except Exception:
                pass
            if value is None:
                if not name or counts[name] != 1:
                    raise ValueError('Viz 的步骤编号已改变，且存在同名 IO 步骤，无法唯一核对。请保存 Viz 当前工程后重新读取；本次未写入。')
                value = self.raw('readProperties', name=name, properties=['objectName', 'taskID', 'digital_list'])
                if value.get('objectName') != name or shape(value.get('digital_list', [])) != shape(step.get('digital_list', [])):
                    raise ValueError('Viz 的 IO 端口或信号值存在未保存修改。请保存当前工程后重新读取；本次未写入。')
            key = value.get('taskID')
            if type(key) is not int or key in used or not isinstance(value.get('digital_list'), list):
                raise ValueError('Viz 返回的 IO 步骤不能唯一识别，本次未写入。')
            used.add(key)
            step['taskID'] = key
            step['digital_list'] = value['digital_list']
        return result

    def check_write(self):
        if not self.legacy:
            if self.reader.call('getExecutionState').get('running') is not False:
                raise ValueError('Viz 流程执行中，请停止流程后保存名称。')
        # Stock transport only replaces comments of verified, unchanged signals.
        # It never invokes execution, IO output or motion operations.

    def prepare(self, before, expected, disk):
        if not self.full_save:
            # A name-only save must not persist unrelated live edits or defaults.
            restore_comments(disk.obj, before)
            restore_comments(before, expected)
        elif self.legacy:raise ValueError('当前 Viz 不支持在线保存 IO 结构，请先在 Viz 保存工程后重新读取；名称草稿保留。')

    def changed_names(self, before, expected):
        names = {}
        old = by_guid(before)
        for key, step in by_guid(expected).items():
            for a, b in zip(old[key].get('digital_list', []), step.get('digital_list', [])):
                if a.get('comment', '') != b.get('comment', ''):
                    point = ('DO' if step['type'] == 'set_do' else 'DI', b['port'])
                    value = b.get('comment', '')
                    if point in names and names[point] != value:
                        raise ValueError('同一端口不能写入两个不同名称。')
                    names[point] = value
        return names

    def persist(self, before, expected, disk, backups):
        if self.full_save:
            self.raw('saveProject')
            return
        # Stock 2.2.2 has no project-save RPC. Update comments in the file only
        # after the same comments are confirmed in the live editor. Do not reload
        # or close Viz, and preserve its unrelated unsaved edits in memory.
        names = self.changed_names(before, expected)
        update_locked(self.path, dict(action='batch', revision=snapshot(disk)['revision'],
            points=[dict(kind=k[0], port=k[1], name=v) for k, v in names.items()], backups=backups))

    def file_matches(self, before, expected):
        from io_name_state import io_data
        from viz_io_names import inspect_points
        disk = Document(self.path)
        if self.full_save:
            return io_data(disk.obj) == io_data(expected)
        names = self.changed_names(before, expected)
        found = set()
        for _, _, row in inspect_points(disk.obj):
            key = (row['kind'], row['port'])
            if key in names:
                if row['name'] != names[key]:
                    return False
                found.add(key)
        return found == set(names)

    @property
    def protocol(self):
        return 'stock-task-properties' if self.legacy else 'extended-project-api'
