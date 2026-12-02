"""make_lab_sign.py <out.png> (data\decals\chalk_drk_lab.png): "DR. K's LAB" as gritty chalk on transparent (Dr. K's Lab back wall decal)."""
import sys
import numpy as np
from PIL import Image, ImageDraw, ImageFont, ImageFilter

out = sys.argv[1]
W, H = 2000, 440
rng = np.random.default_rng(115)
font = ImageFont.truetype(r"C:\Windows\Fonts\Inkfree.ttf", 240)
text = "DR. K's LAB"
ascent, descent = font.getmetrics()

# Each letter drawn on its own at its place on the line (the full stop low, the apostrophe high), jittered and tilted
# a little: a hand on a wall, not type
mask = Image.new("L", (W, H), 0)
x = 40
for ch in text:
    if ch == " ":
        x += 60
        continue
    box = font.getbbox(ch)
    cw = box[2] - box[0]
    tile = Image.new("L", (cw + 80, ascent + descent + 80), 0)
    ImageDraw.Draw(tile).text((40 - box[0], 40), ch, font=font, fill=255, stroke_width=4, stroke_fill=255)
    tile = tile.rotate(rng.uniform(-6, 6), resample=Image.BICUBIC, center=(tile.size[0] / 2, 40 + ascent * 0.6))
    y = 20 + int(rng.uniform(-10, 10))
    mask.paste(255, (x - 40, y), tile)
    x += cw + int(rng.uniform(6, 18))

a = np.asarray(mask).astype(np.float32) / 255.0


def smooth_noise(cells_y, cells_x, method):
    n = rng.random((cells_y, cells_x)).astype(np.float32)
    return np.asarray(Image.fromarray((n * 255).astype(np.uint8)).resize((W, H), method)).astype(np.float32) / 255.0


# Ragged edges: the stroke's rim eaten into by fine noise
fine = rng.random((H, W)).astype(np.float32)
edge = (a > 0.02) & (a < 0.98)
a = np.where(edge, np.clip(a - fine * 0.6, 0, 1), a)

# Chalk dragged over rough concrete: long streaks along the strokes, chunky dropouts, a few fine specks, patchy pressure
streak = smooth_noise(H // 2 + 1, W // 45 + 1, Image.BILINEAR)
holes = smooth_noise(H // 3 + 1, W // 3 + 1, Image.BICUBIC)
blot = smooth_noise(H // 45 + 1, W // 45 + 1, Image.BICUBIC)
grain = 0.3 + 0.8 * streak
grain *= np.clip((holes - 0.12) / 0.18, 0.08, 1.0)
grain *= np.where(fine < 0.1, 0.3, 1.0)
grain *= 0.65 + 0.5 * blot
a = np.clip(a * grain, 0, 1)

# Chalk dust round the letters, faint
dust = np.asarray(mask.filter(ImageFilter.GaussianBlur(12))).astype(np.float32) / 255.0
a = np.maximum(a, dust * 0.1 * (0.5 + 0.5 * blot))

# Off-white, a touch warm, varying with the grain
rgb = np.stack([0.92 + 0.06 * streak, 0.91 + 0.06 * streak, 0.87 + 0.06 * streak], axis=-1)
img = (np.clip(np.concatenate([rgb, a[..., None]], axis=-1), 0, 1) * 255).astype(np.uint8)
im = Image.fromarray(img, "RGBA")
bbox = im.getchannel("A").point(lambda v: 255 if v > 8 else 0).getbbox()
if bbox:
    pad = 24
    im = im.crop((max(0, bbox[0] - pad), max(0, bbox[1] - pad), min(W, bbox[2] + pad), min(H, bbox[3] + pad)))
im.save(out)
print(out, im.size)
