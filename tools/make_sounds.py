#
# Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
# licensed under the terms of the MIT license which can be found in the
# root directory of this project.
#
"""Synthesize the traction engine sound set.

Everything is generated from seeded noise and sines, so the sounds are ours
and rebuildable. Requires numpy and soundfile (libsndfile with Vorbis).

What a traction engine sounds like, and how each part is made:

- chuff1..4: one exhaust beat. Spent steam leaves the cylinder through the
  blast pipe and up the chimney: a hard-edged breath of broadband noise with
  the hollow tone of the chimney (an open pipe, so resonances near f0, 3f0,
  5f0), a low pressure thump at the start and a thin hiss trailing off.
  Four variants with different chimney tone and decay, picked at random.
- clank1..3: the motion's knock at each dead centre (crosshead, big end,
  valve gear): a short, damped metallic clack over a dull thud.
- motion: loop. The running gear: a low mechanical rumble, the whine of the
  spur gears' teeth meshing and a loose rattle. Pitch and volume follow revs.
- roll: loop. Iron wheels on the ground: a low rumble with gritty crunches.
- simmer: loop. A boiler in steam: a soft gland and valve hiss with a faint
  bubble from the water. Volume follows pressure.
- safety: loop. The safety valve lifting: a loud, rough roar with whistling
  resonances and a slight flutter.
- drain: one-shot. The cylinder drain cocks blowing water and steam on
  starting and stopping: a spitting hiss about a second long.

Loops are filtered in the frequency domain over their whole length, so they
are circular and loop without a seam.

Usage: python tools/make_sounds.py
"""
import sys
from pathlib import Path

import numpy as np
import soundfile as sf

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "Flywheel" / "assets" / "flywheel" / "sounds" / "engine"
SR = 44100


# ---------------------------------------------------------------------------
#  Building blocks
# ---------------------------------------------------------------------------

def times(seconds):
    return np.arange(int(round(seconds * SR))) / SR


def noise(n, rng):
    return rng.standard_normal(n)


def freqs(n):
    f = np.fft.rfftfreq(n, 1 / SR)
    f[0] = 1e-3
    return f


def shape(x, gain):
    """Filter x by a zero-phase magnitude response gain(f) (circular)."""
    n = len(x)
    return np.fft.irfft(np.fft.rfft(x) * gain(freqs(n)), n)


def lowpass(fc, order=2):
    return lambda f: 1 / np.sqrt(1 + (f / fc) ** (2 * order))


def highpass(fc, order=2):
    return lambda f: 1 / np.sqrt(1 + (fc / f) ** (2 * order))


def peak(f0, q):
    """Resonant band-pass magnitude, 1 at f0."""
    return lambda f: 1 / np.sqrt(1 + (q * (f / f0 - f0 / f)) ** 2)


def mul(*gains):
    def g(f):
        out = np.ones_like(f)
        for x in gains:
            out = out * x(f)
        return out
    return g


def add(*weighted):
    """Sum of (weight, gain) pairs."""
    return lambda f: sum(w * g(f) for w, g in weighted)


def unit(x):
    """Scale to unit RMS."""
    r = np.sqrt(np.mean(x * x))
    return x / r if r > 0 else x


def attack(t, tau):
    return 1 - np.exp(-t / tau)


def decay(t, tau):
    return np.exp(-t / tau)


def smooth_noise(n, rng, fc):
    """Circular, slowly varying noise in about [-1, 1]."""
    s = shape(noise(n, rng), lowpass(fc, 4))
    return s / (np.max(np.abs(s)) or 1)


def fade_tail(x, seconds=0.03):
    k = min(len(x), int(seconds * SR))
    x = x.copy()
    x[-k:] *= np.linspace(1, 0, k) ** 2
    return x


def peak_normalize(x, level=0.89):
    return x * (level / (np.max(np.abs(x)) or 1))


def rms_normalize(x, rms=0.18, ceiling=0.95):
    x = x * (rms / (np.sqrt(np.mean(x * x)) or 1))
    m = np.max(np.abs(x))
    return x * (ceiling / m) if m > ceiling else x


