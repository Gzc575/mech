"""IO-only revision shared by live and file transports (no installed dependencies)."""
import copy
import hashlib
import json
from pathlib import Path

SCHEMA = 'mech-gzc-live-io-names/v1'

def tasks(project):
    found = {}
    def walk(task):
        if task.get('type') in ('set_do', 'check_di') and task.get('source', 0) == 0:
            key = task.get('taskID')
            if not isinstance(key, int) or key in found:
                raise ValueError('IO 步骤编号缺失或重复，请核对工程。')
            found[key] = task
        for child in task.get('tasks', []):
            walk(child)
    walk(project.get('mission', {}))
    return found

def by_guid(project):
    found = {}
    for step in tasks(project).values():
        key = step.get('guid')
        if not isinstance(key, str) or not key or key in found:
            raise ValueError('IO 步骤标识缺失或重复，请核对工程。')
        found[key] = step
    return found

def io_data(project):
    return {key: value.get('digital_list', []) for key, value in by_guid(project).items()}

def revision(project):
    payload = {key: {field: step.get(field) for field in
        ('guid', 'objectName', 'type', 'source', 'digital_list')} for key, step in by_guid(project).items()}
    return 'live:' + hashlib.sha256(json.dumps(payload, ensure_ascii=False, sort_keys=True,
        separators=(',', ':')).encode('utf8')).hexdigest()

def load_journal(q, path):
    backup = Path(q['backup']).resolve(strict=True)
    if backup.parent != Path(q['backups']).resolve() or backup.suffix != '.json':
        raise ValueError('撤回记录位置无效。')
    journal = json.loads(backup.read_text('utf8'))
    if (journal.get('schema') != SCHEMA or Path(journal['project']).resolve() != path or
        journal['after_revision'] != q['revision']):
        raise ValueError('撤回记录与当前工程不匹配。')
    return journal

def restore_comments(current, original):
    """Restore comments only; refuse any changed signal topology or IO values."""
    target = copy.deepcopy(current)
    old, new = by_guid(original), by_guid(target)
    if set(old) != set(new):
        raise ValueError('IO 步骤已经变化，不能撤回名称。')
    for key, step in new.items():
        before = old[key]
        if any(step.get(field) != before.get(field) for field in ('guid', 'type', 'source')):
            raise ValueError('IO 步骤身份已变化，不能撤回。')
        a, b = step.get('digital_list', []), before.get('digital_list', [])
        strip = lambda signals: [{k: v for k, v in s.items() if k != 'comment'} for s in signals]
        if strip(a) != strip(b):
            raise ValueError('IO 端口或信号值已变化，不能撤回名称。')
        step['digital_list'] = copy.deepcopy(b)
    return target
