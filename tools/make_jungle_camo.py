"""
PaP Jungle (user, 2026-11-27: swaps Glitter Blue; the island map's Pack-a-Punch camo, in the style of Dr. K's Prototype):
an Origins crystal turned green whose own glow is a web of vines and leaves (data/lab/prestige/glow_jungle.png, white on
black, tiling), drifting slowly upwards in the game. Also its card and tile pictures for the menus
(data/lab/camo/ch_papjungle_card.png, ch_papjungle.png).
SUPERSEDED 2026-11-28: Vines is BO3's own PaP jungle picture now (make_glass_camos.py writes its body, glow, tile and
card); running this would put the old card back.

  python tools/make_jungle_camo.py
"""
import math
import os
import random

import numpy as np
from PIL import Image, ImageDraw, ImageFilter

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(HERE)
N = 512


def wrap_draw(draw_fn):
    """Draws on a 3x3 canvas and folds it back, so the pattern tiles."""
    big = Image.new("L", (N * 3, N * 3), 0)
    d = ImageDraw.Draw(big)
    draw_fn(d)
    out = np.zeros((N, N), dtype=np.float32)
    a = np.asarray(big, dtype=np.float32)
    for i in range(3):
        for j in range(3):
            out = np.maximum(out, a[i * N:(i + 1) * N, j * N:(j + 1) * N])
    return Image.fromarray(out.astype(np.uint8))


def vines(d):
    rnd = random.Random(115)
    for _ in range(14):
        x, y = rnd.uniform(N, 2 * N), rnd.uniform(N, 2 * N)
        ang = rnd.uniform(0, math.tau)
        width = rnd.uniform(2.5, 6)
        for step in range(rnd.randint(60, 130)):
            ang += rnd.uniform(-0.22, 0.22)
            nx, ny = x + math.cos(ang) * 5, y + math.sin(ang) * 5
            d.line([(x, y), (nx, ny)], fill=255, width=int(max(1, width)))
            width *= 0.995
            # A leaf now and then off the vine
            if rnd.random() < 0.06:
                side = rnd.choice((-1, 1))
                la = ang + side * rnd.uniform(0.6, 1.2)
                ln = rnd.uniform(14, 30)
                tip = (nx + math.cos(la) * ln, ny + math.sin(la) * ln)
                perp = la + math.pi / 2
                wdt = ln * 0.32
                mid = (nx + math.cos(la) * ln * 0.5, ny + math.sin(la) * ln * 0.5)
                d.polygon([(nx, ny), (mid[0] + math.cos(perp) * wdt, mid[1] + math.sin(perp) * wdt), tip,
                           (mid[0] - math.cos(perp) * wdt, mid[1] - math.sin(perp) * wdt)], fill=200)
            # Tendrils curling off
            if rnd.random() < 0.03:
                ta, tx, ty = ang + rnd.choice((-1, 1)) * 0.9, nx, ny
                for k in range(18):
                    ta += 0.18
                    ex, ey = tx + math.cos(ta) * 3, ty + math.sin(ta) * 3
                    d.line([(tx, ty), (ex, ey)], fill=180, width=2)
                    tx, ty = ex, ey
            x, y = nx, ny


def main():
    lines = wrap_draw(vines)
    # Glow: the sharp lines plus a soft halo round them
    halo = lines.filter(ImageFilter.GaussianBlur(6))
    a = np.maximum(np.asarray(lines, np.float32), np.asarray(halo, np.float32) * 1.4).clip(0, 255)
    glow = Image.fromarray(a.astype(np.uint8)).convert("RGB")
    os.makedirs(os.path.join(REPO, "data", "lab", "prestige"), exist_ok=True)
    glow.save(os.path.join(REPO, "data", "lab", "prestige", "glow_jungle.png"))
    # The card / tile: deep green crystal with the vines glowing yellow-green
    g = np.asarray(glow, np.float32)[..., 0] / 255
    rng = np.random.default_rng(7)
    noise = np.asarray(Image.fromarray((rng.random((N // 16, N // 16)) * 255).astype(np.uint8)).resize((N, N), Image.BICUBIC), np.float32) / 255
    base = np.stack([0.03 + 0.05 * noise, 0.16 + 0.12 * noise, 0.08 + 0.06 * noise], -1)
    vine = np.array([0.75, 1.0, 0.35])
    img = base * (1 - g[..., None]) + vine * g[..., None]
    pic = Image.fromarray((img.clip(0, 1) * 255).astype(np.uint8))
    pic.save(os.path.join(REPO, "data", "lab", "camo", "ch_papjungle.png"))
    pic.save(os.path.join(REPO, "data", "lab", "camo", "ch_papjungle_card.png"))
    print("wrote glow_jungle.png, ch_papjungle.png, ch_papjungle_card.png")


if __name__ == "__main__":
    main()
