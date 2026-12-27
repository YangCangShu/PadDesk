using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using UIA = System.Windows.Automation.AutomationElement;

namespace PadDesk;

/// <summary>UI Automation can block on third-party processes. No automation runs on the input or UI thread.</summary>
internal sealed class DesktopActions : IDisposable
{
    readonly BlockingCollection<Request> queue = new(8);
    readonly record struct Request(ActionKind Kind, nint Window, int Generation, long Time, int? Hold);
    readonly Thread worker;
    readonly Action<string> notify;
    readonly WindowGroups groups = new();
    readonly SwitchRepeats repeats = new();
    int generation;
    public DesktopActions(Action<string> notify)
    {
        this.notify = notify;
        worker = new Thread(Process) { IsBackground = true, Name = "PadDesk · Accessibility" };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
    }
    public void Post(ActionKind kind, DesktopPhase phase)
    {
        if (phase == DesktopPhase.Release) { repeats.End(kind); return; }
        int? hold = null;
        if (phase == DesktopPhase.Repeat)
        {
            hold = repeats.TryBegin(kind);
            if (hold == null) return;
        }
        if (!queue.TryAdd(new(kind, Windows.Foreground, Volatile.Read(ref generation), Environment.TickCount64, hold))
            && hold != null) repeats.Complete();
    }
    public void Cancel() => Interlocked.Increment(ref generation);
    void Process()
    {
        foreach (var r in queue.GetConsumingEnumerable())
        {
            bool Valid() => (r.Hold == null || repeats.Current(r.Kind, r.Hold.Value))
                && r.Window != 0 && r.Window == Windows.Foreground && r.Generation == Volatile.Read(ref generation)
                && Environment.TickCount64 - r.Time < 1800;
            try
            {
                if (!Valid()) continue;
                if (r.Kind == ActionKind.FocusEditor)
                {
                    var result = EditorFinder.Find(r.Window);
                    if (!Valid()) continue;
                    if (result.Target == null) { notify(result.Message); continue; }
                    result.Target.SetFocus();
                    Thread.Sleep(40);
                    if (Valid() && !result.Target.Current.HasKeyboardFocus)
                        notify("应用未接受聚焦请求，可在聊天页面重试。");
                }
                else
                {
                    var target = groups.Resolve(r.Window, r.Kind, out string? message);
                    if (!Valid()) continue;
                    if (target == 0) { if (message != null) notify(message); continue; }
                    if (!Windows.Activate(target)) notify("Windows 未允许本次窗口切换。");
                }
            }
            catch (Exception ex)
            {
                Log.Error("辅助功能执行失败", ex);
                if (Valid()) notify("当前窗口未提供可用的辅助功能。");
            }
            finally { if (r.Hold != null) repeats.Complete(); }
        }
    }
    public void Dispose()
    {
        Cancel();
        queue.CompleteAdding();
        if (worker.Join(400)) queue.Dispose();
    }
}

// A slow taskbar lookup must not build a backlog or activate a window after
// release. The initial tap is independent and always gets its own request.
internal sealed class SwitchRepeats
{
    readonly int[] epochs = new int[Enum.GetValues<ActionKind>().Length];
    int pending;
    public int? TryBegin(ActionKind kind) => Interlocked.CompareExchange(ref pending, 1, 0) == 0
        ? Volatile.Read(ref epochs[(int)kind]) : null;
    public bool Current(ActionKind kind, int epoch) => Volatile.Read(ref epochs[(int)kind]) == epoch;
    public void End(ActionKind kind) => Interlocked.Increment(ref epochs[(int)kind]);
    public void Complete() => Volatile.Write(ref pending, 0);
}

