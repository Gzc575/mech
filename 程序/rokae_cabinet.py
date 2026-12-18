"""Review-only xCore 4 RL source. No network, controller or SDK access."""
import json
import math
from pathlib import Path
import sys
sys.path.insert(0,str(Path(__file__).resolve().parent))
from vision_sim_points import load_graph, capture_mode, branch_port, viz_layout


def num(v):
    if type(v) not in (float,int) or not math.isfinite(v):
        raise ValueError('数值无效')
    return format(v,'.10f').rstrip('0').rstrip('.') or '0'


def compile_flow(graph,jobs,down=True,layout=None):
    nodes={x['step']:x for x in graph['points']}
    services={x['service'] for x in nodes.values() if x['motion']=='visual_look'}
    if not services or not services.issubset(jobs) or len(set(jobs.values()))!=len(jobs):
        raise ValueError('请核对方案的 Vision 工程编号')
    if not all(type(jobs[n]) is int and 1<=jobs[n]<=999 for n in services):
        raise ValueError('Vision 工程编号无效')
    if any(type(i) is not int or i<1 for i in nodes):
        raise ValueError('任务编号必须是正整数')
    def edge(n,i=0):
        ids=n['ports'].get(str(i),[])
        if len(ids)>1 or (ids and ids[0] not in nodes):
            raise ValueError('不支持并行出口或缺失的目标')
        return ids[0] if ids else 0
    def goto(i):
        return 'GOTO S'+str(i)+';' if i else 'GOTO Done;'
    def test(cond,*body):
        return ['IF ('+cond+')',*['    '+line for line in body],'ENDIF']
    def fail(cond):
        return test(cond,'GOTO Failed;')
    def write(p,values):
        if len(values)!=7 or abs(sum(v*v for v in values[3:])-1)>.001:
            raise ValueError('目标位姿无效')
        return [p+'.'+k+'='+num(v*(1000 if i<3 else 1))+';' for i,(k,v) in
                enumerate(zip(('x','y','z','q1','q2','q3','q4'),values))]
    def transfer(target,pose,read=False):
        pairs=[(target+'.'+('trans.' if i<3 else 'rot.')+k,pose+'.'+k)
               for i,k in enumerate(('x','y','z','q1','q2','q3','q4'))]
        return [((b+'='+a) if read else (a+'='+b))+';' for a,b in pairs]
    decl=['VAR jointtarget axes;','VAR jointtarget sol;','VAR robtarget tgt;',
          'VAR pose raw;','VAR pose grip;','VAR pose tcp;','VAR bool holding;',
          'VAR bool expired;','VAR int stepId;','VAR int serial;','VAR int packets;']
    init=['// REVIEW ONLY - unresolved controller bindings. Not an executable release.',
          'RETURN;', 'holding=false;', 'stepId=0;',
          'ConfJ(On);','ConfL(On);','MM_Init_Socket("MM_Socket",10);',
          'MM_Socket_Close();','MM_Socket_Open();',
          'WaitUntil(GzcCellReady==true,GzcTimeout,expired);',*fail('expired==true')]
    for service in sorted(services):
        j=jobs[service]
        decl+=['VAR robtarget buf%d[128];'%j,'VAR int total%d;'%j,'VAR int idx%d;'%j]
        init+=['total%d=0;'%j,'idx%d=1;'%j]
    counters={x['step'] for x in nodes.values() if x['motion']=='counter'}
    for c in sorted(counters):
        decl+=['VAR int cnt%d;'%c]
        init+=['cnt%d=0;'%c]
    warnings=[]
    branches=[n for n in nodes.values() if n['motion']=='branch_by_msg' and not n['skipped']]
    if branches:
        decl+=['VAR int gzcBranch;']
        init+=['gzcBranch=-1;']
    if layout:
        decl+=['VAR robtarget vizBuf[128];','VAR int vizExpected;','VAR int vizPick;',
               'VAR int vizCount;','VAR int vizOffset;','VAR bool vizFirst;','VAR bool vizReady;']
        init+=['vizFirst=true;','vizReady=false;']
    for n in nodes.values():
        if n['motion']=='vision_result_used_up':
            ref=nodes.get(n.get('selected'))
            if not ref or ref['motion']!='visual_move' or ref['service']!=n['service']:
                raise ValueError('用尽判断缺少关联视觉移动')
            if not any(ref['parameters'].get(k) for k in ('reuseVisionResult','shareVisionResult')):
                warnings.append(str(n['step'])+' 关联移动未开启复用或共享')
        if n.get('outer_reset'):
            warnings.append(str(n['step'])+' 重置外层 '+','.join(map(str,n['outer_reset'])))
        if n['motion']=='check_look' and '3' in n['ports']:
            warnings.append(str(n['step'])+' 出口 3 待核对')
    if warnings:
        init[2:2]=['// GZC_OFFLINE_ONLY '+' / '.join(warnings),'RETURN;']
    if layout:
        init+=['axes=CJointT();','MM_Start_Viz(2,axes);',*fail('MM_CMD!=201 || MM_Status!=2103')]
    code=init+[goto(graph['entry'])]
    bindings={'GzcTool','GzcBase','GzcCellReady','GzcTimeout','MM_Socket'}
    if branches:bindings.update(['GzcRouteA','GzcRouteB'])
    def fetch_viz():
        plans=layout['plans']
        steps=[]
        if layout['branch']:
            steps+=['GzcSelectBranch();']+fail('gzcBranch!=0 && gzcBranch!=1')
        steps+=['vizOffset=0;','IF (vizFirst==false)',f"vizOffset={layout['prefix']};",'ENDIF']
        if layout['branch']:
            steps+=[f"MM_Set_Branch({layout['branch']},gzcBranch+1);",*fail('MM_CMD!=203 || MM_Status!=2105')]
        for port,plan in enumerate(plans):
            assignments=[f"vizExpected={plan['count']}-vizOffset;",f"vizPick={plan['pick']}-vizOffset;"]
            steps+=test(f'gzcBranch=={port}',*assignments) if layout['branch'] else assignments
        steps+=['vizCount=0;','MM_Last_Data=0;','WHILE (MM_Last_Data==0)',
                'MM_Get_ViZData(2);',*fail('MM_CMD!=205 || MM_Status!=2100'),
                *fail('MM_Last_Data!=0 && MM_Last_Data!=1'),
                *fail('MM_Pos_Num<1 || MM_Pos_Num>50 || vizCount+MM_Pos_Num>vizExpected'),
                *fail('vizPick>vizCount && MM_VisPosNum!=vizPick-vizCount'),
                'serial=1;','WHILE (serial<=MM_Pos_Num)','MM_Get_Pose(serial);',
                'vizCount=vizCount+1;','vizBuf[vizCount+vizOffset]=MM_Pick_Pos[serial];',
                'serial=serial+1;','ENDWHILE','ENDWHILE',*fail('vizCount!=vizExpected'),
                'vizFirst=false;','vizReady=true;']
        return steps

    for i,n in nodes.items():
        d=n['parameters']
        kind=n['motion']
        allowed={'0','1'}
        if kind=='check_look' and '3' in n['ports'] and n['ports']['3']==n['ports'].get('1'):
            allowed.add('3')
        if kind=='visual_move' and '2' in n['ports'] and n['ports']['2']==n['ports'].get('1'):
            allowed.add('2')
        if any(k not in allowed for k in n['ports']):
            raise ValueError(f'步骤 {i} 含未支持的出口')
        code+=[f'S{i}:;',f'stepId={i};',*fail('GzcCellReady!=true')]
        if n['skipped']:
            code+=[goto(edge(n,d.get('outPortWhenSkip',0)))]
            continue
        j=jobs.get(n['service'])
        if kind in ('visual_look','check_look','visual_move') and n['service'] not in services:
            raise ValueError(f'步骤 {i} 未找到拍照任务')
        if layout and i==graph['entry'] and (layout['prefix'] or not layout['branch']):
            code+=fetch_viz()
        if kind=='visual_look' and layout:
            code+=['// Capture handled by Mech-Viz']
        elif kind=='visual_look':
            code+=['axes=CJointT();','MM_Status=0;',f'MM_Start_Vis({j},0,3,axes);',
                   *fail('MM_Status!=1102'),f'idx{j}=1;',f'total{j}=0;']
        elif kind=='branch_by_msg':
            if layout:
                code+=['IF (vizReady==false)',*fetch_viz(),'ENDIF','vizReady=false;']
            else:
                code+=['GzcSelectBranch();']
            code+=fail('gzcBranch!=0 && gzcBranch!=1')+test('gzcBranch==1',goto(edge(n,1)))
        elif kind=='vision_result_used_up':
            code+=fail(f'pending{j}==true')+test(f'total{j}<idx{j}',goto(edge(n,1)))
        elif kind=='check_look':
            if d.get('checkCustomKey') or d.get('labels'):
                raise ValueError('不支持自定义结果条件')
            code+=['packets=0;','MM_Last_Data=0;','WHILE (MM_Last_Data==0)',
                   'packets=packets+1;',*fail('packets>128'),'MM_Status=0;','MM_Pos_Num=0;',
                   f'MM_Get_VisData({j});',*fail('MM_CMD!=102'),
                   *test('MM_Status==1002',*fail(f'total{j}!=0'),goto(edge(n,1))),
                   *fail('MM_Status!=1100'),*fail('MM_Last_Data!=0 && MM_Last_Data!=1'),
                   *fail('MM_Pos_Num<0 || MM_Pos_Num>50'),*fail(f'total{j}+MM_Pos_Num>128'),
                   *fail('MM_Pos_Num==0 && MM_Last_Data==0'),
                   'serial=1;','WHILE (serial<=MM_Pos_Num)','MM_Get_Pose(serial);',
                   f'total{j}=total{j}+1;',f'buf{j}[total{j}]=MM_Pick_Pos[serial];',
                   'serial=serial+1;','ENDWHILE','ENDWHILE',
                   *test(f'total{j}==0',goto(edge(n,1)))]
        elif kind=='notify':
            bindings.update([f'GzcNotify{i}',f'GzcAck{i}'])
            code+=[*fail(f'GzcAck{i}==true'),f'SetDO(GzcNotify{i},true);',
                   f'WaitUntil(GzcAck{i}==true,GzcTimeout,expired);',f'SetDO(GzcNotify{i},false);',*fail('expired==true')]
        elif kind=='counter':
            limit=d['count']
            if type(limit) is not int or limit<0:raise ValueError('计数无效')
            code+=[f'cnt{i}=cnt{i}+1;',*test(f'cnt{i}>{limit}',goto(edge(n,1)))]
        elif kind=='reset_task':
            for key in n['reset']:
                if key in counters:code+=[f'cnt{key}=0;']
                elif key not in nodes or nodes[key]['motion']!='move':raise ValueError('重置对象不受支持')
        elif kind=='stop_execution':
            code+=['GOTO Done;']
            continue
        elif kind in ('set_do','check_di'):
            signals=d.get('digital_list',[])
            if not signals or d.get('source',0)!=0 or d.get('triggerDelay') or (kind=='check_di' and (len(signals)!=1 or d.get('checkMode')!=1)):
                raise ValueError(f'请核对 IO 步骤 {i}')
            for x in signals:
                if type(x['port']) is not int or x['port']<0 or type(x['value']) is not bool:
                    raise ValueError('信号定义无效')
                signal=('GzcDO' if kind=='set_do' else 'GzcDI')+str(x['port'])
                bindings.add(signal)
                value=str(x['value']).lower()
                if kind=='set_do':code+=[f'SetDO({signal},{value});']
                else:code+=[f'WaitUntil({signal}=={value},GzcTimeout,expired);',*test('expired==true',goto(edge(n,1)) if edge(n,1) else 'GOTO Failed;')]
        elif kind in ('move','relative_move','visual_move'):
            if d.get('useGlobalVariable') or d.get('approachEnabled') or d.get('departureEnabled') or any(d.get(k) for k in ('xOffset','yOffset','zOffset')):
                raise ValueError(f'步骤 {i} 含未支持的附加变换')
            code+=['tgt=CRobT(GzcTool,GzcBase);']
            if layout and i in layout['slots']:
                if kind=='visual_move':
                    code+=fail('holding==true')+write('grip',[0,0,0,0,1,0,0] if down else [0,0,0,1,0,0,0])
                code+=transfer(f"vizBuf[{layout['slots'][i]}]",'tcp',True)
            elif kind=='move':
                if n['kind'] not in (1,2):raise ValueError('仅支持 TCP 和工件目标')
                code+=write('raw',n['target'])
                if n['kind']==2:
                    code+=fail('holding!=true')+['tcp=PoseMult(raw,grip);']
                else:code+=['tcp=raw;']
            elif kind=='relative_move' and d['relative_to']==2:
                if d['relativeMoveTFType'] not in (1,3) or d['pose'][:2]!=[0,0] or d.get('isEnableRotation'):
                    raise ValueError('相对移动需要基座 Z 位移')
                code+=transfer('tgt','tcp',True)
                code+=['tcp.z='+('tcp.z+' if d['relativeMoveTFType']==1 else '')+num(d['pose'][2]*1000)+';']
            else:
                ref=n
                if kind=='relative_move':
                    ref=nodes.get(edge(n))
                    if not ref or ref['motion']!='visual_move' or d['relative_to']!=3 or d['relativeMoveTFType']!=1 or d['pose'][:2]!=[0,0] or d.get('isEnableRotation'):
                        raise ValueError('前置移动参考无效')
                    j=jobs[ref['service']]
                code+=fail('holding==true')
                if layout:
                    code+=transfer(f"vizBuf[{layout['slots'][ref['step']]}]",'raw',True)
                else:
                    code+=test(f'idx{j}>total{j}',goto(edge(ref,1)))
                    code+=transfer(f'buf{j}[idx{j}]','raw',True)
                code+=write('grip',[0,0,0,0,1,0,0] if down else [0,0,0,1,0,0,0])
                code+=['tcp=raw;']  # 102 already returns the tool target. Keep grip for object-relative placement.
                if kind=='relative_move':code+=['tcp.z=tcp.z+'+num(d['pose'][2]*1000)+';']
            bindings.add(f'GzcRef{i}')
            code+=transfer('tgt','tcp')+[f'tgt.conf=GzcRef{i}.conf;','axes=CJointT();','sol=CalcJointT(tgt,GzcTool,GzcBase);']
            # Signed wrist-centre distance, elbow and wrist branches for NB80-50/2.6.
            def branches(q):
                b,c,e=[f'({q}.robax[{k}]*0.0174532925199433)' for k in (2,3,5)]
                return [f'(0.2-1.17*sin({b})+1.216*cos({c}-{b})+0.17*sin({c}-{b}))',
                        f'sin({c}+{num(math.atan2(1.216,.17))})',f'sin({e})']
            for rule,a,b in zip(graph['constraints'],branches('axes'),branches('sol')):
                if rule not in (0,1,2):raise ValueError('约束选项无效')
                if rule:code+=fail(('holding==true && ' if rule==1 else '')+a+'*'+b+'<=0')
            code+=fail('GzcCellReady!=true')
            if n['motion_type']==1:code+=['MoveL(tgt,v50,fine,GzcTool,GzcBase);']
            elif n['motion_type'] in (0,3):code+=['MoveAbsJ(sol,v50,fine,GzcTool,GzcBase);']
            else:raise ValueError('运动方式未支持')
            if kind=='visual_move' or d.get('pick_place')==2:
                grab=kind=='visual_move'
                bindings.update(['GzcGrip','GzcGripped','GzcReleased'])
                code+=['SetDO(GzcGrip,'+('true' if grab else 'false')+');',
                       'WaitUntil('+('GzcGripped==true && GzcReleased==false' if grab else 'GzcReleased==true && GzcGripped==false')+',GzcTimeout,expired);',
                       *fail('expired==true'),'holding='+('true' if grab else 'false')+';']
                if grab and not layout:code+=[f'idx{j}=idx{j}+1;']
        else:
            raise ValueError('不支持的指令 '+kind)
        code+=[goto(edge(n))]
    code+=['Failed:;','Print("GZC fault at ",IntToStr(stepId));','MM_Socket_Close();','RETURN;',
           'Done:;','MM_Socket_Close();','RETURN;']
    text='\n'.join(['GLOBAL PROC GzcCell()']+['    '+x for x in decl+code]+['ENDPROC',''])
    return text,sorted(bindings)


