using System.Windows.Input;
using System.Windows.Shell;
using System.Windows.Threading;
using static PadDesk.Ui;
using static PadDesk.Core.PadKey;

namespace PadDesk;

internal sealed partial class MainWindow : Window
{
    readonly DeskSession session;
    Settings Settings => session.Settings;
    Preferences Prefs => Settings.General;
    Profile Current => Settings.Current;
    readonly DispatcherTimer liveTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
    readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly ScrollViewer body = Scroll(new Grid());
    readonly Grid root = new();
    readonly ContentControl rail = new(), header = new();
    readonly Border toast = Box(new Grid(), "Ink", 10, 14, false);
    readonly List<Action<InputSnapshot>> updates = [];
    int page;
    InputSnapshot? last;
    TextBlock? deviceText, deviceCaption;
    FrameworkElement? deviceDot;
    static readonly (string Title, string Description, string Glyph)[] Pages =
    [
        ("控制台","查看手柄状态，点击图中按键即可修改绑定。","\uE80F"),
        ("按键映射","从手柄按键或电脑快捷键开始，双向设置绑定。","\uE765"),
        ("摇杆调节","分别调整两根摇杆的速度曲线和中心死区。","\uE9D9"),
        ("增强功能","管理窗口切换、输入框聚焦和滚轮操作。","\uEA86"),
        ("常规设置","管理启动、托盘、通知和本地方案。","\uE713")
    ];

