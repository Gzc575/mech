using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace MechMindExportTool {
// DWM supplies the window backdrop. Client surfaces use translucent vector fills. No bitmap readback or idle render loop.
public static class GzcGlass {
 sealed class Surface {public string BackgroundKey,BorderKey;public Color Source;public bool Dark;public RadialGradientBrush Light;public Brush Material;}
 static readonly ConditionalWeakTable<Border,Surface> surfaces=new ConditionalWeakTable<Border,Surface>();
 static readonly ConditionalWeakTable<Window,object> windows=new ConditionalWeakTable<Window,object>();
 static readonly List<WeakReference> tracked=new List<WeakReference>();
 public static bool Enabled{get;private set;}public static bool Motion{get;private set;}public static bool Desktop{get;private set;}public static bool CanvasGlass=true;public static double Transparency=.55;static int lastMove;
 public static byte SurfaceAlpha{get{return (byte)Math.Round(255*(1-Transparency));}}
 public static Color MaterialColor(string role,Color source,Color mapped){if(!Enabled||source.A==0)return mapped;if(role=="Field"){mapped.A=(byte)Math.Min(source.A,(byte)230);return mapped;}if(role!="Background")return mapped;int lo=Math.Min(source.R,Math.Min(source.G,source.B)),hi=Math.Max(source.R,Math.Max(source.G,source.B));bool root=(source.R==242&&source.G==245&&source.B==250)||(source.R==244&&source.G==247&&(source.B==252||source.B==251));bool canvas=hi<90&&source.B>source.R&&source.G>=source.R;bool neutral=(lo>225&&hi-lo<18)||(lo>225&&source.B>=source.G&&source.G>=source.R);bool sidebar=source.R==17&&source.G==33&&source.B==57;bool selected=source.R==35&&source.G==61&&source.B==93;if(root)mapped.A=0;else if(neutral||sidebar||selected||canvas&&CanvasGlass)mapped.A=(byte)Math.Min(source.A,SurfaceAlpha+(selected?24:0));return mapped;}
 public static void Configure(bool enabled,bool motion){Configure(enabled,motion,Desktop,Transparency,CanvasGlass);}
 public static void Configure(bool enabled,bool motion,bool desktop,double transparency,bool canvas){Enabled=enabled;Motion=enabled&&motion;Desktop=desktop;Transparency=double.IsNaN(transparency)||double.IsInfinity(transparency)?.55:Math.Max(.1,Math.Min(.85,transparency));CanvasGlass=canvas;foreach(var weak in tracked.ToArray()){var b=weak.Target as Border;if(b==null){tracked.Remove(weak);continue;}Surface old;if(!surfaces.TryGetValue(b,out old))continue;b.SetResourceReference(Border.BackgroundProperty,old.BackgroundKey);b.SetResourceReference(Border.BorderBrushProperty,old.BorderKey);surfaces.Remove(b);}tracked.Clear();}
 public static void ApplyElement(FrameworkElement element){
  var window=element as Window;if(window!=null){Hook(window);GzcDesktopGlass.Apply(window);return;}var border=element as Border;if(border==null)return;
  Surface old;if(surfaces.TryGetValue(border,out old)){if(ReferenceEquals(border.Background,old.Material))return;border.SetResourceReference(Border.BorderBrushProperty,old.BorderKey);surfaces.Remove(border);tracked.RemoveAll(w=>ReferenceEquals(w.Target,border));}
  if(!Enabled||border.Child==null||BindingOperations.IsDataBound(border,Border.BackgroundProperty)||BindingOperations.IsDataBound(border,Border.BorderBrushProperty))return;
  if(border.Name=="KeyFace"||border.Name=="InputBorder"||border.Name=="TabBorder")return;
  var background=border.Background as SolidColorBrush;if(background==null)return;var source=GzcTheme.SourceColor(background);if(source.A<180||Math.Min(source.R,Math.Min(source.G,source.B))<225)return;
  DependencyObject parent=border;for(int i=0;i<10&&parent!=null;i++){if(parent is ButtonBase||parent is TextBoxBase||parent is ComboBox||parent is DataGridRow||parent is DataGridCell)return;parent=VisualTreeHelper.GetParent(parent);}
  var outline=border.BorderBrush as SolidColorBrush;if(outline==null)return;Color borderSource=GzcTheme.SourceColor(outline);
  var entry=new Surface{BackgroundKey=GzcTheme.Key("Background",source),BorderKey=GzcTheme.Key("Border",borderSource),Source=source,Dark=GzcTheme.Dark};
  // Register restoration resources even for a card originally using a literal brush.
  GzcTheme.Map("Background",new SolidColorBrush(source));GzcTheme.Map("Border",new SolidColorBrush(borderSource));
  // A clear center carries the backdrop; a restrained edge gives small tiles their thickness.
  var baseColor=background.Color;var top=baseColor;top.A=(byte)Math.Min(235,SurfaceAlpha+18);var bottom=baseColor;bottom.A=(byte)Math.Max(18,SurfaceAlpha-28);
  var foundation=new LinearGradientBrush(top,bottom,90);foundation.GradientStops.Insert(1,new GradientStop(Color.FromArgb((byte)Math.Max(18,SurfaceAlpha-14),baseColor.R,baseColor.G,baseColor.B),.45));foundation.Freeze();var light=new RadialGradientBrush();light.Center=new Point(.22,-.12);light.GradientOrigin=light.Center;light.RadiusX=.7;light.RadiusY=.5;light.GradientStops.Add(new GradientStop(Color.FromArgb(GzcTheme.Dark?(byte)42:(byte)58,231,249,255),0));light.GradientStops.Add(new GradientStop(Color.FromArgb(0,231,249,255),1));entry.Light=light;
  var drawings=new DrawingGroup();var rectangle=new RectangleGeometry(new Rect(0,0,1,1));drawings.Children.Add(new GeometryDrawing(foundation,null,rectangle));drawings.Children.Add(new GeometryDrawing(light,null,rectangle));entry.Material=new DrawingBrush(drawings){Stretch=Stretch.Fill};border.Background=entry.Material;
  var rim=new LinearGradientBrush{StartPoint=new Point(0,0),EndPoint=new Point(.85,1)};rim.GradientStops.Add(new GradientStop(Color.FromArgb(GzcTheme.Dark?(byte)165:(byte)245,238,251,255),0));rim.GradientStops.Add(new GradientStop(Color.FromArgb(GzcTheme.Dark?(byte)42:(byte)95,189,216,231),.38));rim.GradientStops.Add(new GradientStop(Color.FromArgb(GzcTheme.Dark?(byte)23:(byte)65,104,151,177),.72));rim.GradientStops.Add(new GradientStop(Color.FromArgb(GzcTheme.Dark?(byte)106:(byte)190,220,241,249),1));rim.Freeze();border.BorderBrush=rim;
  surfaces.Add(border,entry);tracked.Add(new WeakReference(border));var host=Window.GetWindow(border);if(host!=null)Hook(host);
 }
 static void Hook(Window window){object marker;if(windows.TryGetValue(window,out marker))return;windows.Add(window,new object());window.AddHandler(Mouse.PreviewMouseMoveEvent,new MouseEventHandler((sender,args)=>{if(!Motion)return;int now=Environment.TickCount;if(lastMove!=0&&unchecked(now-lastMove)<32)return;lastMove=now;var node=args.OriginalSource as DependencyObject;for(int i=0;i<20&&node!=null;i++){var b=node as Border;Surface entry;if(b!=null&&surfaces.TryGetValue(b,out entry)&&b.ActualWidth>0&&b.ActualHeight>0){var at=args.GetPosition(b);var p=new Point(Math.Max(0,Math.Min(1,at.X/b.ActualWidth)),Math.Max(0,Math.Min(1,at.Y/b.ActualHeight)));entry.Light.Center=p;entry.Light.GradientOrigin=p;break;}node=node is Visual||node is System.Windows.Media.Media3D.Visual3D?VisualTreeHelper.GetParent(node):LogicalTreeHelper.GetParent(node);}}),true);}
}
public partial class Tool {
 string pageMaterial="glass",glassTarget="desktop";double glassTransparency=.55;bool glassCanvas=true;
 void ApplyGlassMaterial(){foreach(Window target in Application.Current.Windows){var owner=target;while(owner!=null&&owner!=window)owner=owner.Owner;if(owner==window){ThemeTree(target);GzcDesktopGlass.Apply(target);}}if(pageMaterial=="glass"){if(glassTarget=="desktop"&&GzcDesktopGlass.Available)E<Grid>("MainLayout").Background=Brushes.Transparent;else{var background=new LinearGradientBrush();background.StartPoint=new Point(0,0);background.EndPoint=new Point(1,1);background.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(GzcTheme.Dark?"#0D1B2A":"#DCEAF3"),0));background.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(GzcTheme.Dark?"#283446":"#F4F0F8"),.5));background.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(GzcTheme.Dark?"#102E35":"#DDEFEF"),1));background.Freeze();E<Grid>("MainLayout").Background=background;}if(sceneStage!=null&&glassCanvas)sceneStage.Background=GzcTheme.Brush("Background","#172535");}}
}
}
