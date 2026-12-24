using System;
using System.Collections;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MechMindExportTool;

class FieldOperationCheck {
 static readonly BindingFlags Hidden=BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
 static void Check(bool valid,string message){if(!valid)throw new Exception(message);}
 static object Get(object target,string field){return target.GetType().GetField(field,Hidden).GetValue(target);}
 static object Call(object target,string method,params object[] args){return target.GetType().GetMethod(method).Invoke(target,args);}
 static object Prop(object target,string property){return target.GetType().GetProperty(property).GetValue(target,null);}
 static IEnumerable Visuals(DependencyObject item){
  yield return item;
  for(int i=0;i<VisualTreeHelper.GetChildrenCount(item);i++)
   foreach(var sub in Visuals(VisualTreeHelper.GetChild(item,i)))yield return sub;
 }
 [STAThread] static int Main(string[] args){
  var app=new Application();
  var tool=new Tool(args[0]);
  int exit=0;
  tool.MainWindow.ContentRendered+=async (sender,eventArgs)=>{
   try{
    var t=typeof(Tool);
    var field=t.GetField("FieldExample",Hidden);
    string example=(string)field.GetRawConstantValue();
    var pt=t.Assembly.GetType("MechMindExportTool.FieldProfile",true);
    var mockType=t.Assembly.GetType("MechMindExportTool.FieldMockAdapter",true);
    var handshakeType=t.Assembly.GetType("MechMindExportTool.FieldHandshake",true);
    var parse=pt.GetMethod("Parse");
    var profiles=(IList)parse.Invoke(null,new object[]{example});
    Check(profiles.Count==2,"two configurations expected");
    try{
     parse.Invoke(null,new object[]{example.Replace("SIM.A.1","SIM.A.0")});
     throw new Exception("duplicate accepted");
    }catch(TargetInvocationException e){Check(e.InnerException is FormatException,"duplicate error type");}
    DateTime start=new DateTime(2026,1,1);
    foreach(object profile in profiles){
     var adapter=Activator.CreateInstance(mockType);
     var handshake=Activator.CreateInstance(handshakeType,profile);
     string request=(string)pt.GetField("Request").GetValue(profile),reply=(string)pt.GetField("Reply").GetValue(profile);
     bool signal=(bool)pt.GetField("ReplyActive").GetValue(profile);
     int timeout=(int)pt.GetField("TimeoutMs").GetValue(profile);
     Action<int> advance=ms=>Call(handshake,"Update",adapter,start.AddMilliseconds(ms));
     Action<string> state=value=>Check((string)Prop(handshake,"State")==value,"expected "+value+" found "+Prop(handshake,"State"));
     Call(adapter,"Connect");advance(0);state("信号未齐");
     Call(adapter,"Input",request,false);Call(adapter,"Input",reply,!signal);advance(100);state("等待请求");
     Call(adapter,"Input",request,true);advance(200);state("等待应答");
     for(int ms=450;ms<200+timeout;ms+=250)advance(ms);
     advance(200+timeout);state("超时，等待释放");
     Call(adapter,"Input",reply,signal);advance(300+timeout);state("超时，等待释放");
     Call(adapter,"Disconnect");advance(400+timeout);state("断开，握手取消");
     Call(adapter,"Connect");advance(450+timeout);state("信号未齐");
     Check(!(bool)Call(handshake,"Fresh",start.AddMilliseconds(460+timeout)),"old samples retained");
     Call(adapter,"Input",request,true);Call(adapter,"Input",reply,!signal);advance(500+timeout);state("等待有效的请求上升沿");
     Call(adapter,"Input",request,false);advance(550+timeout);state("等待请求");
     Call(adapter,"Input",request,true);advance(600+timeout);state("等待应答");
     Call(adapter,"Input",reply,signal);advance(700+timeout);state("应答完成，等待释放");
     Check(!(bool)Call(handshake,"Fresh",start.AddMilliseconds(1700+timeout)),"overdue sample retained");
    }
    t.GetMethod("ShowStandardInterfaceWorkspace",Hidden).Invoke(tool,null);
    await Task.Delay(500);
    var expander=Visuals(tool.MainWindow).OfType<Expander>().First(e=>Equals(e.Header,"安川 / 发那科与 PLC 现场操作"));
    expander.IsExpanded=true;
    await Task.Delay(500);
    var controls=Visuals(expander).OfType<ComboBox>().ToList();
    var brand=controls.First(x=>x.Items.Contains("发那科"));
    var simulate=Visuals(expander).OfType<Button>().First(b=>Visuals(b).OfType<TextBlock>().Any(v=>v.Text=="离线关节轨迹"));
    Check(simulate.IsEnabled,"Yaskawa offline entry disabled");
    brand.SelectedIndex=1;
    Check(simulate.IsEnabled,"FANUC offline URDF entry disabled");
    var online=Visuals(expander).OfType<Button>().First(b=>Visuals(b).OfType<TextBlock>().Any(v=>v.Text.StartsWith("柜内程序 ·")));
    Check(!online.IsEnabled,"FANUC unsupported cabinet actions enabled");
    var pick=controls.First(x=>x.Items.Contains("工位 B · 模拟"));
    pick.SelectedIndex=1;
    await Task.Delay(200);
    Check(Visuals(expander).OfType<TextBlock>().Any(x=>x.Text.Contains("SIM.B.1")),"no alternate mapping shown");
    var fixture=Path.Combine(args[0],"scheme-fixture");
    Directory.CreateDirectory(Path.Combine(fixture,"io"));
    File.WriteAllText(Path.Combine(fixture,".msoln"),"{}");
    File.WriteAllText(Path.Combine(fixture,"io","plc_io_config.json"),
     "{\"plc_type\":\"ab\",\"ab\":{\"ip\":\"192.0.2.10\",\"di_tag\":\"Inputs\",\"do_tag\":\"Outputs\",\"heartbeat_tag\":\"Heartbeat\"}}");
    ((TextBox)tool.MainWindow.FindName("Solution")).Text=fixture;
    t.GetMethod("ShowStationControlWorkspace",Hidden).Invoke(tool,null);
    await Task.Delay(200);
    Check(((TextBlock)Get(tool,"stationMainPlcStatus")).Text.Contains("192.0.2.10"),"scheme not reflected on the main PLC card");
    Check((string)((Button)Get(tool,"stationMainPlcConnect")).Content=="连接方案 PLC","unexpected default connection action");
    Check(!(bool)Get(tool,"connectionIoPending"),"opening a scheme started a connection");
    Console.WriteLine("FIELD_OPERATION_PASS");
   }catch(Exception e){Console.WriteLine(e);exit=2;}
   app.Shutdown(exit);
  };
  return app.Run(tool.MainWindow);
 }
}
