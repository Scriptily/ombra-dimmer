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
        public Page(Action<FakeSystem> arrange, Config cfg = null)
        {
            Ui.Reset(); Ui.Clock = Clock = new FakeClock();
            Journal.File = Path.Combine(Path.GetTempPath(), $"ombra-test-{Guid.NewGuid():N}.json");
            arrange(Sys);
            App.App app = null;
            Dm = new Dimmer(Sys, () => app.Cfg, (b, d) => new InlineQueue(b), a => a());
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
        p.Drag("s:ac:bright", 0.6);
        Eq((60, 30, 10), Now(), "brightness alone");
        Eq(60, p.Sys.Desk[0].hw.Level, "seen at once");
        p.Drag("s:dc:bright", 0.4);
        Eq(40, p.App.Cfg.Battery.Bright, "on battery"); Eq(60, p.Sys.Desk[0].hw.Level, "not on battery now: the screen stays");
        p.Drag("s:ac:level", 1.0);
        Eq((60, 55, 10), Now(), "Dim to stops below the brightness");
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
        Eq((7200.0, 600.0), (Ac().DimAfter, Ac().DeepAfter), "Dim after alone");
        p.Drag("s:ac:deepafter", 0.0);
        Eq((7200.0, 15.0, true), (Ac().DimAfter, Ac().DeepAfter, Ac().Deep), "Dim further after, with Dim after at its longest");
        p.Drag("s:ac:deepafter", 1.0);
        Eq((15.0, false), (Ac().DeepAfter, Ac().Deep), "never");
        True(p.Win.UxForTest.Zones.First(z => z.Id == "s:ac:deeplevel").Drag == null, "and its level is out of use");
        p.Drag("s:ac:deepafter", 0.5);
        Eq(true, Ac().Deep, "on again");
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
}
