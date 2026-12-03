"""Selected Vision projects and date-scoped replay data; source remains read-only."""
import ast,copy,json,re,struct,sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
from solution_export import (Exporter,Document,CBOR,cbor_head,normal,inside,exists,isdir,
                             files_under,read,write,identity,relative,CONFIG,ASSETS)

def encode(value):
 if value is None:return b'\xf6'
 if isinstance(value,bool):return b'\xf5' if value else b'\xf4'
 if isinstance(value,int):return cbor_head(0,value) if value>=0 else cbor_head(1,-1-value)
 if isinstance(value,float):return b'\xfb'+struct.pack('>d',value)
 if isinstance(value,str):
  raw=value.encode('utf8');return cbor_head(3,len(raw))+raw
 if isinstance(value,list):return cbor_head(4,len(value))+b''.join(map(encode,value))
 if isinstance(value,dict):return cbor_head(5,len(value))+b''.join(encode(k)+encode(v) for k,v in value.items())
 raise ValueError('不支持修改此配置类型。')

def patched_document(doc,updates):
 """Patch exact fields, retaining all other CBOR nodes including native tags."""
 result=copy.copy(doc);result.obj=copy.deepcopy(doc.obj)
 for route,value in updates.items():
  owner=result.obj
  for key in route[:-1]:owner=owner[int(key)] if isinstance(owner,list) else owner[key]
  key=int(route[-1]) if isinstance(owner,list) else route[-1];owner[key]=value
 if doc.node is None:
  result.text=json.dumps(result.obj,ensure_ascii=False,indent=2);result.raw=result.text.encode(doc.encoding)
 else:
  def visit(node,route=()):
   if route in updates:return encode(updates[route])
   if not any(key[:len(route)]==route for key in updates):return node.raw
   chunks=[]
   if node.major==5:
    for i in range(0,len(node.children),2):
     k,v=node.children[i:i+2];chunks.extend([k.raw,visit(v,route+(str(k.plain()),))])
   elif node.major in (4,6):
    for i,child in enumerate(node.children):chunks.append(visit(child,route+(() if node.major==6 else (str(i),))))
   else:return node.raw
   return node.prefix+b''.join(chunks)+(b'\xff' if node.indefinite else b'')
  result.raw=visit(doc.node);parser=CBOR(result.raw);result.node=parser.parse()
  if parser.pos!=len(result.raw):raise ValueError('虚拟配置修改后 CBOR 检查失败。')
 return result

def acquisition_steps(obj,route=()):
 if isinstance(obj,dict):
  if isinstance(obj.get('MechEye'),dict):yield route,obj,obj['MechEye']
  for key,value in obj.items():
   if key!='MechEye':yield from acquisition_steps(value,route+(str(key),))
 elif isinstance(obj,list):
  for i,value in enumerate(obj):yield from acquisition_steps(value,route+(str(i),))

def main_file(root,name):
 folder=root/name;exact=folder/(folder.name+'.vis')
 if exists(exact):return exact
 choices=[p for p in folder.glob('*.vis')] if isdir(folder) else []
 if len(choices)==1:return choices[0]
 raise ValueError('无法确定工程主文件：'+name)

def directory_stats(folder):
 stat=folder.lstat()
 if folder.is_symlink() or getattr(stat,'st_file_attributes',0)&0x400:raise ValueError('data 日期是链接，未跟随：'+str(folder))
 paths=list(files_under(folder,prune=False));return len(paths),sum(p.stat().st_size for p in paths)

