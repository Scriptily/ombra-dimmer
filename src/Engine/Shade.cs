using Ombra.App;

namespace Ombra.Engine;

/// <summary>
/// Runs a display's brightness calls in order, off the UI thread. Results come back on the UI thread.
/// Sets coalesce: when a fade has queued several steps and the hardware is slow, only the newest runs,
/// so a slow monitor falls behind by skipping steps rather than by lagging seconds behind the fade.
/// </summary>
public interface IHardwareQueue : IDisposable
{
    void Read(Action<int?> done);
    void Set(int percent, Action<bool> done = null);
    /// <summary>Sets and waits (quitting, sleep, sign-out): true when it was set within the time.</summary>
    bool SetAndWait(int percent, int timeoutMs);
    /// <summary>What Windows should show by itself once the charger switches (<see cref="IBrightness.Standby"/>).</summary>
    void Standby(int? level, bool battery) { }
    /// <summary>Sets or reads still waiting to run.</summary>
    int Pending { get; }
}

/// <summary>
/// One display's darkness, on the UI thread: where it is, where it's going, and how it gets there.
///
/// With the display's own brightness control it fades the brightness itself, from the level the display
/// had (read first: it never ramps from a guess, so a display that can't be read is never stepped down
/// from a made-up level) to the dimmed one, and back. Without one, or when that read
/// fails, it fades a black overlay instead. Both are animated by the same eased curve.
/// </summary>
public sealed class Shade : IDisposable
{
    public DisplayInfo Info;
    readonly Func<DisplayInfo, IOverlay> makeOverlay;
    IHardwareQueue hw;
    IOverlay overlay;
    /// <summary>The display's brightness control was found and works ("Brightness control", "DDC/CI"); null for none.</summary>
    public string HardwareKind { get; private set; }
    /// <summary>The settings say to always use the overlay for this display.</summary>
    public bool ForceOverlay;
    /// <summary>The brightness control couldn't be read when it was needed: the overlay stands in until the next look.</summary>
    bool hwFailed;
    /// <summary>The display took the writes but its brightness never moved: the overlay dims it until it's looked at again.</summary>
    bool hwIgnored;
    public bool UsesHardware => hw != null && !ForceOverlay && !hwFailed && !hwIgnored;
    /// <summary>What the display reported once a dim settled: panels with coarse steps round what's written (24 becomes 20).</summary>
    int settled = -1;
    int lastLook = -1, looks;
    int readToken;
    long readTimer;
    /// <summary>Waking waits this long at most for the display's current level before coming back anyway.</summary>
    public const double WakeReadTimeout = 0.6;
    /// <summary>A read this slow means the display isn't answering (a hung DDC/CI bus, a dock): the overlay steps in.</summary>
    public const double ReadTimeout = 3.0;

    /// <summary>The level being shown, as a share of the display's own: 1 = as bright as it was, 0.3 = a third.</summary>
    public double Level { get; private set; } = 1;
    /// <summary>The brightness asked for, of all the display can do (0.3 = at 30%); 1 = its own, not dimmed.</summary>
    public double Target { get; private set; } = 1;
    /// <summary>The <see cref="Level"/> that gives <see cref="Target"/>: at 80%, dimming to 30% takes it to 0.375.</summary>
    double goal = 1;

    /// <summary>A display already darker than the level asked for stays as it is: dimming never makes one brighter.</summary>
    double Share(double target) => target >= 1 ? 1 : viaHardware && Normal is int n ? n <= 0 ? 1 : Math.Min(1, target * 100 / n) : target;

