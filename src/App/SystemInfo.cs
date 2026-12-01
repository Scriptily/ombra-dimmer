using System.Runtime.InteropServices;
using System.Text;
using Ombra.Native;
using Microsoft.Win32;
using Vortice.DXGI;

namespace Ombra.App;

/// <summary>
/// The computer, at the top of the log: Windows, the maker and model, the processor, memory, graphics, drives,
/// the screens (connection, resolution, refresh rate, scaling, HDR) and power. What a dimming problem often
/// turns on, and what a person can't be expected to look up for a bug report. Nothing in it says who they are:
/// no names, no account, no folders. (The same as Isola's.)
/// </summary>
public static unsafe partial class SystemInfo
{
    public static string Describe()
    {
        var sb = new StringBuilder();
        sb.AppendLine("---- this computer ----");
        void Line(string label, Func<string> value)
        {
            string v;
            try { v = value(); } catch (Exception ex) { v = "unknown (" + ex.GetType().Name + ")"; }
            if (!string.IsNullOrWhiteSpace(v)) sb.AppendLine($"{label,-10} {v}");
        }
        Line("Windows", Windows);
        Line("Device", Device);
        Line("Processor", Processor);
        Line("Memory", Memory);
        foreach (var g in Safe(Graphics)) Line("Graphics", () => g);
        foreach (var d in Safe(Drives)) Line("Drive", () => d);
        foreach (var s in Safe(Screens)) Line("Screen", () => s);
        Line("Power", Power);
        sb.Append("------------------------");
        return sb.ToString();
    }

    static IEnumerable<string> Safe(Func<IEnumerable<string>> f)
    {
        try { return f().ToList(); } catch (Exception ex) { return new[] { "unknown (" + ex.GetType().Name + ")" }; }
    }

    static string Reg(string key, string name) => Registry.LocalMachine.OpenSubKey(key)?.GetValue(name)?.ToString()?.Trim() ?? "";

