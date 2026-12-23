using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ombra.App;

/// <summary>How bright the laptop's screen is, how long until a display dims, and how far, for one power source.</summary>
public sealed class Profile
{
    /// <summary>The laptop screen's brightness on this power source, set at start and when the charger goes in or out; null leaves it alone.</summary>
    public int? Bright { get; set; } = 80;
    /// <summary>Seconds of no activity before the display dims.</summary>
    public double DimAfter { get; set; } = 120;
    /// <summary>Dimmed brightness, in percent: the display's own brightness, not a share of what it had.</summary>
    public int DimLevel { get; set; } = 30;
    /// <summary>A second, deeper stage after a longer wait. Off until someone picks a wait for it.</summary>
    public bool Deep { get; set; }
    /// <summary>Seconds from the first dim to the deeper stage.</summary>
    public double DeepAfter { get; set; } = 600;
    public int DeepLevel { get; set; } = 10;

    public Profile Clone() => (Profile)MemberwiseClone();

    /// <summary>The least two levels differ by: any closer, and the darker one isn't a step of its own.</summary>
    public const int Step = 5;

    public void Normalize()
    {
        DimAfter = Math.Clamp(double.IsFinite(DimAfter) ? DimAfter : 120, Config.MinWait, Config.MaxWait);
        DeepAfter = Math.Clamp(double.IsFinite(DeepAfter) ? DeepAfter : 600, Config.MinWait, Config.MaxWait);
        if (Bright is int b) Bright = Math.Clamp(b, 2 * Step, 100);   // never a black screen, and room below it for both stages
        Fit(100);
    }

    /// <summary>Each level at least a step darker than the one before it: <paramref name="full"/>, the first stage, the deeper one.</summary>
    public void Fit(int full)
    {
        DimLevel = Math.Clamp(DimLevel, Step, Math.Max(Step, full - Step));
        DeepLevel = Math.Clamp(DeepLevel, 0, DimLevel - Step);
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
    public const double MinWait = 10, MaxWait = 4 * 3600;
    /// <summary>The waits the settings offer, in seconds.</summary>
    public static readonly double[] WaitStops = { 15, 30, 45, 60, 90, 120, 180, 240, 300, 420, 600, 900, 1200, 1800, 2700, 3600, 5400, 7200 };

    public int Version { get; set; } = 3;
    /// <summary>Plugged in, or always when there's no battery or <see cref="UseBatteryProfile"/> is off.</summary>
    public Profile Plugged { get; set; } = new();
    public Profile Battery { get; set; } = new() { DimAfter = 60, DimLevel = 20, DeepAfter = 300, DeepLevel = 5 };
    public bool UseBatteryProfile { get; set; } = true;
    /// <summary>Updated from a version without a brightness setting: the one the screen has is still to be read into it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool KeepBright { get; set; }

    /// <summary>The brightness the screen already had becomes the setting, where none has been picked yet.</summary>
    public void Keep(int level) { Plugged.Bright ??= level; Battery.Bright ??= level; KeepBright = false; }
    /// <summary>"gentle", "quick" or "none": how dimming fades out. Waking always fades in quickly.</summary>
    public string Fade { get; set; } = "gentle";
    /// <summary>Only read from settings saved before each display had its own switch (then: "dim all of them").</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AllDisplays { get; set; }
    public Dictionary<string, DisplayPrefs> Displays { get; set; } = new();
    /// <summary>Activity on one display doesn't keep the others awake.</summary>
    public bool EachDisplayOnItsOwn { get; set; } = true;
    /// <summary>Keep a display awake while a video or game plays on it. A paused one doesn't count: left on, it's what wears an OLED screen.</summary>
    public bool AwakeForVideo { get; set; } = true;
    public bool StartWithWindows { get; set; } = true;
    public bool AutoUpdate { get; set; } = true;

    public Profile Active(bool onBattery) => onBattery && UseBatteryProfile ? Battery : Plugged;

    /// <summary>
    /// The brightness the laptop's screen should have on this power source, or null to leave it alone. Windows keeps one
    /// for each too, but writes both whenever an app sets the brightness, so with Ombra dimming they end up the same.
    /// </summary>
    public int? Bright(bool? onBattery) => onBattery is bool b ? Active(b).Bright : null;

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

    /// <summary>The settings in a line, for the log: a bug report says what they were at the time.</summary>
    public string Describe()
    {
        static string P(Profile p) => $"{(p.Bright is int b ? $"{b}%, " : "")}{p.DimLevel}% after {p.DimAfter:0}s{(p.Deep ? $", {p.DeepLevel}% after {p.DeepAfter:0}s more" : "")}";
        return (UseBatteryProfile ? $"plugged in {P(Plugged)}; on battery {P(Battery)}" : $"always {P(Plugged)}")
            + $"; fade {Fade}; displays awake together {(EachDisplayOnItsOwn ? "off" : "on")}; videos and games {(AwakeForVideo ? "on" : "off")}"
            + string.Concat(Displays.Values.Where(d => !d.Dim || d.Method != "auto").Select(d => $"; {d.Name}: {(d.Dim ? d.Method : "off")}"));
    }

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
        // before version 3 the deeper wait was counted from the last activity, not from the first dim
        if (Version < 3)
        {
            foreach (var p in new[] { Plugged, Battery })
            {
                double after = Math.Max(MinWait, p.DeepAfter - p.DimAfter), near = WaitStops.MinBy(s => Math.Abs(s - after));
                p.DeepAfter = Math.Abs(near - after) <= after * 0.1 ? near : after;   // 10 min less 30 s is 10 min on the slider, not 9.5
            }
            // 80% is for a new install: an update doesn't change anyone's screen
            Plugged.Bright = Battery.Bright = null; KeepBright = true;
            Version = 3;
        }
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
        unread = null;
        try
        {
            if (Shared.Vault.ReadText(path) is { } text) c = JsonSerializer.Deserialize(text, ConfigJson.Default.Config);
        }
        catch (Exception ex)
        {
            // a broken file is kept aside, never silently thrown away
            Log.W("config", "settings file unreadable, using defaults: " + ex.Message);
            try { File.Copy(path, path + ".broken", true); } catch { unread = path; }   // another program has it open: done before it's first saved over
        }
        c ??= new Config();
        c.Normalize();
        return c;
    }

    /// <summary>A settings file that couldn't even be copied when it was read: whatever is in it is still to be kept aside.</summary>
    static string unread;

    public void Save(string path)
    {
        try
        {
            if (unread == path) { if (File.Exists(path)) File.Move(path, path + ".broken", true); unread = null; }
            Shared.Vault.WriteText(path, JsonSerializer.Serialize(this, ConfigJson.Default.Config));
        }
        catch (Exception ex) { Log.W("config", "couldn't save settings: " + ex.Message); }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(Config))]
[JsonSerializable(typeof(Dictionary<string, Engine.JournalEntry>))]
public partial class ConfigJson : JsonSerializerContext { }
