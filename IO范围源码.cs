using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Numerics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace MechMindExportTool {
public class SignalRange {
    public bool All{get;private set;}public int Start{get;private set;}public int End{get;private set;}
    public static SignalRange Everything(){return new SignalRange{All=true,Start=1,End=90};}
    public static SignalRange Parse(string start,string end){
        int a,b;
        if(!int.TryParse(start.Trim(),out a)||!int.TryParse(end.Trim(),out b)||a<0||b<0)
            throw new Exception("起点、终点须为非负整数，例如 1～90。");
        if(a>b)throw new Exception("起点不能大于终点。");
        if((long)b-a+1>10000)throw new Exception("编号不限于 32；为保持界面响应，请每次显示不超过 10000 个点。");
        return new SignalRange{All=false,Start=a,End=b};
    }
    public bool Contains(int port){return port>=0&&(All||port>=Start&&port<=End);}
}

public class IoNumbering {
    public List<Dictionary<string,object>> Segments;
    public bool Workstation;
    public string Source(int port){if(Segments==null)return "plc";var hits=Segments.Where(s=>port>=Json.Num(s,"virtual")&&(long)port<(long)Json.Num(s,"virtual")+(long)Json.Num(s,"count")).ToList();return hits.Count==1?Json.Str(hits[0],"source"):"";}
    public int Resolve(int port,int length){
        if(Segments==null)return port>=0&&port<length?port:-1;
        var hits=Segments.Where(s=>port>=Json.Num(s,"virtual")&&(long)port<(long)Json.Num(s,"virtual")+(long)Json.Num(s,"count")).ToList();
        if(hits.Count!=1)return -1;
        if(Workstation)return port>=0&&port<length?port:-1;
        if(Json.Str(hits[0],"source")!="plc")return -1;
        long raw=(long)Json.Num(hits[0],"from")+port-(long)Json.Num(hits[0],"virtual");
        return raw>=0&&raw<length?(int)raw:-1;
    }
    public string Address(string kind,int port,int length){
        if(Segments==null)return kind+port+" → PLC "+kind+port+(Resolve(port,length)<0?" · 等待读回":"");
        var hits=Segments.Where(s=>port>=Json.Num(s,"virtual")&&(long)port<(long)Json.Num(s,"virtual")+(long)Json.Num(s,"count")).ToList();
        if(hits.Count!=1)return hits.Count==0?"连接文件未提供此编号":"连接文件映射冲突";
        var hit=hits[0];string source=Json.Str(hit,"source");
        return kind+port+" → "+(source=="robot"?"机器人":"PLC")+" "+kind+((long)Json.Num(hit,"from")+port-(long)Json.Num(hit,"virtual"))+(!Workstation&&source=="robot"?" · 机器人通道未连接":Resolve(port,length)<0?" · 等待读回":"");
    }
    public List<int> Ports(SignalRange range,int length){
        if(!range.All)return Enumerable.Range(range.Start,range.End-range.Start+1).ToList();
        if(Segments==null)return Enumerable.Range(0,length).ToList();
        var ports=new SortedSet<int>();
        foreach(var s in Segments){
            long start=(long)Json.Num(s,"virtual"),count=(long)Json.Num(s,"count");
            for(long p=start;p<start+count&&p<=int.MaxValue;p++)if(p>=0)ports.Add((int)p);
        }
        return ports.ToList();
    }
}

public partial class Tool {
    IoNumbering doNumbering=new IoNumbering(),diNumbering=new IoNumbering();
    int doLength,diLength;BigInteger lastDi,lastDo;string numberingPath="";
    string panelPortSpace="plc";
    SignalRange builtDoRange,builtDiRange;int builtDoLength=-1,builtDiLength=-1,mappingGeneration,builtMappingGeneration=-1;
    void ReadSignalMapping(Dictionary<string,object> ev){
        var segments=Json.Value(ev,"segments") as Dictionary<string,object>;bool resetView=doNumbering.Segments==null||numberingPath!=Json.Str(ev,"path")||Json.Write(doNumbering.Segments)!=Json.Write(segments==null?null:Json.Value(segments,"do"));
        mappingGeneration++;
        panelPortSpace=Json.Str(ev,"port_space","plc");doNumbering.Workstation=diNumbering.Workstation=panelPortSpace=="workstation";
        doNumbering.Segments=segments==null?null:Json.Rows(Json.Value(segments,"do"));
        diNumbering.Segments=segments==null?null:Json.Rows(Json.Value(segments,"di"));numberingPath=Json.Str(ev,"path");
        I<TextBlock>("NumberingHint").Text=(panelPortSpace=="workstation"?"工作站统一 IO · 自动区分机器人和 PLC":numberingPath.Length>0?"仅 PLC 直连 · 连接文件编号（"+Path.GetFileName(numberingPath)+"）":"仅 PLC 直连 · 实际位号")+" · 动作流程仍使用 PLC 实际位。";
        I<TextBlock>("NumberingHint").ToolTip=numberingPath;
        haveIoBounds=false;ioHealthy=false;SetManualLease(false,0);doLength=diLength=0;signalHistory.Clear();if(resetView){doRange=SignalRange.Everything();diRange=SignalRange.Everything();doSourceFilter=diSourceFilter="";ClearIoSignalFilters();}
        RebuildSignalChannels();UpdateSignalRangeStatus();
        OnPanelContextChanged();
        RefreshIoSourceButtons();StationApplyNames();RebuildIoOverview();
        UpdateMappingSummary();
    }
    void RebuildSignalChannels(){
        if(builtDoRange==doRange&&builtDiRange==diRange&&builtDoLength==doLength&&builtDiLength==diLength&&builtMappingGeneration==mappingGeneration)return;
        bool contextChanged=builtMappingGeneration!=mappingGeneration;
        foreach(bool output in new[]{true,false}){
            var channels=output?doChannels:diChannels;var range=output?doRange:diRange;var numbering=output?doNumbering:diNumbering;int length=output?doLength:diLength;
            var ports=numbering.Ports(range,length);var old=contextChanged?new Dictionary<int,IoChannel>():channels.ToDictionary(c=>c.Port);
            var next=ports.Select(p=>old.ContainsKey(p)&&old[p].PlcPort==numbering.Resolve(p,length)&&old[p].Address==numbering.Address(output?"DO":"DI",p,length)?old[p]:CreateNamedChannel(output?"DO":"DI",p,numbering.Resolve(p,length),numbering.Address(output?"DO":"DI",p,length))).ToList();
            if(channels.SequenceEqual(next))continue;
            if(selectedChannel!=null&&channels.Contains(selectedChannel)&&!next.Contains(selectedChannel)){
                selectedChannel.Select(false);selectedChannel=null;I<TextBlock>("SignalTitle").Text="尚未选择信号";I<TextBlock>("SignalValue").Text="—";I<TextBlock>("SignalTag").Text="点击信号查看映射和实际读回";I<TextBlock>("SignalTime").Text="";
            }
            channels.Clear();foreach(var ch in next){if(ioHealthy&&ch.PlcPort>=0)ch.Sample((int)(((output?lastDo:lastDi)>>ch.PlcPort)&BigInteger.One));channels.Add(ch);}
        }
        builtDoRange=doRange;builtDiRange=diRange;builtDoLength=doLength;builtDiLength=diLength;builtMappingGeneration=mappingGeneration;
        ManualAvailability();
    }
    SignalRange doRange=SignalRange.Everything(),diRange=SignalRange.Everything();
    ICollectionView doRangeView,diRangeView;bool haveIoBounds;
    string doRangeError="",diRangeError="";
    void InitSignalRanges(){
        InitIoSourceButtons();
        doRangeView=CollectionViewSource.GetDefaultView(doChannels);diRangeView=CollectionViewSource.GetDefaultView(diChannels);
        doRangeView.Filter=o=>doRange.Contains(((IoChannel)o).Port)&&IoSourceMatches((IoChannel)o)&&SignalMatches((IoChannel)o);diRangeView.Filter=o=>diRange.Contains(((IoChannel)o).Port)&&IoSourceMatches((IoChannel)o)&&SignalMatches((IoChannel)o);
        I<ItemsControl>("DoCards").ItemsSource=doRangeView;I<ItemsControl>("DiCards").ItemsSource=diRangeView;
        Click(io,"DoRangeApply",()=>ApplySignalRange(true,false));Click(io,"DiRangeApply",()=>ApplySignalRange(false,false));
        Click(io,"DoRangeAll",()=>ApplySignalRange(true,true));Click(io,"DiRangeAll",()=>ApplySignalRange(false,true));
        try {
            var saved=Json.Read(File.ReadAllText(Path.Combine(settingsFolder,"io_view.json")));
            foreach(bool output in new[]{true,false}){
                var prefix=output?"Do":"Di";var key=output?"do":"di";
                var a=Json.Str(saved,key+"Start","1");var b=Json.Str(saved,key+"End","90");
                var parsed=Json.Bool(saved,key+"All",true)?SignalRange.Everything():SignalRange.Parse(a,b);
                I<TextBox>(prefix+"RangeStart").Text=a;I<TextBox>(prefix+"RangeEnd").Text=b;
                string source=Json.Str(saved,key+"Source");if(source!="robot"&&source!="plc")source="";if(output){doRange=parsed;doSourceFilter=source;}else{diRange=parsed;diSourceFilter=source;}
            }
        }catch{}
        RebuildSignalChannels();UpdateSignalRangeStatus();
    }
    void ApplySignalRange(bool output,bool all){
        string prefix=output?"Do":"Di";
        SignalRange chosen;
        try{chosen=all?SignalRange.Everything():SignalRange.Parse(I<TextBox>(prefix+"RangeStart").Text,I<TextBox>(prefix+"RangeEnd").Text);}
        catch(Exception ex){if(output)doRangeError=ex.Message;else diRangeError=ex.Message;UpdateSignalRangeStatus();return;}
        if(output){doRangeError="";doSourceFilter="";}else{diRangeError="";diSourceFilter="";}
        if(all){try{SignalRange.Parse(I<TextBox>(prefix+"RangeStart").Text,I<TextBox>(prefix+"RangeEnd").Text);}catch{I<TextBox>(prefix+"RangeStart").Text="1";I<TextBox>(prefix+"RangeEnd").Text="90";}}
        if(output)doRange=chosen;else diRange=chosen;
        if(all)ClearIoSignalFilters();
        RebuildSignalChannels();
        (output?doRangeView:diRangeView).Refresh();
        if(selectedChannel!=null&&selectedChannel.Kind==(output?"DO":"DI")&&!chosen.Contains(selectedChannel.Port)){
            selectedChannel.Select(false);selectedChannel=null;
            I<TextBlock>("SignalTitle").Text="尚未选择信号";I<TextBlock>("SignalTitle").Foreground=GzcTheme.Map("Foreground",Brushes.SlateGray);
            I<TextBlock>("SignalValue").Text="—";I<TextBlock>("SignalTag").Text="点击范围内的 DO 或 DI 查看";
            I<TextBlock>("SignalTime").Text="";I<TextBlock>("SignalHint").Text="显示范围已更新，信号实际位号保持原值。";
        }
        UpdateSignalRangeStatus();
        SaveIoSignalView();
    }

    void UpdateSignalRangeStatus(){
        if(doRangeView==null)return;
        foreach(bool output in new[]{true,false}){
            var channels=output?doChannels:diChannels;var range=output?doRange:diRange;string prefix=output?"Do":"Di",kind=output?"DO":"DI";
            var visible=channels.Where(ch=>range.Contains(ch.Port)&&IoSourceMatches(ch)&&SignalMatches(ch)).ToList();int shown=visible.Count,available=visible.Count(ch=>ch.Value.HasValue);
            I<TextBlock>(prefix+"Count").Text=shown+" 点 · 可读 "+available;
            string caption=range.All?"当前：全部点位":"当前："+range.Start+"～"+range.End+"（含两端）";
            bool beyond=haveIoBounds&&available<shown;
            caption+=" · "+(panelPortSpace=="workstation"?"工作站编号":numberingPath.Length>0?"连接文件编号":"PLC 实际位号");
            if(!haveIoBounds)caption+=" · 等待读回";
            else caption+=" · "+(panelPortSpace=="workstation"?"机器人＋PLC":"PLC "+(output?doLength:diLength)+" 位")+"；无读回的点显示 —";
            caption+=IoSourceStatus(output);
            string error=output?doRangeError:diRangeError;
            I<TextBlock>(prefix+"RangeHint").Text=(error.Length>0?error+"\n":"")+caption;I<TextBlock>(prefix+"RangeHint").Foreground=GzcTheme.Map("Foreground",error.Length>0?Brushes.Firebrick:beyond?Brushes.DarkGoldenrod:Brushes.SlateGray);
            I<TextBlock>(prefix+"Empty").Text="连接文件中的机器人和 PLC 点位都会列出；未连接的显示 —";
            I<UIElement>(prefix+"Empty").Visibility=shown==0?Visibility.Visible:Visibility.Collapsed;
        }
    }
}
}
