using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.IO.Path;

namespace MechMindExportTool {
public partial class Tool {
    Window projectFlowWindow;

    async void OpenProjectFlow(){
        if(projectFlowWindow!=null){projectFlowWindow.Activate();return;}
        var action=E<Button>("ExportStepGroup");
        try{
            RequireApplicationAccess();
            string solution=StationIoRoot;
            if(solution.Length==0||!File.Exists(Path.Combine(solution,".msoln")))
                solution=PickFolder("选择工作站方案目录",solution);
            if(solution==null)return;
            action.IsEnabled=false;
            string reader="-I -X utf8 -B "+Quote(Path.Combine(home,"程序","project_procedure_export.py"));
            var inventory=await SceneProcess(ExportPython(),reader+" --projects "+Quote(solution));
            var projects=Json.Rows(Json.Value(inventory,"projects"));
            string source=Json.Str(projects[0],"path");
            var report=await SceneProcess(ExportPython(),reader+" "+Quote(source));
            var group=Json.Value(report,"group") as Dictionary<string,object>;
            if(group==null)throw new InvalidOperationException("未找到可预览的工程流程。");
            projectFlowWindow=CreateProjectFlowWindow(source,reader,Json.Str(report,"kind")=="viz",group,projects);
            projectFlowWindow.Closed+=(s,e)=>projectFlowWindow=null;
            projectFlowWindow.Show();
        }catch(Exception error){MessageBox.Show(window,error.GetBaseException().Message,"工程流程");}
        finally{action.IsEnabled=true;}
    }

    Window CreateProjectFlowWindow(string source,string reader,bool viz,Dictionary<string,object> root,
        List<Dictionary<string,object>> projects){
        string command=reader+" "+Quote(source);
        var panel=new DockPanel{Margin=new Thickness(14)};
        var header=new DockPanel{Margin=new Thickness(0,0,0,8)};
        DockPanel.SetDock(header,Dock.Top);
        panel.Children.Add(header);
        var actions=new WrapPanel();
        DockPanel.SetDock(actions,Dock.Right);
        header.Children.Add(actions);
        var projectSelector=new ComboBox{MinWidth=185,MaxWidth=310,Margin=new Thickness(0,0,7,0),
            VerticalAlignment=VerticalAlignment.Center,Visibility=projects.Count>1?Visibility.Visible:Visibility.Collapsed};
        foreach(var project in projects)
            projectSelector.Items.Add((Json.Str(project,"kind")=="viz"?"Viz":"Vision")+" · "+Json.Str(project,"name"));
        projectSelector.SelectedIndex=0;
        actions.Children.Add(projectSelector);
        var title=SLText("",true);
        title.TextWrapping=TextWrapping.Wrap;
        header.Children.Add(title);

        var footer=new Expander{Header="目标工程待核对",Visibility=Visibility.Collapsed,
            Margin=new Thickness(0,7,0,0)};
        var references=new TextBox{IsReadOnly=true,MaxHeight=135,TextWrapping=TextWrapping.Wrap,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        footer.Content=references;
        DockPanel.SetDock(footer,Dock.Bottom);
        panel.Children.Add(footer);
        var status=SLText("");
        status.TextWrapping=TextWrapping.Wrap;
        DockPanel.SetDock(status,Dock.Bottom);
        panel.Children.Add(status);

        var layout=new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(325)});
        panel.Children.Add(layout);
        var flowCard=new Border{CornerRadius=new CornerRadius(13),ClipToBounds=true,
            Background=new SolidColorBrush(Color.FromArgb(105,223,237,251)),Margin=new Thickness(0,0,8,0)};
        layout.Children.Add(flowCard);
        var canvas=new Canvas{Background=Brushes.Transparent};
        var scale=new ScaleTransform(1,1);
        canvas.LayoutTransform=scale;
        var scroll=new ScrollViewer{Content=canvas,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,PanningMode=PanningMode.Both};
        flowCard.Child=scroll;
        scroll.PreviewMouseWheel+=(s,e)=>{
            if((Keyboard.Modifiers&ModifierKeys.Control)==0)return;
            scale.ScaleX=scale.ScaleY=Math.Max(.24,Math.Min(2.2,scale.ScaleX*(e.Delta>0?1.15:1/1.15)));
            e.Handled=true;
        };
        var info=new DockPanel{Margin=new Thickness(4)};
        Grid.SetColumn(info,1);
        layout.Children.Add(info);
        var selection=SLText("步骤参数",true);
        DockPanel.SetDock(selection,Dock.Top);
        info.Children.Add(selection);
        var overview=SLText("");
        overview.TextWrapping=TextWrapping.Wrap;
        DockPanel.SetDock(overview,Dock.Top);
        info.Children.Add(overview);
        var details=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,FontFamily=new FontFamily("Consolas")};
        info.Children.Add(details);

