using System.Windows.Input;
using System.Windows.Threading;
using static PadDesk.Ui;

namespace PadDesk;

internal sealed class BindingDialog : Window
{
    readonly DeskSession session;
    readonly Profile profile;
    readonly PadKey original;
    readonly ComboBox first, second;
    readonly Button padButton, keyButton, submit;
    readonly TextBlock preview = Text("", 16, "AccentText", FontWeights.SemiBold);
    readonly TextBlock hint = Text("", 12.5, "Sub", wrap: true);
    readonly CheckBox repeat;
    readonly TextBlock repeatLabel = Text("长按重复", 12, "Sub");
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    readonly PadKey[] choices = [PadKey.None, .. Pad.Controls];
    readonly HashSet<int> keyDown = [];
    readonly List<int> keys = [];
    Output? target;
    PadKey collected;
    enum Recorder { None, Gamepad, Keyboard }
    Recorder recording;
    bool armed, syncing;
    long started;
    public string Summary { get; private set; } = "";
    PadKey Source => choices[Math.Max(first.SelectedIndex, 0)] | choices[Math.Max(second.SelectedIndex, 0)];

    public BindingDialog(Window owner, DeskSession session, PadKey source, Output? output)
    {
        this.session = session; profile = session.Settings.Current; original = source; target = output;
        var title = source == PadKey.None ? "新增按键绑定" : "修改按键绑定";
        DialogStyle(this, owner, title, 678, 762);
        MinWidth = Math.Min(Width, 620);
        var top = Labels(title, "编辑期间暂停映射。手柄输入和目标动作可按任意顺序设置。", 22);
        ComboBox PadSelector(string empty, string label) =>
            Choice(choices.Select(k => k == PadKey.None ? empty : Pad.Name(k)).ToArray(), 0,
                _ => { if (!syncing) Record(Recorder.None); }, 127).Named(label);
        first = PadSelector("未选择", "手柄按键一");
        second = PadSelector("无组合键", "手柄按键二");
        SetSource(source);
        padButton = Btn("录制手柄", () => Record(Recorder.Gamepad), "Link");
        keyButton = Btn("录制键盘", () => Record(Recorder.Keyboard), "Link");
        padButton.MinWidth = 110; keyButton.MinWidth = 110;
        repeat = Switch(output?.Repeat ?? false, _ => Refresh(), "长按重复");
        var entry = Stack(Split(Section("\uE7FC", "手柄输入"), padButton),
            Row(first, Text("＋", 14, "Quiet").Margin(12, 0, 12), second).Margin(top: 9),
            Line(13), Split(Section("\uE765", "目标动作"), Row(Btn("手动组合", ManualKeys).Margin(right: 8), keyButton)),
            Split(preview, Row(repeatLabel.Margin(right: 8), repeat)).Margin(top: 9));
        var library = MainWindow.Library(e => SelectTarget(e.Output), 0, output);
        var cancel = Btn("取消", Close);
        submit = Btn("保存绑定", Save, "Primary");
        var footer = Split(hint.Margin(right: 10), Row(cancel, submit.Margin(left: 9)));
        footer.MinHeight = 44;
        var page = new DockPanel().Margin(24, 21, 24, 17);
        var header = Stack(top, Box(entry, "Panel", 12, 16).Margin(top: 15, bottom: 12));
        DockPanel.SetDock(header, Dock.Top); page.Children.Add(header);
        DockPanel.SetDock(footer, Dock.Bottom); page.Children.Add(footer.Margin(top: 13));
        page.Children.Add(Box(library, "Panel", 12, 14)); Content = page;

        timer.Tick += (_, _) => Tick();
        PreviewKeyDown += KeyPressed; PreviewKeyUp += KeyReleased;
        Deactivated += (_, _) => { if (recording != Recorder.None) Record(Recorder.None); };
        Closed += (_, _) => timer.Stop();
        if (source == PadKey.None && output != null) Loaded += (_, _) => Record(Recorder.Gamepad);
        Refresh();
    }
    void SetSource(PadKey key)
    {
        syncing = true;
        var parts = Pad.Parts(key).ToArray();
        first.SelectedIndex = Array.IndexOf(choices, parts.ElementAtOrDefault(0));
        second.SelectedIndex = Array.IndexOf(choices, parts.ElementAtOrDefault(1));
        syncing = false;
    }
    void SelectTarget(Output action)
    {
        target = action;
        repeat.IsChecked = action.Repeat;
        Record(Recorder.None);
    }

