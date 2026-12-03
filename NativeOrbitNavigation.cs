using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace MechMindExportTool {
// View-only quaternion trackball. No model, calibration or robot data is changed.
public sealed class GzcOrbitController {
 public readonly PerspectiveCamera Camera;public Point3D Center;public double Distance=3;public Quaternion Orientation=Quaternion.Identity;
 public event Action Changed;public string Face="自由";bool initialized;double lastYaw,lastPitch;
 public GzcOrbitController(PerspectiveCamera camera){Camera=camera;}
 public static double FitDistance(Rect3D bounds,Size viewport,double fov){double aspect=viewport.Height>1?Math.Max(.1,viewport.Width/viewport.Height):1.5;double h=fov*Math.PI/180,v=2*Math.Atan(Math.Tan(h/2)/aspect);double radius=new Vector3D(bounds.SizeX,bounds.SizeY,bounds.SizeZ).Length/2;return Math.Max(.00001,radius/Math.Sin(Math.Min(h,v)/2)*1.12);}
 public void SyncLegacy(double yaw,double pitch,Point3D center,double distance){Center=center;Distance=Math.Max(1e-7,distance);if(!initialized||yaw!=lastYaw||pitch!=lastPitch){double a=yaw*Math.PI/180,b=pitch*Math.PI/180;SetBasis(new Vector3D(Math.Cos(b)*Math.Cos(a),Math.Cos(b)*Math.Sin(a),Math.Sin(b)),new Vector3D(0,0,1));lastYaw=yaw;lastPitch=pitch;initialized=true;}Apply(false);}
 public static Vector3D Rotated(Quaternion q,Vector3D v){var u=new Vector3D(q.X,q.Y,q.Z);return v+2*Vector3D.CrossProduct(u,Vector3D.CrossProduct(u,v)+q.W*v);}
 public Vector3D Right{get{return Rotated(Orientation,new Vector3D(1,0,0));}}public Vector3D Up{get{return Rotated(Orientation,new Vector3D(0,1,0));}}public Vector3D Back{get{return Rotated(Orientation,new Vector3D(0,0,1));}}
 void SetBasis(Vector3D back,Vector3D up){back.Normalize();up-=back*Vector3D.DotProduct(back,up);if(up.LengthSquared<1e-12){up=Math.Abs(back.Y)<.8?new Vector3D(0,1,0):new Vector3D(1,0,0);up-=back*Vector3D.DotProduct(back,up);}up.Normalize();var right=Vector3D.CrossProduct(up,back);right.Normalize();up=Vector3D.CrossProduct(back,right);var matrix=new double[,]{{right.X,up.X,back.X,0},{right.Y,up.Y,back.Y,0},{right.Z,up.Z,back.Z,0},{0,0,0,1}};var p=CorrectionMath.Pose(matrix);Orientation=new Quaternion(p[4],p[5],p[6],p[3]);}
 public void SetFace(string face){Vector3D back,up=new Vector3D(0,0,1);switch(face){case "front":back=new Vector3D(0,-1,0);Face="前 −Y";break;case "back":back=new Vector3D(0,1,0);Face="后 +Y";break;case "left":back=new Vector3D(-1,0,0);Face="左 −X";break;case "right":back=new Vector3D(1,0,0);Face="右 +X";break;case "top":back=new Vector3D(0,0,1);up=new Vector3D(0,1,0);Face="上 +Z";break;case "bottom":back=new Vector3D(0,0,-1);up=new Vector3D(0,-1,0);Face="下 −Z";break;default:back=new Vector3D(1,-1,.8);Face="等轴";break;}SetBasis(back,up);initialized=true;Apply(true);}
 static Vector3D Sphere(Point p,Size size){double scale=Math.Max(1,Math.Min(size.Width,size.Height));double x=(2*p.X-size.Width)/scale,y=(size.Height-2*p.Y)/scale,r=x*x+y*y;if(r<=1)return new Vector3D(x,y,Math.Sqrt(1-r));var result=new Vector3D(x,y,0);result.Normalize();return result;}
 public static Quaternion ScreenRotation(Quaternion view,Point start,Point end,Size size,bool inverse){var a=Sphere(start,size);var b=Sphere(end,size);var axis=Vector3D.CrossProduct(a,b);double dot=Math.Max(-1,Math.Min(1,Vector3D.DotProduct(a,b)));if(axis.LengthSquared<1e-16){if(dot>0)return Quaternion.Identity;axis=Vector3D.CrossProduct(a,Math.Abs(a.X)<.8?new Vector3D(1,0,0):new Vector3D(0,1,0));}axis.Normalize();axis=Rotated(view,axis);double angle=Math.Acos(dot)*180/Math.PI*(inverse?-1:1);return new Quaternion(axis,angle);}
 public void Orbit(Point start,Point end,Size size){Orientation=ScreenRotation(Orientation,start,end,size,true)*Orientation;Orientation.Normalize();Face="自由";Apply(true);}
 public double PixelScale(Size size){return 2*Distance*Math.Tan(Camera.FieldOfView*Math.PI/360)/Math.Max(1,size.Width);}
 public Vector3D ScreenPan(double dx,double dy,Size size){return (-Right*dx+Up*dy)*PixelScale(size);}
 public void Pan(double dx,double dy,Size size){Center+=ScreenPan(dx,dy,size);Apply(true);}
 public void Zoom(int delta){Distance=Math.Max(1e-7,Math.Min(1e9,Distance*Math.Exp(-delta*.001)));Apply(true);}
 public void Apply(bool notify){Orientation.Normalize();Camera.Position=Center+Back*Distance;Camera.LookDirection=-Back*Distance;Camera.UpDirection=Up;Camera.NearPlaneDistance=Math.Max(1e-8,Distance*1e-5);Camera.FarPlaneDistance=Math.Max(100,Distance*1000);if(notify&&Changed!=null)Changed();}
 public static bool ControlHit(DependencyObject source,DependencyObject limit){for(var node=source;node!=null&&node!=limit;){if(node is ButtonBase||node is TextBoxBase||node is ComboBox||node is Slider)return true;node=node is Visual||node is Visual3D?VisualTreeHelper.GetParent(node):LogicalTreeHelper.GetParent(node);}return false;}
 public void Bind(FrameworkElement stage,Action sync,Action<bool> moving=null,double dragThreshold=0){bool dragging=false,started=false;MouseButton button=MouseButton.Left;Point last=new Point();
  stage.MouseDown+=(s,e)=>{if(e.Handled||ControlHit(e.OriginalSource as DependencyObject,stage)||dragging||!(e.ChangedButton==MouseButton.Left||e.ChangedButton==MouseButton.Right||e.ChangedButton==MouseButton.Middle))return;last=e.GetPosition(stage);button=e.ChangedButton;started=button!=MouseButton.Left||dragThreshold<=0;dragging=true;stage.CaptureMouse();if(started&&moving!=null)moving(true);e.Handled=true;};
  stage.MouseMove+=(s,e)=>{if(!dragging)return;var p=e.GetPosition(stage);if(!started){if((p-last).Length<=dragThreshold){e.Handled=true;return;}started=true;if(moving!=null)moving(true);}if(button==MouseButton.Left)Orbit(last,p,stage.RenderSize);else Pan(p.X-last.X,p.Y-last.Y,stage.RenderSize);last=p;sync();e.Handled=true;};
  stage.MouseUp+=(s,e)=>{if(!dragging||e.ChangedButton!=button)return;dragging=false;stage.ReleaseMouseCapture();if(started&&moving!=null)moving(false);e.Handled=true;};stage.LostMouseCapture+=(s,e)=>{if(dragging){dragging=false;if(started&&moving!=null)moving(false);}};
  stage.MouseWheel+=(s,e)=>{if(e.Handled||ControlHit(e.OriginalSource as DependencyObject,stage))return;Zoom(e.Delta);sync();e.Handled=true;};
 }
}
public static class GzcViewNavigation {
 public static Border Add(Grid stage,GzcOrbitController orbit,Action sync,Action fit){var box=new StackPanel();var title=new TextBlock{Text="视角 · "+orbit.Face,FontSize=11,Foreground=GzcTheme.Brush("Foreground","#62758B"),Margin=new Thickness(3,0,0,3)};box.Children.Add(title);var faces=new UniformGrid{Columns=3};string[] keys={"front","back","left","right","top","bottom"},names={"前","后","左","右","上","下"};for(int i=0;i<6;i++){string key=keys[i];var b=Small(names[i],()=>{orbit.SetFace(key);sync();});b.ToolTip=new[]{"从 −Y 看向 +Y","从 +Y 看向 −Y","从 −X 看向 +X","从 +X 看向 −X","从 +Z 看向 −Z","从 −Z 看向 +Z"}[i];faces.Children.Add(b);}box.Children.Add(faces);var bottom=new UniformGrid{Columns=2};bottom.Children.Add(Small("等轴",()=>{orbit.SetFace("iso");sync();}));bottom.Children.Add(Small("适应",fit));box.Children.Add(bottom);var border=new Border{Child=box,Padding=new Thickness(5),CornerRadius=new CornerRadius(5),Background=GzcTheme.Brush("Background","#EDFFFFFF"),BorderBrush=GzcTheme.Brush("Border","#DDE5EF"),BorderThickness=new Thickness(1),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(8)};Panel.SetZIndex(border,40);stage.Children.Add(border);orbit.Changed+=()=>title.Text="视角 · "+orbit.Face;return border;}
 static Button Small(string text,Action action){var b=new Button{Content=text,MinHeight=22,Height=23,MinWidth=28,FontSize=11,Padding=new Thickness(4,1,4,1),Margin=new Thickness(1)};b.Click+=(s,e)=>{action();e.Handled=true;};return b;}
}
}
