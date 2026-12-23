using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace Ombra.App;

public enum LogLevel { Debug, Info, Warn, Error }

/// <summary>
/// Verbose, rotating log in the data folder (ombra.log, 1 MB x 4; see Paths).
/// Writes go through a queue to a background thread so a slow disk can never
/// stall a frame; Error lines and crash reports are flushed synchronously so the
/// last thing that happened before a crash is always on disk. Everything written
/// goes past Windows' own cache: when the whole PC goes down, what's still in
/// there is lost, and those are the lines that say why.
///
/// It stays readable, unlike the rest of what Ombra keeps: it's what goes into a bug report. So it leaves out who
/// it came from: the Windows account's folder and the computer's name are replaced wherever they'd appear.
/// </summary>
public static class Log
{
    static readonly BlockingCollection<string> queue = new(new ConcurrentQueue<string>(), 4096);
    static string path;
    static Thread writer;
    public static LogLevel MinLevel = LogLevel.Debug;
    public static bool Echo;              // also write to stdout (tests, --console)
    public static Action<string> Sink;    // tests capture lines here
    const long MaxBytes = 1 << 20;
    const int Keep = 4;
    internal static readonly object fileLock = new();

    public static string FilePath => path;

    static (string value, string placeholder)[] hidden = Array.Empty<(string, string)>();

    /// <summary>The text with what names the user or the PC replaced.</summary>
    public static string Scrub(string s)
    {
        foreach (var (value, placeholder) in hidden) s = s.Replace(value, placeholder, StringComparison.OrdinalIgnoreCase);
        return s;
    }

    /// <summary>The logs written before that was left out are put right too.</summary>
    internal static void ScrubOld(string folder)
    {
        string[] files;
        try { files = Directory.GetFiles(folder, "*.log*"); } catch { return; }
        foreach (var f in files)
            lock (fileLock)   // a line written meanwhile would be lost
            {
                try
                {
                    string was = File.ReadAllText(f), now = Scrub(was);
                    if (now != was) File.WriteAllText(f, now, new UTF8Encoding(false));
                }
                catch (Exception ex) { Debug.WriteLine("couldn't clean an old log: " + ex.Message); }   // one in use doesn't keep the rest from it
            }
    }

    internal static void Hide(string home, string machine) =>
        hidden = new[] { (home, "%USERPROFILE%"), (machine, "<pc>") }.Where(h => h.Item1?.Length >= 3).ToArray();

    public static void Init(string file)
    {
        path = file;
        Hide(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.MachineName);
        writer = new Thread(Pump) { IsBackground = true, Name = "log", Priority = ThreadPriority.BelowNormal };
        writer.Start();
    }

    public static void D(string area, string msg) => Write(LogLevel.Debug, area, msg);
    public static void I(string area, string msg) => Write(LogLevel.Info, area, msg);
    public static void W(string area, string msg) => Write(LogLevel.Warn, area, msg);
    public static void E(string area, string msg, Exception ex = null) => Write(LogLevel.Error, area, ex == null ? msg : $"{msg}: {Describe(ex)}");

    public static string Describe(Exception ex)
    {
        var sb = new StringBuilder();
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (sb.Length > 0) sb.Append(" <- ");
            sb.Append(e.GetType().Name).Append(" 0x").Append(e.HResult.ToString("X8")).Append(": ").Append(e.Message.Trim());
        }
        if (ex.StackTrace != null) sb.Append('\n').Append(ex.StackTrace);
        return sb.ToString();
    }

    public static void Write(LogLevel level, string area, string msg)
    {
        if (level < MinLevel) return;
        string tag = level switch { LogLevel.Debug => "DBG", LogLevel.Info => "INF", LogLevel.Warn => "WRN", _ => "ERR" };
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {tag} [{area,-10}] {Scrub(msg)}";
        Sink?.Invoke(line);
        if (Echo) Console.WriteLine(line);
        if (path == null) return;
        if (level == LogLevel.Error) { Flush(); AppendNow(line); return; }
        queue.TryAdd(line);
    }

    /// <summary>
    /// For the line that comes before something a driver might not survive: back once it's on disk, or after
    /// <paramref name="patience"/> ms, as a disk that's asleep mustn't hold up what the line is about.
    /// </summary>
    public static void First(string area, string msg, int patience = 50)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} DBG [{area,-10}] {Scrub(msg)}";
        Sink?.Invoke(line);
        if (Echo) Console.WriteLine(line);
        if (path == null) return;
        var there = new ManualResetEventSlim(false);
        ThreadPool.QueueUserWorkItem(_ => { Flush(); AppendNow(line); there.Set(); });
        there.Wait(patience);
    }

    /// <summary>Synchronous write for crash handlers, where the writer thread may never run again.</summary>
    public static void Crash(string what, Exception ex)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} ERR [crash     ] {Scrub($"{what}: {(ex == null ? "(no exception)" : Describe(ex))}")}";
        Sink?.Invoke(line);
        if (Echo) Console.WriteLine(line);
        if (path != null) { Flush(); AppendNow(line); }
    }

    public static void Flush()
    {
        while (queue.TryTake(out var l)) AppendNow(l);
    }

    static void Pump()
    {
        foreach (var line in queue.GetConsumingEnumerable())
        {
            var sb = new StringBuilder(line).Append('\n');
            while (sb.Length < 64 * 1024 && queue.TryTake(out var more)) sb.Append(more).Append('\n');
            AppendRaw(sb.ToString());
        }
    }

    static void AppendNow(string line) => AppendRaw(line + "\n");

    static void AppendRaw(string text)
    {
        lock (fileLock)
        {
            try
            {
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > MaxBytes) Rotate();
                using var f = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, 1);
                f.Write(Encoding.UTF8.GetBytes(text));
                f.Flush(true);
            }
            catch (Exception ex) { Debug.WriteLine("log write failed: " + ex.Message); }
        }
    }

    static void Rotate()
    {
        try
        {
            for (int i = Keep - 1; i >= 1; i--)
            {
                string from = i == 1 ? path : $"{path}.{i - 1}", to = $"{path}.{i}";
                if (File.Exists(from)) { File.Copy(from, to, true); }
            }
            File.WriteAllText(path, "");
        }
        catch { }
    }
}
