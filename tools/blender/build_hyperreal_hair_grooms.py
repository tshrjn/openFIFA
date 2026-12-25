# SPDX-License-Identifier: AGPL-3.0-or-later
"""Hyperreal strand-card hair: Cycles-baked 2K strand atlas + 4 layered card grooms for Athlete.fbx.

Step 2A  atlas  : thousands of real 3D tapered Cycles hair curves (round 'THICK' fibres, per-strand melanin,
                  root->tip taper) arranged in 4 vertical strips, captured orthographically (one render pixel ==
                  one atlas texel, see hyperreal_capture.py) into
                    HairStrand_AlbedoAlpha.png  sRGB RGB + straight (un-premultiplied) coverage alpha
                    HairStrand_Normal.png       tangent-space OpenGL normals of the round fibres (u = across, v = along)
                    HairStrand_ID_AO.png        R per-strand random id, G root->tip (curve intercept),
                                                B depth x cavity AO, A coverage alpha
                  Strip layout (u ranges, v = 0 root .. 1 tip), identical to OpenFifaHair.shader's convention:
                    0.00-0.25 dense base clump | 0.25-0.50 medium lock | 0.50-0.75 wispy hairline | 0.75-1.00 tight curl
Step 2B  grooms : skull-hugging opaque scalp blocker (vertex colour a = 1 -> shader mirror-repeats its raw UVs in
                  strip 0 or 3) + 180-260 layered, cupped, curved alpha cards traced over the real Athlete skull
                  (ray-cast from the cranium centre, so they follow its exact shape) along a per-style flow field.
                  Vertex colours follow OpenFifaHair.shader: r root(0)->tip(1), g layer occlusion, b per-card random,
                  a 1 = solid cap / 0 = card. Meshes are exported in `head`-bone local space (same transform as
                  hair_styles.py), so they parent to the head bone with identity local transform.
Showcase        : 4 styles on the actual Athlete LOD0 head, Cycles AgX studio light.

Usage (repo root):
  blender -b --factory-startup --python tools/blender/build_hyperreal_hair_grooms.py -- \
      [--stage atlas|grooms|showcase|all] [--res 2048] [--samples 24]
"""
# NOTE: OpenFifa/Hair no longer mirror-repeats solid-cap UVs. ResolveHairUV now uses frac(u) * 0.21 + 0.02 and
# saturate(v) * 0.90 + 0.04, so the caps' u_rep/v_rep UVs and the tri() preview mapping below need updating before these
# grooms are wired into the game.
import argparse
import math
import os
import sys
import time

import bmesh
import bpy
import numpy as np
from mathutils import Matrix, Vector
from mathutils.bvhtree import BVHTree

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import hyperreal_capture as hc  # noqa: E402
from hyperreal_capture import NB, coll, log  # noqa: E402

REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))
# Not under Resources/: nothing loads the grooms at runtime yet, and Resources/ ships whole in the player.
HAIR_DIR = os.path.join(REPO, "OpenFifa/Assets/Art/Hyperreal/Hair")
ATHLETE = os.path.join(REPO, "OpenFifa/Assets/Art/Characters/Athlete/Athlete.fbx")
REVIEW_DEFAULT = os.path.expanduser("~/GameDev/review/blender-hyperreal/track_b")
STRIP_W = 0.25
STRIP_MARGIN = 0.006          # 12 px gutter per side so mip levels never bleed between strips


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument("--stage", default="all", choices=["atlas", "grooms", "showcase", "all"])
    p.add_argument("--res", type=int, default=2048)
    p.add_argument("--samples", type=int, default=24)
    p.add_argument("--seed", type=int, default=7331)
    p.add_argument("--review", default=REVIEW_DEFAULT)
    p.add_argument("--preview-samples", type=int, default=48)
    p.add_argument("--styles", default="")
    return p.parse_args(argv)


# ====================================================================================================== ATLAS
PX = 1.0 / 2048.0


def strip_x(col):
    return col * STRIP_W + STRIP_MARGIN, (col + 1) * STRIP_W - STRIP_MARGIN


def gen_straight_strip(rng, col, n, clumps, len_rng, r0_px, wave_amp, converge, z_layers=0.010, curvy=0.0):
    """Generic straight/wavy strip: strands grouped into clumps whose tips converge."""
    x0, x1 = strip_x(col)
    w = x1 - x0
    curves = []
    ccx = np.sort(x0 + w * (0.06 + 0.88 * rng.random(clumps)))
    for i in range(n):
        k = rng.integers(clumps)
        root_x = x0 + w * (0.02 + 0.96 * rng.random())
        tip_target = ccx[k] + rng.normal(0, w * 0.02)
        L = rng.uniform(*len_rng)
        npts = 28
        t = np.linspace(0, 1, npts)
        conv = converge * (t ** 1.6)
        x = root_x * (1 - conv) + tip_target * conv
        ph = rng.uniform(0, math.tau)
        fr = rng.uniform(1.2, 2.6)
        x = x + wave_amp * w * np.sin(math.tau * fr * t * L + ph) * (0.3 + t)
        x = x + curvy * w * np.sin(math.pi * t + ph) * t
        x = np.clip(x, x0 + 2 * PX, x1 - 2 * PX)
        y = 0.004 + t * L
        z = rng.uniform(0, z_layers) + 0.002 * np.sin(math.tau * t * fr + ph)
        r0 = rng.uniform(*r0_px) * PX
        r = r0 * (1.0 - 0.86 * t ** 1.4)
        curves.append((np.stack([x, y, z], 1), r))
    return curves


def gen_curly_strip(rng, col, n, len_rng, r0_px):
    """Tight coils: real 3D helices with per-strand pitch, radius, handedness and a wandering axis, grouped into
    coily locks (irregular, so the strip never reads as a regular chain-link pattern)."""
    x0, x1 = strip_x(col)
    w = x1 - x0
    curves = []
    locks = 9
    lx = x0 + w * (0.06 + 0.88 * (np.arange(locks) + rng.random(locks) * 0.7) / locks)
    for i in range(n):
        k = rng.integers(locks)
        axis_x = lx[k] + rng.normal(0, w * 0.05)
        L = rng.uniform(*len_rng)
        pitch = rng.uniform(0.010, 0.036)
        turns = L / pitch
        npts = int(22 * turns) + 10
        t = np.linspace(0, 1, npts)
        R = w * rng.uniform(0.010, 0.042) * (1.0 + rng.uniform(0.0, 0.8) * t)
        hand = rng.choice([-1.0, 1.0])
        ph = rng.uniform(0, math.tau)
        jitter = np.cumsum(rng.normal(0, 0.35, npts)) / np.sqrt(npts)          # uneven coil spacing
        ang = hand * (math.tau * turns * t + jitter) + ph
        wander = np.zeros(npts)
        for m in range(1, 4):
            wander += w * 0.035 / m * np.sin(math.pi * m * t * rng.uniform(0.7, 1.8) + rng.uniform(0, math.tau))
        x = axis_x + wander + R * np.cos(ang)
        z = 0.007 + R * np.sin(ang) + rng.uniform(-0.002, 0.002)
        y = 0.004 + t * L + R * 0.25 * np.sin(ang * 0.5)
        x = np.clip(x, x0 + 2 * PX, x1 - 2 * PX)
        r0 = rng.uniform(*r0_px) * PX
        r = r0 * (1.0 - 0.75 * t ** 1.6)
        curves.append((np.stack([x, y, z], 1), r))
    return curves


