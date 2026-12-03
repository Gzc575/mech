using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using MMind.Eye;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

// Bootstrap keeps the installed SDK outside the application package. Assembly
// resolution is configured before the SDK-dependent method is JIT compiled.
class EyeCapture {
 static string sdk;
 static int Main(string[] args){
  Console.OutputEncoding=new UTF8Encoding(false);
  try{
   sdk=args[0];string bin=Path.Combine(sdk,"API","dll");if(!Directory.Exists(bin))bin=sdk;
   Environment.SetEnvironmentVariable("PATH",bin+";"+Environment.GetEnvironmentVariable("PATH"));
   Directory.SetCurrentDirectory(bin);
   AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>{string p=Path.Combine(bin,"net48",new AssemblyName(e.Name).Name+".dll");return File.Exists(p)?Assembly.LoadFrom(p):null;};
   return (int)typeof(EyeCapture).GetMethod("Run",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{args});
  }catch(Exception ex){while(ex.InnerException!=null)ex=ex.InnerException;Write(new{type="error",message=ex.Message});return 1;}
 }
 static void Write(object value){Console.WriteLine(new JavaScriptSerializer().Serialize(value));}
 static void Check(MMind.Eye.ErrorStatus status){if(status.ErrorCode!=0)throw new Exception("相机错误 "+status.ErrorCode+"："+status.ErrorDescription);}
 [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
 static int Run(string[] args){
  if(args[1]=="discover"){
   var rows=Camera.DiscoverCameras().Select(c=>new{ip=c.IpAddress,serial=c.SerialNumber,model=c.Model,name=c.DeviceName}).ToArray();
   Write(new{type="cameras",cameras=rows});return 0;
  }
  var camera=new Camera();
  try{
   Check(camera.Connect(args[2],10000));Check(camera.SetPointCloudUnit(CoordinateUnit.Meter));var info=new CameraInfo();Check(camera.GetCameraInfo(ref info));
   Write(new{type="connected",serial=info.SerialNumber,ip=info.IpAddress});
   if(args[1]=="serve"){
    string line;while((line=Console.ReadLine())!=null){var request=new JavaScriptSerializer().Deserialize<System.Collections.Generic.Dictionary<string,object>>(line);string action=Convert.ToString(request["action"]);if(action=="exit")break;string id=Convert.ToString(request["request_id"]);try{if(action!="capture")throw new Exception("不支持的相机请求");Capture(camera,info,Convert.ToString(request["path"]),Convert.ToString(request["user_set"]),id);}catch(Exception ex){Write(new{type="error",request_id=id,message=ex.Message});}}
    return 0;
   }
   Capture(camera,info,args[3],args.Length>4?args[4]:"","");return 0;
  }finally{camera.Disconnect();}
 }
 static void Capture(Camera camera,CameraInfo info,string path,string userSet,string requestId){
  if(!String.IsNullOrWhiteSpace(userSet))Check(camera.UserSetManager().SelectUserSet(userSet));
   var frame=new Frame2DAnd3D();var begin=DateTime.UtcNow.ToString("o");
   Check(camera.Capture2DAnd3D(ref frame));var end=DateTime.UtcNow.ToString("o");
   Check(frame.Frame3D().SaveUntexturedPointCloud(FileFormat.PLY,path));
   string photo=Path.Combine(Path.GetDirectoryName(path),"photo.png");
   var image=frame.Frame2D().GetColorImage();
   int width=checked((int)image.Width()),height=checked((int)image.Height());
   using(var bitmap=new Bitmap(width,height,PixelFormat.Format24bppRgb)){
    var bits=bitmap.LockBits(new Rectangle(0,0,width,height),ImageLockMode.WriteOnly,PixelFormat.Format24bppRgb);
    try{byte[] row=new byte[width*3];for(int y=0;y<height;y++){Marshal.Copy(IntPtr.Add(image.Data(),y*row.Length),row,0,row.Length);Marshal.Copy(row,0,IntPtr.Add(bits.Scan0,y*bits.Stride),row.Length);}}finally{bitmap.UnlockBits(bits);}
    bitmap.Save(photo,ImageFormat.Png);
   }
   Write(new{type="captured",path=path,photo_path=photo,photo_width=width,photo_height=height,capture_started_utc=begin,capture_finished_utc=end,serial=info.SerialNumber,model=info.Model,ip=info.IpAddress,cloud_scale=1.0,user_set=userSet,request_id=requestId});return;

 }
}
