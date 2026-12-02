"""
The camos picked from the BO3 camo pack (user, 2026-11-26; Nkstuf/SPT-Stuff's pictures, extracted under
E:/Git/2_References/Codz/bo3_camos by the gallery tool):
  prestige I..V: Scratched Copper (user, 2026-11-28; was Bronze), Silver Swirl, Glitter Gold, Ruby, Bling Diamond   -> data/lab/prestige/camo_pN.png (+ _s spec)
  mastery 5:  Red Anodized with black etched, bevelled hexagons            -> data/lab/camo/red_hex(.png, _card, _s)
  mastery 10: Jade (BO3_jade)                                             -> data/lab/camo/toxic_hex(...)
  mastery 15: Solar                                                       -> data/lab/camo/gilded_hex(...)
  mastery 20: Dr. K's Prototype keeps the purple Origins look; its glow gets subtle lightning -> data/lab/prestige/glow_drk.png
(The ids stay as they were, so camos already picked carry over.) The pack has colour pictures only: each gets a spec map
made from its own picture (bright and raised parts shine, dark grooves go matte).
Run: C:\\Git\\.venv\\Scripts\\python.exe -I tools\\make_pack_camos.py
"""
import importlib.util
import math
import os

import numpy as np
from PIL import Image, ImageDraw, ImageFilter

HERE = os.path.dirname(os.path.abspath(__file__))
PACK = r'E:\Git\2_References\Codz\bo3_camos\BO3CamoPack\BepInEx\plugins\7Bpencil.WeaponCamoAndStickers\textures\camos\Nkstuf'
CAMO = os.path.join(HERE, '..', 'data', 'lab', 'camo')
PRESTIGE = os.path.join(HERE, '..', 'data', 'lab', 'prestige')
ORIGINS_GLOW = r'E:\Git\3_Working\PaPHideoutModule\UnityAssets\PaP\Camo\origins_camo_e.png'
SIZE = 1024

# The hex field and bevel from the mastery camo tool
spec = importlib.util.spec_from_file_location('mastery', os.path.join(HERE, 'make_mastery_camos.py'))
mastery = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mastery)


def load(rel, size=SIZE):
    return np.asarray(Image.open(os.path.join(PACK, rel)).convert('RGB').resize((size, size), Image.LANCZOS)).astype(np.float64)


def spec_from(rgb, gamma=0.8, floor=0.1):
    """A spec map from the picture: its brightness stretched (5th to 95th percentile), a floor so nothing's dead matte."""
    lum = rgb[..., 0] * 0.3 + rgb[..., 1] * 0.59 + rgb[..., 2] * 0.11
    lo, hi = np.percentile(lum, 5), np.percentile(lum, 95)
    s = np.clip((lum - lo) / max(1.0, hi - lo), 0, 1) ** gamma
    return floor + (1 - floor) * s


def card(rgb):
    h, w = rgb.shape[:2]
    yy, xx = np.mgrid[0:h, 0:w]
    d = np.sqrt(((xx - w / 2) / (w / 2)) ** 2 + ((yy - h / 2) / (h / 2)) ** 2)
    v = np.clip(1.15 - d * 0.55, 0.35, 1)[..., None]
    return np.clip(rgb * v, 0, 255)


def save_rgb(path, rgb):
    Image.fromarray(np.clip(rgb, 0, 255).astype(np.uint8), 'RGB').save(path)


def save_grey(path, a):
    Image.fromarray(np.clip(a * 255, 0, 255).astype(np.uint8), 'L').convert('RGB').save(path)


