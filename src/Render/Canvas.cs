using System.Text;
using System.Numerics;
using Ombra.App;
using Vortice;
using Vortice.Direct2D1;
using Vortice.Direct2D1.Effects;
using Vortice.DirectWrite;
using Vortice.Mathematics;
using Vortice.WIC;
using FontStyle = Vortice.DirectWrite.FontStyle;
using FontWeight = Vortice.DirectWrite.FontWeight;

namespace Ombra.Render;

public enum HAlign { Left, Center, Right }
public enum VAlign { Top, Middle, Bottom }

/// <summary>A rectangle in DIPs with the small amount of geometry the views need.</summary>
public readonly record struct Box(float X, float Y, float W, float H)
{
    public float Right => X + W; public float Bottom => Y + H;
    public float CX => X + W / 2; public float CY => Y + H / 2;
    public bool Contains(float px, float py) => px >= X && px < X + W && py >= Y && py < Y + H;
    public Box Inset(float d) => new(X + d, Y + d, W - 2 * d, H - 2 * d);
    public Box Inset(float dx, float dy) => new(X + dx, Y + dy, W - 2 * dx, H - 2 * dy);
    public Box Offset(float dx, float dy) => new(X + dx, Y + dy, W, H);
    public Box Scale(float s) => new(CX - W * s / 2, CY - H * s / 2, W * s, H * s);
    public RawRectF Raw => new(X, Y, X + W, Y + H);
    public static Box Centered(float cx, float cy, float w, float h) => new(cx - w / 2, cy - h / 2, w, h);
    public static Box Lerp(Box a, Box b, float t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.W + (b.W - a.W) * t, a.H + (b.H - a.H) * t);
}

public static class Col
{
    public static Color4 Hex(uint rgb, float a = 1) => new(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, a);
    public static Color4 A(this Color4 c, float a) => new(c.R, c.G, c.B, c.A * a);
    public static Color4 Mix(Color4 a, Color4 b, float t) => new(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t, a.A + (b.A - a.A) * t);
    public static readonly Color4 White = new(1, 1, 1, 1), Black = new(0, 0, 0, 1), Clear = new(0, 0, 0, 0);
    public static Color4 Gray(float v, float a = 1) => new(v, v, v, a);
    /// <summary>Lift dark colors so a glow taken from dark album art still reads on black.</summary>
    public static Color4 Vivid(Color4 c, float minLum = 0.45f, float sat = 1.25f)
    {
        float l = 0.2126f * c.R + 0.7152f * c.G + 0.0722f * c.B;
        float r = l + (c.R - l) * sat, g = l + (c.G - l) * sat, b = l + (c.B - l) * sat;
        float mx = MathF.Max(r, MathF.Max(g, b));
        if (mx < minLum && mx > 0.001f) { float k = minLum / mx; r *= k; g *= k; b *= k; }
        else if (mx <= 0.001f) { r = g = b = minLum; }
        return new(Math.Clamp(r, 0, 1), Math.Clamp(g, 0, 1), Math.Clamp(b, 0, 1), c.A);
    }

    /// <summary>
    /// A color made legible on the dark window: its perceived (relative)
    /// luminance is raised to at least <paramref name="minLuma"/> by mixing
    /// toward white, keeping the hue. A navy from album art becomes a clear
    /// periwinkle instead of disappearing into the black.
    /// </summary>
    public static Color4 Legible(Color4 c, float minLuma = 0.32f)
    {
        c = Vivid(c, 0.5f, 1.1f);
        static float Lin(float v) => v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
        float L = 0.2126f * Lin(c.R) + 0.7152f * Lin(c.G) + 0.0722f * Lin(c.B);
        if (L >= minLuma) return c;
        for (int i = 1; i <= 20; i++)
        {
            var m = Mix(c, new Color4(1, 1, 1, c.A), i / 20f);
            if (0.2126f * Lin(m.R) + 0.7152f * Lin(m.G) + 0.0722f * Lin(m.B) >= minLuma) return m;
        }
        return new Color4(1, 1, 1, c.A);
    }
}

/// <summary>
/// Thin immediate-mode layer over a Direct2D device context, working in DIPs.
/// Text formats and layouts are cached (creating a DirectWrite layout is the
/// one expensive thing views would otherwise do every frame), and one solid
/// brush is recolored per use instead of allocating brushes.
/// </summary>
public sealed class Canvas
{
    public ID2D1DeviceContext C { get; private set; }
    public int Frame { get; private set; }
    /// <summary>
    /// The frame a spinner or skeleton was last drawn on. Windows here draw
    /// only when something moves, so while a loader is on screen its window
    /// keeps animating (see SettingsWindow.NextWake).
    /// </summary>
    public int LoaderFrame { get; set; } = -1;
    public bool LoaderDrawn => LoaderFrame == Frame;
    /// <summary>A title slid this frame (<see cref="Marquee"/>): the window keeps drawing so it keeps moving.</summary>
    public bool MarqueeMoved => marqueeFrame == Frame;
    int marqueeFrame = -1;
    /// <summary>A title was mid-glide this frame: the window draws every frame until it rests (at 30 a second it stuttered).</summary>
    public bool MarqueeGliding => glideFrame == Frame;
    int glideFrame = -1;
    ID2D1SolidColorBrush brush;
    int brushGen;
    readonly Dictionary<string, IDWriteTextFormat> formats = new();
    readonly Dictionary<string, (IDWriteTextLayout layout, int used)> layouts = new();
    IDWriteInlineObject ellipsis; IDWriteTextFormat ellipsisFmt;
    // Effects are evaluated when Direct2D flushes, not when DrawImage is called,
    // so an instance cannot be re-pointed at new input within a frame: each use
    // takes its own from a per-frame pool (reset in Begin).
    readonly List<GaussianBlur>[] blurs = Enumerable.Range(0, 5).Select(_ => new List<GaussianBlur>()).ToArray();
    readonly List<Shadow>[] shadows = Enumerable.Range(0, 5).Select(_ => new List<Shadow>()).ToArray();
    readonly int[] blurUsed = new int[5], shadowUsed = new int[5]; int effectGen;   // per nesting depth = per device context
    readonly Stack<ID2D1Layer> layerPool = new();
    readonly Stack<(ID2D1Layer layer, bool pooled)> pushed = new();

    public const string TextFont = "Segoe UI Variable Text";
    public const string DisplayFont = "Segoe UI Variable Display";
    public const string SmallFont = "Segoe UI Variable Small";
    public const string IconFont = "Segoe Fluent Icons";

    public void Begin(ID2D1DeviceContext ctx)
    {
        Frame++;
        movingText = false;
        // a page that threw halfway left its fades and recordings open: a new frame starts with none
        pushed.Clear(); groups.Clear(); fades.Clear();
        if (recDepth > 0) { foreach (var r in recs) r.Dispose(); recs.Clear(); recDepth = 0; C = null; }
        if (C != ctx || brushGen != Gfx.Generation)
        {
            brush?.Dispose(); DropEffects();
            foreach (var l in layerPool) l.Dispose(); layerPool.Clear();
            C = ctx; brushGen = Gfx.Generation;
            brush = C.CreateSolidColorBrush(new Color4(1, 1, 1, 1));
        }
        C.Transform = Matrix3x2.Identity;
        Array.Clear(blurUsed); Array.Clear(shadowUsed);
        if ((Frame & 255) == 0) TrimLayouts();
    }

