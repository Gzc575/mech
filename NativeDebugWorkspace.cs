using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MechMindExportTool {
public partial class Tool {
    private GzcDebugWorkspace debugWorkspace;
    private readonly Dictionary<string,GzcWorkspaceSource> workspaceSources=new Dictionary<string,GzcWorkspaceSource>();

    private void InitDebugWorkspace(Panel navigation)
    {
        var button=new Button {
            Style=(Style)window.FindResource("NavButton"),
            Background=Brushes.Transparent,
            Foreground=GzcTheme.Brush("Foreground","#ADC4D7"),
            Margin=new Thickness(-6,5,-6,0),
            Tag="idle"
        };
        button.Click+=(sender,args)=>ToggleDebugWorkspace();
        SetWorkspaceNavIcon(button,"调试工作区","NavStationControl");
        System.Windows.Automation.AutomationProperties.SetName(button,"调试工作区");
        navigation.Children.Insert(navigation.Children.IndexOf(E<Button>("NavExport")),button);
        window.Closed+=(sender,args)=>{if(debugWorkspace!=null)debugWorkspace.Window.Close();};
    }

    private void ToggleDebugWorkspace()
    {
        if(debugWorkspace!=null){debugWorkspace.Window.Close();return;}
        OpenDebugWorkspace();
    }

    private GzcDebugWorkspace OpenDebugWorkspace()
    {
        RequireApplicationAccess();
        if(debugWorkspace!=null){debugWorkspace.Window.Activate();return debugWorkspace;}
        var opened=new GzcDebugWorkspace(window,io.Resources,workspaceSources,Path.Combine(settingsFolder,"workspace_panels.json"),StationWrite,RokaeRuntimeLine());
        debugWorkspace=opened;
        opened.Window.Closed+=(sender,args)=>{if(ReferenceEquals(debugWorkspace,opened))debugWorkspace=null;};
        opened.Window.Show();
        return opened;
    }

    private void RegisterWorkspacePane(string key,string title,Func<FrameworkElement> body,Action prepare=null,
        FrameworkElement grip=null,bool addButton=false,Action<bool> moved=null)
    {
        workspaceSources.Add(key,new GzcWorkspaceSource{Key=key,Title=title,Body=body,Prepare=prepare,Moved=moved});
        SetWorkspacePaneGrip(key,grip,addButton);
    }

    private void SetWorkspacePaneGrip(string key,FrameworkElement grip,bool drag)
    {
        if(grip==null)return;
        var paneMenu=grip.ContextMenu??new ContextMenu();
        var put=new MenuItem{Header="加入调试工作区"};
        put.Click+=(sender,args)=>OpenDebugWorkspace().Add(key);
        paneMenu.Items.Add(put);grip.ContextMenu=paneMenu;
        if(!drag)return;
        InstallDragGrip(grip,()=>null,()=>{},GzcDebugWorkspace.DragFormat,key);
    }

    private bool WorkspaceHasPane(string key){return debugWorkspace!=null&&debugWorkspace.Has(key);}
    private void WorkspaceReleasePane(string key){if(debugWorkspace!=null)debugWorkspace.Return(key);}
    private bool WorkspaceDropFloating(string key)
    {
        if(debugWorkspace==null||!debugWorkspace.Window.IsVisible)return false;
        var cursor=System.Windows.Forms.Control.MousePosition;
        return debugWorkspace.DropAtScreen(key,new Point(cursor.X,cursor.Y));
    }

    private FrameworkElement WorkspaceSourceGrip(Border frame,string title)
    {
        var old=frame.Child;
        frame.Child=null;
        var layout=new DockPanel();
        var grip=new TextBlock{Text="⠿  "+title,Margin=new Thickness(9,5,6,4),Background=Brushes.Transparent};
        DockPanel.SetDock(grip,Dock.Top);
        layout.Children.Add(grip);
        if(old!=null)layout.Children.Add(old);
        frame.Child=layout;
        return grip;
    }
}

internal sealed class GzcWorkspaceSource
{
    public string Key,Title;
    public Func<FrameworkElement> Body;
    public Func<FrameworkElement> WorkspaceView;
    public Func<string> Route;
    public Action Prepare;
    public Action<bool> Moved;
    public Action<GzcDebugWorkspace,Point?> OpenWhenNeeded;
}

internal sealed class GzcDebugWorkspace
{
    public const string DragFormat="GzcWorkspacePane";
    private readonly IDictionary<string,GzcWorkspaceSource> sources;
    private readonly string settings;
    private readonly Action<string,object> write;
    private readonly Grid viewport=new Grid{ClipToBounds=true,Background=GzcTheme.Brush("Background","#E2EEF8")};
    private readonly Canvas canvas=new Canvas();
    private readonly TextBlock empty=new TextBlock{Text="拖入原页面的功能块，或从上方选择。",HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
    private readonly ScaleTransform scale=new ScaleTransform(1,1);
    private readonly TranslateTransform camera=new TranslateTransform();
    private readonly List<Pane> panes=new List<Pane>();
    private readonly Dictionary<string,Size> pendingSizes=new Dictionary<string,Size>();
    private readonly Dictionary<string,string> names=new Dictionary<string,string>();
    private readonly Dictionary<string,double> radii=new Dictionary<string,double>();
    private readonly Dictionary<string,Dictionary<string,object>> layouts=new Dictionary<string,Dictionary<string,object>>();
    private readonly ComboBox layoutList=new ComboBox{Width=152};
    private readonly TextBlock zoomText=new TextBlock{Text="100%",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(4,0,4,0)};
    private double radius=16, zoom=1;
    private bool elastic,closing;
    private Pane active;

    private sealed class Pane
    {
        public GzcWorkspaceSource Source;
        public FrameworkElement Body;
        public Action Restore;
        public Border Frame;
        public DockPanel Layout;
        public TextBlock Caption;
        public GzcDebugFloatingPanel Float;
        public Rect Area;
        public Point Press;
        public Rect Original;
        public bool Dragging;
    }

    public Window Window { get; private set; }

    public GzcDebugWorkspace(Window owner,ResourceDictionary ioResources,IDictionary<string,GzcWorkspaceSource> sources,
        string path,Action<string,object> write,TextBlock rlLine=null)
    {
        this.sources=sources;
        this.write=write;
        settings=path;
        Load();
        var layout=new DockPanel{Margin=new Thickness(10)};
        var tools=new WrapPanel{Margin=new Thickness(0,0,0,7)};
        var list=new ComboBox{Width=185,MaxDropDownHeight=420};
        var label=new TextBlock{Text="功能块",Margin=new Thickness(4,0,7,0),VerticalAlignment=VerticalAlignment.Center};
        tools.Children.Add(label);tools.Children.Add(list);
        list.DropDownOpened+=(sender,args)=>{list.ItemsSource=sources.Values.OrderBy(item=>item.Title).ToArray();};
        list.DisplayMemberPath="Title";list.SelectedValuePath="Key";
        tools.Children.Add(Button("加入",()=>{if(list.SelectedValue is string)Add((string)list.SelectedValue);}));
        tools.Children.Add(layoutList);
        tools.Children.Add(Button("保存组合",SaveLayout));
        tools.Children.Add(Button("恢复组合",RestoreLayout));
        tools.Children.Add(Button("−",()=>Zoom(1/1.2,Center())));
        tools.Children.Add(zoomText);
        tools.Children.Add(Button("+",()=>Zoom(1.2,Center())));
        tools.Children.Add(Button("适应画面",Fit));
        tools.Children.Add(Button("设置",OpenSettings));
        DockPanel.SetDock(tools,Dock.Top);layout.Children.Add(tools);
        if(rlLine!=null){DockPanel.SetDock(rlLine,Dock.Top);layout.Children.Add(rlLine);}
        var transforms=new TransformGroup();
        transforms.Children.Add(scale);transforms.Children.Add(camera);canvas.RenderTransform=transforms;
        viewport.Children.Add(canvas);viewport.Children.Add(empty);
        layout.Children.Add(viewport);
        Window=new Window{
            Title="MECH-GZC · 调试工作区",Icon=owner.Icon,Content=layout,MinWidth=450,MinHeight=330,
            Width=Math.Min(1320,SystemParameters.WorkArea.Width*.88),
            Height=Math.Min(830,SystemParameters.WorkArea.Height*.88),WindowStartupLocation=WindowStartupLocation.CenterScreen
        };
        Window.Resources.MergedDictionaries.Add(owner.Resources);
        Window.Resources.MergedDictionaries.Add(ioResources);
        Window.Closing+=delegate{closing=true;foreach(var pane in panes.ToArray())Return(pane.Source.Key);};
        viewport.AllowDrop=true;
        viewport.PreviewDragOver+=(sender,args)=>{
            if(DragKey(args.Data)==null)return;
            args.Effects=DragDropEffects.Move;args.Handled=true;
        };
        viewport.PreviewDrop+=(sender,args)=>{
            string key=DragKey(args.Data);
            if(key==null)return;
            Add(key,World(args.GetPosition(viewport)));
            args.Effects=Has(key)?DragDropEffects.Move:DragDropEffects.None;args.Handled=true;
        };
        SetupCamera();
        RefreshLayouts(null);
    }

    private static Button Button(string title,Action click)
    {
        var button=new Button{Content=title,MinHeight=30,Padding=new Thickness(9,3,9,3),Margin=new Thickness(4,0,0,4)};
        button.Click+=(sender,args)=>click();
        return button;
    }

    private string DragKey(IDataObject data)
    {
        if(data.GetDataPresent(DragFormat))return data.GetData(DragFormat) as string;
        foreach(string format in new[]{"GzcIoArea","GzcDockPane","GzcRobotPane"})
        {
            if(!data.GetDataPresent(format))continue;
            string value=data.GetData(format) as string;
            string key=format=="GzcIoArea"?"io_area_"+value:format=="GzcDockPane"?"scene_"+value:"robot_"+value;
            if(sources.ContainsKey(key))return key;
        }
        return null;
    }

    public bool Has(string key){return panes.Any(pane=>pane.Source.Key==key);}
    public bool Resize(FrameworkElement body,double dx,double dy)
    {
        var pane=panes.FirstOrDefault(item=>item.Body==body);
        if(pane==null)return false;
        if(pane.Float!=null)
        {
            pane.Float.Width=Math.Max(pane.Float.MinWidth,pane.Float.ActualWidth+dx);
            pane.Float.Height=Math.Max(pane.Float.MinHeight,pane.Float.ActualHeight+dy);
        }
        else
        {
            pane.Area=new Rect(pane.Area.Location,new Size(Math.Max(240,pane.Area.Width+dx/zoom),Math.Max(150,pane.Area.Height+dy/zoom)));
            Place(pane,true);
        }
        return true;
    }
    public bool DropAtScreen(string key,Point screen)
    {
        if(!viewport.IsVisible||!sources.ContainsKey(key))return false;
        var point=viewport.PointFromScreen(screen);
        if(!new Rect(viewport.RenderSize).Contains(point))return false;
        Add(key,World(point));
        return Has(key);
    }

    public void Add(string key,Point? position=null)
    {
        GzcWorkspaceSource route;
        if(sources.TryGetValue(key,out route)&&route.Route!=null)key=route.Route();
        var existing=panes.FirstOrDefault(item=>item.Source.Key==key);
        if(existing!=null)
        {
            if(existing.Float!=null)existing.Float.Activate();
            else
            {
                if(position.HasValue)
                {
                    existing.Area=new Rect(position.Value-new Vector(30,14),existing.Area.Size);
                    Place(existing,true);
                }
                Raise(existing);
            }
            return;
        }
        GzcWorkspaceSource source;
        if(!sources.TryGetValue(key,out source))return;
        if(source.Prepare!=null)source.Prepare();
        var body=source.Body();
        if(body==null)
        {
            if(source.OpenWhenNeeded!=null)source.OpenWhenNeeded(this,position);
            return;
        }
        double width=Dimension(body.ActualWidth,source.Key=="rokae_rl"?1080:source.Key=="teaching_scene"?720:480,290,1100);
        double height=Dimension(body.ActualHeight,source.Key=="rokae_rl"?740:source.Key=="teaching_scene"?530:360,190,740);
        Size restored;
        if(pendingSizes.TryGetValue(key,out restored)){width=restored.Width;height=restored.Height;pendingSizes.Remove(key);}
        var origin=position??World(new Point(20+(panes.Count%9)*36,22+(panes.Count%9)*32));
        var pane=new Pane{Source=source,Body=body,Area=new Rect(origin,new Size(width,height))};
        if(source.WorkspaceView!=null)
        {
            pane.Body=source.WorkspaceView();
            pane.Restore=()=>{};
        }
        else pane.Restore=TakeBody(pane);
        if(pane.Restore==null)return;
        try
        {
            MakeFrame(pane);panes.Add(pane);canvas.Children.Add(pane.Frame);Raise(pane);
            Place(pane,true);empty.Visibility=Visibility.Collapsed;
            if(source.WorkspaceView==null&&source.Moved!=null)source.Moved(true);
        }
        catch
        {
            panes.Remove(pane);
            if(pane.Layout!=null)pane.Layout.Children.Remove(pane.Body);
            if(pane.Frame!=null)canvas.Children.Remove(pane.Frame);
            pane.Restore();
            throw;
        }
    }

    private Action TakeBody(Pane pane)
    {
        var body=pane.Body;
        var panel=body.Parent as Panel;
        var decorator=body.Parent as Decorator;
        var control=body.Parent as ContentControl;
        if(panel==null&&decorator==null&&control==null)return null;
        var placeholder=PanePreview(pane,"在调试工作区查看",()=>{Window.Activate();Add(pane.Source.Key);});
        placeholder.Width=body.Width;
        placeholder.Height=body.Height;
        placeholder.MinWidth=Math.Max(body.MinWidth,Double.IsNaN(body.Width)&&body.HorizontalAlignment!=HorizontalAlignment.Stretch?body.ActualWidth:0);
        placeholder.MinHeight=Math.Max(body.MinHeight,Double.IsNaN(body.Height)?body.ActualHeight:0);
        placeholder.MaxWidth=body.MaxWidth;
        placeholder.MaxHeight=body.MaxHeight;
        placeholder.Margin=body.Margin;
        placeholder.VerticalAlignment=body.VerticalAlignment;
        placeholder.HorizontalAlignment=body.HorizontalAlignment;
        Grid.SetRow(placeholder,Grid.GetRow(body));Grid.SetColumn(placeholder,Grid.GetColumn(body));
        Grid.SetRowSpan(placeholder,Grid.GetRowSpan(body));Grid.SetColumnSpan(placeholder,Grid.GetColumnSpan(body));
        DockPanel.SetDock(placeholder,DockPanel.GetDock(body));
        Panel.SetZIndex(placeholder,Panel.GetZIndex(body));
        double width=body.Width,height=body.Height,maxHeight=body.MaxHeight;
        var margin=body.Margin;
        var vertical=body.VerticalAlignment;
        var horizontal=body.HorizontalAlignment;
        int index=panel==null?0:panel.Children.IndexOf(body);
        if(panel!=null){panel.Children.Remove(body);panel.Children.Insert(index,placeholder);}
        if(decorator!=null)decorator.Child=placeholder;
        if(control!=null)control.Content=placeholder;
        body.SetCurrentValue(FrameworkElement.WidthProperty,Double.NaN);
        body.SetCurrentValue(FrameworkElement.HeightProperty,Double.NaN);
        body.SetCurrentValue(FrameworkElement.MaxHeightProperty,Double.PositiveInfinity);
        body.SetCurrentValue(FrameworkElement.MarginProperty,new Thickness(0));
        body.SetCurrentValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Stretch);
        body.SetCurrentValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Stretch);
        return ()=>{
            body.SetCurrentValue(FrameworkElement.WidthProperty,width);
            body.SetCurrentValue(FrameworkElement.HeightProperty,height);
            body.SetCurrentValue(FrameworkElement.MaxHeightProperty,maxHeight);
            body.SetCurrentValue(FrameworkElement.MarginProperty,margin);
            body.SetCurrentValue(FrameworkElement.VerticalAlignmentProperty,vertical);
            body.SetCurrentValue(FrameworkElement.HorizontalAlignmentProperty,horizontal);
            if(panel!=null){panel.Children.Remove(placeholder);panel.Children.Insert(Math.Min(index,panel.Children.Count),body);}
            if(decorator!=null)decorator.Child=body;
            if(control!=null)control.Content=body;
        };
    }

    private Grid PanePreview(Pane pane,string caption,Action activate)
    {
        var preview=new Grid{ClipToBounds=true,Background=new VisualBrush(pane.Body){Stretch=Stretch.Uniform}};
        var locate=Button(caption,activate);
        locate.HorizontalAlignment=HorizontalAlignment.Right;
        locate.VerticalAlignment=VerticalAlignment.Top;
        locate.Margin=new Thickness(4,6,8,4);
        preview.Children.Add(locate);
        return preview;
    }

    private void MakeFrame(Pane pane)
    {
        pane.Layout=new DockPanel();
        var grip=new DockPanel{Background=GzcTheme.Brush("Background","#D5E8F7"),Height=38};
        DockPanel.SetDock(grip,Dock.Top);pane.Layout.Children.Add(grip);
        var close=Button("×",()=>Return(pane.Source.Key));close.ToolTip="从工作区移除";
        var floatButton=Button("↗",()=>Float(pane.Source.Key));floatButton.ToolTip="独立浮窗";
        foreach(var button in new[]{close,floatButton}){DockPanel.SetDock(button,Dock.Right);grip.Children.Add(button);}
        pane.Caption=new TextBlock{Text=NameOf(pane.Source),Margin=new Thickness(12,0,0,0),VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
        grip.Children.Add(pane.Caption);
        var resize=new Thumb{Height=20,Width=25,Cursor=Cursors.SizeNWSE,Background=Brushes.Transparent,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Bottom,ToolTip="拖右下角调整大小"};
        var glyph=new FrameworkElementFactory(typeof(TextBlock));glyph.SetValue(TextBlock.TextProperty,"⌟");
        glyph.SetValue(TextBlock.HorizontalAlignmentProperty,HorizontalAlignment.Center);
        resize.Template=new ControlTemplate(typeof(Thumb)){VisualTree=glyph};
        DockPanel.SetDock(resize,Dock.Bottom);pane.Layout.Children.Add(resize);
        pane.Layout.Children.Add(pane.Body);
        pane.Frame=new Border{Child=pane.Layout,BorderThickness=new Thickness(1),BorderBrush=GzcTheme.Brush("Border","#9BBAD1"),
            Background=GzcTheme.Brush("Background","#EDF7FF"),ClipToBounds=true};
        pane.Frame.CornerRadius=new CornerRadius(RadiusOf(pane.Source.Key));
        pane.Frame.PreviewMouseDown+=(sender,args)=>Raise(pane);
        grip.Cursor=Cursors.SizeAll;
        grip.MouseLeftButtonDown+=(sender,args)=>{
            if(args.ClickCount==2){Rename(pane,grip);args.Handled=true;return;}
            pane.Press=World(args.GetPosition(viewport));pane.Original=pane.Area;pane.Dragging=true;grip.CaptureMouse();
        };
        grip.MouseMove+=(sender,args)=>{
            if(!pane.Dragging||args.LeftButton!=MouseButtonState.Pressed)return;
            pane.Area=new Rect(pane.Original.Location+(World(args.GetPosition(viewport))-pane.Press),pane.Original.Size);
            Place(pane,false);
        };
        grip.MouseLeftButtonUp+=(sender,args)=>{
            if(!pane.Dragging)return;
            pane.Dragging=false;grip.ReleaseMouseCapture();
            var cursor=args.GetPosition(viewport);
            if(!new Rect(viewport.RenderSize).Contains(cursor)){pane.Area=pane.Original;Place(pane,false);Float(pane.Source.Key,true);}
            else Place(pane,true);
        };
        grip.LostMouseCapture+=(sender,args)=>pane.Dragging=false;
        resize.DragDelta+=(sender,args)=>{
            pane.Area=new Rect(pane.Area.Location,new Size(Math.Max(240,pane.Area.Width+args.HorizontalChange/zoom),Math.Max(150,pane.Area.Height+args.VerticalChange/zoom)));
            Place(pane,false);
        };
        resize.DragCompleted+=(sender,args)=>Place(pane,true);
    }

    private void Rename(Pane pane,DockPanel grip)
    {
        if(!pane.Caption.IsVisible)return;
        var box=new TextBox{Text=NameOf(pane.Source),Margin=new Thickness(7,3,2,3),MaxLength=32};
        pane.Caption.Visibility=Visibility.Collapsed;grip.Children.Add(box);
        bool editing=true;
        Action<bool> finish=save=>{
            if(!editing)return;editing=false;
            string value=box.Text.Trim();grip.Children.Remove(box);pane.Caption.Visibility=Visibility.Visible;
            if(save&&value.Length!=0)SetName(pane,value);
        };
        box.KeyDown+=(sender,args)=>{
            if(args.Key!=Key.Return&&args.Key!=Key.Escape)return;
            args.Handled=true;finish(args.Key==Key.Return);
        };
        box.LostKeyboardFocus+=(sender,args)=>finish(true);
        box.Focus();box.SelectAll();
    }

    private void SetName(Pane pane,string value)
    {
        names[pane.Source.Key]=value;pane.Caption.Text=value;
        if(pane.Float!=null)pane.Float.UpdateAppearance(value,RadiusOf(pane.Source.Key));
        Store();
    }
    private string NameOf(GzcWorkspaceSource source){string value;return names.TryGetValue(source.Key,out value)?value:source.Title;}
    private double RadiusOf(string key){double value;return radii.TryGetValue(key,out value)?value:radius;}
    private void Raise(Pane pane)
    {
        foreach(var item in panes.Where(item=>item!=pane))Panel.SetZIndex(item.Frame,Panel.GetZIndex(item.Frame)>0?Panel.GetZIndex(item.Frame)-1:0);
        Panel.SetZIndex(pane.Frame,panes.Count);
        active=pane;
    }

    private void Place(Pane pane,bool separate)
    {
        Canvas.SetLeft(pane.Frame,pane.Area.X);Canvas.SetTop(pane.Frame,pane.Area.Y);
        pane.Frame.Width=pane.Area.Width;pane.Frame.Height=pane.Area.Height;
        if(!elastic||!separate)return;
        var occupied=new List<Rect>{WithGap(pane.Area)};
        foreach(var other in panes.Where(item=>item!=pane))
        {
            Rect before=other.Area,outside=WithGap(before);
            if(occupied.Any(r=>r.IntersectsWith(outside)))
            {
                var xs=occupied.SelectMany(r=>new[]{r.Left-outside.Width-1,r.Right+1}).Concat(new[]{outside.X});
                var ys=occupied.SelectMany(r=>new[]{r.Top-outside.Height-1,r.Bottom+1}).Concat(new[]{outside.Y}).ToArray();
                var found=(from x in xs from y in ys
                    let candidate=new Rect(new Point(x,y),outside.Size)
                    where !occupied.Any(r=>r.IntersectsWith(candidate))
                    orderby (candidate.Location-outside.Location).LengthSquared
                    select candidate).First();
                other.Area=new Rect(found.Location,before.Size);
                Place(other,false);
                if(SystemParameters.ClientAreaAnimation)
                {
                    var slide=new TranslateTransform();
                    other.Frame.RenderTransform=slide;
                    var delta=before.Location-other.Area.Location;
                    var duration=TimeSpan.FromMilliseconds(210);
                    var ease=new CubicEase{EasingMode=EasingMode.EaseOut};
                    slide.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(delta.X,0,duration){EasingFunction=ease});
                    slide.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(delta.Y,0,duration){EasingFunction=ease});
                }
            }
            occupied.Add(WithGap(other.Area));
        }
    }
    private static Rect WithGap(Rect area){return new Rect(area.Location,new Size(area.Width+8,area.Height+8));}

    public void Float(string key,bool atPointer=false)
    {
        var pane=panes.FirstOrDefault(item=>item.Source.Key==key);
        if(pane==null)return;
        if(pane.Float!=null){pane.Float.Activate();return;}
        var preview=PanePreview(pane,"定位浮窗",()=>{if(pane.Float!=null)pane.Float.Activate();});
        pane.Layout.Children.Remove(pane.Body);
        pane.Layout.Children.Add(preview);
        var pop=new GzcDebugFloatingPanel(NameOf(pane.Source),pane.Area.Width,pane.Area.Height,RadiusOf(key),pane.Body);
        pop.Icon=Window.Icon;pop.Resources.MergedDictionaries.Add(Window.Resources);
        pane.Float=pop;
        pop.Renamed+=name=>SetName(pane,name);
        pop.Closed+=delegate{
            pop.ReleaseBody();pane.Float=null;
            pane.Layout.Children.Remove(preview);
            if(closing)return;
            pane.Layout.Children.Add(pane.Body);Raise(pane);
        };
        pop.Show();
        if(atPointer)pop.MoveToPointer();
    }

    public void Return(string key)
    {
        var pane=panes.FirstOrDefault(item=>item.Source.Key==key);
        if(pane==null)return;
        if(pane.Float!=null)pane.Float.Close();
        pane.Layout.Children.Remove(pane.Body);canvas.Children.Remove(pane.Frame);panes.Remove(pane);
        pane.Restore();
        if(pane.Source.WorkspaceView==null&&pane.Source.Moved!=null)pane.Source.Moved(false);
        empty.Visibility=panes.Count==0?Visibility.Visible:Visibility.Collapsed;
        if(active==pane)active=panes.LastOrDefault();
    }

    private void SetupCamera()
    {
        bool panning=false;
        Point pressed=new Point();
        Vector saved=new Vector();
        viewport.PreviewMouseDown+=(sender,args)=>{
            if(args.ChangedButton!=MouseButton.Middle&&!(args.ChangedButton==MouseButton.Left&&ReferenceEquals(args.OriginalSource,viewport)))return;
            pressed=args.GetPosition(viewport);saved=new Vector(camera.X,camera.Y);
            panning=viewport.CaptureMouse();args.Handled=panning;
        };
        viewport.PreviewMouseMove+=(sender,args)=>{
            if(!panning)return;
            var now=args.GetPosition(viewport)-pressed+saved;camera.X=now.X;camera.Y=now.Y;args.Handled=true;
        };
        viewport.PreviewMouseUp+=(sender,args)=>{if(panning){viewport.ReleaseMouseCapture();panning=false;args.Handled=true;}};
        viewport.LostMouseCapture+=(sender,args)=>{if(!viewport.IsMouseCaptured)panning=false;};
        viewport.PreviewMouseWheel+=(sender,args)=>{
            if(!ReferenceEquals(args.OriginalSource,viewport)&&(Keyboard.Modifiers&ModifierKeys.Control)==0)return;
            Zoom(Math.Pow(1.15,args.Delta/120.0),args.GetPosition(viewport));args.Handled=true;
        };
    }
    private Point Center(){return new Point(viewport.ActualWidth/2,viewport.ActualHeight/2);}
    private Point World(Point screen){return new Point((screen.X-camera.X)/zoom,(screen.Y-camera.Y)/zoom);}
    private void Zoom(double multiplier,Point at)
    {
        var world=World(at);
        zoom=Math.Max(.23,Math.Min(2.6,zoom*multiplier));
        scale.ScaleX=scale.ScaleY=zoom;
        camera.X=at.X-world.X*zoom;camera.Y=at.Y-world.Y*zoom;
        zoomText.Text=Math.Round(zoom*100)+"%";
    }
    private void Fit()
    {
        var bounds=Rect.Empty;
        foreach(var pane in panes)bounds.Union(pane.Area);
        if(bounds.IsEmpty)return;
        Zoom(Math.Min((viewport.ActualWidth-30)/bounds.Width,(viewport.ActualHeight-30)/bounds.Height)/zoom,Center());
        camera.X=Center().X-(bounds.X+bounds.Width/2)*zoom;camera.Y=Center().Y-(bounds.Y+bounds.Height/2)*zoom;
    }

    private void OpenSettings()
    {
        var options=new StackPanel{Margin=new Thickness(14)};
        var selector=new ComboBox{MinWidth=220,DisplayMemberPath="Value",SelectedValuePath="Key"};
        selector.Items.Add(new KeyValuePair<string,string>("","全局圆角"));
        foreach(var source in sources.Values.OrderBy(item=>item.Title))selector.Items.Add(new KeyValuePair<string,string>(source.Key,NameOf(source)));
        var follow=new CheckBox{Content="跟随全局",Margin=new Thickness(4,9,0,5)};
        var value=new Slider{Minimum=0,Maximum=48,TickFrequency=1,IsSnapToTickEnabled=true,Margin=new Thickness(0,5,0,8)};
        var caption=new TextBlock();
        var collision=new ComboBox{MinWidth=150,Margin=new Thickness(0,11,0,0)};
        collision.Items.Add("自由叠放");collision.Items.Add("弹性避让");collision.SelectedIndex=elastic?1:0;
        options.Children.Add(selector);options.Children.Add(follow);options.Children.Add(caption);options.Children.Add(value);options.Children.Add(collision);
        var dialog=new Window{Title="工作区设置",Content=options,Owner=Window,Width=340,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.NoResize};
        dialog.Resources.MergedDictionaries.Add(Window.Resources);
        bool loading=false;
        Action refresh=()=>{
            loading=true;
            var key=selector.SelectedValue as string??"";
            follow.Visibility=key.Length==0?Visibility.Collapsed:Visibility.Visible;
            follow.IsChecked=key.Length>0&&!radii.ContainsKey(key);
            value.IsEnabled=follow.IsChecked!=true;value.Value=RadiusOf(key);
            caption.Text=value.Value+" px";loading=false;
        };
        Action update=()=>{
            foreach(var pane in panes)
            {
                var r=RadiusOf(pane.Source.Key);
                pane.Frame.CornerRadius=new CornerRadius(r);
                if(pane.Float!=null)pane.Float.UpdateAppearance(NameOf(pane.Source),r);
            }
            Store();
        };
        selector.SelectionChanged+=(sender,args)=>refresh();
        follow.Click+=(sender,args)=>{
            string key=selector.SelectedValue as string??"";
            if(key.Length==0)return;
            if(follow.IsChecked==true)radii.Remove(key);else radii[key]=radius;
            refresh();update();
        };
        value.ValueChanged+=(sender,args)=>{
            if(loading)return;
            var key=selector.SelectedValue as string??"";
            if(key.Length==0)radius=value.Value;else radii[key]=value.Value;
            caption.Text=value.Value+" px";update();
        };
        collision.SelectionChanged+=(sender,args)=>{elastic=collision.SelectedIndex==1;if(active!=null&&active.Float==null)Place(active,true);Store();};
        options.Children.Add(Button("完成",()=>dialog.Close()));
        selector.SelectedValue=active==null?"":active.Source.Key;refresh();dialog.ShowDialog();
    }

    private void Load()
    {
        try
        {
            var data=Json.Read(File.ReadAllText(settings));radius=Dimension(Json.Num(data,"radius",16),16,0,48);elastic=Json.Bool(data,"elastic");
            foreach(var item in Json.Rows(Json.Value(data,"panels")))
            {
                string key=Json.Str(item,"key");
                if(Json.Str(item,"name").Length>0)names[key]=Json.Str(item,"name");
                var r=Json.Num(item,"radius",Double.NaN);
                if(!Double.IsNaN(r))radii[key]=Dimension(r,radius,0,48);
            }
            foreach(var item in Json.Rows(Json.Value(data,"layouts")))if(Json.Str(item,"name").Length>0)layouts[Json.Str(item,"name")]=item;
        }
        catch(IOException){}
        catch(ArgumentException){}
    }
    private void Store()
    {
        var preferences=names.Keys.Concat(radii.Keys).Distinct().Select(key=>new {
            key,name=names.ContainsKey(key)?names[key]:null,radius=radii.ContainsKey(key)?(double?)radii[key]:null
        }).ToArray();
        try{write(settings,new{radius,elastic,panels=preferences,layouts=layouts.Values.ToArray()});}
        catch(IOException error){MessageBox.Show(Window,error.Message,"保存工作区");}
    }
    private void RefreshLayouts(string choice)
    {
        layoutList.ItemsSource=layouts.Keys.OrderBy(name=>name).ToArray();
        if(choice!=null&&layouts.ContainsKey(choice))layoutList.SelectedItem=choice;
        else if(layoutList.Items.Count>0)layoutList.SelectedIndex=0;
    }
    private void SaveLayout()
    {
        var panel=new StackPanel{Margin=new Thickness(14)};
        var field=new TextBox{MaxLength=32,Text=layoutList.SelectedItem as string??"调试布局"};
        panel.Children.Add(field);
        var dialog=new Window{Owner=Window,Title="保存组合",Width=325,SizeToContent=SizeToContent.Height,Content=panel,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        panel.Children.Add(Button("保存",()=>{
            string name=field.Text.Trim();if(name.Length==0)return;
            layouts[name]=Json.Read(Json.Write(new{name,items=panes.Select(pane=>new{
                key=pane.Source.Key,x=pane.Area.X,y=pane.Area.Y,width=pane.Area.Width,height=pane.Area.Height
            }).ToArray()}));Store();RefreshLayouts(name);dialog.Close();
        }));
        dialog.Loaded+=(sender,args)=>{field.Focus();field.SelectAll();};dialog.ShowDialog();
    }
    private void RestoreLayout()
    {
        var name=layoutList.SelectedItem as string;
        if(name==null||!layouts.ContainsKey(name))return;
        foreach(var pane in panes.ToArray())Return(pane.Source.Key);
        pendingSizes.Clear();
        foreach(var item in Json.Rows(Json.Value(layouts[name],"items")))
        {
            string key=Json.Str(item,"key");
            pendingSizes[key]=new Size(Dimension(Json.Num(item,"width"),480,240,4000),Dimension(Json.Num(item,"height"),360,150,2500));
            Add(key,new Point(Json.Num(item,"x"),Json.Num(item,"y")));
        }
        Fit();
    }
    private static double Dimension(double value,double fallback,double min,double max)
    {
        return Double.IsNaN(value)||Double.IsInfinity(value)||value<min?fallback:Math.Min(max,value);
    }
}
}
