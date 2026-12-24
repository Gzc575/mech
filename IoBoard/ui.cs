using System;
using System.Net;using System.Web.Script.Serialization;using System.Diagnostics;using System.Text;using System.Threading;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Markup;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Input;
using System.Threading.Tasks;
namespace MechMindExportTool {
#if IO_EMBEDDED
public sealed class IoBoardView {
 Grid embeddedShell;
 bool initialized;
 internal Action NavigationChanged;
 Data rlSnapshot;
 DateTime rlReceived;
 // Reuse the existing backend only. A hidden page must never start a session.
 int rlCurrentStep;
 readonly Dictionary<string,int> rlBaseline=new Dictionary<string,int>();
 internal void RokaeStep(int step){
  if(rlCurrentStep==step)return;
  rlCurrentStep=step;rlBaseline.Clear();
  if(step>0&&online)foreach(var point in items)if(point.dev=="机器人"&&point.id!=null)rlBaseline[point.id]=point.changes;
  if(ready&&drawn.Count>0)Paint();
 }
 internal Data RokaeLiveSample;
 internal string RokaeSignals(string host){
  RokaeLiveSample=null;
  var d=rlSnapshot;
  if(!ready||!active||d==null||d.config==null||d.config.mode!=2||d.config.arm!=2)
   return "珞石 IO 未接入";
  if(String.IsNullOrEmpty(host)||d.config.robot!=host)return "IO 地址不一致，未关联";
  if(!embeddedShell.IsVisible&&!busy&&!polling&&!stopping&&
     (DateTime.UtcNow-rlReceived).TotalMilliseconds>=500)Poll();
  if(!online||!d.ready||!String.IsNullOrEmpty(d.error)||d.rows==null||d.age<0||d.age+(DateTime.UtcNow-rlReceived).TotalMilliseconds>=3000)
   return "IO 等待有效采样";
  RokaeLiveSample=d;
  var signals=d.rows.Where(r=>r.dev=="机器人"&&!r.reserved&&r.value==true)
   .OrderByDescending(r=>r.rank).Select(r=>String.IsNullOrWhiteSpace(r.name)?r.addr:r.name+" ("+r.addr+")").ToArray();
  if(!d.rows.Any(r=>r.dev=="机器人"&&!r.reserved&&r.value.HasValue))return "IO 暂无有效值";
  if(signals.Length==0&&d.rows.Any(r=>r.dev=="机器人"&&!r.reserved&&!r.value.HasValue))return "IO 部分点位未知";
  return signals.Length==0?"无已置位信号":"置位 "+String.Join("、",signals.Take(4))+
   (signals.Length>4?" 等 "+signals.Length+" 点":"");
 }
 internal bool IsBusy {get{return busy;}}
 internal bool HasSession {get{return active;}}
 internal Config Profile {get{return Current();}}
 internal bool Grouping {get;private set;}
 bool cards;
 Grid headings,actionsRow;
 Border groupBar;
 TextBlock groupHint;
 HashSet<string> selectedGroup=new HashSet<string>();
 internal void UseDirectPlc(string host){
  if(busy||active||Dirty()||!ready||SourceMode!=2)return;
  pb.SelectedIndex=0;plc.Text=host;Source();Say("已带入 PLC 地址，请核对标签和插槽。");
 }
 internal void SelectMode(int mode){
  if(mode<1||mode>2||active||busy)return;
  if(!ready)requestedMode=mode;
  SourceMode=mode;
 }
 internal void Cards(bool show){
  cards=show;Render();scroll.ScrollToTop();
 }
 internal void Group(bool show){
  if(Grouping==show)return;
  Grouping=show;Hide();page=0;
  groupBar.Visibility=show?Visibility.Visible:Visibility.Collapsed;
  actionsRow.Visibility=show?Visibility.Collapsed:Visibility.Visible;
  apply.Visibility=show?Visibility.Collapsed:Visibility.Visible;
  Render();scroll.ScrollToTop();
  if(show)Say(!active?"先连接数据来源，再选择需要联动的点位。":Dirty()?"请先返回总表应用点表，再进行联动。":"当前连接只读，勾选点位可组合观察。工程动作请使用本机方案 IO。");
  else Say(Dirty()?"修改待应用。":"已返回当前点表。");
 }
 void RefreshGroup(){
  if(groupBar==null)return;
  var chosen=items.Where(x=>selectedGroup.Contains(x.id)).ToArray();
  groupHint.Text="已选 "+chosen.Length+" 个点　·　"+(online?"当前为 1 的点 "+chosen.Count(x=>x.value==true):"读回无效");
 }
 void SetUpGroup(Grid table){
  var g=GridOf(-1,0);
  groupHint=T("",14,"#335778",true);Put(g,groupHint,0);
  Put(g,Btn("清空选择",()=>{selectedGroup.Clear();Render();}),1);
  groupBar=new Border{Child=g,Padding=M(0,6,0,6),Visibility=Visibility.Collapsed};
  Put(table,groupBar,0,3);
 }
 void RenderTiles(IEnumerable<Item> rows){
  var grid=GridOf(-1,-1,-1);
  int i=0;
  foreach(var item in rows){
   var r=item;
   if(i%3==0)grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
   var g=GridOf(-1,0);Rows(g,24,21,22);
   var label=T(r.name==""?r.addr:r.name,15,"#213958",true);label.ToolTip=r.name+"  "+r.addr;Put(g,label,0);
   var state=T("",14,"#335778",true);Put(g,state,1);
   var addr=T(r.dev+"  "+r.addr,12,"#476483");Grid.SetColumnSpan(addr,2);Put(g,addr,0,1);
   var hits=T("",12,"#536D8C");hits.ToolTip="变化次数";Put(g,hits,1,2);
   var caption=r.reserved?"系统占用":r.point<0?"未映射":r.dir+" "+r.point;
   if(Grouping){
    var cb=new CheckBox{Content=caption,IsChecked=selectedGroup.Contains(r.id),IsEnabled=r.point>=0&&!r.reserved,VerticalAlignment=VerticalAlignment.Center};
    cb.Click+=(s,e)=>{if(cb.IsChecked==true)selectedGroup.Add(r.id);else selectedGroup.Remove(r.id);RefreshGroup();};
    Put(g,cb,0,2);
   }else{
    Put(g,T(caption,13,"#476483",true),0,2);
    if(!r.reserved){g.Cursor=Cursors.Hand;g.ToolTip="点击编辑逻辑点号";g.MouseLeftButtonUp+=(s,e)=>{if(online&&!published&&!busy)PickPoint(r);};}
   }
   var frame=new Border{Child=g,Padding=M(12,6,12,6),Margin=M(3,3,6,4),CornerRadius=new CornerRadius(11),BorderThickness=new Thickness(1),BorderBrush=B("#6682A3C8")};
   drawn.Add(new View{item=r,state=state,hits=hits,frame=frame});Put(grid,frame,i%3,i/3);i++;
  }
  list.Children.Add(grid);
 }

