using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

namespace MechMindExportTool {
public partial class Tool {
    Window stationSetupWindow;

    void OpenStationSetup() {
        if(stationSetupWindow!=null) {
            if(stationSetupWindow.WindowState==WindowState.Minimized)stationSetupWindow.WindowState=WindowState.Normal;
            stationSetupWindow.Activate();
            return;
        }
        var setup=new StationSetupWorkspace(this);
        stationSetupWindow=setup.Window;
        stationSetupWindow.Closed+=(s,e)=>stationSetupWindow=null;
        stationSetupWindow.Show();
    }

    sealed partial class StationSetupWorkspace {
        readonly Tool tool;
        readonly ComboBox adapters=new ComboBox{MinWidth=230,DisplayMemberPath="Label"};
        readonly ComboBox protocol=new ComboBox{MinWidth=145,IsEditable=true,
            ItemsSource=new[]{"Modbus TCP","EtherNet/IP（AB）","S7","SLMP","其他"},SelectedIndex=0};
        readonly TextBox plc=Field("",147), robot=Field("",147), port=Field("502",77), unit=Field("1",65),
            start=Field("0",78), count=Field("16",72), vizNumber=Field("",100), signalName=Field("",165);
        readonly ComboBox direction=new ComboBox{ItemsSource=new[]{"DI","DO"},SelectedIndex=0,MinWidth=65};
        readonly ComboBox level=new ComboBox{ItemsSource=new[]{"1","0"},SelectedIndex=0,MinWidth=65};
        readonly ComboBox mappingSource=new ComboBox{ItemsSource=new[]{"Modbus TCP","AB PLC 直连"},SelectedIndex=0,MinWidth=130};
        readonly ObservableCollection<DirectIoRow> inputs=new ObservableCollection<DirectIoRow>(),
            outputs=new ObservableCollection<DirectIoRow>();
        readonly ObservableCollection<string> history=new ObservableCollection<string>();
        readonly ObservableCollection<Dictionary<string,object>> mappings=new ObservableCollection<Dictionary<string,object>>();
        readonly ObservableCollection<Dictionary<string,object>> devices=new ObservableCollection<Dictionary<string,object>>();
        readonly DispatcherTimer timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(600)};
        readonly TextBlock status, sampleStatus, mappingStatus;
        readonly DataGrid inputGrid,outputGrid;
        DataGrid abInputGrid,abOutputGrid;
        readonly DataGrid scanTable;
        readonly Button checkNetwork;
        readonly Expander manualNetwork;
        readonly StackPanel endpoints;
        readonly WrapPanel rangeBar;
        readonly CheckBox readInputs=new CheckBox{Content="离散输入",IsChecked=true},
            readCoils=new CheckBox{Content="线圈",IsChecked=true};
        bool polling,busy,closed,refreshingDiscoveryRow;
        int connectionEpoch;
        string lastAdapter="",readIdentity="";
        readonly Dictionary<string,string> pointNames=new Dictionary<string,string>();
        string DraftPath{get{return Path.Combine(tool.settingsFolder,"station-setup.json");}}
        public readonly Window Window;

