"""The suite's icon: one design language for every app, so they read as a family and each is known at a glance.

Every app's icon is the same object: a dark squircle tile, a faint wash of the app's colors across its middle,
a soft glow centered behind the mark, and the mark itself as tinted glass (a gradient through the app's colors,
a sheen over its upper half, a fine light edge). What makes each app its own is the mark's shape and its
colors: a different glyph, and a hue range that doesn't overlap a sibling's (see README.md).

An app describes its icon in tools/icon/icon.py (a glyph and a Look) and runs it; this file does the drawing.
Drawn at 1024 px with signed distances and scaled down. Colors are OKLCH, interpolated in OKLCH so gradients
stay vivid in the middle.
"""
import dataclasses, math
from dataclasses import dataclass, field
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

N = 1024
C, HALF = 512, 440          # the tile: centered, 86% of the canvas (Windows' icon grid leaves a margin)
yy, xx = np.mgrid[0:N, 0:N].astype(np.float32) + 0.5
WHITE = np.array([1, 1, 1, 1], np.float32)


# ---- color ----
def _oklab_to_srgb(L, a, b):
    l_ = L + 0.3963377774 * a + 0.2158037573 * b
    m_ = L - 0.1055613458 * a - 0.0638541728 * b
    s_ = L - 0.0894841775 * a - 1.2914855480 * b
    l, m, s = l_ ** 3, m_ ** 3, s_ ** 3
    rgb = np.stack([4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
                    -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
                    -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s], -1)
    rgb = np.clip(rgb, 0, 1)
    return np.where(rgb <= 0.0031308, 12.92 * rgb, 1.055 * np.power(rgb, 1 / 2.4) - 0.055)

def oklch(L, C_, h, a=1.0):
    hr = math.radians(h)
    rgb = _oklab_to_srgb(np.float32(L), np.float32(C_ * math.cos(hr)), np.float32(C_ * math.sin(hr)))
    return np.array([*rgb, a], np.float32)

def lerp_oklch(stops, t):
    """t (array, 0..1) through OKLCH stops [(t, L, C, h)], in OKLCH, the hue taking the short way round."""
    t = np.clip(t, 0, 1)
    out = np.zeros(t.shape + (4,), np.float32)
    for (t0, *c0), (t1, *c1) in zip(stops, stops[1:]):
        m = (t >= t0) & (t <= t1)
        if not m.any():
            continue
        k = (t[m] - t0) / max(t1 - t0, 1e-6)
        dh = ((c1[2] - c0[2] + 180) % 360) - 180
        L = c0[0] + (c1[0] - c0[0]) * k; Cc = c0[1] + (c1[1] - c0[1]) * k; h = np.radians(c0[2] + dh * k)
        out[m, :3] = _oklab_to_srgb(L, Cc * np.cos(h), Cc * np.sin(h)); out[m, 3] = 1
    return out


# ---- shapes: signed distances (negative inside), and coverage ----
def squircle(cx, cy, half, n=5.0):
    u, v = np.abs(xx - cx) / half, np.abs(yy - cy) / half
    return ((u ** n + v ** n) ** (1 / n) - 1) * half

def rrect(cx, cy, hw, hh, r):
    qx, qy = np.abs(xx - cx) - hw + r, np.abs(yy - cy) - hh + r
    return np.hypot(np.maximum(qx, 0), np.maximum(qy, 0)) + np.minimum(np.maximum(qx, qy), 0) - r

def circle(cx, cy, r):
    return np.hypot(xx - cx, yy - cy) - r

def ellipse(cx, cy, rx, ry):
    return (np.hypot((xx - cx) / rx, (yy - cy) / ry) - 1) * min(rx, ry)

def cover(d, soft=1.2):
    """Coverage (0..1) of a signed distance, antialiased over about a pixel."""
    return np.clip(0.5 - d / soft, 0, 1)

def polygon(points):
    """Coverage of a polygon given in canvas pixels (0..1024), drawn 4x and scaled down."""
    S = 4
    im = Image.new("L", (N * S, N * S), 0)
    ImageDraw.Draw(im).polygon([(x * S, y * S) for x, y in points], fill=255)
    return np.asarray(im.resize((N, N), Image.LANCZOS), np.float32) / 255

