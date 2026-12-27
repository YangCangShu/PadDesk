using System.Numerics;

namespace PadDesk.Core;

public enum DesktopPhase { Press, Repeat, Release }

public interface IOutput
{
    void Key(int vk, bool down);
    void Mouse(MouseKey button, bool down);
    void Move(int x, int y);
    void Wheel(int steps, bool horizontal);
    void Desktop(ActionKind kind, DesktopPhase phase = DesktopPhase.Press);
}

public readonly record struct RepeatTiming(double Delay = .5, double Interval = .04);

/// <summary>Single-threaded, time-based evaluator. No OS calls or per-frame allocations.</summary>
public sealed class Mapper
{
    // Only learn at a re-arm boundary. A light push during normal operation must
    // never be mistaken for a new centre. The user's calibration stays untouched.
    struct RestGuard
    {
        Vector2 anchor;
        double since;
        int samples;
        public float Floor { get; private set; }

        public bool Ready(Vector2 raw, StickSettings settings, double now)
        {
            var v = settings.Calibrated(raw);
            float radius = v.Length();
            if (radius <= Math.Max(settings.DeadZone, Floor)) { samples = 0; return true; }
            if (radius > .18f) { samples = 0; return false; }
            if (samples == 0 || Vector2.DistanceSquared(anchor, v) > .012f * .012f)
            {
                anchor = v;
                since = now;
                samples = 1;
                return false;
            }
            if (++samples < 6 || now - since < .18) return false;
            Floor = Math.Max(anchor.Length(), radius) + .012f;
            samples = 0;
            return true;
        }
    }
    RestGuard leftRest, rightRest;
    public float LeftFloor => leftRest.Floor;
    public float RightFloor => rightRest.Floor;
    public PadKey BlockedSticks => axisBlocked;
    sealed class Rule(Mapping map, Profile profile)
    {
        public readonly PadKey Mask = map.Source;
        public readonly Output Target = map.Target;
        public readonly double SwitchInterval = (profile.SwitchIntervalMs(map.Target.Kind) ?? 0) / 1000d;
        public bool Active;
        public bool Want;
        public bool Defer;
        public bool SharedPicker;
        public bool Pending;
        public double Due;
        public double Next;
        public readonly bool IsCombo = Pad.Count(map.Source) > 1;
    }
    readonly Rule[] rules;
    readonly Rule[] axes;
    readonly Profile profile;
    readonly IOutput output;
    readonly RepeatTiming repeat;
    readonly int[] held = new int[264];
    readonly int[] releaseOrder = new int[264];
    int heldCount;
    PadKey consumed, axisBlocked = Pad.Sticks;
    const PadKey Directions = PadKey.Left | PadKey.Right | PadKey.Up | PadKey.Down;
    double lastTime = double.NaN;
    Vector2 filteredL, filteredR;
    double xRest, yRest, scrollRest;
    int dir;
    double nextNav;
    bool pickerCancelled;
    Rule? picker;
    PadKey lastL, lastR;
    public bool WaitingForNeutral { get; private set; } = true;
    public bool IsIdle { get; private set; }
    public bool Selecting => picker != null && !pickerCancelled;
    public PadKey Buttons { get; private set; }

    public Mapper(Profile profile, IOutput output, RepeatTiming? repeat = null)
    {
        profile.Verify();
        this.profile = profile;
        this.output = output;
        this.repeat = repeat ?? new RepeatTiming(.5, .04);
        var items = profile.Bindings.Where(profile.Active).OrderByDescending(b => Pad.Count(b.Source))
            .ThenBy(b => (uint)b.Source).Select(b => new Rule(b, profile)).ToArray();
        rules = items.Where(i => !i.Target.IsAxis).ToArray();
        axes = items.Where(i => i.Target.IsAxis).ToArray();
        // An unbound modifier (RB in the stock layout) doesn't delay a normal key.
        // When both keys have their own bindings, allow a short chord window in either order.
        var singles = rules.Where(r => !r.IsCombo).Aggregate(PadKey.None, (mask, r) => mask | r.Mask);
        foreach (var r in rules)
            r.SharedPicker = !r.IsCombo && r.Target.Kind == ActionKind.WindowPicker
                && rules.Any(c => c.IsCombo && (c.Mask & r.Mask) != 0);
        var shared = rules.Where(r => r.SharedPicker).Aggregate(PadKey.None, (mask, r) => mask | r.Mask);
        foreach (var r in rules.Where(r => !r.IsCombo))
            r.Defer = rules.Any(c => c.IsCombo && (c.Mask & shared) == 0 && (c.Mask & r.Mask) != 0 && (singles & c.Mask) == c.Mask)
                || axes.Any(c => c.IsCombo && (c.Mask & r.Mask) != 0);
    }

