using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
namespace MechMindExportTool {public partial class Tool {
 bool mobileAutoStart,mobileStartupAllowed;
 Button mobileLauncher;
 string MobileServicePath {get{return Path.Combine(settingsFolder,"mobile_service.json");}}
 string MobilePython(){string installed=Path.Combine(Suite,"Communication Component","python","python.exe");return File.Exists(installed)?installed:ExportPython();}
 void MobileLoadService(){
  if(!File.Exists(MobileServicePath))return;
  try{var data=Json.Read(File.ReadAllText(MobileServicePath));mobileAutoStart=Json.Bool(data,"automatic",false);int port=(int)Json.Num(data,"port",mobilePort);if(port>=1&&port<=65535)mobilePort=port;}
  catch{mobileLast="手机自动开启设置无法读取。";}
 }
 void MobileSaveService(){StationWrite(MobileServicePath,new{automatic=mobileAutoStart,port=mobilePort});}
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
  mobileLauncher.ToolTip=mobileLast+"\n查看手机服务";
 }
}}
