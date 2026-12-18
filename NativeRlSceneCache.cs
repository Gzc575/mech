using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Security.Cryptography;
namespace MechMindExportTool {
public partial class Tool {
 string RlSceneFile {get{return Path.Combine(cacheFolder,"rl-scene","last.json");}}
 static string RlDigest(string folder){
  string path=Path.Combine(folder,Path.GetFileName(folder)+".viz");
  if(!File.Exists(path))throw new Exception("找不到原 Viz 工程，请打开 Viz 重新读取。");
  using(var hash=SHA256.Create())
  using(var stream=File.OpenRead(path))
   return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
 }
 void SaveRlScene(string project,string digest,Dictionary<string,object> frame,string mesh,Dictionary<string,object> program){
  if(RlDigest(project)!=digest)throw new Exception("工程版本已变化");
  var g=(Dictionary<string,object>)frame["geometry"];
  var c=(Dictionary<string,object>)frame["config"];
  var minimal=new{
   geometry=new{joint_positions=g["joint_positions"],robot_base_pose=g["robot_base_pose"],
    links=Json.Rows(g["links"]).Select(l=>new{pose=l["pose"]}).ToArray(),ee_pose=g["ee_pose"],tcp_pose=g["tcp_pose"]},
   config=new{robot_type=c["robot_type"],max_joint_vel=c["max_joint_vel"],soft_limits_lower=c["soft_limits_lower"],
    soft_limits_upper=c["soft_limits_upper"],tcp_in_flange=c["tcp_in_flange"]}};
  string dest=RlSceneFile,temp=dest+"."+Guid.NewGuid().ToString("N");
  Directory.CreateDirectory(Path.GetDirectoryName(dest));
  try{
   File.WriteAllText(temp,Json.Write(new{project,digest,mesh,frame=minimal,program}));
   if(File.Exists(dest))File.Replace(temp,dest,null);else File.Move(temp,dest);
  }finally{if(File.Exists(temp))File.Delete(temp);}
 }
 Dictionary<string,object> ReadRlScene(){
  string path=RlSceneFile;
  if(!File.Exists(path))throw new Exception("还没有本机场景，请先打开 Viz 读取一次。");
  if(new FileInfo(path).Length>48000000)throw new Exception("场景缓存过大。");
  var data=Json.Read(File.ReadAllText(path));
  var program=Json.Value(data,"program") as Dictionary<string,object>;
  if(program!=null){
   var graph=Json.Value(program,"graph") as Dictionary<string,object>;
   if(graph==null||Json.Str(graph,"digest")!=Json.Str(data,"digest")||Json.Str(program,"digest")!=Json.Str(data,"digest"))
    throw new Exception("场景和程序版本不一致，请重新读取。");
  }else if(RlDigest(Json.Str(data,"project"))!=Json.Str(data,"digest"))throw new Exception("工程已变更，请打开 Viz 重新读取。");
  return data;
 }
 static GzcVizLiveLayer RestoreRlMeshes(string mesh){
  var layer=new GzcVizLiveLayer();int serial=0;
  using(var stream=new MemoryStream(Convert.FromBase64String(mesh)))
  using(var r=new BinaryReader(stream)){
   while(stream.Position<stream.Length){
    int id=r.ReadInt32(),points=r.ReadInt32(),count=r.ReadInt32();
    if(id< -1||id>7||points<1||count<0||count%3!=0||12L*points+4L*count>stream.Length-stream.Position)
     throw new InvalidDataException("模型缓存无效");
    var geo=new MeshGeometry3D();
    for(int i=0;i<points;i++)geo.Positions.Add(new Point3D(r.ReadSingle(),r.ReadSingle(),r.ReadSingle()));
    for(int i=0;i<count;i++){
     int index=r.ReadInt32();if(index<0||index>=points)throw new InvalidDataException("模型索引无效");
     geo.TriangleIndices.Add(index);
    }
    geo.Freeze();
    var mat=new DiffuseMaterial(new SolidColorBrush(id<0?Color.FromArgb(60,135,168,190):Color.FromRgb(40,116,202)));
    mat.Freeze();
    layer.Put(id<0?"scene:"+serial++:id==7?"ee":"link:"+id,new GeometryModel3D(geo,mat){BackMaterial=mat});
   }
  }
  for(int i=0;i<8;i++)if(!layer.Models.ContainsKey(i==7?"ee":"link:"+i))throw new InvalidDataException("连杆或工具缺失");
  return layer;
 }
}
}
