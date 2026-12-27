using System.Globalization;
using System.Numerics;
using System.Windows.Input;
using System.Windows.Threading;
using static PadDesk.Ui;

namespace PadDesk;

internal sealed partial class MainWindow
{
    FrameworkElement TuningPage()
    {
        var knobs = Two(StickPanel(true), StickPanel(false));
        var thresholdText = Text("", 12.5, "Sub");
        var left = TriggerBar("LT"); var right = TriggerBar("RT");
        updates.Add(s => thresholdText.Text = $"LT  {s.Frame.LT:P0}       RT  {s.Frame.RT:P0}");
        var triggers = Stack(Split(Section("\uE9D9", T("扳机与滚轮", "Triggers and scrolling")), thresholdText),
            Text(T("达到按下阈值后保持，回到释放阈值时抬起，避免临界位置反复点击。", "Separate press and release thresholds prevent accidental double clicks."), 12.5, "Sub", wrap: true).Margin(top: 6, bottom: 16),
            Two(left, right).Margin(bottom: 6));
        triggers.Children.Add(Two(Threshold(true), Threshold(false), 30));
        triggers.Children.Add(Number(T("最大滚轮速度", "Max scroll speed"), T("格/秒", "steps/s"), Current.WheelSpeed, 1, 60, 1, 0, x => { Current.WheelSpeed = (int)x; session.Apply(true, false); }));
        return Stack(knobs, Box(triggers).Margin(top: 16));
    }

    FrameworkElement Threshold(bool down)
    {
        var initial = down ? Current.TriggerDown : Current.TriggerUp;
        return Number(down ? T("按下阈值", "Press threshold") : T("释放阈值", "Release threshold"), "%", Math.Round(initial * 100), down ? 2 : 1, down ? 98 : 97, 1, 0, x =>
        {
            if (down) Current.TriggerDown = (float)x / 100;
            else Current.TriggerUp = (float)x / 100;
            bool adjust = Current.TriggerDown - Current.TriggerUp < .009f;
            if (adjust && down) Current.TriggerUp = (float)(x - 1) / 100;
            if (adjust && !down) Current.TriggerDown = (float)(x + 1) / 100;
            session.Apply(rebuild: adjust);
        });
    }

