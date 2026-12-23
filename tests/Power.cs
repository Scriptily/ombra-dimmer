using Ombra.App;
using Ombra.Engine;

namespace Ombra.Tests;

/// <summary>The charger going in and out, energy saver, and the power going away altogether.</summary>
public static partial class Scenarios
{
    /// <summary>The PC stops dead and starts again: Windows brings back the last level it had saved, Ombra starts afresh.</summary>
    static Rig PowerLost(Rig was, int savedLevel, bool restarted = true)
    {
        _ = was;   // gone, with everything it had in memory; only the journal is left
        var hw = new FakeBrightness(savedLevel);
        var old = Journal.Booted;
        Journal.Booted = () => restarted ? DateTime.UtcNow : DateTime.UtcNow.AddDays(-1);
        try { return Desk(s => s.Add("laptop", "Built-in display", hw, true), keepJournal: true); }
        finally { Journal.Booted = old; }
    }

    [Scenario("the PC dies seconds after waking up from a dim, before Windows saved the brightness: the next start puts it back (it stayed at the dimmed level for good)")]
    public static void CrashRightAfterWake()
    {
        var r = Desk(s => { s.Add("laptop", "Built-in display", new FakeBrightness(80), true); s.Battery = true; });
        r.Wait(65);
        Eq(20, r.Hw("laptop").Level, "dimmed on battery");
        r.Sys.Click();
        r.Wait(5);
        Eq(80, r.Hw("laptop").Level, "awake again, and confirmed");
        var r2 = PowerLost(r, 16);
        Eq(80, r2.Hw("laptop").Level, "put back at the next start");
        Eq(1, r2.Hw("laptop").Sets.Count, "written once");
        r2.Wait(125);
        Eq(30, r2.Hw("laptop").Level, "and it dims from 80, not from 16");

        // twice in a row: this start's own write may not be saved either
        r = Desk(); r.Wait(125); r.Sys.Click(); r.Wait(5);
        r2 = PowerLost(PowerLost(r, 24), 24);
        Eq(80, r2.Hw("laptop").Level, "put back after a second crash too");

        // the same from sleep, and from a shutdown that hangs
        r = Desk(); r.Wait(125); r.Dm.Suspending();
        Eq(80, PowerLost(r, 24).Hw("laptop").Level, "a battery that ran out asleep");
        r = Desk(); r.Wait(125); r.Dm.Stop(windowsEnding: true);
        Eq(80, PowerLost(r, 24).Hw("laptop").Level, "a shutdown that never finished");
    }

    [Scenario("a brightness someone chose is never overridden by the one kept for a crash: not after two minutes awake, nor without a restart, nor when it's brighter, nor after quitting")]
    public static void KeptLevelNeverOverrides()
    {
        Rig Woken() { var r = Desk(); r.Wait(125); r.Sys.Click(); r.Wait(5); return r; }
        var a = Woken();
        a.Sys.Click(); a.Wait(60); a.Sys.Click(); a.Wait(65);
        Eq(0, Journal.Entries().Count, "two minutes on, nothing is kept");
        Eq(40, PowerLost(a, 40).Hw("laptop").Level, "so a level chosen later stays");
        Eq(40, PowerLost(Woken(), 40, restarted: false).Hw("laptop").Level, "Ombra ended by itself: Windows still knew the level");
        Eq(95, PowerLost(Woken(), 95).Hw("laptop").Level, "brighter than it was");
        var q = Woken(); q.Dm.Stop();
        Eq(0, Journal.Entries().Count, "quitting leaves nothing");
    }

    [Scenario("a laptop started with its lid closed gets its brightness back when the lid opens; a monitor plugged back in keeps what it was set to")]
    public static void KeptLevelWaitsForTheDisplay()
    {
        var r = Desk(TwoDisplays);
        r.Wait(125); r.Sys.Click(); r.Wait(3);
        var hw = new FakeBrightness(24); var info = r["laptop"].Info;
        var old = Journal.Booted;
        try
        {
            var booted = DateTime.UtcNow; Journal.Booted = () => booted;
            var r2 = Desk(s => s.Add("monitor", "DELL U2720Q", new FakeBrightness(60) { Kind = "DDC/CI" }), keepJournal: true);
            r2.Wait(200);
            r2.Sys.Desk.Add((info, hw)); r2.Dm.Refresh(); r2.Wait(1);
            Eq(80, hw.Level, "put back when the panel appeared");
        }
        finally { Journal.Booted = old; }

        r = Desk(TwoDisplays);
        r.Wait(125); r.Sys.MoveTo(2500, 300); r.Wait(3);
        var mon = r.Hw("monitor"); var mi = r["monitor"].Info;
        r.Sys.Desk.RemoveAll(d => d.info.Key == "monitor"); r.Dm.Refresh(); r.Wait(1);
        mon.Level = 35;   // its own buttons, meanwhile
        r.Sys.Desk.Add((mi, mon)); r.Dm.Refresh(); r.Wait(1);
        Eq(35, mon.Level, "no restart: left as it was found");
    }

    [Scenario("the journal of 1.2 (a bare level) still puts a display back")]
    public static void OldJournalRead()
    {
        Journal.File = Path.Combine(Path.GetTempPath(), $"ombra-test-{Guid.NewGuid():N}.json");
        File.WriteAllText(Journal.File, "{\"laptop\":80}");
        var hw = new FakeBrightness(16);
        Desk(s => s.Add("laptop", "Built-in display", hw, true), keepJournal: true);
        Eq(80, hw.Level, "put back");
        Eq(1, hw.Sets.Count, "once, not again by the look that follows at start");
    }

    [Scenario("the charger in and out at every point (counting down, fading, dimmed, deep, fading back) always ends at the brightness it started with, dimmed to the profile in use")]
    public static void ChargerCycles()
    {
        foreach (double at in new[] { 30.0, 70, 119, 121, 122.5, 125, 300, 719, 721, 725 })
            foreach (double back in new[] { 0.05, 0.5, 2, 10, 70, 400 })
            {
                string when = $"unplugged at {at} s, plugged in {back} s later";
                var r = Desk();
                r.Wait(at - 0.5);
                r.Sys.Battery = true; r.Dm.Reconfigure();
                r.Wait(back);
                r.Sys.Battery = false; r.Dm.Reconfigure();
                r.Wait(0.07);
                r.Sys.Click();
                r.Wait(1.5);
                Eq(80, r.Hw("laptop").Level, when + ": back in full");
                Eq(null, r["laptop"].Shade.Normal, when + ": and confirmed");
                r.Wait(123.5);
                Eq(30, r.Hw("laptop").Level, when + ": then dims as plugged in");
                r.Sys.Battery = true; r.Dm.Reconfigure(); r.Wait(6);
                Eq(20, r.Hw("laptop").Level, when + ": unplugged while dimmed, the battery's level");
                r.Dm.Stop();
                Eq(80, r.Hw("laptop").Level, when + ": and back when it quits");
            }
    }

