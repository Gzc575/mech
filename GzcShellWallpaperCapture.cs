using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;

namespace MechMindExportTool {
internal static class GzcShellWallpaperCapture {
    delegate bool EnumerateWindow(IntPtr window,IntPtr data);
    delegate bool EnumerateMonitor(IntPtr monitor,IntPtr dc,ref Bounds bounds,IntPtr data);
    [StructLayout(LayoutKind.Sequential)] struct PixelPoint { public int X,Y; }
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc,IntPtr clip,EnumerateMonitor callback,IntPtr data);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window,out Bounds bounds);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr window,ref PixelPoint point);

    // Keep Win32 capture bounds and WPF's client origin in the same pixel space.
    static T WithPhysicalCoordinates<T>(Func<T> read){
        IntPtr previous=IntPtr.Zero;
        try{previous=SetThreadDpiAwarenessContext(new IntPtr(-4));}catch(EntryPointNotFoundException){}
        try{return read();}
        finally{if(previous!=IntPtr.Zero)SetThreadDpiAwarenessContext(previous);}
    }
    internal static Rect[] MonitorPixels(){
        return WithPhysicalCoordinates(()=>{
            var areas=new List<Rect>();
            EnumDisplayMonitors(IntPtr.Zero,IntPtr.Zero,delegate(IntPtr monitor,IntPtr dc,ref Bounds bounds,IntPtr data){
                if(bounds.Right>bounds.Left&&bounds.Bottom>bounds.Top)
                    areas.Add(new Rect(bounds.Left,bounds.Top,bounds.Right-bounds.Left,bounds.Bottom-bounds.Top));
                return true;
            },IntPtr.Zero);
            return areas.Distinct().ToArray();
        });
    }
    internal static Rect ClientPixels(IntPtr window){
        return WithPhysicalCoordinates(()=>{
            Bounds bounds;
            if(!GetClientRect(window,out bounds))return Rect.Empty;
            var start=new PixelPoint{X=bounds.Left,Y=bounds.Top};
            var end=new PixelPoint{X=bounds.Right,Y=bounds.Bottom};
            if(!ClientToScreen(window,ref start)||!ClientToScreen(window,ref end)||end.X<=start.X||end.Y<=start.Y)
                return Rect.Empty;
            return new Rect(start.X,start.Y,end.X-start.X,end.Y-start.Y);
        });
    }
    [StructLayout(LayoutKind.Sequential)] struct Bounds { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumerateWindow callback,IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr window,EnumerateWindow callback,IntPtr data);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window,out Bounds bounds);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr window,StringBuilder name,int count);
    [DllImport("combase.dll",CharSet=CharSet.Unicode)] static extern int WindowsCreateString(string name,int length,out IntPtr value);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr value);
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr name,ref Guid iid,out IntPtr factory);
    [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter,int driver,IntPtr software,uint flags,IntPtr levels,uint count,uint sdk,out IntPtr device,out int level,out IntPtr context);
    [DllImport("d3d11.dll")] static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi,out IntPtr device);

    [ComImport,Guid("3628e81b-3cac-4c60-b7f4-23ce0e0c3356"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface CaptureItemInterop {
        [PreserveSig] int CreateForWindow(IntPtr window,ref Guid iid,out IntPtr item);
    }
    [ComImport,Guid("905a0fef-bc53-11df-8c49-001e4fc686da"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface BufferBytes { IntPtr GetBytes(); }

    internal sealed class Layer {
        public IntPtr Window;
        public Rect Screen;
        public BitmapSource Image;
    }

    static Rect ScreenArea(IntPtr window){
        Bounds bounds;
        if(!GetWindowRect(window,out bounds)||bounds.Right<=bounds.Left||bounds.Bottom<=bounds.Top)return Rect.Empty;
        return new Rect(bounds.Left,bounds.Top,bounds.Right-bounds.Left,bounds.Bottom-bounds.Top);
    }

    internal static Layer[] FindLayers(){
        return WithPhysicalCoordinates(FindLayersInPixelSpace);
    }

    static Layer[] FindLayersInPixelSpace(){
        var shell=GetShellWindow();
        if(shell==IntPtr.Zero)return new Layer[0];
        uint explorer;
        GetWindowThreadProcessId(shell,out explorer);
        var monitors=MonitorPixels();
        var layers=new List<Layer>();
        EnumWindows((root,data)=>{
            uint process;
            GetWindowThreadProcessId(root,out process);
            if(process!=explorer||!IsWindowVisible(root))return true;
            var name=new StringBuilder(32);
            GetClassName(root,name,name.Capacity);
            if(root!=shell&&name.ToString()!="WorkerW")return true;
            var screen=ScreenArea(root);
            if(screen.IsEmpty)return true;
            EnumChildWindows(root,(child,unused)=>{
                uint owner;
                GetWindowThreadProcessId(child,out owner);
                if(owner==0||owner==explorer||!IsWindowVisible(child))return true;
                var candidate=ScreenArea(child);
                if(candidate.IsEmpty)return true;
                foreach(var monitor in monitors){
                    var overlap=Rect.Intersect(candidate,monitor);
                    if(overlap.IsEmpty||overlap.Width<monitor.Width*.8||overlap.Height<monitor.Height*.8)continue;
                    layers.Add(new Layer{Window=root,Screen=screen});
                    return false;
                }
                return true;
            },IntPtr.Zero);
            return true;
        },IntPtr.Zero);
        return layers.ToArray();
    }

    internal static BitmapSource Capture(IntPtr window){
        IntPtr name=IntPtr.Zero,factory=IntPtr.Zero,itemPointer=IntPtr.Zero,device=IntPtr.Zero,
            context=IntPtr.Zero,dxgi=IntPtr.Zero,wrapped=IntPtr.Zero;
        try{
            const string runtimeClass="Windows.Graphics.Capture.GraphicsCaptureItem";
            Marshal.ThrowExceptionForHR(WindowsCreateString(runtimeClass,runtimeClass.Length,out name));
            var iid=typeof(CaptureItemInterop).GUID;
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name,ref iid,out factory));
            var interop=(CaptureItemInterop)Marshal.GetTypedObjectForIUnknown(factory,typeof(CaptureItemInterop));
            var itemId=new Guid("79c3f95b-31f7-4ec2-a464-632ef5d30760");
            Marshal.ThrowExceptionForHR(interop.CreateForWindow(window,ref itemId,out itemPointer));
            var item=(GraphicsCaptureItem)Marshal.GetObjectForIUnknown(itemPointer);
            if(item.Size.Width<=0||item.Size.Height<=0)return null;
            int level;
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero,1,IntPtr.Zero,0x20,IntPtr.Zero,0,7,out device,out level,out context));
            var dxgiId=new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device,ref dxgiId,out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi,out wrapped));
            using(var graphics=(IDirect3DDevice)Marshal.GetObjectForIUnknown(wrapped))
            using(var pool=Direct3D11CaptureFramePool.CreateFreeThreaded(graphics,DirectXPixelFormat.B8G8R8A8UIntNormalized,2,item.Size))
            using(var session=pool.CreateCaptureSession(item)){
                try{session.IsCursorCaptureEnabled=false;}catch(COMException){}
                try{session.IsBorderRequired=false;}catch(COMException){}catch(MissingMethodException){}
                session.StartCapture();
                var timer=Stopwatch.StartNew();
                Direct3D11CaptureFrame frame=null;
                do{
                    frame=pool.TryGetNextFrame();
                    if(frame==null)Thread.Sleep(15);
                }while(frame==null&&timer.ElapsedMilliseconds<950);
                if(frame==null)return null;
                using(frame){
                    var conversion=SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface);
                    while(conversion.Status==Windows.Foundation.AsyncStatus.Started&&timer.ElapsedMilliseconds<1600)Thread.Sleep(10);
                    if(conversion.Status!=Windows.Foundation.AsyncStatus.Completed)return null;
                    using(var bitmap=conversion.GetResults())return Soften(bitmap);
                }
            }
        }finally{
            foreach(var pointer in new[]{wrapped,dxgi,context,device,itemPointer,factory})if(pointer!=IntPtr.Zero)Marshal.Release(pointer);
            if(name!=IntPtr.Zero)WindowsDeleteString(name);
        }
    }

    static BitmapSource Soften(SoftwareBitmap bitmap){
        int width=bitmap.PixelWidth,height=bitmap.PixelHeight;
        int stride=checked(width*4),length=checked(stride*height);
        var buffer=new Windows.Storage.Streams.Buffer((uint)length){Length=(uint)length};
        bitmap.CopyToBuffer(buffer);
        var pixels=new byte[length];
        Marshal.Copy(((BufferBytes)(object)buffer).GetBytes(),pixels,0,length);
        var image=BitmapSource.Create(width,height,96,96,PixelFormats.Bgr32,null,pixels,stride);
        // The background is captured from the shell only and reduced to frosted-glass detail.
        double scale=Math.Min(1,96.0/Math.Max(width,height));
        var softened=new TransformedBitmap(image,new ScaleTransform(scale,scale));
        var output=new WriteableBitmap(softened);
        output.Freeze();
        return output;
    }
}
}