    /// <summary>Everything cached on the GPU device and in DirectWrite, let go (the window closed).</summary>
    public void Release()
    {
        brush?.Dispose(); brush = null; DropEffects();
        foreach (var l in layerPool) l.Dispose(); layerPool.Clear();
        foreach (var (l, _) in layouts.Values) l.Dispose(); layouts.Clear();
        foreach (var f in formats.Values) f.Dispose(); formats.Clear();
        foreach (var s in stopCache.Values) s.Dispose(); stopCache.Clear();
        foreach (var r in recs) r.Dispose(); recs.Clear();
        roundCap?.Dispose(); roundCap = null;
        ellipsis?.Dispose(); ellipsis = null; ellipsisFmt?.Dispose(); ellipsisFmt = null;
        C = null;
    }

    public ID2D1SolidColorBrush Brush(Color4 c) { brush.Color = c; return brush; }

    // ---- shapes ------------------------------------------------------------
    public void Fill(Box b, Color4 c, float radius = 0)
    {
        if (c.A <= 0.001f || b.W <= 0 || b.H <= 0) return;
        if (radius <= 0) C.FillRectangle(b.Raw, Brush(c));
        else C.FillRoundedRectangle(new RoundedRectangle(b.Raw, radius, radius), Brush(c));
    }
    public void Fill(Box b, ID2D1Brush br, float radius = 0)
    {
        if (radius <= 0) C.FillRectangle(b.Raw, br);
        else C.FillRoundedRectangle(new RoundedRectangle(b.Raw, radius, radius), br);
    }
    public void Stroke(Box b, Color4 c, float radius, float width = 1)
    {
        if (c.A <= 0.001f) return;
        C.DrawRoundedRectangle(new RoundedRectangle(b.Raw, radius, radius), Brush(c), width);
    }
    public void Circle(float cx, float cy, float r, Color4 c)
    {
        if (c.A <= 0.001f || r <= 0) return;
        C.FillEllipse(new Ellipse(new Vector2(cx, cy), r, r), Brush(c));
    }
    public void Ellipse(float cx, float cy, float rx, float ry, Color4 c)
    {
        if (c.A <= 0.001f || rx <= 0 || ry <= 0) return;
        C.FillEllipse(new Ellipse(new Vector2(cx, cy), rx, ry), Brush(c));
    }
    public void Ring(float cx, float cy, float r, Color4 c, float width) =>
        C.DrawEllipse(new Ellipse(new Vector2(cx, cy), r, r), Brush(c), width);
    public void Line(float x0, float y0, float x1, float y1, Color4 c, float width = 1, ID2D1StrokeStyle style = null) =>
        C.DrawLine(new Vector2(x0, y0), new Vector2(x1, y1), Brush(c), width, style);

    /// <summary>
    /// A check mark that draws itself: <paramref name="p"/> 0 is nothing, 1 the
    /// whole mark, traced from its short stroke into the long one (the same
    /// path as the hub's, a 24-unit box). Round caps, so the tip reads as a pen.
    /// </summary>
    public void DrawnCheck(float cx, float cy, float size, float p, Color4 c, float width)
    {
        p = Math.Clamp(p, 0, 1);
        if (p <= 0.001f || c.A <= 0.003f) return;
        float k = size / 24f;
        var a = new Vector2(cx + (6 - 12) * k, cy + (12.5f - 12) * k);
        var b = new Vector2(cx + (10 - 12) * k, cy + (16.5f - 12) * k);
        var e = new Vector2(cx + (18 - 12) * k, cy + (8 - 12) * k);
        float l1 = Vector2.Distance(a, b), l2 = Vector2.Distance(b, e), d = p * (l1 + l2);
        if (d <= l1) { Line(a.X, a.Y, a.X + (b.X - a.X) * d / l1, a.Y + (b.Y - a.Y) * d / l1, c, width, RoundCap); return; }
        Line(a.X, a.Y, b.X, b.Y, c, width, RoundCap);
        float t = (d - l1) / l2;
        Line(b.X, b.Y, b.X + (e.X - b.X) * t, b.Y + (e.Y - b.Y) * t, c, width, RoundCap);
    }

    /// <summary>Arc for progress rings, from angle a0 to a1 in radians (0 = up, clockwise).</summary>
    public void Arc(float cx, float cy, float r, float a0, float a1, Color4 c, float width)
    {
        if (Math.Abs(a1 - a0) < 0.001f) return;
        if (Math.Abs(a1 - a0) >= MathF.PI * 2 - 0.001f) { Ring(cx, cy, r, c, width); return; }
        using var g = Gfx.D2DFactory.CreatePathGeometry();
        using (var s = g.Open())
        {
            var p0 = new Vector2(cx + r * MathF.Sin(a0), cy - r * MathF.Cos(a0));
            var p1 = new Vector2(cx + r * MathF.Sin(a1), cy - r * MathF.Cos(a1));
            s.BeginFigure(p0, FigureBegin.Hollow);
            s.AddArc(new ArcSegment(p1, new Size(r, r), 0, a1 > a0 ? SweepDirection.Clockwise : SweepDirection.CounterClockwise,
                Math.Abs(a1 - a0) > MathF.PI ? ArcSize.Large : ArcSize.Small));
            s.EndFigure(FigureEnd.Open); s.Close();
        }
        C.DrawGeometry(g, Brush(c), width, RoundCap);
    }

    /// <summary>A filled triangle pointing right with softly rounded corners (a play sign), centered on cx, cy.</summary>
    public void PlayShape(float cx, float cy, float h, Color4 c)
    {
        float w = h * 0.9f, x0 = cx - w * 0.4f;
        using var g = Gfx.D2DFactory.CreatePathGeometry();
        using (var s = g.Open())
        {
            s.BeginFigure(new Vector2(x0, cy - h / 2), FigureBegin.Filled);
            s.AddLine(new Vector2(x0 + w, cy));
            s.AddLine(new Vector2(x0, cy + h / 2));
            s.EndFigure(FigureEnd.Closed); s.Close();
        }
        C.FillGeometry(g, Brush(c));
        C.DrawGeometry(g, Brush(c), h * 0.12f, RoundCap);   // rounds the corners a touch
    }

    ID2D1StrokeStyle roundCap;
    public ID2D1StrokeStyle RoundCap => roundCap ??= Gfx.D2DFactory.CreateStrokeStyle(new StrokeStyleProperties
    { StartCap = CapStyle.Round, EndCap = CapStyle.Round, DashCap = CapStyle.Round, LineJoin = LineJoin.Round });

    public ID2D1LinearGradientBrush Linear(Vector2 a, Vector2 b, params (float pos, Color4 c)[] stops) =>
        C.CreateLinearGradientBrush(new LinearGradientBrushProperties(a, b), Stops(stops));
    public ID2D1RadialGradientBrush Radial(Vector2 center, float rx, float ry, params (float pos, Color4 c)[] stops) =>
        C.CreateRadialGradientBrush(new RadialGradientBrushProperties(center, Vector2.Zero, rx, ry), Stops(stops));

