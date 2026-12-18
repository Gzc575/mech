"""Read completed Mech-Vision ProcedureOut records only. Never launch a job."""
import json
import math
import os
from pathlib import Path
import re
import sys


def norm(p):
    return os.path.normcase(os.path.normpath(str(p)))


def parse(log, projects):
    paths, results = {}, {}
    job = None
    for raw in log:
        line = re.sub(r'\x1b\[[0-9;]*m', '', raw).strip()
        if 'Project is loaded in ' in line:
            folder = line.split('Project is loaded in ',1)[1].rstrip('.')
            name = Path(folder).name
            paths[name] = norm(folder)
            results.pop(name,None)
            job=None
        start = re.search(r'工程\((.*?)\)开始执行',line)
        if start:
            job = start[1]
            results.pop(job,None)
        if '[E]' in line:
            for name in projects:
                if '['+name+']' in line.replace('[ ','[').replace(' ]',']') or (job==name and ' ] ' not in line):
                    results.pop(name,None)
                    if job==name:
                        job=None
        if '执行结束' in line:
            job=None
        if not job or job not in projects or paths.get(job)!=norm(projects[job][0]):
            continue
        if '输出 (' not in line or 'QJsonObject(' not in line:
            continue
        values, _ = json.JSONDecoder().raw_decode(line.split('QJsonObject(',1)[1])
        if 'poses' not in values:
            continue
        poses=values['poses']
        if not isinstance(poses,list) or len(poses)>5000:
            continue
        if any(not isinstance(p,list) or len(p)!=7 or not all(type(v) in (int,float) and math.isfinite(v) for v in p)
               or abs(sum(v*v for v in p[3:])-1)>0.001 for p in poses):
            continue
        results[job]=dict(name=job, job=projects[job][1], time=line[:23], poses=poses)
        job=None
    return list(results.values())


def main(viz,log):
    viz=Path(viz).resolve(strict=True)
    if viz.is_file():
        viz=viz.parent
    root=viz.parent
    solution=json.loads((root/'.msoln').read_text(encoding='utf-8-sig'))
    if solution['viz_project']!=viz.name:
        raise ValueError('方案与当前 Viz 工程不匹配')
    projects={name:(root/name,index) for name,index in solution['vis_projects'].items()
              if Path(name).name==name and (root/name).is_dir()}
    with Path(log).open('rb') as f:
        if f.seek(0,2)>64*1024*1024:
            raise ValueError('Vision 日志超过 64 MiB，请选择较小的本轮记录')
        f.seek(0)
        rows=parse((line.decode('utf8',errors='replace') for line in f),projects)
    if not rows:
        raise ValueError('没有匹配本方案的 Vision 输出。请检查已加载的工程和输出记录。')
    return dict(type='result',jobs=sorted(rows,key=lambda row:row['job']))



def capture_mode(params):
    if params.get('waitForVisionProjectFinished'):
        return 'finish'
    if params.get('is_eye_in_hand') or params.get('waitForCameraExposureFinished'):
        return 'exposure'
    return 'continue'


def branch_port(node,choice=None):
    if choice is None:
        choice=int(str(node['parameters'].get('exitPortForSimulation','0')).split(' ')[0])
    if type(choice)!=int or choice not in (0,1) or len(node['ports'].get(str(choice),[]))!=1:
        raise ValueError(f"步骤 {node['step']} 缺少明确的消息分支出口")
    return choice


