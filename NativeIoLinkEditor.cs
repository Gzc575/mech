using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;

namespace MechMindExportTool {
public sealed class GzcIoLinkOutputChoice : INotifyPropertyChanged {
    public event PropertyChangedEventHandler PropertyChanged;
    public int Port { get; set; }
    public string Code { get { return "DO"+Port; } }
    public string Name { get; set; }
    public string Address { get; set; }
    public IoChannel Channel { get; set; }
    public UiActionCommand Trial { get; set; }
    public string TrialLabel { get { return Code+" 试点"; } }
    public string JoinLabel { get { return Code+" 加入联动"; } }
    public string Readback { get { return Channel.ValueText; } }
    public string TrialCaption { get { return Channel.Value.HasValue?"试点置 "+(1-Channel.Value.Value):"等待有效读回"; } }
    bool canTrial;
    bool selected;
    int target=-1;
    public bool CanTrial {
        get { return canTrial; }
        set { if (canTrial!=value) { canTrial=value; Notify("CanTrial"); } }
    }
    public void Sample(int? value) {
        int? before=Channel.Value;
        if (value.HasValue) Channel.Sample(value.Value);
        else Channel.Unknown();
        if (before!=value) { Notify("Readback"); Notify("TrialCaption"); }
    }
    public bool Selected {
        get { return selected; }
        set { if (selected!=value) { selected=value; Notify("Selected"); } }
    }
    public int Target {
        get { return target; }
        set { if (target!=value) { target=value; Notify("TargetZero"); Notify("TargetOne"); } }
    }
    public bool TargetZero { get { return Target==0; } set { if (value) Target=0; } }
    public bool TargetOne { get { return Target==1; } set { if (value) Target=1; } }
    void Notify(string property) {
        var changed=PropertyChanged;
        if (changed!=null) changed(this,new PropertyChangedEventArgs(property));
    }
}

public partial class Tool {
    Action<Dictionary<string,object>> ioLinkEditorReadback;

    void EditIoLink(GzcIoLink original) {
        if (original==null && String.IsNullOrWhiteSpace(I<TextBox>("ConfigPath").Text)) {
            OpenIoConfiguration();
            return;
        }
        EditIoLink(original,null);
    }

    GzcIoLink EditIoLink(GzcIoLink original,IEnumerable<Signal> selection) {
        RequireApplicationAccess();
        if (ioLinkPending!=null) throw new Exception("联动正在执行，请结束后修改。");
        if (ioLinkLoadError) throw new Exception("请先处理无法读取的联动配置："+IoLinkFile);
        if (!IoOverviewHasCurrentRoute()) throw new Exception("请先在配置区读取当前工作站的 IO 配置。");
        int generation=mappingGeneration;
        string context=IoLinkContext, workspace=ioOverviewRoot;
        Func<bool> current=()=>generation==mappingGeneration && context==IoLinkContext && IoSamePath(workspace,ioOverviewRoot);
        var initial=(original==null?selection:original.outputs)??Enumerable.Empty<Signal>();
        var targets=initial.ToDictionary(signal=>signal.port,signal=>signal.value);
        var ports=doNumbering.Ports(SignalRange.Everything(),doLength).Where(port=>doNumbering.Source(port).Length>0);
        var choices=new ObservableCollection<GzcIoLinkOutputChoice>();
        var view=new ListCollectionView(choices);
        GzcIoLink saved=null;

        var dialog=new Window {
            Title="MECH-GZC · "+(original==null?"新建联动":"修改联动"),Width=1000,Height=660,MinWidth=710,MinHeight=490,
            Owner=window.IsVisible?window:null,WindowStartupLocation=WindowStartupLocation.CenterOwner
        };
        var root=new DockPanel { Margin=new Thickness(18) };
        var header=new StackPanel();
        DockPanel.SetDock(header,Dock.Top);
        root.Children.Add(header);
        var name=new TextBox { Name="IoLinkName", Text=original==null?"":original.name,Padding=new Thickness(8),Margin=new Thickness(0,0,0,10) };
        header.Children.Add(Label("联动名称",true));
        header.Children.Add(name);
        var tools=new WrapPanel();
        var enable=new CheckBox { Content="手动使能",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,14,6) };
        var mainEnable=I<System.Windows.Controls.Primitives.ToggleButton>("ManualEnable");
        enable.SetBinding(CheckBox.IsCheckedProperty,new Binding("IsChecked") { Source=mainEnable,Mode=BindingMode.OneWay });
        enable.SetBinding(CheckBox.IsEnabledProperty,new Binding("IsEnabled") { Source=mainEnable });
        enable.Click+=(s,e)=>RequestManualEnable(enable.IsChecked==true);
        tools.Children.Add(enable);
        var stop=ActionButton("停止",()=>Send(new{action="stop"}));
        tools.Children.Add(stop);
        var onlySelected=new CheckBox { Name="IoLinkOnlySelected",Content="只看已选",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,15,6) };
        tools.Children.Add(onlySelected);
        var count=Label("");
        count.VerticalAlignment=VerticalAlignment.Center;
        tools.Children.Add(count);
        var search=new TextBox { Name="IoLinkSearch",Width=210,Margin=new Thickness(0,5,0,6),ToolTip="输入 DO 名称、编号或实际设备位号" };
        tools.Children.Add(new Expander { Header="筛选点位",Content=search,Margin=new Thickness(12,0,0,0) });
        header.Children.Add(tools);

