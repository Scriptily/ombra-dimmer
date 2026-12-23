using System.Net;
using System.Runtime.InteropServices;
using Ombra.App;
using Ombra.Engine;
using Ombra.Native;
using Ombra.Services;
using Ombra.Shared;

namespace Ombra.Tests;

/// <summary>What keeps Ombra going when something around it fails: the taskbar, the network, a file, a driver, sleep.</summary>
public static partial class Scenarios
{
    [Scenario("a timer cancelled by another one due at the same moment doesn't run (two fades of one display took turns)")]
    public static void CancelledTimersStayCancelled()
    {
        Ui.Reset(); var clock = new FakeClock(); Ui.Clock = clock;
        long second = 0; var ran = new List<string>();
        Ui.After(1, () => { ran.Add("first"); Ui.Cancel(ref second); });
        second = Ui.After(1.001, () => ran.Add("second"));
        Ui.After(1.002, () => ran.Add("third"));
        clock.Now += 2;   // the thread was busy: all three are due at once
        Ui.RunTimers();
        Eq("first third", string.Join(" ", ran), "what ran");
        // one that runs the timers itself, as a menu's own loop does: nothing twice
        ran.Clear();
        Ui.After(1, () => { ran.Add("a"); Ui.RunTimers(); }); Ui.After(1, () => ran.Add("b"));
        clock.Now += 2; Ui.RunTimers();
        Eq("a b", string.Join(" ", ran), "each once");
    }

    [Scenario("going to sleep stays bright: the charger, a key or a preview in the moment before the PC stops doesn't dim it again for the whole of the sleep")]
    public static void NothingDimsOnTheWayToSleep()
    {
        foreach (string late in new[] { "charger", "key", "preview", "dim now" })
        {
            var r = Desk();
            if (late == "preview") { r.Dm.Preview(0.3, "laptop"); r.Wait(3); }
            else if (late == "dim now") { r.Dm.DimNow(); r.Wait(3); }
            else r.Wait(725);
            True(r.Hw("laptop").Level <= 30, late + ": dimmed");
            r.Dm.Suspending();
            Eq(80, r.Hw("laptop").Level, late + ": back");
            if (late == "charger") r.Sys.Battery = true;
            if (late == "key") { r.Dm.KeySeen(); r.Dm.Refresh(); }
            r.Dm.Reconfigure();
            r.Wait(4);
            Eq(80, r.Hw("laptop").Level, late + ": still bright as the PC stops");
            r.Dm.Resumed(); r.Wait(30);
            Eq(80, r.Hw("laptop").Level, late + ": and after");
        }
    }

    [Scenario("a brightness that couldn't be put back as the PC went to sleep is put back when it wakes (the screen stayed dark, and that became its level)")]
    public static void RestoredAfterSleepWhenItFailedBefore()
    {
        var r = Desk();
        r.Wait(125);
        r.Hw("laptop").SetFails = true;
        r.Dm.Suspending();
        Eq(30, r.Hw("laptop").Level, "the driver was already stopping");
        r.Hw("laptop").SetFails = false;
        r.Dm.Resumed(); r.Wait(2);
        Eq(80, r.Hw("laptop").Level, "back after waking");
        Eq(0, Journal.Read().Count, "and nothing owed");
        r.Wait(125); Eq(30, r.Hw("laptop").Level, "the next dim");
        r.Sys.Click(); r.Wait(2); Eq(80, r.Hw("laptop").Level, "comes back to its own level");
        // not a level from long ago: only the last sleep's
        r.Wait(125); r.Dm.Suspending(); r.Dm.Resumed(); r.Hw("laptop").Level = 55; r.Wait(1);
        r.Dm.Suspending(); r.Dm.Resumed(); r.Wait(3);
        Eq(55, r.Hw("laptop").Level, "a brightness chosen since stays");
    }

    [Scenario("a look at the displays that fails isn't the last one: a dimmed screen still wakes (nothing was left to wake it)")]
    public static void FailedLookIsntTheLast()
    {
        var r = Desk();
        r.Wait(125);
        r.Sys.Broken = true; r.Wait(5);
        r.Sys.Broken = false; r.Sys.Click(); r.Wait(2);
        Eq(80, r.Hw("laptop").Level, "awake again");
        r.Wait(125); Eq(30, r.Hw("laptop").Level, "and it goes on dimming");
    }

