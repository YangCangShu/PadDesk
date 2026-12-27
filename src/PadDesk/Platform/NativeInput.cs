using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PadDesk;

internal enum Battery { Offline, Unknown, Wired, Critical, Low, Medium, Full }

internal static class XInput
{
    [StructLayout(LayoutKind.Sequential)]
    struct ControllerState
    {
        public uint Packet;
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short LX, LY, RX, RY;
    }
    [DllImport("xinput1_4.dll")] static extern uint XInputGetState(uint slot, out ControllerState state);
    [DllImport("xinput1_4.dll")] static extern uint XInputGetBatteryInformation(uint slot, byte devType, out ushort info);

    public static bool Read(int slot, out PadFrame frame)
    {
        if (XInputGetState((uint)slot, out var s) != 0)
        {
            frame = default;
            return false;
        }
        frame = new PadFrame((PadKey)(s.Buttons & 0xF3FF), s.LeftTrigger / 255f, s.RightTrigger / 255f,
            new Vector2(s.LX, s.LY) / 32768f, new Vector2(s.RX, s.RY) / 32768f);
        return true;
    }
    public static Battery Power(int slot)
    {
        if (XInputGetBatteryInformation((uint)slot, 0, out ushort data) != 0) return Battery.Unknown;
        return (data & 0xff) switch
        {
            1 => Battery.Wired,
            2 or 3 when (data >> 8) <= 3 => Battery.Critical + (data >> 8),
            _ => Battery.Unknown
        };
    }
    public static string Describe(Battery power) => power switch
    {
        Battery.Critical => Ui.T("极低", "Critical"),
        Battery.Low => Ui.T("低", "Low"),
        Battery.Medium => Ui.T("中", "Medium"),
        Battery.Full => Ui.T("满", "Full"),
        Battery.Wired => Ui.T("有线供电", "Wired"),
        Battery.Unknown => Ui.T("未知", "Unknown"),
        _ => Ui.T("未连接", "Offline")
    };
}

