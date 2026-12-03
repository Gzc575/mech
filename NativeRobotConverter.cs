using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace MechMindExportTool {
public static class RobotValueCodec {
 public static double[] Numbers(string text){
  text=Regex.Replace(text??"",@"\b(?:J\d+|Joint\s*\d+|q[wxyz]|[XYZABCWPR]|R[XYZ]|E[XYZ])\s*[:=]\s*","",RegexOptions.IgnoreCase);
  if(Regex.IsMatch(text,@"[,;，；]\s*[,;，；]"))throw new Exception("数值中间有空项，请补全后转换。");
  text=Regex.Replace(text,@"[\[\](){}，；;]"," ");
  var tokens=Regex.Matches(text,@"[-+]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][-+]?\d+)?");
  string rest=Regex.Replace(text,@"[-+]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][-+]?\d+)?","");
  if(tokens.Count==0||!Regex.IsMatch(rest,@"^[\s,]*$"))throw new Exception("请粘贴一组完整数值，以逗号或空格分隔。");
  var values=tokens.Cast<Match>().Select(m=>double.Parse(m.Value,CultureInfo.InvariantCulture)).ToArray();
  if(values.Any(v=>double.IsNaN(v)||double.IsInfinity(v)))throw new Exception("数值必须有限。");return values;
 }
 public static double[] ReadPose(string text,string format,string convention,bool metres,bool radians,bool xyzw){
  var v=Numbers(text);double scale=metres?1:0.001;if(format=="auto")format=v.Length==7?"quaternion":"euler";
  if(format=="quaternion"){
   if(v.Length!=7)throw new Exception("四元数位姿需要 XYZ 和四个旋转值，共 7 个数。");
   var p=xyzw?new[]{v[0]*scale,v[1]*scale,v[2]*scale,v[6],v[3],v[4],v[5]}:new[]{v[0]*scale,v[1]*scale,v[2]*scale,v[3],v[4],v[5],v[6]};
   return CorrectionMath.Pose(CorrectionMath.Matrix(p));
  }
  if(v.Length!=6)throw new Exception("此位姿格式需要 XYZ 和三个旋转值，共 6 个数。");
  for(int i=0;i<3;i++)v[i]*=scale*1000;
  if(format=="rotation_vector"){
   double factor=radians?1:Math.PI/180,x=v[3]*factor,y=v[4]*factor,z=v[5]*factor,a=Math.Sqrt(x*x+y*y+z*z),s=a<1e-12?.5:Math.Sin(a/2)/a;
   return new[]{v[0]/1000,v[1]/1000,v[2]/1000,Math.Cos(a/2),x*s,y*s,z*s};
  }
  if(radians)for(int i=3;i<6;i++)v[i]*=180/Math.PI;
  return RobotEuler.Pose(v,convention);
 }
 public static string WritePose(double[] p,string format,string convention,bool metres,bool radians){
  double[] v;
  if(format=="euler"){v=RobotEuler.Values(p,convention);if(metres)for(int i=0;i<3;i++)v[i]/=1000;if(radians)for(int i=3;i<6;i++)v[i]*=Math.PI/180;}
  else if(format=="rotation_vector"){
   var q=CorrectionMath.Pose(CorrectionMath.Matrix(p));double a=2*Math.Acos(Math.Max(-1,Math.Min(1,q[3]))),n=Math.Sqrt(q[4]*q[4]+q[5]*q[5]+q[6]*q[6]),s=n<1e-12?2:a/n;if(!radians)s*=180/Math.PI;
   v=new[]{q[0]*(metres?1:1000),q[1]*(metres?1:1000),q[2]*(metres?1:1000),q[4]*s,q[5]*s,q[6]*s};
  }else{v=CorrectionMath.Pose(CorrectionMath.Matrix(p));if(!metres)for(int i=0;i<3;i++)v[i]*=1000;}
  return Line(v);
 }
 public static string FlatList(string text){
  Numbers(text); // Validate the whole input, then keep the original tokens without pose math.
  text=Regex.Replace(text??"",@"\b(?:J\d+|Joint\s*\d+|q[wxyz]|[XYZABCWPR]|R[XYZ]|E[XYZ])\s*[:=]\s*","",RegexOptions.IgnoreCase);
  return "["+string.Join(", ",Regex.Matches(text,@"[-+]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][-+]?\d+)?").Cast<Match>().Select(m=>m.Value))+"]";
 }
 public static string Line(IEnumerable<double> values){return "["+string.Join(", ",values.Select(v=>(Math.Abs(v)<5e-10?0:v).ToString("0.##########",CultureInfo.InvariantCulture)))+"]";}
}
public partial class Tool {
 TabControl robotWorkTabs;TextBox converterInput,converterOutput,converterTcp;TextBlock converterHint,converterOutputLabel,converterDelta;Button converterRun,converterCopy,converterTcpCopy;
 DockPanel converterTcpRow;bool converterExplicitRequest;StackPanel converterAdjustPanel;TextBox[] converterAdjust;DispatcherTimer converterTimer;bool converterSync,converterPending;int converterRevision,converterSubmitted,converterRequest=-1;
 string converterInputKind="workpiece",converterOutputKind="tcp",converterInputFormat="auto",converterOutputFormat="quaternion";
 bool converterMetres,converterRadians,converterXyzw;CheckBox converterLive;Dictionary<string,object> converterResult;double[] converterReferenceTcp;
 readonly Dictionary<string,List<RadioButton>> converterChoices=new Dictionary<string,List<RadioButton>>();
 readonly List<TextBlock> converterAngleLabels=new List<TextBlock>();
 FrameworkElement RPConverterWorkspace(FrameworkElement manual){
  robotWorkTabs=new TabControl{Background=Brushes.Transparent,BorderThickness=new Thickness(0)};
  var main=new StackPanel{Margin=new Thickness(8)};main.Children.Add(RPText("1  粘贴一组数值",true));
  main.Children.Add(ConverterChoices("input",new[]{"workpiece","tcp","joints","flange"},new[]{"工件位姿","工具 TCP","关节值","法兰"},converterInputKind,key=>{converterInputKind=key;ConverterInvalidate();ConverterTryFillAdjust();}));
  converterInput=new TextBox{MinHeight=46,FontFamily=new FontFamily("Consolas"),FontSize=14,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalContentAlignment=VerticalAlignment.Center,ToolTip="粘贴一组数值。关节数随机器人；位姿为 6 个欧拉角值或 7 个四元数值。"};
  main.Children.Add(converterInput);converterInput.TextChanged+=(s,e)=>{if(converterSync)return;ConverterInvalidate();ConverterTryFillAdjust();};
  var inputTools=new WrapPanel();inputTools.Children.Add(RPButton("粘贴",()=>converterInput.Text=Clipboard.GetText()));var flatten=RPButton("整理并复制",ConverterFlatten,true);flatten.ToolTip="只整理为 [数值, 数值, …]；保留原顺序、单位和精度，不计算位姿。无需连接 Viz。";inputTools.Children.Add(flatten);inputTools.Children.Add(RPButton("取当前预览值",ConverterTakePreview));inputTools.Children.Add(RPButton("抓取关系",()=>{robotWorkTabs.SelectedIndex=1;robotEditors.SelectedIndex=3;}));main.Children.Add(inputTools);
  var extra=new StackPanel();extra.Children.Add(RPText("输入位姿格式"));extra.Children.Add(ConverterChoices("input_format",new[]{"auto","euler","quaternion","rotation_vector"},new[]{"自动 6/7","欧拉角","四元数","旋转向量"},converterInputFormat,key=>{converterInputFormat=key;ConverterInvalidate();ConverterTryFillAdjust();}));
  extra.Children.Add(ConverterChoices("position_unit",new[]{"mm","m"},new[]{"位置 mm","位置 m"},"mm",key=>{converterMetres=key=="m";ConverterInvalidate();ConverterTryFillAdjust();}));
  extra.Children.Add(ConverterChoices("angle_unit",new[]{"degrees","radians"},new[]{"旋转角 °","旋转角 rad"},"degrees",key=>{converterRadians=key=="radians";ConverterInvalidate();ConverterTryFillAdjust();}));
  extra.Children.Add(ConverterChoices("quaternion_order",new[]{"wxyz","xyzw"},new[]{"输入 qw qx qy qz","输入 qx qy qz qw"},"wxyz",key=>{converterXyzw=key=="xyzw";ConverterInvalidate();ConverterTryFillAdjust();}));
  main.Children.Add(new Expander{Header="输入格式与单位",Content=extra,Margin=new Thickness(0,3,0,6)});
  converterHint=RPText("关节值需选择“关节值”；位姿按 6/7 个数识别。不能只根据六个数猜它是关节角还是欧拉角。");main.Children.Add(converterHint);
  converterRun=RPButton("转换并预览",()=>ConverterRun(false),true);main.Children.Add(converterRun);
  converterAdjustPanel=new StackPanel();converterAdjustPanel.Children.Add(RPText("调整工件 · 同时查看工具变化",true));
  var adjustGrid=new Grid();adjustGrid.ColumnDefinitions.Add(new ColumnDefinition());adjustGrid.ColumnDefinitions.Add(new ColumnDefinition());converterAdjust=new TextBox[6];
  for(int i=0;i<6;i++){int index=i;if(i%2==0)adjustGrid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});var cell=new StackPanel{Margin=new Thickness(0,0,6,4)};var label=RPText(i<3?new[]{"X mm","Y mm","Z mm"}[i]:new[]{"Rx °","Ry °","Rz °"}[i-3]);converterAngleLabels.Add(label);cell.Children.Add(label);var row=new DockPanel();var minus=RPButton("−",()=>ConverterNudge(index,-1));var plus=RPButton("+",()=>ConverterNudge(index,1));minus.Padding=plus.Padding=new Thickness(6,3,6,3);minus.Margin=plus.Margin=new Thickness(0);DockPanel.SetDock(minus,Dock.Left);DockPanel.SetDock(plus,Dock.Right);row.Children.Add(minus);row.Children.Add(plus);var field=new TextBox{Text="0",MinWidth=65,Padding=new Thickness(5,4,5,4)};GzcNumericWheel.Enable(field);converterAdjust[i]=field;row.Children.Add(field);field.TextChanged+=(s,e)=>{if(!converterSync)ConverterAdjustChanged();};cell.Children.Add(row);Grid.SetColumn(cell,i%2);Grid.SetRow(cell,i/2);adjustGrid.Children.Add(cell);}
  converterAdjustPanel.Children.Add(adjustGrid);converterLive=new CheckBox{Content="调整后自动预览（不写入原 Viz）",IsChecked=true,Margin=new Thickness(0,5,0,4)};converterAdjustPanel.Children.Add(converterLive);converterLive.Click+=(s,e)=>{if(converterLive.IsChecked!=true){converterTimer.Stop();converterPending=false;}else ConverterSchedule();};main.Children.Add(converterAdjustPanel);
  var style=io.TryFindResource(typeof(TabItem)) as Style;robotWorkTabs.Items.Add(new TabItem{Header="粘贴与转换",Style=style,Content=new ScrollViewer{Content=main,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}});robotWorkTabs.Items.Add(new TabItem{Header="手动调整 / 抓取关系",Style=style,Content=manual});
  converterTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(280)};converterTimer.Tick+=(s,e)=>{converterTimer.Stop();if(converterPending&&!robotBusy)ConverterRun(true);};
  robotWorkTabs.SelectedIndex=0;
  robotWorkTabs.SelectionChanged+=(s,e)=>{if(e.OriginalSource!=robotWorkTabs)return;converterPending=false;converterTimer.Stop();if(robotWorkTabs.SelectedIndex==0){converterResult=null;converterOutput.Clear();ConverterSetBusy();if(converterInput.Text.Trim().Length>0)ConverterSchedule();}};
  window.Closed+=(s,e)=>converterTimer.Stop();return robotWorkTabs;
 }
 FrameworkElement ConverterChoices(string group,string[] keys,string[] labels,string initial,Action<string> changed){var wrap=new WrapPanel();var list=new List<RadioButton>();converterChoices[group]=list;for(int i=0;i<keys.Length;i++){string key=keys[i];var option=new RadioButton{Content=labels[i],Tag=key,GroupName="converter_"+group,IsChecked=key==initial,Margin=new Thickness(0,3,12,6)};option.Checked+=(s,e)=>changed(key);list.Add(option);wrap.Children.Add(option);}return wrap;}
 FrameworkElement RPConverterOutput(){var panel=new StackPanel{Margin=new Thickness(0,8,0,0)};var choices=new WrapPanel();choices.Children.Add(RPText("输出"));choices.Children.Add(ConverterChoices("output",new[]{"tcp","workpiece","joints","flange"},new[]{"工具 TCP","工件位姿","关节值","法兰"},converterOutputKind,key=>{converterOutputKind=key;ConverterRefreshOutput();}));choices.Children.Add(ConverterChoices("output_format",new[]{"quaternion","euler","rotation_vector"},new[]{"四元数","欧拉角","旋转向量"},converterOutputFormat,key=>{converterOutputFormat=key;ConverterRefreshOutput();}));panel.Children.Add(choices);
  converterOutputLabel=RPText("输出 · 一组数值，整行复制",true);panel.Children.Add(converterOutputLabel);var first=new DockPanel();converterCopy=RPButton("复制结果",()=>ConverterCopy(false),true);DockPanel.SetDock(converterCopy,Dock.Right);first.Children.Add(converterCopy);converterOutput=ConverterReadonly();first.Children.Add(converterOutput);panel.Children.Add(first);
  var second=new DockPanel();converterTcpRow=second;second.Visibility=Visibility.Collapsed;converterTcpCopy=RPButton("复制工具 TCP",()=>ConverterCopy(true));DockPanel.SetDock(converterTcpCopy,Dock.Right);second.Children.Add(converterTcpCopy);converterTcp=ConverterReadonly();converterTcp.ToolTip="与工件调整同步更新的工具 TCP，XYZ + qw qx qy qz";second.Children.Add(converterTcp);panel.Children.Add(second);converterDelta=RPText("工具 TCP 同步显示 · 位置 mm，四元数 qw qx qy qz");converterDelta.FontSize=11;panel.Children.Add(converterDelta);ConverterSetBusy();return panel;}
 TextBox ConverterReadonly(){return new TextBox{IsReadOnly=true,MinHeight=33,FontFamily=new FontFamily("Consolas"),FontSize=14,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new Thickness(0,0,8,5),ToolTip="只包含本组数值，可全选或点击复制。"};}
 void ConverterFlatten(){try{var numbers=RobotValueCodec.Numbers(converterInput.Text);if(converterInputKind!="joints"&&numbers.Length!=6&&numbers.Length!=7)throw new Exception("位姿需要 6 或 7 个数；关节值请选择“关节值”。");string text=RobotValueCodec.FlatList(converterInput.Text);converterTimer.Stop();converterPending=false;converterSync=true;try{converterInput.Text=text;}finally{converterSync=false;}ConverterInvalidate();converterTimer.Stop();converterPending=false;Clipboard.SetText(text);converterHint.Text="已复制一整行：保留原数值、顺序和单位。需要位姿换算时，再点“转换并预览”。";}catch(Exception ex){converterHint.Text=ex.GetBaseException().Message;}}
 void ConverterInvalidate(){converterRevision++;robotEditRevision++;robotDirty=true;if(robotApply!=null)robotApply.IsEnabled=false;converterResult=null;if(converterOutput!=null)converterOutput.Clear();ConverterSetBusy();if(!converterSync)ConverterSchedule();}
 void ConverterSetBusy(){if(converterRun!=null)converterRun.IsEnabled=robotReady&&!robotBusy;if(converterCopy!=null)converterCopy.IsEnabled=!LiveRobotShown&&robotReady&&!robotBusy&&converterResult!=null&&converterOutput.Text.Length>0;if(converterTcpCopy!=null)converterTcpCopy.IsEnabled=!LiveRobotShown&&robotReady&&!robotBusy&&!robotDirty&&robotPreview!=null;}
 void ConverterSchedule(){if(converterTimer==null||converterLive==null||converterLive.IsChecked!=true||!robotReady||robotWorkTabs.SelectedIndex!=0)return;converterPending=true;converterTimer.Stop();converterTimer.Start();}
 double[] ConverterPose(){return RobotValueCodec.ReadPose(converterInput.Text,converterInputFormat,robotConvention,converterMetres,converterRadians,converterXyzw);}
 void ConverterRun(bool automatic){try{if(!robotReady)throw new Exception("请先读取当前 Viz，带入机器人、工具和角度约定。");if(robotBusy){converterPending=true;return;}converterPending=false;converterTimer.Stop();object command;
  if(converterInputKind=="joints"){var values=RobotValueCodec.Numbers(converterInput.Text);if(values.Length!=robotJointScale.Length)throw new Exception("当前机器人需要 "+robotJointScale.Length+" 个关节值。");for(int i=0;i<values.Length;i++){bool angular=Math.Abs(Math.Abs(robotJointScale[i])-180/Math.PI)<1e-4;if(converterRadians&&angular)values[i]*=180/Math.PI;values[i]=(values[i]-robotJointOffset[i])/robotJointScale[i];}command=new{action="joints",values=values};}
  else command=new{action="pose",kind=converterInputKind,values=ConverterPose()};
  converterSubmitted=converterRevision;converterExplicitRequest=!automatic;RPSend(command);converterRequest=robotRequest;converterHint.Text="正在转换，三维只在独立副本中更新…";
 }catch(Exception ex){converterPending=false;converterResult=null;converterOutput.Clear();converterHint.Text=ex.GetBaseException().Message;ConverterSetBusy();if(!automatic)RPNote(converterHint.Text);}}
 void ConverterTryFillAdjust(){if(converterAdjustPanel==null)return;converterAdjustPanel.Visibility=converterInputKind=="workpiece"?Visibility.Visible:Visibility.Collapsed;if(converterInputKind!="workpiece"||converterAdjust==null)return;try{var values=RobotEuler.Values(ConverterPose(),robotConvention);converterSync=true;for(int i=0;i<6;i++)converterAdjust[i].Text=values[i].ToString("0.########",SI);}catch{}finally{converterSync=false;}}
 void ConverterAdjustChanged(){try{var pose=RobotEuler.Pose(converterAdjust.Select(t=>RPSigned(t.Text)).ToArray(),robotConvention);string format=converterInputFormat=="auto"?"quaternion":converterInputFormat;string line=RobotValueCodec.WritePose(pose,format,robotConvention,converterMetres,converterRadians);if(format=="quaternion"&&converterXyzw){var v=RobotValueCodec.Numbers(line);line=RobotValueCodec.Line(new[]{v[0],v[1],v[2],v[4],v[5],v[6],v[3]});}converterSync=true;converterInput.Text=line;converterSync=false;ConverterInvalidate();}catch(Exception ex){converterHint.Text=ex.Message;ConverterInvalidate();}finally{converterSync=false;}}
 void ConverterNudge(int index,int direction){double value=RPSigned(converterAdjust[index].Text);converterAdjust[index].Text=(value+direction).ToString("0.########",SI);}
 void ConverterTakePreview(){if(robotPreview==null)throw new Exception("请先读取 Viz。");if(converterInputKind=="joints"){var g=(Dictionary<string,object>)robotPreview["geometry"];converterInput.Text=RobotValueCodec.Line(Numbers(g["joint_positions"]).Select((v,i)=>{double d=RPJointDisplay(i,v);if(converterRadians&&Math.Abs(Math.Abs(robotJointScale[i])-180/Math.PI)<1e-4)d*=Math.PI/180;return d;}));return;}var p=Numbers(Json.Value(robotPreview,converterInputKind));if(p.Length!=7)throw new Exception("当前没有工件位姿，请先设置抓取关系。");string format=converterInputFormat=="auto"?"quaternion":converterInputFormat;var line=RobotValueCodec.WritePose(p,format,robotConvention,converterMetres,converterRadians);if(format=="quaternion"&&converterXyzw){var v=RobotValueCodec.Numbers(line);line=RobotValueCodec.Line(new[]{v[0],v[1],v[2],v[4],v[5],v[6],v[3]});}converterInput.Text=line;}
 void ConverterOnPreview(Dictionary<string,object> row){if(converterTcp==null)return;RPUpdateFrames(row);var tcp=Numbers(row["tcp"]);converterTcp.Text=RobotValueCodec.WritePose(tcp,"quaternion",robotConvention,false,false);if(converterReferenceTcp==null)converterReferenceTcp=tcp.ToArray();
  converterDelta.Text="工具 TCP 相对读取时：ΔX "+((tcp[0]-converterReferenceTcp[0])*1000).ToString("0.###",SI)+"  ΔY "+((tcp[1]-converterReferenceTcp[1])*1000).ToString("0.###",SI)+"  ΔZ "+((tcp[2]-converterReferenceTcp[2])*1000).ToString("0.###",SI)+" mm  ·  转角 "+CorrectionMath.Angle(tcp,converterReferenceTcp).ToString("0.###",SI)+"°";
  if(((int)Json.Num(row,"request_id")==converterRequest&&converterSubmitted==converterRevision&&!converterPending)||robotWorkTabs.SelectedIndex==1){converterResult=row;converterHint.Text="转换完成 · 结果是一整行，可直接复制。";ConverterRefreshOutput();if(converterExplicitRequest){if(robotToolView==null||robotToolView.Mode==0)RPFit();if(converterInputKind=="workpiece")converterAdjustPanel.BringIntoView();}converterExplicitRequest=false;}
  ConverterSetBusy();if(converterPending){converterTimer.Stop();converterTimer.Start();}}
 void ConverterRefreshOutput(){if(converterOutput==null)return;if(converterTcpRow!=null)converterTcpRow.Visibility=converterOutputKind=="tcp"?Visibility.Collapsed:Visibility.Visible;converterOutputLabel.Text="输出 · "+(converterOutputKind=="joints"?"关节值":converterOutputKind=="workpiece"?"工件位姿":converterOutputKind=="flange"?"法兰位姿":"工具 TCP")+(converterOutputKind=="joints"?"（各轴 Viz 显示单位）":"（"+(converterMetres?"m":"mm")+" / "+(converterOutputFormat=="quaternion"?"qw qx qy qz":converterOutputFormat=="euler"?robotConvention:"旋转向量")+"）");
  if(converterResult==null){converterOutput.Clear();ConverterSetBusy();return;}try{if(converterOutputKind=="joints"){var g=(Dictionary<string,object>)converterResult["geometry"];converterOutput.Text=RobotValueCodec.Line(Numbers(g["joint_positions"]).Select((v,i)=>RPJointDisplay(i,v)));}else{var p=Numbers(Json.Value(converterResult,converterOutputKind));if(p.Length!=7)throw new Exception("工件输出需要设置抓取关系。");converterOutput.Text=RobotValueCodec.WritePose(p,converterOutputFormat,robotConvention,converterMetres,converterRadians);}}catch(Exception ex){converterOutput.Clear();converterHint.Text=ex.Message;}ConverterSetBusy();}
 void ConverterCopy(bool tcp){string text=tcp?converterTcp.Text:converterOutput.Text;if(robotBusy||text.Length==0||(tcp?robotDirty:converterResult==null))throw new Exception("请先完成当前输入的转换。");Clipboard.SetText(text);RPNote(tcp?"已复制工具 TCP：XYZ mm + qw qx qy qz。":"已复制一整组数值，不含名称或说明。");}
 void ConverterIdleError(){if(converterSubmitted==converterRevision){converterResult=null;converterOutput.Clear();converterPending=false;}if(converterPending){converterTimer.Stop();converterTimer.Start();}ConverterSetBusy();}
 Model3DGroup robotPoseFrames;GeometryModel3D[] robotTcpAxes,robotObjectAxes;
 void RPUpdateFrames(Dictionary<string,object> row){
  if(robotPoseFrames==null){robotPoseFrames=new Model3DGroup();robotTcpAxes=RPAxes(.12);robotObjectAxes=RPAxes(.075);foreach(var m in robotTcpAxes.Concat(robotObjectAxes))robotPoseFrames.Children.Add(m);}if(!robotModels.Children.Contains(robotPoseFrames))robotModels.Children.Add(robotPoseFrames);
  var g=(Dictionary<string,object>)row["geometry"];var baseFrame=CorrectionMath.Matrix(Numbers(g["robot_base_pose"]));var tcp=CorrectionMath.Matrix(Numbers(g["tcp_pose"]));var obj=Numbers(row["workpiece"]);
  for(int i=0;i<3;i++){var offset=CorrectionMath.Identity();offset[i,3]=.06;robotTcpAxes[i].Transform=VizPoseTransform(CorrectionMath.Pose(CorrectionMath.Mul(tcp,offset)));if(obj.Length==7){if(!robotPoseFrames.Children.Contains(robotObjectAxes[i]))robotPoseFrames.Children.Add(robotObjectAxes[i]);offset[i,3]=.0375;robotObjectAxes[i].Transform=VizPoseTransform(CorrectionMath.Pose(CorrectionMath.Mul(CorrectionMath.Mul(baseFrame,CorrectionMath.Matrix(obj)),offset)));}else robotPoseFrames.Children.Remove(robotObjectAxes[i]);}
 }
 GeometryModel3D[] RPAxes(double length){var result=new GeometryModel3D[3];for(int i=0;i<3;i++){var size=new[]{.0018,.0018,.0018};size[i]=length/2;var model=BuildVizMesh(new Dictionary<string,object>{{"half_lengths",size},{"pose",new[]{0.0,0,0,1,0,0,0}},{"color",new[]{"#F47979","#76D9A0","#73B6FF"}[i]}});result[i]=new GeometryModel3D(model.Geometry,model.Material){BackMaterial=model.BackMaterial};}return result;}
}
}
