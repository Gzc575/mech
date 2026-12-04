using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
namespace MechMindExportTool {public partial class Tool {
 class IoPanePair {public Grid Grid;public Border Left,Right;public string Key;public double Height;}
 readonly List<IoPanePair> ioPanePairs=new List<IoPanePair>();Border ioHistoryPane;
 void RegisterIoPanePair(Grid grid,Border left,Border right,string key,double height,FrameworkElement leftGrip=null,FrameworkElement rightGrip=null){
  grid.ColumnDefinitions.Clear();grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(key=="io_overview"?3:1,GridUnitType.Star),MinWidth=230});grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(8)});grid.ColumnDefinitions.Add(new ColumnDefinition{MinWidth=200});
  Grid.SetColumn(left,0);Grid.SetColumn(right,2);left.Margin=new Thickness(0);right.Margin=new Thickness(0);
  var splitter=new GridSplitter{Width=8,HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,ResizeDirection=GridResizeDirection.Columns,ResizeBehavior=GridResizeBehavior.PreviousAndNext,Background=Brushes.Transparent,Cursor=Cursors.SizeWE,ToolTip="从卡片间隙左右拖动"};
  var hitArea=new FrameworkElementFactory(typeof(Border));
  hitArea.SetValue(Border.BackgroundProperty,Brushes.Transparent);
  splitter.Template=new ControlTemplate(typeof(GridSplitter)){VisualTree=hitArea};
  Grid.SetColumn(splitter,1);grid.Children.Add(splitter);
  System.Windows.Automation.AutomationProperties.SetName(splitter,key+" 宽度分隔条");
  ioPanePairs.Add(new IoPanePair{Grid=grid,Left=left,Right=right,Key=key,Height=height});
  var titles=key=="io_link"?new[]{"联动 DO","本轮 DI 变化"}:
   key=="io_overview"?new[]{"IO 总表","试点与点位详情"}:new[]{"PLC 输出","PLC 输入"};
  RegisterWorkspacePane(key+"_left",titles[0],()=>left,grip:leftGrip??WorkspaceSourceGrip(left,titles[0]),addButton:true);
  RegisterWorkspacePane(key+"_right",titles[1],()=>right,grip:rightGrip??WorkspaceSourceGrip(right,titles[1]),addButton:true);
  splitter.DragCompleted+=(s,e)=>{grid.UpdateLayout();InlinePaneSize a,b;double total=grid.ColumnDefinitions[0].ActualWidth+grid.ColumnDefinitions[2].ActualWidth;
   if(total>0&&inlinePaneSizes.TryGetValue(left,out a)&&inlinePaneSizes.TryGetValue(right,out b)){a.WidthFraction=grid.ColumnDefinitions[0].ActualWidth/total;b.WidthFraction=grid.ColumnDefinitions[2].ActualWidth/total;SaveInlinePaneSizes();}
   if(!e.Canceled&&Math.Abs(e.HorizontalChange)>1&&SystemParameters.ClientAreaAnimation&&pressFeedback&&appearanceIntensity>0){
    AnimateIoPaneEdge(left,1);AnimateIoPaneEdge(right,0);
   }
  };
 }
 void AnimateIoPaneEdge(Border pane,double anchor){
  if(pane.RenderTransform is TransformGroup)return;
  var scale=new ScaleTransform();
  var previous=pane.RenderTransform;
  // Scale the two rounded edges briefly without changing the saved widths.
  var group=new TransformGroup();group.Children.Add(previous);
  scale.CenterX=pane.ActualWidth*anchor;scale.CenterY=pane.ActualHeight/2;group.Children.Add(scale);
  pane.RenderTransform=group;
  var pulse=new DoubleAnimationUsingKeyFrames{FillBehavior=FillBehavior.Stop};
  pulse.KeyFrames.Add(new EasingDoubleKeyFrame(.993,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(70))));
  pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1.002,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(150))));
  pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(230))));
  pulse.Completed+=(s,e)=>{if(ReferenceEquals(pane.RenderTransform,group))pane.RenderTransform=previous;};
  scale.BeginAnimation(ScaleTransform.ScaleXProperty,pulse);
 }
 void InitIoPaneSizes(){
  foreach(var pair in ioPanePairs){MakePaneResizable(pair.Left,pair.Key+"_left",pair.Height,null);MakePaneResizable(pair.Right,pair.Key+"_right",pair.Height,null);}
  if(ioHistoryPane!=null){
   RegisterWorkspacePane("io_direct_history","DI 连续变化记录",()=>ioHistoryPane,grip:WorkspaceSourceGrip(ioHistoryPane,"DI 变化记录"),addButton:true);
   MakePaneResizable(ioHistoryPane,"io_direct_history",220,null);var dock=ioHistoryPane.Child as DockPanel;var footer=dock.Children.OfType<Grid>().First();footer.Children.OfType<Thumb>().Last().Visibility=Visibility.Collapsed;
  }
 }
 void ResetIoPaneSizes(){ResetInlinePaneSizes("io_");foreach(var pair in ioPanePairs){pair.Grid.ColumnDefinitions[0].Width=new GridLength(pair.Key=="io_overview"?3:1,GridUnitType.Star);pair.Grid.ColumnDefinitions[2].Width=new GridLength(1,GridUnitType.Star);}SaveInlinePaneSizes();}
}}
