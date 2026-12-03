using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
namespace MechMindExportTool {public partial class Tool {
 class IoPanePair {public Grid Grid;public Border Left,Right;public string Key;public double Height;}
 readonly List<IoPanePair> ioPanePairs=new List<IoPanePair>();Border ioHistoryPane;
 void RegisterIoPanePair(Grid grid,Border left,Border right,string key,double height){
  grid.ColumnDefinitions.Clear();grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(key=="io_overview"?3:1,GridUnitType.Star),MinWidth=230});grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(8)});grid.ColumnDefinitions.Add(new ColumnDefinition{MinWidth=200});
  Grid.SetColumn(left,0);Grid.SetColumn(right,2);left.Margin=new Thickness(0);right.Margin=new Thickness(0);
  var splitter=new GridSplitter{Width=8,HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,ResizeDirection=GridResizeDirection.Columns,ResizeBehavior=GridResizeBehavior.PreviousAndNext,Background=GzcTheme.Brush("Border","#D4DFEA"),Cursor=Cursors.SizeWE,ToolTip="左右拖动调整区域宽度"};Grid.SetColumn(splitter,1);grid.Children.Add(splitter);
  System.Windows.Automation.AutomationProperties.SetName(splitter,key+" 宽度分隔条");
  ioPanePairs.Add(new IoPanePair{Grid=grid,Left=left,Right=right,Key=key,Height=height});
  splitter.DragCompleted+=(s,e)=>{grid.UpdateLayout();InlinePaneSize a,b;double total=grid.ColumnDefinitions[0].ActualWidth+grid.ColumnDefinitions[2].ActualWidth;
   if(total>0&&inlinePaneSizes.TryGetValue(left,out a)&&inlinePaneSizes.TryGetValue(right,out b)){a.WidthFraction=grid.ColumnDefinitions[0].ActualWidth/total;b.WidthFraction=grid.ColumnDefinitions[2].ActualWidth/total;SaveInlinePaneSizes();}};
 }
 void InitIoPaneSizes(){
  foreach(var pair in ioPanePairs){MakePaneResizable(pair.Left,pair.Key+"_left",pair.Height,null);MakePaneResizable(pair.Right,pair.Key+"_right",pair.Height,null);}
  if(ioHistoryPane!=null){MakePaneResizable(ioHistoryPane,"io_direct_history",220,null);var dock=ioHistoryPane.Child as DockPanel;var footer=dock.Children.OfType<Grid>().First();footer.Children.OfType<Thumb>().Last().Visibility=Visibility.Collapsed;}
 }
 void ResetIoPaneSizes(){ResetInlinePaneSizes("io_");foreach(var pair in ioPanePairs){pair.Grid.ColumnDefinitions[0].Width=new GridLength(pair.Key=="io_overview"?3:1,GridUnitType.Star);pair.Grid.ColumnDefinitions[2].Width=new GridLength(1,GridUnitType.Star);}SaveInlinePaneSizes();}
}}
