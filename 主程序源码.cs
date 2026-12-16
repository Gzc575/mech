using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace MechMindExportTool {
public static class Json {
    public static string Write(object obj) { return new JavaScriptSerializer { MaxJsonLength=64*1024*1024, RecursionLimit=128 }.Serialize(obj); }
    public static Dictionary<string,object> Read(string text) { return new JavaScriptSerializer { MaxJsonLength=64*1024*1024, RecursionLimit=128 }.Deserialize<Dictionary<string,object>>(text); }
    public static object Value(Dictionary<string,object> d,string key,object fallback=null) { object value; return d!=null && d.TryGetValue(key,out value) ? value : fallback; }
    public static string Str(Dictionary<string,object> d,string key,string fallback="") { return Convert.ToString(Value(d,key,fallback),CultureInfo.InvariantCulture); }
    public static double Num(Dictionary<string,object> d,string key,double fallback=0) { return Convert.ToDouble(Value(d,key,fallback),CultureInfo.InvariantCulture); }
    public static bool Bool(Dictionary<string,object> d,string key,bool fallback=false) { return Convert.ToBoolean(Value(d,key,fallback),CultureInfo.InvariantCulture); }
    public static List<Dictionary<string,object>> Rows(object value) {
        var result=new List<Dictionary<string,object>>();
        var enumerable=value as IEnumerable; if(enumerable==null || value is string)return result;
        foreach(var item in enumerable) { var d=item as Dictionary<string,object>;if(d!=null)result.Add(d); }
        return result;
    }
}
public class Signal { public int port{get;set;} public int value{get;set;} }
public class SignalEdit {public string Port{get;set;}public string Value{get;set;}}
public class Step : INotifyPropertyChanged {
    public event PropertyChangedEventHandler PropertyChanged;
    public string id{get;set;}
    public string kind{get;set;}public string name{get;set;}public List<Signal> signals{get;set;}
    public double seconds{get;set;}public double timeout{get;set;}public string logic{get;set;}
    public string port_space{get;set;}public string block_id{get;set;}public int repeat{get;set;}
    public List<Step> on_true{get;set;}public List<Step> on_false{get;set;}public List<Step> on_timeout{get;set;}public List<Step> body{get;set;}
    public double write_timeout{get;set;}
    public double canvas_x{get;set;}public double canvas_y{get;set;}public bool canvas_placed{get;set;}
    string runtime="";[ScriptIgnore]public string Runtime{get{return runtime;}set{if(runtime==value)return;runtime=value;var h=PropertyChanged;if(h!=null){h(this,new PropertyChangedEventArgs("Runtime"));h(this,new PropertyChangedEventArgs("RuntimeBrush"));}}}
    [ScriptIgnore]public Brush RuntimeBrush{get{return GzcTheme.Map("Foreground",runtime.StartsWith("⚠")?Brushes.Firebrick:Brushes.SteelBlue);}}
    [ScriptIgnore]public bool autoDi{get;set;}
    [ScriptIgnore]public string type{get{return kind=="block"?"调用动作块":kind=="do"?"设置 DO":kind=="di"?"等待 DI":kind=="condition"?"DI 条件分支":kind=="loop"?"循环":"延时";}}
    [ScriptIgnore]public string content{get{return kind=="block"?"执行 "+repeat+" 次":kind=="delay"?seconds+" 秒":SignalText(signals);}}
    public Step(){id=Guid.NewGuid().ToString("N");signals=new List<Signal>();logic="all";port_space="plc";repeat=1;write_timeout=4;on_true=new List<Step>();on_false=new List<Step>();on_timeout=new List<Step>();body=new List<Step>();}
    public static string SignalText(IEnumerable<Signal> ss){return string.Join(";",ss.Select(s=>s.port+"="+s.value));}
    public static List<Signal> ParseSignals(string text){
        var result=new List<Signal>();var seen=new HashSet<int>();
        foreach(string token in Regex.Split(Regex.Replace(text.Trim(),@"\s*=\s*","="),@"[,;，；\s]+")) {
            if(token.Length==0)continue;
            var match=Regex.Match(token,@"^(?:(?:DI|DO))?(\d+)=([01])$",RegexOptions.IgnoreCase);
            int port;if(!match.Success || !int.TryParse(match.Groups[1].Value,out port))throw new Exception("信号格式应为 0=1;1=0，位号从 0 开始。");
            if(!seen.Add(port))throw new Exception("同一步不能重复填写同一个位号。");
            result.Add(new Signal{port=port,value=int.Parse(match.Groups[2].Value)});
        }
        if(result.Count==0)throw new Exception("请至少填写一个信号。");return result;
    }
    public static Step Read(Dictionary<string,object>d) {
        var s=new Step {kind=Json.Str(d,"kind"),name=Json.Str(d,"name"),seconds=Json.Num(d,"seconds"),
            timeout=Json.Num(d,"timeout"),logic=Json.Str(d,"logic","all"),port_space=Json.Str(d,"port_space","plc"),
            block_id=Json.Str(d,"block_id"),repeat=(int)Json.Num(d,"repeat",1)};
        s.canvas_x=Json.Num(d,"canvas_x");s.canvas_y=Json.Num(d,"canvas_y");s.canvas_placed=Json.Bool(d,"canvas_placed");if(Json.Str(d,"id").Length>0)s.id=Json.Str(d,"id");s.write_timeout=Json.Num(d,"write_timeout",4);
        s.on_true=Json.Rows(Json.Value(d,"on_true")).Select(Read).ToList();s.on_false=Json.Rows(Json.Value(d,"on_false")).Select(Read).ToList();s.on_timeout=Json.Rows(Json.Value(d,"on_timeout")).Select(Read).ToList();s.body=Json.Rows(Json.Value(d,"body")).Select(Read).ToList();
        foreach(var p in Json.Rows(Json.Value(d,"signals")))s.signals.Add(new Signal{port=(int)Json.Num(p,"port"),value=(int)Json.Num(p,"value")});
        return s;
    }
}
public class Block {public string id{get;set;}public string name{get;set;}public List<Step> steps{get;set;}public string family{get;set;}public int version{get;set;}public string category{get;set;}public bool favorite{get;set;}
 public Block(){steps=new List<Step>();version=1;category="block";favorite=true;}
 [ScriptIgnore]public string Label{get{return name+" · v"+version;}}
 public static Block Read(Dictionary<string,object>d){var b=new Block{id=Json.Str(d,"id"),name=Json.Str(d,"name"),family=Json.Str(d,"family"),version=(int)Json.Num(d,"version",1),category=Json.Str(d,"category","block"),favorite=Json.Bool(d,"favorite",true),steps=Json.Rows(Json.Value(d,"steps")).Select(Step.Read).ToList()};if(b.family.Length==0)b.family=b.id;return b;}
}
public class Relation {
    public string name{get;set;}public string @do{get;set;}public string di{get;set;}public string logic{get;set;}
    public double timeout{get;set;}public bool confirmed{get;set;}public string source{get;set;}
    public string do_labels{get;set;}public string di_labels{get;set;}public string port_space{get;set;}
    public static Relation Read(Dictionary<string,object>d){return new Relation{name=Json.Str(d,"name"),@do=Json.Str(d,"do"),di=Json.Str(d,"di"),logic=Json.Str(d,"logic","all"),timeout=Json.Num(d,"timeout"),confirmed=Json.Bool(d,"confirmed"),source=Json.Str(d,"source"),do_labels=Json.Str(d,"do_labels"),di_labels=Json.Str(d,"di_labels"),port_space=Json.Str(d,"port_space","plc")};}
}
public class LiveRow {public int port{get;set;}public string di{get;set;}public string @do{get;set;}}

// Direct WPF application. No PowerShell, embedded executable/script archive, self-extraction or BAT bootstrap.
public partial class Tool {
    // Retain the correction implementation for a later release, without initializing its UI or worker.
    static readonly bool CorrectionFeatureEnabled=false;
    readonly string home=DeploymentFiles.Root;
    readonly string settingsFolder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MechMindPortableExport");
    readonly bool cleanDelivery;
    Window window;FrameworkElement io;TabItem library;
    ObservableCollection<Step> steps=new ObservableCollection<Step>();
    ObservableCollection<Block> blocks=new ObservableCollection<Block>();
    ObservableCollection<Relation> relations=new ObservableCollection<Relation>();
    Process exportProcess,ioProcess;bool closing,connected,running,exportDone;
    string configFile,cancelFile,lastFolder;Button insertMain;
    readonly List<string> detailLines=new List<string>();
    static T Find<T>(FrameworkElement parent,string name) where T:class {var result=parent.FindName(name) as T;if(result==null)throw new Exception("界面缺少控件："+name);return result;}
    T E<T>(string name) where T:class{return Find<T>(window,name);}
    T I<T>(string name) where T:class{return Find<T>(io,name);}
    T B<T>(string name) where T:class{return Find<T>(library,name);}
    static bool Checked(CheckBox box){return box.IsChecked==true;}
    void Click(FrameworkElement root,string name,Action action){Find<Button>(root,name).Click+=(s,e)=>{try{action();}catch(Exception ex){if(root==io&&name=="Connect"){connectionIoPending=false;connectionIoError=ex.GetBaseException().Message;ConnectionRefresh();}var error=root.FindName("Error") as TextBlock;if(error!=null)UiStatus(error,ex.ToString(),"IO",true);else Message(ex.ToString(),root==window,true);}};}
    void OnUi(Action action){if(window.Dispatcher.HasShutdownStarted)return;window.Dispatcher.BeginInvoke(new Action(()=>{try{action();}catch(Exception ex){Message(ex.Message,false);}}));}
    FrameworkElement Load(string name){using(var stream=File.OpenRead(Path.Combine(home,"界面",name)))return (FrameworkElement)XamlReader.Load(stream);}
    Window Dialog(string name){var w=(Window)Load(name);w.WindowStartupLocation=WindowStartupLocation.CenterOwner;if(window.IsVisible)w.Owner=window;w.Resources.MergedDictionaries.Add(window.Resources);return w;}
    void Message(string text,bool export=false,bool error=false){
        if(export){UiStatus(E<TextBlock>("Detail"),text,"方案导出",error);detailLines.Add(DateTime.Now.ToString("HH:mm:ss")+"  "+text);if(detailLines.Count>100)detailLines.RemoveAt(0);E<TextBlock>("Detail").ToolTip=string.Join("\n",detailLines);}
        else UiStatus(I<TextBlock>("Message"),text,"IO",error);
    }
    static double Number(string text,string name){double v;if(!double.TryParse(text,NumberStyles.Float,CultureInfo.CurrentCulture,out v)||double.IsNaN(v)||double.IsInfinity(v)||v<0)throw new Exception(name+"须为大于等于 0 的有限数字。");return v;}
    static int Positive(string text,string name){int v;if(!int.TryParse(text,out v)||v<1)throw new Exception(name+"须为正整数。");return v;}
    string NormalizeSuite(string path){path=path.Trim().Trim('"').TrimEnd('\\','/');if(File.Exists(path))path=Path.GetDirectoryName(path);var leaf=Path.GetFileName(path);if(new[]{"Mech-Viz","Mech-Vision","Communication Component"}.Contains(leaf))path=Path.GetDirectoryName(path);return path;}
    string Suite{get{return NormalizeSuite(E<TextBox>("Suite").Text);}}
    string Python(){string p=Path.Combine(Suite,"Communication Component","python","python.exe");if(!File.Exists(p))throw new Exception("请先选择正确的软件安装位置，需包含通信组件自带的 Python。");return p;}
    string PickFolder(string description,string current){using(var d=new System.Windows.Forms.FolderBrowserDialog()){d.Description=description;d.ShowNewFolderButton=true;if(Directory.Exists(current))d.SelectedPath=current;return d.ShowDialog()==System.Windows.Forms.DialogResult.OK?d.SelectedPath:null;}}
    string PickFile(string filter,bool save=false){
        if(save){var d=new SaveFileDialog{Filter=filter,AddExtension=true,OverwritePrompt=true};return d.ShowDialog(window)==true?d.FileName:null;}
        var o=new OpenFileDialog{Filter=filter,CheckFileExists=true};return o.ShowDialog(window)==true?o.FileName:null;
    }
    static string Quote(string value){return "\""+value.Replace("\"","\\\"")+"\"";}
    Process StartWorker(string script,string args,Action<Dictionary<string,object>> handler,Action<int> exited){return StartWorker(script,args,handler,exited,null);}
    Process StartWorker(string script,string args,Action<Dictionary<string,object>> handler,Action<int> exited,Action<string> stderrHandler,string runtime=null){
        string path=Path.Combine(home,"程序",script);if(!File.Exists(path))throw new Exception("缺少程序文件："+path+"。请完整解压 ZIP。");
        var start=new ProcessStartInfo(runtime??((script=="bundle_export.py"||script=="robot_control.py")?ExportPython():script=="mobile_control.py"?MobilePython():Python()),"-I -X utf8 -B "+Quote(path)+" "+args){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8,WorkingDirectory=home};
        start.EnvironmentVariables["PYTHONIOENCODING"]="utf-8";
        var p=new Process{StartInfo=start};p.Start();
        Task.Run(async ()=>{
            var errors=p.StandardError.ReadToEndAsync();
            string line;while((line=await p.StandardOutput.ReadLineAsync())!=null){try{var obj=Json.Read(line);OnUi(()=>handler(obj));}catch{var captured=line;OnUi(()=>Message(captured,script=="bundle_export.py"));}}
            p.WaitForExit();var stderr=await errors;var code=p.ExitCode;
            OnUi(()=>{if(stderr.Length>0){if(stderrHandler!=null)stderrHandler(stderr);else Message(stderr,script=="bundle_export.py");}exited(code);});
        });return p;
    }
    void EnsureIo(){if(ioProcess!=null && !ioProcess.HasExited)return;ioProcess=StartWorker("plc_io_tool.py","",IoEvent,code=>{ioProcess.Dispose();ioProcess=null;connected=false;running=false;FinishIoConfigurationRead("IO 配置读取未完成，进程已结束。");if(connectionIoPending){connectionIoPending=false;connectionIoError="IO通信进程已结束，请查看连接详情。";}ConnectionRefresh();SetIoState();I<TextBlock>("Connection").Text="未连接";if(closing)TryClose();});}
    void Send(object obj){ApplicationIoGuard(obj);if(ioProcess==null||ioProcess.HasExited)throw new Exception("通信进程未启动，请先读取配置或连接 PLC。");var bytes=Encoding.UTF8.GetBytes(Json.Write(obj)+"\n");ioProcess.StandardInput.BaseStream.Write(bytes,0,bytes.Length);ioProcess.StandardInput.BaseStream.Flush();}
    object ConfigCommand(string action,string path){return new {action=action,path=path,suite=Suite,config_path=I<TextBox>("ConfigPath").Text,mapping_path=I<TextBox>("MappingPath").Text,hub_address=I<TextBox>("IoHubAddress").Text};}
    void CommitRelations(){I<DataGrid>("Relations").CommitEdit(DataGridEditingUnit.Cell,true);I<DataGrid>("Relations").CommitEdit(DataGridEditingUnit.Row,true);}
    void SetIoState(){
        I<Button>("Connect").IsEnabled=!connected&&pendingIoConfiguration==null;I<Button>("Disconnect").IsEnabled=connected;
        I<Button>("Run").IsEnabled=connected&&!running;I<Button>("Stop").IsEnabled=running;
        foreach(string name in new[]{"ConfigPath","BrowseConfig","ReadConfig","MappingPath","BrowseMapping","IoHubAddress"})Find<UIElement>(io,name).IsEnabled=!connected&&pendingIoConfiguration==null;
        foreach(string name in new[]{"AddStep","EditStep","DeleteStep","Up","Down","SaveFlow","LoadFlow","Repeat","Continuous","Interval","ImportViz","AddRelation","DeleteRelation","AddAction","Relations"})Find<UIElement>(io,name).IsEnabled=!running;
        foreach(string name in new[]{"NewBlock","EditBlock","DeleteBlock","InsertBlock","ExportBlock"})B<Button>(name).IsEnabled=!running;
        insertMain.IsEnabled=!running;
        ManualAvailability();
    }
    void IoEvent(Dictionary<string,object> ev){
        ioRefreshDepth++;try{
        ConnectionIoEvent(ev);string type=Json.Str(ev,"type"),msg=Json.Str(ev,"message");if(msg.Length>0)Message(msg,false,(new[]{"error","io_error","sequence_error","manual_error"}.Contains(type)||type=="manual_result"&&!Json.Bool(ev,"confirmed")));
        if(type=="config"){var cfg=Json.Value(ev,"config") as Dictionary<string,object>;string kind=Json.Str(cfg,"plc_type");var details=Json.Value(cfg,kind) as Dictionary<string,object>;I<TextBlock>("ConfigInfo").Text=(kind=="ab"?"Allen-Bradley":"Siemens")+" · "+Json.Str(details,"ip");}
        if(type=="connected"||type=="state"){
        if(type=="connected"){connected=true;ioReadOnly=Json.Bool(ev,"read_only");ioReadOnlyReason=Json.Str(ev,"read_only_reason");SetIoState();}
            var di=BigInteger.Parse(Json.Str(ev,"di"));var dout=BigInteger.Parse(Json.Str(ev,"do"));int ni=(int)Json.Num(ev,"di_length"),no=(int)Json.Num(ev,"do_length");
            UpdateManualSnapshot(ev,di,dout,ni,no);I<TextBlock>("Connection").Text="已连接 · "+Json.Str(ev,"mode")+" · DI "+ni+" / DO "+no;
        }
        if(type=="relations")foreach(var r in Json.Rows(Json.Value(ev,"relations"))){var relation=Relation.Read(r);if(!relations.Any(x=>x.@do==relation.@do&&x.di==relation.di&&x.timeout==relation.timeout))relations.Add(relation);}
        if(type=="running")running=true;
        if(new[]{"sequence_done","sequence_stopped","sequence_error"}.Contains(type))running=false;
        if(type=="disconnected"){connected=false;running=false;ioReadOnly=false;I<TextBlock>("Connection").Text="未连接";}
        if(type=="running"||type=="disconnected"||type.StartsWith("sequence_"))SetIoState();
        if(type=="io_error"){I<TextBlock>("Connection").Text="连接或 IO 刷新异常";I<Button>("Run").IsEnabled=false;}
        ManualEvent(ev);
        if(type=="io_mapping")FinishIoConfigurationRead("");
        else if(type=="error"&&Json.Str(ev,"action")=="config")FinishIoConfigurationRead(Json.Str(ev,"message","IO 配置读取失败。"));
        ExperienceEvent(ev);IoTimelinePacket(ev);
        }finally{EndIoRefresh();IoAuditPacket(ev);}
    }
    object Plan(IEnumerable<Step> selected=null){return new {steps=(selected??steps).ToArray(),blocks=blocks.ToArray(),repeat=Checked(I<CheckBox>("Continuous"))?0:Positive(I<TextBox>("Repeat").Text,"循环次数"),interval=Number(I<TextBox>("Interval").Text,"循环间隔")};}
    void SaveSettings(string solutionOverride=null){StationWrite(Path.Combine(settingsFolder,"settings.json"),new{suite=E<TextBox>("Suite").Text,exportMode=CurrentExportMode,solutionProfile=CurrentSolutionProfile,output=E<TextBox>("Output").Text,solution=solutionOverride??E<TextBox>("Solution").Text,viz=Checked(E<CheckBox>("Viz")),vision=Checked(E<CheckBox>("Vision")),center=Checked(E<CheckBox>("Center")),includeSolution=Checked(E<CheckBox>("IncludeSolution")),logMode=CurrentLogMode=="range"?"all":CurrentLogMode});}
    void LoadSettings(){
        E<TextBox>("Suite").Text="";
        E<TextBox>("Output").Text=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"MECH-GZC导出");
        I<TextBox>("ConfigPath").Text="";
        try{var d=Json.Read(File.ReadAllText(Path.Combine(settingsFolder,"settings.json")));foreach(var pair in new[]{new[]{"Suite","suite"},new[]{"Output","output"},new[]{"Solution","solution"}}){if(Json.Str(d,pair[1]).Length>0)E<TextBox>(pair[0]).Text=Json.Str(d,pair[1]);}foreach(var pair in new[]{new[]{"Viz","viz"},new[]{"Vision","vision"},new[]{"Center","center"},new[]{"IncludeSolution","includeSolution"}})if(d.ContainsKey(pair[1]))E<CheckBox>(pair[0]).IsChecked=Json.Bool(d,pair[1]);E<RadioButton>("HtmlOnly").IsChecked=Json.Str(d,"logMode")=="html";E<RadioButton>("TodayLogs").IsChecked=Json.Str(d,"logMode")=="today";}catch{}
        try{var d=Json.Read(File.ReadAllText(Path.Combine(settingsFolder,"io_settings.json")));if(Json.Str(d,"configPath").Length>0)I<TextBox>("ConfigPath").Text=Json.Str(d,"configPath");I<TextBox>("MappingPath").Text=Json.Str(d,"mappingPath");I<TextBox>("IoHubAddress").Text=Json.Str(d,"hubAddress");}catch{}
    }
    void Modes(){UpdateExportModeView();}
    void ExportBusy(bool busy){foreach(string name in new[]{"ExportModeRow","SolutionProfileRow","Suite","BrowseSuite","ComponentsGrid","LogModeRow","IncludeSolution","Solution","BrowseSolution","Output","BrowseOutput","Start","DependencyReviewPanel","AllowMissingDependencies","OrdinaryDataSection"})E<UIElement>(name).IsEnabled=!busy;E<Button>("Cancel").IsEnabled=busy;}
    void ExportEvent(Dictionary<string,object> ev){
        if(ev.ContainsKey("percent")){E<ProgressBar>("Progress").Value=Json.Num(ev,"percent");E<TextBlock>("Percent").Text=((int)Json.Num(ev,"percent"))+"%";}
        var msg=Json.Str(ev,"message");if(msg.Length>0)Message(msg,true);var type=Json.Str(ev,"type");
        if(type=="dependencies")ReadDependencyReport((Dictionary<string,object>)ev["report"]);
        if(type=="preview")ShowExportPreview(ev);
        if(type=="ready")E<TextBlock>("Status").Text="等待软件内导出 HTML（最多 15 分钟）";
        if(type=="phase")E<TextBlock>("Status").Text=msg;
        if(type=="native"){string n=Json.Str(ev,"component")=="viz"?"VizState":"VisionState";E<TextBlock>(n).Text="✓ 本次原生 HTML 已收集";}
        if(type=="error"){RecordUiIssue(msg,"方案导出");exportFailureReason=msg;E<TextBlock>("Status").Text="导出失败："+msg.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();E<TextBlock>("Detail").Text=msg;ShowExportFailure(msg);}
        if(type=="cancelled")E<TextBlock>("Status").Text=msg.Length>0?msg:"已取消导出";
        if(type=="done"){
            exportDone=true;lastFolder=Json.Str(ev,"folder");E<Button>("OpenOutput").IsEnabled=true;E<TextBlock>("Status").Text="导出完成 · ZIP 完整性校验通过";
            var selected=Json.Value(ev,"components") as IEnumerable;if(selected!=null)foreach(var item in selected){var n=Convert.ToString(item)=="viz"?"VizState":Convert.ToString(item)=="vision"?"VisionState":"CenterState";E<TextBlock>(n).Text="✓ 已收集";}
            Message("压缩包："+Json.Str(ev,"zip"),true);
            var cleanup=Json.Value(ev,"cleanup") as Dictionary<string,object>;if(cleanup!=null){Func<string,int> count=k=>{var a=Json.Value(cleanup,k) as ICollection;return a==null?0:a.Count;};E<TextBlock>("Status").Text="导出完成 · 清理旧 HTML "+count("deleted")+" 份，保留变化文件 "+count("preserved")+" 份，未删除 "+count("skipped")+" 份";foreach(var item in Json.Rows(Json.Value(cleanup,"skipped")))Message("未删除："+Json.Str(item,"path")+"；"+Json.Str(item,"reason"),true);}
            if(Json.Bool(ev,"incomplete")){E<TextBlock>("Status").Text=Json.Bool(ev,"force_export")?"已直接导出不完整包 · 未通过检查 "+Json.Num(ev,"problem_count",Json.Num(ev,"missing_count"))+" 处":"已导出不完整方案 · 缺失引用 "+Json.Num(ev,"missing_count")+" 处";Message("包内已附检查未通过原因；文件已打包不代表完整可运行。压缩包："+Json.Str(ev,"zip"),true);}
            if(Json.Num(ev,"data_excluded_ref_count")>0){if(!Json.Bool(ev,"incomplete"))E<TextBlock>("Status").Text="导出完成 · "+Json.Num(ev,"data_excluded_ref_count")+" 处引用的 data 按选择省略";Message("本次采集 data："+Json.Num(ev,"data_file_count")+" 文件，"+ExportSize(Json.Num(ev,"data_bytes"))+"。未选引用详见包内 data导出清单.json；相关虚拟回放可能缺少输入。",true);}
        }
    }
    void StartExport(){
        var selected=SelectedExportComponents();
        var solution=Checked(E<CheckBox>("IncludeSolution"))?E<TextBox>("Solution").Text.Trim().Trim('"'):"";
        if(Checked(E<CheckBox>("IncludeSolution"))&&solution.Length==0)throw new Exception("请选择原方案目录。");
        if(selected.Count==0&&solution.Length==0)throw new Exception("请至少选择一种导出内容。");
        if(E<TextBox>("Output").Text.Trim().Length==0)throw new Exception("请选择导出位置。");
        if(selected.Count>0&&CurrentLogMode=="range"&&logFrom.Date>logThrough.Date)throw new Exception("结束日期不能早于起始日期。");
        ExportPython();if(selected.Count>0&&!Directory.Exists(Suite))throw new Exception("导出日志需要选择正确的软件安装目录。");SaveSettings();Directory.CreateDirectory(Path.Combine(cacheFolder,"runs"));
        string id=Guid.NewGuid().ToString("N");configFile=Path.Combine(cacheFolder,"runs",id+".json");cancelFile=Path.Combine(cacheFolder,"runs",id+".cancel");exportDecisionFile=Path.Combine(cacheFolder,"runs",id+".decision");
        File.WriteAllText(configFile,Json.Write(new{suite=selected.Count>0?Suite:"",components=selected,solution=solution,solution_profile=CurrentSolutionProfile,selected_projects=SelectedVirtualProjects(),data_selection=SelectedOrdinaryData(),output=E<TextBox>("Output").Text.Trim().Trim('"'),log_mode=selected.Count>0?CurrentLogMode:"all",log_from=LogDateArgument(logFrom),log_through=LogDateArgument(logThrough),cleanup_html=Checked(E<CheckBox>("CleanupHtml")),allow_missing_dependencies=solution.Length>0&&Checked(E<CheckBox>("AllowMissingDependencies")),dependency_overrides=solution.Length>0?DependencyOverrides():new object[0],decision_file=exportDecisionFile}),new UTF8Encoding(false));
        exportDone=false;exportFailureReason="";E<Button>("OpenOutput").IsEnabled=false;E<ProgressBar>("Progress").Value=0;E<TextBlock>("Percent").Text="0%";E<TextBlock>("Status").Text="正在检查并预估大小…";
        try {exportProcess=StartWorker("bundle_export.py","--config "+Quote(configFile)+" --cancel "+Quote(cancelFile),ExportEvent,code=>{exportProcess.Dispose();exportProcess=null;ExportBusy(false);if(!exportDone&&code!=3&&exportFailureReason.Length==0)E<TextBlock>("Status").Text="检查或导出未完成，请查看提示";foreach(var p in new[]{configFile,cancelFile,exportDecisionFile})if(File.Exists(p))File.Delete(p);if(closing)TryClose();});ExportBusy(true);}catch{if(File.Exists(configFile))File.Delete(configFile);throw;}
    }
    void AddManual(ObservableCollection<Step> rows){
        var step=EditStep(null);if(step==null)return;
        CommitRelations();var matched=step.kind=="do"&&step.autoDi?relations.Where(r=>r.confirmed&&Canonical(r.@do)==Canonical(Step.SignalText(step.signals))).ToArray():new Relation[0];
        if(matched.Length>1)throw new Exception("存在多个反馈候选，请在“动作与反馈 DI”选择具体关系。");
        rows.Add(step);if(matched.Length==1){var r=matched[0];rows.Add(new Step{kind="di",name=r.name+" 反馈",signals=Step.ParseSignals(r.di),logic=r.logic,timeout=r.timeout});}
    }
    static string Canonical(string text){return string.Join(";",Step.ParseSignals(text).OrderBy(s=>s.port).Select(s=>s.port+"="+s.value));}
    Step EditStep(Step existing){
        var w=Dialog("步骤编辑.xaml");var rows=new ObservableCollection<SignalEdit>();var grid=Find<DataGrid>(w,"Signals");grid.ItemsSource=rows;((DataGridComboBoxColumn)grid.Columns[1]).ItemsSource=new[]{"0","1"};
        var kind=Find<ComboBox>(w,"Kind");var logic=Find<ComboBox>(w,"Logic");var seconds=Find<TextBox>(w,"Seconds");var auto=Find<CheckBox>(w,"AutoDi");kind.SelectedIndex=0;logic.SelectedIndex=0;
        if(existing!=null){Find<TextBox>(w,"Name").Text=existing.name;kind.SelectedIndex=Array.IndexOf(new[]{"do","di","delay"},existing.kind);logic.SelectedIndex=existing.logic=="any"?1:0;seconds.Text=(existing.kind=="delay"?existing.seconds:existing.timeout).ToString(CultureInfo.CurrentCulture);auto.IsChecked=false;foreach(var s in existing.signals)rows.Add(new SignalEdit{Port=s.port.ToString(),Value=s.value.ToString()});}
        if(rows.Count==0)rows.Add(new SignalEdit{Port="",Value="1"});
        Action update=()=>{string k=(string)((ComboBoxItem)kind.SelectedItem).Tag;var v=k=="delay"?Visibility.Collapsed:Visibility.Visible;grid.Visibility=v;Find<UIElement>(w,"SignalButtons").Visibility=v;Find<UIElement>(w,"SignalLabel").Visibility=v;Find<UIElement>(w,"TimeRow").Visibility=k=="do"?Visibility.Collapsed:Visibility.Visible;logic.Visibility=k=="di"?Visibility.Visible:Visibility.Collapsed;auto.Visibility=k=="do"?Visibility.Visible:Visibility.Collapsed;Find<TextBlock>(w,"TimeLabel").Text=k=="delay"?"延时（秒）":"超时（秒，0 为一直等待）";};kind.SelectionChanged+=(s,e)=>update();update();
        Click(w,"AddSignal",()=>rows.Add(new SignalEdit{Port="",Value="1"}));Click(w,"RemoveSignal",()=>{var r=grid.SelectedItem as SignalEdit;if(r!=null)rows.Remove(r);});Find<Button>(w,"Cancel").Click+=(s,e)=>w.DialogResult=false;
        Step result=null;
        Find<Button>(w,"Save").Click+=(s,e)=>{try{grid.CommitEdit(DataGridEditingUnit.Cell,true);grid.CommitEdit(DataGridEditingUnit.Row,true);string k=(string)((ComboBoxItem)kind.SelectedItem).Tag;var ss=k=="delay"?new List<Signal>():Step.ParseSignals(string.Join(";",rows.Select(r=>r.Port+"="+r.Value)));double t=k=="do"?0:Number(seconds.Text,"时间");var name=Find<TextBox>(w,"Name").Text.Trim();result=new Step{kind=k,name=name.Length>0?name:Convert.ToString(((ComboBoxItem)kind.SelectedItem).Content),signals=ss,timeout=t,seconds=t,logic=(string)((ComboBoxItem)logic.SelectedItem).Tag,autoDi=Checked(auto)};w.DialogResult=true;}catch(Exception ex){Find<TextBlock>(w,"Error").Text=ex.Message;}};
        return w.ShowDialog()==true?result:null;
    }
    Step SelectBlock(string exclude="",Step existing=null){
        var available=blocks.Where(b=>b.id!=exclude).ToArray();if(available.Length==0)throw new Exception("请先在动作块库中新建可引用的动作块。");
        var w=Dialog("动作块选择.xaml");var combo=Find<ComboBox>(w,"Block");combo.ItemsSource=available;combo.SelectedIndex=0;
        if(existing!=null){combo.SelectedItem=available.FirstOrDefault(b=>b.id==existing.block_id)??available[0];Find<TextBox>(w,"Repeat").Text=existing.repeat.ToString();}
        Step result=null;Find<Button>(w,"Save").Click+=(s,e)=>{try{int n=Positive(Find<TextBox>(w,"Repeat").Text,"动作块执行次数");var b=(Block)combo.SelectedItem;result=new Step{kind="block",block_id=b.id,name=b.name,repeat=n};w.DialogResult=true;}catch(Exception ex){Find<TextBlock>(w,"Error").Text=ex.Message;}};return w.ShowDialog()==true?result:null;
    }
    void EditSelected(DataGrid grid,ObservableCollection<Step> rows,string exclude=""){var old=grid.SelectedItem as Step;if(old==null)return;var item=old.kind=="block"?SelectBlock(exclude,old):EditStep(old);if(item!=null)rows[rows.IndexOf(old)]=item;}
    static void CheckGraph(IEnumerable<Block> library){
        var byId=new Dictionary<string,Block>();foreach(var b in library){if(string.IsNullOrWhiteSpace(b.id)||byId.ContainsKey(b.id))throw new Exception("动作块标识缺失或重复。");byId.Add(b.id,b);}
        Action<string,List<string>> visit=null;visit=(id,stack)=>{if(stack.Count>32)throw new Exception("动作块嵌套超过 32 层。");if(stack.Contains(id))throw new Exception("动作块存在循环引用。");if(!byId.ContainsKey(id))throw new Exception("引用的动作块不存在。");var next=new List<string>(stack){id};foreach(var s in WalkSteps(byId[id].steps))if(s.kind=="block")visit(s.block_id,next);};foreach(var id in byId.Keys)visit(id,new List<string>());
    }
    Block EditBlock(Block original){
        var w=Dialog("动作块编辑.xaml");Find<TextBox>(w,"Name").Text=original.name;var rows=new ObservableCollection<Step>(original.steps);var grid=Find<DataGrid>(w,"Steps");grid.ItemsSource=rows;Block result=null;
        Click(w,"Add",()=>AddManual(rows));Click(w,"Nest",()=>{var s=SelectBlock(original.id);if(s!=null)rows.Add(s);});Click(w,"Edit",()=>EditSelected(grid,rows,original.id));Click(w,"Delete",()=>{var s=grid.SelectedItem as Step;if(s!=null)rows.Remove(s);});Click(w,"Up",()=>Move(grid,rows,-1));Click(w,"Down",()=>Move(grid,rows,1));Find<Button>(w,"Cancel").Click+=(s,e)=>w.DialogResult=false;
        Find<Button>(w,"Save").Click+=(s,e)=>{try{string name=Find<TextBox>(w,"Name").Text.Trim();if(name.Length==0||rows.Count==0)throw new Exception("动作块需要名称和至少一个步骤。");var candidate=new Block{id=original.id,name=name,steps=rows.ToList()};CheckGraph(blocks.Where(b=>b.id!=candidate.id).Concat(new[]{candidate}));result=candidate;w.DialogResult=true;}catch(Exception ex){Find<TextBlock>(w,"Error").Text=ex.Message;}};
        return w.ShowDialog()==true?result:null;
    }
    static void Move(DataGrid grid,ObservableCollection<Step> rows,int delta){int i=grid.SelectedIndex;if(i>=0&&i+delta>=0&&i+delta<rows.Count){rows.Move(i,i+delta);grid.SelectedIndex=i+delta;}}
    void SaveFlow(){CommitRelations();CheckGraph(blocks);string p=PickFile("IO流程 (*.json)|*.json",true);if(p==null)return;File.WriteAllText(p,Json.Write(new{version=2,steps=steps.ToArray(),blocks=blocks.ToArray(),relations=relations.ToArray(),repeat=I<TextBox>("Repeat").Text,continuous=Checked(I<CheckBox>("Continuous")),interval=I<TextBox>("Interval").Text}),new UTF8Encoding(false));if(!trackedFlows.Contains(p))trackedFlows.Add(p);SaveWorkspace();Message("流程及动作块已保存。");}
    void LoadFlow(){
        if(running)throw new Exception("请先停止流程。");string p=PickFile("IO流程 (*.json)|*.json");if(p==null)return;LoadFlowFile(p);
    }
    void LoadFlowFile(string p){if(running)throw new Exception("请先停止流程。");var data=Json.Read(File.ReadAllText(p));int version=(int)Json.Num(data,"version");if(version!=1&&version!=2&&version!=3)throw new Exception("不是本工具的 IO 流程文件。");
        var nextBlocks=Json.Rows(Json.Value(data,"blocks")).Select(Block.Read).ToArray();CheckGraph(nextBlocks);
        var nextSteps=Json.Rows(Json.Value(data,"steps")).Select(Step.Read).ToArray();if(WalkSteps(nextSteps).Any(s=>s.kind=="block"&&!nextBlocks.Any(b=>b.id==s.block_id)))throw new Exception("流程引用的动作块不存在。");
        var nextRelations=Json.Rows(Json.Value(data,"relations")).Select(Relation.Read).ToArray();if(composerDirty&&window.IsVisible){var decision=MessageBox.Show(window,"当前草稿尚未保存，先保存再载入吗？","载入流程",MessageBoxButton.YesNoCancel);if(decision==MessageBoxResult.Cancel)return;if(decision==MessageBoxResult.Yes){SaveComposer();if(composerDirty)return;}}composerDirty=false;blocks.Clear();foreach(var b in nextBlocks)blocks.Add(b);steps.Clear();foreach(var s in nextSteps)steps.Add(s);relations.Clear();foreach(var r in nextRelations)relations.Add(r);
        I<TextBox>("Repeat").Text=Json.Str(data,"repeat","1");I<CheckBox>("Continuous").IsChecked=Json.Bool(data,"continuous");I<TextBox>("Interval").Text=Json.Str(data,"interval","0");if(!trackedFlows.Contains(p))trackedFlows.Add(p);SaveWorkspace();RefreshHomeLibrary();OpenComposer("flow",null);Message("流程及动作块已载入，尚未执行。");
    }
    void InitIo(){
        I<DataGrid>("Steps").ItemsSource=steps;I<DataGrid>("Relations").ItemsSource=relations;B<DataGrid>("Blocks").ItemsSource=blocks;
        var logic=(DataGridComboBoxColumn)I<DataGrid>("Relations").Columns[3];logic.DisplayMemberPath="label";logic.SelectedValuePath="key";logic.ItemsSource=new[]{new{label="全部满足",key="all"},new{label="任一满足",key="any"}};
        insertMain=new Button{Content="插入动作块",Margin=new Thickness(0,0,7,6)};((Panel)I<Button>("AddStep").Parent).Children.Add(insertMain);insertMain.Click+=(s,e)=>{try{var selected=SelectBlock();if(selected!=null)steps.Add(selected);}catch(Exception ex){Message(ex.Message);}};
        Click(io,"BrowseConfig",()=>{var p=PickFile("PLC配置 (*.json)|*.json");if(p!=null)I<TextBox>("ConfigPath").Text=p;});Click(io,"BrowseMapping",()=>{var p=PickFile("IO映射 (*.json)|*.json");if(p!=null)I<TextBox>("MappingPath").Text=p;});
        Click(io,"ReadConfig",ReadIoConfiguration);
        Click(io,"Connect",()=>{
            if(pendingIoConfiguration!=null)throw new InvalidOperationException("请等 IO 配置读取完成后再连接。");
            if(BoardHasDevice||directConnected||directBusy)throw new InvalidOperationException("请先断开 IO 总表或 IO 直连。");
            string path=I<TextBox>("ConfigPath").Text;
            if (StationIoRoot.Length==0) {ShowSetupWorkspace();return;}
            if (StationIoNeedsConfiguration()) {
                OpenIoConfiguration();
                return;
            }
            ConnectionIoBegin();
            EnsureIo();
            Send(ConfigCommand("connect",path));
            SaveLocalIoConfiguration();
            Message("正在连接 IO…");
        });
        Click(io,"Disconnect",()=>Send(new{action="disconnect"}));Click(io,"AddStep",()=>AddManual(steps));Click(io,"EditStep",()=>EditSelected(I<DataGrid>("Steps"),steps));Click(io,"DeleteStep",()=>{var s=I<DataGrid>("Steps").SelectedItem as Step;if(s!=null)steps.Remove(s);});Click(io,"Up",()=>Move(I<DataGrid>("Steps"),steps,-1));Click(io,"Down",()=>Move(I<DataGrid>("Steps"),steps,1));Click(io,"SaveFlow",SaveFlow);Click(io,"LoadFlow",LoadFlow);
        I<Button>("ImportViz").Content="选择方案导入 Viz 配置";Click(io,"ImportViz",()=>ImportVizFromSolution("import_viz"));
        Click(io,"AddRelation",()=>relations.Add(new Relation{name="新动作",@do="",di="",logic="all",timeout=10,source="手动配置",port_space="plc"}));Click(io,"DeleteRelation",()=>{var r=I<DataGrid>("Relations").SelectedItem as Relation;if(r!=null)relations.Remove(r);});
        Click(io,"AddAction",()=>{CommitRelations();var r=I<DataGrid>("Relations").SelectedItem as Relation;if(r==null||!r.confirmed)throw new Exception("请选择并核对 PLC 实际位及条件，再勾选已核对。");var dout=Step.ParseSignals(r.@do);var din=Step.ParseSignals(r.di);if(r.logic!="all"&&r.logic!="any")throw new Exception("请选择全部满足或任一满足。");if(double.IsNaN(r.timeout)||double.IsInfinity(r.timeout)||r.timeout<0)throw new Exception("超时时间无效。");steps.Add(new Step{kind="do",name=r.name,signals=dout});steps.Add(new Step{kind="di",name=r.name+" 反馈",signals=din,logic=r.logic,timeout=r.timeout});OpenComposer("flow",null);});
        Click(io,"Run",ExecuteCurrentFlow);Click(io,"Stop",()=>Send(new{action="stop"}));
        Click(library,"NewBlock",()=>OpenComposer("block",null));
        Click(library,"EditBlock",()=>{var item=B<DataGrid>("Blocks").SelectedItem as Block;if(item!=null)OpenComposer(item.category,item);});
        Click(library,"DeleteBlock",()=>{var item=B<DataGrid>("Blocks").SelectedItem as Block;if(item==null)return;if(WalkSteps(steps.Concat(blocks.SelectMany(x=>x.steps))).Any(row=>row.kind=="block"&&row.block_id==item.id))throw new Exception("动作块仍被引用，请先移除对应引用。");blocks.Remove(item);SaveWorkspace();RefreshHomeLibrary();});
        Click(library,"InsertBlock",()=>{var item=B<DataGrid>("Blocks").SelectedItem as Block;if(item==null)throw new Exception("请选择动作块。");steps.Add(new Step{kind="block",name=item.Label,block_id=item.id});SaveWorkspace();OpenComposer("flow",null);});
        Click(library,"ExportBlock",ChooseVizBlocks);SetIoState();
    }
    void SaveLocalIoConfiguration(){var draft=ReadIoDraft();StationWrite(Path.Combine(settingsFolder,"io_settings.json"),new{configPath=draft.Config,mappingPath=draft.Mapping,hubAddress=draft.Hub});savedIoDraft=draft;RefreshConfigurationChanges();}
    void TryClose(){if(exportProcess==null&&ioProcess==null)window.Close();}
    public Tool():this(null,true){}
    public Tool(string isolatedSettingsRoot):this(isolatedSettingsRoot,false){}
    Tool(string isolatedSettingsRoot,bool requireAccess,bool cleanDelivery=false){
        this.cleanDelivery=cleanDelivery;
        if(!String.IsNullOrWhiteSpace(isolatedSettingsRoot)){settingsFolder=Path.GetFullPath(isolatedSettingsRoot);cacheFolder=Path.Combine(settingsFolder,"cache");}cacheFolder=ResolveCacheLocation(cacheFolder);GzcStorage.Configure(cacheFolder);
        // Initializers may start asynchronous previews before Application.Run installs a UI context.
        if(SynchronizationContext.Current==null)SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(System.Windows.Threading.Dispatcher.CurrentDispatcher));
        window=(Window)Load("主窗口.xaml");window.Title="MECH-GZC · v"+FileVersionInfo.GetVersionInfo(typeof(Tool).Assembly.Location).FileVersion+" · 工作区版";if(File.Exists(Path.Combine(home,"app-icon.ico")))window.Icon=new System.Windows.Media.Imaging.BitmapImage(new Uri(Path.Combine(home,"app-icon.ico")));if(File.Exists(Path.Combine(home,"app-icon.png")))E<Image>("BrandIcon").Source=new System.Windows.Media.Imaging.BitmapImage(new Uri(Path.Combine(home,"app-icon.png")));io=Load("IO页面.xaml");Grid.SetColumn(io,1);E<Grid>("MainLayout").Children.Add(io);library=(TabItem)Load("动作块库.xaml");I<TabControl>("Tabs").Items.Add(library);
        InitManualPanel();InitIo();LoadSettings();InitExportModes();InitDependencyReview();if(CorrectionFeatureEnabled)InitCorrection();Modes();Click(window,"NavExport",()=>{io.Visibility=Visibility.Collapsed;E<UIElement>("ExportPage").Visibility=Visibility.Visible;E<Button>("NavExport").Background=GzcTheme.Map("Background",(Brush)new BrushConverter().ConvertFromString("#233D5D"));E<Button>("NavIo").Background=GzcTheme.Map("Background",Brushes.Transparent);});Click(window,"NavIo",()=>{io.Visibility=Visibility.Visible;ResumeIoWorkspace();E<UIElement>("ExportPage").Visibility=Visibility.Collapsed;E<Button>("NavIo").Background=GzcTheme.Map("Background",(Brush)new BrushConverter().ConvertFromString("#233D5D"));E<Button>("NavExport").Background=GzcTheme.Map("Background",Brushes.Transparent);});
        bool allowStartupPreferences=(cleanDelivery&&requireAccess)||String.IsNullOrWhiteSpace(isolatedSettingsRoot);
        window.Closed+=(s,e)=>CloseStandardTeaching();
        InitSceneLocator();InitRobotPose();InitCollisionModel();InitVizLive();InitRobotControl();InitFlexibleWindows();InitThemeSystem();BuildRobotSetupToolbar();InitSetupWorkspace();InitInlinePaneSizes();InitIoViewport();InitIoTimeline();InitUiDiagnostics();InitActionHierarchy();InitMobileControl(allowStartupPreferences);InitSceneVizObjects();InitStationWorkspace();InitConnectionStatus(allowStartupPreferences);InitWorkspacePolish();InitResourceCleanup();InitApplicationAccess(requireAccess);InitIoOverviewSource();ShowSetupWorkspace();InitEmbeddedIo(!allowStartupPreferences);
        foreach(string name in new[]{"AllLogs","HtmlOnly"})E<RadioButton>(name).Checked+=(s,e)=>Modes();E<CheckBox>("IncludeSolution").Checked+=(s,e)=>Modes();E<CheckBox>("IncludeSolution").Unchecked+=(s,e)=>Modes();
        foreach(var pair in new[]{new[]{"BrowseSuite","Suite","选择软件安装目录"},new[]{"BrowseOutput","Output","选择导出位置"},new[]{"BrowseSolution","Solution","选择直接包含 .msoln 的方案目录"}}){var p=pair;Click(window,p[0],()=>{var chosen=PickFolder(p[2],E<TextBox>(p[1]).Text);if(chosen!=null){E<TextBox>(p[1]).Text=p[1]=="Suite"?NormalizeSuite(chosen):chosen;if(p[1]=="Solution"&&CurrentSolutionProfile!="virtual"&&E<CheckBox>("IncludeSolutionData").IsChecked==true)LoadOrdinaryDataCatalog();}});}
        Click(window,"ExportRobotProgram",ShowRobotProgramExport);Click(window,"Start",StartExport);Click(window,"Cancel",()=>{if(cancelFile!=null)File.WriteAllText(cancelFile,"cancel");E<Button>("Cancel").IsEnabled=false;E<TextBlock>("Status").Text="正在停止导出…";});Click(window,"OpenOutput",()=>{if(Directory.Exists(lastFolder))Process.Start(new ProcessStartInfo("explorer.exe",Quote(lastFolder)){UseShellExecute=true});});
        window.Closing+=(s,e)=>{if(exportProcess==null&&ioProcess==null)return;e.Cancel=true;if(closing)return;closing=true;ExportBusy(true);if(exportProcess!=null)File.WriteAllText(cancelFile,"cancel");if(ioProcess!=null){try{Send(new{action="exit"});}catch{}}Message("正在停止后台任务，请稍候…",true);};
    }
    void RecoverUiError(Exception ex){try{string folder=Path.GetDirectoryName(GzcStorage.LogPath("native_ui_error.txt"));File.AppendAllText(Path.Combine(folder,"native_ui_error.txt"),DateTime.Now.ToString("s")+"\n"+ex+"\n");if(ioProcess!=null){Send(new{action="stop"});Send(new{action="manual_enable",enabled=false});}SetManualLease(false,0);Message("操作未完成，编辑内容已保留："+ex.Message);if(composerHint!=null)composerHint.Text=ex.Message;}catch{}}
    public Window MainWindow{get{return window;}}
    public void ValidateViews(){foreach(var n in new[]{"步骤编辑.xaml","动作块选择.xaml","动作块编辑.xaml"}){var w=Dialog(n);w.Close();}CheckGraph(new Block[0]);ValidateStationWorkspace();}
    [STAThread]public static int Main(string[] args){
        try{
            var app=new Application();
            bool validate=args.Contains("--validate");
            string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string delivery=CleanDeliveryProfile.Resolve(AppDomain.CurrentDomain.BaseDirectory,local);
            string profile=delivery??Path.Combine(local,"MECH-GZC-Scene-Preview");
            var tool=validate?new Tool(Path.Combine(Path.GetTempPath(),"MECH-GZC-validate-"+Guid.NewGuid().ToString("N")),false,true):
                new Tool(profile,true,delivery!=null);
            if(validate){tool.ValidateViews();tool.ValidateNoReplayProfile();Console.WriteLine("All six native WPF views loaded; no workers started.");return 0;}
            app.DispatcherUnhandledException+=(sender,eventArgs)=>{eventArgs.Handled=true;tool.RecoverUiError(eventArgs.Exception);};
            app.Run(tool.MainWindow);return 0;
        }
        catch(Exception ex){string file=GzcStorage.LogPath("native_startup_error.txt");try{Directory.CreateDirectory(Path.GetDirectoryName(file));File.WriteAllText(file,ex.ToString());}catch{}if(args.Contains("--validate")){Console.Error.WriteLine(ex.ToString());return 1;}MessageBox.Show("工具未能启动："+ex.Message+"\n诊断文件："+file,"MECH-GZC",MessageBoxButton.OK,MessageBoxImage.Error);return 1;}
    }
}
}
