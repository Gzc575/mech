using System;using System.Collections.Generic;using System.Diagnostics;using System.IO;using System.Linq;using System.Text;using System.Threading.Tasks;using System.Windows;using System.Windows.Controls;using System.Windows.Media;using System.Windows.Threading;
namespace MechMindExportTool {public partial class Tool {
 Process selectedObserver;int selectedEpoch,selectedRequest;long selectedObservedEvent=-1;
 Dictionary<string,object> selectedHint,selectedNext,selectedReply,selectedDisplayed,selectedLastNative,selectedLastRead;
 CheckBox selectedWatch;TextBlock selectedTitle,selectedNote;TextBox selectedValues;Button selectedCopy;
 DateTime selectedObserverSeen=DateTime.MinValue,selectedConfirmed=DateTime.MinValue,selectedRequested=DateTime.MinValue;
 bool selectedCopyAfterRefresh;DispatcherTimer selectedHealth;string selectedLine="";
 void InitSelectedPoint(){
  var content=new StackPanel{Margin=new Thickness(12,8,12,8)};var top=new DockPanel();
  selectedWatch=new CheckBox{Content="点选 Viz 定点自动取值",IsChecked=true,Margin=new Thickness(0,0,14,4),ToolTip="连接实时 Viz 后，在 Viz 点选定点即可读取完整配置值。原生事件同步，不使用文字识别，不执行步骤。"};DockPanel.SetDock(selectedWatch,Dock.Left);top.Children.Add(selectedWatch);
  selectedCopy=RPButton("复制整行",SelectedCopy);selectedCopy.IsEnabled=false;DockPanel.SetDock(selectedCopy,Dock.Right);top.Children.Add(selectedCopy);
  selectedTitle=RPText("连接实时 Viz 后，在 Viz 点选定点移动");selectedTitle.TextWrapping=TextWrapping.Wrap;top.Children.Add(selectedTitle);content.Children.Add(top);
  selectedValues=new TextBox{Name="SelectedVizPointValues",IsReadOnly=true,FontFamily=new FontFamily("Consolas"),FontSize=14,MinHeight=34,MaxHeight=72,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};content.Children.Add(selectedValues);
  selectedNote=RPText("显示所选步骤的配置目标；实时机器人位姿仍在上方单独显示。");selectedNote.FontSize=11;selectedNote.TextWrapping=TextWrapping.Wrap;content.Children.Add(selectedNote);
  var border=new Border{Child=content,Margin=new Thickness(0,0,0,8),CornerRadius=new CornerRadius(8),BorderThickness=new Thickness(1),BorderBrush=GzcTheme.Brush("BorderBrush","#CBD8E6"),Background=GzcTheme.Brush("Background","#F5F8FC")};
  robotPage.RowDefinitions.Insert(2,new RowDefinition{Height=GridLength.Auto});foreach(var child in robotPage.Children.Cast<UIElement>().Where(c=>Grid.GetRow(c)>=2).ToList())Grid.SetRow(child,Grid.GetRow(child)+1);Grid.SetRow(border,2);robotPage.Children.Add(border);
  selectedWatch.Click+=(s,e)=>{if(selectedWatch.IsChecked==true&&liveConnected)SelectedStart(robotSourcePid);else SelectedStop();};
  selectedHealth=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};selectedHealth.Tick+=(s,e)=>{if(selectedObserver!=null&&(DateTime.UtcNow-selectedObserverSeen).TotalSeconds>(livePointsOnly?15:8)){SelectedStop();SelectedClear("点选同步已暂停","Viz 原生界面读取响应超时。可取消再勾选点选同步以重试。");}};
 }
 void SelectedClear(string title,string note){selectedDisplayed=selectedReply=null;selectedLine="";selectedCopy.IsEnabled=false;selectedValues.Text="";selectedTitle.Text=title;selectedNote.Text=note;}
 void SelectedStop(){selectedEpoch++;selectedRequest++;selectedNext=selectedHint=selectedReply=null;selectedCopyAfterRefresh=false;selectedHealth.Stop();var p=selectedObserver;selectedObserver=null;if(p!=null)Task.Run(()=>{try{p.StandardInput.WriteLine("exit");p.StandardInput.Flush();if(!p.WaitForExit(1500))p.Kill();}catch{}finally{p.Dispose();}});SelectedClear("点选同步未连接","连接实时 Viz 后，在 Viz 点选定点移动。");}
 void SelectedStart(int sourcePid){SelectedStop();if(selectedWatch.IsChecked!=true)return;try{
  string path=Path.Combine(home,"程序","VizNativeSelection.exe");if(!File.Exists(path))throw new Exception("缺少原生点选读取组件，请完整解压新版本。");var source=Process.GetProcessById(sourcePid);long ticks=source.StartTime.ToUniversalTime().Ticks;
  int epoch=selectedEpoch;var info=new ProcessStartInfo(path,sourcePid+" "+ticks+(livePointsOnly?" --stock-point":"")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8,WorkingDirectory=home};
  var p=new Process{StartInfo=info};p.Start();selectedObserver=p;selectedObserverSeen=DateTime.UtcNow;selectedObservedEvent=-1;selectedHealth.Start();SelectedClear("正在连接原生点选事件…","不启动计算副本，不执行 Viz 定点。");
  Task.Run(async()=>{var error=p.StandardError.ReadToEndAsync();try{string line;while((line=await p.StandardOutput.ReadLineAsync())!=null){Dictionary<string,object> data;try{data=Json.Read(line);}catch{continue;}OnUi(()=>{if(epoch==selectedEpoch)SelectedEvent(data);});}p.WaitForExit();var reason=await error;OnUi(()=>{if(epoch==selectedEpoch){SelectedStop();SelectedClear("点选同步已结束",reason.Length>0?reason:"请重新连接实时 Viz。");}});}catch(Exception ex){OnUi(()=>{if(epoch==selectedEpoch){SelectedStop();SelectedClear("点选同步已暂停",ex.GetBaseException().Message);}});}});
 }catch(Exception ex){SelectedClear("点选同步不可用",ex.GetBaseException().Message);}}
 static bool SelectedSame(Dictionary<string,object> a,Dictionary<string,object> b){return a!=null&&b!=null&&Json.Num(a,"revision")==Json.Num(b,"revision")&&Json.Num(a,"pid")==Json.Num(b,"pid")&&Json.Num(a,"task_number")==Json.Num(b,"task_number")&&Json.Str(a,"name")==Json.Str(b,"name");}
 static string SelectedJson(object value){var result=new StringBuilder();foreach(char c in Json.Write(value)){if(c>127)result.Append("\\u").Append(((int)c).ToString("x4"));else result.Append(c);}return result.ToString();}
 void SelectedEvent(Dictionary<string,object> data){selectedObserverSeen=DateTime.UtcNow;string status=Json.Str(data,"status");if(status=="heartbeat")return;
  if(status=="verified"){selectedLastNative=data;
   if((int)Json.Num(data,"request_id")!=selectedRequest||selectedReply==null)return;
   var hint=Json.Value(selectedReply,"selection") as Dictionary<string,object>;if(!Json.Bool(data,"match")||!SelectedSame(hint,selectedHint)){SelectedClear("Viz 选择已变化","等待当前定点配置同步。");return;}
   SelectedShow((Dictionary<string,object>)selectedReply["result"]);selectedReply=null;
   if(selectedCopyAfterRefresh){selectedCopyAfterRefresh=false;if(selectedLine.Length>0)Clipboard.SetText(selectedLine);}return;
  }
  if(status=="selected"||status=="confirmed"){
   bool changed=!SelectedSame(data,selectedHint);selectedHint=data;selectedConfirmed=DateTime.UtcNow;long eventRevision=(long)Json.Num(data,"event_revision",-1);
   if(changed){selectedCopyAfterRefresh=false;selectedRequest++;SelectedClear("正在读取："+Json.Str(data,"name"),"从当前工程读取配置值并复核原生步骤身份…");}
   if(changed){selectedNext=data;selectedObservedEvent=eventRevision;}
   return;
  }
  if(status=="listening"){SelectedClear("请在 Viz 点选定点移动","已连接原生界面事件，等待一次点选。");return;}
  selectedRequest++;selectedNext=selectedHint=null;selectedCopyAfterRefresh=false;SelectedClear("未取得所选定点",Json.Str(data,"message","等待 Viz 原生步骤选择。"));
 }
 bool SelectedDispatch(){if(selectedNext==null||selectedObserver==null||!liveConnected)return false;var hint=selectedNext;selectedNext=null;selectedReply=null;selectedRequested=DateTime.UtcNow;int request=++selectedRequest;liveBusy=true;liveProcess.StandardInput.WriteLine(SelectedJson(new{action="selected_target",request_id=liveEpoch,selection_request_id=request,selection=hint}));liveProcess.StandardInput.Flush();return true;}
 void SelectedTarget(Dictionary<string,object> data){selectedLastRead=data;liveBusy=false;if((int)Json.Num(data,"selection_request_id")!=selectedRequest||!SelectedSame(Json.Value(data,"selection") as Dictionary<string,object>,selectedHint))return;selectedReply=data;try{var hint=(Dictionary<string,object>)data["selection"];selectedObserver.StandardInput.WriteLine(SelectedJson(new{action="verify",request_id=selectedRequest,name=Json.Str(hint,"name"),task_number=(int)Json.Num(hint,"task_number"),revision=(long)Json.Num(hint,"revision")}));selectedObserver.StandardInput.Flush();}catch(Exception ex){SelectedClear("复核未完成",ex.GetBaseException().Message);}}
 void SelectedShow(Dictionary<string,object> data){selectedDisplayed=data;string status=Json.Str(data,"status");selectedTitle.Text=Json.Str(data,"path",Json.Str(selectedHint,"name"))+" · 步骤 "+Json.Num(selectedHint,"task_number")+" · "+Json.Str(data,"semantic");selectedTitle.ToolTip=liveProject+"\n"+Json.Str(data,"guid");selectedCopy.IsEnabled=false;selectedLine="";selectedValues.Text="";
  if(status!="ready"){selectedNote.Text=Json.Str(data,"message",status);return;}
  selectedLine=RobotValueCodec.Line(Numbers(Json.Value(data,"display_values")));selectedValues.Text=selectedLine;selectedCopy.IsEnabled=true;
  var units=Json.Value(data,"units") as System.Collections.IEnumerable;string unitText=units==null?"":string.Join(" / ",units.Cast<object>().Select(x=>Convert.ToString(x)));
  bool displayed=Json.Str(data,"source")=="native_displayed_target";
  selectedNote.Text=Json.Num(data,"target_type")==0?
    (displayed?"关节目标 · Viz 界面显示精度":"关节目标 · "+unitText):
    "机器人基座坐标系 · XYZ（mm）＋ qw qx qy qz · "+Json.Str(data,"semantic")+(displayed?" · Viz 界面显示精度":"");
  selectedNote.Text+=" · 修改同一定点后可切换点选；复制时会重新读取并复核。";
  var offsets=Json.Value(data,"offsets") as Dictionary<string,object>;if(offsets!=null&&offsets.Values.Any(x=>{double v;return double.TryParse(Convert.ToString(x),out v)&&Math.Abs(v)>1e-12;}))selectedNote.Text+=" · 本步骤另有偏置，以上为偏置前的配置目标。";
 }
 void SelectedCopy(){if(!liveConnected||selectedHint==null||selectedLine.Length==0||(DateTime.UtcNow-selectedConfirmed).TotalSeconds>(livePointsOnly?8:3))throw new Exception("当前点选值已过期，请等待重新同步。");selectedCopyAfterRefresh=true;selectedCopy.IsEnabled=false;selectedNext=selectedHint;selectedNote.Text="正在读取并复核当前定点，完成后复制整行…";}
}}
