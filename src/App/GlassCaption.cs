using System.Runtime.InteropServices;
using Ombra.Native;
using Ombra.Render;
using Box = Ombra.Render.Box;
using FontWeight = Vortice.DirectWrite.FontWeight;

namespace Ombra.App;

/// <summary>
/// A window's title bar, drawn in the window's own glass (the settings window, the setup wizard). Windows' title bar is its own
/// light acrylic: over something bright it glowed while the window under it was tinted. The window takes the title
/// bar's room as its own (WM_NCCALCSIZE), draws the icon, the title and the buttons in Windows 11's sizes and
/// colors, and tells Windows which part is which (WM_NCHITTEST), so dragging, double-clicking to maximize, Snap
/// Layouts over the maximize button and resizing from the top edge all stay Windows' own.
/// </summary>
public sealed unsafe partial class GlassCaption
{
    /// <summary>The title bar's height and each of its buttons' width, as Windows 11 draws its own.</summary>
    public const float H = 32, ButtonW = 46;
    internal const int HTMINBUTTON = 8, HTMAXBUTTON = 9, HTCLOSE = 20, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14;

    readonly nint hwnd;
    readonly Func<float> scale;
    readonly Action redraw;
    public string Title;
    /// <summary>Whether it has a maximize button (and can be resized): the settings window does, the setup wizard doesn't.</summary>
    public bool CanMaximize;
    int hover, pressed;   // the button under the pointer, and the one pressed (hit-test codes)
    bool active = true;

    public GlassCaption(nint hwnd, Func<float> scale, Action redraw, string title, bool canMaximize)
    {
        this.hwnd = hwnd; this.scale = scale; this.redraw = redraw; Title = title; CanMaximize = canMaximize;
    }

    /// <summary>
    /// Makes the title bar's room the window's own: Windows asks the window again (WM_NCCALCSIZE). Called once the
    /// window keeps this caption, which then answers; asked from the constructor, the answer went to Windows'
    /// default handler and its own title bar stayed, above this one.
    /// </summary>
    public void Apply() =>
        Win32.SetWindowPos(hwnd, 0, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_FRAMECHANGED);

    int Buttons => CanMaximize ? 3 : 2;

    /// <summary>The button at <paramref name="x"/> (DIPs from the window's left) of a window <paramref name="w"/> wide, or 0.</summary>
    internal static int ButtonAt(float x, float w, bool canMaximize) =>
        x >= w - ButtonW ? HTCLOSE
        : canMaximize ? (x >= w - 2 * ButtonW ? HTMAXBUTTON : x >= w - 3 * ButtonW ? HTMINBUTTON : 0)
        : x >= w - 2 * ButtonW ? HTMINBUTTON : 0;

    static bool IsButton(nint code) => code is HTMINBUTTON or HTMAXBUTTON or HTCLOSE;

    /// <summary>The resize border's thickness in pixels (a maximized window hangs this far past the screen's edge).</summary>
    int FrameY() { uint d = (uint)(96 * scale()); return GetSystemMetricsForDpi(33 /*SM_CYFRAME*/, d) + GetSystemMetricsForDpi(92 /*SM_CXPADDEDBORDER*/, d); }

