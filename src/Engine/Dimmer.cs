using Ombra.App;
using Ombra.Native;

namespace Ombra.Engine;

public enum Stage { Awake, Dim, Deep }

/// <summary>Why a display isn't counting down right now.</summary>
public enum Hold { None, Off, Paused, Locked, Video, Probing, Preview }

/// <summary>A connected display and where it stands.</summary>
public sealed class DisplayState
{
    public DisplayInfo Info;
    public Shade Shade;
    /// <summary>When the display last saw activity (seconds on <see cref="Ui.Clock"/>).</summary>
    public double LastActive;
    public Stage Stage;
    public Hold Hold;
    public bool Probed;
    /// <summary>"Dim now" put it down: a playing video doesn't lift it again, only activity on it does.</summary>
    public bool Forced;
    /// <summary>Seconds until it dims, or null when it won't (held, or already dimmed).</summary>
    public double? DimsIn;
}

/// <summary>
/// Decides, a few times a second, which display should be how bright, and asks each display's
/// <see cref="Shade"/> to get there.
///
/// Activity is read, not hooked: Windows' last-input time says whether anything happened, the pointer's
/// position says on which display, and the keyboard goes to the display holding the window with the focus.
/// No input hooks means none for Windows to drop (it silently removes a low-level hook that's ever slow to
/// answer) and nothing for antivirus to frown at. The keyboard is seen through raw input, which only says
/// that a key was pressed, never which.
/// </summary>
public sealed class Dimmer
{
    readonly ISystem sys;
    readonly Func<Config> cfg;
    readonly Func<IBrightness, DisplayInfo, IHardwareQueue> queues;
    readonly Action<Action> background;
    public readonly List<DisplayState> Displays = new();
    long timer;
    uint lastTick;
    POINT anchor, lastSeen;
    int stillReads;
    bool keySeen;
    double graceUntil = double.NegativeInfinity;
    public bool Locked { get; private set; }
    /// <summary>Paused until this time on <see cref="Ui.Clock"/>; +inf until resumed by hand; -inf when not paused.</summary>
    public double PausedUntil { get; private set; } = double.NegativeInfinity;
    public bool Paused => Ui.Clock.Now < PausedUntil;
    double? previewLevel; string previewKey;
    public event Action Changed;

    /// <summary>A pointer has to travel this far (in pixels, added up) to count: a resting hand's jitter doesn't.</summary>
    public const int JitterPx = 8;
    /// <summary>After "Dim now", input this soon is the hand leaving the mouse, not someone coming back.</summary>
    public const double Grace = 1.5;
    /// <summary>How often activity is read while every display is awake, and while any is dimmed (how fast it wakes).</summary>
    public const double AwakePoll = 1.0, DimPoll = 0.1;

    public Dimmer(ISystem system, Func<Config> config, Func<IBrightness, DisplayInfo, IHardwareQueue> hardwareQueue, Action<Action> runInBackground)
    {
        sys = system; cfg = config; queues = hardwareQueue; background = runInBackground;
    }

    public void Start()
    {
        RestoreJournal();
        power = (sys.OnBattery, sys.EnergySaver);
        lastTick = sys.LastInputTick;
        anchor = lastSeen = sys.Cursor;
        Refresh();
        Schedule(0);
        reprobe = Ui.After(ReprobeEvery, Reprobe);
    }

    long reprobe;
    /// <summary>How often displays without a brightness control are asked again.</summary>
    public const double ReprobeEvery = 600;

    /// <summary>
    /// A monitor that was off or asleep at startup (or had DDC/CI switched off in its menu) didn't answer
    /// then and may now: displays still on the overlay are asked again now and then, while awake.
    /// </summary>
    void Reprobe()
    {
        reprobe = Ui.After(ReprobeEvery, Reprobe);
        foreach (var d in Displays.ToList())
            if (d.Probed && !d.Shade.HasHardware && !d.Shade.Dimmed && !d.Shade.Moving) Probe(d);
    }

