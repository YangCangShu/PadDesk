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
                Toast(on ? "已开启当前账户登录后自启动" : "已关闭开机自启动");
            }
            catch (Exception e) { Log.Error("写入启动项失败", e); Inform(this, e.Message); Rebuild(); }
        }, "开机自动启动");
        var startup = Group("\uE7E8", "启动与后台",
            Option("开机自动启动", "登录当前 Windows 账户后启动 PadDesk。", start),
            Toggle("自启时静默运行", "开机启动后仅显示托盘图标。", Prefs.QuietStartup, v => Prefs.QuietStartup = v),
            Toggle("手动启动时显示主窗口", null, Prefs.ShowManualStart, v => Prefs.ShowManualStart = v),
            Toggle("系统托盘常驻", "关闭后始终显示窗口，关闭窗口将退出程序。", Prefs.Tray, v => Prefs.Tray = v, true),
            Toggle("关闭窗口时最小化至托盘", "仅在开启托盘常驻时生效。", Prefs.CloseToTray, v => Prefs.CloseToTray = v),
            Toggle("记住映射总开关", "关闭此选项后，每次启动默认启用映射。", Prefs.RememberEnabled, v => Prefs.RememberEnabled = v));
        var device = Group("\uE7FC", "连接与通知",
            Toggle("自动检测与断线重连", "关闭后仍会在启动时检测一次。也可在控制台手动重新检测。", Prefs.AutoReconnect, v => Prefs.AutoReconnect = v, true, true),
            Toggle("手柄连接与断开通知", null, Prefs.ConnectionNotice, v => Prefs.ConnectionNotice = v),
            Toggle("低电量提醒", "电量进入低或极低档时提醒一次。", Prefs.LowBatteryNotice, v => Prefs.LowBatteryNotice = v),
            Toggle("托盘显示电量与连接状态", null, Prefs.TrayDetails, v => Prefs.TrayDetails = v, true));
        var looks = Group("\uE790", "外观与窗口",
            Option("主题", null, Choice(["跟随系统", "浅色", "深色"], (int)Prefs.Theme, i =>
            {
                Prefs.Theme = (ThemeMode)i; Palette.Apply(Prefs.Theme); session.Apply(false);
            })),
            Toggle("窗口置顶", null, Prefs.AlwaysOnTop, v => { Prefs.AlwaysOnTop = v; Topmost = v; }),
            Toggle("记住窗口大小和位置", null, Prefs.RememberBounds, v => { Prefs.RememberBounds = v; if (!v) Prefs.Placement = null; }));
        var profile = Group("\uE8B7", "方案管理",
            Option("当前方案", "每套方案独立保存键位、摇杆参数和增强功能。", ProfileSelector(220)),
            Option("管理方案", "新建使用默认键位，复制保留当前自定义设置。",
                Row(Btn("新建", () => AddProfile(false)), Btn("复制", () => AddProfile(true)).Margin(left: 8),
                    Btn("重命名", RenameProfile).Margin(left: 8), Btn("删除", DeleteProfile).Margin(left: 8))),
            Option("共享方案", "使用 JSON 文件导入、导出，不包含系统设置。",
                Row(Btn("导入", ImportProfile), Btn("导出", ExportProfile, "Link").Margin(left: 8))));
        var misc = Group("\uE946", "维护",
            Toggle("详细诊断日志", "默认只记录错误，开启后增加启动和连接事件。日志不记录按键或输入内容。", Prefs.VerboseLog, v => Prefs.VerboseLog = v),
            Option("本地配置与日志", Log.DirectoryName, Btn("打开目录", () =>
            {
                try
                {
                    Directory.CreateDirectory(Log.DirectoryName); System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(Log.DirectoryName) { UseShellExecute = true });
                }
                catch (Exception e) { Inform(this, e.Message); }
            })),
            Option("恢复初始设置", "清除所有自定义方案，恢复出厂键位与常规选项。", Btn("恢复默认设置", () =>
            {
                if (!Confirm(this, "此操作会移除所有自定义方案、关闭本程序的开机自启并恢复默认设置。是否继续？", "恢复默认设置")) return;
                try { session.Defaults(); Toast("已恢复默认设置"); } catch (Exception e) { Inform(this, e.Message); }
            })));
        var version = typeof(App).Assembly.GetName().Version?.ToString(3);
        return Stack(profile, startup, device, looks, misc, Text($"PadDesk  {version}    ·    Windows x64    ·    本地运行", 12, "Quiet").Margin(bottom: 12));
    }
    void AddProfile(bool clone)
    {
        if (Settings.Profiles.Count >= 64) { Inform(this, "最多保存 64 套方案。"); return; }
        string? name = AskName(this, clone ? "复制当前方案" : "新建方案", Settings.UniqueName(clone ? Current.Name + " 副本" : "新方案"));
        if (name == null) return;
        if (Settings.Profiles.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) { Inform(this, "已存在同名方案。"); return; }
        var p = clone ? SettingsStore.Clone(Current) : new Profile();
        p.Name = name;
        Settings.Profiles.Add(p); session.SwitchProfile(Settings.Profiles.Count - 1); Toast("已切换到 " + name);
    }
    void RenameProfile()
    {
        string? name = AskName(this, "重命名方案", Current.Name);
        if (name == null || name == Current.Name) return;
        if (Settings.Profiles.Any(p => p != Current && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) { Inform(this, "已存在同名方案。"); return; }
        Current.Name = name; session.Apply(false);
    }
    void DeleteProfile()
    {
        if (Settings.Profiles.Count == 1) { Inform(this, "至少保留一套方案。"); return; }
        if (!Confirm(this, $"删除「{Current.Name}」的全部设置？", "删除方案")) return;
        Settings.Profiles.RemoveAt(Settings.Selected);
        Settings.Selected = Math.Max(0, Settings.Selected - 1); session.Apply(); Toast("方案已删除");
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
            SettingsStore.Export(dialog.FileName, Current); Toast("已导出当前方案");
        }
        catch (Exception ex) { Inform(this, "导出失败\n" + ex.Message); }
    }
    void ImportProfile()
    {
        if (Settings.Profiles.Count >= 64) { Inform(this, "最多保存 64 套方案。"); return; }
        var dialog = new OpenFileDialog { Filter = "PadDesk 方案 (*.json)|*.json", Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var p = SettingsStore.Import(dialog.FileName);
            p.Name = Settings.UniqueName(p.Name);
            Settings.Profiles.Add(p); session.SwitchProfile(Settings.Profiles.Count - 1); Toast("已导入并切换到 " + p.Name);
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
        }, "SayIt 兼容");
        var f13 = Output.Key(SayItKeys.F13);
        var sources = Current.Bindings.Where(b => Current.Active(b) && b.Target.SameAs(f13))
            .Select(b => b.Source).ToArray();
        var bind = Btn(sources.Length == 0 ? "绑定 F13" : "修改绑定", () => Edit(sources.FirstOrDefault(), f13), "Link");
        bind.MinWidth = 118;
        var state = Text("", 12, "Sub");
        updates.Add(s => state.Text = !Prefs.SayItCompatibility ? "未开启" : !Prefs.Enabled || s.Paused
            ? "已暂停" : session.SayItActive ? "右 Alt → F13 已就绪" : "等待 SayIt");
        var bridge = Stack(Split(Section("\uE720", "SayIt 兼容"), Row(state.Margin(right: 12), sayIt)),
            Text("在 SayIt 中将说话快捷键设为 F13。开启后，SayIt 运行时单独按实体右 Alt 也会发送 F13，支持长按。", 13, "Sub", wrap: true).Margin(top: 9),
            Text("此开关适用于所有方案。关闭仅停止键盘转发，手柄的 F13 绑定独立生效。", 13, "Sub", wrap: true).Margin(top: 5),
            Split(Text("手柄 → F13　" + (sources.Length == 0 ? "未绑定" : string.Join("、", sources.Select(Pad.Name))), 13, wrap: true), bind).Margin(top: 10));
        pageRoot.Children.Add(Box(bridge).Margin(bottom: 15));
        foreach (var (feature, glyph, title, hint) in new (Feature, string, string, string)[]
        {
            (Feature.BrowserTabs,"\uE8A7","浏览器标签页","浏览器在前台时，按住 LB 再按十字键。左右切换，长按可连切。上关闭、下恢复，每次只执行一次。"),
            (Feature.Picker,"\uE7C4","系统窗口选择","按住 LB 并推左摇杆打开 Alt + Tab，松开确认，B 取消。轻按 LB 快速切换窗口。"),
            (Feature.Taskbar,"\uE737","任务栏应用切换","按住 RB 再按十字键。左右按任务栏顺序切换应用，上下切换同一应用的窗口。四个方向均可长按。"),
            (Feature.Focus,"\uE70F","聚焦输入框","通过 Windows 辅助功能定位可编辑区域，排除密码框和搜索框。找不到明确目标时不会点击。"),
            (Feature.Scrolling,"\uE74B","动态滚轮","推得越远，滚动越快。松开组合键后摇杆回中，再恢复指针移动。")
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
                    ? ["关闭", "慢速 · 260 毫秒", "标准 · 160 毫秒", "快速 · 100 毫秒"]
                    : ["关闭", "慢速 · 450 毫秒", "标准 · 300 毫秒", "快速 · 200 毫秒"];
                var choice = Choice(options, (int)speed, i =>
                {
                    if (tabs) Current.TabRepeat = (SwitchSpeed)i;
                    else Current.TaskbarRepeat = (SwitchSpeed)i;
                    session.Apply(rebuild: false);
                }, 168);
                panel.Children.Add(Option("长按连切", "按下先切换一次，按住 450 毫秒后按所选间隔切换。", choice).Margin(top: 14));
            }
            foreach (var entry in ActionLibrary.All.Where(e => e.Output.FeatureGroup == feature))
            {
                var maps = Current.Bindings.Where(b => b.Target.Kind == entry.Output.Kind);
                foreach (var m in maps.DefaultIfEmpty(new Mapping(None, entry.Output)))
                {
                    var label = m.Source == None ? "添加绑定" : Pad.Name(m.Source) + (m.Enabled ? "" : "  ·  已禁用");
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
