"""
The zombies player level's prestige icons, and the prestige camo candidates for the user to review
(user, 2026-11-26: "prestige 1-5 ... with their own icons ... we should also do a camo for prestiges so decide which ones
we could do and put them in references codz for me to review").

Icons: data/lab/prestige/p0.png (no prestige: a plain steel shield) .. p5.png, 256 px: a hex badge per prestige, its
metal getting richer (steel, bronze, silver, gold, blood crystal, 115 violet), roman numeral in the middle, a skull
crest from prestige III. Shown in the social list, the PRESTIGE tab and the LEVEL UP! banner (ZombiesLevel).
Camos: E:/Git/2_References/Codz/prestige_camos/: one tile + a 2x2 preview each, plus a contact sheet.
Run: C:\\Git\\.venv\\Scripts\\python.exe -I tools\\make_prestige_art.py
"""
import math
import os

import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
ICONS = os.path.join(HERE, '..', 'data', 'lab', 'prestige')
REVIEW = r'E:\Git\2_References\Codz\prestige_camos'
FONT = r'C:\Windows\Fonts\georgiab.ttf'

# (rim, face top, face bottom, glow) per prestige
METALS = [
    ((150, 155, 160), (88, 92, 98), (40, 42, 46), None),            # 0 steel
    ((214, 140, 80), (150, 90, 45), (70, 38, 18), None),            # I bronze
    ((235, 238, 245), (170, 176, 188), (80, 84, 95), None),         # II silver
    ((255, 214, 110), (220, 160, 40), (110, 70, 10), (255, 190, 60)),  # III gold
    ((255, 90, 80), (170, 20, 25), (60, 5, 10), (255, 40, 40)),     # IV blood crystal
    ((205, 140, 255), (120, 40, 200), (40, 8, 80), (190, 90, 255)), # V 115 violet
]
NUMERALS = ['', 'I', 'II', 'III', 'IV', 'V']


def hex_pts(cx, cy, r, rot=0):
    return [(cx + r * math.cos(math.radians(60 * i + rot)), cy + r * math.sin(math.radians(60 * i + rot))) for i in range(6)]


def gradient(size, top, bottom):
    t = np.linspace(0, 1, size)[:, None, None]
    g = np.array(top)[None, None, :] * (1 - t) + np.array(bottom)[None, None, :] * t
    return np.repeat(g, size, axis=1).astype(np.uint8)


# The Black Ops skull (user, 2026-11-26: "can u use this skull for our skulls in prestiges"): a white silhouette on
# black, cut from the user's picture (Wicktarr's vector of the CoD: Black Ops logo) into tools/art/bo_skull_mask.png
SKULL_MASK = os.path.join(HERE, 'art', 'bo_skull_mask.png')


def bo_skull(size):
    """The Black Ops skull as a mask (L, white = skull), size x size."""
    return Image.open(SKULL_MASK).convert('L').resize((size, size), Image.LANCZOS)


def skull(d, cx, cy, s, fill):
    # A simple skull crest: dome, jaw, two eyes and a nose
    d.ellipse([cx - s, cy - s * 0.95, cx + s, cy + s * 0.75], fill=fill)
    d.rounded_rectangle([cx - s * 0.6, cy + s * 0.35, cx + s * 0.6, cy + s * 1.05], radius=s * 0.2, fill=fill)
    hole = 0 if isinstance(fill, int) else (0, 0, 0, 0)
    d.ellipse([cx - s * 0.62, cy - s * 0.2, cx - s * 0.14, cy + s * 0.3], fill=hole)
    d.ellipse([cx + s * 0.14, cy - s * 0.2, cx + s * 0.62, cy + s * 0.3], fill=hole)
    d.polygon([(cx, cy + s * 0.32), (cx - s * 0.12, cy + s * 0.55), (cx + s * 0.12, cy + s * 0.55)], fill=hole)
    for i in range(-2, 3):
        d.line([cx + i * s * 0.2, cy + s * 0.75, cx + i * s * 0.2, cy + s * 1.02], fill=hole, width=max(2, int(s * 0.06)))


