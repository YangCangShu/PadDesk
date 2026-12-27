using System.Windows.Input;

namespace PadDesk;

internal sealed record ActionEntry(string Category, string Title, Output Output)
{
    public string Shortcut => ActionLibrary.Label(Output);
    public override string ToString() => Title == Shortcut ? Title : Title + "   ·   " + Shortcut;
}

internal static class ActionLibrary
{
    public static string KeyName(int vk) => vk switch
    {
        0x08 => "Backspace",
        0x09 => "Tab",
        0x0D => "Enter",
        0x10 or 0xA0 or 0xA1 => "Shift",
        0x11 or 0xA2 or 0xA3 => "Ctrl",
        0x12 => "Alt",
        0xA4 => Ui.T("左 Alt", "Left Alt"),
        0xA5 => Ui.T("右 Alt", "Right Alt"),
        0x1B => "Esc",
        0x20 => "Space",
        0x21 => "Page Up",
        0x22 => "Page Down",
        0x25 => "←",
        0x26 => "↑",
        0x27 => "→",
        0x28 => "↓",
        0x2C => "Print Screen",
        0x2E => "Delete",
        0x5B or 0x5C => "Win",
        0xA6 => Ui.T("浏览器后退", "Browser back"),
        0xA7 => Ui.T("浏览器前进", "Browser forward"),
        0xAD => Ui.T("静音", "Mute"),
        0xAE => Ui.T("音量降低", "Volume down"),
        0xAF => Ui.T("音量提高", "Volume up"),
        0xB0 => Ui.T("下一首", "Next track"),
        0xB1 => Ui.T("上一首", "Previous track"),
        0xB2 => Ui.T("停止播放", "Stop"),
        0xB3 => Ui.T("播放 / 暂停", "Play / Pause"),
        >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        0xBA => ";",
        0xBB => "=",
        0xBC => ",",
        0xBD => "-",
        0xBE => ".",
        0xBF => "/",
        0xC0 => "~",
        0xDB => "[",
        0xDC => "\\",
        0xDD => "]",
        0xDE => "'",
        _ => KeyInterop.KeyFromVirtualKey(vk) is Key.None ? $"VK {vk:X2}" : KeyInterop.KeyFromVirtualKey(vk).ToString()
    };
    public static string Label(Output o) => o.Kind switch
    {
        ActionKind.Keys => string.Join(" + ", o.Keys.Select(KeyName)),
        ActionKind.Mouse => (MouseKey)o.Value switch
        {
            MouseKey.Left => Ui.T("鼠标左键", "Left click"),
            MouseKey.Right => Ui.T("鼠标右键", "Right click"),
            MouseKey.Middle => Ui.T("鼠标中键", "Middle click"),
            MouseKey.Back => Ui.T("后退", "Back"),
            _ => Ui.T("前进", "Forward")
        },
        ActionKind.Wheel => o.Value > 0 ? Ui.T("向上滚动", "Scroll up") : Ui.T("向下滚动", "Scroll down"),
        ActionKind.HorizontalWheel => o.Value > 0 ? Ui.T("向右滚动", "Scroll right") : Ui.T("向左滚动", "Scroll left"),
        ActionKind.Pointer => Ui.T("移动鼠标", "Move pointer"),
        ActionKind.Scroll => Ui.T("动态滚轮", "Scroll"),
        ActionKind.WindowPicker => Ui.T("窗口选择", "Switch window"),
        ActionKind.FocusEditor => Ui.T("聚焦输入框", "Focus input"),
        ActionKind.PreviousApp => Ui.T("上一个应用", "Previous app"),
        ActionKind.NextApp => Ui.T("下一个应用", "Next app"),
        ActionKind.PreviousWindow => Ui.T("上一个同组窗口", "Previous app window"),
        ActionKind.NextWindow => Ui.T("下一个同组窗口", "Next app window"),
        ActionKind.PreviousTab => Ui.T("上一个浏览器标签页", "Previous browser tab"),
        ActionKind.NextTab => Ui.T("下一个浏览器标签页", "Next browser tab"),
        ActionKind.CloseTab => Ui.T("关闭当前标签页", "Close current tab"),
        ActionKind.ReopenTab => Ui.T("恢复刚关闭的标签页", "Reopen last tab"),
        _ => Ui.T("未绑定", "Unbound")
    };
    public static string Bound(Profile profile, PadKey key)
    {
        var m = profile.Find(key);
        if (m == null) return profile.Bindings.Any(b => profile.Active(b) && (b.Source & key) != 0) ? Ui.T("组合操作", "Combo") : Ui.T("未绑定", "Unbound");
        if (!profile.Active(m)) return Ui.T("已禁用", "Disabled");
        if (m.Target.Kind == ActionKind.Pointer)
        {
            if (profile.Left.Speed == profile.Right.Speed) return Ui.T("移动鼠标", "Move pointer");
            return (key == PadKey.LeftStick) == (profile.Left.Speed < profile.Right.Speed) ? Ui.T("精细移动", "Precision") : Ui.T("快速移动", "Fast pointer");
        }
        return Label(m.Target);
    }
    static List<ActionEntry>? english, chinese;
    public static List<ActionEntry> All => Ui.English ? (english ??= Build()) : (chinese ??= Build());

