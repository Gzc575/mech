using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace MechMindExportTool {
public partial class Tool {
    private GzcDebugWorkspace debugWorkspace;

    private void InitDebugWorkspace(Panel navigation)
    {
        var button = SLButton("调试工作区", ToggleDebugWorkspace);
        button.Margin = new Thickness(-6,5,-6,0);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        SetWorkspaceNavIcon(button,"调试工作区","NavStationControl");
        System.Windows.Automation.AutomationProperties.SetName(button,"调试工作区");
        navigation.Children.Insert(navigation.Children.IndexOf(E<Button>("NavExport")),button);
        window.Closed += (sender,args) => { if(debugWorkspace!=null)debugWorkspace.Close(); };
    }

    private async void ToggleDebugWorkspace()
    {
        if(debugWorkspace!=null){debugWorkspace.Close();return;}
        GzcDebugWorkspace opened=null;
        try
        {
            RequireApplicationAccess();
            opened=new GzcDebugWorkspace(window,Path.Combine(home,"界面"),Path.Combine(settingsFolder,"debug-workspace"));
            debugWorkspace=opened;
            opened.Window.Closed+=(sender,args)=>{if(ReferenceEquals(debugWorkspace,opened))debugWorkspace=null;};
            await opened.Show();
        }
        catch(Exception error)
        {
            if(opened!=null&&opened.IsClosed)return;
            if(opened!=null)opened.Close();
            Message("无法打开调试工作区："+error.GetBaseException().Message);
        }
    }
}

internal sealed class GzcDebugWorkspace
{
    private const string Host="gzc-debug-workspace.invalid";
    private readonly string folder;
    private readonly string profile;
    private readonly Dictionary<string,GzcDebugFloatingPanel> panels=new Dictionary<string,GzcDebugFloatingPanel>();
    private readonly WebView2 view=new WebView2();
    private CoreWebView2Environment environment;
    private Dictionary<string,object> latestState;

    public Window Window { get; private set; }
    public bool IsClosed { get; private set; }

    public GzcDebugWorkspace(Window main,string folder,string profile)
    {
        this.folder=folder;
        this.profile=profile;
        Window=new Window {
            Title="MECH-GZC · 调试工作区", Icon=main.Icon, Content=view,
            Width=Math.Min(1400,SystemParameters.WorkArea.Width*.93),
            Height=Math.Min(870,SystemParameters.WorkArea.Height*.93),
            MinWidth=460,MinHeight=420,WindowStartupLocation=WindowStartupLocation.CenterScreen
        };
        Window.Closed+=delegate {
            IsClosed=true;
            foreach(var panel in new List<GzcDebugFloatingPanel>(panels.Values))panel.Close();
            view.Dispose();
        };
    }

    public async Task Show()
    {
        if(!File.Exists(Path.Combine(folder,"调试工作区.html")))throw new FileNotFoundException("缺少调试工作区界面。");
        environment=await CoreWebView2Environment.CreateAsync(null,profile);
        if(IsClosed)return;
        Window.Show();
        await Bind(view,Page(null),ReceiveMain);
    }

    public void Close()
    {
        if(!IsClosed)Window.Close();
    }

    private static Uri Page(string id)
    {
        var builder=new UriBuilder("https",Host){Path="调试工作区.html"};
        if(id!=null)builder.Query="panel="+Uri.EscapeDataString(id);
        return builder.Uri;
    }

    private async Task Bind(WebView2 browser,Uri uri,Action<Dictionary<string,object>> receive)
    {
        await browser.EnsureCoreWebView2Async(environment);
        if(IsClosed)return;
        var core=browser.CoreWebView2;
        core.SetVirtualHostNameToFolderMapping(Host,folder,CoreWebView2HostResourceAccessKind.DenyCors);
        core.Settings.AreHostObjectsAllowed=false;
        core.Settings.AreDevToolsEnabled=false;
        core.Settings.AreDefaultContextMenusEnabled=false;
        core.NavigationStarting+=(sender,args)=>{args.Cancel=new Uri(args.Uri)!=uri;};
        core.NewWindowRequested+=(sender,args)=>{args.Handled=true;};
        core.WebResourceRequested+=(sender,args)=>{
            var request=new Uri(args.Request.Uri);
            if(request.Scheme!="data"&&request.GetLeftPart(UriPartial.Path)!=uri.GetLeftPart(UriPartial.Path))
                args.Response=environment.CreateWebResourceResponse(null,403,"Workspace resources only","");
        };
        core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
        core.WebMessageReceived+=(sender,args)=>{
            if(new Uri(args.Source)==uri)receive(Json.Read(args.WebMessageAsJson));
        };
        core.Navigate(uri.AbsoluteUri);
    }

    private static void Send(WebView2 browser,object message)
    {
        var core=browser.CoreWebView2;
        if(core!=null)core.PostWebMessageAsJson(Json.Write(message));
    }

    private void ReceiveMain(Dictionary<string,object> message)
    {
        string id=Json.Str(message,"id");
        switch(Json.Str(message,"cmd"))
        {
            case "state":
                latestState=message;
                foreach(var panel in panels.Values)Send(panel.View,message);
                break;
            case "appearance":
                GzcDebugFloatingPanel target;
                if(panels.TryGetValue(id,out target))target.UpdateAppearance(Json.Str(message,"title"),Json.Num(message,"radius",16));
                break;
            case "float":
                if(Array.IndexOf(new[]{"signals","linkage","feedback","program","params","teaching","robot"},id)>=0)
                    OpenPanel(id,message);
                break;
        }
    }

    private async void OpenPanel(string id,Dictionary<string,object> message)
    {
        GzcDebugFloatingPanel panel;
        if(panels.TryGetValue(id,out panel)){panel.Activate();return;}
        panel=new GzcDebugFloatingPanel(Json.Str(message,"title"),Json.Num(message,"width",340),
            Json.Num(message,"height",260),Json.Num(message,"radius",16));
        panel.Icon=Window.Icon;
        var work=SystemParameters.WorkArea;
        panel.Left=Math.Max(work.Left,Math.Min(work.Right-panel.Width,Window.Left+Window.Width-panel.Width-24));
        panel.Top=Math.Max(work.Top,Math.Min(work.Bottom-panel.Height,Window.Top+110));
        panels.Add(id,panel);
        panel.Renamed+=name=>Send(view,new{cmd="rename",id,name});
        panel.Closed+=delegate{panels.Remove(id);panel.View.Dispose();};
        panel.Show();
        if(Json.Bool(message,"drop"))panel.MoveToPointer();
        try
        {
            await Bind(panel.View,Page(id),child=>{
                string command=Json.Str(child,"cmd"),action=Json.Str(child,"action");
                if(command=="ready"&&latestState!=null)Send(panel.View,latestState);
                if(command=="act"&&Array.IndexOf(new[]{"arm","link","do0","do1","program","modeStep","modeContinuous"},action)>=0)
                    Send(view,new{cmd="act",action});
            });
        }
        catch(Exception error)
        {
            if(IsClosed||!panels.ContainsKey(id))return;
            panel.Close();
            MessageBox.Show(Window,error.GetBaseException().Message,"打开调试浮窗");
        }
    }
}
}
