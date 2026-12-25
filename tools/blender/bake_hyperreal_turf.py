# SPDX-License-Identifier: AGPL-3.0-or-later
"""Hyperreal broadcast turf + stadium concrete PBR baker (Blender 5.2 LTS, headless Cycles).

Turf: builds a *periodic* 1.0 m x 1.0 m patch of mown perennial ryegrass as real 3D geometry and Cycles-bakes it
straight down onto the unit quad (orthographic capture, see hyperreal_capture.py) into seamless 2K PBR maps
(the runtime normal is saved at 512).

  * Z=0 root-zone soil (sandy loam: periodic FFT noise colour + micro relief) and dried thatch straw fragments.
  * ~72k leaf blades (--blades) on ~14.4k clumped tillers. Each blade is a 7-segment, 3-vertex-wide V-keeled ribbon (raised
    mid-rib -> real crease in the normal map), tapered, arched and laid toward +Y (mowing direction).
    Cut height 24-32 mm; ~70 % reel-mower-cut tips (oblique, slightly frayed/yellowed), ~30 % young pointed tips.
  * Blades / straw whose footprint crosses a tile edge are instanced again at the +-1 m offsets and every colour
    field is FFT-periodic, so the baked tile has no edge seams (checked numerically: `seam_report`).

Concrete: a periodic board-formed concrete panel (8 boards per tile, wood-grain imprint, grout-bleed lips at board
joints, staggered butt joints, 4 tie-rod cones (2 grout-plugged, 2 open, one with rust bleed), a sealant-filled
expansion joint on the tile edge, bug holes, rain/dirt streaks) built as a displaced 1M-vertex mesh and baked to 1K.
Designed to be mapped at ~1.0-1.2 m per tile (boards 125-150 mm, one joint per tile).

Outputs (repo-relative)
  OpenFifa/Assets/Resources/Art/Turf/Turf_Blades_Normal.png                              512^2 (runtime)
  OpenFifa/Assets/Art/Hyperreal/Turf/Turf_Blades_{Albedo,Roughness,AO}.png              2048^2
  OpenFifa/Assets/Art/Hyperreal/Stadium/StadiumConcrete_{Albedo,Normal,Roughness}.png   1024^2
  <review>/turf_macro_and_tiled.png, <review>/concrete_preview.png, <review>/*.blend

Normal maps are tangent space, OpenGL (+Y up / green = +V), which is what Unity expects.

Usage (repo root):
  blender -b --factory-startup --python tools/blender/bake_hyperreal_turf.py -- \
      [--stage turf|concrete|preview|all] [--res 2048] [--samples 24]
"""
import argparse
import math
import os
import sys
import time

import bpy
import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import hyperreal_capture as hc  # noqa: E402
from hyperreal_capture import NB, coll, log, periodic_noise, sample_periodic  # noqa: E402

REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))
# Only maps the game loads at runtime go under Resources/ (everything there ships in the player build).
TURF_DIR = os.path.join(REPO, "OpenFifa/Assets/Resources/Art/Turf")          # Turf_Blades_Normal (runtime)
TURF_SRC_DIR = os.path.join(REPO, "OpenFifa/Assets/Art/Hyperreal/Turf")      # albedo/roughness/AO (authoring)
STADIUM_DIR = os.path.join(REPO, "OpenFifa/Assets/Art/Hyperreal/Stadium")    # concrete (not wired yet)
REVIEW_DEFAULT = os.path.expanduser("~/GameDev/review/blender-hyperreal/track_b")
TURF_RUNTIME_RES = 512
TURF_AO_DIST = 0.012   # inter-blade cavity radius (m); larger radii measure canopy-wide shading instead


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument("--stage", default="all", choices=["turf", "concrete", "preview", "all"])
    p.add_argument("--res", type=int, default=2048)
    p.add_argument("--concrete-res", type=int, default=1024)
    p.add_argument("--samples", type=int, default=24, help="AA samples per texel for the capture passes")
    p.add_argument("--blades", type=int, default=72000)
    p.add_argument("--seed", type=int, default=20261214)
    p.add_argument("--review", default=REVIEW_DEFAULT)
    p.add_argument("--preview-samples", type=int, default=48)
    p.add_argument("--skip-macro", action="store_true")
    return p.parse_args(argv)


# ===================================================================================================== TURF
def wrap_groups(cx, cy, margin):
    """Index groups + offsets: originals, then copies of items within `margin` of a tile edge."""
    out = [(np.arange(len(cx)), 0.0, 0.0)]
    for dx in (-1.0, 0.0, 1.0):
        for dy in (-1.0, 0.0, 1.0):
            if dx == 0.0 and dy == 0.0:
                continue
            sx, sy = cx + dx, cy + dy
            keep = (sx > -margin) & (sx < 1.0 + margin) & (sy > -margin) & (sy < 1.0 + margin)
            idx = np.nonzero(keep)[0]
            if len(idx):
                out.append((idx, dx, dy))
    return out


