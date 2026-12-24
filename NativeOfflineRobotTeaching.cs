using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Xml;

namespace MechMindExportTool {
public partial class Tool {
 Window offlineTeachingWindow;
 string offlineTeachingBrand;

 ScrollViewer rlWorkspaceView;
 void ShowOfflineRobotTeaching(){
  if(StandardTargetAdapter()=="rokae_xcore"){
   if(standardTeachingEnvironment!=null)ShowStandardProgramWindow(standardTeachingEnvironment,Path.Combine(home,"界面","程序示教"));
   else{pendingProgramOpen=true;ShowStandardInterfaceWorkspace();LoadStandardTeachingView();}
   return;
  }
  CreateRobotTeaching(false);
 }
 void CreateRobotTeaching(bool dock,string brand=null){
  if(!dock&&offlineTeachingWindow!=null){
   if(offlineTeachingBrand!=brand){
    MessageBox.Show(offlineTeachingWindow,"请先处理当前轨迹并关闭模型窗口，再打开另一品牌。","离线示教");
    return;
   }
   offlineTeachingWindow.Activate();return;
  }
  var body=new StackPanel();
  Func<Window> ownerWindow=()=>dock?Window.GetWindow(body):offlineTeachingWindow;
  var controls=new WrapPanel();
  body.Children.Add(controls);
  var stage=new Grid{Height=400,ClipToBounds=true,Background=new SolidColorBrush(Color.FromRgb(20,33,47))};
  var camera=new PerspectiveCamera{FieldOfView=44};
  var viewport=new Viewport3D{Camera=camera};
  var world=new Model3DGroup();
  var arm=new Model3DGroup();
  world.Children.Add(new AmbientLight(Color.FromRgb(165,175,188)));
  world.Children.Add(new DirectionalLight(Colors.White,new Vector3D(-1,-2,-2)));
  world.Children.Add(arm);
  var environment=new Model3DGroup();
  var vizSnapshot=new Model3DGroup();
  var toolModels=new Model3DGroup();
  world.Children.Add(environment);world.Children.Add(vizSnapshot);world.Children.Add(toolModels);
  var follow=new CheckBox{Content="跟随珞石六轴",Margin=new Thickness(6)};
  if(brand!=null)follow.Visibility=Visibility.Collapsed;
  int frame=0, nextTeachingPose=0;
  bool applying=false;
  var playback=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(40)};
  var poses=new List<double[]>();
  var followLabel=SLText("");followLabel.TextWrapping=TextWrapping.Wrap;
  body.Children.Add(followLabel);
  viewport.Children.Add(new ModelVisual3D{Content=world});
  stage.Children.Add(viewport);
  body.Children.Add(stage);
  var status=SLText("打开机器人模型后，拖动连杆改变关节角。右键拖动平移视图，滚轮缩放。");
  status.TextWrapping=TextWrapping.Wrap;
  body.Children.Add(status);
  var axisBar=new WrapPanel();
  body.Children.Add(axisBar);
  var orbit=new GzcOrbitController(camera);
  orbit.SyncLegacy(-50,22,new Point3D(0,0,.6),2.5);
  Action fit=()=>{
   var b=world.Bounds;
   if(b.IsEmpty)return;
   orbit.Center=new Point3D(b.X+b.SizeX/2,b.Y+b.SizeY/2,b.Z+b.SizeZ/2);
   orbit.Distance=GzcOrbitController.FitDistance(b,stage.RenderSize,camera.FieldOfView);
   orbit.Apply(true);
  };
  var sample=new TextBlock{Foreground=Brushes.White,Margin=new Thickness(10),
   IsHitTestVisible=false,VerticalAlignment=VerticalAlignment.Bottom};
  stage.Children.Add(sample);
  OfflineArm model=null;
  var axes=new List<Slider>();
  var visualJointIndices=new Dictionary<GeometryModel3D,int>();
  Matrix3D tip=Matrix3D.Identity;
  string modelDigest="";
  bool loading=false;
  int dragging=-1;
  Point previous=new Point();
  Action render=()=>{
   if(model==null||applying)return;
   var frames=model.Forward(axes.Select(item=>item.Value).ToArray());
   for(int i=0;i<frames.Length;i++){
    var group=(Model3DGroup)arm.Children[i];
    group.Transform=new MatrixTransform3D(frames[i]);
   }
   tip=frames[frames.Length-1];
   toolModels.Transform=new MatrixTransform3D(tip);
   sample.Text=String.Format(CultureInfo.InvariantCulture,"{0} · 模型基座 XYZ (mm)   {1:0.0} / {2:0.0} / {3:0.0}",
    model.Tip,tip.OffsetX*1000,tip.OffsetY*1000,tip.OffsetZ*1000);
  };
  Func<string,Task> load=async path=>{
   if(loading)return;
   loading=true;
   var host=ownerWindow();
   status.Text="正在加载机器人模型…";
   try{
    var loaded=await Task.Run(()=>OfflineArm.Open(path));
    if(ownerWindow()!=host||!host.IsVisible)return;
    follow.IsChecked=false;playback.Stop();axisBar.IsEnabled=true;poses.Clear();frame=nextTeachingPose=0;toolModels.Children.Clear();vizSnapshot.Children.Clear();
    model=null;
    axes.Clear();axisBar.Children.Clear();arm.Children.Clear();visualJointIndices.Clear();
    foreach(var part in loaded.Segments){
     if(part.Movable){
      var slider=new Slider{Minimum=part.Lower,Maximum=part.Upper,
       Value=Math.Max(part.Lower,Math.Min(part.Upper,0)),Width=130,Margin=new Thickness(0,0,9,4)};
      var axisPanel=new StackPanel();
      var tag=SLText("");
      slider.ValueChanged+=(s,e)=>{tag.Text=part.Name+" · "+slider.Value.ToString("0.0")+"°";render();};
      tag.Text=part.Name+" · "+slider.Value.ToString("0.0")+"°";
      axisPanel.Children.Add(tag);axisPanel.Children.Add(slider);axisBar.Children.Add(axisPanel);axes.Add(slider);
     }
     var group=new Model3DGroup();
     foreach(var piece in part.Visuals){
      var visual=piece.Clone();
      if(axes.Count>0)visualJointIndices[visual]=axes.Count-1;
      group.Children.Add(visual);
     }
     arm.Children.Add(group);
    }
    model=loaded;
    modelDigest=OfflineArm.FileDigest(path);
    render();
    fit();
    status.Text=loaded.Name+" · 拖动机器人连杆改变关节角，或用下方滑杆微调。";
   }catch(Exception error){status.Text=error.GetBaseException().Message;}
   finally{loading=false;}
  };
  stage.PreviewMouseLeftButtonDown+=(s,e)=>{
   if(follow.IsChecked==true||playback.IsEnabled||model==null||GzcOrbitController.ControlHit(e.OriginalSource as DependencyObject,stage))return;
   var point=e.GetPosition(viewport);
   VisualTreeHelper.HitTest(viewport,null,result=>{
    var hit=result as RayMeshGeometry3DHitTestResult;
    int index;
    if(hit!=null&&visualJointIndices.TryGetValue(hit.ModelHit as GeometryModel3D,out index))dragging=index;
    return HitTestResultBehavior.Stop;
   },new PointHitTestParameters(point));
   if(dragging<0)return;
   previous=point;
   stage.CaptureMouse();
   e.Handled=true;
  };
  stage.PreviewMouseMove+=(s,e)=>{
   if(dragging<0)return;
   var point=e.GetPosition(viewport);
   var slider=axes[dragging];
   slider.Value=Math.Max(slider.Minimum,Math.Min(slider.Maximum,slider.Value+(point.X-previous.X-0.6*(point.Y-previous.Y))*.4));
   previous=point;
   e.Handled=true;
  };
  stage.PreviewMouseLeftButtonUp+=(s,e)=>{
   if(dragging<0)return;
   dragging=-1;
   stage.ReleaseMouseCapture();
   e.Handled=true;
  };
  stage.LostMouseCapture+=(s,e)=>dragging=-1;
  orbit.Bind(stage,()=>{});
  GzcViewNavigation.Add(stage,orbit,()=>{},fit);
  controls.Children.Add(SLButton("打开机器人模型",async ()=>{
   var dialog=new Microsoft.Win32.OpenFileDialog{Filter="机器人模型 (*.urdf)|*.urdf",CheckFileExists=true};
   if(dialog.ShowDialog(ownerWindow())==true)await load(dialog.FileName);
  },true));
  controls.Children.Add(SLButton("保存当前点位",()=>{
   if(model==null){status.Text="请先打开机器人模型。";return;}
   var dialog=new Microsoft.Win32.SaveFileDialog{Filter="GZC 离线点位 (*.json)|*.json",
    DefaultExt=".json",FileName="定点.json",AddExtension=true};
   if(dialog.ShowDialog(ownerWindow())!=true)return;
   var point=OfflineModelPose(tip);
   File.WriteAllText(dialog.FileName,Json.Write(new{format="gzc.offline-point.v1",robot=model.Name,
    model_sha256=modelDigest,frame=model.Root,tip=model.Tip,
    joints=model.Segments.Where(part=>part.Movable).Select(part=>part.Name).ToArray(),
    joints_deg=axes.Select(slider=>slider.Value).ToArray(),pose_m_qwxyz=point}),new UTF8Encoding(false));
   status.Text="已保存离线点位 · "+Path.GetFileName(dialog.FileName);
  }));
  controls.Children.Add(SLButton("打开已保存点位",()=>{
   if(model==null){status.Text="请先打开保存点位时使用的模型。";return;}
   if(follow.IsChecked==true||playback.IsEnabled){status.Text="请先停止跟随或回放。";return;}
   var dialog=new Microsoft.Win32.OpenFileDialog{Filter="GZC 离线点位 (*.json)|*.json",CheckFileExists=true};
   if(dialog.ShowDialog(ownerWindow())!=true)return;
   try{
    if(new FileInfo(dialog.FileName).Length>64*1024)throw new InvalidDataException("点位文件超过 64 KiB。");
    var data=Json.Read(File.ReadAllText(dialog.FileName));
    var values=Numbers(Json.Value(data,"joints_deg"));
    if(Json.Str(data,"format")!="gzc.offline-point.v1"||Json.Str(data,"model_sha256")!=modelDigest||
       values.Length!=axes.Count||values.Where((value,i)=>Double.IsNaN(value)||value<axes[i].Minimum||value>axes[i].Maximum).Any())
     throw new InvalidDataException("点位与当前模型或关节限位不匹配。");
    for(int i=0;i<axes.Count;i++)axes[i].Value=values[i];
    render();
    status.Text="已打开离线点位 · "+Path.GetFileName(dialog.FileName);
   }catch(Exception error){status.Text=error.Message;}
  }));
  var options=new WrapPanel();
  body.Children.Insert(1,options);
  options.Children.Add(follow);
  Action<double[]> pose=q=>{
   applying=true;
   try{for(int i=0;i<axes.Count;i++)axes[i].Value=q[i];}
   finally{applying=false;}
   render();
  };
  string followSession="";
  rlRenderAxes=q=>{
   if(follow.IsChecked!=true)return;
   if(!controlConnected||controlAdapter!="rokae_xcore"||controlSession!=followSession){
    follow.IsChecked=false;status.Text="控制器会话已变化，跟随已关闭。";return;
   }
   if(q==null||q.Length!=6){followLabel.Text="六轴未更新 · 保留最后画面，请检查标准接口及同 IP 珞石直连采集。";return;}
   if(q.Where((x,i)=>Double.IsNaN(x)||Double.IsInfinity(x)||x<axes[i].Minimum||x>axes[i].Maximum).Any()){
    followLabel.Text="轴角超出模型范围，已暂停更新。";return;
   }
   pose(q);followLabel.Text="珞石关节采样 (°)  "+String.Join(" / ",q.Select(x=>x.ToString("0.00")));
  };
  follow.Checked+=(s,e)=>{
   if(model==null||axes.Count!=6||controlAdapter!="rokae_xcore"||!controlConnected||
      model.Name.IndexOf("gp12",StringComparison.OrdinalIgnoreCase)>=0){
    follow.IsChecked=false;status.Text="请连接珞石并加载与实机匹配的六轴 URDF。";return;
   }
   if(MessageBox.Show(ownerWindow(),model.Name+" · 确认机型、零位、方向与轴序一致？\n"+
     String.Join(" → ",model.Segments.Where(x=>x.Movable).Select(x=>x.Name)),"只读跟随",MessageBoxButton.YesNo)!=MessageBoxResult.Yes){
    follow.IsChecked=false;return;
   }
   followSession=controlSession;
   playback.Stop();dragging=-1;axisBar.IsEnabled=false;
   status.Text="仅读取关节角，不向机器人发送运动。";
   rlRenderAxes(rlAxes);
  };
  follow.Unchecked+=(s,e)=>{axisBar.IsEnabled=true;followLabel.Text="";};
  Action endPlayback=()=>{playback.Stop();axisBar.IsEnabled=follow.IsChecked!=true;};
  playback.Tick+=(s,e)=>{
   int segment=frame/25;
   if(segment>=poses.Count-1){endPlayback();status.Text="回放结束。";return;}
   double t=(frame%25+1)/25.0;t=t*t*(3-2*t);
   pose(poses[segment].Select((a,i)=>a+(poses[segment+1][i]-a)*t).ToArray());frame++;
   nextTeachingPose=(frame+24)/25;
  };
  options.Children.Add(SLButton("加入轨迹",()=>{
   if(model==null||playback.IsEnabled||follow.IsChecked==true){status.Text="请在离线模型上选点。";return;}
   poses.Add(axes.Select(x=>x.Value).ToArray());status.Text="已记录 "+poses.Count+" 个离线轨迹点。";
  }));
  options.Children.Add(SLButton("单步轨迹",()=>{
   if(poses.Count==0||follow.IsChecked==true){status.Text="请先在离线模式下记录轨迹点。";return;}
   endPlayback();
   int next=Math.Min(nextTeachingPose,poses.Count-1);
   pose(poses[next]);
   frame=next*25;
   nextTeachingPose=next+1;
   status.Text="离线轨迹点 "+(next+1)+" / "+poses.Count;
  }));
  options.Children.Add(SLButton("回放 / 暂停",()=>{
   if(playback.IsEnabled){endPlayback();status.Text="暂停回放";return;}
   if(poses.Count<2||follow.IsChecked==true){status.Text="请在离线模式下记录至少两个点。";return;}
   if(frame>=25*(poses.Count-1)||frame==0){frame=0;pose(poses[0]);}
   dragging=-1;axisBar.IsEnabled=false;status.Text="关节插值预览 · 不代表实际节拍或碰撞验证。";playback.Start();
  }));
  options.Children.Add(SLButton("清空轨迹",()=>{endPlayback();poses.Clear();frame=nextTeachingPose=0;status.Text="轨迹已清空。";}));
  var unit=new ComboBox{ItemsSource=new[]{"STL 毫米","STL 米"},SelectedIndex=0,MinWidth=95};
  var attach=new ComboBox{ItemsSource=new[]{"基座场景","末端夹具"},SelectedIndex=0,MinWidth=100};
  var offset=new TextBox{Text="0 0 0 0 0 0",Width=164,ToolTip="X Y Z (mm) Rx Ry Rz (°)，绕固定轴依次旋转"};
  var partsBar=new WrapPanel();
  body.Children.Insert(2,partsBar);
  partsBar.Children.Add(unit);partsBar.Children.Add(attach);partsBar.Children.Add(SLText("  XYZ / Rx Ry Rz  "));partsBar.Children.Add(offset);
  partsBar.Children.Add(SLButton("加入 STL",async ()=>{
   if(loading)return;
   bool tool=attach.SelectedIndex==1;
   if(tool&&model==null){status.Text="请先导入 URDF，再挂接末端夹具。";return;}
   var picker=new Microsoft.Win32.OpenFileDialog{Filter="二进制 STL|*.stl",Multiselect=true};
   if(picker.ShowDialog(ownerWindow())!=true)return;
   loading=true;
   var owner=ownerWindow();
   try{
    var a=offset.Text.Split(new[]{' ',','},StringSplitOptions.RemoveEmptyEntries).Select(x=>Double.Parse(x,CultureInfo.InvariantCulture)).ToArray();
    if(a.Length!=6||a.Any(x=>Double.IsNaN(x)||Double.IsInfinity(x)))throw new InvalidDataException("需输入 XYZ 毫米及 Rx Ry Rz 角度共六个数。");
    var m=Matrix3D.Identity;
    for(int i=0;i<3;i++)m.Rotate(new Quaternion(new Vector3D(i==0?1:0,i==1?1:0,i==2?1:0),a[i+3]));
    m.Translate(new Vector3D(a[0]/1000,a[1]/1000,a[2]/1000));
    double k=unit.SelectedIndex==0 ? .001 : 1;
    string[] names=picker.FileNames;
    var meshes=await Task.Run(()=>{
     if(names.Sum(x=>new FileInfo(x).Length)>48000000)throw new InvalidDataException("单次导入总大小不能超过 48 MB。");
     return names.Select(x=>OfflineArm.ReadStl(x,new Vector3D(k,k,k))).ToArray();
    });
    if(ownerWindow()!=owner)return;
    foreach(var mesh in meshes){
     var mat=new DiffuseMaterial(new SolidColorBrush(tool?Colors.Goldenrod:Colors.LightSteelBlue));
     (tool?toolModels:environment).Children.Add(new GeometryModel3D(mesh,mat){BackMaterial=mat,Transform=new MatrixTransform3D(m)});
    }
    status.Text="已加载 "+names.Length+" 个 STL · "+(tool?"跟随 tool0":"相对机器人基座");fit();
   }catch(Exception ex){status.Text=ex.GetBaseException().Message;}finally{loading=false;}
  }));
  partsBar.Children.Add(SLButton("清除附加模型",()=>{
   if(loading)return;
   environment.Children.Clear();toolModels.Children.Clear();vizSnapshot.Children.Clear();fit();
  }));
  controls.Children.Add(SLButton("读取 Viz 场景",async ()=>{
   if(loading)return;
   var owner=ownerWindow();
   loading=true;
   try{
    bool shared=vizReaderConnected&&!vizSceneLoading&&vizGeometry!=null&&vizMeshModels.Count>0&&(!liveConnected||livePointsOnly||liveRobot==null);
    if(shared){
     double[] basePose=Numbers(Json.Value(vizGeometry,"robot_base_pose"));
     if(basePose.Length!=7)throw new InvalidDataException("已加载场景缺少机器人基座位姿。");
     var toBase=VizPoseMatrix(basePose);toBase.Invert();
     var group=new Model3DGroup{Transform=new MatrixTransform3D(toBase)};
     foreach(var pair in vizMeshModels){
      if(model!=null&&(pair.Key.StartsWith("link:")||pair.Key=="ee"))continue;
      if(vizSceneModels!=null&&vizSceneModels.Children.Contains(pair.Value))group.Children.Add(pair.Value.CloneCurrentValue());
     }
     if(group.Children.Count==0)throw new InvalidDataException("已读入的 Viz 中没有可用场景物体。");
     vizSnapshot.Children.Clear();vizSnapshot.Children.Add(group);fit();
     status.Text="Viz 快照 · "+vizAttachedProject+" · "+group.Children.Count+" 件 · "+vizLastSample.ToLocalTime().ToString("HH:mm:ss");return;
    }
    if(!liveConnected||livePointsOnly||liveRobot==null){
     if(liveRobotFollow==null){status.Text="请先在机器人位姿页选择 Viz 工程。";return;}
     liveRobotFollow.IsChecked=true;
     if(!liveBusy&&(!liveConnected||livePointsOnly||liveRobot==null))LiveConnect(false);
    }
    status.Text="正在读取 Viz 场景…";
    for(int i=0;i<150&&(liveBusy||liveLoading||liveFrame==null)&&ownerWindow()==owner;i++)await Task.Delay(200);
    if(ownerWindow()!=owner)return;
    if(!liveConnected||livePointsOnly||liveLoading||liveRobot==null||liveFrame==null)
     throw new InvalidDataException("未取得场景。请在机器人位姿页连接 Viz 并完成模型加载。");
    var g=Json.Value(liveFrame,"geometry") as Dictionary<string,object>;
    var b=g==null?new double[0]:Numbers(Json.Value(g,"robot_base_pose"));
    if(b.Length!=7)throw new InvalidDataException("Viz 基座位姿缺失。");
    var inv=VizPoseMatrix(b);inv.Invert();
    var snapshot=new GzcVizLiveLayer(false);
    foreach(var pair in liveRobot.Models){
     if(model!=null&&(pair.Key.StartsWith("link:")||pair.Key=="ee"))continue;
     snapshot.Put(pair.Key,pair.Value);
     snapshot.Models[pair.Key].Transform=new MatrixTransform3D(pair.Value.Transform.Value);
    }
    snapshot.Apply(liveFrame);
    if(snapshot.Root.Children.Count==0)throw new InvalidDataException("没有可显示的场景模型。");
    snapshot.Root.Transform=new MatrixTransform3D(inv);
    vizSnapshot.Children.Clear();vizSnapshot.Children.Add(snapshot.Root);fit();
    status.Text="Viz 快照 · "+liveProject+" · "+snapshot.Root.Children.Count+" 件 · "+(model==null?"含静态机器人":"机器人使用当前 URDF")+
     " · "+liveSample.ToLocalTime().ToString("HH:mm:ss");
   }catch(Exception ex){status.Text=ex.GetBaseException().Message;}finally{loading=false;}
  }));
  string builtin=Path.Combine(home,"离线机器人模型","GP12","gp12.urdf");
  if(brand!="FANUC"&&File.Exists(builtin))controls.Children.Insert(0,SLButton("内置 GP12",async ()=>await load(builtin)));
  if(dock){
   rlWorkspaceView=new ScrollViewer{Content=BuildVizSimulation(body),HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
   body.IsVisibleChanged+=(sender,args)=>{if(!body.IsVisible)playback.Stop();};
   return;
  }
  offlineTeachingBrand=brand;
  offlineTeachingWindow=SceneDialog(brand=="FANUC"?"发那科 · URDF 关节轨迹":brand=="YASKAWA"?"安川 · URDF 关节轨迹":"模型与仿真 · 离线示教",body);
  if(brand=="FANUC")status.Text="请选择与现场机型匹配的发那科 URDF，然后记录关节轨迹点。";
  offlineTeachingWindow.Width=980;
  offlineTeachingWindow.Height=790;
  offlineTeachingWindow.Closed+=(s,e)=>{playback.Stop();rlRenderAxes=null;offlineTeachingWindow=null;};
  offlineTeachingWindow.Show();
  if(File.Exists(builtin)&&(brand=="YASKAWA"||(brand==null&&StandardTargetAdapter()=="yaskawa_hses")))
   controls.Dispatcher.BeginInvoke(new Action(async ()=>await load(builtin)));
 }

