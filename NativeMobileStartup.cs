using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
namespace MechMindExportTool {public partial class Tool {
 bool mobileAutoStart=true,mobileStartupAllowed;
 Button mobileLauncher;
 string MobileServicePath {get{return Path.Combine(settingsFolder,"mobile_service.json");}}
 string MobilePython(){string installed=Path.Combine(Suite,"Communication Component","python","python.exe");return File.Exists(installed)?installed:ExportPython();}
 void MobileLoadService(){
  if(!File.Exists(MobileServicePath))return;
  try{var data=Json.Read(File.ReadAllText(MobileServicePath));mobileAutoStart=Json.Bool(data,"automatic",true);int port=(int)Json.Num(data,"port",mobilePort);if(port>=1&&port<=65535)mobilePort=port;}
  catch{mobileLast="手机自动开启设置无法读取，暂按默认开启；可在手机控制中重新设置。";}
 }
 void MobileSaveService(){StationWrite(MobileServicePath,new{automatic=mobileAutoStart,port=mobilePort});}
 CheckBox MobileAutomaticOption(){
  var option=new CheckBox{Content="启动软件时自动开启手机服务",IsChecked=mobileStartupAllowed&&mobileAutoStart,Visibility=mobileStartupAllowed?Visibility.Visible:Visibility.Collapsed,Margin=new Thickness(6,8,6,10)};
  option.Click+=(s,e)=>{mobileAutoStart=option.IsChecked==true;MobileSaveService();if(mobileAutoStart)MobileQueueAutomatic();};
  return option;
 }
 void MobileQueueAutomatic(){
  if(!mobileStartupAllowed||!mobileAutoStart||mobileWorker!=null||!window.IsLoaded||closing)return;
  window.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
   if(!mobileAutoStart||mobileWorker!=null||closing)return;
   try{MobileStart();}catch(Exception ex){mobileLast="手机服务自动开启失败："+ex.GetBaseException().Message;MobilePanelState();}
  }));
 }
 void MobileLauncherState(){
  if(mobileLauncher==null)return;
  mobileLauncher.Content=mobileReady?"手机 · 已开启":mobileWorker!=null?"手机 · 开启中":"手机 · 未开启";
  mobileLauncher.ToolTip=mobileLast+"\n点击查看地址、自动开启开关和额外固定密码。";
 }
}}
