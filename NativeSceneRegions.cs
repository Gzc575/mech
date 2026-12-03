using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;

namespace MechMindExportTool {
// Independent views: selection never changes the STL vertices or object pose.
public class GzcRegionView : Grid {
 public Viewport3D View=new Viewport3D();
 public PerspectiveCamera Camera=new PerspectiveCamera{FieldOfView=45,NearPlaneDistance=.0001,FarPlaneDistance=1000};
 public Dictionary<string,object> CloudRegion;
 public Dictionary<string,object> ModelRegion;
 public int SelectedCount;
 public event Action Changed;
 readonly Canvas overlay=new Canvas{IsHitTestVisible=false};
 readonly Rectangle rectangle=new Rectangle{Stroke=Brushes.Yellow,StrokeThickness=2,Fill=new SolidColorBrush(Color.FromArgb(25,255,225,50)),Visibility=Visibility.Collapsed};
 readonly Model3DGroup group=new Model3DGroup();
 readonly GeometryModel3D highlight=new GeometryModel3D();
 readonly MeshGeometry3D geometry;
 readonly double[] points;
 readonly bool isCloud;
 public bool SelectionMode;public GzcOrbitController Orbit;MouseButton dragButton;Point start,last;bool dragging,selecting;Point3D center;double distance,yaw=-90,pitch=-60;

