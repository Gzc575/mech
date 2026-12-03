using System;using System.Collections.Generic;using System.IO;using System.Linq;using System.Threading.Tasks;using System.Windows;using System.Windows.Controls;using System.Windows.Input;using System.Windows.Media;using System.Windows.Media.Media3D;using System.Windows.Shapes;
namespace MechMindExportTool {
public partial class Tool {
 const string SceneCropSchema="mech-gzc-match-crop/v1";bool sceneCropEditorOpen;GeometryModel3D sceneReferenceFloor;bool sceneReferenceGrid=false,sceneLightDrag=false;
 bool SceneHasCrops(){return Json.Str(sceneModelRegion,"representation")=="pointcloud";}
 async Task<Tuple<MeshGeometry3D,MeshGeometry3D,double[]>> SceneCropGeometry(string path){int limit=sceneDisplayLimit;return await Task.Run(()=>{var d=Json.Read(File.ReadAllText(path));var v=Numbers(Json.Value(d,"vertices"));var ids=Numbers(Json.Value(d,"triangles"));var points=Numbers(Json.Value(d,"points"));var m=new MeshGeometry3D();for(int i=0;i<v.Length;i+=3)m.Positions.Add(new Point3D(v[i],v[i+1],v[i+2]));foreach(var x in ids)m.TriangleIndices.Add((int)x);GzcMeshBudget.Normals(m);m.Freeze();return Tuple.Create(m,ScenePointMesh(points,ScenePointRadius(points),limit),points);});}
 void SceneReadViewOptions(){try{var d=Json.Read(File.ReadAllText(System.IO.Path.Combine(settingsFolder,"scene_view_options.json")));sceneReferenceGrid=false;sceneLightDrag=Json.Bool(d,"light_drag",false);string color=Json.Str(d,"cloud_color");if(new[]{"height","layers","distance","white"}.Contains(color))sceneCloudColorMode=color;}catch{}}
 void SceneSaveViewOptions(){try{File.WriteAllText(System.IO.Path.Combine(settingsFolder,"scene_view_options.json"),Json.Write(new{reference_grid=sceneReferenceGrid,light_drag=sceneLightDrag,cloud_color=sceneCloudColorMode}));}catch(Exception ex){SLNote("显示选项未保存："+ex.Message);}}
 void SceneRefreshReferenceGrid(){if(sceneModels!=null&&sceneReferenceFloor!=null)sceneModels.Children.Remove(sceneReferenceFloor);sceneReferenceFloor=null;}
}
}
