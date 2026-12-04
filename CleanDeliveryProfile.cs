using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace MechMindExportTool {
internal static class CleanDeliveryProfile {
    internal static string Resolve(string installation, string localData) {
        string marker=Path.Combine(installation,"clean-delivery.id");
        if(!File.Exists(marker))return null;
        Guid delivery;
        if(!Guid.TryParseExact(File.ReadAllText(marker).Trim(),"N",out delivery))
            throw new InvalidDataException("空白交付包标识无效，请重新解压交付包。");
        string location=Path.GetFullPath(installation).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)
            .ToUpperInvariant();
        using(var sha=SHA256.Create()){
            string identity=delivery.ToString("N")+"\n"+location;
            string key=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(identity))).Replace("-","");
            return Path.Combine(localData,"MECH-GZC","Deliveries",key);
        }
    }
}
}
