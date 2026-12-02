"""
Cut-stone camos (user, 2026-11-28): Diamond ("bling diamond camo ... would need to be faceted too and crystaline and
reflective ... the camo itself not surrounded in crystal but it is the crystal"), then the gold and red prestige camos and
Jade ("turn the gold and red prestige camos into 3d ones too where they are like crystaline reflective and modelled and
nice looking like actual gems rather than flat same with jade"). Each is the BO3 pack's picture made into a cut stone.
Not glass (the glass pass draws the gun smooth): a solid surface whose every facet leans its own way, so each one catches
the light on its own as the gun turns, near-mirror smooth, part metal (the reflection takes the facet's colour).

How: a geometric cut (the picture's own colour patches came out as blobs, not cuts): the tile is a grid of squares, each
split corner to corner into four triangles (45-degree lines), half of them joined across an edge into diamonds. Every
facet leans out from its square's middle (a low pyramid, as a cut stone's crown) plus its own random turn of up to 70
degrees (rows of the same pyramid read as studs), in the normal map, softened a pixel or two at the edges. The grid
divides the tile, so it still repeats. The picture: each facet's mean colour of the pack's picture (fine dots blurred
away) mixed with the original, richer.

Also Dr. K's Prototype's facets (its glass, user 2026-11-28: "not much of a crystal look on the gun skin"): a facet map
only (prestige_5_n.png); the glass pass uses a camo's relief for its surface and bends the picture under each facet.

Writes (each stone): its tile, card (swatch), spec, and data/lab/camo/<id>_n.png (facets) + _g.png (r smoothness,
g metalness); logs/<id>_facets.png. make_pack_camos.py writes the plain versions of prestige 3 / 4 and toxic_hex first:
run this after it. make_camo_surface.py leaves these ids alone.
Run: C:\\Git\\.venv\\Scripts\\python.exe -I tools\\make_diamond_camo.py
"""
import importlib.util
import os

import numpy as np
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
spec = importlib.util.spec_from_file_location('pack', os.path.join(HERE, 'make_pack_camos.py'))
pack = importlib.util.module_from_spec(spec)
spec.loader.exec_module(pack)

CELL = 128           # a square of the cut (px on the 1024 tile): 8 across
JOIN = 0.5           # how often a triangle joins its neighbour into a diamond

# id, the pack's picture, where its tile / card / spec go (None: no card), metal, saturation, gamma, seed, facet shading
STONES = [
    ('ch_diamond', r'Gems n Rocks\Bling_Diamond.png', pack.CAMO, 'ch_diamond', 'ch_diamond_card', 'ch_diamond_s', 0.35, 1.35, 0.75, 4242, 0.0),
    # Prestige III (Ember, the gold one): a warm gold stone, more metal (gold's reflection is its own colour)
    ('prestige_3', r'Gems n Rocks\Ember2.png', pack.PRESTIGE, 'camo_p3', None, 'camo_p3_s', 0.6, 1.2, 0.85, 4303, 0.28),
    # Prestige IV (Ruby)
    ('prestige_4', r'Gems n Rocks\Ruby.png', pack.PRESTIGE, 'camo_p4', None, 'camo_p4_s', 0.45, 1.25, 0.85, 4404, 0.3),
    # Mastery 10 (Jade): a polished cut stone, little metal
    ('toxic_hex', r'Gems n Rocks\BO3_jade.png', pack.CAMO, 'toxic_hex', 'toxic_hex_card', 'toxic_hex_s', 0.2, 1.15, 0.9, 4510, 0.28),
]


def blur(img, sigma):
    """Gaussian blur through the FFT, wrapping at the edges (a repeating camo). img: H x W [x C]."""
    H, W = img.shape[:2]
    fy = np.fft.fftfreq(H)[:, None]
    fx = np.fft.fftfreq(W)[None, :]
    g = np.exp(-2 * (np.pi ** 2) * (sigma ** 2) * (fx ** 2 + fy ** 2))
    if img.ndim == 2:
        return np.real(np.fft.ifft2(np.fft.fft2(img) * g))
    return np.stack([np.real(np.fft.ifft2(np.fft.fft2(img[..., c]) * g)) for c in range(img.shape[2])], -1)


