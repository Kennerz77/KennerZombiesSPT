"""
The glass camos' maps (user, 2026-11-28: "the origins camo, storm, dr ks prototype, solar, vines should all look like they
are within a crystaline gun or glass"; "storm ... dr ks prototype but grey with blue lightning ... the lightning should
surge across in their own arcs rather than an all at once flash ... a raging cloud with lightning in"). Pack-a-Punch's
projector draws them in its glass mode (pap_projected_camo.shader): the picture sits under a clear surface, two layers at
different depths drifting against each other, a glow inside, and lightning that runs along each bolt.

  data/lab/camo/gc_storm.png          Storm's storm clouds (grey, tiling)
  data/lab/camo/gc_storm_bolt.png     Storm's lightning: r how bright, g how far along its bolt (0 at the start),
                                      b the bolt's own timing (each bolt surges at its own moment). Loaded linear.
  data/lab/camo/drk_glass.png         Dr. K's Prototype's body: the Origins crystal in purple, deep
  data/lab/camo/drk_glass_glow.png    its glow (the Origins glow pattern, purple)
  data/lab/camo/drk_glass_bolt.png    its lightning (as Storm's, another set of bolts)
  data/lab/camo/vines_glass.png       Vines' body: the Origins crystal in green, deep
  data/lab/camo/(cards)               the menu swatches: <id>_card.png

  python -I tools\\make_glass_camos.py
"""
import colorsys
import os

import numpy as np
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
CAMO = os.path.join(HERE, '..', 'data', 'lab', 'camo')
PAP = r'E:\Git\3_Working\PaPHideoutModule\UnityAssets\PaP\Camo'
PAPJUNGLE = (r'E:\Git\2_References\Codz\bo3_camos\BO3CamoPack\BepInEx\plugins\7Bpencil.WeaponCamoAndStickers\textures\camos'
             r'\Nkstuf\Random\BO3_papjungle.png')
N = 1024


def periodic_noise(rng, n, scale):
    """Tiling noise: white noise low-passed in the frequency domain (wraps at the edges)."""
    w = rng.standard_normal((n, n))
    f = np.fft.fft2(w)
    fy = np.fft.fftfreq(n)[:, None]
    fx = np.fft.fftfreq(n)[None, :]
    r = np.sqrt(fx ** 2 + fy ** 2) * n / scale
    f *= np.exp(-(r ** 2))
    out = np.real(np.fft.ifft2(f))
    return (out - out.mean()) / (out.std() + 1e-9)


def sample_wrap(img, x, y):
    """Bilinear sample of a tiling image at float pixel coordinates."""
    n = img.shape[0]
    x0 = np.floor(x).astype(int)
    y0 = np.floor(y).astype(int)
    fx, fy = x - x0, y - y0
    x0 %= n
    y0 %= n
    x1, y1 = (x0 + 1) % n, (y0 + 1) % n
    return (img[y0, x0] * (1 - fx) * (1 - fy) + img[y0, x1] * fx * (1 - fy)
            + img[y1, x0] * (1 - fx) * fy + img[y1, x1] * fx * fy)


