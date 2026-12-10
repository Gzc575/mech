"""Export independent native Viz procedure JSON; never write a source project or IO map."""
import importlib.util
import json
from pathlib import Path
import uuid

ZERO = '{00000000-0000-0000-0000-000000000000}'


def load_mapping(suite, config_path, mapping_path=None, *, require_service_match=True):
    config_path = Path(config_path).resolve()
    config = json.loads(config_path.read_text(encoding='utf-8-sig'))
    if config.get('plc_type') not in ('ab', 'siemens'):
        raise ValueError('请使用当前工作站支持的 PLC 配置。')
    from station_io_config import mapping_candidates, mapping_folder
    candidates = mapping_candidates(mapping_folder(config_path))
    if mapping_path:
        selected = Path(mapping_path).resolve()
    elif len(candidates) == 1:
        selected = candidates[0]
    else:
        raise ValueError('未找到唯一的 IO 映射文件，请在 IO 页面选择对应机器人的映射 JSON。')
    location = Path(suite) / 'Communication Component/Robot_Server/src/robot/io/io_map.py'
    spec = importlib.util.spec_from_file_location('installed_io_map_for_export', str(location))
    if spec is None or spec.loader is None: raise ValueError('找不到当前软件的 IO 映射模块。')
    module = importlib.util.module_from_spec(spec); spec.loader.exec_module(module)
    raw = json.loads(selected.read_text(encoding='utf-8-sig'))
    normalized = module.normalize(raw)
    if normalized['mode'] != raw.get('mode'):
        raise ValueError('映射模式无效。')
    errors, _ = module.validate(normalized)
    if errors: raise ValueError('IO 映射无效：' + '; '.join(e['message'] for e in errors))
    expected = config.get('service_name') or 'plc_io'
    if require_service_match and normalized['plc_service'] != expected:
        raise ValueError('IO 映射引用的 PLC 服务与所选 PLC 配置不一致。')
    return dict(path=str(selected), config=normalized, configured_service=expected,
                segments={kind: module.segments_for(normalized, kind) for kind in ('di', 'do')},
                source_root=str(mapping_folder(config_path).parent.parent))


def plc_to_viz(mapping, kind, port):
    matches = []
    for segment in mapping['segments'][kind]:
        if segment['source'] == 'plc' and segment['from'] <= port < segment['from'] + segment['count']:
            matches.append(segment['virtual'] + port - segment['from'])
    if len(matches) != 1:
        raise ValueError('%s%d 在现有映射中没有唯一对应的 Viz 点号。' % (kind.upper(), port))
    return matches[0]