def cut(rng, size):
    """The facets: a facet id per pixel, each facet's normal, how many."""
    cells = size // CELL
    yy, xx = np.mgrid[0:size, 0:size]
    cy, cx = yy // CELL, xx // CELL
    u = (xx % CELL + 0.5) / CELL - 0.5
    v = (yy % CELL + 0.5) / CELL - 0.5
    # Squares of CELL px, four triangles each (0 top, 1 right, 2 bottom, 3 left)
    tri = np.where(np.abs(v) >= np.abs(u), np.where(v < 0, 0, 2), np.where(u > 0, 1, 3))
    raw = (cy * cells + cx) * 4 + tri
    # Some triangles joined with the one across their square's edge (a diamond over two squares): union-find
    parent = np.arange(cells * cells * 4)

    def find(a):
        while parent[a] != a:
            parent[a] = parent[parent[a]]
            a = parent[a]
        return a

    for y in range(cells):
        for x in range(cells):
            here = (y * cells + x) * 4
            right = (y * cells + (x + 1) % cells) * 4
            below = (((y + 1) % cells) * cells + x) * 4
            if rng.random() < JOIN:
                parent[find(here + 1)] = find(right + 3)
            if rng.random() < JOIN:
                parent[find(here + 2)] = find(below + 0)
    roots = np.array([find(i) for i in range(len(parent))])
    _, facet = np.unique(roots, return_inverse=True)
    n = facet.max() + 1
    big = facet[raw]
    # Each facet's lean: out from its square's middle (a joined pair: across their shared edge), 14-26 degrees, plus its
    # own random turn
    out_dir = np.array([[0, -1], [1, 0], [0, 1], [-1, 0]], np.float64)     # triangle -> outward (x, y in the picture)
    first = np.zeros(n, np.int64)
    first[facet[::-1]] = np.arange(len(facet))[::-1]                        # one triangle of each facet
    d = out_dir[first % 4]
    a = np.arctan2(d[:, 1], d[:, 0]) + np.radians(rng.uniform(-70, 70, n))
    tilt = np.radians(rng.uniform(14, 26, n))
    # The picture's y runs down, a normal map's up
    fn = np.stack([np.sin(tilt) * np.cos(a), -np.sin(tilt) * np.sin(a), np.cos(tilt)], -1)
    return big, fn, n


def normal_map(big, fn):
    nrm = blur(fn[big], 1.2)                                       # cut edges, not jaggies
    return nrm / np.linalg.norm(nrm, axis=-1, keepdims=True)


def save_normal(path, nrm):
    Image.fromarray(((nrm * 0.5 + 0.5) * 255).round().clip(0, 255).astype(np.uint8)).save(path)


def stone(cid, src, folder, tile, card_name, spec_name, metal, sat, gamma, seed, shade=0.0):
    rng = np.random.default_rng(seed)
    rgb = pack.load(src) / 255.0                                   # 1024 x 1024
    size = rgb.shape[0]
    smooth = np.clip(blur(rgb, 4.0), 0, 1)                         # fine dots gone
    big, fn, n = cut(rng, size)
    nrm = normal_map(big, fn)

    # The picture: each facet's mean colour, some of the original's sparkle, richer
    means = np.stack([np.bincount(big.ravel(), weights=smooth[..., c].ravel(), minlength=n) for c in range(3)], -1)
    means /= np.maximum(1, np.bincount(big.ravel(), minlength=n))[:, None]
    albedo = means[big] * 0.6 + blur(rgb, 1.0) * 0.4
    grey = albedo.mean(-1, keepdims=True)
    albedo = np.clip(grey + (albedo - grey) * sat, 0, 1) ** gamma
    # A stone whose picture is near one colour (Ember, Ruby, Jade): each facet a little lighter or darker as well, as light
    # does in a cut gem (their own random draw: Diamond's maps stay as they were)
    if shade > 0:
        k = np.random.default_rng(seed + 1).uniform(1 - shade, 1 + shade, n)
        albedo = np.clip(albedo * blur(k[big], 1.2)[..., None], 0, 1)

    # Surface: near-mirror on the faces, a little rougher right at the cut edges
    edge = np.linalg.norm(blur(fn[big], 1.2) - fn[big], axis=-1)
    edge = np.clip(edge / max(1e-6, np.percentile(edge, 98)), 0, 1)
    smoothness = 0.95 - 0.15 * edge
    metalness = np.full_like(smoothness, metal)

    pack.save_rgb(os.path.join(folder, tile + '.png'), albedo * 255)
    if card_name:
        card = np.asarray(Image.fromarray((albedo * 255).astype(np.uint8)).resize((512, 512), Image.LANCZOS)).astype(np.float64)
        pack.save_rgb(os.path.join(folder, card_name + '.png'), pack.card(card))
    pack.save_grey(os.path.join(folder, spec_name + '.png'), pack.spec_from(albedo * 255, 0.6, floor=0.5))
    out = os.path.join(pack.CAMO, cid)
    save_normal(out + '_n.png', nrm)
    g = np.stack([smoothness, metalness, np.zeros_like(metalness), np.ones_like(metalness)], -1)
    Image.fromarray((g * 255).round().astype(np.uint8), 'RGBA').save(out + '_g.png')

    # The facets in false colour, to check the split
    pal = rng.uniform(0.2, 1, (n, 3))
    logs = os.path.join(HERE, '..', 'logs')
    os.makedirs(logs, exist_ok=True)
    Image.fromarray((pal[big] * 255).astype(np.uint8)).resize((512, 512), Image.NEAREST).save(os.path.join(logs, cid + '_facets.png'))
    print(f'{cid}: {n} facets, wrote {tile}, {cid}_n, {cid}_g')


def main():
    for s in STONES:
        stone(*s)
    # Dr. K's Prototype's glass: the facets only
    big, fn, n = cut(np.random.default_rng(4505), 1024)
    save_normal(os.path.join(pack.CAMO, 'prestige_5_n.png'), normal_map(big, fn))
    print(f'prestige_5: {n} facets (glass relief)')


if __name__ == '__main__':
    main()
