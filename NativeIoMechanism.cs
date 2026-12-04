using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace MechMindExportTool {
internal static class IoMechanismPosition {
    // One end must be confirmed and the opposite end must be inactive.
    public static int? Read(IDictionary<string,int> bits,int home,int end){
        if(home==end)return null;
        return ReadRules(bits,new Dictionary<int,int>{{home,1}},new Dictionary<int,int>{{end,1}});
    }
    public static int? ReadRules(IDictionary<string,int> bits,IDictionary<int,int> home,IDictionary<int,int> end){
        if(bits==null||home.Count==0||end.Count==0)return null;
        foreach(int port in home.Keys.Concat(end.Keys)){
            int bit;
            if(!bits.TryGetValue("DI:"+port,out bit)||(bit!=0&&bit!=1))return null;
        }
        bool a=home.All(pair=>bits["DI:"+pair.Key]==pair.Value);
        bool b=end.All(pair=>bits["DI:"+pair.Key]==pair.Value);
        return a==b?(int?)null:b?1:0;
    }
    public static Dictionary<int,int> Parse(string text){
        var rules=new Dictionary<int,int>();
        foreach(string raw in Regex.Split(text??"",@"[，,；;\s]+")){
            if(raw.Length==0)continue;
            var match=Regex.Match(raw,@"^(?:DI)?(\d+)(?:=([01]))?$",RegexOptions.IgnoreCase);
            int port;
            if(!match.Success||!int.TryParse(match.Groups[1].Value,out port)||rules.ContainsKey(port))
                throw new FormatException("DI 请写成 12 或 DI12=0，多个条件用逗号隔开。");
            rules.Add(port,match.Groups[2].Value=="0"?0:1);
        }
        return rules;
    }
}

public partial class Tool {
    Window ioMechanismWindow;
    FrameworkElement ioMechanismContent;
    sealed class IoMechanismBinding {
        public string Model="",Unit="mm",Digest="",LinkId="",LinkOutputs="",ReturnId="",ReturnOutputs="";
        public int Face=-1,Axis=1,HomeDi=-1,EndDi=-1;
        public double Angle=-85,Timeout=5;
        public string HomeRule="",EndRule="";
        public Dictionary<int,int> HomeConditions=new Dictionary<int,int>(),EndConditions=new Dictionary<int,int>();
        public double[] Pivot=new[]{-130.0,0,80.0};
        public bool FlipOutputs;
    }
    sealed class IoMechanismStation {
        public int Index,Simulated;
        public readonly IoMechanismFaceDraft Draft=new IoMechanismFaceDraft();
        public int Face{get{return Draft.Face;}}
        public int? Measured;
        public string DraftModel="",DraftUnit="mm",DraftDigest="";
        public IoMechanismBinding Binding;
        public GzcSurfaceGeometry Mesh;
        public MeshGeometry3D Original;
        public readonly HashSet<int> Picked=new HashSet<int>();
        public Model3DGroup Group;
        public GeometryModel3D Base,Model,Surface;
        public AxisAngleRotation3D Rotation;
        public RotateTransform3D Hinge;
        public readonly TextBlock Label=new TextBlock{IsHitTestVisible=false,Padding=new Thickness(6,2,6,2)};
    }

    string IoMechanismFile(string context){
        // A different station or numbering map gets its own binding.
        string key;
        using(var hash=System.Security.Cryptography.SHA256.Create())
            key=BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(context))).Replace("-","");
        return Path.Combine(settingsFolder,"io_mechanism",key+".json");
    }

    IoMechanismBinding ReadIoMechanism(string file){
        if(!File.Exists(file))return new IoMechanismBinding();
        var row=Json.Read(File.ReadAllText(file,Encoding.UTF8));
        var pivot=Numbers(Json.Value(row,"pivot"));
        var binding=new IoMechanismBinding{
            Model=Json.Str(row,"model"),Unit=Json.Str(row,"unit","mm"),Digest=Json.Str(row,"digest"),
            LinkId=Json.Str(row,"link_id"),LinkOutputs=Json.Str(row,"link_outputs"),
            ReturnId=Json.Str(row,"return_id"),ReturnOutputs=Json.Str(row,"return_outputs"),
            Face=(int)Json.Num(row,"face",-1),Axis=(int)Json.Num(row,"axis",1),
            HomeDi=(int)Json.Num(row,"home_di",-1),EndDi=(int)Json.Num(row,"end_di",-1),
            Angle=Json.Num(row,"angle",-85),Timeout=Json.Num(row,"timeout",5),
            Pivot=pivot.Length==3?pivot:new[]{-130.0,0,80.0},FlipOutputs=Json.Bool(row,"flip_outputs"),
            HomeRule=Json.Str(row,"home_rule"),EndRule=Json.Str(row,"end_rule")
        };
        if(binding.HomeRule.Length==0&&binding.HomeDi>=0)binding.HomeRule=binding.HomeDi.ToString(SI);
        if(binding.EndRule.Length==0&&binding.EndDi>=0)binding.EndRule=binding.EndDi.ToString(SI);
        binding.HomeConditions=IoMechanismPosition.Parse(binding.HomeRule);
        binding.EndConditions=IoMechanismPosition.Parse(binding.EndRule);
        return binding;
    }

    static string IoMechanismOutputs(GzcIoLink link){
        return string.Join(";",link.outputs.OrderBy(s=>s.port).Select(s=>s.port+":"+s.value));
    }

    static double IoMechanismNumber(string text,string label){
        double value;
        if(!Double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out value)&&
           !Double.TryParse(text,NumberStyles.Float,CultureInfo.CurrentCulture,out value))
            throw new FormatException(label+"须为数字。");
        if(Double.IsInfinity(value)||Double.IsNaN(value))throw new FormatException(label+"须为有限数字。");
        return value;
    }

    void ShowIoMechanism(){
        if(ioMechanismWindow==null)CreateIoMechanismWindow();
        if(!ioMechanismWindow.IsVisible)ioMechanismWindow.Show();
        else ioMechanismWindow.Activate();
    }

    void CreateIoMechanismWindow(){
        RequireApplicationAccess();
        string context=IoLinkContext,fileBase=IoMechanismFile(context);
        Func<int,string> fileFor=index=>index==0?fileBase:Path.Combine(Path.GetDirectoryName(fileBase),
            Path.GetFileNameWithoutExtension(fileBase)+"-"+(index+1)+".json");
        var content=new Grid{Margin=new Thickness(20)};
        content.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        content.RowDefinitions.Add(new RowDefinition());
        content.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        var header=new DockPanel();
        var modes=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        DockPanel.SetDock(modes,Dock.Right);header.Children.Add(modes);
        var simulation=new RadioButton{Content="仿真",IsChecked=true,Margin=new Thickness(0,5,16,6)};
        var live=new RadioButton{Content="实机",Margin=new Thickness(0,5,0,6)};
        modes.Children.Add(simulation);modes.Children.Add(live);
        var title=SLText("三维联动",true);title.FontSize=22;header.Children.Add(title);content.Children.Add(header);
        title.Background=Brushes.Transparent;
        SetWorkspacePaneGrip("io_mechanism",title,true);

        var body=new Grid();Grid.SetRow(body,1);content.Children.Add(body);
        body.ColumnDefinitions.Add(new ColumnDefinition{MinWidth=280});
        body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(8)});
        body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(318),MinWidth=240});
        var stage=new Grid{Name="IoMechanismStage",Focusable=true,AllowDrop=true,Background=GzcTheme.Brush("Background","#DCE8F4"),ClipToBounds=true};
        System.Windows.Automation.AutomationProperties.SetName(stage,"机构预览 · 空格试动");
        body.Children.Add(stage);
        var splitter=new GridSplitter{Width=8,HorizontalAlignment=HorizontalAlignment.Stretch,ResizeDirection=GridResizeDirection.Columns};
        Grid.SetColumn(splitter,1);body.Children.Add(splitter);
        var inspector=new StackPanel{Margin=new Thickness(8,0,0,0)};
        var scroll=new ScrollViewer{Content=inspector,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        Grid.SetColumn(scroll,2);body.Children.Add(scroll);
        var modelName=SLText("翻转台 1 · 示例",true);inspector.Children.Add(modelName);
        var position=SLText("仿真 · 复位端",true);inspector.Children.Add(position);
        var signals=SLText("");inspector.Children.Add(signals);
        var nextOutputs=SLText("");nextOutputs.Visibility=Visibility.Collapsed;inspector.Children.Add(nextOutputs);
        var settings=new StackPanel();
        var editor=new Expander{Header="模型与信号绑定",Content=settings,IsExpanded=true};
        inspector.Children.Add(editor);
        var status=SLText("导入机构 STL，点选活动面，再拖入联动模块。",true);status.Margin=new Thickness(0,8,0,0);
        status.TextWrapping=TextWrapping.Wrap;Grid.SetRow(status,2);content.Children.Add(status);
        System.Windows.Automation.AutomationProperties.SetName(status,"三维联动状态");

        var camera=new PerspectiveCamera{FieldOfView=45};
        var view=new Viewport3D{Camera=camera};stage.Children.Add(view);
        var scene=new Model3DGroup();
        scene.Children.Add(new AmbientLight(Color.FromRgb(165,176,188)));
        scene.Children.Add(new DirectionalLight(Colors.White,new Vector3D(-1,2,-3)));
        view.Children.Add(new ModelVisual3D{Content=scene});
        var orbit=new GzcOrbitController(camera);
        orbit.SyncLegacy(-78,57,new Point3D(0,0,.08),1.95);
        orbit.Bind(stage,()=>{},null,GzcSurfacePickGesture.DragThreshold);
        var stationary=BuildVizMesh(new Dictionary<string,object>{
            {"half_lengths",new[]{.18,.125,.025}},{"pose",new[]{0.0,0,.02,1,0,0,0}},{"color","#576D86"}});
        var demonstrator=BuildVizMesh(new Dictionary<string,object>{
            {"half_lengths",new[]{.13,.092,.014}},{"pose",new[]{0.0,0,.08,1,0,0,0}},{"color","#2774CE"}});
        var demoPart=((MeshGeometry3D)demonstrator.Geometry).Clone();
        for(int i=0;i<demoPart.Positions.Count;i++)demoPart.Positions[i]=demonstrator.Transform.Transform(demoPart.Positions[i]);
        demoPart.Freeze();
        var slots=new IoMechanismStation[4];
        var tint=new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(78,211,204)));
        for(int i=0;i<slots.Length;i++){
            var saved=ReadIoMechanism(fileFor(i));
            var slot=new IoMechanismStation{Index=i,Binding=saved,DraftModel=saved.Model,DraftUnit=saved.Unit,
                Rotation=new AxisAngleRotation3D(new Vector3D(0,1,0),0),Group=new Model3DGroup(),Base=stationary.Clone()};
            slot.Draft.Reset(-1,saved.LinkId);
            slot.Hinge=new RotateTransform3D(slot.Rotation);
            slot.Model=new GeometryModel3D(demoPart,demonstrator.Material){BackMaterial=demonstrator.Material,Transform=slot.Hinge};
            slot.Surface=new GeometryModel3D{Transform=slot.Hinge,Material=tint,BackMaterial=tint};
            slot.Group.Children.Add(slot.Base);slot.Group.Children.Add(slot.Model);slot.Group.Children.Add(slot.Surface);
            slot.Label.Foreground=Brushes.White;slot.Label.Background=new SolidColorBrush(Color.FromArgb(225,19,44,69));
            slot.Label.HorizontalAlignment=HorizontalAlignment.Left;slot.Label.VerticalAlignment=VerticalAlignment.Top;
            slot.Label.Text="翻转台 "+(i+1);
            stage.Children.Add(slot.Label);
            scene.Children.Add(slot.Group);
            slots[i]=slot;
        }
        var selected=slots[0];
        var binding=selected.Binding;
        Action refreshEditor=null;
        var cancel=new CancellationTokenSource();
        bool closed=false,loading=false;
        GzcIoLink pending=null,trial=null;IoMechanismStation pendingSlot=null;int expected=0;bool outputsConfirmed=false;
        DiCapture trialCapture=null;
        bool trialSucceeded=false;
        var stopwatch=System.Diagnostics.Stopwatch.StartNew();double deadline=0;

        Action<IoMechanismStation,int> showEndpoint=(slot,value)=>{
            slot.Rotation.BeginAnimation(AxisAngleRotation3D.AngleProperty,null);
            slot.Rotation.Angle=value==0?0:slot.Binding.Angle;
        };
        Action<IoMechanismStation> applyHinge=slot=>{
            var setting=slot.Binding;
            slot.Rotation.Axis=new[]{new Vector3D(1,0,0),new Vector3D(0,1,0),new Vector3D(0,0,1)}[Math.Max(0,Math.Min(2,setting.Axis))];
            slot.Hinge.CenterX=setting.Pivot[0]*.001;slot.Hinge.CenterY=setting.Pivot[1]*.001;slot.Hinge.CenterZ=setting.Pivot[2]*.001;
            showEndpoint(slot,simulation.IsChecked==true?slot.Simulated:slot.Measured.GetValueOrDefault());
        };
        Action placeLabels=()=>{
            double width=stage.ActualWidth,height=stage.ActualHeight;
            if(width<=1||height<=1)return;
            camera.NearPlaneDistance=Math.Max(.001,orbit.Distance*.025);
            camera.FarPlaneDistance=Math.Max(camera.NearPlaneDistance+1,orbit.Distance*7);
            double projection=width/(2*Math.Tan(camera.FieldOfView*Math.PI/360));
            foreach(var slot in slots){
                var bounds=slot.Group.Transform.TransformBounds((slot.Original??demoPart).Bounds);
                var point=new Point3D(bounds.X+bounds.SizeX/2,bounds.Y+bounds.SizeY/2,bounds.Z+bounds.SizeZ+.035);
                var delta=point-camera.Position;
                double depth=Vector3D.DotProduct(delta,-orbit.Back);
                if(depth<=camera.NearPlaneDistance){slot.Label.Visibility=Visibility.Collapsed;continue;}
                slot.Label.Visibility=Visibility.Visible;
                slot.Label.Margin=new Thickness(Math.Max(0,width/2+Vector3D.DotProduct(delta,orbit.Right)*projection/depth-30),
                    Math.Max(0,height/2-Vector3D.DotProduct(delta,orbit.Up)*projection/depth-20),0,0);
            }
        };
        Action fit=()=>{
            double spacing=Math.Max(.55,slots.Max(slot=>{
                var size=(slot.Original??(MeshGeometry3D)slot.Model.Geometry).Bounds;
                return Math.Max(size.SizeX,size.SizeY)*1.6;
            }));
            var all=Rect3D.Empty;
            foreach(var slot in slots){
                var geometry=(slot.Original??(MeshGeometry3D)slot.Model.Geometry).Bounds;
                slot.Group.Transform=new TranslateTransform3D((slot.Index%2-.5)*spacing-geometry.X-geometry.SizeX/2,
                    (slot.Index/2-.5)*spacing-geometry.Y-geometry.SizeY/2,slot.Mesh==null?0:-geometry.Z);
                all.Union(slot.Group.Bounds);
            }
            orbit.Center=new Point3D(all.X+all.SizeX/2,all.Y+all.SizeY/2,all.Z+all.SizeZ/2);
            orbit.Distance=GzcOrbitController.FitDistance(all,stage.RenderSize,camera.FieldOfView)*1.12;
            orbit.Apply(true);
        };
        orbit.Changed+=placeLabels;stage.SizeChanged+=(s,e)=>placeLabels();
        Action<IoMechanismStation> renderFace=slot=>{
            int index=slot.Face;
            slot.Picked.Clear();slot.Surface.Geometry=null;
            if(slot.Mesh==null)return;
            if(index<0){
                slot.Model.Geometry=slot.Original;
                slot.Group.Children.Remove(slot.Base);
                return;
            }
            var moving=slot.Mesh.ConnectedPart(index);
            var result=slot.Mesh.Select(index,new Point3D(),true,.05,.5);
            slot.Picked.UnionWith(result.Faces.Where(moving.Contains));
            var source=slot.Original;
            var movable=new MeshGeometry3D{Positions=source.Positions};
            var fixedMesh=new MeshGeometry3D{Positions=source.Positions};
            for(int face=0;face<slot.Mesh.Triangles.Length/3;face++){
                var target=moving.Contains(face)?movable.TriangleIndices:fixedMesh.TriangleIndices;
                for(int corner=0;corner<3;corner++)target.Add(slot.Mesh.Triangles[face*3+corner]);
            }
            movable.Freeze();fixedMesh.Freeze();
            slot.Model.Geometry=movable;
            slot.Base.Geometry=fixedMesh;
            slot.Base.Transform=Transform3D.Identity;
            if(fixedMesh.TriangleIndices.Count>0&&!slot.Group.Children.Contains(slot.Base))slot.Group.Children.Insert(0,slot.Base);
            else if(fixedMesh.TriangleIndices.Count==0)slot.Group.Children.Remove(slot.Base);
            double lift=Math.Max(1e-7,source.Bounds.SizeX*.00035);
            var highlighted=new MeshGeometry3D();
            foreach(int face in slot.Picked){
                for(int corner=0;corner<3;corner++){
                    highlighted.TriangleIndices.Add(highlighted.Positions.Count);
                    highlighted.Positions.Add(slot.Mesh.Vertices[slot.Mesh.Triangles[face*3+corner]]+result.Normal*lift);
                }
            }
            highlighted.Freeze();slot.Surface.Geometry=highlighted;
        };
        var meshCache=new Dictionary<string,Tuple<MeshGeometry3D,GzcSurfaceGeometry,string>>(StringComparer.OrdinalIgnoreCase);
        Func<IoMechanismStation,string,string,int,bool,Task<string>> loadModel=async (slot,path,unit,face,reuse)=>{
            loading=true;status.Text="正在读取机构 STL…";
            try{
                string key=path+"|"+unit;
                Tuple<MeshGeometry3D,GzcSurfaceGeometry,string> prepared;
                if(!reuse||!meshCache.TryGetValue(key,out prepared)){
                    var data=await SurfaceData(new Dictionary<string,object>{{"path",path},{"unit",unit}},cancel.Token);
                    prepared=await Task.Run(()=>{
                        var values=Numbers(Json.Value(data,"vertices"));
                        var triangles=Numbers(Json.Value(data,"triangles")).Select(x=>(int)x).ToArray();
                        var points=Enumerable.Range(0,values.Length/3).Select(i=>new Point3D(values[i*3],values[i*3+1],values[i*3+2])).ToArray();
                        var geometry=new MeshGeometry3D{Positions=new Point3DCollection(points),TriangleIndices=new Int32Collection(triangles)};
                        geometry.Freeze();
                        return Tuple.Create(geometry,new GzcSurfaceGeometry(points,triangles),Json.Str(data,"source_sha256"));
                    },cancel.Token);
                    if(reuse)meshCache[key]=prepared;
                }
                if(closed)return "";
                slot.Mesh=prepared.Item2;slot.Original=prepared.Item1;slot.Model.Geometry=prepared.Item1;
                slot.Group.Children.Remove(slot.Base);
                slot.DraftModel=path;slot.DraftUnit=unit;slot.DraftDigest=prepared.Item3;
                slot.Draft.Reset(face,slot.Draft.LinkId);
                renderFace(slot);fit();
                status.Text=face>=0?"已载入绑定。":"点一下活动件表面作为触发面。";
                return prepared.Item3;
            }finally{loading=false;}
        };

        var unitPick=new ComboBox{ItemsSource=new[]{"mm","m"},SelectedItem=binding.Unit};
        var modelTools=new DockPanel();DockPanel.SetDock(unitPick,Dock.Right);modelTools.Children.Add(unitPick);settings.Children.Add(modelTools);
        Action<IoMechanismStation> shareGeometry=source=>{
            foreach(var slot in slots.Where(item=>item!=source&&item.DraftModel.Length==0)){
                slot.DraftModel=source.DraftModel;slot.DraftUnit=source.DraftUnit;slot.DraftDigest=source.DraftDigest;
                slot.Original=source.Original;slot.Mesh=source.Mesh;
                slot.Draft.Reset(-1,slot.Draft.LinkId);
                renderFace(slot);
            }
            fit();
        };
        var import=SLButton("导入机构 STL",async ()=>{
            if(loading||pending!=null)return;
            string path=PickFile("机构 STL|*.stl",false);
            if(path==null)return;
            try{
                string unit=Convert.ToString(unitPick.SelectedItem);
                await loadModel(selected,path,unit,-1,false);
                if(!closed){
                    shareGeometry(selected);
                    modelName.Text="翻转台 "+(selected.Index+1)+" · "+Path.GetFileName(selected.DraftModel);
                    refreshEditor();
                    status.Text="点选机构的活动面，再把联动模块拖到高亮区。";
                }
            }catch(Exception e){if(!closed)status.Text=e.GetBaseException().Message;}
        });modelTools.Children.Add(import);
        var candidates=ioLinks.Where(link=>link.context==context).ToArray();
        var moduleChoice=new ComboBox{ItemsSource=candidates,DisplayMemberPath="name",
            SelectedValuePath="id",SelectedIndex=candidates.Length==0?-1:0,Margin=new Thickness(0,0,0,6)};
        System.Windows.Automation.AutomationProperties.SetName(moduleChoice,"待测试或拖放的联动模块");
        var modulePanel=new StackPanel{Margin=new Thickness(0,4,0,6)};
        modulePanel.Children.Add(SLText("联动模块",true));modulePanel.Children.Add(moduleChoice);
        var moduleActions=new WrapPanel();
        modulePanel.Children.Add(moduleActions);
        var moduleCheck=SLText(candidates.Length==0?"当前 IO 来源下还没有联动模块。":"",false);
        modulePanel.Children.Add(moduleCheck);
        inspector.Children.Insert(inspector.Children.IndexOf(editor),SLCard(modulePanel));
        var faceState=SLText("",true);inspector.Children.Add(faceState);
        var faceActions=new WrapPanel();inspector.Children.Add(faceActions);
        var sameGroup=new GzcIoLink{id="",name="同组反向"};
        var returnChoice=new ComboBox{ItemsSource=(new[]{sameGroup}).Concat(candidates).ToArray(),DisplayMemberPath="name",
            SelectedValuePath="id",SelectedValue=binding.ReturnId,Margin=new Thickness(0,0,0,6)};
        settings.Children.Add(SLText("复位 · 已有 DO 联动"));settings.Children.Add(returnChoice);
        var flip=new CheckBox{Content="联动首次值对应复位",IsChecked=binding.FlipOutputs,Margin=new Thickness(0,3,0,6)};
        settings.Children.Add(flip);
        returnChoice.SelectionChanged+=(s,e)=>flip.Visibility=Convert.ToString(returnChoice.SelectedValue).Length==0?Visibility.Visible:Visibility.Collapsed;
        var feedback=new UniformGrid{Columns=2};settings.Children.Add(feedback);
        var homeCell=new StackPanel{Margin=new Thickness(0,0,6,0)};feedback.Children.Add(homeCell);
        var endCell=new StackPanel();feedback.Children.Add(endCell);
        var homeDi=SLField(homeCell,"复位到位 DI",binding.HomeRule);
        var endDi=SLField(endCell,"翻转到位 DI",binding.EndRule);
        homeDi.ToolTip=endDi.ToolTip="可填多个条件，例如 12, DI14=0。全部满足才算到位。";
        var advanced=new StackPanel();settings.Children.Add(new Expander{Header="转轴与行程",Content=advanced});
        var axes=new ComboBox{ItemsSource=new[]{"X","Y","Z"},SelectedIndex=binding.Axis,Margin=new Thickness(0,0,0,6)};
        advanced.Children.Add(SLText("转轴"));advanced.Children.Add(axes);
        var pivotRow=new UniformGrid{Columns=3};advanced.Children.Add(pivotRow);
        var pivotFields=new TextBox[3];
        for(int i=0;i<3;i++){
            var cell=new StackPanel{Margin=new Thickness(0,0,5,0)};pivotRow.Children.Add(cell);
            pivotFields[i]=SLField(cell,new[]{"轴点 X mm","轴点 Y mm","轴点 Z mm"}[i],binding.Pivot[i].ToString(SI));
        }
        var angle=SLField(advanced,"翻转角度 °",binding.Angle.ToString(SI));
        var timeout=SLField(advanced,"到位等待秒数",binding.Timeout.ToString(SI));
        bool filling=false;
        Action refreshFace=null;
        var undoFace=SLButton("撤回上一步",()=>{
            if(loading||pending!=null||simulation.IsChecked!=true||!selected.Draft.Undo())return;
            renderFace(selected);
            refreshFace();
            status.Text="已撤回上一次选面、绑定或解除。";
        });
        var changeFace=SLButton("更换绑定面",()=>{
            if(loading||pending!=null||simulation.IsChecked!=true||selected.Mesh==null)return;
            editor.IsExpanded=true;
            status.Text="请点选新的活动面。联动模块和参数会保留，应用后生效。";
            stage.Focus();
        });
        var detach=SLButton("解除绑定",()=>{
            if(loading||pending!=null||simulation.IsChecked!=true)return;
            selected.Draft.Detach();
            refreshFace();
            status.Text="已解除草稿中的模块绑定。应用后生效。";
        });
        faceActions.Children.Add(changeFace);faceActions.Children.Add(undoFace);faceActions.Children.Add(detach);
        refreshFace=()=>{
            string linkId=selected.Draft.LinkId;
            var assigned=candidates.FirstOrDefault(link=>link.id==linkId);
            faceState.Text=(selected.Face<0?"未选活动面":"已选活动面")+" · "+
                (assigned==null?(linkId.Length==0?"未绑定模块":"原模块不可用"):assigned.name);
            changeFace.IsEnabled=selected.Mesh!=null&&selected.Face>=0;
            undoFace.IsEnabled=selected.Draft.CanUndo;
            detach.IsEnabled=linkId.Length>0;
            faceActions.IsEnabled=simulation.IsChecked==true;
        };
        refreshEditor=()=>{
            filling=true;
            modelName.Text="翻转台 "+(selected.Index+1)+(selected.Mesh==null?" · 示例":" · "+Path.GetFileName(selected.DraftModel));
            unitPick.SelectedItem=selected.DraftUnit;
            if(selected.Draft.LinkId.Length>0&&candidates.Any(link=>link.id==selected.Draft.LinkId))
                moduleChoice.SelectedValue=selected.Draft.LinkId;
            returnChoice.SelectedValue=binding.ReturnId;
            flip.IsChecked=binding.FlipOutputs;
            homeDi.Text=binding.HomeRule;
            endDi.Text=binding.EndRule;
            axes.SelectedIndex=Math.Max(0,Math.Min(2,binding.Axis));
            for(int i=0;i<3;i++)pivotFields[i].Text=binding.Pivot[i].ToString(SI);
            angle.Text=binding.Angle.ToString(SI);timeout.Text=binding.Timeout.ToString(SI);
            position.Text=simulation.IsChecked==true?"仿真 · "+(selected.Simulated==1?"翻转端":"复位端"):"实机 · 读取到位 DI";
            refreshFace();
            filling=false;
        };
        Action<IoMechanismStation> choose=slot=>{
            if(slot==selected)return;
            selected=slot;binding=slot.Binding;refreshEditor();
        };
        unitPick.SelectionChanged+=async (s,e)=>{
            string unit=Convert.ToString(unitPick.SelectedItem);
            if(filling||loading||selected.DraftModel.Length==0||unit==selected.DraftUnit)return;
            try{
                await loadModel(selected,selected.DraftModel,unit,selected.Face,false);
                if(!closed)status.Text="已按新单位加载 · 核对转轴后应用绑定。";
            }catch(Exception error){if(!closed)status.Text=error.GetBaseException().Message;}
        };
        var save=SLButton("应用绑定",()=>{
            try{
                if(loading||pending!=null||trial!=null)throw new Exception("请等待当前操作结束。");
                if(context!=IoLinkContext)throw new Exception("工作站已切换，请重新打开三维联动。");
                if(selected.DraftModel.Length>0&&selected.Face<0)throw new Exception("请点一下活动件的触发面。");
                if(selected.DraftModel.Length>0&&selected.DraftUnit!=Convert.ToString(unitPick.SelectedItem))throw new Exception("STL 单位已改变，请核对活动件。");
                var link=ioLinks.FirstOrDefault(item=>item.id==selected.Draft.LinkId&&item.context==context);
                if(selected.Draft.LinkId.Length>0&&(link==null||!candidates.Contains(link)))
                    throw new Exception("所选联动模块已修改或删除，请重新打开窗口并绑定。");
                var returnLink=link==null?null:returnChoice.SelectedItem as GzcIoLink;
                if(returnLink==sameGroup)returnLink=null;
                if(returnLink!=null&&(link==null||returnLink==link))throw new Exception("请选择翻转联动，复位另选一组或使用同组反向。");
                var homeConditions=IoMechanismPosition.Parse(homeDi.Text);
                var endConditions=IoMechanismPosition.Parse(endDi.Text);
                if(link!=null&&(homeConditions.All(pair=>endConditions.ContainsKey(pair.Key)&&endConditions[pair.Key]==pair.Value)||
                   endConditions.All(pair=>homeConditions.ContainsKey(pair.Key)&&homeConditions[pair.Key]==pair.Value)))
                    throw new Exception("请分别填写能区分复位和翻转的到位条件。");
                double degrees=IoMechanismNumber(angle.Text,"翻转角度"),seconds=IoMechanismNumber(timeout.Text,"到位等待");
                if(Math.Abs(degrees)<.01||Math.Abs(degrees)>360||seconds<.1||seconds>120)
                    throw new Exception("翻转角度须非零且不超过 360°，到位等待为 0.1～120 秒。");
                var next=new IoMechanismBinding{Model=selected.DraftModel,Digest=selected.DraftDigest,Unit=selected.DraftUnit,
                    Face=selected.Face,Axis=axes.SelectedIndex,Angle=degrees,Timeout=seconds,
                    Pivot=pivotFields.Select(field=>IoMechanismNumber(field.Text,"轴点")).ToArray(),
                    HomeRule=homeDi.Text.Trim(),EndRule=endDi.Text.Trim(),HomeConditions=homeConditions,EndConditions=endConditions,
                    LinkId=link==null?"":link.id,LinkOutputs=link==null?"":IoMechanismOutputs(link),FlipOutputs=flip.IsChecked==true,
                    ReturnId=returnLink==null?"":returnLink.id,ReturnOutputs=returnLink==null?"":IoMechanismOutputs(returnLink)};
                string filename=fileFor(selected.Index);
                Directory.CreateDirectory(Path.GetDirectoryName(filename));
                string temp=filename+"."+Guid.NewGuid().ToString("N")+".tmp";
                File.WriteAllText(temp,Json.Write(new{model=next.Model,unit=next.Unit,digest=next.Digest,face=next.Face,axis=next.Axis,
                    angle=next.Angle,timeout=next.Timeout,pivot=next.Pivot,home_rule=next.HomeRule,end_rule=next.EndRule,link_id=next.LinkId,
                    link_outputs=next.LinkOutputs,flip_outputs=next.FlipOutputs,return_id=next.ReturnId,return_outputs=next.ReturnOutputs}),new UTF8Encoding(false));
                if(File.Exists(filename))File.Replace(temp,filename,null);else File.Move(temp,filename);
                selected.Draft.Reset(next.Face,next.LinkId);
                binding=selected.Binding=next;selected.Simulated=0;applyHinge(selected);editor.IsExpanded=false;refreshEditor();
                status.Text="绑定已应用 · 点击触发面试动。";
            }catch(Exception e){status.Text=e.GetBaseException().Message;}
        },true);settings.Children.Add(save);

        Func<IoMechanismStation,int,GzcIoLink> activeLink=(slot,destination)=>{
            var config=slot.Binding;
            if(loading||config.Model.Length==0||slot.Mesh==null||slot.Face!=config.Face||slot.Face<0||slot.Draft.LinkId!=config.LinkId||
               slot.DraftModel!=config.Model||slot.DraftDigest!=config.Digest||slot.DraftUnit!=config.Unit||
               context!=IoLinkContext||!IoOverviewHasCurrentRoute())return null;
            bool other=destination==0&&config.ReturnId.Length>0;
            string id=other?config.ReturnId:config.LinkId,output=other?config.ReturnOutputs:config.LinkOutputs;
            return ioLinks.FirstOrDefault(link=>link.id==id&&link.context==context&&IoMechanismOutputs(link)==output);
        };
        Func<Dictionary<string,int>> feedbackBits=()=>connected&&ioHealthy&&panelSnapshot!=null?SnapshotBits(panelSnapshot):null;
        Func<IoMechanismStation,int,bool> reverse=(slot,destination)=>slot.Binding.ReturnId.Length==0&&slot.Binding.FlipOutputs==(destination==1);
        Action<string> fail=message=>{
            pending=null;pendingSlot=null;outputsConfirmed=false;
            status.Text=message;
        };
        Action<GzcIoLink,bool,string> completed=(link,success,reason)=>{
            if(link==trial){
                trialSucceeded=success;
                moduleCheck.Text=success?"实机测试 · DO 已读回，正在记录本轮 DI。":"实机测试失败 · "+reason;
                if(!success){trial=null;trialCapture=null;}
            }
            if(link!=pending)return;
            if(!success){fail("DO 写出未确认 · "+reason);return;}
            outputsConfirmed=true;status.Text="DO 已写出 · 等待 "+(expected==1?"翻转":"复位")+"到位 DI。";
        };
        IoLinkCompleted+=completed;
        var refresh=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(180)};
        refresh.Tick+=(s,e)=>{
            if(trial!=null&&trialCapture!=null&&trialSucceeded){
                bool same=ioLinkDisplayCapture==trialCapture&&trialCapture.SourceContext==MobileContext();
                var bitsNow=(same?feedbackBits():null)??new Dictionary<string,int>();
                moduleCheck.Text="实机测试 · "+(same?ioLinkObservationState:"本轮观察已结束")+
                    "\n"+trialCapture.Format(bitsNow,false,DiLabel);
                if(!same||!ioLinkObserving){trial=null;trialCapture=null;}
            }
            if(!live.IsChecked.GetValueOrDefault())return;
            var bits=feedbackBits();
            var endpoint=IoMechanismPosition.ReadRules(bits,binding.HomeConditions,binding.EndConditions);
            Func<KeyValuePair<int,int>,string> diText=condition=>{
                int bit;
                return "DI"+condition.Key+"="+(bits!=null&&bits.TryGetValue("DI:"+condition.Key,out bit)?bit.ToString():"—");
            };
            signals.Text="复位 "+string.Join(" · ",binding.HomeConditions.Select(diText))+"\n翻转 "+string.Join(" · ",binding.EndConditions.Select(diText));
            int? destination=pending==null?(endpoint.HasValue?(int?)(1-endpoint.Value):null):expected;
            var command=destination.HasValue?activeLink(selected,destination.Value):null;
            nextOutputs.Visibility=command==null?Visibility.Collapsed:Visibility.Visible;
            if(command!=null)nextOutputs.Text=(pending==null?"下次":"本轮")+(destination==1?"翻转":"复位")+" · "+
                string.Join(" · ",command.Targets(reverse(selected,destination.Value)).Select(signal=>"DO"+signal.port+"="+signal.value));
            bool armed=manualArmed&&manualClock.Elapsed.TotalSeconds<manualDeadline;
            position.Text="实机 · "+(endpoint==1?"翻转到位":endpoint==0?"复位到位":"位置未确认")+" · "+(armed?"已使能":"未使能");
            if(pending!=null){
                if(activeLink(pendingSlot,expected)!=pending||bits==null){fail("读回中断 · 请核对现场机构位置。");return;}
                if(outputsConfirmed&&endpoint==expected){
                    pendingSlot.Measured=endpoint;showEndpoint(pendingSlot,expected);pending=null;pendingSlot=null;outputsConfirmed=false;
                    status.Text=(expected==1?"翻转":"复位")+"到位 · 已收到 DI。";return;
                }
                if(stopwatch.Elapsed.TotalSeconds>=deadline)fail((outputsConfirmed?"等待到位 DI 超时":"等待 DO 写出确认超时")+" · 请检查 IO 联动记录。");
            }
            foreach(var slot in slots){
                if(slot==pendingSlot||activeLink(slot,1)==null)continue;
                var actual=IoMechanismPosition.ReadRules(bits,slot.Binding.HomeConditions,slot.Binding.EndConditions);
                if(actual.HasValue&&actual!=slot.Measured){slot.Measured=actual;showEndpoint(slot,actual.Value);}
            }
        };
        Func<GzcIoLink> checkedModule=()=>{
            var module=moduleChoice.SelectedItem as GzcIoLink;
            if(module==null||!ioLinks.Contains(module)||context!=IoLinkContext)
                throw new InvalidOperationException("当前模块或工站已变化，请重新选择联动模块。");
            module.Validate();
            return module;
        };
        Func<IEnumerable<Signal>,string> describeOutputs=targets=>
            string.Join(" · ",targets.Select(signal=>"DO"+signal.port+"="+signal.value));
        var testModule=SLButton("测试模块",()=>{
            try{
                if(trial!=null||ioLinkPending!=null)return;
                var module=checkedModule();
                var targets=module.Targets();
                string route;
                if(feedbackBits()==null)route="当前离线，未核对实际点位。";
                else{
                    IoLinkPlan(module,"mechanism_preview",targets);
                    route="当前 DO 映射和读回可用。";
                }
                moduleCheck.Text="本次目标 · "+describeOutputs(targets)+"\n"+
                    "反向目标 · "+describeOutputs(module.Targets(!module.reverse))+"\n"+route+" 检查过程中未写入 DO。";
                if(homeDi.Text.Trim().Length>0||endDi.Text.Trim().Length>0){
                    IoMechanismPosition.Parse(homeDi.Text);
                    IoMechanismPosition.Parse(endDi.Text);
                    moduleCheck.Text+="\n到位条件 · 复位 "+homeDi.Text.Trim()+" / 翻转 "+endDi.Text.Trim();
                }
            }catch(Exception error){moduleCheck.Text=error.GetBaseException().Message;}
        });
        var testHardware=SLButton("实机测试",()=>{
            try{
                if(trial!=null||pending!=null||loading||ioLinkPending!=null)return;
                var module=checkedModule();
                RequireExecution();
                var targets=module.Targets();
                IoLinkPlan(module,"mechanism_test_preview",targets);
                if(MessageBox.Show(Window.GetWindow(content),"将执行「"+module.name+"」："+describeOutputs(targets)+"。请确认现场允许试动。",
                    "确认实机测试",MessageBoxButton.OKCancel,MessageBoxImage.Warning)!=MessageBoxResult.OK)return;
                trial=module;trialSucceeded=false;
                ExecuteIoLink(module);
                trialCapture=ioLinkDisplayCapture;
                moduleCheck.Text="实机测试 · 等待 DO 读回。";
            }catch(Exception error){trial=null;trialCapture=null;moduleCheck.Text=error.GetBaseException().Message;}
        });
        moduleActions.Children.Add(testModule);moduleActions.Children.Add(testHardware);

        Func<Point,RayMeshGeometry3DHitTestResult> hitFace=point=>{
            RayMeshGeometry3DHitTestResult hit=null;
            VisualTreeHelper.HitTest(view,null,result=>{
                var candidate=result as RayMeshGeometry3DHitTestResult;
                if(candidate!=null&&slots.Any(slot=>candidate.ModelHit==slot.Model||candidate.ModelHit==slot.Base)&&
                   (hit==null||candidate.DistanceToRayOrigin<hit.DistanceToRayOrigin))hit=candidate;
                return HitTestResultBehavior.Continue;
            },new PointHitTestParameters(point));
            return hit;
        };
        Action<GzcIoLink> bindModule=module=>{
            if(!editor.IsExpanded||simulation.IsChecked!=true||loading||pending!=null||trial!=null||
               selected.Mesh==null||selected.Face<0)
                throw new InvalidOperationException("先在仿真模式点选活动面，再绑定联动模块。");
            if(module==null||module.context!=context||IoLinkContext!=context||!ioLinks.Contains(module))
                throw new InvalidOperationException("当前联动模块或工站已变化，请重新选择。");
            module.Validate();
            selected.Draft.Bind(selected.Face,module.id);
            refreshFace();
            status.Text="已放置「"+module.name+"」 · 确认后点「应用绑定」。";
        };
        const string moduleDragFormat="MechMind.Gzc.IoMechanism.Module";
        var dragHandle=SLButton("拖放模块",()=>{
            status.Text="按住「拖放模块」，拖到高亮的活动面。";
        });
        dragHandle.Cursor=Cursors.Hand;
        dragHandle.IsEnabled=candidates.Length>0;
        Point? dragOrigin=null;
        dragHandle.PreviewMouseLeftButtonDown+=(s,e)=>dragOrigin=e.GetPosition(dragHandle);
        dragHandle.PreviewMouseLeftButtonUp+=(s,e)=>dragOrigin=null;
        dragHandle.PreviewMouseMove+=(s,e)=>{
            if(e.LeftButton!=MouseButtonState.Pressed){dragOrigin=null;return;}
            if(!dragOrigin.HasValue)return;
            Vector movement=e.GetPosition(dragHandle)-dragOrigin.Value;
            if(Math.Abs(movement.X)<SystemParameters.MinimumHorizontalDragDistance&&
               Math.Abs(movement.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            dragOrigin=null;
            try{
                if(!editor.IsExpanded||simulation.IsChecked!=true||loading||pending!=null||trial!=null||selected.Face<0)
                    throw new InvalidOperationException("先点选活动面，再拖放模块。");
                var module=checkedModule();
                var payload=new DataObject(moduleDragFormat,module.id);
                if(DragDrop.DoDragDrop(dragHandle,payload,DragDropEffects.Link)==DragDropEffects.None)
                    status.Text="未放置模块。请拖到已高亮的活动面。";
            }catch(Exception error){status.Text=error.GetBaseException().Message;}
        };
        dragHandle.PreviewKeyDown+=(s,e)=>{
            if(e.Key!=Key.Enter&&e.Key!=Key.Space)return;
            e.Handled=true;
            if(e.IsRepeat)return;
            try{bindModule(checkedModule());}catch(Exception error){status.Text=error.GetBaseException().Message;}
        };
        moduleActions.Children.Add(dragHandle);
        Func<DragEventArgs,bool> overChosenFace=e=>{
            if(!e.Data.GetDataPresent(moduleDragFormat)||!editor.IsExpanded||simulation.IsChecked!=true||
               loading||pending!=null||trial!=null||selected.Picked.Count==0||context!=IoLinkContext)return false;
            var hit=hitFace(e.GetPosition(view));
            return hit!=null&&hit.ModelHit==selected.Model&&
                selected.Picked.Contains(selected.Mesh.FindFace(hit.VertexIndex1,hit.VertexIndex2,hit.VertexIndex3));
        };
        stage.PreviewDragOver+=(s,e)=>{
            e.Effects=overChosenFace(e)?DragDropEffects.Link:DragDropEffects.None;
            e.Handled=true;
        };
        stage.PreviewDrop+=(s,e)=>{
            e.Effects=DragDropEffects.None;e.Handled=true;
            if(!overChosenFace(e))return;
            try{
                var id=e.Data.GetData(moduleDragFormat) as string;
                bindModule(candidates.FirstOrDefault(module=>module.id==id));
                e.Effects=DragDropEffects.Link;
            }catch(Exception error){status.Text=error.GetBaseException().Message;}
        };

        var gesture=new GzcSurfacePickGesture();
        Action simulate=()=>{
            var rotation=selected.Rotation;
            double start=rotation.Angle;selected.Simulated=1-selected.Simulated;
            showEndpoint(selected,selected.Simulated);
            rotation.BeginAnimation(AxisAngleRotation3D.AngleProperty,new DoubleAnimation(start,rotation.Angle,TimeSpan.FromMilliseconds(430)){
                FillBehavior=FillBehavior.Stop,EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseInOut}});
            position.Text="仿真 · "+(selected.Simulated==1?"翻转":"复位")+"端";
            status.Text="翻转台 "+(selected.Index+1)+" · 点击触发面可"+(selected.Simulated==1?"复位。":"翻转。");
            placeLabels();
        };
        stage.PreviewKeyDown+=(s,e)=>{
            if(simulation.IsChecked!=true||editor.IsExpanded||loading)return;
            if(e.Key>=Key.D1&&e.Key<=Key.D4){choose(slots[e.Key-Key.D1]);e.Handled=true;return;}
            if(e.Key!=Key.Space||selected.Mesh!=null&&selected.Picked.Count==0)return;
            if(!e.IsRepeat)simulate();
            e.Handled=true;
        };
        stage.PreviewMouseLeftButtonDown+=(s,e)=>{
            bool control=GzcOrbitController.ControlHit(e.OriginalSource as DependencyObject,stage);
            gesture.Begin(e.GetPosition(stage),control);
            if(!control)stage.Focus();
        };
        stage.PreviewMouseMove+=(s,e)=>gesture.Move(e.GetPosition(stage));
        stage.PreviewMouseLeftButtonUp+=(s,e)=>{
            if(!gesture.End(e.GetPosition(stage),GzcOrbitController.ControlHit(e.OriginalSource as DependencyObject,stage))||
               loading||pending!=null||trial!=null)return;
            var hit=hitFace(e.GetPosition(view));
            if(hit==null)return;
            var clicked=slots.First(slot=>hit.ModelHit==slot.Model||hit.ModelHit==slot.Base);
            choose(clicked);
            if(hit.ModelHit!=clicked.Model&&!(editor.IsExpanded&&clicked.Mesh!=null))return;
            try{
                int face=selected.Mesh==null?-1:selected.Mesh.FindFace(hit.VertexIndex1,hit.VertexIndex2,hit.VertexIndex3);
                if(editor.IsExpanded){
                    if(selected.Mesh==null){status.Text="请为翻转台 "+(selected.Index+1)+" 导入机构 STL，随后点击活动件的触发面。";return;}
                    selected.Draft.Select(face);renderFace(selected);refreshFace();
                    status.Text=selected.Draft.LinkId.Length==0?"已选活动面 · 将模块拖到高亮区。":
                        "已选活动面 · 当前模块和参数已保留，确认后应用绑定。";
                    return;
                }
                if(selected.Mesh!=null&&!selected.Picked.Contains(face))return;
                if(simulation.IsChecked==true){
                    simulate();return;
                }
                RequireExecution();
                var endpoint=IoMechanismPosition.ReadRules(feedbackBits(),binding.HomeConditions,binding.EndConditions);
                if(!endpoint.HasValue)throw new Exception("两端到位 DI 未能确认起始位置。");
                expected=1-endpoint.Value;
                var link=activeLink(selected,expected);
                if(link==null)throw new Exception("当前方向的联动或设备映射未绑定，请先核对。");
                pending=link;pendingSlot=selected;outputsConfirmed=false;deadline=stopwatch.Elapsed.TotalSeconds+binding.Timeout;
                ExecuteIoLink(link,reverse(selected,expected));
                status.Text="已请求"+(expected==1?"翻转":"复位")+" · 等待 DO 读回。";
            }catch(Exception error){fail(error.GetBaseException().Message);}
        };
        simulation.Checked+=(s,e)=>{
            if(pending!=null){live.IsChecked=true;return;}
            editor.IsEnabled=true;signals.Text="";nextOutputs.Visibility=Visibility.Collapsed;
            foreach(var slot in slots)showEndpoint(slot,slot.Simulated);
            refreshEditor();status.Text="点击任意翻转台的活动面试动。";
        };
        live.Checked+=(s,e)=>{
            if(pending!=null)return;
            if(!slots.Any(slot=>activeLink(slot,1)!=null&&activeLink(slot,0)!=null)){
                simulation.IsChecked=true;status.Text="实机需要绑定活动件、触发面、已有联动和到位 DI。";return;
            }
            editor.IsExpanded=false;editor.IsEnabled=false;
            refreshFace();
            foreach(var slot in slots)slot.Measured=null;
            status.Text=manualArmed?"已使能 · 点击绑定面执行。":"在 IO 控制台开启已有的手动使能。";
        };
        ioMechanismWindow=new Window{Title="MECH-GZC · 三维联动",Owner=window,Width=1080,Height=730,MinWidth=620,MinHeight=420,
            Content=content,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=GzcTheme.Brush("Background","#F2F5FA")};
        ioMechanismContent=content;
        ioMechanismWindow.Resources.MergedDictionaries.Add(window.Resources);
        StationSetupAppearance.Apply(ioMechanismWindow);
        ioMechanismWindow.Closing+=(s,e)=>WorkspaceReleasePane("io_mechanism");
        ioMechanismWindow.Closed+=(s,e)=>{
            closed=true;cancel.Cancel();refresh.Stop();IoLinkCompleted-=completed;ioMechanismWindow=null;ioMechanismContent=null;
        };
        bool initialized=false;
        content.Loaded+=async (s,e)=>{
            if(initialized)return;
            initialized=true;
            foreach(var slot in slots)applyHinge(slot);
            fit();refresh.Start();
            foreach(var slot in slots.Where(item=>item.Binding.Model.Length>0)){
                var config=slot.Binding;
                try{
                    string digest=await loadModel(slot,config.Model,config.Unit,-1,true);
                    if(closed)return;
                    if(digest!=config.Digest){status.Text="翻转台 "+(slot.Index+1)+" 的 STL 已变化，请重新选面。";continue;}
                    slot.Draft.Reset(config.Face,config.LinkId);renderFace(slot);
                    status.Text="点击已绑定的面试动。";
                }catch(Exception error){if(!closed)status.Text="翻转台 "+(slot.Index+1)+" 未载入 · "+error.GetBaseException().Message;}
            }
            if(!closed){
                var source=slots.FirstOrDefault(slot=>slot.Mesh!=null);
                if(source!=null)shareGeometry(source);
                refreshEditor();
            }
        };
    }
}
}
