"""Makes Thunder Wall's and Fireworks' sounds (data\\sounds) from scratch: synthesised here, nothing taken from any game.
Run again to change them; the same seed gives the same files.

The five types' HUD icons are BO3 art (hud\\zm_aat_deadwire.png, zm_aat_blastfurnace.png, zm_aat_turned.png,
zm_aat_thunderwall.png, zm_aat_fireworks.png) and are NOT made here, so this script never touches them."""
import math
import os
import wave

import numpy as np

DATA = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "data")
RATE = 48000
rng = np.random.default_rng(20261201)


# ---------- Sounds ----------

def band(noise, low, high):
    f = np.fft.rfft(noise)
    hz = np.fft.rfftfreq(len(noise), 1 / RATE)
    f *= np.exp(-((np.log2(np.maximum(hz, 1)) - math.log2(math.sqrt(low * high))) / (math.log2(high / low) / 2)) ** 2)
    out = np.fft.irfft(f, len(noise))
    return out / (np.abs(out).max() + 1e-9)


def noise(seconds):
    return rng.standard_normal(int(RATE * seconds))


def save(name, x, peak=0.85):
    x = x / (np.abs(x).max() + 1e-9) * peak
    fade = min(len(x), int(RATE * 0.02))
    x[-fade:] *= np.linspace(1, 0, fade)
    with wave.open(os.path.join(DATA, "sounds", name), "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes((x * 32767).astype("<i2").tobytes())


def pop(seconds, hz):
    t = np.arange(int(RATE * seconds)) / RATE
    thump = np.sin(2 * math.pi * hz * t * np.exp(-t * 3)) * np.exp(-t * 14)
    return thump + 0.7 * band(noise(seconds), 300, 4000)[:len(t)] * np.exp(-t * 18)


# Thunder Wall: a gust that swells and dies
def wind(seconds, shift):
    t = np.arange(int(RATE * seconds)) / RATE
    u = t / seconds
    low, high = band(noise(seconds), 120 * shift, 500 * shift), band(noise(seconds), 700 * shift, 2600 * shift)
    swell = np.minimum(1, u / 0.12) * (1 - u) ** 1.6
    return (low * (1 - u) + high * u) * swell * (1 + 0.35 * np.sin(2 * math.pi * (7 + 8 * u) * t))


# Fireworks: a hiss up, a pop, then crackles
def shell(shift):
    rise, rest = 0.45, 1.4
    t = np.arange(int(RATE * rise)) / RATE
    hiss = 0.35 * band(noise(rise), 1800 * shift, 6000 * shift)[:len(t)] * (0.3 + 0.7 * t / rise)
    after = np.zeros(int(RATE * rest))
    p = pop(0.6, 85 * shift)
    after[:len(p)] += p
    for _ in range(38):
        at = int(rng.uniform(0.12, rest - 0.1) * RATE)
        c = noise(0.02) * np.exp(-np.arange(int(RATE * 0.02)) / (RATE * 0.004))
        after[at:at + len(c)] += 0.09 * c * (1 - at / len(after))
    return np.concatenate([hiss, after])


if __name__ == "__main__":
    for i, shift in enumerate((1.0, 1.15)):
        save(f"zm_aat_thunderwall_{i}.wav", wind(1.3, shift))
        save(f"zm_aat_fireworks_{i}.wav", shell(shift))
    for i, hz in enumerate((190, 230, 270)):
        save(f"zm_aat_fireworks_spark_{i}.wav", pop(0.3, hz), 0.7)
    print("made 7 sounds (icons are BO3 art, left untouched)")
