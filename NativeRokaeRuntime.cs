using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace MechMindExportTool {
public partial class Tool {
 readonly List<WeakReference> rlViews=new List<WeakReference>();
 string rlLastEvent="",rlRuntimeText="";
 TextBlock RokaeRuntimeLine(){
  var label=SLText(rlRuntimeText);
  label.TextWrapping=TextWrapping.Wrap;
  label.Margin=new Thickness(0,3,0,6);
  label.Visibility=rlRuntimeText.Length==0?Visibility.Collapsed:Visibility.Visible;
  rlViews.Add(new WeakReference(label));
  return label;
 }
 string RokaeFlag(Dictionary<string,object> state,string key,string yes,string no){
  return Json.Value(state,key) is bool?(Json.Bool(state,key)?yes:no):"未知";
 }
 string RefreshRokaeRuntime(){
  string summary="",message="";
  bool alarm=false;
  IoBoardView.Data feedback=null;
  bool runningRl=false;
  if(controlAdapter=="rokae_xcore"&&controlConnected){
   var state=controlLatestState;
   bool fresh=state!=null&&(DateTime.UtcNow-controlLastSample).TotalSeconds<3;
   if(!fresh)summary="珞石 · 状态已过期";
   else{
    string identity=Json.Str(state,"identity");
    string host="";
    int sep=identity.LastIndexOf('@'),port=identity.LastIndexOf(':');
    if(sep>=0&&port>sep)host=identity.Substring(sep+1,port-sep-1);
    alarm=Json.Bool(state,"alarm");
    summary="珞石 "+host+" · "+RokaeFlag(state,"running","运行中","已停止")+
     " · 伺服 "+RokaeFlag(state,"servo","ON","OFF")+" · 报警 "+RokaeFlag(state,"alarm","有","无");
    message=summary+"  |  "+(ioBoardView==null?"IO 未接入":ioBoardView.RokaeSignals(host));
    feedback=ioBoardView==null?null:ioBoardView.RokaeLiveSample;
    var pointer=Json.Value(RlSample(),"pointer") as Dictionary<string,object>;
    if(pointer!=null)message+="  |  "+Json.Str(pointer,"task")+" · "+Json.Str(pointer,"file")+" 第 "+Json.Num(pointer,"line")+" 行";
    runningRl=Json.Bool(state,"running")&&!alarm;
   }
   if(!fresh)message=summary;
  }
  string step=UpdateRokaeTrace(feedback,runningRl,summary);
  if(step.Length>0)message+="  |  "+step;
  if(rlLastEvent!=summary){
   string change=summary.Length==0?"珞石控制器已断开":summary;
   rlLastEvent=summary;
   if(standardRlRuntime!=null)UiStatus(standardRlRuntime,change,"珞石",alarm);
  }
  rlRuntimeText=message;
  for(int i=rlViews.Count-1;i>=0;i--){
   var label=rlViews[i].Target as TextBlock;
   if(label==null){rlViews.RemoveAt(i);continue;}
   if(label.Text!=message)label.Text=message;
   label.Visibility=message.Length==0?Visibility.Collapsed:Visibility.Visible;
  }
  return message;
 }
 TextBlock standardRlRuntime;
}
}
