# Tests

```powershell
dotnet run -c Release                # every scenario, about a second
dotnet run -c Release -- Video       # only those whose name contains "Video"
bash run.sh                          # the same suite built once, in four parts side by side
```

The suite compiles Ombra's real source (everything except `Program.cs`) and
drives the real dimmer through scenarios. Only what Windows provides is
simulated, in `Fakes.cs`:

| Stand-in | For |
|---|---|
| `FakeClock` | time; scenarios move it forward and the UI timers fire as they would |
| `FakeSystem` | the displays on the desk, the pointer, input, the focused window, full-screen windows, video playing, the battery |
| `FakeBrightness` | a display's brightness control: every level written, reads that fail, a panel that reports a new level late |
| `FakeOverlay` | the dark overlay window |
| `InlineQueue` | the per-display hardware thread, run in place |

A regression test must fail with the bug put back before it's trusted.

## On the real thing

These run against this PC's displays:

```powershell
Ombra.exe --diagnose     # lists the displays and how each can be dimmed; changes nothing
Ombra.exe --selftest     # nudges each display's brightness 1% and back, and shows an overlay for half a second
```

`tools\shot.py` opens Ombra's window on a made-up desk (`--demo`) or on this
PC's displays without changing them (`--dry`), presses controls by posting
messages to Ombra's own window, and saves screenshots.
