"""Procedural 3D hair generator for Athlete.fbx (Blender 5.2, headless).

Generates 7 UV-mapped 3D hair meshes (layered skull-hugging base caps + multi-layered tapered hair-strand cards
and sculpted braid/ponytail geometry) positioned in the exact `head`-bone local space of
`OpenFifa/Assets/Art/Characters/Athlete/Athlete.fbx`, and exports them to `OpenFifa/Assets/Resources/Hair/`:

  - Hair_BuzzFade.fbx
  - Hair_ShortCrop.fbx
  - Hair_Parted.fbx
  - Hair_Curly.fbx
  - Hair_Afro.fbx
  - Hair_Braids.fbx
  - Hair_LongTied.fbx

UV convention: `u` spans across the strand/card width (`0..1`), `v` runs monotonically from `0` (root at scalp)
to `1` (tapered tip) so `OpenFifa/Hair` can perform alpha-clipped strand tapering, root-to-tip AO darkening,
and Kajiya-Kay / Marschner anisotropic specular highlights along the tangent/bitangent frame.

Usage (from repo root):
  blender -b --factory-startup --python tools/blender/hair_styles.py
"""
import argparse
import math
import os
import random
import sys

import bmesh
import bpy
from mathutils import Matrix, Vector
from mathutils.bvhtree import BVHTree

CRANIUM_CENTER = Vector((0.0, -0.050, 1.742))


def log(*a):
    print("[hair]", *a, flush=True)


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument("--athlete", default="OpenFifa/Assets/Art/Characters/Athlete/Athlete.fbx")
    p.add_argument("--out-dir", default="OpenFifa/Assets/Resources/Hair")
    return p.parse_args(argv)


def smoothstep(edge0, edge1, x):
    t = max(0.0, min(1.0, (x - edge0) / max(edge1 - edge0, 1e-6)))
    return t * t * (3.0 - 2.0 * t)


def load_athlete_skull_bvh(athlete_path):
    """Import Athlete.fbx and build a BVHTree of the cranium/head excluding eyeballs and ear pinnae."""
    bpy.ops.wm.read_factory_settings(use_empty=True)
    sc = bpy.context.scene
    sc.unit_settings.system = 'METRIC'
    sc.unit_settings.scale_length = 1.0

    bpy.ops.import_scene.fbx(filepath=os.path.abspath(athlete_path))
    rig = bpy.data.objects["Armature"]
    lod0 = bpy.data.objects["Athlete_LOD0"]
    head_bone = rig.data.bones["head"]
    inv_head = head_bone.matrix_local.inverted()

    me = lod0.data
    bm = bmesh.new()
    bm.from_mesh(me)
    bm.faces.ensure_lookup_table()
    # Keep only M_Body faces in the upper neck/head region (z > 1.56), excluding protruding ear pinnae
    # so hair wraps over the mastoid/temporal bone above/behind the ear without snapping onto the outer ear.
    doomed = []
    for f in bm.faces:
        if f.material_index != 0:
            doomed.append(f)
            continue
        c = f.calc_center_median()
        if c.z < 1.56:
            doomed.append(f)
            continue
        if abs(c.x) > 0.0725 and -0.048 < c.y < -0.012 and 1.670 < c.z < 1.744:
            doomed.append(f)
    bmesh.ops.delete(bm, geom=doomed, context='FACES_ONLY')
    loose = [v for v in bm.verts if not v.link_faces]
    bmesh.ops.delete(bm, geom=loose, context='VERTS')
    bmesh.ops.triangulate(bm, faces=bm.faces[:])
    bvh = BVHTree.FromBMesh(bm)
    bm.free()

    return bvh, inv_head


def snap_to_skull(bvh, pt, offset=0.002):
    """Project `pt` onto the skull BVH along outward radial direction from CRANIUM_CENTER."""
    loc, nrm, _, _ = bvh.find_nearest(pt)
    if loc is None:
        return pt, (pt - CRANIUM_CENTER).normalized()
    out_dir = (loc - CRANIUM_CENTER)
    if out_dir.length > 1e-6:
        out_dir.normalize()
    else:
        out_dir = Vector((0.0, 0.0, 1.0))
    if nrm is None or nrm.dot(out_dir) < 0.2:
        nrm = out_dir
    else:
        nrm = (nrm * 0.7 + out_dir * 0.3).normalized()
    return loc + nrm * offset, nrm


