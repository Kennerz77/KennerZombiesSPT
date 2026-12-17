"""
The fabric challenge camos (user, 2026-11-28: "halloween bride is cool, spandex if it can be sparkly, geist_cloth"), from
the BO3 camo pack's Fabric folder, each with cloth relief and a cloth surface (not painted metal):

  ch_bride    Fabric/Holloween_Bride.png  lace: the threads raised over the dark ground, a satin sheen on them
  ch_geist    Fabric/Geist_Cloth.png      damask: the purple embroidery raised, silk-thread sheen, matte ground
  ch_spandex  Fabric/Spandex.png          shiny stretch knit with glitter: light silver specks, under a thin glass coat
                                          (ZombiesMastery GlassSpec) whose "lightning" is the specks twinkling, each at
                                          its own moment (ch_spandex_glitter.png). Static glints alone (tilted metal
                                          specks) barely showed: the projector only adds light in glass mode

-> data/lab/camo/<id>.png (tile), _card.png (swatch), _s.png (spec), _n.png (relief), _g.png (r smoothness,
   g metalness), and logs/fabric_camos.png (lit tiles, as make_camo_surface.py's sheet).
Run: C:\\Git\\.venv\\Scripts\\python.exe -I tools\\make_fabric_camos.py
"""
import importlib.util
import os

import numpy as np
from PIL import Image, ImageDraw

HERE = os.path.dirname(os.path.abspath(__file__))


def module(name, file):
    spec = importlib.util.spec_from_file_location(name, os.path.join(HERE, file))
    m = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(m)
    return m


pack = module('pack', 'make_pack_camos.py')
surf = module('surf', 'make_camo_surface.py')
blur, band, norm01, smoothstep, lum = surf.blur, surf.band, surf.norm01, surf.smoothstep, surf.lum
SEED = 1313


def save(cid, rgb, nrm, smooth, metal, spec_gamma=0.8):
    """rgb 0..1, nrm unit vectors (H x W x 3), smooth / metal 0..1."""
    out = os.path.join(pack.CAMO, cid)
    pack.save_rgb(out + '.png', rgb * 255)
    card = np.asarray(Image.fromarray((np.clip(rgb, 0, 1) * 255).astype(np.uint8)).resize((512, 512), Image.LANCZOS)).astype(np.float64)
    pack.save_rgb(out + '_card.png', pack.card(card))
    pack.save_grey(out + '_s.png', pack.spec_from(rgb * 255, spec_gamma))
    Image.fromarray(((nrm * 0.5 + 0.5) * 255).round().clip(0, 255).astype(np.uint8)).save(out + '_n.png')
    g = np.stack([np.clip(smooth, 0, 1), np.clip(metal, 0, 1), np.zeros_like(smooth), np.ones_like(smooth)], -1)
    Image.fromarray((g * 255).round().astype(np.uint8), 'RGBA').save(out + '_g.png')
    print('wrote', cid)


def weave(L, size=0.8):
    """The cloth's own fine grain (0..1)."""
    return norm01(band(L, size, 4))


def bride():
    rgb = (pack.load(r'Fabric\Holloween_Bride.png') / 255.0).astype(np.float32)
    L = lum(rgb)
    # The lace: light threads over the dark ground (the red stains stay flat, soaked in)
    thread = smoothstep(norm01(band(L, 0.7, 10), 2, 99.5), 0.45, 0.85)
    h = blur(thread, 1.0) * 0.8 + weave(L) * 0.15
    nrm = surf.normal_map(norm01(h), 2.0)
    smooth = 0.14 + 0.36 * thread
    return 'ch_bride', rgb, nrm, smooth, np.zeros_like(L)


def geist():
    rgb = (pack.load(r'Fabric\Geist_Cloth.png') / 255.0).astype(np.float32)
    L = lum(rgb)
    r, g, b = rgb[..., 0], rgb[..., 1], rgb[..., 2]
    # The embroidery: the purple (red and blue over green), raised and rounded; the grey ground matte
    purple = smoothstep((r + b) * 0.5 - g, 0.04, 0.16)
    stitch = blur(purple, 1.4)
    h = np.sqrt(np.clip(norm01(stitch), 0, 1)) * 0.8 + weave(L) * 0.15
    nrm = surf.normal_map(norm01(h), 2.6)
    smooth = 0.18 + 0.37 * purple
    return 'ch_geist', rgb, nrm, smooth, np.zeros_like(L)


