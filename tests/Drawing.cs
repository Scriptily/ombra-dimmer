using Ombra.App;
using Ombra.Engine;
using Ombra.Native;
using Ombra.Render;
using Ombra.Services;
using Box = Ombra.Render.Box;
using Color4 = Vortice.Mathematics.Color4;

namespace Ombra.Tests;

/// <summary>How frames are drawn and paced: the software path, the timing log.</summary>
public static partial class Scenarios
{
    static void SamePicture(Offscreen off, string name, Action<Canvas> draw, Action<Canvas> recorded)
    {
        var c = new Canvas();
        void Draw() => off.Draw(ctx => { c.Begin(ctx); draw(c); });
        byte[] layered, parts;
        Canvas.LayersAsBefore = true;
        try { Draw(); layered = off.Pixels(); } finally { Canvas.LayersAsBefore = false; }
        c.FadesRecordedForTest = c.GroupsRecordedForTest = 0;
        Draw(); parts = off.Pixels();
        recorded(c);
        True(layered.Where((b, i) => i % 4 != 3).Distinct().Count() > 20, name + ": something was drawn");
        int worst = 0, over = 0;
        for (int i = 0; i < layered.Length; i++) { int d = Math.Abs(layered[i] - parts[i]); worst = Math.Max(worst, d); if (d > 2) over++; }
        True(worst <= 3, $"{name}: every pixel as before (worst {worst} of 255, {over} values off by more than 2)");
        c.Release();
    }

    static void PictureRows(Canvas c)
    {
        c.Fill(new Box(-10, -10, 400, 400), new Color4(0.2f, 0.25f, 0.3f, 0.9f));
        for (int i = 0; i < 9; i++)
        {
            c.Fill(new Box(16, 4 + i * 24.37f, 250, 20), new Color4(1, 1, 1, 0.5f + 0.05f * i), 6);
            c.Text("Row " + i, new Box(24, 6 + i * 24.37f, 200, 18), 12, new Color4(0, 0, 0, 1));
        }
    }

    [Scenario("without a GPU, a fading view is recorded and played back by parts, and looks exactly as it did through one layer over all of it: both edges, one, across, nested, at 150%, off the pixel grid")]
    public static void FadeRecordedLikeLayered()
    {
        using var off = new Offscreen(300, 220, 1.5f);
        True(Gfx.Software, "the tests draw in software");
        var white = new Color4(1, 1, 1, 1);
        foreach (var (name, draw) in new (string, Action<Canvas>)[]
        {
            ("both edges", c => { c.FadeClip(new Box(10.3f, 12.7f, 270.4f, 190.2f), 1f, 0.6f, 24); PictureRows(c); c.Unfade(); }),
            ("top only", c => { c.FadeClip(new Box(10, 12.5f, 270, 190), 1f, 0f, 24); PictureRows(c); c.Unfade(); }),
            ("bottom only", c => { c.FadeScroll(new Box(0, 0, 300, 220), 0, 400, 28); PictureRows(c); c.Unfade(); }),
            ("across", c => { c.FadeClipX(new Box(20.6f, 30, 240.2f, 60), 0.8f, 1f, 16); c.Text("A title long enough to run past both edges of its row", new Box(0, 40, 400, 30), 15, white); c.Unfade(); }),
            ("nested", c => { c.FadeClip(new Box(10, 10, 280, 200), 1f, 1f, 24); PictureRows(c); c.FadeClipX(new Box(30, 60, 200, 40), 1f, 1f, 16); c.Text("Nested sliding title that runs on", new Box(10, 66, 320, 30), 14, white); c.Unfade(); c.Unfade(); }),
            ("below a title bar", c => { c.Transform = System.Numerics.Matrix3x2.CreateTranslation(0, 33.4f); c.FadeClip(new Box(10, 0, 280, 180), 1f, 1f, 24); PictureRows(c); c.Unfade(); }),
        })
            SamePicture(off, name, draw, c => True(c.FadesRecordedForTest >= 1, name + ": recorded"));
    }