def hairline_z(x, y, style_nape_z=1.650, forehead_z=1.781, temple_drop=0.0):
    """Anatomical hairline height (world Z) around the Athlete skull: high at forehead, arched above ears,
    low at occiput/nape."""
    ax = abs(x)
    # Front-to-back parameter: 0 at front (-0.145), 1 at back (+0.050).
    t_back = smoothstep(-0.125, 0.025, y)
    base_z = forehead_z * (1.0 - t_back) + style_nape_z * t_back
    # Slight widow's peak / temple recess at |x| ~ 0.045 in front, dropping slightly into temple corner if requested.
    recess = 0.007 * math.exp(-((ax - 0.044) / 0.018) ** 2) * (1.0 - smoothstep(-0.11, -0.05, y))
    side_drop = temple_drop * smoothstep(0.052, 0.072, ax) * (1.0 - smoothstep(-0.085, -0.045, y))
    # Arch cleanly above ear pinna (y in -0.050..-0.008, |x| > 0.055).
    ear_arch = smoothstep(0.052, 0.072, ax) * math.exp(-((y + 0.030) / 0.022) ** 2)
    z_min = base_z + recess - side_drop
    z_min = max(z_min, 1.745 * ear_arch + z_min * (1.0 - ear_arch))
    return z_min


def add_skull_cap(bm, uv_layer, bvh, offset_fn, nape_z=1.652, forehead_z=1.781, temple_drop=0.0,
                  lon=36, lat=20, v_max=0.32, u_tiles=6.0):
    """Build a skull-hugging base cap mesh with clean UV flow (v=0 crown -> v=v_max perimeter/hairline)
    so the root under-cap is opaque against scalp poke-through and feathers at the hairline."""
    grid = []
    # Sample spherical grid around CRANIUM_CENTER, stopping cleanly on the hairline boundary.
    for j in range(lat + 1):
        t_lat = j / lat  # 0 at crown, 1 at hairline perimeter
        row = []
        for i in range(lon + 1):
            theta = (i / lon) * math.tau
            sx = math.sin(theta)
            sy = -math.cos(theta)  # 0 -> -Y front, pi -> +Y back
            # Find hairline elevation for this azimuth by marching phi down until z <= hairline_z.
            phi_max = math.pi * 0.78
            for step in range(32):
                phi_test = (step / 31.0) * math.pi * 0.85
                d = Vector((math.sin(phi_test) * sx, math.sin(phi_test) * sy, math.cos(phi_test)))
                p_ray = CRANIUM_CENTER + d * 0.14
                surf, _ = snap_to_skull(bvh, p_ray, 0.0)
                hz = hairline_z(surf.x, surf.y, nape_z, forehead_z, temple_drop)
                if surf.z <= hz and step > 3:
                    phi_max = phi_test
                    break
            phi = t_lat * phi_max
            d = Vector((math.sin(phi) * sx, math.sin(phi) * sy, math.cos(phi)))
            # Taper thickness smoothly to 0.0005m right at the hairline perimeter.
            edge_taper = 1.0 - smoothstep(0.75, 1.0, t_lat)
            off = 0.0005 + offset_fn(d, t_lat) * edge_taper
            p_world, _ = snap_to_skull(bvh, CRANIUM_CENTER + d * 0.14, off)
            # Push slightly outside ear pinna if near ear zone.
            if abs(p_world.x) > 0.072 and -0.048 < p_world.y < -0.012 and p_world.z < 1.746:
                p_world.z = 1.746
                p_world, _ = snap_to_skull(bvh, p_world, off)
            v = bm.verts.new(p_world)
            row.append((v, i / lon * u_tiles, t_lat * v_max))
        grid.append(row)

    for j in range(lat):
        for i in range(lon):
            v00, u00, w00 = grid[j][i]
            v10, u10, w10 = grid[j][i + 1]
            v01, u01, w01 = grid[j + 1][i]
            v11, u11, w11 = grid[j + 1][i + 1]
            if j == 0:
                # Triangle fan at crown apex (avoid zero-area degenerate quads).
                f = bm.faces.new((v00, v01, v11))
                f.smooth = True
                for lp, uv in zip(f.loops, ((u00, w00), (u01, w01), (u11, w11))):
                    lp[uv_layer].uv = uv
            else:
                f = bm.faces.new((v00, v01, v11, v10))
                f.smooth = True
                for lp, uv in zip(f.loops, ((u00, w00), (u01, w01), (u11, w11), (u10, w10))):
                    lp[uv_layer].uv = uv


