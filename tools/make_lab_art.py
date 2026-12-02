"""Dr. K's Lab art -> data/lab/: the hexagon pieces, simple white icons (drawn big and scaled down for clean edges) and
the room's concrete (BO3 exports: floor i_t7_concrete_floor_garage_cracked, wall i_t7_concrete_wall_weathered_01).
Normal maps are written with X in red AND alpha, Y in green: Unity's UnpackNormal reads .wy on some platforms and .xy on
others, so a runtime-loaded map works either way.

python -I tools/make_lab_art.py     (needs Pillow; KZ_GRAYWOLF_BO3 or the default E:\\GrayWolf\\exported_files\\bo3)
"""
import math, os
from PIL import Image, ImageDraw, ImageFilter

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "..", "data", "lab")
ICONS = os.path.join(OUT, "icons")
BO3 = os.environ.get("KZ_GRAYWOLF_BO3", r"E:\GrayWolf\exported_files\bo3")
S = 4  # supersampling


def hex_points(cx, cy, r, flat=True):
    off = 0 if flat else 30
    return [(cx + r * math.cos(math.radians(60 * i + off)), cy + r * math.sin(math.radians(60 * i + off))) for i in range(6)]


def save_down(img, path, size):
    img.resize((size, size), Image.LANCZOS).save(path)


