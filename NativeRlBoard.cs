using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Media.Media3D;

namespace MechMindExportTool {
public partial class Tool {
 bool boardActive;
 StackPanel boardControls;
 Dictionary<string,object> boardHashes;
 string boardLock,boardRunMode;
 Action leaveDevice;

 Action<Dictionary<string,object>> boardEvent;

 void BoardPost(object message){
  if(standardProgramView!=null&&standardProgramView.CoreWebView2!=null)
   standardProgramView.CoreWebView2.PostWebMessageAsJson(Json.Write(message));
 }

 void SetBoard(bool show){
  if(!show&&leaveDevice!=null)leaveDevice();
  var view=standardProgramView;
  if(view==null||rlWorkspaceView==null)return;
  boardActive=show;
  var host=show?programSurface:rlEditorHost;
  if(view.Parent!=host){
   ((Panel)view.Parent).Children.Remove(view);
   host.Children.Add(view);
  }
  rlWorkspaceView.Opacity=show?0:1;
  rlWorkspaceView.IsHitTestVisible=!show;
  rlWorkspaceView.IsEnabled=!show;
  rlWorkspaceView.Focusable=!show;
  BoardPost(new{kind="rl-visibility",show=show});
 }

 static List<object> BoardSequence(Dictionary<string,object> batch,List<SimMove> moves,out int repeat){
  var seq=new List<object>();
  int k=0,n=0;repeat=-1;
  foreach(var node in Json.Rows(batch["flow"])){
   if(n++==(int)Json.Num(batch,"repeat",-1))repeat=seq.Count;
   string kind=Json.Str(node,"kind");
   int id=(int)Json.Num(node,node.ContainsKey("guard_step")?"guard_step":"id");
   string label=(Json.Str(node,"name")+" "+Json.Str(node,"detail")).Trim();
   int count=(kind=="set_do"||kind=="check_di")?Json.Rows(node["signals"]).Count:1;
   for(int i=0;i<count;i++){
    var move=moves[k++];
    seq.Add(new object[]{id,label,move.Logic?null:move.q.Select(x=>x*NbArm.D).ToArray(),kind});
   }
   if(kind=="visual_move"||Json.Num(node,"place")==2){
    var grip=moves[k++].signal;
    if(grip==null)throw new Exception("缺少夹具动作。");
    seq.Add(new object[]{id,grip.op,null,"grip"});
   }
  }
  if(k!=moves.Count)throw new Exception("流程与仿真程序不一致。");
  return seq;
 }

 static object BoardData(string project,GzcVizLiveLayer layer,NbArm arm,Dictionary<string,object> batch,
  List<SimMove> moves,Dictionary<string,object> result,bool down,out string mesh){
  if(Json.Str(result,"digest")!=Json.Str(batch,"digest"))throw new Exception("Viz 版本不一致。");
  int repeat;
  var seq=BoardSequence(batch,moves,out repeat);
  List<object> traversal=null;
  string traversalError=Json.Str(batch,"traverseError");
  if(batch.ContainsKey("traverse")){
   try{
    var data=(Dictionary<string,object>)batch["traverse"];
    data["digest"]=batch["digest"];int ignored;
    var all=SimMove.Parse(CompileVizFlow(arm,arm.q,data,down),arm);
    traversal=BoardSequence(data,all,out ignored);
   }catch(Exception e){traversalError=e.GetBaseException().Message;}
  }
  using(var buffer=new MemoryStream())
  using(var writer=new BinaryWriter(buffer)){
   foreach(var item in layer.Models){
    string key=item.Key;
    bool scene=key.StartsWith("scene:");
    if(!scene&&key!="ee"&&!key.StartsWith("link:"))continue;
    var geometry=(MeshGeometry3D)item.Value.Geometry;
    writer.Write(scene?-1:key=="ee"?7:int.Parse(key.Substring(5)));
    writer.Write(geometry.Positions.Count);writer.Write(geometry.TriangleIndices.Count);
    var transform=item.Value.Transform.Value;
    foreach(var vertex in geometry.Positions){
     var v=scene?transform.Transform(vertex):vertex;
     writer.Write((float)v.X);writer.Write((float)v.Y);writer.Write((float)v.Z);
    }
    foreach(int index in geometry.TriangleIndices)writer.Write(index);
    if(buffer.Length>32000000)throw new Exception("模型过大，请使用原生示教预览。");
   }
   mesh=Convert.ToBase64String(buffer.GetBuffer(),0,(int)buffer.Length);
  }
  var t=arm.tcp;
  return new{project=Path.GetFileName(project),seq=seq,noSnapshot=Json.Bool(batch,"noSnapshot"),repeat=repeat,traversal=traversal,traversalError=traversalError,start=arm.q,limits=new[]{arm.lo,arm.hi},max=arm.jointLimit,
   variants=Json.Value(result,"variants"),vendor=Json.Value(result,"vendor"),digest=result["digest"],jobs=batch["jobs"],locks=arm.locks,source=result["source"],nodes=result["steps"],bindings=result["bindings"],
   tcp=new[]{t.M11,t.M12,t.M13,0,t.M21,t.M22,t.M23,0,t.M31,t.M32,t.M33,0,t.OffsetX,t.OffsetY,t.OffsetZ,1},mesh=mesh};
 }
}
}
