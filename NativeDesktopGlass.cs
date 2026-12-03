using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace MechMindExportTool {
// Native DWM backdrop keeps normal WPF rendering, titlebar dragging and resizing.
public static class GzcDesktopGlass {
 [StructLayout(LayoutKind.Sequential)]struct Margins {public int Left,Right,Top,Bottom;public Margins(int value){Left=Right=Top=Bottom=value;}}
 [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
 [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(IntPtr hwnd,int attribute,out int value,int size);
 [DllImport("dwmapi.dll")]static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd,ref Margins margins);
 sealed class State {public bool Hooked,Active;public Brush Original;public int LastResult;}
 static readonly ConditionalWeakTable<Window,State> states=new ConditionalWeakTable<Window,State>();
 public static bool Available=true;public static string Status="未启用桌面玻璃";
 public static int Backdrop(Window window){int value=0;try{DwmGetWindowAttribute(new WindowInteropHelper(window).Handle,38,out value,4);}catch{}return value;}
 public static void Apply(Window window){if(window==null)return;var state=states.GetValue(window,k=>new State());if(!state.Hooked){state.Hooked=true;window.SourceInitialized+=(s,e)=>Apply(window);}
  var handle=new WindowInteropHelper(window).Handle;if(handle==IntPtr.Zero)return;bool enable=GzcGlass.Enabled&&GzcGlass.Desktop;try{
   var source=HwndSource.FromHwnd(handle);if(enable){int kind=3;int result=DwmSetWindowAttribute(handle,38,ref kind,4);state.LastResult=result;if(result!=0){Available=false;Status="当前系统不支持桌面 Acrylic，使用软件内玻璃";return;}Available=true;if(!state.Active){state.Original=window.Background;state.Active=true;}var margins=new Margins(-1);DwmExtendFrameIntoClientArea(handle,ref margins);window.Background=Brushes.Transparent;if(source!=null&&source.CompositionTarget!=null)source.CompositionTarget.BackgroundColor=Colors.Transparent;int dark=GzcTheme.Dark?1:0;DwmSetWindowAttribute(handle,20,ref dark,4);int automatic=-1;DwmSetWindowAttribute(handle,35,ref automatic,4);Status="系统桌面 Acrylic 已启用";
   }else{if(state.Active){int none=1;DwmSetWindowAttribute(handle,38,ref none,4);var margins=new Margins(0);DwmExtendFrameIntoClientArea(handle,ref margins);if(source!=null&&source.CompositionTarget!=null)source.CompositionTarget.BackgroundColor=Colors.White;window.Background=state.Original??GzcTheme.Brush("Background","#F2F5FA");state.Active=false;}Status=GzcGlass.Enabled?"软件背景玻璃":"常规页面";}
  }catch(Exception ex){Status="桌面材质未启用："+ex.GetType().Name;}
 }
}
}