/// <summary>One-shot high-resolution waits, cancellable immediately on exit or config changes.</summary>
internal sealed class SampleTimer : WaitHandle
{
    [DllImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", SetLastError = true)]
    static extern SafeWaitHandle Create(nint attributes, nint name, uint flags, uint access);
    [DllImport("kernel32.dll", EntryPoint = "SetWaitableTimer")]
    static extern bool Set(SafeWaitHandle timer, in long due, int period, nint callback, nint arg, bool resume);
    readonly AutoResetEvent wake;
    readonly WaitHandle[] handles;
    public SampleTimer(AutoResetEvent wake)
    {
        this.wake = wake;
        SafeWaitHandle = Create(0, 0, 2, 0x00100002);
        handles = [this, wake];
    }
    public void Wait(double milliseconds)
    {
        if (milliseconds <= 0) return;
        long ticks = -(long)Math.Max(1, milliseconds * 10_000);
        if (!SafeWaitHandle.IsInvalid && milliseconds <= 25 && Set(SafeWaitHandle, in ticks, 0, 0, 0, false))
            WaitAny(handles);
        else wake.WaitOne((int)Math.Ceiling(milliseconds));
    }
}

internal sealed class WindowsOutput(Action<ActionKind, DesktopPhase> desktop, Action<string> warning) : IOutput
{
    // INPUT is 40 bytes on win-x64. The explicit union keeps both native payloads correctly aligned.
    [StructLayout(LayoutKind.Sequential)]
    struct MouseEvent
    {
        public int X, Y, Data;
        public uint Flags, Time;
        public nuint Extra;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct KeyEvent
    {
        public ushort Vk, Scan;
        public uint Flags, Time;
        public nuint Extra;
    }
    [StructLayout(LayoutKind.Explicit)]
    struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public KeyEvent K;
        [FieldOffset(8)] public MouseEvent M;
    }
    [StructLayout(LayoutKind.Sequential)] struct Cursor { public int X, Y; }
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, in Input input, int size);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Cursor point);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyW")] static extern uint MapVirtualKey(uint key, uint type);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] static extern bool GetParameter(uint action, uint unused, out uint value, uint flags);
    internal static int PacketSize => Marshal.SizeOf<Input>();
    public static RepeatTiming ReadRepeat()
    {
        double delay = GetParameter(0x16, 0, out uint d, 0) ? (1 + Math.Min(d, 3)) * .25 : .5;
        double interval = GetParameter(0x0A, 0, out uint s, 0) ? 1 / (2.5 + Math.Min(s, 31) * 27.5 / 31) : .04;
        return new(delay, interval);
    }
    readonly bool[] own = new bool[264];
    readonly bool[] borrowed = new bool[264];
    readonly bool[] pending = new bool[264];
    int pendingCount;
    internal bool HasPendingReleases => pendingCount != 0;
    long lastFail = -10000, refreshAt;
    int left, top, width, height;

    bool Emit(in Input input, uint count = 1)
    {
        if (SendInput(count, in input, 40) == count) return true;
        long t = Environment.TickCount64;
        if (t - lastFail > 4000)
        {
            lastFail = t;
            warning("Windows 未接受输入，请检查前台应用的权限。");
        }
        return false;
    }

    bool Accept(int id, int physicalKey, bool down)
    {
        if (down && !own[id] && !borrowed[id] && GetAsyncKeyState(physicalKey) < 0) borrowed[id] = true;
        if (borrowed[id]) { if (!down) borrowed[id] = false; return false; }
        return down || own[id];
    }
    void Record(int id, bool down, bool success)
    {
        if (success) own[id] = down;
        bool retry = !success && !down && own[id];
        if (pending[id] != retry)
        {
            pending[id] = retry;
            pendingCount += retry ? 1 : -1;
        }
    }
    public void RetryReleases()
    {
        if (pendingCount == 0) return;
        for (int i = 1; i < pending.Length; i++)
            if (pending[i])
            {
                if (i >= 257) Mouse((MouseKey)(i - 256), false);
                else Key(i, false);
            }
    }
    internal static (ushort Scan, uint Flags) KeyStroke(int vk, bool down)
    {
        // Both Alt keys use scan 38. Only right Alt carries E0, including on key-up.
        uint scan = vk switch { 0xA4 => 0x38, 0xA5 => 0xE038, _ => MapVirtualKey((uint)vk, 4) };
        bool extended = (scan >> 8) == 0xe0 || vk is >= 33 and <= 46 and not (41 or 42 or 43) or 0x5B or 0x5C or 0x6F;
        return ((ushort)(scan & 255), (extended ? 1u : 0) | (down ? 0 : 2u));
    }
    static KeyEvent KeyboardPacket(int vk, bool down, nuint extra = 0)
    {
        var (scan, flags) = KeyStroke(vk, down);
        return new KeyEvent { Vk = (ushort)vk, Scan = scan, Flags = flags, Extra = extra };
    }
    public void Key(int vk, bool down)
    {
        if (vk == 0x12) vk = 0xA4; // Generic Alt shares ownership and retries with left Alt.
        if (!Accept(vk, vk, down)) return;
        Record(vk, down, Emit(new Input { Type = 1, K = KeyboardPacket(vk, down) }));
    }
    internal static (KeyEvent Release, KeyEvent Press) SayItPackets() =>
        (KeyboardPacket(0xA5, false, SayItBridge.AltUpTag), KeyboardPacket(SayItKeys.F13, true));
    internal void SayItDown()
    {
        const int vk = SayItKeys.F13;
        if (!Accept(vk, vk, true)) return;
        // A swallowed Alt-down still sets LLKHF_ALTDOWN for the next event,
        // even though GetAsyncKeyState reports Alt up. Clear that context and
        // send F13 in one batch. The bridge consumes only our tagged release.
        Span<Input> batch = stackalloc Input[2];
        var (release, press) = SayItPackets();
        batch[0] = new Input { Type = 1, K = release };
        batch[1] = new Input { Type = 1, K = press };
        Record(vk, true, Emit(in batch[0], 2));
    }
    public void Mouse(MouseKey button, bool down)
    {
        int id = 256 + (int)button;
        int vk = button switch { MouseKey.Left => 1, MouseKey.Right => 2, MouseKey.Middle => 4, MouseKey.Back => 5, _ => 6 };
        if (!Accept(id, vk, down)) return;
        uint flag = button switch { MouseKey.Left => 2, MouseKey.Right => 8, MouseKey.Middle => 32, _ => 128 };
        var input = new Input
        {
            M = new MouseEvent
            {
                Flags = down ? flag : flag * 2,
                Data = button == MouseKey.Back ? 1 : button == MouseKey.Forward ? 2 : 0
            }
        };
        Record(id, down, Emit(input));
    }
    public void Wheel(int steps, bool horizontal) =>
        Emit(new Input { M = new MouseEvent { Flags = horizontal ? 0x1000u : 0x800u, Data = steps * 120 } });

    internal static int Absolute(int pixel, int origin, int size) =>
        (int)Math.Clamp(((long)(pixel - origin) * 65536 + 32768) / Math.Max(1, size), 0, 65535);

    public void Move(int x, int y)
    {
        if (!GetCursorPos(out var point)) return;
        long tick = Environment.TickCount64;
        if (tick >= refreshAt)
        {
            left = GetSystemMetrics(76); top = GetSystemMetrics(77);
            width = GetSystemMetrics(78); height = GetSystemMetrics(79);
            refreshAt = tick + 1000;
        }
        // Absolute virtual-desktop coordinates bypass Windows pointer acceleration without changing it.
        Emit(new Input
        {
            M = new MouseEvent
            {
                X = Absolute(point.X + x, left, width),
                Y = Absolute(point.Y + y, top, height),
                Flags = 0xC001
            }
        });
    }
    internal static int[] TabKeys(ActionKind kind) => kind switch
    {
        ActionKind.PreviousTab => [17, 33],   // Ctrl + Page Up
        ActionKind.NextTab => [17, 34],       // Ctrl + Page Down
        ActionKind.CloseTab => [17, 87],      // Ctrl + W
        ActionKind.ReopenTab => [17, 16, 84], // Ctrl + Shift + T
        _ => []
    };

    nint tabWindow;
    public void Desktop(ActionKind kind, DesktopPhase phase = DesktopPhase.Press)
    {
        var keys = TabKeys(kind);
        if (keys.Length == 0) { desktop(kind, phase); return; }
        if (phase == DesktopPhase.Release) { tabWindow = 0; return; }
        var window = Windows.Foreground;
        if (phase == DesktopPhase.Press) tabWindow = 0;
        else if (window != tabWindow) { tabWindow = 0; return; }
        if (!Windows.IsBrowser(window)) return;
        // Never mix with a held modifier (Ctrl+Shift+W closes a whole window).
        foreach (int vk in new[] { 16, 17, 18, 0xA4, 0xA5, 91, 92, keys[^1] })
            if (own[vk] || GetAsyncKeyState(vk) < 0) return;
        Span<Input> batch = stackalloc Input[6];
        for (int i = 0; i < keys.Length; i++)
        {
            int vk = keys[i];
            var key = new KeyEvent { Vk = (ushort)vk, Scan = (ushort)(MapVirtualKey((uint)vk, 4) & 255),
                Flags = vk is 33 or 34 ? 1u : 0u };
            batch[i] = new Input { Type = 1, K = key };
            key.Flags |= 2;
            batch[keys.Length * 2 - 1 - i] = new Input { Type = 1, K = key };
        }
        if (Windows.Foreground != window) return;
        int count = keys.Length * 2;
        int sent = (int)SendInput((uint)count, in batch[0], PacketSize);
        if (sent == count) { tabWindow = window; return; }
        for (int i = Math.Min(sent, count - sent) - 1; i >= 0; i--)
        {
            own[keys[i]] = true;
            Key(keys[i], false);
        }
        warning("Windows 未接受标签页快捷键。");
    }
}