    [Scenario("pulling the plug starts an awake display's countdown over: the battery's shorter wait, already up, darkened it in the hands of whoever pulled it")]
    public static void UnpluggingIsActivity()
    {
        var r = Desk();
        r.Wait(90);
        r.Sys.Battery = true; r.Dm.Reconfigure();
        r.Wait(10);
        Eq(80, r.Hw("laptop").Level, "90 s unused, then unplugged: still full");
        r.Wait(55);
        Eq(20, r.Hw("laptop").Level, "dims a minute after");

        // plugged in again while dimmed: the longer wait brings it back, and runs from here
        r.Sys.Battery = false; r.Dm.Reconfigure();
        r.Wait(100);
        Eq(80, r.Hw("laptop").Level, "back when plugged in, and still full well after");
        r.Wait(25);
        Eq(30, r.Hw("laptop").Level, "dims two minutes after");

        // another display, not yet past the longer wait, gets that wait in full too
        r = Desk(s => { TwoDisplays(s); s.Battery = true; });
        r.Wait(70);
        Eq(20, r.Hw("monitor").Level, "the monitor dimmed as well");
        r.Sys.Battery = false; r.Dm.Reconfigure();
        r.Wait(100);
        Eq(60, r.Hw("monitor").Level, "the monitor: back, and still full well after");
    }

    [Scenario("plugging in wakes the laptop's screen however long it's been dimmed, even with the work going on elsewhere (it only went from the battery's level to the other one); other displays stay as they are")]
    public static void PluggingInWakes()
    {
        foreach (double dimmed in new[] { 70.0, 200, 700 })
        {
            var r = Desk(s => { TwoDisplays(s); s.Battery = true; }, c => c.Prefs("monitor").Dim = false);
            r.Sys.Fg = r["monitor"].Info.Monitor;
            for (double t = 0; t < dimmed; t += 5) { r.Sys.MoveTo(2000 + (int)t, 300); r.Wait(5); }
            True(r.Hw("laptop").Level <= 20, "dimmed on battery");
            r.Sys.Battery = false; r.Dm.Reconfigure();
            r.Wait(1);
            Eq(80, r.Hw("laptop").Level, $"plugged in after {dimmed} s: back in full");
            r.Wait(115);
            Eq(80, r.Hw("laptop").Level, "for the whole wait");
            r.Wait(8);
            Eq(30, r.Hw("laptop").Level, "then dimmed as plugged in");
        }
        var two = Desk(s => { TwoDisplays(s); s.Battery = true; });
        two.Wait(200);
        two.Sys.Battery = false; two.Dm.Reconfigure(); two.Wait(2);
        Eq(Stage.Awake, two["laptop"].Stage, "the laptop");
        Eq(Stage.Dim, two["monitor"].Stage, "the monitor nobody is at");
        // unplugged while dimmed, it stays dimmed
        var off = Desk(); off.Wait(125);
        off.Sys.Battery = true; off.Dm.Reconfigure(); off.Wait(2);
        Eq(20, off.Hw("laptop").Level, "unplugging doesn't wake it");
    }

    static void Levels(Config c) { c.Plugged.Bright = 90; c.Battery.Bright = 50; }
    static void Charger(Rig r, bool battery) { r.Sys.Battery = battery; r.Dm.Reconfigure(); }

    [Scenario("a brightness for each power source: set at start and when the charger goes in or out, whatever the screen is doing then; changed by hand, it's left until the next switch; a monitor is never touched")]
    public static void BrightnessForEachSource()
    {
        var r = Desk(TwoDisplays, Levels);
        Eq(90, r.Hw("laptop").Level, "at start");
        Charger(r, true); r.Wait(0.1);
        Eq(50, r.Hw("laptop").Level, "unplugged");
        r.Wait(3);
        r.Hw("laptop").Level = 70;   // the brightness keys
        r.Wait(30); r.Dm.Reconfigure(); r.Wait(1);
        Eq(70, r.Hw("laptop").Level, "a change by hand stays");
        r.Wait(40);
        Eq(20, r.Hw("laptop").Level, "and it dims as set");
        Charger(r, false); r.Wait(2);
        Eq(90, r.Hw("laptop").Level, "plugged in while dimmed: awake, at that level");
        r.Cfg.Plugged.Bright = 75; r.Dm.Reconfigure(); r.Wait(0.1);
        Eq(75, r.Hw("laptop").Level, "a new choice for the source in use shows at once");
        r.Cfg.Battery.Bright = 40; r.Dm.Reconfigure(); r.Wait(0.1);
        Eq(75, r.Hw("laptop").Level, "one for the other source doesn't");
        Eq(60, r.Hw("monitor").Level, "the monitor");

        // unplugged at every point of a dim and of the way back: the new level, dimmed or not
        foreach (double at in new[] { 119.9, 119.99, 120.0, 120.005, 120.02, 121, 121.9, 122.1, 122.4, 122.6, 130, 721 })
        {
            r = Desk(null, Levels);
            r.Wait(at - 0.5);
            bool awake = r["laptop"].Stage == Stage.Awake;
            Charger(r, true); r.Wait(5);
            if (!awake) Eq(r["laptop"].Stage == Stage.Deep ? 5 : 20, r.Hw("laptop").Level, $"unplugged at {at} s: dimmed to the battery's level");
            r.Sys.Click(); r.Wait(2);
            Eq(50, r.Hw("laptop").Level, $"unplugged at {at} s: awake");
            Eq(null, r["laptop"].Shade.Normal, $"unplugged at {at} s: confirmed");
        }
        // both sources dimming to the same level: a fade under way still ends there, from the new brightness
        foreach (double at in new[] { 120.3, 121, 121.8, 124 })
        {
            r = Desk(null, c => { Levels(c); c.Battery.DimLevel = c.Plugged.DimLevel; c.Battery.DimAfter = c.Plugged.DimAfter; });
            r.Wait(at - 0.5);
            Charger(r, true); r.Wait(4);
            Eq(30, r.Hw("laptop").Level, $"unplugged at {at} s, the same level on battery");
            r.Sys.Click(); r.Wait(2);
            Eq(50, r.Hw("laptop").Level, $"unplugged at {at} s, the same level on battery: awake");
        }
        foreach (double after in new[] { 0.0, 0.05, 0.11, 0.2, 0.35, 0.5, 0.8, 1.2 })
        {
            r = Desk(null, Levels);
            r.Wait(125); r.Sys.Click(); r.Wait(after);
            Charger(r, true); r.Wait(3);
            Eq(50, r.Hw("laptop").Level, $"unplugged {after} s into waking");
            Eq(null, r["laptop"].Shade.Normal, $"unplugged {after} s into waking: confirmed");
        }

        // unplugged while the screen is still being asked for its level (real ones take a moment; some never answer)
        foreach (bool answers in new[] { true, false })
        {
            LateQueue q = null;
            r = Desk(null, Levels, queue: hw => q = new LateQueue(hw, answers ? 0.5 : 60));
            r.Wait(119.8); r.Wait(0.1);
            while (r["laptop"].Stage == Stage.Awake) r.Wait(0.05);
            Charger(r, true); r.Wait(8);
            r.Sys.Click(); r.Wait(6);
            Eq(50, r.Hw("laptop").Level, $"unplugged while its level was being read (answers: {answers})");
        }

        // dimmed, unplugged, then the PC dies: the next start has the battery's level
        r = Desk(null, Levels); r.Wait(125); Charger(r, true); r.Wait(3);
        Eq(50, Journal.Read()["laptop"], "what's kept for the next start");
    }