    // A gradient stop collection is a small GPU texture, and the glow used to
    // make five of them per frame, fifteen frames a second, all with the same
    // colors (they hold still at rest; only the positions drift). Collections
    // are kept by their stops for the device's lifetime, capped so animated
    // alphas can't grow it without bound. Brushes stay per use: they're cheap.
    readonly Dictionary<string, ID2D1GradientStopCollection> stopCache = new();
    int stopGen = -1;
    readonly StringBuilder stopKey = new();

    ID2D1GradientStopCollection Stops((float pos, Color4 c)[] stops)
    {
        if (stopGen != Gfx.Generation || stopCache.Count >= 256) { foreach (var v in stopCache.Values) v.Dispose(); stopCache.Clear(); stopGen = Gfx.Generation; }
        stopKey.Clear();
        foreach (var (pos, c) in stops)
            stopKey.Append((int)(pos * 4096)).Append(',').Append((int)(c.R * 1024)).Append(',').Append((int)(c.G * 1024)).Append(',').Append((int)(c.B * 1024)).Append(',').Append((int)(c.A * 1024)).Append(';');
        string key = stopKey.ToString();
        if (stopCache.TryGetValue(key, out var col)) return col;
        var gs = new GradientStop[stops.Length];
        for (int i = 0; i < stops.Length; i++) gs[i] = new GradientStop { Position = stops[i].pos, Color = stops[i].c };
        col = C.CreateGradientStopCollection(gs, Gamma.StandardRgb, ExtendMode.Clamp);
        stopCache[key] = col;
        return col;
    }

    // ---- layers ------------------------------------------------------------
    ID2D1Layer RentLayer() => layerPool.Count > 0 ? layerPool.Pop() : C.CreateLayer(null);

    /// <summary>Clip to a geometry and/or fade, until <see cref="Pop"/>.</summary>
    public void Push(ID2D1Geometry clip = null, float opacity = 1, ID2D1Brush opacityBrush = null)
    {
        if (clip == null && opacityBrush == null && (opacity >= 0.999f || RecordParts))
        {
            // only an opacity: nothing at all when it's full. Drawn in software, it's recorded and played back through
            // a layer only as big as what was drawn: a layer here covers the whole window, and Settings pushes one
            // for every greyed-out row. A GPU fills such a layer in a fraction of the time recording costs, so there
            // it stays a layer.
            var g = new Recorded();
            if (opacity < 0.999f && recDepth < 4) { StartRecording(g); g.Opacity = opacity; GroupsRecordedForTest++; }
            else if (opacity < 0.999f) g = null;   // too deep in recordings: a layer, as before
            if (g != null) { groups.Push(g); pushed.Push((null, false)); return; }
        }
        LayersForTest++;
        var l = RentLayer();
        var p = new LayerParameters1
        {
            ContentBounds = new RawRectF(-1e6f, -1e6f, 1e6f, 1e6f), GeometricMask = clip, MaskAntialiasMode = AntialiasMode.PerPrimitive,
            MaskTransform = Matrix3x2.Identity, Opacity = opacity, OpacityBrush = opacityBrush, LayerOptions = LayerOptions1.None,
        };
        C.PushLayer(p, l);
        pushed.Push((l, true));
    }
    public void Pop()
    {
        var (l, pooled) = pushed.Peek();
        if (l == null)
        {
            pushed.Pop();
            var g = groups.Pop();
            if (g.List != null) EndGroup(g);
            return;
        }
        C.PopLayer();
        pushed.Pop();
        if (pooled) layerPool.Push(l);
    }

    /// <summary>Plays a recorded opacity group back through a layer bounded to what it drew.</summary>
    void EndGroup(Recorded g)
    {
        StopRecording(g);
        var old = C.Transform;
        C.Transform = Matrix3x2.Identity;   // the recording already holds device-space drawing
        var bounds = C.GetImageLocalBounds(g.List);
        if (bounds.Right > bounds.Left && bounds.Bottom > bounds.Top)
        {
            // out to whole pixels and one more: a bound through a pixel clipped the soft edge of what was drawn
            float px = C.Dpi.Width / 96f, py = C.Dpi.Height / 96f;
            bounds = new RawRectF(MathF.Floor(bounds.Left * px - 1) / px, MathF.Floor(bounds.Top * py - 1) / py,
                MathF.Ceiling(bounds.Right * px + 1) / px, MathF.Ceiling(bounds.Bottom * py + 1) / py);
            var l = RentLayer();
            C.PushLayer(new LayerParameters1
            {
                ContentBounds = bounds, MaskAntialiasMode = AntialiasMode.PerPrimitive, MaskTransform = Matrix3x2.Identity,
                Opacity = g.Opacity, LayerOptions = LayerOptions1.None,
            }, l);
            C.DrawImage(g.List, InterpolationMode.NearestNeighbor, CompositeMode.SourceOver);
            C.PopLayer();
            layerPool.Push(l);
        }
        C.Transform = old;
        g.List.Dispose();
    }

    /// <summary>Drawing being recorded, to be played back when it's done (a fade's view, an opacity group).</summary>
    class Recorded
    {
        public ID2D1CommandList List;
        public ID2D1DeviceContext Main, Rec;
        public Stack<(ID2D1Layer, bool)> SavedPushed;
        public float Opacity = 1;
    }
    readonly Stack<Recorded> groups = new();
    /// <summary>Layers over the whole view for fades and opacity, as before (what the recorded way is checked against).</summary>
    internal static bool LayersAsBefore;
    /// <summary>Fades and opacity recorded and played back by parts: only when drawing in software (see <see cref="Push"/>).</summary>
    static bool RecordParts => !LayersAsBefore && Gfx.Software;
    internal int GroupsRecordedForTest, LayersForTest;

    void StartRecording(Recorded r)
    {
        if (recGen != Gfx.Generation) { foreach (var r0 in recs) r0.Dispose(); recs.Clear(); recGen = Gfx.Generation; }
        while (recs.Count <= recDepth)
        {
            var nc = Gfx.D2DDevice.CreateDeviceContext(DeviceContextOptions.None);
            nc.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;
            recs.Add(nc);
        }
        r.Rec = recs[recDepth++];
        r.List = C.CreateCommandList();
        r.Main = C;
        r.SavedPushed = new Stack<(ID2D1Layer, bool)>(pushed.Reverse());
        pushed.Clear();
        r.Rec.Target = r.List;
        r.Rec.Dpi = C.Dpi;
        r.Rec.UnitMode = C.UnitMode;
        r.Rec.BeginDraw();
        r.Rec.Transform = C.Transform;
        C = r.Rec;
    }

