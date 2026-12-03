using System;using System.Collections.Generic;using System.Diagnostics;using System.IO;using System.Linq;using System.Text;using System.Threading.Tasks;using System.Windows;
namespace MechMindExportTool {public partial class Tool {
 string CameraSessionPython(){
  foreach(var p in Process.GetProcessesByName("mmind_viz"))try{string path=Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(p.MainModule.FileName)),"Communication Component","python","python.exe");if(File.Exists(path))return path;}catch{}
  string configured=Path.Combine(Suite,"Communication Component","python","python.exe");return File.Exists(configured)?configured:ExportPython();
 }
 bool IsCameraSceneObject(Dictionary<string,object> obj){
  if(Json.Str(obj,"3dobj_type")=="camera")return true;
  if(Json.Str(obj,"3dobj_type")!="3dobj"||!Json.Str(obj,"name").StartsWith("相机_"))return false;
  try{foreach(var profile in Json.Rows(Json.Value(Json.Read(File.ReadAllText(CameraFramesFile,Encoding.UTF8)),"manual_profiles")).Concat(Json.Rows(Json.Value(Json.Read(File.ReadAllText(CameraFramesFile,Encoding.UTF8)),"manual_history")))){string serial=Json.Str(profile,"serial"),path=Json.Str(obj,"model_path",Json.Str(obj,"model_name"));var files=Json.Value(profile,"files") as Dictionary<string,object>;
   if(!Json.Bool(profile,"custom_geometry")||serial.Length==0||!Json.Str(obj,"name").Contains(serial)||!File.Exists(path)||!String.Equals(Path.GetFullPath(path),Path.GetFullPath(Json.Str(files,"dae")),StringComparison.OrdinalIgnoreCase))continue;
   using(var algorithm=System.Security.Cryptography.SHA256.Create())using(var stream=File.OpenRead(path)){string hash=BitConverter.ToString(algorithm.ComputeHash(stream)).Replace("-","").ToLowerInvariant();if(hash==Json.Str(Json.Value(profile,"hashes") as Dictionary<string,object>,"dae"))return true;}
  }}catch{}return false;
 }
 async Task<Dictionary<string,object>> CameraSessionRequest(Dictionary<string,object> request){
  string folder=Path.Combine(cacheFolder,"camera_session");Directory.CreateDirectory(folder);string file=Path.Combine(folder,Guid.NewGuid().ToString("N")+".json");
  request["frames_path"]=CameraFramesFile;request["journal_dir"]=Path.Combine(settingsFolder,"camera_operation_history");
  File.WriteAllText(file,Json.Write(request),new UTF8Encoding(false));return await SceneProcess(CameraSessionPython(),"-I -X utf8 -B "+Quote(Path.Combine(home,"程序","camera_session.py"))+" "+Quote(file));
 }
 async Task<Dictionary<string,object>> CameraSavedRequest(Dictionary<string,object> data){
  data["frames_path"]=CameraFramesFile;
  data["suite"]=Suite;
  data["copy_root"]=Path.Combine(cacheFolder,"camera_test_solutions");
  string folder=Path.Combine(cacheFolder,"camera_session");Directory.CreateDirectory(folder);
  string file=Path.Combine(folder,Guid.NewGuid().ToString("N")+".saved.json");
  File.WriteAllText(file,Json.Write(data),new UTF8Encoding(false));
  try{return await SceneProcess(CameraSessionPython(),"-I -X utf8 -B "+Quote(Path.Combine(home,"程序","camera_saved_edit.py"))+" "+Quote(file));}
  finally{try{File.Delete(file);}catch{}}
 }
 async Task<Dictionary<string,object>> CameraContextRequest(string vision,string project){
  string folder=Path.Combine(cacheFolder,"camera_session");Directory.CreateDirectory(folder);string file=Path.Combine(folder,Guid.NewGuid().ToString("N")+".context.json");
  File.WriteAllText(file,Json.Write(new{vision_path=vision,project=project,solution=E<System.Windows.Controls.TextBox>("Solution").Text.Trim()}),new UTF8Encoding(false));
  return await SceneProcess(CameraSessionPython(),"-I -X utf8 -B "+Quote(Path.Combine(home,"程序","camera_context.py"))+" "+Quote(file));
 }
 Dictionary<string,object> ChooseCameraSourceProject(Dictionary<string,object> context,Window owner){
  var solution=Json.Value(context,"solution") as Dictionary<string,object>;var projects=Json.Rows(Json.Value(solution,"projects")).Where(p=>Json.Rows(Json.Value(p,"cameras")).Count>0&&Json.Str(p,"error").Length==0).ToArray();
  var panel=new System.Windows.Controls.StackPanel();panel.Children.Add(SLText("选择要添加的相机所在的 Vision 工程",true));Dictionary<string,object> chosen=null;Window picker=null;
  foreach(var row in projects){var project=row;var cameras=Json.Rows(Json.Value(row,"cameras"));string info=String.Join(" / ",cameras.Select(c=>Json.Str(c,"model")+" · "+Json.Str(c,"ip")));var button=SLButton(Json.Str(row,"name")+"\n"+info,()=>{chosen=project;picker.DialogResult=true;});button.HorizontalContentAlignment=HorizontalAlignment.Left;panel.Children.Add(button);}
  panel.Children.Add(SLButton("选择其他 Vision 工程…",()=>{string path=PickFile("Vision 工程 (*.vis)|*.vis");if(path!=null){chosen=new Dictionary<string,object>{{"path",path},{"browse",true}};picker.DialogResult=true;}}));
  picker=SceneDialog("选择相机工程",panel);picker.Owner=owner;return picker.ShowDialog()==true?chosen:null;
 }
 async Task<string> ReadVizSelectedCamera(Dictionary<string,object> source,string[] names){
  if(source!=null)await GuardCameraSelectionSource(source);
  if(source==null)throw new Exception("请先读取当前 Viz 会话。");int pid=(int)Json.Num(source,"pid");var p=Process.GetProcessById(pid);long ticks=p.StartTime.ToUniversalTime().Ticks;if(Math.Abs((p.StartTime.ToUniversalTime()-new DateTime(1970,1,1)).TotalSeconds-Json.Num(source,"created"))>.01)throw new Exception("Viz 会话已变化，请重新读取。");
  string folder=Path.Combine(cacheFolder,"camera_session");Directory.CreateDirectory(folder);string file=Path.Combine(folder,Guid.NewGuid().ToString("N")+".names.json");File.WriteAllText(file,Json.Write(names),new UTF8Encoding(false));
  try{
   var result=await CameraSelectionProcess(pid+" "+ticks+" "+Quote(file));
   await GuardCameraSelectionSource(source);
   return Json.Str(result,"name");
  }finally{try{File.Delete(file);}catch{}}
 }
}}
