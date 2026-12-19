using System.Text.Json.Nodes;
using Ombra.App;
using Ombra.Engine;
using Ombra.Native;
using Ombra.Services;

namespace Ombra.Tests;

public static partial class Scenarios
{
    // ---- harness ------------------------------------------------------------------------

    sealed class Rig
    {
        public Dimmer Dm; public FakeSystem Sys; public FakeClock Clock; public Config Cfg;
        public DisplayState this[string key] => Dm.Displays.First(d => d.Info.Key == key);
        public FakeBrightness Hw(string key) => Sys.Desk.First(d => d.info.Key == key).hw;
        public FakeOverlay Overlay(string key) => Sys.Overlays.TryGetValue(key, out var o) ? o : null;
        public void Wait(double s) => Clock.Advance(s);
    }

    static Rig Desk(Action<FakeSystem> arrange = null, Action<Config> configure = null, bool keepJournal = false, Func<IBrightness, IHardwareQueue> queue = null)
    {
        Ui.Reset();
        var clock = new FakeClock(); Ui.Clock = clock;
        if (!keepJournal) { Journal.File = Path.Combine(Path.GetTempPath(), $"ombra-test-{Guid.NewGuid():N}.json"); }
        var sys = new FakeSystem();
        if (arrange == null) sys.Add("laptop", "Built-in display", new FakeBrightness(80), true);
        else arrange(sys);
        var cfg = new Config();
        cfg.Plugged.Bright = cfg.Battery.Bright = null;   // the screen's own level, unless a scenario is about setting it
        cfg.Plugged.Deep = cfg.Battery.Deep = true;
        configure?.Invoke(cfg);
        cfg.Normalize();
        var dm = new Dimmer(sys, () => cfg, (b, d) => queue?.Invoke(b) ?? new InlineQueue(b), a => a());
        dm.Start();
        clock.Advance(0.5);
        return new Rig { Dm = dm, Sys = sys, Clock = clock, Cfg = cfg };
    }

    static void Eq<T>(T want, T got, string what) { if (!Equals(want, got)) throw new Exception($"{what}: expected {want}, got {got}"); }
    static void True(bool b, string what) { if (!b) throw new Exception(what); }

    // ---- dimming ------------------------------------------------------------------------

    [Scenario("a display dims to the brightness set, after the wait, gradually")]
    public static void DimsAfterTheWait()
    {
        var r = Desk();
        r.Wait(118);
        Eq(80, r.Hw("laptop").Level, "still full just before the wait is up");
        Eq(0, r.Hw("laptop").Sets.Count, "nothing written before then");
        r.Wait(5);
        Eq(30, r.Hw("laptop").Level, "30%");
        Eq(Stage.Dim, r["laptop"].Stage, "stage");
        var sets = r.Hw("laptop").Sets;
        True(sets.Count >= 8, $"a fade, not a jump (only {sets.Count} steps)");
        True(sets.Zip(sets.Skip(1)).All(p => p.Second <= p.First), "every step goes down: " + string.Join(",", sets));
    }

    [Scenario("activity brings the brightness back to exactly where it was, quickly")]
    public static void WakesToTheSameLevel()
    {
        var r = Desk();
        r.Wait(125);
        r.Sys.MoveTo(300, 300);
        r.Wait(0.5);
        Eq(80, r.Hw("laptop").Level, "back to the level it had");
        r.Wait(0.5);   // and read back to confirm, a moment later
        Eq(Stage.Awake, r["laptop"].Stage, "awake");
        Eq(null, r["laptop"].Shade.Normal, "nothing left to put back");
    }

    [Scenario("a panel that reports a new level a moment late isn't written twice when it comes back")]
    public static void LaggingPanelNotRewritten()
    {
        var r = Desk(s => s.Add("laptop", "Built-in display", new FakeBrightness(80) { Lag = 0.05 }, true));
        r.Wait(125);
        r.Sys.Click();
        r.Wait(1.5);
        var sets = r.Hw("laptop").Sets;
        Eq(80, r.Hw("laptop").Level, "back");
        True(sets.Count(v => v == 80) == 1, "80 written once, not again after a stale read: " + string.Join(",", sets));
        Eq(null, r["laptop"].Shade.Normal, "and confirmed");
    }

    [Scenario("after the longer wait it goes down further, and the deep level is darker than the first")]
    public static void DeepStage()
    {
        var r = Desk();
        r.Wait(725);
        Eq(Stage.Deep, r["laptop"].Stage, "stage");
        Eq(10, r.Hw("laptop").Level, "10%");
        r.Sys.Click();
        r.Wait(0.5);
        Eq(80, r.Hw("laptop").Level, "back from deep in one go");
    }

    [Scenario("with the deeper stage off it stays at the first level")]
    public static void NoDeepStage()
    {
        var r = Desk(configure: c => c.Plugged.Deep = false);
        r.Wait(900);
        Eq(Stage.Dim, r["laptop"].Stage, "stage");
        Eq(30, r.Hw("laptop").Level, "level");
    }

    [Scenario("a level is never rounded to 0 unless 0 is what was asked for")]
    public static void NeverZeroByRounding()
    {
        Eq(1, Shade.Percent(3, 0.1), "3% at 10%");
        Eq(0, Shade.Percent(3, 0), "asked for 0");
        Eq(0, Shade.Percent(0, 0.3), "already at 0");
        Eq(50, Shade.Percent(50, 1), "full");
    }

    // ---- which display saw the activity ---------------------------------------------------

    static void TwoDisplays(FakeSystem s)
    {
        s.Add("laptop", "Built-in display", new FakeBrightness(80), true);
        s.Add("monitor", "DELL U2720Q", new FakeBrightness(60) { Kind = "DDC/CI", MaxFadeSteps = 6 });
    }

