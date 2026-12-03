using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace MechMindExportTool {
public class ProbePoint : INotifyPropertyChanged {
 public event PropertyChangedEventHandler PropertyChanged;
 public int Port{get;set;}public int Target{get;set;}public string Route{get;set;}
 public string Actual{get;private set;}public string Status{get;private set;}public string Sequence{get;private set;}
 public void Update(Dictionary<string,object> row){
  string actual=Json.Value(row,"actual")==null?"—":Json.Str(row,"actual"),status=Json.Str(row,"status"),sequence=Json.Str(row,"sequence","—");
  int target=(int)Json.Num(row,"value");string route=Json.Str(row,"route");
  if(Actual==actual&&Status==status&&Sequence==sequence&&Target==target&&Route==route)return;Actual=actual;Status=status;Sequence=sequence;Target=target;Route=route;
  var h=PropertyChanged;if(h!=null)foreach(var p in new[]{"Actual","Status","Sequence","Target","Route"})h(this,new PropertyChangedEventArgs(p));
 }
}
public class ProbeDiChange {public string Space{get;set;}public int Port{get;set;}public string Change{get;set;}public string Time{get;set;}}
public class VizDoCandidate : INotifyPropertyChanged {
 public event PropertyChangedEventHandler PropertyChanged;
 public bool Use{get;set;}public string Id{get;set;}public string Name{get;set;}public string Group{get;set;}public string Route{get;set;}
 public string Signals{get;set;}public string Labels{get;set;}public string SourcePath{get;set;}public bool Supported{get;set;}public bool Skipped{get;set;}public string Warning{get;set;}
 public bool Imported{get;private set;}public string ImportStatus{get{return Imported?"本机已有导入记录":"尚未导入";}}
 public string Mapping{get;private set;}public string State{get{return Warning.Length>0?Warning:Skipped?"原步骤已跳过（只读保留）":"工作站 DO 来源";}}
 public string Key{get{return SourcePath+"|"+Id+"|"+Route;}}
 public void MarkImported(){Imported=true;var h=PropertyChanged;if(h!=null)h(this,new PropertyChangedEventArgs("ImportStatus"));}
 public void SetMapping(string text){if(Mapping==text)return;Mapping=text;var h=PropertyChanged;if(h!=null)h(this,new PropertyChangedEventArgs("Mapping"));}
 public static VizDoCandidate Read(Dictionary<string,object> d){return new VizDoCandidate{Id=Json.Str(d,"id"),Name=Json.Str(d,"name"),Group=Json.Str(d,"group"),Route=Json.Str(d,"route"),Signals=Json.Str(d,"signals"),Labels=Json.Str(d,"labels"),SourcePath=Json.Str(d,"source_path"),Supported=Json.Bool(d,"supported"),Skipped=Json.Bool(d,"skipped"),Warning=Json.Str(d,"warning")};}
 public object Saved(){return new{id=Id,name=Name,group=Group,route=Route,signals=Signals,labels=Labels,source_path=SourcePath,supported=Supported,skipped=Skipped,warning=Warning};}
}
public partial class Tool {
 readonly ObservableCollection<ProbePoint> probePoints=new ObservableCollection<ProbePoint>();
 readonly ObservableCollection<ProbeDiChange> probeDiChanges=new ObservableCollection<ProbeDiChange>();
 readonly ObservableCollection<VizDoCandidate> vizDoCandidates=new ObservableCollection<VizDoCandidate>();
 readonly Dictionary<string,VizDoCandidate> importedVizDo=new Dictionary<string,VizDoCandidate>();
 bool probeBusy,probeCommandPending,probeExecutingRequest;string probeRequestId="";double probePendingSince;
 string ImportedVizFile{get{return Path.Combine(settingsFolder,"viz_do_checks.json");}}
 void InitMappingProbe(){
  I<DataGrid>("ProbePoints").ItemsSource=probePoints;I<DataGrid>("ProbeDiChanges").ItemsSource=probeDiChanges;I<DataGrid>("VizDoCandidates").ItemsSource=vizDoCandidates;
  I<ToggleButton>("ProbeManualEnable").SetBinding(ToggleButton.IsCheckedProperty,new Binding("IsChecked"){Source=I<ToggleButton>("ManualEnable"),Mode=BindingMode.TwoWay});
  I<ToggleButton>("ProbeManualEnable").SetBinding(ToggleButton.IsEnabledProperty,new Binding("IsEnabled"){Source=I<ToggleButton>("ManualEnable")});
  I<TextBlock>("ProbeLease").SetBinding(TextBlock.TextProperty,new Binding("Text"){Source=I<TextBlock>("ManualCountdown")});
  Click(io,"PreviewProbe",()=>SendProbe(false));Click(io,"RunProbe",()=>SendProbe(true));
  Click(io,"StopProbe",()=>{Send(new{action="probe_stop"});I<TextBlock>("ProbeStatus").Text="已请求停止；已经写出的输出保持原值。";});
  I<Button>("ReadVizDo").Content="选择方案并读取 Viz DO";Click(io,"ReadVizDo",()=>ImportVizFromSolution("read_viz_do"));
  Click(io,"SelectAllVizDo",()=>{foreach(var row in vizDoCandidates)row.Use=true;I<DataGrid>("VizDoCandidates").Items.Refresh();});
  Click(io,"ImportSelectedVizDo",ImportSelectedVizDo);Click(io,"LoadVizDoProbe",LoadVizDoProbe);
  LoadImportedVizDo();
  UpdateMappingSummary();UpdateProbeButtons();
 }
 void LoadImportedVizDo(){try{foreach(var r in Json.Rows(Json.Value(Json.Read(File.ReadAllText(ImportedVizFile)),"rows"))){var row=VizDoCandidate.Read(r);row.MarkImported();importedVizDo[row.Key]=row;vizDoCandidates.Add(row);}}catch{}}
 string ProbeSpace{get{return Convert.ToString(I<ComboBox>("ProbeSpace").SelectedValue);}}
 void SendProbe(bool execute){
  if(probeBusy||probeCommandPending)throw new Exception("本次核对尚未结束。");
  var signals=Step.ParseSignals(I<TextBox>("ProbeInput").Text);
  double observeSeconds=execute?Number(I<TextBox>("ProbeObserveSeconds").Text,"DI 观察时间"):3;
  if(!connected||!ioHealthy)throw new Exception("请先连接 IO，取得实时读回后再核对。");
  if(execute&&(!manualArmed||manualClock.Elapsed.TotalSeconds>=manualDeadline))throw new Exception("先打开本页的手动使能，再写出核对。");
  probeRequestId=Guid.NewGuid().ToString("N");probeCommandPending=true;probeExecutingRequest=execute;probePendingSince=manualClock.Elapsed.TotalSeconds;
  if(execute){probeDiChanges.Clear();lastManualConfirmed=false;}
  I<TextBlock>("ProbeStatus").Text=execute?"正在核对全部点位，尚未确认写出结果…":"正在读取映射；本次不发输出…";
  try{EnsureIo();Send(new{action=execute?"manual_probe":"probe_preview",signals=signals,port_space=ProbeSpace,order=Convert.ToString(I<ComboBox>("ProbeOrder").SelectedValue),observe_seconds=observeSeconds,request_id=probeRequestId});}
  catch(Exception ex){probeCommandPending=false;I<TextBlock>("ProbeStatus").Text="本次未发送："+ex.Message;UpdateProbeButtons();ManualAvailability();throw;}
  UpdateProbeButtons();ManualAvailability();
 }
 void UpdateProbeRows(object rows){
  var incoming=Json.Rows(rows);bool same=probePoints.Count==incoming.Count&&probePoints.Select(p=>p.Port).SequenceEqual(incoming.Select(r=>(int)Json.Num(r,"port")));
  if(!same){probePoints.Clear();foreach(var r in incoming)probePoints.Add(new ProbePoint{Port=(int)Json.Num(r,"port"),Target=(int)Json.Num(r,"value"),Route=Json.Str(r,"route")});}
  for(int n=0;n<incoming.Count;n++)probePoints[n].Update(incoming[n]);
 }
 void ProbeEvent(Dictionary<string,object> ev){
  var type=Json.Str(ev,"type");
  if(type=="viz_signal_names"){ShowVizNameImport(ev);return;}
  if(type=="viz_do_list"){
   vizDoCandidates.Clear();foreach(var r in Json.Rows(Json.Value(ev,"rows"))){var row=VizDoCandidate.Read(r);if(importedVizDo.ContainsKey(row.Key))row.MarkImported();row.SetMapping(MapVizSignals(row.Signals));vizDoCandidates.Add(row);}
   I<TextBlock>("VizDoStatus").Text="已列出 "+vizDoCandidates.Count+" 个设置 DO 步骤，尚未写出。来源："+Json.Str(ev,"path");return;
  }
  bool current=Json.Str(ev,"request_id")==probeRequestId;
  if(current&&new[]{"probe_preview","probe_started","probe_step","probe_done"}.Contains(type))UpdateProbeRows(Json.Value(ev,"rows"));
  if(current&&type=="probe_preview"){probeBusy=false;probeCommandPending=false;I<TextBlock>("ProbeStatus").Text="映射已解析。未发送输出，也未生成动作。";}
  if(current&&type=="probe_started"){probeCommandPending=false;probeBusy=true;I<TextBlock>("ProbeStatus").Text="正在逐位写出并观察 DI；可点击停止核对。";}
  if(current&&type=="probe_di")probeDiChanges.Insert(0,new ProbeDiChange{Space=Json.Str(ev,"port_space")=="workstation"?"工作站 DI":"PLC 实际 DI",Port=(int)Json.Num(ev,"port"),Change=Json.Str(ev,"before")+" → "+Json.Str(ev,"after"),Time=Json.Str(ev,"at")});
  if(current&&type=="probe_done"){probeBusy=false;probeCommandPending=false;I<TextBlock>("ProbeStatus").Text=Json.Str(ev,"message")+" 本次只核对，不保存为动作。";}
  string action=Json.Str(ev,"action");
  if(type=="error"&&(current||probeCommandPending&&Json.Str(ev,"request_id").Length==0&&(action.Length==0||action=="manual_probe"||action=="probe_preview"))){probeBusy=false;probeCommandPending=false;I<TextBlock>("ProbeStatus").Text="核对未完成："+Json.Str(ev,"message");}
  if(type=="disconnected"){probeBusy=false;probeCommandPending=false;}
  UpdateProbeButtons();
  if(new[]{"probe_started","probe_done","error","disconnected"}.Contains(type))ManualAvailability();
 }
 void UpdateProbeButtons(){
  bool busy=probeBusy||probeCommandPending;
  I<Button>("PreviewProbe").IsEnabled=connected&&ioHealthy&&!busy;
  I<Button>("RunProbe").IsEnabled=connected&&ioHealthy&&manualArmed&&!busy&&!manualWritePending&&!running;
  I<Button>("StopProbe").IsEnabled=busy;
  foreach(string name in new[]{"ProbeInput","ProbeSpace","ProbeOrder","ProbeObserveSeconds"})I<Control>(name).IsEnabled=!busy;
 }
 void ProbeTick(){
  if(probeCommandPending&&manualClock.Elapsed.TotalSeconds-probePendingSince>5){
   if(!probeExecutingRequest){probeCommandPending=false;I<TextBlock>("ProbeStatus").Text="映射读取超时，没有发送输出。";return;}
   probeCommandPending=false;probeBusy=true;try{Send(new{action="probe_stop"});}catch{}
   I<TextBlock>("ProbeStatus").Text="通信响应较慢，已请求停止，正在等待结果；没有重发输出。";
  }
 }
 string MapVizSignals(string text){
  try{return string.Join("；",Step.ParseSignals(text).Select(s=>{
   var hits=doNumbering.Segments==null?new List<Dictionary<string,object>>():doNumbering.Segments.Where(r=>s.port>=Json.Num(r,"virtual")&&s.port<Json.Num(r,"virtual")+Json.Num(r,"count")).ToList();
   return hits.Count==1?"DO"+s.port+" → "+(Json.Str(hits[0],"source")=="robot"?"机器人":"PLC")+" DO"+((int)Json.Num(hits[0],"from")+s.port-(int)Json.Num(hits[0],"virtual")):"DO"+s.port+"（读取或连接配置后核对）";
  }));}catch{return "原信号格式需核对";}
 }
 void UpdateMappingSummary(){
  if(doNumbering.Segments==null)I<TextBlock>("ProbeMappingSummary").Text="读取或连接 IO 配置后，显示机器人、PLC 各从哪个编号开始。";
  else I<TextBlock>("ProbeMappingSummary").Text=string.Join("\n",doNumbering.Segments.Select(s=>(Json.Str(s,"source")=="robot"?"机器人":"PLC")+" DO"+Json.Str(s,"from")+"～"+((int)Json.Num(s,"from")+(int)Json.Num(s,"count")-1)+" → 工作站 DO"+Json.Str(s,"virtual")+"～"+((int)Json.Num(s,"virtual")+(int)Json.Num(s,"count")-1)));
  foreach(var row in vizDoCandidates)row.SetMapping(MapVizSignals(row.Signals));
 }
 void ImportSelectedVizDo(){
  I<DataGrid>("VizDoCandidates").CommitEdit(DataGridEditingUnit.Cell,true);I<DataGrid>("VizDoCandidates").CommitEdit(DataGridEditingUnit.Row,true);
  var selected=vizDoCandidates.Where(r=>r.Use).ToList();if(selected.Count==0)throw new Exception("请先勾选要导入的 DO 配置。");
  var next=new Dictionary<string,VizDoCandidate>(importedVizDo);foreach(var row in selected)next[row.Key]=row;
  Directory.CreateDirectory(settingsFolder);var temp=Path.Combine(settingsFolder,"viz_do_checks_"+Guid.NewGuid().ToString("N")+".tmp");
  File.WriteAllText(temp,Json.Write(new{rows=next.Values.Select(r=>r.Saved()).ToArray()}),new UTF8Encoding(false));
  if(File.Exists(ImportedVizFile))File.Replace(temp,ImportedVizFile,null);else File.Move(temp,ImportedVizFile);
  importedVizDo.Clear();foreach(var pair in next)importedVizDo[pair.Key]=pair.Value;foreach(var row in selected)row.MarkImported();
  I<TextBlock>("VizDoStatus").Text="已将所选 "+selected.Count+" 个 DO 配置保存到本机；未创建动作块、未写出信号、原 Viz 未改动。";
 }
 void LoadVizDoProbe(){
  if(probeBusy||probeCommandPending)throw new Exception("请先结束当前核对。");
  var row=I<DataGrid>("VizDoCandidates").SelectedItem as VizDoCandidate;if(row==null)throw new Exception("请选择一行 DO 配置。");
  if(!row.Supported)throw new Exception(row.Warning);
  I<TextBox>("ProbeInput").Text=row.Signals;I<ComboBox>("ProbeSpace").SelectedValue="workstation";I<TabControl>("ProbeTabs").SelectedIndex=0;
  I<TextBlock>("ProbeStatus").Text="已载入“"+row.Name+"”的 DO 配置。先核对对应位置，再自行点击写出；当前未发信号。";
 }
}
}
