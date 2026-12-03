using System;using System.Linq;using System.Windows;using System.Windows.Controls;using System.Windows.Data;using System.Windows.Input;
namespace MechMindExportTool {public partial class Tool {
 void InitIoNameTools(){if(ioOverviewGrid==null)return;var menu=ioOverviewGrid.ContextMenu??new ContextMenu();foreach(var item in new[]{new{Title="粘贴并覆盖名称",Empty=false},new{Title="粘贴名称 · 只填空白",Empty=true}}){bool empty=item.Empty;var command=new MenuItem{Header=item.Title};command.Click+=(s,e)=>{try{if(Clipboard.ContainsText())PasteIoNamesMode(Clipboard.GetText(),empty);}catch(Exception error){Message(error.Message);}};menu.Items.Add(command);}var pending=new MenuItem{Header="查看待写入名称清单"};pending.Click+=(s,e)=>ShowIoNamePending();menu.Items.Add(pending);ioOverviewGrid.ContextMenu=menu;if(ioNameStatus!=null){ioNameStatus.Cursor=Cursors.Hand;ioNameStatus.ToolTip="点击查看修改前后和写入范围";ioNameStatus.MouseLeftButtonUp+=(s,e)=>ShowIoNamePending();}}
 void ShowIoNamePending(){OpenIoNamePending(false);}

}}
