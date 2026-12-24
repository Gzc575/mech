using System;using System.Collections.Generic;using System.Diagnostics;using System.IO;using System.Linq;using System.Threading.Tasks;using System.Windows;using System.Windows.Controls;using System.Windows.Media;using System.Windows.Media.Media3D;using System.Windows.Threading;
namespace MechMindExportTool {
// Each viewport owns transforms; immutable mesh/material assets can be shared.
public partial class GzcVizLiveLayer {
 public readonly Model3DGroup Root=new Model3DGroup();
 public readonly Dictionary<string,GeometryModel3D> Models=new Dictionary<string,GeometryModel3D>();
 readonly Dictionary<string,GeometryModel3D> assets=new Dictionary<string,GeometryModel3D>();
 readonly Dictionary<string,string> appearance=new Dictionary<string,string>();
 readonly Dictionary<string,string> runtimeKeys=new Dictionary<string,string>();
 readonly bool sceneColors;
 public GzcVizLiveLayer(bool lights=true,bool sceneColors=false){this.sceneColors=sceneColors;if(!lights)return;Root.Children.Add(new AmbientLight(Color.FromRgb(110,120,135)));Root.Children.Add(new DirectionalLight(Colors.White,new Vector3D(-1,-2,-3)));}
 public void Put(string id,GeometryModel3D asset){meshRevision++;GeometryModel3D old;if(Models.TryGetValue(id,out old))Root.Children.Remove(old);var m=new GeometryModel3D(asset.Geometry,asset.Material){BackMaterial=asset.BackMaterial,Transform=asset.Transform.Clone()};if(sceneColors&&(id=="ee"||id.StartsWith("link:")))m.Material=m.BackMaterial=SceneModelMaterial(id=="ee"?"#E1E5EC":"#ADCDBB",1);Models[id]=m;appearance.Remove(id);Root.Children.Add(m);}
 public void Asset(string id,GeometryModel3D asset){assets[id]=asset;}
 void Remove(string id){GeometryModel3D m;if(Models.TryGetValue(id,out m)){Root.Children.Remove(m);Models.Remove(id);meshRevision++;}runtimeKeys.Remove(id);appearance.Remove(id);}
 void Move(string id,double[] pose){GeometryModel3D m;if(pose.Length!=7||!Models.TryGetValue(id,out m))return;var next=Tool.VizPoseMatrix(pose);if(!GzcMeshBudget.Same(m.Transform.Value,next)){var transform=m.Transform as MatrixTransform3D;if(transform!=null&&!transform.IsFrozen)transform.Matrix=next;else m.Transform=new MatrixTransform3D(next);}}
 public void Apply(Dictionary<string,object> frame){
  var g=Json.Value(frame,"geometry") as Dictionary<string,object>;if(g==null)return;int n=0;foreach(var link in Json.Rows(Json.Value(g,"links")))Move("link:"+n++,Tool.LiveNumbers(Json.Value(link,"pose")));Move("ee",Tool.LiveNumbers(Json.Value(g,"ee_pose")));
  var scene=new HashSet<string>();
  var objects=Json.Rows(Json.Value(frame,"scene_objects"));
  var colors=sceneColors?SceneModelColors(objects):null;
  foreach(var obj in objects){
   string guid=Json.Str(obj,"guid"),id="scene:"+guid;
   scene.Add(id);Move(id,Tool.LiveNumbers(Json.Value(obj,"pose_in_world",Json.Value(obj,"pose"))));
   GeometryModel3D model;
   if(!Models.TryGetValue(id,out model))continue;
   string color=Json.Str(obj,"geometry_color","#969da8");
   if(colors!=null&&colors.ContainsKey(guid))color=colors[guid];
   double opacity=Json.Num(obj,"model_transparency",1);
   string style=color+"|"+opacity,previous;
   if(!appearance.TryGetValue(id,out previous)||previous!=style){
    model.Material=model.BackMaterial=SceneModelMaterial(color,opacity);
    appearance[id]=style;
   }
   bool visible=Json.Bool(obj,"visible",true)&&opacity>0;
   if(visible&&!Root.Children.Contains(model))Root.Children.Add(model);
   else if(!visible)Root.Children.Remove(model);
  }
  if(frame.ContainsKey("scene_objects"))foreach(string id in Models.Keys.Where(k=>k.StartsWith("scene:")&&!scene.Contains(k)).ToList())Remove(id);
  var active=new HashSet<string>();var b=Tool.LiveNumbers(Json.Value(g,"robot_base_pose"));if(b.Length!=7)return;var worldBase=CorrectionMath.Matrix(b);
  foreach(var obj in Json.Rows(Json.Value(g,"runtime_workobjects"))){string id="runtime:"+Json.Str(obj,"object_id",Json.Str(obj,"instance_id",(n++).ToString()));string key=Json.Str(obj,"gzc_mesh_key","model:"+Json.Str(obj,"workobject_config_name"));active.Add(id);string old;GeometryModel3D asset;if(runtimeKeys.TryGetValue(id,out old)&&old!=key)Remove(id);if(!Models.ContainsKey(id)){if(!assets.TryGetValue(key,out asset))continue;Put(id,asset);runtimeKeys[id]=key;}var p=Tool.LiveNumbers(Json.Value(obj,"workobject_in_robot"));if(p.Length==7)Move(id,CorrectionMath.Pose(CorrectionMath.Mul(worldBase,CorrectionMath.Matrix(p))));}
  foreach(string id in Models.Keys.Where(k=>k.StartsWith("runtime:")&&!active.Contains(k)).ToList())Remove(id);
 }
}
public partial class Tool {
 Process liveProcess;DispatcherTimer liveTimer;int liveEpoch,liveSourcePid;bool livePointsOnly,liveBusy,liveConnected,liveLoading,liveFirstScene,liveRobotFitted,liveSceneFitted;string liveSceneIssue="";string liveProject="",liveMessage="Viz 未连接";DateTime liveSample=DateTime.MinValue;double liveNextDiagnostics;
 GzcVizLiveLayer liveRobot,liveScene;ModelVisual3D liveRobotVisual,liveSceneVisual;CheckBox liveRobotFollow,liveSceneFollow;TextBlock liveRobotState,liveSceneState,liveRobotValues;Dictionary<string,object> liveFrame;readonly List<Task> liveMeshTasks=new List<Task>();
 public static double[] LiveNumbers(object raw){return Numbers(raw);}
 void InitVizLive(){
  var rt=(DockPanel)robotPage.Children.Cast<UIElement>().First(x=>Grid.GetRow(x)==1);var robotTools=rt.Children.OfType<WrapPanel>().First();robotTools.Children.Insert(0,RPButton("同步 Viz",SyncRobotViz,true));liveRobotFollow=new CheckBox{Content="跟随 Viz",IsChecked=true,Margin=new Thickness(8,6,12,6),ToolTip="跟随机器人、夹具及场景；观察视角自己控制。关闭后恢复独立预览，已有草稿保留。"};robotTools.Children.Insert(1,liveRobotFollow);robotTools.Children.Add(RPButton("断开实时 Viz",LiveDisconnect));liveRobotState=RPText(liveMessage);DockPanel.SetDock(liveRobotState,Dock.Bottom);rt.Children.Insert(0,liveRobotState);liveRobotValues=RPText("");DockPanel.SetDock(liveRobotValues,Dock.Bottom);rt.Children.Insert(1,liveRobotValues);
  robotTools.Children.Add(RPButton("复制实时 TCP",()=>{if(!liveConnected||liveFrame==null||(DateTime.UtcNow-liveSample).TotalSeconds>3)throw new Exception("实时数据已过期，请重新连接。");Clipboard.SetText(RobotValueCodec.WritePose(LiveTcp(liveFrame),"quaternion",robotConvention,false,false));}));
  liveSceneFollow=new CheckBox{Content="跟随 Viz 场景",IsChecked=true,Margin=new Thickness(5,6,5,6),ToolTip="显示 Viz 实时场景，点云保留拍照时的位置。"};
  liveSceneState=SLText(liveMessage);liveSceneState.FontSize=11;MountSceneLiveActions();
  liveRobotFollow.Click+=(s,e)=>LiveResumeViews();liveSceneFollow.Click+=(s,e)=>LiveResumeViews();sceneMoveCad.Checked+=(s,e)=>{liveSceneFollow.IsChecked=false;LiveUpdateViews();RefreshSceneAcquisitionActions();};sceneMoveCad.Unchecked+=(s,e)=>{liveSceneFollow.IsChecked=SceneFollowingViz;LiveUpdateViews();RefreshSceneAcquisitionActions();};
  liveTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};liveTimer.Tick+=(s,e)=>LiveTick();InitToolViews();InitSelectedPoint();InitLivePerformance();LiveUpdateViews();window.Closed+=(s,e)=>LiveStop();
 }
 bool LiveRobotShown{get{return liveRobotFollow!=null&&liveRobotFollow.IsChecked==true;}}
 bool LiveSceneShown{get{return liveSceneFollow!=null&&liveSceneFollow.IsChecked==true;}}
 void LiveStop(){liveNextDiagnostics=0;LiveStopRendering();SelectedStop();liveEpoch++;liveTimer.Stop();liveConnected=false;liveSourcePid=0;livePointsOnly=false;liveBusy=liveLoading=false;if(liveProcess!=null){try{liveProcess.StandardInput.WriteLine("{\"action\":\"exit\"}");liveProcess.StandardInput.Flush();}catch{}liveProcess=null;}}
 void LiveSend(string action){if(liveProcess==null||liveProcess.HasExited)throw new Exception("Viz 跟随连接已结束。");liveBusy=true;liveProcess.StandardInput.WriteLine(Json.Write(new{action=action,request_id=liveEpoch,metadata_ms=1000/liveInfoHz,compact=true}));liveProcess.StandardInput.Flush();}
 void LiveConnect(bool scene,int scenePid=0,string runtime=null){try{if(liveBusy)return;if(scenePid==0&&!RPSelectSource())return;int pid=scenePid==0?robotSourcePid:scenePid;LiveStop();int epoch=liveEpoch;liveMessage="正在连接 Viz…";liveFirstScene=true;liveRobotFitted=liveSceneFitted=false;liveProject="";sceneVizRenderTokens.Clear();liveServicePort=0;liveFrame=null;liveLastFrameSequence=-1;liveCosts.Clear();liveLastInfo=DateTime.MinValue;liveRobot=liveScene=null;LiveUpdateViews();liveProcess=StartWorker("viz_scene_reader.py","",data=>{if(epoch==liveEpoch)LiveEvent(data);},code=>{if(epoch==liveEpoch)LiveFail("Viz 读取进程已结束，请重新连接。");},null,runtime);liveBusy=true;LiveWriteUtf8(Json.Write(new{action="attach",pid,project=scene&&scenePid==0?sceneVizProject:"",request_id=epoch}));}catch(Exception ex){LiveFail(ex.GetBaseException().Message);}}
 void LiveDisconnect(){LiveStop();liveMessage="已断开 Viz · 画面保留最后一帧";LiveStates();}
 void LiveFail(string reason){LiveStopRendering();SelectedStop();liveBusy=liveLoading=false;liveConnected=false;var issue=RecordUiIssue(reason,"机器人");liveMessage="跟随已暂停 · "+issue.Title+" · "+issue.Advice;if(liveRobotState!=null)liveRobotState.ToolTip=reason;if(liveSceneState!=null)liveSceneState.ToolTip=reason;liveTimer.Stop();LiveStates();}
 void LiveStates(){string text=liveMessage;if(liveConnected&&!livePointsOnly){bool delayed=(DateTime.UtcNow-liveSample).TotalSeconds>3;text=delayed?"采样延迟 · 显示最后一帧":"Viz 已连接 · "+liveSample.ToLocalTime().ToString("HH:mm:ss.fff")+" · "+(Json.Bool(Json.Value(liveFrame,"execution") as Dictionary<string,object>,"running")?"执行中":"停止");}liveRobotState.Text=LiveRobotShown?text:"独立预览 · "+text;if(liveRobotValues!=null)liveRobotValues.Visibility=liveConnected&&!livePointsOnly&&(DateTime.UtcNow-liveSample).TotalSeconds<=3?Visibility.Visible:Visibility.Collapsed;if(liveSceneState!=null)liveSceneState.Text=LiveSceneShown?(liveSceneIssue.Length>0?"未叠加 Viz · "+liveSceneIssue:text):"实时跟随已暂停";}
 void LiveTick(){bool visible=robotPage.IsVisible&&window.WindowState!=WindowState.Minimized||!livePauseHidden&&(LiveRobotShown||LiveSceneShown)||LiveRobotShown&&LiveRobotVisible||LiveSceneShown&&LiveSceneVisible||(selectedWatch!=null&&selectedWatch.IsChecked==true&&robotPage.IsVisible&&window.WindowState!=WindowState.Minimized);if(!liveConnected||liveBusy||liveLoading)return;double now=liveClock.Elapsed.TotalSeconds;try{if(now>=liveNextDiagnostics){liveNextDiagnostics=now+2;LiveSend("failure_diagnostics");return;}if(!visible||now<liveNextPoll||SelectedDispatch()||livePointsOnly)return;double interval=1/livePoseHz;liveNextPoll=liveNextPoll<=0||now-liveNextPoll>interval?now+interval:liveNextPoll+interval;LiveSend("poll");}catch(Exception ex){LiveFail(ex.Message);}}

