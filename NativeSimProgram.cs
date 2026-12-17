using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MechMindExportTool {
public partial class Tool {
 internal sealed class SimMove {
  internal int line,first;
  internal double[] q;
  internal int[] indexes;
  internal static string Angle(double v){return (v*NbArm.D).ToString("0.########",CultureInfo.InvariantCulture);}
  internal static void Append(StringBuilder text,double[] q,string label){
   text.AppendLine("    // "+label);
   text.AppendLine("    targetAxes=CJointT();");
   for(int i=0;i<6;i++)text.AppendLine("    targetAxes.robax["+(i+1)+"]="+Angle(q[i])+";");
   text.AppendLine("    MoveAbsJ(targetAxes,v50,fine,tool0,wobj0);");
  }
  static readonly Regex Axis=new Regex(@"^\s*targetAxes\.robax\[([1-6])\]\s*=\s*([-+]?(?:\d+\.?\d*|\.\d+))\s*;\s*$",RegexOptions.IgnoreCase);
  internal static List<SimMove> Parse(string text,NbArm arm){
   if(text.Contains("MM_Start_Viz")||text.Contains("MM_Get_VizData"))throw new Exception("旧草稿请求 Viz 路径，没有可回放的实际运动。请选 Vision 点生成离线副本。");
   var lines=RlNorm(text).Split('\n');
   var list=new List<SimMove>();
   SimMove item=null;
   bool ended=false,proc=false;
   for(int i=0;i<lines.Length;i++){
    string s=lines[i].Split(new[]{"//"},StringSplitOptions.None)[0].Trim();
    if(s=="")continue;
    if(!proc&&Regex.IsMatch(s,@"^GLOBAL\s+PROC\s+\w+\(\)$",RegexOptions.IgnoreCase)){proc=true;continue;}
    if(!proc||ended)throw new Exception("第 "+(i+1)+" 行不属于单一运动过程。");
    if(s=="ENDPROC"){ended=true;continue;}
    if(Regex.IsMatch(s,@"^VAR\s+jointtarget\s+targetAxes\s*;$",RegexOptions.IgnoreCase))continue;
    if(s=="RETURN;"&&i>0&&lines[i-1].Trim()=="// GZC OFFLINE PREVIEW ONLY"&&item==null&&list.Count==0)continue;
    if(Regex.IsMatch(s,@"^targetAxes\s*=\s*CJointT\(\)\s*;$",RegexOptions.IgnoreCase)&&item==null){
     item=new SimMove{first=i,indexes=Enumerable.Repeat(-1,6).ToArray(),q=new double[6]};continue;
    }
    var m=Axis.Match(s);
    if(m.Success&&item!=null){
     int j=int.Parse(m.Groups[1].Value)-1;
     if(item.indexes[j]!=-1)throw new Exception("第 "+(i+1)+" 行重复设置关节。");
     item.q[j]=double.Parse(m.Groups[2].Value,CultureInfo.InvariantCulture)/NbArm.D;item.indexes[j]=i;continue;
    }
    if(item!=null&&Regex.IsMatch(s,@"^MoveAbsJ\s*\(\s*targetAxes\s*,\s*v\d+\s*,\s*fine\s*,\s*\w+\s*,\s*wobj0\s*\)\s*;$",RegexOptions.IgnoreCase)){
     if(item.indexes.Contains(-1)||!arm.Valid(item.q))throw new Exception("第 "+(i+1)+" 行目标缺轴或超限。");
     item.line=i;list.Add(item);item=null;continue;
    }
    throw new Exception("第 "+(i+1)+" 行不属于可预览的 MoveAbsJ 定点链，未跳过执行。");
   }
   if(item!=null||list.Count==0||!ended)throw new Exception("请打开完整的六轴定点程序或生成 Vision 预览。");
   return list;
  }
  internal string Update(string text,double[] target,string origin){
   var lines=RlNorm(text).Split('\n');
   if(first>0&&lines[first-1].TrimStart().StartsWith("// Vision job "))lines[first-1]="    // "+origin;
   for(int j=0;j<6;j++){
    var m=Axis.Match(lines[indexes[j]].Split(new[]{"//"},StringSplitOptions.None)[0]);
    if(!m.Success)throw new Exception("目标已变化，请重新选行。");
    var field=m.Groups[2];
    lines[indexes[j]]=lines[indexes[j]].Remove(field.Index,field.Length).Insert(field.Index,Angle(target[j]));
   }
   return String.Join("\r\n",lines);
  }
 }
}
}