    void StopRecording(Recorded r)
    {
        while (pushed.Count > 0) Pop();   // anything left open inside it
        C = r.Main;
        recDepth--;
        foreach (var p in r.SavedPushed.Reverse()) pushed.Push(p);
        var res = r.Rec.EndDraw();
        if (res.Failure) Log.D("canvas", $"recording EndDraw 0x{res.Code:X8}");
        r.Rec.Target = null;
        r.List.Close();
    }
    public void ClipRect(Box b) => C.PushAxisAlignedClip(b.Raw, AntialiasMode.PerPrimitive);
    public void Unclip() => C.PopAxisAlignedClip();

    /// <summary>
    /// An open fade: the brush that fades its edges and, when it's being recorded (see <see cref="FadeClip"/>), the
    /// recording and what's needed to play it back.
    /// </summary>
    sealed class Fade : Recorded
    {
        public ID2D1LinearGradientBrush Brush;
        public Box View; public float Lead, Trail, Edge; public bool Across;
    }
    readonly Stack<Fade> fades = new();
    /// <summary>Fades drawn since this was last read (by recording, by a layer), for tests.</summary>
    internal int FadesRecordedForTest, FadesLayeredForTest;

    /// <summary>
    /// Clips to a scrolling view, fading the edges that have more to scroll
    /// toward, until <see cref="Unfade"/>. A hard clip sliced rows and tiles
    /// off mid-line, which read as broken rather than as "there's more".
    /// </summary>
    public void FadeClip(Box view, bool top, bool bottom, float edge = 18) => FadeClip(view, top ? 1f : 0f, bottom ? 1f : 0f, edge);

    /// <summary>How faded the top and bottom edges are, 0 (sharp) to 1.</summary>
    public void FadeClip(Box view, float top, float bottom, float edge = 18)
    {
        C.PushAxisAlignedClip(view.Raw, AntialiasMode.PerPrimitive);
        top = Math.Clamp(top, 0, 1); bottom = Math.Clamp(bottom, 0, 1);
        if ((top <= 0.001f && bottom <= 0.001f) || view.H < 4 * edge) { fades.Push(null); return; }
        float t = edge / view.H;
        var brush = Linear(new Vector2(view.X, view.Y), new Vector2(view.X, view.Bottom),
            (0, Col.Black.A(1 - top)), (t, Col.Black), (1 - t, Col.Black), (1, Col.Black.A(1 - bottom)));
        BeginFade(new Fade { Brush = brush, View = view, Lead = top, Trail = bottom, Edge = edge });
    }

    /// <summary>
    /// Starts a fade. A layer with the fading brush over the whole view drew everything in it twice (into the layer,
    /// then through the brush): with software drawing (no GPU) about 2 ms a frame for Settings' page, most of what it
    /// cost. So the view is recorded instead, and <see cref="Unfade"/> plays it back plainly where nothing fades and
    /// through a layer only over the faded edges. Too deep in recordings already, it's the layer as before.
    /// </summary>
    void BeginFade(Fade f)
    {
        if (!RecordParts || recDepth >= 4)
        {
            Push(null, 1, f.Brush);   // the layer reads the brush until it's popped
            FadesLayeredForTest++;
            fades.Push(f);
            return;
        }
        StartRecording(f);
        FadesRecordedForTest++;
        fades.Push(f);
    }

    /// <summary>
    /// Ends a recorded fade: the middle, where nothing fades, played back as it is; each faded edge through the brush.
    /// The parts meet on whole pixels (aliased clips, inside the view's own soft one), so no row is drawn twice or
    /// missed where they meet.
    /// </summary>
    void EndRecordedFade(Fade f)
    {
        StopRecording(f);

        // the edges in device pixels, rounded, so the parts share their borders exactly
        var m = C.Transform;
        float sx = C.Dpi.Width / 96f, sy = C.Dpi.Height / 96f;
        Box v = f.View;
        float lead = f.Lead > 0.001f ? f.Edge : 0, trail = f.Trail > 0.001f ? f.Edge : 0;
        float a0 = f.Across ? v.X : v.Y, a1 = f.Across ? v.Right : v.Bottom;
        // where the faded edges end, snapped to device pixels along the fade, back in this transform's units
        float scale = f.Across ? m.M11 * sx : m.M22 * sy, offset = f.Across ? m.M31 * sx : m.M32 * sy;
        float Snap(float u) => scale == 0 ? u : (MathF.Round(u * scale + offset) - offset) / scale;
        float cut0 = Snap(a0 + lead), cut1 = Snap(a1 - trail);
        float far = 1e5f;   // the view's own clip, already pushed, bounds every part
        Box Part(float p0, float p1) => f.Across ? new Box(p0, v.Y - far, p1 - p0, 2 * far) : new Box(v.X - far, p0, 2 * far, p1 - p0);
        void Play()
        {
            var old = C.Transform;
            C.Transform = Matrix3x2.Identity;   // the recording already holds device-space drawing
            C.DrawImage(f.List, InterpolationMode.NearestNeighbor, CompositeMode.SourceOver);
            C.Transform = old;
        }
        void Through(Box part, bool faded)
        {
            if (part.W <= 0 || part.H <= 0) return;
            C.PushAxisAlignedClip(part.Raw, AntialiasMode.Aliased);
            if (faded) Push(null, 1, f.Brush);
            Play();
            if (faded) Pop();
            C.PopAxisAlignedClip();
        }
        if (lead > 0) Through(Part(a0 - far, cut0), true);
        Through(Part(lead > 0 ? cut0 : a0 - far, trail > 0 ? cut1 : a1 + far), false);
        if (trail > 0) Through(Part(cut1, a1 + far), true);
        f.List.Dispose();
    }

    /// <summary>
    /// A scrolling list's clip: each edge fades in as you scroll away from that end, over the first 1.5 fade
    /// heights, and eases out as you arrive back. It switched on in one frame, the moment the list moved.
    /// </summary>
    public void FadeScroll(Box view, float scroll, float maxScroll, float edge = 18)
    {
        var (top, bottom) = ScrollFade(scroll, maxScroll, edge);
        FadeClip(view, top, bottom, edge);
    }

    /// <summary>How faded a list's top and bottom are, scrolled <paramref name="scroll"/> of <paramref name="maxScroll"/>.</summary>
    public static (float top, float bottom) ScrollFade(float scroll, float maxScroll, float edge = 18)
    {
        float ramp = edge * 1.5f;
        return (Math.Clamp(scroll / ramp, 0, 1), Math.Clamp((maxScroll - scroll) / ramp, 0, 1));
    }

    /// <summary>
    /// Like <see cref="FadeClip"/>, across: how faded the left and right edges are, 0 (sharp) to 1. Text that
    /// runs on past an edge fades out there instead of being sliced off.
    /// </summary>
    public void FadeClipX(Box view, float left, float right, float edge = 16)
    {
        C.PushAxisAlignedClip(view.Raw, AntialiasMode.PerPrimitive);
        left = Math.Clamp(left, 0, 1); right = Math.Clamp(right, 0, 1);
        if ((left <= 0.001f && right <= 0.001f) || view.W < 3 * edge) { fades.Push(null); return; }
        float t = edge / view.W;
        var brush = Linear(new Vector2(view.X, view.Y), new Vector2(view.Right, view.Y),
            (0, Col.Black.A(1 - left)), (t, Col.Black), (1 - t, Col.Black), (1, Col.Black.A(1 - right)));
        BeginFade(new Fade { Brush = brush, View = view, Lead = left, Trail = right, Edge = edge, Across = true });
    }

