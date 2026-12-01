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
    bool added;
    string shownIcon, shownTip;
    readonly Dictionary<string, nint> icons = new();
    const uint NIN_SELECT = 0x400, NIN_KEYSELECT = 0x401, NOTIFYICON_VERSION_4 = 4;
    const int CmdOpen = 1, CmdDim = 2, CmdPause30 = 3, CmdPause60 = 4, CmdPauseOn = 5, CmdResume = 6, CmdQuit = 9;

    public Tray(App a, nint window) { app = a; hwnd = window; }

    NOTIFYICONDATAW Data()
    {
        var d = new NOTIFYICONDATAW { cbSize = (uint)sizeof(NOTIFYICONDATAW), hWnd = hwnd, uID = 1, uCallbackMessage = App.WM_TRAY };
        return d;
    }

    nint Icon(string state)
    {
        if (icons.TryGetValue(state, out var h)) return h;
        string file = Path.Combine(AppContext.BaseDirectory, "assets", $"tray-{state}.ico");
        int size = Win32.GetSystemMetrics(49 /*SM_CXSMICON*/);
        h = Win32.LoadImageW(0, file, 1, size, size, 0x10 /*LR_LOADFROMFILE*/);
        if (h == 0) h = Win32.LoadImageW(0, Path.Combine(AppContext.BaseDirectory, "assets", "ombra.ico"), 1, size, size, 0x10);
        return icons[state] = h;
    }

    public void Add()
    {
        var d = Data();
        var (icon, tip) = State();
        d.uFlags = Win32.NIF_MESSAGE | Win32.NIF_ICON | Win32.NIF_TIP | Win32.NIF_SHOWTIP;
        d.hIcon = Icon(icon);
        Tip(ref d, tip);
        // after Explorer restarts the old icon is gone; adding again over one that exists fails, so modify then
        added = Win32.Shell_NotifyIconW(Win32.NIM_ADD, &d) || Win32.Shell_NotifyIconW(Win32.NIM_MODIFY, &d);
        d.uVersion = NOTIFYICON_VERSION_4;
        Win32.Shell_NotifyIconW(Win32.NIM_SETVERSION, &d);
        shownIcon = icon; shownTip = tip;
        if (!added) Log.W("tray", "couldn't add the tray icon");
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
        Win32.Shell_NotifyIconW(Win32.NIM_MODIFY, &d);
        shownIcon = icon; shownTip = tip;
    }

    public void Remove()
    {
        if (!added) return;
        var d = Data();
        Win32.Shell_NotifyIconW(Win32.NIM_DELETE, &d);
        added = false;
    }

    public void Message(nint w, nint l)
    {
        uint ev = (uint)(l & 0xFFFF);
        switch (ev)
        {
            case NIN_SELECT: case NIN_KEYSELECT: app.OpenSettings(); break;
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
        int cmd = Win32.TrackPopupMenuEx(m, 0x100 /*TPM_RETURNCMD*/ | 0x80 /*TPM_NONOTIFY*/ | 0x20 /*TPM_BOTTOMALIGN*/ | 0x2 /*TPM_RIGHTBUTTON*/, x, y, hwnd, 0);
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
