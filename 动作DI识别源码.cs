using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MechMindExportTool {
// Observation never writes to a PLC. All input is confirmed device snapshots.
public class ActionCapture {
 public string Name;public HashSet<int> Required=new HashSet<int>();public int CountTarget,Count;
 public double TailSeconds;public DateTime? ActionStarted,Deadline;public bool Complete,Cancelled;
 public Dictionary<string,int> Previous;public Dictionary<int,int> Outputs=new Dictionary<int,int>();
 public Dictionary<int,List<int>> Changes=new Dictionary<int,List<int>>();public Dictionary<int,double> Times=new Dictionary<int,double>();public Dictionary<string,int> Final;
 public ActionCapture(string name,Dictionary<string,int> baseline,IEnumerable<int> required,int count,double seconds){Name=name;Previous=new Dictionary<string,int>(baseline);Required=new HashSet<int>(required);CountTarget=count;TailSeconds=seconds;}
 public void Output(int port,int value,DateTime at){if(Complete||Cancelled||Deadline.HasValue||Required.Count>0&&!Required.Contains(port))return;int old;if(Outputs.TryGetValue(port,out old)&&old==value)return;if(!ActionStarted.HasValue)ActionStarted=at;Outputs[port]=value;Count++;if(Required.Count>0?Required.All(Outputs.ContainsKey):Count>=CountTarget)Deadline=at.AddSeconds(TailSeconds);}
 public void Observe(Dictionary<string,int> now,DateTime at){
  if(Complete||Cancelled)return;
  var edges=now.Where(p=>p.Key.StartsWith("DO:")&&Previous.ContainsKey(p.Key)&&Previous[p.Key]!=p.Value).ToArray();
  foreach(var p in edges){int port=int.Parse(p.Key.Substring(3));Output(port,p.Value,at);}
  if(ActionStarted.HasValue)foreach(var p in now.Where(p=>p.Key.StartsWith("DI:")&&Previous.ContainsKey(p.Key)&&Previous[p.Key]!=p.Value)){int port=int.Parse(p.Key.Substring(3));List<int> path;if(!Changes.TryGetValue(port,out path))Changes[port]=path=new List<int>{Previous[p.Key]};path.Add(p.Value);Times[port]=Math.Max(0,(at-ActionStarted.Value).TotalSeconds);}
  Previous=new Dictionary<string,int>(now);Final=new Dictionary<string,int>(now);
  if(!Deadline.HasValue&&ActionStarted.HasValue&&(Required.Count>0?Required.All(Outputs.ContainsKey):Count>=CountTarget))Deadline=at.AddSeconds(TailSeconds);
  if(Deadline.HasValue&&at>=Deadline.Value)Complete=true;
 }
 public string Summary(bool full=false,Dictionary<string,int> current=null,Func<int,string> label=null){var state=current??Final;var lines=new List<string>{Name};if(Outputs.Count>0)lines.Add("DO："+string.Join("；",Outputs.OrderBy(p=>p.Key).Select(p=>p.Key+"="+p.Value)));foreach(var p in Changes.OrderBy(p=>p.Key)){var path=full?p.Value:p.Value.Skip(Math.Max(0,p.Value.Count-2));string value=state!=null&&state.ContainsKey("DI:"+p.Key)?state["DI:"+p.Key].ToString():"—";lines.Add((label==null?"DI"+p.Key:label(p.Key))+"："+string.Join(" → ",path)+" · 用时 "+Times[p.Key].ToString("0.00")+" 秒 · 当前 "+value);}if(Changes.Count==0)lines.Add("尚未检测到 DI 变化");return string.Join("\n",lines);}
 public List<Step> Draft(bool withDi){
  if(!Complete||Cancelled||Outputs.Count==0)throw new Exception("先完成一次有效的动作观察。");
  var rows=new List<Step>{new Step{kind="do",name=Name,port_space="workstation",signals=Outputs.Select(p=>new Signal{port=p.Key,value=p.Value}).OrderBy(p=>p.value).ToList()}};
  if(withDi&&Changes.Count>0){var missing=Changes.Keys.Where(p=>Final==null||!Final.ContainsKey("DI:"+p)).ToArray();if(missing.Length>0)throw new Exception("DI 当前值未知，不能生成等待条件。");rows.Add(new Step{kind="di",name=Name+" · 等待 DI",port_space="workstation",logic="all",timeout=10,signals=Changes.Keys.OrderBy(p=>p).Select(p=>new Signal{port=p,value=Final["DI:"+p]}).ToList()});}return rows;
 }
}
public partial class Tool {
 string actionCaptureSpace="workstation";ActionCapture actionCapture;TextBlock captureStatus,captureResult;RadioButton captureByPorts,captureByCount;TextBox capturePorts,captureCount,captureSeconds,captureName;CheckBox captureAutoDi;Expander captureEditor;
 Step recognitionStep;IList<Step> recognitionParent;bool captureDelivered;
 void InitActionCapture(){
  var parent=I<Button>("NewObservation").Parent as Panel;if(parent!=null)parent.Children.Clear();
  I<Button>("NewObservation").Visibility=Visibility.Collapsed;
  var page=((ScrollViewer)homeTab.Content).Content as Grid;var left=page.Children.OfType<StackPanel>().First();
  var box=BuildCaptureControls();left.Children.Insert(1,Card(box));
  try{var saved=Json.Read(System.IO.File.ReadAllText(ExperienceFile));var definition=Json.Value(saved,"capture") as Dictionary<string,object>;if(definition!=null){captureName.Text=Json.Str(definition,"name","新动作");capturePorts.Text=Json.Str(definition,"ports");captureCount.Text=Json.Str(definition,"count","2");captureSeconds.Text=Json.Str(definition,"seconds","2");captureByCount.IsChecked=Json.Bool(definition,"by_count");captureByPorts.IsChecked=!Json.Bool(definition,"by_count");captureAutoDi.IsChecked=Json.Bool(definition,"auto_di",true);}}catch{}
  foreach(var field in new[]{captureName,capturePorts,captureCount,captureSeconds})field.LostKeyboardFocus+=(sender,eventArgs)=>{try{SaveIoExperience();}catch{}};

  var all=allIoTab.Content as Grid;if(all!=null){var parentArea=all.Children.OfType<Grid>().FirstOrDefault(g=>Grid.GetRow(g)==1);if(parentArea!=null){var panel=(parentArea.Children[0] as ScrollViewer).Content as StackPanel;foreach(var button in panel.Children.OfType<Button>().ToArray())panel.Children.Remove(button);panel.Children.Add(ActionButton("定义一次动作 / 自动识别 DI",()=>{I<TabControl>("Tabs").SelectedItem=homeTab;captureEditor.IsExpanded=true;}));}}
 }
 UIElement BuildCaptureControls(){
  var panel=new StackPanel();panel.Children.Add(Label("动作 DI 识别",true));
  captureStatus=Reg("CaptureStatus",Label("未定义动作：每次 DO 操作自动刷新本次 DI 变化。"));panel.Children.Add(captureStatus);
  captureEditor=Reg("CaptureDefinition",new Expander{Header="定义一次动作",Margin=new Thickness(0,2,0,8)});var config=new StackPanel();
  captureName=Reg("CaptureName",new TextBox{Text="新动作",Padding=new Thickness(7),Margin=new Thickness(0,6,0,8)});config.Children.Add(captureName);
  var mode=new WrapPanel();captureByPorts=Reg("CaptureByPorts",new RadioButton{Content="选定 DO 都操作过",GroupName="capture",IsChecked=true,Margin=new Thickness(0,0,12,8)});captureByCount=Reg("CaptureByCount",new RadioButton{Content="累计操作次数",GroupName="capture"});mode.Children.Add(captureByPorts);mode.Children.Add(captureByCount);config.Children.Add(mode);
  var ports=new WrapPanel();capturePorts=Reg("CapturePorts",new TextBox{Width=160,Padding=new Thickness(7),ToolTip="DO 编号，例如 32,33"});ports.Children.Add(capturePorts);ports.Children.Add(ActionButton("选择 DO",PickCapturePorts));config.Children.Add(ports);
  var timing=new WrapPanel();timing.Children.Add(Label("操作次数"));captureCount=Reg("CaptureCount",new TextBox{Text="2",Width=45,Padding=new Thickness(6),Margin=new Thickness(7,0,12,0)});timing.Children.Add(captureCount);timing.Children.Add(Label("完成后再观察"));captureSeconds=Reg("CaptureSeconds",new TextBox{Text="2",Width=50,Padding=new Thickness(6),Margin=new Thickness(7,0,5,0)});timing.Children.Add(captureSeconds);timing.Children.Add(Label("秒"));config.Children.Add(timing);
  captureAutoDi=Reg("CaptureAutoDi",new CheckBox{Content="自动生成“DO 动作＋等待 DI”步骤",IsChecked=true,Margin=new Thickness(0,10,0,10)});config.Children.Add(captureAutoDi);captureEditor.Content=config;panel.Children.Add(captureEditor);
  var controls=new WrapPanel();controls.Children.Add(Reg("CaptureBegin",ActionButton("开始识别",()=>StartActionCapture(null,null),true)));controls.Children.Add(Reg("CaptureFinish",ActionButton("提前结束",FinishActionCapture)));controls.Children.Add(ActionButton("取消定义",()=>{if(actionCapture!=null)actionCapture.Cancelled=true;actionCapture=null;recognitionStep=null;recognitionParent=null;ResetActionObservation();UpdatePanelFeedback();captureStatus.Text="按次刷新；变化的 DI 额外标色。";}));panel.Children.Add(controls);
  captureResult=Reg("CaptureResult",new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=GzcTheme.Map("Foreground",Brushes.SeaGreen),Margin=new Thickness(0,6,0,8)});panel.Children.Add(captureResult);
  var add=new WrapPanel();add.Children.Add(Reg("CaptureNewBlock",ActionButton("生成新功能块草稿",()=>AddCapturedDraft(false))));add.Children.Add(Reg("CaptureAddBlock",ActionButton("加入当前功能块",()=>AddCapturedDraft(true))));panel.Children.Add(add);return panel;
 }
 int CaptureDisplayPort(int port,string space){if(space=="workstation"||doNumbering.Segments==null)return port;var candidates=doNumbering.Ports(SignalRange.Everything(),doLength).Where(p=>{if(doNumbering.Workstation){return doNumbering.Segments.Any(s=>Json.Str(s,"source")=="plc"&&p>=Json.Num(s,"virtual")&&p<Json.Num(s,"virtual")+Json.Num(s,"count")&&Json.Num(s,"from")+p-Json.Num(s,"virtual")==port);}return doNumbering.Resolve(p,doLength)==port;}).ToArray();if(candidates.Length!=1)throw new Exception("PLC DO"+port+" 没有唯一的可观察显示编号，请核对连接映射。");return candidates[0];}
 List<Step> CapturedPlanRows(bool withDi){var rows=actionCapture.Draft(withDi);foreach(var row in rows){row.port_space=actionCaptureSpace;if(actionCaptureSpace!="workstation"){var numbering=row.kind=="do"?doNumbering:diNumbering;int length=row.kind=="do"?doLength:diLength;foreach(var signal in row.signals){int raw=numbering.Resolve(signal.port,length);if(raw<0)throw new Exception("无法将观察到的 "+row.kind.ToUpper()+signal.port+" 映射为 PLC 实际位。");signal.port=raw;}}}return rows;}
 string CaptureSummary(){return actionCapture==null?"":actionCapture.Summary(false,ioHealthy&&panelSnapshot!=null?SnapshotBits(panelSnapshot):new Dictionary<string,int>(),DiLabel);}
 HashSet<int> ReadCapturePorts(){var result=new HashSet<int>();foreach(var token in System.Text.RegularExpressions.Regex.Split(capturePorts.Text.Trim(),@"[,，;；\s]+")){int p;if(token.Length==0)continue;if(!int.TryParse(token,out p)||p<0)throw new Exception("DO 编号须为非负整数，用逗号分开。");result.Add(p);}if(result.Count==0)throw new Exception("请选择这次动作包含的 DO。");return result;}
 void PickCapturePorts(){
  if(panelSnapshot==null)throw new Exception("先连接 IO，取得实际点位。");var picked=new HashSet<int>();try{picked=ReadCapturePorts();}catch{}
  var w=new Window{Title="选择这次动作包含的 DO",Width=660,Height=450,WindowStartupLocation=WindowStartupLocation.CenterOwner,Owner=window.IsVisible?window:null};var panel=new StackPanel{Margin=new Thickness(16)};var checks=new List<CheckBox>();var signals=new WrapPanel();foreach(var entry in SnapshotBits(panelSnapshot).Where(p=>p.Key.StartsWith("DO:")).OrderBy(p=>int.Parse(p.Key.Substring(3)))){int port=int.Parse(entry.Key.Substring(3));var check=new CheckBox{Content="DO"+port+" "+DisplayOutputName(port)+" = "+entry.Value,Tag=port,IsChecked=picked.Contains(port),Margin=new Thickness(5),MinWidth=155};checks.Add(check);signals.Children.Add(check);}panel.Children.Add(signals);panel.Children.Add(ActionButton("使用勾选的 DO",()=>{capturePorts.Text=string.Join(",",checks.Where(c=>c.IsChecked==true).Select(c=>c.Tag.ToString()));w.DialogResult=true;},true));w.Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};w.ShowDialog();
 }
 void StartActionCapture(Step step,IList<Step> parent){
  if(!connected||!ioHealthy||panelSnapshot==null)throw new Exception("先连接 IO，取得有效 DI/DO 状态。");if(actionCapture!=null&&!actionCapture.Complete&&!actionCapture.Cancelled)throw new Exception("本次识别尚未结束。");
  double seconds=Number(captureSeconds.Text,"观察秒数");var ports=step!=null?new HashSet<int>(step.signals.Select(s=>CaptureDisplayPort(s.port,step.port_space))):captureByPorts.IsChecked==true?ReadCapturePorts():new HashSet<int>();int count=ports.Count>0?ports.Count:Positive(captureCount.Text,"操作次数");
  if(ports.Any(p=>!SnapshotBits(panelSnapshot).ContainsKey("DO:"+p)))throw new Exception("所选 DO 当前没有有效读回，请核对连接与点位映射。");ResetActionObservation();actionCaptureSpace=panelPortSpace;recognitionStep=step;recognitionParent=parent;captureDelivered=false;actionCapture=new ActionCapture(step==null?captureName.Text.Trim():step.name,SnapshotBits(panelSnapshot),ports,count,seconds);if(step!=null)actionCapture.ActionStarted=DateTime.Now;if(string.IsNullOrWhiteSpace(actionCapture.Name))actionCapture.Name="新动作";captureStatus.Text="识别中："+(ports.Count>0?"等待 DO "+string.Join("、",ports.OrderBy(x=>x)):"等待 "+count+" 次 DO 操作")+"；达到后继续观察 "+seconds+" 秒。";captureResult.Text="等待你操作 DO，也可在原软件上操作。识别本身不发送输出。";
 }
 void FinishActionCapture(){if(actionCapture==null||actionCapture.Cancelled||!actionCapture.ActionStarted.HasValue)throw new Exception("尚未检测到本次 DO 操作。");if(!ioHealthy||panelSnapshot==null)throw new Exception("通信状态无效，不能以旧值生成 DI 条件。");actionCapture.Observe(SnapshotBits(panelSnapshot),DateTime.Now);actionCapture.Final=SnapshotBits(panelSnapshot);actionCapture.Complete=true;DeliverCapture();}
 void CaptureSnapshot(Dictionary<string,object> ev){if(actionCapture==null||actionCapture.Cancelled)return;var now=SnapshotBits(ev);actionCapture.Observe(now,DateTime.Now);captureResult.Text=CaptureSummary();UpdatePanelFeedback();if(!actionCapture.Complete){captureStatus.Text=actionCapture.Deadline.HasValue?"DI 观察中 · 剩余 "+Math.Max(0,(actionCapture.Deadline.Value-DateTime.Now).TotalSeconds).ToString("0.0")+" 秒":actionCapture.Required.Count>0?"已操作 "+actionCapture.Outputs.Count+" / "+actionCapture.Required.Count+" 个选定 DO":"已操作 "+actionCapture.Count+" / "+actionCapture.CountTarget+" 次";}else DeliverCapture();}
 void CaptureTick(){if(actionCapture!=null&&!actionCapture.Complete&&!actionCapture.Cancelled&&ioHealthy&&panelSnapshot!=null&&actionCapture.Deadline.HasValue&&DateTime.Now>=actionCapture.Deadline.Value)FinishActionCapture();}
 void DeliverCapture(){if(captureDelivered)return;captureDelivered=true;captureStatus.Text="识别完成 · "+actionCapture.Changes.Count+" 个 DI 发生变化，可修改后加入功能块。";captureResult.Text=CaptureSummary();stepCaptureHistory.Insert(0,DateTime.Now.ToString("HH:mm:ss.fff")+"  "+actionCapture.Summary(true,null,DiLabel));while(stepCaptureHistory.Count>100)stepCaptureHistory.RemoveAt(stepCaptureHistory.Count-1);
  if(recognitionStep!=null&&recognitionParent!=null&&captureAutoDi.IsChecked==true){var wait=CapturedPlanRows(true).FirstOrDefault(s=>s.kind=="di");if(wait!=null&&recognitionParent.Contains(recognitionStep)){recognitionParent.Insert(recognitionParent.IndexOf(recognitionStep)+1,wait);composerDirty=true;RenderComposer();composerHint.Text="已生成等待 DI 草稿；点击节点可修改或移除传感器条件，保存后才会用于执行。";}}UpdateExperienceAvailability();
 }
 void AddCapturedDraft(bool append){if(actionCapture==null)throw new Exception("先完成一次动作识别。");var rows=CapturedPlanRows(captureAutoDi.IsChecked==true);if(append&&composerMode=="flow"&&composerRows.Count==0&&steps.Count>0)OpenComposer("flow",null);if(!append||composerMode=="action"){OpenComposer("block",null);if(composerMode!="block")return;composerName.Text=actionCapture.Name;}else I<TabControl>("Tabs").SelectedItem=flowTab;ApplyCurrentDraft();foreach(var row in rows)(composerDestination??composerRows).Add(row);composerDirty=true;RenderComposer();composerHint.Text="已加入可编辑草稿，尚未保存或执行。";}
 void AddStepDiRecognition(Step step,IList<Step> parent){
  if(step.kind!="do")return;stepInspector.Children.Add(new Separator{Margin=new Thickness(0,12,0,12)});stepInspector.Children.Add(Label("自动识别动作 DI",true));stepInspector.Children.Add(Label("执行本步 DO，按设定时间观察，生成可编辑的等待 DI 步骤。"));
  var auto=new CheckBox{Content="观察后自动组合等待 DI",IsChecked=true,Margin=new Thickness(0,2,0,8)};var seconds=new TextBox{Text=captureSeconds==null?"2":captureSeconds.Text,Padding=new Thickness(7)};stepInspector.Children.Add(Label("DO 完成后观察秒数"));GzcNumericWheel.Enable(seconds,.1,0);stepInspector.Children.Add(seconds);stepInspector.Children.Add(auto);
  stepInspector.Children.Add(ActionButton("执行本步并识别 DI",()=>{RequireExecution();if(applyInspector!=null)applyInspector();captureSeconds.Text=seconds.Text;captureAutoDi.IsChecked=auto.IsChecked;StartActionCapture(step,parent);Send(new{action="run",plan=new{steps=new[]{CopyStep(step),new Step{kind="delay",name="观察 DI",seconds=Number(seconds.Text,"观察秒数")}},blocks=blocks.ToArray(),repeat=1,interval=0}});sequenceRequestPending=true;sequencePendingSince=manualClock.Elapsed.TotalSeconds;UpdateExperienceAvailability();},true));
  var result=new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=GzcTheme.Map("Foreground",Brushes.SeaGreen),Margin=new Thickness(0,8,0,0)};if(captureResult!=null)result.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding("Text"){Source=captureResult});stepInspector.Children.Add(result);stepInspector.Children.Add(ActionButton("提前结束 DI 识别",FinishActionCapture));
 }
}
}
