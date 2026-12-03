using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace MechMindExportTool {
public sealed class GzcIoLinkHoldGesture {
 Point origin;bool active;
 public void Begin(Point point){origin=point;active=true;}
 public void Move(Point point,bool down){if(!down||(point-origin).Length>10)active=false;}
 public void Cancel(){active=false;}
 public bool Take(double milliseconds,bool down){if(!active||!down||milliseconds<650)return false;active=false;return true;}
}
// A linkage is scoped to the original connection configuration and numbering map.
// Reverse advances only after the existing worker confirms every output AND completion.
public class GzcIoLink {
 public GzcIoLink(){revision=Guid.NewGuid().ToString("N");}
 public string revision{get;set;}
 public string id{get;set;} public string context{get;set;} public string name{get;set;}
 public List<Signal> outputs{get;set;} public bool reverse{get;set;} public double seconds{get;set;}
 public string result{get;set;}
 public List<Signal> Targets(){return Targets(reverse);}
 public List<Signal> Targets(bool reversed){return outputs.Select(s=>new Signal{port=s.port,value=reversed?1-s.value:s.value}).OrderBy(s=>s.value).ThenBy(s=>s.port).ToList();}
 public void Validate(){if(string.IsNullOrWhiteSpace(name))throw new Exception("请填写动作名称。");if(outputs==null||outputs.Count<2)throw new Exception("联动至少需要两个 DO。");if(outputs.Any(s=>s.port<0||s.value<0||s.value>1)||outputs.Select(s=>s.port).Distinct().Count()!=outputs.Count)throw new Exception("DO 编号不能重复，目标值只能为 0 或 1。");if(double.IsNaN(seconds)||double.IsInfinity(seconds)||seconds<0||seconds>3600)throw new Exception("观察时间须在 0～3600 秒之间。");}
}
public class GzcIoLinkCard : INotifyPropertyChanged {
 public event PropertyChangedEventHandler PropertyChanged;
 public GzcIoLink Link{get;set;} public string Name{get{return Link.name;}}
 string next="",actual="",result="";bool enabled;
 public string Next{get{return next;}set{Change(ref next,value,"Next");}}
 public string Actual{get{return actual;}set{Change(ref actual,value,"Actual");}}
 public string Result{get{return result;}set{Change(ref result,value,"Result");}}
 public bool Enabled{get{return enabled;}set{if(enabled==value)return;enabled=value;Notify("Enabled");}}
 public ContextMenu Menu{get;set;} public UiActionCommand Run{get;set;}
 public Brush Surface{get{return GzcTheme.Map("Background",new SolidColorBrush(Color.FromRgb(248,250,254)));}}public Brush Ink{get{return GzcTheme.Map("Foreground",new SolidColorBrush(Color.FromRgb(52,81,116)));}}public Brush Outline{get{return GzcTheme.Map("Border",new SolidColorBrush(Color.FromRgb(224,232,244)));}}
 public void ThemeChanged(){Notify("Surface");Notify("Ink");Notify("Outline");}
 void Change(ref string field,string value,string property){if(field==value)return;field=value;Notify(property);}
 void Notify(string property){var h=PropertyChanged;if(h!=null)h(this,new PropertyChangedEventArgs(property));}
}
public partial class Tool {
 string IoLinkRevision(GzcIoLink link){using(var hash=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(Json.Write(new{link.id,link.context,link.name,link.outputs,link.seconds,link.reverse,link.revision})))).Replace("-","").ToLowerInvariant();}
 object MobileIoLinks(){RefreshIoLinks();return ioLinkCards.Select(card=>new{id=card.Link.id,name=card.Link.name,revision=IoLinkRevision(card.Link),reverse=card.Link.reverse,seconds=card.Link.seconds,executing=Object.ReferenceEquals(ioLinkPending,card.Link),result=card.Link.result??"",base_outputs=card.Link.outputs.Select(s=>new{port=s.port,value=s.value}).ToArray(),outputs=card.Link.Targets().OrderBy(s=>s.port).Select(s=>{var channel=MobileGetChannel(true,s.port);return new{port=s.port,target=s.value,actual=channel.Value};}).ToArray()}).ToArray();}
 string MobileExecuteIoLink(Dictionary<string,object> command){if(Json.Str(command,"context")!=MobileContext())throw new Exception("IO 来源或映射已变化，请查看最新联动。");var link=ioLinks.FirstOrDefault(x=>x.id==Json.Str(command,"link_id")&&x.context==IoLinkContext);if(link==null)throw new Exception("电脑已删除此联动或切换工作站，请刷新。");if(Json.Str(command,"revision")!=IoLinkRevision(link))throw new Exception("电脑联动配置或执行方向已变化，请核对下次目标后再执行。");ExecuteIoLink(link);return "已请求执行“"+link.name+"”，确认完成后两端同步反向。";}
 readonly List<GzcIoLink> ioLinks=new List<GzcIoLink>();
 readonly ObservableCollection<GzcIoLinkCard> ioLinkCards=new ObservableCollection<GzcIoLinkCard>();
 TabItem ioLinkTab;TextBlock ioLinkEmpty;string ioLinkViewContext;
 GzcIoLink ioLinkPending;string ioLinkStep;List<Signal> ioLinkTargets;bool ioLinkDirection;
 readonly HashSet<int> ioLinkConfirmed=new HashSet<int>();DiCapture ioLinkCapture;
 string IoLinkFile{get{return Path.Combine(settingsFolder,"io_linkages.json");}}
 string IoLinkContext{get{return I<TextBox>("ConfigPath").Text.Trim()+"|"+PanelContext;}}
 void InitIoLinks(){
  try{foreach(var row in Json.Rows(Json.Value(Json.Read(File.ReadAllText(IoLinkFile)),"actions"))){var item=new GzcIoLink{id=Json.Str(row,"id"),context=Json.Str(row,"context"),name=Json.Str(row,"name"),reverse=Json.Bool(row,"reverse"),revision=Json.Str(row,"revision",Guid.NewGuid().ToString("N")),seconds=Json.Num(row,"seconds",2),result=Json.Str(row,"result"),outputs=Json.Rows(Json.Value(row,"outputs")).Select(s=>new Signal{port=(int)Json.Num(s,"port",-1),value=(int)Json.Num(s,"value",-1)}).ToList()};item.Validate();if(string.IsNullOrEmpty(item.id)||ioLinks.Any(x=>x.id==item.id))throw new Exception("联动标识缺失或重复");ioLinks.Add(item);}}catch(Exception ex){if(File.Exists(IoLinkFile)){ioLinks.Clear();Message("联动配置无法读取，原文件保留："+ex.Message);ioLinkLoadError=true;}}
  BuildIoLinkPanels();
 }
 bool ioLinkLoadError;
 void SaveIoLinks(){if(ioLinkLoadError)throw new Exception("原联动配置读取失败，请先保留并处理原文件："+IoLinkFile);Directory.CreateDirectory(settingsFolder);string tmp=IoLinkFile+".tmp";File.WriteAllText(tmp,Json.Write(new{version=1,actions=ioLinks.ToArray()}),new UTF8Encoding(false));if(File.Exists(IoLinkFile))File.Replace(tmp,IoLinkFile,null);else File.Move(tmp,IoLinkFile);}
 void RefreshIoLinks(){if(ioLinkTab==null)return;string context=IoLinkContext;var visible=IoOverviewHasCurrentRoute()?ioLinks.Where(x=>x.context==context):Enumerable.Empty<GzcIoLink>();if(ioLinkViewContext!=context||!ioLinkCards.Select(c=>c.Link).SequenceEqual(visible)){ioLinkViewContext=context;ioLinkCards.Clear();foreach(var link in visible){var local=link;var menu=new ContextMenu();var edit=SafeCommand(()=>EditIoLink(local));menu.Items.Add(new MenuItem{Header="修改联动内容",Command=edit});ioLinkCards.Add(new GzcIoLinkCard{Link=local,Menu=menu,Run=SafeCommand(()=>{if(IoOverviewHasCurrentRoute())ExecuteIoLink(local);})});}}
  bool can=connected&&ioHealthy&&manualArmed&&!running&&!manualWritePending&&!manualEnablePending&&!probeBusy&&!probeCommandPending&&!sequenceRequestPending&&ioLinkPending==null;
  foreach(var card in ioLinkCards){card.Next="下次执行："+string.Join("；",card.Link.Targets().OrderBy(x=>x.port).Select(x=>{string name=DisplayOutputName(x.port);return "DO"+x.port+(name.Length>0?" "+name:"")+"="+x.value;}));card.Actual="当前读回："+string.Join("；",card.Link.outputs.OrderBy(x=>x.port).Select(x=>{int port=doNumbering.Resolve(x.port,doLength);return "DO"+x.port+"="+(ioHealthy&&panelSnapshot!=null&&port>=0&&SnapshotPortValid(panelSnapshot,true,port)?(((lastDo>>port)&System.Numerics.BigInteger.One).ToString()):"—");}));card.Result=(card.Link.result??"").Split('\n')[0];card.Enabled=can;}
  ioLinkEmpty.Visibility=ioLinkCards.Count==0?Visibility.Visible:Visibility.Collapsed;RefreshIoLinkDi();RefreshIoOverviewFeedback();
 }
 object IoLinkPlan(GzcIoLink link,string stepId,List<Signal> targets){link.Validate();if(link.context!=IoLinkContext)throw new Exception("此联动属于另一个 IO 配置，请切回对应工作站。");var transports=new HashSet<int>();foreach(var target in targets){int transport=doNumbering.Resolve(target.port,doLength);if(transport<0||panelSnapshot==null||!SnapshotPortValid(panelSnapshot,true,transport))throw new Exception("DO"+target.port+" 当前没有有效映射或读回。");if(!transports.Add(transport))throw new Exception("多个 DO 指向同一设备点位，请核对映射。");}
  var rows=new List<Step>{new Step{id=stepId,kind="do",name=link.name,port_space=panelPortSpace,signals=targets.Select(x=>new Signal{port=panelPortSpace=="workstation"?x.port:doNumbering.Resolve(x.port,doLength),value=x.value}).ToList()}};return new{steps=rows.ToArray(),blocks=new Block[0],repeat=1,interval=0};
 }
 void ExecuteIoLink(GzcIoLink link){ExecuteIoLink(link,link.reverse);}
 void ExecuteIoLink(GzcIoLink link,bool reversed){RequireExecution();if(manualEnablePending||ioLinkPending!=null)throw new Exception("当前请求仍在处理中。");string stepId="link_"+Guid.NewGuid().ToString("N");var targets=link.Targets(reversed);var plan=IoLinkPlan(link,stepId,targets);if(actionCapture!=null&&!actionCapture.Complete&&!actionCapture.Cancelled)throw new Exception("先结束当前动作识别。");if(ioLinkObserving)EndIoLinkObservation("已开始下一轮");ioTrialObserving=false;ioLinkObservedAction=link;ioLinkPending=link;ioLinkStep=stepId;ioLinkTargets=targets;ioLinkDirection=reversed;ioLinkConfirmed.Clear();ioLinkCapture=new DiCapture(link.name,stepId,SnapshotBits(panelSnapshot)){SourceContext=MobileContext()};ioLinkDisplayCapture=ioLinkCapture;ioLinkObservationContext=IoLinkContext;ioLinkObservationState="观察中";ioLinkDiCards.Clear();foreach(var target in ioLinkTargets){ioLinkCapture.Outputs.Add(target.port);ioLinkCapture.Targets[target.port]=target.value;}lastRunName=link.name;I<TextBlock>("ExecutionTitle").Text=link.name;I<TextBlock>("ExecutionState").Text="联动已请求执行，等待读回。";link.result="正在写出，等待读回确认…";sequenceRequestPending=true;sequencePendingSince=manualClock.Elapsed.TotalSeconds;
  try{Send(new{action="run",plan=plan});}catch{sequenceRequestPending=false;FinishIoLink(false,"请求未发出；下次执行值未切换。");throw;}RefreshIoLinks();UpdateExperienceAvailability();
 }
}
}
