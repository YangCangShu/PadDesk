using static PadDesk.Ui;

namespace PadDesk;

internal sealed partial class MainWindow
{
    bool libraryMode;
    FrameworkElement MappingPage()
    {
        var listTab = Btn("手柄按键", () => { libraryMode = false; Rebuild(); }, libraryMode ? null : "Link");
        var libraryTab = Btn("快捷键库", () => { libraryMode = true; Rebuild(); }, libraryMode ? "Link" : null);
        var add = Btn("＋  新增绑定", () => Edit(PadKey.None, null), "Primary");
        var reset = Btn("恢复默认键位", () =>
        {
            if (!Confirm(this, "将当前方案的所有按键和增强功能恢复默认值，保留摇杆参数。")) return;
            Current.Bindings = Profile.Defaults(); Current.Disabled.Clear(); session.Apply(); Toast("已恢复默认键位");
        });
        var tools = Split(Row(listTab, libraryTab.Margin(left: 8)), Row(reset.Margin(right: 10), add));
        var content = Stack(tools.Margin(bottom: 15));
        if (libraryMode)
        {
            content.Children.Add(Box(Library(onSelect: e => Edit(PadKey.None, e.Output), maxHeight: 520)));
            return content;
        }
        var pad = new ControllerView(Current, EditControl);
        var mapGraphic = pad.Visual(260);
        var list = new StackPanel();
        var indicators = new List<(PadKey Key, Border Badge)>();
        updates.Add(s =>
        {
            pad.Update(s);
            var held = s.Active(Current);
            foreach (var (key, badge) in indicators)
            {
                bool active = (held & key) == key;
                Color(badge, Border.BackgroundProperty, active ? "Accent" : "Hover");
                if (active) ((TextBlock)badge.Child).Foreground = Brushes.White;
                else Color((TextBlock)badge.Child, TextBlock.ForegroundProperty, "Ink");
            }
        });
        var search = new TextBox { Width = 204 }.Named("搜索手柄按键或绑定动作").Tip("输入手柄按键或输出动作");
        var find = Row(Ui.Icon("\uE721", 15).Margin(right: 8), search);
        void Refill()
        {
            list.Children.Clear(); indicators.Clear();
            var source = Pad.Controls.Concat(Current.Bindings.Where(b => Pad.Count(b.Source) > 1).Select(b => b.Source));
            foreach (var key in source)
            {
                var m = Current.Find(key);
                string label = m == null ? ActionLibrary.Bound(Current, key) : ActionLibrary.Label(m.Target);
                if (!MatchText(Pad.Name(key) + " " + label, search.Text)) continue;
                var status = Pill(Pad.Name(key), "Ink", "Hover"); status.MinWidth = 48; status.Padding = new Thickness(12, 6, 12, 6);
                ((TextBlock)status.Child).HorizontalAlignment = HorizontalAlignment.Center;
                indicators.Add((key, status));
                var keybox = new ContentControl { Content = status, Width = 153, VerticalAlignment = VerticalAlignment.Center };
                var value = Row(Text(label, 13.5, m == null ? "Quiet" : "Ink"));
                if (m != null && !Current.Active(m)) value.Children.Add(Pill(m.Enabled ? "功能已关闭" : "已禁用", "Quiet", "Hover").Margin(left: 10));
                else if (m != null && Current.SwitchIntervalMs(m.Target.Kind) is > 0)
                    value.Children.Add(Pill("长按连切", "Quiet", "Hover").Margin(left: 10));
                else if (m?.Target.Repeat == true) value.Children.Add(Pill("长按重复", "Quiet", "Hover").Margin(left: 10));
                var data = Leading(Row(keybox, Ui.Icon("\uE72A", 14, "Quiet").Margin(right: 28)), value);
                var edit = Btn("修改 " + Pad.Name(key), () => EditControl(key), "Flat");
                edit.Content = data; edit.HorizontalContentAlignment = HorizontalAlignment.Stretch; edit.Padding = new Thickness(0, 6, 0, 6);
                var actions = Row();
                if (m != null)
                {
                    var enabled = Switch(m.Enabled, on =>
                    {
                        int idx = Current.Bindings.IndexOf(m);
                        if (idx >= 0) { Current.Bindings[idx] = m with { Enabled = on }; session.Apply(); }
                    }, "启用 " + Pad.Name(key));
                    actions.Children.Add(enabled.Margin(right: 14));
                }
                actions.Children.Add(IconBtn("\uE70F", "编辑 " + Pad.Name(key), () => EditControl(key)));
                var delete = IconBtn("\uE74D", "移除 " + Pad.Name(key), () =>
                {
                    if (m == null || !Confirm(this, $"移除 {Pad.Name(key)} 的绑定「{label}」？")) return;
                    Current.Bindings.Remove(m); session.Apply();
                });
                if (m == null) delete.Visibility = Visibility.Hidden;
                actions.Children.Add(delete);
                if (list.Children.Count != 0) list.Children.Add(Line(3));
                list.Children.Add(Split(edit, actions));
            }
            if (list.Children.Count == 0) list.Children.Add(Text("没有匹配的绑定。", 13, "Sub").Margin(top: 14, bottom: 14));
            if (IsVisible) Refresh(true);
        }
        search.TextChanged += (_, _) => Refill(); Refill();
        content.Children.Add(Box(mapGraphic, "Panel", 14, 12).Margin(bottom: 15));
        content.Children.Add(Box(Stack(Split(Section("\uE8FD", "绑定列表"), find), Line(), list)));
        return content;
    }
    static bool MatchText(string haystack, string term)
    {
        static string Normalize(string text) => text.Replace(" ", "").Replace("＋", "+");
        return Normalize(haystack).Contains(Normalize(term), StringComparison.OrdinalIgnoreCase);
    }

