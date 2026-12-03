using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Controls;

namespace MechMindExportTool {
public class DiCapture {
 public readonly List<GzcDiEdge> Edges=new List<GzcDiEdge>();public bool Incomplete;readonly System.Diagnostics.Stopwatch clock=System.Diagnostics.Stopwatch.StartNew();
 public string Id,Name,SourceContext;public DateTime Started=DateTime.Now;public Dictionary<int,string> CapturedLabels=new Dictionary<int,string>();
 public Dictionary<string,int> Previous;public Dictionary<int,List<int>> Changes=new Dictionary<int,List<int>>();public Dictionary<int,double> Times=new Dictionary<int,double>();public HashSet<int> Outputs=new HashSet<int>();public Dictionary<int,int> Targets=new Dictionary<int,int>();
 readonly Dictionary<int,string> formattedPaths=new Dictionary<int,string>();
 public DiCapture(string name,string id,Dictionary<string,int> initial){Name=name;Id=id;Previous=new Dictionary<string,int>(initial);}
 public void Observe(Dictionary<string,int> now){if(Previous.Keys.Any(k=>k.StartsWith("DI:")&&!now.ContainsKey(k)))Incomplete=true;foreach(var p in now){int before;if(!Previous.TryGetValue(p.Key,out before)||before==p.Value)continue;int port=int.Parse(p.Key.Substring(3));if(p.Key.StartsWith("DO:")){Outputs.Add(port);continue;}List<int> path;if(!Changes.TryGetValue(port,out path))Changes[port]=path=new List<int>{before};path.Add(p.Value);formattedPaths.Remove(port);Times[port]=clock.Elapsed.TotalSeconds;if(Edges.Count<5000)Edges.Add(new GzcDiEdge{Port=port,Before=before,Value=p.Value,Seconds=Times[port]});else Incomplete=true;}Previous=new Dictionary<string,int>(now);}
 public string FormatPath(int port){
  string text;
  if(!formattedPaths.TryGetValue(port,out text))formattedPaths[port]=text=string.Join(" → ",Changes[port]);
  return text;
 }
 public string FormatChanges(Func<int,string> label){
  return string.Join("\n",Changes.Keys.OrderBy(port=>port).Select(port=>label(port)+" · "+FormatPath(port)));
 }
 public string Format(Dictionary<string,int> current,bool full=true,Func<int,string> label=null){var lines=new List<string>{Name};if(Outputs.Count>0)lines.Add("本步 DO："+string.Join("；",Outputs.OrderBy(x=>x).Select(p=>"DO"+p+(Targets.ContainsKey(p)?" 目标 "+Targets[p]:"")+" · 当前 "+(current.ContainsKey("DO:"+p)?current["DO:"+p].ToString():"—"))));foreach(var pair in Changes.OrderBy(p=>p.Key)){string value=current.ContainsKey("DI:"+pair.Key)?current["DI:"+pair.Key].ToString():"—";var path=pair.Value;string transition=full?FormatPath(pair.Key):path[path.Count-2]+" → "+path[path.Count-1];lines.Add((label==null?"DI"+pair.Key:label(pair.Key))+"："+transition+"（本步后 "+Times[pair.Key].ToString("0.00")+" s） · 当前 DI"+pair.Key+"="+value);}if(Changes.Count==0)lines.Add("尚未观察到 DI 变化");lines.Add("变化仅作候选，不自动认定为动作反馈。");return string.Join("\n",lines);}
}
public partial class Tool {
 bool actionObservationActive;
 readonly Dictionary<int,List<int>> actionTransitionPaths=new Dictionary<int,List<int>>();
 readonly Stack<DiCapture> functionalCaptures=new Stack<DiCapture>();DiCapture lastFinishedCapture,independentCapture;
 readonly ObservableCollection<string> stepCaptureHistory=new ObservableCollection<string>();
 void ResetActionObservation(){FinishManualRound("观察结束");observedForDo.Clear();observedDi.Clear();actionPrevious=new Dictionary<string,int>();actionBaseline=new Dictionary<string,int>();actionTransitionPaths.Clear();observationDoOrder.Clear();actionObservationActive=false;lastFinishedCapture=null;foreach(var ch in diChannels.Concat(homeDi).Distinct())ch.Round(false,"");}
 void BeginStepObservation(string name,string id){var initial=panelSnapshot==null?new Dictionary<string,int>():SnapshotBits(panelSnapshot);functionalCaptures.Push(new DiCapture(name,id,initial){SourceContext=MobileContext()});lastFinishedCapture=null;foreach(var ch in diChannels.Concat(homeDi).Distinct())ch.Round(false,"");}
 void EndStepObservation(string id){if(functionalCaptures.Count==0||functionalCaptures.Peek().Id!=id)return;var finished=functionalCaptures.Pop();lastFinishedCapture=finished;if(!id.StartsWith("link_"))RecordIoRound(finished,"步骤结束",finished.SourceContext??MobileContext());var current=panelSnapshot==null?new Dictionary<string,int>():SnapshotBits(panelSnapshot);stepCaptureHistory.Insert(0,finished.Started.ToString("HH:mm:ss.fff")+"  "+finished.Format(current,true,DiLabel));UpdatePanelFeedback();}
 void BeginIndependentDi(){if(!connected||!ioHealthy||panelSnapshot==null)throw new Exception("先连接 IO，取得有效 DI 读回。");EndIndependentRound("重新开始观察");independentCapture=new DiCapture("独立 DI 观察","independent",SnapshotBits(panelSnapshot)){SourceContext=MobileContext()};independentObserving=true;I<TextBlock>("IndependentStatus").Text="正在只读观察。可手动触发传感器，所有变化的 DI 都会记录。";I<TextBlock>("IndependentFeedback").Text=independentCapture.Format(SnapshotBits(panelSnapshot),false,DiLabel);UpdateExperienceAvailability();RefreshIoOverviewFeedback();}
 void UpdateIndependentDi(Dictionary<string,object> ev){var now=SnapshotBits(ev);foreach(var capture in functionalCaptures)capture.Observe(now);if(independentObserving&&independentCapture!=null){if(independentCapture.SourceContext==MobileContext())independentCapture.Observe(now);else EndIndependentRound("IO 来源已变化");}if(independentCapture!=null)I<TextBlock>("IndependentFeedback").Text=independentCapture.Format(now,false,DiLabel);var shown=functionalCaptures.Count>0?functionalCaptures.Peek():lastFinishedCapture;foreach(var channel in diChannels.Concat(homeDi).Distinct()){List<int> path=null;if(shown!=null)shown.Changes.TryGetValue(channel.Port,out path);if(path==null&&independentObserving&&independentCapture!=null)independentCapture.Changes.TryGetValue(channel.Port,out path);if(path!=null)channel.Round(true,string.Join(" → ",path.Skip(Math.Max(0,path.Count-2))));}UpdatePanelFeedback();RefreshIoOverviewFeedback();}
 string FunctionalFeedback(){var shown=functionalCaptures.Count>0?functionalCaptures.Peek():lastFinishedCapture;if(shown==null)return null;var current=panelSnapshot==null?new Dictionary<string,int>():SnapshotBits(panelSnapshot);return shown.Format(current,false,DiLabel);}
}
}
