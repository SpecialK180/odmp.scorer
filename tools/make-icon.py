#!/usr/bin/env python3
"""Regenerates src/OdmpScore.Wpf/Assets/app.ico from the geometry of Assets/odmp-logo.svg.

The icon is the logo mark (open target, three darts flying in through the gap) on a dark tile.
From 64 px up the ODMP wordmark sits below the mark; smaller sizes show the mark alone, because
the letters would turn to mush there.

Needs only Pillow:  python tools/make-icon.py [--preview out.png]
"""
import math
import struct
import sys
from io import BytesIO
from pathlib import Path

from PIL import Image, ImageDraw

OUT = Path(__file__).resolve().parent.parent / "src/OdmpScore.Wpf/Assets/app.ico"
SIZES = [16, 24, 32, 48, 64, 128, 256]
FULL_FROM = 64          # smallest size that carries the wordmark
SS = 4                  # supersampling factor

INK = (232, 238, 243, 255)
HIT = (229, 56, 59, 255)
TILE_TOP = (28, 56, 84)
TILE_BOTTOM = (13, 31, 48)


# --- geometry in logo units (odmp-logo.svg, viewBox 0 0 260 64) ---------------------------------

def arc_ring(cx, cy, r, w, a0, a1, steps=120):
    """Open ring (stroke width w) from angle a0 clockwise to a1 (degrees, screen coords)."""
    if a1 <= a0:
        a1 += 360
    ro, ri = r + w / 2, r - w / 2
    ang = [math.radians(a0 + (a1 - a0) * i / steps) for i in range(steps + 1)]
    outer = [(cx + ro * math.cos(a), cy + ro * math.sin(a)) for a in ang]
    inner = [(cx + ri * math.cos(a), cy + ri * math.sin(a)) for a in reversed(ang)]
    return outer + inner


def disc(cx, cy, r, steps=96):
    return [(cx + r * math.cos(2 * math.pi * i / steps), cy + r * math.sin(2 * math.pi * i / steps))
            for i in range(steps)]


def half_disc_right(cx, cy, r, steps=48):
    return [(cx + r * math.sin(math.pi * i / steps), cy - r * math.cos(math.pi * i / steps))
            for i in range(steps + 1)]


# Each glyph is (filled outline, hole or None).
def glyph_o():
    return disc(98, 32, 20), disc(98, 32, 13)


def glyph_d():
    outer = [(128, 12), (146, 12)] + half_disc_right(146, 32, 20) + [(146, 52), (128, 52)]
    inner = [(135, 19), (146, 19)] + half_disc_right(146, 32, 13) + [(146, 45), (135, 45)]
    return outer, inner


def glyph_m():
    return [(176, 52), (176, 12), (183, 12), (196, 32), (209, 12), (216, 12), (216, 52),
            (209, 52), (209, 26), (196, 46), (183, 26), (183, 52)], None


def glyph_p():
    outer = [(226, 52), (226, 12), (242, 12)] + half_disc_right(242, 24, 12) + [(233, 36), (233, 52)]
    inner = [(233, 19), (242, 19)] + half_disc_right(242, 24, 5) + [(233, 29)]
    return outer, inner


WORDMARK = [glyph_o(), glyph_d(), glyph_m(), glyph_p()]
WORD_X0, WORD_X1 = 78, 242 + 12      # horizontal extent of the wordmark
MARK_CENTER = (32, 32)


# --- rendering ----------------------------------------------------------------------------------

def tile(n):
    """Rounded square with a soft vertical gradient."""
    g = Image.new("RGBA", (n, n))
    px = g.load()
    for y in range(n):
        t = y / (n - 1)
        c = tuple(round(TILE_TOP[i] + (TILE_BOTTOM[i] - TILE_TOP[i]) * t) for i in range(3)) + (255,)
        for x in range(n):
            px[x, y] = c
    m = Image.new("L", (n, n), 0)
    margin = n * 0.03
    ImageDraw.Draw(m).rounded_rectangle([margin, margin, n - 1 - margin, n - 1 - margin],
                                        radius=n * 0.22, fill=255)
    g.putalpha(m)
    return g


def render(size):
    n = size * SS
    img = tile(n)
    d = ImageDraw.Draw(img)

    def place(pts, s, ox, oy):
        return [(ox + x * s, oy + y * s) for x, y in pts]

    full = size >= FULL_FROM
    u = n / 256                                  # 256-unit design canvas
    if full:
        ms, mcx, mcy = 2.3 * u, 128 * u, 96 * u
    else:
        ms, mcx, mcy = 3.35 * u, 128 * u, 128 * u
    ox, oy = mcx - MARK_CENTER[0] * ms, mcy - MARK_CENTER[1] * ms

    # open target: outer ring, inner ring, three darts flying in through the gap
    d.polygon(place(arc_ring(32, 32, 26, 6 if full else 7, -25, -65), ms, ox, oy), fill=INK)
    d.polygon(place(arc_ring(32, 32, 16, 5 if full else 6, -25, -65), ms, ox, oy), fill=INK)
    for cx, cy, r in [(32, 32, 5), (38.54, 25.46, 1.8), (46.67, 17.33, 2.2), (55.33, 8.67, 2.6)]:
        d.polygon(place(disc(cx, cy, r if full or r == 5 else r * 1.25), ms, ox, oy), fill=HIT)

    if full:
        ws = 1.05 * u
        wx = 128 * u - (WORD_X0 + WORD_X1) / 2 * ws
        wy = 186 * u - 12 * ws
        for outer, hole in WORDMARK:
            d.polygon(place(outer, ws, wx, wy), fill=INK)
            if hole:
                # punch the counter out so the tile shows through
                cut = Image.new("L", (n, n), 0)
                ImageDraw.Draw(cut).polygon(place(hole, ws, wx, wy), fill=255)
                bg = tile(n)
                img.paste(bg, mask=cut)
                d = ImageDraw.Draw(img)

    return img.resize((size, size), Image.LANCZOS)


def write_ico(images, path):
    blobs = []
    for im in images:
        b = BytesIO()
        im.save(b, "PNG", optimize=True)
        blobs.append((im.width, b.getvalue()))
    head = struct.pack("<HHH", 0, 1, len(blobs))
    offset = 6 + 16 * len(blobs)
    entries, data = b"", b""
    for w, blob in blobs:
        entries += struct.pack("<BBBBHHII", w % 256, w % 256, 0, 0, 1, 32, len(blob), offset + len(data))
        data += blob
    path.write_bytes(head + entries + data)


def main():
    images = [render(s) for s in SIZES]
    write_ico(images, OUT)
    print(f"wrote {OUT} ({OUT.stat().st_size} bytes, sizes {SIZES})")
    if "--preview" in sys.argv:
        target = Path(sys.argv[sys.argv.index("--preview") + 1])
        sheet = Image.new("RGBA", (256 + 128 + 64 + 48 + 32 + 24 + 16 + 8 * 8, 272), (255, 255, 255, 255))
        x = 8
        for im in reversed(images):
            sheet.paste(im, (x, 8), im)
            x += im.width + 8
        sheet.save(target)


if __name__ == "__main__":
    main()
