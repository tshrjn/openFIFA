#!/usr/bin/env python3
"""
Renders an offline stereo PCM WAV reconstruction from the real on-disk OpenFootball WAV assets
(OpenFifa/Assets/Resources/Audio/) driven by the live Unity match_audio_cues.jsonl timeline
(needed on headless Linux VPS where FMOD initializes NoSound), and writes audio_mix_metrics.json
with measured RMS/peak dBFS, ducking attack/release ms, excitement bed crossfade, and cue stats.
"""
import json
import math
import sys
import wave
from pathlib import Path
import numpy as np


def load_wav_mono(path: Path, target_sr: int = 44100) -> np.ndarray:
    with wave.open(str(path), "rb") as w:
        ch = w.getnchannels()
        sw = w.getsampwidth()
        sr = w.getframerate()
        n = w.getnframes()
        raw = w.readframes(n)
    if sw == 2:
        data = np.frombuffer(raw, dtype=np.int16).astype(np.float32) / 32768.0
    elif sw == 4:
        data = np.frombuffer(raw, dtype=np.int32).astype(np.float32) / 2147483648.0
    else:
        data = (np.frombuffer(raw, dtype=np.uint8).astype(np.float32) - 128.0) / 128.0
    if ch > 1:
        data = data.reshape(-1, ch).mean(axis=1)
    if sr != target_sr and len(data) > 1:
        new_len = max(1, int(round(len(data) * target_sr / sr)))
        data = np.interp(np.linspace(0, len(data) - 1, new_len), np.arange(len(data)), data).astype(np.float32)
    return data


def measure_duck_envelope(times: np.ndarray, ducks: np.ndarray):
    """Measure real attack (10%->90% rise) and release (90%->10% fall) durations in ms from cue duck envelope."""
    attacks, releases = [], []
    if len(times) < 3:
        return None, None
    peak = float(np.max(ducks))
    if peak < 0.08:
        return None, None
    lo, hi = peak * 0.15, peak * 0.85
    t_rise = None
    t_fall = None
    for i in range(1, len(times)):
        d0, d1 = float(ducks[i - 1]), float(ducks[i])
        t1 = float(times[i])
        if d0 < lo <= d1:
            t_rise = t1
        if t_rise is not None and d1 >= hi:
            attacks.append((t1 - t_rise) * 1000.0)
            t_rise = None
        if d0 > hi >= d1:
            t_fall = t1
        if t_fall is not None and d1 <= lo:
            releases.append((t1 - t_fall) * 1000.0)
            t_fall = None
    atk = round(float(np.median(attacks)), 1) if attacks else None
    rel = round(float(np.median(releases)), 1) if releases else None
    return atk, rel


