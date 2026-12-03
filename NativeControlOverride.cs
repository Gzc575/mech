using System;using System.Collections.Generic;using System.Globalization;using System.IO;using System.Linq;using System.Windows;using System.Windows.Controls;
namespace MechMindExportTool {public partial class Tool {
 Dictionary<string,object> controlOverrideRoute;CheckBox controlOverrideUse,controlOverrideExclusive;Button controlOverrideLoad,controlOverrideVerify,controlOverrideInitialize;StackPanel controlOverrideArea;TextBlock controlOverrideInfo,controlOverrideStatus;TextBox controlOverrideInitial;
 FrameworkElement ControlOverridePanel(){
  controlOverrideArea=new StackPanel();controlOverrideArea.Children.Add(SLText("安川 · 实际倍率专用通道",true));
  controlOverrideUse=new CheckBox{Content="使用已审阅的倍率通道",Margin=new Thickness(0,6,0,8)};controlOverrideArea.Children.Add(controlOverrideUse);
  controlOverrideInfo=SLText("先载入本站通道配置。连接和核对均为只读；不会替你修改控制柜。");controlOverrideArea.Children.Add(controlOverrideInfo);
  controlOverrideExclusive=new CheckBox{Content="确认：该网络输入字节专用于倍率，没有其他写入方",Margin=new Thickness(0,6,0,8)};controlOverrideArea.Children.Add(controlOverrideExclusive);
  var actions=new WrapPanel();controlOverrideLoad=ControlButton("载入倍率通道配置",ControlOverrideLoadRoute);controlOverrideVerify=ControlButton("核对倍率通道（只读）",()=>{controlMessage.Text="正在下载参数和 IO 程序核对，约需 40 秒；期间不发送控制命令。";controlUnlocked=false;ControlSend(new{action="verify_override",session=controlSession});});actions.Children.Add(controlOverrideLoad);actions.Children.Add(controlOverrideVerify);actions.Children.Add(ControlButton("查看控制柜改动",ControlOverrideShowReview));controlOverrideArea.Children.Add(actions);
  controlOverrideInitial=new TextBox{Text="",Padding=new Thickness(6)};System.Windows.Automation.AutomationProperties.SetName(controlOverrideInitial,"初始倍率，1到255，需明确填写");GzcNumericWheel.EnableInteger(controlOverrideInitial,1,255);
  controlOverrideInitialize=ControlButton("初始化通道",()=>ControlApply("override_initialize",Number(controlOverrideInitial.Text,"初始倍率")));controlOverrideArea.Children.Add(ControlAlignedRow("初始倍率（%）",controlOverrideInitial,controlOverrideInitialize));
  controlOverrideStatus=SLText("断网/关闭软件：保持控制柜现有倍率，不自动清零或恢复 100%。重连只读取，点击应用才写入。");controlOverrideArea.Children.Add(controlOverrideStatus);ControlOverrideLoadProfile(controlOverrideRoute);ControlOverrideButtons();return controlOverrideArea;
 }
 void ControlOverrideLoadRoute(){
  if(controlConnected||controlBusy)throw new Exception("请先断开当前连接，再更换倍率通道配置。");
  var picker=new Microsoft.Win32.OpenFileDialog{Filter="倍率通道配置|*.json",CheckFileExists=true};if(picker.ShowDialog(controlWindow)!=true)return;
  var route=Json.Read(File.ReadAllText(picker.FileName));if(Json.Str(route,"format")!="gzc.yrc-override-route.v1")throw new Exception("不是 MECH-GZC 倍率通道配置。");ControlOverrideLoadProfile(route);
  if(String.IsNullOrWhiteSpace(controlHost.Text))controlHost.Text=Json.Str(route,"expected_host");controlMessage.Text="已载入通道。控制柜改好后，连接并点击只读核对；不会自动应用倍率。";
 }
 void ControlOverrideLoadProfile(Dictionary<string,object> route){
  controlOverrideRoute=route;
  if(controlOverrideUse==null)return;
  controlOverrideUse.IsChecked=route!=null&&Json.Bool(route,"enabled");controlOverrideExclusive.IsChecked=route!=null&&Json.Bool(route,"exclusive_confirmed");
  controlOverrideInfo.Text=route==null?"未载入本站通道配置。普通连接仍可读取机器人状态。":"绑定机器人："+Json.Str(route,"expected_host")+" · 网络字节 "+Json.Num(route,"network_group")+" → 通用输入组 IG#"+Json.Num(route,"input_group")+"\n每次连接后重新核对控制柜参数与已审阅梯形图指纹，核对不通过会列出具体原因。";
 }
 void ControlOverrideAddProfile(Dictionary<string,object> profile){
  if(controlAdapter!="yaskawa_hses"||controlOverrideRoute==null)return;
  var route=new Dictionary<string,object>(controlOverrideRoute);route["enabled"]=controlOverrideUse.IsChecked==true;route["exclusive_confirmed"]=controlOverrideExclusive.IsChecked==true;profile["override_route"]=route;
 }
 void ControlOverrideButtons(){
  if(controlOverrideArea==null)return;
  bool yaskawa=controlAdapter=="yaskawa_hses";controlOverrideArea.Visibility=yaskawa?Visibility.Visible:Visibility.Collapsed;
  bool editable=!controlBusy&&!controlConnected;controlOverrideLoad.IsEnabled=editable;controlOverrideUse.IsEnabled=editable&&controlOverrideRoute!=null;controlOverrideExclusive.IsEnabled=editable&&controlOverrideRoute!=null;
  controlOverrideVerify.IsEnabled=yaskawa&&controlConnected&&!controlBusy&&controlQueuedCommand==null&&controlOverrideUse.IsChecked==true;
  if(controlOverrideInitialize!=null)controlOverrideInitialize.IsEnabled=controlConnected&&controlUnlocked&&!controlBusy&&ControlSupported("override_initialize")&&Json.Str(controlLatestState,"mode")=="TEACH"&&Json.Value(controlLatestState,"servo") is bool&&!Json.Bool(controlLatestState,"servo")&&Json.Value(controlLatestState,"running") is bool&&!Json.Bool(controlLatestState,"running");
 }
 void ControlOverrideEvent(Dictionary<string,object> data){
  if(Json.Value(data,"capabilities") is Dictionary<string,object>){controlCaps=Json.Value(data,"capabilities") as Dictionary<string,object>;ControlDrawCapabilities();}
  if(Json.Str(data,"action")!="verify_override")return;
  if(Json.Str(data,"event")=="error"){controlOverrideStatus.Text="核对失败："+Json.Str(data,"message")+"。倍率写入保持锁定。";return;}
  controlUnlocked=false;var audit=Json.Value(data,"override_audit") as Dictionary<string,object>;if(audit==null)return;
  var issues=Json.Value(audit,"issues") as System.Collections.IEnumerable;var list=issues==null?new string[0]:issues.Cast<object>().Select(x=>Convert.ToString(x)).ToArray();
  string result=Json.Bool(audit,"verified")?"参数和梯形图指纹核对通过。解锁后可明确应用倍率；实际运行效果待现场验证。":Json.Bool(audit,"can_initialize")?"映射与输入组已核对，S2C701 尚未开启。可在示教、伺服关闭时明确初始化通道，再在示教器启用功能并重新核对。":"通道未通过核对：\n"+String.Join("\n",list);
  controlOverrideStatus.Text=result;controlMessage.Text=result;
 }
 void ControlOverrideDisconnected(){if(controlOverrideStatus!=null)controlOverrideStatus.Text="尚未在本次连接核对通道。断网/关闭不发复位命令；重连不重发历史倍率。";}
 string ControlOverrideReadback(Dictionary<string,object> state){
  var channel=Json.Value(state,"override_channel") as Dictionary<string,object>;if(channel==null)return "";
  return "\n网络字节："+Json.Str(channel,"network_value")+" · 通用输入组："+Json.Str(channel,"input_value")+(Json.Bool(channel,"consistent")?" · 一致":" · 尚未一致")+(Json.Bool(channel,"verified")?" · 配置已核对":" · 配置未核对")+"\n以上为倍率输入通道读回；不代替实际运行速度验证。";
 }
 void ControlOverrideShowReview(){
  string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"实际倍率接入","控制柜改动先看这里.txt");
  if(!File.Exists(path))throw new Exception("当前包未包含控制柜改动说明，请使用完整新版目录。");
  var text=new TextBox{Text=File.ReadAllText(path),IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MinWidth=520,Height=560};var body=new StackPanel();body.Children.Add(text);var dialog=SceneDialog("控制柜改动 · 仅供审阅",body);dialog.Width=820;dialog.Height=720;dialog.Show();
 }
}}