    /// <summary>Its own brightness is already at or below the level asked for: dimming left it as it is.</summary>
    public bool AlreadyDarker => Target < 1 && viaHardware && Normal != null && goal >= 1;
    /// <summary>The brightness to go back to, while the hardware is turned down.</summary>
    public int? Normal { get; private set; }
    /// <summary>Overlay or hardware: which one this shade is currently darkening (decided when a dim starts).</summary>
    bool viaHardware;
    int lastSet = -1;
    double fadeFrom = 1, fadeStart, fadeDur;
    long animTimer, driftTimer, confirmTimer, raiseTimer, chosenTimer;
    /// <summary>A brightness to come back to, asked for while the display's own was still being read.</summary>
    int? chosen;
    int fadeSteps;
    /// <summary>
    /// How often a dark overlay is put back on top. A click on the taskbar, or a notification, brings that
    /// window above every other always-on-top one, the overlay included, and it shone bright on a dimmed display.
    /// </summary>
    public const double RaiseEvery = 0.3;

    void KeepOnTop()
    {
        raiseTimer = 0;
        if (overlay == null || viaHardware || Level >= 1) return;
        overlay.Raise();
        raiseTimer = Ui.After(RaiseEvery, KeepOnTop);
    }
    /// <summary>How long after the last step the level is read back to confirm it.</summary>
    public const double ConfirmAfter = 0.5;
    bool reading;
    /// <summary>The display's brightness was changed by something else while dimmed (keys, Windows, the monitor's buttons).</summary>
    public event Action<Shade, int> Drifted;
    public event Action<Shade> Changed;
    public const double DriftEvery = 2.0;
    /// <summary>How far a read may differ from what was set before it counts as someone else's change (some panels round).</summary>
    public const int DriftTolerance = 3;

    public Shade(DisplayInfo info, Func<DisplayInfo, IOverlay> overlays) { Info = info; makeOverlay = overlays; }

    /// <summary>The charger or energy saver switched a moment ago: Windows changes the brightness by itself then.</summary>
    public Func<bool> PowerJustChanged = () => false;
    public Func<bool> EnergySaver = () => false;
    /// <summary>How long after setting a brightness for the charger going in or out it's looked at again: soon, so Windows' own barely shows.</summary>
    static readonly double[] ChosenChecks = { 0.4, 1, 2 };

    /// <summary>
    /// The display's own brightness from now on: set at once while it's awake, and what a dimmed one comes back to.
    /// </summary>
    /// <param name="mayRaise">false: only if that's darker (energy saver has turned it down, to save power)</param>
    public void SetNormal(int level, bool mayRaise = true)
    {
        if (hw == null) return;
        Ui.Cancel(ref chosenTimer);
        int token = ++chosenToken;
        if (Normal == null && reading) { chosen = level; return; }
        if (viaHardware && Normal is int was)
        {
            if (!mayRaise && level > was) return;
            Normal = level;
            Journal.Set(Info.Key, level);
            // as bright as it is this moment, as a share of the new level
            double Same(double share) => Math.Min(1, share * was / level);
            if (reading) { Level = Same(Level); return; }
            if (animTimer != 0) { fadeFrom = Same(fadeFrom); goal = Share(Target); return; }   // the fade's next step goes by it
            Ui.Cancel(ref driftTimer); Ui.Cancel(ref confirmTimer);
            settled = -1;
            Level = goal = Share(Target);
            Apply(true);
            Arrived();
            return;
        }
        var q = hw;
        q.Read(now =>
        {
            if (hw != q || token != chosenToken) return;   // a newer choice
            if (Normal != null || reading) { SetNormal(level, mayRaise); return; }   // it started dimming meanwhile
            // already there? Not if it's only passing on its way to another level it was given
            bool there = now == level && (ours == null || ours == level);
            if (!there && (mayRaise || now is not int at || at > level)) { Own(level); q.Set(level); }
            CheckChosen(q, level, token, 0);
        });
    }