def build_atlas_curves(rng):
    strips = [
        # dense base clump: many fibres, near-opaque roots, tips thin out
        gen_straight_strip(rng, 0, 1250, 14, (0.78, 0.985), (1.05, 1.55), 0.010, 0.22),
        # medium lock: 2 S-curved locks converging to points
        gen_straight_strip(rng, 1, 700, 3, (0.70, 0.985), (1.0, 1.45), 0.016, 0.55, curvy=0.05),
        # wispy hairline transition: sparse, fine, varied lengths, slight divergence
        gen_straight_strip(rng, 2, 320, 9, (0.35, 0.97), (0.65, 1.05), 0.020, -0.12),
        # tight curly coils
        gen_curly_strip(rng, 3, 420, (0.55, 0.97), (1.0, 1.4)),
    ]
    return strips


def make_curves_object(name, curves, rng, collection):
    sizes = [len(p) for p, _ in curves]
    cd = bpy.data.hair_curves.new(name)
    cd.add_curves(sizes)
    pos = np.concatenate([p for p, _ in curves]).astype(np.float32)
    rad = np.concatenate([r for _, r in curves]).astype(np.float32)
    cd.position_data.foreach_set("vector", pos.ravel())
    ra = cd.attributes.get("radius") or cd.attributes.new("radius", 'FLOAT', 'POINT')
    ra.data.foreach_set("value", rad)
    n = len(curves)
    rid = rng.random(n).astype(np.float32)
    a = cd.attributes.new("strand_rand", 'FLOAT', 'CURVE')
    a.data.foreach_set("value", rid)
    # per-strand melanin: eumelanin brown with natural spread + a few lighter / greyer fibres (linear RGB)
    mel = np.clip(rng.normal(0.0, 1.0, n), -2.5, 2.5)
    base = np.array([0.072, 0.044, 0.027])[None, :] * np.exp(0.16 * mel)[:, None]
    odd = rng.random(n) < 0.04
    base[odd] = np.array([0.16, 0.125, 0.095]) * rng.uniform(0.8, 1.1, (odd.sum(), 1))
    c = cd.attributes.new("strand_col", 'FLOAT_VECTOR', 'CURVE')
    c.data.foreach_set("vector", base.astype(np.float32).ravel())
    ob = bpy.data.objects.new(name, cd)
    collection.objects.link(ob)
    return ob


def mat_strands():
    m = bpy.data.materials.new("MAT_HairFibre")
    nb = NB(m)
    out = nb.n("ShaderNodeOutputMaterial")
    hair = nb.n("ShaderNodeBsdfHairPrincipled")
    nb.link(hair.outputs[0], out.inputs["Surface"])
    info = nb.n("ShaderNodeHairInfo")
    col = nb.attr("strand_col").outputs["Vector"]
    rid = nb.attr("strand_rand").outputs["Fac"]
    inter = info.outputs["Intercept"]
    tipl = nb.maprange(inter, 0.4, 1.0, 1.0, 1.22)              # sun-bleached / thinner tips read lighter
    albedo = nb.mix(1.0, col, tipl, 'MULTIPLY')
    rootd = nb.maprange(inter, 0.0, 0.12, 0.82, 1.0)            # root shade
    albedo = nb.mix(1.0, albedo, rootd, 'MULTIPLY')
    pos = nb.n("ShaderNodeNewGeometry").outputs["Position"]
    sep = nb.n("ShaderNodeSeparateXYZ")
    nb.link(pos, sep.inputs[0])
    depth = nb.maprange(sep.outputs["Z"], -0.004, 0.018, 0.0, 1.0)
    ao = nb.n("ShaderNodeAmbientOcclusion", Distance=0.006)
    ao.samples = 4
    dao = nb.math('MULTIPLY', ao.outputs["AO"], nb.maprange(depth, 0.0, 1.0, 0.55, 1.0))
    hc.install_capture(m, albedo, 0.35, extra={"rid": rid, "rt": inter, "dao": dao}, ao_distance=0.006)
    return m


def dilate_rgb(rgb, alpha, iters=10):
    """Push colour into transparent texels (pull-push style) so mip-mapping never pulls in black halos."""
    filled = rgb * (alpha[..., None] > 0.02)
    w = (alpha > 0.02).astype(np.float32)
    acc_c, acc_w = filled.copy(), w.copy()
    for _ in range(iters):
        c_sum = acc_c.copy()
        w_sum = acc_w.copy()
        for dy, dx in ((1, 0), (-1, 0), (0, 1), (0, -1)):
            c_sum += np.roll(acc_c, (dy, dx), (0, 1))
            w_sum += np.roll(acc_w, (dy, dx), (0, 1))
        new_c = c_sum / np.maximum(w_sum, 1e-6)[..., None]
        hole = acc_w < 0.5
        acc_c[hole] = new_c[hole] * (w_sum[hole] > 0)[..., None]
        acc_w = np.maximum(acc_w, (w_sum > 0).astype(np.float32))
    mean = (rgb * alpha[..., None]).reshape(-1, 3).sum(0) / max(alpha.sum(), 1)
    acc_c[acc_w < 0.5] = mean
    return acc_c


def run_atlas(args):
    t0 = time.time()
    sc = hc.reset_scene()
    sc.cycles_curves.shape = 'THICK'
    sc.cycles_curves.subdivisions = 3
    rng = np.random.default_rng(args.seed)
    strips = build_atlas_curves(rng)
    m = mat_strands()
    total = 0
    for i, s in enumerate(strips):
        ob = make_curves_object(f"HAIR_Strip{i}", s, rng, coll("Hero"))
        ob.data.materials.append(m)
        total += len(s)
    log(f"atlas: {total} strands in 4 strips ({[len(s) for s in strips]}) built in {time.time() - t0:.0f}s")
    caps = hc.ortho_capture(["albedo", "normal", "rid", "rt", "dao"], args.res, 0.0, 0.0, 1.0, 1.0,
                            args.samples, "/tmp/hyperreal_capture/hair", transparent=True, filter_px=1.0)
    alpha = np.clip(caps["albedo"][..., 3], 0, 1)
    inv = 1.0 / np.maximum(alpha, 1e-4)

    def straight(c):
        return np.clip(c[..., :3] * inv[..., None], 0, 1)

    albedo = dilate_rgb(straight(caps["albedo"]), alpha)
    nrm = straight(caps["normal"])
    nrm = nrm * (alpha[..., None] > 0.02) + np.array([0.5, 0.5, 1.0]) * (alpha[..., None] <= 0.02)
    nrm[..., 0] = 0.5 + (nrm[..., 0] - 0.5) * 1.8      # fibres are 1-3 px wide: restore the cylinder's cross slope
    nrm = hc.normalize_normal_map(nrm)
    flat = np.array([0.5, 0.5, 1.0])
    nrm = nrm * np.clip(alpha * 1.5, 0, 1)[..., None] + flat * (1 - np.clip(alpha * 1.5, 0, 1))[..., None]
    cov = alpha > 0.02          # data channels: constant outside the fibres (compresses well, alpha masks them)
    rid = np.where(cov, straight(caps["rid"])[..., 0], 0.5)
    rt = np.where(cov, straight(caps["rt"])[..., 0], 1.0)
    dao = np.where(cov, straight(caps["dao"])[..., 0], 1.0)
    rgba = np.concatenate([albedo, alpha[..., None]], -1)
    hc.save_png(np.concatenate([hc.linear_to_srgb(albedo), alpha[..., None]], -1),
                os.path.join(HAIR_DIR, "HairStrand_AlbedoAlpha.png"), alpha=True)
    hc.save_png(nrm, os.path.join(HAIR_DIR, "HairStrand_Normal.png"))
    hc.save_png(np.stack([rid, rt, dao, alpha], -1), os.path.join(HAIR_DIR, "HairStrand_ID_AO.png"), alpha=True)
    for c in range(4):
        x0, x1 = int(c * 512 + 12), int((c + 1) * 512 - 12)
        a = alpha[:, x0:x1]
        log(f"strip {c}: coverage root {a[40:400].mean():.2f}, mid {a[900:1100].mean():.2f}, tip {a[1800:2000].mean():.2f}")
    os.makedirs(args.review, exist_ok=True)
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(args.review, "hair_atlas_source.blend"), compress=True)
    atlas_preview(args, rgba, nrm, np.stack([rid, rt, dao], -1))
    log(f"atlas stage done in {time.time() - t0:.0f}s")