 internal void RefreshPalette(){
  if(root==null)return;
  RefreshText(root);
  if(initialized){Hide();Render();Source();}
 }
 void RefreshText(DependencyObject node){
  var text=node as TextBlock;
  if(text!=null&&text.Tag is string&&((string)text.Tag).StartsWith("#"))text.Foreground=Ink((string)text.Tag);
  foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())RefreshText(child);
 }
 internal Func<string> ConnectionBlock;
 Action pendingSelection;
 internal void UseDirectRobot(int arm,string host,int type,string slotId,string start,string size){
  if(!initialized||busy&&!ready){pendingSelection=()=>UseDirectRobot(arm,host,type,slotId,start,size);return;}
  if(busy||active||Dirty()||!ready)return;
  if(SourceMode!=2){SourceMode=2;pb.SelectedIndex=2;}
  rb.SelectedIndex=arm;robot.Text=host;
  if(arm==2){model.SelectedIndex=type;board.Text=slotId;first.Text=start;amount.Text=size;advancedOpen=true;}
  Source();Say("已带入机器人参数，核对后点击「一键连接」。");
 }
 internal string FieldPlcStatus(MechMindExportTool.FieldProfile profile){
  var snap=rlSnapshot;
  if(!active||!ready||snap==null||snap.config==null)return "IO 总表未连接";
  var c=snap.config;
  bool station=profile.Adapter=="StationRobot";
  bool compatible=station?c.mode==1&&c.port==profile.Port.ToString()&&snap.device==profile.StationPlc+" · "+profile.StationType:
   c.mode==2&&c.brand==(profile.Adapter=="AB Logix"?0:1)&&c.plc==profile.Host&&
   c.slot==profile.Slot.ToString()&&c.di==profile.Inputs&&c.@do==profile.Outputs;
  if(compatible&&profile.Adapter=="Siemens S7")compatible=c.rack==profile.Rack.ToString()&&c.start==profile.Offset.ToString()&&c.length==profile.Count.ToString();
  if(!compatible)return "当前 IO 总表连接参数与所选配置不同";
  if(!embeddedShell.IsVisible&&!busy&&!polling&&!stopping&&
     (DateTime.UtcNow-rlReceived).TotalMilliseconds>=Math.Max(500,profile.PollMs))Poll();
  if(!snap.ready||!String.IsNullOrEmpty(snap.error)||snap.age<0)return "IO 无有效采样 · "+snap.error;
  var now=DateTime.UtcNow;
  double elapsed=Math.Max(0,(now-rlReceived).TotalMilliseconds)+snap.age;
  if(elapsed>=Math.Min(profile.FreshMs,3000))return "IO 采样已过期 · "+(int)elapsed+" ms";
  var rows=snap.rows==null?new string[0]:profile.Signals.Select(point=>{
   var found=snap.rows.Where(r=>r.dev=="PLC"&&String.Equals(r.addr,point.Address,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
   return point.Name+"="+(point.Type=="BOOL"&&point.Direction!="写"&&found.Length==1&&!found[0].reserved&&found[0].value.HasValue?(found[0].value.Value?"1":"0"):"未知");
  }).ToArray();
  return "IO 总表只读采样 · "+now.AddMilliseconds(-elapsed).ToLocalTime().ToString("HH:mm:ss.fff")+" · "+String.Join(" · ",rows);
 }
 internal void UseFieldPlcProfile(MechMindExportTool.FieldProfile profile){
  if(!initialized||!ready||busy||active||Dirty())throw new InvalidOperationException("请先断开 IO 总表并处理待保存的映射");
  var c=Current();
  if(profile.Adapter=="StationRobot"){
   c.mode=1;c.port=profile.Port.ToString();
  }else if(profile.Adapter=="AB Logix"||profile.Adapter=="Siemens S7"){
   c.mode=2;c.arm=1;c.brand=profile.Adapter=="AB Logix"?0:1;
   c.plc=profile.Host;c.slot=profile.Slot.ToString();
   c.di=profile.Inputs;c.@do=profile.Outputs;
   if(c.brand==1){c.rack=profile.Rack.ToString();c.start=profile.Offset.ToString();c.length=profile.Count.ToString();}
  }else throw new InvalidOperationException("此配置没有可复用的现场驱动");
  LoadConfig(c);
  Say("已带入只读采集参数，核对后可在 IO 总表手动连接。");
 }
 internal Grid Create(Window owner,bool testMode){
  w=owner;checking=testMode;Setup();return embeddedShell;
 }
 internal bool UsingHardware {get{return (active||busy);}}
#else
public partial class Tool {
#endif
 int requestedMode;
 int SourceMode {get{return scenario.SelectedIndex+1;}set{scenario.SelectedIndex=value-1;}}
 Window w; Grid root; StackPanel list; ScrollViewer scroll;
 TextBox plc,robot,search; ComboBox pb,rb,scenario;
 TextBlock status,count,feedback,empty,summary;Button connect,apply,auto,advanced,test,undo;
ComboBox model;TextBox board,first,amount;StackPanel rkLine,plcLine;Grid config;StackPanel extras;bool online,busy,loading,advancedOpen;int filter;DispatcherTimer timer;
 List<Button> filters=new List<Button>();
 string[] tabs={"全部","仅看变化","未命名","未映射"};
 static Brush Ink(string x){
#if IO_EMBEDDED
 if(GzcTheme.Dark){
  switch(x){
   case "#00795B":case "#13674F":case "#007A5C":return B("#76F6D0");
   case "#685134":case "#93521E":return B("#FFE6A6");
   case "#AD453F":case "#B53F30":return B("#FFB3AC");
   case "#135FB8":return B("#FFFFFF");
   default:return B("#E1F0FF");
  }
 }
#endif
 return B(x);
 }
 static Brush B(string x){return new SolidColorBrush((Color)ColorConverter.ConvertFromString(x));}
 static Thickness M(double l=0,double t=0,double r=0,double b=0){return new Thickness(l,t,r,b);}
 TextBlock T(string s,double size=14,string color="#213958",bool strong=false){return new TextBlock{Text=s,FontSize=size,Tag=color,Foreground=Ink(color),FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};}
 Button Btn(string name,Action act,bool primary=false,double width=0){
 var b=new Button{Content=name,Height=38,Padding=M(13,5,13,5),VerticalAlignment=VerticalAlignment.Center,Cursor=Cursors.Hand};
 if(width>0)b.Width=width;if(primary){b.Background=B("#236FC6");b.Foreground=Brushes.White;}
 b.Click+=(s,e)=>act();return b;}
 TextBox Box(string value,double width=0){var t=new TextBox{Text=value,Height=38,VerticalContentAlignment=VerticalAlignment.Center,Padding=M(10,4,10,4),FontSize=14};if(width>0)t.Width=width;return t;}
 ComboBox Pick(string[] values,int n=0,double width=0){var c=new ComboBox{Tag="GlassSelect",ItemsSource=values,SelectedIndex=n,Height=38,Padding=M(10,4,9,4),VerticalContentAlignment=VerticalAlignment.Center,MaxDropDownHeight=265,FontSize=14};if(width>0)c.Width=width;return c;}
 Grid GridOf(params double[] cols){var g=new Grid();foreach(var v in cols)g.ColumnDefinitions.Add(new ColumnDefinition{Width=v<0?new GridLength(-v,GridUnitType.Star):v==0?GridLength.Auto:new GridLength(v)});return g;}
 void Put(Grid g,UIElement el,int col,int row=0){Grid.SetColumn(el,col);Grid.SetRow(el,row);g.Children.Add(el);}
 void Rows(Grid g,params double[] hs){foreach(double v in hs)g.RowDefinitions.Add(new RowDefinition{Height=v<0?new GridLength(1,GridUnitType.Star):v==0?GridLength.Auto:new GridLength(v)});}
 StackPanel H(params UIElement[] children){var p=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};foreach(var el in children)p.Children.Add(el);return p;}
 Border Panel(UIElement el,double pad=16){return new Border{Child=el,Padding=new Thickness(pad),Background=Brushes.White,BorderBrush=B("#DDE5EF"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(16)};}
 Border Tag(TextBlock text,string fill){return new Border{Child=text,Background=B(fill),Padding=M(11,5,11,5),CornerRadius=new CornerRadius(14),VerticalAlignment=VerticalAlignment.Center};}
 void Setup(){
#if IO_EMBEDDED
 root=GridOf(-1);Rows(root,52,0,10,-1);
 embeddedShell=GridOf(-1);embeddedShell.Children.Add(root);
#else
 var app=Application.Current;
 using(var stream=typeof(Tool).Assembly.GetManifestResourceStream("shell.xaml"))w=(Window)XamlReader.Load(stream);
 w.Title="MECH-GZC · IO 总表 · 独立版 v1.2";w.MinWidth=940;w.MinHeight=625;w.Width=Math.Max(940,Math.Min(1280,SystemParameters.WorkArea.Width*.94));w.Height=Math.Max(625,Math.Min(850,SystemParameters.WorkArea.Height*.93));
 RegisterThemePalette();app.Resources.MergedDictionaries.Add(w.Resources);
 GzcGlass.Configure(true,true,true,.45,true);GzcTheme.Apply(false,true);
 var r=app.Resources;r["Gzc.ButtonSkin"]="soft";r["Gzc.PanelRadius"]=new CornerRadius(14);r["Gzc.TileRadius"]=new CornerRadius(16);r["Gzc.GlassRimOpacity"]=.85;r["Gzc.PanelPadding"]=new Thickness(17);r["Gzc.ButtonPadding"]=new Thickness(12,8,12,8);r["Gzc.HoverStrength"]=.56;r["Gzc.StationActionHeight"]=38.0;r["Gzc.InputRadius"]=new CornerRadius(10);r["Gzc.PictureAvailable"]=false;
 w.SetResourceReference(GzcAppearance.SkinProperty,"Gzc.ButtonSkin");w.SetResourceReference(GzcTheme.MotionEnabledProperty,"Gzc.MotionEnabled");
 EventManager.RegisterClassHandler(typeof(FrameworkElement),FrameworkElement.LoadedEvent,new RoutedEventHandler((s,e)=>{var el=s as FrameworkElement;if(el!=null)GzcTheme.ApplyElement(el);}),true);
 GzcDesktopGlass.Apply(w);
 w.Loaded+=(s,e)=>{foreach(var el in root.Children.OfType<Border>()){el.Background=Brushes.White;el.BorderBrush=B("#DDE5EF");GzcGlass.ApplyElement(el);}};root=GridOf(-1);root.Margin=M(22,12,22,17);Rows(root,59,0,13,-1);
 var shell=new Grid{Background=B("#46EFF6FF")};shell.Children.Add(root);w.Content=shell;
#endif
 var head=GridOf(0,0,-1,0,0);
 var title=T("IO 总表",25,"#152F51",true);title.Margin=M(0,0,15,0);Put(head,title,0);

 engine=T("后台启动中",12,"#175C95",true);Put(head,Tag(engine,"#BDE2F2FF"),1);
 rpcBtn=Btn("RPC 联调",OpenRpc);rpcBtn.Margin=M(15,0,0,0);rpcBtn.HorizontalAlignment=HorizontalAlignment.Left;Put(head,rpcBtn,2);
#if IO_EMBEDDED
 title.Visibility=Visibility.Collapsed;
 var stop=Btn("停止后台",Stop);stop.Margin=M(10,0,0,0);
#else
 var stop=Btn("停止后台并退出",Stop);stop.Margin=M(10);
#endif
 Put(head,stop,4);
 scenario=Pick(new[]{"StationRobot","设备直连"},0,160);
#if !IO_EMBEDDED
 Put(head,H(T("数据来源　",13),scenario),3);
#endif
 Put(root,head,0);
 config=GridOf(-1);Rows(config,31,52,0);
 var top=GridOf(0,0,-1,0);Put(top,T("设备连接",17,"#173652",true),0);status=T("●  未连接",13,"#607790");status.Margin=M(16);Put(top,status,1);advanced=Btn("高级参数  ﹀",ToggleAdvanced);advanced.Height=31;Put(top,advanced,3);Put(config,top,0);

 line=GridOf(45,-1,9,-1.4,24,61,-1,9,-1.4,22,132);
 pb=Pick(new[]{"AB","西门子","不连接"});rb=Pick(new[]{"安川","不连接","珞石"},2);
 plc=Box("");robot=Box("");connect=Btn("一键连接",Connect,true,132);
 Put(line,T("PLC",14,"#365475",true),0);Put(line,pb,1);Put(line,plc,3);Put(line,T("机器人",14,"#365475",true),5);Put(line,rb,6);Put(line,robot,8);Put(line,connect,10);Put(config,line,0,1);
 extras=new StackPanel();Put(config,extras,0,2);extras.Visibility=Visibility.Collapsed;extras.Margin=M(0,6,0,2);

 local=GridOf(174,90,-1,132);
 port=Box("8088");Put(local,T("本机 StationRobot 端口"),0);Put(local,port,1);Put(local,T("　读取主控缓存，自动识别 PLC 和地址",13,"#41607B"),2);
 Put(config,local,0,1);
 di=Box("Mmind_DI",126);dout=Box("Mmind_DO",126);slot=Box("0",53);rack=Box("0",53);offset=Box("0",62);length=Box("256",66);
 din=T("输入标签  ");don=T("   输出标签  ");other=H(T("   机架  "),rack,T("   起始字节  "),offset,T("   点数  "),length);
 slotBox=H(T("   插槽  "),slot);plcLine=H(din,di,don,dout,slotBox,other);extras.Children.Add(plcLine);
 model=Pick(new[]{"工业 6 轴","xMate 6 轴","xMate ER Pro 7 轴","xMate CR 5 轴","PCB 3 轴","PCB 4 轴"},0,178);
 board=Box("0",65);first=Box("0",70);amount=Box("4",65);
 rkLine=H(T("珞石机型  "),model,T("    IO 板号  "),board,T("    起始端口  "),first,T("    每方向点数  "),amount,T("   DI / DO",13,"#466B93"));rkLine.Margin=M(0,6,0,0);extras.Children.Add(rkLine);
 var card=Panel(config);card.Padding=M(20,12,20,9);Put(root,card,0,1);
 var table=GridOf(-1);Rows(table,56,36,-1,0,0,52);
 var bar=GridOf(0,0,-1,0);var group=H();
 for(int i=0;i<4;i++){int j=i;var btn=Btn(tabs[i],()=>{filter=j;page=0;Render();});btn.Margin=M(0,0,6,0);filters.Add(btn);group.Children.Add(btn);}
 Put(bar,group,0);count=T("",13,"#476483");count.Margin=M(8);Put(bar,count,1);
 search=Box("",183);search.ToolTip="查找设备、地址、备注或 逻辑点号";search.TextChanged+=(s,e)=>{page=0;Render();};
 var searchBox=GridOf(-1);var hint=T("搜索名称 / 地址",13,"#748BA5");hint.Margin=M(12);hint.IsHitTestVisible=false;search.TextChanged+=(s,e)=>hint.Visibility=search.Text.Length==0?Visibility.Visible:Visibility.Hidden;
 Put(searchBox,search,0);Put(searchBox,hint,0);Put(bar,searchBox,3);Put(table,bar,0);
 var header=Cols();string[] names={"状态","设备","通信地址","信号名称","逻辑点号","变化次数"};
 for(int i=0;i<names.Length;i++)Put(header,T(names[i],13,"#426084",true),i);
 header.Margin=M(16,0,35,0);Put(table,new Border{Background=B("#92D5E6FC"),CornerRadius=new CornerRadius(9),Child=header},0,1);
 list=new StackPanel();scroll=new ScrollViewer{Content=list,VerticalScrollBarVisibility=ScrollBarVisibility.Visible,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
 Put(table,scroll,0,2);empty=T("",15,"#536D8C");empty.HorizontalAlignment=HorizontalAlignment.Center;Put(table,empty,0,2);

 var tools=GridOf(0,0,0,-1,0);
 var import=Btn("导入",Import);import.Height=34;import.Margin=M(0,0,8,0);auto=Btn("自动分配",Fill);undo=Btn("恢复已存",Revert);test=Btn("导出点表",Export);
 var buttons=H(auto,undo,import,test);foreach(var b in new[]{auto,undo,test}){b.Margin=M(0,0,8,0);b.Height=34;}
 Put(tools,buttons,0);
 summary=T("",13,"#365676");summary.Margin=M(8);Put(tools,summary,3);
 prev=Btn("上一页",()=>{page--;Render();scroll.ScrollToTop();});next=Btn("下一页",()=>{page++;Render();scroll.ScrollToTop();});prev.Height=next.Height=33;pages=T("",13);
 Put(tools,H(prev,pages,next),4);tools.Margin=M(0,6,0,6);Put(table,tools,0,3);
#if IO_EMBEDDED
 headings=header;actionsRow=tools;SetUpGroup(table);
#endif
 var foot=GridOf(-1,0);feedback=T("",13,"#365475");feedback.TextWrapping=TextWrapping.Wrap;feedback.Margin=M(0,0,12);Put(foot,feedback,0);
 apply=Btn("应用配置",Apply,true,132);Put(foot,apply,1);Put(table,new Border{BorderBrush=B("#5587A5C4"),BorderThickness=M(0,1),Child=foot},0,5);
 var tableCard=Panel(table);tableCard.Padding=M(18,0,18,2);Put(root,tableCard,0,3);

 timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(550)};timer.Tick+=(s,e)=>Poll();
 scenario.SelectionChanged+=(s,e)=>{if(!loading){Clear();Source();Say(SourceMode==1?"只读取本机服务的 PLC 缓存。端口通常为 8088 或 8089。":"仅执行读取，不发送心跳。请在高级参数核实标签或数据块。");}};pb.SelectionChanged+=(s,e)=>{if(!loading){di.Text=pb.SelectedIndex==1?"124":"Mmind_DI";dout.Text=pb.SelectedIndex==1?"125":"Mmind_DO";slot.Text=pb.SelectedIndex==1?"1":"0";Source();}};
 rb.SelectionChanged+=(s,e)=>{if(!loading&&rb.SelectedIndex==2)advancedOpen=true;Source();};
 w.Closing+=(s,e)=>{if(!stopping&&Dirty()&&!Confirm("还有未保存的点表编辑，确定放弃吗？"))e.Cancel=true;};
 di.ToolTip=dout.ToolTip="AB 可填多个数组标签，以英文逗号分隔。西门子填写数据块号。";
 w.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape&&overlay!=null&&overlay.IsVisible){Hide();e.Handled=true;}};
#if IO_EMBEDDED
 embeddedShell.IsVisibleChanged+=async(s,e)=>{
  if(!embeddedShell.IsVisible){timer.Stop();Hide();return;}
  if(!initialized){initialized=true;RefreshText(root);Source();await Boot();}
  else if(ready){Poll();timer.Start();}
 };
 w.Closed+=(s,e)=>{timer.Stop();stopping=true;};
#else
 w.Loaded+=async(s,e)=>{Source();await Boot();};
#endif
 }
 Grid Cols(){var g=GridOf(71,78,-1.08,-1.22,151,83);g.Margin=M(16,0,18,0);return g;}
 void Say(string text,bool err=false){feedback.Text=text;feedback.ToolTip=text;feedback.Foreground=Ink(err?"#B53F30":"#335778");}

 void Shot(string path){w.UpdateLayout();var b=new RenderTargetBitmap((int)w.ActualWidth,(int)w.ActualHeight,96,96,PixelFormats.Pbgra32);b.Render(w);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(b));using(var f=File.Create(path+".png"))enc.Save(f);}
Grid line,local;StackPanel slotBox,other;TextBox di,dout,slot,rack,offset,length,port;TextBlock din,don,engine,pages;Button prev,next;
bool checking,stopping,active,ready,polling;int page,seq,rev;string key="",lastError="";
string home{get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MECH-GZC-IO-12",checking?"test":"data");}}
const int per=20;
public class Endpoint{public int port;public string token;}
public class Config{public int mode,brand,arm,model;public string board,first,amount;public string plc,robot,port,slot,rack,di,@do,start,length;}
public class Data{public double[] axes_deg,rl_trace;public double? rl_elapsed;public bool ok,ready,active;public string error,device,key;public int rev,age,rpc,hub_port;public string hub;public bool?[] digital_out_bits;public Config config;public Item[] rows;}
public class Item{public string id,dev,dir,addr,name;public int bit,point,changes,rank;public bool reserved;public bool? value;
[ScriptIgnore]public string original;[ScriptIgnore]public int prior;}
class View{public Item item;public TextBlock state,hits;public Border frame;}
List<View> drawn=new List<View>();List<Item> items=new List<Item>();
static JavaScriptSerializer Json(){return new JavaScriptSerializer{MaxJsonLength=12000000};}
Data Call(string action,object input){
 var ep=Json().Deserialize<Endpoint>(File.ReadAllText(Path.Combine(home,"endpoint.json")));
 var req=(HttpWebRequest)WebRequest.Create("http://127.0.0.1:"+ep.port+"/"+action);req.Proxy=null;req.AllowAutoRedirect=false;req.Timeout=req.ReadWriteTimeout=7500;req.Method="POST";req.KeepAlive=false;
 req.Headers["Authorization"]="Bearer "+ep.token;req.ContentType="application/json";req.ServicePoint.Expect100Continue=false;
 byte[] bytes=Encoding.UTF8.GetBytes(Json().Serialize(input));req.ContentLength=bytes.Length;using(var f=req.GetRequestStream())f.Write(bytes,0,bytes.Length);
 using(var r=req.GetResponse())using(var sr=new StreamReader(r.GetResponseStream(),Encoding.UTF8)){
 var d=Json().Deserialize<Data>(sr.ReadToEnd());if(!d.ok)throw new InvalidOperationException(d.error);return d;}}
async Task Boot(){
 busy=true;Source();
 try{
 await Task.Run(()=>{try{Call("ping",new{});return;}catch{}
#if IO_EMBEDDED
 string dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"IO总表","runtime");
#else
 string dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"runtime");
#endif
 Process.Start(new ProcessStartInfo(Path.Combine(dir,"pythonw.exe"),"-B -X utf8 service.py"+(checking?" --test":"")){WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true});
 for(int i=0;i<50;i++){Thread.Sleep(100);try{Call("ping",new{});return;}catch{}}
 throw new Exception("后台未启动，请确认 runtime 文件夹与程序位于同一目录。");});
 var d=await Task.Run(()=>Call("snapshot",new{}));LoadConfig(d.config);busy=false;ready=true;
 if(!d.active&&requestedMode>0)SourceMode=requestedMode;
 requestedMode=0;Update(d,true);
 Say(d.active?"已接回后台会话，关闭窗口后继续采集。":"选择数据来源，点击「一键连接」即可查看点位。");timer.Start();
#if IO_EMBEDDED
 if(pendingSelection!=null){var pending=pendingSelection;pendingSelection=null;pending();}
 if(!embeddedShell.IsVisible)timer.Stop();
#else
 if(checking)Check();
#endif
 }catch(Exception e){busy=false;ready=false;engine.Text="后台离线";Say(e.GetBaseException().Message,true);Source();}}
