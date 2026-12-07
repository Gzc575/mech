using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace MechMindExportTool {
public partial class Tool {
 static readonly Dictionary<string,string> robotCatalogAdapters=new Dictionary<string,string>{
  {"ABB","abb_rws"},{"DENSO","denso_bcap"},{"UR","ur_dashboard"},{"ROKAE","rokae_xcore"},{"YASKAWA","yaskawa_hses"}
 };
 static readonly Dictionary<string,string> robotCatalogBrandNames=new Dictionary<string,string>{
  {"ESTUN","埃斯顿"},{"YASKAWA","安川"},{"FANUC","发那科"},{"KUKA","库卡"},{"KAWASAKI","川崎"},
  {"MELFA","三菱"},{"STAUBLI","史陶比尔"},{"NACHI","那智"},{"UR","优傲"},{"DENSO","电装"},
  {"ROKAE","珞石"},{"EFORT","埃夫特"},{"INOVANCE","汇川"},{"JAKA","节卡"},{"AUBO","遨博"},{"ELITE","艾利特"}
 };

 static string RobotCatalogBrand(string code){
  string name;
  return robotCatalogBrandNames.TryGetValue(code,out name)?name+" · "+code:code;
 }

 void ShowRobotModelCatalog(){ShowRobotModelCatalog(false);}

 void ShowRobotModelCatalog(bool fromStandard){
  var panel=new StackPanel();
  var title=SLText("机器人型号库",true);title.FontSize=24;panel.Children.Add(title);
  var summary=SLText("正在读取官方型号目录…");
  panel.Children.Add(summary);
  var layout=new Grid{Margin=new Thickness(0,5,0,0)};
  layout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(170)});
  layout.ColumnDefinitions.Add(new ColumnDefinition());
  layout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(200)});
  panel.Children.Add(layout);
  var filters=new StackPanel();
  var search=new TextBox{Margin=new Thickness(0,0,0,10),Padding=new Thickness(8)};
  System.Windows.Automation.AutomationProperties.SetName(search,"搜索型号");
  var brands=new ComboBox{Margin=new Thickness(0,0,0,10)};
  System.Windows.Automation.AutomationProperties.SetName(brands,"机器人品牌");
  var axes=new ComboBox{Margin=new Thickness(0,0,0,8)};
  System.Windows.Automation.AutomationProperties.SetName(axes,"可动轴数");
  filters.Children.Add(SLText("品牌"));filters.Children.Add(brands);
  filters.Children.Add(SLText("型号关键词"));filters.Children.Add(search);
  filters.Children.Add(SLText("可动轴数"));filters.Children.Add(axes);
  layout.Children.Add(SLCard(filters));
  var cards=new WrapPanel();
  var results=new DockPanel{Margin=new Thickness(12,0,12,0)};
  Grid.SetColumn(results,1);layout.Children.Add(results);
  var footer=new WrapPanel();
  var more=new Button{Content="下一页",Margin=new Thickness(0,0,8,8)};
  var previous=new Button{Content="上一页",Margin=new Thickness(0,0,8,8)};
  var pagesText=SLText("");
  footer.Children.Add(previous);footer.Children.Add(pagesText);footer.Children.Add(more);
  DockPanel.SetDock(footer,Dock.Bottom);results.Children.Add(footer);
  var modelScroll=new ScrollViewer{Content=cards,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
  results.Children.Add(modelScroll);
  var dialog=SceneDialog("机器人型号与控制柜",panel);
  dialog.Width=1100;dialog.Height=760;dialog.MinWidth=850;
  dialog.SizeChanged+=(sender,args)=>layout.Height=Math.Max(250,dialog.ActualHeight-180);
  if(!fromStandard&&controlWindow!=null&&controlWindow.IsVisible)dialog.Owner=controlWindow;
  var sources=new List<string>();
  var models=new List<Dictionary<string,object>>();
  var detail=new StackPanel();
  detail.Children.Add(SLText("所选机器人",true));
  var selection=SLText("点选型号卡片查看控制柜能力。");
  detail.Children.Add(selection);
  var selectedImage=new Image{Height=125,Stretch=System.Windows.Media.Stretch.Uniform,Visibility=Visibility.Collapsed};
  detail.Children.Add(selectedImage);
  Dictionary<string,object> chosen=null;
  var use=SLButton("使用此型号",()=>{
   if(chosen==null||controlConnected||controlBusy)return;
   string protocol;
   string brand=Json.Str(chosen,"brand");
   if(fromStandard&&brand=="ESTUN")protocol=EstunProgramAdapter;
   else if(!robotCatalogAdapters.TryGetValue(brand,out protocol))return;
   if(fromStandard)UseStandardRobotModel(chosen,protocol);
   else{
    SelectRobotControlAdapter(protocol);
    controlProfileName.Text=Json.Str(chosen,"id");
    controlCatalogModel.Text=Json.Str(chosen,"name");
   }
   dialog.DialogResult=true;
  },true);
  use.IsEnabled=false;detail.Children.Add(use);
  var detailCard=SLCard(detail);
  Grid.SetColumn(detailCard,2);layout.Children.Add(detailCard);
  string active="",catalogStatus="";
  bool loading=false,updating=false;
  int page=0;
  const int pageSize=24;
  Action render=()=>{
   if(updating)return;
   var selectedFilter=brands.SelectedItem as ComboBoxItem;
   string keyword=search.Text.Trim(),brand=selectedFilter==null?"":Convert.ToString(selectedFilter.Tag),axis=axes.SelectedItem as string;
   var filtered=models.Where(row=>
    (keyword.Length==0||(Json.Str(row,"name")+" "+Json.Str(row,"id")+" "+RobotCatalogBrand(Json.Str(row,"brand"))).IndexOf(keyword,StringComparison.OrdinalIgnoreCase)>=0)&&
    (brand.Length==0||Json.Str(row,"brand")==brand)&&
    (axis==null||axis=="所有轴数"||Json.Num(row,"axes").ToString()==axis)).ToList();
   cards.Children.Clear();
   int pages=Math.Max(1,(filtered.Count+pageSize-1)/pageSize);
   page=Math.Min(page,pages-1);
   pagesText.Text=(page+1)+" / "+pages;
   previous.IsEnabled=page>0;
   more.IsEnabled=page+1<pages;
   foreach(var row in filtered.Skip(page*pageSize).Take(pageSize)){
    string name=Json.Str(row,"name"),id=Json.Str(row,"id"),modelBrand=Json.Str(row,"brand");
    bool estunProgram=fromStandard&&modelBrand=="ESTUN";
    bool supported=robotCatalogAdapters.ContainsKey(modelBrand)||estunProgram;
    var content=new StackPanel();
    var image=RobotCatalogImage(Json.Str(row,"preview"),Json.Str(row,"preview_file"));
    if(image!=null)content.Children.Add(new Image{Source=image,Height=86,Stretch=System.Windows.Media.Stretch.Uniform});
    content.Children.Add(SLText(name,true));
    var specs=new List<string>();
    if(Json.Num(row,"axes")>0)specs.Add(Json.Num(row,"axes")+" 轴");
    if(Json.Num(row,"payload")>0)specs.Add(Json.Num(row,"payload")+" kg");
    if(Json.Num(row,"reach")>0)specs.Add((Json.Num(row,"reach")*1000).ToString("0")+" mm");
    string specification=String.Join("　",specs);
    if(specs.Count>0)content.Children.Add(SLText(specification));
    if(String.Equals(id,active,StringComparison.OrdinalIgnoreCase))content.Children.Add(SLText("当前方案型号"));
    var tile=SLButton("",()=>{
     chosen=row;
     selectedImage.Source=image;selectedImage.Visibility=image==null?Visibility.Collapsed:Visibility.Visible;
     string capability=supported?"已接入程序读取和编辑，能力随控制柜版本与权限而定。":
      "型号可查看。GZC 在线读取、编辑与新建待适配。";
     if(estunProgram)capability="RCS2 · 通过官方 SDK 加载柜内程序并核对名称。";
     else if(modelBrand=="ESTUN")capability="控制系统 · RCS2\n"+capability;
     string vizMaster=Json.Bool(row,"viz_master_brand")?"品牌列入 2.2.2 主控适配表，需核对控制柜及版本。":"2.2.2 主控适配表未列此品牌。";
     selection.Text=name+"\n"+RobotCatalogBrand(modelBrand)+"\n"+specification+"\n\n"+capability+
      "\n\nGZC 实机同步\n"+Json.Str(row,"pose_sync")+"\n\nViz 主控\n"+vizMaster;
     use.IsEnabled=supported&&!controlConnected&&!controlBusy;
     use.Content=supported?"使用此型号":"连接接口待接入";
    });
    tile.Content=content;tile.Width=166;tile.MinHeight=120;tile.Padding=new Thickness(8);
    System.Windows.Automation.AutomationProperties.SetName(tile,name);
    cards.Children.Add(tile);
   }
   summary.Text=loading?"正在读取官方型号目录…":
    (active.Length==0?"":("当前方案 · "+active+"　"))+filtered.Count+" 个型号　"+catalogStatus;
  };
  Action reset=()=>{page=0;render();modelScroll.ScrollToTop();};
  search.TextChanged+=(s,e)=>reset();
  brands.SelectionChanged+=(s,e)=>reset();
  axes.SelectionChanged+=(s,e)=>reset();
  previous.Click+=(s,e)=>{page--;render();modelScroll.ScrollToTop();};
  more.Click+=(s,e)=>{page++;render();modelScroll.ScrollToTop();};
  Action<bool> load=async refresh=>{
   if(loading)return;
   loading=true;render();
   try{
    var library=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments),"Mech-Mind","Robot Library 2.0");
    var result=await SceneToolProcess("robot_model_catalog.py",new{suite=Suite,
     solution=E<TextBox>("Solution").Text.Trim(),extra=sources.ToArray(),library,refresh});
    if(!dialog.IsLoaded)return;
    models=Json.Rows(Json.Value(result,"models"));
    active=Json.Str(result,"current");
    catalogStatus=Json.Str(result,"status");
    var selectedFilter=brands.SelectedItem as ComboBoxItem;
    object selectedBrand=selectedFilter==null?null:selectedFilter.Tag;
    updating=true;
    brands.Items.Clear();
    brands.Items.Add(new ComboBoxItem{Content="所有品牌",Tag=""});
    foreach(var brand in models.Select(row=>Json.Str(row,"brand")).Where(x=>x.Length>0).Distinct()
     .OrderBy(x=>x=="ESTUN"?0:1).ThenBy(x=>x))
     brands.Items.Add(new ComboBoxItem{Content=RobotCatalogBrand(brand),Tag=brand});
    axes.ItemsSource=new[]{"所有轴数"}.Concat(models.Select(row=>Json.Num(row,"axes")).Where(x=>x>0).Distinct().OrderBy(x=>x).Select(x=>x.ToString())).ToArray();
    brands.SelectedItem=brands.Items.OfType<ComboBoxItem>().FirstOrDefault(item=>Equals(item.Tag,selectedBrand))??brands.Items[0];
    axes.SelectedIndex=0;page=0;
    updating=false;
    var ignored=Json.Value(result,"ignored") as System.Collections.IEnumerable;
    if(ignored!=null&&ignored.Cast<object>().Any())catalogStatus+=" · 有模型包无法读取";
   }catch(Exception ex){if(dialog.IsLoaded)catalogStatus=ex.GetBaseException().Message;}
   finally{loading=false;if(dialog.IsLoaded)render();}
  };
  detail.Children.Add(SLButton("更新官方型号",()=>load(true)));
  detail.Children.Add(SLButton("载入模型包",()=>{
   if(loading)return;
   var picker=new Microsoft.Win32.OpenFileDialog{Filter="Viz 机器人模型 (*.mrob)|*.mrob",Multiselect=true,CheckFileExists=true};
   if(picker.ShowDialog(dialog)!=true)return;
   foreach(var path in picker.FileNames)if(!sources.Contains(path,StringComparer.OrdinalIgnoreCase))sources.Add(path);
   load(false);
  }));
  dialog.Loaded+=(s,e)=>load(false);
  dialog.ShowDialog();
 }

 static BitmapImage RobotCatalogImage(string encoded,string path){
  if(encoded.Length==0&&path.Length==0)return null;
  try{
   using(var stream=encoded.Length>0?(Stream)new MemoryStream(Convert.FromBase64String(encoded)):File.OpenRead(path)){
    var image=new BitmapImage();
    image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.DecodePixelHeight=140;image.StreamSource=stream;image.EndInit();
    image.Freeze();return image;
   }
  }catch(FormatException){return null;}
  catch(NotSupportedException){return null;}
  catch(IOException){return null;}
  catch(UnauthorizedAccessException){return null;}
 }
}
}
