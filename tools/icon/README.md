# App icon

Every app in the suite has the same kind of icon, so they read as one family
while each is still known at a glance in a crowded taskbar.

**What every icon shares** (drawn by `suite.py`, never changed per app):

- a dark squircle tile, faintly tinted, lighter at the top
- a soft wash of the app's colors across the tile's middle
- a glow centered behind the mark
- the mark as tinted glass: a gradient through the app's colors, light over
  its upper half, a fine bright edge
- a hairline just inside the tile's edge, so it holds its shape on a dark
  taskbar
- at 32 px and under (the tray, title bars, a taskbar at 100%), the same mark
  and tile without the glow, the wash or the glass details: at that size they
  bleed into the mark and hide it

**What makes each app its own** (set in `icon.py`):

- `GLYPH`: the mark. One bold, simple shape that is recognizable at 16 px:
  a letter, an object, a symbol. Use the helpers in `suite.py` (`polygon`,
  `circle`, `ellipse`, `rrect`, `text`) or write a function that takes a
  weight and returns coverage. Avoid shapes that read as something else at a
  glance (a cross, a body part, a microphone, the "info" sign).
- `LOOK.hues`: the mark's gradient, start to end, in OKLCH hue degrees. The
  suite sets the lightness and chroma, so every app is equally bright. Pick a
  range that doesn't overlap a sibling's below.
- `LOOK.tile_hue`: the tile's faint tint, usually near the middle of the
  app's hues.
- Optional: `direction` ("diagonal" or "vertical"), `glow`, `wash`.

## Make or change an icon

```
python tools/icon/icon.py
```

This writes `assets/ombra.png` (512 px, the README's logo) and
`assets/ombra.ico` (16 to 256 px, 32 and under without the glow), and the
tray's three states: `tray-awake.ico`, `tray-dim.ico` (the same colors,
darker) and `tray-paused.ico` (grey, with two pause bars). It also leaves
preview sheets in `.work/icon/`: `sheet.png` shows the icon at 48, 32, 24 and
16 px on dark and light taskbars, and `tray.png` the three tray states. Judge
them at 16 px before anything else.

`python tools/icon/suite.py out.png` draws the suite at a glance, with a few
made-up siblings, to try a mark or colors against the family.

## Taken so far

| App | Mark | Hues | Tile hue |
|---|---|---|---|
| Isola | the cut i (`cut_i`): a lowercase i with a slanted top and a square dot | 182, 258, 302 (teal, blue, violet) | 275 |
| Ombra | a crescent (`crescent`): a lit disc with a shadow passing over it | 75, 40, 10 (amber, orange, rose) | 30 |

A new app adds its row here (in Isola, then `python ../app-template/sync.py`)
so the next one knows what's taken.
