using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace MechMindExportTool {
public partial class Tool {
 Window nativeVisionCycleWindow;

 void ShowNativeVisionCycle(){
  if(nativeVisionCycleWindow!=null){nativeVisionCycleWindow.Activate();return;}
  string adapter=StandardTargetAdapter();
  bool yaskawa=adapter=="yaskawa_hses";
  if(!yaskawa&&adapter!=EstunProgramAdapter)return;
  var panel=new StackPanel();
  panel.Children.Add(SLText("到拍照位 → 触发 Vision → 核对本轮路径 → 执行 → 到退出位",true));
  var host=SLField(panel,"视觉工控机 IPv4","");
  var port=SLField(panel,"端口","50000");
  var project=AddVisionProjectPicker(panel);
  var tool=SLField(panel,"预期视觉工具号","");
  var points=new StackPanel();
  panel.Children.Add(points);
  TextBox source=null,speed=null,count=null,job=null;
  var family=new ComboBox();
  if(yaskawa){
   family.Items.Add("YRC1000 / YRC1000micro");family.Items.Add("DX200");family.SelectedIndex=0;
   points.Children.Add(SLText("控制柜系列"));points.Children.Add(family);
   source=SLField(points,"包含已示教拍照位和退出位的 JBI","");source.IsReadOnly=true;
   points.Children.Add(SLButton("选择 JBI",()=>{
    var chosen=PickFile("安川 JBI 作业 (*.JBI)|*.JBI");if(chosen!=null)source.Text=chosen;
   }));
   job=SLField(points,"新作业名","GZC_VISION");
   count=SLField(points,"本轮预期路径点数（1–8）","3");
   speed=SLField(points,"关节速度 %","10");
  }else points.Children.Add(SLText("RCS2 工程使用固定相机，接收单包 1–4 个关节路径点。"));
  var capture=SLField(panel,yaskawa?"拍照位置编号":"拍照位 J1–J6（度）",yaskawa?"C00000":"");
  var exit=SLField(panel,yaskawa?"退出位置编号":"退出位 J1–J6（度）",yaskawa?"C00001":"");
  var execute=new CheckBox{Content="执行本轮返回的关节路径"};panel.Children.Add(execute);
  var notes=SLText("使用固定相机 Vision 工程，输出设为预定义（机器人路径）。"+
   (yaskawa?" Vision 的单包点数上限需大于预期点数。":""));notes.TextWrapping=TextWrapping.Wrap;
  panel.Children.Add(notes);
  var status=SLText("");status.TextWrapping=TextWrapping.Wrap;panel.Children.Add(status);
  var actions=new WrapPanel();panel.Children.Add(actions);
  bool busy=false;
  string generated="";
  var open=SLButton("打开生成位置",()=>{
   if(Directory.Exists(generated))Process.Start(new ProcessStartInfo(generated){UseShellExecute=true});
  });
  open.IsEnabled=false;
  actions.Children.Add(open);
  Button build=null;
  build=SLButton("生成原生程序",async ()=>{
   int portNumber,projectNumber,toolNumber,expected=0,rate=0;
   try{projectNumber=project().Number;}catch(Exception error){status.Text=error.Message;return;}
   if(!Int32.TryParse(port.Text,out portNumber)||!Int32.TryParse(tool.Text,out toolNumber)||
      (yaskawa&&(!File.Exists(source.Text)||!Int32.TryParse(count.Text,out expected)||!Int32.TryParse(speed.Text,out rate)))){
    status.Text="请填写视觉 IP、端口和工具号，并核对定点及安川作业设置。";return;
   }
   string parent=PickFolder("选择生成目录（将在其中新建一份程序）","");
   if(parent==null)return;
   string target=Path.Combine(parent,"GZC_Vision_"+DateTime.Now.ToString("yyyyMMdd_HHmmss_fff"));
   string request=Path.Combine(Path.GetTempPath(),"gzc-native-vision-"+Guid.NewGuid().ToString("N")+".json");
   busy=true;build.IsEnabled=false;status.Text="正在生成程序…";
   try{
    File.WriteAllText(request,Json.Write(new {adapter=adapter, host=host.Text.Trim(), port=portNumber, project=projectNumber, tool=toolNumber,
      execute=execute.IsChecked==true, output=target, solution=E<TextBox>("Solution").Text.Trim(),
      @interface=Path.Combine(Suite,"Communication Component","Robot_Interface"), capture=capture.Text.Trim(), @exit=exit.Text.Trim(),
      source=yaskawa?source.Text:"", name=yaskawa?job.Text.Trim():"", count=expected, speed=rate,
      family=yaskawa&&family.SelectedIndex==1?"dx200":"yrc1000"}),new UTF8Encoding(false));
    var result=await SceneProcess(ExportPython(),"-I -X utf8 -B "+Quote(Path.Combine(home,"程序","native_vision_cycle.py"))+" "+Quote(request));
    generated=Json.Str(result,"output");open.IsEnabled=true;
    status.Text="已生成 "+Json.Str(result,"entry")+"\n"+generated;
   }catch(Exception error){status.Text=error.GetBaseException().Message;}
   finally{try{File.Delete(request);}catch(IOException){}busy=false;build.IsEnabled=true;}
  },true);
  actions.Children.Insert(0,build);
  nativeVisionCycleWindow=SceneDialog(yaskawa?"安川 · 到点拍照程序":"埃斯顿 · 到点拍照程序",panel);
  nativeVisionCycleWindow.Width=570;nativeVisionCycleWindow.Height=760;
  nativeVisionCycleWindow.Closing+=(s,e)=>e.Cancel=busy;
  nativeVisionCycleWindow.Closed+=(s,e)=>nativeVisionCycleWindow=null;
  nativeVisionCycleWindow.Show();
 }
}
}
