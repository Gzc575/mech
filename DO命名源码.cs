using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MechMindExportTool {
public class VizSignalName {
 public bool Use{get;set;}public string Kind{get;set;}public int Port{get;set;}public string Name{get;set;}public string Existing{get;set;}public string Origin{get;set;}public string Note{get;set;}
 public string Code{get{return Kind+Port;}}
}
public class UiActionCommand : ICommand {
 readonly Action action;public UiActionCommand(Action action){this.action=action;}
 public bool CanExecute(object parameter){return true;}public void Execute(object parameter){action();}
 public event EventHandler CanExecuteChanged{add{}remove{}}
}
public partial class Tool {
 readonly Dictionary<string,string> signalNames=new Dictionary<string,string>();
 readonly Dictionary<int,string> configuredOutputNames=new Dictionary<int,string>();
 string SignalNamesFile{get{return Path.Combine(settingsFolder,"io_names.json");}}
 bool syncingSignalNames;
 string NameKey(int port){return NameKey("DO",port);}
 string NameKey(string kind,int port){return PanelContext+"|"+kind+":"+port;}
 void LoadSignalNames(){
  try{foreach(var row in Json.Rows(Json.Value(Json.Read(File.ReadAllText(SignalNamesFile)),"names")))signalNames[Json.Str(row,"key")]=Json.Str(row,"name");}catch{}
 }
 void InitSignalNames(){ImproveNameGrids();I<DataGrid>("DoNames").ItemsSource=doChannels;I<DataGrid>("DiNames").ItemsSource=diChannels;Click(io,"SaveDoNames",SaveSignalNames);Click(io,"ImportSignalNames",()=>ImportVizFromSolution("read_viz_names"));Click(io,"ImportVizSignalNames",()=>ImportVizFromSolution("read_viz_names"));}
 List<VizSignalName> BuildVizNameRows(object raw){
  var rows=new List<VizSignalName>();
  foreach(var row in Json.Rows(raw)){
   string kind=Json.Str(row,"kind"),name=Json.Str(row,"name").Trim();int port=(int)Json.Num(row,"port",-1);
   if((kind!="DO"&&kind!="DI")||name.Length==0||port<0)continue;
   string origin=Json.Str(row,"group");origin=(origin.Length>0?origin+" / ":"")+Json.Str(row,"step");
   var same=rows.FirstOrDefault(r=>r.Kind==kind&&r.Port==port&&r.Name==name);
   if(same!=null){if(!same.Origin.Split('\n').Contains(origin))same.Origin+="\n"+origin;continue;}
   string existing;signalNames.TryGetValue(NameKey(kind,port),out existing);
   rows.Add(new VizSignalName{Kind=kind,Port=port,Name=name,Existing=existing??"",Origin=origin});
  }
  foreach(var row in rows){bool conflict=rows.Any(r=>r.Kind==row.Kind&&r.Port==row.Port&&r.Name!=row.Name);row.Note=conflict?"此编号有不同备注，请选一项":row.Existing==row.Name?"名称相同":row.Existing.Length>0?"勾选后替换现有名称":"新增名称";row.Use=!conflict&&row.Existing.Length==0;}
  return rows.OrderBy(r=>r.Kind=="DO"?0:1).ThenBy(r=>r.Port).ToList();
 }
 int ApplyVizSignalNames(IEnumerable<VizSignalName> rows,string context){
  if(context!=PanelContext)throw new Exception("当前 IO 配置已变化，请重新读取备注后导入。");
  var chosen=rows.Where(r=>r.Use).ToList();if(chosen.Count==0)throw new Exception("请勾选要导入的 DO 或 DI 名称。");
  foreach(var group in chosen.GroupBy(r=>r.Kind+":"+r.Port))if(group.Select(r=>r.Name).Distinct().Count()>1)throw new Exception(group.First().Code+" 勾选了不同备注，请只保留一个名称。");
  if(chosen.Any(r=>(r.Kind!="DO"&&r.Kind!="DI")||r.Port<0||string.IsNullOrWhiteSpace(r.Name)))throw new Exception("所选名称或信号编号无效，请重新读取。");
  foreach(string grid in new[]{"DoNames","DiNames"}){I<DataGrid>(grid).CommitEdit(DataGridEditingUnit.Cell,true);I<DataGrid>(grid).CommitEdit(DataGridEditingUnit.Row,true);}
  var previous=new Dictionary<string,string>(signalNames);
  try{
   foreach(var row in chosen){signalNames[NameKey(row.Kind,row.Port)]=row.Name;foreach(var ch in doChannels.Concat(diChannels).Concat(homeDo).Concat(homeDi).Concat(ioLinkDiCards).Concat(ioTrialDiCards).Distinct().Where(c=>c.Kind==row.Kind&&c.Port==row.Port))ch.CustomName=row.Name;}
   SaveSignalNames();
  }catch{signalNames.Clear();foreach(var pair in previous)signalNames[pair.Key]=pair.Value;foreach(var ch in doChannels.Concat(diChannels).Concat(homeDo).Concat(homeDi).Concat(ioLinkDiCards).Concat(ioTrialDiCards).Distinct()){string name;ch.CustomName=previous.TryGetValue(NameKey(ch.Kind,ch.Port),out name)?name:"";}throw;}
  int count=chosen.Select(r=>r.Kind+":"+r.Port).Distinct().Count();I<TextBlock>("DoNamesHint").Text="已从所选 DO / DI 的备注导入 "+count+" 个名称。";return count;
 }
 void ShowVizNameImport(Dictionary<string,object> ev){
  var rows=BuildVizNameRows(Json.Value(ev,"rows"));string context=PanelContext;
  I<TextBlock>("VizDoStatus").Text="已读取 DO / DI 备注："+rows.Count+" 项。来源："+Json.Str(ev,"path");
  if(rows.Count==0){Message("此 Viz 工程没有可导入的 DO / DI 备注。名称取自每个信号后的备注，不取步骤名称。");I<TextBlock>("DoNamesHint").Text="此工程没有 DO / DI 备注。";return;}
  var dialog=new Window{Title="导入 DO / DI 备注名称",Width=1040,Height=650,MinWidth=780,MinHeight=450,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=GzcTheme.Map("Background",System.Windows.Media.Brushes.White)};if(window.IsVisible)dialog.Owner=window;
  var layout=new DockPanel{Margin=new Thickness(20)};dialog.Content=layout;
  var header=new StackPanel();DockPanel.SetDock(header,Dock.Top);layout.Children.Add(header);header.Children.Add(Label("勾选要导入的信号名称",true));header.Children.Add(new TextBlock{Text="名称来自 DO / DI 后面的备注；同编号 DO、DI 分开保存。已有名称默认不覆盖。",Margin=new Thickness(0,8,0,6),TextWrapping=TextWrapping.Wrap});header.Children.Add(new TextBlock{Text="来源："+Json.Str(ev,"path")+"\n保存到当前 IO 配置："+(numberingPath.Length>0?numberingPath:"尚未选择连接配置；更换配置后需重新导入"),TextWrapping=TextWrapping.Wrap,Foreground=GzcTheme.Map("Foreground",System.Windows.Media.Brushes.SlateGray)});
  var view=new System.Windows.Data.ListCollectionView(rows);var grid=new DataGrid{ItemsSource=view,AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,Margin=new Thickness(0,10,0,10),SelectionMode=DataGridSelectionMode.Extended};
  grid.Columns.Add(new DataGridCheckBoxColumn{Header="导入",Binding=new System.Windows.Data.Binding("Use"),Width=52});
  foreach(var col in new[]{new[]{"信号","Code"},new[]{"备注 → 名称","Name"},new[]{"现有名称","Existing"},new[]{"处理","Note"},new[]{"来源步骤 / 组合","Origin"}})grid.Columns.Add(new DataGridTextColumn{Header=col[0],Binding=new System.Windows.Data.Binding(col[1]),IsReadOnly=true,Width=col[1]=="Code"?new DataGridLength(72):new DataGridLength(1,DataGridLengthUnitType.Star)});
  var filter=new WrapPanel{Margin=new Thickness(0,8,0,0)};header.Children.Add(filter);
  foreach(var kind in new[]{"全部","DO","DI"}){var k=kind;filter.Children.Add(ActionButton(k,()=>{grid.CommitEdit(DataGridEditingUnit.Cell,true);grid.CommitEdit(DataGridEditingUnit.Row,true);view.Filter=o=>k=="全部"||((VizSignalName)o).Kind==k;}));}
  filter.Children.Add(ActionButton("勾选当前列表",()=>{grid.CommitEdit(DataGridEditingUnit.Cell,true);grid.CommitEdit(DataGridEditingUnit.Row,true);foreach(VizSignalName row in view)row.Use=true;grid.Items.Refresh();}));filter.Children.Add(ActionButton("取消当前勾选",()=>{grid.CommitEdit(DataGridEditingUnit.Cell,true);grid.CommitEdit(DataGridEditingUnit.Row,true);foreach(VizSignalName row in view)row.Use=false;grid.Items.Refresh();}));
  var footer=new StackPanel();DockPanel.SetDock(footer,Dock.Bottom);layout.Children.Add(footer);var status=new TextBlock{Text="同一点有不同备注时，勾选你需要的一个。空备注不导入。",TextWrapping=TextWrapping.Wrap};footer.Children.Add(status);var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};footer.Children.Add(buttons);
  buttons.Children.Add(ActionButton("取消",()=>dialog.Close()));buttons.Children.Add(ActionButton("导入勾选名称",()=>{try{grid.CommitEdit(DataGridEditingUnit.Cell,true);grid.CommitEdit(DataGridEditingUnit.Row,true);int n=ApplyVizSignalNames(rows,context);I<TextBlock>("VizDoStatus").Text="已导入 "+n+" 个 DO / DI 备注名称。";dialog.Close();}catch(Exception ex){status.Text=ex.Message;}}));layout.Children.Add(grid);dialog.ShowDialog();
 }
 IoChannel CreateNamedChannel(string kind,int port,int transport,string address){
  var ch=new IoChannel(kind,port,transport,address);ch.SharedName=IoOverviewSharedName(kind,port);
  if(kind=="DO"||kind=="DI"){
   var key=NameKey(kind,port);string name;if(signalNames.TryGetValue(key,out name))ch.CustomName=name;
   ch.PropertyChanged+=(s,e)=>{if(e.PropertyName!="CustomName"||syncingSignalNames)return;signalNames[key]=ch.CustomName;try{syncingSignalNames=true;foreach(var other in doChannels.Concat(diChannels).Concat(homeDo).Concat(homeDi).Concat(ioLinkDiCards).Concat(ioTrialDiCards).Distinct().Where(c=>c.Kind==kind&&c.Port==port))other.CustomName=ch.CustomName;}finally{syncingSignalNames=false;}I<TextBlock>("DoNamesHint").Text="名称已编辑，点击“保存名称”后下次打开仍会保留。";};
   ch.RenameCommand=new UiActionCommand(()=>RenameSignal(ch));
   ch.RenameMenu=new ContextMenu();ch.RenameMenu.Items.Add(new MenuItem{Header="命名这个 "+kind,Command=ch.RenameCommand});
  }
  AttachFavorite(ch);return ch;
 }
 void SaveSignalNames(){RequireApplicationAccess();
  I<DataGrid>("DoNames").CommitEdit(DataGridEditingUnit.Cell,true);I<DataGrid>("DoNames").CommitEdit(DataGridEditingUnit.Row,true);I<DataGrid>("DiNames").CommitEdit(DataGridEditingUnit.Cell,true);I<DataGrid>("DiNames").CommitEdit(DataGridEditingUnit.Row,true);
  Directory.CreateDirectory(settingsFolder);var temp=Path.Combine(settingsFolder,"io_names_"+Guid.NewGuid().ToString("N")+".tmp");
  File.WriteAllText(temp,Json.Write(new{names=signalNames.Select(p=>new{key=p.Key,name=p.Value}).ToArray()}),new UTF8Encoding(false));
  if(File.Exists(SignalNamesFile))File.Replace(temp,SignalNamesFile,null);else File.Move(temp,SignalNamesFile);
  I<TextBlock>("DoNamesHint").Text="DO / DI 名称已保存到本机，原工程和 IO 映射未改动。";RebuildIoOverview();UpdatePanelFeedback();if(independentCapture!=null)I<TextBlock>("IndependentFeedback").Text=independentCapture.Format(panelSnapshot==null?new Dictionary<string,int>():SnapshotBits(panelSnapshot),false,DiLabel);if(actionCapture!=null)captureResult.Text=CaptureSummary();if(selectedChannel!=null)UpdateSignalDetail();if(composerCanvas.Children.Count>0)RenderComposer();Message("信号名称已保存。");
 }
 void RenameDo(IoChannel ch){RenameSignal(ch);}
 void ImproveNameGrids(){foreach(string name in new[]{"DoNames","DiNames"})foreach(var column in I<DataGrid>(name).Columns.OfType<DataGridTextColumn>()){var style=new Style(typeof(TextBlock),column.ElementStyle);style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.None));column.ElementStyle=style;var edit=new Style(typeof(TextBox),column.EditingElementStyle);edit.Setters.Add(new Setter(TextBox.TextWrappingProperty,TextWrapping.Wrap));column.EditingElementStyle=edit;}}
 void RenameSignal(IoChannel ch){RequireApplicationAccess();if(TryEditSharedIoName(ch))return;
  var editor=new Window{Title="命名 "+ch.Code,Width=520,Height=300,MinWidth=340,MinHeight=250,ResizeMode=ResizeMode.CanResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=GzcTheme.Map("Background",System.Windows.Media.Brushes.White)};if(window.IsVisible)editor.Owner=window;editor.Resources.MergedDictionaries.Add(window.Resources);
  var panel=new DockPanel{Margin=new Thickness(20)};var address=new TextBlock{Text=ch.Address,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)};DockPanel.SetDock(address,Dock.Top);panel.Children.Add(address);
  var text=new TextBox{Text=ch.CustomName.Length>0?ch.CustomName:ch.ActionName,Padding=new Thickness(8),TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};var save=new Button{Content="保存名称",Margin=new Thickness(0,12,0,0),Padding=new Thickness(12,7,12,7),HorizontalAlignment=HorizontalAlignment.Right,IsDefault=true};DockPanel.SetDock(save,Dock.Bottom);panel.Children.Add(save);panel.Children.Add(text);
  save.Click+=(s,e)=>{try{ch.CustomName=text.Text;SaveSignalNames();editor.Close();}catch(Exception ex){Message(ex.Message);}};editor.Content=panel;editor.Loaded+=(s,e)=>{text.Focus();text.SelectAll();};editor.ShowDialog();
 }

 string DiLabel(int port){string shared=IoOverviewSharedName("DI",port);if(shared.Length>0)return "DI"+port+" · "+shared;string name;return "DI"+port+(signalNames.TryGetValue(NameKey("DI",port),out name)&&!string.IsNullOrWhiteSpace(name)?" · "+name:"");}
 TextBlock SignalChoiceCaption(IoChannel channel){var text=new TextBlock();var binding=new System.Windows.Data.MultiBinding{StringFormat="{0} {1}={2}"};foreach(string property in new[]{"Code","ActionName","ValueText"})binding.Bindings.Add(new System.Windows.Data.Binding(property){Source=channel});text.SetBinding(TextBlock.TextProperty,binding);return text;}
 string DisplayOutputName(int port){string shared=IoOverviewSharedName("DO",port);if(shared.Length>0)return shared;string name;return signalNames.TryGetValue(NameKey(port),out name)&&!string.IsNullOrWhiteSpace(name)?name:OutputName(port);}
 string OutputName(int port){string name;return configuredOutputNames.TryGetValue(port,out name)&&name.Length>0?name:string.Join(" / ",ActionsFor(port).Select(a=>a.name).Distinct());}
}
}