    /// <summary>A display that takes a while to say its level.</summary>
    sealed class LateQueue(IBrightness dev, double late) : IHardwareQueue
    {
        public int Pending => 0;
        public void Read(Action<int?> done) { int? v = dev.Get(); Ui.After(late, () => done(v)); }
        public void Set(int p, Action<bool> done = null) { bool ok = dev.Set(p); if (done != null) Ui.Post(() => done(ok)); }
        public bool SetAndWait(int p, int timeoutMs) => dev.Set(p);
        public void Standby(int? level, bool battery) => dev.Standby(level, battery);
        public void Dispose() { }
    }

    [Scenario("a brightness for each power source gets past Windows' own change at the switch, doesn't fight energy saver, and is left alone without a battery or a known power source")]
    public static void BrightnessAgainstWindows()
    {
        var r = Desk(null, Levels);
        Charger(r, true); r.Wait(0.5);
        r.Hw("laptop").Level = 90;   // Windows, a moment later
        r.Wait(3);
        Eq(50, r.Hw("laptop").Level, "set again");
        r.Hw("laptop").Level = 65; r.Wait(10);
        Eq(65, r.Hw("laptop").Level, "once: later changes are someone's");

        r = Desk(null, Levels);
        r.Sys.Saver = true; Charger(r, true); r.Wait(0.5);
        r.Hw("laptop").Level = 35;
        r.Wait(5);
        Eq(35, r.Hw("laptop").Level, "energy saver's own level stays");

        // energy saver already on as the level arrives: turned down to it, never up; a slider moved is another matter
        r = Desk(s => { s.Add("laptop", "Built-in display", new FakeBrightness(35), true); s.Battery = s.Saver = true; }, Levels);
        r.Wait(5);
        Eq(35, r.Hw("laptop").Level, "not raised at start");
        r.Cfg.Battery.Bright = 60; r.Dm.Reconfigure(); r.Wait(1);
        Eq(60, r.Hw("laptop").Level, "raised by hand");

        // the same settings for both: the same brightness
        r = Desk(null, c => { Levels(c); c.UseBatteryProfile = false; });
        Charger(r, true); r.Wait(5);
        Eq(90, r.Hw("laptop").Level, "one set of settings");

        // a PC without a battery whose screen is built in (an all-in-one): its brightness is its owner's
        r = Desk(s => { s.Add("panel", "Built-in display", new FakeBrightness(45), true); s.Has = false; }, Levels);
        r.Wait(5);
        Eq(45, r.Hw("panel").Level, "no battery: never set");
        // already there: not written again
        r = Desk(s => s.Add("laptop", "Built-in display", new FakeBrightness(90), true), Levels);
        Eq(0, r.Hw("laptop").Sets.Count, "already at it");
        // a PC that can't say what it runs on
        r = Desk(s => { s.Add("laptop", "Built-in display", new FakeBrightness(80), true); s.Battery = null; }, Levels);
        r.Wait(5);
        Eq(0, r.Hw("laptop").Sets.Count, "power source unknown: never set");
    }

    /// <summary>The app's Settings on a made-up PC, drawn offscreen; sliders are dragged through their own handlers.</summary>
    sealed class Page : IDisposable
    {
        public readonly FakeSystem Sys = new(); public readonly App.App App; public readonly Dimmer Dm; public readonly SettingsWindow Win; public readonly FakeClock Clock;
        readonly Offscreen off = new(880, 660);
        public Page(Action<FakeSystem> arrange, Config cfg = null, Func<IBrightness, IHardwareQueue> queue = null)
        {
            Ui.Reset(); Ui.Clock = Clock = new FakeClock();
            Journal.File = Path.Combine(Path.GetTempPath(), $"ombra-test-{Guid.NewGuid():N}.json");
            arrange(Sys);
            App.App app = null;
            Dm = new Dimmer(Sys, () => app.Cfg, (b, d) => queue?.Invoke(b) ?? new InlineQueue(b), a => a());
            App = app = new App.App(cfg ?? new Config(), Sys, Dm, new Ombra.Services.Updater(Clock), Path.Combine(Path.GetTempPath(), $"ombra-test-{Guid.NewGuid():N}.json"));
            Dm.Start(); Clock.Advance(1);
            Win = new SettingsWindow(app); Win.OpenForTest();
        }
        public void Draw(int n = 20) { for (int i = 0; i < n; i++) { off.Draw(ctx => Win.DrawForTest(ctx, 880, 4000)); Win.UxForTest.Step(1 / 60.0); } }
        public HashSet<string> Ids(string page) { Win.GoTo(page); Draw(); return Win.UxForTest.Zones.Select(z => z.Id).ToHashSet(); }
        public bool Has(string id) => Win.UxForTest.Zones.Any(z => z.Id == id);
        /// <summary>Drags a slider through these positions (0..1), letting go at the last.</summary>
        public void Drag(string id, params double[] to)
        {
            for (int i = 0; i < to.Length; i++)
            {
                var z = Win.UxForTest.Zones.First(q => q.Id == id);
                float x = z.Box.X + z.Box.W * (float)to[i];
                z.Drag(x, z.Box.CY, false);
                if (i == to.Length - 1) z.Drag(x, z.Box.CY, true);
            }
            Draw(2); Clock.Advance(1.5);
        }
        public void Click(string id) { Win.UxForTest.Zones.First(q => q.Id == id).Click(); Draw(2); Clock.Advance(1); }
        public void Dispose() { Dm.Stop(); off.Dispose(); }
    }

    static void Laptop(FakeSystem s) => s.Add("laptop", "Built-in display", new FakeBrightness(60), true);
    static void Monitor(FakeSystem s) => s.Add("monitor", "Monitor", new FakeBrightness(60) { Kind = "DDC/CI" });

    [Scenario("each PC shows the settings that apply to it: a laptop, one with a monitor, one with its lid closed, a desktop with one display or two, an all-in-one, a desktop on a UPS")]
    public static void SettingsForEachPc()
    {
        void Check(string pc, Action<FakeSystem> arrange, bool battery, bool bright, bool several)
        {
            using var p = new Page(arrange);
            var dim = p.Ids("Dimming");
            Eq(battery, dim.Contains("t:batt"), pc + ": a choice of settings on battery");
            Eq(battery, dim.Contains("s:dc:after"), pc + ": the battery's own");
            True(dim.Contains("s:ac:after") && dim.Contains("s:ac:level") && dim.Contains("s:ac:deepafter") && dim.Contains("s:ac:deeplevel"), pc + ": the dimming settings");
            Eq((bright, bright), (dim.Contains("s:ac:bright"), dim.Contains("s:dc:bright")), pc + ": a brightness for each");
            var dis = p.Ids("Displays");
            Eq(several, dis.Contains("t:together"), pc + ": what using one display does to the others");
            True(dis.Contains("t:video"), pc + ": videos and games");
            if (!battery) return;
            p.Ids("Dimming"); p.Click("t:batt"); p.Draw();
            Eq((bright, false, false), (p.Has("s:ac:bright"), p.Has("s:dc:bright"), p.Has("s:dc:after")), pc + ": the same on battery, so one of each");
        }
        Check("laptop", Laptop, battery: true, bright: true, several: false);
        Check("laptop and monitor", s => { Laptop(s); Monitor(s); }, true, true, true);
        Check("lid closed", Monitor, true, false, false);
        Check("desktop", s => { Monitor(s); s.Has = false; }, false, false, false);
        Check("desktop, no brightness control", s => { s.Add("tv", "TV", null); s.Has = false; s.Battery = null; }, false, false, false);
        Check("desktop, two displays", s => { Monitor(s); s.Add("tv", "TV", null); s.Has = false; }, false, false, true);
        Check("all-in-one", s => { Laptop(s); s.Has = false; }, false, false, false);
        Check("desktop on a UPS", Monitor, true, false, false);
    }

