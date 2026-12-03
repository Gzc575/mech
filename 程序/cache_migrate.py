"""Move only explicitly listed MECH-GZC caches. Close MECH-GZC before --apply."""
from pathlib import Path
import argparse,hashlib,json,os,shutil,subprocess,datetime
CACHE_DIRS=('capture_pose_plans','convex_cache','convex_runs','control_requests','runs','scene_captures','scene_camera','scene_exports','scene_runs','scene_viz_objects','surface_jobs','station_requests','mobile_viz_reports','AppFiles')
LOG_FILES=('native_ui_error.txt','native_startup_error.txt','robot_preview_startup.log','IO操作记录.jsonl','ui_diagnostics.jsonl')
def sha(path):
 h=hashlib.sha256()
 with path.open('rb') as f:
  for chunk in iter(lambda:f.read(1024*1024),b''):h.update(chunk)
 return h.hexdigest()
def within(path,root):
 p,r=path.resolve(),root.resolve()
 if p!=r and r not in p.parents:raise ValueError('目标超出约定目录：'+str(path))
def reparse(path):return path.exists() and bool(os.lstat(path).st_file_attributes&0x400) if os.name=='nt' else path.is_symlink()
def junction(source,dest):
 env=dict(os.environ,GZC_OLD_CACHE=str(source),GZC_NEW_CACHE=str(dest))
 subprocess.run(['powershell.exe','-NoProfile','-NonInteractive','-Command',"New-Item -ItemType Junction -Path $env:GZC_OLD_CACHE -Target $env:GZC_NEW_CACHE -ErrorAction Stop | Out-Null"],check=True,env=env,stdout=subprocess.DEVNULL)
def migrate(old,root,temp,apply=False,links=True):
 old,root,temp=old.absolute(),root.absolute(),temp.absolute();plan=[];rewrites=[];rows=[]
 for name in CACHE_DIRS:
  source=old/name;dest=root/name
  if source.is_dir() and not reparse(source):plan.append((source,dest,old))
 for name in LOG_FILES:
  source=old/name
  if source.is_file():plan.append((source,root/'logs'/name,old))
 geom=temp/'MechGzcGeometry'
 if geom.is_dir() and not reparse(geom):plan.append((geom,root/'geometry',temp))
 for source,dest,source_root in plan:
  within(source,source_root);within(dest,root)
  if dest.exists():raise ValueError('目标已存在，停止以避免覆盖：'+str(dest))
  files=[source] if source.is_file() else [p for p in source.rglob('*') if p.is_file()]
  for p in ([source] if source.is_file() else list(source.rglob('*'))):
   if reparse(p):raise ValueError('缓存包含链接文件，停止：'+str(p))
  rows.append(dict(source=str(source),destination=str(dest),files=len(files),bytes=sum(p.stat().st_size for p in files)))
 if not apply:return dict(applied=False,plan=rows,bytes=sum(x['bytes'] for x in rows))
 if os.name=='nt':
  active=subprocess.run(['tasklist.exe','/FI','IMAGENAME eq MECH-GZC.exe','/FO','CSV','/NH'],capture_output=True,text=True).stdout
  if any(line.lower().startswith('"mech-gzc.exe"') for line in active.splitlines()):raise RuntimeError('请先退出MECH-GZC，再迁移缓存。')
 root.mkdir(parents=True,exist_ok=True);backup=root.parent/'cache_migrations'/datetime.datetime.now().strftime('%Y%m%d_%H%M%S_%f');backup.mkdir(parents=True)
 for source,dest,source_root in plan:
  within(source,source_root);within(dest,root);dest.parent.mkdir(parents=True,exist_ok=True)
  files=[source] if source.is_file() else [p for p in source.rglob('*') if p.is_file()]
  signatures={str(p.relative_to(source)) if source.is_dir() else '.':sha(p) for p in files}
  was_dir=source.is_dir();shutil.move(str(source),str(dest))
  for relative,expected in signatures.items():
   p=dest/relative if was_dir else dest
   if sha(p)!=expected:raise RuntimeError('迁移后校验失败，数据已保留在：'+str(dest))
  if was_dir and links:junction(source,dest)
  rewrites.append((str(source),str(dest)))
 def replace(value):
  if isinstance(value,dict):return {k:replace(v) for k,v in value.items()}
  if isinstance(value,list):return [replace(v) for v in value]
  if isinstance(value,str):
   for source,dest in rewrites:
    v=value.replace('/','\\');s=source.replace('/','\\')
    if v.lower()==s.lower() or v.lower().startswith(s.lower()+'\\'):return dest+value[len(source):]
  return value
 # Only local application state and moved cache records, never original projects.
 candidates=list(old.glob('*.json'))+[p for p in root.rglob('*.json') if 'cache_migrations' not in p.parts]
 changed=[]
 for path in candidates:
  try:
   before=json.loads(path.read_text('utf-8-sig'));after=replace(before)
   if before==after:continue
   if old in path.parents:
    saved=backup/'settings'/path.relative_to(old);saved.parent.mkdir(parents=True,exist_ok=True);shutil.copy2(path,saved)
   temporary=path.with_name(path.name+'.migrating');temporary.write_text(json.dumps(after,ensure_ascii=False,separators=(',',':')),'utf8');os.replace(temporary,path);changed.append(str(path))
  except (UnicodeError,json.JSONDecodeError):continue
 result=dict(applied=True,plan=rows,bytes=sum(x['bytes'] for x in rows),hashes_verified=True,legacy_junctions=links,updated_local_records=changed,backup=str(backup),source_projects_modified=False)
 (backup/'migration.json').write_text(json.dumps(result,ensure_ascii=False,indent=2),'utf8');return result
if __name__=='__main__':
 parser=argparse.ArgumentParser();parser.add_argument('--apply',action='store_true');args=parser.parse_args()
 old=Path(os.environ['LOCALAPPDATA'])/'MechMindPortableExport';root=Path(r'D:\delete\MECH-GZC\cache');temp=Path(os.environ['TEMP'])
 print(json.dumps(migrate(old,root,temp,args.apply),ensure_ascii=False),flush=True)
