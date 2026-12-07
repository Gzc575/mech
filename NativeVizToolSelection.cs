using System;using System.Collections.Generic;using System.IO;using System.Linq;using System.Text;using System.Threading.Tasks;using System.Windows;using System.Windows.Controls;using System.Windows.Controls.Primitives;using System.Windows.Media;using System.Windows.Media.Media3D;
namespace MechMindExportTool {public partial class Tool {
 Window sceneToolPicker;bool sceneToolReadBusy;int sceneToolReadEpoch;
 Dictionary<string,object> SceneVizToolBinding{get{return sceneEntry==null?null:Json.Value(sceneEntry.config,"viz_tool_binding") as Dictionary<string,object>;}}
 async Task<Dictionary<string,object>> SceneToolProcess(string script,object data,bool geometry=false,string runtime=null){string folder=Path.Combine(cacheFolder,"scene_viz_tools");Directory.CreateDirectory(folder);string file=Path.Combine(folder,Guid.NewGuid().ToString("N")+".json");File.WriteAllText(file,Json.Write(data),new UTF8Encoding(false));try{return await SceneProcess(runtime??(geometry?SceneRuntimePython():Python()),"-I -X utf8 -B "+Quote(Path.Combine(home,"程序",script))+" "+Quote(file));}finally{try{File.Delete(file);}catch{}}}
 async void SceneChooseVizTool(bool currentOnly=false,Action after=null){
  if(sceneToolReadBusy||sceneBusy||sceneRepeatRunning)return;
  if(sceneToolPicker!=null){sceneToolPicker.Activate();return;}
  if(!liveConnected&&!RPSelectSource())return;
  int epoch=++sceneToolReadEpoch;sceneToolReadBusy=true;SLNote("正在读取 Viz 工具列表…");
  try{
   object selected=new{pid=robotSourcePid,project=liveConnected?liveProject:"",service_port=liveConnected?liveServicePort:0};
   var list=await SceneToolProcess("scene_viz_tool.py",new{action="list",source=selected});
   var source=Json.Value(list,"source") as Dictionary<string,object>;var tools=Json.Rows(Json.Value(list,"tools")).ToList();
   if(currentOnly&&Json.Bool(list,"runtime_config_available")){var tool=tools.FirstOrDefault(t=>Json.Bool(t,"current"));if(tool==null)throw new Exception("Viz 当前未启用夹具，请从工具列表选择。");await SceneUseVizTool(source,tool,after);return;}
   SceneShowVizToolPicker(list,after);
  }catch(Exception ex){SLNote("夹具未读取："+ex.GetBaseException().Message);}finally{if(epoch==sceneToolReadEpoch)sceneToolReadBusy=false;}
 }
 void SceneShowVizToolPicker(Dictionary<string,object> list,Action after=null){var source=Json.Value(list,"source") as Dictionary<string,object>;var tools=Json.Rows(Json.Value(list,"tools")).ToList();
   var root=new DockPanel{Margin=new Thickness(18)};var footer=new StackPanel();DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);var status=SLText("");footer.Children.Add(status);var buttons=new WrapPanel();footer.Children.Add(buttons);
   var rows=new ListBox{MinHeight=190};var items=new Dictionary<ListBoxItem,Dictionary<string,object>>();
   foreach(var tool in tools){var box=new StackPanel{Margin=new Thickness(7)};box.Children.Add(SLText(Json.Str(tool,"name")+(Json.Bool(tool,"current")?(Json.Bool(list,"runtime_config_available")?" · 当前启用":" · 工程保存时选用"):""),true));box.Children.Add(SLText((Json.Str(tool,"model_name").Length==0?"未配置外形模型":Json.Str(tool,"model_name")+(Json.Bool(tool,"available")?"":" · 模型缺失"))));var item=new ListBoxItem{Content=box};items[item]=tool;rows.Items.Add(item);if(Json.Bool(tool,"current"))rows.SelectedItem=item;}
   var body=new DockPanel();root.Children.Add(body);var heading=new StackPanel();DockPanel.SetDock(heading,Dock.Top);body.Children.Add(heading);heading.Children.Add(SLText("从 Viz 读取夹具",true));heading.Children.Add(SLText(Json.Str(source,"project")));if(Json.Str(list,"message").Length>0)heading.Children.Add(SLText(Json.Str(list,"message")));var details=SLText("");DockPanel.SetDock(details,Dock.Bottom);body.Children.Add(details);body.Children.Add(rows);
   rows.SelectionChanged+=(s,e)=>{
    var item=rows.SelectedItem as ListBoxItem;
    details.Text=item==null?"":SceneVizToolPoseDetails(items[item]);
   };
   var use=SLButton("选用夹具",async()=>{if(sceneToolReadBusy)return;var item=rows.SelectedItem as ListBoxItem;if(item==null){status.Text="请选择一个夹具。";return;}int epoch=++sceneToolReadEpoch;sceneToolReadBusy=true;rows.IsEnabled=false;try{await SceneUseVizTool(source,items[item],null,()=>sceneToolPicker!=null);var picker=sceneToolPicker;if(picker!=null)picker.Close();if(after!=null)await SceneAfterToolPreview(after);}catch(Exception ex){status.Text=ex.GetBaseException().Message;SLNote("夹具选择："+ex.GetBaseException().Message);}finally{if(epoch==sceneToolReadEpoch)sceneToolReadBusy=false;rows.IsEnabled=true;}},true);buttons.Children.Add(use);buttons.Children.Add(SLButton("取消",()=>sceneToolPicker.Close()));
   sceneToolPicker=SceneDialog("MECH-GZC · Viz 夹具",new StackPanel());sceneToolPicker.Content=root;sceneToolPicker.Width=760;sceneToolPicker.Height=620;sceneToolPicker.Closed+=(s,e)=>sceneToolPicker=null;sceneToolPicker.ContentRendered+=(s,e)=>rows.ScrollIntoView(rows.SelectedItem);if(rows.SelectedItem==null&&rows.Items.Count>0)rows.SelectedIndex=0;else rows.RaiseEvent(new SelectionChangedEventArgs(Selector.SelectionChangedEvent,new object[0],new object[0]));sceneToolPicker.Show();
 }
 string SceneVizToolPoseDetails(Dictionary<string,object> tool){
  var mount=Numbers(Json.Value(tool,"model_in_flange"));
  var tcp=Numbers(Json.Value(tool,"tcp_in_flange"));
  return Json.Str(tool,"definition_source")+"\n相对法兰 · XYZ mm / qw qx qy qz"+
   "\n模型安装："+(mount.Length==7?ScenePoseLine(mount):"未提供")+
   "\nTCP："+(tcp.Length==7?ScenePoseLine(tcp):"未配置");
 }
 async Task SceneUseVizTool(Dictionary<string,object> source,Dictionary<string,object> tool,Action after,Func<bool> accept=null){
  if(sceneBusy||sceneRepeatRunning)throw new Exception("当前定位任务正在进行。");
  Dictionary<string,object> result;SceneBusy(true);try{SLNote("正在读取夹具原始模型…");result=await SceneToolProcess("scene_viz_tool.py",new{action="select",source=source,key=Json.Str(tool,"key"),revision=Json.Str(tool,"revision")});result["cache"]=Path.Combine(cacheFolder,"scene_viz_tools","models");result=await SceneToolProcess("viz_tool_model.py",result,true);}finally{SceneBusy(false);}
  if(accept!=null&&!accept())throw new Exception("已取消选择，原模型保留。");SceneEndVizPickView();SceneHighlightViz(null);SceneAdoptVizTool(result);await SceneAfterToolPreview(()=>{if(sceneTcpPick!=null){sceneTcpPick.IsChecked=true;SceneBeginTcpPick();}sceneToolReadBusy=false;if(after!=null)after();});
 }
 async Task SceneAfterToolPreview(Action after){var selected=sceneEntry;var until=DateTime.UtcNow.AddSeconds(30);while(sceneBusy&&sceneEntry==selected&&DateTime.UtcNow<until)await Task.Delay(60);if(sceneEntry!=selected)throw new Exception("当前夹具已更换，请重新打开选面。");if(sceneBusy)throw new Exception("夹具已选用，预览仍在载入；完成后点击面尺寸 / TCP。");after();}
 void SceneAdoptVizTool(Dictionary<string,object> result){
  var tool=Json.Value(result,"tool") as Dictionary<string,object>;var source=Json.Value(result,"source") as Dictionary<string,object>;if(tool==null||source==null||!File.Exists(Json.Str(result,"stl")))throw new Exception("夹具模型未完整返回。");
  string keyId=Json.Str(tool,"key"),project=Json.Str(source,"project");var entry=sceneEntries.FirstOrDefault(x=>{var b=Json.Value(x.config,"viz_tool_binding") as Dictionary<string,object>;return b!=null&&Json.Str(Json.Value(b,"tool") as Dictionary<string,object>,"key")==keyId&&Json.Str(Json.Value(b,"source") as Dictionary<string,object>,"project")==project;});SaveSceneCurrent();var previous=entry==null?sceneEntry:entry;var definition=entry==null?null:Json.Value(entry.config,"tcp_definition") as Dictionary<string,object>;var cfg=previous==null?new Dictionary<string,object>():new Dictionary<string,object>(previous.config);foreach(string key in new[]{"initial_pose","roi","cloud_region","model_region","tcp_definition","project_bindings","capture_snapshot","viz_object_binding","viz_tool_binding"})cfg.Remove(key);
  var binding=new Dictionary<string,object>{{"source",source},{"tool",tool},{"source_sha256",Json.Str(result,"source_sha256")},{"stl_sha256",Json.Str(result,"stl_sha256")}};cfg["viz_tool_binding"]=binding;cfg["stl"]=Json.Str(result,"stl");cfg["stl_scale"]=1.0;cfg["fixture_target"]=true;cfg["viz_project"]=Json.Str(source,"project");
  double[] initial=Numbers(Json.Value(result,"robot_base_world")).Length==7&&Numbers(Json.Value(result,"model_in_base")).Length==7?SceneVizInitial(CorrectionMath.Pose(CorrectionMath.Mul(CorrectionMath.Matrix(Numbers(Json.Value(result,"robot_base_world"))),CorrectionMath.Matrix(Numbers(Json.Value(result,"model_in_base"))))),Numbers(Json.Value(result,"robot_base_world"))):null;if(initial!=null)cfg["initial_pose"]=initial;
  if(definition!=null&&Json.Str(definition,"stl_sha256")==Json.Str(result,"stl_sha256")&&Json.Str(definition,"unit")=="m")cfg["tcp_definition"]=definition;SceneRetireImport();if(entry==null){entry=new SceneObjectEntry();sceneEntries.Add(entry);sceneObjects.Items.Add(entry);}entry.name=Json.Str(tool,"name");entry.config=cfg;bool reselect=sceneObjects.SelectedItem==entry;sceneObjects.SelectedItem=entry;if(reselect)sceneEntry=null;if(sceneEntry!=entry)SceneSelect(entry);sceneCaptureSnapshot=null;SceneInvalidate();SceneVizBindingUi();SaveSceneLibrary(false);SLNote("已选用 Viz 夹具："+entry.name+"。可打开面尺寸 / TCP 选面；拍照核对后按原流程计算 TCP。");
 }
}}