 static double[] OfflineModelPose(Matrix3D m){
  return CorrectionMath.Pose(new[,]{{m.M11,m.M21,m.M31,m.OffsetX},{m.M12,m.M22,m.M32,m.OffsetY},
   {m.M13,m.M23,m.M33,m.OffsetZ},{0,0,0,1}});
 }
}

sealed class OfflineArm {
 public sealed class Segment {
  public string Name;
  public bool Movable;
  public double Lower,Upper;
  public Vector3D Axis;
  public Matrix3D Origin=Matrix3D.Identity;
  public readonly List<GeometryModel3D> Visuals=new List<GeometryModel3D>();
 }
 public string Name,Root,Tip;
 public readonly List<Segment> Segments=new List<Segment>();
 public Matrix3D[] Forward(double[] degrees){
  var frame=Matrix3D.Identity;
  var frames=new Matrix3D[Segments.Count];
  int axis=0;
  for(int i=0;i<Segments.Count;i++){
   var part=Segments[i];
   var relative=Matrix3D.Identity;
   if(part.Movable)relative.Rotate(new Quaternion(part.Axis,degrees[axis++]));
   relative.Append(part.Origin);
   frame=Matrix3D.Multiply(relative,frame);
   frames[i]=frame;
  }
  return frames;
 }
 static readonly CultureInfo Decimal=CultureInfo.InvariantCulture;
 static double Number(string value){
  double result;
  if(!Double.TryParse(value,NumberStyles.Float,Decimal,out result)||Double.IsNaN(result)||Double.IsInfinity(result))
   throw new InvalidDataException("URDF 数值无效。");
  return result;
 }
 static Vector3D Vector(XmlElement element,string key,Vector3D fallback){
  string text=element==null?"":element.GetAttribute(key);
  if(text.Length==0)return fallback;
  var values=text.Split((char[])null,StringSplitOptions.RemoveEmptyEntries).Select(Number).ToArray();
  if(values.Length!=3)throw new InvalidDataException("URDF 向量须包含三个数。");
  return new Vector3D(values[0],values[1],values[2]);
 }
 static Matrix3D Frame(XmlElement node){
  var m=Matrix3D.Identity;
  var origin=(XmlElement)node.SelectSingleNode("origin");
  var angles=Vector(origin,"rpy",new Vector3D())*(180/Math.PI);
  m.Rotate(new Quaternion(new Vector3D(1,0,0),angles.X));
  m.Rotate(new Quaternion(new Vector3D(0,1,0),angles.Y));
  m.Rotate(new Quaternion(new Vector3D(0,0,1),angles.Z));
  m.Translate(Vector(origin,"xyz",new Vector3D()));
  return m;
 }
 static string Endpoint(XmlElement joint,string name){
  return ((XmlElement)joint.SelectSingleNode(name)).GetAttribute("link");
 }
 public static OfflineArm Open(string file){
  var doc=new XmlDocument{XmlResolver=null};
  using(var reader=XmlReader.Create(file,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=3000000}))
   doc.Load(reader);
  var robot=doc.DocumentElement;
  if(robot==null||robot.Name!="robot")throw new InvalidDataException("请选择已经展开的 URDF 模型。");
  var links=robot.SelectNodes("link").Cast<XmlElement>().ToDictionary(link=>link.GetAttribute("name"));
  var parents=robot.SelectNodes("joint").Cast<XmlElement>().ToDictionary(joint=>Endpoint(joint,"child"));
  var tool=links.Keys.Where(name=>name=="tool0"||name.EndsWith("_tool0",StringComparison.Ordinal)).ToArray();
  if(tool.Length!=1)throw new InvalidDataException("URDF 需要一个明确的 tool0 末端坐标。");
  var path=new List<string>();
  var seen=new HashSet<string>();
  string current=tool[0];
  while(seen.Add(current)){
   path.Add(current);
   XmlElement incoming;
   if(!parents.TryGetValue(current,out incoming))break;
   current=Endpoint(incoming,"parent");
  }
  if(path.Count<2||parents.ContainsKey(path.Last()))throw new InvalidDataException("URDF 的末端链不完整或存在循环。");
  path.Reverse();
  var arm=new OfflineArm{Name=robot.GetAttribute("name"),Root=path[0],Tip=tool[0]};
  foreach(string link in path){
   var part=new Segment();
   XmlElement joint;
   if(parents.TryGetValue(link,out joint)){
    string type=joint.GetAttribute("type");
    if((type!="fixed"&&type!="revolute")||joint.SelectSingleNode("mimic")!=null)
     throw new InvalidDataException("当前支持固定关节和有明确限位的转动关节。");
    part.Origin=Frame(joint);
    part.Movable=type=="revolute";
    part.Name=joint.GetAttribute("name");
    if(part.Movable){
     part.Axis=Vector((XmlElement)joint.SelectSingleNode("axis"),"xyz",new Vector3D(1,0,0));
     var limit=(XmlElement)joint.SelectSingleNode("limit");
     if(part.Axis.Length<1e-9||limit==null)throw new InvalidDataException("转动关节缺少轴或限位。");
     part.Axis.Normalize();
     part.Lower=Number(limit.GetAttribute("lower"))*180/Math.PI;
     part.Upper=Number(limit.GetAttribute("upper"))*180/Math.PI;
     if(part.Lower>=part.Upper)throw new InvalidDataException("转动关节限位无效。");
    }
   }
   foreach(XmlElement visual in links[link].SelectNodes("visual[geometry/mesh]")){
    var mesh=(XmlElement)visual.SelectSingleNode("geometry/mesh");
    string reference=mesh.GetAttribute("filename").Replace('/',Path.DirectorySeparatorChar);
    if(reference.Contains(":")||Path.IsPathRooted(reference)||reference.Split(Path.DirectorySeparatorChar).Contains(".."))
     throw new InvalidDataException("请使用 URDF 同目录下的相对 STL 路径。");
    var geometry=ReadStl(Path.Combine(Path.GetDirectoryName(file),reference),Vector(mesh,"scale",new Vector3D(1,1,1)));
    var material=new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(65,119,175)));
    material.Freeze();
    var item=new GeometryModel3D(geometry,material){BackMaterial=material,Transform=new MatrixTransform3D(Frame(visual))};
    item.Freeze();
    part.Visuals.Add(item);
   }
   arm.Segments.Add(part);
  }
  if(!arm.Segments.Any(part=>part.Movable)||!arm.Segments.Any(part=>part.Movable&&part.Visuals.Count>0))
   throw new InvalidDataException("模型缺少可拖动的关节或 STL 连杆。");
  return arm;
 }
 public static MeshGeometry3D ReadStl(string file,Vector3D scale){
  if(!Path.GetExtension(file).Equals(".stl",StringComparison.OrdinalIgnoreCase))
   throw new InvalidDataException("当前模型画面支持 STL 网格。");
  using(var binary=new BinaryReader(File.OpenRead(file))){
   if(binary.BaseStream.Length<84)throw new InvalidDataException("STL 文件不完整。");
   binary.BaseStream.Position=80;
   uint faces=binary.ReadUInt32();
   if(faces==0||faces>300000||binary.BaseStream.Length!=84L+50L*faces)
    throw new InvalidDataException("请选择格式有效的二进制 STL 网格。");
   var mesh=new MeshGeometry3D();
   for(uint index=0;index<faces;index++){
    binary.BaseStream.Seek(12,SeekOrigin.Current);
    for(int corner=0;corner<3;corner++){
     mesh.TriangleIndices.Add(mesh.Positions.Count);
     var point=new Point3D(binary.ReadSingle()*scale.X,binary.ReadSingle()*scale.Y,binary.ReadSingle()*scale.Z);
     if(Double.IsNaN(point.X)||Double.IsNaN(point.Y)||Double.IsNaN(point.Z)||
        Double.IsInfinity(point.X)||Double.IsInfinity(point.Y)||Double.IsInfinity(point.Z))
      throw new InvalidDataException("STL 顶点包含无效坐标。");
     mesh.Positions.Add(point);
    }
    binary.ReadUInt16();
   }
   mesh.Freeze();
   return mesh;
  }
 }
 public static string FileDigest(string file){
  using(var hash=System.Security.Cryptography.SHA256.Create())
  using(var stream=File.OpenRead(file))
   return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
 }
}
}