    /// <summary>
    /// Brightness left down by a copy of Ombra that never got to put it back (killed, crashed, power cut):
    /// put back first, before anything is read as "the normal level".
    /// </summary>
    void RestoreJournal()
    {
        var left = Journal.Entries();
        if (left.Count == 0) return;
        var now = sys.Displays();
        foreach (var (key, entry) in left)
        {
            var d = now.FirstOrDefault(x => x.Key == key);
            if (d == null) { Log.W("dimmer", $"a display that may be dimmed ({key}) isn't connected; keeping its level for when it is"); continue; }
            IBrightness b = null;
            try { b = sys.Brightness(d); } catch (Exception ex) { Log.W("dimmer", $"{d.Name}: looking for its brightness control failed: {ex.Message}"); }
            if (b == null) continue;
            if (SettleJournal(d, entry, b)) Journal.PutBack(d.Key, entry.Normal);
            (b as IDisposable)?.Dispose();
        }
    }

    /// <summary>
    /// A display with a line in the journal from before: put back to its own level if it's still owed one. True when
    /// it's at its level now; the caller keeps the line a while longer, as Windows may not have this on disk either.
    /// </summary>
    static bool SettleJournal(DisplayInfo d, JournalEntry entry, IBrightness b)
    {
        int? level = null;
        try { level = b.Get(); } catch (Exception ex) { Log.W("dimmer", $"{d.Name}: reading its brightness failed: {ex.Message}"); }
        if (entry.Back != null && level == null) return false;   // it may have lost its level: asked again at the next look
        if (Journal.Owed(entry, level) is int to)
        {
            bool ok = false;
            try { ok = b.Set(to); } catch (Exception ex) { Log.W("dimmer", "putting back a level failed: " + ex.Message); }
            string why = entry.Back == null ? "was left dimmed by an earlier run" : "lost its brightness when Windows stopped without shutting down";
            Log.I("dimmer", $"{d.Name} {why} (at {level?.ToString() ?? "?"}%): put back to {to}%{(ok ? "" : " (failed)")}");
            return ok;
        }
        return true;
    }

    // ---- displays ------------------------------------------------------------------------

    /// <summary>Reads the connected displays again (at start, and when Windows says they changed).</summary>
    public void Refresh()
    {
        List<DisplayInfo> found;
        try { found = sys.Displays(); }
        catch (Exception ex) { Log.E("dimmer", "couldn't list the displays", ex); return; }
        double now = Ui.Clock.Now;
        var c = cfg();
        foreach (var gone in Displays.Where(s => found.All(f => f.Key != s.Info.Key)).ToList())
        {
            Log.I("dimmer", $"display gone: {gone.Info.Name}");
            gone.Shade.Dispose();
            Displays.Remove(gone);
        }
        foreach (var d in found)
        {
            var s = Displays.FirstOrDefault(x => x.Info.Key == d.Key);
            if (s != null)
            {
                bool moved = !s.Info.Bounds.Equals(d.Bounds);
                bool newHandle = s.Info.Monitor != d.Monitor;
                s.Shade.Moved(d); s.Info = d;
                // DDC/CI handles belong to an HMONITOR: a new one needs a new look
                if (newHandle) Probe(s);
                if (moved) Log.I("dimmer", $"display moved: {d}");
                continue;
            }
            Log.I("dimmer", $"display: {d}");
            s = new DisplayState { Info = d, LastActive = now, Shade = new Shade(d, sys.Overlay) };
            s.Shade.Drifted += (sh, v) => { var st = Displays.FirstOrDefault(x => x.Shade == sh); if (st != null) { st.LastActive = Ui.Clock.Now; st.Stage = Stage.Awake; } Changed?.Invoke(); };
            s.Shade.Changed += _ => Changed?.Invoke();
            s.Shade.PowerJustChanged = () => { WatchPower(); return Ui.Clock.Now - powerAt < PowerSettles; };
            s.Shade.EnergySaver = () => sys.EnergySaver;
            s.Shade.ForceOverlay = c.Prefs(d.Key).Method == "overlay";
            c.Prefs(d.Key).Name = d.Name;
            Displays.Add(s);
            Probe(s);
        }
        // the primary first, then left to right, the way Windows' Display settings shows them
        Displays.Sort((a, b) => a.Info.Primary != b.Info.Primary ? (a.Info.Primary ? -1 : 1) : a.Info.Bounds.Left.CompareTo(b.Info.Bounds.Left));
        Changed?.Invoke();
    }

