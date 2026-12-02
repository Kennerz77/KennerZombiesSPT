"""Dr. K's Lab: every upgrade node and shop item -> data/lab.json (read by the client to draw the Lab, and by the
server mod to check costs, requirements and limits before it spends any Dr. K points). Edit the tables here, run
`python -I tools/make_lab_data.py`, rebuild (the csproj copies lab.json to the plugin and the server mod).

Node kinds:
  buy     bought once for its cost, needs every node in "requires"
  choice  one of a group ("group"): the first one picked costs the group's cost (on each node), switching after is free;
          the picked one is the active one, the others grey out
  toggle  free once its "requires" are bought; switched on / off freely ("on": on until it's switched off)
  included  comes with its "requires", nothing to press; in use while the toggle named by its "group" is on
  pick    each one bought on its own (cost 0 = had from the start); of the ones owned in its group, one is in use
          (Utility's lethal grenade: Frag / Semtex / Flashbang)
  wip     shown, can't be bought yet ("coming soon")
x / y: where the hexagon sits in its tree (columns left to right, rows up and down from the middle).
Costs in Dr. K points (a median real match earns about 650; user 2026-11-26).
"""
import json, os

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "..", "data", "lab.json")

TIER_COSTS = [300, 700, 1500, 2500]
CAP_COST = 4000

# ---------------------------------------------------------------- Pack-a-Punch (user's diagram, 2026-11-26)
PAP = [
    dict(id="pap_bargain", kind="buy", x=0, y=0, cost=750, icon="tag", name="Bargain Bin",
         desc="Pack-a-Punch costs 4,000 points instead of 5,000."),
    dict(id="pap_camo", kind="buy", x=1, y=0, cost=1000, requires=["pap_bargain"], icon="palette", name="Paint Job",
         desc="Pick the camo your Pack-a-Punched guns wear. Your pick also puts its own machine in your matches (in co-op, everyone sees their own)."),
    dict(id="pap_classic", kind="choice", group="pap_camo_pick", x=2, y=-1, cost=0, requires=["pap_camo"], icon="circuit", name="Classic Circuits",
         desc="The classic red circuit camo, and the classic Pack-a-Punch machine."),
    dict(id="pap_origins", kind="choice", group="pap_camo_pick", x=2, y=1, cost=0, requires=["pap_camo"], icon="crystal", name="Excavation Site",
         desc="Origins' blue crystal and metal plating, and the Origins machine."),
    dict(id="pap_mag", kind="buy", x=3, y=0, cost=2000, requires=["pap_camo"], icon="mag", name="Deep Pockets",
         desc="Pack-a-Punched guns carry one more magazine in reserve."),
    # One buy-and-toggle node (user, 2026-12-01): unlock it, then switch all alternate ammo on or off on the same hexagon.
    # The five types are always all in the mix; on by default once bought (StartsOn).
    dict(id="pap_ammo", kind="buytoggle", on=True, x=4, y=0, cost=3500, requires=["pap_mag"], icon="bullet", name="Alternate Ammo",
         desc="Unlocks all five special ammo types, then switches them on or off on this same hexagon. Re-packing a Pack-a-Punched gun (2,500 points) loads one of them at random. The first Pack-a-Punch never gives one. A re-pack never refills the gun."),
    dict(id="pap_deadwire", kind="included", group="pap_ammo", x=5, y=-1, requires=["pap_ammo"], icon="bolt", name="Dead Wire",
         desc="Hits can send a current through the zombie and up to 8 more near it, killing them all."),
    dict(id="pap_blast", kind="included", group="pap_ammo", x=5, y=0, requires=["pap_ammo"], icon="flame", name="Blast Furnace",
         desc="Hits can set the zombie and those near it ablaze. The one you hit dies at once, the others burn to death."),
    dict(id="pap_turned", kind="included", group="pap_ammo", x=5, y=1, requires=["pap_ammo"], icon="skull", name="Turned",
         desc="A zombie you hit can turn and fight for you for a while. One at a time, and nobody can hurt it."),
    dict(id="pap_thunderwall", kind="included", group="pap_ammo", x=4, y=-1, requires=["pap_ammo"], icon="wing", name="Thunder Wall",
         desc="Hits can set off a short-range blast that kills the zombies close by and throws them into the air."),
    dict(id="pap_fireworks", kind="included", group="pap_ammo", x=3, y=-1, requires=["pap_ammo"], icon="burst", name="Fireworks",
         desc="Hits can burst the zombies close by, then a copy of your gun spins in the air and shoots more it can see."),
]