void LoadConfig(Config c){
 if(c==null||c.mode<1||c.mode>2)throw new InvalidOperationException("请停止旧版 IO 后台后重启。");
 loading=true;SourceMode=c.mode;pb.SelectedIndex=c.brand;rb.SelectedIndex=c.arm;model.SelectedIndex=c.model;board.Text=c.board??"0";first.Text=c.first??"0";amount.Text=c.amount??"4";plc.Text=c.plc;robot.Text=c.robot;di.Text=c.di;dout.Text=c.@do;slot.Text=c.slot;rack.Text=c.rack;offset.Text=c.start;length.Text=c.length;port.Text=c.port;loading=false;Source();}
Config Current(){return new Config{mode=SourceMode,brand=pb.SelectedIndex,arm=rb.SelectedIndex,model=model.SelectedIndex,board=board.Text.Trim(),first=first.Text.Trim(),amount=amount.Text.Trim(),plc=SourceMode==2&&pb.SelectedIndex!=2?plc.Text.Trim():"",robot=SourceMode==2&&rb.SelectedIndex!=1?robot.Text.Trim():"",port=port.Text.Trim(),slot=slot.Text.Trim(),rack=rack.Text.Trim(),di=di.Text.Trim(),@do=dout.Text.Trim(),start=offset.Text.Trim(),length=length.Text.Trim()};}
void ToggleAdvanced(){advancedOpen=!advancedOpen;Source();}
void Source(){
 if(loading)return;rpcBtn.IsEnabled=ready&&!busy;bool direct=SourceMode==2,host=SourceMode==1,s7=pb.SelectedIndex==1;
 line.Visibility=host?Visibility.Collapsed:Visibility.Visible;local.Visibility=host?Visibility.Visible:Visibility.Collapsed;
 Grid parent=host?local:line;if(connect.Parent!=parent){((Grid)connect.Parent).Children.Remove(connect);Put(parent,connect,host?3:10);}
 scenario.IsEnabled=!active&&!busy;pb.IsEnabled=direct&&!active&&!busy;rb.IsEnabled=!host&&!active&&!busy;plc.IsEnabled=pb.IsEnabled&&pb.SelectedIndex!=2;robot.IsEnabled=rb.IsEnabled&&rb.SelectedIndex!=1;port.IsEnabled=!active&&!busy;
 bool rk=rb.SelectedIndex==2;rkLine.Visibility=rk?Visibility.Visible:Visibility.Collapsed;plcLine.Visibility=pb.SelectedIndex==2?Visibility.Collapsed:Visibility.Visible;
 amount.IsEnabled=model.IsEnabled=direct;
 advanced.Visibility=!host&&(pb.SelectedIndex!=2||rk)?Visibility.Visible:Visibility.Collapsed;advanced.Content=advancedOpen?"收起参数  ︿":"高级参数  ﹀";
 extras.Visibility=advancedOpen&&advanced.Visibility==Visibility.Visible?Visibility.Visible:Visibility.Collapsed;
 slotBox.Visibility=direct?Visibility.Visible:Visibility.Collapsed;extras.IsEnabled=!active&&!busy;other.Visibility=s7?Visibility.Visible:Visibility.Collapsed;din.Text=s7?"DI 数据块  ":"输入标签  ";don.Text=s7?"   DO 数据块  ":"   输出标签  ";di.Width=dout.Width=s7?70:135;
 connect.Content=!ready?"启动后台":active?"断开":"一键连接";connect.IsEnabled=!busy;
 connect.Background=B(active?"#E7F1FD":"#236FC6");connect.Foreground=B(active?"#225C9D":"#FFFFFF");
 apply.IsEnabled=online&&!busy&&!published;apply.ToolTip="保存到独立后台，供本地映射使用，不修改 Viz 工程";test.IsEnabled=items.Count>0&&online;undo.IsEnabled=auto.IsEnabled=online&&!busy;
 list.IsEnabled=online&&!busy&&!published;auto.IsEnabled=undo.IsEnabled=online&&!busy&&!published;empty.Text=direct?"填写设备 IP 后连接，支持单独读取 PLC 或机器人":host?"启动本机 StationRobot 后，点击一键连接":"点击「一键连接」体验信号变化、命名与映射";if(items.Count==0)empty.Visibility=Visibility.Visible;
#if IO_EMBEDDED
 if(NavigationChanged!=null)NavigationChanged();
 RefreshGroup();
#endif
 }