    void Probe(DisplayState s)
    {
        bool again = s.Probed && s.Shade.HardwareKind == null;
        if (!again) s.Probed = false;
        var d = s.Info;
        // a display that comes back (a monitor, or the panel of a laptop started with its lid closed) may be owed its level
        var entry = !s.Shade.Dimmed && s.Shade.Normal == null ? Journal.Entries().GetValueOrDefault(d.Key) : null;
        if (entry?.Back is DateTime back && back >= Journal.Booted()) entry = null;
        background(() =>
        {
            IBrightness b = null;
            try { b = sys.Brightness(d); } catch (Exception ex) { Log.W("dimmer", $"{d.Name}: looking for its brightness control failed: {ex.Message}"); }
            if (b != null && entry != null && SettleJournal(d, entry, b)) Ui.Post(() => Journal.PutBack(d.Key, entry.Normal));
            Ui.Post(() =>
            {
                if (!Displays.Contains(s) || s.Info.Monitor != d.Monitor || (again && (b == null || s.Shade.Dimmed))) { (b as IDisposable)?.Dispose(); return; }
                var q = b == null ? null : queues(b, d);
                s.Shade.Attach(q, b?.Kind);
                if (b != null) s.Shade.hwSteps = b.MaxFadeSteps;
                s.Probed = true;
                Log.I("dimmer", $"{d.Name}: {(b == null ? "no brightness control, will use the overlay" : b.Kind)}");
                Changed?.Invoke();
            });
        });
    }

    // ---- input ---------------------------------------------------------------------------

    /// <summary>A key was pressed somewhere (raw input). Wakes a dimmed display at once rather than at the next read.</summary>
    public void KeySeen()
    {
        keySeen = true;
        if (Displays.Any(d => d.Shade.Dimmed)) Schedule(0);
    }

    // every display at a point: mirrored displays share one place on the desktop, and both are in use
    IEnumerable<DisplayState> At(POINT p) => Displays.Where(d => d.Info.Bounds.Contains(p.X, p.Y));
    IEnumerable<DisplayState> OnMonitor(nint mon) => mon == 0 ? Enumerable.Empty<DisplayState>() : Displays.Where(d => d.Info.Monitor == mon);

    void SampleInput(double now, Config c)
    {
        uint tick = sys.LastInputTick;
        var cur = sys.Cursor;
        // how many reads in a row the pointer hasn't moved: a click or the wheel leaves it where it was, a
        // jittering hand doesn't (even jitter that lands back on its starting pixel moved since the last read)
        stillReads = cur.X == lastSeen.X && cur.Y == lastSeen.Y ? stillReads + 1 : 0;
        lastSeen = cur;
        if (tick == lastTick) { keySeen = false; return; }
        lastTick = tick;
        bool key = keySeen; keySeen = false;
        if (now < graceUntil) { anchor = cur; return; }
        int dist = Math.Abs(cur.X - anchor.X) + Math.Abs(cur.Y - anchor.Y);
        var hit = new HashSet<DisplayState>();
        if (!c.EachDisplayOnItsOwn) { foreach (var d in Displays) hit.Add(d); anchor = cur; }
        else
        {
            if (dist >= JitterPx)
            {
                // from one display to another: both saw it
                hit.UnionWith(At(anchor));
                hit.UnionWith(At(cur));
                anchor = cur;
            }
            else if (stillReads > 0 && !key)
            {
                // a click, the wheel, a touch, a pen, or a key Windows kept from us (one typed into an
                // administrator's window): where the pointer is, and where the focus is
                hit.UnionWith(At(cur));
                hit.UnionWith(OnMonitor(sys.ForegroundMonitor));
            }
            // under JitterPx and no key: a resting hand on the mouse. Nothing.
            if (key)
            {
                var fg = OnMonitor(sys.ForegroundMonitor).ToList();
                if (fg.Count == 0) fg = At(cur).ToList();
                if (fg.Count > 0) hit.UnionWith(fg); else foreach (var d in Displays) hit.Add(d);
            }
        }
        foreach (var d in hit) { d.LastActive = now; d.Forced = false; }
    }

