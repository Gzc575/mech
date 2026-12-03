// Read-only native UIA text-event adapter. No OCR, clipboard, input, injection or Viz writes.
using System;using System.Collections.Generic;using System.Collections.Concurrent;using System.Diagnostics;using System.Globalization;using System.Linq;using System.Runtime.InteropServices;using System.Threading;using System.Threading.Tasks;using System.Web.Script.Serialization;using UIA=Interop.UIAutomationClient;
[ComVisible(true),ClassInterface(ClassInterfaceType.None)]
public sealed class VizNativeSelection:UIA.IUIAutomationEventHandler,UIA.IUIAutomationPropertyChangedEventHandler {
 sealed class Cell{public UIA.IUIAutomationElement element;public string name="",value="";public int type;public double x,y,w,h;}
 sealed class Labels{public Cell name,number;public UIA.IUIAutomationElement root;}
 readonly ConcurrentQueue<IntPtr> events=new ConcurrentQueue<IntPtr>();
 [DllImport("ole32.dll")]static extern int CoMarshalInterThreadInterfaceInStream(ref Guid iid,[MarshalAs(UnmanagedType.IUnknown)]object value,out IntPtr stream);
 [DllImport("ole32.dll")]static extern int CoGetInterfaceAndReleaseStream(IntPtr stream,ref Guid iid,[MarshalAs(UnmanagedType.IUnknown)]out object value);
 static UIA.IUIAutomationElement Unmarshal(IntPtr stream){Guid iid=typeof(UIA.IUIAutomationElement).GUID;object value;Marshal.ThrowExceptionForHR(CoGetInterfaceAndReleaseStream(stream,ref iid,out value));return (UIA.IUIAutomationElement)value;}
 readonly JavaScriptSerializer json=new JavaScriptSerializer();readonly AutoResetEvent signal=new AutoResetEvent(false);
 readonly ConcurrentQueue<Dictionary<string,object>> commands=new ConcurrentQueue<Dictionary<string,object>>();
 readonly int pid;readonly long started;readonly UIA.IUIAutomation ui;readonly UIA.IUIAutomationCacheRequest one,tree;
 UIA.IUIAutomationElement source,propertyTree,nameEditor,numberEditor;Labels labels;long revision,lastEvent,generation;volatile bool exiting;string previous="",lastKey="";bool diagnostic;readonly bool stockPoint;PointPose lastPose;
 VizNativeSelection(int p,long expected,bool debug,bool stock){pid=p;diagnostic=debug;stockPoint=stock;var process=Process.GetProcessById(p);if(process.ProcessName!="mmind_viz")throw new InvalidOperationException("目标进程不是 Viz");started=process.StartTime.ToUniversalTime().Ticks;if(expected!=0&&expected!=started)throw new InvalidOperationException("Viz 来源进程已变化");ui=(UIA.IUIAutomation)new UIA.CUIAutomation8();source=ui.ElementFromHandle(process.MainWindowHandle);one=ui.CreateCacheRequest();one.TreeScope=UIA.TreeScope.TreeScope_Element;foreach(int id in new[]{30002,30003,30005,30001,30022,30045,30047})one.AddProperty(id);tree=ui.CreateCacheRequest();tree.TreeScope=UIA.TreeScope.TreeScope_Subtree;tree.TreeFilter=ui.RawViewCondition;foreach(int id in new[]{30003,30005,30001,30010,30022,30047,30079,30095})tree.AddProperty(id);}
 public void HandleAutomationEvent(UIA.IUIAutomationElement sender,int id){if(exiting||sender==null)return;try{Guid iid=typeof(UIA.IUIAutomationElement).GUID;IntPtr stream;Marshal.ThrowExceptionForHR(CoMarshalInterThreadInterfaceInStream(ref iid,sender,out stream));events.Enqueue(stream);while(events.Count>256){IntPtr old;if(events.TryDequeue(out old))Unmarshal(old);}Interlocked.Increment(ref revision);Interlocked.Exchange(ref lastEvent,Stopwatch.GetTimestamp());signal.Set();}catch{}}
 public void HandlePropertyChangedEvent(UIA.IUIAutomationElement sender,int id,object value){HandleAutomationEvent(sender,id);}
 void Emit(object value){Console.WriteLine(json.Serialize(value));Console.Out.Flush();}
 void Trace(object value){if(diagnostic)Emit(value);}
 void Clear(string status,string reason){if(previous!=status){previous=status;lastKey="";generation++;Emit(new{status=status,message=reason,pid=pid,created_ticks=started,revision=generation});}}
 [DllImport("user32.dll")]static extern bool IsIconic(IntPtr h);
 void Guard(){var p=Process.GetProcessById(pid);if(p.ProcessName!="mmind_viz"||p.StartTime.ToUniversalTime().Ticks!=started)throw new InvalidOperationException("Viz 来源进程已变化");if(IsIconic(p.MainWindowHandle))throw new InvalidOperationException("Viz 已最小化，点选同步暂时暂停");}
 Cell Read(UIA.IUIAutomationElement e){Trace(new{trace="read_start"});e=e.BuildUpdatedCache(one);Trace(new{trace="read_cache"});int owner=e.CachedProcessId;Trace(new{trace="read_pid",owner=owner});if(owner!=pid)return null;var r=e.CachedBoundingRectangle;Trace(new{trace="read_rect",x=r.left,y=r.top});string value="";var raw=e.GetCachedPropertyValueEx(30045,1);Trace(new{trace="read_value",raw_type=raw==null?"null":raw.GetType().FullName});if(raw is string)value=(string)raw;int type=e.CachedControlType;if(value.Length==0&&type==50016){raw=e.GetCachedPropertyValueEx(30047,1);if(raw is double)value=Convert.ToString(raw,CultureInfo.InvariantCulture);}Trace(new{trace="read_done",value=value,type=type,x=r.left,y=r.top});return new Cell{element=e,name=e.CachedName??"",value=value,type=type,x=r.left,y=r.top,w=r.right-r.left,h=r.bottom-r.top};}
 static bool Label(Cell c,string s){return c.name.Trim().TrimEnd(':','：').Equals(s,StringComparison.OrdinalIgnoreCase);}
 Labels ReadLabels(){var root=(propertyTree??source).BuildUpdatedCache(tree);var queue=new Queue<Tuple<UIA.IUIAutomationElement,UIA.IUIAutomationElement>>();queue.Enqueue(Tuple.Create(root,(UIA.IUIAutomationElement)null));var cells=new List<Cell>();var parents=new Dictionary<Cell,UIA.IUIAutomationElement>();int count=0;while(queue.Count>0&&count++<4000){var entry=queue.Dequeue();var e=entry.Item1;var context=e.CachedControlType==50023?e:entry.Item2;var r=e.CachedBoundingRectangle;string n=e.CachedName??"";if(e.CachedIsOffscreen==0&&(n=="名称"||n=="步骤编号"||n=="Name"||n=="Step number")){var c=new Cell{element=e,name=n,x=r.left,y=r.top,w=r.right-r.left,h=r.bottom-r.top};cells.Add(c);parents[c]=context;}var children=e.GetCachedChildren();if(children!=null)for(int i=0;i<children.Length;i++)queue.Enqueue(Tuple.Create(children.GetElement(i),context));}var pairs=(from n in cells where Label(n,"名称")||Label(n,"Name") from id in cells where (Label(id,"步骤编号")||Label(id,"Step number"))&&id.y>n.y&&id.y<n.y+100&&Math.Abs(id.x-n.x)<20 select new Labels{name=n,number=id,root=parents[n]}).ToList();return pairs.Count==1?pairs[0]:null;}
 static bool At(Cell edit,Cell label){return edit!=null&&edit.w>5&&edit.h>5&&edit.x>=label.x+label.w-4&&edit.x<label.x+label.w+100&&Math.Abs(edit.y+edit.h/2-label.y-label.h/2)<Math.Max(6,label.h/2);}
 sealed class PointPose{public int kind{get;set;}public double[] values{get;set;}}
 static bool RadioChecked(UIA.IUIAutomationElement e){
  var selected=e.GetCachedPropertyValueEx(30079,1);var state=e.GetCachedPropertyValueEx(30095,1);
  return selected is bool&&(bool)selected||state is int&&((int)state&0x10)!=0;
 }
 PointPose ReadPointPose(Labels identity){
  // Viz uses separate panes for the identity and the lower target parameters.
  // Match the target lane under the verified identity so other robot editors are excluded.
  if(identity==null||identity.root==null)return null;
  var root=source.BuildUpdatedCache(tree);
  var queue=new Queue<UIA.IUIAutomationElement>();queue.Enqueue(root);
  var visible=new List<UIA.IUIAutomationElement>();int count=0;
  while(queue.Count>0&&count++<1500){
   var e=queue.Dequeue();
   var r=e.CachedBoundingRectangle;
   if(e.CachedIsOffscreen==0&&r.left>=identity.name.x-65&&r.top>=identity.number.y)visible.Add(e);
   var children=e.GetCachedChildren();if(children!=null)for(int i=0;i<children.Length;i++)queue.Enqueue(children.GetElement(i));
  }
  var radios=visible.Where(e=>e.CachedControlType==50013).ToArray();
  var modes=radios.Where(RadioChecked).Select(e=>e.CachedName).ToArray();
  if(diagnostic)Trace(new{trace="point_scope",count=visible.Count,radios=radios.Select(e=>e.CachedName).ToArray(),modes=modes});
  var target=visible.Where(e=>e.CachedName=="目标类型"||e.CachedName=="Target type").ToArray();
  if(target.Length!=1)return null;
  var position=target[0].CachedBoundingRectangle;
  if(modes.Contains("关节角")||modes.Contains("Joint positions"))return ReadJointTarget(visible,position.bottom);
  if(!modes.Contains("四元数")&&!modes.Contains("Quaternion"))return null;
  bool tcp=modes.Contains("工具位姿")||modes.Contains("Tool pose"),obj=modes.Contains("工件位姿")||modes.Contains("Object pose");
  if(tcp==obj)return null;
  int previous=position.bottom;
  var values=new List<double>();
  foreach(var axis in new[]{"X","Y","Z","w","x","y","z"}){
   var axisLabels=visible.Where(e=>e.CachedControlType==50020&&e.CachedName==axis&&
    e.CachedBoundingRectangle.top>=previous&&Math.Abs(e.CachedBoundingRectangle.left-position.left)<65).ToArray();
   if(axisLabels.Length!=1){Trace(new{trace="point_labels",axis,count=axisLabels.Length});return null;}
   var bounds=axisLabels[0].CachedBoundingRectangle;
   var editors=visible.Where(e=>{
    if(e.CachedControlType!=50016||e.CachedIsEnabled==0)return false;
    var r=e.CachedBoundingRectangle;
    return r.left>=bounds.right-4&&r.left<bounds.right+55&&Math.Abs(r.top+r.bottom-bounds.top-bounds.bottom)<18;
   }).ToArray();
   if(editors.Length!=1){Trace(new{trace="point_editors",axis,count=editors.Length});return null;}
   var number=editors[0].GetCachedPropertyValueEx(30047,1);
   if(!(number is double)||Double.IsInfinity((double)number)||Double.IsNaN((double)number))return null;
   values.Add((double)number);previous=bounds.bottom;
  }
  if(Math.Abs(values.Skip(3).Sum(x=>x*x)-1)>.001)return null;
  return new PointPose{kind=tcp?1:2,values=values.ToArray()};
 }
 PointPose ReadJointTarget(List<UIA.IUIAutomationElement> visible,int start){
  var end=visible.Where(e=>e.CachedControlType==50000&&e.CachedBoundingRectangle.top>start&&
   (e.CachedName=="设置路径点"||e.CachedName=="Set Waypoint")).ToArray();
  if(end.Length!=1)return null;
  int finish=end[0].CachedBoundingRectangle.top;
  var labels=visible.Where(e=>e.CachedControlType==50020&&(e.CachedName??"").StartsWith("J",StringComparison.Ordinal)&&
   e.CachedBoundingRectangle.top>=start&&e.CachedBoundingRectangle.bottom<finish)
   .OrderBy(e=>e.CachedBoundingRectangle.top).ToArray();
  if(labels.Length<2||labels.Length>12)return null;
  var values=new double[labels.Length];
  for(int i=0;i<labels.Length;i++){
   if(labels[i].CachedName!="J"+(i+1))return null;
   var row=labels[i].CachedBoundingRectangle;
   var fields=visible.Where(e=>{
    if(e.CachedControlType!=50016||e.CachedIsEnabled==0)return false;
    var r=e.CachedBoundingRectangle;
    return r.left>=row.right-4&&Math.Abs(r.top+r.bottom-row.top-row.bottom)<20;
   }).ToArray();
   if(fields.Length!=1)return null;
   var value=fields[0].GetCachedPropertyValueEx(30047,1);
   if(!(value is double)||Double.IsNaN((double)value)||Double.IsInfinity((double)value))return null;
   values[i]=(double)value;
  }
  return new PointPose{kind=0,values=values};
 }
 void Capture(){Guard();var timer=Stopwatch.StartNew();long current=revision;Trace(new{trace="capture",revision=current,queue=events.Count});try{labels=ReadLabels();}catch{propertyTree=null;labels=ReadLabels();}if(labels!=null)propertyTree=labels.root;Trace(new{trace="labels",found=labels!=null,elapsed_ms=timer.ElapsedMilliseconds,revision=revision});if(labels==null){Clear("no_selection","Viz 当前没有可读取的单个步骤属性");return;}
  var queue=new List<UIA.IUIAutomationElement>();IntPtr stream;while(events.TryDequeue(out stream)){try{queue.Add(Unmarshal(stream));}catch{}}
  if(nameEditor!=null)queue.Insert(0,nameEditor);if(numberEditor!=null)queue.Insert(Math.Min(1,queue.Count),numberEditor);
  Cell name=null,number=null;int reads=0;foreach(var item in queue){if(timer.ElapsedMilliseconds>5000)break;Cell c=null;try{c=Read(item);reads++;}catch{}if(c==null)continue;if(c.type==50004&&At(c,labels.name)&&c.value.Length>0){name=c;nameEditor=item;}if(c.type==50016&&At(c,labels.number)){int v;if(int.TryParse(c.value,out v)&&v>=0){number=c;numberEditor=item;}}if(name!=null&&number!=null)break;}
  if(name==null||number==null){Clear("waiting_selection_event","首次连接请在 Viz 切换选中一个定点；之后直接点选同步。");return;}
  // Read both live editors together once more after event collection. No values are inferred.
  var checkName=Read(nameEditor);var checkNumber=Read(numberEditor);if(checkName==null||checkNumber==null||name.value!=checkName.value||number.value!=checkNumber.value||!At(checkName,labels.name)||!At(checkNumber,labels.number)){nameEditor=numberEditor=null;Clear("changing","Viz 选择正在变化");signal.Set();return;}
  int task=int.Parse(number.value,CultureInfo.InvariantCulture);
  PointPose pose=null;if(stockPoint)try{pose=ReadPointPose(labels);}catch{}
  if(pose!=null){
   var check=ReadPointPose(labels);
   if(check==null||check.kind!=pose.kind||!check.values.SequenceEqual(pose.values)||Read(nameEditor).value!=name.value||Read(numberEditor).value!=number.value){Clear("changing","Viz 定点数值正在变化");return;}
  }
  string key=name.value+"\0"+task+"\0"+json.Serialize(pose);bool changed=key!=lastKey;if(changed){generation++;lastKey=key;}lastPose=pose;previous="selected";Emit(new{status=changed?"selected":"confirmed",name=name.value,task_number=task,pid=pid,created_ticks=started,revision=generation,event_revision=current,provider="Windows UIA native text event",native_pose=pose,elapsed_ms=timer.ElapsedMilliseconds,reads=reads});
 }
 void Verify(Dictionary<string,object> command){bool match=false;try{Guard();labels=ReadLabels();if(labels!=null&&nameEditor!=null&&numberEditor!=null){var n=Read(nameEditor);var id=Read(numberEditor);match=At(n,labels.name)&&At(id,labels.number)&&n.value==Convert.ToString(command["name"])&&id.value==Convert.ToString(command["task_number"],CultureInfo.InvariantCulture)&&Convert.ToInt64(command["revision"])==generation;if(match&&lastPose!=null){var actual=ReadPointPose(labels);match=actual!=null&&actual.kind==lastPose.kind&&actual.values.SequenceEqual(lastPose.values);}}}catch{}Emit(new{status="verified",match=match,request_id=command.ContainsKey("request_id")?command["request_id"]:0,revision=generation,pid=pid});if(!match){Clear("changing","Viz 选择已变化，等待重新同步");Interlocked.Increment(ref revision);signal.Set();}}
 void Run(){source=source.BuildUpdatedCache(one);labels=ReadLabels();if(labels!=null)propertyTree=labels.root;var minimal=ui.CreateCacheRequest();minimal.TreeScope=UIA.TreeScope.TreeScope_Element;ui.AddPropertyChangedEventHandler(source,UIA.TreeScope.TreeScope_Subtree,minimal,this,new[]{30045,30047});ui.AddAutomationEventHandler(20015,source,UIA.TreeScope.TreeScope_Subtree,minimal,this);Emit(new{status="listening",pid=pid,created_ticks=started});Task.Run(()=>{string line;while((line=Console.ReadLine())!=null){if(line=="exit"){exiting=true;break;}try{commands.Enqueue(json.Deserialize<Dictionary<string,object>>(line));signal.Set();}catch{}}exiting=true;signal.Set();});try{long nextCheck=-1;var checkedAt=DateTime.MinValue;var heartbeat=DateTime.UtcNow;while(!exiting){signal.WaitOne(160);if(exiting)break;Dictionary<string,object> command;while(commands.TryDequeue(out command))Verify(command);if((DateTime.UtcNow-heartbeat).TotalSeconds>2){heartbeat=DateTime.UtcNow;Emit(new{status="heartbeat",pid=pid,revision=generation});}if(lastEvent!=0&&(Stopwatch.GetTimestamp()-lastEvent)*1000/Stopwatch.Frequency<140)continue;if(revision==nextCheck&&(DateTime.UtcNow-checkedAt).TotalMilliseconds<800)continue;nextCheck=revision;checkedAt=DateTime.UtcNow;try{Capture();}catch(Exception ex){Clear("unavailable",ex.GetBaseException().Message);}}}finally{ui.RemoveAllEventHandlers();IntPtr stream;while(events.TryDequeue(out stream)){try{Unmarshal(stream);}catch{}}}}
 [DllImport("user32.dll")]static extern bool SetProcessDPIAware();
 [MTAThread]static int Main(string[] args){try{Console.OutputEncoding=new System.Text.UTF8Encoding(false);Console.InputEncoding=new System.Text.UTF8Encoding(false);SetProcessDPIAware();new VizNativeSelection(int.Parse(args[0]),args.Length>1?long.Parse(args[1]):0,args.Contains("--diagnostic"),args.Contains("--stock-point")).Run();return 0;}catch(Exception ex){Console.Error.WriteLine(ex.GetBaseException().Message);return 1;}}
}