    internal static string Windows()
    {
        const string k = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        string build = Reg(k, "CurrentBuild"), ubr = Reg(k, "UBR"), product = Reg(k, "ProductName"), shown = Reg(k, "DisplayVersion");
        // Windows 11 still calls itself "Windows 10" here: its builds start at 22000
        if (int.TryParse(build, out int b) && b >= 22000) product = product.Replace("Windows 10", "Windows 11");
        return $"{product} {shown} (build {build}{(ubr.Length > 0 ? "." + ubr : "")}), {(Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit")}";
    }

    internal static string Device()
    {
        const string k = @"HARDWARE\DESCRIPTION\System\BIOS";
        return (Reg(k, "SystemManufacturer") + " " + Reg(k, "SystemProductName")).Trim();
    }

    internal static string Processor()
    {
        string name = Reg(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString");
        int cores = PhysicalCores();
        return $"{name}, {(cores > 0 ? cores + " cores, " : "")}{Environment.ProcessorCount} threads";
    }

    static int PhysicalCores()
    {
        uint len = 0;
        GetLogicalProcessorInformationEx(0 /* RelationProcessorCore */, 0, ref len);
        if (len == 0) return 0;
        var buf = Marshal.AllocHGlobal((int)len);
        try
        {
            if (!GetLogicalProcessorInformationEx(0, buf, ref len)) return 0;
            int n = 0;
            for (uint off = 0; off < len;)
            {
                uint size = (uint)Marshal.ReadInt32(buf, (int)off + 4);   // Relationship (4 bytes), then Size
                if (size == 0) break;
                n++; off += size;
            }
            return n;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    internal static string Memory()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref m)) return "";
        return $"{Gb(m.ullTotalPhys)} ({Gb(m.ullAvailPhys)} free, {m.dwMemoryLoad}% in use)";
    }

    static string Gb(ulong bytes) => bytes >= 1UL << 40 ? $"{bytes / (double)(1UL << 40):0.#} TB" : $"{bytes / (double)(1UL << 30):0.#} GB";

    internal static IEnumerable<string> Graphics()
    {
        var list = new List<string>();
        using var f = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint i = 0; f.EnumAdapters1(i, out IDXGIAdapter1 a).Success; i++)
        {
            using (a)
            {
                var d = a.Description1;
                if ((d.Flags & AdapterFlags.Software) != 0) continue;
                int screens = 0;
                for (uint j = 0; a.EnumOutputs(j, out IDXGIOutput o).Success; j++) { o.Dispose(); screens++; }
                list.Add($"{d.Description}, {Gb((ulong)d.DedicatedVideoMemory)} dedicated{(screens > 0 ? $", drives {screens} screen(s)" : "")}");
            }
        }
        return list;
    }

    internal static IEnumerable<string> Drives() =>
        DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .Select(d => $"{d.Name.TrimEnd('\\')} {Gb((ulong)d.TotalSize)}, {Gb((ulong)d.AvailableFreeSpace)} free ({d.DriveFormat})"
                         + (string.Equals(d.Name, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase) ? ", Windows" : ""));

    static string Connector(uint tech) => tech switch
    {
        Win32.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_HDMI => "HDMI",
        Win32.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EXTERNAL => "DisplayPort",
        Win32.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_MIRACAST => "Wireless",
        Win32.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL or Win32.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED
            or Win32.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_UDI_EMBEDDED or Win32.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_LVDS => "Built-in",
        0 => "VGA", 4 => "DVI", 9 => "SDI", 12 => "UDI", 14 => "USB-C",
        _ => "other",
    };

    /// <summary>Each screen: its name and connection, resolution and refresh rate, scaling, which is primary, HDR.</summary>
    internal static IEnumerable<string> Screens()
    {
        var hdr = HdrByScreen();
        var list = new List<string>();
        if (Win32.GetDisplayConfigBufferSizes(Win32.QDC_ONLY_ACTIVE_PATHS, out uint np, out uint nm) != 0) return list;
        var paths = new DISPLAYCONFIG_PATH_INFO[np]; var modes = new DISPLAYCONFIG_MODE_INFO[nm];
        fixed (DISPLAYCONFIG_PATH_INFO* pp = paths) fixed (DISPLAYCONFIG_MODE_INFO* pm = modes)
            if (Win32.QueryDisplayConfig(Win32.QDC_ONLY_ACTIVE_PATHS, ref np, pp, ref nm, pm, 0) != 0) return list;
        for (int i = 0; i < np; i++)
        {
            var p = paths[i];
            var tn = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
            tn.header = new DISPLAYCONFIG_DEVICE_INFO_HEADER { type = Win32.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME, size = (uint)sizeof(DISPLAYCONFIG_TARGET_DEVICE_NAME), adapterId = p.targetInfo.adapterId, id = p.targetInfo.id };
            var sn = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
            sn.header = new DISPLAYCONFIG_DEVICE_INFO_HEADER { type = Win32.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME, size = (uint)sizeof(DISPLAYCONFIG_SOURCE_DEVICE_NAME), adapterId = p.sourceInfo.adapterId, id = p.sourceInfo.id };
            Win32.DisplayConfigGetDeviceInfo(&tn); Win32.DisplayConfigGetDeviceInfo(&sn);
            string name = new string(tn.monitorFriendlyDeviceName).Trim(), gdi = new string(sn.viewGdiDeviceName);
            string conn = Connector(tn.outputTechnology);
            if (name.Length == 0) name = conn + " display";
            var rr = p.targetInfo.refreshRate;
            double hz = rr.Denominator > 0 ? rr.Numerator / (double)rr.Denominator : 0;
            var s = new StringBuilder($"{name} [{conn}");
            // the size Windows draws at, from the source mode
            uint mi = p.sourceInfo.modeInfoIdx;
            if (mi < nm && modes[mi].infoType == 1 /*SOURCE*/) s.Append($" {modes[mi].srcWidth}x{modes[mi].srcHeight}");
            if (hz > 0) s.Append($" @{hz:0}Hz");
            s.Append(']');
            nint mon = MonitorFor(gdi);
            if (mon != 0 && Win32.GetDpiForMonitor(mon, 0, out uint dpi, out _) == 0) s.Append($", scaled {dpi * 100 / 96}%");
            if (mon != 0 && Win32.MonitorRect(mon) is { Left: 0, Top: 0 }) s.Append(", primary");
            if (hdr.TryGetValue(gdi, out var h)) s.Append(", " + h);
            list.Add(s.ToString());
        }
        return list;
    }

    static nint MonitorFor(string gdi)
    {
        nint found = 0;
        foreach (var (h, name) in Monitors()) if (string.Equals(name, gdi, StringComparison.OrdinalIgnoreCase)) found = h;
        return found;
    }

    static List<(nint, string)> Monitors()
    {
        var list = new List<(nint, string)>();
        var gc = GCHandle.Alloc(list);
        try { Win32.EnumDisplayMonitors(0, 0, &Each, GCHandle.ToIntPtr(gc)); } finally { gc.Free(); }
        return list;
    }

    [UnmanagedCallersOnly]
    static int Each(nint h, nint dc, RECT* r, nint data)
    {
        var list = (List<(nint, string)>)GCHandle.FromIntPtr(data).Target;
        list.Add((h, Win32.MonitorDevice(h)));
        return 1;
    }

    /// <summary>HDR on or off and the bit depth, per screen (\\.\DISPLAYn), from DXGI's outputs.</summary>
    static Dictionary<string, string> HdrByScreen()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var f = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint i = 0; f.EnumAdapters1(i, out IDXGIAdapter1 a).Success; i++)
                using (a)
                    for (uint j = 0; a.EnumOutputs(j, out IDXGIOutput o).Success; j++)
                        using (o)
                        {
                            using var o6 = o.QueryInterfaceOrNull<IDXGIOutput6>();
                            if (o6 == null) continue;
                            var d = o6.Description1;
                            bool on = d.ColorSpace == ColorSpaceType.RgbFullG2084NoneP2020;
                            map[d.DeviceName] = $"HDR {(on ? "on" : "off")}, {d.BitsPerColor}-bit";
                        }
        }
        catch { }
        return map;
    }

    internal static string Power()
    {
        if (!Win32.GetSystemPowerStatus(out var s)) return "";
        bool battery = s.BatteryFlag != 128 && s.BatteryFlag != 255;   // 128: no battery; 255: unknown
        string line = s.ACLineStatus == 1 ? "plugged in" : s.ACLineStatus == 0 ? "on battery" : "power unknown";
        if (battery && s.BatteryLifePercent <= 100) line += $", battery {s.BatteryLifePercent}%";
        if (s.SystemStatusFlag == 1) line += ", battery saver on";
        return line;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }

    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetLogicalProcessorInformationEx(int relationship, nint buffer, ref uint length);
}
