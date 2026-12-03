using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MechMindExportTool {
public partial class Tool {
    readonly HashSet<Window> workspaceHelpHosts=new HashSet<Window>();
    Window workspaceHelpWindow;

    void InitWorkspaceHelp() {
        BindWorkspaceHelp(window);
        EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,new RoutedEventHandler((s,e)=>{
            var target=s as Window;
            if (target!=null && OwnThemeWindow(target)) BindWorkspaceHelp(target);
        }),true);
    }

    void BindWorkspaceHelp(Window host) {
        if (!workspaceHelpHosts.Add(host)) return;
        host.Closed+=(s,e)=>workspaceHelpHosts.Remove(host);
        host.PreviewKeyDown+=(s,e)=>{
            if (e.Key!=Key.F1 || Keyboard.Modifiers!=ModifierKeys.None || e.IsRepeat) return;
            e.Handled=true;
            if (workspaceHelpWindow!=null) workspaceHelpWindow.Close();
            else WorkspaceHelp(host);
        };
    }

    string WorkspaceHelpTopic(Window host) {
        if (host!=window) {
            if (host.Title.Contains("手机")) return "手机与权限";
            if (host.Title.Contains("机器人控制")) return "机器人与 TCP";
            if (host.Title.Contains("诊断") || host.Title.Contains("设置")) return "诊断与设置";
            if (host.Title.Contains("点云") || host.Title.Contains("外参") || host.Title.Contains("相机")) return "场景定位";
            if (host.Title.Contains("联动")) return "IO 联动";
            if (host.Title.Contains("DO") || host.Title.Contains("Viz 名称")) return "IO 总表";
        }
        if (standardInterfacePage!=null&&standardInterfacePage.IsVisible) return "标准接口";
        if (stationControlPage!=null&&stationControlPage.IsVisible) return "工作站主控";
        if (setupPage.IsVisible) return "配置区";
        if (scenePage.IsVisible) return "场景定位";
        if (robotPage.IsVisible) return "机器人与 TCP";
        if (convexPage.IsVisible) return "夹具模型";
        if (E<UIElement>("ExportPage").IsVisible) return "方案与日志";
        if (I<TabControl>("Tabs").SelectedItem==directIoTab) return "IO 直连";
        if (I<TabControl>("Tabs").SelectedItem==ioLinkTab) return "IO 联动";
        return "IO 总表";
    }

    void WorkspaceHelp(Window host) {
        var list=new StackPanel();
        var topics=new TabControl();
        list.Children.Add(topics);
        AddWorkspaceHelpTopic(topics,"配置区",
            "粘贴包含 .msoln 的方案目录，也可以粘贴 .msoln 文件本身的路径。应用后，操作页共用当前方案。",
            "选择已安装的 Mech-Mind 软件版本。IO 配置填写 PLC 配置、IO 映射和可选的工作站服务地址。读取配置后可核对编号。",
            "相机与外参加载自 Vision 工程。网络、控制器和标定配置请在连接诊断里核对。配置保存在本机，备份与恢复入口在配置区下方。",
            "连接全部负责建立已登记的 IO、实体机器人、Viz 和相机连接。顶部设备状态可查看原因和重连。");
        AddWorkspaceHelpTopic(topics,"IO 总表",
            "IO 总表与右侧详情底部可上下拖动，右下角可同时调整宽高，中间分隔条可左右拖动。IO 直连和联动区域同样支持，DI 连续变化记录可调高度。尺寸自动记住；高级菜单可还原 IO 面板大小。表头边缘可拖动调整列宽。",
            "配置已读取时，表里同时显示 Viz 点号、实际设备位号和读回。没有读回用长横线表示。",
            "选一个 DO，连接并使能后可以试点。勾选多个已映射的 DO 可存成联动，保存后打开独立的 IO 联动页。",
            "试点后只列出本轮变化的 DI 和变化值。动作块、流程编辑、示教和映射核对在高级菜单。",
            "单击选择名称单元格，Shift 选择连续名称；点击名称表头选择当前显示的整列。双击编辑，回车提交本地草稿，Esc 取消当前编辑。从 Excel 复制一列名称，选中名称列起点后 Ctrl+V 按当前显示顺序覆盖已有名称，空行清空对应名称。「读取 Viz」载入工程备注，「保存全部写入 Viz」统一写入同一点位的全部引用。Ctrl+Z 或「撤回」按操作顺序撤回，Ctrl+Y / Ctrl+Shift+Z 或「恢复」找回误撤回的操作。当前会话保留最近 100 步；开始新的修改后会清除旧恢复分支。写入的撤回和恢复都会核对当前工程，失败时不推进历史。工程已打开时自动在线更新并保存，未打开时直接读写文件。Viz 2.2.2 使用兼容备注通道，同步内存和文件中的本次名称；新增或改变 IO 步骤后先保存 Viz 工程再读取。扩展版保存还会保存工程其他未保存修改，名称撤回只恢复名称。");
        AddWorkspaceHelpTopic(topics,"IO 直连",
            "选择 PLC 或机器人，填写本站地址并连接，不需要打开 Viz。切换前先断开当前设备。",
            "PLC 沿用本站 AB 配置的标签、长度与心跳；IP 可单独填写，不会改写原配置。机器人支持安川本站 Mech-Mind 原生程序输出与 HSES 读回，连接选项内可设置端口。",
            "选中 DO 后开启手动使能，再点置 0 或置 1。10 秒无操作自动锁定；读回失败不自动重发。断开不将输出清零。",
            "DI 默认只显示本轮发生变化的点位，同时保留当前值、最近变化和次数。连续变化逐次记录，保留最近 500 条。新一轮只清记录，不改变输出。双击名称编辑本机设备备注。");
        AddWorkspaceHelpTopic(topics,"IO 联动",
            "左侧单击 DO 联动卡片执行整组，右键修改。",
            "编辑联动时，开启手动使能后可点击 DO 卡片试动作，右侧显示读回和 DI 变化。确认后在同一张卡片点「加入联动」，并设首次目标。",
            "右侧显示本轮变化的 DI 和变化值。全部输出确认后，下次执行方向自动切换。",
            "DO 等待读回时，下一组暂时无法执行。观察 DI 期间可点击另一组，结束并保存上一轮观察后立即开始新一轮。");
        AddWorkspaceHelpTopic(topics,"工作站主控",
            "在配套 Viz 打开工作站模式，并让 Vision 加载同一方案。电脑或已配对手机可选择工件型号，两端同步显示配方读回。",
            "等 Vision 配方读回后，选择仿真或生产，再点启动。生产运行需要确认，启动前会再次核对工件与配方。");
        AddWorkspaceHelpTopic(topics,"标准接口",
            "点击「生成机器人程序」，从当前方案读取 Viz，选择控制器后导出原生程序。支持直传时可在该窗口发送。",
            "点击「连接控制器」后，按控制器适配情况读取、编辑并核对写回。程序在控制器上加载后运行。");
        AddWorkspaceHelpTopic(topics,"机器人与 TCP",
            "连接实时 Viz 用于观察。退出跟随并进入独立预览后，可编辑物体位姿、工具 TCP、关节角和法兰位姿。",
            "核对坐标系、单位、当前夹具和预览结果。应用到 Viz 仿真针对当前选中的 Viz 工程。",
            "实体机器人控制使用控制器连接。伺服、示教速度、控制柜实际倍率与 Viz 仿真倍率各有独立的适用条件和读回。");
        AddWorkspaceHelpTopic(topics,"夹具模型",
            "选择 STL，确认导入单位及三维尺寸，再生成贴合凸包。",
            "查看原 STL 与凸包叠加，必要时修改选中零件或补件。确认修改后才能导出当前 OBJ。",
            "面尺寸用于测量当前模型。导出时核对 OBJ 单位和是否保留分块。");
        AddWorkspaceHelpTopic(topics,"场景定位",
            "选择物体后拍照或导入点云，两者都会进入「选区并匹配」。现场拍照前先选择含相机的 Vision 工程。",
            "右键拖框后直接点「开始匹配」。未框选的一侧沿用当前数据。多边形双击右键闭合，已有选区可从主页面直接重跑。",
            "核对完整模型的叠加方向后确认位置。复制位姿、生成 ZIP、更新已绑定 Viz 物体的作用范围各不相同。导出位姿需要有效的坐标转换。");
        AddWorkspaceHelpTopic(topics,"相机位置核对",
            "场景定位 → 工程设置 → 相机模型。绿色外形按已配置的光心到模型坐标关系计算，橙色为已有相机，灰色为已保存的工作站场景。未验证关系只显示光心与拍摄方向，不显示假定外形或误差。",
            "工程来源中可选择 Vision 和 Viz 文件，不需要先导入 STL 或连接相机。重新读取会按当前采集步骤读取序列号、IP 和标定，避免继续使用旧缓存。",
            "光心在基座下 XYZ 使用 mm；三维窗口统一在 Viz 世界坐标下显示。模型坐标中可粘贴已对齐的相机模型世界位姿 XYZ(mm) qw qx qy qz，保存本机参考，可撤回本次记录。先限定序列号；两台同型号同模型文件的参考在 2 mm / 1° 内一致才允许型号复用。",
            "转换绑定显示与碰撞模型文件指纹，文件变化或序列号不匹配时不套用。复制选中相机的计算位姿会换算到该相机父节点，不能把世界坐标直接填入非单位父节点。高级窗口可显式应用位置与朝向；在线能力取决于当前 Viz 接口。旧的统一 180°修正不再自动使用。",
            "这是已保存文件的只读核对，不代表实机安装位置已经验证，也不会覆盖旧相机模型或修改外参。ULTRA M-GL 的预览外形使用内置 ULTRA M，并明确标注。");
        AddWorkspaceHelpTopic(topics,"方案与日志",
            "按用途选择只导出方案、只导出日志或一起导出。导出日志时需要选择软件安装位置。",
            "方案可以选精简、完整或带指定 Vision 工程虚拟数据。按项目选择 data 日期。预览会列出缺失依赖和待生成的内容。",
            "资源替换作用于导出副本。检索未引用资源是独立工具，移动和删除操作的目标是原方案资源。");
        AddWorkspaceHelpTopic(topics,"手机与权限",
            "在配置区开启手机服务。手机和电脑网络可互通时，打开页面显示的地址，按现场使用的方式验证。",
            "手机复用电脑的设备连接和工作站数据。软件使用验证、IO 手动使能和实体机器人解锁各有不同作用。",
            "在手机端开始 Viz 工程前核对当前工作站、工程以及本次采用的运行方式。");
        AddWorkspaceHelpTopic(topics,"诊断与设置",
            "顶部诊断可查看本次问题、当时的工程及连接来源，也可以复制详细记录。",
            "配置区里的连接诊断用于逐项核对设备能力。右上角「设置」打开显示、实时画面与缓存选项。",
            "F1 可在当前页面打开操作说明；再按 F1 可关闭。");

        string topic=WorkspaceHelpTopic(host);
        foreach (TabItem item in topics.Items) if (Convert.ToString(item.Header)==topic) topics.SelectedItem=item;
        var dialog=SceneDialog("操作说明 · F1",list);
        if (host!=window && host.IsVisible) dialog.Owner=host;
        dialog.Width=850;
        dialog.Height=560;
        workspaceHelpWindow=dialog;
        dialog.Closed+=(s,e)=>workspaceHelpWindow=null;
        dialog.ShowDialog();
    }

    void AddWorkspaceHelpTopic(TabControl tabs,string title,params string[] instructions) {
        var body=new StackPanel { Margin=new Thickness(5,16,5,0) };
        foreach (string instruction in instructions) body.Children.Add(SLText(instruction));
        tabs.Items.Add(new TabItem { Header=title,Content=body });
    }
}
}
