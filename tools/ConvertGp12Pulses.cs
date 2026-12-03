using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using YMConnect;

internal static class ConvertGp12Pulses {
 static void Check(StatusInfo result) {
  if(!result.IsOk())throw new InvalidOperationException(result.Message+" ("+result.StatusCode+")");
 }

 static void RequireStoppedHses(IPAddress address) {
  var request=new byte[32];
  System.Text.Encoding.ASCII.GetBytes("YERC").CopyTo(request,0);
  request[4]=32;request[8]=3;request[9]=1;request[11]=1;
  System.Text.Encoding.ASCII.GetBytes("99999999").CopyTo(request,16);
  request[24]=0x72;request[26]=1;request[29]=1;
  using(var socket=new UdpClient(AddressFamily.InterNetwork)){
   socket.Client.ReceiveTimeout=800;
   socket.Connect(address,10040);socket.Send(request,request.Length);
   var source=new IPEndPoint(IPAddress.Any,0);
   var reply=socket.Receive(ref source);
   if(reply.Length!=40||System.Text.Encoding.ASCII.GetString(reply,0,4)!="YERC"||reply[4]!=32||reply[6]!=8||
      reply[9]!=1||reply[10]!=1||reply[11]!=1||reply[24]!=0x81||reply[25]!=0)
    throw new InvalidOperationException("No valid HSES status from the controller.");
   if((BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(32,4))&8)!=0||
      (BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(36,4))&0x30)!=0)
    throw new InvalidOperationException("Controller is not normally stopped.");
  }
 }

 static int Main(string[] args) {
  MotomanController controller=null;
  try {
   if(args.Length!=8||!IPAddress.TryParse(args[0],out var address)||address.AddressFamily!=AddressFamily.InterNetwork||
      !UInt32.TryParse(args[1],NumberStyles.None,CultureInfo.InvariantCulture,out var tool))
    throw new ArgumentException("Expected IPv4, tool number and six angles in degrees.");
   var angles=args.Skip(2).Select(value=>Double.Parse(value,CultureInfo.InvariantCulture)).ToArray();
   if(angles.Any(value=>!Double.IsFinite(value)))throw new ArgumentException("Invalid joint angle.");
   RequireStoppedHses(address);
   controller=MotomanController.OpenConnection(address.ToString(),out var status,500,2,false);
   Check(status);
   Check(controller.Status.ReadSystemInformation(SystemInfoId.R1,out var info));
   var model=Regex.Replace(info.ModelName.ToUpperInvariant(),"[^A-Z0-9]","");
   if(!Regex.IsMatch(model,@"\A(?:GP12|(?:YR1)?06VXH12A0[01])\z"))
    throw new InvalidOperationException("Controller R1 model does not match GP12: "+info.ModelName);
   Check(controller.Status.ReadState(out var state));
   if(state.IsRunning||state.IsAlarming||state.IsErroring)throw new InvalidOperationException("Controller is not normally stopped.");
   var input=new PositionData(CoordinateType.Angle,new Figure(),tool,0,angles.Concat(new[]{0d,0d}).ToArray());
   Check(controller.Kinematics.ConvertPosition(ControlGroupId.R1,input,KinematicConversions.JointAngleToPulse,out var pulses));
   if(pulses.CoordinateType!=CoordinateType.Pulse||pulses.AxisData.Length<8||
      pulses.AxisData.Any(value=>!Double.IsFinite(value)||value!=Math.Truncate(value)||value<Int32.MinValue||value>Int32.MaxValue)||
      pulses.AxisData.Skip(6).Any(value=>value!=0))
    throw new InvalidOperationException("Controller did not produce six valid pulse axes.");
   Check(controller.Kinematics.ConvertPosition(ControlGroupId.R1,pulses,KinematicConversions.PulseToJointAngle,out var verification));
   if(verification.CoordinateType!=CoordinateType.Angle||verification.AxisData.Length<6||
      angles.Where((value,i)=>!Double.IsFinite(verification.AxisData[i])||Math.Abs(value-verification.AxisData[i])>.05).Any())
    throw new InvalidOperationException("Pulse-to-angle round trip did not match the target.");
   Console.WriteLine("["+String.Join(",",pulses.AxisData.Take(6).Select(value=>value.ToString("0",CultureInfo.InvariantCulture)))+"]");
   return 0;
  }catch(Exception error){Console.Error.WriteLine(error.GetBaseException().Message);return 1;}
  finally{if(controller!=null)controller.CloseConnection();}
 }
}