    readonly Dictionary<string, double> marqueeStart = new();
    /// <summary>The wait at the start before a long title slides, and at its end before it slides back, in seconds.</summary>
    public const double MarqueeHoldStart = 2.2, MarqueeHoldEnd = 1.6;
    /// <summary>How fast it slides, DIPs a second: slow enough to read along.</summary>
    public const float MarqueeSpeed = 28;

    /// <summary>
    /// How far a title that's <paramref name="over"/> DIPs too long has slid, <paramref name="t"/> seconds after
    /// it appeared: it rests at the start, eases along to the end, rests, and eases back, over and over.
    /// </summary>
    public static float MarqueeOffset(float over, double t)
    {
        if (over <= 0) return 0;
        double glide = Math.Max(1.2, over / MarqueeSpeed), cycle = MarqueeHoldStart + glide + MarqueeHoldEnd + glide;
        t %= cycle;
        static double Ease(double x) => x < 0.5 ? 2 * x * x : 1 - Math.Pow(-2 * x + 2, 2) / 2;   // slow in, slow out
        double p = t < MarqueeHoldStart ? 0
            : t < MarqueeHoldStart + glide ? Ease((t - MarqueeHoldStart) / glide)
            : t < MarqueeHoldStart + glide + MarqueeHoldEnd ? 1
            : 1 - Ease((t - MarqueeHoldStart - glide - MarqueeHoldEnd) / glide);
        return (float)(p * over);
    }

    /// <summary>
    /// Text that fits is drawn as usual. Text that doesn't slides slowly back and forth inside its box so all of
    /// it can be read, instead of ending in "...": its edges fade where more of it lies beyond, and each fade
    /// clears as the text reaches that end.
    /// </summary>
    /// <param name="tail">more text after it in another color (the pill's " - artist" in grey), sliding as one line</param>
    public void Marquee(string text, Box b, float size, Color4 color, FontWeight weight, double now, VAlign va = VAlign.Middle, string tail = null, Color4 tailColor = default)
    {
        if (string.IsNullOrEmpty(text)) return;
        float headW = Measure(text, size, weight).w, tailW = string.IsNullOrEmpty(tail) ? 0 : Measure(tail, size, weight).w;
        float tw = headW + tailW;
        if (tw <= b.W + 0.5f)
        {
            Text(text, b, size, color, weight, HAlign.Left, va);
            if (tailW > 0) Text(tail, new Box(b.X + headW, b.Y, b.W - headW, b.H), size, tailColor, weight, HAlign.Left, va);
            return;
        }
        // keyed by its width too: while the window grows or shrinks around it, the box changes every frame, and
        // sliding by a share of a changing distance jumped back and forth. A new width starts again from rest.
        // and by its size: the Now Playing card switches its title between two sizes as it grows
        string key = text + "|" + tail + "|" + MathF.Round(b.W) + "|" + size + "|" + (int)weight;
        if (!marqueeStart.TryGetValue(key, out double start))
        {
            if (marqueeStart.Count > 64) marqueeStart.Clear();
            marqueeStart[key] = start = now;
        }
        float over = tw - b.W, off = MarqueeOffset(over, now - start);
        marqueeFrame = Frame;
        bool gliding = off > 0.01f && off < over - 0.01f;
        if (gliding) glideFrame = Frame;
        else off = MathF.Round(off);   // resting at an end: on whole pixels, crisp
        // the edges fade only where there's more to read, and ease off as it arrives
        FadeClipX(new Box(b.X, b.Y - 4, b.W, b.H + 8), Math.Clamp(off / 10, 0, 1), Math.Clamp((over - off) / 10, 0, 1));
        Text(text, new Box(b.X - off, b.Y, headW + 6, b.H), size, color, weight, HAlign.Left, va, moving: gliding);
        if (tailW > 0) Text(tail, new Box(b.X - off + headW, b.Y, tailW + 6, b.H), size, tailColor, weight, HAlign.Left, va, moving: gliding);
        Unfade();
    }

    /// <summary>How fast a long message scrolls up, DIPs a second, at the least: about a line every 1.2 s.</summary>
    public const float MarqueeVSpeed = 13;

    /// <summary>
    /// How far a message <paramref name="over"/> DIPs taller than its box has scrolled, <paramref name="t"/> seconds in.
    /// Given the time it's on screen (<paramref name="within"/>), it rests, scrolls to the end (faster if that's
    /// what it takes to get there in time) and stays; without one, it goes back and forth like a title.
    /// </summary>
    public static float MarqueeVOffset(float over, double t, double within)
    {
        if (over <= 0) return 0;
        const double hold = 1.4, endHold = 1.2;
        static double Ease(double x) => x < 0.5 ? 2 * x * x : 1 - Math.Pow(-2 * x + 2, 2) / 2;
        if (within <= 0)
        {
            double g = Math.Max(1.2, over / MarqueeVSpeed), cycle = hold + g + endHold + g;
            t %= cycle;
            double q = t < hold ? 0 : t < hold + g ? Ease((t - hold) / g) : t < hold + g + endHold ? 1 : 1 - Ease((t - hold - g - endHold) / g);
            return (float)(q * over);
        }
        double glide = Math.Max(1.0, Math.Min(over / MarqueeVSpeed, within - hold - endHold));
        return (float)(over * (t < hold ? 0 : Ease(Math.Min(1, (t - hold) / glide))));
    }

    /// <summary>
    /// A message wrapped in its box; one taller than the box scrolls up slowly so all of it can be read (like a
    /// long title slides sideways), its top and bottom fading where more of it lies beyond.
    /// </summary>
    public void MarqueeV(string text, Box b, float size, Color4 color, FontWeight weight, double now, double within = 0)
    {
        if (string.IsNullOrEmpty(text)) return;
        float h = Measure(text, size, weight, b.W, true).h;
        if (h <= b.H + 0.5f) { Text(text, b, size, color, weight, HAlign.Left, VAlign.Top, true); return; }
        string key = "v|" + text + "|" + MathF.Round(b.W) + "|" + size;
        if (!marqueeStart.TryGetValue(key, out double start)) { if (marqueeStart.Count > 64) marqueeStart.Clear(); marqueeStart[key] = start = now; }
        float over = h - b.H, off = MarqueeVOffset(over, now - start, within);
        marqueeFrame = Frame;
        bool gliding = off > 0.01f && off < over - 0.01f;
        if (gliding) glideFrame = Frame; else off = MathF.Round(off);
        FadeScroll(new Box(b.X - 2, b.Y, b.W + 4, b.H), off, over, 6);
        Text(text, new Box(b.X, b.Y - off, b.W, h + 4), size, color, weight, HAlign.Left, VAlign.Top, true, moving: gliding);
        Unfade();
    }