def viz_layout(graph,mode):
    """Match 205 positions by send order, never by task ID or a packet count."""
    if mode not in ('partial','full'):
        raise ValueError('未知 Viz 路径模式')
    nodes={n['step']:n for n in graph['points']}
    branches=[n for n in nodes.values() if n['motion']=='branch_by_msg' and not n['skipped']]
    if len(branches)>1:
        raise ValueError('205 无步骤编号，多个消息分支不能唯一对应')
    branch=branches[0] if branches else None
    if branch and set(branch['ports'])!={'0','1'}:
        raise ValueError('仅支持双出口消息分支')
    plans=[]
    slots={}
    prefix=0
    for port in range(2 if branch else 1):
        pc=graph['entry']
        seen=set()
        sent=[]
        pick=None
        before=True
        while pc is not None and pc not in seen:
            seen.add(pc)
            n=nodes[pc]
            kind=n['motion']
            out=0
            if n['skipped']:
                out=n['parameters'].get('outPortWhenSkip',0)
            elif kind=='branch_by_msg':
                prefix=len(sent)
                before=False
                out=branch_port(n,port)
            elif kind in ('move','relative_move','visual_move'):
                if n.get('send') is True:
                    sent.append(pc)
                    if slots.setdefault(pc,len(sent))!=len(sent):
                        raise ValueError('不同分支的路径点序号冲突')
                elif mode=='full' or kind=='visual_move':
                    raise ValueError(f"步骤 {pc} {n['name']} 未勾选发送路径点")
                if kind=='visual_move':
                    if pick or (branch and before):
                        raise ValueError('单段 205 需唯一的视觉移动')
                    pick=len(sent)
            elif kind=='stop_execution':
                pc=None
                break
            elif kind!='visual_look':
                raise ValueError(f'步骤 {pc} {kind} 不能从 205 推断分支或 IO 状态，请使用 Vision 直取')
            dest=n['ports'].get(str(out),[])
            if len(dest)>1:
                raise ValueError('不支持并行路径')
            pc=dest[0] if dest else None
        if pc is not None and (not branch or pc!=branch['step']):
            raise ValueError('205 循环缺少消息分支边界')
        if not pick or len(sent)>128:
            raise ValueError('每段路径需要一个视觉抓取点且最多 128 点')
        plans.append(dict(sent=sent,pick=pick,count=len(sent),repeat=pc is not None))
    return dict(branch=branch['step'] if branch else None,plans=plans,slots=slots,prefix=prefix)


def read_branch(live):
    if live is None:
        return None
    if not hasattr(live,'route'):
        return getattr(live,'branch',None)
    bits=live.route
    if type(bits)!=int or not 0<=bits<=3:
        raise ValueError('分支输入无效')
    if live.signal=='manual':
        if bits not in (0,1,2):
            raise ValueError('手动分支无效')
        return bits-1 if bits else None
    if live.signal!='io' or live.scheme not in ('pair','trigger'):
        raise ValueError('未知 PLC 信号模式')
    if live.scheme=='pair' and bits==3:
        raise ValueError('PLC 两个出口同时有效，已停止')
    active=bits!=0 if live.scheme=='pair' else bool(bits&1)
    if not active:
        live.latched=False
        return None
    if getattr(live,'latched',False):
        return None
    live.latched=True
    return int(bool(bits&2))