bool Dirty(){return items.Any(r=>r.name!=r.original||r.point!=r.prior);}
bool Confirm(string msg){return MessageBox.Show(w,msg,"MECH-GZC IO",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;}
void Clear(){
#if IO_EMBEDDED
 selectedGroup.Clear();
#endif
 items.Clear();key="";lastError="";page=filter=0;search.Clear();Render();}
async void Connect(){
 if(busy)return;if(!ready){requestedMode=SourceMode;await Boot();return;}
 if(Dirty()&&!Confirm("尚有未应用的修改，确定放弃并切换连接吗？"))return;
 var c=Current();if(!active&&c.mode!=1&&c.arm==2){int b,f,n;if(!int.TryParse(c.board,out b)||b<0||b>65535||!int.TryParse(c.first,out f)||f<0||f>65535||!int.TryParse(c.amount,out n)||n<1||n>128||f+n>65536){advancedOpen=true;Source();Say("请核对珞石板号、起始端口和每方向点数（1 至 128）。",true);return;}}
 if(!active&&c.mode==1&&(String.IsNullOrWhiteSpace(c.port)||!c.port.All(Char.IsDigit)||c.port.Length>5||int.Parse(c.port)<1||int.Parse(c.port)>65535)){Say("请输入有效的本机服务端口。",true);return;}if(!active&&c.mode==2){
 IPAddress ip;if(c.brand==2&&c.arm==1){Say("请至少选择一台设备。",true);return;}
 if(c.brand!=2&&!IPAddress.TryParse(c.plc,out ip)){Say("请输入 PLC 的 IPv4 地址；只读机器人时将 PLC 设为「不连接」。",true);return;}
 if(c.arm!=1&&!IPAddress.TryParse(c.robot,out ip)){Say("请输入机器人 IPv4 地址。",true);return;}
 if(c.plc==c.robot){Say("PLC 和机器人地址不能相同。",true);return;}}
#if IO_EMBEDDED
 if(!active){string why=ConnectionBlock();if(why!=null){Say(why,true);return;}}
#endif
 bool disconnect=active;
 await Send(disconnect?"disconnect":"connect",new{config=c},disconnect?"已断开，后台待命。":"正在等待第一帧有效读数…");
}
async Task Send(string op,object arg,string text){
 busy=true;seq++;Source();
 try{var d=await Task.Run(()=>Call(op,arg));if(op=="connect")Clear();if(op=="disconnect")Revert();busy=false;Update(d,true);if(String.IsNullOrEmpty(d.error))Say(text);}
 catch(Exception e){busy=false;Source();Say(e.GetBaseException().Message,true);}
}
async void Poll(){if(busy||polling||stopping)return;int version=seq;polling=true;
 try{var d=await Task.Run(()=>Call("snapshot",new{}));if(version==seq&&!stopping)Update(d,false);}
 catch(Exception e){if(version==seq&&!stopping){online=active=ready=false;timer.Stop();engine.Text="后台离线";status.Text="●  读数无效";Source();Paint();Say("未收到后台响应，请重新启动后台。"+e.GetBaseException().Message,true);}}
 finally{polling=false;}}
void Update(Data d,bool force){
#if IO_EMBEDDED
 if(rlSnapshot!=null&&(!d.ready||rlSnapshot.key!=d.key)){rlCurrentStep=0;rlBaseline.Clear();}
 rlSnapshot=d;rlReceived=DateTime.UtcNow;
#endif
 bool switched=active!=d.active||online!=d.ready;
 bool arrived=!online&&d.ready;
 online=d.ready;active=d.active;rpcPort=d.rpc;if(d.hub_port>0)hubPortText=d.hub_port.ToString();published=!String.IsNullOrEmpty(d.hub);rpcBtn.Content=published?"Hub · "+d.hub:"RPC 联调";
 if(!online&&overlay!=null&&!rpcOpen)Hide();
#if IO_EMBEDDED
 if(!active&&Grouping&&switched)Group(false);
 if(d.key!=key||d.rev!=rev)selectedGroup.Clear();
#endif
 engine.Text="●  后台运行中";
 status.Text=online?"●  "+d.device+"   ·   "+d.age+" ms 前采样":active?"●  连接中…":"●  未连接";
 status.Foreground=Ink(online?"#00795B":"#4E6788");
 if(d.error!=""&&d.error!=lastError)Say(d.error,true);lastError=d.error;
 if(d.ready&&(force||key!=d.key||rev!=d.rev||items.Count!=d.rows.Length)){
 items=d.rows.ToList();key=d.key;rev=d.rev;
 foreach(var item in items){item.original=item.name;item.prior=item.point;}
 if(arrived) {bool fresh=rev==0&&items.All(r=>r.point<0);if(fresh)Recommend();Say("已读取 "+items.Count+" 个点。点击通信地址或逻辑点号调整绑定。"+(fresh?"确认后点击「应用配置」。":"已加载本地点表，关闭窗口后后台继续采集。"));}
 Render();
 }else if(d.ready){
 bool changed=false;
 for(int i=0;i<items.Count;i++){var a=items[i];var b=d.rows[i];if(a.rank!=b.rank)changed=true;a.rank=b.rank;a.value=b.value;a.changes=b.changes;}
 if(changed&&overlay==null&&!list.IsKeyboardFocusWithin&&!list.IsMouseOver&&page==0&&scroll.VerticalOffset<1)Render();else Paint();
 }else{Paint();}
 if(switched||force)Source();
#if IO_EMBEDDED
 if(arrived&&Grouping&&Dirty())Say("自动分配的点号待确认，请先在总表应用配置。");
#endif
}
#if IO_EMBEDDED
async void Stop(){
 if(busy||!ready||!Confirm("停止 IO 总表后台？未应用的修改会丢失。"))return;
 busy=true;seq++;timer.Stop();Source();
 try{
  await Task.Run(()=>Call("stop",new{}));
  active=online=ready=published=false;Clear();engine.Text="后台已停止";status.Text="未连接";Hide();Say("点击「启动后台」可重新使用。");
 }catch(Exception e){timer.Start();Say(e.GetBaseException().Message,true);}
 finally{busy=false;Source();}
}
#else
async void Stop(){
 if(busy)return;if(!Confirm("停止本机 IO 后台并退出？未应用的修改会丢失。"))return;stopping=true;timer.Stop();try{await Task.Run(()=>Call("stop",new{}));w.Close();}catch(Exception e){stopping=false;timer.Start();Say(e.GetBaseException().Message,true);}}
#endif

bool Match(Item r){
 string find=search.Text.Trim();
 return (filter==0||filter==1&&r.changes>0||filter==2&&String.IsNullOrWhiteSpace(r.name)||filter==3&&!r.reserved&&r.point<0)
 &&(r.name+" "+r.dev+" "+r.addr+" "+r.dir+" "+(r.point<0?"":r.point.ToString())).IndexOf(find,StringComparison.OrdinalIgnoreCase)>=0;}
 void Stats(){summary.Text="已映射 "+items.Count(a=>a.point>=0)+"　·　待分配 "+items.Count(a=>!a.reserved&&a.point<0)+(Dirty()?"　·　待保存":"");}
 void Paint(){
#if IO_EMBEDDED
 if(Grouping)RefreshGroup();
#endif
 int rank=items.Count>0?items.Max(a=>a.rank):0;
 foreach(var v in drawn){var r=v.item;
 v.state.Text=!online?"—":r.value==true?"●   1":"○   0";v.state.Foreground=Ink(!online?"#7387A2":r.value==true?"#007A5C":"#59708C");
 v.hits.Text=r.changes.ToString();
#if IO_EMBEDDED
 if(cards||Grouping)v.hits.Text="变化 "+r.changes;
 int initial;
 if(online&&rlCurrentStep>0&&r.dev=="机器人"&&r.id!=null&&rlBaseline.TryGetValue(r.id,out initial)){
  bool bound=(r.name??"").Contains("["+rlCurrentStep+"]");
  if(bound||r.changes>initial){
   v.hits.Text=(bound?"关联 ":"变化 ")+r.changes;
   v.frame.Background=B(GzcTheme.Dark?"#754A72BF":"#523885ED");
   continue;
  }
 }
#endif
v.frame.Background=online&&rank>0&&r.rank==rank?B(GzcTheme.Dark?"#70207870":"#584FDCC4"):r.reserved?B(GzcTheme.Dark?"#614E3814":"#51FFE5A0"):Brushes.Transparent;}}
 void Render(){
 if(loading)return;
 for(int k=0;k<filters.Count;k++){filters[k].Background=B(GzcTheme.Dark?(filter==k?"#246AA6":"#222B435E"):(filter==k?"#D0E6FF":"#50FFFFFF"));filters[k].Foreground=Ink(filter==k?"#135FB8":"#3E5877");filters[k].FontWeight=filter==k?FontWeights.Bold:FontWeights.Normal;}
 var result=items.Where(Match).OrderByDescending(r=>r.rank).ToList();
#if IO_EMBEDDED
 if(Grouping)result=items.Where(Match).OrderByDescending(r=>r.dir=="DO"&&!r.reserved&&r.point>=0).ThenBy(r=>r.point).ToList();
#endif
 int n=result.Count;
 int total=Math.Max(1,(n+per-1)/per);page=Math.Max(0,Math.Min(total-1,page));
 pages.Text="   "+(page+1)+" / "+total+"   ";prev.IsEnabled=page>0;next.IsEnabled=page<total-1;
 count.Text=n+" 个点";empty.Text=items.Count==0?"等待连接":"没有符合条件的点位";empty.Visibility=n==0?Visibility.Visible:Visibility.Collapsed;
 list.Children.Clear();drawn.Clear();
#if IO_EMBEDDED
 bool tiles=Grouping||cards;
 ((Border)headings.Parent).Visibility=tiles?Visibility.Collapsed:Visibility.Visible;
 Grid.SetRow(scroll,tiles?1:2);Grid.SetRowSpan(scroll,tiles?2:1);
 if(tiles){RenderTiles(result.Skip(page*per).Take(per));Stats();Paint();return;}
#endif
 foreach(var r in result.Skip(page*per).Take(per)){
 var g=Cols();g.Height=49;var a=T("",14,"#476486",true);Put(g,a,0);
 Put(g,T(r.dev,14,"#294968",true),1);if(r.reserved)Put(g,T(r.addr,14,"#685134"),2);
 else Put(g,Choice(r.addr,()=>PickAddress(r)),2);
 var name=Box(r.name);name.Margin=M(0,0,22,0);name.Height=35;name.MaxLength=80;name.IsReadOnly=r.reserved;
 name.TextChanged+=(s,e)=>{r.name=name.Text;Stats();};Put(g,name,3);
 if(r.reserved)Put(g,T("系统占用",13,"#93521E",true),4);
 else{
 Put(g,Choice(r.point<0?"未映射":r.dir+" "+r.point,()=>PickPoint(r)),4);}
 var hits=T("0",13,"#53718F");hits.Margin=M(20);Put(g,hits,5);
 var frame=new Border{Child=g,BorderBrush=B("#3384A1C4"),BorderThickness=M(0,0,0,1),CornerRadius=new CornerRadius(7)};
 drawn.Add(new View{item=r,state=a,hits=hits,frame=frame});list.Children.Add(frame);}
 Stats();Paint();}
 void Recommend(){
 foreach(var kind in new[]{"DI","DO"}){
 var group=items.Where(a=>a.dir==kind).OrderByDescending(a=>a.dev=="机器人").ToArray();
 var used=new HashSet<int>(group.Where(a=>a.point>=0).Select(a=>a.point));
 int shift=group.Count(a=>a.dev=="机器人");
 foreach(var a in group.Where(x=>!x.reserved&&x.point<0)){
 int v=a.bit+(a.dev=="机器人"?0:shift);
 if(v<4096&&used.Add(v))a.point=v;}}}
 void Fill(){Recommend();Render();Say("按设备顺序推荐空闲点号。超出本地点表范围或冲突的点保留未映射。");}
 void Revert(){foreach(var a in items){a.point=a.prior;a.name=a.original;}Render();Say("已恢复上次保存的点表。");}
 async void Apply(){
 if(!online||busy)return;
 var dup=items.Where(a=>a.point>=0).GroupBy(a=>a.dir+a.point).FirstOrDefault(g=>g.Count()>1);
 if(dup!=null){filter=0;search.Text=dup.First().dir+" "+dup.First().point;page=0;Render();Say(dup.Key+" 重复："+String.Join("、",dup.Select(x=>x.addr))+"。请改号后重试。",true);return;}
 await Send("save",new{key=key,rev=rev,rows=items.Select(a=>new{a.id,a.point,a.name}).ToArray()},"点表已生效，可在「RPC 联调」核对读回。未改动 Viz 工程。");}
 public class Sheet{public string format,station;public Item[] points;}
 void Import(){
 if(busy||published){Say("请先注销 Hub 再修改点表。",true);return;}if(!online){Say("请先连接，核对当前工作站后再导入。",true);return;}
 var dialog=new Microsoft.Win32.OpenFileDialog{Filter="GZC IO 本地点表|*.json"};
 if(dialog.ShowDialog(w)!=true)return;
 try{var sheet=Json().Deserialize<Sheet>(File.ReadAllText(dialog.FileName));
 if(sheet==null||sheet.format!="GZC-IO-1"||sheet.station!=key||sheet.points==null||sheet.points.Length!=items.Count)throw new Exception("点表与当前工作站不一致。");
 var by=sheet.points.ToDictionary(a=>a.dev+"|"+a.dir+"|"+a.addr);
 foreach(var a in items){Item x;if(!by.TryGetValue(a.id,out x)||x.point< -1||x.point>4095||x.name==null||x.name.Length>80||a.reserved!=x.reserved)throw new Exception("点位或保留标记不匹配。");}
 if(Dirty()&&!Confirm("导入会替换当前未保存的编辑，继续吗？"))return;
 foreach(var a in items.Where(t=>!t.reserved)){a.name=by[a.id].name;a.point=by[a.id].point;}filter=0;search.Clear();Render();Say("已载入点表草稿，确认后点击应用配置。");}
 catch(Exception e){Say(e.Message,true);}}
 void Export(){
 var dialog=new Microsoft.Win32.SaveFileDialog{FileName="IO点表-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"),Filter="本地点表 JSON|*.json",DefaultExt=".json"};
 if(dialog.ShowDialog(w)==true)try{
 File.WriteAllText(dialog.FileName,Json().Serialize(new{format="GZC-IO-1",station=key,device=Current(),draft=Dirty(),points=items.Select(v=>new{v.dev,v.dir,v.addr,v.name,v.point,v.reserved})}),new UTF8Encoding(false));Say("已导出本地 JSON 点表。");}
 catch(Exception e){Say(e.Message,true);}}
 string hubPortText="5308"; Button rpcBtn; bool published,rpcOpen;int rpcPort;Border overlay;
