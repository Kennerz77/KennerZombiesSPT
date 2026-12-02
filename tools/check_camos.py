"""
Headless camo check: every zombies gun, built from the game's own bundles (base model + its box_builds.json parts at
their slots), drawn side on with each camo projected the way pap_projected_camo.shader does (triplanar in the gun
root's space, centred on the gun's middle, one tile = 0.6 m / tiling, Fit camos one picture over the gun).

  python tools/check_camos.py [--guns deagle,m1a] [--camos ch_patricks,red_hex] [--out DIR] [--rule current|scaled]

Writes DIR/<camo>.png: every gun wearing that camo, one sheet per camo (and DIR/guns/<gun>.npz caches of the drawn
gun so a rerun only re-shades). Nothing in the game is touched; the game need not run.
"""
import argparse
import json
import math
import os
import re
import sys

import numpy as np
from PIL import Image, ImageDraw

import UnityPy
from UnityPy.helpers.MeshHelper import MeshHandler

GAME = r"D:\OTHER LAUNCHERS\BUTTERSTATE"
WIN = os.path.join(GAME, r"EscapeFromTarkov_Data\StreamingAssets\Windows")
ITEMS = os.path.join(GAME, r"SPT_Runtime\SPT_Data\database\templates\items.json")
HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(HERE)
CAMO_DIR = os.path.join(REPO, "data", "lab", "camo")
MASTERY_CS = os.path.join(REPO, "src", "ZombiesMastery.cs")

SKIP_WORDS = ("lod1", "lod2", "lod3", "lod4", "simple", "collider", "muzzlejet", "shadow", "_hands", "test_hand", "lens", "glass",
              "reticle", "collimator", "flare", "_fx", "muzzleflash")

_items = None
_manifest = None
_envs = {}


def items():
    global _items
    if _items is None:
        _items = json.load(open(ITEMS, encoding="utf-8"))
    return _items


def manifest():
    global _manifest
    if _manifest is None:
        _manifest = json.load(open(os.path.join(WIN, "Windows.json"), encoding="utf-8"))
    return _manifest


def env_for(bundle):
    if bundle in _envs:
        return _envs[bundle]
    deps = [d for d in manifest().get(bundle, {}).get("Dependencies", []) if "/audio/" not in d and "shader" not in d and "/effects/" not in d]
    paths = [os.path.join(WIN, bundle)] + [os.path.join(WIN, d) for d in deps if os.path.exists(os.path.join(WIN, d))]
    env = UnityPy.load(*paths)
    _envs[bundle] = env
    if len(_envs) > 6:
        _envs.pop(next(iter(_envs)))
    return env


