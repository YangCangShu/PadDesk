using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace PadDesk;

// Both sources run on the input worker. Releasing one must not end the other's hold.
internal sealed class SayItKeys(IOutput output) : IOutput
{
    public const int F13 = 0x7C;
    bool pad, keyboard;

    public void Keyboard(bool down)
    {
        if (keyboard == down) return;
        keyboard = down;
        if (pad) return;
        if (down && output is WindowsOutput native) native.SayItDown();
        else output.Key(F13, down);
    }
    public void Key(int vk, bool down)
    {
        if (vk == F13)
        {
            pad = down;
            if (keyboard) return;
        }
        output.Key(vk, down);
    }
    public void Mouse(MouseKey button, bool down) => output.Mouse(button, down);
    public void Wheel(int steps, bool horizontal) => output.Wheel(steps, horizontal);
    public void Move(int x, int y) => output.Move(x, y);
    public void Desktop(ActionKind kind, DesktopPhase phase = DesktopPhase.Press) => output.Desktop(kind, phase);
}

// A press is either passed through or remapped until its matching up, including repeats.
internal sealed class RightAltPress(Func<bool, bool> post)
{
    bool pressed, captured;
    public bool Handle(bool down, bool modified)
    {
        if (down)
        {
            if (!pressed) captured = !modified && post(true);
            pressed = true;
            return captured;
        }
        bool consume = captured;
        Reset();
        return consume;
    }
    public void Reset()
    {
        if (captured) post(false);
        captured = pressed = false;
    }
}

// Only installed while the optional bridge and SayIt are both active. The callback
// never records input, runs application code on the UI thread or calls SendInput.
internal sealed class SayItBridge : IDisposable
{
    internal const nuint AltUpTag = 0x50445341; // PDSA
    delegate nint HookProc(int code, nint message, nint data);
    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    static extern nint Install(int type, HookProc callback, nint module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindow(string cls, string title);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandle(string? name);
    readonly HookProc callback;
    readonly RightAltPress press;
    readonly Action<string> warn;
    readonly Action changed;
    readonly Thread thread;
    volatile Dispatcher? dispatcher;
    volatile bool stopping;
    nint hook;
    bool failed;
    public bool Active => Volatile.Read(ref hook) != 0;

    public SayItBridge(Func<bool, bool> post, Action<string> warn, Action changed)
    {
        press = new(post);
        this.warn = warn;
        this.changed = changed;
        callback = Filter;
        thread = new Thread(Run) { IsBackground = true, Name = "PadDesk · SayIt" };
        thread.Start();
    }
    internal static bool Running()
    {
        // SayIt keeps both native windows even when minimized to its tray.
        var main = FindWindow("Tauri Window", "SayIt");
        var overlay = FindWindow("Tauri Window", "SayIt Overlay");
        return main != 0 && overlay != 0 && GetWindowThreadProcessId(main, out var a) != 0 &&
            GetWindowThreadProcessId(overlay, out var b) != 0 && a == b;
    }
    void Refresh()
    {
        if (!Running()) { Detach(); return; }
        if (hook != 0 || GetAsyncKeyState(0xA5) < 0) return;
        hook = Install(13, callback, GetModuleHandle(null), 0); // WH_KEYBOARD_LL
        if (hook != 0) changed();
        if (hook == 0 && !failed) warn("无法开启 SayIt 右 Alt 转发，手柄 F13 仍可使用。");
        failed = hook == 0;
    }
    void Detach()
    {
        if (hook == 0) return;
        UnhookWindowsHookEx(hook);
        hook = 0;
        press.Reset();
        if (!stopping) changed();
    }
    void Run()
    {
        dispatcher = Dispatcher.CurrentDispatcher;
        if (stopping) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => Refresh();
        try
        {
            Refresh();
            timer.Start();
            Dispatcher.Run();
        }
        catch (Exception ex)
        {
            Log.Error("SayIt 转发异常", ex);
            warn("SayIt 右 Alt 转发已停止，请重新开启兼容功能。");
        }
        finally { timer.Stop(); Detach(); }
    }
    internal static bool IsPhysicalRightAlt(int vk, int flags) => vk == 0xA5 && (flags & 0x12) == 0;
    internal static bool IsContextRelease(int flags, nuint extra) =>
        (flags & 0x90) == 0x90 && extra == AltUpTag;
    nint Filter(int code, nint message, nint data)
    {
        if (code == 0)
        {
            int vk = Marshal.ReadInt32(data);
            if (vk != 0xA5) return CallNextHookEx(0, code, message, data);
            int flags = Marshal.ReadInt32(data, 8);
            if (IsContextRelease(flags, (nuint)Marshal.ReadIntPtr(data, 16))) return 1;
            if (!stopping && IsPhysicalRightAlt(vk, flags))
            {
                bool down = (flags & 0x80) == 0;
                bool modified = down && (GetAsyncKeyState(16) < 0 || GetAsyncKeyState(17) < 0 ||
                    GetAsyncKeyState(0xA4) < 0 || GetAsyncKeyState(91) < 0 || GetAsyncKeyState(92) < 0);
                if (press.Handle(down, modified)) return 1;
            }
        }
        return CallNextHookEx(0, code, message, data);
    }
    public void Dispose()
    {
        stopping = true;
        dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send);
        thread.Join(1500);
    }
}
