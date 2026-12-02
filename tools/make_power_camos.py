"""
The power-up and perk challenges' camos (user, 2026-11-28: "check index for more camos to add with challenges please and
do them nicely and 3d where it seems right"), from the BO3 camo pack (E:\\Git\\2_References\\Codz\\bo3_camos, index.html):

  ch_bone      Random/Bone.png                  carved bone (relief: make_camo_surface.py)
  ch_dragon    Animal Skin n Fur/BO3_dragon.png raised scales, metallic (relief)
  ch_future    Random/BO3_nuketown.png          BO3's Nuketown print, flat (Max Out, in Barnacle's place)
  ch_ocean     Patterns/Ocean.png               water under glass
  ch_ghost     Fun/Ghost_Blue.png               spectral, under glass, a faint glow
  ch_biolum    Fun/Biolum.png                   glowing life under glass
  ch_virus     Fun/Virus.png                    glowing green under glass
  ch_115       Random/BO3_115.png               the element, glowing, under glass

-> data/lab/camo/<id>.png (tile), <id>_card.png (the swatch), <id>_s.png (spec). Surface maps: make_camo_surface.py <ids>.
Run: C:\\Git\\.venv\\Scripts\\python.exe -I tools\\make_power_camos.py
"""
import importlib.util
import os

import numpy as np
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
spec = importlib.util.spec_from_file_location('pack', os.path.join(HERE, 'make_pack_camos.py'))
pack = importlib.util.module_from_spec(spec)
spec.loader.exec_module(pack)

CAMOS = [
    ('ch_bone', r'Random\Bone.png', 0.8),
    ('ch_dragon', r'Animal Skin n Fur\BO3_dragon.png', 0.7),
    # Future (BO3's Nuketown print, flat) in Barnacle's place for Max Out (user, 2026-11-28)
    ('ch_future', r'Random\BO3_nuketown.png', 0.8),
    ('ch_ocean', r'Patterns\Ocean.png', 0.8),
    ('ch_ghost', r'Fun\Ghost_Blue.png', 0.8),
    ('ch_biolum', r'Fun\Biolum.png', 0.8),
    ('ch_virus', r'Fun\Virus.png', 0.8),
    ('ch_115', r'Random\BO3_115.png', 0.8),
]


