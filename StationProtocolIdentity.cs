using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;

namespace MechMindExportTool {
internal static class StationProtocolIdentity {
    internal sealed class Identity {
        internal string Ip,Role,Protocol,Brand,Model,Serial,Version,Controller;
        internal int Port;
    }

    static IPAddress Address(uint value){return IPAddress.Parse(NetworkAddress.Format(value));}
    static string Text(byte[] bytes,int index,int length){return Encoding.ASCII.GetString(bytes,index,length).Trim('\0',' ','"');}

    internal static Identity ReadYaskawa(uint local,uint address,int port,int timeout){
        using(var client=new UdpClient(new IPEndPoint(Address(local),0))){
            client.Connect(Address(address),port);
            client.Client.ReceiveTimeout=timeout;
            // HSES robot group R1, read all system information fields.
            byte[] request={89,69,82,67,32,0,0,0,3,1,0,1,0,0,0,0,57,57,57,57,57,57,57,57,0x89,0,11,0,0,1,0,0};
            client.Send(request,request.Length);
            var source=new IPEndPoint(IPAddress.Any,0);
            return ParseYaskawa(client.Receive(ref source),NetworkAddress.Format(address),port);
        }
    }
    internal static Identity ParseYaskawa(byte[] data,string ip,int port){
        if(data.Length!=80||Text(data,0,4)!="YERC"||BitConverter.ToUInt16(data,4)!=32||
            BitConverter.ToUInt16(data,6)!=48||data[9]!=1||data[10]!=1||data[11]!=1||data[24]!=0x81||data[25]!=0)return null;
        string model=Text(data,56,16),version=Text(data,32,24);
        if(model.Length==0||version.Length==0)return null;
        return new Identity{Ip=ip,Role="robot",Protocol="yaskawa_hses",Brand="YASKAWA",Model=model,Version=version,Port=port};
    }

    internal static Identity[] DiscoverEthernetIp(uint local,int prefix){
        byte[] context;
        var request=EthernetIpIdentityRequest(out context);
        byte[] responseContext=context;
        return Broadcast(local,prefix,44818,0,request,(bytes,ip)=>ParseEthernetIp(bytes,ip,responseContext));
    }
    internal static Identity ReadEthernetIp(uint local,uint target,int timeout){
        byte[] context;
        var request=EthernetIpIdentityRequest(out context);
        using(var socket=new UdpClient(new IPEndPoint(Address(local),0))){
            socket.Connect(Address(target),44818);
            socket.Client.ReceiveTimeout=timeout;
            socket.Send(request,request.Length);
            var sender=new IPEndPoint(IPAddress.Any,0);
            return ParseEthernetIp(socket.Receive(ref sender),NetworkAddress.Format(target),context);
        }
    }
    static byte[] EthernetIpIdentityRequest(out byte[] context){
        var request=new byte[24];request[0]=0x63;
        context=Guid.NewGuid().ToByteArray().Take(8).ToArray();
        Array.Copy(context,0,request,12,8);
        return request;
    }
    internal static Identity ParseEthernetIp(byte[] data,string ip,byte[] context){
        if(data.Length<26||BitConverter.ToUInt16(data,0)!=0x63||BitConverter.ToUInt16(data,2)!=data.Length-24||
            BitConverter.ToUInt32(data,8)!=0||!data.Skip(12).Take(8).SequenceEqual(context))return null;
        int count=BitConverter.ToUInt16(data,24),offset=26;
        for(int i=0;i<count&&offset+4<=data.Length;i++){
            int type=BitConverter.ToUInt16(data,offset),length=BitConverter.ToUInt16(data,offset+2);
            offset+=4;
            if(length>data.Length-offset)return null;
            if(type==0x0c&&length>=34){
                int productLength=data[offset+32];
                if(productLength==0||length<34+productLength)return null;
                int vendor=BitConverter.ToUInt16(data,offset+18),category=BitConverter.ToUInt16(data,offset+20);
                string name=Text(data,offset+33,productLength);
                return new Identity{Ip=ip,Role=category==14?"plc":"",Protocol="EtherNet/IP",
                    Brand=vendor==1?"Rockwell / Allen-Bradley":"厂商代码 "+vendor,Model=name,
                    Serial=BitConverter.ToUInt32(data,offset+28).ToString("X8"),
                    Version=data[offset+24]+"."+data[offset+25]};
            }
            offset+=length;
        }
        return null;
    }

