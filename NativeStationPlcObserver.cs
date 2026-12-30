using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MechMindExportTool {
public partial class Tool {
 sealed class StationPlcHint {
  public string Hub="",Ip="",Kind="",Name="",Info="";
  public bool Matches(Dictionary<string,object> row){
   return Json.Bool(row,"ready") && Hub==Json.Str(row,"hub_address") &&
    Ip==Json.Str(row,"ip") && Name==Json.Str(row,"name") &&
    (Kind=="auto"||Kind==Json.Str(row,"plc_type"));
  }
 }

 static StationPlcHint ReadStationPlcHint(string path){
  var hint=new StationPlcHint();
  if(String.IsNullOrEmpty(path))return hint;
  if(ControlPaths.Equals(Path.GetFileName(path),"mmind_station.exe"))
   path=StationRobotEntry(Path.GetDirectoryName(path));
  if(!ControlPaths.Equals(Path.GetFileName(path),"StationRobotHost.exe")||!File.Exists(path))return hint;
  string dir=Path.Combine(Path.GetDirectoryName(path),"config");
  hint.Hub=ControlValue(Path.Combine(dir,"hub_config.json"),"hub_address").Trim();
  string config=Path.Combine(dir,"plc_io_config.json");
  if(!File.Exists(config))return hint;
  var data=Json.Read(File.ReadAllText(config));
  hint.Ip=Json.Str(data,"ip").Trim();
  hint.Kind=Json.Str(data,"plc_type").Trim();
  hint.Name=Json.Str(data,"service_name").Trim();
  hint.Info="StationRobot 配置 · "+hint.Name+" · "+hint.Ip+" · "+hint.Kind;
  return hint;
 }

 static string CheckPlcConditions(string text,BigInteger di,int length,bool any){
  var conditions=new Dictionary<int,int>();
  foreach(string part in text.Split(new[]{',','，',';','；'},StringSplitOptions.None)){
   string[] pair=part.Trim().ToUpperInvariant().Split('=');
   int index;
   string key=pair[0].Trim();
   if(key.StartsWith("DI"))key=key.Substring(2).Trim();
   if(pair.Length!=2||!Int32.TryParse(key,out index)||index<0||index>=length||
      (pair[1].Trim()!="0"&&pair[1].Trim()!="1"))
    return "请按 DI0=1, DI1=0 填写，实际范围 0–"+(length-1);
   int target=pair[1].Trim()=="1"?1:0;
   if(conditions.ContainsKey(index)&&conditions[index]!=target)return "条件冲突 · DI"+index+" 同时要求 0 和 1";
   conditions[index]=target;
  }
  var missing=new List<string>();
  foreach(var pair in conditions){
   int actual=(int)((di>>pair.Key)&BigInteger.One);
   if(actual!=pair.Value)missing.Add("DI"+pair.Key+" 当前 "+actual+"，需要 "+pair.Value);
  }
  if(missing.Count==0||(any&&missing.Count<conditions.Count))return "指定条件已满足 · 不代表工位完成";
  return "未满足 · "+String.Join("；",missing);
 }

 static string StationSampleProblem(bool online,bool valid,long age,string space,int length){
  if(!online)return "未连接 PLC 读回";
  if(!valid||age<0||age>1500)return "读回失效或过期，等待新采样";
  if(space!="plc")return "当前使用工作站编号，请在 IO 总表核对映射";
  if(length<=0)return "未获取有效的 DI 范围";
  return "";
 }

 void AddStationWaitPanel(StackPanel body){
  var flow=SLText("");
  flow.TextWrapping=TextWrapping.Wrap;
  flow.ToolTip="只显示 GZC 联动发出的等待事件，不推断外部控制器的运行状态。";
  body.Children.Add(flow);
  var panel=new StackPanel();
  var line=new WrapPanel();
  var input=new TextBox{MinWidth=215,MaxLength=256,VerticalContentAlignment=VerticalAlignment.Center,
    ToolTip="输入实际 PLC 位号，例如 DI0=1, DI1=0。仅比较现有读回，不发送请求。"};
  var logic=new ComboBox{MinWidth=120,Tag="GlassSelect",Margin=new Thickness(8,0,8,0)};
  logic.Items.Add("全部满足");logic.Items.Add("任一满足");logic.SelectedIndex=0;
  line.Children.Add(SizeStationAction(input));
  line.Children.Add(SizeStationAction(logic));
  line.Children.Add(SLButton("清空",()=>input.Clear()));
  panel.Children.Add(SLText("按实际 PLC 位号核对，例如 DI0=1, DI1=0。仅供观察。"));
  panel.Children.Add(line);
  var result=SLText("");
  result.TextWrapping=TextWrapping.Wrap;
  panel.Children.Add(result);
  var fold=new Expander{Header="手动核对 DI 条件",Content=panel,Margin=new Thickness(0,5,0,0)};
  body.Children.Add(fold);
  Action refresh=()=>{
   long age=sampleClock.IsRunning?sampleClock.ElapsedMilliseconds:-1;
   bool fresh=connected&&ioHealthy&&age>=0&&age<=1500;
   string state=directConnected?"当前为设备直连，请在 IO 总表核对读回":!fresh?"GZC 联动 · 暂无有效读回":ioWaiting?
    "GZC 联动 · "+I<TextBlock>("ExecutionState").Text:"GZC 联动 · 当前没有等待事件，外部工位状态未核实";
   if(flow.Text!=state)flow.Text=state;
   if(!fold.IsExpanded)return;
   string problem=directConnected?"设备直连未接入本页条件核对":StationSampleProblem(connected,ioHealthy,age,panelPortSpace,diLength);
   result.Text=problem.Length>0?problem:
    (String.IsNullOrWhiteSpace(input.Text)?"请输入要核对的条件":
     CheckPlcConditions(input.Text,lastDi,diLength,logic.SelectedIndex==1))+" · "+age+" ms 前收到";
  };
  var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(350)};
  timer.Tick+=(s,e)=>refresh();
  body.IsVisibleChanged+=(s,e)=>{if(body.IsVisible){refresh();timer.Start();}else timer.Stop();};
  body.Unloaded+=(s,e)=>timer.Stop();
  fold.Expanded+=(s,e)=>refresh();
  input.TextChanged+=(s,e)=>refresh();
  logic.SelectionChanged+=(s,e)=>refresh();
 }
}
}