    FrameworkElement TriggerBar(string name)
    {
        var text = Text(name, 12, "Sub", FontWeights.SemiBold);
        var fill = Box(new Grid(), "Accent", 4, 0, false); fill.HorizontalAlignment = HorizontalAlignment.Left;
        var back = Box(fill, "Hover", 4, 0, false); back.Height = 8;
        updates.Add(s => fill.Width = Math.Max(0, back.ActualWidth * (name == "LT" ? s.Frame.LT : s.Frame.RT)));
        return Leading(text.Margin(right: 10), back);
    }
    FrameworkElement StickPanel(bool left)
    {
        var stick = left ? Current.Left : Current.Right;
        var graph = new ResponseGraph(stick);
        var value = Text("0 px/s", 13, "AccentText", FontWeights.SemiBold);
        var compensation = Text("", 12, "Sub", wrap: true);
        var button = Btn(T("校准中心", "Calibrate"), () => Calibrate(left), "Link");
        var reset = IconBtn("\uE777", T("恢复此摇杆的默认值", "Reset stick"), () =>
        {
            if (!Confirm(this, T("恢复这根摇杆的初始参数和中心位置？", "Reset this stick and its center?"))) return;
            if (left) Current.Left = new Profile().Left; else Current.Right = new Profile().Right;
            session.Apply();
        });
        updates.Add(s =>
        {
            var raw = s.Connected ? left ? s.Frame.Left : s.Frame.Right : new Vector2(stick.CenterX, stick.CenterY);
            float floor = left ? s.LeftFloor : s.RightFloor;
            bool blocked = (s.Blocked & (left ? PadKey.LeftStick : PadKey.RightStick)) != 0;
            graph.Sample(raw, floor);
            value.Text = blocked ? T("等待回中", "Recenter") : $"{(int)(stick.Direction(raw, floor).Length() * stick.Speed)} px/s";
            compensation.Visibility = floor > stick.DeadZone ? Visibility.Visible : Visibility.Collapsed;
            compensation.Text = T($"检测到中心偏移，本次有效死区约 {floor:P1}。可校准中心。", $"Offset detected. Effective dead zone: {floor:P1}.");
            button.IsEnabled = s.Connected;
        });
        void Update() { graph.InvalidateVisual(); session.Apply(true, false); Refresh(true); }
        var exp = Number(T("曲线指数", "Exponent"), "", stick.Exponent, .5, 4, .1, 1, x => { stick.Exponent = (float)x; Update(); });
        exp.IsEnabled = stick.Dynamic; exp.Opacity = stick.Dynamic ? 1 : .5;
        var dynamic = Switch(stick.Dynamic, on =>
        {
            stick.Dynamic = on; exp.IsEnabled = on; exp.Opacity = on ? 1 : .5; Update();
        }, T("动态速度", "Dynamic speed"));
        var heading = Split(Section("\uE9D9", left ? T("左摇杆", "Left stick") : T("右摇杆", "Right stick")), Row(value.Margin(right: 6), reset));
        var panel = Stack(heading, Box(graph, "Plot", 10, 7, false).Margin(top: 13, bottom: 14),
            Split(Text(T("动态速度", "Dynamic speed"), 14, "Ink", FontWeights.Medium), dynamic),
            Number(T("最高速度", "Max speed"), "px/s", stick.Speed, 100, 16000, 50, 0, x => { stick.Speed = (int)x; Update(); }),
            Number(T("中心死区", "Dead zone"), "%", Math.Round(stick.DeadZone * 100), 1, 65, 1, 0, x => { stick.DeadZone = (float)x / 100; Update(); }),
            compensation, exp, Number(T("平滑时间", "Smoothing"), "ms", stick.SmoothingMs, 0, 120, 1, 0, x => { stick.SmoothingMs = (int)x; Update(); }),
            Line(12), Two(
                Split(Text(T("反转 X 轴", "Invert X"), 12.5, "Sub"), Switch(stick.FlipX, on => { stick.FlipX = on; Update(); }, T("反转 X 轴", "Invert X"))),
                Split(Text(T("反转 Y 轴", "Invert Y"), 12.5, "Sub"), Switch(stick.FlipY, on => { stick.FlipY = on; Update(); }, T("反转 Y 轴", "Invert Y"))), 24),
            Line(12), Split(Text(T("中心  ", "Center  ") + $"{stick.CenterX:+0.00;-0.00;0.00} , {stick.CenterY:+0.00;-0.00;0.00}", 12, "Quiet"), button));
        return Box(panel);
    }

    static FrameworkElement Number(string label, string unit, double initial, double min, double max, double step, int decimals, Action<double> setter)
    {
        string Format(double n) => n.ToString("F" + decimals, CultureInfo.CurrentCulture);
        var box = new TextBox { Text = Format(initial), Width = 68, Padding = new Thickness(6, 4, 6, 4), HorizontalContentAlignment = HorizontalAlignment.Center }.Named(label);
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            TickFrequency = step,
            SmallChange = step,
            LargeChange = step * 5,
            IsSnapToTickEnabled = true,
            Value = initial
        }.Named(label);
        var line = Split(Text(label, 13, "Sub"), Row(box, Text(unit, 12, "Quiet").Margin(left: 6)));
        double committed = initial;
        bool pending = false;
        void Commit(double proposed)
        {
            var v = Math.Round(Math.Clamp(proposed, min, max), decimals);
            pending = true;
            box.Text = Format(v); slider.Value = v; pending = false;
            if (Math.Abs(v - committed) > .00001) { committed = v; setter(v); }
        }
        void Accept()
        {
            Commit(double.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double v) && double.IsFinite(v) ? v : committed);
        }
        box.LostKeyboardFocus += (_, _) => Accept();
        box.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { Accept(); e.Handled = true; } if (e.Key == Key.Escape) box.Text = Format(committed); };
        slider.ValueChanged += (_, e) => { if (!pending) Commit(e.NewValue); };
        return Stack(line, slider.Margin(top: 2)).Margin(top: 11);
    }
    void Calibrate(bool left)
    {
        using var lease = session.Pause();
        var d = new Window(); DialogStyle(d, this, left ? T("校准左摇杆", "Calibrate left stick") : T("校准右摇杆", "Calibrate right stick"), 456, 242);
        d.ResizeMode = ResizeMode.NoResize;
        var status = Text(T("请松开摇杆并保持静止。", "Release the stick and let it rest."), 14, "Ink", FontWeights.SemiBold, true);
        var info = Text(T("开始后将采样 1.5 秒，此时键鼠映射暂停。", "Mapping pauses for 1.5 seconds during calibration."), 13, "Sub", wrap: true);
        var samples = new List<Vector2>();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        var start = Btn(T("开始校准", "Calibrate"), () => { }, "Primary");
        start.Click += (_, _) => { samples.Clear(); start.IsEnabled = false; timer.Start(); };
        timer.Tick += (_, _) =>
        {
            var s = session.Status;
            if (!s.Connected) { timer.Stop(); info.Text = T("手柄已断开，请重新连接。", "Controller disconnected. Please reconnect."); start.IsEnabled = true; return; }
            samples.Add(left ? s.Frame.Left : s.Frame.Right);
            info.Text = T("采样中  ", "Sampling  ") + $"{samples.Count * 100 / 60}%";
            if (samples.Count < 60) return;
            timer.Stop();
            var center = samples.Aggregate(Vector2.Zero, (v, n) => v + n) / samples.Count;
            if (center.Length() > .45f || samples.Any(v => Vector2.Distance(v, center) > .055f))
            {
                status.Text = T("摇杆偏移过大或采样期间发生移动。", "Stick moved or was too far off center."); info.Text = T("请完全松开摇杆后重试，原参数未变。", "Release and retry. Settings are unchanged."); start.IsEnabled = true; return;
            }
            var stick = left ? Current.Left : Current.Right; stick.CenterX = center.X; stick.CenterY = center.Y;
            d.DialogResult = true;
        };
        var cancel = Btn(T("取消", "Cancel"), d.Close); cancel.IsCancel = true;
        var commands = Row(cancel, start.Margin(left: 10)); commands.HorizontalAlignment = HorizontalAlignment.Right;
        d.Content = Stack(status, info.Margin(top: 14, bottom: 28), commands).Margin(24, 24, 24, 16);
        d.Closed += (_, _) => timer.Stop();
        if (d.ShowDialog() == true) { session.Apply(); Toast(T("中心校准已保存", "Calibration saved")); }
    }
}

