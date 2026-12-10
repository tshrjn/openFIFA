#!/usr/bin/env python3
"""Generate refined 2K/4K anatomical facial micro-detail maps for OpenFootball (Round 2 AAA calibration).

Aligned to measured MPFB2 Athlete_LOD0 landmarks (neck_01 = (0, -0.0119, 1.4906)):
  - Chin:         ky = 0.120..0.145
  - Lower lip:    ky = 0.153..0.159
  - Mouth seam:   ky = 0.1605 (real 3D MPFB2 geometry — NO fake horizontal normal scar!)
  - Upper lip:    ky = 0.1615..0.166
  - Nose tip:     ky = 0.182..0.198
  - Eye opening:  ky = 0.220..0.228, kx = +-0.031
  - Brow ridge:   ky = 0.238..0.248
  - Forehead:     ky = 0.250..0.288

Outputs:
  - OpenFifa/Assets/Resources/Face/AthleteFace_DetailNormal.png  (2048x2048 fine 0.35mm dermal pores + subtle creases + vertical lip lines)
  - OpenFifa/Assets/Resources/Face/AthleteFace_DetailMask.png    (2048x2048 Linear RGBA: R=micro-AO, G=calibrated dermal smoothness, B=SSS thickness, A=melanin/hemoglobin var)
  - OpenFifa/Assets/Resources/Face/AthleteFace_IrisAndBrow.png   (1024x1024 RGBA: left=high-contrast radial iris stroma + limbal ring, right=1450-hair bold directional eyebrow)
"""
import argparse
import math
import os
import time
import numpy as np
from PIL import Image


def smoothstep(edge0, edge1, x):
    d = edge1 - edge0
    t = np.clip((x - edge0) / (d if abs(d) > 1e-8 else 1e-8), 0.0, 1.0)
    return t * t * (3.0 - 2.0 * t)


def gauss2d(dx, dy, sx, sy):
    return np.exp(-0.5 * ((dx / sx) ** 2 + (dy / sy) ** 2))


def tileable_value_noise(h, w, freq_y, freq_x, seed):
    rng = np.random.default_rng(seed)
    grid = rng.random((freq_y, freq_x), dtype=np.float32)
    y = np.linspace(0.0, freq_y, h, endpoint=False, dtype=np.float32)
    x = np.linspace(0.0, freq_x, w, endpoint=False, dtype=np.float32)
    yi = np.floor(y).astype(np.int32)
    xi = np.floor(x).astype(np.int32)
    yf = y - yi
    xf = x - xi
    yf = yf * yf * (3.0 - 2.0 * yf)
    xf = xf * xf * (3.0 - 2.0 * xf)
    y0 = yi % freq_y
    y1 = (yi + 1) % freq_y
    x0 = xi % freq_x
    x1 = (xi + 1) % freq_x
    c00 = grid[np.ix_(y0, x0)]
    c10 = grid[np.ix_(y0, x1)]
    c01 = grid[np.ix_(y1, x0)]
    c11 = grid[np.ix_(y1, x1)]
    top = c00 * (1.0 - xf[None, :]) + c10 * xf[None, :]
    bot = c01 * (1.0 - xf[None, :]) + c11 * xf[None, :]
    return top * (1.0 - yf[:, None]) + bot * yf[:, None]


def fine_pore_field(h, w, seed):
    """Fast multi-octave fine dermal micro-pore heightfield (~0.35 mm pores, zero orange-peel lumps!)."""
    # Combine high-frequency tiled noise octaves shaped into crisp tiny dermal pore dimples
    n1 = tileable_value_noise(h, w, 512, 512, seed)
    n2 = tileable_value_noise(h, w, 768, 768, seed + 17)
    n3 = tileable_value_noise(h, w, 256, 256, seed + 33)
    # Sharp tiny dimples where both high-frequency octaves dip together (realistic skin pores!)
    raw = n1 * 0.55 + n2 * 0.30 + n3 * 0.15
    pores = 1.0 - np.clip((0.36 - raw) / 0.36, 0.0, 1.0) ** 1.8
    # Fine crisscross dermal micro-grain
    micro_grain = (n2 - 0.5) * 0.25 + (n1 - 0.5) * 0.18
    return pores, micro_grain


