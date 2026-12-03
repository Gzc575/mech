using System;using System.Collections.Generic;using System.Linq;using System.Windows;using System.Windows.Media.Media3D;
namespace MechMindExportTool {
public sealed class GzcSurfaceResult {
 public int[] Faces;public Point3D Center;public Vector3D Normal,X,Y;public double Width,Height,Area;public double[] Edges;public Point3D Hit;
 public double[] LocalTcp(bool point,bool flip,double turnDegrees){var z=flip?-Normal:Normal;var y=Vector3D.CrossProduct(z,X);y.Normalize();var x=X;double angle=turnDegrees*Math.PI/180;var rotated=x*Math.Cos(angle)+y*Math.Sin(angle);var second=Vector3D.CrossProduct(z,rotated);var origin=point?Hit:Center;return CorrectionMath.Pose(new double[,]{{rotated.X,second.X,z.X,origin.X},{rotated.Y,second.Y,z.Y,origin.Y},{rotated.Z,second.Z,z.Z,origin.Z},{0,0,0,1}});}
}
public sealed class GzcSurfaceGeometry {
 public readonly Point3D[] Vertices;public readonly int[] Triangles;readonly Vector3D[] normals;readonly double[] areas;readonly Point3D[] centers;
 public GzcSurfaceGeometry(Point3D[] points,int[] triangles){Vertices=points;Triangles=triangles;if(triangles.Length%3!=0)throw new ArgumentException("三角片索引无效。");int count=triangles.Length/3;normals=new Vector3D[count];areas=new double[count];centers=new Point3D[count];for(int i=0;i<count;i++){var a=points[triangles[i*3]];var b=points[triangles[i*3+1]];var c=points[triangles[i*3+2]];var n=Vector3D.CrossProduct(b-a,c-a);double length=n.Length;areas[i]=length/2;if(length>1e-15)n/=length;normals[i]=n;centers[i]=new Point3D((a.X+b.X+c.X)/3,(a.Y+b.Y+c.Y)/3,(a.Z+b.Z+c.Z)/3);}}
 public int FindFace(int a,int b,int c){for(int i=0;i<Triangles.Length;i+=3)if(Triangles[i]==a&&Triangles[i+1]==b&&Triangles[i+2]==c||Triangles[i]==b&&Triangles[i+1]==c&&Triangles[i+2]==a||Triangles[i]==c&&Triangles[i+1]==a&&Triangles[i+2]==b||Triangles[i]==a&&Triangles[i+1]==c&&Triangles[i+2]==b||Triangles[i]==c&&Triangles[i+1]==b&&Triangles[i+2]==a||Triangles[i]==b&&Triangles[i+1]==a&&Triangles[i+2]==c)return i/3;throw new ArgumentException("未找到原始三角片。");}
 public HashSet<int> ConnectedPart(int seed){
  if(seed<0||seed>=Triangles.Length/3)throw new ArgumentOutOfRangeException("seed");
  var atVertex=new List<int>[Vertices.Length];
  for(int index=0;index<Triangles.Length;index++){
   int vertex=Triangles[index];
   if(atVertex[vertex]==null)atVertex[vertex]=new List<int>();
   atVertex[vertex].Add(index/3);
  }
  var faces=new HashSet<int>{seed};var queue=new Queue<int>();queue.Enqueue(seed);
  while(queue.Count>0){
   int face=queue.Dequeue();
   for(int corner=0;corner<3;corner++){
    int vertex=Triangles[face*3+corner];
    var adjacent=atVertex[vertex];
    if(adjacent==null)continue;
    atVertex[vertex]=null;
    foreach(int other in adjacent)if(faces.Add(other))queue.Enqueue(other);
   }
  }
  return faces;
 }
 // Remap a pick on the display mesh to the closest original triangle, never reuse reduced indices.
 public int NearestFace(Point3D p){int best=-1;double score=double.PositiveInfinity;for(int i=0;i<areas.Length;i++){if(areas[i]<1e-16)continue;double d=PointTriangleDistance(p,Vertices[Triangles[i*3]],Vertices[Triangles[i*3+1]],Vertices[Triangles[i*3+2]]);if(d<score){score=d;best=i;}}if(best<0)throw new ArgumentException("模型中没有有效表面。");return best;}
 static double PointTriangleDistance(Point3D p,Point3D a,Point3D b,Point3D c){var ab=b-a;var ac=c-a;var ap=p-a;double d1=Vector3D.DotProduct(ab,ap),d2=Vector3D.DotProduct(ac,ap);if(d1<=0&&d2<=0)return ap.LengthSquared;var bp=p-b;double d3=Vector3D.DotProduct(ab,bp),d4=Vector3D.DotProduct(ac,bp);if(d3>=0&&d4<=d3)return bp.LengthSquared;double vc=d1*d4-d3*d2;if(vc<=0&&d1>=0&&d3<=0)return (p-(a+ab*(d1/(d1-d3)))).LengthSquared;var cp=p-c;double d5=Vector3D.DotProduct(ab,cp),d6=Vector3D.DotProduct(ac,cp);if(d6>=0&&d5<=d6)return cp.LengthSquared;double vb=d5*d2-d1*d6;if(vb<=0&&d2>=0&&d6<=0)return (p-(a+ac*(d2/(d2-d6)))).LengthSquared;double va=d3*d6-d5*d4;if(va<=0&&d4-d3>=0&&d5-d6>=0)return (p-(b+(c-b)*((d4-d3)/(d4-d3+d5-d6)))).LengthSquared;double denom=1/(va+vb+vc);return (p-(a+ab*(vb*denom)+ac*(vc*denom))).LengthSquared;}
 static long Edge(int a,int b){return ((long)Math.Min(a,b)<<32)|(uint)Math.Max(a,b);}
 public GzcSurfaceResult Select(int seed,Point3D hit,bool plane,double distanceMm,double angleDegrees){
  if(seed<0||seed>=areas.Length||areas[seed]<1e-16)throw new ArgumentException("所选三角片退化，不能测量。");if(distanceMm<0||angleDegrees<0||angleDegrees>45||Double.IsNaN(angleDegrees)||Double.IsInfinity(angleDegrees)||Double.IsNaN(distanceMm)||Double.IsInfinity(distanceMm))throw new ArgumentException("请填写有效平面容差。");
  var selected=new HashSet<int>{seed};var normal=normals[seed];var origin=centers[seed];if(plane){double cosine=Math.Cos(angleDegrees*Math.PI/180),distance=distanceMm*.001;var edges=new Dictionary<long,List<int>>();var welded=new Dictionary<Point3D,int>();int[] map=new int[Vertices.Length];for(int i=0;i<Vertices.Length;i++){int id;if(!welded.TryGetValue(Vertices[i],out id)){id=welded.Count;welded[Vertices[i]]=id;}map[i]=id;}
   for(int i=0;i<areas.Length;i++){if(areas[i]<1e-16||Math.Abs(Vector3D.DotProduct(normals[i],normal))<cosine)continue;bool near=true;for(int j=0;j<3;j++)if(Math.Abs(Vector3D.DotProduct(Vertices[Triangles[i*3+j]]-origin,normal))>distance+1e-10)near=false;if(!near)continue;for(int j=0;j<3;j++){long key=Edge(map[Triangles[i*3+j]],map[Triangles[i*3+(j+1)%3]]);List<int> adjacent;if(!edges.TryGetValue(key,out adjacent))edges[key]=adjacent=new List<int>();adjacent.Add(i);}}
   var pending=new Queue<int>();pending.Enqueue(seed);while(pending.Count>0){int i=pending.Dequeue();for(int j=0;j<3;j++){List<int> adjacent;if(edges.TryGetValue(Edge(map[Triangles[i*3+j]],map[Triangles[i*3+(j+1)%3]]),out adjacent))foreach(int other in adjacent)if(selected.Add(other))pending.Enqueue(other);}}
  }
  double area=selected.Sum(i=>areas[i]);var center=new Vector3D();foreach(int i in selected)center+=(Vector3D)centers[i]*(areas[i]/area);var x=Vertices[Triangles[seed*3+1]]-Vertices[Triangles[seed*3]];x.Normalize();var y=Vector3D.CrossProduct(normal,x);y.Normalize();var ids=selected.SelectMany(i=>new[]{Triangles[i*3],Triangles[i*3+1],Triangles[i*3+2]}).Distinct().ToArray();var projected=ids.Select(i=>new Point(Vector3D.DotProduct(Vertices[i]-origin,x),Vector3D.DotProduct(Vertices[i]-origin,y))).Distinct().OrderBy(p=>p.X).ThenBy(p=>p.Y).ToList();var hull=Hull(projected);double width=0,height=0,best=Double.PositiveInfinity;Vector3D bestX=x;
  for(int i=0;i<hull.Count;i++){var edge=hull[(i+1)%hull.Count]-hull[i];if(edge.Length<1e-14)continue;edge.Normalize();var side=new Vector(-edge.Y,edge.X);double minX=Double.PositiveInfinity,maxX=Double.NegativeInfinity,minY=minX,maxY=maxX;foreach(var p in hull){double u=p.X*edge.X+p.Y*edge.Y,v=p.X*side.X+p.Y*side.Y;minX=Math.Min(minX,u);maxX=Math.Max(maxX,u);minY=Math.Min(minY,v);maxY=Math.Max(maxY,v);}double a=maxX-minX,b=maxY-minY;if(a*b<best-1e-16){best=a*b;width=a;height=b;bestX=x*edge.X+y*edge.Y;}}
  if(height>width){double value=width;width=height;height=value;bestX=Vector3D.CrossProduct(normal,bestX);}double largest=Math.Abs(bestX.X)>=Math.Abs(bestX.Y)&&Math.Abs(bestX.X)>=Math.Abs(bestX.Z)?bestX.X:Math.Abs(bestX.Y)>=Math.Abs(bestX.Z)?bestX.Y:bestX.Z;if(largest<0)bestX=-bestX;var result=new GzcSurfaceResult{Faces=selected.OrderBy(i=>i).ToArray(),Center=(Point3D)center,Normal=normal,X=bestX,Y=Vector3D.CrossProduct(normal,bestX),Width=width,Height=height,Area=area,Hit=hit};var va=Vertices[Triangles[seed*3]];var vb=Vertices[Triangles[seed*3+1]];var vc=Vertices[Triangles[seed*3+2]];result.Edges=new[]{(vb-va).Length,(vc-vb).Length,(va-vc).Length};return result;
 }
 static double Cross(Point o,Point a,Point b){return (a.X-o.X)*(b.Y-o.Y)-(a.Y-o.Y)*(b.X-o.X);}
 static List<Point> Hull(List<Point> points){if(points.Count<3)return points;var lower=new List<Point>();foreach(var p in points){while(lower.Count>=2&&Cross(lower[lower.Count-2],lower.Last(),p)<=0)lower.RemoveAt(lower.Count-1);lower.Add(p);}var upper=new List<Point>();for(int i=points.Count-1;i>=0;i--){var p=points[i];while(upper.Count>=2&&Cross(upper[upper.Count-2],upper.Last(),p)<=0)upper.RemoveAt(upper.Count-1);upper.Add(p);}lower.RemoveAt(lower.Count-1);upper.RemoveAt(upper.Count-1);lower.AddRange(upper);return lower;}
 public static double[] FlangeTcp(double[] modelInBase,double[] flangeInBase,double[] tcpInModel){if(modelInBase==null||flangeInBase==null||tcpInModel==null||modelInBase.Length!=7||flangeInBase.Length!=7||tcpInModel.Length!=7)throw new ArgumentException("需要完整的模型、拍照时法兰和局部TCP位姿。");return CorrectionMath.Pose(CorrectionMath.Mul(CorrectionMath.Mul(CorrectionMath.Inv(CorrectionMath.Matrix(flangeInBase)),CorrectionMath.Matrix(modelInBase)),CorrectionMath.Matrix(tcpInModel)));}
}}
