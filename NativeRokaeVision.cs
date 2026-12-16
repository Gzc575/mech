using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MechMindExportTool {
public partial class Tool {
 const string RlBegin="// GZC-RL/1 ";
 const string RlEnd="// END-GZC-RL";
 static string RlName(string value){
  if(!Regex.IsMatch(value,@"\A[A-Za-z][A-Za-z0-9_]{0,30}\z")||
     Regex.IsMatch(value,@"^(mm_|pos_num|last_data|job$|serial$|sendpos_type$|if$|endif$|exit$|robtarget$|offs$|reltool$)",RegexOptions.IgnoreCase))
   throw new ArgumentException("请填写独立的点位变量名，用英文字母开头，避免系统变量。");
  return value;
 }
 static string RlMm(string value){
  decimal d;
  if(!Regex.IsMatch(value,@"\A[+-]?[0-9]{1,7}(\.[0-9]{1,6})?\z")||
     !decimal.TryParse(value,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out d))
   throw new ArgumentException("请填写毫米数值，使用小数点，最多六位小数。");
  return d.ToString("0.######",CultureInfo.InvariantCulture);
 }

 // All destinations are existing robtarget variables in the user's RL project.
 // No motion, IO or socket settings are injected into a module.
 internal static string RokaeBlock(string[] f){
  if(f.Length!=7&&f.Length!=8)throw new ArgumentException("参数记录不完整。");
  string dst=RlName(f[1]),body;
  if(f[0]=="vision"){
   int job;
   if(!Int32.TryParse(f[2],NumberStyles.None,CultureInfo.InvariantCulture,out job)||job<1||
      (f[3]!="0"&&f[3]!="1"))throw new ArgumentException("检查 Vision 工程号与位姿类型。");
   body="Job = "+job+"\nPos_Num_Need = 1\nSendPos_Type = "+f[3]+
    "\nMM_J = UpdateJnttarget(MM_J,0,0,0,0,0,0,0,0,0,0,0,0)"+
    "\nPos_Num = 0\nLast_Data = 0\nMM_Status = 0\nMM_Start_Vis()\nWait 1"+
    "\nJob = "+job+"\nMM_Get_VisData()\nIF(MM_Status != 1100)\n    EXIT\nENDIF"+
    "\nIF(Pos_Num != 1)\n    EXIT\nENDIF\nIF(Last_Data != 1)\n    EXIT\nENDIF"+
    "\nSerial = 1\nMM_Get_Pose()\n"+dst+" = MM_P";
  }else{
   string src=RlName(f[2]);
   if(String.Equals(src,dst,StringComparison.OrdinalIgnoreCase))throw new ArgumentException("结果点不能覆盖参考点。");
   string z=RlMm(f[6]);
   if(f[0]=="plane")body=dst+" = "+src+"\n"+dst+".trans.z = "+z;
   else if(f[0]=="work"||f[0]=="tool"){
    string xyz=RlMm(f[4])+","+RlMm(f[5])+","+z;
    body=dst+" = "+(f[0]=="work"?"Offs(":"RelTool(")+src+","+xyz+(f[0]=="work"?")":",0,0,0)");
   }else throw new ArgumentException("未知的珞石指令类型。");
  }
  if(f.Length==8)body=TraceVision(body,f);
  return RlBegin+String.Join("|",f)+"\n"+body+"\n"+RlEnd;
 }

 static string[] ReadRokaeBlock(string text,int caret,out int start,out int length){
  start=caret;length=0;
  string before=text.Substring(0,caret);
  int at=before.LastIndexOf(RlBegin,StringComparison.Ordinal);
  int containing=before.LastIndexOf('\n');
  int candidate=containing+1;
  if(text.IndexOf(RlBegin,candidate,StringComparison.Ordinal)==candidate)at=candidate;
  if(at<0)return null;
  int end=text.IndexOf(RlEnd,at,StringComparison.Ordinal);
  if(end<0)throw new ArgumentException("缺少 GZC 结束标记，请先核对草稿。");
  end+=RlEnd.Length;
  if(caret>end)return null;
  if(end<text.Length&&text[end]!='\r'&&text[end]!='\n')throw new ArgumentException("请将结束标记单独放在一行。");
  string block=text.Substring(at,end-at).Replace("\r\n","\n");
  string[] fields=block.Split('\n')[0].Substring(RlBegin.Length).Split('|');
  if(RokaeBlock(fields)!=block)throw new ArgumentException("该段正文已手工修改，保留原文。请手工编辑或另选空行。");
  start=at;length=end-at;
  return fields;
 }

 static void ValidateRokaeBlocks(){
  string capture=RokaeBlock(new[]{"vision","pPick","2","1","","",""});
  string work=RokaeBlock(new[]{"work","pLift","pPick","","0","0","120.5"});
  string plane=RokaeBlock(new[]{"plane","pOut","pLift","","","","1500"});
  string tool=RokaeBlock(new[]{"tool","pIn","pPick","","0","0","-30"});
  if(!capture.Contains("Job = 2")||!capture.Contains("Pos_Num_Need = 1")||
     !capture.Contains("IF(MM_Status != 1100)")||!capture.Contains("IF(Pos_Num != 1)")||
     !capture.Contains("IF(Last_Data != 1)")||!capture.Contains("MM_Get_Pose()\npPick = MM_P")||
     capture.Contains("Viz")||!work.Contains("Offs(pPick,0,0,120.5)")||
     !plane.Contains("pOut = pLift\npOut.trans.z = 1500")||!tool.Contains("RelTool(pPick,0,0,-30,0,0,0)"))
   throw new InvalidOperationException("RL 取点或偏移生成错误。");
  string prefix=capture.Replace("\n","\r\n")+"\r\n";
  string block=plane.Replace("\n","\r\n");
  int start,length;
  var parts=ReadRokaeBlock(prefix+block+"\r\n",prefix.Length+3,out start,out length);
  if(start!=prefix.Length||length!=block.Length||RokaeBlock(parts)!=plane)
   throw new InvalidOperationException("RL 编辑范围错误。");
  int rejected=0;
  try{ReadRokaeBlock(plane.Replace("= 1500","= 10"),3,out start,out length);}catch(ArgumentException){rejected++;}
  try{RokaeBlock(new[]{"work","pPick","pPick","","0","0","1"});}catch(ArgumentException){rejected++;}
  try{RlMm("NaN");}catch(ArgumentException){rejected++;}
  try{RlName("a\nEXIT");}catch(ArgumentException){rejected++;}
  string feedback=RokaeBlock(new[]{"vision","pPick","1","1","","","","123456"});
  if(!feedback.Contains("GZCTrace[13] = MM_P.rot.q4")||!feedback.Contains("// GZC-STEP 123456 2")||
    feedback.IndexOf("GZCTrace[6] = 0",StringComparison.Ordinal)>feedback.IndexOf("MM_Start_Vis()",StringComparison.Ordinal)||
    capture.Contains("GZCTrace")||RlPublish("123456",4).Contains("MM_P"))
    throw new InvalidOperationException("珞石回传标记生成错误。");
  if(rejected!=4)throw new InvalidOperationException("RL 非法输入或手工修改保护失败。");
 }

 void EditRokaeBlock(Window parent,TextBox editor,TextBlock status,Func<bool> valid){
  string source=editor.Text;
  int start,length;
  string[] initial;
  try{
   initial=ReadRokaeBlock(source,editor.CaretIndex,out start,out length);
   if(initial==null){
    int line=editor.GetLineIndexFromCharacterIndex(editor.CaretIndex);
    if(line<0||editor.SelectionLength!=0||editor.GetLineText(line).Trim().Length!=0)
     throw new ArgumentException("请将光标放在 RL 函数内的空行，或放在已生成段内修改。");
    start=editor.GetCharacterIndexFromLineIndex(line);
    length=editor.GetLineText(line).TrimEnd('\r','\n').Length;
   }
  }catch(Exception ex){status.Text=ex.Message;return;}
  bool update=initial!=null;
  string[] keys={"vision","work","tool","plane"};
  var dialog=new Window{Title="珞石 RL · Vision 与相对点",Owner=parent,Width=610,Height=690,
   MaxHeight=SystemParameters.WorkArea.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,
   Background=parent.Background};
  var stack=new StackPanel{Margin=new Thickness(18)};
  dialog.Content=new ScrollViewer{Content=stack,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
  var mode=new ComboBox{ItemsSource=new[]{"Vision 单点抓取","固定距离 · 工件坐标系","固定距离 · 工具坐标系","固定平面 · 当前工件系 Z"},
   SelectedIndex=update?Array.IndexOf(keys,initial[0]):0,MinHeight=30};
  stack.Children.Add(mode);
  var hint=SLText("");hint.TextWrapping=TextWrapping.Wrap;hint.Margin=new Thickness(0,8,0,8);stack.Children.Add(hint);
  var rows=new DockPanel[7];
  var boxes=new TextBox[7];
  var labels=new TextBlock[7];
  for(int i=1;i<=6;i++){
   rows[i]=new DockPanel{Margin=new Thickness(0,3,0,3)};
   labels[i]=SLText("");labels[i].Width=180;
   rows[i].Children.Add(labels[i]);
   boxes[i]=new TextBox{Text=update?initial[i]:"",MinHeight=26};
   if(i!=3)rows[i].Children.Add(boxes[i]);
   stack.Children.Add(rows[i]);
  }
  var send=new ComboBox{ItemsSource=new[]{"1 · 关节角与法兰位姿","0 · 不传位姿（固定相机）"},SelectedIndex=update&&initial[3]=="0"?1:0};
  rows[3].Children.Add(send);
  var trace=new CheckBox{Content="回传取点结果（需专用 GZCTrace 寄存器）",IsChecked=initial!=null&&initial.Length==8,Margin=new Thickness(0,5,0,5)};
  stack.Children.Add(trace);
  string traceId=update&&initial.Length==8?initial[7]:NewRlStep(source);
  var preview=new TextBox{IsReadOnly=true,Height=218,FontFamily=new FontFamily("Consolas"),
   HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
  stack.Children.Add(preview);
  var warning=SLText("");warning.TextWrapping=TextWrapping.Wrap;stack.Children.Add(warning);
  string output=null;
  var apply=SLButton(update?"更新此段":"插入空行",()=>{
   if(output==null||!valid()||editor.Text!=source){warning.Text="草稿状态已变化，请重新打开。";return;}
   editor.Select(start,length);
   editor.SelectedText=output.Replace("\n",source.Contains("\r\n")?"\r\n":"\n");
   editor.Select(start,0);
   status.Text="已编辑 RL 草稿，另存本机后请在 RobotAssist 核验。";
   dialog.Close();
  },true);
  stack.Children.Add(apply);
  Action render=()=>{
   int m=mode.SelectedIndex;
   if(m<0)return;
   bool vision=m==0,plane=m==3;
   hint.Text=vision?"在已初始化通信的主循环内使用。需已导入梅卡 RL 库并声明结果点。取点异常时 EXIT，请核对现场退出逻辑。":
    "引用已声明的 robtarget。只计算目标点，不生成运动。请核对工具、工件坐标系与可达性。";
   labels[1].Text="结果点变量";labels[2].Text=vision?"Vision 工程号":"参考点变量";
   labels[3].Text="传入位姿";labels[4].Text="X 偏移 (mm)";labels[5].Text="Y 偏移 (mm)";
   labels[6].Text=plane?"绝对 Z (mm)":"Z 偏移 (mm)";
   rows[3].Visibility=vision?Visibility.Visible:Visibility.Collapsed;
   rows[4].Visibility=rows[5].Visibility=vision||plane?Visibility.Collapsed:Visibility.Visible;
   rows[6].Visibility=vision?Visibility.Collapsed:Visibility.Visible;
   try{
    trace.Visibility=vision?Visibility.Visible:Visibility.Collapsed;
    var spec=new[]{keys[m],boxes[1].Text.Trim(),boxes[2].Text.Trim(),vision?(send.SelectedIndex==0?"1":"0"):"",
     vision||plane?"":boxes[4].Text.Trim(),vision||plane?"":boxes[5].Text.Trim(),vision?"":boxes[6].Text.Trim()};
    if(vision&&trace.IsChecked==true){Array.Resize(ref spec,8);spec[7]=traceId;}
    output=RokaeBlock(spec);
    preview.Text=output;warning.Text="仅更新当前草稿，不下发。";apply.IsEnabled=true;
   }catch(ArgumentException ex){output=null;preview.Clear();warning.Text=ex.Message;apply.IsEnabled=false;}
  };
  Action defaults=()=>{
   bool vision=mode.SelectedIndex==0;
   boxes[1].Text=vision?"pPick":"pAbove";boxes[2].Text=vision?"":"pPick";
   boxes[4].Text=boxes[5].Text="0";boxes[6].Text="";
  };
  if(!update)defaults();
  for(int i=1;i<=6;i++)boxes[i].TextChanged+=(s,e)=>render();
  trace.Checked+=(s,e)=>render();trace.Unchecked+=(s,e)=>render();
  send.SelectionChanged+=(s,e)=>render();
  mode.SelectionChanged+=(s,e)=>{defaults();render();};
  render();dialog.ShowDialog();
 }
}
}