Grid OverlayHost {get{
#if IO_EMBEDDED
 return embeddedShell;
#else
 return (Grid)w.Content;
#endif
}}
void Hide(){if(overlay!=null)OverlayHost.Children.Remove(overlay);overlay=null;rpcOpen=false;}
StackPanel Dialog(string title,string hint){
 Hide();var p=new StackPanel();var card=Panel(p,24);if(GzcTheme.Dark){card.Background=B("#20344C");card.BorderBrush=B("#6281A3");}card.Width=548;card.VerticalAlignment=VerticalAlignment.Center;card.HorizontalAlignment=HorizontalAlignment.Center;
 overlay=new Border{Background=B("#47223B61"),Child=card};OverlayHost.Children.Add(overlay);
 var row=GridOf(-1,0);Put(row,T(title,20,"#183960",true),0);Put(row,Btn("关闭",Hide),1);p.Children.Add(row);
 var sub=T(hint,14,"#486386");sub.Margin=M(0,12,0,16);sub.TextWrapping=TextWrapping.Wrap;p.Children.Add(sub);return p;
}
Button Choice(string text,Action a){
 var b=Btn("",a);b.Height=34;b.Margin=M(0,0,14,0);b.Padding=M(10,0,10,0);b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
 var g=GridOf(-1,17);var label=T(text,14);label.TextTrimming=TextTrimming.CharacterEllipsis;Put(g,label,0);Put(g,T("﹀",12,"#5680BD"),1);b.Content=g;b.ToolTip=text+" · 点击修改";return b;}
