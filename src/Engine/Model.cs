using Ombra.Native;

namespace Ombra.Engine;

/// <summary>One connected display, as Windows describes it.</summary>
public sealed class DisplayInfo
{
    /// <summary>
    /// Stable across restarts and replugs on the same port: the monitor's device path from DisplayConfig
    /// (hardware id + instance). Settings for a display are kept under it.
    /// </summary>
    public string Key;
    /// <summary>What people call it: the monitor's own name from its EDID, or "Built-in display".</summary>
    public string Name;
    /// <summary>The panel inside a laptop or tablet (Windows' "internal" output technologies).</summary>
    public bool Internal;
    /// <summary>The GDI device ("\\.\DISPLAY1") the display shows, used to find its HMONITOR and bounds.</summary>
    public string GdiDevice;
    public nint Monitor;
    public RECT Bounds;
    public bool Primary;
    /// <summary>"DISPLAY\ABC1234\4&amp;...&amp;UID256": how WMI names the same monitor.</summary>
    public string InstanceId;

    public override string ToString() => $"{Name} [{Key}] {Bounds.Width}x{Bounds.Height} at {Bounds.Left},{Bounds.Top}{(Internal ? " internal" : "")}{(Primary ? " primary" : "")}";
}

/// <summary>A display's own brightness control: the laptop panel through WMI, or a monitor over DDC/CI.</summary>
public interface IBrightness
{
    /// <summary>"Brightness control" (laptop panel) or "DDC/CI" (external monitor), for the settings.</summary>
    string Kind { get; }
    /// <summary>The brightness in percent, or null when it couldn't be read. Slow: never on the UI thread.</summary>
    int? Get();
    /// <summary>Sets the brightness in percent; false when the display refused. Slow: never on the UI thread.</summary>
    bool Set(int percent);
    /// <summary>
    /// The level Windows should bring back by itself when the charger goes in (<paramref name="battery"/> false) or
    /// out: it keeps one for each, and setting the brightness writes both. Null: the same for both.
    /// </summary>
    void Standby(int? level, bool battery) { }
    /// <summary>How many steps a fade may take on this hardware (DDC/CI writes are slow and some monitors store each one).</summary>
    int MaxFadeSteps { get; }
}

/// <summary>A black, click-through window over a whole display, for displays without a brightness control.</summary>
public interface IOverlay : IDisposable
{
    /// <summary>0 shows nothing (and the window is hidden), 1 is black.</summary>
    void SetDarkness(double darkness);
    void Move(RECT bounds);
    /// <summary>Back above every other always-on-top window (the taskbar after a click, a notification).</summary>
    void Raise();
}

/// <summary>Everything the engine asks Windows. The real one is <see cref="RealSystem"/>; tests use a fake.</summary>
public interface ISystem
{
    /// <summary>Milliseconds (wrapping) of the last input anywhere: GetLastInputInfo.</summary>
    uint LastInputTick { get; }
    POINT Cursor { get; }
    /// <summary>The display holding the window with the keyboard, or 0.</summary>
    nint ForegroundMonitor { get; }
    /// <summary>The displays a full-screen window (a game, a video, a slideshow) fills, focused or not.</summary>
    HashSet<nint> FullscreenMonitors();
    /// <summary>Some app asks Windows to keep the screen on (a video player does).</summary>
    bool DisplayRequired { get; }
    /// <summary>Running on battery; null when the power source isn't known.</summary>
    bool? OnBattery { get; }
    bool HasBattery { get; }
    /// <summary>Windows' energy saver is on (it lowers the brightness by itself).</summary>
    bool EnergySaver { get; }
    List<DisplayInfo> Displays();
    /// <summary>The display's own brightness control, or null if it has none. Slow: called off the UI thread.</summary>
    IBrightness Brightness(DisplayInfo d);
    IOverlay Overlay(DisplayInfo d);
}