internal static class EditorFinder
{
    internal sealed record Result(UIA? Target, string Message);
    internal readonly record struct CandidateInfo(string Id, string ClassName, string Label, double Bottom, double Width, bool Document);
    static readonly string[] Excluded = ["search", "filter", "find", "address", "omnibox", "password", "passcode", "urlbar",
        "查找", "搜索", "筛选", "地址栏", "密码", "口令", "验证码"];
    static readonly string[] EditorHints = ["prosemirror", "composer", "prompt-textarea", "chatinput", "messageinput",
        "msginput", "message-input", "chat-input", "send message", "type a message", "输入消息", "发送消息", "发消息", "输入框"];
    internal static int Score(CandidateInfo c)
    {
        string desc = (c.Id + " " + c.ClassName + " " + c.Label).ToLowerInvariant();
        if (Excluded.Any(desc.Contains)) return -1;
        int score = EditorHints.Any(desc.Contains) ? 100 : 0;
        if (c.Bottom > .64 && c.Width >= .17) score += 25;
        if (c.Width > .38) score += 8;
        if (c.Document && score < 100) return -1;
        return score;
    }
    internal static Result Find(nint hwnd)
    {
        var window = UIA.FromHandle(hwnd);
        var rect = window.Current.BoundingRectangle;
        if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0)
            return new(null, "当前窗口不可见。");
        var filter = new AndCondition(new OrCondition(
            new PropertyCondition(UIA.ControlTypeProperty, ControlType.Edit),
            new PropertyCondition(UIA.ControlTypeProperty, ControlType.Document)),
            new PropertyCondition(UIA.IsOffscreenProperty, false),
            new PropertyCondition(UIA.IsPasswordProperty, false),
            new PropertyCondition(UIA.IsKeyboardFocusableProperty, true),
            new PropertyCondition(UIA.IsEnabledProperty, true));
        var matches = window.FindAll(TreeScope.Descendants, filter);
        var candidates = new List<(UIA Item, int Score)>();
        // Deliberately never use ValuePattern.Value or TextPattern.GetText.
        foreach (UIA field in matches)
        {
            try
            {
                var meta = field.Current;
                var box = meta.BoundingRectangle;
                if (box.IsEmpty || !rect.IntersectsWith(box) || box.Width < 12 || box.Height < 6) continue;
                if (!field.TryGetCurrentPattern(ValuePattern.Pattern, out object pattern)
                    || ((ValuePattern)pattern).Current.IsReadOnly) continue;
                int score = Score(new(meta.AutomationId, meta.ClassName, meta.Name,
                    (box.Bottom - rect.Top) / rect.Height, box.Width / rect.Width, meta.ControlType == ControlType.Document));
                if (score >= 0) candidates.Add((field, score));
            }
            catch (ElementNotAvailableException) { }
        }
        if (candidates.Count == 0) return new(null, "未找到明确的可编辑输入框。");
        candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
        if (candidates.Count > 1 && (candidates[0].Score < 100 || candidates[0].Score - candidates[1].Score < 30))
            return new(null, "发现多个输入框，无法确定目标。");
        return new(candidates[0].Item, "");
    }
}