 async void LiveEvent(Dictionary<string,object> data){int epoch=liveEpoch;try{if((int)Json.Num(data,"request_id",epoch)!=epoch)return;string ev=Json.Str(data,"event");if(ev=="error"){LiveFail(Json.Str(data,"message"));return;}if(ev=="attached"){liveServicePort=(int)Json.Num(data,"service_port");liveConnected=true;liveSourcePid=(int)Json.Num(data,"pid");liveProject=Json.Str(data,"project");RefreshRobotWorkpieceLibrary(liveProject);liveFrame=data;livePointsOnly=Json.Bool(data,"points_only");SelectedStart((int)Json.Num(data,"pid"));if(livePointsOnly){liveBusy=liveLoading=false;liveMessage="Viz 已连接 · 原生定点读取";liveTimer.Start();LiveStates();return;}LiveSend("scene");return;}if(ev=="failure_diagnostics"){liveBusy=false;AcceptVizFailureDiagnostics(data);return;}if(ev=="selected_target"){SelectedTarget(data);return;}if(ev=="scene_begin"){liveLoading=true;liveMeshTasks.Clear();liveRobot=new GzcVizLiveLayer();liveScene=new GzcVizLiveLayer(false,true);return;}if(ev=="mesh"){var item=(Dictionary<string,object>)data["item"];var r=liveRobot;var sc=liveScene;liveMeshTasks.Add(LiveBuild(item,epoch,r,sc,false));return;}if(ev=="scene_ready"){await Task.WhenAll(liveMeshTasks.ToArray());if(epoch!=liveEpoch)return;liveLoading=false;LiveAcceptFrame(data);if(liveFirstScene){liveFirstScene=false;LiveUpdateViews();}liveTimer.Start();LiveStartRendering();return;}if(ev=="frame"){if(!liveConnected)return;if(Json.Bool(data,"reload_required")){LiveSend("scene");return;}foreach(var item in Json.Rows(Json.Value(data,"scene_meshes")))await LiveBuild(item,epoch,liveRobot,liveScene,false);foreach(var item in Json.Rows(Json.Value(data,"runtime_meshes")))await LiveBuild(item,epoch,liveRobot,liveScene,true);if(epoch!=liveEpoch)return;LiveAcceptFrame(data);}}
 catch(Exception ex){if(epoch==liveEpoch)LiveFail(ex.GetBaseException().Message);}}
 async Task LiveBuild(Dictionary<string,object> item,int epoch,GzcVizLiveLayer robot,GzcVizLiveLayer scene,bool asset){var built=await Task.Run(()=>BuildVizMesh(item));if(epoch!=liveEpoch||robot!=liveRobot||scene!=liveScene)return;string id=Json.Str(item,"id");if(id.StartsWith("scene:"))sceneVizRenderTokens[id]=Json.Str(item,"mesh_token");if(asset){robot.Asset(id,built);scene.Asset(id,built);}else{robot.Put(id,built);scene.Put(id,built);}}
 void LiveAcceptFrame(Dictionary<string,object> data){if(!LiveAcceptSequence(data))return;var measure=Stopwatch.StartNew();var merged=liveFrame==null?new Dictionary<string,object>():new Dictionary<string,object>(liveFrame);foreach(var item in data)merged[item.Key]=item.Value;liveFrame=merged;liveSample=DateTime.UtcNow;liveBusy=false;
  if(LiveRobotShown&&(!livePauseHidden||LiveRobotVisible))liveRobot.Receive(data,liveClock.Elapsed.TotalSeconds,liveSmoothDisplay,liveDisplayDelayMs/1000);if(LiveSceneShown&&(!livePauseHidden||LiveSceneVisible))liveScene.Receive(data,liveClock.Elapsed.TotalSeconds,liveSmoothDisplay,liveDisplayDelayMs/1000);
  bool info=data.ContainsKey("scene_objects")||(liveSample-liveLastInfo).TotalSeconds>=1/liveInfoHz;if(info){liveLastInfo=liveSample;LiveUpdateViews();if(robotPage.IsVisible){var g=Json.Value(merged,"geometry") as Dictionary<string,object>;var tcp=LiveTcp(merged);var cfg=Json.Value(merged,"config") as Dictionary<string,object>;var display=Numbers(Json.Value(cfg,"joint_positions_display"));liveRobotValues.Text="Viz 读回 TCP（基座 mm / qw qx qy qz） "+RobotValueCodec.WritePose(tcp,"quaternion",robotConvention,false,false)+"\n关节"+(display.Length>0?"（Viz 显示值） ":"（原生 rad / m） ")+RobotValueCodec.Line(display.Length>0?display:Numbers(Json.Value(g,"joint_positions")));}LiveStates();}else UpdateToolViews(false);
  measure.Stop();var timing=Json.Value(data,"timing") as Dictionary<string,object>;if(timing!=null)LiveRecordCost(Json.Num(timing,"read_ms"),measure.Elapsed.TotalMilliseconds);
 }