def icon(p):
    n = 1024  # drawn big, saved at 256
    rim, top, bottom, glow = METALS[p]
    img = Image.new('RGBA', (n, n), (0, 0, 0, 0))
    cx = cy = n / 2
    if glow:
        g = Image.new('RGBA', (n, n), (0, 0, 0, 0))
        ImageDraw.Draw(g).polygon(hex_pts(cx, cy, n * 0.47, 30), fill=glow + (200,))
        img = Image.alpha_composite(img, g.filter(ImageFilter.GaussianBlur(n * 0.04)))
    # The rim, then the face with its gradient, then an inner bevel line
    rim_l = Image.new('RGBA', (n, n), (0, 0, 0, 0))
    ImageDraw.Draw(rim_l).polygon(hex_pts(cx, cy, n * 0.44, 30), fill=rim + (255,))
    img = Image.alpha_composite(img, rim_l)
    face_mask = Image.new('L', (n, n), 0)
    ImageDraw.Draw(face_mask).polygon(hex_pts(cx, cy, n * 0.39, 30), fill=255)
    face = Image.fromarray(gradient(n, top, bottom), 'RGB').convert('RGBA')
    face.putalpha(face_mask)
    img = Image.alpha_composite(img, face)
    d = ImageDraw.Draw(img)
    d.polygon(hex_pts(cx, cy, n * 0.35, 30), outline=rim + (160,), width=int(n * 0.008))
    # Wings of chevrons below for every prestige, the skull crest from III
    if p >= 3:
        crest = Image.new('RGBA', (n, n), (0, 0, 0, 0))
        size = int(n * 0.24)
        mask = bo_skull(size)
        colour = Image.new('RGBA', (size, size), rim + (240,))
        crest.paste(colour, (int(cx - size / 2), int(cy - n * 0.2 - size / 2)), mask)
        img = Image.alpha_composite(img, crest)
        d = ImageDraw.Draw(img)
    for i in range(p):
        y = cy + n * 0.2 + i * n * 0.035
        w = n * (0.16 - i * 0.012)
        d.line([cx - w, y - n * 0.02, cx, y + n * 0.012, cx + w, y - n * 0.02], fill=rim + (220,), width=int(n * 0.014), joint='curve')
    # The numeral (no prestige: a star)
    if p == 0:
        pts = []
        for i in range(10):
            r = n * (0.15 if i % 2 == 0 else 0.065)
            a = math.radians(-90 + 36 * i)
            pts.append((cx + r * math.cos(a), cy + r * math.sin(a)))
        d.polygon(pts, fill=rim + (255,))
    else:
        font = ImageFont.truetype(FONT, int(n * (0.24 if len(NUMERALS[p]) < 3 else 0.2)))
        ny = cy + (n * 0.07 if p >= 3 else -n * 0.02)
        d.text((cx + n * 0.006, ny + n * 0.008), NUMERALS[p], font=font, fill=(0, 0, 0, 160), anchor='mm')
        d.text((cx, ny), NUMERALS[p], font=font, fill=(255, 250, 235, 255), anchor='mm')
    return img.resize((256, 256), Image.LANCZOS)


# ---------------------------------------------------------------- camo candidates (all our own patterns)
W = H = 512


def noise(seed, scale):
    """Seamless smooth noise 0..1: white noise low-passed in the frequency domain (wraps exactly)."""
    rng = np.random.default_rng(seed)
    f = np.fft.fft2(rng.random((H, W)))
    fy = np.fft.fftfreq(H)[:, None]
    fx = np.fft.fftfreq(W)[None, :]
    f *= np.exp(-((fx ** 2 + fy ** 2) * (scale ** 2) * 12))
    n = np.real(np.fft.ifft2(f))
    return (n - n.min()) / max(1e-9, n.max() - n.min())