    /// <summary>
    /// A list is gliding to a new scroll position: its text is drawn unsnapped until the list's fade ends. A fade
    /// inside it (a row's sliding title) ending used to turn this off, and every row after it hopped a pixel at a
    /// time while the rest of the list glided: choppy scrolling.
    /// </summary>
    public bool MovingText { get => movingText; set { movingText = value; movingDepth = fades.Count; } }
    bool movingText;
    int movingDepth;

    public void Unfade()
    {
        var f = fades.Pop();
        if (fades.Count <= movingDepth) movingText = false;
        if (f?.List != null) EndRecordedFade(f);
        else if (f != null) Pop();
        f?.Brush.Dispose();
        C.PopAxisAlignedClip();
    }

    public Matrix3x2 Transform { get => C.Transform; set => C.Transform = value; }

    /// <summary>Scale about a point, composed with the current transform.</summary>
    public Matrix3x2 ScaleAbout(float s, float cx, float cy)
    {
        var old = C.Transform;
        C.Transform = Matrix3x2.CreateScale(s, s, new Vector2(cx, cy)) * old;
        return old;
    }

    // ---- effects -----------------------------------------------------------
    void DropEffects()
    {
        foreach (var l in blurs) { foreach (var b in l) b.Dispose(); l.Clear(); }
        foreach (var l in shadows) { foreach (var b in l) b.Dispose(); l.Clear(); }
        effectGen = Gfx.Generation;
    }
    GaussianBlur NextBlur()
    {
        if (effectGen != Gfx.Generation) DropEffects();
        var pool = blurs[recDepth];
        if (blurUsed[recDepth] == pool.Count) pool.Add(new GaussianBlur(C) { BorderMode = BorderMode.Soft, Optimization = GaussianBlurOptimization.Balanced });
        return pool[blurUsed[recDepth]++];
    }
    Shadow NextShadow()
    {
        if (effectGen != Gfx.Generation) DropEffects();
        var pool = shadows[recDepth];
        if (shadowUsed[recDepth] == pool.Count) pool.Add(new Shadow(C) { Optimization = ShadowOptimization.Balanced });
        return pool[shadowUsed[recDepth]++];
    }

    /// <summary>
    /// Draw <paramref name="draw"/> through a Gaussian blur. Used for the
    /// content cross-fade (Apple blurs content in and out as the window morphs)
    /// and for glows. Records into a command list so it costs nothing extra
    /// when sigma is ~0.
    /// </summary>
    public void Blurred(float sigma, Action draw, float opacity = 1)
    {
        if (opacity <= 0.003f) return;
        if (sigma < 0.35f)
        {
            if (opacity < 0.999f) { Push(null, opacity); draw(); Pop(); } else draw();
            return;
        }
        using var list = Record(draw);
        if (list == null) return;
        var blur = NextBlur();
        blur.SetInput(0, list, true);
        blur.StandardDeviation = sigma;
        var oldT = C.Transform;
        C.Transform = Matrix3x2.Identity;   // the command list already holds world-space content
        if (opacity < 0.999f) Push(null, opacity);
        C.DrawImage(blur, InterpolationMode.Linear, CompositeMode.SourceOver);
        if (opacity < 0.999f) Pop();
        C.Transform = oldT;
    }

    /// <summary>Records drawing to play back later (dispose it when done); null when it can't.</summary>
    public ID2D1CommandList Recording(Action draw) => Record(draw);

    /// <summary>Draws a <see cref="Recording"/> through a Gaussian blur: the blur without drawing the content again.</summary>
    public void BlurredRecording(ID2D1CommandList list, float sigma, float opacity = 1)
    {
        if (list == null || opacity <= 0.003f) return;
        var blur = NextBlur();
        blur.SetInput(0, list, true);
        blur.StandardDeviation = Math.Max(0.4f, sigma);
        var oldT = C.Transform;
        C.Transform = Matrix3x2.Identity;
        if (opacity < 0.999f) Push(null, opacity);
        C.DrawImage(blur, InterpolationMode.Linear, CompositeMode.SourceOver);
        if (opacity < 0.999f) Pop();
        C.Transform = oldT;
    }

    /// <summary>Soft drop shadow of whatever <paramref name="draw"/> paints.</summary>
    public void DropShadow(float sigma, Color4 color, float dy, Action draw)
    {
        using var list = Record(draw);
        if (list == null) return;
        var shadow = NextShadow();
        shadow.SetInput(0, list, true);
        shadow.BlurStandardDeviation = sigma;
        shadow.Color = new Vector4(color.R, color.G, color.B, color.A);
        var oldT = C.Transform;
        C.Transform = Matrix3x2.CreateTranslation(0, dy);
        C.DrawImage(shadow, InterpolationMode.Linear, CompositeMode.SourceOver);
        C.Transform = oldT;
    }

    readonly List<ID2D1DeviceContext> recs = new(); int recGen, recDepth;

    /// <summary>
    /// Record drawing into a command list on a second device context. Direct2D
    /// refuses a target change while clips or layers are pushed on the main
    /// context (EndDraw fails with 0x8899001E), and blurred content is always
    /// drawn inside the window's clip - so it is recorded on its own context,
    /// with the current transform and DPI, and played back as an image.
    /// </summary>
    ID2D1CommandList Record(Action draw)
    {
        // one recording context per nesting level: a blur drawn inside a blur
        // (artwork glow inside the page cross-fade) needs its own target too
        if (recDepth >= 4) { draw(); return null; }
        var r = new Recorded();
        StartRecording(r);
        try { draw(); }
        finally { StopRecording(r); }   // a draw that threw mid-layer must not leak it
        return r.List;
    }

    /// <summary>
    /// Render <paramref name="draw"/> once into a bitmap the size of the target
    /// (on a side context, so it works mid-frame). Used to cache the window's
    /// static chrome - glow blurs are the expensive part of a frame, and at rest
    /// they do not change.
    /// </summary>
    public ID2D1Bitmap1 Snapshot(ID2D1Bitmap1 reuse, Action draw)
    {
        var px = C.PixelSize;
        var dpi = C.Dpi;
        if (reuse == null || reuse.PixelSize.Width != px.Width || reuse.PixelSize.Height != px.Height || snapGen != Gfx.Generation)
        {
            reuse?.Dispose();
            reuse = C.CreateBitmap(new SizeI(px.Width, px.Height), new BitmapProperties1(
                new Vortice.DCommon.PixelFormat(Vortice.DXGI.Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied), dpi.Width, dpi.Height, BitmapOptions.Target));
            snapGen = Gfx.Generation;
        }
        if (recGen != Gfx.Generation) { foreach (var r0 in recs) r0.Dispose(); recs.Clear(); recGen = Gfx.Generation; }
        while (recs.Count <= recDepth) { var nc = Gfx.D2DDevice.CreateDeviceContext(DeviceContextOptions.None); nc.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale; recs.Add(nc); }
        var rec = recs[recDepth++];
        var main = C;
        var savedPushed = new Stack<(ID2D1Layer, bool)>(pushed.Reverse()); pushed.Clear();
        rec.Target = reuse; rec.Dpi = dpi; rec.UnitMode = main.UnitMode;
        // it records where things land on the page: drawn under a transform (the page sits below the title bar),
        // its content keeps that, so a recording played back at the origin lines up with the page
        rec.BeginDraw(); rec.Clear(new Color4(0, 0, 0, 0)); rec.Transform = main.Transform;
        C = rec;
        try { draw(); }
        finally
        {
            while (pushed.Count > 0) Pop();
            C = main; recDepth--;
            foreach (var p in savedPushed.Reverse()) pushed.Push(p);
            var r = rec.EndDraw();
            if (r.Failure) Log.D("canvas", $"snapshot EndDraw 0x{r.Code:X8}");
            rec.Target = null;
        }
        return reuse;
    }
    int snapGen;

