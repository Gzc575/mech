using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace MechMindExportTool {
public partial class Tool {
    const string BoardUrl="https://gzc-board.local/index.html";
    Window problemBoard;
    bool boardDirty;
    void InitProblemBoard(Panel side) {
        var button=new Button {
            Name="NavProblemBoard", Style=(Style)window.FindResource("NavButton"),
            Background=Brushes.Transparent, Foreground=GzcTheme.Brush("Foreground","#ADC4D7"),
            Margin=new Thickness(-6,5,-6,0), Tag="idle"
        };
        SetWorkspaceNavIcon(button,"问题画布");
        System.Windows.Automation.AutomationProperties.SetName(button,"问题画布");
        button.Click+=(s,e)=>ShowProblemBoard();
        side.Children.Insert(side.Children.IndexOf(E<Button>("NavExport")),button);
        window.Closing+=(s,e)=>{if(!e.Cancel && !ConfirmBoardClose())e.Cancel=true;};
    }
    bool ConfirmBoardClose() {
        return !boardDirty || problemBoard==null ||
            MessageBox.Show(problemBoard,"问题画布有未保存的修改。确定放弃修改并关闭吗？",
                "问题画布",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
    }
    async void ShowProblemBoard() {
        if(problemBoard!=null) {
            if(problemBoard.WindowState==WindowState.Minimized)problemBoard.WindowState=WindowState.Normal;
            problemBoard.Activate();
            return;
        }
        var view=new WebView2CompositionControl();
        var popup=new Window {
            Title="MECH-GZC · 问题画布",Owner=window,Icon=window.Icon,
            Width=Math.Min(1280,SystemParameters.WorkArea.Width*.93),
            Height=Math.Min(860,SystemParameters.WorkArea.Height*.91),
            MinWidth=700,MinHeight=490,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Content=view,ShowInTaskbar=false
        };
        problemBoard=popup;
        popup.Closing+=(s,e)=>{if(!ConfirmBoardClose())e.Cancel=true;};
        popup.Closed+=(s,e)=>{problemBoard=null;boardDirty=false;view.Dispose();};
        popup.Show();
        try {
            var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(settingsFolder,"BoardWebView"));
            if(problemBoard!=popup)return;
            await view.EnsureCoreWebView2Async(env);
            if(problemBoard!=popup)return;
            var core=view.CoreWebView2;
            core.Settings.AreHostObjectsAllowed=false;
            core.Settings.IsZoomControlEnabled=false;
            core.Settings.AreBrowserAcceleratorKeysEnabled=false;
            core.Settings.AreDefaultContextMenusEnabled=false;
            core.Settings.AreDevToolsEnabled=false;
            core.AddWebResourceRequestedFilter("https://gzc-board.local/*",CoreWebView2WebResourceContext.All);
            core.WebResourceRequested+=(s,e)=>{
                if(e.Request.Uri==BoardUrl)
                    e.Response=env.CreateWebResourceResponse(typeof(Tool).Assembly.GetManifestResourceStream("ProblemBoard.html"),
                        200,"OK","Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
                else e.Response=env.CreateWebResourceResponse(null,404,"Not Found","");
            };
            core.NavigationStarting+=(s,e)=>{if(e.Uri!=BoardUrl||boardDirty)e.Cancel=true;};
            core.NewWindowRequested+=(s,e)=>e.Handled=true;
            core.WebMessageReceived+=(s,e)=>{
                if(e.Source!=BoardUrl)return;
                boardDirty=e.TryGetWebMessageAsString()=="dirty";
                popup.Title="MECH-GZC · 问题画布"+(boardDirty?" *":"");
            };
            core.PermissionRequested+=(s,e)=>{
                if(e.PermissionKind==CoreWebView2PermissionKind.MultipleAutomaticDownloads &&
                   new Uri(e.Uri).Host=="gzc-board.local") {
                    e.SavesInProfile=false;
                    e.State=CoreWebView2PermissionState.Allow;
                }
            };
            core.DownloadStarting+=(s,e)=>SaveBoardFile(popup,core,e);
            core.Navigate(BoardUrl);
        } catch(Exception ex) {
            if(problemBoard==popup)popup.Content=new TextBlock{Margin=new Thickness(24),TextWrapping=TextWrapping.Wrap,
                Text="问题画布未能加载，请检查 WebView2 运行环境后重新打开。\n"+ex.GetBaseException().Message};
        }
    }

    void SaveBoardFile(Window popup,CoreWebView2 core,CoreWebView2DownloadStartingEventArgs args) {
        var pending=args.GetDeferral();
        args.Handled=true;
        var file=Path.GetFileName(args.ResultFilePath);
        var ext=Path.GetExtension(file).ToLowerInvariant();
        bool board=ext==".gzcboard";
        popup.Dispatcher.BeginInvoke(new Action(()=>{
            try {
                if(problemBoard!=popup||(!board&&ext!=".svg"&&ext!=".png")){args.Cancel=true;return;}
                var dialog=new Microsoft.Win32.SaveFileDialog {
                    FileName=file,DefaultExt=ext,Filter=(board?"问题画布":ext==".svg"?"SVG 矢量图":"PNG 高清图")+"|*"+ext
                };
                if(dialog.ShowDialog(popup)!=true){args.Cancel=true;return;}
                args.ResultFilePath=dialog.FileName;
                var op=args.DownloadOperation;
                op.StateChanged+=(s,e)=>{
                    if(problemBoard!=popup||op.State==CoreWebView2DownloadState.InProgress)return;
                    bool done=op.State==CoreWebView2DownloadState.Completed;
                    if(board)core.PostWebMessageAsString(done?"saved":"failed");
                    if(!done)MessageBox.Show(popup,"保存失败："+op.InterruptReason,"问题画布");
                };
            } catch(Exception ex) {
                args.Cancel=true;
                if(problemBoard==popup)MessageBox.Show(popup,ex.Message,"问题画布");
            } finally {
                if(args.Cancel&&board&&problemBoard==popup)core.PostWebMessageAsString("cancel");
                pending.Complete();
            }
        }));
    }
}
}
