using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MechMindExportTool {
public static class GzcTheme {
 sealed class Entry {public string Role,Key;public Color Source;public SolidColorBrush Brush;}
 static readonly Dictionary<string,Entry> entries=new Dictionary<string,Entry>();
 static readonly ConditionalWeakTable<Brush,Entry> originals=new ConditionalWeakTable<Brush,Entry>();
 public static bool Dark{get;private set;}
 public static bool PressMotion{get;private set;}
 public static readonly DependencyProperty MotionEnabledProperty=DependencyProperty.RegisterAttached("MotionEnabled",typeof(bool),typeof(GzcTheme),new FrameworkPropertyMetadata(true,FrameworkPropertyMetadataOptions.Inherits));
 public static bool GetMotionEnabled(DependencyObject o){return (bool)o.GetValue(MotionEnabledProperty);}public static void SetMotionEnabled(DependencyObject o,bool value){o.SetValue(MotionEnabledProperty,value);}
 public static readonly DependencyProperty GlyphProperty=DependencyProperty.RegisterAttached("Glyph",typeof(Geometry),typeof(GzcTheme),new PropertyMetadata(null));
 public static readonly DependencyProperty PressedGlyphProperty=DependencyProperty.RegisterAttached("PressedGlyph",typeof(Geometry),typeof(GzcTheme),new PropertyMetadata(null));
 public static Geometry GetGlyph(DependencyObject o){return (Geometry)o.GetValue(GlyphProperty);}public static void SetGlyph(DependencyObject o,Geometry g){o.SetValue(GlyphProperty,g);}
 public static Geometry GetPressedGlyph(DependencyObject o){return (Geometry)o.GetValue(PressedGlyphProperty);}public static void SetPressedGlyph(DependencyObject o,Geometry g){o.SetValue(PressedGlyphProperty,g);}
 static Color Hex(string s){return (Color)ColorConverter.ConvertFromString(s);}
 public static string Key(string role,Color color){return "Gzc."+role+"."+color.ToString().Substring(1);}
 public static Brush Brush(string role,string value){return Map(role,new SolidColorBrush(Hex(value)));}
 public static Color SourceColor(Brush brush){Entry entry;if(brush!=null&&originals.TryGetValue(brush,out entry))return entry.Source;var solid=brush as SolidColorBrush;return solid==null?Colors.Transparent:solid.Color;}
 public static Brush Map(string role,Brush value){
  var solid=value as SolidColorBrush;if(solid==null)return value;Entry old;if(originals.TryGetValue(value,out old))solid=new SolidColorBrush(old.Source);
  string key=Key(role,solid.Color);Entry entry;
  if(!entries.TryGetValue(key,out entry)){entry=new Entry{Role=role,Key=key,Source=solid.Color};entry.Brush=new SolidColorBrush(ConvertColor(role,entry.Source));entries.Add(key,entry);originals.Add(entry.Brush,entry);if(Application.Current!=null)Application.Current.Resources[key]=entry.Brush;}
  return entry.Brush;
 }
 static Color ConvertColor(string role,Color c){return GzcGlass.MaterialColor(role,c,ConvertBaseColor(role,c));}
 static Color ConvertBaseColor(string role,Color c){
  if(!Dark||c.A==0)return c;
  int lo=Math.Min(c.R,Math.Min(c.G,c.B)),hi=Math.Max(c.R,Math.Max(c.G,c.B));bool bg=role=="Background"||role=="Field",border=role=="Border";
  string result;
  if(bg){
   if((c.R==242&&c.G==245&&c.B==250)||(c.R==244&&c.G==247&&c.B==252))result="#2A3947";
   else if(c.R>225&&c.G>220&&c.B<225)result="#3F3524";
   else if(c.G>c.R+8&&c.G>c.B+3&&lo>150)result="#173B32";
   else if(lo>220&&c.B>c.R+7)result="#364B5C";
   else if(lo>225)result=(c.R==255&&c.G==255&&c.B==255)?"#344756":"#2C3C4B";
   else if(lo>160)result="#354958";
   else if(c.B>c.R+25&&c.B>c.G&&hi>120)result="#236896";
   else if(c.G>c.R+45&&c.B>c.R+40&&hi>140)result="#279D9D";
   else if(c.R>c.G+40&&c.R>c.B+30)result="#79383D";
   else if(hi<115)result="#263744";
   else result="#24343F";
  }else if(border){
   if(c.R>c.B+25&&c.R>c.G)result="#BF9754";
   else if(c.B>c.R+45&&c.B>140)result="#5597BC";
   else result="#3B4E5D";
  }else{
   if(lo>225)result="#F0F4F7";
   else if(c.R>c.G+45&&c.R>c.B+30)result="#EF9E9E";
   else if(c.G>c.R+15&&c.G>c.B+5)result="#77D5B3";
   else if(c.R>c.B+40&&c.G>c.B+15)result="#E6BC7B";
   else if(c.B>c.R+45&&hi>140)result="#8FC5E7";
   else if(hi<125)result="#DCE6ED";
   else result="#A7BAC9";
  }
  var mapped=Hex(result);mapped.A=c.A;return mapped;
 }
 public static void Apply(bool dark,bool motion){
  Dark=dark;PressMotion=motion;
  foreach(var e in entries.Values.ToArray()){
   var color=ConvertColor(e.Role,e.Source);
   if(e.Brush.IsFrozen){e.Brush=new SolidColorBrush(color);originals.Add(e.Brush,e);}else e.Brush.Color=color;
   if(Application.Current!=null)Application.Current.Resources[e.Key]=e.Brush;
  }
  if(Application.Current==null)return;var resources=Application.Current.Resources;
  StationSetupAppearance.UpdateResources(resources,dark);
  resources["Gzc.PressOffset"]=motion?1.2:0.0;
  resources["Gzc.MotionEnabled"]=motion;
  resources[SystemColors.WindowBrushKey]=Brush("Background","#FFFFFF");resources[SystemColors.ControlBrushKey]=Brush("Background","#F2F5FA");
  resources[SystemColors.WindowTextBrushKey]=Brush("Foreground","#20324D");resources[SystemColors.ControlTextBrushKey]=Brush("Foreground","#20324D");
  resources[SystemColors.GrayTextBrushKey]=Brush("Foreground","#718198");resources[SystemColors.HighlightBrushKey]=Brush("Background","#236FC6");resources[SystemColors.HighlightTextBrushKey]=Brush("Foreground","#FFFFFF");
 }
 static readonly DependencyProperty[] colorProperties={Control.BackgroundProperty,Control.ForegroundProperty,Control.BorderBrushProperty,Panel.BackgroundProperty,Border.BackgroundProperty,Border.BorderBrushProperty,TextBlock.ForegroundProperty,TextBlock.BackgroundProperty,System.Windows.Shapes.Shape.FillProperty,System.Windows.Shapes.Shape.StrokeProperty};
 public static void ApplyElement(FrameworkElement element){
  if(element.Name=="GzcAmbientBackdrop"||element.Name.StartsWith("GzcUnifiedWindow"))return;
  foreach(var dp in colorProperties){if(BindingOperations.IsDataBound(element,dp))continue;var local=element.ReadLocalValue(dp) as SolidColorBrush;if(local==null)continue;string role=dp.Name=="Foreground"||dp.Name=="Stroke"||dp.Name=="Fill"?"Foreground":dp.Name=="BorderBrush"?"Border":"Background";var mapped=(SolidColorBrush)Map(role,local);Entry entry;if(originals.TryGetValue(mapped,out entry))element.SetResourceReference(dp,entry.Key);}
  var button=element as Button;if(button!=null)SetButtonGlyph(button);
  var field=element as Control;if((element is TextBoxBase||element is ComboBox||element is DataGrid)&&field.Background is SolidColorBrush&&!BindingOperations.IsDataBound(field,Control.BackgroundProperty)&&!(element.TryFindResource("Gzc.SetupWorkspaceAppearance") is bool)){var color=SourceColor(field.Background);Map("Field",new SolidColorBrush(color));field.SetResourceReference(Control.BackgroundProperty,Key("Field",color));}
  GzcGlass.ApplyElement(element);
 }
 public static void SetButtonGlyph(Button b){
  if(GetGlyph(b)!=null||b.DataContext is IoChannel)return;string name=b.Name+" "+(b.Content as string??"");string idle=null,pressed=null;
  if(name.Contains("白天")){idle="M11,8A3,3 0 1 1 5,8A3,3 0 1 1 11,8 M8,0V3 M8,13V16 M0,8H3 M13,8H16 M2,2L4,4 M12,12L14,14 M2,14L4,12 M12,4L14,2";pressed="M11,8A3,3 0 1 1 5,8A3,3 0 1 1 11,8 M8,1V3 M8,13V15 M1,8H3 M13,8H15";}
  else if(name.Contains("暗黑")){idle="M12,2A6,6 0 1 0 14,12A6,6 0 0 1 12,2";pressed="M11,3A5,5 0 1 0 13,11A5,5 0 0 1 11,3";}
  else if(name.Contains("设置 DO")){idle="M0,8H4 M4,4V12 M12,4V12 M5,8L11,3 M12,8H16";pressed="M0,8H4 M4,4V12 M12,4V12 M5,8H11 M12,8H16";}
  else if(name.Contains("等待 DI")){idle="M0,8H4 M4,4V12 M12,4V12 M12,8H16 M6,2H10 M8,2V5";pressed="M0,8H4 M4,4V12 M12,4V12 M12,8H16 M5,2H11 M8,2V6";}
  else if(name.Contains("延时")){idle="M14,8A6,6 0 1 1 2,8A6,6 0 1 1 14,8 M8,4V8L11,9";pressed="M14,8A6,6 0 1 1 2,8A6,6 0 1 1 14,8 M8,4V8L10,11";}
  else if(name.Contains("DI 分支")){idle="M8,1V5 M3,15V11L8,6L13,11V15";pressed="M8,1V5 M3,15V11L8,6 M9,7L13,11V15";}
  else if(name.Contains("调用动作块")){idle="M2,3H14V13H2Z M5,6H11V10H5Z";pressed="M2,3H14V13H2Z M6,6H12V10H6Z";}
  else if(name.Contains("保存")||name.Contains("Save")){idle="M2,2H14V14H2Z M5,2V6H11V2 M5,10H11V14H5Z";pressed="M2,3H14V15H2Z M5,3V7H11V3 M5,11H11V15H5Z";}
  else if(name.Contains("停止")||name.Contains("Stop")){idle="M3,3H13V13H3Z";pressed="M4,4H12V12H4Z";}
  else if(name.Contains("执行")||name.Contains("Run")||name.Contains("运行")){idle="M3,2L13,8L3,14Z";pressed="M5,2L15,8L5,14Z M1,3V13";}
  else if(name.Contains("拍照")||name.Contains("Capture")){idle="M2,5H5L6,3H10L11,5H14V13H2Z M10,9A2,2 0 1 1 6,9A2,2 0 1 1 10,9";pressed="M2,6H5L6,4H10L11,6H14V14H2Z M9.3,10A1.3,1.3 0 1 1 6.7,10A1.3,1.3 0 1 1 9.3,10";}
  else if(name.Contains("连接")||name.Contains("Connect")){idle="M1,5H6V11H1 M15,5H10V11H15 M6,8H7 M9,8H10";pressed="M2,5H7V11H2 M14,5H9V11H14 M7,8H9";}
  else if(name.Contains("导出")||name.Contains("Export")){idle="M2,10V14H14V10 M8,11V2 M5,5L8,2L11,5";pressed="M2,11V15H14V11 M8,10V1 M5,4L8,1L11,4";}
  else if(name.Contains("导入")||name.Contains("载入")||name.Contains("选择")||name.Contains("Browse")||name.Contains("Load")){idle="M2,10V14H14V10 M8,2V11 M5,8L8,11L11,8";pressed="M2,11V15H14V11 M8,3V12 M5,9L8,12L11,9";}
  else if(name.Contains("设置")||name.Contains("配置")){idle="M2,4H14 M2,8H14 M2,12H14 M5,2V6 M11,6V10 M7,10V14";pressed="M2,4H14 M2,8H14 M2,12H14 M7,2V6 M9,6V10 M9,10V14";}
  if(idle==null)return;var text=b.Content as string;if(!string.IsNullOrEmpty(text)&&"＋▶◎◷◇↻▣".Contains(text.Substring(0,1)))b.Content=text.Substring(1).TrimStart();GzcAppearance.SetEligible(b,!string.IsNullOrEmpty(text)&&text.Length>=2&&!b.Name.StartsWith("Nav"));var a=Geometry.Parse(idle);var p=Geometry.Parse(pressed);a.Freeze();p.Freeze();SetGlyph(b,a);SetPressedGlyph(b,p);
 }
}

public partial class Tool {
 bool appearanceReady,themeRefreshPending;Button dayModeButton,nightModeButton;bool pressFeedback=true;
 string AppearanceFile{get{return Path.Combine(settingsFolder,"appearance.json");}}
 [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
 void InitThemeSystem(){
  RegisterThemePalette();Application.Current.Resources.MergedDictionaries.Add(window.Resources);window.SetResourceReference(Control.ForegroundProperty,"Gzc.Foreground.FF20324D");window.SetResourceReference(GzcTheme.MotionEnabledProperty,"Gzc.MotionEnabled");
  var app=Application.Current;
  EventManager.RegisterClassHandler(typeof(FrameworkElement),FrameworkElement.LoadedEvent,new RoutedEventHandler((s,e)=>{var element=s as FrameworkElement;if(element==null)return;GzcTheme.ApplyElement(element);var host=element as Window;if(host!=null){ThemeCaption(host);QueueThemeRefresh();}else if(element is ContextMenu)QueueThemeRefresh();}),true);
  bool dark=true;try{var saved=Json.Read(File.ReadAllText(AppearanceFile));dark=Json.Bool(saved,"dark",true);pressFeedback=Json.Bool(saved,"press_feedback",true);ReadPageAppearance(saved);}catch{}
  var root=E<Grid>("MainLayout");root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});root.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});foreach(UIElement child in root.Children){if(Grid.GetColumn(child)==1)Grid.SetRow(child,1);else Grid.SetRowSpan(child,2);}
  var bar=new DockPanel{Margin=new Thickness(22,9,22,0)};Grid.SetColumn(bar,1);root.Children.Add(bar);var controls=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(controls,Dock.Right);bar.Children.Add(controls);
  mobileLauncher=SLButton("手机 · 未开启",ShowMobileControl);controls.Children.Add(mobileLauncher);
  var settings=SLButton("设置",ShowApplicationSettings);
  settings.Name="SettingsShortcut";
  settings.ToolTip="打开显示、实时画面与缓存设置";
  controls.Children.Add(settings);
  window.RegisterName(settings.Name,settings);
  bar.Children.Add(new TextBlock{Text="MECH-GZC / 工作站",Foreground=GzcTheme.Brush("Foreground","#718198"),FontSize=11,VerticalAlignment=VerticalAlignment.Center});
  library.Header="动作库";flowTab.Header="动作块编辑";foreach(var page in new[]{E<FrameworkElement>("ExportPage"),io,scenePage})page.IsVisibleChanged+=(s,e)=>{if((bool)e.NewValue)AnimatePage(s as FrameworkElement);};I<TabControl>("Tabs").SelectionChanged+=(s,e)=>{if(e.OriginalSource==s){var selected=I<TabControl>("Tabs").SelectedContent as FrameworkElement;if(selected!=null)AnimatePage(selected);}};appearanceReady=true;SetAppearance(dark,false);
 }
 void ThemeCaption(Window target){if(!OwnThemeWindow(target))return;try{UnifyChildTheme(target);int color=GzcTheme.Dark?0x00231B13:0x00FAF5F2;int text=GzcTheme.Dark?0x00EDE6DC:0x00473824;var handle=new WindowInteropHelper(target).Handle;DwmSetWindowAttribute(handle,35,ref color,4);DwmSetWindowAttribute(handle,36,ref text,4);GzcDesktopGlass.Apply(target);UnifyChildTheme(target);}catch{}}
 void QueueThemeRefresh(){if(themeRefreshPending||!appearanceReady)return;themeRefreshPending=true;window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(()=>{themeRefreshPending=false;foreach(Window target in Application.Current.Windows){ThemeTree(target);ThemeCaption(target);}}));}
 void SetAppearance(bool dark,bool save){
  bool changed=GzcTheme.Dark!=dark;
  GzcGlass.Configure(pageMaterial=="glass",pressFeedback&&appearanceIntensity>0,glassTarget=="desktop",glassTransparency,glassCanvas);GzcTheme.Apply(dark,pressFeedback);foreach(Window w in Application.Current.Windows){var owner=w;while(owner!=null&&owner!=window)owner=owner.Owner;if(owner!=window)continue;w.UpdateLayout();ThemeTree(w);ThemeCaption(w);}
  ApplyPageAppearance();
  var backdrop=new LinearGradientBrush();backdrop.StartPoint=new Point(0,0);backdrop.EndPoint=new Point(1,1);backdrop.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(dark?"#11161C":"#EDF1F6"),0));backdrop.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(dark?"#1C2530":"#FBFCFE"),.56));backdrop.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(dark?"#141B23":"#EAF0F6"),1));backdrop.Freeze();E<Grid>("MainLayout").Background=backdrop;if(changed&&window.IsVisible)AnimatePage(E<Grid>("MainLayout"));
  foreach(var channel in doChannels.Concat(diChannels).Concat(homeDo).Concat(homeDi).Concat(ioLinkDiCards).Concat(ioTrialDiCards).Distinct())channel.ThemeChanged();foreach(var card in ioLinkCards)card.ThemeChanged();
  if(vizCanvas!=null)vizCanvas.Background=CanvasGrid();
  if(dayModeButton!=null){dayModeButton.BorderBrush=GzcTheme.Brush("Border",dark?"#D7E2ED":"#3488CF");nightModeButton.BorderBrush=GzcTheme.Brush("Border",dark?"#3488CF":"#D7E2ED");}
  ApplyGlassMaterial();UpdateAmbientGlass();if(glassModeStatus!=null)glassModeStatus.Text=GzcDesktopGlass.Status+"。透明程度只影响背景；文字、实时状态和模型保持原值。";
  if(save)SaveAppearance();
 }
 void SaveAppearance(){
  if(appearanceReady){try{Directory.CreateDirectory(settingsFolder);File.WriteAllText(AppearanceFile,Json.Write(new{dark=GzcTheme.Dark,teaching_appearance=teachingAppearance,program_appearance=programAppearance,page_material=pageMaterial,glass_target=glassTarget,glass_transparency=glassTransparency,glass_canvas=glassCanvas,press_feedback=pressFeedback,button_skin=buttonSkin,density=pageDensity,radius=pageRadius,intensity=appearanceIntensity,scene_layout=sceneLayoutMode,hover_picture=hoverPicture,press_picture=pressPicture}),new System.Text.UTF8Encoding(false));}catch(Exception ex){SLNote("外观已应用，设置未保存："+ex.Message);}}
 }
 void ThemeTree(DependencyObject node){ThemeTreeWalk(node,new HashSet<DependencyObject>());}
 void AnimatePage(FrameworkElement page){if(page==null)return;if(!pressFeedback||appearanceIntensity<=0){page.BeginAnimation(UIElement.OpacityProperty,null);return;}var fade=new DoubleAnimation(1-.12*appearanceIntensity,1,new Duration(TimeSpan.FromMilliseconds(140))){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop};page.BeginAnimation(UIElement.OpacityProperty,fade,HandoffBehavior.SnapshotAndReplace);}
 void ThemeTreeWalk(DependencyObject node,HashSet<DependencyObject> visited){if(!visited.Add(node))return;var element=node as FrameworkElement;if(element!=null)GzcTheme.ApplyElement(element);if(node is Visual||node is System.Windows.Media.Media3D.Visual3D)for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)ThemeTreeWalk(VisualTreeHelper.GetChild(node,i),visited);foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>().ToArray())ThemeTreeWalk(child,visited);}
 void ShowApplicationSettings(){ShowPageSettings();}
}
}