    public void DrawBitmapAtOrigin(ID2D1Bitmap1 b)
    {
        var old = C.Transform; C.Transform = Matrix3x2.Identity;
        C.DrawImage(b, InterpolationMode.NearestNeighbor, CompositeMode.SourceOver);
        C.Transform = old;
    }

    // ---- text --------------------------------------------------------------
    public IDWriteTextFormat Format(float size, FontWeight weight = FontWeight.Normal, string family = null, bool italic = false,
                                    HAlign align = HAlign.Left, bool wrap = false, bool trim = true, bool rtl = false)
    {
        family ??= size >= 20 ? DisplayFont : size <= 11 ? SmallFont : TextFont;
        string key = $"{family}|{size:0.0}|{(int)weight}|{italic}|{align}|{wrap}|{trim}|{rtl}";
        if (formats.TryGetValue(key, out var f)) return f;
        f = Gfx.DWrite.CreateTextFormat(family, null, weight, italic ? FontStyle.Italic : FontStyle.Normal, FontStretch.Normal, size, "en-us");
        f.TextAlignment = align switch { HAlign.Center => TextAlignment.Center, HAlign.Right => TextAlignment.Trailing, _ => TextAlignment.Leading };
        f.ParagraphAlignment = ParagraphAlignment.Near;
        f.WordWrapping = wrap ? WordWrapping.Wrap : WordWrapping.NoWrap;
        if (rtl) f.ReadingDirection = ReadingDirection.RightToLeft;   // leading is then the right edge
        if (trim)
        {
            ellipsisFmt ??= Gfx.DWrite.CreateTextFormat(TextFont, 12);
            ellipsis ??= Gfx.DWrite.CreateEllipsisTrimmingSign(ellipsisFmt);
            f.SetTrimming(new Trimming { Granularity = TrimmingGranularity.Character }, ellipsis);
        }
        formats[key] = f;
        return f;
    }

    public IDWriteTextLayout Layout(string text, IDWriteTextFormat fmt, float maxW, float maxH = 1000)
    {
        text ??= "";
        string key = $"{fmt.NativePointer}|{maxW:0.0}|{maxH:0}|{text}";
        if (layouts.TryGetValue(key, out var e)) { layouts[key] = (e.layout, Frame); return e.layout; }
        var l = Gfx.DWrite.CreateTextLayout(text, fmt, Math.Max(1, maxW), Math.Max(1, maxH));
        layouts[key] = (l, Frame);
        return l;
    }

    void TrimLayouts()
    {
        if (layouts.Count < 400) return;
        foreach (var k in layouts.Where(kv => Frame - kv.Value.used > 240).Select(kv => kv.Key).ToList())
        {
            layouts[k].layout.Dispose(); layouts.Remove(k);
        }
    }

    /// <summary>Draws text inside a box; returns the laid-out width.</summary>
    public float Text(string text, Box b, float size, Color4 color, FontWeight weight = FontWeight.Normal, HAlign align = HAlign.Left,
                      VAlign valign = VAlign.Middle, bool wrap = false, string family = null, bool italic = false, bool moving = false)
    {
        if (string.IsNullOrEmpty(text) || color.A <= 0.003f || b.W <= 1) return 0;
        var fmt = Format(size, weight, family, italic, align, wrap);
        var l = Layout(text, fmt, b.W, wrap ? b.H : 1000);
        var m = l.Metrics;
        float y = valign switch { VAlign.Top => b.Y, VAlign.Bottom => b.Bottom - m.Height, _ => b.Y + (b.H - m.Height) / 2 };
        // moving text isn't snapped to whole pixels: snapped, it hopped a pixel at a time and looked choppy
        moving |= MovingText;
        C.DrawTextLayout(new Vector2(b.X, y), l, Brush(color), DrawTextOptions.EnableColorFont | DrawTextOptions.Clip | (moving ? DrawTextOptions.NoSnap : 0));
        return m.WidthIncludingTrailingWhitespace;
    }

    /// <summary>A word of a lyric line: which characters, how far it has been sung (0 to 1), and whether it's too quick to sweep (it fades in).</summary>
    public readonly record struct Sung(int Start, int Length, float Progress, bool Fade);