    public static PadKey ReadButtons(in PadFrame data, PadKey previous, Profile p)
    {
        var buttons = data.Buttons & (Pad.Physical & ~Pad.Triggers);
        if ((previous & PadKey.LT) != 0 ? data.LT > p.TriggerUp : data.LT >= p.TriggerDown) buttons |= PadKey.LT;
        if ((previous & PadKey.RT) != 0 ? data.RT > p.TriggerUp : data.RT >= p.TriggerDown) buttons |= PadKey.RT;
        return buttons;
    }

    void Send(int code, bool down)
    {
        if (code > 256) output.Mouse((MouseKey)(code - 256), down);
        else output.Key(code, down);
    }
    // Legacy Alt and explicit left Alt drive the same physical key. Retain the
    // original down code for key-up even when another binding releases last.
    static int HoldSlot(int code) => code == 0x12 ? 0xA4 : code;
    void Press(int code)
    {
        if (held[HoldSlot(code)]++ != 0) return;
        releaseOrder[heldCount++] = code;
        Send(code, true);
    }
    void Release(int code)
    {
        int slot = HoldSlot(code);
        if (held[slot] == 0 || --held[slot] != 0) return;
        for (int i = heldCount - 1; i >= 0; --i)
        {
            if (HoldSlot(releaseOrder[i]) != slot) continue;
            code = releaseOrder[i];
            Array.Copy(releaseOrder, i + 1, releaseOrder, i, heldCount - i - 1);
            --heldCount;
            break;
        }
        Send(code, false);
    }
    void Tap(int code) { Press(code); Release(code); }

    void CancelPicker()
    {
        if (!Selecting) return;
        Tap(0x1B);
        Release(0x12);
        pickerCancelled = true;
        axisBlocked |= PadKey.LeftStick;
        dir = 0;
    }
    void Start(Rule r, double time)
    {
        r.Active = true;
        r.Next = time + (r.SwitchInterval > 0 ? .45 : repeat.Delay);
        var target = r.Target;
        switch (target.Kind)
        {
            case ActionKind.Keys:
                foreach (int vk in target.Keys) Press(vk);
                break;
            case ActionKind.Mouse: Press(256 + target.Value); break;
            case ActionKind.Wheel:
            case ActionKind.HorizontalWheel:
                output.Wheel(target.Value, target.Kind == ActionKind.HorizontalWheel); break;
            case ActionKind.WindowPicker:
                if (picker != null) break;
                picker = r;
                pickerCancelled = false;
                dir = 0;
                Press(0x12);
                Tap(0x09);
                nextNav = time + .12;
                break;
            default: output.Desktop(target.Kind); break;
        }
    }
    void Stop(Rule r)
    {
        r.Active = false;
        var target = r.Target;
        if (r.SwitchInterval > 0) output.Desktop(target.Kind, DesktopPhase.Release);
        switch (target.Kind)
        {
            case ActionKind.Keys:
                for (int i = target.Keys.Length - 1; i >= 0; i--) Release(target.Keys[i]);
                break;
            case ActionKind.Mouse: Release(256 + target.Value); break;
            case ActionKind.WindowPicker when picker == r:
                if (!pickerCancelled) Release(0x12);
                // Both axes were suspended during selection. Re-arm both before
                // routing any residual movement to the newly focused window.
                axisBlocked |= Pad.Sticks;
                picker = null;
                dir = 0;
                break;
        }
    }
    void Repeat(Rule r, double now)
    {
        if (r.Next > now) return;
        if (r.SwitchInterval > 0)
        {
            // Never catch up missed ticks in a burst after a slow frame.
            r.Next = now + r.SwitchInterval;
            output.Desktop(r.Target.Kind, DesktopPhase.Repeat);
            return;
        }
        if (!r.Target.Repeat) return;
        r.Next = now + repeat.Interval;
        if (r.Target.Kind == ActionKind.Keys) output.Key(r.Target.Keys[^1], true);
        if (r.Target.Kind is ActionKind.Wheel or ActionKind.HorizontalWheel)
            output.Wheel(r.Target.Value, r.Target.Kind == ActionKind.HorizontalWheel);
    }

