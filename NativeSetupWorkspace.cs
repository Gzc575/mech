using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MechMindExportTool {
public partial class Tool {
    Grid setupPage;
    StackPanel setupSteps;
    Button setupNav;
    TextBox configurationSchemePath;
    TextBlock configurationCamera;
    TextBlock configurationIoStatus;
    string pendingIoConfiguration;
    StackPanel schemeChanges,ioChanges;
    Button configurationSchemeApply;
    TextBlock configurationCheckSummary;
    Button configurationFirstSetup;
    LocalIoDraft savedIoDraft;

    sealed class LocalIoDraft {
        public string Config="",Mapping="",Hub="";
    }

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
        var station=ConfigurationSection("1  选方案");
        var pathBar=new DockPanel { Margin=new Thickness(0,0,0,6) };
        var apply=configurationSchemeApply=SLButton("使用此路径",UseConfigurationScheme);
        var browse=SLButton("手动选择…",BrowseConfigurationScheme);
        DockPanel.SetDock(apply,Dock.Right);
        pathBar.Children.Add(apply);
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
        automaticProjectStatus=ConfigurationStatus();
        automaticProjectStatus.Visibility=Visibility.Collapsed;
        station.Children.Add(automaticProjectStatus);
        readVizProjectButton=SLButton("使用当前 Viz",()=>ReadOpenProjects(true,"viz"),true);
        readVisionProjectButton=SLButton("使用当前 Vision",()=>ReadOpenProjects(true,"vision"),true);
        var schemeSources=new WrapPanel { Margin=new Thickness(0,4,0,2) };
        schemeSources.Children.Add(readVizProjectButton);
        schemeSources.Children.Add(readVisionProjectButton);
        schemeSources.Children.Add(browse);
        station.Children.Insert(1,schemeSources);
        schemeChanges=new StackPanel();
        station.Children.Add(schemeChanges);
        E<TextBox>("Solution").TextChanged+=(s,e)=>{
            configurationSchemePath.Text=E<TextBox>("Solution").Text;
            stationSummary.Text="";
            RefreshConfigurationChanges();
        };
        configurationSchemePath.TextChanged+=(s,e)=>{
            stationSummary.Text="";
            RefreshConfigurationChanges();
        };
        apply.IsEnabled=false;

        var suite=ConfigurationSection("2  核对");
        configurationCheckSummary=ConfigurationStatus();
        suite.Children.Add(configurationCheckSummary);
        Detach(connectionHeader);
        connectionHeader.Margin=new Thickness(0,3,0,5);
        suite.Children.Add(connectionHeader);
        var environment=new StackPanel();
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
        environment.Children.Add(software);

        var ioSetup=ConfigurationSection("3  连接工作站");
        var primary=new WrapPanel();
        connectionAllButton.Content="连接工作站";
        primary.Children.Add(connectionAllButton);
        configurationFirstSetup=SLButton("补充设备配置",OpenStationSetup);
        primary.Children.Add(configurationFirstSetup);
        ioSetup.Children.Add(primary);
        ioSetup.Children.Add(stationSummary);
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
        var advancedIo=new StackPanel();
        advancedIo.Children.Add(fields);
        ioChanges=new StackPanel();
        advancedIo.Children.Add(ioChanges);
        savedIoDraft=ReadSavedIoDraft();
        foreach(string key in new[]{"ConfigPath","MappingPath","IoHubAddress"})
            I<TextBox>(key).TextChanged+=(s,e)=>{
                if(pendingIoConfiguration==null&&configurationIoStatus!=null)configurationIoStatus.Text="";
                RefreshConfigurationChanges();
            };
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
        read.Content="读取并保存 IO";advancedIo.Children.Add(read);
        readTools.Children.Add(SLButton("连接并查看 IO",()=>{
            SetupJump("NavIo");ShowIoOverview();
            if(!connected&&!connectionIoPending)I<Button>("Connect").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        },true));
        var numbering=I<TextBlock>("NumberingHint");
        Detach(numbering);
        advancedIo.Children.Add(numbering);
        advancedIo.Children.Add(readTools);
        environment.Children.Add(advancedIo);
        suite.Children.Add(ConfigurationOptions("软件版本与连接配置","Mech-Mind 版本 · PLC 配置 · IO 映射 · 服务地址",environment));
        configurationIoStatus=ConfigurationStatus();
        ioSetup.Children.Add(configurationIoStatus);

        var actions=new WrapPanel { Margin=new Thickness(0,8,0,0) };
        actions.Children.Add(SLButton("工作站初始化",OpenStationSetup));
        actions.Children.Add(SLButton("机器人控制",ShowRobotControl));
        actions.Children.Add(SLButton("选择 Vision 工程",SceneChooseSolution));
        actions.Children.Add(SLButton("相机与外参",SceneSettings));
        actions.Children.Add(SLButton("连接诊断",ShowStationDiagnostics));
        actions.Children.Add(mobileLauncher);
        actions.Children.Add(SLButton("备份配置…",StationSave));
        actions.Children.Add(SLButton("恢复配置…",StationLoad));
        var maintenance=new StackPanel();
        maintenance.Children.Add(actions);
        configurationCamera=ConfigurationStatus();
        maintenance.Children.Add(configurationCamera);
        setupSteps.Children.Add(ConfigurationOptions("设备设置与维护","初始化 · 机器人 · Vision · 相机 · 诊断 · 手机服务 · 备份与恢复",maintenance));
        SizeWorkspaceActions(setupSteps,connectionHeader);
        foreach(var element in ActionTree(setupSteps))
            if(element is Button)ConfigureWorkspaceButtonMotion((Button)element);
        E<TextBox>("Suite").TextChanged+=(s,e)=>RefreshConfigurationCheck();
        SetupRefresh();
    }

    static string PreviewSchemePath(string value) {
        string path=(value??"").Trim().Trim('"');
        if(path.Length==0)return "";
        try{
            path=Path.GetFullPath(path);
            if(String.Equals(Path.GetFileName(path),".msoln",StringComparison.OrdinalIgnoreCase))
                path=Path.GetDirectoryName(path);
            string root=Path.GetPathRoot(path);
            return path.Length==root.Length?path:path.TrimEnd('\\','/');
        }catch(ArgumentException){return path;}catch(NotSupportedException){return path;}catch(PathTooLongException){return path;}
    }

    LocalIoDraft ReadSavedIoDraft() {
        string file=Path.Combine(settingsFolder,"io_settings.json");
        try{
            if(File.Exists(file)){
                var state=Json.Read(File.ReadAllText(file));
                return new LocalIoDraft{Config=Json.Str(state,"configPath"),Mapping=Json.Str(state,"mappingPath"),Hub=Json.Str(state,"hubAddress")};
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}catch(FormatException){}catch(ArgumentException){}catch(InvalidOperationException){}
        return new LocalIoDraft();
    }

    LocalIoDraft ReadIoDraft() {
        return new LocalIoDraft{Config=I<TextBox>("ConfigPath").Text,Mapping=I<TextBox>("MappingPath").Text,Hub=I<TextBox>("IoHubAddress").Text};
    }

    static bool SameConfigurationPath(string first,string second) {
        return String.Equals(first.Trim().Trim('"'),second.Trim().Trim('"'),StringComparison.OrdinalIgnoreCase);
    }

    void ShowConfigurationChanges(StackPanel host,Tuple<string,string,string>[] rows,Action revert) {
        host.Children.Clear();
        host.Visibility=rows.Length==0?Visibility.Collapsed:Visibility.Visible;
        if(rows.Length==0)return;
        var header=new DockPanel{Margin=new Thickness(0,4,0,6)};
        var undo=SLText("");
        var link=new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("撤回草稿"));
        link.IsEnabled=pendingIoConfiguration==null;
        link.Click+=(s,e)=>revert();
        undo.Inlines.Add(link);DockPanel.SetDock(undo,Dock.Right);
        header.Children.Add(undo);
        header.Children.Add(SLText(rows.Length+" 项待应用",true));
        host.Children.Add(header);
        var grid=new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(100)});
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        Action<string,int,int,bool> cell=(text,column,row,bold)=>{
            var label=SLText(text,bold);
            label.TextWrapping=TextWrapping.Wrap;
            label.Margin=new Thickness(column==0?0:9,3,4,5);
            label.ToolTip=text;
            Grid.SetColumn(label,column);Grid.SetRow(label,row);grid.Children.Add(label);
        };
        grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        cell("已保存",1,0,true);cell("待应用",2,0,true);
        for(int i=0;i<rows.Length;i++){
            grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            cell(rows[i].Item1,0,i+1,true);
            cell(String.IsNullOrWhiteSpace(rows[i].Item2)?"未设置":rows[i].Item2,1,i+1,false);
            cell(String.IsNullOrWhiteSpace(rows[i].Item3)?"清空":rows[i].Item3,2,i+1,false);
        }
        host.Children.Add(grid);
    }

    void RefreshConfigurationChanges() {
        if(schemeChanges!=null){
            string current=PreviewSchemePath(E<TextBox>("Solution").Text),next=PreviewSchemePath(configurationSchemePath.Text);
            bool changed=!SameConfigurationPath(current,next);
            configurationSchemeApply.IsEnabled=changed;
            configurationSchemeApply.Visibility=changed?Visibility.Visible:Visibility.Collapsed;
            ShowConfigurationChanges(schemeChanges,changed?new[]{Tuple.Create("方案目录",current,next)}:new Tuple<string,string,string>[0],
                ()=>configurationSchemePath.Text=E<TextBox>("Solution").Text);
        }
        RefreshConfigurationCheck();
        if(ioChanges==null||savedIoDraft==null)return;
        var now=ReadIoDraft();var old=savedIoDraft;
        var rows=new System.Collections.Generic.List<Tuple<string,string,string>>();
        if(!SameConfigurationPath(old.Config,now.Config))rows.Add(Tuple.Create("PLC 配置",old.Config,now.Config));
        if(!SameConfigurationPath(old.Mapping,now.Mapping))rows.Add(Tuple.Create("IO 映射",old.Mapping,now.Mapping));
        if(!String.Equals(old.Hub.Trim(),now.Hub.Trim(),StringComparison.Ordinal))rows.Add(Tuple.Create("工作站服务",old.Hub,now.Hub));
        ShowConfigurationChanges(ioChanges,rows.ToArray(),()=>{
            if(pendingIoConfiguration!=null)return;
            I<TextBox>("ConfigPath").Text=old.Config;
            I<TextBox>("MappingPath").Text=old.Mapping;
            I<TextBox>("IoHubAddress").Text=old.Hub;
        });
    }

    const double WorkspaceActionHeight=38;
    static void SizeWorkspaceActions(DependencyObject root,DependencyObject excluded=null){
        foreach(DependencyObject element in ActionTree(root)){
            var button=element as Button;
            if(button==null||Equals(button.Tag,"ConfigurationOptions"))continue;
            var parent=LogicalTreeHelper.GetParent(button);
            while(parent!=null&&parent!=excluded)parent=LogicalTreeHelper.GetParent(parent);
            if(excluded!=null&&parent==excluded)continue;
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

    void RefreshConfigurationCheck(){
        if(configurationCheckSummary==null)return;
        bool scheme=!String.IsNullOrWhiteSpace(E<TextBox>("Solution").Text);
        string runtime=E<TextBox>("Suite").Text.Trim().TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
        bool plc=!String.IsNullOrWhiteSpace(I<TextBox>("ConfigPath").Text);
        bool map=!String.IsNullOrWhiteSpace(I<TextBox>("MappingPath").Text);
        configurationCheckSummary.Text=scheme?
            (runtime.Length==0?"软件版本待识别":Path.GetFileName(runtime))+
            "   ·   "+(plc?"已找到 PLC 配置":"缺少 PLC 配置")+
            "   ·   "+(map?"已找到 IO 映射":"连接时核对 IO 映射"):"选定方案后显示核对结果";
        if(configurationFirstSetup!=null)
            configurationFirstSetup.Visibility=scheme&&!plc?Visibility.Visible:Visibility.Collapsed;
    }

    FrameworkElement ConfigurationOptions(string label,string summary,Panel body){
        var container=new StackPanel { Margin=new Thickness(0,5,0,4) };
        var details=SLCard(body);
        details.Margin=new Thickness(0,4,0,0);
        details.Visibility=Visibility.Collapsed;
        var heading=new DockPanel();
        var chevron=new System.Windows.Shapes.Path {
            Width=11,Height=6,Stretch=Stretch.Fill,StrokeThickness=1.5,
            Data=Geometry.Parse("M 0,0 L 5.5,5 L 11,0"),
            VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(16,0,2,0),
            RenderTransformOrigin=new Point(.5,.5)
        };
        var rotation=new RotateTransform();
        chevron.RenderTransform=rotation;
        DockPanel.SetDock(chevron,Dock.Right);
        heading.Children.Add(chevron);
        var labels=new StackPanel();
        labels.Children.Add(new TextBlock { Text=label,FontWeight=FontWeights.SemiBold });
        labels.Children.Add(new TextBlock { Text=summary,FontSize=11,Opacity=.76,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,0) });
        heading.Children.Add(labels);
        var header=SLButton(label,()=>{
            bool open=details.Visibility!=Visibility.Visible;
            details.Visibility=open?Visibility.Visible:Visibility.Collapsed;
            bool animate=pressFeedback&&appearanceIntensity>0&&SystemParameters.ClientAreaAnimation;
            var ease=new CubicEase { EasingMode=EasingMode.EaseOut };
            double angle=open?180:0;
            if(animate){
                rotation.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(angle,TimeSpan.FromMilliseconds(180)){EasingFunction=ease});
                if(open)details.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(.55,1,TimeSpan.FromMilliseconds(180)){EasingFunction=ease});
            }else{
                rotation.BeginAnimation(RotateTransform.AngleProperty,null);
                rotation.Angle=angle;
            }
        });
        header.Tag="ConfigurationOptions";
        header.Content=heading;
        header.Padding=new Thickness(15,8,15,8);
        header.Margin=new Thickness(0);
        header.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        chevron.SetBinding(System.Windows.Shapes.Path.StrokeProperty,new Binding("Foreground"){Source=header});
        System.Windows.Automation.AutomationProperties.SetName(header,label);
        System.Windows.Automation.AutomationProperties.SetHelpText(header,summary);
        container.Children.Add(header);
        container.Children.Add(details);
        return container;
    }

    void ConfigureWorkspaceButtonMotion(Button button){
        bool wide=Equals(button.Tag,"ConfigurationOptions");
        var scale=new ScaleTransform(1,1);
        button.RenderTransformOrigin=new Point(.5,.5);
        button.RenderTransform=scale;
        var sheen=new RadialGradientBrush {
            RadiusX=wide?.25:.67,RadiusY=1.45,
            GradientStops=new GradientStopCollection {
                new GradientStop(Color.FromArgb(130,255,255,255),0),
                new GradientStop(Color.FromArgb(38,234,250,255),.48),
                new GradientStop(Colors.Transparent,1)
            }
        };
        button.MouseMove+=(s,e)=>{
            if(!pressFeedback||appearanceIntensity<=0||!SystemParameters.ClientAreaAnimation||button.ActualWidth<=0||button.ActualHeight<=0)return;
            var light=button.Template.FindName("HoverLight",button) as Border;
            if(light==null)return;
            if(light.Background!=sheen)light.Background=sheen;
            var point=e.GetPosition(button);
            sheen.Center=new Point(point.X/button.ActualWidth,point.Y/button.ActualHeight);
            sheen.GradientOrigin=sheen.Center;
        };
        Action<double,int,bool> play=(value,milliseconds,spring)=>{
            bool animate=pressFeedback&&appearanceIntensity>0&&SystemParameters.ClientAreaAnimation&&button.IsEnabled;
            double target=animate?1+(value-1)*appearanceIntensity:1;
            IEasingFunction easing=spring?(IEasingFunction)new BackEase{EasingMode=EasingMode.EaseOut,Amplitude=.55}:new CubicEase{EasingMode=EasingMode.EaseOut};
            foreach(var property in new[]{ScaleTransform.ScaleXProperty,ScaleTransform.ScaleYProperty}){
                if(animate)scale.BeginAnimation(property,new DoubleAnimation(target,TimeSpan.FromMilliseconds(milliseconds)){EasingFunction=easing});
                else {scale.BeginAnimation(property,null);scale.SetValue(property,1.0);}
            }
        };
        double hover=wide?1.003:1.025;
        button.MouseEnter+=(s,e)=>play(hover,130,false);
        button.MouseLeave+=(s,e)=>play(1,155,false);
        button.PreviewMouseLeftButtonDown+=(s,e)=>play(wide?.997:.975,75,false);
        button.PreviewMouseLeftButtonUp+=(s,e)=>play(button.IsMouseOver?hover:1,195,true);
        button.LostMouseCapture+=(s,e)=>play(button.IsMouseOver?hover:1,195,true);
        button.IsEnabledChanged+=(s,e)=>{if(!button.IsEnabled)play(1,0,false);};
    }

    StackPanel ConfigurationSection(string title) {
        var content=new StackPanel();
        content.Children.Add(SLText(title,true));
        var card=SLCard(content);
        card.Margin=new Thickness(0,0,0,10);
        card.Padding=new Thickness(15,11,15,11);
        card.VerticalAlignment=VerticalAlignment.Top;
        setupSteps.Children.Add(card);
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
        UseConfigurationScheme();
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
        try { ApplyConfigurationScheme(configurationSchemePath.Text); }
        catch(Exception error){stationSummary.Text=error.GetBaseException().Message;}
    }

    void ApplyConfigurationScheme(string input){
        RequireApplicationAccess();
        if(stationIoBusy||pendingIoConfiguration!=null||connectionIoPending||directConnected||directBusy)
            throw new InvalidOperationException("请先结束 IO 操作并断开 IO，再切换方案。");
        StationRequireSwitch();
        input=input.Trim().Trim('"');
        if(input.Length==0)throw new ArgumentException("请输入方案目录，或选择一个方案文件夹。");
        string path=Path.GetFullPath(input);
        if(File.Exists(path)&&Path.GetFileName(path).Equals(".msoln",StringComparison.OrdinalIgnoreCase))path=Path.GetDirectoryName(path);
        if(!File.Exists(Path.Combine(path,".msoln")))throw new ArgumentException("此目录找不到 .msoln，请选择方案根目录。");
        SaveSettings(path);
        connectionSelectionTimer.Stop();
        connectionSelectionPending=false;
        suppressSchemeAutoConnect=true;
        try{E<TextBox>("Solution").Text=path;}finally{suppressSchemeAutoConnect=false;}
        configurationSchemePath.Text=path;
        stationSummary.Text="方案已保存";
    }

    void SetupRefresh() {
        if(ioChanges!=null){savedIoDraft=ReadSavedIoDraft();RefreshConfigurationChanges();}
        if (configurationCamera!=null) configurationCamera.Text=sceneVisionName.Length==0?"":sceneVisionName+" · "+sceneCameraModel+
            " · "+(sceneCalibration==null?"外参待配置":"已读取外参");
    }

    void OpenIoConfiguration() {
        ShowStationIoConfiguration();
    }

    string CurrentIoConfiguration() {
        return Json.Write(new { config=I<TextBox>("ConfigPath").Text,mapping=I<TextBox>("MappingPath").Text,
            hub=I<TextBox>("IoHubAddress").Text,suite=Suite });
    }

    void ReadIoConfiguration() {
        if (pendingIoConfiguration!=null) return;
        if(connected||connectionIoPending){configurationIoStatus.Text="请断开 IO 后再读取配置。";return;}
        if (string.IsNullOrWhiteSpace(I<TextBox>("ConfigPath").Text)) {
            configurationIoStatus.Text="请先选择 PLC 配置文件。";
            I<TextBox>("ConfigPath").Focus();
            return;
        }
        try {
            pendingIoConfiguration=CurrentIoConfiguration();
            SetIoState();
            RefreshConfigurationChanges();
            EnsureIo();
            Send(ConfigCommand("config",I<TextBox>("ConfigPath").Text));
            configurationIoStatus.Text="正在读取 IO 配置…";
        } catch (Exception error) { FinishIoConfigurationRead(error.GetBaseException().Message); }
    }

    void FinishIoConfigurationRead(string error) {
        if (pendingIoConfiguration==null) return;
        string original=pendingIoConfiguration;
        pendingIoConfiguration=null;
        SetIoState();
        RefreshConfigurationChanges();
        if (error.Length>0) { configurationIoStatus.Text=error; return; }
        if (original!=CurrentIoConfiguration()) { configurationIoStatus.Text="配置已修改，请重新读取。"; return; }
        try {
            SaveLocalIoConfiguration();
            configurationIoStatus.Text="IO 配置已保存";
        } catch (Exception failure) { configurationIoStatus.Text="保存未完成："+failure.GetBaseException().Message; }
    }
}
}
