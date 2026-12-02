"""
The challenge camos (user's picks, 2026-11-26) from the BO3 camo pack (Nkstuf's pictures):
-> data/lab/camo/ch_<id>.png (1024, tiling), ch_<id>_card.png (512, the menus), ch_<id>_s.png (spec from the picture).
Ids match server/ZombiesChallenges.cs and the client's ZombiesMastery.Camos.
Run: C:\\Git\\.venv\\Scripts\\python.exe -I tools\\make_challenge_camos.py
"""
import importlib.util
import os

import numpy as np
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
spec = importlib.util.spec_from_file_location('pack', os.path.join(HERE, 'make_pack_camos.py'))
pack = importlib.util.module_from_spec(spec)
spec.loader.exec_module(pack)

CAMOS = {
    # easy
    'integer': r'BO3 SP ZM MP\Integer.png',
    'bliss': r'BO3 SP ZM MP\Bliss.png',
    'burnt': r'BO3 SP ZM MP\Burnt.png',
    'violet': r'BO3 Supply Drops\Violet.png',
    'sunshine': r'BO3 Supply Drops\Sunshine.png',
    'heat': r'BO3 Supply Drops\Heat.png',
    'inferno': r'BO3 Supply Drops\Inferno.png',
    'lavalamp': r'BO3 Supply Drops\Lavalamp.png',
    # medium
    'ardent': r'BO3 SP ZM MP\Ardent.png',
    'chameleon': r'BO3 SP ZM MP\Chameleon.png',
    'mummy': r'Fun\Mummy.png',
    'etching': r'Random\BO3_etching.png',
    'artofwar': r'Random\BO3_artofwarblackred.png',
    'patricks': r'Fun\Patricks.png',
    'ice': r'Random\BO3_ice.png',
    # hard
    'lightning': r'Fun\Lightning.png',
    'marble': r'Gems n Rocks\White_Marble.png',
    'pearl': r'Gems n Rocks\Pearl.png',
    'glitterblue': r'Metal\Glitter_Blue.png',
    'solar': r'Fun\Solar.png',
    # the last one
    'section9': r'Random\BO3_section9color.png',
}


# The per-gun challenge camos (BO3's own gun camos; user, 2026-11-26: "challenges per gun ... only usable per gun")
GUN_CAMOS = {
    'jungle': r'BO3 SP ZM MP\Jungle.png', 'flectarn': r'BO3 SP ZM MP\Flectran.png', 'huntsman': r'BO3 SP ZM MP\Huntsman.png',
    'woodlums': r'BO3 SP ZM MP\Woodlums.png', 'contagious': r'BO3 SP ZM MP\Contagious.png', 'fear': r'BO3 SP ZM MP\Fear.png',
    'wmd': r'BO3 SP ZM MP\WMD.png', 'mindful': r'BO3 SP ZM MP\Mindful.png', 'dante': r'BO3 SP ZM MP\Dante.png',
}


def main():
    os.makedirs(pack.CAMO, exist_ok=True)
    for cid, rel in list(CAMOS.items()) + [('gc_' + k, v) for k, v in GUN_CAMOS.items()]:
        rgb = pack.load(rel)
        name = cid if cid.startswith('gc_') else 'ch_' + cid
        pack.save_rgb(os.path.join(pack.CAMO, name + '.png'), rgb)
        small = np.asarray(Image.fromarray(rgb.astype(np.uint8)).resize((512, 512), Image.LANCZOS)).astype(np.float64)
        pack.save_rgb(os.path.join(pack.CAMO, name + '_card.png'), pack.card(small))
        pack.save_grey(os.path.join(pack.CAMO, name + '_s.png'), pack.spec_from(rgb, 0.8))
        print(name, rel)


if __name__ == '__main__':
    main()
