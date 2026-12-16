using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

namespace MechMindExportTool {
public sealed class DirectIoRow : INotifyPropertyChanged {
 public event PropertyChangedEventHandler PropertyChanged;
 public int Port {get;set;} public string Code {get;set;} public string Address {get;set;}
 string nameSource=""; public string NameSource{get{return nameSource;}set{nameSource=value;Raise("NameSource");}}
 string name=""; public string Name {get{return name;}set{name=value??"";Raise("Name");}}
 public int? Value {get;private set;} public string ValueText {get{return Value.HasValue?Value.Value.ToString():"—";}}
 public int Changes {get;private set;} public string LastChange {get;private set;}
 void Raise(string field){var h=PropertyChanged;if(h!=null)h(this,new PropertyChangedEventArgs(field));}
 public bool Sample(int value){bool changed=Value.HasValue&&Value.Value!=value;if(changed){Changes++;LastChange=Value+" → "+value;Raise("Changes");Raise("LastChange");}Value=value;Raise("ValueText");return changed;}
 public void Unknown(){Value=null;Raise("ValueText");}
 public void ResetChanges(){Changes=0;LastChange="";Raise("Changes");Raise("LastChange");}
}
public partial class Tool {
 TabItem directIoTab;ComboBox directDevice;TextBox directHost,directConfig,directReadPort,directCommandPort;
 StackPanel directPlcFields,directRobotFields;TextBlock directStatus,directLease,directHint;
 Button directConnect,directDisconnect,directZero,directOne,directStop;CheckBox directArm,directOnlyChanged;
 DataGrid directOutputs,directInputs;Process directWorker;int directEpoch;
 bool directArmPending,directConnected,directBusy,directArmed,directHealthy,directPending,directSyncArm;
 DateTime directLastSample=DateTime.MinValue;DispatcherTimer directTimer;
 string directIdentity="",directRequest="";
 string directStationConfig="",directStationRoot="",directConfigIp="",directPlcDraftAddress="";
 bool directConfigPicked,directConfigAvailable,directPlcInitialized;
 readonly ObservableCollection<DirectIoRow> directDo=new ObservableCollection<DirectIoRow>(),directDi=new ObservableCollection<DirectIoRow>();
 readonly ObservableCollection<string> directChanges=new ObservableCollection<string>();
 readonly Dictionary<string,string> directNames=new Dictionary<string,string>();
 string DirectSettingsFile {get{return Path.Combine(settingsFolder,"io_direct.json");}}

