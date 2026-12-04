using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace MechMindExportTool {
internal static class GzcDesktopWallpaper {
    [StructLayout(LayoutKind.Sequential)]
    struct ScreenRect {
        public int Left,Top,Right,Bottom;
        public Rect Area {get {return new Rect(Left,Top,Math.Max(0,Right-Left),Math.Max(0,Bottom-Top));}}
    }
    [ComImport,Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface DesktopWallpaper {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitor,[MarshalAs(UnmanagedType.LPWStr)] string path);
        void GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitor,[MarshalAs(UnmanagedType.LPWStr)] out string path);
        void GetMonitorDevicePathAt(uint index,[MarshalAs(UnmanagedType.LPWStr)] out string monitor);
        void GetMonitorDevicePathCount(out uint count);
        void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitor,out ScreenRect rect);
        void SetBackgroundColor(uint color);
        void GetBackgroundColor(out uint color);
        void SetPosition(int position);
        void GetPosition(out int position);
    }
    sealed class ScreenImage {
        public Rect Screen;
        public BitmapSource Image;
    }
    static readonly Guid DesktopWallpaperClass=new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD");
    static ScreenImage[] screens=new ScreenImage[0];
    static DateTime refreshed=DateTime.MinValue;
    static Color solid=Color.FromRgb(58,81,99);
    static int position=4;
    static DateTime nextShellProbe=DateTime.MinValue, shellFrameTime=DateTime.MinValue;
    static GzcShellWallpaperCapture.Layer[] shellLayers=new GzcShellWallpaperCapture.Layer[0];
    static Task<GzcShellWallpaperCapture.Layer[]> pendingCapture;
    static bool hasLiveDesktop;
    internal static bool UsesLiveShell {get{return PreviewImage==null&&shellLayers.Length>0&&DateTime.UtcNow-shellFrameTime<TimeSpan.FromSeconds(12);}}
    internal static BitmapSource PreviewImage;
    internal static Rect PreviewDesktop;

    static void RefreshShell(){
        var now=DateTime.UtcNow;
        if(pendingCapture!=null&&pendingCapture.IsCompleted){
            if(pendingCapture.Status==TaskStatus.RanToCompletion){
                var result=pendingCapture.Result;
                if(result.Length==0||result.Any(layer=>layer.Image!=null)){
                    shellLayers=result;
                    shellFrameTime=now;
                }
            }else{var observed=pendingCapture.Exception;}
            pendingCapture=null;
        }
        if(pendingCapture!=null||now<nextShellProbe)return;
        nextShellProbe=now.AddSeconds(3);
        var layers=GzcShellWallpaperCapture.FindLayers();
        hasLiveDesktop=layers.Length>0;
        if(!hasLiveDesktop){shellLayers=layers;return;}
        if(shellLayers.Any(frame=>!layers.Any(layer=>layer.Window==frame.Window&&layer.Screen==frame.Screen)))
            shellLayers=new GzcShellWallpaperCapture.Layer[0];
        pendingCapture=Task.Run(()=>{
            foreach(var layer in layers){
                try{layer.Image=GzcShellWallpaperCapture.Capture(layer.Window);}
                catch(COMException){}catch(ArgumentException){}catch(NotSupportedException){}
                catch(TypeLoadException){}catch(MissingMethodException){}catch(InvalidOperationException){}
            }
            return layers;
        });
    }

    static void Load(){
        if(DateTime.UtcNow-refreshed<TimeSpan.FromSeconds(10))return;
        refreshed=DateTime.UtcNow;
        DesktopWallpaper api=null;
        try{
            api=(DesktopWallpaper)Activator.CreateInstance(Type.GetTypeFromCLSID(DesktopWallpaperClass,true));
            uint count,color;
            api.GetMonitorDevicePathCount(out count);
            api.GetPosition(out position);
            api.GetBackgroundColor(out color);
            solid=Color.FromRgb((byte)color,(byte)(color>>8),(byte)(color>>16));
            var result=new List<ScreenImage>();
            var cache=new Dictionary<string,BitmapSource>(StringComparer.OrdinalIgnoreCase);
            for(uint i=0;i<count;i++){
                string key,path;
                ScreenRect rect;
                api.GetMonitorDevicePathAt(i,out key);
                api.GetMonitorRECT(key,out rect);
                api.GetWallpaper(key,out path);
                BitmapSource image=null;
                if(!String.IsNullOrWhiteSpace(path)&&File.Exists(path)){
                    if(!cache.TryGetValue(path,out image)){
                        var bitmap=new BitmapImage();
                        bitmap.BeginInit();
                        bitmap.UriSource=new Uri(path);
                        bitmap.CacheOption=BitmapCacheOption.OnLoad;
                        bitmap.DecodePixelWidth=260;
                        bitmap.EndInit();
                        bitmap.Freeze();
                        cache[path]=image=bitmap;
                    }
                }
                if(rect.Area.Width>0&&rect.Area.Height>0)result.Add(new ScreenImage{Screen=rect.Area,Image=image});
            }
            screens=result.ToArray();
        }catch(COMException){}
         catch(IOException){}
         catch(UnauthorizedAccessException){}
         catch(NotSupportedException){}
        finally{if(api!=null)Marshal.ReleaseComObject(api);}
        if(screens.Length==0)LoadWindowsProfile();
    }

    static void LoadWindowsProfile(){
        try{
            using(var desktop=Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop")){
                if(desktop==null)return;
                string path=Convert.ToString(desktop.GetValue("WallPaper"));
                if(!File.Exists(path))path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Microsoft","Windows","Themes","TranscodedWallpaper");
                BitmapSource image=null;
                if(File.Exists(path)){
                    var bitmap=new BitmapImage();
                    bitmap.BeginInit();bitmap.UriSource=new Uri(path);bitmap.CacheOption=BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth=260;bitmap.EndInit();bitmap.Freeze();image=bitmap;
                }
                switch(Convert.ToString(desktop.GetValue("WallpaperStyle"))){
                    case "2":position=2;break;
                    case "6":position=3;break;
                    case "10":position=4;break;
                    case "22":position=5;break;
                    default:position=Convert.ToString(desktop.GetValue("TileWallpaper"))=="1"?1:0;break;
                }
                screens=GzcShellWallpaperCapture.MonitorPixels().Select(monitor=>new ScreenImage{Screen=monitor,Image=image}).ToArray();
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}catch(NotSupportedException){}
    }

    static Rect ImageBounds(BitmapSource image,Rect area,int mode){
        if(mode==2)return area;
        double scale=1;
        if(mode>=3)scale=mode==3?Math.Min(area.Width/image.PixelWidth,area.Height/image.PixelHeight)
            :Math.Max(area.Width/image.PixelWidth,area.Height/image.PixelHeight);
        double width=image.PixelWidth*scale,height=image.PixelHeight*scale;
        return new Rect(area.Left+(area.Width-width)/2,area.Top+(area.Height-height)/2,width,height);
    }

    internal static Rect MapPixelsToClient(Rect source,Rect client,Rect viewport){
        double x=viewport.Width/client.Width,y=viewport.Height/client.Height;
        return new Rect(viewport.X+(source.X-client.X)*x,viewport.Y+(source.Y-client.Y)*y,source.Width*x,source.Height*y);
    }
    internal static Brush ForWindow(Window window){
        if(window.ActualWidth<=0||window.ActualHeight<=0||!window.IsLoaded)return null;
        if(PreviewImage==null){RefreshShell();Load();}
        bool live=UsesLiveShell;
        var sources=PreviewImage!=null?new[]{new ScreenImage{Screen=PreviewDesktop,Image=PreviewImage}}
            :hasLiveDesktop?shellLayers.Select(layer=>new ScreenImage{Screen=layer.Screen,Image=live?layer.Image:null}).ToArray():screens;
        if(hasLiveDesktop&&PreviewImage==null&&sources.Length==0)return new SolidColorBrush(GzcTheme.Dark?Color.FromRgb(39,57,74):Color.FromRgb(231,242,250));
        if(sources.Length==0)return null;
        var viewport=new Rect(0,0,window.ActualWidth,window.ActualHeight);
        var pixels=GzcShellWallpaperCapture.ClientPixels(new System.Windows.Interop.WindowInteropHelper(window).Handle);
        if(pixels.IsEmpty)return null;
        Func<Rect,Rect> local=rect=>MapPixelsToClient(rect,pixels,viewport);
        var virtualArea=sources.Select(entry=>entry.Screen).Aggregate((a,b)=>Rect.Union(a,b));
        var drawing=new DrawingGroup{ClipGeometry=new RectangleGeometry(viewport)};
        using(var layer=drawing.Open()){
            layer.DrawRectangle(new SolidColorBrush(solid),null,viewport);
            foreach(var source in sources){
                var clip=Rect.Intersect(local(source.Screen),viewport);
                if(clip.IsEmpty||source.Image==null)continue;
                layer.PushClip(new RectangleGeometry(clip));
                if(PreviewImage!=null||live)layer.DrawImage(source.Image,local(source.Screen));
                else if(position==1){
                    var image=new ImageBrush(source.Image){TileMode=TileMode.Tile,Stretch=Stretch.Fill,ViewportUnits=BrushMappingMode.Absolute,
                        Viewport=local(new Rect(source.Screen.TopLeft,new Size(source.Image.PixelWidth,source.Image.PixelHeight)))};
                    layer.DrawRectangle(image,null,clip);
                }else layer.DrawImage(source.Image,local(ImageBounds(source.Image,position==5?virtualArea:source.Screen,position)));
                layer.Pop();
            }
            byte tint=(byte)Math.Round(147-95*GzcGlass.Transparency);
            Color tone=GzcTheme.Dark?Color.FromArgb((byte)Math.Min(220,tint+25),24,38,52):Color.FromArgb(tint,228,242,253);
            layer.DrawRectangle(new SolidColorBrush(tone),null,viewport);
        }
        drawing.Freeze();
        var brush=new DrawingBrush(drawing){Stretch=Stretch.Fill};
        brush.Freeze();
        return brush;
    }
}
}
