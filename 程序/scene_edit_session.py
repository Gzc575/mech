"""Resident, offline-only point editing. Load once; persist only on commit."""
import sys,os,json,time,uuid
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
import scene_locator as locator
import scene_template as template
import scene_crop as crop
import numpy as np
o3d=locator.o3d

class Layer:
    def __init__(self,points,mask=None,record=None,operations=None):
        self.points=np.asarray(points);self.mask=np.ones(len(points),bool) if mask is None else mask;self.count=int(self.mask.sum());self.record=record;self.buffer=None;self.operations=list((record or {}).get('operations',[]) if operations is None else operations);self.selection_count=0
    def active(self):return self.points if self.count==len(self.points) else self.points[self.mask]
    def edit(self,q,mode,strict=True):
        points=self.active();selected=crop.cloud_selection(points,q)
        if strict and not selected.any():raise ValueError('选区没有选中数据，请调整选区或切换穿透选择。')
        keep=selected if mode=='keep' else ~selected;mask=np.zeros(len(self.points),bool)
        if len(points)==len(self.points):mask[:]=keep
        else:mask[np.flatnonzero(self.mask)[keep]]=True
        result=Layer(self.points,mask,operations=self.operations+[dict(mode=mode,selection=q)]);result.selection_count=int(selected.sum());return result
    def preview(self,folder):
        if self.buffer is None:
            indices=np.flatnonzero(self.mask);rng=np.random.default_rng(19)
            if len(indices)>80000:indices=indices[rng.choice(len(indices),80000,replace=False)]
            self.buffer=folder/(uuid.uuid4().hex+'.bin');self.points[indices].astype('<f4').tofile(self.buffer)
        return str(self.buffer)

