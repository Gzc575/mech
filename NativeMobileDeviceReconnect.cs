using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace MechMindExportTool {
public partial class Tool {
 bool mobileReconnectBusy;
 object mobileReconnectState;

 string QueueMobileDeviceReconnect(Dictionary<string,object> command){
  RequireApplicationAccess();
  string device=Json.Str(command,"device");
  if(device!="io"&&device!="robot"&&device!="camera")throw new InvalidOperationException("未知的设备。");
  if(Json.Str(command,"context")!=(directConnected?MobileDirectContext:MobileContext()))
   throw new InvalidOperationException("工作站或设备来源已变化，请等待刷新。");
  if(mobileReconnectBusy||stationAutoBusy||stationInspectBusy)
   throw new InvalidOperationException("正在处理连接，请等待状态读回。");
  if(running||manualArmed||manualWritePending||sequenceRequestPending||directArmed||directPending||controlUnlocked||
   Json.Bool(controlLatestState,"running")||cameraAgentRequests.Count>0)
   throw new InvalidOperationException("当前正在执行操作或使能已开启，请结束后再重连。");
  string root=E<TextBox>("Solution").Text.Trim(), name=device=="io"?"IO":device=="robot"?"机器人":"相机";
  mobileReconnectBusy=true;
  mobileReconnectState=new{device,busy=true,message="正在重连 "+name+"…"};
  CompleteMobileDeviceReconnect(device,name,root,mobileEpoch);
  return "已请求重连 "+name+"，等待状态读回。";
 }

 async void CompleteMobileDeviceReconnect(string device,string name,string root,int epoch){
  Action guard=()=>{
   if(epoch!=mobileEpoch||!String.Equals(root,E<TextBox>("Solution").Text.Trim(),StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("连接请求已取消，手机服务或当前方案已变化。");
  };
  bool ok=false;
  string message;
  try{
   guard();
   switch(device){
    case "io":
     await ReconnectMobileIo(guard);
     break;
    case "robot":
     if(controlBusy&&controlPendingAction!="state")throw new InvalidOperationException("机器人控制器正在处理上一项操作。");
     if(stationRobotProfile==null)throw new InvalidOperationException("请先在电脑设置机器人连接。");
     if(RobotUsesWebEndpoint(Json.Str(stationRobotProfile,"adapter")))
      throw new InvalidOperationException("此协议需要账号认证，请在电脑重新连接。");
     ControlStop();
     await StationAutoRobot(stationInspection??new Dictionary<string,object>(),root);
     if(!controlConnected){
      string detail;
      stationAutoResults.TryGetValue("实体机器人",out detail);
      throw new InvalidOperationException(detail??"机器人未返回状态。");
     }
     break;
    default:
     if(String.IsNullOrWhiteSpace(sceneIp))throw new InvalidOperationException("请先在电脑选择相机工程。");
     if(cameraAgentStart!=null&&!cameraAgentStart.Task.IsCompleted)
      throw new InvalidOperationException("相机仍在连接，请等待。");
     CameraStop();
     await CameraEnsureConnected();
     break;
   }
   guard();
   ok=true;
   message=name+" 已连接 · 状态已读回";
  }catch(Exception error){
   message=name+" · "+error.GetBaseException().Message;
  }
  mobileReconnectBusy=false;
  if(epoch==mobileEpoch){
   mobileReconnectState=new{device,busy=false,ok,message};
   MobileSnapshot();
  }else mobileReconnectState=null;
 }

 async Task ReconnectMobileIo(Action guard){
  if(directConnected||directBusy||I<TabControl>("Tabs").SelectedItem==directIoTab){
   if(directBusy)throw new InvalidOperationException("IO 直连正在连接，请等待。");
   var target=DirectMobileReconnectTarget();
   if(directConnected){
    DirectSend(new{action="disconnect"});
    if(!await StationWait(()=>!directConnected&&!directBusy,5))
     throw new InvalidOperationException("旧 IO 连接尚未释放。");
   }
   guard();
   if(target!=DirectMobileReconnectTarget())throw new InvalidOperationException("IO 直连配置已变化。");
   ConnectDirectIo();
   if(!await StationWait(()=>!directBusy,15)||!directConnected||!directHealthy&&!directIdentityOnly)
    throw new InvalidOperationException(directStatus.Text);
   return;
  }
  if(connectionIoPending)throw new InvalidOperationException("IO 正在连接，请等待。");
  string config=I<TextBox>("ConfigPath").Text,mapping=I<TextBox>("MappingPath").Text;
  if(!File.Exists(config))throw new InvalidOperationException("请先在电脑选择本工作站的 PLC 配置。");
  if(connected){
   Send(new{action="disconnect"});
   if(!await StationWait(()=>!connected,5))throw new InvalidOperationException("旧 IO 连接尚未释放。");
  }
  guard();
  if(config!=I<TextBox>("ConfigPath").Text||mapping!=I<TextBox>("MappingPath").Text)
   throw new InvalidOperationException("IO 配置已变化。");
  I<Button>("Connect").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
  if(!await StationWait(()=>connected&&ioHealthy||connectionIoError.Length>0,18)||!connected||!ioHealthy)
   throw new InvalidOperationException(connectionIoError.Length>0?connectionIoError:"IO 状态读回超时，请检查电脑诊断。");
 }

 string DirectMobileReconnectTarget(){
  return Json.Write(new{device=directDevice.SelectedIndex,host=directHost.Text,config=directConfig.Text,
   read=directReadPort.Text,write=directCommandPort.Text,suite=Suite});
 }
}}
