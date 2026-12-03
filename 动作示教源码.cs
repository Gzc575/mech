using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Windows.Controls;

namespace MechMindExportTool {
public class TeachingSignal : INotifyPropertyChanged {
 public event PropertyChangedEventHandler PropertyChanged;
 public bool Use{get;set;}public string Kind{get;set;}public int Port{get;set;}public int Before{get;set;}
 public int Value{get;set;}public int Current{get;private set;}public int Changes{get;private set;}public string Address{get;set;}
 public void Observe(int value){Current=value;Changes++;var h=PropertyChanged;if(h!=null)foreach(var p in new[]{"Current","Changes"})h(this,new PropertyChangedEventArgs(p));}
}
public class LearnedAction {
 public string name{get;set;}public string context{get;set;}public string port_space{get;set;}
 public List<Signal> outputs{get;set;}public List<Signal> inputs{get;set;}public string source{get;set;}
}
public partial class Tool {
 readonly ObservableCollection<TeachingSignal> teachingSignals=new ObservableCollection<TeachingSignal>();
 readonly List<LearnedAction> learnedActions=new List<LearnedAction>(),flowFeedback=new List<LearnedAction>();
 readonly Dictionary<int,List<LearnedAction>> actionCache=new Dictionary<int,List<LearnedAction>>();
 static readonly List<LearnedAction> noActions=new List<LearnedAction>();int actionVersion,cachedActionVersion=-1;string cachedActionContext;
 Dictionary<string,object> panelSnapshot;Dictionary<string,int> teachingPrevious=new Dictionary<string,int>();bool observing;
 string PanelContext{get{return panelPortSpace+"|"+numberingPath;}}
 string TeachingFile{get{return Path.Combine(settingsFolder,"io_teaching.json");}}
 readonly Dictionary<int,string> observedDi=new Dictionary<int,string>();HashSet<int> observedForDo=new HashSet<int>();
 Dictionary<string,int> actionPrevious=new Dictionary<string,int>(),actionBaseline=new Dictionary<string,int>();DateTime actionStarted;
 readonly List<int> observationDoOrder=new List<int>();
 bool pendingManualObservation;
 void BeginActionObservation(IEnumerable<int> ports,bool manual=false){
  if(manual&&(actionCapture==null||actionCapture.Complete||actionCapture.Cancelled)&&!running){ArchiveManualObservation();ResetActionObservation();}
  if(!actionObservationActive){observedDi.Clear();actionTransitionPaths.Clear();actionStarted=DateTime.Now;actionBaseline=panelSnapshot==null?new Dictionary<string,int>():SnapshotBits(panelSnapshot);actionPrevious=new Dictionary<string,int>(actionBaseline);actionObservationActive=true;}
  if(manual)lastFinishedCapture=null;
  foreach(int p in ports){observedForDo.Add(p);if(!observationDoOrder.Contains(p))observationDoOrder.Add(p);}
  pendingManualObservation=manual;
 }
 void ObserveActionFeedback(Dictionary<string,object> ev){
  var now=SnapshotBits(ev);
  if(panelSnapshot!=null){
   var previous=SnapshotBits(panelSnapshot);
   var changed=now.Where(p=>p.Key.StartsWith("DO:")&&previous.ContainsKey(p.Key)&&previous[p.Key]!=p.Value).Select(p=>int.Parse(p.Key.Substring(3))).ToList();
   if(changed.Count>0){if(actionCapture!=null&&actionCapture.Complete&&!actionCapture.Cancelled&&recognitionStep==null&&(actionCapture.Required.Count==0||changed.Any(actionCapture.Required.Contains)))StartActionCapture(null,null);
    if(!pendingManualObservation&&!running&&(actionCapture==null||actionCapture.Complete||actionCapture.Cancelled)){ArchiveManualObservation();ResetActionObservation();}BeginActionObservation(changed);
    pendingManualObservation=false;
   }
  }
  if(actionObservationActive){
   foreach(var p in now.Where(p=>p.Key.StartsWith("DI:"))){int before;
    if(actionPrevious.TryGetValue(p.Key,out before)&&before!=p.Value){int port=int.Parse(p.Key.Substring(3));List<int> path;if(!actionTransitionPaths.TryGetValue(port,out path))actionTransitionPaths[port]=path=new List<int>{before};path.Add(p.Value);observedDi[port]="DI"+port+"："+string.Join(" → ",path.Skip(Math.Max(0,path.Count-2)))+"（用时 "+Math.Max(0,(DateTime.Now-actionStarted).TotalSeconds).ToString("0.00")+" s）";var channel=diChannels.FirstOrDefault(c=>c.Port==port);if(channel!=null)channel.Round(true,string.Join(" → ",path.Skip(Math.Max(0,path.Count-2))));}
   }
   actionPrevious=now;
  }
 }
 void ArchiveManualObservation(){if(observationDoOrder.Count==0)return;var lines=new List<string>{"DO "+string.Join("、",observationDoOrder)};foreach(var path in actionTransitionPaths)lines.Add(DiLabel(path.Key)+"："+string.Join(" → ",path.Value));stepCaptureHistory.Insert(0,actionStarted.ToString("HH:mm:ss.fff")+"  "+string.Join("\n",lines));while(stepCaptureHistory.Count>100)stepCaptureHistory.RemoveAt(stepCaptureHistory.Count-1);}
 string ObservedFeedbackText(){if(actionCapture!=null&&!actionCapture.Cancelled)return CaptureSummary();var functional=FunctionalFeedback();if(functional!=null)return functional;return observedForDo.Count==0?"操作 DO 后，这里自动列出观察到的 DI 变化。":
  "本次 DO："+string.Join("；",observationDoOrder.Select(p=>"DO"+p+(observationDoOrder.Count==1&&DisplayOutputName(p).Length>0?" · "+DisplayOutputName(p):"")+"="+(panelSnapshot!=null&&SnapshotBits(panelSnapshot).ContainsKey("DO:"+p)?SnapshotBits(panelSnapshot)["DO:"+p].ToString():"—")))+"\n"+(observedDi.Count==0?"尚未观察到 DI 变化":string.Join("\n",observedDi.OrderBy(p=>p.Key).Select(p=>DiLabel(p.Key)+p.Value.Substring(("DI"+p.Key).Length)+" · 当前 "+InputState(new Signal{port=p.Key}))))+"";}
 public static bool SnapshotPortValid(Dictionary<string,object> ev,bool output,int port){return GzcIoValidity.Valid(ev,output,port);}
 void InitIoTeaching(){
  I<DataGrid>("TeachingSignals").ItemsSource=teachingSignals;
  Click(io,"BeginTeaching",BeginTeaching);Click(io,"FinishTeaching",FinishTeaching);Click(io,"SaveTeaching",SaveTeaching);
  try{
   foreach(var row in Json.Rows(Json.Value(Json.Read(File.ReadAllText(TeachingFile)),"actions")))
    learnedActions.Add(new LearnedAction{name=Json.Str(row,"name"),context=Json.Str(row,"context"),port_space=Json.Str(row,"port_space"),source="用户现场示教确认",
     outputs=Json.Rows(Json.Value(row,"outputs")).Select(s=>new Signal{port=(int)Json.Num(s,"port"),value=(int)Json.Num(s,"value")}).ToList(),
     inputs=Json.Rows(Json.Value(row,"inputs")).Select(s=>new Signal{port=(int)Json.Num(s,"port"),value=(int)Json.Num(s,"value")}).ToList()});
  }catch{}
 }
 void OnPanelContextChanged(){
  FinishIoLink(false,"工作站或点位映射已切换");if(ioLinkObserving)EndIoLinkObservation("工作站已切换");
  if(actionCapture!=null)actionCapture.Cancelled=true;actionCapture=null;recognitionStep=null;recognitionParent=null;if(captureResult!=null)captureResult.Text="";observing=false;panelSnapshot=null;teachingSignals.Clear();teachingPrevious.Clear();flowFeedback.Clear();
  ResetActionObservation();
  foreach(var capture in functionalCaptures)RecordIoRound(capture,"来源改变",capture.SourceContext??MobileContext());FinishManualRound("来源改变");EndIndependentRound("来源改变");functionalCaptures.Clear();independentCapture=null;independentObserving=false;relatedCache.Clear();
  pendingManualObservation=false;
  configuredOutputNames.Clear();actionVersion++;
  I<TextBlock>("TeachingStatus").Text="填写动作名称，开始观察后，在原软件或设备上操作一次。";
 }
 Dictionary<string,int> SnapshotBits(Dictionary<string,object> ev){
  var cached=CachedSnapshotBits(ev);if(cached!=null)return cached;
  var result=new Dictionary<string,int>();
  foreach(bool output in new[]{true,false}){
   int length=(int)Json.Num(ev,output?"do_length":"di_length");var word=BigInteger.Parse(Json.Str(ev,output?"do":"di","0"));
   var numbering=output?doNumbering:diNumbering;
   foreach(int p in numbering.Ports(SignalRange.Everything(),length)){int transport=numbering.Resolve(p,length);if(transport>=0&&SnapshotPortValid(ev,output,transport))result[(output?"DO":"DI")+":"+p]=(int)((word>>transport)&BigInteger.One);}
  }
  StoreSnapshotBits(ev,result);return result;
 }
 void BeginTeaching(){
  if(!connected||!ioHealthy||panelSnapshot==null)throw new Exception("请先连接 IO，取得实时信号后再开始观察。");
  if(I<TextBox>("TeachingName").Text.Trim().Length==0)throw new Exception("请填写你准备操作的动作名称，例如夹爪打开。");
  teachingSignals.Clear();teachingPrevious=SnapshotBits(panelSnapshot);observing=true;
  I<TextBlock>("TeachingStatus").Text="正在观察。现在由你在原软件或设备上操作；本工具不会试发任何 DO。操作完成后点“结束观察”。";
  UpdateTeachingButtons();
 }
 void FinishTeaching(){observing=false;I<TextBlock>("TeachingStatus").Text="观察已结束。勾选属于本动作的 DO；DI 可选。核对“动作值”后保存。";UpdateTeachingButtons();}
 void SaveTeaching(){
  if(observing)throw new Exception("请先结束观察，再核对并保存。");
  I<DataGrid>("TeachingSignals").CommitEdit(DataGridEditingUnit.Cell,true);I<DataGrid>("TeachingSignals").CommitEdit(DataGridEditingUnit.Row,true);
  var rows=teachingSignals.Where(s=>s.Use).ToList();
  if(!rows.Any(s=>s.Kind=="DO"))throw new Exception("请勾选这次动作对应的 DO；其他同时变化的信号无需勾选。");
  if(rows.Any(s=>s.Value!=0&&s.Value!=1))throw new Exception("动作值只能是 0 或 1。");
  var name=I<TextBox>("TeachingName").Text.Trim();if(name.Length==0)throw new Exception("请填写动作名称。");
  var action=new LearnedAction{name=name,context=PanelContext,port_space=panelPortSpace,source="用户现场示教确认",
   outputs=rows.Where(s=>s.Kind=="DO").Select(s=>new Signal{port=s.Port,value=s.Value}).ToList(),
   inputs=rows.Where(s=>s.Kind=="DI").Select(s=>new Signal{port=s.Port,value=s.Value}).ToList()};
  var next=learnedActions.Where(a=>a.context!=PanelContext||a.name!=name).Concat(new[]{action}).ToList();
  Directory.CreateDirectory(settingsFolder);File.WriteAllText(TeachingFile,Json.Write(new{actions=next}),new UTF8Encoding(false));
  learnedActions.Clear();learnedActions.AddRange(next);actionVersion++;UpdatePanelFeedback();
  I<TextBlock>("TeachingStatus").Text="已保存“"+name+"”："+string.Join("；",action.outputs.Select(s=>"DO"+s.port+"="+s.value))+"。实时卡片会显示动作名称及你确认的 DI。";
 }
 void UpdateIoTeaching(Dictionary<string,object> ev){
  ObserveActionFeedback(ev);
  panelSnapshot=ev;
  if(observing){
   var now=SnapshotBits(ev);
   foreach(var item in now){
    int previous;
    if(teachingPrevious.TryGetValue(item.Key,out previous)&&previous!=item.Value){
     var parts=item.Key.Split(':');int port=int.Parse(parts[1]);var row=teachingSignals.FirstOrDefault(s=>s.Kind==parts[0]&&s.Port==port);
     if(row==null){var numbering=parts[0]=="DO"?doNumbering:diNumbering;row=new TeachingSignal{Kind=parts[0],Port=port,Before=previous,Value=item.Value,Address=numbering.Address(parts[0],port,parts[0]=="DO"?doLength:diLength)};teachingSignals.Add(row);}
     row.Observe(item.Value);
    }
   }
   teachingPrevious=now;
   I<TextBlock>("TeachingStatus").Text="正在观察 · 已发现 "+teachingSignals.Count(s=>s.Kind=="DO")+" 个 DO、"+teachingSignals.Count(s=>s.Kind=="DI")+" 个 DI 变化。操作完成后结束观察，再勾选确认。";
  }
  UpdateTeachingButtons();
 }
 void UpdateTeachingButtons(){
  I<Button>("BeginTeaching").IsEnabled=connected&&ioHealthy&&!observing;
  I<Button>("FinishTeaching").IsEnabled=observing;
  I<Button>("SaveTeaching").IsEnabled=!observing&&teachingSignals.Any(s=>s.Kind=="DO");
  I<TextBox>("TeachingName").IsEnabled=!observing;
 }
 void ReadPanelRelations(Dictionary<string,object> ev){
  flowFeedback.Clear();
  configuredOutputNames.Clear();var defaults=Json.Value(ev,"output_names") as Dictionary<string,object>;
  if(defaults!=null)foreach(var pair in defaults){int port;if(int.TryParse(pair.Key,out port))configuredOutputNames[port]=Convert.ToString(pair.Value);}
  foreach(var r in Json.Rows(Json.Value(ev,"relations"))){
   try{flowFeedback.Add(new LearnedAction{name=Json.Str(r,"name"),context=PanelContext,port_space="workstation",outputs=Step.ParseSignals(Json.Str(r,"do")),inputs=Step.ParseSignals(Json.Str(r,"di")),source="原 Viz 流程配置"});}catch{}
  }
  actionVersion++;UpdatePanelFeedback();
 }
 IEnumerable<LearnedAction> ActionsFor(int port){
  if(cachedActionVersion!=actionVersion||cachedActionContext!=PanelContext){
   actionCache.Clear();foreach(var action in learnedActions.Concat(flowFeedback).Where(a=>a.context==PanelContext&&a.port_space==panelPortSpace))foreach(var signal in action.outputs){List<LearnedAction> list;if(!actionCache.TryGetValue(signal.port,out list))actionCache[signal.port]=list=new List<LearnedAction>();list.Add(action);}
   cachedActionVersion=actionVersion;cachedActionContext=PanelContext;
  }
  List<LearnedAction> actions;return actionCache.TryGetValue(port,out actions)?actions:noActions;
 }
 string InputState(Signal s){
  int transport=diNumbering.Resolve(s.port,diLength);
  if(!ioHealthy||panelSnapshot==null||transport<0||!SnapshotPortValid(panelSnapshot,false,transport))return "DI"+s.port+"=—";
  return "DI"+s.port+"="+(int)((lastDi>>transport)&BigInteger.One);
 }
 string FeedbackFor(int port,bool detailed){
  var actions=ActionsFor(port).ToList();
  if(actions.Count==0)return detailed?"尚未记录此 DO 的动作名称或 DI。可用“动作示教”，在原软件操作一次后观察变化并确认。":"反馈尚未记录";
  return string.Join(detailed?"\n\n":" · ",actions.Select(a=>detailed?
   a.name+"（"+a.source+"）\n动作："+string.Join("；",a.outputs.Select(s=>"DO"+s.port+"="+s.value))+"\n反馈："+(a.inputs.Count==0?"尚未确认 DI":string.Join("；",a.inputs.Select(s=>InputState(s)+"，目标 "+s.value))):
   a.inputs.Count==0?"未确认 DI":string.Join(" / ",a.inputs.Select(InputState))));
 }
 void UpdatePanelFeedback(){
  if(ioRefreshDepth>0){ioFeedbackPending=true;return;}
  foreach(var ch in doChannels.Concat(homeDo).Distinct())ch.Feedback(OutputName(ch.Port),observedForDo.Contains(ch.Port)&&observedDi.Count>0?string.Join(" / ",observedDi.Keys.OrderBy(p=>p).Select(p=>InputState(new Signal{port=p}))):FeedbackFor(ch.Port,false));
  I<TextBlock>("ObservedFeedback").Text=ObservedFeedbackText();
  UpdateQuickActions();
  if(selectedChannel!=null)UpdateSignalDetail();
 }
}
}
