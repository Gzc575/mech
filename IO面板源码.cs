using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace MechMindExportTool {
public class IoChannel : INotifyPropertyChanged {
    public event PropertyChangedEventHandler PropertyChanged;
    public string Kind{get;private set;}public int Port{get;private set;}public int PlcPort{get;private set;}
    string address;
    public string Address{get{return address??(PlcPort<0?"无可用 PLC 映射":Kind+Port+" → PLC "+Kind+PlcPort);}}
    string autoName="",customName="",sharedName="";
    public string SharedName{get{return sharedName;}set{if(sharedName==value)return;sharedName=value;Changed("SharedName","ActionName","Hint");}}
    public string ActionName{get{return sharedName.Length>0?sharedName:customName.Length>0?customName:autoName;}}
    public string CustomName{get{return customName;}set{value=(value??"").Trim();if(customName==value)return;customName=value;var h=PropertyChanged;if(h!=null){h(this,new PropertyChangedEventArgs("CustomName"));h(this,new PropertyChangedEventArgs("ActionName"));h(this,new PropertyChangedEventArgs("Hint"));}}}
    public System.Windows.Input.ICommand RenameCommand{get;set;}
    public ContextMenu RenameMenu{get;set;}
    public string DefaultName{get{return autoName;}}
    public string FeedbackText{get;private set;}
    public void Feedback(string name,string text){if(name==autoName&&text==FeedbackText)return;autoName=name;FeedbackText=text;var h=PropertyChanged;if(h!=null){h(this,new PropertyChangedEventArgs("ActionName"));h(this,new PropertyChangedEventArgs("DefaultName"));h(this,new PropertyChangedEventArgs("FeedbackText"));h(this,new PropertyChangedEventArgs("Hint"));}}
    public string CommandText{get;private set;}public void Command(string text){if(CommandText==text)return;CommandText=text;var h=PropertyChanged;if(h!=null)h(this,new PropertyChangedEventArgs("CommandText"));}
    public int? Value{get;private set;}public bool Selected{get;private set;}public bool Writable{get;private set;}
    public DateTime? ChangedAt{get;private set;}public int ObservedChanges{get;private set;}
    public bool RoundChanged{get;private set;}public string RoundChange{get;private set;}
    public bool Favorite{get;private set;}public string FavoriteMark{get{return Favorite?"★":"";}}
    bool waitSelected;int waitTarget;
    public bool WaitSelected{get{return waitSelected;}set{value=value&&Kind=="DI"&&Value.HasValue;if(waitSelected==value)return;waitSelected=value;if(value)waitTarget=Value.Value;Changed("WaitSelected","WaitCaption");}}
    public int WaitTarget{get{return waitTarget;}}
    public string WaitCaption{get{return WaitSelected?"等待 "+waitTarget:"选作等待";}}
    void Changed(params string[] properties){var h=PropertyChanged;if(h!=null)foreach(var p in properties)h(this,new PropertyChangedEventArgs(p));}
    public void Pin(bool value){if(Favorite==value)return;Favorite=value;Changed("Favorite","FavoriteMark");}
    public void Round(bool changed,string text){if(RoundChanged==changed&&RoundChange==text)return;RoundChanged=changed;RoundChange=text;Changed("RoundChanged","RoundChange","Surface","Outline");}
    static Brush Color(string s){var b=(SolidColorBrush)new BrushConverter().ConvertFromString(s);b.Freeze();return b;}
    static readonly Brush paper=Color("#F8FAFE"),blue=Color("#2B6DE3"),green=Color("#E6F7F0"),ink=Color("#345174"),white=Brushes.White,
        greenInk=Color("#137E5D"),edge=Color("#E0E8F4"),selected=Color("#E5A141"),off=Color("#A7B7CE"),greenDot=Color("#1CA477");
    public IoChannel(string kind,int port):this(kind,port,port){}
    public IoChannel(string kind,int port,int plcPort){Kind=kind;Port=port;PlcPort=plcPort;}
    public IoChannel(string kind,int port,int plcPort,string target):this(kind,port,plcPort){address=target;}
    public string Code{get{return Kind+" "+Port.ToString("D2");}}
    public string ValueText{get{return Value.HasValue?Value.Value.ToString():"—";}}
    public string UnknownReason{get;private set;}
    public string Caption{get{return PlcPort<0?(Address.Contains("机器人")?"机器人通道未连接":"通道未接通"):!Value.HasValue?(String.IsNullOrEmpty(UnknownReason)?"暂无读回":UnknownReason):Kind=="DI"?"只读 · 查看":Writable?"点击置 "+(1-Value.Value):"锁定 · 查看";}}
    public string Hint{get{return Code+(ActionName.Length>0?" · "+ActionName:"")+"\n"+Address+"\n"+Caption;}}
    public string SelectionMark{get{return Selected?"●":"";}}
    static readonly Brush changedPaper=Color("#FFF3D9");
    public Brush Surface{get{return GzcTheme.Map("Background",Kind=="DI"&&RoundChanged?changedPaper:Value==1?(Kind=="DO"?blue:green):paper);}}
    public Brush Ink{get{return GzcTheme.Map("Foreground",Value==1?(Kind=="DO"?white:greenInk):ink);}}
    public Brush Outline{get{return GzcTheme.Map("Border",Selected||RoundChanged?selected:Value==1&&Kind=="DO"?blue:edge);}}
    public Brush Dot{get{return GzcTheme.Map("Foreground",Value==1?(Kind=="DO"?white:greenDot):off);}}
    public void ThemeChanged(){Notify();}
    void Notify(){var h=PropertyChanged;if(h==null)return;foreach(string p in new[]{"ValueText","Caption","Hint","Writable","SelectionMark","Surface","Ink","Outline","Dot"})h(this,new PropertyChangedEventArgs(p));}
    public bool Sample(int value){bool changed=Value.HasValue&&Value.Value!=value;if(changed){ChangedAt=DateTime.Now;ObservedChanges++;}if(Value!=value){Value=value;Notify();}return changed;}
    public void Unknown(){Unknown("暂无读回");}
    public void Unknown(string reason){bool changed=Value.HasValue||UnknownReason!=reason;Value=null;UnknownReason=reason;if(changed)Notify();}
    public void Select(bool value){if(Selected!=value){Selected=value;Notify();}}
    public void CanWrite(bool value){value=value&&PlcPort>=0;if(Writable!=value){Writable=value;Notify();}}
}

public partial class Tool {
    ObservableCollection<IoChannel> doChannels=new ObservableCollection<IoChannel>(),diChannels=new ObservableCollection<IoChannel>();
    ObservableCollection<string> signalHistory=new ObservableCollection<string>();
    IoChannel selectedChannel;
    DispatcherTimer manualTimer;Stopwatch manualClock=Stopwatch.StartNew(),sampleClock=new Stopwatch();
    bool ioHealthy,ioReadOnly,manualArmed,manualSync,manualEnablePending,manualWritePending;
    IoChannel lastManualChannel;string lastManualRequestId="";int lastManualTarget;bool lastManualConfirmed;
    double manualDeadline,pendingSince;string diTag="Mmind_DI",doTag="Mmind_DO";

    void InitManualPanel(){
        LoadSignalNames();
        InitSignalRanges();I<ListBox>("SignalHistory").ItemsSource=signalHistory;
        InitIoTeaching();
        InitSignalNames();
        InitMappingProbe();
        InitIoExperience();InitIoWriteDiagnostics();
        RoutedEventHandler select=(s,e)=>{var channel=IoClickChannel(e,s as DependencyObject);if(channel==null){IoAudit("ui_click_unresolved","未识别信号卡片",new{source=e.Source==null?"":e.Source.GetType().Name,original=e.OriginalSource==null?"":e.OriginalSource.GetType().Name});return;}e.Handled=true;try{SelectSignal(channel);if(channel.Kind=="DO")ToggleChannel(channel);}catch(Exception ex){manualWritePending=false;manualEnablePending=false;SetManualLease(false,0);ReportManual(channel,"未完成："+ex.Message);}};
        I<ItemsControl>("DoCards").AddHandler(Button.ClickEvent,select);I<ItemsControl>("DiCards").AddHandler(Button.ClickEvent,select);
        I<ToggleButton>("ManualEnable").Checked+=(s,e)=>RequestManualEnable(true);
        I<ToggleButton>("ManualEnable").Unchecked+=(s,e)=>RequestManualEnable(false);
        I<TabControl>("Tabs").SelectionChanged+=(s,e)=>{if(e.Source==I<TabControl>("Tabs"))ShowFlowButtons();};
        manualTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};manualTimer.Tick+=(s,e)=>ManualTick();manualTimer.Start();ManualAvailability();
        window.Closed+=(s,e)=>manualTimer.Stop();ShowFlowButtons();
    }
    void ShowFlowButtons(){I<Button>("Run").Visibility=Visibility.Collapsed;I<Button>("Stop").Visibility=Visibility.Visible;}
    void SyncManualCheck(bool value){manualSync=true;I<ToggleButton>("ManualEnable").IsChecked=value;manualSync=false;}
    void RequestManualEnable(bool enable){
        if(manualSync)return;
        try{
            if(enable&&ioReadOnly)throw new Exception("当前为 PLC 只读观察。");
            if(enable&&(!connected||!ioHealthy||running))throw new Exception("请先连接 IO 并取得有效数据；流程执行时不能手动使能。");
            manualEnablePending=true;pendingSince=manualClock.Elapsed.TotalSeconds;
            if(!enable)SetManualLease(false,0);else SyncManualCheck(false);
            if(enable){manualIdleSeconds=ReadManualIdle();SaveIoExperience();}IoAudit("enable_request",enable?"申请开启手动使能":"申请锁定手动控制",new{enabled=enable,idle_seconds=manualIdleSeconds});
            Send(new{action="manual_enable",enabled=enable,idle_seconds=manualIdleSeconds});
            I<TextBlock>("ManualStatus").Text=enable?"正在申请手动使能…":"正在锁定手动控制…";ManualAvailability();
        }catch(Exception ex){manualEnablePending=false;SetManualLease(false,0);Message(ex.Message);}
    }
    void SetManualLease(bool enabled,double remaining){
        manualArmed=enabled&&remaining>0&&connected&&ioHealthy;
        manualDeadline=manualClock.Elapsed.TotalSeconds+(manualArmed?remaining:0);
        SyncManualCheck(manualArmed);ManualAvailability();
    }
    void ManualAvailability(){
        if(manualTimer==null)return;
        bool usable=connected&&ioHealthy&&!ioReadOnly&&!running&&!manualWritePending&&!closing&&!probeBusy&&!probeCommandPending;
        I<ToggleButton>("ManualEnable").IsEnabled=usable&&!manualEnablePending;
        I<TextBox>("ManualIdleSeconds").IsEnabled=!manualArmed&&!manualEnablePending;
        I<ProgressBar>("ManualProgress").Maximum=manualIdleSeconds;
        bool write=usable&&manualArmed&&!manualEnablePending;
        foreach(var ch in doChannels.Concat(homeDo).Distinct())ch.CanWrite(write&&ch.Value.HasValue);
        I<Button>("Run").IsEnabled=connected&&ioHealthy&&manualArmed&&!running&&!manualWritePending&&!probeBusy&&!probeCommandPending&&!sequenceRequestPending;
        UpdateProbeButtons();
        if(!manualEnablePending)I<TextBlock>("ManualStatus").Text=connected&&ioReadOnly?
            (ioReadOnlyReason.Length==0?"PLC 有读回 · 当前连接为只读":ioReadOnlyReason):
            connected&&!ioHealthy?"尚无有效 IO 读回 · 等待恢复":
            running?"执行中 · 空闲计时暂停":manualWritePending?"正在写入，等待设备读回…":
            probeBusy||probeCommandPending?"正在核对点位":manualArmed?"手动使能已开启":"手动操作已锁定";
        RefreshStationIoCard();
        I<Border>("EnableCard").Background=GzcTheme.Map("Background",manualArmed?armedCardBrush:lockedCardBrush);
        if(selectedChannel!=null)UpdateSignalDetail();
        UpdateExperienceAvailability();RefreshActionHierarchy();
    }
    static readonly Brush armedCardBrush=new SolidColorBrush(Color.FromRgb(230,238,255)),lockedCardBrush=new SolidColorBrush(Color.FromRgb(234,240,250));
    void ManualTick(){
        ProbeTick();CaptureTick();IoLinkTick();
        var now=manualClock.Elapsed.TotalSeconds;
        if((manualEnablePending||manualWritePending)&&now-pendingSince>4){
            manualWritePending=false;manualEnablePending=false;SetManualLease(false,0);
            if(lastManualChannel!=null)ReportManual(lastManualChannel,"通信响应超时；输出结果未确认，没有重发。");
            try{Send(new{action="manual_enable",enabled=false});}catch{}
            Message("手动操作响应超时，已锁定；没有重发 DO，请查看实际读回。");
        }
        if(manualArmed&&!running&&!sequenceRequestPending&&now>=manualDeadline){SetManualLease(false,0);try{Send(new{action="manual_enable",enabled=false});}catch{}Message(manualIdleSeconds+" 秒无手动操作，已自动锁定；DO 保持原值。");}
        if(sequenceRequestPending&&now-sequencePendingSince>10){sequenceRequestPending=false;SetManualLease(false,0);try{Send(new{action="stop"});}catch{}Message("执行请求未获确认，已请求停止并锁定；没有重发。");}
        if(ioHealthy&&sampleClock.IsRunning&&sampleClock.ElapsedMilliseconds>1500){
            MarkIoUnknown("实时数据未刷新");try{Send(new{action="manual_enable",enabled=false});}catch{}
        }
        double remaining=manualArmed?Math.Max(0,manualDeadline-now):0;
        I<TextBlock>("ManualCountdown").Text=running?"执行中，计时暂停":manualArmed?remaining.ToString("0.0")+" s":"—";I<ProgressBar>("ManualProgress").Value=running?manualIdleSeconds:remaining;
    }
    bool ToggleChannel(IoChannel channel){
        if(probeBusy||probeCommandPending){ReportManual(channel,"未发送：多点映射核对仍在进行，请先结束。");return false;}
        if(channel.PlcPort<0){ReportManual(channel,channel.Address.Contains("机器人")?"未发送：机器人通道未连接，请连接当前工作站的统一 IO 服务；不会改写 PLC 同号点位。":"未发送：工作站服务未提供此编号。");return false;}
        if(!connected||!ioHealthy||!channel.Value.HasValue){ReportManual(channel,"未发送："+IoPortUnknownReason(panelSnapshot,true,channel.Port));return false;}
        if(!manualArmed||manualClock.Elapsed.TotalSeconds>=manualDeadline){ReportManual(channel,"未发送：请先开启手动使能（"+manualIdleSeconds+" 秒无操作自动关闭）。");return false;}
        if(running||manualWritePending||manualEnablePending||sequenceRequestPending||ioLinkPending!=null){ReportManual(channel,"未发送：上一次操作仍在等待读回。");return false;}
        lastManualChannel=channel;lastManualTarget=1-channel.Value.Value;lastManualConfirmed=false;lastManualRequestId=Guid.NewGuid().ToString("N");
        manualWritePending=true;pendingSince=manualClock.Elapsed.TotalSeconds;ManualAvailability();
        ReportManual(channel,"请求目标 "+lastManualTarget+"，等待读回…");
        if(actionCapture!=null&&actionCapture.Complete&&!actionCapture.Cancelled){if(recognitionStep==null)StartActionCapture(null,null);else{actionCapture=null;recognitionStep=null;recognitionParent=null;}}if(actionCapture!=null&&!actionCapture.Complete&&!actionCapture.Cancelled&&!actionCapture.ActionStarted.HasValue&&(actionCapture.Required.Count==0||actionCapture.Required.Contains(channel.Port)))actionCapture.ActionStarted=DateTime.Now;BeginActionObservation(new[]{channel.Port},true);
        BeginManualRound(channel);IoTimelineCommand(channel.Port,lastManualTarget);Send(new{action="manual_toggle",port=channel.PlcPort,port_space=panelPortSpace,request_id=lastManualRequestId,target=lastManualTarget});
        if(ioLinkObserving)EndIoLinkObservation("已开始下一轮");
        if(ioTrialObserving){ioTrialObserving=false;ioTrialState="已开始下一轮";}
        return true;
    }
    void ReportManual(IoChannel channel,string text){IoAudit(text.StartsWith("未发送")?"ui_blocked":"ui_feedback",channel.Code+"："+text,new{display_port=channel.Port,transport_port=channel.PlcPort,address=channel.Address,readback=channel.Value,request_id=channel==lastManualChannel?lastManualRequestId:""});channel.Command(text);I<TextBlock>("LastActionResult").Text=channel.Code+(channel.ActionName.Length>0?" · "+channel.ActionName:"")+"\n"+text;Message(channel.Code+"："+text);}
    string RelatedOutputNote(){
        if(lastManualChannel==null||panelSnapshot==null||panelPortSpace!="workstation")return "";
        var group=ActionsFor(lastManualChannel.Port).Where(a=>a.outputs.Any(s=>s.port==lastManualChannel.Port&&s.value==lastManualTarget)&&a.outputs.Count>1).OrderBy(a=>a.outputs.Count).FirstOrDefault();
        if(group==null)return "";var unmet=new List<string>();
        foreach(var output in group.outputs.Where(s=>s.port!=lastManualChannel.Port)){
            int transport=doNumbering.Resolve(output.port,doLength);if(transport<0)continue;int actual=(int)((lastDo>>transport)&BigInteger.One);
            if(!SnapshotPortValid(panelSnapshot,true,transport)){unmet.Add("DO"+output.port+"="+output.value+"（当前未知）");continue;}
            if(actual!=output.value)unmet.Add("DO"+output.port+"="+output.value+"（当前 "+actual+"）");
        }
        return unmet.Count==0?"":"\n原流程“"+group.name+"”另需 "+string.Join("；",unmet)+"。本次只改变所点 DO。";
    }
    void SelectSignal(IoChannel channel){
        if(selectedChannel!=null)selectedChannel.Select(false);selectedChannel=channel;selectedChannel.Select(true);UpdateSignalDetail();
    }
    void UpdateSignalDetail(){
        if(ioRefreshDepth>0){ioDetailPending=true;return;}
        var ch=selectedChannel;if(ch==null)return;
        I<TextBlock>("SignalTitle").Text=ch.Code+(ch.ActionName.Length>0?" · "+ch.ActionName:"");I<TextBlock>("SignalTitle").Foreground=GzcTheme.Map("Foreground",ch.Kind=="DO"?Brushes.RoyalBlue:Brushes.SeaGreen);
        I<TextBlock>("SignalValue").Text=ch.ValueText;
        I<TextBlock>("SignalTag").Text=ch.Address+(ch.PlcPort<0||panelPortSpace=="workstation"?"":"\n"+(ch.Kind=="DO"?doTag:diTag)+"["+ch.PlcPort+"]");
        I<TextBlock>("SignalTime").Text=ch.ChangedAt.HasValue?"最近变化 "+ch.ChangedAt.Value.ToString("HH:mm:ss.fff")+"\n已观察到 "+ch.ObservedChanges+" 次变化":"本次尚未观察到状态变化";
        string hint=ch.Kind=="DI"?"只读输入。只显示实时状态，不自动判断动作完成。":manualArmed?"单击一次切换 0/1。颜色跟随 PLC 读回，松开鼠标不复位 DO。":"已锁定：点击只查看详情。开启使能后，单击可切换 DO。";
        var linked=new List<string>();
        if(panelPortSpace=="workstation"&&ch.Kind=="DO")linked.AddRange(ActionsFor(ch.Port).Select(a=>a.name));
        else if(panelPortSpace!="workstation")foreach(var r in relations){try{var text=ch.Kind=="DO"?r.@do:r.di;if(Step.ParseSignals(text).Any(s=>s.port==ch.PlcPort))linked.Add(r.name);}catch{}}
        if(linked.Count>0)hint+="\n关联配置："+string.Join("、",linked.Distinct());
        I<TextBlock>("SignalHint").Text=hint;
        I<TextBlock>("LinkedFeedback").Text=ch.Kind=="DO"?FeedbackFor(ch.Port,true):"输入只读；动作示教可记录它与哪个 DO 一起变化。";
    }
    void UpdateManualSnapshot(Dictionary<string,object> ev,BigInteger di,BigInteger dout,int ni,int no){
        bool boundsChanged=diLength!=ni||doLength!=no;ioHealthy=true;haveIoBounds=true;sampleClock.Restart();lastDi=di;lastDo=dout;diLength=ni;doLength=no;RebuildSignalChannels();if(boundsChanged)RebuildIoOverview();
        foreach(var ch in IoRefreshChannels()){
            if(ch.PlcPort<0){ch.Unknown();continue;}
            if(!SnapshotPortValid(ev,ch.Kind=="DO",ch.PlcPort)){ch.Unknown(IoPortUnknownReason(ev,ch.Kind=="DO",ch.Port));continue;}
            int next=(int)(((ch.Kind=="DO"?dout:di)>>ch.PlcPort)&BigInteger.One);string previous=ch.ValueText;
            if(ch.Sample(next)){signalHistory.Insert(0,DateTime.Now.ToString("HH:mm:ss.fff")+"   "+ch.Code+"   "+previous+" → "+next);if(signalHistory.Count>60)signalHistory.RemoveAt(signalHistory.Count-1);}
        }
        UpdateIoTeaching(ev);UpdatePanelFeedback();RefreshIoOverviewValues(ev);
        if(lastManualConfirmed&&lastManualChannel!=null)I<TextBlock>("LastActionResult").Text=!lastManualChannel.Value.HasValue?lastManualChannel.Code+" 上次目标 "+lastManualTarget+" 曾确认，当前没有有效读回。":lastManualChannel.Value.Value!=lastManualTarget?lastManualChannel.Code+" 上次目标 "+lastManualTarget+" 曾确认，当前输出已变为 "+lastManualChannel.ValueText+"。":lastManualChannel.Code+" 读回已确认："+lastManualTarget+RelatedOutputNote();
        UpdateSignalRangeStatus();
        I<TextBlock>("ConnectionBadge").Text=panelPortSpace=="workstation"?"工作站 IO 实时连接":"PLC 实时连接";I<System.Windows.Shapes.Ellipse>("ConnectionDot").Fill=Brushes.MediumSeaGreen;
        I<TextBlock>("LastSample").Text="最近采样 "+DateTime.Now.ToString("HH:mm:ss.fff")+" · 约 100 ms 刷新 · DI 仅监视，不判断动作完成";
        if(!manualEnablePending)SetManualLease(Json.Bool(ev,"manual_enabled"),Json.Num(ev,"manual_remaining"));
        if(selectedChannel!=null)UpdateSignalDetail();
    }
    void MarkIoUnknown(string reason){IoTimelineGap(reason);
        if(actionCapture!=null&&!actionCapture.Complete){actionCapture.Cancelled=true;if(captureStatus!=null)captureStatus.Text="通信失效，本次识别已停止，草稿与记录保留。";}ioHealthy=false;manualWritePending=false;manualEnablePending=false;SetManualLease(false,0);sampleClock.Stop();
        panelSnapshot=null;RefreshIoOverviewValues(null);if(observing){observing=false;I<TextBlock>("TeachingStatus").Text="通信中断，观察已停止；请恢复连接后重新开始观察。";}UpdateTeachingButtons();
        foreach(var ch in doChannels.Concat(diChannels).Concat(homeDo).Concat(homeDi).Distinct())ch.Unknown();
        I<TextBlock>("ConnectionBadge").Text=reason;I<System.Windows.Shapes.Ellipse>("ConnectionDot").Fill=Brushes.DarkGray;
        I<TextBlock>("LastSample").Text=reason+" · 显示 —，不把未知状态当作 0";
        UpdateSignalRangeStatus();
        if(selectedChannel!=null)UpdateSignalDetail();
        UpdatePanelFeedback();if(actionCapture!=null&&captureResult!=null)captureResult.Text=CaptureSummary();if(independentCapture!=null)I<TextBlock>("IndependentFeedback").Text=independentCapture.Format(new Dictionary<string,int>(),false,DiLabel);
    }
    void ManualEvent(Dictionary<string,object> ev){
        string type=Json.Str(ev,"type");
        if(type=="config"){
            stationReadPlcType=Json.Str(Json.Value(ev,"config") as Dictionary<string,object>,"plc_type");stationReadPlcPath=I<TextBox>("ConfigPath").Text;
            var a=(Dictionary<string,object>)((Dictionary<string,object>)ev["config"])["ab"];diTag=Json.Str(a,"di_tag");doTag=Json.Str(a,"do_tag");if(selectedChannel!=null)UpdateSignalDetail();
        }
        if(type=="io_mapping")ReadSignalMapping(ev);
        if(type=="panel_relations")ReadPanelRelations(ev);
        if(type=="manual_status"){manualEnablePending=false;manualIdleSeconds=Json.Num(ev,"idle_seconds",manualIdleSeconds);SetManualLease(Json.Bool(ev,"enabled"),Json.Num(ev,"remaining"));}
        bool currentRequest=Json.Str(ev,"request_id").Length==0||Json.Str(ev,"request_id")==lastManualRequestId;
        if(type=="manual_write"&&currentRequest){
            lastManualTarget=(int)Json.Num(ev,"requested",lastManualTarget);
            bool confirmed=Json.Bool(ev,"confirmed",true);manualWritePending=!confirmed;lastManualConfirmed=confirmed;
            if(!confirmed)pendingSince=manualClock.Elapsed.TotalSeconds;
            if(lastManualChannel!=null)ReportManual(lastManualChannel,confirmed?"设备 DO 读回已确认："+Json.Str(ev,"actual",lastManualTarget.ToString()):"请求已发出；目标 "+lastManualTarget+"，设备仍为 "+Json.Str(ev,"actual")+"，等待读回…");
            ManualAvailability();
        }
        if(type=="manual_result"&&currentRequest){
            manualWritePending=false;lastManualConfirmed=Json.Bool(ev,"confirmed");if(lastManualConfirmed&&actionCapture!=null&&lastManualChannel!=null)actionCapture.Output(lastManualChannel.Port,lastManualTarget,DateTime.Now);
            if(lastManualChannel!=null)ReportManual(lastManualChannel,lastManualConfirmed?"设备 DO 读回已确认："+Json.Str(ev,"actual"):"输出未达到目标或读回未确认；没有重发，请核对设备。实际："+(Json.Value(ev,"actual")==null?"—":Json.Str(ev,"actual")));
            ManualAvailability();
        }
        if(type=="manual_error"||type=="error"&&(manualWritePending||manualEnablePending)){
            manualWritePending=false;manualEnablePending=false;SetManualLease(false,0);
            lastManualConfirmed=false;if(lastManualChannel!=null)ReportManual(lastManualChannel,"操作未完成："+Json.Str(ev,"message"));
            if(type=="error")try{Send(new{action="manual_enable",enabled=false});}catch{}
        }
        if(type=="disconnected"||type=="io_error")MarkIoUnknown(type=="disconnected"?"PLC 未连接":"通信异常");
        if(type=="running"){manualWritePending=false;manualEnablePending=false;SetManualLease(false,0);}
        ProbeEvent(ev);
    }
}
}
