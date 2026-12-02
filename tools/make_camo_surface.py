# Surface maps for the mastery / challenge / prestige camos (user, 2026-11-27: "make all camos etched where they would
# be ... nice and clean and 3d ish like silver swirl, etched, ice, jade ... should have roughness").
#
# For each camo listed below, from its own picture (tiling-safe: every blur and slope wraps at the edges):
#   data\lab\camo\<id>_n.png  tangent-space normal map (relief), only for camos that get relief
#   data\lab\camo\<id>_g.png  surface map, linear: r smoothness, g metalness (Pack-a-Punch's projector, PaPApi.SetCamoGloss)
# The game loads them in ZombiesMastery.Relief. Animated camos (Night Sky, Solar, Section 9) get no relief: their
# picture drifts and the relief wouldn't. A preview sheet (lit tiles) goes to logs\camo_surface.png.
#
#   python -I tools\make_camo_surface.py [ids...]
import os
import sys
import numpy as np
from PIL import Image, ImageDraw

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
CAMO = os.path.join(ROOT, "data", "lab", "camo")
PRESTIGE = os.path.join(ROOT, "data", "lab", "prestige")


def picture(cid):
    if cid.startswith("prestige_"):
        p = os.path.join(PRESTIGE, "camo_p%s.png" % cid.split("_")[1])
    else:
        p = os.path.join(CAMO, cid + ".png")
    return np.asarray(Image.open(p).convert("RGB"), dtype=np.float32) / 255.0


def lum(rgb):
    return rgb[..., 0] * 0.299 + rgb[..., 1] * 0.587 + rgb[..., 2] * 0.114


def blur(h, sigma):
    """Gaussian blur through the FFT: wraps at the edges, as a repeating camo does."""
    if sigma <= 0:
        return h
    H, W = h.shape
    fy = np.fft.fftfreq(H)[:, None]
    fx = np.fft.fftfreq(W)[None, :]
    g = np.exp(-2 * (np.pi ** 2) * (sigma ** 2) * (fx ** 2 + fy ** 2))
    return np.real(np.fft.ifft2(np.fft.fft2(h) * g)).astype(np.float32)


def band(h, small, large):
    """Detail between two sizes (pixels): the shapes, not the broad shading."""
    return blur(h, small) - blur(h, large)


def norm01(h, lo=1.0, hi=99.0):
    a, b = np.percentile(h, lo), np.percentile(h, hi)
    return np.clip((h - a) / max(b - a, 1e-6), 0, 1)


def smoothstep(x, a, b):
    t = np.clip((x - a) / (b - a), 0, 1)
    return t * t * (3 - 2 * t)


def normal_map(h, depth):
    """Height (0..1, a few pixels of relief per unit at depth 1 on a 1024 picture) -> tangent-space normal (RGB 0..255)."""
    scale = depth * h.shape[0] / 1024.0 * 6.0
    dx = (np.roll(h, -1, 1) - np.roll(h, 1, 1)) * 0.5 * scale
    dy = (np.roll(h, -1, 0) - np.roll(h, 1, 0)) * 0.5 * scale
    n = np.stack([-dx, dy, np.ones_like(h)], -1)
    n /= np.linalg.norm(n, axis=-1, keepdims=True)
    return n


def scratches(L, size=6.0, soft=1.3, keep=0.35):
    """Thin bright lines (scratches, frost cracks) as 0..1: softened, and only the clear ones (specks dropped)."""
    hp = blur(np.clip(L - blur(L, size), 0, None), soft)
    return smoothstep(norm01(hp, 50, 99.8), keep, 1.0)


# ---- Each camo's look: (height or None, relief depth, smoothness, metalness), all from its picture ----

def etching(rgb):
    L = lum(rgb)
    gold = smoothstep(blur(L, 1.0), 0.32, 0.6)
    h = blur(norm01(L), 1.2) * 0.8 + blur(gold, 2.5) * 0.4
    # The gold polished near-mirror, all metal (user, 2026-11-28: "doesnt have the metallic gold looking shine")
    return h, 1.9, 0.4 + 0.52 * gold, 0.5 + 0.5 * gold