def height_to_normal(height, strength=1.5):
    """Convert scalar heightfield (H, W) into Unity tangent-space normal RGB uint8."""
    gx = np.roll(height, -1, axis=1) - np.roll(height, 1, axis=1)
    gy = np.roll(height, 1, axis=0) - np.roll(height, -1, axis=0)  # +Y = up (+v)
    nx = -gx * strength
    ny = -gy * strength
    nz = np.ones_like(height, dtype=np.float32)
    inv_len = 1.0 / np.sqrt(nx * nx + ny * ny + nz * nz + 1e-8)
    rgb = np.stack([
        np.clip((nx * inv_len) * 0.5 + 0.5, 0.0, 1.0),
        np.clip((ny * inv_len) * 0.5 + 0.5, 0.0, 1.0),
        np.clip((nz * inv_len) * 0.5 + 0.5, 0.0, 1.0),
    ], axis=-1)
    return (rgb * 255.0 + 0.5).astype(np.uint8)


def generate_face_maps(out_dir, size=2048):
    t0 = time.perf_counter()
    os.makedirs(out_dir, exist_ok=True)
    H = W = size

    u = np.linspace(0.0, 1.0, W, endpoint=False, dtype=np.float32)[None, :]
    v = np.linspace(1.0, 0.0, H, endpoint=False, dtype=np.float32)[:, None]

    phi = (u - 0.5) * (2.0 * math.pi)
    ky = 0.04 + 0.31 * v
    kx = np.sin(phi) * 0.090
    ax = np.abs(kx)
    front_cos = np.cos(phi)
    front = smoothstep(0.10, 0.55, front_cos)

    # 1. Fine realistic 0.35mm dermal pores + subtle organic tonal mottle (ZERO orange-peel!)
    pores, micro_grain = fine_pore_field(H, W, seed=101)
    grain_mid = tileable_value_noise(H, W, 96, 96, seed=404)
    skin_mottle = (
        tileable_value_noise(H, W, 40, 40, seed=505) * 0.55
        + tileable_value_noise(H, W, 14, 14, seed=606) * 0.30
        + tileable_value_noise(H, W, 140, 140, seed=707) * 0.15
    )

    # Regional anatomical pore intensity (strongest on nose/inner cheeks, soft on forehead, minimal on scalp/eyelids!)
    nose_zone = front * gauss2d(kx, ky - 0.194, 0.017, 0.022)
    forehead_zone = front * gauss2d(kx, ky - 0.264, 0.046, 0.020)
    cheek_zone = front * gauss2d(ax - 0.034, ky - 0.196, 0.024, 0.022)
    chin_zone = front * gauss2d(kx, ky - 0.134, 0.024, 0.016)
    scalp_fade = smoothstep(0.315, 0.275, ky)  # keep bald scalp smooth & natural, NOT orange-peel!
    eye_clear = front * gauss2d(ax - 0.031, ky - 0.224, 0.016, 0.011)
    lip_zone = front * gauss2d(kx, ky - 0.1605, 0.021, 0.0080)

    pore_weight = np.clip(
        (0.14 + 0.72 * nose_zone + 0.55 * cheek_zone + 0.38 * forehead_zone + 0.32 * chin_zone) * scalp_fade,
        0.0, 1.0,
    )
    pore_weight *= (1.0 - 0.94 * eye_clear) * (1.0 - 0.96 * lip_zone)

    height = 0.42 * pores * pore_weight + 0.22 * micro_grain * (0.25 + 0.75 * pore_weight)

    # 2. Delicate anatomical micro-folds (NO fake horizontal lip bar — real 3D MPFB2 lips already sculpt the mouth!)
    # Subtle horizontal forehead expression lines
    fh_wave = np.sin((ky - 0.258) * 380.0 + (grain_mid - 0.5) * 1.8)
    fh_crease = forehead_zone * smoothstep(0.250, 0.260, ky) * smoothstep(0.284, 0.272, ky)
    height -= 0.06 * fh_crease * (np.clip(fh_wave, 0.0, 1.0) ** 2)

    # Crisp supratarsal upper eyelid crease (aligned to measured ky = 0.2315)
    lid_arc = 0.2315 - 0.0028 * ((ax - 0.031) / 0.015) ** 2
    upper_lid_fold = front * gauss2d(ax - 0.031, ky - lid_arc, 0.014, 0.0014)
    lower_lid_fold = front * gauss2d(ax - 0.031, ky - 0.2175, 0.013, 0.0018)
    height -= 0.26 * upper_lid_fold + 0.10 * lower_lid_fold

    # Subtle crow's feet + nasolabial fold + alar nose crease
    cf_zone = front * gauss2d(ax - 0.048, ky - 0.224, 0.009, 0.008)
    cf_ang = np.arctan2(ky - 0.224, ax - 0.042)
    height -= 0.05 * cf_zone * (np.sin(cf_ang * 14.0) ** 2)

    nl_y = 0.188 - 0.90 * np.clip(ax - 0.014, 0.0, 0.032)
    nl_fold = front * smoothstep(0.014, 0.021, ax) * smoothstep(0.040, 0.029, ax) * gauss2d(0.0, ky - nl_y, 1.0, 0.0036)
    alar_crease = front * gauss2d(ax - 0.0135, ky - 0.189, 0.0022, 0.0052)
    height -= 0.14 * nl_fold + 0.24 * alar_crease

    # Delicate VERTICAL lip vermilion creases ONLY (aligned to measured ky=0.153..0.166, ZERO horizontal scar!)
    lip_vert_lines = np.sin((kx / 0.020) * 52.0 + (grain_mid - 0.5) * 3.5)
    lip_env = front * gauss2d(kx, ky - 0.1600, 0.019, 0.0058)
    height -= 0.11 * lip_env * (lip_vert_lines ** 2)

    normal_rgb = height_to_normal(height, strength=1.55)
    Image.fromarray(normal_rgb, mode="RGB").save(os.path.join(out_dir, "AthleteFace_DetailNormal.png"), optimize=True)

    # 3. 2048x2048 Linear RGBA Detail Mask (calibrated non-plastic dermal roughness + warm SSS!)
    ao = np.ones((H, W), dtype=np.float32)
    ao -= 0.06 * (1.0 - pores) * pore_weight
    ao -= 0.22 * upper_lid_fold
    ao -= 0.09 * lower_lid_fold
    ao -= 0.20 * alar_crease
    ao -= 0.08 * nl_fold
    ao -= 0.12 * front * gauss2d(kx, ky - 0.148, 0.017, 0.0042)
    ao -= 0.20 * front * gauss2d(ax - 0.0082, ky - 0.1865, 0.0044, 0.0024)
    ao = np.clip(ao, 0.42, 1.0)

    # G = calibrated realistic dermal smoothness (0.24 matte jaw/scalp .. 0.37 subtle T-zone .. 0.48 moist lower lip!)
    smoothness = np.full((H, W), 0.26, dtype=np.float32)
    smoothness += 0.09 * forehead_zone + 0.11 * nose_zone + 0.06 * cheek_zone + 0.04 * chin_zone
    smoothness += 0.18 * lip_env * smoothstep(0.161, 0.155, ky)
    smoothness = np.clip(smoothness - 0.04 * (1.0 - pores) * pore_weight, 0.20, 0.52)

    # B = subsurface scattering thickness / hemoglobin warmth (high in ears, nose tip, cheeks, lips)
    ear_zone = smoothstep(0.45, 0.15, np.abs(front_cos)) * gauss2d(0.0, ky - 0.212, 1.0, 0.032)
    sss = np.full((H, W), 0.45, dtype=np.float32)
    sss += 0.42 * ear_zone + 0.34 * nose_zone + 0.28 * cheek_zone + 0.32 * lip_env
    sss -= 0.12 * forehead_zone
    sss = np.clip(sss, 0.22, 1.0)

    # A = subtle organic melanin/freckle micro-variation (breaks uniform CG skin smoothly)
    skin_var = np.clip(0.5 + (skin_mottle - 0.5) * 0.42 + (grain_mid - 0.5) * 0.14, 0.0, 1.0)

    mask_rgba = np.stack([ao, smoothness, sss, skin_var], axis=-1)
    Image.fromarray((np.clip(mask_rgba, 0.0, 1.0) * 255.0 + 0.5).astype(np.uint8), mode="RGBA").save(
        os.path.join(out_dir, "AthleteFace_DetailMask.png"), optimize=True
    )

    # 4. 1024x1024 High-Contrast Iris Stroma + Bold 1,450-Hair Directional Eyebrow Atlas
    S = 1024
    feat = np.zeros((S, S, 4), dtype=np.float32)

    # --- Left half: High-Contrast Radial Iris Stroma + Collarette + Deep Dark Limbal Ring ---
    yy, xx = np.mgrid[0:S, 0:S // 2].astype(np.float32)
    ix = (xx - (S * 0.25)) / (S * 0.23)
    iy = (yy - (S * 0.50)) / (S * 0.46)
    r = np.sqrt(ix * ix + iy * iy)
    ang = np.arctan2(iy, ix)

    rng = np.random.default_rng(909)
    fibers = np.zeros_like(r)
    for k in range(1, 36):
        amp = (1.0 / (k ** 0.50)) * rng.uniform(0.65, 1.3)
        ph = rng.uniform(0.0, 2.0 * math.pi)
        wobble = 0.09 * np.sin(r * (9.0 + k * 0.55) + ph)
        fibers += amp * np.cos(k * (ang + wobble) + ph)
    fibers = (fibers - fibers.min()) / max(fibers.max() - fibers.min(), 1e-6)
    fibers = np.clip((fibers - 0.15) * 1.35, 0.0, 1.0)

    collarette = np.exp(-0.5 * ((r - 0.45) / 0.085) ** 2) * (0.45 + 0.55 * fibers)
    limbal = smoothstep(0.74, 0.95, r)
    pupil_edge = smoothstep(0.26, 0.34, r)
    iris_lum = np.clip((0.35 + 0.65 * fibers) * (0.72 + 0.52 * collarette) * (1.0 - 0.80 * limbal), 0.04, 1.0)
    iris_mask = 1.0 - smoothstep(0.92, 1.00, r)

    feat[:, :S // 2, 0] = iris_lum
    feat[:, :S // 2, 1] = np.clip(collarette, 0.0, 1.0)
    feat[:, :S // 2, 2] = np.clip(1.0 - limbal * 0.90, 0.0, 1.0)
    feat[:, :S // 2, 3] = np.clip(iris_mask * pupil_edge, 0.0, 1.0)

    # --- Right half: Bold, Dense, Natural Athletic Eyebrows (1,450 individual hairs + soft root bed!) ---
    bw = S // 2
    by_grid, bx_grid = np.mgrid[0:S, 0:bw].astype(np.float32)
    bx_n = bx_grid / bw        # 0 = inner nose bridge, 1 = outer temple tail
    by_n = 1.0 - by_grid / S   # 0 = bottom, 1 = top

    # Soft realistic skin-under-brow root bed so brow reads with Bellingham-level fullness (never faint/bald!)
    env_half_map = 0.38 * (1.0 - 0.58 * (bx_n ** 1.45)) * smoothstep(0.0, 0.11, bx_n) * smoothstep(1.0, 0.84, bx_n)
    root_bed = np.clip(1.0 - np.abs(by_n - 0.50) / np.maximum(env_half_map * 0.78, 1e-4), 0.0, 1.0) ** 1.6
    brow_dens = root_bed * 0.42
    brow_var = root_bed * 0.35

    rng_b = np.random.default_rng(2027)
    for _ in range(1450):
        u0 = rng_b.uniform(0.02, 0.95)
        env_half = 0.40 * (1.0 - 0.58 * (u0 ** 1.45)) * smoothstep(0.0, 0.11, u0) * smoothstep(1.0, 0.84, u0)
        if env_half < 0.03:
            continue
        v0 = rng_b.uniform(0.50 - env_half * 0.92, 0.50 + env_half * 0.58)
        # Inner hairs angle upward (~64 deg), mid-brow sweeps diagonally (~22 deg), tail sweeps slightly downward (-6 deg)
        angle_deg = 62.0 * (1.0 - smoothstep(0.0, 0.34, u0)) + 20.0 * (1.0 - smoothstep(0.55, 0.95, u0)) - 6.0 * smoothstep(0.60, 0.95, u0)
        angle = math.radians(angle_deg + rng_b.uniform(-9.0, 9.0))
        length = rng_b.uniform(0.065, 0.135) * (1.0 - 0.28 * u0)
        du = math.cos(angle) * length
        dv = math.sin(angle) * length * 1.85
        c0 = max(0, int((min(u0, u0 + du) - 0.018) * bw))
        c1 = min(bw, int((max(u0, u0 + du) + 0.018) * bw) + 1)
        r0 = max(0, int((1.0 - (max(v0, v0 + dv) + 0.035)) * S))
        r1 = min(S, int((1.0 - (min(v0, v0 + dv) - 0.035)) * S) + 1)
        if c1 <= c0 or r1 <= r0:
            continue
        pu = bx_n[r0:r1, c0:c1] - u0
        pv = by_n[r0:r1, c0:c1] - v0
        len2 = du * du + dv * dv + 1e-8
        t = np.clip((pu * du + pv * dv) / len2, 0.0, 1.0)
        dist = np.hypot(pu - t * du, (pv - t * dv) * 0.52)
        rad = rng_b.uniform(0.0042, 0.0072) * (1.0 - 0.68 * t)
        alpha = np.clip(1.0 - dist / np.maximum(rad, 1e-5), 0.0, 1.0) ** 1.25
        shade = rng_b.uniform(0.58, 1.0)
        brow_dens[r0:r1, c0:c1] = np.maximum(brow_dens[r0:r1, c0:c1], alpha)
        brow_var[r0:r1, c0:c1] = np.maximum(brow_var[r0:r1, c0:c1], alpha * shade)

    feat[:, S // 2:, 0] = np.clip(brow_dens, 0.0, 1.0)
    feat[:, S // 2:, 1] = np.clip(brow_var, 0.0, 1.0)
    feat[:, S // 2:, 2] = 1.0
    feat[:, S // 2:, 3] = np.clip(brow_dens, 0.0, 1.0)

    Image.fromarray((np.clip(feat, 0.0, 1.0) * 255.0 + 0.5).astype(np.uint8), mode="RGBA").save(
        os.path.join(out_dir, "AthleteFace_IrisAndBrow.png"), optimize=True
    )

    print(f"[face_maps] Round 2 generated {size}x{size} fine-pore face maps + 1450-hair brow/iris atlas in {time.perf_counter()-t0:.1f}s -> {out_dir}")


if __name__ == "__main__":
    p = argparse.ArgumentParser()
    p.add_argument("--out-dir", default="OpenFifa/Assets/Resources/Face")
    p.add_argument("--size", type=int, default=2048)
    args = p.parse_args()
    generate_face_maps(args.out_dir, size=args.size)