def build_blades(rng, n_blades, fields):
    SEG = 7
    ROWS = SEG + 1
    # tillers: clump centres, 2-8 leaves each fanning from a 3-9 mm crown
    g = int(round(math.sqrt(n_blades / 5)))
    n_clumps = g * g
    gi, gj = np.meshgrid(np.arange(g), np.arange(g))
    cx = np.mod((gi.ravel() + 0.5 + rng.uniform(-0.45, 0.45, n_clumps)) / g, 1.0)   # jittered grid tillers
    cy = np.mod((gj.ravel() + 0.5 + rng.uniform(-0.45, 0.45, n_clumps)) / g, 1.0)
    clump_size = rng.integers(2, 9, n_clumps)
    clump_size = np.maximum(1, np.round(clump_size * n_blades / clump_size.sum())).astype(int)
    clump_of = np.repeat(np.arange(n_clumps), clump_size)
    nb_ = len(clump_of)
    spread = 0.003 + 0.006 * rng.random(n_clumps)
    ang = rng.random(nb_) * math.tau
    rad = np.sqrt(rng.random(nb_)) * spread[clump_of]
    bx = np.mod(cx[clump_of] + np.cos(ang) * rad, 1.0)
    by = np.mod(cy[clump_of] + np.sin(ang) * rad, 1.0)

    vig = sample_periodic(fields["vigour"], bx, by)
    height = 0.024 + 0.008 * rng.random(nb_) + 0.003 * (vig - 0.5)
    short = rng.random(nb_) < 0.12                      # re-growth leaves under the canopy
    height[short] *= 0.45 + 0.35 * rng.random(short.sum())
    width = (0.0022 + 0.0022 * rng.random(nb_)) * (0.85 + 0.3 * vig)
    cut_tip = rng.random(nb_) < 0.70
    lean = np.radians(np.clip(rng.normal(48.0, 14.0, nb_), 12.0, 78.0))
    heading = np.radians(rng.normal(0.0, 22.0, nb_))      # 0 rad = +Y (mowing lay)
    heading += np.radians(rng.normal(0.0, 10.0, n_clumps))[clump_of]
    fan = rng.random(nb_) < 0.15
    heading[fan] += np.radians(rng.normal(0.0, 55.0, fan.sum()))
    curl = rng.normal(1.0, 0.35, nb_)
    twist = np.radians(rng.normal(0.0, 25.0, nb_))
    blade_id, age, sheen = rng.random(nb_), rng.random(nb_), rng.random(nb_)

    t = np.linspace(0.0, 1.0, ROWS)
    L = height / np.cos(lean * 0.55) * 1.05
    theta = np.clip(lean[:, None] * (0.30 + curl[:, None] * 1.05 * t[None, :] ** 1.35), 0.0, np.radians(100.0))
    ds = (L / SEG)[:, None]
    z = np.concatenate([np.zeros((nb_, 1)), np.cumsum((np.cos(theta) * ds)[:, :-1], axis=1)], axis=1)
    h = np.concatenate([np.zeros((nb_, 1)), np.cumsum((np.sin(theta) * ds)[:, :-1], axis=1)], axis=1)
    hx, hy = np.sin(heading)[:, None], np.cos(heading)[:, None]
    px, py, pz = bx[:, None] + hx * h, by[:, None] + hy * h, z.copy()
    over = np.maximum(pz.max(axis=1) - height, 0.0)       # canopy mat: tall leaves pushed down to cut height
    pz -= over[:, None] * (t[None, :] ** 1.5)
    pz = np.maximum(pz, 0.0015)
    pz[:, 0] = -0.002

    wprof = np.where(cut_tip[:, None], 0.62 + 0.38 * (1 - t[None, :] ** 2),
                     np.clip(1.15 * (1.0 - t[None, :] ** 1.6), 0.03, None))
    wprof[:, 0] *= 0.55
    hw = 0.5 * width[:, None] * wprof

    tx, ty, tz = np.gradient(px, axis=1), np.gradient(py, axis=1), np.gradient(pz, axis=1)
    tl = np.sqrt(tx * tx + ty * ty + tz * tz) + 1e-9
    tx, ty, tz = tx / tl, ty / tl, tz / tl
    ones = np.ones_like(t)[None, :]
    sx0, sy0, sz0 = np.cos(heading)[:, None] * ones, -np.sin(heading)[:, None] * ones, np.zeros((nb_, ROWS))
    ux, uy, uz = sy0 * tz - sz0 * ty, sz0 * tx - sx0 * tz, sx0 * ty - sy0 * tx
    tw = twist[:, None] * t[None, :]
    c, s_ = np.cos(tw), np.sin(tw)
    sx, sy, sz = sx0 * c + ux * s_, sy0 * c + uy * s_, sz0 * c + uz * s_
    ux2, uy2, uz2 = ux * c - sx0 * s_, uy * c - sy0 * s_, uz * c - sz0 * s_
    keel = hw * (0.38 + 0.25 * rng.random(nb_))[:, None]

    V = np.zeros((nb_, ROWS, 3, 3), np.float32)
    V[:, :, 0] = np.stack([px - sx * hw, py - sy * hw, pz - sz * hw], -1)
    V[:, :, 1] = np.stack([px + ux2 * keel, py + uy2 * keel, pz + uz2 * keel], -1)
    V[:, :, 2] = np.stack([px + sx * hw, py + sy * hw, pz + sz * hw], -1)
    skew = (rng.random(nb_) - 0.5) * 1.6                 # oblique reel-mower cut
    for col, sgn in ((0, -1.0), (2, 1.0)):
        d = (sgn * skew * hw[:, -1]) * cut_tip
        V[:, -1, col] += np.stack([tx[:, -1] * d, ty[:, -1] * d, tz[:, -1] * d], -1)
    V[~cut_tip, -1, 0] = V[~cut_tip, -1, 1]
    V[~cut_tip, -1, 2] = V[~cut_tip, -1, 1]

    def per_blade(a):
        return np.broadcast_to(np.asarray(a, np.float32)[:, None, None], (nb_, ROWS, 3))

    attrs = {
        "blade_t": np.broadcast_to(t[None, :, None], (nb_, ROWS, 3)),
        "blade_mid": np.broadcast_to(np.array([0.0, 1.0, 0.0])[None, None, :], (nb_, ROWS, 3)),
        "blade_id": per_blade(blade_id), "blade_age": per_blade(age), "blade_vig": per_blade(vig),
        "blade_cut": per_blade(cut_tip), "blade_sheen": per_blade(sheen),
    }
    base = np.array([(r * 3 + c, r * 3 + c + 1, r * 3 + c + 4, r * 3 + c + 3)
                     for r in range(SEG) for c in range(2)], np.int32)
    groups = wrap_groups(bx + 0.5 * hx[:, 0] * h[:, -1], by + 0.5 * hy[:, 0] * h[:, -1], 0.06)
    vs, fs, at, voff = [], [], {k: [] for k in attrs}, 0
    for idx, dx, dy in groups:
        vv = V[idx].copy()
        vv[..., 0] += dx
        vv[..., 1] += dy
        vs.append(vv.reshape(-1, 3))
        fs.append((base[None] + (np.arange(len(idx)) * ROWS * 3)[:, None, None] + voff).reshape(-1, 4))
        for k, a in attrs.items():
            at[k].append(np.asarray(a[idx], np.float32).reshape(-1))
        voff += len(idx) * ROWS * 3
    log(f"blades: {nb_} on {n_clumps} tillers (+{sum(len(g[0]) for g in groups[1:])} edge-wrap copies), "
        f"{voff} verts")
    return np.concatenate(vs), np.concatenate(fs), {k: ('POINT', np.concatenate(v)) for k, v in at.items()}