# ---------------------------------------------------------------- Perks: 4 tiers in a row, then a choice of 2
# (id, machine name, [(icon, name, desc) x4], [(icon, name, desc) x2])
PERKS = [
    ("jugg", "Jugger-Nog", [
        ("clock", "Thick Skin", "Your health starts coming back a second sooner after a hit."),
        ("heart", "Iron Gut", "Your health comes back 25% faster."),
        ("shield", "Shrug It Off", "The first slap you take each round does nothing."),
        ("plus", "Built Like a Tank", "50 more health on top of Jugger-Nog's 100."),
    ], [
        ("burst", "Stone Wall", "Once a round, a hit that would down you knocks back every zombie round you instead."),
        ("drop", "Second Wind", "Every kill gives you 15 health back."),
    ]),
    ("speed", "Speed Cola", [
        ("clock", "Quick Hands", "Reloads another 10% faster."),
        ("swap", "Fast Swap", "Swap guns 25% faster."),
        ("hammer", "Handyman", "Rebuild boards and use the box faster."),
        ("cross", "Rapid Response", "Revive teammates 25% faster."),
    ], [
        ("mag", "Speed Loader", "Reloads from an empty mag are 30% faster."),
        ("swap", "Hot Swap", "A gun you swap away from reloads itself after a few seconds."),
    ]),
    ("dtap", "Double Tap Root Beer", [
        ("bullet", "Itchy Trigger", "+5% fire rate on top."),
        ("arrow", "Punch Through", "Bullets go through one zombie."),
        ("burst", "Heavy Rounds", "+10% damage."),
        ("star", "All Guns Blazing", "The fire rate bonus works on wonder weapons too."),
    ], [
        ("bullet", "Double Tap 2.0", "Every bullet counts twice, as in the original."),
        ("skull", "Chain Shot", "Headshot kills hurt the zombie behind."),
    ]),
    ("stamin", "Stamin-Up", [
        ("wing", "Light Feet", "Sprint 5% faster."),
        ("drop", "Second Lungs", "Stamina comes back faster."),
        ("crosshair", "Slide Step", "Aim faster out of a sprint."),
        ("shield", "Fight or Flight", "Getting slapped gives you a 2-second burst of speed and a full stamina bar (10 seconds between)."),
    ], [
        # User, 2026-11-26: Marathon is a capstone; the other one is more sprint speed (walking speed stays as it is)
        ("wing", "Marathon", "Sprint as long as you like."),
        ("bolt", "Speed Demon", "Sprint another 12% faster. Walking speed stays as it is."),
    ]),
    ("revive", "Quick Revive", [
        # Every one works solo too (user, 2026-11-26)
        ("clock", "Steady Hands", "Revive teammates 15% faster. Solo: your self-revive gets you up 15% sooner."),
        ("heart", "Patch Up", "After any revive (a teammate's or your own), your health starts coming back sooner."),
        ("plus", "Second Chance", "Solo: one more self-revive. Co-op: teammates you revive keep one of their perks."),
        ("cross", "Field Medic", "Anyone getting up from a revive (you too, solo) gets up at full health and can't be slapped for 3 seconds."),
    ], [
        ("wing", "Rally", "Getting up from a revive gives a burst of speed: to you, and to the teammate who helped."),
        ("flame", "Phoenix", "Once a match you get back up on your own, in co-op too. Solo: your last self-revive keeps your perks."),
    ]),
    ("deadshot", "Deadshot Daiquiri", [
        ("crosshair", "Steady Aim", "Less weapon sway."),
        ("tag", "Bullseye", "+10 points per headshot kill."),
        ("skull", "Precision", "+15% headshot damage."),
        ("arrow", "Snap Aim", "Aim down sights faster."),
    ], [
        ("burst", "Executioner", "Headshot kills burst, hurting the zombies round them."),
        ("bullet", "Lucky Shot", "Headshots can put a round back in the mag."),
    ]),
    ("mule", "Mule Kick", [
        ("mag", "Packrat", "Your third gun carries one more magazine in reserve."),
        ("swap", "Quick Draw", "Swapping to and from your third gun is faster."),
        ("shield", "Keep It", "Keep your third gun when you go down."),
        ("plus", "Spare Mag", "Every gun carries one more magazine in reserve."),
    ], [
        ("drop", "Never Empty", "Your third gun slowly refills its reserve."),
        ("star", "Lucky Pull", "Guns from the box come with a full extra reserve."),
    ]),
    ("widow", "Widow's Wine", [
        ("clock", "Sticky Situation", "Webs hold zombies 2 seconds longer."),
        ("web", "Big Web", "Webs reach 25% further."),
        ("plus", "Spare Silk", "Start each round with up to 3 Widow's grenades."),
        ("skull", "Venom", "Webbed zombies take 15% more damage."),
    ], [
        ("web", "Black Widow", "Every slap webs the zombies round you, grenade or not (a short wait between)."),
        ("heart", "Kiss of Death", "Widow's Kisses drop twice as often."),
    ]),
    # (decided 2026-11-26: the user asked for PHD's upgrades; EFT has no dive, so falls, explosives and prone)
    ("phd", "PHD Flopper", [
        ("drop", "Shock Absorber", "Landing from any fall over 1.5 m sets off a blast round you."),
        ("shield", "Hardened", "Every third slap from a zombie sets off a weak blast round you."),
        ("plus", "Demolitionist", "Carry one more grenade, and explosive kills give 10 more points."),
        ("burst", "Splash Zone", "Your explosions reach 25% wider."),
    ], [
        ("burst", "Nuclear Flop", "Going prone straight from a sprint sets off a big blast round you (10 seconds between)."),
        ("skull", "Chain Reaction", "Explosive kills have a 25% chance to blow the zombie up too, and that can chain."),
    ]),
]