        var footer=new StackPanel { Margin=new Thickness(0,10,0,0) };
        DockPanel.SetDock(footer,Dock.Bottom);
        root.Children.Add(footer);
        var settings=new WrapPanel();
        settings.Children.Add(new TextBlock { Text="DO 写完后观察 DI",VerticalAlignment=VerticalAlignment.Center });
        var seconds=new TextBox { Text=(original==null?2:original.seconds).ToString(CultureInfo.CurrentCulture),Width=64,Padding=new Thickness(6),Margin=new Thickness(8,0,7,0) };
        settings.Children.Add(seconds);
        settings.Children.Add(new TextBlock { Text="秒",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,15,0) });
        footer.Children.Add(settings);
        var error=Label("");
        footer.Children.Add(error);
        var commands=new WrapPanel { HorizontalAlignment=HorizontalAlignment.Right };
        footer.Children.Add(commands);
        var columns=new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(2,GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(1,GridUnitType.Star),MinWidth=190 });
        root.Children.Add(columns);
        var left=new DockPanel { Margin=new Thickness(0,6,8,0) };
        var doHeading=Label("DO 卡片",true);
        DockPanel.SetDock(doHeading,Dock.Top);
        left.Children.Add(doHeading);
        var cards=new ItemsControl { Name="IoLinkOutputs",ItemsSource=view,
            ItemsPanel=new ItemsPanelTemplate(new FrameworkElementFactory(typeof(GzcIoViewportPanel))) };
        cards.Resources["SignalButton"]=io.FindResource("SignalButton");
        GzcIoCardSize.SetWidth(cards,186);
        cards.ItemTemplate=(DataTemplate)XamlReader.Parse(
            @"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' xmlns:gzc='clr-namespace:MechMindExportTool;assembly=MECH-GZC'>
                <Border Width='{Binding Path=(gzc:GzcIoCardSize.Width),RelativeSource={RelativeSource Self}}' Margin='0,0,8,8'
                        BorderBrush='{DynamicResource Gzc.Border.FFE0E8F4}' BorderThickness='1' CornerRadius='5'>
                  <StackPanel>
                    <Button Style='{DynamicResource SignalButton}' Width='Auto' Margin='0' Command='{Binding Trial}' IsEnabled='{Binding CanTrial}'
                            AutomationProperties.Name='{Binding TrialLabel}' ToolTip='{Binding Address}'
                            Background='{Binding Channel.Surface}' Foreground='{Binding Channel.Ink}' BorderBrush='{Binding Channel.Outline}'>
                      <Grid>
                        <Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
                        <Grid.RowDefinitions><RowDefinition Height='Auto'/><RowDefinition Height='Auto'/><RowDefinition Height='Auto'/></Grid.RowDefinitions>
                        <TextBlock Text='{Binding Code}' FontWeight='SemiBold' VerticalAlignment='Center'/>
                        <TextBlock Grid.Column='1' Text='{Binding Channel.ValueText}' FontSize='20'/>
                        <TextBlock Grid.Row='1' Grid.ColumnSpan='2' Text='{Binding Name}' TextWrapping='Wrap' Margin='0,3,0,0'/>
                        <TextBlock Grid.Row='2' Grid.ColumnSpan='2' Text='{Binding TrialCaption}' Margin='0,5,0,0'/>
                      </Grid>
                    </Button>
                    <CheckBox Content='加入联动' Margin='10,8,8,7' AutomationProperties.Name='{Binding JoinLabel}'
                              IsChecked='{Binding Selected, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}'/>
                    <StackPanel x:Name='Targets' Orientation='Horizontal' Margin='10,0,8,8' Visibility='Collapsed'>
                      <TextBlock Text='首次目标' Margin='0,0,9,0'/>
                      <RadioButton Content='0' Margin='0,0,12,0' IsChecked='{Binding TargetZero, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}'/>
                      <RadioButton Content='1' IsChecked='{Binding TargetOne, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}'/>
                    </StackPanel>
                  </StackPanel>
                </Border>
                <DataTemplate.Triggers>
                  <DataTrigger Binding='{Binding Selected}' Value='True'><Setter TargetName='Targets' Property='Visibility' Value='Visible'/></DataTrigger>
                </DataTemplate.Triggers>
              </DataTemplate>");
        left.Children.Add(new ScrollViewer { Content=cards,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled });
        columns.Children.Add(left);
        var right=new StackPanel { Margin=new Thickness(12,6,0,0) };
        right.Children.Add(Label("试点读回",true));
        var status=Label("");
        right.Children.Add(status);
        right.Children.Add(Label("本轮 DI 变化",true));
        var feedback=Label("");
        feedback.Name="IoLinkTrialFeedback";
        right.Children.Add(feedback);
        var observationView=new ScrollViewer { Content=right,VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
        Grid.SetColumn(observationView,1);
        columns.Children.Add(observationView);

        DiCapture shown=null;
        Action refreshTrial=null;

        Action updateCount=()=>count.Text="已选 "+choices.Count(choice=>choice.Selected)+" 个 DO";
        Func<int,GzcIoLinkOutputChoice> add=port=>{
            var choice=new GzcIoLinkOutputChoice {
                Port=port,Name=DisplayOutputName(port),Address=doNumbering.Address("DO",port,doLength),
                Channel=CreateNamedChannel("DO",port,doNumbering.Resolve(port,doLength),doNumbering.Address("DO",port,doLength))
            };
            choice.Trial=new UiActionCommand(()=>{
                try {
                    if (!current()) throw new Exception("IO 来源已变化，请重新打开联动。");
                    TestIoLinkOutput(port,choice.Channel.Value??-1,MobileContext(),Number(seconds.Text,"观察时间"));
                    shown=ioTrialCapture;
                    refreshTrial();
                } catch (Exception e) { status.Text=e.Message;shown=null;feedback.Text=""; }
            });
            int target;
            if (targets.TryGetValue(port,out target)) { choice.Selected=true; choice.Target=target; }
            choice.PropertyChanged+=(sender,args)=>{
                if (args.PropertyName!="Selected") return;
                updateCount();
                if (onlySelected.IsChecked==true) view.Refresh();
            };
            choices.Add(choice);
            return choice;
        };
        foreach (int port in targets.Keys.Union(ports).OrderByDescending(port=>targets.ContainsKey(port)).ThenBy(port=>port)) add(port);
        string term="";
        view.Filter=item=>{
            var choice=(GzcIoLinkOutputChoice)item;
            return (onlySelected.IsChecked!=true || choice.Selected) && (term.Length==0 ||
                (choice.Code+" "+choice.Port+" "+choice.Name+" "+choice.Address).IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0);
        };
        search.TextChanged+=(sender,args)=>{term=search.Text.Trim();view.Refresh();};
        onlySelected.Click+=(sender,args)=>view.Refresh();
        updateCount();

        Action<Dictionary<string,object>> refresh=sample=>{
            var bits=current() && ioHealthy && sample!=null?SnapshotBits(sample):null;
            stop.IsEnabled=connected&&current();
            bool canTrial=connected&&bits!=null&&manualArmed&&manualClock.Elapsed.TotalSeconds<manualDeadline&&
                !running&&!manualWritePending&&!manualEnablePending&&!sequenceRequestPending&&!probeBusy&&!probeCommandPending&&ioLinkPending==null;
            foreach (var choice in choices) {
                int value;
                choice.Sample(bits!=null && bits.TryGetValue("DO:"+choice.Port,out value)?(int?)value:null);
                choice.CanTrial=canTrial&&choice.Channel.Value.HasValue;
            }
            if (!current()) { status.Text="IO 来源已变化，请重新打开联动。";feedback.Text=""; }
            else if (shown==null) status.Text=bits==null?"连接 IO 后可试点。":manualArmed?"点击 DO 卡片试点。":"开启手动使能后可点击 DO 卡片。";
        };
        refreshTrial=()=>{
            refresh(panelSnapshot);
            if (!current() || shown==null || shown!=ioTrialCapture) return;
            status.Text=lastManualRequestId==shown.Id?I<TextBlock>("LastActionResult").Text:shown.Name;
            string changes=shown.FormatChanges(DiLabel);
            feedback.Text=changes.Length>0?changes:ioTrialObserving?"尚无 DI 变化。":"本轮无 DI 变化。";
        };
        ioLinkEditorReadback+=refresh;
        ioTrialViews.Add(refreshTrial);
        dialog.Closed+=(sender,args)=>{ioLinkEditorReadback-=refresh;ioTrialViews.Remove(refreshTrial);};
        refresh(panelSnapshot);
        if (choices.Count==0) header.Children.Add(Label("还没有可选 DO。读取 IO 映射，或连接后查看 PLC 点位。"));

        var manual=new WrapPanel { Margin=new Thickness(0,6,0,0) };
        var manualPort=new TextBox { Width=90,Margin=new Thickness(0,0,8,0),ToolTip="输入 DO 编号" };
        manual.Children.Add(manualPort);
        manual.Children.Add(ActionButton("加入编号",()=>{
            int port;
            if (!current()) { error.Text="当前工作站或映射已变化，请重新打开联动。"; return; }
            if (!Int32.TryParse(manualPort.Text.Trim(),out port) || port<0) { error.Text="请输入有效的 DO 编号。"; return; }
            var choice=choices.FirstOrDefault(entry=>entry.Port==port);
            if (choice==null && (doNumbering.Source(port).Length==0 || doNumbering.Segments==null && doLength>0 && port>=doLength)) {
                error.Text="当前 IO 配置中找不到 DO"+port+"。";
                return;
            }
            choice=choice??add(port);
            choice.Selected=true;
            search.Clear();
            cards.UpdateLayout();
            refresh(panelSnapshot);
            manualPort.Clear();
            error.Text="";
        }));
        footer.Children.Insert(1,new Expander { Header="按编号添加",Content=manual });

        if (original!=null) commands.Children.Add(ActionButton("删除联动",()=>{
            try {
                int index=ioLinks.IndexOf(original);
                if (index<0) throw new Exception("联动已变化，请重新打开。");
                ioLinks.RemoveAt(index);
                try { SaveIoLinks(); } catch { ioLinks.Insert(index,original); throw; }
                RefreshIoLinks();
                dialog.Close();
            } catch (Exception e) { error.Text=e.Message; }
        }));
        commands.Children.Add(ActionButton("取消",()=>dialog.Close()));
        commands.Children.Add(ActionButton("保存",()=>{
            try {
                if (!current()) throw new Exception("当前工作站或映射已变化，请重新打开联动。");
                var selected=choices.Where(choice=>choice.Selected).ToList();
                if (selected.Count<2) throw new Exception("请勾选至少两个 DO。");
                var incomplete=selected.FirstOrDefault(choice=>choice.Target<0);
                if (incomplete!=null) throw new Exception("请设置 "+incomplete.Code+" 的首次目标值。");
                saved=SaveIoLinkEdit(original,name.Text,selected.Select(choice=>new Signal { port=choice.Port,value=choice.Target }).ToList(),
                    Number(seconds.Text,"观察时间"),context);
                dialog.Close();
            } catch (Exception e) { error.Text=e.Message; }
        },true));
        dialog.Content=root;
        dialog.Loaded+=(sender,args)=>name.Focus();
        dialog.ShowDialog();
        return saved;
    }
}
}
