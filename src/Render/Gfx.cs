using Ombra.App;
using Ombra.Native;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using Vortice.WIC;
using D2DFactory = Vortice.Direct2D1.ID2D1Factory1;
using FeatureLevel = Vortice.Direct3D.FeatureLevel;

namespace Ombra.Render;

/// <summary>
/// The process-wide GPU objects: one D3D11 device on the low-power adapter, the
/// Direct2D device over it, DirectWrite, WIC and DirectComposition. Every window
/// shares them. When the device is lost (driver update, GPU reset, a hybrid-GPU
/// switch) <see cref="Recover"/> rebuilds everything and each surface rebuilds its
/// swap chain on the next frame; nothing has to restart.
/// </summary>
public static class Gfx
{
    public static ID3D11Device Device { get; private set; }
    public static IDXGIDevice DxgiDevice { get; private set; }
    public static D2DFactory D2DFactory { get; private set; }
    public static ID2D1Device D2DDevice { get; private set; }
    public static IDWriteFactory DWrite { get; private set; }
    public static IWICImagingFactory Wic { get; private set; }

    /// <summary>
    /// Decodes an image held in memory and hands its first frame to <paramref name="use"/>.
    ///
    /// The bytes go to WIC as its own memory stream over a pinned copy, never as
    /// a .NET Stream: Vortice wraps a .NET stream in a managed COM object, and
    /// WIC can release that object after .NET has disposed it ("Shadow
    /// SharpGen.Runtime.IUnknown is dead"), which ends the process. Media apps
    /// opening and closing sessions every few hundred milliseconds (a website
    /// autoplaying previews) made that race real. Everything is decoded on load
    /// and released before the bytes are unpinned.
    /// </summary>
    public static T DecodeImage<T>(byte[] data, Func<IWICBitmapFrameDecode, T> use)
    {
        var pin = System.Runtime.InteropServices.GCHandle.Alloc(data, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            using var stream = Wic.CreateStream();
            stream.Initialize(data).CheckError();   // WIC reads this array in place: it stays pinned until all is released
            using var dec = Wic.CreateDecoderFromStream(stream, DecodeOptions.CacheOnLoad);
            using var frame = dec.GetFrame(0);
            return use(frame);
        }
        finally { pin.Free(); }
    }
    public static IDCompositionDevice DComp { get; private set; }
    public static IDXGIFactory2 DxgiFactory { get; private set; }
    public static int Generation { get; private set; }
    public static string AdapterName { get; private set; } = "?";
    /// <summary>Software rendering (tests, or a machine with no usable GPU).</summary>
    public static bool Warp { get; private set; }
    /// <summary>Drawing on the processor (Windows' WARP), asked for or fallen back to: no GPU to do it.</summary>
    public static bool Software { get; internal set; }

    /// <summary>Only the imaging factory (tests decode images without a GPU device).</summary>
    public static void InitImaging() => Wic ??= new IWICImagingFactory();

    public static void Init(bool warp = false)
    {
        Warp = warp;
        D2DFactory ??= D2D1.D2D1CreateFactory<D2DFactory>(Vortice.Direct2D1.FactoryType.SingleThreaded);
        DWrite ??= Vortice.DirectWrite.DWrite.DWriteCreateFactory<IDWriteFactory>(Vortice.DirectWrite.FactoryType.Shared);
        Wic ??= new IWICImagingFactory();
        // once per run of the window: Shutdown lets it all go when the window closes
        if (Device == null) CreateDevice();
    }

    /// <summary>
    /// The window is tiny 2D work, so it draws on the power-saving GPU, as long as that GPU drives a screen. A
    /// laptop set to use its discrete GPU for the display (a MUX switch, Advanced Optimus) has its panel on the
    /// discrete one: drawn on the integrated GPU, every frame was copied across to it, and Present waited about
    /// 6 ms for the copy, so a 120 Hz scroll got a new frame only every other refresh. Then it draws on the GPU
    /// the screens are on (which is powered up for them anyway).
    /// </summary>
    static IDXGIAdapter1 PickAdapter()
    {
        using var f6 = DxgiFactory.QueryInterfaceOrNull<IDXGIFactory6>();
        if (f6 == null) return null;
        var found = new List<(IDXGIAdapter1 a, string name, bool screens)>();
        for (uint i = 0; f6.EnumAdapterByGpuPreference(i, GpuPreference.MinimumPower, out IDXGIAdapter1 a).Success; i++)
        {
            var d = a.Description1;
            if ((d.Flags & AdapterFlags.Software) != 0) { a.Dispose(); continue; }
            bool screens = a.EnumOutputs(0, out IDXGIOutput o).Success;
            o?.Dispose();
            found.Add((a, d.Description, screens));
        }
        if (found.Count == 0) return null;
        Log.I("gfx", "GPUs, most power-saving first: " + string.Join("; ", found.Select(f => f.name + (f.screens ? " (drives a screen)" : " (no screen)"))));
        var pick = found.FirstOrDefault(f => f.screens);
        if (pick.a == null) pick = found[0];
        foreach (var f in found) if (!ReferenceEquals(f.a, pick.a)) f.a.Dispose();
        return pick.a;
    }

