using System;
using System.Collections.Generic;
using System.IO;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace MechMindExportTool {
public class GzcIoArea {
 public Border Host;public ScrollViewer Scroll;public FrameworkElement Body;public Window Floating;public string Title;public Button FloatButton;public Thickness DockedMargin;
}
public partial class Tool {
 int ioRefreshDepth;bool ioFeedbackPending,ioDetailPending;
 Dictionary<string,object> bitsKeyA,bitsKeyB;Dictionary<string,int> bitsValueA,bitsValueB;int bitsGeneration=-1;string bitsSpace="";
 Dictionary<string,int> CachedSnapshotBits(Dictionary<string,object> ev){
  if(bitsGeneration!=mappingGeneration||bitsSpace!=panelPortSpace){bitsKeyA=bitsKeyB=null;bitsGeneration=mappingGeneration;bitsSpace=panelPortSpace;}
  return object.ReferenceEquals(ev,bitsKeyA)?bitsValueA:object.ReferenceEquals(ev,bitsKeyB)?bitsValueB:null;
 }
 void StoreSnapshotBits(Dictionary<string,object> ev,Dictionary<string,int> value){bitsKeyB=bitsKeyA;bitsValueB=bitsValueA;bitsKeyA=ev;bitsValueA=value;}
 void EndIoRefresh(){if(--ioRefreshDepth>0)return;bool feedback=ioFeedbackPending,detail=ioDetailPending;ioFeedbackPending=ioDetailPending=false;if(feedback)UpdatePanelFeedback();else if(detail)UpdateSignalDetail();}

 readonly List<GzcIoArea> ioAreas=new List<GzcIoArea>();Grid ioAreaGrid;
 bool restoringIoAreas;
 void InitWindowUsability(){GzcNumericWheel.InstallNamedEditors();EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,new RoutedEventHandler((s,e)=>{
  var w=s as Window;if(w==null)return;var owner=w;while(owner!=null&&owner!=window)owner=owner.Owner;if(owner!=window)return;
  w.ResizeMode=ResizeMode.CanResize;w.FontFamily=window.FontFamily;w.UseLayoutRounding=true;TextOptions.SetTextFormattingMode(w,TextFormattingMode.Display);w.MaxWidth=double.PositiveInfinity;w.MaxHeight=double.PositiveInfinity;
  if(w.MinWidth==0)w.MinWidth=300;if(w.MinHeight==0)w.MinHeight=200;
  w.Dispatcher.BeginInvoke(new Action(()=>ClampToolWindow(w)));
 }));InitIndustrialNavigation();}
 void InitIndustrialNavigation(){foreach(var id in new[]{"NavExport","NavIo","NavSceneLocator","NavCollisionModel","NavRobotPose"}){
  var button=E<Button>(id);string title=Convert.ToString(button.Content);var row=new StackPanel{Orientation=Orientation.Horizontal};string shape=id=="NavExport"?"M3,7 L3,20 L21,20 L21,7 L13,7 L10,4 L3,4 Z":id=="NavIo"?"M3,5 L21,5 M3,12 L21,12 M3,19 L21,19 M7,2 L7,8 M16,9 L16,15 M10,16 L10,22":"M12,2 L22,7 L22,17 L12,22 L2,17 L2,7 Z M2,7 L12,12 L22,7 M12,12 L12,22";
  var icon=new System.Windows.Shapes.Path{Data=Geometry.Parse(shape),Width=17,Height=17,Stretch=Stretch.Uniform,StrokeThickness=1.5,Margin=new Thickness(0,0,11,0),VerticalAlignment=VerticalAlignment.Center};icon.SetBinding(System.Windows.Shapes.Path.StrokeProperty,new System.Windows.Data.Binding("Foreground"){Source=button});row.Children.Add(icon);row.Children.Add(new TextBlock{Text=title,VerticalAlignment=VerticalAlignment.Center,FontSize=13});button.Content=row;button.Style=(Style)window.FindResource("NavButton");System.Windows.Automation.AutomationProperties.SetName(button,title);
  Action update=()=>{var brush=button.Background as SolidColorBrush;bool active=brush!=null&&GzcTheme.SourceColor(button.Background)==Color.FromRgb(35,61,93);button.Tag=active?"active":"idle";button.Foreground=GzcTheme.Map("Foreground",new SolidColorBrush(active?Colors.White:Color.FromRgb(173,196,215)));};DependencyPropertyDescriptor.FromProperty(Control.BackgroundProperty,typeof(Button)).AddValueChanged(button,(s,e)=>update());update();
 }}
 void ClampToolWindow(Window w){
  if(!w.IsVisible||w.WindowState!=WindowState.Normal)return;
  var handle=new WindowInteropHelper(w).Handle;if(handle==IntPtr.Zero)return;
  var bounds=System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;var source=PresentationSource.FromVisual(w);if(source==null||source.CompositionTarget==null)return;
  var transform=source.CompositionTarget.TransformFromDevice;var top=transform.Transform(new Point(bounds.Left,bounds.Top));var bottom=transform.Transform(new Point(bounds.Right,bounds.Bottom));double width=bottom.X-top.X,height=bottom.Y-top.Y;
  w.MinWidth=Math.Min(w.MinWidth,Math.Max(220,width-30));w.MinHeight=Math.Min(w.MinHeight,Math.Max(160,height-30));
  if(w.ActualWidth>width)w.Width=width;if(w.ActualHeight>height)w.Height=height;
  w.Left=Math.Max(top.X,Math.Min(w.Left,bottom.X-(double.IsNaN(w.Width)?w.ActualWidth:w.Width)));w.Top=Math.Max(top.Y,Math.Min(w.Top,bottom.Y-(double.IsNaN(w.Height)?w.ActualHeight:w.Height)));
 }
 bool GripHit(FrameworkElement grip,object source){var current=source as DependencyObject;while(current!=null&&current!=grip){if(current is ButtonBase||current is TextBoxBase||current is MenuItem)return false;current=VisualTreeHelper.GetParent(current);}return current==grip;}
 void InstallDragGrip(FrameworkElement grip,Func<Window> floating,Action undock,string format,string key){
  grip.Cursor=Cursors.SizeAll;grip.ToolTip="拖动标题换位；拖到空白处独立显示。独立窗口也可拖动此标题。";Point start=new Point();bool pressed=false;
  string workspaceKey=format=="GzcIoArea"?"io_area_"+key:format=="GzcDockPane"?"scene_"+key:format=="GzcRobotPane"?"robot_"+key:key;
  grip.PreviewMouseLeftButtonDown+=(s,e)=>{if(!GripHit(grip,e.OriginalSource)||WorkspaceHasPane(workspaceKey))return;var pop=floating();if(pop!=null){e.Handled=true;try{pop.DragMove();WorkspaceDropFloating(workspaceKey);}catch(InvalidOperationException){}return;}start=e.GetPosition(grip);pressed=true;grip.CaptureMouse();e.Handled=true;};
  grip.PreviewMouseLeftButtonUp+=(s,e)=>{if(!pressed)return;pressed=false;if(grip.IsMouseCaptured)grip.ReleaseMouseCapture();};
  grip.MouseMove+=(s,e)=>{if(!pressed||e.LeftButton!=MouseButtonState.Pressed||(e.GetPosition(grip)-start).Length<7)return;pressed=false;grip.ReleaseMouseCapture();var mouse=Mouse.GetPosition(window);double left=window.Left+mouse.X-80,top=window.Top+mouse.Y-20;var effect=DragDrop.DoDragDrop(grip,new DataObject(format,key),DragDropEffects.Move);if(effect==DragDropEffects.None){undock();var pop=floating();if(pop!=null){pop.Left=left;pop.Top=top;ClampToolWindow(pop);}}e.Handled=true;};
 }
 void InitIoDockArea(FrameworkElement inner,string title){
  DependencyObject current=inner;Border host=null;while(current!=null){host=current as Border;if(host!=null)break;var element=current as FrameworkElement;current=element!=null&&element.Parent!=null?element.Parent:VisualTreeHelper.GetParent(current);}if(host==null)return;
  var body=host.Child as Grid;if(body==null)return;var oldHead=body.Children.Cast<UIElement>().FirstOrDefault(x=>Grid.GetRow(x)==0);if(oldHead==null)return;
  var area=new GzcIoArea{Host=host,Body=body,Title=title};ioAreas.Add(area);var grip=new DockPanel{Background=GzcTheme.Map("Background",Brushes.Transparent)};body.Children.Remove(oldHead);var pop=SLButton("↗",()=>{if(area.Floating!=null)area.Floating.Close();else FloatIoArea(area);});pop.ToolTip="独立显示 / 返回主页面";pop.Padding=new Thickness(6,3,6,3);pop.Margin=new Thickness(4,0,4,0);area.FloatButton=pop;DockPanel.SetDock(pop,Dock.Right);grip.Children.Add(pop);var mark=new TextBlock{Text="⠿",Margin=new Thickness(0,0,7,0),VerticalAlignment=VerticalAlignment.Center,Foreground=GzcTheme.Map("Foreground",Brushes.SlateGray)};DockPanel.SetDock(mark,Dock.Left);grip.Children.Add(mark);grip.Children.Add(oldHead);body.Children.Add(grip);
  InstallDragGrip(grip,()=>area.Floating,()=>FloatIoArea(area),"GzcIoArea",title);
  RegisterWorkspacePane("io_area_"+title,title,()=>area.Body,()=>{if(area.Floating!=null)area.Floating.Close();},grip);
  host.AllowDrop=true;host.DragOver+=(s,e)=>{if(e.Data.GetDataPresent("GzcIoArea")){e.Effects=DragDropEffects.Move;e.Handled=true;}};host.Drop+=(s,e)=>{string key=e.Data.GetData("GzcIoArea") as string;var other=ioAreas.FirstOrDefault(a=>a.Title==key);if(other==null||other==area||other.Floating!=null||area.Floating!=null||other.Host.Parent!=host.Parent)return;int col=Grid.GetColumn(other.Host);Grid.SetColumn(other.Host,Grid.GetColumn(host));Grid.SetColumn(host,col);SaveIoAreaLayout();e.Effects=DragDropEffects.Move;e.Handled=true;};
  var menu=host.ContextMenu??new ContextMenu();var item=new MenuItem{Header="独立显示 "+title};item.Click+=(s,e)=>FloatIoArea(area);menu.Items.Add(item);host.ContextMenu=menu;
  if(ioAreas.Count==2){ioAreaGrid=host.Parent as Grid;if(ioAreaGrid!=null){ioAreaGrid.ColumnDefinitions.Insert(1,new ColumnDefinition{Width=new GridLength(8)});Grid.SetColumn(ioAreas[0].Host,0);Grid.SetColumn(ioAreas[1].Host,2);var split=new GridSplitter{Width=6,HorizontalAlignment=HorizontalAlignment.Stretch,ResizeDirection=GridResizeDirection.Columns,ResizeBehavior=GridResizeBehavior.PreviousAndNext,ShowsPreview=true,Opacity=.45,Background=GzcTheme.Brush("Border","#D4DFEA"),ToolTip="拖动调整 DO / DI 区域宽度"};Grid.SetColumn(split,1);ioAreaGrid.Children.Add(split);split.DragCompleted+=(s,e)=>SaveIoAreaLayout();RestoreIoAreaLayout();}
   var search=I<TextBox>("SignalSearch").Parent as Panel;if(search!=null)search.Children.Add(ActionButton("还原 IO 布局",ResetIoAreaLayout));}
 }
 void FloatIoArea(GzcIoArea area){
  if(WorkspaceHasPane("io_area_"+area.Title)){debugWorkspace.Float("io_area_"+area.Title);return;}
  if(area.Floating!=null){area.Floating.Activate();return;}area.DockedMargin=area.Body.Margin;area.Body.Margin=new Thickness(14);area.Host.Child=null;var placeholder=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};placeholder.Children.Add(SLText(area.Title+" 已独立显示"));placeholder.Children.Add(SLButton("返回主页面",()=>area.Floating.Close()));area.Host.Child=placeholder;
  var pop=new Window{Title="MECH-GZC · "+area.Title,Owner=window,Width=660,Height=650,MinWidth=300,MinHeight=260,Content=area.Body,ResizeMode=ResizeMode.CanResize,WindowStartupLocation=WindowStartupLocation.CenterOwner};pop.Resources.MergedDictionaries.Add(window.Resources);area.Floating=pop;area.FloatButton.Content="↙";
  pop.Closed+=(s,e)=>{pop.Content=null;area.Body.Margin=area.DockedMargin;area.Host.Child=area.Body;area.Floating=null;area.FloatButton.Content="↗";};pop.Show();
 }
 void SaveIoAreaLayout(){if(restoringIoAreas||ioAreaGrid==null)return;try{Directory.CreateDirectory(settingsFolder);File.WriteAllText(Path.Combine(settingsFolder,"io_layout.json"),Json.Write(new{left=ioAreaGrid.ColumnDefinitions[0].ActualWidth,right=ioAreaGrid.ColumnDefinitions[2].ActualWidth,do_column=Grid.GetColumn(ioAreas[0].Host),do_height=ioAreas[0].Host.Height,di_height=ioAreas[1].Host.Height,do_card_width=doCardWidth,do_card_height=doCardHeight,di_card_width=diCardWidth,di_card_height=diCardHeight}));}catch{}}
 void RestoreIoAreaLayout(){restoringIoAreas=true;try{var data=Json.Read(File.ReadAllText(Path.Combine(settingsFolder,"io_layout.json")));double left=Json.Num(data,"left"),right=Json.Num(data,"right");if(left>0&&right>0){ioAreaGrid.ColumnDefinitions[0].Width=new GridLength(left,GridUnitType.Star);ioAreaGrid.ColumnDefinitions[2].Width=new GridLength(right,GridUnitType.Star);}if(ioPageScroll!=null){ioAreas[0].Host.Height=IoLayoutNumber(data,"do_height",520,240);ioAreas[1].Host.Height=IoLayoutNumber(data,"di_height",520,240);doCardWidth=IoLayoutNumber(data,"do_card_width",168,120);diCardWidth=IoLayoutNumber(data,"di_card_width",168,120);doCardHeight=IoLayoutNumber(data,"do_card_height",76,60);diCardHeight=IoLayoutNumber(data,"di_card_height",76,60);ApplyIoCardSize();}if(Json.Num(data,"do_column")==2){Grid.SetColumn(ioAreas[0].Host,2);Grid.SetColumn(ioAreas[1].Host,0);}}catch{}finally{restoringIoAreas=false;}}
 static double IoLayoutNumber(Dictionary<string,object> data,string key,double fallback,double min){double value=Json.Num(data,key,fallback);return double.IsNaN(value)||double.IsInfinity(value)?fallback:Math.Max(min,value);}
 void ResetIoAreaLayout(){foreach(var a in ioAreas)if(a.Floating!=null)a.Floating.Close();if(ioAreaGrid==null)return;ioAreaGrid.ColumnDefinitions[0].Width=ioAreaGrid.ColumnDefinitions[2].Width=new GridLength(1,GridUnitType.Star);Grid.SetColumn(ioAreas[0].Host,0);Grid.SetColumn(ioAreas[1].Host,2);foreach(var a in ioAreas)a.Host.Height=520;doCardWidth=diCardWidth=168;doCardHeight=diCardHeight=76;ApplyIoCardSize();SaveIoAreaLayout();}
}
}