 public GzcRegionView(MeshGeometry3D mesh,Material material,double[] sourcePoints){
  geometry=mesh;points=sourcePoints;isCloud=points!=null;Background=GzcTheme.Map("Background",new SolidColorBrush(Color.FromRgb(23,37,53)));ClipToBounds=true;
  View.Camera=Camera;group.Children.Add(new AmbientLight(Color.FromRgb(150,150,150)));group.Children.Add(new DirectionalLight(Colors.White,new Vector3D(-1,-2,-3)));
  group.Children.Add(new GeometryModel3D(mesh,material){BackMaterial=material});var selected=new MaterialGroup();selected.Children.Add(new DiffuseMaterial(Brushes.Black));selected.Children.Add(new EmissiveMaterial(Brushes.Gold));highlight.Material=highlight.BackMaterial=selected;group.Children.Add(highlight);
  View.Children.Add(new ModelVisual3D{Content=group});Children.Add(View);overlay.Children.Add(rectangle);Children.Add(overlay);
  Orbit=new GzcOrbitController(Camera);MouseDown+=Down;MouseMove+=Move;MouseUp+=Up;LostMouseCapture+=(s,e)=>{dragging=false;rectangle.Visibility=Visibility.Collapsed;};MouseWheel+=(s,e)=>{if(GzcOrbitController.ControlHit(e.OriginalSource as DependencyObject,this))return;Orbit.Zoom(e.Delta);Sync();e.Handled=true;};GzcViewNavigation.Add(this,Orbit,Sync,Fit);
  if(!isCloud){yaw=-55;pitch=25;}Fit();
 }
 public void Fit(){var bounds=geometry.Bounds;if(bounds.IsEmpty)return;center=new Point3D(bounds.X+bounds.SizeX/2,bounds.Y+bounds.SizeY/2,bounds.Z+bounds.SizeZ/2);distance=GzcOrbitController.FitDistance(bounds,RenderSize,Camera.FieldOfView);PositionCamera();}
 void PositionCamera(){Orbit.SyncLegacy(yaw,pitch,center,distance);}
 void Sync(){center=Orbit.Center;distance=Orbit.Distance;}
 void Basis(out Vector3D f,out Vector3D r,out Vector3D u){f=Camera.LookDirection;f.Normalize();r=Vector3D.CrossProduct(f,Camera.UpDirection);r.Normalize();u=Vector3D.CrossProduct(r,f);}
 Point Project(Point3D point,out double depth){Vector3D f,r,u;Basis(out f,out r,out u);var d=point-Camera.Position;depth=Vector3D.DotProduct(d,f);if(depth<=.00001)return new Point(double.NaN,double.NaN);double scale=ActualWidth/(2*Math.Tan(Camera.FieldOfView*Math.PI/360));return new Point(ActualWidth/2+Vector3D.DotProduct(d,r)*scale/depth,ActualHeight/2-Vector3D.DotProduct(d,u)*scale/depth);}
 void Down(object s,MouseButtonEventArgs e){if(e.Handled||GzcOrbitController.ControlHit(e.OriginalSource as DependencyObject,this)||dragging)return;if(e.ChangedButton!=MouseButton.Left&&e.ChangedButton!=MouseButton.Right&&e.ChangedButton!=MouseButton.Middle)return;start=last=e.GetPosition(this);dragButton=e.ChangedButton;dragging=true;selecting=SelectionMode&&dragButton==MouseButton.Left&&(Keyboard.Modifiers&ModifierKeys.Alt)==0;CaptureMouse();if(selecting){rectangle.Visibility=Visibility.Visible;rectangle.Width=rectangle.Height=0;Canvas.SetLeft(rectangle,start.X);Canvas.SetTop(rectangle,start.Y);}e.Handled=true;}
 void Move(object s,MouseEventArgs e){if(!dragging)return;var p=e.GetPosition(this);if(selecting){var rect=new Rect(start,p);Canvas.SetLeft(rectangle,rect.X);Canvas.SetTop(rectangle,rect.Y);rectangle.Width=rect.Width;rectangle.Height=rect.Height;}else{if(dragButton==MouseButton.Left)Orbit.Orbit(last,p,RenderSize);else Orbit.Pan(p.X-last.X,p.Y-last.Y,RenderSize);Sync();}last=p;e.Handled=true;}
 void Up(object s,MouseButtonEventArgs e){if(!dragging||e.ChangedButton!=dragButton)return;dragging=false;ReleaseMouseCapture();if(!selecting)return;var rect=Rect.Intersect(new Rect(start,e.GetPosition(this)),new Rect(0,0,ActualWidth,ActualHeight));rectangle.Visibility=Visibility.Collapsed;if(rect.IsEmpty||rect.Width<5||rect.Height<5)return;try{SelectRectangle(rect);}catch(Exception){ClearSelection();}e.Handled=true;}
 public void ClearSelection(){CloudRegion=null;ModelRegion=null;SelectedCount=0;highlight.Geometry=null;if(Changed!=null)Changed();}
 public void SelectRectangle(Rect rect){
  if(isCloud){Vector3D f,r,u;Basis(out f,out r,out u);double scale=ActualWidth/(2*Math.Tan(Camera.FieldOfView*Math.PI/360));var ids=new List<int>();for(int i=0;i<points.Length;i+=3){double depth;var p=Project(new Point3D(points[i],points[i+1],points[i+2]),out depth);if(!double.IsNaN(p.X)&&rect.Contains(p))ids.Add(i);}
   SelectedCount=ids.Count;CloudRegion=new Dictionary<string,object>{{"origin",new[]{Camera.Position.X,Camera.Position.Y,Camera.Position.Z}},{"forward",new[]{f.X,f.Y,f.Z}},{"right",new[]{r.X,r.Y,r.Z}},{"up",new[]{u.X,u.Y,u.Z}},{"slopes",new[]{(rect.Left-ActualWidth/2)/scale,(ActualHeight/2-rect.Bottom)/scale,(rect.Right-ActualWidth/2)/scale,(ActualHeight/2-rect.Top)/scale}}};
   var selected=new MeshGeometry3D();double radius=distance*.0014;int count=Math.Min(ids.Count,14000);for(int j=0;j<count;j++){int i=ids[(int)((long)j*ids.Count/count)];var p=new Point3D(points[i],points[i+1],points[i+2])-f*(radius*3);int n=selected.Positions.Count;selected.Positions.Add(p-r*radius-u*radius);selected.Positions.Add(p+r*radius-u*radius);selected.Positions.Add(p+r*radius+u*radius);selected.Positions.Add(p-r*radius+u*radius);foreach(int k in new[]{0,1,2,0,2,3})selected.TriangleIndices.Add(n+k);}selected.Freeze();highlight.Geometry=selected;
  }else{
   // A small depth buffer selects frontmost visible triangles, including their
   // edges. Hidden rear faces are not silently added to a selected surface.
   int width=Math.Max(1,(int)Math.Ceiling(ActualWidth/2)),height=Math.Max(1,(int)Math.Ceiling(ActualHeight/2));var buffer=Enumerable.Repeat(double.MaxValue,width*height).ToArray();var face=Enumerable.Repeat(-1,width*height).ToArray();
   var screen=new Point[geometry.Positions.Count];var depths=new double[screen.Length];for(int j=0;j<screen.Length;j++)screen[j]=Project(geometry.Positions[j],out depths[j]);
   for(int t=0;t<geometry.TriangleIndices.Count;t+=3){int ia=geometry.TriangleIndices[t],ib=geometry.TriangleIndices[t+1],ic=geometry.TriangleIndices[t+2];var a=screen[ia];var b=screen[ib];var c=screen[ic];if(double.IsNaN(a.X)||double.IsNaN(b.X)||double.IsNaN(c.X))continue;double area=(b.Y-c.Y)*(a.X-c.X)+(c.X-b.X)*(a.Y-c.Y);if(Math.Abs(area)<.00001)continue;
    int x0=Math.Max(0,(int)Math.Floor(Math.Max(rect.Left,Math.Min(a.X,Math.Min(b.X,c.X)))/2)),x1=Math.Min(width-1,(int)Math.Ceiling(Math.Min(rect.Right,Math.Max(a.X,Math.Max(b.X,c.X)))/2));int y0=Math.Max(0,(int)Math.Floor(Math.Max(rect.Top,Math.Min(a.Y,Math.Min(b.Y,c.Y)))/2)),y1=Math.Min(height-1,(int)Math.Ceiling(Math.Min(rect.Bottom,Math.Max(a.Y,Math.Max(b.Y,c.Y)))/2));
    for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++){double px=x*2+1,py=y*2+1;if(!rect.Contains(new Point(px,py)))continue;double w0=((b.Y-c.Y)*(px-c.X)+(c.X-b.X)*(py-c.Y))/area,w1=((c.Y-a.Y)*(px-c.X)+(a.X-c.X)*(py-c.Y))/area,w2=1-w0-w1;if(Math.Min(w0,Math.Min(w1,w2))<-.000001)continue;double depth=1/(w0/depths[ia]+w1/depths[ib]+w2/depths[ic]);int index=y*width+x;if(depth<buffer[index]){buffer[index]=depth;face[index]=t;}}
   }
   var chosen=new HashSet<int>(face.Where(t=>t>=0));SelectedCount=chosen.Count;var selected=new MeshGeometry3D{Positions=geometry.Positions.Clone()};var indices=new List<int>();foreach(int t in chosen.OrderBy(t=>t))for(int j=0;j<3;j++)indices.Add(geometry.TriangleIndices[t+j]);foreach(int index in indices)selected.TriangleIndices.Add(index);selected.Freeze();highlight.Geometry=selected;
   ModelRegion=new Dictionary<string,object>{{"vertices",geometry.Positions.SelectMany(p=>new[]{p.X,p.Y,p.Z}).ToArray()},{"triangles",indices.ToArray()},{"coordinate_frame","original_stl"},{"unit","m"}};
  }if(Changed!=null)Changed();
 }
}
public partial class Tool {
 Dictionary<string,object> sceneCloudRegion,sceneModelRegion;TextBlock scenePoseStateBadge;Button sceneConfirmButton;
 void SceneClearRegions(){sceneCloudRegion=sceneModelRegion=null;}
 Window SceneCreateRegionWindow(){
  RequireScenePreview();if(sceneCad==null||sceneDots==null)throw new Exception("请先载入 STL 与点云。");
  var root=new Grid{Margin=new Thickness(14)};root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});root.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
  root.Children.Add(SLText("左边框选点云目标，右边框选对应的模型区域。左键旋转 · 右键 / 中键平移 · 滚轮缩放；开启“框选区域”后左键选择。选中区域为金色。",true));
  var views=new Grid{Margin=new Thickness(0,7,0,8)};views.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star),MinWidth=180});views.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(8)});views.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star),MinWidth=180});Grid.SetRow(views,1);root.Children.Add(views);
  var cloudView=new GzcRegionView((MeshGeometry3D)sceneDots.Geometry,SceneColoredCloudMaterial(),scenePreviewPoints){Name="CloudSelectionView"};var modelView=new GzcRegionView((MeshGeometry3D)sceneCad.Geometry,SceneCadMaterial(),null){Name="ModelSelectionView"};
  var status=SLText("分别选择两边的目标区域，不需要逐个对应点。");Action refresh=()=>{status.Text="点云：约 "+cloudView.SelectedCount.ToString("N0")+" 个预览点；STL："+modelView.SelectedCount.ToString("N0")+" 个可见三角面。匹配时使用选区内完整点云。";};cloudView.Changed+=refresh;modelView.Changed+=refresh;
  Action<string,GzcRegionView,int> add=(caption,view,column)=>{var panel=new DockPanel();var tools=new WrapPanel();DockPanel.SetDock(tools,Dock.Top);tools.Children.Add(SLText(caption,true));tools.Children.Add(SLButton("适应",view.Fit));var select=new CheckBox{Content="框选区域",Margin=new Thickness(8,8,12,5)};select.Click+=(s,e)=>{view.SelectionMode=select.IsChecked==true;view.Cursor=view.SelectionMode?Cursors.Cross:Cursors.Arrow;};tools.Children.Add(select);tools.Children.Add(SLButton("清除选择",view.ClearSelection));panel.Children.Add(tools);panel.Children.Add(view);Grid.SetColumn(panel,column);views.Children.Add(panel);};add("1  点云区域",cloudView,0);add("2  STL 区域",modelView,2);var splitter=new GridSplitter{Width=6,HorizontalAlignment=HorizontalAlignment.Stretch,ResizeDirection=GridResizeDirection.Columns,ResizeBehavior=GridResizeBehavior.PreviousAndNext};Grid.SetColumn(splitter,1);views.Children.Add(splitter);
  var footer=new StackPanel();Grid.SetRow(footer,2);root.Children.Add(footer);footer.Children.Add(status);footer.Children.Add(SLText("选区尽量包括边缘或侧面。只有一块无特征平面时，方向和面内位置可能不唯一，软件会列出候选供你查看。"));var actions=new WrapPanel();footer.Children.Add(actions);Window dialog=null;
  Action accept=()=>{if(cloudView.SelectedCount<20||modelView.SelectedCount<1)throw new Exception("请先在左侧选中目标点云，并在右侧选中 STL 区域。");sceneCloudRegion=cloudView.CloudRegion;sceneModelRegion=modelView.ModelRegion;sceneRoi=null;sceneModelPairs.Clear();sceneCloudPairs.Clear();sceneHasInitial=false;SceneInvalidate();sceneRoiLabel.Text="已选择点云和 STL 两侧区域";SaveSceneCurrent();SaveSceneLibrary(false);};
  actions.Children.Add(SLButton("匹配所选区域",()=>{try{accept();dialog.Close();SceneRegister();}catch(Exception ex){status.Text=ex.Message;}},true));actions.Children.Add(SLButton("只保存选区",()=>{try{accept();dialog.Close();SLNote("选区已保存，可点击“匹配当前点云”计算。");}catch(Exception ex){status.Text=ex.Message;}}));actions.Children.Add(SLButton("取消",()=>dialog.Close()));
  dialog=new Window{Title="框选点云与 STL 区域",Owner=window,Content=root,Width=1280,Height=820,MinWidth=780,MinHeight=480,ResizeMode=ResizeMode.CanResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=GzcTheme.Map("Background",new SolidColorBrush(Color.FromRgb(244,247,251))),FontFamily=window.FontFamily};dialog.Resources.MergedDictionaries.Add(window.Resources);return dialog;
 }
 void SceneSelectRegions(){SceneOpenCropEditor();}
}
}
