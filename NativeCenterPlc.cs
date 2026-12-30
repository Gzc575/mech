using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace MechMindExportTool {
public partial class Tool {
 Window centerPlcWindow;
 bool centerPickerReadOnly;
 string DirectPlcProfilePath {get{return Path.Combine(settingsFolder,"plc_direct_profile.json");}}

 void OpenActivePlcControls(){
  SetupJump("NavIo");
  if(directConnected){
   I<TabControl>("Tabs").SelectedItem=directIoTab;
   SyncIoNavigation();
  }else if(connected){
   I<TabControl>("Tabs").SelectedItem=allIoTab;
   StationShowAllIo();
   SyncIoNavigation();
  }
 }

 void CheckPlcSessionAvailable(){
  if(connected||connectionIoPending||BoardHasDevice||directConnected||directBusy||pendingIoConfiguration!=null)
   throw new InvalidOperationException("已有 IO 会话，请先在 IO 页断开。");
 }

 void ConnectFromCenterPicker(Dictionary<string,object> picked,bool observeOnly){
  CheckPlcSessionAvailable();
  if(!Json.Bool(picked,"ready"))throw new InvalidOperationException("所选服务没有有效 PLC 读回。");
  EnsureIo();
  Send(new{action="connect",suite=Suite,center_pick=picked,
   hub_address=Json.Str(picked,"hub_address"),scheme_root=observeOnly?"":StationIoRoot,
   mapping_path=observeOnly?"":I<TextBox>("MappingPath").Text});
  ConnectionIoBegin();
  Message("正在核对所选 Center PLC 服务…");
 }

 void ShowCenterPlcPicker(){ShowCenterPlcPicker(false);}
 void ShowCenterPlcPicker(bool observeOnly){
  RequireApplicationAccess();
  if(centerPlcWindow!=null){
   if(centerPickerReadOnly!=observeOnly){Message("已打开另一种 PLC 连接窗口，请关闭后再切换。");return;}
   centerPlcWindow.Activate();return;
  }
  if(observeOnly){
   try{CheckPlcSessionAvailable();}
   catch(Exception error){Message(error.Message);return;}
  }
  var body=new StackPanel();
  var hint=new StationPlcHint();
  string source=detectedMainControl;
  if(observeOnly){
   try{hint=ReadStationPlcHint(source);}
   catch(Exception error){Message("无法读取主控配置 · "+error.GetBaseException().Message);return;}
   var description=SLText((hint.Info.Length>0?hint.Info:"未取得主控 PLC 配置，请核对服务")+" · 仅读取实际位，不启用写入");
   description.TextWrapping=TextWrapping.Wrap;
   body.Children.Add(description);
  }
  string hub=I<TextBox>("IoHubAddress").Text.Trim();
  if(hub.Length==0)hub=ReadSavedIoDraft().Hub.Trim();
  if(hint.Hub.Length>0)hub=hint.Hub;
  var endpoint=SLField(body,"Mech-Center 服务地址",hub.Length==0?"127.0.0.1:5308":hub);
  var status=SLText("读取已连接的 PLC 服务。");
  status.TextWrapping=TextWrapping.Wrap;
  body.Children.Add(status);
  var devices=new ListBox{MinHeight=100,MaxHeight=255,HorizontalContentAlignment=HorizontalAlignment.Stretch};
  body.Children.Add(devices);
  var details=SLText("");
  details.TextWrapping=TextWrapping.Wrap;
  body.Children.Add(details);
  var actions=new WrapPanel();
  body.Children.Add(actions);
  bool busy=false;
  var attach=SLButton(observeOnly?"只读复用所选 PLC":"复用所选 PLC",()=>{
   try{
    var selected=devices.SelectedItem as ListBoxItem;
    if(selected==null)return;
    var row=(Dictionary<string,object>)selected.Tag;
    if(observeOnly&&!ControlPaths.Equals(source,detectedMainControl))throw new InvalidOperationException("主控已变化，请关闭后重新读取。");
    if(observeOnly){
     var current=ReadStationPlcHint(source);
     if(current.Hub!=hint.Hub||current.Name!=hint.Name||current.Kind!=hint.Kind||current.Ip!=hint.Ip)
      throw new InvalidOperationException("配置已变化，请关闭后重新读取。");
    }
    if(observeOnly&&!hint.Matches(row)&&MessageBox.Show(centerPlcWindow,"无法与主控配置唯一核对，确认只读查看所选服务？\n"+selected.Content,"核对目标",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
    ConnectFromCenterPicker(row,observeOnly);
    centerPlcWindow.Close();
   }catch(Exception error){status.Text=error.GetBaseException().Message;}
  },true);
  attach.IsEnabled=false;
  devices.SelectionChanged+=(s,e)=>{
   var item=devices.SelectedItem as ListBoxItem;
   var model=item==null?null:item.Tag as Dictionary<string,object>;
   attach.IsEnabled=!busy&&Json.Bool(model,"ready");
   var identity=Json.Value(model,"identity") as Dictionary<string,object>;
   details.Text=identity==null?"":String.Join(" · ",identity.Where(pair=>pair.Key!="ip"&&pair.Key!="plc_type").Select(pair=>pair.Key+" "+pair.Value));
  };
  endpoint.TextChanged+=(s,e)=>{devices.Items.Clear();attach.IsEnabled=false;status.Text="地址已更改，请重新读取。";};
  var read=SLButton("读取 Center",async()=>{
   if(busy)return;
   if(!StationEnsureSuite()){status.Text="请先选择含通信组件的 Mech-Mind 软件版本。";return;}
   busy=true;devices.Items.Clear();endpoint.IsEnabled=false;
   status.Text="正在读取 Center 服务状态…";
   try{
    var result=await RunCenterPlcDiscovery(endpoint.Text.Trim());
    if(centerPlcWindow==null)return;
    var rows=Json.Rows(Json.Value(result,"devices"));
    foreach(var row in rows){
     bool ready=Json.Bool(row,"ready");
     string label=Json.Str(row,"name")+" · "+Json.Str(row,"plc_type")+" "+Json.Str(row,"ip")+" · "+
      (ready?"有效读回 "+Json.Num(row,"cache_age_ms")+" ms":Json.Str(row,"problem"));
     devices.Items.Add(new ListBoxItem{Content=label,Tag=row});
    }
    busy=false;
    var available=devices.Items.OfType<ListBoxItem>().Where(i=>Json.Bool(i.Tag as Dictionary<string,object>,"ready")).ToArray();
    var matched=available.Where(i=>hint.Matches((Dictionary<string,object>)i.Tag)).ToArray();
    if(observeOnly&&matched.Length==1)devices.SelectedItem=matched[0];
    if(!observeOnly&&available.Length==1)devices.SelectedItem=available[0];
    status.Text=rows.Count==0?"Center 未注册 PLC 服务。":"共 "+rows.Count+" 个 PLC 服务，"+available.Length+" 个有有效读回。";
    if(observeOnly&&available.Length>0)status.Text+=matched.Length==1?" 已匹配主控，请确认。":" 请手动选择并核对。";
   }catch(Exception error){status.Text=error.GetBaseException().Message;}
   finally{busy=false;endpoint.IsEnabled=true;}
  });
  actions.Children.Add(read);
  actions.Children.Add(attach);
  centerPickerReadOnly=observeOnly;
  centerPlcWindow=SceneDialog(observeOnly?"主控 · 仅复用 PLC 读回":"读取 Mech-Center PLC",body);
  centerPlcWindow.Width=670;
  centerPlcWindow.Closing+=(s,e)=>{if(busy)e.Cancel=true;};
  centerPlcWindow.Closed+=(s,e)=>centerPlcWindow=null;
  centerPlcWindow.Show();
  if(observeOnly&&hint.Hub.Length>0&&hint.Ip.Length>0)read.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
 }

 async Task<Dictionary<string,object>> RunCenterPlcDiscovery(string endpoint){
  string file=Path.Combine(cacheFolder,"station_requests",Guid.NewGuid().ToString("N")+".json");
  StationWrite(file,new{action="list_center_plcs",suite=Suite,hub_address=endpoint});
  try{
   return await SceneProcess(ExportPython(),"-I -X utf8 -B "+
    Quote(Path.Combine(home,"程序","station_io_config.py"))+" "+Quote(file));
  }finally{File.Delete(file);}
 }

 void ShowDirectPlcEntry(){
  RequireApplicationAccess();
  if(connected||directConnected){OpenActivePlcControls();return;}
  try{
   CheckPlcSessionAvailable();
   if(!StationEnsureSuite())return;
   string saved="";
   if(File.Exists(DirectPlcProfilePath))saved=Json.Str(Json.Read(File.ReadAllText(DirectPlcProfilePath)),"path");
   if(!File.Exists(saved)&&directConfig!=null)saved=directConfig.Text.Trim();
   if(!File.Exists(saved))saved=ReadSavedIoDraft().Config;
   var chooser=new Microsoft.Win32.OpenFileDialog{
    Title="选用已保存的 PLC 配置",
    Filter="PLC 配置 (*.json)|*.json",
    FileName=File.Exists(saved)?saved:"",
    CheckFileExists=true
   };
   if(chooser.ShowDialog(window)!=true)return;
   string path=chooser.FileName;
   var raw=Json.Read(File.ReadAllText(path));
   string kind=Json.Str(raw,"plc_type");
   if(kind!="ab"&&kind!="siemens")throw new InvalidOperationException("此直连入口当前支持 AB 和 Siemens 原生配置。");
   string ip=Json.Str(Json.Value(raw,kind) as Dictionary<string,object>,"ip");
   if(MessageBox.Show(window,kind.ToUpperInvariant()+" · "+ip+"\n"+path+
    "\n连接后可到 IO 总表核对实际位号。驱动沿用已保存的心跳配置，手动输出须另行使能。","确认 PLC 直连",
    MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
   CheckPlcSessionAvailable();
   EnsureIo();
   Send(new{action="connect",suite=Suite,path=path,force_direct=true});
   ConnectionIoBegin();
   StationWrite(DirectPlcProfilePath,new{path=path});
   SetupJump("NavIo");
  }catch(Exception error){Message(error.GetBaseException().Message);}
 }
}
}
