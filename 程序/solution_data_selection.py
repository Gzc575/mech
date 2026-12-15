"""Strict opt-in capture-data dates for ordinary solution exports."""
import json,os,re
from pathlib import Path
from solution_export import Exporter,normal,inside,identity,relative,exists,isdir,files_under,io_path,write


class CaptureDataMixin:
    def __init__(self,*args,data_selection,**kwargs):
        super().__init__(*args,**kwargs)
        if not isinstance(data_selection,list):raise ValueError('data 日期选择须为列表。')
        self.data_selection=[];self.data_roots=[];self.data_allowed=[]
        self.data_raw=set();self.data_excluded_references=[];self.data_omitted={}
        names=self.manifest.get('vis_projects',{})
        for name in names:
            folder=normal(self.source/name/'data')
            if not inside(folder,self.source) or folder==self.source:raise ValueError('工程 data 不在方案内。')
            self.data_roots.append(folder)
        selected=set()
        for row in data_selection:
            name=row.get('name');dates=row.get('dates')
            if name not in names or name in selected:raise ValueError('data 工程不存在或重复：'+str(name))
            if not isinstance(dates,list) or not dates or any(not isinstance(d,str) or not re.fullmatch(r'\d{4}[-_.]?\d{2}[-_.]?\d{2}',d) for d in dates):raise ValueError('请勾选工程中实际存在的日期文件夹。')
            if len({d.casefold() for d in dates})!=len(dates):raise ValueError('data 日期重复。')
            for date in dates:
                folder=normal(self.source/name/'data'/date)
                if not inside(folder,self.source/name/'data') or not isdir(folder):raise ValueError('所选 data 日期不存在：'+name+'/'+date)
                for component in (folder,folder.parent,folder.parent.parent):
                    stat=os.stat(io_path(component),follow_symlinks=False)
                    if component.is_symlink() or getattr(stat,'st_file_attributes',0)&0x400:raise ValueError('所选 data 路径包含链接：'+str(component))
                self.data_allowed.append(folder)
            self.data_selection.append(dict(name=name,dates=list(dates)));selected.add(name)

    def data_state(self,path):
        path=normal(path)
        for root in self.data_roots:
            if inside(path,root):
                if identity(path)==identity(root):return any(inside(p,root) for p in self.data_allowed)
                return any(inside(path,folder) for folder in self.data_allowed)
        if self.raw_snapshot and inside(path,self.source) and any(part.casefold()=='data' for part in Path(relative(path,self.source)).parts):return False
        return None

    def add(self,path,reason='',active=False):
        path=normal(path);state=self.data_state(path)
        if state is False:
            rel=relative(path,self.source);self.data_omitted.setdefault(rel,set()).add(str(reason));return None
        if state is True and isdir(path) and any(identity(path)==identity(root) for root in self.data_roots):
            self.new_dirs.add(self.target(path))
            for folder in self.data_allowed:
                if inside(folder,path):self.add(folder,reason)
            return self.target(path)
        result=super().add(path,reason,active)
        if state is True and not isdir(path) and result is not None:
            key=identity(path);self.data_raw.add(key)
            # Capture data is copied unchanged, including camera/calibration JSON.
            # It is not a new source of scripts/configuration dependencies.
            if self.queue and self.queue[-1]==path:self.queue.pop()
        return result

    def path_string(self,value,route,file):
        result=super().path_string(value,route,file)
        key=(relative(file,self.source).casefold(),'.'.join(route),value)
        row=self.resource_rows.get(key)
        if row and self.data_state(Path(row['source_path'])) is False:
            row['data_excluded']=True
            record={**row,'reason':'按 data 日期选择省略，未复制；引用保留，相关虚拟回放可能缺少输入。'}
            if record not in self.data_excluded_references:self.data_excluded_references.append(record)
            self.problems=[p for p in self.problems if not (p.get('kind')=='missing_dependency' and p['file']==relative(file,self.source) and p['value']==value)]
            if value and (re.match(r'^[a-zA-Z]:[\\/]',value) or value.startswith(('\\\\','//','/'))):
                target=self.target(Path(row['source_path']));base=self.target(self.runtime_base(file,str(route[-1]).lower() if route else ''))
                result=os.path.relpath(str(target),str(base)).replace('\\','/')
                revision=dict(project=self.project(file).name,file=relative(file,self.source),field='.'.join(route),original=value,exported=result,dependency=str(target).replace('\\','/'),data_excluded=True)
                if revision not in self.rewrites:self.rewrites.append(revision)
        return result

    def plan(self):
        super().plan()
        for folder in self.data_allowed:self.add(folder,'明确选择的采集 data 日期')
        self.new_dirs={p for p in self.new_dirs if self.data_state(self.source/p) is not False}
        omitted=[];refs=[]
        for ref in self.references:
            if self.data_state(self.source/ref['dependency']) is False:omitted.append({**ref,'reason':'按 data 日期选择省略'})
            else:refs.append(ref)
        self.references=refs
        for ref in omitted:
            if ref not in self.data_excluded_references:self.data_excluded_references.append(ref)
        if hasattr(self,'profile_omissions'):
            self.profile_omissions=[row for row in self.profile_omissions if identity(row['source']) not in self.data_raw]
            restored=[];remaining=[];dests={str(dest).replace('\\','/') for path,dest in self.files.values()}
            for ref in self.profile_omitted_references:
                (restored if ref['dependency'] in dests else remaining).append(ref)
            self.references.extend(ref for ref in restored if ref not in self.references);self.profile_omitted_references=remaining
        return self

    def report(self):
        result=super().report()
        capture=[(p,d) for key,(p,d) in self.files.items() if key in self.data_raw]
        result.update(data_filter_active=True,data_selection=self.data_selection,data_policy='only_selected_dates',
                      data_file_count=len(capture),data_bytes=sum(os.stat(io_path(p)).st_size for p,_ in capture),
                      data_excluded_references=self.data_excluded_references,
                      data_omissions=[dict(path=p,reasons=sorted(v)) for p,v in self.data_omitted.items()])
        if self.data_excluded_references:result['standalone_runtime_complete']=False
        return result

    def finalize_export(self,folder):
        # Data policy and omitted inputs are already in report(); the caller writes one TXT.
        super().finalize_export(folder)


class RuntimeWithoutReplay(CaptureDataMixin, Exporter):
    """Use the full dependency resolver without rescheduling or converting capture steps."""
    def __init__(self, source, **kwargs):
        # A raw directory fallback cannot distinguish replay inputs from required resources.
        kwargs['tolerate_manifest_error'] = False
        super().__init__(source, data_selection=[], **kwargs)

    def path_string(self, value, route, file):
        if route and route[-1].casefold() == 'datapath':
            owner = self.owner_at(file, route)
            if (isinstance(owner, dict) and 'virtualMode' in owner
                    or len(route) > 1 and route[-2].casefold() == 'mecheye'):
                if value and isinstance(owner, dict) and owner.get('virtualMode') is True:
                    self.data_excluded_references.append(dict(
                        file=relative(file, self.source), field='.'.join(route), original=value,
                        reason='保留虚拟相机模式和原路径，回放需另备数据。'))
                return value
        return super().path_string(value, route, file)

    def report(self):
        report = super().report()
        report.update(solution_profile='runtime_no_data', profile_label='运行包（无回放）',
                      data_policy='exclude_replay', selection_mode='runtime_dependencies')
        report['notes'] = report['notes'] + ['采集模式、相机、标定组与回放地址沿用原设置。未附带历史采集数据。']
        return report
