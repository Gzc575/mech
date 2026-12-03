using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace MechMindExportTool {
public sealed class GzcSurfacePickGesture {
 public const double DragThreshold=10;
 Point start;bool eligible,moved;
 public void Begin(Point point,bool control){start=point;eligible=!control;moved=false;}
 public void Move(Point point){if(eligible&&(point-start).Length>DragThreshold)moved=true;}
 public bool End(Point point,bool control){Move(point);bool result=eligible&&!moved&&!control;eligible=false;return result;}
}
// Editable preview. Confirmation always belongs to the exact current pose.
public sealed class GzcSurfaceDraft {
 public GzcSurfaceResult Surface {get;private set;}
 public double[] LocalPose {get;private set;}
 public double[] OutputPose {get;private set;}
 public bool Confirmed {get;private set;}
 public bool CanCopy {get{return Surface!=null&&OutputPose!=null&&Confirmed;}}
 public void Clear(){Surface=null;LocalPose=null;OutputPose=null;Confirmed=false;}
 public void Set(GzcSurfaceResult surface,double[] local,double[] model=null,double[] flange=null){
  Confirmed=false;OutputPose=null;LocalPose=null;Surface=surface;
  if(surface==null)throw new ArgumentException("先选择作用面或作用点。");
  var normalized=CorrectionMath.Pose(CorrectionMath.Matrix(local));
  var output=model==null&&flange==null?normalized:GzcSurfaceGeometry.FlangeTcp(model,flange,normalized);
  LocalPose=normalized;OutputPose=output;
 }
 public void Invalidate(){Confirmed=false;OutputPose=null;}
 public void Confirm(bool value){Confirmed=value&&Surface!=null&&OutputPose!=null;}
}
}
