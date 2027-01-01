"""Synthesises the shell's sounds into src/Oses.Shell/Ui/sounds/*.wav (48 kHz, the rate of HDMI, mono: so are the speakers).

    python tools/Sounds/build.py            needs numpy and scipy

Nothing is sampled, so there are no licences to keep. The speakers are 20 mm: below ~400 Hz they give almost nothing,
so every thud here also has something to hear at 500-3000 Hz.
"""
import wave
from pathlib import Path

import numpy as np
from scipy.signal import butter, sosfilt

RATE = 48000
OUT = Path(__file__).resolve().parents[2] / "src/Oses.Shell/Ui/sounds"
rng = np.random.default_rng(20270101)  # the same files on every run


def silence(sec):
    return np.zeros(int(sec * RATE))


def times(sec):
    return np.arange(int(sec * RATE)) / RATE


def noise(sec, low, high):
    sos = butter(2, [low, high], "bandpass", fs=RATE, output="sos")
    return sosfilt(sos, rng.standard_normal(int(sec * RATE)))


def put(track, at, sound, gain=1.0):
    i = int(at * RATE)
    n = min(len(sound), len(track) - i)
    track[i:i + n] += sound[:n] * gain


def struck(sec, partials, attack=0.0008):
    """Something hit: decaying partials (frequency, gain, decay time)."""
    t = times(sec)
    s = sum(g * np.sin(2 * np.pi * f * t) * np.exp(-t / d) for f, g, d in partials)
    return s * np.minimum(1, t / attack)


def knock(sec, low, high, decay):
    """The dry noise of two pieces of plastic."""
    return noise(sec, low, high) * np.exp(-times(sec) / decay)


def note(freq, sec, decay):
    """A soft electric-piano-like tone."""
    t = times(sec)
    s = np.sin(2 * np.pi * freq * t + 0.9 * np.exp(-t / 0.03) * np.sin(4 * np.pi * freq * t))
    s += 0.25 * np.sin(4 * np.pi * freq * t) * np.exp(-t / (decay / 2))
    return s * np.exp(-t / decay) * np.minimum(1, t / 0.003)


def glide(points, sec):
    """Phase of a tone whose frequency goes through (time, Hz) points."""
    t = times(sec)
    f = np.interp(t, [p[0] for p in points], [p[1] for p in points])
    return 2 * np.pi * np.cumsum(f) / RATE


def envelope(points, sec):
    return np.interp(times(sec), [p[0] for p in points], [p[1] for p in points])


def move():
    s = silence(0.045)
    put(s, 0, struck(0.045, [(1750, 1, 0.006), (2900, 0.4, 0.003)]))
    put(s, 0, knock(0.02, 2000, 6000, 0.002), 0.35)
    return s, 0.22


def slide():
    """A cartridge pushed past its neighbour: a short rub, then it settles."""
    s = silence(0.16)
    put(s, 0, noise(0.09, 1200, 4200) * envelope([(0, 0), (0.05, 1), (0.09, 0)], 0.09), 0.3)
    put(s, 0.075, struck(0.08, [(620, 1, 0.014), (1240, 0.6, 0.008), (2300, 0.3, 0.004)]))
    put(s, 0.075, knock(0.03, 1500, 5000, 0.003), 0.5)
    return s, 0.30


def key():
    s = silence(0.035)
    put(s, 0, struck(0.035, [(2400, 1, 0.004), (1100, 0.6, 0.006)]))
    put(s, 0, knock(0.015, 2500, 8000, 0.0015), 0.5)
    return s, 0.20


def confirm():
    s = silence(0.24)
    put(s, 0, note(784, 0.1, 0.05), 0.8)
    put(s, 0.055, note(1175, 0.185, 0.06))
    return s, 0.30


def back():
    s = silence(0.22)
    put(s, 0, note(880, 0.1, 0.045), 0.8)
    put(s, 0.055, note(587, 0.165, 0.055))
    return s, 0.28


def done():
    s = silence(0.62)
    for i, f in enumerate((784, 988, 1175, 1568)):
        put(s, i * 0.075, note(f, 0.62 - i * 0.075, 0.09 if i < 3 else 0.14), 0.8 if i < 3 else 1)
    return s, 0.32


def error():
    s = silence(0.42)
    for at, f in ((0, 466), (0.14, 370)):
        t = times(0.26)
        buzz = sum(np.sin(2 * np.pi * f * k * t) / k for k in (1, 3, 5))
        put(s, at, buzz * np.exp(-t / 0.07) * np.minimum(1, t / 0.003))
    return s, 0.30


