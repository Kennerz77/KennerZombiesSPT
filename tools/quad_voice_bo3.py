"""The Nova 6 crawlers' real voices, out of an installed Black Ops III's own sound banks.

    python quad_voice_bo3.py            writes data\\sounds\\zm_quad_vox_*, zm_quad_attack_*, zm_quad_death_*, zm_quad_roar_*

No export names them: Greyhound's list doesn't have them and Kino's own alias table doesn't use them. The banks store a
hash of each sound's path (h = 0x1505, then h * 0x1003F + letter, over the lower case path). The folder was found
(2026-12-14) as the one hash from which both "attack\\vox_quad_attack_NN" and "ambient\\vox_quad_ambient_NN" lead to
unnamed sounds; "death\\vox_quad_death_NN" then matched too. The folder's own name is still unknown and isn't needed.
They sit in the zm_*_patch banks of every Zombies Chronicles map.
"""
import os
import subprocess
import sys
import wave

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "..", "..", "99_Tools"))
import bo3_sab_extract as bo3

OUT = os.path.join(HERE, "..", "data", "sounds")
BANK = os.path.join(bo3.BO3_SND, "zm_theater_patch.all.sabl")
LEVEL = -16
FOLDER = 0xE012280A  # without its last backslash


def key(path):
    h = FOLDER
    for c in path.encode():
        h = (h * 0x1003F + c) & 0xFFFFFFFF
    return h


def main():
    entries = {e[0]: e for e in bo3.read_bank(BANK)}

    def sound(kind, i):
        return entries.get(key(f"\\{kind}\\vox_quad_{kind}_{i:02d}.ln100.pc.snd"))

    def write(entry, name):
        with open(BANK, "rb") as f:
            f.seek(entry[3])
            flac = f.read(entry[1])
        raw = subprocess.run([bo3.ffmpeg(), "-v", "error", "-i", "-", "-ac", "1", "-ar", "48000", "-f", "s16le", "-"],
                             input=flac, check=True, capture_output=True).stdout
        x = np.frombuffer(raw, "<i2") / 32768
        # BO3's takes run from -28 to -13 dB (its mixer evens them out): the quiet ones come up by 10 dB at most, the
        # peaks are rounded off over 0.7
        gain = 10 ** (min(10, max(0, LEVEL - 20 * np.log10(np.sqrt((x * x).mean()) + 1e-9))) / 20)
        x = x * gain
        over = np.abs(x) > 0.7
        x[over] = np.sign(x[over]) * (0.7 + 0.28 * np.tanh((np.abs(x[over]) - 0.7) / 0.28))
        with wave.open(os.path.join(OUT, name + ".wav"), "wb") as w:
            w.setnchannels(1)
            w.setsampwidth(2)
            w.setframerate(48000)
            w.writeframes((x * 32767).astype("<i2").tobytes())
        print(f"{name}.wav  {entry[2] / 48000:.2f} s")

    sets = {}
    for kind, ours in (("ambient", "vox"), ("attack", "attack"), ("death", "death")):
        sets[kind] = [e for e in (sound(kind, i) for i in range(40)) if e]
        for i, e in enumerate(sets[kind]):
            write(e, f"zm_quad_{ours}_{i}")
    # The roar when one comes through a ceiling: BO3 has none, so the five longest attack screams
    for i, e in enumerate(sorted(sets["attack"], key=lambda e: -e[2])[:5]):
        write(e, f"zm_quad_roar_{i}")
    # The far screech when the power comes on: the longest of their own calls
    write(max(sets["ambient"], key=lambda e: e[2]), "zm_quad_screech")


main()
