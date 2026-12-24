"""Use the existing workstation robot IO router; never modify its map or start motion."""
import json
import sys
import threading
import ipaddress
import re
from pathlib import Path


class WorkstationPanel:
    def __init__(self, caller, name, initial_map):
        self.caller, self.name = caller, name
        self.revision = initial_map['revision']
        self.path = initial_map.get('path', '')
        self.lock = threading.RLock()
        self.route_check = None
        self.mode = '工作站原生 IO：机器人＋PLC（' + name + '）'

    @staticmethod
    def endpoints(numbering):
        explicit=str(numbering.get('hub_address') or '').strip()
        if explicit:
            match=re.fullmatch(r'([A-Za-z0-9_.-]+)(?::([0-9]+))?',explicit)
            if not match or not 1<=int(match.group(2) or 5308)<=65535:
                raise ValueError('工作站服务地址应为主机或 IP:端口，例如 192.168.1.2:5308。')
            return [match.group(1)+':'+str(int(match.group(2) or 5308))]
        path=str(numbering.get('config_path') or '').replace('/','\\')
        result=['127.0.0.1:5308']
        if path.startswith('\\\\'):
            server=path.lstrip('\\').split('\\',1)[0]
            if re.fullmatch(r'[A-Za-z0-9_.-]+',server) and server+':5308' not in result:result.append(server+':5308')
        return result

    @staticmethod
    def bounded_call(caller,function,params,timeout=2):
        # Installed ServiceCaller.call waits without cancelling a timed-out future.
        # Cancel only our read/write request; never retry a write after timeout.
        if not hasattr(caller,'async_call'):return caller.call(function,params,timeout=timeout)
        future=caller.async_call(function,dict(params))
        try:return future.result(timeout).msg
        except Exception:
            future.cancel();raise

    @staticmethod
    def discover(suite, numbering, plc_config=None, strict_plc=False):
        if not numbering.get('robot_ip'):return None
        sys.path.insert(0, str(Path(suite) / 'Communication Component/src'))
        from unified_service.caller import HubCaller, ServiceCaller
        failures=[];fallback=None;fallback_score=-1
        for endpoint in WorkstationPanel.endpoints(numbering):
            try:
                hub=HubCaller(endpoint)
                services=json.loads(WorkstationPanel.bounded_call(hub,'serviceStatuses',{'filter':{'type':'robot'}}).decode()) or []
            except Exception as exc:
                failures.append(endpoint+' '+type(exc).__name__);continue
            matches=[service for service in services if (service.get('other_info') or {}).get('ip')==numbering['robot_ip'] and not any((service.get('other_info') or {}).get(k) for k in ('simulate','from_adapter'))]
            if not matches:continue
            if len(matches)!=1:raise ValueError('工作站 '+endpoint+' 有多个同地址机器人服务，请确认当前设备。')
            service=matches[0];address=str(service['ip']);hub_host=endpoint.rsplit(':',1)[0]
            try:loopback=ipaddress.ip_address(address).is_loopback or ipaddress.ip_address(address).is_unspecified
            except ValueError:loopback=address.lower()=='localhost'
            if loopback and hub_host not in ('127.0.0.1','localhost'):address=hub_host
            caller=ServiceCaller(address=address+':'+str(service['port']))
            try:mapping=json.loads(WorkstationPanel.bounded_call(caller,'getIoMap',{}).decode())
            except Exception as exc:
                failures.append('工作站 '+endpoint+' 无法读取机器人IO映射：'+type(exc).__name__);continue
            config=mapping.get('config') or {}
            if config.get('robot_ip')!=numbering['robot_ip'] or config.get('plc_service')!=numbering['plc_service']:
                raise ValueError('运行中工作站的机器人或 PLC 服务与所选配置不一致。')
            panel=WorkstationPanel(caller,service['name'],mapping)
            panel.endpoint=endpoint;panel.mode+=' · '+endpoint
            try:state=panel.snapshot()
            except Exception as exc:
                failures.append('工作站 '+endpoint+' IO读回失败：'+str(exc)[:180]);continue
            sources=state.get('source_states') or {}
            robot_online=bool((sources.get('robot') or {}).get('online'))
            plc_online=bool((sources.get('plc') or {}).get('plc_connected') and (sources.get('plc') or {}).get('fresh'))
            name_differs=numbering.get('configured_service',numbering['plc_service'])!=numbering['plc_service']
            if name_differs or strict_plc:
                def verify(state_plc, client_hub=hub, service_host=hub_host):
                    return WorkstationPanel.verify_plc_route(
                        client_hub,ServiceCaller,service_host,state_plc,numbering,plc_config,strict_config=strict_plc)
                keys=('virtual','count','source','from')
                for kind in ('di','do'):
                    saved=numbering['segments'][kind]
                    online=state['layout_segments'][kind]
                    if sorted(tuple(row[k] for k in keys) for row in saved)!=sorted(tuple(row[k] for k in keys) for row in online):
                        break
                else:
                    if plc_online and verify(sources.get('plc') or {}):
                        panel.route_check=verify
                if panel.route_check is None:
                    failures.append('工作站 '+endpoint+' 的在线 PLC 或点位映射未与当前方案核对一致')
                    continue
            score=(4 if robot_online else 0)+(1 if plc_online else 0)
            if score>fallback_score:fallback,fallback_score=panel,score
            if robot_online and plc_online:return panel
        if fallback is not None:return fallback
        if numbering.get('hub_address'):raise ConnectionError('指定工作站未找到匹配的机器人 IO 服务：'+str(numbering['hub_address']))
        return None

    @staticmethod
    def verify_plc_route(hub, service_caller, hub_host, source, numbering, expected, strict_config=False):
        """Prove an alias from the router to the registered service and its physical PLC."""
        if not expected or source.get('service')!=numbering.get('plc_service'):
            return False
        route_address=str(source.get('address') or '')
        route_host,sep,route_port=route_address.rpartition(':')
        if not sep or not route_port.isdigit():
            return False

        def host(value):
            return hub_host if value.lower() in ('127.0.0.1','localhost','0.0.0.0','::','[::]') else value.lower()

        try:
            rows=json.loads(WorkstationPanel.bounded_call(hub,'serviceStatuses',{'filter':{'type':'plc'}}).decode()) or []
            matches=[row for row in rows if row.get('name')==source['service']
                     and str(row.get('port'))==route_port and host(str(row.get('ip') or ''))==host(route_host)]
            if len(matches)!=1:
                return False
            plc=service_caller(address=host(route_host)+':'+route_port)
            status=json.loads(WorkstationPanel.bounded_call(plc,'getPlcStatus',{}).decode())
            if strict_config:
                from station_io_config import verify_plc_sample
                verify_plc_sample(status, expected)
                return True
            kind=expected.get('plc_type')
            return (status.get('connected') is True and status.get('plc_type')==kind
                    and status.get('ip')==(expected.get(kind) or {}).get('ip'))
        except Exception:
            return False

    def call(self, function, params):
        raw = self.bounded_call(self.caller,function,params,timeout=2)
        return json.loads(raw.decode()) if raw else None

    def snapshot(self):
        with self.lock:
            meta = self.call('getIoMeta', dict(expand=False, with_values=True))
            if meta['revision'] != self.revision:
                raise ConnectionError('工作站 IO 映射已变更，请重新连接以刷新编号。')
            values = meta.get('values') or {}
            if meta.get('read_error') or any(values.get(k) is None for k in ('di', 'do')):
                raise ConnectionError(meta.get('read_error') or '工作站 IO 没有有效读回。')
            sources = meta.get('sources') or {}
            valid = {}
            for kind in ('di', 'do'):
                valid[kind] = []
                for seg in meta[kind]:
                    src = sources.get(seg['source']) or {}
                    online = src.get('online') if seg['source'] == 'robot' else src.get('plc_connected') and src.get('fresh')
                    if online:
                        valid[kind].extend(range(seg['virtual'], seg['virtual'] + seg['count']))
            return dict(di=int(values['di']), do=int(values['do']),
                        di_length=meta['max_virtual_bits'], do_length=meta['max_virtual_bits'],
                        valid_di_ports=valid['di'], valid_do_ports=valid['do'],
                        layout_segments={k: meta[k] for k in ('di', 'do')},
                        io_revision=self.revision, port_space='workstation', mode=self.mode+' · 机器人'+('在线' if (sources.get('robot') or {}).get('online') else '离线')+' / PLC'+('在线' if (sources.get('plc') or {}).get('plc_connected') and (sources.get('plc') or {}).get('fresh') else '离线'),workstation_hub=getattr(self,'endpoint',''),source_states=sources)

    def numbering(self, state):
        return dict(path=self.path, segments=state['layout_segments'], port_space='workstation',
                    message='实时 IO 沿用工作站原生编号，机器人和 PLC 均由原服务路由。')

    def assert_control_route(self, snapshot=None):
        if self.route_check:
            state = snapshot if snapshot is not None else self.snapshot()
            if not self.route_check((state.get('source_states') or {}).get('plc') or {}):
                raise ConnectionError('工作站 PLC 路由已变更，请重新连接核对。')

    def write(self, port, value):
        with self.lock:
            state = self.snapshot()
            if port not in state['valid_do_ports']:
                raise ValueError('工作站 DO%d 当前没有有效设备读回。' % port)
            self.assert_control_route(state)
            result = self.call('setDigitalOut', dict(port=port, value=bool(value)))
            # Robot's native setDigitalOut returns null after queuing the command.
            # Actual output is always displayed from a subsequent snapshot.
            if result is False or isinstance(result, dict) and result.get('ok') is False:
                raise RuntimeError('工作站拒绝本次 DO 请求。')

    def close(self):
        pass  # The user's existing workstation service is never stopped here.


