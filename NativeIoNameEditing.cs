using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace MechMindExportTool {
public partial class Tool {
    sealed class IoNameUndo {
        public string Description="修改名称";public string Root,Project,Backup="",WrittenRevision="",BeforeRevision="",WrittenFileRevision="",BackupRevision="";
        public Dictionary<string,object> Snapshot,WrittenSnapshot;
        public List<Dictionary<string,object>> Drafts;
        public Dictionary<string,string> DirectNames;
    }
    readonly Stack<IoNameUndo> ioNameHistory=new Stack<IoNameUndo>();
    readonly Stack<IoNameUndo> ioNameRedoHistory=new Stack<IoNameUndo>();
    Button ioNameRead,ioNameSave,ioNameUndo,ioNameRedo;
    string ioCellBefore,ioNameWriteError="",ioNameSummary="";
    TextBlock ioNameStatus;
    string IoNameProject { get { return Json.Str(ioOverviewSnapshot,"path"); } }

    IoNameUndo CaptureIoNameUndo() {
        return new IoNameUndo { Root=ioOverviewRoot,Project=IoNameProject,BeforeRevision=ioOverviewRevision,
            Snapshot=ioOverviewSnapshot==null?null:Json.Read(Json.Write(ioOverviewSnapshot)),
            DirectNames=new Dictionary<string,string>(directNames),Drafts=Json.Rows(Json.Value(Json.Read(Json.Write(new { drafts=ioOverviewDrafts })),"drafts")) };
    }

    void SaveIoNameDrafts(IEnumerable<Dictionary<string,object>> drafts) {
        var rows=drafts.ToList();
        StationWrite(IoOverviewDraftFile,new { drafts=rows });
        ioOverviewDrafts.Clear();
        ioOverviewDrafts.AddRange(rows);
    }

    void ApplyIoNameDrafts() {
        if (ioOverviewSnapshot==null) return;
        foreach(var row in ioOverviewRows.Where(point=>point.Viz && point.References.Count>0)) {
            var draft=IoOverviewDraft(IoNameProject,row.Kind,row.Port);
            if (draft!=null) row.Name=Json.Str(draft,"name");
        }
    }

    void BeginIoNameCell(GzcIoOverviewRow row) {
        if (ioOverviewBusy || row==null || row.References.Count==0) return;
        ioOverviewGrid.UnselectAll();ioOverviewGrid.UnselectAllCells();
        var column=ioOverviewGrid.Columns.Single(col=>Convert.ToString(col.Header)=="名称");
        ioOverviewGrid.ScrollIntoView(row,column);
        ioOverviewGrid.UpdateLayout();
        ioOverviewGrid.CurrentCell=new DataGridCellInfo(row,column);
        ioOverviewGrid.SelectedCells.Add(ioOverviewGrid.CurrentCell);
        ioOverviewGrid.Focus();
        ioOverviewGrid.BeginEdit();
    }

    void CommitIoNameCell(object sender,DataGridCellEditEndingEventArgs args) {
        if(args.EditAction!=DataGridEditAction.Commit) return;
        var row=args.Row.Item as GzcIoOverviewRow;
        var editor=args.EditingElement as TextBox;
        if(row==null || editor==null) return;
        string text=editor.Text.Trim();
        if(text==ioCellBefore) return;
        try {
            RequireApplicationAccess();
            var before=CaptureIoNameUndo();before.Description="修改 "+row.Code+" 名称";
            SaveIoOverviewDraft(IoNameProject,row.Kind,row.Port,Json.Read(Json.Write(new {
                project=IoNameProject,kind=row.Kind,port=row.Port,revision=ioOverviewRevision,name=text,
                references=row.References.Select(reference=>new { id=Json.Str(reference,"id") }).ToArray()
            })));
            row.Name=text;
            PushIoNameUndo(before);
            window.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{RebuildIoOverview();RefreshIoNameButtons();}));
        }catch(Exception error){args.Cancel=true;Message(error.GetBaseException().Message);}
    }

    void PasteIoNames(string text) {PasteIoNamesMode(text,false);}
    void PasteIoNamesMode(string text,bool onlyEmpty) {
        RequireApplicationAccess();
        if(ioOverviewBusy)throw new InvalidOperationException("名称正在读写，请稍候。");
        var start=ioOverviewGrid.CurrentCell.Item as GzcIoOverviewRow;
        if(start==null || ioOverviewGrid.CurrentCell.Column==null ||
            Convert.ToString(ioOverviewGrid.CurrentCell.Column.Header)!="名称")
            throw new InvalidOperationException("请先选中名称列的起始单元格。");
        string normalized=text.Replace("\r\n","\n").Replace('\r','\n');
        if(normalized.EndsWith("\n",StringComparison.Ordinal))normalized=normalized.Substring(0,normalized.Length-1);
        var names=normalized.Split('\n');
        if(names.Any(name=>name.Contains("\t")))throw new InvalidOperationException("请只复制一列名称。");
        var visible=ioOverviewGrid.Items.Cast<GzcIoOverviewRow>().ToList();
        var range=ioOverviewGrid.SelectedCells;
        if(range.Count>0&&range.Any(c=>Object.ReferenceEquals(c.Item,ioOverviewGrid.CurrentCell.Item)&&c.Column==ioOverviewGrid.CurrentCell.Column)&&range.All(c=>Convert.ToString(c.Column.Header)=="名称")){
            var positions=range.Select(c=>c.Item as GzcIoOverviewRow).Where(r=>r!=null&&visible.Contains(r)).Select(r=>visible.IndexOf(r)).Distinct().OrderBy(i=>i).ToArray();
            if(positions.Length>1&&positions.Last()-positions.First()+1!=positions.Length)throw new InvalidOperationException("名称选区不连续，请选择连续行或一个起点。");
            if(positions.Length>0)start=visible[positions[0]];
        }
        int index=visible.IndexOf(start);
        if(index<0 || names.Length>visible.Count-index)throw new InvalidOperationException("粘贴行数超过当前表格剩余点位，请检查起始位置。");
        var targets=visible.Skip(index).Take(names.Length).ToArray();
        if(targets.Any(row=>!row.Viz || row.References.Count==0))
            throw new InvalidOperationException("粘贴范围包含未被 Viz 引用的点位，请调整范围。");
        if(!ioOverviewGrid.CommitEdit(DataGridEditingUnit.Cell,true))return;
        var before=CaptureIoNameUndo();
        var next=ioOverviewDrafts.ToList();int changed=0;
        for(int i=0;i<names.Length;i++) {
            var row=targets[i];
            if(onlyEmpty&&!String.IsNullOrWhiteSpace(row.Name))continue;
            if(names[i].Trim()==row.Name)continue;changed++;
            var old=IoOverviewDraft(IoNameProject,row.Kind,row.Port);
            if(old!=null)next.Remove(old);
            next.Add(Json.Read(Json.Write(new {
                project=IoNameProject,kind=row.Kind,port=row.Port,revision=ioOverviewRevision,name=names[i].Trim(),
                references=row.References.Select(reference=>new { id=Json.Str(reference,"id") }).ToArray()
            })));
        }
        if(changed==0)return;before.Description=(onlyEmpty?"只填空白 ":"粘贴覆盖 ")+changed+" 个名称";
        string[] targetCodes=targets.Select(r=>r.Code).ToArray();
        ioOverviewGrid.CancelEdit();
        SaveIoNameDrafts(next);
        PushIoNameUndo(before);
        RebuildIoOverview();
        RefreshIoNameButtons();
        SelectIoNameCells(targetCodes);
        ioOverviewSource.Text+=" · "+before.Description;
    }

    void PasteIoNameClipboard(KeyEventArgs args) {
        if(args.Key!=Key.V || (Keyboard.Modifiers&ModifierKeys.Control)==0 || (Keyboard.Modifiers&ModifierKeys.Alt)!=0)return;
        if(!Clipboard.ContainsText())return;
        string text=Clipboard.GetText();
        args.Handled=true;
        try{PasteIoNames(text);}catch(Exception error){Message(error.GetBaseException().Message);}
    }

    void RefreshIoNameButtons() {
        RefreshPendingNamesBadge();
        if(ioNameRead==null) return;
        ioNameRead.IsEnabled=!ioOverviewBusy;
        bool canSave=IoNameProject.Length>0 && ioOverviewDrafts.Any(draft=>IoSamePath(Json.Str(draft,"project"),IoNameProject));
        bool canUndo=ioNameHistory.Count>0 && IoSamePath(ioNameHistory.Peek().Root,ioOverviewRoot);
        bool canRedo=ioNameRedoHistory.Count>0 && IoSamePath(ioNameRedoHistory.Peek().Root,ioOverviewRoot);
        ioNameSave.IsEnabled=!ioOverviewBusy&&canSave;
        ioNameUndo.IsEnabled=!ioOverviewBusy&&canUndo;
        ioNameSave.Visibility=canSave?Visibility.Visible:Visibility.Collapsed;
        ioNameUndo.Visibility=canUndo?Visibility.Visible:Visibility.Collapsed;
        ioNameRedo.Visibility=canRedo?Visibility.Visible:Visibility.Collapsed;
        if(ioNameUndo.IsEnabled) ioNameUndo.Content=ioNameHistory.Peek().Backup.Length>0?"撤回写入":"撤回";
        ioNameRedo.IsEnabled=!ioOverviewBusy&&canRedo;
        if(ioNameRedo.IsEnabled)ioNameRedo.Content=ioNameRedoHistory.Peek().Backup.Length>0?"恢复写入":"恢复";
        ioNameUndo.ToolTip="Ctrl+Z · "+(ioNameHistory.Count>0?ioNameHistory.Peek().Description+" · ":"")+"可撤回 "+ioNameHistory.Count+" 步；当前会话保留最近 100 步";
        ioNameRedo.ToolTip="Ctrl+Y / Ctrl+Shift+Z · "+(ioNameRedoHistory.Count>0?ioNameRedoHistory.Peek().Description+" · ":"")+"可恢复 "+ioNameRedoHistory.Count+" 步；开始新修改会清除恢复分支";
        ioOverviewGrid.IsEnabled=!ioOverviewBusy;
        if(ioNameStatus!=null){int pending=ioOverviewDrafts.Count(d=>IoSamePath(Json.Str(d,"project"),IoNameProject));ioNameStatus.Text=ioOverviewBusy?"正在核对、读写名称…":ioNameWriteError.Length>0?"写入失败 · 草稿保留，Viz 尚未确认更新":pending>0?"待写入 "+pending+" 个名称 · 修改尚未应用到 Viz":ioNameSummary.Length>0?ioNameSummary:"无待写入名称";ioNameStatus.ToolTip=ioNameWriteError;}

    }

    async void ReadIoNames() {
        if(ioOverviewBusy) return;
        if(!ioOverviewGrid.CommitEdit(DataGridEditingUnit.Cell,true))return;
        if(IoNameProject.Length==0){ChooseIoOverviewProject();return;}
        var before=CaptureIoNameUndo();before.Description="读取 Viz 名称";
        ioOverviewBusy=true;
        RefreshIoNameButtons();
        try{
            var loaded=await RunIoOverviewRequest(new { action="read",project=before.Project });
            if(!IoSamePath(before.Root,ioOverviewRoot))return;
            var remaining=ioOverviewDrafts.Where(draft=>!IoSamePath(Json.Str(draft,"project"),before.Project)).ToList();
            SaveIoNameDrafts(remaining);
            SetIoOverviewSnapshot(loaded);
            PushIoNameUndo(before);
            ioNameWriteError="";ioNameSummary="已读取 · 无待写入名称";ioOverviewSource.Text+=" · 已读取";
        }catch(Exception error){Message(error.GetBaseException().Message);}
        finally{ioOverviewBusy=false;RefreshIoNameButtons();}
    }

    async void SaveAllIoNames() {
        if(ioOverviewBusy) return;
        if(!ioOverviewGrid.CommitEdit(DataGridEditingUnit.Cell,true))return;
        var pending=ioOverviewDrafts.Where(draft=>IoSamePath(Json.Str(draft,"project"),IoNameProject)).ToList();
        if(pending.Count==0)return;
        if(pending.Any(draft=>Json.Str(draft,"revision")!=ioOverviewRevision)){
            Message("待保存名称基于较早的 Viz 文件，请先读取并核对。");return;
        }
        bool saveCurrentProject=false;
        if(Json.Bool(ioOverviewSnapshot,"requires_project_save")){
            if(!Json.Bool(ioOverviewSnapshot,"can_save_project")){Message("Viz 有未保存的 IO 结构或信号值修改。当前版本请先在 Viz 保存工程，再读取写入；名称草稿保留。");return;}
            if(MessageBox.Show(window,"当前 Viz 的 IO 结构或信号值尚未保存。继续会先保存当前工程的所有未保存修改，再写入名称。\n\n"+IoNameProject+"\n\n是否继续？","保存当前工程并写入名称",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
            saveCurrentProject=true;
        }
        var before=CaptureIoNameUndo();before.Description="写入 "+pending.Count+" 个名称";
        ioOverviewBusy=true;
        RefreshIoNameButtons();
        try{
            if(!IoSamePath(before.Root,ioOverviewRoot))throw new InvalidOperationException("当前工作站已变化。");
            var result=await RunIoOverviewRequest(new { action="batch",save_current_project=saveCurrentProject,project=before.Project,revision=before.BeforeRevision,file_revision=Json.Str(before.Snapshot,"file_revision"),
                points=pending.Select(draft=>new { kind=Json.Str(draft,"kind"),port=(int)Json.Num(draft,"port"),name=Json.Str(draft,"name") }).ToArray(),
                backups=Path.Combine(settingsFolder,"viz_name_backups") });
            before.Backup=Json.Str(result,"backup");
            before.BackupRevision=Json.Str(result,"backup_revision",before.BeforeRevision);
            before.WrittenRevision=Json.Str(result,"revision");
            before.WrittenFileRevision=Json.Str(result,"file_revision");
            before.WrittenSnapshot=Json.Read(Json.Write(result));
            PushIoNameUndo(before);
            SaveIoNameDrafts(ioOverviewDrafts.Where(draft=>!pending.Contains(draft)).ToList());
            SetIoOverviewSnapshot(result);
            ioNameWriteError="";ioNameSummary="已写入 · Viz 备注与工程文件均已核对";ioOverviewSource.Text+=" · 已写入 "+Json.Num(result,"changed")+" 处备注";
        }catch(Exception error){ioNameWriteError=error.GetBaseException().Message;Message(ioNameWriteError);}
        finally{ioOverviewBusy=false;RefreshIoNameButtons();}
    }

    bool SameIoNameRows(Dictionary<string,object> left,Dictionary<string,object> right) {
        if(left==null || right==null || !IoSamePath(Json.Str(left,"path"),Json.Str(right,"path")))return false;
        Func<Dictionary<string,object>,string[]> rows=value=>Json.Rows(Json.Value(value,"rows")).OrderBy(r=>Json.Str(r,"id"),StringComparer.Ordinal).Select(r=>Json.Write(new { id=Json.Str(r,"id"),kind=Json.Str(r,"kind"),port=Json.Num(r,"port"),name=Json.Str(r,"name") })).ToArray();
        return rows(left).SequenceEqual(rows(right));
    }
    void RebaseIoNameHistory(Dictionary<string,object> confirmed) {
        foreach(var item in ioNameHistory.Concat(ioNameRedoHistory)){
            if(SameIoNameRows(item.Snapshot,confirmed)){
                string previous=Json.Str(item.Snapshot,"revision");
                item.Snapshot=Json.Read(Json.Write(confirmed));
                foreach(var draft in item.Drafts.Where(d=>IoSamePath(Json.Str(d,"project"),item.Project)&&Json.Str(d,"revision")==previous))draft["revision"]=Json.Str(confirmed,"revision");
            }
            if(SameIoNameRows(item.WrittenSnapshot,confirmed)){
                item.WrittenSnapshot=Json.Read(Json.Write(confirmed));
                item.WrittenRevision=Json.Str(confirmed,"revision");
                item.WrittenFileRevision=Json.Str(confirmed,"file_revision");
            }
        }
    }

    void PushIoNameUndo(IoNameUndo before){
        ioNameRedoHistory.Clear();ioNameHistory.Push(before);
        if(ioNameHistory.Count>100){var keep=ioNameHistory.Take(100).Reverse().ToArray();ioNameHistory.Clear();foreach(var item in keep)ioNameHistory.Push(item);}
    }
    void SelectIoNameCells(string[] codes){
        var column=ioOverviewGrid.Columns.Single(c=>Convert.ToString(c.Header)=="名称");
        var rows=ioOverviewGrid.Items.Cast<GzcIoOverviewRow>().Where(r=>codes.Contains(r.Code)).ToArray();
        ioOverviewGrid.UnselectAll();ioOverviewGrid.UnselectAllCells();
        if(rows.Length==0)return;
        ioOverviewGrid.CurrentCell=new DataGridCellInfo(rows[0],column);
        foreach(var row in rows)ioOverviewGrid.SelectedCells.Add(new DataGridCellInfo(row,column));
        ioOverviewGrid.ScrollIntoView(rows[0],column);ioOverviewGrid.Focus();
    }
    void SelectIoNameColumn(){
        if(ioOverviewBusy)return;
        if(!ioOverviewGrid.CommitEdit(DataGridEditingUnit.Cell,true))return;
        SelectIoNameCells(ioOverviewGrid.Items.Cast<GzcIoOverviewRow>().Select(r=>r.Code).ToArray());
    }
    void IoNameKeyboard(KeyEventArgs args){
        // Search boxes keep their native text undo/paste. Name operations also
        // work while a toolbar button has focus, after saving or reading.
        if(args.OriginalSource is TextBox){DependencyObject parent=args.OriginalSource as DependencyObject;while(parent!=null&&parent!=ioOverviewGrid&&parent!=directInputs&&parent!=directOutputs)parent=parent is System.Windows.Media.Visual?System.Windows.Media.VisualTreeHelper.GetParent(parent):LogicalTreeHelper.GetParent(parent);if(parent==null)return;}
        var modifiers=Keyboard.Modifiers;
        if((modifiers&ModifierKeys.Control)!=0&&(modifiers&ModifierKeys.Alt)==0&&(args.Key==Key.Z||args.Key==Key.Y)){
            args.Handled=true;
            if(args.Key==Key.Y||(modifiers&ModifierKeys.Shift)!=0)RedoIoNames();else UndoIoNames();
            return;
        }
        PasteIoNameClipboard(args);
    }
    void UndoIoNames(){MoveIoNameHistory(false);}
    void RedoIoNames(){MoveIoNameHistory(true);}
    async void MoveIoNameHistory(bool redo) {
        if(ioOverviewBusy)return;
        // Commit pending cell text as its own operation so Ctrl+Z cannot skip it.
        if(directOutputs!=null&&directOutputs.IsKeyboardFocusWithin&&!directOutputs.CommitEdit(DataGridEditingUnit.Cell,true))return;
        if(directInputs!=null&&directInputs.IsKeyboardFocusWithin&&!directInputs.CommitEdit(DataGridEditingUnit.Cell,true))return;
        if(!ioOverviewGrid.CommitEdit(DataGridEditingUnit.Cell,true))return;
        var source=redo?ioNameRedoHistory:ioNameHistory;
        var destination=redo?ioNameHistory:ioNameRedoHistory;
        if(source.Count==0){RefreshIoNameButtons();return;}
        var target=source.Peek();
        if(!IoSamePath(target.Root,ioOverviewRoot))return;
        var inverse=CaptureIoNameUndo();inverse.Description=target.Description;
        ioOverviewBusy=true;RefreshIoNameButtons();
        try{
            Dictionary<string,object> restored=target.Snapshot;
            if(target.Backup.Length>0){
                restored=await RunIoOverviewRequest(new { action="restore",project=target.Project,revision=target.WrittenRevision,file_revision=target.WrittenFileRevision,
                    backup=target.Backup,backup_revision=target.BackupRevision.Length>0?target.BackupRevision:target.BeforeRevision,backups=Path.Combine(settingsFolder,"viz_name_backups") });
                inverse.Backup=Json.Str(restored,"backup");
                inverse.BackupRevision=Json.Str(restored,"backup_revision",inverse.BeforeRevision);
                inverse.WrittenRevision=Json.Str(restored,"revision");
                inverse.WrittenFileRevision=Json.Str(restored,"file_revision");
                inverse.WrittenSnapshot=Json.Read(Json.Write(restored));
            }
            if(restored!=null)foreach(var draft in target.Drafts.Where(d=>IoSamePath(Json.Str(d,"project"),target.Project)))draft["revision"]=Json.Str(restored,"revision");
            SaveIoNameDrafts(target.Drafts);
            RestoreDirectNameSnapshot(target.DirectNames);
            if(restored!=null)SetIoOverviewSnapshot(restored);
            else{ioOverviewSnapshot=null;ioOverviewRevision="";RebuildIoOverview();}
            source.Pop();destination.Push(inverse);
            if(target.Backup.Length>0&&restored!=null)RebaseIoNameHistory(restored);
            ioNameWriteError="";ioNameSummary=target.Backup.Length>0?(redo?"已恢复写入 · 恢复结果已核对":"已撤回写入 · 恢复结果已核对"):(redo?"已恢复：":"已撤回：")+target.Description;ioOverviewSource.Text+=" · "+ioNameSummary;
        }catch(Exception error){Message(error.GetBaseException().Message);}
        finally{ioOverviewBusy=false;RefreshIoNameButtons();}
    }
}
}