def spandex():
    rng = np.random.default_rng(SEED)
    rgb = (pack.load(r'Fabric\Spandex.png') / 255.0).astype(np.float32)
    L = lum(rgb)
    size = L.shape[0]
    # The knit, a low stretch sheen
    knit = weave(L, 0.6)
    h = knit
    # A faint knit only (user, 2026-11-28: in a match it read as "a bumpy glossed texture")
    base = surf.normal_map(norm01(h), 0.35)
    # Glitter: round specks (2.5-5 px: at 1-2.5 a speck was under half a millimetre on a gun, never seen), each its own tilt (20-45 degrees, any way) so each glints at its own angle
    # More of them (user, 2026-12-08: "add more sparkle bits to spandex"): 2.5 times the 2026-11-28 count
    count = int(size * size * 0.00225)
    ys = rng.integers(0, size, count)
    xs = rng.integers(0, size, count)
    rad = rng.uniform(3.0, 6.0, count)
    tilt = np.radians(rng.uniform(20, 45, count))
    turn = rng.uniform(0, 2 * np.pi, count)
    tint = rng.choice(np.array([[1, 1, 1], [1, 0.85, 0.95], [0.85, 0.92, 1], [1, 0.95, 0.8]], np.float32), count)
    when = rng.uniform(0, 1, count)
    speck = np.zeros((size, size), np.float32)
    snrm = np.zeros((size, size, 3), np.float32)
    scol = np.zeros((size, size, 3), np.float32)
    # The twinkle (the glass camo's lightning map, linear): r how bright, g 0 (lit whole at once), b the speck's own
    # moment, carried a few pixels past its edge (filtered, an edge blended with 0 fired at another moment: Storm's
    # outlines, 2026-11-28)
    timing = np.zeros((size, size), np.float32)
    reach = np.full((size, size), np.inf, np.float32)
    for y, x, r, t, a, c, b in zip(ys, xs, rad, tilt, turn, tint, when):
        R = int(np.ceil(r)) + 4
        for dy in range(-R, R + 1):
            for dx in range(-R, R + 1):
                d = np.hypot(dx, dy)
                py, px = (y + dy) % size, (x + dx) % size
                if d - r < reach[py, px]:
                    reach[py, px] = d - r
                    timing[py, px] = b
                if d > r:
                    continue
                w = 1.0 if d <= r - 1 else r - d + 0.0
                if w > speck[py, px]:
                    speck[py, px] = w
                    snrm[py, px] = (np.sin(t) * np.cos(a), np.sin(t) * np.sin(a), np.cos(t))
                    scol[py, px] = c
    glitter = np.stack([speck, np.zeros_like(speck), timing], -1)
    Image.fromarray((np.clip(glitter, 0, 1) * 255 + 0.5).astype(np.uint8), 'RGB').save(os.path.join(pack.CAMO, 'ch_spandex_glitter.png'))
    print('wrote ch_spandex_glitter')
    s = speck[..., None]
    nrm = base * (1 - s) + snrm * s
    nrm /= np.linalg.norm(nrm, axis=-1, keepdims=True)
    # The specks a light silver (the metal takes the colour into the reflection; half as bright, mirror metal with
    # nothing bright to reflect drew them as dark dots)
    rgb = rgb * (1 - s) + np.clip(scol * 0.9, 0, 1) * s
    smooth = 0.4 + 0.15 * knit
    # Not quite mirror: a wider highlight, so at any angle some specks catch the light (at 0.97 only the odd one did)
    smooth = smooth * (1 - speck) + 0.82 * speck
    metal = speck * 0.7
    return 'ch_spandex', rgb, nrm, smooth, metal


def main():
    tiles = []
    for make in (bride, geist, spandex):
        cid, rgb, nrm, smooth, metal = make()
        save(cid, rgb, nrm, smooth, metal)
        tiles.append((cid, rgb, surf.shade(rgb, nrm, smooth, metal)))
    S, q = 360, 512
    sheet = Image.new('RGB', (S * 2, (S + 16) * len(tiles)), (20, 20, 20))
    dr = ImageDraw.Draw(sheet)
    for i, (cid, rgb, lit) in enumerate(tiles):
        y = i * (S + 16)
        sheet.paste(Image.fromarray((np.clip(rgb[:q, :q], 0, 1) * 255).astype(np.uint8)).resize((S, S)), (0, y + 16))
        sheet.paste(Image.fromarray((np.clip(lit[:q, :q], 0, 1) * 255).astype(np.uint8)).resize((S, S)), (S, y + 16))
        dr.text((3, y + 2), cid, fill=(255, 255, 0))
    logs = os.path.join(HERE, '..', 'logs')
    os.makedirs(logs, exist_ok=True)
    sheet.save(os.path.join(logs, 'fabric_camos.png'))


if __name__ == '__main__':
    main()
