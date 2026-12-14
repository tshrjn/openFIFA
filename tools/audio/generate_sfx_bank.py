#!/usr/bin/env python3
"""Procedural broadcast-grade SFX, crowd, ambient, and UI WAV bank generator for OpenFifa -> EA FC 27.

Synthesizes 54 multi-layered 44.1 kHz 16-bit PCM WAV files into OpenFifa/Assets/Resources/Audio/
using physical acoustic modeling (sub-bass bladder resonance, leather transients, turf friction,
aluminum/steel modal resonances, pea-modulated whistles, formant-shaped stadium crowds, circular
FFT seamless beds, and broadcast synth stingers), then audits every output file.

Usage:
    python3 tools/audio/generate_sfx_bank.py [--out OpenFifa/Assets/Resources/Audio] [--audit-only]
"""

import argparse
import math
import os
import sys
import wave

import numpy as np

SR = 44100
REPO_ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
DEFAULT_OUT = os.path.join(REPO_ROOT, "OpenFifa", "Assets", "Resources", "Audio")

LOOP_CLIPS = {
    "Crowd/crowd_bed_calm.wav",
    "Crowd/crowd_bed_tense.wav",
    "Ambient/ambient_rain.wav",
    "Ambient/ambient_wind.wav",
    "UI/menu_ambience.wav",
}


# ---------------------------------------------------------------------------
# Core DSP utilities (pure numpy, deterministic, zero-clipping)
# ---------------------------------------------------------------------------

def _rfft_freqs(n, sr=SR):
    return np.fft.rfftfreq(n, 1.0 / sr)


def fft_filter(x, lo=None, hi=None, sr=SR, order=4):
    """Smooth zero-phase Butterworth-magnitude filter in the frequency domain."""
    n = len(x)
    f = _rfft_freqs(n, sr)
    h = np.ones_like(f)
    if lo is not None and lo > 0:
        ratio = lo / np.maximum(f, 1e-6)
        h *= 1.0 / np.sqrt(1.0 + np.minimum(ratio, 1e6) ** (2 * order))
        h[0] = 0.0
    if hi is not None and hi > 0:
        ratio = f / hi
        h *= 1.0 / np.sqrt(1.0 + np.minimum(ratio, 1e6) ** (2 * order))
    if x.ndim == 1:
        return np.fft.irfft(np.fft.rfft(x) * h, n)
    out = np.empty_like(x)
    for ch in range(x.shape[1]):
        out[:, ch] = np.fft.irfft(np.fft.rfft(x[:, ch]) * h, n)
    return out


def fft_peaking(x, center_hz, q, gain_db, sr=SR):
    """Parametric resonant peak/dip filter via FFT magnitude shaping."""
    n = len(x)
    f = _rfft_freqs(n, sr)
    bw = max(center_hz / max(q, 0.2), 1.0)
    dist = (f - center_hz) / (0.5 * bw)
    gain_lin = 10.0 ** (gain_db / 20.0)
    h = 1.0 + (gain_lin - 1.0) / (1.0 + dist * dist)
    if x.ndim == 1:
        return np.fft.irfft(np.fft.rfft(x) * h, n)
    out = np.empty_like(x)
    for ch in range(x.shape[1]):
        out[:, ch] = np.fft.irfft(np.fft.rfft(x[:, ch]) * h, n)
    return out


def pink_noise(rng, n):
    """1/f-weighted noise normalized to unit variance."""
    f = _rfft_freqs(n, SR)
    spec = (rng.standard_normal(len(f)) + 1j * rng.standard_normal(len(f)))
    spec /= np.sqrt(np.maximum(f, 15.0))
    spec[0] = 0.0
    y = np.fft.irfft(spec, n)
    std = np.std(y)
    return y / max(std, 1e-9)


def circular_filtered_noise(rng, n, lo, hi, pink=True):
    """Periodic noise on Z/nZ (exact seamless loop across n -> 0)."""
    f = _rfft_freqs(n, SR)
    spec = rng.standard_normal(len(f)) + 1j * rng.standard_normal(len(f))
    if pink:
        spec /= np.sqrt(np.maximum(f, 20.0))
    if lo is not None and lo > 0:
        spec *= 1.0 / np.sqrt(1.0 + (lo / np.maximum(f, 1e-6)) ** 6)
    if hi is not None and hi > 0:
        spec *= 1.0 / np.sqrt(1.0 + (f / hi) ** 6)
    spec[0] = 0.0
    if n % 2 == 0:
        spec[-1] = spec[-1].real
    y = np.fft.irfft(spec, n)
    return y / max(np.std(y), 1e-9)


def pitch_drop_sine(n, f_start, f_end, tau_drop_s, tau_amp_s, phase=0.0, sr=SR):
    """Exponentially sweeping damped oscillator (models pressurized leather ball bladder thud)."""
    t = np.arange(n, dtype=np.float64) / sr
    # Integral of f_end + (f_start - f_end) * exp(-t / tau_drop)
    inst_phase = phase + 2.0 * np.pi * (
        f_end * t + (f_start - f_end) * tau_drop_s * (1.0 - np.exp(-t / max(tau_drop_s, 1e-4)))
    )
    attack = 1.0 - np.exp(-t / 0.0012)
    env = attack * np.exp(-t / max(tau_amp_s, 1e-4))
    return np.sin(inst_phase) * env


def stadium_reverb(x, wet=0.20, decay_s=0.45, sr=SR):
    """Multi-tap stadium early reflections + diffused lowpass tail (mono or stereo)."""
    taps = [
        (0.014, 0.34),
        (0.027, 0.27),
        (0.043, 0.21),
        (0.064, 0.16),
        (0.089, 0.12),
        (0.122, 0.09),
        (0.168, 0.06),
        (0.225, 0.04),
    ]
    n = len(x)
    if x.ndim == 1:
        refl = np.zeros(n, dtype=np.float64)
        for d_s, g in taps:
            d = int(round(d_s * sr))
            if d < n:
                refl[d:] += x[: n - d] * (g * math.exp(-d_s / max(decay_s, 0.05)))
        refl = fft_filter(refl, lo=110.0, hi=3200.0, sr=sr, order=2)
        return x + wet * refl

    refl = np.zeros_like(x)
    for idx, (d_s, g) in enumerate(taps):
        # Slightly offset L/R tap timings for realistic stadium spatial width
        for ch in range(2):
            jitter = (0.003 if ch == 1 else 0.0) * (1 if idx % 2 == 0 else -1)
            d = int(round(max(0.005, d_s + jitter) * sr))
            if d < n:
                src = x[:, 1 - ch] if idx % 2 == 1 else x[:, ch]
                refl[d:, ch] += src[: n - d] * (g * math.exp(-d_s / max(decay_s, 0.05)))
    refl = fft_filter(refl, lo=110.0, hi=3200.0, sr=sr, order=2)
    return x + wet * refl


def stereo_widen(left, right, width=1.0):
    mid = 0.5 * (left + right)
    side = 0.5 * (left - right) * width
    return np.column_stack([mid + side, mid - side])


