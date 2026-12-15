using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace MechMindExportTool {
public static class ExportSelection {
    public static List<string> Components(string mode,bool viz,bool vision,bool center){
        if(mode!="solution"&&mode!="logs"&&mode!="combined")throw new Exception("请选择导出内容。");
        var result=new List<string>();if(mode=="solution")return result;
        if(viz)result.Add("viz");if(vision)result.Add("vision");if(center)result.Add("center");return result;
    }
}
public partial class Tool {
    bool exportModeSync;
    string CurrentLogMode{get{return E<RadioButton>("HtmlOnly").IsChecked==true?"html":E<RadioButton>("TodayLogs").IsChecked==true?"today":customLogDates!=null&&customLogDates.IsChecked==true?"range":"all";}}
    void ValidateNoReplayProfile(){
        var choice=E<RadioButton>("RuntimeNoDataSolutionProfile");
        choice.IsChecked=true;
        if(CurrentSolutionProfile!="runtime_no_data" || E<UIElement>("OrdinaryDataSection").Visibility!=Visibility.Collapsed
            || E<UIElement>("VirtualProjectPanel").Visibility!=Visibility.Collapsed)
            throw new InvalidOperationException("无回放运行包的选项未正确切换。");
        E<RadioButton>("FullSolutionProfile").IsChecked=true;
    }
    string CurrentSolutionProfile{get{return E<RadioButton>("RuntimeNoDataSolutionProfile").IsChecked==true?"runtime_no_data":E<RadioButton>("VirtualSolutionProfile").IsChecked==true?"virtual":E<RadioButton>("BasicSolutionProfile").IsChecked==true?"basic":"full";}}
    void RefreshSolutionProfile(){RefreshOrdinaryDataVisibility();E<UIElement>("VirtualProjectPanel").Visibility=CurrentSolutionProfile=="virtual"?Visibility.Visible:Visibility.Collapsed;E<TextBlock>("SolutionProfileHint").Text=CurrentSolutionProfile=="runtime_no_data"?"保留原相机模式与配置，仅排除回放数据。":CurrentSolutionProfile=="virtual"?"只登记勾选的 Vision 工程，保留所选日期 data，并自动设为虚拟模式；运行依赖随工程收集，原方案不改。":CurrentSolutionProfile=="basic"?"沿用 BAT 的精简范围：深度学习包、普通资源目录点云、图片和机器人 .mrob 等不带；生成前可查看省略清单。":"按实际引用收集模型、读取点云、标签和脚本依赖；缺失项会提示，仍可由你选择直接导出。";if(dependencyRows.Count>0)E<TextBlock>("DependencySummary").Text="导出范围已切换，请重新检查依赖或在生成预览中查看本次范围。";}

    string CurrentExportMode{get{return E<RadioButton>("OnlySolution").IsChecked==true?"solution":E<RadioButton>("OnlyLogs").IsChecked==true?"logs":"combined";}}
    string ExportPython(){
        var p=Path.Combine(home,"运行环境","python.exe");
        if(!File.Exists(p))throw new Exception("缺少随工具附带的导出运行环境。请完整解压新版 ZIP，保留“运行环境”文件夹。");
        return p;
    }
    List<string> SelectedExportComponents(){return ExportSelection.Components(CurrentExportMode,Checked(E<CheckBox>("Viz")),Checked(E<CheckBox>("Vision")),Checked(E<CheckBox>("Center")));}
    void ChooseExportMode(string mode){
        exportModeSync=true;
        E<RadioButton>("OnlySolution").IsChecked=mode=="solution";E<RadioButton>("OnlyLogs").IsChecked=mode=="logs";E<RadioButton>("SolutionAndLogs").IsChecked=mode=="combined";
        E<CheckBox>("IncludeSolution").IsChecked=mode!="logs";exportModeSync=false;Modes();
    }
    void InitExportModes(){
        foreach(var pair in new[]{new[]{"OnlySolution","solution"},new[]{"OnlyLogs","logs"},new[]{"SolutionAndLogs","combined"}}){var selected=pair;E<RadioButton>(selected[0]).Checked+=(s,e)=>{if(!exportModeSync)ChooseExportMode(selected[1]);};}
        foreach(var name in new[]{"Viz","Vision","Center"}){E<CheckBox>(name).Checked+=(s,e)=>Modes();E<CheckBox>(name).Unchecked+=(s,e)=>Modes();}
        I<TextBox>("IoSuite").SetBinding(TextBox.TextProperty,new Binding("Text"){Source=E<TextBox>("Suite"),Mode=BindingMode.TwoWay,UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged});
        Click(io,"BrowseIoSuite",()=>{var selected=PickFolder("选择用于 PLC 通信的软件安装位置",E<TextBox>("Suite").Text);if(selected!=null)E<TextBox>("Suite").Text=NormalizeSuite(selected);});
        var mode="solution";
        try{var saved=Json.Read(File.ReadAllText(Path.Combine(settingsFolder,"settings.json")));var stored=Json.Str(saved,"exportMode");if(stored=="solution"||stored=="logs"||stored=="combined")mode=stored;}catch{}
        InitGlassLogDates();
        ChooseExportMode(mode);
        try{var saved=Json.Read(File.ReadAllText(Path.Combine(settingsFolder,"settings.json")));E<RadioButton>(Json.Str(saved,"solutionProfile")=="runtime_no_data"?"RuntimeNoDataSolutionProfile":Json.Str(saved,"solutionProfile")=="virtual"?"VirtualSolutionProfile":Json.Str(saved,"solutionProfile")=="basic"?"BasicSolutionProfile":"FullSolutionProfile").IsChecked=true;}catch{}
        InitVirtualProjectExport();InitOrdinarySolutionData();E<RadioButton>("TodayLogs").Checked+=(s,e)=>Modes();E<RadioButton>("RuntimeNoDataSolutionProfile").Checked+=(s,e)=>RefreshSolutionProfile();E<RadioButton>("VirtualSolutionProfile").Checked+=(s,e)=>RefreshSolutionProfile();E<RadioButton>("BasicSolutionProfile").Checked+=(s,e)=>RefreshSolutionProfile();E<RadioButton>("FullSolutionProfile").Checked+=(s,e)=>RefreshSolutionProfile();RefreshSolutionProfile();
    }
    void UpdateExportModeView(){
        var mode=CurrentExportMode;bool solution=mode!="logs",logs=mode!="solution";bool hasLogs=SelectedExportComponents().Count>0;
        E<UIElement>("SuiteCard").Visibility=logs&&hasLogs?Visibility.Visible:Visibility.Collapsed;
        E<UIElement>("LogsCard").Visibility=logs?Visibility.Visible:Visibility.Collapsed;
        E<UIElement>("SolutionCard").Visibility=solution?Visibility.Visible:Visibility.Collapsed;
        E<UIElement>("SolutionRow").Visibility=solution?Visibility.Visible:Visibility.Collapsed;
        E<TextBlock>("ModeLabel").Text=mode=="solution"?"只需选择方案目录和导出位置，无需软件安装位置。":mode=="logs"?"选择需要的日志组件，再指定软件位置和导出位置。":"导出便携方案，并收集所选组件的日志。";
        E<TextBlock>("SolutionHeading").Text=mode=="solution"?"02  原方案目录":"04  原方案目录";
        E<TextBlock>("OutputHeading").Text=mode=="solution"?"03  导出位置":mode=="logs"?"04  导出位置":"05  导出位置";
        bool html=E<RadioButton>("HtmlOnly").IsChecked==true;
        E<CheckBox>("CleanupHtml").ToolTip=CurrentLogMode=="today"||CurrentLogMode=="range"?"成功打包后，只清理所选日期范围内开始导出前已有且未变化的 HTML；其他日期不清理。":"删除开始导出前已有且未变化的 HTML，保留导出期间新增或更新的文件。";
        E<TextBlock>("VizDesc").Text=E<TextBlock>("VisionDesc").Text=html?"本次软件内导出的 HTML":CurrentLogMode=="today"?"今天修改的日志文件（保留整份）":CurrentLogMode=="range"?"所选日期内修改的日志文件":"logs 中的全部文件";
        E<TextBlock>("CenterDesc").Text=html?"logs 中的 HTML":CurrentLogMode=="today"?"今天修改的日志文件（保留整份）":CurrentLogMode=="range"?"所选日期内修改的日志文件":"logs 中的全部文件";
        E<TextBlock>("ExportHint").Text=mode=="solution"?"只导出方案：读取原方案、收集模型/工件库/标签及脚本依赖，在导出副本中修正地址。原工程不改动。":CurrentLogMode=="today"?"仅当日：按文件本地修改日期筛选，保留整份文件并按软件分目录；不额外触发 HTML 导出。":CurrentLogMode=="range"?"按文件本地修改日期筛选，包含起止日期，保留整份日志。":html?"仅 HTML：开始后，在所选 Viz / Vision 的日志面板点击导出，本次 HTML 与 Center HTML 放到同一文件夹。":"全部日志：直接打包所选 logs 现有文件，按软件分子文件夹。";
        if(exportProcess==null){E<TextBlock>("Status").Text="准备就绪 · "+(mode=="solution"?"只导出方案":mode=="logs"?"只导出日志":"方案 ＋ 日志");E<TextBlock>("Detail").Text="先检查并预估大小，查看结果后再决定是否生成。";}
    }
}
}
