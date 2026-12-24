using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace MechMindExportTool {
public partial class Tool {
    WrapPanel sceneViewTools, sceneVizActions;
    Grid sceneActionGroups;
    Button sceneImportCloudButton, sceneReuseMatchButton, sceneStopAction;
    Button sceneChangeCaptureProject,sceneCaptureMenu,sceneSyncButton,sceneThicknessButton,sceneNudgeButton;
    TextBlock sceneModelStep,sceneCaptureStep,sceneMatchStep,sceneThicknessStatus;

    FrameworkElement BuildSceneAcquisitionActions() {
        sceneActionGroups=new Grid { Margin=new Thickness(0,0,0,8) };
        foreach(double width in new[]{1d,1.55,1d})
            sceneActionGroups.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(width,GridUnitType.Star)});
        sceneModelButton=SLButton("选择物体",SceneChooseObject);
        sceneModelButton.MaxWidth=275;
        sceneVizChooseButton=SLButton("选 Viz 物体",SceneShowVizObjects);
        sceneThicknessButton=SLButton("选面加厚",OpenSceneThickness);
        sceneModelStep=AddSceneActionGroup("1  选物体",sceneModelButton,sceneVizChooseButton,sceneThicknessButton);
        sceneThicknessStatus=SLText("");
        sceneThicknessStatus.FontSize=12;
        sceneThicknessStatus.TextWrapping=TextWrapping.Wrap;
        sceneThicknessStatus.Margin=new Thickness(0,5,0,6);
        sceneThicknessStatus.Visibility=Visibility.Collapsed;
        ((Panel)sceneModelStep.Parent).Children.Add(sceneThicknessStatus);
        DisabledHint(sceneThicknessButton,()=>sceneThicknessReading?"正在读取模型…":
            SceneFollowingViz&&LiveSceneShown&&sceneFollowName.Length>0?"请在 Viz 点选具体子物体。":"先选中一个 STL 或一个 Viz 场景模型。");

        sceneSolutionButton=SLButton("选择拍照工程",SceneChooseSolution);
        sceneCaptureButton=SLButton("拍照",SceneCaptureAndLocate);
        sceneImportCloudButton=SLButton("导入点云",SceneChooseCloud);
        var captureSettings=new StackPanel{Margin=new Thickness(5),MaxWidth=350};
        sceneProjectHeading=SLText("未选 Vision 工程",true);
        sceneProjectHeading.TextWrapping=TextWrapping.Wrap;
        sceneAutoConfigText=SLText("");
        sceneAutoConfigText.TextWrapping=TextWrapping.Wrap;
        captureSettings.Children.Add(sceneProjectHeading);
        captureSettings.Children.Add(sceneAutoConfigText);
        Popup capturePopup;
        sceneCaptureMenu=SceneActionPopup("采集设置",captureSettings,out capturePopup);
        sceneChangeCaptureProject=SceneMenuButton(capturePopup,"更换拍照工程",SceneChooseSolution);
        var captureTools=new WrapPanel{Margin=new Thickness(0,8,0,0)};
        foreach(var button in new[]{
            sceneChangeCaptureProject,SceneMenuButton(capturePopup,"从其他方案选工程",SceneBrowseSolution),
            SceneMenuButton(capturePopup,"相机管理",ShowCameraPositionReview),SceneMenuButton(capturePopup,"查看连接与外参",SceneProjectDetails),
            SceneMenuButton(capturePopup,"重复拍照 / 稳定性",SceneRepeatDialog),SceneMenuButton(capturePopup,"拍照姿态预览",ScenePlanDialog),
            SceneMenuButton(capturePopup,"相机模型",SceneCameraModelDialog)
        })captureTools.Children.Add(button);
        captureSettings.Children.Add(captureTools);
        sceneCaptureStep=AddSceneActionGroup("2  采集点云",sceneSolutionButton,sceneCaptureButton,
            sceneImportCloudButton,sceneCaptureMenu);

        sceneRegisterButton=SLButton("选区并匹配",SceneSelectRegions);
        sceneReuseMatchButton=SLButton("沿用选区匹配",SceneRegister);
        sceneStopAction=SLButton("停止",SceneCancel);
        sceneMatchStep=AddSceneActionGroup("3  匹配与确认",sceneRegisterButton,sceneReuseMatchButton,sceneStopAction);
        return sceneActionGroups;
    }

    TextBlock AddSceneActionGroup(string title,params Button[] controls) {
        int column=sceneActionGroups.Children.Count;
        var box=new StackPanel();
        box.Children.Add(SLText(title,true));
        var state=SLText("");
        state.FontSize=12;
        state.Margin=new Thickness(0,2,0,7);
        state.TextTrimming=TextTrimming.CharacterEllipsis;
        box.Children.Add(state);
        var actions=new WrapPanel();
        foreach(var control in controls){
            control.MinHeight=32;
            control.Padding=new Thickness(10,5,10,5);
            actions.Children.Add(control);
            ConfigureWorkspaceButtonMotion(control);
        }
        box.Children.Add(actions);
        var card=SLCard(box);
        card.Padding=new Thickness(11,9,10,4);
        card.Margin=new Thickness(0,0,column<2?8:0,0);
        Grid.SetColumn(card,column);
        sceneActionGroups.Children.Add(card);
        return state;
    }

    Button SceneActionPopup(string label,Panel body,out Popup menu) {
        var popup=new Popup{StaysOpen=false,AllowsTransparency=true,Placement=PlacementMode.Bottom,Child=SLCard(body)};
        var trigger=SLButton(label,()=>popup.IsOpen=!popup.IsOpen);
        popup.PlacementTarget=trigger;
        menu=popup;
        return trigger;
    }

    Button SceneMenuButton(Popup popup,string text,Action action) {
        return SLButton(text,()=>{popup.IsOpen=false;action();});
    }

    void MountSceneLiveActions() {
        var options=new StackPanel { Margin=new Thickness(5) };
        Popup optionsPopup;
        var menu=SceneActionPopup("Viz 选项",options,out optionsPopup);
        InitSceneVizFollow();
        options.Children.Add(SceneMenuButton(optionsPopup,"适应 Viz 场景",LiveFitScene));
        options.Children.Add(SceneMenuButton(optionsPopup,"刷新所选模型",()=>RefreshSceneVizMesh()));
        options.Children.Add(SceneMenuButton(optionsPopup,"关闭自动同步",()=>SetSceneVizFollow(false)));
        sceneSyncButton=SLButton("同步 Viz",SyncSceneViz);
        ConfigureWorkspaceButtonMotion(sceneSyncButton);
        sceneVizActions.Children.Add(sceneSyncButton);
        sceneVizActions.Children.Add(sceneAutoViz);
        sceneVizActions.Children.Add(menu);
        liveSceneState.VerticalAlignment=VerticalAlignment.Center;
        liveSceneState.Margin=new Thickness(0,0,8,5);
        sceneVizActions.Children.Insert(0,liveSceneState);
    }

    void SyncSceneViz() {
        if(liveBusy||liveLoading||sceneBusy||sceneRepeatRunning)return;
        bool same=String.IsNullOrWhiteSpace(sceneVizProject)||(!String.IsNullOrWhiteSpace(liveProject)&&
            SameConfigurationPath(sceneVizProject,liveProject));
        SetSceneVizFollow(true);
        if(liveConnected&&!livePointsOnly&&liveScene!=null&&same) {
            LiveResumeViews();
            if(liveSceneVisual.Content!=null)LiveFitScene();
        }else LiveConnect(true);
    }

    void BuildSceneViewTools(Grid viewer) {
        sceneViewTools=new WrapPanel { Margin=new Thickness(8,0,8,0) };
        sceneShowCad=new CheckBox { Content="模型",IsChecked=true,Margin=new Thickness(0,7,13,5) };
        sceneShowCloud=new CheckBox { Content="点云",IsChecked=true,Margin=new Thickness(0,7,13,5) };
        sceneMoveCad=new CheckBox { Content="编辑模型",Margin=new Thickness(0,7,13,5),
            ToolTip="开启后左键移动 STL，Shift＋左键旋转 STL，Alt＋左键旋转视角。右键或中键平移视角。" };
        sceneTcpPick=new CheckBox { Content="点选 TCP 作用面",Margin=new Thickness(0,7,12,5),
            ToolTip="单击夹具表面，定位后计算法兰 TCP。" };
        sceneShowCad.Click+=(s,e)=>SceneVisibility();
        sceneShowCloud.Click+=(s,e)=>SceneVisibility();
        sceneTcpPick.Click+=(s,e)=>SceneBeginTcpPick();
        foreach (var control in new[]{sceneShowCad,sceneShowCloud,sceneMoveCad,sceneTcpPick}) sceneViewTools.Children.Add(control);
        sceneNudgeButton=SLButton("位姿微调",SceneNudgeDialog);
        sceneNudgeButton.Visibility=Visibility.Collapsed;
        sceneViewTools.Children.Add(sceneNudgeButton);
        sceneViewTools.Children.Add(SLButton("适应画面",()=>SceneFit(true)));
        var modelTools=new StackPanel { Margin=new Thickness(8) };
        var modelPopup=new Popup { StaysOpen=false,AllowsTransparency=true,Placement=PlacementMode.Bottom,Child=SLCard(modelTools) };
        modelTools.Children.Add(SLButton("模型颜色",()=>{modelPopup.IsOpen=false;SceneModelStyleDialog();}));
        modelTools.Children.Add(SLButton("面尺寸 / TCP",()=>{modelPopup.IsOpen=false;SceneSurfaceMenu();}));
        modelTools.Children.Add(SLButton("从 Viz 读取夹具",()=>{modelPopup.IsOpen=false;SceneChooseVizTool();}));
        modelTools.Children.Add(SLButton("更多辅助",()=>{modelPopup.IsOpen=false;SceneAssistDialog();}));
        var model=SLButton("模型工具",()=>modelPopup.IsOpen=!modelPopup.IsOpen);
        modelPopup.PlacementTarget=model;
        sceneViewTools.Children.Add(model);
        var displayTools=new WrapPanel { MaxWidth=380,Margin=new Thickness(8) };
        var lightDrag=new CheckBox { Content="轻量拖动",IsChecked=sceneLightDrag,Margin=new Thickness(6,7,10,5) };
        lightDrag.Click+=(s,e)=>{sceneLightDrag=lightDrag.IsChecked==true;SceneSaveViewOptions();};
        displayTools.Children.Add(lightDrag);
        SceneDisplayTools(displayTools);
        var displayPopup=new Popup { StaysOpen=false,AllowsTransparency=true,Placement=PlacementMode.Bottom,Child=SLCard(displayTools) };
        var display=SLButton("显示设置",()=>displayPopup.IsOpen=!displayPopup.IsOpen);
        displayPopup.PlacementTarget=display;
        displayTools.Children.Add(SceneMenuButton(displayPopup,"还原布局",ResetSceneLayout));
        sceneViewTools.Children.Add(display);
        sceneFocusButton=SLButton("专注视图",ToggleSceneFocus);
        sceneViewTools.Children.Add(sceneFocusButton);
        viewer.Children.Add(sceneViewTools);
    }

    bool SceneModelReady() { return sceneEntry!=null && sceneStlPath!=null && File.Exists(sceneStlPath.Text); }
    bool SceneCloudReady() { return sceneCloudPath!=null && File.Exists(sceneCloudPath.Text); }

    void RefreshSceneAcquisitionActions() {
        if (sceneActionGuide==null || sceneMatchStep==null) return;
        bool busy=sceneBusy||sceneRepeatRunning,model=SceneModelReady(),cloud=SceneCloudReady();
        bool camera=sceneIp.Length>0;
        bool canStart=!busy&&!sceneVizPickView;
        if(sceneNudgeButton!=null)sceneNudgeButton.Visibility=canStart&&sceneCad!=null&&sceneMoveCad.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
        sceneActionGuide.Text=busy?"正在处理场景数据":!model?"选择定位物体":sceneConfirmed?"位置已确认":sceneResult!=null||sceneManualEdited?
            "检查叠加结果，确认位置":cloud?"选区并匹配":camera?"拍照或导入点云":"导入点云，或选择 Vision 工程后拍照";
        sceneActionGuide.Visibility=busy&&!sceneFocus?Visibility.Visible:Visibility.Collapsed;
        bool vizModel=SceneFollowingViz&&LiveSceneShown&&sceneFollowGuid.Length>0;
        bool unresolvedViz=SceneFollowingViz&&LiveSceneShown&&sceneFollowName.Length>0&&!vizModel;
        sceneModelStep.Text=sceneFollowName.Length>0?"Viz 选中 · "+sceneFollowName:model?"定位物体 · "+sceneEntry.name:"未选物体";
        sceneModelStep.ToolTip=sceneModelStep.Text;
        sceneThicknessButton.IsEnabled=!busy&&!sceneThicknessReading&&!unresolvedViz&&(vizModel||model);
        sceneThicknessButton.ToolTip=sceneThicknessButton.IsEnabled?(vizModel?"加厚："+sceneFollowName:"加厚："+sceneEntry.name):sceneThicknessButton.ToolTip;
        sceneCaptureStep.Text=cloud?Path.GetFileName(sceneCloudPath.Text):camera?
            (sceneVisionName.Length>0?sceneVisionName:"相机已配置"):"可导入点云，拍照需先选工程";
        sceneMatchStep.Text=sceneConfirmed?"位置已确认":sceneResult!=null||sceneManualEdited?
            "检查右侧结果并确认位置":cloud?"可选区匹配":"等待点云";
        sceneSolutionButton.Visibility=camera?Visibility.Collapsed:Visibility.Visible;
        sceneSolutionButton.IsEnabled=canStart;
        sceneChangeCaptureProject.Visibility=camera?Visibility.Visible:Visibility.Collapsed;
        sceneCaptureButton.Visibility=camera?Visibility.Visible:Visibility.Collapsed;
        sceneCaptureMenu.IsEnabled=canStart;
        if(sceneSyncButton!=null)sceneSyncButton.IsEnabled=!busy;
        sceneCaptureButton.IsEnabled=canStart&&model&&camera;
        sceneImportCloudButton.IsEnabled=canStart&&model;
        sceneRegisterButton.IsEnabled=canStart&&model&&cloud;
        sceneReuseMatchButton.Visibility=model&&cloud&&SceneHasCrops()?Visibility.Visible:Visibility.Collapsed;
        sceneReuseMatchButton.IsEnabled=sceneRegisterButton.IsEnabled;
        sceneStopAction.Visibility=busy?Visibility.Visible:Visibility.Collapsed;
        ActionPriority(sceneSolutionButton,!camera&&model&&!cloud);
        ActionPriority(sceneModelButton,!model&&!vizModel);
        ActionPriority(sceneThicknessButton,vizModel&&sceneThicknessButton.IsEnabled);
        ActionPriority(sceneCaptureButton,sceneCaptureButton.IsEnabled&&!cloud);
        ActionPriority(sceneImportCloudButton,sceneImportCloudButton.IsEnabled&&!cloud&&!camera);
        ActionPriority(sceneRegisterButton,sceneRegisterButton.IsEnabled&&sceneResult==null);
        ActionPriority(sceneConfirmButton,(sceneResult!=null||sceneManualEdited)&&!sceneConfirmed);
        ActionPriority(sceneExportButton,sceneConfirmed);
    }
}
}