        public StationSetupWorkspace(Tool tool) {
            this.tool=tool;
            Window=new Window{Owner=tool.window,Title="MECH-GZC · 工作站初始化",Width=1100,Height=780,MinWidth=680,MinHeight=460,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.CanResize};
            StationSetupAppearance.Apply(Window);
            Window.SetResourceReference(Control.BackgroundProperty,"Gzc.Background.FFF2F5FA");
            var root=new DockPanel{Margin=new Thickness(20)};
            var heading=tool.SLText("工作站初始化",true);heading.FontSize=22;
            heading.Margin=new Thickness(0,0,0,12);DockPanel.SetDock(heading,Dock.Top);root.Children.Add(heading);
            status=tool.SLText("选择网卡后即可检查设备。");status.TextWrapping=TextWrapping.Wrap;
            DockPanel.SetDock(status,Dock.Bottom);root.Children.Add(status);
            var tabs=new TabControl{Name="StationSetupTabs"};
            root.Children.Add(tabs);
            Window.Content=root;

            var network=new StackPanel();
            var flow=new StackPanel();
            flow.Children.Add(tool.SLText("检查设备",true));
            var nic=Bar();
            adapters.Tag="GlassSelect";
            StationSetupAppearance.Field(adapters);
            nic.Children.Add(tool.GlassSelectHost(adapters,"网卡"));
            checkNetwork=tool.SLButton("检查并连接",()=>Run(Scan),true);
            nic.Children.Add(checkNetwork);
            flow.Children.Add(nic);
            var progress=tool.SLText("");
            progress.SetBinding(TextBlock.TextProperty,new Binding("Text"){Source=status});
            flow.Children.Add(progress);
            var mainCard=tool.SLCard(flow);
            mainCard.Margin=new Thickness(0,0,0,10);
            network.Children.Add(mainCard);

            endpoints=new StackPanel();
            manualNetwork=new Expander{Header="手动配置地址与协议",Content=endpoints};
            var deviceTools=Bar();
            var usePlc=tool.SLButton("选中地址用作 PLC",()=>PickAddress(plc));
            var useRobot=tool.SLButton("选中地址用作机器人",()=>PickAddress(robot));
            deviceTools.Children.Add(usePlc);
            deviceTools.Children.Add(useRobot);
            deviceTools.Children.Add(tool.SLButton("刷新网卡",RefreshAdapters));
            var entry=new ComboBox{ItemsSource=new[]{"PLC 已有地址","PLC 首次设地址"},SelectedIndex=0,MinWidth=170};
            StationSetupAppearance.Field(entry);
            var first=Bar();
            first.Children.Add(tool.SLButton("推荐 PLC 地址",Recommend));
            first.Children.Add(tool.SLText("在 PLC 厂商工具写入地址，回到本页检查设备。"));
            first.Visibility=Visibility.Collapsed;
            entry.SelectionChanged+=(s,e)=>first.Visibility=entry.SelectedIndex==1?Visibility.Visible:Visibility.Collapsed;
            var addressBar=Bar();addressBar.Children.Add(entry);
            AddField(addressBar,"PLC IP",plc);AddField(addressBar,"协议",protocol);
            AddField(addressBar,"机器人 IP",robot);
            endpoints.Children.Add(addressBar);endpoints.Children.Add(first);
            var operations=Bar();
            operations.Children.Add(tool.SLButton("检查 PLC 地址",()=>Run(()=>Probe(plc))));
            operations.Children.Add(tool.SLButton("检查机器人地址",()=>Run(()=>Probe(robot))));
            operations.Children.Add(tool.SLButton("读取 PLC 标识",()=>Run(Identify)));
            operations.Children.Add(tool.SLButton("登记 PLC",()=>Register("plc",plc)));
            operations.Children.Add(tool.SLButton("登记机器人",()=>Register("robot",robot)));
            operations.Children.Add(tool.SLButton("撤回",UndoDraft));
            operations.Children.Add(tool.SLButton("恢复",RedoDraft));
            var advancedNetwork=new StackPanel();
            advancedNetwork.Children.Add(deviceTools);
            advancedNetwork.Children.Add(operations);
            var addressTools=new Expander{Header="地址工具与登记",Content=advancedNetwork};
            endpoints.Children.Add(addressTools);
            var manualCard=tool.SLCard(manualNetwork);
            manualCard.Margin=new Thickness(0,10,0,0);
            var deviceTable=Table(devices,"kind:设备种类","ip:地址","protocol:协议");
            var registered=new StackPanel();
            registered.Children.Add(SignalTable(deviceTable,"尚未登记设备。"));
            var deviceActions=Bar();
            deviceActions.Children.Add(tool.SLButton("移除所选设备",()=>{
                var selected=deviceTable.SelectedItem as Dictionary<string,object>;
                if(selected!=null)ChangeDraft(()=>devices.Remove(selected));
            }));
            registered.Children.Add(deviceActions);
            var registeredCard=tool.SLCard(new Expander{Header="已登记设备",Content=registered});
            registeredCard.Margin=new Thickness(0,10,0,0);
            var results=new StackPanel();
            results.Children.Add(tool.SLText("本轮检查结果",true));
            scanTable=Table(discovered,"kind:设备","ip:地址","model_summary:品牌与型号",
                "reachability:地址响应","identity:设备身份","state:连接与读回");
            results.Children.Add(SignalTable(scanTable,"检查后显示设备身份及连接结果。"));
            var evidence=tool.SLText("");
            results.Children.Add(evidence);
            var scanActions=Bar();
            var configureSelected=tool.SLButton("手动配置",()=>{
                var row=SelectedDevice;
                if(NeedsAbSettings(row)){
                    PickAddress(plc);
                    OpenDirectIo();
                    return;
                }
                manualNetwork.IsExpanded=true;
                if(Json.Str(row,"role")=="plc")PickAddress(plc);
                else if(Json.Str(row,"role")=="robot")PickAddress(robot);
                else addressTools.IsExpanded=true;
                manualNetwork.BringIntoView();
            });
            scanActions.Children.Add(configureSelected);
            results.Children.Add(scanActions);
            Action updateSelection=()=>{
                var selected=SelectedDevice;
                string state=Json.Str(selected,"state");
                string detail=Json.Str(selected,"evidence");
                evidence.Text=String.Join("\n",new[]{detail.Length==0?"":"协议依据 · "+detail,
                    state.Length==0?"":"连接与读回 · "+state}.Where(line=>line.Length>0));
                evidence.Visibility=evidence.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
                configureSelected.Content=NeedsAbSettings(selected)?"打开 AB PLC 配置":"手动配置";
                scanActions.Visibility=NeedsManualSetup(selected)?Visibility.Visible:Visibility.Collapsed;
                usePlc.IsEnabled=useRobot.IsEnabled=selected!=null;
            };
            scanTable.SelectionMode=DataGridSelectionMode.Single;
            scanTable.SelectionChanged+=(s,e)=>{
                updateSelection();
                if(e.Source==scanTable)ConnectSelectedRow();
            };
            scanTable.PreviewKeyDown+=(s,e)=>{
                if(e.Key==System.Windows.Input.Key.Enter&&CanConnectSelection(SelectedDevice)){
                    e.Handled=true;ConnectSelectedRow();
                }
            };
            adapters.SelectionChanged+=(s,e)=>UpdateNetworkAction();
            network.Children.Add(tool.SLCard(results));
            network.Children.Add(manualCard);
            network.Children.Add(registeredCard);
            var networkTab=Page("网络与设备",network);
            tabs.SelectionChanged+=(s,e)=>{
                if(e.Source==tabs)status.Visibility=tabs.SelectedItem==networkTab?Visibility.Collapsed:Visibility.Visible;
            };
            tabs.Items.Add(networkTab);
            updateSelection();

            var signals=new StackPanel();
            rangeBar=Bar();
            AddField(rangeBar,"端口",port);AddField(rangeBar,"单元号",unit);
            AddField(rangeBar,"起始地址",start);AddField(rangeBar,"数量",count);
            readInputs.Margin=new Thickness(0,0,14,6);readCoils.Margin=new Thickness(0,0,0,6);
            readInputs.VerticalAlignment=readCoils.VerticalAlignment=VerticalAlignment.Center;
            rangeBar.Children.Add(readInputs);rangeBar.Children.Add(readCoils);
            signals.Children.Add(tool.SLCard(rangeBar));
            var actions=Bar();
            actions.Children.Add(tool.SLButton("连接并观察",StartReading,true));
            actions.Children.Add(tool.SLButton("停止观察",()=>StopReading("已停止观察。")));
            actions.Children.Add(tool.SLButton("新一轮观察",ResetObservation));
            actions.Children.Add(tool.SLButton("打开 IO 总表",OpenOverview));
            actions.Children.Add(tool.SLButton("查看机器人信号",()=>{
                tool.ShowIoSource(true,"robot",true);
                Window.WindowState=WindowState.Minimized;
            }));
            actions.Children.Add(tool.SLButton("AB PLC · IO 直连配置",OpenDirectIo));
            signals.Children.Add(actions);
            sampleStatus=tool.SLText("未连接。Modbus TCP 读取 DI 与线圈。");
            sampleStatus.Margin=new Thickness(1,2,0,10);
            signals.Children.Add(sampleStatus);
            signals.Children.Add(tool.SLText("来源 · PLC / Modbus TCP"));
            inputGrid=tool.DirectGrid(inputs);
            outputGrid=tool.DirectGrid(outputs);
            StyleTable(inputGrid);StyleTable(outputGrid);
            inputGrid.Height=outputGrid.Height=218;
            inputGrid.CellEditEnding+=(s,e)=>Window.Dispatcher.BeginInvoke(new Action(SaveDraft));
            outputGrid.CellEditEnding+=(s,e)=>Window.Dispatcher.BeginInvoke(new Action(SaveDraft));
            var grid=new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());grid.ColumnDefinitions.Add(new ColumnDefinition());
            var left=new StackPanel();var right=new StackPanel();
            var changed=new CheckBox{Content="只显示变化的 DI",Margin=new Thickness(0,0,0,8)};
            var inputView=CollectionViewSource.GetDefaultView(inputs);
            inputView.Filter=item=>changed.IsChecked!=true||((DirectIoRow)item).Changes>0;
            changed.Click+=(s,e)=>inputView.Refresh();
            var inputHeading=new DockPanel();
            DockPanel.SetDock(changed,Dock.Right);
            inputHeading.Children.Add(changed);inputHeading.Children.Add(tool.SLText("DI · 离散输入",true));
            left.Children.Add(inputHeading);left.Children.Add(SignalTable(inputGrid,"等待离散输入读回"));
            right.Children.Add(tool.SLText("DO · 线圈读回",true));right.Children.Add(SignalTable(outputGrid,"等待线圈读回"));
            var leftCard=tool.SLCard(left);leftCard.Margin=new Thickness(0,0,6,10);grid.Children.Add(leftCard);
            var rightCard=tool.SLCard(right);rightCard.Margin=new Thickness(6,0,0,10);Grid.SetColumn(rightCard,1);grid.Children.Add(rightCard);
            signals.Children.Add(grid);
            signals.Children.Add(new Expander{Header="DI 连续变化记录",Content=new ListBox{ItemsSource=history,MaxHeight=140},IsExpanded=true});
            tabs.Items.Add(Page("PLC 信号",signals));
            tabs.Items.Add(Page("AB PLC 直连",BuildAbDirectView()));

