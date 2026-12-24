using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media.Media3D;

namespace MechMindExportTool {
public partial class Tool {
 bool sceneThicknessReading;
 Dictionary<string,object> sceneThicknessUpdatedBinding;
 string sceneThicknessPreviousToken;
 DateTime sceneThicknessNextReadback,sceneThicknessReadbackUntil;
 bool sceneThicknessReadbackBusy;
 void ShowSceneThicknessStatus(string message){
  if(sceneThicknessStatus==null)return;
  sceneThicknessStatus.Text=message;
  sceneThicknessStatus.Visibility=message.Length==0?System.Windows.Visibility.Collapsed:System.Windows.Visibility.Visible;
 }
 async void OpenSceneThickness(){
  if(sceneThicknessReading||sceneBusy)return;
  if(SceneFollowingViz&&LiveSceneShown&&liveConnected&&sceneFollowGuid.Length==0&&!sceneSelectionReading){
   sceneThicknessReading=true;
   try{await SceneVizFollowTick();}
   finally{sceneThicknessReading=false;}
  }
  var binding=SceneVizBinding;
  string local=sceneStlPath.Text,unit=sceneStlScale==.001?"mm":"m";
  bool toolCache=SceneVizToolBinding!=null;
  string focus=SceneFollowingViz&&LiveSceneShown?sceneFollowGuid:"";
  if(focus.Length==0&&!String.IsNullOrEmpty(sceneFollowName)&&SceneFollowingViz&&LiveSceneShown){
   SLNote("当前 Viz 选择无法唯一对应一个模型，请点选具体子物体。");
   return;
  }
  if(binding==null&&focus.Length==0){
   if(!File.Exists(local)){SLNote("先在 Viz 或 GZC 中选中要加厚的场景物体。");return;}
   ThicknessApp.Show(local,unit,file=>{
    if(!String.Equals(file,sceneStlPath.Text,StringComparison.OrdinalIgnoreCase))return;
    SceneInvalidate();SceneClearGeometry();
    if(!sceneBusy)ScenePreview();
   },!toolCache);
   return;
  }
  sceneThicknessReading=true;
  ShowSceneThicknessStatus("正在核对所选模型的 STL 来源…");
  RefreshSceneAcquisitionActions();
  try{
   bool fromFocus=focus.Length>0;
   if(fromFocus){
    local="";
    binding=await SceneReadFollowedObject(focus);
    if(sceneFollowGuid!=focus){ShowSceneThicknessStatus("选择已变化，请按当前模型重新打开加厚。");return;}
    local=Json.Str(binding,"stl");unit="m";
   }
   int epoch=liveEpoch;
   string guid=Json.Str(binding,"guid");
   var request=new{action="source_stl",binding};
   var result=await SceneVizObjectRequest(request);
   if(epoch!=liveEpoch||(!fromFocus&&!ReferenceEquals(binding,SceneVizBinding))||(fromFocus&&sceneFollowGuid!=focus)){
    ShowSceneThicknessStatus("选择已变化，请按当前模型重新打开加厚。");
    return;
   }
   string original=Json.Str(result,"stl");
   if(!File.Exists(original))throw new FileNotFoundException("未找到该 Viz 物体的原始 STL。");
   ShowSceneThicknessStatus("正在编辑 · "+Json.Str(binding,"name")+"\n来源 · "+Path.GetFileName(original));
   ThicknessApp.Show(original,"m",null,true,async()=>{
    if(epoch!=liveEpoch||(!fromFocus&&!ReferenceEquals(binding,SceneVizBinding)))
     throw new InvalidOperationException("当前 Viz 来源或定位物体已变化。");
    var latest=await SceneVizObjectRequest(request);
    if(epoch!=liveEpoch||!String.Equals(original,Json.Str(latest,"stl"),StringComparison.OrdinalIgnoreCase))
     throw new InvalidOperationException("Viz 的源 STL 或选中对象已变化，请重新打开加厚。");
   },(before,after)=>{
    var active=SceneVizBinding;
    if(epoch==liveEpoch&&active!=null&&Json.Str(active,"guid")==guid){SceneInvalidate();SceneClearGeometry();}
    bool refreshed=epoch==liveEpoch&&SceneRefreshThicknessMesh(guid,before,after);
    if(epoch==liveEpoch){
     sceneThicknessUpdatedBinding=binding;
     sceneVizRenderTokens.TryGetValue("scene:"+guid,out sceneThicknessPreviousToken);
     sceneThicknessNextReadback=DateTime.UtcNow.AddSeconds(5);
     sceneThicknessReadbackUntil=DateTime.UtcNow.AddMinutes(1);
     RefreshSceneVizMesh(true);
    }
    string note=(refreshed?"原 STL 已更新，GZC 场景已刷新。":"原 STL 已更新。需重新读取场景以核对显示。")+" Viz 仍显示旧网格时，请在 Viz 重载模型。";
    ShowSceneThicknessStatus("源 STL · 已更新并备份\nGZC · "+(refreshed?"已显示加厚模型":"等待刷新")+"\nViz · "+(epoch==liveEpoch?"正在核对网格":"来源已切换"));
    SLNote(note);
    return note;
   });
  }catch(Exception error){
   ShowSceneThicknessStatus(File.Exists(local)?"来源 · 缓存模型，可另存副本。":error.GetBaseException().Message);
   SLNote(error.GetBaseException().Message+(File.Exists(local)?" 可另存加厚副本。":""));
   if(File.Exists(local))ThicknessApp.Show(local,unit,null,false);
  }finally{sceneThicknessReading=false;RefreshSceneAcquisitionActions();}
 }
 bool SceneRefreshThicknessMesh(string guid,MeshGeometry3D before,MeshGeometry3D after){
  GeometryModel3D shown;
  string id="scene:"+guid;
  if(liveScene==null||before==null||after==null||!liveScene.Models.TryGetValue(id,out shown))return false;
  var reference=shown.Geometry as MeshGeometry3D;
  if(reference==null||before.Bounds.IsEmpty||reference.Bounds.IsEmpty)return false;
  var a=before.Bounds;var b=reference.Bounds;
  double extent=Math.Max(a.SizeX,Math.Max(a.SizeY,a.SizeZ)),targetExtent=Math.Max(b.SizeX,Math.Max(b.SizeY,b.SizeZ));
  if(extent<=0||targetExtent<=0)return false;
  double scale=targetExtent/extent,tolerance=Math.Max(.0001,targetExtent*.005);
  var sourceBounds=new[]{a.X,a.Y,a.Z,a.SizeX,a.SizeY,a.SizeZ};
  var liveBounds=new[]{b.X,b.Y,b.Z,b.SizeX,b.SizeY,b.SizeZ};
  if(sourceBounds.Where((value,i)=>Math.Abs(value*scale-liveBounds[i])>tolerance).Any())return false;
  var mesh=scale==1?after:after.Clone();
  if(scale!=1){
   for(int i=0;i<mesh.Positions.Count;i++){
    var point=mesh.Positions[i];mesh.Positions[i]=new Point3D(point.X*scale,point.Y*scale,point.Z*scale);
   }
   mesh.Freeze();
  }
  SceneHighlightViz(null);
  shown.Geometry=mesh;
  SceneHighlightViz(sceneFollowGuid.Length>0?sceneFollowGuid:guid);
  LiveUpdateViews();
  return true;
 }
 void WatchThicknessVizReadback(){
  if(sceneThicknessUpdatedBinding==null||sceneThicknessReadbackBusy||!liveConnected)return;
  var now=DateTime.UtcNow;
  var origin=Json.Value(sceneThicknessUpdatedBinding,"source") as Dictionary<string,object>;
  if(!SameConfigurationPath(liveProject,Json.Str(origin,"project")))return;
  if(sceneThicknessReadbackUntil!=DateTime.MinValue&&now>=sceneThicknessReadbackUntil){
   sceneThicknessReadbackUntil=DateTime.MinValue;
   ShowSceneThicknessStatus("源 STL · 已更新并备份\nViz · 尚未读到新网格，重载后可点「刷新所选模型」核对");
  }
  if(sceneThicknessReadbackUntil==DateTime.MinValue||now<sceneThicknessNextReadback)return;
  sceneThicknessNextReadback=now.AddSeconds(5);
  RefreshSceneVizMesh(true);
 }
 async void RefreshSceneVizMesh(bool afterApply=false){
  if(!liveConnected||liveScene==null||sceneThicknessReadbackBusy)return;
  var origin=sceneThicknessUpdatedBinding==null?null:Json.Value(sceneThicknessUpdatedBinding,"source") as Dictionary<string,object>;
  bool pending=origin!=null&&SameConfigurationPath(liveProject,Json.Str(origin,"project"));
  var pendingBinding=pending?sceneThicknessUpdatedBinding:null;
  string previousToken=sceneThicknessPreviousToken;
  string focus=afterApply?"":sceneFollowGuid;
  var binding=focus.Length==0?(pending?sceneThicknessUpdatedBinding:SceneVizBinding):null;
  if(binding==null&&focus.Length==0){if(!afterApply)SLNote("先选中要刷新的 Viz 模型。");return;}
  sceneThicknessReadbackBusy=true;
  int epoch=liveEpoch;
  try{
   if(binding==null)binding=await SceneReadFollowedObject(focus);
   string guid=Json.Str(binding,"guid"),id="scene:"+guid;
   bool verifiesApplied=pending&&guid==Json.Str(pendingBinding,"guid");
   if(verifiesApplied){
    binding=new Dictionary<string,object>(binding);
    binding["source"]=new{pid=liveSourcePid,project=liveProject,service_port=liveServicePort};
   }
   var response=await SceneVizObjectRequest(new{action="display_mesh",binding,known_mesh_token=verifiesApplied?previousToken:null},true);
   if(epoch!=liveEpoch||(focus.Length>0&&sceneFollowGuid!=focus))return;
   var item=Json.Value(response,"item") as Dictionary<string,object>;
   if(item==null)throw new InvalidOperationException("Viz 未返回所选模型网格。");
   string token=Json.Str(item,"mesh_token");
   if(verifiesApplied&&(String.IsNullOrEmpty(previousToken)||token==previousToken)){
    ShowSceneThicknessStatus("源 STL · 已更新并备份\nViz · 仍返回旧网格，重载后 GZC 会继续核对");
    if(!afterApply)SLNote("Viz 仍返回加厚前的网格。请在 Viz 重载模型后再刷新。");
    return;
   }
   var model=await System.Threading.Tasks.Task.Run(()=>BuildVizMesh(item));
   GeometryModel3D shown;
   if(epoch!=liveEpoch||!liveScene.Models.TryGetValue(id,out shown))return;
   shown.Geometry=model.Geometry;
   sceneVizRenderTokens[id]=token;
   if(verifiesApplied&&ReferenceEquals(pendingBinding,sceneThicknessUpdatedBinding)){
    sceneThicknessUpdatedBinding=null;
    ShowSceneThicknessStatus("源 STL · 已更新并备份\nGZC · 已显示新网格\nViz · 已读到变化后的网格");
   }
   SceneHighlightViz(guid);
   SLNote("已刷新 GZC 中的 Viz 所选模型。");
  }catch(Exception error){if(epoch==liveEpoch&&!afterApply)SLNote(error.GetBaseException().Message);}
  finally{sceneThicknessReadbackBusy=false;}
 }
}
}
