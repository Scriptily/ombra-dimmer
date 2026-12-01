using System.Text.Json;
using Ombra.App;

namespace Ombra.Engine;

/// <summary>
/// The brightness each display had before Ombra turned it down, on disk for as long as it's down.
///
/// A display's own brightness outlives the app: if Ombra is ended while a monitor is dimmed (killed,
/// crashed, the PC lost power), Windows and the monitor keep that low level, through restarts too. So the
/// level to put back is written here before the first step down and removed once it's back, and the next
/// start (or the uninstaller) puts back whatever is still listed. An overlay needs none of this: it goes
/// with the process.
/// </summary>
public static class Journal
{
    static readonly object gate = new();
    public static string File = Paths.Journal;

    public static Dictionary<string, int> Read()
    {
        lock (gate)
        {
            try { return System.IO.File.Exists(File) ? JsonSerializer.Deserialize(System.IO.File.ReadAllText(File), ConfigJson.Default.DictionaryStringInt32) ?? new() : new(); }
            catch (Exception ex) { Log.W("journal", "unreadable, ignored: " + ex.Message); return new(); }
        }
    }

    public static void Set(string key, int? normal)
    {
        lock (gate)
        {
            var d = Read();
            if (normal is int n) d[key] = n; else if (!d.Remove(key)) return;
            try
            {
                if (d.Count == 0) { System.IO.File.Delete(File); return; }
                string tmp = File + ".tmp";
                System.IO.File.WriteAllText(tmp, JsonSerializer.Serialize(d, ConfigJson.Default.DictionaryStringInt32));
                System.IO.File.Move(tmp, File, true);
            }
            catch (Exception ex) { Log.W("journal", "couldn't write: " + ex.Message); }
        }
    }
}