def add_strand_card(bm, uv_layer, points, widths, side_dirs, u_range=(0.0, 1.0), cross_segs=2, arch_cup=0.0):
    """Create a smooth multi-segment curved hair-strand card along `points` (v=0 root -> v=1 tip)
    with width profile `widths` and optional transverse cupping `arch_cup` for 3D volume."""
    n = len(points)
    grid = []
    u0, u1 = u_range
    for j in range(n):
        t_v = j / (n - 1)
        p = points[j]
        s = side_dirs[j]
        w = widths[j]
        # Normal perpendicular to tangent and side vector for slight arch lift in card center.
        if j < n - 1:
            tan = (points[j + 1] - p).normalized()
        else:
            tan = (p - points[j - 1]).normalized()
        nrm = s.cross(tan).normalized()
        row = []
        for k in range(cross_segs + 1):
            t_u = k / cross_segs  # 0..1 across width
            signed_u = t_u * 2.0 - 1.0
            cup = arch_cup * (1.0 - signed_u * signed_u) * (1.0 - 0.5 * t_v)
            pos = p + s * (signed_u * 0.5 * w) + nrm * cup
            v = bm.verts.new(pos)
            row.append((v, u0 + (u1 - u0) * t_u, t_v))
        grid.append(row)

    for j in range(n - 1):
        for k in range(cross_segs):
            v00, a00, b00 = grid[j][k]
            v10, a10, b10 = grid[j][k + 1]
            v01, a01, b01 = grid[j + 1][k]
            v11, a11, b11 = grid[j + 1][k + 1]
            f = bm.faces.new((v00, v01, v11, v10))
            f.smooth = True
            for lp, uv in zip(f.loops, ((a00, b00), (a01, b01), (a11, b11), (a10, b10))):
                lp[uv_layer].uv = uv


def add_braid_tube(bm, uv_layer, points, radii, radial_segs=7, pinch_bumps=12):
    """Create a sculpted 3D braid/dread tube along `points` with subtle braided segment undulation
    and clean UVs (u around circumference, v=0 root -> v=1 tapered tip)."""
    n = len(points)
    rings = []
    prev_up = Vector((0.0, 0.0, 1.0))
    for j in range(n):
        t_v = j / (n - 1)
        p = points[j]
        tan = (points[min(j + 1, n - 1)] - points[max(j - 1, 0)]).normalized()
        if abs(tan.dot(prev_up)) > 0.94:
            prev_up = Vector((1.0, 0.0, 0.0))
        side = tan.cross(prev_up).normalized()
        up = side.cross(tan).normalized()
        prev_up = up
        r_base = radii[j]
        ring = []
        for k in range(radial_segs + 1):
            t_u = k / radial_segs
            ang = t_u * math.tau
            # Interlocking braid/twist bulge modulation along length and circumference.
            bulge = 1.0 + 0.14 * math.sin(t_v * pinch_bumps * math.pi + ang * 2.0)
            r = r_base * bulge
            pos = p + (side * math.cos(ang) + up * math.sin(ang)) * r
            v = bm.verts.new(pos)
            ring.append((v, t_u, t_v))
        rings.append(ring)

    for j in range(n - 1):
        for k in range(radial_segs):
            v00, a00, b00 = rings[j][k]
            v10, a10, b10 = rings[j][k + 1]
            v01, a01, b01 = rings[j + 1][k]
            v11, a11, b11 = rings[j + 1][k + 1]
            f = bm.faces.new((v00, v01, v11, v10))
            f.smooth = True
            for lp, uv in zip(f.loops, ((a00, b00), (a01, b01), (a11, b11), (a10, b10))):
                lp[uv_layer].uv = uv


