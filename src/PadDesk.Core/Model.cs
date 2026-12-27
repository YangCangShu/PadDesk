using System.Numerics;
using System.Text.Json.Serialization;

namespace PadDesk.Core;

// Low 16 bits follow XINPUT_GAMEPAD. Synthetic bits represent triggers and whole axes.
[Flags]
public enum PadKey : uint
{
    None = 0, Up = 1, Down = 2, Left = 4, Right = 8, Menu = 16, View = 32, L3 = 64, R3 = 128,
    LB = 256, RB = 512, LT = 1024, RT = 2048, A = 4096, B = 8192, X = 16384, Y = 32768,
    LeftStick = 65536, RightStick = 131072
}

public enum ActionKind
{
    Keys, Mouse, Wheel, HorizontalWheel, Pointer, Scroll, WindowPicker, FocusEditor,
    PreviousApp, NextApp, PreviousWindow, NextWindow,
    PreviousTab, NextTab, CloseTab, ReopenTab
}
public enum MouseKey { Left = 1, Right, Middle, Back, Forward }
public enum ThemeMode { System, Light, Dark }
public enum Feature { Picker, Taskbar, Focus, Scrolling, BrowserTabs }
public enum SwitchSpeed { Off, Slow, Normal, Fast }

public readonly record struct PadFrame(PadKey Buttons, float LT = 0, float RT = 0,
    Vector2 Left = default, Vector2 Right = default)
{
    public PadKey ActiveSticks(Profile profile, float leftFloor = 0, float rightFloor = 0) =>
        (profile.Left.Outside(Left, leftFloor) ? PadKey.LeftStick : 0) |
        (profile.Right.Outside(Right, rightFloor) ? PadKey.RightStick : 0);
    public bool Released(Profile profile) => Buttons == 0 && LT <= profile.TriggerUp && RT <= profile.TriggerUp;
}

public static class Pad
{
    public const PadKey Sticks = PadKey.LeftStick | PadKey.RightStick;
    public const PadKey Physical = (PadKey)0xFFFF;
    public const PadKey Triggers = PadKey.LT | PadKey.RT;
    public static readonly PadKey[] Controls = [PadKey.A, PadKey.B, PadKey.X, PadKey.Y,
        PadKey.LB, PadKey.RB, PadKey.LT, PadKey.RT, PadKey.View, PadKey.Menu, PadKey.L3, PadKey.R3,
        PadKey.Up, PadKey.Down, PadKey.Left, PadKey.Right, PadKey.LeftStick, PadKey.RightStick];
    public static IEnumerable<PadKey> Parts(PadKey key) => Controls.Where(k => (key & k) != 0)
        .OrderBy(k => k is PadKey.RB or PadKey.LB or PadKey.View or PadKey.Menu ? 0 : 1);
    public static int Count(PadKey keys) => BitOperations.PopCount((uint)keys);
    public static bool Valid(PadKey keys) => (keys & ~(Physical | Sticks)) == 0 && Count(keys) is 1 or 2
        && (keys & Sticks) != Sticks && (keys & (PadKey.Left | PadKey.Right)) != (PadKey.Left | PadKey.Right)
        && (keys & (PadKey.Up | PadKey.Down)) != (PadKey.Up | PadKey.Down);
    public static string Name(PadKey key) => key switch
    {
        PadKey.Up => "↑",
        PadKey.Down => "↓",
        PadKey.Left => "←",
        PadKey.Right => "→",
        PadKey.LeftStick => "左摇杆",
        PadKey.RightStick => "右摇杆",
        PadKey.None => "未选择",
        _ when Count(key) == 1 => key.ToString(),
        _ => string.Join(" + ", Parts(key).Select(Name))
    };
}