    [Scenario("the pointer moving on one display keeps that one awake while the other dims")]
    public static void PointerKeepsItsDisplayAwake()
    {
        var r = Desk(TwoDisplays);
        for (int i = 0; i < 30; i++) { r.Sys.MoveTo(2000 + i * 20 % 400, 300 + i * 10 % 200); r.Wait(5); }
        Eq(Stage.Awake, r["monitor"].Stage, "the monitor with the pointer");
        Eq(Stage.Dim, r["laptop"].Stage, "the laptop panel nobody used");
        Eq(30, r.Hw("laptop").Level, "laptop level");
    }

    [Scenario("typing counts for the display holding the focused window, not the one under the pointer")]
    public static void TypingCountsWhereTheFocusIs()
    {
        var r = Desk(TwoDisplays);
        r.Sys.Pointer = new POINT(500, 500);   // resting on the laptop
        r.Sys.Fg = r["monitor"].Info.Monitor;  // typing into a window on the monitor
        for (int i = 0; i < 30; i++) { r.Sys.Tick += 100; r.Dm.KeySeen(); r.Wait(5); }
        Eq(Stage.Awake, r["monitor"].Stage, "the monitor being typed on");
        Eq(Stage.Dim, r["laptop"].Stage, "the laptop under the idle pointer");
    }

    [Scenario("a resting hand's jitter doesn't count, but a slow drag adds up and does")]
    public static void JitterIgnored()
    {
        var r = Desk();
        r.Wait(60);
        // nudges of a pixel or two, back and forth, for a long time
        for (int i = 1; i <= 40; i++) { r.Sys.MoveTo(100 + i % 2 * 2, 100 + i % 3); r.Wait(2); }
        Eq(Stage.Dim, r["laptop"].Stage, "jitter kept it awake");
        // a slow, deliberate drag: a few pixels at a time, but it adds up
        for (int i = 1; i <= 6; i++) { r.Sys.MoveTo(100 + i * 3, 100); r.Wait(0.2); }
        Eq(Stage.Awake, r["laptop"].Stage, "a real movement woke it");
    }

    [Scenario("a click without moving counts for the display under the pointer and the focused one")]
    public static void ClickCounts()
    {
        var r = Desk(TwoDisplays);
        r.Sys.Pointer = new POINT(2200, 400);
        r.Sys.Fg = r["laptop"].Info.Monitor;
        r.Wait(118);
        r.Sys.Click();
        r.Wait(10);
        Eq(Stage.Awake, r["laptop"].Stage, "focused display");
        Eq(Stage.Awake, r["monitor"].Stage, "display under the pointer");
    }

    [Scenario("with 'each display on its own' off, any activity keeps every display awake")]
    public static void AnyActivityWakesAll()
    {
        var r = Desk(TwoDisplays, c => c.EachDisplayOnItsOwn = false);
        for (int i = 0; i < 30; i++) { r.Sys.MoveTo(2000 + i * 20, 300); r.Wait(5); }
        Eq(Stage.Awake, r["laptop"].Stage, "laptop");
        Eq(Stage.Awake, r["monitor"].Stage, "monitor");
    }

    [Scenario("working on a display Ombra doesn't dim: with 'all of them' the others stay awake until it's idle too, with 'that one' they dim")]
    public static void WorkingElsewhere()
    {
        foreach (bool own in new[] { false, true })
        {
            var r = Desk(TwoDisplays, c => { c.EachDisplayOnItsOwn = own; c.Prefs("monitor").Dim = false; });
            r.Sys.Fg = r["monitor"].Info.Monitor;
            for (int i = 0; i < 60; i++) { r.Sys.MoveTo(2000 + i * 10, 300); r.Wait(5); }
            Eq(own ? Stage.Dim : Stage.Awake, r["laptop"].Stage, $"own {own}: the laptop, five minutes into work on the monitor");
            r.Wait(125);
            Eq(Stage.Dim, r["laptop"].Stage, $"own {own}: the laptop, once nothing is in use");
            Eq(60, r.Hw("monitor").Level, $"own {own}: the monitor is never dimmed");
        }
    }

    [Scenario("a monitor over DDC/CI fades in a few big steps, not dozens of slow writes")]
    public static void DdcFewSteps()
    {
        var r = Desk(TwoDisplays);
        r.Wait(125);
        var sets = r.Hw("monitor").Sets;
        True(sets.Count <= 7, $"{sets.Count} writes: " + string.Join(",", sets));
        Eq(30, r.Hw("monitor").Level, "30%");
    }

    // ---- commands -----------------------------------------------------------------------

    [Scenario("Dim now dims at once, and taking the hand off the mouse doesn't undo it")]
    public static void DimNow()
    {
        var r = Desk();
        r.Wait(10);
        r.Dm.DimNow();
        r.Sys.MoveTo(140, 130);   // the click on "Dim now" and the hand leaving the mouse
        r.Wait(0.8);
        r.Sys.MoveTo(170, 160);
        r.Wait(2.5);
        Eq(Stage.Dim, r["laptop"].Stage, "still dimmed after the grace");
        Eq(30, r.Hw("laptop").Level, "level");
        r.Sys.MoveTo(400, 400);
        r.Wait(0.5);
        Eq(80, r.Hw("laptop").Level, "real activity afterwards wakes it");
    }

    [Scenario("pausing stops dimming; a timed pause ends by itself and the wait starts over")]
    public static void Pause()
    {
        var r = Desk();
        r.Dm.Pause(30 * 60);
        r.Wait(29 * 60);
        Eq(Stage.Awake, r["laptop"].Stage, "awake while paused");
        Eq(Hold.Paused, r["laptop"].Hold, "held by the pause");
        r.Wait(61);
        True(!r.Dm.Paused, "the pause ended");
        r.Wait(100);
        Eq(Stage.Awake, r["laptop"].Stage, "the wait starts over after the pause");
        r.Wait(30);
        Eq(Stage.Dim, r["laptop"].Stage, "then dims as usual");
    }

