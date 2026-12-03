"""Read tool definitions from the selected Viz. Never selects a Viz tool or writes IO."""
import hashlib,json,math,sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
from viz_scene_reader import Reader,UnsupportedVizFunction,normalized
from scene_viz_object import attach,source,validated
from scene_viz_snapshot import flange_from_geometry
from gzc_correction import matrix,mul,inverse,pose

def digest(value):return hashlib.sha256(json.dumps(value,sort_keys=True,ensure_ascii=True,separators=(',',':')).encode()).hexdigest()
def library(project):
    folder=Path(project)
    for parent in (folder,*list(folder.parents)[:3]):
        candidate=parent/'resource/tool_library'
        if (candidate/'tool_config.json').is_file():return candidate
    return None

def read_library(project):
    root=library(project)
    if root is None:return None,{},{}
    config=json.loads((root/'tool_config.json').read_text('utf-8-sig'))
    affines=json.loads((root/'model_affines.json').read_text('utf-8-sig')) if (root/'model_affines.json').is_file() else {}
    return root,config,affines

def model_path(project,root,tool):
    name=tool.get('ee_model_3d_name') or tool.get('model_name') or ''
    explicit=tool.get('ee_model_3d_path') or tool.get('model_path')
    candidates=[]
    if explicit:
        p=Path(explicit);candidates.extend([p] if p.is_absolute() else [Path(project)/p]+([root/p] if root else []))
    if name:
        p=Path(name)
        if p.is_absolute():candidates.append(p)
        else:
            suffix=p.suffix.lstrip('.').upper()
            if root:candidates.extend([root/'models'/suffix/p,root/'models'/p])
            candidates.extend([Path(project)/'model_library'/suffix/p,Path(project)/'model_library'/p])
    for candidate in candidates:
        if candidate.is_file():return str(candidate.resolve()),name
    return '',name

def catalog(project,live=None):
    root,saved,affines=read_library(project)
    saved_tools=saved.get('end_effectors',[])
    live_tools=(live or {}).get('tools')
    rows=live_tools if isinstance(live_tools,list) and live_tools else saved_tools
    current=(live or {}).get('current_tool_index',saved.get('current_tool_index',-1))
    tools=[]
    for index,row in enumerate(rows):
        if isinstance(row,str):row={'name':row}
        if not isinstance(row,dict):raise ValueError('Viz 工具列表格式不受支持。')
        matches=[s for s in saved_tools if (row.get('guid') and s.get('guid')==row['guid']) or (not row.get('guid') and s.get('name')==row.get('name'))]
        tool=dict(matches[0]) if len(matches)==1 else {}
        tool.update(row)
        path,name=model_path(project,root,tool)
        affine=tool.get('model_affine') or affines.get(name,{})
        translation=affine.get('translation',[0,0,0]);rotation=affine.get('rotation',[1,0,0,0])
        if len(translation)!=3 or len(rotation)!=4:raise ValueError('工具模型安装变换不完整。')
        model_pose=validated(list(translation)+list(rotation))
        scale=affine.get('scale',1)
        scale=list(scale) if isinstance(scale,(list,tuple)) else [scale]*3
        if len(scale)!=3 or any(isinstance(x,bool) or not isinstance(x,(int,float)) or not math.isfinite(x) or x<=0 for x in scale):raise ValueError('工具模型缩放无效。')
        key=tool.get('guid') or 'tool:'+str(index)
        record=dict(key=key,index=index,name=tool.get('name') or '工具 '+str(index),current=index==current,model_name=name,model_file=path,
            available=bool(path),model_in_flange=model_pose,model_scale=scale,tcp_in_flange=tool.get('tcp'),
            definition_source='Viz 工具配置与原始模型库',model_frame='original_model',unit='m')
        record['revision']=digest(record)
        tools.append(record)
    if not tools:raise ValueError('当前工程没有可读取的夹具工具配置。')
    if len({t['key'] for t in tools})!=len(tools):raise ValueError('工具编号重复，无法唯一选择。')
    return dict(tools=tools,current_tool_index=current)

def execute(q,reader=None):
    r=reader or Reader()
    try:
        selected=q.get('source') or {}
        if selected.get('project'):attach(r,selected)
        else:
            if not selected.get('pid'):raise ValueError('请先选择一个已打开工程的 Viz。')
            r.attach('',int(selected['pid']),port=int(selected.get('service_port',0)),minimal=True)
            r.guard()
        try:before=r.call('getRobotConfig')
        except UnsupportedVizFunction as ex:
            if ex.function!='getRobotConfig':raise
            before=None
        data=catalog(r.project,before)
        if q.get('action') not in ('list','select'):raise ValueError('未知夹具读取请求。')
        result=dict(source=source(r),runtime_config_available=before is not None,
            message='' if before is not None else '当前 Viz 未提供实时工具配置接口；列表取自该工程已保存的工具库。',**data)
        if q['action']=='select':
            matches=[t for t in data['tools'] if t['key']==q.get('key')]
            if len(matches)!=1:raise ValueError('所选工具已经变化，请刷新。')
            chosen=matches[0]
            if chosen['revision']!=q.get('revision'):raise ValueError('夹具配置已改变，请刷新后重新选择。')
            if not chosen['available']:raise ValueError('夹具原始模型缺失：'+chosen['model_name'] if chosen['model_name'] else '此工具未配置外形模型：'+chosen['name'])
            geometry=None
            if before is not None:
                try:geometry=r.call('getRobotGeometry')
                except UnsupportedVizFunction as ex:
                    if ex.function!='getRobotGeometry':raise
            base=validated(geometry.get('robot_base_pose')) if geometry else None
            flange=flange_from_geometry(geometry,before) if geometry else None
            model_base=pose(mul(mul(inverse(matrix(base)),matrix(flange)),matrix(chosen['model_in_flange']))) if geometry else None
            result.update(tool=chosen,model_in_base=model_base,robot_base_world=base)
        r.guard()
        if before is not None:
            after=r.call('getRobotConfig')
            if digest(before)!=digest(after):raise ValueError('读取期间 Viz 工具配置改变，请重新读取。')
        elif digest(catalog(r.project))!=digest(data):raise ValueError('读取期间工程工具库改变，请重新读取。')
        return result
    finally:r.close()

if __name__=='__main__':
    try:
        q=json.loads(Path(sys.argv[1]).read_text('utf-8-sig'))
        print(json.dumps(dict(type='done',**execute(q)),ensure_ascii=False),flush=True)
    except Exception as ex:
        print(json.dumps(dict(type='error',message=str(ex)),ensure_ascii=False),flush=True);sys.exit(1)
