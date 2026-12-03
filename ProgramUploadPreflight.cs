using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace MechMindExportTool {
static class ProgramUploadPreflight {
    internal sealed class Issue {
        public readonly int Line;
        public readonly string Message;
        internal Issue(int line,string message) { Line=line;Message=message; }
    }

    static readonly Regex Position=new Regex(@"^(C\d{5})\s*=",RegexOptions.IgnoreCase);
    static readonly Regex Motion=new Regex(@"^MOV[JLC]\s+(C\d{5})(?=\s|$)",RegexOptions.IgnoreCase);
    static readonly Regex RapidModule=new Regex(@"^MODULE\s+([A-Z][A-Z0-9_]*)\b",RegexOptions.IgnoreCase);

    internal static Issue Find(string deployment,string task,string module,string source) {
        if (String.IsNullOrWhiteSpace(task)||String.IsNullOrWhiteSpace(module))
            return new Issue(0,"请先读取目标控制柜的任务和程序。");
        var lines=source.Replace("\r\n","\n").Replace('\r','\n').Split('\n')
            .Select(line=>line.Trim()).ToArray();
        if (deployment=="job") return Job(module,lines);
        if (deployment=="compile") {
            int row=Array.FindIndex(lines,line=>RapidModule.IsMatch(line));
            if (row<0) return new Issue(1,"缺少 RAPID MODULE。");
            string name=RapidModule.Match(lines[row]).Groups[1].Value;
            if (!String.Equals(name,module,StringComparison.OrdinalIgnoreCase))
                return new Issue(row+1,"MODULE 名称必须与目标 "+module+" 一致。");
            if (!lines.Skip(row+1).Contains("ENDMODULE",StringComparer.OrdinalIgnoreCase))
                return new Issue(lines.Length,"缺少 ENDMODULE。");
        }
        return null;
    }

    static Issue Job(string module,string[] lines) {
        if (lines[0]!="/JOB") return new Issue(1,"缺少 JBI /JOB 文件头。");
        int nameRow=Array.FindIndex(lines,line=>line.StartsWith("//NAME ",StringComparison.Ordinal));
        if (nameRow<0) return new Issue(1,"缺少 //NAME 作业名称。");
        if (lines[nameRow].Substring(7).Trim()!=Path.GetFileNameWithoutExtension(module))
            return new Issue(nameRow+1,"作业名称必须与目标 "+module+" 一致。");
        int body=Array.IndexOf(lines,"//INST");
        if (body<=nameRow) return new Issue(nameRow+1,"缺少 //INST 指令段。");
        int last=Array.FindLastIndex(lines,line=>line.Length>0);
        if (lines[last]!="END") return new Issue(last+1,"JBI 作业必须以 END 结束。");
        var positions=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string poseType="", positionFormat="";
        for (int i=1;i<body;i++) {
            var line=lines[i];
            if (line.StartsWith("///TOOL ",StringComparison.Ordinal)) {
                int tool;
                if (!Int32.TryParse(line.Substring(8).Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out tool)||
                    tool<0||tool>63) return new Issue(i+1,"工具号应为 0–63。");
            }
            if (line.StartsWith("///POSTYPE ",StringComparison.Ordinal))
                poseType=line.Substring(11).Trim().Split(' ')[0];
            if (line=="///PULSE"||line=="///RECTAN") {
                positionFormat=line;
                if (poseType.Length>0 && ((poseType=="PULSE")!=(line=="///PULSE")))
                    return new Issue(i+1,"点位格式与 ///POSTYPE 不一致。");
            }
            var position=Position.Match(line);
            if (!position.Success) continue;
            if (!positions.Add(position.Groups[1].Value))
                return new Issue(i+1,"定点 "+position.Groups[1].Value+" 重复定义。");
            if (positionFormat=="///PULSE"&&line.Substring(position.Length).Split(',').Any(axis=> {
                int pulse;
                return !Int32.TryParse(axis.Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out pulse);
            })) return new Issue(i+1,"脉冲定点的各轴值须为整数。");
        }
        for (int i=body+1;i<last;i++) {
            var move=Motion.Match(lines[i]);
            if (move.Success&&!positions.Contains(move.Groups[1].Value))
                return new Issue(i+1,"找不到固定点 "+move.Groups[1].Value+" 的定义。");
        }
        return null;
    }
}
}