def flow_steps(graph, jobs, mode="strict", live=None):
    """Shared transition interpreter. A snapshot cycle is represented by a back edge."""
    nodes = {n['step']:n for n in graph['points']}
    poses = {j['name']:j['poses'] for j in jobs}
    index = dict.fromkeys(poses, 0)
    counters, seen, pending = {}, {}, set()
    captures=0
    previous=None
    length=0
    if mode not in ('strict','traverse','live'):
        raise ValueError('未知仿真模式')
    def dest(node, port):
        targets = node['ports'].get(str(port), [])
        if len(targets)>1:
            raise ValueError(f"步骤 {node['step']} 有并行连线，无法按串行 RL 展开")
        return targets[0] if targets else None

    def available(service):
        if service not in poses:
            raise ValueError('缺少 Vision 输出，不能视作无料：'+str(service))
        if live is not None:
            if service in pending:
                poses[service]=live.read(service)
                pending.remove(service)
            if poses[service] is None:
                raise ValueError('未触发本轮拍照，不能复用旧点')
        return index[service]<len(poses[service])

    layout=getattr(live,'layout',None)
    planned={}
    first=True
    chosen=None
    pc=graph['entry']
    if layout:
        live.step=pc
        live.kind='viz_path'
        live.start_viz()
    while pc is not None:
        if layout and (pc==layout['branch'] or (first and (layout['prefix'] or not layout['branch']))):
            if chosen is None:
                if layout['branch']:
                    chosen=read_branch(live)
                    while chosen is None:
                        yield dict(id=layout['branch'],kind='waiting',name='等待 PLC 选择分支')
                        chosen=read_branch(live)
                    chosen=branch_port(nodes[layout['branch']],chosen)
                else:
                    chosen=0
                live.step=pc
                live.kind='viz_path'
                planned=live.plan(layout,chosen,first)
                first=False
                seen.clear()
            if not layout['branch']:
                chosen=None
        state=(pc,tuple(index.items()),tuple(sorted(counters.items())),previous)
        if state in seen:
            start,old=seen[state]
            if mode=='strict' and captures>old and previous is not None:
                return start
            raise ValueError(f'步骤 {pc} 循环无进展')
        if len(seen)>=1200:
            raise ValueError('单段流程超过 1200 步，未截断生成')
        seen[state]=(length,captures)
        length+=1
        node=nodes[pc]
        if live is not None:
            live.step=pc
            live.kind=node['motion']
        kind, d, service = node['motion'],node['parameters'],node['service']
        step=dict(id=pc,name=node['name'],kind=kind)
        port=0
        if node['skipped']:
            port=d.get('outPortWhenSkip',0)
            step.update(kind='skip',detail='跳过')
        elif kind=='visual_look' and layout:
            step.update(kind='viz_look',detail='由 Viz 负责拍照，不重复触发 Vision')
        elif kind=='visual_look':
            if mode!='traverse':
                index[service]=0
                captures+=1
            if live is not None:
                option=getattr(live,'options',{}).get(str(pc),{})
                wait=option.get('mode','viz')
                wait=capture_mode(d) if wait=='viz' else wait
                if wait not in ('continue','exposure','finish') or (d.get('is_eye_in_hand') and wait=='continue'):
                    raise ValueError('拍照等待方式不适用于当前相机')
                live.wait_mode=wait
                live.wait_seconds=int(option.get('timeout',getattr(live,'timeout',5)))
                if not 1<=live.wait_seconds<=65535:
                    raise ValueError('拍照等待超时无效')
                live.trigger(service)
                seen.clear()
                pending.add(service)
                poses[service]=None
                if wait=='finish':
                    available(service)
                step['detail']=getattr(live,'capture',f'{service} · 已触发本轮拍照')
            else:
                available(service)
                step['detail']=f'{service} · Vision 快照 {len(poses[service])} 点'
        elif kind=='vision_result_used_up':
            ref=nodes.get(node.get('selected'))
            if not ref or ref['motion']!='visual_move' or ref['service']!=service:
                raise ValueError(f'步骤 {pc} 的视觉移动引用无效')
            if service in pending or service not in poses or poses[service] is None:
                raise ValueError(f'步骤 {pc} 尚未取得抓取批次，不能判定用尽')
            used,total=index[service],len(poses[service])
            port=int(used>=total)
            step.update(used=used,total=total,remaining=max(0,total-used),
                        detail=f"{ref['name']} · {used}/{total} · 剩余 {max(0,total-used)} · "+('用尽' if port else '未用尽')+f' → 出口 {port}')
        elif kind=='check_look':
            if d.get('checkCustomKey') or d.get('labels'):
                raise ValueError('检查条件含自定义字段，无法判断')
            port=int(not available(service))
            step['detail']=service+(' 无料' if port else ' 有料')
        elif kind=='branch_by_msg':
            if live is not None and chosen is None:
                chosen=read_branch(live)
                while chosen is None:
                    yield dict(id=pc,kind='waiting',name='等待 PLC 选择分支')
                    chosen=read_branch(live)
            port=branch_port(node,chosen)
            chosen=None
            step['detail']=f'出口 {port} → 步骤 {dest(node,port)}'
        elif kind=='counter':
            count=counters[pc]=counters.get(pc,0)+1
            port=int(count>d['count'])
            step['detail']=f'计数 {count} / {d["count"]+1}'
        elif kind=='reset_task':
            for key in node['reset']:
                counters.pop(key,None)
            step['detail']='重置 '+','.join(map(str,node['reset']))
            if node.get('outer_reset'):
                step['detail']+=' 外层引用待核对 '+','.join(map(str,node['outer_reset']))
        elif kind in ('set_do','check_di'):
            signals=d.get('digital_list',[])
            if (not signals or d.get('source',0)!=0 or d.get('triggerDelay') or
                any(type(x.get('port'))!=int or not 0<=x['port']<=65535 or type(x.get('value'))!=bool for x in signals)):
                raise ValueError(f'步骤 {pc} 仅支持直接数字信号')
            if kind=='check_di' and (d.get('checkMode')!=1 or len(signals)!=1 or dest(node,1)!=None):
                raise ValueError(f'步骤 {pc} 仅支持单路等待，不能预判 DI 分支')
            step.update(signals=signals,timeout=d.get('timeout',0) if d.get('needTimeout') else 0)
        elif kind=='notify':
            step['detail']='离线通知 '+d['message']
        elif kind=='stop_execution':
            step['detail']=d.get('exitReason','停止')
            yield step
            break
        elif kind in ('move','relative_move','visual_move'):
            if d.get('useGlobalVariable') or d.get('approachEnabled') or d.get('departureEnabled') or any(d.get(k) for k in ('xOffset','yOffset','zOffset')):
                raise ValueError(f'步骤 {pc} 含未支持的附加位移')
            step.update(motion=node['motion_type'],place=d.get('pick_place',0))
            if pc in planned:
                step.update(target=planned[pc],vision=True,tcpResult=True,detail=f'Viz 路径点 · 步骤 {pc}')
            elif kind=='move':
                if node['kind'] not in (1,2):
                    raise ValueError(f'步骤 {pc} 目标类型未支持')
                step.update(target=node['target'],objectTarget=node['kind']==2)
            elif kind=='relative_move' and d['relative_to']==2:
                if d['relativeMoveTFType'] not in (1,3) or d.get('isEnableRotation') or d['pose'][:2]!=[0,0]:
                    raise ValueError(f'步骤 {pc} 仅支持基坐标 Z 偏移或指定高度')
                step.update(z=d['pose'][2],absolute=d['relativeMoveTFType']==3)
            else:
                ref=node
                if kind=='relative_move':
                    ref=nodes.get(dest(node,0))
                    if not ref or ref['motion']!='visual_move' or d['relative_to']!=3 or d['relativeMoveTFType']!=1 or d.get('isEnableRotation') or d['pose'][:2]!=[0,0]:
                        raise ValueError(f'步骤 {pc} 无法确定相对参考点')
                    step['z']=d['pose'][2]
                service=ref['service']
                if layout:
                    if ref['step'] not in planned:
                        raise ValueError('缺少相对移动需要的 Viz 抓取点')
                    step.update(target=planned[ref['step']],vision=True,tcpResult=True,detail='RL 相对 Viz 抓取点')
                elif not available(service):
                    # Do not synthesize a pre-pick waypoint when the next queue is empty.
                    branch=dest(ref,1)
                    yield dict(id=ref['step'],guard_step=node['step'],name=ref['name'],kind='empty',
                                      detail=service+(' 已耗尽，走失败口' if branch else ' 已耗尽，等待下一批'))
                    pc=branch
                    continue
                if not layout:
                    i=index[service]
                    step.update(target=poses[service][i],vision=True,tcpResult=getattr(live,'tcp',live is not None),detail=f'{service} #{i+1}')
                    if kind=='visual_move':
                        index[service]+=1
                        step['detail']+=f' · {i+1}/{len(poses[service])} · 剩余 {len(poses[service])-i-1}'
        else:
            raise ValueError(f'未支持的 Viz 步骤 {pc} {kind}')
        pc=dest(node,port)
        step['port']=port
        if kind in ('move','relative_move','visual_move') and not node['skipped']:
            previous=(pc,tuple(step.get('target',())))
        yield step


