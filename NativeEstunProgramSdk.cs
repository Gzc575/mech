using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace MechMindExportTool {
public partial class Tool {
 Window estunProgramWindow;

 void ShowEstunProgramSdk(){ShowEstunProgramSdk(null);}
 void ShowEstunProgramSdk(ContentControl inline){
  if(inline!=null&&inline.Content!=null){inline.Visibility=Visibility.Visible;UpdateStandardProgramWorkspace();return;}
  if(estunProgramWindow!=null){estunProgramWindow.Activate();return;}
  Func<Window> owner=()=>estunProgramWindow??window;
  var panel=new StackPanel();
  var sdk=SLField(panel,"官方 ESTUN API 库","");
  sdk.IsReadOnly=true;
  int sdkButtonIndex=panel.Children.Count;
  var address=SLField(panel,"控制器 IPv4","");
  var project=SLField(panel,"柜内工程名","");
  var program=SLField(panel,"柜内程序名","");
  panel.Children.Add(SLText("SDK 读取程序名和执行行，可加载柜内已有程序并单步或运行。正文读取和上传需要厂家部署接口。"));
  var status=SLText("");
  status.TextWrapping=TextWrapping.Wrap;
  var fault=SLText("");
  fault.TextWrapping=TextWrapping.Wrap;
  Action<string,string,int,double[],int,int> updatePreview;
  Func<int> waitPort;
  var preview=EstunLocalPreview(out updatePreview,out waitPort);
  bool busy=false,sdkVerified=false;
  Button read=null,load=null,pick=null,step=null,start=null,pause=null,stop=null;
  Dictionary<string,object> sdkCaps=null,latest=null;
  DateTime lastRead=DateTime.MinValue;
  string sampledAddress="";
  bool traceGap=true;
  DateTime armedUntil=DateTime.MinValue;
  Action refresh=()=>{
   pick.IsEnabled=address.IsEnabled=project.IsEnabled=program.IsEnabled=!busy;
   bool ready=!busy&&sdkVerified&&address.Text.Trim().Length>0;
   read.IsEnabled=ready;
   load.IsEnabled=ready&&project.Text.Trim().Length>0&&program.Text.Trim().Length>0;
   bool same=ready&&address.Text.Trim()==sampledAddress;
   int state=(int)Json.Num(latest,"run_status");
   bool executable=same&&Json.Bool(sdkCaps,"can_run")&&latest!=null&&latest.ContainsKey("line")&&
    Json.Num(latest,"line")>=0&&(state==2||state==3)&&(DateTime.UtcNow-lastRead).TotalSeconds<8;
   bool canChangeMode=Json.Bool(sdkCaps,"can_change_run_mode");
   step.IsEnabled=executable&&(Json.Num(latest,"run_mode")==1||canChangeMode);
   start.IsEnabled=executable&&(Json.Num(latest,"run_mode")==2||canChangeMode);
   pause.IsEnabled=same&&Json.Bool(sdkCaps,"can_pause");
   stop.IsEnabled=same&&Json.Bool(sdkCaps,"can_stop");
  };
  pick=SLButton("选择 SDK",async ()=>{
   var dialog=new Microsoft.Win32.OpenFileDialog{
    Filter="ESTUN API (x32 或 x64)|EstunApiFroPublic-vc140-x32.dll;EstunApiFroPublic-vc140-x64.dll",
    CheckFileExists=true
   };
   if(dialog.ShowDialog(owner())!=true)return;
   busy=true;
   sdkVerified=false;
   latest=null;
   sampledAddress="";
   armedUntil=DateTime.MinValue;
   sdk.Text=dialog.FileName;
   refresh();
   status.Text="正在检查 SDK 接口…";
   try{
    var result=await RunEstunProgramSdk(sdk.Text,"inspect","","","",-1,0);
    sdkCaps=result;
    sdkVerified=true;
    status.Text="SDK 接口检查通过 · "+Json.Str(result,"architecture")+" · 可填写地址连接控制器";
   }catch(Exception error){status.Text=error.GetBaseException().Message;}
   finally{busy=false;refresh();}
  });
  panel.Children.Insert(sdkButtonIndex,pick);
  Func<string,bool,Task> run=async (action,automatic)=>{
   if(busy)return;
   bool loading=action=="load",executing=action=="step"||action=="run";
   try{
    if(action!="read")RequireApplicationAccess();
    string targetProject=project.Text.Trim(),targetProgram=program.Text.Trim();
    int line=-1;
    if(executing){
     targetProject=Json.Str(latest,"project");
     targetProgram=Json.Str(latest,"program");
     line=(int)Json.Num(latest,"line");
     bool changeMode=Json.Num(latest,"run_mode")!=(action=="step"?1:2);
     if((DateTime.UtcNow>=armedUntil||changeMode)&&MessageBox.Show(owner(),
      (changeMode?"将切换控制器执行模式。\n":"")+
      "将执行柜内程序 "+targetProject+" / "+targetProgram+"，从控制器第 "+line+" 行执行。实体机器人会移动。",
      "确认实机执行",MessageBoxButton.OKCancel,MessageBoxImage.Warning)!=MessageBoxResult.OK)return;
    }
    if((loading||executing)&&(Regex.IsMatch(targetProject,"[\\\\/\"\\p{C}]")||Regex.IsMatch(targetProgram,"[\\\\/\"\\p{C}]")))
     throw new InvalidOperationException("请输入柜内工程和程序名称。");
    busy=true;
    refresh();
    if(!automatic)status.Text=loading?"正在加载柜内程序…":executing?"正在发送执行请求…":"正在读取控制器…";
    int di=action=="read"&&latest!=null&&latest.ContainsKey("line")&&Json.Bool(sdkCaps,"can_read_di")?waitPort():0;
    if(di>0){
     line=(int)Json.Num(latest,"line");
     targetProject=Json.Str(latest,"project");
     targetProgram=Json.Str(latest,"program");
    }
    var result=await RunEstunProgramSdk(sdk.Text,action,address.Text.Trim(),targetProject,targetProgram,line,di);
    if(executing)armedUntil=DateTime.UtcNow.AddSeconds(10);
    if(loading)armedUntil=DateTime.MinValue;
    latest=result;
    sampledAddress=address.Text.Trim();
    lastRead=DateTime.UtcNow;
    string currentProject=Json.Str(result,"project"),currentProgram=Json.Str(result,"program");
    string[] states={"未知","运行","暂停","停止","错误"};
    int state=(int)Json.Num(result,"run_status");
    status.Text=(Json.Bool(result,"loaded_verified")?"已加载并核对名称":"当前加载")+
     " · "+currentProject+" / "+currentProgram+" · "+(state>=1&&state<=4?states[state]:states[0]);
    if(result.ContainsKey("line")&&Json.Num(result,"line")>=0)
     status.Text+=" · 行 "+Json.Num(result,"line");
    string executingName=Json.Str(result,"executing_program");
    if(executingName.Length>0&&executingName!=currentProgram)status.Text+=" · 执行 "+executingName;
    if(inline!=null){
     string name=executingName.Length>0?executingName:currentProgram;
     var xyz=Numbers(Json.Value(result,"world_tcp_xyz"));
     var sample=new Dictionary<string,object>{{"execution",state==1?"running":state==3?"stopped":state==2?"实机暂停":state==4?"报警":"状态未知"}};
     if(result.ContainsKey("line"))sample["progpointer"]=new Dictionary<string,object>{{"module",name},{"line",Json.Num(result,"line")}};
     if(xyz.Length==3)sample["actual_pose"]=new Dictionary<string,object>{{"xyz_mm",xyz},{"frame","埃斯顿 World · 当前工具"}};
     StandardTeachingActual(sampledAddress+"|"+currentProject+"|"+currentProgram,sample,traceGap);
     traceGap=xyz.Length!=3;
    }
    updatePreview(currentProject,executingName.Length>0?executingName:currentProgram,
     result.ContainsKey("line")?(int)Json.Num(result,"line"):-1,Numbers(Json.Value(result,"world_tcp_xyz")),
     (int)Json.Num(result,"di_index"),result.ContainsKey("di_value")?(int)Json.Num(result,"di_value"):-1);
    int mode=(int)Json.Num(result,"run_mode");
    if(mode==1||mode==2)status.Text+=mode==1?" · 单步模式":" · 连续模式";
    if(result.ContainsKey("alarm_code")&&Json.Num(result,"alarm_code")!=0){
     if(!Equals(fault.Tag,Json.Value(result,"alarm_code"))){
      fault.Tag=Json.Value(result,"alarm_code");
      fault.Text="报警 "+Json.Num(result,"alarm_code")+" · "+DateTime.Now.ToString("HH:mm:ss")+" · "+
       (executingName.Length>0?executingName:currentProgram)+
       (result.ContainsKey("line")&&Json.Num(result,"line")>=0?" / 行 "+Json.Num(result,"line"):"");
      var faultPose=Numbers(Json.Value(result,"world_tcp_xyz"));
      if(faultPose.Length==3)fault.Text+="\nTCP 世界 XYZ (mm) · "+
       String.Join(" / ",System.Linq.Enumerable.Select(faultPose,value=>value.ToString("0.###")));
     }
    }else fault.Tag=null;
   }catch(Exception error){
    if(inline!=null)StandardTeachingActual(sampledAddress+"|"+project.Text.Trim()+"|"+program.Text.Trim(),null,true);
    traceGap=true;
    latest=null;armedUntil=DateTime.MinValue;
    status.Text=error.GetBaseException().Message;
   }
   finally{busy=false;refresh();}
  };
  var actions=new WrapPanel();
  read=SLButton("读取程序名与行号",async ()=>await run("read",false));
  load=SLButton("加载柜内程序并核验",async ()=>await run("load",false));
  actions.Children.Add(read);
  actions.Children.Add(load);
  panel.Children.Add(actions);
  var execution=new WrapPanel();
  step=SLButton("单步",async ()=>await run("step",false));
  start=SLButton("运行",async ()=>await run("run",false),true);
  pause=SLButton("暂停",async ()=>await run("pause",false));
  stop=SLButton("停止程序",async ()=>await run("stop",false));
  foreach(var button in new[]{step,start,pause,stop})execution.Children.Add(button);
  panel.Children.Add(execution);
  panel.Children.Add(status);
  panel.Children.Add(fault);
  panel.Children.Add(preview);
  address.TextChanged+=(s,e)=>{latest=null;sampledAddress="";armedUntil=DateTime.MinValue;};
  foreach(var field in new[]{sdk,address,project,program})field.TextChanged+=(s,e)=>refresh();
  var poll=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(2)};
  poll.Tick+=async (s,e)=>{
   if(inline!=null&&!inline.IsVisible&&(!TeachingPosePolling||StandardTargetAdapter()!=EstunProgramAdapter)){traceGap=true;return;}
   if(latest!=null&&address.Text.Trim()==sampledAddress&&!busy)await run("read",true);
  };
  if(inline!=null){inline.Content=SLCard(panel);inline.Visibility=Visibility.Visible;UpdateStandardProgramWorkspace();}
  else{
   estunProgramWindow=SceneDialog("埃斯顿 RCS2 程序",panel);
   estunProgramWindow.Width=650;
   estunProgramWindow.Closing+=(s,e)=>e.Cancel=busy;
   estunProgramWindow.Closed+=(s,e)=>{poll.Stop();estunProgramWindow=null;};
   estunProgramWindow.Show();
  }
  refresh();
  poll.Start();
 }

 async Task<Dictionary<string,object>> RunEstunProgramSdk(string sdk,string action,string address,string project,string program,int line,int di){
  bool sdk32=Path.GetFileName(sdk).EndsWith("-x32.dll",StringComparison.OrdinalIgnoreCase);
  string system=Environment.Is64BitOperatingSystem&&sdk32?"SysWOW64":
   Environment.Is64BitOperatingSystem&&!Environment.Is64BitProcess?"Sysnative":"System32";
  string powershell=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
   system,"WindowsPowerShell","v1.0","powershell.exe");
  string script=Path.Combine(home,"程序","estun_program_sdk.ps1");
  bool changing=action!="inspect"&&action!="read",inspecting=action=="inspect";
  string args="-NoLogo -NoProfile -NonInteractive -File "+Quote(script)+" -Sdk "+Quote(sdk)+" -Action "+action;
  if(!inspecting)args+=" -ControllerIp "+Quote(address);
  if(action=="load"||action=="step"||action=="run"||di>0)
   args+=" -Project "+Quote(project)+" -Program "+Quote(program)+" -Line "+line;
  if(di>0)args+=" -DiIndex "+di;
  var info=new ProcessStartInfo(powershell,args){UseShellExecute=false,CreateNoWindow=true,
   RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,
   StandardErrorEncoding=Encoding.UTF8};
  using(var worker=Process.Start(info)){
   var output=worker.StandardOutput.ReadToEndAsync();
   var errors=worker.StandardError.ReadToEndAsync();
   if(!await Task.Run(()=>worker.WaitForExit(30000))){
    try{worker.Kill();}catch(InvalidOperationException){}
    throw new InvalidOperationException(changing?"请求超时，请重新读取控制器确认实际状态。":
     inspecting?"SDK 检查超时。":"读取超时，请检查控制器连接。");
   }
   string stdout=await output;
   string stderr=await errors;
   Dictionary<string,object> data=null;
   foreach(string outputLine in stdout.Split('\n')){
    if(!outputLine.TrimStart().StartsWith("{",StringComparison.Ordinal))continue;
    try{data=Json.Read(outputLine.Trim());}catch(ArgumentException){}
   }
   if(Json.Str(data,"type")=="error")throw new InvalidOperationException(Json.Str(data,"message"));
   if(worker.ExitCode!=0||data==null||(inspecting?!Json.Bool(data,"sdk_verified"):!data.ContainsKey("run_status")))
    throw new InvalidOperationException("ESTUN API 未返回结果。"+stderr.Trim());
   return data;
  }
 }
}
}
