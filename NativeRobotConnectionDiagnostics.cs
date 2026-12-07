using System;using System.Linq;using System.Windows.Controls;
namespace MechMindExportTool {public partial class Tool {
 string controlStartupFailure="";
 void ControlWorkerExited(int epoch,int code){if(epoch!=controlEpoch)return;string prefix=controlConnected?"机器人控制连接已中断":"机器人控制未能启动";string raw=String.IsNullOrWhiteSpace(controlStartupFailure)?"进程退出，退出码 "+code+"。请重新连接；若重复发生，请查看诊断。":controlStartupFailure.Trim();string line=raw.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).LastOrDefault()??raw;ControlStop();StandardControllerConnectFailed(prefix+"："+line);if(controlMessage!=null){UiStatus(controlMessage,prefix+"："+raw,"机器人",true);controlMessage.Text=prefix+"："+line;controlMessage.ToolTip=raw;}}
}}
