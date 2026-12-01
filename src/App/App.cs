using System.Runtime.InteropServices;
using Ombra.Engine;
using Ombra.Native;
using Ombra.Services;

namespace Ombra.App;

/// <summary>
/// The running app: a hidden window that hears what Windows announces (lock, sleep, sign-out, displays
/// coming and going, a key pressed), the tray icon, the dimmer, the updater, and the settings window when
/// it's open. Everything runs on this one thread; slow hardware calls have threads of their own.
/// </summary>
public sealed unsafe partial class App
{
    public const string MainClass = "Ombra.Main";
    public const uint WM_SHOW_EXISTING = Win32.WM_APP + 2, WM_TRAY = Win32.WM_APP + 3;
    /// <summary>The setup asks a running copy to close with this before it replaces the files.</summary>
    public const uint WM_QUIT_APP = Win32.WM_APP + 9;
    static App current;

    readonly string[] args;
    public Config Cfg { get; private set; }
    public Dimmer Dimmer { get; private set; }
    public Updater Updater { get; private set; }
    /// <summary>Windows, or a stand-in for trying the window safely (OMBRA_DRYRUN) and for screenshots (OMBRA_DEMO).</summary>
    public ISystem Sys { get; } = Environment.GetEnvironmentVariable("OMBRA_DEMO") == "1" ? new DemoSystem()
        : Environment.GetEnvironmentVariable("OMBRA_DRYRUN") == "1" ? new DryRunSystem() : new RealSystem();
    bool Pretend => Sys is not RealSystem;
    Tray tray;
    SettingsWindow settings;
    nint hwnd;
    bool quitting;
    uint taskbarCreated;
    long saveTimer, displayTimer;

    public App(string[] a) { args = a; current = this; }

    [LibraryImport("uxtheme.dll", EntryPoint = "#135")] private static partial int SetPreferredAppMode(int mode);
    [LibraryImport("uxtheme.dll", EntryPoint = "#136")] private static partial void FlushMenuThemes();

    public int Run()
    {
        Log.I("app", $"Ombra {Updater.Short(typeof(App).Assembly.GetName().Version)} starting ({string.Join(' ', args)}), data in {Paths.Home}");
        Cfg = Config.Load(Paths.Config);
        // the tray menu follows Windows' dark mode
        try { SetPreferredAppMode(1 /*AllowDark*/); FlushMenuThemes(); } catch { }

        nint inst = Win32.GetModuleHandleW(null);
        fixed (char* name = MainClass)
        {
            var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &Proc, hInstance = inst, lpszClassName = name };
            Win32.RegisterClassExW(&wc);
        }
        // a real top-level window (hidden), not a message-only one: only top-level windows hear broadcasts
        // like WM_DISPLAYCHANGE, WM_ENDSESSION and the taskbar coming back
        hwnd = Win32.CreateWindowExW(Win32.WS_EX_TOOLWINDOW, MainClass, "Ombra", Win32.WS_POPUP, 0, 0, 0, 0, 0, 0, inst, 0);
        Ui.Init(hwnd);
        taskbarCreated = Win32.RegisterWindowMessageW("TaskbarCreated");
        Win32.WTSRegisterSessionNotification(hwnd, 0);
        // keys pressed anywhere: only that one was, never which (it decides which display the typing is on)
        var rid = new RAWINPUTDEVICE { usUsagePage = 1, usUsage = 6, dwFlags = Win32.RIDEV_INPUTSINK, hwndTarget = hwnd };
        if (!Win32.RegisterRawInputDevices(&rid, 1, (uint)sizeof(RAWINPUTDEVICE))) Log.W("app", "keyboard activity unavailable; typing counts for the display under the pointer");

        Dimmer = new Dimmer(Sys, () => Cfg, (b, d) => new HardwareThread(b, d.Name), a => ThreadPool.QueueUserWorkItem(_ => a()));
        tray = new Tray(this, hwnd);
        Dimmer.Changed += () => { tray.Update(); settings?.Invalidate(); };
        Dimmer.Start();
        if (Sys is DemoSystem) Dimmer.Backdate("demo-monitor", Cfg.Plugged.DimAfter + 5);
        if (Pretend) Log.I("app", "pretending: nothing on this PC's displays is changed");
        tray.Add();

        SyncAutostart();
        Updater = new Updater(Ui.Clock) { Cfg = () => Cfg };
        Updater.Changed += () => settings?.Invalidate();
        Updater.Installing += _ => Ui.After(0.3, () => Quit("updating"));
        Updater.Start();

        // opened by hand (Start menu, the setup's last step): show the window; at sign-in: just the tray
        if (!args.Contains(Shared.Autostart.Arg)) OpenSettings();
        if (Environment.GetEnvironmentVariable("OMBRA_SETTINGS") is { Length: > 0 } page) OpenSettings(page);

