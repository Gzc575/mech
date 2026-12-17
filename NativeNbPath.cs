using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;

namespace MechMindExportTool {
public partial class Tool {
 // Project the same FK samples as playback above translucent station geometry.
 sealed class NbPath {
  readonly Grid stage;
  readonly PerspectiveCamera camera;
  readonly Polyline line=new Polyline{Stroke=Brushes.Cyan,StrokeThickness=2,Opacity=.87,IsHitTestVisible=false};
  readonly Ellipse dot=new Ellipse{Fill=Brushes.Orange,Stroke=Brushes.White,StrokeThickness=1.4,
    HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,Width=10,Height=10,IsHitTestVisible=false};
  readonly List<Point3D> path=new List<Point3D>();
  Point3D tcp;
  public NbPath(Grid grid,GzcOrbitController orbit){
   stage=grid;camera=orbit.Camera;
   stage.Children.Add(line);stage.Children.Add(dot);dot.Visibility=Visibility.Hidden;
   orbit.Changed+=Refresh;stage.SizeChanged+=(s,e)=>Refresh();
  }
  bool Project(Point3D point,out Point result){
   var z=camera.LookDirection;z.Normalize();
   var x=Vector3D.CrossProduct(z,camera.UpDirection);x.Normalize();
   var y=Vector3D.CrossProduct(x,z);
   var v=point-camera.Position;double depth=Vector3D.DotProduct(v,z);
   result=new Point();
   if(!(depth>camera.NearPlaneDistance))return false;
   double f=stage.ActualWidth*.5/Math.Tan(camera.FieldOfView*Math.PI/360)/depth;
   result=new Point(stage.ActualWidth*.5+f*Vector3D.DotProduct(v,x),stage.ActualHeight*.5-f*Vector3D.DotProduct(v,y));
   return true;
  }
  public void Track(Matrix3D pose){
   tcp=pose.Transform(new Point3D());ShowPoint();
  }
  void ShowPoint(){
   Point p;
   if(path.Count==0||!Project(tcp,out p)){dot.Visibility=Visibility.Hidden;return;}
   dot.Visibility=Visibility.Visible;dot.RenderTransform=new TranslateTransform(p.X-5,p.Y-5);
  }
  void Refresh(){
   var points=new PointCollection();
   foreach(var pos in path){Point p;if(!Project(pos,out p)){points.Clear();break;}points.Add(p);}
   line.Points=points;ShowPoint();
  }
  public void Clear(){path.Clear();Refresh();}
  public void Trace(NbArm arm,double[] origin,List<SimMove> list){
   path.Clear();path.Add(arm.Frames(origin)[8].Transform(new Point3D()));
   foreach(var move in list){
    if(move.Logic)continue;
    if(move.Linear){
     path.Add(arm.Frames(move.q)[8].Transform(new Point3D()));
     origin=move.q;continue;
    }
    for(int i=1;i<=32;i++){
     var q=new double[6];for(int j=0;j<6;j++)q[j]=origin[j]+(move.q[j]-origin[j])*i/32;
     path.Add(arm.Frames(q)[8].Transform(new Point3D()));
    }
    origin=move.q;
   }
   Refresh();
  }
 }
}
}
