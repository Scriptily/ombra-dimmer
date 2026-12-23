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
    /// <summary>
    /// A copy run for testing (its own data folder, the demo desk, a dry run) is a separate Ombra: its own
    /// single-instance lock and window name, so it never hands off to, or is quit in place of, the real one.
    /// </summary>
    public static readonly string Instance =
        Environment.GetEnvironmentVariable("OMBRA_HOME") is { Length: > 0 } h ? "-" + Tag(h)
        : Environment.GetEnvironmentVariable("OMBRA_DEMO") == "1" ? "-demo"
        : Environment.GetEnvironmentVariable("OMBRA_DRYRUN") == "1" ? "-dry" : "";
    /// <summary>The same for the same folder every time (.NET's own string hashes differ from one run to the next, so two
    /// copies on one folder never found each other).</summary>
    internal static string Tag(string folder)
    {
        uint x = 2166136261;
        foreach (char c in folder.ToUpperInvariant()) x = (x ^ c) * 16777619;
        return x.ToString("x8");
    }
    public static readonly string MainClass = "Ombra.Main" + Instance;
    public const uint WM_SHOW_EXISTING = Win32.WM_APP + 2, WM_TRAY = Win32.WM_APP + 3;
    /// <summary>The setup asks a running copy to close with this before it replaces the files.</summary>
    public const uint WM_QUIT_APP = Win32.WM_APP + 9;
    static App current;

    readonly string[] args;
    public Config Cfg { get; private set; }
    public Dimmer Dimmer { get; private set; }
    public Updater Updater { get; private set; }
    /// <summary>Windows, or a stand-in for trying the window safely (OMBRA_DRYRUN) and for screenshots (OMBRA_DEMO).</summary>
    public ISystem Sys { get; }
    readonly string configPath = Paths.Config;
    bool Pretend => Sys is not RealSystem;
    Tray tray;
    SettingsWindow settings;
    nint hwnd;
    bool quitting;
    uint taskbarCreated;
    long saveTimer, displayTimer, displayTimer2;
    string logged;

    [StructLayout(LayoutKind.Sequential)]
    struct DEV_BROADCAST_DEVICEINTERFACE { public uint dbcc_size, dbcc_devicetype, dbcc_reserved; public Guid dbcc_classguid; public char dbcc_name; }
    [LibraryImport("user32.dll", EntryPoint = "RegisterDeviceNotificationW")] private static partial nint RegisterDeviceNotification(nint recipient, void* filter, uint flags);

    /// <summary>
    /// Monitors arriving and leaving, as devices: heard before Windows has finished arranging the desktop
    /// around them, so a display shows up in Ombra the moment it's plugged in.
    /// </summary>
    void WatchMonitors()
    {
        var f = new DEV_BROADCAST_DEVICEINTERFACE
        {
            dbcc_size = (uint)sizeof(DEV_BROADCAST_DEVICEINTERFACE), dbcc_devicetype = 5 /*DBT_DEVTYP_DEVICEINTERFACE*/,
            dbcc_classguid = new Guid("e6f07b5f-ee97-4a90-b076-33f57bf4eaa7"),   // GUID_DEVINTERFACE_MONITOR
        };
        if (RegisterDeviceNotification(hwnd, &f, 0 /*DEVICE_NOTIFY_WINDOW_HANDLE*/) == 0) Log.W("app", "monitor plug notifications unavailable; displays are noticed when Windows rearranges them");
    }

    public App(string[] a)
    {
        args = a; current = this;
        Sys = Environment.GetEnvironmentVariable("OMBRA_DEMO") == "1" ? new DemoSystem()
            : Environment.GetEnvironmentVariable("OMBRA_DRYRUN") == "1" ? new DryRunSystem() : new RealSystem();
    }

    /// <summary>For the tests: an app around simulated displays, with no window, no tray and its settings saved aside.</summary>
    internal App(Config cfg, ISystem sys, Dimmer dimmer, Updater updater, string configFile)
    {
        args = Array.Empty<string>();
        Cfg = cfg; Sys = sys; Dimmer = dimmer; Updater = updater; configPath = configFile;
        Dimmer.FoundBrightness += KeepBrightness;
    }

    [LibraryImport("uxtheme.dll", EntryPoint = "#135")] private static partial int SetPreferredAppMode(int mode);
    [LibraryImport("uxtheme.dll", EntryPoint = "#136")] private static partial void FlushMenuThemes();

    /// <summary>What an older Ombra saved as plain text is encrypted now, not whenever it's next saved.</summary>
    internal static void SealOldFiles(string home)
    {
        var files = new[] { Paths.Config, Paths.Journal, Paths.LastRun }.Select(f => Path.Combine(home, Path.GetFileName(f))).ToList();
        try { files.AddRange(Directory.GetFiles(home, "*.broken")); } catch { }
        int n = files.Count(Shared.Vault.SealInPlace);
        if (n > 0) Log.I("vault", $"encrypted {n} file(s) an older Ombra saved unencrypted");
    }

    public int Run()
    {
        Log.I("app", $"Ombra {Updater.Short(typeof(App).Assembly.GetName().Version)} starting ({string.Join(' ', args)}), data in {Paths.Home}");
        Shared.Vault.Warn = m => Log.W("vault", m);
        Cfg = Config.Load(configPath);
        SealOldFiles(Paths.Home);
        Log.I("settings", logged = Cfg.Describe());
        // what this computer is, at the top of the log, for a bug report (off the UI thread: it reads DXGI and the registry)
        ThreadPool.QueueUserWorkItem(_ => { try { Log.I("app", "\n" + SystemInfo.Describe()); } catch (Exception ex) { Log.W("app", "couldn't describe the computer: " + ex.Message); } });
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
        WatchMonitors();
        // keys pressed anywhere: only that one was, never which (it decides which display the typing is on)
        var rid = new RAWINPUTDEVICE { usUsagePage = 1, usUsage = 6, dwFlags = Win32.RIDEV_INPUTSINK, hwndTarget = hwnd };
        if (!Win32.RegisterRawInputDevices(&rid, 1, (uint)sizeof(RAWINPUTDEVICE))) Log.W("app", "keyboard activity unavailable; typing counts for the display under the pointer");

        Dimmer = new Dimmer(Sys, () => Cfg, (b, d) => new HardwareThread(b, d.Name), a => ThreadPool.QueueUserWorkItem(_ => a()));
        tray = new Tray(this, hwnd);
        Dimmer.Changed += () => { tray.Update(); settings?.Invalidate(); };
        Dimmer.FoundBrightness += KeepBrightness;
        Dimmer.Start();
        if (Sys is DemoSystem) Dimmer.Backdate("demo-monitor", Cfg.Plugged.DimAfter + 5);
        if (Pretend) Log.I("app", "pretending: nothing on this PC's displays is changed");
        // a test copy (its own data folder, the demo desk, a dry run) stays out of the tray: one icon there is the real Ombra
        if (Instance.Length == 0) tray.Add();
        // a newer version than last time: say so, however it was installed (the updater, Settings, a setup run by hand)
        if (Updater.JustUpdated(Paths.LastRun, typeof(App).Assembly.GetName().Version, args.Contains("--updated")) is { } v)
        {
            Log.I("app", $"updated to {v}");
            tray.Notify($"Ombra updated to {v}", "Select to see what's new.", () => Win32.ShellExecute($"https://github.com/{Updater.Repo}/releases/tag/v{v}"));
        }

        SyncAutostart();
        Updater = new Updater(Ui.Clock) { Cfg = () => Cfg };
        Updater.Changed += () => settings?.Invalidate();
        Updater.Installing += _ => Ui.After(0.3, () => Quit("updating"));
        Updater.Start(afterFailedUpdate: args.Contains("--update-failed"));

        // opened by hand (Start menu, the setup's last step): show the window; at sign-in: just the tray
        if (!args.Contains(Shared.Autostart.Arg)) OpenSettings();
        if (Environment.GetEnvironmentVariable("OMBRA_SETTINGS") is { Length: > 0 } page) OpenSettings(page);

        Loop();
        return 0;
    }

    /// <summary>What's due now: posted work, timers, the window's next frame.</summary>
    internal void Pump()
    {
        if (quitting) return;
        Ui.Drain();
        Ui.RunTimers();
        settings?.Tick();
    }

    void Loop()
    {
        MSG msg;
        while (!quitting)
        {
            Pump();
            if (quitting) break;
            double due = Math.Min(Ui.NextDue(), settings?.NextWake() ?? double.PositiveInfinity);
            uint ms = double.IsPositiveInfinity(due) ? Win32.INFINITE : (uint)Math.Clamp(Math.Ceiling(due * 1000), 0, 3_600_000);
            if (Render.Surface.WaitForFrame(settings?.Moving, ms)) settings.VsyncTaken();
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
                // a display plugged in or out, or a mode change: look at once, and again once the desktop has
                // settled (Windows can take a second or two to extend onto a new screen)
                Ui.Cancel(ref displayTimer); Ui.Cancel(ref displayTimer2);
                displayTimer = Ui.After(0.2, () => { Dimmer.Refresh(); tray.Rescale(); });
                displayTimer2 = Ui.After(2.5, () => { Dimmer.Refresh(); tray.Rescale(); });
                return m == Win32.WM_DEVICECHANGE ? 1 : null;
            case Win32.WM_DPICHANGED:
            case Win32.WM_SETTINGCHANGE:
                // the primary screen's scale changed: the tray wants its icon at another size
                Ui.After(0.3, () => tray.Rescale());
                return null;
            case Win32.WM_QUERYENDSESSION: return 1;
            case Win32.WM_ENDSESSION:
                if (w != 0) { Log.I("app", "Windows is signing out or shutting down"); Shutdown(windowsEnding: true); }
                return 0;
        }
        if (m == taskbarCreated && taskbarCreated != 0 && Instance.Length == 0) { tray.Add(); return 0; }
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
        if (c.Describe() is var now && now != logged) Log.I("settings", logged = now);
        Dimmer.Reconfigure();
        if (autostart) SyncAutostart();
        Ui.Cancel(ref saveTimer);
        saveTimer = Ui.After(0.6, () => Cfg.Save(configPath));
        tray?.Update();
    }

    void KeepBrightness(int level)
    {
        Log.I("app", $"keeping the laptop screen's brightness as it was: {level}%");
        Cfg.Keep(level);
        settings?.KeepBrightness(level);
        Apply(Cfg);
    }

    /// <summary>Only the real Ombra starts with Windows: a test copy (its own data folder, a dry run, one run from the
    /// project folder) registering itself would replace the installed one in the sign-in task.</summary>
    internal static bool RegistersItself(string instance, bool pretend, bool inProject) => instance.Length == 0 && !pretend && !inProject;

    void SyncAutostart()
    {
        if (Environment.ProcessPath == null || !RegistersItself(Instance, Pretend, File.Exists(Path.Combine(Paths.Home, "Ombra.csproj")))) return;
        bool want = Cfg.StartWithWindows; string exe = Environment.ProcessPath;
        // schtasks takes a moment: off the UI thread. Already in place (every launch but the first after an install),
        // nothing is written: rewriting it at every launch is what Defender took for malware persistence
        Task.Run(() =>
        {
            try
            {
                if (!want) { Shared.Autostart.Disable(s => Log.W("app", s)); return; }
                if (!Shared.Autostart.Enable(exe, s => Log.W("app", s))) Log.I("app", "starts at sign-in through the Run entry only");
            }
            catch (Exception ex) { Log.W("app", "couldn't update autostart: " + ex.Message); }
        });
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
    void Shutdown(bool windowsEnding = false)
    {
        if (quitting) return;
        quitting = true;
        Ui.Cancel(ref saveTimer);
        try { Dimmer.Stop(windowsEnding); } catch (Exception ex) { Log.E("app", "restoring the displays", ex); }
        Cfg.Save(configPath);
        tray?.Remove();
        settings?.Close();
        Log.Flush();
    }
}
