using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace MechMindExportTool {
public partial class Tool {
    const string GlassControlPage="液态玻璃控件.html";
    static readonly Uri GlassControlUri=new Uri("https://gzc-glass.local/"+Uri.EscapeDataString(GlassControlPage));
    Task<CoreWebView2Environment> glassControlEnvironment;

    sealed class OriginalGlassField {
        public FrameworkElement Control;
        public string Kind,Label;
        public bool Compact;
        public Func<object> Value;
        public Func<object[]> Options;
        public Action<object> Change;
    }

    FrameworkElement MountOriginalGlass(FrameworkElement fallback,bool horizontal,params OriginalGlassField[] fields) {
        string folder=Path.Combine(home,"界面");
        if(!File.Exists(Path.Combine(folder,GlassControlPage)))return fallback;

        var host=new Grid { HorizontalAlignment=fallback.HorizontalAlignment, VerticalAlignment=fallback.VerticalAlignment };
        host.Children.Add(fallback);
        WebView2CompositionControl view=null;
        bool loading=false, ready=false;
        int epoch=0,revision=0;
        string previous="";
        bool darkAppearance=GzcTheme.Dark;

        Action publish=()=>{
            if(!ready||view==null||view.CoreWebView2==null)return;
            var controls=fields.Select((field,index)=>new{
                index,type=field.Kind,label=field.Label,
                compact=field.Compact,disabled=!host.IsEnabled||!field.Control.IsEnabled,
                value=field.Value==null?null:field.Value(),options=field.Options==null?null:field.Options()
            }).ToArray();
            bool dark=GzcTheme.Dark;
            darkAppearance=dark;
            string state=Json.Write(new{dark,controls});
            if(state==previous)return;
            previous=state;
            view.CoreWebView2.PostWebMessageAsJson(Json.Write(new{kind="panel",revision=++revision,dark,horizontal,controls}));
        };
        Action unmount=()=>{
            epoch++;loading=ready=false;previous="";
            fallback.Visibility=Visibility.Visible;
            if(view==null)return;
            var old=view;
            view=null;
            host.Children.Remove(old);
            host.Dispatcher.BeginInvoke(new Action(old.Dispose));
        };
        Action start=async ()=>{
            if(loading||view!=null||!host.IsLoaded||!host.IsVisible)return;
            loading=true;
            int generation=++epoch;
            try{
                if(glassControlEnvironment==null)
                    glassControlEnvironment=CoreWebView2Environment.CreateAsync(null,Path.Combine(cacheFolder,"webview_glass"));
                var environment=await glassControlEnvironment;
                if(generation!=epoch)return;
                var browser=new WebView2CompositionControl{Height=Math.Max(44,fallback.ActualHeight),
                    DefaultBackgroundColor=System.Drawing.Color.Transparent,Visibility=Visibility.Hidden};
                view=browser;
                host.Children.Add(browser);
                await browser.EnsureCoreWebView2Async(environment);
                if(generation!=epoch)return;

                var core=browser.CoreWebView2;
                core.Settings.AreDevToolsEnabled=false;
                core.Settings.AreDefaultContextMenusEnabled=false;
                core.Settings.AreHostObjectsAllowed=false;
                core.Settings.IsZoomControlEnabled=false;
                core.NavigationStarting+=(s,e)=>{if(!GlassControlUri.Equals(new Uri(e.Uri)))e.Cancel=true;};
                core.NewWindowRequested+=(s,e)=>e.Handled=true;
                core.SetVirtualHostNameToFolderMapping(GlassControlUri.Host,folder,CoreWebView2HostResourceAccessKind.Deny);
                core.NavigationCompleted+=(s,e)=>{if(generation==epoch&&!e.IsSuccess)unmount();};
                core.WebMessageReceived+=(s,e)=>{
                    if(generation!=epoch||!GlassControlUri.Equals(new Uri(e.Source)))return;
                    var message=Json.Read(e.WebMessageAsJson);
                    string kind=Json.Str(message,"kind");
                    if(kind=="ready"&&!ready){ready=true;publish();return;}
                    if(kind=="height"&&ready){
                        double height=Json.Num(message,"height");
                        if(height<30||height>700)return;
                        browser.Height=height;
                        browser.Visibility=Visibility.Visible;
                        fallback.Visibility=Visibility.Collapsed;
                        return;
                    }
                    if(kind!="change"||!ready||!host.IsEnabled||Json.Num(message,"revision",-1)!=revision)return;
                    int index=(int)Json.Num(message,"index",-1);
                    if(index<0||index>=fields.Length||!fields[index].Control.IsEnabled)return;
                    host.Dispatcher.BeginInvoke(new Action(()=>{
                        if(generation!=epoch)return;
                        var field=fields[index];
                        string error="";
                        try{
                            if(!host.IsEnabled||!field.Control.IsEnabled)throw new InvalidOperationException("当前操作不可用。");
                            field.Change(Json.Value(message,"value"));
                        }
                        catch(Exception ex){error=ex.GetBaseException().Message;Message(error);}
                        if(generation!=epoch)return;
                        previous="";
                        publish();
                        if(field.Kind=="slide")core.PostWebMessageAsJson(Json.Write(new{kind="slideResult",error}));
                    }));
                };
                browser.Source=GlassControlUri;
            }catch{
                if(generation==epoch)unmount();
                if(glassControlEnvironment!=null&&glassControlEnvironment.IsFaulted)glassControlEnvironment=null;
            }finally{if(generation==epoch)loading=false;}
        };
        host.Loaded+=(s,e)=>start();
        host.IsVisibleChanged+=(s,e)=>{if(host.IsVisible)start();};
        host.Unloaded+=(s,e)=>unmount();
        host.IsEnabledChanged+=(s,e)=>publish();
        host.LayoutUpdated+=(s,e)=>{if(ready&&darkAppearance!=GzcTheme.Dark)publish();};
        foreach(var field in fields){
            field.Control.IsEnabledChanged+=(s,e)=>publish();
            var selector=field.Control as ComboBox;
            if(selector!=null){
                selector.SelectionChanged+=(s,e)=>publish();
                ((INotifyCollectionChanged)selector.Items).CollectionChanged+=(s,e)=>publish();
            }
            var check=field.Control as CheckBox;
            if(check!=null){
                check.Checked+=(s,e)=>publish();
                check.Unchecked+=(s,e)=>publish();
            }
        }
        return host;
    }

    FrameworkElement GlassButtonHost(Button button) {
        var host=MountOriginalGlass(button,false,new OriginalGlassField{
            Kind="button",Control=button,Label=Convert.ToString(button.Content),
            Change=value=>{if(value is bool&&(bool)value)button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
        });
        if(host!=button){host.MinWidth=140;host.Margin=new Thickness(0,0,8,0);}
        return host;
    }

    OriginalGlassField GlassCheckboxField(CheckBox check) {
        return new OriginalGlassField{Control=check,Kind="checkbox",Label=Convert.ToString(check.Content),
            Value=()=>check.IsChecked==true,
            Change=value=>{
                if(!(value is bool)||(check.IsChecked==true)==(bool)value)return;
                check.IsChecked=(bool)value;
                check.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }};
    }

    FrameworkElement GlassSelectHost(ComboBox select,string label,bool compact=false) {
        var host=MountOriginalGlass(select,false,GlassSelectField(select,label,compact));
        if(host!=select){
            host.Width=Double.IsNaN(select.Width)?Math.Max(185,select.MinWidth):Math.Max(172,select.Width+16);
            host.Margin=select.Margin;
        }
        return host;
    }

    OriginalGlassField GlassSelectField(ComboBox select,string label,bool compact=false) {
        AutomationProperties.SetName(select,label);
        return new OriginalGlassField{Kind="select",Control=select,Label=label,Compact=compact,
            Value=()=>select.SelectedIndex<0?null:select.SelectedIndex.ToString(CultureInfo.InvariantCulture),
            Options=()=>select.Items.Cast<object>().Select((item,index)=>(object)new{
                value=index.ToString(CultureInfo.InvariantCulture),label=GlassOptionText(select,item),
                disabled=item is ComboBoxItem&&!((ComboBoxItem)item).IsEnabled
            }).ToArray(),
            Change=value=>{
                int index;
                if(value is string&&Int32.TryParse((string)value,NumberStyles.None,CultureInfo.InvariantCulture,out index)&&
                    index>=0&&index<select.Items.Count&&(!(select.Items[index] is ComboBoxItem)||((ComboBoxItem)select.Items[index]).IsEnabled))
                    select.SelectedIndex=index;
            }};
    }

    static string GlassOptionText(ComboBox select,object item) {
        var entry=item as ComboBoxItem;
        if(entry!=null)return Convert.ToString(entry.Content);
        string display=select.DisplayMemberPath;
        if(String.IsNullOrEmpty(display)||item==null)return Convert.ToString(item);
        var row=item as Dictionary<string,object>;
        if(row!=null&&display.StartsWith("[")&&display.EndsWith("]"))return Json.Str(row,display.Trim('[',']'));
        var property=item.GetType().GetProperty(display);
        return property==null?Convert.ToString(item):Convert.ToString(property.GetValue(item,null));
    }
}
}
