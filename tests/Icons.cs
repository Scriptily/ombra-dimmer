using Ombra.App;
using Ombra.Native;
using Ombra.Render;
using Ombra.Services;
using Vortice.WIC;

namespace Ombra.Tests;

/// <summary>
/// The icon at small sizes: the tray and the title bars get the .ico's own picture for their size (drawn without
/// the glow, which bleeds into the thin crescent there), never the big picture shrunk or a 16 px one stretched.
/// </summary>
public static partial class Scenarios
{
    static string Assets()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Ombra.csproj"))) dir = dir.Parent;
        True(dir != null, "project folder above " + AppContext.BaseDirectory);
        return Path.Combine(dir.FullName, "assets");
    }

    static int PngWidth(byte[] png)
    {
        True(png.Length > 24 && png[0] == 0x89 && png[1] == (byte)'P', "a PNG");
        return (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
    }

    /// <summary>A PNG's pixels, BGRA, straight alpha.</summary>
    static (byte[] px, int w, int h) Pixels(byte[] png)
    {
        Gfx.InitImaging();
        return Gfx.DecodeImage(png, frame =>
        {
            var sz = frame.Size;
            using var conv = Gfx.Wic.CreateFormatConverter();
            conv.Initialize(frame, PixelFormat.Format32bppBGRA, BitmapDitherType.None, null, 0, BitmapPaletteType.Custom);
            var buf = new byte[sz.Width * sz.Height * 4];
            conv.CopyPixels((uint)(sz.Width * 4), buf);
            return (buf, sz.Width, sz.Height);
        });
    }

    [Scenario("the title bar draws the .ico's own picture for its size (16 px at 100%, 28 at 175%), not the 256 px one shrunk, whose glow hid the crescent")]
    public static void TitleBarIconPicksItsSize()
    {
        byte[] ico = File.ReadAllBytes(Path.Combine(Assets(), "ombra.ico"));
        Eq(16, PngWidth(GlassCaption.IcoFrame(ico, 16)), "100%");
        Eq(20, PngWidth(GlassCaption.IcoFrame(ico, 20)), "125%");
        Eq(28, PngWidth(GlassCaption.IcoFrame(ico, 28)), "175%");
        Eq(32, PngWidth(GlassCaption.IcoFrame(ico, 30)), "between sizes: the next one up, scaled down");
        Eq(256, PngWidth(GlassCaption.IcoFrame(ico, 400)), "bigger than any: the biggest");
        byte[] notIco = { 1, 2, 3, 4, 5, 6, 7, 8 };
        True(ReferenceEquals(notIco, GlassCaption.IcoFrame(notIco, 16)), "anything else comes back as it was");
    }

    [Scenario("the tray icon is loaded at the size the screen's scale asks for (16 at 100%, 28 at 175%, 32 at 200%), in every state, not 16 stretched by Windows")]
    public static unsafe void TrayIconAtTheScreensSize()
    {
        foreach (var (dpi, want) in new[] { (96u, 16), (120u, 20), (168u, 28), (192u, 32), (240u, 40) })
        {
            int size = Tray.TraySize(dpi);
            Eq(want, size, $"tray size at {dpi} dpi");
            foreach (var state in new[] { "awake", "dim", "paused" })
            {
                nint h = Tray.Load(state, size, Assets());
                True(h != 0, $"{state} icon loaded at {dpi} dpi");
                True(Win32.GetIconInfo(h, out var info), "icon info");
                BITMAP bm;
                Win32.GetObjectW(info.hbmColor, sizeof(BITMAP), &bm);
                Win32.DeleteObject(info.hbmColor); Win32.DeleteObject(info.hbmMask);
                Win32.DestroyIcon(h);
                Eq(want, bm.bmWidth, $"{state} icon's own width at {dpi} dpi");
            }
        }
    }

    [Scenario("the shipped icon drops the glow at 32 px and under (the crescent stays clear in the tray and title bars), and keeps it from 36 up")]
    public static void SmallIconsHaveNoGlow()
    {
        byte[] ico = File.ReadAllBytes(Path.Combine(Assets(), "ombra.ico"));
        // the middle of the tile is the crescent's hollow: the glow's amber is there in the big picture, only the
        // dark tile in the small ones
        static (int r, int g, int b) Middle(byte[] png)
        {
            var (c, w, h) = Pixels(png);
            int i = ((h / 2) * w + w / 2) * 4;
            return (c[i + 2], c[i + 1], c[i]);
        }
        foreach (int s in new[] { 16, 20, 24, 28, 32 })
        {
            var (r, g, b) = Middle(GlassCaption.IcoFrame(ico, s));
            True(r + g + b < 120, $"{s} px: dark tile in the hollow, no glow (got {r},{g},{b})");
        }
        foreach (int s in new[] { 36, 48, 256 })
        {
            var (r, g, b) = Middle(GlassCaption.IcoFrame(ico, s));
            True(r > 90 && r > b + 40, $"{s} px: the warm glow is there (got {r},{g},{b})");
        }
    }

    [Scenario("the tray says the state at a glance: dimmed is the same icon darker, paused is grey")]
    public static void TrayStatesReadApart()
    {
        // the crescent's pixels at 16 px (the brightest ones: the tile is dark), as average light and color
        static (double light, double color) Mark(string state)
        {
            byte[] ico = File.ReadAllBytes(Path.Combine(Assets(), $"tray-{state}.ico"));
            var (c, w, h) = Pixels(GlassCaption.IcoFrame(ico, 16));
            var lit = Enumerable.Range(0, w * h).Select(p => (r: c[p * 4 + 2], g: c[p * 4 + 1], b: c[p * 4], a: c[p * 4 + 3]))
                .Where(p => p.a > 200).OrderByDescending(p => p.r + p.g + p.b).Take(w * h / 10).ToArray();
            return (lit.Average(p => (p.r + p.g + p.b) / 3.0), lit.Average(p => Math.Max(p.r, Math.Max(p.g, p.b)) - Math.Min(p.r, Math.Min(p.g, p.b))));
        }
        var awake = Mark("awake"); var dim = Mark("dim"); var paused = Mark("paused");
        True(dim.light < awake.light * 0.8, $"dimmed is darker ({dim.light:0} against {awake.light:0})");
        True(dim.color > 25, $"and keeps its color ({dim.color:0})");
        True(awake.color > 80, $"awake is in color ({awake.color:0})");
        True(paused.color < 20, $"paused is grey ({paused.color:0})");
    }

    [Scenario("a notification goes out with the app icon's glowing picture: Windows keeps the first one an app sends, and draws a dark one inverted")]
    public static void NotificationFaceIsTheGlowingIcon()
    {
        byte[] ico = File.ReadAllBytes(Path.Combine(Assets(), "ombra.ico"));
        var png = GlassCaption.IcoFrame(ico, Tray.NotifyFaceSize);
        Eq(Tray.NotifyFaceSize, PngWidth(png), "the file has a picture of exactly that size (Windows would scale another)");
        var (c, w, h) = Pixels(png);
        int i = ((h / 2) * w + w / 2) * 4;
        int r = c[i + 2], g = c[i + 1], b = c[i];
        True(r > 90 && r > b + 40, $"its middle is the warm glow, not the dark tile Windows turned white (got {r},{g},{b})");
    }

    [Scenario("after an update Ombra says so once, however it was installed (its updater, Settings, a setup run by hand); never on a first install, a repair or an older version")]
    public static void AnnouncesAnUpdateOnce()
    {
        string f = Path.Combine(Path.GetTempPath(), $"ombra-test-{Guid.NewGuid():N}.txt");
        try
        {
            var v11 = new Version(1, 1, 0, 0); var v12 = new Version(1, 2, 0, 0); var v123 = new Version(1, 2, 3, 0);
            Eq(null, Updater.JustUpdated(f, v11, false), "a first install: nothing to announce");
            Eq("1.1", Shared.Vault.ReadText(f), "and it notes the version that ran");
            Eq(null, Updater.JustUpdated(f, v11, false), "the same version again (a restart, a repair)");
            Eq("1.2", Updater.JustUpdated(f, v12, false), "a newer one, with no word from the setup (installed by hand)");
            Eq(null, Updater.JustUpdated(f, v12, true), "once: the next start is quiet, even if the setup's word is still there");
            Eq("1.2.3", Updater.JustUpdated(f, v123, true), "fixes after it");
            Eq(null, Updater.JustUpdated(f, v12, true), "an older setup run over it isn't an update");
            File.Delete(f);
            Eq("1.2", Updater.JustUpdated(f, v12, true), "no record (the version before kept none), but the setup says it updated");
            File.WriteAllText(f, "1.2.0");
            Eq(null, Updater.JustUpdated(f, v12, false), "1.2.0 written by hand is 1.2");
            File.WriteAllText(f, "junk");
            Eq(null, Updater.JustUpdated(f, v12, false), "a record that can't be read, and no word from the setup: quiet");
        }
        finally { File.Delete(f); }
    }

    [Scenario("the update notification carries its title and text and lands as a plain Windows notification from the tray icon, headed by its icon")]
    public static unsafe void UpdateNotificationData()
    {
        var d = Tray.Balloon(new NOTIFYICONDATAW { uFlags = Win32.NIF_MESSAGE, hBalloonIcon = 42 }, "Ombra updated to 1.2", "Select to see what's new.");
        True((d.uFlags & Win32.NIF_INFO) != 0, "a notification, not just an icon change");
        True((d.uFlags & Win32.NIF_MESSAGE) != 0, "the icon's own flags are kept");
        Eq("Ombra updated to 1.2", new string(d.szInfoTitle), "title");
        Eq("Select to see what's new.", new string(d.szInfo), "text");
        Eq(Win32.NIIF_RESPECT_QUIET_TIME, d.dwInfoFlags, "plain, and quiet hours respected");
        Eq((nint)0, d.hBalloonIcon, "no icon of its own: Windows would draw it after Ombra had freed it");
        var lng = Tray.Balloon(default, new string('t', 100), new string('x', 400));
        Eq(63, new string(lng.szInfoTitle).Length, "a long title is cut to fit");
        Eq(255, new string(lng.szInfo).Length, "and a long text");
    }
}
