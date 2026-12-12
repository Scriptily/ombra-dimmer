"""Ombra's icon in the suite's design language (suite.py): its mark and its colors.

    python tools/icon/icon.py

writes assets/ombra.png and assets/ombra.ico, the tray's three states (assets/tray-awake.ico, tray-dim.ico,
tray-paused.ico), and a preview sheet in .work/icon/.

The mark is a crescent, a lit disc with a shadow passing over it, in amber to rose: warm light going down for
the evening. The tray shows the state with the same icon: as is when awake, darker when a display is dimmed,
grey with two pause bars when paused. Tray sizes are 32 px and under, where the kit leaves out the glow and
the wash, so the tray icons are the clean small icon on their own.
"""
import dataclasses, sys
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(HERE))
from suite import C, ICO_SIZES, SMALL, Look, crescent, draw, sheet, write

GLYPH = crescent
LOOK = Look(hues=(75, 40, 10), tile_hue=30)     # amber, orange, rose

# the tray at 100% to 250% (16 to 40 px) and a little past, each size drawn for itself, never stretched
TRAY_SIZES = [s for s in ICO_SIZES if s <= 48]

# dimmed: the same colors, darker; paused: no color at all
DIM = dataclasses.replace(LOOK, lightness=tuple(round(l * 0.68, 3) for l in LOOK.lightness),
                          chroma=tuple(round(c * 0.5, 3) for c in LOOK.chroma))
PAUSED = dataclasses.replace(LOOK, chroma=(0, 0, 0), lightness=(0.70, 0.60, 0.56))


def pause_bars(im):
    """Two light bars in the crescent's hollow (upper right), where they don't cut through the mark."""
    im = im.copy()
    S = im.width / 1024
    d = ImageDraw.Draw(im)
    bw, bh, gap = 100 * S, 320 * S, 64 * S
    cx, cy = (C + 150) * S, (C - 40) * S
    for k in (-1, 1):
        x = cx + k * (gap + bw) / 2
        d.rounded_rectangle((x - bw / 2, cy - bh / 2, x + bw / 2, cy + bh / 2), radius=bw / 2, fill=(242, 242, 245, 255))
    return im


def tray(look, path, bars=False):
    big, small = draw(GLYPH, look), draw(GLYPH, look, small=True)
    if bars:
        big, small = pause_bars(big), pause_bars(small)
    imgs = {s: (big if s > SMALL else small).resize((s, s), Image.LANCZOS) for s in TRAY_SIZES}
    imgs[TRAY_SIZES[-1]].save(path, format="ICO", sizes=[(s, s) for s in TRAY_SIZES],
                              append_images=[imgs[s] for s in TRAY_SIZES[:-1]])
    return small


if __name__ == "__main__":
    assets = ROOT / "assets"
    write(GLYPH, LOOK, assets / "ombra.png", assets / "ombra.ico")
    tray(LOOK, assets / "tray-awake.ico")
    tray(DIM, assets / "tray-dim.ico")
    tray(PAUSED, assets / "tray-paused.ico", bars=True)
    print("icons written to", assets)
    work = ROOT / ".work" / "icon"
    work.mkdir(parents=True, exist_ok=True)
    sheet([("Ombra", GLYPH, LOOK), ("dimmed (tray)", GLYPH, DIM)], work / "sheet.png")
    # the tray's three states at 16, 20, 24, 32 px, on a dark and a light taskbar, and 16 px blown up
    states = [Image.open(assets / f"tray-{s}.ico") for s in ("awake", "dim", "paused")]
    strip = Image.new("RGBA", (620, 220), (0, 0, 0, 0))
    sd = ImageDraw.Draw(strip)
    sd.rectangle((0, 0, 619, 109), fill=(32, 32, 36, 255)); sd.rectangle((0, 110, 619, 219), fill=(243, 243, 243, 255))
    for row, y0 in ((0, 10), (1, 120)):
        x = 14
        for ico in states:
            for s in (16, 20, 24, 32):
                ico.size = (s, s)
                im = ico.convert("RGBA")
                strip.alpha_composite(im, (x, y0 + 26 + (32 - s) // 2)); x += s + 10
            ico.size = (16, 16)
            strip.alpha_composite(ico.convert("RGBA").resize((64, 64), Image.NEAREST), (x, y0 + 10)); x += 84
    strip.save(work / "tray.png")
    print("preview in", work)
