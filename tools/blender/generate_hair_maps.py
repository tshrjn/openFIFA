#!/usr/bin/env python3
"""Generate ultra-feathered 1024x1024 multi-strip 3D hair card atlas for OpenFootball (Round 2).

Fixes Round 1 sawtooth rectangular bangs by strongly feathering individual strand lengths
over the outer 45% of every card, increasing per-fiber normal curvature for crisp
Kajiya-Kay / Marschner anisotropic specular bands, and adding tight curled micro-coil clusters.
"""
import argparse
import math
import os
import time
import numpy as np
from PIL import Image


def generate_hair_atlas(out_dir, size=1024):
    t0 = time.perf_counter()
    os.makedirs(out_dir, exist_ok=True)
    H = W = size
    strip_w = W // 4

    alpha_buf = np.zeros((H, W), dtype=np.float32)
    lum_buf = np.zeros((H, W), dtype=np.float32)
    id_buf = np.zeros((H, W), dtype=np.float32)
    depth_buf = np.zeros((H, W), dtype=np.float32)
    nx_buf = np.zeros((H, W), dtype=np.float32)
    ny_buf = np.zeros((H, W), dtype=np.float32)

    v_col = np.linspace(1.0, 0.0, H, dtype=np.float32)
    rng = np.random.default_rng(3026)

    # Every strip now has high strand count with wide length stagger so tips break into fine individual hairs!
    strip_configs = [
        # (name, count, base_width, sway, freq, curl_amp, min_len, max_len, margin)
        ("dense_base",   160, 0.017, 0.07, 1.5, 0.008, 0.58, 0.98, 0.04),
        ("medium_locks", 130, 0.013, 0.11, 2.4, 0.022, 0.42, 0.97, 0.06),
        ("wispy_fringe",  90, 0.009, 0.14, 3.0, 0.032, 0.28, 0.96, 0.10),
        ("curly_coils",  175, 0.014, 0.10, 8.5, 0.155, 0.35, 0.97, 0.05),
    ]

    u_local = np.linspace(0.0, 1.0, strip_w, dtype=np.float32)[None, :]

    for s_idx, (name, count, base_w, sway, freq, curl_amp, min_len, max_len, margin) in enumerate(strip_configs):
        x0 = s_idx * strip_w
        x1 = x0 + strip_w

        a_s = np.zeros((H, strip_w), dtype=np.float32)
        l_s = np.zeros((H, strip_w), dtype=np.float32)
        id_s = np.zeros((H, strip_w), dtype=np.float32)
        d_s = np.zeros((H, strip_w), dtype=np.float32)
        nx_s = np.zeros((H, strip_w), dtype=np.float32)
        ny_s = np.zeros((H, strip_w), dtype=np.float32)

        depths = np.linspace(0.20, 1.0, count, dtype=np.float32)
        for i in range(count):
            depth = float(depths[i])
            # Bias roots slightly toward card center so outer card borders feather cleanly to 0 alpha (zero rectangular seams!)
            u_root = 0.5 + (rng.uniform(-0.5, 0.5) * (1.0 - 2.0 * margin)) * (0.70 + 0.30 * rng.random())
            center_dist = abs(u_root - 0.5) * 2.0  # 0 center .. 1 edge
            # Center strands reach full length, outer strands taper shorter -> natural pointed tapered lock silhouette!
            max_l = max_len * (1.0 - 0.38 * (center_dist ** 1.6))
            min_l = min(min_len, max_l * 0.72)
            strand_len = rng.uniform(min_l, max_l)

            u_drift = rng.uniform(-sway, sway) - (u_root - 0.5) * 0.22
            phase = rng.uniform(0.0, 2.0 * math.pi)
            freq_i = freq * rng.uniform(0.75, 1.35)
            curl_i = curl_amp * rng.uniform(0.65, 1.40)
            strand_id = rng.uniform(0.05, 0.98)
            strand_lum = rng.uniform(0.55, 1.15) * (0.50 + 0.50 * depth)
            w_scale = base_w * rng.uniform(0.60, 1.30)

            t = np.clip(v_col / max(strand_len, 1e-4), 0.0, 1.0)
            active = (v_col <= strand_len).astype(np.float32)

            wave = (0.030 * math.sin(phase) + curl_i) * np.sin(t * freq_i * math.pi + phase) * (t ** 0.75)
            u_center = np.clip(u_root + u_drift * (t ** 1.25) + wave, 0.02, 0.98)

            # Smooth taper at both root (for wispy strips) and razor-fine tip!
            root_taper = np.clip(t / 0.10, 0.35, 1.0) if s_idx >= 1 else np.clip(t / 0.06, 0.65, 1.0)
            tip_taper = np.clip(1.0 - (t ** 1.65), 0.0, 1.0)
            half_w = w_scale * root_taper * tip_taper + 1e-5

            du_dv = np.gradient(u_center, -1.0 / H)
            t_norm = np.sqrt(du_dv * du_dv + 1.0)
            px = (1.0 / t_norm)[:, None]
            py = (-du_dv / t_norm)[:, None]

            dx = (u_local - u_center[:, None]) / half_w[:, None]
            dist = np.abs(dx)
            # Soft anti-aliased fiber coverage with crisp tip fade
            cov = (np.clip(1.0 - dist, 0.0, 1.0) ** 0.65) * np.clip((1.0 - t) * 4.0, 0.0, 1.0)[:, None]
            cov *= active[:, None]

            cyl_x = np.clip(dx, -0.96, 0.96)
            strand_nx = cyl_x * px * 1.15
            strand_ny = cyl_x * py * 1.15

            rt_shade = 0.52 + 0.48 * np.clip(t * 2.0, 0.0, 1.0)
            s_lum = strand_lum * rt_shade[:, None] * (0.76 + 0.24 * np.sqrt(np.clip(1.0 - cyl_x * cyl_x, 0.0, 1.0)))

            mask = cov > 0.06
            blend = np.where(mask, np.clip(cov * 1.20, 0.0, 1.0), 0.0)
            a_s = np.maximum(a_s, cov)
            l_s = l_s * (1.0 - blend) + s_lum * blend
            id_s = id_s * (1.0 - blend) + strand_id * blend
            d_s = np.maximum(d_s, depth * cov)
            nx_s = nx_s * (1.0 - blend) + strand_nx * blend
            ny_s = ny_s * (1.0 - blend) + strand_ny * blend

        alpha_buf[:, x0:x1] = a_s
        lum_buf[:, x0:x1] = np.clip(l_s, 0.0, 1.0)
        id_buf[:, x0:x1] = np.clip(id_s, 0.0, 1.0)
        depth_buf[:, x0:x1] = np.clip(d_s, 0.0, 1.0)
        nx_buf[:, x0:x1] = nx_s
        ny_buf[:, x0:x1] = ny_s

    valid = alpha_buf > 0.12
    mean_lum = float(np.mean(lum_buf[valid])) if np.any(valid) else 0.72
    lum_clean = np.where(valid, lum_buf, mean_lum)
    id_clean = np.where(valid, id_buf, 0.5)

    albedo_rgba = np.stack([lum_clean, lum_clean, lum_clean, np.clip(alpha_buf, 0.0, 1.0)], axis=-1)
    Image.fromarray((albedo_rgba * 255.0 + 0.5).astype(np.uint8), mode="RGBA").save(
        os.path.join(out_dir, "HairCard_AlbedoAlpha.png"), optimize=True
    )

    nx_c = np.clip(nx_buf, -0.95, 0.95)
    ny_c = np.clip(ny_buf, -0.95, 0.95)
    nz_buf = np.sqrt(np.clip(1.0 - nx_c * nx_c - ny_c * ny_c, 0.08, 1.0))
    n_rgb = np.stack([
        np.clip(nx_c * 0.5 + 0.5, 0.0, 1.0),
        np.clip(ny_c * 0.5 + 0.5, 0.0, 1.0),
        np.clip(nz_buf * 0.5 + 0.5, 0.0, 1.0),
    ], axis=-1)
    Image.fromarray((n_rgb * 255.0 + 0.5).astype(np.uint8), mode="RGB").save(
        os.path.join(out_dir, "HairCard_Normal.png"), optimize=True
    )

    v_grid = np.broadcast_to(v_col[:, None], (H, W))
    trans = np.clip((v_grid ** 1.15) * 0.85 + 0.15 * (1.0 - depth_buf), 0.0, 1.0)
    id_rgba = np.stack([id_clean, v_grid, np.clip(depth_buf, 0.18, 1.0), trans], axis=-1)
    Image.fromarray((id_rgba * 255.0 + 0.5).astype(np.uint8), mode="RGBA").save(
        os.path.join(out_dir, "HairCard_IDMask.png"), optimize=True
    )

    print(f"[hair_maps] Round 2 generated {size}x{size} ultra-feathered 4-strip hair card atlas in {time.perf_counter()-t0:.1f}s -> {out_dir}")


if __name__ == "__main__":
    p = argparse.ArgumentParser()
    p.add_argument("--out-dir", default="OpenFifa/Assets/Resources/Hair")
    p.add_argument("--size", type=int, default=1024)
    args = p.parse_args()
    generate_hair_atlas(args.out_dir, size=args.size)