void Bind(Item r,Item other,bool confirmed=false){
 if(!items.Contains(r)||!items.Contains(other)||r.reserved||other.reserved||other.dir!=r.dir||r==other)return;
 if(!confirmed&&(other.point>=0||!String.IsNullOrEmpty(other.name))&&!Confirm("目标地址已有配置。交换 "+r.addr+" 与 "+other.addr+" 的名称和逻辑点号？"))return;
 var n=r.name;var pt=r.point;r.name=other.name;r.point=other.point;other.name=n;other.point=pt;Hide();Render();Say("信号已移至 "+other.dev+" "+other.addr+"，请应用配置。");}
void PickAddress(Item r){
 var p=Dialog("修改通信地址 · "+r.dir,"当前为 "+r.dev+" "+r.addr+"。搜索同方向的设备或地址（显示前 150 项），选择后将名称和逻辑点号一起移过去。");
 var q=Box("");p.Children.Add(q);var l=new ListBox{Height=220,Margin=M(0,12,0,16),FontSize=15,Background=B(GzcTheme.Dark?"#172D47":"#FFF3F8FF"),Foreground=Ink("#213958"),BorderThickness=new Thickness(0)};
 p.Children.Add(l);Action update=()=>{l.Items.Clear();foreach(var x in items.Where(i=>i.dir==r.dir&&!i.reserved&&i.id!=r.id)){
 var line=x.dev+"   "+x.addr+"      "+(x.point<0?"未映射":x.dir+" "+x.point)+"     "+x.name;
 if(line.IndexOf(q.Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0&&l.Items.Count<150)l.Items.Add(new ListBoxItem{Content=line,Tag=x,Padding=new Thickness(8)});}
 if(l.Items.Count>0)l.SelectedIndex=0;};update();q.TextChanged+=(s,e)=>update();
 Action go=()=>{if(l.SelectedItem!=null)Bind(r,(Item)((ListBoxItem)l.SelectedItem).Tag);};
 l.MouseDoubleClick+=(s,e)=>go();q.KeyDown+=(s,e)=>{if(e.Key==Key.Enter)go();};p.Children.Add(Btn("使用选中地址",go,true));q.Focus();}
void Assign(Item r,int point,bool confirmed=false){
 if(point< -1||point>4095||r.reserved)return;
 var other=items.FirstOrDefault(x=>point>=0&&x!=r&&x.dir==r.dir&&x.point==point&&!x.reserved);
 if(other!=null){if(!confirmed&&!Confirm(r.dir+" "+point+" 已分配给 "+other.dev+" "+other.addr+"，交换两行点号？"))return;other.point=r.point;}
 r.point=point;Hide();Render();Say("逻辑点号已调整，点击「应用配置」生效。");}
void PickPoint(Item r){
 var p=Dialog("修改逻辑点号 · "+r.dir,r.dev+"   "+r.addr+"    可填写 0 至 4095，同方向点号不能重复。");
 var q=Box(r.point<0?"":r.point.ToString(),182);var err=T("",13,"#AD453F");Action go=()=>{int i;if(!int.TryParse(q.Text,out i)||i<0||i>4095){err.Text="请输入 0 至 4095 的整数";return;}Assign(r,i);};
 q.KeyDown+=(s,e)=>{if(e.Key==Key.Enter)go();};p.Children.Add(H(q,Btn("确定",go,true),Btn("取消映射",()=>Assign(r,-1))));p.Children.Add(err);q.Focus();q.SelectAll();}
void OpenRpc(){
 bool valid=online&&!Dirty();
 var p=Dialog("RPC 联调",!online?"请先连接数据源。":Dirty()?"请先应用配置，联调使用已保存点表。":"真实数据只读。注册到本机 Hub 后，修改点表前请先注销。");
 rpcOpen=true;var ep=Box("127.0.0.1:"+rpcPort,245);ep.IsReadOnly=true;
 var info=T("",14,"#13674F");info.Margin=M(0,12,0,18);info.TextWrapping=TextWrapping.Wrap;
 p.Children.Add(H(ep,Btn("复制地址",()=>{try{Clipboard.SetText(ep.Text);info.Text="已复制地址";}catch{info.Text="请手动复制地址";}})));
 var vals=items.Where(i=>i.dir=="DO"&&!i.reserved&&i.point>=0).OrderBy(i=>i.point).ToArray();
 var choice=Pick(vals.Select(i=>"DO "+i.point+"   ·   "+i.dev+" "+i.addr).ToArray(),0,236);
 Func<Task> readBack=async ()=>{if(choice.SelectedIndex<0||!online)return;int pt=vals[choice.SelectedIndex].point;
 try{var d=await Task.Run(()=>{return Call("getDigitalIo",new{});});
 info.Text="DO "+pt+"    读回   "+(d.digital_out_bits[pt]==true?"1":"0");}catch(Exception e){info.Text=e.GetBaseException().Message;}};
 var actions=H(choice,Btn("读回",async()=>await readBack()));
 actions.IsEnabled=valid&&vals.Length>0;actions.Margin=M(0,12,0,0);p.Children.Add(actions);p.Children.Add(info);
 var portBox=Box(hubPortText,94);var name=Box(published?rpcBtn.Content.ToString().Substring(6):"gzc_io",170);
 p.Children.Add(T("本机 Hub 端口   /   服务名称",14,"#183960",true));
 portBox.IsEnabled=name.IsEnabled=!published;var hub=H(portBox,name,Btn(published?"注销服务":"注册服务",async()=>{bool remove=published;hubPortText=portBox.Text;Hide();await Send(remove?"unregister":"register",new{port=portBox.Text,name=name.Text,key=key,rev=rev},remove?"已注销服务":"已注册本机服务");},true));
 hub.IsEnabled=published||valid;hub.Margin=M(0,10,0,0);p.Children.Add(hub);
}

#if !IO_EMBEDDED
 async void Check(){
  await Task.Delay(400);Shot("running");
  File.WriteAllText("check.log",ready&&!active?"PASS idle":"Unexpected session");stopping=true;w.Close();
 }
 [System.Runtime.InteropServices.DllImport("user32.dll")]static extern bool SetForegroundWindow(IntPtr h);
 [System.Runtime.InteropServices.DllImport("user32.dll")]static extern bool ShowWindow(IntPtr h,int n);
 [System.Runtime.InteropServices.DllImport("user32.dll")]static extern bool IsIconic(IntPtr h);
 [STAThread]public static int Main(string[] args){
 bool check=args.Contains("--check");try{var app=new Application();var t=new Tool{checking=check};if(args.Contains("--stop")){t.Call("stop",new{});return 0;}
 bool owns;using(var m=new Mutex(true,"Local\\MechGzcIO12.UI"+(check?"test":""),out owns)){
 if(!owns){foreach(var p in Process.GetProcessesByName("MechGzcIO12"))if(p.MainWindowHandle!=IntPtr.Zero){if(IsIconic(p.MainWindowHandle))ShowWindow(p.MainWindowHandle,9);SetForegroundWindow(p.MainWindowHandle);break;}return 0;}
 t.Setup();return app.Run(t.w);}}
 catch(Exception e){if(check)File.WriteAllText("check.log",e.ToString());else MessageBox.Show(e.GetBaseException().Message,"IO 总表");return 1;}}
#endif
}}
