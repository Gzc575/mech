using System;using System.Collections.Generic;using System.IO;using System.Linq;using System.Text;using System.Windows;using System.Windows.Controls;using System.Windows.Media;
namespace MechMindExportTool {public partial class Tool {
 Button ioQuickEnable;TextBlock ioQuickStatus;readonly object ioAuditLock=new object();string ioAuditLast="";DateTime ioAuditLastAt=DateTime.MinValue;string ioAuditFailure="";
 string IoAuditPath{get{return GzcStorage.LogPath("IO操作记录.jsonl");}}
 void InitIoWriteDiagnostics(){
  var search=I<TextBox>("SignalSearch");var row=search.Parent as Panel;if(row==null)return;
  ioQuickEnable=Reg("IoQuickEnable",ActionButton("开启手动使能",()=>RequestManualEnable(!manualArmed)));ioQuickEnable.IsEnabled=false;ioQuickEnable.ToolTip="与上方手动使能共用状态及空闲计时；只解锁手动操作，不发送 DO。";row.Children.Add(ioQuickEnable);
  ioQuickStatus=Reg("IoQuickStatus",new TextBlock{Text="手动已锁定",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6,0,10,5),Foreground=GzcTheme.Brush("Foreground","#8D6728")});row.Children.Add(ioQuickStatus);
  var records=Reg("IoAuditOpen",ActionButton("操作记录",ShowIoWriteDiagnostics));row.Children.Add(records);
 }
 static IoChannel IoClickChannel(RoutedEventArgs e,DependencyObject host){
  foreach(var root in new[]{e.OriginalSource as DependencyObject,e.Source as DependencyObject}){
   for(var node=root;node!=null&&node!=host;){var element=node as FrameworkElement;if(element!=null&&element.DataContext is IoChannel)return (IoChannel)element.DataContext;try{node=node is Visual||node is System.Windows.Media.Media3D.Visual3D?VisualTreeHelper.GetParent(node):LogicalTreeHelper.GetParent(node);}catch{break;}}
  }
  return null;
 }
 void RefreshQuickManual(bool usable){if(ioQuickEnable==null)return;ioQuickEnable.IsEnabled=usable&&!manualEnablePending;string label=manualEnablePending?"正在处理使能…":manualArmed?"锁定手动控制":"开启手动使能";if(Convert.ToString(ioQuickEnable.Content)!=label)ioQuickEnable.Content=label;}
 void QuickManualTick(double remaining){if(ioQuickStatus==null)return;string text=!connected?"IO 未连接":!ioHealthy?"无有效读回":running?"流程执行中":manualWritePending?"等待读回确认":manualEnablePending?"使能申请中":manualArmed?"使能剩余 "+remaining.ToString("0.0",SI)+" 秒":"手动已锁定 · 点击使能后操作 DO";if(ioQuickStatus.Text!=text)ioQuickStatus.Text=text;}
 void IoAudit(string kind,string summary,object details=null){
  try{string context=PanelContext;string raw=Json.Write(new{time=DateTime.Now.ToString("o"),version="3.30.0.0",kind=kind,summary=summary,context=context,connected=connected,io_healthy=ioHealthy,manual_enabled=manualArmed,port_space=panelPortSpace,details=details});string signature=kind+summary;
   lock(ioAuditLock){if(signature==ioAuditLast&&(DateTime.Now-ioAuditLastAt).TotalSeconds<1)return;ioAuditLast=signature;ioAuditLastAt=DateTime.Now;Directory.CreateDirectory(settingsFolder);string path=IoAuditPath;if(File.Exists(path)&&new FileInfo(path).Length>2*1024*1024){string previous=path+".previous";if(File.Exists(previous))File.Delete(previous);File.Move(path,previous);}File.AppendAllText(path,raw+Environment.NewLine,new UTF8Encoding(false));}
  }catch(Exception ex){ioAuditFailure=ex.Message;}
 }
 void IoAuditPacket(Dictionary<string,object> ev){
  string type=Json.Str(ev,"type");if(!new[]{"connected","io_mapping","manual_status","manual_write","manual_result","manual_error","error","io_error","disconnected"}.Contains(type))return;
  string summary=Json.Str(ev,"message");if(type=="connected")summary="IO 连接："+Json.Str(ev,"mode")+" · DI "+Json.Num(ev,"di_length")+" / DO "+Json.Num(ev,"do_length");else if(type=="io_mapping")summary="编号来源："+Json.Str(ev,"port_space","plc")+" · "+Json.Str(ev,"path");else if(type=="manual_write"||type=="manual_result")summary=(type=="manual_write"?"写入返回":"最终读回")+" · "+(Json.Bool(ev,"confirmed")?"已确认":"未确认")+" · 传输 DO"+Json.Num(ev,"port")+" 目标 "+Json.Str(ev,"requested")+" / 读回 "+(Json.Value(ev,"actual")==null?"—":Json.Str(ev,"actual"))+" · "+summary;
  IoAudit(type,summary,ev);
 }
 void ShowIoWriteDiagnostics(){
  var content=new Grid{Margin=new Thickness(18)};content.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});content.RowDefinitions.Add(new RowDefinition());content.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});var intro=SLText("操作记录：区分未发送、已发送和设备读回。查看记录不会重发或改变输出。");content.Children.Add(intro);var box=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,FontFamily=new FontFamily("Consolas"),Margin=new Thickness(0,8,0,8)};Grid.SetRow(box,1);content.Children.Add(box);string raw="";
  Action refresh=()=>{try{raw=File.Exists(IoAuditPath)?File.ReadAllText(IoAuditPath,Encoding.UTF8):"";var rows=new List<string>();foreach(string line in raw.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).Reverse().Take(120)){try{var r=Json.Read(line);rows.Add(Json.Str(r,"time")+"\n"+Json.Str(r,"summary")+"\n来源："+Json.Str(r,"context")+" · 编号："+Json.Str(r,"port_space")+"\n");}catch{}}box.Text=rows.Count==0?"尚无操作记录。未使能时点击 DO 也会记录未发送的原因。":String.Join("\n",rows);if(ioAuditFailure.Length>0)box.Text+="\n记录文件写入失败："+ioAuditFailure;}catch(Exception ex){box.Text=ex.Message;}};
  var bottom=new WrapPanel();Grid.SetRow(bottom,2);content.Children.Add(bottom);bottom.Children.Add(SLButton("刷新",refresh));bottom.Children.Add(SLButton("复制完整原始记录",()=>Clipboard.SetText(raw)));bottom.Children.Add(SLText(IoAuditPath));refresh();var dialog=new Window{Title="MECH-GZC · IO 操作记录",Width=1000,Height=680,MinWidth=750,MinHeight=450,Content=content,Background=GzcTheme.Brush("Background","#F2F5FA"),WindowStartupLocation=WindowStartupLocation.CenterOwner};if(window.IsVisible)dialog.Owner=window;dialog.Resources.MergedDictionaries.Add(window.Resources);dialog.ShowDialog();
 }
}}