 TextBlock doHeading;
 ComboBox rkModel;
 TextBox rkBoard,rkFirst,rkCount;
 WrapPanel rkPanel;
 int previousDirectDevice;
 bool IsRokaeIo {get{return directDevice.SelectedIndex==2;}}
 void OpenIoMap(){
  I<TabControl>("Tabs").SelectedItem=ioBoardTab;
  if(directDevice.SelectedIndex>0)
   ioBoardView.UseDirectRobot(IsRokaeIo?2:0,directHost.Text.Trim(),rkModel.SelectedIndex,rkBoard.Text,rkFirst.Text,rkCount.Text);
  else ioBoardView.UseDirectPlc(directHost.Text.Trim());
 }
 void BuildDirectIo(){
  directIoTab=new TabItem{Header="IO 直连",Tag="main",Style=io.TryFindResource(typeof(TabItem)) as Style};
  var page=new StackPanel{Margin=new Thickness(0,10,0,0)};var config=new StackPanel();var line=new WrapPanel();
  line.Children.Add(Label("设备"));directDevice=new ComboBox{Width=160,Tag="GlassSelect",Margin=new Thickness(8,0,14,8),ItemsSource=new[]{"PLC · AB","机器人 · 安川","机器人 · 珞石"},SelectedIndex=0};line.Children.Add(directDevice);
  line.Children.Add(Label("IP"));directHost=new TextBox{Width=172,Margin=new Thickness(8,0,14,8),ToolTip="PLC 留空时沿用所选配置的 IP"};line.Children.Add(directHost);
  directConnect=ActionButton("连接设备",ConnectDirectIo,true);directDisconnect=ActionButton("断开",()=>DirectSend(new{action="disconnect"}));line.Children.Add(directConnect);line.Children.Add(directDisconnect);config.Children.Add(line);
  directPlcFields=new StackPanel();var plcLine=new DockPanel();var browse=ActionButton("选择 PLC 配置",()=>{var path=PickFile("AB PLC 配置 (*.json)|*.json");if(path!=null){directConfigPicked=true;directConfig.Text=path;ReadDirectPlcIp();}});DockPanel.SetDock(browse,Dock.Right);plcLine.Children.Add(browse);directConfig=new TextBox{IsReadOnly=true,MinWidth=220,Margin=new Thickness(0,0,8,8),ToolTip="沿用 AB 配置的标签、长度与心跳"};plcLine.Children.Add(directConfig);directPlcFields.Children.Add(plcLine);config.Children.Add(directPlcFields);
  directRobotFields=new StackPanel();var ports=new WrapPanel();ports.Children.Add(Label("读回 UDP"));directReadPort=new TextBox{Text="10040",Width=75,Margin=new Thickness(8,0,18,8)};ports.Children.Add(directReadPort);ports.Children.Add(Label("输出 TCP"));directCommandPort=new TextBox{Text="11000",Width=75,Margin=new Thickness(8,0,18,8)};ports.Children.Add(directCommandPort);directRobotFields.Children.Add(new Expander{Header="连接选项",Content=ports,Margin=new Thickness(0,0,0,8)});config.Children.Add(directRobotFields);
  rkPanel=new WrapPanel();
  rkModel=new ComboBox{Width=175,Tag="GlassSelect",Margin=new Thickness(8,0,14,8),ItemsSource=new[]{"工业 6 轴","xMate 6 轴","xMate ER Pro 7 轴","xMate CR 5 轴","PCB 3 轴","PCB 4 轴"},SelectedIndex=0};
  rkPanel.Children.Add(Label("机型"));rkPanel.Children.Add(rkModel);
  rkBoard=new TextBox{Text="0"};rkFirst=new TextBox{Text="0"};rkCount=new TextBox{Text="4"};
  foreach(var box in new[]{rkBoard,rkFirst,rkCount}){
   box.Width=70;box.Margin=new Thickness(8,0,14,8);
   rkPanel.Children.Add(Label(box==rkBoard?"IO 板号":box==rkFirst?"起始端口":"每方向点数"));rkPanel.Children.Add(box);
  }
  config.Children.Add(rkPanel);
  directHint=Label("");config.Children.Add(directHint);directStatus=Label("未连接");config.Children.Add(directStatus);page.Children.Add(Card(config));
  var actions=new WrapPanel();directArm=new CheckBox{Content="手动使能",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,16,6)};directArm.Click+=(s,e)=>{if(!directSyncArm)SetDirectManual(directArm.IsChecked==true);};
  actions.Children.Add(directArm);
  directLease=Label("输出已锁定");directLease.Margin=new Thickness(0,6,18,0);actions.Children.Add(directLease);
  directZero=ActionButton("选中 DO 置 0",()=>WriteDirectIo(0));directOne=ActionButton("选中 DO 置 1",()=>WriteDirectIo(1));actions.Children.Add(directZero);actions.Children.Add(directOne);directStop=ActionButton("停止并锁定",()=>{DirectSend(new{action="stop"});directArmed=false;DirectAvailability();});actions.Children.Add(directStop);actions.Children.Add(ActionButton("新一轮观察",ResetDirectObservation));actions.Children.Add(ActionButton("测试记录 / 比较",ShowIoRoundComparison));page.Children.Add(actions);
  var panes=new Grid();
  var left=new DockPanel();doHeading=Label("DO · 选中后置 0 / 1",true);DockPanel.SetDock(doHeading,Dock.Top);left.Children.Add(doHeading);directOutputs=DirectGrid(directDo);directOutputs.Height=double.NaN;directOutputs.SelectionChanged+=(s,e)=>DirectAvailability();left.Children.Add(directOutputs);var leftPane=Card(left);panes.Children.Add(leftPane);
  var right=new DockPanel();var diHead=new DockPanel();directOnlyChanged=new CheckBox{Content="只显示变化的 DI",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,8)};DockPanel.SetDock(directOnlyChanged,Dock.Right);diHead.Children.Add(directOnlyChanged);diHead.Children.Add(Label("DI · 实际读回",true));DockPanel.SetDock(diHead,Dock.Top);right.Children.Add(diHead);directInputs=DirectGrid(directDi);directInputs.Height=double.NaN;right.Children.Add(directInputs);var rightPane=Card(right);panes.Children.Add(rightPane);RegisterIoPanePair(panes,leftPane,rightPane,"io_direct",440);page.Children.Add(panes);
  var view=CollectionViewSource.GetDefaultView(directDi);view.Filter=value=>directOnlyChanged.IsChecked!=true||((DirectIoRow)value).Changes>0;directOnlyChanged.Click+=(s,e)=>view.Refresh();
  var history=new Expander{Header="DI 连续变化记录 · 最近 500 条",IsExpanded=false,Margin=new Thickness(0,12,0,0)};history.Content=new ListBox{ItemsSource=directChanges};ioHistoryPane=Card(history);page.Children.Add(ioHistoryPane);
  directIoTab.Content=page;var tabs=I<TabControl>("Tabs");tabs.Items.Insert(1,directIoTab);
  tabs.SelectionChanged+=(s,e)=>{if(e.OriginalSource!=s)return;I<Border>("EnableCard").Visibility=tabs.SelectedItem==directIoTab?Visibility.Collapsed:Visibility.Visible;for(var parent=LogicalTreeHelper.GetParent(I<TextBlock>("ConfigInfo"));parent!=null;parent=LogicalTreeHelper.GetParent(parent)){var border=parent as Border;if(border!=null){border.Visibility=tabs.SelectedItem==directIoTab?Visibility.Collapsed:Visibility.Visible;break;}}};
  directDevice.SelectionChanged+=(s,e)=>ChangeDirectDevice();directOutputs.CellEditEnding+=(s,e)=>window.Dispatcher.BeginInvoke(new Action(SaveDirectSettings));directInputs.CellEditEnding+=(s,e)=>window.Dispatcher.BeginInvoke(new Action(SaveDirectSettings));
  directConfig.TextChanged+=(s,e)=>{directConfigAvailable=File.Exists(directConfig.Text);DirectAvailability();};
  directHost.TextChanged+=(s,e)=>RefreshDirectAddressHint();
  try{var saved=Json.Read(File.ReadAllText(DirectSettingsFile));directConfigPicked=StationIoRoot.Length==0;directConfig.Text=directConfigPicked?Json.Str(saved,"config"):"";directReadPort.Text=Json.Str(saved,"read_port","10040");directCommandPort.Text=Json.Str(saved,"command_port","11000");foreach(var name in Json.Rows(Json.Value(saved,"names")))directNames[Json.Str(name,"key")]=Json.Str(name,"name");}catch{}
  InitDirectNameLinks();ChangeDirectDevice();directTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};directTimer.Tick+=(s,e)=>{if(directHealthy&&(DateTime.UtcNow-directLastSample).TotalSeconds>1.5){try{DirectSend(new{action="manual_enable",enabled=false});}catch{}DirectError("IO 读回已过期，输出已锁定。请检查连接。");}};directTimer.Start();
  window.Closing+=(s,e)=>{if(directWorker!=null&&!directWorker.HasExited)try{DirectSend(new{action="exit"});}catch{}};
  window.Closed+=(s,e)=>{directTimer.Stop();if(directWorker!=null)try{if(!directWorker.WaitForExit(500))directWorker.Kill();directWorker.Dispose();}catch{}};
 }
 void UseStationDirectConfig(){
  if(directDevice==null||directDevice.SelectedIndex!=0||directConnected||directBusy)return;
  string root=StationIoRoot;
  string path=I<TextBox>("ConfigPath").Text.Trim();
  if(directPlcInitialized&&root==directStationRoot&&path==directStationConfig&&directConfigPicked)return;
  try {
   if(StationIoNeedsConfiguration()||Json.Str(Json.Read(File.ReadAllText(path)),"plc_type").ToLowerInvariant()!="ab")path="";
  }catch{path="";}
  if(directPlcInitialized&&root==directStationRoot&&path==directStationConfig)return;
  bool initial=!directPlcInitialized;
  directPlcInitialized=true;
  if(!initial||root.Length!=0)directConfigPicked=false;
  directStationRoot=root;
  directStationConfig=path;
  if(!directConfigPicked)directConfig.Text=path;
  ReadDirectPlcIp();
  try{
   var saved=Json.Read(File.ReadAllText(DirectSettingsFile));
   string savedPath=Json.Str(saved,"config"),savedHost=Json.Str(saved,"plc_host");
   bool sameStation=saved.ContainsKey("plc_root")
     ?String.Equals(Json.Str(saved,"plc_root"),root,StringComparison.OrdinalIgnoreCase)
     :root.Length==0||savedPath.Length>0&&String.Equals(savedPath,path,StringComparison.OrdinalIgnoreCase);
   if(sameStation&&savedPath.Length>0&&File.Exists(savedPath)){
    directConfigPicked=true;directConfig.Text=savedPath;ReadDirectPlcIp();
   }
   if(sameStation&&savedHost.Length>0)directHost.Text=savedHost;
  }catch(IOException){}
  catch(ArgumentException){}
 }
 DataGrid DirectGrid(ObservableCollection<DirectIoRow> rows){
  var grid=new DataGrid{ItemsSource=rows,AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,SelectionMode=DataGridSelectionMode.Single,SelectionUnit=DataGridSelectionUnit.FullRow,Height=360,MinHeight=80};
  foreach(var pair in new[]{new[]{"点位","Code"},new[]{"名称","Name"},new[]{"值","ValueText"},new[]{"变化","LastChange"},new[]{"次数","Changes"},new[]{"实际地址","Address"}}){var binding=new Binding(pair[1]);if(pair[1]=="Name"){binding.Mode=BindingMode.TwoWay;binding.UpdateSourceTrigger=UpdateSourceTrigger.LostFocus;}grid.Columns.Add(new DataGridTextColumn{Header=pair[0],Binding=binding,IsReadOnly=pair[1]!="Name",Width=pair[1]=="Name"?new DataGridLength(1,DataGridLengthUnitType.Star):DataGridLength.Auto});}return grid;
 }
 void ChangeDirectDevice(){
  if(directIdentity.Length>0)foreach(var row in directDo.Concat(directDi))directNames[directIdentity+"|"+row.Code]=row.Name;
  bool robot=directDevice.SelectedIndex>0;
  if(previousDirectDevice==0&&robot)directPlcDraftAddress=directHost.Text;
  previousDirectDevice=directDevice.SelectedIndex;
  doHeading.Text=IsRokaeIo?"DO · 实际读回":"DO · 选中后置 0 / 1";
  foreach(var control in new FrameworkElement[]{directArm,directLease,directOne,directZero,directStop})
   control.Visibility=IsRokaeIo?Visibility.Collapsed:Visibility.Visible;
  rkPanel.Visibility=IsRokaeIo?Visibility.Visible:Visibility.Collapsed;
  directRobotFields.Visibility=robot&&!IsRokaeIo?Visibility.Visible:Visibility.Collapsed;directPlcFields.Visibility=robot?Visibility.Collapsed:Visibility.Visible;
  if(IsRokaeIo){
   directHost.Text="";
   if(File.Exists(DirectSettingsFile))try{
    var d=Json.Read(File.ReadAllText(DirectSettingsFile));
    directHost.Text=Json.Str(d,"rokae_host");rkBoard.Text=Json.Str(d,"rokae_board","0");rkFirst.Text=Json.Str(d,"rokae_first","0");rkCount.Text=Json.Str(d,"rokae_count","4");
    rkModel.SelectedIndex=Math.Max(0,Math.Min(5,(int)Json.Num(d,"rokae_model")));
   }catch{directStatus.Text="请核对珞石参数。";}
  }
  else if(robot){try{var d=Json.Read(File.ReadAllText(DirectSettingsFile));directHost.Text=Json.Str(d,"robot_host",Json.Str(stationRobotProfile,"host"));}catch{directHost.Text=Json.Str(stationRobotProfile,"host");}}
  else{
   if(directPlcInitialized)directHost.Text=directPlcDraftAddress;
   UseStationDirectConfig();
  }
  RefreshDirectAddressHint();
  directDo.Clear();directDi.Clear();directChanges.Clear();directIdentity="";DirectAvailability();
 }
 void ReadDirectPlcIp(){
  directConfigIp="";
  if(directConfigAvailable)try{directConfigIp=Json.Str(Json.Value(Json.Read(File.ReadAllText(directConfig.Text)),"ab") as Dictionary<string,object>,"ip");}catch{}
  directHost.Text=directConfigIp;
  RefreshDirectAddressHint();
 }
 void RefreshDirectAddressHint(){
  if(directHint==null)return;if(IsRokaeIo){directHint.Text="珞石 xCore · 只读 DI / DO，按板号和起始端口读取，点位映射在独立窗口编辑。";return;}
  if(directDevice.SelectedIndex==1){directHint.Text="安川 HSES · DO 对应 OT1～64，DI 对应 IN1～64";return;}
  string address=directHost.Text.Trim();
  string source=address.Length>0&&!String.Equals(address,directConfigIp,StringComparison.OrdinalIgnoreCase)
   ?"手动地址":directConfigPicked?"所选配置地址":"当前方案地址";
  directHint.Text=address.Length==0&&directConfigIp.Length==0?"填写 PLC IP":
   source+(directConfigAvailable?" · 读取 DI / DO":" · 仅识别设备");
 }
 void SaveDirectSettings(){
  try{
   if(directIdentity.Length>0)foreach(var row in directDo.Concat(directDi))directNames[directIdentity+"|"+row.Code]=row.Name;
   var saved=File.Exists(DirectSettingsFile)?Json.Read(File.ReadAllText(DirectSettingsFile)):new Dictionary<string,object>();
   if(IsRokaeIo){saved["rokae_host"]=directHost.Text.Trim();saved["rokae_board"]=rkBoard.Text;saved["rokae_first"]=rkFirst.Text;saved["rokae_count"]=rkCount.Text;saved["rokae_model"]=rkModel.SelectedIndex;}
   else if(directDevice.SelectedIndex==1)saved["robot_host"]=directHost.Text.Trim();
   else{
    saved["plc_host"]=String.Equals(directHost.Text.Trim(),directConfigIp,StringComparison.OrdinalIgnoreCase)?"":directHost.Text.Trim();
    saved["plc_root"]=directStationRoot;
    saved["config"]=directConfigPicked?directConfig.Text:"";
   }
   saved["read_port"]=directReadPort.Text;saved["command_port"]=directCommandPort.Text;saved["names"]=directNames.Select(n=>new{key=n.Key,name=n.Value}).ToArray();StationWrite(DirectSettingsFile,saved);
  }catch(Exception ex){directStatus.Text="本地设置保存失败 · "+ex.Message;}
 }
 bool directIdentityOnly,directWorkerIdentityOnly;
 void ConnectDirectIo(){
  ConnectDirectIo(directDevice.SelectedIndex==0&&!File.Exists(directConfig.Text));
 }
 void ConnectDirectIo(bool identityOnly){
  RequireApplicationAccess();if(directBusy||directConnected)return;if(BoardHasDevice||connected||connectionIoPending)throw new InvalidOperationException("先断开 IO 总表的设备连接，再使用 IO 直连。");
  if(directDevice.SelectedIndex>0&&String.IsNullOrWhiteSpace(directHost.Text))throw new InvalidOperationException("填写机器人 IP。");
  if(identityOnly&&String.IsNullOrWhiteSpace(directHost.Text))throw new InvalidOperationException("填写 AB PLC IP。");
  int board,first,count;
  if(IsRokaeIo&&(!int.TryParse(rkBoard.Text,out board)||board<0||board>65535||!int.TryParse(rkFirst.Text,out first)||first<0||first>65535||!int.TryParse(rkCount.Text,out count)||count<1||count>128||first+count>65536))
   throw new InvalidOperationException("请核对板号和端口，每方向点数需为 1 到 128。");
  SaveDirectSettings();
  directIdentity=IsRokaeIo?String.Join("|","rokae",directHost.Text.Trim(),rkModel.SelectedIndex.ToString(),rkBoard.Text,rkFirst.Text,rkCount.Text):(directDevice.SelectedIndex==1?"robot|":"plc|")+directHost.Text.Trim()+"|"+(identityOnly?"identity":directDevice.SelectedIndex==0?Path.GetFullPath(directConfig.Text):directReadPort.Text+"|"+directCommandPort.Text);
  if(directWorker!=null&&!directWorker.HasExited&&directWorkerIdentityOnly!=identityOnly){
   DirectSend(new{action="exit"});
   directWorker=null;
  }
  if(directWorker==null||directWorker.HasExited){
   int epoch=++directEpoch;
   System.Diagnostics.Process launched=null;
   directWorker=launched=StartWorker("direct_io.py","",row=>{if(epoch==directEpoch)DirectEvent(row);},code=>{
    if(launched!=null)launched.Dispose();
    if(epoch!=directEpoch)return;
    directWorker=null;directConnected=false;directBusy=false;directIdentityOnly=false;DirectError("直连进程已结束，请重新连接。");
   },null,identityOnly?ExportPython():null);
   directWorkerIdentityOnly=identityOnly;
  }
  directBusy=true;directStatus.Text="正在连接设备…";DirectAvailability();
  try{DirectSend(new{action="connect_direct",board=rkBoard.Text,first=rkFirst.Text,amount=rkCount.Text,model=rkModel.SelectedIndex,device=IsRokaeIo?"rokae":directDevice.SelectedIndex==1?"robot":"plc",identity_only=identityOnly,host=directHost.Text.Trim(),path=directConfig.Text,suite=Suite,read_port=directReadPort.Text,command_port=directCommandPort.Text});}catch{directBusy=false;DirectAvailability();throw;}
 }
 void DirectSend(object command){ApplicationIoGuard(command);if(directWorker==null||directWorker.HasExited)throw new InvalidOperationException("直连设备尚未连接。");var bytes=Encoding.UTF8.GetBytes(Json.Write(command)+"\n");directWorker.StandardInput.BaseStream.Write(bytes,0,bytes.Length);directWorker.StandardInput.BaseStream.Flush();}
 void DirectAvailability(){
  if(ioSourceChoice!=null)RefreshIoSelectorLock();
  if(directConnect==null)return;bool active=directConnected||directBusy;directDevice.IsEnabled=directHost.IsEnabled=directPlcFields.IsEnabled=directRobotFields.IsEnabled=rkPanel.IsEnabled=!active;directConnect.IsEnabled=!active;directDisconnect.IsEnabled=directConnected&&!directBusy;directStop.IsEnabled=active;
  directConnect.Content=directDevice.SelectedIndex==0&&!directConfigAvailable?"只读识别":"连接设备";
  directSyncArm=true;directArm.IsChecked=directArmed;directSyncArm=false;directArm.IsEnabled=!IsRokaeIo&&directConnected&&directHealthy&&!directIdentityOnly&&!directPending;
  var row=directOutputs.SelectedItem as DirectIoRow;bool write=!IsRokaeIo&&directConnected&&directHealthy&&!directIdentityOnly&&directArmed&&!directPending&&row!=null&&row.Value.HasValue;directZero.IsEnabled=write&&row.Value!=0;directOne.IsEnabled=write&&row.Value!=1;
 }
 void DirectError(string message){directExplicitObserving=false;FinishDirectRound("连接或输出未确认："+message);directHealthy=false;directArmed=false;directPending=false;directArmPending=false;directRequest="";foreach(var row in directDo.Concat(directDi))row.Unknown();directLease.Text="输出已锁定";directStatus.Text=message;DirectAvailability();}
 void ResetDirectObservation(){directExplicitObserving=true;BeginDirectRound("直连 DI 观察");foreach(var row in directDo.Concat(directDi))row.ResetChanges();directChanges.Clear();RefreshDirectInputView();}
 void RefreshDirectInputView(){
  var view=CollectionViewSource.GetDefaultView(directDi);
  var editing=view as IEditableCollectionView;
  if(editing==null||(!editing.IsEditingItem&&!editing.IsAddingNew))view.Refresh();
 }
 void SetDirectManual(bool enabled){
  if(!directConnected||!directHealthy||directIdentityOnly||directPending||(DateTime.UtcNow-directLastSample).TotalSeconds>1.5){
   DirectAvailability();return;
  }
  if(enabled==directArmed)return;
  try{directArmPending=true;directPending=true;directLease.Text="等待设备确认…";DirectAvailability();DirectSend(new{action="manual_enable",enabled,idle_seconds=10});}
  catch(Exception error){DirectError(error.Message);}
 }
 void WriteDirectIo(int value){WriteDirectIoRow(directOutputs.SelectedItem as DirectIoRow,value);}
 void WriteDirectIoRow(DirectIoRow row,int value){
  RequireApplicationAccess();if(value!=0&&value!=1)throw new InvalidOperationException("DO 目标必须是 0 或 1。");if(row==null||!row.Value.HasValue||!directConnected||!directHealthy||!directArmed||directPending||(DateTime.UtcNow-directLastSample).TotalSeconds>1.5)throw new InvalidOperationException("连接设备并开启手动使能后，选择有有效读回的 DO。");
  BeginDirectRound("直连 · "+row.Code+" "+row.Name,row,value);directPending=true;directRequest=Guid.NewGuid().ToString("N");directStatus.Text=row.Code+" → "+value+" · 等待读回";DirectAvailability();
  try{DirectSend(new{action="manual_toggle",port=row.Port,target=value,expected=row.Value.Value,request_id=directRequest,port_space="plc"});}catch(Exception error){DirectError("输出发送未确认 · "+error.Message);throw;}
 }
 void DirectEvent(Dictionary<string,object> packet){
  string type=Json.Str(packet,"type"),message=Json.Str(packet,"message");if(type=="state"||type=="manual_status"){directLeaseRemaining=Json.Num(packet,type=="state"?"manual_remaining":"remaining");directLeaseAt=DateTime.UtcNow;}
  if(type=="connected"){directConnected=true;directBusy=false;directIdentityOnly=Json.Bool(packet,"identity_only");directDo.Clear();directDi.Clear();directChanges.Clear();directStatus.Text=Json.Str(packet,"mode");}
  if(type=="state"||type=="connected"){
   directHealthy=true;directLastSample=DateTime.UtcNow;
   if(type=="state"&&!directArmPending){directArmed=Json.Bool(packet,"manual_enabled");directLease.Text=directArmed?"手动使能 · "+Math.Ceiling(Json.Num(packet,"manual_remaining"))+" 秒":"输出已锁定";}
   foreach(string kind in new[]{"do","di"}){
    var rows=kind=="do"?directDo:directDi;int length=(int)Json.Num(packet,kind+"_length");if(length<0||length>65536){DirectError("设备返回的点位范围无效。");return;}var bits=BigInteger.Parse(Json.Str(packet,kind));
    if(rows.Count!=length){rows.Clear();for(int index=0;index<length;index++){string code=kind.ToUpper()+index,name;directNames.TryGetValue(directIdentity+"|"+code,out name);string address=IsRokaeIo?"B"+rkBoard.Text+" · "+kind.ToUpper()+(int.Parse(rkFirst.Text)+index):directDevice.SelectedIndex==1?(kind=="do"?"OT":"IN")+(index+1):"位 "+index;rows.Add(new DirectIoRow{Port=index,Code=code,Name=name??"",Address=address});}}
    foreach(var row in rows){int old=row.Value??-1;int value=(int)((bits>>row.Port)&BigInteger.One);if(row.Sample(value)&&kind=="di"){directChanges.Insert(0,DateTime.Now.ToString("HH:mm:ss.fff")+"  "+row.Code+(row.Name.Length>0?" · "+row.Name:"")+"  "+old+" → "+value);while(directChanges.Count>500)directChanges.RemoveAt(directChanges.Count-1);}}
   }
   SampleDirectRound();RefreshDirectSharedNames();RefreshDirectInputView();
  }
  if(type=="manual_status"){directArmed=Json.Bool(packet,"enabled");if(directArmPending){directPending=false;directArmPending=false;}directLease.Text=directArmed?"手动使能 · "+Math.Ceiling(Json.Num(packet,"remaining"))+" 秒":"输出已锁定";}
  if(type=="manual_write"&&Json.Str(packet,"request_id")==directRequest){directPending=!Json.Bool(packet,"confirmed");if(!directPending)directRequest="";directStatus.Text=message;}
  if(type=="manual_result"&&Json.Str(packet,"request_id")==directRequest){directPending=false;directRequest="";directStatus.Text=message;if(!Json.Bool(packet,"confirmed"))directArmed=false;}
  if(type=="error"||type=="io_error"||type=="manual_error"){directBusy=false;DirectError(message);}
  if(type=="disconnected"){SaveDirectSettings();directConnected=false;directBusy=false;directIdentityOnly=false;DirectError("已断开 · DO 保持当前值");}
  DirectAvailability();
 }
}
}