    // ---- the loop ------------------------------------------------------------------------

    (bool? battery, bool saver) power;
    double powerAt = double.NegativeInfinity;
    /// <summary>Windows changes the brightness itself within this long of the charger or energy saver switching.</summary>
    public const double PowerSettles = 5;

    /// <summary>Notices the charger going in or out, and energy saver switching.</summary>
    bool switched;

    void WatchPower()
    {
        var now = (sys.OnBattery, sys.EnergySaver);
        if (now == power) return;
        var was = power;
        if (power.battery != now.OnBattery) switched = true;
        power = now; powerAt = Ui.Clock.Now;
        Log.I("power", $"{(now.OnBattery switch { true => "on battery", false => "plugged in", _ => "power source unknown" })}{(now.EnergySaver ? ", energy saver on" : "")}");
        // whoever pulled the plug is at the laptop: with the battery's shorter wait already up, it went dark in their hands
        // and whoever plugs it in is too, so its screen comes back, however long ago it was used
        if (was.battery == now.OnBattery) return;
        bool pluggedIn = was.battery == true && now.OnBattery == false, all = !cfg().EachDisplayOnItsOwn;
        foreach (var d in Displays)
        {
            if (pluggedIn && (d.Info.Internal || all)) { d.LastActive = powerAt; d.Forced = false; }
            else if (d.Stage == Stage.Awake) d.LastActive = powerAt;
        }
    }

    /// <summary>
    /// The brightness last set on a display for a power source. It's set once for each: changed by hand after that,
    /// it stays as changed until the charger goes in or out again.
    /// </summary>
    readonly Dictionary<string, (bool battery, int level)> brightFor = new();

    /// <summary>The laptop screen's brightness, read once after an update from a version that had no setting for it.</summary>
    public event Action<int> FoundBrightness;
    /// <summary>What the laptop's screen was at when last looked at for that.</summary>
    public int? PanelLevel { get; private set; }
    double lookAt = double.NegativeInfinity;

    /// <summary>An update changes nobody's screen: the brightness it has becomes the setting.</summary>
    void FindBrightness(double now)
    {
        if (double.IsNegativeInfinity(lookAt)) lookAt = now + Shade.Glide;   // it may still be on its way back from the last run's dimming
        if (now < lookAt || sys.EnergySaver || now - powerAt < PowerSettles) return;
        if (Displays.FirstOrDefault(d => d.Info.Internal && d.Probed && d.Shade.HasHardware) is not { } p || p.Shade.Dimmed || p.Shade.Moving || p.Shade.Normal != null) return;
        lookAt = now + 10;   // asked again then, whatever comes of this one: a look can go unanswered
        p.Shade.Look(v =>
        {
            if (!cfg().KeepBright || p.Shade.Dimmed || p.Shade.Moving) return;
            PanelLevel = v;
            // darker than the setting goes: left alone until it's brighter
            if (v >= 2 * Profile.Step) FoundBrightness?.Invoke(v.Value);
        });
    }

    /// <summary>
    /// What the laptop's screen will show if the charger switches now. Windows brings its own stored level back then,
    /// and that was the dimmed one: unplugged while dimmed to 50%, a screen meant to go to 30% jumped to 50% first.
    /// </summary>
    void SetStandby(Config c, double now, bool leaving = false)
    {
        foreach (var d in Displays)
        {
            if (!d.Info.Internal || !d.Probed || !d.Shade.HasHardware) continue;
            bool known = sys.HasBattery && power.battery != null, other = power.battery == false;
            int? level = known ? c.Bright(other) : null;
            // unplugged while dimmed, it stays dimmed if the battery's wait is up too; plugging in wakes it
            if (!leaving && other && level is int full && d.Stage != Stage.Awake && d.Shade.TurnedDown)
            {
                var p = c.Active(true);
                double idle = now - d.LastActive;
                if (idle >= p.DimAfter) level = Math.Min(full, p.Deep && idle >= p.DimAfter + p.DeepAfter ? p.DeepLevel : p.DimLevel);
            }
            d.Shade.Standby(level, other);
        }
    }