    [Scenario("the charger going in or out is announced, so the tray's \"dims after\" is the wait that applies now")]
    public static void TrayHearsOfTheCharger()
    {
        var r = Desk();
        r.Wait(5);
        int said = 0; r.Dm.Changed += () => said++;
        r.Wait(5); Eq(0, said, "nothing to say");
        r.Sys.Battery = true; r.Dm.Reconfigure(); r.Wait(0.2);
        True(said > 0, "said");
    }

    [Scenario("an update's brightness is still found when the first look at the screen is never answered")]
    public static void UnansweredLookAskedAgain()
    {
        string f = Path.Combine(Path.GetTempPath(), $"ombra-cfg-{Guid.NewGuid():N}.json");
        File.WriteAllText(f, "{ \"Version\": 2 }");
        using var p = new Page(Laptop, Config.Load(f), b => new DropsFirstRead(b));
        p.Clock.Advance(40);
        Eq((60, 60, false), (p.App.Cfg.Plugged.Bright ?? 0, p.App.Cfg.Battery.Bright ?? 0, p.App.Cfg.KeepBright), "read on a later look");
    }

    sealed class DropsFirstRead(IBrightness dev) : IHardwareQueue
    {
        int reads;
        public int Pending => 0;
        public void Read(Action<int?> done) { if (reads++ > 0) { int? v = dev.Get(); Ui.Post(() => done(v)); } }
        public void Set(int p, Action<bool> done = null) { bool ok = dev.Set(p); if (done != null) Ui.Post(() => done(ok)); }
        public bool SetAndWait(int p, int timeoutMs) => dev.Set(p);
        public void Dispose() { }
    }

    // ---- hardware ------------------------------------------------------------------------

    [Scenario("a display's control is let go of on its own thread once the call under way is over, never in the middle of it")]
    public static void ControlFreedAfterItsCall()
    {
        var dev = new Disposed();
        var q = new HardwareThread(dev, "test");
        q.Set(50); True(dev.Busy.Wait(2000), "a call under way");
        q.Dispose();
        True(!dev.Gone.Wait(100), "not freed during it");
        dev.Finish.Set();
        True(dev.Gone.Wait(2000), "freed after it");
        Eq((false, true), (dev.DuringCall, dev.OwnThread), "(during a call, on the thread that uses it)");
    }

    sealed class Disposed : IBrightness, IDisposable
    {
        public readonly ManualResetEventSlim Busy = new(false), Finish = new(false), Gone = new(false);
        volatile bool calling; int thread; public bool DuringCall, OwnThread;
        public string Kind => "test"; public int MaxFadeSteps => 40; public int? Get() => 50;
        public bool Set(int percent) { thread = Environment.CurrentManagedThreadId; calling = true; Busy.Set(); Finish.Wait(3000); calling = false; return true; }
        public void Dispose() { DuringCall = calling; OwnThread = Environment.CurrentManagedThreadId == thread; Gone.Set(); }
    }

    [Scenario("after Windows' management service restarts, the laptop's brightness works again on a new connection; a panel that has none isn't asked twice")]
    public static void WmiReconnects()
    {
        int calls = 0, drops = 0; bool connected = true;
        int Call() { calls++; if (connected && drops == 0) throw new COMException("RPC server unavailable", unchecked((int)0x800706BA)); return 40; }
        Eq(40, WmiPanel.Again(Call, () => connected, () => drops++), "the second try, on a new connection");
        Eq((2, 1), (calls, drops), "(calls, connections dropped)");
        calls = drops = 0; connected = false;
        bool threw = false;
        try { WmiPanel.Again<int>(() => { calls++; throw new COMException("not supported"); }, () => connected, () => drops++); } catch (COMException) { threw = true; }
        Eq((true, 1, 0), (threw, calls, drops), "a first connection that fails is a real failure");
    }

