"""Read-only, run-scoped Viz end reports. Never infer execution success from planning."""
import datetime,json,os,re,time,uuid,threading
from collections import deque
from pathlib import Path
from viz_scene_reader import normalized, same_project

ANSI=re.compile(r'\x1b\[[0-9;]*m')
STAMP=re.compile(r'^(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d+)?)')
JOB=re.compile(r'工程运行作业[（(]ID\s*=\s*(\d+)[）)]')

def clean(value,limit=1800):
    value=ANSI.sub('',str(value))
    value=re.sub(r'(?i)((?:password|token|authorization)[\s"\x27:=]+)[^\s,}\]]+',r'\1[redacted]',value)
    return value[:limit]

def epoch(line):
    found=STAMP.match(line)
    if not found:return None
    try:return datetime.datetime.fromisoformat(found[1]).timestamp()
    except ValueError:return None

class LogTail:
    def __init__(self, executable='mmind_viz.exe', label='Viz'):
        self.executable=executable;self.label=label
        self.directory=None;self.path=None;self.position=0;self.partial=b'';self.shared=False;self.note='';self.bind_at=0
    def bind(self,source):
        self.directory=None;self.path=None;self.position=0;self.partial=b'';self.note='';self.bind_at=time.time()
        try:
            import psutil
            p=psutil.Process(source['pid'])
            if p.name().lower()!=self.executable or p.create_time()!=source['created']:raise ValueError(self.label+' 来源已变化')
            directory=Path(p.exe()).parent
            self.shared=sum(1 for x in psutil.process_iter(['name','exe']) if (x.info['name'] or '').lower()==self.executable and x.info['exe'] and normalized(str(Path(x.info['exe']).parent))==normalized(str(directory)))>1
            self.directory=directory/'logs'
            paths=list(self.directory.glob('*.log'))
            if paths:self.path=max(paths,key=lambda x:x.stat().st_mtime);self.position=self.path.stat().st_size
            if self.shared:self.note='多个 '+self.label+' 进程共用日志目录，日志仅作参考。'
        except Exception as e:self.note='本次未接入 '+self.label+' 日志：'+clean(e,180)
    def read(self):
        if not self.directory:return []
        try:
            paths=list(self.directory.glob('*.log'))
            if not paths:return []
            latest=max(paths,key=lambda x:x.stat().st_mtime)
            size=latest.stat().st_size
            if latest!=self.path:self.path=latest;self.position=0;self.partial=b''
            if size<self.position:self.position=0;self.partial=b'';self.note=self.label+' 日志已截断；缺口部分不能用于判断。'
            if size-self.position>262144:
                self.position=size-262144;self.partial=b'';self.note='日志增长较快，本次日志存在读取缺口。'
            with latest.open('rb') as f:f.seek(self.position);raw=f.read(262144);self.position=f.tell()
            chunks=(self.partial+raw).split(b'\n');self.partial=chunks.pop()
            return [(str(latest),clean(x.decode('utf8',errors='replace'),5000)) for x in chunks]
        except OSError as e:self.note=self.label+' 日志暂不可读：'+clean(e,180);return []

def exit_info(result):
    if not isinstance(result,dict):return {}
    value=result.get('exit_info')
    return value if isinstance(value,dict) else {}

class VizEventInbox:
    def __init__(self):self.server=None;self.hub=None;self.name=None;self.rows=deque(maxlen=80);self.lock=threading.Lock();self.source={};self.note=''
    def bind(self,source,shared=False):
        self.close();self.source=dict(source);self.rows.clear();self.note=''
        if shared:self.note='多个Viz共用日志目录，未接收无法唯一归因的全局结束事件。';return
        try:
            from unified_service.caller import HubCaller
            from unified_service.json_service import JsonService,start_server
            owner=self
            class Watcher(JsonService):
                service_type='event'
                def event(self,request,_data):
                    owner.push(request)
            self.server,port=start_server(Watcher(),'127.0.0.1:0');self.hub=HubCaller('127.0.0.1:5308');self.name='gzc_mobile_end_'+str(os.getpid())+'_'+uuid.uuid4().hex[:8]
            self.hub.register_service('event',self.name,port,{'event_names':['viz_exec_changed']},timeout=2)
        except Exception as e:self.note='结束事件暂不可订阅，使用本进程状态、运行返回和日志：'+clean(e,180);self.close()
    def push(self,request):
        if request.get('event_name')!='viz_exec_changed' or request.get('source_app')!='Mech-Viz':return
        project=request.get('project_dir')
        if not isinstance(project,str) or normalized(project)!=normalized(self.source.get('project','')):return
        if request.get('pid') is not None and request['pid']!=self.source['pid']:return
        with self.lock:self.rows.append(dict(request,received_at=time.time()))
    def pop(self):
        with self.lock:rows=list(self.rows);self.rows.clear();return rows
    def close(self):
        if self.server:
            try:self.server.stop(0)
            except Exception:pass
        if self.hub and self.name:
            try:self.hub.unregister_service(self.name,timeout=1)
            except Exception:pass
        self.server=None;self.hub=None;self.name=None