def collect_flow(graph,jobs,mode):
    it=flow_steps(graph,jobs,mode)
    rows=[]
    while True:
        try:
            rows.append(next(it))
        except StopIteration as stop:
            return dict(flow=rows,repeat=stop.value if stop.value is not None else -1)


def expand_flow(graph,jobs):
    return collect_flow(graph,jobs,'strict')['flow']


def load_graph(viz):
    sys.path.insert(0,str(Path(__file__).resolve().parent))
    from viz_rokae_rl import inspect, Document, active_scope
    root=Path(viz)
    graph=inspect(root)
    if not graph['visual'] or graph['robot']!='ROKAE_NB80_50_26':
        raise ValueError('当前全流程预览需要 NB80-50/2.6 视觉工程')
    doc=Document(Path(graph['workflow']))
    import hashlib
    if hashlib.sha256(doc.raw).hexdigest()!=graph['digest']:
        raise ValueError('工程已变更，请重新读取')
    mission,outer=active_scope(doc.obj['mission'])
    ids={n['guid']:n['taskID'] for n in mission['tasks']}
    starts=[ids[e['dest_guid']] for e in mission['transitions'] if e['source_guid']==mission['entry']['guid']]
    if len(starts)!=1:
        raise ValueError('入口必须恰有一条连线')
    graph['entry']=starts[0]
    by_id={n['step']:n for n in graph['points']}
    for n in graph['points']:
        if n['motion']=='vision_result_used_up':
            ref=by_id.get(ids.get(n['parameters'].get('selected_task')))
            if not ref or ref['motion']!='visual_move' or ref['skipped']:
                raise ValueError(f"步骤 {n['step']} 未关联有效的视觉移动")
            n['selected']=ref['step']
            n['service']=ref['service']
        if n['motion']=='reset_task':
            n['reset']=[]
            for t in n['parameters']['taskList']:
                guid=t['guid']
                if guid in ids:
                    n['reset'].append(ids[guid])
                elif guid in outer:
                    n.setdefault('outer_reset',[]).append(outer[guid]['taskID'])
                else:
                    raise ValueError(f"步骤 {n['step']} 的重置目标不存在")
    ex=doc.obj.get('executor',{})
    graph['constraints']=[ex.get(k,0) for k in ('shoulder_constraint','elbow_constraint','joint5_constraint')]
    return graph


