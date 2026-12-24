using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace MechMindExportTool {
 internal sealed class FieldSignal {
  public string Name {get;set;}
  public string Address {get;set;}
  public string Type {get;set;}
  public string Direction {get;set;}
  public string Meaning {get;set;}
 }
 internal sealed class FieldProfile {
  static readonly string[] Adapters={"模拟","StationRobot","AB Logix","Siemens S7","现场程序"};
  public string Name, Scope, Target, Adapter, Model, Host, Endpoint, Request, Reply;
  public int Port, Rack, Slot, Offset, Count, PollMs, FreshMs, TimeoutMs;
  public string Inputs, Outputs, StationPlc, StationType;
  public bool RequestActive, ReplyActive;
  public List<FieldSignal> Signals;
  static string Required(Dictionary<string,object> row,string key){
   var value=Json.Value(row,key) as string;
   if(String.IsNullOrWhiteSpace(value)||value.Length>128)throw new FormatException("请填写 "+key+"（最多 128 字符）");
   return value.Trim();
  }
  static int Integer(Dictionary<string,object> row,string key,int min,int max){
   var value=Json.Value(row,key);
   if(!(value is int)|| (int)value<min || (int)value>max)throw new FormatException(key+" 应为 "+min+" 到 "+max+" 的整数");
   return (int)value;
  }
  static string Tags(string value){
   var tags=value.Replace('，',',').Split(',').Select(x=>x.Trim()).ToArray();
   if(tags.Any(x=>!Regex.IsMatch(x,@"^[a-zA-Z_][a-zA-Z_0-9]{0,79}$")))throw new FormatException("AB 读取参数要求控制器数组标签");
   return String.Join(",",tags);
  }
  static bool Level(Dictionary<string,object> row,string key){
   var value=Json.Value(row,key);
   if(!(value is bool))throw new FormatException(key+" 应为 true 或 false");
   return (bool)value;
  }
  public static List<FieldProfile> Parse(string json){
   var root=Json.Read(json);
   Integer(root,"版本",1,1);
   var result=Array(root,"配置").Select(Read).ToList();
   if(result.GroupBy(p=>p.Name,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1))throw new FormatException("配置名称重复");
   return result;
  }
  static List<Dictionary<string,object>> Array(Dictionary<string,object> row,string key){
   var list=Json.Value(row,key) as IList;
   if(list==null||list.Count==0||list.Count>256)throw new FormatException(key+" 应包含 1 到 256 项");
   var rows=Json.Rows(list);
   if(rows.Count!=list.Count)throw new FormatException(key+" 中存在无效条目");
   return rows;
  }
  static FieldProfile Read(Dictionary<string,object> row){
   var p=new FieldProfile{
    Name=Required(row,"名称"), Scope=Required(row,"适用范围"), Target=Required(row,"工控机或项目"),
    Adapter=Required(row,"适配器"), PollMs=Integer(row,"采样毫秒",100,10000),
    FreshMs=Integer(row,"有效毫秒",100,60000), TimeoutMs=Integer(row,"应答超时毫秒",100,120000),
    Request=Required(row,"请求信号"),Reply=Required(row,"应答信号"),
    RequestActive=Level(row,"请求有效电平"),ReplyActive=Level(row,"应答有效电平")
   };
   if(!Adapters.Contains(p.Adapter)||!(p.Scope=="工控机"||p.Scope=="项目"))throw new FormatException(p.Name+" 的适配器或适用范围未知");
   if(p.FreshMs<p.PollMs||p.TimeoutMs<p.PollMs)throw new FormatException("有效时间和应答超时均不得小于采样周期");
   if(p.Adapter=="现场程序"){
    p.Endpoint=Required(row,"程序接口");
   }else if(p.Adapter!="模拟"){
    p.Host=Required(row,"地址");p.Port=Integer(row,"端口",1,65535);
    IPAddress ip;
    if(!IPAddress.TryParse(p.Host,out ip)||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork||
        !Regex.IsMatch(p.Host,@"^\d+\.\d+\.\d+\.\d+$"))throw new FormatException("地址应为 IPv4");
    if(p.Adapter=="StationRobot"){
     if(!IPAddress.IsLoopback(ip))throw new FormatException("现有 StationRobot 驱动使用本机回环接口");
     p.StationPlc=Required(row,"PLC 地址");
     IPAddress plcIp;
     if(!Regex.IsMatch(p.StationPlc,@"^\d+\.\d+\.\d+\.\d+$")||!IPAddress.TryParse(p.StationPlc,out plcIp))
      throw new FormatException("PLC 地址应为 IPv4");
     p.StationType=Required(row,"PLC 类型");
     if(p.StationType!="AB"&&p.StationType!="SIEMENS")throw new FormatException("StationRobot PLC 类型应为 AB 或 SIEMENS");
     p.Model=Required(row,"PLC 型号");
    }
    if(p.Adapter=="AB Logix"||p.Adapter=="Siemens S7"){
     p.Model=Required(row,"PLC 型号");
     if(p.Adapter=="AB Logix"){
      if(p.Port!=44818)throw new FormatException("现有 AB 驱动使用端口 44818");
      p.Slot=Integer(row,"槽位",0,255);
      p.Inputs=Tags(Required(row,"输入数组"));
      p.Outputs=Tags(Required(row,"输出数组"));
      var tags=(p.Inputs+","+p.Outputs).Split(',');
      if(tags.Length>16||tags.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=tags.Length)
       throw new FormatException("AB 数组标签须不同，合计最多 16 个");
     }else{
      if(p.Port!=102)throw new FormatException("现有 S7 驱动使用端口 102");
      p.Slot=Integer(row,"槽位",0,31);
      p.Rack=Integer(row,"机架",0,7);
      int di=Integer(row,"输入 DB",1,65535), dout=Integer(row,"输出 DB",1,65535);
      if(di==dout)throw new FormatException("输入与输出 DB 应分开");
      p.Inputs=di.ToString();p.Outputs=dout.ToString();
      p.Offset=Integer(row,"起始字节",0,65535);p.Count=Integer(row,"每组采样位数",1,4096);
     }
    }
   }
   p.Signals=Array(row,"信号").Select(s=>new FieldSignal{
    Name=Required(s,"名称"),Address=Required(s,"地址"),Meaning=Required(s,"含义"),
    Type=Required(s,"类型"),Direction=Required(s,"方向")
   }).ToList();
   if(p.Signals.GroupBy(s=>s.Name,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1)||
      p.Signals.GroupBy(s=>s.Address,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1))
    throw new FormatException(p.Name+" 有重复信号名或地址");
   foreach(var s in p.Signals){
    if(!new[]{"BOOL","INT16","INT32","FLOAT32"}.Contains(s.Type)||!new[]{"读","写","读写"}.Contains(s.Direction))
     throw new FormatException(s.Name+" 的类型或方向无效");
   }
   if(p.Request==p.Reply||!p.Signals.Any(s=>s.Name==p.Request&&s.Type=="BOOL")||
      !p.Signals.Any(s=>s.Name==p.Reply&&s.Type=="BOOL"&&s.Direction!="写"))
    throw new FormatException("握手需要两个不同的 BOOL 信号，应答必须可读");
   return p;
  }
 }

 internal interface IFieldReadAdapter {
  bool Connected {get;}
  Dictionary<string,bool> ReadBits();
 }
 internal sealed class FieldMockAdapter : IFieldReadAdapter {
  readonly Dictionary<string,bool> values=new Dictionary<string,bool>();
  public bool Connected {get;private set;}

  public void Connect(){values.Clear();Connected=true;}
  public void Disconnect(){values.Clear();Connected=false;}
  public void Input(string signal,bool value){if(!Connected)throw new InvalidOperationException("模拟已断开");values[signal]=value;}
  public Dictionary<string,bool> ReadBits(){
   if(!Connected)throw new InvalidOperationException("模拟已断开");
   return new Dictionary<string,bool>(values);
  }
 }
 internal sealed class FieldHandshake {
  readonly FieldProfile profile;
  bool armed;
  DateTime? started, updated;
  public string State {get;private set;}
  public DateTime? Updated {get{return updated;}}
  public FieldHandshake(FieldProfile profile){this.profile=profile;Reset("等待完整采样");}
  public void Reset(string reason){started=null;updated=null;armed=false;State=reason;}
  public void Update(IFieldReadAdapter adapter,DateTime now){
   if(!adapter.Connected){Reset("断开，握手取消");return;}
   if(updated.HasValue&&(now-updated.Value).TotalMilliseconds>=profile.FreshMs)Reset("旧采样已失效");
   var bits=adapter.ReadBits();
   bool request,reply;
   if(!bits.TryGetValue(profile.Request,out request)||!bits.TryGetValue(profile.Reply,out reply)){Reset("信号未齐");return;}
   updated=now;
   request=request==profile.RequestActive;
   reply=reply==profile.ReplyActive;
   if(!request){started=null;armed=!reply;State=reply?"等待应答释放":"等待请求";return;}
   if(!armed){if(State!="超时，等待释放"&&State!="应答完成，等待释放")State="等待有效的请求上升沿";return;}
   if(!started.HasValue){started=now;State="等待应答";return;}
   if((now-started.Value).TotalMilliseconds>=profile.TimeoutMs){
    started=null;armed=false;State="超时，等待释放";
   }else if(reply){
    started=null;armed=false;State="应答完成，等待释放";
   }
  }
  public bool Fresh(DateTime now){return updated.HasValue&&(now-updated.Value).TotalMilliseconds<profile.FreshMs;}
 }
}
