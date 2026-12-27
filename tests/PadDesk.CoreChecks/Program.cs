using PadDesk.Core;
using System.Diagnostics;
using System.Numerics;
using static PadDesk.Core.PadKey;

internal static class Program
{
    static int passed;
    static int Main()
    {
        try
        {
            var defaults = new Settings();
            Assert(!defaults.General.ShowManualStart && defaults.General.SayItCompatibility &&
                defaults.General.Language == InterfaceLanguage.System && defaults.General.Placement == null);
            Assert(defaults.Current.Left is { Speed: 1500, DeadZone: .01f } &&
                defaults.Current.Right is { Speed: 3800, DeadZone: .01f });
            Run("Default click sharing, F, Enter and F13", (m, o) =>
            {
                m.Step(new(A), .1); m.Step(new(A, 1), .2); m.Step(new(0, 1), .3);
                o.Expect("Left+"); m.Step(default, .4); o.Expect("Left-");
                m.Step(new(X), .5); m.Step(new(X), 1.2); m.Step(default, 1.3);
                m.Step(new(View), 1.4); m.Step(default, 1.5); m.Step(new(Menu), 1.6); m.Step(default, 1.7);
                o.Expect("70+", "70-", "13+", "13-", "124+", "124-");
            });
            Run("Neutral gate and complete mouse Down/Hold/Up", (m, o) =>
            {
                m.Reset();
                m.Step(new(A, .8f), 0); m.Step(new(0, .5f), .1);
                o.Expect(); m.Step(default, .2);
                m.Step(new(0, .30f), .3); m.Step(new(0, .18f), .4); m.Step(new(0, .15f), .5);
                o.Expect("Left+"); m.Step(new(0, .10f), .6); o.Expect("Left-");
                m.Step(new(0, 0, 1), .7); m.Step(default, .75); o.Expect("Right+", "Right-");
            });
            Run("Idle ticks keep time and never suppress the first press or final release", (m, o) =>
            {
                var drift = new PadFrame(0, Left: new(.008f, .004f), Right: new(-.003f, .006f));
                for (int i = 1; i <= 500; i++) m.Step(drift, i * .012);
                Assert(m.IsIdle && o.X == 0 && o.Y == 0);
                var drag = new PadFrame(0, 1, Right: Vector2.UnitX);
                m.Step(drag, 6.012);
                Assert(!m.IsIdle && o.X is 45 or 46);
                int first = o.X;
                for (int i = 1; i <= 100; i++) m.Step(drag, 6.012 + i * .004);
                Assert(o.X - first is >= 1519 and <= 1521);
                m.Step(default, 6.416); m.Step(default, 6.420);
                o.Expect("Left+", "Left-");
                Assert(m.IsIdle);
                m.Step(new(Left), 7); m.Step(new(Left), 7.51); m.Step(default, 7.52);
                o.Expect("37+", "37+", "37-");
                m.Reset();
                Assert(!m.IsIdle && m.WaitingForNeutral);
            });
            var sensitive = new Profile
            {
                Left = new() { DeadZone = .01f, Speed = 1500 },
                Right = new() { DeadZone = .01f, Speed = 3800 }
            };
            var rest = new PadFrame(0, Left: new(.0818f, .0075f), Right: new(.0601f, -.0546f));
            Run("1% dead zones: stable offset arms without idle drift or rewriting settings", (m, o) =>
            {
                m.Reset();
                for (int i = 0; i <= 250; i++) m.Step(rest, i * .004);
                Assert(!m.WaitingForNeutral && m.BlockedSticks == None && o.X == 0 && o.Y == 0);
                Assert(m.LeftFloor > .08f && m.RightFloor > .08f && sensitive.Left.DeadZone == .01f);
                m.Step(rest with { Right = Vector2.UnitX }, 1.01);
                int x = o.X;
                Assert(x >= 37);
                m.Step(rest with { Left = Vector2.UnitY }, 1.02);
                Assert(o.Y <= -14 && o.X == x);
                m.Step(rest with { LT = 1 }, 1.03);
                m.Step(rest, 1.04);
                o.Expect("Left+", "Left-");
                m.Reset();
                m.Step(default, 1.1);
                Assert(m.LeftFloor == 0 && m.RightFloor == 0);
                for (int i = 1; i <= 100; i++) m.Step(new(0, Right: new(.06f,0)), 1.1 + i * .004);
                Assert(o.X > x && m.RightFloor == 0);
            }, sensitive);
            Run("Held axis cannot move on reconnect or disable the other axis", (m, o) =>
            {
                m.Reset();
                var held = new PadFrame(0, Left: Vector2.UnitX);
                for (int i=0; i<100; i++) m.Step(held, i * .01);
                Assert(m.BlockedSticks == LeftStick && o.X == 0);
                m.Step(held with { Right = Vector2.UnitY, Buttons = View }, 1);
                m.Step(held, 1.01);
                o.Expect("13+", "13-");
                Assert(o.X == 0 && o.Y < 0);
                m.Step(default, 1.02);
                m.Step(held, 1.03);
                Assert(o.X > 0);
            }, sensitive);
            Run("Re-arm after RB and LB with off-centre sticks", (m, o) =>
            {
                m.Step(new(RB, Right: Vector2.UnitY), .01);
                m.Step(new(0, Right: Vector2.UnitY), .02);
                m.Step(new(LB), .03);
                m.Step(rest, .04);
                for (int i=1;i<=100;i++) m.Step(rest,.04+i*.01);
                Assert(m.BlockedSticks == None && o.X == 0 && o.Y == 0);
                m.Step(rest with { Right = Vector2.UnitX }, 1.05);
                Assert(o.X>0);
            }, sensitive);
            Run("Exact threshold and calibrated travel", (m, o) =>
            {
                m.Step(new(0, .24f), .1); m.Step(new(0, .12f), .2); o.Expect("Left+", "Left-");
                var settings = new StickSettings { CenterX = .23f, CenterY = -.15f };
                Assert(!settings.Outside(new(.23f, -.15f)));
                Assert(settings.Direction(new(1, -.15f)).X > .9999f && settings.Direction(new(-1, -.15f)).X < -.9999f);
                settings.FlipY = true;
                Assert(settings.Direction(new(.23f, 1)).Y < -.9999f);
            });
            Run("Separate triggers and safety reset", (m, o) =>
            {
                m.Step(new(0, 1, 1), 0.1); m.Step(new(0, 1, 1, Vector2.UnitX), .2);
                Assert(o.X > 0); m.Reset(); m.Reset();
                o.Expect("Left+", "Right+", "Right-", "Left-");
                m.Step(new(A), 1); o.Expect();
            });
            var backspace = new Profile();
            Remap.Apply(backspace, X, new(X, Output.Key(8)), CollisionChoice.Replace);
            Run("Key hold and per-key repeat", (m, o) =>
            {
                m.Step(new(View), .2); m.Step(new(View), 1); m.Step(default, 1.2);
                o.Expect("13+", "13-");
                m.Step(new(X), 2); m.Step(new(X), 2.51); m.Step(new(X), 2.56); m.Step(default, 2.6);
                o.Expect("8+", "8+", "8+", "8-");
            }, backspace);
            var alt = new Profile();
            Remap.Apply(alt, Menu, new(Menu, Output.Key(0xA5)), CollisionChoice.Replace);
            Remap.Apply(alt, View, new(View, Output.Key(0xA4)), CollisionChoice.Replace);
            Remap.Apply(alt, A, new(A, Output.Key(0xA5, 13)), CollisionChoice.Replace);
            Run("Menu right Alt hold, independent left Alt, shared chord and reset", (m, o) =>
            {
                m.Step(new(Menu), .1); m.Step(new(Menu), 1); m.Step(new(Menu | View), 1.1);
                m.Step(new(View), 1.2); m.Step(default, 1.3);
                o.Expect("165+", "164+", "165-", "164-");
                m.Step(new(Menu), 2); m.Step(new(Menu | A), 2.1); m.Step(new(A), 2.2); m.Reset();
                o.Expect("165+", "13+", "13-", "165-");
            }, SettingsStore.Clone(alt));
            Run("Legacy Alt and left Alt share a hold without borrowing right Alt", (m, o) =>
            {
                m.Step(new(View), .1); m.Step(new(View | R3), .2); m.Step(new(R3), .3); m.Step(default, .4);
                o.Expect("164+", "13+", "13-", "164-");
                m.Step(new(Menu | R3), .5); m.Step(new(Menu | R3 | View), .6); m.Step(new(View), .7); m.Reset();
                o.Expect("165+", "18+", "13+", "165-", "13-", "18-");
            }, alt);
            var profile = new Profile();
            var chord = new Profile();
            chord.Bindings.Add(new(A | B, Output.Key(17, 67)));
            Run("Chord with both standalone bindings and staggered presses", (m, o) =>
            {
                m.Step(new(A), .1); m.Step(new(A | B), .145); m.Step(new(B), .20); m.Step(default, .25);
                o.Expect("17+", "67+", "67-", "17-");
                m.Step(new(B), .3); m.Step(default, .32); o.Expect("27+", "27-");
                m.Step(new(A), .4); m.Step(new(A), .48); o.Expect("Left+"); m.Step(default, .6); o.Expect("Left-");
                m.Step(new(B), .7); m.Reset(); o.Expect();
            }, chord);
            Remap.Apply(profile, A, new(A, Output.Key(18, 65)), CollisionChoice.Replace);
            Remap.Apply(profile, B, new(B, Output.Key(18, 66)), CollisionChoice.Replace);
            Run("Shared modifiers release once, including on reset", (m, o) =>
            {
                m.Step(new(A), 0.1); m.Step(new(A | B), .2); m.Step(new(B), .3); m.Reset();
                o.Expect("18+", "65+", "66+", "65-", "66-", "18-");
            }, profile);
            Run("LB selection and B cancel", (m, o) =>
            {
                m.Step(new(LB | B), .01); m.Step(new(LB), .03); m.Step(default, .05); o.Expect();
                m.Step(new(LB), .1); m.Step(new(LB, Left: Vector2.UnitX), .15);
                m.Step(new(LB, Left: Vector2.UnitX), .32);
                m.Step(new(LB | B, Left: Vector2.UnitX), .4); m.Step(new(B), .5); m.Step(default, .55);
                Assert(o.X == 0); o.Expect("18+", "9+", "9-", "39+", "39-", "27+", "27-", "18-");
                m.Step(new(LB), .6); m.Step(default, .7); o.Expect("18+", "9+", "9-", "18-");
                m.Step(new(LB), .8); m.Reset(); o.Expect();
                m.Step(default, .9); m.Step(new(LB, Left: Vector2.UnitY), 1);
                m.Reset(); o.Expect("18+", "9+", "9-", "27+", "27-", "18-");
            });
            Run("Hold LB for tab operations without Alt+Tab or arrow leakage", (m, o) =>
            {
                m.Step(new(LB), .1); m.Step(new(LB), 1.4); o.Expect();
                m.Step(new(LB | Left), 1.5); m.Step(new(LB), 1.6);
                m.Step(new(LB | Right), 1.7); m.Step(new(LB), 1.8);
                m.Step(new(LB | Up), 1.9); m.Step(new(LB | Up), 2.9); m.Step(new(LB), 3.0);
                m.Step(new(LB | Down), 3.1); m.Step(new(Down), 3.2); m.Step(default, 3.3);
                o.Expect("PreviousTab", "NextTab", "CloseTab", "ReopenTab");
                m.Step(new(LB | Up), 3.4); m.Step(default, 3.5); o.Expect("CloseTab");
            });
            foreach (var (button, action, interval) in new[]
            {
                (LB | Left, "PreviousTab", .16), (LB | Right, "NextTab", .16),
                (RB | Left, "PreviousApp", .30), (RB | Right, "NextApp", .30),
                (RB | Up, "PreviousWindow", .30), (RB | Down, "NextWindow", .30)
            })
            {
                Run($"Tap, hold, delayed frames and release: {action}", (m, o) =>
                {
                    var held = new PadFrame(button);
                    var shoulder = new PadFrame(button & (LB | RB));
                    m.Step(shoulder, .05); m.Step(held, .1); m.Step(held, .2); m.Step(held, .549);
                    o.Expect(action);
                    m.Step(held, .551); m.Step(held, .55 + interval); o.Expect(action);
                    m.Step(held, .552 + interval); o.Expect(action);
                    m.Step(held, 3); m.Step(held, 3.004); o.Expect(action);
                    m.Step(shoulder, 3.01); m.Step(shoulder, 4); o.Expect();
                    m.Step(held, 4.1); m.Step(new(button & ~(LB | RB)), 4.6);
                    m.Step(new(button & ~(LB | RB)), 5.6); m.Step(default, 6); o.Expect(action);
                    Assert(o.Ends == 2);
                    m.Step(held, 6.1); m.Reset(); m.Step(held, 7); m.Step(default, 8);
                    o.Expect(action); Assert(o.Ends == 3);
                });
            }
            Run("Do not repeat close/reopen even during a long hold", (m, o) =>
            {
                m.Step(new(LB | Up), .1); m.Step(new(LB | Up), 5); m.Step(new(LB), 5.1);
                m.Step(new(LB | Down), 5.2); m.Step(new(LB | Down), 10); m.Step(default, 11);
                o.Expect("CloseTab", "ReopenTab");
            });
            Run("Independent switch speeds and opt-out", (m, o) =>
            {
                m.Step(new(LB | Right), .1); m.Step(new(LB | Right), 1); m.Step(default, 2);
                m.Step(new(RB | Up), 3); m.Step(new(RB | Up), 3.46); m.Step(new(RB | Up), 3.67);
                m.Step(default, 4); o.Expect("NextTab", "PreviousWindow", "PreviousWindow", "PreviousWindow");
            }, new Profile { TabRepeat = SwitchSpeed.Off, TaskbarRepeat = SwitchSpeed.Fast });
            var remappedSwitch = new Profile { TabRepeat = SwitchSpeed.Slow };
            Remap.Apply(remappedSwitch, Left, new(Left, Output.System(ActionKind.PreviousTab)), CollisionChoice.Replace);
            Run("Single remapped direction keeps its own repeat interval", (m, o) =>
            {
                m.Step(new(Left), .1); m.Step(new(Left), .56); m.Step(new(Left), .76);
                o.Expect("PreviousTab", "PreviousTab");
                m.Step(new(Left), .83); m.Step(default, 1); o.Expect("PreviousTab");
            }, remappedSwitch);
            Run("Diagonal cancels active repeats until neutral", (m, o) =>
            {
                m.Step(new(LB | Left), .1); m.Step(new(LB | Left | Up), .6);
                m.Step(new(LB | Up), .8); m.Step(new(LB | Up), 2); m.Step(default, 2.1);
                m.Step(new(RB | Right), 3); m.Step(new(RB | Right | Down), 3.5);
                m.Step(new(RB | Down), 4); m.Step(new(RB | Down), 5); m.Step(default, 6);
                o.Expect("PreviousTab", "NextApp"); Assert(o.Ends == 2);
            });
            Run("Diagonal, rollover and window picker do not close tabs", (m, o) =>
            {
                m.Step(new(LB | Left | Up), .1); m.Step(new(LB | Up), .2); m.Step(default, .3);
                m.Step(new(LB | Right), .4); m.Step(new(LB | Up), .5); m.Step(default, .6);
                o.Expect("NextTab");
                m.Step(new(LB, Left: Vector2.UnitX), .7); m.Step(new(LB | Up), .8); m.Step(default, .9);
                o.Expect("18+", "9+", "9-", "18-");
            });
            Run("Disabling browser controls restores immediate picker", (m, o) =>
            {
                m.Step(new(LB), .1); o.Expect("18+", "9+", "9-");
                m.Step(default, .2); o.Expect("18-");
            }, new Profile { Disabled = [Feature.BrowserTabs] });
            Run("RB combinations suppress underlying actions until release", (m, o) =>
            {
                m.Step(new(RB), .1); m.Step(new(RB | Left), .2); m.Step(new(Left), .3); m.Step(default, .4);
                m.Step(new(RB | Up), .5); m.Step(new(RB), .6); m.Step(new(RB | Down), .7); m.Step(default, .8);
                m.Step(new(Left), .9); m.Step(default, 1);
                o.Expect("PreviousApp", "PreviousWindow", "NextWindow", "37+", "37-");
            });
            Run("Dynamic scroll returns to neutral before pointer resumes", (m, o) =>
            {
                for (int i = 1; i <= 250; i++) m.Step(new(RB, Right: Vector2.UnitY), i * .004);
                Assert(o.Wheels is 13 or 14 && o.Y == 0);
                m.Step(new(0, Right: Vector2.UnitY), 1.04); Assert(o.Y == 0);
                m.Step(default, 1.05); m.Step(new(0, Right: Vector2.UnitY), 1.06); Assert(o.Y < 0);
            });
            Run("One second full right stick and diagonal cap", (m, o) =>
            {
                for (int i = 1; i <= 250; i++) m.Step(new(0, Right: Vector2.UnitX), i * .004);
                Assert(o.X is 3799 or 3800); int original = o.X;
                for (int i = 1; i <= 250; i++) m.Step(new(0, Left: Vector2.One, Right: Vector2.One), 1 + i * .004);
                Assert(Math.Abs(Math.Sqrt(Math.Pow(o.X - original, 2) + Math.Pow(o.Y, 2)) - 3800) < 3);
            });
            Run("Dead zone, subpixel accumulation and opposite axis", (m, o) =>
            {
                for (int i = 1; i <= 500; i++) m.Step(new(0, Left: new(.006f, .006f)), i * .004);
                Assert(o.X == 0 && o.Y == 0);
                for (int i = 1; i <= 500; i++) m.Step(new(0, Left: new(.055f, 0)), 2 + i * .004);
                Assert(o.X is >= 5 and <= 7 && o.Y == 0);
            });
            Run("Feature switches and remapped analog axis", (m, o) =>
            {
                m.Step(new(L3 | LB), .1); m.Step(default, .2); o.Expect();
                m.Step(new(RB | Right), .3); m.Step(default, .4); o.Expect("39+", "39-");
                m.Step(new(RB, Right: Vector2.UnitY), .44); Assert(o.Y < 0);
            }, new Profile { Disabled = [Feature.Focus, Feature.Picker, Feature.Taskbar, Feature.Scrolling] });
            Run("100k randomized input transitions without stuck outputs", (m, o) =>
            {
                var random = new Random(138);
                for (int i = 1; i <= 100000; i++)
                {
                    var key = (PadKey)random.Next(65536);
                    m.Step(new(key, random.NextSingle(), random.NextSingle()), .004 * i);
                    if (i % 137 == 0) { m.Reset(); Assert(o.Held.Count == 0); m.Step(default, .004 * i); }
                    o.Log.Clear();
                }
            });
            TestStorage();
            Bench();
            Console.WriteLine($"PASS: {passed} scenarios");
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
    static void TestStorage()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PadDeskCoreTest-" + Guid.NewGuid().ToString("N"));
        var store = new SettingsStore(directory);
        var s = new Settings();
        try
        {
            s.Current.TabRepeat = SwitchSpeed.Fast; s.Current.TaskbarRepeat = SwitchSpeed.Off;
            store.Save(s); s.Current.Left.Speed = 2200; store.Save(s);
            Assert(store.Load(out var warning).Current.Left.Speed == 2200 && warning == null);
            File.WriteAllText(store.FileName, "bad data");
            Assert(store.Load(out warning).Current.Left.Speed == 1500 && warning != null);
            var export = Path.Combine(directory, "test.json");
            SettingsStore.Export(export, s.Current);
            var p = SettingsStore.Import(export);
            Assert(p.TabRepeat == SwitchSpeed.Fast && p.TaskbarRepeat == SwitchSpeed.Off);
            int defaults = Profile.Defaults().Count;
            Assert(p.Left.Speed == 2200 && p.Bindings.Count == defaults);
            var a = p.Bindings.Single(r => r.Source == A);
            Remap.Apply(p, A, a with { Source = B }, CollisionChoice.Swap);
            Assert(p.Bindings.Single(r => r.Source == A).Target.SameAs(Output.Key(27)));
            Assert(p.Bindings.Single(r => r.Source == B).Target.SameAs(Output.Mouse(MouseKey.Left)));
            Remap.Apply(p, B, a, CollisionChoice.Cancel); Assert(p.Bindings.Count == defaults);
            Remap.Apply(p, B, a, CollisionChoice.Replace); Assert(p.Bindings.Count == defaults - 1);
            s.Version = 1;
            s.Current.Bindings.RemoveAll(b => b.Target.FeatureGroup == Feature.BrowserTabs);
            s.Current.Bindings.Add(new(LB | Up, Output.Key(65)));
            store.Save(s);
            var upgraded = store.Load(out warning);
            Assert(warning == null && upgraded.Version == 2 && upgraded.Current.Left.Speed == 2200);
            Assert(upgraded.Current.Find(LB | Up)!.Target.SameAs(Output.Key(65)));
            Assert(upgraded.Current.Find(LB | Down)!.Target.Kind == ActionKind.ReopenTab);
            upgraded.Current.Bindings.RemoveAll(b => b.Source == (LB | Down));
            store.Save(upgraded);
            Assert(store.Load(out _).Current.Find(LB | Down) == null);
            p.Bindings.Add(new(A, Output.Key(8)));
            try { p.Verify(); throw new Exception("Double-source mapping allowed"); }
            catch (InvalidDataException) { }
            passed++;
            Console.WriteLine("PASS  Atomic backup, damaged JSON, round-trip, remap swap/replace/cancel");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
    static void Bench()
    {
        var m = new Mapper(new(), new Sink()); m.Step(default, 0);
        var samples = new double[100000];
        var frame = new PadFrame(0, Right: new(.81f, .37f));
        for (int i = 1; i <= 100000; i++) m.Step(frame, i * .004);
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < samples.Length; i++)
        {
            long t = Stopwatch.GetTimestamp();
            m.Step(frame, 401 + .004 * i);
            samples[i] = Stopwatch.GetElapsedTime(t).TotalMicroseconds;
        }
        long allocations = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Array.Sort(samples);
        Console.WriteLine($"BENCH pure mapping + fake output, p95: {samples[95000]:F2} us, allocations: {allocations} bytes/100k samples");
        Assert(allocations < 1024 && samples[95000] < 8000);
        ++passed;
    }
    static void Run(string name, Action<Mapper, Sink> test, Profile? p = null)
    {
        var sink = new Sink(); var m = new Mapper(p ?? new(), sink); m.Step(default, 0);
        test(m, sink); m.Reset(); Assert(sink.Held.Count == 0);
        Console.WriteLine("PASS  " + name); ++passed;
    }
    static void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed"); }
    sealed class Sink : IOutput
    {
        public readonly List<string> Log = [];
        public readonly HashSet<string> Held = [];
        public int X, Y, Wheels, Ends;
        public void Expect(params string[] expected)
        {
            if (!Log.SequenceEqual(expected)) throw new Exception($"Expected [{string.Join(", ", expected)}], actual [{string.Join(", ", Log)}]");
            Log.Clear();
        }
        void Push(string value, bool down)
        {
            if (down) Held.Add(value);
            else if (!Held.Remove(value)) throw new Exception("Orphan release " + value);
            Log.Add(value + (down ? "+" : "-"));
        }
        public void Key(int vk, bool down) => Push(vk.ToString(), down);
        public void Mouse(MouseKey key, bool down) => Push(key.ToString(), down);
        public void Desktop(ActionKind kind, DesktopPhase phase = DesktopPhase.Press)
        {
            if (phase != DesktopPhase.Release) Log.Add(kind.ToString());
            else Ends++;
        }
        public void Move(int x, int y) { X += x; Y += y; }
        public void Wheel(int steps, bool horizontal) => Wheels += steps;
    }
}