    public MainWindow(DeskSession session)
    {
        this.session = session;
        Style = (Style)Application.Current.FindResource(typeof(Window));
        Title = "PadDesk";
        Icon = Logo(48).Source;
        Width = 1180; Height = 838; MinWidth = 940; MinHeight = 646;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 24); Height = Math.Min(Height, SystemParameters.WorkArea.Height - 26);
        if (Prefs.RememberBounds && Prefs.Placement is { } p && IsVisiblePlacement(p))
        {
            WindowStartupLocation = WindowStartupLocation.Manual; Left = p.X; Top = p.Y;
            Width = Math.Max(MinWidth, p.Width); Height = Math.Max(MinHeight, p.Height);
            if (p.Maximized) WindowState = WindowState.Maximized;
        }
        Topmost = Prefs.AlwaysOnTop;
        header.HorizontalContentAlignment = rail.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        header.VerticalContentAlignment = rail.VerticalContentAlignment = VerticalAlignment.Stretch;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 38,
            CornerRadius = new CornerRadius(0),
            GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(6),
            UseAeroCaptionButtons = false
        });
        var caption = Row(Caption("\uE921", "最小化", () => WindowState = WindowState.Minimized),
            Caption("\uE922", "最大化 / 还原", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized),
            Caption("\uE8BB", "关闭", Close));
        caption.HorizontalAlignment = HorizontalAlignment.Right;
        WindowChrome.SetIsHitTestVisibleInChrome(caption, true);
        var area = new DockPanel();
        DockPanel.SetDock(caption, Dock.Top); area.Children.Add(caption);
        DockPanel.SetDock(header, Dock.Top); header.Margin = new Thickness(30, 4, 30, 21); area.Children.Add(header);
        area.Children.Add(body);
        rail.Width = 210;
        var divider = Box(rail, "Rail", 0, 0); divider.BorderThickness = new Thickness(0, 0, 1, 0);
        root.Children.Add(Leading(divider, area));
        toast.VerticalAlignment = VerticalAlignment.Bottom; toast.HorizontalAlignment = HorizontalAlignment.Center;
        toast.Margin = new Thickness(200, 0, 0, 28); toast.Padding = new Thickness(20, 12, 20, 12);
        toast.IsHitTestVisible = false; toast.Visibility = Visibility.Collapsed;
        root.Children.Add(toast);
        var outline = new Border { Child = root, SnapsToDevicePixels = true };
        Content = outline;
        void UpdateOutline()
        {
            bool maximized = WindowState == WindowState.Maximized;
            outline.Margin = maximized ? new Thickness(7) : default;
            outline.BorderThickness = maximized ? default : new Thickness(1);
            Color(outline, Border.BorderBrushProperty, IsActive ? "Accent" : "SwitchOff");
        }
        Activated += (_, _) => UpdateOutline();
        Deactivated += (_, _) => UpdateOutline();
        StateChanged += (_, _) => { UpdateOutline(); SetRefreshRate(); };
        UpdateOutline();
        toastTimer.Tick += (_, _) => { toastTimer.Stop(); toast.Visibility = Visibility.Collapsed; };
        liveTimer.Tick += (_, _) => Refresh();
        IsVisibleChanged += (_, _) => SetRefreshRate();
        Closing += (_, e) =>
        {
            if (session.Exiting) return;
            RememberWindow();
            e.Cancel = true;
            if (Prefs.Tray && Prefs.CloseToTray) Hide();
            else Dispatcher.BeginInvoke(session.Exit);
        };
        Closed += (_, _) => { liveTimer.Stop(); toastTimer.Stop(); session.Changed -= Rebuild; };
        session.Changed += Rebuild;
        Rebuild();
    }
    static bool IsVisiblePlacement(WindowPlacement p)
    {
        if (p.Width is < 500 or > 20000 || p.Height is < 350 or > 20000 || Math.Abs(p.X) > 60000 || Math.Abs(p.Y) > 60000) return false;
        var desk = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        return desk.IntersectsWith(new Rect(p.X, p.Y, Math.Min(240, p.Width), 40));
    }
    Button Caption(string icon, string label, Action on)
    {
        var b = IconBtn(icon, label, on); b.Width = 46; b.Height = 36;
        b.Content = Ui.Icon(icon, 12); b.Padding = new Thickness(0);
        return b;
    }
    void SetRefreshRate()
    {
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            liveTimer.Interval = TimeSpan.FromMilliseconds(page < 3 ? 33 : 420);
            liveTimer.Start();
            Refresh(true);
        }
        else liveTimer.Stop();
    }
    public void RememberWindow()
    {
        if (!IsLoaded) return;
        if (Prefs.RememberBounds)
        {
            var rect = RestoreBounds;
            if (!rect.IsEmpty) Prefs.Placement = new(rect.X, rect.Y, rect.Width, rect.Height, WindowState == WindowState.Maximized);
        }
        else Prefs.Placement = null;
        session.SaveSoon();
    }
    public void Toast(string message)
    {
        toast.Child = Text(message, 13, "Panel", FontWeights.Medium, true); toast.MaxWidth = 600;
        toast.Visibility = Visibility.Visible;
        toastTimer.Stop(); toastTimer.Start();
    }
    ComboBox ProfileSelector(double width) => Choice(Settings.Profiles.Select(p => p.Name).ToArray(), Settings.Selected, session.SwitchProfile, width);
    void Navigate(int index)
    {
        page = index; Rebuild(); body.ScrollToTop();
    }
    void Rebuild()
    {
        Topmost = Prefs.AlwaysOnTop;
        updates.Clear();
        rail.Content = Rail();
        var selection = ProfileSelector(156)
            .Named("当前方案").Tip("切换按键方案");
        var master = Switch(Prefs.Enabled, session.SetEnabled, "映射总开关");
        var controls = Row(selection.Margin(right: 20), Text("启用映射", 13, "Sub", FontWeights.Medium).Margin(right: 10), master);
        header.Content = Split(Labels(Pages[page].Title, Pages[page].Description, 26), controls);
        var content = page switch
        {
            1 => MappingPage(),
            2 => TuningPage(),
            3 => FeaturePage(),
            4 => SettingsPage(),
            _ => Home()
        };
        body.Content = content.Margin(30, 0, 30, 28);
        last = null; Refresh(true); SetRefreshRate();
    }
    FrameworkElement Rail()
    {
        var p = new DockPanel();
        var brand = Row(Logo(36).Margin(right: 10), Text("PadDesk", 23, "Ink", FontWeights.Bold)).Margin(23, 25, 0, 36);
        DockPanel.SetDock(brand, Dock.Top); p.Children.Add(brand);
        var menu = new StackPanel().Margin(14, 0, 14, 0);
        for (int i = 0; i < Pages.Length; i++)
        {
            var item = Pages[i]; int index = i;
            var b = Btn(item.Title, () => Navigate(index), "Flat");
            var color = i == page ? "AccentText" : "Sub";
            b.Content = Row(Ui.Icon(item.Glyph, 18, color).Margin(right: 15),
                Text(item.Title, 14.5, color, i == page ? FontWeights.SemiBold : FontWeights.Medium));
            b.Height = 46; b.HorizontalContentAlignment = HorizontalAlignment.Left;
            b.Padding = new Thickness(18, 0, 6, 0);
            if (page == i) Color(b, BackgroundProperty, "Tint");
            menu.Children.Add(b.Margin(bottom: 6));
        }
        var dot = new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(5), VerticalAlignment = VerticalAlignment.Center };
        deviceDot = dot;
        deviceText = Text("检测手柄", 13, "Ink", FontWeights.SemiBold);
        deviceCaption = Text("等待连接", 12, "Sub");
        var connection = Box(Stack(Row(dot.Margin(right: 8), deviceText), deviceCaption.Margin(top: 8)), "Bg", 10, 14, false);
        var version = typeof(App).Assembly.GetName().Version?.ToString(3);
        var footer = Stack(connection, Split(Text($"PadDesk  {version}", 12, "Quiet"), IconBtn("\uE7E8", "退出 PadDesk", () => session.Exit())).Margin(top: 13))
            .Margin(16, 0, 16, 13);
        DockPanel.SetDock(footer, Dock.Bottom); p.Children.Add(footer); p.Children.Add(menu);
        return p;
    }

    void Refresh(bool force = false)
    {
        var s = session.Status;
        if (!force && last == s) return;
        if (last?.Connected != s.Connected || last?.Battery != s.Battery || last?.Waiting != s.Waiting ||
            last?.Paused != s.Paused || last?.Slot != s.Slot || force)
        {
            deviceText!.Text = s.Connected ? "Xbox 手柄已连接" : "等待手柄连接";
            deviceCaption!.Text = s.Connected ? $"电量 {XInput.Describe(s.Battery)}   ·   {(!Prefs.Enabled ? "映射关闭" : s.Paused ? "正在录制" : s.Waiting ? "请回中" : "映射开启")}" :
                (Prefs.AutoReconnect ? "正在自动检测" : "自动重连已关闭");
            Color(deviceDot!, Border.BackgroundProperty, s.Connected ? "Good" : "SwitchOff");
        }
        last = s;
        foreach (var update in updates) update(s);
    }

    FrameworkElement Home()
    {
        var pad = new ControllerView(Current, EditControl);
        var state = Text("", 12, "Good", FontWeights.Medium);
        var pill = Box(state, "GoodBg", 7, 0, false).Margin(left: 12); pill.Padding = new Thickness(10, 5, 10, 5);
        var battery = Text("", 13, "Sub", FontWeights.Medium);
        var gauge = new BatteryIcon();
        var detect = Btn("重新检测", session.Probe, "Link");
        var device = Split(Row(Ui.Icon("\uE7FC", 19, "AccentText").Margin(right: 10),
            Text("Xbox 无线手柄", 17, "Ink", FontWeights.SemiBold), pill), Row(gauge.Margin(right: 8), battery, detect));
        updates.Add(s =>
        {
            pad.Update(s);
            state.Text = !s.Connected ? "未连接" : s.Paused ? "映射已停用" : s.Picking ? "窗口选择" :
                s.Waiting ? "请松开按键和扳机" : s.Blocked != 0 ? $"请将{Pad.Name(s.Blocked)}回中" : "已连接";
            Color(pill, Border.BackgroundProperty, s.Connected && !s.Paused ? "GoodBg" : "Hover");
            Color(state, TextBlock.ForegroundProperty, s.Connected && !s.Paused ? "Good" : "Sub");
            gauge.Value = s.Battery;
            gauge.Visibility = s.Connected ? Visibility.Visible : Visibility.Collapsed;
            battery.Text = s.Connected ? "电量 " + XInput.Describe(s.Battery) : "";
            detect.Visibility = s.Connected ? Visibility.Collapsed : Visibility.Visible;
        });
        var keys = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = 4 };
        foreach (var (key, color) in new[] { (A, "#179465"), (B, "#D55D64"), (X, "#3C83DA"), (Y, "#C49021") })
        {
            var circle = Box(Text(key.ToString(), 12, "Ink", FontWeights.Bold), "Tint", 13, 0, false);
            circle.Width = circle.Height = 24;
            circle.Background = ColorBrush(color);
            var face = (TextBlock)circle.Child; face.Foreground = Brushes.White; face.HorizontalAlignment = HorizontalAlignment.Center;
            updates.Add(s => circle.Opacity = (s.Buttons & key) != 0 ? .6 : 1);
            var b = Btn(Pad.Name(key), () => EditControl(key), "Flat");
            var label = Text(ActionLibrary.Bound(Current, key), 13.5, "Sub", FontWeights.Medium); label.MaxWidth = 100;
            b.Content = Row(circle.Margin(right: 9), label);
            keys.Children.Add(b);
        }
        var top = Box(Stack(device, pad.Visual(343).Margin(top: 4, bottom: 3), Line(0), keys.Margin(top: 10)));
        top.Padding = new Thickness(24, 19, 24, 12);
        var speed = Box(Stack(Split(Section("\uE9D9", "摇杆速度"), IconBtn("\uE76C", "调节摇杆", () => Navigate(2))),
            SpeedLine("左摇杆", Current.Left, Current.Right.Speed).Margin(top: 15, bottom: 15), SpeedLine("右摇杆", Current.Right, Current.Left.Speed)));
        var actions = new StackPanel();
        actions.Children.Add(Split(Section("\uEA86", "常用操作"), IconBtn("\uE76C", "管理增强功能", () => Navigate(3))));
        foreach (var (kind, caption) in new[] { (ActionKind.WindowPicker, "选择窗口"), (ActionKind.PreviousTab, "切换标签页"), (ActionKind.PreviousApp, "切换应用"), (ActionKind.Scroll, "滚动页面") })
        {
            var map = Current.Bindings.FirstOrDefault(b => b.Target.Kind == kind && Current.Active(b));
            string labels = map == null ? "未启用" : Pad.Name(map.Source);
            if (map != null && kind == ActionKind.WindowPicker) labels += " + 左摇杆";
            var pair = kind == ActionKind.PreviousTab ? ActionKind.NextTab : ActionKind.NextApp;
            if (map != null && kind is ActionKind.PreviousApp or ActionKind.PreviousTab && labels.EndsWith("←") && Current.Bindings.Any(x => x.Source == ((map.Source ^ PadKey.Left) | PadKey.Right) && x.Target.Kind == pair && Current.Active(x))) labels += " / →";
            actions.Children.Add(Split(Text(caption, 13, "Sub"), Pill(labels, "Sub", "Hover")).Margin(top: 8));
        }
        return Stack(top, Two(speed, Box(actions)).Margin(top: 16));
    }
    FrameworkElement SpeedLine(string title, StickSettings stick, int other)
    {
        var caption = Split(Row(Text(title, 13, "Sub"), Text(stick.Dynamic ? "动态" : "线性", 11.5, "Quiet").Margin(left: 8)),
            Row(Text(stick.Speed.ToString("N0"), 15, "Ink", FontWeights.SemiBold), Text(" px/s", 12, "Quiet")));
        var track = Box(new Grid(), "Hover", 4, 0, false); track.Height = 6;
        var fill = Box(new Grid(), "Accent", 4, 0, false);
        fill.Opacity = stick.Speed < other ? .60 : 1;
        var bar = new Grid(); bar.Children.Add(track); bar.Children.Add(fill);
        bar.SizeChanged += (_, e) => { fill.Width = e.NewSize.Width * stick.Speed / Math.Max(4800, Math.Max(stick.Speed, other)); };
        fill.HorizontalAlignment = HorizontalAlignment.Left;
        return Stack(caption, bar.Margin(top: 8));
    }
}

internal sealed class BatteryIcon : FrameworkElement
{
    Battery value;
    public Battery Value { get => value; set { if (this.value != value) { this.value = value; InvalidateVisual(); } } }
    public BatteryIcon() { Width = 24; Height = 14; VerticalAlignment = VerticalAlignment.Center; }
    protected override void OnRender(DrawingContext d)
    {
        var b = Ui.Brush(value is Battery.Critical or Battery.Low ? "Warn" : value == Battery.Unknown ? "Quiet" : "Good");
        d.DrawRoundedRectangle(null, new Pen(b, 1.4), new Rect(1, 1, 20, 12), 3, 3);
        d.DrawRoundedRectangle(b, null, new(22, 5, 2, 4), 1, 1);
        double size = value switch { Battery.Critical => 2, Battery.Low => 5, Battery.Medium => 10, Battery.Full or Battery.Wired => 16, _ => 0 };
        d.DrawRoundedRectangle(b, null, new(3, 3, size, 8), 1.4, 1.4);
    }
}