def storm_clouds(rng):
    """Storm clouds: soft billowing masses (several octaves, gently warped so they swirl), dark gaps between them,
    lit edges; a cold blue-grey. (A stronger warp read as wormy marble, not cloud.)"""
    # The big shapes swirl (warped); the billows' fine detail goes on after, unwarped (warping it drew streaks)
    big = sum(periodic_noise(rng, N, s) * a for s, a in [(3, 1.0), (6, 0.6), (12, 0.35)])
    warp_x = periodic_noise(rng, N, 4) * 40
    warp_y = periodic_noise(rng, N, 4) * 40
    yy, xx = np.mgrid[0:N, 0:N].astype(np.float64)
    v = sample_wrap(big, xx + warp_x, yy + warp_y)
    fine = sum(periodic_noise(rng, N, s) * a for s, a in [(24, 0.22), (48, 0.12), (96, 0.06), (192, 0.03)])
    # Billows: the fine detail as rounded bumps (its absolute value inverted), stronger on the cloud than in the gaps
    v = (v - v.mean()) / v.std()
    bumps = 1 - np.abs(fine) * 2.2
    v = v + bumps * 0.35
    v = (v - v.min()) / (v.max() - v.min())
    # Cloud masses: soft shoulders, dark gaps
    v = np.clip((v - 0.32) / 0.45, 0, 1)
    v = v * v * (3 - 2 * v)
    # Lit tops: the cloud's slope towards the light (up and left), smoothed
    slope = (v - np.roll(v, 6, axis=0)) + (v - np.roll(v, 6, axis=1))
    lit = np.clip(slope * 2.5, 0, 1)
    # Mostly greys, the brightest tops a light grey, not white (user, 2026-11-28: "more greys on storm camo"; in a match
    # the old 0.09 + 0.52v + 0.16 lit read as a white gun)
    grey = 0.12 + 0.36 * v + 0.1 * lit + 0.06 * np.clip(bumps, 0, 1)
    # Darker storm cells rolling through (user, 2026-11-28: "a few more darker clouds in the storm camo"): heavy, slate
    # masses over about a third of the picture, soft edged. Their own seed, so the other camos' maps stay the same
    drng = np.random.default_rng(1151)
    dark = sum(periodic_noise(drng, N, s) * a for s, a in [(4, 1.0), (8, 0.5), (16, 0.25)])
    dark = sample_wrap(dark, xx + warp_y * 0.7, yy + warp_x * 0.7)
    dark = (dark - dark.mean()) / dark.std()
    # Their own billows, which also fray their edges (a plain mask read as flat painted blobs)
    # (smooth puffs: ridged noise here drew worms)
    puff = sum(periodic_noise(drng, N, s) * a for s, a in [(10, 1.0), (20, 0.5), (40, 0.22)])
    puff = (puff - puff.mean()) / puff.std()
    dark = dark + puff * 0.45
    dark = np.clip((dark - 0.3) / 1.3, 0, 1)
    dark = dark * dark * (3 - 2 * dark)
    tone = 0.06 + 0.07 * np.clip(puff * 0.5 + 0.5, 0, 1) + 0.12 * np.clip(grey - 0.3, 0, 1) + 0.07 * np.clip(bumps, 0, 1)
    grey = grey * (1 - 0.85 * dark) + tone * 0.85 * dark
    rgb = np.stack([grey * 0.92, grey * 0.97, grey * 1.07], -1)
    # The dark cells a touch colder (slate blue), as a storm's underside
    rgb = rgb * (1 - 0.25 * dark[..., None]) + dark[..., None] * 0.25 * np.stack([grey * 0.8, grey * 0.9, grey * 1.15], -1)
    return np.clip(rgb, 0, 1)


def bolt_path(rng, start, angle, length, rough):
    """A jagged bolt: points from start, heading roughly at angle, by midpoint displacement."""
    end = start + np.array([np.cos(angle), np.sin(angle)]) * length
    pts = [start, end]
    disp = length * rough
    for _ in range(7):
        new = [pts[0]]
        for a, b in zip(pts[:-1], pts[1:]):
            mid = (a + b) / 2
            d = b - a
            normal = np.array([-d[1], d[0]]) / (np.linalg.norm(d) + 1e-9)
            new += [mid + normal * rng.uniform(-disp, disp), b]
        pts = new
        disp *= 0.55
    return np.array(pts)


