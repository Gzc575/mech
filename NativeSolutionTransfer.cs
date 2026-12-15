using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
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
        var title=SLText("方案转移",true);title.FontSize=24;title.Margin=new Thickness(0,0,0,4);
        root.Children.Add(title);
        var safety=SLText("保留原方案，只生成副本");safety.Margin=new Thickness(0,0,0,16);root.Children.Add(safety);
        var basic=new StackPanel();
        var basicCard=SLCard(basic);
        basicCard.Margin=new Thickness(0,0,0,12);
        root.Children.Add(basicCard);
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
            StationSetupAppearance.Field(input);
            input.Height=WorkspaceActionHeight;
            input.Margin=new Thickness(0,0,8,0);
            input.VerticalContentAlignment=VerticalAlignment.Center;
            System.Windows.Automation.AutomationProperties.SetName(input,label);
            return input;
        };
        var sourceRow=new DockPanel();
        var source=field("原方案",current,sourceRow);
        var targetRow=new DockPanel();
        var destination=field("保存位置","",targetRow);
        var nameRow=new DockPanel();
        var name=field("副本名称",current.Length==0?"":Path.GetFileName(current),nameRow);
        var pickSource=SLButton("选择原方案",()=>{
            string folder=PickFolder("选择原方案目录",source.Text);
            if(folder!=null){source.Text=folder;name.Text=Path.GetFileName(folder.TrimEnd('\\','/'));}
        });
        var pickTarget=SLButton("选择目标位置",()=>{
            string folder=PickFolder("选择保存位置",destination.Text);
            if(folder!=null)destination.Text=folder;
        });
        DockPanel.SetDock(pickSource,Dock.Right);
        DockPanel.SetDock(pickTarget,Dock.Right);
        sourceRow.Children.Add(pickSource);
        sourceRow.Children.Add(source);
        targetRow.Children.Add(pickTarget);
        targetRow.Children.Add(destination);
        nameRow.Children.Add(name);
        var finalPath=SLText("");
        finalPath.TextWrapping=TextWrapping.Wrap;
        basic.Children.Add(finalPath);
        Action updateTarget=()=>{
            var parent=destination.Text.Trim().Trim('"');
            var leaf=name.Text.Trim();
            finalPath.Visibility=parent.Length>0&&leaf.Length>0?Visibility.Visible:Visibility.Collapsed;
            finalPath.Text="最终目录  "+parent.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar+leaf;
        };
        updateTarget();

        var checkPanel=new StackPanel();
        var checkCard=SLCard(checkPanel);
        root.Children.Add(checkCard);
        var status=SLText("选择目标位置后即可生成副本。",true);
        status.Margin=new Thickness(0,0,0,4);
        status.TextWrapping=TextWrapping.Wrap;
        checkPanel.Children.Add(status);
        var currentFile=SLText("");
        currentFile.Margin=new Thickness(0,0,0,6);
        currentFile.TextWrapping=TextWrapping.Wrap;
        checkPanel.Children.Add(currentFile);
        Action<string> detail=value=>{
            currentFile.Text=value;
            currentFile.Visibility=value.Length==0?Visibility.Collapsed:Visibility.Visible;
        };
        detail("");
        var issues=new DataGrid{AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
            Margin=new Thickness(0,4,0,4),MaxHeight=210,Visibility=Visibility.Collapsed};
        StationSetupAppearance.Table(issues,null);
        foreach(var item in new[]{new[]{"来源文件","file"},new[]{"引用","value"},new[]{"检查结果","reason"}})
            issues.Columns.Add(new DataGridTextColumn{Header=item[0],Binding=new Binding("["+item[1]+"]"),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
        checkPanel.Children.Add(issues);
        var actions=new WrapPanel{Margin=new Thickness(0,8,0,0)};
        var progressBar=new ProgressBar{Minimum=0,Maximum=1,Height=7,Margin=new Thickness(0,4,0,0),
            Visibility=Visibility.Collapsed};
        checkPanel.Children.Add(progressBar);
        checkPanel.Children.Add(actions);
        var openCopyActions=new WrapPanel{Visibility=Visibility.Collapsed};
        checkPanel.Children.Add(openCopyActions);
        var resultFolder=SLText("");
        resultFolder.TextWrapping=TextWrapping.Wrap;
        resultFolder.Visibility=Visibility.Collapsed;
        checkPanel.Children.Add(resultFolder);
        var log=new TextBox{IsReadOnly=true,TextWrapping=TextWrapping.Wrap,MinHeight=78,MaxHeight=195,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        System.Windows.Automation.AutomationProperties.SetName(log,"转移日志");
        var logPanel=new Expander{Header="转移日志",Content=log,Padding=new Thickness(0,6,0,0)};
        var logCard=SLCard(logPanel);
        logCard.Margin=new Thickness(0,12,0,0);
        root.Children.Add(logCard);
        Action<string> record=entry=>{
            log.AppendText(DateTime.Now.ToString("HH:mm:ss")+"  "+entry+Environment.NewLine);
            log.ScrollToEnd();
        };
        string completed="";
        string checkedStamp="";
        bool failed=false;
        bool busy=false;
        Window dialog=null;
        Button create=null;
        Button continueTransfer=null;
        Action state=()=>{
            create.Content=busy?"正在转移…":checkedStamp.Length>0?"重新检查":failed?"重新转移":"生成副本";
            create.IsEnabled=!busy&&completed.Length==0&&!string.IsNullOrWhiteSpace(source.Text)
                &&!string.IsNullOrWhiteSpace(destination.Text)&&!string.IsNullOrWhiteSpace(name.Text);
            continueTransfer.Visibility=checkedStamp.Length>0?Visibility.Visible:Visibility.Collapsed;
            continueTransfer.IsEnabled=create.IsEnabled;
            actions.Visibility=completed.Length==0?Visibility.Visible:Visibility.Collapsed;
            openCopyActions.Visibility=completed.Length>0?Visibility.Visible:Visibility.Collapsed;
            basic.IsEnabled=!busy;
        };
        Func<bool,Task> transfer=async allowMissing=>{
            if(busy)return;
            string stamp=checkedStamp;
            if(allowMissing&&stamp.Length==0)return;
            checkedStamp="";
            record(allowMissing?"已确认缺失依赖，继续转移。":
                failed?"重新转移，从检查依赖开始。":"开始转移 · "+name.Text.Trim());
            busy=true;state();
            progressBar.Visibility=Visibility.Visible;
            progressBar.IsIndeterminate=true;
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
                    throw new ArgumentException("请选择原方案和保存位置。");
                if(leaf.Length==0||leaf=="."||leaf==".."||leaf.IndexOfAny(Path.GetInvalidFileNameChars())>=0||leaf.EndsWith(".",StringComparison.Ordinal))
                    throw new ArgumentException("请输入有效的副本名称。");
                string target=Path.Combine(parent,leaf);
                if(string.Equals(Path.GetFileName(parent.TrimEnd('\\','/')),leaf,StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("保存位置已与副本同名，请选择它的上一级目录，或修改副本名称。");
                if(Directory.Exists(target)||File.Exists(target))
                    throw new ArgumentException("目标已存在，请换位置或修改副本名称。不会覆盖已有文件。");
                status.Text="正在检查方案依赖…";
                var result=await SceneProcess(ExportPython(),"-I -X utf8 -B "+Quote(Path.Combine(home,"程序","solution_transfer.py"))+
                    " "+Quote(origin)+" "+Quote(target)+" --create"+
                    (allowMissing?" --allow-missing --stamp "+Quote(stamp):""), progress=>{
                        string next=Json.Str(progress,"stage");
                        if(next!=stage)record(next);
                        stage=next;
                        file=Json.Str(progress,"file");
                        copied=(int)Json.Num(progress,"done");
                        total=(int)Json.Num(progress,"total");
                        progressBar.IsIndeterminate=total<=0||!stage.StartsWith("复制",StringComparison.Ordinal);
                        if(!progressBar.IsIndeterminate){
                            progressBar.Maximum=total;
                            progressBar.Value=copied;
                        }
                        status.Text=stage+(total>0?" · 已复制 "+copied+" / "+total:"");
                        detail(file);
                    });
                int blocked=(int)Json.Num(result,"blocked"),review=(int)Json.Num(result,"review");
                int missing=(int)Json.Num(result,"missing");
                var rows=Json.Rows(Json.Value(result,"issues"));
                issues.ItemsSource=rows;
                issues.Visibility=rows.Count>0?Visibility.Visible:Visibility.Collapsed;
                if(Json.Bool(result,"published")){
                    progressBar.IsIndeterminate=false;
                    progressBar.Value=progressBar.Maximum;
                    completed=Json.Str(result,"destination");
                    failed=false;
                    status.Text=(missing>0?"副本已生成（缺少 "+missing+" 项依赖）":"副本已生成")+
                        String.Format(" · {0} 个文件 · {1} 处路径 · {2} 份配方文件",Json.Num(result,"files"),Json.Num(result,"rewrites"),Json.Num(result,"recipes"));
                    detail(missing>0?"缺失项已记录在副本的导出说明中。":review>0?review+" 项引用待核对":"");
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
                    if(Json.Bool(result,"can_continue")){
                        checkedStamp=Json.Str(result,"stamp");
                        status.Text="发现 "+missing+" 项缺失依赖";
                        detail("可以补齐后重新检查，也可以继续生成缺少这些依赖的副本。");
                    }else{
                        status.Text="停在检查方案依赖 · "+blocked+" 项须处理";
                        var first=rows.FirstOrDefault();
                        if(first!=null)detail(Json.Str(first,"file")+" · "+Json.Str(first,"reason")+" · "+Json.Str(first,"value"));
                    }
                    record(status.Text+(currentFile.Text.Length>0?" · "+currentFile.Text:""));
                }
            }catch(Exception error){
                failed=true;
                status.Text="停在"+stage+(total>0?" · 已复制 "+copied+" / "+total:"");
                if(file.Length>0)status.Text+=" · "+file;
                detail(error.GetBaseException().Message);
                record(status.Text+" · "+currentFile.Text);
            }finally{busy=false;if(failed)progressBar.Visibility=Visibility.Collapsed;state();}
        };
        create=SLButton("生成副本",async ()=>await transfer(false),true);
        continueTransfer=SLButton("继续转移",async ()=>await transfer(true));
        actions.Children.Add(create);
        actions.Children.Add(continueTransfer);
        openCopyActions.Children.Add(SLButton("打开副本",()=>{
            try{
                ApplyConfigurationScheme(completed);
                ShowSetupWorkspace();
                dialog.Close();
            }catch(Exception error){detail(error.GetBaseException().Message);}
        },true));
        SizeWorkspaceActions(root);
        pickSource.Margin=pickTarget.Margin=new Thickness(0);
        create.Margin=continueTransfer.Margin=new Thickness(0,0,8,0);
        foreach(var action in new[]{pickSource,pickTarget,create,continueTransfer})
            action.VerticalContentAlignment=VerticalAlignment.Center;
        foreach(var input in new[]{source,destination,name})input.TextChanged+=(s,e)=>{
            updateTarget();
            completed="";
            progressBar.Visibility=Visibility.Collapsed;
            checkedStamp="";
            status.Text="选择目标位置后即可生成副本。";
            detail("");
            issues.ItemsSource=null;
            issues.Visibility=Visibility.Collapsed;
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