def main():
    for cid, rel, gamma in CAMOS:
        rgb = pack.load(rel)
        pack.save_rgb(os.path.join(pack.CAMO, cid + '.png'), rgb)
        small = np.asarray(Image.fromarray(np.clip(rgb, 0, 255).astype(np.uint8)).resize((512, 512), Image.LANCZOS)).astype(np.float64)
        pack.save_rgb(os.path.join(pack.CAMO, cid + '_card.png'), pack.card(small))
        pack.save_grey(os.path.join(pack.CAMO, cid + '_s.png'), pack.spec_from(rgb, gamma))
        print(cid, rel)
    # Virus's glow: its veins alone, orange (the whole picture as the glow lit the green orange too: user, 2026-11-28
    # "the inside is meant to be green shades with orange lines in")
    v = pack.load(r'Fun\Virus.png') / 255.0
    vein = np.clip((v[..., 0] - np.maximum(v[..., 1], v[..., 2]) - 0.08) / 0.35, 0, 1)
    glow = vein[..., None] * np.array([1.0, 0.45, 0.08])
    pack.save_rgb(os.path.join(pack.CAMO, 'ch_virus_glow.png'), glow * 255)
    print('ch_virus_glow')
    # Biolum (user, 2026-11-28: "way too bright and should be darker inside with slightly brighter shapes floating in
    # it"): the glass's body is the picture darkened, its speckled teal ground most of all; the glow is only its shapes
    # (the bright cyan creatures), not the whole picture
    b = pack.load(r'Fun\Biolum.png') / 255.0
    lumb = b.mean(-1)
    shape = np.clip((b[..., 2] - b[..., 0] - 0.35) / 0.3, 0, 1) * np.clip((lumb - 0.4) / 0.25, 0, 1)
    body = b * (0.22 + 0.5 * shape[..., None])
    pack.save_rgb(os.path.join(pack.CAMO, 'ch_biolum_glass.png'), body * 255)
    pack.save_rgb(os.path.join(pack.CAMO, 'ch_biolum_glow.png'), (shape[..., None] * np.array([0.35, 0.9, 1.0])) * 255)
    print('ch_biolum_glass, ch_biolum_glow')
    # Future (user, 2026-11-28: "too much black on the future camo maybe its too scaled up"): its blacks lifted to a dark
    # grey (the game draws it smaller too: tiling 3)
    f = pack.load(r'Random\BO3_nuketown.png')
    f = 45 + f * (210 / 255.0)
    pack.save_rgb(os.path.join(pack.CAMO, 'ch_future.png'), f)
    small = np.asarray(Image.fromarray(np.clip(f, 0, 255).astype(np.uint8)).resize((512, 512), Image.LANCZOS)).astype(np.float64)
    pack.save_rgb(os.path.join(pack.CAMO, 'ch_future_card.png'), pack.card(small))
    pack.save_grey(os.path.join(pack.CAMO, 'ch_future_s.png'), pack.spec_from(f, 0.8))
    print('ch_future (lifted)')
    # Ice as black ice (user, 2026-11-28: "cold patches not bumps really like r6 siege's black ice"; white frost read as
    # snow in a match): the ice deep, dark and blue, pale cold-blue patches drifting through it (repeating)
    ice = pack.load(r'Random\BO3_ice.png') / 255.0
    rng = np.random.default_rng(1171)
    n = ice.shape[0]
    fy = np.fft.fftfreq(n)[:, None]
    fx = np.fft.fftfreq(n)[None, :]
    noise = sum(np.real(np.fft.ifft2(np.fft.fft2(rng.random((n, n))) * np.exp(-2 * np.pi ** 2 * s ** 2 * (fx ** 2 + fy ** 2)))) * a
                for s, a in [(110, 1.0), (45, 0.45), (12, 0.12)])
    noise = (noise - noise.min()) / (noise.max() - noise.min())
    frost = np.clip((noise - 0.5) / 0.22, 0, 1) ** 1.5
    lum_i = ice.mean(-1, keepdims=True)
    deep = np.array([0.02, 0.06, 0.13]) + lum_i ** 1.6 * np.array([0.3, 0.5, 0.7])   # near black blue, the cracks lighter
    body = deep * (1 - 0.75 * frost[..., None]) + np.array([0.5, 0.74, 0.9]) * 0.75 * frost[..., None]
    pack.save_rgb(os.path.join(pack.CAMO, 'ch_ice_frost.png'), body * 255)
    print('ch_ice_frost')
    # Etching in solid gold (user, 2026-11-28: "engraved still looks like cheese in game not solid gold"): its pale cream
    # turned a rich gold, from deep gold in its shadows to a bright gold on its highlights; the engraving's dark parts a
    # dark gunmetal. Written over make_challenge_camos.py's plain tile (run this after it); its surface (gold all metal,
    # polished) is make_camo_surface.py's etching()
    e = pack.load(r'Random\BO3_etching.png') / 255.0
    le = e.mean(-1)
    gold_mask = np.clip((le - 0.3) / 0.25, 0, 1)
    gold_mask = gold_mask * gold_mask * (3 - 2 * gold_mask)
    t = np.clip((le - 0.3) / 0.6, 0, 1)[..., None]
    gold = np.array([0.42, 0.27, 0.06]) * (1 - t) + np.array([1.0, 0.8, 0.36]) * t
    dark = np.array([0.09, 0.085, 0.08]) + le[..., None] * np.array([0.25, 0.24, 0.22])
    et = dark * (1 - gold_mask[..., None]) + gold * gold_mask[..., None]
    pack.save_rgb(os.path.join(pack.CAMO, 'ch_etching.png'), et * 255)
    small = np.asarray(Image.fromarray(np.clip(et * 255, 0, 255).astype(np.uint8)).resize((512, 512), Image.LANCZOS)).astype(np.float64)
    pack.save_rgb(os.path.join(pack.CAMO, 'ch_etching_card.png'), pack.card(small))
    pack.save_grey(os.path.join(pack.CAMO, 'ch_etching_s.png'), pack.spec_from(et * 255, 0.7))
    print('ch_etching (gold)')


if __name__ == '__main__':
    main()
