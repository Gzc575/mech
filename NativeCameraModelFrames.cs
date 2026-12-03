using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace MechMindExportTool { public partial class Tool {
 string CameraFramesFile { get { return Path.Combine(settingsFolder,"camera_model_frames.json"); } }
 void SceneReferenceFrameDialog(string visionPath=null,string vizPath=null){
  var panel=new StackPanel();panel.Children.Add(SLText("相机模型坐标",true));
  panel.Children.Add(SLText("把已按现场对齐的相机模型位姿记录为参考，计算光心到模型的固定变换。只保存本机配置，不修改工程和外参。"));
  var vision=new TextBox{Text=visionPath??sceneVisionPath,Margin=new Thickness(0,4,0,8)};
  var viz=new TextBox{Text=vizPath??sceneVizProject,Margin=new Thickness(0,4,0,8)};
  panel.Children.Add(SLText("对应相机的 Vision 工程"));panel.Children.Add(vision);
  panel.Children.Add(SLText("对应 Viz 工程（优先读取当前会话）"));panel.Children.Add(viz);
  panel.Children.Add(SLText("现场对齐后的相机模型世界位姿：X Y Z（mm） qw qx qy qz",true));
  var poseField=new TextBox{Margin=new Thickness(0,5,0,8)};panel.Children.Add(poseField);
  panel.Children.Add(SLText("记录后先限定当前序列号。另一台同型号、同模型文件的参考在 2 mm / 1° 内一致后，自动允许型号复用；不一致则各自限定使用。"));
  var status=SLText("");panel.Children.Add(status);string before=null,after=null;bool saved=false;
  panel.Children.Add(SLButton("保存现场参考",async ()=>{try{
   if(sceneBusy)return;
   var values=System.Text.RegularExpressions.Regex.Split(poseField.Text.Trim(),@"[\s,，;；]+").Select(v=>Double.Parse(v,SI)).ToArray();
   if(values.Length!=7)throw new Exception("请输入七个数值：XYZ(mm) 与 qw qx qy qz。");
   SceneBusy(true);before=File.Exists(CameraFramesFile)?File.ReadAllText(CameraFramesFile,Encoding.UTF8):null;
   string folder=Path.Combine(cacheFolder,"camera_frame_requests");Directory.CreateDirectory(folder);string request=Path.Combine(folder,Guid.NewGuid().ToString("N")+".json");
   var context=await CameraContextRequest(vision.Text.Trim(),viz.Text.Trim());var live=Json.Value(context,"source_info") as System.Collections.Generic.Dictionary<string,object>;string suite=Suite;if(live!=null)suite=Path.GetDirectoryName(System.Diagnostics.Process.GetProcessById((int)Json.Num(live,"pid")).MainModule.FileName);
   File.WriteAllText(request,Json.Write(new{vision_path=vision.Text.Trim(),project=viz.Text.Trim(),source=live,suite=suite,frames_path=CameraFramesFile,aligned_world_pose_mm=values}),new UTF8Encoding(false));
   var result=await SceneProcess(ExportPython(),"-I -X utf8 -B "+Quote(Path.Combine(home,"程序","camera_model_frames.py"))+" "+Quote(request));
   after=File.ReadAllText(CameraFramesFile,Encoding.UTF8);saved=true;status.Text=Json.Str(result,"message");
  }catch(Exception error){status.Text=error.GetBaseException().Message;}finally{SceneBusy(false);}},true));
  panel.Children.Add(SLButton("撤回本次记录",()=>{try{
   if(sceneBusy)return;if(!saved)throw new Exception("没有本次可撤回的记录。");
   if(!File.Exists(CameraFramesFile)||File.ReadAllText(CameraFramesFile,Encoding.UTF8)!=after)throw new Exception("配置已发生其他修改，未覆盖。请重新打开配置核对。");
   if(before==null)File.Delete(CameraFramesFile);else File.WriteAllText(CameraFramesFile,before,new UTF8Encoding(false));
   saved=false;status.Text="已撤回本次模型坐标记录，工程和外参未改。";
  }catch(Exception error){status.Text=error.GetBaseException().Message;}}));
  var dialog=SceneDialog("相机模型坐标",panel);dialog.ShowDialog();
 }
} }
