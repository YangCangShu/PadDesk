using PadDesk;
using PadDesk.Core;
using System.Numerics;

internal static class Program
{
    static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
        Console.WriteLine("PASS  " + message);
    }

    static void Main()
    {
        Check(WindowsOutput.PacketSize == 40, "x64 INPUT layout");
        Check(PadDesk.Windows.BrowserWindow("msedge","Chrome_WidgetWin_1") &&
            PadDesk.Windows.BrowserWindow("firefox","MozillaWindowClass") &&
            !PadDesk.Windows.BrowserWindow("ChatGPT","Chrome_WidgetWin_1") &&
            !PadDesk.Windows.BrowserWindow("chrome","#32770"), "browser-only tab guard");
        Check(WindowsOutput.TabKeys(ActionKind.CloseTab).SequenceEqual(new[] {17,87}) &&
            WindowsOutput.TabKeys(ActionKind.ReopenTab).SequenceEqual(new[] {17,16,84}) &&
            WindowsOutput.TabKeys(ActionKind.PreviousTab).SequenceEqual(new[] {17,33}) &&
            WindowsOutput.TabKeys(ActionKind.NextTab).SequenceEqual(new[] {17,34}), "tab shortcuts");
        bool accurate = true;
        foreach (int size in new[] { 1920, 3840, 7680, 5760 })
            for (int i = 0; i < size; i++)
                if (WindowsOutput.Absolute(i - 1920, -1920, size) * size / 65536 != i) accurate = false;
        Check(accurate, "absolute cursor positions: single, multiple and negative origin");
        Check(WindowGroups.Parse("Appid: abc", "Pinned app, 已固定", 1) == null, "ignore pinned-only entries");
        Check(WindowGroups.Parse("Appid: abc", "文件资源管理器, 2 个运行窗口, 已固定", 1)?.Running == 2, "Chinese taskbar label");
        Check(WindowGroups.Parse("Appid: abc", "App, 1 running window", 1)?.Running == 1, "English taskbar label");
        Check(EditorFinder.Score(new("search", "", "", .9, .8, false)) < 0 && EditorFinder.Score(new("", "ProseMirror", "", .9, .4, false)) >= 100, "editor and search distinction");
        var entries = new List<TaskEntry> { new("App.A", "A", 1, 1), new("App.B", "B", 2, 2) };
        var matches = WindowGroups.Match(entries, [new(1, "App.A", "", ""), new(2, "App.B", "", ""), new(3, "App.B", "", "")]);
        Check(matches[0].Windows.Count == 1 && matches[1].Windows.Count == 2, "taskbar grouping");
        TestWorker();
        TestReconfigure();
        TestIdleSampling();
        TestOverview();
        TestPreviewNotifications();
    }
    static void TestOverview()
    {
        var profile = new Profile();
        var original = new InputSnapshot(0, new(0, .04f, .08f, new(.1f, .05f), new(.07f, -.03f)),
            0, Battery.Full, false, false, false);
        var shown = original.ForOverview(profile);
        Check(shown.Frame == default && original.Frame.Left.X == .1f, "dashboard filters noise without changing raw capture");
        profile.Left.DeadZone = .01f;
        var offset = original with { LeftFloor = .15f };
        Check(offset.ForOverview(profile).Frame.Left == Vector2.Zero, "dashboard respects temporary rest compensation");
        var held = original with { Buttons = PadKey.A | PadKey.LT, Frame = new(PadKey.A, .6f, Right: Vector2.UnitX) };
        Check(held.ForOverview(profile) == held, "active movement, triggers and buttons stay visible");
    }

    static void TestIdleSampling()
    {
        var settings = new Settings();
        settings.General.Enabled = false;
        settings.General.AutoReconnect = false;
        int reads = 0, connected = 1, notices = 0, held = 1;
        var sink = new Fake();
        bool Read(int slot, out PadFrame frame)
        {
            Interlocked.Increment(ref reads);
            frame = Volatile.Read(ref held) == 0 ? default : new PadFrame(0, 1, Right: Vector2.UnitX);
            return Volatile.Read(ref connected) == 1 && slot == 0;
        }
        using var host = new InputHost(settings, sink, Console.WriteLine, read: Read, power: _ => Battery.Full,
            statusChanged: () => Interlocked.Increment(ref notices));
        Check(SpinWait.SpinUntil(() => host.Status.Connected && Volatile.Read(ref notices) == 1, 1500), "initial status change");
        int baseline = Volatile.Read(ref reads);
        Thread.Sleep(170);
        Check(Volatile.Read(ref reads) - baseline <= 1 && !sink.LeftDown && sink.Moves == 0, "disabled mapping avoids high-rate reads with displaced stick");
        host.SetLivePreview(true);
        Check(SpinWait.SpinUntil(() => Volatile.Read(ref reads) >= baseline + 4, 1000), "visible preview wakes input immediately");
        host.SetLivePreview(false);
        using (host.Pause())
        {
            baseline = Volatile.Read(ref reads);
            Check(SpinWait.SpinUntil(() => Volatile.Read(ref reads) >= baseline + 5, 800) &&
                !sink.LeftDown && sink.Moves == 0, "recording stays responsive even if mapping is off");
        }
        Volatile.Write(ref held, 0);
        settings.General.Enabled = true;
        host.Configure(settings);
        Check(SpinWait.SpinUntil(() => !host.Status.Paused && !host.Status.Waiting, 1000), "re-enable wakes without one-second wait");
        Volatile.Write(ref held, 1);
        Check(SpinWait.SpinUntil(() => sink.LeftDown, 1000), "responds to first active frame");
        using (var locked = host.Suspend())
        {
            Check(SpinWait.SpinUntil(() => host.Status.Paused && !sink.LeftDown, 1000), "suspend releases held input");
            baseline = Volatile.Read(ref reads);
            int atLock = Volatile.Read(ref notices);
            using (host.Suspend()) { host.Probe(); Thread.Sleep(60); }
            Thread.Sleep(100);
            Check(Volatile.Read(ref reads) == baseline && notices <= atLock + 1, "nested suspend makes no controller calls or spurious notices");
        }
        Check(SpinWait.SpinUntil(() => host.Status.Waiting, 1000) && !sink.LeftDown, "wake re-arms before resuming output");
        int beforeDisconnect = Volatile.Read(ref notices);
        Volatile.Write(ref connected, 0);
        Check(SpinWait.SpinUntil(() => !host.Status.Connected && Volatile.Read(ref notices) > beforeDisconnect, 1000), "unplug signalled");
        Volatile.Write(ref held, 0);
        Volatile.Write(ref connected, 1);
        baseline = Volatile.Read(ref reads);
        Thread.Sleep(1100);
        Check(Volatile.Read(ref reads) == baseline && !host.Status.Connected, "disabled reconnect waits for explicit action");
        int beforeProbe = Volatile.Read(ref notices);
        host.Probe();
        Check(SpinWait.SpinUntil(() => host.Status.Connected && Volatile.Read(ref notices) == beforeProbe + 1, 1000), "manual probe wakes dormant worker");
    }
    static void TestPreviewNotifications()
    {
        int frames = 0, notices = 0, active = 0;
        bool Read(int slot, out PadFrame state)
        {
            float noise = (Interlocked.Increment(ref frames) % 10) * .01f;
            state = new(0, Right: Volatile.Read(ref active) != 0 ? Vector2.UnitX : new(noise, 0));
            return true;
        }
        using var host = new InputHost(new Settings(), new Fake(), Console.WriteLine, read: Read,
            power: _ => Battery.Full, statusChanged: () => Interlocked.Increment(ref notices));
        host.SetLivePreview(true);
        Check(SpinWait.SpinUntil(() => Volatile.Read(ref notices) > 0, 1500), "initial preview ready");
        Thread.Sleep(180);
        Check(Volatile.Read(ref frames) > 4 && Volatile.Read(ref notices) == 1, "idle noise does not redraw the controller");
        Volatile.Write(ref active, 1);
        Check(SpinWait.SpinUntil(() => Volatile.Read(ref notices) >= 2, 1000), "movement redraws the controller");
        Volatile.Write(ref active, 0);
        Check(SpinWait.SpinUntil(() => Volatile.Read(ref notices) >= 3, 1000), "coalesced preview delivers the final neutral frame");
        host.SetLivePreview(true, raw: true);
        Check(SpinWait.SpinUntil(() => Volatile.Read(ref notices) >= 6, 1000), "calibration still receives raw samples");
        host.SetLivePreview(false);
        Thread.Sleep(80);
        int hidden = Volatile.Read(ref notices);
        Thread.Sleep(130);
        Check(hidden == Volatile.Read(ref notices), "hidden windows receive no motion notifications");
    }
    static void TestReconfigure()
    {
        var settings = new Settings();
        int pushed = 0;
        bool Read(int slot, out PadFrame frame)
        {
            frame = new(0, Left: new(.0818f, .0075f),
                Right: Volatile.Read(ref pushed) > 0 ? Vector2.UnitX : new(.0601f, -.0546f));
            return true;
        }
        var output = new Fake();
        using var host = new InputHost(settings, output, Console.WriteLine, read: Read, power: _ => Battery.Full);
        Check(SpinWait.SpinUntil(() => host.Status.Connected, 1000), "controller connected before live edit");
        settings.Current.Left.DeadZone = settings.Current.Right.DeadZone = .01f;
        host.Configure(settings);
        Check(SpinWait.SpinUntil(() => host.Status.LeftFloor > .08f && host.Status.RightFloor > .08f &&
            !host.Status.Waiting && host.Status.Blocked == 0, 1500), "live edit re-arms both drifting sticks");
        Check(output.Moves == 0, "no uncommanded cursor movement during recovery");
        Volatile.Write(ref pushed, 1);
        Check(SpinWait.SpinUntil(() => output.Moves > 0, 1000), "cursor responds after live edit");
    }
    static void TestWorker()
    {
        int down = 0, connected = 1;
        var output = new Fake();
        bool Read(int slot, out PadFrame data)
        {
            data = Volatile.Read(ref down) == 1 ? new PadFrame(0, 1, Right: Vector2.UnitX) : default;
            return Volatile.Read(ref connected) == 1 && slot == 1;
        }
        var s = new Settings();
        using var host = new InputHost(s, output, Console.WriteLine, read: Read, power: _ => Battery.Full);
        Check(SpinWait.SpinUntil(() => host.Status.Slot == 1 && !host.Status.Waiting, 1500), "input worker reads alternate slot");
        Volatile.Write(ref down, 1);
        Check(SpinWait.SpinUntil(() => output.LeftDown, 1000), "thread pressed mouse");
        using (host.Pause())
        {
            Check(SpinWait.SpinUntil(() => !output.LeftDown && host.Status.Paused, 1000), "recording releases active outputs");
        }
        Check(SpinWait.SpinUntil(() => host.Status.Waiting, 1000), "resume requires neutral");
        Volatile.Write(ref down, 0);
        Check(SpinWait.SpinUntil(() => !host.Status.Waiting, 1000), "neutral gate opens");
        Volatile.Write(ref down, 1);
        Check(SpinWait.SpinUntil(() => output.LeftDown, 1000), "hold after resume");
        Volatile.Write(ref connected, 0);
        Check(SpinWait.SpinUntil(() => !output.LeftDown && !host.Status.Connected, 1000), "hot unplug releases held mouse");
        Volatile.Write(ref connected, 1); host.Probe();
        Check(SpinWait.SpinUntil(() => host.Status.Connected && host.Status.Waiting, 1500), "reconnect protects against stale state");
    }
    sealed class Fake : IOutput
    {
        public volatile bool LeftDown;
        public int Moves;
        public void Key(int vk, bool down) { }
        public void Mouse(MouseKey button, bool down) { LeftDown = down; }
        public void Wheel(int steps, bool horizontal) { }
        public void Desktop(ActionKind kind) { }
        public void Move(int x, int y) => Interlocked.Increment(ref Moves);
    }
}
