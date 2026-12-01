using Ombra.App;

namespace Ombra.Engine;

/// <summary>The command-line jobs: putting brightness back (the uninstaller) and listing what's found (support).</summary>
public static class Restore
{
    public static void Run()
    {
        var left = Journal.Read();
        if (left.Count == 0) { Log.I("restore", "nothing to put back"); return; }
        var sys = new RealSystem();
        foreach (var d in sys.Displays())
        {
            if (!left.TryGetValue(d.Key, out int level)) continue;
            var b = sys.Brightness(d);
            bool ok = false;
            try { ok = b?.Set(level) == true; } catch (Exception ex) { Log.W("restore", ex.Message); }
            (b as IDisposable)?.Dispose();
            Log.I("restore", $"{d.Name}: put back to {level}%{(ok ? "" : " (failed)")}");
            if (ok) Journal.Set(d.Key, null);
        }
    }

    public static void Diagnose()
    {
        var sys = new RealSystem();
        Log.I("diag", $"Ombra {typeof(Restore).Assembly.GetName().Version}, Windows {Environment.OSVersion.Version}");
        Log.I("diag", "\n" + SystemInfo.Describe());
        Log.I("diag", $"battery: {(sys.HasBattery ? "yes" : "no")}, on battery: {sys.OnBattery?.ToString() ?? "unknown"}, display kept on by an app: {sys.DisplayRequired}");
        var list = sys.Displays();
        var full = sys.FullscreenMonitors();
        foreach (var d in list)
        {
            var b = sys.Brightness(d);
            Log.I("diag", $"{d}{(full.Contains(d.Monitor) ? " (a full-screen window fills it)" : "")} -> {(b == null ? "no brightness control (overlay)" : $"{b.Kind}, now {b.Get()?.ToString() ?? "?"}%")}");
            (b as IDisposable)?.Dispose();
        }
    }

    /// <summary>
    /// Checks Ombra can dim each display (or only the one numbered <paramref name="only"/>): its brightness
    /// is nudged down 1% and put back, and an overlay shows for half a second. Barely visible, by design.
    /// </summary>
    public static int SelfTest(int only = -1)
    {
        var sys = new RealSystem();
        int failures = 0, i = -1;
        foreach (var d in sys.Displays())
        {
            i++;
            if (only >= 0 && i != only) continue;
            var b = sys.Brightness(d);
            if (b != null)
            {
                int? before = b.Get();
                // a panel animates to a new level, and what it reports lags behind: wait for it to land
                (bool, double) SetAndSettle(int to)
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    if (!b.Set(to)) return (false, 0);
                    while (sw.ElapsedMilliseconds < 2000) { if (b.Get() == to) return (true, sw.Elapsed.TotalMilliseconds); Thread.Sleep(20); }
                    return (false, sw.Elapsed.TotalMilliseconds);
                }
                bool ok = false;
                if (before is int v)
                {
                    var (down, t1) = SetAndSettle(Math.Max(0, v - 1));
                    var (back, t2) = SetAndSettle(v);
                    ok = down && back;
                    Log.I("selftest", $"{d.Name}: reported the new level after {t1:0} ms and {t2:0} ms");
                }
                Log.I("selftest", $"{d.Name}: {b.Kind} {(ok ? "works" : "FAILED")} (was {before?.ToString() ?? "?"}%, now {b.Get()?.ToString() ?? "?"}%)");
                if (!ok) failures++;
                (b as IDisposable)?.Dispose();
            }
            var o = new OverlayWindow(d.Bounds);
            o.SetDarkness(0.25);
            var until = DateTime.UtcNow.AddMilliseconds(500);
            while (DateTime.UtcNow < until) { Native.Win32.PeekMessageW(out var m, 0, 0, 0, Native.Win32.PM_REMOVE); Thread.Sleep(15); }
            o.SetDarkness(0);
            o.Dispose();
            Log.I("selftest", $"{d.Name}: overlay shown and removed");
        }
        return failures;
    }
}
