"""
Weapon customisation planning table (user, 2026-11-26: "we will need a table of attachments they have and behaviours to
let people decide - i dont want people to make entirely different guns but to change small things like stocks or grips
and add scopes where possible not like changing barrel or handguard").

For every zombies gun's logged build (data/box_builds.json), every slot on the gun and on each fitted part, read from
SPT's item database: what's fitted now, how many parts the game allows there, and whether the slot is one players may
change (the proposed rule below). Out: E:/Git/2_References/Codz/gun_customisation/ attachments_table.md (by gun) and
attachments_table.csv (every row, with every compatible part's name).
Run: C:\\Git\\.venv\\Scripts\\python.exe -I tools\\gun_attachment_table.py
"""
import csv
import json
import os
from collections import defaultdict

HERE = os.path.dirname(os.path.abspath(__file__))
BUILDS = os.path.join(HERE, '..', 'data', 'box_builds.json')
DB = r'D:\OTHER LAUNCHERS\BUTTERSTATE\SPT_Runtime\SPT_Data\database'
OUT = r'E:\Git\2_References\Codz\gun_customisation'
# What the game reads: each gun's changeable categories (the Customise window), data/gun_attachments.json
GAME_JSON = os.path.join(HERE, '..', 'data', 'gun_attachments.json')

# A category a player may change, by slot (user, 2026-11-26: optics where the gun has a rail; stocks, grips and
# foregrips only with a real choice; muzzle devices including suppressors; never barrels or handguards)
CATEGORY = {
    'mod_scope': 'Optic', 'mod_scope_000': 'Optic', 'mod_scope_001': 'Optic', 'mod_scope_002': 'Optic', 'mod_scope_003': 'Optic',
    'mod_stock': 'Stock', 'mod_stock_000': 'Stock', 'mod_stock_001': 'Stock', 'mod_stock_akms': 'Stock', 'mod_stock_axis': 'Stock',
    'mod_pistol_grip': 'Pistol grip', 'mod_pistolgrip': 'Pistol grip', 'mod_pistol_grip_akms': 'Pistol grip',
    'mod_foregrip': 'Foregrip',
    'mod_muzzle': 'Muzzle', 'mod_muzzle_000': 'Muzzle',
}
# The fewest parts a slot must allow to count as a choice (the fitted one included); an optic slot needs just one

# A part the player puts on brings its own slots of these kinds to fill (user, 2026-11-26: a mount with a rail takes an
# optic, a buffer tube a stock, a thread adapter a muzzle device, a rail a foregrip): by slot name prefix
CHILD_KIND = [('mod_scope', 'Optic'), ('mod_mount', 'Mount'), ('mod_stock', 'Stock'), ('mod_pistol_grip', 'Pistol grip'),
              ('mod_pistolgrip', 'Pistol grip'), ('mod_foregrip', 'Foregrip'), ('mod_muzzle', 'Muzzle')]


def child_kind(slot_name):
    for prefix, kind in CHILD_KIND:
        if slot_name.startswith(prefix):
            return kind
    return None

# The proposed rule: what a player may swap, by slot name
CHANGE = {
    'mod_stock': 'Stock', 'mod_stock_000': 'Stock', 'mod_stock_001': 'Stock', 'mod_stock_002': 'Stock',
    'mod_stock_akms': 'Stock', 'mod_stock_axis': 'Stock',
    'mod_pistol_grip': 'Pistol grip', 'mod_pistolgrip': 'Pistol grip', 'mod_pistol_grip_akms': 'Pistol grip',
    'mod_foregrip': 'Foregrip',
    'mod_scope': 'Optic', 'mod_scope_000': 'Optic', 'mod_scope_001': 'Optic', 'mod_scope_002': 'Optic', 'mod_scope_003': 'Optic',
}
# Slots that could go either way: listed for the user to decide
MAYBE = {
    'mod_mount': 'Mount (only to carry an optic)', 'mod_mount_000': 'Mount (only to carry an optic)',
    'mod_mount_001': 'Mount (only to carry an optic)', 'mod_mount_002': 'Mount (only to carry an optic)',
    'mod_mount_003': 'Mount (only to carry an optic)', 'mod_mount_004': 'Mount (only to carry an optic)',
    'mod_tactical': 'Laser / light', 'mod_tactical_000': 'Laser / light', 'mod_tactical_001': 'Laser / light',
    'mod_tactical_002': 'Laser / light', 'mod_tactical_003': 'Laser / light',
    'mod_muzzle': 'Muzzle device (no suppressors)', 'mod_muzzle_000': 'Muzzle device (no suppressors)',
    'mod_stock_adapter': 'Stock adapter', 'mod_sight_rear': 'Rear sight',
}


