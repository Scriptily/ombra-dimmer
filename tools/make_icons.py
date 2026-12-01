"""Draws Ombra's icons: the app icon and the tray's three states.

The mark is a lit disc (teal to violet, the stops taken in OKLCH so the middle stays vivid) with a
shadow disc passing over it: the shade over the light. The tray icons are the same mark: full for
awake, darker for dimmed, gray for paused.

    python tools/make_icons.py      # writes assets/ombra.ico, assets/tray-*.ico, assets/ombra.png
"""
import math, pathlib
from PIL import Image, ImageDraw, ImageFilter

ROOT = pathlib.Path(__file__).resolve().parent.parent
ASSETS = ROOT / 'assets'


def oklch(L, C, h):
    a = C * math.cos(math.radians(h)); b = C * math.sin(math.radians(h))
    l_ = L + 0.3963377774 * a + 0.2158037573 * b
    m_ = L - 0.1055613458 * a - 0.0638541728 * b
    s_ = L - 0.0894841775 * a - 1.2914855480 * b
    l, m, s = l_ ** 3, m_ ** 3, s_ ** 3
    rgb = (4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
           -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
           -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s)
    def enc(x):
        x = max(0.0, min(1.0, x))
        return 12.92 * x if x <= 0.0031308 else 1.055 * x ** (1 / 2.4) - 0.055
    return tuple(round(enc(v) * 255) for v in rgb)


def mark(size, state='awake'):
    """One icon image at `size` px, drawn 8x larger and scaled down for clean edges."""
    S = size * 8
    img = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    # small sizes get a bigger disc and a thinner shadow so the crescent still reads at 16 px
    pad = S * (0.04 if size <= 24 else 0.06)
    r = (S - 2 * pad) / 2
    cx = cy = S / 2
    # the lit disc: a diagonal OKLCH gradient, teal (bottom left) to violet (top right)
    L = 0.70 if state == 'awake' else 0.46 if state == 'dim' else 0.62
    Cc = 0.15 if state != 'paused' else 0.0
    grad = Image.new('RGBA', (S, S))
    px = grad.load()
    cols = [oklch(L, Cc, 195 + (300 - 195) * i / 255) for i in range(256)]
    for y in range(S):
        for x in range(S):
            t = ((x - (cx - r)) + ((cy + r) - y)) / (4 * r)
            px[x, y] = cols[max(0, min(255, int(t * 255)))] + (255,)
    disc = Image.new('L', (S, S), 0)
    ImageDraw.Draw(disc).ellipse((cx - r, cy - r, cx + r, cy + r), fill=255)
    # the shadow passing over it, from the top right
    shift = 0.40 if size > 24 else 0.48
    sr = r * (0.84 if size > 24 else 0.80)
    sx, sy = cx + r * shift, cy - r * shift * 0.72
    shade = Image.new('L', (S, S), 0)
    ImageDraw.Draw(shade).ellipse((sx - sr, sy - sr, sx + sr, sy + sr), fill=255)
    lit = Image.composite(grad, img, disc)
    # what the shadow covers stays visible as a deep tone, so the whole disc keeps its shape on any background
    deep = Image.new('RGBA', (S, S), oklch(0.22 if state != 'paused' else 0.26, 0.03 if state != 'paused' else 0, 280) + (255,))
    covered = Image.composite(deep, img, Image.composite(disc, Image.new('L', (S, S), 0), shade))
    out = Image.alpha_composite(lit, covered)
    # a hairline rim, light, so it holds its edge on a dark taskbar
    rim = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    w = max(1, int(S * 0.012))
    ImageDraw.Draw(rim).ellipse((cx - r, cy - r, cx + r, cy + r), outline=(255, 255, 255, 60), width=w)
    out = Image.alpha_composite(out, rim)
    if state == 'paused':
        # two bars over the lit part
        d = ImageDraw.Draw(out)
        bw, bh = r * 0.22, r * 0.78
        bx, by = cx - r * 0.42, cy + r * 0.05
        for k in (-1, 1):
            x0 = bx + k * bw * 0.85
            d.rounded_rectangle((x0 - bw / 2, by - bh / 2, x0 + bw / 2, by + bh / 2), radius=bw / 2, fill=(245, 245, 247, 255))
    return out.resize((size, size), Image.LANCZOS)


def save_ico(path, state, sizes):
    imgs = [mark(s, state) for s in sizes]
    imgs[-1].save(path, format='ICO', sizes=[(s, s) for s in sizes], append_images=imgs[:-1])


if __name__ == '__main__':
    ASSETS.mkdir(exist_ok=True)
    save_ico(ASSETS / 'ombra.ico', 'awake', [16, 20, 24, 32, 40, 48, 64, 128, 256])
    for st in ('awake', 'dim', 'paused'):
        save_ico(ASSETS / f'tray-{st}.ico', st, [16, 20, 24, 32, 40, 48])
    mark(512).save(ASSETS / 'ombra.png')
    print('icons written to', ASSETS)