def trace_skull_strand(bvh, start_dir, flow_dir, length, steps, base_offset, lift_end, rng,
                       width_root=0.018, width_tip=0.008, curl_amp=0.0, curl_freq=0.0):
    """March a curved strand across the skull from `start_dir` in direction `flow_dir`."""
    pts, widths, sides = [], [], []
    p_cur, n_cur = snap_to_skull(bvh, CRANIUM_CENTER + start_dir * 0.14, base_offset)
    step_len = length / (steps - 1)
    phase = rng.uniform(0.0, math.tau)
    cur_flow = flow_dir.normalized()

    for s in range(steps):
        t = s / (steps - 1)
        # Keep flow tangential to the skull surface while progressively lifting outward.
        tang = (cur_flow - n_cur * cur_flow.dot(n_cur))
        if tang.length < 1e-5:
            tang = Vector((0.0, -1.0, 0.0))
        else:
            tang.normalize()
        side = tang.cross(n_cur)
        if side.length < 1e-5:
            side = Vector((1.0, 0.0, 0.0))
        else:
            side.normalize()

        lift = base_offset * (1.0 - t) + (base_offset + lift_end) * (t ** 0.85)
        wiggle = side * (curl_amp * math.sin(t * curl_freq * math.tau + phase) * smoothstep(0.0, 0.3, t))
        p_surf, n_surf = snap_to_skull(bvh, p_cur, lift)
        pts.append(p_surf + wiggle)
        sides.append(side)
        w = width_root * (1.0 - 0.55 * (t ** 1.4)) + width_tip * (t ** 1.4)
        widths.append(w)

        p_cur = p_surf + tang * step_len
        n_cur = n_surf

    return pts, widths, sides


def build_buzz_fade(bm, uv_layer, bvh):
    # Tight skin-fade cap + fine hairline fringe cards around the forehead/crown.
    def off(d, t_lat):
        top = smoothstep(-0.1, 0.65, d.z)
        return 0.0010 + 0.0028 * top
    add_skull_cap(bm, uv_layer, bvh, off, nape_z=1.656, forehead_z=1.781, temple_drop=0.012,
                  lon=36, lat=18, v_max=0.35, u_tiles=8.0)

    rng = random.Random(101)
    for row in range(3):
        phi = 0.25 + row * 0.28
        n_cards = 12 + row * 4
        for i in range(n_cards):
            ang = ((i + 0.5 * (row % 2)) / n_cards) * math.tau
            d = Vector((math.sin(phi) * math.sin(ang), -math.sin(phi) * math.cos(ang), math.cos(phi)))
            p_check, _ = snap_to_skull(bvh, CRANIUM_CENTER + d * 0.14, 0.0)
            if p_check.z < hairline_z(p_check.x, p_check.y, 1.662, 1.780, 0.008) + 0.004:
                continue
            flow = Vector((d.x * 0.25, -0.85, 0.25 + 0.3 * d.z)).normalized()
            pts, ws, sds = trace_skull_strand(
                bvh, d, flow, length=0.022, steps=4, base_offset=0.0022, lift_end=0.0025,
                rng=rng, width_root=0.020, width_tip=0.012,
            )
            add_strand_card(bm, uv_layer, pts, ws, sds, u_range=(0.0, 1.0), cross_segs=1, arch_cup=0.0005)