    void SetBrightness(Config c)
    {
        if (c.KeepBright && sys.HasBattery) FindBrightness(Ui.Clock.Now);
        // nothing to switch between without a battery (an all-in-one PC's screen is left to its owner)
        if (!sys.HasBattery || c.Bright(power.battery) is not int level) { brightFor.Clear(); return; }
        var now = (battery: power.battery == true, level);
        foreach (var d in Displays)
        {
            if (!d.Info.Internal || !d.Probed || !d.Shade.HasHardware) continue;
            bool known = brightFor.TryGetValue(d.Info.Key, out var was);
            if (known && was == now) continue;
            brightFor[d.Info.Key] = now;
            Log.I("dimmer", $"{d.Info.Name}: brightness {level}%, as chosen for {(now.battery ? "battery" : "plugged in")}");
            // a slider moved up is someone's wish; the battery's level arriving while energy saver holds it lower isn't
            d.Shade.SetNormal(level, mayRaise: !(power.saver && now.battery) || (known && was.battery == now.battery));
        }
    }

    DisplayState Panel => Displays.FirstOrDefault(d => d.Info.Internal && (d.Shade.HasHardware || !d.Probed));
    /// <summary>There's a laptop screen here whose brightness can be set.</summary>
    public bool HasPanel => Panel != null;
    /// <summary>Shows a brightness on the laptop's screen while its slider is dragged.</summary>
    public void TryPanel(int level) => Panel?.Shade.SetNormal(level);

    void Schedule(double seconds) { Ui.Cancel(ref timer); timer = Ui.After(seconds, Tick); }

    /// <summary>Settings changed: apply them now.</summary>
    public void Reconfigure()
    {
        var c = cfg();
        foreach (var d in Displays)
        {
            bool force = c.Prefs(d.Info.Key).Method == "overlay";
            if (force != d.Shade.ForceOverlay)
            {
                // a change of method while dimmed: put it back the old way first
                if (d.Shade.Dimmed) d.Shade.RestoreNow();
                d.Shade.ForceOverlay = force;
            }
        }
        Schedule(0);
    }

    bool tickFailed;

    /// <summary>One look at everything, and the next one arranged whatever happens: the look that failed used to be the
    /// last, and a display dimmed at that moment stayed dark with nothing left to wake it.</summary>
    void Tick()
    {
        timer = 0;
        double next = DimPoll * 5;
        try { next = Look(); tickFailed = false; }
        catch (Exception ex)
        {
            if (!tickFailed) Log.E("dimmer", "a look at the displays failed; looking again", ex);   // once, not twice a second
            tickFailed = true;
        }
        Schedule(next);
    }

