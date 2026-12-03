using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace MechMindExportTool {
public partial class Tool {
    WrapPanel sceneActionGroups, sceneViewTools;
    Button sceneImportCloudButton, sceneReuseMatchButton, sceneStopAction;

    FrameworkElement BuildSceneAcquisitionActions() {
        sceneActionGroups=new WrapPanel { Margin=new Thickness(0,0,0,6) };
        sceneModelButton=SLButton("选择物体",SceneChooseObject);
        sceneModelButton.MaxWidth=275;
        sceneVizChooseButton=SLButton("选 Viz 物体",SceneShowVizObjects);
        AddSceneActionGroup("物体",sceneModelButton,sceneVizChooseButton,SLButton("相机管理",ShowCameraPositionReview));

        sceneCaptureButton=SLButton("拍照",SceneCaptureAndLocate);
        sceneImportCloudButton=SLButton("导入点云",SceneChooseCloud);
        var acquisitionTools=new StackPanel { Margin=new Thickness(8) };
        var popup=new Popup { StaysOpen=false,AllowsTransparency=true,Placement=PlacementMode.Bottom,Child=SLCard(acquisitionTools) };
        acquisitionTools.Children.Add(SLButton("重复拍照 / 稳定性",()=>{popup.IsOpen=false;SceneRepeatDialog();}));
        acquisitionTools.Children.Add(SLButton("生成拍照姿态 / 预览",()=>{popup.IsOpen=false;ScenePlanDialog();}));
        var more=SLButton("采集工具",()=>popup.IsOpen=!popup.IsOpen);
        popup.PlacementTarget=more;
        AddSceneActionGroup("点云",sceneCaptureButton,sceneImportCloudButton,more);

        sceneRegisterButton=SLButton("选区并匹配",SceneSelectRegions);
        sceneReuseMatchButton=SLButton("沿用选区匹配",SceneRegister);
        sceneStopAction=SLButton("停止",SceneCancel);
        AddSceneActionGroup("匹配",sceneRegisterButton,sceneReuseMatchButton,sceneStopAction);
        return sceneActionGroups;
    }

    void AddSceneActionGroup(string title,params UIElement[] controls) {
        var group=new WrapPanel { Margin=new Thickness(0,0,15,0) };
        var label=SLText(title,true);
        label.FontSize=12;
        label.Margin=new Thickness(0,0,8,4);
        label.VerticalAlignment=VerticalAlignment.Center;
        group.Children.Add(label);
        foreach (var control in controls) group.Children.Add(control);
        sceneActionGroups.Children.Add(group);
    }

    void GroupSceneLiveActions() {
        var root=PageContentRoot(scenePage);
        var strip=root.Children.OfType<WrapPanel>().FirstOrDefault(panel=>panel.Children.Contains(liveSceneFollow));
        if (strip==null) return;
        var options=new StackPanel { Margin=new Thickness(8) };
        var popup=new Popup { StaysOpen=false,AllowsTransparency=true,Placement=PlacementMode.Bottom,Child=SLCard(options) };
        foreach (var control in strip.Children.Cast<UIElement>().Where(control=>control!=liveSceneState).ToArray()) {
            strip.Children.Remove(control);
            options.Children.Add(control);
            var button=control as Button;
            if (button!=null) button.Click+=(s,e)=>popup.IsOpen=false;
        }
        var live=SLButton("实时 Viz",()=>popup.IsOpen=!popup.IsOpen);
        popup.PlacementTarget=live;
        strip.Children.Remove(liveSceneState);
        root.Children.Remove(strip);
        liveSceneState.VerticalAlignment=VerticalAlignment.Center;
        liveSceneState.Margin=new Thickness(0,0,0,4);
        var group=new WrapPanel();
        group.Children.Add(live);
        group.Children.Add(liveSceneState);
        sceneActionGroups.Children.Add(group);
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
        sceneViewTools.Children.Add(SLButton("适应画面",()=>SceneFit(true)));
        var modelTools=new StackPanel { Margin=new Thickness(8) };
        var modelPopup=new Popup { StaysOpen=false,AllowsTransparency=true,Placement=PlacementMode.Bottom,Child=SLCard(modelTools) };
        modelTools.Children.Add(SLButton("模型颜色",()=>{modelPopup.IsOpen=false;SceneModelStyleDialog();}));
        modelTools.Children.Add(SLButton("面尺寸 / TCP",()=>{modelPopup.IsOpen=false;SceneSurfaceMenu();}));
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
        sceneViewTools.Children.Add(display);
        sceneFocusButton=SLButton("专注视图",ToggleSceneFocus);
        sceneViewTools.Children.Add(sceneFocusButton);
        viewer.Children.Add(sceneViewTools);
    }

    bool SceneModelReady() { return sceneEntry!=null && sceneStlPath!=null && File.Exists(sceneStlPath.Text); }
    bool SceneCloudReady() { return sceneCloudPath!=null && File.Exists(sceneCloudPath.Text); }

    void RefreshSceneAcquisitionActions() {
        if (sceneActionGuide==null || sceneImportCloudButton==null) return;
        bool busy=sceneBusy||sceneRepeatRunning,model=SceneModelReady(),cloud=SceneCloudReady();
        bool camera=sceneIp.Length>0;
        bool canStart=!busy&&!sceneVizPickView;
        sceneActionGuide.Text=busy?"正在处理场景数据":!model?"选择定位物体":sceneConfirmed?"位置已确认":sceneResult!=null||sceneManualEdited?
            "检查叠加结果，确认位置":cloud?"选区并匹配":camera?"拍照或导入点云":"导入点云，或选择 Vision 工程后拍照";
        sceneCaptureButton.IsEnabled=canStart&&model&&camera;
        sceneImportCloudButton.IsEnabled=canStart&&model;
        sceneRegisterButton.IsEnabled=canStart&&model&&cloud;
        sceneReuseMatchButton.Visibility=model&&cloud&&SceneHasCrops()?Visibility.Visible:Visibility.Collapsed;
        sceneReuseMatchButton.IsEnabled=sceneRegisterButton.IsEnabled;
        sceneStopAction.Visibility=busy?Visibility.Visible:Visibility.Collapsed;
        ActionPriority(sceneSolutionButton,!camera&&model&&!cloud);
        ActionPriority(sceneModelButton,!model);
        ActionPriority(sceneCaptureButton,sceneCaptureButton.IsEnabled&&!cloud);
        ActionPriority(sceneImportCloudButton,sceneImportCloudButton.IsEnabled&&!cloud&&!camera);
        ActionPriority(sceneRegisterButton,sceneRegisterButton.IsEnabled&&sceneResult==null);
        ActionPriority(sceneConfirmButton,(sceneResult!=null||sceneManualEdited)&&!sceneConfirmed);
        ActionPriority(sceneExportButton,sceneConfirmed);
    }
}
}

