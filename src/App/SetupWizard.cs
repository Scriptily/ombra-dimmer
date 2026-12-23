using System.Diagnostics;
using System.Net.Http;
using System.Numerics;
using System.Runtime.InteropServices;
using Ombra.Native;
using Ombra.Render;
using Vortice.Mathematics;
using Box = Ombra.Render.Box;
using FontWeight = Vortice.DirectWrite.FontWeight;

namespace Ombra.App;

public enum StepState { Pending, Running, Done, Failed, Skipped }

public sealed class SetupStep
{
    public string Title = "", Detail = "";
    public StepState State;
}

/// <summary>
/// The setup wizard, as Isola's: OmbraSetup.exe unpacks Ombra to a temporary folder and runs it with
/// --setup-wizard, so the wizard is drawn by Ombra's own renderer and looks like its window. Pages: what this
/// computer has (Windows, and each display with how it'll be dimmed), the options, the install with a line per
/// step, and done. Already installed, it offers an update, a repair or an uninstall instead. Ombra itself is
/// installed by the setup program it came from (/silent /nolaunch), so there's one install path for the wizard,
/// updates and silent installs alike.
///
/// Exit codes: 0 installed (or uninstalled), 2 closed first, 1 failed, 3 the window couldn't be made (the setup
/// then falls back to its plain dialogs).
/// </summary>
public sealed unsafe partial class SetupWizard
{
    nint hwnd;
    GlassCaption caption;
    Surface surface;
    readonly Canvas canvas = new();
    readonly Ux ux = new();
    float scale = 1;
    bool dirty = true, quit, vsyncTaken;
    int page, exitCode = 2;
    readonly string setupExe;
    static SetupWizard current;

    const int PWelcome = 0, POptions = 1, PInstalling = 2, PDone = 3, PMaintain = 4;

    // checks, filled in the background
    volatile bool checksDone;
    bool winOk = true;
    string WindowsName { get { try { return SystemInfo.Windows(); } catch { return Environment.OSVersion.VersionString; } } }
    readonly List<(string name, string how)> screens = new();

    bool optAutostart = true;
    enum Action { Update, Repair, Uninstall }
    Action action = Action.Repair;
    bool wipeData;
    Version installed, latestOnline;
    string onlineUrl, onlineSha, onlineNote = "Checking GitHub…";
    volatile bool onlineDone;
    readonly Version mine = typeof(SetupWizard).Assembly.GetName().Version is { } mv ? new Version(mv.Major, mv.Minor, Math.Max(0, mv.Build)) : new Version(1, 0, 0);
    Version UpdateTo => Choices(installed, mine, latestOnline).updateTo;
    bool CanUpdate => Choices(installed, mine, latestOnline).update;
    bool CanRepair => Choices(installed, mine, latestOnline).repair;

    /// <summary>
    /// What the wizard offers over an installed Ombra: an update to the newer of this setup and GitHub's newest,
    /// if either is newer; a repair with this setup's version unless that would go backwards.
    /// </summary>
    internal static (bool update, Version updateTo, bool repair) Choices(Version installed, Version mine, Version online)
    {
        var to = online != null && online > mine ? online : mine;
        return (installed != null && to > installed, to, installed != null && mine >= installed);
    }

    /// <summary>When GitHub's newest can't be downloaded: this setup's own version, for a first install or over an older one.</summary>
    internal static bool StandsIn(Version installed, Version mine) => installed == null || mine > installed;

    readonly List<SetupStep> steps = new();
    volatile bool installing, finished, anyFailed, uninstalled;
    readonly string installedExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ombra", "Ombra.exe");

    SetupWizard(string setup) { setupExe = setup; }

    [LibraryImport("dwmapi.dll")] private static partial int DwmExtendFrameIntoClientArea(nint h, int* margins);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetLayeredWindowAttributes(nint h, uint key, byte alpha, uint flags);

