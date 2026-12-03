using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace MechMindExportTool {
static class ProgramPointDraft {
 const string NumberPattern=@"[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[Ee][+-]?\d+)?";

 public static string AddRapidPoint(string draft,string target,double[] joints){
  if(!Regex.IsMatch(target,@"\A[A-Za-z][A-Za-z0-9_]{0,31}\z")||joints.Length!=6||
     joints.Any(value=>Double.IsNaN(value)||Double.IsInfinity(value)))
   throw new InvalidOperationException("需要一个有效的 RAPID 点名和六轴关节角。");
  RequireNewName(draft,target);
  var header=Regex.Match(draft,@"\A[ \t]*MODULE[ \t]+[A-Za-z][A-Za-z0-9_]*[ \t]*\r?\n",RegexOptions.IgnoreCase);
  if(!header.Success)throw new InvalidOperationException("请先打开普通 RAPID 模块草稿。");
  string line="    LOCAL CONST jointtarget "+target+":=[["+
   String.Join(",",joints.Select(value=>value.ToString("0.######",CultureInfo.InvariantCulture)))+"],[9E9,9E9,9E9,9E9,9E9,9E9]];\n";
  return draft.Insert(header.Length,line);
 }

 public static string AddVisionRound(string draft,string host,int port,uint project,string capture,string exit,string tool,int toolId,bool execute,out bool entryLinked){
  IPAddress address;
  if(!IPAddress.TryParse(host,out address)||address.AddressFamily!=AddressFamily.InterNetwork||port<1||port>65535||project<1||toolId<0||
     !Regex.IsMatch(tool,@"\A[A-Za-z][A-Za-z0-9_]{0,31}\z"))
   throw new InvalidOperationException("请核对 IPv4、端口、Vision 工程编号、RAPID 工具名及视觉工具号。");
  UpdateRapid(draft,capture,new double[6]);
  UpdateRapid(draft,exit,new double[6]);
  RequireNewName(draft,"GzcVisionRound");
  var end=Regex.Match(draft,@"(?im)^[ \t]*ENDMODULE[ \t]*\r?$\n?\z");
  if(!end.Success)throw new InvalidOperationException("找不到 RAPID 模块结尾。");
  string id=project.ToString(CultureInfo.InvariantCulture),p=port.ToString(CultureInfo.InvariantCulture),t=toolId.ToString(CultureInfo.InvariantCulture);
  string routine="\n    PROC GzcVisionRound()\n"+
   "        VAR num resultCode:=0;\n        VAR num pointCount:=0;\n        VAR num visionPoint:=0;\n"+
   "        VAR num i;\n        VAR num labelId;\n        VAR num resultTool;\n"+
   "        VAR jointtarget startAxes;\n        VAR jointtarget pathAxes{100};\n"+
   "        MoveAbsJ "+capture+",v50,fine,"+tool+";\n"+
   "        startAxes:=CJointT();\n        MM_Init_Socket \""+address+"\","+p+",10;\n"+
   "        MM_Open_Socket resultCode;\n        IF resultCode<>0 THEN\n            TPWrite \"Vision socket open failed\";\n            RETURN;\n        ENDIF\n"+
   "        MM_Start_Vis "+id+",0,3,startAxes,resultCode;\n        IF resultCode<>1102 THEN\n            MM_Close_Socket;\n            TPWrite \"Vision start rejected\";\n            RETURN;\n        ENDIF\n"+
   "        MM_Get_VisPath "+id+",1,pointCount,visionPoint,resultCode;\n"+
   "        IF resultCode<>1103 OR pointCount<1 OR pointCount>100 OR pointCount<>Trunc(pointCount) OR visionPoint<1 OR visionPoint>pointCount THEN\n"+
   "            MM_Close_Socket;\n            TPWrite \"Vision path invalid\";\n            RETURN;\n        ENDIF\n"+
   "        FOR i FROM 1 TO pointCount DO\n            pathAxes{i}:=startAxes;\n            pathAxes{i}.extax:=[9E9,9E9,9E9,9E9,9E9,9E9];\n"+
   "            resultTool:=-1;\n            MM_Get_Jps i,pathAxes{i},labelId,resultTool;\n            IF resultTool<>"+t+" THEN\n"+
   "                MM_Close_Socket;\n                TPWrite \"Vision tool mismatch\";\n                RETURN;\n            ENDIF\n        ENDFOR\n"+
   "        MM_Close_Socket;\n"+
   (execute?"        FOR i FROM 1 TO pointCount DO\n            MoveAbsJ pathAxes{i},v50,fine,"+tool+";\n        ENDFOR\n":
    "        TPWrite \"Vision path count: \"+NumToStr(pointCount,0);\n")+
   "        MoveAbsJ "+exit+",v50,fine,"+tool+";\n    ENDPROC\n";
  var updated=draft.Insert(end.Index,routine);
  var main=Regex.Match(updated,@"(?im)^([ \t]*PROC[ \t]+main[ \t]*\([ \t]*\)[ \t]*\r?\n)[ \t\r\n]*(?=[ \t]*ENDPROC\b)");
  entryLinked=main.Success;
  return main.Success?updated.Substring(0,main.Index)+main.Groups[1].Value+"        GzcVisionRound;\n"+updated.Substring(main.Index+main.Length):updated;
 }

 static void RequireNewName(string draft,string name){
  if(Regex.IsMatch(draft,@"\b"+Regex.Escape(name)+@"\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
   throw new InvalidOperationException("草稿已经使用名称 "+name+"。");
 }

 public static string Update(string draft,string target,string kind,double[] values,int tool){
  if(values.Length!=6||values.Any(value=>Double.IsNaN(value)||Double.IsInfinity(value)))
   throw new InvalidOperationException("未收到完整的六轴数据。");
  if(kind=="joints")return UpdateRapid(draft,target,values);
  if(kind=="pulses")return UpdateInform(draft,target,values,tool);
  throw new InvalidOperationException("此程序不支持本次点位的数据格式。");
 }

 static string UpdateRapid(string draft,string target,double[] values){
  if(!Regex.IsMatch(target,@"\A[A-Za-z][A-Za-z0-9_]{0,31}\z"))
   throw new InvalidOperationException("请输入草稿中的 RAPID jointtarget 名称。");
  string six=String.Join("[ \t]*,[ \t]*",Enumerable.Repeat(NumberPattern,6));
  var regex=new Regex(@"^[ \t]*(?:LOCAL[ \t]+|TASK[ \t]+)?(?:CONST|VAR|PERS)[ \t]+jointtarget[ \t]+"+
   Regex.Escape(target)+@"[ \t]*:=[ \t]*\[[ \t]*\[[ \t]*(?<axes>"+six+@")[ \t]*\][ \t]*,[ \t]*\[[ \t]*(?<ext>"+six+@")[ \t]*\][ \t]*\][ \t]*;",
   RegexOptions.IgnoreCase|RegexOptions.Multiline|RegexOptions.CultureInvariant);
  var matches=regex.Matches(draft);
  if(matches.Count!=1)throw new InvalidOperationException("草稿中需要一个同名、单行且含完整数值的 jointtarget。");
  if(matches[0].Groups["ext"].Value.Split(',').Any(value=>Double.Parse(value,CultureInfo.InvariantCulture)!=9e9))
   throw new InvalidOperationException("该点包含外部轴，当前采样只有六轴数据。");
  return ReplaceGroup(draft,matches[0].Groups["axes"],String.Join(",",values.Select(value=>value.ToString("0.######",CultureInfo.InvariantCulture))));
 }

 static string UpdateInform(string draft,string target,double[] values,int tool){
  if(!Regex.IsMatch(target,@"\AC\d{5}\z"))throw new InvalidOperationException("请输入 JBI 位置编号，例如 C00000。");
  if(values.Any(value=>value!=Math.Truncate(value)||value<Int32.MinValue||value>Int32.MaxValue))
   throw new InvalidOperationException("脉冲值必须为控制器整数。");
  var sections=Regex.Match(draft,@"^//POS[ \t]*\r?\n(?<pos>[\s\S]*?)^//INST[ \t]*\r?$",RegexOptions.Multiline);
  if(!sections.Success)throw new InvalidOperationException("无法识别 JBI 的位置段。");
  var pos=sections.Groups["pos"];
  if(!Regex.IsMatch(pos.Value,@"^///POSTYPE[ \t]+PULSE[ \t]*\r?$",RegexOptions.Multiline)||
      Regex.IsMatch(pos.Value,@"^///POSTYPE[ \t]+(?!PULSE[ \t]*\r?$)",RegexOptions.Multiline))
   throw new InvalidOperationException("当前定点更新支持单组 PULSE JBI 作业。");
  var tools=Regex.Matches(pos.Value,@"^///TOOL[ \t]+(?<id>\d+)[ \t]*\r?$",RegexOptions.Multiline);
  if(tools.Count!=1||tools[0].Groups["id"].Value.TrimStart('0')!=tool.ToString(CultureInfo.InvariantCulture).TrimStart('0'))
   throw new InvalidOperationException("控制器采样的工具号与作业位置段不一致。");
  var group=Regex.Matches(draft.Substring(sections.Index+sections.Length),@"^///GROUP\d+[ \t]+([^\r\n]+)",RegexOptions.Multiline);
  if(group.Count!=1||group[0].Groups[1].Value.Trim()!="RB1")
   throw new InvalidOperationException("当前作业不是单一 RB1 控制组。");
  var matches=Regex.Matches(pos.Value,@"^"+target+@"[ \t]*=[ \t]*(?<axes>[-+]?\d+(?:[ \t]*,[ \t]*[-+]?\d+){5})[ \t]*\r?$",RegexOptions.Multiline);
  if(matches.Count!=1)throw new InvalidOperationException("该编号需要在位置段内对应唯一的六轴脉冲点。");
  var updated=ReplaceGroup(pos.Value,matches[0].Groups["axes"],String.Join(",",values.Select(value=>value.ToString("0",CultureInfo.InvariantCulture))));
  return ReplaceGroup(draft,pos,updated);
 }

 static string ReplaceGroup(string source,Group group,string value){
  return source.Substring(0,group.Index)+value+source.Substring(group.Index+group.Length);
 }
}
}
