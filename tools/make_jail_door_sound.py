"""
The jail door's opening sound (user, 2026-11-29: "door and buzzer sound ... combine so they play at the same time the door
sound needs to be louder tho the buzzer sound loudness is fine ... when the jail door opens for exfil"): the user's clip
has the door (0-2.4 s, a low rumble) then the buzzer (2.6-4.45 s, a 720 Hz tone). Here they're laid over each other from
the start, the door turned up well above the buzzer, the mix brought up to the level of the mode's other door sounds
(peaks at full scale), soft edges. A 16-bit 48 kHz stereo WAV, as every zm_ sound.

-> data/sounds/zm_door_jail_open.wav (played by Buyable.ExfilSlide when an exfil room's door opens)
Run: C:\\Git\\.venv\\Scripts\\python.exe -I tools\\make_jail_door_sound.py <the user's clip as a .wav>
"""
import os
import sys
import wave

import numpy as np

SRC = sys.argv[1]
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'data', 'sounds', 'zm_door_jail_open.wav')
DOOR = (0.0, 2.4)
BUZZER = (2.62, 4.45)
DOOR_OVER_BUZZER = 2.4     # the door's loudness (RMS) against the buzzer's, which stays as it was against the door


def main():
    w = wave.open(SRC)
    sr, ch = w.getframerate(), w.getnchannels()
    a = np.frombuffer(w.readframes(w.getnframes()), dtype=np.int16).reshape(-1, ch).astype(np.float64) / 32768

    def cut(span):
        s = a[int(span[0] * sr):int(span[1] * sr)].copy()
        n = int(0.02 * sr)
        ramp = np.linspace(0, 1, n)[:, None]
        s[:n] *= ramp
        s[-n:] *= ramp[::-1]
        return s

    def rms(x):
        return np.sqrt((x ** 2).mean())

    door, buzz = cut(DOOR), cut(BUZZER)
    door *= DOOR_OVER_BUZZER * rms(buzz) / max(rms(door), 1e-9)
    mix = np.zeros((max(len(door), len(buzz)), ch))
    mix[:len(door)] += door
    mix[:len(buzz)] += buzz
    mix *= 0.95 / max(np.abs(mix).max(), 1e-9)
    out = wave.open(OUT, 'wb')
    out.setnchannels(ch)
    out.setsampwidth(2)
    out.setframerate(sr)
    out.writeframes((np.clip(mix, -1, 1) * 32767).astype(np.int16).tobytes())
    out.close()
    print(f'wrote {OUT}: {len(mix) / sr:.2f} s, door rms {rms(mix[:len(door)]):.3f}, peak {np.abs(mix).max():.2f}')


if __name__ == '__main__':
    main()
