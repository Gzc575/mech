using System;using System.Collections.Generic;using System.Diagnostics;using System.IO;using System.Linq;using System.Text;using System.Text.RegularExpressions;using System.Threading.Tasks;using System.Windows;using System.Windows.Controls;
namespace MechMindExportTool {public partial class Tool {
 class SolutionDataDate {public string Name;public double Bytes;public CheckBox Selected;}
 class SolutionDataProject {public string Name;public List<SolutionDataDate> Dates=new List<SolutionDataDate>();}
 readonly List<SolutionDataProject> solutionDataProjects=new List<SolutionDataProject>();string solutionDataSource="";int solutionDataEpoch;Process solutionDataWorker;bool solutionDataBulk;
 void InitOrdinarySolutionData(){
  E<CheckBox>("IncludeSolutionData").Checked+=(s,e)=>{RefreshOrdinaryDataVisibility();if(!SameSource(solutionDataSource,E<TextBox>("Solution").Text))LoadOrdinaryDataCatalog();};E<CheckBox>("IncludeSolutionData").Unchecked+=(s,e)=>RefreshOrdinaryDataVisibility();
  E<Button>("LoadSolutionData").Click+=(s,e)=>LoadOrdinaryDataCatalog();E<Button>("PickSolutionDataDay").Click+=(s,e)=>PickOrdinaryDataDay();E<Button>("ClearSolutionData").Click+=(s,e)=>{solutionDataBulk=true;foreach(var d in solutionDataProjects.SelectMany(p=>p.Dates))d.Selected.IsChecked=false;solutionDataBulk=false;RefreshOrdinaryDataSummary();};
  E<TextBox>("Solution").TextChanged+=(s,e)=>{solutionDataEpoch++;solutionDataSource="";solutionDataProjects.Clear();E<TreeView>("SolutionDataTree").Items.Clear();E<TextBlock>("SolutionDataSummary").Text="方案已更换，请刷新工程与日期。";};
  window.Closing+=(s,e)=>{if(solutionDataWorker!=null)try{if(!solutionDataWorker.HasExited)solutionDataWorker.Kill();}catch{}};
 }
 void RefreshOrdinaryDataVisibility(){bool ordinary=CurrentSolutionProfile!="virtual"&&CurrentSolutionProfile!="runtime_no_data";E<UIElement>("OrdinaryDataSection").Visibility=ordinary?Visibility.Visible:Visibility.Collapsed;E<UIElement>("SolutionDataPanel").Visibility=ordinary&&E<CheckBox>("IncludeSolutionData").IsChecked==true?Visibility.Visible:Visibility.Collapsed;}
 async void LoadOrdinaryDataCatalog(){
  if(solutionDataWorker!=null)return;string source=E<TextBox>("Solution").Text.Trim().Trim('"');if(source.Length==0){E<TextBlock>("SolutionDataSummary").Text="请先选择方案。";return;}
  int epoch=++solutionDataEpoch;E<Button>("LoadSolutionData").IsEnabled=false;E<TextBlock>("SolutionDataSummary").Text="正在读取各工程 data 日期与大小…";
  try{
   var info=new ProcessStartInfo(ExportPython(),"-I -X utf8 -B "+Quote(Path.Combine(home,"程序","virtual_project_export.py"))+" "+Quote(source)+" --data-only"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8,WorkingDirectory=home};
   var process=new Process{StartInfo=info};solutionDataWorker=process;Dictionary<string,object> data=null;
   try{process.Start();var errorTask=process.StandardError.ReadToEndAsync();string line;while((line=await process.StandardOutput.ReadLineAsync())!=null){try{data=Json.Read(line.TrimStart('\ufeff'));}catch{}}await Task.Run(()=>process.WaitForExit());string error=await errorTask;if(epoch!=solutionDataEpoch)return;if(data==null||process.ExitCode!=0||Json.Str(data,"type")=="error")throw new Exception(data==null?error:Json.Str(data,"message"));RenderOrdinaryDataCatalog(data);}finally{solutionDataWorker=null;process.Dispose();}
  }catch(Exception ex){if(epoch==solutionDataEpoch)E<TextBlock>("SolutionDataSummary").Text="读取未完成："+ex.GetBaseException().Message;}finally{E<Button>("LoadSolutionData").IsEnabled=true;}
 }
 void RenderOrdinaryDataCatalog(Dictionary<string,object> data){
  solutionDataProjects.Clear();solutionDataSource=Json.Str(data,"source");var tree=E<TreeView>("SolutionDataTree");tree.Items.Clear();
  foreach(var row in Json.Rows(Json.Value(data,"projects"))){var p=new SolutionDataProject{Name=Json.Str(row,"name")};solutionDataProjects.Add(p);var item=new TreeViewItem{Header=Json.Num(row,"index").ToString("0")+"  "+p.Name,IsExpanded=true};tree.Items.Add(item);
   foreach(var rowDate in Json.Rows(Json.Value(row,"dates"))){var d=new SolutionDataDate{Name=Json.Str(rowDate,"name"),Bytes=Json.Num(rowDate,"bytes")};d.Selected=new CheckBox{Content=d.Name+"   "+ExportSize(d.Bytes)+" · "+Json.Num(rowDate,"files").ToString("N0")+" 文件",Margin=new Thickness(6,5,10,5)};p.Dates.Add(d);d.Selected.Checked+=(s,e)=>{if(!solutionDataBulk)RefreshOrdinaryDataSummary();};d.Selected.Unchecked+=(s,e)=>{if(!solutionDataBulk)RefreshOrdinaryDataSummary();};item.Items.Add(new TreeViewItem{Header=d.Selected,Focusable=false});}
   if(p.Dates.Count==0)item.Items.Add(new TextBlock{Text=Json.Str(row,"error").Length>0?Json.Str(row,"error"):"data 中没有日期文件夹。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(8)});
  }RefreshOrdinaryDataSummary();
 }
 void PickOrdinaryDataDay(){var date=E<DatePicker>("SolutionDataDay").SelectedDate;if(!date.HasValue){E<TextBlock>("SolutionDataSummary").Text="先选择一天，再点击勾选。";return;}string key=date.Value.ToString("yyyyMMdd");int count=0;solutionDataBulk=true;foreach(var d in solutionDataProjects.SelectMany(p=>p.Dates))if(Regex.Replace(d.Name,"[^0-9]","")==key){d.Selected.IsChecked=true;count++;}solutionDataBulk=false;RefreshOrdinaryDataSummary();if(count==0)E<TextBlock>("SolutionDataSummary").Text+=" · 各工程没有这一天的数据";}
 void RefreshOrdinaryDataSummary(){var selected=solutionDataProjects.Where(p=>p.Dates.Any(d=>d.Selected.IsChecked==true)).ToList();var dates=selected.SelectMany(p=>p.Dates.Where(d=>d.Selected.IsChecked==true)).ToList();E<TextBlock>("SolutionDataSummary").Text="已选 "+selected.Count+" 个工程 · "+dates.Count+" 个日期 · data "+ExportSize(dates.Sum(d=>d.Bytes))+"；未选日期不带。";}
 object[] SelectedOrdinaryData(){
  if(CurrentExportMode=="logs"||CurrentSolutionProfile=="virtual"||CurrentSolutionProfile=="runtime_no_data"||E<CheckBox>("IncludeSolutionData").IsChecked!=true)return new object[0];
  if(!SameSource(solutionDataSource,E<TextBox>("Solution").Text))throw new Exception("请先读取当前方案的 data 日期。");
  var rows=solutionDataProjects.Where(p=>p.Dates.Any(d=>d.Selected.IsChecked==true)).Select(p=>(object)new{name=p.Name,dates=p.Dates.Where(d=>d.Selected.IsChecked==true).Select(d=>d.Name).ToArray()}).ToArray();if(rows.Length==0)throw new Exception("已选择附带 data，请勾选至少一个日期；不需要 data 时可取消勾选。");return rows;
 }
 void AddOrdinaryDataPreview(Panel body,Dictionary<string,object> report){
  if(!Json.Bool(report,"data_filter_active"))return;var rows=Json.Rows(Json.Value(report,"data_selection"));body.Children.Add(new TextBlock{Text=rows.Count==0?"采集 data：不带":"采集 data："+rows.Count+" 个工程 · "+Json.Num(report,"data_file_count").ToString("N0")+" 文件 · "+ExportSize(Json.Num(report,"data_bytes")),FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,8)});
  foreach(var row in rows){var dates=Json.Value(row,"dates") as System.Collections.IEnumerable;body.Children.Add(new TextBlock{Text=Json.Str(row,"name")+"："+(dates==null?"":String.Join("、",dates.Cast<object>().Select(x=>Convert.ToString(x)).ToArray())),TextWrapping=TextWrapping.Wrap});}
  var omitted=Json.Rows(Json.Value(report,"data_excluded_references"));if(omitted.Count>0)body.Children.Add(new Expander{Header="有 "+omitted.Count+" 处工程引用的 data 未选，相关回放可能缺少输入；查看明细",Margin=new Thickness(0,8,0,12),Content=new TextBlock{Text=String.Join("\n\n",omitted.Select(r=>Json.Str(r,"project")+" / "+Json.Str(r,"file")+"\n"+Json.Str(r,"field")+"\n"+Json.Str(r,"original")).ToArray()),TextWrapping=TextWrapping.Wrap}});
 }
}}