def build_thatch(rng, n):
    cx, cy = rng.random(n), rng.random(n)
    L = 0.005 + 0.022 * rng.random(n) ** 1.5
    W = 0.0008 + 0.0016 * rng.random(n)
    hd = rng.random(n) * math.tau
    z0 = 0.0004 + 0.004 * rng.random(n) ** 2
    tilt = rng.normal(0, 0.15, n)
    shade = rng.random(n)
    vs, fs, sh, vo = [], [], [], 0
    for idx, dx, dy in wrap_groups(cx, cy, 0.03):
        c, s = np.cos(hd[idx]), np.sin(hd[idx])
        ax, ay = c * L[idx] * 0.5, s * L[idx] * 0.5
        wx, wy = -s * W[idx] * 0.5, c * W[idx] * 0.5
        X, Y, Z = cx[idx] + dx, cy[idx] + dy, z0[idx]
        dz = tilt[idx] * L[idx] * 0.5
        v = np.stack([np.stack([X - ax - wx, Y - ay - wy, Z - dz], 1),
                      np.stack([X + ax - wx, Y + ay - wy, Z + dz], 1),
                      np.stack([X + ax + wx, Y + ay + wy, Z + dz + 0.0002], 1),
                      np.stack([X - ax + wx, Y - ay + wy, Z - dz + 0.0002], 1)], 1)
        vs.append(v.reshape(-1, 3))
        fs.append(np.arange(len(idx))[:, None] * 4 + np.arange(4)[None, :] + vo)
        sh.append(np.repeat(shade[idx], 4))
        vo += len(idx) * 4
    return np.concatenate(vs), np.concatenate(fs), {"thatch_shade": ('POINT', np.concatenate(sh))}


def grid_mesh(n, lo, hi, height_fn):
    g = np.linspace(lo, hi, n + 1)
    X, Y = np.meshgrid(g, g)
    verts = np.stack([X.ravel(), Y.ravel(), height_fn(X, Y).ravel()], 1)
    idx = np.arange((n + 1) * (n + 1)).reshape(n + 1, n + 1)
    faces = np.stack([idx[:-1, :-1].ravel(), idx[:-1, 1:].ravel(), idx[1:, 1:].ravel(), idx[1:, :-1].ravel()], 1)
    uvs = np.stack([X.ravel(), Y.ravel()], 1)[faces.ravel()]
    return verts, faces, uvs


def turf_fields(rng, n=512):
    return {
        "vigour": periodic_noise(n, rng, 90, 4),
        "soil_h": periodic_noise(n, rng, 6, 4, 0.6),
        "soil_c": periodic_noise(n, rng, 25, 4, 0.6),
    }


def mat_grass():
    m = bpy.data.materials.new("MAT_Ryegrass_Blade")
    nb = NB(m)
    out = nb.n("ShaderNodeOutputMaterial")
    bsdf = nb.n("ShaderNodeBsdfPrincipled")
    nb.link(bsdf.outputs["BSDF"], out.inputs["Surface"])
    t, mid = nb.attr("blade_t").outputs["Fac"], nb.attr("blade_mid").outputs["Fac"]
    bid, age = nb.attr("blade_id").outputs["Fac"], nb.attr("blade_age").outputs["Fac"]
    vig, cut = nb.attr("blade_vig").outputs["Fac"], nb.attr("blade_cut").outputs["Fac"]
    she = nb.attr("blade_sheen").outputs["Fac"]
    # chlorophyll hue variation per leaf (linear RGB): deep blue-green -> rich -> fresh -> yellow-green
    col = nb.ramp(bid, [(0.00, (0.016, 0.068, 0.014, 1)), (0.35, (0.028, 0.100, 0.016, 1)),
                        (0.70, (0.040, 0.120, 0.017, 1)), (1.00, (0.066, 0.136, 0.020, 1))])
    k = nb.math('MULTIPLY', nb.maprange(age, 0, 1, 1.12, 0.80), nb.maprange(vig, 0, 1, 0.86, 1.12))
    col = nb.mix(1.0, col, k, 'MULTIPLY')
    col = nb.mix(nb.maprange(t, 0.0, 0.22, 1.0, 0.0), col, (0.11, 0.14, 0.05, 1))   # pale sheath at base
    tip = nb.math('MULTIPLY', nb.maprange(t, 0.93, 1.0, 0.0, 1.0), nb.maprange(cut, 0, 1, 0.18, 0.55))
    col = nb.mix(tip, col, (0.15, 0.15, 0.05, 1))                                    # mower-frayed tips
    col = nb.mix(mid, col, (1.10, 1.12, 1.05, 1), 'MULTIPLY')                        # lighter mid-rib
    nb.link(col, bsdf.inputs["Base Color"])
    rough = nb.math('MULTIPLY_ADD', mid, -0.05, nb.maprange(she, 0, 1, 0.38, 0.52))  # cuticle sheen
    rough = nb.math('MULTIPLY_ADD', tip, 0.35, rough)                                # dry tips rougher
    nb.link(rough, bsdf.inputs["Roughness"])
    bsdf.inputs["Subsurface Weight"].default_value = 0.08
    bsdf.inputs["Subsurface Radius"].default_value = (0.4, 1.0, 0.2)
    bsdf.inputs["Subsurface Scale"].default_value = 0.002
    bsdf.inputs["IOR"].default_value = 1.45
    hc.install_capture(m, col, rough, ao_distance=TURF_AO_DIST, ao_samples=12)
    return m


