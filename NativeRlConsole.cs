using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MechMindExportTool {
public partial class Tool {
 Dictionary<string,object> RlSample(){
  return controlConnected&&controlAdapter=="rokae_xcore"&&(DateTime.UtcNow-controlLastSample).TotalSeconds<3
   ?Json.Value(controlLatestState,"rl_sdk") as Dictionary<string,object>:null;
 }
 static string RlRead(string file){
  if(new FileInfo(file).Length>1048576)throw new IOException("模块超过 1 MiB。");
  return File.ReadAllText(file,new UTF8Encoding(false,true));
 }
 static string RlHash(string file){
  using(var sha=SHA256.Create())using(var stream=File.OpenRead(file))
   return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
 }
 static string RlNorm(string s){return s.Replace("\r\n","\n").Replace('\r','\n');}
 static string RlDiff(string left,string right){
  var a=RlNorm(left).Split('\n');var b=RlNorm(right).Split('\n');
  int first=0,end=0;
  while(first<Math.Min(a.Length,b.Length)&&a[first]==b[first])first++;
  if(first==a.Length&&first==b.Length)return "正文一致";
  while(end<Math.Min(a.Length,b.Length)-first&&a[a.Length-end-1]==b[b.Length-end-1])end++;
  var output=new StringBuilder();
  output.AppendLine("从第 "+(first+1)+" 行开始    − 文件    + 编辑器");
  for(int i=first;i<a.Length-end;i++)output.AppendLine("− "+(i+1)+"  "+a[i]);
  for(int i=first;i<b.Length-end;i++)output.AppendLine("+ "+(i+1)+"  "+b[i]);
  return output.ToString();
 }

 // Compare an operator-supplied controller export. The installed SDK cannot read module bodies.
 static void CompareRlExport(string path,Dictionary<string,object> hashes){
  if(hashes==null||!hashes.ContainsKey("Task_List/main.mod")||!hashes.ContainsKey("Variables_List/var.json")||
    !hashes.ContainsKey("Points_List/point.json")||!hashes.ContainsKey("Task_List/MM_Module.mod"))throw new IOException("本页缺少完整程序。");
  if(new FileInfo(path).Length>=10000000)throw new IOException("工程包超过大小限制。");
  var remaining=new HashSet<string>(hashes.Keys,StringComparer.Ordinal);
  using(var zip=System.IO.Compression.ZipFile.OpenRead(path))
  using(var sha=SHA256.Create()){
   long total=0;
   foreach(var entry in zip.Entries){
    var name=entry.FullName.Replace('\\','/');
    if(name.Contains("..")||name.Contains(":")||name.StartsWith("/"))throw new IOException("工程包路径异常。");
    if(name.EndsWith("/")||name=="GZC/review.txt"||name=="GZC/project.json")continue;
    if(!remaining.Remove(name))throw new IOException("多余或重复文件 · "+name);
    if((total+=entry.Length)>32000000)throw new IOException("解压后工程过大。");
    using(var stream=entry.Open()){
     var hash=BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
     if(hash!=Json.Str(hashes,name))throw new IOException("与本页不一致 · "+name);
    }
   }
  }
  if(remaining.Count!=0)throw new IOException("缺少文件 · "+remaining.First());
 }
 Action<StackPanel> dockRl;
 Action<Dictionary<string,object>> BuildRlConsole(StackPanel panel,TextBox editor,Func<string> path,
  Func<string> saved,Action<string,string> replace,Func<bool> available,Action<object,string> send){
  var sourceTitle=SLText("");sourceTitle.TextWrapping=TextWrapping.Wrap;panel.Children.Add(sourceTitle);
  var local=new WrapPanel();panel.Children.Add(local);
  var info=SLText("");info.TextWrapping=TextWrapping.Wrap;
  var result=SLText("");result.TextWrapping=TextWrapping.Wrap;
  var conn=new WrapPanel();panel.Children.Add(conn);
  var live=new WrapPanel();panel.Children.Add(live);
  var projects=new ComboBox{MinWidth=175,MaxWidth=320,Margin=new Thickness(4),ToolTip="柜内工程 / 任务"};
  var speed=new Slider{Minimum=1,Maximum=100,Value=10,Width=158,TickFrequency=1,IsSnapToTickEnabled=true,VerticalAlignment=VerticalAlignment.Center};
  var percent=SLText("实机 10%");percent.Width=90;percent.VerticalAlignment=VerticalAlignment.Center;
  int ceiling=0;bool queued=false,changingLimit=false;
  DateTime requestedAt=DateTime.MinValue;
  var device=new StackPanel();panel.Children.Add(device);
  panel.Children.Remove(conn);panel.Children.Remove(live);device.Children.Add(conn);device.Children.Add(live);
  var loop=new CheckBox{Content="循环",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6)};
  var follow=new CheckBox{Content="跟随执行行",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6)};
  var sync=new CheckBox{Content="跟随文件",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6),
   ToolTip="仅跟随已打开的本机或共享 .mod 文件。编辑中保留草稿。"};
  var details=new TextBox{Height=135,IsReadOnly=true,IsInactiveSelectionHighlightEnabled=true,FontFamily=editor.FontFamily,
   HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Visibility=Visibility.Collapsed};
  device.Children.Add(info);device.Children.Add(result);panel.Children.Add(details);
  string session="",file="",stamp="",lastPointer="",bound="",pendingKey="",pendingOp="";
  int next=-1;bool preview=false;DateTime lastCheck=DateTime.MinValue,lastStep=DateTime.MinValue;
  var stops=new HashSet<int>();
  bool outstanding=false;
  Func<bool> connected=()=>controlConnected&&controlAdapter=="rokae_xcore"&&(DateTime.UtcNow-controlLastSample).TotalSeconds<3;
  Func<bool> online=()=>RlSample()!=null&&!Json.Bool(RlSample(),"disconnected");
  Func<Dictionary<string,object>> choice=()=>projects.SelectedItem==null?null:
   ((ComboBoxItem)projects.SelectedItem).Tag as Dictionary<string,object>;
  Func<string> key=()=>Json.Write(choice());
  Action<string> show=text=>{details.Text=text;details.Visibility=Visibility.Visible;details.ScrollToHome();};
  Action reset=()=>{next=-1;preview=false;stops.Clear();lastPointer="";details.Visibility=Visibility.Collapsed;};
  editor.TextChanged+=(s,e)=>reset();
  Action<int> mark=index=>{
   int start=editor.GetCharacterIndexFromLineIndex(index);
   if(start<0)return;
   editor.Select(start,editor.GetLineLength(index));editor.ScrollToLine(index);
  };
  Action step=()=>{
   if(next<0)next=Math.Max(0,editor.GetLineIndexFromCharacterIndex(editor.CaretIndex));
   if(next>=editor.LineCount){preview=false;next=0;result.Text="已到文件末尾";return;}
   mark(next);next++;
   result.Text="本地第 "+next+" 行 · 仅逐行查看，不执行 RL 逻辑或运动";
   if(stops.Contains(next)){preview=false;result.Text+=" · 到达书签";}
  };
  var compare=SLButton("比较文件",()=>{
   try{
    var picker=new Microsoft.Win32.OpenFileDialog{Filter="RobotAssist 导出模块或工程|*.mod;*.zip",FileName=Path.GetFileName(path())};
    if(picker.ShowDialog()!=true)return;
    preview=false;follow.IsChecked=false;
    string other=RlModuleFile(picker.FileName);
    if(other!=null)show(picker.FileName+" · "+Path.GetFileName(other)+"\r\n"+RlDiff(RlRead(other),editor.Text));
   }catch(Exception ex){result.Text=ex.Message;}
  });
  local.Children.Add(compare);
  local.Children.Add(SLButton("重新读入",()=>{
   try{
    string source=path(),text=RlRead(source);
    if(RlNorm(text)!=RlNorm(editor.Text)){
     preview=false;follow.IsChecked=false;show(RlDiff(text,editor.Text));
     if(MessageBox.Show("使用磁盘文件替换编辑区？当前草稿将先备份到本机。","重新读入",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
     string backup=SaveRokaeProgramCopy(source,Path.Combine(settingsFolder,"RL备份"),editor.Text);
     replace(source,text);result.Text="已读入 · 草稿备份 "+backup;
    }else result.Text="文件与编辑区一致";
   }catch(Exception ex){result.Text=ex.Message;}
  }));
  local.Children.Add(sync);
  local.Children.Add(SLButton("本地单步",()=>{follow.IsChecked=false;preview=false;step();}));
  sync.Checked+=(s,e)=>stamp="";
  editor.PreviewMouseDown+=(s,e)=>{next=-1;preview=false;};
  var play=SLButton("逐行预览",()=>{follow.IsChecked=false;preview=!preview;});
  local.Children.Add(play);
  local.Children.Add(SLButton("切换书签",()=>{
   int line=editor.GetLineIndexFromCharacterIndex(editor.CaretIndex)+1;
   if(!stops.Add(line))stops.Remove(line);
   result.Text="预览暂停行  "+(stops.Count==0?"无":String.Join("、",stops.OrderBy(x=>x)));
  }));
  local.Children.Add(SLButton("回到光标",()=>{next=-1;preview=false;details.Visibility=Visibility.Collapsed;}));
  string checkedKey="",lastStatus="",prepared="";
  Func<string> modeLabel=()=>boardRunMode=="step"?"流程单步":boardRunMode=="cycle"?"单循环":"连续运行";
  Func<bool> onBoard=()=>boardControls!=null&&device.Parent==boardControls;
  Func<bool> matched=()=>onBoard()&&String.IsNullOrEmpty(boardLock)&&bound!=""&&bound==key()&&checkedKey==bound&&session==controlSession&&online();
  projects.SelectionChanged+=(s,e)=>checkedKey="";
  var verify=SLButton("比对柜内导出包",()=>{
   checkedKey="";
   try{
    string target=key(),current=session;
    var zip=PickFile("所选任务的柜内导出包 (*.zip)|*.zip");
    if(String.IsNullOrEmpty(zip))return;
    CompareRlExport(zip,boardHashes);
    if(!onBoard()||!online()||current!=controlSession||target!=bound||target!=key())throw new IOException("任务或连接已变化。");
    prepared="";checkedKey=target;result.Text="导出文件一致 · SDK 无法核验柜内实时正文";
   }catch(Exception ex){result.Text=ex.GetBaseException().Message;}
  });
  verify.ToolTip="比对控制柜导出的 ZIP 与本页生成的模块、点位和变量。不能直接读取柜内正文。";
  int quickEpoch=-1;
  DateTime quickExpiry=DateTime.MinValue;
  Action<string> request=op=>{
   try{
    if(!available()||!connected()||session!=controlSession||outstanding){result.Text="请先连接珞石 xCore，等待新状态。";return;}
    bool fromBoard=onBoard();
    if(fromBoard&&op=="run"&&!matched())throw new InvalidOperationException("请先比对当前任务的柜内导出包。");
    string current=session,project=Json.Str(choice(),"project"),task=Json.Str(choice(),"task");
    string filePath="",sha="",identity=Json.Str(controlLatestState,"identity");
    int rate=(int)speed.Value;
    bool repeat=!fromBoard&&loop.IsChecked==true;
    string plan=fromBoard?boardRunMode:"";
    if(fromBoard&&op=="run"&&prepared!=bound)throw new Exception("请先回 Main 检查工程。");
    string warning="";
    if(op=="open"&&quickEpoch<0)warning="SDK 初始化可能重置运动。请确认设备已停稳、现场允许接入。";
    if(op=="close")warning="断开 SDK 不会停止运行中的机器人。";
    if(op=="load")warning="切换到 RL 控制并仅加载所选任务。确认没有其他控制端操作。";
    if(op=="main")warning="将程序指针复位到 Main。";
    if(op=="run"&&!fromBoard&&file.Length>0&&RlNorm(saved())!=RlNorm(editor.Text))throw new InvalidOperationException("当前草稿尚未保存，请先另存并核对柜内版本。");
    if(op=="run")warning="实体机器人将执行柜内程序，编辑区不会自动上传。\n"+
      (fromBoard?modeLabel()+(plan=="step"?" · 在下一步骤边界暂停，可能包含夹具动作":plan=="cycle"?" · 在下一次释放确认后暂停":" · 按工程分支持续执行"):repeat?"连续循环":"单次运行")+" · "+rate+"%（运行期间滑块实时调速上限）。请确认程序、工具、路径、人员隔离和现场联锁。";
    if(fromBoard&&op=="run")warning+="\n仅比对了所选文件。请确认该文件刚从当前柜内任务导出，程序未变更且已通过现场验证。";
    if(op=="module"||op=="package"){
     if(op=="module"){
      filePath=path();
      if(filePath.Length==0||RlNorm(RlRead(filePath))!=RlNorm(editor.Text))throw new IOException("请先另存草稿，再上传该文件。");
     }else{
      filePath=PickFile("珞石 RL 工程压缩包 (*.zip)|*.zip");
      if(String.IsNullOrEmpty(filePath))return;
     }
     if(new FileInfo(filePath).Length>=10000000)throw new IOException("请使用小于 10 MB 的文件。");
     sha=RlHash(filePath);
     if(fromBoard){
      CompareRlExport(filePath,boardHashes);
      if(sha!=RlHash(filePath))throw new IOException("工程包已变化。");
     }
     warning="导入 "+filePath+"\n保留同名原件，不自动加载或运行。";
    }
    if(warning.Length>0&&MessageBox.Show(identity+"\n"+(op=="open"||op=="package"?"":project+" / "+task+"\n")+warning,
     "确认现场操作",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
    if((fromBoard&&plan!=boardRunMode)||fromBoard!=onBoard()||(fromBoard&&op=="run"&&!matched())||project!=Json.Str(choice(),"project")||task!=Json.Str(choice(),"task"))
     throw new Exception("模式或任务已变化，请重新核对。");
    if(current!=controlSession||!connected()||!available())throw new Exception("连接已变化，请重新确认。");
    if(op=="rate"&&(ceiling<rate||bound!=key()||!Json.Bool(controlLatestState,"running")||Json.Bool(controlLatestState,"alarm",true)))return;
    if(op!="rate"&&op!="run"&&op!="pause"){
     prepared="";
     if(op!="main")checkedKey="";
    }
    pendingOp=op;pendingKey=key();result.Text="";
    if(op=="load"||op=="module"||op=="package"||op=="close")bound="";
    send(new{action="program_online_rl",session=current,op=op,project=project,task=task,rate=rate,loop=repeat,plan=plan,
      path=filePath,sha=sha,confirm=true,at=(DateTime.UtcNow-new DateTime(1970,1,1)).TotalSeconds},"正在请求珞石控制器…");
    outstanding=!available();
   }catch(Exception e){result.Text=e.GetBaseException().Message;}
  };
  var quick=SLButton("连接并读取任务",()=>{
   try{
    if(!onBoard()||controlBusy||controlConnected||!CanConnectStandardSavedRobot("rokae_xcore"))return;
    bool visible=controlWindow!=null&&controlWindow.IsVisible;
    ShowRobotControl();
    if(!visible)controlWindow.Hide();
    StationControlProfile();
    if(controlAdapter!="rokae_xcore"||controlHost.Text.Trim()!=Json.Str(stationRobotProfile,"host"))
     throw new InvalidOperationException("连接参数已变化，请打开连接设置核对。");
    string address=controlHost.Text.Trim()+":"+controlPort.Text.Trim();
    if(MessageBox.Show(address+"\n将连接控制柜并接入 SDK 读取任务。SDK 初始化可能重置运动，请确认已停稳并允许接入。","连接珞石",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
    if(!onBoard()||controlBusy||controlConnected||controlAdapter!="rokae_xcore"||address!=controlHost.Text.Trim()+":"+controlPort.Text.Trim())return;
    ControlConnect();quickEpoch=controlEpoch;quickExpiry=DateTime.UtcNow.AddSeconds(8);
   }catch(Exception ex){result.Text=ex.GetBaseException().Message;}
  });
  quick.HorizontalAlignment=HorizontalAlignment.Left;quick.Visibility=Visibility.Collapsed;
  device.Children.Insert(0,quick);
  var connect=SLButton("接入 SDK",()=>request(online()?"close":"open"));
  conn.Children.Add(connect);conn.Children.Add(projects);
  conn.Children.Add(SLButton("刷新任务",()=>request("list")));
  var load=SLButton("加载任务",()=>request("load"));conn.Children.Add(load);conn.Children.Add(verify);
  var upload=SLButton("上传模块",()=>request("module"));conn.Children.Add(upload);
  var package=SLButton("导入工程",()=>request("package"));conn.Children.Add(package);
  var main=SLButton("回 Main",()=>request("main"));live.Children.Add(main);
  live.Children.Add(percent);live.Children.Add(speed);live.Children.Add(loop);
  var run=SLButton("运行一次",()=>request("run"),true);live.Children.Add(run);
  var pause=SLButton("请求暂停",()=>request("pause"));live.Children.Add(pause);
  live.Children.Add(follow);
  follow.Checked+=(s,e)=>{preview=false;lastPointer="";};
  follow.Unchecked+=(s,e)=>details.Visibility=Visibility.Collapsed;
  dockRl=host=>{
   quickEpoch=-1;queued=false;prepared="";checkedKey="";lastStatus="";follow.IsChecked=false;
   var dest=host??panel;
   if(device.Parent==dest)return;
   ((Panel)device.Parent).Children.Remove(device);dest.Children.Add(device);
   upload.Visibility=package.Visibility=follow.Visibility=host==null?Visibility.Visible:Visibility.Collapsed;
  };
  speed.ValueChanged+=(s,e)=>{
   percent.Text="实机 "+(int)speed.Value+"%";
   if(changingLimit)return;
   requestedAt=DateTime.UtcNow;
   queued=ceiling>0&&speed.IsEnabled&&speed.IsVisible&&Json.Bool(controlLatestState,"running");
  };
  var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};
  Action tick=()=>{
   if(!panel.IsVisible&&!device.IsVisible){preview=false;return;}
   bool ready=connected(),sdk=online();
   string nowSession=controlConnected?controlSession:"";
   if(outstanding&&available()&&!controlBusy)outstanding=false;
   if(session!=nowSession){
    checkedKey="";lastStatus="";
    outstanding=false;session=nowSession;projects.Items.Clear();bound="";loop.IsChecked=follow.IsChecked=false;
    ceiling=0;queued=false;speed.Value=10;result.Text="";lastPointer="";
   }
   if(file!=path()){file=path();stamp="";sync.IsChecked=false;reset();}
   sourceTitle.Visibility=file.Length==0?Visibility.Collapsed:Visibility.Visible;
   if(sourceTitle.Text!=Path.GetFileName(file)){sourceTitle.Text=Path.GetFileName(file);sourceTitle.ToolTip=file;}
   local.IsEnabled=file.Length>0&&available();
   sync.IsEnabled=!file.StartsWith(Path.Combine(cacheFolder,"rl_modules")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
   conn.Visibility=controlConnected?Visibility.Visible:Visibility.Collapsed;
   foreach(UIElement item in conn.Children)item.Visibility=sdk||item==connect?Visibility.Visible:Visibility.Collapsed;
   bool board=onBoard();
   quick.Visibility=board&&!controlConnected&&!controlBusy&&CanConnectStandardSavedRobot("rokae_xcore")?Visibility.Visible:Visibility.Collapsed;
   if(quickEpoch>=0){
    if(!board||quickEpoch!=controlEpoch||DateTime.UtcNow>quickExpiry||sdk)quickEpoch=-1;
    else if(ready&&available()&&!controlBusy){
     try{
      if(Json.Value(controlLatestState,"running") is bool&&!Json.Bool(controlLatestState,"running")&&!Json.Bool(controlLatestState,"alarm",true))request("open");
      else result.Text="未接入 SDK，请核对运行和报警状态。";
     }finally{quickEpoch=-1;}
    }
   }
   if(device.Parent!=panel)upload.Visibility=Visibility.Collapsed;
   package.Content=board?"同步工程":"导入工程";
   package.ToolTip=board?"核对本页导出包后导入新副本，不覆盖、不启动":null;
   if(device.Parent!=panel&&!board)package.Visibility=Visibility.Collapsed;
   verify.Visibility=board&&sdk?Visibility.Visible:Visibility.Collapsed;
   info.Visibility=board?Visibility.Collapsed:Visibility.Visible;
   if(!board||!sdk||!ready||Json.Bool(controlLatestState,"alarm",true))checkedKey="";
   conn.IsEnabled=ready&&available();
   live.Visibility=sdk?Visibility.Visible:Visibility.Collapsed;
   connect.Content=sdk?"断开 SDK":"接入 SDK";
   bool idle=ready&&available()&&sdk&&Json.Value(controlLatestState,"running") is bool&&!Json.Bool(controlLatestState,"running")&&!Json.Bool(controlLatestState,"alarm",true);
   upload.IsEnabled=idle&&file.Length>0&&choice()!=null;package.IsEnabled=idle&&(!board||String.IsNullOrEmpty(boardLock));
   load.IsEnabled=idle&&choice()!=null;
   main.IsEnabled=idle&&choice()!=null&&bound==key();
   loop.Visibility=board?Visibility.Collapsed:Visibility.Visible;
   if(board)loop.IsChecked=false;
   run.Content=board?(boardRunMode=="step"?"下一步":boardRunMode=="cycle"?"运行单循环":"连续运行"):loop.IsChecked==true?"循环运行":"运行一次";
   verify.IsEnabled=main.IsEnabled&&String.IsNullOrEmpty(boardLock);
   if(board)main.IsEnabled=main.IsEnabled&&matched();
   main.Content=board?"回 Main 并检查":"回 Main";
   if(board&&!matched()&&pendingOp!="main")prepared="";
   run.ToolTip=board&&!matched()?"请先加载任务并比对柜内导出包。":null;
   run.IsEnabled=main.IsEnabled&&Json.Bool(controlLatestState,"servo")&&(!board||(matched()&&prepared==bound&&Json.Bool(RlSample(),"automatic")));
   bool running=ready&&sdk&&Json.Bool(controlLatestState,"running");
   if(!ready||!sdk||Json.Bool(controlLatestState,"alarm",true)||choice()==null||key()!=bound){ceiling=0;queued=false;}
   if(!running)queued=false;
   if(idle&&ceiling>0&&!outstanding&&pendingOp!="run")ceiling=0;
   changingLimit=true;speed.Maximum=running&&ceiling>0?ceiling:100;changingLimit=false;
   if((DateTime.UtcNow-requestedAt).TotalSeconds>1||!speed.IsVisible)queued=false;
   speed.IsEnabled=idle||(running&&ceiling>0&&Json.Bool(controlLatestState,"servo"));
   loop.IsEnabled=idle;
   projects.IsEnabled=!running;
   if(queued&&speed.IsEnabled&&running&&available()&&!outstanding&&!controlBusy){queued=false;request("rate");}
   pause.IsEnabled=ready&&sdk&&available();
   if(running&&ceiling>0&&pendingOp=="run")pendingOp="active";
   if(!sdk){follow.IsChecked=false;if(!controlConnected||Json.Bool(RlSample(),"disconnected"))bound="";}
   var sample=RlSample();
   var pointer=Json.Value(sample,"pointer") as Dictionary<string,object>;
   string text=!ready?"本地编辑 · 实机单步请使用示教器「下一步」":!sdk?"标准接口只读 · 按需接入 SDK 查看执行行":"实机单步请使用示教器「下一步」";
   if(sample!=null){
    text+="  "+Json.Str(sample,"issue");
    foreach(string k in new[]{"axes","tcp"}){
     var vals=Numbers(Json.Value(sample,k));
     if(vals.Length==6)text+="\n"+(k=="axes"?"六轴 °  ":"TCP · 工件系 mm / °  ")+String.Join("   ",vals.Select(x=>x.ToString("0.##")));
    }
   }
   if(pointer!=null){
    int line=(int)Json.Num(pointer,"line");
    string name=Json.Str(pointer,"file");
    text+="\n"+Json.Str(pointer,"task")+"   执行 "+name+" : "+line+"   前瞻 "+Json.Str(pointer,"ahead")+" : "+Json.Num(pointer,"next");
    if(follow.IsChecked==true){
     if(file.Length==0||!String.Equals(Path.GetFileName(file),Path.GetFileName(name),StringComparison.OrdinalIgnoreCase)||
        RlNorm(editor.Text)!=RlNorm(saved())||line<1||line>editor.LineCount){
      text+=" · 请打开同名、与柜内一致的已保存模块";details.Visibility=Visibility.Collapsed;lastPointer="";
     }else{
      string keyNow=name+"|"+line;
      if(lastPointer!=keyNow){
       var parts=RlNorm(editor.Text).Split('\n');
       int begin=Math.Max(0,line-4),end=Math.Min(parts.Length,line+4);
       var previewText=new StringBuilder();
       int start=0,length=0;
       for(int i=begin;i<end;i++){
        previewText.Append(i==line-1?"▶  ":"   ").Append((i+1).ToString().PadLeft(4)).Append("    ");
        if(i==line-1){start=previewText.Length;length=parts[i].Length;}
        previewText.AppendLine(parts[i]);
       }
       show(previewText.ToString());details.Select(start,length);
       lastPointer=keyNow;
      }
      text+=" · 同名参考，柜内正文未校验";
     }
    }
   }else if(follow.IsChecked==true){text+=" · 等待执行行事件";details.Visibility=Visibility.Collapsed;lastPointer="";}
   if(board){
    bool same=matched();
    string stateLabel=!ready?"控制柜未连接":!sdk?"等待接入 SDK":Json.Bool(controlLatestState,"alarm",true)?"控制柜报警":running?"实机运行中":"已连接";
    bool aligned=same&&pointer!=null&&Json.Str(pointer,"task")==Json.Str(choice(),"task");
    string hint=!ready?"显示本地程序，未上传。请先连接珞石控制柜。":!sdk?"选择接入 SDK 读取任务和六轴状态。":
      !String.IsNullOrEmpty(boardLock)?boardLock:same?"导出文件一致 · 柜内正文未实时读回":"请加载任务并比对柜内导出包。";
    if(ready&&sdk){
     stateLabel+=" · "+modeLabel()+" · "+(Json.Value(sample,"automatic") is bool?(Json.Bool(sample,"automatic")?"自动":"非自动"):"模式未知")+" · 伺服"+RokaeFlag(controlLatestState,"servo","开","关");
     if(same&&prepared!=bound)hint="请回 Main 并检查柜内工程";
    }
    if(pointer!=null&&Json.Num(pointer,"next")>0)hint+=" · 前瞻 "+Json.Str(pointer,"ahead")+" L"+Json.Num(pointer,"next");
    if(pointer!=null)hint+=" · 执行 "+Json.Str(pointer,"task")+" · "+Json.Str(pointer,"file")+" L"+Json.Num(pointer,"line");
    if(sample!=null&&!String.IsNullOrEmpty(Json.Str(sample,"issue")))hint+=" "+Json.Str(sample,"issue");
    var message=new{kind="rl-device",state=stateLabel,detail=hint,@checked=aligned,running=running,
     pointer=aligned?new{file=Path.GetFileName(Json.Str(pointer,"file")),line=Json.Num(pointer,"line")}:null};
    string value=Json.Write(message);
    if(value!=lastStatus){lastStatus=value;BoardPost(message);}
   }
   if(info.Text!=text)info.Text=text;
   if(sync.IsChecked==true&&sync.IsEnabled&&local.IsEnabled&&(DateTime.UtcNow-lastCheck).TotalSeconds>1){
    lastCheck=DateTime.UtcNow;
    try{
     string tag=File.GetLastWriteTimeUtc(file).Ticks.ToString()+"/"+new FileInfo(file).Length;
     if(tag!=stamp){
      string disk=RlRead(file);stamp=tag;
      if(RlNorm(disk)!=RlNorm(saved())){
       if(RlNorm(editor.Text)==RlNorm(saved())){replace(file,disk);result.Text="已同步磁盘文件";}
       else{sync.IsChecked=false;follow.IsChecked=false;show(RlDiff(disk,editor.Text));result.Text="检测到双方改动，已保留草稿并暂停跟随。";}
      }
     }
    }catch(Exception e){sync.IsChecked=false;result.Text=e.Message;}
   }
   if(preview&&local.IsEnabled&&(DateTime.UtcNow-lastStep).TotalMilliseconds>600){lastStep=DateTime.UtcNow;step();}
   play.Content=preview?"暂停预览":"逐行预览";
  };
  timer.Tick+=(s,e)=>tick();
  device.IsVisibleChanged+=(s,e)=>{if(device.IsVisible){timer.Start();tick();}else if(!panel.IsVisible)timer.Stop();};
  panel.Loaded+=(s,e)=>{timer.Start();tick();};
  panel.IsVisibleChanged+=(s,e)=>{if(!panel.IsVisible){preview=false;if(!device.IsVisible)timer.Stop();}else{timer.Start();tick();}};
  panel.Unloaded+=(s,e)=>{timer.Stop();preview=false;};
  return data=>{
   outstanding=false;
   if(session!=controlSession)return;
   var response=Json.Value(data,"program") as Dictionary<string,object>;
   if(response==null){ceiling=0;queued=false;result.Text=Json.Str(data,"message");bound="";return;}
   if(pendingOp=="run"){ceiling=(int)Json.Num(response,"ceiling");queued=false;}
   if(pendingOp=="pause"){ceiling=0;queued=false;}
   if(pendingOp=="load")bound=pendingKey;
   if(pendingOp=="main"&&pendingKey==bound&&Json.Bool(response,"prepared"))prepared=bound;
   if(pendingOp=="close"||pendingOp=="open"||pendingOp=="list"){
    projects.Items.Clear();
    foreach(var item in Json.Rows(Json.Value(response,"items")))
     projects.Items.Add(new ComboBoxItem{Content=Json.Str(item,"project")+" / "+Json.Str(item,"task"),Tag=item});
    if(projects.Items.Count==1)projects.SelectedIndex=0;
   }
   result.Text=Json.Str(response,"message","任务列表已刷新");
  };
 }
}
}
