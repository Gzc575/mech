using System;using System.IO;using System.Text;using System.Collections.Generic;using System.Diagnostics;using System.Threading.Tasks;
namespace MechMindExportTool {public partial class Tool{
 Task<Dictionary<string,object>> CameraSelectionProcess(string arguments,int timeout=8000){return CameraSelectionBackground(Path.Combine(home,"程序","VizCameraSelection.exe"),arguments,timeout);}
 async Task<Dictionary<string,object>> CameraSelectionBackground(string executable,string arguments,int timeout=8000){
  var start=new ProcessStartInfo(executable,arguments){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8,WorkingDirectory=home};
  using(var process=Process.Start(start)){var output=process.StandardOutput.ReadToEndAsync();var errors=process.StandardError.ReadToEndAsync();bool ended=await Task.Run(()=>process.WaitForExit(timeout));if(!ended){try{process.Kill();}catch{}throw new Exception("Viz 响应超时，请核对当前相机状态再重试。");}string stdout=await output,stderr=await errors;Dictionary<string,object> result=null;foreach(string line in stdout.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries))try{result=Json.Read(line.TrimStart('\ufeff'));}catch{}if(result==null||process.ExitCode!=0||Json.Str(result,"type")=="error")throw new Exception(result==null?"Viz 未返回相机选择。 "+stderr:Json.Str(result,"message"));return result;}
 }
 async Task GuardCameraSelectionSource(Dictionary<string,object> source){
  string folder=Path.Combine(cacheFolder,"camera_session");Directory.CreateDirectory(folder);string file=Path.Combine(folder,Guid.NewGuid().ToString("N")+".identity.json");File.WriteAllText(file,Json.Write(new{action="identity",source=source,project=Json.Str(source,"project")}),new UTF8Encoding(false));
  try{await CameraSelectionBackground(CameraSessionPython(),"-I -X utf8 -B "+Quote(Path.Combine(home,"程序","camera_session.py"))+" "+Quote(file));}finally{try{File.Delete(file);}catch{}}
 }
 async Task SelectVizCamera(Dictionary<string,object> source,string name){
  if(source==null)return;
  await GuardCameraSelectionSource(source);
  var process=Process.GetProcessById((int)Json.Num(source,"pid"));string folder=Path.Combine(cacheFolder,"camera_session");Directory.CreateDirectory(folder);string file=Path.Combine(folder,Guid.NewGuid().ToString("N")+".select.json");File.WriteAllText(file,Json.Write(new[]{name}),new UTF8Encoding(false));
  try{await CameraSelectionProcess(process.Id+" "+process.StartTime.ToUniversalTime().Ticks+" "+Quote(file)+" --select");}finally{try{File.Delete(file);}catch{}}
 }
 async Task<Dictionary<string,object>> CameraEditorPoseRequest(Dictionary<string,object> source,string[] names,object change=null,bool apply=false){
  if(source==null||names.Length==0)throw new Exception("请先读取与 Viz 对应的相机工程。");
  await GuardCameraSelectionSource(source);
  using(var process=Process.GetProcessById((int)Json.Num(source,"pid"))){
   var started=process.StartTime.ToUniversalTime();
   if(Math.Abs((started-new DateTime(1970,1,1)).TotalSeconds-Json.Num(source,"created"))>.01)
    throw new Exception("Viz 会话已变化，请重新读取。");
   string folder=Path.Combine(cacheFolder,"camera_session");
   Directory.CreateDirectory(folder);
   string path=Path.Combine(folder,Guid.NewGuid().ToString("N"));
   string namesFile=path+".names.json",changeFile=path+".pose.json";
   try{
    File.WriteAllText(namesFile,Json.Write(names),new UTF8Encoding(false));
    if(change!=null)File.WriteAllText(changeFile,Json.Write(change),new UTF8Encoding(false));
    var mode=change==null?" --read-pose":(apply?" --apply-pose ":" --stage-pose ")+Quote(changeFile);
    var result=await CameraSelectionProcess(process.Id+" "+started.Ticks+" "+Quote(namesFile)+mode,apply?30000:12000);
    await GuardCameraSelectionSource(source);
    return result;
   }finally{
    foreach(var file in new[]{namesFile,changeFile})try{File.Delete(file);}catch{}
   }
  }
 }
}}
