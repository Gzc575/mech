using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace MechMindExportTool {
public partial class GzcVizLiveLayer {
 static readonly Color[] SceneGroupPalette={
  Color.FromRgb(187,150,123), Color.FromRgb(137,165,154), Color.FromRgb(180,156,185),
  Color.FromRgb(196,174,122), Color.FromRgb(165,170,184), Color.FromRgb(179,139,143),
  Color.FromRgb(151,173,190)
 };
 static DiffuseMaterial SceneModelMaterial(string color,double opacity){
  Color tint;
  try{tint=(Color)ColorConverter.ConvertFromString(color);}catch{tint=Colors.Gray;}
  var brush=new SolidColorBrush(tint){Opacity=Math.Max(0,Math.Min(1,opacity))};
  brush.Freeze();
  var material=new DiffuseMaterial(brush);
  material.Freeze();
  return material;
 }
 static Dictionary<string,string> SceneModelColors(IEnumerable<Dictionary<string,object>> objects){
  var parents=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  foreach(var obj in objects){
   string guid=Json.Str(obj,"guid");
   if(guid.Length>0)parents[guid]=Json.Str(obj,"parent_guid");
  }
  var groups=new Dictionary<string,Tuple<string,int>>(StringComparer.OrdinalIgnoreCase);
  foreach(string guid in parents.Keys){
   string root=guid,parent;
   var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase){guid};
   while(parents.TryGetValue(root,out parent)&&parents.ContainsKey(parent)&&visited.Add(parent))root=parent;
   groups[guid]=Tuple.Create(root,visited.Count-1);
  }
  var order=groups.Values.Select(group=>group.Item1).Distinct(StringComparer.OrdinalIgnoreCase)
   .OrderBy(guid=>guid,StringComparer.OrdinalIgnoreCase).Select((guid,index)=>new{guid,index})
   .ToDictionary(row=>row.guid,row=>row.index,StringComparer.OrdinalIgnoreCase);
  var colors=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  foreach(var item in groups){
   var family=SceneGroupPalette[order[item.Value.Item1]%SceneGroupPalette.Length];
   double light=Math.Min(item.Value.Item2,3)*.16;
   Func<byte,byte> brighten=component=>(byte)Math.Round(component+(235-component)*light);
   colors[item.Key]=Color.FromRgb(brighten(family.R),brighten(family.G),brighten(family.B)).ToString();
  }
  return colors;
 }
}
}
