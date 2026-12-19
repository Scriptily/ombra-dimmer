using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ombra.App;

/// <summary>How long until a display dims, and how far, for one power source.</summary>
public sealed class Profile
{
    /// <summary>Seconds of no activity before the display dims.</summary>
    public double DimAfter { get; set; } = 120;
    /// <summary>Dimmed brightness, in percent of the brightness it had (30 = a third as bright).</summary>
    public int DimLevel { get; set; } = 30;
    /// <summary>A second, deeper stage after a longer wait.</summary>
    public bool Deep { get; set; } = true;
    /// <summary>Seconds of no activity, counted from the last activity (not from the first dim), before the deeper stage.</summary>
    public double DeepAfter { get; set; } = 600;
    public int DeepLevel { get; set; } = 10;
    /// <summary>The laptop screen's own brightness on this power source (see <see cref="Config.SetBrightness"/>); null until chosen.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Bright { get; set; }

    public Profile Clone() => (Profile)MemberwiseClone();

    public void Normalize()
    {
        DimAfter = Math.Clamp(double.IsFinite(DimAfter) ? DimAfter : 120, Config.MinWait, Config.MaxWait);
        if (!double.IsFinite(DeepAfter)) DeepAfter = 600;
        // pushed below the first wait: the next step of the slider after it, not an odd "2.2 min"
        if (DeepAfter < DimAfter + Config.MinGap) DeepAfter = Config.WaitStops.FirstOrDefault(s => s >= DimAfter + Config.MinGap, DimAfter + 60);
        DeepAfter = Math.Min(DeepAfter, Config.MaxWait + Config.MinGap);
        DimLevel = Math.Clamp(DimLevel, 5, 90);
        // the deeper stage is darker than the first, or it isn't a deeper stage
        DeepLevel = Math.Clamp(DeepLevel, 0, Math.Max(0, DimLevel - 5));
        if (Bright is int b) Bright = Math.Clamp(b, 5, 100);   // never a black screen
    }
}

/// <summary>A display's own settings, kept by its <see cref="Engine.DisplayInfo.Key"/>.</summary>
public sealed class DisplayPrefs
{
    /// <summary>Dim this display (only read when "Dim all displays" is off).</summary>
    public bool Dim { get; set; } = true;
    /// <summary>"auto" uses the display's own brightness when it has one, "overlay" always draws a dark layer.</summary>
    public string Method { get; set; } = "auto";
    /// <summary>The name it had when last seen, for the log.</summary>
    public string Name { get; set; } = "";
}

/// <summary>
/// Everything a person can set. Saved as JSON in the data folder; unknown or broken values fall back to
/// the defaults rather than stopping the app (an edited file must never leave a screen dark).
/// </summary>
public sealed class Config
{
    public const double MinWait = 10, MaxWait = 4 * 3600, MinGap = 10;
    /// <summary>The waits the settings offer, in seconds.</summary>
    public static readonly double[] WaitStops = { 15, 30, 45, 60, 90, 120, 180, 240, 300, 420, 600, 900, 1200, 1800, 2700, 3600, 5400, 7200 };

    public int Version { get; set; } = 2;
    /// <summary>Plugged in, or always when there's no battery or <see cref="UseBatteryProfile"/> is off.</summary>
    public Profile Plugged { get; set; } = new();
    public Profile Battery { get; set; } = new() { DimAfter = 60, DimLevel = 20, DeepAfter = 300, DeepLevel = 5 };
    public bool UseBatteryProfile { get; set; } = true;
    /// <summary>
    /// Set the laptop screen's brightness when the charger goes in or out. Windows keeps a level for each too, but
    /// writes both whenever an app sets the brightness, so with Ombra dimming they end up the same.
    /// </summary>
    public bool SetBrightness { get; set; }
    /// <summary>"gentle", "quick" or "none": how dimming fades out. Waking always fades in quickly.</summary>
    public string Fade { get; set; } = "gentle";
    /// <summary>Only read from settings saved before each display had its own switch (then: "dim all of them").</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AllDisplays { get; set; }
    public Dictionary<string, DisplayPrefs> Displays { get; set; } = new();
    /// <summary>Activity on one display doesn't keep the others awake.</summary>
    public bool EachDisplayOnItsOwn { get; set; } = true;
    /// <summary>
    /// Keep a display awake while anything full screen fills it, even with nothing playing. Off by default: a
    /// playing video or a game already asks Windows to keep the screen on (<see cref="AwakeForVideo"/>), and a
    /// paused video left full screen is exactly what wears an OLED screen.
    /// </summary>
    public bool AwakeForFullscreen { get; set; }
    public bool AwakeForVideo { get; set; } = true;
    public bool StartWithWindows { get; set; } = true;
    public bool AutoUpdate { get; set; } = true;

