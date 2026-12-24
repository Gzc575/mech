using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;

namespace MechMindExportTool {
public partial class Tool {
 Dictionary<string,object> teachingCloudVizSnapshot;
 bool teachingCloudVizBusy;

 async Task TeachingCloudViz(string kind,Dictionary<string,object> data) {
  bool file=kind=="gzc-cloud-viz-points", current=kind=="gzc-cloud-viz-current-points";
  string reply=file||current?"gzc-cloud-viz-points-reply":"gzc-cloud-viz-reply";
  if(teachingCloudVizBusy){
   PostStandardTeaching(new{kind=reply,ready=false,message="上一项 Viz 操作正在进行。"});
   return;
  }
  teachingCloudVizBusy=true;
  try{
   var request=new Dictionary<string,object>{{"suite",Suite}};
   if(file){
    string path=PickFile("Mech-Viz 工程 (*.viz)|*.viz");
    if(path==null){PostStandardTeaching(new{kind=reply,cancelled=true});return;}
    request["op"]="project_points";
    request["path"]=path;
   }else if(current)request["op"]="current_points";
   else if(kind=="gzc-cloud-viz-read"){
    teachingCloudVizSnapshot=null;
    request["op"]="read";
   }else{
    var snapshot=teachingCloudVizSnapshot;
    if(snapshot==null)throw new InvalidOperationException("请先读取当前 Viz 显示状态。");
    if(MessageBox.Show(window,"只更新 Viz 仿真机器人的显示姿态。请核对当前工程和目标姿态。",
     "同步 Viz 显示姿态",MessageBoxButton.OKCancel,MessageBoxImage.Information,MessageBoxResult.Cancel)!=MessageBoxResult.OK){
     PostStandardTeaching(new{kind=reply,ready=true,tool=Json.Value(snapshot,"tcp"),message="已取消显示同步。"});
     return;
    }
    teachingCloudVizSnapshot=null;
    request["op"]="sync";
    request["snapshot"]=snapshot;
    request["frame"]=Json.Str(data,"frame");
    request["joints_deg"]=Json.Value(data,"joints_deg");
    request["tcp"]=Json.Value(data,"tcp");
   }
   var result=await SceneToolProcess("cloud_teaching_viz.py",request,false,file?ExportPython():Python());
   if(!file&&!current)teachingCloudVizSnapshot=Json.Value(result,"snapshot") as Dictionary<string,object>;
   result.Remove("snapshot");
   result["kind"]=reply;
   PostStandardTeaching(result);
  }catch(Exception error){PostStandardTeaching(new{kind=reply,ready=false,message=error.GetBaseException().Message});}
  finally{teachingCloudVizBusy=false;}
 }
}
}
