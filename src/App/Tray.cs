using Ombra.Engine;
using Ombra.Native;

namespace Ombra.App;

/// <summary>
/// The icon by the clock: click to open Ombra, right-click for the quick actions. It shows the state at a
/// glance (awake, dimmed, paused) and says it in the tooltip.
/// </summary>
public sealed unsafe class Tray
{
    readonly App app;
    readonly nint hwnd;
    bool added, tried;
    long retryTimer; int retries;
    /// <summary>Shell_NotifyIcon (the tests stand in for the taskbar here).</summary>
    internal delegate bool Notifier(uint message, ref NOTIFYICONDATAW data);
    internal Notifier Shell = (uint m, ref NOTIFYICONDATAW d) => { fixed (NOTIFYICONDATAW* p = &d) return Win32.Shell_NotifyIconW(m, p); };
    string shownIcon, shownTip;
    readonly Dictionary<string, nint> icons = new();
    const uint NIN_SELECT = 0x400, NIN_KEYSELECT = 0x401, NIN_BALLOONTIMEOUT = 0x404, NIN_BALLOONUSERCLICK = 0x405, NOTIFYICON_VERSION_4 = 4;
    const int CmdOpen = 1, CmdDim = 2, CmdPause30 = 3, CmdPause60 = 4, CmdPauseOn = 5, CmdResume = 6, CmdQuit = 9;

    public Tray(App a, nint window) { app = a; hwnd = window; }

    NOTIFYICONDATAW Data()
    {
        var d = new NOTIFYICONDATAW { cbSize = (uint)sizeof(NOTIFYICONDATAW), hWnd = hwnd, uID = 1, uCallbackMessage = App.WM_TRAY };
        return d;
    }

    int size;

    nint Icon(string state)
    {
        if (size == 0) size = TraySize(PrimaryDpi());
        if (icons.TryGetValue(state, out var h)) return h;
        return icons[state] = Load(state, size);
    }

    /// <summary>The tray draws its icons at the small-icon size of the primary screen's scale (16 px at 100%, 28 at
    /// 175%, 32 at 200%). Loaded at the size of the scale Ombra started at, Windows stretched it after a change.</summary>
    internal static int TraySize(uint dpi) => Win32.GetSystemMetricsForDpi(49 /*SM_CXSMICON*/, dpi);

    static uint PrimaryDpi()
    {
        nint mon = Win32.MonitorFromPoint(default, 1 /*MONITOR_DEFAULTTOPRIMARY*/);
        return mon != 0 && Win32.GetDpiForMonitor(mon, 0, out uint dpi, out _) == 0 ? dpi : Win32.GetDpiForSystem();
    }

    /// <summary>A state's icon at exactly this size, the file's own picture for it (32 px and under are drawn without
    /// the glow, which bleeds into the thin crescent there); the app icon if the file is missing.</summary>
    internal static nint Load(string state, int size, string dir = null)
    {
        dir ??= Path.Combine(AppContext.BaseDirectory, "assets");
        nint h = Win32.LoadImageW(0, Path.Combine(dir, $"tray-{state}.ico"), 1, size, size, 0x10 /*LR_LOADFROMFILE*/);
        return h != 0 ? h : Win32.LoadImageW(0, Path.Combine(dir, "ombra.ico"), 1, size, size, 0x10);
    }

    /// <summary>The screen's scale may have changed: if the tray wants another size now, swap the icon in place.</summary>
    public void Rescale()
    {
        int want = TraySize(PrimaryDpi());
        if (want == size) return;
        var old = icons.Values.ToArray();
        icons.Clear();
        size = want;
        if (added && shownIcon != null)
        {
            var d = Data();
            d.uFlags = Win32.NIF_ICON;
            d.hIcon = Icon(shownIcon);
            Shell(Win32.NIM_MODIFY, ref d);
        }
        foreach (var h in old) if (h != 0) Win32.DestroyIcon(h);
        Log.I("tray", $"icon now {size} px");
    }

    public void Add()
    {
        var d = Data();
        var (icon, tip) = State();
        d.uFlags = Win32.NIF_MESSAGE | Win32.NIF_ICON | Win32.NIF_TIP | Win32.NIF_SHOWTIP;
        d.hIcon = Icon(icon);
        Tip(ref d, tip);
        // after Explorer restarts the old icon is gone; adding again over one that exists fails, so modify then
        tried = true;
        added = Shell(Win32.NIM_ADD, ref d) || Shell(Win32.NIM_MODIFY, ref d);
        shownIcon = icon; shownTip = tip;
        Ui.Cancel(ref retryTimer);
        if (!added)
        {
            // At sign-in the taskbar may not be there yet, or too busy to answer in the few seconds Windows gives it.
            // It announces itself only when it's made (TaskbarCreated), so a busy one left Ombra with no icon at all.
            double wait = Math.Min(30, 2 << Math.Min(retries, 4));
            if (retries++ == 0) Log.W("tray", "couldn't add the tray icon; trying again until the taskbar takes it");
            retryTimer = Ui.After(wait, Add);
            return;
        }
        d.uVersion = NOTIFYICON_VERSION_4;
        Shell(Win32.NIM_SETVERSION, ref d);
        if (retries > 0) Log.I("tray", $"the tray icon is there now, after {retries + 1} tries");
        retries = 0;
        ShowPending();
    }

