using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace MechMindExportTool {
    sealed class GlassDateReel : StackPanel {
        readonly ComboBox year, month, day;

        public GlassDateReel(string label, DateTime date) {
            Orientation=Orientation.Horizontal;
            year=Wheel(label+"年份","年",Enumerable.Range(1900,8100).ToArray(),date.Year,86);
            month=Wheel(label+"月份","月",Enumerable.Range(1,12).ToArray(),date.Month,58);
            day=Wheel(label+"日期","日",Enumerable.Range(1,DateTime.DaysInMonth(date.Year,date.Month)).ToArray(),date.Day,58);
            year.SelectionChanged+=(s,e)=>RefreshDays();
            month.SelectionChanged+=(s,e)=>RefreshDays();
        }

        public DateTime Date { get { return new DateTime((int)year.SelectedItem,(int)month.SelectedItem,(int)day.SelectedItem); } }

        public void SetDate(DateTime date) {
            if(date.Year<1900)return;
            year.SelectedItem=date.Year;
            month.SelectedItem=date.Month;
            day.SelectedItem=date.Day;
        }

        void RefreshDays() {
            if(year.SelectedItem==null||month.SelectedItem==null)return;
            int limit=DateTime.DaysInMonth((int)year.SelectedItem,(int)month.SelectedItem);
            int previous=(int?)day.SelectedItem??1;
            day.ItemsSource=Enumerable.Range(1,limit).ToArray();
            day.SelectedItem=Math.Min(previous,limit);
        }

        ComboBox Wheel(string name,string unit,int[] values,int selected,double width) {
            var control=new ComboBox{ItemsSource=values,SelectedItem=selected,Width=width,MaxDropDownHeight=230,Tag="GlassSelect"};
            control.SetResourceReference(ItemsControl.ItemsPanelProperty,"GzcReelItems");
            VirtualizingPanel.SetVirtualizationMode(control,VirtualizationMode.Recycling);
            control.PreviewMouseWheel+=(s,e)=>{
                if(control.IsDropDownOpen||!control.IsKeyboardFocusWithin)return;
                control.SelectedIndex=Math.Max(0,Math.Min(control.Items.Count-1,control.SelectedIndex-Math.Sign(e.Delta)));
                e.Handled=true;
            };
            AutomationProperties.SetName(control,name);
            Children.Add(control);
            Children.Add(new TextBlock{Text=unit,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(4,0,8,0)});
            return control;
        }
    }

    public partial class Tool {
        RadioButton customLogDates;
        GlassDateReel logFrom,logThrough;

        void InitGlassLogDates() {
            var modes=E<StackPanel>("LogModeRow");
            customLogDates=new RadioButton{Content="自定义日期",GroupName="LogMode",Margin=new Thickness(20,0,0,0)};
            modes.Children.Insert(3,customLogDates);
            var parent=(Panel)LogicalTreeHelper.GetParent(modes);
            var range=new WrapPanel{Margin=new Thickness(0,0,0,12)};
            var today=DateTime.Today;
            logFrom=new GlassDateReel("起始",today);
            logThrough=new GlassDateReel("结束",today);
            foreach(var item in new[]{new{Label="起始日期",Reel=logFrom},new{Label="结束日期",Reel=logThrough}}){
                var stack=new StackPanel{Margin=new Thickness(0,0,16,6)};
                stack.Children.Add(SLText(item.Label));
                stack.Children.Add(item.Reel);
                range.Children.Add(stack);
            }
            var dateControls=MountOriginalGlass(range,true,DateField(logFrom,"起始日期"),DateField(logThrough,"结束日期"));
            dateControls.Visibility=Visibility.Collapsed;
            parent.Children.Insert(parent.Children.IndexOf(modes)+1,dateControls);
            customLogDates.Checked+=(s,e)=>{dateControls.Visibility=Visibility.Visible;Modes();};
            customLogDates.Unchecked+=(s,e)=>dateControls.Visibility=Visibility.Collapsed;
            dateControls.SetBinding(UIElement.IsEnabledProperty,new System.Windows.Data.Binding("IsEnabled"){Source=modes});
        }

        OriginalGlassField DateField(GlassDateReel reel,string name) {
            return new OriginalGlassField{Control=reel,Kind="date",Label=name,
                Value=()=>reel.Date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
                Change=value=>{
                    DateTime date;
                    if(DateTime.TryParseExact(value as string,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out date))
                        reel.SetDate(date);
                }};
        }

        string LogDateArgument(GlassDateReel reel) {
            return customLogDates!=null&&customLogDates.IsChecked==true?reel.Date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture):null;
        }

        FrameworkElement GlassSlideConfirmation(string label,Action confirm) {
            var slider=new Slider{Minimum=0,Maximum=100,SmallChange=10,LargeChange=25,Height=38,Margin=new Thickness(0,6,0,0),
                HorizontalAlignment=HorizontalAlignment.Left,Width=270,IsMoveToPointEnabled=false};
            slider.SetResourceReference(FrameworkElement.StyleProperty,"GzcSlideConfirm");
            AutomationProperties.SetName(slider,label);
            slider.ToolTip="滑到最右后松开。键盘可按 End，再按 Enter。";
            Action complete=()=>{
                bool accepted=slider.Value>=slider.Maximum-0.01;
                slider.Value=slider.Minimum;
                if(accepted)try{confirm();}catch(Exception error){Message(error.GetBaseException().Message);}
            };
            slider.AddHandler(Thumb.DragCompletedEvent,new DragCompletedEventHandler((s,e)=>{
                if(e.Canceled)slider.Value=0;
                else complete();
            }));
            slider.PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Enter){e.Handled=true;complete();}
                if(e.Key==Key.Escape)slider.Value=0;
            };
            slider.LostKeyboardFocus+=(s,e)=>slider.Value=0;
            var grid=new Grid{HorizontalAlignment=HorizontalAlignment.Left};
            grid.Children.Add(slider);
            grid.Children.Add(new TextBlock{Text=label,IsHitTestVisible=false,VerticalAlignment=VerticalAlignment.Center,
                HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(16,6,0,0)});
            var host=MountOriginalGlass(grid,false,new OriginalGlassField{
                Control=grid,Kind="slide",Label=label,Change=value=>{if(value is bool&&(bool)value)confirm();}
            });
            if(host!=grid)host.Width=320;
            return host;
        }
    }
}
