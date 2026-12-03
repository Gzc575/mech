using System;using System.IO;using System.Collections.Generic;using System.Windows;
namespace MechMindExportTool {public partial class Tool {
 sealed class CameraActionHistory {public readonly List<string> Undo=new List<string>();public readonly List<string> Redo=new List<string>();}
 sealed class CameraEditorPosition {
  public string Name;
  public string Guid;
  public string Model;
  public double[] Before;
  public double[] After;
 }
 sealed class CameraEditorHistory {
  public readonly List<CameraEditorPosition> Undo=new List<CameraEditorPosition>();
  public readonly List<CameraEditorPosition> Redo=new List<CameraEditorPosition>();
 }
 readonly Dictionary<string,CameraActionHistory> cameraActionHistories=new Dictionary<string,CameraActionHistory>();Window cameraReviewWindow;Action<string,string> cameraReviewSelectionRequest;
 readonly Dictionary<string,CameraEditorHistory> cameraEditorHistories=new Dictionary<string,CameraEditorHistory>();
 string CameraProjectFolder(string project){string path=IoFullPath(project);string extension=Path.GetExtension(path);return extension.Equals(".viz",StringComparison.OrdinalIgnoreCase)||extension.Equals(".json",StringComparison.OrdinalIgnoreCase)?Path.GetDirectoryName(path):path;}
 CameraEditorHistory CameraEditorHistoryFor(Dictionary<string,object> source){
  if(source==null)return null;
  string key=CameraProjectFolder(Json.Str(source,"project")).ToLowerInvariant()+"|"+Json.Num(source,"pid").ToString(SI)+"|"+Json.Num(source,"created").ToString("R",SI);
  CameraEditorHistory history;
  if(!cameraEditorHistories.TryGetValue(key,out history)){history=new CameraEditorHistory();cameraEditorHistories[key]=history;}
  return history;
 }
 CameraActionHistory CameraHistoryFor(Dictionary<string,object> source,string project,bool savedCopy=false){
  if(source==null&&!savedCopy)return new CameraActionHistory();
  string key=CameraProjectFolder(project).ToLowerInvariant()+"|"+(savedCopy?"copy":Json.Num(source,"pid").ToString(SI)+"|"+Json.Num(source,"created").ToString("R",SI));
  CameraActionHistory history;
  if(!cameraActionHistories.TryGetValue(key,out history)){history=new CameraActionHistory();cameraActionHistories[key]=history;}
  return history;
 }
}}