    public void Reset()
    {
        CancelPicker();
        while (heldCount > 0)
        {
            int code = releaseOrder[--heldCount];
            held[HoldSlot(code)] = 0;
            Send(code, false);
        }
        foreach (var rule in rules)
        {
            if (rule.Active && rule.SwitchInterval > 0) Stop(rule);
            rule.Active = rule.Want = rule.Pending = false;
        }
        consumed = Buttons = lastL = lastR = 0;
        axisBlocked = Pad.Sticks;
        leftRest = rightRest = default;
        filteredL = filteredR = default;
        xRest = yRest = scrollRest = 0;
        lastTime = double.NaN;
        picker = null;
        pickerCancelled = false;
        IsIdle = false;
        WaitingForNeutral = true;
    }

    // A chord owns both inputs until each is released. Releasing RB first must not emit a stray arrow.
    public void Step(in PadFrame frame, double now)
    {
        double dt = double.IsNaN(lastTime) ? 0 : Math.Clamp(now - lastTime, 0, .04);
        lastTime = now;
        var previous = Buttons;
        Buttons = ReadButtons(frame, previous, profile);
        // Releasing all buttons disarms stale clicks. Each stick then returns
        // independently, so one drifting axis cannot disable the entire controller.
        if (WaitingForNeutral && !frame.Released(profile)) return;
        if ((axisBlocked & PadKey.LeftStick) != 0 && leftRest.Ready(frame.Left, profile.Left, now))
            axisBlocked &= ~PadKey.LeftStick;
        if ((axisBlocked & PadKey.RightStick) != 0 && rightRest.Ready(frame.Right, profile.Right, now))
            axisBlocked &= ~PadKey.RightStick;
        if (WaitingForNeutral) { WaitingForNeutral = false; return; }

        var down = Buttons;
        var activeSticks = frame.ActiveSticks(profile, LeftFloor, RightFloor) & ~axisBlocked;
        // Always process the first neutral frame: it releases held keys, finishes
        // chords and clears motion. Later neutral samples only advance the clock
        // and the rest guards above. A stationary *held* input still needs ticks.
        bool idle = down == 0 && activeSticks == 0;
        if (idle && IsIdle) return;
        IsIdle = idle;
        consumed &= down;
        if (picker != null && (down & PadKey.B) != 0 && (previous & PadKey.B) == 0 && (picker.Mask & PadKey.B) == 0)
        {
            CancelPicker();
            consumed |= PadKey.B;
        }
        var chosen = PadKey.None;
        foreach (var axis in axes)
            if (axis.IsCombo && ((down | activeSticks) & axis.Mask) == axis.Mask)
                consumed |= axis.Mask & Pad.Physical;
        foreach (var r in rules)
        {
            r.Want = (down & r.Mask) == r.Mask && (r.Mask & chosen) == 0 && (r.IsCombo || (consumed & r.Mask) == 0);
            if (picker != null && r != picker && (down & picker.Mask) == picker.Mask)
                r.Want = false;
            // Never let a diagonal or rolling from left to up accidentally close a tab.
            // Consume the whole gesture until the D-pad returns to neutral.
            if (r.Want && (r.Target.FeatureGroup is Feature.BrowserTabs or Feature.Taskbar) && (r.Mask & Directions) != 0)
            {
                if (Pad.Count(down & Directions) != 1 || (!r.Active && !r.Pending && (previous & Directions) != 0))
                {
                    consumed |= r.Mask;
                    r.Want = false;
                }
            }
            if (!r.Want) continue;
            if (r.IsCombo) consumed |= r.Mask;
            chosen |= r.Mask;
        }
        foreach (var r in rules)
        {
            if (r.SharedPicker && !r.Active)
            {
                // A shared button must wait for a gesture even after a long hold.
                // A tap alone retains the fast Alt+Tab shortcut.
                if (r.Want && (down & PadKey.B) != 0 && (r.Mask & PadKey.B) == 0)
                {
                    consumed |= r.Mask | PadKey.B;
                    r.Want = false;
                    foreach (var other in rules) if ((other.Mask & PadKey.B) != 0) other.Want = false;
                }
                if (r.Want)
                {
                    if (!r.Pending) r.Due = now + .35;
                    r.Pending = (axisBlocked & PadKey.LeftStick) != 0 ||
                        profile.Left.Calibrated(frame.Left).LengthSquared() < .28f;
                    r.Want = !r.Pending;
                }
                else if (r.Pending)
                {
                    r.Pending = false;
                    if ((down & r.Mask) == 0 && now <= r.Due && picker == null)
                    {
                        Press(0x12); Tap(0x09); Release(0x12);
                        axisBlocked |= activeSticks;
                    }
                }
                continue;
            }
            if (!r.Defer || r.Active) continue;
            if (r.Want)
            {
                if (!r.Pending) { r.Due = now + .075; r.Pending = true; }
                if (now < r.Due) r.Want = false;
                else r.Pending = false;
            }
            else if (r.Pending)
            {
                r.Pending = false;
                // A short standalone tap must still produce a complete press/release pair.
                if ((down & r.Mask) == 0 && picker == null) { Start(r, now); Stop(r); }
            }
        }
        // The picker is modal. Do not send unrelated keyboard commands through a held Alt key.
        Rule? selecting = null;
        foreach (var r in rules)
            if (r.Want && r.Target.Kind == ActionKind.WindowPicker) { selecting = r; break; }
        if (selecting != null)
        {
            consumed |= down & ~selecting.Mask;
            if (picker == null && (down & PadKey.B) != 0 && (selecting.Mask & PadKey.B) == 0)
            {
                // Simultaneous LB+B means cancel before the switcher is shown.
                consumed |= selecting.Mask;
                selecting.Want = false;
            }
            foreach (var r in rules) if (r != selecting) r.Want = r.Pending = false;
        }
        foreach (var r in rules) if (r.Active && !r.Want) Stop(r);
        foreach (var r in rules)
        {
            if (!r.Want) continue;
            if (!r.Active) Start(r, now);
            else Repeat(r, now);
        }
        if (Selecting && (axisBlocked & PadKey.LeftStick) == 0) Navigate(frame.Left, now);
        var motion = ResolveAxis(PadKey.LeftStick, frame.Left, profile.Left, LeftFloor, ref filteredL, ref lastL, dt)
            + ResolveAxis(PadKey.RightStick, frame.Right, profile.Right, RightFloor, ref filteredR, ref lastR, dt);
        if (motion == Vector2.Zero)
        {
            xRest = yRest = 0;
            return;
        }
        float cap = Math.Max(profile.Left.Speed, profile.Right.Speed);
        if (motion.LengthSquared() > cap * cap) motion = Vector2.Normalize(motion) * cap;
        xRest += motion.X * dt;
        yRest -= motion.Y * dt;
        int dx = (int)xRest, dy = (int)yRest;
        if (dx != 0 || dy != 0)
        {
            xRest -= dx; yRest -= dy;
            output.Move(dx, dy);
        }
    }
    Vector2 ResolveAxis(PadKey axis, Vector2 raw, StickSettings settings, float floor, ref Vector2 smooth, ref PadKey last, double dt)
    {
        Rule? use = null;
        foreach (var r in axes)
            if ((r.Mask & axis) != 0 && (r.Mask & (Buttons | axis)) == r.Mask) { use = r; break; }
        var mask = use?.Mask ?? PadKey.None;
        if (mask != last)
        {
            if (Pad.Count(last) > 1 && settings.Outside(raw, floor)) axisBlocked |= axis;
            smooth = default;
            if (Pad.Count(last) > 1 || Pad.Count(mask) > 1) scrollRest = 0;
            last = mask;
        }
        if (use == null || (axisBlocked & axis) != 0 || picker != null)
        {
            smooth = default;
            return default;
        }
        var input = settings.Direction(raw, floor);
        if (input == Vector2.Zero)
        {
            if (use.Target.Kind == ActionKind.Scroll) scrollRest = 0;
            smooth = default;
            return default;
        }
        smooth = settings.SmoothingMs == 0 ? input :
            Vector2.Lerp(smooth, input, 1f - MathF.Exp((float)(-1000 * dt / settings.SmoothingMs)));
        if (use.Target.Kind == ActionKind.Pointer) return smooth * settings.Speed;
        if (smooth.Y * scrollRest < 0) scrollRest = 0;
        scrollRest += smooth.Y * profile.WheelSpeed * dt;
        int steps = (int)scrollRest;
        if (steps != 0) { output.Wheel(steps, false); scrollRest -= steps; }
        return default;
    }

    void Navigate(Vector2 left, double now)
    {
        var v = profile.Left.Calibrated(left);
        if (v.LengthSquared() < .10f) { dir = 0; return; }
        if (v.LengthSquared() < .28f) return;
        int newDir = Math.Abs(v.X) >= Math.Abs(v.Y) ? (v.X > 0 ? 39 : 37) : (v.Y > 0 ? 38 : 40);
        if (now < nextNav && (dir == newDir || dir == 0)) return;
        Tap(newDir);
        nextNav = now + (dir == newDir ? .14 : .36);
        dir = newDir;
    }
}
