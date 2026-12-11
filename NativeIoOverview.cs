using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace MechMindExportTool {
public sealed class GzcOverviewSelectionCheckBox : CheckBox {
    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e) {
        OnToggle();
        e.Handled=true;
    }

    protected override void OnToggle() {
        DependencyObject ancestor=this;
        while (ancestor!=null && !(ancestor is DataGridRow)) ancestor=VisualTreeHelper.GetParent(ancestor);
        var row=ancestor as DataGridRow;
        if (row==null) return;
        var grid=ItemsControl.ItemsControlFromItemContainer(row) as DataGrid;
        if (grid==null) return;
        if (row.IsSelected) grid.SelectedItems.Remove(row.Item);
        else grid.SelectedItems.Add(row.Item);
    }
}

public sealed class GzcIoOverviewRow : INotifyPropertyChanged {
    public event PropertyChangedEventHandler PropertyChanged;
    public string Kind { get; set; }
    public int Port { get; set; }
    public bool Viz { get; set; }
    public int LivePort { get; set; }
    public string Address { get; set; }
    string name="";
    public string Name { get { return name; } set { if(name==value)return;name=value;var changed=PropertyChanged;if(changed!=null)changed(this,new PropertyChangedEventArgs("Name")); } }
    public string Status { get; set; }
    public bool Pending { get; set; }
    public string DisplayStatus { get { return Status+(Pending?" · 待写入":""); } }
    public string Code { get { return (Viz ? "Viz " : "") + Kind + Port; } }
    public List<Dictionary<string,object>> References { get; set; }
    public string Steps { get { return String.Join("\n", References.Select(ReferenceTitle).Distinct()); } }
    public bool Favorite { get; set; }
    public string Star { get { return Favorite ? "★" : ""; } }
    public string Value { get; private set; }
    public string RoundPath { get; private set; }
    public void SetRoundPath(string value) {
        if (RoundPath==value) return;
        RoundPath=value;
        var changed=PropertyChanged;
        if (changed!=null) changed(this,new PropertyChangedEventArgs("RoundPath"));
    }
    public static string ReferenceTitle(Dictionary<string,object> row) {
        string group = Json.Str(row,"group");
        return (group.Length == 0 ? "" : group + " / ") + Json.Str(row,"step");
    }
    public void Sample(string value) {
        if (Value == value) return;
        Value = value;
        var handler = PropertyChanged;
        if (handler != null) handler(this,new PropertyChangedEventArgs("Value"));
    }
}

public partial class Tool {
    TabItem ioOverviewTab;
    DataGrid ioOverviewGrid;
    TextBlock ioOverviewSource, ioOverviewDetails;
    TextBox ioOverviewSearch;
    ComboBox ioOverviewFilter;
    DataGridTextColumn ioOverviewRoundColumn;
    List<GzcIoOverviewRow> ioOverviewRoundRows;
    Button ioOverviewRename, ioOverviewChanges, ioOverviewMerge, ioOverviewTry, ioOverviewFavorite;
    TextBlock ioOverviewFeedback, ioOverviewRunState;
    DiCapture ioOverviewPreviousTrial;
    string ioOverviewSelectionContext="";
    List<GzcIoOverviewRow> ioOverviewRows = new List<GzcIoOverviewRow>();
    readonly Dictionary<string,string> ioOverviewProjects = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    readonly List<Dictionary<string,object>> ioOverviewDrafts = new List<Dictionary<string,object>>();
    List<string> ioOverviewDifferences = new List<string>();
    Dictionary<string,object> ioOverviewSnapshot;
    Dictionary<string,string> ioSharedNames = new Dictionary<string,string>();
    string ioOverviewRoot = "", ioOverviewRevision = "";
    bool ioOverviewBusy;

