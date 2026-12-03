using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal sealed class StationSetup : Window
{
    private const string Page = "https://gzc-station.local/index.html";
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 256 * 1024 };
    private static readonly string AppRoot = AppDomain.CurrentDomain.BaseDirectory;
    private static readonly string Settings = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MECH-GZC-StationSetup");
    private bool busy;
    private WebView2 view;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);

    private sealed class Appearance
    {
        public bool dark { get; set; }
        public string material { get; set; }
        public double transparency { get; set; }
    }

    private static Appearance ReadAppearance(string file)
    {
        var theme = new Appearance { dark = true, material = "glass", transparency = .55 };
        try
        {
            if (!File.Exists(file)) return theme;
            var values = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(file));
            if (values == null) return theme;
            object value;
            if (values.TryGetValue("dark", out value) && value is bool) theme.dark = (bool)value;
            if (values.TryGetValue("page_material", out value) && value is string)
                theme.material = (string)value == "glass" ? "glass" : "plain";
            double transparency;
            if (values.TryGetValue("glass_transparency", out value) && Double.TryParse(
                Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
                out transparency) && !Double.IsNaN(transparency))
                theme.transparency = Math.Max(0, Math.Min(1, transparency));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        return theme;
    }

    private static readonly string GzcAppearanceFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MECH-GZC-Scene-Preview", "appearance.json");

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--self-test"))
        {
            try
            {
                Check(NetworkAddress.Parse("192.168.1.3") == 0xc0a80103, "IPv4 conversion");
                Check(NetworkAddress.Subnet(0xc0a80103, 24) == 0xc0a80100, "Subnet");
                Check(NetworkAddress.Range(0xc0a80103, 16).SequenceEqual(new[] { 0xc0a80101u, 0xc0a801feu }), "Scan range");
                Check(NetworkAddress.Echo(0x7f000001, 0x7f000001).HasValue, "Local ICMP");
                ModbusSelfTest();
                AppearanceSelfTest();
                Console.WriteLine("STATION_SETUP_SELF_TEST_PASS");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }
        return new Application().Run(new StationSetup());
    }

    private static void Check(bool expected, string feature)
    {
        if (!expected) throw new InvalidOperationException(feature + " test failed.");
    }

    private static void AppearanceSelfTest()
    {
        string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        Check(ReadAppearance(file).dark && ReadAppearance(file).material == "glass", "Missing GZC theme");
        try
        {
            File.WriteAllText(file, "{\"dark\":false,\"page_material\":\"plain\",\"glass_transparency\":0.42}");
            var theme = ReadAppearance(file);
            Check(!theme.dark && theme.material == "plain" && theme.transparency == .42, "Saved GZC theme");
            File.WriteAllText(file, "{broken");
            Check(ReadAppearance(file).dark, "Invalid GZC theme");
        }
        finally { File.Delete(file); }
    }

    private StationSetup()
    {
        Title = "MECH-GZC · 工站初始化";
        Width = 1250;
        Height = 850;
        MinWidth = 730;
        MinHeight = 470;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SourceInitialized += (sender, args) =>
        {
            bool dark = ReadAppearance(GzcAppearanceFile).dark;
            int caption = dark ? 0x00231B13 : 0x00FAF5F2;
            int ink = dark ? 0x00EDE6DC : 0x00473824;
            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            DwmSetWindowAttribute(handle, 35, ref caption, 4);
            DwmSetWindowAttribute(handle, 36, ref ink, 4);
        };
        var icon = Path.Combine(AppRoot, "app-icon.ico");
        if (File.Exists(icon)) Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri(icon));
        Loaded += async (sender, args) =>
        {
            try
            {
                Directory.CreateDirectory(Settings);
                view = new WebView2();
                Content = view;
                var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Settings, "WebView2"));
                await view.EnsureCoreWebView2Async(environment);
                var core = view.CoreWebView2;
                core.SetVirtualHostNameToFolderMapping("gzc-station.local", Path.Combine(AppRoot, "ui"), CoreWebView2HostResourceAccessKind.Deny);
                core.NavigationStarting += (s, e) => { if (e.Uri != Page) e.Cancel = true; };
                core.NewWindowRequested += (s, e) => { e.Handled = true; };
                core.Settings.AreHostObjectsAllowed = false;
                core.WebMessageReceived += Receive;
                core.Navigate(Page);
            }
            catch (Exception error)
            {
                Content = new System.Windows.Controls.TextBlock
                {
                    Margin = new Thickness(30),
                    TextWrapping = TextWrapping.Wrap,
                    Text = "无法打开工站初始化。请确认已安装 WebView2 Runtime。\n" + error.GetBaseException().Message
                };
            }
        };
        Closed += (sender, args) => { if (view != null) view.Dispose(); };
    }

    private async void Receive(object sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (args.Source != Page) return;
        var core = (CoreWebView2)sender;
        string request = "";
        try
        {
            var data = Json.Deserialize<Dictionary<string, object>>(args.WebMessageAsJson);
            request = Value(data, "request");
            string action = Value(data, "action");
            if (busy) throw new InvalidOperationException("上一项操作尚未结束。");
            busy = true;
            object result;
            try
            {
                result = await Task.Run(() => Run(action, data));
            }
            finally { busy = false; }
            if (IsVisible) core.PostWebMessageAsJson(Json.Serialize(new { request, result }));
        }
        catch (Exception error)
        {
            if (IsVisible) core.PostWebMessageAsJson(Json.Serialize(new { request, error = error.GetBaseException().Message }));
        }
    }

    private static string Value(Dictionary<string, object> data, string key)
    {
        object value;
        return data.TryGetValue(key, out value) ? Convert.ToString(value).Trim() : "";
    }

    private static int Number(Dictionary<string, object> data, string key, int minimum, int maximum)
    {
        int value;
        if (!Int32.TryParse(Value(data, key), out value) || value < minimum || value > maximum)
            throw new InvalidOperationException(key + " 须在 " + minimum + " 到 " + maximum + " 之间。");
        return value;
    }

    private static object Run(string action, Dictionary<string, object> data)
    {
        string file = Path.Combine(Settings, "station-draft.json");
        if (action == "adapters") return GetAdapters();
        if (action == "appearance") return ReadAppearance(GzcAppearanceFile);
        if (action == "load") return File.Exists(file) ? Json.DeserializeObject(File.ReadAllText(file, Encoding.UTF8)) : null;
        if (action == "save")
        {
            object draft;
            if (!data.TryGetValue("draft", out draft) || !(draft is Dictionary<string, object>))
                throw new InvalidOperationException("缺少工站草稿。");
            string text = Json.Serialize(draft);
            string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, text, new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(temporary, file, null); else File.Move(temporary, file);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            return new { file };
        }
        var adapter = GetAdapters().SingleOrDefault(item => item.id == Value(data, "adapter"));
        if (adapter == null) throw new InvalidOperationException("请选择仍处于连接状态的 IPv4 网卡。");
        uint local = NetworkAddress.Parse(adapter.ip);
        if (action == "ping")
        {
            var range = NetworkAddress.Range(local, adapter.prefix);
            var addresses = Enumerable.Range(0, (int)(range[1] - range[0] + 1))
                .Select(index => range[0] + (uint)index).Where(ip => ip != local).ToArray();
            var found = new int?[addresses.Length];
            Parallel.For(0, addresses.Length, new ParallelOptions { MaxDegreeOfParallelism = 24 },
                i => { found[i] = NetworkAddress.Echo(local, addresses[i]); });
            return new
            {
                start = NetworkAddress.Format(range[0]),
                end = NetworkAddress.Format(range[1]),
                total = addresses.Length,
                devices = addresses.Select((ip, i) => new { ip = NetworkAddress.Format(ip), ms = found[i] })
                    .Where(row => row.ms.HasValue).ToArray()
            };
        }
        uint target = NetworkAddress.Parse(Value(data, "target"));
        if (target == local) throw new InvalidOperationException("设备地址与本机网卡地址相同。");
        if (!NetworkAddress.InSubnet(local, target, adapter.prefix))
            throw new InvalidOperationException("目标不在所选网卡的直连网段，请核对地址和网卡。");
        if (action == "probe")
            return new { ip = NetworkAddress.Format(target), milliseconds = NetworkAddress.Echo(local, target) };
        int port = Number(data, "端口", 1, 65535);
        int unit = Number(data, "单元号", 0, 255);
        if (action == "identify") return ReadModbusIdentity(local, target, port, unit)
            .Select(item => new { id = item.Key, value = item.Value }).ToArray();
        if (action == "read")
        {
            int offset = Number(data, "起始地址", 0, 65535);
            int count = Number(data, "数量", 1, 128);
            if (offset + count > 65536) throw new InvalidOperationException("读取范围超过 Modbus 地址上限。");
            int function = Value(data, "area") == "coil" ? 1 : 2;
            var bytes = Modbus(local, target, port, unit, new[] { (byte)function, (byte)(offset >> 8), (byte)offset, (byte)(count >> 8), (byte)count });
            if (bytes.Length != 2 + (count + 7) / 8 || bytes[1] != bytes.Length - 2)
                throw new InvalidDataException("PLC 回包的位数据长度与请求不符。");
            return Enumerable.Range(0, count).Select(i => new { address = offset + i, value = (bytes[2 + i / 8] >> (i % 8)) & 1 }).ToArray();
        }
        throw new InvalidOperationException("不支持该操作。");
    }

    private sealed class Adapter
    {
        public string id { get; set; }
        public string name { get; set; }
        public string ip { get; set; }
        public int prefix { get; set; }
    }

    private static Adapter[] GetAdapters()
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

    private static Dictionary<int, string> ReadModbusIdentity(uint local, uint target, int port, int unit)
    {
        var bytes = Modbus(local, target, port, unit, new byte[] { 43, 14, 1, 0 });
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

    private static byte[] Modbus(uint local, uint host, int port, int unit, byte[] payload)
    {
        using (var client = new TcpClient(new IPEndPoint(IPAddress.Parse(NetworkAddress.Format(local)), 0)))
        {
            if (!client.ConnectAsync(IPAddress.Parse(NetworkAddress.Format(host)), port).Wait(2500))
                throw new TimeoutException("连接 PLC 超时。");
            using (var stream = client.GetStream())
            {
                stream.ReadTimeout = 2500;
                stream.WriteTimeout = 2500;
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

    private static void ModbusSelfTest()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var fixture = Task.Run(() =>
            {
                using (var client = listener.AcceptTcpClient())
                using (var stream = client.GetStream())
                {
                    var header = ReceiveBytes(stream, 7);
                    var request = ReceiveBytes(stream, header[5] - 1);
                    Check(request.SequenceEqual(new byte[] {43, 14, 1, 0}), "Read-only Modbus request");
                    var pdu = new byte[]{43,14,1,1,0,0,1,0,3,65,66,67};
                    header[5] = (byte)(pdu.Length + 1);
                    stream.Write(header, 0, header.Length);
                    stream.Write(pdu, 0, pdu.Length);
                }
            });
            var identity = ReadModbusIdentity(0x7f000001, 0x7f000001, port, 1);
            Check(identity[0] == "ABC", "Modbus identity");
            fixture.Wait();
        }
        finally { listener.Stop(); }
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
