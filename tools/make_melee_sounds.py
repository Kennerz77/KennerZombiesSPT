"""
The arcade melee's sounds (user, 2026-11-26: the knife without EFT's quick knife): a fast whoosh for the swing and a
meaty thud for the hit, three of each, a little different. Made from noise (our BO3 export has no knife sounds; real
ones can replace these files later, same names). -> data/sounds/zm_melee_swing_0..2.wav, zm_melee_hit_0..2.wav
Run: C:\\Git\\.venv\\Scripts\\python.exe -I tools\\make_melee_sounds.py

SUPERSEDED 2026-11-27: the files are now BO3's own zombies knife sounds (user: "a proper knifing sound from bo3"):
zm_common knife_new\\swing\\knife_swing\\knife_whoosh_00..02 -> zm_melee_swing_0..2, knife_new\\hits_2\\knife_blade_imp_00..02
-> zm_melee_hit_0..2 (99_Tools\\bo3_sab_extract.py, silence trimmed, 48 kHz mono). Running this overwrites them.
"""
import os
import wave

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, '..', 'data', 'sounds')
RATE = 44100


def save(name, x):
    x = np.clip(x / max(1e-6, np.abs(x).max()) * 0.85, -1, 1)
    with wave.open(os.path.join(OUT, name + '.wav'), 'wb') as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes((x * 32767).astype(np.int16).tobytes())


def bandpass(noise, lo, hi):
    f = np.fft.rfft(noise)
    freqs = np.fft.rfftfreq(len(noise), 1 / RATE)
    f[(freqs < lo) | (freqs > hi)] = 0
    return np.fft.irfft(f, len(noise))


def swing(seed):
    rng = np.random.default_rng(seed)
    n = int(RATE * 0.2)
    t = np.arange(n) / RATE
    out = np.zeros(n)
    # A sweep of band-passed noise rising then falling: air past the blade
    chunk = 512
    noise = rng.normal(0, 1, n)
    for i in range(0, n, chunk):
        u = i / n
        centre = 700 + 2600 * np.sin(np.pi * u) ** 1.5
        seg = bandpass(noise[i:i + chunk * 2], centre * 0.6, centre * 1.5)[:chunk]
        out[i:i + len(seg)] += seg[:min(chunk, n - i)]
    env = np.sin(np.pi * np.clip(t / 0.2, 0, 1)) ** 2 * np.exp(-t * 4)
    return out * env


def hit(seed):
    rng = np.random.default_rng(seed + 50)
    n = int(RATE * 0.22)
    t = np.arange(n) / RATE
    # A low thump (falling pitch) and a short wet crunch over it
    f0 = 95 + seed * 12
    thump = np.sin(2 * np.pi * (f0 * t - 120 * t * t)) * np.exp(-t * 28)
    crunch = bandpass(rng.normal(0, 1, n), 900, 4200) * np.exp(-t * 55) * 0.6
    smack = bandpass(rng.normal(0, 1, n), 200, 900) * np.exp(-t * 40) * 0.8
    return thump * 1.3 + crunch + smack


def main():
    os.makedirs(OUT, exist_ok=True)
    for i in range(3):
        save(f'zm_melee_swing_{i}', swing(i))
        save(f'zm_melee_hit_{i}', hit(i))
    print('melee sounds: 3 swings, 3 hits')


if __name__ == '__main__':
    main()
