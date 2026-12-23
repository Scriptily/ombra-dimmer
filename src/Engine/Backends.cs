using System.Runtime.InteropServices;
using Ombra.App;
using Ombra.Native;

namespace Ombra.Engine;

/// <summary>A laptop or tablet panel, through Windows' own brightness control (WMI root\WMI).</summary>
public sealed unsafe partial class WmiPanel : IBrightness, IDisposable
{
    readonly string instance;
    nint svc;
    string methodsPath;
    public string Kind => "Brightness control";
    public int MaxFadeSteps => 40;

    WmiPanel(string instanceId) { instance = instanceId; }

    /// <summary>The panel's control, if WMI has one for it and it answers; null otherwise.</summary>
    public static WmiPanel Open(DisplayInfo d)
    {
        var p = new WmiPanel(d.InstanceId);
        try
        {
            if (p.Get() is int v) { Log.D("wmi", $"{d.Name}: WMI brightness answers ({v}%)"); return p; }
        }
        catch (Exception ex) { Log.D("wmi", $"{d.Name}: no WMI brightness: {ex.Message}"); }
        p.Dispose();
        return null;
    }

    nint Svc() => svc != 0 ? svc : svc = Wmi.Connect();

    /// <summary>
    /// Windows' management service can restart under Ombra, and every call on the old connection fails from then on: a
    /// screen dimmed at the time couldn't be brought back. So a failure drops the connection and tries once on a new one.
    /// </summary>
    T Ask<T>(Func<T> call) => Again(call, () => svc != 0, () => { Wmi.Release(svc); svc = 0; methodsPath = null; });

    /// <param name="old">there was a connection from before to blame: a new one failing is a real failure</param>
    internal static T Again<T>(Func<T> call, Func<bool> old, Action drop)
    {
        bool had = old();
        try { return call(); }
        catch (COMException) when (had) { drop(); return call(); }
    }

    /// <summary>
    /// Which WMI instance is this panel. Matched by its device instance (the same id Windows' display
    /// configuration gives); a single active instance is taken when the id didn't come through.
    /// </summary>
    nint Pick(List<nint> objs)
    {
        nint pick = 0;
        if (!string.IsNullOrEmpty(instance))
            pick = objs.FirstOrDefault(o => Wmi.Get(o, "InstanceName") is string n && n.StartsWith(instance, StringComparison.OrdinalIgnoreCase));
        if (pick == 0 && objs.Count == 1) pick = objs[0];
        return pick;
    }

    public int? Get() => Ask(Read);
    public bool Set(int percent) => Ask(() => Write(percent));

    int? Read()
    {
        var objs = Wmi.Query(Svc(), "SELECT InstanceName, CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE");
        try { nint o = Pick(objs); return o == 0 ? null : Wmi.Get(o, "CurrentBrightness") as int?; }
        finally { foreach (var o in objs) Wmi.Release(o); }
    }

    bool Write(int percent)
    {
        if (methodsPath == null)
        {
            var objs = Wmi.Query(Svc(), "SELECT __PATH, InstanceName FROM WmiMonitorBrightnessMethods WHERE Active=TRUE");
            try { nint o = Pick(objs); methodsPath = o == 0 ? null : Wmi.Get(o, "__PATH") as string; }
            finally { foreach (var o in objs) Wmi.Release(o); }
            if (methodsPath == null) return false;
        }
        Wmi.Call(Svc(), "WmiMonitorBrightnessMethods", methodsPath, "WmiSetBrightness", ("Timeout", 0, false), ("Brightness", Math.Clamp(percent, 0, 100), true));
        KeepStandby();   // that wrote the other power source's level too
        return true;
    }

    [LibraryImport("powrprof.dll")] private static partial uint PowerGetActiveScheme(nint root, out nint scheme);
    [LibraryImport("powrprof.dll")] private static partial uint PowerWriteACValueIndex(nint root, nint scheme, in Guid group, in Guid setting, uint value);
    [LibraryImport("powrprof.dll")] private static partial uint PowerWriteDCValueIndex(nint root, nint scheme, in Guid group, in Guid setting, uint value);
    [LibraryImport("kernel32.dll")] private static partial nint LocalFree(nint p);
    static readonly Guid Video = new("7516b95f-f776-4464-8c53-06167f40cc99"), Brightness = new("aded5e82-b909-4619-9949-f5d71dac0bcb");
    (int level, bool battery)? standby;

