using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace MechMindExportTool {
public partial class Tool {
 string SimulationTrackPath {get{return Path.Combine(settingsFolder,"data","simulation-tracks.json");}}

 static int SimulationRetentionHours(Dictionary<string,object> data){
  double hours=Json.Num(data,"hours",24);
  return hours>=1&&hours<=8760&&hours==Math.Floor(hours)?(int)hours:24;
 }

 static Dictionary<string,object>[] CurrentSimulationTracks(Dictionary<string,object> data,int hours){
  long cutoff=DateTimeOffset.UtcNow.AddHours(-hours).ToUnixTimeMilliseconds();
  return Json.Rows(Json.Value(data,"runs"))
   .Where(run=>Json.Num(run,"date")>=cutoff&&Json.Str(run,"file").Length>0)
   .OrderByDescending(run=>Json.Num(run,"date")).ToArray();
 }

 object ReadSimulationTracks(){
  string path=SimulationTrackPath;
  var data=File.Exists(path)?Json.Read(File.ReadAllText(path)):new Dictionary<string,object>();
  int hours=SimulationRetentionHours(data);
  var runs=CurrentSimulationTracks(data,hours);
  if(File.Exists(path)&&runs.Length!=Json.Rows(Json.Value(data,"runs")).Count())WriteSimulationTrackFile(path,hours,runs);
  return new{kind="simulation-tracks",hours=hours,runs=runs,path=path};
 }

 void WriteSimulationTracks(Dictionary<string,object> data){
  int hours=SimulationRetentionHours(data);
  WriteSimulationTrackFile(SimulationTrackPath,hours,CurrentSimulationTracks(data,hours));
 }

 static void WriteSimulationTrackFile(string path,int hours,Dictionary<string,object>[] runs){
  string text=Json.Write(new{version=1,hours=hours,runs=runs});
  if(text.Length>24*1024*1024)throw new InvalidOperationException("仿真轨迹文件过大，请缩短保存时长。");
  Directory.CreateDirectory(Path.GetDirectoryName(path));
  string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
  try{
   File.WriteAllText(temp,text,new UTF8Encoding(false));
   if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
  }finally{if(File.Exists(temp))File.Delete(temp);}
 }
}
}

