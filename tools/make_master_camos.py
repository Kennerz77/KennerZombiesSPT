"""
Dr. K's Prototype's colourways (user, 2026-11-28) and Ruby's inside, all from the Prototype's own glass maps
(make_glass_camos.py: drk_glass.png body, drk_glass_glow.png, drk_glass_card.png), their hues turned round the wheel so the
nebula keeps its mix of shades (setting one hue everywhere flattened it):

  ch_proto_<class>  weapon mastery: Gun Champion on every base gun of a class ("for completing gun camo challenges for every
                    base gun per category should be a different colour dr ks prototype"): pistol gold, SMG green, AR blue,
                    shotgun orange, LMG cyan, sniper silver, launcher crimson
  ch_prism          every base gun ("dr ks prototype but rainbow or colour changing"): the nebula's hue running round the
                    whole wheel across the tile (the game turns it further as it plays: Anim.z)
  ruby_glass        Prestige IV Ruby's inside ("dark red clouds inside of it moving with red lightning"): the nebula turned
                    a deep red and darker; its facets stay (prestige_4_n.png, make_diamond_camo.py)

-> data/lab/camo/proto_<class>_glass.png, proto_<class>_glow.png, ch_proto_<class>_card.png, ch_proto_<class>_n.png (the
   Prototype's facets), the same for prism (prism_glass / prism_glow / ch_prism_card / ch_prism_n), ruby_glass.png,
   ruby_glow.png. The lightning map is the Prototype's (drk_glass_bolt), coloured in the game.
Run after make_glass_camos.py and make_diamond_camo.py: C:\\Git\\.venv\\Scripts\\python.exe -I tools\\make_master_camos.py
"""
import os
import shutil

import numpy as np
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
CAMO = os.path.join(HERE, '..', 'data', 'lab', 'camo')
BASE_HUE = 280.0     # the Prototype's purple

# class -> (hue in degrees, saturation x, brightness x)
CLASSES = {
    'pistol': (48, 1.0, 1.05),
    'smg': (125, 1.0, 1.0),
    'ar': (215, 1.0, 1.05),
    'shotgun': (25, 1.05, 1.05),
    'lmg': (185, 1.0, 1.05),
    'sniper': (210, 0.18, 1.15),
    'launcher': (345, 1.0, 0.95),
}


def load(name):
    return np.asarray(Image.open(os.path.join(CAMO, name)).convert('RGB')).astype(np.float64) / 255


def save(name, rgb):
    Image.fromarray((np.clip(rgb, 0, 1) * 255 + 0.5).astype(np.uint8), 'RGB').save(os.path.join(CAMO, name))
    print('wrote', name)


def rgb_to_hsv(rgb):
    r, g, b = rgb[..., 0], rgb[..., 1], rgb[..., 2]
    mx = rgb.max(-1)
    mn = rgb.min(-1)
    d = mx - mn
    h = np.zeros_like(mx)
    safe = np.where(d > 1e-9, d, 1)
    h = np.where(mx == r, ((g - b) / safe) % 6, h)
    h = np.where(mx == g, (b - r) / safe + 2, h)
    h = np.where(mx == b, (r - g) / safe + 4, h)
    h = np.where(d > 1e-9, h / 6.0, 0)
    s = np.where(mx > 1e-9, d / np.where(mx > 1e-9, mx, 1), 0)
    return h, s, mx


def hsv_to_rgb(h, s, v):
    i = np.floor(h * 6) % 6
    f = h * 6 - np.floor(h * 6)
    p = v * (1 - s)
    q = v * (1 - f * s)
    t = v * (1 - (1 - f) * s)
    out = np.zeros(h.shape + (3,))
    for k, (r, g, b) in enumerate([(v, t, p), (q, v, p), (p, v, t), (p, q, v), (t, p, v), (v, p, q)]):
        m = i == k
        out[m] = np.stack([r[m], g[m], b[m]], -1)
    return out


def turn(rgb, degrees, sat=1.0, val=1.0):
    """Every pixel's hue turned by degrees (a number, or one per pixel), saturation and brightness scaled."""
    h, s, v = rgb_to_hsv(rgb)
    h = (h + np.asarray(degrees) / 360.0) % 1.0
    return np.clip(hsv_to_rgb(h, np.clip(s * sat, 0, 1), np.clip(v * val, 0, 1)), 0, 1)


def recolour(rgb, hue, sat=1.0, val=1.0, spread=0.35):
    """The nebula in one colour: its hues gathered round <hue> (their spread round the Prototype's purple kept, narrowed
    by <spread>: turned whole, gold and orange, blue and cyan came out alike)."""
    h, s, v = rgb_to_hsv(rgb)
    off = (h - BASE_HUE / 360.0 + 0.5) % 1.0 - 0.5
    h = (hue / 360.0 + off * spread) % 1.0
    return np.clip(hsv_to_rgb(h, np.clip(s * sat, 0, 1), np.clip(v * val, 0, 1)), 0, 1)


def facets(cid):
    """The Prototype's facets for a colourway (the same cut)."""
    shutil.copyfile(os.path.join(CAMO, 'prestige_5_n.png'), os.path.join(CAMO, cid + '_n.png'))
    print('wrote', cid + '_n.png')


def main():
    body, glow, card = load('drk_glass.png'), load('drk_glass_glow.png'), load('drk_glass_card.png')
    for cls, (hue, sat, val) in CLASSES.items():
        save(f'proto_{cls}_glass.png', recolour(body, hue, sat, val))
        save(f'proto_{cls}_glow.png', recolour(glow, hue, sat, val))
        save(f'ch_proto_{cls}_card.png', recolour(card, hue, sat, val))
        facets(f'ch_proto_{cls}')

    # Prism: the hue running once round the wheel across the tile, along x + y (so it still repeats both ways)
    def wheel(img):
        n = img.shape[0]
        yy, xx = np.mgrid[0:n, 0:img.shape[1]]
        return 360.0 * ((xx + yy) / n % 1.0)
    save('prism_glass.png', turn(body, wheel(body), 1.15, 1.05))
    save('prism_glow.png', turn(glow, wheel(glow), 1.1, 1.0))
    save('ch_prism_card.png', turn(card, wheel(card), 1.15, 1.05))
    facets('ch_prism')

    # Ruby's inside: deep red clouds, darker
    save('ruby_glass.png', recolour(body, 356, 1.1, 0.72, 0.25))
    save('ruby_glow.png', recolour(glow, 356, 1.1, 0.85, 0.25))


if __name__ == '__main__':
    main()
