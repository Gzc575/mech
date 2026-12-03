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
            public bool Responded,Configured,Ping,VerifiedRole;
            public string Brand="",Model="",Serial="",Controller="";
            public int Port;
        }
        static readonly Regex PlcIdentity=new Regex(@"\b(?:PLC|S7[- ]?(?:1200|1500|300|400)|CONTROLLOGIX|COMPACTLOGIX|MICROLOGIX|MODICON|MELSEC|NJ[0-9]{3}|NX[0-9]{3})\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        static readonly Regex RobotIdentity=new Regex(@"\b(?:ROBOT(?:ICS)?|YRC1000(?:MICRO)?|DX200|OMNICORE|IRC5|POLYSCOPE|RCS2|MOTOMAN)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

        static Candidate Classify(string ip,string configuredRole,string configuredProtocol,string identity){
            bool isPlc=PlcIdentity.IsMatch(identity),isRobot=RobotIdentity.IsMatch(identity);
            string detected=isPlc==isRobot?"":isPlc?"plc":"robot";
            string role=isPlc&&isRobot||configuredRole=="conflict"||
                detected.Length>0&&configuredRole.Length>0&&detected!=configuredRole
                ?"conflict":configuredRole.Length>0?configuredRole:detected;
            return new Candidate{Ip=ip,Role=role,Responded=identity.Length>0,Configured=configuredRole.Length>0,
                VerifiedRole=detected.Length>0&&role==detected,
                Protocol=configuredProtocol.Length>0?configuredProtocol:identity.Length>0?"Modbus TCP":"",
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
            var registered=devices.Select(row=>new Candidate{Ip=Json.Str(row,"ip"),Role=Json.Str(row,"role"),Protocol=Json.Str(row,"protocol"),
                Brand=Json.Str(row,"brand"),Model=Json.Str(row,"model"),Serial=Json.Str(row,"serial")}).ToList();
            string enteredPlc=plc.Text.Trim(),enteredRobot=robot.Text.Trim(),robotHost=SavedRobotHost(),enteredProtocol=protocol.Text.Trim();
            registered.Add(new Candidate{Ip=enteredPlc,Role="plc",Protocol=enteredProtocol});
            registered.Add(new Candidate{Ip=enteredRobot,Role="robot",Protocol=""});
            registered.Add(new Candidate{Ip=robotHost,Role="robot",Protocol=Json.Str(tool.stationRobotProfile,"adapter")});
            int tcpPort=Number(port,1,65535,"端口"),slave=Number(unit,0,255,"单元号");
            discovered.Clear();
            var addresses=Enumerable.Range(0,(int)(range[1]-range[0]+1)).Select(i=>range[0]+(uint)i)
                .Concat(registered.Select(item=>LocalAddress(item.Ip,local,adapter.prefix)).Where(address=>address!=0))
                .Where(ip=>ip!=local).Distinct().ToArray();
            int yaskawaPort=Json.Str(tool.stationRobotProfile,"adapter")=="yaskawa_hses"?(int)Json.Num(tool.stationRobotProfile,"port",10040):10040;
            status.Text="正在读取选定网卡上的设备身份…";
            var cip=Task.Run(()=>StationProtocolIdentity.DiscoverEthernetIp(local,adapter.prefix));
            var kuka=Task.Run(()=>StationProtocolIdentity.DiscoverKuka(local,adapter.prefix));
            var abb=Task.Run(()=>StationProtocolIdentity.DiscoverAbb(local,adapter.prefix));
            var unicast=Task.Run(()=>addresses.AsParallel().WithDegreeOfParallelism(24).Select(address=>
                ReadCandidate(local,address,registered,enteredPlc,tcpPort,slave,robotHost,yaskawaPort,NetworkAddress.Echo)).ToArray());
            await Task.WhenAll(cip,kuka,abb,unicast);
            var candidates=unicast.Result.ToDictionary(item=>item.Ip);
            foreach(var found in cip.Result.Concat(kuka.Result).Concat(abb.Result)){
                Candidate item;
                if(!candidates.TryGetValue(found.Ip,out item)){
                    item=Classify(found.Ip,"","","");
                    candidates.Add(found.Ip,item);
                }
                MergeIdentity(item,found);
            }
            if(closed)return;
            if(!ReferenceEquals(adapter,Adapter()))throw new InvalidOperationException("检查期间网卡已切换，请重新检查。");
            if(plc.Text.Trim()!=enteredPlc||robot.Text.Trim()!=enteredRobot||protocol.Text.Trim()!=enteredProtocol||SavedRobotHost()!=robotHost)
                throw new InvalidOperationException("检查期间设备配置已修改，请重新检查。");
            var results=candidates.Values.Where(x=>x.Ping||x.Responded||x.Configured).OrderBy(x=>NetworkAddress.Parse(x.Ip)).ToArray();
            foreach(var item in results){
                var saved=registered.FirstOrDefault(x=>x.Ip==item.Ip&&x.Role==item.Role);
                if(saved==null||!item.Responded)continue;
                bool mismatch=ChangedIdentity(saved.Serial,item.Serial)||ChangedIdentity(saved.Model,item.Model)||ChangedIdentity(saved.Brand,item.Brand);
                if(mismatch){
                    item.Role="conflict";item.VerifiedRole=false;
                    item.Evidence="与已登记设备身份不同 · "+item.Evidence;
                }
            }
            reachable.ItemsSource=results.Select(x=>x.Ip).ToArray();reachable.SelectedIndex=results.Length==0?-1:0;
            foreach(var item in results) discovered.Add(new Dictionary<string,object>{
                {"role",item.Role},{"kind",KindLabel(item.Role)},{"ip",item.Ip},{"protocol",item.Protocol},{"evidence",item.Evidence},
                {"brand",item.Brand},{"model",item.Model},{"controller",item.Controller},{"serial",item.Serial},{"port",item.Port},{"verified",item.VerifiedRole},
                {"identity",item.Role=="conflict"?"类型冲突":item.Responded?(item.VerifiedRole?"已识别":"身份已读 · 类型待确认"):item.Configured?"配置地址 · 待回读":"仅 Ping 响应"},
                {"state",item.Role=="conflict"?"请核对来源":item.Role.Length==0?"待确认":"待连接"}
            });
            var plcTask=AutoConnectRole("plc",enteredPlc,ConnectDiscoveredPlc);
            var robotTask=AutoConnectRole("robot",enteredRobot.Length>0?enteredRobot:robotHost,ConnectDiscoveredRobot);
            await Task.WhenAll(plcTask,robotTask);
            if(!closed){
                status.Text="检查完成 · "+results.Count(item=>item.Responded)+" 台返回设备身份。";
            }
        }
        static uint LocalAddress(string value,uint local,int prefix){
            uint address;
            try{address=NetworkAddress.Parse(value);}catch(FormatException){return 0;}
            return NetworkAddress.InSubnet(local,address,prefix)?address:0;
        }
        static bool ChangedIdentity(string saved,string current){
            return !String.IsNullOrWhiteSpace(saved)&&!String.IsNullOrWhiteSpace(current)&&
                !String.Equals(saved.Trim(),current.Trim(),StringComparison.OrdinalIgnoreCase);
        }
        static Candidate ReadCandidate(uint local,uint address,List<Candidate> registered,string enteredPlc,int port,int unit,
            string robotHost,int robotPort,Func<uint,uint,int?> ping){
            string ip=NetworkAddress.Format(address);
            var known=registered.Where(x=>x.Ip==ip).ToArray();
            string role=known.Select(x=>x.Role).Distinct().Count()>1?"conflict":known.Select(x=>x.Role).FirstOrDefault()??"";
            string protocol=known.Select(x=>x.Protocol).FirstOrDefault(x=>x.Length>0)??"";
            Dictionary<int,string> modbus=null;
            if(protocol.Length==0||protocol.Equals("Modbus TCP",StringComparison.OrdinalIgnoreCase)){
                try{modbus=StationSetupNetwork.ReadModbusIdentity(local,address,ip==enteredPlc?port:502,ip==enteredPlc?unit:1,ip==enteredPlc?900:400);}
                catch(IOException){}catch(System.Net.Sockets.SocketException){}catch(TimeoutException){}
                catch(AggregateException){}catch(InvalidOperationException){}
            }
            var item=Classify(ip,role,protocol,modbus==null?"":String.Join(" / ",modbus.Values));
            if(modbus!=null){modbus.TryGetValue(0,out item.Brand);modbus.TryGetValue(1,out item.Model);}
            if(modbus==null&&(protocol.Length==0||protocol=="yaskawa_hses")){
                try{
                    var hses=StationProtocolIdentity.ReadYaskawa(local,address,ip==robotHost?robotPort:10040,ip==robotHost?700:200);
                    if(hses!=null)MergeIdentity(item,hses);
                }catch(System.Net.Sockets.SocketException){}
            }
            if(!item.Responded)try{item.Ping=ping(local,address).HasValue;}catch(System.ComponentModel.Win32Exception){}
            return item;
        }
        static void MergeIdentity(Candidate item,StationProtocolIdentity.Identity found){
            if(item.Role!="conflict"&&found.Role.Length>0)
                item.Role=item.Role.Length>0&&item.Role!=found.Role?"conflict":found.Role;
            item.VerifiedRole=item.Role!="conflict"&&(item.VerifiedRole||found.Role.Length>0);
            // A generic fieldbus identity must not replace evidence from a robot's own interface.
            if(item.Responded&&(item.Protocol=="yaskawa_hses"||item.Protocol=="KUKAVARPROXY")&&found.Role.Length==0)return;
            item.Responded=true;
            if(!item.Configured||String.IsNullOrEmpty(item.Protocol)||found.Protocol=="yaskawa_hses")item.Protocol=found.Protocol;
            item.Brand=found.Brand;item.Model=found.Model??"";item.Serial=found.Serial??"";item.Controller=found.Controller??"";item.Port=found.Port;
            item.Evidence=String.Join(" / ",new[]{found.Brand,found.Model,found.Controller,found.Serial,found.Version}.Where(text=>!String.IsNullOrWhiteSpace(text)));
        }
        async Task AutoConnectRole(string role,string preferred,Func<Dictionary<string,object>,Task<string>> connect){
            var rows=discovered.Where(x=>Json.Str(x,"role")==role).ToArray();
            var verified=rows.Where(x=>Json.Bool(x,"verified")).ToArray();
            var selected=preferred.Length==0?(verified.Length==1&&rows.Length==1?verified[0]:null):rows.FirstOrDefault(x=>Json.Str(x,"ip")==preferred);
            foreach(var row in rows.Where(x=>!ReferenceEquals(x,selected)))SetDiscoveryState(row,"待选择设备");
            if(selected==null)return;
            await ConnectCandidate(selected,connect);
        }
        async Task ConnectSelected(Dictionary<string,object> row){
            string role=Json.Str(row,"role");
            if(role=="plc")await ConnectCandidate(row,ConnectDiscoveredPlc);
            else if(role=="robot")await ConnectCandidate(row,ConnectDiscoveredRobot);
            else status.Text="所选设备类型未确认。请核对后登记设备。";
        }
        async Task ConnectCandidate(Dictionary<string,object> selected,Func<Dictionary<string,object>,Task<string>> connect){
            SetDiscoveryState(selected,"正在连接…");
            try{
                string result=await connect(selected);
                if(!closed)SetDiscoveryState(selected,result);
            }catch(Exception error){if(!closed)SetDiscoveryState(selected,error.GetBaseException().Message);}
        }
        void SetDiscoveryState(Dictionary<string,object> row,string state){
            row["state"]=state;
            for(int i=0;i<discovered.Count;i++){
                if(Json.Str(discovered[i],"ip")!=Json.Str(row,"ip"))continue;
                discovered[i]=new Dictionary<string,object>(row);
                break;
            }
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
                return tool.directDevice.SelectedIndex==0&&tool.directHost.Text.Trim()==ip
                    ?tool.directConnected&&tool.directHealthy?"已读取实时信号 · IO 直连":"正在连接 · IO 直连"
                    :"保留当前 IO 直连";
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
            bool existing=SavedRobotHost()==ip&&RobotControlProtocols.Any(x=>x[0]==protocolId);
            bool yaskawa=Json.Bool(row,"verified")&&Json.Str(row,"protocol")=="yaskawa_hses";
            if(!existing&&!yaskawa)
                return "待配置控制柜协议";
            bool created=tool.controlWindow==null;
            tool.ShowRobotControl();
            if(existing)tool.StationControlProfile();
            else{
                tool.SelectRobotControlAdapter("yaskawa_hses");
                tool.controlHost.Text=ip;
                tool.controlPort.Text=Json.Num(row,"port",10040).ToString(System.Globalization.CultureInfo.InvariantCulture);
                tool.controlProfileName.Text="YASKAWA "+Json.Str(row,"model");
                tool.ControlOverrideLoadProfile(null);
            }
            if(created)tool.controlWindow.Hide();
            tool.ControlConnect();
            await tool.StationWait(()=>closed||tool.controlConnected||!tool.controlBusy,15);
            return tool.controlConnected?(tool.controlLatestState==null?"已连接 · 等待状态":"已读取控制柜状态 · 控制锁定"):tool.controlMessage.Text;
        }
    }
}
}