    static void Tip(ref NOTIFYICONDATAW d, string s)
    {
        s = s.Length > 127 ? s[..127] : s;
        fixed (char* t = d.szTip) { for (int i = 0; i < s.Length; i++) t[i] = s[i]; t[s.Length] = '\0'; }
    }

    (string icon, string tip) State()
    {
        var dm = app.Dimmer;
        if (dm == null) return ("awake", "Ombra");
        if (dm.Paused) return ("paused", "Ombra: paused" + (double.IsFinite(dm.PausedUntil) ? " until " + Clock(dm.PausedUntil) : ""));
        int dimmed = dm.Displays.Count(d => d.Stage != Stage.Awake);
        if (dimmed > 0) return ("dim", dm.Displays.Count == 1 || dimmed == dm.Displays.Count ? "Ombra: dimmed" : $"Ombra: {dimmed} of {dm.Displays.Count} displays dimmed");
        var next = dm.Displays.Where(d => d.DimsIn != null).Select(d => d.DimsIn.Value).DefaultIfEmpty(-1).Min();
        return ("awake", next < 0 ? "Ombra" : "Ombra: dims after " + Duration(app.Cfg.Active(app.Sys.OnBattery == true).DimAfter) + " away");
    }

    /// <summary>The clock time a moment on Ui.Clock falls at ("3:45 PM").</summary>
    public static string Clock(double at) => DateTime.Now.AddSeconds(at - Ui.Clock.Now).ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture);

    public static string Duration(double s)
    {
        if (s < 60) return $"{s:0} seconds";
        if (s < 3600) { double m = s / 60; return m == 1 ? "1 minute" : m % 1 == 0 ? $"{m:0} minutes" : $"{m:0.#} minutes"; }
        double h = s / 3600; return h == 1 ? "1 hour" : $"{h:0.#} hours";
    }

    public void Update()
    {
        if (!added) return;
        var (icon, tip) = State();
        if (icon == shownIcon && tip == shownTip) return;
        var d = Data();
        d.uFlags = Win32.NIF_ICON | Win32.NIF_TIP | Win32.NIF_SHOWTIP;
        d.hIcon = Icon(icon);
        Tip(ref d, tip);
        Shell(Win32.NIM_MODIFY, ref d);
        shownIcon = icon; shownTip = tip;
    }

    string pendingTitle, pendingText; Action pendingClick, balloonClick;

    /// <summary>
    /// A Windows notification from the tray icon (it lands in the notification center like any app's). Waits for the
    /// icon if it isn't in the tray yet: at sign-in the taskbar can come up after Ombra.
    /// </summary>
    public void Notify(string title, string text, Action onClick = null)
    {
        pendingTitle = title; pendingText = text; pendingClick = onClick;
        ShowPending();
    }

    /// <summary>
    /// The size of the app icon's picture a notification goes out with. Windows keeps the icon an app's first
    /// notification came with and heads all of them with it, drawn inverted when it finds it dark: the tray's own small
    /// icons, a dark tile without the glow, came out as a white tile with a blue crescent. The 48 px picture keeps its
    /// glow and shows as it is.
    /// </summary>
    internal const int NotifyFaceSize = 48;

    void ShowPending()
    {
        if (pendingTitle == null || !added) return;
        nint face = Win32.LoadImageW(0, Path.Combine(AppContext.BaseDirectory, "assets", "ombra.ico"), 1, NotifyFaceSize, NotifyFaceSize, 0x10 /*LR_LOADFROMFILE*/);
        if (face != 0) { var f = Data(); f.uFlags = Win32.NIF_ICON; f.hIcon = face; Shell(Win32.NIM_MODIFY, ref f); }
        var d = Balloon(Data(), pendingTitle, pendingText);
        if (Shell(Win32.NIM_MODIFY, ref d))
        {
            Log.I("tray", "notified: " + pendingTitle);
            balloonClick = pendingClick;
            pendingTitle = null; pendingText = null; pendingClick = null;
        }
        else Log.W("tray", "couldn't show the notification: " + pendingTitle);
        if (face == 0) return;
        // the tray's own icon comes back once Windows has drawn the notification (it reads the icon after this returns)
        Ui.After(8, () =>
        {
            if (added && shownIcon != null) { var r = Data(); r.uFlags = Win32.NIF_ICON; r.hIcon = Icon(shownIcon); Shell(Win32.NIM_MODIFY, ref r); }
            Win32.DestroyIcon(face);
        });
    }

    /// <summary>
    /// The tray icon's data, made into a plain notification: Windows heads it with the tray icon and Ombra's name.
    /// No large icon of its own: it only repeated the header's, and Windows draws the notification after this call
    /// returns, so an icon freed straight away left an empty space and garbled the header.
    /// </summary>
    internal static NOTIFYICONDATAW Balloon(NOTIFYICONDATAW d, string title, string text)
    {
        d.uFlags |= Win32.NIF_INFO;
        title = title.Length > 63 ? title[..63] : title;
        text = text.Length > 255 ? text[..255] : text;
        for (int i = 0; i < title.Length; i++) d.szInfoTitle[i] = title[i];
        d.szInfoTitle[title.Length] = '\0';
        for (int i = 0; i < text.Length; i++) d.szInfo[i] = text[i];
        d.szInfo[text.Length] = '\0';
        d.dwInfoFlags = Win32.NIIF_RESPECT_QUIET_TIME;
        d.hBalloonIcon = 0;
        return d;
    }

    public void Remove()
    {
        Ui.Cancel(ref retryTimer);
        // one the taskbar was too slow to confirm may be there all the same
        if (!tried) return;
        var d = Data();
        Shell(Win32.NIM_DELETE, ref d);
        added = tried = false;
    }

    public void Message(nint w, nint l)
    {
        uint ev = (uint)(l & 0xFFFF);
        switch (ev)
        {
            case NIN_SELECT: case NIN_KEYSELECT: app.OpenSettings(); break;
            case NIN_BALLOONUSERCLICK: { var click = balloonClick; balloonClick = null; click?.Invoke(); break; }
            case NIN_BALLOONTIMEOUT: balloonClick = null; break;
            case Win32.WM_CONTEXTMENU: Menu(Win32.LoWord(w), Win32.HiWord(w)); break;
        }
    }

    void Menu(int x, int y)
    {
        nint m = Win32.CreatePopupMenu();
        const uint STRING = 0, SEPARATOR = 0x800, GRAYED = 0x1, DEFAULT_ = 0x1000;
        var dm = app.Dimmer;
        Win32.AppendMenuW(m, STRING | DEFAULT_, CmdOpen, "Open Ombra");
        Win32.AppendMenuW(m, SEPARATOR, 0, null);
        Win32.AppendMenuW(m, STRING, CmdDim, "Dim now");
        if (dm.Paused)
        {
            Win32.AppendMenuW(m, STRING | GRAYED, 0, double.IsFinite(dm.PausedUntil) ? "Paused until " + Clock(dm.PausedUntil) : "Paused");
            Win32.AppendMenuW(m, STRING, CmdResume, "Resume");
        }
        else
        {
            Win32.AppendMenuW(m, STRING, CmdPause30, "Pause for 30 minutes");
            Win32.AppendMenuW(m, STRING, CmdPause60, "Pause for 1 hour");
            Win32.AppendMenuW(m, STRING, CmdPauseOn, "Pause until I resume");
        }
        Win32.AppendMenuW(m, SEPARATOR, 0, null);
        Win32.AppendMenuW(m, STRING, CmdQuit, "Quit Ombra");
        // the menu closes when it loses focus only if its owner is in the foreground
        Win32.SetForegroundWindow(hwnd);
        Pulse.Begin(this, app.Pump);
        int cmd;
        try { cmd = Win32.TrackPopupMenuEx(m, 0x100 /*TPM_RETURNCMD*/ | 0x80 /*TPM_NONOTIFY*/ | 0x20 /*TPM_BOTTOMALIGN*/ | 0x2 /*TPM_RIGHTBUTTON*/, x, y, hwnd, 0); }
        finally { Pulse.End(this); }
        Win32.DestroyMenu(m);
        switch (cmd)
        {
            case CmdOpen: app.OpenSettings(); break;
            case CmdDim: dm.DimNow(); break;
            case CmdPause30: dm.Pause(30 * 60); break;
            case CmdPause60: dm.Pause(60 * 60); break;
            case CmdPauseOn: dm.Pause(double.PositiveInfinity); break;
            case CmdResume: dm.Resume(); break;
            case CmdQuit: app.Quit("tray menu"); break;
        }
        Update();
    }
}