    public static int Run(string[] args)
    {
        int i = Array.IndexOf(args, "--setup");
        string setup = i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        if (setup == null || !File.Exists(setup)) { Log.E("wizard", "no setup program given"); return 3; }
        try
        {
            // what's started from here (Ombra on "Open", the setup) inherits the working folder; the wizard's own
            // temporary folder would stay locked and never be cleaned up
            try { Directory.SetCurrentDirectory(Path.GetTempPath()); } catch { }
            Gfx.Init();
            var w = current = new SetupWizard(setup);
            if (!w.Create()) return 3;
            return w.Loop();
        }
        catch (Exception ex) { Log.Crash("wizard", ex); return 3; }
    }

    bool escDown;

    bool Create()
    {
        nint inst = Win32.GetModuleHandleW(null);
        string ico = Path.Combine(AppContext.BaseDirectory, "assets", "ombra.ico");
        fixed (char* name = "Ombra.Setup")
        {
            var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &Proc, hInstance = inst, lpszClassName = name, hCursor = Win32.LoadCursorW(0, Win32.IDC_ARROW) };
            // at the screen's scale, so the taskbar and Alt+Tab get the .ico's own picture for their size, not a stretched one
            uint sdpi = Win32.GetDpiForSystem();
            int big = Win32.GetSystemMetricsForDpi(11 /*SM_CXICON*/, sdpi), small = Win32.GetSystemMetricsForDpi(49 /*SM_CXSMICON*/, sdpi);
            wc.hIcon = Win32.LoadImageW(0, ico, 1, big, big, 0x10); wc.hIconSm = Win32.LoadImageW(0, ico, 1, small, small, 0x10);
            Win32.RegisterClassExW(&wc);
        }
        // on the screen with the pointer, at its scale
        Win32.GetCursorPos(out var pt);
        nint mon = Win32.MonitorFromPoint(pt, 2);
        Win32.GetDpiForMonitor(mon, 0, out uint dpi, out _);
        scale = Math.Max(1, dpi / 96f);
        var wa = Win32.MonitorRect(mon, true);
        int w = (int)(720 * scale), h = (int)(560 * scale);
        hwnd = Win32.CreateWindowExW(Win32.WS_EX_NOREDIRECTIONBITMAP | Win32.WS_EX_APPWINDOW, "Ombra.Setup", "Ombra Setup",
            // a caption and a minimize box, but no system menu: with one, Windows drew its own three caption buttons
            // under the two drawn here, and its minimize showed through beside them
            0x00C00000 /*WS_CAPTION*/ | 0x00020000 /*WS_MINIMIZEBOX*/, wa.Left + (wa.Width - w) / 2, wa.Top + (wa.Height - h) / 2, w, h, 0, 0, inst, 0);
        if (hwnd == 0) return false;
        // the same glass as Ombra's window: acrylic, 254 of 255 opaque so a browser behind keeps drawing
        Win32.SetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE, Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE) | (nint)Win32.WS_EX_LAYERED);
        SetLayeredWindowAttributes(hwnd, 0, 254, 2 /*LWA_ALPHA*/);
        int dark = 1, acrylic = 3, round = 2;
        Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_USE_IMMERSIVE_DARK_MODE, &dark, 4);
        Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_SYSTEMBACKDROP_TYPE, &acrylic, 4);
        Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, &round, 4);
        int* margins = stackalloc int[4] { -1, -1, -1, -1 };
        DwmExtendFrameIntoClientArea(hwnd, margins);
        caption = new GlassCaption(hwnd, () => scale, () => dirty = true, "Ombra Setup", canMaximize: false);
        caption.Apply();
        Win32.GetClientRect(hwnd, out var rc);
        surface = new Surface(hwnd, rc.Width, rc.Height) { Dpi = 96 * scale };
        ux.RequestFrame = () => dirty = true;
        ux.Now = () => Ui.Clock.Now;
        if (Environment.GetEnvironmentVariable("OMBRA_ZONES") is { Length: > 0 } zones)
        {
            ux.DumpFile = zones;
            ux.Origin = () => { var p = new POINT(0, 0); Win32.ClientToScreen(hwnd, ref p); return (p.X, p.Y + (int)(GlassCaption.H * scale), scale); };
        }
        Ui.Init(hwnd);
        Win32.ShowWindow(hwnd, Win32.SW_SHOWNORMAL);
        Win32.SetForegroundWindow(hwnd);
        Task.Run(Check);
        Log.I("wizard", "setup wizard opened");
        return true;
    }

    void Check()
    {
        try
        {
            winOk = SetupChecks.WindowsSupported(Environment.OSVersion.Version);
            installed = SetupChecks.InstalledVersion(installedExe);
            if (installed != null) { action = CanUpdate ? Action.Update : Action.Repair; Task.Run(CheckOnline); }
            // each display, and how Ombra will dim it
            var sys = new Engine.RealSystem();
            foreach (var d in sys.Displays())
            {
                var b = sys.Brightness(d);
                string how = b == null ? "No brightness control: dims with a dark overlay" : b.Kind == "DDC/CI" ? "Brightness control (DDC/CI)" : "Brightness control";
                (b as IDisposable)?.Dispose();
                lock (screens) screens.Add((d.Name, how));
            }
            Log.I("wizard", $"checks: windows={winOk} installed={installed?.ToString() ?? "no"} displays={screens.Count}");
        }
        catch (Exception ex) { Log.E("wizard", "checks failed", ex); }
        checksDone = true;
        Ui.Post(() => dirty = true);
    }

    void CheckOnline()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Ombra-Setup/1.0");
            var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Services.Updater.Repo}/releases?per_page=30");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = http.Send(req);
            if (!resp.IsSuccessStatusCode) { onlineNote = $"GitHub said {(int)resp.StatusCode}: couldn't look for a newer release"; return; }
            var best = Services.Updater.Latest(System.Text.Json.Nodes.JsonNode.Parse(new StreamReader(resp.Content.ReadAsStream()).ReadToEnd()) as System.Text.Json.Nodes.JsonArray);
            if (best is { } b) { latestOnline = new Version(b.ver.Major, b.ver.Minor, Math.Max(0, b.ver.Build)); onlineUrl = b.assetUrl; onlineSha = b.sha; }
            onlineNote = latestOnline == null ? "No releases found" : $"Newest on GitHub: {Services.Updater.Short(latestOnline)}";
            if (CanUpdate && action == Action.Repair) action = Action.Update;
        }
        catch (Exception ex) { onlineNote = "Couldn't reach GitHub: " + ex.Message; }
        finally { onlineDone = true; Ui.Post(() => dirty = true); }
    }

    int Loop()
    {
        double lastStep = Ui.Clock.Now;
        while (!quit)
        {
            while (Win32.PeekMessageW(out var msg, 0, 0, 0, Win32.PM_REMOVE))
            {
                if (msg.message == Win32.WM_QUIT) { quit = true; break; }
                Win32.TranslateMessage(msg); Win32.DispatchMessageW(msg);
            }
            if (quit) break;
            Ui.Drain(); Ui.RunTimers();
            double now = Ui.Clock.Now;
            bool spin = !checksDone || installing;
            if (dirty || ux.Step(0) || spin)
            {
                // the wait below may already have taken this frame's signal: then it isn't waited for twice (that
                // skipped the frame, nothing was presented, the signal never came again and the window froze)
                if (surface.FrameWaitHandle == 0 || vsyncTaken || Win32.WaitForSingleObject(surface.FrameWaitHandle, 0) == 0)
                {
                    vsyncTaken = false;
                    ux.Step(Math.Clamp(now - lastStep, 0, 0.05)); lastStep = now; dirty = false;
                    var ctx = surface.Begin(); canvas.Begin(ctx);
                    try { Render(); } catch (Exception ex) { Log.E("wizard", "render failed", ex); }
                    surface.End();
                }
            }
            else lastStep = now;
            // While anything moves (a page sliding, a spinner, a hover fading) the next frame waits for the screen's
            // refresh, not for a timer: a page sliding on its own used to sleep 200 ms between frames, five frames a
            // second, so every page change looked slow and choppy.
            bool moving = dirty || spin || ux.Step(0);
            if (Surface.WaitForFrame(moving ? surface : null, moving ? 20u : 200u)) vsyncTaken = true;
        }
        Log.I("wizard", "setup wizard closed: " + exitCode);
        Log.Flush();
        return exitCode;
    }

    [UnmanagedCallersOnly]
    static nint Proc(nint h, uint m, nint w, nint l)
    {
        try { if (current != null && current.hwnd == h) { var r = current.Handle(m, w, l); if (r.HasValue) return r.Value; } }
        catch (Exception ex) { Log.E("wizard", $"message 0x{m:X}", ex); }
        return Win32.DefWindowProcW(h, m, w, l);
    }

    nint? Handle(uint m, nint w, nint l)
    {
        float X() => Win32.LoWord(l) / scale;
        float Y() => Win32.HiWord(l) / scale - GlassCaption.H;   // the page sits below the title bar
        if (caption?.Handle(m, w, l) is nint byCaption) return byCaption;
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
            case Win32.WM_LBUTTONUP: ux.Up(X(), Y()); Win32.ReleaseCapture(); dirty = true; return 0;
            case Win32.WM_CAPTURECHANGED: ux.CancelPress(); dirty = true; return 0;
            // Esc closes the setup when it's let go, not pressed: closed on the press, the release went to the
            // window behind
            case Win32.WM_KEYDOWN when w == 0x1B: escDown = !installing; return 0;
            case Win32.WM_KEYUP when w == 0x1B:
                if (escDown && !installing) Win32.PostMessageW(hwnd, Win32.WM_CLOSE, 0, 0);
                escDown = false; return 0;
            case Win32.WM_CLOSE:
                if (installing) return 0;            // never half-way: the install finishes first
                Close(); return 0;
            case Win32.WM_DESTROY: quit = true; Win32.PostQuitMessage(0); return 0;
        }
        return null;
    }

    /// <summary>Closing after an install: Ombra starts quietly in the tray (Open starts it with its window).</summary>
    void Close()
    {
        if (finished && !uninstalled && exitCode == 0 && File.Exists(installedExe)) Start("--autostart");
        Win32.DestroyWindow(hwnd);
    }

    void Start(string args)
    {
        try { Process.Start(new ProcessStartInfo(installedExe, args) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(installedExe) }); }
        catch (Exception ex) { Log.W("wizard", "couldn't start Ombra: " + ex.Message); }
    }

    // ======================================================================
    // drawing
    // ======================================================================

    static readonly Color4 Blue = Col.Hex(0x0a84ff), Green = Col.Hex(0x68ca80), Amber = Col.Hex(0xe1a447), Red = Col.Hex(0xff6b5e);
    int[] Order => installed != null && action == Action.Uninstall ? new[] { PWelcome, PMaintain, PInstalling, PDone }
                 : installed != null ? new[] { PWelcome, PMaintain, POptions, PInstalling, PDone }
                 : new[] { PWelcome, POptions, PInstalling, PDone };

    void Render()
    {
        var c = canvas;
        ux.BeginFrame(c);
        Win32.GetClientRect(hwnd, out var rc);
        float W = rc.Width / scale, H = rc.Height / scale - GlassCaption.H;
        // one tint from top to bottom, the title bar's included
        c.Fill(new Box(0, 0, W, H + GlassCaption.H), Col.Hex(0x18181c, 0.80f));
        caption.Draw(c, ux, W);
        c.Transform = Matrix3x2.CreateTranslation(0, GlassCaption.H) * c.Transform;
        // Ombra's icon at the top: what is being installed
        GlassCaption.DrawIcon(c, new Box(W / 2 - 16, 18, 32, 32), scale);
        // where we are
        var order = Order; int at = Math.Max(0, Array.IndexOf(order, page));
        float dx = W / 2 - (order.Length - 1) * 9;
        for (int i = 0; i < order.Length; i++)
            c.Circle(dx + i * 18, 70, i == at ? 3.5f : 2.5f, Col.White.A(i == at ? 0.9f : i < at ? 0.5f : 0.2f));

        var area = new Box(48, 92, W - 96, H - 92 - 76);
        // a step forward slides the new page in from the right, a step back from the left
        if (page != shownPage) { slideFrom = SlideDir(order, shownPage, page); shownPage = page; ux.Forget("wiz:slide"); }
        float slide = ux.AnimFrom("wiz:slide", slideFrom, 0, new SpringSpec(0.26, 1.0));   // settles in about 300 ms
        bool sliding = Math.Abs(slide) > 0.002f;
        if (sliding) { area = new Box(area.X + slide * 56, area.Y, area.W, area.H); c.Push(null, 1 - Math.Min(1, Math.Abs(slide)) * 0.7f); }
        switch (page)
        {
            case PWelcome: Welcome(c, area); break;
            case POptions: Options(c, area); break;
            case PInstalling: Installing(c, area); break;
            case PDone: Done(c, area); break;
            case PMaintain: Maintain(c, area); break;
        }
        if (sliding) c.Pop();
        Buttons(c, W, H);
        ux.EndFrame();
    }

    int shownPage = -1; float slideFrom;

    /// <summary>1 when <paramref name="to"/> comes after <paramref name="from"/> in the flow, -1 before, 0 for the first page.</summary>
    internal static int SlideDir(int[] order, int from, int to)
    {
        if (from < 0 || from == to) return 0;
        return Math.Sign(Array.IndexOf(order, to) - Array.IndexOf(order, from));
    }

    void Title(Canvas c, Box a, string title, string sub)
    {
        c.Text(title, new Box(a.X, a.Y, a.W, 34), 24, Col.White, FontWeight.SemiBold);
        if (sub != null) c.Text(sub, new Box(a.X, a.Y + 36, a.W, 40), 12.5f, Col.White.A(0.6f), FontWeight.Normal, HAlign.Left, VAlign.Top, true);
    }

    // one line of a checklist: a state mark, a title and what it means
    void Line(Canvas c, float x, float y, float w, StepState st, string title, string detail, Color4? mark = null)
    {
        var row = new Box(x, y, w, 46);
        c.Fill(row, Col.White.A(0.05f), 8);
        float mx = row.X + 22, my = row.CY;
        switch (st)
        {
            case StepState.Running: Paint.Spinner(c, mx, my, 14, Col.White.A(0.8f), Ui.Clock.Now); break;
            case StepState.Done: c.Circle(mx, my, 9, (mark ?? Green).A(0.95f)); c.DrawnCheck(mx, my, 14, 1, Col.Black, 1.8f); break;
            case StepState.Failed: c.Circle(mx, my, 9, (mark ?? Red).A(0.95f)); c.Text("!", Box.Centered(mx, my, 18, 18), 12, Col.Black, FontWeight.Bold, HAlign.Center); break;
            case StepState.Skipped: c.Circle(mx, my, 9, Col.White.A(0.18f)); c.Fill(Box.Centered(mx, my, 8, 2), Col.White.A(0.7f), 1); break;
            default: c.Ring(mx, my, 8, Col.White.A(0.25f), 1.5f); break;
        }
        c.Text(title, new Box(row.X + 44, row.Y + 6, row.W - 60, 18), 13, Col.White.A(0.95f), FontWeight.Medium);
        c.Text(detail ?? "", new Box(row.X + 44, row.Y + 24, row.W - 60, 16), 11.5f, Col.White.A(0.5f), FontWeight.Normal);
    }

    void Welcome(Canvas c, Box a)
    {
        Title(c, a, installed != null ? "Ombra " + Services.Updater.Short(mine) : "Install Ombra " + Services.Updater.Short(mine),
            installed != null ? $"Version {Services.Updater.Short(installed)} is installed. Here's what Ombra finds on this computer:"
                              : "It dims your displays when you step away. For your account only. Here's what it finds:");
        float y = a.Y + 74, w = a.W;
        if (!checksDone)
        {
            for (int i = 0; i < 3; i++) { Paint.Skeleton(c, new Box(a.X, y, w, 46), 8, Ui.Clock.Now); y += 52; }
            return;
        }
        Line(c, a.X, y, w, winOk ? StepState.Done : StepState.Failed, "Windows", winOk ? WindowsName : "Needs Windows 10 version 2004 or later"); y += 52;
        List<(string name, string how)> list;
        lock (screens) list = screens.ToList();
        if (list.Count == 0) { Line(c, a.X, y, w, StepState.Skipped, "Displays", "None found right now: Ombra looks again when one is connected"); return; }
        foreach (var (name, how) in list.Take(4)) { Line(c, a.X, y, w, StepState.Done, name, how); y += 52; }
    }

    void Maintain(Canvas c, Box a)
    {
        Title(c, a, $"Version {Services.Updater.Short(installed)} is installed", onlineDone ? onlineNote : "Checking GitHub for a newer release…");
        float y = a.Y + 80;
        Choice(c, a, ref y, Action.Update, CanUpdate ? $"Update to {Services.Updater.Short(UpdateTo)}" : "Update",
            CanUpdate ? (UpdateTo > mine ? "Downloads it from GitHub, checks it, then installs it. Settings kept" : "Installs this version. Settings kept")
                      : onlineDone ? "You have the newest version" : "Looking for a newer version…", CanUpdate);
        Choice(c, a, ref y, Action.Repair, $"Repair or reinstall {Services.Updater.Short(mine)}",
            CanRepair ? "Puts the program files back as new. Settings kept" : $"This setup is older than the installed {Services.Updater.Short(installed)}", CanRepair);
        Choice(c, a, ref y, Action.Uninstall, "Uninstall", "Puts every display back to its brightness, then removes Ombra", true);
        if (action == Action.Uninstall)
        {
            var row = new Box(a.X + 28, y, a.W - 28, 50);
            c.Fill(row, Col.White.A(0.04f), 8);
            c.Text("Also remove my settings", new Box(row.X + 16, row.Y, row.W - 100, row.H), 13, Col.White.A(0.9f), FontWeight.Medium);
            ux.Switch("o:wipe", row.Right - 56, row.CY, wipeData, () => { wipeData = !wipeData; dirty = true; }, Red);
        }
    }

    // a selectable row (one of three); one that doesn't apply is greyed out
    void Choice(Canvas c, Box a, ref float y, Action act, string title, string sub, bool enabled)
    {
        var row = new Box(a.X, y, a.W, 62);
        bool sel = action == act && enabled;
        c.Fill(row, Col.White.A(!enabled ? 0.03f : sel ? 0.11f : 0.055f), 8);
        if (sel) c.Stroke(row, Blue.A(0.8f), 8, 1.5f);
        float alpha = enabled ? 1 : 0.4f;
        float rx = row.X + 24;
        c.Ring(rx, row.CY, 8, Col.White.A((sel ? 0.9f : 0.35f) * alpha), 1.5f);
        if (sel) c.Circle(rx, row.CY, 4.5f, Blue);
        c.Text(title, new Box(row.X + 46, row.Y + 11, row.W - 60, 20), 13.5f, Col.White.A(0.95f * alpha), FontWeight.Medium);
        c.Text(sub, new Box(row.X + 46, row.Y + 32, row.W - 60, 18), 11.5f, Col.White.A(0.5f * alpha), FontWeight.Normal);
        if (enabled) ux.Add("c:" + act, row, () => { action = act; dirty = true; }, 8);
        y += 68;
    }

    void Options(Canvas c, Box a)
    {
        Title(c, a, "Options", "Everything else is in Ombra's window, any time.");
        float y = a.Y + 80;
        var row = new Box(a.X, y, a.W, 62);
        c.Fill(row, Col.White.A(0.055f), 8);
        c.Text("Start with Windows", new Box(row.X + 20, row.Y + 11, row.W - 130, 20), 13.5f, Col.White.A(0.95f), FontWeight.Medium);
        c.Text("Ombra waits in the tray, by the clock, from the moment you sign in", new Box(row.X + 20, row.Y + 32, row.W - 130, 18), 11.5f, Col.White.A(0.5f), FontWeight.Normal);
        ux.Switch("o:auto", row.Right - 60, row.CY, optAutostart, () => { optAutostart = !optAutostart; dirty = true; }, Blue);
        y += 74;
        // the privacy policy, before anything is installed
        var p = new Box(a.X, y, a.W, 62);
        c.Icon(Glyph.Shield, p.X + 14, p.CY, 15, Col.White.A(0.55f));
        c.Text("Your privacy", new Box(p.X + 38, p.Y + 11, p.W - 190, 20), 13.5f, Col.White.A(0.9f), FontWeight.Medium);
        c.Text("No account or tracking. It only asks GitHub for updates.", new Box(p.X + 38, p.Y + 32, p.W - 190, 18), 11.5f, Col.White.A(0.5f), FontWeight.Normal);
        ux.Pill("privacy", new Box(p.Right - 150, p.CY - 14, 136, 28), "Privacy policy", () => Win32.ShellExecute(PrivacyUrl), Col.White);
    }

    public const string PrivacyUrl = "https://github.com/Scriptily/ombra-dimmer/blob/main/PRIVACY.md";

    void Installing(Canvas c, Box a)
    {
        string doing = uninstalled ? "Uninstalling" : installed == null ? "Installing" : action == Action.Update ? "Updating" : "Repairing";
        Title(c, a, finished ? (anyFailed ? "Something didn't finish" : uninstalled ? "Removed" : "All set") : doing, finished ? null : "This takes a moment.");
        float y = a.Y + 74;
        lock (steps) foreach (var s in steps) { Line(c, a.X, y, a.W, s.State, s.Title, s.Detail); y += 52; }
    }

    void Done(Canvas c, Box a)
    {
        var (title, sub) = Outcome(uninstalled, anyFailed, installed != null, wipeData);
        Title(c, a, title, sub);
        float y = a.Y + 90;
        lock (steps) foreach (var s in steps) { Line(c, a.X, y, a.W, s.State, s.Title, s.Detail); y += 52; }
    }

    /// <summary>What the last page says. A failed install said "Ombra is installed" and pointed to an icon that wasn't there.</summary>
    internal static (string title, string sub) Outcome(bool uninstalled, bool failed, bool had, bool wiped) => (uninstalled, failed) switch
    {
        (true, true) => ("Ombra wasn't fully removed", "Try again, or remove it from Windows' Settings -> Apps -> Installed apps."),
        (true, false) => ("Ombra was removed", wiped ? "Its program, its start with Windows, its shortcut and your settings are gone." : "Your settings are kept in case you install it again."),
        (false, true) => had ? ("That didn't work", "The Ombra you had should still be there. Run this setup again to retry.") : ("Ombra wasn't installed", "Run this setup again to retry."),
        _ => ("Ombra is ready", "It waits in the tray, by the clock. Click its icon there to open it."),
    };

    void Buttons(Canvas c, float W, float H)
    {
        float y = H - 58, bw = 120;
        var primary = new Box(W - 48 - bw, y, bw, 34);
        var secondary = new Box(primary.X - 12 - bw, y, bw, 34);
        switch (page)
        {
            case PWelcome:
                if (!checksDone) { c.Fill(primary, Col.White.A(0.08f), 17); Paint.Spinner(c, primary.CX, primary.CY, 14, Col.White.A(0.8f), Ui.Clock.Now); }
                else if (winOk || installed != null) Primary(primary, "Next", () => { page = installed != null ? PMaintain : POptions; dirty = true; });
                ux.Pill("cancel", secondary, "Cancel", () => Win32.DestroyWindow(hwnd), Col.White);
                break;
            case PMaintain:
                if (action == Action.Uninstall) Primary(primary, "Uninstall", StartUninstall, Red);
                else if ((action == Action.Update && CanUpdate) || (action == Action.Repair && CanRepair)) Primary(primary, "Next", () => { page = POptions; dirty = true; });
                ux.Pill("back", secondary, "Back", () => { page = PWelcome; dirty = true; }, Col.White);
                break;
            case POptions:
                Primary(primary, installed == null ? "Install" : action == Action.Update ? "Update" : "Repair", StartInstall);
                ux.Pill("back", secondary, "Back", () => { page = installed != null ? PMaintain : PWelcome; dirty = true; }, Col.White);
                break;
            case PInstalling:
                if (finished) Primary(primary, "Next", () => { page = PDone; dirty = true; });
                else { c.Fill(primary, Col.White.A(0.08f), 17); Paint.Spinner(c, primary.CX, primary.CY, 14, Col.White.A(0.8f), Ui.Clock.Now); }
                break;
            case PDone:
                if (exitCode == 0 && !uninstalled) Primary(primary, "Open", () => { Start(""); Win32.DestroyWindow(hwnd); });
                ux.Pill("close", secondary, "Close", Close, Col.White);
                break;
        }
    }

    void Primary(Box b, string label, System.Action click, Color4? tint = null)
    {
        ux.Add("p:" + label, b, click, 17);
        float h = ux.HoverT("p:" + label), p = ux.PressT("p:" + label);
        var bb = b.Scale(1 - 0.03f * p);
        canvas.Fill(bb, Col.Mix(tint ?? Blue, Col.White, 0.12f * h), 17);
        canvas.Text(label, bb, 13, Col.White, FontWeight.SemiBold, HAlign.Center);
    }

    // ======================================================================
    // installing
    // ======================================================================

    SetupStep Add(string title, string detail = "Waiting")
    {
        var s = new SetupStep { Title = title, Detail = detail };
        lock (steps) steps.Add(s);
        return s;
    }

    void Set(SetupStep s, StepState st, string detail) { s.State = st; s.Detail = detail; Ui.Post(() => dirty = true); }

    void StartUninstall()
    {
        page = PInstalling; installing = true; uninstalled = true; dirty = true;
        var st = Add("Ombra", "Removing");
        Task.Run(() =>
        {
            try
            {
                Set(st, StepState.Running, "Putting the displays back and removing its files");
                string setup = Path.Combine(Path.GetDirectoryName(installedExe)!, "OmbraSetup.exe");
                if (!File.Exists(setup)) setup = setupExe;
                var (code, _) = SetupChecks.Run(setup, "/uninstall /silent" + (wipeData ? " /wipe" : ""), 2 * 60 * 1000);
                if (code == 0) { Set(st, StepState.Done, wipeData ? "Removed, with your settings" : "Removed; your settings kept"); exitCode = 0; }
                else { Set(st, StepState.Failed, "Uninstall failed (" + code + "); details in setup.log"); exitCode = 1; anyFailed = true; }
            }
            catch (Exception ex) { Log.E("wizard", "uninstall failed", ex); anyFailed = true; exitCode = 1; }
            installing = false; finished = true;
            Ui.Post(() => dirty = true);
        });
    }

    void StartInstall()
    {
        page = PInstalling; installing = true; dirty = true;
        var app = Add("Ombra");
        Task.Run(() =>
        {
            try
            {
                string runSetup = setupExe;
                if (installed != null && action == Action.Update && latestOnline != null && latestOnline > mine)
                {
                    Set(app, StepState.Running, $"Downloading {Services.Updater.Short(latestOnline)} from GitHub");
                    var (file, err) = SetupChecks.DownloadVerified(onlineUrl, onlineSha, latestOnline);
                    if (file != null) runSetup = file;
                    // this setup's own version instead, unless that's older than what's here: that took Ombra back a version
                    else if (StandsIn(installed, mine)) Set(app, StepState.Running, "Download failed (" + err + "); installing this version instead");
                    else
                    {
                        Log.W("wizard", "update download failed: " + err);
                        Set(app, StepState.Failed, "Download failed: " + err); exitCode = 1; anyFailed = true;
                        return;
                    }
                }
                Set(app, StepState.Running, "Copying files");
                var (code, _) = SetupChecks.Run(runSetup, "/silent /nolaunch" + (optAutostart ? "" : " /noautostart"), 5 * 60 * 1000);
                if (code == 0) { Set(app, StepState.Done, optAutostart ? "Installed; starts when you sign in" : "Installed"); exitCode = 0; }
                else { Set(app, StepState.Failed, "Setup failed (" + code + "); details in setup.log"); exitCode = 1; anyFailed = true; }
            }
            catch (Exception ex) { Log.E("wizard", "install failed", ex); anyFailed = true; if (exitCode != 0) exitCode = 1; }
            finally { installing = false; finished = true; Ui.Post(() => dirty = true); }
        });
    }
}
