#!/usr/bin/env python3
"""Mixes match audio (SFX, crowd beds/reactions, stingers, PA, and commentary) onto a capture recording.

    mix_capture.py <capture dir> [ffmpeg]   -> <capture dir>/gameplay_audio.mp4, commentary_mix.wav

Reads <dir>/commentary_cues.jsonl (written by SinglePlayerCapture: video time, voice, clip ids) and, when present,
<dir>/match_audio_cues.jsonl (SFX, CrowdReaction, UiStinger, BedMix, PA events emitted by MatchAudioPlanner /
runtime audio). Mixes real 44.1 kHz WAVs from OpenFifa/Assets/Resources/Audio (resampled to 24 kHz) plus Kokoro
clips from OpenFifa/Assets/StreamingAssets/Commentary/audio/en with broadcast ducking and peak limiting.
Falls back cleanly for legacy commentary_cues.jsonl-only recordings.
"""
import glob
import json
import math
import os
import subprocess
import sys

import numpy as np
import soundfile as sf

SR = 24000
GAP = 0.06
FADE = 0.12
FPS = 30
ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
CLIPS = os.path.join(ROOT, "OpenFifa/Assets/StreamingAssets/Commentary/audio/en")
AUDIO_BANK = os.path.join(ROOT, "OpenFifa/Assets/Resources/Audio")


def _lowpass_fft(x, cutoff_hz, sr):
    n = len(x)
    if n < 8 or cutoff_hz >= sr * 0.49:
        return x
    f = np.fft.rfftfreq(n, 1.0 / sr)
    h = 1.0 / np.sqrt(1.0 + (f / max(cutoff_hz, 50.0)) ** 8)
    if x.ndim == 1:
        return np.fft.irfft(np.fft.rfft(x) * h, n).astype(np.float32)
    out = np.empty_like(x, dtype=np.float32)
    for ch in range(x.shape[1]):
        out[:, ch] = np.fft.irfft(np.fft.rfft(x[:, ch]) * h, n).astype(np.float32)
    return out


def resample_audio(x, src_sr, dst_sr=SR, pitch=1.0):
    """Band-limited resample from src_sr to dst_sr with optional playback pitch multiplier."""
    pitch = float(np.clip(pitch, 0.5, 2.0))
    ratio = dst_sr / (src_sr * pitch)
    if abs(ratio - 1.0) < 1e-4:
        return np.asarray(x, dtype=np.float32)
    y = np.asarray(x, dtype=np.float32)
    if ratio < 0.98:
        # Anti-alias at Nyquist of the target rate in source-sample frequency units
        y = _lowpass_fft(y, 0.45 * src_sr * ratio, src_sr)
    n_out = max(1, int(round(len(y) * ratio)))
    xi = np.linspace(0.0, len(y) - 1, n_out, dtype=np.float64)
    xp = np.arange(len(y), dtype=np.float64)
    if y.ndim == 1:
        return np.interp(xi, xp, y).astype(np.float32)
    out = np.empty((n_out, y.shape[1]), dtype=np.float32)
    for ch in range(y.shape[1]):
        out[:, ch] = np.interp(xi, xp, y[:, ch])
    return out


def load(voice, cid, cache={}):
    key = (voice, cid)
    if key not in cache:
        x = None
        for v in (voice, "lead", "analyst", "pa"):
            p = os.path.join(CLIPS, v, cid + ".ogg")
            if os.path.exists(p):
                x, sr = sf.read(p, dtype="float32")
                if x.ndim > 1:
                    x = x.mean(axis=1)
                if sr != SR:
                    x = resample_audio(x, sr, SR)
                break
        cache[key] = x
    return cache[key]


def load_wav_base(clip_key, cache={}):
    """Loads and resamples a Resources/Audio WAV clip to 24 kHz stereo/mono (cached at pitch=1)."""
    clean = (clip_key or "").strip()
    if clean.startswith("Audio/"):
        clean = clean[len("Audio/"):]
    if clean.endswith(".wav"):
        clean = clean[:-4]
    if clean not in cache:
        p = os.path.join(AUDIO_BANK, clean + ".wav")
        if os.path.exists(p):
            x, sr = sf.read(p, dtype="float32")
            if sr != SR:
                x = resample_audio(x, sr, SR)
            cache[clean] = x
        else:
            cache[clean] = None
    return cache[clean]


