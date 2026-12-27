using System.Diagnostics;
using System.Collections.Concurrent;

namespace PadDesk;

internal readonly record struct InputSnapshot(int Slot, PadFrame Frame, PadKey Buttons, Battery Battery,
    bool Waiting, bool Picking, bool Paused, float LeftFloor = 0, float RightFloor = 0, PadKey Blocked = 0)
{
    public bool Connected => Slot >= 0;
    public PadKey Active(Profile profile) => Connected ? Buttons | (Frame.ActiveSticks(profile, LeftFloor, RightFloor) & ~Blocked) : PadKey.None;
    // The dashboard can ignore sensor jitter. Recording and calibration read the original frame.
    public InputSnapshot ForOverview(Profile profile)
    {
        if (!Connected) return this;
        var left = profile.Left;
        var right = profile.Right;
        return this with
        {
            Frame = Frame with
            {
                Left = left.Outside(Frame.Left, LeftFloor) ? Frame.Left : new(left.CenterX, left.CenterY),
                Right = right.Outside(Frame.Right, RightFloor) ? Frame.Right : new(right.CenterX, right.CenterY),
                LT = Frame.LT <= profile.TriggerUp ? 0 : Frame.LT,
                RT = Frame.RT <= profile.TriggerUp ? 0 : Frame.RT
            }
        };
    }
    public static InputSnapshot Empty => new(-1, default, default, Battery.Offline, false, false, false);
}

internal sealed class InputHost : IDisposable
{
    enum Preview { None, Overview, Raw }
    internal delegate bool TryRead(int slot, out PadFrame frame);
    sealed record Config(Profile Profile, bool Enabled, bool Reconnect, bool SayIt);
    volatile Config desired;
    readonly TryRead read;
    readonly Func<int, Battery> power;
    readonly IOutput output;
    readonly Action<string> error;
    readonly Action resetDesktop;
    readonly Action? statusChanged;
    readonly object sync = new();
    readonly AutoResetEvent wake = new(false);
    readonly ConcurrentQueue<bool> rightAlt = new();
    readonly Thread thread;
    volatile bool quit;
    volatile Preview preview;
    bool previewDirty;
    double nextPreview;
    int paused, suspended, probe = 1;
    InputSnapshot snapshot = InputSnapshot.Empty;

    public InputSnapshot Status { get { lock (sync) return snapshot; } }
    public InputHost(Settings s, IOutput output, Action<string> error, Action? resetDesktop = null,
        TryRead? read = null, Func<int, Battery>? power = null, Action? statusChanged = null)
    {
        this.read = read ?? XInput.Read;
        this.power = power ?? XInput.Power;
        this.output = output;
        this.error = error;
        this.resetDesktop = resetDesktop ?? (() => { });
        this.statusChanged = statusChanged;
        desired = ReadConfig(s);
        thread = new Thread(Run) { IsBackground = true, Name = "PadDesk · Input" };
        thread.Start();
    }
    static Config ReadConfig(Settings s) => new(SettingsStore.Clone(s.Current), s.General.Enabled,
        s.General.AutoReconnect, s.General.SayItCompatibility);
    internal bool PostRightAlt(bool down)
    {
        if (quit || (down && (!desired.Enabled || !desired.SayIt ||
            Volatile.Read(ref paused) != 0 || Volatile.Read(ref suspended) != 0))) return false;
        rightAlt.Enqueue(down);
        wake.Set();
        return true;
    }
    public void Configure(Settings s)
    {
        desired = ReadConfig(s);
        wake.Set();
    }
    public void Probe() { Interlocked.Exchange(ref probe, 1); wake.Set(); }

    public void SetLivePreview(bool visible, bool raw = false)
    {
        var mode = !visible ? Preview.None : raw ? Preview.Raw : Preview.Overview;
        if (preview == mode) return;
        preview = mode;
        wake.Set();
    }

    // Only this worker writes snapshots. Publish status edges immediately and
    // coalesce visual changes to 30 Hz, including the last change in a burst.
    void Publish(InputSnapshot next, Profile profile, double now)
    {
        var before = snapshot;
        var view = preview;
        bool status = before.Slot != next.Slot || before.Battery != next.Battery ||
            before.Paused != next.Paused || before.Waiting != next.Waiting;
        if (next != before)
        {
            lock (sync) snapshot = next;
            if (view == Preview.Raw || (view == Preview.Overview && !previewDirty &&
                next.ForOverview(profile) != before.ForOverview(profile))) previewDirty = true;
        }
        if (view == Preview.None) previewDirty = false;
        if (!status && (!previewDirty || now < nextPreview)) return;
        nextPreview = now + .033;
        previewDirty = false;
        statusChanged?.Invoke();
    }