    [Scenario("pausing while dimmed brightens at once")]
    public static void PauseWhileDimmed()
    {
        var r = Desk();
        r.Wait(130);
        r.Dm.Pause(double.PositiveInfinity);
        r.Wait(1);
        Eq(80, r.Hw("laptop").Level, "level");
        r.Wait(3600);
        Eq(Stage.Awake, r["laptop"].Stage, "an open-ended pause holds");
        r.Dm.Resume();
        r.Wait(125);
        Eq(Stage.Dim, r["laptop"].Stage, "dims again after resuming");
    }

    [Scenario("a display's Preview shows the level on that display only, and it comes back after")]
    public static void Preview()
    {
        var r = Desk(TwoDisplays);
        r.Dm.Preview(0.25, "monitor");
        r.Wait(2.5);
        Eq(80, r.Hw("laptop").Level, "only the monitor previews");
        Eq(25, r.Hw("monitor").Level, "monitor at 25%");
        r.Dm.EndPreview();
        r.Wait(0.6);
        Eq(60, r.Hw("monitor").Level, "back");
        Eq(Stage.Awake, r["monitor"].Stage, "and counting down afresh");
    }

    // ---- Windows' own events ------------------------------------------------------------

    [Scenario("locking puts every display back; unlocking starts the wait over")]
    public static void Lock()
    {
        var r = Desk();
        r.Wait(125);
        r.Dm.SessionLocked();
        r.Wait(1);
        Eq(80, r.Hw("laptop").Level, "full on the lock screen");
        r.Wait(600);
        Eq(80, r.Hw("laptop").Level, "stays full while locked");
        r.Sys.Tick += 5000;   // the sign-in typing, which our reads never saw
        r.Dm.SessionUnlocked();
        r.Wait(100);
        Eq(Stage.Awake, r["laptop"].Stage, "the wait starts over");
    }

    [Scenario("going to sleep puts the brightness back before the machine stops")]
    public static void Sleep()
    {
        var r = Desk();
        r.Wait(725);
        Eq(10, r.Hw("laptop").Level, "deep");
        r.Dm.Suspending();
        Eq(80, r.Hw("laptop").Level, "back at once, synchronously");
        r.Dm.Resumed();
        r.Wait(60);
        Eq(Stage.Awake, r["laptop"].Stage, "awake after waking");
        Eq(80, r.Hw("laptop").Level, "level");
    }

    [Scenario("quitting puts every display back, overlays included")]
    public static void Quit()
    {
        var r = Desk(s => { s.Add("laptop", "Built-in display", new FakeBrightness(70), true); s.Add("tv", "Living room TV", null); });
        r.Wait(130);
        Eq(30, r.Hw("laptop").Level, "dimmed");
        True(r.Overlay("tv").Darkness > 0.6, "tv overlay dark");
        r.Dm.Stop();
        Eq(70, r.Hw("laptop").Level, "laptop back");
        Eq(0.0, r.Overlay("tv").Darkness, "overlay clear");
        True(r.Overlay("tv").Disposed, "overlay window gone");
        Eq(0, Journal.Read().Count, "nothing left to put back");
    }

    // ---- failing open --------------------------------------------------------------------

    [Scenario("a brightness that can't be read is never stepped down from a guess: the overlay dims instead")]
    public static void UnreadableUsesOverlay()
    {
        var r = Desk();
        r.Hw("laptop").ReadFails = true;
        r.Wait(125);
        Eq(0, r.Hw("laptop").Sets.Count, "the hardware wasn't touched");
        True(r.Overlay("laptop")?.Darkness > 0.6, "the overlay dimmed it");
        r.Sys.Click();
        r.Wait(0.5);
        Eq(0.0, r.Overlay("laptop").Darkness, "and lifts on activity");
        r.Hw("laptop").ReadFails = false;
        r.Wait(125);
        Eq(30, r.Hw("laptop").Level, "the next time, the hardware works again");
    }

    [Scenario("someone else changing the brightness while dimmed is left alone, not undone")]
    public static void DriftAdopted()
    {
        var r = Desk();
        r.Wait(125);
        r.Hw("laptop").Level = 55;   // the brightness keys (no input Windows counts), or Windows' slider
        r.Wait(3);
        Eq(Stage.Awake, r["laptop"].Stage, "treated as being back");
        r.Wait(5);
        Eq(55, r.Hw("laptop").Level, "the new level stays");
        Eq(null, r["laptop"].Shade.Normal, "the old level is forgotten");
        r.Wait(120);
        Eq(30, r.Hw("laptop").Level, "the next dim");
        r.Sys.Click(); r.Wait(1);
        Eq(55, r.Hw("laptop").Level, "comes back to the new level");
    }

    [Scenario("brightness left down by a run that died is put back at the next start")]
    public static void JournalRestoresAfterCrash()
    {
        var r = Desk();
        r.Wait(125);
        Eq(80, Journal.Read()["laptop"], "the level to put back is on disk while dimmed");
        // the process dies here: nothing restores. The panel keeps its low level.
        var hw = r.Hw("laptop");
        Eq(30, hw.Level, "left dimmed");
        var r2 = Desk(s => s.Add("laptop", "Built-in display", hw, true), keepJournal: true);
        Eq(80, hw.Level, "put back at start, before anything reads it as normal");
        Eq(0, Journal.Read().Count, "and forgotten");
        r2.Wait(125);
        Eq(30, hw.Level, "dims from the true level, not the left-over one");
    }

    [Scenario("a display unplugged while dimmed is let go; one plugged in is looked at")]
    public static void HotPlug()
    {
        var r = Desk(TwoDisplays);
        r.Wait(125);
        var mon = r.Hw("monitor");
        r.Sys.Desk.RemoveAll(d => d.info.Key == "monitor");
        r.Dm.Refresh();
        r.Wait(0.5);
        Eq(1, r.Dm.Displays.Count, "one display left");
        Eq(60, mon.Level, "the unplugged monitor was put back on its way out");
        r.Sys.Add("tv", "Living room TV", null);
        r.Dm.Refresh();
        r.Wait(0.5);
        True(r["tv"].Probed, "the new display was looked at");
        Eq(null, r["tv"].Shade.HardwareKind, "no brightness control: overlay");
    }