# Still to be worked out with the user (2026-11-26: "PHD already does that type of thing"): shown, not for sale yet
WIP_TREES = set()


def perk_tree(pid, tiers, caps):
    nodes = []
    prev = None
    for i, (icon, name, desc) in enumerate(tiers):
        n = dict(id=f"{pid}_t{i + 1}", kind="buy", x=i, y=0, cost=TIER_COSTS[i], icon=icon, name=name, desc=desc)
        # The zombies player level opens the top of each tree (user, 2026-11-26: "players can do more with their k
        # points as they lvl up"): the fourth tier at level 10, the capstones at level 20
        if i == 3:
            n["level"] = 10
        if prev:
            n["requires"] = [prev]
        nodes.append(n)
        prev = n["id"]
    for j, (icon, name, desc) in enumerate(caps):
        nodes.append(dict(id=f"{pid}_cap{'ab'[j]}", kind="choice", group=f"{pid}_cap", x=4, y=-1 if j == 0 else 1,
                          cost=CAP_COST, requires=[prev], icon=icon, name=name, desc=desc, capstone=True, level=20))
    if pid in WIP_TREES:
        for n in nodes:
            n["kind"] = "wip"
            n["desc"] = "Dr. K is still working this one out. Coming soon."
    return nodes


# ---------------------------------------------------------------- Utility (user, 2026-11-26)
# The lethal grenade you carry: one of the ones you own. Widow's Wine still turns hand grenades into Widow's grenades
UTILITY = [
    dict(id="util_frag", kind="pick", group="util_lethal", x=0, y=-1, cost=0, icon="burst", name="Frag Out",
         desc="The classic M67 frag grenade. Yours from the start."),
    dict(id="util_semtex", kind="pick", group="util_lethal", x=0, y=0, cost=2000, icon="semtex", name="Sticky Fingers",
         desc="Semtex instead of M67s: it sticks to whatever it hits, zombies too, and goes off a moment later."),
    dict(id="util_flash", kind="pick", group="util_lethal", x=0, y=1, cost=2000, icon="flash", name="Lights Out",
         desc="Flashbangs instead of M67s: no blast, but every zombie caught in the flash is stunned on the spot for a few seconds. You and your team aren't blinded."),
    dict(id="util_more", kind="wip", x=1.5, y=0, cost=0, icon="plus", name="More on the Way",
         desc="Dr. K has more gadgets on his workbench. Coming soon."),
]