class Editor:
    def __init__(self,cfg,folder):
        self.cfg=dict(cfg);self.folder=Path(folder);self.folder.mkdir(parents=True,exist_ok=True);self.undo=[];self.redo=[];self.revision=0
        self.sources={k:(str(cfg[k]),Path(cfg[k]).stat().st_size,Path(cfg[k]).stat().st_mtime_ns,crop.fingerprint(cfg[k])) for k in ('stl','cloud')}
        self.mesh,raw=locator.read_inputs(dict(cfg,roi=None));face,edges=template.templates(self.mesh,cfg)
        self.original=(Layer(raw),Layer(np.asarray(face.points)),Layer(edges))
        cloud=crop.cropped(cfg.get('cloud_region'),cfg['cloud'],float(cfg.get('cloud_scale',1)),'cloud');model=crop.cropped(cfg.get('model_region'),cfg['stl'],float(cfg.get('stl_scale',1)),'model')
        self.cloud=self.original[0] if cloud is None else Layer(cloud,record=cfg['cloud_region'])
        if isinstance(model,o3d.geometry.PointCloud):self.face=Layer(np.asarray(model.points),record=cfg['model_region']);self.edges=Layer(template.read_edges(cfg['model_region'],edges),record=cfg['model_region'])
        else:self.face,self.edges=self.original[1:]
        reference=cfg.get('reference_preview','');self.reference=''
        if reference and Path(reference).is_file():
            try:
                d=json.loads(Path(reference).read_text('utf8'))
                if d.get('stl_source_sha256')==self.sources['stl'][3] and abs(d.get('stl_source_scale',-1)-float(cfg.get('stl_scale',1)))<1e-12:self.reference=reference
            except (ValueError,OSError):pass
        if not self.reference:self.reference=locator.preview(self.mesh,np.empty((0,3)),self.folder,cfg,self.sources['stl'][3])
    def state(self):return (self.cloud,self.face,self.edges)
    def set_state(self,state):self.cloud,self.face,self.edges=state;self.revision+=1
    def publish(self):
        return dict(revision=self.revision,cloud_buffer=self.cloud.preview(self.folder),surface_buffer=self.face.preview(self.folder),edge_buffer=self.edges.preview(self.folder),reference_preview=self.reference,cloud_count=self.cloud.count,surface_count=self.face.count,edge_count=self.edges.count,undo_count=len(self.undo),redo_count=len(self.redo))
    def edited(self, old, q):
        new=list(old);side=q['side'];mode=q.get('mode','remove')
        if mode not in ('keep','remove','reset'):raise ValueError('未知编辑方式。')
        if side=='cloud':new[0]=self.original[0] if mode=='reset' else old[0].edit(q['selection'],mode)
        elif side=='model':
            component=q.get('component','surface');targets={'surface':(1,),'edge':(2,),'all':(1,2)}.get(component)
            if targets is None:raise ValueError('未知模板层。')
            if mode=='reset':new[1:]=self.original[1:]
            else:
                for index in targets:new[index]=old[index].edit(q['selection'],mode,False)
                if not sum(new[index].selection_count for index in targets):raise ValueError('选区未选中当前模板层，请重新框选。')
        else:raise ValueError('未知编辑侧。')
        return tuple(new)
    def apply(self, edits, for_matching=False):
        old=self.state()
        new=old
        for edit in edits:
            new=self.edited(new,edit)
        if for_matching and (new[0].count<50 or new[1].count<50):
            raise ValueError('保留的实拍点云或面点云模板不足 50 点，请扩大选区或恢复后再匹配。')
        if edits:
            self.undo.append(old)
            self.undo=self.undo[-32:]
            self.redo.clear()
            self.set_state(new)
        return self.publish()
    def travel(self,forward):
        source,dest=(self.redo,self.undo) if forward else (self.undo,self.redo)
        if source:dest.append(self.state());self.set_state(source.pop())
        return self.publish()
    def commit(self):
        for name,(path,size,mtime,sha) in self.sources.items():
            p=Path(path);stat=p.stat()
            if stat.st_size!=size or stat.st_mtime_ns!=mtime or crop.fingerprint(p)!=sha:raise ValueError('源文件在编辑期间改变，请重新打开编辑器。')
        cfg=self.cfg;folder=self.folder/('saved_'+uuid.uuid4().hex);folder.mkdir()
        cloud_record=self.cloud.record
        if self.cloud is self.original[0]:cloud_record=None
        elif cloud_record is None:
            path=template.write_cloud(self.cloud.active(),folder/'matching_cloud.ply')
            cloud_record=dict(schema=crop.SCHEMA,kind='cloud',source=cfg['cloud'],source_sha256=self.sources['cloud'][3],scale=float(cfg.get('cloud_scale',1)),working_path=str(path),working_sha256=crop.fingerprint(path),count=self.cloud.count,empty=self.cloud.count==0,operations=self.cloud.operations)
        # Model and edges are written once, after the user commits editing.
        path=template.write_cloud(self.face.active(),folder/'matching_surface.ply');edge_path=template.write_cloud(self.edges.active(),folder/'matching_edges.ply')
        record=dict(schema=crop.SCHEMA,kind='model',representation='pointcloud',source=cfg['stl'],source_sha256=self.sources['stl'][3],scale=float(cfg.get('stl_scale',1)),working_path=str(path),working_sha256=crop.fingerprint(path),count=self.face.count,empty=self.face.count==0,edge_working_path=str(edge_path),edge_working_sha256=crop.fingerprint(edge_path),edge_count=self.edges.count,edge_empty=self.edges.count==0,template_spacing_mm=float(cfg.get('template_spacing_mm',2)),operations=[])
        return dict(self.publish(),cloud_region=cloud_record,model_region=record)

def main():
    editor=None
    for line in sys.stdin:
        q={}
        try:
            q=json.loads(line);started=time.perf_counter();action=q['action']
            if action=='close':break
            if action=='init':editor=Editor(q['config'],q['folder']);result=editor.publish()
            elif editor is None:raise ValueError('编辑器尚未载入数据。')
            elif action=='edit':result=editor.apply([q])
            elif action=='prepare_matching':result=editor.apply(q['edits'],for_matching=True)
            elif action=='undo':result=editor.travel(False)
            elif action=='redo':result=editor.travel(True)
            elif action=='commit':result=editor.commit()
            elif action=='state':result=editor.publish()
            else:raise ValueError('未知编辑请求。')
            print(json.dumps(dict(type='result',id=q['id'],elapsed_ms=(time.perf_counter()-started)*1000,data=result),ensure_ascii=False),flush=True)
        except Exception as ex:print(json.dumps(dict(type='error',id=q.get('id'),message=str(ex)),ensure_ascii=False),flush=True)
if __name__=='__main__':main()
