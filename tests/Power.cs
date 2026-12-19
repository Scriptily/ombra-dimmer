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
        Eq(16, r.Hw("laptop").Level, "dimmed on battery");
        r.Sys.Click();
        r.Wait(5);
        Eq(80, r.Hw("laptop").Level, "awake again, and confirmed");
        var r2 = PowerLost(r, 16);
        Eq(80, r2.Hw("laptop").Level, "put back at the next start");
        Eq(1, r2.Hw("laptop").Sets.Count, "written once");
        r2.Wait(125);
        Eq(24, r2.Hw("laptop").Level, "and it dims from 80, not from 16");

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
        foreach (double at in new[] { 30.0, 70, 119, 121, 122.5, 125, 300, 599, 601, 605 })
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
                Eq(24, r.Hw("laptop").Level, when + ": then dims as plugged in");
                r.Sys.Battery = true; r.Dm.Reconfigure(); r.Wait(6);
                Eq(16, r.Hw("laptop").Level, when + ": unplugged while dimmed, the battery's level");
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
        Eq(16, r.Hw("laptop").Level, "dims a minute after");

        // plugged in again while dimmed: the longer wait brings it back, and runs from here
        r.Sys.Battery = false; r.Dm.Reconfigure();
        r.Wait(100);
        Eq(80, r.Hw("laptop").Level, "back when plugged in, and still full well after");
        r.Wait(25);
        Eq(24, r.Hw("laptop").Level, "dims two minutes after");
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
            Eq(16, r.Hw("laptop").Level, "dimmed");
            r.Sys.Saver = true; r.Hw("laptop").Level = 11;   // Windows takes 30% off what it finds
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
        Eq(16, c.Hw("laptop").Level, "dimmed again, to the battery's level");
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
