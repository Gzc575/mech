using System;using System.Collections.Generic;using System.Collections.ObjectModel;using System.Globalization;using System.IO;using System.Linq;using System.Text;using System.Windows;using System.Windows.Controls;
namespace MechMindExportTool {
public sealed class GzcUiIssue {
 public DateTime Time=DateTime.Now;public string Key,Area,Title,Advice,Raw,Context;public int Count=1;
 public override string ToString(){return Time.ToString("HH:mm:ss")+" · "+Area+" · "+Title+(Count>1?" ×"+Count:"");}
 public static bool LooksLikeError(string text){string s=(text??"").ToLowerInvariant();return new[]{"exception","traceback","statuscode","connection refused","unavailable:","codec can't decode","failed to","相机错误","未完成：","失败：","出错","异常","缺少","未找到","无效"}.Any(s.Contains);}
 public static GzcUiIssue Parse(string text,string area){var raw=text??"";string s=raw.ToLowerInvariant(),title=raw.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()??"操作未完成",advice="查看完整诊断，核对当前配置后再操作。";
  if(s.Contains("connected by another")||s.Contains("connected by other")){title="相机正被其他程序占用";advice="结束占用这台相机的采集连接，再手动拍照。";}
  else if(s.Contains("connection refused")||s.Contains("statuscode.unavailable")||s.Contains("failed to connect to all addresses")){title="连接服务未响应";advice="核对对应软件是否已启动、服务端口及连接地址，然后手动重新连接。";}
  else if(s.Contains("codec can't decode")||s.Contains("invalid start byte")){title="文件格式或编码不匹配";advice="核对文件类型；.vis / .viz 应通过工程入口读取，不按普通文本解析。";}
  else if(s.Contains("timeout")||s.Contains("timed out")||s.Contains("超时")){title="操作等待超时";advice="先检查实际读回和通信状态，再决定是否重试；本软件不自动重发动作。";}
  else if(s.Contains("filenotfound")||s.Contains("no such file")||s.Contains("找不到")||s.Contains("未找到")||s.Contains("缺少")){advice="核对当前工程和文件来源；导出依赖可在列表中选择替代路径。";}
  title=System.Text.RegularExpressions.Regex.Replace(title,@"^[\w.]+Exception:\s*","");if(title.Length>160)title=title.Substring(0,160)+"…";return new GzcUiIssue{Area=area,Title=title,Advice=advice,Raw=raw};
 }
}
public partial class Tool {
 const string VizFailureArea="Viz / Vision";
 readonly ObservableCollection<GzcUiIssue> uiIssues=new ObservableCollection<GzcUiIssue>();
 Button diagnosticsButton;
 bool diagnosticsReady;
 string vizFailureStatus="";
 TextBlock vizFailureStatusLabel;
 void InitUiDiagnostics(){diagnosticsReady=true;var main=E<Grid>("MainLayout");var bar=main.Children.OfType<DockPanel>().FirstOrDefault(x=>Grid.GetColumn(x)==1&&Grid.GetRow(x)==0);if(bar==null)return;var controls=bar.Children.OfType<StackPanel>().FirstOrDefault();if(controls==null)return;diagnosticsButton=SLButton("诊断",ShowUiDiagnostics);diagnosticsButton.ToolTip="查看错误原因、所在页面和完整诊断；不会触发重试或设备动作。";controls.Children.Insert(0,diagnosticsButton);RestoreVizFailureDiagnostics();}
 string UiContext(string area){if(area=="IO")return "方案："+E<TextBox>("Solution").Text+"\nIO 配置："+I<TextBox>("ConfigPath").Text;if(area=="场景定位")return "Vision 工程："+sceneVisionPath+"\n物体："+(sceneEntry==null?"未选择":sceneEntry.name);if(area=="机器人")return "Viz 来源："+liveProject+"\n独立预览来源："+robotSourceProject;return "方案："+E<TextBox>("Solution").Text;}
 GzcUiIssue RecordUiIssue(string text,string area){var existing=uiIssues.FirstOrDefault();if(existing!=null&&existing.Raw==text&&existing.Area==area&&(DateTime.Now-existing.Time).TotalSeconds<10){existing.Count++;existing.Time=DateTime.Now;uiIssues[0]=existing;return existing;}var issue=GzcUiIssue.Parse(text,area);try{issue.Context=UiContext(area);}catch{issue.Context="";}AddUiIssue(issue,true);return issue;}
 void AddUiIssue(GzcUiIssue issue,bool persist){
  uiIssues.Insert(0,issue);
  if(uiIssues.Count>100)uiIssues.RemoveAt(uiIssues.Count-1);
  if(diagnosticsButton!=null)diagnosticsButton.Content="诊断 · "+uiIssues.Count;
  if(!persist)return;
  try{
   string path=GzcStorage.LogPath("ui_diagnostics.jsonl");
   if(File.Exists(path)&&new FileInfo(path).Length>2097152)File.WriteAllText(path,"",new UTF8Encoding(false));
   File.AppendAllText(path,Json.Write(new{key=issue.Key,time=issue.Time.ToString("o"),area=issue.Area,title=issue.Title,advice=issue.Advice,context=issue.Context,detail=issue.Raw})+"\n",new UTF8Encoding(false));
  }catch(IOException){}catch(UnauthorizedAccessException){}
 }
 void RestoreVizFailureDiagnostics(){
  try{
   string path=GzcStorage.LogPath("ui_diagnostics.jsonl");
   if(!File.Exists(path)||new FileInfo(path).Length>4194304)return;
   foreach(string line in File.ReadLines(path))
    if(line.Contains(VizFailureArea)){
     Dictionary<string,object> row;
     try{row=Json.Read(line);}catch(ArgumentException){continue;}catch(InvalidOperationException){continue;}
     if(Json.Str(row,"area")!=VizFailureArea)continue;
     string key=Json.Str(row,"key");
     if(key.Length==0||uiIssues.Any(item=>item.Key==key))continue;
     AddUiIssue(new GzcUiIssue{Key=key,Area=VizFailureArea,Title=Json.Str(row,"title"),Raw=Json.Str(row,"detail"),
        Context=Json.Str(row,"context"),Time=VizDiagnosticTime(row)},false);
    }
  }catch(IOException){}catch(UnauthorizedAccessException){}
 }
 static DateTime VizDiagnosticTime(Dictionary<string,object> row){
  DateTimeOffset stamp;
  return DateTimeOffset.TryParse(Json.Str(row,"time"),CultureInfo.InvariantCulture,DateTimeStyles.None,out stamp)?stamp.LocalDateTime:DateTime.Now;
 }
 void AcceptVizFailureDiagnostics(Dictionary<string,object> data){
  vizFailureStatus=Json.Str(data,"message");
  if(vizFailureStatusLabel!=null)vizFailureStatusLabel.Text=VizDiagnosticsStatus();
  foreach(var row in Json.Rows(Json.Value(data,"issues"))){
   string key=Json.Str(row,"key");
   if(key.Length==0||uiIssues.Any(item=>item.Key==key))continue;
   AddUiIssue(new GzcUiIssue{Key=key,Area=VizFailureArea,Title=Json.Str(row,"title"),Raw=Json.Str(row,"detail"),
        Context="Viz 工程："+Json.Str(row,"project"),Time=VizDiagnosticTime(row)},true);
  }
 }
 string VizDiagnosticsStatus(){return !liveConnected?"连接实时 Viz 后读取规划历史和运行日志。":vizFailureStatus.Length==0?"正在监测当前 Viz 与 Vision 的失败记录。":vizFailureStatus;}
 void UiStatus(TextBlock target,string text,string area,bool error=false){if(target==null)return;if(!diagnosticsReady){target.Text=text;return;}if(error||GzcUiIssue.LooksLikeError(text)){var issue=RecordUiIssue(text,area);target.Text=issue.Title+"\n"+issue.Advice;target.ToolTip="原始提示：\n"+issue.Raw+"\n\n完整内容可在右上角“诊断”查看和复制。";}else{target.Text=text;target.ToolTip=null;}}
 void ShowUiDiagnostics(){
  var panel=new StackPanel();
  panel.Children.Add(SLText("操作诊断",true));
  vizFailureStatusLabel=SLText(VizDiagnosticsStatus());
  panel.Children.Add(vizFailureStatusLabel);
  var list=new ListBox{Height=200,ItemsSource=uiIssues,Margin=new Thickness(0,8,0,12)};
  panel.Children.Add(list);
  var details=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MinHeight=230,MaxHeight=360};
  panel.Children.Add(details);
  Window dialog=null;
  Action draw=()=>{
   var item=list.SelectedItem as GzcUiIssue;
   details.Text=item==null?"当前没有错误记录。":item.Title+"\n"+(item.Advice??"")+"\n"+item.Context+"\n\n"+item.Raw;
  };
  list.SelectionChanged+=(s,e)=>draw();
  if(list.Items.Count>0)list.SelectedIndex=0;else draw();
  System.Collections.Specialized.NotifyCollectionChangedEventHandler onRecord=(s,e)=>{if(list.SelectedItem==null&&list.Items.Count>0)list.SelectedIndex=0;};
  uiIssues.CollectionChanged+=onRecord;
  var buttons=new WrapPanel{Margin=new Thickness(0,10,0,0)};
  buttons.Children.Add(SLButton("复制完整诊断",()=>Clipboard.SetText(details.Text)));
  buttons.Children.Add(SLButton("连接诊断",()=>ShowStationDiagnostics(dialog)));
  buttons.Children.Add(SLButton("前往对应页面",()=>{
   var item=list.SelectedItem as GzcUiIssue;
   if(item==null)return;
   dialog.Close();
   SetupJump(item.Area=="IO"?"NavIo":item.Area=="场景定位"?"NavSceneLocator":item.Area=="机器人"||item.Area==VizFailureArea?"NavRobotPose":"NavExport");
  }));
  panel.Children.Add(buttons);
  dialog=SceneDialog("MECH-GZC · 诊断",panel);
  dialog.Closed+=(s,e)=>{uiIssues.CollectionChanged-=onRecord;vizFailureStatusLabel=null;};
  dialog.ShowDialog();
 }
}}