    [Scenario("the brightness sliders are the screen's own percent: at 80 for both at first, each stays darker than the one above, one moved down takes the darker ones along and back, and the waits move alone")]
    public static void SlidersFitTogether()
    {
        using var p = new Page(Laptop);
        Profile Ac() => p.App.Cfg.Plugged;
        (int?, int, int) Now() => (Ac().Bright, Ac().DimLevel, Ac().DeepLevel);
        p.Ids("Dimming");
        Eq((80, 80), (Ac().Bright ?? 0, p.App.Cfg.Battery.Bright ?? 0), "80% for both at first");
        Eq(80, p.Sys.Desk[0].hw.Level, "and that's what the screen has");
        Eq((false, false), (Ac().Deep, p.App.Cfg.Battery.Deep), "dimming further: never, until a wait is picked");
        p.Drag("s:ac:bright", 0.6);
        Eq((60, 30, 10), Now(), "brightness alone");
        Eq(60, p.Sys.Desk[0].hw.Level, "seen at once");
        p.Drag("s:dc:bright", 0.4);
        Eq(40, p.App.Cfg.Battery.Bright, "on battery"); Eq(60, p.Sys.Desk[0].hw.Level, "not on battery now: the screen stays");
        p.Drag("s:ac:level", 1.0);
        Eq((60, 55, 10), Now(), "Dim to stops below the brightness");
        p.Drag("s:ac:deepafter", 0.6);
        p.Drag("s:ac:deeplevel", 1.0);
        Eq((60, 55, 50), Now(), "Dim further to stops below Dim to");
        p.Drag("s:ac:level", 0.3);
        Eq((60, 30, 25), Now(), "and goes down with it");
        p.Drag("s:ac:bright", 0.2, 0.1, 0.0);
        Eq((10, 5, 0), Now(), "all the way down, in order, and never black");
        p.Drag("s:ac:bright", 0.8); p.Drag("s:ac:level", 0.3); p.Drag("s:ac:deeplevel", 0.1);
        p.Drag("s:ac:bright", 0.5, 0.15, 0.05, 0.7);
        Eq((70, 30, 10), Now(), "down and up again in one go: the others are where they were");
        p.Drag("s:ac:after", 1.0);
        Eq((7200.0, 900.0), (Ac().DimAfter, Ac().DeepAfter), "Dim after alone");
        p.Drag("s:ac:deepafter", 0.0);
        Eq((7200.0, 15.0, true), (Ac().DimAfter, Ac().DeepAfter, Ac().Deep), "Dim further after, with Dim after at its longest");
        p.Drag("s:ac:deepafter", 1.0);
        Eq((15.0, false), (Ac().DeepAfter, Ac().Deep), "never");
        True(p.Win.UxForTest.Zones.First(z => z.Id == "s:ac:deeplevel").Drag == null, "and its level is out of use");
        p.Drag("s:ac:deepafter", 0.5);
        Eq(true, Ac().Deep, "on again");
        // let go without a release: another window took the mouse
        var z = p.Win.UxForTest.Zones.First(q => q.Id == "s:ac:bright");
        z.Drag(z.Box.X + z.Box.W * 0.9f, z.Box.CY, false);
        p.Clock.Advance(0.1);
        Eq(90, p.Sys.Desk[0].hw.Level, "follows the drag");
        p.Draw(2); p.Clock.Advance(1);
        Eq(90, Ac().Bright, "and the setting is where the drag got to");
    }

    [Scenario("energy saver lowering a dimmed display isn't taken for someone's wish: it stays dimmed and comes back to its own brightness (the scaled-down level was kept as the new one)")]
    public static void EnergySaverWhileDimmed()
    {
        // at every point between two looks at the display: the wake, or the next look, can be the first to see it
        foreach (double phase in new[] { 0, 0.5, 1.0, 1.5 })
        foreach (double wake in new[] { 0.15, 1.0, 10 })
        {
            var r = Desk(s => { s.Add("laptop", "Built-in display", new FakeBrightness(80), true); s.Battery = true; });
            r.Wait(70 + phase);
            Eq(20, r.Hw("laptop").Level, "dimmed");
            r.Sys.Saver = true; r.Hw("laptop").Level = 14;   // Windows takes 30% off what it finds
            r.Wait(wake);
            Eq(Stage.Dim, r["laptop"].Stage, $"still dimmed {wake} s after");
            r.Sys.Click();
            r.Wait(2);
            Eq(80, r.Hw("laptop").Level, $"back to its own level {wake} s after");
        }
        // and the charger bringing a level of its own
        var c = Desk(); c.Wait(125);
        c.Sys.Battery = true; c.Hw("laptop").Level = 50; c.Dm.Reconfigure();
        c.Wait(10);
        Eq(20, c.Hw("laptop").Level, "dimmed again, to the battery's level");
        // someone's own change later on still counts
        c.Hw("laptop").Level = 55; c.Wait(3);
        Eq(Stage.Awake, c["laptop"].Stage, "a change long after the switch is someone's");
        Eq(55, c.Hw("laptop").Level, "and kept");
    }

