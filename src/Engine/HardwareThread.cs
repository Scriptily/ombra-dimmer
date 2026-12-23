using Ombra.App;

namespace Ombra.Engine;

/// <summary>
/// One thread per display with a brightness control. WMI and DDC/CI calls block for tens of milliseconds
/// (a monitor that's slow to answer, for seconds), so they never run on the UI thread, and each display
/// gets its own so one slow monitor never holds up another.
///
/// It's also why quitting and sign-out work: Windows sends WM_ENDSESSION, and inside a sent message COM
/// refuses the outgoing call WMI needs (RPC_E_CANTCALLOUT_ININPUTSYNCCALL). The window procedure only
/// waits; the call itself runs here.
/// </summary>
public sealed class HardwareThread : IHardwareQueue
{
    readonly IBrightness dev;
    readonly string name;
    readonly object gate = new();
    readonly Queue<(bool read, int pct, Action<int?> readDone, Action<bool> setDone, ManualResetEventSlim wait, bool[] result)> jobs = new();
    readonly Thread thread;
    bool stop;
    (int? level, bool battery)? standby;

    public HardwareThread(IBrightness device, string displayName)
    {
        dev = device; name = displayName;
        thread = new Thread(Run) { IsBackground = true, Name = "brightness " + displayName };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    /// <summary>A call slower than this is logged: a panel answers in about 20 ms, a monitor in about 50.</summary>
    public const double SlowMs = 400;
    long startedAt; string doing; bool saidStuck;

    /// <summary>Sets closer together than this (ms) are one change, as in a fade.</summary>
    const double SameChangeMs = 500;
    long lastSet;

    /// <summary>
    /// A graphics driver can take the whole PC down as the brightness changes. With this on disk before the first
    /// step, the log can tell whether that's what Ombra was doing.
    /// </summary>
    void SayFirst(int pct)
    {
        if (lastSet == 0 || System.Diagnostics.Stopwatch.GetElapsedTime(lastSet).TotalMilliseconds > SameChangeMs)
            Log.First("brightness", $"{name}: changing it, {pct}% first");
    }

    /// <summary>A call that never returns would leave no trace: the next one to queue behind it says so (under the lock).</summary>
    void SayIfStuck()
    {
        if (startedAt == 0 || saidStuck) return;
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
        if (ms < 2000) return;
        saidStuck = true;
        Log.W("brightness", $"{name}: {doing} hasn't answered for {ms / 1000:0.0} s");
    }

    public int Pending { get { lock (gate) return jobs.Count; } }

    public void Read(Action<int?> done) { lock (gate) { SayIfStuck(); jobs.Enqueue((true, 0, done, null, null, null)); Monitor.Pulse(gate); } }
    public void Set(int percent, Action<bool> done = null) { lock (gate) { SayIfStuck(); jobs.Enqueue((false, percent, null, done, null, null)); Monitor.Pulse(gate); } }

    /// <summary>Before anything still queued, and kept by the device for every set after it.</summary>
    public void Standby(int? level, bool battery) { lock (gate) { standby = (level, battery); Monitor.Pulse(gate); } }

    public bool SetAndWait(int percent, int timeoutMs)
    {
        var ev = new ManualResetEventSlim(false); var res = new bool[1];
        lock (gate)
        {
            // anything still queued is out of date now
            SayIfStuck();
            jobs.Clear();
            jobs.Enqueue((false, percent, null, null, ev, res));
            Monitor.Pulse(gate);
        }
        return ev.Wait(timeoutMs) && res[0];
    }

    void Run()
    {
        while (true)
        {
            (bool read, int pct, Action<int?> readDone, Action<bool> setDone, ManualResetEventSlim wait, bool[] result) job;
            (int? level, bool battery)? keep;
            lock (gate)
            {
                while (jobs.Count == 0 && standby == null && !stop) Monitor.Wait(gate);
                keep = standby; standby = null;
            }
            if (keep is var (level, battery)) try { dev.Standby(level, battery); } catch (Exception ex) { Log.D("brightness", $"{name}: {ex.Message}"); }
            lock (gate)
            {
                if (jobs.Count == 0 && !stop) continue;
                if (stop && jobs.Count == 0) break;
                job = jobs.Dequeue();
                // a set with newer sets behind it is skipped (unless someone is waiting on it)
                if (!job.read && job.wait == null && job.setDone == null && jobs.Count > 0 && jobs.Peek() is { read: false } next) { continue; }
                startedAt = System.Diagnostics.Stopwatch.GetTimestamp(); doing = job.read ? "reading it" : $"setting {job.pct}%"; saidStuck = false;
            }
            try
            {
                if (job.read)
                {
                    int? v = null;
                    try { v = dev.Get(); } catch (Exception ex) { Log.D("brightness", $"{name}: read failed: {ex.Message}"); }
                    var cb = job.readDone; Ui.Post(() => cb?.Invoke(v));
                }
                else
                {
                    bool ok = false;
                    SayFirst(job.pct);
                    try { ok = dev.Set(job.pct); } catch (Exception ex) { Log.D("brightness", $"{name}: set {job.pct}% failed: {ex.Message}"); }
                    lastSet = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (job.result != null) job.result[0] = ok;
                    job.wait?.Set();
                    if (job.setDone != null) { var cb = job.setDone; Ui.Post(() => cb(ok)); }
                }
            }
            catch (Exception ex) { Log.E("brightness", name + " job failed", ex); job.wait?.Set(); }
            lock (gate)
            {
                double ms = System.Diagnostics.Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
                startedAt = 0;
                if (ms >= SlowMs) Log.W("brightness", $"{name}: {doing} took {ms:0} ms");
            }
        }
        // let go of here, with nothing using it: from the UI thread it could be freed in the middle of a call
        try { (dev as IDisposable)?.Dispose(); } catch (Exception ex) { Log.D("brightness", $"{name}: {ex.Message}"); }
    }

    /// <summary>Finishes what's queued, then lets go of the display's control. Doesn't wait for it.</summary>
    public void Dispose() { lock (gate) { stop = true; Monitor.Pulse(gate); } }
}