    [Scenario("a display without a brightness control dims with the overlay, in step with the levels")]
    public static void OverlayDims()
    {
        var r = Desk(s => s.Add("tv", "Living room TV", null));
        r.Wait(125);
        var o = r.Overlay("tv");
        True(Math.Abs(o.Darkness - 0.7) < 1e-6, $"70% dark at a 30% level, got {o.Darkness}");
        True(o.History.Count > 30, "faded, not jumped");
        r.Wait(600);
        True(Math.Abs(o.Darkness - 0.9) < 1e-6, "90% dark at the deep level");
        r.Sys.Click();
        r.Wait(0.5);
        Eq(0.0, o.Darkness, "clear");
    }

    // ---- holds --------------------------------------------------------------------------

    [Scenario("a playing video keeps the display it's on awake: the full-screen one, else the focused one")]
    public static void VideoHold()
    {
        var r = Desk(TwoDisplays);
        r.Sys.Video = true;
        r.Sys.Fullscreen.Add(r["monitor"].Info.Monitor);
        r.Sys.Fg = r["laptop"].Info.Monitor;
        r.Wait(130);
        Eq(Hold.Video, r["monitor"].Hold, "the video full screen on the monitor");
        Eq(Stage.Dim, r["laptop"].Stage, "the focused laptop still dims: the video isn't there");
        r.Sys.Fullscreen.Clear();
        r.Wait(1);
        Eq(Hold.Video, r["laptop"].Hold, "windowed: the focused display");
        r.Cfg.AwakeForVideo = false;
        r.Wait(130);
        Eq(Stage.Dim, r["laptop"].Stage, "the setting off: dims");
    }

    [Scenario("a video full screen on a TV Ombra doesn't dim, nobody touching anything: kept awake together, the laptop stays awake while it plays and dims once it's paused; each on its own, the laptop dims either way")]
    public static void VideoOnTheOtherDisplay()
    {
        foreach (bool together in new[] { true, false })
        {
            var r = Desk(s => { s.Add("laptop", "Built-in display", new FakeBrightness(80), true); s.Add("tv", "TV", null); }, c => { c.EachDisplayOnItsOwn = !together; c.Prefs("tv").Dim = false; });
            r.Sys.Fullscreen.Add(r["tv"].Info.Monitor); r.Sys.Fg = r["tv"].Info.Monitor;
            r.Sys.Video = true;
            r.Wait(400);
            Eq(together ? Stage.Awake : Stage.Dim, r["laptop"].Stage, $"together {together}: playing");
            r.Sys.Video = false;   // paused
            r.Wait(118);
            if (together) Eq(Stage.Awake, r["laptop"].Stage, "the whole wait from when it was paused");
            r.Wait(7);
            Eq(Stage.Dim, r["laptop"].Stage, $"together {together}: paused");
            r.Sys.Video = true; r.Wait(2);
            Eq(together ? Stage.Awake : Stage.Dim, r["laptop"].Stage, $"together {together}: playing again");
        }
    }

    [Scenario("only the chosen displays dim when 'all displays' is off")]
    public static void ChosenDisplays()
    {
        var r = Desk(TwoDisplays, c => c.Prefs("monitor").Dim = false);
        r.Wait(130);
        Eq(Stage.Dim, r["laptop"].Stage, "chosen");
        Eq(Hold.Off, r["monitor"].Hold, "not chosen");
        Eq(0, r.Hw("monitor").Sets.Count, "never touched");
    }

    [Scenario("a display set to use the overlay leaves its brightness alone")]
    public static void ForcedOverlay()
    {
        var r = Desk(configure: c => c.Prefs("laptop").Method = "overlay");
        r.Wait(125);
        Eq(0, r.Hw("laptop").Sets.Count, "hardware untouched");
        True(r.Overlay("laptop").Darkness > 0.6, "overlay");
    }

    [Scenario("changing the method while dimmed puts it back the old way before the new one")]
    public static void MethodChangeWhileDimmed()
    {
        var r = Desk();
        r.Wait(125);
        r.Cfg.Prefs("laptop").Method = "overlay";
        r.Dm.Reconfigure();
        r.Wait(3);
        Eq(80, r.Hw("laptop").Level, "hardware put back");
        True(r.Overlay("laptop").Darkness > 0.6, "and the overlay took over");
    }

    [Scenario("on battery the battery settings apply; plugging in switches back")]
    public static void BatteryProfile()
    {
        var r = Desk();
        r.Sys.Battery = true;
        r.Wait(65);
        Eq(Stage.Dim, r["laptop"].Stage, "a minute on battery");
        Eq(20, r.Hw("laptop").Level, "20%");
        r.Sys.Battery = false;
        r.Sys.Click();
        r.Wait(65);
        Eq(Stage.Awake, r["laptop"].Stage, "plugged in waits two minutes");
        r.Wait(60);
        Eq(30, r.Hw("laptop").Level, "and dims to 30%");
    }

    // ---- settings -----------------------------------------------------------------------

    [Scenario("settings out of range are pulled back in, the deeper stage darker than the first")]
    public static void ConfigNormalize()
    {
        var c = new Config();
        c.Plugged.DimAfter = 1; c.Plugged.DeepAfter = 5; c.Plugged.DimLevel = 200; c.Plugged.DeepLevel = 95; c.Fade = "wobbly";
        c.Displays["x"] = new DisplayPrefs { Method = "laser" };
        c.Normalize();
        Eq(Config.MinWait, c.Plugged.DimAfter, "shortest wait");
        Eq(Config.MinWait, c.Plugged.DeepAfter, "and the deeper one's");
        Eq(95, c.Plugged.DimLevel, "dim level");
        True(c.Plugged.DeepLevel < c.Plugged.DimLevel, "deep is darker");
        Eq("gentle", c.Fade, "fade");
        Eq("auto", c.Displays["x"].Method, "method");
    }

