using System;using System.Linq;using System.ComponentModel;using System.Runtime.CompilerServices;using System.Windows;using System.Windows.Controls;using System.Windows.Media;
namespace MechMindExportTool {public partial class Tool {
 sealed class ChildThemeState {public Grid Host;public Border Content;}
 readonly ConditionalWeakTable<Window,ChildThemeState> childThemes=new ConditionalWeakTable<Window,ChildThemeState>();
 bool OwnThemeWindow(Window target){if(target==null)return false;if(target==window||target.Title.StartsWith("MECH-GZC",StringComparison.OrdinalIgnoreCase))return true;for(var owner=target.Owner;owner!=null;owner=owner.Owner)if(owner==window)return true;return target.Resources.MergedDictionaries.Any(r=>Object.ReferenceEquals(r,window.Resources));}
 void UnifyChildTheme(Window target){
  if(target==window||!OwnThemeWindow(target))return;
  target.FontFamily=window.FontFamily;target.FontSize=window.FontSize;target.UseLayoutRounding=true;
  target.SetResourceReference(Control.ForegroundProperty,"Gzc.Foreground.FF20324D");target.SetResourceReference(GzcAppearance.SkinProperty,"Gzc.ButtonSkin");target.SetResourceReference(GzcAppearance.PictureProperty,"Gzc.PictureAvailable");target.SetResourceReference(GzcTheme.MotionEnabledProperty,"Gzc.MotionEnabled");
  ChildThemeState state;if(!childThemes.TryGetValue(target,out state)){
   var content=target.Content as UIElement;if(content==null)return;
   var element=content as FrameworkElement;target.Content=null;state=new ChildThemeState{Host=new Grid{Name="GzcUnifiedWindowHost",Tag=element==null?null:element.Tag},Content=new Border{Name="GzcUnifiedWindowContent",Child=content}};
   state.Host.Children.Add(state.Content);target.Content=state.Host;childThemes.Add(target,state);
   var contentProperty=DependencyPropertyDescriptor.FromProperty(ContentControl.ContentProperty,typeof(Window));var stateForRelease=state;
   EventHandler released=(s,e)=>{if(!ReferenceEquals(target.Content,stateForRelease.Host))stateForRelease.Content.Child=null;};contentProperty.AddValueChanged(target,released);target.Closed+=(s,e)=>contentProperty.RemoveValueChanged(target,released);
   // Detached IO/3D panes return their original content to another parent on Closed.
   var frame=state;target.Closing+=(s,e)=>{if(e.Cancel)return;frame.Content.Child=null;target.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>{if(target.IsVisible&&ReferenceEquals(target.Content,frame.Host)&&frame.Content.Child==null)frame.Content.Child=content;}));};
  }
  bool glass=pageMaterial=="glass",dark=GzcTheme.Dark;bool desktop=glass&&glassTarget=="desktop"&&GzcDesktopGlass.Available;
  var foundation=dark?Color.FromRgb(45,60,74):Color.FromRgb(221,239,251);
  foundation.A=desktop?(byte)0:(byte)255;
  state.Host.Background=new SolidColorBrush(foundation);
  // One tinted sheet lets the desktop Acrylic show through the whole workspace.
  var sheet=dark?Color.FromRgb(39,57,74):Color.FromRgb(234,247,255);
  sheet.A=desktop?(byte)Math.Round(120-80*glassTransparency):glass?(byte)190:(byte)255;
  state.Content.Background=new SolidColorBrush(sheet);state.Content.Margin=new Thickness(glass?7:0);state.Content.CornerRadius=new CornerRadius(glass?20:0);state.Content.BorderThickness=new Thickness(glass?1:0);
  var rim=new LinearGradientBrush(dark?Color.FromArgb(135,214,239,251):Color.FromArgb(245,255,255,255),dark?Color.FromArgb(42,151,180,200):Color.FromArgb(105,133,177,197),105);rim.Freeze();state.Content.BorderBrush=rim;
 }
}}
