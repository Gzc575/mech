using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MechMindExportTool {
public partial class Tool {
 internal sealed class RunEvent {
  public long Sequence {get;set;}
  public string Utc {get;set;}
  public string Source {get;set;}
  public string Kind {get;set;}
  public string Message {get;set;}
  public string Context {get;set;}
  public string LocalTime {get{return DateTime.Parse(Utc,CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind).ToLocalTime().ToString("HH:mm:ss.fff");}}
 }
 internal sealed class RunJournal {
  readonly Queue<RunEvent> entries=new Queue<RunEvent>();
  readonly int capacity;
  long serial;
  public int Dropped {get;private set;}
  public RunJournal(int limit){capacity=limit;}
  static string Clip(string value,int limit){
   value=(value??"").Replace('\r',' ').Replace('\n',' ');
   return value.Length<=limit?value:value.Substring(0,limit)+"…";
  }
  public void Add(string source,string kind,string message,string context){
   lock(entries){
    if(entries.Count>=capacity){entries.Dequeue();Dropped++;}
    entries.Enqueue(new RunEvent{Sequence=++serial,Utc=DateTime.UtcNow.ToString("o",CultureInfo.InvariantCulture),
     Source=source,Kind=Clip(kind,64),Message=Clip(message,1024),Context=Clip(context,256)});
   }
  }
  public long Version {get{lock(entries)return serial;}}
  public RunEvent[] Snapshot(string source,string query){
   lock(entries)return entries.Where(x=>(source=="全部"||source==x.Source)&&
    (query.Length==0||(x.Kind+" "+x.Message+" "+x.Context).IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0)).ToArray();
  }
  public static void Export(string file,RunEvent[] rows){
   using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write))
   using(var output=new StreamWriter(stream,new UTF8Encoding(false)))
    foreach(var row in rows)output.WriteLine(Json.Write(row));
  }
  public void Clear(){lock(entries){entries.Clear();Dropped=0;serial++;}}
 }
 readonly RunJournal runJournal=new RunJournal(20000);
 Window runJournalWindow;
 void ShowRunJournal(){
  if(runJournalWindow!=null){runJournalWindow.Activate();return;}
  var body=new StackPanel();
  var actions=new WrapPanel();
  var source=new ComboBox{MinWidth=110,Tag="GlassSelect",ItemsSource=new[]{"全部","Vision","Viz","PLC","机器人","工作站 IO"},SelectedIndex=0};
  var search=new TextBox{Width=185,MaxLength=100,VerticalContentAlignment=VerticalAlignment.Center,ToolTip="搜索步骤、点位、请求号或错误"};
  actions.Children.Add(SizeStationAction(source));actions.Children.Add(SizeStationAction(search));
  body.Children.Add(actions);
  var info=SLText("");info.TextWrapping=TextWrapping.Wrap;body.Children.Add(info);
  var grid=new DataGrid{AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,CanUserSortColumns=false,
   Height=360,HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Single};
  Action<string,string,int> column=(title,field,width)=>grid.Columns.Add(new DataGridTextColumn{Header=title,
   Binding=new System.Windows.Data.Binding(field),Width=new DataGridLength(width)});
  column("序号","Sequence",62);column("接收时间","LocalTime",112);column("来源","Source",90);
  column("事件","Kind",120);column("内容","Message",330);column("关联信息","Context",230);
  body.Children.Add(grid);
  var detail=SLText("选择一条记录查看详情");detail.TextWrapping=TextWrapping.Wrap;
  body.Children.Add(new ScrollViewer{Content=detail,MaxHeight=90,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
  grid.SelectionChanged+=(s,e)=>{
   var item=grid.SelectedItem as RunEvent;
   if(item!=null)detail.Text=item.Utc+" · "+item.Context+"\n"+item.Message;
  };
  RunEvent[] rows=new RunEvent[0];
  bool frozen=false;
  long seen=-1;
  int dropped=0;
  Action refresh=()=>{
   if(!frozen&&seen==runJournal.Version)return;
   if(!frozen){
    seen=runJournal.Version;
    rows=runJournal.Snapshot("全部","");dropped=runJournal.Dropped;
   }
   string filter=Convert.ToString(source.SelectedItem),term=search.Text.Trim();
   var view=rows.Reverse().Where(x=>(filter=="全部"||x.Source==filter)&&
    (term.Length==0||(x.Kind+" "+x.Message+" "+x.Context).IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0)).Take(500).ToList();
   grid.ItemsSource=view;
   info.Text=(frozen?"列表已暂停，后台继续记录":"按本机接收时间倒序")+" · 显示 "+view.Count+" 条（最多 500） · 可导出全部 "+rows.Length+" 条 · 已滚动移除 "+dropped+" 条";
  };
  Button pause=null;
  pause=SLButton("暂停查看",()=>{frozen=!frozen;pause.Content=frozen?"继续刷新":"暂停查看";seen=-1;refresh();});
  actions.Children.Add(pause);
  actions.Children.Add(SLButton("导出全部 JSONL",async()=>{
   var copy=frozen?rows:runJournal.Snapshot("全部","");
   if(copy.Length==0){detail.Text="暂无记录。";return;}
   var save=new Microsoft.Win32.SaveFileDialog{Filter="运行记录 JSONL|*.jsonl",FileName="GZC-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".jsonl"};
   if(save.ShowDialog(Window.GetWindow(body))!=true)return;
   string file=save.FileName;
   try{
    await Task.Run(()=>RunJournal.Export(file,copy));
    detail.Text="已导出 "+copy.Length+" 条 · "+file;
   }catch(Exception ex){detail.Text="未完成导出 · "+ex.GetBaseException().Message;}
  }));
  actions.Children.Add(SLButton("清空",()=>{
   if(MessageBox.Show(Window.GetWindow(body),"清空本次运行的全部记录？","运行记录",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
   runJournal.Clear();rows=new RunEvent[0];dropped=0;seen=-1;detail.Text="";refresh();
  }));
  search.TextChanged+=(s,e)=>{seen=-1;refresh();};
  source.SelectionChanged+=(s,e)=>{seen=-1;refresh();};
  body.Children.Add(SLText("仅本次运行保留最近 20,000 条。时间为 GZC 收到事件的时间，跨设备时间接近不代表同一批次。"));
  var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(650)};
  timer.Tick+=(s,e)=>{if(!frozen)refresh();};
  var dialog=SceneDialog("统一运行记录",body);
  runJournalWindow=dialog;dialog.Width=1040;
  dialog.Closed+=(s,e)=>{timer.Stop();runJournalWindow=null;};
  refresh();dialog.Show();timer.Start();
 }
}
}