def catalog(source,require_capture=True):
 root=normal(source);manifest=Document(root/'.msoln').obj;rows=[]
 for name,index in manifest.get('vis_projects',{}).items():
  folder=normal(root/name)
  if not inside(folder,root) or folder==root:raise ValueError('工程目录不在方案内：'+name)
  row=dict(name=name,index=index,dates=[],error='')
  try:
   if folder.is_symlink() or getattr(folder.lstat(),'st_file_attributes',0)&0x400:raise ValueError('工程目录是链接，未跟随。')
   steps=list(acquisition_steps(Document(main_file(root,name)).obj)) if require_capture else [];row['capture_steps']=len(steps)
   data=folder/'data'
   if isdir(data):
    if data.is_symlink() or getattr(data.lstat(),'st_file_attributes',0)&0x400:raise ValueError('data 目录是链接，未跟随。')
    for date in sorted(data.iterdir(),key=lambda p:p.name,reverse=True):
     if date.is_dir() and re.fullmatch(r'\d{4}[-_.]?\d{2}[-_.]?\d{2}',date.name):
      count,size=directory_stats(date);row['dates'].append(dict(name=date.name,files=count,bytes=size))
   if require_capture and not steps:row['error']='没有可识别的 Mech-Eye 采集步骤，不能自动切换虚拟模式。'
  except (ValueError,OSError,UnicodeError) as e:row['error']=str(e)
  rows.append(row)
 rows.sort(key=lambda r:r['index'] if isinstance(r['index'],(int,float)) else 99999)
 return dict(type='projects',source=str(root),projects=rows)

