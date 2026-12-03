"""Read-only Viz DO extraction and preflight helpers for explicit mapping checks."""
from pathlib import Path
from solution_export import Document


def extract_viz_signal_names(path):
    """Read individual signal comments, never infer a name from a task title."""
    result = []
    def walk(group, names=(), route=()):
        if not isinstance(group, dict): return
        for index, task in enumerate(group.get('tasks') or []):
            if not isinstance(task, dict): continue
            title = str(task.get('objectName') or '未命名步骤')
            current = route + (index,)
            kind = {'set_do': 'DO', 'check_di': 'DI'}.get(task.get('type'))
            if kind and task.get('source', 0) == 0:
                for signal in task.get('digital_list') or []:
                    if not isinstance(signal, dict): continue
                    comment = str(signal.get('comment') or '').strip()
                    port = signal.get('port')
                    if not comment or isinstance(port, bool) or not str(port).isdigit(): continue
                    result.append(dict(kind=kind, port=int(port), name=comment,
                                       step=title, group=' / '.join(names),
                                       route='.'.join(map(str, current)), source_path=str(Path(path).resolve())))
            walk(task, names + (title,), current)
    walk(Document(Path(path)).obj.get('mission', {}))
    return result


def extract_viz_do(path):
    from plc_io_tool import parse_signals, signals_text
    result = []
    def walk(group, names=(), route=()):
        if not isinstance(group, dict): return
        tasks = group.get('tasks') or []
        if not isinstance(tasks, list): return
        for index, task in enumerate(tasks):
            if not isinstance(task, dict): continue
            name = str(task.get('objectName') or '未命名 DO')
            current = route + (index,)
            if task.get('type') == 'set_do':
                error = ''
                try: signals = parse_signals(task.get('digital_list') or [])
                except (ValueError, KeyError, TypeError) as exc: signals = []; error = str(exc)
                if task.get('source', 0) != 0: error = '该步骤使用其他信号来源，不能直接按工作站编号试写。'
                result.append(dict(id=str(task.get('guid') or '.'.join(map(str,current))),
                                   name=name, group=' / '.join(names), route='.'.join(map(str,current)),
                                   signals=signals_text(signals), outputs=signals,
                                   labels='；'.join(str(s.get('comment','')) for s in task.get('digital_list') or []),
                                   skipped=bool(task.get('skipExec', 0)), supported=not bool(error), warning=error,
                                   source_path=str(Path(path).resolve())))
            walk(task, names + (name,), current)
    walk(Document(Path(path)).obj.get('mission', {}))
    return result


def probe_rows(signals, space, state, segments):
    if space not in ('workstation', 'plc'): raise ValueError('请选择工作站编号或 PLC 实际位。')
    rows = []
    for s in signals:
        p = s['port'];source='plc';actual=p;aliases=[];available=False
        if space == 'workstation':
            hits=[seg for seg in segments if seg['virtual']<=p<seg['virtual']+seg['count']]
            if len(hits)==1:
                source=hits[0]['source'];actual=hits[0]['from']+p-hits[0]['virtual'];aliases=[p]
                available=p<state['do_length'] and ('valid_do_ports' not in state or p in state['valid_do_ports'])
            route='工作站 DO%d → %s DO%d' % (p, '机器人' if source=='robot' else 'PLC', actual) if len(hits)==1 else '工作站未提供 DO%d 的映射' % p
        else:
            available=p<state['do_length']
            aliases=[seg['virtual']+p-seg['from'] for seg in segments if seg['source']=='plc' and seg['from']<=p<seg['from']+seg['count']]
            route='PLC DO%d → %s' % (p, ' / '.join('工作站 DO%d'%v for v in aliases) if aliases else '当前工作站未映射')
        rows.append(dict(port=p,value=s['value'],source=source,actual_port=actual,native_ports=aliases,
                         route=route,available=available,actual=int(bool(state['do']>>p&1)) if available else None,
                         sent=False,status='可核对' if available else '无有效映射或设备读回'))
    return rows


def validate_probe_rows(rows):
    if any(not r['available'] for r in rows): raise ValueError('所列点位中有无有效映射或读回的点，本次尚未发送任何输出。')
    targets=[(r['source'],r['actual_port']) for r in rows]
    if len(targets)!=len(set(targets)): raise ValueError('所列编号有多个指向同一实际输出，请先核对别名；本次未发送。')
