using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace MechMindExportTool {
public partial class Tool {
 TextBlock entrySummary,entryNext;
 Button entryRead;
 Window allPagesWindow;
 bool entryUsesVision=true;

 WrapPanel WorkspaceEntryButtons(){
  var row=new WrapPanel();
  row.Children.Add(SizeStationAction(SLButton("标准接口",ShowStandardInterfaceWorkspace,true)));
  row.Children.Add(SizeStationAction(SLButton("主控",ShowStationControlWorkspace)));
  row.Children.Add(SizeStationAction(SLButton("全部页面",ShowAllWorkspacePages)));
  return row;
 }

 void ShowAllWorkspacePages(){
  if(allPagesWindow!=null){allPagesWindow.Activate();return;}
  var body=new StackPanel();
  Action<string,Action> open=(label,action)=>{
   var button=SizeStationAction(SLButton(label,()=>{
    allPagesWindow.Close();
    action();
   }));
   button.MinWidth=144;
   ((WrapPanel)body.Children[body.Children.Count-1]).Children.Add(button);
  };
  body.Children.Add(SLText("工作站",true));
  body.Children.Add(new WrapPanel());
  open("标准接口",ShowStandardInterfaceWorkspace);
  open("主控",ShowStationControlWorkspace);
  open("配置区",ShowSetupWorkspace);
  open("IO 总表",()=>SetupJump("NavIo"));
  body.Children.Add(SLText("机器人与场景",true));
  body.Children.Add(new WrapPanel());
  open("机器人与 TCP",()=>SetupJump("NavRobotPose"));
  open("夹具模型",()=>SetupJump("NavCollisionModel"));
  open("场景定位",()=>SetupJump("NavSceneLocator"));
  if(CorrectionFeatureEnabled)open("位姿修正",()=>SetupJump("NavCorrection"));
  open("调试工作区",()=>{if(debugWorkspace==null)OpenDebugWorkspace();else debugWorkspace.Window.Activate();});
  body.Children.Add(SLText("方案与记录",true));
  body.Children.Add(new WrapPanel());
  open("方案与日志",()=>SetupJump("NavExport"));
  open("问题画布",ShowProblemBoard);
  allPagesWindow=SceneDialog("全部页面",body);
  allPagesWindow.Width=570;
  allPagesWindow.Closed+=(s,e)=>allPagesWindow=null;
  allPagesWindow.Show();
 }

 StackPanel BuildStandardEntryGuide(){
  var panel=new StackPanel();
  panel.Children.Add(SLText("选数据源 → 核对连接与坐标 → 读取 → 预览 → 运行",true));
  var source=new ComboBox{HorizontalAlignment=HorizontalAlignment.Left,MinWidth=185};
  source.Items.Add("Vision 视觉结果");
  source.Items.Add("Viz 规划路径");
  source.SelectedIndex=entryUsesVision?0:1;
  panel.Children.Add(source);
  entrySummary=SLText("");
  entrySummary.TextWrapping=TextWrapping.Wrap;
  panel.Children.Add(entrySummary);
  entryNext=SLText("");
  entryNext.TextWrapping=TextWrapping.Wrap;
  panel.Children.Add(entryNext);
  var actions=new WrapPanel();
  actions.Children.Add(SizeStationAction(SLButton("选择已有方案",ShowSetupWorkspace)));
  actions.Children.Add(SizeStationAction(SLButton("核对连接与坐标",ShowStationDiagnostics)));
  entryRead=SizeStationAction(SLButton("Vision 参数",()=>{
   if(!entryUsesVision){ShowRobotProgramExport();return;}
   if(StandardTargetAdapter()=="rokae_xcore"){ShowOfflineRobotTeaching();return;}
   ShowNativeVisionCycle();
  }));
  actions.Children.Add(entryRead);
  actions.Children.Add(SizeStationAction(SLButton("定位到三维工作区",()=>standardTeachingHost.BringIntoView())));
  panel.Children.Add(actions);
  visionPreviewPanel=BuildStandardResultPreview(true);
  vizPreviewPanel=BuildStandardResultPreview(false);
  panel.Children.Add(visionPreviewPanel);
  panel.Children.Add(vizPreviewPanel);
  source.SelectionChanged+=(s,e)=>{entryUsesVision=source.SelectedIndex==0;RefreshStandardEntryGuide();};
  return panel;
 }

 void RefreshStandardEntryGuide(){
  if(entrySummary==null||standardTarget==null)return;
  visionPreviewPanel.Visibility=entryUsesVision?Visibility.Visible:Visibility.Collapsed;
  vizPreviewPanel.Visibility=entryUsesVision?Visibility.Collapsed:Visibility.Visible;
  string target=StandardTargetAdapter(),root=StationIoRoot;
  var item=standardTarget.SelectedItem as ComboBoxItem;
  string name=item==null?"未选择控制器":Convert.ToString(item.Content);
  bool online=controlConnected&&target==controlAdapter&&(DateTime.UtcNow-controlLastSample).TotalSeconds<3;
  entrySummary.Text=(entryUsesVision?"Vision 视觉结果":"Viz 规划路径")+" · "+
   (root.Length==0?"未选择方案":Path.GetFileName(root.TrimEnd('\\','/')))+" · "+name+
   (target==standardModelAdapter&&!String.IsNullOrEmpty(standardModelName)?" · "+standardModelName:"")+
   (online?" · 控制器已读回":" · 控制器无有效读回");
  entryRead.Content=entryUsesVision?"打开 Vision 参数":"读取 Viz 工程";
  entryRead.IsEnabled=entryUsesVision?(target=="yaskawa_hses"||target=="rokae_xcore"||target==EstunProgramAdapter):item!=null;
  entryNext.Text=entryUsesVision?
   (entryRead.IsEnabled?"在现有工具中核对视觉地址、工程号和 TCP。":"当前目标没有此 Vision 参数入口，请先核对控制器。"):
   (root.Length==0?"可直接选择已保存的 Viz 工程。":"读取当前方案的 Viz 工程并打开程序预览。");
 }
}
}