# ---------------------------------------------------------------- The shop (PMC rewards; user, 2026-11-26)
# PMC rewards are time-gated (limit per period); perk bottles aren't. Everything you can take arrives by mail; PMC XP
# goes straight onto the profile. Rates: a median match (~650 points) = about 13,000 PMC XP or ~110,000 roubles
BOTTLES = [("jugg", "Jugger-Nog", "6a7f9e4b0c0a115000000b01"), ("speed", "Speed Cola", "6a7f9e4b0c0a115000000b02"),
           ("dtap", "Double Tap Root Beer", "6a7f9e4b0c0a115000000b03"), ("deadshot", "Deadshot Daiquiri", "6a7f9e4b0c0a115000000b04"),
           ("stamin", "Stamin-Up", "6a7f9e4b0c0a115000000b05"), ("revive", "Quick Revive", "6a7f9e4b0c0a115000000b06"),
           ("mule", "Mule Kick", "6a7f9e4b0c0a115000000b07"), ("widow", "Widow's Wine", "6a7f9e4b0c0a115000000b08"),
           ("phd", "PHD Flopper", "6a7f9e4b0c0a115000000b09")]

SHOP = [
    dict(id="xp_notes", kind="xp", amount=5000, cost=250, limit=3, period=60, icon="book", name="Field Notes",
         desc="5,000 experience for your PMC, straight onto your profile."),
    dict(id="xp_thesis", kind="xp", amount=25000, cost=1200, limit=1, period=180, icon="star", name="Dr. K's Thesis",
         desc="25,000 experience for your PMC, straight onto your profile."),
    dict(id="rub_grant", kind="roubles", amount=50000, cost=300, limit=3, period=60, icon="coin", name="Research Grant",
         desc="50,000 roubles for your PMC, sent to you by mail."),
] + [dict(id=f"bottle_{pid}", kind="item", tpl=tpl, amount=1, cost=450, limit=0, period=0, icon="bottle", perk=pid, name=name,
          desc=f"A bottle of {name} for your PMC, sent by mail. Take it into a normal raid and drink it there: it lasts that raid.")
       for pid, name, tpl in BOTTLES]


def main():
    trees = [dict(id="pap", name="Pack-a-Punch", machine="pap", nodes=PAP),
             dict(id="utility", name="Lethal Grenade", machine="", nodes=UTILITY)]
    for pid, name, tiers, caps in PERKS:
        trees.append(dict(id=pid, name=name, machine=pid, perk=True, nodes=perk_tree(pid, tiers, caps)))
    data = dict(version=1, trees=trees, shop=SHOP)
    ids = [n["id"] for t in trees for n in t["nodes"]] + [s["id"] for s in SHOP]
    assert len(ids) == len(set(ids)), "duplicate id"
    with open(OUT, "w", encoding="utf-8") as fh:
        json.dump(data, fh, indent=1, ensure_ascii=False)
    total = sum(n.get("cost", 0) for t in trees for n in t["nodes"] if n["kind"] in ("buy", "pick")) + sum(
        t["nodes"][-1]["cost"] for t in trees if t.get("perk") and t["nodes"][-1]["kind"] != "wip")
    print(f"wrote {OUT}: {len(trees)} trees, {sum(len(t['nodes']) for t in trees)} nodes, {len(SHOP)} shop items; everything costs {total:,} points")


if __name__ == "__main__":
    main()
