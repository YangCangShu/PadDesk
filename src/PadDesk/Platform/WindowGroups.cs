using System.Text.RegularExpressions;
using System.Windows.Automation;
using UIA = System.Windows.Automation.AutomationElement;

namespace PadDesk;

internal sealed record WindowInfo(nint Handle, string AppId, string Path, string Title)
{
    public string Exe => System.IO.Path.GetFileNameWithoutExtension(Path);
}
internal sealed record TaskEntry(string Id, string Label, double Position, int Running);
internal sealed record TaskGroup(TaskEntry Button, List<WindowInfo> Windows);

internal sealed class WindowGroups
{
    static readonly Regex RunningLabel = new(@"(?<n>\d+)\s*(?:个\s*(?:正在)?运行(?:的)?窗口|个\s*(?:打开的)?窗口|(?:running|open)\s+windows?|windows?\s+(?:running|open))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    readonly Dictionary<string, List<nint>> order = new(StringComparer.OrdinalIgnoreCase);
    static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    internal static TaskEntry? Parse(string id, string name, double x)
    {
        if (!id.StartsWith("Appid:", StringComparison.OrdinalIgnoreCase)) return null;
        id = id[6..].Trim();
        var match = RunningLabel.Match(name);
        if (id.Length == 0 || !match.Success || !int.TryParse(match.Groups["n"].Value, out int count) || count < 1)
            return null; // A pinned shortcut has no running-window count; never invoke a shortcut.
        string label = name[..match.Index].TrimEnd(' ', ',', '，', '。', '.', '·', '-', '–', ':', '：', '(', '（', '\u200e', '\u200f', '\u200b');
        return new(id, label, x, count);
    }
    internal static List<TaskEntry> Taskbar()
    {
        var hwnd = Windows.FindWindow("Shell_TrayWnd", null);
        if (hwnd == 0) return [];
        var bar = UIA.FromHandle(hwnd);
        var buttons = bar.FindAll(TreeScope.Descendants,
            new PropertyCondition(UIA.ClassNameProperty, "Taskbar.TaskListButtonAutomationPeer"));
        var entries = new List<TaskEntry>();
        foreach (UIA item in buttons)
        {
            try
            {
                var b = item.Current;
                var entry = Parse(b.AutomationId, b.Name, b.BoundingRectangle.Left);
                if (entry != null && double.IsFinite(entry.Position)) entries.Add(entry);
            }
            catch (ElementNotAvailableException) { }
        }
        return entries.OrderBy(e => e.Position).DistinctBy(e => e.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }
    static int Score(WindowInfo w, TaskEntry b)
    {
        if (Eq(w.AppId, b.Id) || Eq(w.Path, b.Id)) return 110;
        if (b.Id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            Eq(Path.GetFileName(b.Id), Path.GetFileName(w.Path))) return 90;
        var label = b.Label.Trim();
        if (w.Exe.Length > 0 && Eq(w.Exe, label)) return 85;
        if (w.Exe.Length > 1 && b.Id.Split('.', '\\', '!', '_').Any(a => Eq(a, w.Exe))) return 82;
        if (label.Length > 1 && (Eq(w.Title, label) || w.Title.EndsWith(" - " + label, StringComparison.OrdinalIgnoreCase)
            || w.Title.EndsWith(" — " + label, StringComparison.OrdinalIgnoreCase))) return 70;
        if (w.Exe.Length > 2 && b.Id.Contains("." + w.Exe + ".", StringComparison.OrdinalIgnoreCase)) return 65;
        return 0;
    }
    internal static List<TaskGroup> Match(List<TaskEntry> entries, List<WindowInfo> windows)
    {
        var groups = entries.Select(e => new TaskGroup(e, [])).ToList();
        foreach (var window in windows)
        {
            var ranked = groups.Select(g => (Group: g, Points: Score(window, g.Button))).OrderByDescending(x => x.Points).Take(2).ToList();
            if (ranked.Count == 0 || ranked[0].Points == 0 || (ranked.Count > 1 && ranked[0].Points == ranked[1].Points)) continue;
            ranked[0].Group.Windows.Add(window);
        }
        return groups;
    }
    public nint Resolve(nint foreground, ActionKind kind, out string? message)
    {
        var visible = Windows.Visible();
        var groups = Match(Taskbar(), visible);
        int current = groups.FindIndex(g => g.Windows.Any(w => w.Handle == foreground));
        message = null;
        int shift = kind is ActionKind.PreviousApp or ActionKind.PreviousWindow ? -1 : 1;
        if (kind is ActionKind.NextApp or ActionKind.PreviousApp)
        {
            if (current < 0) { message = "无法确定当前应用在任务栏中的位置。"; return 0; }
            if (groups.Count == 1) { message = "任务栏没有其他运行中的应用。"; return 0; }
            var next = groups[(current + shift + groups.Count) % groups.Count];
            if (next.Windows.Count == 0 || next.Windows.Count > next.Button.Running)
            {
                message = "无法可靠识别相邻应用的窗口。"; return 0;
            }
            return next.Windows[0].Handle; // EnumWindows is in z order.
        }
        var origin = visible.FirstOrDefault(w => w.Handle == foreground);
        if (origin == null) { message = "无法识别当前窗口。"; return 0; }
        string id;
        List<WindowInfo> siblings;
        if (current >= 0)
        {
            id = groups[current].Button.Id;
            siblings = groups[current].Windows;
        }
        else
        {
            id = origin.AppId != "" ? origin.AppId : origin.Path;
            siblings = visible.Where(w => id.Length > 0 && (origin.AppId != "" ? Eq(w.AppId, id) : Eq(w.Path, id))).ToList();
        }
        if (siblings.Count < 2) { message = "当前应用没有其他可切换窗口。"; return 0; }
        if (!order.TryGetValue(id, out var sequence)) order[id] = sequence = [];
        sequence.RemoveAll(h => siblings.All(w => w.Handle != h));
        foreach (var w in siblings) if (!sequence.Contains(w.Handle)) sequence.Add(w.Handle);
        int idx = sequence.IndexOf(foreground);
        if (idx < 0) { message = "无法识别当前窗口。"; return 0; }
        // The foreground app changes z-order each time. Retain a stable ring for three or more siblings.
        return sequence[(idx + shift + sequence.Count) % sequence.Count];
    }
}