def text(chars, font=r"C:\Windows\Fonts\SegUIVar.ttf", size=700, weight=700, dy=0):
    """Coverage of a few characters of a font, centered: a quick glyph to start from."""
    f = ImageFont.truetype(font, size)
    try:
        f.set_variation_by_axes([weight, 36])
    except Exception:
        pass
    im = Image.new("L", (N, N), 0)
    d = ImageDraw.Draw(im)
    b = d.textbbox((0, 0), chars, font=f)
    d.text((C - (b[0] + b[2]) / 2, C - (b[1] + b[3]) / 2 + dy), chars, font=f, fill=255)
    return np.asarray(im, np.float32) / 255


# ---- glyphs: each takes a weight (1 = as drawn) and returns coverage ----
def cut_i(weight=1.0):
    """The cut i: a lowercase i cut hard, its stem sliced on a slant at the top, its dot a square."""
    w = 130 * weight
    stem = polygon([(C - w / 2, C - 60), (C + w / 2, C - 110), (C + w / 2, C + 300), (C - w / 2, C + 300)])
    dot = polygon([(C - w / 2, C - 300), (C + w / 2, C - 300), (C + w / 2, C - 175), (C - w / 2, C - 175)])
    return np.maximum(stem, dot)

def crescent(weight=1.0):
    """A moon with a shadow passing over it (an example: Ombra's mark in the suite's language)."""
    r = 300
    shift = 0.42 / max(weight, 1e-3) ** 0.5
    return cover(circle(C, C, r)) * (1 - cover(circle(C + r * shift, C - r * shift * 0.75, r * 0.86)))


# ---- the look ----
@dataclass
class Look:
    """An app's colors. hues: the mark's gradient, start to end (OKLCH hue degrees); the lightness and chroma
    are the suite's, so every app's mark is equally bright. direction: 'diagonal' (top left to bottom right)
    or 'vertical' (top to bottom)."""
    hues: tuple = (182, 258, 302)
    direction: str = "diagonal"
    tile_hue: float = 275          # the tile's faint tint
    glow: float = 1.1              # the centered glow behind the mark
    wash: float = 0.28             # the haze across the tile's middle (0 for none)
    lightness: tuple = (0.82, 0.64, 0.62)
    chroma: tuple = (0.15, 0.21, 0.25)

    def stops(self):
        return [(i / (len(self.hues) - 1), self.lightness[i], self.chroma[i], h) for i, h in enumerate(self.hues)]