def mat_thatch():
    m = bpy.data.materials.new("MAT_Thatch_Straw")
    nb = NB(m)
    out = nb.n("ShaderNodeOutputMaterial")
    bsdf = nb.n("ShaderNodeBsdfPrincipled")
    nb.link(bsdf.outputs["BSDF"], out.inputs["Surface"])
    sh = nb.attr("thatch_shade").outputs["Fac"]
    col = nb.ramp(sh, [(0.0, (0.040, 0.032, 0.018, 1)), (0.5, (0.085, 0.070, 0.038, 1)), (1.0, (0.15, 0.125, 0.07, 1))])
    rough = nb.maprange(sh, 0, 1, 0.95, 0.88)
    nb.link(col, bsdf.inputs["Base Color"])
    nb.link(rough, bsdf.inputs["Roughness"])
    hc.install_capture(m, col, rough, ao_distance=TURF_AO_DIST, ao_samples=12)
    return m


def mat_soil(fields):
    m = bpy.data.materials.new("MAT_Rootzone_Soil")
    nb = NB(m)
    out = nb.n("ShaderNodeOutputMaterial")
    bsdf = nb.n("ShaderNodeBsdfPrincipled")
    nb.link(bsdf.outputs["BSDF"], out.inputs["Surface"])
    grain = periodic_noise(1024, np.random.default_rng(7), 1.5, 2, 0.5)
    v = 0.6 * np.kron(fields["soil_c"], np.ones((2, 2))) + 0.4 * grain
    col = np.stack([0.016 + 0.018 * v, 0.020 + 0.020 * v, 0.008 + 0.008 * v], -1)   # dark olive soil + algae/litter
    tex = nb.n("ShaderNodeTexImage", _image=hc.np_to_image("IMG_SoilColor", col, 'Linear Rec.709'))
    nb.link(nb.n("ShaderNodeTexCoord").outputs["UV"], tex.inputs["Vector"])
    nb.link(tex.outputs["Color"], bsdf.inputs["Base Color"])
    rough = nb.maprange(tex.outputs["Color"], 0.0, 0.06, 0.95, 0.88)
    nb.link(rough, bsdf.inputs["Roughness"])
    hc.install_capture(m, tex.outputs["Color"], rough, ao_distance=TURF_AO_DIST, ao_samples=12)
    return m


def build_turf_scene(args):
    rng = np.random.default_rng(args.seed)
    fields = turf_fields(rng)
    v, f, a = build_blades(rng, args.blades, fields)
    blades = hc.new_mesh_object("TURF_Blades", v, f, coll("Hero"), attrs=a)
    blades.data.materials.append(mat_grass())
    tv, tf, ta = build_thatch(rng, 6500)
    thatch = hc.new_mesh_object("TURF_Thatch", tv, tf, coll("Midground"), attrs=ta)
    thatch.data.materials.append(mat_thatch())
    sv, sf, suv = grid_mesh(160, -0.05, 1.05, lambda X, Y: (sample_periodic(fields["soil_h"], X, Y) - 0.5) * 0.004)
    soil = hc.new_mesh_object("TURF_Soil", sv, sf, coll("Background"), uvs=suv)
    soil.data.materials.append(mat_soil(fields))
    return [blades, thatch, soil]


def add_daylight(sc, sun_elev_deg, sun_azim_deg, sun_energy=4.0, sky_strength=0.35):
    """Physical sky (multiple scattering) + a sun lamp from the same direction (key matches the sky)."""
    from mathutils import Vector
    w = bpy.data.worlds.new("W_Daylight")
    sc.world = w
    nt = w.node_tree
    bg = nt.nodes["Background"]
    sky = nt.nodes.new("ShaderNodeTexSky")
    sky.sky_type = 'MULTIPLE_SCATTERING'
    sky.sun_disc = False
    sky.sun_elevation = math.radians(sun_elev_deg)
    sky.sun_rotation = math.radians(sun_azim_deg)
    nt.links.new(sky.outputs[0], bg.inputs[0])
    bg.inputs[1].default_value = sky_strength
    sun = bpy.data.lights.new("Sun", 'SUN')
    sun.energy = sun_energy
    sun.angle = math.radians(0.55)
    sun.color = (1.0, 0.93, 0.84)          # ~4800-5000 K late-afternoon sun
    so = bpy.data.objects.new("LGT_Sun", sun)
    coll("Lights").objects.link(so)
    el, az = math.radians(sun_elev_deg), math.radians(sun_azim_deg)
    to_sun = Vector((math.sin(az) * math.cos(el), math.cos(az) * math.cos(el), math.sin(el)))
    so.rotation_euler = to_sun.to_track_quat('Z', 'Y').to_euler()
    return so


