using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace MechMindExportTool {
public partial class Tool {
 bool nbPreviewVisible;
 string lastRlDraft="";
 StackPanel BuildVizSimulation(StackPanel manual){
  var body=new StackPanel();
  var modes=new WrapPanel();body.Children.Add(modes);
  var sim=new StackPanel();body.Children.Add(sim);body.Children.Add(manual);
  var head=new WrapPanel();var feed=new WrapPanel();var playback=new WrapPanel();
  sim.Children.Add(head);
  var moreVision=new Expander{Header="Vision 快照与草稿工具",Content=feed,Margin=new Thickness(5)};
  sim.Children.Add(moreVision);
  var info=SLText("");info.TextWrapping=TextWrapping.Wrap;sim.Children.Add(info);
  var grid=new Grid{Height=415,Margin=new Thickness(0,6,0,6)};
  grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(55,GridUnitType.Star)});
  grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(45,GridUnitType.Star)});
  var inspector=new SimInspector(this);
  var connection=new VisionConnection(this);
  inspector.panel.Children.Add(connection.pane);
  feed.Children.Add(SLButton("Vision 通信",connection.Open));
  grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(267)});
  var properties=new ScrollViewer{Content=inspector.panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
  Grid.SetColumn(properties,2);grid.Children.Add(properties);
  var code=new TextBox{AcceptsReturn=true,AcceptsTab=true,FontFamily=new FontFamily("Consolas"),FontSize=14,
   IsInactiveSelectionHighlightEnabled=true,SelectionOpacity=.66,SelectionBrush=Brushes.DodgerBlue,
   VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
   Padding=new Thickness(7),Margin=new Thickness(0,0,7,0),MaxLength=1048576};
  grid.Children.Add(code);
  // Keep the native text buffer for line offsets, undo and the existing RL parser.
  code.Opacity=0;code.IsHitTestVisible=false;code.Focusable=false;
  int activeLine=-1;
  rlEditorHost=new Grid{Margin=new Thickness(0,0,6,0)};
  grid.Children.Add(rlEditorHost);
  var stage=new Grid{ClipToBounds=true,Background=new SolidColorBrush(Color.FromRgb(24,39,58))};
  Grid.SetColumn(stage,1);grid.Children.Add(stage);sim.Children.Add(grid);
  var camera=new PerspectiveCamera{FieldOfView=44};
  var viewport=new Viewport3D{Camera=camera};
  var view=new ModelVisual3D();viewport.Children.Add(view);stage.Children.Add(viewport);
  var orbit=new GzcOrbitController(camera);orbit.SyncLegacy(-45,23,new Point3D(0,0,.85),4);
  orbit.Bind(stage,()=>{});
  Action fit=()=>{
   if(view.Content==null)return;
   var b=view.Content.Bounds;if(b.IsEmpty)return;
   orbit.Center=new Point3D(b.X+b.SizeX/2,b.Y+b.SizeY/2,b.Z+b.SizeZ/2);
   orbit.Distance=GzcOrbitController.FitDistance(b,stage.RenderSize,camera.FieldOfView);orbit.Apply(true);
  };
  var trail=new NbPath(stage,orbit);
  GzcViewNavigation.Add(stage,orbit,()=>{},fit);
  var label=new TextBlock{Foreground=Brushes.White,Background=new SolidColorBrush(Color.FromArgb(175,14,30,49)),
   HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Bottom,Padding=new Thickness(8),IsHitTestVisible=false};
  stage.Children.Add(label);
  sim.Children.Add(playback);
  var status=SLText("仅本地仿真。Viz 提供模型和关节，抓取点取自 Mech-Vision 输出。");
  status.TextWrapping=TextWrapping.Wrap;sim.Children.Add(status);
  var trace=new CheckBox{Content="显示轨迹",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(5),IsChecked=true};
  var jobs=new ComboBox{MinWidth=175,MaxWidth=240,Margin=new Thickness(4),ToolTip="Vision 工程"};
  var points=new ComboBox{Width=92,Margin=new Thickness(4),ToolTip="Vision 结果序号"};
  var down=new CheckBox{Content="吸具朝下",IsChecked=true,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(5)};
  var rate=new Slider{Minimum=.1,Maximum=8,Value=1,TickFrequency=.1,IsSnapToTickEnabled=true,Width=145,VerticalAlignment=VerticalAlignment.Center,ToolTip="仿真倍率 · 拖动即时生效"};
  var rateText=SLText("仿真 1.0×");rateText.Width=88;rateText.VerticalAlignment=VerticalAlignment.Center;
  var pointSpeed=new ComboBox{Width=118,Margin=new Thickness(4),ToolTip="选中运动的 RL 速度 · 关节百分比"};
  foreach(var pair in SimMove.Rates)pointSpeed.Items.Add(new ComboBoxItem{Content="v"+pair.Key+"  ·  "+pair.Value+"%",Tag=pair.Key});
  var sync=new CheckBox{Content="同步机器人",Margin=new Thickness(8),VerticalAlignment=VerticalAlignment.Center,ToolTip="只读跟随实机六轴，点击更新位姿才改写选中点"};
  var tick=new DispatcherTimer(DispatcherPriority.Render){Interval=TimeSpan.FromMilliseconds(20)};
  var clock=new Stopwatch();
  NbArm robot=null;
  GzcVizLiveLayer layer=null,source=null;
  string project="",file="",baseline="",planText="";
  int epoch=-1,cursor=-1,index=-1,revision=0;
  double[] q=null,homePose=null,from=null;
  bool continuous=false,dirty=false,loading=false;
  double duration=1;
  List<SimMove> plan=null;
  Dictionary<string,object> capturedFrame=null;
  string capturedDigest=null;
  bool needsCache=false;
  Func<bool> same=()=>robot!=null&&layer!=null&&capturedFrame!=null;
  Func<bool> linked=()=>same()&&source!=null&&epoch==liveEpoch&&liveConnected&&!livePointsOnly&&!liveLoading&&liveProject==project&&source==liveRobot;
  Action<int> display=i=>inspector.Display(i<0||plan==null?new SimState():SimState.At(plan,i+1));
  bool importing=false;
  int[] importedRules=null;
  Action<int[]> applyRules=values=>{
   importing=true;
   try{for(int j=0;j<3;j++)inspector.limits[j].SelectedIndex=values[j];}finally{importing=false;}
   if(robot!=null)robot.locks=values;
  };
  Func<string,string> configured=text=>{
   var config=VisionConnection.Put(text,VisionConnection.Prefix,connection.Line());
   return VisionConnection.Put(config,VisionConnection.Rules,VisionConnection.Rules+Math.Max(0,inspector.limits[0].SelectedIndex)+" "+Math.Max(0,inspector.limits[1].SelectedIndex)+" "+Math.Max(0,inspector.limits[2].SelectedIndex));
  };
  inspector.Changed=()=>{
   if(importing||robot==null)return;
   if(index>=0){tick.Stop();clock.Reset();index=-1;continuous=false;code.IsReadOnly=false;}
   robot.locks=inspector.limits.Select(c=>c.SelectedIndex).ToArray();
   importedRules=robot.locks;
   status.Text="已更新约束 · 播放时检查原点位，重新生成可重选逆解";
  };
  Action publish=()=>{};
  Action stop=()=>{tick.Stop();clock.Reset();continuous=false;index=-1;from=null;code.IsReadOnly=false;publish();};
  Action guard=()=>{
   if(!same()||!sim.IsVisible)throw new Exception("请先读取当前 Viz 机器人和场景。");
  };
  Action<double[]> draw=v=>{
   if(!robot.Valid(v))throw new Exception("六轴超限。");
   var frames=robot.Frames(v);
   for(int i=0;i<8;i++)layer.Models[i==7?"ee":"link:"+i].Transform=new MatrixTransform3D(frames[i]);
   var end=frames[8];trail.Track(end);
   q=(double[])v.Clone();
   label.Text=String.Format("TCP mm   {0:0.0}   {1:0.0}   {2:0.0}\nJ°   {3}",end.OffsetX*1000,end.OffsetY*1000,end.OffsetZ*1000,
    String.Join("   ",q.Select(x=>(x*NbArm.D).ToString("0.0"))));
  };
  Action refreshPath=()=>{if(trace.IsChecked==true&&plan!=null&&plan.Count<=1200)trail.Trace(robot,homePose,plan);else trail.Clear();};
  trace.Checked+=(s,e)=>refreshPath();trace.Unchecked+=(s,e)=>refreshPath();
  Action parse=()=>{
   guard();
   if(plan==null||code.Text!=planText){plan=SimMove.Parse(code.Text,robot);planText=code.Text;refreshPath();}
  };
  Action<int> select=i=>{
   int row=plan[i].line;activeLine=row;
   code.UpdateLayout();
   if(row<code.LineCount){
    int at=code.GetCharacterIndexFromLineIndex(row);
    if(at>=0)code.Select(at,code.GetLineLength(row));
    code.ScrollToLine(Math.Max(0,row-6));code.ScrollToHorizontalOffset(0);
   }
  };
  Func<int> stepAtCaret=()=>{
   int row=code.GetLineIndexFromCharacterIndex(code.CaretIndex);
   int i=plan.FindIndex(x=>row>=x.first&&row<=x.line);
   if(i<0)throw new Exception("请点选流程指令或运动行。");
   return i;
  };
  Func<int> chosen=()=>{
   int i=stepAtCaret();
   if(plan[i].Logic)throw new Exception("逻辑步骤没有运动点位，请点选运动行。");
   return i;
  };
  double factor=1,elapsed=0;
  Action advance=()=>{elapsed+=clock.Elapsed.TotalSeconds*factor;clock.Reset();if(tick.IsEnabled)clock.Start();};
  rate.ValueChanged+=(s,e)=>{advance();factor=rate.Value;rateText.Text="仿真 "+factor.ToString("0.0")+"×";};
  Action showSpeed=()=>{
   if(plan==null){pointSpeed.SelectedItem=null;return;}
   int row=code.GetLineIndexFromCharacterIndex(code.CaretIndex);
   inspector.title.Text="指令编辑   ·   L"+(row+1);
   var m=plan.Find(x=>row>=x.first&&row<=x.line);
   pointSpeed.SelectedItem=m==null||m.Logic?null:pointSpeed.Items.Cast<ComboBoxItem>().First(x=>(int)x.Tag==m.speed);
  };
  code.SelectionChanged+=(s,e)=>showSpeed();
  bool following=false;
  Action detach=()=>{sync.IsChecked=false;following=false;};

  Matrix3D lineStart=Matrix3D.Identity,lineEnd=Matrix3D.Identity;
  bool linear=false;
  Action<int> begin=i=>{
   if(i<0||i>=plan.Count){stop();status.Text="已到末尾，点击复位从头开始。";return;}
   var before=SimState.At(plan,i);
   if(!plan[i].Logic){
    int flip=robot.Flip(q,plan[i].q,before.held!=null);
    if(flip!=0)throw new Exception("第 "+(plan[i].line+1)+" 行违反不翻"+" 肩肘腕"[flip]+"约束，已停止。");
   }
   inspector.Display(before);
   if(plan[i].signal!=null&&plan[i].signal.op=="DI")inspector.input.Text=plan[i].signal.port.ToString();
   index=i;from=(double[])q.Clone();
   detach();duration=plan[i].Seconds(from,robot.jointLimit);
   linear=false;
   if(plan[i].Linear){
    lineStart=robot.Frames(from)[8];lineEnd=robot.Frames(plan[i].q)[8];
    var orientation=lineStart;
    orientation.OffsetX=lineEnd.OffsetX;orientation.OffsetY=lineEnd.OffsetY;orientation.OffsetZ=lineEnd.OffsetZ;
    linear=NbArm.Error(orientation,lineEnd)<1e-6;
   }
   select(i);code.IsReadOnly=true;publish();
   status.Text="步骤 "+(i+1)+" / "+plan.Count+" · RL 第 "+(plan[i].line+1)+" 行 · "+plan[i].description+
    (plan[i].Logic?"":" · v"+plan[i].speed+(linear?" · 直线":" · 关节"))+" · 离线";
   elapsed=0;clock.Restart();tick.Start();
  };
  tick.Tick+=(s,e)=>{
   try{
    guard();
    advance();double t=duration<=0?1:Math.Min(1,elapsed/duration);
    var io=plan[index].signal;
    if(io!=null&&io.op=="DI"){
     int value;
     if(!inspector.inputs.TryGetValue(io.port,out value)||value!=io.bit){
      if(io.ms>0&&elapsed*1000>=io.ms)throw new Exception(io+" · 等待超时，未执行下一步");
      status.Text=io+" · 请在右侧「夹具映射与模拟 DI」置值";return;
     }
     t=1;
    }
    if(linear&&t<1){
     var pose=lineStart;
     pose.OffsetX+=(lineEnd.OffsetX-lineStart.OffsetX)*t;
     pose.OffsetY+=(lineEnd.OffsetY-lineStart.OffsetY)*t;
     pose.OffsetZ+=(lineEnd.OffsetZ-lineStart.OffsetZ)*t;
     draw(robot.Solve(pose,q,SimState.At(plan,index).held!=null));
    }else if(!plan[index].Logic||!continuous)draw(from.Select((x,j)=>x+(plan[index].q[j]-x)*t).ToArray());
    if(t>=1){cursor=index;display(cursor);if(continuous&&cursor+1<plan.Count)begin(cursor+1);else{stop();status.Text="步骤 "+(cursor+1)+" / "+plan.Count+" · 第 "+(plan[cursor].line+1)+" 行 · "+plan[cursor].description;}}
   }catch(Exception ex){stop();status.Text=ex.Message;}
  };
  code.TextChanged+=(s,e)=>{stop();activeLine=-1;trail.Clear();plan=null;pointSpeed.SelectedItem=null;cursor=-1;dirty=code.Text!=baseline;};
  Func<bool> discard=()=>!dirty||MessageBox.Show(Window.GetWindow(body),"替换当前未保存的仿真草稿？","保留修改",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
  Action<string,string> fill=(text,name)=>{
   detach();display(-1);inspector.inputs.Clear();inspector.di.Text="未给定";file=name;code.Text=text;baseline=name.Length==0?"":code.Text;dirty=code.Text!=baseline;
   code.CaretIndex=0;code.ScrollToHome();plan=null;cursor=-1;
  };
  Func<string,Action,Button> button=(title,action)=>SLButton(title,()=>{
   try{action();}catch(Exception ex){stop();status.Text=ex.GetBaseException().Message;}
  });
  Func<Dictionary<string,object>> selectedJob=()=>jobs.SelectedItem==null?null:((ComboBoxItem)jobs.SelectedItem).Tag as Dictionary<string,object>;
  Func<double[]> selectedPoint=()=>points.SelectedItem==null?null:(double[])((ComboBoxItem)points.SelectedItem).Tag;
  Action showPoint=()=>{
   var p=selectedPoint();var job=selectedJob();
   if(p!=null&&job!=null)info.Text="Vision 已选记录  "+Json.Str(job,"time")+"   ·   "+points.Items.Count+" 点   ·   XYZ mm  "+
    String.Join(" / ",p.Take(3).Select(x=>(1000*x).ToString("0.0")))+"   ·   不重复叠加偏移";
  };
  jobs.SelectionChanged+=(s,e)=>{
   points.Items.Clear();var job=selectedJob();if(job==null)return;
   foreach(var value in (System.Collections.IEnumerable)job["poses"])
    points.Items.Add(new ComboBoxItem{Content="点 "+(points.Items.Count+1),Tag=Numbers(value)});
   if(points.Items.Count>0)points.SelectedIndex=0;else info.Text="Vision 暂无抓取点";
  };
  Dictionary<string,object> batch=null;
  Action<bool> preview=null;
  Action buildBoard=null;
  bool generated=false;
  Action prepare=()=>{
   if(dirty||!same()||sync.IsChecked==true||index>=0)return;
   if(!generated&&code.Text.Length!=0){
    parse();select(0);showSpeed();return;
   }
   if(batch!=null)preview(true);
   else status.Text="等待 Vision 抓取点 · 刷新 Vision 或打开定点 RL";
  };
  points.SelectionChanged+=(s,e)=>showPoint();
  Action<string> loadProgram=path=>{
   var text=RlRead(path);
   string savedRules=VisionConnection.Get(text,VisionConnection.Rules);
   if(savedRules!=null&&!System.Text.RegularExpressions.Regex.IsMatch(savedRules,"^[012] [012] [012]$"))throw new Exception("文件中的构型约束不完整。");
   connection.Load(text);
   importedRules=savedRules==null?null:savedRules.Split(' ').Select(x=>int.Parse(x)).ToArray();
   if(importedRules!=null)applyRules(importedRules);
   bool template=SimMove.VisionTemplate(text);generated=false;
   if(template)fill("","");else fill(text,path);
   if(!template){
    var grab=RlNorm(text).Split('\n').FirstOrDefault(x=>x.Trim().StartsWith(SimSignal.Prefix+"GRAB "));
    if(grab!=null){
     var sg=SimSignal.Read(grab.Trim());inspector.channel.Text=sg.port<0?"":sg.port.ToString();
     inspector.active.SelectedIndex=1-sg.bit;inspector.grasp.Text=SimSignal.Format(sg.grip);
    }
   }
   prepare();
  };
  bool ready=false,preferBoard=true;
  Func<Dictionary<string,object>,Task> readVision=async stored=>{
   ready=false;
   stop();
   if(generated&&!dirty){fill("","");generated=false;}
   int version=++revision;batch=null;jobs.Items.Clear();info.Text="读取本机 Mech-Vision 输出…";
   try{
    guard();
    var result=stored;
    if(result==null){
     var processes=Process.GetProcessesByName("mmind_vision");
     string log=processes.Length==1?Path.Combine(Path.GetDirectoryName(processes[0].MainModule.FileName),"logs",DateTime.Now.ToString("yyyy-MM-dd")+".log"):"-";
     result=await SceneProcess(ExportPython(),"-I -B -X utf8 "+Quote(Path.Combine(home,"程序","vision_sim_points.py"))+" "+Quote(project)+" "+Quote(log));
    }
    if(revision!=version||!same())return;
    foreach(var job in Json.Rows(result["jobs"]))jobs.Items.Add(new ComboBoxItem{Content=Json.Num(job,"job")+" · "+Json.Str(job,"name"),Tag=job});
    if(capturedDigest!=null&&capturedDigest!=Json.Str(result,"digest"))throw new Exception("Viz 工程已变更，请重新读取场景。");
    batch=result;
    var rules=Numbers(result["constraints"]);
    if(rules.Length!=3||rules.Any(x=>x<0||x>2||x!=(int)x))throw new Exception("Viz 关节约束值无效。");
    applyRules(importedRules??rules.Select(x=>(int)x).ToArray());
    jobs.SelectedIndex=0;
    if((generated||code.Text.Length==0)&&!dirty&&index<0&&sync.IsChecked!=true)prepare();
    else info.Text+=" · 已保留当前程序，点生成全流程可替换";
   }catch(Exception ex){if(version==revision){info.Text=ex.GetBaseException().Message;status.Text="未生成新流程 · 请核对已保存的 Viz 工程和 Vision 结果";}}
  };
  Func<Task> restore=async ()=>{
   if(loading)return;
   loading=true;
   try{
    var cached=ReadRlScene();
    var frame=(Dictionary<string,object>)cached["frame"];
    var nb=new NbArm(frame);
    var snapshot=RestoreRlMeshes(Json.Str(cached,"mesh"));
    detach();stop();revision++;ready=false;batch=null;jobs.Items.Clear();trail.Clear();
    project=Json.Str(cached,"project");source=null;epoch=-1;
    needsCache=!cached.ContainsKey("program");
    capturedFrame=frame;capturedDigest=Json.Str(cached,"digest");
    robot=nb;layer=snapshot;view.Content=layer.Root;homePose=nb.q;cursor=-1;plan=null;
    draw(homePose);fit();
    status.Text="本机场景 · "+Path.GetFileName(project);
    await readVision(Json.Value(cached,"program") as Dictionary<string,object>);
   }catch(Exception ex){status.Text=ex.GetBaseException().Message;}
   finally{loading=false;}
  };
  Func<Task> connect=async ()=>{
   if(Process.GetProcessesByName("mmind_viz").Length==0){await restore();return;}
   if(loading)return;loading=true;ready=false;
   try{
    detach();stop();revision++;batch=null;jobs.Items.Clear();info.Text="";activeLine=-1;trail.Clear();robot=null;view.Content=null;label.Text="";
    status.Text="正在读取 Viz 机器人、末端和场景…";
    var owner=standardProgramWindow;
    liveRobotFollow.IsChecked=true;
    if(!liveBusy&&(!liveConnected||livePointsOnly||liveRobot==null))LiveConnect(false);
    int id=liveEpoch;
    for(int j=0;j<600&&(liveBusy||liveLoading||liveRobot==null&&liveConnected);j++){
     if(owner!=standardProgramWindow||id!=liveEpoch||!sim.IsVisible)return;
     await Task.Delay(100);
    }
    if(owner!=standardProgramWindow||id!=liveEpoch||!sim.IsVisible)return;
    if(!liveConnected||liveRobot==null||liveLoading||liveBusy||livePointsOnly)throw new Exception("未读取完整场景。"+liveMessage);
    var nb=new NbArm(liveFrame);
    var snapshot=new GzcVizLiveLayer();
    foreach(var pair in liveRobot.Models){
     if(pair.Key.StartsWith("runtime:"))continue;
     snapshot.Put(pair.Key,pair.Value);
    }
    for(int i=0;i<8;i++)if(!snapshot.Models.ContainsKey(i==7?"ee":"link:"+i))throw new Exception("Viz 连杆或工具网格缺失。");
    snapshot.Apply(liveFrame);
    foreach(var pair in snapshot.Models)if(pair.Key.StartsWith("scene:"))
     pair.Value.Transform=new MatrixTransform3D(pair.Value.Transform.Value*nb.baseInverse);
    needsCache=true;
    capturedFrame=liveFrame;capturedDigest=null;
    robot=nb;if(importedRules!=null)applyRules(importedRules);layer=snapshot;epoch=id;source=liveRobot;project=liveProject;
    view.Content=snapshot.Root;homePose=nb.q;cursor=-1;plan=null;draw(homePose);fit();
    status.Text="NB80-50/2.6 · "+Path.GetFileName(project)+" · 选择 Vision 结果生成预览，或打开已有 RL。";
    if(code.Text.Length>0&&!generated)try{prepare();}catch(Exception ex){status.Text=ex.Message;}
    await readVision(null);
   }catch(Exception ex){status.Text=ex.GetBaseException().Message;}
   finally{loading=false;}
  };
  head.Children.Add(SLButton("读取 Viz 场景",async ()=>await connect()));
  head.Children.Add(button("打开 RL",()=>{
   stop();if(!discard())return;
   string path=PickFile("珞石 RL 模块或工程 (*.mod;*.zip)|*.mod;*.zip");
   if(String.IsNullOrEmpty(path))return;path=RlModuleFile(path);if(path==null)return;
   loadProgram(path);if(!generated&&plan!=null)status.Text="已加载 "+plan.Count+" 个关节运动 · "+Path.GetFileName(path);
  }));
  head.Children.Add(button("另存程序",()=>{
   stop();if(String.IsNullOrWhiteSpace(code.Text))return;
   var picker=new Microsoft.Win32.SaveFileDialog{Filter="RL 模块 (*.mod)|*.mod",FileName=file.Length==0?"GZC_VizFlow.mod":Path.GetFileNameWithoutExtension(file)+"_copy.mod",AddExtension=true};
   if(picker.ShowDialog(Window.GetWindow(body))!=true)return;
   var savedText=configured(code.Text);
   using(var stream=new FileStream(picker.FileName,FileMode.CreateNew,FileAccess.Write))using(var writer=new StreamWriter(stream,new UTF8Encoding(false)))writer.Write(savedText);
   if(savedText!=code.Text)code.Text=savedText;
   generated=false;baseline=code.Text;dirty=false;file=picker.FileName;lastRlDraft=file;publish();status.Text="已另存 "+file;
  }));
  var followTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(150)};
  string syncSession="";
  Func<double[]> measured=()=>{
   guard();
   var sample=RlSample();
   if(sample==null||Json.Bool(sample,"disconnected")||syncSession!=controlSession||controlLastSample>DateTime.UtcNow||
      (DateTime.UtcNow-controlLastSample).TotalSeconds>1.5)throw new Exception("请接入珞石 SDK，等待有效六轴回读。");
   var axes=Numbers(Json.Value(sample,"axes")).Select(v=>v/NbArm.D).ToArray();
   if(axes.Length!=6||!robot.Valid(axes))throw new Exception("实机六轴缺失或超限。");
   return axes;
  };
  Action follow=()=>{
   try{draw(measured());following=true;status.Text="只读同步 · "+Json.Str(controlLatestState,"identity")+" · "+controlLastSample.ToLocalTime().ToString("HH:mm:ss.fff");}
   catch(Exception ex){following=false;followTimer.Stop();status.Text=ex.Message+" 同步中断，禁止更新。";}
  };
  followTimer.Tick+=(s,e)=>follow();
  sync.Checked+=(s,e)=>{stop();syncSession=controlSession;followTimer.Start();follow();};
  sync.Unchecked+=(s,e)=>{followTimer.Stop();following=false;status.Text="当前模型 · 已停止跟随";};
  Action<int,double[],string> updatePoint=(i,now,origin)=>{
   if(robot.Flip(i==0?homePose:plan[i-1].q,now,SimState.At(plan,i).held!=null)!=0)throw new Exception("更新后违反构型约束。");
   var changed=plan[i].Update(code.Text,now,origin);
   SimMove.Parse(changed,robot);
   code.BeginChange();try{code.SelectAll();code.SelectedText=changed;}finally{code.EndChange();}
   parse();select(i);cursor=i;draw(now);
   status.Text=origin+" 已写入运动 "+(i+1)+" · 点击撤回，另存后生效。";
  };
  head.Children.Add(button("更新位姿",()=>{
   stop();parse();int i=chosen();
   if(sync.IsChecked==true&&!following)throw new Exception("同步中断，请重新勾选同步机器人。");
   updatePoint(i,sync.IsChecked==true?measured():q,sync.IsChecked==true?"Robot "+controlLastSample.ToLocalTime().ToString("HH:mm:ss.fff"):"Model");
  }));
  head.Children.Add(sync);
  var speedPanel=new WrapPanel();
  inspector.panel.Children.Insert(2,speedPanel);
  Action speedVisibility=()=>speedPanel.Visibility=pointSpeed.SelectedItem==null?Visibility.Collapsed:Visibility.Visible;
  pointSpeed.SelectionChanged+=(a,b)=>speedVisibility();speedVisibility();
  speedPanel.Children.Add(pointSpeed);
  speedPanel.Children.Add(button("修改点速",()=>{
   if(index>=0)throw new Exception("请先停止仿真或复位。");
   parse();int i=chosen();var selected=pointSpeed.SelectedItem as ComboBoxItem;
   if(selected==null)throw new Exception("请选择速度。");
   string changed=plan[i].WithSpeed(code.Text,(int)selected.Tag);
   int priorCursor=cursor;
   code.BeginChange();try{code.SelectAll();code.SelectedText=changed;}finally{code.EndChange();}
   parse();select(i);cursor=priorCursor;status.Text="运动 "+(i+1)+" · 已改为 "+selected.Content+" · 另存程序后保留";
  }));
  Action undo=()=>{if(code.CanUndo){code.Undo();connection.Load(code.Text);display(-1);if(same()&&code.Text.Length>0){parse();showSpeed();}}};
  feed.Children.Add(SLButton("刷新 Vision",async ()=>{
   try{
    if(capturedDigest!=null&&RlDigest(project)!=capturedDigest)throw new Exception("原工程已变更");
   }catch(Exception){
    status.Text="离线快照需原工程。已保留本机流程，实时取点可直接运行。";return;
   }
   await readVision(null);
  }));
  feed.Children.Add(down);
  down.ToolTip="生成流程时按当前设置转换 Vision 姿态，位置沿用 Vision 输出。";
  down.Click+=(s,e)=>{if(generated&&!dirty&&index<0&&sync.IsChecked!=true&&batch!=null)preview(true);};
  preview=automatic=>{
   try{
    stop();guard();
    if(batch==null)throw new Exception("请先刷新 Vision 并确认 Viz 工程。");
    if(Json.Bool(batch,"noSnapshot")){
     status.Text="缺少离线快照。可在程序调试页选择实时 Vision。";
     if(buildBoard!=null)buildBoard();return;
    }
    var text=configured(CompileVizFlow(robot,homePose,batch,down.IsChecked==true,inspector.Channel,inspector.Active));
    SimMove.Parse(text,robot);
    if(!discard())return;
    fill(text,"");generated=true;baseline=code.Text;dirty=false;
    parse();draw(homePose);select(0);showSpeed();
    if(buildBoard!=null)buildBoard();
    status.Text="Viz 流程预览 · "+plan.Count+" 步 · "+plan.Count(x=>!x.Logic)+" 个运动 · Vision 抓取快照 · 仅离线，未检测碰撞";
   }catch(Exception ex){
    if(automatic&&generated&&!dirty){fill("","");generated=false;}
    status.Text=ex.GetBaseException().Message;
   }
  };
  feed.Children.Add(SLButton("生成全流程 RL",()=>preview(false),true));
  feed.Children.Add(jobs);feed.Children.Add(points);
  feed.Children.Add(button("用 Vision 更新选中点",()=>{
   detach();stop();parse();int i=chosen();var p=selectedPoint();
   if(p==null)throw new Exception("请先读取 Vision 输出。");
   var target=NbArm.Pose(p);
   if(down.IsChecked==true)target=NbArm.R(new Vector3D(1,0,0),Math.PI)*target;
   var updated=robot.Solve(target,i==0?homePose:plan[i-1].q,SimState.At(plan,i).held!=null);
   updatePoint(i,updated,"Vision job "+Json.Num(selectedJob(),"job")+" #"+(points.SelectedIndex+1)+" "+Json.Str(selectedJob(),"time"));
  }));
  connection.Update=()=>{
   if(index>=0||code.IsReadOnly)throw new Exception("请复位后修改。");
   if(String.IsNullOrWhiteSpace(code.Text)){connection.Line();connection.notice.Text="参数已暂存，生成程序时写入。";return;}
   var changed=configured(code.Text);
   code.BeginChange();try{code.SelectAll();code.SelectedText=changed;}finally{code.EndChange();}
   int at=code.Text.IndexOf(VisionConnection.Prefix,StringComparison.Ordinal);
   code.Select(at,connection.Line().Length);code.ScrollToHome();
   connection.notice.Text="已更新本地指令 · 另存后保留";
   status.Text="仅更新草稿。柜内 IP 和端口还需另存厂家变量副本。";
  };
  connection.Export=async ()=>{
   guard();stop();
   var oldProject=project;int oldEpoch=epoch;
   var result=await SceneToolProcess("rokae_cabinet.py",new{project=project,graph=Json.Value(batch,"graph"),jobs=Json.Value(batch,"jobs"),locks=robot.locks,down=down.IsChecked==true,
    endpoint=connection.Line().Substring(VisionConnection.Prefix.Length),digest=batch==null?"":Json.Str(batch,"digest")},false,ExportPython());
   guard();if(oldProject!=project||epoch!=oldEpoch)throw new Exception("工程已切换。");
   var save=new Microsoft.Win32.SaveFileDialog{Filter="柜内审核稿|*.txt",FileName="GzcCell.rl.txt"};
   if(save.ShowDialog(Window.GetWindow(body))!=true)return;
   using(var fs=new FileStream(save.FileName,FileMode.CreateNew))using(var w=new StreamWriter(fs,new UTF8Encoding(false)))w.Write(Json.Str(result,"source"));
   connection.notice.Text="已从已保存的 Viz 生成审核稿。仿真区手改内容未带入，未下发。";
  };
  inspector.Edit=action=>{
   if(index>=0)throw new Exception("请先复位，再编辑程序。");
   guard();
   if(action=="generate"){preview(false);return;}
   if(String.IsNullOrWhiteSpace(code.Text)&&action=="insert"){
    var first=inspector.Instruction(robot,homePose,new SimState(),50);
    var draft="GLOBAL PROC GZC_Offline()\r\n    VAR jointtarget targetAxes;\r\n    // GZC OFFLINE PREVIEW ONLY\r\n    RETURN;\r\n"+first+"\r\nENDPROC";
    SimMove.Parse(draft,robot);fill(draft,"");parse();select(0);return;
   }
   parse();
   int i=action=="map"?0:stepAtCaret();
   var m=plan[i];
   if(action=="read"){inspector.Read(m,robot,SimState.At(plan,i));return;}
   var lines=RlNorm(code.Text).Split('\n').ToList();
   if(action=="map"){
    int n=0;
    foreach(var move in plan){
     var sig=move.signal;
     if(sig==null||sig.op!="GRAB"&&sig.op!="DROP")continue;
     var mapped=SimSignal.Read(lines[move.line].Trim());
     mapped.port=inspector.Channel;mapped.bit=mapped.op=="GRAB"?inspector.Active:1-inspector.Active;
     lines[move.line]=mapped.Encode();n++;
    }
    if(n==0)throw new Exception("当前没有夹具指令。");
   }else{
    int first=m.first;
    if(!m.Logic&&first>0&&(lines[first-1].TrimStart().StartsWith("// Viz ")||lines[first-1].TrimStart().StartsWith("// GZC ")))first--;
    int length=m.line-first+1;
    bool insert=action=="insert"||action=="copy";
    bool after=insert&&inspector.side.SelectedIndex==0;
    int at=after?m.line+1:first;
    if(after)i++;
    var fragment=action=="copy"?lines.GetRange(first,length):new List<string>();
    if(action=="insert"||action=="replace"){
     var cmd=inspector.Instruction(robot,i==0?homePose:plan[i-1].q,SimState.At(plan,i),m.speed>0?m.speed:50);
     fragment=RlNorm(cmd).Split('\n').ToList();
    }
    if(!insert)lines.RemoveRange(first,length);
    lines.InsertRange(at,fragment);
   }
   var changed=String.Join("\r\n",lines);
   SimMove.Parse(changed,robot);
   detach();code.BeginChange();try{code.SelectAll();code.SelectedText=changed;}finally{code.EndChange();}
   parse();select(Math.Min(i,plan.Count-1));draw(homePose);display(-1);
   status.Text="离线草稿已更新 · "+plan.Count+" 步 · 可撤销，另存后保留";
  };
  playback.Children.Add(button("上一步",()=>{detach();stop();parse();if(cursor>0)begin(cursor-1);else{activeLine=-1;draw(homePose);cursor=-1;display(-1);status.Text="已回到起始姿态";}}));
  playback.Children.Add(button("单步仿真",()=>{stop();parse();begin(cursor+1);}));
  playback.Children.Add(button("运行仿真",()=>{
   parse();continuous=true;
   if(index>=0&&!tick.IsEnabled){clock.Start();tick.Start();}else if(index<0)begin(cursor+1);
  }));
  playback.Children.Add(button("暂停",()=>{if(tick.IsEnabled){tick.Stop();clock.Stop();status.Text="已暂停 · 点击运行仿真继续";}}));
  playback.Children.Add(button("停止",()=>{stop();status.Text="仿真已停止";}));
  playback.Children.Add(button("复位",()=>{detach();stop();guard();cursor=-1;activeLine=-1;draw(homePose);display(-1);code.CaretIndex=0;code.ScrollToHome();status.Text="已复位";}));
  playback.Children.Add(rateText);playback.Children.Add(rate);playback.Children.Add(trace);
  playback.Children.Add(button("预览选中行",()=>{stop();parse();begin(stepAtCaret());}));
  bool prior=liveRobotFollow!=null&&liveRobotFollow.IsChecked==true;
  Action<bool> mode=program=>{
   detach();stop();nbPreviewVisible=program;
   sim.Visibility=program?Visibility.Visible:Visibility.Collapsed;
   manual.Visibility=program?Visibility.Collapsed:Visibility.Visible;
   if(program&&!same())sim.Dispatcher.BeginInvoke(new Action(async ()=>await connect()),DispatcherPriority.Loaded);
   else if(program)fit();
  };
  modes.Children.Add(button("珞石 RL",()=>mode(true)));
  modes.Children.Add(button("手动示教 / STL",()=>mode(false)));
  var sceneToggle=new CheckBox{Content="显示三维",IsChecked=true,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6)};
  modes.Children.Add(sceneToggle);
  Action sizeBoard=()=>{
   if(rlWorkspaceView==null)return;
   double width=rlWorkspaceView.ActualWidth;
   body.Width=Math.Max(600,width-22);
   bool show=sceneToggle.IsChecked==true&&width>=850;
   sceneToggle.IsEnabled=width>=850;
   sceneToggle.ToolTip="窗口宽度达到 850 时可并排显示三维场景";
   grid.MinWidth=600;
   stage.Visibility=show?Visibility.Visible:Visibility.Collapsed;
   grid.ColumnDefinitions[1].Width=show?new GridLength(45,GridUnitType.Star):new GridLength(0);
   grid.Height=Math.Max(325,rlWorkspaceView.ActualHeight-modes.ActualHeight-head.ActualHeight-moreVision.ActualHeight-info.ActualHeight-playback.ActualHeight-status.ActualHeight-95);
  };
  sceneToggle.Checked+=(a,b)=>{sizeBoard();fit();};sceneToggle.Unchecked+=(a,b)=>sizeBoard();
  // Only local editing operations cross this bridge. Cabinet commands stay native.
  int sourceVersion=0;
  bool pending=false,sourceChanged=true;
  publish=()=>{
   if(pending)return;
   pending=true;
   body.Dispatcher.BeginInvoke(new Action(()=>{
    pending=false;
    if(!sim.IsVisible||standardProgramView==null||standardProgramView.CoreWebView2==null||StandardTargetAdapter()!="rokae_xcore")return;
    int row=code.GetLineIndexFromCharacterIndex(code.SelectionStart);
    standardProgramView.CoreWebView2.PostWebMessageAsJson(Json.Write(new{kind="rl-source",version=sourceVersion,
     source=sourceChanged?code.Text:null,file=file.Length==0?"GZC.mod":Path.GetFileName(file),dirty=dirty,
     row=row,active=activeLine,locked=index>=0,undo=code.CanUndo}));
    sourceChanged=false;
   }),DispatcherPriority.Background);
  };
  code.TextChanged+=(a,b)=>{sourceChanged=true;sourceVersion++;publish();};
  code.SelectionChanged+=(a,b)=>publish();
  rlMessage=data=>{
   try{
    string op=Json.Str(data,"op");
    if(op=="refresh"){sourceChanged=true;return;}
    if(!playback.IsEnabled&&op=="preview")return;
    if(index>=0)throw new Exception("请先停止仿真或复位。");
    if(Json.Num(data,"version")!=sourceVersion)throw new Exception("程序已变动，请重新选择指令。");
    if(op=="undo"){undo();return;}
    if(op=="edit"){
     string text=Json.Str(data,"text");
     if(text.Length>code.MaxLength)throw new Exception("正文超出长度限制。");
     if(text!=code.Text){
      detach();code.BeginChange();try{code.SelectAll();code.SelectedText=text;}finally{code.EndChange();}
      code.CaretIndex=0;connection.Load(code.Text);display(-1);
      status.Text="正文已更新 · 本地草稿，未下发";
      if(same()&&text.Length>0)parse();
     }
     return;
    }
    if(op=="insert"){
     properties.ScrollToTop();inspector.type.Focus();inspector.type.IsDropDownOpen=true;return;
    }
    if(op!="select"&&op!="preview")return;
    int row=(int)Json.Num(data,"row");
    if(row<0||row>=code.LineCount)return;
    code.Select(code.GetCharacterIndexFromLineIndex(row),0);
    string line=code.GetLineText(row).Trim();
    if(line.StartsWith(VisionConnection.Prefix)||line.StartsWith("flowStep=")&&line.Contains("Vision 快照")){
     connection.Load(code.Text);connection.Open();return;
    }
    properties.ScrollToTop();
    if(!same()||line.Length==0)return;
    parse();showSpeed();
    if(!plan.Any(m=>row>=m.first&&row<=m.line))return;
    int step=stepAtCaret();
    if(op=="preview")begin(step);
    else if(!plan[step].Logic||plan[step].signal!=null)inspector.Edit("read");
    else status.Text=plan[step].description;
   }catch(Exception err){status.Text=err.GetBaseException().Message;}
   finally{publish();}
  };
  var real=new Expander{Header="实机运行   ·   仅执行柜内任务，仿真程序不会上传",Margin=new Thickness(6)};
  var dock=new StackPanel();real.Content=dock;sim.Children.Insert(0,real);
  dock.Children.Add(button("连接设置",()=>ShowStandardRobotConnection("rokae_xcore")));
  sim.IsVisibleChanged+=(s,e)=>{nbPreviewVisible=sim.IsVisible;
   if(!sim.IsVisible){real.IsExpanded=false;detach();stop();}
   else{sourceChanged=true;publish();}};
  real.Expanded+=(s,e)=>{
   detach();stop();
   if(StandardTargetAdapter()!="rokae_xcore"){real.IsExpanded=false;status.Text="请先在标准接口选择珞石 xCore。";return;}
   if(standardOnlineHost.Content==null)ShowOnlineRobotProgram(standardOnlineHost,false);
   if(dockRl!=null)dockRl(dock);
   playback.IsEnabled=false;
  };
  real.Collapsed+=(s,e)=>{playback.IsEnabled=true;if(dockRl!=null)dockRl(null);};
  int requestId=0;
  var back=button("返回程序调试",()=>{
   if(!sim.IsVisible)mode(true);
   if(!same()||batch==null){status.Text="请先读取当前 Viz 和 Vision。";return;}
   preferBoard=true;real.IsExpanded=false;detach();stop();
   if(ready)SetBoard(true);else if(batch!=null)preview(false);
  });
  modes.Children.Insert(0,back);
  back.Visibility=Visibility.Visible;
  var session=new BoardSession(this);
  double[] vizBaseline=null;
  bool applying=false;
  buildBoard=async ()=>{
   session.Stop();
   int request=++requestId;
   ready=false;
   var snapshot=batch;var arm=robot;
   var moves=Json.Bool(snapshot,"noSnapshot")?new List<SimMove>():plan;
   try{
    var result=await SceneToolProcess("rokae_cabinet.py",new{graph=snapshot["graph"],jobs=snapshot["jobs"],suite=Suite,locks=new[]{2,2,2},down=down.IsChecked==true,
     digest=Json.Str(snapshot,"digest")},false,ExportPython());
    if(request!=requestId||batch!=snapshot||robot!=arm||!same()||!sim.IsVisible)return;
    string mesh;
    var payload=BoardData(project,layer,arm,snapshot,moves,result,down.IsChecked==true,out mesh);
    string digest=Json.Str(snapshot,"digest");
    if(capturedDigest!=null&&capturedDigest!=digest)throw new Exception("Viz 工程已变更，请重新读取场景。");
    if(needsCache){
     capturedDigest=digest;
     try{SaveRlScene(project,digest,capturedFrame,mesh,snapshot);needsCache=false;}
     catch(Exception ex){status.Text="场景缓存未保存 · "+ex.Message;}
    }
    vizBaseline=(double[])arm.q.Clone();
    BoardPost(new{kind="rl-batch",payload=payload});
   }catch(Exception error){if(request==requestId)status.Text="柜内程序页未加载 · "+error.GetBaseException().Message;}
  };
  ScrollViewer deviceStrip=null;
  leaveDevice=()=>{
   if(boardControls==null)return;
   if(dockRl!=null)dockRl(null);
   boardControls=null;boardHashes=null;boardLock=null;
   if(deviceStrip!=null)deviceStrip.Visibility=Visibility.Collapsed;
  };
  Action<Dictionary<string,object>> switchDevice=msg=>{
   if(!Json.Bool(msg,"enabled")){leaveDevice();return;}
   if(!boardActive||boardControls!=null)return;
   if(standardOnlineHost.Content==null)ShowOnlineRobotProgram(standardOnlineHost,false);
   if(deviceStrip==null){
    programSurface.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
    programSurface.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
    Grid.SetRow(standardProgramView,1);Grid.SetRow(rlWorkspaceView,1);
    deviceStrip=new ScrollViewer{MaxHeight=186,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
     HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Margin=new Thickness(6,2,6,2)};
    programSurface.Children.Add(deviceStrip);
   }
   boardHashes=Json.Value(msg,"hashes") as Dictionary<string,object>;
   boardLock=Json.Str(msg,"reason");
   boardRunMode=Json.Str(msg,"cabRun");
   if(boardRunMode!="step"&&boardRunMode!="cycle"&&boardRunMode!="flow")boardLock="请重新生成带运行方式的 RL 工程。";
   if(boardHashes==null||!boardHashes.ContainsKey("Task_List/main.mod"))
    if(String.IsNullOrEmpty(boardLock))boardLock="当前程序未生成可核对的工程。";
   var bar=new StackPanel();
   var top=new WrapPanel();
   top.Children.Add(SLButton("连接设置",()=>ShowStandardRobotConnection("rokae_xcore")));
   var note=SLText((boardRunMode=="step"?"流程单步 · 每个 Viz 步骤后暂停":boardRunMode=="cycle"?"单循环 · 成功放料后暂停":"连续运行 · 按工程分支执行")+"   "+(String.IsNullOrEmpty(boardLock)?"加载任务后比对柜内导出包。":boardLock)+" 切换模式不会停止机器人。");
   note.VerticalAlignment=VerticalAlignment.Center;note.TextWrapping=TextWrapping.Wrap;
   top.Children.Add(note);bar.Children.Add(top);
   boardControls=bar;
   deviceStrip.Content=bar;deviceStrip.Visibility=Visibility.Visible;
   if(dockRl!=null)dockRl(bar);
  };
  bool? lastLinked=null;
  boardEvent=async msg=>{
   string op=Json.Str(msg,"op");
   if(op=="journal"){ShowRunJournal();return;}
   if(op=="sim-event"){
    runJournal.Add("Viz","离线动作",Json.Str(msg,"detail"),Json.Str(msg,"project")+" · "+Json.Str(msg,"mode"));
    return;
   }
   if(op=="device"){switchDevice(msg);return;}
   if(boardControls!=null&&op!="stop-live")return;
   if(op=="stop-live"){session.Stop();return;}
   if(op=="reload"||op=="pose"||op=="next"){
    if(!boardActive)return;
    double token=Json.Num(msg,"token");
    Action<string> fail=reason=>{
     runJournal.Add("Viz","调试异常",op+" · "+reason,session.JournalId);
     BoardPost(new{kind="rl-reply",token=token,op=op,error=reason});
    };
    try{
     if(op=="reload"){
      if(Process.GetProcessesByName("mmind_viz").Length==0)throw new Exception("Viz 未打开，保留本机场景。");
      if(applying||loading)throw new Exception("请等待上次操作完成。");
      session.Stop();preferBoard=true;SetBoard(false);
      LiveStop();await connect();return;
     }
     if(!ready||batch==null||!same()||Json.Str(msg,"digest")!=Json.Str(batch,"digest"))
      throw new Exception("Viz 已变化，请重新读取。");
     var axes=Numbers(Json.Value(msg,"axes"));
     if(!robot.Valid(axes))throw new Exception("显示关节超限。");
     if(op=="pose"){
      if(!linked())throw new Exception("请先打开 Viz 并重新读取，才能同步显示姿态。");
      if(applying)throw new Exception("正在同步显示。");
      applying=true;
      try{
       var cfg=(Dictionary<string,object>)liveFrame["config"];
       var geo=(Dictionary<string,object>)liveFrame["geometry"];
       int generation=liveEpoch;
       var res=await SceneToolProcess("rl_session.py",new{project=project,pid=liveSourcePid,servicePort=liveServicePort,
        axes=axes,before=vizBaseline,tcp=cfg["tcp_in_flange"],tool=cfg["current_tool_index"],basePose=geo["robot_base_pose"]});
       if(generation!=liveEpoch)throw new Exception("Viz 已切换，请重新读取。");
       vizBaseline=Numbers(res["axes"]);
       runJournal.Add("Viz","同步显示","已读取显示轴角反馈",project);
       BoardPost(new{kind="rl-reply",token=token,pose=true});
      }finally{applying=false;}
      return;
     }
     string host=Json.Str(msg,"ip");
     string pathMode=Json.Str(msg,"source","vision");
     if(pathMode!="vision"&&pathMode!="partial"&&pathMode!="full")throw new Exception("取点模式无效");
     if(pathMode!="vision"&&host=="")throw new Exception("请设置 Viz 标准接口 IP 和端口");
     object input=Json.Value(msg,"route");
     if(Json.Str(msg,"signal")=="io"){
      int a=diNumbering.Resolve((int)Json.Num(msg,"a",-1),diLength);
      int b=diNumbering.Resolve((int)Json.Num(msg,"b",-1),diLength);
      if(a<0||b<0||a==b)throw new Exception("请配置两个不同且有效的 IO 总表 DI 点号");
      if(!connected||!ioHealthy||panelSnapshot==null||!SnapshotPortValid(panelSnapshot,false,a)||!SnapshotPortValid(panelSnapshot,false,b))
       throw new Exception("IO 总表未连接或分支 DI 无有效回读，未选择出口");
      input=(((lastDi>>a)&System.Numerics.BigInteger.One).IsZero?0:1)+(((lastDi>>b)&System.Numerics.BigInteger.One).IsZero?0:2);
     }
     int port=(int)Json.Num(msg,"port");
     string warning=String.IsNullOrEmpty(host)?"将按登记号和工程名调用本机 Vision，可能触发相机。若使用虚拟图像，请在 Vision 中确认。仅仿真运动。":"将连接 "+host+" · "+port+" 的梅卡标准接口并触发真实拍照。请确认是专用 Vision 服务且允许拍照。仅仿真运动。";
     if(pathMode!="vision")warning="将向 "+host+" · "+port+" 发送 Viz 标准接口规划请求，可能触发相机及工程内 IO。请确认是专用测试服务。";
     if(!session.Started&&MessageBox.Show(standardProgramWindow,warning,"实时 Vision",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
      throw new Exception("未启动实时 Vision。");
     var options=Numbers(msg["locks"]);
     if(options.Length!=3||options.Any(x=>x<0||x>2||x!=(int)x))throw new Exception("关节约束参数无效。");
     if(Json.Str(msg,"signal")=="io")
      runJournal.Add(panelPortSpace=="workstation"?"工作站 IO":"PLC","分支输入","DI"+Json.Str(msg,"a")+"="+((int)input&1)+" · DI"+Json.Str(msg,"b")+"="+(((int)input>>1)&1),"调试请求 "+token);
     var req=new{journal=true,source=pathMode,route=input,signal=Json.Str(msg,"signal"),scheme=Json.Str(msg,"scheme"),graph=session.Started?null:batch["graph"],digest=batch["digest"],axes=axes,ip=host,port=port,captures=Json.Value(msg,"captures"),timeout=Json.Num(msg,"timeout"),job=msg["job"],
      jobs=Json.Rows(batch["jobs"]).Select(j=>new{name=Json.Str(j,"name"),job=Json.Num(j,"job")}).ToArray()};
     session.Step(req,row=>{
      try{
       if(Json.Str(row,"type")!="result"){
        runJournal.Add("Viz","流程异常","步骤 "+Json.Num(row,"step")+" · "+Json.Str(row,"motion")+" · "+Json.Str(row,"message"),session.JournalId);
        session.Stop();
        BoardPost(new{kind="rl-reply",token=token,op=op,error=Json.Str(row,"message"),step=Json.Num(row,"step"),motion=Json.Str(row,"motion")});
        return;
       }
       if(!same()||!boardActive)throw new Exception("场景已变化。");
       var nodes=Json.Rows(row["flow"]);
       foreach(var node in nodes)runJournal.Add("Viz","流程返回","步骤 "+Json.Str(node,"id")+" · "+Json.Str(node,"name")+" · "+Json.Str(node,"kind")+" "+Json.Str(node,"detail"),session.JournalId+" · "+pathMode+" · 调试请求 "+token);
       if(nodes.Count==0)runJournal.Add("Viz","流程结束","没有后续步骤",session.JournalId);
       var seq=new List<object>();
       if(nodes.Count>0){
        row["digest"]=batch["digest"];
        int ignored;
        var old=robot.locks;
        try{
         robot.locks=options.Select(x=>(int)x).ToArray();
         var text=CompileVizFlow(robot,axes,row,down.IsChecked==true,-1,1,Json.Bool(msg,"held"));
         seq=BoardSequence(row,SimMove.Parse(text,robot),out ignored);
        }finally{robot.locks=old;}
       }
       BoardPost(new{kind="rl-reply",token=token,seq=seq,fresh=row["fresh"]});
      }catch(Exception ex){session.Stop();fail(ex.GetBaseException().Message);}
     });
    }catch(Exception ex){if(op=="next")session.Stop();fail(ex.GetBaseException().Message);}
    return;
   }
   if(op=="ready"&&same()&&batch!=null){
    lastLinked=null;ready=true;back.Visibility=Visibility.Visible;
    if(preferBoard&&!real.IsExpanded&&index<0&&!following&&sim.IsVisible)SetBoard(true);
   }else if(op=="failed"){
    ready=false;SetBoard(false);status.Text="三维调试页加载失败，保留本地示教。";
   }else if(op=="native"){
    session.Stop();preferBoard=false;SetBoard(false);

   }
  };
  // Read existing SDK samples only. Do not connect, command, or interpolate across gaps.
  var samples=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
  DateTime previousSample=DateTime.MinValue;
  string previousSession=null;
  bool receiving=false;
  samples.Tick+=(a,b)=>{
   if(boardActive&&lastLinked!=linked()){
    lastLinked=linked();BoardPost(new{kind="rl-link",connected=lastLinked});
   }
   if(!boardActive||!body.IsVisible||!same()||StandardTargetAdapter()!="rokae_xcore"){
    if(receiving&&boardActive)BoardPost(new{kind="rl-axes",axes=(double[])null});
    receiving=false;return;
   }
   var sample=RlSample();
   var age=(DateTime.UtcNow-controlLastSample).TotalSeconds;
   double[] axes=null;
   if(sample!=null&&!Json.Bool(sample,"disconnected")&&age>=0&&age<=1.5){
    try{axes=Numbers(Json.Value(sample,"axes")).Select(v=>v/NbArm.D).ToArray();}
    catch(Exception){axes=null;}
   }
   if(!robot.Valid(axes)){
    if(receiving)BoardPost(new{kind="rl-axes",axes=(double[])null});
    receiving=false;return;
   }
   bool changedSession=previousSession!=controlSession;
   if(!changedSession&&previousSample==controlLastSample)return;
   if(receiving&&(controlLastSample-previousSample).TotalSeconds>1.5)
    BoardPost(new{kind="rl-axes",axes=(double[])null});
   previousSample=controlLastSample;previousSession=controlSession;receiving=true;
   BoardPost(new{kind="rl-axes",axes=axes,newSession=changedSession});
  };
  body.Loaded+=(a,b)=>samples.Start();
  body.Unloaded+=(a,b)=>{samples.Stop();receiving=false;};
  body.IsVisibleChanged+=(a,b)=>{if(!body.IsVisible&&boardActive)BoardPost(new{kind="rl-pause"});};
  bool initialized=false;
  body.Loaded+=(s,e)=>{
   sizeBoard();
   if(initialized){if(sim.IsVisible&&!loading&&!same())mode(true);return;}
   initialized=true;
   rlWorkspaceView.SizeChanged+=(a,b)=>sizeBoard();
   var owner=standardProgramWindow;
   head.SizeChanged+=(a,b)=>sizeBoard();moreVision.SizeChanged+=(a,b)=>sizeBoard();
   owner.Closed+=(a,b)=>{session.Stop();real.IsExpanded=false;revision++;detach();stop();nbPreviewVisible=false;if(!prior){liveRobotFollow.IsChecked=false;LiveUpdateViews();}};
   if(lastRlDraft.Length>0&&File.Exists(lastRlDraft))try{loadProgram(lastRlDraft);}catch(Exception err){status.Text=err.Message;}
   mode(true);
  };
  return body;
 }
}
}
