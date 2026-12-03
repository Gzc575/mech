using System;using System.Collections.Generic;using System.Collections.ObjectModel;using System.Linq;using System.Windows;using System.Windows.Controls;using System.Windows.Data;using System.Windows.Media;
namespace MechMindExportTool {public partial class Tool {
 DiCapture ioTrialCapture;bool ioTrialObserving;double ioTrialDeadline;string ioTrialScope="",ioTrialState="尚未测试";readonly ObservableCollection<IoChannel> ioTrialDiCards=new ObservableCollection<IoChannel>();readonly List<Action> ioTrialViews=new List<Action>();
 string MobileTestIoOutput(Dictionary<string,object> command){double port=Json.Num(command,"port",Double.NaN),expected=Json.Num(command,"expected",Double.NaN);if(Double.IsNaN(port)||port<0||port>Int32.MaxValue||port!=Math.Floor(port)||(expected!=0&&expected!=1))throw new Exception("DO 编号或当前值无效。");TestIoLinkOutput((int)port,(int)expected,Json.Str(command,"context"),Json.Num(command,"seconds",2));return "已请求单点测试，勾选后才加入联动。";}
 void TestIoLinkOutput(int port,int expected,string context,double seconds){
  RequireExecution();
  if(context!=MobileContext())throw new Exception("IO 来源已变化，请刷新。");
  if(Double.IsNaN(seconds)||Double.IsInfinity(seconds)||seconds<0||seconds>3600)throw new Exception("观察时间无效。");
  var channel=MobileGetChannel(true,port);
  if(!channel.Value.HasValue)throw new Exception("该 DO 没有有效读回。");
  if(channel.Value.Value!=expected)throw new Exception("DO 已变化，请查看最新值后再测试。");
  var baseline=SnapshotBits(panelSnapshot);
  ioTrialStarting=true;try{if(!ToggleChannel(channel))throw new Exception("试点未发送，请查看 IO 状态。");}finally{ioTrialStarting=false;}
  if(ioTrialCapture!=null)RecordIoRound(ioTrialCapture,"下一轮开始",ioTrialScope);ioTrialCapture=new DiCapture("试点 · DO"+port,lastManualRequestId,baseline);
  ioTrialCapture.Outputs.Add(port);
  ioTrialCapture.Targets[port]=1-expected;
  ioTrialScope=ioTrialCapture.SourceContext=MobileContext();
  ioTrialObserving=true;
  ioTrialDeadline=manualClock.Elapsed.TotalSeconds+seconds;
  ioTrialState="观察中";
  ioTrialDiCards.Clear();
  RefreshIoTrial();
 }
 void IoTrialEvent(Dictionary<string,object> ev){
  string type=Json.Str(ev,"type");
  if(ioTrialObserving && ioTrialCapture!=null){
   bool matched=ioTrialCapture.Id==Json.Str(ev,"request_id");
   if(type=="state"||type=="connected")ioTrialCapture.Observe(SnapshotBits(ev));
   else if(matched && (type=="manual_error"||type=="manual_result"&&!Json.Bool(ev,"confirmed")) || type=="error"&&Json.Str(ev,"action")=="manual_toggle"){
    ioTrialObserving=false;ioTrialState="DO 读回未确认";
   }else if(type=="running"){
    ioTrialObserving=false;ioTrialState="已开始下一轮";
   }
  }
  if(type=="disconnected"||type=="io_error"){ioTrialObserving=false;ioTrialState="连接中断";}
  RefreshIoTrial();
 }
 void IoTrialTick(){if(ioTrialObserving&&manualClock.Elapsed.TotalSeconds>=ioTrialDeadline){ioTrialObserving=false;ioTrialState="观察结束";RefreshIoTrial();}}
 void RefreshIoTrial(){if(ioTrialCapture!=null&&!ioTrialObserving)RecordIoRound(ioTrialCapture,ioTrialState,ioTrialScope);if(ioTrialScope.Length>0&&ioTrialScope!=MobileContext()){ioTrialCapture=null;ioTrialObserving=false;ioTrialDiCards.Clear();ioTrialState="IO 来源已变化";ioTrialScope=MobileContext();}var now=ioHealthy&&panelSnapshot!=null?SnapshotBits(panelSnapshot):new Dictionary<string,int>();var ports=ioTrialCapture==null?new int[0]:ioTrialCapture.Changes.Keys.OrderBy(p=>p).ToArray();foreach(var ch in ioTrialDiCards.Where(c=>!ports.Contains(c.Port)).ToArray())ioTrialDiCards.Remove(ch);foreach(var p in ports){var ch=ioTrialDiCards.FirstOrDefault(c=>c.Port==p);if(ch==null){ch=CreateNamedChannel("DI",p,diNumbering.Resolve(p,diLength),diNumbering.Address("DI",p,diLength));ioTrialDiCards.Add(ch);}int value;if(now.TryGetValue("DI:"+p,out value))ch.Sample(value);else ch.Unknown();ch.Round(true,string.Join(" → ",ioTrialCapture.Changes[p].Skip(Math.Max(0,ioTrialCapture.Changes[p].Count-5)))+" · "+ioTrialCapture.Times[p].ToString("0.00")+" s");}foreach(var refresh in ioTrialViews.ToArray())refresh();RefreshIoOverviewFeedback();}
 object MobileIoTrial(){RefreshIoTrial();return new{name=ioTrialCapture==null?"":ioTrialCapture.Name,status=ioTrialState,observing=ioTrialObserving,signals=ioTrialDiCards.Select(c=>new{port=c.Port,name=c.ActionName,value=c.Value,path=ioTrialCapture.Changes[c.Port].ToArray(),seconds=ioTrialCapture.Times[c.Port]}).ToArray()};}

}}
