using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace MechMindExportTool {
public partial class Tool {
    CheckBox cpFollow;
    TextBlock cpSelection;
    MeshGeometry3D cpVizMesh;
    string cpVizFile,cpSeen;
    bool cpReading;
    int cpGeneration;
    string CPModelFile {get{return cpSeen!=null?cpVizFile:convexPath.Text;}}
    string CPModelUnit {get{return cpSeen!=null?"m":convexInputUnit;}}

    void CPInitFollow(WrapPanel bar){
        cpFollow=new CheckBox{Content="跟随 Viz",IsChecked=string.IsNullOrEmpty(convexPath.Text),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8)};
        cpSelection=new TextBlock{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6),TextWrapping=TextWrapping.Wrap};
        bar.Children.Add(cpFollow);bar.Children.Add(cpSelection);
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(600)};
        timer.Tick+=async(s,e)=>{if(convexStage.IsVisible)await CPRefreshViz();};
        cpFollow.Unchecked+=(s,e)=>{timer.Stop();CPResetFollow();};
        cpFollow.Checked+=(s,e)=>timer.Start();
        if(cpFollow.IsChecked==true)timer.Start();
        window.Closed+=(s,e)=>{timer.Stop();cpGeneration++;};
    }
    void CPManual(){if(cpFollow!=null)cpFollow.IsChecked=false;}
    void CPResetFollow(){
        cpGeneration++;cpSeen=cpVizFile=null;cpVizMesh=null;
        cpSelection.Text="";cpSelection.ToolTip=null;CPRender();CPFit();
    }
    void CPApplied(string file){
        if(string.Equals(cpVizFile,file,StringComparison.OrdinalIgnoreCase)){
            CPResetFollow();
        }else if(string.Equals(convexPath.Text,file,StringComparison.OrdinalIgnoreCase)){
            if(!convexBusy&&!cpPending&&!cpFormDirty)CPLoad(file);
            else convexStatus.Text="原 STL 已更新，请保留编辑后重新载入。";
        }
    }
    bool CPDrawVizPreview(){
        if(cpSeen==null)return false;
        convexEmpty.Visibility=Visibility.Collapsed;
        if(cpVizMesh!=null&&convexShowOriginal.IsChecked==true){
            var mat=new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(94,177,211)));
            convexModels.Children.Add(new GeometryModel3D(cpVizMesh,mat){BackMaterial=mat});
        }
        return true;
    }
    sealed class CPFocus {
        public int pid;
        public string name,root,python;
        public bool library;
        public string Key {get{return pid+"|"+root+"|"+library+"|"+name;}}
    }
    static CPFocus CPReadFocus(){return CPReadFocus(0);}
    static CPFocus CPReadFocus(int pid){
        var processes=Process.GetProcessesByName("mmind_viz");
        try{
            var p=pid>0?processes.FirstOrDefault(item=>item.Id==pid):processes.Length==1?processes[0]:null;
            if(p==null)return null;
            if(p.MainWindowHandle==IntPtr.Zero)return null;
            var root=AutomationElement.FromHandle(p.MainWindowHandle);
            var tree=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.ClassNameProperty,"mmind::ResourceTreeView"));
            if(tree==null)return null;
            var request=new CacheRequest();
            request.Add(AutomationElement.NameProperty);
            request.Add(AutomationElement.HasKeyboardFocusProperty);
            request.Add(AutomationElement.BoundingRectangleProperty);
            request.Add(SelectionItemPattern.IsSelectedProperty);
            CPFocus selected=null;
            bool ambiguous=false;
            string project=null,group=null;
            double left=0;
            using(request.Activate()){
                foreach(AutomationElement row in tree.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.TreeItem))){
                    var info=row.Cached;
                    string name=info.Name;
                    if(string.IsNullOrEmpty(name))continue;
                    if(project==null)project=name;
                    double x=info.BoundingRectangle.Left;
                    if(x<=left)group=null;
                    if(group==null){
                        if(name=="场景物体"||name=="Scene Objects"){group="scene";left=x;}
                        if(name=="模型库"||name=="Model Library"){group="library";left=x;}
                        continue;
                    }
                    bool focused=info.HasKeyboardFocus;
                    if(!focused&&!Object.Equals(row.GetCachedPropertyValue(SelectionItemPattern.IsSelectedProperty,true),true))continue;
                    if(group=="library"&&(!name.EndsWith(".stl",StringComparison.OrdinalIgnoreCase)||Path.GetFileName(name)!=name))continue;
                    string suite=Path.GetDirectoryName(Path.GetDirectoryName(p.MainModule.FileName));
                    var candidate=new CPFocus{pid=p.Id,root=project,name=name,library=group=="library",
                        python=Path.Combine(suite,"Communication Component","python","python.exe")};
                    if(focused)return candidate;
                    if(selected!=null)ambiguous=true;
                    selected=candidate;
                }
            }
            return ambiguous?null:selected;
        }finally{foreach(var p in processes)p.Dispose();}
    }
    async Task CPRefreshViz(){
        if(cpReading||cpFollow.IsChecked!=true||convexBusy||cpFormDirty||cpPending)return;
        cpReading=true;
        int generation=cpGeneration;
        try{
            var focus=await Task.Run(()=>CPReadFocus());
            if(generation!=cpGeneration)return;
            if(focus==null){
                if(cpSeen!=null)CPResetFollow();
                return;
            }
            if(focus.Key==cpSeen)return;
            cpSeen=focus.Key;cpVizFile=null;cpVizMesh=null;CPRender();
            cpSelection.ToolTip=null;cpSelection.Text="正在读取 "+focus.name;
            var state=await StationReadProcess(focus.python,"-I -X utf8 -B "+Quote(Path.Combine(home,"程序","viz_scene_reader.py"))+" --local-models "+focus.pid);
            string project=Json.Str(state,"project"),file;
            if(string.IsNullOrEmpty(project))throw new Exception("未读取到 Viz 工程");
            if(focus.library)file=Path.Combine(project,"model_library","STL",focus.name);
            else{
                var matches=Json.Rows(Json.Value(state,"objects")).Where(r=>Json.Str(r,"name")==focus.name).ToArray();
                if(matches.Length!=1)throw new Exception("无法唯一匹配 "+focus.name);
                file=Json.Str(matches[0],"model_path");
                if(string.IsNullOrEmpty(file)||!file.EndsWith(".stl",StringComparison.OrdinalIgnoreCase))
                    throw new Exception(focus.name+" 未引用 STL");
                file=Path.GetFullPath(Path.Combine(project,file));
            }
            if(!File.Exists(file))throw new Exception("找不到 "+file);
            if(generation!=cpGeneration)return;
            var mesh=await ThicknessApp.ReadPreview(file);
            var current=await Task.Run(()=>CPReadFocus());
            if(generation!=cpGeneration)return;
            if(current==null||focus.Key!=current.Key){CPResetFollow();return;}
            cpVizMesh=mesh;cpVizFile=file;
            cpSelection.Text="Viz · "+focus.name;cpSelection.ToolTip=file;
            CPRender();CPFit();
        }catch(Exception ex){
            if(generation==cpGeneration)cpSelection.Text=ex.GetBaseException().Message;
        }finally{cpReading=false;}
    }
}
}
