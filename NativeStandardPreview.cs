using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace MechMindExportTool {
public partial class Tool {
 FrameworkElement visionPreviewPanel,vizPreviewPanel;

 StackPanel BuildStandardResultPreview(bool vision){
  var body=new StackPanel();
  body.Children.Add(SLText(vision?"Vision · 本地回包预览":"Viz · 工程与路径预览",true));
  var note=SLText(vision?"支持单批 100（工具位姿格式）或 102 文本回包。":
   "工程记录连线、分支与 IO 节点。200 / 205 回包单独显示路径点。");
  note.TextWrapping=TextWrapping.Wrap;
  body.Children.Add(note);
  var choices=new ComboBox{MinWidth=165};
  if(!vision){choices.Items.Add("回包为工具位姿");choices.Items.Add("回包为关节角");choices.SelectedIndex=0;}
  var scope=SLField(body,"回包已核对的参考系","未核对");
  var actions=new WrapPanel();
  if(!vision)actions.Children.Add(choices);
  body.Children.Add(actions);
  var status=SLText("尚未读取");
  status.TextWrapping=TextWrapping.Wrap;
  body.Children.Add(status);
  var grid=new DataGrid{IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,
   MinHeight=76,MaxHeight=240,Visibility=Visibility.Collapsed};
  StationSetupAppearance.Table(grid,null);
  body.Children.Add(grid);
  var detail=SLText("");
  detail.TextWrapping=TextWrapping.Wrap;
  body.Children.Add(detail);
  Dictionary<string,object> result=null;
  bool waiting=false,isGraph=false;
  var export=SLButton("打开离线程序导出",()=>{
   if(result!=null&&isGraph)ShowRobotProgramExport(false,Json.Str(result,"source"),Json.Str(result,"digest"));
  });
  export.IsEnabled=false;
  if(!vision)actions.Children.Add(export);
  Action<bool> setColumns=graph=>{
   grid.Columns.Clear();
   var fields=graph?new[]{new[]{"范围","Scope"},new[]{"节点","No"},new[]{"名称","Name"},new[]{"类型","Kind"},
    new[]{"发送点","Send"},new[]{"出口 → 目标","Links"},new[]{"状态","Hint"}}:
    new[]{new[]{"点","No"},new[]{"段","Segment"},new[]{"类型","Kind"},new[]{"原始数值","Values"},
    new[]{"标签","Label"},new[]{"工具","Tool"},new[]{"说明","Hint"}};
   foreach(var f in fields)grid.Columns.Add(new DataGridTextColumn{Header=f[0],Binding=new Binding("["+f[1]+"]")});
  };
  Action clear=()=>{
   result=null;grid.ItemsSource=null;grid.Visibility=Visibility.Collapsed;status.ToolTip=null;
   export.IsEnabled=false;detail.Text="";
  };
  grid.SelectionChanged+=(s,e)=>{
   var row=grid.SelectedItem as Dictionary<string,object>;
   if(row==null){detail.Text="";return;}
   detail.Text=isGraph?Json.Str(row,"Scope")+" · "+Json.Str(row,"Kind")+" · "+Json.Str(row,"Links"):
    "第 "+Json.Str(row,"Segment")+" 段 · "+Json.Str(row,"Kind")+" · "+Json.Str(row,"Values")+
    " · 标签 "+Json.Str(row,"Label")+" · 工具 "+Json.Str(row,"Tool");
  };
  Func<string,string,bool,Task> read=async(kind,path,solution)=>{
   if(waiting||path==null)return;
   bool graph=kind=="workflow";
   string repr=vision||choices.SelectedIndex==0?"tcp":"joint";
   string frame=scope.Text.Trim();
   clear();waiting=true;actions.IsEnabled=false;scope.IsEnabled=false;
   status.Text="正在读取 "+Path.GetFileName(path)+"…";
   try{
    result=await ReadStandardPreview(kind,path,solution,repr);
    status.ToolTip=Json.Str(result,"source");
    isGraph=graph;
    var rows=Json.Rows(Json.Value(result,graph?"nodes":"points"));
    setColumns(graph);
    grid.ItemsSource=rows;
    grid.Visibility=rows.Count>0?Visibility.Visible:Visibility.Collapsed;
    if(graph){
     var capability=Json.Value(result,"export") as Dictionary<string,object>;
     export.IsEnabled=Json.Bool(capability,"allowed");
     status.Text=Path.GetFileName(Json.Str(result,"source"))+" · "+Json.Str(result,"model")+" · "+rows.Count+
      " 个可达节点\n"+(export.IsEnabled?"可打开现有导出器 · ":"已阻止导出 · ")+Json.Str(capability,"reason");
    }else{
     status.Text=Path.GetFileName(path)+" · 指令 "+Json.Str(result,"command")+" · "+Json.Str(result,"segments")+
      " 段 · "+rows.Count+" 点 · "+(repr=="joint"?"关节角度 °":"XYZ mm / Rx Ry Rz ° · "+(frame.Length==0?"参考系未核对":frame))+
      (rows.Count==0?" · 本批无点":"")+" · 文件修改 "+File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm:ss")+" · 离线回包";
    }
   }catch(Exception error){clear();status.Text=error.GetBaseException().Message;}
   finally{waiting=false;actions.IsEnabled=true;scope.IsEnabled=true;}
  };
  choices.SelectionChanged+=(s,e)=>{if(!waiting){clear();status.Text="返回类型已切换，请重新导入本批回包。";}};
  actions.Children.Add(SizeStationAction(SLButton("导入本地回包",async()=>{
   string path=PickFile("标准接口文本回包 (*.txt;*.csv)|*.txt;*.csv");
   await read(vision?"vision":"viz",path,false);
  },true)));
  if(!vision){
   actions.Children.Add(SizeStationAction(SLButton("读取已保存 Viz",async()=>{
    string path=PickFile("已保存的 Viz 工程 (*.viz;*.json)|*.viz;*.json");
    await read("workflow",path,false);
   })));
   actions.Children.Add(SizeStationAction(SLButton("读取当前方案",async()=>{
    string root=StationIoRoot;
    if(root.Length==0){status.Text="未选择方案，可直接读取已保存的 Viz 文件。";return;}
    await read("workflow",root,true);
   })));
  }
  return body;
 }

 async Task<Dictionary<string,object>> ReadStandardPreview(string kind,string path,bool solution,string representation){
  string file=Path.Combine(cacheFolder,"station_requests",Guid.NewGuid().ToString("N")+".json");
  StationWrite(file,new{kind=kind,path=path,solution=solution,representation=representation});
  try{
   return await SceneProcess(ExportPython(),"-I -X utf8 -B "+
    Quote(Path.Combine(home,"程序","standard_preview.py"))+" "+Quote(file));
  }finally{File.Delete(file);}
 }
}
}
