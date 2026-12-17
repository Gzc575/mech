using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Text;
using System.Text.RegularExpressions;

namespace MechMindExportTool {
public partial class Tool {
 sealed class VisionConnection {
  internal const string Prefix="// GZC VISION ";
  internal const string Rules="// GZC LOCKS ";
  internal Expander pane;
  internal TextBox address,port,timeout;
  internal Action Update;
  internal Func<System.Threading.Tasks.Task> Export;
  internal TextBlock notice;
  internal VisionConnection(Tool owner){
   var box=new StackPanel();
   pane=new Expander{Header="Vision 通信设置",Content=box,Margin=new Thickness(2,5,2,4)};
   Func<string,string,TextBox> field=(label,value)=>{
    box.Children.Add(owner.SLText(label));
    var f=new TextBox{Text=value,MinHeight=30,VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(6,2,6,2)};
    box.Children.Add(f);return f;
   };
   address=field("Vision 工控机 IPv4 · 可暂留空","");
   port=field("TCP 端口","50000");timeout=field("通信超时 · MM_Init_Socket 的 MTime","10");
   notice=owner.SLText("仅修改草稿，不连接设备。");box.Children.Add(notice);
   box.Children.Add(owner.SLButton("更新指令",()=>{try{Update();}catch(Exception e){notice.Text=e.Message;}},true));
   box.Children.Add(owner.SLButton("另存厂家变量副本",()=>{try{SaveVariables();}catch(Exception e){notice.Text=e.Message;}}));
   box.Children.Add(owner.SLButton("导出柜内 RL 审核稿",async ()=>{try{await Export();}catch(Exception e){notice.Text=e.Message;}}));
  }
  internal void Open(){pane.IsExpanded=true;pane.Dispatcher.BeginInvoke(new Action(()=>pane.BringIntoView()));}
  static int Number(string text,int max){
   int n;if(!int.TryParse(text,out n)||n<1||n>max)throw new Exception("参数范围 1 至 "+max);return n;
  }
  internal string Line(){
   string host=address.Text.Trim();
   if(host.Length!=0){
    var a=host.Split('.');
    if(a.Length!=4||a.Any(x=>{byte b;return !byte.TryParse(x,out b)||b.ToString()!=x;})||a[0]=="0"||a[0]=="127"||int.Parse(a[0])>=224)
     throw new Exception("请填工控机单播 IPv4，或暂时留空。");
   }
   return Prefix+(host.Length==0?"-":host)+" "+Number(port.Text,65535)+" "+Number(timeout.Text,65535);
  }
  internal static string Put(string text,string prefix,string line){
   var rows=RlNorm(text).Split('\n').Where(x=>!x.TrimStart().StartsWith(prefix)).ToList();
   int i=rows.FindIndex(x=>x.Trim()=="RETURN;");
   rows.Insert(i<0?0:i+1,"    "+line);
   return String.Join("\r\n",rows);
  }
  internal static string Get(string text,string prefix){
   var rows=RlNorm(text).Split('\n').Where(x=>x.TrimStart().StartsWith(prefix)).ToArray();
   if(rows.Length>1)throw new Exception("重复的程序配置，请核对。");
   return rows.Length==0?null:rows[0].TrimStart().Substring(prefix.Length).Trim();
  }
  internal void Load(string text){
   var parts=(Get(text,Prefix)??"- 50000 10").Split(' ');
   if(parts.Length!=3)throw new Exception("Vision 通信行应包含地址、端口和超时。");
   address.Text=parts[0]=="-"?"":parts[0];port.Text=parts[1];timeout.Text=parts[2];Line();
   notice.Text=address.Text==""?"地址待定 · 仅离线":"程序参数 · 未验证连接";
  }
  void SaveVariables(){
   Line();if(address.Text.Trim()=="")throw new Exception("请先填入现场 IP。");
   var owner=Window.GetWindow(pane);
   var open=new Microsoft.Win32.OpenFileDialog{Filter="珞石 Variables_List|var.json"};
   if(open.ShowDialog(owner)!=true)return;
   var doc=Json.Read(File.ReadAllText(open.FileName));
   var item=Json.Rows(doc["variables"]).SingleOrDefault(x=>Json.Str(x,"type")=="socketconn"&&Json.Str(x,"name")=="mechmind_socket");
   if(item==null)throw new Exception("没有匹配的 mechmind_socket。");
   var data=(Dictionary<string,object>)item["value"];
   var values=((System.Collections.IEnumerable)data["[0][0][0]"]).Cast<object>().ToArray();
   if(values.Length<3||Convert.ToString(values[2])!="MM_Socket")throw new Exception("请核对 MM_Socket 绑定。");
   values[0]=address.Text.Trim();values[1]=int.Parse(port.Text);data["[0][0][0]"]=values;
   var save=new Microsoft.Win32.SaveFileDialog{FileName="var.json",Filter="变量副本|*.json"};
   if(save.ShowDialog(owner)!=true)return;
   using(var fs=new FileStream(save.FileName,FileMode.CreateNew))using(var w=new StreamWriter(fs,new UTF8Encoding(false)))w.Write(Json.Write(doc));
   notice.Text="变量副本已保存，原文件未改动。";
  }
 }
}
}
