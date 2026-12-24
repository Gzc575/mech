using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MechMindExportTool {
public partial class Tool {
 ScrollViewer standardInterfacePage,stationControlPage;
 const string EstunProgramAdapter="estun_rcs2";
 Button stationWorkspaceNav,stationMainNav,standardNext,standardVisionCycle,standardConnectionSettings,standardRokaeModules;
 bool standardConnectPending,standardConnectFromDialog;
 string standardConnectError="";
 ContentControl standardOnlineHost,standardEstunHost;
 ScrollViewer standardProgramDock;
 bool stationWorkspaceIsMain;
 ComboBox standardTarget;
 TextBlock standardSource,standardController,standardStationModels,standardProgramStatus;
 ComboBox standardStationModel;
 RadioButton standardSimulation,standardProduction;
 Button standardStationStart,standardStationStop,standardStationApply;
 Dictionary<string,object> standardStationReceipt;
 string standardStationSource,standardModelId,standardModelName,standardModelAdapter;
 int standardStationReadId;
 bool standardStationUpdating,standardStationBusy;

 void InitStandardInterfaceWorkspace(){
  StackPanel body;
  standardInterfacePage=BuildStationWorkspace(false,out body);

  var connection=new StackPanel();
  connection.Children.Add(SLText("目标控制器",true));
  standardSource=SLText("");
  connection.Children.Add(standardSource);
  var targets=new WrapPanel{Margin=new Thickness(0,8,0,0)};
  standardTarget=new ComboBox{MinWidth=245};
  SizeStationAction(standardTarget);
  System.Windows.Automation.AutomationProperties.SetName(standardTarget,"选择控制器");
  foreach(var info in RobotControlProtocols)
   standardTarget.Items.Add(new ComboBoxItem{Tag=info[0],Content=info[1]});
  standardTarget.Items.Add(new ComboBoxItem{Tag=EstunProgramAdapter,Content="埃斯顿 · RCS2"});
  standardTarget.Items.Add(new ComboBoxItem{Tag=FanucOfflineTarget,Content="发那科 · 离线"});
  standardTarget.SelectedItem=FindStandardTarget(Json.Str(stationRobotProfile,"adapter",controlAdapter))??FindStandardTarget(controlAdapter);
  targets.Children.Add(standardTarget);
  targets.Children.Add(SizeStationAction(SLButton("型号库",()=>ShowRobotModelCatalog(true))));
  Button teachingExamples=null;
  teachingExamples=SizeStationAction(SLButton("程序示例",()=>ShowTeachingExamples(teachingExamples)));
  targets.Children.Add(teachingExamples);
  connection.Children.Add(targets);
  standardController=SLText("");
  connection.Children.Add(standardController);
  standardRlRuntime=RokaeRuntimeLine();connection.Children.Add(standardRlRuntime);
  AddStandardInterfaceCard(body,connection);
  AddStandardInterfaceCard(body,BuildStandardEntryGuide());
  var plcActions=new WrapPanel();
  plcActions.Children.Add(SizeStationAction(SLButton("读取 Mech-Center PLC",ShowCenterPlcPicker)));
  plcActions.Children.Add(SizeStationAction(SLButton("PLC 直连 / 控制",ShowDirectPlcEntry)));
  body.Children.Add(plcActions);
  var field=new Expander{Header="安川 / 发那科与 PLC 现场操作",Content=BuildFieldOperation()};
  body.Children.Add(field);

  var program=new StackPanel();
  program.Children.Add(SLText("机器人程序",true));
  var programActions=new DockPanel{Margin=new Thickness(0,4,0,0)};
  standardProgramStatus=SLText("");
  standardProgramStatus.TextWrapping=TextWrapping.Wrap;
  standardProgramStatus.VerticalAlignment=VerticalAlignment.Center;
  standardNext=SLButton("连接控制器",ToggleStandardProgramWorkspace,true);
  SizeStationAction(standardNext);
  var programButtons=new StackPanel{Orientation=Orientation.Horizontal};
  standardVisionCycle=SizeStationAction(SLButton("到点拍照程序",ShowNativeVisionCycle));
  programButtons.Children.Add(standardVisionCycle);
  standardConnectionSettings=SizeStationAction(SLButton("连接设置",()=>ShowStandardRobotConnection(StandardTargetAdapter())));
  standardRokaeModules=SizeStationAction(SLButton("柜内任务管理",ToggleRokaeProgramWorkspace));
  programButtons.Children.Add(standardConnectionSettings);
  programButtons.Children.Add(standardRokaeModules);
  programButtons.Children.Add(standardNext);
  DockPanel.SetDock(programButtons,Dock.Right);
  programActions.Children.Add(programButtons);
  programActions.Children.Add(standardProgramStatus);
  program.Children.Add(programActions);
  rlTools=new WrapPanel{Visibility=Visibility.Collapsed};
  rlTools.Children.Add(SLButton("机器人程序",ShowOfflineRobotTeaching,true));
  rlTools.Children.Add(SLButton("Viz 流程核对",ShowVizRl));
  rlTools.Children.Add(SLButton("查看步骤日志",ShowRlHistory));
  program.Children.Add(rlTools);
  program.Children.Add(RlVisionLine());
  AddStandardInterfaceCard(body,program);
  var workspace=new Grid();
  var model=BuildStandardTeachingView();
  var programArea=new Grid();
  standardOnlineHost=new ContentControl{Visibility=Visibility.Collapsed};
  standardEstunHost=new ContentControl{Visibility=Visibility.Collapsed};
  programArea.Children.Add(standardOnlineHost);programArea.Children.Add(standardEstunHost);
  standardProgramDock=new ScrollViewer{Content=programArea,MaxHeight=430,Margin=new Thickness(0,0,0,8),
   VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
   Visibility=Visibility.Collapsed};
  window.SizeChanged+=(s,e)=>standardProgramDock.MaxHeight=Math.Max(200,Math.Min(510,e.NewSize.Height*.48));
  workspace.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
  workspace.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
  Grid.SetRow(model,1);
  workspace.Children.Add(standardProgramDock);workspace.Children.Add(model);
  standardOnlineHost.IsVisibleChanged+=(s,e)=>UpdateStandardProgramWorkspace();
  standardEstunHost.IsVisibleChanged+=(s,e)=>UpdateStandardProgramWorkspace();
  body.Children.Add(workspace);
  standardTarget.SelectionChanged+=(s,e)=>{
   SwitchProgramEditor();
   standardConnectError="";
   standardConnectFromDialog=false;
   bool estun=StandardTargetAdapter()==EstunProgramAdapter;
   if(estun)standardOnlineHost.Visibility=Visibility.Collapsed;
   else standardEstunHost.Visibility=Visibility.Collapsed;
   UpdateStandardProgramWorkspace();
   if(estun)StandardTeachingTarget("");
   teachingExamples.Visibility=estun||StandardTargetAdapter()=="yaskawa_hses"?Visibility.Visible:Visibility.Collapsed;
   RefreshStandardInterfaceConnection();
  };

  teachingExamples.Visibility=StandardTargetAdapter()==EstunProgramAdapter||StandardTargetAdapter()=="yaskawa_hses"?Visibility.Visible:Visibility.Collapsed;

  var export=E<Button>("ExportRobotProgram");
  ((Panel)export.Parent).Children.Remove(export);
  export.Content="生成机器人程序";

  var commissioning=new WrapPanel();
  commissioning.Children.Add(export);
  commissioning.Children.Add(SLButton("新建联调方案",CreateStandardStation));
  commissioning.Children.Add(SLButton("试拍联调",()=>ShowRobotProgramExport(true)));
  foreach(Button button in commissioning.Children){
   SizeStationAction(button);
   button.MinWidth=150;
   button.SetResourceReference(Control.PaddingProperty,"Gzc.ButtonPadding");
  }
  body.Children.Add(new Expander{Header="建站与试拍",Content=commissioning,Margin=new Thickness(0,4,0,0)});

  BuildStationControlPage();
  stationWorkspaceNav=RegisterWorkspaceNav("NavStationWorkspace","标准接口",ShowStandardInterfaceWorkspace);
  stationMainNav=RegisterWorkspaceNav("NavStationControl","主控",ShowStationControlWorkspace);
  foreach(string name in new[]{"NavExport","NavIo","NavSceneLocator","NavRobotPose","NavCollisionModel","NavCorrection"}){
   E<Button>(name).Click+=(s,e)=>{
    standardInterfacePage.Visibility=stationControlPage.Visibility=Visibility.Collapsed;
    stationWorkspaceNav.Background=stationMainNav.Background=Brushes.Transparent;
    stationWorkspaceNav.Tag=stationMainNav.Tag="idle";
   };
  }
  E<TextBox>("Solution").TextChanged+=(s,e)=>{
   RefreshStandardInterfaceSource();
   if(stationControlPage.Visibility==Visibility.Visible||mobileReady)RefreshStandardStationModels();
  };
  RefreshStandardInterfaceSource();
  RefreshStandardInterfaceConnection();
  RefreshStandardStationButtons();
 }

 void BuildStationControlPage(){
  StackPanel body;
  stationControlPage=BuildStationWorkspace(true,out body);
  AddStandardInterfaceCard(body,BuildMainControlLauncher());
  var plc=SLCard(BuildStationMainPlc());
  plc.Margin=new Thickness(0,2,0,12);
  body.Children.Add(plc);
  RegisterWorkspacePane("main_plc","主控 · PLC 连接",()=>plc,
    grip:WorkspaceSourceGrip(plc,"PLC 连接 · 拖入调试工作区"),addButton:true);
  var stationFeatures=new StackPanel();
  var stationRun=new StackPanel();
  stationRun.Children.Add(SLText("工件型号",true));
  standardStationModels=SLText("");
  standardStationModel=new ComboBox{MinWidth=185,Tag="GlassSelect"};
  SizeStationAction(standardStationModel);
  System.Windows.Automation.AutomationProperties.SetName(standardStationModel,"工件型号");
  var stationActions=new WrapPanel();
  stationActions.Children.Add(standardStationModel);
  standardStationApply=SizeStationAction(SLButton("重新应用型号",ApplyStandardStationModel));
  stationActions.Children.Add(standardStationApply);
  stationRun.Children.Add(stationActions);
  stationRun.Children.Add(standardStationModels);
  standardStationModel.SelectionChanged+=(s,e)=>{if(!standardStationUpdating)ApplyStandardStationModel();};
  AddStandardInterfaceCard(stationFeatures,stationRun);

  var run=new StackPanel();
  run.Children.Add(SLText("运行模式",true));
  var modes=new WrapPanel{Margin=new Thickness(0,4,0,8)};
  standardSimulation=new RadioButton{Content="仿真",Margin=new Thickness(0,0,18,0)};
  standardProduction=new RadioButton{Content="生产"};
  standardStationStart=SLButton("启动",()=>{
   if(standardSimulation.IsChecked==true)RunStandardStation("simulation");
   else if(standardProduction.IsChecked==true)RunStandardStation("production");
  },true);
  standardStationStop=SLButton("停止",StopStandardStation);
  modes.Children.Add(standardSimulation);
  modes.Children.Add(standardProduction);
  run.Children.Add(modes);
  var runActions=new WrapPanel();
  runActions.Children.Add(SizeStationAction(standardStationStart));
  runActions.Children.Add(SizeStationAction(standardStationStop));
  run.Children.Add(runActions);
  standardSimulation.Checked+=(s,e)=>RefreshStandardStationButtons();
  standardProduction.Checked+=(s,e)=>RefreshStandardStationButtons();
  AddStandardInterfaceCard(stationFeatures,run);
  body.Children.Add(new Expander{Header="Mech-Viz Station 工件型号与运行",Content=stationFeatures});
 }

 T SizeStationAction<T>(T control) where T:Control{
  control.SetResourceReference(FrameworkElement.HeightProperty,"Gzc.StationActionHeight");
  control.VerticalAlignment=VerticalAlignment.Center;
  control.Margin=new Thickness(0,0,8,8);
  return control;
 }

 ScrollViewer BuildStationWorkspace(bool station,out StackPanel body){
  var layout=new DockPanel();
  var header=BuildStationModeHeader(station);
  DockPanel.SetDock(header,Dock.Top);
  layout.Children.Add(header);
  body=new StackPanel{Margin=new Thickness(26,0,22,16)};
  layout.Children.Add(body);
  var page=new ScrollViewer{Content=layout,HorizontalContentAlignment=HorizontalAlignment.Stretch,
   VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
   Visibility=Visibility.Collapsed};
  Grid.SetColumn(page,1);
  Grid.SetRow(page,1);
  E<Grid>("MainLayout").Children.Add(page);
  return page;
 }

 DockPanel BuildStationModeHeader(bool station){
  var header=new DockPanel{LastChildFill=true,Margin=new Thickness(26,20,22,12)};
  var toggle=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
  var stationButton=StationModeTab("主控",ShowStationControlWorkspace,station);
  var interfaceButton=StationModeTab("标准接口",ShowStandardInterfaceWorkspace,!station);
  toggle.Children.Add(stationButton);
  toggle.Children.Add(interfaceButton);
  toggle.Children.Add(StationModeTab("全部页面",ShowAllWorkspacePages,false));
  DockPanel.SetDock(toggle,Dock.Right);
  header.Children.Add(toggle);
  var title=SLText(station?"主控":"标准接口",true);
  title.FontSize=24;
  title.Margin=new Thickness(0);
  title.VerticalAlignment=VerticalAlignment.Center;
  header.Children.Add(title);
  return header;
 }

 Button StationModeTab(string label,Action open,bool selected){
  var tab=new Button{Content=label,MinWidth=76,MinHeight=35,Padding=new Thickness(12,4,12,4),
   Foreground=GzcTheme.Brush("Foreground","#233D5D")};
  System.Windows.Automation.AutomationProperties.SetItemStatus(tab,selected?"当前页面":"");
  var border=new FrameworkElementFactory(typeof(Border));
  border.SetValue(Border.BackgroundProperty,Brushes.Transparent);
  border.SetValue(Border.BorderBrushProperty,selected?GzcTheme.Brush("Border","#236FC6"):
   GzcTheme.Brush("Border","#B3C1D0"));
  border.SetValue(Border.BorderThicknessProperty,new Thickness(0,0,0,selected?3:1));
  var content=new FrameworkElementFactory(typeof(ContentPresenter));
  content.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
  content.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
  border.AppendChild(content);
  var template=new ControlTemplate(typeof(Button)){VisualTree=border};
  border.Name="TabSurface";
  foreach(var property in new[]{UIElement.IsMouseOverProperty,UIElement.IsKeyboardFocusedProperty}){
   var trigger=new Trigger{Property=property,Value=true};
   trigger.Setters.Add(new Setter(Border.BackgroundProperty,GzcTheme.Brush("Background","#E4EEF8"),"TabSurface"));
   template.Triggers.Add(trigger);
  }
  tab.Template=template;
  if(selected)tab.FontWeight=FontWeights.SemiBold;
  tab.Click+=(s,e)=>open();
  return tab;
 }

 Button RegisterWorkspaceNav(string id,string label,Action open){
  var button=SLButton(label,open);
  button.Name=id;
  button.Style=(Style)window.FindResource("NavButton");
  button.Foreground=GzcTheme.Brush("Foreground","#B9CADF");
  button.Background=Brushes.Transparent;
  button.Tag="idle";
  ((Panel)E<Button>("NavExport").Parent).Children.Add(button);
  window.RegisterName(id,button);
  return button;
 }

 void AddStandardInterfaceCard(Panel host,StackPanel content){
  var card=SLCard(content);
  card.Margin=new Thickness(0,2,0,12);
  host.Children.Add(card);
 }

 void ShowStandardInterfaceWorkspace(){
  ShowStationWorkspace(standardInterfacePage,false);
  RefreshStandardInterfaceSource();
  RefreshStandardInterfaceConnection();
 }

 void ShowStationControlWorkspace(){
  ShowStationWorkspace(stationControlPage,true);
  RefreshMainControlProgram();
  RefreshStandardStationModels();
 }

 void ShowStationWorkspace(UIElement page,bool station){
  SetupJump("NavExport");
  E<UIElement>("ExportPage").Visibility=Visibility.Collapsed;
  E<Button>("NavExport").Background=GzcTheme.Map("Background",Brushes.Transparent);
  E<Button>("NavExport").Tag="idle";
  page.Visibility=Visibility.Visible;
  stationWorkspaceIsMain=station;
  UpdateStationWorkspaceNav();
 }

 void UpdateStationWorkspaceNav(){
  var selected=stationWorkspaceIsMain?stationMainNav:stationWorkspaceNav;
  var other=stationWorkspaceIsMain?stationWorkspaceNav:stationMainNav;
  selected.Background=GzcTheme.Brush("Background","#233D5D");
  selected.Tag="active";
  other.Background=Brushes.Transparent;
  other.Tag="idle";
 }

 void RefreshStandardInterfaceSource(){
  string path=E<TextBox>("Solution").Text.Trim();
  standardSource.Text=path.Length==0?"当前未选择方案":
   "当前方案 · "+Path.GetFileName(path.TrimEnd('\\','/'));
  standardSource.ToolTip=path.Length==0?null:path;
  RefreshStandardEntryGuide();
 }

 ComboBoxItem FindStandardTarget(string adapter){
  return standardTarget.Items.OfType<ComboBoxItem>().FirstOrDefault(item=>Convert.ToString(item.Tag)==adapter);
 }

 string StandardTargetAdapter(){
  var item=standardTarget.SelectedItem as ComboBoxItem;
  return item==null?"":Convert.ToString(item.Tag);
 }

 void ShowTeachingExamples(Button anchor){
  string adapter=StandardTargetAdapter();
  if(adapter!=EstunProgramAdapter&&adapter!="yaskawa_hses")return;
  var menu=new ContextMenu{PlacementTarget=anchor,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
  var examples=adapter==EstunProgramAdapter?new[]{new[]{"estun","单次拍照 · 取点"}}:
   new[]{new[]{"pose","单次拍照 · 取点"},new[]{"path","单次拍照 · 取路径"},new[]{"multi","两次拍照 · 分别取点"}};
  foreach(var example in examples){
   string id=example[0];
   var item=new MenuItem{Header=example[1]};
   item.Click+=(s,e)=>OpenTeachingExample(id);
   menu.Items.Add(item);
  }
  anchor.ContextMenu=menu;
  menu.IsOpen=true;
 }

 void ToggleStandardProgramWorkspace(){
  if(StandardTargetAdapter()==FanucOfflineTarget){OpenFanucOfflineProgram();return;}
  var host=StandardTargetAdapter()==EstunProgramAdapter?standardEstunHost:standardOnlineHost;
  if(host!=null&&host.Visibility==Visibility.Visible&&(StandardTargetAdapter()!="rokae_xcore"||controlConnected)){
   host.Visibility=Visibility.Collapsed;
   UpdateStandardProgramWorkspace();
   return;
  }
  OpenStandardProgramOrConnection();
 }
 void ToggleRokaeProgramWorkspace(){
  if(standardOnlineHost.Visibility==Visibility.Visible)standardOnlineHost.Visibility=Visibility.Collapsed;
  else ShowOnlineRobotProgram(standardOnlineHost);
  UpdateStandardProgramWorkspace();
 }
 void UpdateStandardProgramWorkspace(){
  if(standardProgramDock==null||standardNext==null)return;
  bool opened=standardOnlineHost.Visibility==Visibility.Visible||standardEstunHost.Visibility==Visibility.Visible;
  standardProgramDock.Visibility=opened?Visibility.Visible:Visibility.Collapsed;
  string target=StandardTargetAdapter();
  bool offlineRokae=target=="rokae_xcore"&&!controlConnected;
  standardRokaeModules.Visibility=offlineRokae?Visibility.Visible:Visibility.Collapsed;
  standardRokaeModules.Content=opened?"收起柜内任务":"柜内任务管理";
  standardNext.Content=target==FanucOfflineTarget?"打开 LS 仿真":opened&&!offlineRokae?"收起程序工作区":target==EstunProgramAdapter?"配置程序连接":
   controlConnected?"打开程序工作区":"连接控制器";
 }
 void OpenStandardProgramOrConnection(){
  string target=StandardTargetAdapter();
  if(target==FanucOfflineTarget){OpenFanucOfflineProgram();return;}
  if(target==EstunProgramAdapter){ShowEstunProgramSdk(standardEstunHost);UpdateStandardProgramWorkspace();return;}
  if(controlConnected){
   if(onlineProgramWindow!=null){onlineProgramWindow.Activate();return;}
   ShowOnlineRobotProgram(standardOnlineHost);
   UpdateStandardProgramWorkspace();
   return;
  }
  if(CanConnectStandardSavedRobot(target)){
   bool wasVisible=controlWindow!=null&&controlWindow.IsVisible;
   ShowRobotControl();
   if(!wasVisible)controlWindow.Hide();
   StationControlProfile();
   standardConnectError="";
   try{
    standardConnectPending=true;
    ControlConnect();
   }catch(Exception error){
    StandardControllerConnectFailed(error.GetBaseException().Message);
   }
   return;
  }
  ShowStandardRobotConnection(target);
  standardConnectFromDialog=true;
 }

 void ShowStandardRobotConnection(string target){
  ShowRobotControl();
  if(controlConnected||controlBusy)return;
  SelectRobotControlAdapter(target);
  if(target==standardModelAdapter){
   controlProfileName.Text=standardModelId;
   controlCatalogModel.Text=standardModelName;
  }
 }

 bool CanConnectStandardSavedRobot(string target){
  if(!RobotControlProtocolInstalled(target)||RobotUsesWebEndpoint(target)||
   Json.Str(stationRobotProfile,"adapter")!=target)return false;
  string host=Json.Str(stationRobotProfile,"host");
  var robot=Json.Value(stationInspection,"robot") as Dictionary<string,object>;
  string stationHost=Json.Str(robot,"host");
  string root=E<TextBox>("Solution").Text.Trim();
  string savedRoot=Json.Str(stationRobotProfile,"solution_root");
  double port=Json.Num(stationRobotProfile,"port",DefaultRobotPort(target));
  bool sameStation=stationHost.Length>0?String.Equals(host,stationHost,StringComparison.OrdinalIgnoreCase):
   String.Equals(root.TrimEnd('\\','/'),savedRoot.TrimEnd('\\','/'),StringComparison.OrdinalIgnoreCase);
  return host.Length>0&&port>=1&&port<=65535&&Math.Truncate(port)==port&&sameStation;
 }

 void StandardControllerConnected(){
  if(!standardConnectPending)return;
  standardConnectPending=false;
  if(standardConnectFromDialog&&controlWindow!=null&&controlAdapter!="gateway")controlWindow.Hide();
  standardConnectFromDialog=false;
  standardConnectError="";
  window.Dispatcher.BeginInvoke(new Action(()=>{
   if(controlConnected&&controlAdapter!="gateway"&&standardInterfacePage!=null&&standardInterfacePage.IsVisible)
    OpenStandardProgramOrConnection();
  }));
 }

 void StandardControllerConnectFailed(string message){
  if(!standardConnectPending)return;
  standardConnectPending=false;
  standardConnectError=message;
  RefreshStandardInterfaceConnection();
 }

 void UseStandardRobotModel(Dictionary<string,object> model,string adapter){
  standardModelId=Json.Str(model,"id");
  standardModelName=Json.Str(model,"name");
  standardModelAdapter=adapter;
  standardTarget.SelectedItem=FindStandardTarget(adapter);
  RefreshStandardInterfaceConnection();
 }

 void RefreshStandardInterfaceConnection(){
  string rlMessage=RefreshRokaeRuntime();
  if(standardController==null)return;
  if(controlConnected&&StandardTargetAdapter()!=controlAdapter)
   standardTarget.SelectedItem=FindStandardTarget(controlAdapter);
  standardTarget.IsEnabled=!controlConnected&&!controlBusy;
  string target=StandardTargetAdapter();
  bool estun=target==EstunProgramAdapter;
  if(standardVisionCycle!=null)standardVisionCycle.Visibility=estun||target=="yaskawa_hses"?Visibility.Visible:Visibility.Collapsed;
  bool hasEditor=controlAdapter=="abb_rws"||controlAdapter=="yaskawa_hses"||
   controlAdapter=="ur_dashboard"||controlAdapter=="denso_bcap"||controlAdapter=="rokae_xcore";
  string state="未连接";
  if(controlConnected){
   string host="";
   if(controlAdapter=="abb_rws"||controlAdapter=="gateway"){
    Uri service;
    if(Uri.TryCreate(controlUrl.Text.Trim(),UriKind.Absolute,out service))host=service.Host;
   }else host=controlHost.Text.Trim();
   state="已连接"+(host.Length>0?" · "+host:"");
  }else if(controlBusy)state="正在连接…";
  else if(standardConnectError.Length>0)state="连接失败 · "+standardConnectError;
  else if(CanConnectStandardSavedRobot(target))
   state="未连接 · "+Json.Str(stationRobotProfile,"host")+":"+Json.Num(stationRobotProfile,"port",DefaultRobotPort(target));
  bool rokae=target=="rokae_xcore";
  if(rlTools!=null)rlTools.Visibility=rokae?Visibility.Visible:Visibility.Collapsed;
  standardConnectionSettings.Visibility=!estun&&(controlConnected||CanConnectStandardSavedRobot(target))?
   Visibility.Visible:Visibility.Collapsed;
  standardConnectionSettings.IsEnabled=!controlBusy;
  PostStandardTeaching(new{kind="controller-connection",connected=controlConnected,rokae=rokae,rlStatus=rlMessage});
  standardController.Text=(target==standardModelAdapter?standardModelName+" · ":"")+state;
  UpdateStandardProgramWorkspace();
  RefreshStandardEntryGuide();
  standardNext.IsEnabled=target.Length>0&&(target==FanucOfflineTarget|| (controlConnected?hasEditor:estun||!controlBusy));
  standardProgramStatus.Text=target==FanucOfflineTarget?"可预览 LS 和离线轨迹，柜内接口尚未接入。":estun?"使用官方 SDK 加载、单步或运行柜内程序。执行能力由 SDK 和控制器模式决定。":
   rokae?"珞石 xCore · 在机器人程序中编辑 RL、读取 Viz 场景和仿真。":
   !controlConnected?"连接后读取柜内程序和可用的提交功能。":
   controlAdapter=="abb_rws"?"RAPID · 读取、编辑和编译，提交后核对任务正文。":
   controlAdapter=="yaskawa_hses"?"INFORM · 读取、编辑和上传 JBI，加载后核对正文。":
   hasEditor?"读取并编辑此连接支持的程序。":"此连接未提供在线程序管理。";
 }

 static List<Dictionary<string,object>> ReadStandardStationModels(string solution){
  if(String.IsNullOrWhiteSpace(solution))return new List<Dictionary<string,object>>();
  var root=Path.GetFileName(solution).Equals(".msoln",StringComparison.OrdinalIgnoreCase)?
   Path.GetDirectoryName(solution):solution;
  var models=Path.Combine(root,"station","models");
  if(!Directory.Exists(models))return new List<Dictionary<string,object>>();
  return Directory.EnumerateDirectories(models).OrderBy(path=>path,StringComparer.OrdinalIgnoreCase)
   .Where(path=>File.Exists(Path.Combine(path,"model.json")))
   .Select(path=>{
    var model=Json.Read(File.ReadAllText(Path.Combine(path,"model.json")));
    return Json.Str(model,"id")==Path.GetFileName(path)&&Json.Str(model,"status")=="registered"&&
     Json.Str(model,"name").Trim().Length>0?model:null;
   }).Where(row=>row!=null).ToList();
 }

 async void RefreshStandardStationModels(){
  string selected=E<TextBox>("Solution").Text.Trim();
  if(String.Equals(selected,standardStationSource,StringComparison.OrdinalIgnoreCase))return;
  standardStationSource=selected;
  int request=++standardStationReadId;
  ClearStationConfirmation();
  standardStationUpdating=true;
  standardStationModel.Items.Clear();
  standardStationUpdating=false;
  standardStationModels.Text=selected.Length==0?"此区用于 Mech-Viz Station。请选择对应方案后核对工件型号。":"正在读取方案中的 Station 工件型号…";
  RefreshStandardStationButtons();
  if(selected.Length==0)return;
  try{
   var models=await Task.Run(()=>ReadStandardStationModels(selected));
   if(request!=standardStationReadId)return;
   foreach(var model in models)standardStationModel.Items.Add(new ComboBoxItem{Content=Json.Str(model,"name"),Tag=Json.Str(model,"id")});
   standardStationModels.Text=models.Count==0?"当前方案未登记工件型号。":"选择工件型号，等 Vision 配方读回后再选运行模式。";
   RefreshStandardStationButtons();
  }catch(Exception ex){
   if(request==standardStationReadId){
    standardStationSource=null;
    standardStationModels.Text="工件型号读取失败 · "+ex.GetBaseException().Message;
   }
  }
 }

 void ClearStationConfirmation(){
  standardStationReceipt=null;
  standardSimulation.IsChecked=false;
  standardProduction.IsChecked=false;
 }

 void RefreshStandardStationButtons(){
  if(standardSimulation==null)return;
  bool ready=!standardStationBusy&&standardStationReceipt!=null;
  standardStationModel.IsEnabled=!standardStationBusy&&standardStationModel.HasItems;
  standardStationApply.IsEnabled=!standardStationBusy&&standardStationModel.SelectedItem!=null;
  standardSimulation.IsEnabled=standardProduction.IsEnabled=ready;
  standardStationStart.IsEnabled=ready&&(standardSimulation.IsChecked==true||standardProduction.IsChecked==true);
  standardStationStart.Content=standardSimulation.IsChecked==true?"启动仿真":standardProduction.IsChecked==true?"启动生产":"启动";
  standardStationStop.IsEnabled=!standardStationBusy&&E<TextBox>("Solution").Text.Trim().Length>0;
 }

 object MobileStationControl(){
  var selected=standardStationModel.SelectedItem as ComboBoxItem;
  return new{
   revision=standardStationReadId,
   models=standardStationModel.Items.OfType<ComboBoxItem>().Select(item=>new{id=item.Tag,name=item.Content}).ToArray(),
   selected=selected==null?"":Convert.ToString(selected.Tag),
   confirmed=standardStationReceipt!=null,
   busy=standardStationBusy,
   message=standardStationModels.Text
  };
 }

 string MobileApplyStationModel(Dictionary<string,object> command){
  string current=E<TextBox>("Solution").Text.Trim();
  if(current.Length==0||!String.Equals(current,standardStationSource,StringComparison.OrdinalIgnoreCase)||
     Json.Num(command,"revision",-1)!=standardStationReadId)
   throw new Exception("电脑已切换方案，请等手机刷新后再选。");
  if(standardStationBusy)throw new Exception("主控正在处理上一项操作。");
  string id=Json.Str(command,"model");
  var model=standardStationModel.Items.OfType<ComboBoxItem>().SingleOrDefault(item=>Convert.ToString(item.Tag)==id);
  if(model==null)throw new Exception("当前方案没有这个工件型号。");
  if(standardStationModel.SelectedItem==model)ApplyStandardStationModel();
  else standardStationModel.SelectedItem=model;
  return "已请求切换为"+model.Content+"，等待读回 Vision 配方。";
 }

 async void ApplyStandardStationModel(){
  if(standardStationBusy)return;
  var chosen=standardStationModel.SelectedItem as ComboBoxItem;
  ClearStationConfirmation();
  RefreshStandardStationButtons();
  if(chosen==null){standardStationModels.Text="先选择工件型号。";return;}
  string solution=E<TextBox>("Solution").Text.Trim();
  int request=standardStationReadId;
  standardStationBusy=true;
  RefreshStandardStationButtons();
  standardStationModels.Text="正在应用「"+chosen.Content+"」并读取 Vision 实时配方…";
  try{
   RequireApplicationAccess();
   var result=await SceneToolProcess("station_workpiece_runtime.py",new{action="apply",solution,model=chosen.Tag});
   if(request!=standardStationReadId)return;
   standardStationReceipt=result;
   var recipes=Json.Rows(Json.Value(result,"recipes"));
   standardStationModels.Text=chosen.Content+" · "+recipes.Count+" 个 Vision 配方已读回\n"+
    String.Join("　",recipes.Select(row=>Json.Str(row,"project")+" "+Json.Str(row,"recipe")));
  }catch(Exception ex){
   if(request==standardStationReadId)standardStationModels.Text=ex.GetBaseException().Message;
  }finally{
   standardStationBusy=false;RefreshStandardStationButtons();
  }
 }

 async void RunStandardStation(string mode){
  var receipt=standardStationReceipt;
  if(standardStationBusy||receipt==null)return;
  var model=Json.Value(receipt,"model") as Dictionary<string,object>;
  string name=Json.Str(model,"name"), modeName=mode=="production"?"生产运行":"仿真运行";
  if(mode=="production"&&MessageBox.Show("按「"+name+"」启动 Station 生产运行？",
    "确认生产运行",MessageBoxButton.OKCancel,MessageBoxImage.Warning)!=MessageBoxResult.OK)return;
  string solution=E<TextBox>("Solution").Text.Trim();
  int request=standardStationReadId;
  standardStationBusy=true;
  RefreshStandardStationButtons();
  standardStationModels.Text=name+" · 正在复核参数并请求"+modeName+"…";
  try{
   RequireApplicationAccess();
   var result=await SceneToolProcess("station_workpiece_runtime.py",new{action="start",solution,mode,
     model=Json.Str(model,"id"),epoch=Json.Value(receipt,"epoch"),recipes=Json.Value(receipt,"recipes")});
   if(request==standardStationReadId)standardStationModels.Text=name+" · "+Json.Str(result,"message");
  }catch(Exception ex){
   if(request==standardStationReadId)standardStationModels.Text=ex.GetBaseException().Message;
  }finally{
   ClearStationConfirmation();standardStationBusy=false;RefreshStandardStationButtons();
  }
 }

 async void StopStandardStation(){
  if(standardStationBusy)return;
  string solution=E<TextBox>("Solution").Text.Trim();
  int request=standardStationReadId;
  standardStationBusy=true;
  ClearStationConfirmation();
  RefreshStandardStationButtons();
  try{
   var result=await SceneToolProcess("station_workpiece_runtime.py",new{action="stop",solution});
   if(request==standardStationReadId)standardStationModels.Text=Json.Str(result,"message");
  }catch(Exception ex){if(request==standardStationReadId)standardStationModels.Text=ex.GetBaseException().Message;}
  finally{standardStationBusy=false;RefreshStandardStationButtons();}
 }

 void ValidateStationWorkspace(){
  foreach(bool station in new[]{false,true}){
   var page=station?stationControlPage:standardInterfacePage;
   var layout=(DockPanel)page.Content;
   var header=(DockPanel)layout.Children[0];
   var toggle=(StackPanel)header.Children[0];
   foreach(double width in new[]{760.0,1460.0}){
    header.Measure(new Size(width,100));
    header.Arrange(new Rect(0,0,width,100));
    double right=toggle.TranslatePoint(new Point(toggle.ActualWidth,0),header).X;
    if(toggle.ActualWidth<=0||Math.Abs(right-header.ActualWidth)>1)
     throw new InvalidOperationException("页面切换按钮未贴齐页头右边。");
   }
  }
  var sidebar=(Panel)stationWorkspaceNav.Parent;
  int workspacePosition=sidebar.Children.IndexOf(stationWorkspaceNav);
  if(workspacePosition<0||workspacePosition>=sidebar.Children.IndexOf(E<Button>("NavRobotPose")))
   throw new InvalidOperationException("工作站入口未固定在操作区首行。");
  SetupJump("NavStationWorkspace");
  var workspace=(StackPanel)((DockPanel)standardInterfacePage.Content).Children[1];
  var controllerRow=(WrapPanel)((StackPanel)((Border)workspace.Children[0]).Child).Children[2];
  var commissioningRow=workspace.Children.OfType<Expander>().Select(x=>x.Content).OfType<WrapPanel>().Single();
  if(!workspace.Children.OfType<Grid>().Any(grid=>grid.Children.Contains(standardTeachingHost)&&grid.Children.Contains(standardProgramDock)&&Grid.GetRow(standardTeachingHost)>Grid.GetRow(standardProgramDock)))
   throw new InvalidOperationException("程序编辑与示教视图未放在同一标准接口工作区。");
  double actionHeight=(double)Application.Current.Resources["Gzc.StationActionHeight"];
  var actions=controllerRow.Children.OfType<Control>().Concat(commissioningRow.Children.OfType<Control>());
  if(actions.Any(control=>control.Height!=actionHeight)||commissioningRow.Children.OfType<Button>().Any(button=>button.MinWidth!=150))
   throw new InvalidOperationException("标准接口操作控件尺寸未对齐。");
  var defaultArm=Path.Combine(home,"离线机器人模型","GP12","gp12.urdf");
  if(File.Exists(defaultArm)){
   var model=OfflineArm.Open(defaultArm);
   var pose=model.Forward(new double[6]).Last();
   var turn=model.Forward(new[]{90.0,0,0,0,0,0}).Last();
   if(model.Segments.Count(part=>part.Movable)!=6||
      Math.Abs(pose.OffsetX-.895)>1e-6||Math.Abs(pose.OffsetZ-1.264)>1e-6||
      Math.Abs(turn.OffsetX)>1e-6||Math.Abs(turn.OffsetY-.895)>1e-6)
    throw new InvalidOperationException("离线 GP12 模型参考姿态核验失败。");
  }
  if(standardInterfacePage.Visibility!=Visibility.Visible||
     E<UIElement>("ExportPage").Visibility!=Visibility.Collapsed||
     stationControlPage.Visibility!=Visibility.Collapsed||!standardNext.IsEnabled||
     !Equals(standardNext.Content,"连接控制器"))
   throw new InvalidOperationException("标准接口页初始状态未通过核验。");
  standardTarget.SelectedItem=FindStandardTarget(EstunProgramAdapter);
  if(!standardNext.IsEnabled||!Equals(standardNext.Content,"配置程序连接")||
     !standardProgramStatus.Text.Contains("单步"))
   throw new InvalidOperationException("埃斯顿程序入口未随控制器选择更新。");
  standardTarget.SelectedItem=FindStandardTarget(controlAdapter);
  ShowStationControlWorkspace();
  if(stationControlPage.Visibility!=Visibility.Visible||standardInterfacePage.Visibility!=Visibility.Collapsed||
     standardSimulation.IsEnabled||standardProduction.IsEnabled||standardStationStart.IsEnabled||
     sidebar.Children.IndexOf(stationWorkspaceNav)!=workspacePosition||
     stationMainNav.Tag as string!="active"||System.Windows.Automation.AutomationProperties.GetName(stationMainNav)!="主控")
   throw new InvalidOperationException("主控初始状态未通过核验。");
  standardStationReceipt=new Dictionary<string,object>();
  RefreshStandardStationButtons();
  if(!standardSimulation.IsEnabled||standardStationStart.IsEnabled)
   throw new InvalidOperationException("未选模式时不能启动。");
  standardSimulation.IsChecked=true;
  if(!standardStationStart.IsEnabled||standardStationBusy)
   throw new InvalidOperationException("选择模式只应更新启动按钮。");
  ClearStationConfirmation();
  RefreshStandardStationButtons();
  SetupJump("NavIo");
  if(standardInterfacePage.Visibility!=Visibility.Collapsed||stationControlPage.Visibility!=Visibility.Collapsed)
   throw new InvalidOperationException("操作区导航未通过核验。");
  SetupJump("NavStationControl");
  if(stationControlPage.Visibility!=Visibility.Visible||standardInterfacePage.Visibility!=Visibility.Collapsed)
   throw new InvalidOperationException("侧栏未直接打开主控页面。");
  var entryButtons=WorkspaceEntryButtons();
  if(entryButtons.Children.OfType<Button>().Count()!=3)
   throw new InvalidOperationException("首页入口数量错误。");
  ShowStandardInterfaceWorkspace();
  if(standardInterfacePage.Visibility!=Visibility.Visible||stationControlPage.Visibility!=Visibility.Collapsed||
     sidebar.Children.IndexOf(stationWorkspaceNav)!=workspacePosition||
     System.Windows.Automation.AutomationProperties.GetName(stationWorkspaceNav)!="标准接口")
   throw new InvalidOperationException("切换标准接口时侧栏位置或标题未正确更新。");
  ShowRobotControl();
  try{
   if(controlProtocolPicker.Items.Count!=RobotControlProtocols.Length||
    controlOperationCard.Visibility!=Visibility.Collapsed||controlDisconnect.IsEnabled)
    throw new InvalidOperationException("机器人控制页未连接状态未通过核验。");
   SelectRobotControlAdapter("rokae_xcore");
   if(controlPort.Text.Length!=0||controlTerminatorFields.Visibility!=Visibility.Visible||
    controlAuthFields.Visibility!=Visibility.Collapsed)
    throw new InvalidOperationException("珞石连接字段未按协议切换。");
   standardTarget.SelectedItem=FindStandardTarget("rokae_xcore");
   ToggleRokaeProgramWorkspace();
   if(standardOnlineHost.Content==null||standardOnlineHost.Visibility!=Visibility.Visible||
    Convert.ToString(standardNext.Content)!="连接控制器"||
    Convert.ToString(standardRokaeModules.Content)!="收起柜内任务")
    throw new InvalidOperationException("珞石离线程序区不可用。");
   ToggleRokaeProgramWorkspace();
   if(FindOnlineProgramText("MOVJ Home\nMOVJ Pick","movj",0,4,false)!=10||
    FindOnlineProgramText("MOVJ Home\nMOVJ Pick","movj",10,4,true)!=0)
    throw new InvalidOperationException("程序编辑器查找未通过核验。");
   ValidateRokaeBlocks();
   string trial=Path.Combine(settingsFolder,"rokae-editor-validation");
   Directory.CreateDirectory(trial);
   var source=Path.Combine(trial,"main.mod");
   File.WriteAllText(source,"original");
   File.WriteAllText(Path.Combine(trial,"main_point.json"),"{}");
   string copy=SaveRokaeProgramCopy(source,trial,"edited");
   string next=SaveRokaeProgramCopy(source,trial,"edited again");
   if(File.ReadAllText(source)!="original"||File.ReadAllText(copy)!="edited"||copy==next||
    !File.Exists(Path.Combine(Path.GetDirectoryName(copy),"main_point.json")))
    throw new InvalidOperationException("珞石 RL 草稿另存未通过核验。");
  }finally{
   controlWindow.Close();
   standardTarget.SelectedItem=FindStandardTarget("yaskawa_hses");
  }
 }
}
}
