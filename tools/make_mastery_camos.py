"""
Weapon mastery camos (user, 2026-11-26: "every x tiers you unlock a camo for the gun - zombies camos - like red hex"):
our own hex patterns, seamless, for the PaP painter (PaPApi.PaintPreview) and the unlock window.

Out: data/lab/camo/<id>.png (tiles) and data/lab/camo/<id>_card.png (the unlock window's picture: the tile with a
soft vignette). Ids match ZombiesMastery.Rewards.
Run: C:\\Git\\.venv\\Scripts\\python.exe -I tools\\make_mastery_camos.py
"""
import math
import os

import numpy as np
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, '..', 'data', 'lab', 'camo')
ORIGINS = r'E:\Git\3_Working\PaPHideoutModule\UnityAssets\PaP\Camo\origins_crystal_c.png'

W, H = 512, 512
COLS, ROWS = 6, 4  # hexes across and (double rows) down: the tile repeats exactly


def hex_field():
    """Distance to the nearest hex edge (0 on the edge, ~1 in the middle) and a per-cell random, seamless."""
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float64)
    # Pointy-top hexes on a lattice whose period is exactly the tile
    px = xx / W * COLS * math.sqrt(3)
    py = yy / H * ROWS * 3.0
    best = np.full(xx.shape, 1e9)
    second = np.full(xx.shape, 1e9)
    cell = np.zeros(xx.shape)
    for j in range(-1, 2 * ROWS + 2):
        cy = j * 1.5
        off = (j % 2) * math.sqrt(3) / 2
        for i in range(-1, COLS + 2):
            cx = i * math.sqrt(3) + off
            # Hex distance (pointy-top): max of the three axis projections
            dx, dy = px - cx, py - cy
            d = np.maximum(np.abs(dx), np.maximum(np.abs(0.5 * dx + 0.8660254 * dy), np.abs(0.5 * dx - 0.8660254 * dy))) / 0.8660254
            closer = d < best
            second = np.where(closer, best, np.minimum(second, d))
            # A seamless id: the cell's lattice spot wrapped into the tile
            cid = ((i % COLS) * 7919 + (j % (2 * ROWS)) * 104729) % 1000 / 1000.0
            cell = np.where(closer, cid, cell)
            best = np.where(closer, d, best)
    edge = np.clip((second - best) * 2.2, 0, 1)
    return edge, cell, second - best, best


def noise(seed, scale):
    rng = np.random.default_rng(seed)
    small = rng.random((H // scale, W // scale))
    img = Image.fromarray((small * 255).astype(np.uint8)).resize((W, H), Image.BICUBIC)
    return np.asarray(img).astype(np.float64) / 255


def save(name, rgb, spec=None):
    os.makedirs(OUT, exist_ok=True)
    if spec is not None:
        Image.fromarray(np.clip(spec * 255, 0, 255).astype(np.uint8), 'L').convert('RGB').save(os.path.join(OUT, name + '_s.png'))
    rgb = np.clip(rgb, 0, 255).astype(np.uint8)
    Image.fromarray(rgb, 'RGB').save(os.path.join(OUT, name + '.png'))
    # The card: the tile with a soft dark vignette round it
    yy, xx = np.mgrid[0:H, 0:W]
    d = np.sqrt(((xx - W / 2) / (W / 2)) ** 2 + ((yy - H / 2) / (H / 2)) ** 2)
    v = np.clip(1.15 - d * 0.55, 0.35, 1)[..., None]
    Image.fromarray(np.clip(rgb * v, 0, 255).astype(np.uint8), 'RGB').save(os.path.join(OUT, name + '_card.png'))
    print('wrote', name)


def bevel(raw):
    """Each hex a raised plate: 0 in the groove, rising over a bevel to 1 on its face; and the light on it (top left)."""
    h = np.clip((raw - 0.03) / 0.26, 0, 1)
    h = h * h * (3 - 2 * h)
    dx = np.roll(h, -1, axis=1) - np.roll(h, 1, axis=1)
    dy = np.roll(h, -1, axis=0) - np.roll(h, 1, axis=0)
    light = -(dx + dy) * 9.0
    return h, np.clip(light, -1, 1)


def shiny_hex(name, base, lit_rgb, glow, raw, mid, grain, cell):
    """Glossy coloured plates with depth (user, 2026-11-26: "a shiny red in a hexagon pattern with depth around each
    hexagon"): dark grooves, lit and shadowed bevels, a soft sheen across each face, a little variation cell to cell."""
    h, light = bevel(raw)
    sheen = np.clip(1 - mid / 0.9, 0, 1) ** 2
    face = np.array(base) * (0.78 + 0.22 * cell[..., None]) * (0.92 + 0.12 * grain[..., None])
    rgb = face * (0.18 + 0.82 * h[..., None])
    rgb += np.array(lit_rgb) * np.clip(light, 0, 1)[..., None] * 0.75
    rgb -= 70 * np.clip(-light, 0, 1)[..., None]
    rgb += np.array(lit_rgb) * (sheen * h * 0.22)[..., None]
    rgb += np.array(glow) * ((1 - h) * 0.15)[..., None]
    spec = 0.12 + 0.7 * h + 0.18 * sheen * h
    save(name, rgb, spec)


def main():
    edge, cell, raw, mid = hex_field()
    grain = noise(3, 8) * 0.5 + noise(5, 32) * 0.5

    # Red Hex: glossy blood-red plates
    shiny_hex('red_hex', [190, 16, 20], [255, 150, 140], [120, 0, 0], raw, mid, grain, cell)
    # Toxic Hex: the same in acid green
    shiny_hex('toxic_hex', [40, 170, 30], [190, 255, 160], [0, 80, 0], raw, mid, grain, cell)

    # Gilded Hex: brushed gold cells, now with depth round every hex (as the Wunderwaffe's etching reads)
    h, light = bevel(raw)
    brushed = noise(11, 4)
    gold = np.array([212, 160, 62]) * (0.9 + 0.14 * brushed[..., None]) * (0.85 + 0.3 * cell[..., None])
    rgb = gold * (0.35 + 0.65 * h[..., None]) + np.array([255, 230, 160]) * np.clip(light, 0, 1)[..., None] * 0.6 \
        - 60 * np.clip(-light, 0, 1)[..., None]
    save('gilded_hex', rgb, 0.25 + 0.65 * h)

    # Dr. K's Prototype: Pack-a-Punch's Origins look with its blue crystal turned purple (user, 2026-11-26: "dr ks should
    # be the origins pap but the blue should be purple"). On the guns the PaP mod paints it (PaintPreview crystalHue 280,
    # 70); this is its picture: the Origins crystal texture, every colour turned to that purple
    src = Image.open(ORIGINS).convert('RGB').resize((W, H), Image.LANCZOS)
    hsv = np.asarray(src.convert('HSV')).astype(np.int32)
    hsv[..., 0] = int(round(280 / 360 * 255))
    rgb = np.asarray(Image.fromarray(hsv.astype(np.uint8), 'HSV').convert('RGB')).astype(np.float64)
    save('drk_prototype', rgb)


if __name__ == '__main__':
    main()