def scroll_tile(size, seed):
    """
    Engraver's scrollwork for one tile, as a height mask (white = cut): a vine winding across, curling off into small
    spirals, each curl with a few leaf flicks along it. Drawn wrapped, so the tile repeats.
    """
    rng = np.random.default_rng(seed)
    img = Image.new('L', (size, size), 0)
    d = ImageDraw.Draw(img)
    w = max(2, size // 110)

    def stroke(pts, width):
        for ox in (-size, 0, size):
            for oy in (-size, 0, size):
                d.line([(x + ox, y + oy) for x, y in pts], fill=255, width=width, joint='curve')

    def curl(x0, y0, heading, r0, turns, hand):
        pts, n = [], 70
        for i in range(n):
            f = i / (n - 1)
            r = r0 * (1 - 0.85 * f)
            a = heading + hand * f * turns * 2 * math.pi
            pts.append((x0 + r * math.cos(a) - r0 * math.cos(heading), y0 + r * math.sin(a) - r0 * math.sin(heading)))
        stroke(pts, w)
        # Leaf flicks: short curved strokes off the outside of the curl
        for i in range(6, 40, 9):
            x, y = pts[i]
            x2, y2 = pts[i + 2]
            tx, ty = x2 - x, y2 - y
            ln = math.hypot(tx, ty) or 1
            nx, ny = -ty / ln * hand, tx / ln * hand
            leaf = [(x + nx * k * r0 * 0.22 + tx / ln * k * k * r0 * 0.18, y + ny * k * r0 * 0.22 + ty / ln * k * k * r0 * 0.18) for k in np.linspace(0, 1, 8)]
            stroke(leaf, max(1, w - 1))

    # The vine: a wandering line across the tile, both ends meeting (x wraps)
    vine, n = [], 160
    phase = rng.random() * 6.28
    for i in range(n):
        x = i / (n - 1) * size
        y = size * 0.5 + size * 0.22 * math.sin(2 * math.pi * i / (n - 1) + phase) + size * 0.06 * math.sin(6 * math.pi * i / (n - 1))
        vine.append((x, y))
    stroke(vine, w + 1)
    # Curls off the vine, alternating sides
    for k in range(9):
        i = int((k + 0.5) / 9 * (n - 1))
        x, y = vine[i]
        x2, y2 = vine[min(n - 1, i + 2)]
        heading = math.atan2(y2 - y, x2 - x) + (math.pi / 2 if k % 2 else -math.pi / 2)
        curl(x, y, heading, size * (0.07 + 0.04 * rng.random()), 1.4 + 0.5 * rng.random(), 1 if k % 2 else -1)
    return np.asarray(img.filter(ImageFilter.GaussianBlur(0.7))).astype(np.float64) / 255


def engrave(rgb, cut, depth=1.0):
    """Cut lines into the metal: dark in the groove, a bright lip on one side, a shadow on the other (light from top left)."""
    h = -cut
    dx = np.roll(h, -1, axis=1) - np.roll(h, 1, axis=1)
    dy = np.roll(h, -1, axis=0) - np.roll(h, 1, axis=0)
    light = (-dx - dy) * 1.4 * depth
    out = rgb * (1 - 0.55 * cut[..., None] * depth) + np.clip(light, 0, 1)[..., None] * 120 - np.clip(-light, 0, 1)[..., None] * 60
    return out


def save_camo(name, title, rgb, notes):
    os.makedirs(REVIEW, exist_ok=True)
    rgb = np.clip(rgb, 0, 255).astype(np.uint8)
    tile = Image.fromarray(rgb, 'RGB')
    tile.save(os.path.join(REVIEW, name + '.png'))
    grid = Image.new('RGB', (W * 2, H * 2))
    for x in (0, W):
        for y in (0, H):
            grid.paste(tile, (x, y))
    grid.resize((W, H), Image.LANCZOS).save(os.path.join(REVIEW, name + '_tiled.png'))
    print('wrote', name, '-', title)
    return title, notes, tile


ORIGINS = r'E:\\Git\\3_Working\\PaPHideoutModule\\UnityAssets\\PaP\\Camo\\origins_crystal_c.png'


def voronoi(seed, count, warp=0.0):
    """Seamless Voronoi: distance to the nearest point and the gap to the second (0 on a cell's edge)."""
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float64)
    if warp:
        xx = xx + (noise(seed + 50, 24) - 0.5) * warp
        yy = yy + (noise(seed + 51, 24) - 0.5) * warp
    pts = np.random.default_rng(seed).random((count, 2)) * [W, H]
    best = np.full((H, W), 1e9)
    second = np.full((H, W), 1e9)
    for px, py in pts:
        for ox in (-W, 0, W):
            for oy in (-H, 0, H):
                dd = np.hypot(xx - px - ox, yy - py - oy)
                second = np.where(dd < best, best, np.minimum(second, dd))
                best = np.minimum(best, dd)
    return best, second - best


def colorize(img_rgb, hue_deg):
    """Every colour turned to one hue, keeping its saturation and brightness (as the PaP mod's crystalHue does)."""
    hsv = np.asarray(Image.fromarray(img_rgb.astype(np.uint8), 'RGB').convert('HSV')).astype(np.int32)
    hsv[..., 0] = int(round(hue_deg / 360 * 255))
    return np.asarray(Image.fromarray(hsv.astype(np.uint8), 'HSV').convert('RGB')).astype(np.float64)


def bevel_light(height, strength):
    dx = np.roll(height, -1, axis=1) - np.roll(height, 1, axis=1)
    dy = np.roll(height, -1, axis=0) - np.roll(height, 1, axis=0)
    return np.clip(-(dx + dy) * strength, -1, 1)


