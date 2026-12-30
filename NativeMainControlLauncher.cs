using System;
using System.Diagnostics;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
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
  actions.Children.Add(SizeStationAction(SLButton("重新识别",RefreshMainControlProgram)));
  mainControlAuto=new CheckBox{Content="自动识别",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,0,0,0)};
  mainControlAuto.Click+=(s,e)=>{
   try{
    string saved=ReadMainControlProgram(true);
    if(mainControlAuto.IsChecked!=true&&!File.Exists(saved)){mainControlAuto.IsChecked=true;ChooseMainControlProgram();return;}
    StationWrite(MainControlProgramFile,new{path=saved,mode=mainControlAuto.IsChecked==true?"auto":"manual"});
    RefreshMainControlProgram();
   }catch(Exception ex){RefreshMainControlProgram();Message(ex.GetBaseException().Message);}
  };
  actions.Children.Add(mainControlAuto);
  panel.Children.Add(actions);
  RefreshMainControlProgram();
  return panel;
 }

 string ReadMainControlProgram(bool includeSaved=false){
  if(!File.Exists(MainControlProgramFile))return "";
  var entry=Json.Read(File.ReadAllText(MainControlProgramFile));
  return !includeSaved&&Json.Str(entry,"mode")=="auto"?"":Json.Str(entry,"path");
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

 string detectedMainControl;
 int mainControlRevision;
 CheckBox mainControlAuto;

 static readonly StringComparer ControlPaths=StringComparer.OrdinalIgnoreCase;

 static string ChildControlPath(string parent,string name){
  if(String.IsNullOrWhiteSpace(name)||name=="."||name==".."||name.Trim()!=name||name.EndsWith(".")||
     name.IndexOfAny(Path.GetInvalidFileNameChars())>=0)throw new InvalidDataException("方案或部署标识无效");
  return Path.Combine(parent,name);
 }

 static string ControlValue(string file,string key){
  if(!File.Exists(file))return "";
  if(new FileInfo(file).Length>16777216)throw new InvalidDataException("配置过大，请手动核对 "+Path.GetFileName(file));
  return Json.Str(Json.Read(File.ReadAllText(file)),key)??"";
 }

 static string ControlDetails(string full){
  string folder=Path.GetDirectoryName(full),name=Path.GetFileName(full);
  if(ControlPaths.Equals(name,"StationRobotHost.exe")){
   string file=Path.Combine(folder,"config","plc_io_config.json");
   if(!File.Exists(file))return "未找到 PLC 配置";
   var config=Json.Read(File.ReadAllText(file));
   return "PLC 配置 · "+Json.Str(config,"ip")+" · "+Json.Str(config,"plc_type")+" · 未核对连接";
  }
  if(!ControlPaths.Equals(name,"mmind_station.exe"))return "";
  string data=Path.Combine(folder,"data");
  string skeleton=ControlValue(Path.Combine(data,"active-solution.json"),"skeletonName");
  string info="磁盘方案 · "+(skeleton.Length==0?"未登记":skeleton);
  if(skeleton.Length>0){
   string root=ChildControlPath(data,skeleton);
   string id=ControlValue(Path.Combine(root,"active-deployment.json"),"deploymentId");
   if(id.Length==0)info+="   /   未选择部署";
   else{
    string file=Path.Combine(ChildControlPath(Path.Combine(root,"deployments"),id),"deployment.json");
    var record=File.Exists(file)&&new FileInfo(file).Length<=16777216?Json.Read(File.ReadAllText(file)):null;
    string actual=record==null?"":Json.Str(record,"id");
    if(!String.Equals(actual,id,StringComparison.Ordinal))info+="   /   部署文件缺失或编号不符";
    else{
     string label=Json.Str(record,"name")??"";
     info+="   /   部署 · "+(label.Length==0?id:label+" · "+id);
    }
   }
  }
  string entry=StationRobotEntry(folder);
  if(entry.Length>0&&!File.Exists(entry))info+="\nStationRobot 启动路径失效 · "+entry;
  return info;
 }

 static string StationRobotEntry(string folder){
  string ini=Path.Combine(folder,"station.ini");
  if(File.Exists(ini)){
   bool programs=false;
   foreach(string line in File.ReadLines(ini)){
    string item=line.Trim();
    if(item.StartsWith("["))programs=ControlPaths.Equals(item,"[programPaths]");
    int eq=item.IndexOf('=');
    if(!programs||eq<1||!ControlPaths.Equals(item.Substring(0,eq).Trim(),"stationRobot"))continue;
    string target=item.Substring(eq+1).Trim().Trim('"');
    return target.Length==0?"":Path.GetFullPath(Path.Combine(folder,target));
   }
  }
  return "";
 }

 static string[] RunningControls(){
  var list=new List<string>();
  foreach(string name in new[]{"mmind_station","StationRobotHost"})
   foreach(var proc in Process.GetProcessesByName(name))using(proc){
    try{list.Add(proc.MainModule.FileName);}
    catch(System.ComponentModel.Win32Exception){list.Add("");}
    catch(InvalidOperationException){list.Add("");}
   }
  return list.ToArray();
 }

 static string ResolveControl(string manual,string[] running,string[] roots,out string note){
  if(!String.IsNullOrWhiteSpace(manual)){
   note="手动指定";
   return manual;
  }
  if(running.Any(String.IsNullOrEmpty)){note="主控进程路径不可读，请手动指定";return "";}
  var found=running.Where(p=>ControlPaths.Equals(Path.GetFileName(p),"mmind_station.exe")).ToList();
  if(found.Count==0)found.AddRange(running);
  if(found.Count==0){
   foreach(string root in roots){
    foreach(string dir in new[]{"mech-station","mmind-station","StationRobot_native"}){
     string p=Path.Combine(root,dir,dir=="StationRobot_native"?"StationRobotHost.exe":"mmind_station.exe");
     if(File.Exists(p)&&!found.Contains(p,ControlPaths))found.Add(p);
    }
   }
  }
  if(found.Count==0){note="未找到本机主控，请选择程序或快捷方式。";return "";}
  if(found.Count>1){note="检测到多个候选，请手动选择。\n"+String.Join("\n",found);return "";}
  note=running.Length>0?"已识别进程":"已找到文件";
  return found[0];
 }

 sealed class MainControlSnapshot {
  public string Path,Text;
  public bool Automatic,CanOpen;
 }

 MainControlSnapshot InspectMainControl(){
  var result=new MainControlSnapshot();
  string manual=ReadMainControlProgram();
  result.Automatic=String.IsNullOrWhiteSpace(manual);
  var roots=new List<string>();
  string desktop=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
  if(!String.IsNullOrWhiteSpace(desktop))roots.Add(desktop);
  if(result.Automatic)foreach(var drive in DriveInfo.GetDrives()){
   try{if((drive.DriveType==DriveType.Fixed||drive.DriveType==DriveType.Removable)&&drive.IsReady)roots.Add(drive.Name);}
   catch(IOException){}
  }
  var running=RunningControls();
  string note;
  string path=ResolveControl(manual,running,roots.ToArray(),out note);
  result.Text=note;result.Path=path;
  if(String.IsNullOrEmpty(path))return result;
  if(!File.Exists(path)){result.Text="指定入口已失效 · "+path+"\n请选择新程序，或切回自动识别。";return result;}
  string full=CheckMainControlProgram(path);
  bool active=running.Contains(full,ControlPaths);
  string version=Path.GetExtension(full).Equals(".lnk",StringComparison.OrdinalIgnoreCase)?"快捷方式":FileVersionInfo.GetVersionInfo(full).FileVersion;
  result.Text=note+" · "+Path.GetFileName(full)+(active?" · 进程运行中":"")+(String.IsNullOrWhiteSpace(version)?"":" · "+version);
  if(result.Automatic)result.Text+="\n"+full;
  result.CanOpen=!active;
  try{
   string detail=ControlDetails(full);
   if(detail.Length>0)result.Text+="\n"+detail;
  }catch(Exception e){result.Text+="\n配置读取失败 · "+e.GetBaseException().Message;}
  return result;
 }

 async void RefreshMainControlProgram(){
  if(mainControlProgramInfo==null)return;
  int stamp=++mainControlRevision;
  mainControlOpen.IsEnabled=false;
  detectedMainControl=null;
  mainControlProgramInfo.ToolTip=null;
  mainControlProgramInfo.Text="正在识别本机主控…";
  try{
   var snapshot=await Task.Run(()=>InspectMainControl());
   if(stamp!=mainControlRevision)return;
   mainControlAuto.IsChecked=snapshot.Automatic;
   mainControlProgramInfo.Text=snapshot.Text;
   mainControlProgramInfo.ToolTip=snapshot.Path;
   detectedMainControl=snapshot.Path;
   mainControlOpen.IsEnabled=snapshot.CanOpen;
  }catch(Exception error){if(stamp==mainControlRevision)mainControlProgramInfo.Text=error.GetBaseException().Message;}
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
   string path=CheckMainControlProgram(detectedMainControl);
   if(RunningControls().Contains(path,ControlPaths)){RefreshMainControlProgram();return;}
   if(mainControlAuto.IsChecked==true&&MessageBox.Show(window,"打开自动识别的主控？\n"+path,"核对程序路径",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
   Process.Start(new ProcessStartInfo(path){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(path)});
  }catch(Exception error){RefreshMainControlProgram();Message(error.GetBaseException().Message);}
 }
}
}
