using System.Runtime.InteropServices;
using Ombra.Native;

namespace Ombra.App;

/// <summary>
/// Keeps Ombra running while Windows runs a message loop of its own: an open tray menu, a window being moved or
/// resized. Ombra's own loop is stopped inside that call, and its timers with it: a menu left open meant no display
/// dimmed or came back, and a window being resized didn't redraw. A thread timer is a message like any other, so
/// Windows' loop delivers it too.
/// </summary>
public static unsafe class Pulse
{
    static readonly HashSet<object> holders = new();
    static nuint timer;
    static Action pump;
    static bool pumping;

    /// <summary>From now until <see cref="End"/>, <paramref name="run"/> is called about 60 times a second.</summary>
    public static void Begin(object holder, Action run)
    {
        pump = run;
        if (holders.Add(holder) && holders.Count == 1) timer = Win32.SetTimer(0, 0, 15, (nint)(delegate* unmanaged<nint, uint, nuint, uint, void>)&Fire);
    }

    public static void End(object holder)
    {
        if (!holders.Remove(holder) || holders.Count > 0) return;
        Win32.KillTimer(0, timer);
        timer = 0; pump = null;
    }

    [UnmanagedCallersOnly]
    static void Fire(nint h, uint m, nuint id, uint at)
    {
        if (pumping || pump == null) return;
        pumping = true;
        Ui.Guard("pulse", pump);
        pumping = false;
    }
}
