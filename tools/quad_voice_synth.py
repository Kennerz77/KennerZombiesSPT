"""Builds the Nova 6 crawler's own voice and the ceiling-break roars.

BO3's quad voice is in Kino's unnamed sound bank and cannot be found by name, so this
makes a creature voice from the core's zombie and hellhound sounds, changed enough that
it no longer sounds like a pitched-up zombie:
  - an upward frequency shift (not a pitch shift), which makes the harmonics inharmonic;
  - ring modulation for a throat rasp, a detuned second voice, a chitter of clicks;
  - a breathy hiss that follows the voice, a hound snarl underneath;
  - soft clipping and a short room.

Writes into data/sounds (48 kHz mono 16-bit):
  zm_quad_vox_0..14, zm_quad_attack_0..7, zm_quad_death_0..5, zm_quad_roar_0..4,
  zm_quad_screech (the power-on scream heard across the map).
The stand-ins these replace are kept in sounds_unused/quad_standin_20261212.

Run: python tools/quad_voice_synth.py   (from the core folder; needs numpy)
"""
import os, sys, wave, glob
import numpy as np

SR = 48000
HERE = os.path.dirname(os.path.abspath(__file__))
SND = os.path.join(HERE, "..", "data", "sounds")
rng = np.random.default_rng(612)


def rd(name):
    with wave.open(os.path.join(SND, name + ".wav")) as w:
        assert w.getframerate() == SR and w.getsampwidth() == 2
        a = np.frombuffer(w.readframes(w.getnframes()), np.int16).astype(np.float64) / 32768
        if w.getnchannels() > 1:
            a = a.reshape(-1, w.getnchannels()).mean(1)
    return a


def wr(name, x):
    x = np.clip(x, -1, 1)
    with wave.open(os.path.join(SND, name + ".wav"), "wb") as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(SR)
        w.writeframes((x * 32767).astype(np.int16).tobytes())


def family(prefix):
    fs = sorted(glob.glob(os.path.join(SND, prefix + "_*.wav")))
    return [os.path.basename(f)[:-4] for f in fs]


def resample(x, ratio):
    """ratio > 1: higher and shorter."""
    n = int(len(x) / ratio)
    return np.interp(np.arange(n) * ratio, np.arange(len(x)), x)