def silver_swirl(rgb):
    L = lum(rgb)
    ridge = norm01(blur(L, 1.5))
    h = ridge * 0.7 + norm01(blur(L, 5)) * 0.5
    return h, 2.2, 0.5 + 0.38 * ridge, np.full_like(L, 1.0)


def ice(rgb):
    L = lum(rgb)
    cut = scratches(L, 8.0, 1.4, 0.42)
    frost = norm01(blur(L, 30))
    # Black ice (user, 2026-11-28: "cold patches not bumps really like r6 siege's black ice"; a frost grain read as snow):
    # smooth, only the cracks cut in and a faint swell. Ice is glass: its relief is the glass's surface
    h = -cut * 0.8 + frost * 0.2
    smooth = 0.93 - 0.25 * frost - 0.3 * cut
    return h, 1.2, smooth, np.zeros_like(L)


def jade(rgb):
    L = lum(rgb)
    cut = scratches(L, 6.0, 1.3, 0.35)
    swell = norm01(blur(L, 24))
    h = -cut * 0.6 + swell * 0.4
    return h, 1.0, 0.9 - 0.28 * cut, np.full_like(L, 0.05)


def marble(rgb):
    L = lum(rgb)
    # The veins cut in as seams, sharper and deeper (user, 2026-11-28: "cant really tell the depth to the seams")
    vein = smoothstep(1 - norm01(blur(L, 1.0)), 0.25, 0.85)
    h = -vein * 0.8 + norm01(blur(L, 20)) * 0.15
    return h, 1.8, 0.94 - 0.35 * vein, np.zeros_like(L)


def pearl(rgb):
    L = lum(rgb)
    h = norm01(blur(L, 8))
    return h, 0.6, np.full_like(L, 0.86), np.full_like(L, 0.25)


def plates(depth, smooth_hi, smooth_lo, metal, small=1.2, large=14.0):
    """Raised plates and frames (Red Hex, Burnt, Violet, Integer, Section 9): bright shapes up, gaps down."""
    def f(rgb):
        L = lum(rgb)
        b = norm01(band(L, small, large))
        return b, depth, smooth_lo + (smooth_hi - smooth_lo) * b, np.full_like(L, metal)
    return f


def metal_scratched(smooth, metal, depth=0.9, mottle=0.25):
    """A polished metal or gem with scratches cut in (Bronze, Ember, Ruby, Blue Chrome)."""
    def f(rgb):
        L = lum(rgb)
        cut = scratches(L, 6.0, 1.2, 0.4)
        h = -cut * 0.7 + norm01(blur(L, 18)) * mottle
        return h, depth, smooth - 0.22 * cut, np.full_like(L, metal)
    return f


def patricks(rgb):
    L = lum(rgb)
    r, g, b = rgb[..., 0], rgb[..., 1], rgb[..., 2]
    green = smoothstep(g - np.maximum(r, b), 0.03, 0.12)
    # The coins domed (raised in their middles, user 2026-11-28: "the coins in game dont look shiny or 3d at all"), their
    # stamped detail on top, polished gold
    coin = smoothstep(blur(1 - green, 3), 0.4, 0.8) * smoothstep(blur(L, 3), 0.25, 0.5)
    dome = np.sqrt(np.clip(norm01(blur(coin, 9)), 0, 1))
    h = dome * 0.75 + norm01(band(L, 1.2, 12)) * 0.35 + blur(green, 2) * 0.15
    return h, 2.6, 0.6 + 0.32 * coin, np.clip(0.3 + 0.7 * coin - 0.3 * green, 0, 1)


def mummy(rgb):
    """Bandages: each wrap rounded (raised in its middle, falling into the dark seam between wraps), the cloth's weave on
    top. (Only the seams, as before, read flat on a gun: user, 2026-11-28 "mummy camo doesnt seem 3d")"""
    L = lum(rgb)
    # The dark seams between wraps, and how far each point is from one (blurring the seam mask): wraps bulge between
    seam = smoothstep(norm01(blur(L, 30) - blur(L, 2.5), 50, 99.5), 0.35, 1.0)
    away = 1 - norm01(blur(seam, 9))
    bulge = np.sqrt(np.clip(away, 0, 1))
    weave = norm01(band(L, 0.8, 4))
    h = bulge * 0.85 + weave * 0.12 - seam * 0.25
    return norm01(h), 4.5, 0.1 + 0.12 * bulge, np.zeros_like(L)


