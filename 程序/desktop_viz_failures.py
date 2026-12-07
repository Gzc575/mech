"""Read-only desktop failure summaries for the currently attached Viz project."""
from collections import deque
import datetime
import json
from pathlib import Path
import re
import time

from mobile_viz_diagnostics import LogTail, VizEndDiagnostics, clean, epoch, planning_details
from viz_scene_reader import normalized


REQUEST = re.compile(r'''(?i)["']?\brequest[_-]?id["']?\s*[:=]\s*["']?([a-z0-9_-]+)''')
VISION = re.compile(r'vision|视觉|相机', re.I)
SEVERITY_ERROR = re.compile(r'\[(?:E|ERROR|F|FATAL)\]', re.I)
VISION_CODE = re.compile(r'\bCV-E(?!0000\b)\d{4}\b', re.I)


def request_ids(line):
    return {match.lower() for match in REQUEST.findall(line)}


def log_line(row):
    return row['line'] + '\n  ' + row['file']


def plan_reason(details):
    for row in details:
        key = row['field'].rsplit('.', 1)[-1].lower()
        value = row['value'].strip()
        if key in ('reason', 'message', 'msg', 'error_message', 'failure_reason', 'error_msg') and value and value.lower() not in ('0', 'false', 'none', 'success'):
            return value
    for row in details:
        if row['field'].lower().endswith(('error_code', 'errorcode')) and row['value'] not in ('', '0'):
            return '错误码 ' + row['value']
    return ''