public sealed record Output
{
    public ActionKind Kind { get; init; }
    public int[] Keys { get; init; } = [];
    public int Value { get; init; }
    public bool Repeat { get; init; }
    [JsonIgnore] public bool IsAxis => Kind is ActionKind.Pointer or ActionKind.Scroll;
    [JsonIgnore]
    public Feature? FeatureGroup => Kind switch
    {
        ActionKind.WindowPicker => Feature.Picker,
        ActionKind.PreviousApp or ActionKind.NextApp or ActionKind.PreviousWindow or ActionKind.NextWindow => Feature.Taskbar,
        ActionKind.FocusEditor => Feature.Focus,
        ActionKind.Scroll => Feature.Scrolling,
        ActionKind.PreviousTab or ActionKind.NextTab or ActionKind.CloseTab or ActionKind.ReopenTab => Feature.BrowserTabs,
        _ => null
    };
    public static Output Key(params int[] keys) => new()
    {
        Kind = ActionKind.Keys,
        Keys = keys,
        Repeat = keys.Length == 1 && keys[0] is 0x08 or (>= 0x25 and <= 0x28)
    };
    public static Output Mouse(MouseKey key) => new() { Kind = ActionKind.Mouse, Value = (int)key };
    public static Output System(ActionKind kind) => new() { Kind = kind };
    public static Output Wheel(int direction, bool horizontal = false) =>
        new() { Kind = horizontal ? ActionKind.HorizontalWheel : ActionKind.Wheel, Value = direction, Repeat = true };
    public bool SameAs(Output other) => Kind == other.Kind && Keys.SequenceEqual(other.Keys) && Value == other.Value;
    public bool ValidFor(PadKey key) => Pad.Valid(key) && ((key & Pad.Sticks) != 0) == IsAxis
        && Keys != null && Enum.IsDefined(Kind) && (Kind == ActionKind.Keys || Keys.Length == 0)
        && (Kind switch
        {
            ActionKind.Keys => Keys.Length is > 0 and <= 8 && Keys.All(k => k is >= 8 and <= 254)
                && Keys.Distinct().Count() == Keys.Length,
            ActionKind.Mouse => Enum.IsDefined((MouseKey)Value),
            ActionKind.Wheel or ActionKind.HorizontalWheel => Value is -1 or 1,
            _ => true
        });
}

public sealed record Mapping(PadKey Source, Output Target, bool Enabled = true);
public sealed class StickSettings
{
    public int Speed { get; set; } = 1200;
    public float DeadZone { get; set; } = 0.22f;
    public float Exponent { get; set; } = 2;
    public bool Dynamic { get; set; } = true;
    public int SmoothingMs { get; set; } = 0;
    public bool FlipX { get; set; }
    public bool FlipY { get; set; }
    public float CenterX { get; set; }
    public float CenterY { get; set; }

    public Vector2 Calibrated(Vector2 raw)
    {
        // Preserve the full range on both sides of an off-centre resting position.
        float x = raw.X - CenterX, y = raw.Y - CenterY;
        x /= x < 0 ? 1 + CenterX : 1 - CenterX;
        y /= y < 0 ? 1 + CenterY : 1 - CenterY;
        return new(FlipX ? -x : x, FlipY ? -y : y);
    }
    public bool Outside(Vector2 raw, float floor = 0)
    {
        float zone = Math.Max(DeadZone, floor);
        return Calibrated(raw).LengthSquared() > zone * zone;
    }
    public float Response(float radius, float floor = 0)
    {
        float zone = Math.Max(DeadZone, floor);
        float v = Math.Clamp((radius - zone) / (1 - zone), 0, 1);
        return Dynamic ? MathF.Pow(v, Exponent) : v;
    }
    public Vector2 Direction(Vector2 raw, float floor = 0)
    {
        var delta = Calibrated(raw);
        float length = delta.Length();
        if (length <= Math.Max(DeadZone, floor)) return Vector2.Zero;
        return delta * (Response(length, floor) / length);
    }

    public bool Valid() => Speed is >= 100 and <= 16000 && DeadZone is >= 0.01f and <= 0.65f
        && Exponent is >= 0.5f and <= 4f && SmoothingMs is >= 0 and <= 120
        && Math.Abs(CenterX) <= 0.45f && Math.Abs(CenterY) <= 0.45f;
}