    sealed class PauseLease(InputHost owner, bool suspend) : IDisposable
    {
        int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 1) return;
            if (suspend) Interlocked.Decrement(ref owner.suspended);
            else Interlocked.Decrement(ref owner.paused);
            if (!owner.quit) owner.wake.Set();
        }
    }
    public IDisposable Pause()
    {
        Interlocked.Increment(ref paused);
        wake.Set();
        return new PauseLease(this, false);
    }

    // Unlike a recording pause, a locked or suspended session needs no live view.
    public IDisposable Suspend()
    {
        Interlocked.Increment(ref suspended);
        wake.Set();
        return new PauseLease(this, true);
    }

    void Run()
    {
        Mapper? mapper = null;
        var keys = new SayItKeys(output);
        try
        {
            using var timer = new SampleTimer(wake);
            bool wasPaused = false;
            int slot = -1;
            Config? current = null;
            var battery = Battery.Offline;
            var clock = Stopwatch.StartNew();
            double nextBattery = 0, activeUntil = 0, nextProbe = 0;
            double nextDeadline = 0, previousInterval = 0;
            PadKey rawKeys = 0;
            while (!quit)
            {
                double start = clock.Elapsed.TotalSeconds;
                var config = desired;
                bool capture = Volatile.Read(ref paused) > 0;
                bool sleeping = Volatile.Read(ref suspended) > 0;
                bool pause = sleeping || capture || !config.Enabled;
                if (config != current || wasPaused != pause)
                {
                    mapper?.Reset();
                    resetDesktop();
                    if (config != current) mapper = new Mapper(config.Profile, keys, WindowsOutput.ReadRepeat());
                    current = config;
                    wasPaused = pause;
                    rawKeys = 0;
                    activeUntil = start + .4;
                }
                if (pause || !config.SayIt) keys.Keyboard(false);
                while (rightAlt.TryDequeue(out bool down))
                    if (!pause && config.SayIt) keys.Keyboard(down);
                if (sleeping)
                {
                    Publish(snapshot with { Paused = true, Picking = false, Waiting = false, Buttons = 0, Frame = default }, config.Profile, start);
                    wake.WaitOne();
                    continue;
                }
                if (output is WindowsOutput win) win.RetryReleases();
                bool forced = Interlocked.Exchange(ref probe, 0) != 0;
                PadFrame state = default;
                if (slot >= 0 && !read(slot, out state))
                {
                    mapper!.Reset();
                    resetDesktop();
                    battery = Battery.Offline;
                    slot = -1;
                    rawKeys = 0;
                    nextProbe = start + .75;
                }
                if (slot < 0 && (forced || (config.Reconnect && start >= nextProbe)))
                {
                    nextProbe = start + 1;
                    for (int i = 0; i < 4; i++)
                        if (read(i, out state)) { slot = i; nextBattery = 0; activeUntil = start + .4; break; }
                }
                if (slot >= 0)
                {
                    if (start >= nextBattery)
                    {
                        battery = power(slot);
                        nextBattery = start + 30;
                    }
                    if (!pause) mapper!.Step(in state, start);
                    rawKeys = pause ? Mapper.ReadButtons(state, rawKeys, config.Profile) : mapper!.Buttons;
                    if (!pause && !mapper!.IsIdle) activeUntil = start + .65;
                }
                var next = new InputSnapshot(slot, state, rawKeys, battery,
                    !pause && slot >= 0 && mapper!.WaitingForNeutral, mapper!.Selecting, pause,
                    mapper.LeftFloor, mapper.RightFloor, pause ? 0 : mapper.BlockedSticks);
                Publish(next, config.Profile, start);
                if (slot < 0 && !config.Reconnect && output is not WindowsOutput { HasPendingReleases: true })
                {
                    wake.WaitOne();
                    continue;
                }
                // Keep active and first-press cadence unchanged. Disabled mapping
                // needs only a connection check, except during recording/live preview.
                double interval = slot < 0 ? 1000 : capture ? 8 : !config.Enabled ? (preview != Preview.None ? 32 : 1000)
                    : start < activeUntil ? 4 : 12;
                // Anchor deadlines to the sampling clock. A timer overshoot must not
                // extend every subsequent 4 ms period. Never busy-spin to catch up.
                double currentMs = clock.Elapsed.TotalMilliseconds;
                if (interval != previousInterval || Math.Abs(currentMs - nextDeadline) > interval * .8)
                    nextDeadline = currentMs;
                previousInterval = interval;
                nextDeadline += interval;
                timer.Wait(Math.Max(.1, nextDeadline - currentMs));
            }
        }
        catch (Exception ex)
        {
            Log.Error("输入服务异常", ex);
            error("输入服务已停止，请重新启动 PadDesk。");
        }
        finally
        {
            mapper?.Reset();
            keys.Keyboard(false);
            if (output is WindowsOutput w) w.RetryReleases();
            resetDesktop();
            lock (sync) snapshot = InputSnapshot.Empty;
            if (!quit) statusChanged?.Invoke();
        }
    }
    public void Dispose()
    {
        if (quit) return;
        quit = true;
        wake.Set();
        if (thread.Join(2000)) wake.Dispose();
    }
}
