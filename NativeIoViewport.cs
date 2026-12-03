using System;using System.Collections;using System.Collections.Generic;using System.Collections.Specialized;using System.Linq;using System.Runtime.CompilerServices;using System.Windows;using System.Windows.Controls;using System.Windows.Controls.Primitives;using System.Windows.Media;using System.Windows.Threading;
namespace MechMindExportTool {
// Pixel scrolling stays with the existing panel/page scroll viewer. Only nearby rows
// have WPF containers; variable row heights preserve complete multi-line signal names.
public sealed class GzcIoViewportPanel : VirtualizingPanel {
 ScrollViewer scroll;ItemsControl owner;double width=-1,estimate=92;int columns=1;double[] heights=new double[0],tops=new double[0];int[] indexes=new int[0];bool scrollQueued;
 public GzcIoViewportPanel(){Loaded+=(s,e)=>Attach();Unloaded+=(s,e)=>{if(scroll!=null)scroll.ScrollChanged-=Scrolled;scroll=null;};}
 void Attach(){var next=ParentScroll(this);if(next==scroll)return;if(scroll!=null)scroll.ScrollChanged-=Scrolled;scroll=next;if(scroll!=null)scroll.ScrollChanged+=Scrolled;InvalidateMeasure();}
 static ScrollViewer ParentScroll(DependencyObject item){for(var p=VisualTreeHelper.GetParent(item);p!=null;p=VisualTreeHelper.GetParent(p)){var found=p as ScrollViewer;if(found!=null)return found;}return null;}
 void Scrolled(object sender,ScrollChangedEventArgs e){if(scrollQueued||!IsVisible)return;scrollQueued=true;Dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(()=>{scrollQueued=false;if(IsLoaded)InvalidateMeasure();}));}
 double Origin(){if(scroll==null||!IsLoaded)return 0;try{return TranslatePoint(new Point(),scroll).Y+scroll.VerticalOffset;}catch{return 0;}}
 void Recalculate(){tops=new double[heights.Length+1];for(int i=0;i<heights.Length;i++)tops[i+1]=tops[i]+heights[i];}
 protected override void OnItemsChanged(object sender,ItemsChangedEventArgs args){base.OnItemsChanged(sender,args);heights=new double[0];RemoveInternalChildRange(0,InternalChildren.Count);indexes=new int[0];InvalidateMeasure();}
 protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e){base.OnPropertyChanged(e);if(e.Property==GzcIoCardSize.WidthProperty||e.Property==GzcIoCardSize.HeightProperty){heights=new double[0];InvalidateMeasure();}}
 protected override Size MeasureOverride(Size available){
  owner=ItemsControl.GetItemsOwner(this);if(owner==null)return new Size();if(scroll==null&&IsLoaded)Attach();
  double card=Math.Max(120,GzcIoCardSize.GetWidth(this))+8;double totalWidth=Double.IsInfinity(available.Width)?Math.Max(card,owner.ActualWidth):Math.Max(card,available.Width);int nextColumns=Math.Max(1,(int)(totalWidth/card));int rows=(owner.Items.Count+nextColumns-1)/nextColumns;
  if(nextColumns!=columns||Math.Abs(width-totalWidth)>.5||heights.Length!=rows){columns=nextColumns;width=totalWidth;estimate=Math.Max(60,GzcIoCardSize.GetHeight(this))+8;heights=Enumerable.Repeat(estimate,rows).ToArray();}
  Recalculate();double viewport=scroll!=null&&scroll.ViewportHeight>0?scroll.ViewportHeight:Double.IsInfinity(available.Height)?500:available.Height;double offset=scroll==null?0:scroll.VerticalOffset-Origin();int firstRow=0,lastRow=rows-1;
  if(rows>0){while(firstRow<rows-1&&tops[firstRow+1]<offset)firstRow++;firstRow=Math.Max(0,firstRow-1);lastRow=firstRow;while(lastRow<rows-1&&tops[lastRow]<offset+viewport)lastRow++;lastRow=Math.Min(rows-1,lastRow+1);}
  int first=firstRow*columns,last=Math.Min(owner.Items.Count-1,(lastRow+1)*columns-1);var children=InternalChildren;var generator=ItemContainerGenerator;if(generator==null)return new Size(totalWidth,0);var kept=new List<int>();
  for(int i=InternalChildren.Count-1;i>=0;i--){int index=((ItemContainerGenerator)generator).IndexFromContainer(InternalChildren[i]);if((index<first||index>last)&&!InternalChildren[i].IsKeyboardFocusWithin&&!InternalChildren[i].IsMouseCaptureWithin){generator.Remove(new GeneratorPosition(i,0),1);RemoveInternalChildRange(i,1);}}
  for(int index=first;index<=last;index++){
   GeneratorPosition position=generator.GeneratorPositionFromIndex(index);int childIndex=position.Offset==0?position.Index:position.Index+1;using(generator.StartAt(position,GeneratorDirection.Forward,true)){
    bool fresh;var child=(UIElement)generator.GenerateNext(out fresh);if(fresh){if(childIndex>=InternalChildren.Count)AddInternalChild(child);else InsertInternalChild(childIndex,child);generator.PrepareItemContainer(child);}child.Measure(new Size(card,Double.PositiveInfinity));
   }
  }
  var measured=new Dictionary<int,double>();foreach(UIElement child in InternalChildren){int index=((ItemContainerGenerator)generator).IndexFromContainer(child);kept.Add(index);if(index<0)continue;int row=index/columns;double h;measured.TryGetValue(row,out h);measured[row]=Math.Max(h,child.DesiredSize.Height);}
  foreach(var row in measured)if(row.Key<heights.Length)heights[row.Key]=Math.Max(estimate,row.Value);Recalculate();indexes=kept.ToArray();return new Size(Math.Max(0,Double.IsInfinity(available.Width)?totalWidth:available.Width),tops[tops.Length-1]);
 }
 protected override Size ArrangeOverride(Size finalSize){double card=Math.Max(120,GzcIoCardSize.GetWidth(this))+8;for(int i=0;i<InternalChildren.Count;i++){int index=i<indexes.Length?indexes[i]:-1;if(index<0||index/columns>=heights.Length)continue;int row=index/columns;InternalChildren[i].Arrange(new Rect(index%columns*card,tops[row],card,heights[row]));}return finalSize;}
 protected override void BringIndexIntoView(int index){if(owner==null||index<0||index>=owner.Items.Count||scroll==null)return;int row=index/columns;if(row<tops.Length){scroll.ScrollToVerticalOffset(Origin()+tops[row]);InvalidateMeasure();}}
}
public static class GzcIoValidity {
 sealed class Ports{public object DiSource,DoSource;public HashSet<int> Di,Do;}
 static readonly ConditionalWeakTable<Dictionary<string,object>,Ports> cache=new ConditionalWeakTable<Dictionary<string,object>,Ports>();
 static HashSet<int> Read(object raw){var rows=raw as IEnumerable;if(rows==null)return null;var ports=new HashSet<int>();foreach(var item in rows)ports.Add(Convert.ToInt32(item));return ports;}
 public static bool Valid(Dictionary<string,object> snapshot,bool output,int port){if(snapshot==null)return false;var ports=cache.GetValue(snapshot,s=>new Ports());object raw=Json.Value(snapshot,output?"valid_do_ports":"valid_di_ports");if(output){if(!Object.ReferenceEquals(raw,ports.DoSource)){ports.Do=Read(raw);ports.DoSource=raw;}return ports.Do==null||ports.Do.Contains(port);}if(!Object.ReferenceEquals(raw,ports.DiSource)){ports.Di=Read(raw);ports.DiSource=raw;}return ports.Di==null||ports.Di.Contains(port);}
}
public partial class Tool {
 IoChannel[] ioRefreshChannels;void InitIoViewport(){foreach(string name in new[]{"DoCards","DiCards","HomeDoCards","HomeDiCards"}){var items=I<ItemsControl>(name);items.ItemsPanel=new ItemsPanelTemplate(new FrameworkElementFactory(typeof(GzcIoViewportPanel)));}foreach(var source in new[]{doChannels,diChannels,homeDo,homeDi})source.CollectionChanged+=(s,e)=>ioRefreshChannels=null;}
 IoChannel[] IoRefreshChannels(){return ioRefreshChannels??(ioRefreshChannels=doChannels.Concat(diChannels).Concat(homeDo).Concat(homeDi).Distinct().ToArray());}
}}
