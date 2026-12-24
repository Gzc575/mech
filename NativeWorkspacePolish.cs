using System;using System.Collections.Generic;using System.ComponentModel;using System.IO;using System.Linq;using System.Windows;using System.Windows.Controls;using System.Windows.Media;
namespace MechMindExportTool {public partial class Tool {
 Button workspaceSchemeButton;Expander workspaceDependencies;
 static readonly Dictionary<string,string> workspaceNavIcons=new Dictionary<string,string>{
  {"NavSetup","M10,3 L14,3 15,6 18,6 20,9 18,11 18,13 20,15 18,18 15,18 14,21 10,21 9,18 6,18 4,15 6,13 6,11 4,9 6,6 9,6 Z M15,12 A3,3 0 1 1 9,12 A3,3 0 1 1 15,12"},
  {"NavStationControl","M3,4 H21 V17 H3 Z M7,21 H17 M12,17 V21 M6,11 H9 L11,8 13,13 15,11 H18"},
  {"NavStationWorkspace","M3,7 H8 V17 H3 Z M8,10 H11 M8,14 H11 M13,10 H16 M13,14 H16 M16,7 H21 V17 H16 Z M3,12 H1 M21,12 H23"},
  {"NavStandardInterface","M3,7 H8 V17 H3 Z M8,10 H11 M8,14 H11 M13,10 H16 M13,14 H16 M16,7 H21 V17 H16 Z M3,12 H1 M21,12 H23"},
  {"NavRobotPose","M3,21 H17 M7,21 V18 A3,3 0 0 1 13,18 V21 M8,15 L7,10 13,5 19,7 M11,15 L10,11 14,8 18,9 M19,7 L21,8 20,12 M18,9 L17,11"},
  {"NavCollisionModel","M8,3 H16 V8 H8 Z M9,8 L4,12 V18 L8,20 M15,8 L20,12 V18 L16,20 M9,13 H15 V20 H9 Z"},
  {"NavSceneLocator","M8,4 H4 V8 M16,4 H20 V8 M20,16 V20 H16 M8,20 H4 V16 M12,8 V16 M8,12 H16"},
  {"NavIo","M3,5 H21 V19 H3 Z M3,10 H21 M3,14.5 H21 M9,10 V19 M15,10 V19"},
  {"NavProblemBoard","M3,4 H21 V19 H3 Z M6,15 L10,10 14,14 17,11 20,15 M15,7 H17"},
  {"NavExport","M3,7 V5 H10 L12,7 H21 V20 H3 Z M7,11 H16 M7,15 H14"}
 };
 void SetWorkspaceNavIcon(Button button,string label,string iconKey=null){
  string shape;
  if(!workspaceNavIcons.TryGetValue(iconKey??button.Name,out shape))return;
  var row=new StackPanel{Orientation=Orientation.Horizontal};
  var icon=new System.Windows.Shapes.Path{Data=Geometry.Parse(shape),Stretch=Stretch.Uniform,
   Width=20,Height=20,StrokeThickness=1.55,StrokeLineJoin=PenLineJoin.Round,
   StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
   VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,11,0)};
  icon.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,new System.Windows.Data.Binding("Foreground"){Source=button});
  row.Children.Add(icon);
  row.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center});
  button.Content=row;
 }
 void InitWorkspacePolish(){
  var root=E<Grid>("MainLayout");var header=root.Children.OfType<StackPanel>().First(x=>Grid.GetRow(x)==0&&Grid.GetColumn(x)==1);var bar=header.Children.OfType<DockPanel>().First();var old=bar.Children.OfType<TextBlock>().FirstOrDefault();if(old!=null)bar.Children.Remove(old);
  BuildConfigurationWorkspace();InitStationIoConfiguration();InitStandardInterfaceWorkspace();InitWorkspaceHelp();InitSolutionTransfer();
  workspaceSchemeButton=SLButton("配置方案",ShowSetupWorkspace);workspaceSchemeButton.MaxWidth=440;workspaceSchemeButton.HorizontalAlignment=HorizontalAlignment.Left;workspaceSchemeButton.HorizontalContentAlignment=HorizontalAlignment.Left;bar.Children.Add(workspaceSchemeButton);E<TextBox>("Solution").TextChanged+=(s,e)=>WorkspaceSchemeCaption();WorkspaceSchemeCaption();InitPendingNamesBadge(bar);MountIoWaitBanner();
  setupSteps.Children.Insert(0,WorkspaceEntryButtons());
  var side=(Panel)E<Button>("NavExport").Parent;var ids=new[]{"NavSetup","NavStationWorkspace","NavStationControl","NavRobotPose","NavCollisionModel","NavSceneLocator","NavIo","NavExport"};var labels=new[]{"配置区","标准接口","主控","机器人与 TCP","夹具模型","场景定位","IO 总表","方案与日志"};foreach(var id in ids)side.Children.Remove(E<Button>(id));for(int i=0;i<ids.Length;i++){if(i==1)side.Children.Add(new TextBlock { Text="操作区",FontSize=11,Foreground=GzcTheme.Brush("Foreground","#9DB1CB"),Margin=new Thickness(0,18,0,3) });var b=E<Button>(ids[i]);var text=b.Content as Panel;if(text!=null){var label=text.Children.OfType<TextBlock>().LastOrDefault();if(label!=null)label.Text=labels[i];}else b.Content=labels[i];b.Margin=new Thickness(-6,i==0?20:5,-6,0);System.Windows.Automation.AutomationProperties.SetName(b,labels[i]);side.Children.Add(b);}
  for(int i=0;i<ids.Length;i++)SetWorkspaceNavIcon(E<Button>(ids[i]),labels[i]);
  InitDebugWorkspace(side);
  InitProblemBoard(side);
  Action updateSetupHeader=()=>{
   var visibility=setupPage.Visibility==Visibility.Visible?Visibility.Visible:Visibility.Collapsed;
   workspaceSchemeButton.Visibility=E<Button>("SettingsShortcut").Visibility=connectionHeader.Visibility=visibility;
  };
  DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty,typeof(Grid)).AddValueChanged(setupPage,(s,e)=>updateSetupHeader());
  updateSetupHeader();
  UpdateStationWorkspaceNav();
  foreach(string id in new[]{"ModeLabel","SuiteHint","SolutionProfileHint"}){var hint=E<TextBlock>(id);hint.Visibility=Visibility.Collapsed;}
  var exportHint=E<TextBlock>("ExportHint");if(exportHint.Parent is Border)((Border)exportHint.Parent).Visibility=Visibility.Collapsed;
  var dependency=E<StackPanel>("DependencyReviewPanel");var parent=dependency.Parent as Panel;if(parent!=null){int index=parent.Children.IndexOf(dependency);parent.Children.Remove(dependency);workspaceDependencies=new Expander{Header="依赖与替换",Content=dependency,IsExpanded=false,Margin=new Thickness(0,12,0,0)};parent.Children.Insert(index,workspaceDependencies);dependencyRows.CollectionChanged+=(s,e)=>{if(!workspaceDependencies.IsExpanded&&e.NewItems!=null&&e.NewItems.OfType<DependencyRow>().Any(r=>!r.Found&&!r.ProfileOmitted))workspaceDependencies.IsExpanded=true;};}
  foreach(var pair in new[]{new[]{"InspectDependencies","检查依赖"},new[]{"ReplaceResourceFile","替换文件"},new[]{"ReplaceResourceFolder","替换文件夹"},new[]{"ApplySameResource","替换相同引用"},new[]{"ClearResourceReplacement","撤销替换"},new[]{"Start","预览并导出"}}){var button=E<Button>(pair[0]);button.Content=pair[1];}
  E<CheckBox>("IncludeSolutionData").Content="附带 data · 选择日期";
  I<TabControl>("Tabs").SelectionChanged+=(s,e)=>{if(e.OriginalSource==s)WorkspacePrimaryActions();};WorkspacePrimaryActions();
  CompactSelectedPoint();window.Loaded+=(s,e)=>{UpdateAmbientGlass();WorkspaceSchemeCaption();};
 }
 void CompactSelectedPoint(){if(selectedValues==null)return;var root=PageContentRoot(robotPage);var frame=root.Children.OfType<Border>().FirstOrDefault(b=>ActionTree(b).Contains(selectedValues));if(frame==null)return;int row=Grid.GetRow(frame);root.Children.Remove(frame);var section=new Expander{Header="Viz 定点取值 · 点选后自动展开",Content=frame,IsExpanded=false,Margin=new Thickness(0,0,0,8)};Grid.SetRow(section,row);root.Children.Add(section);selectedValues.TextChanged+=(s,e)=>{if(selectedValues.Text.Length>0)section.IsExpanded=true;};}
 void WorkspaceSchemeCaption(){if(workspaceSchemeButton==null)return;string path=E<TextBox>("Solution").Text.Trim().TrimEnd('\\','/');workspaceSchemeButton.Content=new TextBlock{Text=path.Length==0?"配置方案":"方案 · "+Path.GetFileName(path),TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=400};workspaceSchemeButton.ToolTip=path.Length==0?"打开配置区":"打开配置区\n"+path;}
 void WorkspacePrimaryActions(){foreach(var b in new[]{sceneCaptureButton,sceneRegisterButton,robotApply,convexGenerate,E<Button>("Start")}){if(b==null)continue;b.MinHeight=36;b.FontWeight=FontWeights.SemiBold;}}
}}
