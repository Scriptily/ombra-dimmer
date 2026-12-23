using System.Numerics;
using System.Runtime.InteropServices;
using Ombra.Engine;
using Ombra.Native;
using Ombra.Render;
using Vortice.Mathematics;
using Box = Ombra.Render.Box;
using FontWeight = Vortice.DirectWrite.FontWeight;

namespace Ombra.App;

/// <summary>
/// Ombra's window: a normal Windows 11 window (acrylic backdrop, dark title bar) drawn by Isola's renderer.
/// Every change applies at once and is saved a moment later; there's no Apply button to forget. Closing it
/// destroys it and lets go of the GPU, so Ombra in the tray stays a few megabytes.
/// </summary>
public sealed unsafe partial class SettingsWindow
{
    readonly App app;
    nint hwnd;
    Surface surface;
    readonly Canvas canvas = new();
    readonly Ux ux = new();
    float scale = 1;
    int section;
    bool dirty = true;
    double lastFrame, lastStep;
    bool loaderShown, vsyncTaken;
    readonly FrameLog frames = new("settings");
    /// <summary>When the window was asked for, until its first frame shows (how long opening takes, for the log).</summary>
    long openAsked;
    Config work;
    float scrollY, scrollTarget, contentH;
    static readonly Dictionary<nint, SettingsWindow> byHwnd = new();
    static bool classRegistered;
    public bool Alive => hwnd != 0 && Win32.IsWindow(hwnd);

    internal static readonly (string name, char glyph)[] Sections =
        { ("Home", Glyph.Home), ("Dimming", Glyph.Brightness), ("Displays", Glyph.Display), ("General", Glyph.Settings) };

    static readonly Color4 Accent = Col.Hex(0x0a84ff);
    // one OKLCH lightness (76%), hue by meaning
    static readonly Color4 Green = Col.Hex(0x68ca80), Blue = Col.Hex(0x73b6fa), Violet = Col.Hex(0xb7a0fb), Amber = Col.Hex(0xe1a447), Red = Col.Hex(0xff8880);

    public SettingsWindow(App a)
    {
        app = a;
        ux.RequestFrame = () => dirty = true;
        ux.Now = () => Ui.Clock.Now;
        if (Environment.GetEnvironmentVariable("OMBRA_ZONES") is { Length: > 0 } zones)
        {
            ux.DumpFile = zones;
            ux.Origin = () => { var p = new POINT(0, 0); Win32.ClientToScreen(hwnd, ref p); return (p.X, p.Y + (int)(GlassCaption.H * scale), scale); };
        }
    }

    [LibraryImport("dwmapi.dll")] private static partial int DwmExtendFrameIntoClientArea(nint h, int* margins);
    [LibraryImport("user32.dll")] private static partial int GetSystemMetricsForDpi(int index, uint dpi);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetLayeredWindowAttributes(nint h, uint key, byte alpha, uint flags);

    double opened;

    public void Show(string page = null)
    {
        work = app.Cfg.Clone();
        opened = Ui.Clock.Now;
        if (!Alive) { openAsked = System.Diagnostics.Stopwatch.GetTimestamp(); Create(); }
        if (page != null) GoTo(page);
        if (Win32.IsIconic(hwnd)) Win32.ShowWindow(hwnd, Win32.SW_RESTORE);
        Win32.ShowWindow(hwnd, Win32.SW_SHOWNORMAL);
        Win32.SetForegroundWindow(hwnd);
        dirty = true;
    }

