using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MechMindExportTool {
public sealed class GzcPillRadiusConverter : IMultiValueConverter {
 public object Convert(object[] values,Type targetType,object parameter,CultureInfo culture){
  if(values.Length!=2||!(values[0] is double)||!(values[1] is double))return new CornerRadius();
  return new CornerRadius(Math.Max(0,Math.Min((double)values[0],(double)values[1]))/2);
 }
 public object[] ConvertBack(object value,Type[] targetTypes,object parameter,CultureInfo culture){throw new NotSupportedException();}
}
public static partial class GzcAppearance {
 public static readonly DependencyProperty SkinProperty=DependencyProperty.RegisterAttached("Skin",typeof(string),typeof(GzcAppearance),new FrameworkPropertyMetadata("soft",FrameworkPropertyMetadataOptions.Inherits));
 public static string GetSkin(DependencyObject d){return (string)d.GetValue(SkinProperty);}public static void SetSkin(DependencyObject d,string value){d.SetValue(SkinProperty,value);}
 public static readonly DependencyProperty PictureProperty=DependencyProperty.RegisterAttached("Picture",typeof(bool),typeof(GzcAppearance),new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.Inherits));
 public static bool GetPicture(DependencyObject d){return (bool)d.GetValue(PictureProperty);}public static void SetPicture(DependencyObject d,bool value){d.SetValue(PictureProperty,value);}
 public static readonly DependencyProperty EligibleProperty=DependencyProperty.RegisterAttached("Eligible",typeof(bool),typeof(GzcAppearance),new PropertyMetadata(false));
 public static bool GetEligible(DependencyObject d){return (bool)d.GetValue(EligibleProperty);}public static void SetEligible(DependencyObject d,bool value){d.SetValue(EligibleProperty,value);}
}
public partial class Tool {
 string teachingAppearance="dark",programAppearance="dark";
 string buttonSkin="soft",pageDensity="comfortable",hoverPicture="",pressPicture="";double pageRadius=8,appearanceIntensity=.6;bool pictureLoading;TextBlock glassModeStatus;List<RadioButton> appearanceSkinChoices;
 readonly string[] skinKeys={"soft","capsule"};
 readonly string[] skinTitles={"轻盈","胶囊"};
 void ReadPageAppearance(Dictionary<string,object> saved){teachingAppearance=Json.Str(saved,"teaching_appearance")=="light"?"light":"dark";programAppearance=Json.Str(saved,"program_appearance",teachingAppearance)=="light"?"light":"dark";pageMaterial=!saved.ContainsKey("glass_target")||Json.Str(saved,"page_material")=="glass"?"glass":"plain";glassTarget=Json.Str(saved,"glass_target","desktop")=="software"?"software":"desktop";glassTransparency=Math.Max(.1,Math.Min(.85,Json.Num(saved,"glass_transparency",.55)));glassCanvas=Json.Bool(saved,"glass_canvas",true);string skin=Json.Str(saved,"button_skin","soft");buttonSkin=skinKeys.Contains(skin)?skin:"soft";pageDensity=Json.Str(saved,"density")=="compact"?"compact":"comfortable";double radius=Json.Num(saved,"radius",8),intensity=Json.Num(saved,"intensity",.6);pageRadius=double.IsNaN(radius)||double.IsInfinity(radius)?8:Math.Max(0,Math.Min(16,radius));appearanceIntensity=double.IsNaN(intensity)||double.IsInfinity(intensity)?.6:Math.Max(0,Math.Min(1,intensity));sceneLayoutMode=Json.Str(saved,"scene_layout")=="split"?"split":"immersive";hoverPicture=Json.Str(saved,"hover_picture");pressPicture=Json.Str(saved,"press_picture");}
 void ApplyPageAppearance(){var r=Application.Current.Resources;r["Gzc.ButtonSkin"]=buttonSkin;r["Gzc.PanelRadius"]=new CornerRadius(Math.Min(20,pageRadius+6));r["Gzc.TileRadius"]=new CornerRadius(Math.Min(22,pageRadius+8));r["Gzc.GlassRimOpacity"]=pageMaterial=="glass"?.85:0.0;r["Gzc.PanelPadding"]=new Thickness(pageDensity=="compact"?11:17);r["Gzc.ButtonPadding"]=pageDensity=="compact"?new Thickness(10,5,10,5):new Thickness(12,8,12,8);r["Gzc.HoverStrength"]=.2+.6*appearanceIntensity;r["Gzc.MotionEnabled"]=pressFeedback&&appearanceIntensity>0;r["Gzc.PressOffset"]=0.0;r["Gzc.PictureAvailable"]=r["Gzc.ButtonHoverImage"]!=null;
  r["Gzc.StationActionHeight"]=pageDensity=="compact"?34.0:38.0;
  r["Gzc.InputRadius"]=new CornerRadius(Math.Max(8,pageRadius));
  window.SetResourceReference(GzcAppearance.SkinProperty,"Gzc.ButtonSkin");window.SetResourceReference(GzcAppearance.PictureProperty,"Gzc.PictureAvailable");foreach(var pane in scenePanes)pane.Frame.SetResourceReference(Border.CornerRadiusProperty,"Gzc.PanelRadius");if(sceneStage!=null){var brush=new LinearGradientBrush(Color.FromRgb(20,27,36),Color.FromRgb(36,48,63),90);brush.Freeze();sceneStage.Background=brush;}if(convexStage!=null){convexStage.Background=glassCanvas&&pageMaterial=="glass"?GzcTheme.Brush("Background","#172535"):new SolidColorBrush(Color.FromRgb(23,37,53));}ApplySceneWorkspaceLayout();LoadButtonPictures();}
 void LoadButtonPictures(){if(pictureLoading||string.IsNullOrWhiteSpace(hoverPicture)||Application.Current.Resources["Gzc.ButtonHoverImage"]!=null)return;pictureLoading=true;var files=new[]{hoverPicture,pressPicture};Task.Run(()=>files.Select(path=>{if(string.IsNullOrWhiteSpace(path))return null;var bitmap=new BitmapImage();using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite)){bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.DecodePixelHeight=96;bitmap.StreamSource=f;bitmap.EndInit();bitmap.Freeze();}return bitmap;}).ToArray()).ContinueWith(task=>OnUi(()=>{pictureLoading=false;if(files[0]!=hoverPicture||files[1]!=pressPicture){LoadButtonPictures();return;}if(task.IsFaulted){Application.Current.Resources["Gzc.PictureAvailable"]=false;SLNote("按钮图片未载入："+task.Exception.GetBaseException().Message);return;}if(task.IsCanceled)return;Application.Current.Resources["Gzc.ButtonHoverImage"]=task.Result[0];Application.Current.Resources["Gzc.ButtonPressImage"]=task.Result[1]??task.Result[0];Application.Current.Resources["Gzc.PictureAvailable"]=task.Result[0]!=null;}));}
 async void PickButtonPicture(bool pressed,TextBlock state){string path=PickFile("图片|*.png;*.jpg;*.jpeg;*.bmp|所有文件|*.*");if(path==null)return;try{state.Text="正在读取图片…";string directory=Path.Combine(settingsFolder,"appearance_assets");string target=Path.Combine(directory,Guid.NewGuid().ToString("N")+Path.GetExtension(path));await Task.Run(()=>{Directory.CreateDirectory(directory);File.Copy(path,target);});if(pressed)pressPicture=target;else hoverPicture=target;Application.Current.Resources.Remove("Gzc.ButtonHoverImage");Application.Current.Resources.Remove("Gzc.ButtonPressImage");buttonSkin="image";if(appearanceSkinChoices!=null)foreach(var option in appearanceSkinChoices)option.IsChecked=Convert.ToString(option.Tag)==buttonSkin;ApplyPageAppearance();SetAppearance(GzcTheme.Dark,true);state.Text="已保存自选图片；悬停或按下功能按钮查看。";}catch(Exception ex){state.Text="图片未应用："+ex.GetBaseException().Message;}}
 StackPanel BuildPageSettingsContent(){
  var root=new StackPanel();var tabs=new TabControl{BorderThickness=new Thickness(0),Background=Brushes.Transparent};var page=new StackPanel();tabs.Items.Add(new TabItem{Header="外观",Content=page});tabs.Items.Add(new TabItem{Header="程序示教",Content=TeachingAppearancePanel()});tabs.Items.Add(new TabItem{Header="实时画面",Content=LivePerformancePanel()});tabs.Items.Add(new TabItem{Header="常规",Content=GeneralSettingsPanel()});root.Children.Add(tabs); var columns=new System.Windows.Controls.Primitives.UniformGrid{Columns=2,Margin=new Thickness(0,0,0,7)};page.Children.Add(columns);var left=SettingsColumn(columns,false);var right=SettingsColumn(columns,true);
  left.Children.Add(SLText("主题",true));var modes=new WrapPanel();dayModeButton=SLButton("白天模式",()=>SetAppearance(false,true));nightModeButton=SLButton("暗黑模式",()=>SetAppearance(true,true));modes.Children.Add(dayModeButton);modes.Children.Add(nightModeButton);left.Children.Add(modes);
  left.Children.Add(SLText("背景",true));var materials=new WrapPanel();var materialOptions=new List<RadioButton>();foreach(string key in new[]{"plain","glass"}){string material=key;var option=new RadioButton{Content=key=="glass"?"玻璃":"常规",Tag=key,GroupName="page_material",IsChecked=pageMaterial==key,Margin=new Thickness(0,0,24,7)};option.Checked+=(s,e)=>{pageMaterial=material;SetAppearance(GzcTheme.Dark,true);};materialOptions.Add(option);materials.Children.Add(option);}left.Children.Add(materials);var glassOptions=new StackPanel{Margin=new Thickness(0,3,0,5)};var targets=new WrapPanel();foreach(string key in new[]{"desktop","software"}){string value=key;var choice=new RadioButton{Content=key=="desktop"?"桌面壁纸":"应用底色",GroupName="glass_target",Tag=key,IsChecked=glassTarget==key,Margin=new Thickness(0,0,22,7)};choice.Checked+=(s,e)=>{glassTarget=value;SetAppearance(GzcTheme.Dark,true);};targets.Children.Add(choice);}glassOptions.Children.Add(targets);var transparency=SettingsSlider(glassOptions,"透明程度 %",glassTransparency*100,10,85,value=>{glassTransparency=value/100;SetAppearance(GzcTheme.Dark,true);});transparency.TickFrequency=5;transparency.IsSnapToTickEnabled=true;var canvasGlass=new CheckBox{Content="三维区透明背景",IsChecked=glassCanvas,Margin=new Thickness(0,8,0,3)};canvasGlass.Click+=(s,e)=>{glassCanvas=canvasGlass.IsChecked==true;SetAppearance(GzcTheme.Dark,true);};glassOptions.Children.Add(canvasGlass);left.Children.Add(glassOptions);
  right.Children.Add(SLText("按钮样式",true));
  var skins=new WrapPanel {Margin=new Thickness(0,4,0,16)};
  var skinOptions=new List<RadioButton>();var densityOptions=new List<RadioButton>();appearanceSkinChoices=skinOptions;
  if(!skinKeys.Contains(buttonSkin))buttonSkin="soft";
  for(int i=0;i<skinKeys.Length;i++){
   string key=skinKeys[i];
   var option=new RadioButton{Content=skinTitles[i],Tag=key,GroupName="button_style",IsChecked=buttonSkin==key,Margin=new Thickness(0,0,25,8)};
   option.Checked+=(s,e)=>{buttonSkin=key;SetAppearance(GzcTheme.Dark,true);};
   skinOptions.Add(option);skins.Children.Add(option);
  }
  right.Children.Add(skins);left.Children.Add(SLText("布局与手感",true));var density=new WrapPanel();foreach(string key in new[]{"comfortable","compact"}){string value=key;var choice=new RadioButton{Content=key=="compact"?"紧凑":"舒展",Tag=key,GroupName="page_density",IsChecked=pageDensity==key,Margin=new Thickness(0,0,22,0)};densityOptions.Add(choice);choice.Checked+=(s,e)=>{pageDensity=value;SetAppearance(GzcTheme.Dark,true);};density.Children.Add(choice);}left.Children.Add(density);
  var radius=SettingsSlider(left,"圆角",pageRadius,0,16,value=>{pageRadius=value;SetAppearance(GzcTheme.Dark,true);});var intensity=SettingsSlider(left,"动效强度",appearanceIntensity,0,1,value=>{appearanceIntensity=value;SetAppearance(GzcTheme.Dark,true);});radius.TickFrequency=1;radius.IsSnapToTickEnabled=true;
  var motion=new CheckBox{Content="动态光泽",IsChecked=pressFeedback,Margin=new Thickness(0,10,0,8)};motion.Click+=(s,e)=>{pressFeedback=motion.IsChecked==true;SetAppearance(GzcTheme.Dark,true);};left.Children.Add(motion);

  right.Children.Add(SLText("三维页面",true));var sceneChoices=new WrapPanel();var sceneOptions=new List<RadioButton>();foreach(string key in new[]{"immersive","split"}){string layout=key;var option=new RadioButton{Content=key=="immersive"?"沉浸布局":"并排布局",GroupName="scene_layout",Tag=key,IsChecked=sceneLayoutMode==key,Margin=new Thickness(0,0,20,8)};option.Checked+=(s,e)=>{sceneLayoutMode=layout;SetAppearance(GzcTheme.Dark,true);};sceneOptions.Add(option);sceneChoices.Children.Add(option);}right.Children.Add(sceneChoices);var restoreLayout=SLButton("还原三维布局",ResetSceneLayout);restoreLayout.HorizontalAlignment=HorizontalAlignment.Left;right.Children.Add(restoreLayout);right.Children.Add(LayoutToolsPanel());var reset=SLButton("恢复默认设置",()=>{pageMaterial="glass";glassTarget="desktop";glassTransparency=.55;glassCanvas=true;transparency.Value=55;canvasGlass.IsChecked=true;foreach(RadioButton option in targets.Children)option.IsChecked=Convert.ToString(option.Tag)==glassTarget;foreach(var option in materialOptions)option.IsChecked=Convert.ToString(option.Tag)==pageMaterial;buttonSkin="soft";pageDensity="comfortable";pageRadius=8;appearanceIntensity=.6;pressFeedback=true;sceneLayoutMode="immersive";foreach(var option in sceneOptions)option.IsChecked=Convert.ToString(option.Tag)==sceneLayoutMode;foreach(var option in skinOptions)option.IsChecked=Convert.ToString(option.Tag)==buttonSkin;foreach(var option in densityOptions)option.IsChecked=Convert.ToString(option.Tag)==pageDensity;radius.Value=8;intensity.Value=.6;motion.IsChecked=true;SetAppearance(GzcTheme.Dark,true);});reset.HorizontalAlignment=HorizontalAlignment.Right;page.Children.Add(reset);
  return root;
 }
 StackPanel SettingsColumn(Panel columns,bool right){
  var panel=new StackPanel();
  var card=SLCard(panel);
  card.Margin=right?new Thickness(6,0,0,0):new Thickness(0,0,6,0);
  columns.Children.Add(card);
  return panel;
 }
 Window CreatePageSettingsWindow(){
  var root=BuildPageSettingsContent();
  var dialog=SceneDialog("MECH-GZC · 设置",root);
  StationSetupAppearance.Apply(dialog);
  dialog.Width=960;dialog.Height=735;dialog.MinWidth=780;dialog.Closed+=(s,e)=>{dayModeButton=null;nightModeButton=null;appearanceSkinChoices=null;glassModeStatus=null;};SetAppearance(GzcTheme.Dark,false);return dialog;}
 void ShowPageSettings(){CreatePageSettingsWindow().ShowDialog();}
 StackPanel GeneralSettingsPanel(){
  var panel=new StackPanel{Margin=new Thickness(0,6,0,0)};
  panel.Children.Add(StartupSettingsPanel());
  var cache=CacheLocationPanel();cache.Margin=new Thickness(0,8,0,0);panel.Children.Add(cache);
  var access=ApplicationAccessSettingsPanel();access.Margin=new Thickness(0,8,0,0);panel.Children.Add(access);
  return panel;
 }
 StackPanel StartupSettingsPanel(){
  var panel=new StackPanel();
  var options=new StackPanel();
  options.Children.Add(CreateStartupOption("自动读取当前方案",automaticProjectRead,SaveProjectReadPreferences));
  options.Children.Add(CreateStartupOption("启动时自动连接设备",automaticConnections,value=>{
   StationWrite(ConnectionPreferencesPath,new{automatic=value});
   automaticConnections=value;
   if(!value){
    connectionSelectionTimer.Stop();
    connectionSelectionPending=false;
    ConnectionRefresh();
   }
  }));
  options.Children.Add(CreateStartupOption("启动时自动开启手机服务",mobileAutoStart,value=>{
   StationWrite(MobileServicePath,new{automatic=value,port=mobilePort});
   mobileAutoStart=value;
  }));
  var startup=new StackPanel();
  startup.Children.Add(SLText("启动",true));
  var fields=options.Children.OfType<StackPanel>().Select(row=>GlassCheckboxField((CheckBox)row.Children[0])).ToArray();
  startup.Children.Add(MountOriginalGlass(options,false,fields));
  panel.Children.Add(SLCard(startup));
  return panel;
 }
 StackPanel CreateStartupOption(string title,bool initial,Action<bool> save){
  var row=new StackPanel{Margin=new Thickness(0,2,0,11)};
  var choice=new CheckBox{Content=title,IsChecked=initial};
  choice.SetResourceReference(FrameworkElement.StyleProperty,"GzcGlassCheckbox");
  var feedback=SLText("");
  feedback.Visibility=Visibility.Collapsed;
  choice.Click+=(s,e)=>{
   bool enabled=choice.IsChecked==true;
   try{save(enabled);feedback.Visibility=Visibility.Collapsed;}
   catch(Exception error){
    choice.IsChecked=!enabled;
    feedback.Text=error.GetBaseException().Message;
    feedback.Visibility=Visibility.Visible;
   }
  };
  row.Children.Add(choice);row.Children.Add(feedback);
  return row;
 }
 StackPanel TeachingAppearancePanel(){
  var panel=new StackPanel{Margin=new Thickness(0,10,0,0)};
  panel.Children.Add(TeachingThemeOptions("三维示教","teaching_appearance",teachingAppearance,value=>teachingAppearance=value));
  panel.Children.Add(TeachingThemeOptions("机器人程序窗口","program_appearance",programAppearance,value=>programAppearance=value));
  return panel;
 }
 FrameworkElement TeachingThemeOptions(string title,string group,string current,Action<string> apply){
  var panel=new StackPanel{Margin=new Thickness(0,0,0,12)};
  panel.Children.Add(SLText(title,true));
  var choices=new WrapPanel{Margin=new Thickness(0,8,0,0)};
  foreach(string key in new[]{"dark","light"}){
   var theme=key;
   var option=new RadioButton{Content=theme=="light"?"浅色玻璃":"深色",GroupName=group,IsChecked=current==theme,Margin=new Thickness(0,0,24,8)};
   option.Checked+=(s,e)=>{apply(theme);SaveAppearance();PostTeachingAppearance();};
   choices.Children.Add(option);
  }
  panel.Children.Add(choices);
  return SLCard(panel);
 }
 Slider SettingsSlider(Panel panel,string name,double initial,double min,double max,Action<double> change){var row=new Grid{Margin=new Thickness(0,9,0,0)};row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(95)});row.ColumnDefinitions.Add(new ColumnDefinition());row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(50)});var text=SLText(name);text.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(text);var slider=new Slider{Minimum=min,Maximum=max,Value=initial,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6,0,12,0)};Grid.SetColumn(slider,1);row.Children.Add(slider);var valueLabel=SLText(max==1?initial.ToString("0.0"):initial.ToString("0"));Grid.SetColumn(valueLabel,2);row.Children.Add(valueLabel);slider.ValueChanged+=(s,e)=>valueLabel.Text=max==1?slider.Value.ToString("0.0"):slider.Value.ToString("0");double committed=initial;Action commit=()=>{if(Math.Abs(committed-slider.Value)<.000001)return;committed=slider.Value;change(slider.Value);};slider.AddHandler(System.Windows.Controls.Primitives.Thumb.DragCompletedEvent,new System.Windows.Controls.Primitives.DragCompletedEventHandler((s,e)=>commit()));slider.PreviewKeyUp+=(s,e)=>commit();slider.PreviewMouseLeftButtonUp+=(s,e)=>commit();panel.Children.Add(row);return slider;}
}
}