internal static class Windows
{
    delegate bool WindowCallback(nint hwnd, nint context);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetStyle(nint hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern nint FindWindow(string? @class, string? name);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode, ExactSpelling = true)] static extern int GetText(nint hwnd, [Out] char[] text, int size);
    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode, ExactSpelling = true)] static extern int GetClass(nint hwnd, [Out] char[] text, int size);
    [DllImport("user32.dll")] static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint hwnd, int mode);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint hwnd, int property, out int value, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] static extern int GetApplicationUserModelId(nint process, ref uint size, [Out] char[] appId);
    [DllImport("kernel32.dll")] static extern nint OpenProcess(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, ExactSpelling = true)] static extern bool GetPath(nint process, uint flags, [Out] char[] path, ref uint size);
    [DllImport("shell32.dll")] static extern int SHGetPropertyStoreForWindow(nint hwnd, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant value);
    [StructLayout(LayoutKind.Sequential, Pack = 4)] struct PropertyKey { public Guid Key; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public nint StringValue;
    }
    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint n);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(in PropertyKey key, out PropVariant variant);
    }
    static string ExplicitId(nint hwnd)
    {
        if (SHGetPropertyStoreForWindow(hwnd, typeof(IPropertyStore).GUID, out var store) != 0) return "";
        try
        {
            var key = new PropertyKey { Key = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };
            if (store.GetValue(in key, out var val) != 0) return "";
            try { return val.Type == 31 ? Marshal.PtrToStringUni(val.StringValue) ?? "" : ""; }
            finally { PropVariantClear(ref val); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }
    public static nint Foreground => GetForegroundWindow();
    static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "vivaldi", "opera", "opera_gx", "chromium",
        "zen", "waterfox", "librewolf", "floorp", "360se", "360chrome", "360chromeX",
        "QQBrowser", "sogouexplorer", "yandex", "arc", "comet"
    };
    internal static bool BrowserWindow(string exe, string cls) => Browsers.Contains(exe)
        && cls is "Chrome_WidgetWin_1" or "MozillaWindowClass";

    internal static bool IsBrowser(nint hwnd)
    {
        if (hwnd == 0) return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        var process = OpenProcess(0x1000, false, pid);
        if (process == 0) return false;
        try
        {
            var buffer = new char[1024];
            uint length = (uint)buffer.Length;
            if (!GetPath(process, 0, buffer, ref length)) return false;
            var exe = Path.GetFileNameWithoutExtension(new string(buffer, 0, (int)length));
            return BrowserWindow(exe, new string(buffer, 0, GetClass(hwnd, buffer, buffer.Length)));
        }
        finally { CloseHandle(process); }
    }
    public static bool Activate(nint hwnd)
    {
        if (!IsWindowVisible(hwnd)) return false;
        if (IsIconic(hwnd))
        {
            ShowWindowAsync(hwnd, 9);
            for (int i = 0; i < 12 && IsIconic(hwnd); i++) Thread.Sleep(10);
        }
        SetForegroundWindow(hwnd);
        if (Foreground != hwnd)
        {
            // Some window hosts accept an explicit accessibility focus request instead.
            try { UIA.FromHandle(hwnd).SetFocus(); }
            catch (Exception e) when (e is InvalidOperationException or COMException or ElementNotAvailableException) { }
        }
        for (int i = 0; i < 10; i++)
        {
            if (Foreground == hwnd) return true;
            Thread.Sleep(12);
        }
        return Foreground == hwnd;
    }
    public static List<WindowInfo> Visible()
    {
        var list = new List<WindowInfo>();
        var scratch = new char[1024];
        EnumWindows((hwnd, _) =>
        {
            try
            {
                if (!IsWindowVisible(hwnd)) return true;
                int style = GetStyle(hwnd, -20);
                if ((style & 0x08000080) != 0 || (GetWindow(hwnd, 4) != 0 && (style & 0x40000) == 0)) return true;
                if (DwmGetWindowAttribute(hwnd, 14, out var cloaked, 4) == 0 && cloaked != 0) return true;
                string cls = new(scratch, 0, GetClass(hwnd, scratch, scratch.Length));
                if (cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW" or "Windows.UI.Core.CoreWindow") return true;
                int len = GetText(hwnd, scratch, scratch.Length);
                if (len <= 0) return true;
                string title = new(scratch, 0, len);
                GetWindowThreadProcessId(hwnd, out uint pid);
                string path = "", id = ExplicitId(hwnd);
                var h = OpenProcess(0x1000, false, pid);
                if (h != 0)
                {
                    try
                    {
                        uint size = (uint)scratch.Length;
                        if (GetPath(h, 0, scratch, ref size)) path = new(scratch, 0, (int)size);
                        size = (uint)scratch.Length;
                        if (id.Length == 0 && GetApplicationUserModelId(h, ref size, scratch) == 0)
                            id = new string(scratch, 0, Math.Max(0, (int)size - 1));
                    }
                    finally { CloseHandle(h); }
                }
                if (cls is "CabinetWClass" or "ExploreWClass") id = "Microsoft.Windows.Explorer";
                list.Add(new(hwnd, id, path, title));
            }
            catch (Exception ex) { Log.Error("无法识别一个窗口", ex); }
            return true;
        }, 0);
        return list;
    }
}