    void Record(Recorder mode)
    {
        recording = recording == mode ? Recorder.None : mode;
        padButton.Content = recording == Recorder.Gamepad ? "停止录制" : "录制手柄";
        keyButton.Content = recording == Recorder.Keyboard ? "停止录制" : "录制键盘";
        keys.Clear();
        keyDown.Clear();
        collected = 0;
        armed = false;
        started = Environment.TickCount64;
        timer.IsEnabled = recording != Recorder.None;
        if (recording == Recorder.Keyboard) keyButton.Focus();
        Refresh();
    }
    void ManualKeys()
    {
        Record(Recorder.None);
        var dialog = new Window();
        DialogStyle(dialog, this, "手动组合快捷键", 530, 332);
        dialog.ResizeMode = ResizeMode.NoResize;
        var mods = new[] { 17, 16, 91 };
        int[][] altChoices = [[], [18], [0xA4], [0xA5], [0xA4, 0xA5]];
        int alt = Array.FindLastIndex(altChoices, choice => choice.All(vk => target?.Keys.Contains(vk) == true));
        var modifiers = new Dictionary<int, CheckBox>();
        var bar = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = 4 };
        var result = Text("", 15, "AccentText", FontWeights.SemiBold);
        var accept = Btn("选用快捷键", () => dialog.DialogResult = true, "Primary");
        var available = Enumerable.Range(65, 26).Concat(Enumerable.Range(48, 10)).Concat(Enumerable.Range(112, 24))
            .Concat(new[] { 13, 8, 9, 27, 32, 33, 34, 35, 36, 37, 38, 39, 40, 44, 45, 46, 19, 20, 93, 144, 145 })
            .Concat(Enumerable.Range(96, 16)).Concat(Enumerable.Range(166, 14))
            .Concat(new[] { 186, 187, 188, 189, 190, 191, 192, 219, 220, 221, 222, 0 }).ToArray();
        int selected = target?.Kind == ActionKind.Keys ? Array.IndexOf(available, target.Keys.LastOrDefault(k => !IsModifier(k))) : 0;
        var main = Choice(available.Select(vk => vk == 0 ? "无主键" : ActionLibrary.KeyName(vk)).ToArray(),
            Math.Max(0, selected), i => { selected = i; UpdatePreview(); }, 148).Named("主键");
        selected = main.SelectedIndex;
        foreach (int mod in mods)
        {
            var item = Switch(target?.Keys.Contains(mod) == true, _ => UpdatePreview(), ActionLibrary.KeyName(mod));
            modifiers[mod] = item; bar.Children.Add(Row(Text(ActionLibrary.KeyName(mod), 13, "Sub").Margin(right: 7), item));
        }
        bar.Children.Add(Choice(["无 Alt", "Alt", "左 Alt", "右 Alt", "左右 Alt"], alt,
            i => { alt = i; UpdatePreview(); }, 108).Named("Alt 键"));
        Output Combination()
        {
            var chord = mods.Where(m => modifiers[m].IsChecked == true).ToList();
            chord.InsertRange(modifiers[17].IsChecked == true ? 1 : 0, altChoices[alt]);
            if (available[selected] != 0) chord.Add(available[selected]);
            return Output.Key(chord.ToArray());
        }
        void UpdatePreview()
        {
            var action = Combination();
            accept.IsEnabled = action.Keys.Length > 0;
            result.Text = accept.IsEnabled ? ActionLibrary.Label(action) : "请选择至少一个按键";
        }
        UpdatePreview();
        var cancel = Btn("取消", dialog.Close); cancel.IsCancel = true;
        var controls = Row(cancel, accept.Margin(left: 10));
        controls.HorizontalAlignment = HorizontalAlignment.Right;
        dialog.Content = Stack(Labels("手动组合", "适合 QQ、微信截图等已注册的全局快捷键，设置时不会触发目标软件。", 17),
            bar.Margin(top: 20, bottom: 18), Split(result, main), Line(17), controls).Margin(24, 22, 24, 16);
        if (dialog.ShowDialog() == true) SelectTarget(Combination());
    }
    void Tick()
    {
        if (Environment.TickCount64 - started > 20000) { Record(Recorder.None); hint.Text = "录制超时。可重试或从列表选择。"; return; }
        if (recording != Recorder.Gamepad) return;
        var s = session.Status;
        if (!s.Connected) { hint.Text = "等待手柄连接，也可直接使用下拉列表。"; return; }
        var bits = s.Buttons;
        if (s.Frame.Left.Length() > .72f) bits |= PadKey.LeftStick;
        if (s.Frame.Right.Length() > .72f) bits |= PadKey.RightStick;
        if (!armed)
        {
            if (bits == 0) armed = true;
            hint.Text = armed ? "按下手柄按键或同时按两个键，然后松开。" : "请先松开按键并让摇杆回中。";
            return;
        }
        if (bits != 0)
        {
            if (Pad.Count(bits) >= Pad.Count(collected)) collected = bits;
            hint.Text = "正在录制   " + Pad.Name(collected);
        }
        else if (collected != 0)
        {
            var code = collected;
            if (Pad.Valid(code)) SetSource(code);
            Record(Recorder.None);
            if (!Pad.Valid(code)) hint.Text = "请录制一个按键，或最多两个不同的组合按键。";
        }
    }
    static int Virtual(KeyEventArgs e) =>
        VirtualKey(e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key);

    internal static int VirtualKey(Key k) => k switch
    {
        Key.LeftAlt => 0xA4,
        Key.RightAlt => 0xA5,
        Key.LeftShift or Key.RightShift => 16,
        Key.LeftCtrl or Key.RightCtrl => 17,
        Key.RWin => 0x5B,
        _ => KeyInterop.VirtualKeyFromKey(k)
    };
    static bool IsModifier(int vk) => vk is 16 or 17 or 18 or 91 or 0xA4 or 0xA5;
    internal static Output Recorded(IEnumerable<int> keys) =>
        Output.Key(keys.OrderByDescending(IsModifier).ToArray());
    void KeyPressed(object sender, KeyEventArgs e)
    {
        if (recording != Recorder.Keyboard)
        {
            if (e.Key == Key.Escape) { if (recording == Recorder.Gamepad) { Record(Recorder.None); } else Close(); e.Handled = true; }
            return;
        }
        e.Handled = true;
        int vk = Virtual(e);
        if (vk is < 8 or > 254 || e.IsRepeat) return;
        keyDown.Add(vk);
        if (!keys.Contains(vk) && keys.Count < 8) keys.Add(vk);
        preview.Text = string.Join(" + ", keys.Select(ActionLibrary.KeyName));
        hint.Text = "松开所有按键后结束录制。";
    }
    void KeyReleased(object sender, KeyEventArgs e)
    {
        if (recording != Recorder.Keyboard) return;
        e.Handled = true;
        keyDown.Remove(Virtual(e));
        if (keyDown.Count == 0 && keys.Count > 0)
        {
            SelectTarget(Recorded(keys));
        }
    }
    string? Validation()
    {
        if (recording == Recorder.Gamepad) return "请按下手柄按键后松开，或从下拉框直接选择。";
        if (recording == Recorder.Keyboard) return "请按键盘单键或组合键，Esc 也可以录制。";
        if (first.SelectedIndex == 0) return "请选择手柄输入。";
        if (first.SelectedIndex == second.SelectedIndex || !Pad.Valid(Source)) return "请选择不同且可同时触发的按键。";
        if (target == null) return "请选择下方动作或直接录制键盘。";
        if (!target.ValidFor(Source)) return target.IsAxis ? "此动作需要左摇杆或右摇杆，也可组合一个按键。" : "摇杆轴可绑定移动鼠标或动态滚轮，摇杆按下请选择 L3 / R3。";
        return null;
    }
    void Refresh()
    {
        preview.Text = recording == Recorder.Keyboard ? "等待键盘输入…" : target == null ? "未选择" : ActionLibrary.Label(target);
        repeat.IsEnabled = target?.Kind is ActionKind.Keys or ActionKind.Wheel or ActionKind.HorizontalWheel;
        int? interval = target == null ? null : profile.SwitchIntervalMs(target.Kind);
        repeat.Visibility = interval == null ? Visibility.Visible : Visibility.Collapsed;
        repeatLabel.Text = interval switch
        {
            null => "长按重复",
            0 => "长按连切已关闭 · 在增强功能中设置",
            _ => $"长按连切 {interval} 毫秒 · 在增强功能中设置"
        };
        var issue = Validation();
        submit.IsEnabled = issue == null;
        var occupant = Source == original ? null : profile.Find(Source);
        var dup = profile.Bindings.FirstOrDefault(b => b.Source != original && b.Source != Source && target != null && b.Target.SameAs(target));
        bool disabled = target?.FeatureGroup is Feature f && profile.Disabled.Contains(f);
        hint.Text = issue ?? (occupant != null ? $"已绑定「{ActionLibrary.Label(occupant.Target)}」，保存时可处理冲突。" :
            disabled ? "此增强功能目前已关闭，保存后可在增强功能页启用。" :
            dup != null ? $"{Pad.Name(dup.Source)} 也已绑定此动作。允许多个输入使用同一输出。" :
            "按下保持，松开释放。组合操作优先。");
        Color(hint, TextBlock.ForegroundProperty, issue == null && (occupant != null || disabled) ? "Warn" : "Sub");
    }
    void Save()
    {
        if (Validation() != null || target == null) return;
        var next = new Mapping(Source, target with { Repeat = repeat.IsEnabled && repeat.IsChecked == true });
        var occupant = profile.Find(Source);
        var origin = profile.Find(original);
        var duplicate = profile.Bindings.FirstOrDefault(b => b.Source != Source && b.Target.SameAs(next.Target));
        bool conflict = occupant != null && (original != Source || !occupant.Target.SameAs(next.Target));
        var replaceFrom = original;
        var choice = CollisionChoice.Replace;
        if (conflict)
        {
            var swapFrom = (original != Source && origin != null ? origin : duplicate);
            bool swap = swapFrom != null && occupant!.Target.ValidFor(swapFrom.Source);
            string current = Pad.Name(Source) + "   ·   " + ActionLibrary.Label(occupant!.Target);
            choice = Choose(current, Pad.Name(Source) + "   ·   " + ActionLibrary.Label(next.Target), swap ? Pad.Name(swapFrom!.Source) : null);
            if (choice == CollisionChoice.Cancel) return;
            if (choice == CollisionChoice.Swap) replaceFrom = swapFrom!.Source;
        }
        Remap.Apply(profile, replaceFrom, next, choice);
        Summary = Pad.Name(Source) + "  →  " + ActionLibrary.Label(next.Target);
        DialogResult = true;
    }
    CollisionChoice Choose(string before, string after, string? swapLabel)
    {
        var result = CollisionChoice.Cancel;
        var d = new Window(); DialogStyle(d, this, "绑定冲突", 520, 300); d.ResizeMode = ResizeMode.NoResize;
        var swap = Btn("交换", () => { result = CollisionChoice.Swap; d.Close(); }, "Link");
        swap.IsEnabled = swapLabel != null;
        var cancel = Btn("取消", d.Close); cancel.IsCancel = true;
        var actions = Row(cancel, swap.Margin(left: 10), Btn("替换", () => { result = CollisionChoice.Replace; d.Close(); }, "Primary").Margin(left: 10));
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        d.Content = Stack(Text("这个输入已有绑定", 18, "Ink", FontWeights.SemiBold),
            Text("原绑定    " + before, 14, "Sub").Margin(top: 15), Text("新绑定    " + after, 14, "AccentText").Margin(top: 8),
            Text(swapLabel == null ? "替换将覆盖原绑定。当前没有可交换的另一项绑定。" : $"选择交换，会把原动作移至 {swapLabel}。", 12.5, "Sub", wrap: true).Margin(top: 14, bottom: 20),
            actions).Margin(24, 24, 24, 18);
        d.ShowDialog(); return result;
    }
}
