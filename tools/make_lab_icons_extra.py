"""
Dr. K's Lab section icons (user, 2026-11-26): Pack-a-Punch's machine outline (was a lightning bolt), Utility's
grenade (was a plus), Perks' Juggernog machine outline (was a bottle). White, 128 px, drawn with make_lab_art.py's
helpers. -> data/lab/icons/pap_machine.png, grenade.png, perk_machine.png
Run: C:\\Git\\.venv\\Scripts\\python.exe -I tools\\make_lab_icons_extra.py
"""
import importlib.util
import os

HERE = os.path.dirname(os.path.abspath(__file__))
spec = importlib.util.spec_from_file_location('lab_art', os.path.join(HERE, 'make_lab_art.py'))
art = importlib.util.module_from_spec(spec)
spec.loader.exec_module(art)
W, P, line, ring, disc = art.W, art.P, art.line, art.ring, art.disc
CLEAR = (255, 255, 255, 0)
LW = 7


def pap_machine(d, n, u):
    # The classic Pack-a-Punch (user, 2026-11-26: "the default pap machine not origins"): the sign on its neck, the
    # angular frame with its side fins, the wide mouth with three rollers in it, short splayed legs
    d.rounded_rectangle(P(u, [(32, 8), (96, 28)]), radius=u(8), outline=W, width=int(u(6)))
    d.rectangle(P(u, [(58, 28), (70, 44)]), fill=W)
    line(d, u, [(8, 56), (22, 44), (106, 44), (120, 56), (108, 98), (20, 98), (8, 56)], LW)
    d.rounded_rectangle(P(u, [(26, 56), (102, 88)]), radius=u(5), outline=W, width=int(u(5)))
    for x in (32, 55, 78):
        d.rounded_rectangle(P(u, [(x, 61), (x + 18, 83)]), radius=u(5), fill=W)
    line(d, u, [(30, 98), (22, 118)], LW)
    line(d, u, [(98, 98), (106, 118)], LW)


def grenade(d, n, u):
    # A frag grenade: the ribbed body, the fuse head, the lever down its side and the pin's ring
    d.ellipse(P(u, [(30, 40), (94, 118)]), fill=W)
    for y in (60, 79, 98):
        d.line(P(u, [(30, y), (94, y)]), fill=CLEAR, width=int(u(4)))
    d.line(P(u, [(62, 40), (62, 118)]), fill=CLEAR, width=int(u(4)))
    d.rounded_rectangle(P(u, [(46, 22), (78, 44)]), radius=u(4), fill=W)
    line(d, u, [(78, 26), (96, 32), (98, 70)], 7)
    ring(d, u, 38, 22, 11, 6)


def perk_machine(d, n, u):
    # Juggernog as it stands (user, 2026-11-26, his screenshot): the round lamp with its little side ears on a short
    # stem, the tall cabinet with rounded shoulders, the label across its top half, the door below with its coin panel
    # and the drink slot
    ring(d, u, 64, 17, 12, 6)
    disc(d, u, 64, 17, 5)
    d.rectangle(P(u, [(48, 14), (52, 20)]), fill=W)
    d.rectangle(P(u, [(76, 14), (80, 20)]), fill=W)
    d.rectangle(P(u, [(60, 28), (68, 36)]), fill=W)
    d.rounded_rectangle(P(u, [(34, 36), (94, 124)]), radius=u(14), outline=W, width=int(u(LW)))
    d.rounded_rectangle(P(u, [(41, 43), (87, 66)]), radius=u(8), fill=W)
    d.line(P(u, [(46, 60), (82, 49)]), fill=CLEAR, width=int(u(4)))
    d.rounded_rectangle(P(u, [(46, 72), (82, 118)]), radius=u(4), outline=W, width=int(u(5)))
    d.rectangle(P(u, [(52, 77), (76, 87)]), fill=W)
    d.rectangle(P(u, [(57, 98), (71, 103)]), fill=W)


def soldier(d, n, u):
    # A soldier's bust in silhouette (the main menu's PMC button): combat helmet with ear guards and a night-vision
    # mount, the face below it, shoulders in a plate carrier with three mag pouches, a rifle sling across
    d.chord(P(u, [(32, 8), (96, 72)]), 180, 360, fill=W)
    d.rectangle(P(u, [(32, 38), (44, 58)]), fill=W)
    d.rectangle(P(u, [(84, 38), (96, 58)]), fill=W)
    d.rectangle(P(u, [(58, 10), (70, 22)]), fill=CLEAR)
    d.rectangle(P(u, [(60, 12), (68, 20)]), fill=W)
    d.line(P(u, [(36, 32), (92, 32)]), fill=CLEAR, width=int(u(3)))
    d.ellipse(P(u, [(47, 36), (81, 74)]), fill=W)
    d.polygon(P(u, [(56, 70), (72, 70), (74, 80), (54, 80)]), fill=W)
    d.rounded_rectangle(P(u, [(12, 80), (116, 128)]), radius=u(24), fill=W)
    for x in (36, 56, 76):
        d.rectangle(P(u, [(x, 98), (x + 16, 116)]), outline=CLEAR, width=int(u(3)))
    d.line(P(u, [(22, 86), (106, 128)]), fill=CLEAR, width=int(u(4)))


def main():
    # soldier.png is the user's own picture now (tools/art/soldier_source.png, made white on clear)
    art.icon('pap_machine', pap_machine)
    art.icon('grenade', grenade)
    art.icon('perk_machine', perk_machine)
    print('icons: pap_machine, grenade, perk_machine')


if __name__ == '__main__':
    main()
