using System;using System.Collections.Generic;using System.Linq;using System.Windows;using System.Windows.Controls;using System.Windows.Media.Media3D;
namespace MechMindExportTool {
public sealed class GzcDisplayPose {
 public Point3D Position;public Quaternion Rotation;
 public GzcDisplayPose(double[] pose){Position=new Point3D(pose[0],pose[1],pose[2]);Rotation=new Quaternion(pose[4],pose[5],pose[6],pose[3]);Rotation.Normalize();}
 public static GzcDisplayPose From(Matrix3D m){return new GzcDisplayPose(CorrectionMath.Pose(new double[,]{{m.M11,m.M21,m.M31,m.OffsetX},{m.M12,m.M22,m.M32,m.OffsetY},{m.M13,m.M23,m.M33,m.OffsetZ},{0,0,0,1}}));}
 public Matrix3D Matrix(){var m=Matrix3D.Identity;m.Rotate(Rotation);m.Translate(new Vector3D(Position.X,Position.Y,Position.Z));return m;}
 public double[] Pose(){return new[]{Position.X,Position.Y,Position.Z,Rotation.W,Rotation.X,Rotation.Y,Rotation.Z};}
 public static GzcDisplayPose Blend(GzcDisplayPose a,GzcDisplayPose b,double amount){amount=Math.Max(0,Math.Min(1,amount));var point=a.Position+(b.Position-a.Position)*amount;var q=Quaternion.Slerp(a.Rotation,b.Rotation,amount,true);return new GzcDisplayPose(new[]{point.X,point.Y,point.Z,q.W,q.X,q.Y,q.Z});}
}
public partial class GzcVizLiveLayer {
 sealed class DisplayFrame{public double Time;public Dictionary<string,GzcDisplayPose> Poses;public GzcDisplayPose Tcp;}
 readonly List<DisplayFrame> displayFrames=new List<DisplayFrame>();int meshRevision,lastDisplayRevision=-1;public double[] DisplayTcp{get;private set;}
 public int BufferedDisplayFrames{get{return displayFrames.Count;}}
 public void ClearDisplayBuffer(){displayFrames.Clear();DisplayTcp=null;}
 public void Receive(Dictionary<string,object> frame,double now,bool smooth,double delay){
  if(displayFrames.Count>0&&now<=displayFrames.Last().Time)return;Apply(frame);if(lastDisplayRevision!=meshRevision||displayFrames.Count>0&&now-displayFrames.Last().Time>.5)ClearDisplayBuffer();lastDisplayRevision=meshRevision;
  var g=Json.Value(frame,"geometry") as Dictionary<string,object>;var tcp=Tool.LiveNumbers(Json.Value(g,"tcp_pose"));var sample=new DisplayFrame{Time=now,Poses=Models.ToDictionary(k=>k.Key,k=>GzcDisplayPose.From(k.Value.Transform.Value)),Tcp=tcp.Length==7?new GzcDisplayPose(tcp):null};
  // Compact frames omit unchanged metadata. Retain its last true transform, never
  // capture an intermediate displayed pose as the next source measurement.
  if(displayFrames.Count>0&&!frame.ContainsKey("scene_objects"))foreach(var pose in displayFrames.Last().Poses.Where(k=>k.Key.StartsWith("scene:")))if(sample.Poses.ContainsKey(pose.Key))sample.Poses[pose.Key]=pose.Value;
  if(displayFrames.Count>0&&now<=displayFrames.Last().Time)return;displayFrames.Add(sample);while(displayFrames.Count>32)displayFrames.RemoveAt(0);RenderDisplay(now,smooth,delay);
 }
 public bool RenderDisplay(double now,bool smooth,double delay){
  if(displayFrames.Count==0)return false;bool changed=false;var last=displayFrames.Last();double time=smooth?now-Math.Max(0,delay):last.Time;var a=displayFrames[0];var b=a;foreach(var frame in displayFrames){if(frame.Time<=time)a=b=frame;else{b=frame;break;}}double amount=b.Time>a.Time?(time-a.Time)/(b.Time-a.Time):0;
  foreach(var item in b.Poses){GeometryModel3D model;GzcDisplayPose previous;if(!Models.TryGetValue(item.Key,out model))continue;if(!a.Poses.TryGetValue(item.Key,out previous))previous=item.Value;var next=GzcDisplayPose.Blend(previous,item.Value,amount).Matrix();if(GzcMeshBudget.Same(model.Transform.Value,next))continue;changed=true;var transform=model.Transform as MatrixTransform3D;if(transform!=null&&!transform.IsFrozen)transform.Matrix=next;else model.Transform=new MatrixTransform3D(next);}
  var tcp=b.Tcp==null?null:(a.Tcp==null?b.Tcp:GzcDisplayPose.Blend(a.Tcp,b.Tcp,amount)).Pose();if((tcp==null)!=(DisplayTcp==null)||tcp!=null&&(DisplayTcp==null||tcp.Where((v,i)=>Math.Abs(v-DisplayTcp[i])>1e-10).Any()))changed=true;DisplayTcp=tcp;return changed;
 }
}
public partial class Tool {
 bool liveSmoothDisplay=true;double liveDisplayDelayMs=60;long liveLastFrameSequence=-1;
 bool LiveAcceptSequence(Dictionary<string,object> data){if(!data.ContainsKey("sample_sequence"))return true;long sequence=Convert.ToInt64(data["sample_sequence"]);if(sequence<=liveLastFrameSequence)return false;liveLastFrameSequence=sequence;return true;}
 void LiveRenderDisplay(){if(!liveConnected)return;double now=liveClock.Elapsed.TotalSeconds;bool updated=false;if(liveRobot!=null&&LiveRobotShown&&LiveRobotVisible){updated|=liveRobot.RenderDisplay(now,liveSmoothDisplay,liveDisplayDelayMs/1000);}if(liveScene!=null&&LiveSceneShown&&LiveSceneVisible){updated|=liveScene.RenderDisplay(now,liveSmoothDisplay,liveDisplayDelayMs/1000);}if(updated)UpdateToolViews(false);}
 void LiveDisplayOptions(Panel panel){var choice=new CheckBox{Content="平滑实时画面（只影响显示，不改读回值和复制结果）",IsChecked=liveSmoothDisplay,Margin=new Thickness(0,10,0,6)};var delay=SLField(panel,"画面缓冲 ms",liveDisplayDelayMs.ToString(System.Globalization.CultureInfo.InvariantCulture));GzcNumericWheel.Enable(delay,5,0);panel.Children.Add(choice);panel.Children.Add(SLButton("应用画面平滑设置",()=>{double value;if(!Double.TryParse(delay.Text,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out value)||Double.IsNaN(value)||Double.IsInfinity(value)||value<0||value>200)throw new Exception("画面缓冲请填 0～200 ms；建议先用 60 ms。");bool old=liveSmoothDisplay;double previous=liveDisplayDelayMs;try{liveSmoothDisplay=choice.IsChecked==true;liveDisplayDelayMs=value;SaveLivePerformance();}catch{liveSmoothDisplay=old;liveDisplayDelayMs=previous;throw;}if(liveRobot!=null)liveRobot.ClearDisplayBuffer();if(liveScene!=null)liveScene.ClearDisplayBuffer();}));panel.Children.Add(SLText("建议先用 30 次/秒同步、60 ms 画面缓冲。画面在已到达的两帧之间插值，会稍晚显示；没有新帧时停在最后姿态，不预测机器人下一步。关闭平滑可直接显示每次读回。"));}
}}