def mesh(smooth, metal, depth=0.7):
    """A fine hex mesh over a blotchy camo (Chameleon, Ardent, Heat)."""
    def f(rgb):
        L = lum(rgb)
        b = norm01(band(L, 0.8, 5))
        return b, depth, smooth - 0.15 * (1 - b), np.full_like(L, metal)
    return f


def artofwar(rgb):
    L = lum(rgb)
    r, g, b = rgb[..., 0], rgb[..., 1], rgb[..., 2]
    ink = smoothstep(r - np.maximum(g, b), 0.12, 0.3)
    h = blur(ink, 1.5) * 0.7 + norm01(band(L, 1, 8)) * 0.2
    return h, 1.2, 0.35 + 0.45 * ink, np.zeros_like(L)


def sunshine(rgb):
    """Each hex cell domed and glossy, the black lines between them sunk (user, 2026-11-28: "make sunshine 3d")."""
    L = lum(rgb)
    line = smoothstep(0.35 - blur(L, 0.8), 0.0, 0.2)
    away = norm01(blur(1 - line, 4))
    h = np.sqrt(np.clip(away, 0, 1)) * 0.9 - line * 0.3
    return h, 2.4, 0.82 - 0.45 * line, np.full_like(L, 0.2)


def dragon(rgb):
    """Each scale bulging from its own shading (bright middle, dark edges where the next overlaps), glossy, part metal
    (user, 2026-11-28: "dragon could be 3d scales too")."""
    L = lum(rgb)
    # The broad shape only (the scales' fine grain read as speckle, not a bulge)
    body = norm01(blur(L, 7))
    edge = norm01(band(L, 3, 14))
    h = np.sqrt(np.clip(body, 0, 1)) * 0.75 + edge * 0.35
    return h, 3.0, 0.6 + 0.28 * body, np.full_like(L, 0.5)


def flat(smooth, metal=0.0):
    """No relief: only how glossy (painted camos, the animated ones)."""
    def f(rgb):
        L = lum(rgb)
        return None, 0, np.full_like(L, smooth), np.full_like(L, metal)
    return f


LOOKS = {
    "ch_etching": etching,
    "prestige_2": silver_swirl,
    "ch_ice": ice,
    # toxic_hex (Jade), prestige_3 and prestige_4: cut stones now (tools\make_diamond_camo.py writes their maps)
    "ch_marble": marble,
    "ch_pearl": pearl,
    "red_hex": plates(1.8, 0.75, 0.35, 0.8, 1.0, 10.0),
    "ch_burnt": plates(0.85, 0.62, 0.38, 0.7, 2.5, 16.0),
    "ch_violet": plates(1.3, 0.7, 0.4, 0.6),
    "ch_integer": plates(1.0, 0.65, 0.45, 0.3, 1.0, 10.0),
    "gc_woodlums": plates(0.6, 0.4, 0.28, 0.0, 1.0, 10.0),
    "blue_chrome": metal_scratched(0.93, 0.85, 0.4, 0.15),
    # Copper polished and deeper (user, 2026-11-28: "low qual and not really in depth like the blue one")
    "prestige_1": metal_scratched(0.86, 1.0, 1.2, 0.3),
    "ch_patricks": patricks,
    "ch_mummy": mummy,
    # The power-up and perk challenges' camos (2026-11-28, tools\make_power_camos.py): relief where it suits; the glass
    # ones (Ocean, Ghost, Biolum, Virus) only get a surface (the glass draws its own)
    "ch_bone": plates(1.6, 0.42, 0.25, 0.0, 1.0, 22.0),
    "ch_dragon": dragon,
    "ch_barnacle": plates(3.0, 0.5, 0.2, 0.35, 1.0, 12.0),
    "ch_115": plates(2.2, 0.7, 0.4, 0.9, 1.0, 16.0),
    "ch_ocean": flat(0.9),
    "ch_ghost": flat(0.85),
    "ch_biolum": flat(0.85),
    "ch_virus": flat(0.8),
    "ch_chameleon": mesh(0.55, 0.3),
    "ch_ardent": mesh(0.6, 0.4),
    "ch_heat": mesh(0.6, 0.4),
    "ch_artofwar": artofwar,
    # Painted camos: matte, glossy, or a touch of metal, no relief
    "ch_bliss": flat(0.72),
    "ch_lavalamp": flat(0.8),
    "ch_sunshine": sunshine,
    "ch_inferno": flat(0.45),
    "ch_lightning": flat(0.7),
    "night_sky": flat(0.85),
    "ch_solar": flat(0.75, 0.3),
    "ch_section9": flat(0.8, 0.4),
    "gc_contagious": flat(0.32),
    "gc_dante": flat(0.35),
    "gc_fear": flat(0.3),
    "gc_flectarn": flat(0.3),
    "gc_huntsman": flat(0.3),
    "gc_jungle": flat(0.3),
    "gc_mindful": flat(0.3),
    "gc_wmd": flat(0.4),
}