def save_glow(name, mask):
    """An Origins variant's own glow pattern (white on black): the PaP mod puts it where the crystal's glow was."""
    os.makedirs(ICONS, exist_ok=True)
    Image.fromarray(np.clip(mask * 255, 0, 255).astype(np.uint8), 'L').convert('RGB').save(os.path.join(ICONS, name + '.png'))


def camos():
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float64)
    out = []
    # P1: Copper Blocks (user, 2026-11-26: "the tiled look bit smaller scale so it looks like copper blocks"): small
    # hammered copper plates, each its own shade, dark seams, a rivet in each corner
    block = 64
    hammer = noise(21, 6) * 0.6 + noise(22, 2) * 0.4
    cell = ((xx // block) * 7 + (yy // block) * 13) % 5 / 5.0
    base = np.array([176, 100, 58]) * (0.72 + 0.4 * hammer[..., None]) * (0.85 + 0.25 * cell[..., None])
    gx, gy = xx % block, yy % block
    edge = np.minimum(np.minimum(gx, block - 1 - gx), np.minimum(gy, block - 1 - gy))
    height = np.clip(edge / 4.0, 0, 1)
    light = bevel_light(height, 2.0)
    rivet = (((gx - 6) ** 2 + (gy - 6) ** 2) < 5).astype(np.float64)
    rgb = base * (0.45 + 0.55 * height[..., None]) + np.clip(light, 0, 1)[..., None] * np.array([255, 190, 140]) * 0.5 \
        - np.clip(-light, 0, 1)[..., None] * 50 + rivet[..., None] * 60
    out.append(save_camo('p1_bronze_plate', 'Prestige I - Copper Blocks', rgb, 'Small hammered copper blocks, bevelled seams, rivets.'))
    # P2: Silver Circuit, at a finer scale
    brushed = noise(31, 1)
    brushed = np.repeat(brushed.mean(axis=1, keepdims=True), W, axis=1) * 0.5 + brushed * 0.5
    base = np.array([175, 180, 190]) * (0.8 + 0.25 * brushed[..., None])
    trace = (np.abs(np.sin(xx / W * math.pi * 16) * 20 + yy % 32 - 16) < 1.2) | (np.abs(np.sin(yy / H * math.pi * 12) * 20 + xx % 48 - 24) < 1.2)
    rgb = base * np.where(trace[..., None], 0.55, 1)
    out.append(save_camo('p2_silver_circuit', 'Prestige II - Silver Circuit', rgb, 'Brushed silver, fine etched circuit traces.'))
    # P3: Golden Skulls (user, 2026-11-26: "still an ugly camo"): polished gold engraved with a fine diamond lattice, a
    # skull cut into the middle of each diamond (dark in the cut, a lit lip on one side), all upright in the tile (a
    # gun's own texture layout turns some parts round: that can't be helped from the picture)
    brushed = noise(41, 2)
    brushed = np.repeat(brushed.mean(axis=0, keepdims=True), H, axis=0) * 0.6 + brushed * 0.4
    sheen = 0.5 + 0.5 * np.sin((xx + yy) / W * math.pi * 2)
    gold = np.array([232, 178, 66]) * (0.8 + 0.22 * brushed[..., None] + 0.12 * sheen[..., None])
    # The lattice: two sets of diagonal lines, a diamond every 64 px
    def line(v):
        m = v % 64
        return np.clip(1.4 - np.minimum(m, 64 - m), 0, 1)

    lattice = np.maximum(line(xx + yy), line(xx - yy))
    # A skull in the middle of each diamond (diamonds centre on (32, 0) and (0, 32) in every 64 px square)
    cellimg = Image.new('L', (64, 64), 0)
    cellimg.paste(bo_skull(30), (17, 17))
    one = np.asarray(cellimg).astype(np.float64) / 255
    grid = np.tile(one, (H // 64, W // 64))
    skulls = np.maximum(np.roll(grid, 32, axis=0), np.roll(grid, 32, axis=1))
    cut = np.clip(lattice * 0.8 + skulls, 0, 1)
    depth = np.asarray(Image.fromarray((cut * 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(0.8))).astype(np.float64) / 255
    light = bevel_light(-depth, 2.4)
    rgb = gold * (1 - 0.5 * cut[..., None]) + np.clip(light, 0, 1)[..., None] * np.array([255, 242, 200]) * 0.55 \
        - np.clip(-light, 0, 1)[..., None] * 60
    out.append(save_camo('p3_golden_skulls', 'Prestige III - Golden Skulls', rgb, 'Polished gold engraved with a diamond lattice and a skull in every diamond.'))
    # P4: Blood Crystal (user: "dr ks prototype but red with a cracked look"): the Origins crystal turned red, cracks in it
    crystal = np.asarray(Image.open(ORIGINS).convert('RGB').resize((W, H), Image.LANCZOS)).astype(np.float64)
    _, gap = voronoi(71, 26, warp=28)
    cracks = np.clip(1 - gap / 2.2, 0, 1)
    _, gap2 = voronoi(72, 70, warp=14)
    cracks = np.clip(cracks + 0.6 * np.clip(1 - gap2 / 1.4, 0, 1) * (noise(73, 16) > 0.5), 0, 1)
    save_glow('glow_blood', cracks)
    red = colorize(crystal, 0)
    rgb = red * 0.85 + cracks[..., None] * np.array([255, 70, 50])
    out.append(save_camo('p4_blood_crystal', 'Prestige IV - Blood Crystal', rgb, 'The Origins crystal in blood red, cracked, the cracks glowing (animated in game).'))
    # P5: 115 Storm (user: "animated like dr ks prototype but with lighting inside of the animation purple lightning"):
    # jagged forking bolts (a bright core, a soft halo), drawn wrapped so the tile repeats
    rng = np.random.default_rng(64)
    core = Image.new('L', (W, H), 0)
    cd = ImageDraw.Draw(core)

    def bolt(x, y, angle, length, width, depth):
        pts = [(x, y)]
        for _ in range(int(length / 9)):
            angle += rng.normal(0, 0.45)
            x += math.cos(angle) * 9
            y += math.sin(angle) * 9
            pts.append((x, y))
            if depth < 2 and rng.random() < 0.07:
                bolt(x, y, angle + rng.choice([-1, 1]) * rng.uniform(0.5, 1.1), length * 0.45, max(1, width - 1), depth + 1)
        for ox in (-W, 0, W):
            for oy in (-H, 0, H):
                cd.line([(px + ox, py + oy) for px, py in pts], fill=255, width=width, joint='curve')

    for _ in range(7):
        bolt(rng.random() * W, rng.random() * H, rng.random() * 6.28, rng.uniform(220, 420), 3, 0)
    c = np.asarray(core).astype(np.float64) / 255
    halo = np.asarray(core.filter(ImageFilter.GaussianBlur(6))).astype(np.float64) / 255
    veins = np.clip(c + halo * 1.8, 0, 1)
    save_glow('glow_storm', veins)
    violet = colorize(crystal, 275)
    rgb = violet * 0.8 + halo[..., None] * np.array([190, 90, 255]) * 1.4 + c[..., None] * np.array([245, 225, 255])
    out.append(save_camo('p5_115_storm', 'Prestige V - 115 Storm', rgb, 'The Origins crystal in 115 violet with forking lightning inside (animated, flashing in game).'))
    # A contact sheet with titles
    sheet = Image.new('RGB', (5 * 300 + 60, 420), (18, 16, 15))
    d = ImageDraw.Draw(sheet)
    font = ImageFont.truetype(FONT, 18)
    for i, (title, notes, tile) in enumerate(out):
        x = 20 + i * 308
        sheet.paste(tile.resize((280, 280), Image.LANCZOS), (x, 20))
        sheet.paste(icon(i + 1).resize((64, 64), Image.LANCZOS), (x, 310), icon(i + 1).resize((64, 64), Image.LANCZOS))
        d.text((x + 74, 316), title.replace(' - ', '\n'), font=font, fill=(235, 230, 220))
    sheet.save(os.path.join(REVIEW, '_contact_sheet.png'))
    with open(os.path.join(REVIEW, 'README.txt'), 'w', encoding='utf-8') as f:
        f.write('Prestige camos (made by Kenner_ZM_Core tools/make_prestige_art.py, our own patterns).\n'
                'Each: <name>.png = one seamless tile, <name>_tiled.png = 2x2 to check the seams.\n\n')
        for title, notes, _ in out:
            f.write(f'{title}: {notes}\n')
    print('wrote the contact sheet')


def main():
    os.makedirs(ICONS, exist_ok=True)
    for p in range(6):
        icon(p).save(os.path.join(ICONS, f'p{p}.png'))
    print('wrote 6 prestige icons')
    camos()
    # The candidates' swatches for the PRESTIGE tab (shown as previews while the camos are being decided)
    import shutil
    for i, name in enumerate(['p1_bronze_plate', 'p2_silver_circuit', 'p3_golden_skulls', 'p4_blood_crystal', 'p5_115_storm']):
        shutil.copyfile(os.path.join(REVIEW, name + '.png'), os.path.join(ICONS, f'camo_p{i + 1}.png'))
    print('copied the swatches')


if __name__ == '__main__':
    main()
