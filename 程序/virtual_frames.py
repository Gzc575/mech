"""Read-only catalog and strict per-frame capture-data selection."""
import json,re,sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
from solution_export import Document,normal,inside,files_under,identity
from virtual_project_export import main_file,acquisition_steps

PREFIXES={'depth':('depth_image_',),'color':('rgb_image_','color_image_'),
          'point_cloud':('point_cloud_','pointcloud_','cloud_')}
def catalog(source,project,date):
 root=normal(source);manifest=Document(root/'.msoln').obj
 if project not in manifest.get('vis_projects',{}):raise ValueError('请选择方案中登记的工程。')
 folder=normal(root/project/'data'/date)
 if not re.fullmatch(r'\d{4}[-_.]?\d{2}[-_.]?\d{2}',date) or not inside(folder,root/project/'data') or not folder.is_dir():raise ValueError('日期目录不存在或无效。')
 cameras={str(eye.get('cameraId','')):int(eye.get('dataTypes',7)) for _,_,eye in acquisition_steps(Document(main_file(root,project)).obj) if eye.get('cameraId')}
 rows={};shared=[];unknown=[]
 for file in files_under(folder,prune=False):
  rel=file.relative_to(folder).as_posix();parent=file.parent.name;matched=False
  for camera,kinds in cameras.items():
   for kind,prefixes in PREFIXES.items():
    if parent not in (camera+'-'+kind,camera+'-'+kind.replace('_','')):continue
    prefix=next((p for p in prefixes if file.stem.startswith(p)),None)
    if prefix is None:continue
    stamp=file.stem[len(prefix):]
    if not stamp:continue
    key=camera+'|'+stamp;row=rows.setdefault(key,dict(key=key,serial=camera,stamp=stamp,files=[],bytes=0,photo='',depth='',cloud='',kinds=kinds))
    row['files'].append(rel);row['bytes']+=file.stat().st_size
    row[{'color':'photo','depth':'depth','point_cloud':'cloud'}[kind]]=str(file);matched=True
  if not matched:
   parts=Path(rel).parts
   if file.name in ('extri_param.json','intri_param.json','calib_setting.json','calib_data.json') or parts[0]=='properties' and file.suffix.lower()=='.json':shared.append(rel)
   else:unknown.append(rel)
 for row in rows.values():
  required=[]
  if row['kinds']&1:required.append('depth')
  if row['kinds']&2:required.append('photo')
  if not required:required=['depth','photo']
  row['complete']=all(row[k] for k in required);row['missing']=[k for k in required if not row[k]]
 return dict(source=str(root),project=project,date=date,root=str(folder),frames=sorted(rows.values(),key=lambda r:(r['stamp'],r['serial'])),shared=shared,unclassified=unknown)

def policy(source,project,date,keys):
 data=catalog(source,project,date)
 if not isinstance(keys,list) or not keys or len(set(keys))!=len(keys):raise ValueError('请至少选择一帧，且不要重复选择。')
 indexed={row['key']:row for row in data['frames']}
 if any(key not in indexed for key in keys):raise ValueError('帧已不存在，请刷新帧列表。')
 selected=[indexed[k] for k in keys]
 allowed=set(data['shared'])
 for row in selected:allowed.update(row['files'])
 return dict(root=normal(data['root']),allowed=allowed,rows=selected,unclassified=data['unclassified'])

if __name__=='__main__':
 try:print(json.dumps(dict(type='frames',**catalog(*sys.argv[1:4])),ensure_ascii=False),flush=True)
 except Exception as exc:print(json.dumps(dict(type='error',message=str(exc)),ensure_ascii=False),flush=True);sys.exit(1)