    /// <summary>Windows brings back a level of its own as the charger switches, sometimes after Ombra's.</summary>
    void CheckChosen(IHardwareQueue q, int level, int token, int look)
    {
        if (look >= ChosenChecks.Length) return;
        chosenTimer = Ui.After(ChosenChecks[look] - (look == 0 ? 0 : ChosenChecks[look - 1]), () =>
        {
            chosenTimer = 0;
            if (hw != q || token != chosenToken || Normal != null || reading || !PowerJustChanged()) return;
            q.Read(v =>
            {
                if (hw != q || token != chosenToken || Normal != null || reading) return;
                // energy saver turning it down is Windows saving power, not a level to fight
                if (!EnergySaver() && v is int got && got != level)
                {
                    if (look > 0) Log.I("shade", $"{Info.Name}: at {got}% after the power change; {level}% again");   // the first look may find it still gliding
                    Own(level);
                    q.Set(level);
                }
                CheckChosen(q, level, token, look + 1);
            });
        });
    }
    int chosenToken;

    void SetChosen() { if (chosen is int c) { chosen = null; Own(c); hw?.Set(c); } }

    /// <summary>The level this display was last given as its own, and when.</summary>
    int? ours;
    double oursAt;
    void Own(int level) { ours = level; oursAt = Ui.Clock.Now; }
    /// <summary>
    /// Panels take up to a second to glide to a new level, and report where they are on the way. A read in that time,
    /// or one a percent off, is the level Ombra gave it: taken for a new one, 80 became 79, then 78.
    /// </summary>
    public const double Glide = 1.5;
    int OwnFrom(int read) => ours is int o && (Math.Abs(read - o) < DriftTolerance || Ui.Clock.Now - oursAt < Glide) ? o : read;

    /// <summary>The probe found the display's brightness control (or none: null).</summary>
    public void Attach(IHardwareQueue queue, string kind)
    {
        if (hw != null && Normal != null) RestoreNow();   // a re-probe while turned down: put it back with the old handle first
        hw?.Dispose();
        hw = queue; standby = null; HardwareKind = queue == null ? null : kind; hwFailed = false; hwIgnored = false;
        Changed?.Invoke(this);
    }

    (int?, bool)? standby;
    /// <summary>The level the other power source will want, so Windows goes straight to it as the charger switches.</summary>
    public void Standby(int? level, bool battery)
    {
        if (hw == null || standby == (level, battery)) return;
        standby = (level, battery);
        hw.Standby(level, battery);
    }

    /// <summary>What the display is at now.</summary>
    public void Look(Action<int?> done) => hw?.Read(done);

    /// <summary>Its own brightness is turned down, rather than covered.</summary>
    public bool TurnedDown => viaHardware && Dimmed;

    public bool Moving => animTimer != 0 || reading;
    public bool HasHardware => hw != null;
    public bool Dimmed => Target < 1 || Level < 1;

    /// <summary>Fade to a brightness (0.3 = 30%; 1 = the display's own) over <paramref name="seconds"/>.</summary>
    public void To(double fraction, double seconds)
    {
        fraction = Math.Clamp(fraction, 0, 1);
        if (fraction == Target && (animTimer != 0 || reading || Level == goal)) return;
        if (fraction >= 1 && viaHardware && Normal != null && hw != null && !reading && animTimer == 0)
        {
            // Coming back: what is the display at now? If someone changed it while it was dimmed (Windows'
            // slider, the brightness keys, the monitor's buttons, another app) and less than a drift check
            // ago, that's what they want: fading back to the old level would undo it.
            Target = 1;
            // Only once the dim has settled: before that the panel may still be gliding down to it, and the
            // brightness it passed through was kept as the one to have.
            int baseline = settled;
            var q = hw;
            reading = true;
            int token = ++readToken;
            Ui.Cancel(ref driftTimer);
            readTimer = Ui.After(WakeReadTimeout, () =>
            {
                if (!reading || token != readToken) return;
                reading = false; readToken++;
                StartFade(Target, seconds);   // no answer in time: come back as usual
            });
            q.Read(v =>
            {
                if (token != readToken) return;
                Ui.Cancel(ref readTimer);
                reading = false;
                if (Target >= 1 && v is int got && baseline >= 0 && Math.Abs(got - baseline) >= DriftTolerance && !PowerJustChanged()) { Adopt(got); return; }
                StartFade(Target, seconds);
            });
            Changed?.Invoke(this);
            return;
        }
        Target = fraction;
        if (fraction < 1 && Level >= 1 && !reading)
        {
            // a fresh dim: decide how, and for hardware, learn the level to come back to first
            viaHardware = UsesHardware;
            if (viaHardware && Normal == null)
            {
                reading = true;
                int token = ++readToken;
                readTimer = Ui.After(ReadTimeout, () =>
                {
                    if (!reading || token != readToken) return;
                    reading = false; readToken++;
                    Log.W("shade", $"{Info.Name}: its brightness didn't answer in {ReadTimeout:0} s; using the overlay this time");
                    hwFailed = true; viaHardware = false;
                    SetChosen();
                    StartFade(Target, seconds);
                });
                hw.Read(v =>
                {
                    if (token != readToken) return;   // too late: the overlay already took over
                    Ui.Cancel(ref readTimer);
                    reading = false;
                    if (v is not int n)
                    {
                        Log.W("shade", $"{Info.Name}: couldn't read its brightness; using the overlay this time");
                        hwFailed = true; viaHardware = false;
                        SetChosen();
                    }
                    else
                    {
                        lastSet = n;   // it's at n now: no need to write that again
                        Normal = chosen ?? OwnFrom(n); chosen = null;
                        // on disk before the first step down: if Ombra dies now, the next start puts it back
                        Journal.Set(Info.Key, Normal);
                        Log.I("shade", $"{Info.Name}: was at {n}%");
                    }
                    StartFade(Target, seconds);
                });
                Changed?.Invoke(this);
                return;
            }
        }
        if (reading) return;   // the read's callback starts the fade toward the newest target
        StartFade(fraction, seconds);
    }