def add_camera(sc, loc, target, lens, fstop):
    cam = bpy.data.cameras.new("CAM_Hero")
    cam.lens = lens
    cam.sensor_width = 36
    co = bpy.data.objects.new("CAM_Hero", cam)
    coll("Cameras").objects.link(co)
    co.location = loc
    dist = hc.look_at(co, target)
    cam.dof.use_dof = fstop > 0
    cam.dof.focus_distance = dist
    cam.dof.aperture_fstop = max(fstop, 1.0)
    cam.dof.aperture_blades = 7
    sc.camera = co
    return co


def preview_render(sc, path, samples, res=(960, 540)):
    sc.render.resolution_x, sc.render.resolution_y = res
    sc.render.resolution_percentage = 100
    c = sc.cycles
    c.samples = samples
    c.use_adaptive_sampling = True
    c.use_denoising = True
    c.denoiser = 'OPENIMAGEDENOISE'
    c.max_bounces = 8
    c.diffuse_bounces = 3
    c.glossy_bounces = 3
    c.transmission_bounces = 4
    c.transparent_max_bounces = 16
    c.sample_clamp_indirect = 10.0
    sc.render.film_transparent = False
    sc.render.image_settings.file_format = 'PNG'
    sc.render.image_settings.color_mode = 'RGB'
    sc.render.image_settings.color_depth = '8'
    sc.render.filepath = path
    hc.set_agx(sc)
    t0 = time.time()
    bpy.ops.render.render(write_still=True)
    log(f"rendered {path} in {time.time() - t0:.0f}s")


def recentre_normal_map(nrm):
    """Rotate every texel so the map's mean normal is +Z. The blades all lean toward +V (mowing lay), which would
    otherwise tilt the whole pitch ~35 deg at every mip in Unity's detail-normal slot; the per-stripe lean lives in
    the game's base normal map. A single global rotation keeps the blade detail and the tile's periodic edges."""
    n = nrm[..., :3] * 2.0 - 1.0
    n = n / np.linalg.norm(n, axis=-1, keepdims=True)
    m = n.reshape(-1, 3).mean(0)
    m = m / np.linalg.norm(m)
    v = np.cross(m, (0.0, 0.0, 1.0))
    s, c = np.linalg.norm(v), m[2]
    if s < 1e-6:
        return nrm
    k = np.array([[0, -v[2], v[1]], [v[2], 0, -v[0]], [-v[1], v[0], 0]])
    r = n @ (np.eye(3) + k + k @ k * ((1 - c) / (s * s))).T
    r = r / np.linalg.norm(r, axis=-1, keepdims=True)
    log(f"turf normal recentred: mean {m.round(3)} -> {r.reshape(-1, 3).mean(0).round(3)}")
    return (r + 1.0) * 0.5


def run_turf(args):
    t0 = time.time()
    sc = hc.reset_scene()
    build_turf_scene(args)
    caps = hc.ortho_capture(["albedo", "normal", "rough", "ao"], args.res, 0.0, 0.0, 1.0, 0.5, args.samples,
                            "/tmp/hyperreal_capture/turf")
    alb = caps["albedo"][..., :3]
    nrm = recentre_normal_map(hc.normalize_normal_map(caps["normal"]))
    rough = caps["rough"][..., 0]
    ao = np.clip(caps["ao"][..., 0], 0, 1)
    for name, arr in (("Albedo", alb), ("Normal", nrm), ("Roughness", rough), ("AO", ao)):
        hc.seam_report(arr if arr.ndim == 3 else arr[..., None].repeat(3, -1), f"Turf {name}")
    os.makedirs(TURF_DIR, exist_ok=True)
    os.makedirs(TURF_SRC_DIR, exist_ok=True)
    hc.save_png(alb, os.path.join(TURF_SRC_DIR, "Turf_Blades_Albedo.png"), srgb=True)
    # Saved at the import size (RenderQualityTiers.BladeNormalSize): more texels would only grow the repo.
    hc.save_png(hc.downsample_normal_map(nrm, TURF_RUNTIME_RES), os.path.join(TURF_DIR, "Turf_Blades_Normal.png"))
    hc.save_png(rough, os.path.join(TURF_SRC_DIR, "Turf_Blades_Roughness.png"))
    hc.save_png(ao, os.path.join(TURF_SRC_DIR, "Turf_Blades_AO.png"))
    log(f"normal mean (decoded) {(nrm.reshape(-1, 3).mean(0) * 2 - 1)}")
    log(f"albedo mean linear {alb.reshape(-1, 3).mean(0)}, rough mean {rough.mean():.3f}, ao mean {ao.mean():.3f}")
    if not args.skip_macro:
        # 3D macro of the real blades in grazing late sun (second panel of turf_macro_and_tiled.png)
        add_daylight(sc, 11.0, 200.0, sun_energy=4.0, sky_strength=0.35)
        add_camera(sc, (0.08, 0.30, 0.085), (0.50, 0.62, 0.0), 50, 8)
        preview_render(sc, os.path.join(args.review, "_turf_macro_3d.png"), args.preview_samples)
    os.makedirs(args.review, exist_ok=True)
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(args.review, "turf_bake_source.blend"), compress=True)
    log(f"turf stage done in {time.time() - t0:.0f}s")


