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
        public void Key(int vk, bool down) { }
        public void Mouse(MouseKey button, bool down) { LeftDown = down; }
        public void Wheel(int steps, bool horizontal) { }
        public void Desktop(ActionKind kind) { }
        public void Move(int x, int y) { }
    }
}