    /// <summary>The title bar's share of the window's messages; null for everything else.</summary>
    public nint? Handle(uint m, nint w, nint l)
    {
        switch (m)
        {
            case Win32.WM_NCCALCSIZE when w != 0:
            {
                // the client area takes the title bar's room; the side and bottom borders stay Windows' (resizing, the shadow)
                var r = (RECT*)l;
                int top = r->Top;
                Win32.DefWindowProcW(hwnd, m, w, l);
                // maximized, a window hangs past the screen by its resize border: the title bar starts on screen
                r->Top = top + (Win32.IsZoomed(hwnd) ? FrameY() : 0);
                return 0;
            }
            case Win32.WM_NCHITTEST:
            {
                nint def = Win32.DefWindowProcW(hwnd, m, w, l);
                if (def != Win32.HTCLIENT) return def;   // the side and bottom borders: Windows' own
                POINT p = new(Win32.LoWord(l), Win32.HiWord(l)); Win32.ScreenToClient(hwnd, ref p);
                Win32.GetClientRect(hwnd, out var rc);
                float s = scale(), x = p.X / s, y = p.Y / s;
                // the top edge resizes, as on any window (its border is part of the title bar's room now)
                if (CanMaximize && !Win32.IsZoomed(hwnd) && p.Y < FrameY())
                    return p.X < FrameY() * 2 ? HTTOPLEFT : p.X > rc.Width - FrameY() * 2 ? HTTOPRIGHT : HTTOP;
                if (y < H) { int b = ButtonAt(x, rc.Width / s, CanMaximize); return b != 0 ? b : Win32.HTCAPTION; }
                return Win32.HTCLIENT;
            }
            case 0xA0 /*WM_NCMOUSEMOVE*/:
            {
                var tme = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = Win32.TME_LEAVE | 0x10 /*TME_NONCLIENT*/, hwndTrack = hwnd };
                Win32.TrackMouseEvent(ref tme);
                int was = hover; hover = IsButton(w) ? (int)w : 0;
                if (was != hover) redraw();
                return null;
            }
            case 0x2A2 /*WM_NCMOUSELEAVE*/: hover = 0; pressed = 0; redraw(); return 0;
            // pressed here: Windows would draw its old buttons over the title bar
            case Win32.WM_NCLBUTTONDOWN when IsButton(w): pressed = (int)w; redraw(); return 0;
            case 0xA2 /*WM_NCLBUTTONUP*/ when IsButton(w):
            {
                bool same = pressed == (int)w;
                pressed = 0; redraw();
                if (same) Press((int)w);
                return 0;
            }
            case 0xA3 /*WM_NCLBUTTONDBLCLK*/ when IsButton(w): return 0;   // a double-click on a button isn't a maximize
            case Win32.WM_LBUTTONUP: pressed = 0; return null;
            case Win32.WM_ACTIVATE: active = Win32.LoWord(w) != 0; redraw(); return null;
        }
        return null;
    }

    void Press(int code)
    {
        if (code == HTMINBUTTON) Win32.ShowWindow(hwnd, 6 /*SW_MINIMIZE*/);
        else if (code == HTMAXBUTTON) Win32.ShowWindow(hwnd, Win32.IsZoomed(hwnd) ? 9 /*SW_RESTORE*/ : 3 /*SW_MAXIMIZE*/);
        else if (code == HTCLOSE) Win32.PostMessageW(hwnd, Win32.WM_CLOSE, 0, 0);
    }

    /// <summary>The .ico's own picture for <paramref name="px"/> pixels (the smallest at least that big), as the PNG
    /// it's stored as. Decoding the whole file gives its first picture, the 256 px one, and shrunk to 16 that one
    /// is mostly glow with a sliver of crescent; the small sizes are drawn without the glow to stay clear.
    /// Anything that isn't a PNG-holding .ico comes back as it was.</summary>
    internal static byte[] IcoFrame(byte[] ico, int px)
    {
        if (ico.Length < 6 || BitConverter.ToUInt16(ico, 2) != 1) return ico;
        int n = BitConverter.ToUInt16(ico, 4), best = -1, bestW = 0;
        for (int i = 0; i < n && 6 + 16 * i + 16 <= ico.Length; i++)
        {
            int w = ico[6 + 16 * i]; if (w == 0) w = 256;
            bool fits = w >= px, bestFits = bestW >= px;
            if (best < 0 || (fits && (!bestFits || w < bestW)) || (!fits && !bestFits && w > bestW)) { best = i; bestW = w; }
        }
        if (best < 0) return ico;
        int size = BitConverter.ToInt32(ico, 6 + 16 * best + 8), off = BitConverter.ToInt32(ico, 6 + 16 * best + 12);
        if (off < 0 || size < 8 || off + size > ico.Length || ico[off] != 0x89 || ico[off + 1] != (byte)'P') return ico;
        return ico.AsSpan(off, size).ToArray();
    }

    static byte[] appIcon;

    /// <summary>Ombra's icon in <paramref name="b"/>, from the .ico's picture for its size at the window's scale.</summary>
    internal static void DrawIcon(Canvas c, Box b, float scale, float alpha = 1)
    {
        string ico = Path.Combine(AppContext.BaseDirectory, "assets", "ombra.ico");
        appIcon ??= File.Exists(ico) ? File.ReadAllBytes(ico) : Array.Empty<byte>();
        if (appIcon.Length == 0) return;
        int px = Math.Max(16, (int)MathF.Round(b.W * scale));
        var img = Paint.Image(c, "icon:" + px, IcoFrame(appIcon, px));
        if (img != null) c.Image(img, b, alpha, 3);
    }

    /// <summary>The title bar across the top of a window <paramref name="w"/> wide: the icon and title, then its buttons.</summary>
    public void Draw(Canvas c, Ux ux, float w)
    {
        var fg = Col.White.A(active ? 0.92f : 0.45f);
        DrawIcon(c, new Box(12, (H - 16) / 2, 16, 16), scale(), active ? 1 : 0.6f);
        c.Text(Title, new Box(36, 0, Math.Max(0, w - Buttons * ButtonW - 50), H), 12, fg, FontWeight.Normal);
        var buttons = CanMaximize
            ? new (int code, char glyph)[] { (HTMINBUTTON, ''), (HTMAXBUTTON, Win32.IsZoomed(hwnd) ? '' : ''), (HTCLOSE, '') }
            : new (int code, char glyph)[] { (HTMINBUTTON, ''), (HTCLOSE, '') };
        for (int i = 0; i < buttons.Length; i++)
        {
            var (code, glyph) = buttons[i];
            var b = new Box(w - (buttons.Length - i) * ButtonW, 0, ButtonW, H);
            // quick, as Windows' own: a button under the pointer lights at once and fades out briefly
            float hv = ux.Anim("caption:" + code, hover == code ? 1 : 0, SpringSpec.Snappy);
            bool down = pressed == code && hover == code;
            if (code == HTCLOSE)
            {
                if (hv > 0.01f) c.Fill(b, Col.Hex(0xc42b1c).A(hv * (down ? 0.85f : 1)));
                c.Icon(glyph, b.CX, b.CY, 10, Col.Mix(fg, Col.White, hv));
            }
            else
            {
                if (hv > 0.01f) c.Fill(b, Col.White.A((down ? 0.04f : 0.07f) * hv));
                c.Icon(glyph, b.CX, b.CY, 10, fg);
            }
        }
    }

    [LibraryImport("user32.dll")] private static partial int GetSystemMetricsForDpi(int index, uint dpi);
}