    public void Standby(int? level, bool battery)
    {
        standby = level is int v ? (Math.Clamp(v, 0, 100), battery) : null;
        KeepStandby();
    }

    /// <summary>Only stores it: the screen doesn't change until the charger does.</summary>
    void KeepStandby()
    {
        if (standby is not (int level, bool battery)) return;
        if (PowerGetActiveScheme(0, out nint scheme) != 0) return;
        uint e = battery ? PowerWriteDCValueIndex(0, scheme, Video, Brightness, (uint)level) : PowerWriteACValueIndex(0, scheme, Video, Brightness, (uint)level);
        LocalFree(scheme);
        if (e != 0) { Log.D("wmi", $"couldn't store the brightness for {(battery ? "battery" : "plugged in")} (error {e})"); standby = null; }
    }

    public void Dispose() { Wmi.Release(svc); svc = 0; }
}

/// <summary>An external monitor's brightness over DDC/CI (the VESA control channel in the video cable).</summary>
public sealed unsafe partial class DdcMonitor : IBrightness, IDisposable
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    struct PHYSICAL_MONITOR { public nint Handle; public fixed char Description[128]; }
    [LibraryImport("dxva2.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint mon, out uint count);
    [LibraryImport("dxva2.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetPhysicalMonitorsFromHMONITOR(nint mon, uint count, PHYSICAL_MONITOR* monitors);
    [LibraryImport("dxva2.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyPhysicalMonitors(uint count, PHYSICAL_MONITOR* monitors);
    [LibraryImport("dxva2.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetVCPFeatureAndVCPFeatureReply(nint h, byte code, out uint type, out uint current, out uint max);
    [LibraryImport("dxva2.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetVCPFeature(nint h, byte code, uint value);
    const byte Luminance = 0x10;

    PHYSICAL_MONITOR[] mons;
    uint[] max;
    public string Kind => "DDC/CI";
    /// <summary>Each write takes about 50 ms, and some monitors store every one: a fade takes a few big steps.</summary>
    public int MaxFadeSteps => 6;

    public static DdcMonitor Open(DisplayInfo d)
    {
        if (d.Monitor == 0 || !GetNumberOfPhysicalMonitorsFromHMONITOR(d.Monitor, out uint n) || n == 0) return null;
        var arr = new PHYSICAL_MONITOR[n];
        fixed (PHYSICAL_MONITOR* p = arr) if (!GetPhysicalMonitorsFromHMONITOR(d.Monitor, n, p)) return null;
        var m = new DdcMonitor { mons = arr, max = Enumerable.Repeat(100u, arr.Length).ToArray() };
        // a monitor with DDC/CI switched off (or a TV) doesn't answer: that's the overlay's job then
        if (m.Get() is int v) { Log.D("ddc", $"{d.Name}: DDC/CI answers ({v}%, max {string.Join(", ", m.max)})"); return m; }
        m.Dispose();
        return null;
    }

    public int? Get()
    {
        // the bus is shared and slow: a read that collides with something else fails, so try a few times
        int? One(int m)
        {
            for (int i = 0; i < 3; i++)
            {
                if (GetVCPFeatureAndVCPFeatureReply(mons[m].Handle, Luminance, out _, out uint cur, out uint mx) && mx > 0)
                {
                    max[m] = mx;
                    return (int)Math.Round(cur * 100.0 / mx);
                }
                Thread.Sleep(40);
            }
            return null;
        }
        return Together(mons.Length, One);
    }

    /// <summary>
    /// The brightness of monitors showing the same picture (a mirrored output has one handle each), if they share one.
    /// At different levels, or with one that doesn't answer (a laptop's panel, a TV), there's no single level to come
    /// back to: reading the first alone, the others came back at its brightness. The overlay dims them all then.
    /// </summary>
    internal static int? Together(int count, Func<int, int?> read)
    {
        int? all = null;
        for (int i = 0; i < count; i++)
        {
            if (read(i) is not int v || all is int a && Math.Abs(v - a) > 1) return null;
            all ??= v;
        }
        return all;
    }

    public bool Set(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        return SetEach(mons.Length, m => SetVCPFeature(mons[m].Handle, Luminance, (uint)Math.Round(percent * max[m] / 100.0)), () => Thread.Sleep(40));
    }

    /// <summary>Every one of them, each with a second try of its own; true when all took it.</summary>
    internal static bool SetEach(int count, Func<int, bool> set, Action wait)
    {
        bool all = true;
        for (int i = 0; i < count; i++)
        {
            bool ok = set(i);
            if (!ok) { wait(); ok = set(i); }
            all &= ok;
        }
        return all;
    }

    public void Dispose()
    {
        if (mons == null) return;
        fixed (PHYSICAL_MONITOR* p = mons) DestroyPhysicalMonitors((uint)mons.Length, p);
        mons = null;
    }
}

/// <summary>
/// A black window over a whole display that clicks go straight through, faded with its own opacity
/// (Windows composes it: no drawing, no GPU work of ours). It never takes focus or the keyboard.
/// </summary>
public sealed unsafe partial class OverlayWindow : IOverlay
{
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetLayeredWindowAttributes(nint h, uint key, byte alpha, uint flags);
    [LibraryImport("gdi32.dll")] private static partial nint GetStockObject(int i);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetPropW(nint h, char* name, nint data);
    static bool registered;
    nint hwnd;
    RECT bounds;
    bool shown;
    byte lastAlpha;

    public OverlayWindow(RECT r) { bounds = r; }

    [UnmanagedCallersOnly]
    static nint Proc(nint h, uint m, nint w, nint l)
    {
        switch (m)
        {
            case 0x84: return -1;                 // WM_NCHITTEST: HTTRANSPARENT, clicks pass through
            case 0x21: return 3;                  // WM_MOUSEACTIVATE: MA_NOACTIVATE
            case Win32.WM_DPICHANGED: return 0;   // it covers the display in pixels; no resizing for DPI
        }
        return Win32.DefWindowProcW(h, m, w, l);
    }

    void Create()
    {
        nint inst = Win32.GetModuleHandleW(null);
        if (!registered)
        {
            fixed (char* name = "Ombra.Overlay")
            {
                var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &Proc, hInstance = inst, lpszClassName = name, hbrBackground = GetStockObject(4 /*BLACK_BRUSH*/) };
                Win32.RegisterClassExW(&wc);
            }
            registered = true;
        }
        const uint NOACTIVATE = 0x08000000;
        hwnd = Win32.CreateWindowExW(Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT | Win32.WS_EX_TOPMOST | Win32.WS_EX_TOOLWINDOW | NOACTIVATE,
            "Ombra.Overlay", "Ombra", Win32.WS_POPUP, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0, 0, inst, 0);
        SetLayeredWindowAttributes(hwnd, 0, 0, 2 /*LWA_ALPHA*/);
        // A topmost window that covers a whole display looks to the taskbar like a full-screen app starting:
        // on the TV it cleared its app buttons for as long as a preview showed. This property is how a window
        // tells the shell it isn't one.
        fixed (char* p = "NonRudeHWND") SetPropW(hwnd, p, 1);
    }

    public void SetDarkness(double darkness)
    {
        byte a = (byte)Math.Round(Math.Clamp(darkness, 0, 1) * 255);
        if (a == 0)
        {
            if (shown && hwnd != 0) { Win32.ShowWindow(hwnd, Win32.SW_HIDE); shown = false; }
            lastAlpha = 0;
            return;
        }
        if (hwnd == 0) Create();
        if (a != lastAlpha) { SetLayeredWindowAttributes(hwnd, 0, a, 2); lastAlpha = a; }
        if (!shown)
        {
            // above everything, including windows that went topmost since the last time
            Win32.SetWindowPos(hwnd, Win32.HWND_TOPMOST, bounds.Left, bounds.Top, bounds.Width, bounds.Height, Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
            shown = true;
        }
    }

    public void Raise()
    {
        if (hwnd != 0 && shown) Win32.SetWindowPos(hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOACTIVATE | Win32.SWP_NOMOVE | Win32.SWP_NOSIZE);
    }

    public void Move(RECT r)
    {
        bounds = r;
        if (hwnd != 0) Win32.SetWindowPos(hwnd, 0, r.Left, r.Top, r.Width, r.Height, Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
    }

    public void Dispose() { if (hwnd != 0) Win32.DestroyWindow(hwnd); hwnd = 0; shown = false; }
}

/// <summary>The real Windows behind <see cref="ISystem"/>.</summary>
public sealed unsafe partial class RealSystem : ISystem
{
    [LibraryImport("powrprof.dll")] private static partial uint CallNtPowerInformation(int level, void* input, uint inLen, void* output, uint outLen);
    const int SystemExecutionState = 16;
    const uint ES_DISPLAY_REQUIRED = 0x2;

    public uint LastInputTick { get { var li = new LASTINPUTINFO { cbSize = 8 }; return Win32.GetLastInputInfo(ref li) ? li.dwTime : 0; } }
    public POINT Cursor => Win32.GetCursorPos(out var p) ? p : default;

    public nint ForegroundMonitor
    {
        get { nint fg = Win32.GetForegroundWindow(); return fg == 0 ? 0 : Win32.MonitorFromWindow(fg, Win32.MONITOR_DEFAULTTONULL); }
    }

    static readonly string[] Shell = { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow", "Ombra.Overlay" };

    /// <summary>
    /// Each display's topmost app window, and whether it covers that display completely (taskbar strip
    /// included, which a maximized window doesn't). Click-through and tool windows (overlays, docks, other
    /// little always-on-top things) are looked past, so they can't hide a full-screen video beneath them.
    /// </summary>
    public HashSet<nint> FullscreenMonitors()
    {
        var mons = new Dictionary<nint, RECT>();
        foreach (var d in lastDisplays) mons[d.Monitor] = d.Bounds;
        var full = new HashSet<nint>();
        if (mons.Count == 0) return full;
        var decided = new HashSet<nint>();
        uint me = (uint)Environment.ProcessId;
        for (nint h = Win32.GetTopWindow(0); h != 0 && decided.Count < mons.Count; h = Win32.GetWindow(h, 2 /*GW_HWNDNEXT*/))
        {
            if (!Win32.IsWindowVisible(h) || Win32.IsIconic(h) || Win32.IsCloaked(h)) continue;
            long ex = Win32.GetWindowLongPtr(h, Win32.GWL_EXSTYLE);
            if ((ex & (Win32.WS_EX_TRANSPARENT | Win32.WS_EX_TOOLWINDOW | 0x08000000 /*NOACTIVATE*/)) != 0) continue;
            Win32.GetWindowThreadProcessId(h, out uint pid);
            if (pid == me || Shell.Contains(Win32.ClassName(h))) continue;
            if (!Win32.GetWindowRect(h, out var r) || r.Width <= 0 || r.Height <= 0) continue;
            // a window decides only for the display it's mostly on: a maximized window reaches about 8 pixels
            // past its display's edges, into the next one, and hid a full-screen video there
            nint home = Win32.MonitorFromWindow(h, Win32.MONITOR_DEFAULTTONEAREST);
            if (!mons.TryGetValue(home, out var m) || decided.Contains(home)) continue;
            decided.Add(home);
            if (r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom) full.Add(home);
        }
        return full;
    }
    List<DisplayInfo> lastDisplays = new();

    /// <summary>
    /// Whether any app has asked Windows to keep the display on: video players and browsers playing video
    /// do, presentations do. It's the same request that stops Windows' own screen-off timer.
    /// </summary>
    public bool DisplayRequired
    {
        get { uint s = 0; return CallNtPowerInformation(SystemExecutionState, null, 0, &s, 4) == 0 && (s & ES_DISPLAY_REQUIRED) != 0; }
    }

    public bool? OnBattery => Win32.GetSystemPowerStatus(out var s) ? s.ACLineStatus switch { 0 => true, 1 => false, _ => null } : null;
    public bool HasBattery => Win32.GetSystemPowerStatus(out var s) && (s.BatteryFlag & 128) == 0 && s.BatteryFlag != 255;
    public bool EnergySaver => Win32.GetSystemPowerStatus(out var s) && s.SystemStatusFlag == 1;

    public IBrightness Brightness(DisplayInfo d)
    {
        if (d.Internal && WmiPanel.Open(d) is { } w) return w;
        return DdcMonitor.Open(d);
    }

    public IOverlay Overlay(DisplayInfo d) => new OverlayWindow(d.Bounds);

    public List<DisplayInfo> Displays()
    {
        var monitors = new Dictionary<string, (nint h, RECT r, bool primary)>(StringComparer.OrdinalIgnoreCase);
        Win32.EnumDisplayMonitors(0, 0, &EnumMonitor, 0);
        foreach (var h in enumerated)
        {
            var mi = new MONITORINFOEXW { cbSize = (uint)sizeof(MONITORINFOEXW) };
            if (Win32.GetMonitorInfo(h, &mi)) monitors[new string(mi.szDevice)] = (h, mi.rcMonitor, (mi.dwFlags & Win32.MONITORINFOF_PRIMARY) != 0);
        }
        enumerated.Clear();
        var list = new List<DisplayInfo>();
        try
        {
            if (Win32.GetDisplayConfigBufferSizes(Win32.QDC_ONLY_ACTIVE_PATHS, out uint np, out uint nm) == 0)
            {
                var paths = new DISPLAYCONFIG_PATH_INFO[np]; var modes = new DISPLAYCONFIG_MODE_INFO[nm];
                fixed (DISPLAYCONFIG_PATH_INFO* pp = paths) fixed (DISPLAYCONFIG_MODE_INFO* pm = modes)
                    if (Win32.QueryDisplayConfig(Win32.QDC_ONLY_ACTIVE_PATHS, ref np, pp, ref nm, pm, 0) != 0) np = 0;
                for (int i = 0; i < np; i++)
                {
                    var path = paths[i];
                    var tn = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
                    tn.header = new DISPLAYCONFIG_DEVICE_INFO_HEADER { type = Win32.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME, size = (uint)sizeof(DISPLAYCONFIG_TARGET_DEVICE_NAME), adapterId = path.targetInfo.adapterId, id = path.targetInfo.id };
                    if (Win32.DisplayConfigGetDeviceInfo(&tn) != 0) continue;
                    var sn = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                    sn.header = new DISPLAYCONFIG_DEVICE_INFO_HEADER { type = Win32.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME, size = (uint)sizeof(DISPLAYCONFIG_SOURCE_DEVICE_NAME), adapterId = path.sourceInfo.adapterId, id = path.sourceInfo.id };
                    if (Win32.DisplayConfigGetDeviceInfo(&sn) != 0) continue;
                    string gdi = new string(sn.viewGdiDeviceName);
                    if (!monitors.TryGetValue(gdi, out var mon)) continue;
                    string devPath = new string(tn.monitorDevicePath), friendly = new string(tn.monitorFriendlyDeviceName).Trim();
                    uint tech = tn.outputTechnology;
                    bool internalPanel = tech is Win32.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL or Win32.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED
                        or Win32.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_UDI_EMBEDDED or Win32.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_LVDS;
                    list.Add(new DisplayInfo
                    {
                        Key = devPath.Length > 0 ? devPath : $"{gdi}#{path.targetInfo.id}",
                        Name = internalPanel ? "Built-in display" : friendly.Length > 0 ? friendly : "Display",
                        Internal = internalPanel, GdiDevice = gdi, Monitor = mon.h, Bounds = mon.r, Primary = mon.primary,
                        InstanceId = InstanceFromPath(devPath),
                    });
                }
            }
        }
        catch (Exception ex) { Log.W("displays", "display configuration unreadable: " + ex.Message); list.Clear(); }
        // without the display configuration (a remote session, an old driver), the plain monitor list still works
        if (list.Count == 0)
            foreach (var (gdi, m) in monitors)
                list.Add(new DisplayInfo { Key = gdi, Name = "Display", GdiDevice = gdi, Monitor = m.h, Bounds = m.r, Primary = m.primary });
        // mirrored outputs (two screens showing one picture) are one display: one place on the desktop, one
        // overlay, and DDC/CI on that HMONITOR reaches both screens (used where they share a brightness)
        list = list.GroupBy(d => d.Monitor).Select(g =>
        {
            var first = g.OrderByDescending(d => d.Internal).First();
            if (g.Count() == 1) return first;
            first.Name = string.Join(" and ", g.Select(d => d.Name).Distinct());
            // a laptop panel mirrored to a TV can't be turned down by WMI alone: the overlay dims both
            first.Internal = false;
            first.InstanceId = null;
            return first;
        }).ToList();
        // two of the same monitor get numbers
        foreach (var g in list.GroupBy(d => d.Name).Where(g => g.Count() > 1))
        {
            int n = 1;
            foreach (var d in g.OrderBy(d => d.Bounds.Left)) d.Name += " " + n++;
        }
        lastDisplays = list;
        return list;
    }

    /// <summary>"\\?\DISPLAY#ABC1234#4&amp;1f2e3d&amp;0&amp;UID256#{guid}" to "DISPLAY\ABC1234\4&amp;1f2e3d&amp;0&amp;UID256", WMI's name for it.</summary>
    public static string InstanceFromPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        string p = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
        var parts = p.Split('#');
        return parts.Length >= 3 ? string.Join('\\', parts.Take(3)) : null;
    }

    [ThreadStatic] static List<nint> enumeratedTs;
    static List<nint> enumerated => enumeratedTs ??= new();

    [UnmanagedCallersOnly]
    static int EnumMonitor(nint h, nint dc, RECT* r, nint data) { enumerated.Add(h); return 1; }
}