def grains(n, rng, rate, make, circular=True):
    """Scatter rate-per-second short events made by make(rng) over n samples."""
    out = np.zeros(n)
    count = rng.poisson(rate * n / SR)
    for _ in range(count):
        g = make(rng)
        at = rng.integers(0, n)
        idx = (at + np.arange(len(g))) % n if circular else at + np.arange(len(g))
        keep = idx < n
        out[idx[keep]] += g[keep]
    return out


# ---------------------------------------------------------------------------
#  Sounds
# ---------------------------------------------------------------------------

def chuff(variant):
    rng = np.random.default_rng(1000 + variant)
    t = times(0.62)
    n = len(t)
    f0 = 112 * (1 + 0.07 * (variant - 2.5) / 1.5)      # chimney fundamental
    body_tau = 0.15 + 0.025 * ((variant * 7) % 4) / 3   # how long the breath carries
    # The breath: chimney-coloured noise.
    body = unit(shape(noise(n, rng), mul(highpass(60, 2), lowpass(1100, 2),
                                         add((1.0, peak(f0, 5)), (0.55, peak(3 * f0, 4)),
                                             (0.3, peak(5 * f0, 3)), (0.12, lambda f: np.ones_like(f))))))
    body *= attack(t, 0.010) * (0.75 * decay(t, body_tau) + 0.25 * decay(t, body_tau * 2.2))
    # The edge of the blast: brighter and shorter.
    edge = unit(shape(noise(n, rng), mul(highpass(300, 2), lowpass(3800, 2), add((1.0, peak(950, 1.2)), (0.3, lambda f: np.ones_like(f))))))
    edge *= attack(t, 0.004) * decay(t, 0.05)
    # The pressure pulse: a short low thump, its pitch sagging.
    ft = 55 + 6 * (variant % 2)
    thump = np.sin(2 * np.pi * ft * t * (1 - 0.18 * t)) * attack(t, 0.003) * decay(t, 0.055)
    # The trailing hiss.
    hiss = unit(shape(noise(n, rng), mul(highpass(2600, 2), lowpass(8500, 2))))
    hiss *= attack(t, 0.025) * decay(t, 0.11)
    x = 1.0 * body + 0.8 * edge + 0.9 * thump + 0.22 * hiss
    return peak_normalize(fade_tail(x, 0.06))


def clank(variant):
    rng = np.random.default_rng(2000 + variant)
    t = times(0.28)
    n = len(t)
    j = 1 + 0.06 * (variant - 2)
    partials = [(390, 1.0, 0.030), (1010, 0.65, 0.022), (1690, 0.45, 0.016),
                (2610, 0.3, 0.011), (3870, 0.18, 0.008)]
    x = np.zeros(n)
    for f, a, tau in partials:
        f = f * j * (1 + rng.uniform(-0.03, 0.03))
        x += a * np.sin(2 * np.pi * f * t + rng.uniform(0, 2 * np.pi)) * decay(t, tau)
    x *= attack(t, 0.0008)
    click = unit(shape(noise(n, rng), mul(highpass(1500, 2), lowpass(7000, 2)))) * decay(t, 0.003) * 0.35
    thud = np.sin(2 * np.pi * 135 * j * t) * attack(t, 0.002) * decay(t, 0.028) * 0.9
    return peak_normalize(fade_tail(x + click + thud, 0.04), 0.85)


def motion():
    rng = np.random.default_rng(3000)
    n = int(2.0 * SR)
    t = np.arange(n) / SR
    rumble = unit(shape(noise(n, rng), mul(highpass(70, 2), lowpass(520, 3), add((1.0, peak(160, 1.5)), (0.4, lambda f: np.ones_like(f))))))
    rumble *= 1 + 0.25 * smooth_noise(n, rng, 6)
    # Spur gear tooth mesh: 180 Hz (360 whole cycles in the loop) and its harmonics, a little rough.
    whine = sum((1 / k) * np.sin(2 * np.pi * 180 * k * t + rng.uniform(0, 2 * np.pi)) for k in range(1, 7))
    whine = unit(whine) * (1 + 0.3 * smooth_noise(n, rng, 10))
    whine = unit(shape(whine + 0.3 * unit(shape(noise(n, rng), peak(540, 8))), lowpass(2400, 2)))

    def tick(r):
        tt = times(0.03)
        return unit(shape(r.standard_normal(len(tt)), mul(highpass(900, 2), lowpass(5000, 2)))) * decay(tt, 0.004) * r.uniform(0.2, 1)
    rattle = grains(n, rng, 22, tick)
    return rms_normalize(1.0 * rumble + 0.22 * whine + 0.25 * unit(rattle))


