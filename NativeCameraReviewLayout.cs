using System;using System.IO;using System.Windows;using System.Windows.Controls;using System.Windows.Input;
namespace MechMindExportTool {public partial class Tool{
 Action CameraReviewLayout(Grid page,DataGrid table,Window dialog){
  string file=Path.Combine(settingsFolder,"camera_review_layout.json");double height=180;
  try{height=Json.Num(Json.Read(File.ReadAllText(file)),"table_height",180);}catch{}
  if(Double.IsNaN(height)||Double.IsInfinity(height))height=180;height=Math.Max(80,Math.Min(500,height));
  page.RowDefinitions[1].MinHeight=180;page.RowDefinitions[2].Height=new GridLength(8);page.RowDefinitions.Add(new RowDefinition{Height=new GridLength(height),MinHeight=80,MaxHeight=500});Grid.SetRow(table,3);table.Height=Double.NaN;
  var grip=new GridSplitter{Height=8,HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,ResizeDirection=GridResizeDirection.Rows,ResizeBehavior=GridResizeBehavior.PreviousAndNext,Cursor=Cursors.SizeNS,Background=GzcTheme.Brush("Border","#D4DFEA"),ToolTip="上下拖动调整三维画面和相机表；右键还原"};Grid.SetRow(grip,2);page.Children.Add(grip);System.Windows.Automation.AutomationProperties.SetName(grip,"相机三维 / 表格分隔条");
  Action save=()=>StationWrite(file,new{table_height=page.RowDefinitions[3].ActualHeight});grip.DragCompleted+=(s,e)=>save();
  Action reset=()=>{page.RowDefinitions[1].Height=new GridLength(1,GridUnitType.Star);page.RowDefinitions[3].Height=new GridLength(180);StationWrite(file,new{table_height=180});};
  var menu=new ContextMenu();var item=new MenuItem{Header="还原相机面板大小"};item.Click+=(s,e)=>reset();menu.Items.Add(item);grip.ContextMenu=menu;return reset;
 }
}}
