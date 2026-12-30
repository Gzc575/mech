using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
namespace MechMindExportTool {
public partial class Tool {
 WrapPanel rlTools;
 readonly List<WeakReference> rlObservers=new List<WeakReference>();
 readonly List<WeakReference> rlVisionLabels=new List<WeakReference>();
 readonly List<string> rlHistory=new List<string>();
 string rlVisionText="",rlSessionSeen="",rlLastSummary="";
 int rlSeq=-1,rlPrevStep;
 bool rlCanFollow,rlObserved;
 double[] rlAxes;
 Action<double[]> rlRenderAxes;
 static string NewRlStep(string text){
  int id;
  do{id=100000+(int)(BitConverter.ToUInt32(Guid.NewGuid().ToByteArray(),0)%900000);}
  while(text.Contains(id.ToString(CultureInfo.InvariantCulture)));
  return id.ToString(CultureInfo.InvariantCulture);
 }
 // Dedicated 16-float array. Invalidate before mutation, publish stamp last.
 static string RlPublish(string id,int phase){
  if(!Regex.IsMatch(id,@"\A[1-9][0-9]{0,5}\z")||phase<1||phase>4)throw new ArgumentException("步骤编号无效。");
  string body="// GZC-STEP "+id+" "+phase+"\nGZCTrace[1] = 0\n";
  if(phase==1)body+="GZCTrace[4] = GZCTrace[4] + 1\nIF(GZCTrace[4] > 999999)\n    GZCTrace[4] = 1\nENDIF\nGZCTrace[5] = 0\nGZCTrace[6] = 0\nGZCTrace[15] = 0\n";
  if(phase!=4)body+="GZCTrace[14] = Job\n";
  if(phase==2||phase==3)body+="GZCTrace[5] = MM_Status\nGZCTrace[15] = Pos_Num\nGZCTrace[6] = "+(phase==2?"1":"0")+"\n";
  if(phase==2){
   string[] fields={"trans.x","trans.y","trans.z","rot.q1","rot.q2","rot.q3","rot.q4"};
   for(int i=0;i<fields.Length;i++)body+="GZCTrace["+(7+i)+"] = MM_P."+fields[i]+"\n";
  }
  return body+"GZCTrace[3] = "+id+"\nGZCTrace[16] = "+phase+
   "\nGZCTrace[2] = GZCTrace[2] + 1\nIF(GZCTrace[2] > 999999)\n    GZCTrace[2] = 1\nENDIF\nGZCTrace[1] = 8401";
 }
 static string TraceVision(string body,string[] fields){
  if(fields[0]!="vision")throw new ArgumentException("回传取点仅适用于 Vision。");
  string id=fields[7];
  return body.Replace("MM_Start_Vis()",RlPublish(id,1)+"\nMM_Start_Vis()")
   .Replace("    EXIT","    "+RlPublish(id,3).Replace("\n","\n    ")+"\n    EXIT")+"\n"+RlPublish(id,2);
 }
 TextBlock RlVisionLine(){
  var label=SLText(rlVisionText);
  label.TextWrapping=TextWrapping.Wrap;
  label.Visibility=rlVisionText.Length==0?Visibility.Collapsed:Visibility.Visible;
  rlVisionLabels.Add(new WeakReference(label));
  return label;
 }
 Action<int,int> BindRokaeTrace(CheckBox follow,TextBox mirror,TextBlock hint,TextBox editor,Func<string> path){
  int last=-1;
  string previous=null;
  Action<int,int> update=(id,phase)=>{
   if(follow.IsChecked!=true||path().Length==0){mirror.Visibility=Visibility.Collapsed;hint.Text="";last=-1;return;}
   if(id<=0){mirror.Visibility=Visibility.Collapsed;hint.Text="等待当前会话的有效步骤回传。";last=-1;return;}
   int key=id*10+phase;
   if(last==key&&previous==editor.Text)return;
   previous=editor.Text;last=key;
   var matches=Regex.Matches(previous,@"(?m)^[ \t]*// GZC-STEP "+id+" "+phase+@"[ \t]*\r?$");
   if(matches.Count==0||phase!=3&&matches.Count!=1){
    mirror.Visibility=Visibility.Collapsed;hint.Text="步骤 "+id+" 未唯一匹配，请打开与现场一致的 RL 模块。";return;
   }
   if(phase==3&&matches.Count>1){
    mirror.Visibility=Visibility.Collapsed;hint.Text="取点异常 · 步骤 "+id+" 有多个退出分支，查看 Vision 状态码。";return;
   }
   mirror.Visibility=Visibility.Visible;
   mirror.Text=previous;
   int line=mirror.GetLineIndexFromCharacterIndex(matches[0].Index);
   if(line<0){last=-1;return;}
   mirror.Select(matches[0].Index,matches[0].Length);
   mirror.ScrollToLine(Math.Max(0,line-2));
   hint.Text=Path.GetFileName(path())+" · 回传步骤 "+id+" · 标记行 "+(line+1)+"（非控制器程序指针）";
  };
  rlObservers.Add(new WeakReference(update));return update;
 }
 void RecordRl(string text){
  runJournal.Add("机器人","珞石反馈",text,controlSession);
  string line=DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")+"  "+text;
  rlHistory.Add(line);if(rlHistory.Count>500)rlHistory.RemoveAt(0);
  try{
   string path=GzcStorage.LogPath("rokae_steps.log");
   Directory.CreateDirectory(Path.GetDirectoryName(path));
   if(File.Exists(path)&&new FileInfo(path).Length>4194304){File.Copy(path,path+".1",true);File.Delete(path);}
   File.AppendAllText(path,line+Environment.NewLine,new UTF8Encoding(false));
  }catch(IOException){}catch(UnauthorizedAccessException){}
 }
 void ShowRlHistory(){
  var panel=new StackPanel();
  var box=new TextBox{IsReadOnly=true,AcceptsReturn=true,Height=360,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
  var actions=new WrapPanel();
  Action refresh=()=>{box.Text=String.Join(Environment.NewLine,rlHistory);box.ScrollToEnd();};
  actions.Children.Add(SLButton("刷新",refresh));
  actions.Children.Add(SLButton("复制",()=>Clipboard.SetText(box.Text)));
  panel.Children.Add(actions);panel.Children.Add(box);
  panel.Children.Add(SLText("电脑采样间隔，非控制器节拍。完整记录见 "+GzcStorage.LogPath("rokae_steps.log")));
  refresh();SceneDialog("珞石 · 最近 500 条事件",panel).Show();
 }
 string UpdateRokaeTrace(IoBoardView.Data d,bool runningNow,string summary){
  if(summary!=rlLastSummary){RecordRl(summary.Length>0?summary:"珞石连接已断开");rlLastSummary=summary;}
  var t=d==null?null:d.rl_trace;
  rlAxes=d==null?null:d.axes_deg;
  var sdk=RlSample();
  var axes=Numbers(Json.Value(sdk,"axes"));
  if(axes.Length==6)rlAxes=axes;
  if(rlRenderAxes!=null)rlRenderAxes(rlAxes);
  if(t!=null&&(t.Length!=16||t.Any(x=>Double.IsNaN(x)||Double.IsInfinity(x))||
     t[1]<1||t[1]>999999||t[2]<1||t[2]>999999||t[15]<1||t[15]>4||t[15]!=Math.Floor(t[15])))t=null;
  if(controlSession!=rlSessionSeen||!runningNow||t==null||t.Length!=16||t[0]!=8401){
   rlSessionSeen=controlSession;rlCanFollow=false;rlObserved=false;rlSeq=-1;
  }
  string step="";
  rlVisionText="";
  int id=0,phase=0;
  if(runningNow&&t!=null&&t.Length==16&&t[0]==8401){
   int seq=(int)t[1];
   if(rlSeq<0)rlSeq=seq;
   if(rlSeq!=seq){
    rlCanFollow=true;
    if(rlObserved&&seq==rlSeq%999999+1&&d.rl_elapsed.HasValue)
     RecordRl("步骤 "+rlPrevStep+" · 采样间隔 "+d.rl_elapsed.Value.ToString("0.00",CultureInfo.InvariantCulture)+" s");
    else if(seq!=rlSeq%999999+1)RecordRl("步骤反馈断档或复位 "+rlSeq+" → "+seq);
    rlObserved=true;rlSeq=seq;rlPrevStep=(int)t[2];
    RecordRl("轮次 "+t[3]+" · 步骤 "+t[2]+" · "+new[]{"","拍照","已取点","视觉异常","程序标记"}[(int)t[15]]+" · Vision "+t[4]);
   }
   if(rlCanFollow){
    id=(int)t[2];phase=(int)t[15];
    step="轮次 "+t[3]+" · 最近步骤 "+id;
    rlVisionText="Vision "+t[13]+" · 轮次 "+t[3]+" · 状态码 "+t[4]+" · 点数 "+t[14];
    if(t[5]==1)rlVisionText+=" · XYZ (mm) "+String.Join(" / ",t.Skip(6).Take(3).Select(x=>x.ToString("0.00")))+
     " · Q1–4 "+String.Join(" / ",t.Skip(9).Take(4).Select(x=>x.ToString("0.0000")));
    else rlVisionText+=phase==1?" · 正在取点":" · 无有效抓取点";
   }
  }
  if(ioBoardView!=null)ioBoardView.RokaeStep(id);
  if(runningNow&&id==0)rlVisionText="Vision · 等待新的 GZCTrace 步骤反馈";
  for(int i=rlObservers.Count-1;i>=0;i--){
   var sink=rlObservers[i].Target as Action<int,int>;
   if(sink==null)rlObservers.RemoveAt(i);else sink(id,phase);
  }
  for(int i=rlVisionLabels.Count-1;i>=0;i--){
   var view=rlVisionLabels[i].Target as TextBlock;
   if(view==null){rlVisionLabels.RemoveAt(i);continue;}
   view.Text=rlVisionText;view.Visibility=rlVisionText.Length==0?Visibility.Collapsed:Visibility.Visible;
  }
  return step;
 }
}
}
