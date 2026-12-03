using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace MechMindExportTool {
public static class DeploymentFiles {
    static readonly Lazy<string> root=new Lazy<string>(Resolve,true);
    public static string Root{get{return root.Value;}}
    static string Digest(Stream stream){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();}
    static string SafePath(string folder,string relative){
        if(string.IsNullOrEmpty(relative)||relative.Contains('\\')||relative.Contains(':')||relative.StartsWith("/")||relative.Split('/').Any(p=>p.Length==0||p=="."||p==".."))throw new InvalidDataException("集成资源包含无效路径。");
        string full=Path.GetFullPath(Path.Combine(folder,relative.Replace('/',Path.DirectorySeparatorChar)));
        if(!full.StartsWith(Path.GetFullPath(folder)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("集成资源超出运行目录。");
        return full;
    }
    static void RejectLinks(string folder,string file){
        for(string p=file;p!=null && p.Length>=folder.Length;p=Path.GetDirectoryName(p)){
            if((File.Exists(p)||Directory.Exists(p))&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("运行目录中存在重解析链接，请检查目录完整性。");
            if(string.Equals(p,folder,StringComparison.OrdinalIgnoreCase))break;
        }
    }
    static void Validate(string folder,Dictionary<string,object> manifest){
        foreach(var item in manifest){
            string path=SafePath(folder,item.Key);RejectLinks(folder,path);
            if(!File.Exists(path))throw new IOException("运行依赖缺失："+item.Key+"。请检查是否被删除或隔离；集成版不会自动反复恢复缺失文件。");
            using(var stream=File.OpenRead(path))if(Digest(stream)!=(string)item.Value)throw new IOException("运行依赖校验失败："+item.Key+"。已停止启动，请核对文件与防护记录。");
        }
    }
    static string Resolve(){
#if SINGLE_FILE
        using(var data=Assembly.GetExecutingAssembly().GetManifestResourceStream("MechMindTool.Content.zip")){
            if(data==null)throw new InvalidDataException("集成资源缺失。");
            string id=Digest(data).Substring(0,24);data.Position=0;
            string parent=Path.Combine(GzcStorage.Root,"AppFiles");
            Directory.CreateDirectory(parent);RejectLinks(parent,parent);
            string target=Path.Combine(parent,id);
            using(var mutex=new Mutex(false,"Local\\MechMindExportDeploy_"+id)){
                bool held=false;
                try{
                    try{held=mutex.WaitOne(TimeSpan.FromSeconds(30));}catch(AbandonedMutexException){held=true;}
                    if(!held)throw new IOException("另一个工具实例正在准备运行文件，请稍后再试。");
                    using(var zip=new ZipArchive(data,ZipArchiveMode.Read,true)){
                        var index=zip.GetEntry("内容校验.json");if(index==null)throw new InvalidDataException("资源校验清单缺失。");
                        Dictionary<string,object> manifest;using(var reader=new StreamReader(index.Open(),Encoding.UTF8))manifest=Json.Read(reader.ReadToEnd());
                        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach(var entry in zip.Entries){SafePath(target,entry.FullName);if(!names.Add(entry.FullName))throw new InvalidDataException("集成资源有重复路径。");if(entry.FullName!="内容校验.json"&&!manifest.ContainsKey(entry.FullName))throw new InvalidDataException("集成资源和清单不匹配。");}
                        if(Directory.Exists(target)){
                            if(!File.Exists(Path.Combine(target,".ready")))throw new IOException("上次运行文件准备未完成。请检查磁盘或隔离记录；不会自动重复释放。");
                            Validate(target,manifest);return target+Path.DirectorySeparatorChar;
                        }
                        // The final, versioned directory is deliberately retained on failure for inspection.
                        // Missing/quarantined files are never silently re-created on subsequent launches.
                        Directory.CreateDirectory(target);
                        foreach(var entry in zip.Entries){
                            string path=SafePath(target,entry.FullName);string directory=Path.GetDirectoryName(path);Directory.CreateDirectory(directory);RejectLinks(target,path);
                            using(var input=entry.Open())using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))input.CopyTo(output);
                        }
                        Validate(target,manifest);File.WriteAllText(Path.Combine(target,".ready"),id,new UTF8Encoding(false));
                        return target+Path.DirectorySeparatorChar;
                    }
                }finally{if(held)mutex.ReleaseMutex();}
            }
        }
#else
        return AppDomain.CurrentDomain.BaseDirectory;
#endif
    }
}
}