    [Scenario("a brightness call that hangs or crawls says so in the log, and the next ones still run when it ends")]
    public static void SlowCallsLogged()
    {
        string log = Program.LogPath;
        Log.Flush();
        long from = File.Exists(log) ? new FileInfo(log).Length : 0;
        using var gate = new ManualResetEventSlim(false);
        var dev = new StuckBrightness(gate);
        using (var q = new HardwareThread(dev, "Stuck display"))
        {
            q.Set(50);
            Thread.Sleep(2100);
            q.Set(60);
            gate.Set();
            True(q.SetAndWait(70, 3000), "the last one went through");
            Thread.Sleep(50);
        }
        Log.Flush();
        using var f = new FileStream(log, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
        f.Seek(from, SeekOrigin.Begin);
        string said = new StreamReader(f).ReadToEnd();
        True(said.Contains("Stuck display: setting 50% hasn't answered for"), "said while it hung: " + said);
        True(System.Text.RegularExpressions.Regex.IsMatch(said, @"Stuck display: setting 50% took 2\d\d\d ms"), "and how long it took: " + said);
        Eq(70, dev.Level, "level");
    }

    sealed class StuckBrightness(ManualResetEventSlim gate) : IBrightness
    {
        public int Level = 80;
        public string Kind => "Brightness control";
        public int MaxFadeSteps => 40;
        public int? Get() => Level;
        public bool Set(int p) { gate.Wait(); Level = p; return true; }
    }

    // ---- panels that glide ---------------------------------------------------------------

    [Scenario("a panel that glides to a new level, saying where it is on the way, keeps its brightness for good: woken at any moment of a dim, dimmed again at any moment of waking (80 became 79; a half-dimmed level was kept)")]
    public static void GlidingPanelKeepsItsLevel()
    {
        foreach (double speed in new[] { 30.0, 80, 250 })
            foreach (string fade in new[] { "none", "quick", "gentle" })
            {
                var r = Desk(s => s.Add("laptop", "Built-in display", new FakeBrightness(80) { Speed = speed }, true), c => c.Fade = fade);
                foreach (double at in new[] { 0.02, 0.1, 0.3, 0.45, 0.55, 0.8, 1.1, 1.6, 2.2, 2.6, 3.1, 4.5, 9 })
                {
                    string when = $"{speed}%/s, fade {fade}, {at} s";
                    r.Dm.DimNow(); r.Wait(1.6);   // past the moment the hand leaves the mouse
                    r.Sys.Click(); r.Wait(at);    // then dimmed again that long into waking
                    r.Dm.DimNow(); r.Wait(1.6);
                    r.Sys.Click(); r.Wait(6);
                    Eq(80, r.Hw("laptop").Level, when + " into waking");
                    Eq(null, r["laptop"].Shade.Normal, when + " into waking: confirmed");
                    r.Wait(120 - 6 + at);         // and woken that long into a dim
                    r.Sys.Click(); r.Wait(6);
                    Eq(80, r.Hw("laptop").Level, when + " into dimming");
                    Eq("brightness", r["laptop"].Shade.UsesHardware ? "brightness" : "overlay", when + ": still by its own brightness");
                }
                // left alone, it stays dimmed
                r.Wait(140);
                Eq(Stage.Dim, r["laptop"].Stage, $"{speed}%/s, fade {fade}: still dimmed"); Eq(30, r.Hw("laptop").Level, "at its level");
            }
    }

    [Scenario("the brightness slider moved quickly on a gliding panel, then dimmed at once: it ends at the last choice, and comes back to it")]
    public static void QuickChoicesOnAGlidingPanel()
    {
        var r = Desk(s => s.Add("laptop", "Built-in display", new FakeBrightness(80) { Speed = 80 }, true), Levels);
        r.Wait(3);
        foreach (int last in new[] { 70, 50, 85 })
        {
            foreach (int v in new[] { 30, 95, 20, last }) { r.Dm.TryPanel(v); r.Wait(0.13); }
            r.Cfg.Plugged.Bright = last; r.Dm.Reconfigure(); r.Wait(0.05);
            r.Dm.DimNow(); r.Wait(4);
            r.Sys.Click(); r.Wait(4);
            Eq(last, r.Hw("laptop").Level, $"back to {last}");
        }
        // a level chosen just as the panel passes it on the way to another
        foreach (int pass in new[] { 70, 55, 40 })
        {
            r.Dm.TryPanel(90); r.Wait(3);
            r.Dm.TryPanel(20);
            for (int i = 0; i < 200 && r.Hw("laptop").Get() != pass; i++) r.Wait(0.005);
            Eq(pass, r.Hw("laptop").Get(), "passing it");
            r.Dm.TryPanel(pass); r.Wait(3);
            Eq(pass, r.Hw("laptop").Level, $"{pass}, chosen on the way past it");
        }
    }

    [Scenario("Windows bringing its own brightness back as the charger switches is put right within half a second")]
    public static void WindowsLevelBarelyShows()
    {
        var r = Desk(null, Levels);
        Charger(r, true); r.Wait(0.1);
        r.Hw("laptop").Level = 90; r.Wait(0.4);
        Eq(50, r.Hw("laptop").Level, "half a second after");
        r.Hw("laptop").Level = 90; r.Wait(1.6);
        Eq(50, r.Hw("laptop").Level, "and again, if it does it again");
        // when it's the charger that woke the screen, it can come just after the way back up
        foreach (double late in new[] { 0.2, 0.5, 0.85, 1.2 })
            foreach (int windows in new[] { 70, 89 })
            {
                r = Desk(s => { s.Add("laptop", "Built-in display", new FakeBrightness(50), true); s.Battery = true; }, Levels);
                r.Wait(70);
                Charger(r, false); r.Wait(late);
                r.Hw("laptop").Level = windows; r.Wait(3);
                Eq(90, r.Hw("laptop").Level, $"plugged in while dimmed, Windows setting {windows}% {late} s after");
            }
    }

    [Scenario("the charger switching while the laptop is dimmed takes the screen straight to its new level: Windows brought the dimmed one back first (50% on the way to 30%)")]
    public static void SwitchedWhileDimmed()
    {
        // plugged in: 80%, dimmed to 50% (then 20%). On battery: brightness, dim level, wait
        foreach (var (bright, dim, wait) in new[] { (30, 25, 60.0), (30, 25, 15.0), (80, 20, 15.0), (60, 5, 60.0) })
            foreach (double at in new[] { 17.5, 22, 50, 70, 90 })
                foreach (double windows in new[] { 0.02, 0.1, 0.3, 0.6, 1.2 })
                {
                    string when = $"battery {bright}%, {dim}% after {wait} s; unplugged at {at} s, Windows {windows} s after";
                    var r = Desk(null, c => { c.Plugged = new() { DimAfter = 15, DimLevel = 50, Deep = true, DeepAfter = 60, DeepLevel = 20 }; c.Battery = new() { Bright = bright, DimAfter = wait, DimLevel = dim }; });
                    var hw = r.Hw("laptop");
                    r.Wait(at - 0.5);
                    int before = hw.Level, goal = at >= wait ? Math.Min(dim, bright) : bright;
                    Charger(r, true); r.Wait(windows);
                    hw.WindowsRestores(true);
                    int off = Math.Max(Math.Abs(before - goal), Math.Abs(hw.Level - goal));
                    True(off == Math.Abs(before - goal), when + $": Windows showed {hw.Level}%");
                    for (int i = 0; i < 300; i++)
                    {
                        int still = Math.Abs(hw.Level - goal);
                        if (still > off) throw new Exception($"{when}: {hw.Level}% on the way from {before}% to {goal}%, after being closer");
                        off = still;
                        if (i > 45 && windows >= 0.1) Eq(goal, hw.Level, when + ": stays there");
                        r.Wait(0.01);
                    }
                    Eq(goal, hw.Level, when);
                    // and back: plugging in wakes it
                    if (wait == 15) { r.Wait(30); Eq(goal, hw.Level, when + ": dimmed"); }
                    Eq(80, hw.StoredAc, when + ": stored for the charger");
                    Charger(r, false); hw.WindowsRestores(false); r.Wait(0.02);
                    Eq(80, hw.Level, when + ": and back, at once"); r.Wait(3); Eq(80, hw.Level, when + ": and stays");
                }

        // Windows with a level of its own anyway: put right before it's much seen
        var w = Desk(null, c => { c.Plugged = new() { DimAfter = 15, DimLevel = 50 }; c.Battery = new() { Bright = 30, DimAfter = 60, DimLevel = 25 }; });
        w.Wait(22); Charger(w, true); w.Wait(0.15);
        w.Hw("laptop").Level = 50; w.Wait(0.1);
        Eq(30, w.Hw("laptop").Level, "within a tenth of a second");

        // asleep or not running, nothing is there to wake the screen: what's stored is never a dimmed level
        foreach (bool quit in new[] { false, true })
        {
            w = Desk(null, c => { c.Plugged.Bright = 80; c.Battery.Bright = 60; });
            var hw = w.Hw("laptop"); w.Wait(200);
            Eq((30, 20), (hw.Level, hw.StoredDc), "dimmed, and dimmed if unplugged");
            if (quit) w.Dm.Stop(); else w.Dm.Suspending();
            Eq((80, 60), (hw.Level, hw.StoredDc), quit ? "after quitting" : "asleep");
        }
        // left alone, both stay one
        w = Desk(); w.Wait(200); Eq((30, 30), (w.Hw("laptop").StoredAc, w.Hw("laptop").StoredDc), "no brightness set: Windows' own way");
    }

    [Scenario("the real brightness thread stores the other power source's level before it quits, and after every set")]
    public static void StandbyOnTheThread()
    {
        var dev = new FakeBrightness(80);
        using var q = new HardwareThread(dev, "test");
        q.Standby(30, true);
        True(SpinWait.SpinUntil(() => Volatile.Read(ref dev.StoredDc) == 30, 2000), "stored with nothing else to do");
        q.Set(50); True(q.SetAndWait(45, 2000), "set");
        Eq((45, 30), (dev.StoredAc, dev.StoredDc), "and kept");
        q.Set(50); q.Standby(60, true); True(q.SetAndWait(80, 2000), "set");
        Eq((80, 60), (dev.StoredAc, dev.StoredDc), "one given just before the last set counts");
    }

    [Scenario("the log says a brightness change is coming before the display is touched, once per fade, so a PC that goes down with it leaves a trace; a disk that doesn't answer never holds the display up")]
    public static void SaidBeforeChanging()
    {
        string name = $"Traced display {Guid.NewGuid():N}";
        string[] Lines()
        {
            using var f = new FileStream(Log.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return new StreamReader(f).ReadToEnd().Split('\n').Where(l => l.Contains(name)).ToArray();
        }
        var dev = new Traced { Look = Lines };
        using var q = new HardwareThread(dev, name);
        foreach (int v in new[] { 70, 60, 50 }) True(q.SetAndWait(v, 2000), "set");
        Eq(1, dev.Seen[0].Length, "on disk before the first step");
        True(dev.Seen[0][0].EndsWith("changing it, 70% first"), dev.Seen[0][0]);
        Eq(1, Lines().Length, "a fade is one line");
        Thread.Sleep(600);
        True(q.SetAndWait(80, 2000), "set");
        Eq(2, dev.Seen[3].Length, "the next change has its own");

        dev.Look = null;
        Thread.Sleep(600);
        lock (Log.fileLock) True(q.SetAndWait(40, 1000), "set with the disk busy");
    }

    sealed class Traced : IBrightness
    {
        public Func<string[]> Look; public readonly List<string[]> Seen = new();
        public string Kind => "test"; public int MaxFadeSteps => 40;
        public int? Get() => 50;
        public bool Set(int percent) { if (Look != null) Seen.Add(Look()); return true; }
    }

    [Scenario("an update from a version without a brightness setting keeps the screen as it is, for both power sources; 80% is for a new install, or when the settings are lost")]
    public static void UpdateKeepsBrightness()
    {
        Config From(string json) { string f = Path.Combine(Path.GetTempPath(), $"ombra-cfg-{Guid.NewGuid():N}.json"); if (json != null) File.WriteAllText(f, json); return Config.Load(f); }
        const string Old = "{ \"Version\": 2, \"Plugged\": { \"DimAfter\": 120 } }";
        Page Start(string json, int level, Action<FakeSystem> also = null) => new(s => { s.Add("laptop", "Built-in display", new FakeBrightness(level), true); also?.Invoke(s); }, From(json));
        (int?, int?, bool) Kept(Page p) => (p.App.Cfg.Plugged.Bright, p.App.Cfg.Battery.Bright, p.App.Cfg.KeepBright);

        foreach (int level in new[] { 10, 35, 63, 100 })
            using (var p = Start(Old, level))
            {
                p.Ids("Dimming");
                p.Clock.Advance(5);
                Eq((level, level, false), Kept(p), $"at {level}%");
                p.Sys.Battery = true; p.Dm.Reconfigure(); p.Clock.Advance(4);
                Eq(level, p.Sys.Desk[0].hw.Level, $"at {level}%: the same on battery");
                Eq(0, p.Sys.Desk[0].hw.Sets.Count, $"at {level}%: never touched");
            }
        foreach (string lost in new[] { null, "not settings" })
            using (var p = Start(lost, 35)) { p.Clock.Advance(5); Eq((80, 80, false), Kept(p), lost ?? "new install"); Eq(80, p.Sys.Desk[0].hw.Level, "set"); }

        // energy saver has it turned down: read once that's over
        using (var p = Start(Old, 49, s => s.Battery = s.Saver = true))
        {
            p.Clock.Advance(30); Eq((null, null, true), Kept(p), "energy saver on: not yet"); Eq(49, p.Sys.Desk[0].hw.Level, "left alone");
            True(!p.Ids("Dimming").Contains("s:ac:bright"), "no slider with a guess on it");
            p.Sys.Saver = false; p.Sys.Desk[0].hw.Level = 70; p.Sys.Click(); p.Clock.Advance(20);
            Eq((70, 70, false), Kept(p), "energy saver off");
        }
        // darker than the slider goes: not raised, dimmed or not
        using (var p = Start(Old, 5))
        {
            p.Clock.Advance(300); p.Sys.Click(); p.Clock.Advance(5);
            Eq(5, p.Sys.Desk[0].hw.Level, "5% stays"); Eq((null, null, true), Kept(p), "and isn't a setting");
            True(p.Ids("Dimming").Contains("s:ac:bright"), "with a slider to change it");
            p.Drag("s:ac:bright", 0.5); p.Clock.Advance(15);
            Eq(50, p.Sys.Desk[0].hw.Level, "which does"); Eq(50, p.App.Cfg.Plugged.Bright, "as chosen");
        }
        // still gliding back from the last run's dimming as the new version starts
        using (var p = Start(Old, 30, s => { s.Desk[0].hw.Speed = 50; s.Desk[0].hw.Set(80); }))
        { p.Clock.Advance(5); Eq((80, 80, false), Kept(p), "where it was going"); }
        // a monitor and no laptop screen: nothing to read
        using (var p = new Page(Monitor, From(Old))) { p.Clock.Advance(30); Eq(0, p.Sys.Desk[0].hw.Sets.Count, "a monitor is never set"); }
    }

    [Scenario("what Ombra keeps is encrypted for the Windows user: the settings, the brightness owed and the last version; plain ones from an older Ombra are read and encrypted at start; one changed on disk is set aside and the defaults used")]
    public static void FilesAreSealed()
    {
        string dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"ombra-home-{Guid.NewGuid():N}")).FullName;
        string F(string name) => Path.Combine(dir, name);
        string Raw(string f) => System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(f));
        var sys = new FakeSystem(); sys.Add("laptop", "Built-in display", new FakeBrightness(80), true);
        try
        {
            var c = new Config(); c.Plugged.DimAfter = 300; c.Prefs("panel").Name = "Example Display";
            c.Save(F("ombra.config.json"));
            True(Shared.Vault.IsSealed(F("ombra.config.json")) && !Raw(F("ombra.config.json")).Contains("Example") && !Raw(F("ombra.config.json")).Contains("DimAfter"), "settings");
            Eq((300.0, "Example Display"), (Config.Load(F("ombra.config.json")).Plugged.DimAfter, Config.Load(F("ombra.config.json")).Prefs("panel").Name), "read back");
            Eq(1, Directory.GetFiles(dir).Length, "and no plain copy beside it");

            Journal.File = F("restore.json");
            Journal.Set("laptop-key", 73);
            True(Shared.Vault.IsSealed(Journal.File) && !Raw(Journal.File).Contains("laptop-key"), "the brightness owed");
            Eq(73, Journal.Read()["laptop-key"], "read back");
            Ombra.Services.Updater.JustUpdated(F("last-run-version.txt"), new Version(1, 3), false);
            True(Shared.Vault.IsSealed(F("last-run-version.txt")), "the last version");

            // from an older Ombra
            File.WriteAllText(F("ombra.config.json"), "{ \"Version\": 2, \"Fade\": \"quick\" }");
            File.WriteAllText(F("restore.json"), "{\"laptop-key\":61}"); File.WriteAllText(F("last-run-version.txt"), "1.2");
            Eq("quick", Config.Load(F("ombra.config.json")).Fade, "plain settings are read");
            App.App.SealOldFiles(dir);
            foreach (var f in Directory.GetFiles(dir)) True(Shared.Vault.IsSealed(f), Path.GetFileName(f) + " encrypted at start");
            Eq("quick", Config.Load(F("ombra.config.json")).Fade, "the same settings"); Eq(61, Journal.Read()["laptop-key"], "the same level");
            Eq("1.3", Ombra.Services.Updater.JustUpdated(F("last-run-version.txt"), new Version(1, 3), false), "the update is still noticed");

            // the setup turns off starting with Windows in it
            Shared.Vault.WriteText(F("ombra.config.json"), Shared.Autostart.WithSetting(Shared.Vault.ReadText(F("ombra.config.json")), false));
            Eq((false, "quick"), (Config.Load(F("ombra.config.json")).StartWithWindows, Config.Load(F("ombra.config.json")).Fade), "the setup's choice, the rest as it was");

            // changed on disk
            var b = File.ReadAllBytes(F("ombra.config.json")); b[^20] ^= 0x55; File.WriteAllBytes(F("ombra.config.json"), b);
            var d = Config.Load(F("ombra.config.json"));
            Eq(("gentle", 80), (d.Fade, d.Plugged.Bright ?? 0), "defaults");
            True(File.Exists(F("ombra.config.json.unreadable")) && !File.Exists(F("ombra.config.json")), "kept aside");
            b = File.ReadAllBytes(F("restore.json")); b[^20] ^= 0x55; File.WriteAllBytes(F("restore.json"), b);
            Eq(0, Journal.Entries().Count, "a damaged level is never used");
            Journal.Set("laptop-key", 50); Eq(50, Journal.Read()["laptop-key"], "and the next one is");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Scenario("the log stays readable and leaves out who it came from: the account's folder and the computer's name, in new lines and in logs from before")]
    public static void LogNamesNobody()
    {
        string dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"ombra-log-{Guid.NewGuid():N}")).FullName;
        try
        {
            Log.Hide(@"C:\Users\Jo Example", "JO-LAPTOP");
            string line = null; var sink = Log.Sink; Log.Sink = l => line = l;
            try { Log.I("app", @"data in c:\users\jo example\AppData on Jo-Laptop"); } finally { Log.Sink = sink; }
            True(line.EndsWith(@"data in %USERPROFILE%\AppData on <pc>"), line);
            File.WriteAllText(Path.Combine(dir, "ombra.log.1"), "data in C:\\Users\\Jo Example\\x é\n".Replace("\\\\", "\\"));
            Log.ScrubOld(dir);
            Eq("data in %USERPROFILE%\\x é\n", File.ReadAllText(Path.Combine(dir, "ombra.log.1")), "an old log");
        }
        finally { Log.Hide(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.MachineName); Directory.Delete(dir, true); }
    }

    // ---- anything, in any order ----------------------------------------------------------

    [Scenario("Ombra used at random (sliders, switches, the charger, the lid, a monitor coming and going, brightness keys, sleep, the lock screen, videos, pauses, on quick and gliding panels): the brightness always ends where it was last put")]
    public static void RandomUse1() => RandomUse(0);
    [Scenario("Ombra used at random, more of it: the brightness always ends where it was last put")]
    public static void RandomUse2() => RandomUse(1);
    [Scenario("Ombra used at random, more still: the brightness always ends where it was last put")]
    public static void RandomUse3() => RandomUse(2);
    [Scenario("Ombra used at random, and some more: the brightness always ends where it was last put")]
    public static void RandomUse4() => RandomUse(3);

    static void RandomUse(int quarter)
    {
        // OMBRA_RANDOM=400-800 for others than the suite's own
        var range = (Environment.GetEnvironmentVariable("OMBRA_RANDOM") is { Length: > 0 } e ? e : "0-48").Split('-').Select(int.Parse).ToArray();
        for (int seed = range[0] + quarter; seed < range[1]; seed += 4)
        {
            var did = new List<string>();
            try { RandomSession(new Random(seed), did); }
            catch (Exception ex) { throw new Exception($"seed {seed}, after {string.Join(" | ", did.TakeLast(14))}: {ex.Message}" + (ex.GetType() == typeof(Exception) ? "" : "\n" + ex.StackTrace)); }
        }
    }

    static void RandomSession(Random r, List<string> did)
    {
        double Any(params double[] of) => of[r.Next(of.Length)];
        var panel = new FakeBrightness(60) { Speed = Any(0, 80, 250), Lag = 0 };
        var ext = new FakeBrightness(70) { Kind = "DDC/CI", MaxFadeSteps = 6, Speed = Any(0, 80) };
        double late = Any(0, 0, 0.15);
        bool starts = r.Next(2) == 0;
        var cfg = new Config { Fade = new[] { "none", "quick", "gentle" }[r.Next(3)] };
        cfg.Plugged.DimAfter = Any(15, 30, 60); cfg.Battery.DimAfter = 15;
        using var p = new Page(s => { s.Add("laptop", "Built-in display", panel, true); s.Add("monitor", "Monitor", ext); s.Add("tv", "TV", null); s.Battery = starts; }, cfg, b => late > 0 ? new LateQueue(b, late) : new InlineQueue(b));
        var sys = p.Sys; var dm = p.Dm; var clock = p.Clock;
        var laptop = sys.Desk[0]; var monitor = sys.Desk[1];
        int own = 60, mine = 70; (bool, int)? last = null; double powerAt = -100;
        bool Here(string k) => dm.Displays.Any(d => d.Info.Key == k);
        DisplayState D(string k) => dm.Displays.First(d => d.Info.Key == k);
        // what the laptop's brightness should be: the last level chosen for the power source, or set by hand since
        var given = new HashSet<int>();
        void Chosen()
        {
            given.Add(own);
            if (!Here("laptop")) return;
            if (p.App.Cfg.Bright(sys.Battery) is not int level) { last = null; return; }
            if (last != (sys.Battery == true, level)) { own = level; last = (sys.Battery == true, level); given.Add(own); }
        }
        void Wait(double s) { clock.Advance(s, s > 8 ? 0.05 : 0.01); }
        void Settled(string when)
        {
            if (dm.Paused) dm.Resume();
            if (dm.Locked) dm.SessionUnlocked();
            Wait(5);   // a preview runs out
            foreach (var d in sys.Desk.ToList()) { sys.MoveTo(d.info.Bounds.Left + 300, 300); Wait(1.1); sys.MoveTo(d.info.Bounds.Left + 500, 500); Wait(1.1); }   // looked at once a second
            Wait(4);
            foreach (var d in dm.Displays)
            {
                Eq(Stage.Awake, d.Stage, $"{when}: {d.Info.Key}");
                Eq(1.0, d.Shade.Level, $"{when}: {d.Info.Key} shown in full");
                Eq(null, d.Shade.Normal, $"{when}: {d.Info.Key} confirmed");
            }
            foreach (var (k, o) in sys.Overlays) if (!o.Disposed) True(o.Darkness < 0.001, $"{when}: {k}'s overlay is clear");
            Eq(own, panel.Level, $"{when}: the laptop's brightness"); Eq(mine, ext.Level, $"{when}: the monitor's");
            foreach (var q in new[] { p.App.Cfg.Plugged, p.App.Cfg.Battery })
                True(q.DeepLevel < q.DimLevel && (q.Bright ?? 100) >= 10, $"{when}: levels in order ({q.Bright}, {q.DimLevel}, {q.DeepLevel})");
        }
        clock.Advance(2); Chosen(); did.Add($"start on {(starts ? "battery" : "power")}, panel {panel.Speed}%/s, reads {late} s");
        Settled("at start");
        for (int step = 0; step < 30; step++)
        {
            string what;
            switch (r.Next(15))
            {
                case 0: case 1:
                {
                    p.Ids("Dimming");
                    var ids = p.Win.UxForTest.Zones.Where(z => z.Id.StartsWith("s:") && z.Drag != null).Select(z => z.Id).ToList();
                    string id = ids[r.Next(ids.Count)];
                    var to = Enumerable.Range(0, r.Next(1, 5)).Select(_ => r.NextDouble()).ToArray();
                    what = $"drag {id} {string.Join(",", to.Select(t => t.ToString("0.00")))}";
                    p.Drag(id, to);
                    bool battery = sys.Battery == true;
                    if (Here("laptop") && (id == "s:ac:bright" && (!battery || !p.App.Cfg.UseBatteryProfile) || id == "s:dc:bright" && battery)) own = p.App.Cfg.Bright(battery).Value;
                    break;
                }
                case 2: case 3:
                {
                    p.Ids(new[] { "Home", "Dimming", "Displays" }[r.Next(3)]);
                    var ids = p.Win.UxForTest.Zones.Where(z => z.Click != null && (z.Id is "t:batt" or "t:together" or "t:video" or "dimnow" or "pause" || z.Id.StartsWith("t:d") || z.Id.StartsWith("seg:") || z.Id.StartsWith("b:p") || z.Id.StartsWith("ch:") || (z.Id.StartsWith("choice:") && z.Id != "choice:away"))).Select(z => z.Id).ToList();
                    if (ids.Count == 0) continue;
                    string id = ids[r.Next(ids.Count)]; what = "click " + id;
                    p.Click(id);
                    break;
                }
                case 4: case 5:
                    sys.Battery = !(sys.Battery == true); what = sys.Battery == true ? "unplug" : "plug in"; powerAt = clock.Now;
                    dm.Reconfigure();
                    if (r.Next(2) == 0 && Here("laptop") && D("laptop").Probed && p.App.Cfg.Bright(sys.Battery) != null) { Wait(Any(0.05, 0.3, 0.7)); if (r.Next(2) == 0) panel.WindowsRestores(sys.Battery == true); else panel.Level = r.Next(10, 101); what += $", Windows sets {panel.Level}"; Wait(2.5); }
                    break;
                case 6: what = "a moment"; Wait(r.NextDouble() * 3); break;
                case 7: what = "away"; Wait(Any(14, 16, 31, 62)); break;
                case 8:
                {
                    if (!Here("laptop") || clock.Now - powerAt < 6) continue;
                    var before = D("laptop").Stage; Wait(3.5);
                    if (D("laptop").Stage != before || D("laptop").Shade.Moving || dm.Previewing) { what = "waited"; break; }
                    int to = r.Next(5, 101); if (Math.Abs(to - panel.Level) < 8) to = panel.Level > 50 ? panel.Level - 20 : panel.Level + 20;
                    // a percent or two from a level Ombra set, it can't be told from a panel that rounds: taken for that level
                    while (given.Any(g => Math.Abs(to - g) is 1 or 2)) to = to > 90 ? 5 : to + 3;
                    what = $"brightness keys to {to} ({before})"; panel.Level = own = to; Wait(5);
                    break;
                }
                case 9: what = "lock"; dm.SessionLocked(); Wait(Any(0.1, 2, 40)); dm.SessionUnlocked(); break;
                case 10:
                    what = "sleep"; dm.Suspending(); Wait(0.2);
                    if (r.Next(2) == 0) { sys.Battery = !(sys.Battery == true); powerAt = clock.Now; what += ", the charger switched meanwhile"; }
                    dm.Resumed();
                    break;
                case 11:
                {
                    var which = r.Next(2) == 0 ? laptop : monitor; string k = which.info.Key;
                    if (sys.Desk.Count > 1 && sys.Desk.Any(d => d.info.Key == k)) { what = k + " gone"; sys.Desk.RemoveAll(d => d.info.Key == k); }
                    else if (sys.Desk.All(d => d.info.Key != k)) { what = k + " back"; sys.Desk.Add(which); }
                    else continue;
                    dm.Refresh(); Wait(0.5);
                    break;
                }
                case 12:
                    sys.Video = !sys.Video; what = sys.Video ? "video" : "video over";
                    sys.Fullscreen.Clear(); if (sys.Video && r.Next(2) == 0) sys.Fullscreen.Add(sys.Desk[r.Next(sys.Desk.Count)].info.Monitor);
                    sys.Fg = sys.Desk[r.Next(sys.Desk.Count)].info.Monitor;
                    break;
                case 13: what = "dim now"; dm.DimNow(); Wait(r.NextDouble() * 4); break;
                default: what = "mouse"; var at = sys.Desk[r.Next(sys.Desk.Count)].info.Bounds; sys.MoveTo(at.Left + r.Next(1900), r.Next(1000)); Wait(r.NextDouble()); break;
            }
            did.Add(what);
            Wait(0.5); Chosen();
            if (r.Next(4) == 0) { Settled(what); did.Add("(checked)"); }
        }
        Settled("at the end");
        Wait(70); dm.Stop(); Eq(own, panel.Level, "after quitting, dimmed or not"); Eq(mine, ext.Level, "the monitor after quitting");
    }
}