def main():
    os.makedirs(CAMO, exist_ok=True)
    os.makedirs(PRESTIGE, exist_ok=True)

    # ---- prestige camos
    # (Prestige III / IV and Jade are cut stones since 2026-11-28: run tools\make_diamond_camo.py after this, it rewrites
    # their tiles from these same pictures)
    # (user, 2026-11-26 later: Glitter Gold -> Ember2; Bling Diamond -> Dr. K's Prototype, the Origins crystal in purple:
    # its swatch is the mastery tool's Dr. K card)
    for n, rel, gamma in [(1, r'Metal\Copper_Scratched.png', 0.9), (2, r'Metal\Silver Swirl.png', 0.8), (3, r'Gems n Rocks\Ember2.png', 0.7),
                          (4, r'Gems n Rocks\Ruby.png', 0.7)]:
        rgb = load(rel)
        save_rgb(os.path.join(PRESTIGE, f'camo_p{n}.png'), rgb)
        save_grey(os.path.join(PRESTIGE, f'camo_p{n}_s.png'), spec_from(rgb, gamma))
        print('prestige', n, rel)

    drk = os.path.join(CAMO, 'drk_prototype_card.png')
    if os.path.exists(drk):
        Image.open(drk).convert('RGB').resize((SIZE, SIZE), Image.LANCZOS).save(os.path.join(PRESTIGE, 'camo_p5.png'))
        print('prestige 5: Dr. K card')

    # ---- mastery 5 (user's order, 2026-11-26 later): Blue Chrome
    rgb = load(r'Metal\Blue_Chrome.png')
    save_rgb(os.path.join(CAMO, 'blue_chrome.png'), rgb)
    save_rgb(os.path.join(CAMO, 'blue_chrome_card.png'), card(np.asarray(Image.fromarray(rgb.astype(np.uint8)).resize((512, 512))).astype(np.float64)))
    save_grey(os.path.join(CAMO, 'blue_chrome_s.png'), spec_from(rgb, 0.6))
    print('mastery 5: blue chrome')

    # ---- mastery 15: red anodized metal with black etched hexagons, each plate bevelled
    edge, cell, raw, mid = mastery.hex_field()
    h, light = mastery.bevel(raw)
    red = load(r'Metal\Red_Anodized.png', 512)
    rgb = red * (0.3 + 0.7 * h[..., None])
    rgb += np.array([255, 170, 160]) * np.clip(light, 0, 1)[..., None] * 0.45
    rgb -= 60 * np.clip(-light, 0, 1)[..., None]
    groove = np.clip(1 - h * 3, 0, 1)[..., None]
    rgb = rgb * (1 - groove) + np.array([14, 6, 6]) * groove
    save_rgb(os.path.join(CAMO, 'red_hex.png'), rgb)
    save_rgb(os.path.join(CAMO, 'red_hex_card.png'), card(rgb))
    save_grey(os.path.join(CAMO, 'red_hex_s.png'), 0.12 + 0.75 * h)
    print('mastery 5: red anodized hex')

    # ---- mastery 10: jade; 20: solar (animated in the game: drifting, a second layer of flares)
    # (user, 2026-11-26 later: Night Sky at mastery 20, Solar to the Wonder Struck challenge)
    for cid, rel, gamma in [('toxic_hex', r'Gems n Rocks\BO3_jade.png', 0.75), ('night_sky', r'Patterns\Night_Sky.png', 0.8)]:
        rgb = load(rel)
        save_rgb(os.path.join(CAMO, cid + '.png'), rgb)
        save_rgb(os.path.join(CAMO, cid + '_card.png'), card(np.asarray(Image.fromarray(rgb.astype(np.uint8)).resize((512, 512))).astype(np.float64)))
        save_grey(os.path.join(CAMO, cid + '_s.png'), spec_from(rgb, gamma))
        print('mastery', cid, rel)

    # ---- Dr. K's Prototype: the Origins glow pattern with subtle lightning running through it
    glow = np.asarray(Image.open(ORIGINS_GLOW).convert('L').resize((1024, 1024), Image.LANCZOS)).astype(np.float64) / 255
    rng = np.random.default_rng(115)
    core = Image.new('L', (1024, 1024), 0)
    d = ImageDraw.Draw(core)

    def bolt(x, y, angle, length, width, depth):
        pts = [(x, y)]
        for _ in range(int(length / 14)):
            angle += rng.normal(0, 0.45)
            x += math.cos(angle) * 14
            y += math.sin(angle) * 14
            pts.append((x, y))
            if depth < 2 and rng.random() < 0.07:
                bolt(x, y, angle + rng.choice([-1, 1]) * rng.uniform(0.5, 1.1), length * 0.45, max(1, width - 1), depth + 1)
        for ox in (-1024, 0, 1024):
            for oy in (-1024, 0, 1024):
                d.line([(px + ox, py + oy) for px, py in pts], fill=255, width=width, joint='curve')

    for _ in range(6):
        bolt(rng.random() * 1024, rng.random() * 1024, rng.random() * 6.28, rng.uniform(350, 650), 3, 0)
    c = np.asarray(core).astype(np.float64) / 255
    halo = np.asarray(core.filter(ImageFilter.GaussianBlur(8))).astype(np.float64) / 255
    # Shown in flashes over the crystal (PaPCamo FlashGlow): bright lightning on the crystal glow
    mix = np.clip(glow + 0.95 * c + 0.6 * halo, 0, 1)
    save_grey(os.path.join(PRESTIGE, 'glow_drk.png'), mix)
    print('dr k: glow_drk')


if __name__ == '__main__':
    main()