    [Scenario("a broken settings file falls back to the defaults and is kept aside, not thrown away")]
    public static void BrokenConfig()
    {
        string f = Path.Combine(Path.GetTempPath(), $"ombra-cfg-{Guid.NewGuid():N}.json");
        File.WriteAllText(f, "{ \"Plugged\": { \"DimAfter\": ");
        var c = Config.Load(f);
        Eq(120.0, c.Plugged.DimAfter, "default");
        True(File.Exists(f + ".broken"), "kept aside");
        c.Plugged.DimAfter = 300;
        c.Save(f);
        Eq(300.0, Config.Load(f).Plugged.DimAfter, "round trip");
    }

    [Scenario("a brightness changed while dimmed is kept even when someone comes back before the next check")]
    public static void ChangeJustBeforeWakeKept()
    {
        var r = Desk();
        r.Wait(125);
        r.Hw("laptop").Level = 55;   // Windows' slider, a moment before the hand reaches the mouse
        r.Sys.Click();
        r.Wait(1);
        Eq(55, r.Hw("laptop").Level, "the new level stays, not the one from before");
        Eq(Stage.Awake, r["laptop"].Stage, "awake");
        Eq(0, Journal.Read().Count, "nothing left to put back");
    }

    [Scenario("a display's Preview fades down the way dimming does, and comes back quickly")]
    public static void PreviewFades()
    {
        var r = Desk(s => s.Add("tv", "Living room TV", null));
        r.Dm.Preview(0.3, "tv");
        r.Wait(0.5);
        double mid = r.Overlay("tv").Darkness;
        True(mid > 0.02 && mid < 0.6, $"partway after half a second of a 2 s fade, got {mid:0.00}");
        r.Wait(2);
        True(Math.Abs(r.Overlay("tv").Darkness - 0.7) < 1e-6, "there after the fade");
        r.Dm.EndPreview();
        r.Wait(0.5);
        Eq(0.0, r.Overlay("tv").Darkness, "back");
    }

    [Scenario("settings from when there was an 'all displays' choice: every display on, unless it was a choice")]
    public static void AllDisplaysMigrates()
    {
        string f = Path.Combine(Path.GetTempPath(), $"ombra-cfg-{Guid.NewGuid():N}.json");
        File.WriteAllText(f, "{ \"Version\": 2, \"AllDisplays\": true, \"Displays\": { \"tv\": { \"Dim\": false } } }");
        Eq(true, Config.Load(f).Dims("tv"), "all displays: the TV is on");
        File.WriteAllText(f, "{ \"Version\": 2, \"AllDisplays\": false, \"Displays\": { \"tv\": { \"Dim\": false } } }");
        var c = Config.Load(f);
        Eq(false, c.Dims("tv"), "chosen: the TV stays off");
        Eq(true, c.Dims("laptop"), "a display not seen before is on");
        c.Save(f);
        True(!Shared.Vault.ReadText(f).Contains("AllDisplays"), "the old setting is gone from the file");
    }

    [Scenario("a paused full-screen video dims; a playing one keeps its display awake")]
    public static void PausedFullscreenVideoDims()
    {
        var r = Desk(TwoDisplays);   // the default settings
        r.Sys.Fullscreen.Add(r["monitor"].Info.Monitor);
        r.Sys.Fg = r["laptop"].Info.Monitor;
        r.Sys.Video = true;          // playing: it asks Windows to keep the screen on
        r.Wait(130);
        Eq(Hold.Video, r["monitor"].Hold, "playing");
        r.Sys.Video = false;         // paused: it stops asking
        r.Wait(125);
        Eq(Stage.Dim, r["monitor"].Stage, "a paused video left full screen dims");
    }

    [Scenario("settings from before version 3 dim further at the same moment as before, now counted from the first dim; the full-screen setting is gone")]
    public static void OldSettingsMigrate()
    {
        string f = Path.Combine(Path.GetTempPath(), $"ombra-cfg-{Guid.NewGuid():N}.json");
        File.WriteAllText(f, "{ \"Version\": 2, \"Plugged\": { \"DimAfter\": 120, \"DeepAfter\": 600 }, \"Battery\": { \"DimAfter\": 30, \"DeepAfter\": 600 }, \"AwakeForFullscreen\": true }");
        var c = Config.Load(f);
        Eq(480.0, c.Plugged.DeepAfter, "2 min, then 8 more: 10 as before");
        Eq(600.0, c.Battery.DeepAfter, "9.5 min is 10 on the slider");
        Eq((null, null, true), (c.Plugged.Bright, c.Battery.Bright, c.KeepBright), "the brightness is the screen's, still to be read");
        c.Save(f);
        Eq((null, true), (Config.Load(f).Plugged.Bright, Config.Load(f).KeepBright), "even if that's only at a later start");
        Eq(480.0, Config.Load(f).Plugged.DeepAfter, "once, not at every start");
        True(!Shared.Vault.ReadText(f).Contains("Fullscreen"), "gone from the file");
    }

