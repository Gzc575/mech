using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
namespace MechMindExportTool {
internal sealed class GzcDebugFloatingPanel : Window
{
    private const int HitTestMessage = 0x0084;
    private const int CaptionDoubleClickMessage = 0x00A3;
    private const int CaptionHit = 2;
    private readonly Grid titleArea = new Grid();
    private readonly TextBlock titleLabel = new TextBlock();
    private readonly TextBox titleEditor = new TextBox { MaxLength = 32, Visibility = Visibility.Collapsed };
    private bool editingTitle;
    private readonly ContentControl bodyHost=new ContentControl();
    public readonly Button Pin;
    public event Action<string> Renamed;
    public double Radius { get; private set; }
    private IntPtr Handle { get { return new WindowInteropHelper(this).Handle; } }

    public GzcDebugFloatingPanel(string title, double width, double height, double radius, FrameworkElement body)
    {
        MinWidth = 260; MinHeight = 165;
        ResizeMode = ResizeMode.CanResize;
        WindowStyle = WindowStyle.None;
        Background = new SolidColorBrush(Color.FromRgb(237, 247, 255));
        Topmost = true;
        var dock = new DockPanel();
        var toolbar = new DockPanel { Background = new SolidColorBrush(Color.FromRgb(220, 235, 248)), Height = 43, LastChildFill = true };
        toolbar.Margin = new Thickness(5, 4, 5, 0);
        Pin = MakeButton("取消置顶", delegate { Topmost = !Topmost; RefreshPin(); });
        var close = MakeButton("×", delegate { Close(); });
        close.ToolTip = "关闭浮窗";
        foreach (var child in new[] { close, Pin })
        {
            DockPanel.SetDock(child, Dock.Right);
            toolbar.Children.Add(child);
        }
        toolbar.Children.Add(TitleControl());
        DockPanel.SetDock(toolbar, Dock.Top);
        dock.Children.Add(toolbar);
        var resizeHandle = new TextBlock { Text = "⌟", TextAlignment = TextAlignment.Right, FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(55,91,121)), Margin = new Thickness(0,-3,12,0), Height = 16,
            ToolTip = "拖动调整大小" };
        DockPanel.SetDock(resizeHandle,Dock.Bottom);
        dock.Children.Add(resizeHandle);
        bodyHost.Margin = new Thickness(5,0,5,0);
        bodyHost.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        bodyHost.VerticalContentAlignment=VerticalAlignment.Stretch;
        bodyHost.Content=body;
        dock.Children.Add(bodyHost);
        Content = dock;
        Width = Math.Max(MinWidth, Math.Min(SystemParameters.WorkArea.Width, width));
        Height = Math.Max(MinHeight, Math.Min(SystemParameters.WorkArea.Height, height));
        UpdateAppearance(title,radius);
        SourceInitialized += delegate { HwndSource.FromHwnd(Handle).AddHook(WindowHitTest); ApplyRegion(); };
        SizeChanged += delegate { ApplyRegion(); };
        DpiChanged += delegate { ApplyRegion(); };
        RefreshPin();
    }

    public void ReleaseBody(){bodyHost.Content=null;}