def bolts_map(rng, count):
    """r: brightness (a hot core and a soft halo), g: how far along its bolt, b: the bolt's timing. Tiles."""
    r = np.zeros((N, N))
    g = np.zeros((N, N))
    b = np.zeros((N, N))
    rad = 7
    oy, ox = np.mgrid[-rad:rad + 1, -rad:rad + 1]
    dist = np.sqrt(ox ** 2 + oy ** 2)

    def stamp(path, p_from, p_to, phase, width):
        seg = np.diff(path, axis=0)
        lens = np.linalg.norm(seg, axis=1)
        total = lens.sum()
        along = 0.0
        for (a, d, l) in zip(path[:-1], seg, lens):
            steps = max(1, int(l * 2))
            for k in range(steps):
                t = (along + l * k / steps) / total
                pt = a + d * k / steps
                cx, cy = int(round(pt[0])), int(round(pt[1]))
                xs = (cx + ox) % N
                ys = (cy + oy) % N
                core = np.clip(1.6 - dist / width, 0, 1)
                halo = np.exp(-dist / (2.2 * width)) * 0.55
                val = np.maximum(core, halo)
                cur = r[ys, xs]
                take = val > cur
                r[ys, xs] = np.where(take, val, cur)
                g[ys, xs] = np.where(take, p_from + (p_to - p_from) * t, g[ys, xs])
                b[ys, xs] = np.where(take, phase, b[ys, xs])
            along += l

    for i in range(count):
        phase = (i + rng.uniform(0.1, 0.9)) / count
        start = rng.uniform(0, N, 2)
        angle = rng.uniform(0, 2 * np.pi)
        length = rng.uniform(260, 560)
        main = bolt_path(rng, start, angle, length, 0.16)
        stamp(main, 0.0, 1.0, phase, 1.4)
        # Forks off the main bolt: they light as the surge passes their root
        for _ in range(rng.integers(2, 5)):
            j = rng.integers(len(main) // 6, len(main) * 3 // 4)
            fork_at = j / (len(main) - 1)
            fork = bolt_path(rng, main[j], angle + rng.choice([-1, 1]) * rng.uniform(0.4, 1.1), length * rng.uniform(0.2, 0.45), 0.22)
            stamp(fork, fork_at, min(1.0, fork_at + 0.45), phase, 0.9)
    return np.clip(spread_timing(np.stack([r, g, b], -1)), 0, 1)


def spread_timing(m, steps=200):
    """The timing (b) and progress (g) carried out past each bolt's edge into the empty map, nearest bolt first. The
    texture is filtered and mipmapped: at a bolt's soft edge (and on a far, small gun) its timing was blended with the
    empty map's 0 and those pixels fired at other moments, so every bolt's outline showed all the time (user, 2026-11-28:
    "i can see the outlines of where they will happen"). Brightness (r) is untouched."""
    r, g, b = m[..., 0], m[..., 1].copy(), m[..., 2].copy()
    have = r > 0.002
    for _ in range(steps):
        if have.all():
            break
        ng, nb, nh = g.copy(), b.copy(), have.copy()
        for dy, dx in ((0, 1), (0, -1), (1, 0), (-1, 0), (1, 1), (1, -1), (-1, 1), (-1, -1)):
            sh = np.roll(np.roll(have, dy, 0), dx, 1)
            take = sh & ~nh
            ng[take] = np.roll(np.roll(g, dy, 0), dx, 1)[take]
            nb[take] = np.roll(np.roll(b, dy, 0), dx, 1)[take]
            nh |= take
        g, b, have = ng, nb, nh
    return np.stack([r, g, b], -1)


def hue_to(rgb, hue_deg, sat_scale=1.0, val_scale=1.0):
    out = np.empty_like(rgb)
    flat = rgb.reshape(-1, 3)
    o = out.reshape(-1, 3)
    h = hue_deg / 360.0
    # Vectorised HSV: keep each pixel's saturation and value, set its hue
    mx = flat.max(1)
    mn = flat.min(1)
    s = np.where(mx > 1e-6, (mx - mn) / np.maximum(mx, 1e-6), 0) * sat_scale
    v = mx * val_scale
    r, g, b = colorsys.hsv_to_rgb(h, 1.0, 1.0)
    full = np.array([r, g, b])
    o[:] = (v[:, None] * (1 - s[:, None] + s[:, None] * full[None, :]))
    return np.clip(out, 0, 1)


def load(path, size=N):
    return np.asarray(Image.open(path).convert('RGB').resize((size, size), Image.LANCZOS)).astype(np.float64) / 255


def save(name, rgb, linear_data=False):
    Image.fromarray((np.clip(rgb, 0, 1) * 255 + 0.5).astype(np.uint8), 'RGB').save(os.path.join(CAMO, name))
    print('wrote', name, '(data)' if linear_data else '')


def nebula(rng):
    """Dr. K's Prototype's inside (user, 2026-11-28: "purple with blueish blackish purplish pinkish nebula clouds floating
    around"): deep blue-black space, purple cloud masses, pink where they're thickest, scattered stars. Returns the body
    and its glow (the brightest cloud cores, pink-purple)."""
    yy, xx = np.mgrid[0:N, 0:N].astype(np.float64)

    def clouds(scales, warp):
        v = sum(periodic_noise(rng, N, sc) * a for sc, a in scales)
        wx = periodic_noise(rng, N, 4) * warp
        wy = periodic_noise(rng, N, 4) * warp
        v = sample_wrap(v, xx + wx, yy + wy)
        return (v - v.min()) / (v.max() - v.min())

    big = clouds([(3, 1.0), (6, 0.55), (12, 0.3), (24, 0.15), (48, 0.07)], 45)
    second = clouds([(4, 1.0), (9, 0.5), (18, 0.25), (36, 0.12)], 30)
    dust = np.clip((big - 0.22) / 0.6, 0, 1) ** 1.2
    core = np.clip((big - 0.58) / 0.32, 0, 1) ** 1.4
    blue = np.clip((second - 0.3) / 0.55, 0, 1) ** 1.2
    space = np.array([0.02, 0.015, 0.05])
    purple = np.array([0.42, 0.12, 0.62])
    pink = np.array([0.95, 0.3, 0.7])
    deep_blue = np.array([0.1, 0.16, 0.55])
    rgb = space + dust[..., None] * purple + core[..., None] * pink * 0.8 + blue[..., None] * (1 - 0.6 * dust[..., None]) * deep_blue * 0.9
    # Stars: specks, a few brighter
    st = rng.random((N, N))
    stars = (st > 0.9993).astype(np.float64) + (st > 0.99985).astype(np.float64)
    stars = np.maximum(stars, np.roll(stars, 1, 0) * 0.4)
    rgb = np.clip(rgb * 1.25 + stars[..., None] * np.array([0.9, 0.85, 1.0]) * 0.8, 0, 1)
    glow = np.clip(core[..., None] * np.array([1.0, 0.35, 0.85]) + dust[..., None] * np.array([0.35, 0.08, 0.5]) * 0.4, 0, 1)
    return rgb, glow


def flares_map(rng, count):
    """Solar flares (user, 2026-11-28: "solar bursts moving ... like an actual solar flare"): looping prominences in the
    lightning maps' form (r brightness, g how far along the loop from one foot, b its timing), each erupting along its arc."""
    r = np.zeros((N, N))
    g = np.zeros((N, N))
    b = np.zeros((N, N))
    rad = 9
    oy, ox = np.mgrid[-rad:rad + 1, -rad:rad + 1]
    dist = np.sqrt(ox ** 2 + oy ** 2)
    for i in range(count):
        phase = (i + rng.uniform(0.1, 0.9)) / count
        c = rng.uniform(0, N, 2)
        radius = rng.uniform(45, 140)
        tilt = rng.uniform(0, 2 * np.pi)
        span = rng.uniform(0.7, 1.0) * np.pi
        width = rng.uniform(2.0, 3.6)
        steps = int(radius * span * 2)
        wob = rng.uniform(0, 10)
        for k in range(steps):
            t = k / max(1, steps - 1)
            a = tilt + span * t
            rr = radius * (1 + 0.08 * np.sin(t * 9 + wob))
            pt = c + np.array([np.cos(a), np.sin(a)]) * rr
            cx, cy = int(round(pt[0])), int(round(pt[1]))
            xs = (cx + ox) % N
            ys = (cy + oy) % N
            # Thicker in the middle of the arc, a soft glow round it
            wv = width * (0.6 + 0.6 * np.sin(np.pi * t))
            core = np.clip(1.5 - dist / wv, 0, 1)
            halo = np.exp(-dist / (2.6 * wv)) * 0.6
            val = np.maximum(core, halo)
            cur = r[ys, xs]
            take = val > cur
            r[ys, xs] = np.where(take, val, cur)
            g[ys, xs] = np.where(take, t, g[ys, xs])
            b[ys, xs] = np.where(take, phase, b[ys, xs])
    return np.clip(spread_timing(np.stack([r, g, b], -1)), 0, 1)


def card(rgb, glow=None, bolts=None, bolt_rgb=(0.6, 0.8, 1.0)):
    """The menu swatch: the body, its glow and every bolt lit at once, darkened round the edge."""
    out = rgb.copy()
    if glow is not None:
        out = np.clip(out + glow * 0.8, 0, 1)
    if bolts is not None:
        out = np.clip(out + bolts[..., :1] * np.array(bolt_rgb) * 1.2, 0, 1)
    small = np.asarray(Image.fromarray((out * 255).astype(np.uint8)).resize((512, 512), Image.LANCZOS)).astype(np.float64) / 255
    yy, xx = np.mgrid[0:512, 0:512]
    d = np.sqrt(((xx - 256) / 256) ** 2 + ((yy - 256) / 256) ** 2)
    return small * np.clip(1.15 - d * 0.55, 0.35, 1)[..., None]


def main():
    rng = np.random.default_rng(1150)
    # ---- Storm: grey storm clouds, blue lightning
    clouds = storm_clouds(rng)
    save('gc_storm.png', clouds)
    bolts = bolts_map(rng, 9)
    save('gc_storm_bolt.png', bolts, True)
    save('gc_storm_card.png', card(clouds, None, bolts, (0.45, 0.7, 1.0)))

    # ---- Dr. K's Prototype: a nebula (blue-black space, purple and pink clouds, stars), pink-purple lightning
    crystal = load(os.path.join(PAP, 'origins_crystal_c.png'))
    drk, drk_glow = nebula(rng)
    save('drk_glass.png', drk)
    save('drk_glass_glow.png', drk_glow)
    drk_bolts = bolts_map(rng, 8)
    save('drk_glass_bolt.png', drk_bolts, True)
    save('drk_glass_card.png', card(drk, drk_glow * 0.5, drk_bolts, (1.0, 0.45, 0.95)))

    # ---- Solar: its flares (the picture itself stays ch_solar.png)
    save('ch_solar_flare.png', flares_map(rng, 14), True)

    # ---- Vines: BO3's own Pack-a-Punch jungle picture (user, 2026-11-28: "our pap jungle camo which is called vines is
    # different to the image": the camo pack's BO3_papjungle.png), under glass; its brightest fibres glow (drifting up)
    jungle = load(PAPJUNGLE)
    save('vines_glass.png', jungle)
    lum = jungle.mean(-1)
    # The fibres brighter than most of the picture (its own range: a fixed threshold caught almost nothing)
    lo, hi = np.percentile(lum, 70), np.percentile(lum, 99.7)
    fibres = np.clip((lum - lo) / max(hi - lo, 1e-3), 0, 1) ** 1.3
    vines_glow = np.clip(jungle * fibres[..., None] * 1.4, 0, 1)
    save('vines_glow.png', vines_glow)
    save('ch_papjungle.png', jungle)
    save('ch_papjungle_card.png', card(jungle, vines_glow * 0.5))


if __name__ == '__main__':
    main()
