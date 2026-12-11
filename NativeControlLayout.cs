using System;using System.Linq;using System.Windows;using System.Windows.Controls;using System.Windows.Media;
namespace MechMindExportTool {public partial class Tool {
 Grid ControlAlignedRow(string label,FrameworkElement editor,params FrameworkElement[] actions){var row=new Grid{Margin=new Thickness(0,4,0,6)};row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(180)});row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(112)});row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});var title=SLText(label);title.Margin=new Thickness(0,0,12,0);title.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(title);if(editor!=null){editor.Width=double.NaN;editor.Height=40;editor.Margin=new Thickness(0,0,12,0);editor.VerticalAlignment=VerticalAlignment.Center;if(editor is TextBox){var input=(TextBox)editor;input.Padding=new Thickness(9,5,9,5);input.VerticalContentAlignment=VerticalAlignment.Center;}Grid.SetColumn(editor,1);row.Children.Add(editor);}var buttons=new WrapPanel{VerticalAlignment=VerticalAlignment.Center};foreach(var action in actions){action.Margin=new Thickness(0,0,8,0);action.Height=40;action.VerticalAlignment=VerticalAlignment.Center;buttons.Children.Add(action);}Grid.SetColumn(buttons,editor==null?1:2);if(editor==null)Grid.SetColumnSpan(buttons,2);row.Children.Add(buttons);return row;}
 void BuildRobotSetupToolbar(){
  var dock=robotPage.Children.OfType<DockPanel>().First(x=>Grid.GetRow(x)==1);
  var old=dock.Children.OfType<WrapPanel>().First();
  var actions=old.Children.OfType<FrameworkElement>().ToList();
  old.Children.Clear();
  var setup=new StackPanel{Margin=new Thickness(0,4,0,5)};
  var targets=BuildRobotTargetBar();
  var main=new WrapPanel();
  var extra=new WrapPanel();
  foreach(var action in actions){
   string title=action is Button?Convert.ToString(((Button)action).Content):"";
   (title=="同步 Viz"||action==robotConnect?main:extra).Children.Add(action);
  }
  main.Children.Add(SLButton("机器人控制",ShowRobotControl));
  main.Children.Add(robotCopyTarget);
  setup.Children.Add(main);
  robotReadback=RPText("实机 TCP · 未连接或读回过期");
  robotReadback.TextWrapping=TextWrapping.Wrap;
  setup.Children.Add(robotReadback);
  setup.Children.Add(targets);
  robotTargetStatus=RPText("同步 Viz 后读取当前方案工件库。");
  setup.Children.Add(robotTargetStatus);
  extra.Children.Add(SLButton("选用 Viz 夹具",()=>SceneChooseVizTool()));
  extra.Children.Add(SLButton("夹具模型",()=>SetupJump("NavCollisionModel")));
  extra.Children.Add(SLButton("聚焦夹具 / TCP",()=>FocusToolView(true)));
  setup.Children.Add(ConfigurationOptions("其他操作","跟随视图 · 夹具 · 定点取值 · 仿真应用",extra));
  dock.Children.Remove(old);
  DockPanel.SetDock(setup,Dock.Top);
  dock.Children.Insert(0,setup);
  RobotChooseTargetKind(false);
 }
}}