    [Scenario("mirrored monitors are dimmed by their brightness only if they share one: at different levels, or with one that can't say, the overlay does it (the second one came back at the first one's brightness)")]
    public static void MirroredMonitorsShareALevel()
    {
        int? T(params int?[] levels) => DdcMonitor.Together(levels.Length, i => levels[i]);
        Eq(60, T(60), "one monitor");
        Eq(60, T(60, 61), "the same, rounded differently");
        Eq(null, T(60, 80), "different levels");
        Eq(null, T(60, null), "one that doesn't answer");
        Eq(null, T(null, 60), "whichever it is");
        var tries = new int[3];
        True(DdcMonitor.SetEach(3, i => ++tries[i] > (i == 1 ? 1 : 0), () => { }), "all set");
        Eq("1 2 1", string.Join(" ", tries), "the one that missed the first write gets its own second try");
        tries = new int[2];
        True(!DdcMonitor.SetEach(2, i => { tries[i]++; return i == 0; }, () => { }), "one that never takes it: not done");
    }

    // ---- files ---------------------------------------------------------------------------

    [Scenario("a settings file another program has open for a moment is waited for; one held for longer is kept aside, never saved over with the defaults")]
    public static void LockedSettingsAreNotLost()
    {
        string dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"ombra-home-{Guid.NewGuid():N}")).FullName, f = Path.Combine(dir, "ombra.config.json");
        try
        {
            new Config { Fade = "quick" }.Save(f);
            var hold = new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var release = new Thread(() => { Thread.Sleep(300); hold.Dispose(); }); release.Start();
            Eq("quick", Config.Load(f).Fade, "read once it's free");
            release.Join();

            Config c;
            using (new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) c = Config.Load(f);
            Eq("gentle", c.Fade, "held for too long: the defaults, for now");
            c.Save(f);
            Eq("gentle", Config.Load(f).Fade, "saved");
            Eq("quick", Config.Load(f + ".broken").Fade, "and the old settings are beside them");

            // held while it's being saved
            hold = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read);
            release = new Thread(() => { Thread.Sleep(150); hold.Dispose(); }); release.Start();
            new Config { Fade = "none" }.Save(f);
            release.Join();
            Eq("none", Config.Load(f).Fade, "saved once it's free");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Scenario("a journal with an empty line in it still puts the other displays back (Ombra didn't start)")]
    public static void EmptyJournalLineSkipped()
    {
        Journal.File = Path.Combine(Path.GetTempPath(), $"ombra-test-{Guid.NewGuid():N}.json");
        File.WriteAllText(Journal.File, "{\"tv\":null,\"laptop\":{\"Normal\":80}}");
        FakeBrightness hw = new(16), tv = new(50);
        Eq(80, Journal.Read().Values.Single(), "the line that says something");
        var r = Desk(s => { s.Add("tv", "TV", tv, false); s.Add("laptop", "Built-in display", hw, true); }, keepJournal: true);
        Eq((80, 50), (hw.Level, tv.Level), "(put back, left alone)");
        r.Dm.Stop();
    }

    [Scenario("one old log another program has open doesn't keep the others from being cleaned of names")]
    public static void OneLockedLogDoesntStopTheRest()
    {
        string dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"ombra-log-{Guid.NewGuid():N}")).FullName;
        try
        {
            Log.Hide(@"C:\Users\Jo Example", "JO-LAPTOP");
            foreach (var n in new[] { "ombra.log.1", "ombra.log.2", "ombra.log.3" }) File.WriteAllText(Path.Combine(dir, n), "on JO-LAPTOP");
            using (new FileStream(Path.Combine(dir, "ombra.log.1"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Log.ScrubOld(dir);
            foreach (var n in new[] { "ombra.log.2", "ombra.log.3" }) Eq("on <pc>", File.ReadAllText(Path.Combine(dir, n)), n);
        }
        finally { Log.Hide(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.MachineName); Directory.Delete(dir, true); }
    }

    [Scenario("the example settings file is what a new install has")]
    public static void ExampleSettingsAreCurrent()
    {
        string example = Path.Combine(Path.GetDirectoryName(Assets()), "ombra.config.example.json");
        Eq(System.Text.Json.JsonSerializer.Serialize(new Config(), ConfigJson.Default.Config).ReplaceLineEndings("\n"), File.ReadAllText(example).Trim().ReplaceLineEndings("\n"), "ombra.config.example.json (dotnet run -- --example-config writes it)");
    }

    // ---- the tray, starting with Windows ---------------------------------------------------

    static App.App AppWith(Dimmer dm, FakeSystem sys, IClock clock) => new(new Config(), sys, dm, new Updater(clock), Path.Combine(Path.GetTempPath(), $"ombra-test-{Guid.NewGuid():N}.json"));

    [Scenario("a taskbar that won't take the icon at sign-in is asked again until it does, and a waiting notification follows it; quitting takes away one it was only too slow to confirm")]
    public static void TrayIconKeepsTrying()
    {
        Ui.Reset(); var clock = new FakeClock(); Ui.Clock = clock;
        var sys = new FakeSystem(); Laptop(sys);
        App.App app = null; var dm = new Dimmer(sys, () => app.Cfg, (b, d) => new InlineQueue(b), a => a()); app = AppWith(dm, sys, clock);
        bool ready = false; var asked = new List<uint>();
        var tray = new Tray(app, 0) { Shell = (uint m, ref NOTIFYICONDATAW d) => { asked.Add(m); return ready; } };
        tray.Add();
        tray.Notify("Ombra updated to 9.9", "");
        clock.Advance(10);
        int early = asked.Count(m => m == Win32.NIM_ADD);
        True(early is >= 3 and <= 5, $"asked again at first every few seconds ({early} times in 10 s)");
        Eq(0, asked.Count(m => m == Win32.NIM_SETVERSION), "nothing else is asked of an icon that isn't there");
        clock.Advance(300, 0.1);
        True(asked.Count(m => m == Win32.NIM_ADD) - early <= 12, "then less often");
        ready = true; asked.Clear();
        clock.Advance(31);
        Eq(1, asked.Count(m => m == Win32.NIM_ADD), "added once it can be");
        True(asked.Contains(Win32.NIM_SETVERSION), "and set up");
        True(asked.Count(m => m == Win32.NIM_MODIFY) >= 1, "with the notification that was waiting");
        clock.Advance(120, 0.1);
        Eq(1, asked.Count(m => m == Win32.NIM_ADD), "no more tries");

        ready = false; asked.Clear();
        tray = new Tray(app, 0) { Shell = tray.Shell }; tray.Add(); tray.Remove();
        True(asked.Contains(Win32.NIM_DELETE), "taken away");
        asked.Clear(); clock.Advance(60, 0.1); Eq(0, asked.Count, "and not tried again after that");
        dm.Stop();
    }

    [Scenario("a Windows account with an accent in its name: the sign-in task is recognized as this copy's, not registered again at every launch")]
    public static void AccentedPathIsTheSameTask()
    {
        const string exe = @"C:\Users\Jos\u00e9 P\u00e9rez\AppData\Local\Programs\Ombra\Ombra.exe";
        string real = System.Text.RegularExpressions.Regex.Unescape(exe.Replace(@"\", @"\\").Replace(@"\\u00e9", @"\u00e9"));
        True(real.Contains('é'), real);
        foreach (string e in new[] { "\ufffd", "?", "‚", "\u00c3\u00a9" })
            True(Autostart.SamePath(real.Replace("é", e), real), "read back as " + e);
        True(!Autostart.SamePath(@"D:\Old\Ombra.exe", real), "another copy");
        True(!Autostart.SamePath(real.Replace("Ombra.exe", "Other.exe"), real), "another program");
        True(!Autostart.SamePath(null, real), "no task");
        True(!Autostart.SamePath(@"C:\Users\Joe\Ombra.exe", @"C:\Users\Jon\Ombra.exe"), "plain names still have to match");
    }

    [Scenario("only the real Ombra registers itself to start with Windows, and two test copies on one folder know each other")]
    public static void TestCopiesKeepToThemselves()
    {
        True(App.App.RegistersItself("", false, false), "the installed one");
        True(!App.App.RegistersItself("-1a2b", false, false), "a copy with its own data folder");
        True(!App.App.RegistersItself("", true, false) && !App.App.RegistersItself("", false, true), "a dry run; one from the project folder");
        Eq("d65a1a7c", App.App.Tag(@"C:\Test Folder"), "the same name in every run"); Eq(App.App.Tag(@"c:\test folder"), App.App.Tag(@"C:\Test Folder"), "whatever the case");
    }

    // ---- windows -------------------------------------------------------------------------

    [Scenario("while Windows runs a loop of its own (an open tray menu, a window being moved) Ombra's timers and posted work go on, and stop with it")]
    public static void RunsInsideWindowsLoops()
    {
        Ui.Reset(); Ui.Clock = new RealClock();
        int timers = 0, posts = 0, pumps = 0; object me = new(), other = new();
        void Loop(double seconds)
        {
            for (double end = Ui.Clock.Now + seconds; Ui.Clock.Now < end; Thread.Sleep(1))
                while (Win32.PeekMessageW(out var msg, 0, 0, 0, Win32.PM_REMOVE)) Win32.DispatchMessageW(msg);
        }
        Pulse.Begin(me, () => { pumps++; Ui.Drain(); Ui.RunTimers(); });
        Ui.After(0.05, () => { timers++; Ui.After(0.05, () => timers++); }); Ui.Post(() => posts++);
        Loop(0.4);
        Eq((2, 1), (timers, posts), "(timers, posts) run inside the loop");
        Pulse.Begin(other, () => pumps++); Pulse.End(other); Pulse.End(other);
        pumps = 0; Loop(0.1); True(pumps > 0, "one ending doesn't stop it for the other");
        Pulse.End(me); pumps = 0; Loop(0.1);
        Eq(0, pumps, "stopped with it");
    }

    [Scenario("a slider lets go when something else takes the mouse mid-drag (Alt+Tab, an administrator prompt), where it had got to; a normal release still counts")]
    public static void SliderLetsGoOfALostMouse()
    {
        using var p = new Page(Laptop);
        p.Ids("Dimming");
        var ux = p.Win.UxForTest;
        nint At(double t) { var b = ux.Zones.First(z => z.Id == "s:ac:level").Box; return (nint)(((int)(b.CY + GlassCaption.H) << 16) | (int)(b.X + b.W * t)); }
        int Level() => p.App.Cfg.Plugged.DimLevel;
        p.Win.Handle(Win32.WM_LBUTTONDOWN, 1, At(0.5)); p.Win.Handle(Win32.WM_MOUSEMOVE, 1, At(0.4));
        p.Draw(2); int got = p.Win.WorkForTest.Plugged.DimLevel;
        p.Win.Handle(Win32.WM_CAPTURECHANGED, 0, 0);
        p.Win.Handle(Win32.WM_MOUSEMOVE, 0, At(0.1)); p.Draw(2); p.Clock.Advance(1);
        Eq(null, ux.Dragging, "let go"); Eq(got, Level(), "where it had got to, not where the pointer went");
        p.Win.Handle(Win32.WM_LBUTTONDOWN, 1, At(0.3)); p.Win.Handle(Win32.WM_MOUSEMOVE, 1, At(0.2)); p.Win.Handle(Win32.WM_LBUTTONUP, 0, At(0.2));
        p.Draw(2); p.Clock.Advance(1);
        True(Level() < got, $"released: {Level()}% from {got}%");
    }

    // ---- updates and the setup -------------------------------------------------------------

    /// <summary>GitHub: a list of releases with one newer version, and its setup as a stream of our own.</summary>
    sealed class GitHub(Func<Stream> setup) : HttpMessageHandler
    {
        public int Lists; public bool Offline;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c)
        {
            if (!r.RequestUri.AbsolutePath.EndsWith("/releases")) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(setup()) });
            Lists++;
            if (Offline) throw new HttpRequestException("offline");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Releases(("v99.0", Asset + "1", new string('a', 64), null)).ToJsonString()) });
        }
    }

    /// <summary>Some bytes, then nothing: a connection that went quiet.</summary>
    sealed class Quiet : MemoryStream
    {
        bool sent;
        public override async ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken c = default)
        {
            if (!sent) { sent = true; b.Span[..100].Clear(); return 100; }
            await Task.Delay(Timeout.Infinite, c); return 0;
        }
    }

    static void Until(FakeClock clock, Func<bool> done, string what)
    {
        for (int i = 0; i < 500 && !done(); i++) { Thread.Sleep(10); Ui.Drain(); }
        Ui.Drain();
        True(done(), what);
    }

    [Scenario("an update whose download goes quiet is given up on and tried again an hour later (it was waited on for good, and no check ran again)")]
    public static void StalledDownloadGivenUp()
    {
        Ui.Reset(); var clock = new FakeClock(); Ui.Clock = clock;
        var hub = new GitHub(() => new Quiet());
        var up = new Updater(clock, hub) { Cfg = () => new Config(), IsDev = () => false, Stalled = 0.2 };
        up.Start();
        clock.Advance(46, 0.5);
        Until(clock, () => hub.Lists == 1 && !up.Busy, "given up on");
        clock.Advance(Updater.RetryEvery - 60, 10); Eq(1, hub.Lists, "not at once");
        clock.Advance(120, 1); Until(clock, () => hub.Lists == 2 && !up.Busy, "asked again an hour later");
    }

    [Scenario("Ombra offline at startup looks for updates again an hour later, then once a day; started again after an update that couldn't be installed, not before the next day")]
    public static void UpdateChecksWhenOffline()
    {
        Ui.Reset(); var clock = new FakeClock(); Ui.Clock = clock;
        var hub = new GitHub(() => new MemoryStream(new byte[10])) { Offline = true };   // 10 bytes that don't match the hash
        var up = new Updater(clock, hub) { Cfg = () => new Config(), IsDev = () => false };
        up.Start();
        clock.Advance(46, 0.5); Until(clock, () => hub.Lists == 1 && !up.Busy, "at startup");
        hub.Offline = false;
        clock.Advance(Updater.RetryEvery + 10, 10); Until(clock, () => hub.Lists == 2 && !up.Busy, "an hour later");
        clock.Advance(20 * 3600, 60); Thread.Sleep(30); Ui.Drain(); Eq(2, hub.Lists, "reached: once a day from then on");
        clock.Advance(5 * 3600, 60); Until(clock, () => hub.Lists == 3 && !up.Busy, "a day later");

        Ui.Reset(); hub.Lists = 0;
        up = new Updater(clock, hub) { Cfg = () => new Config(), IsDev = () => false };
        up.Start(afterFailedUpdate: true);
        clock.Advance(23 * 3600, 60); Thread.Sleep(30); Ui.Drain(); Eq(0, hub.Lists, "after a failed update: a day's rest");
        clock.Advance(2 * 3600, 60); Until(clock, () => hub.Lists == 1 && !up.Busy, "then as usual");
    }

    [Scenario("the setup's last page says what happened: a failed install isn't \"installed\", a failed uninstall isn't \"gone\"")]
    public static void SetupSaysWhatHappened()
    {
        Eq("Ombra is ready", SetupWizard.Outcome(false, false, false, false).title, "installed");
        foreach (bool had in new[] { false, true })
        {
            var (title, sub) = SetupWizard.Outcome(false, true, had, false);
            True(!title.Contains("ready") && !title.Contains("is installed") && !sub.Contains("tray"), $"failed: {title}. {sub}");
        }
        True(!SetupWizard.Outcome(true, true, true, true).sub.Contains("gone"), "a failed uninstall");
        // the setup's own version stands in for a download that failed only if it's an update too
        True(!SetupWizard.StandsIn(new Version(1, 5, 0), new Version(1, 4, 0)), "an older setup doesn't take Ombra back a version");
        True(SetupWizard.StandsIn(null, new Version(1, 4, 0)) && SetupWizard.StandsIn(new Version(1, 3, 0), new Version(1, 4, 0)), "a first install, or one over an older Ombra, goes on without it");
    }
}
