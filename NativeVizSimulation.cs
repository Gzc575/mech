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
  sim.Children.Add(head);sim.Children.Add(feed);
  var info=SLText("");info.TextWrapping=TextWrapping.Wrap;sim.Children.Add(info);
  var grid=new Grid{Height=415,Margin=new Thickness(0,6,0,6)};
  grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(42,GridUnitType.Star)});
  grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(58,GridUnitType.Star)});
  var code=new TextBox{AcceptsReturn=true,AcceptsTab=true,FontFamily=new FontFamily("Consolas"),FontSize=14,
   IsInactiveSelectionHighlightEnabled=true,SelectionOpacity=.66,SelectionBrush=Brushes.DodgerBlue,
   VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
   Padding=new Thickness(7),Margin=new Thickness(0,0,7,0),MaxLength=1048576};
  grid.Children.Add(code);
  var marker=new Border{IsHitTestVisible=false,Visibility=Visibility.Collapsed,VerticalAlignment=VerticalAlignment.Top,
   Background=new SolidColorBrush(Color.FromArgb(78,20,149,255)),BorderBrush=Brushes.DeepSkyBlue,BorderThickness=new Thickness(4,0,0,0)};
  grid.Children.Add(marker);
  int activeLine=-1;
  Action highlight=()=>{
   marker.Visibility=Visibility.Collapsed;
   if(activeLine<0||activeLine>=code.LineCount||!code.IsVisible)return;
   int pos=code.GetCharacterIndexFromLineIndex(activeLine);
   if(pos<0)return;
   var bounds=code.GetRectFromCharacterIndex(pos);
   if(bounds.IsEmpty||bounds.Y<0||bounds.Bottom>code.ActualHeight-4)return;
   marker.Margin=new Thickness(0,bounds.Top,20,0);marker.Height=bounds.Height;
   marker.Visibility=Visibility.Visible;
  };
  code.LayoutUpdated+=(s,e)=>{if(activeLine>=0&&code.IsVisible){
   int line=activeLine;
   if(line<code.LineCount){
    int at=code.GetCharacterIndexFromLineIndex(line);
    if(at>=0){var r=code.GetRectFromCharacterIndex(at);
     if(r.IsEmpty||r.Y<0||r.Bottom>code.ActualHeight-4)marker.Visibility=Visibility.Collapsed;
     else if(marker.Visibility!=Visibility.Visible||Math.Abs(marker.Margin.Top-r.Top)>.1)highlight();}
   }
  }};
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
  var height=new TextBox{Text="100",Width=85,Padding=new Thickness(6,2,6,2),VerticalContentAlignment=VerticalAlignment.Center,Margin=new Thickness(4)};
  var down=new CheckBox{Content="吸具朝下",IsChecked=true,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(5)};
  var rate=new ComboBox{Margin=new Thickness(4),Width=76};
  foreach(var v in new[]{.25,.5,1,2,4})rate.Items.Add(new ComboBoxItem{Content=v+"×",Tag=v});rate.SelectedIndex=2;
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
  Func<bool> same=()=>robot!=null&&epoch==liveEpoch&&liveConnected&&!livePointsOnly&&!liveLoading&&liveProject==project&&source==liveRobot;
  Action stop=()=>{tick.Stop();clock.Reset();continuous=false;index=-1;from=null;code.IsReadOnly=false;};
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
  Action refreshPath=()=>{if(trace.IsChecked==true&&plan!=null&&plan.Count<=500)trail.Trace(robot,homePose,plan);else trail.Clear();};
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
    code.ScrollToLine(Math.Max(0,row-6));code.ScrollToHorizontalOffset(0);code.Dispatcher.BeginInvoke(highlight,DispatcherPriority.Loaded);
   }
  };
  Func<int> chosen=()=>{
   int row=code.GetLineIndexFromCharacterIndex(code.CaretIndex);
   int i=plan.FindIndex(x=>row>=x.first&&row<=x.line);
   if(i<0)throw new Exception("请点选 MoveAbsJ 或对应的关节赋值行。");
   return i;
  };
  double factor=1;
  Action<int> begin=i=>{
   if(i<0||i>=plan.Count){stop();status.Text="已到末尾，点击复位从头开始。";return;}
   index=i;from=(double[])q.Clone();
   duration=Math.Max(.4,from.Select((x,j)=>Math.Abs(x-plan[i].q[j])).Max()/1.25);
   select(i);code.IsReadOnly=true;
   status.Text="运动 "+(i+1)+" / "+plan.Count+"   ·   RL 第 "+(plan[i].line+1)+" 行   ·   关节插值预览，未做碰撞检测";
   factor=(double)((ComboBoxItem)rate.SelectedItem).Tag;clock.Restart();tick.Start();
  };
  tick.Tick+=(s,e)=>{
   try{
    guard();
    double t=Math.Min(1,clock.Elapsed.TotalSeconds*factor/duration);
    double u=t*t*(3-2*t);draw(from.Select((x,j)=>x+(plan[index].q[j]-x)*u).ToArray());
    if(t>=1){cursor=index;if(continuous&&cursor+1<plan.Count)begin(cursor+1);else{stop();status.Text="已到运动 "+(cursor+1)+" / "+plan.Count+" · 第 "+(plan[cursor].line+1)+" 行";}}
   }catch(Exception ex){stop();status.Text=ex.Message;}
  };
  code.TextChanged+=(s,e)=>{stop();activeLine=-1;marker.Visibility=Visibility.Collapsed;trail.Clear();plan=null;cursor=-1;dirty=code.Text!=baseline;};
  Func<bool> discard=()=>!dirty||MessageBox.Show(offlineTeachingWindow,"替换当前未保存的仿真草稿？","保留修改",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
  Action<string,string> fill=(text,name)=>{
   file=name;code.Text=text;baseline=name.Length==0?"":code.Text;dirty=code.Text!=baseline;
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
   points.SelectedIndex=0;
  };
  points.SelectionChanged+=(s,e)=>showPoint();
  Func<string,Task> readVision=async picked=>{
   int version=++revision;jobs.Items.Clear();info.Text="读取本机 Mech-Vision 输出…";
   try{
    guard();
    string log=picked;
    if(String.IsNullOrEmpty(log)){
    var processes=Process.GetProcessesByName("mmind_vision");
    if(processes.Length!=1)throw new Exception("请仅打开一个对应的 Mech-Vision 实例。");
    string folder=Path.Combine(Path.GetDirectoryName(processes[0].MainModule.FileName),"logs");
    log=Path.Combine(folder,DateTime.Now.ToString("yyyy-MM-dd")+".log");
    if(!File.Exists(log))throw new Exception("今天还没有 Vision 输出日志。");
    }
    var result=await SceneProcess(ExportPython(),"-I -B -X utf8 "+Quote(Path.Combine(home,"程序","vision_sim_points.py"))+" "+Quote(project)+" "+Quote(log));
    if(revision!=version||!same())return;
    foreach(var job in Json.Rows(result["jobs"]))jobs.Items.Add(new ComboBoxItem{Content=Json.Num(job,"job")+" · "+Json.Str(job,"name"),Tag=job});
    jobs.SelectedIndex=0;
   }catch(Exception ex){if(version==revision)info.Text=ex.GetBaseException().Message;}
  };
  Func<Task> connect=async ()=>{
   if(loading)return;loading=true;
   try{
    stop();revision++;jobs.Items.Clear();info.Text="";activeLine=-1;marker.Visibility=Visibility.Collapsed;trail.Clear();robot=null;view.Content=null;label.Text="";
    status.Text="正在读取 Viz 机器人、末端和场景…";
    var owner=offlineTeachingWindow;
    liveRobotFollow.IsChecked=true;
    if(!liveBusy&&(!liveConnected||livePointsOnly||liveRobot==null))LiveConnect(false);
    int id=liveEpoch;
    for(int j=0;j<600&&(liveBusy||liveLoading||liveRobot==null&&liveConnected);j++){
     if(owner!=offlineTeachingWindow||id!=liveEpoch||!sim.IsVisible)return;
     await Task.Delay(100);
    }
    if(owner!=offlineTeachingWindow||id!=liveEpoch||!sim.IsVisible)return;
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
    robot=nb;layer=snapshot;epoch=id;source=liveRobot;project=liveProject;
    view.Content=snapshot.Root;homePose=nb.q;cursor=-1;plan=null;draw(homePose);fit();
    status.Text="NB80-50/2.6 · "+Path.GetFileName(project)+" · 选择 Vision 结果生成预览，或打开已有 RL。";
    await readVision(null);
   }catch(Exception ex){status.Text=ex.GetBaseException().Message;}
   finally{loading=false;}
  };
  head.Children.Add(SLButton("读取 Viz 场景",async ()=>await connect()));
  head.Children.Add(SLButton("选 Vision 日志",async ()=>{
   string log=PickFile("Mech-Vision 日志 (*.log)|*.log");
   if(!String.IsNullOrEmpty(log))await readVision(log);
  }));
  head.Children.Add(button("打开 RL",()=>{
   stop();if(!discard())return;
   string path=PickFile("珞石 RL 模块或工程 (*.mod;*.zip)|*.mod;*.zip");
   if(String.IsNullOrEmpty(path))return;path=RlModuleFile(path);if(path==null)return;
   fill(RlRead(path),path);parse();status.Text="已加载 "+plan.Count+" 个关节运动 · "+Path.GetFileName(path);
  }));
  head.Children.Add(button("另存程序",()=>{
   stop();if(String.IsNullOrWhiteSpace(code.Text))return;
   var picker=new Microsoft.Win32.SaveFileDialog{Filter="RL 模块 (*.mod)|*.mod",FileName=file.Length==0?"GZC_Vision_preview.mod":Path.GetFileNameWithoutExtension(file)+"_copy.mod",AddExtension=true};
   if(picker.ShowDialog(offlineTeachingWindow)!=true)return;
   using(var stream=new FileStream(picker.FileName,FileMode.CreateNew,FileAccess.Write))using(var writer=new StreamWriter(stream,new UTF8Encoding(false)))writer.Write(code.Text);
   baseline=code.Text;dirty=false;file=picker.FileName;lastRlDraft=file;status.Text="已另存 "+file;
  }));
  Func<Task<double[]>> livePose=async ()=>{
   stop();guard();var before=liveSample;
   for(int i=0;i<45&&before==liveSample;i++)await Task.Delay(70);
   guard();if(liveSample==before)throw new Exception("未收到新的 Viz 帧，请重新读取。");
   var fresh=new NbArm(liveFrame);
   if(NbArm.Error(robot.tcp,fresh.tcp)>1e-6||NbArm.Error(robot.baseInverse,fresh.baseInverse)>1e-6)throw new Exception("工具或基座已变更，请重读场景。");
   return fresh.q;
  };
  head.Children.Add(SLButton("更新实时位姿",async ()=>{
   try{var now=await livePose();stop();homePose=now;draw(now);refreshPath();cursor=-1;activeLine=-1;marker.Visibility=Visibility.Collapsed;status.Text="已更新 Viz 当前姿态 · "+liveSample.ToLocalTime().ToString("HH:mm:ss.fff")+" · 程序未修改";}
   catch(Exception ex){status.Text=ex.GetBaseException().Message;}
  }));
  Action<int,double[],string> updatePoint=(i,now,origin)=>{
   var changed=plan[i].Update(code.Text,now,origin);
   SimMove.Parse(changed,robot);
   code.BeginChange();try{code.SelectAll();code.SelectedText=changed;}finally{code.EndChange();}
   parse();select(i);cursor=i;draw(now);
   status.Text=origin+" 已写入运动 "+(i+1)+" · Ctrl+Z 撤销，另存后生效。";
  };
  head.Children.Add(SLButton("用 Viz 更新程序点",async ()=>{
   try{
    stop();parse();int i=chosen();string old=code.Text;
    var now=await livePose();stop();
    if(old!=code.Text||i!=chosen())throw new Exception("选择已变化，请重新点选。");
    updatePoint(i,now,"Viz "+liveSample.ToLocalTime().ToString("HH:mm:ss.fff"));
   }catch(Exception ex){status.Text=ex.GetBaseException().Message;}
  }));
  head.Children.Add(button("撤销",()=>{stop();if(code.CanUndo)code.Undo();}));
  feed.Children.Add(SLButton("刷新 Vision",async ()=>await readVision(null)));
  feed.Children.Add(jobs);feed.Children.Add(points);feed.Children.Add(down);var liftLabel=SLText("抬高 mm");liftLabel.VerticalAlignment=VerticalAlignment.Center;feed.Children.Add(liftLabel);feed.Children.Add(height);
  feed.Children.Add(SLButton("生成取点预览",()=>{
   try{
    stop();guard();var p=selectedPoint();if(p==null)throw new Exception("请先读取 Vision 记录。");
    double z;if(!Double.TryParse(height.Text,out z)||!(z>0&&z<=500))throw new Exception("请填写 0 到 500 mm 之间的抬高量。");
    var target=NbArm.Pose(p);
    if(down.IsChecked==true)target=NbArm.R(new Vector3D(1,0,0),Math.PI)*target;
    var above=target;above.OffsetZ+=z/1000;
    var pre=robot.Solve(above,homePose);var pick=robot.Solve(target,pre);
    string tag="Vision job "+Json.Num(selectedJob(),"job")+" #"+(points.SelectedIndex+1)+" "+Json.Str(selectedJob(),"time");
    var text=new StringBuilder("GLOBAL PROC GZC_Preview()\r\n    VAR jointtarget targetAxes;\r\n    // GZC OFFLINE PREVIEW ONLY\r\n    RETURN;\r\n");
    SimMove.Append(text,pre,tag+" approach");SimMove.Append(text,pick,tag+" pick");SimMove.Append(text,pre,tag+" retract");
    text.AppendLine("ENDPROC");
    if(!discard())return;
    fill(text.ToString(),"");parse();draw(homePose);
    status.Text="Vision 快照 · 接近 → 抓取 → 抬起 · 仅预览 RETURN 后的定点，未加入夹具控制。";
   }catch(Exception ex){status.Text=ex.GetBaseException().Message;}
  },true));
  feed.Children.Add(button("用 Vision 更新选中点",()=>{
   stop();parse();int i=chosen();var p=selectedPoint();
   if(p==null)throw new Exception("请先读取 Vision 输出。");
   var target=NbArm.Pose(p);
   if(down.IsChecked==true)target=NbArm.R(new Vector3D(1,0,0),Math.PI)*target;
   var updated=robot.Solve(target,plan[i].q);
   updatePoint(i,updated,"Vision job "+Json.Num(selectedJob(),"job")+" #"+(points.SelectedIndex+1)+" "+Json.Str(selectedJob(),"time"));
  }));
  playback.Children.Add(button("上一步",()=>{stop();parse();if(cursor>0)begin(cursor-1);else{activeLine=-1;marker.Visibility=Visibility.Collapsed;draw(homePose);cursor=-1;status.Text="已回到起始姿态";}}));
  playback.Children.Add(button("下一步",()=>{stop();parse();begin(cursor+1);}));
  playback.Children.Add(button("连续运行",()=>{
   parse();continuous=true;
   if(index>=0&&!tick.IsEnabled){clock.Start();tick.Start();}else if(index<0)begin(cursor+1);
  }));
  playback.Children.Add(button("暂停",()=>{if(tick.IsEnabled){tick.Stop();clock.Stop();status.Text="已暂停 · 点击连续运行继续";}}));
  playback.Children.Add(button("复位",()=>{stop();guard();cursor=-1;activeLine=-1;marker.Visibility=Visibility.Collapsed;draw(homePose);code.CaretIndex=0;code.ScrollToHome();status.Text="已复位";}));
  playback.Children.Add(rate);playback.Children.Add(trace);
  playback.Children.Add(button("预览选中行",()=>{stop();parse();begin(chosen());}));
  code.MouseDoubleClick+=(s,e)=>{try{stop();parse();begin(chosen());e.Handled=true;}catch(Exception ex){status.Text=ex.Message;}};
  bool prior=liveRobotFollow!=null&&liveRobotFollow.IsChecked==true;
  Action<bool> mode=program=>{
   stop();nbPreviewVisible=program;
   sim.Visibility=program?Visibility.Visible:Visibility.Collapsed;
   manual.Visibility=program?Visibility.Collapsed:Visibility.Visible;
   if(program&&!same())sim.Dispatcher.BeginInvoke(new Action(async ()=>await connect()),DispatcherPriority.Loaded);
   else if(program)fit();
  };
  modes.Children.Add(button("RL 程序仿真",()=>mode(true)));
  modes.Children.Add(button("手动示教 / STL",()=>mode(false)));
  body.Loaded+=(s,e)=>{
   var owner=Window.GetWindow(body);
   owner.Closing+=(a,b)=>{if(!discard())b.Cancel=true;};
   owner.Closed+=(a,b)=>{revision++;stop();nbPreviewVisible=false;if(!prior){liveRobotFollow.IsChecked=false;LiveUpdateViews();}};
   if(lastRlDraft.Length>0&&File.Exists(lastRlDraft))try{fill(RlRead(lastRlDraft),lastRlDraft);}catch(Exception err){status.Text=err.Message;}
   mode(true);
  };
  return body;
 }
}
}
