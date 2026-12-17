using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace MechMindExportTool {
public partial class Tool {
 Window onlineProgramWindow;
 Action<Dictionary<string,object>> onlineProgramEvent;
 Action<bool> refreshInlineProgram;

 void ShowOnlineRobotProgram(){ShowOnlineRobotProgram(null);}
 void ShowOnlineRobotProgram(ContentControl inline,bool show=true){
  if(inline!=null&&inline.Content!=null){if(refreshInlineProgram!=null)refreshInlineProgram(show);return;}
  if(inline==null&&standardOnlineHost!=null&&standardOnlineHost.Content!=null){
   ShowStandardInterfaceWorkspace();if(refreshInlineProgram!=null)refreshInlineProgram(true);return;
  }
  if(onlineProgramWindow!=null){if(show)onlineProgramWindow.Activate();return;}
  Func<Window> owner=()=>onlineProgramWindow??window;
  var panel=new StackPanel();
  var status=SLText("连接控制器后读取当前任务。");status.TextWrapping=TextWrapping.Wrap;
  panel.Children.Add(status);
  var active=SLText("");active.TextWrapping=TextWrapping.Wrap;panel.Children.Add(active);
  var target=new WrapPanel();
  var task=new ComboBox{MinWidth=160,Margin=new Thickness(0,0,8,8)};
  var module=new ComboBox{MinWidth=220,Margin=new Thickness(0,0,8,8)};
  var editor=new TextBox{AcceptsReturn=true,AcceptsTab=true,IsReadOnly=true,
    FontFamily=new FontFamily("Consolas"),Height=310,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
    HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
  var diff=new TextBox{IsReadOnly=true,Height=150,FontFamily=new FontFamily("Consolas"),
    VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
  string original="",savedDraft="",revision="",readSession="",loadedTask="",loadedModule="",reviewed=null,activeModule="",deployment="";
  string pendingPoint="",pendingVisualSolution="";
  string listedSession="";
  string cycleSource="",cycleRevision="";
  Dictionary<string,object> visualSample=null;
  bool traceGap=true;
  DateTime lastExecutionTime=DateTime.MinValue;
  bool pending=false,updating=false,newDraft=false,canCreateOnline=false;
  bool testDraft=false;
  string rokaeDraftPath="";
  Func<bool> rokae=()=> (controlConnected?controlAdapter:StandardTargetAdapter())=="rokae_xcore";
  bool testFromTeaching=false;
  int testSlot=0;
  string testSession="";
  var testPoints=new string[2];
  var testPanel=new Expander{Header="两定点实机测试"};
  var testStatus=SLText("分别在两个位置停稳后采样。");
  testStatus.TextWrapping=TextWrapping.Wrap;
  Button sampleA=null,sampleB=null,generateTest=null;
  var controls=new List<Button>();
  Button submit=null,preview=null,save=null,create=null,deploy=null,openSource=null,list=null,read=null;
  Button executeOnce=null,executeStep=null,executeStop=null,executionArm=null,releaseHold=null;
  string lastTeachingState="";
  Button capturePoint=null,applyVisual=null,readVisual=null,addRapidPoint=null,buildRound=null;
  Button generateYaskawa=null;
  var cyclePanel=new Expander{Header="从当前作业生成到点拍照"};
  ComboBox pointTarget=null;
  var executionPanel=new StackPanel{Visibility=Visibility.Collapsed};
  var executionStatus=SLText("请先读取程序正文。");
  var alarmSnapshot=SLText("");
  executionStatus.TextWrapping=alarmSnapshot.TextWrapping=TextWrapping.Wrap;
  Dictionary<string,object> execution=null;
  var rlMark=SLButton("插入步骤标记",()=>{
   if(!rokae()||rokaeDraftPath.Length==0||pending||editor.IsReadOnly)return;
   int line=editor.GetLineIndexFromCharacterIndex(editor.CaretIndex);
   if(line<0||editor.SelectionLength!=0||editor.GetLineText(line).Trim().Length>0){
    status.Text="请在目标指令前的空行插入标记。";return;
   }
   try{
    int at,count;
    if(ReadRokaeBlock(editor.Text,editor.CaretIndex,out at,out count)!=null)
     throw new ArgumentException("请在自动生成段以外插入标记。");
    string marker=RlPublish(NewRlStep(editor.Text),4);
    editor.SelectedText=marker.Replace("\n",editor.Text.Contains("\r\n")?"\r\n":"\n");
    status.Text="已插入步骤回传。请检查专用 GZCTrace 寄存器，另存副本。";
   }catch(Exception ex){status.Text=ex.Message;}
  });
  var rlFollow=new CheckBox{Content="跟随标记",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6)};
  var rlHint=SLText("");
  rlHint.TextWrapping=TextWrapping.Wrap;
  var rlMirror=new TextBox{IsReadOnly=true,IsReadOnlyCaretVisible=true,IsInactiveSelectionHighlightEnabled=true,
   FontFamily=editor.FontFamily,Height=210,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
   HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,Visibility=Visibility.Collapsed};
  var rlMonitor=new StackPanel();
  rlMonitor.Children.Add(rlHint);rlMonitor.Children.Add(rlMirror);
  rlFollow.Unchecked+=(s,e)=>{rlMirror.Visibility=Visibility.Collapsed;rlHint.Text="";};
  rlMonitor.Loaded+=(s,e)=>rlMonitor.Tag=BindRokaeTrace(rlFollow,rlMirror,rlHint,editor,()=>rokaeDraftPath);
  rlMonitor.Unloaded+=(s,e)=>rlMonitor.Tag=null;
  var rlInsert=SLButton("Vision 取点 / 相对点",()=>EditRokaeBlock(owner(),editor,status,
   ()=>rokae()&&rokaeDraftPath.Length>0&&!pending&&!editor.IsReadOnly));
  rlInsert.ToolTip="打开 RL 模块后，光标放在空行插入，放在已生成段内修改。";
  Action refresh=()=>{
   if(testSession!=controlSession||!controlConnected){
    testSession=controlSession;
    Array.Clear(testPoints,0,testPoints.Length);
    if(!pending)testStatus.Text="分别在两个位置停稳后采样。";
   }
   bool testAvailable=!rokae()&&rokaeDraftPath.Length==0&&controlConnected&&deployment=="job"&&listedSession==controlSession;
   testPanel.Visibility=testAvailable?Visibility.Visible:Visibility.Collapsed;
   if(sampleA!=null)sampleA.IsEnabled=sampleB.IsEnabled=testAvailable&&!pending&&!controlBusy;
   if(generateTest!=null)generateTest.IsEnabled=testAvailable&&!pending&&!controlBusy&&testPoints.All(value=>value!=null);
   foreach(var button in controls)button.IsEnabled=!pending;
   task.IsEnabled=module.IsEnabled=editor.IsEnabled=!pending;
   bool projectOnly=rokae(),localRokae=rokaeDraftPath.Length>0;
   rlInsert.Visibility=rlMark.Visibility=rlFollow.Visibility=rlMonitor.Visibility=projectOnly?Visibility.Visible:Visibility.Collapsed;
   rlInsert.IsEnabled=rlMark.IsEnabled=rlFollow.IsEnabled=projectOnly&&localRokae&&!pending&&!editor.IsReadOnly;
   if(projectOnly&&(!controlConnected||listedSession!=controlSession))active.Text="";
   if(list!=null){
    list.Content=projectOnly?"刷新工程列表":"刷新程序列表";
    list.IsEnabled=!pending&&controlConnected;
    list.Visibility=projectOnly&&!controlConnected?Visibility.Collapsed:Visibility.Visible;
   }
   task.Visibility=module.Visibility=projectOnly?Visibility.Collapsed:Visibility.Visible;
   if(read!=null){read.Visibility=projectOnly?Visibility.Collapsed:Visibility.Visible;read.IsEnabled=!pending&&controlConnected&&module.SelectedItem!=null;}
   if(create!=null)create.Visibility=projectOnly?Visibility.Collapsed:Visibility.Visible;
   if(preview!=null)preview.Visibility=projectOnly||localRokae?Visibility.Collapsed:Visibility.Visible;
   if(submit!=null)submit.Visibility=projectOnly||localRokae?Visibility.Collapsed:Visibility.Visible;
   bool draft=revision.Length>0&&!editor.IsReadOnly&&editor.Text!=original&&readSession==controlSession;
   if(preview!=null)preview.IsEnabled=!projectOnly&&!localRokae&&!pending&&draft;
   if(submit!=null)submit.IsEnabled=!projectOnly&&!localRokae&&!pending&&readSession==controlSession&&
    (newDraft?canCreateOnline&&controlConnected&&editor.Text.Trim().Length>0:draft&&reviewed==editor.Text);
   if(submit!=null)submit.Content=newDraft?"新建到控制柜":"写回程序";
   if(save!=null)save.IsEnabled=!pending&&(newDraft||revision.Length>0);
   if(create!=null)create.IsEnabled=!projectOnly&&!pending&&controlConnected&&task.SelectedItem!=null;
   if(openSource!=null){
    openSource.Content=projectOnly?"打开 RL 模块":"打开源程序";
    openSource.Visibility=projectOnly||(controlConnected&&deployment.Length>0)?Visibility.Visible:Visibility.Collapsed;
    openSource.IsEnabled=!pending&&(projectOnly||controlConnected&&task.SelectedItem!=null);
   }
   if(deploy!=null){
    deploy.Visibility=!projectOnly&&!localRokae&&controlConnected&&deployment.Length>0?Visibility.Visible:Visibility.Collapsed;
    deploy.Content=deployment=="job"?"上传、加载并核验":"编译、传输并核验";
    deploy.IsEnabled=!projectOnly&&!localRokae&&!pending&&controlConnected&&readSession==controlSession&&editor.Text.Trim().Length>0&&
     (draft||newDraft&&(deployment=="compile"||cycleRevision.Length>0||testDraft));
   }
   cyclePanel.Visibility=!projectOnly&&!localRokae&&controlConnected&&deployment=="job"?Visibility.Visible:Visibility.Collapsed;
   if(generateYaskawa!=null)generateYaskawa.IsEnabled=!pending&&deployment=="job"&&controlConnected&&
    readSession==controlSession&&revision.Length>0&&editor.Text==original;
   if(executeOnce!=null){
    bool supported=!projectOnly&&!localRokae&&controlConnected&&(deployment=="compile"||deployment=="job");
    executionPanel.Visibility=supported?Visibility.Visible:Visibility.Collapsed;
    var pointer=Json.Value(execution,"progpointer") as Dictionary<string,object>;
    bool same=controlConnected&&revision.Length>0&&readSession==controlSession&&
     Json.Str(execution,"task")==loadedTask&&Json.Str(pointer,"module")==loadedModule;
    bool ready=!pending&&same&&!draft&&!newDraft&&controlUnlocked&&Json.Bool(execution,"ready")&&
     (DateTime.UtcNow-lastExecutionTime).TotalSeconds<4;
    string cycle=Json.Str(execution,"cycle");
    executeOnce.IsEnabled=ready&&(deployment=="compile"||cycle=="once");
    executeStep.IsEnabled=ready&&(deployment=="compile"||cycle=="step");
    executeStop.Content=deployment=="job"?"保持暂停":"停止程序";
    executeStop.IsEnabled=!pending&&supported&&controlConnected&&readSession==controlSession&&revision.Length>0;
    executionArm.IsEnabled=!pending&&controlConnected&&revision.Length>0;
    executionArm.Content=controlUnlocked?"锁定执行":"解锁执行";
    releaseHold.Visibility=deployment=="job"&&Json.Bool(execution,"hold")?Visibility.Visible:Visibility.Collapsed;
    releaseHold.IsEnabled=!pending&&controlConnected&&listedSession==controlSession&&Json.Bool(execution,"hold_release_ready")&&
     (DateTime.UtcNow-lastExecutionTime).TotalSeconds<4;
   }
   if(capturePoint!=null){
    bool current=!projectOnly&&!localRokae&&!pending&&controlConnected&&readSession==controlSession&&revision.Length>0&&!editor.IsReadOnly;
    bool stopped=Json.Str(execution,"execution")=="stopped"&&!Json.Bool(execution,"alarm");
    bool rapidDraft=!projectOnly&&!localRokae&&!pending&&controlConnected&&readSession==controlSession&&deployment=="compile"&&!editor.IsReadOnly;
    capturePoint.IsEnabled=current&&stopped&&(deployment=="compile"||deployment=="job");
    pointTarget.IsEnabled=current||rapidDraft;
    readVisual.IsEnabled=rapidDraft&&stopped;
    applyVisual.IsEnabled=rapidDraft&&visualSample!=null&&
     pendingVisualSolution==E<TextBox>("Solution").Text.Trim();
    if(addRapidPoint!=null)addRapidPoint.IsEnabled=rapidDraft&&stopped;
    if(buildRound!=null)buildRound.IsEnabled=rapidDraft;
    if(inline!=null)StandardTeachingTarget(current&&stopped&&deployment=="job"?pointTarget.Text.Trim():"");
   }
   if(inline!=null&&executeOnce!=null){
    var teachingState=new{kind="program-state",connected=controlConnected,revision=readSession==controlSession?revision:"",
     arm=executionArm.IsEnabled,armed=controlUnlocked,run=executeOnce.IsEnabled,step=executeStep.IsEnabled,
     stop=executeStop.IsEnabled,deploy=deploy!=null&&deploy.IsEnabled,teach=capturePoint!=null&&capturePoint.IsEnabled};
    string serialized=Json.Write(teachingState);
    if(serialized!=lastTeachingState){lastTeachingState=serialized;standardTeachingProgramState=teachingState;PostStandardTeaching(teachingState);}
   }
  };
  Func<bool> canDiscard=()=>editor.Text==savedDraft||MessageBox.Show(
   "要放弃尚未保存的修改吗？","机器人程序草稿",MessageBoxButton.OKCancel,
   MessageBoxImage.Question)==MessageBoxResult.OK;
  Action<object,string> send=(command,message)=>{
   if(!controlConnected){status.Text="请先在机器人控制中连接控制器。";return;}
   try{ControlSend(command);pending=true;status.Text=message;}catch(Exception error){status.Text=error.Message;}
   refresh();
  };
  list=SLButton("刷新程序列表",()=>{
   if(!rokae()&&!canDiscard())return;
   send(new{action="program_online_tasks",session=controlSession},rokae()?"正在读取珞石工程…":"正在读取控制器任务…");
  });
  controls.Add(list);target.Children.Add(list);
  target.Children.Add(task);target.Children.Add(module);
  read=SLButton("读取并编辑",()=>{
   if(task.SelectedItem==null||module.SelectedItem==null){status.Text="请选择程序对象。";return;}
   if(!canDiscard())return;
   send(new{action="program_online_read",session=controlSession,task=task.SelectedItem.ToString(),
    module=module.SelectedItem.ToString()},"正在读取控制器程序正文…");
  });
  controls.Add(read);target.Children.Add(read);
  create=SLButton("新建程序",()=>{
   if(task.SelectedItem==null||!canDiscard())return;
   string filename=PromptOnlineProgramName();
   if(filename==null)return;
   rokaeDraftPath="";
   newDraft=true;
   testDraft=false;
   cycleSource=cycleRevision="";
   loadedTask=task.SelectedItem.ToString();
   loadedModule=filename;
   readSession=controlSession;
   revision="";
   original=savedDraft=controlAdapter=="abb_rws"?"MODULE "+filename+"\n    PROC main()\n    ENDPROC\nENDMODULE":
    controlAdapter=="denso_bcap"?"Sub Main\n\nEnd Sub":
    controlAdapter=="ur_dashboard"?"def "+Path.GetFileNameWithoutExtension(filename)+"():\n  # Program\nend\n":"";
   editor.IsReadOnly=false;
   editor.Text=original;
   status.Text=filename+(canCreateOnline?" · 新建草稿":" · 新建草稿，可另存本机后从厂家工具导入");
   refresh();
  });
  target.Children.Add(create);
  openSource=SLButton("打开源程序",()=>{
   bool localRokae=rokae();
   if((!localRokae&&task.SelectedItem==null)||!canDiscard())return;
   bool rapid=deployment=="compile";
   var picker=new Microsoft.Win32.OpenFileDialog{Filter=localRokae?"珞石 RL 模块或工程 (*.mod;*.zip)|*.mod;*.zip":rapid?"RAPID 模块 (*.mod)|*.mod":"INFORM 作业 (*.JBI)|*.JBI",CheckFileExists=true};
   if(picker.ShowDialog(owner())!=true)return;
   try{
    string chosenPath=localRokae?RlModuleFile(picker.FileName):picker.FileName;
    if(chosenPath==null)return;
    if(new FileInfo(chosenPath).Length>1024*1024)throw new InvalidOperationException("源程序超过 1 MiB。");
    string content=File.ReadAllText(chosenPath,new UTF8Encoding(false,true));
    if(localRokae){
     rokaeDraftPath=Path.GetFullPath(chosenPath);lastRlDraft=rokaeDraftPath;
     loadedTask=readSession=revision="";
     loadedModule=Path.GetFileName(rokaeDraftPath);
     original=savedDraft=content;
     newDraft=true;
     editor.IsReadOnly=false;
     editor.Text=content;
     status.Text=loadedModule+(chosenPath==picker.FileName?" · RL 草稿":" · ZIP 中的本机副本，另存后可跟随文件");
     refresh();
     return;
    }
    string pattern=rapid?@"^\s*MODULE\s+([A-Za-z][A-Za-z0-9_]{0,31})\b":@"^//NAME[ \t]+([A-Z0-9_+-]{1,32})[ \t]*\r?$";
    var match=Regex.Match(content,pattern,RegexOptions.Multiline|(rapid?RegexOptions.IgnoreCase:RegexOptions.None));
    if(!match.Success)throw new InvalidOperationException("无法从源程序确定模块或作业名。");
    string targetName=match.Groups[1].Value+(rapid?"":".JBI");
    string targetTask=task.SelectedItem.ToString();
    bool existing=revision.Length>0&&readSession==controlSession&&loadedTask==targetTask&&
     String.Equals(loadedModule,targetName,StringComparison.OrdinalIgnoreCase);
    if(existing&&editor.IsReadOnly)throw new InvalidOperationException("控制柜返回的目标程序为只读。");
    if(!existing&&!rapid)throw new InvalidOperationException("请先读取控制柜上的同名 JBI 作业，再打开这份源程序。");
    if(!existing){
     newDraft=true;
     loadedTask=targetTask;
     loadedModule=targetName;
     readSession=controlSession;
     original=revision="";
    }
    rokaeDraftPath="";
    savedDraft=content;
    editor.IsReadOnly=false;
    editor.Text=content;
    status.Text=targetTask+" / "+targetName+" · 源程序已打开";
    refresh();
   }catch(Exception ex){status.Text=ex.GetBaseException().Message;}
  });
  var rlConsole=new StackPanel();
  rlMonitor.Children.Insert(0,rlConsole);
  var acceptRl=BuildRlConsole(rlConsole,editor,()=>rokaeDraftPath,()=>savedDraft,(file,text)=>{
   rokaeDraftPath=file;loadedModule=Path.GetFileName(file);loadedTask=readSession=revision="";
   original=savedDraft=text;newDraft=true;editor.IsReadOnly=false;editor.Text=text;refresh();
  },()=>rokae()&&!pending,send);
  target.Children.Add(openSource);target.Children.Add(rlInsert);target.Children.Add(rlMark);target.Children.Add(rlFollow);panel.Children.Add(target);panel.Children.Add(rlMonitor);
  var executionActions=new WrapPanel();
  Action<string> run=mode=>{
   var pointer=Json.Value(execution,"progpointer") as Dictionary<string,object>;
   send(new{action="program_online_execute",session=controlSession,task=loadedTask,module=loadedModule,
    revision=revision,mode=mode,line=(int)Json.Num(pointer,"line"),
    routine=Json.Value(pointer,"routine"),step=Json.Value(pointer,"step"),confirmed=true},
    mode=="stop"?"正在请求停止程序…":"正在提交执行请求…");
  };
  executionArm=SLButton("解锁执行",()=>{
   try{
    if(!controlUnlocked&&MessageBox.Show(owner(),
     "解锁后，点击「单步」或「运行一次」会让实体机器人执行程序。","解锁实机执行",
     MessageBoxButton.OKCancel,MessageBoxImage.Warning)!=MessageBoxResult.OK)return;
    if(controlUnlocked)ControlSend(new{action="lock"});
    else ControlSend(new{action="arm",seconds=10});
   }catch(Exception error){executionStatus.Text=error.Message;}
  });
  executeStep=SLButton("单步",()=>run("step"));
  executeOnce=SLButton("运行一次",()=>run("once"),true);
  executeStop=SLButton("停止程序",()=>run("stop"));
  releaseHold=SLButton("解除 PC 保持",()=>{
   if(!releaseHold.IsEnabled)return;
   var pointer=Json.Value(execution,"progpointer") as Dictionary<string,object>;
   string name=Json.Str(pointer,"module");
   if(name.Length==0)return;
   if(MessageBox.Show(owner(),"请确认现场允许解除 PC 保持。当前作业为 "+name+"。此操作只解除保持，伺服保持关闭。",
    "解除 PC 保持",MessageBoxButton.OKCancel,MessageBoxImage.Warning)!=MessageBoxResult.OK)return;
   controlUnlocked=false;
   send(new{action="program_online_execute",session=controlSession,task=Json.Str(execution,"task"),module=name,
    mode="release_hold",line=(int)Json.Num(pointer,"line"),step=(int)Json.Num(pointer,"step"),confirmed=true},
    "正在解除 PC 保持并读取确认…");
  });
  foreach(var button in new[]{executionArm,executeStep,executeOnce,executeStop,releaseHold})executionActions.Children.Add(button);
  executionPanel.Children.Add(executionActions);
  executionPanel.Children.Add(executionStatus);
  executionPanel.Children.Add(alarmSnapshot);
  panel.Children.Add(executionPanel);
  var pointPanel=new StackPanel();
  pointPanel.Children.Add(SLText("更新当前程序定点",true));
  var pointStatus=SLText("读取程序正文后，选择要更新的定点。");pointStatus.TextWrapping=TextWrapping.Wrap;
  pointTarget=new ComboBox{IsEditable=true,MinWidth=140,Margin=new Thickness(0,0,6,5)};
  pointTarget.AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler((s,e)=>refresh()));
  if(inline!=null)standardTeachingWriteDraft=joints=>{
   if(!controlConnected||readSession!=controlSession||deployment!="job"||revision.Length==0||editor.IsReadOnly||
      pending||Json.Str(execution,"execution")!="stopped"||Json.Bool(execution,"alarm")||
      (DateTime.UtcNow-lastExecutionTime).TotalSeconds>=4||pointTarget.Text.Trim().Length==0)
    throw new InvalidOperationException("请读取安川作业、选择要更新的脉冲定点，并确认控制器正常停止。");
   pendingPoint=pointTarget.Text.Trim();
   bool live=TeachingPosePolling;
   send(new{action=live?"program_online_teach":"program_online_model_teach",session=controlSession,task=loadedTask,module=loadedModule,
    revision=revision,joints=live?null:joints},live?"正在读取实机脉冲并更新定点…":"正在用控制器运动学换算 GP12 示教点…");
   if(!pending)PostStandardTeaching(new{kind="draft-result",message=status.Text});
  };
  var pointActions=new WrapPanel();pointActions.Children.Add(pointTarget);
  capturePoint=SLButton("读取实机并更新草稿",()=>{
   pendingPoint=pointTarget.Text.Trim();
   if(pendingPoint.Length==0){pointStatus.Text="请选择草稿中的目标定点。";return;}
   send(new{action="program_online_teach",session=controlSession,task=loadedTask,module=loadedModule,revision=revision},
    "正在读取控制器当前定点…");
  });
  pointActions.Children.Add(capturePoint);pointPanel.Children.Add(pointActions);
  addRapidPoint=SLButton("新增实机定点",()=>{
   try{
    var pose=Json.Value(execution,"stopped_pose") as Dictionary<string,object>;
    if((DateTime.UtcNow-lastExecutionTime).TotalSeconds>=3||Json.Str(execution,"task")!="T_ROB1")
     throw new InvalidOperationException("请等待读取当前 ABB 机械单元的最新关节角。");
    string name=pointTarget.Text.Trim();
    editor.Text=ProgramPointDraft.AddRapidPoint(editor.Text,name,Numbers(Json.Value(pose,"values")));
    pointTarget.Items.Add(name);pointTarget.SelectedItem=name;
    pointStatus.Text=name+" 已加入当前 RAPID 草稿。";
   }catch(Exception error){pointStatus.Text=error.GetBaseException().Message;}
  });
  pointActions.Children.Add(addRapidPoint);
  var visualPanel=new StackPanel();
  var visualEndpoint=new StackPanel();
  var visionAddress=SLField(visualEndpoint,"视觉工控机 IPv4","");
  var visionPort=SLField(visualEndpoint,"端口","50000");
  var visionProject=AddVisionProjectPicker(visualEndpoint,true);
  visualPanel.Children.Add(visualEndpoint);
  var visionBinding=SLText("选择要触发的 Vision 工程，或沿用当前方案的 Viz 绑定。");visionBinding.TextWrapping=TextWrapping.Wrap;
  visualPanel.Children.Add(visionBinding);
  var visualActions=new WrapPanel();
  readVisual=SLButton("触发拍照并读取本轮点",async ()=>{
   string solution=E<TextBox>("Solution").Text.Trim();
   string session=controlSession,programRevision=revision;
   string host=visionAddress.Text.Trim();int port;
   RegisteredVisionProject chosen;
   try{chosen=visionProject();}catch(Exception error){pointStatus.Text=error.Message;return;}
   int projectNumber=chosen.Number;
   bool directVision=projectNumber>0;
   if(revision.Length==0&&!directVision){pointStatus.Text="新建草稿试拍请选择固定相机的 Vision 工程。";return;}
   if((!directVision&&solution.Length==0)||!Int32.TryParse(visionPort.Text,out port)||port<1||port>65535||host.Length==0){
    pointStatus.Text="请填写视觉工控机 IPv4 和端口。";return;
   }
   var joints=Numbers(Json.Value(Json.Value(execution,"stopped_pose") as Dictionary<string,object>,"values"));
   if(joints.Length!=6){pointStatus.Text="请在拍照位正常停止，等待读取六轴关节角。";return;}
   visualSample=null;pendingVisualSolution="";pending=true;refresh();
   try{
    if(directVision){
     visionBinding.Text=chosen+" · 路径规划输出";
     if(MessageBox.Show(owner(),"请确认视觉工控机已加载 "+chosen+"。路径规划使用当前 ABB 型号和对应工具，输出设为预定义（机器人路径）。",
      "确认纯 Vision 试拍",MessageBoxButton.OKCancel,MessageBoxImage.Question)!=MessageBoxResult.OK){pending=false;refresh();return;}
     pendingVisualSolution=solution;pending=false;
     send(new{action="program_online_visual",session=session,task=loadedTask,module=loadedModule,revision=programRevision,
      confirmed_loaded=true,vision_project=projectNumber,vision_host=host,vision_port=port},"正在读取 Vision 本轮路径…");
     return;
    }
    var args="-I -X utf8 -B "+Quote(Path.Combine(home,"程序","robot_program_export.py"))+
     " inspect "+Quote(solution)+" "+Quote(Path.Combine(Suite,"Communication Component","Robot_Interface"))+" --solution";
    var info=await SceneProcess(ExportPython(),args);
    var binding=Json.Value(info,"vision_binding") as Dictionary<string,object>;
    if(binding==null)throw new InvalidOperationException("当前方案缺少有绑定的拍照位 → 视觉识别 → 视觉移动。");
    if(solution!=E<TextBox>("Solution").Text.Trim()||session!=controlSession||programRevision!=revision)
     throw new InvalidOperationException("方案或控制器程序已切换，请重试。");
    var capture=Json.Value(binding,"capture") as Dictionary<string,object>;
    var recognition=Json.Value(binding,"recognition") as Dictionary<string,object>;
    var move=Json.Value(binding,"visual_move") as Dictionary<string,object>;
    visionBinding.Text=Json.Str(capture,"name")+" → "+Json.Str(recognition,"name")+" → "+Json.Str(move,"name")+
     "\n视觉服务 · "+Json.Str(binding,"vision_service");
    if(MessageBox.Show(owner(),visionBinding.Text+"\n确认工控机已加载同一方案，机器人位于拍照位，固定相机可拍照。",
     "确认试拍",MessageBoxButton.OKCancel,MessageBoxImage.Question)!=MessageBoxResult.OK){pending=false;refresh();return;}
    pendingVisualSolution=solution;
    pending=false;
    send(new{action="program_online_visual",session=session,task=loadedTask,module=loadedModule,revision=programRevision,
     solution=solution,confirmed_loaded=true,source_sha256=Json.Str(info,"source_sha256"),joints_deg=joints,
     vision_host=host,vision_port=port},"正在读取本轮路径…");
   }catch(Exception error){pending=false;pointStatus.Text=error.GetBaseException().Message;refresh();}
  },true);
  applyVisual=SLButton("用视觉点更新草稿",()=>{
   if(visualSample==null||pendingVisualSolution!=E<TextBox>("Solution").Text.Trim())return;
   try{
    editor.Text=ProgramPointDraft.Update(editor.Text,pointTarget.Text.Trim(),Json.Str(visualSample,"kind"),
     Numbers(Json.Value(visualSample,"values")),(int)Json.Num(visualSample,"tool"));
    visualSample=null;pointStatus.Text="本轮视觉点已更新到草稿。核对改动后可编译。";refresh();
   }catch(Exception error){pointStatus.Text=error.GetBaseException().Message;}
  });
  visualActions.Children.Add(readVisual);visualActions.Children.Add(applyVisual);visualPanel.Children.Add(visualActions);
  var round=new StackPanel();
  var captureName=SLField(round,"拍照位 jointtarget","P_CAPTURE");
  var exitName=SLField(round,"退出位 jointtarget","P_EXIT");
  var motionTool=SLField(round,"控制器 RAPID 工具","tool0");
  var visionTool=SLField(round,"Vision 返回工具号","");
  var movePath=new CheckBox{Content="按返回的关节路径移动（MoveAbsJ）"};round.Children.Add(movePath);
  buildRound=SLButton("生成拍照取点程序",()=>{
   try{
    int port,toolId;int project=visionProject().Number;
    if(project==0||!Int32.TryParse(visionPort.Text,out port)||!Int32.TryParse(visionTool.Text,out toolId))
     throw new InvalidOperationException("请选择 Vision 工程，并填写视觉端口和返回工具号。");
    bool linked;
    editor.Text=ProgramPointDraft.AddVisionRound(editor.Text,visionAddress.Text.Trim(),port,(uint)project,captureName.Text.Trim(),exitName.Text.Trim(),motionTool.Text.Trim(),toolId,movePath.IsChecked==true,out linked);
    pointStatus.Text=linked?"已生成并接到空白 main。柜内需要 Mech-Mind 官方 MM_Module。":"已加入 GzcVisionRound 例程。在现有流程对应位置调用 GzcVisionRound; 后编译。柜内需要官方 MM_Module。";
   }catch(Exception error){pointStatus.Text=error.GetBaseException().Message;}
  });
  round.Children.Add(buildRound);
  visualPanel.Children.Add(new Expander{Header="生成 ABB 到点拍照流程",Content=round});
  visualPanel.Children.Add(SLButton("生成每轮取点程序",()=>ShowRobotProgramExport(false)));
  pointPanel.Children.Add(new Expander{Header="视觉工程更新点位",Content=visualPanel});
  pointPanel.Children.Add(pointStatus);panel.Children.Add(pointPanel);
  var cycleFields=new StackPanel();cyclePanel.Content=cycleFields;
  var cycleCapture=new ComboBox();var cycleExit=new ComboBox();
  cycleFields.Children.Add(SLText("拍照位"));cycleFields.Children.Add(cycleCapture);
  cycleFields.Children.Add(SLText("退出位"));cycleFields.Children.Add(cycleExit);
  var cycleName=SLField(cycleFields,"新作业名","GZC_VISION");
  var cycleHost=SLField(cycleFields,"视觉工控机 IPv4","");
  var cyclePort=SLField(cycleFields,"视觉端口","50000");
  var cycleProject=AddVisionProjectPicker(cycleFields);
  var cycleTool=SLField(cycleFields,"预期视觉工具号","");
  var cycleCount=SLField(cycleFields,"预期路径点数（1–8，须小于 Vision 单包上限）","3");
  var cycleSpeed=SLField(cycleFields,"关节速度 %","10");
  var cycleExecute=new CheckBox{Content="执行本轮路径及分类分支"};cycleFields.Children.Add(cycleExecute);
  var conditions=new StackPanel();
  var waitKind=new ComboBox();waitKind.Items.Add("DI 反馈");waitKind.Items.Add("DO 回读");waitKind.SelectedIndex=0;
  conditions.Children.Add(waitKind);
  var waitPort=SLField(conditions,"拍照前等待端口（留空跳过）","");
  var waitValue=SLField(conditions,"等待值 0 / 1","1");
  var timeout=SLField(conditions,"超时秒数","5");
  var routes=SLField(conditions,"视觉标签 → 子作业，例如 1:JOB_A,2:JOB_B","");
  conditions.Children.Add(SLText("拍照前等待信号。视觉移动点标签有匹配时才走路径，走完后调用分类子作业。使用 I050–I076、I080、P071–P078，等待使用 B090。"));
  cycleFields.Children.Add(new Expander{Header="等待条件与视觉分类",Content=conditions});
  generateYaskawa=SLButton("生成到当前工作区",()=>{
   try{
    if(cycleCapture.SelectedItem==null||cycleExit.SelectedItem==null)throw new InvalidOperationException("请选择来源作业的拍照位和退出位。");
    send(new{action="program_online_generate_cycle",session=controlSession,task=loadedTask,module=loadedModule,revision=revision,
     settings=new{name=cycleName.Text.Trim(),host=cycleHost.Text.Trim(),port=Int32.Parse(cyclePort.Text),
      project=cycleProject().Number,tool=Int32.Parse(cycleTool.Text),count=Int32.Parse(cycleCount.Text),
      speed=Int32.Parse(cycleSpeed.Text),capture=cycleCapture.SelectedItem.ToString(),@exit=cycleExit.SelectedItem.ToString(),
      execute=cycleExecute.IsChecked==true,wait_kind=waitKind.SelectedIndex==1?"OT":"IN",
      wait_port=String.IsNullOrWhiteSpace(waitPort.Text)?0:Int32.Parse(waitPort.Text),wait_value=Int32.Parse(waitValue.Text),
      timeout=Int32.Parse(timeout.Text),routes=routes.Text}},"正在读取并核对来源作业位置…");
   }catch(Exception error){status.Text=error.GetBaseException().Message;}
  },true);
  cycleFields.Children.Add(generateYaskawa);panel.Children.Add(cyclePanel);
  var testFields=new StackPanel{Margin=new Thickness(0,5,0,8)};
  var testSpeed=SLField(testFields,"测试关节速度（1–5%）","1");
  var testActions=new WrapPanel();
  Action<int> sampleTest=slot=>{
   testSlot=slot;
   send(new{action="program_online_test_point",session=controlSession,task=Convert.ToString(task.SelectedItem),slot=slot},
    "正在读取实机 R1 脉冲…");
  };
  sampleA=SLButton("采样点 A",()=>sampleTest(1));
  sampleB=SLButton("采样点 B",()=>sampleTest(2));
  generateTest=SLButton("生成两点测试作业",()=>{
   if(!canDiscard())return;
   int speed;
   if(!Int32.TryParse(testSpeed.Text,out speed)||speed<1||speed>5){testStatus.Text="测试速度须为 1–5% 的整数。";return;}
   string name="GZC_TEST_"+DateTime.Now.ToString("yyMMdd_HHmmss")+".JBI";
   send(new{action="program_online_generate_test",session=controlSession,task=Convert.ToString(task.SelectedItem),module=name,speed=speed},
    "正在生成两个定点的 JBI 作业…");
  },true);
  if(inline!=null)standardTeachingTestAction=kind=>{
   if(kind=="teaching-test-open"){
    testPanel.IsExpanded=true;
    window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(()=>{
     if(testPanel.IsVisible)testPanel.BringIntoView(new Rect(0,0,1,1));
     else standardProgramDock.BringIntoView(new Rect(0,0,1,1));
    }));
    return;
   }
   if((kind=="teaching-test-point"&&!TeachingPosePolling)||controlAdapter!="yaskawa_hses"||!controlConnected||listedSession!=controlSession||pending){
    PostStandardTeaching(new{kind="teaching-test-result",message="请确认正在同步安川 GP12，并等待当前读取完成。"});
    return;
   }
   if(kind=="teaching-test-generate"){
    if(testPoints.Any(value=>value==null)){
     PostStandardTeaching(new{kind="teaching-test-result",message="先点两次「加入点」，分别采样实机 A、B。"});
     return;
    }
    inline.Visibility=Visibility.Visible;UpdateStandardProgramWorkspace();
    window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
     new Action(()=>standardProgramDock.BringIntoView(new Rect(0,0,1,1))));
    generateTest.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    return;
   }
   int slot=Array.IndexOf(testPoints,null)+1;
   testFromTeaching=true;sampleTest(slot);
   if(!pending){
    testFromTeaching=false;
    PostStandardTeaching(new{kind="teaching-test-result",message=status.Text});
   }
  };
  foreach(var button in new[]{sampleA,sampleB,generateTest})testActions.Children.Add(button);
  testFields.Children.Add(testActions);testFields.Children.Add(testStatus);
  testPanel.Content=testFields;panel.Children.Add(testPanel);
  InstallOnlineProgramNavigation(panel,editor,()=>save);
  panel.Children.Add(editor);
  var actions=new WrapPanel();
  preview=SLButton("查看改动",()=>send(new{action="program_online_preview",session=controlSession,
    task=loadedTask,module=loadedModule,revision=revision,draft=editor.Text},"正在核对在线版本与草稿…"));
  submit=SLButton("写回程序",()=>{
   if(newDraft){
    if(!canCreateOnline||readSession!=controlSession)return;
    if(MessageBox.Show("将新建 "+loadedTask+" / "+loadedModule+"。","确认新建机器人程序",
     MessageBoxButton.OKCancel,MessageBoxImage.Warning)!=MessageBoxResult.OK)return;
    send(new{action="program_online_create",session=controlSession,task=loadedTask,module=loadedModule,
     draft=editor.Text,confirmed=true},"正在新建并读回程序…");
    return;
   }
   if(reviewed!=editor.Text||readSession!=controlSession)return;
   if(MessageBox.Show("将把预览中的草稿写入 "+loadedTask+" / "+loadedModule+
    "。请确认设备已停止，并且现场允许修改。","确认写回机器人程序",
    MessageBoxButton.OKCancel,MessageBoxImage.Warning)!=MessageBoxResult.OK)return;
   send(new{action="program_online_apply",session=controlSession,task=loadedTask,module=loadedModule,
    revision=revision,draft=editor.Text,confirmed=true},"正在备份、写回并读取当前任务…");
  });
  actions.Children.Add(preview);actions.Children.Add(submit);
  deploy=SLButton("编译、传输并核验",()=>{
   if(!deploy.IsEnabled)return;
   var issue=ProgramUploadPreflight.Find(deployment,loadedTask,loadedModule,editor.Text);
   if(issue!=null){
    status.Text="上传前检查 · "+loadedModule+" · "+(issue.Line>0?"第 "+issue.Line+" 行 · ":"")+issue.Message;
    if(issue.Line>0&&issue.Line<=editor.LineCount){
     int row=issue.Line-1;
     editor.ScrollToLine(row);
     editor.Select(editor.GetCharacterIndexFromLineIndex(row),editor.GetLineLength(row));
    }
    PostStandardTeaching(new{kind="program-preflight",message=status.Text,line=issue.Line,text=editor.Text});
    return;
   }
   if((cycleRevision.Length>0||testDraft)&&MessageBox.Show(owner(),testDraft?
    "将上传并选中 "+loadedModule+"，之后可单步或运行一次。请先核对当前位置到 A、A 到 B 的路径。":
    "将新建并选中柜内作业 "+loadedModule+"。请确认控制柜已停止，所需 Mech-Mind 通信作业和后台模块已安装。",
    "确认上传并加载",MessageBoxButton.OKCancel,MessageBoxImage.Question)!=MessageBoxResult.OK)return;
   send(new{action="program_online_deploy",session=controlSession,task=loadedTask,module=loadedModule,
    revision=revision,draft=editor.Text,source_module=cycleSource,source_revision=cycleRevision,test_job=testDraft,confirmed=true},
    deployment=="job"?"正在校验 JBI、上传、选择主任务作业并读回…":"正在提交到控制柜进行 RAPID 编译与读回…");
  },true);
  actions.Children.Add(deploy);
  save=SLButton("另存本机",()=>{
   if(rokaeDraftPath.Length>0){
    string destination=PickFolder("选择 RL 草稿保存位置",Path.GetDirectoryName(rokaeDraftPath));
    if(destination==null)return;
    try{
     string copy=SaveRokaeProgramCopy(rokaeDraftPath,destination,editor.Text);
     savedDraft=editor.Text;rokaeDraftPath=copy;lastRlDraft=copy;loadedModule=Path.GetFileName(copy);
     status.Text="RL 草稿已保存 · "+copy;
    }catch(Exception error){status.Text=error.GetBaseException().Message;}
    return;
   }
   string extension=Path.GetExtension(loadedModule);
   if(extension.Length==0)extension=".mod";
   var picker=new Microsoft.Win32.SaveFileDialog{FileName=Path.GetFileNameWithoutExtension(loadedModule),
    DefaultExt=extension,AddExtension=true,Filter="机器人程序 (*"+extension+")|*"+extension+"|所有文件|*.*"};
   if(picker.ShowDialog(owner())!=true)return;
   try{
    var text=editor.Text;
    if(extension.Equals(".JBI",StringComparison.OrdinalIgnoreCase)&&text.Any(ch=>ch>127))
     throw new InvalidOperationException("JBI 草稿只支持 ASCII 字符。");
    File.WriteAllText(picker.FileName,text,new UTF8Encoding(false));
    savedDraft=text;
    status.Text="已另存 "+picker.FileName;
   }catch(Exception error){status.Text=error.GetBaseException().Message;}
  });
  actions.Children.Add(save);
  panel.Children.Add(actions);panel.Children.Add(diff);
  diff.TextChanged+=(s,e)=>{diff.Visibility=diff.Text.Length>0?Visibility.Visible:Visibility.Collapsed;};
  diff.Visibility=Visibility.Collapsed;
  module.SelectionChanged+=(s,e)=>{if(!updating)refresh();};
  task.SelectionChanged+=(s,e)=>{
   module.Items.Clear();
   if(!updating&&task.SelectedItem!=null)
    send(new{action="program_online_modules",session=controlSession,task=task.SelectedItem.ToString()},"正在读取已加载的模块…");
  };
  editor.TextChanged+=(s,e)=>{reviewed=null;diff.Clear();refresh();};
  var executionTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(850)};
  string lastExecutionSample="";
  string lastStopKey="";
  Action<string,string,Dictionary<string,object>> reportStop=(state,reason,snapshot)=>{
   if(inline==null)return;
   var pointer=Json.Value(snapshot,"progpointer") as Dictionary<string,object>;
   var actual=Json.Value(snapshot,"actual_pose") as Dictionary<string,object>;
   var stopped=Json.Value(snapshot,"stopped_pose") as Dictionary<string,object>;
   string moduleName=Json.Str(pointer,"module",loadedModule);
   int line=(int)Json.Num(pointer,"line",0);
   string location=pointer==null?"控制柜未返回指针":moduleName+" · 行 "+line+
    (pointer.ContainsKey("step")?" / 步 "+Json.Num(pointer,"step"):"");
   string key=controlSession+"|"+state+"|"+reason+"|"+location;
   if(lastStopKey==key)return;
   lastStopKey=key;
   int sourceLine=deployment=="compile"&&readSession==controlSession&&revision.Length>0&&
    editor.Text==original&&Json.Str(pointer,"module")==loadedModule&&line>0&&line<=editor.LineCount?line:0;
   var poseValues=Numbers(Json.Value(stopped,"values"));
   string pose=poseValues.Length>0?Json.Str(stopped,"label")+" · "+
    String.Join(" / ",poseValues.Select(value=>value.ToString("0.###"))):"";
   PostStandardTeaching(new{kind="program-stop",module=moduleName,revision,sourceLine,controllerLine=line,
    pointer=location,state,reason,pose,at=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
    joints=Json.Value(actual,"joints_deg"),model=Json.Str(actual,"model")});
  };
  executionTimer.Tick+=(s,e)=>{
   if(inline!=null&&!inline.IsVisible&&(!TeachingPosePolling||StandardTargetAdapter()==EstunProgramAdapter)){traceGap=true;return;}
   refresh();
   if(inline!=null&&TeachingPosePolling&&(controlAdapter=="ur_dashboard"||controlAdapter=="denso_bcap")){
    if(controlConnected&&!pending&&!controlBusy)
     ControlSend(new{action="program_online_pose",session=controlSession});
    return;
   }
   if(rokae())return;
   if(!controlConnected&&lastExecutionSample.Length>0){
    executionStatus.Text="连接已断开 · 最后读回 "+lastExecutionSample;
    if(!traceGap&&inline!=null)StandardTeachingActual(readSession+"|"+loadedTask+"|"+loadedModule,null,true);
    traceGap=true;
   }
   string observedTask=inline!=null&&revision.Length==0?Convert.ToString(task.SelectedItem):loadedTask;
   if(pending||controlBusy||!controlConnected||listedSession!=controlSession||observedTask.Length==0||
      (inline==null&&(readSession!=controlSession||revision.Length==0))||executionPanel.Visibility!=Visibility.Visible)return;
   try{
    ControlSend(new{action="program_online_execution",session=controlSession,task=observedTask,stream=inline!=null,sync_joints=inline!=null&&TeachingPosePolling,sync_tool=TeachingPosePolling?standardTeachingTool:null});
   }catch(Exception error){executionStatus.Text=error.Message;}
  };
  onlineProgramEvent=data=>{
   if(Json.Str(data,"action")=="program_online_rl"){
    pending=false;acceptRl(data);status.Text="";refresh();return;
   }
   string action=Json.Str(data,"action");
   if(action=="program_online_pose"){
    var sample=Json.Value(data,"program") as Dictionary<string,object>;
    StandardTeachingActual(controlSession,sample,sample==null);
    if(sample==null)PostStandardTeaching(new{kind="teaching-pose-status",active=true,message=Json.Str(data,"message")});
    return;
   }
   if(action=="program_online_execution"||action=="program_online_execute"){
    if(action=="program_online_execute")pending=false;
    execution=Json.Value(data,"program") as Dictionary<string,object>;
    if(Json.Str(data,"event")=="error"){
     traceGap=true;
     if(inline!=null)StandardTeachingActual(readSession+"|"+loadedTask+"|"+loadedModule,null,true);
     executionStatus.Text=Json.Str(data,"message");
     if(action=="program_online_execute"||lastExecutionSample.Length>0)
      reportStop(action=="program_online_execute"?"执行未确认":"状态读回中断",executionStatus.Text,null);
     if(action=="program_online_execute")status.Text=executionStatus.Text;
    }else{
     lastExecutionTime=DateTime.UtcNow;
     var pointer=Json.Value(execution,"progpointer") as Dictionary<string,object>;
     var motion=Json.Value(execution,"motionpointer") as Dictionary<string,object>;
     string state=Json.Str(execution,"execution");
     if(inline!=null){
      StandardTeachingActual(readSession+"|"+loadedTask+"|"+loadedModule,execution,traceGap);
      traceGap=Json.Value(execution,"actual_pose")==null;
     }
     string position=pointer==null?"控制器未返回指针":Json.Str(pointer,"module")+" · 行 "+Json.Num(pointer,"line");
     string mode=Json.Str(execution,"cycle");
     string cycle=deployment!="job"?"":mode=="once"?" · 1 CYCLE":mode=="step"?" · 1-STEP":" · 请选择控制柜 1 CYCLE 或 1-STEP";
     executionStatus.Text=(state=="running"?"运行中":state=="stopped"?"已停止":state)+" · "+position+cycle;
     if(Json.Bool(execution,"hold"))executionStatus.Text+=Json.Bool(execution,"hold_release_ready")?
      " · PC 保持中，可点「解除 PC 保持」":" · PC 保持中，解除前控制柜须远程、停止、伺服关闭且无其他保持或报警";
     if(motion!=null)executionStatus.Text+=" · 运动指针 "+Json.Str(motion,"module")+" / "+Json.Num(motion,"line");
     var currentLine=motion??pointer;
     if(deployment=="compile"&&state=="running"&&editor.Text==original&&Json.Str(currentLine,"module")==loadedModule){
      int index=(int)Json.Num(currentLine,"line")-1;
      if(index>=0&&index<editor.LineCount){
       editor.ScrollToLine(index);
       editor.Select(editor.GetCharacterIndexFromLineIndex(index),editor.GetLineLength(index));
      }
     }
     var stoppedPose=Json.Value(execution,"stopped_pose") as Dictionary<string,object>;
     string poseText=stoppedPose==null?"":Json.Str(stoppedPose,"label")+" · "+
      String.Join(" / ",Numbers(Json.Value(stoppedPose,"values")).Select(value=>value.ToString("0.###")));
     if(poseText.Length>0)executionStatus.Text+="\n"+poseText;
     lastExecutionSample=DateTime.Now.ToString("HH:mm:ss")+" · "+position+
      (poseText.Length>0?"\n"+poseText:"");
     if(Json.Bool(execution,"alarm")&&state=="stopped"&&alarmSnapshot.Tag==null){
      alarmSnapshot.Text="报警停位采样 · "+DateTime.Now.ToString("HH:mm:ss")+" · "+position+
       (poseText.Length>0?"\n"+poseText:"");
      alarmSnapshot.Tag=true;
     }
     if(Json.Bool(execution,"alarm")&&state=="stopped"){
      string code=Json.Str(execution,"alarm_code");
      reportStop("报警停位",code.Length>0?"报警码 "+code:"控制器返回报警状态",execution);
     }else if(Json.Bool(execution,"hold")&&state=="stopped")
      reportStop("保持暂停","控制器返回保持状态",execution);
     else lastStopKey="";
     if(!Json.Bool(execution,"alarm"))alarmSnapshot.Tag=null;
     if(action=="program_online_execute")status.Text=Json.Str(execution,"requested")=="release_hold"?
      "已读回确认 PC 保持解除。":"控制器已应答。请核对下方实际执行状态。";
    }
    refresh();return;
   }
   if(action=="program_online_test_point"||action=="program_online_generate_test"){
    pending=false;
    if(Json.Str(data,"event")=="error"){
     testStatus.Text=Json.Str(data,"message");
     if(testFromTeaching)PostStandardTeaching(new{kind="teaching-test-result",message=testStatus.Text});
     testFromTeaching=false;refresh();return;
    }
    var sample=Json.Value(data,"program") as Dictionary<string,object>;
    if(action=="program_online_test_point"){
     if(testSlot>0){
      testPoints[testSlot-1]="工具 "+Json.Num(sample,"tool")+" · "+String.Join(" / ",Numbers(Json.Value(sample,"values")));
      testStatus.Text="A · "+(testPoints[0]??"待采样")+"\nB · "+(testPoints[1]??"待采样");
     }
     if(testFromTeaching)PostStandardTeaching(new{kind="teaching-test-result",joints=Json.Value(sample,"joints_deg"),
      slot=testSlot,message=testSlot==1?"已加入实机 A。到第二个位置停稳后，再点一次「加入点」。":
      testSlot==2?"已加入实机 B，可以生成两点实机作业。":"已加入新的实机仿真定点。"});
     testFromTeaching=false;
    }else{
     loadedTask=Json.Str(sample,"task");loadedModule=Json.Str(sample,"module");readSession=controlSession;
     cycleSource=cycleRevision=revision="";newDraft=testDraft=true;
     savedDraft=original="";editor.IsReadOnly=true;editor.Text=Json.Str(sample,"text");
     status.Text=loadedModule+" · 已生成，等待上传、加载并核验。";
    }
    refresh();return;
   }
   if(action=="program_online_teach"||action=="program_online_visual"||action=="program_online_model_teach"){
    pending=false;
    if(Json.Str(data,"event")=="error"){
     pointStatus.Text=Json.Str(data,"message");
     if(action=="program_online_model_teach")PostStandardTeaching(new{kind="draft-result",message=pointStatus.Text});
     refresh();return;
    }
    var sample=Json.Value(data,"program") as Dictionary<string,object>;
    if(action=="program_online_visual"){
     visualSample=sample;
     pointStatus.Text="本轮 · "+Json.Str(sample,"vision_service")+" · 视觉路径点 "+Json.Num(sample,"visual_index")+" / "+
      Json.Num(sample,"count")+" · 标签 "+Json.Num(sample,"label")+" · 工具 "+Json.Num(sample,"tool")+
      "\nJ1–J6 (°) · "+String.Join(" / ",Numbers(Json.Value(sample,"values")).Select(value=>value.ToString("0.###")))+
      "\n核对工具后更新所选定点。";
    }else{
     try{
      editor.Text=ProgramPointDraft.Update(editor.Text,pendingPoint,Json.Str(sample,"kind"),
       Numbers(Json.Value(sample,"values")),(int)Json.Num(sample,"tool"));
      pointStatus.Text=pendingPoint+" 已更新到当前草稿，等候编译核验。";
     }catch(Exception error){pointStatus.Text=error.GetBaseException().Message;}
    }
    if(action=="program_online_model_teach"||action=="program_online_teach"){
     PostStandardTeaching(new{kind="draft-result",message=pointStatus.Text});
     PublishRequestedTeachingProgram();
    }
    status.Text=loadedTask+" / "+loadedModule;refresh();return;
   }
   pending=false;
   if(Json.Str(data,"event")=="error"){
    reviewed=null;status.Text=Json.Str(data,"message");refresh();return;
   }
   var result=Json.Value(data,"program") as Dictionary<string,object>;
   if(action=="program_online_tasks"&&rokae()){
    listedSession=controlSession;
    deployment="";
    string current=Json.Str(result,"active_project");
    var projects=((IEnumerable)Json.Value(result,"tasks")).Cast<object>().Select(Convert.ToString).ToArray();
    active.Text=(current.Length>0?"当前 RL 工程 · "+current:"当前没有加载 RL 工程")+
      (projects.Length>0?"\n柜内工程 · "+String.Join("、",projects):"");
    if(rokaeDraftPath.Length==0)status.Text="工程列表已读取 · 打开 RobotAssist 导出的 .mod 或 .zip 开始编辑";
    refresh();
    return;
   }
   if(action=="program_online_generate_cycle"){
    testDraft=false;
    cycleSource=Json.Str(result,"source_module");cycleRevision=Json.Str(result,"source_revision");
    loadedModule=Json.Str(result,"module");revision="";newDraft=true;
    original=savedDraft="";editor.IsReadOnly=false;editor.Text=Json.Str(result,"text");
    status.Text=loadedModule+" · 已生成新作业草稿，下一步上传、加载并核验。";
    refresh();return;
   }
   if(action=="program_online_tasks"||Json.Str(result,"active").Length>0){
    string item=Json.Str(result,"active");
    active.Text=Json.Str(result,"edit_target")+(item.Length>0?"\n控制器当前程序 · "+item:"");
   }
   if(action=="program_online_tasks"){
    testDraft=false;
    cycleSource=cycleRevision="";cycleCapture.Items.Clear();cycleExit.Items.Clear();
    listedSession=controlSession;
    visualSample=null;pointTarget.Items.Clear();pointTarget.Text="";
    canCreateOnline=Json.Bool(result,"can_create");
    deployment=Json.Str(result,"deployment");
    activeModule=Json.Str(result,"active_module");
    status.Text=Json.Str(result,"identity")+" · 请选择任务";
    updating=true;
    rokaeDraftPath="";
    task.Items.Clear();module.Items.Clear();editor.Clear();editor.IsReadOnly=true;newDraft=false;original=savedDraft=revision="";
    foreach(object item in (IEnumerable)Json.Value(result,"tasks"))task.Items.Add(item);
    updating=false;
    if(task.Items.Count==1)task.SelectedIndex=0;
   }else if(action=="program_online_modules"){
    foreach(var entry in Json.Rows(Json.Value(result,"modules")))module.Items.Add(Json.Str(entry,"name"));
    status.Text=Json.Str(result,"task")+" · 请选择程序并读取正文";
    var current=module.Items.OfType<string>().FirstOrDefault(name=>name.Equals(activeModule,StringComparison.OrdinalIgnoreCase));
    if(current!=null||module.Items.Count==1){
     module.SelectedItem=current??module.Items[0];
     refresh();
     read.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
   }else if(action=="program_online_preview"){
    reviewed=editor.Text;diff.Text=Json.Str(result,"diff");
    status.Text=loadedTask+" / "+loadedModule+" · 请核对修改";
   }else{
    testDraft=false;
    cycleSource=cycleRevision="";
    visualSample=null;
    execution=null;
    newDraft=false;original=savedDraft=Json.Str(result,"text");revision=Json.Str(result,"revision");readSession=controlSession;
    loadedTask=Json.Str(result,"task");loadedModule=Json.Str(result,"module");
    if((action=="program_online_create"||action=="program_online_deploy")&&Convert.ToString(task.SelectedItem)==loadedTask){
     if(!module.Items.Contains(loadedModule))module.Items.Add(loadedModule);
     module.SelectedItem=loadedModule;
    }
    editor.Text=original;editor.IsReadOnly=!Json.Bool(result,"editable");
    string pattern=deployment=="compile"?@"(?im)^[ \t]*(?:LOCAL[ \t]+|TASK[ \t]+)?(?:CONST|VAR|PERS)[ \t]+jointtarget[ \t]+([A-Z][A-Z0-9_]*)[ \t]*:=" : @"(?m)^(C\d{5})[ \t]*=";
    string previousPoint=pointTarget.Text;
    pointTarget.Items.Clear();
    if(deployment.Length>0)foreach(Match item in Regex.Matches(original,pattern)){
     string name=item.Groups[1].Value;
     if(!pointTarget.Items.Contains(name))pointTarget.Items.Add(name);
    }
    if(pointTarget.Items.Contains(previousPoint))pointTarget.SelectedItem=previousPoint;
    else if(pointTarget.Items.Count==1)pointTarget.SelectedIndex=0;
    cycleCapture.Items.Clear();cycleExit.Items.Clear();
    if(deployment=="job")foreach(var point in pointTarget.Items){cycleCapture.Items.Add(point);cycleExit.Items.Add(point);}
    string verification=Json.Bool(result,"compiled")?" · RAPID 编译通过，加载的正文读回一致":
      Json.Bool(result,"interpreted_job")?" · 上传版本读回一致，已确认选为主任务作业":
      Json.Bool(result,"loaded_verified")?" · 当前任务正文回读一致":
      Json.Bool(result,"file_verified")?" · 控制器文件回读一致":" · 已读取控制器正文";
    status.Text=loadedTask+" / "+loadedModule+verification;
    if(Json.Str(result,"backup").Length>0)status.Text+="\n备份 "+Json.Str(result,"backup");
    if(Json.Str(result,"warning").Length>0)status.Text+="\n"+Json.Str(result,"warning");
   }
   refresh();
   PublishRequestedTeachingProgram();
  };
  if(inline!=null){
   Func<bool> teachingSourceAvailable=()=>deployment=="job"&&controlConnected&&readSession==controlSession&&revision.Length>0&&!newDraft;
   standardTeachingReadProgram=()=>teachingSourceAvailable()?TeachingProgramPayload(loadedModule,revision,editor.Text,!editor.IsReadOnly):null;
   standardTeachingProgramAction=(kind,data)=>{
    if(!teachingSourceAvailable()||Json.Str(data,"revision")!=revision)throw new InvalidOperationException("控制柜作业已变化，请重新读取正文。");
    if(pending)throw new InvalidOperationException("请等待当前控制柜操作完成。");
    string body=Json.Str(data,"text");
    bool sameBody=body.Replace("\r\n","\n")==editor.Text.Replace("\r\n","\n");
    Func<string,string> jobName=value=>Regex.Match(value,@"(?im)^//NAME[ \t]+([^\r\n]+)").Groups[1].Value.Trim();
    if(kind=="program-draft"){
     if(editor.IsReadOnly||body.Length>1024*1024||jobName(body).Length==0||jobName(body)!=jobName(original))
      throw new InvalidOperationException("草稿必须是当前同名安川作业。");
     editor.Text=body;status.Text="程序窗草稿已同步 · 可上传、加载并核验";refresh();
     PostStandardTeaching(new{kind="desktop-message",message=status.Text});return;
    }
    if(kind=="program-model-point"||kind=="program-live-point"){
     string point=Json.Str(data,"target");
     if(editor.IsReadOnly||!pointTarget.Items.Contains(point))throw new InvalidOperationException("请选择当前作业中已有的固定点。");
     if(!sameBody)throw new InvalidOperationException("先同步程序窗草稿，再更新固定点。");
     pointTarget.SelectedItem=point;refresh();
     if(kind=="program-model-point"){
      var joints=Numbers(Json.Value(data,"joints"));
      if(joints.Length!=6||joints.Any(value=>Double.IsNaN(value)||Double.IsInfinity(value)))throw new InvalidOperationException("需要六个有效的关节角。");
      standardTeachingWriteDraft(joints);standardTeachingReadPending=pending;
     }else{
      if(!capturePoint.IsEnabled)throw new InvalidOperationException("控制器需处于可读取位姿的停止状态。");
      standardTeachingReadPending=true;capturePoint.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
     }
     return;
    }
    if(kind!="program-stop"&&!sameBody)throw new InvalidOperationException("程序窗正文与当前控制柜草稿不同，请先同步并核验。");
    Button actionButton=kind=="program-deploy"?deploy:kind=="program-arm"?executionArm:kind=="program-run"?executeOnce:
     kind=="program-step"?executeStep:kind=="program-stop"?executeStop:null;
    if(actionButton==null||!actionButton.IsEnabled)throw new InvalidOperationException("控制柜当前状态还不能执行这项操作。");
    actionButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   };
   inline.Content=SLCard(panel);inline.Visibility=show?Visibility.Visible:Visibility.Collapsed;
   UpdateStandardProgramWorkspace();
   refreshInlineProgram=makeVisible=>{
    if(makeVisible){inline.Visibility=Visibility.Visible;UpdateStandardProgramWorkspace();}
    refresh();
    if(!pending&&controlConnected&&(rokae()||!makeVisible?listedSession:readSession)!=controlSession)
     list.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   };
  }else{
   onlineProgramWindow=SceneDialog("机器人程序管理",panel);
   onlineProgramWindow.Width=940;onlineProgramWindow.Height=690;
   onlineProgramWindow.Closing+=(s,e)=>{if(pending||!canDiscard())e.Cancel=true;};
   onlineProgramWindow.Closed+=(s,e)=>{executionTimer.Stop();onlineProgramEvent=null;onlineProgramWindow=null;};
   onlineProgramWindow.Show();
  }
  if(rokae()&&!controlConnected)status.Text="打开 RobotAssist 导出的 .mod 或 .zip 开始编辑。";
  refresh();
  executionTimer.Start();
  if(controlConnected)list.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
 }

 string PromptOnlineProgramName(){
  var panel=new StackPanel();
  var name=SLField(panel,"程序名","");
  var status=SLText("");
  panel.Children.Add(status);
  var dialog=SceneDialog("新建机器人程序",panel);
  dialog.Owner=onlineProgramWindow??window;
  dialog.Width=480;dialog.Height=260;
  string result=null;
  panel.Children.Add(SLButton("创建草稿",()=>{
   string value=name.Text.Trim();
   if(!Regex.IsMatch(value,@"\A[A-Za-z][A-Za-z0-9_]{0,31}\z")){
    status.Text="请使用以英文字母开头的名称，最多 32 个字母、数字或下划线。";
    return;
   }
   result=controlAdapter=="abb_rws"?value:controlAdapter=="yaskawa_hses"?value.ToUpperInvariant()+".JBI":
    controlAdapter=="ur_dashboard"?value+".script":value+".pcs";
   dialog.DialogResult=true;
  },true));
  return dialog.ShowDialog()==true?result:null;
 }
}
}
