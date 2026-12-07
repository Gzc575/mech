using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace MechMindExportTool {
public partial class Tool {
 void InstallOnlineProgramNavigation(Panel parent, TextBox editor, Func<Button> saveButton){
  var row=new DockPanel{Margin=new Thickness(0,0,0,6)};
  var cursor=SLText("");
  cursor.VerticalAlignment=VerticalAlignment.Center;
  DockPanel.SetDock(cursor,Dock.Right);
  row.Children.Add(cursor);
  var box=new TextBox{MinWidth=140,MaxWidth=390,HorizontalAlignment=HorizontalAlignment.Left,
    ToolTip="输入文字，回车找下一处；输入 :行号 跳转。Shift + 回车向上查找。"};
  System.Windows.Automation.AutomationProperties.SetName(box,"查找文字或跳转行");
  var toggle=SLButton("查找 / 跳行",()=>{box.Focus();box.SelectAll();});
  DockPanel.SetDock(toggle,Dock.Left);
  row.Children.Add(toggle);
  row.Children.Add(box);
  parent.Children.Add(row);
  Action update=()=>{
   int index=editor.GetLineIndexFromCharacterIndex(editor.CaretIndex);
   cursor.Text=index<0?"":String.Format(CultureInfo.InvariantCulture,
    "行 {0} / {1} · 列 {2}",index+1,Math.Max(1,editor.LineCount),editor.CaretIndex-editor.GetCharacterIndexFromLineIndex(index)+1);
  };
  editor.SelectionChanged+=(s,e)=>update();
  editor.TextChanged+=(s,e)=>update();
  Action<bool> find=backward=>{
   string query=box.Text;
   if(string.IsNullOrEmpty(query))return;
   if(query.StartsWith(":",StringComparison.Ordinal)){
    int line;
    if(!Int32.TryParse(query.Substring(1),NumberStyles.None,CultureInfo.InvariantCulture,out line)||line<1||line>editor.LineCount){
     cursor.Text="行号超出范围";return;
    }
    editor.CaretIndex=editor.GetCharacterIndexFromLineIndex(line-1);
    editor.ScrollToLine(line-1);
    editor.Focus();
    update();
    return;
   }
   int match=FindOnlineProgramText(editor.Text,query,editor.SelectionStart,editor.SelectionLength,backward);
   if(match<0){cursor.Text="未找到";return;}
   editor.Focus();
   editor.Select(match,query.Length);
   int index=editor.GetLineIndexFromCharacterIndex(match);
   if(index>=0)editor.ScrollToLine(index);
   update();
  };
  box.PreviewKeyDown+=(s,e)=>{
   if(e.Key!=Key.Enter)return;
   e.Handled=true;
   find((Keyboard.Modifiers&ModifierKeys.Shift)!=0);
  };
  parent.PreviewKeyDown+=(s,e)=>{
   if(e.Key==Key.F3&&!string.IsNullOrEmpty(box.Text)){
    find((Keyboard.Modifiers&ModifierKeys.Shift)!=0);e.Handled=true;
   }else if(Keyboard.Modifiers==ModifierKeys.Control&&(e.Key==Key.F||e.Key==Key.G)){
    box.Focus();
    if(e.Key==Key.G){box.Text=":";box.CaretIndex=1;}else box.SelectAll();
    e.Handled=true;
   }else if(Keyboard.Modifiers==ModifierKeys.Control&&e.Key==Key.S){
    var button=saveButton();
    if(button!=null&&button.IsEnabled){button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,button));e.Handled=true;}
   }
  };
  update();
 }

 internal static string SaveRokaeProgramCopy(string source,string destination,string program){
  string filename=Path.GetFileName(source),name=Path.GetFileNameWithoutExtension(filename);
  string sourceFolder=Path.GetDirectoryName(source);
  string stage=Path.Combine(destination,".gzc-rl-"+Guid.NewGuid().ToString("N"));
  Directory.CreateDirectory(stage);
  try{
   File.WriteAllText(Path.Combine(stage,filename),program,new UTF8Encoding(false));
   foreach(string suffix in new[]{"_var.json","_point.json"}){
    string companion=name+suffix,path=Path.Combine(sourceFolder,companion);
    if(File.Exists(path))File.Copy(path,Path.Combine(stage,companion));
   }
   for(int index=1;index<=100;index++){
    string target=Path.Combine(destination,name+"_GZC"+(index==1?"":"_"+index.ToString(CultureInfo.InvariantCulture)));
    try{Directory.Move(stage,target);return Path.Combine(target,filename);}
    catch(IOException){if(!Directory.Exists(target)&&!File.Exists(target))throw;}
   }
   throw new IOException("已有 100 份 RL 草稿，请选择其他目录。");
  }finally{
   if(Directory.Exists(stage))Directory.Delete(stage,true);
  }
 }

 internal static int FindOnlineProgramText(string text,string query,int selectionStart,int selectionLength,bool backward){
  if(String.IsNullOrEmpty(text)||String.IsNullOrEmpty(query))return -1;
  if(backward){
   int before=selectionStart-1;
   int previous=before<0?-1:text.LastIndexOf(query,before,StringComparison.OrdinalIgnoreCase);
   return previous>=0?previous:text.LastIndexOf(query,StringComparison.OrdinalIgnoreCase);
  }
  int next=text.IndexOf(query,Math.Min(text.Length,selectionStart+selectionLength),StringComparison.OrdinalIgnoreCase);
  return next>=0?next:text.IndexOf(query,StringComparison.OrdinalIgnoreCase);
 }
}
}
