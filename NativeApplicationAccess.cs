using System;using System.Collections.Generic;using System.Diagnostics;using System.Linq;using System.IO;using System.Security.Cryptography;using System.Text;using System.Windows;using System.Windows.Controls;using System.Windows.Controls.Primitives;using System.Windows.Input;using System.Windows.Media;using System.Windows.Threading;
namespace MechMindExportTool {public partial class Tool {
 bool applicationAccessRequired;readonly Stopwatch applicationAccessClock=Stopwatch.StartNew();double applicationAccessDeadline;
 DispatcherTimer applicationAccessTimer;Window applicationAccessWindow;TextBlock applicationAccessLabel;DockPanel applicationAccessBar;readonly HashSet<Window> applicationAccessWindows=new HashSet<Window>();
 static readonly string[] ApplicationAdminHashes=(Environment.GetEnvironmentVariable("GZC_ADMIN_PASSWORD_SHA256")??"")
   .Split(new[]{','},StringSplitOptions.RemoveEmptyEntries)
   .Select(value=>value.Trim().ToLowerInvariant())
   .Where(value=>System.Text.RegularExpressions.Regex.IsMatch(value,@"\A[0-9a-f]{64}\z")).ToArray();
 bool ApplicationAccessValid{get{return !applicationAccessRequired||applicationAccessClock.Elapsed.TotalSeconds<applicationAccessDeadline;}}
 object ApplicationAccessSnapshot(){return new{enabled=applicationAccessRequired,valid=ApplicationAccessValid,remaining=ApplicationAccessValid&&applicationAccessRequired?Math.Max(0,applicationAccessDeadline-applicationAccessClock.Elapsed.TotalSeconds):0,duration=7200};}

 string ApplicationAccessSettingsPath{get{return Path.Combine(settingsFolder,"application_access.json");}}
 bool LoadApplicationAccessPreference(){
  if(!File.Exists(ApplicationAccessSettingsPath))return false;
  try{return Json.Bool(Json.Read(File.ReadAllText(ApplicationAccessSettingsPath)),"enabled");}
  catch(IOException){return true;}
  catch(System.Security.SecurityException){return true;}
  catch(UnauthorizedAccessException){return true;}
  catch(ArgumentException){return true;}
  catch(InvalidOperationException){return true;}
 }
 void SetApplicationAccessRequired(bool enabled){
  if(enabled==applicationAccessRequired)return;
  if(!enabled)RequireApplicationAccess();
  StationWrite(ApplicationAccessSettingsPath,new{enabled});
  applicationAccessRequired=enabled;
  applicationAccessDeadline=enabled?applicationAccessClock.Elapsed.TotalSeconds+7200:0;
  if(!enabled&&applicationAccessWindow!=null)applicationAccessWindow.Close();
  UpdateApplicationAccess();
  MobileSnapshot();
 }
 StackPanel ApplicationAccessSettingsPanel(){
  var panel=new StackPanel();
  var toggle=new CheckBox{Content="启用软件使用密码",IsChecked=applicationAccessRequired,Margin=new Thickness(0,8,0,8)};
  var message=SLText("启用后，下次打开软件需要验证。");
  toggle.Click+=(s,e)=>{
   try{
    SetApplicationAccessRequired(toggle.IsChecked==true);
    message.Text=applicationAccessRequired?"已启用。下次打开软件需要验证。":"已关闭。下次打开软件直接进入。";
   }catch(Exception error){
    toggle.IsChecked=applicationAccessRequired;
    message.Text=error.GetBaseException().Message;
   }
  };
  panel.Children.Add(toggle);panel.Children.Add(message);
  return panel;
 }

