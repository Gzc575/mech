using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace MechMindExportTool {
public partial class Tool {
 Window vizRlWindow;

 static string VizRlStep(string kind){
  switch(kind){
   case "move":return "定点移动";
   case "visual_look":return "视觉识别";
   case "visual_move":return "视觉移动";
   case "check_look":return "检查视觉结果";
   case "relative_move":return "相对移动";
   case "stop_execution":return "停止";
   case "counter":return "计数器";
   case "reset_task":return "重置";
   case "notify":return "通知";
   case "MovJ":return "关节运动";
   default:return kind;
  }
 }
 void ShowVizRl(){
  if(vizRlWindow!=null){vizRlWindow.Activate();return;}
  var body=new StackPanel();
  var bar=new WrapPanel();
  body.Children.Add(bar);
  var state=SLText("正在读取 Viz…",true);
  state.TextWrapping=TextWrapping.Wrap;
  body.Children.Add(state);
  var stage=new Grid{Height=376,Background=new SolidColorBrush(Color.FromRgb(20,33,47)),ClipToBounds=true};
  var camera=new PerspectiveCamera{FieldOfView=44};
  var viewport=new Viewport3D{Camera=camera};
  var view=new ModelVisual3D();
  viewport.Children.Add(view);stage.Children.Add(viewport);body.Children.Add(stage);
  var orbit=new GzcOrbitController(camera);
  orbit.SyncLegacy(-50,22,new Point3D(),4);orbit.Bind(stage,()=>{});
  Action fit=()=>{
   if(view.Content==null)return;
   var b=view.Content.Bounds;if(b.IsEmpty)return;
   orbit.Center=new Point3D(b.X+b.SizeX/2,b.Y+b.SizeY/2,b.Z+b.SizeZ/2);
   orbit.Distance=GzcOrbitController.FitDistance(b,stage.RenderSize,camera.FieldOfView);
   orbit.Apply(true);
  };
  var detail=SLText("");detail.TextWrapping=TextWrapping.Wrap;body.Children.Add(detail);
  var rows=new ListBox{Height=152,Margin=new Thickness(0,6,0,6)};
  body.Children.Add(rows);
  var fixedPanel=new StackPanel{Visibility=Visibility.Collapsed};
  var tool=SLField(fixedPanel,"已定义的珞石工具变量名","");
  body.Children.Add(fixedPanel);
  var note=SLText("");note.TextWrapping=TextWrapping.Wrap;body.Children.Add(note);

  var dialog=SceneDialog("珞石 · Viz 机器人与场景",body);
  vizRlWindow=dialog;dialog.Width=940;dialog.Height=830;
  string project="",workflow="",digest="";
  bool local=false,busy=false,visual=false;
  int epoch=-1,generation=0;
  Func<string,string> command=path=>"-I -B -X utf8 "+Quote(Path.Combine(home,"程序","viz_rokae_rl.py"))+" "+Quote(path);
  Func<bool> current=()=>local||(liveConnected&&liveEpoch==epoch&&project==liveProject&&!liveLoading&&!livePointsOnly);
  var save=SLButton("生成 RL 草稿",async ()=>{
   if(busy||digest.Length==0||!current()){note.Text="请重新读取当前工程。";return;}
   if(visual){
    if(local&&(!liveConnected||!String.Equals(Path.GetDirectoryName(workflow).Replace('/','\\').TrimEnd('\\','/'),liveProject.Replace('/','\\').TrimEnd('\\'),StringComparison.OrdinalIgnoreCase))){
     note.Text="请先在 Viz 打开所选工程，再读取当前场景。";return;
    }
    ShowOfflineRobotTeaching();return;
   }
   if(!visual&&!System.Text.RegularExpressions.Regex.IsMatch(tool.Text.Trim(),"^[A-Za-z][A-Za-z0-9_]{0,30}$")){
    note.Text="请填写有效的工具变量名。";return;
   }
   using(var picker=new System.Windows.Forms.FolderBrowserDialog{Description="选择工程外的保存位置"}){
    if(picker.ShowDialog()!=System.Windows.Forms.DialogResult.OK)return;
    if(!current()||digest.Length==0){note.Text="工程已变化，请重新读取。";return;}
    busy=true;bar.IsEnabled=false;
    try{
     string output=Path.Combine(picker.SelectedPath,"珞石RL_"+DateTime.Now.ToString("yyyyMMdd_HHmmss"));
     await SceneProcess(ExportPython(),command(workflow)+" --digest "+digest+" --output "+Quote(output)+
      (visual?"":" --abb-tool "+tool.Text.Trim()));
     note.Text="已保存 "+Path.Combine(output,"Task_List","GZC_Export.mod")+"  ·  未下发控制器";
    }catch(Exception e){note.Text=e.GetBaseException().Message;}
    finally{busy=false;bar.IsEnabled=true;}
   }
  },true);
  Action clear=()=>{
   generation++;digest="";project="";workflow="";tool.Text="";
   detail.Text=note.Text="";rows.Items.Clear();save.IsEnabled=false;
   fixedPanel.Visibility=Visibility.Collapsed;view.Content=null;
  };
  Action<string> read=async path=>{
   int id=++generation;
   try{
    state.Text="读取已保存的流程 · "+path;
    var info=await SceneProcess(ExportPython(),command(path));
    if(id!=generation||!current())return;
    workflow=Json.Str(info,"workflow");visual=Json.Bool(info,"visual");
    save.Content=visual?"打开全流程 RL 仿真":"生成 RL 草稿";
    foreach(var row in Json.Rows(Json.Value(info,"points"))){
     var ports=Json.Value(row,"ports") as System.Collections.Generic.Dictionary<string,object>;
     var pathLabel=ports==null?"":String.Join("    ",ports.OrderBy(x=>x.Key).Select(x=>"出口 "+x.Key+" → "+Json.Write(x.Value).Trim('[',']')));
     var target=Numbers(Json.Value(row,visual?"target":"degrees"));
     if(target!=null&&target.Length>0)pathLabel+="    "+(visual?"Viz 原值  ":"关节角 °  ")+String.Join("  ",target.Select(v=>v.ToString("0.####")));
     rows.Items.Add("#"+Json.Num(row,"step")+"   "+Json.Str(row,"name")+"   "+VizRlStep(Json.Str(row,"motion"))+"    "+pathLabel);
    }
    state.Text=Json.Str(info,"robot")+"  ·  "+rows.Items.Count+" 个步骤  ·  "+workflow;
    detail.Text=visual?"已保存的流程由 Viz 规划，按出口查看分支。视觉服务  "+Json.Str(info,"service"):
     "按连线生成关节移动，采用 v50、fine、wobj0。请核对工具、构型、速度及路径。";
    note.Text=visual?"请在 Viz 打开同一工程。按已保存连线展开一轮，抓取点来自 Vision。":
     "草稿包含运动指令，请在 RobotAssist 核验。";
    fixedPanel.Visibility=visual?Visibility.Collapsed:Visibility.Visible;
    digest=Json.Str(info,"digest");save.IsEnabled=digest.Length==64;
   }catch(Exception e){if(id==generation)state.Text=e.GetBaseException().Message;}
  };
  bool priorFollow=liveRobotFollow.IsChecked==true;
  Action attach=()=>{
   clear();local=false;state.Text="请打开 Viz 工程，或选择已保存的工程文件。";
   liveRobotFollow.IsChecked=true;
   if(!liveBusy&&(!liveConnected||livePointsOnly||liveRobot==null))LiveConnect(false);
   epoch=liveEpoch;
  };
  bar.Children.Add(SLButton("重新读取 Viz",attach));
  bar.Children.Add(SLButton("适应画面",fit));
  bar.Children.Add(SLButton("离线选工程",()=>{
   var file=PickFile("已保存的 Viz 工程 (*.viz;*.json)|*.viz;*.json");
   if(String.IsNullOrWhiteSpace(file))return;
   clear();local=true;stage.Visibility=Visibility.Collapsed;read(file);
  }));
  bar.Children.Add(save);
  var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};
  timer.Tick+=(s,e)=>{
   if(local||busy)return;
   stage.Visibility=Visibility.Visible;
   if(epoch!=liveEpoch||!liveConnected||livePointsOnly||liveLoading||liveRobot==null||String.IsNullOrEmpty(liveProject)){
    if(project.Length>0)clear();
    state.Text=epoch!=liveEpoch?"连接已切换，请重新读取 Viz。":liveBusy||liveLoading?"正在读取 Viz 机器人与场景…":liveMessage+"  ·  可离线选工程";
    return;
   }
   if(project==liveProject&&view.Content==liveRobot.Root)return;
   clear();project=liveProject;view.Content=liveRobot.Root;fit();read(project);
  };
  dialog.Closed+=(s,e)=>{timer.Stop();generation++;view.Content=null;vizRlWindow=null;
   if(!priorFollow){liveRobotFollow.IsChecked=false;LiveUpdateViews();}};
  dialog.Show();attach();timer.Start();
 }
}
}
