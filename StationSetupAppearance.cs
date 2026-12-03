using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace MechMindExportTool {
internal static class StationSetupAppearance {
    public static void Apply(Window window) {
        window.Resources["Gzc.SetupWorkspaceAppearance"]=true;
        window.Resources["Gzc.ButtonRadius"]=new CornerRadius(16);
        window.Resources["Gzc.PanelRadius"]=new CornerRadius(20);
        window.Resources["Gzc.InputRadius"]=new CornerRadius(14);
        window.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(Styles));
    }

    public static void Field(Control input) {
        input.SetResourceReference(Control.BackgroundProperty,"Gzc.SetupField");
        input.SetResourceReference(FrameworkElement.HeightProperty,"Gzc.StationActionHeight");
        input.Margin=new Thickness(4,0,14,6);
        input.VerticalAlignment=VerticalAlignment.Center;
        input.Padding=new Thickness(10,4,10,4);
    }

    public static void Table(DataGrid grid,Style sharedHeader) {
        var header=new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader),sharedHeader);
        header.Setters.Add(new Setter(Control.BackgroundProperty,new DynamicResourceExtension("Gzc.SetupGridHeader")));
        header.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(6,7,5,7)));
        grid.ColumnHeaderStyle=header;
    }

    public static void UpdateResources(ResourceDictionary resources,bool dark) {
        bool glass=GzcGlass.Enabled;
        resources["Gzc.SetupRail"]=Tint(dark,glass,73,38,57,75,225,241,255);
        resources["Gzc.SetupField"]=Tint(dark,glass,92,32,52,72,246,251,255);
        resources["Gzc.SetupRow"]=Tint(dark,glass,25,24,45,66,249,253,255);
        resources["Gzc.SetupRowAlternate"]=Tint(dark,glass,43,49,70,94,229,242,255);
        resources["Gzc.SetupGridHeader"]=Tint(dark,glass,97,47,66,87,228,241,253);
        resources["Gzc.SetupHover"]=Tint(dark,glass,130,60,86,117,242,251,255);
        resources["Gzc.SetupSelected"]=Tint(dark,glass,218,50,88,126,220,240,255);
        resources["Gzc.SetupSelectedText"]=Tint(dark,false,255,231,245,255,24,77,126);
    }

    static Brush Tint(bool dark,bool glass,byte alpha,byte dr,byte dg,byte db,byte lr,byte lg,byte lb) {
        var brush=new SolidColorBrush(Color.FromArgb(glass?alpha:(byte)255,dark?dr:lr,dark?dg:lg,dark?db:lb));
        brush.Freeze();
        return brush;
    }

    const string Styles=@"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
 <Style TargetType='TabControl'>
  <Setter Property='Background' Value='Transparent'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='TabControl'>
   <DockPanel KeyboardNavigation.TabNavigation='Local'>
    <Border DockPanel.Dock='Top' Background='{DynamicResource Gzc.SetupRail}'
      BorderBrush='{DynamicResource Gzc.Border.FFD4DFEA}' BorderThickness='1'
      CornerRadius='20' Padding='4' Margin='0,0,0,15' HorizontalAlignment='Left'>
      <TabPanel IsItemsHost='True' KeyboardNavigation.TabIndex='1' Margin='1'/>
    </Border>
    <ContentPresenter x:Name='PART_SelectedContentHost' ContentSource='SelectedContent'/>
   </DockPanel>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType='TabItem'>
  <Setter Property='Cursor' Value='Hand'/>
  <Setter Property='Foreground' Value='{DynamicResource Gzc.Foreground.FF254460}'/>
  <Setter Property='FontWeight' Value='SemiBold'/>
  <Setter Property='Margin' Value='2,0'/>
  <Setter Property='Padding' Value='15,8'/>
  <Setter Property='MinHeight' Value='36'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='TabItem'>
   <Border x:Name='Segment' CornerRadius='15' BorderThickness='1' BorderBrush='Transparent'
     Background='Transparent' Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
    <ContentPresenter ContentSource='Header' RecognizesAccessKey='True' HorizontalAlignment='Center' VerticalAlignment='Center'/>
   </Border>
   <ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'>
     <Setter TargetName='Segment' Property='Background' Value='{DynamicResource Gzc.SetupHover}'/>
    </Trigger>
    <Trigger Property='IsSelected' Value='True'>
     <Setter TargetName='Segment' Property='Background' Value='{DynamicResource Gzc.SetupSelected}'/>
     <Setter TargetName='Segment' Property='BorderBrush' Value='{DynamicResource Gzc.Border.FF95B5CF}'/>
     <Setter Property='Foreground' Value='{DynamicResource Gzc.SetupSelectedText}'/>
    </Trigger>
    <Trigger Property='IsKeyboardFocused' Value='True'>
     <Setter TargetName='Segment' Property='BorderBrush' Value='{DynamicResource Gzc.Border.FF3488CF}'/>
    </Trigger>
   </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType='DataGrid'>
  <Setter Property='Background' Value='Transparent'/>
  <Setter Property='Foreground' Value='{DynamicResource Gzc.Foreground.FF20324D}'/>
  <Setter Property='RowBackground' Value='{DynamicResource Gzc.SetupRow}'/>
  <Setter Property='AlternatingRowBackground' Value='{DynamicResource Gzc.SetupRowAlternate}'/>
  <Setter Property='BorderThickness' Value='0'/>
  <Setter Property='GridLinesVisibility' Value='Horizontal'/>
  <Setter Property='HorizontalGridLinesBrush' Value='{DynamicResource Gzc.Border.FFD4DFEA}'/>
  <Setter Property='HeadersVisibility' Value='Column'/>
  <Setter Property='MinRowHeight' Value='31'/>
 </Style>
 <Style TargetType='ListBox'>
  <Setter Property='Background' Value='Transparent'/>
  <Setter Property='Foreground' Value='{DynamicResource Gzc.Foreground.FF20324D}'/>
  <Setter Property='BorderThickness' Value='0'/>
 </Style>
</ResourceDictionary>";
}
}
