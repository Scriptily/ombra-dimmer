using Ombra.Native;

namespace Ombra.Engine;

/// <summary>A brightness that only exists in memory, starting where the real one was.</summary>
sealed class VirtualBrightness(string kind, int level, int steps) : IBrightness
{
    int level = level;
    public string Kind => kind;
    public int MaxFadeSteps => steps;
    public int? Get() => level;
    public bool Set(int p) { level = p; return true; }
}

sealed class NoOverlay : IOverlay
{
    public void SetDarkness(double d) { }
    public void Move(RECT r) { }
    public void Raise() { }
    public void Dispose() { }
}

/// <summary>
/// OMBRA_DRYRUN=1: the real displays and the real input, but nothing is changed: brightness is kept in
/// memory and no overlay is drawn. For trying the window and watching the log without dimming anything.
/// </summary>
public sealed class DryRunSystem : ISystem
{
    readonly RealSystem real = new();
    public uint LastInputTick => real.LastInputTick;
    public POINT Cursor => real.Cursor;
    public nint ForegroundMonitor => real.ForegroundMonitor;
    public HashSet<nint> FullscreenMonitors() => real.FullscreenMonitors();
    public bool DisplayRequired => real.DisplayRequired;
    public bool? OnBattery => real.OnBattery;
    public bool HasBattery => real.HasBattery;
    public bool EnergySaver => real.EnergySaver;
    public List<DisplayInfo> Displays() => real.Displays();
    public IBrightness Brightness(DisplayInfo d)
    {
        var b = real.Brightness(d);
        if (b == null) return null;
        var v = new VirtualBrightness(b.Kind, b.Get() ?? 50, b.MaxFadeSteps);
        (b as IDisposable)?.Dispose();
        return v;
    }
    public IOverlay Overlay(DisplayInfo d) => new NoOverlay();
}

/// <summary>
/// OMBRA_DEMO=1: a made-up desk (a laptop and a monitor) for screenshots, with nothing of this PC in it.
/// The pointer was last used on the laptop a moment ago; the monitor has sat unused.
/// </summary>
public sealed class DemoSystem : ISystem
{
    readonly double started = App.Ui.Clock.Now;
    uint tick = 1000;
    public uint LastInputTick { get { if (App.Ui.Clock.Now - started < 1.5) tick += 50; return tick; } }
    public POINT Cursor => new((int)(600 + (App.Ui.Clock.Now - started < 1.5 ? (App.Ui.Clock.Now * 400 % 300) : 0)), 600);
    public nint ForegroundMonitor => 1;
    public HashSet<nint> FullscreenMonitors() => new();
    public bool DisplayRequired => false;
    public bool? OnBattery => false;
    public bool HasBattery => true;
    public bool EnergySaver => false;
    public List<DisplayInfo> Displays()
    {
        var list = new List<DisplayInfo>
        {
            new() { Key = "demo-laptop", Name = "Built-in display", Internal = true, Monitor = 1, Bounds = new RECT(0, 0, 2880, 1800), Primary = true },
            new() { Key = "demo-monitor", Name = "DELL U2723QE", Monitor = 2, Bounds = new RECT(2880, -360, 2880 + 3840, -360 + 2160) },
        };
        // OMBRA_DEMO_TV=1: a third, a TV with a long name, for checking the layout
        if (Environment.GetEnvironmentVariable("OMBRA_DEMO_TV") == "1")
            list.Add(new() { Key = "demo-tv", Name = "Living Room OLED Television 77-inch", Monitor = 3, Bounds = new RECT(6720, 0, 6720 + 3840, 2160) });
        return list;
    }
    public IBrightness Brightness(DisplayInfo d) => d.Key == "demo-laptop" ? new VirtualBrightness("Brightness control", 80, 40) : new VirtualBrightness("DDC/CI", 70, 6);
    public IOverlay Overlay(DisplayInfo d) => new NoOverlay();
}