class WorkstationPlcView:
    """PLC-numbered view over the same native router. No second PLC connection or heartbeat."""
    def __init__(self,panel):self.panel=panel;self.mode=panel.mode
    def snapshot(self):
        state=self.panel.snapshot();result=dict(mode=self.mode,port_space='plc')
        for kind in ('di','do'):
            segments=[row for row in state['layout_segments'][kind] if row['source']=='plc']
            length=max((row['from']+row['count'] for row in segments),default=0)
            bits=0;known=set(state['valid_'+kind+'_ports']);valid=[]
            for row in segments:
                for offset in range(row['count']):
                    actual=row['from']+offset;virtual=row['virtual']+offset
                    if virtual in known:
                        valid.append(actual)
                        if state[kind]>>virtual&1:bits|=1<<actual
            result[kind]=bits;result[kind+'_length']=length;result['valid_'+kind+'_ports']=sorted(set(valid))
        return result
    def write(self,port,value):
        state=self.panel.snapshot()
        matches=[row['virtual']+port-row['from'] for row in state['layout_segments']['do'] if row['source']=='plc' and row['from']<=port<row['from']+row['count']]
        if len(matches)!=1:raise ValueError('PLC DO%d 没有唯一工作站映射。'%port)
        self.panel.write(matches[0],value)
    def close(self):pass
