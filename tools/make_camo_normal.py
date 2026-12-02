# height (a grey picture) -> tangent-space normal map (RGB), tiling-safe (wrap at the edges)
import sys
import numpy as np
from PIL import Image
src, out, strength = sys.argv[1], sys.argv[2], float(sys.argv[3])
h = np.asarray(Image.open(src).convert("L"), dtype=np.float32) / 255.0
# soften so the engraving reads as rounded relief, not single-pixel noise
k = np.array([1, 4, 6, 4, 1], dtype=np.float32); k /= k.sum()
for ax in (0, 1):
    h = sum(np.roll(h, i - 2, axis=ax) * k[i] for i in range(5))
dx = (np.roll(h, -1, 1) - np.roll(h, 1, 1)) * 0.5 * strength
dy = (np.roll(h, -1, 0) - np.roll(h, 1, 0)) * 0.5 * strength
n = np.stack([-dx, dy, np.ones_like(h)], -1)
n /= np.linalg.norm(n, axis=-1, keepdims=True)
Image.fromarray(((n * 0.5 + 0.5) * 255).clip(0, 255).astype(np.uint8)).save(out)
print(out, h.shape)
