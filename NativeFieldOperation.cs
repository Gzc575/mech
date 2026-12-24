using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MechMindExportTool {
public partial class Tool {
 const string FanucOfflineTarget="fanuc_offline";
 StackPanel BuildFieldOperation(){
  var page=new StackPanel();
  var brands=new ComboBox{MinWidth=160,HorizontalAlignment=HorizontalAlignment.Left};
  brands.Items.Add("安川");brands.Items.Add("发那科");brands.SelectedIndex=0;
  var robotStatus=SLText("");
  var robotActions=new WrapPanel();
  var preview=new TextBox{IsReadOnly=true,Height=140,AcceptsReturn=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
  var program=SLText("未打开本地程序");
  var localText=new string[2];
  var localLabel=new string[2];
  bool updatingBrand=false;
  var connection=SLButton("连接设置",()=>ShowStandardRobotConnection("yaskawa_hses"));
  var online=SLButton("柜内程序 · 读取 / 比对 / 传输",()=>{
   if(controlConnected&&controlAdapter=="yaskawa_hses"){
    standardTarget.SelectedItem=FindStandardTarget("yaskawa_hses");
    OpenStandardProgramOrConnection();
   }
  });
  var simulate=SLButton("离线关节轨迹",()=>CreateRobotTeaching(false,brands.SelectedIndex==0?"YASKAWA":"FANUC"));
  var export=SLButton("程序导出工具",()=>ShowRobotProgramExport());
  robotActions.Children.Add(SLButton("打开本地程序",()=>{
   bool fanuc=brands.SelectedIndex==1;
   var picker=new Microsoft.Win32.OpenFileDialog{Filter=fanuc?"发那科 LS 文本 (*.ls)|*.ls":"安川 INFORM (*.jbi)|*.jbi"};
   if(picker.ShowDialog(window)!=true)return;
   try{
    if(new FileInfo(picker.FileName).Length>1024*1024)throw new IOException("本地预览上限 1 MiB");
    using(var reader=new StreamReader(picker.FileName,System.Text.Encoding.GetEncoding(932),true))
     preview.Text=reader.ReadToEnd();
    program.Text=Path.GetFileName(picker.FileName)+" · 本地文本";
    localText[brands.SelectedIndex]=preview.Text;
    localLabel[brands.SelectedIndex]=program.Text;
   }catch(Exception ex){preview.Clear();program.Text=ex.Message;}
  }));
  foreach(var button in new[]{export,simulate,connection,online})robotActions.Children.Add(button);
  var robot=new StackPanel();
  robot.Children.Add(SLText("机器人现场操作",true));
  robot.Children.Add(brands);robot.Children.Add(robotStatus);robot.Children.Add(robotActions);
  robot.Children.Add(program);robot.Children.Add(preview);
  AddStandardInterfaceCard(page,robot);
  Action refreshRobot=()=>{
   bool yaskawa=brands.SelectedIndex==0;
   bool targetOk=controlConnected&&controlAdapter=="yaskawa_hses";
   bool fresh=targetOk&&(DateTime.UtcNow-controlLastSample).TotalSeconds<3;
   brands.IsEnabled=!controlConnected&&!controlBusy;
   connection.IsEnabled=yaskawa;
   simulate.ToolTip="用匹配的 URDF 进行单步和连续关节轨迹预览。控制柜程序解释和完整工艺仿真待接入。";
   online.IsEnabled=yaskawa&&fresh;
   online.ToolTip=yaskawa?"柜内操作沿用现有安川页面及授权条件":"发那科柜内读取、传输、回读和实机控制尚未接入";
   string identity=targetOk?Json.Str(controlLatestState,"identity","安川控制柜"):
    String.Equals(Json.Str(stationRobotProfile,"adapter"),"yaskawa_hses",StringComparison.Ordinal)?
     Json.Str(stationRobotProfile,"host","未配置目标"):"未配置目标";
   if(!yaskawa)robotStatus.Text="发那科 · 离线 LS 预览及工程导出 · 控制柜目标和状态未接入";
   else if(!fresh)robotStatus.Text="安川 · "+identity+" · "+(targetOk?"采样过期":"未连接")+" · 本地预览";
   else robotStatus.Text="安川 · "+identity+" · 实机状态只读 · "+Json.Str(controlLatestState,"mode")+
     " · "+(Json.Bool(controlLatestState,"remote")?"远程":"本地")+
     " · "+(Json.Bool(controlLatestState,"running")?"运行中":"停止")+
     " · "+(Json.Bool(controlLatestState,"alarm")||Json.Bool(controlLatestState,"error")?"有报警或错误":"无报警或错误")+
     " · 状态 "+controlLastSample.ToLocalTime().ToString("HH:mm:ss");
  };
  brands.SelectionChanged+=(s,e)=>{
   int index=brands.SelectedIndex;
   if(index<0)return;
   preview.Text=localText[index]??"";
   program.Text=localLabel[index]??"未打开本地程序";
   var target=FindStandardTarget(index==0?"yaskawa_hses":FanucOfflineTarget);
   if(!updatingBrand&&!controlConnected&&!controlBusy&&target!=null)standardTarget.SelectedItem=target;
   refreshRobot();
  };
  Action syncBrand=()=>{
   string target=StandardTargetAdapter();
   updatingBrand=true;
   try{
    if(target=="yaskawa_hses")brands.SelectedIndex=0;
    else if(target==FanucOfflineTarget)brands.SelectedIndex=1;
   }finally{updatingBrand=false;}
  };
  standardTarget.SelectionChanged+=(s,e)=>syncBrand();
  syncBrand();
  var plc=new StackPanel();
  plc.Children.Add(SLText("PLC 连接配置与离线诊断",true));
  var controls=new WrapPanel();
  var choices=new ComboBox{MinWidth=190};
  var config=new TextBox{Text=FieldExample,AcceptsReturn=true,Height=225,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
  var editor=new Expander{Header="编辑连接配置 JSON",Content=config};
  var diagnostic=SLText("");
  var mapping=SLText("");
  var report=new ListBox{Height=122};
  var profiles=new List<FieldProfile>();
  FieldProfile active=null;
  FieldMockAdapter adapter=null;
  FieldHandshake handshake=null;
  bool request=false,reply=false;
  Action<string> log=line=>{
   report.Items.Insert(0,DateTime.Now.ToString("HH:mm:ss")+"  "+line);
   if(report.Items.Count>100)report.Items.RemoveAt(100);
  };
  Action load=()=>{
   var next=FieldProfile.Parse(config.Text);
   profiles=next;choices.Items.Clear();
   foreach(var item in profiles)choices.Items.Add(item.Name);
   choices.SelectedIndex=0;
   log("配置校验通过，共 "+profiles.Count+" 组");
  };
  Action<Action> guarded=action=>{try{action();}catch(Exception ex){log(ex.Message);}};
  controls.Children.Add(SLButton("打开配置",()=>guarded(()=>{
   var picker=new Microsoft.Win32.OpenFileDialog{Filter="PLC 配置 (*.json)|*.json"};
   if(picker.ShowDialog(window)!=true)return;
   if(new FileInfo(picker.FileName).Length>1024*1024)throw new IOException("配置文件超过 1 MiB");
   config.Text=File.ReadAllText(picker.FileName);load();
  })));
  controls.Children.Add(SLButton("校验并应用",()=>guarded(load)));
  controls.Children.Add(SLButton("另存配置",()=>guarded(()=>{
   FieldProfile.Parse(config.Text);
   var picker=new Microsoft.Win32.SaveFileDialog{Filter="PLC 配置 (*.json)|*.json",FileName="现场连接.json"};
   if(picker.ShowDialog(window)==true){File.WriteAllText(picker.FileName,config.Text);log("已保存配置");}
  })));
  controls.Children.Add(choices);
  controls.Children.Add(SLButton("打开现有 IO 总表",()=>{
   var tabs=I<TabControl>("Tabs");tabs.SelectedItem=ioBoardTab;SyncIoNavigation();
  }));
  var apply=SLButton("带入现有驱动参数",()=>guarded(()=>{
   if(active==null||ioBoardView==null)return;
   ioBoardView.UseFieldPlcProfile(active);
   log("已带入采集参数，信号映射仍在此页预览");
  }));
  controls.Children.Add(apply);
  plc.Children.Add(controls);plc.Children.Add(editor);plc.Children.Add(mapping);
  var simulation=new WrapPanel();
  simulation.Children.Add(SLButton("连接模拟",()=>guarded(()=>{
   adapter.Connect();request=reply=false;handshake.Reset("连接成功，等待两路初值");log("模拟已连接，等待两路初值");
  })));
  simulation.Children.Add(SLButton("模拟断线",()=>guarded(()=>{
   adapter.Disconnect();handshake.Reset("断开，握手取消");diagnostic.Text="模拟已断开 · 信号未知";log("模拟断线，已清空旧值");
  })));
  simulation.Children.Add(SLButton("切换请求",()=>guarded(()=>{
   adapter.Input(active.Request,!request?active.RequestActive:!active.RequestActive);request=!request;
   log(active.Request+(request?" 有效":" 释放"));
  })));
  simulation.Children.Add(SLButton("切换应答",()=>guarded(()=>{
   adapter.Input(active.Reply,!reply?active.ReplyActive:!active.ReplyActive);reply=!reply;
   log(active.Reply+(reply?" 有效":" 释放"));
  })));
  simulation.Children.Add(SLButton("输入空闲初值",()=>guarded(()=>{
   adapter.Input(active.Request,!active.RequestActive);adapter.Input(active.Reply,!active.ReplyActive);request=reply=false;
   log("两路初始化为空闲");
  })));
  plc.Children.Add(simulation);plc.Children.Add(diagnostic);plc.Children.Add(report);
  AddStandardInterfaceCard(page,plc);

  var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
  var sampleDue=DateTime.MinValue;
  string previous="";
  choices.SelectionChanged+=(s,e)=>{
   if(adapter!=null)adapter.Disconnect();
   active=choices.SelectedIndex<0?null:profiles[choices.SelectedIndex];
   adapter=active!=null&&active.Adapter=="模拟"?new FieldMockAdapter():null;
   handshake=active==null?null:new FieldHandshake(active);
   apply.IsEnabled=active!=null&&active.Adapter!="模拟"&&active.Adapter!="现场程序";
   simulation.IsEnabled=adapter!=null;request=reply=false;previous="";sampleDue=DateTime.MinValue;
   if(active==null){mapping.Text="";return;}
   string target=active.Host!=null?active.Host+":"+active.Port:active.Endpoint??"本机离线模拟";
   mapping.Text=active.Scope+" · "+active.Target+" · "+active.Adapter+" · "+target+(active.Model==null?"":" · "+active.Model)+(active.StationPlc==null?"":" · PLC "+active.StationPlc)+
    "\n"+String.Join("\n",active.Signals.Select(item=>item.Name+"  "+item.Address+"  "+item.Type+"  "+item.Direction+"  "+item.Meaning));
   diagnostic.Text=adapter!=null?"模拟未连接":active.Adapter=="现场程序"?"仅配置预览 · 尚无匹配的现场程序适配器":"配置预览 · 可带入 IO 总表。此处写入已禁用。";
   log("切换到 "+active.Name+"，上组采样和握手已清空");
  };
  timer.Tick+=(s,e)=>{
   refreshRobot();
   if(adapter==null){
    if(active!=null&&active.Adapter!="现场程序"&&ioBoardView!=null)
     diagnostic.Text=ioBoardView.HasSession?ioBoardView.FieldPlcStatus(active):"IO 总表未连接 · 配置已校验";
    return;
   }
   if(!adapter.Connected)return;
   var now=DateTime.UtcNow;
   if(now>=sampleDue){
    handshake.Update(adapter,now);
    sampleDue=now.AddMilliseconds(active.PollMs);
    if(previous!=handshake.State){previous=handshake.State;log(previous);}
   }
   var bits=adapter.ReadBits();
   string signals=String.Join(" · ",new[]{active.Request,active.Reply}.Select(n=>n+"="+(bits.ContainsKey(n)?(bits[n]?"1":"0"):"未知")));
   diagnostic.Text="模拟已连接 · "+(handshake.Fresh(now)?"采样有效":"等待有效采样")+" · "+handshake.State+
    " · "+signals+" · "+(handshake.Updated.HasValue?handshake.Updated.Value.ToLocalTime().ToString("HH:mm:ss.fff"):"无有效时间");
  };
  page.IsVisibleChanged+=(s,e)=>{
   if(page.IsVisible){refreshRobot();timer.Start();}
   else{
    timer.Stop();
    if(adapter!=null){adapter.Disconnect();handshake.Reset("页面离开，握手取消");diagnostic.Text="模拟未连接";}
   }
  };
  refreshRobot();load();
  return page;
 }

 const string FieldExample=@"{
  ""版本"": 1,
  ""配置"": [
    {
      ""名称"": ""工位 A · 模拟"", ""适用范围"": ""工控机"", ""工控机或项目"": ""工控机 A"", ""适配器"": ""模拟"",
      ""采样毫秒"": 250, ""有效毫秒"": 1000, ""应答超时毫秒"": 5000,
      ""请求信号"": ""抓取请求"", ""应答信号"": ""夹具确认"", ""请求有效电平"": true, ""应答有效电平"": true,
      ""信号"": [
        {""名称"": ""抓取请求"", ""地址"": ""SIM.A.0"", ""类型"": ""BOOL"", ""方向"": ""读"", ""含义"": ""PLC 请求开始""},
        {""名称"": ""夹具确认"", ""地址"": ""SIM.A.1"", ""类型"": ""BOOL"", ""方向"": ""读"", ""含义"": ""夹具到位反馈""}
      ]
    },
    {
      ""名称"": ""工位 B · 模拟"", ""适用范围"": ""项目"", ""工控机或项目"": ""验证项目 B"", ""适配器"": ""模拟"",
      ""采样毫秒"": 250, ""有效毫秒"": 1000, ""应答超时毫秒"": 3000,
      ""请求信号"": ""上料请求"", ""应答信号"": ""工位确认"", ""请求有效电平"": true, ""应答有效电平"": false,
      ""信号"": [
        {""名称"": ""上料请求"", ""地址"": ""SIM.B.0"", ""类型"": ""BOOL"", ""方向"": ""读"", ""含义"": ""PLC 请求上料""},
        {""名称"": ""工位确认"", ""地址"": ""SIM.B.1"", ""类型"": ""BOOL"", ""方向"": ""读"", ""含义"": ""工位到位，低电平有效""}
      ]
    }
  ]
}";
}
}