internal sealed class ResponseGraph : FrameworkElement
{
    readonly StickSettings config;
    Vector2 sample;
    float floor;
    public ResponseGraph(StickSettings config) { this.config = config; Height = 133; }
    public void Sample(Vector2 point, float minimum)
    {
        if (sample == point && floor == minimum) return;
        sample = point; floor = minimum; InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 120) return;
        var accent = Ui.Brush("Accent");
        var pen = new Pen(Ui.Brush("Line"), 1);
        var bold = new Pen(accent, 2.4) { LineJoin = PenLineJoin.Round };
        var center = new Point(62, 66);
        const double radius = 49;
        dc.DrawEllipse(Ui.Brush("Panel"), pen, center, radius, radius);
        dc.DrawLine(pen, new(center.X - radius, center.Y), new(center.X + radius, center.Y));
        dc.DrawLine(pen, new(center.X, center.Y - radius), new(center.X, center.Y + radius));
        var zone = radius * Math.Max(floor, config.DeadZone);
        dc.DrawEllipse(Ui.Brush("Tint"), new Pen(accent, 1) { DashStyle = DashStyles.Dot },
            new(center.X + config.CenterX * radius, center.Y - config.CenterY * radius), zone, zone);
        var raw = sample.LengthSquared() > 1 ? Vector2.Normalize(sample) : sample;
        dc.DrawEllipse(accent, new Pen(Ui.Brush("Panel"), 1.5), new(center.X + raw.X * radius, center.Y - raw.Y * radius), 5, 5);
        double left = 133, right = ActualWidth - 14, top = 17, bottom = 115, w = right - left, h = bottom - top;
        for (int i = 0; i <= 4; i++)
        {
            dc.DrawLine(pen, new(left, top + h * i / 4), new(right, top + h * i / 4));
            dc.DrawLine(pen, new(left + w * i / 4, top), new(left + w * i / 4, bottom));
        }
        var chart = new StreamGeometry();
        using (var g = chart.Open())
        {
            g.BeginFigure(new(left, bottom), false, false);
            for (int i = 1; i <= 100; i++) g.LineTo(new(left + w * i / 100, bottom - h * config.Response(i / 100f, floor)), true, false);
        }
        dc.DrawGeometry(null, bold, chart);
        var r = Math.Min(1, config.Calibrated(sample).Length());
        dc.DrawEllipse(accent, new Pen(Ui.Brush("Panel"), 1.5), new(left + w * r, bottom - h * config.Response(r, floor)), 5, 5);
    }
}
