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
 bool automaticVisionProject,automaticVizProject,projectReadBusy;
 DispatcherTimer projectReadTimer;
 TextBlock automaticProjectStatus;
 Button applyDetectedProject;
 string detectedSolution="";
 string ProjectReadPreferences{get{return Path.Combine(settingsFolder,"project_read_preferences.json");}}

 void InitAutomaticProjectRead(){
  try{
   var options=Json.Read(File.ReadAllText(ProjectReadPreferences));
   automaticVisionProject=Json.Bool(options,"vision");
   automaticVizProject=Json.Bool(options,"viz");
  }catch{}
  projectReadTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(12)};
  projectReadTimer.Tick+=(s,e)=>ReadOpenProjects();
  window.Loaded+=(s,e)=>UpdateProjectReadTimer();
  window.Closed+=(s,e)=>projectReadTimer.Stop();
 }

 void SaveProjectReadPreferences(bool vision,bool viz){
  StationWrite(ProjectReadPreferences,new{vision,viz});
  automaticVisionProject=vision;
  automaticVizProject=viz;
  UpdateProjectReadTimer();
 }

 void UpdateProjectReadTimer(){
  if(projectReadTimer==null)return;
  if(!automaticStartupAllowed||!(automaticVisionProject||automaticVizProject)){
   projectReadTimer.Stop();
   ShowDetectedProjects("","");
   return;
  }
  if(!window.IsLoaded)return;
  projectReadTimer.Start();
  ReadOpenProjects();
 }

 void ShowDetectedProjects(string message,string root){
  if(automaticProjectStatus==null)return;
  detectedSolution=root;
  automaticProjectStatus.Text=message;
  automaticProjectStatus.Visibility=message.Length>0?Visibility.Visible:Visibility.Collapsed;
  applyDetectedProject.Visibility=root.Length>0?Visibility.Visible:Visibility.Collapsed;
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

 async void ReadOpenProjects(){
  if(projectReadBusy||stationInspectBusy||stationAutoBusy||!window.IsLoaded||
   automaticProjectStatus==null)return;
  bool vision=automaticVisionProject,viz=automaticVizProject;
  if(!vision&&!viz)return;
  string visionRuntime="",vizRuntime="";
  bool visionOpen=vision&&FindOpenProjectRuntime("mmind_vision",0,out visionRuntime);
  bool vizOpen=viz&&FindOpenProjectRuntime("mmind_viz",robotClonePid,out vizRuntime);
  if(!visionOpen&&!vizOpen){
   ShowDetectedProjects("等待打开 "+(vision&&viz?"Vision 或 Viz":vision?"Vision":"Viz")+" 工程。","");
   return;
  }
  projectReadBusy=true;
  string original=E<TextBox>("Solution").Text, draft=configurationSchemePath.Text;
  try{
   string runtime=vizRuntime.Length>0?vizRuntime:visionRuntime;
   string configured=Path.Combine(Suite,"Communication Component","python","python.exe");
   if(File.Exists(configured))runtime=configured;
   var result=await SceneToolProcess("open_station_projects.py",new{vision=visionOpen,viz=vizOpen,exclude_viz_pid=robotClonePid},
    runtime:runtime.Length>0?runtime:null);
   if(!window.IsLoaded||vision!=automaticVisionProject||viz!=automaticVizProject)return;
   var candidates=new List<string>();
   var details=new List<string>();
   bool unresolved=false;
   foreach(string key in new[]{"vision","viz"}){
    var source=Json.Value(result,key) as Dictionary<string,object>;
    if(source==null)continue;
    string name=key=="vision"?"Vision":"Viz";
    string root=Json.Str(source,"solution");
    if(root.Length==0){
     unresolved=true;
     details.Add(name+" · "+Json.Str(source,"error","未读到工程"));
    }else{
     candidates.Add(root);
     string project=Json.Str(source,"project");
     details.Add(name+" · "+(project.Length>0?project:Path.GetFileName(root)));
    }
   }
   var roots=candidates.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
   if(roots.Length>1)details.Add("Vision 与 Viz 属于不同方案，请手动选择方案。");
   string found=roots.Length==1&&!unresolved?roots[0]:"";
   string current=E<TextBox>("Solution").Text;
   if(found.Length>0&&String.IsNullOrWhiteSpace(original)&&String.IsNullOrWhiteSpace(draft)&&
    String.IsNullOrWhiteSpace(current)&&String.IsNullOrWhiteSpace(configurationSchemePath.Text)){
    configurationSchemePath.Text=found;
    UseConfigurationScheme();
    current=E<TextBox>("Solution").Text;
   }
   ShowDetectedProjects(String.Join("\n",details),SameConfigurationPath(found,current)?"" : found);
  }catch(Exception error){
   if(window.IsLoaded&&vision==automaticVisionProject&&viz==automaticVizProject)
    ShowDetectedProjects("工程读取未完成 · "+error.GetBaseException().Message,"");
  }finally{projectReadBusy=false;}
 }
}}
