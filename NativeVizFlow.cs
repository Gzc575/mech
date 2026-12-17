using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows.Media.Media3D;

namespace MechMindExportTool {
public partial class Tool {
 internal static string CompileVizFlow(NbArm arm,double[] start,Dictionary<string,object> batch,bool down){
  var output=new StringBuilder("GLOBAL PROC GZC_VizFlow()\r\n    VAR jointtarget targetAxes;\r\n    VAR int flowStep;\r\n    // GZC OFFLINE PREVIEW ONLY\r\n    RETURN;\r\n");
  output.AppendLine("    // Viz "+Json.Str(batch,"digest")+" | Vision snapshot | OFFLINE ONLY");
  var seed=start;
  Matrix3D previous=arm.Frames(seed)[8],grip=Matrix3D.Identity;
  bool held=false;
  foreach(var node in Json.Rows(batch["flow"])){
   string kind=Json.Str(node,"kind");
   string id=Json.Num(node,"id").ToString("0");
   string label=("Viz "+id+" "+Json.Str(node,"name")+" "+Json.Str(node,"detail")).Replace("\n"," ").Replace("\r"," ").TrimEnd();
   try{
    Matrix3D target;
    if(Json.Bool(node,"vision")){
     var raw=NbArm.Pose(node["target"]);
     target=down?NbArm.R(new Vector3D(1,0,0),Math.PI)*raw:raw;
     target.OffsetZ+=Json.Num(node,"z");
     if(kind=="visual_move"){
      grip=target*NbArm.Inv(raw);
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
    seed=arm.Solve(target,seed);
    SimMove.Append(output,seed,label+(Json.Num(node,"motion")==1?" [L]":""));
    previous=target;
    if(Json.Num(node,"place")==2)held=false;
   }catch(Exception e){throw new Exception(label+" · "+e.Message);}
  }
  return output.AppendLine("ENDPROC").ToString();
 }
}
}