def hexes():
    n = 256 * S
    c = n / 2
    r = n * 0.39  # room round it for the glow
    # Fill: a hexagon with a soft light from the top (multiplied by its tint in the game)
    fill = Image.new("RGBA", (n, n), (0, 0, 0, 0))
    mask = Image.new("L", (n, n), 0)
    ImageDraw.Draw(mask).polygon(hex_points(c, c, r), fill=255)
    grad = Image.new("L", (n, n))
    for y in range(n):
        v = int(255 * (1.0 - 0.35 * (y / n)))
        ImageDraw.Draw(grad).line([(0, y), (n, y)], fill=v)
    fill = Image.merge("RGBA", (grad, grad, grad, mask))
    save_down(fill, os.path.join(OUT, "hex_fill.png"), 256)
    # Ring: the edge
    ring = Image.new("RGBA", (n, n), (255, 255, 255, 0))
    d = ImageDraw.Draw(ring)
    d.polygon(hex_points(c, c, r), outline=(255, 255, 255, 255), width=int(7 * S))
    save_down(ring, os.path.join(OUT, "hex_ring.png"), 256)
    # Glow: a blurred ring reaching out past the edge
    glow = Image.new("RGBA", (n, n), (255, 255, 255, 0))
    gm = Image.new("L", (n, n), 0)
    ImageDraw.Draw(gm).polygon(hex_points(c, c, r * 0.98), outline=255, width=int(22 * S))
    gm = gm.filter(ImageFilter.GaussianBlur(18 * S))
    glow.putalpha(gm)
    save_down(glow, os.path.join(OUT, "hex_glow.png"), 256)
    # A small diamond for the lines' joints
    dot = Image.new("RGBA", (n // 4, n // 4), (255, 255, 255, 0))
    ImageDraw.Draw(dot).ellipse([S * 8, S * 8, n // 4 - S * 8, n // 4 - S * 8], fill=(255, 255, 255, 255))
    save_down(dot, os.path.join(OUT, "dot.png"), 64)


# ---------------------------------------------------------------- icons (white, 128 px)
W = (255, 255, 255, 255)


def icon(name, draw_fn):
    n = 128 * S
    im = Image.new("RGBA", (n, n), (255, 255, 255, 0))
    d = ImageDraw.Draw(im)
    draw_fn(d, n, lambda v: v * n / 128.0)
    save_down(im, os.path.join(ICONS, name + ".png"), 128)


def P(u, pts):
    return [(u(x), u(y)) for x, y in pts]


def line(d, u, pts, w=9):
    d.line(P(u, pts), fill=W, width=int(u(w)), joint="curve")
    for x, y in pts:
        rr = u(w) / 2
        d.ellipse([u(x) - rr, u(y) - rr, u(x) + rr, u(y) + rr], fill=W)


def ring(d, u, cx, cy, r, w=9):
    d.ellipse([u(cx - r), u(cy - r), u(cx + r), u(cy + r)], outline=W, width=int(u(w)))


def disc(d, u, cx, cy, r):
    d.ellipse([u(cx - r), u(cy - r), u(cx + r), u(cy + r)], fill=W)


def star_pts(cx, cy, r1, r2, k=5, rot=-90):
    pts = []
    for i in range(k * 2):
        r = r1 if i % 2 == 0 else r2
        a = math.radians(rot + i * 180 / k)
        pts.append((cx + r * math.cos(a), cy + r * math.sin(a)))
    return pts


DRAW = {
    "lock": lambda d, n, u: (d.rounded_rectangle(P(u, [(30, 58), (98, 108)]), radius=u(10), fill=W),
                             d.arc(P(u, [(40, 18), (88, 82)]), 180, 360, fill=W, width=int(u(11))),
                             d.line(P(u, [(40, 50), (40, 62)]), fill=W, width=int(u(11))),
                             d.line(P(u, [(88, 50), (88, 62)]), fill=W, width=int(u(11)))),
    "check": lambda d, n, u: line(d, u, [(28, 66), (54, 92), (100, 38)], 14),
    "semtex": lambda d, n, u: (d.rounded_rectangle(P(u, [(18, 44), (110, 104)]), radius=u(12), fill=W),
                               d.rectangle(P(u, [(18, 64), (110, 76)]), fill=(255, 255, 255, 0)),
                               d.rectangle(P(u, [(58, 22), (70, 44)]), fill=W), disc(d, u, 64, 18, 9)),
    "flash": lambda d, n, u: (d.polygon(P(u, star_pts(64, 64, 58, 30, 12)), fill=W), disc(d, u, 64, 64, 20),
                              d.ellipse(P(u, [(50, 50), (78, 78)]), fill=(255, 255, 255, 0))),
    "tag": lambda d, n, u: (d.polygon(P(u, [(20, 30), (62, 30), (108, 76), (74, 110), (20, 56)]), fill=W),
                            d.ellipse(P(u, [(32, 40), (46, 54)]), fill=(255, 255, 255, 0))),
    "palette": lambda d, n, u: (d.ellipse(P(u, [(16, 20), (112, 108)]), fill=W),
                                [d.ellipse(P(u, [(x - 8, y - 8), (x + 8, y + 8)]), fill=(255, 255, 255, 0)) for x, y in [(42, 44), (64, 34), (86, 44), (90, 68)]],
                                d.ellipse(P(u, [(40, 70), (62, 92)]), fill=(255, 255, 255, 0))),
    "circuit": lambda d, n, u: (line(d, u, [(20, 40), (50, 40), (64, 54), (108, 54)], 7), line(d, u, [(20, 88), (60, 88), (76, 72), (108, 72)], 7),
                                line(d, u, [(64, 54), (64, 100)], 7), [disc(d, u, x, y, 9) for x, y in [(20, 40), (108, 54), (20, 88), (108, 72), (64, 104)]]),
    "crystal": lambda d, n, u: (d.polygon(P(u, [(64, 12), (96, 46), (80, 116), (48, 116), (32, 46)]), fill=W),
                                d.line(P(u, [(32, 46), (96, 46)]), fill=(255, 255, 255, 0), width=int(u(5))),
                                d.line(P(u, [(64, 12), (64, 116)]), fill=(255, 255, 255, 0), width=int(u(4)))),
    "mag": lambda d, n, u: (d.polygon(P(u, [(44, 16), (80, 16), (88, 112), (52, 112)]), fill=W),
                            d.line(P(u, [(54, 40), (80, 40)]), fill=(255, 255, 255, 0), width=int(u(5))),
                            d.rectangle(P(u, [(96, 20), (104, 52)]), fill=W), d.rectangle(P(u, [(84, 32), (116, 40)]), fill=W)),
    "bullet": lambda d, n, u: (d.rounded_rectangle(P(u, [(46, 44), (82, 112)]), radius=u(4), fill=W),
                               d.pieslice(P(u, [(46, 14), (82, 76)]), 180, 360, fill=W),
                               d.line(P(u, [(46, 94), (82, 94)]), fill=(255, 255, 255, 0), width=int(u(5)))),
    "bolt": lambda d, n, u: d.polygon(P(u, [(72, 10), (30, 72), (60, 72), (50, 118), (98, 52), (66, 52), (80, 10)]), fill=W),
    "flame": lambda d, n, u: (d.polygon(P(u, [(64, 10), (96, 58), (100, 84), (84, 110), (44, 110), (28, 84), (32, 58), (48, 70)]), fill=W),
                              d.polygon(P(u, [(64, 58), (80, 82), (72, 104), (56, 104), (48, 84)]), fill=(255, 255, 255, 0))),
    "skull": lambda d, n, u: (d.ellipse(P(u, [(24, 14), (104, 88)]), fill=W), d.rectangle(P(u, [(40, 70), (88, 112)]), fill=W),
                              d.ellipse(P(u, [(36, 44), (58, 66)]), fill=(255, 255, 255, 0)), d.ellipse(P(u, [(70, 44), (92, 66)]), fill=(255, 255, 255, 0)),
                              [d.line(P(u, [(x, 96), (x, 112)]), fill=(255, 255, 255, 0), width=int(u(5))) for x in (54, 64, 74)]),
    "clock": lambda d, n, u: (ring(d, u, 64, 64, 46, 10), line(d, u, [(64, 36), (64, 64), (84, 76)], 9)),
    "heart": lambda d, n, u: (d.ellipse(P(u, [(18, 24), (66, 72)]), fill=W), d.ellipse(P(u, [(62, 24), (110, 72)]), fill=W),
                              d.polygon(P(u, [(22, 58), (106, 58), (64, 110)]), fill=W)),
    "shield": lambda d, n, u: d.polygon(P(u, [(64, 10), (106, 26), (102, 72), (64, 118), (26, 72), (22, 26)]), fill=W),
    "plus": lambda d, n, u: (d.rectangle(P(u, [(54, 18), (74, 110)]), fill=W), d.rectangle(P(u, [(18, 54), (110, 74)]), fill=W)),
    "burst": lambda d, n, u: d.polygon(P(u, star_pts(64, 64, 56, 24, 8)), fill=W),
    "star": lambda d, n, u: d.polygon(P(u, star_pts(64, 68, 54, 22, 5)), fill=W),
    "drop": lambda d, n, u: (d.ellipse(P(u, [(30, 50), (98, 116)]), fill=W), d.polygon(P(u, [(64, 8), (96, 74), (32, 74)]), fill=W)),
    "swap": lambda d, n, u: (line(d, u, [(20, 44), (96, 44)], 10), d.polygon(P(u, [(92, 26), (114, 44), (92, 62)]), fill=W),
                             line(d, u, [(108, 84), (32, 84)], 10), d.polygon(P(u, [(36, 66), (14, 84), (36, 102)]), fill=W)),
    "hammer": lambda d, n, u: (d.polygon(P(u, [(28, 18), (92, 18), (92, 46), (28, 46)]), fill=W), d.rectangle(P(u, [(54, 46), (72, 114)]), fill=W)),
    "cross": lambda d, n, u: (d.rectangle(P(u, [(50, 16), (78, 112)]), fill=W), d.rectangle(P(u, [(16, 50), (112, 78)]), fill=W)),
    "arrow": lambda d, n, u: (d.polygon(P(u, [(64, 10), (108, 58), (78, 58), (78, 116), (50, 116), (50, 58), (20, 58)]), fill=W)),
    "wing": lambda d, n, u: (d.polygon(P(u, [(14, 50), (64, 34), (114, 22), (100, 46), (112, 50), (94, 66), (104, 72), (60, 96), (30, 82)]), fill=W)),
    "crosshair": lambda d, n, u: (ring(d, u, 64, 64, 38, 9), line(d, u, [(64, 10), (64, 40)], 8), line(d, u, [(64, 88), (64, 118)], 8),
                                  line(d, u, [(10, 64), (40, 64)], 8), line(d, u, [(88, 64), (118, 64)], 8), disc(d, u, 64, 64, 7)),
    "ghost": lambda d, n, u: (d.pieslice(P(u, [(24, 14), (104, 94)]), 180, 360, fill=W), d.rectangle(P(u, [(24, 54), (104, 100)]), fill=W),
                              d.polygon(P(u, [(24, 100), (44, 118), (64, 100), (84, 118), (104, 100)]), fill=W),
                              d.ellipse(P(u, [(42, 46), (58, 62)]), fill=(255, 255, 255, 0)), d.ellipse(P(u, [(70, 46), (86, 62)]), fill=(255, 255, 255, 0))),
    "web": lambda d, n, u: ([line(d, u, [(64, 64), (64 + 56 * math.cos(math.radians(a)), 64 + 56 * math.sin(math.radians(a)))], 5) for a in range(0, 360, 45)],
                            [d.polygon(P(u, [(64 + r * math.cos(math.radians(a)), 64 + r * math.sin(math.radians(a))) for a in range(0, 360, 45)]),
                                       outline=W, width=int(u(5))) for r in (18, 34, 50)]),
    "book": lambda d, n, u: (d.polygon(P(u, [(14, 26), (60, 34), (60, 110), (14, 100)]), fill=W), d.polygon(P(u, [(114, 26), (68, 34), (68, 110), (114, 100)]), fill=W)),
    "coin": lambda d, n, u: (ring(d, u, 64, 64, 48, 11), d.rectangle(P(u, [(50, 36), (60, 94)]), fill=W),
                             d.arc(P(u, [(46, 36), (86, 70)]), 270, 90, fill=W, width=int(u(10))), d.rectangle(P(u, [(40, 74), (76, 82)]), fill=W)),
    "bottle": lambda d, n, u: (d.rectangle(P(u, [(54, 10), (74, 40)]), fill=W), d.polygon(P(u, [(54, 40), (74, 40), (90, 60), (90, 116), (38, 116), (38, 60)]), fill=W),
                               d.rectangle(P(u, [(44, 72), (84, 94)]), fill=(255, 255, 255, 0))),
}


def concrete():
    pairs = [("floor", "i_t7_concrete_floor_garage_cracked"), ("wall", "i_t7_concrete_wall_weathered_01")]
    for out, src in pairs:
        c = Image.open(os.path.join(BO3, "images", src + "_c.png")).convert("RGB")
        c.save(os.path.join(OUT, f"{out}_c.png"))
        n = Image.open(os.path.join(BO3, "images", src + "_n.png")).convert("RGBA")
        r, g, b, _ = n.split()
        Image.merge("RGBA", (r, g, b, r)).save(os.path.join(OUT, f"{out}_n.png"))


def main():
    os.makedirs(ICONS, exist_ok=True)
    hexes()
    for name, fn in DRAW.items():
        icon(name, fn)
    concrete()
    print(f"wrote {OUT}: hex pieces, {len(DRAW)} icons, floor + wall")


if __name__ == "__main__":
    main()