    internal static FrameworkElement Library(Action<ActionEntry> onSelect, double maxHeight, Output? initial = null)
    {
        var category = new[] { "全部分类", "键盘", "鼠标", "编辑", "导航", "系统", "媒体", "增强" };
        var search = new TextBox { MinWidth = 125 }.Named("搜索快捷键或功能").Tip("输入 Ctrl+C、截图、前进或其他名称");
        var items = new StackPanel();
        var scroller = Scroll(items);
        if (maxHeight > 0) scroller.MaxHeight = maxHeight;
        int current = 0;
        var picker = Choice(category, 0, i => { current = i; Refill(); }, 116).Named("动作分类");
        void Refill()
        {
            items.Children.Clear();
            foreach (var entry in ActionLibrary.All)
            {
                if (current > 0 && category[current] != entry.Category) continue;
                if (!MatchText(entry.Title + " " + entry.Shortcut + " " + entry.Category, search.Text)) continue;
                var b = Btn(entry.ToString(), () => onSelect(entry), "Flat");
                var caption = Row(Pill(entry.Category, "Sub", "Hover").Margin(right: 12), Text(entry.Title, 13.5));
                b.Content = Split(caption, entry.Shortcut == entry.Title ? Ui.Icon("\uE76C", 12, "Quiet") : Text(entry.Shortcut, 13, "AccentText", FontWeights.Medium));
                b.Padding = new Thickness(9, 6, 12, 6); b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                if (initial?.SameAs(entry.Output) == true) Color(b, BackgroundProperty, "Tint");
                items.Children.Add(b);
            }
            if (items.Children.Count == 0) items.Children.Add(Text("没有找到动作。可以直接录制键盘组合。", 13, "Quiet").Margin(top: 12));
            scroller.ScrollToTop();
        }
        search.TextChanged += (_, _) => Refill();
        Refill();
        var surface = new DockPanel();
        var controls = Split(Leading(Row(Ui.Icon("\uE721", 15).Margin(right: 8), Text("搜索", 13, "Sub").Margin(right: 10)), search), picker.Margin(left: 10)).Margin(bottom: 12);
        DockPanel.SetDock(controls, Dock.Top); surface.Children.Add(controls); surface.Children.Add(scroller);
        return surface;
    }
    void EditControl(PadKey key) => Edit(key, Current.Find(key)?.Target);
    void Edit(PadKey source, Output? initial)
    {
        using var suspend = session.Pause();
        var dialog = new BindingDialog(this, session, source, initial);
        if (dialog.ShowDialog() == true)
        {
            session.Apply();
            Toast("绑定已保存   ·   " + dialog.Summary);
        }
    }
}
