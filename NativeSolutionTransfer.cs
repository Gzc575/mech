using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace MechMindExportTool {
public partial class Tool {
    Window solutionTransferWindow;

    void InitSolutionTransfer(){
        var button=E<Button>("TransferSolution");
        if(button!=null)button.Click+=(s,e)=>ShowSolutionTransfer();
    }
    void ShowSolutionTransfer(){
        if(solutionTransferWindow!=null){solutionTransferWindow.Activate();return;}
        solutionTransferWindow=CreateSolutionTransferWindow();
        solutionTransferWindow.Closed+=(s,e)=>solutionTransferWindow=null;
        solutionTransferWindow.Show();
    }
    Window CreateSolutionTransferWindow(){
        var root=new StackPanel();
        var title=SLText("方案转移",true);title.FontSize=22;
        root.Children.Add(title);
        var safety=SLText("保留原方案，只生成副本");safety.Margin=new Thickness(0,0,0,9);root.Children.Add(safety);
        var basic=new StackPanel();
        root.Children.Add(SLCard(basic));
        string current=E<TextBox>("Solution").Text.Trim().TrimEnd('\\','/');
        Func<string,string,DockPanel,TextBox> field=(label,value,row)=>{
            row.Margin=new Thickness(0,0,0,5);
            var caption=SLText(label);
            caption.Width=84;
            caption.VerticalAlignment=VerticalAlignment.Center;
            DockPanel.SetDock(caption,Dock.Left);
            row.Children.Add(caption);
            basic.Children.Add(row);
            var input=new TextBox{Text=value};
            System.Windows.Automation.AutomationProperties.SetName(input,label);
            return input;
        };
        var sourceRow=new DockPanel();
        var source=field("原方案",current,sourceRow);
        var targetRow=new DockPanel();
        var destination=field("目标父目录","",targetRow);
        var nameRow=new DockPanel();
        var name=field("副本名称",current.Length==0?"":Path.GetFileName(current)+"_转移副本",nameRow);
        var pickSource=SLButton("选择原方案",()=>{
            string folder=PickFolder("选择原方案目录",source.Text);
            if(folder!=null){source.Text=folder;name.Text=Path.GetFileName(folder.TrimEnd('\\','/'))+"_转移副本";}
        });
        var pickTarget=SLButton("选择目标位置",()=>{
            string folder=PickFolder("选择目标父目录",destination.Text);
            if(folder!=null)destination.Text=folder;
        });
        DockPanel.SetDock(pickSource,Dock.Right);
        DockPanel.SetDock(pickTarget,Dock.Right);
        sourceRow.Children.Add(pickSource);
        sourceRow.Children.Add(source);
        targetRow.Children.Add(pickTarget);
        targetRow.Children.Add(destination);
        nameRow.Children.Add(name);

        var status=SLText("选择目标位置后即可生成副本。",true);
        status.TextWrapping=TextWrapping.Wrap;
        root.Children.Add(status);
        var currentFile=SLText("");
        currentFile.TextWrapping=TextWrapping.Wrap;
        root.Children.Add(currentFile);
        Action<string> detail=value=>{
            currentFile.Text=value;
            currentFile.Visibility=value.Length==0?Visibility.Collapsed:Visibility.Visible;
        };
        detail("");
        var issues=new DataGrid{AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,MinHeight=110,MaxHeight=235,Visibility=Visibility.Collapsed};
        foreach(var item in new[]{new[]{"来源文件","file"},new[]{"引用","value"},new[]{"检查结果","reason"}})
            issues.Columns.Add(new DataGridTextColumn{Header=item[0],Binding=new Binding("["+item[1]+"]"),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
        var actions=new WrapPanel{Margin=new Thickness(0,8,0,0)};
        root.Children.Add(actions);
        var resultFolder=SLText("");
        resultFolder.TextWrapping=TextWrapping.Wrap;
        resultFolder.Visibility=Visibility.Collapsed;
        root.Children.Add(resultFolder);
        var logTitle=SLText("转移日志",true);
        logTitle.Margin=new Thickness(0,12,0,4);
        root.Children.Add(logTitle);
        var log=new TextBox{IsReadOnly=true,TextWrapping=TextWrapping.Wrap,MinHeight=110,MaxHeight=235,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        System.Windows.Automation.AutomationProperties.SetName(log,"转移日志");
        root.Children.Add(log);
        root.Children.Add(issues);
        Action<string> record=entry=>{
            log.AppendText(DateTime.Now.ToString("HH:mm:ss")+"  "+entry+Environment.NewLine);
            log.ScrollToEnd();
        };
        string completed="";
        bool failed=false;
        bool busy=false;
        Window dialog=null;
        Button create=null;
        Action state=()=>{
            create.Content=busy?"正在转移…":failed?"重新转移":"生成副本";
            create.IsEnabled=!busy&&completed.Length==0&&!string.IsNullOrWhiteSpace(source.Text)
                &&!string.IsNullOrWhiteSpace(destination.Text)&&!string.IsNullOrWhiteSpace(name.Text);
            actions.Visibility=completed.Length==0?Visibility.Visible:Visibility.Collapsed;
            basic.IsEnabled=!busy;
        };
        create=SLButton("生成副本",async ()=>{
            if(busy)return;
            record(failed?"重新转移，从检查依赖开始。":"开始转移 · "+name.Text.Trim());
            busy=true;state();
            string stage="检查设置",file="";
            int copied=0,total=0;
            issues.ItemsSource=null;
            issues.Visibility=Visibility.Collapsed;
            detail("");
            try{
                RequireApplicationAccess();
                string origin=source.Text.Trim().Trim('"');
                string parent=destination.Text.Trim().Trim('"');
                string leaf=name.Text.Trim();
                if(!Path.IsPathRooted(origin)||!Directory.Exists(origin)||!Path.IsPathRooted(parent)||!Directory.Exists(parent))
                    throw new ArgumentException("请选择原方案和目标父目录。");
                if(leaf.Length==0||leaf=="."||leaf==".."||leaf.IndexOfAny(Path.GetInvalidFileNameChars())>=0||leaf.EndsWith(".",StringComparison.Ordinal))
                    throw new ArgumentException("请输入有效的副本名称。");
                string target=Path.Combine(parent,leaf);
                status.Text="正在检查方案依赖…";
                var result=await SceneProcess(ExportPython(),"-I -X utf8 -B "+Quote(Path.Combine(home,"程序","solution_transfer.py"))+
                    " "+Quote(origin)+" "+Quote(target)+" --create", progress=>{
                        string next=Json.Str(progress,"stage");
                        if(next!=stage)record(next);
                        stage=next;
                        file=Json.Str(progress,"file");
                        copied=(int)Json.Num(progress,"done");
                        total=(int)Json.Num(progress,"total");
                        status.Text=stage+(total>0?" · 已复制 "+copied+" / "+total:"");
                        detail(file);
                    });
                int blocked=(int)Json.Num(result,"blocked"),review=(int)Json.Num(result,"review");
                var rows=Json.Rows(Json.Value(result,"issues"));
                issues.ItemsSource=rows;
                issues.Visibility=rows.Count>0?Visibility.Visible:Visibility.Collapsed;
                if(Json.Bool(result,"published")){
                    completed=Json.Str(result,"destination");
                    failed=false;
                    status.Text=String.Format("副本已生成 · {0} 个文件 · {1} 处路径 · {2} 份配方文件",Json.Num(result,"files"),Json.Num(result,"rewrites"),Json.Num(result,"recipes"));
                    detail(review>0?review+" 项引用待核对":"");
                    var link=new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(completed));
                    link.ToolTip="打开副本目录";
                    link.Click+=(s,e)=>{
                        try{
                            Process.Start(new ProcessStartInfo("explorer.exe",Quote(completed)){UseShellExecute=true});
                        }catch(Exception error){record("打开目录失败 · "+error.Message);}
                    };
                    resultFolder.Inlines.Clear();
                    resultFolder.Inlines.Add(link);
                    resultFolder.Visibility=Visibility.Visible;
                    record(status.Text);
                }else{
                    failed=true;
                    status.Text="停在检查方案依赖 · "+blocked+" 项须处理";
                    var first=rows.FirstOrDefault();
                    if(first!=null)detail(Json.Str(first,"file")+" · "+Json.Str(first,"reason")+" · "+Json.Str(first,"value"));
                    record(status.Text+(currentFile.Text.Length>0?" · "+currentFile.Text:""));
                }
            }catch(Exception error){
                failed=true;
                status.Text="停在"+stage+(total>0?" · 已复制 "+copied+" / "+total:"");
                if(file.Length>0)status.Text+=" · "+file;
                detail(error.GetBaseException().Message);
                record(status.Text+" · "+currentFile.Text);
            }finally{busy=false;state();}
        },true);
        actions.Children.Add(create);
        SizeWorkspaceActions(root);
        foreach(var input in new[]{source,destination,name})input.TextChanged+=(s,e)=>{
            completed="";
            resultFolder.Inlines.Clear();
            resultFolder.Visibility=Visibility.Collapsed;
            state();
        };
        state();
        dialog=SceneDialog("MECH-GZC · 方案转移",root);
        dialog.Width=850;dialog.Height=710;
        StationSetupAppearance.Apply(dialog);
        dialog.Closing+=(s,e)=>{if(busy)e.Cancel=true;};
        return dialog;
    }
}
}
