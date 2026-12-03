using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace MechMindExportTool {
public partial class Tool {
 FrameworkElement EstunLocalPreview(out Action<string,string,int,double[],int,int> update,out Func<int> waitPort){
  string source="",data="";
  var root=new StackPanel();
  var label=SLText("打开本地 ERP 查看定点和指令。源文件只读。");
  label.TextWrapping=TextWrapping.Wrap;
  var programText=new TextBox{IsReadOnly=true,AcceptsReturn=true,Height=160,
   FontFamily=new FontFamily("Consolas"),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
  var details=SLText("");
  details.TextWrapping=TextWrapping.Wrap;
  var runtime=SLText("");
  runtime.TextWrapping=TextWrapping.Wrap;
  var mapping=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
  string waitingSignal="";
  var port=new TextBox{Width=78,Margin=new Thickness(0,0,7,7)};
  var bind=SLButton("绑定此等待信号的 DI 端口",()=>{
   int value;
   if(waitingSignal.Length==0||!int.TryParse(port.Text,out value)||value<1){
    details.Text="请在控制器等待对应信号时填写已核对的物理 DI 端口。";
    return;
   }
   mapping[waitingSignal]=value;
   details.Text=waitingSignal+" · 已绑定物理 DI"+value;
  });
  var stage=new Grid{Height=245,Margin=new Thickness(0,8,0,8),
   Background=new SolidColorBrush(Color.FromRgb(20,33,47)),ClipToBounds=true};
  var camera=new PerspectiveCamera{FieldOfView=45};
  var orbit=new GzcOrbitController(camera);
  orbit.SyncLegacy(-45,25,new Point3D(),1.2);
  orbit.Bind(stage,()=>{});
  var model=new Model3DGroup();
  var viewport=new Viewport3D{Camera=camera};
  viewport.Children.Add(new ModelVisual3D{Content=model});
  stage.Children.Add(viewport);
  double[] target=null;
  Action fit=()=>{
   var bounds=model.Bounds;
   if(bounds.IsEmpty)return;
   orbit.Center=new Point3D(bounds.X+bounds.SizeX/2,bounds.Y+bounds.SizeY/2,bounds.Z+bounds.SizeZ/2);
   orbit.Distance=GzcOrbitController.FitDistance(bounds,stage.RenderSize,camera.FieldOfView);
   orbit.Apply(true);
  };
  GzcViewNavigation.Add(stage,orbit,()=>{},fit);
  Action render=()=>{
   model.Children.Clear();
   model.Children.Add(new AmbientLight(Colors.White));
   AddCameraReviewAxes(model,new[]{0.0,0,0,1,0,0,0},.15);
   if(target!=null)AddCameraReviewAxes(model,new[]{target[0]/1000,target[1]/1000,target[2]/1000,1,0,0,0},.08);
   fit();
  };
  programText.SelectionChanged+=(s,e)=>{
   target=null;
   int index=programText.GetLineIndexFromCharacterIndex(programText.CaretIndex);
   string line=index<0?"":programText.GetLineText(index);
   var move=Regex.Match(line,@"^\s*Mov(?:J|L)\s*[({]\s*(?:P\s*=\s*)?t_l\.([A-Za-z_][A-Za-z0-9_]*)\s*[,)}]",RegexOptions.IgnoreCase);
   string name=move.Success?move.Groups[1].Value:"";
   var entry=Regex.Matches(data,@"(?m)^\s*"+Regex.Escape(name)+@"\s*=\s*\{([^\r\n]+)$");
   if(name.Length==0)details.Text="选择一条引用本地定点的 MovJ 或 MovL。";
   else if(entry.Count!=1)details.Text=name+" · 对应 ERD 定点未唯一找到。";
   else{
    string definition=entry[0].Groups[1].Value;
    bool cartesian=Regex.IsMatch(definition,@"_type\s*=\s*""CPOS""");
    bool joint=Regex.IsMatch(definition,@"_type\s*=\s*""APOS""");
    string[] keys=cartesian?new[]{"x","y","z","a","b","c"}:new[]{"a1","a2","a3","a4","a5","a6"};
    var values=keys.Select(key=>EstunPointValue(definition,key)).ToArray();
    if((cartesian||joint)&&values.All(value=>value.HasValue)){
     double[] point=values.Select(value=>value.Value).ToArray();
     details.Text=name+(cartesian?" · XYZ (mm) / ABC (°) · 程序坐标":" · J1–J6 (°) · 关节点")+
      "\n"+String.Join(" / ",point.Select(value=>value.ToString("0.###")));
     if(cartesian)target=point;
     else details.Text+="\n关节点需要对应机器人运动学才能显示三维姿态。";
    }else details.Text=name+" · 定点数据不完整。";
   }
   render();
  };
  root.Children.Add(SLButton("打开本地 ERP",()=>{
   var pick=new Microsoft.Win32.OpenFileDialog{Filter="埃斯顿原生程序 (*.erp)|*.erp",CheckFileExists=true};
   if(pick.ShowDialog(estunProgramWindow)!=true)return;
   try{
    var erd=Path.ChangeExtension(pick.FileName,".erd");
    if(new FileInfo(pick.FileName).Length>2*1024*1024||(File.Exists(erd)&&new FileInfo(erd).Length>2*1024*1024))
     throw new InvalidDataException("程序或点位数据文件超过 2 MiB。");
    string content=File.ReadAllText(pick.FileName);
    data=File.Exists(erd)?File.ReadAllText(erd):"";
    source=pick.FileName;
    mapping.Clear();
    waitingSignal="";
    label.Text=Path.GetFileName(source)+" · 本地副本";
    programText.Text=content;
   }catch(Exception error){label.Text=error.Message;}
  }));
  root.Children.Add(label);
  root.Children.Add(programText);
  root.Children.Add(details);
  root.Children.Add(stage);
  root.Children.Add(runtime);
  var mappingRow=new WrapPanel();
  mappingRow.Children.Add(port);
  mappingRow.Children.Add(bind);
  root.Children.Add(mappingRow);
  mappingRow.Visibility=Visibility.Collapsed;
  waitPort=()=>{
   int mapped;
   return mapping.TryGetValue(waitingSignal,out mapped)?mapped:0;
  };
  update=(project,program,line,worldTcp,diIndex,diValue)=>{
   waitingSignal="";
   mappingRow.Visibility=Visibility.Collapsed;
   runtime.Text=worldTcp.Length==3?"控制器实测 TCP · 世界坐标 (mm) · "+
    String.Join(" / ",worldTcp.Select(value=>value.ToString("0.###"))):"";
   if(source.Length==0||line<=0||line>programText.LineCount||
      !String.Equals(Path.GetFileNameWithoutExtension(source),program,StringComparison.OrdinalIgnoreCase)||
      !String.Equals(Path.GetFileNameWithoutExtension(Path.GetDirectoryName(source)),project,StringComparison.OrdinalIgnoreCase))return;
   string instruction=programText.GetLineText(line-1).Trim();
   if(!Regex.IsMatch(instruction,@"^Wait(?:DI|AI|SimDI|SimAI|DI8421|SimDI8421|Condition)\s*[(\{]",RegexOptions.IgnoreCase))return;
   var condition=Regex.Match(instruction,@"^WaitDI\s*\(\s*([\w.]+)\s*,\s*([01])\s*,\s*(\d+)\s*,",
    RegexOptions.IgnoreCase);
   string summary=instruction;
   if(condition.Success){
    waitingSignal=condition.Groups[1].Value;
    mappingRow.Visibility=Visibility.Visible;
    int mapped;
    string sample=mapping.TryGetValue(waitingSignal,out mapped)&&mapped==diIndex&&diValue>=0?
     "DI"+diIndex+" 当前 "+diValue:"当前值未读回";
    summary=waitingSignal+" · "+sample+" → 目标 "+condition.Groups[2].Value+
     " · "+(condition.Groups[3].Value=="0"?"无超时":"超时 "+condition.Groups[3].Value+" ms");
   }
   runtime.Text+=(runtime.Text.Length>0?"\n":"")+"本地源码第 "+line+" 行 · "+summary+" · 柜内正文待核对";
  };
  render();
  return new Expander{Header="定点与等待条件",Content=root,IsExpanded=false,Margin=new Thickness(0,8,0,0)};
 }

 static double? EstunPointValue(string text,string key){
  var rows=Regex.Matches(text,@"(?:^|[,}])\s*"+key+@"\s*=\s*([+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?)\s*(?=[,}])");
  double value;
  return rows.Count==1&&double.TryParse(rows[0].Groups[1].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out value)
   &&!Double.IsInfinity(value)?(double?)value:null;
 }
}
}
