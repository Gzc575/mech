"""Read declared station files. Does not discover networks, connect devices or write projects."""
import hashlib,json,sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
from scene_project_reader import document,project_file,captures
from station_io_config import existing_plc_config, mapping_candidates, mapping_folder

def fingerprint(path):
    p=Path(path) if path else None
    return hashlib.sha256(p.read_bytes()).hexdigest() if p and p.is_file() else ''

def inspect_station(request):
    root=Path(request.get('solution') or '')
    if root.is_file():root=root.parent
    if not root.is_dir():raise ValueError('方案目录不存在或无法访问，请检查网络连接及当前保存位置：'+str(root))
    manifest=root/'.msoln'
    result=dict(solution=str(root),name=root.name,projects=[],cameras=[],robot={},io={},issues=[],hardware_contacted=False,files_modified=False)
    if not manifest.is_file():raise ValueError('请选择直接包含 .msoln 的方案目录。')
    data=document(manifest)
    for name,index in data.get('vis_projects',{}).items():
        p=project_file(root,name,'.vis');row=dict(name=name,index=index,path=str(p) if p else '',cameras=[],error='')
        try:
            if not p:raise ValueError('工程文件不存在')
            row['cameras']=captures(p)
            result['cameras'].extend(dict(c,project=name,project_path=str(p)) for c in row['cameras'])
        except Exception as ex:row['error']=str(ex);result['issues'].append(name+'：'+str(ex))
        result['projects'].append(row)
    viz_name=data.get('viz_project','');viz=project_file(root,viz_name,'.viz') if viz_name else None
    result['viz_file']=str(viz) if viz else '';result['viz_project']=str(viz.parent) if viz else ''
    if viz:
        try:
            vizdata=document(viz);server=vizdata.get('robot_server',{});robots=vizdata.get('robots',[])
            robot_type=str(robots[0].get('robot_type','')) if len(robots)==1 else ''
            result['robot']=dict(host=server.get('ip',''),robot_type=robot_type,source=str(viz),note='地址来自 Viz 工程；协议和控制柜型号须核对。')
        except Exception as ex:result['issues'].append('Viz配置：'+str(ex))
    path=Path(request['config_path']) if request.get('config_path') else existing_plc_config(root)
    result['config_path']=str(path)
    if path.is_file():
        try:
            config=json.loads(path.read_text('utf-8-sig'));kind=str(config.get('plc_type','')).lower();section=config.get(kind,{})
            result['io']=dict(type=kind,host=section.get('ip','') if isinstance(section,dict) else '',direct_adapter=kind=='ab',source=str(path),fingerprint=fingerprint(path),reason='' if kind=='ab' else '当前直连入口尚未适配该PLC配置，不会按AB地址解释。')
        except Exception as ex:result['issues'].append('PLC配置：'+str(ex))
    else:result['issues'].append('未找到PLC配置：'+str(path))
    maps=[]
    for p in mapping_candidates(mapping_folder(path)):
        try:
            raw=json.loads(p.read_text('utf-8-sig'))
            if isinstance(raw,dict) and raw.get('mode') in ('append','custom','passthrough'):
                maps.append(dict(path=str(p),name=p.stem,robot_ip=raw.get('robot_ip',''),fingerprint=fingerprint(p)))
        except Exception as ex:result['issues'].append('IO映射 '+p.name+'：'+str(ex))
    result['projects'].sort(key=lambda r:r['index'] if isinstance(r['index'],(int,float)) else 99999)
    result['maps']=maps
    return result

if __name__=='__main__':
    try:
        request=json.loads(Path(sys.argv[1]).read_text('utf-8-sig'));print(json.dumps(dict(type='result',inspection=inspect_station(request)),ensure_ascii=True),flush=True)
    except Exception as ex:print(json.dumps(dict(type='error',message=str(ex)),ensure_ascii=True),flush=True);sys.exit(1)