    static void CreateDevice()
    {
        DxgiFactory = DXGI.CreateDXGIFactory2<IDXGIFactory2>(false);
        IDXGIAdapter1 adapter = null;
        if (!Warp)
        {
            try { adapter = PickAdapter(); }
            catch (Exception ex) { Log.W("gfx", "GPU preference query failed, using default adapter: " + ex.Message); }
        }
        var levels = new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0 };
        ID3D11Device dev = null;
        if (Warp)
        {
            D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Warp, DeviceCreationFlags.BgraSupport, levels, out dev).CheckError();
            AdapterName = "WARP"; Software = true;
        }
        else
        {
            var r = D3D11.D3D11CreateDevice(adapter, adapter == null ? DriverType.Hardware : DriverType.Unknown, DeviceCreationFlags.BgraSupport, levels, out dev);
            if (r.Failure)
            {
                Log.W("gfx", $"hardware device failed 0x{r.Code:X8}; falling back to WARP");
                D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Warp, DeviceCreationFlags.BgraSupport, levels, out dev).CheckError();
                AdapterName = "WARP (fallback)"; Software = true;
            }
            else { AdapterName = adapter?.Description1.Description ?? "default"; Software = false; }
        }
        adapter?.Dispose();
        Device = dev;
        DxgiDevice = dev.QueryInterface<IDXGIDevice>();
        D2DDevice = D2DFactory.CreateDevice(DxgiDevice);
        DComp = DCompositionCreate(DxgiDevice);
        Generation++;
        Log.I("gfx", $"device ready on {AdapterName} (generation {Generation})");
    }

    static IDCompositionDevice DCompositionCreate(IDXGIDevice dxgi)
    {
        return Vortice.DirectComposition.DComp.DCompositionCreateDevice<IDCompositionDevice>(dxgi);
    }

    /// <summary>
    /// Lets go of the GPU device and everything on it. Ombra only draws while its window is open; in the
    /// tray it holds no GPU memory at all. The next <see cref="Init"/> builds it all again.
    /// </summary>
    public static void Shutdown()
    {
        try { DComp?.Dispose(); } catch { }
        try { D2DDevice?.Dispose(); } catch { }
        try { DxgiDevice?.Dispose(); } catch { }
        try { Device?.Dispose(); } catch { }
        try { DxgiFactory?.Dispose(); } catch { }
        try { D2DFactory?.Dispose(); } catch { }
        try { DWrite?.Dispose(); } catch { }
        try { Wic?.Dispose(); } catch { }
        DComp = null; D2DDevice = null; DxgiDevice = null; Device = null; DxgiFactory = null;
        D2DFactory = null; DWrite = null; Wic = null;
        Generation++;
    }

    public static bool IsDeviceLost(int hr) =>
        hr == unchecked((int)0x887A0005) /*REMOVED*/ || hr == unchecked((int)0x887A0007) /*RESET*/ ||
        hr == unchecked((int)0x887A0020) /*DRIVER_INTERNAL*/ || hr == unchecked((int)0x8899000C) /*D2DERR_RECREATE_TARGET*/;

    public static void Recover(string why)
    {
        Log.W("gfx", "recovering GPU device: " + why);
        try { DComp?.Dispose(); } catch { }
        try { D2DDevice?.Dispose(); } catch { }
        try { DxgiDevice?.Dispose(); } catch { }
        try { Device?.Dispose(); } catch { }
        try { DxgiFactory?.Dispose(); } catch { }
        DComp = null; D2DDevice = null; DxgiDevice = null; Device = null; DxgiFactory = null;
        for (int i = 0; ; i++)
        {
            try { CreateDevice(); return; }
            catch (Exception ex)
            {
                // During a driver install the adapter can be missing for a few
                // seconds. Fall back to WARP rather than leaving the window dead.
                if (i >= 3) { Log.E("gfx", "device recreation keeps failing; using WARP", ex); Warp = true; CreateDevice(); return; }
                Thread.Sleep(500 * (i + 1));
            }
        }
    }
}

/// <summary>
/// One window's drawing surface: a composition swap chain (premultiplied alpha,
/// so the window is a true per-pixel-alpha overlay with nothing redirected
/// through GDI), its Direct2D context, and the DirectComposition visual that
/// puts it on the window. Rebuilt transparently after a device loss.
/// </summary>
public sealed class Surface : IDisposable
{
    public readonly nint Hwnd;
    public int Width { get; private set; }
    public int Height { get; private set; }
    public float Dpi { get; set; } = 96;
    public ID2D1DeviceContext Ctx { get; private set; }
    public nint FrameWaitHandle { get; private set; }