        var trail=new List<Dictionary<string,object>>{root};
        var selected=new HashSet<string>();
        var buttons=new Dictionary<string,Button>();
        var stepsById=new Dictionary<string,Dictionary<string,object>>();
        var positions=new Dictionary<string,Rect>();
        var marquee=new Rectangle{Stroke=Brushes.DodgerBlue,StrokeThickness=1,
            Fill=new SolidColorBrush(Color.FromArgb(45,48,143,246)),Visibility=Visibility.Collapsed,IsHitTestVisible=false};
        string name=Path.GetFileNameWithoutExtension(source);
        string childKey=viz?"tasks":"steps";
        bool busy=false;
        Window view=null;
        Button back=null,copy=null,save=null;
        Dictionary<string,object> focus=null;
        Action update=()=>{
            back.IsEnabled=!busy&&trail.Count>1;
            projectSelector.IsEnabled=!busy;
            var caption=selected.Count==0?"整个组合":selected.Count==1?"所选步骤":"所选 "+selected.Count+" 步";
            copy.Content="复制"+caption;
            copy.IsEnabled=save.IsEnabled=!busy;
            foreach(var item in buttons){
                bool active=selected.Contains(item.Key);
                item.Value.BorderBrush=active?Brushes.DodgerBlue:GzcTheme.Map("BorderBrush",Brushes.SlateGray);
                item.Value.BorderThickness=new Thickness(active?2:1);
            }
            selection.Text=focus==null?"步骤参数":ProjectStepName(focus);
            var visible=new Dictionary<string,string>{
                {"taskID","步骤编号"},{"motion_type","运动方式值"},{"waitMovePrecisely","等待运动精确到达"},
                {"vision_name","视觉工程"},{"waitForCameraExposureFinished","等待曝光完成"}};
            overview.Text=focus==null?"":String.Join(Environment.NewLine,visible.Where(x=>focus.ContainsKey(x.Key))
                .Select(x=>x.Value+" · "+ProjectStepOption(focus[x.Key])));
            details.Text=focus==null?"点击步骤查看参数":PrettyProjectJson(Json.Write(focus.Where(x=>
                x.Key!="tasks"&&x.Key!="steps"&&x.Key!="transitions"&&x.Key!="data_flows"&&
                x.Key!="ctrl_flows"&&x.Key!="guid"&&x.Key!="scene_pos").ToDictionary(x=>x.Key,x=>x.Value)));
        };
        Action render=null;
        render=()=>{
            selected.Clear();buttons.Clear();stepsById.Clear();positions.Clear();canvas.Children.Clear();focus=null;
            var current=trail.Last();
            title.Text=String.Join(" / ",new[]{name}.Concat(trail.Skip(1).Select(ProjectStepName)));
            var nodes=Json.Rows(Json.Value(current,childKey));
            var entry=Json.Value(current,"entry") as Dictionary<string,object>;
            if(entry!=null)nodes.Insert(0,entry);
            var raw=nodes.Select((node,i)=>{
                var xy=(Json.Value(node,"scene_pos") as System.Collections.IEnumerable);
                var values=xy==null?new object[0]:xy.Cast<object>().ToArray();
                double x=0,y=0;
                if(values.Length<2||!Double.TryParse(Convert.ToString(values[0],SI),System.Globalization.NumberStyles.Float,SI,out x)||
                   !Double.TryParse(Convert.ToString(values[1],SI),System.Globalization.NumberStyles.Float,SI,out y)||
                   Double.IsNaN(x)||Double.IsInfinity(x)||Double.IsNaN(y)||Double.IsInfinity(y)){
                    x=(i%5)*205;y=(i/5)*98;
                }
                return new Point(x,y);
            }).ToArray();
            double left=raw.Length>0?raw.Min(p=>p.X):0,top=raw.Length>0?raw.Min(p=>p.Y):0;
            for(int i=0;i<nodes.Count;i++){
                string id=Json.Str(nodes[i],"guid");
                positions[id]=new Rect(26+(raw[i].X-left)*1.23,26+(raw[i].Y-top)*1.16,145,46);
            }
            canvas.Width=positions.Count>0?positions.Values.Max(r=>r.Right)+27:540;
            canvas.Height=positions.Count>0?positions.Values.Max(r=>r.Bottom)+27:320;
            var edges=Json.Rows(Json.Value(current,viz?"transitions":"data_flows"));
            if(!viz)edges.AddRange(Json.Rows(Json.Value(current,"ctrl_flows")));
            foreach(var edge in edges){
                Rect a,b;
                if(!positions.TryGetValue(Json.Str(edge,viz?"source_guid":"src_step"),out a)||
                   !positions.TryGetValue(Json.Str(edge,viz?"dest_guid":"dest_step"),out b))continue;
                bool vertical=Math.Abs(b.Y-a.Y)>Math.Abs(b.X-a.X)*.52;
                Point start,end;
                if(vertical){
                    bool down=b.Y>=a.Y;
                    start=new Point(a.X+a.Width/2,down?a.Bottom:a.Top);
                    end=new Point(b.X+b.Width/2,down?b.Top:b.Bottom);
                }else{
                    bool right=b.X>=a.X;
                    start=new Point(right?a.Right:a.Left,a.Y+a.Height/2);
                    end=new Point(right?b.Left:b.Right,b.Y+b.Height/2);
                }
                var elbow=vertical?new Point(start.X,end.Y):new Point(end.X,start.Y);
                var line=new Polyline{Stroke=Brushes.SteelBlue,StrokeThickness=1.8,IsHitTestVisible=false,
                    Points=new PointCollection{start,elbow,end}};
                canvas.Children.Add(line);
                Vector direction=end-elbow;
                if(direction.Length<1)direction=end-start;
                if(direction.Length>1){
                    direction.Normalize();
                    Vector side=new Vector(-direction.Y,direction.X);
                    canvas.Children.Add(new Polygon{Fill=Brushes.SteelBlue,IsHitTestVisible=false,
                        Points=new PointCollection{end,end-direction*8+side*3.5,end-direction*8-side*3.5}});
                }
            }
            foreach(var node in nodes){
                var step=node;
                string id=Json.Str(step,"guid");
                var bounds=positions[id];
                var label=ProjectStepName(step);
                bool nested=Json.Value(step,childKey)!=null;
                if(!ReferenceEquals(step,entry))stepsById.Add(id,step);
                var caption=new TextBlock{Text=label,TextTrimming=TextTrimming.CharacterEllipsis};
                var row=new DockPanel{LastChildFill=true};
                var icon=ProjectStepIcon(Json.Str(step,"type"),nested);
                DockPanel.SetDock(icon,Dock.Left);
                row.Children.Add(icon);
                if(nested){
                    var disclosure=new TextBlock{Text="›",Margin=new Thickness(5,0,0,0),VerticalAlignment=VerticalAlignment.Center};
                    DockPanel.SetDock(disclosure,Dock.Right);
                    row.Children.Add(disclosure);
                }
                row.Children.Add(caption);
                var button=SLButton(label,()=>{
                    if(busy)return;
                    if(ReferenceEquals(step,entry)){selected.Clear();focus=null;update();return;}
                    if(nested&&(Keyboard.Modifiers&ModifierKeys.Control)==0){
                        trail.Add(step);render();return;
                    }
                    if((Keyboard.Modifiers&ModifierKeys.Control)==0)selected.Clear();
                    if(!selected.Add(id))selected.Remove(id);
                    focus=selected.Count==1?stepsById[selected.First()]:null;
                    update();
                });
                button.Content=row;
                System.Windows.Automation.AutomationProperties.SetName(button,label);
                button.ToolTip=nested?label+" · 单击进入，Ctrl+单击选中":label+" · "+Json.Str(step,"type");
                button.Width=bounds.Width;button.Height=bounds.Height;button.Margin=new Thickness(0);
                button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                Canvas.SetLeft(button,bounds.X);Canvas.SetTop(button,bounds.Y);
                canvas.Children.Add(button);
                buttons[id]=button;
            }
            canvas.Children.Add(marquee);
            scroll.ScrollToTop();scroll.ScrollToLeftEnd();update();
        };

