using System;using System.Linq;using System.Collections.Generic;
namespace MechMindExportTool {public partial class Tool {
 Dictionary<string,object> MobileNameEdit(string kind,int livePort){
  var rows=ioOverviewRows.Where(r=>r.Viz&&r.Kind==kind&&r.LivePort==livePort&&r.References.Count>0).ToArray();
  if(rows.Length!=1||ioOverviewBusy||IoNameProject.Length==0)return new Dictionary<string,object>{{"available",false},{"reason","请先在 IO 总表读取 Viz 并核对唯一映射。"}};
  var row=rows[0];return new Dictionary<string,object>{{"available",true},{"project",IoNameProject},{"revision",ioOverviewRevision},{"port",row.Port},{"kind",row.Kind},{"name",row.Name},{"pending",row.Pending}};
 }
 string MobileRenameIo(Dictionary<string,object> command){
  RequireApplicationAccess();
  if(Json.Str(command,"context")!=MobileContext()||ioOverviewBusy)throw new Exception("IO 来源已变化或名称正在读写，请刷新后修改。");
  string kind=Json.Str(command,"kind");int livePort=(int)Json.Num(command,"port",-1);
  var metadata=MobileNameEdit(kind,livePort);
  if(!Json.Bool(metadata,"available"))throw new Exception(Json.Str(metadata,"reason"));
  var expected=Json.Value(command,"name_edit") as Dictionary<string,object>;
  if(expected==null||!IoSamePath(Json.Str(expected,"project"),IoNameProject)||Json.Str(expected,"revision")!=ioOverviewRevision||Json.Num(expected,"port")!=Json.Num(metadata,"port")||Json.Str(expected,"kind")!=kind||Json.Str(expected,"name")!=Json.Str(metadata,"name"))throw new Exception("工程、映射或名称已改变，请查看最新名称后重试。");
  string name=Json.Str(command,"name").Trim();if(name.Length>256||name.Any(Char.IsControl))throw new Exception("名称最多 256 字，不可包含换行或控制字符。");
  if(name==Json.Str(metadata,"name"))return "名称未变化。";
  var row=ioOverviewRows.Single(r=>r.Viz&&r.Kind==kind&&r.Port==(int)Json.Num(metadata,"port"));
  var before=CaptureIoNameUndo();
  SaveIoOverviewDraft(IoNameProject,row.Kind,row.Port,Json.Read(Json.Write(new{project=IoNameProject,kind=row.Kind,port=row.Port,revision=ioOverviewRevision,name=name,references=row.References.Select(r=>new{id=Json.Str(r,"id")}).ToArray()})));
  PushIoNameUndo(before);RebuildIoOverview();RefreshIoNameButtons();
  return "名称已同步电脑，进入待写入清单；可在电脑撤回、恢复，未发送 IO。";
 }
}}