    [Scenario("the two waits never change each other: the deeper one counts from the first dim, however long that takes")]
    public static void WaitsAreIndependent()
    {
        foreach (double first in new[] { 15.0, 300, 7200 })
            foreach (double more in new[] { 15.0, 120, 7200 })
            {
                var r = Desk(configure: c => { c.Plugged.DimAfter = first; c.Plugged.DeepAfter = more; });
                Eq((first, more), (r.Cfg.Plugged.DimAfter, r.Cfg.Plugged.DeepAfter), "as set");
                r.Clock.Advance(first - 2, 0.5); Eq(Stage.Awake, r["laptop"].Stage, $"{first}+{more}: before");
                r.Clock.Advance(5, 0.05); Eq(Stage.Dim, r["laptop"].Stage, $"{first}+{more}: dimmed");
                r.Clock.Advance(more - 6, 0.5); Eq(Stage.Dim, r["laptop"].Stage, $"{first}+{more}: not further yet");
                r.Clock.Advance(8, 0.05); Eq(Stage.Deep, r["laptop"].Stage, $"{first}+{more}: further");
            }
    }

    [Scenario("a level is the display's own brightness, whatever it had before (30% of 80% was 24%); one already darker is never made brighter, and comes back to what it had")]
    public static void LevelsAreTheDisplaysOwn()
    {
        foreach (int had in new[] { 100, 80, 55, 31, 30, 20, 10, 5, 0 })
        {
            var r = Desk(s => s.Add("laptop", "Built-in display", new FakeBrightness(had), true));
            r.Wait(130);
            Eq(Math.Min(had, 30), r.Hw("laptop").Level, $"from {had}%: dimmed");
            Eq(had <= 30, r["laptop"].Shade.AlreadyDarker, $"from {had}%: says it was darker already");
            True(r["laptop"].Shade.Level <= 1, $"from {had}%: and isn't shown as brighter");
            r.Wait(600);
            Eq(Math.Min(had, 10), r.Hw("laptop").Level, $"from {had}%: further");
            True(r.Hw("laptop").Sets.All(v => v <= had), $"from {had}%: never brighter on the way");
            r.Sys.Click(); r.Wait(2);
            Eq(had, r.Hw("laptop").Level, $"from {had}%: back");
            Eq(null, r["laptop"].Shade.Normal, $"from {had}%: confirmed");
        }
    }

    [Scenario("settings survive a save and load, every display's own settings included")]
    public static void ConfigRoundTrip()
    {
        string f = Path.Combine(Path.GetTempPath(), $"ombra-cfg-{Guid.NewGuid():N}.json");
        var c = new Config { Fade = "quick", EachDisplayOnItsOwn = false };
        c.Prefs("a").Dim = false; c.Prefs("b").Method = "overlay";
        c.Battery.DimLevel = 15; c.Battery.Bright = 55; c.Plugged.Bright = null;
        c.Save(f);
        var d = Config.Load(f);
        Eq(null, d.AllDisplays, "the old setting isn't written back");
        Eq("quick", d.Fade, "fade");
        Eq(false, d.Prefs("a").Dim, "a");
        Eq("overlay", d.Prefs("b").Method, "b");
        Eq(15, d.Battery.DimLevel, "battery level");
        Eq(55, d.Bright(true), "brightness on battery");
        Eq(null, d.Bright(false), "left alone while plugged in");
        Eq(false, d.EachDisplayOnItsOwn, "each on its own");
    }

    // ---- unusual hardware ---------------------------------------------------------------

    [Scenario("a panel with coarse brightness steps keeps dimming: its rounding isn't someone else's change")]
    public static void CoarseStepsKeepDimming()
    {
        var r = Desk(s => s.Add("laptop", "Built-in display", new FakeBrightness(80) { Steps = 20 }, true));
        r.Wait(125);
        Eq(20, r.Hw("laptop").Level, "30% rounded down to the panel's 20%");
        r.Wait(60);
        Eq(Stage.Dim, r["laptop"].Stage, "still dimmed a minute later");
        Eq(20, r.Hw("laptop").Level, "and still at its step");
        r.Sys.Click();
        r.Wait(1);
        Eq(80, r.Hw("laptop").Level, "back");
    }

    [Scenario("a monitor that takes brightness writes and ignores them is dimmed with the overlay")]
    public static void IgnoredWritesUseOverlay()
    {
        var r = Desk(s => s.Add("monitor", "Monitor", new FakeBrightness(70) { Kind = "DDC/CI", MaxFadeSteps = 6, IgnoresWrites = true }));
        r.Wait(126);
        True(r.Overlay("monitor")?.Darkness > 0.6, "the overlay dims it");
        Eq(null, r["monitor"].Shade.Normal, "no level left to put back");
        Eq(0, Journal.Read().Count, "nor on disk");
        r.Sys.Click();
        r.Wait(1);
        Eq(0.0, r.Overlay("monitor").Darkness, "clear again");
        int writes = r.Hw("monitor").Sets.Count;
        r.Wait(130);
        Eq(writes, r.Hw("monitor").Sets.Count, "the next dim goes straight to the overlay");
    }

    [Scenario("a display whose brightness never answers is dimmed with the overlay instead of never")]
    public static void HungReadUsesOverlay()
    {
        var r = Desk(s => s.Add("monitor", "Monitor", new FakeBrightness(70) { Kind = "DDC/CI" }), queue: b => new HungQueue(b));
        r.Wait(122);
        True(r.Overlay("monitor") == null || r.Overlay("monitor").Darkness < 0.01, "waiting for the read first");
        r.Wait(Shade.ReadTimeout + 3);
        True(r.Overlay("monitor")?.Darkness > 0.6, "then the overlay");
        Eq(0, r.Hw("monitor").Sets.Count, "the brightness wasn't touched");
        r.Sys.Click();
        r.Wait(1);
        Eq(0.0, r.Overlay("monitor").Darkness, "and it wakes");
    }

    [Scenario("mirrored displays are both in use when the pointer is on their shared picture")]
    public static void MirroredBothAwake()
    {
        var r = Desk(s =>
        {
            var a = s.Add("panel", "Built-in display", new FakeBrightness(80), true);
            var b = s.Add("projector", "Projector", null);
            b.Bounds = a.Bounds; b.Monitor = a.Monitor;
        });
        for (int i = 0; i < 30; i++) { r.Sys.MoveTo(300 + i * 20 % 200, 300); r.Wait(5); }
        Eq(Stage.Awake, r["panel"].Stage, "panel");
        Eq(Stage.Awake, r["projector"].Stage, "the mirror too");
    }

