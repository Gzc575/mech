using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;

namespace MechMindExportTool {
public partial class Tool {
 // Only one outstanding step. Closing the pipe also drops late replies on reset.
 sealed class BoardSession {
  readonly Tool tool;
  Process process;
  string journalId="";
  public string JournalId {get{return journalId;}}
  Action<Dictionary<string,object>> pending;
  public bool Started {get{return process!=null;}}
  public BoardSession(Tool owner){tool=owner;}
  public void Stop(){
   var p=process;process=null;pending=null;
   if(p==null)return;
   tool.runJournal.Add("Viz","流程会话结束","停止本机流程读取",journalId);
   try{p.StandardInput.Close();}catch{}
   try{if(!p.HasExited)p.Kill();}catch{}
  }
  public void Step(object request,Action<Dictionary<string,object>> reply){
   if(pending!=null)throw new Exception("正在等待 Vision。");
   if(process==null){
    journalId=Guid.NewGuid().ToString("N");
    Process owner=null;
    owner=tool.StartWorker("rl_session.py","",row=>{
     if(process!=owner||pending==null)return;
     if(Json.Str(row,"type")=="journal"){
      tool.runJournal.Add(Json.Str(row,"source"),Json.Str(row,"kind"),Json.Str(row,"detail"),
       journalId+" · "+Json.Str(row,"reference"));
      return;
     }
     var handler=pending;pending=null;handler(row);
    },code=>{
     if(process!=owner)return;
     var handler=pending;pending=null;process=null;
     if(handler!=null)handler(new Dictionary<string,object>{{"type","error"},{"message","Vision 会话已断开，请重新运行。"}});
    },s=>{},tool.Python());
    process=owner;
   }
   pending=reply;
   byte[] data=Encoding.UTF8.GetBytes(Json.Write(request)+"\n");
   var stream=process.StandardInput.BaseStream;
   stream.Write(data,0,data.Length);stream.Flush();
  }
 }
}
}
