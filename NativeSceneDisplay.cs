using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace MechMindExportTool {
public partial class Tool {
 double scenePointSize=1;
 string sceneCloudColorMode="layers";
 int sceneDisplayLimit=20000,sceneDisplayRevision;
 Button sceneDensityButton;
 TextBlock scenePointSizeLabel;
 System.Windows.Threading.DispatcherTimer sceneDisplayTimer;
 MeshGeometry3D sceneCloudDetailMesh,sceneCloudMotionMesh;bool sceneCloudInMotion;
 System.Windows.Threading.DispatcherTimer sceneMotionTimer;
 void SceneMotionDetail(bool moving){
  SceneMeshMotion(moving);bool finished=sceneCloudInMotion&&!moving;sceneCloudInMotion=moving;
  if(sceneDots!=null&&sceneCloudDetailMesh!=null)sceneDots.Geometry=moving&&sceneCloudMotionMesh!=null?sceneCloudMotionMesh:sceneCloudDetailMesh;
  if(finished)SceneRefreshCloudOutline();
 }
 void SceneZoomDetail(){SceneMotionDetail(true);if(sceneMotionTimer==null){sceneMotionTimer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(180)};sceneMotionTimer.Tick+=(s,e)=>{sceneMotionTimer.Stop();if(!sceneDragging)SceneMotionDetail(false);};}sceneMotionTimer.Stop();sceneMotionTimer.Start();}

 void SceneDisplayTools(Panel tools){
  var colors=new ComboBox{MinWidth=112,Margin=new Thickness(4,5,7,5),
   ToolTip="高度按当前坐标系的 Z 值，距离按点到当前坐标原点的直线距离。"};
  foreach(var item in new[]{new[]{"height","高度渐变"},new[]{"layers","高度分层"},new[]{"distance","距离渐变"},new[]{"white","纯白"}}){
   var option=new ComboBoxItem{Tag=item[0],Content=item[1]};
   colors.Items.Add(option);
   if(item[0]==sceneCloudColorMode)colors.SelectedItem=option;
  }
  colors.SelectionChanged+=(s,e)=>{
   var option=colors.SelectedItem as ComboBoxItem;
   if(option==null)return;
   sceneCloudColorMode=Convert.ToString(option.Tag);SceneSaveViewOptions();SceneRebuildCloud();
  };
  tools.Children.Add(colors);
  scenePointSizeLabel=SLText("点大小 1");scenePointSizeLabel.Margin=new Thickness(8,7,3,5);tools.Children.Add(scenePointSizeLabel);
  var size=new Slider{Minimum=1,Maximum=6,Value=scenePointSize,TickFrequency=1,IsSnapToTickEnabled=true,Width=78,Margin=new Thickness(4,8,8,4),ToolTip="调整点云显示粗细，不改变原始点云或定位精度"};
  size.ValueChanged+=(s,e)=>{scenePointSize=size.Value;scenePointSizeLabel.Text="点大小 "+size.Value.ToString("0");};
  size.AddHandler(Thumb.DragCompletedEvent,new DragCompletedEventHandler((s,e)=>SceneRebuildCloud()));
  size.PreviewMouseLeftButtonUp+=(s,e)=>SceneRebuildCloud();size.KeyUp+=(s,e)=>SceneRebuildCloud();tools.Children.Add(size);
  sceneDensityButton=SLButton("最多 2 万点",()=>{sceneDisplayLimit=sceneDisplayLimit==20000?50000:sceneDisplayLimit==50000?80000:20000;sceneDensityButton.Content="最多 "+(sceneDisplayLimit/10000)+" 万点";SceneRebuildCloud();});
  sceneDensityButton.ToolTip="点击切换 2 万 / 5 万 / 8 万个预览点。只调整显示，定位始终使用原始点云。";tools.Children.Add(sceneDensityButton);
 }
 const double SceneCloudColorEnd=.92;
 static readonly Material SceneCloudGradient=BuildSceneCloudGradient();
 static Material SceneCloudMaterial(){return CropPointMaterial(Colors.White);}
 Material SceneColoredCloudMaterial(){return sceneCloudColorMode=="white"?SceneCloudMaterial():SceneCloudGradient;}
 static Material BuildSceneCloudGradient(){
  var brush=new LinearGradientBrush{StartPoint=new Point(0,.5),EndPoint=new Point(1,.5),ColorInterpolationMode=ColorInterpolationMode.SRgbLinearInterpolation};
  var colors=new[]{Color.FromRgb(66,57,194),Color.FromRgb(45,130,231),Color.FromRgb(31,193,206),Color.FromRgb(78,201,116),Color.FromRgb(241,205,49),Color.FromRgb(239,114,40),Color.FromRgb(211,50,93)};
  for(int i=0;i<colors.Length;i++)brush.GradientStops.Add(new GradientStop(colors[i],i/(double)(colors.Length-1)*SceneCloudColorEnd));
  brush.GradientStops.Add(new GradientStop(Colors.White,.98));
  brush.GradientStops.Add(new GradientStop(Colors.White,1));
  var material=new MaterialGroup();
  material.Children.Add(new DiffuseMaterial(Brushes.Black));
  material.Children.Add(new EmissiveMaterial(brush));material.Freeze();
  return material;
 }

 double ScenePointRadius(double[] points){return ScenePointRadiusAtScale(points,.0011*scenePointSize);}
 double SceneCloudDotRadius(double[] points){return ScenePointRadiusAtScale(points,.00075*scenePointSize);}
 static double ScenePointRadiusAtScale(double[] points,double scale){
  if(points.Length==0)return .001;
  double loX=double.MaxValue,loY=loX,loZ=loX,hiX=double.MinValue,hiY=hiX,hiZ=hiX;
  for(int i=0;i<points.Length;i+=3){loX=Math.Min(loX,points[i]);hiX=Math.Max(hiX,points[i]);loY=Math.Min(loY,points[i+1]);hiY=Math.Max(hiY,points[i+1]);loZ=Math.Min(loZ,points[i+2]);hiZ=Math.Max(hiZ,points[i+2]);}
  double diagonal=new Vector3D(hiX-loX,hiY-loY,hiZ-loZ).Length;
  return Math.Max(.000002,diagonal*scale);
 }
 // Round markers are display geometry. Registration retains every measured point.
 static readonly double CloudGoldenRatio=(1+Math.Sqrt(5))/2;
 static readonly Vector3D[] CloudMarkerVertices={
  new Vector3D(-1,CloudGoldenRatio,0),new Vector3D(1,CloudGoldenRatio,0),
  new Vector3D(-1,-CloudGoldenRatio,0),new Vector3D(1,-CloudGoldenRatio,0),
  new Vector3D(0,-1,CloudGoldenRatio),new Vector3D(0,1,CloudGoldenRatio),
  new Vector3D(0,-1,-CloudGoldenRatio),new Vector3D(0,1,-CloudGoldenRatio),
  new Vector3D(CloudGoldenRatio,0,-1),new Vector3D(CloudGoldenRatio,0,1),
  new Vector3D(-CloudGoldenRatio,0,-1),new Vector3D(-CloudGoldenRatio,0,1)
 };
 static readonly int[] CloudMarkerFaces={
  0,11,5, 0,5,1, 0,1,7, 0,7,10, 0,10,11, 1,5,9, 5,11,4, 11,10,2, 10,7,6, 7,1,8,
  3,9,4, 3,4,2, 3,2,6, 3,6,8, 3,8,9, 4,9,5, 2,4,11, 6,2,10, 8,6,7, 9,8,1
 };
 struct CloudCell:IEquatable<CloudCell>{
  public long X,Y,Z;
  public CloudCell(long x,long y,long z){X=x;Y=y;Z=z;}
  public bool Equals(CloudCell other){return X==other.X&&Y==other.Y&&Z==other.Z;}
  public override bool Equals(object other){return other is CloudCell&&Equals((CloudCell)other);}
  public override int GetHashCode(){unchecked{return X.GetHashCode()*73856093^Y.GetHashCode()*19349663^Z.GetHashCode()*83492791;}}
 }
 public sealed class CloudOutlineView {
  public readonly Point3D Eye;
  public readonly Vector3D Look,Up;
  public CloudOutlineView(Point3D eye,Vector3D look,Vector3D up){Eye=eye;Look=look;Up=up;}
  public bool Same(CloudOutlineView other){
   return other!=null&&(Eye-other.Eye).LengthSquared<1e-12&&(Look-other.Look).LengthSquared<1e-12&&(Up-other.Up).LengthSquared<1e-12;
  }
 }
 CloudOutlineView sceneDisplayedOutlineView;
 CloudOutlineView CurrentCloudOutlineView(){
  return sceneCamera==null?null:new CloudOutlineView(sceneCamera.Position,sceneCamera.LookDirection,sceneCamera.UpDirection);
 }
 void SceneRefreshCloudOutline(){
  var view=CurrentCloudOutlineView();
  if(sceneDots!=null&&scenePreviewPoints.Length>0&&sceneCloudColorMode!="white"&&view!=null&&!view.Same(sceneDisplayedOutlineView))SceneRebuildCloud();
 }

 public static MeshGeometry3D SceneRoundCloudMesh(double[] points,double radius,int limit,string mode,CloudOutlineView view=null){
  int samples=points.Length/3,count=Math.Min(samples,Math.Max(0,limit));
  var mesh=new MeshGeometry3D{Positions=new Point3DCollection(count*12),TriangleIndices=new Int32Collection(count*60),TextureCoordinates=new PointCollection(count*12)};
  if(count==0){mesh.Freeze();return mesh;}
  var measure=SceneCloudColorMeasure(points,mode);
  // Ignore isolated height outliers when assigning color bands.
  double low=Double.MaxValue,high=Double.MinValue;
  if(mode=="layers"){
   var sample=new double[Math.Min(samples,4096)];
   for(int i=0;i<sample.Length;i++)sample[i]=measure((int)((long)i*samples/sample.Length)*3);
   Array.Sort(sample);
   low=sample[(sample.Length-1)*2/100];high=sample[(sample.Length-1)*98/100];
   if(high-low<1e-9){low=sample[0];high=sample[sample.Length-1];}
  }else{
   for(int i=0;i<samples;i++){double value=measure(i*3);low=Math.Min(low,value);high=Math.Max(high,value);}
  }
  double gap=radius*2.55,gapSquared=gap*gap;
  var occupied=new Dictionary<CloudCell,Point3D>();
  var kept=new List<int>(count);
  var offsets=new Vector3D[CloudMarkerVertices.Length];
  for(int i=0;i<offsets.Length;i++)offsets[i]=CloudMarkerVertices[i]*(radius/CloudMarkerVertices[i].Length);
  for(int i=0;i<count;i++){
   int offset=(int)((long)i*samples/count)*3;
   var dot=new Point3D(points[offset],points[offset+1],points[offset+2]);
   var cell=new CloudCell((long)Math.Floor(dot.X/gap),(long)Math.Floor(dot.Y/gap),(long)Math.Floor(dot.Z/gap));
   if(occupied.ContainsKey(cell)||SceneCloudPointTooClose(occupied,cell,dot,gapSquared))continue;
   occupied.Add(cell,dot);
   kept.Add(offset);
  }
  bool[] outline=view==null||mode=="white"?null:SceneCloudOutline(points,kept,radius,view);
  for(int i=0;i<kept.Count;i++){
   int offset=kept[i];
   var dot=new Point3D(points[offset],points[offset+1],points[offset+2]);
   var uv=new Point(outline!=null&&outline[i]?1:SceneCloudColorRatio(measure(offset),low,high,mode)*SceneCloudColorEnd,.5);
   int index=mesh.Positions.Count;
   foreach(var marker in offsets){mesh.Positions.Add(dot+marker);mesh.TextureCoordinates.Add(uv);}
   foreach(int face in CloudMarkerFaces)mesh.TriangleIndices.Add(index+face);
  }
  mesh.Freeze();return mesh;
 }
 static bool[] SceneCloudOutline(double[] points,List<int> kept,double radius,CloudOutlineView view){
  var result=new bool[kept.Count];
  var forward=view.Look;
  var right=Vector3D.CrossProduct(forward,view.Up);
  if(kept.Count<16||forward.LengthSquared<1e-12||right.LengthSquared<1e-12)return result;
  double viewDistance=forward.Length;
  forward.Normalize();right.Normalize();
  var up=Vector3D.CrossProduct(right,forward);
  var projected=new Point[kept.Count];
  var visible=new bool[kept.Count];
  double left=Double.MaxValue,top=Double.MaxValue,rightmost=Double.MinValue,bottom=Double.MinValue;
  int count=0;
  for(int i=0;i<kept.Count;i++){
   int offset=kept[i];
   Vector3D delta=new Point3D(points[offset],points[offset+1],points[offset+2])-view.Eye;
   double z=Vector3D.DotProduct(delta,forward);
   if(z<=1e-6)continue;
   double x=Vector3D.DotProduct(delta,right)*viewDistance/z,y=Vector3D.DotProduct(delta,up)*viewDistance/z;
   projected[i]=new Point(x,y);visible[i]=true;count++;
   left=Math.Min(left,x);rightmost=Math.Max(rightmost,x);top=Math.Min(top,y);bottom=Math.Max(bottom,y);
  }
  if(count<16)return result;
  // Group neighboring projections so gaps between fine dots do not become false contours.
  double cellSize=Math.Max(radius*8,Math.Sqrt((rightmost-left)*(bottom-top)/count)*1.55);
  cellSize=Math.Max(cellSize,Math.Max(rightmost-left,bottom-top)/180);
  var cells=new CloudCell[projected.Length];
  var occupied=new HashSet<CloudCell>();
  for(int i=0;i<projected.Length;i++){
   if(!visible[i])continue;
   var p=projected[i];
   var cell=new CloudCell((long)Math.Floor((p.X-left)/cellSize),(long)Math.Floor((p.Y-top)/cellSize),0);
   cells[i]=cell;occupied.Add(cell);
  }
  var contour=new HashSet<CloudCell>();
  foreach(var cell in occupied){
   if(CloudOutlineSide(occupied,cell,1,0)||CloudOutlineSide(occupied,cell,-1,0)||
      CloudOutlineSide(occupied,cell,0,1)||CloudOutlineSide(occupied,cell,0,-1))contour.Add(cell);
  }
  for(int i=0;i<cells.Length;i++)result[i]=visible[i]&&contour.Contains(cells[i]);
  return result;
 }
 static bool CloudOutlineSide(HashSet<CloudCell> occupied,CloudCell cell,int dx,int dy){
  if(!occupied.Contains(new CloudCell(cell.X-dx,cell.Y-dy,0)))return false;
  for(int distance=1;distance<=2;distance++)for(int flank=-1;flank<=1;flank++)
   if(occupied.Contains(new CloudCell(cell.X+distance*dx+flank*dy,cell.Y+distance*dy+flank*dx,0)))return false;
  return true;
 }

 static bool SceneCloudPointTooClose(Dictionary<CloudCell,Point3D> cells,CloudCell cell,Point3D point,double gapSquared){
  Point3D other;
  for(int x=-1;x<=1;x++)for(int y=-1;y<=1;y++)for(int z=-1;z<=1;z++)
   if(cells.TryGetValue(new CloudCell(cell.X+x,cell.Y+y,cell.Z+z),out other)&&(point-other).LengthSquared<gapSquared)return true;
  return false;
 }
 static Func<int,double> SceneCloudColorMeasure(double[] points,string mode){
  if(mode=="distance")return i=>Math.Sqrt(points[i]*points[i]+points[i+1]*points[i+1]+points[i+2]*points[i+2]);
  return i=>points[i+2];
 }
 static double SceneCloudColorRatio(double value,double low,double high,string mode){
  double ratio=high-low>1e-12?Math.Max(0,Math.Min(1,(value-low)/(high-low))):.5;
  return mode=="layers"?Math.Min(6,Math.Floor(ratio*7))/6:ratio;
 }

 void SceneRebuildCloud(){
  if(sceneDisplayTimer==null){sceneDisplayTimer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(120)};sceneDisplayTimer.Tick+=(s,e)=>{sceneDisplayTimer.Stop();SceneRebuildCloudNow();};}
  sceneDisplayTimer.Stop();sceneDisplayTimer.Start();
 }
 async void SceneRebuildCloudNow(){
  if(sceneDots==null||scenePreviewPoints.Length==0)return;
  int revision=++sceneDisplayRevision,limit=sceneDisplayLimit;var points=scenePreviewPoints;var model=sceneDots;double radius=SceneCloudDotRadius(points);string mode=sceneCloudColorMode;var view=CurrentCloudOutlineView();
  try{var meshes=await Task.Run(()=>Tuple.Create(SceneRoundCloudMesh(points,radius,limit,mode,view),SceneRoundCloudMesh(points,radius,Math.Min(limit,3000),mode)));if(revision!=sceneDisplayRevision||model!=sceneDots||points!=scenePreviewPoints||mode!=sceneCloudColorMode)return;sceneCloudDetailMesh=meshes.Item1;sceneCloudMotionMesh=meshes.Item2;sceneDisplayedOutlineView=view;SceneMotionDetail(sceneCloudInMotion);SceneVisibility();}
  catch(Exception ex){SLNote("点云显示调整未完成："+ex.Message);}
 }
}
}
