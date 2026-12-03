using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace MechMindExportTool {
public partial class Tool {
    Grid setupPage;
    StackPanel setupSteps;
    Button setupNav;
    TextBox configurationSchemePath;
    TextBlock configurationCamera;
    TextBlock configurationIoStatus;
    Expander configurationBackup;
    string pendingIoConfiguration;

    void InitSetupWorkspace() {
        setupPage = new Grid { Margin=new Thickness(26,20,26,16), Visibility=Visibility.Collapsed };
        Grid.SetColumn(setupPage,1);
        Grid.SetRow(setupPage,1);
        E<Grid>("MainLayout").Children.Add(setupPage);
        setupPage.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
        setupPage.RowDefinitions.Add(new RowDefinition());
        var title=SLText("配置区",true);
        title.FontSize=22;
        setupPage.Children.Add(title);
        setupSteps=new StackPanel { Margin=new Thickness(0,8,10,0) };
        var scroll=new ScrollViewer { Content=setupSteps, VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
        Grid.SetRow(scroll,1);
        setupPage.Children.Add(scroll);

        setupNav=SLButton("配置区",ShowSetupWorkspace);
        setupNav.Name="NavSetup";
        setupNav.Style=(Style)window.FindResource("NavButton");
        setupNav.Foreground=GzcTheme.Brush("Foreground","#B9CADF");
        setupNav.Background=Brushes.Transparent;
        ((Panel)E<Button>("NavExport").Parent).Children.Add(setupNav);
        window.RegisterName(setupNav.Name,setupNav);
        foreach (string name in new[]{"NavExport","NavIo","NavSceneLocator","NavRobotPose","NavCollisionModel"}) {
            E<Button>(name).Click+=(s,e)=>{
                setupPage.Visibility=Visibility.Collapsed;
                setupNav.Tag="idle";
                setupNav.Background=GzcTheme.Map("Background",Brushes.Transparent);
            };
        }
    }

    void ShowSetupWorkspace() {
        SetupJump("NavExport");
        E<UIElement>("ExportPage").Visibility=Visibility.Collapsed;
        setupPage.Visibility=Visibility.Visible;
        E<Button>("NavExport").Background=GzcTheme.Map("Background",Brushes.Transparent);
        E<Button>("NavExport").Tag="idle";
        setupNav.Background=GzcTheme.Brush("Background","#233D5D");
        setupNav.Tag="active";
        SetupRefresh();
    }

    void SetupJump(string name) { E<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }

    void BuildConfigurationWorkspace() {
        var station=ConfigurationSection("选择工作站方案");
        var pathBar=new DockPanel { Margin=new Thickness(0,0,0,6) };
        var apply=SLButton("应用方案",UseConfigurationScheme,true);
        var browse=SLButton("选择目录…",BrowseConfigurationScheme);
        DockPanel.SetDock(apply,Dock.Right);
        DockPanel.SetDock(browse,Dock.Right);
        pathBar.Children.Add(apply);
        pathBar.Children.Add(browse);
        configurationSchemePath=new TextBox { Name="ConfigurationSchemePath",Text=E<TextBox>("Solution").Text,Padding=new Thickness(8) };
        configurationSchemePath.Padding=new Thickness(9,4,9,4);
        configurationSchemePath.ToolTip="可粘贴方案目录或 .msoln 文件路径";
        System.Windows.Automation.AutomationProperties.SetName(configurationSchemePath,"方案路径");
        configurationSchemePath.KeyDown+=(s,e)=>{
            if (e.Key!=Key.Enter) return;
            e.Handled=true;
            UseConfigurationScheme();
        };
        window.RegisterName(configurationSchemePath.Name,configurationSchemePath);
        pathBar.Children.Add(configurationSchemePath);
        station.Children.Add(pathBar);
        stationSummary=ConfigurationStatus();
        station.Children.Add(stationSummary);
        E<TextBox>("Solution").TextChanged+=(s,e)=>{
            configurationSchemePath.Text=E<TextBox>("Solution").Text;
            stationSummary.Text="";
        };
        configurationSchemePath.TextChanged+=(s,e)=>{
            bool edited=!String.Equals(configurationSchemePath.Text.Trim(),E<TextBox>("Solution").Text.Trim(),StringComparison.OrdinalIgnoreCase);
            apply.IsEnabled=edited;
            stationSummary.Text=edited?"待应用":"";
        };
        apply.IsEnabled=false;

        var suite=ConfigurationSection("Mech-Mind 软件版本");
        var software=new DockPanel();
        var pickSuite=SLButton("选择软件版本",StationSuitePicker);
        DockPanel.SetDock(pickSuite,Dock.Right);
        software.Children.Add(pickSuite);
        var suitePath=SLText("");suitePath.VerticalAlignment=VerticalAlignment.Center;
        var suiteBinding=new Binding("Text"){Source=E<TextBox>("Suite")};suitePath.SetBinding(TextBlock.TextProperty,suiteBinding);suitePath.SetBinding(FrameworkElement.ToolTipProperty,new Binding("Text"){Source=E<TextBox>("Suite")});
        var suiteEmpty=SLText("未选择软件版本");
        suiteEmpty.VerticalAlignment=VerticalAlignment.Center;
        var suiteStack=new Grid();
        var selectedStyle=new Style(typeof(TextBlock),suitePath.Style);
        var showWhenEmpty=new DataTrigger{Binding=new Binding("Text"){Source=E<TextBox>("Suite")},Value=""};
        showWhenEmpty.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed));
        selectedStyle.Triggers.Add(showWhenEmpty);
        suitePath.Style=selectedStyle;
        var emptyStyle=new Style(typeof(TextBlock),suiteEmpty.Style);
        emptyStyle.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed));
        var emptyTrigger=new DataTrigger{Binding=new Binding("Text"){Source=E<TextBox>("Suite")},Value=""};
        emptyTrigger.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Visible));
        emptyStyle.Triggers.Add(emptyTrigger);
        suiteEmpty.Style=emptyStyle;
        suiteStack.Children.Add(suitePath);suiteStack.Children.Add(suiteEmpty);
        software.Children.Add(suiteStack);
        suite.Children.Add(software);

        var deviceRow=new Grid { Margin=new Thickness(0,6,0,0) };
        deviceRow.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(2,GridUnitType.Star) });
        deviceRow.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(3,GridUnitType.Star) });
        setupSteps.Children.Add(deviceRow);
        BuildDeviceSection(deviceRow);
        var ioSetup=ConfigurationSection("IO 点位与映射",deviceRow,1);
        var oldOptions=I<Expander>("IoConnectionOptions");
        var fields=(Panel)oldOptions.Content;
        oldOptions.Content=null;
        oldOptions.Visibility=Visibility.Collapsed;
        // The first row duplicates the application's shared Mech-Mind installation directory.
        fields.Children[0].Visibility=Visibility.Collapsed;
        foreach(string field in new[]{"ConfigPath","MappingPath","IoHubAddress"}) {
            var input=I<TextBox>(field);
            input.MinHeight=36;
            input.Padding=new Thickness(9,3,9,3);
        }
        ioSetup.Children.Add(fields);
        var read=I<Button>("ReadConfig");
        var operationBar=read.Parent as Grid;
        int configColumn=Grid.GetColumn(read);
        Detach(read);
        if (operationBar!=null) {
            var go=SLButton("IO 配置",OpenIoConfiguration);go.Width=120;go.Height=WorkspaceActionHeight;go.Margin=new Thickness(0,0,8,0);
            Grid.SetColumn(go,configColumn);
            operationBar.Children.Add(go);
        }
        foreach(var action in new[]{I<Button>("Connect"),I<Button>("Disconnect")}) {
            action.Width=120;
            action.Height=WorkspaceActionHeight;
            action.MinWidth=0;
            action.MinHeight=0;
            action.Padding=new Thickness(8,4,8,4);
            action.Margin=new Thickness(0,0,8,0);
            action.VerticalAlignment=VerticalAlignment.Center;
        }
        var readTools=new WrapPanel();
        read.Content="读取 IO 配置";readTools.Children.Add(read);
        readTools.Children.Add(SLButton("打开 IO 总表",()=>{SetupJump("NavIo");ShowIoOverview();}));
        var numbering=I<TextBlock>("NumberingHint");
        Detach(numbering);
        ioSetup.Children.Add(readTools);
        ioSetup.Children.Add(numbering);
        configurationIoStatus=ConfigurationStatus();
        ioSetup.Children.Add(configurationIoStatus);

        var actions=new WrapPanel { Margin=new Thickness(0,8,0,0) };
        actions.Children.Add(SLButton("连接诊断",ShowStationDiagnostics));
        actions.Children.Add(mobileLauncher);
        actions.Children.Add(SLButton("备份配置…",StationSave));
        actions.Children.Add(SLButton("恢复配置…",StationLoad));
        configurationBackup=new Expander { Header="诊断与维护",Content=actions,Margin=new Thickness(0,6,0,10) };
        setupSteps.Children.Add(configurationBackup);
        SizeWorkspaceActions(setupSteps);
        SetupRefresh();
    }

    const double WorkspaceActionHeight=38;
    static void SizeWorkspaceActions(DependencyObject root){
        foreach(DependencyObject element in ActionTree(root)){
            var button=element as Button;
            if(button==null)continue;
            button.MinWidth=0;
            button.MinHeight=0;
            button.Width=140;
            button.Height=WorkspaceActionHeight;
            button.Margin=new Thickness(0,0,8,6);
            button.Padding=new Thickness(9,4,9,4);
            button.HorizontalAlignment=HorizontalAlignment.Left;
            button.HorizontalContentAlignment=HorizontalAlignment.Center;
            button.VerticalAlignment=VerticalAlignment.Center;
        }
    }

    void BuildDeviceSection(Grid row){
        var panel=ConfigurationSection("连接设备",row);
        var connect=new WrapPanel();
        connect.Children.Add(SLButton("工作站初始化",OpenStationSetup,true));
        connect.Children.Add(connectionAllButton);
        connect.Children.Add(SLButton("机器人控制",ShowRobotControl));
        panel.Children.Add(connect);
        var vision=new WrapPanel();
        vision.Children.Add(SLButton("选择 Vision 工程",SceneChooseSolution));
        vision.Children.Add(SLButton("相机与外参",SceneSettings));
        panel.Children.Add(vision);
        configurationCamera=ConfigurationStatus();
        panel.Children.Add(configurationCamera);

    }
    StackPanel ConfigurationSection(string title, Grid row=null, int column=0) {
        var content=new StackPanel();
        content.Children.Add(SLText(title,true));
        var card=SLCard(content);
        card.Margin=new Thickness(0,0,0,10);
        card.Padding=new Thickness(15,11,15,11);
        card.VerticalAlignment=VerticalAlignment.Top;
        if (row==null) setupSteps.Children.Add(card);
        else {
            card.Margin=column==0?new Thickness(0,0,6,10):new Thickness(6,0,0,10);
            Grid.SetColumn(card,column);
            row.Children.Add(card);
        }
        return content;
    }

    TextBlock ConfigurationStatus() {
        var status=SLText("");
        var style=new Style(typeof(TextBlock),status.Style);
        var empty=new Trigger { Property=TextBlock.TextProperty,Value="" };
        empty.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed));
        style.Triggers.Add(empty);
        status.Style=style;
        return status;
    }

    void BrowseConfigurationScheme() {
        string chosen=PickFolder("选择工作站方案目录",E<TextBox>("Solution").Text);
        if (chosen==null) return;
        configurationSchemePath.Text=chosen;
        stationSummary.Text="待应用";
    }

    async void CreateStandardStation() {
        try {
            RequireApplicationAccess();
            var seed=PickFolder("选择含 Viz 和 Vision 的起点方案",E<TextBox>("Solution").Text);
            if(seed==null)return;
            var parent=PickFolder("选择本机联调方案存放目录",settingsFolder);
            if(parent==null)return;
            var destination=Path.Combine(parent,"标准接口联调_"+DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            var script=Quote(Path.Combine(home,"程序","standard_station.py"));
            var result=await SceneProcess(ExportPython(),"-X utf8 -B "+script+" "+Quote(seed)+" "+Quote(destination));
            configurationSchemePath.Text=Json.Str(result,"solution");
            UseConfigurationScheme();
            if(E<TextBox>("Solution").Text==destination)ShowRobotProgramExport(true);
        } catch(Exception error) { stationSummary.Text=error.GetBaseException().Message; }
    }

    void UseConfigurationScheme() {
        try {
            RequireApplicationAccess();
            string input=configurationSchemePath.Text.Trim().Trim('"');
            if (input.Length==0) throw new ArgumentException("请输入方案目录，或选择一个方案文件夹。");
            string path=Path.GetFullPath(input);
            if (File.Exists(path) && Path.GetFileName(path).Equals(".msoln",StringComparison.OrdinalIgnoreCase)) path=Path.GetDirectoryName(path);
            if (!File.Exists(Path.Combine(path,".msoln"))) throw new ArgumentException("此目录找不到 .msoln，请选择方案根目录。");
            E<TextBox>("Solution").Text=path;
            SaveSettings();
            stationSummary.Text="方案已保存";
        } catch (Exception error) { stationSummary.Text=error.GetBaseException().Message; }
    }

    void SetupRefresh() {
        if (configurationCamera!=null) configurationCamera.Text=sceneVisionName.Length==0?"":sceneVisionName+" · "+sceneCameraModel+
            " · "+(sceneCalibration==null?"外参待配置":"已读取外参");
    }

    void OpenIoConfiguration() {
        ShowSetupWorkspace();
        I<TextBox>("ConfigPath").BringIntoView();
        I<TextBox>("ConfigPath").Focus();
    }

    string CurrentIoConfiguration() {
        return Json.Write(new { config=I<TextBox>("ConfigPath").Text,mapping=I<TextBox>("MappingPath").Text,
            hub=I<TextBox>("IoHubAddress").Text,suite=Suite });
    }

    void ReadIoConfiguration() {
        if (pendingIoConfiguration!=null) return;
        if (string.IsNullOrWhiteSpace(I<TextBox>("ConfigPath").Text)) {
            configurationIoStatus.Text="请先选择 PLC 配置文件。";
            I<TextBox>("ConfigPath").Focus();
            return;
        }
        try {
            pendingIoConfiguration=CurrentIoConfiguration();
            EnsureIo();
            Send(ConfigCommand("config",I<TextBox>("ConfigPath").Text));
            configurationIoStatus.Text="正在读取 IO 配置…";
        } catch (Exception error) { FinishIoConfigurationRead(error.GetBaseException().Message); }
    }

    void FinishIoConfigurationRead(string error) {
        if (pendingIoConfiguration==null) return;
        string original=pendingIoConfiguration;
        pendingIoConfiguration=null;
        if (error.Length>0) { configurationIoStatus.Text=error; return; }
        if (original!=CurrentIoConfiguration()) { configurationIoStatus.Text="配置已修改，请重新读取。"; return; }
        try {
            SaveLocalIoConfiguration();
            SaveSettings();
            configurationIoStatus.Text="IO 配置已保存";
        } catch (Exception failure) { configurationIoStatus.Text="保存未完成："+failure.GetBaseException().Message; }
    }
}
}
