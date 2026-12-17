using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace MechMindExportTool {
public partial class Tool {
 string RlModuleFile(string path){
  if(!path.EndsWith(".zip",StringComparison.OrdinalIgnoreCase))return path;
  using(var zip=ZipFile.OpenRead(path)){
   var choices=zip.Entries.Where(e=>e.Name.EndsWith(".mod",StringComparison.OrdinalIgnoreCase))
     .OrderBy(e=>e.FullName,StringComparer.OrdinalIgnoreCase).ToList();
   if(choices.Count==0)throw new InvalidDataException("压缩包中没有 RL 模块。请选择 RobotAssist 导出的 ZIP。");
   var picked=choices[0];
   if(choices.Count>1){
    var body=new StackPanel();
    var query=SLField(body,"搜索任务或模块","");
    var modules=new ListBox{Height=310,DisplayMemberPath="FullName",ItemsSource=choices};
    body.Children.Add(modules);
    query.TextChanged+=(s,e)=>modules.ItemsSource=choices.Where(item=>item.FullName.IndexOf(query.Text,StringComparison.OrdinalIgnoreCase)>=0).ToList();
    var dialog=SceneDialog("打开工程模块",body);
    var ok=SLButton("打开选中模块",()=>{if(modules.SelectedItem!=null)dialog.DialogResult=true;},true);
    body.Children.Add(ok);
    dialog.Height=535;
    if(dialog.ShowDialog()!=true)return null;
    picked=(ZipArchiveEntry)modules.SelectedItem;
   }
   string name=picked.Name;
   if(name.Length>160||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||picked.Length>1048576)
    throw new InvalidDataException("模块名称无效或文件超过 1 MiB。");
   var raw=new byte[(int)picked.Length];
   using(var input=picked.Open()){
    int index=0;
    while(index<raw.Length){
     int count=input.Read(raw,index,raw.Length-index);
     if(count==0)throw new InvalidDataException("压缩包中的模块不完整。");
     index+=count;
    }
    if(input.ReadByte()!=-1)throw new InvalidDataException("模块长度不一致。");
   }
   new UTF8Encoding(false,true).GetString(raw);
   var folder=Path.Combine(cacheFolder,"rl_modules",Guid.NewGuid().ToString("N"));
   Directory.CreateDirectory(folder);
   string file=Path.Combine(folder,name);
   File.WriteAllBytes(file,raw);
   return file;
  }
 }
}
}