    /// <summary>
    /// Wrapped text drawn in <paramref name="dim"/>, each of <paramref name="words"/> lit in <paramref name="lit"/>
    /// as far as it has been sung: a lit edge sweeps across a word over the time it's sung (left to right, or right
    /// to left for a right-to-left language), softened over part of the word; a word sung too quickly to sweep
    /// fades in. With <paramref name="glow"/>, what's lit glows softly. Works on characters as laid out, so words
    /// without spaces (Japanese, Chinese) and joined scripts fill as they're drawn. Returns the text's height.
    /// </summary>
    public float FillWords(string text, Box b, float size, FontWeight weight, Color4 dim, Color4 lit, IReadOnlyList<Sung> words, bool rtl, Color4? glow = null, float glowAlpha = 0)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var fmt = Format(size, weight, null, false, HAlign.Left, true, false, rtl);
        var l = Layout(text, fmt, b.W, b.H);
        var at = new Vector2(b.X, b.Y);
        if (dim.A > 0.003f) C.DrawTextLayout(at, l, Brush(dim), DrawTextOptions.NoSnap);
        var pieces = new List<(Box r, float p, bool fade)>();
        var hm = new HitTestMetrics[8];
        foreach (var w in words)
        {
            if (w.Progress <= 0 || w.Length <= 0 || w.Start >= text.Length) continue;
            int len = Math.Min(w.Length, text.Length - w.Start);
            l.HitTestTextRange((uint)w.Start, (uint)len, b.X, b.Y, hm, out uint n);
            for (int i = 0; i < Math.Min(n, (uint)hm.Length); i++)
                pieces.Add((new Box(hm[i].Left, hm[i].Top - 3, hm[i].Width, hm[i].Height + 6), Math.Clamp(w.Progress, 0, 1), w.Fade));
        }
        void Lit(Color4 col)
        {
            foreach (var (r, p, fade) in pieces)
            {
                // a little past the word's box either side, for glyphs that reach over it
                ClipRect(new Box(r.X - 1.5f, r.Y, r.W + 3, r.H));
                if (p >= 0.999f) C.DrawTextLayout(at, l, Brush(col), DrawTextOptions.NoSnap);
                else if (fade)
                {
                    Push(null, (float)Ease.OutCubic(p));
                    C.DrawTextLayout(at, l, Brush(col), DrawTextOptions.NoSnap);
                    Pop();
                }
                else
                {
                    // the edge travels the word and its soft fringe in the time the word is sung
                    float feather = Math.Min(r.W * 0.6f, size * 0.8f) + 2, travel = r.W + feather;
                    float edge = rtl ? r.Right - travel * p : r.X + travel * p;
                    using var mask = rtl
                        ? Linear(new Vector2(edge + feather, 0), new Vector2(edge, 0), (0, Col.White), (1, Col.White.A(0)))
                        : Linear(new Vector2(edge - feather, 0), new Vector2(edge, 0), (0, Col.White), (1, Col.White.A(0)));
                    Push(null, 1, mask);
                    C.DrawTextLayout(at, l, Brush(col), DrawTextOptions.NoSnap);
                    Pop();
                }
                Unclip();
            }
        }
        if (glow is { } g && glowAlpha > 0.003f && pieces.Count > 0) Blurred(size * 0.4f, () => Lit(g), glowAlpha);
        Lit(lit);
        return l.Metrics.Height;
    }

    public (float w, float h) Measure(string text, float size, FontWeight weight = FontWeight.Normal, float maxW = 4000, bool wrap = false, string family = null)
    {
        if (string.IsNullOrEmpty(text)) return (0, size * 1.33f);
        var l = Layout(text, Format(size, weight, family, false, HAlign.Left, wrap), maxW);
        var m = l.Metrics;
        return (m.WidthIncludingTrailingWhitespace, m.Height);
    }

    /// <summary>
    /// Vertical center of the text's actual ink within its layout. Script fonts
    /// carry tall ascenders and descenders, so centering the line box leaves the
    /// letters visibly low; this centers what you actually see.
    /// </summary>
    public static float InkCenter(Vortice.DirectWrite.IDWriteTextLayout l)
    {
        var o = l.OverhangMetrics;
        float top = -o.Top, bottom = l.MaxHeight + o.Bottom;
        return (top + bottom) / 2;
    }

    /// <summary>A Segoe Fluent Icons glyph centered on (cx, cy).</summary>
    public void Icon(char glyph, float cx, float cy, float size, Color4 color)
    {
        if (color.A <= 0.003f) return;
        var fmt = Format(size, FontWeight.Normal, IconFont, false, HAlign.Center, false, false);
        var l = Layout(glyph.ToString(), fmt, size * 2, size * 2);
        var m = l.Metrics;
        C.DrawTextLayout(new Vector2(cx - size, cy - m.Height / 2), l, Brush(color), DrawTextOptions.None);
    }

    /// <summary>A color emoji (Segoe UI Emoji) centered on (cx, cy).</summary>
    public void Emoji(string e, float cx, float cy, float size, float alpha = 1)
    {
        if (string.IsNullOrEmpty(e) || alpha <= 0.003f) return;
        var fmt = Format(size, FontWeight.Normal, "Segoe UI Emoji", false, HAlign.Center, false, false);
        var l = Layout(e, fmt, size * 3, size * 3);
        var m = l.Metrics;
        if (alpha < 0.999f) Push(null, alpha);
        C.DrawTextLayout(new Vector2(cx - size * 1.5f, cy - m.Height / 2), l, Brush(Col.White), DrawTextOptions.EnableColorFont);
        if (alpha < 0.999f) Pop();
    }

    // ---- images ------------------------------------------------------------
    /// <summary>Decode an image (album art, icons) into a GPU bitmap. Call on the UI thread.</summary>
    public static ID2D1Bitmap1 Decode(ID2D1DeviceContext ctx, byte[] data)
    {
        if (data == null || data.Length == 0) return null;
        try
        {
            return Gfx.DecodeImage(data, frame =>
            {
                using var conv = Gfx.Wic.CreateFormatConverter();
                conv.Initialize(frame, PixelFormat.Format32bppPBGRA, BitmapDitherType.None, null, 0, BitmapPaletteType.Custom).CheckError();
                return ctx.CreateBitmapFromWicBitmap(conv, null);
            });
        }
        catch (Exception ex) { Log.D("canvas", "image decode failed: " + ex.Message); return null; }
    }

    public static ID2D1Bitmap1 FromBgra(ID2D1DeviceContext ctx, byte[] bgraPremul, int w, int h)
    {
        unsafe
        {
            fixed (byte* p = bgraPremul)
                return ctx.CreateBitmap(new SizeI(w, h), (nint)p, (uint)(w * 4),
                    new BitmapProperties1(new Vortice.DCommon.PixelFormat(Vortice.DXGI.Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied)));
        }
    }

    public void Image(ID2D1Bitmap img, Box dst, float opacity = 1, float radius = 0)
    {
        if (img == null || opacity <= 0.003f) return;
        var sz = img.Size;
        // cover-fit: crop the source to the destination's aspect
        float sa = sz.Width / sz.Height, da = dst.W / dst.H;
        RawRectF src = sa > da
            ? new RawRectF((sz.Width - sz.Height * da) / 2, 0, (sz.Width + sz.Height * da) / 2, sz.Height)
            : new RawRectF(0, (sz.Height - sz.Width / da) / 2, sz.Width, (sz.Height + sz.Width / da) / 2);
        if (radius > 0)
        {
            using var g = Gfx.D2DFactory.CreateRoundedRectangleGeometry(new RoundedRectangle(dst.Raw, radius, radius));
            Push(g, 1);
            C.DrawBitmap(img, dst.Raw, opacity, Vortice.Direct2D1.BitmapInterpolationMode.Linear, src);
            Pop();
        }
        else C.DrawBitmap(img, dst.Raw, opacity, Vortice.Direct2D1.BitmapInterpolationMode.Linear, src);
    }
}

/// <summary>Segoe Fluent Icons code points used across the views.</summary>
public static class Glyph
{
    public const char Play = '', Pause = '', Next = '', Prev = '', Music = '', Volume = '', Mute = '',
        Volume1 = '', Volume2 = '', Volume3 = '', Bluetooth = '', Headphones = '', Display = '', Tv = '',
        Battery = '', Charging = '', Plug = '', Brightness = '', Settings = '', Search = '', Note = '',
        Folder = '', File = '', Clipboard = '', Cloud = '', Sun = '', Moon = '', Rain = '',
        Home = '', Lightbulb = '', Power = '', Timer = '', Close = '', Check = '', Add = '',
        Delete = '', Bell = '', Phone = '', PhoneEnd = '', Keyboard = '', CapsLock = '', Globe = '',
        Thermometer = '', Flame = '', Scene = '', Script = '', Automation = '',
        ToggleOn = '', Up = '', Down = '', Left = '', Right = '', OpenFile = '', Shield = '',
        Pin = '', Unpin = '', Copy = '', More = '', Link = '', App = '', Shuffle = '', Repeat = '',
        Airplay = '', Warning = '', Error = '', Wifi = '', Eye = '', Drop = '', Calendar = '', Clock = '',
        Wind = '', Sparkle = '', Run = '', Uninstall = '', Location = '', Refresh = '',
        Mail = '', Message = '', Back = '', Forward = '', Lock = '', Cast = '', Remote = '', Button = '', Download = '', Video = '', Convert = '', Stop = '', Star = '';
}