# ================================================================================================= CONCRETE
def concrete_fields(n, rng):
    """Periodic board-formed concrete: height (m), albedo (linear RGB), roughness; row 0 = bottom (y=0)."""
    g = (np.arange(n) + 0.5) / n
    X, Y = np.meshgrid(g, g)
    H = np.zeros((n, n))
    boards = 8
    bh = 1.0 / boards
    row = np.floor(Y / bh).astype(int)
    yl = Y / bh - row                                        # 0..1 within board
    depth = rng.normal(0.0, 0.0015, boards)                  # boards sit at slightly different depths
    tone = rng.normal(0.0, 0.05, boards)                    # each board absorbed water differently
    gfreq = rng.uniform(220, 360, boards)                    # grain lines per metre (across board)
    warp_coef = rng.normal(0, 1, (boards, 6)) / (np.arange(1, 7)[None, :] ** 1.3)
    warp_ph = rng.uniform(0, math.tau, (boards, 6))
    butt = rng.uniform(0, 1, boards)                         # one butt joint per board row
    low = periodic_noise(n, rng, n / 6, 3)
    mid = periodic_noise(n, rng, n / 40, 4)
    fine = periodic_noise(n, rng, 1.6, 2)
    grain_noise = periodic_noise(n, rng, 6, 3, aniso=(0.12, 1.0))
    H += depth[row]
    H -= 0.0005 * (1 - (2 * yl - 1) ** 2) * (0.6 + 0.8 * low)       # board cupping
    warp = np.zeros_like(X)
    for k in range(6):
        warp += warp_coef[row, k] * np.sin(math.tau * (k + 1) * X + warp_ph[row, k]) * 0.012
    phase = (yl * bh + warp + 0.004 * grain_noise) * gfreq[row]
    grain = np.abs(np.sin(math.pi * phase)) ** 0.35
    H += 0.0005 * grain * (0.5 + mid)
    dj = np.minimum(yl, 1 - yl) * bh                         # distance to nearest board joint (m)
    H += np.exp(-(dj / 0.0013) ** 2) * (0.0010 + 0.0012 * mid)      # grout-bleed lip at each joint
    dbx = np.abs(((X - butt[row]) + 0.5) % 1.0 - 0.5)
    H += np.exp(-(dbx / 0.0009) ** 2) * 0.0004 * (yl > 0.02) * (yl < 0.98)
    # bug holes (air voids), concentrated near board joints where air gets trapped against the form
    nholes = 520
    hx_, hy_ = rng.random(nholes), rng.random(nholes)
    near = rng.random(nholes) < 0.55
    hy_[near] = (np.floor(hy_[near] / bh) + rng.choice([0.04, 0.96], near.sum())
                 + rng.normal(0, 0.03, near.sum())) * bh
    hr = 0.0006 + 0.0028 * rng.random(nholes) ** 2.5
    pits = np.zeros_like(X)
    for x0, y0, r in zip(hx_, hy_, hr):
        dx = (X - x0 + 0.5) % 1.0 - 0.5
        dy = (Y - y0 + 0.5) % 1.0 - 0.5
        win = (np.abs(dx) < 4 * r) & (np.abs(dy) < 4 * r)
        if not win.any():
            continue
        p = np.clip(1 - (dx[win] ** 2 + dy[win] ** 2) / (r * r), 0, 1) ** 0.6
        pits[win] = np.maximum(pits[win], p)
        H[win] -= p * r * 0.9
    # tie-rod cones at board centres: 2 grout-plugged, 2 open (one bleeding rust)
    ties = [(0.25, 2.5 * bh, "plug"), (0.75, 2.5 * bh, "open"), (0.25, 6.5 * bh, "open_rust"),
            (0.75, 6.5 * bh, "plug")]
    tie_mask, plug_mask = np.zeros_like(X), np.zeros_like(X)
    streak, rust = np.zeros_like(X), np.zeros_like(X)
    vstreak = periodic_noise(n, rng, 3, 3, aniso=(1.0, 0.04))   # thin vertical streak texture
    for x0, y0, kind in ties:
        dx = (X - x0 + 0.5) % 1.0 - 0.5
        dy = (Y - y0 + 0.5) % 1.0 - 0.5
        d = np.sqrt(dx * dx + dy * dy)
        R_cone = 0.0125
        cone = np.clip(1 - d / R_cone, 0, 1)
        H += np.exp(-((d - R_cone - 0.003) / 0.0025) ** 2) * 0.0003   # form-cone collar
        if kind == "plug":
            H -= (d < R_cone) * 0.003 + cone * 0.0006
            plug_mask = np.maximum(plug_mask, (d < R_cone * 0.98).astype(float))
        else:
            H -= np.clip(cone * 1.6, 0, 1) * 0.012
            tie_mask = np.maximum(tie_mask, np.clip(cone * 2.0, 0, 1))
        below = np.clip(-dy, 0, None)                         # run-off flows down (-y) from the hole
        width = 0.012 + below * 0.10
        s = (np.exp(-(dx / width) ** 2) * np.exp(-below / rng.uniform(0.12, 0.30)) * (dy < 0.004)
             * (0.55 + 0.9 * vstreak) * rng.uniform(0.35, 1.0))
        streak = np.maximum(streak, s)
        if kind == "open_rust":
            rust = np.maximum(rust, np.exp(-(dx / (0.006 + below * 0.05)) ** 2) * np.exp(-below / 0.16)
                              * (dy < 0.002) * (0.4 + 0.8 * vstreak))
    rain = np.clip(periodic_noise(n, rng, 10, 3, aniso=(1.0, 0.05)) - 0.45, 0, 1) * 1.8
    ledge = np.exp(-((dj - 0.0035) / 0.0025) ** 2) * (yl < 0.5)     # dirt on the ledge above each lip
    dxj = np.abs(((X + 0.5) % 1.0) - 0.5)                            # expansion joint on tile edge x=0
    joint = np.clip(1 - (dxj - 0.004) / 0.0012, 0, 1)
    H -= joint * 0.007
    H += fine * 0.00008
    # ---- albedo (linear) ----
    base = np.array([0.215, 0.208, 0.196])
    v = 1.0 + tone[row] + 0.16 * (low - 0.5) + 0.09 * (mid - 0.5) + 0.06 * (fine - 0.5) - 0.03 * (grain - 0.5)
    A = base[None, None, :] * v[..., None]
    dirt = np.clip(0.18 * streak + 0.10 * rain + 0.20 * ledge, 0, 0.5)
    A = A * (1.0 - dirt)[..., None] * np.array([1.0, 0.985, 0.96])
    efflo = np.clip(np.exp(-((dj - 0.006) / 0.004) ** 2) * (yl > 0.5) * (mid - 0.55) * 2.5, 0, 1)
    A = A * (1 - 0.25 * efflo[..., None]) + 0.25 * efflo[..., None] * np.array([0.31, 0.31, 0.30])
    A = A * (1 - 0.6 * rust[..., None]) + 0.6 * rust[..., None] * np.array([0.20, 0.085, 0.030])
    A = A * (1 - 0.55 * pits[..., None])
    A = A * (1 - 0.75 * tie_mask[..., None])
    A = (A * (1 - plug_mask[..., None])
         + plug_mask[..., None] * np.array([0.27, 0.258, 0.24]) * (0.95 + 0.1 * fine[..., None]))
    A = A * (1 - joint[..., None]) + joint[..., None] * np.array([0.045, 0.045, 0.048])
    # ---- roughness ----
    R = 0.88 + 0.06 * (mid - 0.5) + 0.03 * (fine - 0.5) - 0.07 * np.clip(streak + 0.5 * rain, 0, 1)
    R = R * (1 - pits) + 0.95 * pits
    R = R * (1 - plug_mask) + 0.83 * plug_mask
    R = R * (1 - joint) + 0.55 * joint
    return H.astype(np.float32), np.clip(A, 0.02, 0.9).astype(np.float32), np.clip(R, 0.4, 0.97).astype(np.float32)


