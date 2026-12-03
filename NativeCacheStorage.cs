using System;using System.IO;using System.Diagnostics;using System.Windows;using System.Windows.Controls;
namespace MechMindExportTool {
public static class GzcStorage {
 public static string DefaultRoot{get{return @"D:\delete\MECH-GZC\cache";}}
 static string root;public static string Root{get{return root??DefaultRoot;}}
 public static string LogPath(string name){string folder=Path.Combine(Root,"logs");Directory.CreateDirectory(folder);return Path.Combine(folder,name);}
 public static void Configure(string path){root=Path.GetFullPath(path);string temp=Path.Combine(root,"temp");Directory.CreateDirectory(temp);Environment.SetEnvironmentVariable("GZC_CACHE_ROOT",root,EnvironmentVariableTarget.Process);Environment.SetEnvironmentVariable("TEMP",temp,EnvironmentVariableTarget.Process);Environment.SetEnvironmentVariable("TMP",temp,EnvironmentVariableTarget.Process);}
}
public partial class Tool {
 readonly string cacheFolder=GzcStorage.DefaultRoot;
 string CachePreferenceFile{get{return Path.Combine(settingsFolder,"cache_location.json");}}
 string PendingCacheLocation(){
  try{return File.Exists(CachePreferenceFile)?Json.Str(Json.Read(File.ReadAllText(CachePreferenceFile)),"path"):"";}
  catch(IOException){return "";}catch(UnauthorizedAccessException){return "";}catch(ArgumentException){return "";}
 }
 string ResolveCacheLocation(string fallback){
  string preferred=PendingCacheLocation();
  if(String.IsNullOrWhiteSpace(preferred))return fallback;
  try{
   if(!Path.IsPathRooted(preferred))return fallback;
   string directory=Path.GetFullPath(preferred);
   Directory.CreateDirectory(Path.Combine(directory,"temp"));
   return directory;
  }catch(IOException){return fallback;}catch(UnauthorizedAccessException){return fallback;}
   catch(ArgumentException){return fallback;}catch(NotSupportedException){return fallback;}
 }
 void SaveCacheLocation(string requested){
  if(!Path.IsPathRooted(requested))throw new ArgumentException("请选择完整目录。");
  string directory=Path.GetFullPath(requested);
  string temp=Path.Combine(directory,"temp");
  Directory.CreateDirectory(temp);
  string probe=Path.Combine(temp,"gzc-write-test-"+Guid.NewGuid().ToString("N"));
  using(var file=new FileStream(probe,FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose)){}
  StationWrite(CachePreferenceFile,new{path=directory});
 }
 StackPanel CacheLocationPanel(){
  var panel=new StackPanel();
  var card=new StackPanel();
  card.Children.Add(SLText("缓存与临时文件",true));
  var row=new DockPanel{Margin=new Thickness(0,6,0,8)};
  var current=SLText(cacheFolder);current.TextWrapping=TextWrapping.Wrap;
  current.VerticalAlignment=VerticalAlignment.Center;
  var feedback=SLText("");feedback.TextWrapping=TextWrapping.Wrap;
  feedback.Visibility=Visibility.Collapsed;
  Action showPending=()=>{
   string pending=PendingCacheLocation();
   bool changed=pending.Length>0&&!String.Equals(cacheFolder,pending,StringComparison.OrdinalIgnoreCase);
   feedback.Text=changed?"重启后使用 · "+pending:"";
   feedback.Visibility=changed?Visibility.Visible:Visibility.Collapsed;
  };
  var change=SLButton("修改位置",()=>{
   try{
    string pending=PendingCacheLocation();
    string chosen=PickFolder("选择缓存目录",Directory.Exists(pending)?pending:cacheFolder);
    if(String.IsNullOrWhiteSpace(chosen))return;
    SaveCacheLocation(chosen);
    showPending();
   }catch(Exception error){feedback.Text=error.GetBaseException().Message;feedback.Visibility=Visibility.Visible;}
  });
  DockPanel.SetDock(change,Dock.Right);
  row.Children.Add(change);row.Children.Add(current);
  card.Children.Add(row);card.Children.Add(feedback);
  var open=SLButton("打开缓存目录",()=>{
   Directory.CreateDirectory(cacheFolder);
   Process.Start(new ProcessStartInfo("explorer.exe",Quote(cacheFolder)){UseShellExecute=true});
  });
  open.HorizontalAlignment=HorizontalAlignment.Left;
  card.Children.Add(open);showPending();panel.Children.Add(SLCard(card));
  return panel;
 }
}}