def downsample(a, f):
    h, w = a.shape[:2]
    return a[:h - h % f, :w - w % f].reshape(h // f, f, w // f, f, -1).mean((1, 3))


def atlas_preview(args, rgba, nrm, idao):
    """Panels: albedo over grey | normal | ID/AO RGB | lit Cycles render of atlas-mapped cards."""
    f = 4
    a = downsample(rgba, f)
    bg = np.full(a[..., :3].shape, 0.42)
    p1 = hc.linear_to_srgb(a[..., :3] * a[..., 3:4]) + bg * (1 - a[..., 3:4])     # shown display-referred
    p2 = downsample(nrm, f)
    p3 = downsample(idao, f)
    card_png = os.path.join(args.review, "_hair_cards_render.png")
    render_atlas_cards(args, card_png)
    img = bpy.data.images.load(card_png)
    p4 = hc.img_array(img)[..., :3].copy()
    bpy.data.images.remove(img)
    panels = [np.ascontiguousarray(p) for p in (p1, p2, p3)]
    h = panels[0].shape[0]
    if p4.shape[0] != h:
        idx = np.arange(h) * p4.shape[0] // h  # nearest-neighbour resize of the square card render
        p4 = p4[idx][:, idx]
    canvas = np.concatenate(panels + [p4], axis=1)
    hc.save_png(canvas, os.path.join(args.review, "hair_atlas_preview.png"))


def hair_card_material(name, tint=(1.0, 1.0, 1.0), solid_strip=0.0):
    """Cycles mirror of OpenFifaHair: atlas albedo x tint, alpha-cut cards, anisotropic sheen along strands,
    and the shader's ResolveHairUV mirror-repeat for solid cap vertices (colour attribute alpha = 1)."""
    m = bpy.data.materials.new(name)
    nb = NB(m)
    out = nb.n("ShaderNodeOutputMaterial")
    bsdf = nb.n("ShaderNodeBsdfPrincipled")
    uv = nb.n("ShaderNodeUVMap")
    uv.uv_map = "UVMap"
    vc = nb.n("ShaderNodeVertexColor")
    vc.layer_name = "HairVC"
    sep = nb.n("ShaderNodeSeparateXYZ")
    nb.link(uv.outputs["UV"], sep.inputs[0])
    solid = nb.math('GREATER_THAN', vc.outputs["Alpha"], 0.5)

    def tri(v):
        fr = nb.math('FRACT', nb.math('MULTIPLY', v, 0.5))
        return nb.math('ABSOLUTE', nb.math('MULTIPLY_ADD', fr, 2.0, -1.0))

    off = nb.math('MULTIPLY', nb.math('GREATER_THAN', nb.n("ShaderNodeSeparateColor").outputs[0], 2.0), 0.0)
    su = nb.math('ADD', nb.math('MULTIPLY_ADD', tri(sep.outputs["X"]), 0.22, 0.015), solid_strip)
    sv = nb.math('MULTIPLY_ADD', tri(sep.outputs["Y"]), 0.88, 0.04)
    u = nb.math('ADD', nb.math('MULTIPLY', solid, su), nb.math('MULTIPLY', nb.math('SUBTRACT', 1.0, solid), sep.outputs["X"]))
    v = nb.math('ADD', nb.math('MULTIPLY', solid, sv), nb.math('MULTIPLY', nb.math('SUBTRACT', 1.0, solid), sep.outputs["Y"]))
    comb = nb.n("ShaderNodeCombineXYZ")
    nb.link(u, comb.inputs["X"])
    nb.link(v, comb.inputs["Y"])
    del off

    def tex(fn, cs):
        img = bpy.data.images.load(os.path.join(HAIR_DIR, fn), check_existing=True)
        img.colorspace_settings.name = cs
        img.alpha_mode = 'CHANNEL_PACKED'
        t = nb.n("ShaderNodeTexImage", _image=img, _interpolation='Cubic', _extension='EXTEND')
        nb.link(comb.outputs["Vector"], t.inputs["Vector"])
        return t

    ta = tex("HairStrand_AlbedoAlpha.png", 'sRGB')
    tn = tex("HairStrand_Normal.png", 'Non-Color')
    ti = tex("HairStrand_ID_AO.png", 'Non-Color')
    tsep = nb.n("ShaderNodeSeparateColor")
    nb.link(ti.outputs["Color"], tsep.inputs["Color"])
    col = nb.mix(1.0, ta.outputs["Color"], tint + (1.0,), 'MULTIPLY')
    occl = nb.math('MULTIPLY', nb.maprange(tsep.outputs["Blue"], 0, 1, 0.55, 1.0),
                   nb.maprange(vc.outputs["Color"], 0, 1, 0.6, 1.0))
    col = nb.mix(1.0, col, occl, 'MULTIPLY')
    nb.link(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.42
    bsdf.inputs["IOR"].default_value = 1.55
    for nm_, val in (("Anisotropic", 0.75), ("Anisotropic Rotation", 0.25)):
        if nm_ in bsdf.inputs:
            bsdf.inputs[nm_].default_value = val
    tang = nb.n("ShaderNodeTangent", _direction_type='UV_MAP')
    tang.uv_map = "UVMap"
    if "Tangent" in bsdf.inputs:
        nb.link(tang.outputs["Tangent"], bsdf.inputs["Tangent"])
    nmap = nb.n("ShaderNodeNormalMap", Strength=0.8)
    nmap.uv_map = "UVMap"
    nb.link(tn.outputs["Color"], nmap.inputs["Color"])
    nb.link(nmap.outputs["Normal"], bsdf.inputs["Normal"])
    alpha = nb.math('MAXIMUM', ta.outputs["Alpha"], solid)
    alpha = nb.math('MINIMUM', nb.math('MULTIPLY', alpha, 1.15), 1.0)
    transp = nb.n("ShaderNodeBsdfTransparent")
    mixs = nb.n("ShaderNodeMixShader")
    nb.link(alpha, mixs.inputs["Fac"])
    nb.link(transp.outputs[0], mixs.inputs[1])
    nb.link(bsdf.outputs[0], mixs.inputs[2])
    nb.link(mixs.outputs[0], out.inputs["Surface"])
    return m


def render_atlas_cards(args, path):
    """Four gently curved cards (one per strip) lit by key + rim, so the atlas is judged as hair, not as a map."""
    sc = hc.reset_scene()
    m = hair_card_material("MAT_CardPreview")
    for c in range(4):
        verts, faces, uvs, vcs = [], [], [], []
        nseg = 10
        x_c = (c - 1.5) * 0.055
        for j in range(nseg + 1):
            t = j / nseg
            y = 0.0
            z = 0.02 + t * 0.20
            bend = 0.03 * math.sin(math.pi * t * 0.8)
            for i, s in enumerate((-1, 1)):
                verts.append((x_c + s * 0.022, y - bend, z))
                uvs.append((c * STRIP_W + (0.0 if s < 0 else STRIP_W), t))
        for j in range(nseg):
            a = j * 2
            faces.append((a, a + 1, a + 3, a + 2))
        loop_uvs = [uvs[v] for f in faces for v in f]
        ob = hc.new_mesh_object(f"CARD_{c}", verts, faces, coll("Hero"), uvs=loop_uvs)
        ca = ob.data.color_attributes.new("HairVC", 'FLOAT_COLOR', 'CORNER')
        ca.data.foreach_set("color", np.tile([0.5, 1.0, 0.5, 0.0], len(loop_uvs)).astype(np.float32))
        ob.data.materials.append(m)
    bgm = bpy.data.materials.new("MAT_Backdrop")
    nb = NB(bgm)
    o = nb.n("ShaderNodeOutputMaterial")
    b = nb.n("ShaderNodeBsdfPrincipled", Roughness=0.8)
    b.inputs["Base Color"].default_value = (0.20, 0.205, 0.21, 1)
    nb.link(b.outputs[0], o.inputs["Surface"])
    bd = hc.new_mesh_object("ENV_Backdrop", [(-1, 0.35, -0.2), (1, 0.35, -0.2), (1, 0.35, 1.0), (-1, 0.35, 1.0)],
                            [(0, 1, 2, 3)], coll("Background"))
    bd.data.materials.append(bgm)
    studio_lights(sc, Vector((0, 0, 0.12)), scale=0.5)
    cam = bpy.data.cameras.new("CAM")
    cam.lens = 85
    co = bpy.data.objects.new("CAM_Hero", cam)
    coll("Cameras").objects.link(co)
    co.location = (0.0, -0.62, 0.14)
    hc.look_at(co, (0, 0, 0.12))
    cam.dof.use_dof = True
    cam.dof.focus_distance = 0.62
    cam.dof.aperture_fstop = 8
    sc.camera = co
    render_still(sc, path, args.preview_samples, (540, 540))


def studio_lights(sc, target, scale=1.0, key_k=5200, rim_boost=1.0):
    """Key (large soft, 45 deg) + fill + two rims: hair reads by its rim/back light."""
    def area(name, loc, size, energy, kelvin_rgb):
        ld = bpy.data.lights.new(name, 'AREA')
        ld.size = size
        ld.energy = energy
        ld.color = kelvin_rgb
        ob = bpy.data.objects.new(name, ld)
        coll("Lights").objects.link(ob)
        ob.location = loc
        hc.look_at(ob, target)
        return ob
    t = Vector(target)
    s = scale
    area("LGT_Key", t + Vector((-0.9, -1.0, 0.75)) * s, 0.9 * s, 140 * s * s, (1.0, 0.95, 0.90))
    area("LGT_Fill", t + Vector((1.1, -0.9, 0.15)) * s, 1.2 * s, 35 * s * s, (0.92, 0.96, 1.0))
    area("LGT_RimL", t + Vector((-0.8, 1.0, 0.55)) * s, 0.5 * s, 110 * s * s * rim_boost, (1.0, 0.97, 0.94))
    area("LGT_RimR", t + Vector((0.85, 0.9, 0.35)) * s, 0.5 * s, 80 * s * s * rim_boost, (0.95, 0.97, 1.0))
    w = bpy.data.worlds.new("W_Studio")
    w.color = (0.035, 0.036, 0.038)
    sc.world = w


def render_still(sc, path, samples, res):
    sc.render.resolution_x, sc.render.resolution_y = res
    sc.render.resolution_percentage = 100
    c = sc.cycles
    c.samples = samples
    c.use_adaptive_sampling = True
    c.use_denoising = True
    c.denoiser = 'OPENIMAGEDENOISE'
    c.max_bounces = 12
    c.diffuse_bounces = 3
    c.glossy_bounces = 3
    c.transparent_max_bounces = 64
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


# ===================================================================================================== HEAD
CRANIUM_C = Vector((0.0, -0.052, 1.738))


class Head:
    """Athlete LOD0 head surface: ray-cast from the cranium centre gives the exact skin surface in any direction
    (the ray leaves the skull before it could reach an ear, so ears never become snapping targets)."""

    def __init__(self, path):
        bpy.ops.import_scene.fbx(filepath=path)
        self.rig = bpy.data.objects["Armature"]
        self.lod0 = bpy.data.objects["Athlete_LOD0"]
        hb = self.rig.data.bones["head"]
        self.head_mat = self.rig.matrix_world @ hb.matrix_local
        self.inv_head = self.head_mat.inverted()
        me = self.lod0.data
        bm = bmesh.new()
        bm.from_mesh(me)
        bm.transform(self.lod0.matrix_world)
        doomed = [f for f in bm.faces if f.material_index != 0 or f.calc_center_median().z < 1.50]
        bmesh.ops.delete(bm, geom=doomed, context='FACES_ONLY')
        bmesh.ops.triangulate(bm, faces=bm.faces[:])
        self.bvh = BVHTree.FromBMesh(bm)
        # ear pinnae: the faces that stick out sideways beyond the cranium at ear height
        ear = bm.copy()
        ear.faces.ensure_lookup_table()
        drop = [f for f in ear.faces if not (abs(f.calc_center_median().x) > 0.074
                                             and 1.655 < f.calc_center_median().z < 1.765)]
        bmesh.ops.delete(ear, geom=drop, context='FACES_ONLY')
        self.ear_faces = len(ear.faces)
        self.ear_bvh = BVHTree.FromBMesh(ear)
        ear.free()
        bm.free()
        log(f"head bone origin {tuple(round(v, 4) for v in self.head_mat.translation)}")

    def surface(self, d):
        d = Vector(d).normalized()
        hit = self.bvh.ray_cast(CRANIUM_C, d, 0.3)
        if hit[0] is None:
            return CRANIUM_C + d * 0.09, d
        loc, nrm = hit[0], hit[1]
        if nrm.dot(d) < 0:
            nrm = -nrm
        n = (nrm * 0.6 + d * 0.4).normalized()
        return loc, n

    def push_out(self, p, min_off):
        """Guarantee a point sits at least `min_off` outside the skin (no scalp/ear penetration)."""
        loc, nrm, _, dist = self.bvh.find_nearest(p)
        if loc is None:
            return p
        out_dir = (p - loc)
        inside = out_dir.dot(nrm) < 0
        if inside or dist < min_off:
            return loc + nrm * min_off
        return p


def hairline_z(x, y, nape_z=1.655, forehead_z=1.782, temple_drop=0.0):
    """Anatomical hairline height (world Z) around the Athlete skull: high at the forehead, arched above
    the ears, low at the nape (tuned on the Athlete mesh; see hair_styles.py)."""
    ax = abs(x)
    t_back = hc_smooth(-0.125, 0.025, y)
    base_z = forehead_z * (1.0 - t_back) + nape_z * t_back
    recess = 0.007 * math.exp(-((ax - 0.044) / 0.018) ** 2) * (1.0 - hc_smooth(-0.11, -0.05, y))
    side_drop = temple_drop * hc_smooth(0.052, 0.072, ax) * (1.0 - hc_smooth(-0.085, -0.045, y))
    ear_arch = hc_smooth(0.050, 0.070, ax) * math.exp(-((y + 0.028) / 0.026) ** 2)
    z_min = base_z + recess - side_drop
    return max(z_min, 1.750 * ear_arch + z_min * (1.0 - ear_arch))


def hc_smooth(e0, e1, x):
    t = max(0.0, min(1.0, (x - e0) / max(e1 - e0, 1e-6)))
    return t * t * (3.0 - 2.0 * t)


def in_ear_zone(p, pad=0.006):
    return abs(p.x) > 0.062 - pad and -0.070 - pad < p.y < 0.008 + pad and p.z < 1.752 + pad


def fib_dirs(n):
    i = np.arange(n) + 0.5
    phi = np.arccos(1 - 2 * i / n)
    th = math.pi * (1 + 5 ** 0.5) * i
    return np.stack([np.cos(th) * np.sin(phi), np.sin(th) * np.sin(phi), np.cos(phi)], 1)


def tangentize(v, n):
    v = v - n * v.dot(n)
    return v.normalized() if v.length > 1e-8 else Vector((0, -1, 0)).cross(n).normalized()


# ==================================================================================================== GROOM
class Groom:
    def __init__(self, head, rng, name):
        self.h = head
        self.rng = rng
        self.name = name
        self.V, self.F, self.UV, self.VC = [], [], [], []   # UV & VC per face-corner
        self.cards = 0

    # ---------------------------------------------------------------- scalp blocker cap
    def add_cap(self, region, offset_fn, lon=30, lat=11, strip_b=0.0, u_rep=10.0, v_rep=3.0):
        """Opaque skull-hugging cap bounded by `region(p)`. Raw UVs are continuous; OpenFifaHair (and the
        preview material) mirror-repeat them inside strip 0 (b < 0.5) or strip 3 (b > 0.5)."""
        rows = []
        for j in range(lat + 1):
            row = []
            for i in range(lon + 1):
                az = (i / lon) * math.tau
                # march from crown down until we leave the region -> elevation limit for this azimuth
                lim = 0.0
                for k in range(1, 90):
                    el = k / 90 * math.pi * 0.92
                    d = Vector((math.sin(el) * math.sin(az), -math.sin(el) * math.cos(az), math.cos(el)))
                    p, _ = self.h.surface(d)
                    if not region(p):
                        break
                    lim = el
                el = (j / lat) * lim
                d = Vector((math.sin(el) * math.sin(az), -math.sin(el) * math.cos(az), math.cos(el)))
                p, n = self.h.surface(d)
                tl = j / lat
                off = 0.0009 + offset_fn(p, tl) * (1.0 - hc_smooth(0.7, 1.0, tl) * 0.8)
                row.append((p + n * off, (i / lon) * u_rep, tl * v_rep))
            rows.append(row)
        base = len(self.V)
        for row in rows:
            for p, _, _ in row:
                self.V.append(p)
        W = lon + 1
        for j in range(lat):
            for i in range(lon):
                a, b = base + j * W + i, base + j * W + i + 1
                c, d = base + (j + 1) * W + i + 1, base + (j + 1) * W + i
                if j == 0:
                    face = (a, d, c)
                    uvs = [(rows[j][i][1], rows[j][i][2]), (rows[j + 1][i][1], rows[j + 1][i][2]),
                           (rows[j + 1][i + 1][1], rows[j + 1][i + 1][2])]
                else:
                    face = (a, d, c, b)
                    uvs = [(rows[j][i][1], rows[j][i][2]), (rows[j + 1][i][1], rows[j + 1][i][2]),
                           (rows[j + 1][i + 1][1], rows[j + 1][i + 1][2]), (rows[j][i + 1][1], rows[j][i + 1][2])]
                self.F.append(face)
                self.UV.extend(uvs)
                self.VC.extend([(0.3, 0.8, strip_b, 1.0)] * len(face))

    # ---------------------------------------------------------------- strand cards
    def trace(self, d0, flow, length, nseg, lift, base_off=0.0025, gravity=0.0, stop_ears=True):
        p, n = self.h.surface(d0)
        pts, nrms = [p + n * base_off], [n]
        cur_dir = d0.normalized()
        travelled = 0.0
        step = length / nseg
        for s in range(nseg):
            t = (s + 1) / nseg
            f = tangentize(flow(p, n, t), n)
            if gravity:
                g = tangentize(Vector((0, 0, -1)), n)
                f = (f * (1 - gravity * t) + g * gravity * t).normalized()
            free = Vector(pts[-1]) + f * step
            # follow the skull: re-project the new point to the surface and lift it by lift(t)
            dn = (free - CRANIUM_C).normalized()
            ps, ns = self.h.surface(dn)
            q = ps + ns * (base_off + lift(t))
            q = self.h.push_out(q, base_off * 0.8)
            if stop_ears and in_ear_zone(q):
                break
            pts.append(q)
            nrms.append(ns)
            p, n = ps, ns
            travelled += step
        return pts, nrms

    def trace_free(self, start, direction, length, nseg, gravity, curl=0.0, rng=None):
        """Free-hanging strand (ponytail): starts at `start`, falls under gravity, never enters the head."""
        pts = [start]
        d = direction.normalized()
        step = length / nseg
        for s in range(nseg):
            t = (s + 1) / nseg
            d = (d * (1 - gravity) + Vector((0, 0, -1)) * gravity).normalized()
            if curl and rng is not None:
                d = (d + Vector(rng.normal(0, curl, 3))).normalized()
            q = pts[-1] + d * step
            q = self.h.push_out(q, 0.006)
            pts.append(q)
        nrms = [(p - CRANIUM_C).normalized() for p in pts]
        return pts, nrms

    def add_card(self, pts, nrms, width, strip, u_frac=1.0, cup=0.25, tilt=0.0, ao=1.0, v_max=1.0,
                 taper=0.35, rnd=None):
        if len(pts) < 2:
            return
        rnd = self.rng.random() if rnd is None else rnd
        x0, x1 = strip_x(strip)
        uw = (x1 - x0) * u_frac
        u0 = x0 + (x1 - x0 - uw) * self.rng.random()
        n = len(pts)
        base = len(self.V)
        for j in range(n):
            t = j / (n - 1)
            tan = (pts[min(j + 1, n - 1)] - pts[max(j - 1, 0)]).normalized()
            side = nrms[j].cross(tan).normalized()
            if tilt:
                side = (Matrix.Rotation(tilt, 3, tan) @ side).normalized()
            up = tan.cross(side).normalized()
            if up.dot(nrms[j]) < 0:
                up = -up
            w = width * (1.0 - taper * t ** 1.3) * 0.5
            c = pts[j]
            self.V.extend([c - side * w, c + up * (cup * w), c + side * w])
        for j in range(n - 1):
            t0, t1 = j / (n - 1) * v_max, (j + 1) / (n - 1) * v_max
            for k in range(2):
                a = base + j * 3 + k
                self.F.append((a, a + 3, a + 4, a + 1))
                ua, ub = u0 + uw * k * 0.5, u0 + uw * (k + 1) * 0.5
                self.UV.extend([(ua, t0), (ua, t1), (ub, t1), (ub, t0)])
                r0, r1 = j / (n - 1), (j + 1) / (n - 1)
                self.VC.extend([(r0, ao, rnd, 0.0), (r1, ao, rnd, 0.0), (r1, ao, rnd, 0.0), (r0, ao, rnd, 0.0)])
        self.cards += 1

    def add_ring(self, centre, axis, radius, tube, segs=12, sides=6, colour=(0.03, 0.03, 0.03)):
        """Hair-tie elastic (solid, opaque): torus around `axis`. Uses vertex colour a=1 (solid)."""
        axis = axis.normalized()
        a1 = axis.cross(Vector((0, 0, 1)))
        if a1.length < 1e-3:
            a1 = axis.cross(Vector((1, 0, 0)))
        a1.normalize()
        a2 = axis.cross(a1).normalized()
        base = len(self.V)
        for i in range(segs):
            th = i / segs * math.tau
            cdir = a1 * math.cos(th) + a2 * math.sin(th)
            for k in range(sides):
                ph = k / sides * math.tau
                self.V.append(centre + cdir * (radius + tube * math.cos(ph)) + axis * tube * math.sin(ph))
        for i in range(segs):
            for k in range(sides):
                a = base + i * sides + k
                b = base + i * sides + (k + 1) % sides
                c = base + ((i + 1) % segs) * sides + (k + 1) % sides
                d = base + ((i + 1) % segs) * sides + k
                self.F.append((a, b, c, d))
                self.UV.extend([(0.0, 0.0), (0.0, 0.2), (0.2, 0.2), (0.2, 0.0)])
                self.VC.extend([(0.2, 0.35, 0.0, 1.0)] * 4)

    def roots(self, n, region, jitter=0.6):
        """~n root directions spread evenly over the region (Fibonacci sphere, filtered, jittered)."""
        dirs = fib_dirs(int(n * 6))
        out = []
        for d in dirs:
            if d[2] < -0.35:
                continue
            p, _ = self.h.surface(d)
            if region(p):
                out.append(Vector(d) + Vector(self.rng.normal(0, 0.02 * jitter, 3)))
        self.rng.shuffle(out)
        return out[:n] if len(out) > n else out

    def to_mesh(self, min_clear=0.0012):
        # final guarantee: nothing below the skin (card edges sweep sideways over a curved skull)
        self.V = [self.h.push_out(Vector(v), min_clear) for v in self.V]
        me = bpy.data.meshes.new(self.name)
        me.from_pydata([tuple(v) for v in self.V], [], [tuple(f) for f in self.F])
        uvl = me.uv_layers.new(name="UVMap")
        uvl.data.foreach_set("uv", np.asarray(self.UV, np.float32).ravel())
        ca = me.color_attributes.new("HairVC", 'FLOAT_COLOR', 'CORNER')
        ca.data.foreach_set("color", np.asarray(self.VC, np.float32).ravel())
        me.polygons.foreach_set("use_smooth", np.ones(len(me.polygons), bool))
        me.update()
        return me


# --------------------------------------------------------------------------------------------- flow fields
def radial_flow(origin, swirl=0.0, swirl_r=0.05, bias=None, bias_w=0.0):
    origin = Vector(origin)

    def f(p, n, t):
        v = tangentize(p - origin, n)
        dist = (p - origin).length
        if swirl:
            s = swirl * math.exp(-(dist / swirl_r) ** 2)
            v = (v + n.cross(v) * s).normalized()
        if bias is not None:
            v = (v * (1 - bias_w) + Vector(bias) * bias_w).normalized()
        return v
    return f


WHORL = Vector((0.012, 0.030, 1.812))


def style_short_crop(g):
    """Modern textured crop: forward textured fringe from a crown whorl, short tapered sides, fade below."""
    top = lambda p: p.z > hairline_z(p.x, p.y) and (abs(p.x) < 0.058 or p.z > 1.79)
    hairr = lambda p: p.z > hairline_z(p.x, p.y, nape_z=1.672)
    fade = lambda p: hairr(p) and not top(p)

    def cap_off(p, tl):
        return 0.0045 * (1 - hc_smooth(0.5, 1.0, tl)) + (0.004 if top(p) else 0.0)
    g.add_cap(lambda p: p.z > hairline_z(p.x, p.y, nape_z=1.700, forehead_z=1.786) + 0.002, cap_off, strip_b=0.0)
    flow = radial_flow(WHORL, swirl=0.9, swirl_r=0.035, bias=(0, -1, -0.15), bias_w=0.25)
    # inner + mid layers on top
    for layer, (count, L, lift, w, ao) in enumerate([(70, (0.040, 0.055), 0.007, 0.022, 0.65),
                                                      (65, (0.045, 0.062), 0.012, 0.020, 0.85),
                                                      (45, (0.035, 0.055), 0.016, 0.016, 1.0)]):
        for d in g.roots(count, top):
            Ls = g.rng.uniform(*L)
            liftf = lambda t, lf=lift: lf * math.sin(min(t, 1.0) * math.pi * 0.62) * (0.7 + 0.6 * t)
            pts, nr = g.trace(d, flow, Ls, 4, liftf, base_off=0.003 + 0.002 * layer)
            g.add_card(pts, nr, w * g.rng.uniform(0.8, 1.2), 1 if layer < 2 else 0, u_frac=g.rng.choice([0.5, 1.0]),
                       cup=0.3, tilt=g.rng.normal(0, 0.35), ao=ao)
    # textured fringe: short choppy cards at the front hairline, pushed forward and slightly up
    for d in g.roots(26, lambda p: top(p) and p.y < -0.105):
        pts, nr = g.trace(d, lambda p, n, t: Vector((0.25 * g.rng.normal(), -1, 0.15)), g.rng.uniform(0.030, 0.045),
                          3, lambda t: 0.010 * t, base_off=0.008)
        g.add_card(pts, nr, 0.014, 2, u_frac=0.5, cup=0.2, tilt=g.rng.normal(0, 0.5), ao=1.0)
    # tapered sides & back: short, close, downward-back flow
    for d in g.roots(48, fade):
        pts, nr = g.trace(d, lambda p, n, t: Vector((0.0, 0.35, -1.0)), g.rng.uniform(0.016, 0.026), 3,
                          lambda t: 0.0015 * t, base_off=0.0022)
        g.add_card(pts, nr, 0.022, 0, u_frac=1.0, cup=0.1, ao=0.8, v_max=0.75, taper=0.2)


def style_curly_fade(g):
    """Tight natural curls on top with broken-up organic silhouette, high fade + clean temple line-up."""
    top = lambda p: p.z > max(hairline_z(p.x, p.y, forehead_z=1.778), 1.762) and (abs(p.x) < 0.064 or p.z > 1.79)
    fade = lambda p: p.z > hairline_z(p.x, p.y, nape_z=1.690, forehead_z=1.778) and not top(p)

    def cap_off(p, tl):
        return 0.010 * (1 - hc_smooth(0.35, 0.9, tl)) + 0.0015
    g.add_cap(lambda p: p.z > max(hairline_z(p.x, p.y, nape_z=1.700, forehead_z=1.778), 1.728), cap_off,
              strip_b=1.0)
    flow_up = radial_flow(Vector((0.0, -0.035, 1.80)))
    for layer, (count, L, lift, w) in enumerate([(80, (0.022, 0.032), 0.010, 0.020),
                                                  (80, (0.024, 0.036), 0.018, 0.019),
                                                  (70, (0.020, 0.032), 0.026, 0.017)]):
        for d in g.roots(count, top):
            rnd_dir = Vector(g.rng.normal(0, 1, 3))
            fl = lambda p, n, t, r=rnd_dir: (flow_up(p, n, t) * 0.5 + r.normalized() * 0.5)
            liftf = lambda t, lf=lift: lf * (0.45 + 0.55 * t)
            pts, nr = g.trace(d, fl, g.rng.uniform(*L), 4, liftf, base_off=0.004 + 0.003 * layer)
            g.add_card(pts, nr, w * g.rng.uniform(0.8, 1.25), 3, u_frac=g.rng.choice([0.5, 1.0]), cup=0.55,
                       tilt=g.rng.normal(0, 0.8), ao=0.6 + 0.2 * layer, taper=0.15)
    for d in g.roots(36, fade):
        pts, nr = g.trace(d, lambda p, n, t: Vector((0, 0.3, -1)), g.rng.uniform(0.010, 0.016), 2,
                          lambda t: 0.002 * t, base_off=0.0022)
        g.add_card(pts, nr, 0.018, 3, u_frac=0.5, cup=0.2, ao=0.75, v_max=0.6, taper=0.1)


PART_X = 0.032


def style_parted(g):
    """Classic athletic side part: hair sweeps away from a part line, swept layered fringe, tapered sides."""
    hairr = lambda p: p.z > hairline_z(p.x, p.y, nape_z=1.668)
    top = lambda p: hairr(p) and (abs(p.x) < 0.064 or p.z > 1.785)
    sides = lambda p: hairr(p) and not top(p)

    def cap_off(p, tl):
        return 0.0065 * (1 - hc_smooth(0.5, 1.0, tl)) + 0.002
    g.add_cap(lambda p: p.z > hairline_z(p.x, p.y, nape_z=1.690, forehead_z=1.785) + 0.002, cap_off, strip_b=0.0)

    def flow(p, n, t):
        side = 1.0 if p.x > PART_X else -1.0
        big = side < 0
        v = Vector((side * 1.0, 0.25 if not big else -0.30, -0.35 - 0.6 * t))
        if big and p.y < -0.08:                      # swept fringe: forward then across the forehead
            v = Vector((-0.9, -0.55, -0.25 - 0.4 * t))
        return v
    for layer, (count, L, lift, w, ao) in enumerate([(65, (0.050, 0.070), 0.006, 0.022, 0.65),
                                                      (65, (0.055, 0.080), 0.010, 0.020, 0.85),
                                                      (45, (0.050, 0.075), 0.013, 0.017, 1.0)]):
        for d in g.roots(count, lambda p: top(p) and abs(p.x - PART_X) > 0.004):
            liftf = lambda t, lf=lift: lf * math.sin(min(t, 1) * math.pi * 0.55)
            pts, nr = g.trace(d, flow, g.rng.uniform(*L), 5, liftf, base_off=0.003 + 0.0018 * layer)
            g.add_card(pts, nr, w * g.rng.uniform(0.85, 1.15), 1 if layer < 2 else 0,
                       u_frac=g.rng.choice([0.5, 1.0]), cup=0.3, tilt=g.rng.normal(0, 0.25), ao=ao)
    for d in g.roots(46, sides):
        pts, nr = g.trace(d, lambda p, n, t: Vector((0, 0.45, -1)), g.rng.uniform(0.020, 0.032), 3,
                          lambda t: 0.002 * t, base_off=0.0025)
        g.add_card(pts, nr, 0.022, 0, cup=0.12, ao=0.8, v_max=0.8, taper=0.25)
    # wispy hairline cards soften the forehead edge of the cap
    for d in g.roots(16, lambda p: hairr(p) and p.y < -0.11 and p.z < 1.80):
        pts, nr = g.trace(d, flow, 0.022, 2, lambda t: 0.003 * t, base_off=0.0025)
        g.add_card(pts, nr, 0.016, 2, u_frac=0.5, cup=0.1, ao=1.0)


GATHER = Vector((0.0, 0.058, 1.792))


def style_tied(g):
    """Pulled-back athletic ponytail: sleek scalp flow to a high tie, elastic band, layered tail, flyaways."""
    hairr = lambda p: p.z > hairline_z(p.x, p.y, nape_z=1.650, forehead_z=1.782)

    def cap_off(p, tl):
        return 0.0030
    g.add_cap(lambda p: p.z > hairline_z(p.x, p.y, nape_z=1.660, forehead_z=1.784) + 0.001, cap_off, strip_b=0.0,
              u_rep=14.0)

    def flow(p, n, t):
        return (GATHER - p)
    for layer, (count, lift, w, ao) in enumerate([(60, 0.0015, 0.024, 0.7), (52, 0.0035, 0.020, 1.0)]):
        for d in g.roots(count, lambda p: hairr(p) and (p - GATHER).length > 0.03):
            p0, _ = g.h.surface(d)
            L = max((GATHER - p0).length * 0.95, 0.02)
            pts, nr = g.trace(d, flow, L, 5, lambda t, lf=lift: lf * (1.0 + 0.5 * t), base_off=0.0026 + 0.0012 * layer,
                              stop_ears=True)
            g.add_card(pts, nr, w * g.rng.uniform(0.85, 1.15), 0 if layer == 0 else 1, u_frac=1.0, cup=0.12,
                       ao=ao, v_max=0.55, taper=0.15)
    # elastic tie
    tie_c = GATHER + Vector((0, 0.010, 0.002))
    axis = Vector((0, 1.0, -0.35)).normalized()
    g.add_ring(tie_c, axis, 0.0115, 0.0042)
    # ponytail: layered long cards from the tie, falling down the back with an S-curve
    for i in range(46):
        a = g.rng.random() * math.tau
        r = 0.006 * math.sqrt(g.rng.random())
        a1 = Vector((1, 0, 0))
        a2 = axis.cross(a1).normalized()
        start = tie_c + axis * 0.006 + (a1 * math.cos(a) + a2 * math.sin(a)) * r
        d0 = (axis + Vector(g.rng.normal(0, 0.18, 3))).normalized()
        pts, nr = g.trace_free(start, d0, g.rng.uniform(0.15, 0.21), 8, gravity=0.24, curl=0.05, rng=g.rng)
        side = Vector((1, 0, 0))
        nr = [side.cross((pts[min(j + 1, len(pts) - 1)] - pts[max(j - 1, 0)]).normalized()).normalized()
              for j in range(len(pts))]
        nr = [Matrix.Rotation(a, 3, (pts[-1] - pts[0]).normalized()) @ v for v in nr]
        g.add_card(pts, nr, g.rng.uniform(0.016, 0.024), 1 if i % 3 else 0, u_frac=1.0, cup=0.35, ao=0.6 + 0.4 * (r / 0.006),
                   taper=0.6)
    # sleek-but-real hairline flyaways (front + temples), wispy strip
    for d in g.roots(18, lambda p: hairr(p) and p.z < hairline_z(p.x, p.y, forehead_z=1.782) + 0.012):
        pts, nr = g.trace(d, lambda p, n, t: (GATHER - p) + Vector(g.rng.normal(0, 0.03, 3)), 0.03, 2,
                          lambda t: 0.004 * t, base_off=0.003)
        g.add_card(pts, nr, 0.012, 2, u_frac=0.5, cup=0.05, tilt=g.rng.normal(0, 0.6), ao=1.0, v_max=0.9)


STYLES = {
    "Hair_ShortCrop_Pro": (style_short_crop, (0.115, 0.075, 0.048)),
    "Hair_CurlyFade_Pro": (style_curly_fade, (0.035, 0.026, 0.020)),
    "Hair_Parted_Pro": (style_parted, (0.30, 0.20, 0.11)),
    "Hair_Tied_Pro": (style_tied, (0.20, 0.10, 0.055)),
}


def build_groom(head, name, fn, seed):
    g = Groom(head, np.random.default_rng(seed), name)
    fn(g)
    return g


def export_groom(head, g, out_dir):
    """Write `head`-bone-local FBX (same transform as hair_styles.py: Unity +Y up, +Z forward, identity local)."""
    me = g.to_mesh()
    tris = sum(len(p.vertices) - 2 for p in me.polygons)
    exp = me.copy()
    exp.name = g.name
    for v in exp.vertices:
        p_hb = head.inv_head @ v.co
        v.co = Vector((p_hb.x, -p_hb.z, p_hb.y))
    exp.update()
    mat = bpy.data.materials.new("M_Hair")
    exp.materials.append(mat)
    ob = bpy.data.objects.new(g.name, exp)
    bpy.context.scene.collection.objects.link(ob)
    bpy.ops.object.select_all(action='DESELECT')
    ob.select_set(True)
    bpy.context.view_layer.objects.active = ob
    os.makedirs(out_dir, exist_ok=True)
    path = os.path.join(out_dir, f"{g.name}.fbx")
    bpy.ops.export_scene.fbx(filepath=path, use_selection=True, object_types={'MESH'}, apply_unit_scale=True,
                             apply_scale_options='FBX_SCALE_UNITS', axis_forward='-Z', axis_up='Y',
                             bake_space_transform=True, use_mesh_modifiers=False, mesh_smooth_type='OFF',
                             use_tspace=True, use_triangles=False, colors_type='LINEAR', bake_anim=False,
                             path_mode='STRIP', embed_textures=False)
    bpy.data.objects.remove(ob)
    bpy.data.meshes.remove(exp)
    log(f"wrote {path}: {g.cards} cards, {len(me.vertices)} verts, {tris} tris, {os.path.getsize(path) / 1e6:.2f} MB")
    return me, tris


def check_groom(head, me, name):
    """Report scalp penetration and ear clearance for the world-space groom."""
    inside, near_ear, min_d, min_ear = 0, 0, 1.0, 1.0
    for v in me.vertices:
        loc, nrm, _, dist = head.bvh.find_nearest(v.co)
        if loc is None:
            continue
        if (v.co - loc).dot(nrm) < 0:
            inside += 1
        min_d = min(min_d, dist)
        e = head.ear_bvh.find_nearest(v.co)
        if e[0] is not None:
            min_ear = min(min_ear, e[3])
            near_ear += e[3] < 0.002
    log(f"check {name}: verts inside skin {inside}, min skin clearance {min_d * 1000:.2f} mm, "
        f"verts <2 mm from ear pinna {near_ear} (min {min_ear * 1000:.1f} mm, {head.ear_faces} pinna faces)")
    return inside, near_ear


def run_grooms(args, head=None, styles=None):
    t0 = time.time()
    if head is None:
        hc.reset_scene()
        head = Head(ATHLETE)
    meshes = {}
    for i, (name, (fn, tint)) in enumerate(STYLES.items()):
        if styles and name not in styles:
            continue
        g = build_groom(head, name, fn, args.seed + 101 * i)
        me, tris = export_groom(head, g, HAIR_DIR)
        check_groom(head, me, name)
        meshes[name] = (me, tris, tint)
    log(f"grooms done in {time.time() - t0:.0f}s")
    return head, meshes


# ================================================================================================= SHOWCASE
def skin_material(name, rgb):
    m = bpy.data.materials.new(name)
    nb = NB(m)
    o = nb.n("ShaderNodeOutputMaterial")
    b = nb.n("ShaderNodeBsdfPrincipled")
    nb.link(b.outputs[0], o.inputs["Surface"])
    noise = nb.n("ShaderNodeTexNoise", Scale=900.0, Detail=4.0)
    bump = nb.n("ShaderNodeBump", Strength=0.08, Distance=0.0003)
    nb.link(noise.outputs["Fac"], bump.inputs["Height"])
    nb.link(bump.outputs["Normal"], b.inputs["Normal"])
    blot = nb.n("ShaderNodeTexNoise", Scale=40.0, Detail=3.0)
    col = nb.mix(nb.maprange(blot.outputs["Fac"], 0.3, 0.7, 0.0, 0.25), rgb + (1.0,),
                 (rgb[0] * 1.08, rgb[1] * 0.9, rgb[2] * 0.88, 1.0))
    nb.link(col, b.inputs["Base Color"])
    nb.link(nb.maprange(noise.outputs["Fac"], 0.3, 0.7, 0.38, 0.52), b.inputs["Roughness"])
    b.inputs["Subsurface Weight"].default_value = 0.25
    b.inputs["Subsurface Radius"].default_value = (1.0, 0.25, 0.12)
    b.inputs["Subsurface Scale"].default_value = 0.008
    return m


def eye_material():
    m = bpy.data.materials.new("MAT_Eye")
    nb = NB(m)
    o = nb.n("ShaderNodeOutputMaterial")
    b = nb.n("ShaderNodeBsdfPrincipled", Roughness=0.05)
    b.inputs["Base Color"].default_value = (0.25, 0.22, 0.2, 1)
    nb.link(b.outputs[0], o.inputs["Surface"])
    return m


SKINS = {
    "Hair_ShortCrop_Pro": (0.62, 0.42, 0.32),
    "Hair_CurlyFade_Pro": (0.20, 0.115, 0.075),
    "Hair_Parted_Pro": (0.70, 0.50, 0.40),
    "Hair_Tied_Pro": (0.42, 0.26, 0.17),
}


def run_showcase(args, head, meshes):
    sc = bpy.context.scene
    for c in ("Hero", "Lights", "Cameras", "Background"):
        if c not in bpy.data.collections:
            col = bpy.data.collections.new(c)
            sc.collection.children.link(col)
    for o in list(bpy.data.objects):
        if o.name.startswith(("Athlete_LOD1", "Athlete_LOD2")):
            bpy.data.objects.remove(o)
    body = head.lod0
    eyes = eye_material()
    cells = []
    for name, (me, tris, tint) in meshes.items():
        for o in list(coll("Hero").objects) + list(coll("Lights").objects) + list(coll("Cameras").objects):
            bpy.data.objects.remove(o)
        skin = skin_material(f"MAT_Skin_{name}", SKINS[name])
        body.data.materials.clear()
        body.data.materials.append(skin)
        body.data.materials.append(eyes)
        hm = hair_card_material(f"MAT_Hair_{name}", tint=tuple(v / 0.072 * 0.9 for v in tint),
                                solid_strip=0.75 if "Curly" in name else 0.0)
        # two views: 3/4 front (left) and 3/4 back (right); duplicate the head with linked data
        for k, (dx, rot) in enumerate(((-0.13, math.radians(-35)), (0.13, math.radians(150)))):
            pivot = bpy.data.objects.new(f"PIV_{k}", None)
            coll("Hero").objects.link(pivot)
            pivot.location = (dx, 0, 0)
            pivot.rotation_euler = (0, 0, rot)
            b = bpy.data.objects.new(f"HEAD_{k}", body.data)
            coll("Hero").objects.link(b)
            b.parent = pivot
            b.location = (0, 0.05, 0)
            hob = bpy.data.objects.new(f"HAIR_{k}", me)
            coll("Hero").objects.link(hob)
            hob.parent = pivot
            hob.location = (0, 0.05, 0)
            if not me.materials:
                me.materials.append(hm)
            else:
                me.materials[0] = hm
        if "ENV_Backdrop" not in bpy.data.objects:
            bgm = bpy.data.materials.new("MAT_Backdrop")
            nb = NB(bgm)
            o = nb.n("ShaderNodeOutputMaterial")
            bb = nb.n("ShaderNodeBsdfPrincipled", Roughness=0.85)
            bb.inputs["Base Color"].default_value = (0.16, 0.165, 0.17, 1)
            nb.link(bb.outputs[0], o.inputs["Surface"])
            bd = hc.new_mesh_object("ENV_Backdrop", [(-3, 1.2, 0.8), (3, 1.2, 0.8), (3, 1.2, 2.8), (-3, 1.2, 2.8)],
                                    [(0, 1, 2, 3)], coll("Background"))
            bd.data.materials.append(bgm)
        studio_lights(sc, Vector((0, 0.0, 1.74)), scale=1.0)
        cam = bpy.data.cameras.new("CAM")
        cam.lens = 85
        cam.sensor_width = 36
        co = bpy.data.objects.new("CAM_Hero", cam)
        coll("Cameras").objects.link(co)
        co.location = (0.0, -1.55, 1.79)
        cam.dof.use_dof = True
        cam.dof.focus_distance = hc.look_at(co, (0.0, 0.0, 1.715))
        cam.dof.aperture_fstop = 8.0
        cam.dof.aperture_blades = 7
        sc.camera = co
        path = os.path.join(args.review, f"_showcase_{name}.png")
        render_still(sc, path, args.preview_samples, (960, 540))
        cells.append(path)
    hc.compose_grid(cells, 2, os.path.join(args.review, "hair_grooms_showcase.png"))
    bpy.ops.file.pack_all()
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(args.review, "hair_grooms_showcase.blend"), compress=True)


if __name__ == "__main__":
    a = parse_args()
    if a.stage in ("atlas", "all"):
        run_atlas(a)
    if a.stage in ("grooms", "showcase", "all"):
        sel = [s for s in a.styles.split(",") if s]
        if set(sel) - set(STYLES):
            sys.exit(f"unknown --styles {sorted(set(sel) - set(STYLES))}; choose from {sorted(STYLES)}")
        head, meshes = run_grooms(a, styles=sel)
        if a.stage in ("showcase", "all"):
            run_showcase(a, head, meshes)
