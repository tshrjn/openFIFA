#!/usr/bin/env python3
"""Generate Round 4 AAA 2K facial maps + seamless 512px micro-pore/stubble tile + athletic jacquard knit tile.

Aligned to measured MPFB2 Athlete_LOD0 landmarks (neck_01 = (0, -0.0119, 1.4906)):
  - Chin:         ky = 0.120..0.145
  - Lower lip:    ky = 0.153..0.159
  - Mouth seam:   ky = 0.1605
  - Upper lip:    ky = 0.1615..0.166
  - Nose tip:     ky = 0.182..0.198
  - Eye opening:  ky = 0.220..0.228, kx = +-0.031
  - Brow ridge:   ky = 0.238..0.248
  - Forehead:     ky = 0.250..0.288

Outputs:
  - OpenFifa/Assets/Resources/Face/AthleteFace_DetailNormal.png  (2048x2048 anatomical creases + vertical lip lines + regional pores)
  - OpenFifa/Assets/Resources/Face/AthleteFace_DetailMask.png    (2048x2048 Linear RGBA: R=AO, G=smoothness, B=SSS, A=clean micro-var)
  - OpenFifa/Assets/Resources/Face/AthleteFace_IrisAndBrow.png   (1024x1024 RGBA: left=high-contrast radial iris, right=feathered brow hairs)
  - OpenFifa/Assets/Resources/Face/AthleteFace_MicroTile.png     (512x512 Linear RGBA seamless tile: RG=0.3mm pore normal XY, B=directional stubble follicles, A=pore cavity)
  - OpenFifa/Assets/Resources/Cloth/AthleteCloth_KnitTile.png    (512x512 Linear RGBA seamless tile: RG=jacquard/pinhole knit normal XY, B=weave cavity AO, A=weave smoothness)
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
    """Multi-octave fine dermal micro-pore heightfield (~0.32 mm pores, zero orange-peel lumps)."""
    n1 = tileable_value_noise(h, w, 512, 512, seed)
    n2 = tileable_value_noise(h, w, 768, 768, seed + 17)
    n3 = tileable_value_noise(h, w, 256, 256, seed + 33)
    raw = n1 * 0.55 + n2 * 0.30 + n3 * 0.15
    pores = 1.0 - np.clip((0.36 - raw) / 0.36, 0.0, 1.0) ** 1.8
    micro_grain = (n2 - 0.5) * 0.25 + (n1 - 0.5) * 0.18
    return pores, micro_grain


def height_to_normal_xy(height, strength=1.5):
    gx = np.roll(height, -1, axis=1) - np.roll(height, 1, axis=1)
    gy = np.roll(height, 1, axis=0) - np.roll(height, -1, axis=0)
    nx = -gx * strength
    ny = -gy * strength
    nz = np.ones_like(height, dtype=np.float32)
    inv_len = 1.0 / np.sqrt(nx * nx + ny * ny + nz * nz + 1e-8)
    return nx * inv_len, ny * inv_len, nz * inv_len


def height_to_normal(height, strength=1.5):
    nx, ny, nz = height_to_normal_xy(height, strength)
    rgb = np.stack([
        np.clip(nx * 0.5 + 0.5, 0.0, 1.0),
        np.clip(ny * 0.5 + 0.5, 0.0, 1.0),
        np.clip(nz * 0.5 + 0.5, 0.0, 1.0),
    ], axis=-1)
    return (rgb * 255.0 + 0.5).astype(np.uint8)


def generate_micro_tile(out_path, size=512):
    """Seamless 512x512 linear tile: RG=sub-mm dermal micro-pore normal XY, B=directional stubble follicles, A=pore cavity."""
    H = W = size
    # 1. Crisp seamless dermal micro-pores (multi-scale Voronoi-like dimples + crisscross micro-lines)
    n_lo = tileable_value_noise(H, W, 32, 32, 811)
    n_md = tileable_value_noise(H, W, 64, 64, 823)
    n_hi = tileable_value_noise(H, W, 128, 128, 839)
    n_xf = tileable_value_noise(H, W, 256, 256, 853)

    # Fine diagonal crisscross skin micro-tension lines (realistic skin microstructure under macro lenses!)
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)
    u = xx / W
    v = yy / H
    lines1 = np.abs(np.sin((u * 26.0 + v * 19.0 + (n_lo - 0.5) * 1.4) * math.pi)) ** 0.6
    lines2 = np.abs(np.sin((u * 22.0 - v * 25.0 + (n_md - 0.5) * 1.2) * math.pi)) ** 0.6
    cross_grain = 0.5 * (lines1 + lines2)

    # Sharp discrete circular pore pits scattered seamlessly across tile
    pore_h = np.ones((H, W), dtype=np.float32)
    rng = np.random.default_rng(1337)
    for _ in range(1100):
        cx = rng.uniform(0.0, W)
        cy = rng.uniform(0.0, H)
        rad = rng.uniform(1.5, 3.2)
        depth = rng.uniform(0.32, 0.78)
        r_int = int(math.ceil(rad * 2.2))
        xs = (np.arange(int(cx) - r_int, int(cx) + r_int + 1) % W)
        ys = (np.arange(int(cy) - r_int, int(cy) + r_int + 1) % H)
        dx = np.minimum(np.abs(xs - cx), W - np.abs(xs - cx))[None, :]
        dy = np.minimum(np.abs(ys - cy), H - np.abs(ys - cy))[:, None]
        d2 = (dx * dx + dy * dy) / (rad * rad)
        pit = depth * np.exp(-1.8 * d2)
        pore_h[np.ix_(ys, xs)] -= pit

    height = np.clip(pore_h, 0.0, 1.0) * 0.65 + cross_grain * 0.22 + (n_hi - 0.5) * 0.14 + (n_xf - 0.5) * 0.08
    nx, ny, _ = height_to_normal_xy(height, strength=2.6)
    pore_cavity = np.clip(pore_h, 0.25, 1.0)

    # 2. Fine, dense directional downward-angled stubble / beard follicles (zero sparse black-pepper dots!)
    stubble = np.zeros((H, W), dtype=np.float32)
    rng_s = np.random.default_rng(4242)
    for _ in range(5200):
        cx = rng_s.uniform(0.0, W)
        cy = rng_s.uniform(0.0, H)
        ang = math.radians(rng_s.uniform(78.0, 102.0))  # downward hair growth direction (+Y in image coords = down)
        length = rng_s.uniform(4.2, 8.8)
        rad = rng_s.uniform(0.50, 0.90)
        shade = rng_s.uniform(0.36, 0.72)
        dx_h = math.cos(ang) * length
        dy_h = math.sin(ang) * length
        pad = int(math.ceil(length + rad + 2))
        xs = np.arange(int(cx) - pad, int(cx) + pad + 1)
        ys = np.arange(int(cy) - pad, int(cy) + pad + 1)
        px = (xs - cx)[None, :]
        py = (ys - cy)[:, None]
        len2 = dx_h * dx_h + dy_h * dy_h + 1e-6
        t = np.clip((px * dx_h + py * dy_h) / len2, 0.0, 1.0)
        dist = np.hypot(px - t * dx_h, py - t * dy_h)
        w_t = rad * (1.0 - 0.55 * t)
        a = np.clip(1.0 - dist / np.maximum(w_t, 0.25), 0.0, 1.0) ** 1.15
        stubble[np.ix_(ys % H, xs % W)] = np.maximum(stubble[np.ix_(ys % H, xs % W)], a * shade)

    rgba = np.stack([
        np.clip(nx * 0.5 + 0.5, 0.0, 1.0),
        np.clip(ny * 0.5 + 0.5, 0.0, 1.0),
        np.clip(stubble, 0.0, 1.0),
        np.clip(pore_cavity, 0.0, 1.0),
    ], axis=-1)
    Image.fromarray((rgba * 255.0 + 0.5).astype(np.uint8), mode="RGBA").save(out_path, optimize=True)


def generate_cloth_knit_tile(out_path, size=512):
    """Seamless 512x512 linear tile: engineered athletic vertical jacquard knit + breathable pinhole mesh (EA FC 26)."""
    os.makedirs(os.path.dirname(os.path.abspath(out_path)), exist_ok=True)
    H = W = size
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)
    u = xx / W
    v = yy / H

    # Fine athletic interlocking polyester knit loops (64 cols x 96 rows per tile)
    ku = u * 64.0 * 2.0 * math.pi
    kv = v * 96.0 * 2.0 * math.pi
    knit_v = np.cos(ku) * 0.5 + 0.5
    knit_h = np.cos(kv + 0.6 * np.sin(ku)) * 0.5 + 0.5
    weave = 0.55 * knit_v + 0.45 * knit_h

    # Subtle engineered vertical jacquard sports mesh channels (16 vertical bands, like Nike/Adidas match kits in eafc_02.jpg!)
    band = 0.5 + 0.5 * np.cos(u * 16.0 * 2.0 * math.pi)
    # Breathable staggered micro-pinholes inside mesh channels
    pu = (u * 32.0) % 1.0 - 0.5
    pv = ((v * 48.0) + 0.5 * (np.floor(u * 32.0) % 2.0)) % 1.0 - 0.5
    pinhole = np.exp(-((pu * pu) / 0.045 + (pv * pv) / 0.065)) * (0.35 + 0.65 * band)

    # Subtle yarn micro-variation so fabric catches stadium floodlights organically
    yarn_var = tileable_value_noise(H, W, 64, 64, 9091) * 0.14
    height = 0.52 * weave + 0.24 * band - 0.42 * pinhole + yarn_var
    nx, ny, _ = height_to_normal_xy(height, strength=2.4)

    cavity_ao = np.clip(1.0 - 0.28 * pinhole - 0.10 * (1.0 - weave), 0.55, 1.0)
    smooth_var = np.clip(0.24 + 0.14 * weave + 0.08 * band - 0.12 * pinhole, 0.12, 0.46)

    rgba = np.stack([
        np.clip(nx * 0.5 + 0.5, 0.0, 1.0),
        np.clip(ny * 0.5 + 0.5, 0.0, 1.0),
        cavity_ao,
        smooth_var,
    ], axis=-1)
    Image.fromarray((rgba * 255.0 + 0.5).astype(np.uint8), mode="RGBA").save(out_path, optimize=True)


def generate_face_maps(out_dir, cloth_dir, size=2048):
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

    # 1. Clean dermal micro-pores + ultra-subtle high-frequency tonal grain (ZERO muddy low-freq brown bruises!)
    pores, micro_grain = fine_pore_field(H, W, seed=101)
    grain_hi = tileable_value_noise(H, W, 192, 192, seed=404)

    nose_zone = front * gauss2d(kx, ky - 0.194, 0.017, 0.022)
    forehead_zone = front * gauss2d(kx, ky - 0.264, 0.046, 0.020)
    cheek_zone = front * gauss2d(ax - 0.034, ky - 0.196, 0.024, 0.022)
    chin_zone = front * gauss2d(kx, ky - 0.134, 0.024, 0.016)
    scalp_fade = smoothstep(0.315, 0.275, ky)
    eye_clear = front * gauss2d(ax - 0.031, ky - 0.224, 0.016, 0.011)
    lip_zone = front * gauss2d(kx, ky - 0.1605, 0.021, 0.0080)

    pore_weight = np.clip(
        (0.14 + 0.72 * nose_zone + 0.55 * cheek_zone + 0.38 * forehead_zone + 0.32 * chin_zone) * scalp_fade,
        0.0, 1.0,
    )
    pore_weight *= (1.0 - 0.94 * eye_clear) * (1.0 - 0.96 * lip_zone)

    height = 0.42 * pores * pore_weight + 0.20 * micro_grain * (0.25 + 0.75 * pore_weight)

    # 2. Delicate anatomical micro-folds + crisp vertical lip vermilion lines
    fh_wave = np.sin((ky - 0.258) * 380.0 + (grain_hi - 0.5) * 1.4)
    fh_crease = forehead_zone * smoothstep(0.250, 0.260, ky) * smoothstep(0.284, 0.272, ky)
    height -= 0.05 * fh_crease * (np.clip(fh_wave, 0.0, 1.0) ** 2)

    lid_arc = 0.2315 - 0.0028 * ((ax - 0.031) / 0.015) ** 2
    upper_lid_fold = front * gauss2d(ax - 0.031, ky - lid_arc, 0.014, 0.0014)
    lower_lid_fold = front * gauss2d(ax - 0.031, ky - 0.2175, 0.013, 0.0018)
    height -= 0.28 * upper_lid_fold + 0.11 * lower_lid_fold

    cf_zone = front * gauss2d(ax - 0.048, ky - 0.224, 0.009, 0.008)
    cf_ang = np.arctan2(ky - 0.224, ax - 0.042)
    height -= 0.05 * cf_zone * (np.sin(cf_ang * 14.0) ** 2)

    nl_y = 0.188 - 0.90 * np.clip(ax - 0.014, 0.0, 0.032)
    nl_fold = front * smoothstep(0.014, 0.021, ax) * smoothstep(0.040, 0.029, ax) * gauss2d(0.0, ky - nl_y, 1.0, 0.0036)
    alar_crease = front * gauss2d(ax - 0.0135, ky - 0.189, 0.0022, 0.0052)
    height -= 0.14 * nl_fold + 0.24 * alar_crease

    lip_vert_lines = np.sin((kx / 0.020) * 58.0 + (grain_hi - 0.5) * 3.0)
    lip_env = front * gauss2d(kx, ky - 0.1600, 0.019, 0.0062)
    height -= 0.16 * lip_env * (lip_vert_lines ** 2)

    normal_rgb = height_to_normal(height, strength=1.65)
    Image.fromarray(normal_rgb, mode="RGB").save(os.path.join(out_dir, "AthleteFace_DetailNormal.png"), optimize=True)

    # 3. 2048x2048 Linear RGBA Detail Mask (clean calibrated dermal smoothness + subtle AO + SSS)
    ao = np.ones((H, W), dtype=np.float32)
    ao -= 0.04 * (1.0 - pores) * pore_weight
    ao -= 0.20 * upper_lid_fold
    ao -= 0.08 * lower_lid_fold
    ao -= 0.18 * alar_crease
    ao -= 0.07 * nl_fold
    ao -= 0.10 * front * gauss2d(kx, ky - 0.148, 0.017, 0.0042)
    ao -= 0.20 * front * gauss2d(ax - 0.0082, ky - 0.1865, 0.0044, 0.0024)
    ao = np.clip(ao, 0.50, 1.0)

    # G = calibrated realistic dermal smoothness (0.28 base, 0.42 T-zone oily pores, 0.58 moist lower lip, 0.24 matte scalp!)
    smoothness = np.full((H, W), 0.28, dtype=np.float32)
    smoothness += 0.12 * forehead_zone + 0.15 * nose_zone + 0.09 * cheek_zone + 0.06 * chin_zone
    smoothness += 0.26 * lip_env * smoothstep(0.1615, 0.1545, ky)
    smoothness = np.clip(smoothness - 0.05 * (1.0 - pores) * pore_weight, 0.22, 0.62)

    ear_zone = smoothstep(0.45, 0.15, np.abs(front_cos)) * gauss2d(0.0, ky - 0.212, 1.0, 0.032)
    sss = np.full((H, W), 0.46, dtype=np.float32)
    sss += 0.44 * ear_zone + 0.36 * nose_zone + 0.28 * cheek_zone + 0.34 * lip_env
    sss -= 0.10 * forehead_zone
    sss = np.clip(sss, 0.24, 1.0)

    # A = clean high-frequency micro-dermal variation ONLY (zero dark blotchy bruises!)
    skin_var = np.clip(0.5 + (grain_hi - 0.5) * 0.22, 0.35, 0.65)

    mask_rgba = np.stack([ao, smoothness, sss, skin_var], axis=-1)
    Image.fromarray((np.clip(mask_rgba, 0.0, 1.0) * 255.0 + 0.5).astype(np.uint8), mode="RGBA").save(
        os.path.join(out_dir, "AthleteFace_DetailMask.png"), optimize=True
    )

    # 4. 1024x1024 High-Contrast Radial Iris Stroma + Feathered Natural Athletic Eyebrows (ZERO Sharpie bar!)
    S = 1024
    feat = np.zeros((S, S, 4), dtype=np.float32)

    yy, xx = np.mgrid[0:S, 0:S // 2].astype(np.float32)
    ix = (xx - (S * 0.25)) / (S * 0.23)
    iy = (yy - (S * 0.50)) / (S * 0.46)
    r = np.sqrt(ix * ix + iy * iy)
    ang = np.arctan2(iy, ix)

    rng = np.random.default_rng(909)
    fibers = np.zeros_like(r)
    for k in range(1, 40):
        amp = (1.0 / (k ** 0.48)) * rng.uniform(0.65, 1.35)
        ph = rng.uniform(0.0, 2.0 * math.pi)
        wobble = 0.09 * np.sin(r * (10.0 + k * 0.55) + ph)
        fibers += amp * np.cos(k * (ang + wobble) + ph)
    fibers = (fibers - fibers.min()) / max(fibers.max() - fibers.min(), 1e-6)
    fibers = np.clip((fibers - 0.12) * 1.42, 0.0, 1.0)

    collarette = np.exp(-0.5 * ((r - 0.45) / 0.085) ** 2) * (0.45 + 0.55 * fibers)
    limbal = smoothstep(0.74, 0.96, r)
    pupil_edge = smoothstep(0.26, 0.34, r)
    iris_lum = np.clip((0.34 + 0.66 * fibers) * (0.72 + 0.56 * collarette) * (1.0 - 0.82 * limbal), 0.04, 1.0)
    iris_mask = 1.0 - smoothstep(0.92, 1.00, r)

    feat[:, :S // 2, 0] = iris_lum
    feat[:, :S // 2, 1] = np.clip(collarette, 0.0, 1.0)
    feat[:, :S // 2, 2] = np.clip(1.0 - limbal * 0.90, 0.0, 1.0)
    feat[:, :S // 2, 3] = np.clip(iris_mask * pupil_edge, 0.0, 1.0)

    # Natural feathered eyebrows: minimal root bed (0.08!) + crisp fine tapered individual hairs (skin peeks through!)
    bw = S // 2
    by_grid, bx_grid = np.mgrid[0:S, 0:bw].astype(np.float32)
    bx_n = bx_grid / bw
    by_n = 1.0 - by_grid / S

    env_half_map = 0.36 * (1.0 - 0.62 * (bx_n ** 1.40)) * smoothstep(0.0, 0.16, bx_n) * smoothstep(1.0, 0.80, bx_n)
    root_bed = np.clip(1.0 - np.abs(by_n - 0.50) / np.maximum(env_half_map * 0.72, 1e-4), 0.0, 1.0) ** 2.0
    brow_dens = root_bed * 0.08
    brow_var = root_bed * 0.12

    rng_b = np.random.default_rng(2028)
    for _ in range(1150):
        u0 = rng_b.uniform(0.02, 0.95)
        env_half = 0.38 * (1.0 - 0.62 * (u0 ** 1.40)) * smoothstep(0.0, 0.15, u0) * smoothstep(1.0, 0.80, u0)
        if env_half < 0.025:
            continue
        # Feather inner glabella & tail sparser so individual upright hairs separate naturally
        if u0 < 0.16 and rng_b.random() > (0.35 + 4.0 * u0):
            continue
        v0 = rng_b.uniform(0.50 - env_half * 0.92, 0.50 + env_half * 0.60)
        angle_deg = 66.0 * (1.0 - smoothstep(0.0, 0.34, u0)) + 20.0 * (1.0 - smoothstep(0.55, 0.95, u0)) - 8.0 * smoothstep(0.60, 0.95, u0)
        angle = math.radians(angle_deg + rng_b.uniform(-11.0, 11.0))
        length = rng_b.uniform(0.060, 0.125) * (1.0 - 0.30 * u0)
        du = math.cos(angle) * length
        dv = math.sin(angle) * length * 1.85
        c0 = max(0, int((min(u0, u0 + du) - 0.015) * bw))
        c1 = min(bw, int((max(u0, u0 + du) + 0.015) * bw) + 1)
        r0 = max(0, int((1.0 - (max(v0, v0 + dv) + 0.030)) * S))
        r1 = min(S, int((1.0 - (min(v0, v0 + dv) - 0.030)) * S) + 1)
        if c1 <= c0 or r1 <= r0:
            continue
        pu = bx_n[r0:r1, c0:c1] - u0
        pv = by_n[r0:r1, c0:c1] - v0
        len2 = du * du + dv * dv + 1e-8
        t = np.clip((pu * du + pv * dv) / len2, 0.0, 1.0)
        dist = np.hypot(pu - t * du, (pv - t * dv) * 0.52)
        rad = rng_b.uniform(0.0028, 0.0048) * (1.0 - 0.65 * t)
        alpha = (np.clip(1.0 - dist / np.maximum(rad, 1e-5), 0.0, 1.0) ** 1.15) * 0.94
        shade = rng_b.uniform(0.52, 1.0)
        brow_dens[r0:r1, c0:c1] = np.maximum(brow_dens[r0:r1, c0:c1], alpha)
        brow_var[r0:r1, c0:c1] = np.maximum(brow_var[r0:r1, c0:c1], alpha * shade)

    feat[:, S // 2:, 0] = np.clip(brow_dens, 0.0, 0.92)
    feat[:, S // 2:, 1] = np.clip(brow_var, 0.0, 1.0)
    feat[:, S // 2:, 2] = 1.0
    feat[:, S // 2:, 3] = np.clip(brow_dens, 0.0, 0.92)

    Image.fromarray((np.clip(feat, 0.0, 1.0) * 255.0 + 0.5).astype(np.uint8), mode="RGBA").save(
        os.path.join(out_dir, "AthleteFace_IrisAndBrow.png"), optimize=True
    )

    # 5. Seamless 512px micro-pore/stubble tile & engineered athletic jacquard knit tile
    generate_micro_tile(os.path.join(out_dir, "AthleteFace_MicroTile.png"), size=512)
    generate_cloth_knit_tile(os.path.join(cloth_dir, "AthleteCloth_KnitTile.png"), size=512)

    print(f"[face_maps] Round 4 generated 2K face maps + 512px MicroTile + 512px ClothKnitTile in {time.perf_counter()-t0:.1f}s")


if __name__ == "__main__":
    p = argparse.ArgumentParser()
    p.add_argument("--out-dir", default="OpenFifa/Assets/Resources/Face")
    p.add_argument("--cloth-dir", default="OpenFifa/Assets/Resources/Cloth")
    p.add_argument("--size", type=int, default=2048)
    args = p.parse_args()
    generate_face_maps(args.out_dir, args.cloth_dir, size=args.size)