    internal static Identity[] DiscoverKuka(uint local,int prefix){
        return Broadcast(local,prefix,6999,7000,Encoding.ASCII.GetBytes("WHEREAREYOU?"),ParseKuka);
    }
    internal static Identity ParseKuka(byte[] bytes,string ip){
        var fields=Encoding.ASCII.GetString(bytes).TrimEnd('\0').Split('|');
        if(fields.Length!=3||fields[0]!="KUKA"||String.IsNullOrWhiteSpace(fields[1])||String.IsNullOrWhiteSpace(fields[2]))return null;
        return new Identity{Ip=ip,Role="robot",Protocol="KUKAVARPROXY",Brand="KUKA",Model=fields[1].Trim('"'),Serial=fields[2]};
    }

    internal static Identity[] DiscoverAbb(uint local,int prefix){
        try{
            var sdk=FindAbbSdk();
            if(sdk==null)return new Identity[0];
            var type=sdk.GetType("ABB.Robotics.Controllers.Discovery.NetworkScanner",true);
            var scanner=Activator.CreateInstance(type);
            type.GetMethod("Scan",Type.EmptyTypes).Invoke(scanner,null);
            var controllers=(System.Collections.IEnumerable)type.GetProperty("Controllers").GetValue(scanner,null);
            var devices=new List<Identity>();
            foreach(object controller in controllers){
                if(!String.Equals(AbbField(controller,"IsVirtual"),"False",StringComparison.OrdinalIgnoreCase))continue;
                string ip=AbbField(controller,"IPAddress");
                uint address;
                try{address=NetworkAddress.Parse(ip);}catch(FormatException){continue;}
                if(!NetworkAddress.InSubnet(local,address,prefix)||address==local)continue;
                devices.Add(new Identity{Ip=ip,Role="robot",Protocol="abb_rws",Brand="ABB",
                    Controller=AbbField(controller,"ControllerName"),Version=AbbField(controller,"Version")});
            }
            return devices.ToArray();
        }catch(ReflectionTypeLoadException){}
         catch(TypeLoadException){}
         catch(MissingMemberException){}
         catch(TargetInvocationException){}
         catch(IOException){}
         catch(UnauthorizedAccessException){}
         catch(BadImageFormatException){}
        return new Identity[0];
    }
    static string AbbField(object controller,string name){
        var property=controller.GetType().GetProperty(name);
        return property==null?"":Convert.ToString(property.GetValue(controller,null));
    }
    static Assembly FindAbbSdk(){
        const string assemblyName="ABB.Robotics.Controllers.PC";
        try{return Assembly.Load(assemblyName);}catch(FileNotFoundException){}
        string explicitPath=Environment.GetEnvironmentVariable("GZC_ABB_PCSDK_DLL");
        if(!String.IsNullOrWhiteSpace(explicitPath)&&Path.IsPathRooted(explicitPath)&&File.Exists(explicitPath))
            return Assembly.LoadFrom(explicitPath);
        foreach(var folder in new[]{Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.ProgramFiles}){
            string root=Path.Combine(Environment.GetFolderPath(folder),"ABB","SDK");
            if(!Directory.Exists(root))continue;
            foreach(var version in Directory.GetDirectories(root,"PCSDK*").OrderByDescending(x=>x,StringComparer.OrdinalIgnoreCase)){
                foreach(var subfolder in new[]{"net48","net472",""}){
                    string path=Path.Combine(version,subfolder,assemblyName+".dll");
                    if(File.Exists(path))return Assembly.LoadFrom(path);
                }
            }
        }
        return null;
    }
    static Identity[] Broadcast(uint local,int prefix,int sendPort,int listenPort,byte[] request,Func<byte[],string,Identity> parse){
        var devices=new Dictionary<string,Identity>();
        try{
            using(var socket=new UdpClient(new IPEndPoint(Address(local),listenPort))){
                socket.EnableBroadcast=true;
                uint broadcast=NetworkAddress.Subnet(local,prefix)|(UInt32.MaxValue>>prefix);
                socket.Send(request,request.Length,new IPEndPoint(Address(broadcast),sendPort));
                var watch=Stopwatch.StartNew();
                while(watch.ElapsedMilliseconds<700){
                    socket.Client.ReceiveTimeout=Math.Max(1,700-(int)watch.ElapsedMilliseconds);
                    var sender=new IPEndPoint(IPAddress.Any,0);
                    var bytes=socket.Receive(ref sender);
                    uint remote=NetworkAddress.Parse(sender.Address.ToString());
                    if(remote==local||!NetworkAddress.InSubnet(local,remote,prefix))continue;
                    var result=parse(bytes,sender.Address.ToString());
                    if(result!=null)devices[result.Ip]=result;
                }
            }
        }catch(SocketException){}
        return devices.Values.ToArray();
    }
}
}
