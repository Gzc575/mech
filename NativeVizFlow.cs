using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows.Media.Media3D;

namespace MechMindExportTool {
public partial class Tool {
 internal static string CompileVizFlow(NbArm arm,double[] start,Dictionary<string,object> batch,bool down,int outputPort=-1,int activeBit=1,bool held=false){
  var output=new StringBuilder("GLOBAL PROC GZC_VizFlow()\r\n    VAR jointtarget targetAxes;\r\n    VAR int flowStep;\r\n    // GZC OFFLINE PREVIEW ONLY\r\n    RETURN;\r\n");
  output.AppendLine("    // Viz "+Json.Str(batch,"digest")+" | Vision snapshot | OFFLINE ONLY");
  var seed=start;
  Matrix3D previous=arm.Frames(seed)[8],grip=Matrix3D.Identity;
  if(held&&down)grip=NbArm.R(new Vector3D(1,0,0),Math.PI);
  foreach(var node in Json.Rows(batch["flow"])){
   string kind=Json.Str(node,"kind");
   string id=Json.Num(node,"id").ToString("0");
   string label=("Viz "+id+" "+Json.Str(node,"name")+" "+Json.Str(node,"detail")).Replace("\n"," ").Replace("\r"," ").TrimEnd();
   try{
    if(kind=="set_do"||kind=="check_di"){
     foreach(var value in Json.Rows(node["signals"]))
      output.AppendLine(new SimSignal{op=kind=="set_do"?"DO":"DI",port=(int)Json.Num(value,"port"),bit=Json.Bool(value,"value")?1:0,ms=(int)Json.Num(node,"timeout")}.Encode());
     continue;
    }
    bool wasHeld=held;
    Matrix3D target;
    if(Json.Bool(node,"vision")){
     var raw=NbArm.Pose(node["target"]);
     target=down&&!Json.Bool(node,"tcpResult")?NbArm.R(new Vector3D(1,0,0),Math.PI)*raw:raw;
     target.OffsetZ+=Json.Num(node,"z");
     if(kind=="visual_move"){
      grip=down?NbArm.R(new Vector3D(1,0,0),Math.PI):Matrix3D.Identity;
      held=true;
     }
    }else if(kind=="relative_move"){
     target=previous;
     target.OffsetZ=(Json.Bool(node,"absolute")?0:target.OffsetZ)+Json.Num(node,"z");
    }else if(kind=="move"){
     target=NbArm.Pose(node["target"]);
     if(Json.Bool(node,"objectTarget")){
      if(!held)throw new Exception("没有已抓取工件的 TCP 关系。");
      target=grip*target;
     }
    }else{
     output.AppendLine("    flowStep="+id+"; // "+label+(node.ContainsKey("port")?" → "+Json.Num(node,"port"):""));
     continue;
    }
    seed=arm.Solve(target,seed,wasHeld);
    SimMove.Append(output,seed,label+(Json.Num(node,"motion")==1?" [L]":""));
    previous=target;
    if(kind=="visual_move")output.AppendLine(new SimSignal{op="GRAB",port=outputPort,bit=activeBit,grip=SimSignal.Six(SimSignal.XYZ(grip))}.Encode());
    if(Json.Num(node,"place")==2){
     held=false;
     output.AppendLine(new SimSignal{op="DROP",port=outputPort,bit=1-activeBit}.Encode());
    }
   }catch(Exception e){throw new Exception(label+" · "+e.Message);}
  }
  return output.AppendLine("ENDPROC").ToString();
 }
}
}
