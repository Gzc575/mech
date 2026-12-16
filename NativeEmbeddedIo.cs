using System;
using System.Windows;
using System.Windows.Controls;

namespace MechMindExportTool {
public partial class Tool {
 TabItem ioBoardTab;
 IoBoardView ioBoardView;
 bool BoardHasDevice {get{return ioBoardView!=null&&ioBoardView.UsingHardware;}}
 void InitEmbeddedIo(bool isolated){
  var tabs=I<TabControl>("Tabs");
  ioOverviewTab.Header="工程 IO";
  ioBoardView=new IoBoardView();
  ioBoardView.ConnectionBlock=()=>{
   try{RequireApplicationAccess();}catch(Exception e){return e.Message;}
   return directBusy||directConnected||connected||connectionIoPending?"请先断开工程 IO 或 IO 直连。":null;
  };
  ioBoardTab=new TabItem{Header=new TextBlock{Text="IO 总表",TextAlignment=TextAlignment.Center,MinWidth=54},MinWidth=92,Tag="main",Style=directIoTab.Style,Content=ioBoardView.Create(window,isolated)};
  var card=(Border)((StackPanel)((Grid)I<Button>("Connect").Parent).Parent).Parent;
  var footer=LogicalTreeHelper.GetParent(I<TextBlock>("Message"));
  while(footer!=null&&!(footer is Border))footer=LogicalTreeHelper.GetParent(footer);
  tabs.SelectionChanged+=(s,e)=>{
   if(e.OriginalSource!=tabs)return;
   if(footer!=null)((Border)footer).Visibility=tabs.SelectedItem==ioBoardTab?Visibility.Collapsed:Visibility.Visible;
   card.Visibility=tabs.SelectedItem==ioBoardTab||tabs.SelectedItem==directIoTab?Visibility.Collapsed:Visibility.Visible;
   RefreshStationIoCard();
  };
  tabs.Items.Insert(0,ioBoardTab);
  tabs.SelectedItem=ioBoardTab;
 }
}
}