    public Profile Active(bool onBattery) => onBattery && UseBatteryProfile ? Battery : Plugged;

    /// <summary>The brightness the laptop's screen should have on this power source, or null to leave it alone.</summary>
    public int? Bright(bool? onBattery) => !SetBrightness || !UseBatteryProfile || onBattery is not bool b ? null : (b ? Battery : Plugged).Bright;

    [JsonIgnore] public double FadeOutSeconds => Fade switch { "none" => 0, "quick" => 0.6, _ => 2.0 };
    public const double FadeInSeconds = 0.25;

    public DisplayPrefs Prefs(string key)
    {
        if (key == null) return new DisplayPrefs();
        if (!Displays.TryGetValue(key, out var p)) Displays[key] = p = new DisplayPrefs();
        return p;
    }

    /// <summary>Whether this display is one Ombra dims.</summary>
    public bool Dims(string key) => !Displays.TryGetValue(key ?? "", out var p) || p.Dim;

    public Config Clone()
    {
        var c = (Config)MemberwiseClone();
        c.Plugged = Plugged.Clone(); c.Battery = Battery.Clone();
        c.Displays = Displays.ToDictionary(kv => kv.Key, kv => new DisplayPrefs { Dim = kv.Value.Dim, Method = kv.Value.Method, Name = kv.Value.Name });
        return c;
    }

    public void Normalize()
    {
        Plugged ??= new(); Battery ??= new();
        // settings from before version 2 kept a paused full-screen video awake by default
        if (Version < 2) { AwakeForFullscreen = false; Version = 2; }
        // "dim all displays" became a switch on each display: all of them on, as it was
        Displays ??= new();
        if (AllDisplays == true) foreach (var p in Displays.Values) if (p != null) p.Dim = true;
        AllDisplays = null;
        Plugged.Normalize(); Battery.Normalize();
        if (Fade is not ("gentle" or "quick" or "none")) Fade = "gentle";
        Displays ??= new();
        foreach (var k in Displays.Keys.ToList())
        {
            var p = Displays[k];
            if (string.IsNullOrEmpty(k) || p == null) { Displays.Remove(k); continue; }
            if (p.Method is not ("auto" or "overlay")) p.Method = "auto";
            p.Name ??= "";
        }
    }

    public static Config Load(string path)
    {
        Config c = null;
        try
        {
            if (File.Exists(path)) c = JsonSerializer.Deserialize(File.ReadAllText(path), ConfigJson.Default.Config);
        }
        catch (Exception ex)
        {
            // a broken file is kept aside, never silently thrown away
            Log.W("config", "settings file unreadable, using defaults: " + ex.Message);
            try { File.Copy(path, path + ".broken", true); } catch { }
        }
        c ??= new Config();
        c.Normalize();
        return c;
    }

    public void Save(string path)
    {
        try
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, ConfigJson.Default.Config));
            File.Move(tmp, path, true);
        }
        catch (Exception ex) { Log.W("config", "couldn't save settings: " + ex.Message); }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(Config))]
[JsonSerializable(typeof(Dictionary<string, Engine.JournalEntry>))]
public partial class ConfigJson : JsonSerializerContext { }
