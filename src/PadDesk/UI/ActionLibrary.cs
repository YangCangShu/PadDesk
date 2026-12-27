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
        0xA4 => "左 Alt",
        0xA5 => "右 Alt",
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
        0xA6 => "浏览器后退",
        0xA7 => "浏览器前进",
        0xAD => "静音",
        0xAE => "音量降低",
        0xAF => "音量提高",
        0xB0 => "下一首",
        0xB1 => "上一首",
        0xB2 => "停止播放",
        0xB3 => "播放 / 暂停",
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
            MouseKey.Left => "鼠标左键",
            MouseKey.Right => "鼠标右键",
            MouseKey.Middle => "鼠标中键",
            MouseKey.Back => "后退",
            _ => "前进"
        },
        ActionKind.Wheel => o.Value > 0 ? "向上滚动" : "向下滚动",
        ActionKind.HorizontalWheel => o.Value > 0 ? "向右滚动" : "向左滚动",
        ActionKind.Pointer => "移动鼠标",
        ActionKind.Scroll => "动态滚轮",
        ActionKind.WindowPicker => "窗口选择",
        ActionKind.FocusEditor => "聚焦输入框",
        ActionKind.PreviousApp => "上一个应用",
        ActionKind.NextApp => "下一个应用",
        ActionKind.PreviousWindow => "上一个同组窗口",
        ActionKind.NextWindow => "下一个同组窗口",
        ActionKind.PreviousTab => "上一个浏览器标签页",
        ActionKind.NextTab => "下一个浏览器标签页",
        ActionKind.CloseTab => "关闭当前标签页",
        ActionKind.ReopenTab => "恢复刚关闭的标签页",
        _ => "未绑定"
    };
    public static string Bound(Profile profile, PadKey key)
    {
        var m = profile.Find(key);
        if (m == null) return profile.Bindings.Any(b => profile.Active(b) && (b.Source & key) != 0) ? "组合操作" : "未绑定";
        if (!profile.Active(m)) return "已禁用";
        if (m.Target.Kind == ActionKind.Pointer)
        {
            if (profile.Left.Speed == profile.Right.Speed) return "移动鼠标";
            return (key == PadKey.LeftStick) == (profile.Left.Speed < profile.Right.Speed) ? "精细移动" : "快速移动";
        }
        return Label(m.Target);
    }
    public static readonly List<ActionEntry> All = Build();

    static List<ActionEntry> Build()
    {
        var entries = new List<ActionEntry>();
        void Add(string cat, string label, Output o) => entries.Add(new(cat, label == "" ? Label(o) : label, o));
        void Key(string cat, string label, params int[] vks) => Add(cat, label, Output.Key(vks));
        const string key = "键盘", mouse = "鼠标", edit = "编辑", sys = "系统", special = "增强", media = "媒体", nav = "导航";
        foreach (int vk in new[] { 13, 27, 32, 8, 9, 46, 36, 35, 33, 34, 37, 38, 39, 40, 45, 44, 20, 16, 17, 18, 0xA4, 0xA5, 91 }) Key(key, "", vk);
        foreach (var m in Enum.GetValues<MouseKey>()) Add(mouse, "", Output.Mouse(m));
        foreach (int i in new[] { 1, -1 }) { Add(mouse, "", Output.Wheel(i)); Add(mouse, "", Output.Wheel(i, true)); }
        Add(mouse, "", Output.System(ActionKind.Pointer));
        foreach (var action in Enum.GetValues<ActionKind>().Select(Output.System))
            if (action.FeatureGroup != null) Add(special, "", action);
        Key(sys, "切换全屏", 18, 13); Key(sys, "关闭窗口", 18, 115); Key(sys, "切换窗口", 18, 9);
        Key(sys, "显示桌面", 91, 68); Key(sys, "文件资源管理器", 91, 69); Key(sys, "系统截图", 91, 16, 83);
        Key(sys, "系统设置", 91, 73); Key(sys, "剪贴板历史", 91, 86); Key(sys, "任务视图", 91, 9); Key(sys, "任务管理器", 17, 16, 27);
        foreach (var (name, c) in new (string, int)[]{("复制",'C'),("粘贴",'V'),("剪切",'X'),("撤销",'Z'),("重做",'Y'),
            ("全选",'A'),("查找",'F'),("保存",'S'),("打开",'O'),("新建",'N'),("新建标签页",'T'),("关闭标签页",'W')}) Key(edit, name, 17, c);
        Key(nav, "后退", 18, 37); Key(nav, "前进", 18, 39); Key(nav, "上一层文件夹", 18, 38); Key(nav, "浏览器后退", 166);
        Key(nav, "浏览器前进", 167); Key(nav, "刷新", 116); Key(nav, "切换标签页", 17, 9); Key(nav, "恢复关闭的标签页", 17, 16, 84);
        foreach (int i in new[] { 173, 174, 175, 176, 177, 178, 179 })
            Add(media, "", Output.Key(i) with { Repeat = i is 174 or 175 });
        foreach (int vk in Enumerable.Range(112, 24).Concat(Enumerable.Range(65, 26)).Concat(Enumerable.Range(48, 10)))
            Key(key, "", vk);
        return entries;
    }
}