class Canvas:
    def __init__(self):
        self.px = np.zeros((N, N, 4), np.float32)

    def paint(self, color, alpha):
        c = np.broadcast_to(color, (N, N, 4)) if np.ndim(color) == 1 else color
        a = alpha * c[..., 3]
        out_a = a + self.px[..., 3] * (1 - a)
        rgb = (c[..., :3] * a[..., None] + self.px[..., :3] * self.px[..., 3:4] * (1 - a[..., None])) / np.maximum(out_a[..., None], 1e-6)
        self.px = np.concatenate([rgb, out_a[..., None]], -1)

    def glow(self, color, mask, blur, strength=1.0, clip=None):
        img = Image.fromarray((np.clip(mask, 0, 1) * 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(blur))
        m = np.asarray(img, np.float32) / 255 * strength
        if clip is not None:
            m = m * clip
        self.paint(color, np.clip(m, 0, 1))

    def image(self):
        return Image.fromarray((np.clip(self.px, 0, 1) * 255).astype(np.uint8), "RGBA")


def draw(glyph, look=Look(), weight=1.0, small=False):
    """The icon at 1024 px. small: for SMALL px and under, where the glow, the wash and the glass details only
    bleed into the mark; the mark and the tile stay exactly as they are."""
    if small:
        look = dataclasses.replace(look, glow=0, wash=0)
    cv = Canvas()
    tile = squircle(C, C, HALF)
    inside = cover(tile)
    t = ((yy - (C - HALF)) / (2 * HALF))[..., None]
    cv.paint(oklch(0.19, 0.02, look.tile_hue) * (1 - t) + oklch(0.09, 0.025, look.tile_hue) * t, inside)
    stops = look.stops()
    across = lerp_oklch(stops, (xx - (C - 330)) / 660)
    if look.wash:
        wash = np.clip(1 - np.hypot((xx - C) / 380, (yy - C) / 250), 0, 1) ** 1.8
        cv.paint(across, wash * inside * look.wash)
    if look.glow:
        cv.glow(across, cover(ellipse(C, C + 10, 170, 120)), 110, look.glow, clip=inside)
    mark = glyph(weight)
    grad = lerp_oklch(stops, (yy - (C - 300)) / 600) if look.direction == "vertical" else \
        lerp_oklch(stops, ((xx - (C - 200)) * 0.5 + (yy - (C - 310))) / 760)
    if look.glow:
        cv.glow(grad, mark, 60, 0.5, clip=inside)
    cv.paint(grad, mark)
    if not small:
        # glass: light over the upper half, and a fine edge where the mark's surface turns
        cv.paint(WHITE, mark * np.clip(1 - (yy - (C - 310)) / 330, 0, 1) * 0.32)
        edge = np.clip(mark - np.asarray(Image.fromarray((mark * 255).astype(np.uint8)).filter(ImageFilter.MinFilter(11)), np.float32) / 255, 0, 1)
        cv.paint(WHITE, edge * 0.35)
    # a hairline just inside the tile's edge, so it holds its shape on a dark taskbar
    cv.paint(WHITE, inside * (1 - cover(tile + 6, 1.5)) * 0.09)
    return cv.image()


ICO_SIZES = [16, 20, 24, 28, 32, 36, 40, 48, 64, 128, 256]   # 28 and 36: the tray at 175% and 225%, never stretched
SMALL = 32      # the tray, title bars and a taskbar at 100%: no glow at these sizes, so the mark stays clear

def sized(glyph, look, size):
    """One size of the icon: SMALL px and under drop the glow, larger sizes are the icon as drawn."""
    return draw(glyph, look, 1.0, size <= SMALL).resize((size, size), Image.LANCZOS)

def write(glyph, look, png, ico, png_size=512):
    """The PNG the tiles and logos are made from, and the .ico with each size drawn for itself."""
    big = draw(glyph, look)
    big.resize((png_size, png_size), Image.LANCZOS).save(png, optimize=True)
    small = draw(glyph, look, small=True)
    imgs = {s: (big if s > SMALL else small).resize((s, s), Image.LANCZOS) for s in ICO_SIZES}
    imgs[256].save(ico, format="ICO", sizes=[(s, s) for s in ICO_SIZES], append_images=[imgs[s] for s in ICO_SIZES[:-1]])

def sheet(entries, out):
    """A preview: each (name, glyph, look) large, then 48/32/24/16 px on a dark and a light taskbar."""
    font = ImageFont.truetype(r"C:\Windows\Fonts\SegUIVar.ttf", 26)
    cols, cw, ch = min(4, len(entries)), 470, 560
    rows = math.ceil(len(entries) / cols)
    im = Image.new("RGBA", (cols * cw, rows * ch), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    for i, (name, glyph, look) in enumerate(entries):
        x0, y0 = (i % cols) * cw, (i // cols) * ch
        d.rectangle([x0, y0, x0 + cw - 1, y0 + ch // 2 + 120], fill=(32, 32, 36, 255))
        d.rectangle([x0, y0 + ch // 2 + 120, x0 + cw - 1, y0 + ch - 1], fill=(243, 243, 243, 255))
        big = draw(glyph, look)
        im.alpha_composite(big.resize((256, 256), Image.LANCZOS), (x0 + (cw - 256) // 2, y0 + 50))
        d.text((x0 + 18, y0 + 12), name, font=font, fill=(235, 235, 240, 255))
        little = draw(glyph, look, small=True)
        small = {s: (big if s > SMALL else little).resize((s, s), Image.LANCZOS) for s in (48, 32, 24, 16)}
        for yb in (y0 + 330, y0 + ch // 2 + 150):
            x = x0 + 40
            for s in (48, 32, 24, 16):
                im.alpha_composite(small[s], (x, yb + (48 - s) // 2)); x += s + 34
            im.alpha_composite(small[16].resize((64, 64), Image.NEAREST), (x0 + cw - 100, yb - 8))
    im.save(out)


if __name__ == "__main__":
    # python suite.py <out.png>: the suite at a glance, the cut i beside a few made-up siblings
    import sys
    out = Path(sys.argv[1] if len(sys.argv) > 1 else "suite.png")
    sheet([
        ("cut i, teal to violet", cut_i, Look()),
        ("crescent, amber to rose", crescent, Look(hues=(75, 40, 10), tile_hue=30)),
        ("letter O, green to blue", lambda w: text("O", weight=int(600 + 200 * (w - 1))), Look(hues=(150, 190, 235), tile_hue=210)),
        ("bolt, gold to orange", lambda w: polygon([(C + 60, C - 320), (C - 170, C + 40), (C - 10, C + 40), (C - 70, C + 320), (C + 170, C - 60), (C + 10, C - 60)]), Look(hues=(100, 75, 45), tile_hue=60)),
    ], out)
    print("wrote", out)