def insert():
    """A cassette going into a video recorder. The moments are those of LaunchAnimation.cs."""
    BAY_UP, IN, LOCKED, SHUT, END = 0.30, 0.34, 0.84, 1.10, 1.85
    s = silence(END)

    # The bay comes up on a small motor and stops against the body.
    hum = np.sin(glide([(0, 210), (0.1, 330), (0.3, 350)], BAY_UP)) + 0.6 * np.sin(glide([(0, 630), (0.1, 990), (0.3, 1050)], BAY_UP))
    put(s, 0, hum * envelope([(0, 0), (0.06, 1), (0.25, 1), (0.3, 0)], BAY_UP), 0.32)
    put(s, 0, noise(BAY_UP, 900, 3500) * envelope([(0, 0), (0.06, 1), (0.25, 0.8), (0.3, 0)], BAY_UP), 0.13)
    put(s, BAY_UP - 0.01, struck(0.1, [(540, 1, 0.016), (1320, 0.5, 0.008)]), 0.45)
    put(s, BAY_UP - 0.01, knock(0.05, 1500, 6000, 0.004), 0.35)

    # The cassette touches the guides and is pulled in: gears, a rubbing shell.
    put(s, IN, struck(0.08, [(880, 1, 0.008), (1900, 0.7, 0.005), (3100, 0.4, 0.003)]), 0.5)
    put(s, IN, knock(0.05, 1800, 7000, 0.005), 0.5)
    sec = LOCKED - IN
    t = times(sec)
    phase = glide([(0, 150), (0.08, 235), (0.4, 240), (sec, 170)], sec)
    gears = sum(np.sin(k * phase) / k ** 0.7 for k in range(1, 9))
    gears *= 1 + 0.45 * np.sign(np.sin(2 * np.pi * 31 * t))  # teeth
    sos = butter(2, [380, 2600], "bandpass", fs=RATE, output="sos")
    put(s, IN, sosfilt(sos, gears) * envelope([(0, 0), (0.05, 1), (sec - 0.05, 1), (sec, 0)], sec), 0.34)
    put(s, IN, noise(sec, 1500, 5000) * envelope([(0, 0.3), (0.15, 1), (sec - 0.1, 0.6), (sec, 0)], sec), 0.18)

    # It drops onto the spindles: "ka-chunk", two hits.
    put(s, LOCKED - 0.07, struck(0.1, [(700, 1, 0.012), (1650, 0.6, 0.007), (2700, 0.3, 0.004)]), 0.6)
    put(s, LOCKED - 0.07, knock(0.05, 1200, 6000, 0.005), 0.5)
    put(s, LOCKED, struck(0.25, [(165, 0.7, 0.05), (430, 1, 0.035), (690, 0.7, 0.022), (1480, 0.4, 0.01)]), 1)
    put(s, LOCKED, knock(0.09, 600, 4500, 0.011), 0.9)

    # The shutter snaps.
    put(s, SHUT, struck(0.08, [(980, 1, 0.01), (2150, 0.7, 0.006), (3400, 0.3, 0.003)]), 0.5)
    put(s, SHUT, knock(0.05, 2000, 7000, 0.004), 0.55)

    # The head drum spins up while the picture goes down and dark.
    sec = END - SHUT - 0.05
    rise = [(0, 300), (0.35, 760), (sec, 900)]
    drum = np.sin(glide(rise, sec)) + 0.35 * np.sin(2 * glide(rise, sec)) + 0.15 * np.sin(3 * glide(rise, sec))
    fade = envelope([(0, 0), (0.15, 1), (0.35, 0.8), (sec, 0)], sec)
    put(s, SHUT + 0.05, drum * fade, 0.20)
    put(s, SHUT + 0.05, noise(sec, 700, 2500) * fade, 0.09)
    return s, 0.62


def save(name, sound, peak):
    sound = sound * (peak / np.max(np.abs(sound)))
    tail = min(len(sound), int(0.004 * RATE))
    sound[-tail:] *= np.linspace(1, 0, tail)  # no click at the end
    with wave.open(str(OUT / f"{name}.wav"), "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes(np.round(sound * 32767).astype("<i2").tobytes())
    rms = 20 * np.log10(np.sqrt(np.mean(sound ** 2)))
    print(f"{name:8} {len(sound) / RATE:5.3f} s  peak {20 * np.log10(peak):6.1f} dB  rms {rms:6.1f} dB")


OUT.mkdir(parents=True, exist_ok=True)
for make in (move, slide, key, back, confirm, done, error, insert):
    save(make.__name__, *make())