    IDXGIOutput output; nint outputFor; int outputGen;
    bool pacedByScreen;   // this frame was timed to its screen's refresh: Present needn't wait for one as well
    /// <summary>
    /// Waits for the refresh of the screen this window is on, then returns true; false when that screen isn't one
    /// this GPU drives (the caller paces as before). With two screens at different rates (a 120 Hz laptop panel
    /// and a 144 Hz monitor) Windows composes at the faster one's rate, and a window paced to that clock on the
    /// slower screen had one frame in six thrown away: a steady stutter. Paced to its own screen, each refresh
    /// shows one new frame.
    /// </summary>
    public bool WaitForScreenRefresh()
    {
        if (RefreshForTest != null) return RefreshForTest();
        try
        {
            nint mon = Win32.MonitorFromWindow(Hwnd, 2 /* nearest */);
            if (mon != outputFor || outputGen != Gfx.Generation)
            {
                output?.Dispose(); output = null; outputFor = mon; outputGen = Gfx.Generation;
                using var adapter = Gfx.DxgiDevice.GetAdapter();
                for (uint i = 0; adapter.EnumOutputs(i, out IDXGIOutput o).Success; i++)
                {
                    if (o.Description.Monitor == mon) { output = o; break; }
                    o.Dispose();
                }
                Log.D("gfx", output != null ? $"window paced to the refresh of {output.Description.DeviceName}" : "window's screen isn't on this GPU: paced by the swap chain");
            }
            if (output == null) return false;
            output.WaitForVBlank();
            pacedByScreen = true;
            return true;
        }
        catch { output?.Dispose(); output = null; return false; }
    }

    internal Func<bool> RefreshForTest;

    /// <summary>
    /// The main loop's wait: for a message or <paramref name="ms"/> and, when <paramref name="moving"/> has something
    /// in motion, for its next frame, which is then due (true). That's its own screen's refresh where it can be: on the
    /// swap chain's signal alone, a 120 Hz laptop beside a 144 Hz TV got frames 7 and 13 ms apart by turns.
    /// </summary>
    public static unsafe bool WaitForFrame(Surface moving, uint ms)
    {
        nint h = moving?.FrameWaitHandle ?? 0;
        if (h != 0 && moving.WaitForScreenRefresh()) return true;
        uint r = Win32.MsgWaitForMultipleObjectsEx(h != 0 ? 1u : 0u, &h, ms, Win32.QS_ALLINPUT, Win32.MWMO_INPUTAVAILABLE);
        return h != 0 && r == Win32.WAIT_OBJECT_0;
    }

    IDXGISwapChain1 swap;
    IDCompositionTarget target;
    IDCompositionVisual visual;
    ID2D1Bitmap1 backbuffer;
    int generation;
    bool drawing;


    public Surface(nint hwnd, int w, int h) { Hwnd = hwnd; Width = Math.Max(1, w); Height = Math.Max(1, h); }

    void Build()
    {
        Release();
        generation = Gfx.Generation;
        var desc = new SwapChainDescription1
        {
            Width = (uint)Width, Height = (uint)Height, Format = Format.B8G8R8A8_UNorm, BufferCount = 2,
            SwapEffect = SwapEffect.FlipSequential, BufferUsage = Usage.RenderTargetOutput, SampleDescription = new SampleDescription(1, 0),
            AlphaMode = Vortice.DXGI.AlphaMode.Premultiplied, Scaling = Scaling.Stretch, Flags = SwapChainFlags.FrameLatencyWaitableObject,
        };
        swap = Gfx.DxgiFactory.CreateSwapChainForComposition(Gfx.Device, desc);
        using (var s2 = swap.QueryInterface<IDXGISwapChain2>())
        {
            s2.MaximumFrameLatency = 1;
            FrameWaitHandle = s2.FrameLatencyWaitableObject;
        }
        Ctx = Gfx.D2DDevice.CreateDeviceContext(DeviceContextOptions.None);
        Ctx.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;   // ClearType cannot blend over transparency
        Ctx.UnitMode = UnitMode.Pixels;
        BindBackbuffer();
        Gfx.DComp.CreateTargetForHwnd(Hwnd, true, out target).CheckError();
        Gfx.DComp.CreateVisual(out visual).CheckError();
        visual.SetContent(swap).CheckError();
        target.SetRoot(visual).CheckError();
        Gfx.DComp.Commit().CheckError();
    }