def build_short_crop(bm, uv_layer, bvh):
    def off(d, t_lat):
        top = smoothstep(-0.15, 0.60, d.z)
        return 0.0018 + 0.0065 * top
    add_skull_cap(bm, uv_layer, bvh, off, nape_z=1.654, forehead_z=1.781, temple_drop=0.014,
                  lon=36, lat=18, v_max=0.28, u_tiles=6.0)

    rng = random.Random(202)
    # Multi-tiered athletic short crop cards sweeping forward/up over crown & fringe, tapered down sides.
    for tier, (phi_min, phi_max, count, length, lift) in enumerate([
        (0.08, 0.45, 16, 0.052, 0.013),
        (0.40, 0.78, 24, 0.044, 0.010),
        (0.75, 1.10, 26, 0.032, 0.006),
    ]):
        for i in range(count):
            phi = rng.uniform(phi_min, phi_max)
            ang = ((i + rng.uniform(-0.25, 0.25)) / count) * math.tau
            d = Vector((math.sin(phi) * math.sin(ang), -math.sin(phi) * math.cos(ang), math.cos(phi)))
            p_check, _ = snap_to_skull(bvh, CRANIUM_CENTER + d * 0.14, 0.0)
            if p_check.z < hairline_z(p_check.x, p_check.y, 1.660, 1.782, 0.008) + 0.006:
                continue
            if abs(d.x) < 0.65 and d.y < 0.2:
                flow = Vector((d.x * 0.30, -0.90, 0.35)).normalized()
            else:
                flow = Vector((d.x * 0.45, -0.25, -0.80)).normalized()
            pts, ws, sds = trace_skull_strand(
                bvh, d, flow, length=length, steps=5, base_offset=0.0035 + 0.0015 * tier,
                lift_end=lift, rng=rng, width_root=0.026, width_tip=0.011,
            )
            add_strand_card(bm, uv_layer, pts, ws, sds, u_range=(0.0, 1.0), cross_segs=2, arch_cup=0.0025)


def build_parted(bm, uv_layer, bvh):
    def off(d, t_lat):
        top = smoothstep(-0.1, 0.65, d.z)
        return 0.0022 + 0.0085 * top
    add_skull_cap(bm, uv_layer, bvh, off, nape_z=1.652, forehead_z=1.782, temple_drop=0.014,
                  lon=36, lat=18, v_max=0.28, u_tiles=6.0)

    rng = random.Random(303)
    part_x = 0.036  # clean side-part on left side of crown
    for tier in range(3):
        count = 22 + tier * 6
        for i in range(count):
            phi = rng.uniform(0.06 + tier * 0.24, 0.42 + tier * 0.26)
            ang = ((i + rng.uniform(-0.2, 0.2)) / count) * math.tau
            d = Vector((math.sin(phi) * math.sin(ang), -math.sin(phi) * math.cos(ang), math.cos(phi)))
            p_check, _ = snap_to_skull(bvh, CRANIUM_CENTER + d * 0.14, 0.0)
            if p_check.z < hairline_z(p_check.x, p_check.y, 1.660, 1.782, 0.008) + 0.008:
                continue
            # Sweep across from the part line (`part_x`): right side sweeps left->right, left side sweeps down.
            if p_check.x < part_x:
                flow = Vector((-0.82, -0.45, 0.15 - 0.35 * smoothstep(0.2, 0.8, phi))).normalized()
            else:
                flow = Vector((0.75, -0.25, -0.55)).normalized()
            pts, ws, sds = trace_skull_strand(
                bvh, d, flow, length=0.064 - 0.010 * tier, steps=6,
                base_offset=0.0040 + 0.0018 * (2 - tier), lift_end=0.014 - 0.003 * tier,
                rng=rng, width_root=0.028, width_tip=0.012,
            )
            add_strand_card(bm, uv_layer, pts, ws, sds, u_range=(0.0, 1.0), cross_segs=2, arch_cup=0.0032)