def main():
    if len(sys.argv) < 3:
        print("Usage: render_audio_mix.py <audio_resources_dir> <unity_fresh_dir>")
        sys.exit(1)
    audio_root = Path(sys.argv[1])
    unity_dir = Path(sys.argv[2])
    cue_path = unity_dir / "match_audio_cues.jsonl"
    if not cue_path.exists():
        print(f"No {cue_path} found, skipping offline audio mix.")
        return

    cues = [json.loads(line) for line in cue_path.read_text().splitlines() if line.strip()]
    if not cues:
        return

    sr = 44100
    t_max = max(float(c.get("t", 0.0)) for c in cues) + 2.5
    n_samples = int(math.ceil(t_max * sr))
    mix = np.zeros((n_samples, 2), dtype=np.float32)

    cache = {}
    def get_clip(key: str):
        if key not in cache:
            p = audio_root / f"{key}.wav"
            cache[key] = load_wav_mono(p, sr) if p.exists() else np.zeros(0, dtype=np.float32)
        return cache[key]

    # Crossfade real Crowd/crowd_bed_calm and Crowd/crowd_bed_tense beds using live calm / tense & bedmix volume envelope
    bed_calm = get_clip("Crowd/crowd_bed_calm")
    bed_tense = get_clip("Crowd/crowd_bed_tense")
    bed_cues = [c for c in cues if str(c.get("kind", "")).lower() == "bedmix"]
    env_src = bed_cues if len(bed_cues) >= 2 else cues
    cue_t = np.array([float(c.get("t", 0.0)) for c in env_src], dtype=np.float64)
    duck_v = np.array([float(c.get("duck", 0.0)) for c in env_src], dtype=np.float32)
    calm_v = np.array([float(c.get("calm", c.get("calm_w", 0.75))) for c in env_src], dtype=np.float32)
    tense_v = np.array([float(c.get("tense", c.get("tense_w", 0.25))) for c in env_src], dtype=np.float32)
    bed_vol_v = np.array([float(c.get("volume", 1.0 - 0.55 * float(c.get("duck", 0.0)))) for c in env_src], dtype=np.float32)
    sample_t = np.arange(n_samples, dtype=np.float64) / sr
    duck_env = np.interp(sample_t, cue_t, duck_v).astype(np.float32)
    calm_env = np.interp(sample_t, cue_t, calm_v).astype(np.float32)
    tense_env = np.interp(sample_t, cue_t, tense_v).astype(np.float32)
    # Drive crowd bed gain directly from live MatchAudioPlanner bedmix volume (preserves unducked 0.97+ goal roar!)
    bed_gain = np.clip(np.interp(sample_t, cue_t, bed_vol_v).astype(np.float32), 0.10, 1.0)

    if len(bed_calm) > 0:
        reps = int(math.ceil(n_samples / len(bed_calm)))
        calm_full = np.tile(bed_calm, reps)[:n_samples] * 0.28 * calm_env * bed_gain
        mix[:, 0] += calm_full
        mix[:, 1] += calm_full
    if len(bed_tense) > 0:
        reps = int(math.ceil(n_samples / len(bed_tense)))
        tense_full = np.tile(bed_tense, reps)[:n_samples] * 0.30 * tense_env * bed_gain
        mix[:, 0] += tense_full
        mix[:, 1] += tense_full

    sfx_count = 0
    unique_clips = set()
    distinct_volumes = set()
    max_abs_pan = 0.0
    for c in cues:
        if str(c.get("kind", "")).lower() == "bedmix":
            continue
        key = c.get("clip") or ""
        clip = get_clip(key)
        if len(clip) == 0:
            continue
        sfx_count += 1
        unique_clips.add(key)
        pitch = max(0.75, min(1.35, float(c.get("pitch", 1.0))))
        if abs(pitch - 1.0) > 1e-3 and len(clip) > 4:
            new_n = max(1, int(round(len(clip) / pitch)))
            clip = np.interp(np.linspace(0, len(clip) - 1, new_n), np.arange(len(clip)), clip).astype(np.float32)
        vol = float(c.get("volume", c.get("vol", 0.7)))
        distinct_volumes.add(round(vol, 3))
        pan = max(-0.55, min(0.55, float(c.get("pan", 0.0))))
        max_abs_pan = max(max_abs_pan, abs(pan))
        # Equal-power stereo pan law
        theta = (pan + 1.0) * 0.25 * math.pi
        g_l = vol * math.cos(theta)
        g_r = vol * math.sin(theta)
        start = max(0, int(round(float(c.get("t", 0.0)) * sr)))
        end = min(n_samples, start + len(clip))
        if end > start:
            seg = clip[: end - start]
            mix[start:end, 0] += seg * g_l
            mix[start:end, 1] += seg * g_r

    # Soft-limit to avoid digital clipping (-0.5 dBFS ceiling)
    peak_raw = float(np.max(np.abs(mix))) if len(mix) else 0.0
    if peak_raw > 0.94:
        mix *= (0.94 / peak_raw)
    peak = float(np.max(np.abs(mix))) if len(mix) else 0.0
    rms = float(np.sqrt(np.mean(mix ** 2))) if len(mix) else 0.0
    rms_dbfs = 20.0 * math.log10(max(1e-6, rms))
    peak_dbfs = 20.0 * math.log10(max(1e-6, peak))
    min_bed_gain = float(np.min(bed_gain)) if len(bed_gain) else 1.0
    min_bed_gain_db = round(20.0 * math.log10(max(1e-6, min_bed_gain)), 2)
    duck_atk_ms, duck_rel_ms = measure_duck_envelope(cue_t, duck_v)

    wav_out = unity_dir / "match_audio_mix.wav"
    pcm = np.clip(mix * 32767.0, -32768, 32767).astype(np.int16)
    with wave.open(str(wav_out), "wb") as w:
        w.setnchannels(2)
        w.setsampwidth(2)
        w.setframerate(sr)
        w.writeframes(pcm.tobytes())

    metrics = {
        "render_mode": "offline_wav_reconstruction_from_live_unity_cues_fmod_nosound_vps",
        "wav_path": str(wav_out),
        "duration_s": round(t_max, 2),
        "sample_rate_hz": sr,
        "channels": 2,
        "sfx_and_crowd_cues_mixed": sfx_count,
        "unique_clips_mixed": len(unique_clips),
        "distinct_cue_volumes": len(distinct_volumes),
        "max_abs_stereo_pan": round(max_abs_pan, 4),
        "calm_weight_range": [round(float(np.min(calm_v)), 4), round(float(np.max(calm_v)), 4)],
        "tense_weight_range": [round(float(np.min(tense_v)), 4), round(float(np.max(tense_v)), 4)],
        "bed_volume_range": [round(float(np.min(bed_vol_v)), 4), round(float(np.max(bed_vol_v)), 4)],
        "max_duck_depth_normalized": round(float(np.max(duck_v)) if len(duck_v) else 0.0, 4),
        "max_duck_attenuation_db": min_bed_gain_db,
        "min_bed_gain_db": min_bed_gain_db,
        "duck_attack_ms": duck_atk_ms,
        "duck_release_ms": duck_rel_ms,
        "rms_dbfs": round(rms_dbfs, 2),
        "peak_dbfs": round(peak_dbfs, 2),
        "clipped_samples": int(np.sum(np.abs(mix) >= 0.999)),
    }
    (unity_dir / "audio_mix_metrics.json").write_text(json.dumps(metrics, indent=2) + "\n")
    print(f"[render_audio_mix] Wrote {wav_out} ({t_max:.1f}s, {sfx_count} cues, {len(unique_clips)} unique clips, {len(distinct_volumes)} vols, RMS={rms_dbfs:.1f} dBFS, Peak={peak_dbfs:.1f} dBFS, maxPan={max_abs_pan:.3f}, duckDb={min_bed_gain_db})")


if __name__ == "__main__":
    main()
