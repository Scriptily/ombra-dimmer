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

    public HardwareThread(IBrightness device, string displayName)
    {
        dev = device; name = displayName;
        thread = new Thread(Run) { IsBackground = true, Name = "brightness " + displayName };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    public int Pending { get { lock (gate) return jobs.Count; } }

    public void Read(Action<int?> done) { lock (gate) { jobs.Enqueue((true, 0, done, null, null, null)); Monitor.Pulse(gate); } }
    public void Set(int percent, Action<bool> done = null) { lock (gate) { jobs.Enqueue((false, percent, null, done, null, null)); Monitor.Pulse(gate); } }

    public bool SetAndWait(int percent, int timeoutMs)
    {
        var ev = new ManualResetEventSlim(false); var res = new bool[1];
        lock (gate)
        {
            // anything still queued is out of date now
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
            lock (gate)
            {
                while (jobs.Count == 0 && !stop) Monitor.Wait(gate);
                if (stop && jobs.Count == 0) return;
                job = jobs.Dequeue();
                // a set with newer sets behind it is skipped (unless someone is waiting on it)
                if (!job.read && job.wait == null && job.setDone == null && jobs.Count > 0 && jobs.Peek() is { read: false } next) { continue; }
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
                    try { ok = dev.Set(job.pct); } catch (Exception ex) { Log.D("brightness", $"{name}: set {job.pct}% failed: {ex.Message}"); }
                    if (job.result != null) job.result[0] = ok;
                    job.wait?.Set();
                    if (job.setDone != null) { var cb = job.setDone; Ui.Post(() => cb(ok)); }
                }
            }
            catch (Exception ex) { Log.E("brightness", name + " job failed", ex); job.wait?.Set(); }
        }
    }

    public void Dispose()
    {
        lock (gate) { stop = true; Monitor.Pulse(gate); }
        (dev as IDisposable)?.Dispose();
    }
}
