using System;
using System.Linq;
using System.Windows.Media.Media3D;
using System.Collections.Generic;
namespace MechMindExportTool {
public partial class Tool {
 // ROKAE NB80-50/2.6. Geometry in metres, internal joint coordinates in radians.
 internal sealed class NbArm {
  internal double[] q,lo,hi;
  internal double jointLimit;
  internal Matrix3D tcp,baseInverse;
  internal const double D=180.0/Math.PI;
  static readonly Vector3D X=new Vector3D(1,0,0),Y=new Vector3D(0,1,0),Z=new Vector3D(0,0,1);
  internal static Matrix3D R(Vector3D axis,double angle){
   var m=Matrix3D.Identity;m.Rotate(new Quaternion(axis,angle*D));return m;
  }
  static Matrix3D At(Vector3D axis,double angle,double x,double z){
   var m=R(axis,angle);m.Translate(new Vector3D(x,0,z));return m;
  }
  internal static Matrix3D Inv(Matrix3D m){m.Invert();return m;}
  internal static double Error(Matrix3D a,Matrix3D b){
   return new[]{new Point3D(),new Point3D(1,0,0),new Point3D(0,1,0),new Point3D(0,0,1)}
    .Max(p=>(a.Transform(p)-b.Transform(p)).Length);
  }
  internal static Matrix3D Pose(object raw){
   double[] v=Numbers(raw);
   if(v.Length!=7||v.Any(x=>double.IsNaN(x)||double.IsInfinity(x))||Math.Abs(v.Skip(3).Sum(x=>x*x)-1)>.001)
    throw new Exception("缺少有效的位姿或四元数。");
   return VizPoseMatrix(v);
  }
  internal NbArm(Dictionary<string,object> frame){
   var g=Json.Value(frame,"geometry") as Dictionary<string,object>;
   var c=Json.Value(frame,"config") as Dictionary<string,object>;
   if(Json.Str(c,"robot_type")!="ROKAE_NB80_50_26")throw new Exception("当前动态模型支持 ROKAE_NB80_50_26，请核对机型。");
   jointLimit=Json.Num(c,"max_joint_vel");
   q=Numbers(Json.Value(g,"joint_positions"));lo=Numbers(Json.Value(c,"soft_limits_lower"));hi=Numbers(Json.Value(c,"soft_limits_upper"));
   if(lo.Length!=6||hi.Length!=6||!Valid(q))throw new Exception("当前六轴或软限位无效。");
   baseInverse=Inv(Pose(Json.Value(g,"robot_base_pose")));
   tcp=Pose(Json.Value(c,"tcp_in_flange"));
   var links=Json.Rows(Json.Value(g,"links"));
   var f=Frames(q);
   if(links.Count!=7||links.Where((l,i)=>Error(Pose(Json.Value(l,"pose"))*baseInverse,f[i])>.0001).Any()||
    Error(Pose(Json.Value(g,"ee_pose"))*baseInverse,f[7])>.0001||
    Error(Pose(Json.Value(g,"tcp_pose"))*baseInverse,f[8])>.0001)
    throw new Exception("六轴正解与 Viz 连杆、末端或 TCP 不符，停止预览。");
  }
  internal bool Valid(double[] v){
   return v!=null&&v.Length==6&&v.Select((x,i)=>x>=lo[i]-1e-8&&x<=hi[i]+1e-8).All(x=>x);
  }
  internal Matrix3D[] Frames(double[] v){
   var f=new Matrix3D[9];f[0]=Matrix3D.Identity;
   f[1]=R(Z,v[0]);f[2]=At(Y,-v[1],.2,.636)*f[1];f[3]=At(Y,v[2],0,1.17)*f[2];
   f[4]=At(X,v[3],0,.17)*f[3];f[5]=At(Y,v[4],1.216,0)*f[4];f[6]=At(X,v[5],.1725,0)*f[5];
   f[7]=R(Y,Math.PI/2)*f[6];f[8]=tcp*f[7];return f;
  }
  internal int[] locks=new int[3];
  static double Branch(double[] a,int i){
   double t=a[2]-a[1];
   return i==0?.2-1.17*Math.Sin(a[1])+1.216*Math.Cos(t)+.17*Math.Sin(t):
          i==1?Math.Sin(a[2]+Math.Atan2(1.216,.17)):Math.Sin(a[4]);
  }
  internal int Flip(double[] start,double[] end,bool held){
   for(int i=0;i<3;i++){
    if(locks[i]!=2&&!(locks[i]==1&&held))continue;
    double v=Branch(start,i);
    if(v*Branch(end,i)<=0)return i+1;
    if(i==0){
     for(int j=1;j<32;j++){
      double[] m={0,start[1]+(end[1]-start[1])*j/32,start[2]+(end[2]-start[2])*j/32};
      if(v*Branch(m,i)<=0)return 1;
     }
    }
   }
   return 0;
  }
  internal double[] Solve(Matrix3D target,double[] seed,bool held=false){
   int rejected=0;
   var six=R(Y,-Math.PI/2)*Inv(tcp)*target;
   var w=six.Transform(new Point3D(-.1725,0,0));
   double length=Math.Sqrt(1.216*1.216+.17*.17),best=double.PositiveInfinity;
   double[] result=null;
   foreach(double sign in new[]{1.0,-1.0}){
    double a=Math.Atan2(w.Y,w.X)+(sign<0?Math.PI:0),x=sign*Math.Sqrt(w.X*w.X+w.Y*w.Y)-.2,z=w.Z-.636;
    double cosine=(x*x+z*z-1.17*1.17-length*length)/(2*1.17*length);
    if(Math.Abs(cosine)>1+1e-9)continue;
    foreach(double elbow in new[]{1.0,-1.0}){
     double angle=elbow*Math.Acos(Math.Max(-1,Math.Min(1,cosine)));
     double b=Math.Atan2(length*Math.Sin(angle),1.17+length*cosine)-Math.Atan2(x,z);
     double c=angle-Math.Atan2(1.216,.17);
     var wrist=six*Inv(Frames(new[]{a,b,c,0,0,0})[3]);
     foreach(double side in new[]{1.0,-1.0}){
      double e=side*Math.Acos(Math.Max(-1,Math.Min(1,wrist.M11)));
      double d=Math.Atan2(side*wrist.M12,-side*wrist.M13);
      double f=Math.Atan2(side*wrist.M21,side*wrist.M31);
      if(Math.Abs(e)<1e-7){d=seed[3];f=Math.Atan2(wrist.M23,wrist.M22)-d;}
      double[] v={a,b,c,d,e,f};
      for(int i=0;i<6;i++){
       double near=v[i],delta=double.PositiveInfinity;
       for(int k=-2;k<=2;k++){
        double u=v[i]+k*2*Math.PI;
        if(u>=lo[i]-1e-9&&u<=hi[i]+1e-9&&Math.Abs(u-seed[i])<delta){near=u;delta=Math.Abs(u-seed[i]);}
       }
       v[i]=near;
      }
      if(!Valid(v)||Error(Frames(v)[8],target)>1e-6)continue;
      int flip=Flip(seed,v,held);if(flip!=0){rejected=flip;continue;}
      double cost=v.Select((u,i)=>(u-seed[i])*(u-seed[i])).Sum();
      if(cost<best){result=v;best=cost;}
     }
    }
   }
   if(result==null&&rejected!=0)throw new Exception("没有满足不翻"+" 肩肘腕"[rejected]+"约束的逆解。");
   if(result==null)throw new Exception("目标不可达或超出软限位，未替换原点位。");
   return result;
  }
 }
}
}