class DesktopVizFailures:
    def __init__(self, reader):
        self.reader = reader
        self.runs = VizEndDiagnostics(subscribe=False)
        self.vision = LogTail('mmind_vision.exe', 'Vision')
        self.vision_rows = deque(maxlen=180)
        self.vision_pid = None
        self.last_vision_check = 0.0
        self.last_report = None
        self.last_plan = 0
        self.pending = {}
        self.ready = False

    def history(self, params):
        return self.reader.call('getPlanHistory', params, timeout=1.5)

    def _read_vision(self, now):
        if now - self.last_vision_check > 5:
            self.last_vision_check = now
            self._select_vision()
        for file, line in self.vision.read():
            stamp = epoch(line)
            if stamp is not None and (SEVERITY_ERROR.search(line) or VISION_CODE.search(line)):
                self.vision_rows.append(dict(time=stamp, line=line, file=file))

    def _select_vision(self):
        import psutil
        directory = self.runs.tail.directory
        candidates = []
        if directory:
            expected = normalized(str(directory.parent.parent / 'Mech-Vision'))
            for p in psutil.process_iter(['pid', 'name', 'exe', 'create_time']):
                info = p.info
                if (info['name'] or '').lower() == 'mmind_vision.exe' and info['exe'] and normalized(str(Path(info['exe']).parent)) == expected:
                    candidates.append(info)
        identity = (candidates[0]['pid'], candidates[0]['create_time']) if len(candidates) == 1 else None
        if identity != self.vision_pid:
            self.vision_rows.clear()
            self.vision_pid = identity
            self.vision = LogTail('mmind_vision.exe', 'Vision')
            if identity:
                self.vision.bind(dict(pid=identity[0], created=identity[1]))
        if not identity:
            self.vision.note = '没有唯一匹配的 Vision 日志进程。'

    def _run_issue(self, report):
        plan = next((p for p in reversed(report.get('planning', [])) if p['is_success'] is False), None)
        logs = report.get('logs', [])
        viz_errors = [row for row in logs if SEVERITY_ERROR.search(row['line'])]
        exit_data = report.get('exit_info', {})
        request = str(exit_data.get('requestId') or '').lower()
        if not request:
            observed = {key for row in logs if VISION.search(row['line']) for key in request_ids(row['line'])}
            request = next(iter(observed)) if len(observed) == 1 else ''
        window = [row for row in self.vision_rows if report['started_at'] <= row['time'] <= report['ended_at'] + 1]
        matched = [row for row in window if request and not self.vision.shared and request in request_ids(row['line'])]
        if report['status'] != 'error' and not plan and not matched and (not viz_errors or report['status'] != 'unknown'):
            return None
        reason = report['reason']
        fields = report.get('planning_failure', [])
        if plan and report['status'] != 'error':
            reason = plan_reason(fields) or 'Viz 记录了规划失败，未返回具体原因。'
        elif report['status'] == 'unknown' and viz_errors:
            reason = '结束原因待确认。Viz 同轮日志报错 · ' + clean(viz_errors[-1]['line'], 230)
        if matched and (VISION.search(reason) or report['status'] != 'error' and not plan):
            reason = 'Vision · ' + clean(matched[-1]['line'].split(']', 1)[-1].strip(), 240)
        step = report.get('step')
        if step in (None, '', '未确认') and plan:
            step = ' / '.join(plan['tasks'])
        heading = '运行失败' if report['status'] == 'error' else '规划失败' if plan else '运行报错'
        if report['status'] == 'completed':
            heading += '（本轮最终完成）'
        elif report['status'] == 'stopped':
            heading += '（本轮已停止）'
        parts = []
        if exit_data:
            parts.append('Viz 退出信息\n' + json.dumps(exit_data, ensure_ascii=False))
        if plan:
            parts.append('Viz 规划历史\n' + ' / '.join(plan['tasks']) + '\n' + '\n'.join(row['field']+' = '+row['value'] for row in fields))
        if viz_errors:
            parts.append('Viz 同轮日志\n' + '\n'.join(log_line(row) for row in viz_errors[-4:]))
        if matched:
            parts.append('Vision 同请求日志\n' + '\n'.join(log_line(row) for row in matched[-3:]))
        elif window:
            parts.append('Vision 同时间报错（未确认同一请求）\n' + '\n'.join(log_line(row) for row in window[-3:]))
        notes = report.get('evidence_notes', []) + ([self.vision.note] if self.vision.note else [])
        if notes:
            parts.append('\n'.join(notes))
        return self._issue(report['id'], report['ended_at'], heading, step, reason, parts)

    def _issue(self, key, timestamp, heading, step, reason, parts):
        return dict(key=key, time=datetime.datetime.fromtimestamp(timestamp).astimezone().isoformat(),
                    title=clean(' · '.join(filter(None, (heading, step, reason))), 280),
                    detail=reason + '\n\n' + '\n\n'.join(parts), project=clean(self.reader.project, 800))

    def poll(self):
        self.reader.guard()
        if not self.ready:
            self.runs.bind(dict(pid=self.reader.pid, created=self.reader.created, project=self.reader.project))
        now = time.time()
        self._read_vision(now)
        execution = self.reader.call('getExecutionState', timeout=1.5)
        history_status = ''
        try:
            recent = self.history(dict(max_count=12 if self.ready else 50))
            if not isinstance(recent.get('plan_history'), list):
                raise ValueError('接口未返回规划记录')
        except Exception as error:
            recent = {'plan_history': []}
            history_status = '规划历史暂不可读 · ' + clean(error, 140)
        self.reader.guard()
        rows = sorted((row for row in recent['plan_history'] if isinstance(row, dict) and isinstance(row.get('timestamp_us'), int)
                       and 946684800000000 < row['timestamp_us'] <= (now + 10) * 1000000), key=lambda row: row['timestamp_us'])
        if not self.ready:
            failures = [row for row in rows if row.get('is_success') is False]
            if failures:
                self.pending[failures[-1]['timestamp_us']] = failures[-1]
            self.last_plan = max((row['timestamp_us'] for row in rows), default=0)
            self.runs.last_history_stamp = self.last_plan
        else:
            for row in rows:
                if row['timestamp_us'] > self.last_plan and row.get('is_success') is False:
                    self.pending[row['timestamp_us']] = row
            self.last_plan = max([self.last_plan] + [row['timestamp_us'] for row in rows])
        self.ready = True
        # Reuse the list already fetched this cycle; only fetch details for failed plans.
        report = self.runs.observe(execution, lambda args: recent if 'max_count' in args else self.history(args),
                                   sample_at=now)['last_end']
        issues = []
        if report and report['id'] != self.last_report:
            self.last_report = report['id']
            for plan in report.get('planning', []):
                self.pending.pop(plan['timestamp_us'], None)
            issue = self._run_issue(report)
            if issue:
                issues.append(issue)
        pending = sorted(self.pending.items())[-4:] if self.runs.active is None else []
        for stamp, row in pending:
            fields = []
            try:
                fields = planning_details(self.history(dict(timestamp_us=stamp, include_result=True)))
            except Exception as error:
                fields = [dict(field='读取详情', value=clean(error, 180))]
            names = ' / '.join(clean(task, 120) for task in (row.get('task_name_list') or [])[:12])
            reason = plan_reason(fields) or 'Viz 记录了规划失败，未返回具体原因。'
            key = 'plan:' + normalized(self.reader.project) + ':' + str(stamp)
            issues.append(self._issue(key, stamp / 1e6, '规划失败', names, reason,
                                     ['Viz 规划历史\n' + '\n'.join(field['field']+' = '+field['value'] for field in fields)]))
        if pending:
            self.pending.clear()
        self.reader.guard()
        return dict(issues=issues, message=history_status or self.runs.tail.note or self.vision.note)

    def close(self):
        self.runs.close()
