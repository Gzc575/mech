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

 void ShowOfflineRobotTeaching(){
  if(offlineTeachingWindow!=null){offlineTeachingWindow.Activate();return;}
  var body=new StackPanel();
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
   var b=arm.Bounds;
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
   if(model==null)return;
   var frames=model.Forward(axes.Select(item=>item.Value).ToArray());
   for(int i=0;i<frames.Length;i++){
    var group=(Model3DGroup)arm.Children[i];
    group.Transform=new MatrixTransform3D(frames[i]);
   }
   tip=frames[frames.Length-1];
   sample.Text=String.Format(CultureInfo.InvariantCulture,"{0} · 模型基座 XYZ (mm)   {1:0.0} / {2:0.0} / {3:0.0}",
    model.Tip,tip.OffsetX*1000,tip.OffsetY*1000,tip.OffsetZ*1000);
  };
  Func<string,Task> load=async path=>{
   if(loading)return;
   loading=true;
   var host=offlineTeachingWindow;
   status.Text="正在加载机器人模型…";
   try{
    var loaded=await Task.Run(()=>OfflineArm.Open(path));
    if(offlineTeachingWindow!=host||!host.IsVisible)return;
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
   if(model==null||GzcOrbitController.ControlHit(e.OriginalSource as DependencyObject,stage))return;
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
   if(dialog.ShowDialog(offlineTeachingWindow)==true)await load(dialog.FileName);
  },true));
  controls.Children.Add(SLButton("保存当前点位",()=>{
   if(model==null){status.Text="请先打开机器人模型。";return;}
   var dialog=new Microsoft.Win32.SaveFileDialog{Filter="GZC 离线点位 (*.json)|*.json",
    DefaultExt=".json",FileName="定点.json",AddExtension=true};
   if(dialog.ShowDialog(offlineTeachingWindow)!=true)return;
   var point=OfflineModelPose(tip);
   File.WriteAllText(dialog.FileName,Json.Write(new{format="gzc.offline-point.v1",robot=model.Name,
    model_sha256=modelDigest,frame=model.Root,tip=model.Tip,
    joints=model.Segments.Where(part=>part.Movable).Select(part=>part.Name).ToArray(),
    joints_deg=axes.Select(slider=>slider.Value).ToArray(),pose_m_qwxyz=point}),new UTF8Encoding(false));
   status.Text="已保存离线点位 · "+Path.GetFileName(dialog.FileName);
  }));
  controls.Children.Add(SLButton("打开已保存点位",()=>{
   if(model==null){status.Text="请先打开保存点位时使用的模型。";return;}
   var dialog=new Microsoft.Win32.OpenFileDialog{Filter="GZC 离线点位 (*.json)|*.json",CheckFileExists=true};
   if(dialog.ShowDialog(offlineTeachingWindow)!=true)return;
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
  string builtin=Path.Combine(home,"离线机器人模型","GP12","gp12.urdf");
  if(File.Exists(builtin))controls.Children.Insert(0,SLButton("内置 GP12",async ()=>await load(builtin)));
  offlineTeachingWindow=SceneDialog("离线示教",body);
  offlineTeachingWindow.Width=980;
  offlineTeachingWindow.Height=790;
  offlineTeachingWindow.Closed+=(s,e)=>offlineTeachingWindow=null;
  offlineTeachingWindow.Show();
  if(File.Exists(builtin)&&StandardTargetAdapter()=="yaskawa_hses")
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
 static MeshGeometry3D ReadStl(string file,Vector3D scale){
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
