using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace MechMindExportTool {
public static class GzcIoCardSize {
 public static readonly DependencyProperty WidthProperty=DependencyProperty.RegisterAttached("Width",typeof(double),typeof(GzcIoCardSize),new FrameworkPropertyMetadata(168.0,FrameworkPropertyMetadataOptions.Inherits));
 public static double GetWidth(DependencyObject x){return (double)x.GetValue(WidthProperty);}public static void SetWidth(DependencyObject x,double value){x.SetValue(WidthProperty,value);}
 public static readonly DependencyProperty HeightProperty=DependencyProperty.RegisterAttached("Height",typeof(double),typeof(GzcIoCardSize),new FrameworkPropertyMetadata(76.0,FrameworkPropertyMetadataOptions.Inherits));
 public static double GetHeight(DependencyObject x){return (double)x.GetValue(HeightProperty);}public static void SetHeight(DependencyObject x,double value){x.SetValue(HeightProperty,value);}
}
public partial class Tool {
 ScrollViewer ioPageScroll;Grid ioScrollContent;double doCardWidth=168,diCardWidth=168,doCardHeight=76,diCardHeight=76;
 void InitIoPageLayout(){
  var root=(Grid)io;ioScrollContent=new Grid();foreach(var row in root.RowDefinitions.ToArray()){root.RowDefinitions.Remove(row);row.Height=GridLength.Auto;ioScrollContent.RowDefinitions.Add(row);}foreach(UIElement child in root.Children.Cast<UIElement>().ToArray()){root.Children.Remove(child);ioScrollContent.Children.Add(child);}ioPageScroll=new ScrollViewer{Content=ioScrollContent,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,PanningMode=PanningMode.VerticalOnly,CanContentScroll=false};root.Children.Add(ioPageScroll);
  var all=allIoTab.Content as Grid;if(all!=null)foreach(var row in all.RowDefinitions)row.Height=GridLength.Auto;
  foreach(var area in ioAreas)ConfigureIoArea(area);
  foreach(string name in new[]{"DoCards","DiCards","HomeDoCards","HomeDiCards","LinkDoCards","LinkDiCards"}){var items=I<ItemsControl>(name);items.SizeChanged+=(s,e)=>ApplyIoCardSize();}
  ioPageScroll.PreviewMouseWheel+=(s,e)=>{if(e.Handled||(Keyboard.Modifiers&ModifierKeys.Control)!=0)return;var inner=FindIoScroll(e.OriginalSource as DependencyObject);if(inner==null||inner==ioPageScroll)return;bool canMove=e.Delta<0?inner.VerticalOffset<inner.ScrollableHeight-.5:inner.VerticalOffset>.5;if(canMove&&inner.ComputedVerticalScrollBarVisibility==Visibility.Visible)return;ioPageScroll.ScrollToVerticalOffset(ioPageScroll.VerticalOffset-e.Delta*.65);e.Handled=true;};
  InstallIoCardEvents(io);foreach(var area in ioAreas)InstallIoCardEvents(area.Body);
  I<TabControl>("Tabs").SelectionChanged+=(s,e)=>{if(e.OriginalSource!=s)return;UpdateIoTabHeight();ioPageScroll.ScrollToTop();};io.SizeChanged+=(s,e)=>UpdateIoTabHeight();ioPageScroll.ScrollChanged+=(s,e)=>{if(e.ViewportHeightChange!=0)UpdateIoTabHeight();};RestoreIoAreaLayout();ApplyIoCardSize();UpdateIoTabHeight();
 }
 readonly HashSet<FrameworkElement> ioSizeEventHosts=new HashSet<FrameworkElement>();
 void InstallIoCardEvents(FrameworkElement host){if(!ioSizeEventHosts.Add(host))return;host.AddHandler(Thumb.DragDeltaEvent,new DragDeltaEventHandler((s,e)=>{var thumb=e.OriginalSource as Thumb;if(thumb==null||Convert.ToString(thumb.Tag)!="GzcIoCardGrip")return;var channel=thumb.DataContext as IoChannel;if(channel!=null)ResizeIoCards(channel.Kind=="DO",e.HorizontalChange,e.VerticalChange);e.Handled=true;}));host.AddHandler(Thumb.DragCompletedEvent,new DragCompletedEventHandler((s,e)=>{var thumb=e.OriginalSource as Thumb;if(thumb!=null&&Convert.ToString(thumb.Tag)=="GzcIoCardGrip"){SaveIoAreaLayout();e.Handled=true;}}));}
 ScrollViewer FindIoScroll(DependencyObject node){for(var n=node;n!=null;){var scroll=n as ScrollViewer;if(scroll!=null)return scroll;n=n is Visual||n is System.Windows.Media.Media3D.Visual3D?VisualTreeHelper.GetParent(n):LogicalTreeHelper.GetParent(n);}return null;}
 void UpdateIoTabHeight(){
  var tabs=I<TabControl>("Tabs");
  if(ioBoardTab!=null&&tabs.SelectedItem==ioBoardTab){
   tabs.Height=Math.Max(535,io.ActualHeight-108);return;
  }
  if(tabs.SelectedItem==ioOverviewTab){
   // Each module owns its height; the outer page scrolls instead of clipping it.
   tabs.Height=double.NaN;
  }else tabs.Height=tabs.SelectedItem==directIoTab||tabs.SelectedItem==allIoTab||tabs.SelectedItem==homeTab||tabs.SelectedItem==ioLinkTab?double.NaN:Math.Max(650,io.ActualHeight-120);
 }
 void ConfigureIoArea(GzcIoArea area){
  var body=(Grid)area.Body;foreach(var row in body.RowDefinitions)row.Height=GridLength.Auto;
  var name=area==ioAreas[0]?"DoCards":"DiCards";var items=I<ItemsControl>(name);var old=items.Parent as ScrollViewer;if(old!=null){old.Content=null;var parent=old.Parent as Grid;if(parent!=null){parent.Children.Remove(old);parent.Children.Insert(0,items);}}
  area.Scroll=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,CanContentScroll=false};
  area.Host.Child=null;var wrapper=new Grid();wrapper.RowDefinitions.Add(new RowDefinition());wrapper.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});wrapper.Children.Add(area.Scroll);
  var grip=new Thumb{Height=18,Cursor=Cursors.SizeNS,HorizontalAlignment=HorizontalAlignment.Stretch,ToolTip="拖动调整面板高度；右下角同时调整宽度",Tag="GzcIoAreaHeight"};grip.Template=IoResizeTemplate(false);Grid.SetRow(grip,1);wrapper.Children.Add(grip);grip.DragDelta+=(s,e)=>{ResizeIoArea(area,0,e.VerticalChange);e.Handled=true;};grip.DragCompleted+=(s,e)=>SaveIoAreaLayout();
  var corner=new Thumb{Width=22,Height=18,Cursor=Cursors.SizeNWSE,HorizontalAlignment=HorizontalAlignment.Right,Tag="GzcIoAreaCorner",ToolTip="拖动调整面板宽度和高度"};corner.Template=IoResizeTemplate(true);Grid.SetRow(corner,1);wrapper.Children.Add(corner);corner.DragDelta+=(s,e)=>{ResizeIoArea(area,e.HorizontalChange,e.VerticalChange);e.Handled=true;};corner.DragCompleted+=(s,e)=>SaveIoAreaLayout();
  area.Body=wrapper;area.Host.Child=wrapper;area.Host.Height=520;area.Host.VerticalAlignment=VerticalAlignment.Top;
 }
 ControlTemplate IoResizeTemplate(bool corner){var template=new ControlTemplate(typeof(Thumb));var grid=new FrameworkElementFactory(typeof(Grid));grid.SetValue(Panel.BackgroundProperty,Brushes.Transparent);var text=new FrameworkElementFactory(typeof(TextBlock));text.SetValue(TextBlock.TextProperty,corner?"◢":"···");text.SetValue(TextBlock.HorizontalAlignmentProperty,HorizontalAlignment.Center);text.SetValue(TextBlock.VerticalAlignmentProperty,VerticalAlignment.Center);text.SetValue(TextBlock.ForegroundProperty,GzcTheme.Brush("Foreground","#718198"));text.SetValue(TextBlock.FontSizeProperty,13.0);grid.AppendChild(text);template.VisualTree=grid;return template;}
 void ResizeIoArea(GzcIoArea area,double dx,double dy){if(area.Floating!=null){area.Floating.Height=Math.Max(area.Floating.MinHeight,area.Floating.ActualHeight+dy);if(dx!=0)area.Floating.Width=Math.Max(area.Floating.MinWidth,area.Floating.ActualWidth+dx);return;}area.Host.Height=Math.Max(240,area.Host.ActualHeight+dy);if(dx!=0&&ioAreaGrid!=null){double total=ioAreaGrid.ColumnDefinitions[0].ActualWidth+ioAreaGrid.ColumnDefinitions[2].ActualWidth;int col=Grid.GetColumn(area.Host);double width=ioAreaGrid.ColumnDefinitions[col].ActualWidth+dx;double desired=Math.Max(Math.Min(230,total/2),Math.Min(total-Math.Min(230,total/2),width));ioAreaGrid.ColumnDefinitions[col].Width=new GridLength(desired,GridUnitType.Star);ioAreaGrid.ColumnDefinitions[col==0?2:0].Width=new GridLength(Math.Max(1,total-desired),GridUnitType.Star);}}
 void ResizeIoCards(bool output,double dx,double dy){if(output){doCardWidth=Math.Max(120,doCardWidth+dx);doCardHeight=Math.Max(60,doCardHeight+dy);}else{diCardWidth=Math.Max(120,diCardWidth+dx);diCardHeight=Math.Max(60,diCardHeight+dy);}ApplyIoCardSize();}
 void ApplyIoCardSize(){foreach(string name in new[]{"DoCards","DiCards","HomeDoCards","HomeDiCards","LinkDoCards","LinkDiCards"}){var items=io.FindName(name) as ItemsControl;if(items==null)continue;bool output=name.Contains("Do");double width=output?doCardWidth:diCardWidth;if(items.ActualWidth>8)width=Math.Min(width,Math.Max(120,items.ActualWidth-8));GzcIoCardSize.SetWidth(items,width);GzcIoCardSize.SetHeight(items,output?doCardHeight:diCardHeight);}}
}
}