            var mapping=new StackPanel();
            var bind=Bar();
            AddField(bind,"来源",mappingSource);AddField(bind,"方向",direction);AddField(bind,"信号名称",signalName);
            AddField(bind,"Viz 点号",vizNumber);AddField(bind,"有效电平",level);
            bind.Children.Add(tool.SLButton("推荐点号",RecommendViz));
            var existingViz=new ComboBox{MinWidth=145,DisplayMemberPath="Code"};
            existingViz.DropDownOpened+=(s,e)=>existingViz.ItemsSource=tool.ioOverviewRows
                .Where(row=>row.Viz&&row.Kind==(string)direction.SelectedItem).OrderBy(row=>row.Port).ToArray();
            existingViz.SelectionChanged+=(s,e)=>{
                var selected=existingViz.SelectedItem as GzcIoOverviewRow;
                if(selected!=null)vizNumber.Text=selected.Port.ToString();
            };
            AddField(bind,"现有 Viz 点",existingViz);
            bind.Children.Add(tool.SLButton("绑定选中点",BindSignal,true));
            mapping.Children.Add(tool.SLCard(bind));
            var mappingTable=Table(mappings,"direction:方向","name:名称","device:设备地址","address:实际点位","number:Viz 点号","level:有效电平");
            mapping.Children.Add(mappingTable);
            var mappingActions=Bar();
            mappingActions.Children.Add(tool.SLButton("删除选中映射",()=>{
                var item=mappingTable.SelectedItem as Dictionary<string,object>;
                if(item!=null)ChangeDraft(()=>mappings.Remove(item));
            }));
            mappingActions.Children.Add(tool.SLButton("撤回",UndoDraft));
            mappingActions.Children.Add(tool.SLButton("恢复",RedoDraft));
            mappingActions.Children.Add(tool.SLButton("保存工站草稿",SaveDraft,true));
            mappingActions.Children.Add(tool.SLButton("去 Viz 侧核对",OpenOverview));
            mapping.Children.Add(mappingActions);
            mappingStatus=tool.SLText("PLC 侧先确认值和变化，Viz 点号在 IO 总表核对。");
            mapping.Children.Add(mappingStatus);
            tabs.Items.Add(Page("Viz 映射与核对",mapping));
            timer.Tick+=(s,e)=>ReadSample();
            Window.Closed+=(s,e)=>{closed=true;timer.Stop();connectionEpoch++;};
            RefreshAdapters();LoadDraft();UpdateNetworkAction();
        }

