using System;using System.IO;using System.Diagnostics;using System.Windows.Controls;
namespace MechMindExportTool {
public static class GzcStorage {
 public static string DefaultRoot{get{return @"D:\delete\MECH-GZC\cache";}}
 static string root;public static string Root{get{return root??DefaultRoot;}}
 public static string LogPath(string name){string folder=Path.Combine(Root,"logs");Directory.CreateDirectory(folder);return Path.Combine(folder,name);}
 public static void Configure(string path){root=Path.GetFullPath(path);string temp=Path.Combine(root,"temp");Directory.CreateDirectory(temp);Environment.SetEnvironmentVariable("GZC_CACHE_ROOT",root,EnvironmentVariableTarget.Process);Environment.SetEnvironmentVariable("TEMP",temp,EnvironmentVariableTarget.Process);Environment.SetEnvironmentVariable("TMP",temp,EnvironmentVariableTarget.Process);}
}
public partial class Tool {
 readonly string cacheFolder=GzcStorage.DefaultRoot;
 StackPanel CacheLocationPanel(){var panel=new StackPanel();panel.Children.Add(SLText("缓存与临时文件",true));panel.Children.Add(SLText(cacheFolder));panel.Children.Add(SLText("拍照点云、定位与凸包计算、机器人预览副本、临时请求和诊断记录统一存放在这里。软件进程的 TEMP / TMP 也使用此目录；不修改 Windows 系统环境变量。"));panel.Children.Add(SLButton("打开缓存目录",()=>{Directory.CreateDirectory(cacheFolder);Process.Start(new ProcessStartInfo("explorer.exe",Quote(cacheFolder)){UseShellExecute=true});}));panel.Children.Add(SLText("固定密码、动作库和外观配置属于长期设置，保留在原设置目录。缓存中的拍照数据若仍需使用，请先导出；此处不会自动清理或删除。"));return panel;}
}}