def planning_details(value,path='',depth=0,result=None):
    if result is None:result=[]
    if depth>5 or len(result)>=24:return result
    if isinstance(value,dict):
        for key,child in list(value.items())[:60]:
            lower=key.lower();current=path+'.'+key if path else key
            if any(x in lower for x in ('trajectory','vertices','cloud','waypoint','joint_positions')):continue
            if isinstance(child,(str,int,float,bool)) and any(x in lower for x in ('error','reason','message','msg','task_name','module_name')):result.append(dict(field=current,value=clean(child,800)))
            elif isinstance(child,(dict,list)):planning_details(child,current,depth+1,result)
    elif isinstance(value,list):
        for index,child in enumerate(value[:12]):planning_details(child,path+'['+str(index)+']',depth+1,result)
    return result

class VizEndDiagnostics:
    def __init__(self,report_dir=None,tail=None,inbox=None,subscribe=True):
        self.report_dir=Path(report_dir) if report_dir else None;self.tail=tail or LogTail()
        self.inbox=inbox or VizEventInbox();self.subscribe=subscribe;self.source={};self.active=None;self.last=None;self.recent=deque(maxlen=10)
        self.log_job=None;self.log_rows=deque(maxlen=160);self.last_poll=None;self.last_history_stamp=0
    def bind(self,source):
        self.source=dict(source);self.active=None;self.last=None;self.recent.clear();self.log_job=None;self.log_rows.clear();self.last_poll=None;self.last_history_stamp=0;self.tail.bind(source);self.inbox.close();
        if not self.subscribe:self.inbox.note=''
        elif self.tail.directory is not None:self.inbox.bind(source,self.tail.shared)
        else:self.inbox.note="Viz日志或事件来源未核实，使用已连接进程的运行返回与规划接口。"
    def prime(self,history_loader):
        try:
            for row in history_loader(dict(max_count=1)).get('plan_history',[]):
                tick=row.get('timestamp_us')
                if isinstance(tick,(int,float)) and not isinstance(tick,bool):self.last_history_stamp=max(self.last_history_stamp,tick)
        except Exception:pass
    def begin(self,mode=None,origin='observed',started=None):
        if self.active:return self.active['id']
        self.active=dict(id=uuid.uuid4().hex,source=dict(self.source),started_at=started or time.time(),mode=mode,origin=origin,seen_running=False,stop_requested=False,stopped_at=None,baseline=self.last_history_stamp,reply=None,reply_seen=False,request_error='')
        return self.active['id']
    def stop_requested(self):
        if self.active:self.active['stop_requested']=True
    def request_failed(self,run_id,message):
        if self.active and self.active['id']==run_id:
            self.active.update(reply_seen=True,request_error=clean(message,600))
    def _logs(self):
        completed=None
        for path,line in self.tail.read():
            stamp=epoch(line)
            if stamp is None:continue
            match=JOB.search(line)
            if match and '结束于' not in line and 'QJsonObject(' in line and 'project_dir' in line:
                try:
                    payload=line.split('QJsonObject(',1)[1].rsplit(')',1)[0];project=json.loads(payload).get('project_dir','')
                except (ValueError,IndexError):project=''
                self.log_job=dict(id=match[1],project=project,started_at=stamp,matched=bool(project and self.source.get('project') and same_project(project,self.source['project']) and not self.tail.shared))
                if self.log_job['matched'] and not self.active:
                    if self.last and self.last['started_at']-.5<=stamp<=self.last['ended_at']+1:self.log_job['report_id']=self.last['id']
                    else:self.begin(origin='log',started=stamp)
            job=self.log_job
            if not job or not job['matched']:continue
            self.log_rows.append(dict(time=stamp,line=clean(line),file=path,job_id=job['id']))
            if match and match[1]==job['id'] and '结束于' in line:
                completed=job;completed['ended_at']=stamp;self.log_job=None
                if 'QJsonObject(' in line:
                    try:
                        value=json.loads(line.split('QJsonObject(',1)[1].rsplit(')',1)[0])
                        if exit_info(value):completed['result']=value
                    except (ValueError,IndexError):pass
        return completed
    def observe(self,execution,history_loader,reply=None,reply_seen=False,request_error='',run_id=None,sample_at=0):
        now=time.time();running=execution.get('running')
        ended_job=self._logs()
        events=self.inbox.pop()
        if events and events[-1]["received_at"]>=sample_at:running=events[-1].get("running",running)
        for event in events:
            if event.get('running') is True:
                if not self.active:self.begin(origin='event',started=event['received_at'])
                self.active['seen_running']=True
            elif event.get('running') is False:
                info=exit_info(event);job_id=info.get('job_id')
                if self.last and job_id is not None and self.last.get('exit_info',{}).get('job_id')==job_id:continue
                if not self.active:self.begin(origin='event',started=event['received_at'])
                report=self._report(self.active,event,history_loader,dict(ended_at=event['received_at']))
                self.last=report;self.recent.appendleft(report);self.active=None;self._save(report)
        if ended_job and ended_job.get('report_id') and self.last and ended_job['report_id']==self.last['id']:
            self.last['logs']=[dict(x) for x in self.log_rows if self.last['started_at']-.5<=x['time']<=self.last['ended_at']+1][-24:];self._save(self.last)
        if running is True and not self.active:self.begin(started=self.last_poll or now)
        if self.active and running is True:self.active['seen_running']=True;self.active['stopped_at']=None
        run=self.active
        if run and reply_seen and (not run_id or run_id==run['id']):run['reply']=reply;run['reply_seen']=True;run['request_error']=clean(request_error,600)
        terminal=bool(run and (run['seen_running'] or run['reply_seen'] or ended_job))
        if terminal and running is False:
            if run['stopped_at'] is None:run['stopped_at']=now
            if now-run['stopped_at']>=.65 or run['reply_seen'] or ended_job:
                result=run.get('reply') if run['reply_seen'] else execution
                if not exit_info(result) and ended_job and ended_job.get('result'):
                    result=ended_job['result']
                report=self._report(run,result,history_loader,ended_job)
                self.last=report;self.recent.appendleft(report);self.active=None;self._save(report)
        elif self.last and reply_seen and run_id==self.last['id'] and not self.last.get('exit_info'):
            info=exit_info(reply)
            if info:
                self.last['exit_info']=self._info(info);self._classify(self.last,info);self._save(self.last)
        self.last_poll=now
        return self.snapshot()
    def connection_lost(self,message):
        if self.active:
            r=self.active;report=dict(id=r['id'],source=r['source'],started_at=r['started_at'],ended_at=time.time(),status='connection_lost',title='Viz连接中断',reason='未能确认流程是否结束：'+clean(message,400),step='未确认',step_basis='连接状态',planning=[],logs=[],exit_info={},evidence_notes=[self.tail.note] if self.tail.note else [])
            self.last=report;self.recent.appendleft(report);self.active=None;self._save(report)
        return self.snapshot()
    @staticmethod
    def _info(info):return {k:clean(v,1200) if isinstance(v,str) else v for k,v in info.items() if k in ('error_code','exit_code','module_name','task_name','msg','message','job_id','requestId') and isinstance(v,(str,int,float,bool))}
    def _report(self,run,result,history_loader,ended_job):
        end=ended_job.get('ended_at') if ended_job else time.time();notes=[];planning=[];failure_details=[]
        try:
            data=history_loader(dict(max_count=12));rows=data.get('plan_history')
            if not isinstance(rows,list):raise ValueError('当前接口未提供规划历史列表')
            for row in rows:
                tick=row.get('timestamp_us')
                if isinstance(tick,bool) or not isinstance(tick,(int,float)):continue
                self.last_history_stamp=max(self.last_history_stamp,tick)
                if tick<=run['baseline'] or tick/1e6<run['started_at']-.5 or tick/1e6>end+1:continue
                names=row.get('task_name_list') or []
                planning.append(dict(timestamp_us=tick,tasks=[clean(x,180) for x in names[:20]],is_success=row.get('is_success') if isinstance(row.get('is_success'),bool) else None,plan_consumed_time=row.get('plan_consumed_time')))
            planning.sort(key=lambda x:x['timestamp_us'])
            failed=next((record for record in reversed(planning) if record['is_success'] is False),None)
            if failed:
                try:failure_details=planning_details(history_loader(dict(timestamp_us=failed['timestamp_us'],include_result=True)))
                except Exception as e:notes.append('失败规划详情暂不可读：'+clean(e,160))
        except Exception as e:notes.append('规划历史暂不可读：'+clean(e,200))
        logs=[dict(x) for x in self.log_rows if run['started_at']-.5<=x['time']<=end+1][-24:]
        if self.tail.note:notes.append(self.tail.note)
        if self.inbox.note:notes.append(self.inbox.note)
        info=exit_info(result);step=info.get('module_name') or info.get('task_name');basis='Viz退出信息' if step else '未提供结束步骤'
        if not step:
            for row in reversed(logs):
                line=row['line']
                # Planning, skipped tasks and scene model messages are not executed steps.
                if 'waits for move ID' in line:
                    match=re.search('“([^”]+)”',line)
                    if match:step=match[1];basis='最后日志活动步骤';break
        report=dict(id=run['id'],source=run['source'],mode=run['mode'],origin=run['origin'],started_at=run['started_at'],ended_at=end,elapsed=round(max(0,end-run['started_at']),3),step=clean(step or '未确认',250),step_basis=basis,exit_info=self._info(info),planning=planning,planning_failure=failure_details,logs=logs,evidence_notes=notes,stop_requested=run['stop_requested'],request_error=run.get('request_error',''))
        self._classify(report,info)
        return report
    def _classify(self,report,info):
        code=info.get('exit_code');error=info.get('error_code');detail=info.get('msg') or info.get('message')
        if report.get('stop_requested'):
            report.update(status='stopped',title='已停止',reason='本轮曾从手机发送停止请求，Viz当前已停止。'+(' 退出信息：'+clean(detail or error,350) if detail or error else ''))
        elif isinstance(code,(int,float)) and not isinstance(code,bool) and code!=0:
            report.update(status='error',title='异常结束',reason=clean(detail or error or 'Viz退出码 '+str(code),800))
        elif code==0 and not isinstance(code,bool):
            report.update(status='completed',title='正常完成',reason='Viz返回本轮退出码0。'+(' '+clean(detail,350) if detail else ''))
        else:
            reason='Viz已停止，但未取得足以确认原因的本轮退出信息。'
            if report.get('planning') and report['planning'][-1]['is_success'] is False:reason+=' 最近一条规划记录失败，请查看规划历史及同次日志。'
            if report.get('request_error'):reason+=' 运行请求结果未确认：'+report['request_error']
            errors=[x['line'] for x in report.get('logs',[]) if '[E]' in x['line'] or '[ERROR]' in x['line']]
            if errors:reason+=' 同次日志报错（与停止的因果关系待确认）：'+clean(errors[-1],350)
            report.update(status='unknown',title='结束原因待确认',reason=reason)
        report['revision']=report.get('revision',0)+1
    def _save(self,report):
        if not self.report_dir:return
        try:
            self.report_dir.mkdir(parents=True,exist_ok=True);path=self.report_dir/(report['id']+'.json');temporary=path.with_suffix('.tmp')
            temporary.write_text(json.dumps(report,ensure_ascii=False,indent=2),'utf8');os.replace(temporary,path)
        except OSError as e:report['save_note']='报告保存失败：'+clean(e,180)
    def snapshot(self):
        return dict(last_end=self.last,end_history=[dict(id=r['id'],title=r['title'],status=r['status'],step=r['step'],ended_at=r['ended_at']) for r in self.recent],end_collecting=bool(self.active and self.active['stopped_at']),end_monitor='监测当前Viz；规划历史与日志只读取，不运行或修改工程。')
    def close(self):self.inbox.close()