def main():
    items = json.load(open(os.path.join(DB, 'templates', 'items.json'), encoding='utf-8'))
    names = json.load(open(os.path.join(DB, 'locales', 'global', 'en.json'), encoding='utf-8'))

    def name(tpl):
        return names.get(f'{tpl} ShortName') if False else names.get(f'{tpl} Name') or items.get(tpl, {}).get('_name', tpl)

    # Every item under each category (a slot's filter can name a category)
    children = defaultdict(list)
    for tpl, it in items.items():
        children[it.get('_parent', '')].append(tpl)

    def expand(ids):
        out, stack = set(), list(ids)
        while stack:
            t = stack.pop()
            it = items.get(t)
            if it is None:
                continue
            if it.get('_type') == 'Node':
                stack.extend(children[t])
            else:
                out.add(t)
        return out

    def compatible(slot):
        f = (slot.get('_props', {}).get('filters') or [{}])[0]
        allowed = expand(f.get('Filter', []))
        allowed -= expand(f.get('ExcludedFilter', []))
        return sorted(allowed, key=name)

    builds = json.load(open(BUILDS, encoding='utf-8'))
    rows = []
    for g in builds:
        if g.get('class') == 'wonder' or not g.get('base'):
            continue

        def walk(node, owner, path=()):
            tpl = node['tpl']
            it = items.get(tpl, {})
            fitted = {p['slot']: p for p in node.get('parts', [])}
            for slot in it.get('_props', {}).get('Slots', []) or []:
                sname = slot['_name']
                part = fitted.get(sname)
                options = compatible(slot)
                rule = 'CHANGE: ' + CHANGE[sname] if sname in CHANGE else 'DECIDE: ' + MAYBE[sname] if sname in MAYBE else 'LOCKED'
                rows.append(dict(gun=g['name'], gun_id=g['id'], cls=g.get('class', ''), on=name(tpl), slot=sname, path='/'.join(path + (sname,)),
                                 options_tpls=options, fitted_tpl=part['tpl'] if part else '',
                                 fitted=name(part['tpl']) if part else '(empty)', required=bool(slot.get('_required')),
                                 options=len(options), rule=rule, option_names='; '.join(name(o) for o in options)))
                if part:
                    walk(part, tpl, path + (sname,))

        walk(g['base'], None)

    # The game's list: per gun, its categories with a real choice, each slot by its path from the gun and its parts
    # (version 2: "guns" with their categories and their whole stock build by path; "parts": each part's own slots of
    # the kinds above, with the list of what fits there; "lists": those lists, shared)
    game = {}
    fitted_by_gun = {}
    for g in builds:
        if g.get('class') == 'wonder' or not g.get('base'):
            continue
        fitted = {}

        def fill(node, path=()):
            for part in node.get('parts', []):
                pp = path + (part['slot'],)
                fitted['/'.join(pp)] = part['tpl']
                fill(part, pp)

        fill(g['base'])
        fitted_by_gun[g['id']] = fitted
    for r in rows:
        cat = CATEGORY.get(r['slot'])
        if cat is None:
            continue
        enough = len(r['options_tpls']) >= (1 if cat == 'Optic' else 3)
        # A muzzle slot already holding a suppressor-only choice, a stock slot on a stock (a buffer tube's pad): only
        # the gun's own top-level choices count
        if not enough:
            continue
        g = game.setdefault(r['gun_id'], {'name': r['gun'], 'tpl': next(x['base']['tpl'] for x in builds if x['id'] == r['gun_id']),
                                          'categories': {}, 'fitted': fitted_by_gun.get(r['gun_id'], {})})
        g['categories'].setdefault(cat, []).append({'path': r['path'], 'fitted': r['fitted_tpl'], 'options': r['options_tpls']})

    # Every part a player could put on (from the guns' choices, then what fits on those, a few levels down), with its
    # own slots of the kinds above
    lists, list_ids, parts = {}, {}, {}

    def list_id(tpls):
        key = '|'.join(tpls)
        if key not in list_ids:
            list_ids[key] = 'L%d' % len(list_ids)
            lists[list_ids[key]] = tpls
        return list_ids[key]

    todo = [(t, 0) for g in game.values() for slots in g['categories'].values() for sl in slots for t in sl['options']]
    todo += [(t, 0) for g in game.values() for t in g['fitted'].values()]
    seen = set()
    while todo:
        tpl, depth = todo.pop()
        if tpl in seen or tpl not in items:
            continue
        seen.add(tpl)
        own = []
        for slot in items[tpl].get('_props', {}).get('Slots', []) or []:
            kind = child_kind(slot['_name'])
            if kind is None:
                continue
            options = compatible(slot)
            if not options:
                continue
            own.append({'id': slot['_name'], 'kind': kind, 'required': bool(slot.get('_required')), 'list': list_id(options)})
            if depth < 4:
                todo += [(o, depth + 1) for o in options]
        if own:
            parts[tpl] = {'slots': own}
    with open(GAME_JSON, 'w', encoding='utf-8') as f:
        json.dump({'version': 2, 'guns': game, 'parts': parts, 'lists': lists}, f, separators=(',', ':'))
    print('wrote', GAME_JSON, ':', len(game), 'guns,', len(parts), 'parts with slots,', len(lists), 'lists,',
          os.path.getsize(GAME_JSON) // 1024, 'KB')

    for r in rows:
        r.pop('options_tpls', None)
    os.makedirs(OUT, exist_ok=True)
    with open(os.path.join(OUT, 'attachments_table.csv'), 'w', newline='', encoding='utf-8') as f:
        w = csv.DictWriter(f, fieldnames=list(rows[0].keys()))
        w.writeheader()
        w.writerows(rows)

    with open(os.path.join(OUT, 'attachments_table.md'), 'w', encoding='utf-8') as f:
        f.write('# Zombies gun customisation: what each gun could change\n\n')
        f.write('Made by Kenner_ZM_Core `tools/gun_attachment_table.py` from our logged builds and SPT\'s item database. '
                'Every slot on each gun and on its fitted parts. **Options** = how many parts the game allows there.\n\n')
        f.write('## Proposed rules (to decide)\n\n'
                '- **CHANGE** (players pick): stock, pistol grip, foregrip, optic (on a rail the gun already has).\n'
                '- **DECIDE** (your call): mounts (only as far as needed to carry an optic), lasers and lights, muzzle devices '
                'without suppressors (a suppressor changes the sound and the PaP look), rear sights, stock adapters.\n'
                '- **LOCKED**: barrel, handguard, receiver, gas block, magazine, charging handle, front sight and anything '
                'else that changes what the gun is.\n'
                '- Unlocks at that gun\'s mastery level 10. A part swapped must not change the gun\'s mag size, fire modes, '
                'ammo or PaP build; the PaP build keeps its own parts plus the player\'s choices where its slots match.\n'
                '- Only parts already in the game (no new models); a choice list per slot, capped so it stays a short list '
                '(we pick the shortlist per gun).\n\n')
        by_gun = defaultdict(list)
        for r in rows:
            by_gun[(r['cls'], r['gun'])].append(r)
        totals = defaultdict(int)
        for (cls, gun), rs in sorted(by_gun.items()):
            f.write(f'## {gun} ({cls})\n\n| On | Slot | Fitted now | Options | Rule |\n|---|---|---|---|---|\n')
            for r in rs:
                f.write(f"| {r['on']} | `{r['slot']}` | {r['fitted']} | {r['options']} | {r['rule']} |\n")
                totals[r['rule'].split(':')[0]] += 1
            f.write('\n')
        f.write('## Totals\n\n' + '\n'.join(f'- {k}: {v} slots' for k, v in sorted(totals.items())) + '\n')
    print(f'wrote {len(rows)} slot rows for {len({r["gun"] for r in rows})} guns to {OUT}')


if __name__ == '__main__':
    main()
