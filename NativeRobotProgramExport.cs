using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace MechMindExportTool {
public partial class Tool {
 TextBlock programUploadStatus;
 Button programUploadButton;
 Action<Dictionary<string,object>> stationCommissionEvent;
 Window stationCommissionWindow;
 string mobileUploadSolution;
 object mobileUploadResult;
 object MobileProgramUpload(){
  return String.Equals(mobileUploadSolution,E<TextBox>("Solution").Text.Trim(),StringComparison.OrdinalIgnoreCase)
   ?mobileUploadResult:null;
 }
 void RobotProgramUploadEvent(Dictionary<string,object> data){
  if(Json.Str(data,"action").StartsWith("program_online_",StringComparison.Ordinal)){
   if(onlineProgramEvent!=null)onlineProgramEvent(data);
   return;
  }
  if(Json.Str(data,"action").StartsWith("standard_",StringComparison.Ordinal)){
   if(stationCommissionEvent!=null)stationCommissionEvent(data);
   return;
  }
  if(Json.Str(data,"action")!="upload_program")return;
  var upload=Json.Value(data,"upload") as Dictionary<string,object>;
  bool failed=Json.Str(data,"event")=="error";
  mobileUploadResult=new{status=failed?"error":"verified",model=Json.Str(upload,"robot_model"),
   version=Json.Str(upload,"robotware"),folder=Json.Str(upload,"remote_folder"),
   message=failed?"上传未核验，请在电脑查看详情。":""};
  MobileSnapshot();
  if(programUploadStatus==null)return;
  if(programUploadButton!=null)programUploadButton.IsEnabled=true;
  programUploadStatus.Text=failed?Json.Str(data,"message"):
   "已上传并核验 · "+Json.Str(upload,"robot_model")+" · RobotWare "+Json.Str(upload,"robotware")
   +"\n控制器目录 "+Json.Str(upload,"remote_folder");
 }
 void ShowRobotProgramExport(){ShowRobotProgramExport(false);}
 async void ShowRobotProgramExport(bool commissioning,string inspectedSource=null,string inspectedDigest=null){
  if(stationCommissionWindow!=null){stationCommissionWindow.Activate();return;}
  if(commissioning&&StandardTargetAdapter()=="rokae_xcore"){
   var monitor=new StackPanel();
   monitor.Children.Add(SLText("珞石 · Vision 单点回读",true));
   monitor.Children.Add(SLText("拍照由 RL 程序触发。连接标准接口与同 IP 的珞石 IO，勾选取点结果回传。"));
   monitor.Children.Add(RokaeRuntimeLine());monitor.Children.Add(RlVisionLine());
   monitor.Children.Add(SLButton("查看步骤日志",ShowRlHistory));
   stationCommissionWindow=SceneDialog("Vision 取点联调",monitor);
   stationCommissionWindow.Closed+=(sender,e)=>stationCommissionWindow=null;
   stationCommissionWindow.Show();return;
  }
  string selectedSolution=E<TextBox>("Solution").Text.Trim();
  string solution=inspectedSource==null?selectedSolution:"";
  if(commissioning&&solution.Length==0){Message("请先新建联调方案。");return;}
  string source=inspectedSource??(solution.Length==0?PickFile("已保存的 Viz 工程 (*.viz;*.json)|*.viz;*.json"):solution);
  if(source==null)return;
  var script=Quote(Path.Combine(home,"程序","robot_program_export.py"));
  var args="-I -X utf8 -B "+script;
  var interfacePath=Path.Combine(Suite,"Communication Component","Robot_Interface");
  var interfaces=Quote(interfacePath);
  Dictionary<string,object> result;
  try{result=await SceneProcess(ExportPython(),args+" inspect "+Quote(source)+" "+interfaces+
       (solution.Length==0?"":" --solution"));}
  catch(Exception ex){Message(ex.GetBaseException().Message);return;}
  if(stationCommissionWindow!=null){stationCommissionWindow.Activate();return;}
  if(!String.Equals(selectedSolution,E<TextBox>("Solution").Text.Trim(),StringComparison.OrdinalIgnoreCase)){
   Message("当前方案已切换，请重新打开机器人程序导出。");return;
  }
  if(inspectedDigest!=null&&inspectedDigest!=Json.Str(result,"source_sha256")){
   Message("Viz 文件有新修改，请先回标准接口重新读取。");return;
  }
  source=Json.Str(result,"workflow");
  string robotModel=Json.Str(result,"robot_model");
  bool abb=robotModel.StartsWith("ABB_",StringComparison.OrdinalIgnoreCase);
  if(commissioning&&!abb){Message("当前方案为 "+robotModel+"。示教读回和直接发送目前仅接入 ABB RobotWare 6。");return;}
  string preferences=Path.Combine(settingsFolder,"robot_export_profiles.json");
  var savedProfiles=new Dictionary<string,object>(StringComparer.OrdinalIgnoreCase);
  try{foreach(var entry in Json.Read(File.ReadAllText(preferences)))savedProfiles[entry.Key]=entry.Value;}catch{}
  string preferenceKey=source+"|"+robotModel;
  var panel=new StackPanel();
  panel.Children.Add(RlVisionLine());
  panel.Children.Add(SLText(Path.GetFileName(source)+" · 六轴关节定点",true));
  var vision=Json.Value(result,"vision_binding") as Dictionary<string,object>;
  bool autoCapture=vision!=null;
  if(commissioning&&!autoCapture){Message("联调方案需要定点 → 视觉识别 → 视觉移动。");return;}
  if(autoCapture){
   var capture=Json.Value(vision,"capture") as Dictionary<string,object>;
   var recognition=Json.Value(vision,"recognition") as Dictionary<string,object>;
   var movement=Json.Value(vision,"visual_move") as Dictionary<string,object>;
   Func<Dictionary<string,object>,string,string> stepLabel=(step,fallback)=>{
    string name=Json.Str(step,"name");
    return (name.Length>0?name:fallback)+" #"+Json.Num(step,"step");
   };
   var summary=SLText(stepLabel(capture,"拍照位")+" → "+stepLabel(recognition,"视觉识别")
    +" → "+stepLabel(movement,"视觉移动")+"\n视觉服务 · "+Json.Str(vision,"vision_service"),true);
   summary.TextWrapping=TextWrapping.Wrap;
   panel.Children.Add(summary);
   var runtime=SLText("运行时使用工控机上自动加载的同一 Viz 工程。到点拍照并读取本轮路径。");
   runtime.TextWrapping=TextWrapping.Wrap;
   panel.Children.Add(runtime);
  }
  if(!commissioning)panel.Children.Add(SLText("目标控制器"));
  if(robotModel.Length>0)panel.Children.Add(SLText("Viz 机器人 · "+robotModel));
  var profiles=new ComboBox();
  var choices=Json.Rows(Json.Value(result,"profiles"));
  foreach(var profile in choices.OrderByDescending(row=>{
   string brand=Json.Str(row,"brand");
   return brand.Length>0&&robotModel.StartsWith(brand+"_",StringComparison.OrdinalIgnoreCase);
  })){
   if(autoCapture&&Json.Str(profile,"output")!="native")continue;
   profiles.Items.Add(new ComboBoxItem{Content=Json.Str(profile,"label"),Tag=profile,IsEnabled=Json.Bool(profile,"ready")});
  }
  if(!commissioning)panel.Children.Add(profiles);
  if(!autoCapture)panel.Children.Add(SLText("在哪个定点之后向 Viz 取路径？"));
  var points=new ComboBox();
  foreach(var point in Json.Rows(Json.Value(result,"points")))
   points.Items.Add(new ComboBoxItem{Content=Json.Num(point,"step")+" · "+Json.Str(point,"name")+" · "+Json.Str(point,"motion"),Tag=(int)Json.Num(point,"step")});
  if(!autoCapture)panel.Children.Add(points);
  if(points.Items.Count==1)points.SelectedIndex=0;
  var address=SLField(panel,"视觉工控机 IPv4","");
  var port=SLField(panel,"接口端口","50000");
  var execute=new CheckBox{Content="执行已确认全为关节运动的在线路径",Margin=new Thickness(0,4,0,8)};
  if(!autoCapture&&inspectedSource==null)panel.Children.Add(execute);
  var tool=autoCapture?new TextBox():SLField(panel,"路径返回的工具编号","");
  var controllerToolLabel=SLText("控制器运动工具");
  if(!commissioning)panel.Children.Add(controllerToolLabel);
  var abbTool=new TextBox{Margin=new Thickness(0,0,0,8)};
  if(!commissioning)panel.Children.Add(abbTool);
  tool.IsEnabled=false;
  abbTool.IsEnabled=false;
  execute.Checked+=(s,e)=>tool.IsEnabled=true;
  execute.Unchecked+=(s,e)=>tool.IsEnabled=false;
  var mode=SLText("");mode.TextWrapping=TextWrapping.Wrap;if(!commissioning)panel.Children.Add(mode);
  Func<Dictionary<string,object>> selectedProfile=()=>{
   var item=profiles.SelectedItem as ComboBoxItem;
   return item==null?null:item.Tag as Dictionary<string,object>;
  };
  profiles.SelectionChanged+=(s,e)=>{
   var profile=selectedProfile();
   var native=Json.Str(profile,"output")=="native";
   execute.IsEnabled=native&&!autoCapture&&inspectedSource==null;
   if(!execute.IsEnabled)execute.IsChecked=false;
   string toolInput=Json.Str(profile,"tool_input");
   abbTool.IsEnabled=toolInput.Length>0;
   abbTool.Text="";
   controllerToolLabel.Text="控制器运动工具"+(toolInput.Length==0?"":" · "+toolInput);
   mode.Text=native?Json.Str(profile,"protocol")+" · 默认取到路径后结束。":
    Json.Str(profile,"output")=="template"?"使用该控制器的模板生成程序文件。":
    "此项生成固定点和标准接口调用清单，供控制器程序引用。";
  };
  string remembered=Json.Str(savedProfiles,preferenceKey);
  if(remembered.Length>0)profiles.SelectedItem=profiles.Items.OfType<ComboBoxItem>().FirstOrDefault(item=>
   item.IsEnabled&&Json.Str(item.Tag as Dictionary<string,object>,"id")==remembered);
  var status=SLText("");status.TextWrapping=TextWrapping.Wrap;panel.Children.Add(status);
  string sourceDigest=Json.Str(result,"source_sha256");
  string trialEndpoint="", trialSession="";
  object taught=null;
  if(commissioning){
   int insert=panel.Children.IndexOf(status);
   var devices=new WrapPanel();
   devices.Children.Add(SLButton("连接机器人",ShowRobotControl));
   devices.Children.Add(SLButton("检查视觉与相机连接",()=>{
    try{
     int number;
     if(!Int32.TryParse(port.Text,out number)||number<1||number>65535||String.IsNullOrWhiteSpace(address.Text))
      throw new Exception("请填写有效的视觉工控机地址和端口。");
     if(!controlConnected)throw new Exception("请先连接机器人。");
     ControlSend(new{action="standard_vision",vision_host=address.Text.Trim(),vision_port=number});
     status.Text="正在检查视觉系统与相机…";
    }catch(Exception ex){status.Text=ex.GetBaseException().Message;}
   }));
   panel.Children.Insert(insert++,devices);
   var loaded=new CheckBox{Content="已重新加载此联调方案，Vision 已连接固定相机，Viz 已启用标准接口",Margin=new Thickness(0,8,0,8)};
   var teach=SLButton("记录当前位置为拍照位",()=>{
    try{
     RequireApplicationAccess();
     if(!String.Equals(solution,E<TextBox>("Solution").Text.Trim(),StringComparison.OrdinalIgnoreCase))
      throw new Exception("所选方案已切换，请重新打开联调。");
     if(!controlConnected||controlAdapter!="abb_rws")throw new Exception("请先连接 ABB 控制器。");
     if(System.Windows.MessageBox.Show("请在示教器上到达拍照位，关闭 Viz 中打开的联调副本，再记录当前位置。",
        "记录拍照位",MessageBoxButton.OKCancel,MessageBoxImage.Information)!=MessageBoxResult.OK)return;
     loaded.IsChecked=false;taught=null;trialEndpoint="";
     ControlSend(new{action="standard_teach",session=controlSession,solution=solution,write_copy=true});
     status.Text="正在读取控制器的当前关节角…";
    }catch(Exception ex){status.Text=ex.GetBaseException().Message;}
   });
   panel.Children.Insert(insert++,teach);
   panel.Children.Insert(insert++,loaded);
   string pendingEndpoint="",pendingSession="";
   var trial=SLButton("试拍并读取本轮路径",()=>{
    try{
     if(!String.Equals(solution,E<TextBox>("Solution").Text.Trim(),StringComparison.OrdinalIgnoreCase))
      throw new Exception("所选方案已切换，请重新打开联调。");
     if(!controlConnected||controlAdapter!="abb_rws"||taught==null)
      throw new Exception("请先连接控制器并记录拍照位。");
     if(loaded.IsChecked!=true)throw new Exception("请先核对已加载的工程和固定相机。");
     int number;
     string host=address.Text.Trim();
     if(!Int32.TryParse(port.Text,out number)||number<1||number>65535||host.Length==0)
      throw new Exception("请填写有效的视觉工控机地址和端口。");
     trialEndpoint="";pendingEndpoint=host+":"+number;pendingSession=controlSession;
     ControlSend(new{action="standard_round",session=controlSession,solution=solution,confirmed_loaded=true,
      source_sha256=sourceDigest,joints_deg=taught,vision_host=host,vision_port=number});
     status.Text="正在触发视觉并读取本轮路径…";
    }catch(Exception ex){status.Text=ex.GetBaseException().Message;}
   },true);
   panel.Children.Insert(insert++,trial);
   loaded.Unchecked+=(s,e)=>trialEndpoint="";
   stationCommissionEvent=data=>{
    if(Json.Str(data,"event")=="error"){trialEndpoint="";status.Text=Json.Str(data,"message");return;}
    var receipt=Json.Value(data,"commission") as Dictionary<string,object>;
    if(Json.Str(data,"action")=="standard_vision"){
     status.Text="Mech-Vision、Mech-Viz 和相机均已就绪。";
    }else if(Json.Str(data,"action")=="standard_teach"){
     taught=Json.Value(receipt,"joints_deg");
     sourceDigest=Json.Str(receipt,"source_sha256");
     var axes=(taught as System.Collections.IEnumerable).Cast<object>();
     status.Text="拍照位已记入联调副本 · "+String.Join(" / ",axes.Select(axis=>Convert.ToDouble(axis).ToString("0.###")))+"°\n请在工控机重新加载此方案。";
    }else{
     trialEndpoint=pendingEndpoint;trialSession=pendingSession;
     status.Text="本轮取得 "+Json.Num(receipt,"count")+" 个关节点 · 首个视觉点 #"+Json.Num(receipt,"visual_index")
      +" · "+Json.Str(receipt,"vision_service");
    }
   };
  }
  Window dialog=null;
  Button save=null;
  save=SLButton("导出程序",async ()=>{
   if(!String.Equals(selectedSolution,E<TextBox>("Solution").Text.Trim(),StringComparison.OrdinalIgnoreCase)){
    status.Text="当前方案已切换，请重新打开导出窗口。";return;
   }
   var chosen=points.SelectedItem as ComboBoxItem;
   if(!autoCapture&&chosen==null){status.Text="请选择取路径前的固定点。";return;}
   var profile=selectedProfile();
   if(!Json.Bool(profile,"ready")){status.Text="请选择可用的目标控制器。";return;}
   string target=Json.Str(profile,"id");
   int number,toolNumber=0;
   if(!Int32.TryParse(port.Text,out number)||execute.IsChecked==true&&!Int32.TryParse(tool.Text,out toolNumber)){
    status.Text="请检查接口端口或工具编号。";return;
   }
   if(String.IsNullOrWhiteSpace(address.Text)){status.Text="请填写视觉工控机 IPv4。";return;}
   string template=target=="custom"?PickFile("控制器导出模板 (*.json)|*.json"):null;
   if(target=="custom"&&template==null)return;
   string parent;
   using(var picker=new System.Windows.Forms.FolderBrowserDialog{Description="选择保存导出结果的目录"}){
    if(picker.ShowDialog()!=System.Windows.Forms.DialogResult.OK)return;
    parent=picker.SelectedPath;
   }
   string output=Path.Combine(parent,"机器人导出_"+DateTime.Now.ToString("yyyyMMdd_HHmmss"));
   string options=execute.IsChecked==true?" --execute-joint-path --tool "+toolNumber:"";
   options+=" --source-sha256 "+Quote(Json.Str(result,"source_sha256"));
   if(solution.Length>0)options+=" --solution-root "+Quote(solution);
   if(!autoCapture)options+=" --vision-after "+chosen.Tag;
   if(abbTool.IsEnabled)options+=" --abb-tool "+Quote(abbTool.Text.Trim());
   if(template!=null)options+=" --template "+Quote(template);
   save.IsEnabled=false;
   try{
    await SceneProcess(ExportPython(),args+" export "+Quote(source)+" "+interfaces+" "+Quote(output)+
      " --profile "+Quote(target)+" --host "+Quote(address.Text.Trim())+" --port "+number+options);
    status.Text="已导出到 "+output;
    if(Json.Str(profile,"output")=="native"&&robotModel.Length>0){
     savedProfiles[preferenceKey]=target;
     try{StationWrite(preferences,savedProfiles);}catch{status.Text+="\n控制器版本未能记住。";}
    }
   }catch(Exception ex){status.Text=ex.GetBaseException().Message;}
   finally{save.IsEnabled=true;}
  },true);
  if(!commissioning)panel.Children.Add(save);
  if(abb){
   var uploadTool=SLField(panel,"上传时使用的 RAPID 工具变量","");
   var upload=SLButton("发送到机器人",async ()=>{
    try{
     RequireApplicationAccess();
     if(!String.Equals(solution,E<TextBox>("Solution").Text.Trim(),StringComparison.OrdinalIgnoreCase))
      throw new Exception("当前方案已切换，请重新打开导出窗口。");
     int number;
     if(!Int32.TryParse(port.Text,out number)||number<1||number>65535||String.IsNullOrWhiteSpace(address.Text))
      throw new Exception("请填写有效的视觉工控机地址和端口。");
     if(commissioning&&(trialEndpoint!=address.Text.Trim()+":"+number||trialSession!=controlSession||!controlConnected))
      throw new Exception("请在当前控制器和视觉端点上成功完成本轮试拍后再发送。");
     string motionTool=uploadTool.Text.Trim();
     if(motionTool.Length==0)throw new Exception("请填写上传程序使用的 RAPID 工具变量，例如已在控制器中核对的 tool0。");
     int? after=null;
     if(!autoCapture){
      var chosen=points.SelectedItem as ComboBoxItem;
      if(chosen==null)throw new Exception("请选择取路径前的固定点。");
      after=(int)chosen.Tag;
     }
     programUploadButton.IsEnabled=false;
     status.Text="正在连接并核对实体控制器…";
     if(!controlConnected&&stationRobotProfile!=null&&Json.Str(stationRobotProfile,"adapter")=="abb_rws"){
      bool created=controlWindow==null;
      if(created){ShowRobotControl();controlWindow.Hide();}
      StationControlProfile();
      if(!controlBusy)ControlConnect();
      await StationWait(()=>controlConnected||!controlBusy,8);
     }
     if(!controlConnected||controlAdapter!="abb_rws")
      throw new Exception("请先在机器人控制中完成 ABB RWS 首次连接和登录。");
     if(programUploadStatus!=status)return;
     if(!String.Equals(solution,E<TextBox>("Solution").Text.Trim(),StringComparison.OrdinalIgnoreCase))
      throw new Exception("当前方案已切换，请重新打开导出窗口。");
     ControlSend(new{action="upload_program",session=controlSession,workflow=source,
      interfacePath=interfacePath,source_sha256=sourceDigest,solution_root=solution,
      vision_host=address.Text.Trim(),vision_port=number,vision_after=after,motion_tool=motionTool});
     mobileUploadSolution=solution;
     mobileUploadResult=new{status="sending",model=robotModel};
     MobileSnapshot();
     status.Text="正在核对型号、生成程序并上传…";
    }catch(Exception ex){status.Text=ex.GetBaseException().Message;if(programUploadButton!=null)programUploadButton.IsEnabled=true;}
   },true);
   programUploadStatus=status;
   programUploadButton=upload;
   panel.Children.Add(upload);
  }
  dialog=SceneDialog(commissioning?"标准接口工作站联调":"标准接口程序导出 · 本地测试",panel);
  dialog.Closed+=(s,e)=>{if(commissioning){stationCommissionEvent=null;stationCommissionWindow=null;}if(programUploadStatus==status){programUploadStatus=null;programUploadButton=null;}};
  if(commissioning){stationCommissionWindow=dialog;dialog.Show();}else dialog.ShowDialog();
 }
}
}
