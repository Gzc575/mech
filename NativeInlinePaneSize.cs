using System;using System.Collections.Generic;using System.IO;using System.Linq;using System.Windows;using System.Windows.Controls;using System.Windows.Controls.Primitives;using System.Windows.Input;using System.Windows.Media;
namespace MechMindExportTool {public partial class Tool {
 class InlinePaneSize {public Border Frame;public string Key;public double Height,DefaultHeight,WidthFraction;public Func<Window> Floating;}
 class InlineColumns {public string Key;public GridLength[] Defaults;public bool Restored;}
 readonly Dictionary<Grid,InlineColumns> inlineColumns=new Dictionary<Grid,InlineColumns>();
 readonly Dictionary<Grid,Grid> inlinePageRoots=new Dictionary<Grid,Grid>();readonly Dictionary<Border,InlinePaneSize> inlinePaneSizes=new Dictionary<Border,InlinePaneSize>();Dictionary<string,object> inlineSavedSizes;
 Grid PageContentRoot(Grid page){Grid root;return page!=null&&inlinePageRoots.TryGetValue(page,out root)?root:page;}
 ScrollViewer MakePageScrollable(Grid page){
  var content=new Grid();foreach(var row in page.RowDefinitions.ToArray()){page.RowDefinitions.Remove(row);row.Height=GridLength.Auto;content.RowDefinitions.Add(row);}foreach(UIElement child in page.Children.Cast<UIElement>().ToArray()){page.Children.Remove(child);content.Children.Add(child);}
  var scroll=new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,CanContentScroll=false,PanningMode=PanningMode.VerticalOnly};page.Children.Add(scroll);inlinePageRoots[page]=content;
  scroll.PreviewMouseWheel+=(s,e)=>{if(e.Handled)return;for(var node=e.OriginalSource as DependencyObject;node!=null;node=node is Visual||node is System.Windows.Media.Media3D.Visual3D?VisualTreeHelper.GetParent(node):LogicalTreeHelper.GetParent(node)){var box=node as TextBox;if(box!=null&&box.IsKeyboardFocusWithin)return;}var inner=FindIoScroll(e.OriginalSource as DependencyObject);if(inner==null||inner==scroll)return;bool move=e.Delta<0?inner.VerticalOffset<inner.ScrollableHeight-.5:inner.VerticalOffset>.5;if(move&&inner.ComputedVerticalScrollBarVisibility==Visibility.Visible)return;scroll.ScrollToVerticalOffset(scroll.VerticalOffset-e.Delta*.65);e.Handled=true;};return scroll;
 }
 void InitInlinePaneSizes(){
  try{inlineSavedSizes=Json.Read(File.ReadAllText(Path.Combine(settingsFolder,"inline_panes.json")));}catch{inlineSavedSizes=new Dictionary<string,object>();}
  InitIoPaneSizes();
  MakePageScrollable(robotPage);MakePageScrollable(scenePage);MakePageScrollable(convexPage);
  foreach(var pane in robotPanes)MakePaneResizable(pane.Frame,"robot_"+pane.Key,560,()=>pane.FloatWindow);
  foreach(var pane in scenePanes)MakePaneResizable(pane.Frame,"scene_"+pane.Key,pane.Key=="model"?660:pane.Key=="photo"?300:380,()=>pane.FloatWindow);
  foreach(var row in sceneSideGrid.RowDefinitions)row.Height=GridLength.Auto;foreach(var splitter in sceneSideGrid.Children.OfType<GridSplitter>())splitter.Visibility=Visibility.Collapsed;
  var convexBody=PageContentRoot(convexPage).Children.OfType<Grid>().FirstOrDefault(g=>g.ColumnDefinitions.Count>=3);
  if(convexBody!=null)foreach(var frame in convexBody.Children.OfType<Border>()){
   int column=Grid.GetColumn(frame);
   string key="convex_"+column,title=column==0?"夹具三维模型":"夹具参数与结果";
   RegisterWorkspacePane(key,title,()=>frame,grip:WorkspaceSourceGrip(frame,title),addButton:true);
   MakePaneResizable(frame,key,660,null);
  }
 }
 void MakePaneResizable(Border frame,string key,double height,Func<Window> floating){
  if(inlinePaneSizes.ContainsKey(frame))return;
  var saved=Json.Value(inlineSavedSizes,key) as Dictionary<string,object>;var size=new InlinePaneSize{Frame=frame,Key=key,Height=Json.Num(saved,"height",height),DefaultHeight=height,WidthFraction=Json.Num(saved,"width_fraction"),Floating=floating};if(Double.IsNaN(size.Height)||Double.IsInfinity(size.Height)||size.Height<200)size.Height=height;inlinePaneSizes[frame]=size;
  RegisterInlineColumns(size);
  var content=frame.Child as FrameworkElement;frame.Child=null;var dock=new DockPanel();var footer=new Grid{Height=16};var vertical=new Thumb{Cursor=Cursors.SizeNS,ToolTip="上下拖动调整面板高度；增大后下方内容顺延，可滚动查看",Template=IoResizeTemplate(false)};System.Windows.Automation.AutomationProperties.SetName(vertical,key+" 面板高度");footer.Children.Add(vertical);var corner=new Thumb{Width=22,HorizontalAlignment=HorizontalAlignment.Right,Cursor=Cursors.SizeNWSE,ToolTip="拖动调整面板宽度和高度",Template=IoResizeTemplate(true)};System.Windows.Automation.AutomationProperties.SetName(corner,key+" 面板大小");footer.Children.Add(corner);DockPanel.SetDock(footer,Dock.Bottom);dock.Children.Add(footer);dock.Children.Add(content);frame.Child=dock;frame.Height=size.Height;frame.MaxHeight=Double.PositiveInfinity;frame.MinHeight=200;frame.VerticalAlignment=VerticalAlignment.Top;
  vertical.DragDelta+=(s,e)=>{ResizeInlinePane(frame,0,e.VerticalChange);e.Handled=true;};corner.DragDelta+=(s,e)=>{ResizeInlinePane(frame,e.HorizontalChange,e.VerticalChange);e.Handled=true;};vertical.DragCompleted+=(s,e)=>SaveInlinePaneSizes();corner.DragCompleted+=(s,e)=>SaveInlinePaneSizes();
  var resetMenu=new ContextMenu();var resetItem=new MenuItem{Header="还原此页面板大小"};resetItem.Click+=(s,e)=>{if(key.StartsWith("scene_"))ResetSceneLayout();else if(key.StartsWith("io_"))ResetIoPaneSizes();else ResetInlinePaneSizes(key.StartsWith("robot_")?"robot_":key.StartsWith("convex_")?"convex_":key);};resetMenu.Items.Add(resetItem);footer.ContextMenu=resetMenu;
  frame.Loaded+=(s,e)=>{if(size.WidthFraction<=0||size.WidthFraction>=1||size.Floating!=null&&size.Floating()!=null)return;ResizeInlineWidth(size,0,true);};
 }
 Grid InlineColumnGrid(InlinePaneSize size){FrameworkElement child=size.Frame;for(var parent=child.Parent as FrameworkElement;parent!=null;child=parent,parent=parent.Parent as FrameworkElement){var grid=parent as Grid;if(grid!=null&&grid.ColumnDefinitions.Count>=3&&Grid.GetColumn(child)%2==0)return grid;}return null;}
 void RegisterInlineColumns(InlinePaneSize size){var grid=InlineColumnGrid(size);if(grid==null||inlineColumns.ContainsKey(grid))return;var columns=new InlineColumns{Key="__columns_"+size.Key,Defaults=grid.ColumnDefinitions.Select(c=>c.Width).ToArray()};inlineColumns[grid]=columns;var saved=Json.Rows(Json.Value(inlineSavedSizes,columns.Key));if(saved.Count!=columns.Defaults.Length)return;var widths=new List<GridLength>();foreach(var item in saved){double value=Json.Num(item,"value",Double.NaN);int unit=(int)Json.Num(item,"unit",-1);if(Double.IsNaN(value)||Double.IsInfinity(value)||value<0||unit<0||unit>2)return;widths.Add(new GridLength(value,(GridUnitType)unit));}for(int i=0;i<widths.Count;i++)grid.ColumnDefinitions[i].Width=widths[i];columns.Restored=true;}
 void ResizeInlinePane(Border frame,double dx,double dy){InlinePaneSize size;if(!inlinePaneSizes.TryGetValue(frame,out size))return;if(debugWorkspace!=null&&debugWorkspace.Resize(frame,dx,dy))return;var pop=size.Floating==null?null:size.Floating();if(pop!=null){pop.Height=Math.Max(pop.MinHeight,pop.ActualHeight+dy);if(dx!=0)pop.Width=Math.Max(pop.MinWidth,pop.ActualWidth+dx);return;}size.Height=Math.Max(200,(Double.IsNaN(frame.Height)?frame.ActualHeight:frame.Height)+dy);frame.Height=size.Height;if(dx!=0)ResizeInlineWidth(size,dx,false);}
 void ResizeInlineWidth(InlinePaneSize size,double dx,bool restoring){
  var registered=InlineColumnGrid(size);InlineColumns persisted;if(restoring&&registered!=null&&inlineColumns.TryGetValue(registered,out persisted)&&persisted.Restored)return;
  FrameworkElement child=size.Frame;for(var parent=child.Parent as FrameworkElement;parent!=null;child=parent,parent=parent.Parent as FrameworkElement){var grid=parent as Grid;if(grid==null||grid.ColumnDefinitions.Count<3)continue;int column=Grid.GetColumn(child);var indexes=Enumerable.Range(0,grid.ColumnDefinitions.Count).Where(i=>i%2==0).ToArray();if(!indexes.Contains(column))continue;int other=indexes.FirstOrDefault(i=>i>column);if(other==0)other=indexes.First(i=>i!=column);var a=grid.ColumnDefinitions[column];var b=grid.ColumnDefinitions[other];double total=a.ActualWidth+b.ActualWidth;if(total<=0)return;double minimum=Math.Max(200,a.MinWidth),remaining=Math.Max(200,b.MinWidth);if(total<minimum+remaining)return;double requested=restoring?size.WidthFraction*total:a.ActualWidth+dx;double value=Math.Max(minimum,Math.Min(total-remaining,requested));a.Width=new GridLength(value,GridUnitType.Star);b.Width=new GridLength(total-value,GridUnitType.Star);size.WidthFraction=value/total;SyncInlinePairWidths(grid,column,other,value,total);return;}
 }
 void InlinePaneFloating(GzcPane pane,bool floating){InlinePaneSize size;if(!inlinePaneSizes.TryGetValue(pane.Frame,out size))return;pane.Frame.Height=floating?Double.NaN:size.Height;pane.Frame.VerticalAlignment=floating?VerticalAlignment.Stretch:VerticalAlignment.Top;}
 void SyncInlinePairWidths(Grid grid,int column,int other,double width,double total){
  foreach(var item in inlinePaneSizes.Values){FrameworkElement child=item.Frame;
   while(child.Parent is FrameworkElement&&child.Parent!=grid)child=(FrameworkElement)child.Parent;
   if(child.Parent!=grid)continue;int index=Grid.GetColumn(child);
   if(index==column)item.WidthFraction=width/total;else if(index==other)item.WidthFraction=(total-width)/total;
  }
 }
 void ResetInlinePaneSizes(string prefix){foreach(var size in inlinePaneSizes.Values.Where(x=>x.Key.StartsWith(prefix))){size.Height=size.DefaultHeight;size.WidthFraction=0;if(size.Floating==null||size.Floating()==null)size.Frame.Height=size.Height;}foreach(var pair in inlineColumns.Where(p=>p.Value.Key.StartsWith("__columns_"+prefix)))for(int i=0;i<pair.Value.Defaults.Length;i++)pair.Key.ColumnDefinitions[i].Width=pair.Value.Defaults[i];if(sceneSideGrid!=null)foreach(var row in sceneSideGrid.RowDefinitions)row.Height=GridLength.Auto;SaveInlinePaneSizes();}
 void ReleaseInlinePane(Border frame){SaveInlinePaneSizes();inlinePaneSizes.Remove(frame);}
 void SaveInlinePaneSizes(){try{if(inlineSavedSizes==null)inlineSavedSizes=new Dictionary<string,object>();foreach(var size in inlinePaneSizes.Values)inlineSavedSizes[size.Key]=new Dictionary<string,object>{{"height",size.Height},{"width_fraction",size.WidthFraction}};foreach(var pair in inlineColumns){if(sceneFocus&&pair.Key==sceneDockGrid)continue;inlineSavedSizes[pair.Value.Key]=pair.Key.ColumnDefinitions.Select(c=>new{value=c.Width.Value,unit=(int)c.Width.GridUnitType}).ToArray();}Directory.CreateDirectory(settingsFolder);File.WriteAllText(Path.Combine(settingsFolder,"inline_panes.json"),Json.Write(inlineSavedSizes));}catch{}}
}}