        Loop();
        return 0;
    }

    void Loop()
    {
        MSG msg;
        while (!quitting)
        {
            Ui.Drain();
            Ui.RunTimers();
            settings?.Tick();
            if (quitting) break;
            double due = Math.Min(Ui.NextDue(), settings?.NextWake() ?? double.PositiveInfinity);
            uint ms = double.IsPositiveInfinity(due) ? Win32.INFINITE : (uint)Math.Clamp(Math.Ceiling(due * 1000), 0, 3_600_000);
            nint wait = settings?.FrameWait ?? 0;
            uint r = Win32.MsgWaitForMultipleObjectsEx(wait != 0 ? 1u : 0u, &wait, ms, Win32.QS_ALLINPUT, Win32.MWMO_INPUTAVAILABLE);
            if (wait != 0 && r == Win32.WAIT_OBJECT_0) settings?.VsyncTaken();
            while (Win32.PeekMessageW(out msg, 0, 0, 0, Win32.PM_REMOVE))
            {
                if (msg.message == Win32.WM_QUIT) { quitting = true; break; }
                Win32.TranslateMessage(msg);
                Win32.DispatchMessageW(msg);
            }
        }
    }

    [UnmanagedCallersOnly]
    static nint Proc(nint h, uint m, nint w, nint l)
    {
        try { if (current != null && current.hwnd == h && current.Handle(m, w, l) is nint r) return r; }
        catch (Exception ex) { Log.E("app", $"message 0x{m:X}", ex); }
        return Win32.DefWindowProcW(h, m, w, l);
    }

    nint? Handle(uint m, nint w, nint l)
    {
        switch (m)
        {
            case Ui.WM_WAKE: return 0;
            case Win32.WM_INPUT: Dimmer.KeySeen(); return null;   // DefWindowProc frees the input
            case WM_TRAY: tray.Message(w, l); return 0;
            case WM_SHOW_EXISTING: OpenSettings(); return 0;
            case WM_QUIT_APP: Quit("asked to by the setup"); return 0;
            case Win32.WM_WTSSESSION_CHANGE:
                // another user switched in, or this session moved to a remote connection: like locking,
                // everything goes back to full and waits until the session is back at this PC
                if ((uint)w is Win32.WTS_SESSION_LOCK or 2 /*CONSOLE_DISCONNECT*/ or 4 /*REMOTE_DISCONNECT*/) { Log.I("app", $"locked or away (0x{w:X})"); Dimmer.SessionLocked(); }
                else if ((uint)w is Win32.WTS_SESSION_UNLOCK or 1 /*CONSOLE_CONNECT*/) { Log.I("app", $"back (0x{w:X})"); Dimmer.SessionUnlocked(); }
                return 0;
            case Win32.WM_POWERBROADCAST:
                if (w == Win32.PBT_APMSUSPEND) { Log.I("app", "going to sleep"); Dimmer.Suspending(); }
                else if (w == Win32.PBT_APMRESUMEAUTOMATIC) { Log.I("app", "awake again"); Dimmer.Resumed(); }
                else if (w == Win32.PBT_APMPOWERSTATUSCHANGE) Dimmer.Reconfigure();   // plugged in or out: the other profile now
                return 1;
            case Win32.WM_DISPLAYCHANGE:
            case Win32.WM_DEVICECHANGE:
                // displays settle over a second or two after a plug or a mode change: look once, after
                Ui.Cancel(ref displayTimer);
                displayTimer = Ui.After(1.5, () => Dimmer.Refresh());
                return null;
            case Win32.WM_QUERYENDSESSION: return 1;
            case Win32.WM_ENDSESSION:
                if (w != 0) { Log.I("app", "Windows is signing out or shutting down"); Shutdown(); }
                return 0;
        }
        if (m == taskbarCreated && taskbarCreated != 0) { tray.Add(); return 0; }
        return null;
    }

    // ---- settings ------------------------------------------------------------------------

    public void OpenSettings(string page = null)
    {
        if (settings == null || !settings.Alive) settings = new SettingsWindow(this);
        settings.Show(page);
    }

    /// <summary>A setting changed: apply it now and save it shortly (a dragged slider saves once, when it rests).</summary>
    public void Apply(Config c)
    {
        bool autostart = c.StartWithWindows != Cfg.StartWithWindows;
        Cfg = c;
        Dimmer.Reconfigure();
        if (autostart) SyncAutostart();
        Ui.Cancel(ref saveTimer);
        saveTimer = Ui.After(0.6, () => Cfg.Save(Paths.Config));
        tray.Update();
    }

    void SyncAutostart()
    {
        // a copy run from the project folder never registers itself to start with Windows
        if (Environment.ProcessPath == null || Pretend || File.Exists(Path.Combine(Paths.Home, "Ombra.csproj"))) return;
        if (Cfg.StartWithWindows) Shared.Autostart.Enable(Environment.ProcessPath, s => Log.W("app", s));
        else Shared.Autostart.Disable(s => Log.W("app", s));
    }

    // ---- leaving -------------------------------------------------------------------------

    public void Quit(string why)
    {
        if (quitting) return;
        Log.I("app", "quitting: " + why);
        Shutdown();
        Win32.PostQuitMessage(0);
    }

    /// <summary>Every display back to full (and waited for), the settings saved, the tray icon gone.</summary>
    void Shutdown()
    {
        if (quitting) return;
        quitting = true;
        Ui.Cancel(ref saveTimer);
        try { Dimmer.Stop(); } catch (Exception ex) { Log.E("app", "restoring the displays", ex); }
        Cfg.Save(Paths.Config);
        tray.Remove();
        settings?.Close();
        Log.Flush();
    }
}
