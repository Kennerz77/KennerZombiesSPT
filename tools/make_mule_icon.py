"""The Mule Kick HUD icon: a kicking mule silhouette, white on transparent with a soft dark edge, made from the user's
picture (tools/mule_icon_source.png, black donkey on white, 2026-11-30). Only the dark pixels are the mule (the pale
reflection under it is left out); cropped to it, fitted into 128 x 128 and smoothed.

    python -I tools/make_mule_icon.py [source.png] data/hud/zm_mule_icon.png
"""
import os
import sys
from PIL import Image, ImageFilter

W = H = 128
PAD = 6          # px of room round the mule (the soft edge needs it)
DARK = 110       # a pixel darker than this is the mule

args = sys.argv[1:]
src = args[0] if len(args) > 1 else os.path.join(os.path.dirname(os.path.abspath(__file__)), "mule_icon_source.png")
dst = args[-1]

grey = Image.open(src).convert("L")
# Dark = 255; the soft ramp from DARK-40 to DARK keeps the picture's own anti-aliased edge
mask = grey.point(lambda v: 255 if v < DARK - 40 else 0 if v >= DARK else int((DARK - v) * 255 / 40))
box = mask.getbbox()
if box is None:
    sys.exit("no dark silhouette found in " + src)
mask = mask.crop(box)
# Fit into the square, keeping its shape, then centre it
k = min((W - 2 * PAD) / mask.width, (H - 2 * PAD) / mask.height)
size = (max(1, round(mask.width * k)), max(1, round(mask.height * k)))
small = mask.resize(size, Image.LANCZOS)
fit = Image.new("L", (W, H), 0)
fit.paste(small, ((W - size[0]) // 2, (H - size[1]) // 2))

out = Image.new("RGBA", (W, H), (0, 0, 0, 0))
shadow = fit.filter(ImageFilter.GaussianBlur(3)).point(lambda v: min(255, int(v * 1.4)))
out.paste((0, 0, 0, 170), (0, 0), shadow)
out.paste((255, 255, 255, 255), (0, 0), fit)
out.save(dst)
print("saved", dst, "from", src, "silhouette", box, "->", size)
