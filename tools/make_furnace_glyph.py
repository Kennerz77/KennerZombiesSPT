"""Draws Blast Furnace's crosshair glyph (data/hud/proc_blastfurnace.png): our own design, a burner's ring of curling
flames round an open middle (the crosshair shows through). Thick shapes and a soft glow, so it holds up at the 31-46 px
it's drawn at in game.

  python tools/make_furnace_glyph.py [out.png]
"""
import math
import os
import sys

from PIL import Image, ImageChops, ImageDraw, ImageFilter

SIZE, OVER = 256, 4  # the picture, and how much bigger it's drawn first
N = SIZE * OVER
MID = N / 2
TONGUES = 7
BASE, TIP = 0.215, 0.445  # where the flames start and the tall ones end, as shares of the picture
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "data", "hud", "proc_blastfurnace.png")


def tongue(turn, reach, wide, curl, start=BASE):
    """One flame's outline: a round foot on the ring, swelling, then curling over to a point."""
    left, right = [], []
    steps = 48
    for i in range(steps + 1):
        t = i / steps
        r = (start + (reach - start) * t) * N
        a = turn + curl * t * t
        half = wide * math.sin(math.pi * min(1.0, 0.30 + 0.70 * t)) ** 0.85
        left.append((MID + r * math.cos(a - half), MID + r * math.sin(a - half)))
        right.append((MID + r * math.cos(a + half), MID + r * math.sin(a + half)))
    return left + right[::-1]


def mask(scale_len, scale_wide, start=BASE):
    m = Image.new("L", (N, N), 0)
    d = ImageDraw.Draw(m)
    for k in range(TONGUES):
        turn = -math.pi / 2 + 2 * math.pi * k / TONGUES
        for at, reach, wide in ((turn, TIP, 0.30), (turn + math.pi / TONGUES, TIP * 0.80, 0.20)):
            end = start + (reach - start) * scale_len
            d.polygon(tongue(at, end, wide * scale_wide, 0.62 * scale_len, start), fill=255)
    return m


def radial(stops):
    """Colours by distance from the middle (shares of the picture)."""
    small = 256
    img = Image.new("RGB", (small, small))
    px = img.load()
    for y in range(small):
        for x in range(small):
            r = math.hypot(x + 0.5 - small / 2, y + 0.5 - small / 2) / small
            for (r0, c0), (r1, c1) in zip(stops, stops[1:]):
                if r <= r1 or (r1, c1) == stops[-1]:
                    t = min(1.0, max(0.0, (r - r0) / (r1 - r0)))
                    px[x, y] = tuple(round(a + (b - a) * t) for a, b in zip(c0, c1))
                    break
    return img.resize((N, N), Image.BICUBIC)


def main():
    out = sys.argv[1] if len(sys.argv) > 1 else OUT
    body, core = mask(1.0, 1.0), mask(0.62, 0.52, BASE + 0.012)
    # A wide, dim glow and a tight, brighter one under the flames
    wide = body.filter(ImageFilter.GaussianBlur(N * 0.032)).point(lambda v: int(v * 0.62))
    tight = body.filter(ImageFilter.GaussianBlur(N * 0.011)).point(lambda v: int(v * 0.85))
    glow = ImageChops.lighter(wide, tight)
    # The glow stays off the middle, where the crosshair is
    hole = Image.new("L", (N, N), 255)
    r = N * 0.135
    ImageDraw.Draw(hole).ellipse((MID - r, MID - r, MID + r, MID + r), fill=0)
    glow = ImageChops.multiply(glow, hole.filter(ImageFilter.GaussianBlur(N * 0.02)))

    img = Image.new("RGB", (N, N), (255, 84, 10))
    img.paste(radial([(BASE, (255, 196, 48)), (0.33, (255, 122, 16)), (TIP, (236, 52, 8))]), (0, 0), body)
    soft_core = core.filter(ImageFilter.GaussianBlur(N * 0.005))
    img.paste(radial([(BASE, (255, 250, 214)), (TIP * 0.85, (255, 214, 84))]), (0, 0), soft_core)
    img = img.convert("RGBA")
    img.putalpha(ImageChops.lighter(glow, body))
    img.resize((SIZE, SIZE), Image.LANCZOS).save(out)
    print("wrote", os.path.abspath(out))


if __name__ == "__main__":
    main()