    void Create()
    {
        Gfx.Init();
        nint inst = Win32.GetModuleHandleW(null);
        // the display with the pointer: where it was opened from (the tray, the Start menu)
        Win32.GetCursorPos(out var cp);
        nint mon = Win32.MonitorFromPoint(cp, Win32.MONITOR_DEFAULTTONEAREST);
        var area = Win32.MonitorRect(mon, true);
        Win32.GetDpiForMonitor(mon, 0, out uint dpi, out _);
        if (dpi == 0) dpi = 96;
        // the class (and its icons) once per run: loading the icons on every open leaked them
        if (!classRegistered)
        {
            string ico = Path.Combine(AppContext.BaseDirectory, "assets", "ombra.ico");
            fixed (char* name = "Ombra.Settings")
            {
                var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &Proc, hInstance = inst, lpszClassName = name, hCursor = Win32.LoadCursorW(0, Win32.IDC_ARROW) };
                wc.hIcon = Win32.LoadImageW(0, ico, 1, GetSystemMetricsForDpi(11, dpi), GetSystemMetricsForDpi(12, dpi), 0x10);
                wc.hIconSm = Win32.LoadImageW(0, ico, 1, GetSystemMetricsForDpi(49, dpi), GetSystemMetricsForDpi(50, dpi), 0x10);
                classRegistered = Win32.RegisterClassExW(&wc) != 0;
            }
        }
        scale = dpi / 96f;
        int w = (int)(880 * scale), h = (int)(660 * scale);
        w = Math.Min(w, area.Width - 40); h = Math.Min(h, area.Height - 40);
        hwnd = Win32.CreateWindowExW(Win32.WS_EX_NOREDIRECTIONBITMAP | Win32.WS_EX_APPWINDOW, "Ombra.Settings", "Ombra",
            Win32.WS_OVERLAPPEDWINDOW, area.Left + (area.Width - w) / 2, area.Top + (area.Height - h) / 2, w, h, 0, 0, inst, 0);
        byHwnd[hwnd] = this;
        // Windows' acrylic: the windows behind show through, blurred, a playing video and a scrolling page included.
        int dark = 1, backdrop = 3 /*DWMSBT_TRANSIENTWINDOW: acrylic*/, round = 2;
        // 254 of 255 opaque, which no one can see. Browsers stop drawing a window another window covers
        // completely, and a fully opaque Ombra, maximized over a video, left its glass blurring a window that
        // had gone blank: flat grey where a normal-sized window showed the video. Browsers don't count a window
        // that isn't fully opaque as covering them, so the video keeps playing behind the glass.
        Win32.SetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE, Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE) | (nint)Win32.WS_EX_LAYERED);
        SetLayeredWindowAttributes(hwnd, 0, 254, 2 /*LWA_ALPHA*/);
        Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_USE_IMMERSIVE_DARK_MODE, &dark, 4);
        Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_SYSTEMBACKDROP_TYPE, &backdrop, 4);
        Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, &round, 4);
        int* margins = stackalloc int[4] { -1, -1, -1, -1 };
        DwmExtendFrameIntoClientArea(hwnd, margins);
        // its title bar in its own glass: Windows' own is a light, untinted acrylic that glowed over anything bright
        caption = new GlassCaption(hwnd, () => scale, () => dirty = true, "Ombra", canMaximize: true);
        caption.Apply();
        Win32.GetClientRect(hwnd, out var rc);
        surface = new Surface(hwnd, rc.Width, rc.Height) { Dpi = 96 * scale };
        Log.I("settings", "window opened");
    }

    public void Close()
    {
        if (Alive) Win32.DestroyWindow(hwnd);
    }

    void Destroyed()
    {
        byHwnd.Remove(hwnd);
        hwnd = 0;
        Pulse.End(this);
        Ui.Cancel(ref previewEnd);   // it would end the preview of a window opened since
        surface?.Dispose(); surface = null;
        FinishDrag();
        if (app.Dimmer?.Previewing == true) app.Dimmer.EndPreview();
        // the GPU objects are only for this window: let them go so Ombra in the tray stays small
        canvas.Release();
        Paint.ReleaseImages();
        Gfx.Shutdown();
        // what the window left behind is garbage now: collect it, give the memory back, and let Windows
        // trim the pages the window touched, so Ombra in the tray is as small as before it opened
        Ui.After(1.0, () =>
        {
            GC.Collect(2, GCCollectionMode.Aggressive, true, true);
            Win32.SetProcessWorkingSetSizeEx(Win32.GetCurrentProcess(), -1, -1, 0);
        });
        Log.I("settings", "window closed");
    }

    public void Invalidate() => dirty = true;

    public void GoTo(string name)
    {
        int i = Array.FindIndex(Sections, s => string.Equals(s.name, name, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return;
        if (i != section) { ux.ClearZones(); ux.Forget("set:scroll"); ux.Forget("enter:"); }
        section = i; scrollTarget = 0; helpOpen = null; choiceOpen = null; dirty = true;
        if (float.TryParse(Environment.GetEnvironmentVariable("OMBRA_SETTINGS_SCROLL"), out float sy)) scrollTarget = sy;   // screenshots
    }

    // ---- the frame loop ------------------------------------------------------------------

    bool Visible => Alive && Win32.IsWindowVisible(hwnd) && !Win32.IsIconic(hwnd);

    /// <summary>When the main loop must wake for this window: soon while something moves, each second on Home (the countdown).</summary>
    public double NextWake()
    {
        if (!Visible) return double.PositiveInfinity;
        if (dirty || ux.Step(0) || marqueeGliding) return 0.002;
        double now = Ui.Clock.Now;
        if (loaderShown || marqueeShown) return Math.Max(0, lastFrame + 1 / 30.0 - now);
        double tip = ux.TipDue - now;
        double tick = section == 0 ? 1 - (now % 1) : double.PositiveInfinity;
        return Math.Max(0, Math.Min(tip, tick));
    }

    /// <summary>Its surface while something on it moves: the main loop waits for its next frame (null when at rest).</summary>
    public Surface Moving => Visible && (dirty || ux.Step(0) || marqueeGliding) ? surface : null;
    bool marqueeShown, marqueeGliding;
    public void VsyncTaken() => vsyncTaken = true;

    public void Tick()
    {
        if (!Visible) return;
        double now = Ui.Clock.Now;
        bool loader = (loaderShown || marqueeShown) && now - lastFrame >= 1 / 30.0 || marqueeGliding;
        bool tipDue = now >= ux.TipDue;
        bool second = section == 0 && Math.Floor(now) != Math.Floor(lastFrame);
        if (!dirty && !ux.Step(0) && !loader && !tipDue && !second)
        {
            lastStep = now;
            if (frames.Idle(now) is { } burst) Log.D("perf", burst);
            return;
        }
        if (surface.FrameWaitHandle != 0 && !vsyncTaken && !surface.PresentWaits && Win32.WaitForSingleObject(surface.FrameWaitHandle, 0) != 0) return;
        vsyncTaken = false;
        ux.Step(Math.Clamp(now - lastStep, 0, 0.05));
        lastStep = now; lastFrame = now;
        dirty = false;
        var ctx = surface.Begin();
        canvas.Begin(ctx);
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try { Render(); } catch (Exception ex) { Log.E("settings", "render failed", ex); }
        double built = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        loaderShown = canvas.LoaderDrawn;
        marqueeShown = canvas.MarqueeMoved; marqueeGliding = canvas.MarqueeGliding;
        surface.End();
        if (frames.Frame(now, built, surface.LastEndDrawMs, surface.LastPresentMs, () => Win32.ScreenHz(hwnd)) is { } line) Log.D("perf", line);
        if (openAsked != 0)
        {
            Log.D("perf", $"settings showed its first frame {System.Diagnostics.Stopwatch.GetElapsedTime(openAsked).TotalMilliseconds:0} ms after it was asked for");
            openAsked = 0;
        }
    }

    [UnmanagedCallersOnly]
    static nint Proc(nint h, uint m, nint w, nint l)
    {
        try { if (byHwnd.TryGetValue(h, out var s)) { var r = s.Handle(m, w, l); if (r.HasValue) return r.Value; } }
        catch (Exception ex) { Log.E("settings", $"message 0x{m:X}", ex); }
        return Win32.DefWindowProcW(h, m, w, l);
    }

    /// <summary>The title bar, drawn in the window's own glass (GlassCaption).</summary>
    GlassCaption caption;

    internal nint? Handle(uint m, nint w, nint l)
    {
        float X() => Win32.LoWord(l) / scale;
        float Y() => Win32.HiWord(l) / scale - GlassCaption.H;   // the page sits below the title bar
        if (caption?.Handle(m, w, l) is nint byCaption) return byCaption;   // the title bar's own messages
        switch (m)
        {
            case Win32.WM_SIZE: if (surface != null) { surface.Resize(Win32.LoWord(l), Win32.HiWord(l)); dirty = true; } return 0;
            case Win32.WM_DPICHANGED:
            {
                scale = Win32.HiWord(w) / 96f; surface.Dpi = 96 * scale;
                var r = *(RECT*)l; Win32.SetWindowPos(hwnd, 0, r.Left, r.Top, r.Width, r.Height, Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
                dirty = true; return 0;
            }
            case Win32.WM_ERASEBKGND: return 1;
            case Win32.WM_MOUSEMOVE:
            {
                var tme = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = Win32.TME_LEAVE, hwndTrack = hwnd };
                Win32.TrackMouseEvent(ref tme);
                ux.Move(X(), Y()); dirty = true;
                Win32.SetCursor(Win32.LoadCursorW(0, ux.CursorAt(X(), Y()) == CursorKind.Hand ? Win32.IDC_HAND : Win32.IDC_ARROW));
                return 0;
            }
            case Win32.WM_MOUSELEAVE: ux.Leave(); dirty = true; return 0;
            case Win32.WM_LBUTTONDOWN: Win32.SetCapture(hwnd); ux.Down(X(), Y()); dirty = true; return 0;
            case Win32.WM_LBUTTONUP: ux.Up(X(), Y()); Win32.ReleaseCapture(); dirty = true; return 0;   // up first: letting go of the mouse says it was taken
            // something else took the mouse mid-press (Alt+Tab, an administrator prompt), and its release never comes:
            // a slider went on following the pointer with no button held
            case Win32.WM_CAPTURECHANGED: ux.CancelPress(); dirty = true; return 0;
            // moving or resizing the window, and its system menu, run in loops of Windows' own
            case 0x231 /*WM_ENTERSIZEMOVE*/: case 0x211 /*WM_ENTERMENULOOP*/: Pulse.Begin(this, app.Pump); return null;
            case 0x232 /*WM_EXITSIZEMOVE*/: case 0x212 /*WM_EXITMENULOOP*/: Pulse.End(this); return null;
            case Win32.WM_MOUSEWHEEL:
            {
                helpOpen = null; choiceOpen = null;
                POINT p = new(Win32.LoWord(l), Win32.HiWord(l)); Win32.ScreenToClient(hwnd, ref p);
                if (!ux.WheelAt(p.X / scale, p.Y / scale - GlassCaption.H, Win32.HiWord(w), false))
                    scrollTarget = Math.Clamp(scrollTarget - Win32.HiWord(w) / 120f * 110, 0, MaxScroll());
                dirty = true; return 0;
            }
            case Win32.WM_KEYDOWN:
                if (w != 0x1B) return null;
                Escape(true); dirty = true; return 0;
            case Win32.WM_KEYUP:
                if (w != 0x1B) return null;
                if (Escape(false) == "window") Close();
                return 0;
            case Win32.WM_GETMINMAXINFO:
                ((POINT*)l)[3] = new POINT((int)(760 * scale), (int)(540 * scale));
                return 0;
            case Win32.WM_DESTROY: Destroyed(); return 0;
        }
        return null;
    }

    float MaxScroll() { Win32.GetClientRect(hwnd, out var rc); return Math.Max(0, contentH - (rc.Height / scale - GlassCaption.H)); }

    bool escToClose;

    /// <summary>
    /// Esc pressed (<paramref name="down"/>) or let go: what it closes. A popover or a list closes on the press; the
    /// window only when the key is let go, after a press it saw. Closed on the press, the release went to the
    /// window behind (a game, a full-screen video), which could act on it.
    /// </summary>
    internal string Escape(bool down)
    {
        if (!down)
        {
            bool close = escToClose; escToClose = false;
            return close ? "window" : null;
        }
        escToClose = false;
        if (helpOpen != null) { helpOpen = null; return "help"; }
        if (choiceOpen != null) { choiceOpen = null; return "choice"; }
        escToClose = true;
        return "wait";
    }

    public void KeepBrightness(int level) { work?.Keep(level); dirty = true; }

    void Changed()
    {
        work.Normalize();
        app.Apply(work.Clone());
        dirty = true;
    }

    // ======================================================================
    // drawing
    // ======================================================================

    const float Side = 220;

    void Render()
    {
        Win32.GetClientRect(hwnd, out var rc);
        Draw(rc.Width / scale, rc.Height / scale);
    }

    // ---- for the tests: the window's pages drawn offscreen, with no window -------------------

    internal void OpenForTest() { work = app.Cfg.Clone(); opened = Ui.Clock.Now; }
    internal void DrawForTest(Vortice.Direct2D1.ID2D1DeviceContext ctx, float w, float h) { canvas.Begin(ctx); Draw(w, h); }
    internal Ux UxForTest => ux;
    internal void ScrollForTest(float y) => scrollTarget = Math.Clamp(y, 0, Math.Max(0, contentH - 400));
    internal Config WorkForTest => work;
    /// <summary>When set, each frame's headers, cards and notes as laid out (the tests measure the gaps between them).</summary>
    internal List<(string kind, Box box)> LaidOutForTest;

    /// <summary>The window, <paramref name="winW"/> by <paramref name="winH"/> (in its own units), title bar included.</summary>
    void Draw(float winW, float winH)
    {
        if (ux.Dragging == null) FinishDrag();
        var c = canvas;
        ux.BeginFrame(c);
        LaidOutForTest?.Clear();
        float W = winW, H = winH - GlassCaption.H;
        // Windows' acrylic is the blurred desktop behind the window; a tint keeps text readable over it,
        // stronger when maximized (a whole screen of wallpaper showing through reads as a wash of color)
        // One tint whatever the window's size (it used to be much heavier maximized)
        // the tint runs the window's whole height, the title bar's included: one glass from top to bottom
        c.Fill(new Box(0, 0, Side, H + GlassCaption.H), Col.Hex(0x202026, 0.62f));
        c.Fill(new Box(Side, 0, W - Side, H + GlassCaption.H), Col.Hex(0x18181c, 0.74f));
        c.Fill(new Box(Side, 0, 1, H + GlassCaption.H), Col.White.A(0.06f));   // the sidebar's edge, a translucent line
        caption?.Draw(c, ux, W);
        // the page below the title bar (pointer positions are moved up to match, in Handle)
        var page = Matrix3x2.CreateTranslation(0, GlassCaption.H);
        c.Transform = page;

        // sidebar
        c.Text("Ombra", new Box(24, 22, 190, 30), 18, Col.White, FontWeight.SemiBold);
        c.Text("Settings", new Box(24, 46, 190, 20), 12, Col.White.A(0.5f), FontWeight.Medium);
        float sy = 86;
        float selY = ux.Anim("set:sel", sy + section * 40, SpringSpec.Snappy);
        c.Fill(new Box(14, selY, 192, 34), Col.White.A(0.1f), 8);
        c.Fill(new Box(14, selY + 9, 3, 16), Accent, 1.5f);
        for (int i = 0; i < Sections.Length; i++)
        {
            int idx = i;
            var b = new Box(14, sy, 192, 34);
            ux.Add("sec:" + i, b, () => GoTo(Sections[idx].name), 8);
            float h = ux.HoverT("sec:" + i);
            if (i != section && h > 0.01f) c.Fill(b, Col.White.A(0.05f * h), 8);
            c.Icon(Sections[i].glyph, b.X + 22, b.CY, 14, Col.White.A(i == section ? 1 : 0.7f));
            c.Text(Sections[i].name, new Box(b.X + 42, b.Y, b.W - 50, b.H), 13, Col.White.A(i == section ? 1 : 0.75f), i == section ? FontWeight.SemiBold : FontWeight.Medium);
            sy += 40;
        }
        var qb = new Box(14, H - 84, 192, 34);
        ux.Add("quit", qb, () => app.Quit("Quit Ombra"), 8).Tooltip = "Puts every display back and stops Ombra";
        float qh = ux.HoverT("quit");
        if (qh > 0.01f) c.Fill(qb, Col.Hex(0xff453a, 0.14f * qh), 8);
        var qcol = Col.Mix(Col.White.A(0.7f), Red, qh);
        c.Icon(Glyph.Power, qb.X + 22, qb.CY, 14, qcol);
        c.Text("Quit Ombra", new Box(qb.X + 42, qb.Y, 150, qb.H), 13, qcol, FontWeight.Medium);
        c.Text("Changes apply instantly", new Box(24, H - 34, 190, 20), 11, Col.White.A(0.35f), FontWeight.Medium);

        // the page, its scroll following a spring
        scrollY = ux.Anim("set:scroll", scrollTarget, new SpringSpec(0.24, 1.0), 0.05);
        var area = new Box(Side + 32, 0, W - Side - 64, H);
        Paint.ScrollBar(c, ux, "settings", new Box(Side, 0, W - Side - 6, H), scrollY, scrollTarget, contentH, 1, v => { scrollTarget = v; dirty = true; }, "set:scroll");
        c.FadeScroll(new Box(Side + 1, 0, W - Side - 1, H), scrollY, contentH - H, 28);
        float y = 24 - scrollY;
        // a page that just opened rises into place and fades in
        float enter = ux.AnimFrom("enter:" + section, 0, 1, SpringSpec.Content);
        if (enter < 0.999f) { c.Push(null, enter); c.Transform = Matrix3x2.CreateTranslation(0, 10 * (1 - enter)) * page; }
        if (section != 0)
        {
            c.Text(Sections[section].name, new Box(area.X, y, area.W, 36), 26, Col.White, FontWeight.SemiBold);
            y += 52;
        }
        var L = new Layout(this, c, area.X, y, area.W);
        switch (Sections[section].name)
        {
            case "Home": Home(L); break;
            case "Dimming": Dimming(L); break;
            case "Displays": DisplaysPage(L); break;
            case "General": General(L); break;
        }
        if (enter < 0.999f) { c.Transform = page; c.Pop(); }
        float measured = L.Y + scrollY + 32;
        if (measured > H && measured - H <= 32) measured = H;
        if (Math.Abs(measured - contentH) > 0.5f) dirty = true;
        contentH = measured;
        c.Unfade();
        ChoiceMenu(W, H);
        HelpPopover(W, H);
        TooltipLayer(W, H);
        ux.EndFrame();
    }

    /// <summary>Teal to violet, stops taken in OKLCH at one lightness so the middle stays vivid instead of going grey.</summary>
    static (float, Color4)[] Wallpaper(float a = 1) => new[]
    {
        (0f, Col.Hex(0x009faa, a)), (0.2f, Col.Hex(0x0099c4, a)), (0.4f, Col.Hex(0x008fd6, a)),
        (0.6f, Col.Hex(0x4d84df, a)), (0.8f, Col.Hex(0x7679de, a)), (1f, Col.Hex(0x956ed2, a)),
    };

    /// <summary>A canvas stand-in that tells a layout not to draw the card (it's drawn already).</summary>
    sealed class NoCard { public readonly Canvas C; public NoCard(Canvas c) { C = c; } }

    /// <summary>Row-by-row layout for settings cards.</summary>
    sealed class Layout
    {
        readonly SettingsWindow s; readonly Canvas c; public float X, Y, W;
        bool inCard; readonly bool noCard;
        // a note just drawn (what follows keeps its distance), and where the last card ended (a note tucks under it)
        bool afterNote; float cardEnd = float.NaN;
        public Layout(SettingsWindow s, Canvas c, float x, float y, float w) { this.s = s; this.c = c; X = x; Y = y; W = w; }
        public Layout(SettingsWindow s, NoCard n, float x, float y, float w) { this.s = s; c = n.C; noCard = true; X = x; Y = y; W = w; }
        public void Header(string t)
        {
            End(); Clear();
            var b = new Box(X + 4, Y, W, 18);
            c.Text(t.ToUpperInvariant(), b, 11, Col.White.A(0.5f), FontWeight.Bold);
            s.LaidOutForTest?.Add(("header", b));
            Y += 24;
        }
        public void End() { if (inCard) { inCard = false; Y += 14; cardEnd = Y; } }
        /// <summary>The room after a note, before the next header or card: without it a note sat on the next title.</summary>
        void Clear() { if (afterNote) { afterNote = false; Y += 12; } cardEnd = float.NaN; }
        public Box Row(float h = 52)
        {
            if (!inCard) Clear();
            inCard = true;
            var b = new Box(X, Y, W, h);
            if (!noCard) { c.Fill(b, Col.White.A(0.055f), 8); s.LaidOutForTest?.Add(("row", b)); }
            Y += h + 3;
            return b;
        }
        /// <summary>
        /// A line or two about what's above. Under a card it tucks up close and lines up with the card's own text, so
        /// it reads as that card's footnote, not as the start of the next section. As tall as its text wraps to.
        /// </summary>
        public void Note(string t)
        {
            End();
            bool underCard = Y == cardEnd;
            if (underCard) Y -= 6;
            float inset = underCard ? 20 : 4;
            float hh = Math.Max(18, c.Measure(t, 11.5f, FontWeight.Normal, W - 2 * inset, true).h);
            var b = new Box(X + inset, Y, W - 2 * inset, hh);
            c.Text(t, new Box(b.X, b.Y, b.W, hh + 2), 11.5f, Col.White.A(0.45f), FontWeight.Normal, HAlign.Left, VAlign.Top, true);
            s.LaidOutForTest?.Add(("note", b));
            Y += hh + 4;
            afterNote = true; cardEnd = float.NaN;
        }
    }

    const float TitleH = 19, SubLineH = 16;

    /// <summary>
    /// One line of text. Too long for its box, it slides slowly to its end and back, its edges fading where
    /// more of it lies beyond (Isola's marquee), instead of being cut off with "...".
    /// </summary>
    void Line(string text, Box b, float size, Color4 color, FontWeight weight, HAlign align = HAlign.Left)
    {
        if (canvas.Measure(text, size, weight).w <= b.W + 0.5f) canvas.Text(text, b, size, color, weight, align);
        else canvas.Marquee(text, b, size, color, weight, Ui.Clock.Now);
    }
    /// <summary>How tall <see cref="LabeledRow"/> makes a row with this subtitle (to draw its card first).</summary>
    float RowHeight(Layout L, string sub, float reserve, float minH, char icon = '\0')
    {
        float textW = L.W - 20 - (icon == '\0' ? 0 : 34) - reserve - 16;
        float subH = sub == null ? 0 : Math.Min(2 * SubLineH, canvas.Measure(sub, 11.5f, FontWeight.Normal, textW, true).h);
        return Math.Max(minH, TitleH + (sub == null ? 0 : 2 + subH) + 26);
    }

    Box LabeledRow(Layout L, string id, string title, string sub, float reserve, float minH, string help = null, char icon = '\0')
    {
        float ix = icon == '\0' ? 0 : 34;
        float textW = L.W - 20 - ix - reserve - 16;
        float subH = sub == null ? 0 : Math.Min(2 * SubLineH, canvas.Measure(sub, 11.5f, FontWeight.Normal, textW, true).h);
        float groupH = TitleH + (sub == null ? 0 : 2 + subH);
        var b = L.Row(Math.Max(minH, groupH + 26));
        float top = b.Y + (b.H - groupH) / 2;
        if (icon != '\0') canvas.Icon(icon, b.X + 30, b.CY, 16, Col.White.A(0.85f));
        Line(title, new Box(b.X + 20 + ix, top, textW, TitleH), 13.5f, Col.White.A(0.95f), FontWeight.Medium);
        if (sub != null) canvas.MarqueeV(sub, new Box(b.X + 20 + ix, top + TitleH + 2, textW, subH + 2), 11.5f, Col.White.A(0.5f), FontWeight.Normal, Ui.Clock.Now);
        if (help != null) HelpDot(id, b.X + 20 + ix + Math.Min(textW - 10, canvas.Measure(title, 13.5f, FontWeight.Medium).w) + 14, top + TitleH / 2, title, help);
        return b;
    }

    // ---- "?" help ----------------------------------------------------------------------

    string helpOpen, helpTitle, helpBody, helpShown;
    Box helpAnchor;

    void HelpDot(string key, float cx, float cy, string title, string body)
    {
        var b = Box.Centered(cx, cy, 18, 18);
        bool open = helpOpen == key;
        ux.Add("help:" + key, b.Inset(-6), () => { helpOpen = open ? null : key; dirty = true; }, 12);
        float h = Math.Max(ux.HoverT("help:" + key), open ? 1 : 0);
        canvas.Circle(cx, cy, 8, Col.White.A(0.06f + 0.1f * h));
        canvas.Ring(cx, cy, 8, Col.White.A(0.3f + 0.35f * h), 1.2f);
        canvas.Text("?", b, 10.5f, Col.White.A(0.65f + 0.35f * h), FontWeight.SemiBold, HAlign.Center);
        if (open) { helpAnchor = b; helpTitle = title; helpBody = body; }
    }

    void HelpPopover(float W, float H)
    {
        if (helpOpen != null) helpShown = helpOpen;
        if (helpShown == null || helpBody == null) return;
        bool closing = helpOpen == null;
        if (!closing) ux.Add("help:dismiss", new Box(0, 0, W, H), () => { helpOpen = null; dirty = true; }, 0, CursorKind.Arrow);
        const float cw = 340, pad = 16;
        float bodyH = canvas.Measure(helpBody, 12, FontWeight.Normal, cw - 2 * pad, true).h;
        float ch = pad + 20 + 6 + bodyH + pad;
        float x = Math.Clamp(helpAnchor.CX - 28, Side + 10, W - cw - 16);
        float y = helpAnchor.Bottom + 8;
        if (y + ch > H - 12) y = helpAnchor.Y - 8 - ch;
        float appear = ux.AnimFrom("help:in:" + helpShown, 0, closing ? 0 : 1, closing ? SpringSpec.Snappy : SpringSpec.Content);
        if (closing && appear < 0.02f) { ux.Forget("help:in:" + helpShown); helpShown = null; return; }
        var card = new Box(x, y, cw, ch).Scale(0.97f + 0.03f * appear);
        canvas.DropShadow(18, Col.Black.A(0.45f * appear), 8, () => canvas.Fill(card, Col.Black, 12));
        canvas.Fill(card, Col.Hex(0x2a2a30, 0.98f * appear), 12);
        canvas.Stroke(card, Col.White.A(0.1f * appear), 12, 1);
        if (!closing) ux.Add("help:card", card, () => { }, 12, CursorKind.Arrow);
        canvas.Text(helpTitle, new Box(card.X + pad, card.Y + pad, cw - 2 * pad, 20), 13.5f, Col.White.A(appear), FontWeight.SemiBold);
        canvas.Text(helpBody, new Box(card.X + pad, card.Y + pad + 26, cw - 2 * pad, bodyH + 2), 12, Col.White.A(0.78f * appear), FontWeight.Normal, HAlign.Left, VAlign.Top, true);
    }

    void TooltipLayer(float W, float H)
    {
        if (ux.TipFrame(Ui.Clock.Now) is not var (text, anchor, appear)) return;
        float w = canvas.Measure(text, 12, FontWeight.Medium).w + 18, h = 26;
        float x = Math.Clamp(anchor.CX - w / 2, 8, W - w - 8), y = anchor.Bottom + 8;
        if (y + h > H - 8) y = anchor.Y - h - 8;
        var b = new Box(x, y, w, h).Scale(0.97f + 0.03f * appear);
        canvas.Fill(b, Col.Hex(0x3a3a42, 0.98f * appear), 8);
        canvas.Stroke(b, Col.White.A(0.12f * appear), 8, 1);
        canvas.Text(text, b, 12, Col.White.A(0.92f * appear), FontWeight.Medium, HAlign.Center);
    }

    /// <summary>Rows that only matter when another setting allows them: dimmed and not answering while they don't.</summary>
    IDisposable When(string id, bool on) => new Gate(this, id, on);

    sealed class Gate : IDisposable
    {
        readonly SettingsWindow w; readonly bool on, layer; readonly int mark;
        public Gate(SettingsWindow w, string id, bool on)
        {
            this.w = w; this.on = on; mark = w.ux.ZoneCount;
            float a = w.ux.Anim("gate:" + id, on ? 1 : 0.38f, SpringSpec.Snappy);
            layer = a < 0.995f;
            if (layer) w.canvas.Push(null, a);
        }
        public void Dispose()
        {
            if (layer) w.canvas.Pop();
            if (!on) w.ux.Inert(mark);
        }
    }

    // ---- controls ------------------------------------------------------------------------

    string choiceOpen; Box choiceAnchor; List<(string label, string value, bool ok, string why)> choiceItems = new(); string choiceValue; Action<string> choicePick;
    string forcedChoice = Environment.GetEnvironmentVariable("OMBRA_SETTINGS_CHOICE");

    void OpenChoice(string id, Box anchor, List<(string label, string value, bool ok, string why)> items, string value, Action<string> pick)
    {
        if (choiceOpen == id) { choiceOpen = null; dirty = true; return; }
        choiceOpen = id; choiceAnchor = anchor; choiceItems = items; choiceValue = value; choicePick = pick;
        ux.Forget("choice:in"); dirty = true;
    }

    void Choice(Layout L, string id, string title, string sub, (string label, string value, bool ok, string why)[] items, string value, Action<string> set, string help = null, float width = 180)
    {
        var b = LabeledRow(L, id, title, sub, width + 36, 52, help);
        ChoicePill(id, new Box(b.Right - 20 - width, b.CY - 15, width, 30), items, value, set);
    }

    void ChoicePill(string id, Box pill, (string label, string value, bool ok, string why)[] items, string value, Action<string> set)
    {
        string label = items.FirstOrDefault(i => i.value == value).label ?? value;
        var list = items.ToList();
        string zid = "ch:" + id;
        ux.Add(zid, pill, () => OpenChoice(id, pill, list, value, v => { set(v); Changed(); }), 15);
        if (forcedChoice == id && choiceOpen == null) { forcedChoice = null; OpenChoice(id, pill, list, value, _ => { }); }
        if (choiceOpen == id) choiceAnchor = pill;
        float h = ux.HoverT(zid), p = ux.PressT(zid);
        var pb = pill.Scale(1 - 0.03f * p);
        canvas.Fill(pb, Col.White.A(0.08f + 0.06f * h + (choiceOpen == id ? 0.06f : 0)), 15);
        canvas.Text(label, new Box(pb.X + 14, pb.Y, pb.W - 40, pb.H), 12.5f, Col.White.A(0.95f), FontWeight.SemiBold);
        canvas.Icon('', pb.Right - 16, pb.CY, 10, Col.White.A(0.7f));
    }

    void ChoiceMenu(float W, float H)
    {
        if (choiceOpen == null || choiceItems.Count == 0) return;
        ux.Add("choice:away", new Box(0, 0, W, H), () => { choiceOpen = null; dirty = true; }, 0, CursorKind.Arrow);
        const float ItemH = 34, Pad = 6, R = 14;
        bool notes = choiceItems.Any(i => !i.ok && !string.IsNullOrEmpty(i.why));
        float w = Math.Max(choiceAnchor.W, notes ? 300 : 200), h = choiceItems.Count * ItemH + 2 * Pad;
        float y = choiceAnchor.Bottom + 6 + h <= H - 8 ? choiceAnchor.Bottom + 6 : Math.Max(8, choiceAnchor.Y - 6 - h);
        float x = Math.Clamp(choiceAnchor.X, Side + 8, W - w - 8);
        if (choiceAnchor.Right > W - 60) x = Math.Clamp(choiceAnchor.Right - w, Side + 8, W - w - 8);
        float a = ux.AnimFrom("choice:in", 0, 1, SpringSpec.Content);
        var pb = new Box(x, y, w, h).Scale(0.97f + 0.03f * a);
        canvas.Push(null, a);
        canvas.DropShadow(18, Col.Black.A(0.45f), 8, () => canvas.Fill(pb, Col.Black, R));
        canvas.Fill(pb, Col.Hex(0x34343c, 0.99f), R);   // a step lighter than the cards: it floats above them
        canvas.Stroke(pb, Col.White.A(0.1f), R, 1);
        for (int k = 0; k < choiceItems.Count; k++)
        {
            var (label, value, ok, why) = choiceItems[k];
            var row = new Box(pb.X + Pad, pb.Y + Pad + k * ItemH, pb.W - 2 * Pad, ItemH);
            bool cur = value == choiceValue;
            if (ok)
            {
                string zid = "choice:" + k; var pick = choicePick; string v = value;
                ux.Add(zid, row, () => { choiceOpen = null; dirty = true; pick?.Invoke(v); }, R - Pad);
                float hv = ux.HoverT(zid);
                if (hv > 0.01f) canvas.Fill(row, Col.White.A(0.1f * hv), R - Pad);
            }
            canvas.Text(label, new Box(row.X + 12, row.Y, row.W - 40, row.H), 12.5f, Col.White.A(!ok ? 0.35f : cur ? 1 : 0.85f), cur ? FontWeight.SemiBold : FontWeight.Medium);
            if (!ok && !string.IsNullOrEmpty(why)) canvas.Text(why, new Box(row.X + 12, row.Y, row.W - 24, row.H), 11, Col.White.A(0.35f), FontWeight.Medium, HAlign.Right);
            if (cur) canvas.Icon(Glyph.Check, row.Right - 16, row.CY, 11, Col.White);
        }
        canvas.Pop();
    }

    void Toggle(Layout L, string id, string title, string sub, bool value, Action<bool> set, string help = null, char icon = '\0')
    {
        var b = LabeledRow(L, id, title, sub, 90, 52, help, icon);
        ux.Switch("t:" + id, b.Right - 60, b.CY, value, () => { set(!value); Changed(); }, Accent);
    }

    void Seg(Layout L, string id, string title, string sub, string[] labels, string[] values, string value, Action<string> set, string help = null)
    {
        float total = labels.Sum(l => canvas.Measure(l, 12.5f, FontWeight.SemiBold).w + 28);
        float w = Math.Max(200, total);
        var b = LabeledRow(L, id, title, sub, w + 44, 52, help);
        var seg = new Box(b.Right - w - 20, b.CY - 15, w, 30);
        canvas.Fill(seg, Col.White.A(0.08f), 15);
        var widths = labels.Select(l => (canvas.Measure(l, 12.5f, FontWeight.SemiBold).w + 28) / total * (seg.W - 4)).ToArray();
        int sel = Math.Max(0, Array.IndexOf(values, value));
        float sx = seg.X + 2 + widths.Take(sel).Sum();
        float ax = ux.Anim("seg:" + id + ":x", sx, SpringSpec.Snappy), aw = ux.Anim("seg:" + id + ":w", widths[sel], SpringSpec.Snappy);
        canvas.Fill(new Box(ax, seg.Y + 2, aw, seg.H - 4), Col.White.A(0.22f), 13);
        float x = seg.X + 2;
        for (int i = 0; i < labels.Length; i++)
        {
            var cell = new Box(x, seg.Y, widths[i], seg.H);
            string v = values[i];
            ux.Add("seg:" + id + i, cell, () => { if (v != value) { set(v); Changed(); } }, 13);
            canvas.Text(labels[i], cell, 12.5f, Col.White.A(i == sel ? 1 : 0.7f), FontWeight.SemiBold, HAlign.Center);
            x += widths[i];
        }
    }

    /// <summary>A slider over a list of stops (times are easier to pick from 15 s, 30 s, 1 min, ... than from a straight line).</summary>
    void Stops(Layout L, string id, string title, string sub, double value, double[] stops, Func<double, string> fmt, Action<double> set, Action<double, bool> dragging = null, string help = null, double max = double.PositiveInfinity)
    {
        float tw = Math.Clamp(L.W - 20 - 64 - 14 - 24 - 230, 110, 220);
        var b = LabeledRow(L, id, title, sub, 20 + 64 + 14 + tw + 24, 52, help);
        var track = new Box(b.Right - 20 - 64 - 14 - tw, b.CY - 8, tw, 16);
        int at = 0;
        for (int i = 1; i < stops.Length; i++) if (Math.Abs(stops[i] - value) < Math.Abs(stops[at] - value)) at = i;
        int last = Math.Max(0, Array.FindLastIndex(stops, s => s <= max));
        ux.Slider("s:" + id, track, stops.Length < 2 ? 0 : at / (float)(stops.Length - 1), (v, fin) =>
        {
            double nv = stops[(int)Math.Round(v * (stops.Length - 1))];
            set(nv);
            dragging?.Invoke(nv, fin);
            dragged = !fin;
            if (fin) { dragFrom = null; Changed(); } else { work.Normalize(); dirty = true; }
        }, Accent, 4, true, stops.Length < 2 ? 1 : last / (float)(stops.Length - 1));
        canvas.Text(fmt(value), new Box(b.Right - 20 - 64, b.Y, 64, b.H), 12.5f, Col.White.A(0.85f), FontWeight.SemiBold, HAlign.Right);
    }

    void Button(Layout L, string id, string title, string sub, string label, Action click, bool busy = false, string help = null, char icon = '\0')
    {
        var b = LabeledRow(L, id, title, sub, 176, 52, help, icon);
        var pill = new Box(b.Right - 20 - 136, b.CY - 15, 136, 30);
        if (busy) { canvas.Fill(pill, Col.White.A(0.08f), 15); Paint.Spinner(canvas, pill.CX, pill.CY, 14, Col.White.A(0.8f), Ui.Clock.Now); }
        else ux.Pill("b:" + id, pill, label, click, Col.White);
    }

    enum BigIcon { Moon, Pause, Play }

    /// <summary>A large button for the main actions: accent-filled when primary. Its icon is drawn filled, as heavy as the label.</summary>
    void BigButton(string id, Box b, string label, BigIcon icon, bool primary, Action click, string tip = null)
    {
        var z = ux.Add(id, b, click, b.H / 2);
        if (tip != null) z.Tooltip = tip;
        float h = ux.HoverT(id), p = ux.PressT(id);
        var bb = b.Scale(1 - 0.03f * p);
        if (primary) canvas.Fill(bb, Col.Mix(Accent, Col.White, 0.1f * h), bb.H / 2);
        else canvas.Fill(bb, Col.White.A(0.1f + 0.06f * h), bb.H / 2);
        float tw = canvas.Measure(label, 13.5f, FontWeight.SemiBold).w;
        float x0 = bb.CX - (tw + 26) / 2, ix = x0 + 8, iy = bb.CY;
        // the icon swaps with a little blur when the button changes (Pause to Resume)
        float t = ux.AnimFrom(id + ":swap:" + icon, 0, 1, SpringSpec.Snappy);
        canvas.Blurred(4 * (1 - t), () => DrawBigIcon(icon, ix, iy, primary ? Accent : Col.Hex(0x2e2e34)), t);
        canvas.Text(label, new Box(x0 + 26, bb.Y, tw + 4, bb.H), 13.5f, Col.White, FontWeight.SemiBold);
    }

    void DrawBigIcon(BigIcon icon, float cx, float cy, Color4 behind)
    {
        var c = canvas;
        switch (icon)
        {
            case BigIcon.Moon:
            {
                // a crescent: a white disc with a disc of the button's color taken out of it
                float r = 7.5f;
                c.Circle(cx, cy, r, Col.White);
                using var disc = Gfx.D2DFactory.CreateEllipseGeometry(new Vortice.Direct2D1.Ellipse(new Vector2(cx, cy), r, r));
                c.Push(disc);
                c.Circle(cx + r * 0.55f, cy - r * 0.4f, r * 0.8f, behind);
                c.Pop();
                break;
            }
            case BigIcon.Pause:
                c.Fill(new Box(cx - 5.5f, cy - 7, 4, 14), Col.White, 1.6f);
                c.Fill(new Box(cx + 1.5f, cy - 7, 4, 14), Col.White, 1.6f);
                break;
            case BigIcon.Play:
                c.PlayShape(cx + 1, cy, 14, Col.White);
                break;
        }
    }

    // ======================================================================
    // pages
    // ======================================================================

    static string Minutes(double s)
    {
        if (s < 60) return $"{s:0} s";
        if (s < 3600) return s % 60 == 0 ? $"{s / 60:0} min" : $"{s / 60:0.#} min";
        return s % 3600 == 0 ? $"{s / 3600:0} h" : $"{s / 3600:0.#} h";
    }

    static string Countdown(double s)
    {
        s = Math.Ceiling(s);
        if (s >= 3600) return $"{(int)(s / 3600)}:{(int)(s % 3600 / 60):00}:{(int)(s % 60):00}";
        return $"{(int)(s / 60)}:{(int)(s % 60):00}";
    }

    (string text, Color4 dot) Status(DisplayState d)
    {
        var prof = work.Active(app.Sys.OnBattery == true);
        return d.Hold switch
        {
            Hold.Off => ("Not dimmed", Col.White.A(0.35f)),
            Hold.Paused => ("Paused", Amber),
            Hold.Locked => ("Locked", Amber),
            Hold.Video => ("Awake for a video", Amber),
            Hold.Probing => ("Checking the display", Col.White.A(0.35f)),
            Hold.Preview => ($"Previewing {d.Shade.Target * 100:0}%", Blue),
            _ => d.Stage switch
            {
                not Stage.Awake when d.Shade.AlreadyDarker => ($"Already at {d.Shade.Normal}%", Blue),
                Stage.Dim => ($"Dimmed to {prof.DimLevel}%", Blue),
                Stage.Deep => ($"Dimmed to {prof.DeepLevel}%", Violet),
                _ => d.DimsIn is double s ? ($"Dims in {Countdown(s)}", Green) : ("Awake", Green),
            },
        };
    }

    void Home(Layout L)
    {
        var dm = app.Dimmer;
        var prof = work.Active(app.Sys.OnBattery == true);
        int dimmed = dm.Displays.Count(d => d.Stage != Stage.Awake);
        int dims = dm.Displays.Count(d => work.Dims(d.Info.Key));
        string headline = dm.Displays.Count == 0 ? "Looking for displays"
            : dm.Paused ? "Paused" + (double.IsFinite(dm.PausedUntil) ? " until " + Tray.Clock(dm.PausedUntil) : "")
            : dims == 0 ? "No display is set to dim"
            : dimmed == 0 ? (dm.Displays.Count == 1 ? "Your display is awake" : "Your displays are awake")
            : dimmed == dm.Displays.Count ? (dm.Displays.Count == 1 ? "Your display is dimmed" : "Your displays are dimmed")
            : $"{dimmed} of {dm.Displays.Count} displays dimmed";
        canvas.Text(headline, new Box(L.X, L.Y, L.W, 36), 26, Col.White, FontWeight.SemiBold);
        L.Y += 38;
        string when = app.Sys.HasBattery && work.UseBatteryProfile ? (app.Sys.OnBattery == true ? "On battery, " : "Plugged in, ") : "";
        string sum = $"{when}{(when.Length > 0 ? "dims" : "Dims")} to {prof.DimLevel}% after {Minutes(prof.DimAfter)}" + (prof.Deep ? $", then to {prof.DeepLevel}% after another {Minutes(prof.DeepAfter)}" : "");
        canvas.Text(sum, new Box(L.X, L.Y, L.W, 20), 13, Col.White.A(0.55f), FontWeight.Normal);
        L.Y += 40;

        // the stage: every display as a little screen, dimming as the real one does
        float stageH = 250;
        var stage = new Box(L.X, L.Y, L.W, stageH);
        canvas.Fill(stage, Col.White.A(0.045f), 14);
        canvas.Stroke(stage, Col.White.A(0.07f), 14, 1);
        var shown = dm.Displays.OrderBy(d => d.Info.Bounds.Left).ToList();
        if (shown.Count == 0 && Ui.Clock.Now - opened < 3) Paint.Skeleton(canvas, Box.Centered(stage.CX, stage.CY - 14, 200, 120), 8, Ui.Clock.Now);
        else if (shown.Count == 0) canvas.Text("No displays found", stage, 14, Col.White.A(0.55f), FontWeight.Medium, HAlign.Center);
        else
        {
            // sized by their pixel area (a TV bigger than a laptop), all fitting the stage, sitting on one line
            float maxScreenH = 124, gap = 64, maxW = (stage.W - 64 - gap * (shown.Count - 1)) / shown.Count;
            double maxArea = shown.Max(d => (double)d.Info.Bounds.Width * d.Info.Bounds.Height);
            var sizes = shown.Select(d =>
            {
                float aspect = d.Info.Bounds.Height > 0 ? d.Info.Bounds.Width / (float)d.Info.Bounds.Height : 16 / 9f;
                float k = (float)Math.Sqrt(d.Info.Bounds.Width * (double)d.Info.Bounds.Height / maxArea);
                float h = maxScreenH * (0.74f + 0.26f * k);
                float w = h * aspect;
                if (w > maxW) { w = maxW; h = w / aspect; }
                return (w, h);
            }).ToList();
            float total = sizes.Sum(s => s.w) + gap * (shown.Count - 1);
            float tallest = sizes.Max(s => s.h), groupH = tallest + 76;
            float x = stage.CX - total / 2, baseY = stage.Y + (stage.H - groupH) / 2 + tallest;
            for (int i = 0; i < shown.Count; i++)
            {
                var d = shown[i];
                var (w, h) = sizes[i];
                var screen = new Box(x, baseY - h, w, h);
                string zid = "dev:" + i;
                float nameW = Math.Min(260, w + gap - 14);
                ux.Add(zid, new Box(screen.X - 12, screen.Y - 12, screen.W + 24, stage.Bottom - 8 - (screen.Y - 12)), () => GoTo("Displays"), 12).Tooltip = "Display settings";
                float hv = ux.HoverT(zid);
                Device(d, screen, hv);
                var (text, dot) = Status(d);
                float nameY = baseY + 34;
                Line(d.Info.Name, new Box(screen.CX - nameW / 2, nameY, nameW, 20), 13.5f, Col.White.A(0.95f), FontWeight.SemiBold, HAlign.Center);
                float tw = canvas.Measure(text, 12, FontWeight.Medium).w;
                canvas.Circle(screen.CX - tw / 2 - 7, nameY + 31, 3.5f, dot);
                canvas.Text(text, new Box(screen.CX - tw / 2 + 2, nameY + 21, tw + 8, 20), 12, Col.White.A(0.6f), FontWeight.Medium);
                x += w + gap;
            }
        }
        L.Y += stageH + 20;

        // the two actions: dim now, and pause (or resume)
        float bw = 164, bh = 40;
        BigButton("dimnow", new Box(L.X, L.Y, bw, bh), "Dim now", BigIcon.Moon, true, () => { app.Dimmer.DimNow(); dirty = true; }, "Any activity brings the displays back");
        var pb = new Box(L.X + bw + 12, L.Y, bw, bh);
        if (dm.Paused) BigButton("pause", pb, "Resume", BigIcon.Play, false, () => { app.Dimmer.Resume(); dirty = true; });
        else BigButton("pause", pb, "Pause", BigIcon.Pause, false, () => OpenChoice("pause", pb,
            new() { ("For 30 minutes", "1800", true, null), ("For 1 hour", "3600", true, null), ("For 2 hours", "7200", true, null), ("Until I resume", "inf", true, null) }, null,
            v => { app.Dimmer.Pause(v == "inf" ? double.PositiveInfinity : double.Parse(v)); dirty = true; }));
        L.Y += bh + 22;
        L.Note("Ombra keeps working from the tray when this window is closed.");
    }

    /// <summary>A display drawn as the thing it is: a laptop, a monitor on a stand, or a TV on feet, its screen as bright as the real one.</summary>
    void Device(DisplayState d, Box screen, float hover)
    {
        var c = canvas;
        screen = screen.Offset(0, -2 * hover);
        float level = ux.Anim("lvl:" + d.Info.Key, d.Shade.Level, SpringSpec.Smooth, 0.001);
        bool tv = !d.Info.Internal && (d.Info.Name.Contains("TV", StringComparison.Ordinal) || d.Info.Name.Contains("Television", StringComparison.OrdinalIgnoreCase));
        var metal = Col.Hex(0x3a3a42);
        // stand or base first, behind the screen
        if (d.Info.Internal)
        {
            var deck = new Box(screen.X - screen.W * 0.08f, screen.Bottom + 1, screen.W * 1.16f, 8);
            c.Fill(deck, metal, 4);
            c.Fill(new Box(screen.CX - screen.W * 0.09f, screen.Bottom + 1, screen.W * 0.18f, 3), Col.Black.A(0.35f), 1.5f);
        }
        else if (tv)
        {
            c.Fill(new Box(screen.X + screen.W * 0.14f, screen.Bottom - 2, 5, 14), metal, 2.5f);
            c.Fill(new Box(screen.Right - screen.W * 0.14f - 5, screen.Bottom - 2, 5, 14), metal, 2.5f);
        }
        else
        {
            c.Fill(new Box(screen.CX - 7, screen.Bottom - 2, 14, 18), Col.Hex(0x33333a), 2);
            c.Fill(new Box(screen.CX - 36, screen.Bottom + 14, 72, 6), metal, 3);
        }
        // the bezel, then the picture in it: radius 8 outside, 8 - 4 = 4 inside
        const float R = 8, bezel = 4;
        c.DropShadow(14, Col.Black.A(0.4f + 0.15f * hover), 6, () => c.Fill(screen, Col.Black, R));
        c.Fill(screen, Col.Hex(0x232329), R);
        c.Stroke(screen, Col.White.A(0.1f + 0.1f * hover), R, 1);
        var pic = screen.Inset(bezel);
        if (!d.Probed) { Paint.Skeleton(c, pic, R - bezel, Ui.Clock.Now); return; }
        using (var g = c.Linear(new Vector2(pic.X, pic.Y), new Vector2(pic.Right, pic.Bottom), Wallpaper()))
            c.Fill(pic, g, R - bezel);
        using (var r = c.Radial(new Vector2(pic.X + pic.W * 0.28f, pic.Y + pic.H * 0.22f), pic.W * 0.65f, pic.H * 0.85f, (0, Col.White.A(0.2f)), (1, Col.White.A(0))))
            c.Fill(pic, r, R - bezel);
        // as bright as the real one: dark in the same proportion
        c.Fill(pic, Col.Black.A(Math.Clamp(1 - level, 0, 1) * 0.9f), R - bezel);
        if (d.Hold == Hold.Off) c.Fill(pic, Col.Hex(0x18181c, 0.6f), R - bezel);
        float moon = ux.Anim("moon:" + d.Info.Key, d.Stage != Stage.Awake && d.Hold == Hold.None ? 1 : 0, SpringSpec.Content);
        if (moon > 0.01f) c.Icon(Glyph.Moon, pic.CX, pic.CY, 18 * (0.97f + 0.03f * moon), Col.White.A(0.6f * moon));
    }

    static double[] WaitStops => Config.WaitStops;
    /// <summary>Every brightness slider has the same scale, so one above another shows which is brighter.</summary>
    static readonly double[] LevelStops = Enumerable.Range(0, 21).Select(i => i * 5.0).ToArray();            // 0% ... 100%
    /// <summary>The last stop of "Dim further after".</summary>
    const double Never = 1e9;
    static readonly double[] FurtherStops = Config.WaitStops.Append(Never).ToArray();
    /// <summary>The levels as they were when a drag began: the ones it pushes down come back up with it.</summary>
    Profile dragFrom;
    /// <summary>A slider has moved and not been let go yet.</summary>
    bool dragged;

    /// <summary>A drag that ended without a release (another window took over, this one closed) counts where it got to.</summary>
    void FinishDrag()
    {
        if (!dragged) return;
        dragged = false; dragFrom = null;
        Changed();
    }
    long previewEnd;

    void Dimming(Layout L)
    {
        if (!app.Sys.HasBattery) { L.Header("Dim"); Levels(L, "ac", work.Plugged, false); }
        else
        {
            L.Header("Power");
            Toggle(L, "batt", "Different settings on battery", "Off: the same ones plugged in and on battery", work.UseBatteryProfile, v => work.UseBatteryProfile = v);
            L.Header(work.UseBatteryProfile ? "Plugged in" : "Plugged in and on battery");
            Levels(L, "ac", work.Plugged, work.UseBatteryProfile ? false : null);
            if (work.UseBatteryProfile) { L.Header("On battery"); Levels(L, "dc", work.Battery, true); }
        }
        L.Header("Fade");
        Seg(L, "fade", "Dimming fades", "Coming back is always quick", new[] { "Gently", "Quickly", "Not at all" }, new[] { "gentle", "quick", "none" }, work.Fade, v => work.Fade = v);
        L.End();
    }

    /// <summary>One power source's settings, top to bottom in the order they happen.</summary>
    /// <param name="battery">which source they're for (null: both)</param>
    void Levels(Layout L, string id, Profile p, bool? battery)
    {
        // right after an update the brightness is still being read: no slider with a guess on it
        bool panel = app.Sys.HasBattery && app.Dimmer.HasPanel && (p.Bright ?? app.Dimmer.PanelLevel) != null;
        int full = panel && p.Bright is int b ? b : 100;
        // a level moved down takes the darker ones with it, and they come back as it's moved up again
        void Set(Action move)
        {
            dragFrom ??= p.Clone();
            p.DimLevel = dragFrom.DimLevel; p.DeepLevel = dragFrom.DeepLevel;
            move();
            p.Fit(panel && p.Bright is int now ? now : 100);
        }
        string Pct(double v) => $"{v:0}%";
        if (panel)
            Stops(L, id + ":bright", "Brightness", "The laptop's screen while you use it", p.Bright ?? app.Dimmer.PanelLevel ?? full, LevelStops, Pct, v => Set(() => p.Bright = Math.Max(2 * Profile.Step, (int)v)), (v, fin) =>
            {
                if (!fin && (battery == null || battery == (app.Sys.OnBattery == true))) app.Dimmer.TryPanel(p.Bright.Value);
            });
        Stops(L, id + ":after", "Dim after", "How long a display goes unused first", p.DimAfter, WaitStops, Minutes, v => p.DimAfter = v);
        Stops(L, id + ":level", "Dim to", "The brightness it goes down to", p.DimLevel, LevelStops, Pct, v => Set(() => p.DimLevel = (int)v), max: full - Profile.Step);
        Stops(L, id + ":deepafter", "Dim further after", p.Deep ? $"After it dims, so {Minutes(p.DimAfter + p.DeepAfter)} in total" : "It stays at the first level", p.Deep ? p.DeepAfter : Never, FurtherStops,
            v => v == Never ? "Never" : Minutes(v), v => { p.Deep = v != Never; if (p.Deep) p.DeepAfter = v; });
        using (When(id + "deep", p.Deep))
            Stops(L, id + ":deeplevel", "Dim further to", "Darker than the first level", p.DeepLevel, LevelStops, Pct, v => Set(() => p.DeepLevel = (int)v), max: p.DimLevel - Profile.Step);
    }

    void DisplaysPage(Layout L)
    {
        var dm = app.Dimmer;
        L.Header("Connected");
        if (dm.Displays.Count == 0)
        {
            var b = L.Row(64);
            Paint.Skeleton(canvas, new Box(b.X + 20, b.Y + 16, 200, 12), 6, Ui.Clock.Now);
            Paint.Skeleton(canvas, new Box(b.X + 20, b.Y + 36, 140, 10), 5, Ui.Clock.Now);
        }
        int lvl = work.Active(app.Sys.OnBattery == true).DimLevel;
        for (int i = 0; i < dm.Displays.Count; i++)
        {
            var d = dm.Displays[i];
            string key = d.Info.Key;
            var prefs = work.Prefs(key);
            bool hw = d.Shade.HardwareKind != null;
            string how = !d.Probed ? "Checking what it supports" : !hw
                ? "No brightness control: dims with an overlay"
                : d.Shade.HardwareKind == "DDC/CI" ? "Brightness control (DDC/CI)" : "Brightness control";
            char icon = d.Info.Internal ? '' : Glyph.Display;
            const float MethodW = 164, PrevW = 96;
            const float SwW = 62;
            bool on = prefs.Dim;
            // the card itself stays as it is; what's on it dims while the display is off, all but its switch
            float reserve = SwW + MethodW + 10 + PrevW + 8;
            var row = L.Row(RowHeight(L, how, reserve, 64, icon));
            L.Y -= row.H + 3;
            using (When("dm" + i, on))
            {
                var inner = LabeledRow(new Layout(this, new NoCard(canvas), L.X, L.Y, L.W), "d" + i, d.Info.Name, how, reserve, 64, null, icon);
                float right = inner.Right - 20 - SwW;
                if (!d.Probed) Paint.Spinner(canvas, right - 16, row.CY, 14, Col.White.A(0.6f), Ui.Clock.Now);
                else
                {
                    ChoicePill("m" + i, new Box(right - MethodW, row.CY - 15, MethodW, 30), new[]
                    {
                        ("Its brightness", "auto", hw, hw ? null : "Not supported"),
                        ("A dark overlay", "overlay", true, (string)null),
                    }, hw ? prefs.Method : "overlay", v => prefs.Method = v);
                    right -= MethodW + 10;
                    var pp = new Box(right - PrevW, row.CY - 15, PrevW, 30);
                    ux.Pill("b:p" + i, pp, "Preview", () =>
                    {
                        Ui.Cancel(ref previewEnd);
                        // it fades down the way dimming will, holds a moment, and comes back
                        app.Dimmer.Preview(lvl / 100.0, key);
                        previewEnd = Ui.After(work.FadeOutSeconds + 1.6, () => app.Dimmer.EndPreview());
                    }, Col.White);
                    ux.Find("b:p" + i).Tooltip = $"Shows this display at {lvl}% for a moment";
                }
            }
            L.Y += row.H + 3;
            ux.Switch("t:d" + i, row.Right - 60, row.CY, on, () => { prefs.Dim = !prefs.Dim; Changed(); }, Accent);
        }
        L.End();
        L.Note("Its brightness turns the display's own light down, saving power and, on OLED screens, wear. A dark overlay works on any display, TVs included.");
        L.Header("What keeps a display awake");
        if (dm.Displays.Count > 1)
            Toggle(L, "together", "Keep all displays awake together", "While you use one, the others don't dim", !work.EachDisplayOnItsOwn, v => work.EachDisplayOnItsOwn = !v,
                "Off: a display you aren't using dims, even while you work or watch something on another. On: nothing dims until you've stopped using all of them and no video or game is playing.");
        Toggle(L, "video", "Videos and games", "A display stays awake while one plays on it", work.AwakeForVideo, v => work.AwakeForVideo = v,
            "Video players, browsers and most games ask Windows to keep the screen on while they play. Ombra keeps the display showing them awake: the one they fill, or the one with the window you last used. A paused video stops asking, so its display dims.");
        L.End();
    }

    void General(Layout L)
    {
        var up = app.Updater;
        L.Header("Startup");
        Toggle(L, "autostart", "Start with Windows", "Ombra waits in the tray, by the clock", work.StartWithWindows, v => work.StartWithWindows = v);
        L.Header("Updates");
        Toggle(L, "autoupdate", "Update automatically", "Checks GitHub when Ombra starts and once a day", work.AutoUpdate, v => work.AutoUpdate = v);
        Button(L, "check", "Check for updates", up.Status, "Check now", () => { _ = up.CheckAsync(true); dirty = true; }, up.Busy);
        L.Header("About");
        string ver = Services.Updater.Short(up.Current);
        Button(L, "about", $"Ombra {ver}", "Free and open source (GPL-3.0)", "GitHub", () => Win32.ShellExecute("https://github.com/" + Services.Updater.Repo));
        Button(L, "notes", "What's new", "The changes in each version", "Release notes", () => Win32.ShellExecute($"https://github.com/{Services.Updater.Repo}/releases"));
        Button(L, "log", "Log file", "What Ombra did, for a bug report", "Open folder", () => Win32.ShellExecute(Paths.Home));
        L.End();
    }
}
