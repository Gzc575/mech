using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Media3D;

namespace MechMindExportTool {
public partial class Tool {
 sealed class SimInspector {
  internal StackPanel panel=new StackPanel{Margin=new Thickness(10,0,4,4)};
  internal ComboBox type,bit,active,side;
  internal ComboBox[] limits=new ComboBox[3];
  internal TextBox port,ms,channel,pose,grasp,input;
  internal TextBlock state,title,di;
  internal Dictionary<int,int> inputs=new Dictionary<int,int>();
  internal Action<string> Edit;
  internal Action Changed;
  internal int Channel {get{return channel.Text.Trim()==""?-1:Number(channel,65535);}}
  internal int Active {get{return 1-active.SelectedIndex;}}
  static int Number(TextBox b,int max){
   int i;if(!int.TryParse(b.Text,out i)||i<0||i>max)throw new Exception("请输入 0 至 "+max+" 的整数。");
   return i;
  }
  static TextBox Field(string text,double width=double.NaN){
   return new TextBox{Text=text,Width=width,MinHeight=30,Margin=new Thickness(2),Padding=new Thickness(5,2,5,2),VerticalContentAlignment=VerticalAlignment.Center};
  }
  static ComboBox Choice(params string[] items){
   var c=new ComboBox{Margin=new Thickness(2),MinHeight=30};
   foreach(var s in items)c.Items.Add(s);
   c.SelectedIndex=0;return c;
  }
  internal SimInspector(Tool owner){
   Func<string,TextBlock> caption=s=>{var x=owner.SLText(s);x.TextWrapping=TextWrapping.Wrap;x.VerticalAlignment=VerticalAlignment.Center;return x;};
   Func<string,Action,Button> button=(s,a)=>owner.SLButton(s,()=>{try{a();}catch(Exception e){state.Text=e.GetBaseException().Message;}});
   Func<UIElement[],WrapPanel> row=children=>{var w=new WrapPanel();foreach(var c in children)w.Children.Add(c);return w;};
   title=owner.SLText("指令编辑",true);panel.Children.Add(title);
   state=caption("离线 · 空夹具");panel.Children.Add(state);
   type=Choice("工具位姿 TCP","工件位姿","相对移动","关节角","设置 DO","等待 DI","夹具抓取","夹具释放","延时");
   panel.Children.Add(type);
   var help=caption("");panel.Children.Add(help);
   pose=Field("0 0 0 0 0 0");pose.TextWrapping=TextWrapping.Wrap;panel.Children.Add(pose);
   port=Field("0",65);bit=Choice("0","1");bit.SelectedIndex=1;
   var signal=row(new UIElement[]{caption("点号"),port,caption("值"),bit});panel.Children.Add(signal);
   ms=Field("1000",85);
   var delay=row(new UIElement[]{caption("时间 ms"),ms});panel.Children.Add(delay);
   Action refresh=()=>{
    int k=type.SelectedIndex;
    pose.Visibility=k<4?Visibility.Visible:Visibility.Collapsed;
    signal.Visibility=k==4||k==5?Visibility.Visible:Visibility.Collapsed;
    delay.Visibility=k==5||k==8?Visibility.Visible:Visibility.Collapsed;
    help.Text=k==3?"J1 至 J6 · °":k<3?(k==2?"前一姿态沿基轴增量":k==1?"工件在基座中 · 需已抓取":"TCP 在基座中")+" · XYZ mm / 固定轴 Rx Ry Rz °":k==5?"仿真超时，0 为持续等待":k==6||k==7?"使用下方夹具映射":"仅影响本地仿真";
   };
   type.SelectionChanged+=(s,e)=>refresh();refresh();
   side=Choice("选中后","选中前");
   panel.Children.Add(row(new UIElement[]{side,button("插入",()=>Edit("insert")),button("替换",()=>Edit("replace"))}));
   panel.Children.Add(row(new UIElement[]{button("读取指令",()=>Edit("read")),button("复制",()=>Edit("copy")),button("删除",()=>Edit("delete"))}));
   var io=new StackPanel();
   channel=Field("",62);channel.ToolTip="留空时仅模拟持件状态";active=Choice("1 抓取","0 抓取");active.SelectedIndex=0;
   io.Children.Add(row(new UIElement[]{caption("DO"),channel,active}));
   grasp=Field("0 0 0 180 0 0");grasp.TextWrapping=TextWrapping.Wrap;
   io.Children.Add(caption("TCP 在工件中 · mm / °"));io.Children.Add(grasp);
   io.Children.Add(button("应用到全部夹具指令",()=>Edit("map")));
   input=Field("0",55);di=caption("未给定");
   Action<int> set=v=>{int n=Number(input,65535);inputs[n]=v;di.Text="DI "+n+" = "+v;};
   io.Children.Add(row(new UIElement[]{caption("模拟 DI"),input,button("置 0",()=>set(0)),button("置 1",()=>set(1))}));io.Children.Add(di);
   panel.Children.Add(new Expander{Header="夹具映射与模拟 DI",Content=io,Margin=new Thickness(2,5,2,4)});
   var locks=new StackPanel();
   for(int j=0;j<3;j++){
    limits[j]=Choice("不限制","持有工件时","整个执行过程");
    limits[j].SelectionChanged+=(s,e)=>{if(Changed!=null)Changed();};
    locks.Children.Add(row(new UIElement[]{caption(new[]{"不翻肩","不翻肘","不翻腕"}[j]),limits[j]}));
   }
   panel.Children.Add(new Expander{Header="全局关节约束 · GZC 仿真",Content=locks,Margin=new Thickness(2,4,2,4)});
   panel.Children.Add(button("按约束重新生成",()=>Edit("generate")));
  }
  internal void Display(SimState st){
   state.Text="离线 · "+(st.held==null?"空夹具":"已持件")+"  "+String.Join("  ",st.outputs.Select(x=>"DO "+x.Key+"="+x.Value));
  }
  internal void Read(SimMove m,NbArm arm,SimState before){
   if(!m.Logic){
    var tcp=arm.Frames(m.q)[8];
    if(type.SelectedIndex==3)pose.Text=SimSignal.Format(m.q.Select(x=>x*NbArm.D));
    else if(type.SelectedIndex==1){
     if(before.held==null)throw new Exception("此步之前没有抓取关系。");
     pose.Text=SimSignal.XYZ(NbArm.Inv(SimSignal.Pose(before.held.grip))*tcp);
    }else{type.SelectedIndex=0;pose.Text=SimSignal.XYZ(tcp);}
    return;
   }
   var s=m.signal;if(s==null)throw new Exception(m.description);
   type.SelectedIndex=4+Array.IndexOf(new[]{"DO","DI","GRAB","DROP","WAIT"},s.op);
   if(s.op=="GRAB"||s.op=="DROP"){
    channel.Text=s.port<0?"":s.port.ToString();active.SelectedIndex=s.op=="GRAB"?1-s.bit:s.bit;
    if(s.grip!=null)grasp.Text=SimSignal.Format(s.grip);
   }else{port.Text=s.port.ToString();bit.SelectedIndex=s.bit;ms.Text=s.ms.ToString();}
  }
  internal string Instruction(NbArm arm,double[] seed,SimState before,int speed){
   int k=type.SelectedIndex;
   if(k>=4){
    var s=new SimSignal{op=new[]{"DO","DI","GRAB","DROP","WAIT"}[k-4]};
    if(k==4||k==5){s.port=Number(port,65535);s.bit=bit.SelectedIndex;}
    if(k==5||k==8)s.ms=Number(ms,3600000);
    if(k==6||k==7){s.port=Channel;s.bit=k==6?Active:1-Active;if(k==6)s.grip=SimSignal.Six(grasp.Text);}
    return s.Encode();
   }
   var values=SimSignal.Six(pose.Text);
   double[] target;
   if(k==3)target=values.Select(x=>x/NbArm.D).ToArray();
   else{
    var matrix=SimSignal.Pose(values);
    if(k==1){
     if(before.held==null)throw new Exception("请先插入夹具抓取，建立工件与 TCP 的关系。");
     matrix=SimSignal.Pose(before.held.grip)*matrix;
    }else if(k==2){
     var tcp=arm.Frames(seed)[8];double x=tcp.OffsetX,y=tcp.OffsetY,z=tcp.OffsetZ;
     tcp.OffsetX=tcp.OffsetY=tcp.OffsetZ=0;
     matrix=tcp*matrix;matrix.Translate(new Vector3D(x,y,z));
    }
    target=arm.Solve(matrix,seed,before.held!=null);
   }
   if(!arm.Valid(target)||arm.Flip(seed,target,before.held!=null)!=0)throw new Exception("关节超限或违反构型约束。");
   var text=new StringBuilder();SimMove.Append(text,target,"GZC "+type.SelectedItem);
   return text.ToString().TrimEnd().Replace(",v50,",",v"+speed+",");
  }
 }
}
}