    void BindBackbuffer()
    {
        backbuffer?.Dispose();
        using var surf = swap.GetBuffer<IDXGISurface>(0);
        var props = new BitmapProperties1(new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied),
            96, 96, BitmapOptions.Target | BitmapOptions.CannotDraw);
        backbuffer = Ctx.CreateBitmapFromDxgiSurface(surf, props);
        Ctx.Target = backbuffer;
    }

    public void Resize(int w, int h)
    {
        w = Math.Max(1, w); h = Math.Max(1, h);
        if (w == Width && h == Height) return;
        Width = w; Height = h;
        if (swap == null) return;
        Ctx.Target = null; backbuffer?.Dispose(); backbuffer = null;
        var r = swap.ResizeBuffers(2, (uint)w, (uint)h, Format.B8G8R8A8_UNorm, SwapChainFlags.FrameLatencyWaitableObject);
        if (r.Failure) { Log.W("gfx", $"ResizeBuffers 0x{r.Code:X8}; rebuilding surface"); Release(); return; }
        BindBackbuffer();
    }

    // Development only (OMBRA_BACKDROP=rrggbb): an opaque color behind the window,
    // so screenshots don't carry whatever is on the desktop underneath.
    static readonly Color4 Backdrop = int.TryParse(Environment.GetEnvironmentVariable("OMBRA_BACKDROP"), System.Globalization.NumberStyles.HexNumber, null, out int bd)
        ? new Color4(((bd >> 16) & 255) / 255f, ((bd >> 8) & 255) / 255f, (bd & 255) / 255f, 1) : new Color4(0, 0, 0, 0);

    /// <summary>Begin a frame. Coordinates are DIPs (the context's DPI is set).</summary>
    public ID2D1DeviceContext Begin()
    {
        if (swap == null || generation != Gfx.Generation) Build();
        Ctx.Dpi = new Vortice.Mathematics.Size(Dpi, Dpi);
        Ctx.UnitMode = UnitMode.Dips;
        Ctx.BeginDraw();
        Ctx.Clear(Backdrop);
        drawing = true;
        return Ctx;
    }

    /// <summary>How long the last frame's EndDraw (the GPU catching up) and Present took, for the perf log.</summary>
    public double LastEndDrawMs, LastPresentMs;
    double presentAvg;
    /// <summary>
    /// Present waits for the refresh itself here: it took most of a refresh, frame after frame (with the panel on a
    /// laptop's discrete GPU it did, even for an empty frame). Then the frame loop lets Present keep the time and
    /// doesn't wait for the swap chain's ready signal as well: that signal came a refresh after Present returned,
    /// so a frame came every other refresh (72 a second on a 144 Hz screen), and scrolling looked choppy. Where
    /// Present returns at once, the signal paces as before.
    /// </summary>
    public bool PresentWaits => presentAvg > 2.5;


    /// <param name="noWait">present only if that doesn't wait for the display: otherwise the frame is dropped (another window's smooth motion comes first)</param>
    public void End(bool noWait = false)
    {
        if (!drawing) return;
        drawing = false;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        var r = Ctx.EndDraw();
        LastEndDrawMs = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        if (r.Failure)
        {
            if (Gfx.IsDeviceLost(r.Code)) { Gfx.Recover($"EndDraw 0x{r.Code:X8}"); Release(); return; }
            Log.W("gfx", $"EndDraw 0x{r.Code:X8}");
        }
        long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
        uint sync = pacedByScreen ? 0u : 1u;
        pacedByScreen = false;
        var p = swap.Present(sync, noWait ? PresentFlags.DoNotWait : PresentFlags.None);
        if (noWait && p.Code == unchecked((int)0x887A000A)) { LastPresentMs = 0; return; }   // DXGI_ERROR_WAS_STILL_DRAWING: dropped
        LastPresentMs = System.Diagnostics.Stopwatch.GetElapsedTime(t1).TotalMilliseconds;
        if (!noWait && sync == 1) presentAvg += (Math.Min(LastPresentMs, 20) - presentAvg) * 0.2;   // one that wasn't allowed to wait says nothing
        if (p.Failure && Gfx.IsDeviceLost(p.Code)) { Gfx.Recover($"Present 0x{p.Code:X8}"); Release(); }
    }

    void Release()
    {
        if (Ctx != null) Ctx.Target = null;
        backbuffer?.Dispose(); backbuffer = null;
        Ctx?.Dispose(); Ctx = null;
        visual?.Dispose(); visual = null;
        target?.Dispose(); target = null;
        if (FrameWaitHandle != 0) { Win32.CloseHandle(FrameWaitHandle); FrameWaitHandle = 0; }
        swap?.Dispose(); swap = null;
    }

    public void Dispose()
    {
        Release();
        output?.Dispose(); output = null; outputFor = 0;   // it keeps the whole GPU adapter alive, and Ombra in the tray holds none
    }
}