    private static Button MakeButton(string text, Action clicked)
    {
        var button = new Button { Content = text, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(3, 5, 0, 5),
            Background = new SolidColorBrush(Color.FromRgb(242, 249, 254)), BorderBrush = new SolidColorBrush(Color.FromRgb(171, 201, 224)) };
        var shell = new FrameworkElementFactory(typeof(Border));
        shell.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        shell.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        shell.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        shell.SetValue(Border.CornerRadiusProperty, new CornerRadius(14));
        var label = new FrameworkElementFactory(typeof(ContentPresenter));
        label.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
        label.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        label.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        shell.AppendChild(label);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = shell };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(211,233,250))));
        template.Triggers.Add(hover);
        button.Template = template;
        button.Click += delegate { clicked(); };
        return button;
    }

    private Grid TitleControl()
    {
        titleLabel.Margin = new Thickness(9,0,2,0);
        titleLabel.VerticalAlignment = VerticalAlignment.Center;
        titleLabel.FontWeight = FontWeights.SemiBold;
        titleLabel.TextTrimming = TextTrimming.CharacterEllipsis;
        titleLabel.Background = Brushes.Transparent;
        titleLabel.ToolTip = "双击改名";
        titleLabel.Focusable = true;
        titleLabel.KeyDown += (sender,args) => {
            if (args.Key == Key.F2 || args.Key == Key.Enter) { EditTitle(); args.Handled = true; }
        };
        titleEditor.VerticalAlignment = VerticalAlignment.Center;
        titleEditor.Margin = titleLabel.Margin;
        titleEditor.KeyDown += (sender,args) => {
            if (args.Key != Key.Return && args.Key != Key.Escape) return;
            FinishTitleEdit(args.Key == Key.Return);
            titleLabel.Focus();
            args.Handled = true;
        };
        titleEditor.LostKeyboardFocus += delegate { FinishTitleEdit(true); };
        titleArea.Children.Add(titleLabel);
        titleArea.Children.Add(titleEditor);
        return titleArea;
    }

    private void EditTitle()
    {
        if (editingTitle) return;
        editingTitle = true;
        titleEditor.Text = titleLabel.Text;
        titleEditor.Visibility = Visibility.Visible;
        titleLabel.Visibility = Visibility.Collapsed;
        titleEditor.Focus();
        titleEditor.SelectAll();
    }

    private void FinishTitleEdit(bool save)
    {
        if (!editingTitle) return;
        editingTitle = false;
        var text = titleEditor.Text.Trim();
        titleEditor.Visibility = Visibility.Collapsed;
        titleLabel.Visibility = Visibility.Visible;
        if (save && text.Length > 0 && text != titleLabel.Text && Renamed != null) Renamed(text);
    }

    public void UpdateAppearance(string title, double radius)
    {
        if (!String.IsNullOrEmpty(title)) { Title = "GZC · " + title; titleLabel.Text = title; }
        Radius = Math.Max(0, Math.Min(48, radius));
        ApplyRegion();
    }

    private void RefreshPin()
    {
        Pin.Content = Topmost ? "取消置顶" : "置顶";
        Pin.ToolTip = Topmost ? "取消置顶，保留独立浮窗" : "固定到其他软件上方";
    }

    private void ApplyRegion()
    {
        if (Handle == IntPtr.Zero || !IsLoaded || ActualWidth <= 0 || ActualHeight <= 0) return;
        if (Radius == 0) { SetWindowRgn(Handle, IntPtr.Zero, true); return; }
        var scale = PresentationSource.FromVisual(this).CompositionTarget.TransformToDevice;
        var region = CreateRoundRectRgn(0, 0, (int)Math.Ceiling(ActualWidth * scale.M11), (int)Math.Ceiling(ActualHeight * scale.M22),
            (int)Math.Round(Radius * 2 * scale.M11), (int)Math.Round(Radius * 2 * scale.M22));
        if (SetWindowRgn(Handle, region, true) == 0) DeleteObject(region);
    }

    private IntPtr WindowHitTest(IntPtr handle, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == CaptionDoubleClickMessage && wParam.ToInt32() == CaptionHit)
        {
            handled = true;
            EditTitle();
            return IntPtr.Zero;
        }
        if (message != HitTestMessage) return IntPtr.Zero;
        NativeRect rect;
        if (!GetWindowRect(handle, out rect)) return IntPtr.Zero;
        int x = unchecked((short)lParam.ToInt64());
        int y = unchecked((short)(lParam.ToInt64() >> 16));
        var scale = PresentationSource.FromVisual(this).CompositionTarget.TransformToDevice;
        int edge = (int)Math.Ceiling(6 * scale.M11);
        int corner = (int)Math.Ceiling(23 * scale.M11);
        if (x >= rect.Right - corner && y >= rect.Bottom - corner) { handled = true; return new IntPtr(17); }
        bool left = x < rect.Left + edge, right = x >= rect.Right - edge;
        bool top = y < rect.Top + edge, bottom = y >= rect.Bottom - edge;
        int hit = top ? (left ? 13 : right ? 14 : 12) : bottom ? (left ? 16 : right ? 17 : 15) : left ? 10 : right ? 11 : 0;
        if (hit == 0 && !editingTitle && titleArea.IsVisible && titleArea.ActualWidth > 0)
        {
            var point = titleArea.PointFromScreen(new Point(x,y));
            if (new Rect(titleArea.RenderSize).Contains(point)) hit = CaptionHit;
        }
        handled = hit != 0;
        return new IntPtr(hit);
    }

    public void MoveToPointer()
    {
        NativePoint cursor;
        if (!GetCursorPos(out cursor)) return;
        var monitor = MonitorFromPoint(cursor, 2);
        var bounds = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
        if (!GetMonitorInfo(monitor, ref bounds)) return;
        var area = bounds.Work;
        int x = Math.Max(area.Left, Math.Min(area.Right - 120, cursor.X - 32));
        int y = Math.Max(area.Top, Math.Min(area.Bottom - 65, cursor.Y - 17));
        SetWindowPos(Handle, IntPtr.Zero, x, y, 0, 0, 0x0015);
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public NativeRect Display, Work; public int Flags; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int left,int top,int right,int bottom,int width,int height);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
}

}