    static List<ActionEntry> Build()
    {
        var entries = new List<ActionEntry>();
        void Add(string cat, string label, Output o) => entries.Add(new(cat, label == "" ? Label(o) : label, o));
        void Key(string cat, string label, params int[] vks) => Add(cat, label, Output.Key(vks));
        string key = Ui.T("键盘", "Keyboard"), mouse = Ui.T("鼠标", "Mouse"), edit = Ui.T("编辑", "Editing"), sys = Ui.T("系统", "System"), special = Ui.T("增强", "Features"), media = Ui.T("媒体", "Media"), nav = Ui.T("导航", "Navigation");
        foreach (int vk in new[] { 13, 27, 32, 8, 9, 46, 36, 35, 33, 34, 37, 38, 39, 40, 45, 44, 20, 16, 17, 18, 0xA4, 0xA5, 91 }) Key(key, "", vk);
        foreach (var m in Enum.GetValues<MouseKey>()) Add(mouse, "", Output.Mouse(m));
        foreach (int i in new[] { 1, -1 }) { Add(mouse, "", Output.Wheel(i)); Add(mouse, "", Output.Wheel(i, true)); }
        Add(mouse, "", Output.System(ActionKind.Pointer));
        foreach (var action in Enum.GetValues<ActionKind>().Select(Output.System))
            if (action.FeatureGroup != null) Add(special, "", action);
        Key(sys, Ui.T("切换全屏", "Toggle fullscreen"), 18, 13); Key(sys, Ui.T("关闭窗口", "Close window"), 18, 115); Key(sys, Ui.T("切换窗口", "Switch window"), 18, 9);
        Key(sys, Ui.T("显示桌面", "Show desktop"), 91, 68); Key(sys, Ui.T("文件资源管理器", "File Explorer"), 91, 69); Key(sys, Ui.T("系统截图", "Screenshot"), 91, 16, 83);
        Key(sys, Ui.T("系统设置", "Settings"), 91, 73); Key(sys, Ui.T("剪贴板历史", "Clipboard history"), 91, 86); Key(sys, Ui.T("任务视图", "Task view"), 91, 9); Key(sys, Ui.T("任务管理器", "Task Manager"), 17, 16, 27);
        foreach (var (name, c) in new (string, int)[]{(Ui.T("复制", "Copy"),'C'),(Ui.T("粘贴", "Paste"),'V'),(Ui.T("剪切", "Cut"),'X'),(Ui.T("撤销", "Undo"),'Z'),(Ui.T("重做", "Redo"),'Y'),
            (Ui.T("全选", "Select all"),'A'),(Ui.T("查找", "Find"),'F'),(Ui.T("保存", "Save"),'S'),(Ui.T("打开", "Open"),'O'),(Ui.T("新建", "New"),'N'),(Ui.T("新建标签页", "New tab"),'T'),(Ui.T("关闭标签页", "Close tab"),'W')}) Key(edit, name, 17, c);
        Key(nav, Ui.T("后退", "Back"), 18, 37); Key(nav, Ui.T("前进", "Forward"), 18, 39); Key(nav, Ui.T("上一层文件夹", "Parent folder"), 18, 38); Key(nav, Ui.T("浏览器后退", "Browser back"), 166);
        Key(nav, Ui.T("浏览器前进", "Browser forward"), 167); Key(nav, Ui.T("刷新", "Refresh"), 116); Key(nav, Ui.T("切换标签页", "Next tab"), 17, 9); Key(nav, Ui.T("恢复关闭的标签页", "Reopen closed tab"), 17, 16, 84);
        foreach (int i in new[] { 173, 174, 175, 176, 177, 178, 179 })
            Add(media, "", Output.Key(i) with { Repeat = i is 174 or 175 });
        foreach (int vk in Enumerable.Range(112, 24).Concat(Enumerable.Range(65, 26)).Concat(Enumerable.Range(48, 10)))
            Key(key, "", vk);
        return entries;
    }
}
