using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace MechMindExportTool {
internal static class StationSetupNetwork
{
    internal static int[] ReadBits(uint local,uint target,int port,int unit,bool coil,int offset,int count)
    {
        var bytes=Modbus(local,target,port,unit,new[]{(byte)(coil?1:2),(byte)(offset>>8),(byte)offset,(byte)(count>>8),(byte)count});
        if(bytes.Length!=2+(count+7)/8||bytes[1]!=bytes.Length-2)
            throw new InvalidDataException("PLC 回包的位数据长度与请求不符。");
        return Enumerable.Range(0,count).Select(i=>(bytes[2+i/8]>>(i%8))&1).ToArray();
    }

    internal sealed class Adapter
    {
        public string id { get; set; }
        public string name { get; set; }
        public string ip { get; set; }
        public int prefix { get; set; }
    }

    internal static Adapter[] GetAdapters()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(nic => nic.OperationalStatus == OperationalStatus.Up &&
                nic.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                nic.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
            .SelectMany(nic => nic.GetIPProperties().UnicastAddresses
                .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork && address.IPv4Mask != null)
                .Select(address => new Adapter {
                    id = nic.Id + "|" + address.Address,
                    name = nic.Name, ip = address.Address.ToString(), prefix = NetworkAddress.Prefix(address.IPv4Mask.GetAddressBytes())
                }))
            .Where(item => item.prefix >= 1 && item.prefix <= 30).ToArray();
    }

    internal static Dictionary<int, string> ReadModbusIdentity(uint local, uint target, int port, int unit, int timeout=2500)
    {
        var bytes = Modbus(local, target, port, unit, new byte[] { 43, 14, 1, 0 },timeout);
        if (bytes.Length < 7 || bytes[1] != 14 || bytes[2] != 1)
            throw new InvalidDataException("PLC 未返回 Modbus 设备标识。");
        var objects = new Dictionary<int, string>();
        int cursor = 7;
        for (int i = 0; i < bytes[6]; i++)
        {
            if (cursor + 2 > bytes.Length || cursor + 2 + bytes[cursor + 1] > bytes.Length)
                throw new InvalidDataException("设备标识回包不完整。");
            int key = bytes[cursor++];
            int length = bytes[cursor++];
            objects[key] = Encoding.ASCII.GetString(bytes, cursor, length);
            cursor += length;
        }
        if (objects.Count == 0) throw new InvalidDataException("PLC 设备标识为空。");
        return objects;
    }

    internal static byte[] Modbus(uint local, uint host, int port, int unit, byte[] payload, int timeout=2500)
    {
        using (var client = new TcpClient(new IPEndPoint(IPAddress.Parse(NetworkAddress.Format(local)), 0)))
        {
            if (!client.ConnectAsync(IPAddress.Parse(NetworkAddress.Format(host)), port).Wait(timeout))
                throw new TimeoutException("连接 PLC 超时。");
            using (var stream = client.GetStream())
            {
                stream.ReadTimeout = timeout;
                stream.WriteTimeout = timeout;
                var header = new byte[] { 0, 1, 0, 0, 0, (byte)(payload.Length + 1), (byte)unit };
                stream.Write(header, 0, header.Length);
                stream.Write(payload, 0, payload.Length);
                var reply = ReceiveBytes(stream, 7);
                int length = reply[4] * 256 + reply[5] - 1;
                if (reply[0] != 0 || reply[1] != 1 || reply[2] != 0 || reply[3] != 0 || reply[6] != unit ||
                    length < 2 || length > 253) throw new InvalidDataException("Modbus 回包头与本次请求不符。");
                var pdu = ReceiveBytes(stream, length);
                if (pdu[0] == (payload[0] | 0x80)) throw new InvalidOperationException("PLC 返回 Modbus 异常码 " + pdu[1] + "。");
                if (pdu[0] != payload[0]) throw new InvalidDataException("PLC 返回了意外的功能码。");
                return pdu;
            }
        }
    }

    private static byte[] ReceiveBytes(Stream stream, int length)
    {
        var data = new byte[length];
        for (int offset = 0; offset < length;)
        {
            int read = stream.Read(data, offset, length - offset);
            if (read == 0) throw new EndOfStreamException("设备在回包完成前断开。");
            offset += read;
        }
        return data;
    }

}
internal static class NetworkAddress
{
    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern IntPtr IcmpCreateFile();
    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern bool IcmpCloseHandle(IntPtr handle);
    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint IcmpSendEcho2Ex(IntPtr handle, IntPtr evnt, IntPtr apcRoutine, IntPtr apcContext,
        uint source, uint target, byte[] data, ushort dataLength, IntPtr options, byte[] reply, uint replySize, uint timeout);

    internal static uint Parse(string text)
    {
        var parts = text.Split('.');
        uint number = 0;
        if (parts.Length != 4) throw new FormatException("请输入四段 IPv4 地址。");
        foreach (string part in parts)
        {
            byte octet;
            if (part.Length < 1 || part.Length > 3 || part.Any(c => c < '0' || c > '9') || !Byte.TryParse(part, out octet))
                throw new FormatException("IPv4 地址格式无效。");
            number = (number << 8) | octet;
        }
        return number;
    }
    internal static string Format(uint ip) { return String.Join(".", new[] { ip >> 24, (ip >> 16) & 255, (ip >> 8) & 255, ip & 255 }); }
    internal static uint Subnet(uint ip, int prefix) { return ip & (UInt32.MaxValue << (32 - prefix)); }
    internal static bool InSubnet(uint local, uint ip, int prefix)
    {
        uint network = Subnet(local, prefix);
        return Subnet(ip, prefix) == network && ip != network && ip != (network | (UInt32.MaxValue >> prefix));
    }
    internal static int Prefix(byte[] mask)
    {
        int count = 0;
        bool zero = false;
        foreach (byte octet in mask)
            for (int i = 7; i >= 0; i--)
                if ((octet & (1 << i)) == 0) zero = true;
                else if (zero) return 0;
                else count++;
        return count;
    }
    internal static uint[] Range(uint local, int prefix)
    {
        prefix = Math.Max(prefix, 24);
        uint network = Subnet(local, prefix);
        return new[]{ network + 1, (network | (UInt32.MaxValue >> prefix)) - 1 };
    }
    private static uint NetworkOrder(uint value)
    {
        return unchecked((uint)IPAddress.HostToNetworkOrder((int)value));
    }
    internal static int? Echo(uint source, uint target)
    {
        IntPtr handle = IcmpCreateFile();
        if (handle == new IntPtr(-1) || handle == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var reply = new byte[256];
            uint count = IcmpSendEcho2Ex(handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, NetworkOrder(source), NetworkOrder(target),
                new byte[8], 8, IntPtr.Zero, reply, (uint)reply.Length, 400);
            return count > 0 && BitConverter.ToUInt32(reply, 4) == 0 ? (int?)BitConverter.ToInt32(reply, 8) : null;
        }
        finally { IcmpCloseHandle(handle); }
    }
}

}