def build_curly(bm, uv_layer, bvh):
    def off(d, t_lat):
        top = smoothstep(-0.2, 0.55, d.z)
        return 0.0030 + 0.0140 * top
    add_skull_cap(bm, uv_layer, bvh, off, nape_z=1.652, forehead_z=1.780, temple_drop=0.010,
                  lon=36, lat=18, v_max=0.26, u_tiles=7.0)

    rng = random.Random(404)
    for tier, (phi_min, phi_max, count, length, lift) in enumerate([
        (0.05, 0.55, 22, 0.058, 0.022),
        (0.45, 0.92, 30, 0.050, 0.018),
        (0.85, 1.25, 26, 0.036, 0.011),
    ]):
        for i in range(count):
            phi = rng.uniform(phi_min, phi_max)
            ang = ((i + rng.uniform(-0.3, 0.3)) / count) * math.tau
            d = Vector((math.sin(phi) * math.sin(ang), -math.sin(phi) * math.cos(ang), math.cos(phi)))
            p_check, _ = snap_to_skull(bvh, CRANIUM_CENTER + d * 0.14, 0.0)
            if p_check.z < hairline_z(p_check.x, p_check.y, 1.658, 1.778, 0.008) + 0.005:
                continue
            flow = Vector((
                d.x * 0.6 + rng.uniform(-0.35, 0.35),
                d.y * 0.6 - 0.35 + rng.uniform(-0.25, 0.25),
                rng.uniform(-0.25, 0.55),
            )).normalized()
            pts, ws, sds = trace_skull_strand(
                bvh, d, flow, length=length, steps=6,
                base_offset=0.005 + 0.002 * tier, lift_end=lift,
                rng=rng, width_root=0.024, width_tip=0.012,
                curl_amp=0.007, curl_freq=1.6,
            )
            add_strand_card(bm, uv_layer, pts, ws, sds, u_range=(0.0, 1.0), cross_segs=2, arch_cup=0.0045)


def build_afro(bm, uv_layer, bvh):
    # Voluminous rounded afro: thick inner base cap + dense multi-shell outward-flared coil cards.
    def off(d, t_lat):
        # Full volume over top/sides/back, slightly tighter right above forehead/ears.
        return 0.006 + 0.032 * smoothstep(-0.35, 0.45, d.z) * (1.0 - 0.35 * smoothstep(0.6, 1.0, t_lat))
    add_skull_cap(bm, uv_layer, bvh, off, nape_z=1.655, forehead_z=1.778, temple_drop=0.010,
                  lon=38, lat=20, v_max=0.25, u_tiles=8.0)

    rng = random.Random(505)
    for shell, (phi_min, phi_max, count, base_off, lift, length) in enumerate([
        (0.05, 1.25, 34, 0.014, 0.026, 0.044),
        (0.15, 1.32, 42, 0.022, 0.024, 0.040),
    ]):
        for i in range(count):
            phi = rng.uniform(phi_min, phi_max)
            ang = ((i + rng.uniform(-0.35, 0.35)) / count) * math.tau
            d = Vector((math.sin(phi) * math.sin(ang), -math.sin(phi) * math.cos(ang), math.cos(phi)))
            p_check, n_check = snap_to_skull(bvh, CRANIUM_CENTER + d * 0.14, 0.0)
            if p_check.z < hairline_z(p_check.x, p_check.y, 1.660, 1.778, 0.006) + 0.005:
                continue
            # Tangent flare outward in varied curly orientations to build a lush rounded silhouette.
            tang_ang = rng.uniform(0.0, math.tau)
            up_ref = Vector((0.0, 0.0, 1.0)) if abs(n_check.z) < 0.9 else Vector((1.0, 0.0, 0.0))
            t1 = n_check.cross(up_ref).normalized()
            t2 = n_check.cross(t1).normalized()
            flow = (t1 * math.cos(tang_ang) + t2 * math.sin(tang_ang) + n_check * 0.35).normalized()
            pts, ws, sds = trace_skull_strand(
                bvh, d, flow, length=length, steps=5,
                base_offset=base_off, lift_end=lift,
                rng=rng, width_root=0.032, width_tip=0.016,
                curl_amp=0.006, curl_freq=1.8,
            )
            add_strand_card(bm, uv_layer, pts, ws, sds, u_range=(0.0, 1.0), cross_segs=2, arch_cup=0.0055)