def run_concrete(args):
    t0 = time.time()
    hc.reset_scene()
    n = args.concrete_res
    H, A, R = concrete_fields(n, np.random.default_rng(args.seed + 1))
    log(f"concrete fields {n}^2 in {time.time() - t0:.0f}s (height {H.min() * 1000:.1f}..{H.max() * 1000:.1f} mm)")
    Hn = H.astype(np.float64)
    verts, faces, uvs = grid_mesh(n + 16, -8 / n, 1 + 8 / n, lambda X, Y: sample_periodic(Hn, X, Y))
    ob = hc.new_mesh_object("CONC_Panel", verts, faces, coll("Hero"), uvs=uvs)
    m = bpy.data.materials.new("MAT_BoardFormedConcrete")
    nb = NB(m)
    out = nb.n("ShaderNodeOutputMaterial")
    bsdf = nb.n("ShaderNodeBsdfPrincipled")
    nb.link(bsdf.outputs["BSDF"], out.inputs["Surface"])
    uv = nb.n("ShaderNodeTexCoord").outputs["UV"]
    ta = nb.n("ShaderNodeTexImage", _image=hc.np_to_image("IMG_ConcAlbedo", A, 'Linear Rec.709'), _extension='REPEAT')
    tr = nb.n("ShaderNodeTexImage", _image=hc.np_to_image("IMG_ConcRough", R), _extension='REPEAT')
    nb.link(uv, ta.inputs["Vector"])
    nb.link(uv, tr.inputs["Vector"])
    nb.link(ta.outputs["Color"], bsdf.inputs["Base Color"])
    nb.link(tr.outputs["Color"], bsdf.inputs["Roughness"])
    hc.install_capture(m, ta.outputs["Color"], tr.outputs["Color"])
    ob.data.materials.append(m)
    caps = hc.ortho_capture(["albedo", "normal", "rough"], n, 0.0, 0.0, 1.0, 0.5, args.samples,
                            "/tmp/hyperreal_capture/concrete")
    alb, nrm, rough = caps["albedo"][..., :3], hc.normalize_normal_map(caps["normal"]), caps["rough"][..., 0]
    for name, arr in (("Albedo", alb), ("Normal", nrm)):
        hc.seam_report(arr, f"Concrete {name}")
    os.makedirs(STADIUM_DIR, exist_ok=True)
    hc.save_png(alb, os.path.join(STADIUM_DIR, "StadiumConcrete_Albedo.png"), srgb=True)
    hc.save_png(nrm, os.path.join(STADIUM_DIR, "StadiumConcrete_Normal.png"))
    hc.save_png(rough, os.path.join(STADIUM_DIR, "StadiumConcrete_Roughness.png"))
    os.makedirs(args.review, exist_ok=True)
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(args.review, "concrete_bake_source.blend"), compress=True)
    log(f"concrete stage done in {time.time() - t0:.0f}s")


