using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace MechMindExportTool {
public sealed class CameraPositionRow {
 public double[] EditorWorldTarget{get;set;}
 public string EditorModel{get;set;}
 public double[] CopyWorldTarget{get;set;}
 public string Collision{get;set;}public string Name{get;set;}public string Xyz{get;set;}public string Delta{get;set;}public string Distance{get;set;}public string Angle{get;set;}public string Calibration{get;set;}public double[] LocalPose{get;set;}public string Guid{get;set;}public double[] CurrentPose{get;set;}
}
public partial class Tool {
 static string CameraCalibrationLabel(string path){return String.IsNullOrWhiteSpace(path)?"—":Path.GetFileName(Path.GetDirectoryName(path));}
 void SceneCameraModelDialog(){ShowCameraPositionReview();}
 void AddCameraReviewAxes(Model3DGroup group,double[] origin,double length){
  var parent=CorrectionMath.Matrix(origin);
  for(int axis=0;axis<3;axis++){
   var half=new[]{.002,.002,.002};half[axis]=length/2;var local=new[]{0.0,0,0,1,0,0,0};local[axis]=length/2;
   var item=new Dictionary<string,object>{{"half_lengths",half},{"pose",CorrectionMath.Pose(CorrectionMath.Mul(parent,CorrectionMath.Matrix(local)))},{"color",new[]{"#F26464","#5CDD83","#5D9FFF"}[axis]}};
   group.Children.Add(BuildVizMesh(item));
  }
 }
 void ShowCameraPositionReview(){ShowCameraPositionReviewFor(null,null);}
 void ShowCameraPositionReviewFor(string selectedGuid,string selectedProject){
  if(cameraReviewWindow!=null){if(cameraReviewWindow.WindowState==WindowState.Minimized)cameraReviewWindow.WindowState=WindowState.Normal;cameraReviewWindow.Activate();if(cameraReviewSelectionRequest!=null)cameraReviewSelectionRequest(selectedGuid,selectedProject);return;}
  if(sceneBusy)return;
  var dialog=new Window{Title="相机在工作站中的位置核对",Width=1250,Height=850,MinWidth=900,MinHeight=650,WindowStartupLocation=WindowStartupLocation.CenterOwner,Owner=window,FontFamily=window.FontFamily,Background=GzcTheme.Brush("Background","#F2F5FA")};dialog.Resources.MergedDictionaries.Add(window.Resources);cameraReviewWindow=dialog;dialog.Closed+=(s,e)=>{if(cameraReviewWindow==dialog){cameraReviewWindow=null;cameraReviewSelectionRequest=null;}};
  var page=new Grid{Margin=new Thickness(16)};page.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});page.RowDefinitions.Add(new RowDefinition());page.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});dialog.Content=page;
  var header=new StackPanel();page.Children.Add(header);
  header.Children.Add(SLText("相机管理",true));
  var source=new DockPanel();var vision=new TextBox{Text=sceneVisionPath.Length>0?sceneVisionPath:stationSelectedVision};var viz=new TextBox{Text=selectedProject??sceneVizProject};
  var contextLabel=SLText("沿用当前工程，Viz 自动匹配对应会话");contextLabel.TextWrapping=TextWrapping.Wrap;var changeSource=SLButton("选择 / 更换工程",()=>{});DockPanel.SetDock(changeSource,Dock.Right);source.Children.Add(changeSource);source.Children.Add(contextLabel);header.Children.Add(source);
  var status=SLText("优先读取 Viz 当前会话，包含未保存的修改。");var coordinates=SLText("");header.Children.Add(coordinates);header.Children.Add(status);
  var toolbar=new WrapPanel();header.Children.Add(toolbar);
  var stage=new Grid{Background=new SolidColorBrush(Color.FromRgb(22,32,44)),ClipToBounds=true,Margin=new Thickness(0,5,0,8)};Grid.SetRow(stage,1);page.Children.Add(stage);
  var viewport=new Viewport3D();var eye=new PerspectiveCamera{FieldOfView=43,NearPlaneDistance=.001,FarPlaneDistance=200};viewport.Camera=eye;stage.Children.Add(viewport);
  var models=new Model3DGroup();models.Children.Add(new AmbientLight(Colors.Gray));models.Children.Add(new DirectionalLight(Colors.White,new Vector3D(-1,-2,-3)));viewport.Children.Add(new ModelVisual3D{Content=models});
  var station=new Model3DGroup();var existing=new Model3DGroup();var proposed=new Model3DGroup();var axes=new Model3DGroup();models.Children.Add(station);models.Children.Add(existing);models.Children.Add(proposed);models.Children.Add(axes);var collisionModels=new Model3DGroup();models.Children.Add(collisionModels);
  var orbit=new GzcOrbitController(eye);orbit.SyncLegacy(-50,25,new Point3D(),4);orbit.Bind(stage,()=>{});
  Action<Rect3D> fit=b=>{if(b.IsEmpty)return;orbit.Center=new Point3D(b.X+b.SizeX/2,b.Y+b.SizeY/2,b.Z+b.SizeZ/2);orbit.Distance=GzcOrbitController.FitDistance(b,stage.RenderSize,eye.FieldOfView);orbit.Apply(true);};
  GzcViewNavigation.Add(stage,orbit,()=>{},()=>fit(models.Bounds));
  var legend=new TextBlock{Text="橙色：已有相机　绿色：计算位置　灰色：工作站\n世界坐标 / m · 青线为拍摄方向",Foreground=Brushes.LightSteelBlue,Margin=new Thickness(10),VerticalAlignment=VerticalAlignment.Bottom,IsHitTestVisible=false};stage.Children.Add(legend);
  var table=new DataGrid{AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,IsReadOnly=true,Height=160,SelectionMode=DataGridSelectionMode.Single};Grid.SetRow(table,2);page.Children.Add(table);
  var resetCameraLayout=CameraReviewLayout(page,table,dialog);
  foreach(var column in new[]{new[]{"Viz 已有相机","Name"},new[]{"碰撞","Collision"},new[]{"世界 XYZ / mm","Xyz"},new[]{"到当前计算位置 ΔXYZ / mm","Delta"},new[]{"距离 / mm","Distance"},new[]{"角差 / °","Angle"},new[]{"位置相同的标定记录","Calibration"}})table.Columns.Add(new DataGridTextColumn{Header=column[0],Binding=new Binding(column[1]),Width=column[1]=="Name"?new DataGridLength(1,DataGridLengthUnitType.Star):DataGridLength.Auto});
  Dictionary<string,object> report=null,reviewSource=null;bool busy=false,closed=false,stationRequested=false,collisionRequested=false;var reviewGeometry=new Dictionary<string,GeometryModel3D>();
  var hitCameras=new Dictionary<GeometryModel3D,string>();var undo=new List<string>();var redo=new List<string>();
  Func<Dictionary<string,object>> nativeEditorSource=()=>Json.Value(report,"source_info")==null
   ?Json.Value(report,"selection_source") as Dictionary<string,object>:null;
  Func<CameraPositionRow,bool> editorCanLocate=row=>row!=null&&row.EditorWorldTarget!=null&&row.EditorWorldTarget.Length==7&&
   String.Equals(Path.GetExtension(row.EditorModel),".dae",StringComparison.OrdinalIgnoreCase)
   &&table.Items.Cast<CameraPositionRow>().Count(candidate=>candidate.Name==row.Name)==1;
  Point pickStart=new Point();stage.PreviewMouseLeftButtonDown+=(s,e)=>pickStart=e.GetPosition(stage);
  stage.MouseLeftButtonUp+=(s,e)=>{if((e.GetPosition(stage)-pickStart).Length>5||busy)return;RayMeshGeometry3DHitTestResult nearest=null;
   VisualTreeHelper.HitTest(viewport,null,h=>{var ray=h as RayMeshGeometry3DHitTestResult;if(ray!=null&&hitCameras.ContainsKey(ray.ModelHit as GeometryModel3D)&&(nearest==null||ray.DistanceToRayOrigin<nearest.DistanceToRayOrigin))nearest=ray;return HitTestResultBehavior.Continue;},new PointHitTestParameters(e.GetPosition(viewport)));
   if(nearest!=null){string guid=hitCameras[(GeometryModel3D)nearest.ModelHit];table.SelectedItem=table.Items.Cast<CameraPositionRow>().FirstOrDefault(row=>row.Guid==guid);table.ScrollIntoView(table.SelectedItem);}
  };
  Func<double[],string> line=values=>String.Join(" / ",values.Select(v=>v.ToString("0.###",SI)));
  Func<bool,bool,Task<bool>> ensureContext=async (prompt,force)=>{
   busy=true;source.IsEnabled=false;SceneBusy(true);
   try{
    var context=await CameraContextRequest(vision.Text.Trim(),viz.Text.Trim());if(closed)return false;var solution=Json.Value(context,"solution") as Dictionary<string,object>;var chosen=Json.Value(context,"selected_project") as Dictionary<string,object>;
    viz.Text=Json.Str(context,"project");reviewSource=Json.Value(context,"source_info") as Dictionary<string,object>;
    if(prompt&&(chosen==null||force))chosen=ChooseCameraSourceProject(context,dialog);
    if(chosen!=null&&Json.Bool(chosen,"browse")){context=await CameraContextRequest(Json.Str(chosen,"path"),viz.Text);solution=Json.Value(context,"solution") as Dictionary<string,object>;chosen=Json.Value(context,"selected_project") as Dictionary<string,object>;}
    if(chosen==null){contextLabel.Text="尚未选择相机工程 · 点击添加相机后选择一次即可";return false;}
    solution["viz_project"]=viz.Text;
    string path=Json.Str(chosen,"path");
    if(sceneVisionPath!=path||sceneCalibration==null){if(!await SceneApplyProjectAsync(solution,chosen))throw new Exception("相机工程未带入，请查看场景定位提示。");}
    vision.Text=path;sceneVizProject=viz.Text;stationSelectedVision=path;StationSaveState();SaveSceneCurrent();SaveSceneLibrary(false);SceneRefreshHeader();
    contextLabel.Text="Vision："+Path.GetFileNameWithoutExtension(path)+"   ·   Viz："+(viz.Text.Length==0?"未找到已打开工程":Path.GetFileName(viz.Text.TrimEnd('\\','/')));contextLabel.ToolTip="Vision："+path+"\nViz："+viz.Text;
    return vision.Text.Length>0&&viz.Text.Length>0;
   }catch(Exception error){status.Text=error.GetBaseException().Message;return false;}
   finally{busy=false;source.IsEnabled=true;SceneBusy(false);}
  };
  Func<Task> load=async ()=>{
   if(busy)return;busy=true;report=null;coordinates.Text="";table.ItemsSource=null;station.Children.Clear();existing.Children.Clear();proposed.Children.Clear();axes.Children.Clear();collisionModels.Children.Clear();source.IsEnabled=false;SceneBusy(true);status.Text="正在读取当前采集步骤、标定和 Viz 当前会话…";
   try{
    if(vision.Text.Trim().Length==0||viz.Text.Trim().Length==0)throw new Exception("选择要核对的 Vision 与 Viz 工程文件。");
    string folder=Path.Combine(cacheFolder,"camera_position_reviews");Directory.CreateDirectory(folder);string id=Guid.NewGuid().ToString("N"),request=Path.Combine(folder,id+".request.json"),output=Path.Combine(folder,id+".report.json");
    File.WriteAllText(request,Json.Write(new{vision_path=vision.Text.Trim(),project=viz.Text.Trim(),suite=Suite,frames_path=CameraFramesFile,prefer_live=true,live_pid=Json.Num(reviewSource,"pid"),live_port=Json.Num(reviewSource,"port"),live_created=Json.Value(reviewSource,"created"),mesh_cache=Path.Combine(cacheFolder,"camera_meshes_v1"),include_station=stationRequested,include_collision=collisionRequested,selected_guid=selectedGuid,capture_guid=Json.Str(sceneCalibration,"capture_guid"),camera_serial=Json.Str(sceneCalibration,"camera_serial")}),new UTF8Encoding(false));
    await SceneProcess(CameraSessionPython(),"-I -X utf8 -B "+Quote(Path.Combine(home,"程序","camera_position_report.py"))+" "+Quote(request)+" "+Quote(output));
    var loaded=await Task.Run(()=>Json.Read(File.ReadAllText(output,Encoding.UTF8)));if(closed)return;
    var built=await Task.Run(()=>Json.Rows(Json.Value(loaded,"meshes")).Select(item=>{string path=Json.Str(item,"mesh_file"),key=path+"|"+Json.Str(item,"color")+"|"+Json.Num(item,"opacity",1);GeometryModel3D model;
     if(path.Length>0&&reviewGeometry.TryGetValue(key,out model)){model=new GeometryModel3D(model.Geometry,model.Material){BackMaterial=model.BackMaterial,Transform=VizPoseTransform(Numbers(Json.Value(item,"pose")))};model.Freeze();}
     else{model=BuildVizMesh(item);if(path.Length>0){if(reviewGeometry.Count>48)reviewGeometry.Clear();reviewGeometry[key]=model;}}
     return Tuple.Create(Json.Str(item,"category"),model,Json.Str(item,"id"));}).ToArray());if(closed)return;
    station.Children.Clear();existing.Children.Clear();proposed.Children.Clear();axes.Children.Clear();collisionModels.Children.Clear();
    hitCameras.Clear();foreach(var item in built){(item.Item1=="collision"?collisionModels:item.Item1=="station"?station:item.Item1=="existing"?existing:proposed).Children.Add(item.Item2);if(item.Item1=="existing")hitCameras[item.Item2]=item.Item3;}
    AddCameraReviewAxes(axes,Numbers(Json.Value(loaded,"robot_base")),.3);AddCameraReviewAxes(axes,Numbers(Json.Value(loaded,"optical_pose")),.12);
    var ray=CorrectionMath.Matrix(Numbers(Json.Value(loaded,"optical_pose")));var offset=CorrectionMath.Matrix(new[]{0.0,0,.25,1,0,0,0});axes.Children.Add(BuildVizMesh(new Dictionary<string,object>{{"half_lengths",new[]{.0015,.0015,.25}},{"pose",CorrectionMath.Pose(CorrectionMath.Mul(ray,offset))},{"color","#56E6F0"}}));
    table.ItemsSource=Json.Rows(Json.Value(loaded,"rows")).Select(row=>new CameraPositionRow{Guid=Json.Str(row,"guid"),EditorModel=Json.Str(row,"editor_model"),CurrentPose=Numbers(Json.Value(row,"local_pose")),EditorWorldTarget=Numbers(Json.Value(row,"editor_world_target")),CopyWorldTarget=Numbers(Json.Value(row,"copy_world_target")),Collision=Json.Value(row,"collision_enabled")==null?"未返回":Json.Bool(row,"collision_enabled")?"已开启":"已关闭",Name=Json.Str(row,"name"),Xyz=line(Numbers(Json.Value(row,"xyz_mm"))),Delta=Json.Value(row,"delta_mm")==null?"未验证":line(Numbers(Json.Value(row,"delta_mm"))),Distance=Json.Value(row,"distance_mm")==null?"—":Json.Num(row,"distance_mm").ToString("0.###",SI),Angle=Json.Value(row,"angle_deg")==null?"—":Json.Num(row,"angle_deg").ToString("0.###",SI),Calibration=CameraCalibrationLabel(Json.Str(row,"matching_calibration")),LocalPose=Numbers(Json.Value(row,"proposed_local_pose"))}).ToArray();
    report=loaded;reviewSource=Json.Value(loaded,"source_info") as Dictionary<string,object>;var sharedHistory=CameraHistoryFor(reviewSource,Json.Str(loaded,"project"),Json.Bool(loaded,"editable_camera_copy"));undo=sharedHistory.Undo;redo=sharedHistory.Redo;var camera=Json.Value(loaded,"camera") as Dictionary<string,object>;var calibration=Json.Value(loaded,"calibration") as Dictionary<string,object>;
    if(selectedGuid!=null){table.SelectedItem=table.Items.Cast<CameraPositionRow>().FirstOrDefault(r=>r.Guid==selectedGuid);vision.Text=Json.Str(calibration,"vision_path",vision.Text);selectedGuid=null;}else if(table.Items.Count==1)table.SelectedItem=table.Items[0];
    coordinates.Text=Json.Str(camera,"ip")+" · "+Json.Str(calibration,"camera_serial")+"　光心在机器人基座下 XYZ / mm："+line(Numbers(Json.Value(loaded,"base_xyz_mm")));
    coordinates.ToolTip="标定："+Json.Str(calibration,"path")+"\n世界 XYZ / mm："+line(Numbers(Json.Value(loaded,"xyz_mm")));
    status.Text=Json.Str(Json.Value(loaded,"model_frame") as Dictionary<string,object>,"message")+"\n当前采集步骤："+Json.Str(camera,"step")+" · 标定："+Path.GetFileName(Path.GetDirectoryName(Json.Str(calibration,"path")))+" · "+Json.Str(loaded,"source")+"，未代表实机验证"+(Json.Bool(loaded,"shape_substitution")?" · ULTRA M-GL 预览采用 ULTRA M 外形":"");
    var warnings=Json.Value(loaded,"warnings") as System.Collections.IEnumerable;if(warnings!=null)foreach(var warning in warnings)status.Text+="\n"+Convert.ToString(warning);
    var performance=Json.Value(loaded,"performance") as Dictionary<string,object>;status.ToolTip=status.Text+"\n读取 "+Json.Num(performance,"seconds")+" 秒 · 外形缓存 "+Json.Num(performance,"mesh_cache_hits")+" · 模型读取 "+Json.Num(performance,"mesh_rpc_count");
    status.Text=Json.Str(loaded,"source")+" · "+(Json.Str(Json.Value(loaded,"model_frame") as Dictionary<string,object>,"status")=="unverified"?"模型坐标关系未核验":Json.Str(Json.Value(loaded,"model_frame") as Dictionary<string,object>,"status")=="manual_pending"?"手动模型关系 · 初始位置，待调整":"已读取对应标定与模型坐标关系")+(warnings!=null&&warnings.Cast<object>().Any()?" · 有需核对项，悬停查看":"");
    coordinates.ToolTip+="\n光心在机器人基座下 XYZ / mm："+line(Numbers(Json.Value(loaded,"base_xyz_mm")));
    coordinates.Text="采集相机："+Json.Str(camera,"ip")+" · "+Json.Str(calibration,"camera_serial");
    dialog.UpdateLayout();fit(models.Bounds);
   }catch(Exception error){if(!closed)status.Text="核对未完成 · "+error.GetBaseException().Message;}
   finally{busy=false;source.IsEnabled=true;SceneBusy(false);}
  };
  var followSelection=new CheckBox{Content="与 Viz 联动选择",IsChecked=true,Margin=new Thickness(8,4,8,4),VerticalAlignment=VerticalAlignment.Center};bool followingViz=false;int selectionGeneration=0;var selectionGate=new System.Threading.SemaphoreSlim(1,1);
  table.SelectionChanged+=async(s,e)=>{
   var selected=table.SelectedItem as CameraPositionRow;if(busy||selected==null||report==null)return;
   if(followSelection.IsChecked==true&&!followingViz&&Json.Value(report,"selection_source")!=null){int generation=++selectionGeneration;await selectionGate.WaitAsync();try{if(closed||generation!=selectionGeneration)return;await SelectVizCamera(Json.Value(report,"selection_source") as Dictionary<string,object>,selected.Name);followSelection.ToolTip="已确认 Viz 选中："+selected.Name;}catch(Exception error){followSelection.ToolTip="Viz 选择未同步："+error.GetBaseException().Message;status.Text=followSelection.ToolTip.ToString();}finally{selectionGate.Release();}if(closed||generation!=selectionGeneration)return;}
   var current=Json.Value(report,"camera") as Dictionary<string,object>;string serial=Json.Str(current,"serial"),ip=Json.Str(current,"ip");
   if((serial.Length>0&&selected.Name.Contains(serial))||(ip.Length>0&&System.Text.RegularExpressions.Regex.IsMatch(selected.Name,@"(?<![\d.])"+System.Text.RegularExpressions.Regex.Escape(ip)+@"(?![\d.])")))return;
   selectedGuid=selected.Guid;await load();
  };
  var reload=SLButton("重新读取",async ()=>await load());toolbar.Children.Add(reload);toolbar.Children.Add(SLButton("适应工作站",()=>fit(models.Bounds)));toolbar.Children.Add(SLButton("聚焦当前相机",()=>{var b=proposed.Bounds;if(!b.IsEmpty){fit(new Rect3D(b.X-.2,b.Y-.2,b.Z-.2,b.SizeX+.4,b.SizeY+.4,b.SizeZ+.4));}}));
  Func<string,Task> operate=async action=>{
   if(busy||closed)return;string message="",restoreGuid="";bool refresh=false;
   var editorSource=nativeEditorSource();
   if(editorSource!=null&&(action=="locate"||action=="undo"||action=="redo")){
    var row=table.SelectedItem as CameraPositionRow;
    var history=CameraEditorHistoryFor(editorSource);
    var stack=action=="undo"?history.Undo:history.Redo;
    var previous=action=="locate"?null:stack.LastOrDefault();
    if(action=="locate"?!editorCanLocate(row):previous==null)return;
    if(previous!=null&&(row==null||row.Guid!=previous.Guid)){
     status.Text="请先选中并打开 Viz 相机「"+previous.Name+"」的位姿编辑框。";return;
    }
    busy=true;source.IsEnabled=false;table.IsEnabled=false;
    try{
     status.Text="正在核对 Viz 当前相机位姿…";
     var names=new[]{row.Name};
     var editor=await CameraEditorPoseRequest(editorSource,names);
     if(closed)return;
     if(Json.Str(editor,"frame")!="world"||!Json.Bool(editor,"text_editor"))
      throw new Exception("请在 Viz 打开该相机的物体位姿，勾选世界坐标，选四元数，再点编辑位姿。");
     var before=Numbers(Json.Value(editor,"pose_m"));
     double[] target=row.EditorWorldTarget;
     if(previous!=null){
      var expected=action=="undo"?previous.After:previous.Before;
      // The native editor emits six significant digits. Check this precision
      // before passing the exact fresh reading for the compare-and-set.
      if(before.Length!=7||before.Zip(expected,(a,b)=>Math.Abs(a-b)<=Math.Max(1e-10,Math.Abs(b)*.0000051)).Any(match=>!match))
       throw new Exception("相机位姿已在 Viz 中另行修改，请重新核对；已保留撤回记录。");
      target=action=="undo"?previous.Before:previous.After;
     }
     await CameraEditorPoseRequest(editorSource,names,new{name=row.Name,frame="world",model=previous==null?row.EditorModel:previous.Model,expected=before,target=target},true);
     if(previous==null){
      history.Undo.Add(new CameraEditorPosition{Name=row.Name,Guid=row.Guid,Model=row.EditorModel,Before=before,After=target});
      history.Redo.Clear();
      if(history.Undo.Count>100)history.Undo.RemoveAt(0);
     }else{
      stack.RemoveAt(stack.Count-1);
      (action=="undo"?history.Redo:history.Undo).Add(previous);
     }
     var verb=action=="undo"?"已撤回定位":action=="redo"?"已恢复定位":"已按外参定位";
     status.Text=verb+" · "+row.Name+" · "+ScenePoseLine(target)+" · Viz 当前会话";
    }catch(Exception error){status.Text=error.GetBaseException().Message;}
    finally{busy=false;source.IsEnabled=true;table.IsEnabled=true;}
    return;
   }
   if(Json.Bool(report,"editable_camera_copy")){
    if(action=="add"&&Json.Str(Json.Value(report,"model_frame") as Dictionary<string,object>,"status")=="unverified"){
     busy=true;
     try{if(!await ChooseCameraModel(vision.Text.Trim(),viz.Text.Trim(),dialog))return;}
     catch(Exception error){status.Text=error.GetBaseException().Message;return;}
     finally{busy=false;}
     if(closed)return;
    }
    var selected=table.SelectedItem as CameraPositionRow;
    var request=new Dictionary<string,object>{{"project",Json.Str(report,"project")},{"revision",Json.Str(report,"project_sha256")},{"action",action}};
    if(action=="undo"||action=="redo"){
     var list=action=="undo"?undo:redo;
     if(list.Count==0)return;
     request["action"]="undo";request["token"]=list.Last();
    }else if(action=="add"){
     request["action"]="add_from_calibration";request["vision_path"]=vision.Text.Trim();
     request["capture_guid"]=Json.Str(sceneCalibration,"capture_guid");request["camera_serial"]=Json.Str(sceneCalibration,"camera_serial");
    }else{
     if(selected==null)return;
     if(action=="locate"){
      if(selected.CopyWorldTarget==null||selected.CopyWorldTarget.Length!=7)return;
      request["world_pose"]=selected.CopyWorldTarget;
     }else if(action!="delete"){status.Text="相机副本请用删除和重新添加更换模型。";return;}
     request["guid"]=selected.Guid;
    }
    busy=true;source.IsEnabled=false;table.IsEnabled=false;
    try{
     var result=await CameraSavedRequest(request);
     if(closed)return;
     string token=Json.Str(result,"token");
     if(token.Length>0){
      if(action=="undo"){undo.RemoveAt(undo.Count-1);redo.Add(token);}
      else if(action=="redo"){redo.RemoveAt(redo.Count-1);undo.Add(token);}
      else{undo.Add(token);redo.Clear();}
     }
     selectedGuid=Json.Str(result,"guid");
     refresh=true;
    }catch(Exception error){status.Text=error.GetBaseException().Message;}
    finally{busy=false;source.IsEnabled=true;table.IsEnabled=true;}
    if(refresh){await load();if(report!=null)status.Text="已更新本地相机测试副本 · "+status.Text;}
    return;
   }
   string unavailable=Json.Str(report,"live_unavailable_reason");
   if(unavailable.Length>0){status.Text=unavailable;return;}
   if(action=="add"&&(report==null||Json.Value(report,"source_info")==null)){if(!await ensureContext(true,false))return;await load();}
   unavailable=Json.Str(report,"live_unavailable_reason");
   if(unavailable.Length>0){status.Text=unavailable;return;}
   if(action=="add"){
    bool accepted=false;try{busy=true;source.IsEnabled=false;SceneBusy(true);accepted=await ChooseCameraModel(vision.Text.Trim(),viz.Text.Trim(),dialog);}catch(Exception error){status.Text=error.GetBaseException().Message;}finally{busy=false;source.IsEnabled=true;SceneBusy(false);}if(!accepted)return;await load();
   }
   try{
    var live=report==null?null:Json.Value(report,"source_info") as Dictionary<string,object>;
    if(live==null)throw new Exception("当前是文件模式。请在对应 Viz 打开工程后点重新读取；相机操作不会强制保存工程。");
    var selected=table.SelectedItem as CameraPositionRow;
    if(selected!=null)restoreGuid=selected.Guid;
    var request=new Dictionary<string,object>{{"action",action=="redo"?"undo":action},{"replace_existing",action=="add"},{"source",live},{"project",Json.Str(report,"project")},{"vision_path",vision.Text.Trim()},{"capture_guid",Json.Str(sceneCalibration,"capture_guid")},{"camera_serial",Json.Str(sceneCalibration,"camera_serial")}};
    if(action=="undo"||action=="redo"){
     var history=action=="undo"?undo:redo;if(history.Count==0)throw new Exception("没有可"+(action=="undo"?"撤回":"恢复")+"的相机操作。");request["journal"]=history.Last();
    }else if(action!="add"){
     if(selected==null)throw new Exception("先在列表或三维画面中选中相机。");request["target_guid"]=selected.Guid;request["expected_pose"]=selected.CurrentPose;
    }
    busy=true;source.IsEnabled=false;table.IsEnabled=false;SceneBusy(true);var result=await CameraSessionRequest(request);message=Json.Str(result,"message");if(action=="redo")message=message.Replace("已撤回相机操作","已恢复相机操作");if(Json.Str(result,"guid").Length>0)restoreGuid=Json.Str(result,"guid");string token=Json.Str(result,"journal");
    if(token.Length>0){if(action=="undo"){undo.RemoveAt(undo.Count-1);redo.Add(token);}else if(action=="redo"){redo.RemoveAt(redo.Count-1);undo.Add(token);}else{undo.Add(token);redo.Clear();}if(undo.Count>100)undo.RemoveAt(0);}
    refresh=true;
   }catch(Exception error){status.Text=error.GetBaseException().Message;}
   finally{busy=false;source.IsEnabled=true;table.IsEnabled=true;SceneBusy(false);}
   if(refresh&&!closed){await load();table.SelectedItem=table.Items.Cast<CameraPositionRow>().FirstOrDefault(r=>r.Guid==restoreGuid);status.Text=message+"\n"+status.Text;}
  };
  toolbar.Children.Insert(0,SLButton("添加相机",async ()=>await operate("add")));
  toolbar.Children.Insert(1,SLButton("按外参定位",async ()=>await operate("locate"),true));
  toolbar.Children.Insert(2,SLButton("删除选中相机",async ()=>await operate("delete")));
  toolbar.Children.Insert(3,SLButton("撤回相机操作",async ()=>await operate("undo")));
  toolbar.Children.Insert(4,SLButton("恢复",async ()=>await operate("redo")));
  dialog.PreviewKeyDown+=async(s,e)=>{if(System.Windows.Input.Keyboard.FocusedElement is TextBox)return;bool ctrl=(System.Windows.Input.Keyboard.Modifiers&System.Windows.Input.ModifierKeys.Control)!=0;if(!ctrl)return;
   if(e.Key==System.Windows.Input.Key.Z){e.Handled=true;await operate((System.Windows.Input.Keyboard.Modifiers&System.Windows.Input.ModifierKeys.Shift)!=0?"redo":"undo");}else if(e.Key==System.Windows.Input.Key.Y){e.Handled=true;await operate("redo");}
  };
  toolbar.Children.Insert(5,SLButton("读取 Viz 选中",async ()=>{if(busy)return;string selectedName="";try{
   var live=report==null?null:Json.Value(report,"selection_source") as Dictionary<string,object>;var rows=table.Items.Cast<CameraPositionRow>().ToArray();SceneBusy(true);busy=true;
   string name=await ReadVizSelectedCamera(live,rows.Select(r=>r.Name).ToArray());var matches=rows.Where(r=>r.Name==name).ToArray();if(matches.Length!=1)throw new Exception("相机名称重复，请在 GZC 三维画面或列表选择具体对象。");selectedGuid=matches[0].Guid;selectedName=name;
  }catch(Exception error){status.Text=error.GetBaseException().Message;}finally{busy=false;SceneBusy(false);}if(selectedName.Length>0){await load();if(report!=null)status.Text="已选中 Viz 场景树相机："+selectedName+"\n"+status.Text;}}));
  foreach(var pair in new[]{new {Name="工作站场景",Group=station},new {Name="已有相机",Group=existing},new {Name="当前计算位置",Group=proposed}}){var group=pair.Group;var check=new CheckBox{Content=pair.Name=="工作站场景"?"工作站背景（按需载入）":pair.Name,IsChecked=pair.Name!="工作站场景",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,5,6)};check.Click+=async(s,e)=>{if(group==station){if(busy){check.IsChecked=stationRequested;return;}stationRequested=check.IsChecked==true;var selected=table.SelectedItem as CameraPositionRow;selectedGuid=selected==null?null:selected.Guid;await load();}if(check.IsChecked==true){if(!models.Children.Contains(group))models.Children.Add(group);}else models.Children.Remove(group);};toolbar.Children.Add(check);}
  toolbar.Children.Add(SLButton("复制核对结果",()=>{if(report==null)return;var c=Json.Value(report,"calibration") as Dictionary<string,object>;Clipboard.SetText(coordinates.Text+"\n标定："+Json.Str(c,"path")+"\nViz："+Json.Str(report,"project")+"\n数据来源："+Json.Str(report,"source")+"；读取不保存工程或修改外参。\n"+String.Join("\n",((CameraPositionRow[])table.ItemsSource).Select(row=>row.Name+"\t"+row.Delta+"\t"+row.Distance+" mm")));}));
  toolbar.Children.Add(SLButton("模型坐标",async ()=>{if(busy)return;bool changed=false;try{busy=true;SceneBusy(true);changed=await ChooseCameraModel(vision.Text.Trim(),viz.Text.Trim(),dialog);}catch(Exception error){status.Text=error.GetBaseException().Message;}finally{busy=false;SceneBusy(false);}if(changed){if(table.SelectedItem!=null)await operate("replace");else await load();}}));
  toolbar.Children.Add(SLButton("复制选中相机的计算位姿",()=>{try{
   if(report==null)throw new Exception("请先读取核对结果。");var row=table.SelectedItem as CameraPositionRow;
   if(row==null||row.LocalPose==null||row.LocalPose.Length!=7)throw new Exception("选择已有相机，并先核验模型坐标关系及父节点。");
   var camera=Json.Value(report,"camera") as Dictionary<string,object>;string serial=Json.Str(camera,"serial"),ip=Json.Str(camera,"ip");
   if((serial.Length==0||!row.Name.Contains(serial))&&(ip.Length==0||!System.Text.RegularExpressions.Regex.IsMatch(row.Name,@"(?<![\d.])"+System.Text.RegularExpressions.Regex.Escape(ip)+@"(?![\d.])")))throw new Exception("所选模型与当前相机的序列号或 IP 不匹配。");
   Clipboard.SetText(RobotValueCodec.WritePose(row.LocalPose,"quaternion","XYZ_S_Rx,Ry,Rz",false,false));
   status.Text="已复制所选相机相对其父节点的计算位姿（mm / qw qx qy qz）。未修改 Viz。";
  }catch(Exception error){status.Text=error.Message;}}));
  toolbar.Children.Add(SLButton("高级：模型朝向",()=>{if(!busy&&report!=null)SceneCameraOrientationDialog(report);}));
  // Group by the operator's next step. Viewing and calibration tools do not
  // compete with selecting and positioning the current camera.
  var commands=toolbar.Children.OfType<Button>().ToDictionary(b=>Convert.ToString(b.Content));var layers=toolbar.Children.OfType<CheckBox>().ToArray();toolbar.Children.Clear();
  var workflow=new Grid{Margin=new Thickness(0,5,0,5)};workflow.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(2,GridUnitType.Star)});workflow.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(3,GridUnitType.Star)});
  Func<string,StackPanel,int,Border> card=(title,body,col)=>{var content=new StackPanel();content.Children.Add(SLText(title,true));content.Children.Add(body);var frame=new Border{Padding=new Thickness(10),Margin=new Thickness(col==0?0:8,0,0,0),CornerRadius=new CornerRadius(7),BorderThickness=new Thickness(1),BorderBrush=new SolidColorBrush(Color.FromArgb(55,128,151,178)),Child=content};Grid.SetColumn(frame,col);workflow.Children.Add(frame);return frame;};
  var chooseBody=new StackPanel();var chooseActions=new WrapPanel();chooseBody.Children.Add(chooseActions);foreach(string name in new[]{"添加相机","读取 Viz 选中","重新读取"})chooseActions.Children.Add(commands[name]);
  var prepareCopy=SLButton("建相机测试副本",async ()=>{
   if(busy||closed||report==null)return;
   busy=true;source.IsEnabled=false;string path="";
   try{
    var result=await CameraSavedRequest(new Dictionary<string,object>{{"action","prepare"},{"project",Json.Str(report,"project")}});
    path=Json.Str(result,"project");
   }catch(Exception error){status.Text=error.GetBaseException().Message;}
   finally{busy=false;source.IsEnabled=true;}
   if(closed||path.Length==0)return;
   viz.Text=path;reviewSource=null;
   contextLabel.Text="本地相机测试副本 · "+Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(path)));
   contextLabel.ToolTip=path;
   await load();
  });
  chooseActions.Children.Add(prepareCopy);
  var copyPath=SLButton("复制副本路径",()=>{
   string path=Json.Str(report,"project");
   if(Json.Bool(report,"editable_camera_copy")&&path.Length>0){
    Clipboard.SetText(Path.GetDirectoryName(path));status.Text="已复制副本工程目录，可在 Viz 打开核对。";
   }
  });
  chooseActions.Children.Add(copyPath);
  chooseBody.Children.Add(followSelection);
  var selection=SLText("在下方列表或三维画面点击相机");selection.TextWrapping=TextWrapping.Wrap;chooseBody.Children.Add(selection);card("1  选择相机",chooseBody,0);
  var actionBody=new StackPanel();var actionRow=new WrapPanel();actionBody.Children.Add(actionRow);foreach(string name in new[]{"按外参定位","删除选中相机","撤回相机操作","恢复"})actionRow.Children.Add(commands[name]);commands["撤回相机操作"].Content="撤回";
  var editorPoseText=SLText("");editorPoseText.TextWrapping=TextWrapping.Wrap;actionBody.Children.Add(editorPoseText);
  var readEditor=SLButton("读取 Viz 当前位姿",async ()=>{
   if(busy||closed)return;
   var current=report;
   busy=true;
   try{
    var selected=table.SelectedItem as CameraPositionRow;
    var names=selected!=null?new[]{selected.Name}:table.Items.Cast<CameraPositionRow>().Select(r=>r.Name).Distinct().ToArray();
    var value=await CameraEditorPoseRequest(Json.Value(current,"selection_source") as Dictionary<string,object>,names);
    if(closed||!Object.ReferenceEquals(report,current))return;
    string frame=Json.Str(value,"frame")=="world"?"世界":"相对父级";
    editorPoseText.Text=Json.Str(value,"name")+" · "+frame+" · mm / qw qx qy qz\n"+ScenePoseLine(Numbers(Json.Value(value,"pose_m")));
    status.Text="已读回 Viz 当前编辑器位姿。";
   }catch(Exception error){status.Text=error.GetBaseException().Message;editorPoseText.Text="";}
   finally{busy=false;}
  });
  actionRow.Children.Add(readEditor);
  var fillEditor=SLButton("填写计算位姿",async ()=>{
   if(busy||closed)return;
   var current=report;
   var row=table.SelectedItem as CameraPositionRow;
   if(row==null||row.EditorWorldTarget==null||row.EditorWorldTarget.Length!=7)return;
   busy=true;
   try{
    var native=Json.Value(current,"selection_source") as Dictionary<string,object>;
    var names=new[]{row.Name};
    var before=await CameraEditorPoseRequest(native,names);
    if(closed||!Object.ReferenceEquals(report,current)||!Object.ReferenceEquals(table.SelectedItem,row))return;
    if(Json.Str(before,"frame")!="world"||!Json.Bool(before,"text_editor"))
     throw new Exception("请在 Viz 勾选世界坐标，选四元数，再点编辑位姿。");
    await CameraEditorPoseRequest(native,names,new{name=row.Name,frame="world",expected=Numbers(Json.Value(before,"pose_m")),target=row.EditorWorldTarget});
    status.Text="已填写并读回计算位姿。请在 Viz 核对后确定。";
   }catch(Exception error){status.Text=error.GetBaseException().Message;}
   finally{busy=false;}
  });
  actionRow.Children.Add(fillEditor);
  var moreButton=SLButton("更多 ▾",()=>{});var moreBody=new StackPanel{Margin=new Thickness(8)};var morePopup=new System.Windows.Controls.Primitives.Popup{StaysOpen=false,AllowsTransparency=true,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom,PlacementTarget=moreButton,Child=SLCard(moreBody)};
  moreButton.Click+=(s,e)=>morePopup.IsOpen=!morePopup.IsOpen;actionRow.Children.Add(moreButton);
  moreBody.Children.Add(SLText("模型设置",true));
  moreBody.Children.Add(SLButton("打开相机测试副本…",async ()=>{
   morePopup.IsOpen=false;
   if(busy||closed)return;
   string path=PickFile("Viz 工程 (*.viz)|*.viz");
   if(path==null)return;
   if(!File.Exists(Path.Combine(Path.GetDirectoryName(path),".gzc-camera-working-copy.json"))){
    status.Text="请选择由 GZC 建立的相机测试副本。";return;
   }
   viz.Text=path;reviewSource=null;contextLabel.Text="本地相机测试副本";contextLabel.ToolTip=path;
   await load();
  }));
  foreach(var pair in new[]{new[]{"模型坐标","模型与坐标关系…"},new[]{"高级：模型朝向","调整模型朝向…"},new[]{"复制核对结果","复制核对结果"},new[]{"复制选中相机的计算位姿","复制计算位姿"}}){if(pair[0]=="复制核对结果")moreBody.Children.Add(SLText("复制",true));var command=commands[pair[0]];var button=SLButton(pair[1],()=>{morePopup.IsOpen=false;command.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));});button.MinWidth=210;button.HorizontalContentAlignment=HorizontalAlignment.Left;moreBody.Children.Add(button);}
  card("2  定位与管理",actionBody,1);header.Children.Remove(toolbar);header.Children.Add(workflow);
  var viewActions=new WrapPanel();viewActions.Children.Add(commands["适应工作站"]);viewActions.Children.Add(commands["聚焦当前相机"]);var display=SLButton("显示内容 ▾",()=>{});var displayMenu=new ContextMenu();display.ContextMenu=displayMenu;display.Click+=(s,e)=>{displayMenu.PlacementTarget=display;displayMenu.IsOpen=true;};viewActions.Children.Add(display);var resetSize=new MenuItem{Header="还原相机面板大小"};resetSize.Click+=(s,e)=>resetCameraLayout();displayMenu.Items.Add(resetSize);
  var collisionItem=new MenuItem{Header="碰撞凸包",IsCheckable=true};collisionItem.Click+=async(s,e)=>{if(busy){collisionItem.IsChecked=collisionRequested;return;}collisionRequested=collisionItem.IsChecked;var row=table.SelectedItem as CameraPositionRow;selectedGuid=row==null?null:row.Guid;await load();};displayMenu.Items.Add(collisionItem);
  foreach(var layer in layers){var check=layer;var item=new MenuItem{Header=check.Content,IsCheckable=true,IsChecked=check.IsChecked==true};item.Click+=(s,e)=>{if(busy){item.IsChecked=check.IsChecked==true;return;}check.IsChecked=item.IsChecked;check.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));};displayMenu.Items.Add(item);}
  stage.Children.Add(new Border{Child=viewActions,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(8),Padding=new Thickness(3),CornerRadius=new CornerRadius(6),Background=new SolidColorBrush(Color.FromArgb(220,30,43,56))});
  Action refreshCommands=()=>{var selected=table.SelectedItem as CameraPositionRow;bool live=report!=null&&Json.Value(report,"source_info")!=null;selection.Text=selected==null?"在下方列表或三维画面点击相机":"当前相机："+selected.Name;
   var editorSource=nativeEditorSource();
   bool nativeEditor=editorSource!=null;
   var editorHistory=CameraEditorHistoryFor(editorSource);
   readEditor.Visibility=nativeEditor?Visibility.Visible:Visibility.Collapsed;
   readEditor.IsEnabled=nativeEditor&&!busy&&table.Items.Count>0;
   fillEditor.Visibility=nativeEditor?Visibility.Visible:Visibility.Collapsed;
   fillEditor.IsEnabled=nativeEditor&&!busy&&selected!=null&&selected.EditorWorldTarget!=null&&selected.EditorWorldTarget.Length==7
     &&table.Items.Cast<CameraPositionRow>().Count(row=>row.Name==selected.Name)==1;
   bool editableCopy=Json.Bool(report,"editable_camera_copy");
   prepareCopy.IsEnabled=!busy&&report!=null&&!editableCopy;
   copyPath.Visibility=editableCopy?Visibility.Visible:Visibility.Collapsed;
   copyPath.IsEnabled=editableCopy&&!busy;
   commands["按外参定位"].IsEnabled=!busy&&selected!=null&&
     (live&&selected.LocalPose!=null&&selected.LocalPose.Length==7||editableCopy&&selected.CopyWorldTarget!=null&&selected.CopyWorldTarget.Length==7||nativeEditor&&editorCanLocate(selected));
   commands["删除选中相机"].IsEnabled=!busy&&(live||editableCopy)&&selected!=null;commands["添加相机"].IsEnabled=!busy;commands["撤回相机操作"].IsEnabled=!busy&&(undo.Count>0||editorHistory!=null&&editorHistory.Undo.Count>0);commands["恢复"].IsEnabled=!busy&&(redo.Count>0||editorHistory!=null&&editorHistory.Redo.Count>0);commands["读取 Viz 选中"].IsEnabled=!busy&&Json.Value(report,"selection_source")!=null;followSelection.IsEnabled=commands["读取 Viz 选中"].IsEnabled;commands["重新读取"].IsEnabled=!busy;moreButton.IsEnabled=!busy;};
  var commandTimer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(150)};commandTimer.Tick+=(s,e)=>refreshCommands();table.SelectionChanged+=(s,e)=>refreshCommands();dialog.Closed+=(s,e)=>commandTimer.Stop();refreshCommands();commandTimer.Start();
  changeSource.Click+=async(s,e)=>{if(busy)return;if(await ensureContext(true,true))await load();};
  Tuple<string,string> requestedSelection=null;cameraReviewSelectionRequest=(guid,project)=>{if(!String.IsNullOrWhiteSpace(guid)||!String.IsNullOrWhiteSpace(project))requestedSelection=Tuple.Create(guid,project);};
  var selectionTimer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(1400)};
  selectionTimer.Tick+=async(s,e)=>{if(closed||busy||!dialog.IsVisible)return;if(requestedSelection!=null&&!sceneBusy){var requested=requestedSelection;requestedSelection=null;if(!String.IsNullOrWhiteSpace(requested.Item2)&&!IoSamePath(CameraProjectFolder(requested.Item2),CameraProjectFolder(viz.Text))){dialog.Close();ShowCameraPositionReviewFor(requested.Item1,requested.Item2);return;}selectedGuid=requested.Item1;await load();return;}if(followSelection.IsChecked!=true||report==null)return;var live=Json.Value(report,"selection_source") as Dictionary<string,object>;if(live==null||!selectionGate.Wait(0))return;int generation=selectionGeneration;try{var rows=table.Items.Cast<CameraPositionRow>().ToArray();string name=await ReadVizSelectedCamera(live,rows.Select(r=>r.Name).ToArray());if(closed||busy||generation!=selectionGeneration)return;var matches=rows.Where(r=>r.Name==name).ToArray();if(matches.Length==1&&table.SelectedItem!=matches[0]){followingViz=true;table.SelectedItem=matches[0];table.ScrollIntoView(matches[0]);}followSelection.ToolTip="按当前 Viz 场景树选择跟随；不保存工程或触发设备。";}catch(Exception error){followSelection.ToolTip="跟随暂不可用："+error.GetBaseException().Message;}finally{followingViz=false;selectionGate.Release();}};
  selectionTimer.Start();dialog.Closed+=(s,e)=>{selectionTimer.Stop();closed=true;morePopup.IsOpen=false;};dialog.Loaded+=async(s,e)=>{if(await ensureContext(false,false))await load();else if(status.Text=="优先读取 Viz 当前会话，包含未保存的修改。")status.Text="没有相机模型时，直接点击添加相机。";};dialog.Show();
 }
}
}




