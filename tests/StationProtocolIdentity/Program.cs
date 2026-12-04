using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using MechMindExportTool;

static byte[] IdentityReply(byte[] request, ushort category, ushort vendor, bool wrongContext)
{
    byte[] name = Encoding.ASCII.GetBytes("Test controller");
    int itemLength = 34 + name.Length;
    var response = new byte[30 + itemLength];
    response[0] = 0x63;
    Array.Copy(BitConverter.GetBytes((ushort)(response.Length - 24)), 0, response, 2, 2);
    Array.Copy(request, 12, response, 12, 8);
    if (wrongContext) response[12] ^= 1;
    response[24] = 1;
    response[26] = 0x0c;
    Array.Copy(BitConverter.GetBytes((ushort)itemLength), 0, response, 28, 2);
    response[30] = 1;
    Array.Copy(BitConverter.GetBytes(vendor), 0, response, 48, 2);
    Array.Copy(BitConverter.GetBytes(category), 0, response, 50, 2);
    response[54] = 35;
    response[58] = 0x2a;
    response[62] = (byte)name.Length;
    Array.Copy(name, 0, response, 63, name.Length);
    return response;
}

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 44818));
var responder = Task.Run(async () =>
{
    foreach (var fixture in new[] { (Category: (ushort)14, Vendor: (ushort)1, WrongContext: false),
                                    (Category: (ushort)12, Vendor: (ushort)1, WrongContext: false),
                                    (Category: (ushort)14, Vendor: (ushort)2, WrongContext: false),
                                    (Category: (ushort)14, Vendor: (ushort)1, WrongContext: true) })
    {
        var request = await server.ReceiveAsync();
        Check(request.Buffer.Length == 24 && request.Buffer[0] == 0x63, "Expected a read-only ListIdentity request.");
        byte[] response = IdentityReply(request.Buffer, fixture.Category, fixture.Vendor, fixture.WrongContext);
        await server.SendAsync(response, response.Length, request.RemoteEndPoint);
    }
});

uint loopback = NetworkAddress.Parse("127.0.0.1");
var plc = StationProtocolIdentity.ReadEthernetIp(loopback, loopback, 2000);
Check(plc?.Role == "plc" && plc.Brand == "Rockwell / Allen-Bradley" && plc.Serial == "0000002A",
    "The Rockwell PLC reply should report vendor, PLC category, and serial.");
var bridge = StationProtocolIdentity.ReadEthernetIp(loopback, loopback, 2000);
Check(bridge?.Role == "" && bridge.Brand == "Rockwell / Allen-Bradley",
    "A Rockwell communications device must not be reported as a verified PLC.");
var other = StationProtocolIdentity.ReadEthernetIp(loopback, loopback, 2000);
Check(other?.Role == "plc" && other.Brand == "厂商代码 2", "A different vendor must not be labeled Allen-Bradley.");
Check(StationProtocolIdentity.ReadEthernetIp(loopback, loopback, 2000) == null,
    "A reply from another identity request must be ignored.");
await responder;
Console.WriteLine("EtherNet/IP targeted identification: 4 scenarios passed.");
