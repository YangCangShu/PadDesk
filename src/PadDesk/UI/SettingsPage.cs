using Microsoft.Win32;
using static PadDesk.Ui;
using static PadDesk.Core.PadKey;

namespace PadDesk;

internal sealed partial class MainWindow
{
    FrameworkElement SettingsPage()
    {
        FrameworkElement Toggle(string title, string? hint, bool current, Action<bool> set, bool redraw = false, bool engine = false)
        {
            return Option(title, hint, Switch(current, on =>
            {
                set(on);
                session.Apply(engine, redraw);
            }, title));
        }
        var start = Switch(Startup.Enabled, on =>
        {
            try
            {
                Startup.Enabled = on;
                Toast(on ? T("已开启当前账户登录后自启动", "Launch at sign-in enabled") : T("已关闭开机自启动", "Launch at sign-in disabled"));
            }
            catch (Exception e) { Log.Error("写入启动项失败", e); Inform(this, e.Message); Rebuild(); }
        }, T("开机自动启动", "Launch at sign-in"));
        var startup = Group("\uE7E8", T("启动与后台", "Startup and tray"),
            Option(T("开机自动启动", "Launch at sign-in"), T("登录当前 Windows 账户后启动 PadDesk。", "Start PadDesk when you sign in to Windows."), start),
            Toggle(T("自启时静默运行", "Start minimized at sign-in"), T("开机启动后仅显示托盘图标。", "Show only the tray icon at sign-in."), Prefs.QuietStartup, v => Prefs.QuietStartup = v),
            Toggle(T("手动启动时显示主窗口", "Show window on manual launch"), null, Prefs.ShowManualStart, v => Prefs.ShowManualStart = v),
            Toggle(T("系统托盘常驻", "Show tray icon"), T("关闭后始终显示窗口，关闭窗口将退出程序。", "With the tray off, closing the window exits PadDesk."), Prefs.Tray, v => Prefs.Tray = v, true),
            Toggle(T("关闭窗口时最小化至托盘", "Close to tray"), T("仅在开启托盘常驻时生效。", "Requires the tray icon."), Prefs.CloseToTray, v => Prefs.CloseToTray = v),
            Toggle(T("记住映射总开关", "Remember mapping state"), T("关闭此选项后，每次启动默认启用映射。", "When off, mapping starts enabled."), Prefs.RememberEnabled, v => Prefs.RememberEnabled = v));
        var device = Group("\uE7FC", T("连接与通知", "Connection and notifications"),
            Toggle(T("自动检测与断线重连", "Auto-reconnect"), T("关闭后仍会在启动时检测一次。也可在控制台手动重新检测。", "When off, detection runs at startup. Rescan from the dashboard."), Prefs.AutoReconnect, v => Prefs.AutoReconnect = v, true, true),
            Toggle(T("手柄连接与断开通知", "Connection notifications"), null, Prefs.ConnectionNotice, v => Prefs.ConnectionNotice = v),
            Toggle(T("低电量提醒", "Low battery alert"), T("电量进入低或极低档时提醒一次。", "Notify once when the battery runs low."), Prefs.LowBatteryNotice, v => Prefs.LowBatteryNotice = v),
            Toggle(T("托盘显示电量与连接状态", "Show battery and connection in tray"), null, Prefs.TrayDetails, v => Prefs.TrayDetails = v, true));
        var looks = Group("\uE790", T("外观与窗口", "Appearance"),
            Option(T("界面语言", "Language"), null, Choice([T("系统默认", "System default"), "简体中文", "English"],
                (int)Prefs.Language, i => { Prefs.Language = (InterfaceLanguage)i; session.Apply(false); })),
            Option(T("主题", "Theme"), null, Choice([T("跟随系统", "System"), T("浅色", "Light"), T("深色", "Dark")], (int)Prefs.Theme, i =>
            {
                Prefs.Theme = (ThemeMode)i; Palette.Apply(Prefs.Theme); session.Apply(false);
            })),
            Toggle(T("窗口置顶", "Always on top"), null, Prefs.AlwaysOnTop, v => { Prefs.AlwaysOnTop = v; Topmost = v; }),
            Toggle(T("记住窗口大小和位置", "Remember window size and position"), null, Prefs.RememberBounds, v => { Prefs.RememberBounds = v; if (!v) Prefs.Placement = null; }));
        var profile = Group("\uE8B7", T("方案管理", "Profiles"),
            Option(T("当前方案", "Current profile"), T("每套方案独立保存键位、摇杆参数和增强功能。", "Bindings, sticks and features are saved per profile."), ProfileSelector(220)),
            Option(T("管理方案", "Manage profiles"), T("新建使用默认键位，复制保留当前自定义设置。", "Create from defaults or copy this profile."),
                Row(Btn(T("新建", "New"), () => AddProfile(false)), Btn(T("复制", "Copy"), () => AddProfile(true)).Margin(left: 8),
                    Btn(T("重命名", "Rename"), RenameProfile).Margin(left: 8), Btn(T("删除", "Delete"), DeleteProfile).Margin(left: 8))),
            Option(T("共享方案", "Share profile"), T("使用 JSON 文件导入、导出，不包含系统设置。", "JSON files exclude general settings."),
                Row(Btn(T("导入", "Import"), ImportProfile), Btn(T("导出", "Export"), ExportProfile, "Link").Margin(left: 8))));
        var misc = Group("\uE946", T("维护", "Maintenance"),
            Toggle(T("详细诊断日志", "Detailed logging"), T("默认只记录错误，开启后增加启动和连接事件。日志不记录按键或输入内容。", "Adds startup and connection events to error logs. No keystrokes or typed text are saved."), Prefs.VerboseLog, v => Prefs.VerboseLog = v),
            Option(T("本地配置与日志", "Settings and logs"), Log.DirectoryName, Btn(T("打开目录", "Open folder"), () =>
            {
                try
                {
                    Directory.CreateDirectory(Log.DirectoryName); System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(Log.DirectoryName) { UseShellExecute = true });
                }
                catch (Exception e) { Inform(this, e.Message); }
            })),
            Option(T("恢复初始设置", "Reset all settings"), T("清除所有自定义方案，恢复出厂键位与常规选项。", "Remove custom profiles and restore defaults."), Btn(T("恢复默认设置", "Restore defaults"), () =>
            {
                if (!Confirm(this, T("此操作会移除所有自定义方案、关闭本程序的开机自启并恢复默认设置。是否继续？", "Remove all profiles, disable launch at sign-in and restore defaults?"), T("恢复默认设置", "Restore defaults"))) return;
                try { session.Defaults(); Toast(T("已恢复默认设置", "Defaults restored")); } catch (Exception e) { Inform(this, e.Message); }
            })));
        var version = typeof(App).Assembly.GetName().Version?.ToString(3);
        return Stack(profile, startup, device, looks, misc, Text($"PadDesk  {version}    ·    Windows x64    ·    " + T("本地运行", "Local only"), 12, "Quiet").Margin(bottom: 12));
    }
    void AddProfile(bool clone)
    {
        if (Settings.Profiles.Count >= 64) { Inform(this, T("最多保存 64 套方案。", "Up to 64 profiles are supported.")); return; }
        string? name = AskName(this, clone ? T("复制当前方案", "Copy current profile") : T("新建方案", "New profile"), Settings.UniqueName(clone ? Current.Name + T(" 副本", " copy") : T("新方案", "New profile")));
        if (name == null) return;
        if (Settings.Profiles.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) { Inform(this, T("已存在同名方案。", "This name is already in use.")); return; }
        var p = clone ? SettingsStore.Clone(Current) : new Profile();
        p.Name = name;
        Settings.Profiles.Add(p); session.SwitchProfile(Settings.Profiles.Count - 1); Toast(T("已切换到 ", "Switched to ") + name);
    }
    void RenameProfile()
    {
        string? name = AskName(this, T("重命名方案", "Rename profile"), Current.Name);
        if (name == null || name == Current.Name) return;
        if (Settings.Profiles.Any(p => p != Current && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) { Inform(this, T("已存在同名方案。", "This name is already in use.")); return; }
        Current.Name = name; session.Apply(false);
    }
    void DeleteProfile()
    {
        if (Settings.Profiles.Count == 1) { Inform(this, T("至少保留一套方案。", "Keep at least one profile.")); return; }
        if (!Confirm(this, T($"删除「{Current.Name}」的全部设置？", $"Delete the profile {ProfileLabel(Current)}?"), T("删除方案", "Delete profile"))) return;
        Settings.Profiles.RemoveAt(Settings.Selected);
        Settings.Selected = Math.Max(0, Settings.Selected - 1); session.Apply(); Toast(T("方案已删除", "Profile deleted"));
    }
    void ExportProfile()
    {
        var name = string.Join("_", Current.Name.Split(Path.GetInvalidFileNameChars())) + ".json";
        var dialog = new SaveFileDialog { FileName = name, Filter = "PadDesk 方案 (*.json)|*.json", DefaultExt = ".json", AddExtension = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (Path.GetFullPath(dialog.FileName).Equals(Path.Combine(Log.DirectoryName, "settings.json"), StringComparison.OrdinalIgnoreCase))
                throw new IOException("请另选文件，不要覆盖程序配置。");
            SettingsStore.Export(dialog.FileName, Current); Toast(T("已导出当前方案", "Profile exported"));
        }
        catch (Exception ex) { Inform(this, "导出失败\n" + ex.Message); }
    }
    void ImportProfile()
    {
        if (Settings.Profiles.Count >= 64) { Inform(this, T("最多保存 64 套方案。", "Up to 64 profiles are supported.")); return; }
        var dialog = new OpenFileDialog { Filter = "PadDesk 方案 (*.json)|*.json", Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var p = SettingsStore.Import(dialog.FileName);
            p.Name = Settings.UniqueName(p.Name);
            Settings.Profiles.Add(p); session.SwitchProfile(Settings.Profiles.Count - 1); Toast(T("已导入并切换到 ", "Imported and switched to ") + p.Name);
        }
        catch (Exception ex) { Inform(this, "无法导入此方案，当前设置未修改。\n" + ex.Message); }
    }

    FrameworkElement FeaturePage()
    {
        var pageRoot = new StackPanel();
        var sayIt = Switch(Prefs.SayItCompatibility, on =>
        {
            Prefs.SayItCompatibility = on;
            session.Apply();
        }, T("SayIt 兼容", "SayIt compatibility"));
        var f13 = Output.Key(SayItKeys.F13);
        var sources = Current.Bindings.Where(b => Current.Active(b) && b.Target.SameAs(f13))
            .Select(b => b.Source).ToArray();
        var bind = Btn(sources.Length == 0 ? T("绑定 F13", "Bind F13") : T("修改绑定", "Edit binding"), () => Edit(sources.FirstOrDefault(), f13), "Link");
        bind.MinWidth = 118;
        var state = Text("", 12, "Sub");
        updates.Add(s => state.Text = !Prefs.SayItCompatibility ? T("未开启", "Off") : !Prefs.Enabled || s.Paused
            ? T("已暂停", "Paused") : session.SayItActive ? T("右 Alt → F13 已就绪", "Right Alt → F13 ready") : T("等待 SayIt", "Waiting for SayIt"));
        var bridge = Stack(Split(Section("\uE720", T("SayIt 兼容", "SayIt compatibility")), Row(state.Margin(right: 12), sayIt)),
            Text(T("在 SayIt 中将说话快捷键设为 F13。开启后，SayIt 运行时单独按实体右 Alt 也会发送 F13，支持长按。", "Set the voice shortcut in SayIt to F13. While SayIt is running, tap or hold Right Alt to send F13."), 13, "Sub", wrap: true).Margin(top: 9),
            Text(T("此开关适用于所有方案。关闭仅停止键盘转发，手柄的 F13 绑定独立生效。", "Applies to all profiles. Turning this off leaves the controller binding active."), 13, "Sub", wrap: true).Margin(top: 5),
            Split(Text(T("手柄 → F13　", "Controller → F13   ") + (sources.Length == 0 ? T("未绑定", "Unbound") : string.Join(T("、", ", "), sources.Select(PadLabel))), 13, wrap: true), bind).Margin(top: 10));
        pageRoot.Children.Add(Box(bridge).Margin(bottom: 15));
        foreach (var (feature, glyph, title, hint) in new (Feature, string, string, string)[]
        {
            (Feature.BrowserTabs,"\uE8A7",T("浏览器标签页", "Browser tabs"),T("浏览器在前台时，按住 LB 再按十字键。左右切换，长按可连切。上关闭、下恢复，每次只执行一次。", "In a browser, hold LB and press left or right to cycle tabs. Up closes one tab and down reopens one.")),
            (Feature.Picker,"\uE7C4",T("系统窗口选择", "Window switcher"),T("按住 LB 并推左摇杆打开 Alt + Tab，松开确认，B 取消。轻按 LB 快速切换窗口。", "Hold LB and move the left stick to select a window. Release to confirm or press B to cancel. Tap LB to switch.")),
            (Feature.Taskbar,"\uE737",T("任务栏应用切换", "Taskbar switching"),T("按住 RB 再按十字键。左右按任务栏顺序切换应用，上下切换同一应用的窗口。四个方向均可长按。", "Hold RB and press left or right to cycle apps in taskbar order. Up and down cycle windows of the current app.")),
            (Feature.Focus,"\uE70F",T("聚焦输入框", "Focus input"),T("通过 Windows 辅助功能定位可编辑区域，排除密码框和搜索框。找不到明确目标时不会点击。", "Uses Windows accessibility to find an editor. Skips password and search fields. Never clicks an uncertain target.")),
            (Feature.Scrolling,"\uE74B",T("动态滚轮", "Variable scrolling"),T("推得越远，滚动越快。松开组合键后摇杆回中，再恢复指针移动。", "Push farther to scroll faster. Center the stick after release to resume pointer movement."))
        })
        {
            var enable = Switch(!Current.Disabled.Contains(feature), on =>
            {
                if (on) Current.Disabled.Remove(feature); else Current.Disabled.Add(feature);
                session.Apply();
            }, title);
            var panel = Stack(Split(Section(glyph, title), enable), Text(hint, 13, "Sub", wrap: true).Margin(top: 9));
            if (feature is Feature.BrowserTabs or Feature.Taskbar)
            {
                bool tabs = feature == Feature.BrowserTabs;
                var speed = tabs ? Current.TabRepeat : Current.TaskbarRepeat;
                string[] options = tabs
                    ? [T("关闭", "Off"), T("慢速 · 260 毫秒", "Slow · 260 ms"), T("标准 · 160 毫秒", "Normal · 160 ms"), T("快速 · 100 毫秒", "Fast · 100 ms")]
                    : [T("关闭", "Off"), T("慢速 · 450 毫秒", "Slow · 450 ms"), T("标准 · 300 毫秒", "Normal · 300 ms"), T("快速 · 200 毫秒", "Fast · 200 ms")];
                var choice = Choice(options, (int)speed, i =>
                {
                    if (tabs) Current.TabRepeat = (SwitchSpeed)i;
                    else Current.TaskbarRepeat = (SwitchSpeed)i;
                    session.Apply(rebuild: false);
                }, 168);
                panel.Children.Add(Option(T("长按连切", "Hold to cycle"), T("按下先切换一次，按住 450 毫秒后按所选间隔切换。", "Switch once, then repeat after 450 ms at the selected interval."), choice).Margin(top: 14));
            }
            foreach (var entry in ActionLibrary.All.Where(e => e.Output.FeatureGroup == feature))
            {
                var maps = Current.Bindings.Where(b => b.Target.Kind == entry.Output.Kind);
                foreach (var m in maps.DefaultIfEmpty(new Mapping(None, entry.Output)))
                {
                    var label = m.Source == None ? T("添加绑定", "Bind") : PadLabel(m.Source) + (m.Enabled ? "" : T("  ·  已禁用", "  ·  Disabled"));
                    var edit = Btn(label, () => Edit(m.Source, entry.Output), "Link");
                    edit.MinWidth = 118;
                    panel.Children.Add(Split(Text(entry.Title, 13), edit).Margin(top: 10));
                }
            }
            pageRoot.Children.Add(Box(panel).Margin(bottom: 15));
        }
        return pageRoot;
    }
}
