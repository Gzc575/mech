using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MechMindExportTool {
public partial class Tool {
 bool automaticProjectRead,projectReadBusy,applyReadResult;
 DispatcherTimer projectReadTimer;
 TextBlock automaticProjectStatus;
 Button readCurrentProjectButton;
 string ProjectReadPreferences{get{return Path.Combine(settingsFolder,"project_read_preferences.json");}}

 void InitAutomaticProjectRead(){
  try{
   var options=Json.Read(File.ReadAllText(ProjectReadPreferences));
   automaticProjectRead=Json.Bool(options,"automatic",Json.Bool(options,"vision")||Json.Bool(options,"viz"));
  }catch{}
  projectReadTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(12)};
  projectReadTimer.Tick+=(s,e)=>ReadOpenProjects();
  window.Loaded+=(s,e)=>UpdateProjectReadTimer();
  window.Closed+=(s,e)=>projectReadTimer.Stop();
 }

 void SaveProjectReadPreferences(bool automatic){
  StationWrite(ProjectReadPreferences,new{automatic});
  automaticProjectRead=automatic;
  UpdateProjectReadTimer();
 }

 void UpdateProjectReadTimer(){
  if(projectReadTimer==null)return;
  if(!automaticStartupAllowed||!automaticProjectRead){
   projectReadTimer.Stop();
   ShowDetectedProject("");
   return;
  }
  if(!window.IsLoaded)return;
  projectReadTimer.Start();
  ReadOpenProjects();
 }

 void ShowDetectedProject(string message){
  if(automaticProjectStatus==null)return;
  automaticProjectStatus.Text=message;
  automaticProjectStatus.Visibility=String.IsNullOrEmpty(message)?Visibility.Collapsed:Visibility.Visible;
 }

 internal static string ResolveOpenProject(Dictionary<string,object> result){
  var sources=new[]{"vision","viz"}.Select(key=>Json.Value(result,key) as Dictionary<string,object>)
   .Where(source=>source!=null).ToArray();
  var roots=sources.Select(source=>Json.Str(source,"solution")).Where(path=>path.Length>0)
   .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
  if(roots.Length>1)throw new InvalidOperationException("Vision 和 Viz 打开的方案不同。请先在两边打开同一方案，或手动选择。");
  var failure=sources.FirstOrDefault(source=>Json.Str(source,"solution").Length==0);
  if(failure!=null)throw new InvalidOperationException(Json.Str(failure,"error","未能确认当前方案。"));
  if(roots.Length==0)throw new InvalidOperationException("未能确认当前打开的方案。");
  return roots[0];
 }

 static bool FindOpenProjectRuntime(string processName,int exclude,out string runtime){
  runtime="";
  bool found=false;
  foreach(var process in Process.GetProcessesByName(processName)){
   using(process){
    if(process.Id==exclude)continue;
    found=true;
    if(runtime.Length>0)continue;
    try{
     string install=Path.GetDirectoryName(Path.GetDirectoryName(process.MainModule.FileName));
     string python=Path.Combine(install,"Communication Component","python","python.exe");
     if(File.Exists(python))runtime=python;
    }catch(System.ComponentModel.Win32Exception){}
    catch(InvalidOperationException){}
   }
  }
  return found;
 }

 async void ReadOpenProjects(bool apply=false){
  if(!window.IsLoaded||automaticProjectStatus==null||(!apply&&!automaticProjectRead))return;
  if(projectReadBusy){
   if(apply){
    applyReadResult=true;
    readCurrentProjectButton.IsEnabled=false;
    ShowDetectedProject("正在读取，完成后切换方案…");
   }
   return;
  }
  if(stationInspectBusy||stationAutoBusy){
   if(apply)ShowDetectedProject("正在连接方案，请稍候。");
   return;
  }
  string original=E<TextBox>("Solution").Text,draft=configurationSchemePath.Text;
  projectReadBusy=true;
  applyReadResult=apply;
  readCurrentProjectButton.IsEnabled=!apply;
  if(apply)ShowDetectedProject("正在读取当前打开的方案…");
  try{
   string visionRuntime,vizRuntime;
   bool visionOpen=FindOpenProjectRuntime("mmind_vision",0,out visionRuntime);
   bool vizOpen=FindOpenProjectRuntime("mmind_viz",robotClonePid,out vizRuntime);
   if(!visionOpen&&!vizOpen){ShowDetectedProject("请先在 Vision 或 Viz 打开方案。");return;}
   string runtime=vizRuntime.Length>0?vizRuntime:visionRuntime;
   string configured=Path.Combine(Suite,"Communication Component","python","python.exe");
   if(File.Exists(configured))runtime=configured;
   var result=await SceneToolProcess("open_station_projects.py",new{vision=visionOpen,viz=vizOpen,exclude_viz_pid=robotClonePid},
    runtime:runtime.Length>0?runtime:null);
   apply=applyReadResult;
   if(!window.IsLoaded||(!apply&&!automaticProjectRead))return;
   string found=ResolveOpenProject(result);
   string current=E<TextBox>("Solution").Text;
   bool unchanged=SameConfigurationPath(original,current)&&SameConfigurationPath(draft,configurationSchemePath.Text);
   bool empty=String.IsNullOrWhiteSpace(current)&&String.IsNullOrWhiteSpace(configurationSchemePath.Text);
   if((apply||empty)&&unchanged&&!SameConfigurationPath(found,current)){
    ApplyConfigurationScheme(found);
    ShowDetectedProject("已切换到当前打开的方案 · "+found);
   }else if(apply&&!unchanged){
    ShowDetectedProject("读取期间方案选择已变化 · "+found);
   }else{
    ShowDetectedProject((SameConfigurationPath(found,current)?"已读取当前方案 · ":"检测到打开的方案 · ")+found);
   }
  }catch(Exception error){
   if(window.IsLoaded&&(applyReadResult||automaticProjectRead))ShowDetectedProject(error.GetBaseException().Message);
  }finally{
   projectReadBusy=applyReadResult=false;
   readCurrentProjectButton.IsEnabled=true;
  }
 }
}}