def quat_matrix(q):
    x, y, z, w = q.x, q.y, q.z, q.w
    return np.array([
        [1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
        [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
        [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])


def trs(tr):
    m = np.eye(4)
    s = tr.m_LocalScale
    m[:3, :3] = quat_matrix(tr.m_LocalRotation) @ np.diag([s.x, s.y, s.z])
    p = tr.m_LocalPosition
    m[:3, 3] = [p.x, p.y, p.z]
    return m


class Prefab:
    """A model's transforms (local matrices, names, children), its drawn meshes, from its bundle's main GameObject."""

    def __init__(self, bundle):
        env = env_for(bundle)
        self.parts = []  # (matrix to root, vertices Nx3, triangles Mx3)
        self.slots = {}  # slot name -> matrix to root
        main = None
        want = os.path.splitext(os.path.basename(bundle))[0].lower()
        for o in env.objects:
            if o.type.name != "AssetBundle":
                continue
            ab = o.read()
            if ab.m_Name.lower() != bundle.lower():
                continue
            for name, info in ab.m_Container:
                if not name.lower().endswith(".prefab"):
                    continue
                try:
                    obj = info.asset.deref()
                except Exception:
                    continue
                if obj.type.name == "GameObject" and (main is None or os.path.basename(name).lower() == want + ".prefab"):
                    main = obj.read()
            break
        if main is None:
            raise RuntimeError("no prefab in " + bundle)
        # A weapon's container holds no model: the game puts its "<name>_model.generated" (or "<name>.generated": MP7, M700,
        # Saiga) prefab (same bundle) under it
        if main.m_Name.endswith("_container"):
            stem = main.m_Name[: -len("_container")]
            found = {}
            for o in env.objects:
                if o.type.name == "Transform":
                    t = o.read()
                    if t.m_Father.m_PathID == 0:
                        g = t.m_GameObject.read()
                        found.setdefault(g.m_Name, g)
            main = found.get(stem + "_model.generated") or found.get(stem + ".generated") or found.get(stem + "_model") or main
        self.name = main.m_Name
        self._walk(main, np.eye(4), True)

    def _components(self, go):
        out = {}
        for c in go.m_Component:
            ptr = c.component if hasattr(c, "component") else c[1] if isinstance(c, tuple) else c
            try:
                r = ptr.deref()
            except Exception:
                continue
            out.setdefault(r.type.name, r)
        return out

    def _walk(self, go, parent, root=False):
        comps = self._components(go)
        tr = comps.get("Transform")
        if tr is None:
            return
        t = tr.read()
        m = parent if root else parent @ trs(t)
        name = go.m_Name
        low = name.lower()
        active = getattr(go, "m_IsActive", True)
        if not active or any(w in low for w in SKIP_WORDS):
            return
        if name.startswith("mod_") and name not in self.slots:
            self.slots[name] = m
        mf, mr = comps.get("MeshFilter"), comps.get("MeshRenderer")
        if mf is not None and mr is not None:
            try:
                rend = mr.read()
                if getattr(rend, "m_Enabled", True):
                    mesh = mf.read().m_Mesh.read()
                    h = MeshHandler(mesh)
                    h.process()
                    v = np.array(h.m_Vertices, dtype=np.float64)[:, :3]
                    tris = [np.array(t, dtype=np.int64).reshape(-1, 3) for t in h.get_triangles() if len(t)]
                    if len(v) and tris:
                        self.parts.append((m, v, np.concatenate(tris)))
            except Exception as e:
                print("   mesh skipped:", name, e, file=sys.stderr)
        for ch in t.m_Children:
            try:
                ct = ch.read()
                cgo = ct.m_GameObject.read()
            except Exception as e:
                print("   child skipped:", e, file=sys.stderr)
                continue
            self._walk(cgo, m)


_prefabs = {}


def prefab_of(tpl):
    if tpl in _prefabs:
        return _prefabs[tpl]
    it = items().get(tpl)
    path = ((it or {}).get("_props", {}).get("Prefab") or {}).get("path") if it else None
    p = None
    if path:
        try:
            p = Prefab(path)
        except Exception as e:
            print("  no model for", tpl, path, e, file=sys.stderr)
    _prefabs[tpl] = p
    return p


def assemble(node, at, out):
    """A build node (tpl + parts at slots) laid out under matrix `at` into out (list of world vertices / triangles)."""
    p = prefab_of(node["tpl"])
    if p is None:
        return
    for m, v, t in p.parts:
        w = (at @ m @ np.c_[v, np.ones(len(v))].T).T[:, :3]
        out.append((w, t))
    for child in node.get("parts", []):
        slot = p.slots.get(child.get("slot"))
        if slot is None:
            continue
        assemble(child, at @ slot, out)


def raster(meshes, width=560):
    """Side view (the gun's two longest axes): per pixel its position (gun space), normal, coverage."""
    V = np.concatenate([w for w, _ in meshes])
    lo, hi = V.min(0), V.max(0)
    size = hi - lo
    order = np.argsort(-size)  # longest, middle, thinnest
    ax_u, ax_v, ax_d = order
    scale = (width - 20) / size[ax_u]
    height = int(size[ax_v] * scale) + 20
    pos = np.zeros((height, width, 3))
    nor = np.zeros((height, width, 3))
    depth = np.full((height, width), np.inf)
    for w, t in meshes:
        a, b, c = w[t[:, 0]], w[t[:, 1]], w[t[:, 2]]
        n = np.cross(b - a, c - a)
        ln = np.linalg.norm(n, axis=1)
        keep = ln > 1e-12
        a, b, c, n = a[keep], b[keep], c[keep], n[keep] / ln[keep, None]
        def px(p):
            return np.stack([(p[:, ax_u] - lo[ax_u]) * scale + 10, (hi[ax_v] - p[:, ax_v]) * scale + 10, p[:, ax_d]], 1)
        A, Bp, C = px(a), px(b), px(c)
        for i in range(len(A)):
            x0 = int(max(0, math.floor(min(A[i, 0], Bp[i, 0], C[i, 0]))))
            x1 = int(min(width - 1, math.ceil(max(A[i, 0], Bp[i, 0], C[i, 0]))))
            y0 = int(max(0, math.floor(min(A[i, 1], Bp[i, 1], C[i, 1]))))
            y1 = int(min(height - 1, math.ceil(max(A[i, 1], Bp[i, 1], C[i, 1]))))
            if x1 < x0 or y1 < y0:
                continue
            xs, ys = np.meshgrid(np.arange(x0, x1 + 1) + 0.5, np.arange(y0, y1 + 1) + 0.5)
            d = (Bp[i, 1] - C[i, 1]) * (A[i, 0] - C[i, 0]) + (C[i, 0] - Bp[i, 0]) * (A[i, 1] - C[i, 1])
            if abs(d) < 1e-9:
                continue
            l1 = ((Bp[i, 1] - C[i, 1]) * (xs - C[i, 0]) + (C[i, 0] - Bp[i, 0]) * (ys - C[i, 1])) / d
            l2 = ((C[i, 1] - A[i, 1]) * (xs - C[i, 0]) + (A[i, 0] - C[i, 0]) * (ys - C[i, 1])) / d
            l3 = 1 - l1 - l2
            inside = (l1 >= -1e-4) & (l2 >= -1e-4) & (l3 >= -1e-4)
            if not inside.any():
                continue
            z = l1 * A[i, 2] + l2 * Bp[i, 2] + l3 * C[i, 2]
            sub = depth[y0:y1 + 1, x0:x1 + 1]
            win = inside & (z < sub)
            if not win.any():
                continue
            sub[win] = z[win]
            wp = (l1[..., None] * a[i] + l2[..., None] * b[i] + l3[..., None] * c[i])
            pos[y0:y1 + 1, x0:x1 + 1][win] = wp[win]
            nor[y0:y1 + 1, x0:x1 + 1][win] = n[i]
    return pos, nor, np.isfinite(depth), (lo + hi) / 2, size, (ax_u, ax_v, ax_d)


def load_camos():
    src = open(MASTERY_CS, encoding="utf-8").read()
    camos = []
    for m in re.finditer(r'new Camo \{ Id = "(\w+)",[^}]*?Tiling = ([\d.]+)f', src):
        camos.append((m.group(1), float(m.group(2)), 0))
    for m in re.finditer(r'Ch\("(\w+)", "[^"]+", "\w+"(?:, ([\d.]+)f)?(?:, new\[\] \{[^}]*\})?(?:, (fit|motif): true)?\)', src):
        camos.append(("ch_" + m.group(1), float(m.group(2) or 2.0), {"fit": 1, "motif": 2}.get(m.group(3), 0)))
    for m in re.finditer(r'Gc\("(\w+)"', src):
        camos.append(("gc_" + m.group(1), 2.0, 0))
    return camos


_tex = {}


def texture(cid):
    if cid not in _tex:
        f = os.path.join(CAMO_DIR, cid + ".png")
        _tex[cid] = np.asarray(Image.open(f).convert("RGB"), dtype=np.float32) / 255 if os.path.exists(f) else None
    return _tex[cid]


def sample(tex, u, v):
    h, w = tex.shape[:2]
    x = (np.mod(u, 1.0) * w).astype(int) % w
    y = ((1 - np.mod(v, 1.0)) * h).astype(int) % h
    return tex[y, x]


def tile_size(tiling, fit, size, rule):
    """PaPProjector.TileSize (rule "scaled", the game's now) or the old one ("current": before 2026-11-27)."""
    longest, middle = sorted((float(x) for x in size), reverse=True)[:2]
    base = 0.6 / max(0.1, tiling)
    if rule == "current":
        return max(0.05, longest * 1.08) if fit else base
    if fit == 1:
        return max(0.05, longest * 1.08)
    if fit == 2:
        return min(max(middle * 1.15, 0.1), longest * 0.8)
    return base * min(1.15, max(0.35, longest / 0.9))


def shade(g, cid, tiling, fit, rule):
    pos, nor, cov, centre, size = g["pos"], g["nor"], g["cov"], g["centre"], g["size"]
    tex = texture(cid)
    img = np.zeros(pos.shape, dtype=np.float32) + 0.12
    if tex is None:
        return img
    s = tile_size(tiling, fit, size, rule)
    p = (pos - centre) / s + 0.5
    w = np.abs(nor) ** 4
    w /= np.maximum(w.sum(-1, keepdims=True), 1e-4)
    c = (sample(tex, p[..., 2], p[..., 1]) * w[..., 0:1] + sample(tex, p[..., 0], p[..., 2]) * w[..., 1:2]
         + sample(tex, p[..., 0], p[..., 1]) * w[..., 2:3])
    light = np.array([0.3, 0.8, -0.5])
    light /= np.linalg.norm(light)
    lam = 0.45 + 0.55 * np.abs((nor * light).sum(-1, keepdims=True))
    img[cov] = (c * lam)[cov]
    return img


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--guns", default="")
    ap.add_argument("--camos", default="")
    ap.add_argument("--out", default=os.path.join(REPO, "logs", "camo_check"))
    ap.add_argument("--rule", default="scaled", choices=["current", "scaled"])
    ap.add_argument("--width", type=int, default=420)
    a = ap.parse_args()
    builds = json.load(open(os.path.join(REPO, "data", "box_builds.json"), encoding="utf-8"))
    builds = [b for b in builds if b.get("class") != "wonder" and b.get("base")]
    if a.guns:
        want = a.guns.split(",")
        builds = [b for b in builds if b["id"] in want]
    camos = load_camos()
    if a.camos:
        camos = [c for c in camos if c[0] in a.camos.split(",")]
    cache = os.path.join(a.out, "guns")
    os.makedirs(cache, exist_ok=True)
    drawn = []
    for b in builds:
        f = os.path.join(cache, b["id"] + ".npz")
        if os.path.exists(f):
            d = dict(np.load(f))
        else:
            meshes = []
            assemble(b["base"], np.eye(4), meshes)
            if not meshes:
                print("no meshes:", b["id"])
                continue
            pos, nor, cov, centre, size, axes = raster(meshes, a.width)
            d = dict(pos=pos, nor=nor, cov=cov, centre=centre, size=size)
            np.savez_compressed(f, **d)
            print(f"{b['id']}: {len(meshes)} meshes, {size.round(3)} m")
        drawn.append((b, d))
    for cid, tiling, fit in camos:
        cols = 4
        cell_w, label = a.width, 22
        rows = (len(drawn) + cols - 1) // cols
        cell_h = max(d["pos"].shape[0] for _, d in drawn) + label
        sheet = Image.new("RGB", (cols * cell_w, rows * cell_h), (24, 22, 20))
        dr = ImageDraw.Draw(sheet)
        for i, (b, d) in enumerate(drawn):
            img = (np.clip(shade(d, cid, tiling, fit, a.rule), 0, 1) * 255).astype(np.uint8)
            x, y = (i % cols) * cell_w, (i // cols) * cell_h
            sheet.paste(Image.fromarray(img), (x, y + label))
            dr.text((x + 6, y + 4), f"{b['name']}  ({d['size'].max():.2f} m)", fill=(220, 210, 190))
        out = os.path.join(a.out, f"{cid}_{a.rule}.png")
        sheet.save(out)
        print("wrote", out)


if __name__ == "__main__":
    main()
