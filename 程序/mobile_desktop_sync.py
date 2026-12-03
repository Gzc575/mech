"""Read the desktop-selected Viz source. Automatic synchronization never executes commands."""
import time


class DesktopVizSync:
    def __init__(self, viz, clock=time.monotonic):
        self.viz, self.clock = viz, clock
        self.identity, self.retry_at = None, 0
        self.result = dict(connected=False, message='等待电脑当前工程')

    def refresh(self, desktop):
        if not desktop.get('desktop_fresh'):
            return dict(self.result, connected=False, running=None, percent=None, message='电脑状态已过期')
        pid, port = int(desktop.get('preferred_viz_pid') or 0), int(desktop.get('preferred_viz_port') or 0)
        project = str(desktop.get('preferred_viz_project') or '')
        identity = (pid, port, project)
        if not (pid or project):
            return dict(connected=False, message='电脑尚未选择 Viz 来源')
        if identity != self.identity:
            self.identity, self.retry_at = identity, 0
            self.result = dict(connected=False, message='正在读取电脑当前 Viz')
        if not self.viz.state.get('connected') or self.result.get('desktop_source') != identity:
            if self.clock() < self.retry_at:
                return self.result
            self.retry_at = self.clock() + 4
            try:
                result = self.viz.command('viz_attach', dict(pid=pid, port=port, project=project))
                self.result = dict(result, desktop_source=identity)
            except Exception as exc:
                self.result = dict(connected=False, message='电脑当前 Viz 暂不可读：' + (str(exc) or type(exc).__name__))
                return self.result
        else:
            self.result = dict(self.viz.poll(), desktop_source=identity)
        return self.result
