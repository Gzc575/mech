using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace MechMindExportTool {
public partial class Tool {
 TextBlock mainControlProgramInfo;
 Button mainControlOpen;
 string MainControlProgramFile {get{return Path.Combine(settingsFolder,"main_control_program.json");}}

 StackPanel BuildMainControlLauncher(){
  var panel=new StackPanel();
  panel.Children.Add(SLText("现场主控程序",true));
  mainControlProgramInfo=SLText("");
  mainControlProgramInfo.TextWrapping=TextWrapping.Wrap;
  panel.Children.Add(mainControlProgramInfo);
  var actions=new WrapPanel();
  mainControlOpen=SizeStationAction(SLButton("打开主控",OpenConfiguredMainControl,true));
  actions.Children.Add(mainControlOpen);
  actions.Children.Add(SizeStationAction(SLButton("选择或更换程序",ChooseMainControlProgram)));
  panel.Children.Add(actions);
  RefreshMainControlProgram();
  return panel;
 }

 string ReadMainControlProgram(){
  if(!File.Exists(MainControlProgramFile))return "";
  return Json.Str(Json.Read(File.ReadAllText(MainControlProgramFile)),"path");
 }

 static string CheckMainControlProgram(string path){
  if(String.IsNullOrWhiteSpace(path))throw new InvalidOperationException("请先选择本机使用的主控程序或快捷方式。");
  string full=Path.GetFullPath(path);
  string ext=Path.GetExtension(full);
  if(!ext.Equals(".exe",StringComparison.OrdinalIgnoreCase)&&!ext.Equals(".lnk",StringComparison.OrdinalIgnoreCase))
   throw new InvalidOperationException("请选择 .exe 程序或 .lnk 快捷方式。");
  if(!File.Exists(full))throw new FileNotFoundException("找不到所选主控入口。版本或安装目录变更后，请重新选择。",full);
  return full;
 }

 void RefreshMainControlProgram(){
  if(mainControlProgramInfo==null)return;
  mainControlOpen.IsEnabled=false;
  mainControlProgramInfo.ToolTip=null;
  try{
   string path=ReadMainControlProgram();
   if(String.IsNullOrWhiteSpace(path)){
    mainControlProgramInfo.Text="未配置。请选择这台工控机使用的主控程序或快捷方式。";
    return;
   }
   mainControlProgramInfo.ToolTip=path;
   string full=CheckMainControlProgram(path);
   string note;
   if(Path.GetExtension(full).Equals(".lnk",StringComparison.OrdinalIgnoreCase))
    note="按快捷方式当前指向打开";
   else{
    string version=FileVersionInfo.GetVersionInfo(full).FileVersion;
    note=String.IsNullOrWhiteSpace(version)?"文件未提供版本号":"文件版本 "+version;
   }
   mainControlProgramInfo.Text=Path.GetFileName(full)+" · "+note;
   mainControlOpen.IsEnabled=true;
  }catch(Exception error){mainControlProgramInfo.Text=error.GetBaseException().Message;}
 }

 void ChooseMainControlProgram(){
  var picker=new Microsoft.Win32.OpenFileDialog{
   Title="选择这台工控机的主控入口",
   Filter="主控程序或快捷方式 (*.exe;*.lnk)|*.exe;*.lnk",
   CheckFileExists=true,
   DereferenceLinks=false
  };
  if(picker.ShowDialog(window)!=true)return;
  try{
   string path=CheckMainControlProgram(picker.FileName);
   StationWrite(MainControlProgramFile,new{path=path});
   RefreshMainControlProgram();
  }catch(Exception error){Message(error.GetBaseException().Message);}
 }

 void OpenConfiguredMainControl(){
  try{
   string path=CheckMainControlProgram(ReadMainControlProgram());
   Process.Start(new ProcessStartInfo(path){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(path)});
  }catch(Exception error){RefreshMainControlProgram();Message(error.GetBaseException().Message);}
 }
}
}
