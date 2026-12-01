using System.Numerics;
using Vortice.Mathematics;

namespace Ombra.Render;

/// <summary>Shared drawing bits: the scroll bar, the spinner and the skeleton.</summary>
public static class Paint
{
    public static bool Scrolls(float content, float view) => content > view + 0.5f;
    static string grabbing; static float grabAt;

    /// <summary>
    /// A thin scroll bar down the right edge of <paramref name="view"/>, only when there's more to see. Dim
    /// until the pointer comes in or the page moves; it can be dragged, or its track pressed.
    /// </summary>
    public static void ScrollBar(Canvas c, Ux ux, string id, Box view, float scroll, float target, float content, float t, Action<float> set = null, string springKey = null)
    {
        if (!Scrolls(content, view.H)) return;
        bool scrolling = Math.Abs(scroll - target) > 0.5f;
        c.MovingText = scrolling;
        string zid = "sbar:" + id + ":drag";
        bool held = ux.Dragging == zid;
        bool awake = ux.PointerIn(view) || scrolling || held;
        float wake = ux.Anim("sbar:" + id, awake ? 1 : 0, awake ? SpringSpec.Snappy : SpringSpec.Slow);
        float w = 3 + 1.5f * wake + (held ? 1 : 0), track = view.H - 8;
        float len = Math.Max(24, track * view.H / content);
        float pos = Math.Clamp(scroll / Math.Max(1, content - view.H), 0, 1) * (track - len);
        if (set != null)
        {
            var lane = new Box(view.Right - 16, view.Y, 16, view.H);
            var z = ux.Add(zid, lane, null, 6, CursorKind.Arrow);
            float max = content - view.H, l = len, tr = track, top = view.Y + 4, thumbTop = view.Y + 4 + pos;
            z.Drag = (x, y, fin) =>
            {
                if (grabbing != zid) { grabbing = zid; grabAt = y >= thumbTop && y <= thumbTop + l ? y - thumbTop : l / 2; }
                float v = Math.Clamp((y - top - grabAt) / Math.Max(1, tr - l), 0, 1) * max;
                set(v);
                if (springKey != null) ux.Snap(springKey, v);
                if (fin) grabbing = null;
            };
        }
        var bar = new Box(view.Right - 4 - w, view.Y + 4 + pos, w, len);
        c.Fill(bar, Col.White.A((0.16f + 0.34f * wake) * t), w / 2);
    }

    /// <summary>Ombra's mark: a lit disc (teal to violet, stops in OKLCH) with a shadow passing over it.</summary>
    public static void Mark(Canvas c, float cx, float cy, float r, float alpha = 1)
    {
        using var g = c.Linear(new Vector2(cx - r, cy + r), new Vector2(cx + r, cy - r),
            (0f, Col.Hex(0x009faa, alpha)), (0.4f, Col.Hex(0x008fd6, alpha)), (0.7f, Col.Hex(0x4d84df, alpha)), (1f, Col.Hex(0x956ed2, alpha)));
        c.C.FillEllipse(new Vortice.Direct2D1.Ellipse(new Vector2(cx, cy), r, r), g);
        // the shadow only falls on the disc
        using var disc = Gfx.D2DFactory.CreateEllipseGeometry(new Vortice.Direct2D1.Ellipse(new Vector2(cx, cy), r, r));
        c.Push(disc);
        c.Circle(cx + r * 0.42f, cy - r * 0.3f, r * 0.84f, Col.Hex(0x1c1c24, 0.96f * alpha));
        c.Pop();
        c.Ring(cx, cy, r - 0.5f, Col.White.A(0.16f * alpha), 1);
    }

    static readonly Dictionary<string, (Vortice.Direct2D1.ID2D1Bitmap1 bmp, int gen)> images = new();

    /// <summary>A bitmap for encoded image bytes, kept for as long as the GPU device lives.</summary>
    public static Vortice.Direct2D1.ID2D1Bitmap1 Image(Canvas c, string key, byte[] data)
    {
        if (images.TryGetValue(key, out var e) && e.gen == Gfx.Generation && e.bmp != null) return e.bmp;
        e.bmp?.Dispose();
        var b = Canvas.Decode(c.C, data);
        images[key] = (b, Gfx.Generation);
        return b;
    }

    /// <summary>Lets go of the bitmaps (the window closed, and the GPU device with it).</summary>
    public static void ReleaseImages() { foreach (var (b, _) in images.Values) b?.Dispose(); images.Clear(); }

    /// <summary>A block standing in for content on its way, with a soft shine sweeping across.</summary>
    public static void Skeleton(Canvas c, Box b, float radius, double now, float alpha = 1)
    {
        if (alpha <= 0.003f || b.W <= 0 || b.H <= 0) return;
        c.LoaderFrame = c.Frame;
        c.Fill(b, Col.White.A(0.075f * alpha), radius);
        float phase = (float)(now / 1.4 % 1.0);
        float sweepX = -300 + phase * 1600;
        using var hi = c.Linear(new Vector2(sweepX - 120, 0), new Vector2(sweepX + 120, 0),
            (0, Col.White.A(0)), (0.5f, Col.White.A(0.085f * alpha)), (1, Col.White.A(0)));
        c.Fill(b, hi, radius);
    }

    /// <summary>Eight rounded spokes, the brightest stepping round every 0.8 s: an action in flight.</summary>
    public static void Spinner(Canvas c, float cx, float cy, float size, Color4 color, double now, float alpha = 1)
    {
        if (alpha <= 0.003f) return;
        c.LoaderFrame = c.Frame;
        const int n = 8;
        int head = (int)(now / 0.8 * n) % n;
        float w = Math.Max(1.4f, size * 0.12f), r0 = size * 0.25f + w / 2, r1 = size * 0.5f - w / 2;
        for (int k = 0; k < n; k++)
        {
            float a = k * MathF.PI * 2 / n, sx = MathF.Sin(a), sy = -MathF.Cos(a);
            int age = (head - k + n) % n;
            c.Line(cx + sx * r0, cy + sy * r0, cx + sx * r1, cy + sy * r1, color.A(alpha * (1 - age * 0.105f)), w, c.RoundCap);
        }
    }
}
