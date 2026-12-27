using System.Windows.Threading;
using Microsoft.Win32;
using Drawing = System.Drawing;

namespace PadDesk;

public partial class App : Application
{
    EventWaitHandle? show;
    RegisteredWaitHandle? registration;
    DeskSession? session;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PadDesk.SingleInstance.v1", out bool first);
            if (!first)
            {
                if (!e.Args.Contains("--startup")) show.Set();
                Shutdown();
                return;
            }
            AppDomain.CurrentDomain.UnhandledException += (_, x) => { Log.Error("未处理的异常", x.ExceptionObject as Exception); session?.StopInput(); };
            DispatcherUnhandledException += (_, x) =>
            {
                Log.Error("界面异常", x.Exception);
                x.Handled = true;
                session?.StopInput();
                MessageBox.Show("PadDesk 遇到错误，已停止映射。详情见本地日志。\n" + x.Exception.Message, "PadDesk", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
            };
            var store = new SettingsStore(Log.DirectoryName);
            var settings = store.Load(out var warning);
            if (!settings.General.RememberEnabled) settings.General.Enabled = true;
            session = new DeskSession(settings, store);
            session.Start(e.Args.Contains("--startup"), warning);
            registration = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => Dispatcher.BeginInvoke(() => session.Show()), null, -1, false);
        }
        catch (Exception ex)
        {
            Log.Error("启动失败", ex);
            session?.Dispose();
            MessageBox.Show("无法启动 PadDesk\n" + ex.Message, "PadDesk", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        session?.StopInput();
        base.OnSessionEnding(e);
    }
    protected override void OnExit(ExitEventArgs e)
    {
        registration?.Unregister(null); show?.Dispose(); session?.Dispose();
        base.OnExit(e);
    }
}