    string IoOverviewFile { get { return Path.Combine(settingsFolder,"io_viz_sources.json"); } }
    string IoOverviewDraftFile { get { return Path.Combine(settingsFolder,"io_viz_drafts.json"); } }
    static string IoFullPath(string path) { return path.Trim().Length == 0 ? "" : Path.GetFullPath(path).TrimEnd('\\','/'); }
    static bool IoSamePath(string left, string right) { return String.Equals(left,right,StringComparison.OrdinalIgnoreCase); }
    static bool IoUnder(string path, string root) {
        try { return root.Length > 0 && path.Length > 0 && IoFullPath(path).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { return false; }
        catch (NotSupportedException) { return false; }
    }

    void BuildIoOverview() {
        var root = new DockPanel { Margin = new Thickness(0,8,0,0) };
        var toolbar=new WrapPanel { Margin=new Thickness(0,0,0,2) };

        ioNameRead=ActionButton("同步 Viz 点位",RefreshIoOverviewProject);
        ioNameRead.ToolTip="优先读取当前打开的 Viz，保留未写入的名称草稿。";
        ioNameSave=ActionButton("写入 Viz",SaveAllIoNames,true);
        ioNameSave.ToolTip="默认只写本次名称并保留 Viz 其它未保存修改。有未保存的 IO 结构变化时，先明确确认保存范围。";
        ioNameUndo=ActionButton("撤回",UndoIoNames);
        ioNameRedo=ActionButton("恢复",RedoIoNames);ioNameUndo.ToolTip="撤回名称操作 · Ctrl+Z";ioNameRedo.ToolTip="恢复误撤回的名称操作 · Ctrl+Y / Ctrl+Shift+Z";




        toolbar.Children.Add(ioNameRead);toolbar.Children.Add(ioNameSave);toolbar.Children.Add(ioNameUndo);toolbar.Children.Add(ioNameRedo);
        ioOverviewChanges=ActionButton("查看名称变化",ShowIoOverviewDifferences);
        ioOverviewChanges.IsEnabled=false;
        ioOverviewChanges.Visibility=Visibility.Collapsed;
        toolbar.Children.Add(ioOverviewChanges);
        var tools = Reg("IoOverviewAdvanced",ActionButton("工具 ▾",()=>{}));
        ConfigureIoTools(tools);
        toolbar.Children.Add(tools);
        SizeOverviewActions(toolbar);
        DockPanel.SetDock(toolbar,Dock.Top);
        root.Children.Add(toolbar);

        ioOverviewSource=Label("未绑定 Viz 工程");
        DockPanel.SetDock(ioOverviewSource,Dock.Top);
        root.Children.Add(ioOverviewSource);
        ioNameStatus=Label("");DockPanel.SetDock(ioNameStatus,Dock.Top);root.Children.Add(ioNameStatus);var pendingStyle=new Style(typeof(TextBlock),ioNameStatus.Style);var noPending=new Trigger{Property=TextBlock.TextProperty,Value="无待写入名称"};noPending.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed));pendingStyle.Triggers.Add(noPending);ioNameStatus.Style=pendingStyle;
        var search = new WrapPanel { Margin = new Thickness(0,0,0,7) };
        search.Children.Add(new TextBlock { Text="搜索点位",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0) });
        ioOverviewSearch=Reg("IoOverviewSearch",new TextBox { Width=170,Padding=new Thickness(9,3,9,3),ToolTip="输入编号、名称、设备位号或 Viz 步骤",Margin=new Thickness(0,0,8,0) });
        ioOverviewFilter=new ComboBox { Width=124,ItemsSource=new[]{"全部","DO","DI","常用","待核对","名称冲突","正在等待","本轮变化"},SelectedIndex=0 };
        ioOverviewSearch.MinHeight=34;
        ioOverviewSearch.VerticalAlignment=VerticalAlignment.Center;
        ioOverviewFilter.MinHeight=34;
        ioOverviewFilter.VerticalAlignment=VerticalAlignment.Center;
        ioOverviewFilter.Margin=new Thickness(0,0,8,0);
        search.Children.Add(ioOverviewSearch);
        search.Children.Add(GlassSelectHost(ioOverviewFilter,"筛选点位",true));
        DockPanel.SetDock(search,Dock.Top);


        ioOverviewTry=Reg("IoOverviewTry",ActionButton("试点",TryIoOverviewOutput));
        ioOverviewTry.ToolTip="选中一个有读回的 DO，开启手动使能后试点。";
        ToolTipService.SetShowOnDisabled(ioOverviewTry,true);
        ioOverviewMerge=Reg("IoOverviewMerge",ActionButton("合并为联动",MergeIoOverviewOutputs));
        ioOverviewMerge.ToolTip="勾选当前 IO 配置中至少两个已确认映射的 DO。";
        ToolTipService.SetShowOnDisabled(ioOverviewMerge,true);
        ioOverviewRename=Reg("IoOverviewRename",ActionButton("编辑名称",()=>BeginIoNameCell(ioOverviewGrid.SelectedItem as GzcIoOverviewRow)));
        ioOverviewRename.Visibility=Visibility.Collapsed;
        ioOverviewFavorite=ActionButton("收藏 / 取消",ToggleIoOverviewFavorite);
        foreach (var control in new[]{ioOverviewTry,ioOverviewMerge,ioOverviewRename,ioOverviewFavorite}) {
            control.VerticalAlignment=VerticalAlignment.Center;
            search.Children.Add(control);
        }

        SizeOverviewActions(search,86);
        ioOverviewDetails=Label("未选择点位");
        var details = new DockPanel { Margin = new Thickness(0) };
        var heading=Label("试点与点位详情",true);
        DockPanel.SetDock(heading,Dock.Top);
        details.Children.Add(heading);
        var feedbackHeading=Label("本轮 DI 变化",true);


        var detailBody=new StackPanel();
        ioOverviewRunState=Label("");
        detailBody.Children.Add(ioOverviewRunState);
        ioOverviewFeedback=Label("");
        detailBody.Children.Add(ioOverviewDetails);
        var noFeedback=new DataTrigger{Binding=new Binding("Text"){Source=ioOverviewFeedback},Value=""};
        noFeedback.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed));
        var feedbackStyle=new Style(typeof(TextBlock),feedbackHeading.Style);
        feedbackStyle.Triggers.Add(noFeedback);
        feedbackHeading.Style=feedbackStyle;
        detailBody.Children.Add(feedbackHeading);
        detailBody.Children.Add(ioOverviewFeedback);
        var observation = new WrapPanel();
        foreach (var button in new[]{I<Button>("BeginIndependentDi"),I<Button>("EndIndependentDi")}) {
            var source=button;
            var entry=ActionButton(Convert.ToString(source.Content).TrimStart('◎',' '),()=>source.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            entry.SetBinding(Button.IsEnabledProperty,new Binding("IsEnabled") { Source=source });
            observation.Children.Add(entry);
        }
        var observed = Label("");
        observed.SetBinding(TextBlock.TextProperty,new Binding("Text") { Source=I<TextBlock>("IndependentFeedback") });
        var independent=new StackPanel();
        independent.Children.Add(observation);
        independent.Children.Add(observed);
        detailBody.Children.Add(new Expander { Header="独立 DI 观察",Content=independent });
        details.Children.Add(new ScrollViewer { Content=detailBody,VerticalScrollBarVisibility=ScrollBarVisibility.Auto });

        ioOverviewGrid=Reg("IoOverviewGrid",new DataGrid {
            AutoGenerateColumns=false,IsReadOnly=false,CanUserAddRows=false,SelectionMode=DataGridSelectionMode.Extended,SelectionUnit=DataGridSelectionUnit.CellOrRowHeader,
            EnableRowVirtualization=true,EnableColumnVirtualization=true,MinHeight=140
        });
        VirtualizingPanel.SetVirtualizationMode(ioOverviewGrid,VirtualizationMode.Recycling);
        var select=new FrameworkElementFactory(typeof(GzcOverviewSelectionCheckBox));
        select.SetValue(CheckBox.HorizontalAlignmentProperty,HorizontalAlignment.Center);
        select.SetValue(CheckBox.VerticalAlignmentProperty,VerticalAlignment.Center);
        select.SetValue(CheckBox.BorderBrushProperty,GzcTheme.Brush("Border","#7A8BA4"));
        select.SetValue(CheckBox.ToolTipProperty,"加入或移出当前选择");
        select.SetBinding(CheckBox.IsCheckedProperty,new Binding("IsSelected") {
            RelativeSource=new RelativeSource(RelativeSourceMode.FindAncestor,typeof(DataGridRow),1),Mode=BindingMode.OneWay });
        ioOverviewGrid.Columns.Add(new DataGridTemplateColumn { Header="选",Width=36,CanUserSort=false,IsReadOnly=true,
            CellTemplate=new DataTemplate { VisualTree=select } });
        foreach (var field in new[] { new[]{"★","Star","30"},new[]{"点位","Code","91"},new[]{"名称","Name","*"},
                new[]{"实际设备与位号","Address","170"},new[]{"读回","Value","58"},new[]{"核对状态","DisplayStatus","130"} }) {
            ioOverviewGrid.Columns.Add(new DataGridTextColumn { Header=field[0],IsReadOnly=field[1]!="Name",Binding=new Binding(field[1]) { Mode=field[1]=="Name"?BindingMode.TwoWay:BindingMode.OneWay,UpdateSourceTrigger=UpdateSourceTrigger.Explicit },
                Width=field[2]=="*"?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(Int32.Parse(field[2])) });
        }
        ioOverviewRoundColumn=new DataGridTextColumn { Header="本轮变化", Binding=new Binding("RoundPath"),
            IsReadOnly=true, CanUserSort=false, Width=160, Visibility=Visibility.Collapsed };
        ioOverviewGrid.Columns.Add(ioOverviewRoundColumn);
        var nameHeaderStyle=new Style(typeof(DataGridColumnHeader),window.TryFindResource(typeof(DataGridColumnHeader)) as Style);nameHeaderStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,"点击选择整列名称；Shift 选择连续行；Ctrl+V 按行覆盖，空行可清空名称"));ioOverviewGrid.Columns.Single(c=>Convert.ToString(c.Header)=="名称").HeaderStyle=nameHeaderStyle;
        ioOverviewGrid.SelectionChanged+=(s,e)=>UpdateIoOverviewSelection();
        ioOverviewGrid.SelectedCellsChanged+=(s,e)=>UpdateIoOverviewSelection();
        ioOverviewGrid.CurrentCellChanged+=(s,e)=>UpdateIoOverviewSelection();
        ioOverviewGrid.Sorting+=(s,e)=>{if(Convert.ToString(e.Column.Header)=="名称"){e.Handled=true;SelectIoNameColumn();}};
        ioOverviewGrid.BeginningEdit+=(s,e)=>{
            var row=e.Row.Item as GzcIoOverviewRow;
            e.Cancel=ioOverviewBusy || row==null || row.References.Count==0 || Convert.ToString(e.Column.Header)!="名称";
            if(!e.Cancel)ioCellBefore=row.Name;
        };
        ioOverviewGrid.PreparingCellForEdit+=(s,e)=>{var text=e.EditingElement as TextBox;if(text!=null){text.Focus();text.SelectAll();}};
        ioOverviewGrid.CellEditEnding+=CommitIoNameCell;
        root.PreviewKeyDown+=(s,e)=>IoNameKeyboard(e);
        ioOverviewGrid.MouseDoubleClick+=(s,e)=>{
            var source=e.OriginalSource as DependencyObject;
            while (source!=null && !(source is DataGridCell)) {
                if (source is System.Windows.Media.Visual || source is System.Windows.Media.Media3D.Visual3D)
                    source=System.Windows.Media.VisualTreeHelper.GetParent(source);
                else source=LogicalTreeHelper.GetParent(source);
            }
            var cell=source as DataGridCell;
            var point=cell==null?null:cell.DataContext as GzcIoOverviewRow;
            if (cell==null || Convert.ToString(cell.Column.Header)!="名称" || point==null) return;
            e.Handled=true;
            try {
                if (point.References.Count==0) { Message("此点位尚未被 Viz 引用，可从「工具 → 本机 DO / DI 命名」中修改。"); return; }
                BeginIoNameCell(point);
            } catch (Exception error) { Message(error.GetBaseException().Message); }
        };
        ioOverviewSearch.TextChanged+=(s,e)=>FilterIoOverview();
        ioOverviewFilter.SelectionChanged+=(s,e)=>{FilterIoOverview();RefreshIoOverviewFeedback();};
        var workspace=new Grid();
        ioOverviewGrid.CanUserResizeColumns=true;ioOverviewGrid.CanUserResizeRows=true;
                ioOverviewGrid.Background=Brushes.Transparent;
        ioOverviewGrid.BorderThickness=new Thickness(0);
        ioOverviewGrid.GridLinesVisibility=DataGridGridLinesVisibility.Horizontal;
        var gridHost=new Grid();
        gridHost.Children.Add(ioOverviewGrid);
        var empty=Label("读取 Viz 后显示点位");
        empty.HorizontalAlignment=HorizontalAlignment.Center;
        empty.VerticalAlignment=VerticalAlignment.Center;
        empty.IsHitTestVisible=false;
        var emptyStyle=new Style(typeof(TextBlock),empty.Style);
        emptyStyle.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed));
        var emptyTrigger=new DataTrigger{Binding=new Binding("Items.Count"){Source=ioOverviewGrid},Value=0};
        emptyTrigger.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Visible));
        emptyStyle.Triggers.Add(emptyTrigger);
        empty.Style=emptyStyle;
        gridHost.Children.Add(empty);
        var tableBody=new DockPanel();
        search.Margin=new Thickness(10,7,6,4);
        tableBody.Children.Add(search);
        tableBody.Children.Add(gridHost);
        var tablePane=Card(tableBody);tablePane.Padding=new Thickness(0);
        tablePane.CornerRadius=new CornerRadius(16);
        workspace.Children.Add(tablePane);
        var side=Card(details);
        side.Margin=new Thickness(10,0,0,0);
        side.Padding=new Thickness(12);side.CornerRadius=new CornerRadius(16);
        workspace.Children.Add(side);
        RegisterIoPanePair(workspace,tablePane,side,"io_overview",520);
        root.Children.Add(workspace);
        ioOverviewTab = new TabItem { Header="IO 总表",Tag="main",Content=root };
        I<TabControl>("Tabs").SelectionChanged+=(s,e)=>{if(e.OriginalSource==s)ResumeIoWorkspace();};
        RebuildIoOverview();
    }

    void ConfigureIoTools(Button anchor){
        var popup=new Popup { PlacementTarget=anchor, Placement=PlacementMode.Bottom, StaysOpen=false,
            AllowsTransparency=true, VerticalOffset=6 };
        var groups=new StackPanel();
        var surface=new Border { Child=groups, Padding=new Thickness(12), Width=264, CornerRadius=new CornerRadius(16),
            BorderThickness=new Thickness(1) };
        surface.SetResourceReference(Border.BackgroundProperty,"Gzc.Background.FFF2F5FA");
        surface.SetResourceReference(Border.BorderBrushProperty,"Gzc.Border.FFD4DFEA");
        popup.Child=surface;
        var actions=new List<Button>();
        Action<string,KeyValuePair<string,Action>[]> add=(title,entries)=>{
            var heading=Label(title);
            heading.Margin=new Thickness(5,6,0,3);
            heading.FontWeight=FontWeights.SemiBold;
            groups.Children.Add(heading);
            foreach(var item in entries){
                var entry=ActionButton(item.Key,()=>{popup.IsOpen=false;item.Value();});
                entry.MinHeight=34;entry.Margin=new Thickness(0,0,0,4);
                entry.HorizontalAlignment=HorizontalAlignment.Stretch;
                entry.HorizontalContentAlignment=HorizontalAlignment.Left;
                groups.Children.Add(entry);
                actions.Add(entry);
            }
        };
        add("动作与流程",new[]{
            new KeyValuePair<string,Action>("动作与动作块",()=>I<TabControl>("Tabs").SelectedItem=homeTab),
            new KeyValuePair<string,Action>("流程编辑",()=>OpenComposer("flow",null)),
            new KeyValuePair<string,Action>("动作库",()=>I<TabControl>("Tabs").SelectedItem=library),
            new KeyValuePair<string,Action>("动作示教",()=>SelectAdvanced("动作示教"))
        });
        add("点位维护",new[]{
            new KeyValuePair<string,Action>("选择 Viz 工程",ChooseIoOverviewProject),
            new KeyValuePair<string,Action>("从 Viz 重读名称",ReadIoNames),
            new KeyValuePair<string,Action>("映射核对",()=>SelectAdvanced("映射核对")),
            new KeyValuePair<string,Action>("本机 DO / DI 命名",()=>SelectAdvanced("DO 命名"))
        });
        add("布局",new[]{
            new KeyValuePair<string,Action>("还原面板大小",()=>{ResetIoAreaLayout();ResetIoPaneSizes();})
        });
        anchor.Click+=(s,e)=>{popup.IsOpen=!popup.IsOpen;if(popup.IsOpen)actions[0].Focus();};
        anchor.IsVisibleChanged+=(s,e)=>{if(!anchor.IsVisible)popup.IsOpen=false;};
        groups.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape){popup.IsOpen=false;anchor.Focus();e.Handled=true;}};
        KeyboardNavigation.SetTabNavigation(groups,KeyboardNavigationMode.Cycle);
    }

    static void SizeOverviewActions(Panel row,double width=110){
        foreach(var button in row.Children.OfType<Button>()){
            button.Width=width;button.Height=34;button.MinWidth=0;button.MinHeight=0;
            button.Padding=new Thickness(7,3,7,3);button.Margin=new Thickness(0,0,7,5);
        }
    }

    void InitIoOverviewSource() {
        try {
            var saved = Json.Read(File.ReadAllText(IoOverviewFile));
            foreach (var row in Json.Rows(Json.Value(saved,"bindings")))
                ioOverviewProjects[Json.Str(row,"root")]=Json.Str(row,"project");
            ioOverviewRoot=Json.Str(saved,"last_root");
        } catch (IOException) { } catch (ArgumentException) { }
        try { ioOverviewDrafts.AddRange(Json.Rows(Json.Value(Json.Read(File.ReadAllText(IoOverviewDraftFile)),"drafts"))); }
        catch (IOException) { } catch (ArgumentException) { }
        E<TextBox>("Solution").TextChanged+=(s,e)=>ChangeIoOverviewSolution();
        window.Loaded+=(s,e)=>ChangeIoOverviewSolution();
    }

    void ShowIoOverview() {
        I<TabControl>("Tabs").SelectedItem=ioOverviewTab;
        ResumeIoWorkspace();
    }

    void ResumeIoWorkspace() {
        if (I<TabControl>("Tabs").SelectedItem!=ioOverviewTab) return;
        UpdateIoOverviewSelection();
        RefreshIoOverviewFeedback();
    }

    async void ChangeIoOverviewSolution() {
        string selected;
        try { selected=IoFullPath(E<TextBox>("Solution").Text); }
        catch (ArgumentException) { return; }
        if (selected.Length==0 && window.IsLoaded) selected=ioOverviewRoot;
        bool changed=!IoSamePath(selected,ioOverviewRoot);
        if (changed) {
            ioOverviewPreviousTrial=ioTrialCapture;
            ioOverviewRoot=selected;
            ioOverviewSnapshot=null;
            ioOverviewRevision="";
            SetIoOverviewDifferences(new List<string>());
            ioOverviewSource.Text=selected.Length==0?"未绑定 Viz 工程":"等待读取当前方案的 Viz 工程。";
            ioOverviewSource.ToolTip=null;
            RebuildIoOverview();
            RefreshIoLinks();
            ShowIoOverview();
        }
        if (ioOverviewBusy || ioOverviewSnapshot!=null || selected.Length==0 || !window.IsLoaded) return;
        await LoadIoOverview(selected,false);
    }

    async void ChooseIoOverviewProject() {
        if (ioOverviewBusy) return;
        string root=IoFullPath(E<TextBox>("Solution").Text);
        if (root.Length==0) root=PickFolder("选择包含 .msoln 的测试或工作站方案",ioOverviewRoot);
        if (String.IsNullOrEmpty(root)) return;
        root=IoFullPath(root);
        if (!IoSamePath(root,ioOverviewRoot)) {
            ioOverviewPreviousTrial=ioTrialCapture;
            ioOverviewRoot=root;
            ioOverviewSnapshot=null;
            ioOverviewRevision="";
            SetIoOverviewDifferences(new List<string>());
            RebuildIoOverview();
            RefreshIoLinks();
        }
        await LoadIoOverview(root,true);
    }

    async void RefreshIoOverviewProject() {
        if (ioOverviewBusy) return;
        if (ioOverviewRoot.Length==0) { ChooseIoOverviewProject(); return; }
        await LoadIoOverview(ioOverviewRoot,false);
    }

    string ChooseIoOverviewFile(List<string> projects) {
        var panel = new StackPanel();
        string selected = null;
        var dialog = SceneDialog("选择要绑定的 Viz 工程",panel);
        foreach (var candidate in projects) {
            string path=candidate;
            panel.Children.Add(SLButton(Path.GetFileName(Path.GetDirectoryName(path))+" / "+Path.GetFileName(path),()=>{
                selected=path;
                dialog.DialogResult=true;
            }));
        }
        dialog.ShowDialog();
        return selected;
    }

    static string FindBoundIoOverviewFile(List<string> projects,string boundPath) {
        if (String.IsNullOrWhiteSpace(boundPath)) return null;
        var exact=projects.FirstOrDefault(path=>IoSamePath(path,boundPath));
        if (exact!=null || File.Exists(boundPath)) return exact;

        // Viz can convert the saved JSON workflow to a same-name .viz on open.
        // Follow only a declared workflow with the same stem and directory.
        string extension=Path.GetExtension(boundPath);
        if (!String.Equals(extension,".json",StringComparison.OrdinalIgnoreCase) &&
            !String.Equals(extension,".viz",StringComparison.OrdinalIgnoreCase)) return null;
        string otherExtension=String.Equals(extension,".json",StringComparison.OrdinalIgnoreCase)?".viz":".json";
        string converted=Path.ChangeExtension(boundPath,otherExtension);
        return projects.FirstOrDefault(path=>IoSamePath(path,converted));
    }

    async Task LoadIoOverview(string root,bool choose) {
        var before=choose?CaptureIoNameUndo():null;
        ioOverviewBusy=true;
        ioOverviewSource.Text="正在读取 Viz 工程…";
        UpdateIoOverviewSelection();
        try {
            var projects=await Task.Run(()=>VizProjectsInSolution(root,true));
            if (!IoSamePath(root,ioOverviewRoot)) return;
            string boundPath;
            ioOverviewProjects.TryGetValue(root,out boundPath);
            string path=choose?null:FindBoundIoOverviewFile(projects,boundPath);
            if (path==null && projects.Count==1 &&
                (choose || String.IsNullOrEmpty(boundPath))) path=projects[0];
            if (path==null && choose && projects.Count>0) path=ChooseIoOverviewFile(projects);
            if (path==null) {
                ioOverviewSource.Text=projects.Count==0?"当前方案未找到 Viz 工程。":
                    !choose && !String.IsNullOrEmpty(boundPath)?"原绑定的 Viz 工程已不在方案中，请重新选择。":
                    choose?"未更改 Viz 工程绑定。":"当前方案有多个 Viz 工程。请选择要绑定的工程。";
                return;
            }
            var snapshot=await RunIoOverviewRequest(new { action="read",project=path });
            if (!IoSamePath(root,ioOverviewRoot)) return;
            ioOverviewProjects[root]=path;
            StationWrite(IoOverviewFile,new { last_root=root,bindings=ioOverviewProjects.Select(p=>new { root=p.Key,project=p.Value }).ToArray() });
            SetIoOverviewSnapshot(snapshot);
            if(before!=null) PushIoNameUndo(before);
        } catch (Exception error) {
            if (IoSamePath(root,ioOverviewRoot)) {
                ioOverviewRevision="";
                ioOverviewSource.Text="读取未完成 · "+error.GetBaseException().Message;
            }
        } finally {
            ioOverviewBusy=false;
            UpdateIoOverviewSelection();
            if (!IoSamePath(root,ioOverviewRoot)) ChangeIoOverviewSolution();
        }
    }

    async Task<Dictionary<string,object>> RunIoOverviewRequest(object request) {
        string file=Path.Combine(cacheFolder,"io_viz_requests",Guid.NewGuid().ToString("N")+".json");
        try {
            var command=Json.Read(Json.Write(request));
            string project=IoFullPath(Json.Str(command,"project"));
            string runtime=ExportPython();
            var candidates=Process.GetProcessesByName("mmind_viz");
            int matched=0;
            var unavailable=new List<string>();
            try {
                foreach(var process in candidates){
                    if(process.HasExited)continue;
                    string suite=Path.GetDirectoryName(Path.GetDirectoryName(process.MainModule.FileName));
                    string python=Path.Combine(suite,"Communication Component","python","python.exe");
                    Dictionary<string,object> state;
                    try{state=await StationReadProcess(python,"-I -X utf8 -B "+Quote(Path.Combine(home,"程序","viz_scene_reader.py"))+" --local-project "+process.Id);}
                    catch(Exception error){if(process.HasExited)continue;unavailable.Add("Viz "+process.Id+"："+error.GetBaseException().Message);continue;}
                    string opened=Json.Str(state,"project");
                    if(opened.Length==0)continue;
                    opened=IoFullPath(opened);
                    if(!IoSamePath(opened,project)&&!IoSamePath(opened,Path.GetDirectoryName(project)))continue;
                    matched++;runtime=python;command["live_pid"]=process.Id;
                }
            } finally{foreach(var process in candidates)process.Dispose();}
            if(matched>1)throw new InvalidOperationException("多个 Viz 实例打开同一工程，请保留一个目标实例。");
            if(unavailable.Count>0&&Json.Str(command,"action")!="read")throw new InvalidOperationException("有 Viz 实例尚未核对工程，本次未写入；"+String.Join("；",unavailable));
            StationWrite(file,command);
            var result=await StationReadProcess(runtime,"-I -X utf8 -B "+Quote(Path.Combine(home,"程序","viz_io_names.py"))+" "+Quote(file));
            if(unavailable.Count>0)result["read_warning"]="未读到部分 Viz 实例的当前工程；"+String.Join("；",unavailable)+(matched==0?"。当前显示工程文件内容，可能不含未保存修改。":"。");
            return result;
        } finally {
            if (File.Exists(file)) File.Delete(file);
        }
    }

    void SetIoOverviewSnapshot(Dictionary<string,object> result) {
        string path=Json.Str(result,"path");
        if(!IoSamePath(path,Json.Str(ioOverviewSnapshot,"path"))){ioNameWriteError="";ioNameSummary="";}
        if(Json.Str(result,"file_io_revision")==Json.Str(result,"revision")){
            var portable=ioOverviewDrafts.Where(d=>IoSamePath(Json.Str(d,"project"),path)&&Json.Str(d,"revision")==Json.Str(result,"file_revision")).ToList();
            if(portable.Count>0){foreach(var draft in portable)draft["revision"]=Json.Str(result,"revision");SaveIoNameDrafts(ioOverviewDrafts.ToList());}
        }
        var differences=new List<string>();
        if (IoSamePath(path,Json.Str(ioOverviewSnapshot,"path"))) {
            var previous=IoOverviewNamesByPoint(ioOverviewSnapshot);
            var current=IoOverviewNamesByPoint(result);
            foreach (var point in previous.Keys.Union(current.Keys)) {
                string before,after;
                if (!previous.TryGetValue(point,out before)) before="无引用";
                if (!current.TryGetValue(point,out after)) after="无引用";
                if (before!=after) differences.Add(point+"  ·  "+before+" → "+after);
            }
        }
        SetIoOverviewDifferences(differences);
        ioOverviewSnapshot=result;
        ioOverviewRevision=Json.Str(result,"revision");
        ioOverviewSource.Text=(Json.Value(result,"live_source")!=null?"Viz 在线 · ":"Viz 文件 · ")+Path.GetFileName(ioOverviewRoot)+" / "+Path.GetFileNameWithoutExtension(path)+
            (differences.Count==0?"":" · "+differences.Count+" 个点位名称变化");
        ioOverviewSource.ToolTip=path;
        if(Json.Str(result,"read_warning").Length>0){ioOverviewSource.Text+=" · 有 Viz 实例未读到";ioOverviewSource.ToolTip=path+"\n"+Json.Str(result,"read_warning");}
        RebuildIoOverview();
    }

    static Dictionary<string,string> IoOverviewNamesByPoint(Dictionary<string,object> snapshot) {
        return Json.Rows(Json.Value(snapshot,"rows")).GroupBy(r=>Json.Str(r,"kind")+Json.Num(r,"port"))
            .ToDictionary(g=>g.Key,g=>String.Join(" / ",g.Select(r=>Json.Str(r,"name")).Distinct()
                .OrderBy(n=>n,StringComparer.Ordinal).Select(n=>n.Length==0?"空备注":n)));
    }

    void SetIoOverviewDifferences(List<string> changes) {
        ioOverviewDifferences=changes;
        ioOverviewChanges.IsEnabled=changes.Count>0;
        ioOverviewChanges.Visibility=changes.Count>0?Visibility.Visible:Visibility.Collapsed;
    }

    void ShowIoOverviewDifferences() {
        var list=new ListBox { ItemsSource=ioOverviewDifferences,MinHeight=160,MaxHeight=420 };
        var panel=new StackPanel();
        panel.Children.Add(list);
        SceneDialog("本次读取的 Viz 名称变化",panel).ShowDialog();
    }

    bool IoOverviewMappingMatches() {
        return ioOverviewSnapshot!=null && numberingPath.Length>0 && IoUnder(numberingPath,ioOverviewRoot);
    }

    string IoOverviewSharedName(string kind,int port) {
        string name;
        return ioSharedNames.TryGetValue(kind+port,out name)?name:"";
    }

    string IoOverviewFavoriteKey(GzcIoOverviewRow row) {
        return row.Viz && ioOverviewSnapshot!=null ? "viz|"+Json.Str(ioOverviewSnapshot,"path")+"|"+row.Kind+row.Port : PanelContext+"|"+row.Kind+row.Port;
    }

    Dictionary<string,object> IoOverviewDraft(string project,string kind,int port) {
        return ioOverviewDrafts.FirstOrDefault(d=>IoSamePath(Json.Str(d,"project"),project) && Json.Str(d,"kind")==kind && Json.Num(d,"port")==port);
    }

    void SaveIoOverviewDraft(string project,string kind,int port,Dictionary<string,object> next) {
        var previous=IoOverviewDraft(project,kind,port);
        var draftList=ioOverviewDrafts.Where(item=>item!=previous).ToList();
        if (next!=null) draftList.Add(next);
        StationWrite(IoOverviewDraftFile,new { drafts=draftList });
        ioOverviewDrafts.Clear();
        ioOverviewDrafts.AddRange(draftList);
    }

    void RebuildIoOverview() {
        if (ioOverviewGrid==null) return;
        bool boundMapping=IoOverviewMappingMatches();
        var rows=new List<GzcIoOverviewRow>();
        var names=new Dictionary<string,string>();
        var source=Json.Rows(Json.Value(ioOverviewSnapshot,"rows"));
        foreach (string kind in new[]{"DO","DI"}) {
            var numbering=kind=="DO"?doNumbering:diNumbering;
            int length=kind=="DO"?doLength:diLength;
            var livePorts=new HashSet<int>(numbering.Ports(SignalRange.Everything(),length));
            var refs=source.Where(r=>Json.Str(r,"kind")==kind).GroupBy(r=>(int)Json.Num(r,"port")).ToDictionary(g=>g.Key,g=>g.ToList());
            foreach (int port in refs.Keys.Union(boundMapping?livePorts:Enumerable.Empty<int>()).OrderBy(p=>p)) {
                List<Dictionary<string,object>> references;
                if (!refs.TryGetValue(port,out references)) references=new List<Dictionary<string,object>>();
                string[] distinct=references.Select(r=>Json.Str(r,"name").Trim()).Where(n=>n.Length>0).Distinct().ToArray();
                bool mapped=boundMapping && livePorts.Contains(port) && numbering.Source(port).Length>0;
                if (mapped && distinct.Length==1) names[kind+port]=distinct[0];
                rows.Add(new GzcIoOverviewRow { Kind=kind,Port=port,Viz=true,LivePort=mapped?port:-1,References=references,
                    Address=mapped?numbering.Address(kind,port,length):"—",Name=String.Join(" / ",distinct),
                    Status=distinct.Length>1?"备注冲突":!mapped?"待核对映射":references.Count==0?"Viz 未引用":distinct.Length==0?"无备注":"已对应" });
            }
            foreach (int port in livePorts.Where(p=>!boundMapping || numbering.Source(p).Length==0).OrderBy(p=>p)) {
                if (boundMapping && refs.ContainsKey(port)) continue;
                string local;
                signalNames.TryGetValue(NameKey(kind,port),out local);
                rows.Add(new GzcIoOverviewRow { Kind=kind,Port=port,LivePort=port,Name=local??"",Address=numbering.Address(kind,port,length),
                    References=new List<Dictionary<string,object>>(),Status=numbering.Segments==null?"PLC 直连":"待核对映射" });
            }
        }
        ioSharedNames=names;
        foreach (var channel in doChannels.Concat(diChannels).Concat(homeDo).Concat(homeDi).Concat(ioLinkDiCards).Concat(ioTrialDiCards).Distinct())
            channel.SharedName=IoOverviewSharedName(channel.Kind,channel.Port);
        string project=Json.Str(ioOverviewSnapshot,"path");
        foreach (var row in rows) {
            row.Favorite=favoriteSignals.Contains(IoOverviewFavoriteKey(row));
            row.Pending=row.Viz && IoOverviewDraft(project,row.Kind,row.Port)!=null;
        }
        ioOverviewRows=rows;
        ApplyIoNameDrafts();
        RefreshDirectSharedNames();
        RefreshIoOverviewValues(panelSnapshot);
        FilterIoOverview();
    }

    void RefreshIoOverviewValues(Dictionary<string,object> sample) {
        foreach (var row in ioOverviewRows) {
            bool output=row.Kind=="DO";
            var numbering=output?doNumbering:diNumbering;
            int port=row.LivePort<0?-1:numbering.Resolve(row.LivePort,output?doLength:diLength);
            row.Sample(port<0 || !ioHealthy || sample==null || !SnapshotPortValid(sample,output,port)?"—":
                       ((((output?lastDo:lastDi)>>port)&BigInteger.One).IsZero?"0":"1"));
        }
        var refreshEditor=ioLinkEditorReadback;
        if (refreshEditor!=null) refreshEditor(sample);
        if (ioOverviewTab!=null && I<TabControl>("Tabs").SelectedItem==ioOverviewTab) UpdateIoOverviewSelection();
    }

    void FilterIoOverview() {
        if (ioOverviewGrid==null) return;
        string context=ioOverviewRoot+"|"+Json.Str(ioOverviewSnapshot,"path")+"|"+IoLinkContext+"|"+mappingGeneration;
        bool sameContext=ioOverviewSelectionContext==context;
        var active=ioOverviewGrid.CurrentCell.Item as GzcIoOverviewRow;string activeCode=sameContext&&active!=null?active.Code:"";
        var activeColumn=ioOverviewGrid.CurrentCell.Column;
        var nameCodes=sameContext&&ioOverviewGrid.SelectedCells.Count>0&&ioOverviewGrid.SelectedCells.All(c=>Convert.ToString(c.Column.Header)=="名称")?ioOverviewGrid.SelectedCells.Select(c=>((GzcIoOverviewRow)c.Item).Code).ToArray():new string[0];
        var sorting=ioOverviewGrid.Items.SortDescriptions.ToArray();
        var selected=sameContext?new HashSet<string>(ioOverviewGrid.SelectedItems.Cast<GzcIoOverviewRow>().Select(r=>r.Code)):new HashSet<string>();
        ioOverviewSelectionContext=context;
        string term=ioOverviewSearch.Text.Trim(), filter=Convert.ToString(ioOverviewFilter.SelectedItem);
        ioOverviewRoundColumn.Visibility=filter=="本轮变化"?Visibility.Visible:Visibility.Collapsed;
        ioOverviewRoundRows=filter=="本轮变化"?IoOverviewChangedRows(CurrentIoOverviewRound()):null;
        var candidates=ioOverviewRoundRows??ioOverviewRows;
        var shown=candidates.Where(row=>(filter=="本轮变化" || filter=="全部" || filter==row.Kind || (filter=="常用" && row.Favorite) || (filter=="名称冲突"&&row.Status.Contains("备注冲突")) || (filter=="正在等待"&&IsWaitingIoRow(row)) ||
            (filter=="待核对" && (row.Pending || row.Status!="已对应" && row.Status!="PLC 直连"))) && (term.Length==0 ||
            (row.Code+" "+row.Kind+" "+row.Port+" "+row.Name+" "+row.Address+" "+row.Steps).IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0)).ToList();
        ioOverviewGrid.ItemsSource=shown;
        foreach(var sort in sorting)ioOverviewGrid.Items.SortDescriptions.Add(sort);
        foreach (var row in shown.Where(r=>selected.Contains(r.Code))) ioOverviewGrid.SelectedItems.Add(row);
        var activeRow=shown.FirstOrDefault(r=>r.Code==activeCode);
        if(activeRow!=null&&activeColumn!=null)ioOverviewGrid.CurrentCell=new DataGridCellInfo(activeRow,activeColumn);
        if(nameCodes.Length>0){var nameColumn=ioOverviewGrid.Columns.Single(c=>Convert.ToString(c.Header)=="名称");ioOverviewGrid.SelectedCells.Clear();foreach(var point in shown.Where(r=>nameCodes.Contains(r.Code)))ioOverviewGrid.SelectedCells.Add(new DataGridCellInfo(point,nameColumn));}
        UpdateIoOverviewSelection();
    }

    GzcIoOverviewRow ActiveIoOverviewRow(){return ioOverviewGrid.SelectedItems.Count==1?ioOverviewGrid.SelectedItem as GzcIoOverviewRow:ioOverviewGrid.CurrentCell.Item as GzcIoOverviewRow;}
    void ToggleIoOverviewFavorite() {
        var row=ioOverviewGrid.SelectedItems.Count>1?null:ActiveIoOverviewRow();
        if (row==null) return;
        string key=IoOverviewFavoriteKey(row);
        if (!favoriteSignals.Add(key)) favoriteSignals.Remove(key);
        SaveIoExperience();
        RebuildIoOverview();
    }

    void UpdateIoOverviewSelection() {
        if (ioOverviewGrid==null) return;
        RefreshIoNameButtons();
        int count=ioOverviewGrid.SelectedItems.Count;
        var row=count>1?null:ActiveIoOverviewRow();
        ioOverviewRename.IsEnabled=row!=null && row.References.Count>0 && !ioOverviewBusy && ioOverviewRevision.Length>0;
        ioOverviewFavorite.IsEnabled=row!=null;
        var outputs=IoOverviewSelectedOutputs();
        ioOverviewMerge.IsEnabled=outputs.Length>=2 && ioLinkPending==null;
        int current=-1;
        bool known=row!=null && outputs.Length==1 && Int32.TryParse(row.Value,out current);
        ioOverviewTry.Content=known?"试点置 "+(1-current):"试点";
        ioOverviewTry.IsEnabled=known && connected && ioHealthy && manualArmed && !running && !manualWritePending && !manualEnablePending &&
            !sequenceRequestPending && !probeBusy && !probeCommandPending && ioLinkPending==null;
        string detail=row!=null?row.Code+" · "+row.DisplayStatus+(row.Steps.Length>0?"\n"+row.Steps:""):
            count==0?"未选择点位":
            outputs.Length==count?"已选 "+count+" 个 DO，可以合并为联动。":"已选 "+count+" 个点位。联动需要来自当前 IO 配置且映射唯一的 DO。";
        if (ioOverviewDetails.Text!=detail) ioOverviewDetails.Text=detail;
    }

    GzcIoOverviewRow[] IoOverviewSelectedOutputs() {
        if (!IoOverviewHasCurrentRoute()) return new GzcIoOverviewRow[0];
        var rows=ioOverviewGrid.SelectedItems.Cast<GzcIoOverviewRow>().ToArray();
        if(rows.Length==0&&ActiveIoOverviewRow()!=null)rows=new[]{ActiveIoOverviewRow()};
        if (rows.Any(row=>row.Kind!="DO" || row.LivePort<0 || doNumbering.Source(row.LivePort).Length==0) ||
            rows.Select(row=>row.LivePort).Distinct().Count()!=rows.Length) return new GzcIoOverviewRow[0];
        return rows;
    }

    bool IoOverviewHasCurrentRoute() {
        string config=I<TextBox>("ConfigPath").Text.Trim();
        return config.Length>0 && (ioOverviewRoot.Length==0 || IoUnder(config,ioOverviewRoot) || IoUnder(numberingPath,ioOverviewRoot));
    }

    void MergeIoOverviewOutputs() {
        var rows=IoOverviewSelectedOutputs();
        if (rows.Length<2) return;
        var saved=EditIoLink(null,rows.OrderBy(row=>row.Port).Select(row=>new Signal { port=row.LivePort,value=-1 }).ToArray());
        if (saved!=null) ShowIoLinkWorkspace(saved);
    }

    void TryIoOverviewOutput() {
        if (!ioOverviewTry.IsEnabled) return;
        var row=IoOverviewSelectedOutputs().SingleOrDefault();
        int value;
        if (row==null || !Int32.TryParse(row.Value,out value)) return;
        TestIoLinkOutput(row.LivePort,value,MobileContext(),2);
    }

    DiCapture CurrentIoOverviewRound() {
        if (!IoOverviewHasCurrentRoute()) return null;
        string context=MobileContext();
        return new[] { independentCapture, ioTrialCapture==ioOverviewPreviousTrial?null:ioTrialCapture, ioLinkDisplayCapture }
            .Where(capture=>capture!=null && capture.SourceContext==context)
            .OrderByDescending(capture=>capture.Started).FirstOrDefault();
    }

    List<GzcIoOverviewRow> IoOverviewChangedRows(DiCapture capture) {
        if (capture==null) return new List<GzcIoOverviewRow>();
        var rows=ioOverviewRows.Where(row=>row.Kind=="DI" && row.LivePort>=0 &&
            capture.Changes.ContainsKey(row.LivePort)).ToList();
        foreach (var row in rows) {
            var path=capture.Changes[row.LivePort];
            row.SetRoundPath((path.Count>5?"… → ":"")+String.Join(" → ",path.Skip(Math.Max(0,path.Count-5)))+
                " · "+capture.Times[row.LivePort].ToString("0.00")+" s");
        }
        return rows;
    }

    void RefreshIoOverviewFeedback() {
        if (ioOverviewFeedback==null || I<TabControl>("Tabs").SelectedItem!=ioOverviewTab) return;
        bool changesOnly=Convert.ToString(ioOverviewFilter.SelectedItem)=="本轮变化";
        var capture=changesOnly?CurrentIoOverviewRound():
            IoOverviewHasCurrentRoute() && ioTrialCapture!=ioOverviewPreviousTrial &&
                ioTrialScope==MobileContext()?ioTrialCapture:null;
        if (changesOnly && (ioOverviewRoundRows==null || !ioOverviewRoundRows.SequenceEqual(IoOverviewChangedRows(capture))))
            FilterIoOverview();
        string status="", feedback=changesOnly?"请开始独立 DI 观察，或查看试点／联动的本轮变化。":"";
        if (capture!=null) {
            bool waiting=manualWritePending && capture.Id==lastManualRequestId;
            bool observing=capture==independentCapture?independentObserving:
                capture==ioLinkDisplayCapture?ioLinkObserving:ioTrialObserving;
            string phase=waiting?"等待读回":observing?"正在观察 DI":
                capture==ioTrialCapture?ioTrialState:capture==ioLinkDisplayCapture?ioLinkObservationState:"观察已结束";
            status=capture.Name+" · "+phase;
            feedback=changesOnly&&capture.Changes.Count>0?"":capture.FormatChanges(DiLabel);
            if (capture.Changes.Count==0) feedback=waiting||observing?"尚无 DI 变化":"本轮无 DI 变化";
        }
        if (ioOverviewRunState.Text!=status) ioOverviewRunState.Text=status;
        if (ioOverviewFeedback.Text!=feedback) ioOverviewFeedback.Text=feedback;
    }

    void EditIoOverviewName() {
        var row=ActiveIoOverviewRow();
        if (row==null || !ioOverviewRename.IsEnabled) return;
        EditIoOverviewName(row);
    }

    bool TryEditSharedIoName(IoChannel channel) {
        if (!IoOverviewMappingMatches()) return false;
        var row=ioOverviewRows.FirstOrDefault(point=>point.Viz && point.Kind==channel.Kind && point.LivePort==channel.Port && point.References.Count>0);
        if (row==null) return false;
        EditIoOverviewName(row);
        return true;
    }

    void EditIoOverviewName(GzcIoOverviewRow row) {
        RequireApplicationAccess();
        I<TabControl>("Tabs").SelectedItem=ioOverviewTab;
        BeginIoNameCell(row);
    }

}
}
