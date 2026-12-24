using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace MechMindExportTool {
public partial class Tool {
 const string StandardTeachingUri="https://gzc-teaching.local/index.html";
 const string StandardProgramUri="https://gzc-teaching.local/program.html?desktopWindow=1";
 const string FanucProgramUri="https://gzc-teaching.local/fanuc/index.html";
 Grid programSurface,rlEditorHost;
 Action<Dictionary<string,object>> rlMessage;
 bool pendingProgramOpen;
 void SwitchProgramEditor(){
  var view=standardProgramView;
  if(view==null||view.CoreWebView2==null)return;
  bool fanuc=StandardTargetAdapter()==FanucOfflineTarget;
  string targetUri=fanuc?FanucProgramUri:StandardProgramUri;
  if(view.CoreWebView2.Source!=targetUri){view.CoreWebView2.Navigate(targetUri);return;}
  bool rl=StandardTargetAdapter()=="rokae_xcore";
  if(rl&&rlWorkspaceView==null){
   CreateRobotTeaching(true);
   programSurface.Children.Insert(0,rlWorkspaceView);
  }
  if(!rl&&boardActive)SetBoard(false);
  var dest=rl&&!boardActive?rlEditorHost:programSurface;
  if(view.Parent!=dest){
   ((Panel)view.Parent).Children.Remove(view);
   dest.Children.Add(view);
  }
  if(rlWorkspaceView!=null)rlWorkspaceView.Visibility=rl?Visibility.Visible:Visibility.Collapsed;
  if(fanuc)return;
  view.CoreWebView2.PostWebMessageAsJson(Json.Write(new{kind="rl-mode",enabled=rl,language=StandardTargetAdapter()==EstunProgramAdapter?"estun":StandardTargetAdapter()=="yaskawa_hses"?"yask":""}));
  if(rl)rlMessage(new Dictionary<string,object>{{"op","refresh"}});
 }
 Window standardProgramWindow;
 WebView2CompositionControl standardProgramView;
 WebView2CompositionControl standardTeachingView;
 CoreWebView2Environment standardTeachingEnvironment;
 GzcDebugWorkspace pendingProgramWorkspace;
 Point? pendingProgramPosition;
 Border standardTeachingHost;
 object standardTeachingSample,standardTeachingProgramState;
 bool standardTeachingReady,standardTeachingLoading,standardTeachingTcpRequested;
 bool standardTeachingClosed;
 string standardTeachingTcpModelHash="",pendingTeachingExample="";
 string standardTeachingDraftTarget="";
 Action<double[]> standardTeachingWriteDraft;
 Action<string> standardTeachingTestAction;
 Func<object> standardTeachingReadProgram;
 Action<string,Dictionary<string,object>> standardTeachingProgramAction;
 bool standardTeachingReadPending,standardTeachingPoseRequested;
 int? standardTeachingTool;
 bool TeachingPosePolling{get{return standardTeachingPoseRequested&&standardTeachingHost!=null&&standardTeachingHost.IsVisible;}}

 Border BuildStandardTeachingView(){
  standardTeachingHost=new Border{Height=745,Margin=new Thickness(0,8,0,12)};
  window.SizeChanged+=(s,e)=>{if(!WorkspaceHasPane("teaching_scene"))standardTeachingHost.Height=Math.Max(440,e.NewSize.Height-225);};
  standardTeachingHost.Child=SLText("正在加载程序示教…");
  standardTeachingHost.IsVisibleChanged+=(s,e)=>{
   if(standardTeachingHost.IsVisible&&standardTeachingView==null)LoadStandardTeachingView();
  };
  RegisterWorkspacePane("teaching_scene","机器人三维姿态 / 示教",()=>standardTeachingHost);
  RegisterWorkspacePane("teaching_program","机器人程序",()=>programSurface,moved:inWorkspace=>{
   if(standardProgramWindow==null||!window.IsVisible||standardTeachingClosed)return;
   if(inWorkspace)standardProgramWindow.Hide();else standardProgramWindow.Show();
   PostStandardTeaching(new{kind="program-window-visibility",visible=true});
  });
  workspaceSources["teaching_program"].OpenWhenNeeded=RequestDebugProgram;
  return standardTeachingHost;
 }

 async void LoadStandardTeachingView(){
  if(standardTeachingClosed||standardTeachingLoading||standardTeachingView!=null)return;
  standardTeachingLoading=true;
  string folder=Path.Combine(home,"界面","程序示教");
  string profile=Path.Combine(settingsFolder,"TeachingWebView");
  string stage="检查安装文件",runtime="";
  standardTeachingHost.Child=SLText("正在加载程序示教…");
  try{
   foreach(string file in new[]{"index.html","program.html","records.js","panel-sizes.js"})
    if(!File.Exists(Path.Combine(folder,file)))throw new FileNotFoundException("缺少程序示教文件："+file,Path.Combine(folder,file));
   stage="检测 WebView2 运行时";
   runtime=CoreWebView2Environment.GetAvailableBrowserVersionString();
   if(String.IsNullOrWhiteSpace(runtime))throw new FileNotFoundException("未找到 Microsoft Edge WebView2 Runtime。");
   stage="创建 WebView2 环境";
   Directory.CreateDirectory(profile);
   var env=await CoreWebView2Environment.CreateAsync(null,profile);
   if(standardTeachingClosed)return;
   standardTeachingEnvironment=env;
   stage="初始化 WebView2 窗口";
   var view=new WebView2CompositionControl{DefaultBackgroundColor=System.Drawing.Color.FromArgb(13,20,32)};
   standardTeachingView=view;
   standardTeachingHost.Child=view;

   await view.EnsureCoreWebView2Async(env);
   if(standardTeachingClosed)return;
   var core=view.CoreWebView2;
   core.Settings.AreDevToolsEnabled=false;
   core.Settings.AreDefaultContextMenusEnabled=false;
   core.Settings.AreHostObjectsAllowed=false;
   core.Settings.IsZoomControlEnabled=false;
   core.NavigationStarting+=(s,e)=>{if(e.Uri!=StandardTeachingUri)e.Cancel=true;};
   core.NewWindowRequested+=(s,e)=>e.Handled=true;
   core.SetVirtualHostNameToFolderMapping("gzc-teaching.local",folder,CoreWebView2HostResourceAccessKind.Deny);
   core.WebMessageReceived+=(s,e)=>{
    if(e.Source!=StandardTeachingUri)return;
    string request="";
    try{
     var data=Json.Read(e.WebMessageAsJson);request=Json.Str(data,"kind");
     if(Json.Str(data,"kind")=="ready"){
      standardTeachingReady=true;
      PostTeachingAppearance();
      if(pendingTeachingExample.Length>0){OpenTeachingExample(pendingTeachingExample);pendingTeachingExample="";}
      PostStandardTeaching(new{kind="controller-connection",connected=controlConnected,rokae=StandardTargetAdapter()=="rokae_xcore",rlStatus=rlRuntimeText});
      if(standardTeachingSample!=null)core.PostWebMessageAsJson(Json.Write(standardTeachingSample));
      if(standardTeachingProgramState!=null)PostStandardTeaching(standardTeachingProgramState);
      PostStandardTeaching(new{kind="draft-target",target=standardTeachingDraftTarget});
      if(pendingProgramWorkspace!=null||pendingProgramOpen){
       pendingProgramOpen=false;ShowStandardProgramWindow(env,folder);
      }
     }else if(request=="gzc-cloud-viz-current-points"||request=="gzc-cloud-viz-points"||
              request=="gzc-cloud-viz-read"||request=="gzc-cloud-viz-sync"){
      view.Dispatcher.BeginInvoke(new Action(async()=>await TeachingCloudViz(request,data)));
     }else if(request=="teaching-pose-stop"){
      standardTeachingPoseRequested=false;
     }else if(request=="teaching-pose-tool"){
      int tool;
      standardTeachingTool=Int32.TryParse(Json.Str(data,"tool"),out tool)&&tool>=0&&tool<=63?(int?)tool:null;
     }else if(request=="teaching-pose-sync"){
      string adapter=StandardTargetAdapter();
      string notice;
      standardTeachingPoseRequested=false;
      if(adapter==EstunProgramAdapter){
       standardTeachingPoseRequested=true;
       if(standardEstunHost.Content==null)OpenStandardProgramOrConnection();
       notice="等待埃斯顿 RCS2 回读。首次使用请在程序工作区连接控制器并读取。";
      }else if(adapter=="rokae_xcore"){
       ShowOfflineRobotTeaching();
       notice="在机器人程序中选择同步机器人。";
      }else if(!controlConnected)notice="请先在标准接口点「连接控制器」。";
      else if(adapter!=controlAdapter)notice="所选控制器类型与实际连接不同，请确认连接后再同步。";
      else if(adapter=="yaskawa_hses"||adapter=="abb_rws"||adapter=="ur_dashboard"||adapter=="denso_bcap"){
       if(onlineProgramWindow!=null)notice="请先关闭独立的机器人程序管理窗口，再同步位姿。";
       else{
        standardTeachingPoseRequested=true;
        ShowOnlineRobotProgram(standardOnlineHost,false);
        notice="正在读取控制器实时位姿。";
       }
      }else notice="当前控制器连接暂未提供示教页的实时 TCP 回读。";
      PostStandardTeaching(new{kind="teaching-pose-status",active=standardTeachingPoseRequested,message=notice});
     }else if(request=="show-live-workspace"){
      OpenStandardProgramOrConnection();
      if(standardProgramDock.Visibility==Visibility.Visible){
       var openTest=standardTeachingTestAction;
       if(StandardTargetAdapter()=="yaskawa_hses"&&openTest!=null)openTest("teaching-test-open");
       else window.Dispatcher.BeginInvoke(new Action(()=>standardProgramDock.BringIntoView(new Rect(0,0,1,1))));
      }
     }else if(request=="read-viz-model"){
      if(!System.Diagnostics.Process.GetProcessesByName("mmind_viz").Any(process=>process.Id!=robotClonePid)){
       PostStandardTeaching(new{kind="viz-model-status",message="未发现打开的 Viz。请在 Viz 打开工程，或从旁边导入本地模型。"});
      }else{
       SetupJump("NavRobotPose");
       liveRobotFollow.IsChecked=true;
       if(liveConnected&&!livePointsOnly)LiveUpdateViews();
       else LiveConnect(false);
      }
     }else if(request=="show-offline-model"){
      ShowOfflineRobotTeaching();
     }else if(request=="show-program-window"){
      ShowStandardProgramWindow(env,folder);
     }else if(request=="workspace-teaching"){
      OpenDebugWorkspace().Add("teaching_scene");
     }else if(request=="program-window-stage"){
      var payload=Json.Value(data,"data") as Dictionary<string,object>;
      if(standardProgramView!=null&&standardProgramView.CoreWebView2!=null&&Json.Str(payload,"stage")=="gzc-program")
       standardProgramView.CoreWebView2.PostWebMessageAsJson(Json.Write(payload));
     }else if(request=="tcp-surface-start"){
      string modelHash=Json.Str(data,"model_hash");
      window.Dispatcher.BeginInvoke(new Action(()=>{
       try{
        standardTeachingTcpRequested=true;
        standardTeachingTcpModelHash=modelHash;
        SetupJump("NavSceneLocator");
        if(SceneTcpPendingReason()==null&&sceneCad!=null){
         sceneTcpPick.IsChecked=true;
         SceneBeginTcpPick();
        }else SceneTcpPreparation();
       }catch(Exception error){
        standardTeachingTcpRequested=false;
        standardTeachingTcpModelHash="";
        PostStandardTeaching(new{kind="tcp-surface-error",message=error.GetBaseException().Message});
       }
      }));
     }else if(Json.Str(data,"kind")=="program-read"){
      if(!controlConnected&&StandardTargetAdapter()!=EstunProgramAdapter)throw new InvalidOperationException("请先在标准接口页面连接控制器。");
      if(StandardTargetAdapter()==EstunProgramAdapter){OpenStandardProgramOrConnection();throw new InvalidOperationException("埃斯顿在 RCS2 工作区读取程序名和行号。");}
      if(controlConnected&&StandardTargetAdapter()!="yaskawa_hses"){OpenStandardProgramOrConnection();throw new InvalidOperationException("此控制器的在线正文请在原生程序工作区操作。");}
      var source=standardTeachingReadProgram==null?null:standardTeachingReadProgram();
      if(source==null){standardTeachingReadPending=true;OpenStandardProgramOrConnection();}
      else PostStandardTeaching(source);
      if(standardTeachingProgramState!=null)PostStandardTeaching(standardTeachingProgramState);
     }else if(Json.Str(data,"kind")=="simulation-tracks-read"){
      PostStandardTeaching(ReadSimulationTracks());
     }else if(Json.Str(data,"kind")=="simulation-tracks-write"){
      WriteSimulationTracks(data);
     }else if(Json.Str(data,"kind").StartsWith("program-",StringComparison.Ordinal)){
      if(standardTeachingProgramAction==null)throw new InvalidOperationException("请先从控制柜读取程序。");
      standardTeachingProgramAction(Json.Str(data,"kind"),data);
     }else if((request=="teaching-test-point"||request=="teaching-test-generate")&&standardTeachingTestAction!=null){
      standardTeachingTestAction(request);
     }else if(Json.Str(data,"kind")=="draft-point"&&standardTeachingWriteDraft!=null){
      standardTeachingWriteDraft(Numbers(Json.Value(data,"joints")));
     }
    }catch(Exception error){PostStandardTeaching(new{kind=request=="draft-point"?"draft-result":request=="teaching-pose-sync"?"teaching-pose-status":"desktop-message",message=error.GetBaseException().Message});}
   };
   stage="打开程序示教页面";
   core.NavigationCompleted+=(s,e)=>{
    if(e.IsSuccess||e.WebErrorStatus==CoreWebView2WebErrorStatus.OperationCanceled)return;
    string error="页面载入失败："+e.WebErrorStatus;
    window.Dispatcher.BeginInvoke(new Action(()=>{
     if(standardTeachingView==view)ShowStandardTeachingLoadFailure("打开程序示教页面",runtime,profile,new IOException(error));
    }));
   };
   core.Navigate(StandardTeachingUri);
  }catch(Exception error){
   if(!standardTeachingClosed)ShowStandardTeachingLoadFailure(stage,runtime,profile,error);
  }finally{standardTeachingLoading=false;}
 }

 void ShowStandardTeachingLoadFailure(string stage,string runtime,string profile,Exception error){
  if(standardTeachingView!=null)standardTeachingView.Dispose();
  standardTeachingView=null;standardTeachingReady=false;
  var cause=error.GetBaseException();
  bool missingRuntime=cause is WebView2RuntimeNotFoundException||
   (stage=="检测 WebView2 运行时"&&cause.HResult==unchecked((int)0x80070002));
  bool runtimeLaunchFailed=runtime.Length>0&&(stage=="创建 WebView2 环境"||stage=="初始化 WebView2 窗口");
  string message=missingRuntime?"此电脑找不到 WebView2 运行时。安装或修复后，点击「重新载入」。":
   stage=="检查安装文件"?cause.Message+"。请完整解压新版文件夹。":
   runtimeLaunchFailed?"已检测到 WebView2，启动环境失败。请查看诊断中的出错阶段和配置目录。":
   "程序示教载入失败。请查看诊断后重新载入。";
  var panel=new StackPanel{Margin=new Thickness(12)};
  panel.Children.Add(SLText("程序示教未载入",true));
  panel.Children.Add(SLText(message));
  var actions=new WrapPanel{Margin=new Thickness(0,7,0,7)};
  actions.Children.Add(SLButton("重新载入",LoadStandardTeachingView,true));
  if(missingRuntime||runtimeLaunchFailed)actions.Children.Add(SLButton("复制 Microsoft 下载链接",()=>Clipboard.SetText("https://developer.microsoft.com/microsoft-edge/webview2/#download-section")));
  panel.Children.Add(actions);
  var detail=SLText(stage+" · HRESULT 0x"+cause.HResult.ToString("X8")+"\n"+
   (runtime.Length>0?"运行时版本："+runtime+"\n":"")+"配置目录："+profile+"\n"+cause.Message);
  panel.Children.Add(new Expander{Header="查看诊断",Content=detail});
  standardTeachingHost.Child=panel;
 }

 async void ShowStandardProgramWindow(CoreWebView2Environment environment,string folder){
  if(WorkspaceHasPane("teaching_program")){OpenDebugWorkspace().Add("teaching_program");return;}
  if(standardProgramWindow!=null){
   standardProgramWindow.Show();
   if(standardProgramWindow.WindowState==WindowState.Minimized)standardProgramWindow.WindowState=WindowState.Normal;
   standardProgramWindow.Activate();
   PostStandardTeaching(new{kind="program-window-visibility",visible=true});
   AttachPendingDebugProgram();
   return;
  }

  var view=new WebView2CompositionControl{DefaultBackgroundColor=System.Drawing.Color.FromArgb(16,27,44)};
  var programShell=new DockPanel();
  var grip=SLButton("加入调试工作区",()=>OpenDebugWorkspace().Add("teaching_program"));
  DockPanel.SetDock(grip,Dock.Top);programShell.Children.Add(grip);programSurface=new Grid();programShell.Children.Add(programSurface);programSurface.Children.Add(view);
  var popup=new Window{Title="MECH-GZC · 机器人程序",Owner=window,Icon=window.Icon,
   Width=1250,Height=820,MinWidth=450,MinHeight=320,ResizeMode=ResizeMode.CanResize,
   ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=programShell};
  standardProgramView=view;
  standardProgramWindow=popup;
  bool discard=false;
  popup.Closing+=(s,e)=>{
   if(discard)return;
   e.Cancel=true;
   popup.Hide();
   PostStandardTeaching(new{kind="program-window-visibility",visible=false});
  };
  popup.Closed+=(s,e)=>{
   standardProgramWindow=null;
   if(leaveDevice!=null)leaveDevice();leaveDevice=null;
   boardActive=false;boardEvent=null;standardProgramView=null;programSurface=null;rlWorkspaceView=null;rlEditorHost=null;rlMessage=null;
   view.Dispose();
  };
  try{
   popup.Show();
   await view.EnsureCoreWebView2Async(environment);
   var core=view.CoreWebView2;
   core.Settings.AreDevToolsEnabled=false;
   core.Settings.AreDefaultContextMenusEnabled=false;
   core.Settings.AreHostObjectsAllowed=false;
   core.Settings.IsZoomControlEnabled=false;
   core.NavigationStarting+=(s,e)=>{if(e.Uri!=StandardProgramUri&&e.Uri!=FanucProgramUri)e.Cancel=true;};
   core.NewWindowRequested+=(s,e)=>e.Handled=true;
   core.SetVirtualHostNameToFolderMapping("gzc-teaching.local",folder,CoreWebView2HostResourceAccessKind.Deny);
   core.WebMessageReceived+=(s,e)=>{
    if(e.Source!=StandardProgramUri)return;
    var payload=Json.Read(e.WebMessageAsJson);
    if(Json.Str(payload,"stage")=="rl-panel"){
     // Let WebView2 finish its callback before showing the Vision confirmation dialog.
     var handler=boardEvent;
     if(handler!=null)view.Dispatcher.BeginInvoke(new Action(()=>{
      if(handler==boardEvent&&StandardTargetAdapter()=="rokae_xcore"&&view.IsVisible)handler(payload);
     }));
     return;
    }
    if(Json.Str(payload,"stage")=="rl-editor"){
     if(rlMessage!=null&&StandardTargetAdapter()=="rokae_xcore"&&view.IsVisible)rlMessage(payload);
     return;
    }
    if(Json.Str(payload,"stage")!="gzc-program")return;
    PostStandardTeaching(new{kind="program-window-stage",data=payload});
   };
   PostStandardTeaching(new{kind="program-window-visibility",visible=popup.IsVisible});
   core.NavigationCompleted+=(sender,args)=>{if(args.IsSuccess&&standardProgramView==view)SwitchProgramEditor();};
   core.Navigate(StandardTargetAdapter()==FanucOfflineTarget?FanucProgramUri:StandardProgramUri);
   AttachPendingDebugProgram();
  }catch(Exception error){
   discard=true;
   if(standardProgramWindow==popup)popup.Close();
   PostStandardTeaching(new{kind="program-window-visibility",visible=false});
   PostStandardTeaching(new{kind="program-window-error",message="程序窗口未打开："+error.GetBaseException().Message});
  }
 }

 void RequestDebugProgram(GzcDebugWorkspace target,Point? position){
  pendingProgramWorkspace=target;pendingProgramPosition=position;
  if(standardTeachingReady&&standardTeachingEnvironment!=null){OpenPendingDebugProgram();return;}
  ShowStandardInterfaceWorkspace();
 }

 void OpenFanucOfflineProgram(){
  if(standardTeachingReady&&standardTeachingEnvironment!=null){
   ShowStandardProgramWindow(standardTeachingEnvironment,Path.Combine(home,"界面","程序示教"));
   return;
  }
  pendingProgramOpen=true;
  LoadStandardTeachingView();
 }

 void OpenPendingDebugProgram(){
  if(!ReferenceEquals(pendingProgramWorkspace,debugWorkspace)){pendingProgramWorkspace=null;return;}
  ShowStandardProgramWindow(standardTeachingEnvironment,Path.Combine(home,"界面","程序示教"));
 }

 void AttachPendingDebugProgram(){
  var target=pendingProgramWorkspace;var position=pendingProgramPosition;
  pendingProgramWorkspace=null;pendingProgramPosition=null;
  if(target!=null&&ReferenceEquals(target,debugWorkspace))target.Add("teaching_program",position);
 }

 void OpenTeachingExample(string id){
  if(standardTeachingReady)PostStandardTeaching(new{kind="program-example",id});
  else pendingTeachingExample=id;
 }

 void PostTeachingAppearance(){PostStandardTeaching(new{kind="teaching-appearance",appearance=teachingAppearance,programAppearance=programAppearance});}

 void PostStandardTeaching(object message){
  if(!standardTeachingClosed&&standardTeachingReady&&standardTeachingView!=null)
   standardTeachingView.CoreWebView2.PostWebMessageAsJson(Json.Write(message));
 }

 void CloseStandardTeaching(){
  standardTeachingClosed=true;standardTeachingReady=false;
  if(debugWorkspace!=null)debugWorkspace.Window.Close();
  if(standardTeachingView!=null){standardTeachingView.Dispose();standardTeachingView=null;}
 }

 object TeachingProgramPayload(string module,string revision,string text,bool editable){
  RegisteredVisionProject[] projects;
  try{projects=ReadRegisteredVisionProjects(E<TextBox>("Solution").Text.Trim());}
  catch{projects=new RegisteredVisionProject[0];}
  return new{kind="program-source",module=module,revision=revision,text=text,editable=editable,
   projects=projects.Select(project=>new{number=project.Number,name=project.Name}).ToArray()};
 }
 void PublishRequestedTeachingProgram(){
  if(!standardTeachingReadPending||standardTeachingReadProgram==null)return;
  var source=standardTeachingReadProgram();
  if(source==null)return;
  standardTeachingReadPending=false;PostStandardTeaching(source);
 }
 void StandardTeachingTarget(string target){
  if(standardTeachingDraftTarget==target)return;
  standardTeachingDraftTarget=target;
  PostStandardTeaching(new{kind="draft-target",target=target});
 }

 void StandardTeachingActual(string context,Dictionary<string,object> execution,bool gap){
  var point=Json.Value(execution,"actual_pose") as Dictionary<string,object>;
  var pointer=Json.Value(execution,"motionpointer") as Dictionary<string,object>??
   Json.Value(execution,"progpointer") as Dictionary<string,object>;
  string module=Json.Str(pointer,"module");
  string line=module.Length==0?"":module+" / 行 "+Json.Num(pointer,"line");
  if(pointer!=null&&pointer.ContainsKey("step"))line+=" / 步 "+Json.Num(pointer,"step");
  string frame=Json.Str(point,"frame");
  standardTeachingSample=new{kind="actual",program=context,
   state=execution==null?"采样中断":Json.Str(execution,"execution"),pointer=line,gap=gap,
   frame=frame,xyz_mm=Json.Value(point,"xyz_mm"),interval_limit_ms=frame.StartsWith("埃斯顿",StringComparison.Ordinal)?6000:2500,
   qwxyz=Json.Value(point,"qwxyz"),rxyz_deg=Json.Value(point,"rxyz_deg"),
   model=Json.Str(point,"model"),joints_deg=Json.Value(point,"joints_deg"),joint_native=Json.Value(point,"joint_native"),joint_error=Json.Str(point,"joint_error"),
   sample_ms=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()};
  PostStandardTeaching(standardTeachingSample);
 }
}
}
