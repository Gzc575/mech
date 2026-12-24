using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace MechMindExportTool {
public partial class Tool {
 CheckBox sceneAutoViz;
 bool sceneSelectionReading;
 string sceneFollowGuid="",sceneFollowName="";
 DateTime sceneNextAutoConnect;
 string SceneVizFollowFile {get{return Path.Combine(settingsFolder,"scene_viz_follow.json");}}
 bool SceneFollowingViz {get{return sceneAutoViz!=null&&sceneAutoViz.IsChecked==true;}}

 void InitSceneVizFollow(){
  bool enabled=true;
  try{if(File.Exists(SceneVizFollowFile))enabled=Json.Bool(Json.Read(File.ReadAllText(SceneVizFollowFile)),"enabled",true);}catch{}
  sceneAutoViz=new CheckBox{Content="自动同步 Viz",IsChecked=enabled,VerticalAlignment=VerticalAlignment.Center,
   Margin=new Thickness(4,3,8,3),ToolTip="自动连接当前 Viz，同步场景和模型选择。"};
  liveSceneFollow.IsChecked=enabled;
  sceneAutoViz.Click+=(s,e)=>SetSceneVizFollow(SceneFollowingViz);
  var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(650)};
  timer.Tick+=async(s,e)=>await SceneVizFollowTick();
  timer.Start();
  window.Closed+=(s,e)=>timer.Stop();
 }
 void SetSceneVizFollow(bool enabled){
  sceneAutoViz.IsChecked=enabled;liveSceneFollow.IsChecked=enabled;
  if(!enabled){
   if(sceneVizPickView)SceneEndVizPickView();
   SetSceneVizFocus(null,null);
  }
  sceneNextAutoConnect=DateTime.MinValue;LiveUpdateViews();
  try{Directory.CreateDirectory(settingsFolder);File.WriteAllText(SceneVizFollowFile,Json.Write(new{enabled}));}
  catch(IOException error){SLNote("未保存 Viz 跟随设置："+error.Message);}
 }
 static string SceneVizPython(int pid){
  using(var process=Process.GetProcessById(pid)){
   string suite=Path.GetDirectoryName(Path.GetDirectoryName(process.MainModule.FileName));
   string python=Path.Combine(suite,"Communication Component","python","python.exe");
   if(!File.Exists(python))throw new FileNotFoundException("当前 Viz 缺少通信组件 Python。",python);
   return python;
  }
 }
 void SetSceneVizFocus(string guid,string name){
  string next=guid??"",label=name??"";
  if(sceneFollowGuid==next&&sceneFollowName==label){
   GeometryModel3D model;
   if(next.Length>0&&liveScene!=null&&liveScene.Models.TryGetValue("scene:"+next,out model)&&
      (!ReferenceEquals(model,sceneVizHighlighted)||!ReferenceEquals(model.Material,sceneVizHighlightMaterial)))
    SceneHighlightViz(next);
   return;
  }
  sceneFollowGuid=next;sceneFollowName=label;
  SceneHighlightViz(sceneFollowGuid);
  RefreshSceneAcquisitionActions();
 }
 async Task SceneVizFollowTick(){
  if(!SceneFollowingViz||!LiveSceneShown||!LiveSceneVisible||sceneSelectionReading)return;
  if(!liveConnected){
   SetSceneVizFocus(null,null);
   if(liveBusy||liveLoading||DateTime.UtcNow<sceneNextAutoConnect)return;
   sceneNextAutoConnect=DateTime.UtcNow.AddSeconds(4);
   var processes=Process.GetProcessesByName("mmind_viz");
   try{
    var candidates=processes.Where(p=>p.Id!=robotClonePid).ToArray();
    if(candidates.Length==1)LiveConnect(true,candidates[0].Id,SceneVizPython(candidates[0].Id));
    else if(candidates.Length>1)liveSceneState.Text="多个 Viz 已打开 · 点「同步 Viz」选来源";
    else liveSceneState.Text="等待打开 Viz 工程";
   }catch(Exception error){liveSceneState.Text=error.GetBaseException().Message;}
   finally{foreach(var process in processes)process.Dispose();}
   return;
  }
  if(livePointsOnly||liveFrame==null||liveLoading||liveScene==null)return;
  WatchThicknessVizReadback();
  sceneSelectionReading=true;
  int epoch=liveEpoch,pid=liveSourcePid;
  try{
   var focus=await Task.Run(()=>CPReadFocus(pid));
   if(epoch!=liveEpoch||!SceneFollowingViz||!LiveSceneShown||!LiveSceneVisible)return;
   if(focus==null){SetSceneVizFocus(null,null);return;}
   var matches=Json.Rows(Json.Value(liveFrame,"scene_objects"))
    .Where(row=>(focus.library?Path.GetFileName(Json.Str(row,"model_path"))==focus.name:Json.Str(row,"name")==focus.name)&&
     liveScene.Models.ContainsKey("scene:"+Json.Str(row,"guid"))).ToList();
   if(matches.Count!=1){SetSceneVizFocus(null,focus.name);return;}
   SetSceneVizFocus(Json.Str(matches[0],"guid"),focus.name);
  }catch(Exception error){if(epoch==liveEpoch)liveSceneState.ToolTip=error.GetBaseException().Message;}
  finally{sceneSelectionReading=false;}
 }
 async Task<Dictionary<string,object>> SceneReadFollowedObject(string guid){
  var project=liveProject;int pid=liveSourcePid,epoch=liveEpoch;
  var source=new{project,pid,service_port=liveServicePort};
  var result=await SceneVizObjectRequest(new{action="select",source,guid,cache=Path.Combine(cacheFolder,"scene_viz_models")});
  if(epoch!=liveEpoch||pid!=liveSourcePid||!String.Equals(project,liveProject,StringComparison.OrdinalIgnoreCase))
   throw new InvalidOperationException("Viz 来源已切换，请重新选中场景物体。");
  var binding=Json.Value(result,"binding") as Dictionary<string,object>;
  if(binding==null)throw new InvalidOperationException("没有读到所选 Viz 物体。");
  return binding;
 }
}
}
