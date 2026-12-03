using System;
using System.Linq;
namespace MechMindExportTool {
// Conversion is selected from Viz's explicit Euler convention, not robot-brand guesses.
public static class RobotEuler {
 static readonly int[] Next={1,2,0,1};
 static string[] Parts(string convention){var p=convention.Split('_');if(p.Length<2||p[0].Length!=3||(p[1]!="S"&&p[1]!="R"))throw new Exception("无法识别 Viz 欧拉角约定："+convention);string a=p[0];if(a.Any(c=>!"XYZ".Contains(c))||a[0]==a[1]||a[1]==a[2])throw new Exception("欧拉角轴顺序无效。");return p;}
 public static string[] Labels(string convention){var p=Parts(convention);return p.Length>2&&p[2].Split(',').Length==3?p[2].Split(','):p[0].Select(c=>"R"+c.ToString().ToLowerInvariant()).ToArray();}
 static double[,] Rotation(char axis,double angle){var m=CorrectionMath.Identity();int a="XYZ".IndexOf(axis),i=(a+1)%3,j=(a+2)%3;double c=Math.Cos(angle),s=Math.Sin(angle);m[i,i]=m[j,j]=c;m[i,j]=-s;m[j,i]=s;return m;}
 public static double[] Pose(double[] v,string convention){var p=Parts(convention);var m=CorrectionMath.Identity();for(int n=0;n<3;n++){var r=Rotation(p[0][n],v[n+3]*Math.PI/180);m=p[1]=="S"?CorrectionMath.Mul(r,m):CorrectionMath.Mul(m,r);}for(int n=0;n<3;n++)m[n,3]=v[n]/1000;return CorrectionMath.Pose(m);}
 public static double[] Values(double[] pose,string convention){var p=Parts(convention);string axes=p[1]=="R"?new string(p[0].Reverse().ToArray()):p[0];int i="XYZ".IndexOf(axes[0]),parity="XYZ".IndexOf(axes[1])==Next[i]?0:1,j=Next[i+parity],k=Next[i+1-parity];bool repeated=axes[0]==axes[2];var m=CorrectionMath.Matrix(pose);double a,b,c;if(repeated){double s=Math.Sqrt(m[i,j]*m[i,j]+m[i,k]*m[i,k]);if(s>1e-8){a=Math.Atan2(m[i,j],m[i,k]);b=Math.Atan2(s,m[i,i]);c=Math.Atan2(m[j,i],-m[k,i]);}else{a=Math.Atan2(-m[j,k],m[j,j]);b=Math.Atan2(s,m[i,i]);c=0;}}else{double s=Math.Sqrt(m[i,i]*m[i,i]+m[j,i]*m[j,i]);if(s>1e-8){a=Math.Atan2(m[k,j],m[k,k]);b=Math.Atan2(-m[k,i],s);c=Math.Atan2(m[j,i],m[i,i]);}else{a=Math.Atan2(-m[j,k],m[j,j]);b=Math.Atan2(-m[k,i],s);c=0;}}if(parity!=0){a=-a;b=-b;c=-c;}if(p[1]=="R"){double temp=a;a=c;c=temp;}return new[]{pose[0]*1000,pose[1]*1000,pose[2]*1000,a*180/Math.PI,b*180/Math.PI,c*180/Math.PI};}
}}
