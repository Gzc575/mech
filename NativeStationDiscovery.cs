using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace MechMindExportTool {
public partial class Tool {
    sealed partial class StationSetupWorkspace {
        readonly ObservableCollection<Dictionary<string,object>> discovered=new ObservableCollection<Dictionary<string,object>>();
        readonly Stack<DraftEdit> undo=new Stack<DraftEdit>(),redo=new Stack<DraftEdit>();

        sealed class DraftEdit {
            public Dictionary<string,object>[] Devices,Mappings;
            public string Plc,Robot,Protocol;
        }

        DraftEdit Snapshot(){return new DraftEdit{Devices=devices.ToArray(),Mappings=mappings.ToArray(),
            Plc=plc.Text,Robot=robot.Text,Protocol=protocol.Text};}
        void ChangeDraft(Action edit){
            undo.Push(Snapshot());
            redo.Clear();
            edit();
            SaveDraft();
        }
        void UndoDraft(){RestoreDraft(undo,redo,"已撤回上一次草稿修改。");}
        void RedoDraft(){RestoreDraft(redo,undo,"已恢复草稿修改。");}
        void RestoreDraft(Stack<DraftEdit> from,Stack<DraftEdit> to,string message){
            if(from.Count==0){status.Text="没有可撤回或恢复的草稿修改。";return;}
            var next=from.Peek();
            if(polling&&(next.Plc!=plc.Text||next.Protocol!=protocol.Text)){
                status.Text="请先停止 PLC 观察，再撤回或恢复地址。";return;
            }
            to.Push(Snapshot());
            var snapshot=from.Pop();
            devices.Clear();mappings.Clear();
            foreach(var item in snapshot.Devices)devices.Add(item);
            foreach(var item in snapshot.Mappings)mappings.Add(item);
            plc.Text=snapshot.Plc;robot.Text=snapshot.Robot;protocol.Text=snapshot.Protocol;
            SaveDraft();
            mappingStatus.Text=message;
        }
        static string KindLabel(string role){
            switch(role){
                case "plc":return "PLC";
                case "robot":return "机器人";
                case "conflict":return "类型冲突";
                default:return "待确认";
            }
        }
        sealed class Candidate {
            public string Ip,Role,Protocol,Evidence;
        }
        static readonly Regex PlcIdentity=new Regex(@"\b(?:PLC|S7[- ]?(?:1200|1500|300|400)|CONTROLLOGIX|COMPACTLOGIX|MICROLOGIX|MODICON|MELSEC|NJ[0-9]{3}|NX[0-9]{3})\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        static readonly Regex RobotIdentity=new Regex(@"\b(?:ROBOT(?:ICS)?|YRC1000(?:MICRO)?|DX200|OMNICORE|IRC5|POLYSCOPE|RCS2|MOTOMAN)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

        static Candidate Classify(string ip,string configuredRole,string configuredProtocol,string identity){
            bool isPlc=PlcIdentity.IsMatch(identity),isRobot=RobotIdentity.IsMatch(identity);
            string detected=isPlc==isRobot?"":isPlc?"plc":"robot";
            string role=isPlc&&isRobot||configuredRole=="conflict"||
                detected.Length>0&&configuredRole.Length>0&&detected!=configuredRole
                ?"conflict":configuredRole.Length>0?configuredRole:detected;
            return new Candidate{Ip=ip,Role=role,Protocol=configuredProtocol.Length>0?configuredProtocol:identity.Length>0?"Modbus TCP":"",
                Evidence=identity.Length>0?identity:configuredRole.Length>0?"工作站已配置地址":"仅 Ping 响应"};
        }
        string SavedRobotHost(){
            var profile=tool.stationRobotProfile;
            var host=Json.Str(profile,"host").Trim();
            Uri url;
            return host.Length>0?host:Uri.TryCreate(Json.Str(profile,"url"),UriKind.Absolute,out url)?url.Host:"";
        }
        async Task Scan(){
            tool.RequireApplicationAccess();
            var adapter=Adapter();uint local=NetworkAddress.Parse(adapter.ip);
            var range=NetworkAddress.Range(local,adapter.prefix);
            var registered=devices.Select(row=>new Candidate{Ip=Json.Str(row,"ip"),Role=Json.Str(row,"role"),Protocol=Json.Str(row,"protocol")}).ToList();
            string enteredPlc=plc.Text.Trim(),enteredRobot=robot.Text.Trim(),robotHost=SavedRobotHost(),enteredProtocol=protocol.Text.Trim();
            registered.Add(new Candidate{Ip=enteredPlc,Role="plc",Protocol=enteredProtocol});
            registered.Add(new Candidate{Ip=enteredRobot,Role="robot",Protocol=""});
            registered.Add(new Candidate{Ip=robotHost,Role="robot",Protocol=Json.Str(tool.stationRobotProfile,"adapter")});
            int tcpPort=Number(port,1,65535,"端口"),slave=Number(unit,0,255,"单元号");
            discovered.Clear();
            status.Text="正在检查 "+NetworkAddress.Format(range[0])+" ～ "+NetworkAddress.Format(range[1]);
            var found=await Task.Run(()=>Enumerable.Range(0,(int)(range[1]-range[0]+1)).AsParallel().WithDegreeOfParallelism(24)
                .Select(i=>range[0]+(uint)i).Where(ip=>ip!=local&&NetworkAddress.Echo(local,ip).HasValue).OrderBy(ip=>ip).ToArray());
            if(closed)return;
            status.Text="正在核对 "+found.Length+" 个可达地址的设备类型…";
            var candidates=await Task.Run(()=>found.AsParallel().WithDegreeOfParallelism(12).Select(address=>{
                string ip=NetworkAddress.Format(address);
                var known=registered.Where(x=>x.Ip==ip).ToArray();
                string role=known.Select(x=>x.Role).Distinct().Count()>1?"conflict":known.Select(x=>x.Role).FirstOrDefault()??"";
                string connection=known.Select(x=>x.Protocol).FirstOrDefault(x=>x.Length>0)??"";
                string identity="";
                // Read standard identity only. Ethernet/IP and configured controllers retain their own adapters.
                if(connection.Length==0||String.Equals(connection,"Modbus TCP",StringComparison.OrdinalIgnoreCase)){
                    try{
                        identity=String.Join(" / ",StationSetupNetwork.ReadModbusIdentity(local,address,ip==enteredPlc?tcpPort:502,ip==enteredPlc?slave:1).Values);
                    }catch(IOException){}
                     catch(System.Net.Sockets.SocketException){}
                     catch(TimeoutException){}
                     catch(AggregateException){}
                     catch(InvalidOperationException){}
                }
                return Classify(ip,role,connection,identity);
            }).OrderBy(x=>NetworkAddress.Parse(x.Ip)).ToArray());
            if(closed)return;
            if(!ReferenceEquals(adapter,Adapter()))throw new InvalidOperationException("检查期间网卡已切换，请重新检查。");
            if(plc.Text.Trim()!=enteredPlc||robot.Text.Trim()!=enteredRobot||protocol.Text.Trim()!=enteredProtocol||SavedRobotHost()!=robotHost)
                throw new InvalidOperationException("检查期间设备配置已修改，请重新检查。");
            reachable.ItemsSource=candidates.Select(x=>x.Ip).ToArray();reachable.SelectedIndex=candidates.Length==0?-1:0;
            foreach(var item in candidates) discovered.Add(new Dictionary<string,object>{
                {"role",item.Role},{"kind",KindLabel(item.Role)},{"ip",item.Ip},{"protocol",item.Protocol},{"evidence",item.Evidence},
                {"state",item.Role=="conflict"?"请核对来源":item.Role.Length==0?"待确认":"待连接"}
            });
            var plcTask=AutoConnectRole("plc",enteredPlc,ConnectDiscoveredPlc);
            var robotTask=AutoConnectRole("robot",enteredRobot.Length>0?enteredRobot:robotHost,ConnectDiscoveredRobot);
            await Task.WhenAll(plcTask,robotTask);
            if(!closed){
                var missing=new[]{enteredPlc,enteredRobot.Length>0?enteredRobot:robotHost}.Distinct()
                    .Where(ip=>ip.Length>0&&!candidates.Any(row=>row.Ip==ip)).ToArray();
                status.Text="检查完成 · "+candidates.Length+" 个可达地址。"+
                    (missing.Length==0?"":"未响应 Ping 的已配置地址 · "+String.Join("、",missing));
            }
        }
        async Task AutoConnectRole(string role,string preferred,Func<Dictionary<string,object>,Task<string>> connect){
            var rows=discovered.Where(x=>Json.Str(x,"role")==role).ToArray();
            var selected=preferred.Length==0?(rows.Length==1?rows[0]:null):rows.FirstOrDefault(x=>Json.Str(x,"ip")==preferred);
            foreach(var row in rows.Where(x=>!ReferenceEquals(x,selected)))SetDiscoveryState(row,"待选择设备");
            if(selected==null)return;
            SetDiscoveryState(selected,"正在连接…");
            try{
                string result=await connect(selected);
                if(!closed)SetDiscoveryState(selected,result);
            }catch(Exception error){if(!closed)SetDiscoveryState(selected,error.GetBaseException().Message);}
        }
        void SetDiscoveryState(Dictionary<string,object> row,string state){
            row["state"]=state;
            int index=discovered.IndexOf(row);
            if(index>=0)discovered[index]=row;
        }
        async Task<string> ConnectDiscoveredPlc(Dictionary<string,object> row){
            string ip=Json.Str(row,"ip"),connection=Json.Str(row,"protocol");
            if(polling)return readIdentity.StartsWith(ip+":",StringComparison.Ordinal)?"已连接 · 实时信号":"保留当前 PLC 观察";
            if(connection=="Modbus TCP"){
                if(plc.Text.Trim()!=ip){port.Text="502";unit.Text="1";}
                plc.Text=ip;protocol.Text=connection;StartReading();
                await tool.StationWait(()=>closed||!polling||readIdentity.Length>0,15);
                return polling&&readIdentity.Length>0?"已连接 · 实时信号":sampleStatus.Text;
            }
            if(!connection.Contains("AB")&&!connection.Equals("EtherNet/IP",StringComparison.OrdinalIgnoreCase))
                return "待配置支持的 PLC 连接";
            if(tool.directConnected||tool.directBusy)
                return tool.directDevice.SelectedIndex==0&&tool.directHost.Text.Trim()==ip?"已连接 · IO 直连":"保留当前 IO 直连";
            if(tool.connected||tool.connectionIoPending)return "保留当前 IO 总表连接";
            string config=tool.directConfig.Text;
            if(!File.Exists(config))return "待选择 AB PLC 配置";
            var ab=Json.Value(Json.Read(File.ReadAllText(config)),"ab") as Dictionary<string,object>;
            if(Json.Str(ab,"ip")!=ip)return "AB 配置地址待核对";
            tool.directDevice.SelectedIndex=0;tool.directHost.Text=ip;tool.ConnectDirectIo();
            await tool.StationWait(()=>closed||!tool.directBusy,15);
            return tool.directConnected&&tool.directHealthy?"已连接 · AB PLC 直连":tool.directStatus.Text;
        }
        async Task<string> ConnectDiscoveredRobot(Dictionary<string,object> row){
            string ip=Json.Str(row,"ip");
            if(tool.controlConnected||tool.controlBusy)return "保留当前控制器连接";
            string protocolId=Json.Str(tool.stationRobotProfile,"adapter");
            if(SavedRobotHost()!=ip||!RobotControlProtocols.Any(x=>x[0]==protocolId))
                return "待配置控制柜协议";
            bool created=tool.controlWindow==null;
            tool.ShowRobotControl();
            tool.StationControlProfile();
            if(created)tool.controlWindow.Hide();
            tool.ControlConnect();
            await tool.StationWait(()=>closed||tool.controlConnected||!tool.controlBusy,15);
            return tool.controlConnected?"已连接 · 控制锁定":tool.controlMessage.Text;
        }
    }
}
}