class VirtualProjectExporter(Exporter):
 def __init__(self,source,selected_projects=None,**kwargs):
  super().__init__(source,**kwargs)
  if self.raw_snapshot:raise ValueError('指定工程需要可解析的 .msoln 方案清单。')
  self.selections=[];seen=set();self.virtual_changes=[];self.raw_data=set();self.frame_rules={};self.frame_omissions=set()
  for row in selected_projects or []:
   name=str(row.get('name',''))
   if name in seen or name not in self.manifest.get('vis_projects',{}):raise ValueError('工程选择重复或不属于此方案：'+name)
   folder=normal(self.source/name)
   if not inside(folder,self.source) or folder==self.source:raise ValueError('工程目录不在方案内。')
   dates=list(dict.fromkeys(str(d) for d in row.get('dates',[])));default=str(row.get('default_date',''))
   if not dates or default not in dates:raise ValueError('请为 '+name+' 选择数据日期和默认回放日期。')
   for date in dates:
    path=normal(folder/'data'/date)
    if not re.fullmatch(r'\d{4}[-_.]?\d{2}[-_.]?\d{2}',date) or not inside(path,folder/'data') or not isdir(path):raise ValueError('数据日期目录不存在或无效：'+name+' / '+date)
   frames=row.get('frames',{})
   if not isinstance(frames,dict) or any(date not in dates for date in frames):raise ValueError('帧选择必须对应所选日期。')
   from virtual_frames import policy
   for date,keys in frames.items():self.frame_rules[identity(folder/'data'/date)]=policy(self.source,name,date,keys)
   self.selections.append(dict(name=name,dates=dates,default_date=default,frames=frames));seen.add(name)
  if not self.selections:raise ValueError('请至少勾选一个 Vision 工程及其数据日期。')
  self.projects=[self.source/row['name'] for row in self.selections]
  self.problems=[p for p in self.problems if p.get('file')!='.msoln']

 def add(self,path,reason='',active=False):
  path=normal(path)
  for rule in getattr(self,'frame_rules',{}).values():
   root=rule['root']
   if not inside(path,root):continue
   if isdir(path):
    self.new_dirs.add(self.target(path))
    for relative in sorted(rule['allowed']):
     source=root/relative
     if inside(source,path):self.add(source,reason,active)
    return self.target(path)
   if path.relative_to(root).as_posix() not in rule['allowed']:
    self.frame_omissions.add(str(path));return None
  return super().add(path,reason,active)

 def frame_excluded(self,path):
  path=normal(path)
  return any(inside(path,rule['root']) and not isdir(path) and path.relative_to(rule['root']).as_posix() not in rule['allowed'] for rule in self.frame_rules.values())

 def path_string(self,value,route,file):
  result=super().path_string(value,route,file)
  if self.frame_rules and value and len(value)<8192 and '\n' not in value and not value.lstrip().startswith(('{','[')):
   candidates,_=self.candidates(value,file,route[-1].lower() if route else '')
   if any(exists(path) and self.frame_excluded(path) for path in candidates):
    self.problem(relative(file,self.source),value,'工程直接引用的文件未包含在所选帧中。','missing_dependency')
  return result

 def implicit_reference(self,path,file,field,value,reason):
  if self.frame_rules and self.frame_excluded(path):self.problem(relative(file,self.source),value,'脚本或配置直接引用的文件未包含在所选帧中。','missing_dependency')
  return super().implicit_reference(path,file,field,value,reason)

 def baseline(self):
  self.inventory=[p for p in files_under(self.source) if self.runtime_candidate(p)]
  # Shared registration is pulled only when a selected project references it.
  # Full workstation station.json / Viz / IO config must not seed unrelated projects.
  for p in self.inventory:
   if p.parent.parent==self.source/'resource/workobject_library' and p.name=='config.json':
    try:
     obj=Document(p).obj
     for value in (p.parent.name,obj.get('name',''),obj.get('guid','')):
      if value:self.library_index.setdefault(str(value).strip('{}').casefold(),[]).append(p)
    except (ValueError,UnicodeError,TypeError):pass
  self.add(self.source/'.msoln','所选 Vision 工程的方案入口')
  if exists(self.source/'global_variables.json'):self.add(self.source/'global_variables.json','所选工程共享变量')
  for row in self.selections:
   project=self.source/row['name'];self.add(main_file(self.source,row['name']),'指定 Vision 工程')
   self.add_settings(project/'config','工程运行配置和脚本')
   recipe=project/'parameter_recipe_config.json'
   if exists(recipe):
    self.recipe_files.add(identity(recipe));self.add(recipe,'工程全部参数配方（保留原编号与当前选择）')
   for date in row['dates']:
    folder=project/'data'/date;self.new_dirs.add(self.target(folder))
    for path in files_under(folder,prune=False):
     self.add(path,'所选虚拟数据日期：'+date);self.raw_data.add(identity(path))

 def prepare(self,path,doc):
  if path==self.source/'.msoln':
   updates={('vis_projects',):{r['name']:self.manifest['vis_projects'][r['name']] for r in self.selections}}
   if 'viz_project' in doc.obj:updates[('viz_project',)]=''
   # Opening this offline copy must not auto-open a communication interface.
   interface=doc.obj.get('comm_setting',{}).get('interface',{})
   if 'auto_open' in interface:updates[('comm_setting','interface','auto_open')]=False
   return patched_document(doc,updates)
  project=self.project(path);selection=next((r for r in self.selections if project==self.source/r['name']),None)
  if path.suffix.lower()!='.vis' or selection is None:return doc
  updates={};captures=list(acquisition_steps(doc.obj))
  if not captures and path==main_file(self.source,selection['name']):self.problem(relative(path,self.source),'','没有可识别的 Mech-Eye 采集步骤，未切换虚拟模式。')
  for route,step,eye in captures:
   if 'virtualMode' not in eye or 'dataPath' not in eye:
    self.problem(relative(path,self.source),'','采集配置缺少虚拟模式字段，未猜测添加未知字段。');continue
   base=project/'data'/selection['default_date'];serial=str(eye.get('cameraId',''));fields=route+('MechEye',)
   updates[fields+('virtualMode',)]=True;updates[fields+('dataPath',)]='data/'+selection['default_date']
   kinds=[]
   if eye.get('dataTypes',7)&1:kinds.append(('depth','depth_image_'))
   if eye.get('dataTypes',7)&2:kinds.append(('color','rgb_image_'))
   if not kinds:kinds=[('depth','depth_image_'),('color','rgb_image_')]
   frame_sets=[]
   for kind,prefix in kinds:
    folder=base/(serial+'-'+kind)
    frames={p.stem[len(prefix):] for p in folder.iterdir() if p.is_file() and p.stem.startswith(prefix)} if isdir(folder) else set()
    frame_sets.append(frames)
   frames=sorted(set.intersection(*frame_sets)) if frame_sets else []
   chosen=selection.get('frames',{}).get(selection['default_date'])
   if chosen is not None:frames=[stamp for stamp in frames if serial+'|'+stamp in chosen]
   if not frames:self.problem(relative(path,self.source),relative(base,self.source),'默认日期缺少相机 '+serial+' 的配套深度/彩色帧，不能确认可回放。','missing_dependency')
   elif 'currentFrameName' in eye:updates[fields+('currentFrameName',)]=frames[0]
   groups=[p for p in base.iterdir() if p.is_dir() and p.name.startswith(serial+'-') and exists(p/'extri_param.json')]
   if len(groups)==1:updates[fields+('virtualCalibGroupName',)]=groups[0].name
   elif eye.get('useCalib',False):self.problem(relative(path,self.source),relative(base,self.source),'默认日期的相机标定结果缺失或有多个，需在导出副本中核对。','missing_dependency')
   self.virtual_changes.append(dict(project=project.name,step=step.get('objectName',''),data_path='data/'+selection['default_date'],first_frame=frames[0] if frames else '',calibration_group=groups[0].name if len(groups)==1 else '',virtualMode=True))
  return patched_document(doc,updates) if updates else doc

 def process_queue(self):
  while self.queue:
   path=self.queue.popleft();key=identity(path)
   if key in self.raw_data:continue
   if path.suffix.lower() in {'.vis','.viz','.json','.msoln'} or path.name=='.msoln':
    if key in self.documents:continue
    try:
     original=Document(path);doc=self.prepare(path,original);self.document_objects[key]=doc.obj
     if path!=self.source/'.msoln':self.runtime_links(path,doc.obj)
     self.documents[key]=(original,doc.rewrite(lambda v,r:self.path_string(v,r,path)))
    except (ValueError,UnicodeError,IndexError,TypeError) as exc:self.problem(relative(path,self.source),'','无法安全解析配置：'+str(exc))
   elif path.suffix.lower()=='.py':self.scan_python(path)

 def plan(self):
  super().plan()
  for ref in self.references:
   if str(normal(self.source/ref['dependency'])) in self.frame_omissions:
    self.problem(ref['file'],ref['dependency'],'工程直接引用的文件未包含在所选帧中。','missing_dependency')
  return self

 def scan_python(self,path):
  key=identity(path);fresh=key in self.active_scripts and key not in self.scanned_scripts
  super().scan_python(path)
  if not fresh:return
  try:tree=ast.parse(read(path).decode('utf-8-sig'))
  except (ValueError,UnicodeError,SyntaxError):return
  # Existing relative sidecar literals are dependencies too. Do not execute
  # scripts or treat arbitrary missing text strings as missing file errors.
  for node in ast.walk(tree):
   if not isinstance(node,ast.Constant) or not isinstance(node.value,str) or '\n' in node.value:continue
   value=node.value;p=Path(value.replace('\\','/'))
   if p.is_absolute() or p.suffix.lower() not in ASSETS:continue
   candidate=normal(path.parent/p)
   if exists(candidate):
    self.add(candidate,'脚本相对路径依赖',active=candidate.suffix.lower()=='.py')
    self.implicit_reference(candidate,path,'python:relative_literal',value,'脚本相对路径依赖')

 def report(self):
  r=super().report();r.update(frame_selection=[dict(project=r['name'],dates=r.get('frames',{})) for r in self.selections if r.get('frames')],frame_omissions=sorted(self.frame_omissions),solution_profile='virtual',profile_label='指定工程＋虚拟数据',selection_mode='selected_vision_projects_with_dates',selected_projects=self.selections,virtual_changes=self.virtual_changes,data_bytes=sum(p.stat().st_size for key,(p,_) in self.files.items() if key in self.raw_data));return r

 def finalize_export(self,folder):
  # Virtual mode changes and replay dates are in report(); no duplicate instructions.
  pass

if __name__=='__main__':
 try:print(json.dumps(catalog(sys.argv[1],require_capture='--data-only' not in sys.argv[2:]),ensure_ascii=False),flush=True)
 except Exception as e:print(json.dumps(dict(type='error',message=str(e)),ensure_ascii=False),flush=True);sys.exit(1)