def workflow(viz,log):
    graph=load_graph(viz)
    try:
        result=main(viz,log)
    except (FileNotFoundError,ValueError) as exc:
        if not isinstance(exc,FileNotFoundError) and '没有匹配本方案' not in str(exc):
            raise
        result=dict(type='result',jobs=[])
    folder=Path(graph.pop('workflow')).parent
    required={n['service'] for n in graph['points'] if n['motion']=='visual_look'}
    external=any(n['motion']=='branch_by_msg' and not n['skipped'] for n in graph['points'])
    if external or required.difference(j['name'] for j in result['jobs']):
        solution=json.loads((folder.parent/'.msoln').read_text('utf-8-sig'))
        if solution['viz_project']!=folder.name:
            raise ValueError('方案与 Viz 工程不匹配')
        jobs=[dict(name=name,job=solution['vis_projects'][name],poses=[],time='无离线快照') for name in sorted(required)]
        return dict(type='result',graph=graph,jobs=jobs,flow=[],repeat=-1,noSnapshot=True,
                    constraints=graph['constraints'],digest=graph['digest'])
    result['graph']=graph
    result['constraints']=graph['constraints']
    result.update(collect_flow(graph,result['jobs'],'strict'),digest=graph['digest'],reachable=len(graph['points']))
    try:
        result['traverse']=collect_flow(graph,result['jobs'],'traverse')
    except ValueError as exc:
        result['traverseError']=str(exc)
    return result


if __name__=='__main__':
    try:
        print(json.dumps(workflow(*sys.argv[1:])))
    except Exception as e:
        print(json.dumps(dict(type='error',message=str(e))))
        sys.exit(1)
