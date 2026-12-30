using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace MechMindExportTool {
public partial class Tool {
    TextBlock stationIoCardStatus,stationIoMappingStatus;
    Button ioConnectionDetails,ioConfigButton,stationMainPlcConnect;
    TextBlock stationMainPlcStatus;
    StackPanel BuildStationMainPlc(){
        var body=new StackPanel();
        body.Children.Add(SLText("PLC 连接",true));
        stationMainPlcStatus=SLText("从 Mech-Center 读取 PLC，或使用本机保存的直连配置。");
        stationMainPlcStatus.TextWrapping=TextWrapping.Wrap;
        body.Children.Add(stationMainPlcStatus);
        var actions=new WrapPanel();
        stationMainPlcConnect=SLButton("连接方案 PLC",()=>I<Button>("Connect").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)),true);
        actions.Children.Add(SLButton("复用 PLC · 只读",()=>ShowCenterPlcPicker(true),true));
        actions.Children.Add(SLButton("PLC 直连 / 控制",ShowDirectPlcEntry));
        actions.Children.Add(SLButton("查看 IO 总表",OpenActivePlcControls));
        actions.Children.Add(stationMainPlcConnect);
        actions.Children.Add(SLButton("连接配置",OpenIoConfiguration));
        actions.Children.Add(SLButton("连接详情",ShowStationDiagnostics));
        actions.Children.Add(SLButton("统一运行记录",ShowRunJournal));
        body.Children.Add(actions);
        AddStationWaitPanel(body);
        RefreshStationIoCard();
        return body;
    }
    string stationIoRepairPath="";
    string ioReadOnlyReason="";
    string stationIoDeviceHint="";
    bool stationIoBusy;

    string StationIoRoot { get {return E<TextBox>("Solution").Text.Trim();} }

    void InitStationIoConfiguration(){
        var header=(Grid)I<Button>("Connect").Parent;
        var card=(StackPanel)header.Parent;
        stationIoCardStatus=SLText("");
        stationIoCardStatus.TextWrapping=TextWrapping.Wrap;
        ((Panel)I<TextBlock>("ConfigInfo").Parent).Children.Add(stationIoCardStatus);
        stationIoMappingStatus=SLText("");
        ((Panel)stationIoCardStatus.Parent).Children.Add(stationIoMappingStatus);
        ioConnectionDetails=SLButton("连接详情",ShowStationDiagnostics);
        ioConnectionDetails.Margin=new Thickness(0,0,8,0);
        header.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        Grid.SetColumn(ioConnectionDetails,header.ColumnDefinitions.Count-1);
        header.Children.Add(ioConnectionDetails);
        foreach(var button in header.Children.OfType<Button>()){
            button.Height=WorkspaceActionHeight;
            button.MinHeight=0;
            button.VerticalAlignment=VerticalAlignment.Center;
            button.VerticalContentAlignment=VerticalAlignment.Center;
            button.Padding=new Thickness(8,4,8,4);
            button.Margin=new Thickness(0,0,8,0);
            button.Width=120;
        }
        var enable=I<Border>("EnableCard");
        Detach(enable);
        enable.Margin=new Thickness(0,8,0,0);
        card.Children.Add(enable);
        I<TabControl>("Tabs").SelectionChanged+=(s,e)=>{
            if(e.OriginalSource!=s)return;
            if(I<TabControl>("Tabs").SelectedItem==directIoTab)UseStationDirectConfig();
            RefreshStationIoCard();
        };
        I<TextBox>("MappingPath").TextChanged+=(s,e)=>RefreshStationIoCard();
        E<TextBox>("Solution").TextChanged+=(s,e)=>{
            LoadStationIoPaths(true);
            UseStationDirectConfig();
            RefreshStationIoCard();
        };
        LoadStationIoPaths(false);
        RefreshStationIoCard();
    }

    bool StationIoNeedsConfiguration(){
        string selected=I<TextBox>("ConfigPath").Text.Trim();
        return selected.Length==0||String.Equals(selected,stationIoRepairPath,StringComparison.OrdinalIgnoreCase);
    }

    void RefreshStationIoCard(){
        if(stationIoCardStatus==null)return;
        var main=I<TabControl>("Tabs").SelectedItem!=directIoTab&&I<TabControl>("Tabs").SelectedItem!=ioBoardTab;
        I<Border>("EnableCard").Visibility=connected&&main?Visibility.Visible:Visibility.Collapsed;
        var connect=I<Button>("Connect");
        bool hasRoot=StationIoRoot.Length>0;
        bool needsConfiguration=StationIoNeedsConfiguration();
        if(ioConfigButton!=null)ioConfigButton.Visibility=main&&hasRoot&&!needsConfiguration?Visibility.Visible:Visibility.Collapsed;
        connect.Content=connectionIoPending?"正在连接 IO…":!needsConfiguration?"连接方案 PLC":
            hasRoot?"配置并连接":"选择方案";
        string mapping=I<TextBox>("MappingPath").Text;
        var mappingText=!hasRoot?"":mapping.Length==0?"映射 · 待连接或核对":"映射 · "+Path.GetFileName(mapping);
        if(stationIoMappingStatus.Text!=mappingText)stationIoMappingStatus.Text=mappingText;
        connect.Visibility=!connected&&main?Visibility.Visible:Visibility.Collapsed;
        connect.IsEnabled=!connectionIoPending&&!directBusy&&!directConnected&&pendingIoConfiguration==null;
        I<Button>("Disconnect").Visibility=connected&&main?Visibility.Visible:Visibility.Collapsed;
        ioConnectionDetails.Visibility=main&&(hasRoot||ioReadOnly||connectionIoError.Length>0||connected&&!ioHealthy)
            ?Visibility.Visible:Visibility.Collapsed;
        if(stationMainPlcStatus!=null){
            stationMainPlcConnect.Content=connect.Content;
            stationMainPlcConnect.Visibility=hasRoot?Visibility.Visible:Visibility.Collapsed;
            stationMainPlcConnect.IsEnabled=connect.IsEnabled&&!connected&&!BoardHasDevice;
            string live=connectionIoPending?"正在核对":
                connected?(ioHealthy?(ioReadOnly?"已连接 · 只读":"已连接"):"读回已失效"):
                connectionIoError.Length>0?connectionIoError:"未连接";
            string summary=(hasRoot?stationIoCardStatus.Text:"Mech-Center / 已保存的 PLC 配置")+" · "+live;
            if(connected&&ioHealthy){
                var source=I<TextBlock>("Connection").Text;
                if(source.Length>0)summary=source+(ioReadOnly?" · 只读":"");
            }
            if(directConnected)summary="PLC / 设备直连已有会话，可进入 IO 页查看。";
            if(stationMainPlcStatus.Text!=summary)stationMainPlcStatus.Text=summary;
        }
        if(!ioSwitching&&ioSourceChoice!=null)RefreshIoSelectorLock();
        // Leave the configured scheme and address visible even when live readback drops.
    }

    void LoadStationIoPaths(bool switching){
        var config=I<TextBox>("ConfigPath");
        var mapping=I<TextBox>("MappingPath");
        string root=StationIoRoot;
        if(!switching){
            config.Text="";
            mapping.Text="";
        }
        if(switching){
            stationIoDeviceHint="";
            config.Text="";
            mapping.Text="";
            I<TextBox>("IoHubAddress").Text="";
            I<TextBlock>("ConfigInfo").Text="";
            ReadSignalMapping(new Dictionary<string,object>());
        }
        var title=I<TextBlock>("ConfigInfo");
        title.Text=root.Length==0?"未选择方案":"当前方案 · "+Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar));
        title.ToolTip=root;
        stationIoCardStatus.Text=root.Length==0?"选择方案后自动读取 IO 配置和点位映射。":"";
        stationIoRepairPath="";
        stationIoMappingStatus.ToolTip=null;
        if(root.Length==0)return;
        string path="",directory="";
        try {
            path=Path.Combine(root,"io","plc_io_config.json");
            directory=Path.Combine(root,"io","io_map");
            string legacy=Path.Combine(directory,"plc_io_config.json");
            if(!File.Exists(path)&&File.Exists(legacy))path=legacy;
            if(!File.Exists(path)){
                stationIoCardStatus.Text=Directory.Exists(root)?"缺少 PLC 配置 · 可直接新建":"工作站方案目录无法访问";
            }else{
                config.Text=path;
                var raw=Json.Read(File.ReadAllText(path));
                string type=Json.Str(raw,"plc_type").ToLowerInvariant();
                var details=Json.Value(raw,type) as Dictionary<string,object>;
                string ip=Json.Str(details,"ip");
                bool valid=ip.Length>0&&(type=="ab"?
                    new[]{"di_tag","do_tag","heartbeat_tag"}.All(key=>Json.Str(details,key).Trim().Length>0):
                    type=="siemens"&&new[]{"rack","slot","db_number","di_start_byte","di_length","do_start_byte","do_length",
                        "heartbeat_byte","heartbeat_bit"}.All(key=>details.ContainsKey(key)));
                stationIoCardStatus.Text=valid?"Viz 方案 PLC · "+(type=="ab"?"Allen-Bradley":"Siemens")+" · "+ip:"PLC 配置字段缺失 · 请打开修复";
                stationIoCardStatus.ToolTip=path;
                if(!valid)stationIoRepairPath=path;
            }
        }catch(Exception error){
            stationIoRepairPath=path;
            stationIoCardStatus.Text="PLC 配置待修复 · "+error.GetBaseException().Message;
        }
        try{
            if(!Directory.Exists(directory))return;
            var paths=Directory.GetFiles(directory,"*.json").Where(candidate=>
                !Path.GetFileName(candidate).Equals("plc_io_config.json",StringComparison.OrdinalIgnoreCase)&&
                IsStationIoMap(candidate)).ToArray();
            if(paths.Length==1)mapping.Text=paths[0];
        }catch(Exception error){
            stationIoMappingStatus.ToolTip=error.GetBaseException().Message;
        }
    }

    static bool IsStationIoMap(string path){
        try{
            string mode=Json.Str(Json.Read(File.ReadAllText(path)),"mode");
            return mode=="append"||mode=="custom"||mode=="passthrough";
        }catch(IOException){return false;}
        catch(ArgumentException){return false;}
        catch(InvalidOperationException){return false;}
    }

    void ConnectStationPlc(string path,bool reuse){
        if(connected||connectionIoPending||BoardHasDevice||directConnected||directBusy||pendingIoConfiguration!=null)
            throw new InvalidOperationException("请先结束或断开当前 IO 会话。");
        string root=StationIoRoot;
        if(root.Length==0||StationIoNeedsConfiguration()||!File.Exists(path))
            throw new InvalidOperationException("请先核对当前方案的 PLC 配置。");
        EnsureIo();
        ConnectionIoBegin();
        Send(ConfigCommand("connect",path,reuse?root:null));
        SaveLocalIoConfiguration();
        Message(reuse?"正在核对并复用当前方案 PLC 服务…":"正在使用已保存的 PLC 参数连接…");
    }

    async Task<Dictionary<string,object>> StationIoRequest(string root,string action,object config=null,object rows=null,string revision=null){
        if(!String.Equals(root,StationIoRoot,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("方案已切换，请重新打开连接配置。");
        string request=Path.Combine(cacheFolder,"station_requests",Guid.NewGuid().ToString("N")+".json");
        StationWrite(request,new{root=root,action=action,suite=Suite,config=config,rows=rows,revision=revision,
            hub_address=I<TextBox>("IoHubAddress").Text});
        try{
            return await SceneProcess(ExportPython(),"-I -X utf8 -B "+
                Quote(Path.Combine(home,"程序","station_io_config.py"))+" "+Quote(request));
        }finally{File.Delete(request);}
    }

    sealed class StationIoBinding {
        public string Kind {get;set;}
        public string Physical {get;set;}
        public string Virtual {get;set;}
    }

    void ShowStationIoConfiguration(string foundIp=""){
        RequireApplicationAccess();
        StationEnsureSuite();
        string root=StationIoRoot;
        if(root.Length==0||!File.Exists(Path.Combine(root,".msoln"))){
            ShowSetupWorkspace();
            stationSummary.Text="请先选择工作站方案，再生成 PLC 配置。";
            return;
        }

        var body=new StackPanel();
        var status=SLText("正在读取当前方案…");
        status.TextWrapping=TextWrapping.Wrap;
        body.Children.Add(status);
        var fields=new StackPanel();
        body.Children.Add(fields);
        var type=new ComboBox{ItemsSource=new[]{"Allen-Bradley · EtherNet/IP","Siemens · S7"},SelectedIndex=0};
        fields.Children.Add(type);
        var ip=SLField(fields,"PLC IP",foundIp.Length>0?foundIp:stationIoDeviceHint);
        var ab=new StackPanel();
        fields.Children.Add(ab);
        var abFields=new Dictionary<string,TextBox>{
            {"di_tag",SLField(ab,"DI 标签","")},
            {"do_tag",SLField(ab,"DO 标签","")},
            {"heartbeat_tag",SLField(ab,"心跳标签","")}
        };
        var s7=new StackPanel();
        fields.Children.Add(s7);
        var s7Fields=new Dictionary<string,TextBox>();
        foreach(var field in new[]{new[]{"rack","机架"},new[]{"slot","槽号"},new[]{"db_number","数据块 DB"},
            new[]{"di_start_byte","DI 起始字节"},new[]{"di_length","DI 位数"},new[]{"do_start_byte","DO 起始字节"},
            new[]{"do_length","DO 位数"},new[]{"heartbeat_byte","心跳字节"},new[]{"heartbeat_bit","心跳位"}})
            s7Fields.Add(field[0],SLField(s7,field[1],""));
        var advanced=new StackPanel();
        fields.Children.Add(new Expander{Header="高级设置",Content=advanced});
        var heartbeat=SLField(advanced,"心跳间隔（秒）","0");
        var hub=SLField(advanced,"Viz 工作站服务地址",I<TextBox>("IoHubAddress").Text);
        Action toggle=()=>{
            ab.Visibility=type.SelectedIndex==0?Visibility.Visible:Visibility.Collapsed;
            s7.Visibility=type.SelectedIndex==1?Visibility.Visible:Visibility.Collapsed;
        };
        type.SelectionChanged+=(s,e)=>toggle();
        toggle();

        var controls=new WrapPanel{Margin=new Thickness(0,8,0,8)};
        body.Children.Add(controls);
        var bindings=new System.Collections.ObjectModel.ObservableCollection<StationIoBinding>();
        var editor=new StackPanel();
        var mapPanel=new Expander{Header="Viz 点位映射",Content=editor};
        body.Children.Add(mapPanel);
        var points=SLText("");
        points.TextWrapping=TextWrapping.Wrap;
        editor.Children.Add(points);
        var reference=new ComboBox{DisplayMemberPath="Label",Margin=new Thickness(0,4,0,4)};
        editor.Children.Add(reference);
        var grid=new DataGrid{ItemsSource=bindings,AutoGenerateColumns=false,MinHeight=85,MaxHeight=230,
            CanUserAddRows=false,CanUserDeleteRows=true};
        StationSetupAppearance.Table(grid,null);
        grid.Columns.Add(new DataGridComboBoxColumn{Header="方向",ItemsSource=new[]{"DI","DO"},
            SelectedItemBinding=new System.Windows.Data.Binding("Kind")});
        grid.Columns.Add(new DataGridTextColumn{Header="PLC 位号",Binding=new System.Windows.Data.Binding("Physical")});
        grid.Columns.Add(new DataGridTextColumn{Header="Viz 点号",Binding=new System.Windows.Data.Binding("Virtual")});
        editor.Children.Add(grid);
        var mapActions=new WrapPanel();
        editor.Children.Add(mapActions);
        mapActions.Children.Add(SLButton("添加绑定",()=>{
            var point=reference.SelectedItem as StationIoVizPoint;
            bindings.Add(new StationIoBinding{Kind=point==null?"DI":point.Kind,Virtual=point==null?"":point.Port});
        }));

        var raw=new Dictionary<string,object>();
        string revision=null;
        Action<Dictionary<string,object>> fill=data=>{
            string kind=Json.Str(data,"plc_type");
            type.SelectedIndex=kind=="siemens"?1:0;
            var section=Json.Value(data,kind) as Dictionary<string,object>;
            foreach(var item in (kind=="siemens"?s7Fields:abFields))item.Value.Text=StationIoField(section,item.Key);
            if(ip.Text.Length==0)ip.Text=StationIoField(section,"ip");
            string savedInterval=StationIoField(section,"heartbeat_interval");
            heartbeat.Text=savedInterval.Length>0?savedInterval:"0";
        };
        Func<Dictionary<string,object>> draft=()=>{
            string key=type.SelectedIndex==0?"ab":"siemens";
            var data=Json.Read(Json.Write(raw));
            var section=Json.Value(data,key) as Dictionary<string,object>??new Dictionary<string,object>();
            section["ip"]=ip.Text.Trim();
            section["heartbeat_interval"]=heartbeat.Text.Trim();
            foreach(var item in (key=="ab"?abFields:s7Fields))section[item.Key]=item.Value.Text.Trim();
            data["plc_type"]=key;
            data[key]=section;
            return data;
        };
        Window dialog=null;
        dialog=SceneDialog("连接配置",body);
        dialog.Width=690;
        StationSetupAppearance.Apply(dialog);
        var actions=new[]{controls,mapActions};
        Func<Func<Task>,Task> perform=async work=>{
            if(stationIoBusy)return;
            stationIoBusy=true;fields.IsEnabled=false;grid.IsEnabled=false;
            foreach(var panel in actions)panel.IsEnabled=false;
            try{await work();}
            catch(Exception error){status.Text=error.GetBaseException().Message;}
            finally{stationIoBusy=false;fields.IsEnabled=true;grid.IsEnabled=true;
                foreach(var panel in actions)panel.IsEnabled=true;}
        };
        Action saveHub=()=>I<TextBox>("IoHubAddress").Text=hub.Text.Trim();
        Func<Task> save=async ()=>{
            if(directConnected&&directIdentityOnly&&!directBusy){
                DirectSend(new{action="disconnect"});
                if(!await StationWait(()=>!directConnected,4))
                    throw new InvalidOperationException("设备识别会话未释放，请在 IO 直连中断开后重试。");
            }
            if(connected||connectionIoPending||directConnected||directBusy)
                throw new InvalidOperationException("请先断开本软件的 IO 会话，再修改方案连接配置。");
            saveHub();
            var result=await StationIoRequest(root,"save",draft(),null,revision);
            revision=Json.Str(result,"revision");
            LoadStationIoPaths(false);
            status.Text=Json.Str(result,"message");
        };
        controls.Children.Add(SLButton("保存配置",async()=>await perform(save),true));
        controls.Children.Add(SLButton("核对方案 PLC",async()=>await perform(async()=>{
            saveHub();
            var result=await StationIoRequest(root,"status_native");
            status.Text=Json.Str(result,"message");
        })));
        controls.Children.Add(SLButton("启动方案 PLC 服务",async()=>await perform(async()=>{
            if(connected||connectionIoPending||BoardHasDevice||directConnected||directBusy)
                throw new InvalidOperationException("请先结束或断开当前 IO 会话。");
            if(MessageBox.Show(dialog,"将按当前 Viz 方案已保存的参数启动 Mech-Center PLC 服务。服务可能建立实际连接并执行已配置的心跳。","启动方案 PLC 服务",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
            saveHub();
            var result=await StationIoRequest(root,"start_native");
            status.Text=Json.Str(result,"message")+"。可返回主控点击「连接方案 PLC」。";
        })));
        controls.Children.Add(SLButton("按保存参数连接",async()=>await perform(async()=>{
            if(MessageBox.Show(dialog,"将使用当前已保存的 PLC 参数，现场服务不可复用时会建立直连并沿用原配置心跳。","按保存参数连接",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
            saveHub();
            ConnectStationPlc(I<TextBox>("ConfigPath").Text,false);
            await StationWait(()=>connected&&ioHealthy||connectionIoError.Length>0,18);
            status.Text=connected&&ioHealthy?"PLC 已读回":"PLC 未读回 · "+I<TextBlock>("Message").Text;
        })));
        controls.Children.Add(SLButton("测试连接",async()=>await perform(async()=>{
            var result=await StationIoRequest(root,"test",draft());
            status.Text=Json.Str(result,"message");
        })));
        controls.Children.Add(SLButton("读取在线配置",async()=>await perform(async()=>{
            saveHub();
            var result=await StationIoRequest(root,"read_online",new{ip=ip.Text.Trim()});
            var online=Json.Value(result,"config") as Dictionary<string,object>;
            raw["service_name"]=Json.Str(online,"service_name");
            fill(online);
            status.Text=Json.Str(result,"message");
        })));
        controls.Children.Add(SLButton("保存并连接",async()=>await perform(async()=>{
            await save();
            I<Button>("Connect").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await StationWait(()=>connected&&ioHealthy||connectionIoError.Length>0,18);
            status.Text=connected&&ioHealthy?"PLC 已读回":"PLC 未读回 · "+I<TextBlock>("Message").Text;
        })));
        mapActions.Children.Add(SLButton("应用并核对 Viz",async()=>await perform(async()=>{
            saveHub();
            if(directConnected||connectionIoPending||directBusy||manualArmed||manualWritePending||
                controlBusy||running||sequenceRequestPending)
                throw new InvalidOperationException("请先结束操作并断开 GZC 的 IO 会话，再应用 Viz 映射。");
            if(connected){
                Send(new{action="disconnect"});
                if(!await StationWait(()=>!connected,5))
                    throw new InvalidOperationException("当前 PLC 会话未释放。");
            }
            grid.CommitEdit(DataGridEditingUnit.Cell,true);
            grid.CommitEdit(DataGridEditingUnit.Row,true);
            var rows=bindings.Select(row=>new{kind=row.Kind,physical=row.Physical, @virtual=row.Virtual}).ToArray();
            var result=await StationIoRequest(root,"bind",null,rows);
            I<TextBox>("MappingPath").Text=Json.Str(result,"mapping");
            status.Text=Json.Str(result,"message");
            bindings.Clear();
        }),true));
        dialog.Closing+=(s,e)=>{if(stationIoBusy)e.Cancel=true;};
        dialog.Loaded+=async(s,e)=>await perform(async()=>{
            var result=await StationIoRequest(root,"inspect");
            revision=Json.Str(result,"revision");
            raw=Json.Value(result,"config") as Dictionary<string,object>??new Dictionary<string,object>();
            fill(raw);
            string issue=Json.Str(result,"problem");
            status.Text=Json.Str(result,"state")+(issue.Length>0?" · "+issue:"");
            reference.ItemsSource=Json.Rows(Json.Value(result,"points")).Select(row=>new StationIoVizPoint{
                Kind=Json.Str(row,"kind"),Port=((int)Json.Num(row,"port")).ToString(),Name=Json.Str(row,"name")}).ToList();
            points.Text=reference.Items.Count>0?"选择工程中的点号，或直接在下方填写。":"填写要绑定的 Viz 点号。";
        });
        dialog.ShowDialog();
    }

    static string StationIoField(Dictionary<string,object> row,string key){
        return Convert.ToString(Json.Value(row,key),System.Globalization.CultureInfo.InvariantCulture)??"";
    }

    sealed class StationIoVizPoint {
        public string Kind,Port,Name;
        public string Label {get{return Kind+Port+(Name.Length>0?" · "+Name:"");}}
    }
}
}