        Point dragStart=new Point();
        bool dragging=false;
        var kept=new HashSet<string>();
        canvas.MouseLeftButtonDown+=(s,e)=>{
            if(busy||!ReferenceEquals(e.OriginalSource,canvas)||!canvas.CaptureMouse())return;
            dragging=true;dragStart=e.GetPosition(canvas);
            kept.Clear();
            if((Keyboard.Modifiers&ModifierKeys.Control)!=0)kept.UnionWith(selected);
            selected.Clear();selected.UnionWith(kept);focus=null;update();
            e.Handled=true;
        };
        Action<Point> selectArea=point=>{
            var area=new Rect(dragStart,point);
            marquee.Visibility=Visibility.Visible;
            Canvas.SetLeft(marquee,area.X);Canvas.SetTop(marquee,area.Y);
            marquee.Width=area.Width;marquee.Height=area.Height;
            selected.Clear();selected.UnionWith(kept);
            if(area.Width>=SystemParameters.MinimumHorizontalDragDistance||area.Height>=SystemParameters.MinimumVerticalDragDistance)
                selected.UnionWith(ProjectFlowHits(area,positions,stepsById.Keys));
            focus=selected.Count==1?stepsById[selected.First()]:null;
            update();
        };
        canvas.MouseMove+=(s,e)=>{if(dragging)selectArea(e.GetPosition(canvas));};
        canvas.MouseLeftButtonUp+=(s,e)=>{
            if(!dragging)return;
            selectArea(e.GetPosition(canvas));
            dragging=false;
            canvas.ReleaseMouseCapture();
            marquee.Visibility=Visibility.Collapsed;
            e.Handled=true;
        };
        canvas.LostMouseCapture+=(s,e)=>{dragging=false;marquee.Visibility=Visibility.Collapsed;};

