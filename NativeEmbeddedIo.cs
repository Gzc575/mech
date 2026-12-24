using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MechMindExportTool {
public partial class Tool {
 TabItem ioBoardTab;
 IoBoardView ioBoardView;
 bool BoardHasDevice {get{return ioBoardView!=null&&ioBoardView.UsingHardware;}}
 ComboBox ioSourceChoice;
 Button ioTableButton,ioLinkButton,ioViewButton,ioTestButton;
 bool ioSwitching,ioBoardCards;
 TabItem ioLastTable;
 Border ioConfigCard,ioLegacyFooter;
 void InitEmbeddedIo(bool isolated){
  var tabs=I<TabControl>("Tabs");
  ioOverviewTab.Header="工程点表";
  ioBoardView=new IoBoardView();
  ioBoardView.ConnectionBlock=()=>{
   try{RequireApplicationAccess();}catch(Exception e){return e.Message;}
   return directBusy||directConnected||connected||connectionIoPending?"请先断开工作站或设备测试连接。":null;
  };
  ioBoardTab=new TabItem{Header="IO 总表",Tag="main",Style=directIoTab.Style,Content=ioBoardView.Create(window,isolated)};
  ioConfigCard=(Border)((StackPanel)((Grid)I<Button>("Connect").Parent).Parent).Parent;
  var footer=LogicalTreeHelper.GetParent(I<TextBlock>("Message"));
  while(footer!=null&&!(footer is Border))footer=LogicalTreeHelper.GetParent(footer);
  ioLegacyFooter=footer as Border;
  tabs.Items.Insert(0,ioBoardTab);
  RegisterIoWorkspaceTab(ioBoardTab,"io_tab_board","IO 总表");
  RegisterIoWorkspaceTab(ioLinkTab,"io_tab_联动","IO 联动");
  foreach(var tab in new[]{ioOverviewTab,allIoTab,directIoTab,ioBoardTab,ioLinkTab}){
   tab.Visibility=Visibility.Collapsed;
   tab.IsTabStop=false;
  }
  var bar=new DockPanel{Margin=new Thickness(0,0,0,10)};
  var left=new StackPanel{Orientation=Orientation.Horizontal};
  var right=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
  bar.Children.Add(left);bar.Children.Add(right);
  ioTableButton=SLButton("IO 总表",()=>{if(ioBoardView.Grouping)ioBoardView.Group(false);tabs.SelectedItem=(connected||connectionIoPending)&&(ioLastTable!=allIoTab)?ioOverviewTab:(ioLastTable??ioOverviewTab);SyncIoNavigation();});
  ioLinkButton=SLButton("IO 联动",()=>{
   if(tabs.SelectedItem==ioBoardTab){
    ioBoardView.Group(true);SyncIoNavigation();
   }else if(tabs.SelectedItem==directIoTab&&(directBusy||directConnected)){
    directStatus.Text="设备测试连接仅支持单点操作，请断开后使用工作站联动。";
   }else tabs.SelectedItem=ioLinkTab;
  });
  ioViewButton=SLButton("卡片视图",()=>{
   if(tabs.SelectedItem==ioBoardTab){ioBoardCards=!ioBoardCards;ioBoardView.Cards(ioBoardCards);}
   else if(tabs.SelectedItem==allIoTab)ShowIoOverview();
   else tabs.SelectedItem=allIoTab;
   SyncIoNavigation();
  });
  ioTestButton=SLButton("设备测试",()=>{
   if(tabs.SelectedItem==directIoTab){OpenIoMap();return;}
   var c=ioBoardView.Profile;
   if(c.mode==2&&!directConnected&&!directBusy){
    if(c.arm!=1){directDevice.SelectedIndex=c.arm==2?2:1;directHost.Text=c.robot;
     if(c.arm==2){rkModel.SelectedIndex=c.model;rkFirst.Text=c.first;rkCount.Text=c.amount;rkBoard.Text=c.board;}}
    else if(c.brand==0){directDevice.SelectedIndex=0;directHost.Text=c.plc;}
   }
   tabs.SelectedItem=directIoTab;
   if(BoardHasDevice)directStatus.Text="总表正在只读采集。请返回点表断开后再测试。";
  });
  foreach(var button in new[]{ioTableButton,ioLinkButton,ioViewButton,ioTestButton}){
   button.Height=38;button.MinHeight=0;button.MinWidth=92;
   button.VerticalAlignment=VerticalAlignment.Center;button.Margin=new Thickness(0,0,8,0);
   button.Padding=new Thickness(12,3,12,3);
  }
  left.Children.Add(ioTableButton);left.Children.Add(ioLinkButton);
  left.Children.Add(BuildIoWorkspaceGrip(tabs));
  ioSourceChoice=new ComboBox{Tag="GlassSelect",Width=166,Height=38,VerticalContentAlignment=VerticalAlignment.Center,
   ItemsSource=new[]{"本机方案 IO","StationRobot","设备直连"},SelectedIndex=0};
  ioSourceChoice.ToolTip="默认读取配置区当前方案。切换来源前，请先断开当前连接。";ToolTipService.SetShowOnDisabled(ioSourceChoice,true);
  ioSourceChoice.SelectionChanged+=(s,e)=>{
   if(ioSwitching)return;
   int index=ioSourceChoice.SelectedIndex;
   if(index<0)return;
   bool linking=tabs.SelectedItem==ioLinkTab||ioBoardView.Grouping;
   if(index==0){
    ioBoardView.Group(false);
    if(linking){ioLastTable=ioOverviewTab;tabs.SelectedItem=ioLinkTab;}else ShowIoOverview();
   }
   else{
    ioBoardView.Group(false);ioBoardView.SelectMode(index);tabs.SelectedItem=ioBoardTab;
    ioLastTable=ioBoardTab;if(linking)ioBoardView.Group(true);
   }
   SyncIoNavigation();
  };
  right.Children.Add(ioTestButton);right.Children.Add(ioViewButton);
  var label=Label("数据来源");label.Margin=new Thickness(8,0,10,0);label.VerticalAlignment=VerticalAlignment.Center;
  right.Children.Add(label);right.Children.Add(ioSourceChoice);
  foreach(UIElement child in ioScrollContent.Children)if(Grid.GetRow(child)>=1)Grid.SetRow(child,Grid.GetRow(child)+1);
  ioScrollContent.RowDefinitions.Insert(1,new RowDefinition{Height=GridLength.Auto});
  var navigation=new StackPanel();
  navigation.Children.Add(bar);navigation.Children.Add(RokaeRuntimeLine());
  Grid.SetRow(navigation,1);ioScrollContent.Children.Add(navigation);
  ioBoardView.NavigationChanged=SyncIoNavigation;
  tabs.SelectionChanged+=(s,e)=>{if(e.OriginalSource==s)SyncIoNavigation();};
  tabs.SelectedItem=ioOverviewTab;SyncIoNavigation();
 }
 TextBlock BuildIoWorkspaceGrip(TabControl tabs){
  var grip=SLText("⠿ 拖入调试工作区");
  grip.Margin=new Thickness(8,0,8,0);
  grip.VerticalAlignment=VerticalAlignment.Center;
  grip.Background=Brushes.Transparent;
  grip.Cursor=System.Windows.Input.Cursors.SizeAll;
  grip.ToolTip="将当前 IO 页拖到已打开的调试工作区，也可右键加入。";
  Func<string> current=()=>{
   var tab=tabs.SelectedItem as TabItem;
   string key;
   return tab!=null&&ioWorkspaceTabKeys.TryGetValue(tab,out key)?key:null;
  };
  var menu=new ContextMenu();
  var add=new MenuItem{Header="加入调试工作区"};
  add.Click+=(s,e)=>{string key=current();if(key!=null)OpenDebugWorkspace().Add(key);};
  menu.Items.Add(add);grip.ContextMenu=menu;
  Point start=new Point();
  string dragging=null;
  grip.PreviewMouseLeftButtonDown+=(s,e)=>{dragging=current();start=e.GetPosition(grip);};
  grip.PreviewMouseLeftButtonUp+=(s,e)=>dragging=null;
  grip.MouseLeave+=(s,e)=>{if(System.Windows.Input.Mouse.LeftButton!=System.Windows.Input.MouseButtonState.Pressed)dragging=null;};
  grip.MouseMove+=(s,e)=>{
   if(e.LeftButton!=System.Windows.Input.MouseButtonState.Pressed){dragging=null;return;}
   if(dragging==null)return;
   var delta=e.GetPosition(grip)-start;
   if(Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance&&Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance)return;
   string key=dragging;dragging=null;
   DragDrop.DoDragDrop(grip,new DataObject(GzcDebugWorkspace.DragFormat,key),DragDropEffects.Move);
  };
  return grip;
 }
 void RefreshIoSelectorLock(){
  if(ioSourceChoice==null)return;
  ioSourceChoice.IsEnabled=!(directConnected||directBusy||connected||connectionIoPending||ioBoardView.IsBusy||ioBoardTab.IsSelected&&ioBoardView.HasSession);
  ioTestButton.IsEnabled=!(directConnected||directBusy||BoardHasDevice);
 }
 void SyncIoNavigation(){
  if(ioSwitching||ioSourceChoice==null)return;
  ioSwitching=true;
  try{
   var tab=I<TabControl>("Tabs").SelectedItem as TabItem;
   bool board=tab==ioBoardTab,direct=tab==directIoTab,project=tab==ioOverviewTab||tab==allIoTab;
   bool links=tab==ioLinkTab||board&&ioBoardView.Grouping;
   if(!links&&(board||direct||project))ioLastTable=tab;
   if(tab==ioLinkTab&&ioLastTable!=allIoTab)ioLastTable=ioOverviewTab;
   if(ioLegacyFooter!=null)ioLegacyFooter.Visibility=board?Visibility.Collapsed:Visibility.Visible;
   ioConfigCard.Visibility=board||direct?Visibility.Collapsed:Visibility.Visible;
   ioSourceChoice.SelectedIndex=board?ioBoardView.Profile.mode:direct?2:0;
   RefreshIoSelectorLock();
   ioViewButton.Visibility=!links&&(board||project)?Visibility.Visible:Visibility.Collapsed;
   ioViewButton.Content=tab==allIoTab||board&&ioBoardCards?"表格视图":"卡片视图";
   ioTestButton.Visibility=direct||board&&!links&&ioBoardView.Profile.mode==2?Visibility.Visible:Visibility.Collapsed;
   ioTestButton.Content=direct?"返回点表":"设备测试";

   ioTestButton.ToolTip=direct?"断开测试连接后返回点位映射":"AB 和安川的单点测试、设备识别及读回，切换前先断开连接";
   ToolTipService.SetShowOnDisabled(ioTestButton,true);
   foreach(var b in new[]{ioTableButton,ioLinkButton}){
    bool selected=(b==ioLinkButton)==links;
    b.Background=selected?GzcTheme.Brush("Background","#236FC6"):Brushes.Transparent;
    b.Foreground=selected?Brushes.White:GzcTheme.Brush("Foreground","#294968");
    b.FontWeight=selected?FontWeights.Bold:FontWeights.Normal;
   }
   RefreshStationIoCard();
  }finally{ioSwitching=false;}
 }
}
}