    void StartFade(double to, double seconds)
    {
        Target = to; goal = Share(to);
        fadeFrom = Level; fadeStart = Ui.Clock.Now; fadeDur = Level == goal ? 0 : Math.Max(0, seconds); settled = -1; fadeSteps = 0; lastLook = -1; looks = 0;
        Ui.Cancel(ref driftTimer); Ui.Cancel(ref confirmTimer);
        if (animTimer == 0) Animate(); else { Ui.Cancel(ref animTimer); Animate(); }
    }

    double StepInterval => viaHardware ? Math.Max(0.04, fadeDur / Math.Max(1, MaxSteps)) : 1 / 60.0;
    int MaxSteps => viaHardware ? hwSteps : 120;
    /// <summary>Set by the probe from the hardware (DDC/CI monitors get few).</summary>
    public int hwSteps = 40;

    void Animate()
    {
        animTimer = 0;
        double t = fadeDur <= 0 ? 1 : Math.Clamp((Ui.Clock.Now - fadeStart) / fadeDur, 0, 1);
        // slow in, slow out
        double e = -(Math.Cos(Math.PI * t) - 1) / 2;
        Level = fadeFrom + (goal - fadeFrom) * e;
        if (t >= 1) Level = goal;
        Apply(t >= 1);
        fadeSteps++;
        if (t < 1) animTimer = Ui.After(StepInterval, Animate);
        else
        {
            Log.D("shade", $"{Info.Name}: faded to {Target * 100:0}% in {Ui.Clock.Now - fadeStart:0.00} s, {fadeSteps} steps, {(viaHardware ? "brightness" : "overlay")}");
            Arrived();
        }
        Changed?.Invoke(this);
    }

    void Apply(bool final)
    {
        if (viaHardware && Normal is int n && hw != null)
        {
            int pct = Percent(n, Level);
            if (pct != lastSet) { lastSet = pct; hw.Set(pct); }
        }
        else
        {
            if (Level < 1 && overlay == null) overlay = makeOverlay(Info);
            overlay?.SetDarkness(1 - Level);
            if (Level < 1 && raiseTimer == 0) raiseTimer = Ui.After(RaiseEvery, KeepOnTop);
        }
    }