        static TextBox Field(string value,double width){return new TextBox{Text=value,Width=width,Margin=new Thickness(4,0,14,6),VerticalContentAlignment=VerticalAlignment.Center};}
        static WrapPanel Bar(){return new WrapPanel{Margin=new Thickness(0,6,0,8)};}
        void AddField(Panel row,string label,Control input){
            var caption=tool.SLText(label);
            caption.VerticalAlignment=VerticalAlignment.Center;
            caption.Margin=new Thickness(0,0,0,6);
            StationSetupAppearance.Field(input);
            row.Children.Add(caption);row.Children.Add(input);
        }
        static TabItem Page(string title,FrameworkElement body){
            body.Margin=new Thickness(0,0,9,0);
            return new TabItem{Header=title,Content=new ScrollViewer{Content=body,Background=System.Windows.Media.Brushes.Transparent,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}};
        }
        DataGrid Table(ObservableCollection<Dictionary<string,object>> rows,params string[] columns){
            var grid=new DataGrid{ItemsSource=rows,AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,MinHeight=110,MaxHeight=265};
            foreach(string column in columns){
                var parts=column.Split(':');
                grid.Columns.Add(new DataGridTextColumn{Header=parts[1],Binding=new Binding("["+parts[0]+"]"),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
            }
            StyleTable(grid);
            return grid;
        }
        void StyleTable(DataGrid grid){
            var style=tool.window.TryFindResource(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader)) as Style;
            StationSetupAppearance.Table(grid,style);
            foreach(var column in grid.Columns){
                string name=column.Header as string??"";
                column.MinWidth=name=="名称"?75:Math.Max(40,15+name.Length*13);
            }
        }
        Grid SignalTable(DataGrid grid,string text){
            var host=new Grid();
            host.Children.Add(grid);
            var empty=tool.SLText(text);
            empty.IsHitTestVisible=false;
            empty.HorizontalAlignment=HorizontalAlignment.Center;
            empty.VerticalAlignment=VerticalAlignment.Center;
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed));
            var trigger=new DataTrigger{Binding=new Binding("Items.Count"){Source=grid},Value=0};
            trigger.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Visible));
            style.Triggers.Add(trigger);empty.Style=style;
            host.Children.Add(empty);
            return host;
        }
        StackPanel BuildAbDirectView(){
            var panel=new StackPanel();
            var actions=Bar();
            actions.Children.Add(tool.SLButton("配置连接与输出",OpenDirectIo,true));
            actions.Children.Add(tool.SLButton("新一轮观察",()=>{
                if(tool.directConnected&&tool.directDevice.SelectedIndex==0)tool.ResetDirectObservation();
            }));
            actions.Children.Add(tool.SLButton("测试记录 / 比较",tool.ShowIoRoundComparison));
            panel.Children.Add(actions);
            var state=tool.SLText("");
            state.SetBinding(TextBlock.TextProperty,new Binding("Text"){Source=tool.directStatus});
            panel.Children.Add(state);
            var plcView=new StackPanel();
            var source=new Binding("SelectedIndex"){Source=tool.directDevice};
            var triggerStyle=new Style(typeof(StackPanel));
            triggerStyle.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed));
            var plcSelected=new DataTrigger{Binding=source,Value=0};
            plcSelected.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Visible));
            triggerStyle.Triggers.Add(plcSelected);
            plcView.Style=triggerStyle;
            var output=abOutputGrid=tool.DirectGrid(tool.directDo);
            var input=abInputGrid=tool.DirectGrid(tool.directDi);
            StyleTable(output);StyleTable(input);
            output.Height=input.Height=215;
            output.SelectionChanged+=(s,e)=>tool.directOutputs.SelectedItem=output.SelectedItem;
            input.CellEditEnding+=(s,e)=>Window.Dispatcher.BeginInvoke(new Action(tool.SaveDirectSettings));
            output.CellEditEnding+=(s,e)=>Window.Dispatcher.BeginInvoke(new Action(tool.SaveDirectSettings));
            var commands=Bar();
            var arm=new CheckBox{Content="手动使能",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,12,6)};
            arm.SetBinding(CheckBox.IsEnabledProperty,new Binding("IsEnabled"){Source=tool.directArm});
            arm.SetBinding(CheckBox.IsCheckedProperty,new Binding("IsChecked"){Source=tool.directArm,Mode=BindingMode.OneWay});
            arm.Click+=(s,e)=>tool.SetDirectManual(arm.IsChecked==true);
            commands.Children.Add(arm);
            var lease=tool.SLText("");
            lease.SetBinding(TextBlock.TextProperty,new Binding("Text"){Source=tool.directLease});
            commands.Children.Add(lease);
            foreach(int value in new[]{0,1}){
                var button=tool.SLButton("选中 DO 置 "+value,()=>{
                    if(tool.directDevice.SelectedIndex==0)tool.WriteDirectIoRow(output.SelectedItem as DirectIoRow,value);
                });
                button.SetBinding(Button.IsEnabledProperty,new Binding("IsEnabled"){Source=value==0?tool.directZero:tool.directOne});
                commands.Children.Add(button);
            }
            var stop=tool.SLButton("停止并锁定",()=>tool.directStop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            stop.SetBinding(Button.IsEnabledProperty,new Binding("IsEnabled"){Source=tool.directStop});
            commands.Children.Add(stop);
            plcView.Children.Add(commands);
            plcView.Children.Add(tool.SLText("DO · 实际读回",true));plcView.Children.Add(output);
            plcView.Children.Add(tool.SLText("DI · 实际读回",true));plcView.Children.Add(input);
            plcView.Children.Add(new Expander{Header="DI 连续变化记录",IsExpanded=true,
                Content=new ListBox{ItemsSource=tool.directChanges,MaxHeight=150}});
            panel.Children.Add(plcView);
            return panel;
        }
        sealed class AdapterOption {
            public StationSetupNetwork.Adapter Adapter;
            public string Label{get{return Adapter.name+" · "+Adapter.ip+"/"+Adapter.prefix;}}
        }
        StationSetupNetwork.Adapter Adapter(){
            var selected=adapters.SelectedItem as AdapterOption;
            if(selected==null)throw new InvalidOperationException("请选择已连接的 IPv4 网卡。");
            return selected.Adapter;
        }
        void RefreshAdapters(){
            if(polling)return;
            var previous=adapters.SelectedItem as AdapterOption;
            var options=StationSetupNetwork.GetAdapters().Select(x=>new AdapterOption{Adapter=x}).ToArray();
            string preferred=previous==null?lastAdapter:previous.Adapter.id;
            adapters.ItemsSource=options;
            adapters.SelectedItem=options.FirstOrDefault(x=>x.Adapter.id==preferred)??options.FirstOrDefault(x=>{
                uint target;
                try{target=NetworkAddress.Parse(plc.Text.Trim());}catch(FormatException){return false;}
                return NetworkAddress.InSubnet(NetworkAddress.Parse(x.Adapter.ip),target,x.Adapter.prefix);
            })??options.FirstOrDefault();
        }
        async void Run(Func<Task> action){
            if(busy)return;
            busy=true;
            UpdateNetworkAction();
            try{await action();}catch(Exception error){if(!closed)status.Text=error.GetBaseException().Message;}
            finally{busy=false;UpdateNetworkAction();}
        }
        void UpdateNetworkAction(){
            checkNetwork.IsEnabled=!busy&&adapters.SelectedItem!=null;
            checkNetwork.Content=busy?"处理中…":"检查并连接";
            scanTable.IsEnabled=!busy;
            adapters.IsEnabled=!busy;
        }
        void ConnectSelectedRow(){
            var row=SelectedDevice;
            if(!busy&&!closed&&!refreshingDiscoveryRow&&CanConnectSelection(row))
                Run(()=>ConnectSelected(row));
        }
        Dictionary<string,object> SelectedDevice{get{return scanTable.SelectedItem as Dictionary<string,object>;}}
        void PickAddress(TextBox field){
            string address=Json.Str(SelectedDevice,"ip");
            if(address.Length>0&&!polling&&field.Text!=address)ChangeDraft(()=>field.Text=address);
        }
        void Recommend(){
            Run(async ()=>{
                var adapter=Adapter();uint local=NetworkAddress.Parse(adapter.ip);
                var range=NetworkAddress.Range(local,adapter.prefix);
                var assigned=new HashSet<string>(devices.Select(x=>Json.Str(x,"ip")));
                assigned.Add(robot.Text.Trim());
                var candidate=await Task.Run(()=>Enumerable.Range(0,(int)(range[1]-range[0]+1))
                    .Select(i=>range[1]-(uint)i).Where(x=>x!=local&&!assigned.Contains(NetworkAddress.Format(x)))
                    .Take(12).FirstOrDefault(x=>!NetworkAddress.Echo(local,x).HasValue));
                if(closed)return;
                if(candidate==0)throw new InvalidOperationException("没有找到候选地址，请手填。");
                plc.Text=NetworkAddress.Format(candidate);
                status.Text="已填候选地址 "+plc.Text+"。请核对站内地址分配后再写入 PLC。";
            });
        }
        uint Target(StationSetupNetwork.Adapter adapter,string text){
            uint local=NetworkAddress.Parse(adapter.ip),target=NetworkAddress.Parse(text.Trim());
            if(local==target||!NetworkAddress.InSubnet(local,target,adapter.prefix))
                throw new InvalidOperationException("设备地址须与选中网卡在同一直连网段，且不同于本机地址。");
            return target;
        }
        async Task Probe(TextBox field){
            var adapter=Adapter();uint target=Target(adapter,field.Text);
            int? time=await Task.Run(()=>NetworkAddress.Echo(NetworkAddress.Parse(adapter.ip),target));
            if(!closed)status.Text=NetworkAddress.Format(target)+(time.HasValue?" · Ping "+time+" ms":" · Ping 无响应");
        }
        static int Number(TextBox control,int min,int max,string name){
            int value;
            if(!Int32.TryParse(control.Text,out value)||value<min||value>max)
                throw new InvalidOperationException(name+"须在 "+min+" 到 "+max+" 之间。");
            return value;
        }
        void CheckModbus(){
            tool.RequireApplicationAccess();
            if(!String.Equals(protocol.Text.Trim(),"Modbus TCP",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("本页支持 Modbus TCP 读点。AB PLC 可使用「AB PLC · IO 直连」。");
        }
        async Task Identify(){
            tool.RequireApplicationAccess();
            var adapter=Adapter();
            string enteredAddress=plc.Text.Trim(),selectedProtocol=protocol.Text.Trim();
            uint local=NetworkAddress.Parse(adapter.ip),target=Target(adapter,enteredAddress);
            string address=NetworkAddress.Format(target);
            if(selectedProtocol!="Modbus TCP"&&!IsEthernetIp(selectedProtocol))
                throw new InvalidOperationException("当前协议未接入身份读取，可核对并手动登记地址。");
            int tcpPort=Number(port,1,65535,"端口"),slave=Number(unit,0,255,"单元号");
            var selected=new List<Candidate>{new Candidate{Ip=address,Role="plc",Protocol=selectedProtocol}};
            status.Text="正在读取 "+address+" 的 PLC 身份…";
            var result=await Task.Run(()=>ReadCandidate(local,target,selected,address,tcpPort,slave,"",0,NetworkAddress.Echo));
            if(closed)return;
            if(!ReferenceEquals(adapter,Adapter())||plc.Text.Trim()!=enteredAddress||protocol.Text.Trim()!=selectedProtocol)
                throw new InvalidOperationException("读取期间设备配置已变化，请重新读取。");
            var row=DiscoveryRow(result);
            var previous=discovered.FirstOrDefault(item=>Json.Str(item,"ip")==address);
            if(previous==null)discovered.Add(row);
            else discovered[discovered.IndexOf(previous)]=row;
            scanTable.SelectedItem=row;
            scanTable.ScrollIntoView(row);
            status.Text=address+" · "+Json.Str(row,"identity")+" · "+result.Evidence;
        }
        void Register(string role,TextBox field){
            try{
                var address=NetworkAddress.Format(NetworkAddress.Parse(field.Text.Trim()));
                ChangeDraft(()=>{
                    var existing=devices.FirstOrDefault(item=>Json.Str(item,"ip")==address);
                    if(existing!=null)devices.Remove(existing);
                    var row=new Dictionary<string,object>{{"role",role},{"kind",KindLabel(role)},{"ip",address},
                        {"protocol",role=="plc"?protocol.Text:""}};
                    var found=discovered.FirstOrDefault(item=>Json.Str(item,"ip")==address&&Json.Str(item,"role")==role&&Json.Bool(item,"verified"));
                    if(found!=null)foreach(string key in new[]{"brand","model","serial"})row[key]=Json.Str(found,key);
                    devices.Add(row);
                });
            }catch(Exception error){status.Text=error.GetBaseException().Message;}
        }
        void StartReading(){
            try{
                CheckModbus();
                if(polling)return;
                if(readInputs.IsChecked!=true&&readCoils.IsChecked!=true)throw new InvalidOperationException("请至少选择一个读取地址区。");
                polling=true;connectionEpoch++;
                endpoints.IsEnabled=rangeBar.IsEnabled=adapters.IsEnabled=false;
                readIdentity="";
                inputs.Clear();outputs.Clear();history.Clear();
                sampleStatus.Text="正在读取 PLC…";
                timer.Start();ReadSample();
            }catch(Exception error){sampleStatus.Text=error.GetBaseException().Message;}
        }
        void StopReading(string message){
            string address=plc.Text.Trim();
            polling=false;connectionEpoch++;timer.Stop();
            endpoints.IsEnabled=rangeBar.IsEnabled=adapters.IsEnabled=true;
            foreach(var row in inputs.Concat(outputs))row.Unknown();
            sampleStatus.Text=message;
            var found=discovered.FirstOrDefault(item=>Json.Str(item,"ip")==address&&Json.Str(item,"role")=="plc");
            if(found!=null)SetDiscoveryState(found,message);
        }
        bool reading;
        async void ReadSample(){
            if(!polling||reading||closed)return;
            reading=true;
            var epoch=connectionEpoch;
            try{
                CheckModbus();var adapter=Adapter();uint local=NetworkAddress.Parse(adapter.ip),target=Target(adapter,plc.Text);
                int tcpPort=Number(port,1,65535,"端口"),slave=Number(unit,0,255,"单元号"),
                    offset=Number(start,0,65535,"起始地址"),length=Number(count,1,128,"数量");
                if(offset+length>65536)throw new InvalidOperationException("读取范围超过 Modbus 地址上限。");
                bool coils=readCoils.IsChecked==true, discrete=readInputs.IsChecked==true;
                var sample=await Task.Run(()=>{
                    int[] di=null, outputsRead=null;
                    string diError="",coilError="";
                    if(discrete)try{di=StationSetupNetwork.ReadBits(local,target,tcpPort,slave,false,offset,length);}
                    catch(Exception error){diError=error.GetBaseException().Message;}
                    if(coils)try{outputsRead=StationSetupNetwork.ReadBits(local,target,tcpPort,slave,true,offset,length);}
                    catch(Exception error){coilError=error.GetBaseException().Message;}
                    if(di==null&&outputsRead==null)throw new InvalidOperationException(
                        String.Join(" · ",new[]{diError,coilError}.Where(error=>error.Length>0).Distinct()));
                    return new{di,outputsRead,diError,coilError};
                });
                if(closed||epoch!=connectionEpoch)return;
                readIdentity=NetworkAddress.Format(target)+":"+tcpPort+"/"+slave;
                var now=DateTime.Now;
                if(sample.di!=null)UpdateRows(inputs,"DI",offset,sample.di,now);
                else foreach(var row in inputs)row.Unknown();
                if(sample.outputsRead!=null)UpdateRows(outputs,"DO",offset,sample.outputsRead,now);
                else foreach(var row in outputs)row.Unknown();
                RefreshInputFilter();
                sampleStatus.Text="已连接 · "+readIdentity+" · "+now.ToString("HH:mm:ss")+
                    (sample.diError.Length==0?"":" · 离散输入读取失败："+sample.diError)+
                    (sample.coilError.Length==0?"":" · 线圈读取失败："+sample.coilError);
            }catch(Exception error){
                if(!closed&&epoch==connectionEpoch)StopReading("读取已停止 · "+error.GetBaseException().Message);
            }finally{reading=false;}
        }
        void UpdateRows(ObservableCollection<DirectIoRow> rows,string prefix,int offset,int[] values,DateTime now){
            if(rows.Count==0)for(int i=0;i<values.Length;i++){
                var code=prefix+(offset+i);
                string name;pointNames.TryGetValue(readIdentity+"|"+code,out name);
                rows.Add(new DirectIoRow{Code=code,Port=offset+i,Name=name,Address=(prefix=="DI"?"离散输入 ":"线圈 ")+(offset+i)});
            }
            for(int i=0;i<values.Length;i++){
                var row=rows[i];
                if(row.Sample(values[i])&&prefix=="DI"){
                    history.Insert(0,now.ToString("HH:mm:ss.fff")+"  "+row.Code+"  "+row.LastChange);
                    if(history.Count>500)history.RemoveAt(500);
                }
            }
        }
        void ResetObservation(){
            foreach(var row in inputs.Concat(outputs))row.ResetChanges();
            history.Clear();RefreshInputFilter();
        }
        void RefreshInputFilter(){
            var view=CollectionViewSource.GetDefaultView(inputs);
            var editing=view as System.ComponentModel.IEditableCollectionView;
            if(editing==null||(!editing.IsEditingItem&&!editing.IsAddingNew))view.Refresh();
        }
        void OpenOverview(){tool.SetupJump("NavIo");tool.ShowIoOverview();Window.WindowState=WindowState.Minimized;}
        void OpenDirectIo(){
            tool.SetupJump("NavIo");
            if(!tool.directConnected&&!tool.directBusy){
                tool.directDevice.SelectedIndex=0;
                if(!String.IsNullOrWhiteSpace(plc.Text))tool.directHost.Text=plc.Text.Trim();
            }
            tool.I<TabControl>("Tabs").SelectedItem=tool.directIoTab;
            Window.WindowState=WindowState.Minimized;
        }
        void RecommendViz(){
            int index=0;string kind=(string)direction.SelectedItem;
            while(mappings.Any(item=>Json.Str(item,"direction")==kind&&Json.Str(item,"number")==index.ToString()))index++;
            vizNumber.Text=index.ToString();
            mappingStatus.Text="已推荐草稿空闲点号，请在 IO 总表核对 Viz 实际占用。";
        }
        void BindSignal(){
            try{
                string kind=(string)direction.SelectedItem;
                bool ab=mappingSource.SelectedIndex==1;
                if(ab&&(!tool.directConnected||!tool.directHealthy||tool.directDevice.SelectedIndex!=0))
                    throw new InvalidOperationException("AB PLC 的读回未就绪。");
                var grid=ab?(kind=="DI"?abInputGrid:abOutputGrid):(kind=="DI"?inputGrid:outputGrid);
                var row=grid.SelectedItem as DirectIoRow;
                if(row==null||!row.Value.HasValue)throw new InvalidOperationException("先在 PLC 信号页选中一条有读回值的 "+kind+"。");
                int number=Number(vizNumber,0,65535,"Viz 点号");
                if(mappings.Any(x=>Json.Str(x,"direction")==kind&&Json.Str(x,"number")==number.ToString()))
                    throw new InvalidOperationException(kind+" "+number+" 已在草稿中使用。");
                ChangeDraft(()=>mappings.Add(new Dictionary<string,object>{{"direction",kind},{"number",number},{"name",String.IsNullOrWhiteSpace(signalName.Text)?row.Name:signalName.Text.Trim()},
                    {"address",row.Address},{"device","PLC · "+(ab?tool.directHost.Text:readIdentity)},{"level",level.SelectedItem},{"read_value",row.Value.Value}}));
                mappingStatus.Text=row.Code+" 读回 "+row.Value+"，已选作 Viz "+kind+" "+number+"。待 Viz 侧核对。";
            }catch(Exception error){mappingStatus.Text=error.GetBaseException().Message;}
        }
        void SaveDraft(){
            try{
                if(readIdentity.Length>0)foreach(var row in inputs.Concat(outputs))pointNames[readIdentity+"|"+row.Code]=row.Name;
                var adapter=adapters.SelectedItem as AdapterOption;
                tool.StationWrite(DraftPath,new{adapter=adapter==null?"":adapter.Adapter.id,plc=plc.Text,robot=robot.Text,
                    protocol=protocol.Text,port=port.Text,unit=unit.Text,offset=start.Text,count=count.Text,
                    read_inputs=readInputs.IsChecked==true,read_coils=readCoils.IsChecked==true,
                    devices=devices.ToArray(),mappings=mappings.ToArray(),names=pointNames});
                status.Text="工站草稿已保存。";
            }catch(Exception error){status.Text=error.GetBaseException().Message;}
        }
        void LoadDraft(){
            string previous=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MECH-GZC-StationSetup","station-draft.json");
            string path=tool.cleanDelivery||File.Exists(DraftPath)?DraftPath:previous;
            if(!File.Exists(path))return;
            try{
                var draft=Json.Read(File.ReadAllText(path));
                lastAdapter=Json.Str(draft,"adapter");plc.Text=Json.Str(draft,"plc");robot.Text=Json.Str(draft,"robot");
                protocol.Text=Json.Str(draft,"protocol","Modbus TCP");port.Text=Json.Str(draft,"port","502");
                unit.Text=Json.Str(draft,"unit","1");start.Text=Json.Str(draft,"offset","0");count.Text=Json.Str(draft,"count","16");
                readInputs.IsChecked=Json.Bool(draft,"read_inputs",true);
                readCoils.IsChecked=Json.Bool(draft,"read_coils",true);
                foreach(var row in Json.Rows(Json.Value(draft,"devices"))){
                    row["kind"]=KindLabel(Json.Str(row,"role"));
                    devices.Add(row);
                }
                foreach(var row in Json.Rows(Json.Value(draft,"mappings")))mappings.Add(row);
                var names=Json.Value(draft,"names") as Dictionary<string,object>;
                if(names!=null)foreach(var name in names)pointNames[name.Key]=Convert.ToString(name.Value);
                adapters.SelectedItem=null;RefreshAdapters();
            }catch(Exception error){status.Text="无法读取工站草稿 · "+error.GetBaseException().Message;}
        }
    }
}
}