    [Scenario("a monitor that only answers later (it was off at startup) is found and dimmed with its brightness")]
    public static void MonitorFoundLater()
    {
        var r = Desk(s => { s.Add("laptop", "Built-in display", new FakeBrightness(80), true); s.Add("monitor", "Monitor", null); });
        Eq(null, r["monitor"].Shade.HardwareKind, "nothing at first");
        r.Sys.SetHardware("monitor", new FakeBrightness(60) { Kind = "DDC/CI", MaxFadeSteps = 6 });
        for (int i = 0; i < 130; i++) { r.Sys.MoveTo(2000 + i % 2 * 40, 300); r.Wait(5); }
        Eq("DDC/CI", r["monitor"].Shade.HardwareKind, "found on a later look");
        r.Wait(125);
        Eq(30, r.Hw("monitor").Level, "and dimmed through it");
    }

    [Scenario("a display unplugged while dimmed, that couldn't be put back then, is put back when it returns")]
    public static void UnpluggedWhileDimmedRestoredOnReturn()
    {
        var r = Desk(TwoDisplays);
        r.Wait(125);
        var mon = r.Hw("monitor");
        var info = r["monitor"].Info;
        mon.SetFails = true;   // already gone: the write goes nowhere
        r.Sys.Desk.RemoveAll(d => d.info.Key == "monitor");
        r.Dm.Refresh();
        r.Wait(1);
        Eq(30, mon.Level, "still dimmed, as it left");
        Eq(60, Journal.Read()["monitor"], "the level to put back is kept");
        mon.SetFails = false;
        r.Sys.Desk.Add((info, mon));
        r.Dm.Refresh();
        r.Wait(1);
        Eq(60, mon.Level, "put back when it came back");
        Eq(false, Journal.Read().ContainsKey("monitor"), "and forgotten");
    }

    [Scenario("no displays at all, then one plugged in: nothing breaks, and it dims")]
    public static void NoDisplaysThenOne()
    {
        var r = Desk(s => { });
        r.Wait(200);
        Eq(0, r.Dm.Displays.Count, "none");
        r.Sys.Add("tv", "Living room TV", null);
        r.Dm.Refresh();
        r.Wait(125);
        Eq(Stage.Dim, r["tv"].Stage, "the new one dims");
    }

    [Scenario("a dark overlay goes back on top while dimmed (a taskbar click raised the taskbar over it), and stops once clear")]
    public static void OverlayStaysOnTop()
    {
        var r = Desk(s => s.Add("tv", "Living room TV", null));
        r.Wait(125);
        int a = r.Overlay("tv").Raises;
        r.Wait(3);
        True(r.Overlay("tv").Raises - a >= 8, $"raised {r.Overlay("tv").Raises - a} times in 3 s while dimmed");
        r.Sys.Click();
        r.Wait(1);
        int b = r.Overlay("tv").Raises;
        r.Wait(5);
        Eq(b, r.Overlay("tv").Raises, "not once while clear");
    }

    [Scenario("a display that moves while dimmed takes its overlay with it")]
    public static void OverlayFollowsDisplay()
    {
        var r = Desk(s => s.Add("tv", "Living room TV", null));
        r.Wait(125);
        r.Sys.Desk[0].info.Bounds = new RECT(-1920, 200, 0, 1280);
        r.Dm.Refresh();
        r.Wait(1);
        Eq(-1920, r.Overlay("tv").Bounds.Left, "moved left");
        Eq(200, r.Overlay("tv").Bounds.Top, "and down");
    }

    // ---- commands and settings, the unusual paths ----------------------------------------

    [Scenario("Dim now dims a display a video is keeping awake, until that display is used")]
    public static void DimNowBeatsVideo()
    {
        var r = Desk(TwoDisplays);
        r.Sys.Video = true;
        r.Sys.Fg = r["laptop"].Info.Monitor;
        r.Wait(10);
        r.Dm.DimNow();
        r.Wait(3);
        Eq(Stage.Dim, r["laptop"].Stage, "dimmed despite the video");
        Eq(Stage.Dim, r["monitor"].Stage, "and the other one");
        r.Sys.MoveTo(400, 400);   // on the laptop
        r.Wait(1);
        Eq(Stage.Awake, r["laptop"].Stage, "used again: awake");
        r.Wait(200);
        Eq(Hold.Video, r["laptop"].Hold, "and the video holds it again");
        Eq(Stage.Dim, r["monitor"].Stage, "the monitor nobody touched stays dimmed");
    }

    // ---- the setup wizard ---------------------------------------------------------------

    [Scenario("the wizard offers an update only to something newer, and never repairs backwards")]
    public static void WizardChoices()
    {
        var v100 = new Version(1, 0, 0); var v101 = new Version(1, 0, 1); var v110 = new Version(1, 1, 0);
        var a = SetupWizard.Choices(v100, v101, null);
        True(a.update && a.updateTo == v101 && a.repair, "this setup is newer: update to it, or repair with it");
        var b = SetupWizard.Choices(v101, v100, null);
        True(!b.update && !b.repair, "this setup is older: neither");
        var c = SetupWizard.Choices(v100, v100, v110);
        True(c.update && c.updateTo == v110 && c.repair, "GitHub has newer: update to that; repair with this one");
        var d = SetupWizard.Choices(null, v100, v110);
        True(!d.update && !d.repair, "nothing installed: nothing to update or repair");
    }

    [Scenario("the wizard's pages slide forward from the right and back from the left")]
    public static void WizardSlides()
    {
        int[] order = { 0, 4, 1, 2, 3 };
        Eq(1, SetupWizard.SlideDir(order, 0, 4), "Welcome to Maintain: forward");
        Eq(-1, SetupWizard.SlideDir(order, 1, 4), "Options back to Maintain: back");
        Eq(0, SetupWizard.SlideDir(order, -1, 0), "the first page just appears");
    }

