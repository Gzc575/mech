using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Media.Media3D;

namespace MechMindExportTool {
public partial class Tool {
 internal sealed class SimSignal {
  internal string op;
  internal int port,bit,ms;
  internal double[] grip;
  internal const string Prefix="// @GZC ";
  internal static double[] Six(string value){
   var v=value.Split(new[]{' ', '\t',',','，'},StringSplitOptions.RemoveEmptyEntries);
   double[] a=new double[6];
   if(v.Length!=6||Enumerable.Range(0,6).Any(i=>!double.TryParse(v[i],NumberStyles.Float,CultureInfo.InvariantCulture,out a[i])||!(Math.Abs(a[i])<1000000)))
    throw new Exception("请输入六个有限数值，以空格分隔。");
   return a;
  }
  internal static Matrix3D Pose(double[] a){
   var m=NbArm.R(new Vector3D(1,0,0),a[3]/NbArm.D)*NbArm.R(new Vector3D(0,1,0),a[4]/NbArm.D)*NbArm.R(new Vector3D(0,0,1),a[5]/NbArm.D);
   m.Translate(new Vector3D(a[0]/1000,a[1]/1000,a[2]/1000));return m;
  }
  internal static string Format(IEnumerable<double> v){
   return String.Join(" ",v.Select(x=>x.ToString("0.######",CultureInfo.InvariantCulture)));
  }
  internal static string XYZ(Matrix3D m){
   double y=Math.Asin(Math.Max(-1,Math.Min(1,-m.M13)));
   bool pole=Math.Abs(Math.Cos(y))<1e-7;
   return Format(new[]{m.OffsetX*1000,m.OffsetY*1000,m.OffsetZ*1000,
    (pole?Math.Atan2(-m.M32,m.M22):Math.Atan2(m.M23,m.M33))*NbArm.D,
    y*NbArm.D,(pole?0:Math.Atan2(m.M12,m.M11)*NbArm.D)});
  }
  internal string Encode(){
   return "    "+Prefix+op+" "+port+" "+bit+" "+ms+(op=="GRAB"?" "+Format(grip):"");
  }
  internal static SimSignal Read(string row){
   var a=row.Substring(Prefix.Length).Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries);
   var s=new SimSignal();
   if(a.Length<4||!new[]{"DO","DI","WAIT","GRAB","DROP"}.Contains(a[0])||
      !int.TryParse(a[1],out s.port)||s.port< -1||s.port>65535||
      (s.port<0&&(a[0]=="DO"||a[0]=="DI"))||!int.TryParse(a[2],out s.bit)||s.bit<0||s.bit>1||
      !int.TryParse(a[3],out s.ms)||s.ms<0||s.ms>3600000||a.Length!=(a[0]=="GRAB"?10:4))
    throw new Exception("离线 IO 指令参数无效。");
   s.op=a[0];if(s.op=="GRAB")s.grip=Six(String.Join(" ",a.Skip(4)));
   return s;
  }
  public override string ToString(){
   string bitName=port<0?"":"DO "+port+" = "+bit;
   switch(op){
    case "GRAB":return "夹具抓取 "+bitName;
    case "DROP":return "夹具释放 "+bitName;
    case "WAIT":return "延时 "+ms+" ms";
    case "DI":return "等待 DI "+port+" = "+bit+(ms==0?"":" · 超时 "+ms+" ms");
    default:return bitName;
   }
  }
 }
 internal sealed class SimState {
  internal SimSignal held;
  internal Dictionary<int,int> outputs=new Dictionary<int,int>();
  internal static SimState At(List<SimMove> plan,int count){
   var state=new SimState();
   for(int j=0;j<count;j++){
    var s=plan[j].signal;if(s==null)continue;
    if(s.op=="GRAB")state.held=s;
    if(s.op=="DROP")state.held=null;
    if(s.port>=0&&s.op!="DI"&&s.op!="WAIT")state.outputs[s.port]=s.bit;
   }
   return state;
  }
 }
}
}
