using System;
using System.Windows;
using System.Windows.Controls;

namespace MechMindExportTool {
public partial class Tool {
 void ShowRobotIpGuide(){
  var panel=new StackPanel();
  var cabinet=new ComboBox{MinWidth=280,Margin=new Thickness(0,0,0,12)};
  var address=SLText("");address.TextWrapping=TextWrapping.Wrap;
  panel.Children.Add(cabinet);
  panel.Children.Add(address);
  Action<string,string> add=(name,path)=>cabinet.Items.Add(new ComboBoxItem{Content=name,Tag=path});
  switch(controlAdapter){
   case "yaskawa_hses":
    string smart="Smart Pendant：主菜单 → 系统设置 → 控制器。\n";
    string standard="标准示教器：在维护模式查看「系统 → 设置 → 选项功能 → LAN 接口设置」。";
    add("安川 YRC1000（含 GP12）",smart+standard+"\n查看网线实际接入的 LAN 地址。通常使用 LAN2，控制端口默认 UDP 10040，JBI 文件端口默认 UDP 10041。");
    add("安川 YRC1000micro（含 GP12）",smart+standard+"\n查看控制柜 LAN 口对应的 IP。控制端口默认 UDP 10040，JBI 文件端口默认 UDP 10041。");
    break;
   case "abb_rws":
    add("ABB IRC5 · RobotWare 6","RobotStudio → Controller（控制器）→ Add Controller（添加控制器）。按系统名核对设备，查看所连接网口的 IP。使用工厂网络时，可从 FlexPendant 的 Boot 应用查看 WAN 配置。把现场提供的 RWS 地址填到 GZC「服务地址」。");
    break;
   case "ur_dashboard":
    add("UR e-Series · PolyScope 5","示教器右上角菜单 → Settings（设置）→ System（系统）→ Network（网络）。查看控制柜 IP，Dashboard 默认 TCP 29999。");
    break;
   case "denso_bcap":
    add("DENSO RC8","示教器 F6 Setting（设置）→ F5 Communication and Token（通信与令牌）→ F2 Network and Permission（网络与权限）。查看控制柜 IP，b-CAP 默认 TCP 5007。");
    break;
   default:
    add("通用机器人控制服务","从部署控制服务的电脑或系统管理员处确认服务地址，填写完整的 http(s) 地址及端口。连接后核对服务显示的机器人品牌和控制柜。");
    break;
  }
  cabinet.SelectionChanged+=(s,e)=>{
   var selection=cabinet.SelectedItem as ComboBoxItem;
   address.Text=selection==null?"":Convert.ToString(selection.Tag);
  };
  cabinet.SelectedIndex=0;
  Window guide=SceneDialog("手动连接 · 查看控制柜 IP",panel);
  guide.Owner=controlWindow;
  guide.MinHeight=250;guide.Height=320;
  guide.ShowDialog();
 }
}
}