    // ---- updates ------------------------------------------------------------------------

    static JsonArray Releases(params (string tag, string url, string sha, string digest)[] rs)
    {
        var a = new JsonArray();
        foreach (var (tag, url, sha, digest) in rs)
            a.Add(new JsonObject
            {
                ["tag_name"] = tag, ["draft"] = false, ["prerelease"] = false, ["body"] = sha == null ? "notes" : "notes\n\nsha256: " + sha,
                ["assets"] = new JsonArray(new JsonObject { ["name"] = "OmbraSetup.exe", ["url"] = url, ["digest"] = digest }),
            });
        return a;
    }

    const string Asset = "https://api.github.com/repos/Scriptily/ombra-dimmer/releases/assets/";

    [Scenario("the updater takes the newest release of this repository, with its checksum")]
    public static void UpdaterPicksNewest()
    {
        string sha = new string('a', 64);
        var best = Updater.Latest(Releases(("v1.0.2", Asset + "1", sha, null), ("v1.2.0", Asset + "2", sha, "sha256:" + sha), ("v1.1.9", Asset + "3", sha, null)));
        Eq(new Version(1, 2, 0), best?.ver, "newest");
        Eq(sha, best?.sha, "checksum");
    }

    [Scenario("versions are X.Y, with .Z only for fixes after X.Y: shown that way, and v1.0 is the same version as a build of 1.0")]
    public static void UpdaterTwoPartVersions()
    {
        Eq("1.0", Updater.Short(new Version(1, 0, 0, 0)), "a build of 1.0 reads 1.0");
        Eq("1.0", Updater.Short(new Version(1, 0)), "and so does the tag");
        Eq("1.0.2", Updater.Short(new Version(1, 0, 2, 0)), "fixes after it show their count");
        string sha = new string('a', 64);
        Version Best(params string[] tags) => Updater.Latest(Releases(tags.Select(t => (t, Asset + t, sha, (string)null)).ToArray())).Value.ver;
        Eq(new Version(1, 0, 2), Best("v1.0", "v1.0.2"), "1.0.2 after 1.0");
        Eq(new Version(1, 1, 0), Best("v1.1", "v1.0.9"), "1.1 after 1.0.9");
        Eq(new Version(1, 10, 0), Best("v1.9.4", "v1.10"), "1.10 after 1.9.4 (numbers, not text)");
        // what the updater weighs: the newest release against the running build, both read as three numbers
        True(Updater.Three(new Version(1, 0)) <= Updater.Three(new Version(1, 0, 0, 0)), "running 1.0, release v1.0: up to date");
        True(Updater.Three(new Version(1, 0, 2)) > Updater.Three(new Version(1, 0, 0, 0)), "running 1.0, release v1.0.2: an update");
        True(Updater.Three(new Version(1, 0)) <= Updater.Three(new Version(1, 0, 0)), "running the old 1.0.0, the release renamed to v1.0: up to date");
        True(Best("v1.0") <= Updater.Three(new Version(1, 0, 0, 0)), "the release as the updater reads it, against this build: not an update");
    }

    [Scenario("the updater refuses a download from anywhere else, and a checksum GitHub disagrees with")]
    public static void UpdaterRefusesStrangers()
    {
        string sha = new string('b', 64);
        Eq(null, Updater.Latest(Releases(("v9.0.0", "https://evil.example/OmbraSetup.exe", sha, null))), "another host");
        Eq(null, Updater.Latest(Releases(("v9.0.0", "https://api.github.com/repos/someone/else/releases/assets/1", sha, null))), "another repository");
        var mismatch = Updater.Latest(Releases(("v9.0.0", Asset + "9", sha, "sha256:" + new string('c', 64))));
        Eq(null, mismatch?.sha, "a checksum GitHub's digest contradicts isn't trusted");
    }

    [Scenario("starting with Windows takes one entry and writes nothing when it's already right: the task in place means no re-registering and no Run entry beside it (Defender took the pair, rewritten at every launch, for malware persistence); the Run entry only where the task can't be registered")]
    public static void AutostartOneEntryNoRewrites()
    {
        const string exe = @"C:\Users\Someone\AppData\Local\Programs\Ombra\Ombra.exe";
        string run = Ombra.Shared.Autostart.RunCommand(exe);
        (bool task, int registers, int runWrites, string runAfter) Go(string target, string runBefore, bool canRegister = true)
        {
            int registers = 0, writes = 0; string runNow = runBefore;
            bool task = Ombra.Shared.Autostart.Ensure(exe, null, () => target, _ => { registers++; return canRegister; }, () => runNow, v => { writes++; runNow = v; });
            return (task, registers, writes, runNow);
        }

        var r = Go(exe, null);
        True(r.task, "the task in place");
        Eq(0, r.registers, "a launch with the task already right registers nothing");
        Eq(0, r.runWrites, "and touches no Run entry");

        r = Go(exe.ToUpperInvariant(), run);
        Eq(0, r.registers, "the same path in other case is the same task");
        Eq(null, r.runAfter, "an older version's backup Run entry is removed");

        r = Go(null, null);
        Eq(1, r.registers, "no task: it's registered once");
        Eq(0, r.runWrites, "with no Run entry beside it");

        r = Go(@"D:\Old\Ombra.exe", run);
        Eq(1, r.registers, "a task starting another copy is replaced");
        Eq(null, r.runAfter, "and the Run entry goes");

        r = Go(null, null, canRegister: false);
        True(!r.task, "the task can't be registered");
        Eq(run, r.runAfter, "so the Run entry starts it instead");
        r = Go(null, run, canRegister: false);
        Eq(0, r.runWrites, "a Run entry already right isn't written again");
    }
}
