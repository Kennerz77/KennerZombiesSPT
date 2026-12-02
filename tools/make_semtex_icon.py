"""The Semtex's HUD icon (data/hud/zm_semtex_icon.png): the sticky-grenade icon (ww_grenade.png, BO3's hud_icon_sticky_grenade,
now Widow's Wine's) with its horizontal split filled in, so it shows one cross instead of two (user, 2026-11-30).
   python make_semtex_icon.py <ww_grenade.png> <out.png>"""
import sys
import numpy as np
from PIL import Image

src, out = sys.argv[1], sys.argv[2]
a = np.asarray(Image.open(src).convert("RGBA")).copy()
h, w, _ = a.shape
al = a[..., 3]
cy = h // 2
# The horizontal gap: the rows near the middle that are see-through across most of the width
gap = [y for y in range(cy - h // 8, cy + h // 8) if (al[y, w // 8: 7 * w // 8] < 40).mean() > 0.5]
rows = list(range(min(gap) - 1, max(gap) + 2)) if gap else []
for y in rows:
    above, below = min(rows) - 1, max(rows) + 1  # solid rows either side of the (widened) gap
    for x in range(w):
        # Inside the hexagon (solid above and below this column): filled from the pixel above
        if a[above, x, 3] > 100 and a[below, x, 3] > 100:
            a[y, x] = a[above, x]
Image.fromarray(a).resize((128, 128), Image.LANCZOS).save(out)
print("saved", out, "filled rows", rows)