internal sealed class DeskSession : IDisposable
{
    readonly SettingsStore store;
    readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(380) };
    readonly Dictionary<string, long> lastMessage = [];
    DesktopActions? desktop;
    InputHost? input;
    SayItBridge? sayIt;
    MainWindow? window;
    WinForms.NotifyIcon? tray;
    Drawing.Icon? icon;
    bool disposed, hasStatus, exiting, lowSent, dirty;
    int updateQueued;
    InputSnapshot previous = InputSnapshot.Empty;
    public InputSnapshot Status => input?.Status ?? InputSnapshot.Empty;
    public Settings Settings { get; private set; }
    public event Action? Changed;
    public bool Exiting => exiting;
    public DeskSession(Settings settings, SettingsStore store)
    {
        this.store = store; Settings = settings; Log.Verbose = settings.General.VerboseLog;
        Ui.SetLanguage(settings.General.Language);
        saveTimer.Tick += (_, _) => Save();
    }
    public void Start(bool auto, string? warning)
    {
        var prefs = Settings.General;
        Palette.Apply(prefs.Theme);
        desktop = new DesktopActions(Notify);
        input = new InputHost(Settings, new WindowsOutput(desktop.Post, Notify), Notify, desktop.Cancel,
            statusChanged: QueueUpdate);
        ConfigureSayIt();
        SystemEvents.UserPreferenceChanged += DesktopThemeChanged;
        SystemEvents.SessionSwitch += SessionChanged;
        SystemEvents.PowerModeChanged += PowerChanged;
        ApplyTray();
        if (!prefs.Tray || (auto ? !prefs.QuietStartup : prefs.ShowManualStart)) Show();
        Monitor();
        Log.Info("启动");
        if (warning != null) Notify(warning);
    }
    IDisposable? lockPause, powerPause;
    void SessionChanged(object sender, SessionSwitchEventArgs e) => dispatcher.BeginInvoke(() =>
    {
        if (e.Reason == SessionSwitchReason.SessionLock) lockPause ??= input?.Suspend();
        if (e.Reason == SessionSwitchReason.SessionUnlock) { lockPause?.Dispose(); lockPause = null; }
    });
    void PowerChanged(object sender, PowerModeChangedEventArgs e) => dispatcher.BeginInvoke(() =>
    {
        if (e.Mode == PowerModes.Suspend) powerPause ??= input?.Suspend();
        if (e.Mode == PowerModes.Resume) { powerPause?.Dispose(); powerPause = null; Probe(); }
    });
    void DesktopThemeChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
            dispatcher.BeginInvoke(() => { if (Settings.General.Theme == ThemeMode.System) { Palette.Apply(ThemeMode.System); Changed?.Invoke(); } });
    }
    public void Show()
    {
        if (exiting || disposed) return;
        if (window == null)
        {
            window = new MainWindow(this); Application.Current.MainWindow = window;
        }
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }
    public void Exit()
    {
        if (exiting) return;
        exiting = true;
        window?.RememberWindow();
        StopInput();
        Save();
        Application.Current.Shutdown();
    }
    public void SetEnabled(bool on)
    {
        Settings.General.Enabled = on;
        Apply();
        Log.Info(on ? "启用映射" : "关闭映射");
    }
    public void Probe() => input?.Probe();
    public void SetLivePreview(bool visible, bool raw) => input?.SetLivePreview(visible, raw);
    public IDisposable? Pause() => input?.Pause();
    public void SwitchProfile(int index)
    {
        if (index < 0 || index >= Settings.Profiles.Count || index == Settings.Selected) return;
        Settings.Selected = index; Apply();
    }
    public void Defaults()
    {
        if (Startup.Enabled) Startup.Enabled = false;
        Settings = new(); Palette.Apply(Settings.General.Theme);
        Apply();
    }
    public void Apply(bool engine = true, bool rebuild = true)
    {
        Ui.SetLanguage(Settings.General.Language);
        Log.Verbose = Settings.General.VerboseLog;
        if (engine)
        {
            input?.Configure(Settings);
            ConfigureSayIt();
        }
        if (rebuild)
        {
            ApplyTray();
            Changed?.Invoke();
        }
        SaveSoon();
    }
    public bool SayItActive => sayIt?.Active == true;
    void ConfigureSayIt()
    {
        if (Settings.General is { Enabled: true, SayItCompatibility: true } && input != null)
            sayIt ??= new SayItBridge(input.PostRightAlt, Notify,
                () => dispatcher.BeginInvoke(() => window?.Refresh(true)));
        else Interlocked.Exchange(ref sayIt, null)?.Dispose();
    }
    public void SaveSoon()
    {
        dirty = true; saveTimer.Stop(); saveTimer.Start();
    }
    public void Save()
    {
        saveTimer.Stop();
        if (!dirty) return;
        try { store.Save(Settings); dirty = false; }
        catch (Exception e) { Log.Error("配置保存失败", e); Notify("无法保存设置，请检查当前用户的文件权限。"); }
    }
    void ApplyTray()
    {
        if (!Settings.General.Tray)
        {
            RemoveTray();
            if (window == null || !window.IsVisible) Show();
            return;
        }
        if (tray == null)
        {
            using var source = Application.GetResourceStream(new Uri("pack://application:,,,/PadDesk;component/Assets/PadDesk.ico"))!.Stream;
            using var full = new Drawing.Icon(source, 32, 32);
            icon = (Drawing.Icon)full.Clone();
            tray = new WinForms.NotifyIcon { Icon = icon, Text = "PadDesk", Visible = true };
            tray.DoubleClick += (_, _) => Show();
        }
        var menu = new WinForms.ContextMenuStrip { ShowImageMargin = true };
        menu.Items.Add(Ui.T("打开 PadDesk", "Open PadDesk"), null, (_, _) => Show());
        var toggle = new WinForms.ToolStripMenuItem(Ui.T("启用映射", "Enable mapping")) { Checked = Settings.General.Enabled };
        toggle.Click += (_, _) => dispatcher.BeginInvoke(() => SetEnabled(!Settings.General.Enabled));
        menu.Items.Add(toggle);
        var schemes = new WinForms.ToolStripMenuItem(Ui.T("切换方案", "Profiles"));
        for (int i = 0; i < Settings.Profiles.Count; i++)
        {
            int n = i;
            var item = new WinForms.ToolStripMenuItem(Ui.ProfileLabel(Settings.Profiles[i]).Replace("&", "&&")) { Checked = n == Settings.Selected };
            item.Click += (_, _) => dispatcher.BeginInvoke(() => SwitchProfile(n));
            schemes.DropDownItems.Add(item);
        }
        menu.Items.Add(schemes);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(Ui.T("退出 PadDesk", "Exit PadDesk"), null, (_, _) => dispatcher.BeginInvoke(Exit));
        var old = tray.ContextMenuStrip; tray.ContextMenuStrip = menu; old?.Dispose();
        UpdateTip(Status);
    }
    void UpdateTip(InputSnapshot s)
    {
        if (tray == null) return;
        tray.Text = !Settings.General.TrayDetails ? "PadDesk" :
            $"PadDesk · {(Settings.General.Enabled ? Ui.T("映射开启", "Mapping on") : Ui.T("映射关闭", "Mapping off"))}\n{(s.Connected ? Ui.T("Xbox 手柄 · 电量 ", "Xbox · Battery ") + XInput.Describe(s.Battery) : Ui.T("手柄未连接", "Disconnected"))}";
    }
    // The input thread never waits on WPF or fills its queue with stale frames.
    void QueueUpdate()
    {
        if (Interlocked.Exchange(ref updateQueued, 1) == 0)
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Monitor));
    }
    void Monitor()
    {
        Interlocked.Exchange(ref updateQueued, 0);
        if (disposed || exiting) return;
        var s = Status;
        if (window is { IsVisible: true, WindowState: not WindowState.Minimized }) window.Refresh();
        if (!hasStatus || s.Battery != previous.Battery || s.Slot != previous.Slot)
        {
            UpdateTip(s);
            if (hasStatus && s.Connected != previous.Connected)
            {
                string text = s.Connected ? "Xbox 手柄已连接" : "手柄已断开，已释放全部按键。";
                Log.Info(text); if (Settings.General.ConnectionNotice) Notify(text);
            }
            if (s.Battery is Battery.Critical or Battery.Low)
            {
                if (!lowSent && Settings.General.LowBatteryNotice) Notify("手柄电量偏低，请及时充电或更换电池。");
                lowSent = true;
            }
            else lowSent = false;
        }
        previous = s; hasStatus = true;
    }
    public void Notify(string message)
    {
        if (!dispatcher.CheckAccess()) { dispatcher.BeginInvoke(() => Notify(message)); return; }
        if (disposed || exiting) return;
        long now = Environment.TickCount64;
        if (lastMessage.TryGetValue(message, out var last) && now - last < 2000) return;
        lastMessage[message] = now;
        if (window?.IsVisible == true && window.IsActive) window.Toast(message);
        else if (tray != null) tray.ShowBalloonTip(3000, "PadDesk", message, WinForms.ToolTipIcon.Info);
        else window?.Toast(message);
    }
    void RemoveTray()
    {
        if (tray == null) return;
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Dispose(); icon?.Dispose(); tray = null; icon = null;
    }
    public void StopInput()
    {
        Interlocked.Exchange(ref sayIt, null)?.Dispose();
        Interlocked.Exchange(ref input, null)?.Dispose();
        Interlocked.Exchange(ref desktop, null)?.Dispose();
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        SystemEvents.UserPreferenceChanged -= DesktopThemeChanged;
        SystemEvents.SessionSwitch -= SessionChanged;
        SystemEvents.PowerModeChanged -= PowerChanged;
        StopInput();
        Save();
        RemoveTray();
        Log.Info("退出");
    }
}