public sealed class Profile
{
    public string Name { get; set; } = "桌面默认";
    public StickSettings Left { get; set; } = new();
    public StickSettings Right { get; set; } = new() { Speed = 4000, DeadZone = .2f };
    public float TriggerDown { get; set; } = .24f;
    public float TriggerUp { get; set; } = .12f;
    public int WheelSpeed { get; set; } = 14;
    public SwitchSpeed TabRepeat { get; set; } = SwitchSpeed.Normal;
    public SwitchSpeed TaskbarRepeat { get; set; } = SwitchSpeed.Normal;
    public HashSet<Feature> Disabled { get; set; } = [];
    public List<Mapping> Bindings { get; set; } = Defaults();

    public static List<Mapping> Defaults() =>
    [
        new(PadKey.LeftStick, Output.System(ActionKind.Pointer)),
        new(PadKey.RightStick, Output.System(ActionKind.Pointer)),
        new(PadKey.LT, Output.Mouse(MouseKey.Left)), new(PadKey.RT, Output.Mouse(MouseKey.Right)),
        new(PadKey.A, Output.Key(13)), new(PadKey.B, Output.Key(27)), new(PadKey.X, Output.Key(8)),
        new(PadKey.Y, Output.Key(32)), new(PadKey.Up, Output.Key(38)), new(PadKey.Down, Output.Key(40)),
        new(PadKey.Left, Output.Key(37)), new(PadKey.Right, Output.Key(39)),
        new(PadKey.View, Output.Mouse(MouseKey.Back)), new(PadKey.Menu, Output.Mouse(MouseKey.Forward)),
        new(PadKey.L3, Output.System(ActionKind.FocusEditor)), new(PadKey.R3, Output.Key(0x12, 13)),
        new(PadKey.LB, Output.System(ActionKind.WindowPicker)),
        new(PadKey.LB | PadKey.Left, Output.System(ActionKind.PreviousTab)),
        new(PadKey.LB | PadKey.Right, Output.System(ActionKind.NextTab)),
        new(PadKey.LB | PadKey.Up, Output.System(ActionKind.CloseTab)),
        new(PadKey.LB | PadKey.Down, Output.System(ActionKind.ReopenTab)),
        new(PadKey.RB | PadKey.Left, Output.System(ActionKind.PreviousApp)),
        new(PadKey.RB | PadKey.Right, Output.System(ActionKind.NextApp)),
        new(PadKey.RB | PadKey.Up, Output.System(ActionKind.PreviousWindow)),
        new(PadKey.RB | PadKey.Down, Output.System(ActionKind.NextWindow)),
        new(PadKey.RB | PadKey.RightStick, Output.System(ActionKind.Scroll))
    ];

    // Null means the action has no navigation repeat. Zero is an explicit opt-out.
    public int? SwitchIntervalMs(ActionKind kind) => kind switch
    {
        ActionKind.PreviousTab or ActionKind.NextTab =>
            TabRepeat switch { SwitchSpeed.Slow => 260, SwitchSpeed.Normal => 160, SwitchSpeed.Fast => 100, _ => 0 },
        ActionKind.PreviousApp or ActionKind.NextApp or ActionKind.PreviousWindow or ActionKind.NextWindow =>
            TaskbarRepeat switch { SwitchSpeed.Slow => 450, SwitchSpeed.Normal => 300, SwitchSpeed.Fast => 200, _ => 0 },
        _ => null
    };
    public Mapping? Find(PadKey key) => Bindings.FirstOrDefault(b => b.Source == key);
    public bool Active(Mapping binding) => binding.Enabled && (binding.Target.FeatureGroup is not Feature f || !Disabled.Contains(f));
    public void Verify()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 40 || Left?.Valid() != true || Right?.Valid() != true
            || !(TriggerUp >= .01f && TriggerDown <= .98f && TriggerDown - TriggerUp >= .009f)
            || WheelSpeed is < 1 or > 60 || !Enum.IsDefined(TabRepeat) || !Enum.IsDefined(TaskbarRepeat)
            || Disabled == null || !Disabled.All(Enum.IsDefined)
            || Bindings == null || Bindings.Count > 200
            || Bindings.Any(b => b?.Target?.ValidFor(b.Source) != true)
            || Bindings.Select(x => x.Source).Distinct().Count() != Bindings.Count)
            throw new InvalidDataException("方案包含不支持的绑定、重复输入或超出范围的设置。");
    }
}
