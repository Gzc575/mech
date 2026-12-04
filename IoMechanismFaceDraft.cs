using System;
using System.Collections.Generic;

namespace MechMindExportTool {
internal sealed class IoMechanismFaceDraft {
    readonly Stack<Tuple<int,string>> history=new Stack<Tuple<int,string>>();
    internal int Face{get;private set;}
    internal string LinkId{get;private set;}
    internal bool CanUndo{get{return history.Count>0;}}

    internal IoMechanismFaceDraft(){Reset(-1,"");}

    internal void Reset(int face,string linkId){
        history.Clear();
        Face=face;
        LinkId=linkId??"";
    }

    void Change(int face,string linkId){
        if(Face==face&&LinkId==linkId)return;
        history.Push(Tuple.Create(Face,LinkId));
        Face=face;
        LinkId=linkId;
    }

    internal void Select(int face){
        if(face<0)throw new ArgumentException("请选择有效的活动面。");
        Change(face,LinkId);
    }

    internal void Bind(int face,string linkId){
        if(Face<0||Face!=face)throw new InvalidOperationException("请先选活动面，再将模块拖到高亮面。");
        if(String.IsNullOrWhiteSpace(linkId))throw new ArgumentException("请选择联动模块。");
        Change(face,linkId);
    }

    internal void Detach(){Change(Face,"");}

    internal bool Undo(){
        if(!CanUndo)return false;
        var previous=history.Pop();
        Face=previous.Item1;
        LinkId=previous.Item2;
        return true;
    }
}
}