 void InitApplicationAccess(bool useSavedPreference){applicationAccessRequired=useSavedPreference&&LoadApplicationAccessPreference();var root=E<Grid>("MainLayout");var header=root.Children.OfType<StackPanel>().First(x=>Grid.GetRow(x)==0&&Grid.GetColumn(x)==1);var bar=new DockPanel{Margin=new Thickness(0,4,0,4)};var verify=new Button{Name="VerifyApplicationAccess",Content="验证使用密码",Padding=new Thickness(10,4,10,4),MinHeight=32};verify.Click+=(s,e)=>ShowApplicationAccess();DockPanel.SetDock(verify,Dock.Right);bar.Children.Add(verify);applicationAccessLabel=Label("");applicationAccessLabel.VerticalAlignment=VerticalAlignment.Center;bar.Children.Add(applicationAccessLabel);header.Children.Add(bar);applicationAccessBar=bar;
  EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,new RoutedEventHandler((s,e)=>{var target=s as Window;if(target!=null&&OwnThemeWindow(target))BindApplicationAccessWindow(target);}),true);BindApplicationAccessWindow(window);
  applicationAccessTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};applicationAccessTimer.Tick+=(s,e)=>UpdateApplicationAccess();applicationAccessTimer.Start();window.Loaded+=(s,e)=>{UpdateApplicationAccess();if(applicationAccessRequired&&!ApplicationAccessValid)window.Dispatcher.BeginInvoke(new Action(ShowApplicationAccess));};window.Closed+=(s,e)=>applicationAccessTimer.Stop();UpdateApplicationAccess();
 }
 void UpdateApplicationAccess(){if(applicationAccessLabel==null)return;applicationAccessBar.Visibility=applicationAccessRequired?Visibility.Visible:Visibility.Collapsed;applicationAccessLabel.Text=ApplicationAccessValid?"使用验证 · 剩余 "+TimeSpan.FromSeconds(Math.Max(0,applicationAccessDeadline-applicationAccessClock.Elapsed.TotalSeconds)).ToString(@"hh\:mm\:ss"):"需要验证 · 现有流程继续，停止可用";}
 void GrantApplicationAccess(){applicationAccessDeadline=applicationAccessClock.Elapsed.TotalSeconds+7200;UpdateApplicationAccess();if(applicationAccessWindow!=null)applicationAccessWindow.Close();MobileSnapshot();}
 bool ApplicationPasswordMatches(string password){if(string.IsNullOrEmpty(password)||password.Length>128)return false;string digest;using(var hash=SHA256.Create())digest=BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(password))).Replace("-","").ToLowerInvariant();if(ApplicationAdminHashes.Contains(digest))return true;if(mobileSavedPassword.Length==0)return false;byte[] a=Encoding.UTF8.GetBytes(password),b=Encoding.UTF8.GetBytes(mobileSavedPassword);int different=a.Length^b.Length;for(int i=0;i<Math.Max(a.Length,b.Length);i++)different|=(i<a.Length?a[i]:0)^(i<b.Length?b[i]:0);return different==0;}
 void RequireApplicationAccess(){if(!ApplicationAccessValid)throw new Exception("使用验证已到期，请在电脑或手机输入管理员／固定密码；正在执行的流程继续，停止可用。");}
 bool ApplicationStopAction(string action,Dictionary<string,object> data=null){return action=="stop"||action=="io_stop"||action=="viz_stop"||action=="robot_lock"||action=="probe_stop"||action=="observe_stop"||action=="manual_enable"&&!Json.Bool(data,"enabled")||action=="io_enable"&&!Json.Bool(data,"enabled");}
 void ApplicationIoGuard(object command){if(ApplicationAccessValid)return;var data=Json.Read(Json.Write(command));string action=Json.Str(data,"action");if(ApplicationStopAction(action,data)||new[]{"exit","config","connect","connect_direct","disconnect","probe_preview","mapping_preview","import_viz","read_viz"}.Contains(action))return;RequireApplicationAccess();}
 bool AccessReadOnlyInput(DependencyObject source){for(var node=source;node!=null;node=node is Visual||node is System.Windows.Media.Media3D.Visual3D?VisualTreeHelper.GetParent(node):LogicalTreeHelper.GetParent(node)){
   if(node is ScrollBar||node is Thumb||node is TabItem||node is Expander)return true;
   var button=node as ButtonBase;if(button!=null){string label=Convert.ToString(button.Content),name=button.Name;if(name.IndexOf("Stop",StringComparison.OrdinalIgnoreCase)>=0||name.StartsWith("Nav")||name=="VerifyApplicationAccess"||label.Contains("停止")||label=="■ 停止"||label.Contains("取消")||label.Contains("关闭")||label=="帮助"||label.Contains("返回")||label.Contains("适应")||label.Contains("聚焦"))return true;return false;}
   var field=node as TextBoxBase;if(field!=null)return field.IsReadOnly;if(node is PasswordBox||node is ComboBox||node is Slider||node is MenuItem||node is System.Windows.Controls.Viewport3D)return false;
  }return true;}
 void BindApplicationAccessWindow(Window target){if(!applicationAccessWindows.Add(target))return;target.Closed+=(s,e)=>applicationAccessWindows.Remove(target);MouseButtonEventHandler mouse=(s,e)=>{if(!applicationAccessRequired||ApplicationAccessValid||target==applicationAccessWindow)return;if(!AccessReadOnlyInput(e.OriginalSource as DependencyObject)){e.Handled=true;ShowApplicationAccess();}};target.PreviewMouseDown+=mouse;target.PreviewDrop+=(s,e)=>{if(applicationAccessRequired&&!ApplicationAccessValid)e.Handled=true;};target.PreviewMouseWheel+=(s,e)=>{if(applicationAccessRequired&&!ApplicationAccessValid&&target!=applicationAccessWindow&&!AccessReadOnlyInput(e.OriginalSource as DependencyObject))e.Handled=true;};target.PreviewKeyDown+=(s,e)=>{if(!applicationAccessRequired||ApplicationAccessValid||target==applicationAccessWindow||e.Key==Key.Escape||e.Key==Key.Tab||e.Key==Key.F1||e.Key==Key.F4&&(Keyboard.Modifiers&ModifierKeys.Alt)!=0)return;if(!AccessReadOnlyInput(e.OriginalSource as DependencyObject)){e.Handled=true;ShowApplicationAccess();}};}
 void ShowApplicationAccess(){ShowPasswordCard();}
}}
