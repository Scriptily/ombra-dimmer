using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ombra.App;

namespace Ombra.Engine;

/// <summary>A display's line in the journal.</summary>
public sealed class JournalEntry
{
    /// <summary>The brightness to go back to.</summary>
    public int Normal { get; set; }
    /// <summary>When it was put back; null while the display is still turned down.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DateTime? Back { get; set; }
}

/// <summary>
/// The brightness each display had before Ombra turned it down, on disk for as long as it's down, and for a
/// couple of minutes after.
///
/// A display's own brightness outlives the app: if Ombra is ended while a monitor is dimmed (killed,
/// crashed, the PC lost power), Windows and the monitor keep that low level, through restarts too. So the
/// level to put back is written here before the first step down, and the next start (or the uninstaller) puts
/// back whatever is still listed. An overlay needs none of this: it goes with the process.
///
/// Putting it back isn't the end of it. Windows keeps a laptop's brightness in the registry, in memory first
/// and on disk some time later: a PC that crashed seconds after waking up came back at the dimmed level, with
/// nothing listed here any more to say so. So the line stays for <see cref="Keep"/>, marked as put back, and
/// counts only if Windows has started since and the display is darker than it was left.
/// </summary>
public static partial class Journal
{
    static readonly object gate = new();
    public static string File = Paths.Journal;
    /// <summary>How long after a display is back its line stays: Windows writes the registry to disk within about a minute.</summary>
    public const double Keep = 120;
    /// <summary>When Windows started.</summary>
    public static Func<DateTime> Booted = () => DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    public static Dictionary<string, JournalEntry> Entries()
    {
        lock (gate)
        {
            var d = new Dictionary<string, JournalEntry>();
            try
            {
                if (!System.IO.File.Exists(File)) return d;
                if (Shared.Vault.ReadText(File) is not { } text) return d;
                using var doc = JsonDocument.Parse(text);
                foreach (var p in doc.RootElement.EnumerateObject())
                    // 1.2 and older wrote the level alone
                    d[p.Name] = p.Value.ValueKind == JsonValueKind.Number ? new JournalEntry { Normal = p.Value.GetInt32() } : p.Value.Deserialize(ConfigJson.Default.JournalEntry);
                return d;
            }
            catch (Exception ex) { Log.W("journal", "unreadable, ignored: " + ex.Message); return new(); }
        }
    }

    /// <summary>The displays still turned down, and the level each goes back to.</summary>
    public static Dictionary<string, int> Read() => Entries().Where(e => e.Value.Back == null).ToDictionary(e => e.Key, e => e.Value.Normal);

    /// <summary>The display is about to be turned down from this level; null forgets it.</summary>
    public static void Set(string key, int? normal) => Change(d =>
    {
        if (normal is not int n) return d.Remove(key);
        d[key] = new JournalEntry { Normal = n };
        return true;
    });

    /// <summary>The display is back at this level: its line stays a while longer (on the UI thread).</summary>
    public static void PutBack(string key, int normal)
    {
        var at = DateTime.UtcNow;
        Change(d => { d[key] = new JournalEntry { Normal = normal, Back = at }; return true; });
        Ui.After(Keep, () => Change(d => d.TryGetValue(key, out var e) && e.Back == at && d.Remove(key)));
    }

    /// <summary>Quitting: nothing would be here to clear the lines of displays already back.</summary>
    public static void DropBack() => Change(d =>
    {
        var back = d.Where(e => e.Value.Back != null).Select(e => e.Key).ToList();
        foreach (var k in back) d.Remove(k);
        return back.Count > 0;
    });

    /// <summary>
    /// What a display found at <paramref name="level"/> should be put back to: the level it had if it was never put
    /// back; if it was, only when Windows has started since and lost that (it's darker than it was left).
    /// </summary>
    public static int? Owed(JournalEntry e, int? level)
    {
        if (e.Back is not DateTime at) return e.Normal;
        return at < Booted() && level is int v && v < e.Normal - 1 ? e.Normal : null;
    }

    static void Change(Func<Dictionary<string, JournalEntry>, bool> change)
    {
        lock (gate)
        {
            var d = Entries();
            if (!change(d)) return;
            try
            {
                if (d.Count == 0) { System.IO.File.Delete(File); return; }
                string tmp = File + ".tmp";
                // all the way to the disk: it's for when the PC stops without warning
                using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                {
                    f.Write(Shared.Vault.Seal(JsonSerializer.Serialize(d, ConfigJson.Default.DictionaryStringJournalEntry)));
                    f.Flush(true);
                }
                if (!MoveFileExW(tmp, File, REPLACE_EXISTING | WRITE_THROUGH)) System.IO.File.Move(tmp, File, true);
            }
            catch (Exception ex) { Log.W("journal", "couldn't write: " + ex.Message); }
        }
    }

    const uint REPLACE_EXISTING = 1, WRITE_THROUGH = 8;
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileExW(string from, string to, uint flags);
}
