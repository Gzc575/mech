using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MechMindExportTool {
public partial class Tool {
 internal sealed class SimMove {
  internal SimSignal signal;
  internal int line,first,speed;
  internal string description="";
  internal bool Logic{get{return speed==0;}}
  internal bool Linear{get{return description.EndsWith(" [L]");}}
  // xCore project configuration, predefined joint speed percentages.
  internal static readonly Dictionary<int,int> Rates=new Dictionary<int,int>{
   {5,1},{10,3},{25,5},{30,5},{40,5},{50,8},{60,8},{80,8},{100,10}};
  static readonly Regex Speed=new Regex(@"^\s*MoveAbsJ\s*\(\s*targetAxes\s*,\s*v([1-9][0-9]*)\s*,",RegexOptions.IgnoreCase);
  internal string WithSpeed(string text,int value){
   var lines=RlNorm(text).Split('\n');
   var field=Speed.Match(lines[line]).Groups[1];
   if(!field.Success||!Rates.ContainsKey(value))throw new Exception("请核对速度档位。");
   lines[line]=lines[line].Remove(field.Index,field.Length).Insert(field.Index,value.ToString());
   return String.Join("\r\n",lines);
  }
  internal double Seconds(double[] start,double limit){
   if(signal!=null&&signal.op=="WAIT")return signal.ms/1000.0;
   if(Logic)return .45;
   if(!(limit>0)||double.IsInfinity(limit))throw new Exception("缺少 Viz 最大关节速度。");
   return start.Select((v,j)=>Math.Abs(v-q[j])).Max()/(limit*Rates[speed]/100.0);
  }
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
  internal static bool VisionTemplate(string text){
   var body=Regex.Replace(text,@"//[^\r\n]*","");
   return Regex.IsMatch(body,@"^\s*GLOBAL\s+PROC\s+GZC_Export\s*\(\s*\)",RegexOptions.IgnoreCase)
    &&Regex.IsMatch(body,@"\bMM_Start_Viz\s*\(",RegexOptions.IgnoreCase)
    &&Regex.IsMatch(body,@"\bMM_Get_VizData\s*\(",RegexOptions.IgnoreCase)
    &&!Regex.IsMatch(body,@"\bMove\w*\s*\(",RegexOptions.IgnoreCase);
  }
  internal static List<SimMove> Parse(string text,NbArm arm){
   if(VisionTemplate(text))throw new Exception("此模块只请求 Viz 路径，请先刷新 Vision 获取抓取点。");
   var lines=RlNorm(text).Split('\n');
   var list=new List<SimMove>();
   SimMove item=null;
   bool ended=false,proc=false;
   for(int i=0;i<lines.Length;i++){
    string s=lines[i].Split(new[]{"//"},StringSplitOptions.None)[0].Trim();
    if(lines[i].Trim().StartsWith(SimSignal.Prefix)){
     if(!proc||ended||item!=null)throw new Exception("离线 IO 只能插在两条完整指令之间。");
     var io=SimSignal.Read(lines[i].Trim());
     list.Add(new SimMove{first=i,line=i,signal=io,q=list.Count==0?arm.q:list.Last().q,description=io.ToString()});
     continue;
    }
    if(s=="")continue;
    if(!proc&&Regex.IsMatch(s,@"^GLOBAL\s+PROC\s+\w+\(\)$",RegexOptions.IgnoreCase)){proc=true;continue;}
    if(!proc||ended)throw new Exception("第 "+(i+1)+" 行不属于单一运动过程。");
    if(s=="VAR int flowStep;")continue;
    if(item==null&&Regex.IsMatch(s,@"^flowStep=\d+;$")){
     list.Add(new SimMove{first=i,line=i,q=list.Count==0?arm.q:list.Last().q,description=lines[i].TrimStart().Substring(s.Length).TrimStart(' ','/').Trim()});
     continue;
    }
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
     if(!int.TryParse(Speed.Match(s).Groups[1].Value,out item.speed)||!Rates.ContainsKey(item.speed))
      throw new Exception("第 "+(i+1)+" 行速度不在已核实的珞石关节档位中。");
     if(item.first>0&&(lines[item.first-1].TrimStart().StartsWith("// Viz ")||lines[item.first-1].TrimStart().StartsWith("// GZC "))){
      item.description=lines[item.first-1].Trim().Substring(3);
     }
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
