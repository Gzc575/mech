using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace MechMindExportTool {public partial class Tool {
 class VirtualDateChoice {public string name;public double bytes;public CheckBox selected;public RadioButton primary;public HashSet<string> frameKeys;public double frameBytes;public TextBlock frameSummary;}
 class VirtualProjectChoice {public string name;public CheckBox selected;public List<VirtualDateChoice> dates=new List<VirtualDateChoice>();}
 readonly List<VirtualProjectChoice> virtualProjects=new List<VirtualProjectChoice>();string virtualSource="";bool virtualSync;int virtualCatalogEpoch;Process virtualCatalogWorker;
 void InitVirtualProjectExport(){
  E<Button>("LoadVirtualProjects").Click+=(s,e)=>LoadVirtualProjectCatalog();
  E<TextBox>("Solution").TextChanged+=(s,e)=>{virtualCatalogEpoch++;virtualSource="";virtualProjects.Clear();E<TreeView>("VirtualProjectsTree").Items.Clear();E<TextBlock>("VirtualSelectionSummary").Text="方案已更换，请重新读取工程与日期。";};
  window.Closing+=(s,e)=>{if(virtualCatalogWorker!=null)try{if(!virtualCatalogWorker.HasExited)virtualCatalogWorker.Kill();}catch{}};
 }
 async void LoadVirtualProjectCatalog(){
  if(virtualCatalogWorker!=null)return;string source=E<TextBox>("Solution").Text.Trim().Trim('"');if(source.Length==0){E<TextBlock>("VirtualSelectionSummary").Text="请先选择方案。";return;}
  int epoch=++virtualCatalogEpoch;E<Button>("LoadVirtualProjects").IsEnabled=false;E<TextBlock>("VirtualSelectionSummary").Text="正在读取工程及日期大小…";
  try{
   var info=new ProcessStartInfo(ExportPython(),"-I -X utf8 -B "+Quote(Path.Combine(home,"程序","virtual_project_export.py"))+" "+Quote(source)){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8,WorkingDirectory=home};
   var process=new Process{StartInfo=info};virtualCatalogWorker=process;Dictionary<string,object> data=null;
   try{process.Start();var errors=process.StandardError.ReadToEndAsync();string line;while((line=await process.StandardOutput.ReadLineAsync())!=null){try{data=Json.Read(line.TrimStart('\ufeff'));}catch{}}await Task.Run(()=>process.WaitForExit());string error=await errors;if(epoch!=virtualCatalogEpoch)return;if(data==null)throw new Exception("读取工程失败："+error);if(Json.Str(data,"type")=="error")throw new Exception(Json.Str(data,"message"));if(process.ExitCode!=0)throw new Exception("读取工程未完成。"+error);RenderVirtualCatalog(data);}finally{virtualCatalogWorker=null;process.Dispose();}
  }catch(Exception ex){if(epoch==virtualCatalogEpoch)E<TextBlock>("VirtualSelectionSummary").Text="未读取："+ex.GetBaseException().Message;}finally{E<Button>("LoadVirtualProjects").IsEnabled=true;}
 }
 void RenderVirtualCatalog(Dictionary<string,object> data){
  virtualSync=true;virtualProjects.Clear();var tree=E<TreeView>("VirtualProjectsTree");tree.Items.Clear();virtualSource=Json.Str(data,"source");
  foreach(var row in Json.Rows(Json.Value(data,"projects"))){
   var project=new VirtualProjectChoice{name=Json.Str(row,"name")};virtualProjects.Add(project);var header=new StackPanel();project.selected=new CheckBox{Content=Json.Num(row,"index").ToString("0")+"  "+project.name,Margin=new Thickness(4,8,0,4)};header.Children.Add(project.selected);string error=Json.Str(row,"error");if(error.Length>0)header.Children.Add(new TextBlock{Text=error,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(25,0,0,7)});var node=new TreeViewItem{Header=header,IsExpanded=false};tree.Items.Add(node);
   string group="VirtualDefault_"+Guid.NewGuid().ToString("N");
   foreach(var date in Json.Rows(Json.Value(row,"dates"))){var choice=new VirtualDateChoice{name=Json.Str(date,"name"),bytes=Json.Num(date,"bytes")};project.dates.Add(choice);var line=new StackPanel{Orientation=Orientation.Horizontal};choice.selected=new CheckBox{Content=choice.name+"   "+ExportSize(choice.bytes)+" · "+Json.Num(date,"files").ToString("N0")+" 文件",Margin=new Thickness(4,5,22,5)};choice.primary=new RadioButton{Content="默认回放",GroupName=group,IsEnabled=false,VerticalAlignment=VerticalAlignment.Center};line.Children.Add(choice.selected);line.Children.Add(choice.primary);choice.frameSummary=new TextBlock{Text="整天数据",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,5,0)};line.Children.Add(choice.frameSummary);var frameButton=SLButton("挑选帧",()=>OpenVirtualFrames(project,choice));frameButton.Margin=new Thickness(5,0,0,0);line.Children.Add(frameButton);node.Items.Add(new TreeViewItem{Header=line,Focusable=false});
    choice.selected.Checked+=(s,e)=>{if(virtualSync)return;virtualSync=true;project.selected.IsChecked=true;choice.primary.IsEnabled=true;if(!project.dates.Any(x=>x.primary.IsChecked==true))choice.primary.IsChecked=true;virtualSync=false;RefreshVirtualSelection();};
    choice.selected.Unchecked+=(s,e)=>{if(virtualSync)return;virtualSync=true;choice.primary.IsEnabled=false;choice.primary.IsChecked=false;if(!project.dates.Any(x=>x.primary.IsChecked==true)){var next=project.dates.FirstOrDefault(x=>x.selected.IsChecked==true);if(next!=null)next.primary.IsChecked=true;}virtualSync=false;RefreshVirtualSelection();};choice.primary.Checked+=(s,e)=>{if(!virtualSync)RefreshVirtualSelection();};
   }
   if(project.dates.Count==0){project.selected.IsEnabled=false;node.Items.Add(new TextBlock{Text="data 中没有可选日期文件夹。",Margin=new Thickness(8)});}
   project.selected.Checked+=(s,e)=>{if(virtualSync)return;virtualSync=true;node.IsExpanded=true;if(!project.dates.Any(x=>x.selected.IsChecked==true)){var first=project.dates.FirstOrDefault();if(first!=null){first.selected.IsChecked=true;first.primary.IsEnabled=true;first.primary.IsChecked=true;}}virtualSync=false;RefreshVirtualSelection();};project.selected.Unchecked+=(s,e)=>{if(!virtualSync)RefreshVirtualSelection();};
  }
  virtualSync=false;RefreshVirtualSelection();
 }
 void RefreshVirtualSelection(){var projects=virtualProjects.Where(x=>x.selected.IsChecked==true).ToList();var dates=projects.SelectMany(x=>x.dates.Where(d=>d.selected.IsChecked==true)).ToList();E<TextBlock>("VirtualSelectionSummary").Text="已选 "+projects.Count+" 个工程 · "+dates.Count+" 个日期 · 数据 "+ExportSize(dates.Sum(x=>x.frameKeys==null?x.bytes:x.frameBytes))+"（共享标定、脚本与模型另计）";}
 object[] SelectedVirtualProjects(){
  if(CurrentSolutionProfile!="virtual"||CurrentExportMode=="logs")return new object[0];
  if(!SameSource(virtualSource,E<TextBox>("Solution").Text))throw new Exception("请先读取当前方案的工程与日期。");var selected=virtualProjects.Where(x=>x.selected.IsChecked==true).ToList();if(selected.Count==0)throw new Exception("请勾选至少一个 Vision 工程。");
  return selected.Select(p=>{var dates=p.dates.Where(d=>d.selected.IsChecked==true).ToList();var primary=dates.FirstOrDefault(d=>d.primary.IsChecked==true);if(dates.Count==0||primary==null)throw new Exception("请为“"+p.name+"”选择日期和默认回放日期。");return (object)new{name=p.name,dates=dates.Select(d=>d.name).ToArray(),default_date=primary.name,frames=VirtualFrameSelections(p)};}).ToArray();
 }
}}
