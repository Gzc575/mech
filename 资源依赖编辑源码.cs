using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace MechMindExportTool {
public class ExportSizeRow {public string Item{get;set;}public string Size{get;set;}}
public class DependencyRow : INotifyPropertyChanged {
 public event PropertyChangedEventHandler PropertyChanged;
 public string Project{get;set;}public string ProjectDetail{get;set;}public string Step{get;set;}public string File{get;set;}public string Field{get;set;}
 public string Original{get;set;}public string SourcePath{get;set;}public bool ReviewOnly{get;set;}public bool DataExcluded{get;set;}public bool ProfileOmitted{get;set;}public bool Found{get;set;}public bool CanReplace{get;set;}
 string replacement="";bool dirty;
 public string Replacement{get{return replacement;}set{value=(value??"").Trim().Trim('"');if(value==replacement)return;replacement=value;dirty=true;var h=PropertyChanged;if(h!=null){h(this,new PropertyChangedEventArgs("Replacement"));h(this,new PropertyChangedEventArgs("Status"));}}}
 public string Status{get{return dirty?"待复查":ReviewOnly?"待核对登记":DataExcluded?"data未选":ProfileOmitted?"基础省略":Found?"已找到":CanReplace?"缺失":"需处理";}}
 public void InitialReplacement(string value){replacement=value??"";dirty=false;}
}
public partial class Tool {
 readonly ObservableCollection<DependencyRow> dependencyRows=new ObservableCollection<DependencyRow>();
 ICollectionView dependencyView;string dependencySource="";bool dependencyInspectionDone;
 string exportDecisionFile,exportFailureReason="";
 public static string ExportSize(double bytes){return bytes>=1000000000?(bytes/1000000000).ToString("0.00")+" GB":bytes>=1000000?(bytes/1000000).ToString("0.00")+" MB":bytes>=1000?(bytes/1000).ToString("0.0")+" KB":bytes.ToString("0")+" 字节";}
 public static string ExportProblemText(Dictionary<string,object> report){
  var groups=Json.Rows(Json.Value(report,"grouped_problems"));if(groups.Count==0)groups=Json.Rows(Json.Value(report,"problems"));
  return string.Join("\n\n",groups.Select(row=>{
   var reasons=Json.Value(row,"reasons") as System.Collections.IEnumerable;var lines=new List<string>();if(reasons!=null&&!(reasons is string))foreach(var reason in reasons)lines.Add(Convert.ToString(reason));if(lines.Count==0)lines.Add(Json.Str(row,"reason"));
   bool missing=Json.Str(row,"kind")=="missing_dependency";string explanation=string.Join("\n",lines);if(missing){explanation=lines.FirstOrDefault()??"配置中引用的资源不存在";int separator=explanation.IndexOf('：');if(separator>=0)explanation=explanation.Substring(0,separator);}
   return (missing?"缺失资源：":"配置问题：")+Json.Str(row,"value")+"\n来源："+Json.Str(row,"file")+"（"+Json.Num(row,"count",1)+" 处引用）\n"+explanation;
  }));
 }
 void WriteExportDecision(string previewId,bool generate,bool allowMissing){
  if(string.IsNullOrEmpty(exportDecisionFile))throw new Exception("本次预览已失效，请重新开始。");
  string temp=exportDecisionFile+".tmp";File.WriteAllText(temp,Json.Write(new{preview_id=previewId,generate=generate,allow_missing_dependencies=allowMissing,force_export=allowMissing}),new UTF8Encoding(false));File.Move(temp,exportDecisionFile);
 }
 Window CreateExportPreview(Dictionary<string,object> ev){
  var preview=(Dictionary<string,object>)ev["preview"];var report=Json.Value(preview,"report") as Dictionary<string,object>??new Dictionary<string,object>();
  bool blocked=Json.Rows(Json.Value(report,"blocking_errors")).Count>0,missing=Json.Rows(Json.Value(report,"missing_dependencies")).Count>0,sent=false;
  string previewId=Json.Str(ev,"preview_id");
  var dialog=new Window{Title="检查结果与大小预估",Width=940,Height=700,MinWidth=720,MinHeight=470,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=GzcTheme.Map("Background",System.Windows.Media.Brushes.White)};if(window.IsVisible)dialog.Owner=window;
  NameScope.SetNameScope(dialog,new NameScope());
  dialog.Resources.MergedDictionaries.Add(window.Resources);
  var layout=new DockPanel{Margin=new Thickness(24)};dialog.Content=layout;
  var header=new StackPanel();DockPanel.SetDock(header,Dock.Top);layout.Children.Add(header);
  var size=new TextBlock{Text="待打包文件约 "+ExportSize(Json.Num(preview,"source_bytes"))+" · "+Json.Num(preview,"file_count")+" 个文件",FontSize=24,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,14,0,8),TextWrapping=TextWrapping.Wrap};header.Children.Add(size);dialog.RegisterName("PreviewSize",size);
  if(report.Count>0)header.Children.Add(Label("方案范围："+Json.Str(report,"profile_label","完整运行包")+(Json.Str(report,"solution_profile")=="basic"?" · 保留范围有限，不能保证独立运行全部功能":""),true));
  var fresh=Json.Value(preview,"fresh_html_pending") as System.Collections.IEnumerable;var pending=new List<string>();if(fresh!=null)foreach(var item in fresh)pending.Add(Convert.ToString(item));
  header.Children.Add(new TextBlock{Text="这是压缩前的数据量，ZIP 的准确大小在生成后确定。"+(pending.Count>0?"\n另需收集本次 "+string.Join("、",pending)+" HTML，尚未生成，未计入预估。":"")+(missing?"\n缺失资源未计入大小。":"")+(Json.Str(report,"selection_mode")=="raw_snapshot"?"\n方案清单无法解析：预估包括原目录全部文件，直接导出时不分析或修正依赖地址。":"")+"\n输出会同时保留方案/日志文件夹与 ZIP。",Foreground=GzcTheme.Map("Foreground",System.Windows.Media.Brushes.SlateGray),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)});
  var footer=new StackPanel();DockPanel.SetDock(footer,Dock.Bottom);layout.Children.Add(footer);
  var allow=new CheckBox{Content="允许导出不完整包（附问题清单）",Visibility=missing||blocked?Visibility.Visible:Visibility.Collapsed,Margin=new Thickness(0,12,0,10)};footer.Children.Add(allow);dialog.RegisterName("PreviewAllowMissing",allow);
  var hint=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)};footer.Children.Add(hint);dialog.RegisterName("PreviewStatus",hint);
  var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};footer.Children.Add(buttons);
  var cancel=ActionButton("返回修改",()=>dialog.Close());buttons.Children.Add(cancel);dialog.RegisterName("PreviewCancel",cancel);
  var generate=ActionButton("开始生成",()=>{try{WriteExportDecision(previewId,true,allow.IsChecked==true);sent=true;dialog.Close();}catch(Exception ex){hint.Text=ex.Message;}},true);buttons.Children.Add(generate);dialog.RegisterName("PreviewGenerate",generate);
  Action refresh=()=>{bool problem=missing||blocked;generate.IsEnabled=!problem||allow.IsChecked==true;generate.Content=problem?"仍然直接导出":"开始生成";hint.Text=problem?(allow.IsChecked==true?"将导出当前可读取的文件，保留问题清单，并标记为“未通过检查”。":"可返回修改，也可勾选上方选项直接导出；检查结果不代替实际运行验证。") :Json.Rows(Json.Value(report,"review_items")).Count>0?"有待核对登记项，可导出并保留清单；不表示已经确认这些项无用。":"文件检查通过；点击开始生成后复制文件、打包。";};allow.Checked+=(s,e)=>refresh();allow.Unchecked+=(s,e)=>refresh();refresh();
  var body=new StackPanel();layout.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
  if(report.Count>0){AddDependencyReview(body,report);AddOrdinaryDataPreview(body,report);}var reason=new TextBlock{Text=ExportProblemText(report),Foreground=GzcTheme.Map("Foreground",System.Windows.Media.Brushes.DarkRed),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)};body.Children.Add(reason);dialog.RegisterName("PreviewReasons",reason);
  var problems=Json.Rows(Json.Value(report,"problems"));if(problems.Count>0)body.Children.Add(new Expander{Header="查看引用位置与原因明细",Margin=new Thickness(0,0,0,12),Content=new TextBlock{Text=string.Join("\n\n",problems.Select(row=>Json.Str(row,"file")+"\n"+Json.Str(row,"reason"))),TextWrapping=TextWrapping.Wrap}});
  var omitted=Json.Rows(Json.Value(report,"profile_omissions"));if(omitted.Count>0){body.Children.Add(new TextBlock{Text="基础精简范围省略 "+omitted.Count+" 项已分析资源，约 "+ExportSize(omitted.Sum(r=>Json.Num(r,"bytes")))+"。依赖这些资源的功能需用完整运行包。",TextWrapping=TextWrapping.Wrap,Foreground=GzcTheme.Map("Foreground",System.Windows.Media.Brushes.DarkGoldenrod),Margin=new Thickness(0,0,0,10)});var omittedTable=new DataGrid{ItemsSource=omitted.OrderByDescending(r=>Json.Num(r,"bytes")).Select(r=>new ExportSizeRow{Item=Json.Str(r,"exported"),Size=ExportSize(Json.Num(r,"bytes"))}).ToList(),AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,MaxHeight=230};omittedTable.Columns.Add(new DataGridTextColumn{Header="省略资源",Binding=new Binding("Item"),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});omittedTable.Columns.Add(new DataGridTextColumn{Header="大小",Binding=new Binding("Size"),Width=120});body.Children.Add(new Expander{Header="查看基础包省略清单",Content=omittedTable,Margin=new Thickness(0,0,0,14)});dialog.RegisterName("ProfileOmissions",omittedTable);}
  foreach(bool largest in new[]{false,true}){
   body.Children.Add(Label(largest?"主要占用文件":"大小分布",true));
   var rows=Json.Rows(Json.Value(preview,largest?"largest_files":"size_by_group")).Select(row=>new ExportSizeRow{Item=Json.Str(row,largest?"exported":"name"),Size=ExportSize(Json.Num(row,"bytes"))}).ToList();
   var table=new DataGrid{ItemsSource=rows,AutoGenerateColumns=false,CanUserAddRows=false,IsReadOnly=true,MaxHeight=230,Margin=new Thickness(0,8,0,16)};table.Columns.Add(new DataGridTextColumn{Header=largest?"文件":"内容",Binding=new Binding("Item"),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});table.Columns.Add(new DataGridTextColumn{Header="预估大小",Binding=new Binding("Size"),Width=135});body.Children.Add(table);
  }
  dialog.Closed+=(s,e)=>{if(!sent){try{WriteExportDecision(previewId,false,false);}catch(Exception ex){Message("取消预览："+ex.Message,true);if(cancelFile!=null)File.WriteAllText(cancelFile,"cancel");}}};return dialog;
 }
 void ShowExportPreview(Dictionary<string,object> ev){try{var preview=(Dictionary<string,object>)ev["preview"];var report=Json.Value(preview,"report") as Dictionary<string,object>;if(report!=null&&report.Count>0)ReadDependencyReport(report);E<TextBlock>("Status").Text="检查完成 · 等待确认";CreateExportPreview(ev).ShowDialog();}catch(Exception ex){exportFailureReason="无法显示导出预览："+ex.Message;E<TextBlock>("Status").Text=exportFailureReason;if(cancelFile!=null)File.WriteAllText(cancelFile,"cancel");ShowExportFailure(exportFailureReason);}}
 void ShowExportFailure(string message){
  var dialog=new Window{Title="生成失败原因",Width=800,Height=470,MinWidth=600,MinHeight=320,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=GzcTheme.Map("Background",System.Windows.Media.Brushes.White)};if(window.IsVisible)dialog.Owner=window;
  var panel=new DockPanel{Margin=new Thickness(22)};dialog.Content=panel;var title=Label("本次未完成，原因如下",true);DockPanel.SetDock(title,Dock.Top);panel.Children.Add(title);var close=ActionButton("知道了",()=>dialog.Close());close.HorizontalAlignment=HorizontalAlignment.Right;DockPanel.SetDock(close,Dock.Bottom);panel.Children.Add(close);panel.Children.Add(new TextBox{Text=message,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new Thickness(0,12,0,12)});dialog.ShowDialog();
 }
 void InitDependencyReview(){
  dependencyView=CollectionViewSource.GetDefaultView(dependencyRows);dependencyView.Filter=o=>E<CheckBox>("OnlyMissingResources").IsChecked!=true||!((DependencyRow)o).Found||((DependencyRow)o).ProfileOmitted||((DependencyRow)o).Status=="待复查";
  E<DataGrid>("DependencyResources").ItemsSource=dependencyView;
  E<CheckBox>("OnlyMissingResources").Checked+=(s,e)=>dependencyView.Refresh();E<CheckBox>("OnlyMissingResources").Unchecked+=(s,e)=>dependencyView.Refresh();
  E<TextBox>("Solution").TextChanged+=(s,e)=>{if(!SameSource(E<TextBox>("Solution").Text,dependencySource)){dependencyRows.Clear();dependencySource="";E<TextBlock>("DependencySummary").Text="选择方案后检查依赖，可在这里修改导出副本的资源来源。";}};
  Click(window,"InspectDependencies",StartDependencyInspection);
  Click(window,"ReplaceResourceFile",()=>{var row=SelectedDependency();var p=PickFile("资源文件 (*.*)|*.*");if(p!=null)row.Replacement=p;});
  Click(window,"ReplaceResourceFolder",()=>{var row=SelectedDependency();var p=PickFolder("选择替代资源文件夹",row.Replacement.Length>0?row.Replacement:row.SourcePath);if(p!=null)row.Replacement=p;});
  Click(window,"ClearResourceReplacement",()=>SelectedDependency().Replacement="");
  Click(window,"ApplySameResource",()=>{var row=SelectedDependency();if(row.Replacement.Length==0)throw new Exception("先为选中项填写替代来源。");int count=0;foreach(var item in dependencyRows.Where(r=>r.CanReplace&&r.File==row.File&&r.Original==row.Original)){item.Replacement=row.Replacement;count++;}E<TextBlock>("DependencySummary").Text="同一配置中 "+count+" 处相同引用已填写替代来源；请重新检查依赖。";});
 }
 static bool SameSource(string a,string b){try{return string.Equals(Path.GetFullPath(a.Trim().Trim('"')).TrimEnd('\\','/'),Path.GetFullPath(b.Trim().Trim('"')).TrimEnd('\\','/'),StringComparison.OrdinalIgnoreCase);}catch{return false;}}
 DependencyRow SelectedDependency(){var row=E<DataGrid>("DependencyResources").SelectedItem as DependencyRow;if(row==null||!row.CanReplace)throw new Exception("请选择一项可修改来源的资源。");return row;}
 object[] DependencyOverrides(){
  E<DataGrid>("DependencyResources").CommitEdit(DataGridEditingUnit.Cell,true);E<DataGrid>("DependencyResources").CommitEdit(DataGridEditingUnit.Row,true);
  if(!SameSource(dependencySource,E<TextBox>("Solution").Text))return new object[0];
  return dependencyRows.Where(r=>r.CanReplace&&r.Replacement.Length>0).Select(r=>(object)new{file=r.File,field=r.Field,original=r.Original,replacement=r.Replacement}).ToArray();
 }
 void AddDependencyReview(Panel panel,Dictionary<string,object> report){var recipes=Json.Rows(Json.Value(report,"recipes"));panel.Children.Add(Label("参数配方："+recipes.Count+" 份 · 全部保留编号、参数与当前选择",true));if(recipes.Count>0)panel.Children.Add(new Expander{Header="查看配方文件",Content=new TextBlock{Text=string.Join("\n",recipes.Select(r=>Json.Str(r,"file"))),TextWrapping=TextWrapping.Wrap},Margin=new Thickness(0,5,0,10)});var review=Json.Rows(Json.Value(report,"review_items"));if(review.Count==0)return;panel.Children.Add(new TextBlock{Text="待核对登记 "+review.Count+" 处：单独报告，不阻断导出；未自动删除配置或按相似名称替换。",Foreground=GzcTheme.Brush("Foreground","#9B741A"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)});panel.Children.Add(new Expander{Header="查看可能残留及判断依据",Content=new TextBlock{Text=string.Join("\n\n",review.Select(r=>Json.Str(r,"file")+"\n"+Json.Str(r,"value")+"\n"+Json.Str(r,"assessment")+"\n"+Json.Str(r,"reason"))),TextWrapping=TextWrapping.Wrap},Margin=new Thickness(0,0,0,12)});}
 void ReadDependencyReport(Dictionary<string,object> report){
  dependencySource=Json.Str(report,"source");dependencyRows.Clear();
  foreach(var r in Json.Rows(Json.Value(report,"resources")).OrderBy(r=>Json.Bool(r,"found")?1:0)){var row=new DependencyRow{Project=Json.Str(r,"project"),ProjectDetail=Json.Str(r,"project_detail"),Step=Json.Str(r,"step"),File=Json.Str(r,"file"),Field=Json.Str(r,"field"),Original=Json.Str(r,"original"),SourcePath=Json.Str(r,"source_path"),Found=Json.Bool(r,"found"),ReviewOnly=Json.Bool(r,"review_only"),ProfileOmitted=Json.Bool(r,"profile_omitted"),DataExcluded=Json.Bool(r,"data_excluded"),CanReplace=Json.Bool(r,"can_replace")};row.InitialReplacement(Json.Str(r,"replacement"));dependencyRows.Add(row);}
  var problems=Json.Rows(Json.Value(report,"problems"));
  foreach(var p in problems)if(!dependencyRows.Any(r=>r.File==Json.Str(p,"file")&&(r.Original==Json.Str(p,"value")||r.Field.Length>0&&Json.Str(p,"reason").Contains(r.Field))))dependencyRows.Add(new DependencyRow{File=Json.Str(p,"file"),Step=Json.Str(p,"reason"),Original=Json.Str(p,"value"),SourcePath=Json.Str(p,"value"),CanReplace=false});
  int missing=Json.Rows(Json.Value(report,"missing_dependencies")).Count,blocked=Json.Rows(Json.Value(report,"blocking_errors")).Count;
  E<TextBlock>("DependencySummary").Text=Json.Str(report,"profile_label","完整运行包")+" · 预估方案资源 "+ExportSize(Json.Num(report,"bytes"))+" · "+Json.Num(report,"files")+" 个文件\n资源引用 "+dependencyRows.Count+" 项 · 缺失引用 "+missing+" 处 · 配置错误 "+blocked+" 处 · 待核对登记 "+Json.Rows(Json.Value(report,"review_items")).Count+" 处 · 配方文件 "+Json.Rows(Json.Value(report,"recipes")).Count+" 份。原工程不改。";
  dependencyView.Refresh();
 }
 void StartDependencyInspection(){
  string solution=E<TextBox>("Solution").Text.Trim().Trim('"');if(solution.Length==0)throw new Exception("请选择原方案目录。");ExportPython();
  var overrides=DependencyOverrides();Directory.CreateDirectory(Path.Combine(cacheFolder,"runs"));string id=Guid.NewGuid().ToString("N");
  configFile=Path.Combine(cacheFolder,"runs",id+".json");cancelFile=Path.Combine(cacheFolder,"runs",id+".cancel");
  File.WriteAllText(configFile,Json.Write(new{solution=solution,solution_profile=CurrentSolutionProfile,selected_projects=SelectedVirtualProjects(),data_selection=SelectedOrdinaryData(),dependency_overrides=overrides}),new UTF8Encoding(false));dependencyInspectionDone=false;
  E<TextBlock>("Status").Text="正在检查依赖…";
  try{exportProcess=StartWorker("bundle_export.py","--inspect --config "+Quote(configFile)+" --cancel "+Quote(cancelFile),ev=>{
   if(Json.Str(ev,"type")=="dependencies")ReadDependencyReport((Dictionary<string,object>)ev["report"]);
   else if(Json.Str(ev,"type")=="inspection_done"){dependencyInspectionDone=true;E<TextBlock>("Status").Text="依赖检查完成，请查看资源列表";}
   else if(Json.Str(ev,"type")=="error"){E<TextBlock>("Status").Text="依赖检查未完成";Message(Json.Str(ev,"message"),true);}
  },code=>{exportProcess.Dispose();exportProcess=null;ExportBusy(false);if(!dependencyInspectionDone)E<TextBlock>("Status").Text="依赖检查未完成，请查看提示";foreach(var p in new[]{configFile,cancelFile})if(File.Exists(p))File.Delete(p);if(closing)TryClose();});ExportBusy(true);}
  catch{if(File.Exists(configFile))File.Delete(configFile);throw;}
 }
}
}
