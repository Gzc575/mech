using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MechMindExportTool {
    sealed class RobotWorkpieceTarget {
        public string Name { get; set; }
        internal List<Dictionary<string,object>> Points;
    }

    public partial class Tool {
        ComboBox robotTargetWorkpiece,robotTargetKind,robotTargetGrasp;
        TextBlock robotReadback,robotTargetStatus;
        Button robotCopyTarget;
        string robotLibraryRoot="";
        int robotLibraryEpoch;
        bool robotLibraryRelationUsed;

        FrameworkElement BuildRobotTargetBar() {
            var bar=new WrapPanel { Margin=new Thickness(0,4,0,2) };
            robotTargetWorkpiece=RobotTargetChoice(bar,"工件",204);
            robotTargetKind=RobotTargetChoice(bar,"调整对象",151);
            robotTargetKind.ItemsSource=new[]{"工件位姿","抓取点 · 工具 TCP"};
            robotTargetKind.SelectedIndex=0;
            robotTargetGrasp=RobotTargetChoice(bar,"抓取点",172);
            robotTargetWorkpiece.DisplayMemberPath="Name";
            robotTargetGrasp.DisplayMemberPath="[name]";
            robotTargetWorkpiece.SelectionChanged+=(s,e)=>RefreshRobotGrasps();
            robotTargetKind.SelectionChanged+=(s,e)=>RobotChooseTargetKind(true);
            robotTargetGrasp.SelectionChanged+=(s,e)=>InvalidateRobotTarget();
            return MountOriginalGlass(bar,true,GlassSelectField(robotTargetWorkpiece,"工件"),
                GlassSelectField(robotTargetKind,"调整对象"),GlassSelectField(robotTargetGrasp,"抓取点"));
        }

        ComboBox RobotTargetChoice(Panel parent,string label,double width) {
            var item=new StackPanel{Margin=new Thickness(0,0,9,5)};
            item.Children.Add(RPText(label));
            var combo=new ComboBox{Width=width,Tag="GlassSelect",MaxDropDownHeight=250};
            System.Windows.Automation.AutomationProperties.SetName(combo,label);
            item.Children.Add(combo);
            parent.Children.Add(item);
            return combo;
        }

        static string RobotSolutionRoot(string project) {
            if(String.IsNullOrWhiteSpace(project))return "";
            string path=Path.GetFullPath(project);
            for(var directory=new DirectoryInfo(path);directory!=null;directory=directory.Parent)
                if(File.Exists(Path.Combine(directory.FullName,".msoln")))return directory.FullName;
            return "";
        }

        internal static RobotWorkpieceTarget[] ReadRobotWorkpieceTargets(string root) {
            if(root.Length==0)return new RobotWorkpieceTarget[0];
            string library=Path.Combine(root,"resource","workobject_library");
            if(!Directory.Exists(library))return new RobotWorkpieceTarget[0];
            var items=new List<RobotWorkpieceTarget>();
            foreach(string directory in Directory.EnumerateDirectories(library)) {
                string path=Path.Combine(directory,"config.json");
                if(!File.Exists(path))continue;
                Dictionary<string,object> config;
                try{config=Json.Read(File.ReadAllText(path));}
                catch(ArgumentException){continue;}
                catch(InvalidOperationException){continue;}
                if(config==null||Json.Bool(config,"is_obsolete"))continue;
                var points=Json.Rows(Json.Value(config,"pick_points")).Where(x=>RobotPointTransform(x)!=null).ToList();
                items.Add(new RobotWorkpieceTarget{Name=Json.Str(config,"name",Path.GetFileName(directory)),Points=points});
            }
            return items.OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        }

        async void RefreshRobotWorkpieceLibrary(string project,bool force=false) {
            if(robotTargetWorkpiece==null)return;
            int epoch=++robotLibraryEpoch;
            try {
                string root=await Task.Run(()=>RobotSolutionRoot(project));
                if(epoch!=robotLibraryEpoch)return;
                if(!force&&String.Equals(root,robotLibraryRoot,StringComparison.OrdinalIgnoreCase))return;
                var selected=robotTargetWorkpiece.SelectedItem as RobotWorkpieceTarget;
                string name=selected!=null&&String.Equals(root,robotLibraryRoot,StringComparison.OrdinalIgnoreCase)?selected.Name:null;
                var grasp=Json.Str(robotTargetGrasp.SelectedItem as Dictionary<string,object>,"name");
                robotLibraryRoot="";
                robotTargetWorkpiece.ItemsSource=null;
                robotTargetStatus.Text=root.Length==0?"当前 Viz 未提供方案目录。":"正在读取工件库…";
                var entries=await Task.Run(()=>ReadRobotWorkpieceTargets(root));
                if(epoch!=robotLibraryEpoch||!window.IsLoaded)return;
                robotLibraryRoot=root;
                robotTargetWorkpiece.ItemsSource=entries;
                robotTargetWorkpiece.SelectedItem=entries.FirstOrDefault(item=>item.Name==name);
                if(name!=null&&grasp.Length>0){
                    var restored=robotTargetGrasp.Items.OfType<Dictionary<string,object>>()
                        .FirstOrDefault(item=>Json.Str(item,"name")==grasp);
                    if(restored!=null)robotTargetGrasp.SelectedItem=restored;
                }
                robotTargetStatus.Text=entries.Length==0?"当前方案未读到工件库。":"选择工件和抓取点，或直接编辑工具 TCP。";
            }catch(Exception error){
                if(epoch==robotLibraryEpoch)robotTargetStatus.Text="工件库读取未完成 · "+error.GetBaseException().Message;
            }
        }

        void RefreshRobotGrasps() {
            var piece=robotTargetWorkpiece.SelectedItem as RobotWorkpieceTarget;
            robotTargetGrasp.ItemsSource=piece==null?null:piece.Points;
            robotTargetGrasp.SelectedIndex=piece!=null&&piece.Points.Count==1?0:-1;
            InvalidateRobotTarget();
        }

        void RobotChooseTargetKind(bool showEditor) {
            if(robotTargetKind==null)return;
            robotEditors.SelectedIndex=robotTargetKind.SelectedIndex==1?1:2;
            if(showEditor&&robotWorkTabs!=null)robotWorkTabs.SelectedIndex=1;
            InvalidateRobotTarget();
        }

        void InvalidateRobotTarget() {
            robotDirty=true;
            robotEditRevision++;
            if(robotApply!=null)robotApply.IsEnabled=false;
            RefreshRobotTargetCopy();
        }

        static double[] RobotPointTransform(Dictionary<string,object> point) {
            var pose=Numbers(Json.Value(point,"offset"));
            if(pose.Length!=7||pose.Any(x=>Double.IsNaN(x)||Double.IsInfinity(x))||pose.Skip(3).Sum(x=>x*x)<1e-12)return null;
            return pose;
        }

        internal static double[] RobotLibraryHeldPose(Dictionary<string,object> point) {
            var offset=RobotPointTransform(point);
            if(offset==null)throw new InvalidOperationException("工件库抓取点的位姿不完整。");
            // Viz matches the pick point and TCP X axes, and reverses the Y and Z axes.
            var pickTcp=CorrectionMath.Mul(CorrectionMath.Matrix(offset),CorrectionMath.Matrix(new[]{0d,0,0,0,1,0,0}));
            return CorrectionMath.Pose(CorrectionMath.Inv(pickTcp));
        }

        double[] SelectedRobotHeldPose() {
            if(robotTargetWorkpiece==null||robotTargetWorkpiece.SelectedItem==null)return null;
            string root=robotLibraryRoot.TrimEnd('\\','/');
            string project=robotSourceProject.Length>0?Path.GetFullPath(robotSourceProject).TrimEnd('\\','/'):"";
            if(root.Length==0||!String.Equals(project,root,StringComparison.OrdinalIgnoreCase)&&
                !project.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("工件库与计算副本的方案不同，请重新同步 Viz。");
            if(!RobotVizToolMatches())throw new InvalidOperationException("Viz 工具已变化，请重新点「调整目标」。");
            var point=robotTargetGrasp.SelectedItem as Dictionary<string,object>;
            if(point==null)throw new InvalidOperationException("请选择当前工件的抓取点。");
            if(!Json.Bool(point,"all_tools_applicable")){
                int index=(int)Json.Num(robotConfig,"current_tool_index",-1);
                var active=Json.Rows(Json.Value(robotConfig,"tools")).FirstOrDefault(x=>(int)Json.Num(x,"index",-2)==index);
                string name=Json.Str(active,"name");
                string guid=Json.Str(active,"guid").Trim('{','}');
                if(!Json.Rows(Json.Value(point,"tool_infos")).Any(x=>Json.Bool(x,"applicable")&&
                    (guid.Length>0?String.Equals(Json.Str(x,"tool_guid").Trim('{','}'),guid,StringComparison.OrdinalIgnoreCase):
                    name.Length>0&&Json.Str(x,"tool_name")==name)))
                    throw new InvalidOperationException("该抓取点未标记适用于当前 Viz 工具，请选择对应工具或抓取点。");
            }
            return RobotLibraryHeldPose(point);
        }

        bool RobotVizToolMatches() {
            var sourceConfig=Json.Value(liveFrame,"config") as Dictionary<string,object>;
            if(!liveConnected||sourceConfig==null||!String.Equals(liveProject,robotSourceProject,StringComparison.OrdinalIgnoreCase))return true;
            var liveTcp=Numbers(Json.Value(sourceConfig,"tcp_in_flange"));
            var previewTcp=Numbers(Json.Value(robotConfig,"tcp_in_flange"));
            return Json.Num(sourceConfig,"current_tool_index",-1)==Json.Num(robotConfig,"current_tool_index",-1)&&
                (liveTcp.Length==0||previewTcp.Length==0||liveTcp.SequenceEqual(previewTcp));
        }

        void SeedRobotTarget() {
            if(!robotReady||robotBusy||robotPreview==null)throw new InvalidOperationException("请先打开目标编辑并等待计算副本就绪。");
            string kind=robotEditors.SelectedIndex==1?"tcp":"workpiece";
            var tcp=Numbers(Json.Value(robotPreview,"tcp"));
            var held=SelectedRobotHeldPose();
            var pose=kind=="tcp"?tcp:held==null?Numbers(Json.Value(robotPreview,"workpiece")):
                CorrectionMath.Pose(CorrectionMath.Mul(CorrectionMath.Matrix(tcp),CorrectionMath.Matrix(held)));
            if(pose.Length!=7)throw new InvalidOperationException("工件位姿需要已确认的抓取关系。");
            robotSetting=true;
            try{RPFillPose(kind,pose);}finally{robotSetting=false;}
            InvalidateRobotTarget();
            RPNote("已以 Viz 计算副本当前姿态作为编辑起点。");
        }

        void RefreshRobotTargetCopy() {
            if(robotCopyTarget==null)return;
            bool editing=robotEditors.SelectedIndex==1||robotEditors.SelectedIndex==2;
            string kind=robotEditors.SelectedIndex==1?"tcp":"workpiece";
            robotCopyTarget.Content=editing?kind=="tcp"?"复制工具 TCP":"复制工件位姿":"复制所选值";
            robotCopyTarget.IsEnabled=robotReady&&!robotBusy&&!robotDirty&&robotPreview!=null&&
                (!editing||Numbers(Json.Value(robotPreview,kind)).Length==7);
        }

        void RefreshRobotReadback() {
            if(robotReadback==null)return;
            var real=Json.Value(controlLatestState,"pose_readback") as Dictionary<string,object>;
            bool fresh=controlConnected&&(DateTime.UtcNow-controlLastSample).TotalSeconds<=3;
            var values=fresh?Numbers(Json.Value(real,"xyzrxyz")):new double[0];
            string error=fresh?Json.Str(controlLatestState,"pose_readback_error"):"";
            string text=values.Length==6?
                "实机 TCP · "+Json.Str(real,"frame")+" · mm / °   "+RobotValueCodec.Line(values):
                "实机 TCP · "+(error.Length>0?error:fresh?"当前控制器尚无 TCP 读回":"未连接或读回过期");
            if(robotReadback.Text!=text)robotReadback.Text=text;
        }
    }
}