def shade(rgb, n, smooth, metal):
    """A quick lit look of one tile (light from the upper left, a camera straight on) for the preview sheet."""
    l = np.array([-0.5, 0.55, 0.67], np.float32)
    l /= np.linalg.norm(l)
    v = np.array([0, 0, 1], np.float32)
    hv = (l + v) / np.linalg.norm(l + v)
    ndl = np.clip((n * l).sum(-1), 0, 1)
    ndh = np.clip((n * hv).sum(-1), 0, 1)
    power = 2 ** (1 + 10 * smooth)
    spec_col = 0.04 * (1 - metal[..., None]) + rgb * metal[..., None]
    diff = rgb * (1 - 0.6 * metal[..., None])
    sp = (ndh ** power * (power + 8) / 8 * 0.25)[..., None] * spec_col
    env = spec_col * (0.25 + 0.4 * smooth[..., None])
    out = diff * (0.25 + 0.85 * ndl[..., None]) + sp + env
    return np.clip(out, 0, 1)


def main(ids):
    tiles = []
    for cid in ids:
        rgb = picture(cid)
        h, depth, smooth, metal = LOOKS[cid](rgb)
        smooth = np.clip(smooth, 0, 1)
        metal = np.clip(metal, 0, 1)
        if h is not None:
            n = normal_map(h.astype(np.float32), depth)
            Image.fromarray(((n * 0.5 + 0.5) * 255).round().clip(0, 255).astype(np.uint8)).save(os.path.join(CAMO, cid + "_n.png"))
        else:
            n = np.zeros(rgb.shape, np.float32)
            n[..., 2] = 1
            stale = os.path.join(CAMO, cid + "_n.png")
            if os.path.exists(stale):
                os.remove(stale)
        g = np.stack([smooth, metal, np.zeros_like(smooth), np.ones_like(smooth)], -1)
        Image.fromarray((g * 255).round().astype(np.uint8), "RGBA").save(os.path.join(CAMO, cid + "_g.png"))
        tiles.append((cid, rgb, shade(rgb, n, smooth, metal)))
        print(cid, "relief" if h is not None else "gloss only")
    S = 320
    cols = 4
    rows = (len(tiles) + cols - 1) // cols
    sheet = Image.new("RGB", (cols * S * 2, rows * (S + 16)), (25, 25, 25))
    dr = ImageDraw.Draw(sheet)
    for k, (cid, rgb, lit) in enumerate(tiles):
        x, y = (k % cols) * S * 2, (k // cols) * (S + 16)
        # a quarter of the tile, bigger, so the relief shows: flat picture left, lit right
        q = rgb.shape[0] // 2
        sheet.paste(Image.fromarray((rgb[:q, :q] * 255).astype(np.uint8)).resize((S, S)), (x, y + 16))
        sheet.paste(Image.fromarray((lit[:q, :q] * 255).astype(np.uint8)).resize((S, S)), (x + S, y + 16))
        dr.text((x + 3, y + 2), cid, fill=(255, 255, 0))
    os.makedirs(os.path.join(ROOT, "logs"), exist_ok=True)
    sheet.save(os.path.join(ROOT, "logs", "camo_surface.png"))


if __name__ == "__main__":
    main(sys.argv[1:] or list(LOOKS))