 static double[] LiveTcp(Dictionary<string,object> data){var g=(Dictionary<string,object>)data["geometry"];return CorrectionMath.Pose(CorrectionMath.Mul(CorrectionMath.Inv(CorrectionMath.Matrix(Numbers(g["robot_base_pose"]))),CorrectionMath.Matrix(Numbers(g["tcp_pose"]))));}
 void LiveUpdateViews(){
  if(liveRobotVisual==null){liveRobotVisual=new ModelVisual3D();robotViewport.Children.Add(liveRobotVisual);}bool robotOn=LiveRobotShown&&liveRobot!=null;if(!object.ReferenceEquals(liveRobotVisual.Content,robotOn?liveRobot.Root:null))liveRobotVisual.Content=robotOn?liveRobot.Root:null;var original=robotViewport.Children[0] as ModelVisual3D;if(original!=null&&!object.ReferenceEquals(original.Content,robotOn?null:robotModels))original.Content=robotOn?null:robotModels;robotEmpty.Visibility=robotOn||robotMeshes.Count>0?Visibility.Collapsed:Visibility.Visible;
  if(liveSceneVisual==null){liveSceneVisual=new ModelVisual3D();sceneViewport.Children.Add(liveSceneVisual);}liveSceneIssue="";Model3D sceneContent=null;if(LiveSceneShown&&liveScene!=null&&liveFrame!=null){try{var transform=LiveSceneTransform(liveFrame);if(liveScene.Root.Transform.Value!=transform.Value)liveScene.Root.Transform=transform;sceneContent=liveScene.Root;}catch(Exception ex){liveSceneIssue=ex.Message;}}
  if(!object.ReferenceEquals(liveSceneVisual.Content,sceneContent))liveSceneVisual.Content=sceneContent;bool editing=!robotOn;robotPanes.First(p=>p.Key=="位姿编辑").Body.IsEnabled=editing;robotApply.IsEnabled=editing&&robotReady&&!robotBusy&&!robotDirty&&robotPreview!=null;if(robotOn){robotInfo.Text="跟随来源："+liveProject;robotStatus.Text="实时跟随 · 点击“调整目标”进入独立预览 · 观察视角自行控制";if(!liveRobotFitted&&robotPage.IsVisible&&robotViewport.ActualWidth>0){LiveFitRobot();liveRobotFitted=true;}}if(liveSceneVisual.Content!=null&&!liveSceneFitted&&scenePage.IsVisible&&sceneStage.ActualWidth>0&&((sceneCad==null&&sceneDots==null)||sceneVizPickView)){LiveFitScene();liveSceneFitted=true;}var robotStage=robotPanes.First(p=>p.Key=="机器人与夹具").Body as Grid;if(robotStage!=null){var caption=robotStage.Children.OfType<TextBlock>().FirstOrDefault();if(caption!=null)caption.Text=robotOn?"Viz 实时跟随 / 观察视角独立":"独立预览 / 拖动旋转 · 右键平移 · 滚轮缩放";}var sceneLegend=sceneOverlay.Children.OfType<TextBlock>().LastOrDefault();if(sceneLegend!=null)sceneLegend.Text=liveSceneVisual.Content!=null?"Viz：分组配色 · 子层浅色 · 金色为选中模型\n定位数据：STL · 单色点云 · 观察视角独立":"STL / 实拍点云\n左键旋转 · 右键 / 中键平移 · 滚轮缩放";if(sceneCad==null&&sceneDots==null)sceneFrame.Text=liveSceneVisual.Content!=null?"当前显示 Viz 实时场景（世界坐标）；拍照后可叠加定位数据。":"先选择物体，模型会立即显示；拍照后加入点云。";ConverterSetBusy();RefreshSceneWorkspaceState();LiveStates();UpdateToolViews();
 }
 MatrixTransform3D LiveSceneTransform(Dictionary<string,object> data){
  if(sceneVizPickView)return new MatrixTransform3D(Matrix3D.Identity);
  if(!string.IsNullOrWhiteSpace(sceneVizProject)&&!string.Equals(Path.GetFullPath(sceneVizProject).TrimEnd('\\','/'),Path.GetFullPath(liveProject).TrimEnd('\\','/'),StringComparison.OrdinalIgnoreCase))throw new Exception("当前 Vision 配对的 Viz 工程与跟随来源不同。");
  var g=(Dictionary<string,object>)data["geometry"];if(sceneCad==null&&sceneDots==null)return new MatrixTransform3D(Matrix3D.Identity);
  var worldBase=CorrectionMath.Matrix(Numbers(g["robot_base_pose"]));var localBase=CorrectionMath.Inv(worldBase);if(sceneCloudFrame=="robot_base")return VizPoseTransform(CorrectionMath.Pose(localBase));
  if(sceneCalibration==null)throw new Exception("需要所选工程的相机外参，才能和点云叠加。");var captured=sceneCaptureSnapshot==null?null:Json.Value(sceneCaptureSnapshot,"camera_capture") as Dictionary<string,object>;if(captured!=null&&Json.Str(sceneCalibration,"camera_serial").Length>0&&Json.Str(captured,"serial").Length>0&&Json.Str(sceneCalibration,"camera_serial")!=Json.Str(captured,"serial"))throw new Exception("点云相机与外参序列号不一致。");var bc=SceneReadMatrix(Json.Value(sceneCalibration,"matrix"));if(Json.Str(sceneCalibration,"mode")=="hand"){if(sceneCaptureSnapshot==null||!Json.Bool(sceneCaptureSnapshot,"paired"))throw new Exception("手上相机需要拍照时配对的法兰位姿。");var flange=Numbers(Json.Value(sceneCaptureSnapshot,"flange_in_base"));if(flange.Length!=7)throw new Exception("拍照时法兰位姿不完整。");bc=CorrectionMath.Mul(CorrectionMath.Matrix(flange),bc);}return VizPoseTransform(CorrectionMath.Pose(CorrectionMath.Mul(CorrectionMath.Inv(bc),localBase)));
 }
 void LiveFitScene(){if(liveSceneVisual==null||liveSceneVisual.Content==null){SLNote("请先连接 Viz，并核对工程与外参。");return;}var bounds=liveScene.Root.Bounds;if(bounds.IsEmpty)return;sceneCenter=new Point3D(bounds.X+bounds.SizeX/2,bounds.Y+bounds.SizeY/2,bounds.Z+bounds.SizeZ/2);sceneDistance=GzcOrbitController.FitDistance(bounds,sceneStage.RenderSize,sceneCamera.FieldOfView);ScenePositionCamera();}
 void LiveFitRobot(){if(liveRobot==null)return;var bounds=liveRobot.Root.Bounds;if(bounds.IsEmpty)return;robotCenter=new Point3D(bounds.X+bounds.SizeX/2,bounds.Y+bounds.SizeY/2,bounds.Z+bounds.SizeZ/2);robotDistance=GzcOrbitController.FitDistance(bounds,robotViewport.RenderSize,robotCamera.FieldOfView);RPView();}
 void SyncRobotViz(){
  if(liveBusy)return;
  liveRobotFollow.IsChecked=true;
  if(liveConnected&&liveProcess!=null&&!liveProcess.HasExited){
   RefreshRobotWorkpieceLibrary(liveProject,true);
   LiveResumeViews();
  }else LiveConnect(false);
 }
 void LiveBeginRobotEdit(){
  if(robotBusy)return;
  bool reuse=robotReady&&robotWorker!=null&&!robotWorker.HasExited&&
   (!liveConnected||String.Equals(robotSourceProject,liveProject,StringComparison.OrdinalIgnoreCase));
  if(!reuse||!RobotVizToolMatches()){reuse=false;RPAttach(true);}
  else{
   liveRobotFollow.IsChecked=false;
   LiveUpdateViews();
  }
  if(reuse||robotBusy)RobotChooseTargetKind(true);
 }
}
}