    [Scenario("without a GPU, a greyed-out row is recorded and played back through a layer its own size, and looks exactly as it did; at full opacity there's no layer at all, GPU or not")]
    public static void OpacityGroupLikeLayered()
    {
        using var off = new Offscreen(300, 220, 1.5f);
        void Row(Canvas c, float y) { c.Fill(new Box(20.3f, y, 240.5f, 40), new Color4(0.9f, 0.5f, 0.2f, 1), 10); c.Text("Greyed out", new Box(34, y + 8, 200, 24), 14, new Color4(1, 1, 1, 1)); }
        foreach (var (name, draw) in new (string, Action<Canvas>)[]
        {
            ("one row", c => { PictureRows(c); c.Push(null, 0.38f); Row(c, 30.6f); c.Pop(); Row(c, 90); }),
            ("nested", c => { c.Push(null, 0.7f); Row(c, 20); c.Push(null, 0.5f); Row(c, 70.4f); c.Pop(); Row(c, 120); c.Pop(); }),
            ("in a fade", c => { c.FadeClip(new Box(10, 10, 280, 200), 1f, 1f, 24); PictureRows(c); c.Push(null, 0.38f); Row(c, 4.2f); c.Pop(); c.Unfade(); }),
            ("moved, with a shadow", c => { c.Transform = System.Numerics.Matrix3x2.CreateTranslation(7.3f, 11.2f); c.Push(null, 0.6f); c.DropShadow(12, new Color4(0, 0, 0, 0.6f), 6, () => c.Fill(new Box(40, 40, 160, 60), new Color4(0, 0, 0, 1), 12)); Row(c, 50); c.Pop(); }),
        })
            SamePicture(off, name, draw, c => True(c.GroupsRecordedForTest >= 1, name + ": recorded"));

        foreach (bool before in new[] { false, true })   // true is the way it goes on a GPU
        {
            Canvas.LayersAsBefore = before;
            try
            {
                var c = new Canvas();
                off.Draw(ctx => { c.Begin(ctx); c.Push(null, 1); Row(c, 30); c.Pop(); });
                Eq(0, c.LayersForTest + c.GroupsRecordedForTest, "full opacity: nothing to push");
                off.Draw(ctx => { c.Begin(ctx); c.Push(null, 0.5f); Row(c, 30); c.Pop(); });
                Eq(before ? (1, 0) : (0, 1), (c.LayersForTest, c.GroupsRecordedForTest), "half: a layer on a GPU, a recording without one");
                c.Release();
            }
            finally { Canvas.LayersAsBefore = false; }
        }
    }

    [Scenario("a page that fails halfway through a fade and a greyed-out row costs that frame only: the next ones draw as ever, still recorded")]
    public static void FailedFrameLeavesNothingOpen()
    {
        using var off = new Offscreen(300, 220, 1.5f);
        var c = new Canvas();
        void Good(Vortice.Direct2D1.ID2D1DeviceContext ctx) { c.Begin(ctx); c.FadeClip(new Box(10, 10, 280, 200), 1f, 1f, 24); PictureRows(c); c.Push(null, 0.4f); c.Fill(new Box(30, 30, 100, 60), new Color4(1, 0, 0, 1), 8); c.Pop(); c.Unfade(); }
        off.Draw(Good);
        var want = off.Pixels();
        for (int i = 0; i < 6; i++)
            off.Draw(ctx =>
            {
                c.Begin(ctx);
                try { c.FadeClip(new Box(10, 10, 280, 200), 1f, 1f, 24); c.Push(null, 0.4f); throw new InvalidOperationException("a page broke"); }
                catch (InvalidOperationException) { ctx.PopAxisAlignedClip(); }   // the window's own clip, so this frame can end
            });
        c.FadesRecordedForTest = c.GroupsRecordedForTest = 0;
        off.Draw(Good);
        Eq((1, 1), (c.FadesRecordedForTest, c.GroupsRecordedForTest), "recorded as before");
        True(want.AsSpan().SequenceEqual(off.Pixels()), "the same picture");
        c.Release();
    }

