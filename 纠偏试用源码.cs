using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace MechMindExportTool {
public class CorrectionCase {
 public string schema="mech-gzc-correction/v1",name="新纠偏配置",translation_unit="m",coordinate_frame="robot_base",mode="tray",source="手工输入";
 public bool is_example;
 // Historical *_flange fields store the selected robot pose kind; never infer it from numbers.
 public string robot_pose_type="tcp";
 public Dictionary<string,object> viz_bindings=new Dictionary<string,object>();
 public double[] reference_photo_flange,reference_object,reference_slot,reference_place_flange,current_photo_flange,current_object,tool_in_flange;
 public List<double[]> current_slots=new List<double[]>(),fixed_place_flanges=new List<double[]>();
 public static CorrectionCase Read(string text){
  var d=Json.Read(text);if(Json.Str(d,"schema")=="mech-gzc-correction-result/v1"&&Json.Value(d,"input") is Dictionary<string,object>)d=(Dictionary<string,object>)d["input"];string unit=Json.Str(d,"translation_unit");if(unit!="m"&&unit!="mm")throw new Exception("配置需声明 translation_unit 为 m 或 mm，避免把毫米当米。");
  if(Json.Str(d,"coordinate_frame")!="robot_base")throw new Exception("请先把输入转换到机器人基坐标系，并声明 coordinate_frame=robot_base。");
  var c=new CorrectionCase{name=Json.Str(d,"name","导入配置"),source=Json.Str(d,"source","文件导入"),mode=Json.Str(d,"mode","tray"),is_example=Json.Bool(d,"is_example")};
  c.robot_pose_type=Json.Str(d,"robot_pose_type","flange");if(c.robot_pose_type!="tcp"&&c.robot_pose_type!="flange")throw new Exception("robot_pose_type 应为 tcp 或 flange。");
  var bindings=Json.Value(d,"viz_bindings") as Dictionary<string,object>;if(bindings!=null)c.viz_bindings=bindings;
  if(c.mode!="tray"&&c.mode!="fixed")throw new Exception("mode 应为 tray 或 fixed。");
  double scale=unit=="mm"?.001:1;
  foreach(string key in CorrectionMath.SingleFields){var v=Json.Value(d,key);if(v!=null)typeof(CorrectionCase).GetField(key).SetValue(c,CorrectionMath.ReadPose(v,scale));}
  foreach(string key in new[]{"current_slots","fixed_place_flanges"}){var values=Json.Value(d,key) as IEnumerable;if(values==null)continue;var rows=new List<double[]>();foreach(var value in values)rows.Add(CorrectionMath.ReadPose(value,scale));typeof(CorrectionCase).GetField(key).SetValue(c,rows);}
  return c;
 }
}
public class CorrectionResult {
 public List<double[]> flange=new List<double[]>(),tool=new List<double[]>(),objects=new List<double[]>();
 public string mode,robot_pose_type;public bool has_tool;public double reference_reproduction_error;
 public List<double[]> Motion{get{return robot_pose_type=="tcp"?tool:flange;}}
}
public static class CorrectionMath {
 public static readonly string[] SingleFields={"reference_photo_flange","reference_object","reference_slot","reference_place_flange","current_photo_flange","current_object","tool_in_flange"};
 public static double[] ReadPose(object value,double scale=1){
  var list=new List<object>();var a=value as IEnumerable;if(a==null||value is string)throw new Exception("位姿应为七个数字的数组。");foreach(var p in a)list.Add(p);
  if(list.Count==1&&list[0] is IEnumerable)return ReadPose(list[0],scale);
  if(list.Count!=7)throw new Exception("每个位姿需为 [x,y,z,qw,qx,qy,qz] 七个数字。");
  if(list.Any(p=>p is bool))throw new Exception("位姿需要数字，不能填写 true/false。");var pose=list.Select(p=>Convert.ToDouble(p,CultureInfo.InvariantCulture)).ToArray();for(int i=0;i<3;i++)pose[i]*=scale;Matrix(pose);return pose;
 }
 public static double[] ParsePose(string text,double scale){
  const string pattern=@"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?";
  var tokens=Regex.Matches(text,pattern).Cast<Match>().ToList();var remainder=Regex.Replace(text,pattern,"");
  if(tokens.Count!=7||Regex.IsMatch(remainder,@"[^\s,;\[\]()]"))throw new Exception("请填一个七数位姿 [x,y,z,qw,qx,qy,qz]。欧拉角的六数格式需先明确机器人角度约定后转换。");
  return ReadPose(tokens.Select(m=>(object)double.Parse(m.Value,CultureInfo.InvariantCulture)).ToArray(),scale);
 }
 public static List<double[]> ParsePoseList(string text,double scale){
  if(string.IsNullOrWhiteSpace(text))return new List<double[]>();
  try{var raw=Json.Value(Json.Read("{\"poses\":"+text+"}"),"poses") as IEnumerable;if(raw!=null){var values=new List<object>();foreach(var value in raw)values.Add(value);if(values.Count==0)return new List<double[]>();if(values[0] is IEnumerable&&!(values[0] is string))return values.Select(value=>ReadPose(value,scale)).ToList();return new List<double[]>{ReadPose(values,scale)};}}
  catch(System.ArgumentException){}
  return text.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).Select(line=>ParsePose(line,scale)).ToList();
 }
 public static double[,] Identity(){var a=new double[4,4];for(int i=0;i<4;i++)a[i,i]=1;return a;}
 public static double[,] Matrix(double[] p){
  if(p==null||p.Length!=7||p.Any(v=>double.IsNaN(v)||double.IsInfinity(v)))throw new Exception("位姿缺失，或包含无效数值。");
  double scale=p.Skip(3).Max(qv=>Math.Abs(qv));if(scale==0)throw new Exception("四元数不能全为零。");double n=Math.Sqrt(p.Skip(3).Sum(qv=>Math.Pow(qv/scale,2)));
  double w=(p[3]/scale)/n,x=(p[4]/scale)/n,y=(p[5]/scale)/n,z=(p[6]/scale)/n;var a=Identity();
  a[0,0]=1-2*(y*y+z*z);a[0,1]=2*(x*y-z*w);a[0,2]=2*(x*z+y*w);
  a[1,0]=2*(x*y+z*w);a[1,1]=1-2*(x*x+z*z);a[1,2]=2*(y*z-x*w);
  a[2,0]=2*(x*z-y*w);a[2,1]=2*(y*z+x*w);a[2,2]=1-2*(x*x+y*y);
  for(int i=0;i<3;i++)a[i,3]=p[i];return a;
 }
 public static double[,] Mul(double[,] a,double[,] b){var c=new double[4,4];for(int i=0;i<4;i++)for(int j=0;j<4;j++)for(int k=0;k<4;k++)c[i,j]+=a[i,k]*b[k,j];return c;}
 public static double[,] Inv(double[,] a){var b=Identity();for(int i=0;i<3;i++){for(int j=0;j<3;j++)b[i,j]=a[j,i];for(int k=0;k<3;k++)b[i,3]-=a[k,i]*a[k,3];}return b;}
 public static double[] Pose(double[,] a){
  foreach(double value in a)if(double.IsNaN(value)||double.IsInfinity(value))throw new Exception("计算产生无效数值，请核对位姿的单位和数量级。");
  double w,x,y,z,s,trace=a[0,0]+a[1,1]+a[2,2];
  if(trace>0){s=Math.Sqrt(trace+1)*2;w=s/4;x=(a[2,1]-a[1,2])/s;y=(a[0,2]-a[2,0])/s;z=(a[1,0]-a[0,1])/s;}
  else if(a[0,0]>a[1,1]&&a[0,0]>a[2,2]){s=Math.Sqrt(Math.Max(0,1+a[0,0]-a[1,1]-a[2,2]))*2;w=(a[2,1]-a[1,2])/s;x=s/4;y=(a[0,1]+a[1,0])/s;z=(a[0,2]+a[2,0])/s;}
  else if(a[1,1]>a[2,2]){s=Math.Sqrt(Math.Max(0,1+a[1,1]-a[0,0]-a[2,2]))*2;w=(a[0,2]-a[2,0])/s;x=(a[0,1]+a[1,0])/s;y=s/4;z=(a[1,2]+a[2,1])/s;}
  else{s=Math.Sqrt(Math.Max(0,1+a[2,2]-a[0,0]-a[1,1]))*2;w=(a[1,0]-a[0,1])/s;x=(a[0,2]+a[2,0])/s;y=(a[1,2]+a[2,1])/s;z=s/4;}
  double n=Math.Sqrt(w*w+x*x+y*y+z*z),sign=w<0?-1:1;return new[]{a[0,3],a[1,3],a[2,3],sign*w/n,sign*x/n,sign*y/n,sign*z/n};
 }
 static double[,] Required(double[] pose,string name){if(pose==null)throw new Exception("还缺少“"+name+"”，请先填写或导入。");return Matrix(pose);}
 public static CorrectionResult Solve(CorrectionCase c){
  if(c.coordinate_frame!="robot_base"||c.translation_unit!="m")throw new Exception("内部输入必须统一为机器人基坐标系和米。");
  if(c.robot_pose_type!="tcp"&&c.robot_pose_type!="flange")throw new Exception("机器人输入必须声明 TCP 或法兰。");
  var f0=Required(c.reference_photo_flange,"基准拍照机器人位姿");var o0=Required(c.reference_object,"基准工件");var p0=Required(c.reference_place_flange??(c.mode=="fixed"?c.fixed_place_flanges.FirstOrDefault():null),"基准放置机器人位姿");var f=Required(c.current_photo_flange,"本次拍照机器人位姿");var o=Required(c.current_object,"本次工件");
  var h0=Mul(Inv(f0),o0);var h=Mul(Inv(f),o);var result=new CorrectionResult{mode=c.mode,robot_pose_type=c.robot_pose_type,has_tool=c.robot_pose_type=="tcp"||c.tool_in_flange!=null};
  var targets=new List<double[,]>();
  if(c.mode=="fixed"){
   foreach(var p in c.fixed_place_flanges.Count>0?c.fixed_place_flanges:new List<double[]>{c.reference_place_flange})targets.Add(Mul(Matrix(p),h0));
  }else{
   var s0=Required(c.reference_slot,"基准空位");if(c.current_slots.Count==0)throw new Exception("当前没有空位。请载入本次 tray 空位；不会沿用默认位置。");
   var k=Mul(Mul(Inv(s0),p0),h0);foreach(var s in c.current_slots)targets.Add(Mul(Matrix(s),k));
  }
  var invh=Inv(h);foreach(var target in targets){var motion=Mul(target,invh);result.objects.Add(Pose(target));if(c.robot_pose_type=="tcp"){result.tool.Add(Pose(motion));if(c.tool_in_flange!=null)result.flange.Add(Pose(Mul(motion,Inv(Matrix(c.tool_in_flange)))));}else{result.flange.Add(Pose(motion));if(result.has_tool)result.tool.Add(Pose(Mul(motion,Matrix(c.tool_in_flange))));}}
  var reproduced=Mul(Mul(p0,h0),Inv(h0));double error=0;for(int i=0;i<4;i++)for(int j=0;j<4;j++)error=Math.Max(error,Math.Abs(reproduced[i,j]-p0[i,j]));result.reference_reproduction_error=error;return result;
 }
 public static double Angle(double[] a,double[] b){var d=Mul(Inv(Matrix(a)),Matrix(b));return Math.Acos(Math.Max(-1,Math.Min(1,(d[0,0]+d[1,1]+d[2,2]-1)/2)))*180/Math.PI;}
 public static double[] Offset(double x,double y,double z,double rz=0){double a=rz*Math.PI/360;return new[]{x,y,z,Math.Cos(a),0,0,Math.Sin(a)};}
 public static CorrectionCase Demo(double gx=3,double gy=-2,double ga=2,double tx=20,double ty=10,double ta=5){
  var c=new CorrectionCase{name="抓偏＋tray 位置变化演示",source="演示数据",is_example=true,robot_pose_type="flange"};c.reference_photo_flange=Offset(.4,.1,.3);c.reference_place_flange=Offset(.6,-.2,.15);c.reference_slot=Offset(.6,-.2,0);c.current_photo_flange=(double[])c.reference_photo_flange.Clone();
  var h0=Matrix(Offset(0,0,.12));c.reference_object=Pose(Mul(Matrix(c.reference_photo_flange),h0));c.current_object=Pose(Mul(Matrix(c.current_photo_flange),Mul(h0,Matrix(Offset(gx*.001,gy*.001,0,ga)))));
  var change=Matrix(Offset(tx*.001,ty*.001,0,ta));for(int i=0;i<3;i++)c.current_slots.Add(Pose(Mul(Mul(Matrix(c.reference_slot),change),Matrix(Offset(i*.08,0,0)))));
  c.tool_in_flange=Offset(0,0,.2);return c;
 }
}
public class CorrectionOutputRow {
 public int Number{get;set;}public string X{get;set;}public string Y{get;set;}public string Z{get;set;}public string Change{get;set;}public string Angle{get;set;}
}
public partial class Tool {
 Grid correctionPage;StackPanel correctionInputs,correctionDemoPanel;TextBlock correctionState,correctionMessage,correctionStats;TextBox correctionName;DataGrid correctionOutput;
 Viewport3D correctionViewport;Model3DGroup correctionModels;PerspectiveCamera correctionCamera;TextBlock correctionViewCaption;Canvas correctionLabels;
 readonly List<Tuple<Point3D,string>> correctionLabelAnchors=new List<Tuple<Point3D,string>>();
 CorrectionCase correctionCase=new CorrectionCase();CorrectionResult correctionResult;readonly Dictionary<string,TextBlock> correctionSummaries=new Dictionary<string,TextBlock>();
 bool correctionUpdating,correctionGripView,correctionDemoControlsActive;double correctionYaw=35,correctionPitch=25,correctionDistance=1;Point correctionDrag;bool correctionDragging;Point3D correctionCenter;
 readonly List<Slider> correctionSliders=new List<Slider>();RadioButton correctionTrayMode,correctionFixedMode;
 void CorrectionNote(string text){correctionMessage.Text=text;}
 void ShowCorrection(){io.Visibility=Visibility.Collapsed;E<UIElement>("ExportPage").Visibility=Visibility.Collapsed;correctionPage.Visibility=Visibility.Visible;E<Button>("NavCorrection").Background=GzcTheme.Map("Background",new SolidColorBrush(Color.FromRgb(35,61,93)));E<Button>("NavExport").Background=E<Button>("NavIo").Background=GzcTheme.Map("Background",Brushes.Transparent);}
 void InitCorrection(){
  correctionPage=new Grid{Visibility=Visibility.Collapsed,Margin=new Thickness(26,24,26,18)};Grid.SetColumn(correctionPage,1);E<Grid>("MainLayout").Children.Add(correctionPage);
  correctionPage.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});correctionPage.RowDefinitions.Add(new RowDefinition());correctionPage.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
  var header=new StackPanel();header.Children.Add(new TextBlock{Text="放置纠偏",FontSize=25,FontWeight=FontWeights.SemiBold,Foreground=GzcTheme.Map("Foreground",Brushes.DarkSlateGray)});header.Children.Add(new TextBlock{Text="选择 Viz 工程与参考点，查看机器人场景；工件位姿来自 Vision，机器人输入区分 TCP / 法兰。",Foreground=GzcTheme.Map("Foreground",Brushes.SlateGray),Margin=new Thickness(0,7,0,9)});
  var tools=new WrapPanel();tools.Children.Add(ActionButton("本地数学演示",()=>LoadCorrectionDemo()));tools.Children.Add(ActionButton("载入实际配置 / 数据",LoadCorrectionFile));tools.Children.Add(ActionButton("新建空白",()=>{correctionCase=new CorrectionCase();correctionDemoControlsActive=false;RefreshCorrection();}));tools.Children.Add(ActionButton("保存配置",SaveCorrectionFile));tools.Children.Add(ActionButton("导出 Vision 接线包",ExportCorrectionPackage));header.Children.Add(tools);InitVizCorrectionHeader(header);
  correctionState=new TextBlock{Text="离线试用 · 尚未载入数据",Foreground=GzcTheme.Map("Foreground",Brushes.SteelBlue),FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,3,0,12)};header.Children.Add(correctionState);correctionPage.Children.Add(header);
  var columns=new Grid();columns.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(390)});columns.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});Grid.SetRow(columns,1);correctionPage.Children.Add(columns);
  correctionInputs=new StackPanel{Margin=new Thickness(0,0,16,0)};columns.Children.Add(new ScrollViewer{Content=correctionInputs,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
  correctionName=new TextBox{Text=correctionCase.name,Margin=new Thickness(0,0,0,10)};correctionInputs.Children.Add(Label("配置名称",true));correctionInputs.Children.Add(correctionName);correctionName.TextChanged+=(s,e)=>{if(!correctionUpdating)correctionCase.name=correctionName.Text;};
  var modes=new WrapPanel();correctionTrayMode=new RadioButton{Content="tray 识别空位",IsChecked=true,GroupName="GzcCorrectionMode",Margin=new Thickness(0,0,18,0)};correctionFixedMode=new RadioButton{Content="固定放置位",GroupName="GzcCorrectionMode"};modes.Children.Add(correctionTrayMode);modes.Children.Add(correctionFixedMode);correctionInputs.Children.Add(Card(modes));
  correctionTrayMode.Checked+=(s,e)=>{if(!correctionUpdating){correctionCase.mode="tray";RefreshCorrection();}};correctionFixedMode.Checked+=(s,e)=>{if(!correctionUpdating){correctionCase.mode="fixed";RefreshCorrection();}};
  correctionDemoPanel=new StackPanel();correctionInputs.Children.Add(Card(correctionDemoPanel));
  correctionDemoPanel.Children.Add(Label("演示调节 · 观察纠偏怎样变化",true));string[] sliderNames={"工件抓偏 X（mm）","工件抓偏 Y（mm）","工件抓偏旋转（°）","tray 偏移 X（mm）","tray 偏移 Y（mm）","tray 旋转（°）"};
  for(int i=0;i<sliderNames.Length;i++){int index=i;var value=new TextBlock{Foreground=GzcTheme.Map("Foreground",Brushes.SteelBlue)};var row=new DockPanel();row.Children.Add(new TextBlock{Text=sliderNames[i],Width=185,VerticalAlignment=VerticalAlignment.Center});var slider=new Slider{Minimum=i<3?-10:-50,Maximum=i<3?10:50,Width=140,Margin=new Thickness(0,0,8,0),TickFrequency=1};if(i==5){slider.Minimum=-20;slider.Maximum=20;}row.Children.Add(slider);row.Children.Add(value);correctionSliders.Add(slider);correctionDemoPanel.Children.Add(row);slider.ValueChanged+=(s,e)=>{value.Text=slider.Value.ToString("0.0",CultureInfo.InvariantCulture);if(!correctionUpdating)LoadCorrectionDemo(false);};}
  correctionDemoPanel.Children.Add(Label("滑块只用于演示；实际数据不受演示范围限制。"));
  correctionInputs.Children.Add(Label("① 基准数据 · 同一次正确抓持与放置",true));
  AddCorrectionPoseCard("reference_photo_flange","基准拍照法兰","标准工件抓好后，同一次拍照时的机器人位姿。");AddCorrectionPoseCard("reference_object","基准工件","与上项同一次拍照的工件位姿，机器人基坐标系。");AddCorrectionPoseCard("reference_slot","基准空位","示教正确放置点时对应的空位识别位姿。");AddCorrectionPoseCard("reference_place_flange","基准放置法兰","标准工件正确放入基准空位时的机器人位姿。");
  correctionInputs.Children.Add(Label("② 本次数据",true));AddCorrectionPoseCard("current_photo_flange","本次拍照法兰","本次手持工件拍照时的机器人位姿。");AddCorrectionPoseCard("current_object","本次工件","与本次拍照机器人位姿对应的工件识别结果。");AddCorrectionPoseCard("current_slots","本次空位列表","tray 本次剩余空位。每行一个七数位姿。");AddCorrectionPoseCard("fixed_place_flanges","固定放置法兰列表","固定模式可选多个已示教放置点；留空时使用基准放置点。");AddCorrectionPoseCard("tool_in_flange","TCP 相对法兰","可从当前 Viz 工具读取。直接用 TCP 纠偏不依赖此项；转换法兰时使用。");
  var right=new Grid();Grid.SetColumn(right,1);columns.Children.Add(right);right.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});right.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});right.RowDefinitions.Add(new RowDefinition{Height=new GridLength(180)});
  var visual=new DockPanel{Background=GzcTheme.Map("Background",Brushes.White),Margin=new Thickness(0,0,0,10)};var cameraTools=new WrapPanel();DockPanel.SetDock(cameraTools,Dock.Top);visual.Children.Add(cameraTools);cameraTools.Children.Add(ActionButton("查看放置位置",()=>{correctionGripView=false;DrawCorrection(true);}));cameraTools.Children.Add(ActionButton("在夹爪里看抓偏",()=>{correctionGripView=true;DrawCorrection(true);}));cameraTools.Children.Add(ActionButton("适应视图",()=>DrawCorrection(true)));
  correctionViewCaption=new TextBlock{Text="坐标示意 · 拖动旋转，滚轮缩放",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(10,0,10,8),Foreground=GzcTheme.Map("Foreground",Brushes.SlateGray)};DockPanel.SetDock(correctionViewCaption,Dock.Bottom);visual.Children.Add(correctionViewCaption);
  correctionViewport=new Viewport3D{ClipToBounds=true};correctionCamera=new PerspectiveCamera{FieldOfView=40,NearPlaneDistance=.00001,UpDirection=new Vector3D(0,0,1)};correctionViewport.Camera=correctionCamera;correctionModels=new Model3DGroup();correctionViewport.Children.Add(new ModelVisual3D{Content=correctionModels});var stage=new Grid{Background=GzcTheme.Map("Background",Brushes.White),ClipToBounds=true};stage.Children.Add(correctionViewport);correctionLabels=new Canvas{IsHitTestVisible=false,ClipToBounds=true};stage.Children.Add(correctionLabels);visual.Children.Add(stage);stage.SizeChanged+=(s,e)=>UpdateCorrectionLabels();
  stage.MouseDown+=(s,e)=>{correctionDrag=e.GetPosition(stage);correctionDragging=true;stage.CaptureMouse();};stage.MouseUp+=(s,e)=>{correctionDragging=false;stage.ReleaseMouseCapture();};stage.MouseMove+=(s,e)=>{if(!correctionDragging)return;var p=e.GetPosition(stage);correctionYaw+=(p.X-correctionDrag.X)*.5;correctionPitch=Math.Max(-80,Math.Min(80,correctionPitch+(p.Y-correctionDrag.Y)*.4));correctionDrag=p;PositionCorrectionCamera();};stage.MouseWheel+=(s,e)=>{correctionDistance*=e.Delta>0?.85:1.18;PositionCorrectionCamera();e.Handled=true;};right.Children.Add(visual);
  correctionStats=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10),Foreground=GzcTheme.Map("Foreground",Brushes.DarkSlateGray)};Grid.SetRow(correctionStats,1);right.Children.Add(correctionStats);
  var results=new DockPanel();Grid.SetRow(results,2);right.Children.Add(results);var resultTools=new WrapPanel();DockPanel.SetDock(resultTools,Dock.Top);results.Children.Add(resultTools);resultTools.Children.Add(ActionButton("重新试算",()=>CalculateCorrection(),true));resultTools.Children.Add(ActionButton("复制目标工件",()=>{try{int i=CorrectionSelected();Clipboard.SetText(Json.Write(new[]{correctionResult.objects[i]}));CorrectionNote("已复制工件目标 Pose[]，不是 TCP；Viz 仍需使用本次实际抓持关系。");}catch(Exception ex){CorrectionNote(ex.Message);}}));resultTools.Children.Add(ActionButton("复制选中法兰",()=>CopyCorrection(false)));resultTools.Children.Add(ActionButton("复制选中 TCP",()=>CopyCorrection(true)));resultTools.Children.Add(ActionButton("导出计算结果",ExportCorrectionResult));
  correctionOutput=new DataGrid{AutoGenerateColumns=false,CanUserAddRows=false,IsReadOnly=true,SelectionMode=DataGridSelectionMode.Single,MinHeight=100,RowHeight=34,ColumnHeaderHeight=34,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,HorizontalGridLinesBrush=new SolidColorBrush(Color.FromRgb(228,236,243)),BorderBrush=GzcTheme.Map("Border",new SolidColorBrush(Color.FromRgb(218,229,239))),RowBackground=Brushes.White,AlternatingRowBackground=new SolidColorBrush(Color.FromRgb(245,249,252))};foreach(var col in new[]{new[]{"候选","Number"},new[]{"法兰 X mm","X"},new[]{"Y mm","Y"},new[]{"Z mm","Z"},new[]{"相对基准 mm","Change"},new[]{"旋转变化 °","Angle"}})correctionOutput.Columns.Add(new DataGridTextColumn{Header=col[0],Binding=new System.Windows.Data.Binding(col[1]),Width=col[1]=="Number"?52:col[1]=="Change"?130:100});correctionOutput.SelectionChanged+=(s,e)=>DrawCorrection(false);results.Children.Add(correctionOutput);
  correctionMessage=new TextBlock{Text="选择演示数据即可操作；也可以载入真实位姿配置。此页只试算，不发送机器人动作。",TextWrapping=TextWrapping.Wrap,Foreground=GzcTheme.Map("Foreground",Brushes.SlateGray),Margin=new Thickness(0,12,0,0)};Grid.SetRow(correctionMessage,2);correctionPage.Children.Add(correctionMessage);
  Click(window,"NavCorrection",ShowCorrection);E<Button>("NavExport").Click+=(s,e)=>{correctionPage.Visibility=Visibility.Collapsed;E<Button>("NavCorrection").Background=GzcTheme.Map("Background",Brushes.Transparent);};E<Button>("NavIo").Click+=(s,e)=>{correctionPage.Visibility=Visibility.Collapsed;E<Button>("NavCorrection").Background=GzcTheme.Map("Background",Brushes.Transparent);};RefreshCorrection(false);
 }
 void AddCorrectionPoseCard(string key,string title,string explanation){
  var box=new StackPanel();var top=new DockPanel();var edit=ActionButton("填写 / 粘贴",()=>EditCorrectionPose(key,CorrectionPoseTitle(key,title)));DockPanel.SetDock(edit,Dock.Right);top.Children.Add(edit);var titleBlock=Label(title,true);correctionPoseTitles[key]=titleBlock;top.Children.Add(titleBlock);box.Children.Add(top);box.Children.Add(Label(explanation));AddVizPoseActions(box,key);var summary=new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=GzcTheme.Map("Foreground",Brushes.SteelBlue)};correctionSummaries[key]=summary;box.Children.Add(summary);var card=Card(box);card.Tag=key;correctionInputs.Children.Add(card);
 }
 static string CorrectionPoseText(double[] pose){return pose==null?"尚未填写":string.Format(CultureInfo.InvariantCulture,"X {0:0.###}　Y {1:0.###}　Z {2:0.###} mm\nq [{3:0.####}, {4:0.####}, {5:0.####}, {6:0.####}]",pose[0]*1000,pose[1]*1000,pose[2]*1000,pose[3],pose[4],pose[5],pose[6]);}
 void RefreshCorrection(bool calculate=true){
  RefreshCorrectionPoseLabels();if(correctionOutput!=null)correctionOutput.Columns[1].Header=CorrectionRobotKind+" X mm";correctionUpdating=true;correctionName.Text=correctionCase.name;correctionTrayMode.IsChecked=correctionCase.mode=="tray";correctionFixedMode.IsChecked=correctionCase.mode=="fixed";((Border)correctionDemoPanel.Parent).Visibility=correctionDemoControlsActive?Visibility.Visible:Visibility.Collapsed;
  foreach(var pair in correctionSummaries){var field=typeof(CorrectionCase).GetField(pair.Key);if(pair.Key=="current_slots"||pair.Key=="fixed_place_flanges"){var values=(List<double[]>)field.GetValue(correctionCase);pair.Value.Text=values.Count==0?"尚未填写":values.Count+" 个位姿\n"+CorrectionPoseText(values[0]);}else pair.Value.Text=CorrectionPoseText((double[])field.GetValue(correctionCase));}
  foreach(var card in correctionInputs.Children.OfType<Border>()){string key=card.Tag as string;if(key=="reference_slot"||key=="current_slots")card.Visibility=correctionCase.mode=="fixed"?Visibility.Collapsed:Visibility.Visible;if(key=="fixed_place_flanges")card.Visibility=correctionCase.mode=="fixed"?Visibility.Visible:Visibility.Collapsed;}
  correctionState.Text=(correctionCase.reference_photo_flange==null&&correctionCase.current_object==null?"尚未载入数据":correctionCase.is_example?"演示数据":"实际/手工数据")+" · 离线试算 · "+(correctionCase.source=="演示数据"?"本地示例":correctionCase.source)+" · "+(correctionCase.mode=="tray"?"tray 识别空位":"固定放置位");correctionUpdating=false;if(calculate)CalculateCorrection();else DrawCorrection(true);
 }
 void LoadCorrectionDemo(bool reset=true){
  if(reset){correctionUpdating=true;double[] v={3,-2,2,20,10,5};for(int i=0;i<6;i++)correctionSliders[i].Value=v[i];correctionUpdating=false;}
  string mode=correctionCase.mode,previousName=correctionCase.name;correctionDemoControlsActive=true;correctionCase=CorrectionMath.Demo(correctionSliders[0].Value,correctionSliders[1].Value,correctionSliders[2].Value,correctionSliders[3].Value,correctionSliders[4].Value,correctionSliders[5].Value);correctionCase.mode=mode;if(!reset)correctionCase.name=previousName;RefreshCorrection();
 }
 void CalculateCorrection(){
  try{correctionResult=CorrectionMath.Solve(correctionCase);var rows=new List<CorrectionOutputRow>();var comparison=correctionCase.reference_place_flange??correctionCase.fixed_place_flanges.FirstOrDefault();for(int i=0;i<correctionResult.Motion.Count;i++){var p=correctionResult.Motion[i];double distance=Math.Sqrt(Enumerable.Range(0,3).Sum(k=>Math.Pow((p[k]-comparison[k])*1000,2)));rows.Add(new CorrectionOutputRow{Number=i+1,X=(p[0]*1000).ToString("0.###"),Y=(p[1]*1000).ToString("0.###"),Z=(p[2]*1000).ToString("0.###"),Change=distance.ToString("0.###"),Angle=CorrectionMath.Angle(comparison,p).ToString("0.###")});}int selected=Math.Max(0,correctionOutput.SelectedIndex);correctionOutput.Columns[1].Header=(correctionCase.robot_pose_type=="tcp"?"TCP":"法兰")+" X mm";correctionOutput.ItemsSource=rows;if(rows.Count>0)correctionOutput.SelectedIndex=Math.Min(selected,rows.Count-1);correctionStats.Text="③ 试算结果 · "+rows.Count+" 个候选\n相对基准变化包含换槽位距离；不等同于单纯抓偏量。\n"+(correctionCase.robot_pose_type=="tcp"?"以 TCP 计算抓持关系；Vision 工件位姿保持工件语义。":correctionResult.has_tool?"以法兰计算，已按工具局部参数转换 TCP。":"旧配置使用法兰输入，尚无 TCP 转换参数。");CorrectionNote("计算完成 · 输入："+CorrectionRobotKind+" / 工件位姿 · Pose[] 使用米和 qw,qx,qy,qz。场景跟随不代表运动可达或碰撞检查通过。");DrawCorrection(true);}
  catch(Exception ex){correctionResult=null;correctionOutput.ItemsSource=null;correctionStats.Text="数据待补齐";CorrectionNote(ex.Message);DrawCorrection(true);}
 }
 void EditCorrectionPose(string key,string title){
  bool multi=key=="current_slots"||key=="fixed_place_flanges";var field=typeof(CorrectionCase).GetField(key);var poses=multi?(List<double[]>)field.GetValue(correctionCase):new List<double[]>();if(!multi&&field.GetValue(correctionCase)!=null)poses.Add((double[])field.GetValue(correctionCase));
  var dialog=new Window{Title=title,Width=700,Height=470,MinWidth=550,MinHeight=350,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=GzcTheme.Map("Background",Brushes.White)};if(window.IsVisible)dialog.Owner=window;dialog.Resources.MergedDictionaries.Add(window.Resources);
  var panel=new DockPanel{Margin=new Thickness(22)};dialog.Content=panel;var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);panel.Children.Add(top);top.Children.Add(Label(title,true));top.Children.Add(Label(key=="tool_in_flange"?"此项是 TCP 相对法兰的局部位姿。":"此项是机器人基坐标系下的位姿。"));var units=new WrapPanel();var mm=new RadioButton{Content="位置：毫米",IsChecked=true,GroupName="CorrectionEditorUnit",Margin=new Thickness(0,0,20,0)};var m=new RadioButton{Content="位置：米",GroupName="CorrectionEditorUnit"};units.Children.Add(mm);units.Children.Add(m);top.Children.Add(units);top.Children.Add(Label((multi?"每行一个":"一个")+"位姿：[x,y,z,qw,qx,qy,qz]。位置单位按上方选择，四元数不变。"));
  var text=new TextBox{AcceptsReturn=multi,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,10),Text=string.Join("\n",poses.Select(p=>Json.Write(p.Select((x,i)=>i<3?x*1000:x).ToArray())))};
  var bottom=new StackPanel();DockPanel.SetDock(bottom,Dock.Bottom);panel.Children.Add(bottom);var error=new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=GzcTheme.Map("Foreground",Brushes.Firebrick)};bottom.Children.Add(error);var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};bottom.Children.Add(buttons);buttons.Children.Add(ActionButton("清空本项",()=>{field.SetValue(correctionCase,multi?(object)new List<double[]>():null);correctionCase.viz_bindings.Remove(key);correctionDemoControlsActive=false;RefreshCorrection();dialog.Close();}));buttons.Children.Add(ActionButton("取消",()=>dialog.Close()));buttons.Children.Add(ActionButton("应用并试算",()=>{try{double scale=mm.IsChecked==true?.001:1;field.SetValue(correctionCase,multi?(object)CorrectionMath.ParsePoseList(text.Text,scale):(object)CorrectionMath.ParsePose(text.Text,scale));correctionCase.viz_bindings.Remove(key);correctionCase.source=correctionCase.is_example?"演示数据（手工修改）":"手工填写的位姿";correctionDemoControlsActive=false;RefreshCorrection();dialog.Close();}catch(Exception ex){error.Text=ex.Message;}},true));panel.Children.Add(text);dialog.ShowDialog();
 }
 void LoadCorrectionFile(){var p=PickFile("纠偏配置 / 位姿数据 (*.json)|*.json");if(p==null)return;try{var next=CorrectionCase.Read(File.ReadAllText(p));next.source="文件："+Path.GetFileName(p);correctionCase=next;correctionDemoControlsActive=false;RefreshCorrection();}catch(Exception ex){CorrectionNote("未载入，原数据保留："+ex.Message);}}
 void SaveCorrectionFile(){try{var p=PickFile("纠偏配置 (*.json)|*.json",true);if(p==null)return;File.WriteAllText(p,Json.Write(correctionCase),new UTF8Encoding(false));CorrectionNote("配置已保存："+p+"。已注明数据来源和是否为演示。");}catch(Exception ex){CorrectionNote("保存未完成："+ex.Message);}}
 int CorrectionSelected(){if(correctionResult==null)throw new Exception("先补齐数据并试算。");return Math.Max(0,correctionOutput.SelectedIndex);}
 void CopyCorrection(bool tool){try{int i=CorrectionSelected();if(tool&&!correctionResult.has_tool)throw new Exception("请先填写 TCP 相对法兰；不能把法兰值直接当 TCP 复制。");if(!tool&&correctionResult.flange.Count==0)throw new Exception("当前直接计算 TCP；没有工具相对法兰参数，不能生成法兰结果。");Clipboard.SetText(Json.Write(new[]{(tool?correctionResult.tool:correctionResult.flange)[i]}));CorrectionNote("已复制候选 "+(i+1)+" 的"+(tool?"TCP":"法兰")+" Pose[]（米，qw,qx,qy,qz）。");}catch(Exception ex){CorrectionNote(ex.Message);}}
 void ExportCorrectionResult(){try{CorrectionSelected();var p=PickFile("纠偏试算结果 (*.json)|*.json",true);if(p==null)return;File.WriteAllText(p,Json.Write(new{schema="mech-gzc-correction-result/v1",is_example=correctionCase.is_example,translation_unit="m",coordinate_frame="robot_base",mode=correctionCase.mode,input=correctionCase,result=correctionResult,verification="offline calculation only; not validated in Vision/Viz or on robot"}),new UTF8Encoding(false));CorrectionNote("试算结果已导出："+p);}catch(Exception ex){CorrectionNote(ex.Message);}}
 void WriteCorrectionPackage(string target){CorrectionSelected();if(Directory.Exists(target)&&Directory.EnumerateFileSystemEntries(target).Any())throw new Exception("输出目录已有文件，请选择一个新目录。");Directory.CreateDirectory(target);File.Copy(Path.Combine(home,"程序","gzc_correction.py"),Path.Combine(target,"gzc_correction.py"));File.WriteAllText(Path.Combine(target,"correction_inputs.json"),Json.Write(correctionCase),new UTF8Encoding(false));File.WriteAllText(Path.Combine(target,"接口与接线说明.txt"),CorrectionDeploymentText(),new UTF8Encoding(false));}
 void ExportCorrectionPackage(){try{CorrectionSelected();var folder=PickFolder("选择 Vision 接线包输出位置","");if(folder==null)return;string target=Path.Combine(folder,"GZC_纠偏接线包_"+DateTime.Now.ToString("yyyyMMdd_HHmmss")+"_"+Guid.NewGuid().ToString("N").Substring(0,6));WriteCorrectionPackage(target);CorrectionNote("已导出接线包："+target+"。脚本可供 Vision 调用，尚未生成或执行 Viz 运动步骤。");}catch(Exception ex){CorrectionNote(ex.Message);}}
 string CorrectionDeploymentText(){
  string kind=CorrectionRobotKind;bool tcp=correctionCase.robot_pose_type=="tcp";
  return "MECH-GZC · Viz 对接与纠偏接线包\r\n输入机器人位姿类型："+kind+"。Vision 工件位姿与机器人位姿分开。\r\n"+
  "全局位姿统一为机器人基坐标系，米，[x,y,z,qw,qx,qy,qz]。工具相对法兰是局部位姿。\r\n"+
  "tray 模式："+(tcp?"gzc_dual_tcp":"gzc_dual_correct")+"，7 个 Pose[] 输入依次为基准拍照"+kind+"、基准工件、基准空位、基准放置"+kind+"、本次拍照"+kind+"、本次工件、本次空位列表。1 个 Pose[] 输出：纠偏后"+kind+"。\r\n"+
  "固定模式："+(tcp?"gzc_fixed_tcp":"gzc_fixed_correct")+"，5 个 Pose[] 输入依次为基准拍照"+kind+"、基准工件、本次拍照"+kind+"、本次工件、基准放置"+kind+"列表。1 个 Pose[] 输出：纠偏后"+kind+"。\r\n"+
  "TCP 输入可直接计算，不需要先换算成法兰；拍照和放置必须使用同一工具坐标定义。\r\n"+
  "Viz 定点移动的工具位姿是 TCP。TCP 输出只接工具目标，不能接工件位姿入口。视觉放置若接收工件目标，需要使用真实工件目标及本次实测抓持关系；不能把纠偏 TCP 再当工件位姿换算。\r\n"+
  "gzc_target_workpieces：5 个 Pose[] 输入，基准拍照TCP、基准工件、基准空位、基准放置TCP、本次空位；输出工件目标。Viz 内的持有关系需与本次实际抓持一致，当前尚未完成这条运动链的现场验证。\r\n"+
  "只试算导出快照：选择 preview_snapshot_tcp 或 preview_snapshot_flange，0 输入、1 个 Pose[] 输出。TCP 转法兰需提供 tool_in_flange。没有该参数时不生成法兰。\r\n"+
  "当前 Viz 对接仅读取工程、模型和状态，不打开/修改原工程、不运行流程、不控制真实机器人或 PLC。场景跟随不代表纠偏运动可达或无碰撞。\r\n"+
  "历史 JSON 键名 *_flange 为旧格式兼容键；实际语义由 robot_pose_type 明确声明，不按键名或数值猜测。\r\n";
 }
 void PositionCorrectionCamera(){double y=correctionYaw*Math.PI/180,p=correctionPitch*Math.PI/180;var v=new Vector3D(Math.Cos(p)*Math.Cos(y),Math.Cos(p)*Math.Sin(y),Math.Sin(p));correctionCamera.Position=correctionCenter+v*Math.Max(.001,correctionDistance);correctionCamera.LookDirection=correctionCenter-correctionCamera.Position;UpdateCorrectionLabels();}
 void UpdateCorrectionLabels(){
  if(correctionLabels==null||correctionViewport.ActualWidth<1)return;correctionLabels.Children.Clear();var f=correctionCamera.LookDirection;f.Normalize();var r=Vector3D.CrossProduct(f,correctionCamera.UpDirection);r.Normalize();var u=Vector3D.CrossProduct(r,f);double width=correctionViewport.ActualWidth,height=correctionViewport.ActualHeight;var occupied=new List<Point>();
  foreach(var anchor in correctionLabelAnchors){var v=anchor.Item1-correctionCamera.Position;double z=Vector3D.DotProduct(v,f);if(z<=0)continue;double scale=width/(2*Math.Tan(correctionCamera.FieldOfView*Math.PI/360)*z);double x=Math.Max(4,Math.Min(width-110,width/2+Vector3D.DotProduct(v,r)*scale+8)),y=Math.Max(4,Math.Min(height-22,height/2-Vector3D.DotProduct(v,u)*scale-6));foreach(var previous in occupied)if(Math.Abs(previous.X-x)<105&&Math.Abs(previous.Y-y)<20)y=Math.Min(height-22,previous.Y+21);occupied.Add(new Point(x,y));var label=new TextBlock{Text=anchor.Item2,FontSize=11,Foreground=GzcTheme.Map("Foreground",Brushes.DarkSlateGray),Background=GzcTheme.Map("Background",new SolidColorBrush(Color.FromArgb(215,255,255,255))),Padding=new Thickness(3,1,3,1)};Canvas.SetLeft(label,x);Canvas.SetTop(label,y);correctionLabels.Children.Add(label);}
 }
 void CorrectionLine(Point3D a,Point3D b,Color color,double width){
  var direction=b-a;if(direction.Length<1e-10)return;var side=Vector3D.CrossProduct(direction,new Vector3D(0,0,1));if(side.Length<1e-9)side=Vector3D.CrossProduct(direction,new Vector3D(0,1,0));side.Normalize();side*=width;var other=Vector3D.CrossProduct(direction,side);other.Normalize();other*=width;
  var mesh=new MeshGeometry3D();foreach(var p in new[]{a+side+other,a-side+other,a-side-other,a+side-other,b+side+other,b-side+other,b-side-other,b+side-other})mesh.Positions.Add(p);
  int[] indices={0,1,2,0,2,3,4,6,5,4,7,6,0,4,5,0,5,1,1,5,6,1,6,2,2,6,7,2,7,3,3,7,4,3,4,0};foreach(int i in indices)mesh.TriangleIndices.Add(i);var material=new DiffuseMaterial(new SolidColorBrush(color));correctionModels.Children.Add(new GeometryModel3D(mesh,material){BackMaterial=material});
 }
 void CorrectionAxes(double[,] pose,double length,bool faded=false){var origin=new Point3D(pose[0,3],pose[1,3],pose[2,3]);Color[] colors=faded?new[]{Color.FromRgb(234,172,172),Color.FromRgb(166,215,182),Color.FromRgb(166,190,230)}:new[]{Colors.IndianRed,Colors.SeaGreen,Colors.RoyalBlue};for(int i=0;i<3;i++)CorrectionLine(origin,new Point3D(origin.X+pose[0,i]*length,origin.Y+pose[1,i]*length,origin.Z+pose[2,i]*length),colors[i],length*.018);}
 void DrawCorrection(bool fit){
  if(correctionModels==null)return;if(vizSceneVisual!=null)vizSceneVisual.Content=correctionGripView?null:vizSceneModels;if(vizSceneActive&&!correctionGripView){DrawVizCorrectionOverlays(fit);return;}correctionModels.Children.Clear();correctionLabelAnchors.Clear();if(correctionLabels!=null)correctionLabels.Children.Clear();correctionModels.Children.Add(new AmbientLight(Colors.White));
  try{var frames=new List<Tuple<double[,],bool,string>>();
   if(correctionGripView){frames.Add(Tuple.Create(CorrectionMath.Identity(),false,CorrectionRobotKind+" 坐标系"));if(correctionCase.reference_photo_flange!=null&&correctionCase.reference_object!=null)frames.Add(Tuple.Create(CorrectionMath.Mul(CorrectionMath.Inv(CorrectionMath.Matrix(correctionCase.reference_photo_flange)),CorrectionMath.Matrix(correctionCase.reference_object)),true,"基准工件"));if(correctionCase.current_photo_flange!=null&&correctionCase.current_object!=null)frames.Add(Tuple.Create(CorrectionMath.Mul(CorrectionMath.Inv(CorrectionMath.Matrix(correctionCase.current_photo_flange)),CorrectionMath.Matrix(correctionCase.current_object)),false,"本次工件"));correctionViewCaption.Text="夹爪局部查看 · 浅色为基准工件，实色为当前工件；XYZ = 红绿蓝";}
   else{int index=Math.Max(0,correctionOutput.SelectedIndex);if(correctionCase.reference_place_flange!=null)frames.Add(Tuple.Create(CorrectionMath.Matrix(correctionCase.reference_place_flange),true,"基准放置 "+CorrectionRobotKind));if(correctionResult!=null&&index<correctionResult.Motion.Count){frames.Add(Tuple.Create(CorrectionMath.Matrix(correctionResult.Motion[index]),false,"纠偏后 "+CorrectionRobotKind));frames.Add(Tuple.Create(CorrectionMath.Matrix(correctionResult.objects[index]),false,"目标工件"));if(correctionResult.has_tool&&correctionCase.robot_pose_type!="tcp")frames.Add(Tuple.Create(CorrectionMath.Matrix(correctionResult.tool[index]),true,"纠偏后 TCP"));}if(correctionCase.mode=="tray"&&index<correctionCase.current_slots.Count)frames.Add(Tuple.Create(CorrectionMath.Matrix(correctionCase.current_slots[index]),true,"本次空位"));correctionViewCaption.Text="候选 "+(index+1)+" · 浅色参考/空位，实色纠偏机器人/目标工件；XYZ = 红绿蓝";}
   if(frames.Count==0){correctionViewCaption.Text="载入数据后显示坐标示意。此视图不包含实物模型或碰撞检查。";return;}
   // Keep GPU geometry near the origin; this scales the drawing only, never the calculation.
   double originScale=Math.Max(1,frames.Max(v=>Math.Max(Math.Abs(v.Item1[0,3]),Math.Max(Math.Abs(v.Item1[1,3]),Math.Abs(v.Item1[2,3])))));
   double[] low=new double[3],high=new double[3],center=new double[3];for(int i=0;i<3;i++){int axis=i;low[i]=frames.Min(v=>v.Item1[axis,3]/originScale);high[i]=frames.Max(v=>v.Item1[axis,3]/originScale);center[i]=(low[i]+high[i])/2;}
   double span=Math.Max(.08/originScale,Enumerable.Range(0,3).Max(i=>high[i]-low[i]));var drawings=new List<double[,]>();
   foreach(var frame in frames){var model=(double[,])frame.Item1.Clone();for(int i=0;i<3;i++)model[i,3]=(model[i,3]/originScale-center[i])/span;drawings.Add(model);CorrectionAxes(model,.4,frame.Item2);correctionLabelAnchors.Add(Tuple.Create(new Point3D(model[0,3],model[1,3],model[2,3]),frame.Item3));}
   if(drawings.Count>1){var a=drawings[0];var b=drawings[1];CorrectionLine(new Point3D(a[0,3],a[1,3],a[2,3]),new Point3D(b[0,3],b[1,3],b[2,3]),Colors.Goldenrod,.0048);}
   if(fit){correctionCenter=new Point3D(0,0,0);correctionDistance=4;}PositionCorrectionCamera();
  }catch(Exception ex){correctionViewCaption.Text="视图数据待补齐："+ex.Message;}
 }
}
}