    /// <returns>seconds until the next look</returns>
    double Look()
    {
        double now = Ui.Clock.Now;
        var c = cfg();
        WatchPower();
        var prof = c.Active(power.battery == true);
        SetBrightness(c);
        SampleInput(now, c);
        var fullscreen = SafeFullscreen();
        // Windows says only that some app wants the screen kept on, not which screen. The video is taken to be
        // on the display a full-screen window fills, else on the one with the focused window: a film playing
        // full screen on a TV keeps the TV on while the laptop beside it still dims.
        HashSet<nint> video = new();
        if (c.AwakeForVideo && SafeDisplayRequired())
        {
            if (fullscreen.Count > 0) video.UnionWith(fullscreen);
            else if (OnMonitor(sys.ForegroundMonitor).FirstOrDefault() is { } fgd) video.Add(fgd.Info.Monitor);
            else foreach (var d in Displays) video.Add(d.Info.Monitor);
            // kept awake together: watching one counts as using it, as typing on it does
            if (!c.EachDisplayOnItsOwn) foreach (var d in Displays) video.Add(d.Info.Monitor);
        }
        bool paused = Paused;
        if (!paused && PausedUntil != double.NegativeInfinity) Resume();   // a timed pause ran out
        double next = AwakePoll;
        bool changed = switched;   // the tray says how long until a display dims, and that's another profile's now
        foreach (var d in Displays)
        {
            Hold hold = Hold.None;
            if (previewLevel != null && previewKey == d.Info.Key) hold = Hold.Preview;
            else if (!c.Dims(d.Info.Key)) hold = Hold.Off;
            else if (Locked) hold = Hold.Locked;
            else if (paused) hold = Hold.Paused;
            else if (!d.Probed) hold = Hold.Probing;
            else if (video.Contains(d.Info.Monitor) && !d.Forced) hold = Hold.Video;
            // held displays count as active, so when the hold ends the countdown starts from the beginning
            if (hold != Hold.None) d.LastActive = now;
            double idle = now - d.LastActive;
            var stage = hold != Hold.None ? Stage.Awake
                : prof.Deep && idle >= prof.DimAfter + prof.DeepAfter ? Stage.Deep
                : idle >= prof.DimAfter ? Stage.Dim : Stage.Awake;
            // plugging in brought another display back (the longer wait isn't up yet): someone's there, so that wait
            // starts now. It went on from before, and the display dimmed again seconds later
            if (stage == Stage.Awake && d.Stage != Stage.Awake && d.LastActive < powerAt) { d.LastActive = now; idle = 0; }
            if (stage != d.Stage)
            {
                Log.I("dimmer", $"{d.Info.Name}: {d.Stage} -> {stage}{(hold != Hold.None ? $" ({hold})" : stage == Stage.Awake ? "" : $" after {idle:0}s")}");
                changed = true;
            }
            if (hold != d.Hold)
            {
                changed = true;
                if (hold == Hold.Video) Log.I("dimmer", $"{d.Info.Name}: awake for a video or game");
                else if (d.Hold == Hold.Video) Log.I("dimmer", $"{d.Info.Name}: the video or game is over{(hold == Hold.None ? "" : $" ({hold})")}");
            }
            d.Stage = stage; d.Hold = hold;
            double level = hold == Hold.Preview ? previewLevel.Value
                : stage switch { Stage.Dim => prof.DimLevel / 100.0, Stage.Deep => prof.DeepLevel / 100.0, _ => 1 };
            double dur = level < d.Shade.Target ? c.FadeOutSeconds : Config.FadeInSeconds;
            // the charger switched: at once, as Windows does. Fading there, the two took turns
            if (switched && d.Shade.TurnedDown && !d.Shade.Moving) dur = 0;
            d.Shade.To(level, dur);
            d.DimsIn = hold == Hold.None && stage == Stage.Awake ? Math.Max(0, prof.DimAfter - idle) : null;
            if (d.Shade.Dimmed || d.Shade.Moving || stage != Stage.Awake) next = DimPoll;
            else if (d.DimsIn is double due) next = Math.Min(next, Math.Max(DimPoll, due));
        }
        switched = false;
        SetStandby(c, now);
        if (paused && double.IsFinite(PausedUntil)) next = Math.Min(next, Math.Max(DimPoll, PausedUntil - now));
        if (changed) Changed?.Invoke();
        return next;
    }

    bool SafeDisplayRequired() { try { return sys.DisplayRequired; } catch { return false; } }
    HashSet<nint> SafeFullscreen() { try { return sys.FullscreenMonitors() ?? new(); } catch { return new(); } }

    // ---- commands ------------------------------------------------------------------------

    /// <summary>Dims every display Ombra dims, now; the next real activity wakes it.</summary>
    public void DimNow()
    {
        var c = cfg();
        var prof = c.Active(sys.OnBattery == true);
        double now = Ui.Clock.Now;
        if (Paused) Resume();
        graceUntil = now + Grace;
        foreach (var d in Displays) if (c.Dims(d.Info.Key)) { d.LastActive = Math.Min(d.LastActive, now - prof.DimAfter); d.Forced = true; }
        Log.I("dimmer", "dim now");
        Schedule(0);
    }