    /// <summary>The hardware level for a fraction of the normal level: never below 0, and 0 only when asked for 0.</summary>
    public static int Percent(int normal, double fraction)
    {
        if (fraction >= 1) return normal;
        int p = (int)Math.Round(normal * fraction, MidpointRounding.AwayFromZero);
        return fraction > 0 && normal > 0 ? Math.Max(1, p) : Math.Max(0, p);
    }

    void Arrived()
    {
        if (Target >= 1)
        {
            if (viaHardware && Normal is int n && hw != null)
            {
                // confirm it's really back (a step can be lost: a busy monitor, a driver hiccup) before forgetting
                // the level. Not at once: what a panel reports lags its last change by a few milliseconds.
                Confirm(hw, n, again: false);
            }
            else { overlay?.SetDarkness(0); Forget(); }
            return;
        }
        if (viaHardware) driftTimer = Ui.After(ConfirmAfter, Settle);
    }

    void Confirm(IHardwareQueue q, int n, bool again)
    {
        // the charger woke it: Windows may have put its own level over this one, and half a second of that shows
        confirmTimer = Ui.After(!again && PowerJustChanged() ? 0.2 : ConfirmAfter, () =>
        {
            confirmTimer = 0;
            if (Target < 1 || hw != q) return;   // dimming again already, or the display was looked at anew
            q.Read(v =>
            {
                if (Target < 1 || hw != q || Normal != n) return;
                bool off = v is int got && Math.Abs(got - n) > 1;
                if (off && !again)
                {
                    Log.W("shade", $"{Info.Name}: came back at {v}% instead of {n}%; setting it again");
                    q.Set(n);
                    Confirm(q, n, again: true);
                    return;
                }
                if (off) Log.W("shade", $"{Info.Name}: still at {v}% instead of {n}%; the next start tries again");
                else Log.D("shade", $"{Info.Name}: back at {(v is int at ? $"{at}%" : $"{n}% (it didn't say)")}");
                if (!off) Own(n);
                Forget(putBack: !off);
                // plugging in is what woke it: Windows' own change can still be on its way
                if (PowerJustChanged()) CheckChosen(q, n, ++chosenToken, 0);
            });
        });
    }

    /// <summary>
    /// A moment after a dim lands, what the display really shows: that's what later reads are compared with.
    /// If it shows the level it had before, it took the writes and ignored them (some monitors do): the
    /// overlay dims it instead.
    /// </summary>
    void Settle()
    {
        driftTimer = 0;
        var q = hw; int expect = lastSet;
        if (!viaHardware || q == null || Target >= 1 || animTimer != 0) return;
        q.Read(v =>
        {
            if (Target >= 1 || animTimer != 0 || !viaHardware || hw != q || lastSet != expect) return;
            // still gliding: look again until it stays put (a second look in any case, the first has nothing to compare with)
            int before = lastLook; lastLook = v ?? -1;
            if (v is int at && Math.Abs(at - before) > 1 && looks++ < 5) { driftTimer = Ui.After(ConfirmAfter, Settle); return; }
            if (v is int got && Normal is int n && Math.Abs(got - n) <= 1 && expect < n - 2)
            {
                Log.W("shade", $"{Info.Name}: its brightness stayed at {got}% when set to {expect}%; using the overlay");
                Journal.Set(Info.Key, null);
                Normal = null; lastSet = -1; viaHardware = false; hwIgnored = true;
                double keep = Target;
                Level = Target = goal = 1;
                To(keep, 0.4);
                return;
            }
            settled = v ?? expect;
            driftTimer = Ui.After(DriftEvery, CheckDrift);
        });
    }

    /// <param name="putBack">the display is at its own level again (false: its line in the journal stays, for the next start)</param>
    void Forget(bool putBack = true)
    {
        if (Normal is int n && putBack) Journal.PutBack(Info.Key, n);
        Normal = null; lastSet = -1; viaHardware = false; settled = -1;
        hwFailed = false;   // a read that failed once (a busy monitor) gets another chance next time
        // the overlay window stays (hidden) for the next dim: making one is cheap, but no need to repeat it
        Changed?.Invoke(this);
    }

    /// <summary>
    /// While dimmed, someone else may set the brightness (the brightness keys, Windows' slider or adaptive
    /// brightness, the monitor's own buttons). That's what they want now: Ombra lets it be instead of fading
    /// back to a level from before.
    /// </summary>
    void CheckDrift()
    {
        driftTimer = 0;
        if (!viaHardware || hw == null || Target >= 1 || animTimer != 0 || hw.Pending > 0) { if (Target < 1 && viaHardware) driftTimer = Ui.After(DriftEvery, CheckDrift); return; }
        int expect = lastSet;
        hw.Read(v =>
        {
            if (Target >= 1 || animTimer != 0 || !viaHardware || lastSet != expect) return;
            int baseline = settled >= 0 ? settled : expect;
            if (v is int got && expect >= 0 && Math.Abs(got - baseline) >= DriftTolerance)
            {
                if (!PowerJustChanged()) { Adopt(got); return; }
                // energy saver scales the brightness down, and the charger can bring another level: that's Windows,
                // not someone at the laptop. Taken for a wish, a level scaled down from a dimmed one became the
                // brightness to keep, and the real one was lost
                Log.I("shade", $"{Info.Name}: Windows moved it to {got}% with the power change; dimmed to {expect}% again");
                hw.Set(expect);
                driftTimer = Ui.After(ConfirmAfter, Settle);
                return;
            }
            driftTimer = Ui.After(DriftEvery, CheckDrift);
        });
    }

    /// <summary>Someone else set the brightness while it was dimmed: that's the level now, and nothing is put back.</summary>
    void Adopt(int got)
    {
        Log.I("shade", $"{Info.Name}: brightness changed to {got}% by something else while dimmed; leaving it there");
        if (Normal != null) Journal.PutBack(Info.Key, got);
        Normal = null; lastSet = -1; viaHardware = false; settled = -1; ours = null;
        Level = Target = goal = 1;
        Changed?.Invoke(this);
        Drifted?.Invoke(this, got);
    }

    /// <summary>Back to full at once, waiting for the hardware (quitting, sleep, sign-out, lock).</summary>
    public void RestoreNow(int timeoutMs = 2500)
    {
        Ui.Cancel(ref animTimer); Ui.Cancel(ref driftTimer); Ui.Cancel(ref confirmTimer); Ui.Cancel(ref readTimer); Ui.Cancel(ref raiseTimer); Ui.Cancel(ref chosenTimer);
        SetChosen();
        reading = false; readToken++; settled = -1; unrestored = null;
        if (Normal is int n && hw != null)
        {
            bool ok = hw.SetAndWait(n, timeoutMs);
            Own(n);
            Log.I("shade", $"{Info.Name}: put back to {n}%{(ok ? "" : " (not confirmed in time)")}");
            // the journal keeps it only if it may not have worked, so the next start tries again
            if (ok) Journal.PutBack(Info.Key, n);
            unrestored = ok ? null : n;
        }
        overlay?.SetDarkness(0);
        Normal = null; lastSet = -1; viaHardware = false;
        Level = Target = goal = 1;
        Changed?.Invoke(this);
    }

    int? unrestored;
    /// <summary>
    /// The PC is awake again: a level that couldn't be put back as it went to sleep (the driver was already stopping)
    /// is set again and confirmed. Left alone, the display stayed dark, and the next dim took that for its own level.
    /// </summary>
    public void RestoreAgain()
    {
        if (unrestored is not int n) return;
        unrestored = null;
        if (hw == null || Normal != null || reading || Target < 1) return;
        Log.I("shade", $"{Info.Name}: setting it to {n}% again after sleep");
        Normal = lastSet = n; viaHardware = true;
        Own(n); hw.Set(n);
        Arrived();
    }

    /// <summary>The display moved or changed size.</summary>
    public void Moved(DisplayInfo info) { Info = info; overlay?.Move(info.Bounds); }

    public void Dispose()
    {
        RestoreNow();
        overlay?.Dispose(); overlay = null;
        hw?.Dispose(); hw = null;
    }
}