    [Scenario("every Settings page looks exactly the same drawn by parts as through layers, scrolled and with rows greyed out")]
    public static void SettingsPagesSameEitherWay()
    {
        using var off = new Offscreen(880, 560, 1.5f);
        var sys = new FakeSystem(); Ui.Reset(); var clock = new FakeClock(); Ui.Clock = clock;
        sys.Add("laptop", "Built-in display", new FakeBrightness(80), true); sys.Add("tv", "TV", null);
        App.App app = null;
        var dm = new Dimmer(sys, () => app.Cfg, (b, d) => new InlineQueue(b), a => a());
        app = new App.App(new Config { UseBatteryProfile = false, Plugged = new Profile { Deep = false } }, sys, dm, new Updater(clock), Path.Combine(Path.GetTempPath(), $"ombra-test-{Guid.NewGuid():N}.json"));
        dm.Start(); clock.Advance(0.5);
        var win = new SettingsWindow(app); win.OpenForTest();
        foreach (var (name, _) in SettingsWindow.Sections)
        {
            win.GoTo(name);
            void Draw() => off.Draw(ctx => win.DrawForTest(ctx, 880, 560));
            void Settle() { for (int i = 0; i < 120; i++) { clock.Now += 1 / 60.0; win.UxForTest.Step(1 / 60.0); if (i % 30 == 0) Draw(); } Draw(); }
            Settle(); win.ScrollForTest(90); Settle();
            byte[] a, b;
            Canvas.LayersAsBefore = true;
            try { Draw(); a = off.Pixels(); } finally { Canvas.LayersAsBefore = false; }
            Draw(); b = off.Pixels();
            int worst = 0; for (int i = 0; i < a.Length; i++) worst = Math.Max(worst, Math.Abs(a[i] - b[i]));
            True(worst <= 3, $"{name}: worst pixel {worst} of 255");
        }
        dm.Stop();
    }

    [Scenario("a window in motion gets its next frame at its own screen's refresh (a 120 Hz laptop beside a 144 Hz TV got them unevenly); where that can't be had, at its swap chain's signal; at rest, the wait is for messages only")]
    public static void FramesComeWithTheScreen()
    {
        if (Gfx.D2DDevice == null) Gfx.Init(true);
        nint h = Win32.CreateWindowExW(Win32.WS_EX_NOREDIRECTIONBITMAP, "Static", "", Win32.WS_POPUP, 0, 0, 200, 100, 0, 0, 0, 0);   // never shown
        try
        {
            using var s = new Surface(h, 200, 100);
            s.Begin(); s.End();
            int waits = 0; bool onThisGpu = true;
            s.RefreshForTest = () => { waits++; return onThisGpu; };
            True(!Surface.WaitForFrame(null, 0), "at rest: no frame due");
            Eq(0, waits, "at rest: no refresh waited for");
            for (int i = 0; i < 5; i++) True(Surface.WaitForFrame(s, 0), "moving: a frame each refresh, the swap chain's signal not needed");
            Eq(5, waits, "one refresh each");
            onThisGpu = false;
            // the swap chain says once that it's ready for a frame (the frame above is taken by then), and then not until another is drawn
            for (int i = 0; i < 5 && Win32.WaitForSingleObject(s.FrameWaitHandle, 100) == 0; i++) { }
            True(!Surface.WaitForFrame(s, 5), "not its screen's GPU, and the swap chain isn't ready: no frame yet");
            s.RefreshForTest = null;
            True(!s.WaitForScreenRefresh(), "software drawing has no screen to wait for");
        }
        finally { Win32.DestroyWindow(h); }
    }

    [Scenario("the log says how a scroll went once it ends (frames, missed refreshes, where the time went), also when Home's one frame a second follows it; a few frames or a lone one say nothing")]
    public static void FrameLogSaysHowItWent()
    {
        var log = new FrameLog("settings"); int asked = 0;
        double Hz() { asked++; return 120; }
        double t = 100;
        for (int i = 0; i < 41; i++) { Eq(null, log.Frame(t, 1, 0.5, 2, Hz), "not while it moves"); t += i % 10 == 9 ? 2 / 120.0 : 1 / 120.0; }
        Eq(1, asked, "the refresh rate is asked once a burst");
        string line = log.Frame(t + 1, 1, 1, 1, Hz);
        True(line != null && line.Contains("settings drew 40 frames") && line.Contains("4 missed a refresh at 120 Hz") && line.Contains("building 1.0, EndDraw 0.5, Present 2.0"), "the next frame a second later: " + line);
        Eq(null, log.Frame(t + 2, 1, 1, 1, Hz), "a frame a second is no motion");
        for (int i = 0; i < 10; i++) log.Frame(t + 2 + i * 0.008, 1, 1, 1, Hz);
        Eq(null, log.Idle(t + 5), "ten frames say nothing");
        for (int i = 0; i < 30; i++) log.Frame(t + 6 + i * 0.008, 1, 1, 1, Hz);
        True(log.Idle(t + 6.3) == null, "still going a moment ago");
        True(log.Idle(t + 7)?.Contains("drew 29 frames") == true, "said when nothing moves any more, without the ten before");
    }
}