# ================================================================================================== PREVIEW
def pbr_material(name, folder, prefix, tiles, ao=False, normal_strength=1.0, normal_folder=None):
    """Unity-equivalent PBR material from the baked PNGs (albedo sRGB, others Non-Color, OpenGL normal)."""
    m = bpy.data.materials.new(name)
    nb = NB(m)
    out = nb.n("ShaderNodeOutputMaterial")
    bsdf = nb.n("ShaderNodeBsdfPrincipled")
    nb.link(bsdf.outputs["BSDF"], out.inputs["Surface"])
    mapping = nb.n("ShaderNodeMapping")
    mapping.inputs["Scale"].default_value = (tiles[0], tiles[1], 1)
    nb.link(nb.n("ShaderNodeTexCoord").outputs["UV"], mapping.inputs["Vector"])

    def tex(suffix, cs):
        src = normal_folder if (suffix == "Normal" and normal_folder) else folder
        img = bpy.data.images.load(os.path.join(src, f"{prefix}_{suffix}.png"), check_existing=True)
        img.colorspace_settings.name = cs
        t = nb.n("ShaderNodeTexImage", _image=img, _interpolation='Cubic')
        nb.link(mapping.outputs["Vector"], t.inputs["Vector"])
        return t.outputs["Color"]

    alb = tex("Albedo", 'sRGB')
    if ao:   # URP applies occlusion to indirect light only; a light multiply approximates that here
        alb = nb.mix(float(ao), alb, tex("AO", 'Non-Color'), 'MULTIPLY')
    nb.link(alb, bsdf.inputs["Base Color"])
    nb.link(tex("Roughness", 'Non-Color'), bsdf.inputs["Roughness"])
    nm = nb.n("ShaderNodeNormalMap", Strength=normal_strength)
    nb.link(tex("Normal", 'Non-Color'), nm.inputs["Color"])
    nb.link(nm.outputs["Normal"], bsdf.inputs["Normal"])
    return m


def run_preview(args):
    os.makedirs(args.review, exist_ok=True)
    # ---- turf: 3x3 tiled plane (3 m x 3 m, one tile per metre), grazing sun ----
    sc = hc.reset_scene()
    verts = [(-1.5, -1.5, 0), (1.5, -1.5, 0), (1.5, 1.5, 0), (-1.5, 1.5, 0)]
    ob = hc.new_mesh_object("TURF_Tiled3x3", verts, [(0, 1, 2, 3)], coll("Hero"),
                            uvs=[(0, 0), (1, 0), (1, 1), (0, 1)], smooth=False)
    ob.data.materials.append(pbr_material("MAT_TurfBaked", TURF_SRC_DIR, "Turf_Blades", (3, 3), ao=0.35,
                                          normal_folder=TURF_DIR))
    add_daylight(sc, 10.0, 25.0, sun_energy=4.0, sky_strength=0.35)       # low sun ahead: grazing sheen
    add_camera(sc, (0.0, -1.45, 2.55), (0.0, 0.12, 0.0), 35, 0)
    tiled = os.path.join(args.review, "_turf_tiled.png")
    preview_render(sc, tiled, args.preview_samples)
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(args.review, "turf_preview.blend"), compress=True)
    macro = os.path.join(args.review, "_turf_macro_3d.png")
    panels = [tiled] + ([macro] if os.path.exists(macro) else [])
    hc.compose_rows(panels, os.path.join(args.review, "turf_macro_and_tiled.png"))

    # ---- concrete: stadium wall section with raking light ----
    sc = hc.reset_scene()
    W, Hh = 3.6, 2.4
    wall = hc.new_mesh_object("CONC_Wall", [(-W / 2, 0, 0), (W / 2, 0, 0), (W / 2, 0, Hh), (-W / 2, 0, Hh)],
                              [(0, 1, 2, 3)], coll("Hero"), uvs=[(0, 0), (1, 0), (1, 1), (0, 1)], smooth=False)
    wall.data.materials.append(pbr_material("MAT_ConcreteBaked", STADIUM_DIR, "StadiumConcrete",
                                            (W / 1.2, Hh / 1.2)))
    floor = hc.new_mesh_object("ENV_Floor", [(-4, -5, 0), (4, -5, 0), (4, 0.0, 0), (-4, 0.0, 0)], [(0, 1, 2, 3)],
                               coll("Foreground"), smooth=False)
    fm = bpy.data.materials.new("MAT_Asphalt")
    nb = NB(fm)
    o = nb.n("ShaderNodeOutputMaterial")
    b = nb.n("ShaderNodeBsdfPrincipled")
    nb.link(b.outputs["BSDF"], o.inputs["Surface"])
    noise = nb.n("ShaderNodeTexNoise", Scale=60.0, Detail=6.0)
    nb.link(nb.ramp(noise.outputs["Fac"], [(0.3, (0.045, 0.043, 0.040, 1)), (0.7, (0.075, 0.072, 0.068, 1))]),
            b.inputs["Base Color"])
    nb.link(nb.maprange(noise.outputs["Fac"], 0.3, 0.7, 0.9, 0.78), b.inputs["Roughness"])
    floor.data.materials.append(fm)
    add_daylight(sc, 52.0, 205.0, sun_energy=3.2, sky_strength=0.4)       # high front-left sun rakes the boards
    add_camera(sc, (0.75, -3.4, 1.45), (-0.05, 0.0, 1.10), 50, 5.6)
    preview_render(sc, os.path.join(args.review, "concrete_preview.png"), args.preview_samples)
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(args.review, "concrete_preview.blend"), compress=True)


if __name__ == "__main__":
    a = parse_args()
    if a.stage in ("turf", "all"):
        run_turf(a)
    if a.stage in ("concrete", "all"):
        run_concrete(a)
    if a.stage in ("preview", "all"):
        run_preview(a)