    /// <summary>Every display back to full, as if there had been activity on each.</summary>
    public void WakeAll()
    {
        double now = Ui.Clock.Now;
        foreach (var d in Displays) { d.LastActive = now; d.Forced = false; }
        Schedule(0);
    }

    /// <summary>As if the display had last been used <paramref name="seconds"/> ago (the demo desk).</summary>
    public void Backdate(string key, double seconds)
    {
        foreach (var d in Displays) if (d.Info.Key == key) d.LastActive = Ui.Clock.Now - seconds;
        Schedule(0);
    }

    /// <summary>Stops dimming for <paramref name="seconds"/> (infinity: until resumed).</summary>
    public void Pause(double seconds)
    {
        PausedUntil = Ui.Clock.Now + seconds;
        Log.I("dimmer", double.IsInfinity(seconds) ? "paused until resumed" : $"paused for {seconds / 60:0} min");
        Schedule(0);
        Changed?.Invoke();
    }

    public void Resume()
    {
        if (PausedUntil == double.NegativeInfinity) return;
        PausedUntil = double.NegativeInfinity;
        Log.I("dimmer", "resumed");
        WakeAll();
        Changed?.Invoke();
    }

    /// <summary>Shows a level on one display for a moment (its Preview button), fading down the way dimming will.</summary>
    public void Preview(double level, string key)
    {
        Log.I("dimmer", $"preview at {level * 100:0}% on {Displays.FirstOrDefault(d => d.Info.Key == key)?.Info.Name ?? key}");
        previewLevel = Math.Clamp(level, 0, 1); previewKey = key; Schedule(0);
    }

    public void EndPreview()
    {
        if (previewLevel == null) return;
        previewLevel = null; previewKey = null;
        Log.I("dimmer", "preview over");
        WakeAll();
    }

    public bool Previewing => previewLevel != null;

    // ---- Windows' own events -------------------------------------------------------------

    public void SessionLocked()
    {
        Locked = true;
        // the lock screen shows at full brightness: Windows turns the screen off on its own schedule there
        foreach (var d in Displays) d.Shade.To(1, Config.FadeInSeconds);
        Schedule(0);
    }

    public void SessionUnlocked()
    {
        Locked = false;
        Fresh();
    }

    /// <summary>Going to sleep: everything back up before the machine stops, so it never wakes up dark.</summary>
    public void Suspending()
    {
        SetStandby(cfg(), Ui.Clock.Now, leaving: true);
        previewLevel = null; previewKey = null;
        foreach (var d in Displays)
        {
            d.Shade.RestoreNow();
            // as if used just now: the PC takes a moment to stop, and anything that looks at the displays in it (the
            // charger, a key) found the wait long up and dimmed them again, for the whole of the sleep
            d.LastActive = Ui.Clock.Now; d.Forced = false; d.Stage = Stage.Awake;
        }
        Ui.Cancel(ref timer);
        Changed?.Invoke();
    }

    public void Resumed()
    {
        Fresh(); Refresh();
        foreach (var d in Displays) d.Shade.RestoreAgain();
    }

    /// <summary>The countdown starts again from now (after sleep or the lock screen, which our reads never saw).</summary>
    void Fresh()
    {
        lastTick = sys.LastInputTick;
        anchor = lastSeen = sys.Cursor;
        WakeAll();
    }

    /// <summary>Quitting, or Windows is signing out or shutting down: every display back, and wait for it.</summary>
    /// <param name="windowsEnding">Windows is going down: the journal keeps what was put back, in case it doesn't get to save it</param>
    public void Stop(bool windowsEnding = false)
    {
        Ui.Cancel(ref timer); Ui.Cancel(ref reprobe);
        // nobody's here to wake a screen the charger would leave dimmed
        SetStandby(cfg(), Ui.Clock.Now, leaving: true);
        foreach (var d in Displays) { try { d.Shade.Dispose(); } catch (Exception ex) { Log.E("dimmer", "restoring " + d.Info.Name, ex); } }
        Displays.Clear();
        if (!windowsEnding) Journal.DropBack();
    }
}
