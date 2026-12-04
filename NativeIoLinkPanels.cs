using System;using System.Collections.Generic;using System.Collections.ObjectModel;using System.Linq;using System.Windows;using System.Windows.Controls;using System.Windows.Controls.Primitives;using System.Windows.Data;using System.Windows.Input;using System.Windows.Markup;using System.Windows.Media;
namespace MechMindExportTool {public partial class Tool {
 readonly ObservableCollection<IoChannel> ioLinkDiCards=new ObservableCollection<IoChannel>();
 DiCapture ioLinkDisplayCapture;string ioLinkObservationContext="",ioLinkObservationState="尚未执行";TextBlock ioLinkDiEmpty,ioLinkDiTitle;
 void BuildIoLinkPanels(){
  ioLinkTab=new TabItem{Header="IO 联动",Tag="main"};var page=new StackPanel{Margin=new Thickness(0,10,0,0)};
  var columns=new Grid();columns.ColumnDefinitions.Add(new ColumnDefinition());columns.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(8)});columns.ColumnDefinitions.Add(new ColumnDefinition());
  var left=new StackPanel();var heading=new DockPanel();var actions=new WrapPanel();actions.Children.Add(IoMechanismLauncher());actions.Children.Add(ActionButton("＋ 新建联动",()=>EditIoLink(null),true));DockPanel.SetDock(actions,Dock.Right);heading.Children.Add(actions);heading.Children.Add(Label("联动 DO",true));left.Children.Add(heading);ioLinkEmpty=Label("在 IO 总表勾选多个 DO 后合并，或直接新建联动。");left.Children.Add(ioLinkEmpty);
  var list=Reg("LinkDoCards",new ItemsControl{ItemsSource=ioLinkCards});list.ItemsPanel=(ItemsPanelTemplate)XamlReader.Parse("<ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><WrapPanel/></ItemsPanelTemplate>");
  list.Resources["SignalButton"]=io.FindResource("SignalButton");list.ItemTemplate=(DataTemplate)XamlReader.Parse(@"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:gzc='clr-namespace:MechMindExportTool;assembly=MECH-GZC'>
   <Grid Width='{Binding Path=(gzc:GzcIoCardSize.Width),RelativeSource={RelativeSource Self}}' Margin='0,0,8,8'>
    <Button Style='{DynamicResource SignalButton}' Width='Auto' Margin='0' MinHeight='{Binding Path=(gzc:GzcIoCardSize.Height),RelativeSource={RelativeSource Self}}'
            AutomationProperties.Name='{Binding Name}' IsEnabled='{Binding Enabled}' Command='{Binding Run}' ContextMenu='{Binding Menu}'
            ContextMenuService.ShowOnDisabled='True' Background='{Binding Surface}' Foreground='{Binding Ink}' BorderBrush='{Binding Outline}' ToolTip='单击执行整组，右键修改'>
     <StackPanel>
      <TextBlock Text='{Binding Name}' TextWrapping='Wrap' FontSize='13' FontWeight='SemiBold'/>
      <TextBlock Text='{Binding Next}' TextWrapping='Wrap' FontSize='11' Margin='0,6,0,0'/>
      <TextBlock Text='{Binding Actual}' TextWrapping='Wrap' FontSize='10' Margin='0,5,0,0' Opacity='.8'/>
      <TextBlock Text='{Binding Result}' TextWrapping='Wrap' FontSize='10' Margin='0,4,0,0'/>
     </StackPanel>
    </Button>
    <Thumb Tag='GzcLinkCardGrip' Width='14' Height='14' HorizontalAlignment='Right' VerticalAlignment='Bottom' Cursor='SizeNWSE' ToolTip='拖动调整 DO 卡片大小'>
     <Thumb.Template><ControlTemplate TargetType='Thumb'><TextBlock Text='◢' Foreground='{DynamicResource Gzc.Foreground.FF708095}'/></ControlTemplate></Thumb.Template>
    </Thumb>
   </Grid>
  </DataTemplate>");left.Children.Add(list);var leftFrame=Card(new ScrollViewer{Content=left,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});columns.Children.Add(leftFrame);
  var right=new StackPanel();var observeHead=new DockPanel();var records=ActionButton("测试记录 / 两轮比较",ShowIoRoundComparison);DockPanel.SetDock(records,Dock.Right);observeHead.Children.Add(records);observeHead.Children.Add(Label("本轮 DI 变化",true));right.Children.Add(observeHead);ioLinkDiTitle=Label("尚未执行");right.Children.Add(ioLinkDiTitle);
  var inputs=Reg("LinkDiCards",new ItemsControl{ItemsSource=ioLinkDiCards,ItemsPanel=list.ItemsPanel});
  inputs.ItemTemplate=(DataTemplate)XamlReader.Parse(@"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:gzc='clr-namespace:MechMindExportTool;assembly=MECH-GZC'>
   <Grid Width='{Binding Path=(gzc:GzcIoCardSize.Width),RelativeSource={RelativeSource Self}}' Margin='0,0,8,8'>
    <Border Background='{Binding Surface}' BorderBrush='{Binding Outline}' BorderThickness='1' CornerRadius='6' Padding='10,8'
            MinHeight='{Binding Path=(gzc:GzcIoCardSize.Height),RelativeSource={RelativeSource Self}}'>
     <StackPanel>
      <TextBlock Text='{Binding Code}' FontWeight='SemiBold'/>
      <TextBlock Text='{Binding ActionName}' TextWrapping='Wrap'/>
      <TextBlock Text='{Binding RoundChange}' TextWrapping='Wrap' FontSize='16' FontWeight='SemiBold' Margin='0,3,0,0'/>
     </StackPanel>
    </Border>
    <Thumb Tag='GzcIoCardGrip' Width='14' Height='14' HorizontalAlignment='Right' VerticalAlignment='Bottom' Cursor='SizeNWSE' ToolTip='拖动调整 DI 卡片大小'>
     <Thumb.Template><ControlTemplate TargetType='Thumb'><TextBlock Text='◢' Foreground='{DynamicResource Gzc.Foreground.FF708095}'/></ControlTemplate></Thumb.Template>
    </Thumb>
   </Grid>
  </DataTemplate>");
  right.Children.Add(inputs);ioLinkDiEmpty=Label("点击左侧联动执行。");right.Children.Add(ioLinkDiEmpty);var frame=Card(new ScrollViewer{Content=right,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});columns.Children.Add(frame);RegisterIoPanePair(columns,leftFrame,frame,"io_link",520,heading,observeHead);page.Children.Add(columns);
  workspaceSources["io_link_left"].WorkspaceView=()=>CreateIoLinkWorkspaceView(list,true);
  workspaceSources["io_link_right"].WorkspaceView=()=>CreateIoLinkWorkspaceView(inputs,false);
  RegisterWorkspacePane("io_mechanism","三维联动",()=>ioMechanismContent,()=>{if(ioMechanismWindow==null)CreateIoMechanismWindow();});
  list.AddHandler(Thumb.DragDeltaEvent,new DragDeltaEventHandler((s,e)=>{var thumb=e.OriginalSource as Thumb;if(thumb==null||Convert.ToString(thumb.Tag)!="GzcLinkCardGrip")return;ResizeIoCards(true,e.HorizontalChange,e.VerticalChange);e.Handled=true;}));list.AddHandler(Thumb.DragCompletedEvent,new DragCompletedEventHandler((s,e)=>SaveIoAreaLayout()));InstallIoCardEvents(inputs);
  list.SizeChanged+=(s,e)=>ApplyIoCardSize();inputs.SizeChanged+=(s,e)=>ApplyIoCardSize();ioLinkTab.Content=page;var tabs=I<TabControl>("Tabs");tabs.Items.Insert(tabs.Items.IndexOf(allIoTab)+1,ioLinkTab);RefreshIoLinks();
 }
 FrameworkElement CreateIoLinkWorkspaceView(ItemsControl original,bool output){
  var contents=new StackPanel{Margin=new Thickness(12)};
  var actions=new WrapPanel();
  if(output){
   actions.Children.Add(IoMechanismLauncher());
   actions.Children.Add(ActionButton("＋ 新建联动",()=>EditIoLink(null),true));
  }else actions.Children.Add(ActionButton("测试记录 / 两轮比较",ShowIoRoundComparison));
  contents.Children.Add(actions);
  var originalStatus=output?ioLinkEmpty:ioLinkDiTitle;
  var status=Label("");
  status.SetBinding(TextBlock.TextProperty,new Binding("Text"){Source=originalStatus});
  status.SetBinding(UIElement.VisibilityProperty,new Binding("Visibility"){Source=originalStatus});
  contents.Children.Add(status);
  var cards=new ItemsControl{ItemsSource=original.ItemsSource,ItemsPanel=original.ItemsPanel,ItemTemplate=original.ItemTemplate};
  if(output){
   cards.Resources["SignalButton"]=io.FindResource("SignalButton");
   cards.AddHandler(Thumb.DragDeltaEvent,new DragDeltaEventHandler((s,e)=>{
    var thumb=e.OriginalSource as Thumb;
    if(thumb==null||Convert.ToString(thumb.Tag)!="GzcLinkCardGrip")return;
    ResizeIoCards(true,e.HorizontalChange,e.VerticalChange);e.Handled=true;
   }));
   cards.AddHandler(Thumb.DragCompletedEvent,new DragCompletedEventHandler((s,e)=>SaveIoAreaLayout()));
  }
  else InstallIoCardEvents(cards);
  contents.Children.Add(cards);
  return new ScrollViewer{Content=contents,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
 }
 Button IoMechanismLauncher(){
  var button=ActionButton("三维联动",ShowIoMechanism);
  button.ToolTip="单击打开，或拖进调试工作区";
  Point? pressed=null;
  button.PreviewMouseLeftButtonDown+=(s,e)=>pressed=e.GetPosition(button);
  button.PreviewMouseLeftButtonUp+=(s,e)=>pressed=null;
  button.LostMouseCapture+=(s,e)=>pressed=null;
  button.PreviewMouseMove+=(s,e)=>{
   if(!pressed.HasValue||e.LeftButton!=MouseButtonState.Pressed||(e.GetPosition(button)-pressed.Value).Length<7)return;
   pressed=null;
   button.ReleaseMouseCapture();
   DragDrop.DoDragDrop(button,new DataObject(GzcDebugWorkspace.DragFormat,"io_mechanism"),DragDropEffects.Move);
   e.Handled=true;
  };
  return button;
 }
 void ShowIoLinkWorkspace(GzcIoLink link){
  RefreshIoLinks();
  I<TabControl>("Tabs").SelectedItem=ioLinkTab;
  var card=ioLinkCards.FirstOrDefault(entry=>entry.Link==link);
  if(card==null)return;
  window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(()=>{
   var list=I<ItemsControl>("LinkDoCards");
   var item=list.ItemContainerGenerator.ContainerFromItem(card) as FrameworkElement;
   if(item!=null)item.BringIntoView();
  }));
 }
 GzcIoLink FindMobileIoLink(Dictionary<string,object> command){if(Json.Str(command,"context")!=MobileContext())throw new Exception("IO 来源或映射已变化，请刷新。");var item=ioLinks.FirstOrDefault(x=>x.id==Json.Str(command,"link_id")&&x.context==IoLinkContext);if(item==null)throw new Exception("联动已删除或工作站已切换。");if(Json.Str(command,"revision")!=IoLinkRevision(item))throw new Exception("电脑已修改配置或执行方向，请刷新后重新修改。");return item;}
 GzcIoLink SaveIoLinkEdit(GzcIoLink original,string name,List<Signal> outputs,double seconds,string context){RequireApplicationAccess();if(ioLinkPending!=null)throw new Exception("联动正在执行，结束后再修改。");if(context!=IoLinkContext)throw new Exception("工作站已切换，请重新打开修改。");if(original!=null&&!ioLinks.Contains(original))throw new Exception("电脑已修改此动作，请重新打开。");var edited=new GzcIoLink{id=original==null?Guid.NewGuid().ToString("N"):original.id,context=context,name=name.Trim(),outputs=outputs,reverse=false,seconds=seconds,result=""};edited.Validate();int index=original==null?-1:ioLinks.IndexOf(original);if(index>=0)ioLinks[index]=edited;else ioLinks.Add(edited);try{SaveIoLinks();}catch{if(index>=0)ioLinks[index]=original;else ioLinks.Remove(edited);throw;}RefreshIoLinks();return edited;}
 string MobileSaveIoLink(Dictionary<string,object> command){var original=FindMobileIoLink(command);var rows=Json.Rows(Json.Value(command,"outputs")).Select(row=>{double p=Json.Num(row,"port",Double.NaN),v=Json.Num(row,"value",Double.NaN);if(Double.IsNaN(p)||p<0||p>Int32.MaxValue||p!=Math.Floor(p)||(v!=0&&v!=1))throw new Exception("DO 编号须为整数，目标值只能为 0 或 1。");return new Signal{port=(int)p,value=(int)v};}).ToList();SaveIoLinkEdit(original,Json.Str(command,"name"),rows,Json.Num(command,"seconds",Double.NaN),IoLinkContext);return "已保存到电脑；下次从设定的首次值开始，未执行 DO。";}
 void RefreshIoLinkDi(){if(ioLinkDiTitle==null)return;if(ioLinkObservationContext!=IoLinkContext){ioLinkDisplayCapture=null;ioLinkObserving=false;ioLinkObservedAction=null;ioLinkObservationContext=IoLinkContext;ioLinkDiCards.Clear();ioLinkObservationState="尚未执行";}var capture=IoOverviewHasCurrentRoute()?ioLinkDisplayCapture:null;var now=ioHealthy&&panelSnapshot!=null?SnapshotBits(panelSnapshot):new Dictionary<string,int>();var wanted=capture==null?new int[0]:capture.Changes.Keys.OrderBy(p=>p).ToArray();foreach(var old in ioLinkDiCards.Where(x=>!wanted.Contains(x.Port)).ToArray())ioLinkDiCards.Remove(old);foreach(int port in wanted){var ch=ioLinkDiCards.FirstOrDefault(x=>x.Port==port);if(ch==null){ch=CreateNamedChannel("DI",port,diNumbering.Resolve(port,diLength),diNumbering.Address("DI",port,diLength));ioLinkDiCards.Add(ch);}int value;if(now.TryGetValue("DI:"+port,out value))ch.Sample(value);else ch.Unknown();ch.Round(true,capture.FormatPath(port));}
  string status=capture==null?"尚未执行":capture.Name+" · "+(ioLinkPending!=null?"等待读回":ioLinkObserving?"正在观察 DI":ioLinkObservationState);
  if(ioLinkDiTitle.Text!=status)ioLinkDiTitle.Text=status;
  ioLinkDiEmpty.Visibility=ioLinkDiCards.Count==0?Visibility.Visible:Visibility.Collapsed;
  ioLinkDiEmpty.Text=capture==null?"点击左侧联动执行。":ioLinkPending!=null||ioLinkObserving?"尚无 DI 变化。":"本轮无 DI 变化。";
 }
 object MobileIoLinkObservation(){RefreshIoLinkDi();return new{name=ioLinkDisplayCapture==null?"":ioLinkDisplayCapture.Name,status=ioLinkObservationState,collecting=ioLinkPending!=null||ioLinkObserving,signals=ioLinkDiCards.Select(c=>new{port=c.Port,name=c.ActionName,value=c.Value,changed=true,path=ioLinkDisplayCapture.Changes[c.Port].ToArray(),seconds=ioLinkDisplayCapture.Times[c.Port]}).ToArray()};}
}}
