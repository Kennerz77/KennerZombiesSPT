"""
Optic setups per zombies gun (user, 2026-11-27: "attachments should only let players do scopes on all guns ... if the gun
doesnt have one then let them pick the attachments to add them unless it requires fully changing the gun. like the mp5
can just have a picatinny mount on it for a scope so if a player wants an optic they buy the optic and it comes with the
mount").

For every gun in data/box_builds.json (its base build), every EMPTY optic/mount slot on the gun or its fitted parts, and
every sight that can sit there, directly or on a mount (or a mount on a mount: rail + rings), read from SPT's item
database. Nothing fitted is ever swapped out. Conflicting items (both ways) are respected, as are a mount's required
slots. Each sight keeps its shortest chain that puts it where a sight belongs: the chain's slot transforms (gun, then
each mount's own prefab, read from EFT's bundles via check_camos.Prefab) must land the sight on the gun's centre line, at
or above its iron sights (side and under rails are out; an AK's side bracket that carries the optic over the top is in).
Thermal / night sights are left out.

Out: data/gun_optics.json  {"version": 1, "guns": {gunId: {"tpl", "name", "setups": [{"optic", "name", "kind", "chain":
[[slotPath, tpl], ...]}]}}}
Run: C:\\Git\\.venv\\Scripts\\python.exe -I tools\\make_optic_setups.py
"""
import json
import os
import sys
from collections import defaultdict

import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import check_camos as cc  # noqa: E402  (EFT bundles: each part's slot transforms)

HERE = os.path.dirname(os.path.abspath(__file__))
BUILDS = os.path.join(HERE, '..', 'data', 'box_builds.json')
OUT = os.path.join(HERE, '..', 'data', 'gun_optics.json')
DB = r'D:\OTHER LAUNCHERS\BUTTERSTATE\SPT_Runtime\SPT_Data\database'

SIGHT_KINDS = {
    '55818ad54bdc2ddc698b4569': 'red dot',      # Collimator
    '55818acf4bdc2dde698b456b': 'red dot',      # CompactCollimator
    '55818add4bdc2d5b648b456f': 'scope',        # AssaultScope
    '55818ae44bdc2dde698b456c': 'scope',        # OpticScope
}
MOUNT = '55818b224bdc2dde698b456f'
# Slots a sight or its mount may go in (never iron sights, tactical, foregrip rails...)
OK_SLOT = ('mod_scope', 'mod_mount')
# Guns that take no optics (wonder weapons; launchers keep their own sight)
SKIP_GUNS = {'raygun', 'thundergun', 'm32a1'}
KIND_ORDER = {'red dot': 0, 'scope': 1}


# Rails a sight may not start on, by gun (side / under rails EFT names like top ones; checked by hand, 2026-11-27)
DENY = {
    'uzi': {'mod_mount_001'}, 'saiga12': {'mod_mount_001'}, 'svds': {'mod_mount_002', 'mod_barrel/mod_mount'},
    'scarl': {'mod_reciever/mod_mount_000/mod_mount', 'mod_reciever/mod_mount_002'}, 'mp133': {'mod_mount_000', 'mod_mount_001'},
    'm1911': {'mod_mount_000', 'mod_mount_001'}, 'vsk94': {'mod_barrel/mod_muzzle/mod_mount'}, 'm870': {'mod_barrel/mod_mount'},
}


def first_slot_ok(gid, cls, path):
    """Where a setup may start: a sight slot anywhere, or a mount slot on the gun or its receiver (never a handguard's
    side/under rails, a barrel clamp or a magazine's rail; a pistol's frame rail is under its barrel)."""
    if path in DENY.get(gid, set()):
        return False
    bits = path.split('/')
    last, parents = bits[-1], bits[:-1]
    if last.startswith('mod_scope'):
        return True
    if not last.startswith('mod_mount'):
        return False
    if any(p.startswith(('mod_handguard', 'mod_barrel', 'mod_magazine', 'mod_muzzle')) for p in parents):
        return False
    if cls == 'pistol' and not parents:
        return False
    return True


class Geometry:
    """
    The chain's last slot (where the sight sits) on the gun's centre line: the prefabs' sideways axis is x everywhere (every
    centre-line slot sits at the same x), so a side rail shows as an x offset, and an AK / SVD side bracket that carries the
    optic over the top comes back to the centre. (Up / down can't be read from these files reliably: part pivots and
    poses differ from the game's, so top vs under rails go by name: first_slot_ok.)
    """

    def __init__(self, base):
        self.slot = {}
        self._walk(base, np.eye(4), '')
        xs = [m[0, 3] for k, m in self.slot.items() if k.split('/')[-1].startswith(('mod_muzzle', 'mod_sight_rear', 'mod_sight_front', 'mod_barrel'))]
        self.valid = bool(xs) or bool(self.slot)
        self.mid = float(np.median(xs)) if xs else float(np.median([m[0, 3] for m in self.slot.values()])) if self.slot else 0.0

    def _walk(self, node, at, path):
        p = cc.prefab_of(node['tpl'])
        if p is None:
            return
        have = {c['slot']: c for c in node.get('parts', [])}
        for nm, m in p.slots.items():
            sp = (path + '/' if path else '') + nm
            self.slot[sp] = at @ m
            if nm in have:
                self._walk(have[nm], at @ m, sp)

    def ok(self, chain):
        if not self.valid or chain[0][0] not in self.slot:
            return False
        m = self.slot[chain[0][0]]
        for (path, tpl), (nxt, _) in zip(chain, chain[1:]):
            p = cc.prefab_of(tpl)
            seg = nxt.split('/')[-1]
            if p is None or seg not in p.slots:
                return False
            m = m @ p.slots[seg]
        return abs(float(m[0, 3]) - self.mid) < 0.012


