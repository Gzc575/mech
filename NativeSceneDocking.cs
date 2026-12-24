using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MechMindExportTool {
public class GzcPane {
 public string Key,Title;public DockPanel Header;public Border Frame;public Grid Slot;public Window FloatWindow;public FrameworkElement Body;
}
public partial class Tool {
 readonly List<GzcPane> scenePanes=new List<GzcPane>();bool sceneMainClosing;
 GzcPane CreateScenePane(string key,string title,FrameworkElement body,Grid slot){
  var pane=new GzcPane{Key=key,Title=title,Slot=slot,Body=body};var layout=new DockPanel{LastChildFill=true};
  var head=new DockPanel{Background=GzcTheme.Map("Background",Brushes.Transparent),Margin=new Thickness(9,4,7,4)};
  pane.Header=head;var buttons=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(buttons,Dock.Right);head.Children.Add(buttons);
  var pop=SLButton("↗",()=>FloatScenePane(pane));pop.ToolTip="独立窗口 / 停靠";pop.Padding=new Thickness(7,3,7,3);pop.Margin=new Thickness(0);buttons.Children.Add(pop);
  head.Children.Add(new TextBlock{Text="⠿  "+title,Foreground=GzcTheme.Map("Foreground",(Brush)new BrushConverter().ConvertFromString("#254360")),VerticalAlignment=VerticalAlignment.Center,FontSize=12});
  DockPanel.SetDock(head,Dock.Top);layout.Children.Add(head);layout.Children.Add(body);
  pane.Frame=new Border{Child=layout,Background=GzcTheme.Map("Background",Brushes.White),BorderBrush=GzcTheme.Map("Border",(Brush)new BrushConverter().ConvertFromString("#DDE5EF")),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(3),ClipToBounds=true};
  InstallDragGrip(head,()=>pane.FloatWindow,()=>FloatScenePane(pane),"GzcDockPane",pane.Key);
  RegisterWorkspacePane("scene_"+key,title,()=>pane.Frame,()=>{if(pane.FloatWindow!=null)pane.FloatWindow.Close();},head);
  pane.Frame.AllowDrop=true;pane.Frame.DragOver+=(s,e)=>{if(e.Data.GetDataPresent("GzcDockPane")){e.Effects=DragDropEffects.Move;e.Handled=true;}};
  pane.Frame.Drop+=(s,e)=>{string source=e.Data.GetData("GzcDockPane") as string;var other=scenePanes.FirstOrDefault(p=>p.Key==source);if(other==null||other==pane||other.FloatWindow!=null||pane.FloatWindow!=null)return;var old=other.Slot;old.Children.Remove(other.Frame);pane.Slot.Children.Remove(pane.Frame);pane.Slot.Children.Add(other.Frame);old.Children.Add(pane.Frame);other.Slot=pane.Slot;pane.Slot=old;ApplySceneWorkspaceLayout();SaveSceneLayout();e.Effects=DragDropEffects.Move;e.Handled=true;};
  pane.Frame.SetResourceReference(Border.CornerRadiusProperty,"Gzc.PanelRadius");slot.Children.Add(pane.Frame);scenePanes.Add(pane);return pane;
 }
 void FloatScenePane(GzcPane pane){
  if(WorkspaceHasPane("scene_"+pane.Key)){debugWorkspace.Float("scene_"+pane.Key);return;}
  if(pane.FloatWindow!=null){pane.FloatWindow.Close();return;}
  pane.Slot.Children.Remove(pane.Frame);var placeholder=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};placeholder.Children.Add(SLText(pane.Title+" 已在独立窗口显示"));placeholder.Children.Add(SLButton("返回主页面",()=>{if(pane.FloatWindow!=null)pane.FloatWindow.Close();}));pane.Slot.Children.Add(placeholder);
  var w=new Window{Title="MECH-GZC · "+pane.Title,Width=pane.Key=="model"?850:510,Height=pane.Key=="model"?650:500,MinWidth=300,MinHeight=220,ResizeMode=ResizeMode.CanResize,Content=pane.Frame,WindowStartupLocation=WindowStartupLocation.CenterOwner,Owner=window};w.Resources.MergedDictionaries.Add(window.Resources);pane.FloatWindow=w;InlinePaneFloating(pane,true);
  w.Closing+=(s,e)=>{w.Content=null;pane.FloatWindow=null;InlinePaneFloating(pane,false);pane.Slot.Children.Clear();pane.Slot.Children.Add(pane.Frame);ApplySceneWorkspaceLayout();if(!sceneMainClosing)SaveSceneLayout();};ApplySceneWorkspaceLayout();w.Show();
 }
 void ResetSceneLayout(){foreach(var pane in scenePanes)WorkspaceReleasePane("scene_"+pane.Key);if(sceneFocus)ToggleSceneFocus();foreach(var p in scenePanes.ToArray())if(p.FloatWindow!=null)p.FloatWindow.Close();foreach(var p in scenePanes)p.Slot.Children.Remove(p.Frame);for(int i=0;i<scenePanes.Count;i++){scenePanes[i].Slot=sceneDefaultSlots[i];sceneDefaultSlots[i].Children.Clear();sceneDefaultSlots[i].Children.Add(scenePanes[i].Frame);}ResetInlinePaneSizes("scene_");sceneDockGrid.ColumnDefinitions[0].Width=new GridLength(1,GridUnitType.Star);sceneDockGrid.ColumnDefinitions[2].Width=new GridLength(300);sceneSideGrid.RowDefinitions[0].Height=new GridLength(.85,GridUnitType.Star);sceneSideGrid.RowDefinitions[2].Height=new GridLength(1.15,GridUnitType.Star);ApplySceneWorkspaceLayout();SaveSceneLayout();}
 void SaveSceneLayout(){if(sceneDockGrid==null||sceneFocus)return;try{Directory.CreateDirectory(settingsFolder);File.WriteAllText(Path.Combine(settingsFolder,"scene_layout.json"),Json.Write(new{main=sceneDockGrid.ColumnDefinitions[0].ActualWidth,side=sceneDockGrid.ColumnDefinitions[2].ActualWidth,photo=sceneSideGrid.RowDefinitions[0].ActualHeight,result=sceneSideGrid.RowDefinitions[2].ActualHeight,slots=scenePanes.Select(p=>Array.IndexOf(sceneDefaultSlots,p.Slot)).ToArray()}));}catch{}}
 void RestoreSceneLayout(){try{var file=Path.Combine(settingsFolder,"scene_layout.json");if(!File.Exists(file))return;var d=Json.Read(File.ReadAllText(file));double main=Json.Num(d,"main"),side=Json.Num(d,"side");if(main>100&&side>100){sceneDockGrid.ColumnDefinitions[0].Width=new GridLength(main,GridUnitType.Star);sceneDockGrid.ColumnDefinitions[2].Width=new GridLength(side,GridUnitType.Star);}double photo=Json.Num(d,"photo"),result=Json.Num(d,"result");if(photo>50&&result>50){sceneSideGrid.RowDefinitions[0].Height=new GridLength(photo,GridUnitType.Star);sceneSideGrid.RowDefinitions[2].Height=new GridLength(result,GridUnitType.Star);}var slots=Numbers(Json.Value(d,"slots"));if(slots.Length==3&&slots.Distinct().Count()==3&&slots.All(v=>v>=0&&v<3)){foreach(var pane in scenePanes)pane.Slot.Children.Remove(pane.Frame);for(int i=0;i<3;i++){scenePanes[i].Slot=sceneDefaultSlots[(int)slots[i]];scenePanes[i].Slot.Children.Add(scenePanes[i].Frame);}}}catch{}}
 readonly Dictionary<TabItem,string> ioWorkspaceTabKeys=new Dictionary<TabItem,string>();
 void RegisterIoWorkspaceTab(TabItem tab,string key,string title){
  if(ioWorkspaceTabKeys.ContainsKey(tab))return;
  RegisterWorkspacePane(key,title,()=>tab.Content as FrameworkElement,
   ()=>{var popup=tab.Tag as Window;if(popup!=null)popup.Close();},tab);
  ioWorkspaceTabKeys.Add(tab,key);
 }
 void InitFlexibleWindows(){
  InitWindowUsability();
  // Whole IO pages can be detached without replacing controls, event handlers,
  // enable checks or the original NameScope. Closing the window docks them back.
  foreach(TabItem tab in I<TabControl>("Tabs").Items){
   var item=tab;var menu=item.ContextMenu??new ContextMenu();
   var detach=new MenuItem{Header="在独立窗口打开（可移动、缩放）"};detach.Click+=(s,e)=>DetachIoPage(item);menu.Items.Add(detach);item.ContextMenu=menu;
   string title=Convert.ToString(item.Header);
   if(title.Length>0)RegisterIoWorkspaceTab(item,"io_tab_"+title,"IO 页面 · "+title);
  }
  AddPanelFloat(I<ItemsControl>("DoCards"),"数字输出 DO");AddPanelFloat(I<ItemsControl>("DiCards"),"数字输入 DI");InitIoPageLayout();
 }
 void DetachIoPage(TabItem tab){string key="io_tab_"+Convert.ToString(tab.Header);if(WorkspaceHasPane(key)){debugWorkspace.Float(key);return;}var content=tab.Content as FrameworkElement;if(content==null)return;if(tab.Tag is Window){((Window)tab.Tag).Activate();return;}var oldTag=tab.Tag;tab.Content=null;var placeholder=new StackPanel{VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};placeholder.Children.Add(SLText(Convert.ToString(tab.Header)+" 已在独立窗口打开"));ScrollViewer pageScroll=null;FrameworkElement hosted=content;if(tab==allIoTab||tab==homeTab||tab==ioLinkTab){pageScroll=new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};hosted=pageScroll;}var w=new Window{Title="MECH-GZC · "+Convert.ToString(tab.Header),Width=1120,Height=780,Owner=window,Content=hosted,ResizeMode=ResizeMode.CanResize};w.Resources.MergedDictionaries.Add(window.Resources);InstallIoCardEvents(content);placeholder.Children.Add(SLButton("返回主窗口",()=>w.Close()));tab.Content=placeholder;tab.Tag=w;w.Closed+=(s,e)=>{w.Content=null;if(pageScroll!=null)pageScroll.Content=null;tab.Content=content;tab.Tag=oldTag;};w.Show();}
 void AddPanelFloat(FrameworkElement inner,string title){InitIoDockArea(inner,title);}

}
}
