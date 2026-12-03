using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MechMindExportTool {
// Explicit ranges/callbacks win. Scalar numeric editors also opt in on focus.
public static class GzcNumericWheel {
 static bool namedInstalled;
 static readonly DependencyProperty IntegerProperty=DependencyProperty.RegisterAttached("Integer",typeof(bool),typeof(GzcNumericWheel),new PropertyMetadata(false));
 static readonly DependencyProperty BoundProperty=DependencyProperty.RegisterAttached("Bound",typeof(bool),typeof(GzcNumericWheel),new PropertyMetadata(false));
 public static bool Adjust(TextBox field,int delta,ModifierKeys modifiers,double step,double minimum,double maximum) {
  if(delta==0||!field.IsEnabled||field.IsReadOnly||!field.IsKeyboardFocused)return false;
  double value;if(!double.TryParse(field.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out value)||double.IsNaN(value)||double.IsInfinity(value))return true;
  double multiplier=(modifiers&ModifierKeys.Shift)!=0?.1:(modifiers&ModifierKeys.Control)!=0?10:1;
  bool integer=(bool)field.GetValue(IntegerProperty);
  double next=integer?Math.Round(value)+Math.Sign(delta)*Math.Max(1,Math.Round(Math.Abs(delta)/120.0))*Math.Max(1,Math.Round(step*multiplier)):value+step*multiplier*delta/120.0;
  if(double.IsNaN(next)||double.IsInfinity(next))return true;
  next=Math.Max(minimum,Math.Min(maximum,next));
  string text=next.ToString("0.###############",CultureInfo.InvariantCulture);
  if(text=="-0")text="0";
  if(field.Text!=text){int caret=field.CaretIndex;field.SetCurrentValue(TextBox.TextProperty,text);field.CaretIndex=Math.Min(caret,text.Length);}
  return true;
 }
 public static void Enable(TextBox field,double step=1,double minimum=double.NegativeInfinity,double maximum=double.PositiveInfinity,Action changed=null) {
  if((bool)field.GetValue(BoundProperty))return;field.SetValue(BoundProperty,true);
  string hint="点击数值框后滚轮调节：每格 "+step.ToString("0.#########",CultureInfo.InvariantCulture)+"；Shift 细调 ×0.1，Ctrl 快调 ×10。";
  field.ToolTip=field.ToolTip==null?hint:field.ToolTip+"\n"+hint;
  field.PreviewMouseWheel+=(s,e)=>{string before=field.Text;if(!Adjust(field,e.Delta,Keyboard.Modifiers,step,minimum,maximum))return;e.Handled=true;if(before!=field.Text&&changed!=null)changed();};
 }
 public static void EnableInteger(TextBox field,double minimum=0,double maximum=double.PositiveInfinity){field.SetValue(IntegerProperty,true);Enable(field,1,minimum,maximum);}
 public static void InstallNamedEditors(){if(namedInstalled)return;namedInstalled=true;EventManager.RegisterClassHandler(typeof(TextBox),FrameworkElement.LoadedEvent,new RoutedEventHandler((s,e)=>{var field=s as TextBox;if(field==null||e.OriginalSource!=field)return;switch(field.Name){case "DoRangeStart":case "DoRangeEnd":case "DiRangeStart":case "DiRangeEnd":EnableInteger(field);break;case "Repeat":case "HomeRepeat":case "CaptureCount":EnableInteger(field,1);break;case "Interval":case "CaptureSeconds":case "ProbeObserveSeconds":Enable(field,.1,0);break;case "ManualIdleSeconds":Enable(field,1,.1);break;default:AutoEnable(field);break;}}));EventManager.RegisterClassHandler(typeof(TextBox),UIElement.GotKeyboardFocusEvent,new KeyboardFocusChangedEventHandler((s,e)=>AutoEnable((TextBox)s)));EventManager.RegisterClassHandler(typeof(TextBox),UIElement.PreviewMouseWheelEvent,new MouseWheelEventHandler((s,e)=>{var field=(TextBox)s;if((bool)field.GetValue(BoundProperty)||!field.IsKeyboardFocused)return;if(AutoEnable(field)&&Adjust(field,e.Delta,Keyboard.Modifiers,AutomaticStep(field),AutomaticInteger(field)?0:double.NegativeInfinity,double.PositiveInfinity))e.Handled=true;}));}
 static string NumericHint(TextBox field){string hint=field.Name??"";var label=System.Windows.Automation.AutomationProperties.GetLabeledBy(field);if(label!=null)hint+=" "+System.Windows.Automation.AutomationProperties.GetName(label);var binding=System.Windows.Data.BindingOperations.GetBinding(field,TextBox.TextProperty);if(binding!=null&&binding.Path!=null)hint+=" "+binding.Path.Path;var parent=field.Parent as Panel;if(parent!=null){int index=parent.Children.IndexOf(field);for(int i=Math.Max(0,index-1);i<=Math.Min(parent.Children.Count-1,index+1);i++){var text=parent.Children[i] as TextBlock;if(text!=null)hint+=" "+text.Text;}}return hint.ToLowerInvariant();}
 static bool AutomaticInteger(TextBox field){string hint=NumericHint(field);return new[]{"port","count","repeat","times","编号","次数","数量","点数","端口","do","di"}.Any(x=>hint.Contains(x))&&!new[]{"秒","时间","seconds"}.Any(x=>hint.Contains(x));}
 static double AutomaticStep(TextBox field){string hint=NumericHint(field);return new[]{"qw","qx","qy","qz","四元数"}.Any(x=>hint.Contains(x))?.001:new[]{"秒","时间","seconds","timeout","interval","厚度","外扩"}.Any(x=>hint.Contains(x))?.1:1;}
 public static bool AutoEnable(TextBox field){if((bool)field.GetValue(BoundProperty))return true;if(field.IsReadOnly||field.AcceptsReturn)return false;string hint=NumericHint(field);if(new[]{"name","path","host","address","search","username","名称","路径","目录","地址","文件","ip地址","账号","搜索"}.Any(x=>hint.Contains(x)))return false;double value;if(!double.TryParse(field.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out value)||double.IsNaN(value)||double.IsInfinity(value))return false;if(AutomaticInteger(field))EnableInteger(field);else Enable(field,AutomaticStep(field));return true;}
 public static void EnableLabeled(TextBox field,string label){if(string.IsNullOrWhiteSpace(label))return;string name=label.ToLowerInvariant();if(new[]{"名称","路径","目录","地址","文件","ip","密码","账号","四元数","位姿","型号"}.Any(word=>name.Contains(word)))return;if(new[]{"次数","数量","编号","端口","点数"}.Any(word=>name.Contains(word))){EnableInteger(field);return;}if(new[]{"mm","°","秒","时间","角度","间距","厚度","外扩","半径","直径","长度","宽度","高度","精度","比例","倍率","步长","速度"}.Any(word=>name.Contains(word)))Enable(field,name.Contains("秒")||name.Contains("时间")||name.Contains("厚度")||name.Contains("外扩")?.1:1);}
}
}