class Builder:
    def __init__(self, mapping, limit=10000):
        self.mapping, self.counter, self.limit = mapping, 0, limit
        self.converted = []

    def node(self, kind, name, x=0, y=0, **fields):
        self.counter += 1
        if self.counter > self.limit: raise ValueError('展开后的组合超过 10000 个步骤，请减少动作块重复次数。')
        return dict(guid='{'+str(uuid.uuid4())+'}', type=kind, objectName=name,
                    taskID=self.counter, scene_pos=[x, y], receiver=1, skipExec=0,
                    outPortWhenSkip=0, waitMovePrecisely=True, **fields)

    def signals(self, step):
        result = []
        for signal in step['signals']:
            virtual = signal['port'] if step.get('port_space')=='workstation' else plc_to_viz(self.mapping, 'do' if step['kind']=='do' else 'di', signal['port'])
            if step.get('port_space')=='workstation':
                hits=[r for r in self.mapping['segments']['do' if step['kind']=='do' else 'di'] if r['virtual']<=virtual<r['virtual']+r['count']]
                if len(hits)!=1:raise ValueError('工作站点号 %d 没有唯一映射，请核对所选连接文件。'%virtual)
            result.append(dict(port=virtual, value=bool(signal['value']),
                               comment=('%s %s%d' % ('工作站' if step.get('port_space')=='workstation' else 'PLC','DO' if step['kind']=='do' else 'DI',signal['port']))))
            item = '%s%d → Viz %d' % (step['kind'].upper(), signal['port'], virtual)
            if item not in self.converted: self.converted.append(item)
        return result

    @staticmethod
    def link(source, dest, port=0):
        return dict(source_guid=source['guid'], dest_guid=dest['guid'], out_port=port)

    def group(self, name, steps):
        group=self.node('procedure',name,checked_outport=True)
        entry=self.node('procedure_entry','');tasks=[];edges=[]
        def place(node,x):
            node['scene_pos']=[x,(len(tasks)+1)*110];tasks.append(node);return node
        def attach(pending,node):
            for previous,port in pending:edges.append(self.link(previous,node,port))
        def append_steps(items,pending,x=0):
            for step in items:
                kind=step['kind']
                if kind=='block':
                    for i in range(step['repeat']):
                        node=place(self.group(step['name']+(' [%d]'%(i+1) if step['repeat']>1 else ''),step['steps']),x)
                        attach(pending,node);pending=[(node,0)]
                    continue
                if kind=='loop':
                    if step['repeat']==0:
                        before=len(tasks);tail=append_steps(step['steps'],pending,x)
                        if len(tasks)==before:raise ValueError('连续循环体不能为空')
                        first=tasks[before]
                        if step['seconds']:
                            pause=place(self.node('wait',step['name']+' 间隔',waitTime=self.milliseconds(step['seconds'])),x)
                            attach(tail,pause);tail=[(pause,0)]
                        attach(tail,first);pending=[]
                    else:
                        for iteration in range(step['repeat']):
                            pending=append_steps(step['steps'],pending,x)
                            if step['seconds'] and iteration+1<step['repeat']:
                                pause=place(self.node('wait',step['name']+' 间隔',waitTime=self.milliseconds(step['seconds'])),x)
                                attach(pending,pause);pending=[(pause,0)]
                    continue
                if kind=='do':
                    node=self.node('set_do',step['name'],source=0,adapterName='',selected_task=ZERO,triggerDelay=0,digital_list=self.signals(step))
                elif kind=='delay':node=self.node('wait',step['name'],waitTime=self.milliseconds(step['seconds']))
                else:
                    node=self.node('check_di',step['name'],source=0,selected_task=ZERO,digital_list=self.signals(step),logicalCondition=1 if step['logic']=='all' else 0,checkMode=0 if kind=='condition' else 1,needTimeout=kind=='di' and bool(step['timeout']),timeout=self.milliseconds(step['timeout']),prePlanOutPort=-1,stepBehaviorDuringSimulation=1,exitPortForSimulation='')
                place(node,x);attach(pending,node)
                if kind in ('di','condition'):
                    successes=1 if step['logic']=='all' else len(step['signals'])
                    passed=[(node,p) for p in range(successes)]
                    if kind=='condition':
                        yes=append_steps(step['on_true'],passed,x-220)
                        no=append_steps(step['on_false'],[(node,successes)],x+220)
                        pending=yes+no
                    else:
                        pending=passed
                        if step['timeout']:
                            if step['on_timeout']:pending+=append_steps(step['on_timeout'],[(node,successes)],x+260)
                            else:
                                stop=place(self.node('stop_execution',step['name']+' 超时停止',reasonCategory=0,exitReason=step['name']+' 等待 DI 超时'),x+260)
                                edges.append(self.link(node,stop,successes))
                else:pending=[(node,0)]
            return pending
        pending=append_steps(steps,[(entry,0)])
        exit_node=place(self.node('procedure_exit','动作完成',exitPort=0),0)
        attach(pending,exit_node)
        group.update(entry=entry,tasks=tasks,transitions=edges)
        return group

    @staticmethod
    def milliseconds(seconds):
        value = round(seconds * 1000)
        if value > 2147483647: raise ValueError('延时或超时时间超过 Viz 支持范围。')
        if seconds > 0 and value == 0: raise ValueError('Viz 的时间精度为毫秒，请将时间设置为至少 0.001 秒。')
        return value


def export_blocks(plan, block_ids, destination, mapping):
    from plc_io_tool import validate_plan
    if not block_ids or len(block_ids)!=len(set(block_ids)):raise ValueError('请选择不同的动作块导出。')
    chosen=dict(plan);chosen['steps']=[dict(kind='block',block_id=key,repeat=1) for key in block_ids]
    compiled=validate_plan(chosen,2147483647,2147483647,{'workstation':dict(di_length=2147483647,do_length=2147483647)})
    root=compiled['steps'];builder=Builder(mapping)
    group=builder.group(root[0]['name'],root[0]['steps']) if len(root)==1 else builder.group('动作块组合',root)
    target=Path(destination).resolve();source_root=Path(mapping['source_root']).resolve()
    if target==source_root or source_root in target.parents:raise ValueError('请保存到原工程以外的位置；本工具不写入原工程。')
    group['template_trTypes']={'zh':group['objectName'],'en':group['objectName']}
    with target.open('x',encoding='utf8') as stream:stream.write(json.dumps(group,ensure_ascii=False,indent=2))
    return dict(path=str(target),tasks=builder.counter,mapping=mapping['path'],ports=builder.converted,offline_policy=mapping['config']['on_plc_offline'],selected_blocks=block_ids)


def export_block(plan, block_id, destination, mapping):
    return export_blocks(plan,[block_id],destination,mapping)