def build_braids(bm, uv_layer, bvh):
    # Tight braided scalp under-cap + 11 sculpted 3D cornrow/box braids from hairline over crown & down nape.
    def off(d, t_lat):
        return 0.0012 + 0.0015 * smoothstep(-0.2, 0.5, d.z)
    add_skull_cap(bm, uv_layer, bvh, off, nape_z=1.652, forehead_z=1.781, temple_drop=0.010,
                  lon=36, lat=18, v_max=0.25, u_tiles=10.0)

    rng = random.Random(606)
    # 11 braids spaced across forehead/temples (-0.062 .. +0.062).
    n_braids = 11
    for b_idx in range(n_braids):
        u_pos = (b_idx / (n_braids - 1)) * 2.0 - 1.0  # -1..1
        x_target = u_pos * 0.062
        # March along skull arch from forehead hairline (t=0) over crown to nape/hanging tips (t=1).
        pts = []
        radii = []
        n_steps = 18
        for s in range(n_steps):
            t = s / (n_steps - 1)
            if t <= 0.72:
                # Hug skull surface from front hairline (phi_arc ~ -0.75 rad) over top to nape (phi_arc ~ +2.05 rad).
                st = t / 0.72
                ang = -0.82 + st * 2.75
                d = Vector((x_target * 6.5 * (1.0 - 0.15 * st), -math.sin(ang), math.cos(ang)))
                d = Vector((
                    u_pos * 0.56 * math.sin(0.5 + 1.8 * st),
                    -math.cos(0.45 + 2.35 * st),
                    math.sin(0.45 + 2.35 * st),
                ))
                # Ensure clean progression front -> crown -> occiput -> nape.
                y_dir = -0.95 + 1.90 * st
                z_dir = 0.45 + 0.90 * math.sin(st * math.pi) - 0.55 * st
                d = Vector((u_pos * (0.48 + 0.12 * math.sin(st * math.pi)), y_dir, z_dir)).normalized()
                p_surf, _ = snap_to_skull(bvh, CRANIUM_CENTER + d * 0.14, 0.0072)
                if abs(p_surf.x) > 0.070 and -0.050 < p_surf.y < -0.010 and p_surf.z < 1.748:
                    p_surf.z = 1.748
                    p_surf, _ = snap_to_skull(bvh, p_surf, 0.0072)
                pts.append(p_surf)
                radii.append(0.0058 * (0.85 + 0.2 * math.sin(st * math.pi)))
            else:
                # Hang cleanly behind the nape, flaring slightly outward away from neck/collar.
                ht = (t - 0.72) / 0.28
                p_nape = pts[-1]
                hang = Vector((
                    p_nape.x + u_pos * 0.008 * ht + rng.uniform(-0.001, 0.001),
                    p_nape.y + 0.022 * ht,
                    p_nape.z - 0.068 * ht,
                ))
                pts.append(hang)
                radii.append(0.0052 * (1.0 - 0.55 * ht))
        add_braid_tube(bm, uv_layer, pts, radii, radial_segs=7, pinch_bumps=14)


def build_long_tied(bm, uv_layer, bvh):
    # Sleek pulled-back base cap + hair-tie collar + flowing layered ponytail ribbons at occiput.
    def off(d, t_lat):
        return 0.0015 + 0.0028 * smoothstep(-0.2, 0.5, d.z)
    add_skull_cap(bm, uv_layer, bvh, off, nape_z=1.655, forehead_z=1.781, temple_drop=0.010,
                  lon=36, lat=18, v_max=0.30, u_tiles=8.0)

    # Ponytail anchor right behind upper occiput.
    knot_surf, knot_nrm = snap_to_skull(bvh, Vector((0.0, 0.055, 1.745)), 0.006)
    # Add hair tie ring around knot base.
    add_braid_tube(
        bm, uv_layer,
        [knot_surf + knot_nrm * (0.002 * i) for i in range(4)],
        [0.014, 0.016, 0.016, 0.013],
        radial_segs=10, pinch_bumps=1,
    )

    # Flowing layered ponytail strand cards trailing behind the occiput/neck.
    rng = random.Random(707)
    n_ribbons = 18
    for i in range(n_ribbons):
        ang = (i / n_ribbons) * math.tau
        layer = i % 3
        rad_off = 0.004 + layer * 0.0045
        p0 = knot_surf + Vector((math.cos(ang) * rad_off, 0.003, math.sin(ang) * rad_off))
        tail_len = 0.145 + rng.uniform(-0.018, 0.022)
        spread = 0.016 + layer * 0.009
        pts, ws, sds = [], [], []
        n_steps = 8
        for s in range(n_steps):
            t = s / (n_steps - 1)
            # Arc back out over occiput and fall smoothly downward clear of the neck/collar.
            arc_y = 0.046 * math.sin(min(1.0, t * 1.4) * math.pi * 0.5) + 0.018 * t
            drop_z = -tail_len * (t ** 1.35) + 0.016 * math.sin(t * math.pi)
            sway_x = math.cos(ang) * (rad_off + spread * math.sin(t * math.pi * 0.8))
            sway_y = math.sin(ang) * (rad_off * 0.5 + spread * 0.35 * t)
            pos = Vector((p0.x + sway_x, p0.y + arc_y + abs(sway_y) * 0.2, p0.z + drop_z))
            pts.append(pos)
            # Tangent side perpendicular to tail flow.
            tang = Vector((0.0, 0.25 * (1.0 - t), -1.0)).normalized()
            radial = Vector((math.cos(ang), 0.0, math.sin(ang)))
            side = tang.cross(radial).normalized()
            if side.length < 1e-5:
                side = Vector((1.0, 0.0, 0.0))
            sds.append(side)
            ws.append(0.020 * (1.0 - 0.45 * (t ** 1.3)))
        add_strand_card(bm, uv_layer, pts, ws, sds, u_range=(0.0, 1.0), cross_segs=2, arch_cup=0.0025)


