using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MechMindExportTool {
public partial class Tool {
 ComboBox controlProtocolPicker,controlTerminator;
 FrameworkElement controlTerminatorFields;
 FrameworkElement controlOperationCard;
 Button controlDisconnect;
 TextBlock controlCatalogModel;
 static readonly string[][] RobotControlProtocols={
  new[]{"yaskawa_hses","安川 · 高速以太网"},new[]{"abb_rws","ABB · RWS 1.x"},
  new[]{"ur_dashboard","UR · Dashboard / SSH"},new[]{"denso_bcap","DENSO · RC8 b-CAP"},
  new[]{"rokae_xcore","珞石 · xCore TCP"},new[]{"gateway","通用机器人控制服务"}
 };

 void ShowRobotControl(){
  if(controlWindow!=null){
   if(!controlWindow.IsVisible)controlWindow.Show();
   controlWindow.Activate();
   return;
  }
  var root=new StackPanel();
  var connection=new StackPanel();
  connection.Children.Add(SLText("连接控制器",true));
  controlAddressPanel=new StackPanel();
  connection.Children.Add(controlAddressPanel);
  BuildRobotAddressFields(controlAddressPanel);
  var connectActions=new WrapPanel();
  controlConnect=SLButton("连接",()=>{
   try{
    standardConnectPending=standardConnectFromDialog;
    ControlConnect();
   }catch(Exception error){
    controlMessage.Text=error.Message;
    StandardControllerConnectFailed(error.Message);
   }
  },true);
  controlDisconnect=ControlButton("断开",()=>{ControlStop();standardConnectPending=standardConnectFromDialog=false;controlMessage.Text="已断开。";});
  connectActions.Children.Add(controlConnect);
  connectActions.Children.Add(controlDisconnect);
  connectActions.Children.Add(SLButton("在哪里看 IP？",ShowRobotIpGuide));
  connection.Children.Add(connectActions);
  controlMessage=SLText("");
  connection.Children.Add(controlMessage);
  AddStandardInterfaceCard(root,connection);

  var state=new StackPanel();
  state.Children.Add(SLText("控制器状态",true));
  controlIdentity=SLText("尚未连接");
  controlState=SLText("",true);
  controlReadback=SLText("");
  state.Children.Add(controlIdentity);
  state.Children.Add(controlState);
  state.Children.Add(controlReadback);
  AddStandardInterfaceCard(root,state);

  controlOperationCard=SLCard(BuildRobotOperationFields());
  ((FrameworkElement)controlOperationCard).Margin=new Thickness(0,0,0,12);
  root.Children.Add(controlOperationCard);

  var advanced=new StackPanel();
  var settings=new StackPanel();
  controlProfileName=ControlField(settings,"连接名称","","RobotControlProfileName");
  var files=new WrapPanel();
  files.Children.Add(ControlButton("保存连接",ControlSaveProfile));
  files.Children.Add(ControlButton("载入连接",ControlLoadProfile));
  files.Children.Add(ControlButton("从 Viz 读取机器人地址",ControlImportViz));
  settings.Children.Add(files);
  AddStandardInterfaceCard(advanced,settings);
  var overridePanel=SLCard(ControlOverridePanel());
  overridePanel.Margin=new Thickness(0,0,0,12);
  overridePanel.SetBinding(UIElement.VisibilityProperty,
   new System.Windows.Data.Binding("Visibility"){Source=controlOverrideArea});
  advanced.Children.Add(overridePanel);
  advanced.Children.Add(ControlVizSpeedPanel());
  controlSupport=new StackPanel();
  advanced.Children.Add(controlSupport);
  root.Children.Add(new Expander{Header="高级设置",Content=advanced,Margin=new Thickness(0,4,0,8)});
  root.Children.Add(SLButton("前往标准接口",()=>{
   controlWindow.Hide();
   ShowStandardInterfaceWorkspace();
   window.Activate();
   if(controlConnected&&standardNext.IsEnabled)OpenStandardProgramOrConnection();
  }));

  var dialog=SceneDialog("MECH-GZC · 机器人控制",root);
  controlWindow=dialog;
  dialog.Width=760;dialog.Height=730;
  controlTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};
  controlTimer.Tick+=(s,e)=>{
   if(controlConnected&&!controlBusy)ControlSend(new{action="state",read_tcp=robotPage.IsVisible&&window.WindowState!=WindowState.Minimized});
   if(robotPage.IsVisible)RefreshRobotReadback();
   ControlButtons();
  };
  dialog.Closed+=(s,e)=>{ControlStop();standardConnectPending=standardConnectFromDialog=false;controlTimer.Stop();controlWindow=null;};
  StationControlProfile();
  ControlButtons();
  controlTimer.Start();
  dialog.Show();
 }

 void BuildRobotAddressFields(Panel profile){
  var modelRow=new WrapPanel();
  modelRow.Children.Add(SLButton("选择机器人型号",ShowRobotModelCatalog));
  controlCatalogModel=SLText("");
  modelRow.Children.Add(controlCatalogModel);
  profile.Children.Add(modelRow);
  controlProtocolPicker=new ComboBox{Margin=new Thickness(0,0,0,8)};
  System.Windows.Automation.AutomationProperties.SetName(controlProtocolPicker,"控制柜接口");
  foreach(var info in RobotControlProtocols)
   controlProtocolPicker.Items.Add(new ComboBoxItem{Tag=info[0],Content=info[1]});
  profile.Children.Add(SLText("品牌与控制柜接口"));
  profile.Children.Add(controlProtocolPicker);

  var endpoints=new Grid();
  endpoints.ColumnDefinitions.Add(new ColumnDefinition());
  endpoints.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(128)});
  var ip=new StackPanel();
  var port=new StackPanel{Margin=new Thickness(12,0,0,0)};
  Grid.SetColumn(port,1);
  endpoints.Children.Add(ip);endpoints.Children.Add(port);
  controlHost=ControlField(ip,"控制柜 IP / 主机名","","RobotControlHost");
  controlPort=ControlField(port,"端口","10040","RobotControlPort");
  GzcNumericWheel.EnableInteger(controlPort,1,65535);
  profile.Children.Add(endpoints);
  controlIpFields=endpoints;
  var framing=new StackPanel();
  framing.Children.Add(SLText("终止符"));
  controlTerminator=new ComboBox{ItemsSource=new[]{"CR","LF","CRLF"},SelectedIndex=0,
   Width=128,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,2,0,8)};
  framing.Children.Add(controlTerminator);
  profile.Children.Add(framing);
  controlTerminatorFields=framing;
  var web=new StackPanel();controlUrlFields=web;profile.Children.Add(web);
  controlUrl=ControlField(web,"服务地址","","RobotControlUrl");
  var brand=new StackPanel();controlBrandFields=brand;profile.Children.Add(brand);
  controlBrand=ControlField(brand,"预期品牌（选填）","","RobotControlBrand");
  var auth=new Expander{Header="账号与认证",Margin=new Thickness(0,0,0,8)};
  var authBody=new StackPanel();
  controlUser=ControlField(authBody,"账号","","RobotControlUser");
  authBody.Children.Add(SLText("密码（仅用于当前连接）"));
  controlPassword=new PasswordBox{Margin=new Thickness(0,2,0,8),Padding=new Thickness(8),MinHeight=32};
  authBody.Children.Add(controlPassword);
  auth.Content=authBody;controlAuthFields=auth;profile.Children.Add(auth);
  controlConnectionHint=SLText("");
  profile.Children.Add(controlConnectionHint);
  controlProtocolPicker.SelectionChanged+=(s,e)=>{
   var selected=controlProtocolPicker.SelectedItem as ComboBoxItem;
   if(selected==null)return;
   SetRobotControlProtocol(Convert.ToString(selected.Tag));
   ControlConnectionFields();
   ControlOverrideButtons();
  };
  SelectRobotControlAdapter(controlAdapter);
 }

 void SelectRobotControlAdapter(string adapter){
  SetRobotControlProtocol(adapter);
  if(controlProtocolPicker==null)return;
  controlProtocolPicker.SelectedItem=controlProtocolPicker.Items.OfType<ComboBoxItem>()
   .FirstOrDefault(item=>Convert.ToString(item.Tag)==adapter);
  ControlConnectionFields();
 }

 StackPanel BuildRobotOperationFields(){
  var operations=new StackPanel();
  operations.Children.Add(SLText("运行控制",true));
  controlIdle=new TextBox{Text="10",Width=68,Padding=new Thickness(6)};
  GzcNumericWheel.Enable(controlIdle,1,.1);
  controlArm=ControlButton("解锁控制",()=>{
   if(controlUnlocked)ControlSend(new{action="lock"});
   else ControlSend(new{action="arm",seconds=Number(controlIdle.Text,"解锁时间")});
  });
  operations.Children.Add(ControlAlignedRow("空闲锁定（秒）",controlIdle,controlArm));
  controlOn=ControlButton("上伺服",()=>ControlApply("servo",true));
  controlOff=ControlButton("下伺服",()=>ControlApply("servo",false));
  operations.Children.Add(ControlAlignedRow("伺服电源",null,controlOn,controlOff));
  controlManualTitle=SLText("示教器手动速度档位",true);
  operations.Children.Add(controlManualTitle);
  controlLevels=new StackPanel();
  operations.Children.Add(controlLevels);
  controlAuto=new TextBox{Text="25",Width=80,Padding=new Thickness(6)};
  System.Windows.Automation.AutomationProperties.SetName(controlAuto,"机器人自动运行倍率");
  GzcNumericWheel.Enable(controlAuto,1,0);
  controlAutoApply=ControlButton("应用倍率",()=>ControlApply("auto_override",Number(controlAuto.Text,"自动倍率")));
  operations.Children.Add(ControlAlignedRow("控制柜倍率（%）",controlAuto,controlAutoApply));
  controlAutoReason=SLText("");
  operations.Children.Add(controlAutoReason);
  return operations;
 }
}
}
