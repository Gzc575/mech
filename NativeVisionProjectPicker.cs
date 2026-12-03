using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace MechMindExportTool {
sealed class RegisteredVisionProject {
 public string Name {get;private set;}
 public int Number {get;private set;}
 public RegisteredVisionProject(string name,int number){Name=name;Number=number;}
 public override string ToString(){return Number==0?Name:Name+" · #"+Number;}
}

public partial class Tool {
 static RegisteredVisionProject[] ReadRegisteredVisionProjects(string solution){
  if(String.IsNullOrWhiteSpace(solution))return new RegisteredVisionProject[0];
  string manifest=Path.GetExtension(solution).Equals(".msoln",StringComparison.OrdinalIgnoreCase)?solution:Path.Combine(solution,".msoln");
  var source=new FileInfo(manifest);
  if(!source.Exists)throw new InvalidOperationException("请选择包含 .msoln 的 Vision 方案。");
  if(source.Length>4*1024*1024)throw new InvalidOperationException("方案清单过大。");
  var projects=Json.Value(Json.Read(File.ReadAllText(manifest)),"vis_projects") as Dictionary<string,object>;
  if(projects==null)return new RegisteredVisionProject[0];
  var rows=new List<RegisteredVisionProject>();
  foreach(var item in projects){
   if(!(item.Value is int)||String.IsNullOrWhiteSpace(item.Key))continue;
   int number=(int)item.Value;
   if(number>0&&rows.Any(row=>row.Number==number))throw new InvalidOperationException("方案存在重复的 Vision 工程编号，请在 Vision 核对登记。");
   if(number>0)rows.Add(new RegisteredVisionProject(item.Key,number));
  }
  return rows.OrderBy(row=>row.Number).ToArray();
 }

 Func<RegisteredVisionProject> AddVisionProjectPicker(Panel host,bool useVizBinding=false){
  var current=E<TextBox>("Solution");
  var title=SLText("Vision 工程");host.Children.Add(title);
  var row=new WrapPanel();host.Children.Add(row);
  var choices=new ComboBox{MinWidth=225,Margin=new Thickness(0,0,6,4)};
  System.Windows.Automation.AutomationProperties.SetName(choices,"Vision 工程");
  row.Children.Add(choices);
  var status=SLText("");status.TextWrapping=TextWrapping.Wrap;host.Children.Add(status);
  string manual="",loaded="";
  Func<string> source=()=>manual.Length>0?manual:current.Text.Trim();
  Action reload=()=>{
   var selected=choices.SelectedItem as RegisteredVisionProject;
   var root=source();
   if(root!=loaded)selected=null;
   loaded=root;
   choices.ToolTip=root.Length>0?root:null;
   choices.Items.Clear();
   if(useVizBinding)choices.Items.Add(new RegisteredVisionProject("沿用当前方案的 Viz 绑定",0));
   try{
    var projects=ReadRegisteredVisionProjects(root);
    foreach(var project in projects)choices.Items.Add(project);
    status.Text=projects.Length>0?"":root.Length==0?"请选择 Vision 方案。":"该方案没有登记的 Vision 工程。";
    var same=choices.Items.OfType<RegisteredVisionProject>().FirstOrDefault(project=>selected!=null&&project.Name==selected.Name&&project.Number==selected.Number);
    if(same!=null)choices.SelectedItem=same;
    else if(projects.Length==1)choices.SelectedItem=projects[0];
    else if(choices.Items.Count==1)choices.SelectedIndex=0;
   }catch(Exception error){status.Text=error.GetBaseException().Message;}
  };
  row.Children.Add(SLButton("选方案",()=>{
   string picked=PickFolder("选择包含 .msoln 的 Vision 方案",source());
   if(picked==null)return;
   manual=picked;reload();
  }));
  choices.DropDownOpened+=(s,e)=>reload();
  choices.Loaded+=(s,e)=>reload();
  choices.IsVisibleChanged+=(s,e)=>{if(choices.IsVisible&&loaded!=source())reload();};
  reload();
  return ()=>{
   var selected=choices.SelectedItem as RegisteredVisionProject;
   if(selected==null||loaded!=source())throw new InvalidOperationException("请选择要触发的 Vision 工程。");
   if(selected.Number==0&&useVizBinding)return selected;
   if(!ReadRegisteredVisionProjects(source()).Any(project=>project.Name==selected.Name&&project.Number==selected.Number))
    throw new InvalidOperationException("Vision 工程登记已变化，请重新选择。");
   return selected;
  };
 }
}
}
