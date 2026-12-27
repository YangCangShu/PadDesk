using System.Diagnostics;

namespace PadDesk;

internal readonly record struct InputSnapshot(int Slot, PadFrame Frame, PadKey Buttons, Battery Battery,
    bool Waiting, bool Picking, bool Paused, float LeftFloor = 0, float RightFloor = 0, PadKey Blocked = 0)
{
    public bool Connected => Slot >= 0;
    public PadKey Active(Profile profile) => Connected ? Buttons | (Frame.ActiveSticks(profile, LeftFloor, RightFloor) & ~Blocked) : PadKey.None;
    public static InputSnapshot Empty => new(-1, default, default, Battery.Offline, false, false, false);
}

internal sealed class InputHost : IDisposable
{
    internal delegate bool TryRead(int slot, out PadFrame frame);
    sealed record Config(Profile Profile, bool Enabled, bool Reconnect);
    volatile Config desired;
    readonly TryRead read;
    readonly Func<int, Battery> power;
    readonly IOutput output;
    readonly Action<string> error;
    readonly Action resetDesktop;
    readonly object sync = new();
    readonly AutoResetEvent wake = new(false);
    readonly Thread thread;
    volatile bool quit;
    int paused, probe = 1;
    InputSnapshot snapshot = InputSnapshot.Empty;

    public InputSnapshot Status { get { lock (sync) return snapshot; } }
    public InputHost(Settings s, IOutput output, Action<string> error, Action? resetDesktop = null,
        TryRead? read = null, Func<int, Battery>? power = null)
    {
        this.read = read ?? XInput.Read;
        this.power = power ?? XInput.Power;
        this.output = output;
        this.error = error;
        this.resetDesktop = resetDesktop ?? (() => { });
        desired = ReadConfig(s);
        thread = new Thread(Run) { IsBackground = true, Name = "PadDesk · Input" };
        thread.Start();
    }
    static Config ReadConfig(Settings s) => new(SettingsStore.Clone(s.Current), s.General.Enabled, s.General.AutoReconnect);
    public void Configure(Settings s)
    {
        desired = ReadConfig(s);
        wake.Set();
    }
    public void Probe() { Interlocked.Exchange(ref probe, 1); wake.Set(); }

    sealed class PauseLease(InputHost owner) : IDisposable
    {
        int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 1) return;
            Interlocked.Decrement(ref owner.paused);
            if (!owner.quit) owner.wake.Set();
        }
    }
    public IDisposable Pause()
    {
        Interlocked.Increment(ref paused);
        wake.Set();
        return new PauseLease(this);
    }

    void Run()
    {
        Mapper? mapper = null;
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
                bool pause = Volatile.Read(ref paused) > 0 || !config.Enabled;
                if (config != current || wasPaused != pause)
                {
                    mapper?.Reset();
                    resetDesktop();
                    if (config != current) mapper = new Mapper(config.Profile, output, WindowsOutput.ReadRepeat());
                    current = config;
                    wasPaused = pause;
                    rawKeys = 0;
                    activeUntil = start + .4;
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
                    if (!state.Released(config.Profile) || state.ActiveSticks(config.Profile, mapper!.LeftFloor, mapper.RightFloor) != 0)
                        activeUntil = start + .65;
                }
                lock (sync) snapshot = new(slot, state, rawKeys, battery,
                    !pause && slot >= 0 && mapper!.WaitingForNeutral, mapper!.Selecting, pause,
                    mapper.LeftFloor, mapper.RightFloor, pause ? 0 : mapper.BlockedSticks);
                double interval = slot < 0 ? 1000 : start < activeUntil ? 4 : 12;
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
            if (output is WindowsOutput w) w.RetryReleases();
            resetDesktop();
            lock (sync) snapshot = InputSnapshot.Empty;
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
