using Ombra.App;
using Ombra.Engine;
using Ombra.Native;

namespace Ombra.Tests;

/// <summary>Time that only moves when a scenario says so, firing the UI timers and posts as the real loop does.</summary>
public sealed class FakeClock : IClock
{
    public double Now { get; set; } = 1000;
    public DateTime Wall { get; set; } = new DateTime(2026, 12, 1, 15, 0, 0);

    public void Advance(double seconds, double step = 0.01)
    {
        double end = Now + seconds;
        while (Now < end - 1e-9)
        {
            Now += Math.Min(step, end - Now);
            Wall = Wall.AddSeconds(step);
            Ui.Drain(); Ui.RunTimers(); Ui.Drain();
        }
        Ui.Drain(); Ui.RunTimers(); Ui.Drain();
    }
}

/// <summary>A display's brightness control: what was set, in order, and whether reads work.</summary>
public sealed class FakeBrightness : IBrightness
{
    public int Level;
    public bool ReadFails, SetFails;
    public readonly List<int> Sets = new();
    public int Reads;
    public string Kind { get; set; } = "Brightness control";
    public int MaxFadeSteps { get; set; } = 40;
    /// <summary>Seconds a panel takes to report a new level (it animates): until then it reports the old one.</summary>
    public double Lag;
    int was; double setAt = double.NegativeInfinity;
    /// <summary>The panel only has levels in steps of this much (0 for any level): what's written is rounded down to one.</summary>
    public int Steps;
    /// <summary>The monitor accepts every write and changes nothing.</summary>
    public bool IgnoresWrites;
    /// <summary>Percent a second the panel glides at to a new level, reporting where it is on the way (0: at once).</summary>
    public double Speed;
    double from;
    double Gliding() { double left = Level - from, gone = Speed * (Ui.Clock.Now - setAt); return Math.Abs(left) <= gone ? Level : from + Math.Sign(left) * gone; }
    /// <summary>What Windows has stored for each power source: setting the brightness writes both.</summary>
    public int StoredAc, StoredDc;
    (int level, bool battery)? standby;
    public void Standby(int? level, bool battery) { standby = level is int v ? (v, battery) : null; Store(); }
    void Store() { if (standby is var (v, battery)) { if (battery) StoredDc = v; else StoredAc = v; } }
    /// <summary>The charger switched, and Windows brings back what it stored.</summary>
    public void WindowsRestores(bool battery) { int v = battery ? StoredDc : StoredAc; if (Speed > 0) from = Gliding(); setAt = Ui.Clock.Now; Level = StoredAc = StoredDc = v; Store(); }
    public FakeBrightness(int level) { Level = StoredAc = StoredDc = level; from = level; }
    public int? Get() { Reads++; return ReadFails ? null : Speed > 0 ? (int)Math.Round(Gliding()) : Ui.Clock.Now - setAt < Lag ? was : Level; }
    public bool Set(int p)
    {
        if (SetFails) return false;
        Sets.Add(p);
        if (IgnoresWrites) return true;
        if (Ui.Clock.Now - setAt >= Lag) was = Level;
        if (Speed > 0) from = Gliding();
        setAt = Ui.Clock.Now;
        Level = Steps > 0 ? p / Steps * Steps : p;
        StoredAc = StoredDc = p; Store();
        return true;
    }
}

public sealed class FakeOverlay : IOverlay
{
    public double Darkness;
    public readonly List<double> History = new();
    public bool Disposed;
    public RECT Bounds;
    public void SetDarkness(double d) { Darkness = d; History.Add(d); }
    public void Move(RECT b) => Bounds = b;
    public int Raises;
    public void Raise() => Raises++;
    public void Dispose() => Disposed = true;
}

/// <summary>The hardware queue, run at once on the calling thread; results come back through Ui.Post like the real one.</summary>
public sealed class InlineQueue(IBrightness dev) : IHardwareQueue
{
    public int Pending => 0;
    public void Read(Action<int?> done) { int? v = dev.Get(); Ui.Post(() => done(v)); }
    public void Set(int p, Action<bool> done = null) { bool ok = dev.Set(p); if (done != null) Ui.Post(() => done(ok)); }
    public bool SetAndWait(int p, int timeoutMs) => dev.Set(p);
    public void Standby(int? level, bool battery) => dev.Standby(level, battery);
    public void Dispose() { }
}

/// <summary>A display whose reads never come back (a hung DDC/CI bus); writes still work.</summary>
public sealed class HungQueue(IBrightness dev) : IHardwareQueue
{
    public int Pending => 0;
    public void Read(Action<int?> done) { }
    public void Set(int p, Action<bool> done = null) => dev.Set(p);
    public bool SetAndWait(int p, int timeoutMs) => dev.Set(p);
    public void Dispose() { }
}

/// <summary>A desk of displays, a pointer, a keyboard, a battery, as a scenario arranges them.</summary>
public sealed class FakeSystem : ISystem
{
    public uint Tick = 5000;
    public POINT Pointer = new(100, 100);
    public nint Fg;
    public HashSet<nint> Fullscreen = new();
    public bool Video;
    public bool? Battery = false;
    public bool Has = true;
    public readonly List<(DisplayInfo info, FakeBrightness hw)> Desk = new();
    /// <summary>A display's brightness control as the next probe will find it (a monitor switched on later).</summary>
    public void SetHardware(string key, FakeBrightness hw) { int i = Desk.FindIndex(d => d.info.Key == key); Desk[i] = (Desk[i].info, hw); }
    public readonly Dictionary<string, FakeOverlay> Overlays = new();
    public int Probes;

    public uint LastInputTick => Tick;
    /// <summary>Windows won't say where the pointer is (or anything else that throws in the middle of a look).</summary>
    public bool Broken;
    public POINT Cursor => Broken ? throw new InvalidOperationException("no pointer") : Pointer;
    public nint ForegroundMonitor => Fg;
    public HashSet<nint> FullscreenMonitors() => new(Fullscreen);
    public bool DisplayRequired => Video;
    public bool? OnBattery => Battery;
    public bool HasBattery => Has;
    public bool Saver;
    public bool EnergySaver => Saver;
    public List<DisplayInfo> Displays() => Desk.Select(d => d.info).ToList();
    public IBrightness Brightness(DisplayInfo d) { Probes++; return Desk.FirstOrDefault(x => x.info.Key == d.Key).hw; }
    public IOverlay Overlay(DisplayInfo d) => Overlays[d.Key] = new FakeOverlay { Bounds = d.Bounds };

    /// <summary>Adds a display to the right of the others.</summary>
    public DisplayInfo Add(string key, string name, FakeBrightness hw, bool internalPanel = false, int w = 1920, int h = 1080)
    {
        int left = Desk.Count == 0 ? 0 : Desk.Max(d => d.info.Bounds.Right);
        var info = new DisplayInfo { Key = key, Name = name, Internal = internalPanel, Monitor = 100 + Desk.Count, Bounds = new RECT(left, 0, left + w, h), Primary = Desk.Count == 0 };
        Desk.Add((info, hw));
        return info;
    }

    /// <summary>The pointer moves to a point (and that's input).</summary>
    public void MoveTo(int x, int y) { Pointer = new POINT(x, y); Tick += 16; }
    /// <summary>Input with the pointer standing still (a click, the wheel).</summary>
    public void Click() => Tick += 16;
}