def load_wav_pitched(clip_key, pitch=1.0, cache={}):
    pitch_q = round(float(np.clip(pitch, 0.5, 2.0)), 3)
    base = load_wav_base(clip_key)
    if base is None:
        return None
    if abs(pitch_q - 1.0) < 1e-3:
        return base
    k = (clip_key, pitch_q)
    if k not in cache:
        cache[k] = resample_audio(base, SR, SR, pitch=pitch_q)
    return cache[k]


def to_stereo_panned(x, pan=0.0):
    """Converts mono or stereo array to stereo with constant-power panning (-1..+1)."""
    pan = float(np.clip(pan, -1.0, 1.0))
    theta = (pan + 1.0) * (math.pi * 0.25)
    g_l = math.cos(theta)
    g_r = math.sin(theta)
    if x.ndim == 1:
        # Boost by sqrt(2) so pan=0 matches mono power
        return np.column_stack([x * (g_l * 1.4142), x * (g_r * 1.4142)]).astype(np.float32)
    if abs(pan) < 1e-3:
        return x[:, :2]
    return np.column_stack([x[:, 0] * (g_l * 1.4142), x[:, 1] * (g_r * 1.4142)]).astype(np.float32)


def tile_loop(x, n):
    """Tiles a seamless stereo loop to length n."""
    if x is None or len(x) == 0:
        return np.zeros((n, 2), np.float32)
    s = to_stereo_panned(x, 0.0)
    reps = (n // len(s)) + 1
    return np.tile(s, (reps, 1))[:n].astype(np.float32)


def crowd_bed(n, goal_times, seed=3):
    """Layered stadium crowd bed: uses real Resources/Audio loops when present, else synthetic noise."""
    calm_wav = load_wav_base("Crowd/crowd_bed_calm")
    tense_wav = load_wav_base("Crowd/crowd_bed_tense")
    t = np.arange(n, dtype=np.float32) / SR
    lvl = np.full(n, 0.25, np.float32)
    for g in goal_times:
        lvl = np.maximum(lvl, (0.25 + 0.75 * np.exp(-np.maximum(t - g, 0) / 4.0) * (t >= g - 0.3)).astype(np.float32))

    if calm_wav is not None:
        calm = tile_loop(calm_wav, n)
        tense = tile_loop(tense_wav, n) if tense_wav is not None else calm
        tense_w = np.clip((lvl - 0.25) / 0.65, 0.0, 1.0)[:, None]
        bed = calm * (1.0 - 0.65 * tense_w) + tense * tense_w
        return bed * (0.35 + 0.45 * lvl)[:, None]

    rng = np.random.default_rng(seed)
    out = np.zeros((n, 2), np.float32)
    f = np.fft.rfftfreq(n, 1 / SR)
    shape = 1 / np.sqrt(np.maximum(f, 20)) * (f > 150) * np.exp(-((f / 4000) ** 2))
    for ch in range(2):
        out[:, ch] = np.fft.irfft(np.fft.rfft(rng.standard_normal(n)) * shape, n).astype(np.float32)
    out /= np.abs(out).max() + 1e-9
    return out * (0.04 + 0.30 * lvl ** 1.6)[:, None]


def add_clip(bus, start_idx, clip_stereo, gain=1.0):
    if clip_stereo is None or start_idx >= len(bus) or start_idx < 0:
        return
    e = min(len(bus), start_idx + len(clip_stereo))
    bus[start_idx:e] += clip_stereo[: e - start_idx] * gain


def mix_match_audio_cues(n, rows, goals):
    """Mixes SFX, crowd reactions, stingers, PA, and continuous bed/ambience envelopes from match_audio_cues.jsonl."""
    sfx_bus = np.zeros((n, 2), np.float32)
    crowd_one_bus = np.zeros((n, 2), np.float32)
    stinger_bus = np.zeros((n, 2), np.float32)
    pa_bus = np.zeros((n, 2), np.float32)

    calm_pts = [(0, 0.85)]
    tense_pts = [(0, 0.10)]
    rain_pts = [(0, 0.0)]
    wind_pts = [(0, 0.12)]
    counts = {"sfx": 0, "crowd": 0, "stinger": 0, "pa": 0}

    for r in rows:
        t = float(r.get("t", 0.0))
        s0 = int(round(t * SR))
        kind = str(r.get("kind", r.get("cue", "Sfx"))).lower()
        clip = r.get("clip") or r.get("clipId")
        vol = float(r.get("vol", r.get("volume", 1.0)))
        pitch = float(r.get("pitch", 1.0))
        pan = float(r.get("pan", 0.0))

        if "calm" in r or "tense" in r or "rain" in r or "wind" in r or kind == "bedmix":
            idx = max(0, min(n - 1, s0))
            if "calm" in r:
                calm_pts.append((idx, float(r["calm"])))
            if "tense" in r:
                tense_pts.append((idx, float(r["tense"])))
            if "rain" in r:
                rain_pts.append((idx, float(r["rain"])))
            if "wind" in r:
                wind_pts.append((idx, float(r["wind"])))
            if kind == "bedmix":
                continue

        if not clip:
            continue

        if kind == "pa" or str(clip).startswith("pa/") or str(clip).startswith("line.pa_"):
            cid = clip[3:] if str(clip).startswith("pa/") else clip
            x = load("pa", cid)
            if x is not None:
                add_clip(pa_bus, s0, to_stereo_panned(x, pan * 0.25), vol * 0.65)
                counts["pa"] += 1
            continue

        x = load_wav_pitched(clip, pitch=pitch)
        if x is None:
            continue
        stereo = to_stereo_panned(x, pan)
        if kind in ("crowdreaction", "crowd") or str(clip).startswith("Crowd/"):
            add_clip(crowd_one_bus, s0, stereo, vol)
            counts["crowd"] += 1
        elif kind in ("uistinger", "stinger") or str(clip).startswith("UI/"):
            add_clip(stinger_bus, s0, stereo, vol)
            counts["stinger"] += 1
        else:
            add_clip(sfx_bus, s0, stereo, vol)
            counts["sfx"] += 1

    def interp_env(pts):
        pts_sorted = sorted(pts, key=lambda p: p[0])
        xs = np.array([p[0] for p in pts_sorted], dtype=np.float64)
        ys = np.array([p[1] for p in pts_sorted], dtype=np.float64)
        return np.interp(np.arange(n, dtype=np.float64), xs, ys).astype(np.float32)[:, None]

    calm_env = interp_env(calm_pts)
    tense_env = interp_env(tense_pts)
    rain_env = interp_env(rain_pts)
    wind_env = interp_env(wind_pts)

    # Goal excitement surge onto crowd beds
    t_arr = np.arange(n, dtype=np.float32) / SR
    for g in goals:
        surge = (0.75 * np.exp(-np.maximum(t_arr - g, 0) / 4.0) * (t_arr >= g - 0.3)).astype(np.float32)[:, None]
        tense_env = np.maximum(tense_env, surge)

    calm_loop = tile_loop(load_wav_base("Crowd/crowd_bed_calm"), n)
    tense_loop = tile_loop(load_wav_base("Crowd/crowd_bed_tense"), n)
    rain_loop = tile_loop(load_wav_base("Ambient/ambient_rain"), n)
    wind_loop = tile_loop(load_wav_base("Ambient/ambient_wind"), n)

    bed_bus = (calm_loop * calm_env * 0.48 + tense_loop * tense_env * 0.56
               + rain_loop * rain_env * 0.42 + wind_loop * wind_env * 0.35)
    return sfx_bus, crowd_one_bus, stinger_bus, pa_bus, bed_bus, counts


def main(cap, ffmpeg="ffmpeg"):
    frames = sorted(glob.glob(os.path.join(cap, "frames", "frame_*.png")))
    if not frames:
        sys.exit("no frames in " + cap)
    n = int(len(frames) / FPS * SR)
    cues_path = os.path.join(cap, "commentary_cues.jsonl")
    rows = [json.loads(l) for l in open(cues_path, encoding="utf-8") if l.strip()] if os.path.exists(cues_path) else []
    track = {"lead": np.zeros(n, np.float32), "analyst": np.zeros(n, np.float32)}
    active, goals = {}, []
    # Broadcast pacing guard: one voice at a time. A routine line (lull, on-the-ball call, analyst colour) is dropped
    # while anyone is still talking; a big moment (goal, shot, save, foul, card, offside, penalty) cuts in.
    BIG = ("line.goal", "line.shot", "line.power_shot", "line.save", "line.foul", "line.card", "line.offside",
           "line.penalty", "line.analyst.goal", "line.half_time", "line.full_time", "line.kickoff")
    busy_until, kept, dropped = 0, [], 0
    for r in rows:
        if r["cue"] != "Start":
            kept.append(r)
            continue
        big = any(c.startswith(BIG) for c in r["clips"])
        if r["t"] < busy_until and not big:
            dropped += 1
            continue
        dur = sum(len(load(r["voice"], c)) / SR + GAP for c in r["clips"] if load(r["voice"], c) is not None)
        busy_until = r["t"] + dur + 0.35
        kept.append(r)
    rows = kept
    for r in rows:
        v, s0 = r["voice"], int(r["t"] * SR)
        if v not in track:
            continue
        if r["cue"] == "Stop" and v in active:
            _, b = active.pop(v)
            f = int(FADE * SR)
            seg = track[v][s0:min(b, s0 + f)]
            seg *= np.linspace(1, 0, len(seg), dtype=np.float32)
            track[v][s0 + len(seg):b] = 0
            continue
        if r["cue"] != "Start" or s0 >= n:
            continue
        for ov in ("lead", "analyst"):
            if ov in active and active[ov][1] > s0:
                _, b = active.pop(ov)
                f = int(FADE * SR)
                seg = track[ov][s0:min(b, s0 + f)]
                seg *= np.linspace(1, 0, len(seg), dtype=np.float32)
                track[ov][s0 + len(seg):b] = 0
        if any(c.startswith("line.goal") for c in r["clips"]):
            goals.append(r["t"])
        pos = s0 + int(0.03 * SR)
        for cid in r["clips"]:
            x = load(v, cid)
            if x is None or pos >= n:
                continue
            e = min(n, pos + len(x))
            track[v][pos:e] += x[:e - pos]
            pos = e + int(GAP * SR)
        active[v] = (s0, pos)

    speech = track["lead"] + track["analyst"] * 0.95
    env = np.clip(np.convolve(np.abs(speech), np.ones(2400, dtype=np.float32) / 2400, mode="same") * 12.0, 0.0, 1.0)
    duck_bed = (1.0 - 0.55 * env)[:, None]

    match_cues_path = os.path.join(cap, "match_audio_cues.jsonl")
    if os.path.exists(match_cues_path):
        m_rows = [json.loads(l) for l in open(match_cues_path, encoding="utf-8") if l.strip()]
        sfx_bus, crowd_one_bus, stinger_bus, pa_bus, bed_bus, counts = mix_match_audio_cues(n, m_rows, goals)
        mix = (
            bed_bus * duck_bed
            + crowd_one_bus * (1.0 - 0.30 * env)[:, None] * 0.85
            + sfx_bus * (1.0 - 0.10 * env)[:, None] * 0.85
            + stinger_bus * 0.80
            + pa_bus * (1.0 - 0.45 * env)[:, None]
            + speech[:, None] * 0.92
        )
        mode_note = "full match audio (%d sfx, %d crowd, %d stingers, %d pa)" % (
            counts["sfx"], counts["crowd"], counts["stinger"], counts["pa"])
    else:
        bed = crowd_bed(n, goals)
        # Also drop real goal roars + broadcast goal stinger on commentary goal timestamps if WAVs exist
        extra = np.zeros((n, 2), np.float32)
        roar_wav = load_wav_base("Crowd/crowd_roar_goal_01")
        stinger_wav = load_wav_base("UI/stinger_goal")
        for g in goals:
            g0 = max(0, int((g - 0.15) * SR))
            if roar_wav is not None:
                add_clip(extra, g0, to_stereo_panned(roar_wav), 0.72)
            if stinger_wav is not None:
                add_clip(extra, g0, to_stereo_panned(stinger_wav), 0.55)
        mix = bed * duck_bed + extra * (1.0 - 0.30 * env)[:, None] + speech[:, None] * 0.90
        mode_note = "commentary + crowd fallback"

    # Soft-clip high peaks gently to preserve broadcast punch without harsh digital clipping
    peak = float(np.abs(mix).max())
    if peak > 0.92:
        mix = np.tanh(mix / max(peak, 0.92) * 1.15) / math.tanh(1.15) * 0.94
    wav = os.path.join(cap, "commentary_mix.wav")
    sf.write(wav, mix, SR)
    out = os.path.join(cap, "gameplay_audio.mp4")
    subprocess.run([ffmpeg, "-y", "-loglevel", "error", "-framerate", str(FPS),
                    "-i", os.path.join(cap, "frames", "frame_%05d.png"), "-i", wav,
                    "-c:v", "libx264", "-pix_fmt", "yuv420p", "-crf", "20", "-preset", "medium",
                    "-c:a", "aac", "-b:a", "160k", "-shortest", "-movflags", "+faststart", out], check=True)
    print("wrote %s (%s, %d frames, %d cues kept, %d routine lines dropped for pacing, %d goal calls)"
          % (out, mode_note, len(frames), len(rows), dropped, len(goals)))


if __name__ == "__main__":
    main(*sys.argv[1:3])