def analytic(x):
    n = len(x)
    X = np.fft.fft(x)
    h = np.zeros(n)
    h[0] = 1
    if n % 2 == 0:
        h[n // 2] = 1; h[1:n // 2] = 2
    else:
        h[1:(n + 1) // 2] = 2
    return np.fft.ifft(X * h)


def fshift(x, hz):
    """Frequency shift; hz may be a number or a per-sample array."""
    hz = np.broadcast_to(np.asarray(hz, float), x.shape)
    ph = 2 * np.pi * np.cumsum(hz) / SR
    return np.real(analytic(x) * np.exp(1j * ph))


def unit(x):
    """Scale to rms 1."""
    return x / (np.sqrt((x ** 2).mean()) + 1e-9)


def band(x, lo, hi):
    X = np.fft.rfft(x)
    f = np.fft.rfftfreq(len(x), 1 / SR)
    m = np.ones_like(f)
    if lo > 0:
        m *= 1 / (1 + (lo / np.maximum(f, 1)) ** 4)
    if hi > 0:
        m *= 1 / (1 + (f / hi) ** 4)
    return np.fft.irfft(X * m, len(x))


def env(x, ms=15):
    k = max(1, int(SR * ms / 1000))
    e = np.sqrt(np.convolve(x * x, np.ones(k) / k, "same"))
    return e / (e.max() + 1e-9)


def conv(x, ir):
    n = len(x) + len(ir) - 1
    N = 1 << (n - 1).bit_length()
    return np.fft.irfft(np.fft.rfft(x, N) * np.fft.rfft(ir, N), N)[:n]


def room(x, t60, mix, lo=200, hi=7000):
    n = int(SR * t60 * 1.1)
    t = np.arange(n) / SR
    ir = band(rng.standard_normal(n), lo, hi) * np.exp(-6.9 * t / t60)
    ir[: int(SR * 0.012)] = 0  # pre-delay
    ir /= np.sqrt((ir ** 2).sum())
    wet = conv(x, ir)
    out = np.zeros(len(wet))
    out[: len(x)] += x * (1 - mix)
    out += wet * mix * 1.6
    # trim the silent tail
    e = env(out, 30)
    last = np.nonzero(e > 0.004)[0]
    return out[: last[-1] + 1] if len(last) else out


def ring(x, f, depth):
    t = np.arange(len(x)) / SR
    wob = f * (1 + 0.08 * np.sin(2 * np.pi * 3.1 * t + rng.uniform(0, 6)))
    return x * (1 - depth + depth * np.sin(2 * np.pi * np.cumsum(wob) / SR))


def chitter(n, e, rate, lo=1800, hi=4200, amt=1.0):
    """Insect-like clicks, denser where the voice is loud."""
    out = np.zeros(n)
    t = 0
    while t < n:
        t += int(SR / rate * rng.uniform(0.5, 1.5))
        if t >= n:
            break
        if e[t] < 0.15 or rng.random() > e[t] * 1.3:
            continue
        L = int(SR * rng.uniform(0.004, 0.012))
        tt = np.arange(L) / SR
        f = rng.uniform(lo, hi)
        click = np.sin(2 * np.pi * f * tt) * np.exp(-tt * rng.uniform(350, 700))
        end = min(n, t + L)
        out[t:end] += click[: end - t] * e[t] * amt
    return out


def gurgle(dur, amt=1.0, f0=(250, 700)):
    n = int(SR * dur)
    out = np.zeros(n)
    t = 0
    while t < n:
        t += int(SR * rng.uniform(0.012, 0.05))
        L = int(SR * rng.uniform(0.02, 0.06))
        if t + L >= n:
            break
        tt = np.arange(L) / SR
        f = rng.uniform(*f0)
        sweep = f * (1 + tt * rng.uniform(4, 12))
        b = np.sin(2 * np.pi * np.cumsum(sweep) / SR) * np.sin(np.pi * tt / tt[-1]) ** 2
        out[t:t + L] += b * rng.uniform(0.4, 1)
    fade = np.linspace(1, 0, n) ** 1.5
    return out * fade * amt


def soft(x, drive):
    return np.tanh(x * drive) / np.tanh(drive)


def level(x, rms=0.26, peak=0.97):
    x = x - x.mean()
    r = np.sqrt((x ** 2).mean()) + 1e-9
    x = x * (rms / r)
    # gentle limiter: soft-clip anything above the peak
    over = np.abs(x) > peak * 0.8
    if over.any():
        x = np.where(over, np.sign(x) * (peak * 0.8 + 0.2 * peak * np.tanh((np.abs(x) - peak * 0.8) / (0.2 * peak))), x)
    return x


def fades(x, a=0.006, b=0.06):
    na, nb = int(SR * a), int(SR * b)
    x = x.copy()
    x[:na] *= np.linspace(0, 1, na)
    x[-nb:] *= np.linspace(1, 0, nb)
    return x


def trim(x, thr=0.02):
    e = env(x, 10)
    idx = np.nonzero(e > thr)[0]
    if not len(idx):
        return x
    return x[max(0, idx[0] - int(SR * 0.01)): idx[-1] + int(SR * 0.05)]


def fit(a, n):
    if len(a) >= n:
        return a[:n]
    return np.concatenate([a, np.zeros(n - len(a))])


def creature(src, ratio, shift, rasp_f, rasp, hiss, chit, snarl=None, snarl_amt=0.0, drive=2.2):
    a = unit(trim(resample(src, ratio)))
    n = len(a)
    e = env(a, 12)
    v1 = fshift(a, shift)
    v2 = fshift(resample(src, ratio * 1.045), shift * 0.75 - 40)
    v2 = trim(v2)
    v2 = np.concatenate([np.zeros(int(SR * 0.017)), v2])
    v = v1 + 0.55 * fit(v2, n)
    v = ring(v, rasp_f, rasp)
    noise = unit(band(rng.standard_normal(n), 2600, 9000))
    v += noise * e ** 1.6 * hiss * 0.35
    v += chitter(n, e, rate=rng.uniform(28, 45), amt=chit * 0.8)
    if snarl is not None and snarl_amt > 0:
        s = trim(resample(snarl, rng.uniform(0.92, 1.08)))
        s = unit(fit(s, n)) * (0.3 + 0.7 * e)
        v += fshift(s, 60) * snarl_amt
    v = band(v, 160, 11000)
    v = soft(v / (np.abs(v).max() + 1e-9), drive)
    return v


def main():
    zs = [rd(n) for n in family("zm_zvox_sprint") + family("zm_zvox_crawl") + family("zm_zvox_amb")]
    za = [rd(n) for n in family("zm_zvox_attack") + family("zm_zvox_taunt")]
    zd = [rd(n) for n in family("zm_zvox_death")]
    da = [rd(n) for n in family("zm_dog_attack")]
    dc = [rd(n) for n in family("zm_dog_close")]

    def pick(lst):
        return lst[rng.integers(len(lst))]

    def segment(x, lo, hi):
        L = int(SR * rng.uniform(lo, hi))
        if len(x) <= L:
            return x
        s = rng.integers(0, len(x) - L)
        seg = x[s:s + L].copy()
        return fades(seg, 0.02, 0.15)

    made = []
    # Ambient voice: rasping, clicking squeals while it crawls.
    for i in range(15):
        src = segment(pick(zs), 1.6, 3.2)
        v = creature(src, rng.uniform(1.18, 1.38), rng.uniform(170, 330), rng.uniform(65, 115), 0.55,
                     hiss=rng.uniform(0.25, 0.45), chit=rng.uniform(0.25, 0.5),
                     snarl=pick(dc), snarl_amt=rng.uniform(0.15, 0.3))
        v = room(v, 0.35, 0.12)
        wr(f"zm_quad_vox_{i}", fades(level(v, 0.25)))
        made.append(f"zm_quad_vox_{i}")

    # Attack: a shriek with a hiss burst at the front.
    for i in range(8):
        src = pick(za)
        v = creature(src, rng.uniform(1.3, 1.5), rng.uniform(320, 460), rng.uniform(90, 140), 0.5,
                     hiss=0.55, chit=0.35, snarl=pick(da), snarl_amt=rng.uniform(0.25, 0.4), drive=2.8)
        hb = int(SR * 0.09)
        burst = band(rng.standard_normal(hb), 3000, 10000) * np.exp(-np.arange(hb) / (SR * 0.03))
        v[:hb] += burst * 0.5
        v = room(v, 0.25, 0.1)
        wr(f"zm_quad_attack_{i}", fades(level(v, 0.27), 0.003, 0.05))
        made.append(f"zm_quad_attack_{i}")

    # Death: the squeal bends down and ends in a wet gurgle.
    for i in range(6):
        src = pick(zd)
        a = unit(trim(resample(src, rng.uniform(1.2, 1.35))))
        n = len(a)
        glide = np.linspace(rng.uniform(380, 480), rng.uniform(-60, 40), n)
        v = fshift(a, glide)
        v = ring(v, rng.uniform(55, 80), 0.5)
        e = env(a, 12)
        v += unit(band(rng.standard_normal(n), 2500, 8000)) * e ** 1.6 * 0.12
        v += chitter(n, e, 35, amt=0.3)
        g = gurgle(rng.uniform(0.45, 0.7), 0.9)
        g = band(g, 150, 3000)
        v = np.concatenate([v, np.zeros(len(g))])
        v[n - int(SR * 0.15): n - int(SR * 0.15) + len(g)] += g
        v = band(v, 120, 10000)
        v = soft(v / (np.abs(v).max() + 1e-9), 2.4)
        v = room(v, 0.3, 0.12)
        wr(f"zm_quad_death_{i}", fades(level(v, 0.25), 0.004, 0.12))
        made.append(f"zm_quad_death_{i}")

    # Roar for the ceilings breaking: a deep throat roar under a shriek, in a big room.
    for i in range(5):
        dur = rng.uniform(2.4, 3.2)
        low_src = segment(pick(zs), dur * 0.85, dur)
        low = unit(trim(resample(low_src, rng.uniform(0.74, 0.84))))
        n = len(low)
        low = fshift(low, rng.uniform(40, 90))
        low = ring(low, rng.uniform(38, 52), 0.45)
        sn = trim(resample(pick(dc), rng.uniform(0.62, 0.72)))
        sn2 = trim(resample(pick(da), rng.uniform(0.66, 0.78)))
        body = unit(low) + 0.7 * unit(fit(sn, n)) + 0.5 * unit(fit(np.concatenate([np.zeros(int(SR * 0.3)), sn2]), n))
        body = band(body, 60, 4000)
        e = env(body, 25)
        top_src = segment(pick(zs), 1.2, 2.0)
        top = creature(top_src, 1.3, rng.uniform(260, 380), 110, 0.5, hiss=0.5, chit=0.4, drive=2.6)
        off = int(SR * rng.uniform(0.15, 0.4))
        top = fit(np.concatenate([np.zeros(off), top]), n)
        breath = unit(band(rng.standard_normal(n), 400, 5000)) * e ** 2 * 0.1
        v = unit(body) * 0.3 + unit(top) * 0.12 + breath
        v = soft(v / (np.abs(v).max() + 1e-9), 2.6)
        swell = np.minimum(1, np.arange(n) / (SR * 0.12))
        v = v * swell
        v = room(v, 1.5, 0.32, lo=120, hi=5000)
        wr(f"zm_quad_roar_{i}", fades(level(v, 0.24), 0.01, 0.4))
        made.append(f"zm_quad_roar_{i}")

    # Power-on screech, heard everywhere: a pack of shrieks far off in the building.
    n = int(SR * 5.2)
    mix = np.zeros(n + SR * 3)
    for k in range(7):
        src = segment(pick(zs), 1.4, 2.6)
        v = creature(src, rng.uniform(1.2, 1.45), rng.uniform(220, 420), rng.uniform(70, 130), 0.5,
                     hiss=0.4, chit=0.4, snarl=pick(dc), snarl_amt=0.2)
        v = band(v, 200, rng.uniform(4500, 7500))  # distance
        at = int(SR * (0.0 if k == 0 else rng.uniform(0.2, 3.0)))
        g = 1.0 if k == 0 else rng.uniform(0.35, 0.8)
        mix[at:at + len(v)] += v[: len(mix) - at] * g
    mix = room(mix, 2.2, 0.45, lo=150, hi=4500)
    mix = mix[: int(SR * 5.6)]
    out = fades(level(mix, 0.11, 0.62), 0.02, 0.8)
    wr("zm_quad_screech", out)
    made.append("zm_quad_screech")

    for m in made:
        x = rd(m)
        print(f"{m:22s} {len(x)/SR:5.2f}s peak {np.abs(x).max():.2f} rms {np.sqrt((x**2).mean()):.3f}")


if __name__ == "__main__":
    main()