def main():
    items = json.load(open(os.path.join(DB, 'templates', 'items.json'), encoding='utf-8'))
    names = json.load(open(os.path.join(DB, 'locales', 'global', 'en.json'), encoding='utf-8'))
    builds = json.load(open(BUILDS, encoding='utf-8'))

    def name(tpl):
        return names.get(f'{tpl} Name') or items.get(tpl, {}).get('_name', tpl)

    parents = {tpl: it.get('_parent', '') for tpl, it in items.items()}
    children = defaultdict(list)
    for tpl, p in parents.items():
        children[p].append(tpl)

    def ancestors(tpl):
        out, p = [], parents.get(tpl, '')
        while p:
            out.append(p)
            p = parents.get(p, '')
        return out

    def sight_kind(tpl):
        for a in ancestors(tpl):
            if a in SIGHT_KINDS:
                return SIGHT_KINDS[a]
        return None

    def is_mount(tpl):
        return MOUNT in ancestors(tpl)

    expanded = {}

    def allowed(slot):
        key = id(slot)
        if key in expanded:
            return expanded[key]
        out = set()
        for f in slot.get('_props', {}).get('filters', []):
            stack = list(f.get('Filter', []))
            ex = set(f.get('ExcludedFilter', []) or [])
            while stack:
                t = stack.pop()
                if t in ex:
                    continue
                if items.get(t, {}).get('_type') == 'Item':
                    out.add(t)
                for c in children.get(t, []):
                    stack.append(c)
            out -= ex
        expanded[key] = out
        return out

    def slots_of(tpl):
        return items.get(tpl, {}).get('_props', {}).get('Slots', []) or []

    def conflicts(tpl):
        return set(items.get(tpl, {}).get('_props', {}).get('ConflictingItems', []) or [])

    def clashes(tpl, present):
        c = conflicts(tpl)
        return any(p in c or tpl in conflicts(p) for p in present)

    result = {'version': 1, 'guns': {}}
    for b in builds:
        gid = b['id']
        if gid in SKIP_GUNS:
            continue
        base = b['base']
        fitted = []          # tpls on the gun
        empty = []           # (path, slot dict)

        def walk(node, path):
            tpl = node['tpl']
            fitted.append(tpl)
            have = {p['slot']: p for p in node.get('parts', [])}
            for s in slots_of(tpl):
                sp = (path + '/' if path else '') + s['_name']
                if s['_name'] in have:
                    walk(have[s['_name']], sp)
                elif s['_name'].startswith(OK_SLOT):
                    empty.append((sp, s))
        walk(base, '')
        present = set(fitted)
        chains = defaultdict(list)

        def offer(chain, sight):
            chains[sight].append(list(chain))

        def try_slot(path, slot, chain, depth, used):
            for t in sorted(allowed(slot)):
                if clashes(t, present | used):
                    continue
                kind = sight_kind(t)
                if kind:
                    # a sight with a required slot of its own can't stand alone
                    if any(s.get('_required') for s in slots_of(t)):
                        continue
                    offer(chain + [[path, t]], t)
                elif is_mount(t) and depth < 3:
                    if any(s.get('_required') for s in slots_of(t)):
                        continue
                    for s in slots_of(t):
                        if s['_name'].startswith(OK_SLOT):
                            try_slot(path + '/' + s['_name'], s, chain + [[path, t]], depth + 1, used | {t})

        for path, slot in empty:
            if first_slot_ok(gid, b.get('class'), path):
                try_slot(path, slot, [], 1, set())
        geo = Geometry(base)
        setups = []
        for sight, options in chains.items():
            for chain in sorted(options, key=len):
                if geo.ok(chain):
                    setups.append({'optic': sight, 'name': name(sight), 'kind': sight_kind(sight), 'chain': chain})
                    break
        setups.sort(key=lambda s: (KIND_ORDER.get(s['kind'], 9), len(s['chain']), s['name']))
        result['guns'][gid] = {'tpl': base['tpl'], 'name': b['name'], 'setups': setups}
        mounts = sum(1 for s in setups if len(s['chain']) > 1)
        print(f"{gid:12s} {len(setups):3d} sights ({mounts} need a mount)  empty slots: {[p for p, _ in empty]}")
    with open(OUT, 'w', encoding='utf-8') as f:
        json.dump(result, f, indent=1)
    print('wrote', OUT)


if __name__ == '__main__':
    sys.exit(main())
