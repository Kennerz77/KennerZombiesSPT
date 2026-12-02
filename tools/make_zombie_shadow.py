"""
A zombie's shadow for Dr. K's Lab (user, 2026-11-26: "a chance for a zombie to stumble by"): a hunched shambler, arms
reaching forward, in four walk frames, black on transparent, soft edged (a shadow thrown on the wall by a light
behind it). Facing right; the lab flips it for the other way.
-> data/lab/zombie_shadow_0..3.png
Run: C:\\Git\\.venv\\Scripts\\python.exe -I tools\\make_zombie_shadow.py
"""
import math
import os

from PIL import Image, ImageDraw, ImageFilter

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, '..', 'data', 'lab')
W, H = 512, 1024
S = 4  # drawn big, shrunk smooth


def limb(d, a, b, width):
    d.line([a, b], fill=255, width=int(width))
    r = width / 2
    for (x, y) in (a, b):
        d.ellipse([x - r, y - r, x + r, y + r], fill=255)


def frame(phase):
    img = Image.new('L', (W * S, H * S), 0)
    d = ImageDraw.Draw(img)

    def P(x, y):
        return (x * S, y * S)

    sw = math.sin(phase * 2 * math.pi)
    bob = abs(math.cos(phase * 2 * math.pi)) * 14
    hip = (165, 560 + bob)
    # Hunched: the chest well forward of the hips, the head low and forward, tilted
    chest = (215, 345 + bob)
    neck = (245, 300 + bob)
    head = (267, 250 + bob + 6 * sw)
    # Torso: a thick tapered body
    d.polygon([P(hip[0] - 52, hip[1]), P(hip[0] + 48, hip[1] + 4), P(chest[0] + 62, chest[1] + 8), P(chest[0] + 20, chest[1] - 46),
               P(chest[0] - 58, chest[1] - 18)], fill=255)
    limb(d, P(*chest), P(*neck), 52 * S)
    d.ellipse([P(head[0] - 46, head[1] - 54), P(head[0] + 44, head[1] + 48)], fill=255)
    # Ragged hair / torn ear bits
    for k in range(5):
        a = -2.4 + k * 0.42
        x, y = head[0] + math.cos(a) * 44, head[1] + math.sin(a) * 50
        d.polygon([P(x - 7, y), P(x + 7, y), P(x + math.cos(a) * 20, y + math.sin(a) * 20)], fill=255)
    # Arms reaching out in front, one higher, swaying with the step; hands with crooked fingers
    for side, lift in ((0, 0), (1, 1)):
        sh = (chest[0] + 18 - side * 22, chest[1] - 10 + side * 8)
        reach = 1 if side == 0 else -1
        elbow = (sh[0] + 115, sh[1] + 45 - lift * 30 + 10 * sw * reach)
        hand = (elbow[0] + 105, elbow[1] + 20 - lift * 18 + 14 * sw * reach)
        limb(d, P(*sh), P(*elbow), 30 * S)
        limb(d, P(*elbow), P(*hand), 24 * S)
        for f in range(4):
            fa = -0.5 + f * 0.33
            tip = (hand[0] + math.cos(fa) * 34, hand[1] + math.sin(fa) * 34 + 10)
            limb(d, P(*hand), P(*tip), 8 * S)
    # Legs: a dragging shuffle, one stiff
    for side in (0, 1):
        s = sw if side == 0 else -sw
        knee = (hip[0] + 30 * s + (12 if side else -8), hip[1] + 200)
        foot = (hip[0] + 60 * s + (20 if side else -10), hip[1] + 410 - max(0, s) * 26)
        limb(d, P(hip[0] - 18 + side * 30, hip[1] + 10), P(*knee), 50 * S)
        limb(d, P(*knee), P(*foot), 40 * S)
        d.ellipse([P(foot[0] - 34, foot[1] - 16), P(foot[0] + 44, foot[1] + 16)], fill=255)
    # Torn shirt hem
    for k in range(7):
        x = hip[0] - 50 + k * 16
        d.polygon([P(x, hip[1] - 4), P(x + 14, hip[1] - 4), P(x + 7, hip[1] + 26 + (k % 3) * 12)], fill=255)

    a = img.resize((W, H), Image.LANCZOS).filter(ImageFilter.GaussianBlur(5))
    out = Image.new('RGBA', (W, H), (0, 0, 0, 0))
    out.putalpha(a)
    return out


def main():
    os.makedirs(OUT, exist_ok=True)
    for i in range(4):
        frame(i / 4).save(os.path.join(OUT, f'zombie_shadow_{i}.png'))
    print('zombie shadow: 4 frames')


if __name__ == '__main__':
    main()
