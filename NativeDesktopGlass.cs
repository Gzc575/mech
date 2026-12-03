using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MechMindExportTool {
// Native DWM backdrop keeps normal WPF rendering, titlebar dragging and resizing.
public static class GzcDesktopGlass {
 [StructLayout(LayoutKind.Sequential)]struct Margins {public int Left,Right,Top,Bottom;public Margins(int value){Left=Right=Top=Bottom=value;}}
 [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
 [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(IntPtr hwnd,int attribute,out int value,int size);
 [DllImport("dwmapi.dll")]static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd,ref Margins margins);
 sealed class State {public bool Hooked,Active;public Brush Original;public int LastResult;public int CaptionResult,CaptionValue;}
 static readonly ConditionalWeakTable<Window,State> states=new ConditionalWeakTable<Window,State>();
 static System.Windows.Threading.DispatcherTimer wallpaperTimer;
 public static bool Available=true;public static string Status="未启用桌面玻璃";
 public static int Backdrop(Window window){int value=0;try{DwmGetWindowAttribute(new WindowInteropHelper(window).Handle,38,out value,4);}catch{}return value;}
  static void UpdateWallpaper(Window window,State state){
  if(!state.Active||!GzcGlass.Enabled||!GzcGlass.Desktop)return;
  var wallpaper=GzcDesktopWallpaper.ForWindow(window);
    window.Background=wallpaper??Brushes.Transparent;
  if(wallpaper!=null){
   var shade=CaptionColor(window);
   int caption=shade.R|(shade.G<<8)|(shade.B<<16);
   int luminance=(shade.R*299+shade.G*587+shade.B*114)/1000;
   int text=luminance>=139?0x00473824:0x00F0E9E4;
   var handle=new WindowInteropHelper(window).Handle;
   state.CaptionValue=caption;state.CaptionResult=DwmSetWindowAttribute(handle,35,ref caption,4);
   DwmSetWindowAttribute(handle,36,ref text,4);
  }
  Status=wallpaper==null?"桌面 Acrylic":GzcDesktopWallpaper.UsesLiveShell?"实时桌面玻璃":"桌面壁纸玻璃";
 }
 internal static Color CaptionColor(Window window){
  if(!(window.Background is DrawingBrush))return GzcTheme.Dark?Color.FromRgb(39,57,74):Color.FromRgb(231,242,250);
  var area=new Rect(0,0,window.ActualWidth,window.ActualHeight);
  var visual=new DrawingVisual();
  using(var painter=visual.RenderOpen()){
   painter.PushTransform(new TranslateTransform(-Math.Floor(area.Width*.42),-12));
   painter.DrawRectangle(window.Background,null,area);
   painter.Pop();
  }
  var bitmap=new RenderTargetBitmap(1,1,96,96,PixelFormats.Pbgra32);
  bitmap.Render(visual);
  var pixel=new byte[4];bitmap.CopyPixels(pixel,4,0);
  var top=Color.FromRgb(pixel[2],pixel[1],pixel[0]);
  var panel=GzcTheme.Dark?Color.FromRgb(39,57,74):Color.FromRgb(234,247,255);
  return Color.FromRgb((byte)((top.R*3+panel.R)/4),(byte)((top.G*3+panel.G)/4),(byte)((top.B*3+panel.B)/4));
 }
 internal static int CaptionResultCode(Window window){return states.GetValue(window,k=>new State()).CaptionResult;}
 internal static int CaptionAttribute(Window window){
  int value;
  return DwmGetWindowAttribute(new WindowInteropHelper(window).Handle,35,out value,4)==0?value:-1;
 }
 static void StartWallpaperRefresh(){
  if(wallpaperTimer==null){
   wallpaperTimer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
   wallpaperTimer.Tick+=(s,e)=>{
    bool active=false;
    foreach(Window current in Application.Current.Windows){
     State state;
     if(!GzcGlass.Enabled||!GzcGlass.Desktop||!current.IsVisible||current.WindowState==WindowState.Minimized||
        !states.TryGetValue(current,out state)||!state.Active)continue;
     active=true;
     UpdateWallpaper(current,state);
    }
    if(!active)wallpaperTimer.Stop();
   };
  }
  wallpaperTimer.Start();
 }
 public static void Apply(Window window){if(window==null)return;var state=states.GetValue(window,k=>new State());if(!state.Hooked){state.Hooked=true;window.SourceInitialized+=(s,e)=>Apply(window);window.Loaded+=(s,e)=>Apply(window);window.LocationChanged+=(s,e)=>UpdateWallpaper(window,state);window.SizeChanged+=(s,e)=>UpdateWallpaper(window,state);window.Activated+=(s,e)=>UpdateWallpaper(window,state);}
  var handle=new WindowInteropHelper(window).Handle;if(handle==IntPtr.Zero)return;bool enable=GzcGlass.Enabled&&GzcGlass.Desktop;try{
   var source=HwndSource.FromHwnd(handle);if(enable){int kind=3;int result=DwmSetWindowAttribute(handle,38,ref kind,4);state.LastResult=result;if(result!=0){Available=false;Status="当前系统不支持桌面 Acrylic，使用软件内玻璃";return;}Available=true;if(!state.Active){state.Original=window.Background;state.Active=true;}var margins=new Margins(-1);DwmExtendFrameIntoClientArea(handle,ref margins);window.Background=Brushes.Transparent;if(source!=null&&source.CompositionTarget!=null)source.CompositionTarget.BackgroundColor=Colors.Transparent;int dark=GzcTheme.Dark?1:0;DwmSetWindowAttribute(handle,20,ref dark,4);int automatic=-1;DwmSetWindowAttribute(handle,35,ref automatic,4);UpdateWallpaper(window,state);StartWallpaperRefresh();
   }else{if(state.Active){int none=1;DwmSetWindowAttribute(handle,38,ref none,4);var margins=new Margins(0);DwmExtendFrameIntoClientArea(handle,ref margins);if(source!=null&&source.CompositionTarget!=null)source.CompositionTarget.BackgroundColor=Colors.White;window.Background=state.Original??GzcTheme.Brush("Background","#F2F5FA");state.Active=false;}Status=GzcGlass.Enabled?"软件背景玻璃":"常规页面";}
  }catch(Exception ex){Status="桌面材质未启用："+ex.GetType().Name;}
 }
}
}
