using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace MechMindExportTool {
public partial class Tool {
 string lastVizSolution;
 public static List<string> VizProjectsInSolution(string folder){return VizProjectsInSolution(folder,false);}
 static List<string> VizProjectsInSolution(string folder,bool includeJson){
  folder=Path.GetFullPath(folder);string manifest=Path.Combine(folder,".msoln");if(!File.Exists(manifest))throw new Exception("请选择直接包含 .msoln 的方案目录。");var data=Json.Read(File.ReadAllText(manifest));var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);string main=Json.Str(data,"viz_project");if(main.Length>0)names.Add(main);
  var many=Json.Value(data,"viz_projects");var dictionary=many as Dictionary<string,object>;if(dictionary!=null)foreach(var name in dictionary.Keys)names.Add(name);else{var list=many as IEnumerable;if(list!=null&&!(many is string))foreach(var name in list)if(name is string)names.Add((string)name);}
  var result=new List<string>();
  foreach(var name in names){
   string path=Path.GetFullPath(Path.Combine(folder,name));
   if(!path.StartsWith(folder.TrimEnd('\\','/')+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new Exception("方案登记的 Viz 工程位于方案目录外，请核对方案配置。");
   string extension=Path.GetExtension(path);
   if(File.Exists(path)&&(extension.Equals(".viz",StringComparison.OrdinalIgnoreCase)||
       includeJson&&extension.Equals(".json",StringComparison.OrdinalIgnoreCase))){result.Add(path);continue;}
   if(includeJson&&extension.Equals(".json",StringComparison.OrdinalIgnoreCase)&&File.Exists(Path.ChangeExtension(path,".viz"))){
    result.Add(Path.ChangeExtension(path,".viz"));continue;
   }
   if(!Directory.Exists(path))throw new Exception("方案登记的 Viz 工程目录缺失："+name);
   string stem=Path.Combine(path,Path.GetFileName(path));
   if(File.Exists(stem+".viz")){result.Add(stem+".viz");continue;}
   var files=Directory.GetFiles(path,"*.viz",SearchOption.TopDirectoryOnly);
   if(files.Length>0){result.AddRange(files);continue;}
   if(includeJson&&File.Exists(stem+".json")){result.Add(stem+".json");continue;}
   throw new Exception("工程中缺少 Viz 工作流文件："+name);
  }
  if(result.Count==0&&!includeJson)throw new Exception("此方案没有登记 Viz 工程。");return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
 }
 async void ImportVizFromSolution(string action){
  string folder=PickFolder("选择包含 .msoln 的方案目录",lastVizSolution??E<TextBox>("Solution").Text);if(folder==null)return;var status=I<TextBlock>("VizDoStatus");status.Text="正在读取方案登记的 Viz 工程…";
  try{var projects=await Task.Run(()=>VizProjectsInSolution(folder));lastVizSolution=folder;string selected=projects[0];if(projects.Count>1){selected=null;var w=new Window{Title="选择方案中的 Viz 工程",Width=620,Height=400,Owner=window.IsVisible?window:null,WindowStartupLocation=WindowStartupLocation.CenterOwner};var rows=new StackPanel{Margin=new Thickness(18)};rows.Children.Add(Label("方案："+folder,true));foreach(var path in projects){var local=path;rows.Children.Add(ActionButton(Path.GetFileName(Path.GetDirectoryName(path))+" / "+Path.GetFileName(path),()=>{selected=local;w.DialogResult=true;}));}w.Content=new ScrollViewer{Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};if(w.ShowDialog()!=true)return;}EnsureIo();if(action=="read_viz_do"||action=="read_viz_names")Send(new{action=action,path=selected});else Send(ConfigCommand(action,selected));status.Text="正在只读读取方案的 Viz 工程："+selected;}catch(Exception ex){status.Text="无法导入："+ex.Message;Message(ex.Message);}
 }
}
}