def roll():
    rng = np.random.default_rng(4000)
    n = int(2.0 * SR)
    rumble = unit(shape(noise(n, rng), mul(highpass(35, 2), lowpass(240, 3))))
    rumble *= 1 + 0.3 * smooth_noise(n, rng, 4)

    def crunch(r):
        tt = times(0.05)
        fc = r.uniform(700, 2200)
        return unit(shape(r.standard_normal(len(tt)), mul(highpass(fc, 2), lowpass(fc * 3, 2)))) * decay(tt, r.uniform(0.005, 0.012)) * r.uniform(0.15, 1)
    crunches = grains(n, rng, 38, crunch)
    return rms_normalize(1.0 * rumble + 0.35 * unit(crunches))


def simmer():
    rng = np.random.default_rng(5000)
    n = int(3.0 * SR)
    hiss = unit(shape(noise(n, rng), mul(highpass(1800, 2), lowpass(9000, 2), add((1.0, peak(4200, 2)), (0.5, lambda f: np.ones_like(f))))))
    hiss *= 0.8 + 0.2 * smooth_noise(n, rng, 1.5)

    def bubble(r):
        tt = times(0.06)
        f = r.uniform(260, 620)
        return np.sin(2 * np.pi * f * tt * (1 + 1.5 * tt)) * attack(tt, 0.002) * decay(tt, 0.014) * r.uniform(0.2, 1)
    bubbles = grains(n, rng, 9, bubble)
    return rms_normalize(1.0 * hiss + 0.35 * unit(bubbles), rms=0.16)


def safety():
    rng = np.random.default_rng(6000)
    n = int(2.0 * SR)
    t = np.arange(n) / SR
    roar = unit(shape(noise(n, rng), mul(highpass(650, 2), lowpass(11000, 2),
                                         add((0.35, lambda f: np.ones_like(f)), (1.4, peak(2400, 6)),
                                             (0.8, peak(4850, 7)), (0.5, peak(1250, 3))))))
    flutter = 1 + 0.07 * np.sin(2 * np.pi * 23 * t) + 0.06 * smooth_noise(n, rng, 12)
    return rms_normalize(roar * flutter, rms=0.2)


def drain():
    rng = np.random.default_rng(7000)
    t = times(1.3)
    n = len(t)
    hiss = unit(shape(noise(n, rng), mul(highpass(850, 2), lowpass(9000, 2), add((1.0, peak(3000, 2)), (0.5, lambda f: np.ones_like(f))))))
    spit = 0.65 + 0.35 * np.clip(smooth_noise(n, rng, 15) * 1.6, -1, 1)
    env = attack(t, 0.03) * np.where(t < 0.5, 1.0, np.exp(-(t - 0.5) / 0.22))
    water = unit(shape(noise(n, rng), mul(highpass(200, 2), lowpass(1200, 2)))) * 0.25 * decay(t, 0.35)
    return peak_normalize(fade_tail((hiss * spit + water) * env, 0.05), 0.8)


SOUNDS = {
    **{f"chuff{i}": (lambda i=i: chuff(i)) for i in range(1, 5)},
    **{f"clank{i}": (lambda i=i: clank(i)) for i in range(1, 4)},
    "motion": motion,
    "roll": roll,
    "simmer": simmer,
    "safety": safety,
    "drain": drain,
}


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    for name, make in SOUNDS.items():
        x = np.asarray(make(), dtype=np.float32)
        path = OUT / f"{name}.ogg"
        sf.write(path, x, SR, format="OGG", subtype="VORBIS")
        print(f"wrote {path.relative_to(ROOT)} ({len(x) / SR:.2f} s, peak {np.max(np.abs(x)):.2f})")
    return 0


if __name__ == "__main__":
    sys.exit(main())
