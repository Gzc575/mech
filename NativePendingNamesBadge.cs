using System;using System.IO;using System.Linq;using System.Windows;using System.Windows.Controls;using System.Windows.Data;
namespace MechMindExportTool {public partial class Tool {
 Button workspacePendingNames;
 void InitPendingNamesBadge(DockPanel bar){workspacePendingNames=SLButton("",ShowAllIoNamePending);workspacePendingNames.Name="PendingIoNames";System.Windows.Automation.AutomationProperties.SetName(workspacePendingNames,"待写入名称清单");workspacePendingNames.MinWidth=105;DockPanel.SetDock(workspacePendingNames,Dock.Right);bar.Children.Insert(Math.Max(0,bar.Children.Count-1),workspacePendingNames);RefreshPendingNamesBadge();}
 void RefreshPendingNamesBadge(){if(ioNamePendingRefresh!=null)ioNamePendingRefresh();if(workspacePendingNames==null)return;int count=ioOverviewDrafts.Count;workspacePendingNames.Visibility=count>0?Visibility.Visible:Visibility.Collapsed;workspacePendingNames.Content=count+" 项未写入";workspacePendingNames.IsEnabled=!ioOverviewBusy;int projects=ioOverviewDrafts.Select(d=>Json.Str(d,"project")).Distinct(StringComparer.OrdinalIgnoreCase).Count();workspacePendingNames.ToolTip=(projects>1?projects+" 个 Viz 工程 · ":"")+"点击查看名称修改清单；切页保留。"+(ioNameWriteError.Length>0?"\n"+ioNameWriteError:"");}
 void ShowAllIoNamePending(){OpenIoNamePending(true);}
 Window ioNamePendingWindow;Action ioNamePendingRefresh;bool ioNamePendingAll;
 sealed class IoPendingRow {public string Key{get;set;}public string Project{get;set;}public string Code{get;set;}public string Before{get;set;}public string After{get;set;}public int References{get;set;}public string State{get;set;}}
 void OpenIoNamePending(bool all){
  ioNamePendingAll=all;
  if(ioNamePendingWindow!=null){ioNamePendingRefresh();ioNamePendingWindow.Activate();return;}
  var body=new DockPanel{Margin=new Thickness(14)};var heading=new StackPanel();DockPanel.SetDock(heading,Dock.Top);body.Children.Add(heading);var title=Label("",true);var source=Label("");heading.Children.Add(title);heading.Children.Add(source);
  var grid=new DataGrid{AutoGenerateColumns=false,CanUserAddRows=false,IsReadOnly=true,SelectedValuePath="Key"};DataGridColumn projectColumn=null;
  foreach(var pair in new[]{new[]{"Viz 工程","Project"},new[]{"点位","Code"},new[]{"修改前","Before"},new[]{"修改后","After"},new[]{"涉及步骤数","References"},new[]{"状态","State"}}){var column=new DataGridTextColumn{Header=pair[0],Binding=new Binding(pair[1]),Width=new DataGridLength(1,DataGridLengthUnitType.Star)};grid.Columns.Add(column);if(pair[1]=="Project")projectColumn=column;}
  body.Children.Add(grid);var dialog=new Window{Title="MECH-GZC · 待写入名称",Content=body,Width=1050,Height=540,MinWidth=700,MinHeight=350,WindowStartupLocation=WindowStartupLocation.CenterOwner};if(window.IsVisible)dialog.Owner=window;dialog.Resources.MergedDictionaries.Add(window.Resources);ioNamePendingWindow=dialog;string previous="";
  ioNamePendingRefresh=()=>{
   var names=IoOverviewNamesByPoint(ioOverviewSnapshot);var rows=ioOverviewDrafts.Where(d=>ioNamePendingAll||IoSamePath(Json.Str(d,"project"),IoNameProject)).Select(d=>{string project=Json.Str(d,"project"),code=Json.Str(d,"kind")+(int)Json.Num(d,"port"),before;bool current=IoSamePath(project,IoNameProject);return new IoPendingRow{Key=project+"\n"+code,Project=project,Code="Viz "+code,Before=current&&names.TryGetValue(code,out before)?before:"待读取该工程核对",After=Json.Str(d,"name"),References=Json.Rows(Json.Value(d,"references")).Count,State=current&&Json.Str(d,"revision")==ioOverviewRevision?"待写入":"需读取对应工程核对"};}).ToArray();
   dialog.Title=ioNamePendingAll?"MECH-GZC · 全部待写入名称":"MECH-GZC · 待写入名称";title.Text=rows.Length==0?"无待写入名称":"待写入名称 · "+rows.Length+" 个点位";source.Text=ioNamePendingAll?"全部工程 · 修改后自动刷新":IoNameProject;projectColumn.Visibility=ioNamePendingAll&&rows.Select(r=>r.Project).Distinct().Count()>1?Visibility.Visible:Visibility.Collapsed;
   string stamp=Json.Write(rows);if(previous==stamp)return;previous=stamp;var selected=grid.SelectedValue;grid.ItemsSource=rows;grid.SelectedValue=selected;
  };
  dialog.Closed+=(s,e)=>{if(ioNamePendingWindow==dialog){ioNamePendingWindow=null;ioNamePendingRefresh=null;}};ioNamePendingRefresh();dialog.Show();
 }

}}
