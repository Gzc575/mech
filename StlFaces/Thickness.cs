using System;
using System.IO;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Reflection;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

class ThicknessApp {
    Window win;
    Viewport3D viewport;
    OrthographicCamera camera=new OrthographicCamera();
    GeometryModel3D body=new GeometryModel3D(), patch=new GeometryModel3D();
    Process worker;
    readonly string temp=Path.Combine(Path.GetTempPath(),"GzcFace_"+Guid.NewGuid().ToString("N"));
    readonly JavaScriptSerializer json=new JavaScriptSerializer();
    string path;
    bool busy,loaded,ready,closed,large;
    bool canApplyOriginal=true;
    string editKey;
    bool editing,boxing;
    MeshGeometry3D fullBody,installedBody;
    readonly HashSet<int> hidden=new HashSet<int>();
    bool Smart {get{return Get<CheckBox>("Smart").IsChecked==true;}}
    bool IsMode(string name){return Get<RadioButton>(name).IsChecked==true;}

    double yaw,pitch,width,radius;
    Point3D focus,center;
    Point down,previous;
    double[] bounds;
    bool dragged;
    MouseButton? dragButton;
    bool panGesture;
    readonly Dictionary<int,int> triangleCounts=new Dictionary<int,int>();
    T Get<T>(string name) where T:class {return (T)win.FindName(name);}
    Button Btn(string n){return Get<Button>(n);}
    double Scale {get{return Get<ComboBox>("Units").SelectedIndex==0?1:1000;}}
    void Note(string msg){Get<TextBlock>("Status").Text=msg;}
    void State(){
        Btn("Open").IsEnabled=!historyMode&&!busy&&pending==0&&verifyOriginal==null;
        Get<DockPanel>("Options").IsEnabled=!busy&&loaded&&pending==0;
        bool idle=!busy&&pending==0;
        Btn("History").IsEnabled=idle&&loaded&&!historyMode&&canApplyOriginal;
        Get<DockPanel>("Versions").IsEnabled=idle;
        Btn("Restore").IsEnabled=restoreKey!=null&&idle;
        Btn("EditGroups").Visibility=editKey!=null&&loaded&&!historyMode?Visibility.Visible:Visibility.Collapsed;
        Btn("EditGroups").IsEnabled=idle;
        Btn("EditGroups").Content=editing?"退出分组编辑":"编辑已存分组";
        Get<ComboBox>("Units").IsEnabled=!editing;
        Get<WrapPanel>("PointerTools").IsEnabled=idle&&loaded;
        Btn("Unhide").IsEnabled=hidden.Count>0;
        Btn("Clear").IsEnabled=loaded&&idle&&groups.Count>0;
        Btn("Preview").IsEnabled=loaded&&idle&&(groups.Count>0||editing);
        Btn("Preview").Content=editing&&groups.Count==0?"预览移除全部加厚":"预览加厚";
        Btn("Save").IsEnabled=ready&&idle;
        Btn("Apply").IsEnabled=canApplyOriginal&&ready&&idle;
        Get<CheckBox>("ShowOriginal").IsEnabled=ready&&idle;
        if(!ready)Get<CheckBox>("ShowOriginal").IsChecked=false;
        win.Cursor=busy?Cursors.Wait:Cursors.Arrow;
    }
    void Start(){
        string root=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string python=new[]{AppDomain.CurrentDomain.BaseDirectory,Path.Combine(root,"MECH-GZC")}
            .Select(dir=>Path.Combine(dir,"定位运行环境","python.exe")).FirstOrDefault(File.Exists);
        if(python==null)throw new Exception("需要桌面 MECH-GZC 的定位运行环境。也可把助手放到 GZC 主程序旁。");
        Directory.CreateDirectory(temp);
        foreach(string file in new[]{"worker.py","face_source.py","stl_face_thickness.py"}){
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream(file))
            using(var target=File.Create(Path.Combine(temp,file)))stream.CopyTo(target);
        }
        var info=new ProcessStartInfo(python,"-I -B -u worker.py"){
            WorkingDirectory=temp,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
        };
        info.EnvironmentVariables["OMP_NUM_THREADS"]="4";
        worker=Process.Start(info);
        worker.BeginErrorReadLine();
    }
    class FaceGroup {
        public int number;
        public string color;
        public readonly Dictionary<int,GeometryModel3D> members=new Dictionary<int,GeometryModel3D>();
        public TextBox depth;
        public StackPanel row;
        public TextBlock label;
    }
    readonly List<FaceGroup> groups=new List<FaceGroup>();
    FaceGroup active;
    int FaceCount {get{return groups.Sum(g=>g.members.Count);}}
    readonly System.Collections.Generic.Dictionary<int,MeshGeometry3D> cache=new System.Collections.Generic.Dictionary<int,MeshGeometry3D>();
    readonly Model3DGroup marks=new Model3DGroup();
    readonly Model3DGroup groupHover=new Model3DGroup();
    readonly GeometryModel3D hover=new GeometryModel3D();
    readonly System.Threading.SemaphoreSlim gate=new System.Threading.SemaphoreSlim(1,1);
    readonly string[] palette={"#008EAE","#8C62D6","#23935F","#DE5682","#375BDA","#BB7922"};
    string initialUnit;
    int revision,serial,pending;
    Point? pointer;
    bool hovering;
    void HideHover(){groupHover.Children.Clear();revision++;pointer=null;hover.Geometry=null;}
    void SelectGroup(FaceGroup group){
        active=group;
        foreach(var g in groups){
            g.row.Background=g==active?Brushes.AliceBlue:Brushes.Transparent;
            g.label.Text=(g==active?"▶ ":"● ")+g.number+"  ·  "+g.members.Count+" 面";
        }
    }
    void Edited(){
        groupHover.Children.Clear();ready=false;patch.Geometry=null;marks.Children.Clear();
        foreach(var g in groups)foreach(var pair in g.members)if(!hidden.Contains(pair.Key))marks.Children.Add(pair.Value);
        Get<TextBlock>("Empty").Visibility=groups.Count==0?Visibility.Visible:Visibility.Collapsed;
        SelectGroup(active);
        int triangles=groups.SelectMany(group=>group.members.Keys).Sum(key=>triangleCounts[key]);
        Note(groups.Count==0?"点选模型平面":"已选 "+groups.Count+" 组 / "+FaceCount+" 片平面 / "+triangles.ToString("N0")+" 个三角片");
        State();
    }
    void Remove(FaceGroup g){
        Get<StackPanel>("Rows").Children.Remove(g.row);
        groups.Remove(g);
        if(active==g)active=groups.LastOrDefault();
        Edited();
    }
    void Clear(){
        groups.Clear();active=null;serial=0;Get<StackPanel>("Rows").Children.Clear();Edited();
    }
    FaceGroup NewGroup(){
        var g=new FaceGroup{color=palette[serial%palette.Length],number=++serial};
        g.row=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,3,0,3),Cursor=Cursors.Hand};
        g.label=new TextBlock{Width=84,VerticalAlignment=VerticalAlignment.Center,Foreground=(Brush)new BrushConverter().ConvertFromString(g.color),FontWeight=FontWeights.Bold};
        g.depth=new TextBox{Text=active==null?"2":active.depth.Text,Width=78,Padding=new Thickness(7,5,7,5),VerticalContentAlignment=VerticalAlignment.Center};
        g.row.Children.Add(g.label);
        g.row.Children.Add(g.depth);
        g.row.Children.Add(new TextBlock{Text="  mm",Width=38,VerticalAlignment=VerticalAlignment.Center});
        var remove=new Button{Content="×",Height=30,Width=30,Padding=new Thickness(0),ToolTip="移除整组"};
        g.row.Children.Add(remove);
        remove.Click+=(s,e)=>Remove(g);
        g.row.PreviewMouseLeftButtonDown+=(s,e)=>{if(!remove.IsMouseOver)SelectGroup(g);};
        g.depth.GotKeyboardFocus+=(s,e)=>{SelectGroup(g);g.depth.SelectAll();};
        g.depth.PreviewMouseLeftButtonDown+=(s,e)=>{if(!g.depth.IsKeyboardFocusWithin){e.Handled=true;g.depth.Focus();}};
        g.depth.TextChanged+=(s,e)=>Edited();
        g.row.MouseEnter+=(s,e)=>{
            HideHover();
            foreach(var item in g.members.Where(x=>!hidden.Contains(x.Key)).Select(x=>x.Value)){
                var highlight=new GeometryModel3D{Geometry=item.Geometry};
                Paint(highlight,"#FBB522");groupHover.Children.Add(highlight);
            }
        };
        g.row.MouseLeave+=(s,e)=>HideHover();
        groups.Add(g);Get<StackPanel>("Rows").Children.Add(g.row);
        Get<ScrollViewer>("Scroll").ScrollToEnd();
        return g;
    }
    void Toggle(int key, MeshGeometry3D geo,bool append){
        var old=groups.FirstOrDefault(g=>g.members.ContainsKey(key));
        if(old!=null){
            if(!append){SelectGroup(old);old.row.BringIntoView();return;}
            old.members.Remove(key);
            if(old.members.Count==0)Remove(old);else Edited();
            return;
        }
        if(!append||active==null)active=NewGroup();
        var model=new GeometryModel3D{Geometry=geo};
        Paint(model,active.color);
        active.members.Add(key,model);
        Edited();
    }
    async Task<System.Collections.Generic.Dictionary<string,object>> Request(object message){
        var input=Encoding.UTF8.GetBytes(json.Serialize(message)+"\n");
        await worker.StandardInput.BaseStream.WriteAsync(input,0,input.Length);
        await worker.StandardInput.BaseStream.FlushAsync();
        var line=await worker.StandardOutput.ReadLineAsync();
        if(line==null)throw new Exception("计算进程已退出，请重新打开 STL");
        var res=json.Deserialize<System.Collections.Generic.Dictionary<string,object>>(line);
        if(res.ContainsKey("error"))throw new Exception((string)res["error"]);
        return res;
    }
    async Task Pick(Point p,bool preview){
        if(historyMode||!loaded||busy||closed||Get<RadioButton>("PanMode").IsChecked==true)return;
        if(IsMode("BoxMode"))return;
        bool hiding=IsMode("HideMode");
        if(!preview&&!hiding&&editKey!=null&&!editing){Note("请先点击「编辑已存分组」，从原件修改或追加。");return;}
        int stamp=revision;
        bool append=Get<RadioButton>("AppendMode").IsChecked==true||(Keyboard.Modifiers&ModifierKeys.Control)!=0;
        var o=camera.Position+Offset(p);var d=camera.LookDirection;d.Normalize();
        if(preview)hovering=true;else {pending++;State();}
        await gate.WaitAsync();
        try{
            if(closed||preview&&(stamp!=revision||busy||pending>0))return;
            var res=await Request(new{op="pick",smart=Smart,scale=Scale,origin=new[]{o.X,o.Y,o.Z},direction=new[]{d.X,d.Y,d.Z},known=cache.Keys.ToArray()});
            int key=(int)res["key"];
            triangleCounts[key]=(int)res["triangles"];
            MeshGeometry3D geo;
            if(!cache.TryGetValue(key,out geo)){
                geo=await Task.Run(()=>ReadGeometry());
                if(cache.Count>=128)cache.Clear();
                cache[key]=geo;
            }
            if(closed)return;
            if(!preview&&hiding)await VisibilityChange(hidden.Concat(new[]{key}).ToArray());
            else if(!preview)Toggle(key,geo,append);
            else if(stamp==revision&&!busy&&pending==0)hover.Geometry=geo;
        }catch(Exception e){if(!preview)Note(e.Message);else if(stamp==revision)hover.Geometry=null;}
        finally{gate.Release();if(preview)hovering=false;else{pending--;State();}}
    }
    async Task VisibilityChange(int[] hide){
        await Request(new{op="visible",scale=Scale,hidden=hide});
        body.Geometry=hide.Length==0?fullBody:await Task.Run(()=>ReadGeometry());
        hidden.Clear();hidden.UnionWith(hide);HideHover();Edited();
        Note(hidden.Count==0?"已显示所有面":"已隐藏 "+hidden.Count+" 片面，仅影响显示与拾取。预览前自动显示全部。");
    }
    async Task UpdateSelection(string command){
        if(!loaded||busy||pending!=0||historyMode)return;
        busy=true;HideHover();State();await gate.WaitAsync();
        try{
            if(command=="visible")await VisibilityChange(new int[0]);
            else{
                var keep=groups.SelectMany(g=>g.members.Keys).Concat(hidden).Distinct().ToArray();
                await Request(new{op="reset_regions",scale=Scale,keep});
                cache.Clear();
                Note("已切换选面精度，保留当前分组和隐藏面。");
            }
        }catch(Exception ex){Note(ex.Message);}
        finally{gate.Release();busy=false;State();}
    }
    async Task<MeshGeometry3D> FaceMesh(int key){
        var r=await Request(new{op="face",key,scale=Scale});
        triangleCounts[key]=(int)r["triangles"];
        return await Task.Run(()=>ReadGeometry());
    }
    void AddMember(FaceGroup g,int key,MeshGeometry3D geo){
        var model=new GeometryModel3D{Geometry=geo};
        Paint(model,g.color);g.members.Add(key,model);
    }
    async Task BoxSelect(Rect rect){
        if(busy||pending!=0||historyMode||rect.Width<3||rect.Height<3)return;
        if(editKey!=null&&!editing){Note("请先点击「编辑已存分组」。");return;}
        bool append=(Keyboard.Modifiers&ModifierKeys.Control)!=0;
        var o=camera.Position+Offset(rect.TopLeft);
        var d=camera.LookDirection;d.Normalize();
        var u=Vector3D.CrossProduct(d,camera.UpDirection);u.Normalize();
        var v=Vector3D.CrossProduct(d,u);
        double ratio=width/viewport.ActualWidth;
        busy=true;HideHover();State();await gate.WaitAsync();
        try{
            Note("正在识别框内可见平面…");
            var r=await Request(new{op="box",scale=Scale,smart=Smart,origin=new[]{o.X,o.Y,o.Z},
                direction=new[]{d.X,d.Y,d.Z},u=new[]{u.X,u.Y,u.Z},v=new[]{v.X,v.Y,v.Z},size=new[]{rect.Width*ratio,rect.Height*ratio}});
            var keys=json.ConvertToType<int[]>(r["keys"]).Where(k=>!groups.Any(g=>g.members.ContainsKey(k))).ToArray();
            if(keys.Length==0){Note("框内平面已全部分组。");return;}
            var parts=new List<MeshGeometry3D>();
            foreach(int k in keys)parts.Add(await FaceMesh(k));
            if(!append||active==null)active=NewGroup();
            for(int i=0;i<keys.Length;i++)AddMember(active,keys[i],parts[i]);
            Edited();
        }catch(Exception ex){Note(ex.Message);}
        finally{gate.Release();busy=false;State();}
    }
    async Task Query(string op){
        if(busy||closed||pending>0)return;
        busy=true;ready=false;HideHover();
        if(op!="preview"){Clear();cache.Clear();triangleCounts.Clear();}
        string editError=null;
        bool opening=op=="load"||op=="edit";
        if(opening){
            editing=op=="edit";hidden.Clear();
            if(!editing){editKey=null;installedBody=null;Get<CheckBox>("Reverse").IsChecked=false;}
            loaded=false;body.Geometry=null;
            Get<TextBlock>("FileName").Text=Path.GetFileName(path);
            Get<TextBlock>("FileName").ToolTip=path;
            Get<TextBlock>("Size").Text="";Get<TextBlock>("Mode").Text="";
        }
        State();await gate.WaitAsync();
        try{
            if(closed)return;
            if(worker==null||worker.HasExited){
                if(op!="load")throw new Exception("请重新打开 STL");
                Start();
            }
            if((op=="preview"||op=="clear")&&hidden.Count>0)await VisibilityChange(new int[0]);
            var ids=new List<int>();
            var amounts=groups.SelectMany(f=>{
                double v;
                if(!double.TryParse(f.depth.Text,out v)||!(v>0)||double.IsInfinity(v))
                    throw new Exception(((TextBlock)f.row.Children[0]).Text+" 的厚度需为正数");
                ids.AddRange(f.members.Keys);
                return Enumerable.Repeat(v,f.members.Count);
            }).ToArray();
            Note(opening?"正在读取 STL 并建立选面索引…":op=="preview"?"正在生成加厚副本…":"请重新点选平面");
            var numbers=groups.SelectMany(g=>Enumerable.Repeat(g.number,g.members.Count)).ToArray();
            var res=await Request(new{op,path,key=editKey,scale=Scale,ids,numbers,amount=amounts,reverse=Get<CheckBox>("Reverse").IsChecked==true});
            if(closed||op=="clear")return;
            var geo=await Task.Run(()=>ReadGeometry());
            if(closed)return;
            if(opening){
                if(!editing){editKey=canApplyOriginal?(string)res["edit"]:null;installedBody=geo;}
                else initialUnit=Convert.ToInt32(res["scale"])==1000?"m":"mm";
                fullBody=geo;
                bounds=json.ConvertToType<double[]>(res["bounds"]);
                large=(bool)res["large"];
                center=new Point3D((bounds[0]+bounds[3])/2,(bounds[1]+bounds[4])/2,(bounds[2]+bounds[5])/2);
                radius=(new Point3D(bounds[3],bounds[4],bounds[5])-center).Length;
                body.Geometry=geo;Reset();
                Get<ComboBox>("Units").SelectedIndex=initialUnit=="m"?1:initialUnit=="mm"?0:radius<10?1:0;
                Dimensions();
                int count=(int)res["count"];
                Get<TextBlock>("Mode").Text=count.ToString("N0")+" 个三角面"+(count>150000?"  ·  轻量显示":"")+"\n"+
                    (large?"大模型附加封闭厚片，保留原网格，未做布尔合并。":"闭合零件向外加厚，开放薄片可反向。");
                initialUnit=null;
                if(editing){
                    var keys=json.ConvertToType<int[]>(res["keys"]);
                    var nums=json.ConvertToType<int[]>(res["numbers"]);
                    var depths=json.ConvertToType<double[]>(res["depths"]);
                    Get<CheckBox>("Reverse").IsChecked=(bool)res["reverse"];
                    for(int i=0;i<keys.Length;i++){
                        if(active==null||active.number!=nums[i]){
                            serial=nums[i]-1;active=NewGroup();active.depth.Text=depths[i].ToString();
                        }
                        AddMember(active,keys[i],await FaceMesh(keys[i]));
                    }
                    Edited();Note("正在原件上编辑 · 修改厚度或点 × 删除组，预览后应用到原位置保存。");
                }else Note(editKey==null?"请先核对单位和尺寸，再点选平面":"已找到保存的分组 · 点击「编辑已存分组」修改或追加");
                loaded=true;
            }else{
                marks.Children.Clear();patch.Geometry=geo;Paint(patch,"#FF913B");
                ready=true;
                Note(FaceCount==0?"已预览原始模型，应用后将移除全部分组。":"已预览 "+FaceCount+" 个面   ·   橙色为加厚区域"+((bool)res["open"]&&!large?"   ·   仍有开放表面":""));
            }
        }catch(Exception e){
            if(op=="edit")editError=e.Message;
            else Note(e.Message);
        }
        finally{gate.Release();busy=false;State();}
        if(editError!=null&&!closed){
            await Query("load");
            if(loaded)Note("无法编辑分组，已返回当前 STL · "+editError);
        }
    }
    MeshGeometry3D ReadGeometry(){
        var g=new MeshGeometry3D();
        using(var reader=new BinaryReader(File.OpenRead(Path.Combine(temp,"view.bin")))){
            int count=(int)(reader.BaseStream.Length/12);
            var points=new Point3DCollection(count);
            for(int i=0;i<count;i++)points.Add(new Point3D(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle()));
            g.Positions=points;
        }
        g.Freeze();return g;
    }
    void Paint(GeometryModel3D model,string color){
        var brush=(SolidColorBrush)new BrushConverter().ConvertFromString(color);
        var material=new MaterialGroup();
        material.Children.Add(new DiffuseMaterial(brush));
        if(model==patch)material.Children.Add(new EmissiveMaterial(new SolidColorBrush(Color.FromRgb(32,32,32))));
        model.Material=model.BackMaterial=material;
    }
    void Dimensions(){
        Get<TextBlock>("Size").Text=string.Join(" × ",Enumerable.Range(0,3).Select(i=>((bounds[i+3]-bounds[i])*Scale).ToString("0.###")))+" mm";
    }
    void Reset(){yaw=-1.0;pitch=.55;FitView();}
    void FitView(){focus=center;width=radius*2.08*Math.Max(1,viewport.ActualWidth/Math.Max(viewport.ActualHeight,1));Update();}
    void Update(){
        var v=new Vector3D(Math.Cos(yaw)*Math.Cos(pitch),Math.Sin(yaw)*Math.Cos(pitch),Math.Sin(pitch));
        camera.Position=focus+v*(radius*5);
        camera.LookDirection=-v;
        camera.UpDirection=new Vector3D(0,0,1);
        camera.Width=width;
        camera.NearPlaneDistance=radius*.001;camera.FarPlaneDistance=radius*12;
        patch.Transform=new TranslateTransform3D(v*radius*.000002);
    }
    Vector3D Offset(Point p){
        var x=Vector3D.CrossProduct(camera.LookDirection,camera.UpDirection);x.Normalize();
        var y=Vector3D.CrossProduct(x,camera.LookDirection);
        return ((p.X-viewport.ActualWidth/2)*x+(viewport.ActualHeight/2-p.Y)*y)*(width/viewport.ActualWidth);
    }
    async Task Save(){
        if(!ready||busy)return;
        var dlg=new SaveFileDialog{OverwritePrompt=false,Filter="STL 模型|*.stl",FileName=Path.GetFileNameWithoutExtension(path)+"_加厚.stl",InitialDirectory=Path.GetDirectoryName(path)};
        if(dlg.ShowDialog()!=true)return;
        applying=busy=true;State();await gate.WaitAsync();
        try{
            await Request(new{op="save",path=dlg.FileName,scale=Scale});
            Note("已另存副本 · 移动时请一并保留 GZC_STL_backup 目录 · "+dlg.FileName);
        }catch(Exception ex){Note(ex.Message);}
        finally{gate.Release();applying=busy=false;State();}
    }
    async void Open(string file){if(!busy&&pending==0){path=file;await Query("load");}}
    void Setup(){
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("ui.xaml"))
            win=(Window)XamlReader.Load(stream);
        viewport=Get<Viewport3D>("View");viewport.Camera=camera;
        var scene=new Model3DGroup();
        scene.Children.Add(new AmbientLight(Color.FromRgb(100,110,125)));
        scene.Children.Add(new DirectionalLight(Colors.White,new Vector3D(-.4,.6,-1)));
        scene.Children.Add(new DirectionalLight(Color.FromRgb(110,120,145),new Vector3D(1,-.4,.4)));
        Paint(body,"#829CB5");
        scene.Children.Add(body);
        var overlay=Get<Viewport3D>("Highlight");
        overlay.Camera=camera;
        Get<CheckBox>("ShowOriginal").Checked+=(s,e)=>{overlay.Visibility=Visibility.Hidden;HideHover();};
        Get<CheckBox>("ShowOriginal").Unchecked+=(s,e)=>overlay.Visibility=Visibility.Visible;
        var mark=new Model3DGroup();
        mark.Children.Add(new AmbientLight(Color.FromRgb(175,175,175)));
        mark.Children.Add(new DirectionalLight(Color.FromRgb(100,100,100),new Vector3D(-.4,.6,-1)));
        mark.Children.Add(marks);mark.Children.Add(patch);Paint(hover,"#FBB522");mark.Children.Add(hover);mark.Children.Add(groupHover);
        overlay.Children.Add(new ModelVisual3D{Content=mark});
        viewport.Children.Add(new ModelVisual3D{Content=scene});
        var pad=Get<Grid>("Pad");
        pad.MouseDown+=(s,e)=>{
            if(!loaded||busy||pending!=0||dragButton.HasValue)return;
            if(e.ChangedButton!=MouseButton.Left&&e.ChangedButton!=MouseButton.Middle&&e.ChangedButton!=MouseButton.Right)return;
            HideHover();down=previous=e.GetPosition(pad);dragged=false;dragButton=e.ChangedButton;
            panGesture=dragButton!=MouseButton.Left||Get<RadioButton>("PanMode").IsChecked==true;
            boxing=!historyMode&&!panGesture&&IsMode("BoxMode");
            if(!pad.CaptureMouse()){dragButton=null;boxing=false;}
        };
        pad.MouseMove+=(s,e)=>{
            if(!pad.IsMouseCaptured){if(!historyMode&&!busy&&loaded&&Get<RadioButton>("PanMode").IsChecked!=true){pointer=e.GetPosition(pad);revision++;}return;}
            var p=e.GetPosition(pad);if(!dragged&&(p-down).Length<4)return;dragged=true;
            if(boxing){
                var frame=Get<Border>("BoxRect");var rect=new Rect(down,p);
                Canvas.SetLeft(frame,rect.Left);Canvas.SetTop(frame,rect.Top);
                frame.Width=rect.Width;frame.Height=rect.Height;frame.Visibility=Visibility.Visible;
                return;
            }
            if(panGesture)focus+=Offset(previous)-Offset(p);
            else{yaw-=(p.X-previous.X)*.009;pitch=Math.Max(-1.56,Math.Min(1.56,pitch+(p.Y-previous.Y)*.009));}
            previous=p;Update();
        };
        pad.LostMouseCapture+=(s,e)=>{dragButton=null;boxing=false;Get<Border>("BoxRect").Visibility=Visibility.Collapsed;};
        pad.MouseUp+=async(s,e)=>{
            if(!pad.IsMouseCaptured||e.ChangedButton!=dragButton)return;
            bool box=boxing;
            bool select=!dragged&&!panGesture;
            pad.ReleaseMouseCapture();
            if(box)await BoxSelect(new Rect(down,e.GetPosition(pad)));
            else if(select)await Pick(e.GetPosition(pad),false);
        };
        pad.MouseWheel+=(s,e)=>{if(!loaded||boxing)return;HideHover();var p=e.GetPosition(pad);var before=Offset(p);width=Math.Max(radius*.0001,Math.Min(radius*20,width*Math.Pow(.83,e.Delta/120.0)));focus+=before-Offset(p);Update();};
        Btn("Fit").Click+=(s,e)=>{if(loaded){HideHover();FitView();}};
        Btn("Front").Click+=(s,e)=>{if(loaded){HideHover();yaw=-Math.PI/2;pitch=0;FitView();}};
        Btn("Top").Click+=(s,e)=>{if(loaded){HideHover();yaw=-Math.PI/2;pitch=1.55;FitView();}};
        foreach(string mode in new[]{"PickMode","AppendMode","PanMode","BoxMode","HideMode"})Get<RadioButton>(mode).Checked+=(s,e)=>{
            HideHover();
            Get<TextBlock>("PointerHelp").Text=mode=="BoxMode"?"左键框选可见平面 · Ctrl 框选追加到当前组":
                mode=="HideMode"?"单击隐藏平面 · 显示全部可还原":mode=="PanMode"?"左键拖动平移 · 滚轮缩放 · 切回选面继续编辑":
                mode=="AppendMode"?"单击添加或移除整片平面 · 左键拖动旋转 · 中键 / 右键平移":
                "单击一片平面 · 左键拖动旋转 · 中键 / 右键平移 · 滚轮缩放";
            pad.Cursor=mode=="PanMode"?Cursors.ScrollAll:Cursors.Arrow;
        };
        Btn("Open").Click+=(s,e)=>{
            var dlg=new OpenFileDialog{Filter="STL 模型|*.stl"};
            if(dlg.ShowDialog()==true)Open(dlg.FileName);
        };
        win.Drop+=(s,e)=>{var files=e.Data.GetData(DataFormats.FileDrop) as string[];if(!historyMode&&verifyOriginal==null&&files!=null&&files.Length==1)Open(files[0]);};
        Btn("Unhide").Click+=async(s,e)=>await UpdateSelection("visible");
        Get<CheckBox>("Smart").Click+=async(s,e)=>await UpdateSelection("smart");
        Btn("EditGroups").Click+=async(s,e)=>{
            if(editing&&MessageBox.Show(win,"放弃本次未应用的分组修改？","退出编辑",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            await Query(editing?"load":"edit");
        };
        Btn("History").Click+=async(s,e)=>await ShowHistory();
        Btn("Back").Click+=(s,e)=>LeaveHistory();
        Btn("UndoLast").Click+=(s,e)=>VersionList.SelectedIndex=undoIndex;
        Btn("First").Click+=(s,e)=>VersionList.SelectedIndex=keys.Length-1;
        VersionList.SelectionChanged+=async(s,e)=>{if(historyMode&&!busy&&VersionList.SelectedIndex>=0)await InspectVersion(VersionList.SelectedIndex);};
        Btn("Restore").Click+=async(s,e)=>await ApplyOriginal(true);
        Btn("Apply").Click+=async(s,e)=>await ApplyOriginal();
        Btn("Save").Click+=async(s,e)=>await Save();
        Btn("Preview").Click+=async(s,e)=>await Query("preview");
        Btn("Clear").Click+=(s,e)=>Clear();
        Get<CheckBox>("Reverse").Click+=(s,e)=>Edited();
        var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(32)};
        timer.Tick+=async(s,e)=>{
            if(!pointer.HasValue||hovering||pending>0||busy||closed)return;
            var p=pointer.Value;pointer=null;
            await Pick(p,true);
        };
        pad.MouseLeave+=(s,e)=>HideHover();
        timer.Start();
        Get<ComboBox>("Units").SelectionChanged+=async(s,e)=>{if(loaded){Dimensions();await Query("clear");}};
        win.Closing+=(s,e)=>{if(applying)e.Cancel=true;};
        win.Closed+=(s,e)=>{closed=true;timer.Stop();CloseWorker();};
        State();
    }
    void CloseWorker(){
            try{if(worker!=null&&!worker.HasExited){worker.StandardInput.Close();if(!worker.WaitForExit(500)){worker.Kill();worker.WaitForExit();}}}catch{}
            try{if(Directory.Exists(temp))Directory.Delete(temp,true);}catch{}
    }
    public static async Task<MeshGeometry3D> ReadPreview(string file){
        var tool=new ThicknessApp();
        try{
            tool.Start();
            await tool.Request(new{op="view",path=file,scale=1});
            return await Task.Run(()=>tool.ReadGeometry());
        }finally{tool.CloseWorker();}
    }
    Action<string> applied;
    Func<Task> verifyOriginal;
    Func<MeshGeometry3D,MeshGeometry3D,string> refreshed;
    bool historyMode;
    string[] keys,kinds;
    int undoIndex;
    string restoreKey;
    Geometry3D currentGeometry;
    string currentNote;
    ListBox VersionList {get{return Get<ListBox>("VersionList");}}
    void HistoryLayout(bool visible){
        historyMode=visible;
        Get<DockPanel>("Versions").Visibility=visible?Visibility.Visible:Visibility.Collapsed;
        Get<DockPanel>("Options").Visibility=Get<WrapPanel>("PointerTools").Visibility=visible?Visibility.Collapsed:Visibility.Visible;
        Get<Viewport3D>("Highlight").Visibility=visible||Get<CheckBox>("ShowOriginal").IsChecked==true?Visibility.Hidden:Visibility.Visible;
        Get<TextBlock>("PointerHelp").Text=visible?"历史预览 · 拖动旋转 · 中键平移 · 滚轮缩放":IsMode("BoxMode")?"左键框选可见平面 · Ctrl 框选追加到当前组":IsMode("HideMode")?"单击隐藏平面 · 显示全部可还原":"单击选面 · 拖动旋转 · 中键平移 · 滚轮缩放";
    }
    void LeaveHistory(){
        body.Geometry=currentGeometry;currentGeometry=null;restoreKey=null;
        HistoryLayout(false);Note(currentNote);State();
    }
    async Task ShowHistory(){
        if(!loaded||busy||pending!=0||!canApplyOriginal)return;
        busy=true;HideHover();State();await gate.WaitAsync();
        try{
            var r=await Request(new{op="history",scale=Scale});
            if(closed)return;
            keys=json.ConvertToType<string[]>(r["keys"]);
            kinds=json.ConvertToType<string[]>(r["kinds"]);
            undoIndex=(int)r["undo"];
            if(keys.Length==0){Note("此 STL 暂无备份。应用到原位置后会自动保留历史。");return;}
            currentGeometry=body.Geometry;currentNote=Get<TextBlock>("Status").Text;
            VersionList.Items.Clear();
            for(int i=0;i<keys.Length;i++){
                string k=keys[i];
                string date=k.Substring(0,4)+"-"+k.Substring(4,2)+"-"+k.Substring(6,2)+"  "+k.Substring(9,2)+":"+k.Substring(11,2)+":"+k.Substring(13,2);
                VersionList.Items.Add(new ListBoxItem{Content=date+"  ·  "+kinds[i],ToolTip=k,Padding=new Thickness(4,8,2,8)});
            }
            Btn("UndoLast").IsEnabled=undoIndex>=0;
            Get<TextBlock>("VersionInfo").Text="最早备份为当前目录保留的最早版本。旧版按文件名匹配，请核对形状。";
            HistoryLayout(true);Note("正在显示当前模型，请选择历史版本");
        }catch(Exception ex){Note(ex.Message);}
        finally{gate.Release();busy=false;State();}
    }
    async Task InspectVersion(int index){
        busy=true;restoreKey=null;State();await gate.WaitAsync();
        var info=Get<TextBlock>("VersionInfo");
        try{
            body.Geometry=null;info.Text="正在读取历史版本…";Note(info.Text);
            string key=keys[index];
            var r=await Request(new{op="inspect",key,scale=Scale});
            if(closed)return;
            body.Geometry=await Task.Run(()=>ReadGeometry());
            bool same=(bool)r["same"];
            if(!same)restoreKey=key;
            info.Text=same?"此版本与当前文件一致。":kinds[index]=="旧版"?"旧版仅按同名文件匹配，无法验证原始校验值，请仔细核对。":"已核对备份内容。确认后替换原 STL。";
            Note("历史预览 · "+key+" · 尚未修改原文件");
        }catch(Exception ex){info.Text=ex.Message;Note(ex.Message);}
        finally{gate.Release();busy=false;State();}
    }
    bool applying;
    async Task ApplyOriginal(bool restore=false){
        if(!canApplyOriginal||restore!=historyMode||(restore?restoreKey==null:!ready)||busy||pending!=0)return;
        if(MessageBox.Show(win,(restore?"恢复 "+restoreKey+"，清空当前选面。\n":"")+"将先备份再替换原 STL，引用该文件的所有物体都会受影响。继续吗？\n"+path,
            restore?"恢复历史版本":"应用到原位置",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        applying=busy=true;State();await gate.WaitAsync();Note("正在备份并更新原 STL…");
        var originalMesh=installedBody;
        string backup;
        try{
            if(verifyOriginal!=null)await verifyOriginal();
            var result=await Request(new{op=restore?"restore":"apply",key=restoreKey,path,scale=Scale});
            backup=(string)result["backup"];
            if(restore)LeaveHistory();
            ready=false;
        }catch(Exception e){Note(e.Message);return;}
        finally{gate.Release();applying=busy=false;State();}
        initialUnit=Scale==1?"mm":"m";
        string warning="";
        try{if(applied!=null)applied(path);}catch(Exception ex){warning="GZC 刷新失败 "+ex.Message+"。";}
        await Query("load");
        string status="原 STL 已更新。"+warning+"Viz 若仍显示旧模型，请重新加载。备份 "+backup;
        if(loaded&&refreshed!=null){
            try{status=refreshed(originalMesh,body.Geometry as MeshGeometry3D)+" 备份 "+backup;}
            catch(Exception error){status+=" GZC 场景刷新失败："+error.Message;}
        }
        Note(loaded?status:"原文件已更新，重新载入失败。备份 "+backup);
        Get<TextBlock>("Status").ToolTip=status;
    }
    public static void Show(string file,string unit,Action<string> applied=null,bool canApplyOriginal=true,Func<Task> verifyOriginal=null,
                            Func<MeshGeometry3D,MeshGeometry3D,string> refreshed=null){
        var tool=new ThicknessApp();
        tool.applied=applied;
        tool.canApplyOriginal=canApplyOriginal;
        tool.verifyOriginal=verifyOriginal;
        tool.refreshed=refreshed;
        tool.Setup();
        if(!canApplyOriginal){
            tool.Btn("History").Visibility=Visibility.Collapsed;
            tool.Btn("Apply").Visibility=Visibility.Collapsed;
            var scope=tool.Get<TextBlock>("ApplyScope");
            scope.Text="当前物体来自 Viz 定位缓存。请另存加厚副本；替换 Viz 模型请从原 STL 操作。";
            scope.Visibility=Visibility.Visible;
        }
        if(File.Exists(file)){
            tool.initialUnit=unit;
            tool.win.ContentRendered+=(s,e)=>{if(tool.path==null)tool.Open(file);};
        }
        tool.win.Show();
    }
#if STANDALONE
    [STAThread] public static void Main(string[] args){
        var app=new Application();
        Show(args.Length==1?args[0]:null,null);
        app.Run();
    }
#endif
}