# Match the local 2.2.2 distribution, never the incompatible no-argument interface.
VENDOR_222={
    'Task_List/MM_Module.mod':'29c8491357eebc0afdab708b872205c4b5ac6bd1691d8484ecc7ba6136c17ccf',
    'Points_List/point.json':'0adc9b177e044197fc23b337c344bbc676fd6193bec04d27b3f62faa900f5317',
    'Variables_List/var.json':'77fc141a8d49eeadab026b442689b08dc2fda3e3aa0d68efcdea16e3035377e2'
}


def vendor_222(suite):
    import hashlib,base64
    if not suite or not Path(suite).is_absolute():
        return None
    root=Path(suite)
    for folder in (root,root.parent/'Mech-Vision & Mech-Viz-2.2.2'):
        files={}
        for key,expected in VENDOR_222.items():
            try:
                path=folder/'Communication Component'/'Robot_Interface'/'ROKAE'/key
                if path.stat().st_size>2_000_000:
                    break
                data=path.read_bytes()
            except OSError:
                break
            if hashlib.sha256(data).hexdigest()!=expected:
                break
            files[key]=base64.b64encode(data).decode('ascii')
        else:
            return files
    return None


def export(q):
    graph=q.get('graph')
    if graph is not None:
        registrations={j['name']:j['job'] for j in q['jobs']}
    else:
        root=Path(q['project']).resolve(strict=True)
        if root.is_file():root=root.parent
        solution=json.loads((root.parent/'.msoln').read_text('utf-8-sig'))
        if solution['viz_project']!=root.name:raise ValueError('当前方案与 Viz 不匹配')
        graph=load_graph(root)
        registrations=solution['vis_projects']
    if q.get('digest') and q['digest']!=graph['digest']:raise ValueError('工程已变化，请重新读取场景')
    if 'locks' in q:
        if len(q['locks'])!=3:raise ValueError('关节约束数量无效')
        graph['constraints']=q['locks']
    text,bindings=compile_flow(graph,registrations,q.get('down',True))
    import ipaddress
    host,port,timeout=q.get('endpoint','- 50000 10').split()
    if host!='-':
        address=ipaddress.IPv4Address(host)
        if address.is_loopback or address.is_multicast or address.is_unspecified:
            raise ValueError('IPv4 无效')
    port,timeout=int(port),int(timeout)
    if not 1<=port<=65535 or not 1<=timeout<=65535:raise ValueError('端口或超时无效')
    text=text.replace('MM_Init_Socket("MM_Socket",10);',f'MM_Init_Socket("MM_Socket",{timeout});')
    text=('\n'.join(['// REVIEW ONLY | xCore 4 + Mech-Mind 2.2.2 | NOT COMMISSIONED',
        '// Source: saved Viz graph. Offline text edits and virtual IO are excluded.',
        '// MM_Socket (Variables_List/var.json) '+host+':'+str(port)+' | MTime '+str(timeout),
        '// UNVERIFIED BINDINGS: '+', '.join(bindings),
        '// References are controller-taught robtarget values for each Viz step configuration.',
        '// Base must coincide with robot base. Tool, pose convention, grip polarity and handshake require validation.',
        '// Verify entry conditions, empty tool, recovery, limits, interlocks and all trajectories before commissioning.',
        '// Viz SHA256 '+graph['digest']])+'\n'+text)
    variants={}
    for mode in ('partial','full'):
        try:
            layout=viz_layout(graph,mode)
            source,refs=compile_flow(graph,registrations,q.get('down',True),layout)
            variants[mode]=dict(source=source,plans=layout['plans'],branch=layout['branch'])
        except ValueError as exc:
            variants[mode]=dict(error=str(exc))
    return dict(type='result',source=text,variants=variants,bindings=bindings,digest=graph['digest'],
                vendor=vendor_222(q.get('suite')),
                steps=[dict(id=n['step'],name=n['name'],ports=n['ports'],release=not n['skipped'] and n['motion'] in ('move','relative_move') and n['parameters'].get('pick_place')==2,kind=n['motion'],send=n.get('send'),selected=n.get('selected'),targetType=n.get('kind'),
                            waitMode=capture_mode(n['parameters']),eyeInHand=bool(n['parameters'].get('is_eye_in_hand'))) for n in graph['points']])


if __name__=='__main__':
    try:
        print(json.dumps(export(json.loads(Path(sys.argv[1]).read_text('utf-8-sig')))))
    except Exception as e:
        print(json.dumps(dict(type='error',message=str(e))))
        sys.exit(1)
