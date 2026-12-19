using System.Runtime.InteropServices;
using Ombra.App;
using Ombra.Engine;
using Ombra.Render;
using Ombra.Services;
using Vortice.Direct2D1;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Ombra.Tests;

/// <summary>
/// Settings in combination: any mix of every setting, run through a simulated day on three displays (a laptop
/// panel, a monitor with its own brightness, a TV that only has the overlay), with every Settings page drawn
/// along the way. A sweep of random mixes finds what single-setting scenarios miss: two settings that are each
/// fine alone and wrong together.
/// </summary>
public static partial class Scenarios
{
    /// <summary>An offscreen software target: draws exactly what the window would, and can be saved to look at.</summary>
    internal sealed class Offscreen : IDisposable
    {
        public readonly ID2D1DeviceContext Ctx;
        public readonly ID2D1Bitmap1 Target;
        readonly int w, h;
        /// <param name="scale">the screen's scale: w and h are the window's own units, as it draws in them</param>
        public Offscreen(int dipW, int dipH, float scale = 1)
        {
            if (Gfx.D2DDevice == null) Gfx.Init(true);
            w = (int)(dipW * scale); h = (int)(dipH * scale);
            Ctx = Gfx.D2DDevice.CreateDeviceContext(DeviceContextOptions.None);
            Target = Ctx.CreateBitmap(new SizeI(w, h), IntPtr.Zero, 0,
                new BitmapProperties1(new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied), 96 * scale, 96 * scale, BitmapOptions.Target));
            Ctx.Target = Target;
            Ctx.Dpi = new Vortice.Mathematics.Size(96 * scale, 96 * scale);
        }
        /// <summary>The picture's bytes (BGRA), row after row.</summary>
        public byte[] Pixels()
        {
            using var read = Ctx.CreateBitmap(new SizeI(w, h), IntPtr.Zero, 0, new BitmapProperties1(Target.PixelFormat, Target.Dpi.Width, Target.Dpi.Height, BitmapOptions.CpuRead | BitmapOptions.CannotDraw));
            read.CopyFromBitmap(Target);
            var map = read.Map(MapOptions.Read);
            try
            {
                var px = new byte[w * h * 4];
                for (int y = 0; y < h; y++) System.Runtime.InteropServices.Marshal.Copy(map.Bits + y * (int)map.Pitch, px, y * w * 4, w * 4);
                return px;
            }
            finally { read.Unmap(); }
        }
        public void Draw(Action<ID2D1DeviceContext> draw)
        {
            Ctx.BeginDraw();
            Ctx.Clear(new Color4(0.08f, 0.08f, 0.1f, 1));
            draw(Ctx);
            Ctx.EndDraw().CheckError();
        }
        public void Dispose() { Ctx.Target = null; Target.Dispose(); Ctx.Dispose(); }
    }

    static readonly string[] SweepKeys = { "laptop", "monitor", "tv" };

    static Config RandomConfig(Random r)
    {
        Profile P() => new()
        {
            DimAfter = Config.WaitStops[r.Next(Config.WaitStops.Length)],
            DimLevel = r.Next(5, 91),
            Deep = r.Next(2) == 0,
            DeepAfter = Config.WaitStops[r.Next(Config.WaitStops.Length)],
            DeepLevel = r.Next(0, 60),
            Bright = r.Next(4) == 0 ? null : r.Next(5, 101),
        };
        var c = new Config
        {
            Plugged = P(), Battery = P(),
            UseBatteryProfile = r.Next(2) == 0, SetBrightness = r.Next(2) == 0,
            Fade = new[] { "gentle", "quick", "none" }[r.Next(3)],
            EachDisplayOnItsOwn = r.Next(2) == 0,
            AwakeForFullscreen = r.Next(2) == 0,
            AwakeForVideo = r.Next(2) == 0,
            StartWithWindows = r.Next(2) == 0,
            AutoUpdate = r.Next(2) == 0,
        };
        foreach (var k in SweepKeys)
            if (r.Next(3) > 0) c.Displays[k] = new DisplayPrefs { Dim = r.Next(4) > 0, Method = r.Next(4) == 0 ? "overlay" : "auto", Name = k };
        c.Normalize();
        return c;
    }

    static string Differs(Config c)
    {
        string Pr(Profile p) => $"{(c.SetBrightness && p.Bright != null ? $"at {p.Bright}%, " : "")}{p.DimAfter:0}s->{p.DimLevel}%" + (p.Deep ? $", {p.DeepAfter:0}s->{p.DeepLevel}%" : "");
        return $"plugged {Pr(c.Plugged)}; battery {Pr(c.Battery)} (used: {c.UseBatteryProfile}); fade {c.Fade}; own {c.EachDisplayOnItsOwn}; " +
            $"fullscreen {c.AwakeForFullscreen}; video {c.AwakeForVideo}; " +
            string.Join(", ", c.Displays.Select(kv => $"{kv.Key} {(kv.Value.Dim ? "on" : "off")} {kv.Value.Method}"));
    }

    // a quarter each, so the suite's parts can share them out
    [Scenario("any mix of settings, through a simulated day on three displays with every Settings page drawn: brightness always comes back, a switched-off display is never dimmed, battery settings apply only on battery, a pause holds")]
    public static void SettingsMixesSweep1() => SettingsMixes(0);
    [Scenario("any mix of settings, through a simulated day on three displays with every Settings page drawn: brightness always comes back, a switched-off display is never dimmed, battery settings apply only on battery, a pause holds (more of them, 2 of 4)")]
    public static void SettingsMixesSweep2() => SettingsMixes(1);
    [Scenario("any mix of settings, through a simulated day on three displays with every Settings page drawn: brightness always comes back, a switched-off display is never dimmed, battery settings apply only on battery, a pause holds (more of them, 3 of 4)")]
    public static void SettingsMixesSweep3() => SettingsMixes(2);
    [Scenario("any mix of settings, through a simulated day on three displays with every Settings page drawn: brightness always comes back, a switched-off display is never dimmed, battery settings apply only on battery, a pause holds (more of them, 4 of 4)")]
    public static void SettingsMixesSweep4() => SettingsMixes(3);

    static void SettingsMixes(int quarter)
    {
        int seeds = Environment.GetEnvironmentVariable("OMBRA_SWEEP") is { Length: > 0 } n ? int.Parse(n) : 40;
        using var off = new Offscreen(880, 660);
        for (int seed = quarter; seed < seeds; seed += 4)
        {
            var r = new Random(seed);
            var cfg = RandomConfig(r);
            string step = "start";
            try { SweepDay(cfg, r, off, s => step = s); }
            catch (Exception ex)
            {
                throw new Exception($"seed {seed}, at \"{step}\": {ex.Message}\n    settings: {Differs(cfg)}" +
                    (ex is NullReferenceException or InvalidOperationException or IndexOutOfRangeException or ArgumentException or KeyNotFoundException ? "\n" + ex.StackTrace : ""));
            }
        }
    }

    static void SweepDay(Config cfg, Random r, Offscreen off, Action<string> at)
    {
        Ui.Reset();
        var clock = new FakeClock(); Ui.Clock = clock;
        Journal.File = Path.Combine(Path.GetTempPath(), $"ombra-test-{Guid.NewGuid():N}.json");
        string saved = Path.Combine(Path.GetTempPath(), $"ombra-test-{Guid.NewGuid():N}.config.json");
        var sys = new FakeSystem { Battery = r.Next(2) == 0, Has = true };
        var levels = new Dictionary<string, int> { ["laptop"] = 20 + r.Next(80), ["monitor"] = 20 + r.Next(80) };
        sys.Add("laptop", "Built-in display", new FakeBrightness(levels["laptop"]), true);
        sys.Add("monitor", "Monitor", new FakeBrightness(levels["monitor"]));
        sys.Add("tv", "TV", null);
        // the dimmer reads the app's settings, as it does in Ombra: Settings changes them through the app
        App.App app = null;
        var dm = new Dimmer(sys, () => app.Cfg, (b, d) => new InlineQueue(b), a => a());
        app = new App.App(cfg, sys, dm, new Updater(clock), saved);
        var win = new SettingsWindow(app);
        win.OpenForTest();
        dm.Start();
        try
        {
            var hw = sys.Desk.ToDictionary(d => d.info.Key, d => d.hw);
            DisplayState D(string k) => dm.Displays.First(d => d.Info.Key == k);
            double Dark(string k) => sys.Overlays.TryGetValue(k, out var o) && !o.Disposed ? o.Darkness : 0;

            // the promises, checked at every moment of the day
            bool previewing = false;
            // a display switched off is never made darker, and one switched off while dimmed is back to full a
            // moment later (it fades in, as waking does)
            var offSince = new Dictionary<string, double>();
            var lastLevel = new Dictionary<string, int>(); var lastDark = new Dictionary<string, double>();
            void Check()
            {
                foreach (var k in SweepKeys)
                {
                    int lvl = hw[k]?.Level ?? 0; double dark = Dark(k);
                    if (Dims(k) || previewing) offSince.Remove(k);
                    else
                    {
                        if (!offSince.ContainsKey(k)) offSince[k] = clock.Now;
                        else
                        {
                            if (hw[k] != null && lvl < lastLevel[k]) throw new Exception($"{k} is switched off but was dimmed from {lastLevel[k]} to {lvl}");
                            if (dark > lastDark[k] + 1e-6) throw new Exception($"{k} is switched off but its overlay darkened ({lastDark[k]:0.00} to {dark:0.00})");
                        }
                        if (clock.Now - offSince[k] > 1.5)
                        {
                            if (hw[k] != null && lvl != levels[k]) throw new Exception($"{k} has been switched off for {clock.Now - offSince[k]:0.0} s, still at {lvl} (from {levels[k]})");
                            if (dark > 0.001) throw new Exception($"{k} has been switched off for {clock.Now - offSince[k]:0.0} s, its overlay still dark ({dark:0.00})");
                        }
                    }
                    lastLevel[k] = lvl; lastDark[k] = dark;
                }
            }
            int frame = 0;
            void Run(double secs, double dt = 0.05)
            {
                for (double t = 0; t < secs - 1e-9; t += dt)
                {
                    // long stretches of nothing happening move in bigger steps (fades and wakes run at 10 ms)
                    clock.Advance(Math.Min(dt, secs - t), dt >= 0.25 ? 0.05 : 0.01);
                    Check();
                    // the window drawn through fades and wakes; a long wait is only drawn where it ends
                    if (dt < 0.25 && frame++ % 30 == 0) Draw();
                }
                Draw();
            }
            void Draw()
            {
                off.Draw(ctx => win.DrawForTest(ctx, 880, 660));
                win.UxForTest.Step(1 / 60.0);
            }
            void Pages()
            {
                foreach (var (name, _) in SettingsWindow.Sections)
                {
                    at("Settings, " + name);
                    win.GoTo(name);
                    for (int k = 0; k < 3; k++) Draw();
                    for (int k = 1; k <= 3; k++) { win.ScrollForTest(k * 300); Draw(); }
                }
                win.GoTo("Home");
            }
            // everything awake again: the pointer crosses every display (with each display on its own, activity
            // on one doesn't wake the others)
            void WakeAll()
            {
                foreach (var d in sys.Desk) { var b = d.info.Bounds; sys.MoveTo(b.Left + 200, b.Top + 200); Run(0.3); }
                Run(1.5);
            }
            void AllBack(string when)
            {
                foreach (var k in SweepKeys)
                {
                    if (hw[k] != null && hw[k].Level != levels[k]) throw new Exception($"{when}: {k}'s brightness is {hw[k].Level}, not the {levels[k]} it had");
                    if (Dark(k) > 0.001) throw new Exception($"{when}: {k}'s overlay is still dark ({Dark(k):0.00})");
                    if (D(k).Stage != Stage.Awake) throw new Exception($"{when}: {k} is {D(k).Stage}");
                }
            }
            // what the settings say, worked out here and not through Config's own helpers, so a bug in those shows
            bool Dims(string k) => !cfg.Displays.TryGetValue(k, out var dp) || dp.Dim;
            Profile Active() => sys.OnBattery == true && cfg.UseBatteryProfile ? cfg.Battery : cfg.Plugged;

            // the laptop's own brightness, where the settings choose one for the power source: what it comes back to from then on
            void Chosen()
            {
                offSince.Clear();
                if (cfg.SetBrightness && cfg.UseBatteryProfile && Active().Bright is int b) levels["laptop"] = b;
            }

            at("start"); Chosen(); Run(1); Pages();

            // the wait: nothing dims early, and everything switched on dims once the right profile's wait is up
            at("the wait"); sys.Click(); Run(0.5);
            var p = Active();
            var other = ReferenceEquals(p, cfg.Battery) ? cfg.Plugged : cfg.Battery;
            Run(p.DimAfter - 2, 0.25);
            foreach (var k in SweepKeys)
                if (D(k).Stage != Stage.Awake) throw new Exception($"{k} dimmed {p.DimAfter - 2:0} s in, before its wait of {p.DimAfter:0} s ({(sys.OnBattery == true ? "on battery" : "plugged in")}, the other profile waits {other.DimAfter:0} s)");
            Run(4 + cfg.FadeOutSeconds, 0.05);
            foreach (var k in SweepKeys)
            {
                bool should = Dims(k) && !(p.Deep && p.DeepAfter <= p.DimAfter + 4);
                if (Dims(k) && D(k).Stage == Stage.Awake) throw new Exception($"{k} is switched on but didn't dim after {p.DimAfter:0} s");
                if (should && hw[k] != null && cfg.Prefs(k).Method == "auto")
                {
                    int want = (int)Math.Round(levels[k] * p.DimLevel / 100.0, MidpointRounding.AwayFromZero);
                    if (Math.Abs(hw[k].Level - want) > 1) throw new Exception($"{k} dimmed to {hw[k].Level}, not {p.DimLevel}% of {levels[k]} ({want}): the {(sys.OnBattery == true ? "battery" : "plugged-in")} settings");
                }
            }
            Pages();
            at("wake"); WakeAll(); AllBack("after waking");

            // the deeper stage, if it's on, then back
            if (p.Deep)
            {
                at("deeper"); sys.Click(); Run(0.5);
                Run(p.DeepAfter + 3 + cfg.FadeOutSeconds, 0.25);
                foreach (var k in SweepKeys) if (Dims(k) && D(k).Stage != Stage.Deep) throw new Exception($"{k} isn't in the deeper stage after {p.DeepAfter:0} s ({D(k).Stage})");
                Pages();
                at("wake from deeper"); WakeAll(); AllBack("after the deeper stage");
            }

            // plugged in or out while dimmed: the other profile from then on, and brightness still comes back
            at("power changes while dimmed");
            Run(p.DimAfter + 2 + cfg.FadeOutSeconds, 0.25);
            sys.Battery = !(sys.Battery == true);
            Chosen(); dm.Reconfigure(); Run(3);
            WakeAll(); AllBack("after the power source changed while dimmed");

            // a video playing (Windows asked to keep the screen on)
            at("a video");
            sys.Video = true; sys.Click(); Run(0.5);
            Run(Active().DimAfter + 3, 0.25);
            if (cfg.AwakeForVideo) foreach (var k in SweepKeys) if (D(k).Stage != Stage.Awake) throw new Exception($"{k} dimmed during a playing video");
            sys.Video = false; WakeAll(); AllBack("after the video");

            // a pause holds through a wait several times as long, and the countdown starts over after it
            at("paused");
            dm.Pause(double.PositiveInfinity); Run(1);
            Run(Math.Min(3 * Active().DimAfter, 4 * 3600), 5);
            foreach (var k in SweepKeys) if (D(k).Stage != Stage.Awake) throw new Exception($"{k} dimmed while paused");
            AllBack("while paused");
            dm.Resume(); Run(1); Pages();

            // settings changed midway, as Settings does it, while dimmed: what was dimmed comes back the old way
            at("settings changed while dimmed");
            Run(Active().DimAfter + 2 + cfg.FadeOutSeconds, 0.25);
            var next = RandomConfig(r);
            app.Apply(next); cfg = app.Cfg; Chosen(); Run(3);
            Pages();
            WakeAll(); AllBack("after settings changed while dimmed");

            // Dim now, then a preview from the Displays page, then quitting
            at("dim now"); dm.DimNow(); Run(3); WakeAll(); AllBack("after Dim now");
            at("preview");
            previewing = true; dm.Preview(0.6, "tv", true); Run(3); dm.EndPreview(); Run(2); previewing = false;
            AllBack("after a preview");
            at("dimmed, then quit");
            Run(Active().DimAfter + 2 + cfg.FadeOutSeconds, 0.25);
            dm.Stop(); Run(1);
            foreach (var k in SweepKeys)
            {
                if (hw[k] != null && hw[k].Level != levels[k]) throw new Exception($"after quitting: {k}'s brightness is {hw[k].Level}, not {levels[k]}");
                if (Dark(k) > 0.001) throw new Exception($"after quitting: {k}'s overlay is still dark");
            }
        }
        finally { try { File.Delete(saved); File.Delete(Journal.File); } catch { } }
    }

    [Scenario("Esc closes an open \"?\" first; the window itself closes when Esc is let go, not pressed, so the release doesn't reach the window behind")]
    public static void EscapeClosesOnRelease()
    {
        Ui.Reset(); var clock = new FakeClock(); Ui.Clock = clock;
        var sys = new FakeSystem();
        sys.Add("laptop", "Built-in display", new FakeBrightness(80), true);
        var cfg = new Config();
        App.App app = null;
        var dm = new Dimmer(sys, () => app.Cfg, (b, d) => new InlineQueue(b), a => a());
        app = new App.App(cfg, sys, dm, new Updater(clock), Path.Combine(Path.GetTempPath(), $"ombra-test-{Guid.NewGuid():N}.json"));
        var win = new SettingsWindow(app);
        win.OpenForTest();
        using var off = new Offscreen(880, 660);
        void Draw() { off.Draw(ctx => win.DrawForTest(ctx, 880, 660)); win.UxForTest.Step(1 / 60.0); }
        // "Each display on its own" has one, at the foot of the Displays page
        win.GoTo("Displays"); Draw(); Draw(); win.ScrollForTest(2000); for (int i = 0; i < 40; i++) Draw();
        var help = win.UxForTest.Zones.FirstOrDefault(z => z.Id.StartsWith("help:") && z.Id != "help:dismiss");
        True(help != null, "the Displays page has a \"?\" (zones: " + string.Join(" ", win.UxForTest.Zones.Select(z => z.Id)) + ")");
        help.Click(); Draw();

        Eq(null, win.Escape(false), "a release with no press seen (Esc pressed in another window) closes nothing");
        Eq("help", win.Escape(true), "the press closes the open \"?\"");
        Eq(null, win.Escape(false), "and its release leaves the window open");
        Eq("wait", win.Escape(true), "with nothing open, the press only gets ready to close");
        Eq("window", win.Escape(false), "the release closes the window");
        Eq(null, win.Escape(false), "once");
    }

    [Scenario("a note under a card reads as its footnote: closer to the card than to the next section's title, lined up with the card's text, and never cut short")]
    public static void NotesTuckUnderTheirCard()
    {
        Ui.Reset(); var clock = new FakeClock(); Ui.Clock = clock;
        var sys = new FakeSystem();
        sys.Add("laptop", "Built-in display", new FakeBrightness(80), true);
        sys.Add("monitor", "Monitor", new FakeBrightness(60));
        App.App app = null;
        var dm = new Dimmer(sys, () => app.Cfg, (b, d) => new InlineQueue(b), a => a());
        app = new App.App(new Config(), sys, dm, new Updater(clock), Path.Combine(Path.GetTempPath(), $"ombra-test-{Guid.NewGuid():N}.json"));
        dm.Start(); clock.Advance(1);
        var win = new SettingsWindow(app) { LaidOutForTest = new() };
        win.OpenForTest();
        using var off = new Offscreen(880, 660);
        int checkedNotes = 0;
        foreach (var (page, _) in SettingsWindow.Sections)
        {
            win.GoTo(page);
            for (int i = 0; i < 30; i++) { off.Draw(ctx => win.DrawForTest(ctx, 880, 660)); win.UxForTest.Step(1 / 60.0); }
            var laid = win.LaidOutForTest;
            for (int i = 0; i < laid.Count; i++)
            {
                if (laid[i].kind != "note" || i == 0 || laid[i - 1].kind != "row") continue;
                var card = laid[i - 1].box; var note = laid[i].box;
                float above = note.Y - card.Bottom;
                True(note.X == card.X + 20 && Math.Abs(note.Right - (card.Right - 20)) < 0.01f, $"{page}: the note lines up with the card's text ({note.X:0}..{note.Right:0}, card {card.X:0}..{card.Right:0})");
                True(note.H > 20, $"{page}: the long note wraps to the lines it needs ({note.H:0} px)");
                var next = laid.Skip(i + 1).FirstOrDefault(e => e.kind is "header" or "row");
                if (next.kind == null) continue;
                float below = next.box.Y - note.Bottom;
                True(below > above, $"{page}: the gap after the note ({below:0} px) is larger than the one from its card ({above:0} px)");
                checkedNotes++;
            }
        }
        True(checkedNotes > 0, "a note under a card, followed by more, was found and measured");
    }
}