def fade_edges(x, fade_in_s=0.002, fade_out_s=0.015, sr=SR):
    y = x.copy()
    fi = min(len(y) // 4, int(round(fade_in_s * sr)))
    fo = min(len(y) // 3, int(round(fade_out_s * sr)))
    if fi > 1:
        w = np.sin(0.5 * np.pi * np.linspace(0.0, 1.0, fi)) ** 2
        if y.ndim == 1:
            y[:fi] *= w
        else:
            y[:fi] *= w[:, None]
    if fo > 1:
        w = np.cos(0.5 * np.pi * np.linspace(0.0, 1.0, fo)) ** 2
        if y.ndim == 1:
            y[-fo:] *= w
        else:
            y[-fo:] *= w[:, None]
    return y


def soft_limit_peak(x, target_peak_db=-1.2):
    """Peak-normalizes/soft-limits signal so max(|x|) <= target_peak_db (< -0.5 dBFS)."""
    target = 10.0 ** (target_peak_db / 20.0)
    peak = float(np.max(np.abs(x)))
    if peak < 1e-9:
        return x
    if peak > target:
        # Gentle soft-saturation on highest transients, then scale cleanly
        drive = min(peak / target, 2.2)
        y = np.tanh(x / peak * drive) / math.tanh(drive) * target
        return y
    return x


def scale_to_peak_db(x, peak_db=-1.5):
    target = 10.0 ** (peak_db / 20.0)
    peak = float(np.max(np.abs(x)))
    if peak < 1e-9:
        return x
    return x * (target / peak)


def scale_to_rms_db(x, rms_db=-24.0, max_peak_db=-1.0):
    rms = float(np.sqrt(np.mean(x * x)))
    if rms < 1e-9:
        return x
    y = x * (10.0 ** (rms_db / 20.0) / rms)
    return soft_limit_peak(y, max_peak_db)


def write_wav(path, audio, sr=SR):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    x = np.asarray(audio, dtype=np.float64)
    # Strict safety ceiling: peak must remain < -0.5 dBFS
    ceiling = 10.0 ** (-0.6 / 20.0)
    peak = float(np.max(np.abs(x)))
    if peak > ceiling:
        x = x * (ceiling / peak)
    pcm = np.clip(np.round(x * 32767.0), -32767, 32767).astype(np.int16)
    nch = 1 if pcm.ndim == 1 else pcm.shape[1]
    with wave.open(path, "wb") as wf:
        wf.setnchannels(nch)
        wf.setsampwidth(2)
        wf.setframerate(sr)
        wf.writeframes(pcm.tobytes())


# ---------------------------------------------------------------------------
# SFX synthesizers (mono, 44.1 kHz)
# ---------------------------------------------------------------------------

def synth_kick_pass(variant):
    rng = np.random.default_rng(100 + variant)
    dur = 0.30 + 0.02 * variant
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    f0 = [168.0, 156.0, 178.0][variant]
    f1 = [64.0, 58.0, 69.0][variant]
    body = pitch_drop_sine(n, f0, f1, 0.018, 0.048) * 0.85
    body += pitch_drop_sine(n, f0 * 1.9, f1 * 1.6, 0.010, 0.022) * 0.25
    # Crisp leather panel snap
    snap_noise = fft_filter(rng.standard_normal(n), 1500.0, 4600.0)
    snap_env = np.exp(-t / 0.0085) * (1.0 - np.exp(-t / 0.0005))
    snap = snap_noise * snap_env * 0.72
    # Short turf brush + air push
    air = fft_filter(rng.standard_normal(n), 320.0, 1200.0) * np.exp(-t / 0.045) * 0.28
    dry = np.tanh((body + snap + air) * 1.15)
    wet = stadium_reverb(dry, wet=0.18, decay_s=0.35)
    return scale_to_peak_db(fade_edges(wet, 0.0004, 0.03), -1.5)


def synth_kick_shot(variant):
    rng = np.random.default_rng(200 + variant)
    dur = 0.48 + 0.02 * variant
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    f0 = [142.0, 132.0, 150.0][variant]
    f1 = [46.0, 42.0, 50.0][variant]
    sub = pitch_drop_sine(n, f0, f1, 0.024, 0.072) * 1.0
    mid = pitch_drop_sine(n, 310.0, 115.0, 0.014, 0.032) * 0.42
    # Heavy leather crack
    crack = fft_filter(rng.standard_normal(n), 1700.0, 6000.0) * np.exp(-t / 0.011) * 0.90
    # Fast ball-flight air swoosh
    air = fft_filter(rng.standard_normal(n), 450.0, 1800.0) * np.exp(-np.maximum(t - 0.008, 0.0) / 0.085) * 0.34
    dry = np.tanh((sub + mid + crack + air) * 1.35)
    wet = stadium_reverb(dry, wet=0.26, decay_s=0.45)
    return scale_to_peak_db(fade_edges(wet, 0.0003, 0.04), -1.1)


def synth_kick_power(variant):
    rng = np.random.default_rng(300 + variant)
    dur = 0.62
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    f0 = [125.0, 118.0][variant]
    f1 = [38.0, 36.0][variant]
    # Booming cannon strike
    cannon = pitch_drop_sine(n, f0, f1, 0.030, 0.095) * 1.15
    punch = pitch_drop_sine(n, 290.0, 90.0, 0.015, 0.036) * 0.55
    # Sweet-spot crack
    crack = fft_filter(rng.standard_normal(n), 2100.0, 7400.0) * np.exp(-t / 0.012) * 1.05
    ping = np.sin(2.0 * np.pi * (1420.0 + 70.0 * variant) * t) * np.exp(-t / 0.014) * 0.22
    # Pronounced supersonic air tail
    whoosh = fft_filter(rng.standard_normal(n), 550.0, 2600.0) * np.exp(-np.maximum(t - 0.01, 0.0) / 0.12) * 0.42
    dry = np.tanh((cannon + punch + crack + ping + whoosh) * 1.45)
    wet = stadium_reverb(dry, wet=0.34, decay_s=0.58)
    return scale_to_peak_db(fade_edges(wet, 0.0002, 0.05), -0.9)


def synth_kick_soft(variant):
    rng = np.random.default_rng(400 + variant)
    dur = 0.18
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    f0 = [195.0, 182.0][variant]
    body = pitch_drop_sine(n, f0, 96.0, 0.012, 0.026) * 0.65
    brush = fft_filter(rng.standard_normal(n), 850.0, 2500.0) * np.exp(-t / 0.012) * 0.35
    grass = fft_filter(rng.standard_normal(n), 2200.0, 5200.0) * np.exp(-t / 0.028) * 0.16
    wet = stadium_reverb(body + brush + grass, wet=0.08, decay_s=0.20)
    return scale_to_peak_db(fade_edges(wet, 0.0008, 0.025), -2.5)


def synth_kick_header(variant):
    rng = np.random.default_rng(500 + variant)
    dur = 0.26
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    f0 = [148.0, 138.0][variant]
    # Cushioned cranial thump (softer attack, darker low-pass spectrum)
    thump = pitch_drop_sine(n, f0, 68.0, 0.020, 0.042) * 0.90
    thump *= (1.0 - np.exp(-t / 0.0032))
    puff = fft_filter(rng.standard_normal(n), 280.0, 1150.0) * np.exp(-t / 0.024) * 0.40
    dry = fft_filter(thump + puff, lo=40.0, hi=1500.0, order=3)
    wet = stadium_reverb(dry, wet=0.14, decay_s=0.30)
    return scale_to_peak_db(fade_edges(wet, 0.001, 0.03), -1.8)


def synth_post_clang(variant):
    rng = np.random.default_rng(600 + variant)
    dur = 1.45
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    # Initial ball impact thud
    impact = pitch_drop_sine(n, 145.0, 54.0, 0.018, 0.038) * 0.55
    impact += fft_filter(rng.standard_normal(n), 900.0, 4200.0) * np.exp(-t / 0.009) * 0.45
    # Aluminum/steel hollow goalpost cylindrical modal resonances (380/740/1210 Hz core + overtones)
    if variant == 0:
        modes = [(380.0, 1.00, 0.48), (740.0, 0.85, 0.36), (1210.0, 0.72, 0.26), (1895.0, 0.38, 0.14), (2640.0, 0.22, 0.09)]
    else:
        modes = [(368.0, 1.00, 0.50), (722.0, 0.88, 0.38), (1182.0, 0.70, 0.27), (1830.0, 0.35, 0.15), (2550.0, 0.20, 0.09)]
    ring = np.zeros(n, dtype=np.float64)
    attack = 1.0 - np.exp(-t / 0.001)
    for freq, amp, tau in modes:
        # Split doublet (+- 2.2 Hz) models slight tube asymmetry -> realistic metallic shimmer
        ring += amp * 0.65 * np.sin(2.0 * np.pi * freq * t) * np.exp(-t / tau)
        ring += amp * 0.35 * np.sin(2.0 * np.pi * (freq + 2.4) * t + 0.7) * np.exp(-t / (tau * 0.92))
    ring *= attack
    dry = np.tanh((impact + ring * 0.55) * 1.1)
    wet = stadium_reverb(dry, wet=0.30, decay_s=0.65)
    return scale_to_peak_db(fade_edges(wet, 0.0003, 0.12), -1.0)


def synth_net_swish(variant):
    rng = np.random.default_rng(700 + variant)
    dur = 0.56
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    # Fibrous nylon ripple modulated by fluttering cord tension
    ripple_lfo = 0.55 + 0.45 * np.sin(2.0 * np.pi * (21.0 + 4.0 * variant) * t + 0.4)
    burst_env = (1.0 - np.exp(-t / 0.012)) * np.exp(-t / 0.14)
    swish = np.zeros(n, dtype=np.float64)
    for lo, hi, w in [(650.0, 1450.0, 0.5), (1800.0, 3400.0, 0.85), (4100.0, 7200.0, 0.55)]:
        band = fft_filter(rng.standard_normal(n), lo, hi)
        swish += band * w
    swish *= burst_env * ripple_lfo
    # Subtle rope/stanchion tug
    tug = pitch_drop_sine(n, 102.0, 52.0, 0.03, 0.06) * 0.30
    wet = stadium_reverb(swish * 0.6 + tug, wet=0.22, decay_s=0.35)
    return scale_to_peak_db(fade_edges(wet, 0.002, 0.06), -1.8)


def synth_gk_catch(variant):
    rng = np.random.default_rng(800 + variant)
    dur = 0.32
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    # Latex glove smack + cushioned ball stop (double transient separated by ~14 ms)
    t2 = np.maximum(t - 0.014, 0.0)
    palm1 = fft_filter(rng.standard_normal(n), 1100.0, 3600.0) * np.exp(-t / 0.008) * 0.85
    palm2 = fft_filter(rng.standard_normal(n), 900.0, 2800.0) * np.exp(-t2 / 0.012) * (t >= 0.014) * 0.55
    thud = pitch_drop_sine(n, 132.0 - 8 * variant, 58.0, 0.018, 0.040) * 0.80
    dry = fft_peaking(palm1 + palm2 + thud, 1850.0, 2.2, 4.5)
    wet = stadium_reverb(dry, wet=0.14, decay_s=0.28)
    return scale_to_peak_db(fade_edges(wet, 0.0005, 0.03), -1.4)


def synth_gk_parry(variant):
    rng = np.random.default_rng(850 + variant)
    dur = 0.42
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    # Sharp glove punch deflection
    punch = pitch_drop_sine(n, 165.0 + 10 * variant, 68.0, 0.015, 0.034) * 0.85
    slap = fft_filter(rng.standard_normal(n), 1400.0, 4800.0) * np.exp(-t / 0.010) * 0.95
    deflect = fft_filter(rng.standard_normal(n), 750.0, 2600.0) * np.exp(-np.maximum(t - 0.006, 0.0) / 0.065) * 0.40
    dry = np.tanh((punch + slap + deflect) * 1.25)
    wet = stadium_reverb(dry, wet=0.24, decay_s=0.40)
    return scale_to_peak_db(fade_edges(wet, 0.0004, 0.04), -1.2)


def synth_tackle_slide(variant):
    rng = np.random.default_rng(900 + variant)
    dur = 0.78
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    # Hip/boot drop impact
    body = pitch_drop_sine(n, 112.0 - 6 * variant, 46.0, 0.025, 0.075) * 0.78
    # Turf tearing & grass-scrape friction envelope (rises quickly, sustains, tapers)
    scrape_env = (1.0 - np.exp(-t / 0.018)) * np.exp(-np.maximum(t - 0.14, 0.0) / 0.22)
    grit = 0.7 + 0.3 * fft_filter(rng.standard_normal(n), 12.0, 45.0)
    grass = fft_filter(rng.standard_normal(n), 950.0, 5200.0) * scrape_env * np.clip(grit, 0.3, 1.3) * 0.75
    turf_low = fft_filter(rng.standard_normal(n), 160.0, 480.0) * scrape_env * 0.45
    # Ball poke contact at ~0.09s
    tb = np.maximum(t - 0.09, 0.0)
    poke = (t >= 0.09) * (pitch_drop_sine(n, 165.0, 72.0, 0.015, 0.03) * np.exp(-tb / 0.035)) * 0.45
    wet = stadium_reverb(body + grass + turf_low + poke, wet=0.18, decay_s=0.35)
    return scale_to_peak_db(fade_edges(wet, 0.001, 0.06), -1.4)


def synth_tackle_stand(variant):
    rng = np.random.default_rng(950 + variant)
    dur = 0.28
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    # Boot-on-ball & studs-on-turf crunch
    thud = pitch_drop_sine(n, 152.0 - 8 * variant, 64.0, 0.015, 0.036) * 0.85
    crunch = fft_filter(rng.standard_normal(n), 1100.0, 4400.0) * np.exp(-t / 0.022) * 0.75
    t2 = np.maximum(t - 0.024, 0.0)
    studs = (t >= 0.024) * fft_filter(rng.standard_normal(n), 600.0, 2200.0) * np.exp(-t2 / 0.032) * 0.45
    wet = stadium_reverb(thud + crunch + studs, wet=0.15, decay_s=0.30)
    return scale_to_peak_db(fade_edges(wet, 0.0005, 0.03), -1.5)


def synth_ball_bounce_grass(variant):
    rng = np.random.default_rng(1000 + variant)
    dur = 0.20
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    thump = pitch_drop_sine(n, 172.0 + 12 * variant, 84.0, 0.012, 0.028) * 0.78
    grass = fft_filter(rng.standard_normal(n), 1400.0, 4200.0) * np.exp(-t / 0.015) * 0.28
    wet = stadium_reverb(thump + grass, wet=0.10, decay_s=0.22)
    return scale_to_peak_db(fade_edges(wet, 0.0008, 0.025), -2.2)


def synth_ball_bounce_wet(variant):
    rng = np.random.default_rng(1050 + variant)
    dur = 0.34
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    thump = pitch_drop_sine(n, 158.0 + 10 * variant, 76.0, 0.014, 0.032) * 0.68
    # Main water sheet splash
    splash = fft_filter(rng.standard_normal(n), 1600.0, 8200.0) * (1.0 - np.exp(-t / 0.003)) * np.exp(-t / 0.055) * 0.85
    # Scattered droplet pops
    droplets = np.zeros(n, dtype=np.float64)
    for _ in range(36):
        pos = int(rng.uniform(0.015, 0.24) * SR)
        f_drop = rng.uniform(900.0, 3200.0)
        amp = rng.uniform(0.08, 0.25) * math.exp(-(pos / SR) / 0.10)
        ln = min(int(0.018 * SR), n - pos)
        if ln > 4:
            dt = np.arange(ln) / SR
            droplets[pos : pos + ln] += amp * np.sin(2.0 * np.pi * f_drop * dt) * np.exp(-dt / 0.004)
    wet = stadium_reverb(thump + splash + droplets, wet=0.14, decay_s=0.28)
    return scale_to_peak_db(fade_edges(wet, 0.0005, 0.03), -1.5)


def _whistle_burst(n, t, start_s, dur_s, rng, f_base=2880.0, pea_hz=42.0, trill_depth=0.28):
    """Realistic cork-pea referee whistle segment with dual-tone beating and breath noise."""
    gate = ((t >= start_s) & (t <= start_s + dur_s)).astype(np.float64)
    # Smooth 8 ms attack and 14 ms release
    env = fft_filter(gate, lo=None, hi=65.0, order=2)
    env = np.clip(env, 0.0, 1.0)
    # Slow jitter on pea speed for organic breath modulation
    jitter = fft_filter(rng.standard_normal(n), lo=None, hi=8.0, order=2)
    pea_mod = np.sin(2.0 * np.pi * pea_hz * t + 0.5 * jitter)
    am = 1.0 - trill_depth * (0.5 + 0.5 * pea_mod)
    f_mod = f_base + 85.0 * pea_mod
    phase1 = 2.0 * np.pi * np.cumsum(f_mod) / SR
    phase2 = 2.0 * np.pi * np.cumsum(f_mod * 1.095) / SR
    tone = 0.68 * np.sin(phase1) + 0.34 * np.sin(phase2 + 0.4) + 0.14 * np.sin(phase1 * 2.0)
    breath = fft_filter(rng.standard_normal(n), 2200.0, 6200.0) * 0.20
    return (tone * am + breath) * env


def synth_whistle(kind):
    rng = np.random.default_rng(1100 + hash(kind) % 1000)
    if kind == "kickoff":
        dur, segs = 0.78, [(0.02, 0.42, 2900.0, 40.0, 0.22)]
    elif kind == "foul":
        dur, segs = 0.96, [(0.02, 0.21, 2960.0, 44.0, 0.26), (0.31, 0.32, 3020.0, 46.0, 0.28)]
    elif kind == "offside":
        dur, segs = 0.88, [(0.02, 0.52, 3050.0, 48.0, 0.38)]
    elif kind == "halftime":
        dur, segs = 1.38, [(0.02, 0.48, 2920.0, 42.0, 0.25), (0.62, 0.22, 2970.0, 44.0, 0.24)]
    elif kind == "fulltime":
        dur, segs = 1.98, [
            (0.02, 0.44, 2910.0, 42.0, 0.24),
            (0.56, 0.20, 2950.0, 44.0, 0.24),
            (0.88, 0.64, 3020.0, 46.0, 0.30),
        ]
    else:
        raise ValueError(kind)

    n = int(round(dur * SR))
    t = np.arange(n) / SR
    sig = np.zeros(n, dtype=np.float64)
    for st, d, fb, phz, td in segs:
        sig += _whistle_burst(n, t, st, d, rng, fb, phz, td)
    wet = stadium_reverb(sig, wet=0.32, decay_s=0.55)
    return scale_to_peak_db(fade_edges(wet, 0.002, 0.08), -1.6)


# ---------------------------------------------------------------------------
# Crowd & Ambient synthesizers (stereo, 44.1 kHz)
# ---------------------------------------------------------------------------

def _shape_crowd_formants(x, mode="calm"):
    """Shapes broadband noise through multi-band vocal crowd formants."""
    y = fft_filter(x, 120.0, 3800.0, order=2)
    if mode == "calm":
        y = fft_peaking(y, 290.0, 2.0, 5.0)
        y = fft_peaking(y, 620.0, 2.5, 4.0)
        y = fft_peaking(y, 1300.0, 3.0, 2.5)
        y = fft_peaking(y, 2600.0, 2.2, -3.5)
    elif mode == "tense":
        y = fft_peaking(y, 380.0, 2.0, 5.0)
        y = fft_peaking(y, 880.0, 2.5, 5.5)
        y = fft_peaking(y, 1950.0, 2.5, 4.0)
    elif mode == "roar":
        y = fft_peaking(y, 340.0, 1.8, 6.5)
        y = fft_peaking(y, 760.0, 2.2, 7.0)
        y = fft_peaking(y, 1550.0, 2.5, 5.0)
        y = fft_peaking(y, 2750.0, 2.2, 2.5)
    elif mode == "boo":
        y = fft_peaking(y, 240.0, 2.2, 7.5)
        y = fft_peaking(y, 510.0, 2.5, 6.0)
        y = fft_peaking(y, 1400.0, 2.0, 1.5)
    return y


def synth_crowd_bed_calm():
    dur = 8.0
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    rng = np.random.default_rng(2001)
    l_raw = circular_filtered_noise(rng, n, 110.0, 3600.0, pink=True)
    r_raw = circular_filtered_noise(rng, n, 110.0, 3600.0, pink=True)
    # Small cross-bleed for natural stadium air
    base = stereo_widen(l_raw, r_raw, width=0.82)
    bed = _shape_crowd_formants(base, "calm")
    # Periodic stadium breathing swells (integer cycles over 8.0s!)
    swell_l = 0.86 + 0.14 * np.sin(2.0 * np.pi * (2.0 / dur) * t + 0.3) + 0.06 * np.sin(2.0 * np.pi * (5.0 / dur) * t)
    swell_r = 0.86 + 0.14 * np.sin(2.0 * np.pi * (2.0 / dur) * t + 1.4) + 0.06 * np.sin(2.0 * np.pi * (5.0 / dur) * t + 1.1)
    bed[:, 0] *= swell_l
    bed[:, 1] *= swell_r
    # Distant wrapped chatter ripples
    chatter_l = circular_filtered_noise(rng, n, 500.0, 1800.0, pink=False)
    chatter_r = circular_filtered_noise(rng, n, 500.0, 1800.0, pink=False)
    mod_l = 0.5 + 0.5 * np.sin(2.0 * np.pi * (3.0 / dur) * t)
    mod_r = 0.5 + 0.5 * np.sin(2.0 * np.pi * (4.0 / dur) * t + 0.9)
    bed[:, 0] += chatter_l * mod_l * 0.10
    bed[:, 1] += chatter_r * mod_r * 0.10
    return scale_to_rms_db(bed, -20.0, -3.0)


def synth_crowd_bed_tense():
    dur = 8.0
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    rng = np.random.default_rng(2002)
    l_raw = circular_filtered_noise(rng, n, 130.0, 4400.0, pink=True)
    r_raw = circular_filtered_noise(rng, n, 130.0, 4400.0, pink=True)
    bed = _shape_crowd_formants(stereo_widen(l_raw, r_raw, 0.88), "tense")
    # Symmetric cosine swells so head and tail RMS match smoothly over the 8s period
    pulse = 0.92 + 0.06 * np.cos(2.0 * np.pi * (4.0 / dur) * t) + 0.04 * np.cos(2.0 * np.pi * (12.0 / dur) * t)
    bed *= pulse[:, None]
    # Periodic anticipatory claps (spaced evenly in phase across the loop, away from boundary)
    claps = np.zeros((n, 2), dtype=np.float64)
    clap_template_len = int(0.025 * SR)
    dt = np.arange(clap_template_len) / SR
    margin = int(0.15 * SR)
    for _ in range(96):
        pos = int(rng.integers(margin, n - margin - clap_template_len))
        pan = rng.uniform(0.15, 0.85)
        imp = fft_filter(rng.standard_normal(clap_template_len), 900.0, 3200.0) * np.exp(-dt / 0.0055)
        claps[pos : pos + clap_template_len, 0] += imp * math.cos(pan * 0.5 * math.pi) * 0.22
        claps[pos : pos + clap_template_len, 1] += imp * math.sin(pan * 0.5 * math.pi) * 0.22
    out = bed + claps
    return scale_to_rms_db(out, -19.0, -3.0)


def synth_crowd_roar_goal(variant):
    dur = 4.5
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    rng = np.random.default_rng(2100 + variant)
    l_noise = pink_noise(rng, n)
    r_noise = pink_noise(rng, n)
    roar = _shape_crowd_formants(stereo_widen(l_noise, r_noise, 0.90), "roar")
    # Explosive stadium eruption + second cheer wave + long stadium bowl decay
    wave1 = (1.0 - np.exp(-t / 0.075)) * np.exp(-np.maximum(t - 0.35, 0.0) / 1.45)
    wave2 = 0.42 * np.exp(-((t - 1.55) / 0.65) ** 2)
    env = np.clip(wave1 + wave2, 0.0, 1.35)
    # Add sub-crowd stadium thump at goal explosion + upper cheering choir shimmer
    sub_boom = fft_filter(stereo_widen(pink_noise(rng, n), pink_noise(rng, n), 0.5), 55.0, 180.0) * np.exp(-t / 0.45)[:, None] * 0.45
    upper_cheer = fft_filter(stereo_widen(rng.standard_normal(n), rng.standard_normal(n), 0.95), 1800.0, 5600.0) * env[:, None] * 0.28
    out = roar * env[:, None] + sub_boom + upper_cheer
    out = stadium_reverb(out, wet=0.36, decay_s=0.90)
    return scale_to_peak_db(fade_edges(out, 0.005, 0.35), -0.9)


def synth_crowd_groan_miss(variant):
    dur = 2.2
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    rng = np.random.default_rng(2200 + variant)
    # Descending vocal formant swell ("ooh -> aww") via time-varying blend between 2 formant banks
    l_n = pink_noise(rng, n)
    r_n = pink_noise(rng, n)
    src = stereo_widen(l_n, r_n, 0.85)
    ooh = fft_peaking(fft_peaking(fft_filter(src, 150.0, 2200.0), 480.0, 3.0, 8.0), 1080.0, 3.2, 6.0)
    aww = fft_peaking(fft_peaking(fft_filter(src, 120.0, 1800.0), 330.0, 3.0, 8.0), 680.0, 3.0, 6.5)
    blend = np.clip(t / 1.1, 0.0, 1.0)[:, None]
    swell = (1.0 - np.exp(-t / 0.14)) * np.exp(-np.maximum(t - 0.38, 0.0) / 0.55)
    out = ((1.0 - blend) * ooh + blend * aww) * swell[:, None]
    out = stadium_reverb(out, wet=0.30, decay_s=0.55)
    return scale_to_peak_db(fade_edges(out, 0.01, 0.25), -1.5)


def synth_crowd_applause(variant):
    dur = 2.8
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    rng = np.random.default_rng(2300 + variant)
    out = np.zeros((n, 2), dtype=np.float64)
    # Dense stochastic cluster of 700 hand claps across stereo field
    cl_len = int(0.024 * SR)
    dt = np.arange(cl_len) / SR
    for _ in range(700):
        # Concentrate density between 0.08s and 1.6s
        u = rng.beta(1.6, 2.5)
        pos = int(u * (dur - 0.15) * SR)
        if pos + cl_len >= n:
            continue
        pan = rng.uniform(0.05, 0.95)
        center = rng.uniform(1100.0, 2600.0)
        clap = fft_filter(rng.standard_normal(cl_len), center * 0.6, center * 1.8, order=2) * np.exp(-dt / rng.uniform(0.004, 0.008))
        gain = rng.uniform(0.3, 1.0)
        out[pos : pos + cl_len, 0] += clap * math.cos(pan * 0.5 * math.pi) * gain
        out[pos : pos + cl_len, 1] += clap * math.sin(pan * 0.5 * math.pi) * gain
    # Warm crowd bed underneath applause
    bed = _shape_crowd_formants(stereo_widen(pink_noise(rng, n), pink_noise(rng, n), 0.8), "calm")
    bed_env = (1.0 - np.exp(-t / 0.12)) * np.exp(-np.maximum(t - 0.6, 0.0) / 0.85)
    out = out * 0.35 + bed * bed_env[:, None] * 0.40
    out = stadium_reverb(out, wet=0.28, decay_s=0.55)
    return scale_to_peak_db(fade_edges(out, 0.01, 0.28), -1.5)


def synth_crowd_boo_foul():
    dur = 2.2
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    rng = np.random.default_rng(2400)
    src = stereo_widen(pink_noise(rng, n), pink_noise(rng, n), 0.88)
    boo = _shape_crowd_formants(src, "boo")
    # Add two distant fan protest whistles inside the crowd mix
    w1 = _whistle_burst(n, t, 0.25, 0.55, rng, 2820.0, 38.0, 0.25) * 0.07
    w2 = _whistle_burst(n, t, 0.42, 0.65, rng, 3090.0, 42.0, 0.25) * 0.06
    env = (1.0 - np.exp(-t / 0.10)) * np.exp(-np.maximum(t - 0.55, 0.0) / 0.58)
    out = boo * env[:, None] + stereo_widen(w1, w2, 0.8)
    out = stadium_reverb(out, wet=0.30, decay_s=0.55)
    return scale_to_peak_db(fade_edges(out, 0.01, 0.25), -1.4)


def synth_crowd_chant(variant):
    dur = 4.0
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    rng = np.random.default_rng(2500 + variant)
    out = np.zeros((n, 2), dtype=np.float64)
    # Rhythmic stadium drum + clap + vocal chant cadence
    if variant == 0:
        drum_times = [0.05, 0.58, 1.95, 2.48]
        clap_times = [1.10, 1.36, 1.62, 3.00, 3.26, 3.52]
        hey_times = [1.62, 3.52]
    else:
        drum_times = [0.05, 0.42, 0.98, 2.05, 2.42, 2.98]
        clap_times = [0.68, 1.35, 1.60, 2.68, 3.35, 3.60]
        hey_times = [1.60, 3.60]

    drum_len = int(0.18 * SR)
    for dt0 in drum_times:
        pos = int(dt0 * SR)
        if pos + drum_len < n:
            d = pitch_drop_sine(drum_len, 108.0, 44.0, 0.03, 0.09) * 0.95
            out[pos : pos + drum_len, 0] += d
            out[pos : pos + drum_len, 1] += d

    # Crowd clap clusters per beat
    cl_len = int(0.025 * SR)
    cdt = np.arange(cl_len) / SR
    for ct0 in clap_times:
        for _ in range(45):
            pos = int((ct0 + rng.normal(0.0, 0.018)) * SR)
            if 0 <= pos and pos + cl_len < n:
                pan = rng.uniform(0.1, 0.9)
                clap = fft_filter(rng.standard_normal(cl_len), 950.0, 3200.0) * np.exp(-cdt / 0.006)
                out[pos : pos + cl_len, 0] += clap * math.cos(pan * 0.5 * math.pi) * 0.16
                out[pos : pos + cl_len, 1] += clap * math.sin(pan * 0.5 * math.pi) * 0.16

    # Crowd chant melody drone + "hey!" swells
    crowd_base = _shape_crowd_formants(stereo_widen(pink_noise(rng, n), pink_noise(rng, n), 0.85), "tense")
    chant_env = np.full(n, 0.25, dtype=np.float64)
    for ht in hey_times:
        chant_env += 0.65 * np.exp(-((t - (ht + 0.08)) / 0.22) ** 2)
    out += crowd_base * chant_env[:, None] * 0.55
    out = stadium_reverb(out, wet=0.34, decay_s=0.70)
    return scale_to_peak_db(fade_edges(out, 0.02, 0.25), -1.3)


def synth_ambient_rain():
    dur = 6.0
    n = int(round(dur * SR))
    rng = np.random.default_rng(3001)
    l_sheet = circular_filtered_noise(rng, n, 900.0, 9500.0, pink=True)
    r_sheet = circular_filtered_noise(rng, n, 900.0, 9500.0, pink=True)
    rain = stereo_widen(l_sheet, r_sheet, 0.90)
    # Distant roof rumble + slow periodic rain gust modulation
    rumble_l = circular_filtered_noise(rng, n, 120.0, 500.0, pink=True) * 0.25
    rumble_r = circular_filtered_noise(rng, n, 120.0, 500.0, pink=True) * 0.25
    t = np.arange(n) / SR
    gust = 0.88 + 0.12 * np.sin(2.0 * np.pi * (2.0 / dur) * t + 0.6)
    rain = rain * gust[:, None] + np.column_stack([rumble_l, rumble_r])
    # Circularly wrapped individual droplet patters
    drop_len = int(0.012 * SR)
    dt = np.arange(drop_len) / SR
    for _ in range(320):
        pos = int(rng.integers(0, n))
        pan = rng.uniform(0.05, 0.95)
        f = rng.uniform(1800.0, 5500.0)
        imp = np.sin(2.0 * np.pi * f * dt) * np.exp(-dt / 0.0022) * rng.uniform(0.08, 0.25)
        idx = (pos + np.arange(drop_len)) % n
        rain[idx, 0] += imp * math.cos(pan * 0.5 * math.pi)
        rain[idx, 1] += imp * math.sin(pan * 0.5 * math.pi)
    return scale_to_rms_db(rain, -21.0, -3.0)


def synth_ambient_wind():
    dur = 6.0
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    rng = np.random.default_rng(3002)
    # Two cross-modulated howling bands for stadium canopy wind gusts (all periodic on dur)
    lo_l = circular_filtered_noise(rng, n, 130.0, 380.0, pink=True)
    lo_r = circular_filtered_noise(rng, n, 130.0, 380.0, pink=True)
    hi_l = fft_peaking(circular_filtered_noise(rng, n, 420.0, 960.0, pink=True), 640.0, 3.5, 8.0)
    hi_r = fft_peaking(circular_filtered_noise(rng, n, 420.0, 960.0, pink=True), 680.0, 3.5, 8.0)
    g1 = 0.60 + 0.40 * np.sin(2.0 * np.pi * (1.0 / dur) * t)
    g2 = 0.50 + 0.50 * np.sin(2.0 * np.pi * (2.0 / dur) * t + 1.2)
    l = lo_l * g1 + hi_l * (g1 * g2) * 0.42
    r = lo_r * (0.60 + 0.40 * np.sin(2.0 * np.pi * (1.0 / dur) * t + 0.45)) + hi_r * (g1 * g2) * 0.42
    return scale_to_rms_db(stereo_widen(l, r, 0.90), -22.0, -3.0)


# ---------------------------------------------------------------------------
# UI & Broadcast Stingers (stereo, 44.1 kHz)
# ---------------------------------------------------------------------------

def synth_ui_navigate():
    dur = 0.095
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    # Crisp EA-style glassy tick
    tick = (
        np.sin(2.0 * np.pi * 1318.5 * t) * np.exp(-t / 0.016) * 0.60
        + np.sin(2.0 * np.pi * 2637.0 * t + 0.3) * np.exp(-t / 0.009) * 0.35
        + pitch_drop_sine(n, 420.0, 180.0, 0.004, 0.010) * 0.30
    )
    out = stereo_widen(tick, tick * 0.96, 0.4)
    return scale_to_peak_db(fade_edges(out, 0.0005, 0.015), -3.5)


def synth_ui_confirm():
    dur = 0.30
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    # Punchy modern console confirm chord/click (D5-A5-E6 open fifth + ninth shimmer)
    sub_click = pitch_drop_sine(n, 160.0, 72.0, 0.008, 0.025) * 0.55
    l = (
        sub_click
        + np.sin(2.0 * np.pi * 587.33 * t) * np.exp(-t / 0.095) * 0.45
        + np.sin(2.0 * np.pi * 880.00 * t) * np.exp(-t / 0.110) * 0.40
        + np.sin(2.0 * np.pi * 1318.5 * t + 0.2) * np.exp(-t / 0.085) * 0.25
    )
    r = (
        sub_click
        + np.sin(2.0 * np.pi * 589.00 * t + 0.1) * np.exp(-t / 0.095) * 0.45
        + np.sin(2.0 * np.pi * 878.00 * t + 0.3) * np.exp(-t / 0.110) * 0.40
        + np.sin(2.0 * np.pi * 1321.0 * t + 0.4) * np.exp(-t / 0.085) * 0.25
    )
    out = stadium_reverb(np.column_stack([l, r]), wet=0.12, decay_s=0.22)
    return scale_to_peak_db(fade_edges(out, 0.0005, 0.04), -2.0)


def synth_ui_back():
    dur = 0.15
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    # Soft muted downward click
    tone = pitch_drop_sine(n, 640.0, 310.0, 0.018, 0.040) * 0.65
    tone += np.sin(2.0 * np.pi * 310.0 * t) * np.exp(-t / 0.030) * 0.30
    tone = fft_filter(tone, 80.0, 2200.0, order=2)
    return scale_to_peak_db(fade_edges(stereo_widen(tone, tone * 0.97, 0.3), 0.0008, 0.02), -3.5)


def synth_ui_kickoff_whoosh():
    dur = 0.96
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    rng = np.random.default_rng(4001)
    # Cinematic broadcast whoosh + sub drop
    l_n = rng.standard_normal(n)
    r_n = rng.standard_normal(n)
    whoosh_lo = fft_filter(stereo_widen(l_n, r_n, 0.9), 180.0, 1200.0)
    whoosh_hi = fft_filter(stereo_widen(l_n, r_n, 0.9), 1200.0, 5800.0)
    rise = np.exp(-((t - 0.32) / 0.14) ** 2)
    tail = np.exp(-np.maximum(t - 0.32, 0.0) / 0.22) * (t >= 0.28)
    swish = whoosh_lo * (0.4 * rise + 0.5 * tail)[:, None] + whoosh_hi * rise[:, None] * 0.75
    # Sub impact at t=0.32s
    t_sub = np.maximum(t - 0.30, 0.0)
    sub_n = len(t_sub)
    sub = (t >= 0.30) * np.sin(2.0 * np.pi * (92.0 * np.exp(-t_sub / 0.08) + 38.0) * t_sub) * np.exp(-t_sub / 0.28) * 0.85
    # Warm octave pad bloom
    pad = (np.sin(2.0 * np.pi * 146.83 * t) + 0.6 * np.sin(2.0 * np.pi * 220.0 * t)) * np.exp(-((t - 0.42) / 0.24) ** 2) * 0.25
    out = swish + np.column_stack([sub + pad, sub + pad * 0.95])
    out = stadium_reverb(out, wet=0.28, decay_s=0.55)
    return scale_to_peak_db(fade_edges(out, 0.01, 0.15), -1.4)


def _brass_chord(t, freqs, detune_cents=7.0):
    sig_l = np.zeros_like(t)
    sig_r = np.zeros_like(t)
    ratio = 2.0 ** (detune_cents / 1200.0)
    for f in freqs:
        for h_idx, h_amp in [(1, 1.0), (2, 0.52), (3, 0.28), (4, 0.14)]:
            sig_l += h_amp * np.sin(2.0 * np.pi * (f * ratio) * h_idx * t)
            sig_r += h_amp * np.sin(2.0 * np.pi * (f / ratio) * h_idx * t + 0.3)
    return np.column_stack([sig_l, sig_r]) / max(len(freqs), 1)


def synth_stinger_goal():
    dur = 1.60
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    rng = np.random.default_rng(4002)
    # Broadcast fanfare chord (D4-A4-D5-F#5) + riser whoosh + sub punch
    whoosh = fft_filter(stereo_widen(rng.standard_normal(n), rng.standard_normal(n), 0.9), 600.0, 5200.0)
    whoosh *= np.exp(-((t - 0.10) / 0.08) ** 2)[:, None] * 0.75
    chord = _brass_chord(t, [293.66, 440.0, 587.33, 739.99], detune_cents=8.0)
    chord = fft_filter(chord, 140.0, 3800.0, order=2)
    chord_env = (1.0 - np.exp(-t / 0.035)) * np.exp(-np.maximum(t - 0.22, 0.0) / 0.48)
    sub = pitch_drop_sine(n, 110.0, 46.0, 0.04, 0.18) * 0.70
    out = whoosh + chord * chord_env[:, None] * 0.55 + np.column_stack([sub, sub])
    out = stadium_reverb(out, wet=0.30, decay_s=0.65)
    return scale_to_peak_db(fade_edges(out, 0.002, 0.22), -1.2)


def synth_stinger_replay():
    dur = 0.56
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    rng = np.random.default_rng(4003)
    # Snappy TV replay whoosh + crisp two-note chime
    whoosh = fft_filter(stereo_widen(rng.standard_normal(n), rng.standard_normal(n), 0.9), 900.0, 6400.0)
    whoosh *= np.exp(-((t - 0.12) / 0.065) ** 2)[:, None] * 0.80
    chime_l = np.sin(2.0 * np.pi * 1046.5 * t) * np.exp(-t / 0.10) * 0.42
    t2 = np.maximum(t - 0.075, 0.0)
    chime_r = (t >= 0.075) * np.sin(2.0 * np.pi * 1567.98 * t2) * np.exp(-t2 / 0.13) * 0.45
    out = whoosh + stereo_widen(chime_l + chime_r * 0.6, chime_r + chime_l * 0.6, 0.7)
    out = stadium_reverb(out, wet=0.18, decay_s=0.30)
    return scale_to_peak_db(fade_edges(out, 0.002, 0.08), -1.5)


def synth_stinger_var():
    dur = 1.15
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    # Tense electronic VAR stinger: pulsing sub + sus4/tritone shimmer + crisp sonar ping
    pulse_env = 0.6 + 0.4 * np.sin(2.0 * np.pi * 4.5 * t)
    bass = np.sin(2.0 * np.pi * 110.0 * t) * pulse_env * np.exp(-t / 0.65) * 0.55
    pad = _brass_chord(t, [220.0, 311.13, 440.0, 659.25], detune_cents=5.0)
    pad = fft_filter(pad, 180.0, 2600.0, order=2) * ((1.0 - np.exp(-t / 0.04)) * np.exp(-t / 0.55))[:, None] * 0.45
    # Crisp radar ping at 0.05s and 0.42s
    ping = np.zeros(n, dtype=np.float64)
    for pt in (0.04, 0.42):
        tp = np.maximum(t - pt, 0.0)
        ping += (t >= pt) * np.sin(2.0 * np.pi * 1760.0 * tp) * np.exp(-tp / 0.12) * 0.35
    out = pad + np.column_stack([bass + ping, bass + ping * 0.92])
    out = stadium_reverb(out, wet=0.28, decay_s=0.55)
    return scale_to_peak_db(fade_edges(out, 0.002, 0.18), -1.4)


def synth_menu_ambience():
    """16s seamless warm atmospheric EA FC menu synth/pad bed at gentle -24 dBFS."""
    dur = 16.0
    n = int(round(dur * SR))
    t = np.arange(n) / SR
    rng = np.random.default_rng(4004)
    # 4-bar chord progression (4s each): Dm9 -> Bbmaj7 -> Gm7 -> A7sus4
    # Use integer-cycle frequencies snapped to 1/16 Hz resolution? Even better: crossfade-wrap a 17s synthesis!
    # Wait: if we generate 16.0s + 1.2s tail and equal-power overlap-add tail onto head, it is 100% seamless!
    xfade_s = 1.2
    xfade_n = int(round(xfade_s * SR))
    n_ext = n + xfade_n
    t_ext = np.arange(n_ext) / SR
    chords = [
        (0.0, 4.0, [146.83, 220.00, 261.63, 329.63, 349.23]),   # Dm9
        (4.0, 8.0, [116.54, 174.61, 220.00, 293.66, 349.23]),   # Bbmaj7
        (8.0, 12.0, [98.00, 146.83, 174.61, 233.08, 293.66]),   # Gm7
        (12.0, 17.2, [110.00, 164.81, 220.00, 293.66, 329.63]), # A7sus4 (overlaps smoothly into Dm9!)
    ]
    pad = np.zeros((n_ext, 2), dtype=np.float64)
    for t0, t1, freqs in chords:
        # Raised-cosine smooth chord crossfade envelope
        env = np.zeros(n_ext, dtype=np.float64)
        mask = (t_ext >= t0) & (t_ext <= t1)
        fade = 0.8
        in_m = (t_ext >= t0) & (t_ext < t0 + fade)
        mid_m = (t_ext >= t0 + fade) & (t_ext <= t1 - fade)
        out_m = (t_ext > t1 - fade) & (t_ext <= t1)
        env[in_m] = np.sin(0.5 * np.pi * (t_ext[in_m] - t0) / fade) ** 2
        env[mid_m] = 1.0
        env[out_m] = np.cos(0.5 * np.pi * (t_ext[out_m] - (t1 - fade)) / fade) ** 2
        voice = np.zeros((n_ext, 2), dtype=np.float64)
        for fi, f in enumerate(freqs):
            det = 1.0 + 0.0025 * ((fi % 2) * 2 - 1)
            voice[:, 0] += np.sin(2.0 * np.pi * f * det * t_ext) + 0.25 * np.sin(4.0 * np.pi * f * det * t_ext + 0.4)
            voice[:, 1] += np.sin(2.0 * np.pi * (f / det) * t_ext + 0.5) + 0.25 * np.sin(4.0 * np.pi * (f / det) * t_ext + 0.9)
        pad += voice / len(freqs) * env[:, None]

    # Warm filter + gentle atmospheric air shimmer
    pad = fft_filter(pad, 65.0, 1650.0, order=2)
    air = np.column_stack([
        circular_filtered_noise(rng, n, 400.0, 2400.0, pink=True),
        circular_filtered_noise(rng, n, 400.0, 2400.0, pink=True),
    ]) * 0.08

    # Equal-power circular overlap-add of the extra 1.2s onto the start of the 16s loop
    loop = pad[:n].copy()
    theta = np.linspace(0.0, 0.5 * np.pi, xfade_n)[:, None]
    loop[:xfade_n] = pad[:xfade_n] * np.sin(theta) + pad[n : n + xfade_n] * np.cos(theta)
    loop += air
    # Gentle slow breathing modulation (periodic over 16s)
    lfo = 0.88 + 0.12 * np.sin(2.0 * np.pi * (2.0 / dur) * t)
    loop *= lfo[:, None]
    return scale_to_rms_db(loop, -24.0, -8.0)


# ---------------------------------------------------------------------------
# Catalog & Audit
# ---------------------------------------------------------------------------

def build_catalog():
    return {
        # SFX (33)
        "SFX/kick_pass_01.wav": lambda: synth_kick_pass(0),
        "SFX/kick_pass_02.wav": lambda: synth_kick_pass(1),
        "SFX/kick_pass_03.wav": lambda: synth_kick_pass(2),
        "SFX/kick_shot_01.wav": lambda: synth_kick_shot(0),
        "SFX/kick_shot_02.wav": lambda: synth_kick_shot(1),
        "SFX/kick_shot_03.wav": lambda: synth_kick_shot(2),
        "SFX/kick_power_01.wav": lambda: synth_kick_power(0),
        "SFX/kick_power_02.wav": lambda: synth_kick_power(1),
        "SFX/kick_soft_01.wav": lambda: synth_kick_soft(0),
        "SFX/kick_soft_02.wav": lambda: synth_kick_soft(1),
        "SFX/kick_header_01.wav": lambda: synth_kick_header(0),
        "SFX/kick_header_02.wav": lambda: synth_kick_header(1),
        "SFX/post_clang_01.wav": lambda: synth_post_clang(0),
        "SFX/post_clang_02.wav": lambda: synth_post_clang(1),
        "SFX/net_swish_01.wav": lambda: synth_net_swish(0),
        "SFX/net_swish_02.wav": lambda: synth_net_swish(1),
        "SFX/gk_catch_01.wav": lambda: synth_gk_catch(0),
        "SFX/gk_catch_02.wav": lambda: synth_gk_catch(1),
        "SFX/gk_parry_01.wav": lambda: synth_gk_parry(0),
        "SFX/gk_parry_02.wav": lambda: synth_gk_parry(1),
        "SFX/tackle_slide_01.wav": lambda: synth_tackle_slide(0),
        "SFX/tackle_slide_02.wav": lambda: synth_tackle_slide(1),
        "SFX/tackle_stand_01.wav": lambda: synth_tackle_stand(0),
        "SFX/tackle_stand_02.wav": lambda: synth_tackle_stand(1),
        "SFX/ball_bounce_grass_01.wav": lambda: synth_ball_bounce_grass(0),
        "SFX/ball_bounce_grass_02.wav": lambda: synth_ball_bounce_grass(1),
        "SFX/ball_bounce_wet_01.wav": lambda: synth_ball_bounce_wet(0),
        "SFX/ball_bounce_wet_02.wav": lambda: synth_ball_bounce_wet(1),
        "SFX/whistle_kickoff.wav": lambda: synth_whistle("kickoff"),
        "SFX/whistle_foul.wav": lambda: synth_whistle("foul"),
        "SFX/whistle_offside.wav": lambda: synth_whistle("offside"),
        "SFX/whistle_halftime.wav": lambda: synth_whistle("halftime"),
        "SFX/whistle_fulltime.wav": lambda: synth_whistle("fulltime"),
        # Crowd (11)
        "Crowd/crowd_bed_calm.wav": synth_crowd_bed_calm,
        "Crowd/crowd_bed_tense.wav": synth_crowd_bed_tense,
        "Crowd/crowd_roar_goal_01.wav": lambda: synth_crowd_roar_goal(0),
        "Crowd/crowd_roar_goal_02.wav": lambda: synth_crowd_roar_goal(1),
        "Crowd/crowd_groan_miss_01.wav": lambda: synth_crowd_groan_miss(0),
        "Crowd/crowd_groan_miss_02.wav": lambda: synth_crowd_groan_miss(1),
        "Crowd/crowd_applause_01.wav": lambda: synth_crowd_applause(0),
        "Crowd/crowd_applause_02.wav": lambda: synth_crowd_applause(1),
        "Crowd/crowd_boo_foul.wav": synth_crowd_boo_foul,
        "Crowd/crowd_chant_01.wav": lambda: synth_crowd_chant(0),
        "Crowd/crowd_chant_02.wav": lambda: synth_crowd_chant(1),
        # Ambient (2)
        "Ambient/ambient_rain.wav": synth_ambient_rain,
        "Ambient/ambient_wind.wav": synth_ambient_wind,
        # UI (8)
        "UI/ui_navigate.wav": synth_ui_navigate,
        "UI/ui_confirm.wav": synth_ui_confirm,
        "UI/ui_back.wav": synth_ui_back,
        "UI/ui_kickoff_whoosh.wav": synth_ui_kickoff_whoosh,
        "UI/stinger_goal.wav": synth_stinger_goal,
        "UI/stinger_replay.wav": synth_stinger_replay,
        "UI/stinger_var.wav": synth_stinger_var,
        "UI/menu_ambience.wav": synth_menu_ambience,
    }


def audit_wav_bank(out_dir, expected_rels):
    """Audits every WAV for 44100 Hz 16-bit PCM, peak < -0.5 dBFS, healthy RMS, and seamless loops."""
    errors = []
    for rel in sorted(expected_rels):
        path = os.path.join(out_dir, rel)
        if not os.path.exists(path):
            errors.append(f"{rel}: missing file")
            continue
        with wave.open(path, "rb") as wf:
            sr = wf.getframerate()
            sw = wf.getsampwidth()
            nch = wf.getnchannels()
            nf = wf.getnframes()
            raw = wf.readframes(nf)
        if sr != SR:
            errors.append(f"{rel}: sample rate {sr} != {SR}")
        if sw != 2:
            errors.append(f"{rel}: sample width {sw} != 2 (16-bit PCM)")
        if nf == 0:
            errors.append(f"{rel}: empty audio")
            continue
        data = np.frombuffer(raw, dtype=np.int16).astype(np.float64) / 32767.0
        if nch > 1:
            data = data.reshape(-1, nch)
        peak = float(np.max(np.abs(data)))
        peak_db = 20.0 * math.log10(max(peak, 1e-9))
        rms = float(np.sqrt(np.mean(data * data)))
        rms_db = 20.0 * math.log10(max(rms, 1e-9))
        if peak_db >= -0.5:
            errors.append(f"{rel}: peak {peak_db:.2f} dBFS >= -0.5 dBFS (clipping risk)")
        if rms_db < -42.0:
            errors.append(f"{rel}: rms {rms_db:.2f} dBFS too quiet")
        if rel == "UI/menu_ambience.wav" and not (-26.0 <= rms_db <= -22.0):
            errors.append(f"{rel}: menu_ambience rms {rms_db:.2f} dBFS outside [-26, -22] dBFS")
        if rel in LOOP_CLIPS:
            if nch != 2:
                errors.append(f"{rel}: seamless loop must be stereo")
            edge_jump = float(np.max(np.abs(data[0] - data[-1])))
            # Check continuity relative to signal RMS (and absolute < 0.03)
            if edge_jump > 0.03:
                errors.append(f"{rel}: loop boundary discontinuity {edge_jump:.5f} > 0.03")
            win = min(int(0.25 * SR), len(data) // 4)
            rms_head = float(np.sqrt(np.mean(data[:win] ** 2)))
            rms_tail = float(np.sqrt(np.mean(data[-win:] ** 2)))
            diff_db = abs(20.0 * math.log10(max(rms_head, 1e-9) / max(rms_tail, 1e-9)))
            if diff_db > 2.5:
                errors.append(f"{rel}: loop head/tail RMS mismatch {diff_db:.2f} dB")
        print(f"  OK {rel:34s} {nch}ch {nf/sr:5.2f}s  peak={peak_db:6.2f} dBFS  rms={rms_db:6.2f} dBFS")
    return errors


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--out", default=DEFAULT_OUT)
    ap.add_argument("--audit-only", action="store_true")
    a = ap.parse_args(argv)

    catalog = build_catalog()
    if not a.audit_only:
        print(f"Generating {len(catalog)} WAV assets into {a.out}...")
        for rel, fn in catalog.items():
            write_wav(os.path.join(a.out, rel), fn())
    print(f"Auditing {len(catalog)} WAV assets...")
    errors = audit_wav_bank(a.out, catalog.keys())
    if errors:
        print("AUDIT FAILED:", file=sys.stderr)
        for e in errors:
            print(" ", e, file=sys.stderr)
        sys.exit(1)
    print(f"ALL {len(catalog)} WAV ASSETS PASSED AUDIT.")


if __name__ == "__main__":
    main()