STYLES = {
    "Hair_BuzzFade": build_buzz_fade,
    "Hair_ShortCrop": build_short_crop,
    "Hair_Parted": build_parted,
    "Hair_Curly": build_curly,
    "Hair_Afro": build_afro,
    "Hair_Braids": build_braids,
    "Hair_LongTied": build_long_tied,
}


def build_and_export_style(name, builder_fn, bvh, inv_head, out_dir):
    bm = bmesh.new()
    uv_layer = bm.loops.layers.uv.new("UVMap")
    builder_fn(bm, uv_layer, bvh)

    # Convert world-space hair vertices into Athlete head-bone space, then into Blender FBX-bake coordinates
    # so `export_scene.fbx(axis_forward='-Z', axis_up='Y', bake_space_transform=True)` produces Unity
    # head-bone local vertices (+Y up, +Z forward) with zero local rotation on both Mesh and GameObject.
    for v in bm.verts:
        p_hb = inv_head @ v.co
        v.co = Vector((p_hb.x, -p_hb.z, p_hb.y))

    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()

    mat = bpy.data.materials.new("M_Hair")
    mat.diffuse_color = (0.14, 0.10, 0.08, 1.0)
    me.materials.append(mat)
    for p in me.polygons:
        p.use_smooth = True
    me.update()

    obj = bpy.data.objects.new(name, me)
    bpy.context.collection.objects.link(obj)

    bpy.ops.object.select_all(action='DESELECT')
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj

    os.makedirs(out_dir, exist_ok=True)
    out_path = os.path.abspath(os.path.join(out_dir, f"{name}.fbx"))
    bpy.ops.export_scene.fbx(
        filepath=out_path,
        use_selection=True,
        object_types={'MESH'},
        apply_unit_scale=True,
        apply_scale_options='FBX_SCALE_UNITS',
        axis_forward='-Z',
        axis_up='Y',
        bake_space_transform=True,
        use_mesh_modifiers=False,
        mesh_smooth_type='OFF',
        use_tspace=True,
        use_triangles=False,
        bake_anim=False,
        path_mode='STRIP',
        embed_textures=False,
    )
    tris = sum(len(p.vertices) - 2 for p in me.polygons)
    log(f"wrote {out_path} ({len(me.vertices)} verts, {tris} tris)")

    bpy.data.objects.remove(obj, do_unlink=True)
    bpy.data.meshes.remove(me)
    bpy.data.materials.remove(mat)
    return tris


def main():
    args = parse_args()
    bvh, inv_head = load_athlete_skull_bvh(args.athlete)
    summary = {}
    for name, fn in STYLES.items():
        summary[name] = build_and_export_style(name, fn, bvh, inv_head, args.out_dir)
    log("summary:", summary)


if __name__ == "__main__":
    main()