        Func<bool,Task> output=async clipboard=>{
            if(busy)return;
            string target;
            string display=focus!=null&&selected.Count==1?ProjectStepName(focus):name;
            string safe=String.Concat(display.Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_':c));
            if(clipboard){
                var folder=Path.Combine(cacheFolder,"procedure_clipboard",Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                target=Path.Combine(folder,safe+"_步骤组合.json");
            }else{
                var chooser=new Microsoft.Win32.SaveFileDialog{Filter="原生步骤组合 (*.json)|*.json",
                    DefaultExt=".json",AddExtension=true,FileName=safe+"_步骤组合"};
                if(chooser.ShowDialog(view)!=true)return;
                target=chooser.FileName;
            }
            busy=true;update();
            try{
                var route=trail.Skip(1).Select(g=>" --route "+Quote(Json.Str(g,"guid")));
                var picks=selected.Select(id=>" --select "+Quote(id));
                var report=await SceneProcess(ExportPython(),command+" "+Quote(target)+String.Concat(route)+String.Concat(picks));
                if(clipboard){
                    var data=new DataObject();
                    data.SetText(File.ReadAllText(target),TextDataFormat.UnicodeText);
                    var files=new System.Collections.Specialized.StringCollection();
                    files.Add(target);
                    data.SetFileDropList(files);
                    Clipboard.SetDataObject(data,true);
                }
                string product=viz?"Viz":"Vision";
                status.Text=(clipboard?"已复制原生 JSON · ":"已保存原生 JSON · ")+
                    ((int)Json.Num(report,"steps"))+" 步 · 在 "+product+" 用「导入步骤组合」打开该文件";
                var warnings=Json.Value(report,"references") as System.Collections.IEnumerable;
                references.Text=warnings==null?"":String.Join(Environment.NewLine,warnings.Cast<object>().Select(x=>Convert.ToString(x)));
                footer.Visibility=references.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
                if(clipboard)status.ToolTip=target;
            }catch(Exception error){status.Text=error.GetBaseException().Message;}
            finally{busy=false;update();}
        };

        back=SLButton("上一级",()=>{trail.RemoveAt(trail.Count-1);render();});
        copy=SLButton("复制整个组合",async()=>await output(true),true);
        save=SLButton("导出 JSON",async()=>await output(false));
        foreach(var button in new[]{back,copy,save})actions.Children.Add(button);
        int activeProject=0;
        projectSelector.SelectionChanged+=async(s,e)=>{
            int index=projectSelector.SelectedIndex;
            if(busy||index<0||index==activeProject)return;
            busy=true;update();
            try{
                string next=Json.Str(projects[index],"path");
                string nextCommand=reader+" "+Quote(next);
                var document=await SceneProcess(ExportPython(),nextCommand);
                var nextGroup=Json.Value(document,"group") as Dictionary<string,object>;
                if(nextGroup==null)throw new InvalidOperationException("未找到可预览的工程流程。");
                activeProject=index;source=next;command=nextCommand;
                viz=Json.Str(document,"kind")=="viz";childKey=viz?"tasks":"steps";
                name=Path.GetFileNameWithoutExtension(source);
                trail.Clear();trail.Add(nextGroup);
                status.Text="";footer.Visibility=Visibility.Collapsed;
                render();
            }catch(Exception error){
                status.Text=error.GetBaseException().Message;
                projectSelector.SelectedIndex=activeProject;
            }finally{busy=false;update();}
        };
        view=new Window{Title="MECH-GZC · 工程流程",Content=panel,Width=1180,Height=760,
            MinWidth=790,MinHeight=530,WindowStartupLocation=WindowStartupLocation.CenterOwner,FontFamily=window.FontFamily};
        if(window.IsVisible)view.Owner=window;
        view.Resources.MergedDictionaries.Add(window.Resources);
        StationSetupAppearance.Apply(view);
        view.Closing+=(s,e)=>{if(busy)e.Cancel=true;};
        view.PreviewKeyDown+=(s,e)=>{
            if(!busy&&e.Key==Key.A&&Keyboard.Modifiers==ModifierKeys.Control&&
               !details.IsKeyboardFocusWithin&&!references.IsKeyboardFocusWithin){
                selected.Clear();selected.UnionWith(stepsById.Keys);
                focus=null;update();e.Handled=true;return;
            }
            if(e.Key==Key.Escape&&selected.Count>0){
                selected.Clear();focus=null;update();e.Handled=true;return;
            }
            if(e.Key!=Key.C||Keyboard.Modifiers!=ModifierKeys.Control||details.IsKeyboardFocusWithin||
               references.IsKeyboardFocusWithin||!copy.IsEnabled)return;
            e.Handled=true;
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        render();
        return view;
    }

    static string ProjectStepOption(object value){
        return value is bool?((bool)value?"已勾选":"未勾选"):Convert.ToString(value,SI);
    }

    static IEnumerable<string> ProjectFlowHits(Rect area,Dictionary<string,Rect> positions,IEnumerable<string> ids){
        return ids.Where(id=>area.IntersectsWith(positions[id]));
    }

    static FrameworkElement ProjectStepIcon(string type,bool group){
        string kind=type.ToLowerInvariant();
        string symbol="·";
        string color="#55728B";
        if(group){symbol="▦";color="#7259AF";}
        else if(kind.Contains("visual")||kind.Contains("camera")||kind.Contains("pointcloud")){
            symbol="◎";color="#087C88";
        }else if(kind.Contains("move")||kind.Contains("trajectory")){
            symbol="↗";color="#246BB0";
        }else if(kind.Contains("set_do")){symbol="DO";color="#A85A19";}
        else if(kind.Contains("check_di")){symbol="DI";color="#23784A";}
        else if(kind.Contains("wait")){symbol="◷";color="#87691A";}
        else if(kind.Contains("entry")||kind.Contains("exit")){symbol="◆";color="#23784A";}
        else if(kind.Contains("branch")){symbol="⑂";color="#7259AF";}
        var brush=(Brush)new BrushConverter().ConvertFromString(color);
        return new Border{Width=25,Height=24,CornerRadius=new CornerRadius(6),Margin=new Thickness(0,0,6,0),
            BorderBrush=brush,BorderThickness=new Thickness(1),
            Child=new TextBlock{Text=symbol,Foreground=brush,FontSize=symbol.Length>1?9:15,FontWeight=FontWeights.SemiBold,
                HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
    }

    static string ProjectStepName(Dictionary<string,object> step){
        string label=Json.Str(step,"objectName");
        if(label.Length>0)return label;
        string type=Json.Str(step,"type");
        return type=="procedure_entry"?"入口":type=="procedure_exit"?"出口":type;
    }

    static string PrettyProjectJson(string json){
        var output=new System.Text.StringBuilder();
        int indent=0;
        bool quoted=false,escaped=false;
        foreach(char ch in json){
            if(quoted){
                output.Append(ch);
                if(escaped)escaped=false;
                else if(ch=='\\')escaped=true;
                else if(ch=='"')quoted=false;
            }else if(ch=='"'){quoted=true;output.Append(ch);}
            else if(ch=='{'||ch=='['){output.Append(ch);output.AppendLine();output.Append(' ',++indent*2);}
            else if(ch=='}'||ch==']'){output.AppendLine();output.Append(' ',--indent*2);output.Append(ch);}
            else if(ch==','){output.Append(ch);output.AppendLine();output.Append(' ',indent*2);}
            else if(ch==':')output.Append(": ");
            else output.Append(ch);
        }
        return output.ToString();
    }
}
}
