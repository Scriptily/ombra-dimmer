using Ombra.App;

namespace Ombra.Render;

/// <summary>
/// How evenly a window's frames came while something moved (a scroll, a page opening), one log line per burst:
/// the time split into building the frame, EndDraw (the GPU catching up) and Present (waiting for the screen),
/// so a choppy scroll someone reports says which of them was slow.
/// </summary>
public sealed class FrameLog(string window)
{
    /// <summary>Frames further apart than this belong to different bursts, and shorter bursts than this say nothing.</summary>
    public const double Pause = 0.3;
    public const int Least = 20;
    /// <summary>A lone frame now and then (the countdown on Home) isn't motion.</summary>
    const double Moving = 0.1;

    int n, late; double last = double.NegativeInfinity, gapSum, gapMax, build, end, present, longest, refresh;

    /// <summary>A frame was drawn at <paramref name="now"/> (seconds); the rest in milliseconds.</summary>
    /// <param name="hz">the refresh rate of the screen it's on, asked once a burst</param>
    /// <returns>the line for the burst before it, when that one ended</returns>
    public string Frame(double now, double buildMs, double endDrawMs, double presentMs, Func<double> hz)
    {
        string done = Idle(now);
        double gap = now - last; last = now;
        if (gap > Moving) return done;
        if (n == 0) refresh = hz() is > 0 and var h ? 1 / h : 1 / 60.0;
        n++; gapSum += gap; gapMax = Math.Max(gapMax, gap);
        if (gap > 1.5 * refresh) late++;
        build += buildMs; end += endDrawMs; present += presentMs;
        longest = Math.Max(longest, buildMs + endDrawMs + presentMs);
        return done;
    }

    /// <summary>The burst's line once nothing has been drawn for a moment; null when there's nothing to say.</summary>
    public string Idle(double now)
    {
        if (n == 0 || now - last <= Pause) return null;
        string line = n < Least ? null :
            $"{window} drew {n} frames {gapSum / n * 1000:0.0} ms apart (longest {gapMax * 1000:0.0}; {late} missed a refresh at {1 / refresh:0} Hz), " +
            $"each in {(build + end + present) / n:0.0} ms (longest {longest:0.0}): building {build / n:0.0}, EndDraw {end / n:0.0}, Present {present / n:0.0}";
        n = late = 0; gapSum = gapMax = build = end = present = longest = 0;
        return line;
    }
}
