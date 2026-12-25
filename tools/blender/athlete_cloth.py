"""NeDO neural cloth jersey & shorts generator for OpenFootball (Blender 5.2 + MPFB 2.0.18 + NeDO v1.6.0).

Builds tailored 3D football jersey (ribbed crew collar, athletic short sleeves, overhanging hem) and shorts
(elastic waistband, loose athletic thigh cuffs) meshes around the MPFB2 athlete body, runs NVIDIA's Neural
Deformable Optimizer (NeDO via Ni-zav/nedo-blender native C99 AVX2/FMA solver) in coupled 2-layer cloth mode
with zero-penetration body BVH collisions + Divide-and-Truncate (DAT), adds hem/cuff interior thickness,
assigns a standardized licensed-kit UV0 atlas, bakes high-res NeDO cloth normal & AO textures, transfers
smooth game_engine skeleton weights, prunes deep hidden body faces, and exports Athlete.fbx (LOD0/1/2)
plus optional Blender preview renders.

Vertex Color (`Col`) channel convention read by OpenFifaKit.shader and TinyNedoJerseyCloth:
  R = Tiny-NeDO runtime pin weight (1.0 = pinned to collar/shoulders/waistband, 0.0 = free cloth)
  G = Garment surface tag (0.0 = Body/Skin/Socks/Boots, 0.65 sRGB = 0.38 linear = 3D Shorts cloth, 1.0 = 3D Jersey cloth)
  B = Cloth ambient occlusion / crease cavity (0.25..1.0)
  A = Exterior (1.0), crew collar (0.58) or hem/cuff interior lip (0.0)

Usage (from the repo root):
  blender -b --factory-startup --python tools/blender/athlete_cloth.py -- \
      [--out OpenFifa/Assets/Art/Characters/Athlete/Athlete.fbx] \
      [--normal-out OpenFifa/Assets/Resources/Cloth/AthleteCloth_Normal.png] \
      [--ao-out OpenFifa/Assets/Resources/Cloth/AthleteCloth_AO.png] \
      [--preview-dir /tmp/cloth_preview] [--report path.json] [--blend path.blend]
"""
import argparse
import json
import math
import os
import sys
import time

import addon_utils
import bmesh
import bpy
from mathutils import Matrix, Vector
from mathutils.bvhtree import BVHTree
import numpy as np

# Allow importing athlete_body from the same directory.
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import athlete_body as ab

NEDO_EXT = "bl_ext.user_default.nedo_sim"

# Anatomical garment boundaries on the 1.83 m T-pose athlete (Blender Z-up, -Y front, +Y back).
# neck_01 sits at z = 1.491 m; upperarm_l at x = 0.255 m; lowerarm_l at x = 0.530 m;
# pelvis at z = 1.010 m; calf_l (knee) at z = 0.534 m.
JERSEY_EXTRACT_Z = 0.995      # stop extracting torso above the leg split/crotch (zero crotch pinch!)
JERSEY_HEM_Z = 0.935          # extruded cylindrical hem overhanging shorts waistband cleanly by ~9.5 cm
JERSEY_SLEEVE_X = 0.396       # sleek athletic mid-bicep short sleeve end
# Measured MPFB2 neck/trapezius heights: shoulders/trapezius rise to z=1.56..1.58 m at |x|=0.07..0.15;
# neck column sits at z >= 1.57 m inside |x| < 0.072, y in [-0.095, +0.040].
JERSEY_NECK_Z_BACK = 1.576    # hugs base of nape cleanly above trapezius
JERSEY_NECK_Z_FRONT = 1.522   # classic football crew-neck scoop at front sternum notch
JERSEY_NECK_RX = 0.072        # neck column half-width
JERSEY_NECK_CY = -0.028       # neck column Y center in Blender (-Y front)
JERSEY_NECK_RY = 0.070        # neck column half-depth

SHORTS_WAIST_Z = 1.030        # tucked cleanly under the overhanging jersey hem
SHORTS_HEM_Z = 0.680          # athletic mid-thigh shorts hem (~14 cm above knee)

# Per-LOD triangle budgets across (body, jersey, shorts); total stays strictly under 25k / 10k / 4k.
LOD_BUDGETS = (
    (15500, 4800, 2500),  # LOD0 ~ 22.8k tris (budget <= 25k, >= 15k)
    (5200,  2200, 1200),  # LOD1 ~ 8.6k tris  (budget <= 10k)
    (2000,  900,  500),   # LOD2 ~ 3.4k tris  (budget <= 4k)
)


def log(*a):
    print("[cloth]", *a, flush=True)


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument("--out", default="OpenFifa/Assets/Art/Characters/Athlete/Athlete.fbx")
    p.add_argument("--normal-out", default="OpenFifa/Assets/Resources/Cloth/AthleteCloth_Normal.png")
    p.add_argument("--ao-out", default="OpenFifa/Assets/Resources/Cloth/AthleteCloth_AO.png")
    p.add_argument("--height-cm", type=float, default=183.0)
    p.add_argument("--build", choices=sorted(ab.BUILDS), default="average")
    p.add_argument("--name", default="Athlete")
    p.add_argument("--sim-frames", type=int, default=22)
    p.add_argument("--substeps", type=int, default=4)
    p.add_argument("--iterations", type=int, default=6)
    p.add_argument("--bake-size", type=int, default=1024)
    p.add_argument("--skip-bake", action="store_true")
    p.add_argument("--preview-dir", default="")
    p.add_argument("--glb", default="")
    p.add_argument("--report", default="")
    p.add_argument("--blend", default="")
    p.add_argument("--no-lods", action="store_true")
    return p.parse_args(argv)


def enable_nedo():
    addon_utils.enable(NEDO_EXT, default_set=True)
    from bl_ext.user_default.nedo_sim.bridge.session import SimulationSession
    from bl_ext.user_default.nedo_sim.core.native_bridge import get_active_backend_status
    status = get_active_backend_status()
    log("NeDO backend:", status)
    return SimulationSession


def _smoothstep(edge0, edge1, x):
    """GLSL-compatible smoothstep supporting both ascending (edge0 < edge1) and descending (edge0 > edge1) ranges."""
    denom = edge1 - edge0
    if abs(denom) < 1e-6:
        return 0.0 if x < edge0 else 1.0
    t = max(0.0, min(1.0, (x - edge0) / denom))
    return t * t * (3.0 - 2.0 * t)


def _neck_ellipse_r(x, y):
    """Normalized elliptical distance from the neck column center (< 1.0 = inside neck opening)."""
    return math.hypot(x / JERSEY_NECK_RX, (y - JERSEY_NECK_CY) / JERSEY_NECK_RY)


def _collar_z(x, y):
    """Smooth athletic crew neckline height (m) around the neck column (covers full trapezius & clavicles)."""
    # Front is -Y in Blender; scoop dips cleanly at the front sternum/clavicle notch ONLY inside the neck width.
    front = _smoothstep(-0.010, -0.095, y)
    center = 1.0 - _smoothstep(0.0, JERSEY_NECK_RX * 1.15, abs(x))
    return JERSEY_NECK_Z_BACK - (JERSEY_NECK_Z_BACK - JERSEY_NECK_Z_FRONT) * front * center


def _measure_body_profile(body_obj):
    """Measure smooth torso and limb envelopes from the MPFB2 athlete mesh."""
    verts = [body_obj.matrix_world @ v.co for v in body_obj.data.vertices]

    def torso_bounds(z_target, half_band=0.022):
        sl = [v for v in verts if abs(v.z - z_target) <= half_band and abs(v.x) < 0.235]
        if not sl:
            return 0.16, -0.13, 0.08
        rx = max(abs(v.x) for v in sl)
        y_front = min(v.y for v in sl)  # -Y is front
        y_back = max(v.y for v in sl)   # +Y is back
        return rx, y_front, y_back

    # Sample key torso heights for smooth athletic drape envelope (eliminates waist pinch & abs hollows).
    chest_rx, chest_yf, chest_yb = torso_bounds(1.34)
    waist_rx, waist_yf, waist_yb = torso_bounds(1.10)
    hip_rx, hip_yf, hip_yb = torso_bounds(0.92)

    # Arm center axis from upperarm_l/r at mid-bicep (0.33..0.41 m so deltoid doesn't inflate cuff radius!)
    arm_sl = [v for v in verts if 0.33 <= v.x <= 0.41 and v.z > 1.32]
    arm_y = sum(v.y for v in arm_sl) / max(len(arm_sl), 1)
    arm_z = sum(v.z for v in arm_sl) / max(len(arm_sl), 1)
    arm_r = max((math.hypot(v.y - arm_y, v.z - arm_z) for v in arm_sl), default=0.052)

    # Thigh center axis for left leg (symmetric for right)
    thigh_sl = [v for v in verts if 0.68 <= v.z <= 0.84 and v.x > 0.01]
    thigh_x = sum(v.x for v in thigh_sl) / max(len(thigh_sl), 1)
    thigh_y = sum(v.y for v in thigh_sl) / max(len(thigh_sl), 1)

    return {
        "chest": (chest_rx, chest_yf, chest_yb),
        "waist": (waist_rx, waist_yf, waist_yb),
        "hip": (hip_rx, hip_yf, hip_yb),
        "arm_axis": (arm_y, arm_z, arm_r),
        "thigh_axis": (thigh_x, thigh_y),
    }


def _extract_submesh_by_predicate(src_obj, name, keep_vert_fn, clip_planes=()):
    """Duplicate src_obj, keep faces intersecting the garment region, and clip cleanly to plane boundaries."""
    me = src_obj.data.copy()
    me.name = name
    obj = bpy.data.objects.new(name, me)
    obj.matrix_world = src_obj.matrix_world.copy()
    bpy.context.collection.objects.link(obj)
    obj.vertex_groups.clear()
    obj.data.materials.clear()

    bm = bmesh.new()
    bm.from_mesh(me)
    bm.verts.ensure_lookup_table()

    # Keep any face that has at least one vertex inside the predicate (plus clean plane bisection).
    keep_v = {v for v in bm.verts if keep_vert_fn(v.co)}
    doomed_f = [f for f in bm.faces if not any(v in keep_v for v in f.verts)]
    bmesh.ops.delete(bm, geom=doomed_f, context='FACES')

    # Cleanly slice open boundaries along exact garment hem/cuff/collar planes.
    for plane_co, plane_no, clear_outer, clear_inner in clip_planes:
        geom = bm.verts[:] + bm.edges[:] + bm.faces[:]
        if not geom:
            break
        bmesh.ops.bisect_plane(
            bm,
            geom=geom,
            plane_co=Vector(plane_co),
            plane_no=Vector(plane_no),
            clear_outer=clear_outer,
            clear_inner=clear_inner,
        )

    # Remove any loose verts/edges and keep only the largest connected component(s).
    loose_v = [v for v in bm.verts if not v.link_faces]
    if loose_v:
        bmesh.ops.delete(bm, geom=loose_v, context='VERTS')

    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    bm.to_mesh(me)
    bm.free()
    me.update()
    return obj


def _clean_mesh_for_sim(obj, merge_dist=0.0045, min_edge=0.004):
    """Remove sliver/degenerate triangles from plane bisections so NeDO Dm^-1 stays well-conditioned."""
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    # Only merge interior vertices (never fuse opposite edges of narrow collar/cuff openings!)
    interior_v = [v for v in bm.verts if not v.is_boundary]
    if interior_v:
        bmesh.ops.remove_doubles(bm, verts=interior_v, dist=merge_dist)
    bmesh.ops.dissolve_degenerate(bm, dist=min_edge, edges=[e for e in bm.edges if not e.is_boundary])
    # Collapse any remaining tiny interior edges that could produce needle triangles.
    for _ in range(2):
        short_edges = [e for e in bm.edges if not e.is_boundary and not any(v.is_boundary for v in e.verts) and e.calc_length() < min_edge]
        if not short_edges:
            break
        bmesh.ops.collapse(bm, edges=short_edges, uvs=False)
    # Remove any zero-area faces
    bad_f = [f for f in bm.faces if f.calc_area() < 1e-6]
    if bad_f:
        bmesh.ops.delete(bm, geom=bad_f, context='FACES')
    loose = [v for v in bm.verts if not v.link_faces]
    if loose:
        bmesh.ops.delete(bm, geom=loose, context='VERTS')
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    bm.to_mesh(obj.data)
    bm.free()
    obj.data.update()


def _orient_garment_normals(obj, collider_bvh, label):
    """Deterministically orient every exterior cloth face outward (+body normal) and interior lips inward.

    Open garment shells are non-closed manifolds where Blender's recalc_face_normals can flip patches on the
    shoulder yoke, making Unity's Cull Back hide them. Orienting each face directly against the intact body BVH
    guarantees 100% outward winding across collar, shoulders, torso, sleeves, and shorts.
    """
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    bm.faces.ensure_lookup_table()
    bm.normal_update()
    tag_layer = bm.verts.layers.int.get("rim_tag")
    flipped = 0
    for f in bm.faces:
        cent = f.calc_center_median()
        loc, body_nrm, _, _ = collider_bvh.find_nearest(cent)
        if loc is None:
            continue
        is_interior = (tag_layer is not None) and all(v[tag_layer] == 0 for v in f.verts)
        d = f.normal.dot(body_nrm)
        if (not is_interior and d < 0.0) or (is_interior and d > 0.0):
            f.normal_flip()
            flipped += 1
    bm.normal_update()
    bm.to_mesh(obj.data)
    bm.free()
    obj.data.update()
    log(f"oriented normals [{label}]: fixed {flipped} inverted faces against body BVH")
    return flipped


def _relax_mesh_surface(obj, iterations=12, factor=0.5, pin_boundary=True):
    """Laplacian smooth interior vertices to remove body-hugging creases while keeping clean rims."""
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    bm.verts.ensure_lookup_table()
    boundary = {v for v in bm.verts if v.is_boundary}
    for _ in range(iterations):
        updates = {}
        for v in bm.verts:
            if pin_boundary and v in boundary:
                continue
            nbrs = [e.other_vert(v) for e in v.link_edges]
            if not nbrs:
                continue
            avg = sum((n.co for n in nbrs), Vector((0.0, 0.0, 0.0))) / len(nbrs)
            updates[v] = v.co.lerp(avg, factor)
        for v, co in updates.items():
            v.co = co
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    bm.to_mesh(obj.data)
    bm.free()
    obj.data.update()


def _push_outside_collider(cloth_obj, collider_bvh, min_clearance=0.012, radial_bias=0.0):
    """Guarantee every cloth vertex starts cleanly outside the body collider with tailored ease."""
    bm = bmesh.new()
    bm.from_mesh(cloth_obj.data)
    bm.verts.ensure_lookup_table()
    bm.normal_update()
    for v in bm.verts:
        loc, nrm, _, dist = collider_bvh.find_nearest(v.co)
        if loc is None:
            continue
        vec = v.co - loc
        signed = vec.dot(nrm)
        target = min_clearance + radial_bias
        if signed < target:
            v.co = loc + nrm * target
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    bm.to_mesh(cloth_obj.data)
    bm.free()
    cloth_obj.data.update()


def build_tailored_jersey(body_obj, profile, collider_bvh):
    """Tailor an athletic football jersey shell around the athlete body ready for NeDO simulation."""
    # Select torso above the leg split (z >= JERSEY_EXTRACT_Z) + upper arms, keeping the ENTIRE trapezius & clavicles!
    def in_jersey(co):
        if co.z < JERSEY_EXTRACT_Z - 0.035:
            return False
        if abs(co.x) > JERSEY_SLEEVE_X + 0.035:
            return False
        # Exclude head and neck column above the crew neckline (never cut shoulders outside |x| > 0.09!).
        if co.z > 1.605:
            return False
        if abs(co.x) < 0.095 and co.z > _collar_z(co.x, co.y) + 0.008:
            return False
        return True

    jersey = _extract_submesh_by_predicate(
        body_obj,
        "Jersey_Cloth",
        in_jersey,
        clip_planes=[
            ((0.0, 0.0, JERSEY_EXTRACT_Z), (0.0, 0.0, 1.0), False, True),    # clean waist cut above crotch
            ((JERSEY_SLEEVE_X, 0.0, 0.0), (1.0, 0.0, 0.0), True, False),     # clean left sleeve cuff
            ((-JERSEY_SLEEVE_X, 0.0, 0.0), (-1.0, 0.0, 0.0), True, False),   # clean right sleeve cuff
        ],
    )

    # Trim neck opening cleanly along the crew-neck curve (strictly inside neck width so shoulders stay 100% covered!).
    bm = bmesh.new()
    bm.from_mesh(jersey.data)
    bm.verts.ensure_lookup_table()
    neck_doomed = [
        f for f in bm.faces
        if f.calc_center_median().z > _collar_z(f.calc_center_median().x, f.calc_center_median().y)
        and abs(f.calc_center_median().x) < 0.092
    ]
    if neck_doomed:
        bmesh.ops.delete(bm, geom=neck_doomed, context='FACES')
    high_neck = [f for f in bm.faces if f.calc_center_median().z > 1.595]
    if high_neck:
        bmesh.ops.delete(bm, geom=high_neck, context='FACES')
    loose = [v for v in bm.verts if not v.link_faces]
    if loose:
        bmesh.ops.delete(bm, geom=loose, context='VERTS')

    # Keep only the single main jersey island.
    bm.verts.ensure_lookup_table()
    bm.faces.ensure_lookup_table()
    visited = set()
    islands = []
    for f in bm.faces:
        if f in visited:
            continue
        comp = []
        stack = [f]
        visited.add(f)
        while stack:
            cur = stack.pop()
            comp.append(cur)
            for e in cur.edges:
                for nf in e.link_faces:
                    if nf not in visited:
                        visited.add(nf)
                        stack.append(nf)
        islands.append(comp)
    if len(islands) > 1:
        islands.sort(key=len, reverse=True)
        drop_f = [f for comp in islands[1:] for f in comp]
        bmesh.ops.delete(bm, geom=drop_f, context='FACES')
        loose = [v for v in bm.verts if not v.link_faces]
        if loose:
            bmesh.ops.delete(bm, geom=loose, context='VERTS')

    # Smooth the collar boundary loop onto a crisp oval football crew neckline (18 fairing passes -> zero sawtooth!).
    collar_bverts = [
        v for v in bm.verts
        if v.is_boundary and abs(v.co.x) < 0.118 and v.co.z > 1.490
    ]
    for _ in range(18):
        upd = {}
        for v in collar_bverts:
            bnbrs = [e.other_vert(v) for e in v.link_edges if e.is_boundary and e.other_vert(v) in collar_bverts]
            if len(bnbrs) == 2:
                avg = 0.5 * (bnbrs[0].co + bnbrs[1].co)
                p = v.co.lerp(avg, 0.60)
                ang = math.atan2(p.y - JERSEY_NECK_CY, p.x)
                tx = (JERSEY_NECK_RX * 1.07) * math.cos(ang)
                ty = JERSEY_NECK_CY + (JERSEY_NECK_RY * 1.07) * math.sin(ang)
                tz = _collar_z(tx, ty)
                upd[v] = Vector((p.x * 0.25 + tx * 0.75, p.y * 0.25 + ty * 0.75, p.z * 0.25 + tz * 0.75))
        for v, co in upd.items():
            v.co = co

    # Extrude clean athletic shirt hem from JERSEY_EXTRACT_Z down to JERSEY_HEM_Z (sleek tapered cut, zero hover-skirt flare!).
    bottom_edges = [
        e for e in bm.edges
        if e.is_boundary and 0.5 * (e.verts[0].co.z + e.verts[1].co.z) < JERSEY_EXTRACT_Z + 0.015
    ]
    if bottom_edges:
        cur_edges = bottom_edges
        n_rings = 4
        dz = (JERSEY_EXTRACT_Z - JERSEY_HEM_Z) / n_rings
        for r_i in range(n_rings):
            ret = bmesh.ops.extrude_edge_only(bm, edges=cur_edges)
            new_verts = [g for g in ret["geom"] if isinstance(g, bmesh.types.BMVert)]
            new_edges = [g for g in ret["geom"] if isinstance(g, bmesh.types.BMEdge)]
            for v in new_verts:
                radial = Vector((v.co.x, v.co.y + 0.025, 0.0))
                if radial.length > 1e-4:
                    radial.normalize()
                v.co = Vector((v.co.x + radial.x * 0.0020, v.co.y + radial.y * 0.0020, v.co.z - dz))
            cur_edges = new_edges

    # Tailor athletic ease: sleek modern football jersey fit (tailored sleeves, smooth chest-to-hem drape).
    chest_rx, chest_yf, chest_yb = profile["chest"]
    hip_rx, hip_yf, hip_yb = profile["hip"]
    arm_y, arm_z, arm_r = profile["arm_axis"]

    bm.normal_update()
    for v in bm.verts:
        co = v.co
        if abs(co.x) > 0.225 and co.z > 1.32:
            # Sleek modern Premier League athletic short sleeve (hugs bicep with clean +9..12 mm ease, zero bell flare!).
            t_arm = _smoothstep(0.225, JERSEY_SLEEVE_X, abs(co.x))
            dy = co.y - arm_y
            dz = co.z - arm_z
            r_cur = max(math.hypot(dy, dz), 1e-4)
            target_r = max(r_cur + 0.008 + 0.002 * t_arm, arm_r + 0.008 + 0.002 * t_arm)
            scale = target_r / r_cur
            co.y = arm_y + dy * scale
            co.z = arm_z + dz * scale
        else:
            # Torso region: modern athletic football jersey fit (tailored ribcage/waist taper, zero bell-skirt flare!).
            t_down = _smoothstep(1.42, JERSEY_HEM_Z, co.z)
            env_rx = chest_rx * (1.0 - 0.20 * t_down) + 0.006 + 0.003 * t_down
            env_yf = (chest_yf * (1.0 - t_down) + min(hip_yf, chest_yf + 0.024) * t_down) - (0.006 + 0.004 * t_down)
            env_yb = (chest_yb * (1.0 - t_down) + max(hip_yb, chest_yb - 0.006) * t_down) + (0.006 + 0.003 * t_down)
            cy = 0.5 * (env_yf + env_yb)
            ry = max(0.5 * (env_yb - env_yf), 0.08)

            collar_guard = _smoothstep(1.48, 1.37, co.z)
            angle = math.atan2(co.y - cy, co.x)
            target_x = env_rx * math.cos(angle)
            target_y = cy + ry * math.sin(angle)
            cur_ell = math.hypot(co.x / max(env_rx, 1e-4), (co.y - cy) / ry)
            if cur_ell < 1.0 and collar_guard > 0.02:
                blend = 0.78 * collar_guard
                co.x = co.x + (target_x - co.x) * blend
                co.y = co.y + (target_y - co.y) * blend
            ease = 0.0045 + 0.0035 * t_down
            v.co = co + v.normal * ease

    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    bm.to_mesh(jersey.data)
    bm.free()
    jersey.data.update()

    # Clean sliver triangles & keep sleek shoulder-to-neck clearance (no shoulder-pad puffing!).
    _relax_mesh_surface(jersey, iterations=14, factor=0.45, pin_boundary=True)
    _clean_mesh_for_sim(jersey, merge_dist=0.006, min_edge=0.005)
    _push_outside_collider(jersey, collider_bvh, min_clearance=0.009)
    # Smooth the shoulder/trapezius slope so it transitions sleekly from neck rim to deltoids (zero shoulder pads!)
    bm_sh = bmesh.new()
    bm_sh.from_mesh(jersey.data)
    bset = {v for v in bm_sh.verts if v.is_boundary}
    for _ in range(10):
        upd = {}
        for v in bm_sh.verts:
            if v in bset or v.co.z < 1.44 or abs(v.co.x) > 0.25:
                continue
            nbrs = [e.other_vert(v) for e in v.link_edges]
            if nbrs:
                avg = sum((n.co for n in nbrs), Vector((0.0, 0.0, 0.0))) / len(nbrs)
                upd[v] = v.co.lerp(avg, 0.55)
        for v, co in upd.items():
            v.co = co
    bmesh.ops.recalc_face_normals(bm_sh, faces=bm_sh.faces[:])
    bm_sh.to_mesh(jersey.data)
    bm_sh.free()
    jersey.data.update()
    _push_outside_collider(jersey, collider_bvh, min_clearance=0.0075)
    _clean_mesh_for_sim(jersey, merge_dist=0.005, min_edge=0.004)

    # Create NeDO Pin Vertex Group: snug collar rim + top shoulder/clavicle yoke so collar NEVER slips off!
    vg_pin = jersey.vertex_groups.new(name="nedo_pin")
    vg_stiff = jersey.vertex_groups.new(name="nedo_stiff")
    for v in jersey.data.vertices:
        co = v.co
        near_collar = _neck_ellipse_r(co.x, co.y) < 1.60 and co.z > _collar_z(co.x, co.y) - 0.040
        top_shoulder = abs(co.x) < 0.34 and co.z > 1.465 and abs(co.y + 0.015) < 0.085
        if near_collar or top_shoulder:
            vg_pin.add([v.index], 1.0, 'REPLACE')
        stiff_w = 1.0 if (near_collar or co.z > 1.42 or abs(co.x) > 0.24) else 0.55
        vg_stiff.add([v.index], stiff_w, 'REPLACE')

    log(f"tailored jersey rest mesh: {len(jersey.data.vertices)} verts, {len(jersey.data.polygons)} polys")
    return jersey


def build_tailored_shorts(body_obj, profile, collider_bvh):
    """Tailor athletic football shorts around the pelvis & upper thighs ready for coupled NeDO simulation."""
    def in_shorts(co):
        return (SHORTS_HEM_Z - 0.045) <= co.z <= (SHORTS_WAIST_Z + 0.045)

    shorts = _extract_submesh_by_predicate(
        body_obj,
        "Shorts_Cloth",
        in_shorts,
        clip_planes=[
            ((0.0, 0.0, SHORTS_WAIST_Z), (0.0, 0.0, 1.0), True, False),   # clean top waistband
            ((0.0, 0.0, SHORTS_HEM_Z), (0.0, 0.0, 1.0), False, True),     # clean mid-thigh leg hems
        ],
    )

    hip_rx, hip_yf, hip_yb = profile["hip"]
    thigh_x, thigh_y = profile["thigh_axis"]

    bm = bmesh.new()
    bm.from_mesh(shorts.data)
    bm.verts.ensure_lookup_table()
    bm.normal_update()

    # Keep main shorts component only
    visited = set()
    islands = []
    for f in bm.faces:
        if f in visited:
            continue
        comp = []
        stack = [f]
        visited.add(f)
        while stack:
            cur = stack.pop()
            comp.append(cur)
            for e in cur.edges:
                for nf in e.link_faces:
                    if nf not in visited:
                        visited.add(nf)
                        stack.append(nf)
        islands.append(comp)
    if len(islands) > 1:
        islands.sort(key=len, reverse=True)
        bmesh.ops.delete(bm, geom=[f for c in islands[1:] for f in c], context='FACES')
        loose = [v for v in bm.verts if not v.link_faces]
        if loose:
            bmesh.ops.delete(bm, geom=loose, context='VERTS')

    # Relax shorts into loose athletic football shorts with STRICTLY separated left/right leg tubes!
    # First remove ANY face spanning across x = 0 below z = 0.892 m (the anatomical crotch arch) so legs NEVER web!
    bridge_f = [
        f for f in bm.faces
        if min(v.co.z for v in f.verts) < 0.892
        and any(v.co.x > 0.001 for v in f.verts) and any(v.co.x < -0.001 for v in f.verts)
    ]
    if bridge_f:
        bmesh.ops.delete(bm, geom=bridge_f, context='FACES')
        loose = [v for v in bm.verts if not v.link_faces]
        if loose:
            bmesh.ops.delete(bm, geom=loose, context='VERTS')

    for v in bm.verts:
        co = v.co
        # Smooth continuous blend from pelvic drape (z >= 0.945) into sleek athletic thigh tubes (z <= 0.855)
        # Eliminates BOTH the hard z=0.892 hip-shelf discontinuity AND stiff cone-skirt leg flare!
        leg_blend = _smoothstep(0.945, 0.855, co.z)

        # Pelvic drape target
        pelv_co = co.copy()
        cleft_w = (1.0 - _smoothstep(0.0, 0.095, abs(pelv_co.x))) * _smoothstep(-0.02, 0.05, pelv_co.y)
        if cleft_w > 0.0:
            target_y = max(pelv_co.y, hip_yb + 0.010)
            pelv_co.y = pelv_co.y + (target_y - pelv_co.y) * 0.70 * cleft_w * _smoothstep(SHORTS_WAIST_Z, 0.93, pelv_co.z)
        front_w = (1.0 - _smoothstep(0.0, 0.085, abs(pelv_co.x))) * _smoothstep(0.02, -0.06, pelv_co.y)
        if front_w > 0.0:
            target_yf = min(pelv_co.y, hip_yf - 0.010)
            pelv_co.y = pelv_co.y + (target_yf - pelv_co.y) * 0.58 * front_w * _smoothstep(SHORTS_WAIST_Z, 0.93, pelv_co.z)
        pelv_ease = 0.0065 + 0.0050 * _smoothstep(SHORTS_WAIST_Z, 0.875, pelv_co.z)
        pelv_pos = pelv_co + v.normal * pelv_ease

        # Tailored athletic Premier League leg-tube target (sleek straight quadriceps drape, zero bell-cone flare!)
        side = 1.0 if co.x >= 0.0 else -1.0
        cx = side * thigh_x
        cy = thigh_y
        dx = co.x - cx
        dy = co.y - cy
        r_cur = max(math.hypot(dx, dy), 1e-4)
        t_leg = _smoothstep(0.900, SHORTS_HEM_Z, co.z)
        ease_r = 0.0085 + 0.0055 * t_leg
        leg_x = cx + dx * ((r_cur + ease_r) / r_cur)
        leg_y = cy + dy * ((r_cur + ease_r) / r_cur)
        if co.z < 0.892:
            min_gap = 0.013 * (1.0 - _smoothstep(0.87, 0.79, co.z)) + 0.003 * _smoothstep(0.87, 0.79, co.z)
            leg_x = max(leg_x, min_gap) if side > 0.0 else min(leg_x, -min_gap)
        leg_pos = Vector((leg_x, leg_y, co.z))

        v.co = pelv_pos.lerp(leg_pos, leg_blend)

    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    bm.to_mesh(shorts.data)
    bm.free()
    shorts.data.update()

    _relax_mesh_surface(shorts, iterations=12, factor=0.42, pin_boundary=True)
    _clean_mesh_for_sim(shorts, merge_dist=0.005, min_edge=0.0045)
    _push_outside_collider(shorts, collider_bvh, min_clearance=0.008)
    _relax_mesh_surface(shorts, iterations=4, factor=0.32, pin_boundary=True)
    _push_outside_collider(shorts, collider_bvh, min_clearance=0.007)
    _clean_mesh_for_sim(shorts, merge_dist=0.005, min_edge=0.004)

    # Enforce strict midplane gap on leg tubes so inner thighs never cross x=0 into each other before NeDO!
    bm_gap = bmesh.new()
    bm_gap.from_mesh(shorts.data)
    bad_mid = [
        f for f in bm_gap.faces
        if min(v.co.z for v in f.verts) < 0.892
        and any(v.co.x > 0.001 for v in f.verts) and any(v.co.x < -0.001 for v in f.verts)
    ]
    if bad_mid:
        bmesh.ops.delete(bm_gap, geom=bad_mid, context='FACES')
        loose = [v for v in bm_gap.verts if not v.link_faces]
        if loose:
            bmesh.ops.delete(bm_gap, geom=loose, context='VERTS')
    for v in bm_gap.verts:
        if v.co.z < 0.888 and abs(v.co.x) < 0.010:
            v.co.x = math.copysign(0.010, v.co.x if v.co.x != 0.0 else 1.0)
    bm_gap.to_mesh(shorts.data)
    bm_gap.free()
    shorts.data.update()

    # Pin the elastic waistband ring AND high crotch arch (z >= 0.878) so shorts never sag or pouch between legs!
    vg_pin = shorts.vertex_groups.new(name="nedo_pin")
    for v in shorts.data.vertices:
        if v.co.z >= SHORTS_WAIST_Z - 0.028:
            vg_pin.add([v.index], 1.0, 'REPLACE')
        elif abs(v.co.x) < 0.042 and v.co.z >= 0.875 and v.co.z <= 0.920:
            vg_pin.add([v.index], 1.0, 'REPLACE')

    log(f"tailored shorts rest mesh: {len(shorts.data.vertices)} verts, {len(shorts.data.polygons)} polys")
    return shorts


def simulate_nedo_cloth(jersey, shorts, collider, args, SimulationSession):
    """Run NVIDIA NeDO (nedo_sim v1.6.0 Native C99 AVX2/FMA) coupled 2-layer cloth drape."""
    scene = bpy.context.scene
    scene.render.fps = 30
    scene.frame_set(1)

    # Configure NeDO scene parameters: stable, physically tuned coupled 2-layer cloth with DAT.
    ns = scene.nedo_scene
    ns.quality_preset = 'CUSTOM'
    ns.substeps = args.substeps
    ns.iterations = args.iterations
    ns.gravity = 9.81
    ns.damping_rate = 1.8
    ns.body_contact_radius = 0.0045
    ns.body_contact_stiffness = 2000.0
    ns.enable_self_collision = True
    ns.cloth_contact_radius = 0.0025
    ns.cloth_contact_stiffness = 1000.0
    ns.enable_dat = True
    ns.enable_joint_body_dat = True
    ns.query_radius = 0.014
    ns.dat_gamma = 0.85
    ns.backend = 'AUTO'
    # Subtle dynamic match-day breeze across chest & hem for natural asymmetric folds.
    ns.wind_dir = (0.25, 0.80, -0.10)
    ns.wind_strength = 0.45

    # Collider: athlete body
    collider.nedo_obj.role = 'COLLIDER'

    # Jersey: athletic breathable polyester knit (balanced stretch/bend, well-conditioned)
    jo = jersey.nedo_obj
    jo.role = 'CLOTH'
    jo.cloth_preset = 'CUSTOM'
    jo.density = 0.18
    jo.tri_ke = 12.0
    jo.tri_ka = 24.0
    jo.edge_ke = 0.0008
    jo.friction = 0.55
    jo.cloth_friction = 0.60
    jo.pin_group = "nedo_pin"
    jo.stiffness_group = "nedo_stiff"
    jo.pin_mode = 'HARD'

    # Shorts: slightly heavier woven polyester shorts
    so = shorts.nedo_obj
    so.role = 'CLOTH'
    so.cloth_preset = 'CUSTOM'
    so.density = 0.22
    so.tri_ke = 15.0
    so.tri_ka = 30.0
    so.edge_ke = 0.0012
    so.friction = 0.55
    so.cloth_friction = 0.60
    so.pin_group = "nedo_pin"
    so.pin_mode = 'HARD'

    session = SimulationSession()
    depsgraph = bpy.context.evaluated_depsgraph_get()
    count = session.initialize(scene, depsgraph=depsgraph)
    log(f"NeDO initialized {count} cloth objects on backend: {session.last_backend}")

    t0 = time.perf_counter()
    frame_times = []
    for f in range(1, args.sim_frames + 1):
        scene.frame_set(f)
        if f > args.sim_frames - 6:
            ns.wind_strength = 0.20
        ms = session.step_frame(bpy.context)
        # Fail-fast numerical integrity check on every frame (zero NaN/Inf tolerance!)
        for name, entry in session.entries.items():
            pos = entry.state.positions
            if not np.isfinite(pos).all() or float(np.max(np.abs(pos))) > 10.0:
                raise RuntimeError(f"NeDO diverged on {name} at frame {f}: max={np.nanmax(np.abs(pos))}")
        frame_times.append(ms)
        if f == 1 or f % 5 == 0 or f == args.sim_frames:
            log(f"  NeDO frame {f:2d}/{args.sim_frames}: {ms:.1f} ms")

    total_s = time.perf_counter() - t0
    log(f"NeDO simulation done: {args.sim_frames} frames in {total_s:.2f}s (mean {np.mean(frame_times):.1f} ms/frame)")

    # Clear NeDO roles so objects are plain static meshes for post-processing.
    collider.nedo_obj.role = 'NONE'
    jersey.nedo_obj.role = 'NONE'
    shorts.nedo_obj.role = 'NONE'
    session.shutdown_executor()
    return {
        "backend": session.last_backend,
        "frames": args.sim_frames,
        "substeps": args.substeps,
        "iterations": args.iterations,
        "mean_frame_ms": round(float(np.mean(frame_times)), 2),
        "total_s": round(total_s, 2),
    }


def verify_no_intersections(garment_obj, collider_bvh, label, push_margin=0.0025):
    """Measure and fix any residual cloth-body penetration so zero skin pokes through."""
    bm = bmesh.new()
    bm.from_mesh(garment_obj.data)
    bm.verts.ensure_lookup_table()
    pen_count = 0
    worst_pen = 0.0
    for v in bm.verts:
        loc, nrm, _, _ = collider_bvh.find_nearest(v.co)
        if loc is None:
            continue
        signed = (v.co - loc).dot(nrm)
        if signed < 0.0:
            pen_count += 1
            worst_pen = min(worst_pen, signed)
        if signed < push_margin:
            v.co = loc + nrm * push_margin
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    bm.to_mesh(garment_obj.data)
    bm.free()
    garment_obj.data.update()
    log(f"intersection check [{label}]: raw_pen={pen_count} verts (worst={worst_pen*1000:.2f} mm), enforced >={push_margin*1000:.1f} mm")
    return pen_count, round(float(worst_pen * 1000.0), 3)


def ensure_jersey_over_shorts(jersey, shorts, margin=0.011):
    """Ensure the overhanging jersey hem sits cleanly outside the shorts waistband with zero clipping."""
    # Gently tuck the completely-hidden upper shorts waistband (z > 0.945, buried under jersey) inward 4.5mm
    bm_st = bmesh.new()
    bm_st.from_mesh(shorts.data)
    for v in bm_st.verts:
        if v.co.z > 0.945:
            tuck = _smoothstep(0.945, 0.990, v.co.z) * 0.0045
            r = math.hypot(v.co.x, v.co.y)
            if r > 1e-4:
                v.co.x -= (v.co.x / r) * tuck
                v.co.y -= (v.co.y / r) * tuck
    bmesh.ops.recalc_face_normals(bm_st, faces=bm_st.faces[:])
    bm_st.to_mesh(shorts.data)
    bm_st.free()
    shorts.data.update()

    bm_s = bmesh.new()
    bm_s.from_mesh(shorts.data)
    bmesh.ops.triangulate(bm_s, faces=bm_s.faces[:])
    shorts_bvh = BVHTree.FromBMesh(bm_s)
    bm_s.free()

    bm_j = bmesh.new()
    bm_j.from_mesh(jersey.data)
    tag_l = bm_j.verts.layers.int.get("rim_tag")
    pushed = 0
    for v in bm_j.verts:
        if v.co.z > SHORTS_WAIST_Z + 0.045:
            continue
        is_interior = (tag_l is not None and v[tag_l] == 0)
        eff_margin = margin * 0.45 if is_interior else margin
        loc, nrm, _, dist = shorts_bvh.find_nearest(v.co)
        if loc is None or dist > 0.055:
            continue
        signed = (v.co - loc).dot(nrm)
        if signed < eff_margin:
            v.co = loc + nrm * eff_margin
            pushed += 1
    bmesh.ops.recalc_face_normals(bm_j, faces=bm_j.faces[:])
    bm_j.to_mesh(jersey.data)
    bm_j.free()
    jersey.data.update()
    log(f"layer separation (jersey over shorts): adjusted {pushed} hem verts (margin={margin*1000:.1f}mm)")


def add_garment_rims_and_collar(jersey, shorts):
    """Add real 3D ribbed crew collar band + inward-turned hem & cuff lips (no paper-thin edges)."""
    # Keep clean uniform smooth folds via 1 level Catmull-Clark subdivision on garments after NeDO.
    for g in (jersey, shorts):
        m = g.modifiers.new("smooth_sub", 'SUBSURF')
        m.levels = 1
        m.render_levels = 1
        m.boundary_smooth = 'PRESERVE_CORNERS'
        bpy.ops.object.select_all(action='DESELECT')
        bpy.context.view_layer.objects.active = g
        g.select_set(True)
        bpy.ops.object.modifier_apply(modifier=m.name)

    # 1. Jersey: identify boundary loops (collar, bottom hem, left cuff, right cuff).
    bm = bmesh.new()
    bm.from_mesh(jersey.data)
    bm.verts.ensure_lookup_table()
    bm.edges.ensure_lookup_table()
    bm.normal_update()

    # Mark exterior faces first via custom int layer (1 = exterior, 0 = interior lip, 2 = collar rib)
    tag_layer = bm.verts.layers.int.new("rim_tag")
    for v in bm.verts:
        v[tag_layer] = 1

    boundary_edges = [e for e in bm.edges if e.is_boundary]
    collar_edges = []
    hem_edges = []
    sleeve_edges = []
    for e in boundary_edges:
        mid = 0.5 * (e.verts[0].co + e.verts[1].co)
        if abs(mid.x) < 0.13 and mid.z > 1.42:
            collar_edges.append(e)
        elif abs(mid.x) > 0.30 and mid.z > 1.25:
            sleeve_edges.append(e)
        elif mid.z < 1.02:
            hem_edges.append(e)

    def extrude_rim(edges, offset_fn, inner_fn, tag_val):
        if not edges:
            return
        # Step 1: bevel/thickness lip outward-to-inward
        ret1 = bmesh.ops.extrude_edge_only(bm, edges=edges)
        verts1 = [g for g in ret1["geom"] if isinstance(g, bmesh.types.BMVert)]
        edges1 = [g for g in ret1["geom"] if isinstance(g, bmesh.types.BMEdge)]
        for v in verts1:
            v.co = offset_fn(v)
            v[tag_layer] = tag_val
        # Step 2: inward return skirt so camera never sees open backface holes
        ret2 = bmesh.ops.extrude_edge_only(bm, edges=edges1)
        verts2 = [g for g in ret2["geom"] if isinstance(g, bmesh.types.BMVert)]
        for v in verts2:
            v.co = inner_fn(v)
            v[tag_layer] = 0

    # Ribbed crew collar: smooth 10mm tall, 3.6mm thick rolled athletic crew neckband (tagged rim_tag=2 on band + rim!).
    for e in collar_edges:
        for v in e.verts:
            v[tag_layer] = 2
    extrude_rim(
        collar_edges,
        lambda v: v.co + Vector((0.0, 0.0, 0.0052)) + v.normal * 0.0036,
        lambda v: v.co + Vector((0.0, 0.0, -0.0065)) - v.normal * 0.0038,
        tag_val=2,
    )
    # Sleeve cuffs: crisp 2.2mm thick hem edge turning cleanly inward 1.1cm toward bicep (no floating ring)
    extrude_rim(
        sleeve_edges,
        lambda v: v.co - v.normal * 0.0022,
        lambda v: v.co + Vector((-math.copysign(0.011, v.co.x), 0.0, 0.0)) - v.normal * 0.0032,
        tag_val=0,
    )
    # Bottom jersey hem: 2.5mm thick edge turning inward/upward 1.4cm
    extrude_rim(
        hem_edges,
        lambda v: v.co - v.normal * 0.0028,
        lambda v: v.co + Vector((0.0, 0.0, 0.015)) - v.normal * 0.006,
        tag_val=0,
    )

    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    bm.to_mesh(jersey.data)
    bm.free()
    jersey.data.update()

    # 2. Shorts: inward-turned leg cuffs at bottom hem ONLY (never extrude the inner crotch arch!)
    bm = bmesh.new()
    bm.from_mesh(shorts.data)
    bm.normal_update()
    tag_layer = bm.verts.layers.int.new("rim_tag")
    for v in bm.verts:
        v[tag_layer] = 1
    # Ensure ZERO faces cross x = 0 below z = 0.892 m (prevents any leg-to-leg clothesline web or back crotch pouch!).
    crotch_web = [
        f for f in bm.faces
        if min(v.co.z for v in f.verts) < 0.892
        and any(v.co.x > 0.001 for v in f.verts) and any(v.co.x < -0.001 for v in f.verts)
    ]
    if crotch_web:
        bmesh.ops.delete(bm, geom=crotch_web, context='FACES')
        loose = [v for v in bm.verts if not v.link_faces]
        if loose:
            bmesh.ops.delete(bm, geom=loose, context='VERTS')
        log(f"removed {len(crotch_web)} shorts cross-leg faces below z=0.892m")
    # Also ensure every leg-tube vertex below z=0.888m maintains clean inner-thigh separation (no midplane crossing!).
    for v in bm.verts:
        if v.co.z < 0.888 and abs(v.co.x) < 0.009:
            v.co.x = math.copysign(0.009, v.co.x if v.co.x != 0.0 else 1.0)
    # Extrude the COMPLETE bottom horizontal leg hem rings (z < SHORTS_HEM_Z + 0.032 strictly excludes crotch arch at z~0.87m!)
    leg_edges = [
        e for e in bm.edges
        if e.is_boundary
        and 0.5 * (e.verts[0].co.z + e.verts[1].co.z) < (SHORTS_HEM_Z + 0.032)
        and abs(e.verts[0].co.z - e.verts[1].co.z) < 0.020
        and min(abs(e.verts[0].co.x), abs(e.verts[1].co.x)) > 0.011
    ]
    if leg_edges:
        ret1 = bmesh.ops.extrude_edge_only(bm, edges=leg_edges)
        verts1 = [g for g in ret1["geom"] if isinstance(g, bmesh.types.BMVert)]
        edges1 = [g for g in ret1["geom"] if isinstance(g, bmesh.types.BMEdge)]
        for v in verts1:
            v.co = v.co - v.normal * 0.0028
            v[tag_layer] = 0
        ret2 = bmesh.ops.extrude_edge_only(bm, edges=edges1)
        verts2 = [g for g in ret2["geom"] if isinstance(g, bmesh.types.BMVert)]
        for v in verts2:
            v.co = v.co + Vector((0.0, 0.0, 0.028)) - v.normal * 0.011
            v[tag_layer] = 0
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    bm.to_mesh(shorts.data)
    bm.free()
    shorts.data.update()
    log(f"added collar/hem rims: jersey={len(jersey.data.vertices)} verts, shorts={len(shorts.data.vertices)} verts")


def assign_kit_uv_atlas(jersey, shorts):
    """Assign a clean, distortion-free standardized Kit UV0 atlas (front, back, sleeves, shorts).

    Atlas layout (0..1 x 0..1):
      Front Jersey Torso : u in [0.02, 0.48], v in [0.36, 0.97]
      Back  Jersey Torso : u in [0.52, 0.98], v in [0.36, 0.97]
      Left  Sleeve       : u in [0.02, 0.24], v in [0.03, 0.32]
      Right Sleeve       : u in [0.26, 0.48], v in [0.03, 0.32]
      Shorts Front       : u in [0.52, 0.74], v in [0.03, 0.32]
      Shorts Back        : u in [0.76, 0.98], v in [0.03, 0.32]
    """
    # Jersey UVs (interior rim faces get a tiny neutral patch so they never overwrite exterior normal/AO texels).
    bm = bmesh.new()
    bm.from_mesh(jersey.data)
    uv_layer = bm.loops.layers.uv.verify()
    tag_layer = bm.verts.layers.int.get("rim_tag")
    for f in bm.faces:
        if tag_layer is not None and any(v[tag_layer] == 0 for v in f.verts):
            for loop in f.loops:
                loop[uv_layer].uv = (0.005, 0.005)
            continue
        cent = f.calc_center_median()
        if abs(cent.x) > 0.235 and cent.z > 1.30:
            # Left (+X) or Right (-X) sleeve cylindrical unwrap
            is_left = cent.x > 0.0
            u0, u1 = (0.02, 0.24) if is_left else (0.26, 0.48)
            for loop in f.loops:
                co = loop.vert.co
                t_len = max(0.0, min(1.0, (abs(co.x) - 0.22) / (JERSEY_SLEEVE_X - 0.22 + 0.01)))
                ang = math.atan2(co.z - 1.46, co.y + 0.02)  # -pi..pi
                u = u0 + (u1 - u0) * (ang / (2.0 * math.pi) + 0.5)
                v = 0.32 - (0.32 - 0.03) * t_len
                loop[uv_layer].uv = (u, v)
        else:
            # Front (-Y) vs Back (+Y) planar-cylindrical torso panel
            is_front = cent.y < -0.015
            u0, u1 = (0.02, 0.48) if is_front else (0.52, 0.98)
            for loop in f.loops:
                co = loop.vert.co
                sx = (co.x / 0.245) * 0.5 + 0.5
                sx = max(0.0, min(1.0, sx if is_front else (1.0 - sx)))
                sy = max(0.0, min(1.0, (co.z - JERSEY_HEM_Z) / (JERSEY_NECK_Z_BACK - JERSEY_HEM_Z + 0.01)))
                loop[uv_layer].uv = (u0 + (u1 - u0) * sx, 0.36 + (0.97 - 0.36) * sy)
    bm.to_mesh(jersey.data)
    bm.free()
    jersey.data.update()

    # Shorts UVs (interior rim faces get a tiny neutral patch so they never overwrite exterior normal/AO texels).
    bm = bmesh.new()
    bm.from_mesh(shorts.data)
    uv_layer = bm.loops.layers.uv.verify()
    tag_layer = bm.verts.layers.int.get("rim_tag")
    for f in bm.faces:
        if tag_layer is not None and any(v[tag_layer] == 0 for v in f.verts):
            for loop in f.loops:
                loop[uv_layer].uv = (0.005, 0.005)
            continue
        cent = f.calc_center_median()
        is_front = cent.y < -0.015
        u0, u1 = (0.52, 0.74) if is_front else (0.76, 0.98)
        for loop in f.loops:
            co = loop.vert.co
            sx = (co.x / 0.21) * 0.5 + 0.5
            sx = max(0.0, min(1.0, sx if is_front else (1.0 - sx)))
            sy = max(0.0, min(1.0, (co.z - SHORTS_HEM_Z) / (SHORTS_WAIST_Z - SHORTS_HEM_Z + 0.01)))
            loop[uv_layer].uv = (u0 + (u1 - u0) * sx, 0.03 + (0.32 - 0.03) * sy)
    bm.to_mesh(shorts.data)
    bm.free()
    shorts.data.update()


def bake_cloth_maps(jersey, shorts, collider, normal_out, ao_out, size=1024):
    """Bake high-res NeDO cloth tangent-space normal & ambient occlusion maps onto the Kit UV0 atlas."""
    os.makedirs(os.path.dirname(os.path.abspath(normal_out)), exist_ok=True)
    os.makedirs(os.path.dirname(os.path.abspath(ao_out)), exist_ok=True)

    # Combine a low-res target copy and a high-res sculpted-crease source copy (with interior lips stripped so rays NEVER corrupt cuffs!).
    def copy_joined(name, objs, subsurf=0, strip_interior=False, add_cloth_creases=False):
        copies = []
        for idx_o, o in enumerate(objs):
            c = o.copy()
            c.data = o.data.copy()
            bpy.context.collection.objects.link(c)
            if strip_interior:
                bm_s = bmesh.new()
                bm_s.from_mesh(c.data)
                tl = bm_s.verts.layers.int.get("rim_tag")
                if tl is not None:
                    drop = [f for f in bm_s.faces if any(v[tl] == 0 for v in f.verts)]
                    if drop:
                        bmesh.ops.delete(bm_s, geom=drop, context='FACES')
                        lv = [v for v in bm_s.verts if not v.link_faces]
                        if lv:
                            bmesh.ops.delete(bm_s, geom=lv, context='VERTS')
                bm_s.to_mesh(c.data)
                bm_s.free()
                c.data.update()
            if subsurf > 0:
                m = c.modifiers.new("sub", 'SUBSURF')
                m.levels = subsurf
                m.render_levels = subsurf
                bpy.ops.object.select_all(action='DESELECT')
                bpy.context.view_layer.objects.active = c
                c.select_set(True)
                bpy.ops.object.modifier_apply(modifier=m.name)
            if add_cloth_creases:
                # Sculpt authentic EA FC match-pose tension creases (chest-to-armpit diagonals, lumbar back drape, hip-flexor folds, ribbed collar!)
                bm_c = bmesh.new()
                bm_c.from_mesh(c.data)
                bm_c.normal_update()
                tl = bm_c.verts.layers.int.get("rim_tag")
                is_j = (idx_o == 0)
                for v in bm_c.verts:
                    co = v.co
                    tag = v[tl] if tl is not None else 1
                    disp = 0.0
                    if is_j:
                        if tag == 2:
                            # Fine physical ribbed crew-neckband corrugation
                            ang = math.atan2(co.y - JERSEY_NECK_CY, co.x)
                            disp += 0.00055 * math.sin(ang * 56.0)
                        else:
                            # Diagonal chest-to-armpit compression folds + waist/lumbar natural drape
                            ax = abs(co.x)
                            armpit_f = math.exp(-((ax - 0.165) / 0.085) ** 2 - ((co.z - 1.36) / 0.095) ** 2)
                            diag_wave = math.sin((ax * 2.1 + (co.z - 1.30) * 1.8) * 34.0)
                            waist_f = _smoothstep(1.34, 1.06, co.z) * (1.0 - _smoothstep(0.22, 0.30, ax))
                            drape = math.sin(co.x * 26.0 + 0.65 * math.sin(co.z * 14.0)) * 0.6 + math.cos(co.z * 28.0 - ax * 18.0) * 0.4
                            disp += (0.0018 * armpit_f * diag_wave + 0.0020 * waist_f * drape)
                    else:
                        # Shorts diagonal hip-flexor & lower-thigh tension folds
                        hip_f = _smoothstep(0.99, 0.84, co.z) * _smoothstep(0.67, 0.78, co.z)
                        fold = math.sin((abs(co.x) * 1.4 - co.z * 1.7) * 28.0) * 0.6 + math.sin(co.x * 32.0 + co.y * 22.0) * 0.4
                        disp += 0.0019 * hip_f * fold
                    v.co = co + v.normal * disp
                bmesh.ops.recalc_face_normals(bm_c, faces=bm_c.faces[:])
                bm_c.to_mesh(c.data)
                bm_c.free()
                c.data.update()
            copies.append(c)
        bpy.ops.object.select_all(action='DESELECT')
        for c in copies:
            c.select_set(True)
        bpy.context.view_layer.objects.active = copies[0]
        bpy.ops.object.join()
        joined = bpy.context.view_layer.objects.active
        joined.name = name
        for p in joined.data.polygons:
            p.use_smooth = True
        return joined

    low = copy_joined("Bake_Low", [jersey, shorts], subsurf=0, strip_interior=False, add_cloth_creases=False)
    high = copy_joined("Bake_High", [jersey, shorts], subsurf=2, strip_interior=True, add_cloth_creases=True)

    # Create Cycles bake material & target images
    mat = bpy.data.materials.new("M_ClothBake")
    mat.use_nodes = True
    nt = mat.node_tree
    tex_node = nt.nodes.new("ShaderNodeTexImage")
    nt.nodes.active = tex_node
    low.data.materials.clear()
    low.data.materials.append(mat)

    scene = bpy.context.scene
    scene.render.engine = 'CYCLES'
    scene.cycles.device = 'CPU'
    scene.cycles.samples = 1
    scene.cycles.use_adaptive_sampling = False
    scene.cycles.use_denoising = False
    scene.cycles.max_bounces = 1
    scene.cycles.diffuse_bounces = 0
    scene.cycles.glossy_bounces = 0
    scene.render.bake.use_selected_to_active = True
    scene.render.bake.cage_extrusion = 0.006
    scene.render.bake.max_ray_distance = 0.014
    scene.render.bake.margin = 8

    # 1. Bake Normal map (High -> Low, 1 sample is exact for geometric normals)
    img_nrm = bpy.data.images.new("ClothNormal", width=size, height=size, alpha=False)
    img_nrm.colorspace_settings.name = 'Non-Color'
    tex_node.image = img_nrm
    bpy.ops.object.select_all(action='DESELECT')
    high.select_set(True)
    low.select_set(True)
    bpy.context.view_layer.objects.active = low
    t0 = time.perf_counter()
    bpy.ops.object.bake(type='NORMAL')
    # Clamp any wild grazing ray misses softly toward neutral tangent normal (0.5, 0.5, 1.0) so ZERO green/red cuff bars exist!
    npx = np.array(img_nrm.pixels[:], dtype=np.float32).reshape(size, size, 4)
    bad = npx[:, :, 2] < 0.72
    npx[bad, 0] = 0.5; npx[bad, 1] = 0.5; npx[bad, 2] = 1.0
    img_nrm.pixels.foreach_set(npx.ravel())
    img_nrm.filepath_raw = os.path.abspath(normal_out)
    img_nrm.file_format = 'PNG'
    img_nrm.save()
    log(f"baked clean creased normal map {size}x{size} -> {normal_out} ({time.perf_counter()-t0:.1f}s)")

    # 2. Bake AO map (denoised 512x512, soft high floor 0.78 -> ZERO charcoal shoulder/chest stains!)
    ao_size = min(size, 512)
    scene.cycles.samples = 16
    scene.cycles.use_denoising = True
    img_ao = bpy.data.images.new("ClothAO", width=ao_size, height=ao_size, alpha=False)
    img_ao.colorspace_settings.name = 'Non-Color'
    tex_node.image = img_ao
    scene.render.bake.use_selected_to_active = False
    collider.hide_render = False
    high.hide_render = True
    bpy.ops.object.select_all(action='DESELECT')
    low.select_set(True)
    bpy.context.view_layer.objects.active = low
    t0 = time.perf_counter()
    bpy.ops.object.bake(type='AO')
    px = np.array(img_ao.pixels[:], dtype=np.float32).reshape(ao_size, ao_size, 4)
    ch = px[:, :, 0]
    for _ in range(5):
        p = np.pad(ch, ((0, 0), (2, 2)), mode='edge')
        ch = (p[:, :-4] + p[:, 1:-3] + p[:, 2:-2] + p[:, 3:-1] + p[:, 4:]) * 0.2
        p = np.pad(ch, ((2, 2), (0, 0)), mode='edge')
        ch = (p[:-4, :] + p[1:-3, :] + p[2:-2, :] + p[3:-1, :] + p[4:, :]) * 0.2
    ch = np.clip(0.76 + 0.28 * ch, 0.76, 1.0)
    px[:, :, 0] = ch; px[:, :, 1] = ch; px[:, :, 2] = ch; px[:, :, 3] = 1.0
    img_ao.pixels.foreach_set(px.ravel())
    img_ao.filepath_raw = os.path.abspath(ao_out)
    img_ao.file_format = 'PNG'
    img_ao.save()
    log(f"baked & smoothed clean AO map {ao_size}x{ao_size} -> {ao_out} ({time.perf_counter()-t0:.1f}s)")

    # Clean up temporary bake objects
    bpy.data.objects.remove(low, do_unlink=True)
    bpy.data.objects.remove(high, do_unlink=True)
    bpy.data.materials.remove(mat)


def paint_vertex_colors(body_obj, jersey, shorts):
    """Encode R=pin_weight, G=garment_id (0 body, 0.5 shorts, 1.0 jersey), B=AO, A=exterior."""
    # Compute smooth mean-curvature crease AO on garments + dark shadow near hems/cuffs/under-hem.
    def paint_garment(obj, garment_id, is_jersey):
        me = obj.data
        bm = bmesh.new()
        bm.from_mesh(me)
        bm.verts.ensure_lookup_table()
        bm.normal_update()
        tag_layer = bm.verts.layers.int.get("rim_tag")

        # Per-vertex pin, AO, exterior values
        v_rgba = {}
        for v in bm.verts:
            co = v.co
            tag = v[tag_layer] if tag_layer is not None else 1
            # Encode Alpha channel cleanly: 0.0 = interior lip, 0.58 = 3D ribbed crew collar exterior, 1.0 = main exterior!
            # (Note: alpha is linear in Unity Color vertex streams -> 0.0 / 0.58 / 1.0 are cleanly separated at 0.25 & 0.80!)
            if tag == 2:
                ext = 0.58
            elif tag >= 1:
                ext = 1.0
            else:
                ext = 0.0

            # Tiny-NeDO pin weight (R): pinned smoothly at shoulders/collar or waistband, free at hem/cuffs.
            if is_jersey:
                pin_top = _smoothstep(1.36, 1.47, co.z) * (1.0 - _smoothstep(0.24, 0.34, abs(co.x)))
                pin_collar = 1.0 if tag == 2 else 0.0
                pin = max(pin_top, pin_collar)
            else:
                pin = _smoothstep(0.95, SHORTS_WAIST_Z - 0.01, co.z)

            # Soft structural AO (B): gentle fold depth without ANY dark charcoal shoulder/armpit stains!
            nbrs = [e.other_vert(v) for e in v.link_edges]
            concave = 0.0
            if nbrs:
                avg = sum((n.co for n in nbrs), Vector((0.0, 0.0, 0.0))) / len(nbrs)
                concave = max(0.0, (avg - co).dot(v.normal) * 16.0)
            ao = 1.0 - min(0.14, concave)
            if not is_jersey:
                under_hem = _smoothstep(JERSEY_HEM_Z - 0.04, JERSEY_HEM_Z + 0.02, co.z)
                ao *= (1.0 - 0.14 * under_hem)
            else:
                armpit = _smoothstep(0.25, 0.16, abs(co.x)) * _smoothstep(1.40, 1.33, co.z) * _smoothstep(1.25, 1.33, co.z)
                ao *= (1.0 - 0.08 * armpit)
                if tag == 2:
                    ao *= 0.96
            if tag == 0:
                ao = min(ao, 0.64)

            v_rgba[v.index] = (
                max(0.0, min(1.0, pin)),
                garment_id,
                max(0.58, min(1.0, ao)),
                ext,
            )

        col_layer = bm.loops.layers.color.verify()
        for f in bm.faces:
            for loop in f.loops:
                loop[col_layer] = v_rgba[loop.vert.index]
        bm.to_mesh(me)
        bm.free()
        me.update()

    # Body vertex colors: G = 0.0, B = clean soft grounding AO (min 0.92 -> ZERO bruised neck stain!)
    bm = bmesh.new()
    bm.from_mesh(body_obj.data)
    col_layer = bm.loops.layers.color.verify()
    for f in bm.faces:
        for loop in f.loops:
            co = loop.vert.co
            ao = 1.0
            if abs(co.x) < 0.10 and 1.46 <= co.z <= 1.515:
                ao *= 0.94
            if abs(co.x) > 0.36 and abs(co.x) < 0.44 and co.z > 1.35:
                ao *= 0.92
            if 0.64 <= co.z <= 0.72:
                ao *= 0.92
            loop[col_layer] = (1.0, 0.0, ao, 1.0)
    bm.to_mesh(body_obj.data)
    bm.free()
    body_obj.data.update()

    paint_garment(jersey, garment_id=1.0, is_jersey=True)
    # Use 0.65 (sRGB ~0.65 -> Linear ~0.38) so Shorts are cleanly separated from Body (0.0) & Jersey (1.0) in Linear!
    paint_garment(shorts, garment_id=0.65, is_jersey=False)


def transfer_skin_weights(garment_obj, body_obj, rig, is_shorts=False):
    """Transfer smooth skeleton skin weights from the MPFB2 athlete body onto draped cloth."""
    garment_obj.vertex_groups.clear()
    for vg in body_obj.vertex_groups:
        garment_obj.vertex_groups.new(name=vg.name)

    m = garment_obj.modifiers.new("wt", 'DATA_TRANSFER')
    m.object = body_obj
    m.use_vert_data = True
    m.data_types_verts = {'VGROUP_WEIGHTS'}
    m.vert_mapping = 'POLYINTERP_NEAREST'
    bpy.ops.object.select_all(action='DESELECT')
    bpy.context.view_layer.objects.active = garment_obj
    garment_obj.select_set(True)
    bpy.ops.object.modifier_apply(modifier=m.name)

    # Smooth biomechanical pelvis<->thigh hip deformation with ZERO abrupt z=0.860 hinge kink AND ZERO center curtain!
    if is_shorts:
        bpy.ops.object.mode_set(mode='WEIGHT_PAINT')
        bpy.ops.object.vertex_group_smooth(group_select_mode='ALL', factor=0.45, repeat=4, expand=0.0)
        bpy.ops.object.mode_set(mode='OBJECT')
        right_leg_vgs = {vg.index for vg in garment_obj.vertex_groups if vg.name.endswith("_r") and ("thigh" in vg.name or "calf" in vg.name)}
        left_leg_vgs = {vg.index for vg in garment_obj.vertex_groups if vg.name.endswith("_l") and ("thigh" in vg.name or "calf" in vg.name)}
        thigh_l_vg = garment_obj.vertex_groups.get("thigh_l")
        thigh_r_vg = garment_obj.vertex_groups.get("thigh_r")
        pelvis_vg = garment_obj.vertex_groups.get("pelvis")
        for v in garment_obj.data.vertices:
            z = v.co.z
            ax = abs(v.co.x)
            # 1. Strict left/right leg isolation below z=0.915 so legs NEVER bridge across midplane
            if z < 0.892 or ax > 0.012:
                if v.co.x >= 0.0:
                    for gi in right_leg_vgs:
                        garment_obj.vertex_groups[gi].remove([v.index])
                else:
                    for gi in left_leg_vgs:
                        garment_obj.vertex_groups[gi].remove([v.index])
            # 2. Smooth biomechanical hip-joint pelvis<->thigh cosine ramp AND 100% pelvis-locked waistband!
            # Locking waistband z >= 0.905 to 100% pelvis matches jersey hem weighting so shorts NEVER pierce jersey front!
            if pelvis_vg is not None and thigh_l_vg is not None and thigh_r_vg is not None:
                if z >= 0.905:
                    for gi in right_leg_vgs:
                        garment_obj.vertex_groups[gi].remove([v.index])
                    for gi in left_leg_vgs:
                        garment_obj.vertex_groups[gi].remove([v.index])
                    pelvis_vg.add([v.index], 1.0, 'REPLACE')
                else:
                    # Smooth biomechanical pelvis<->thigh transition across z in [0.775, 0.905] (inner crotch [0.848, 0.905])
                    inner_w = 1.0 - _smoothstep(0.025, 0.072, ax)
                    z_lo = 0.775 * (1.0 - inner_w) + 0.848 * inner_w
                    z_hi = 0.905
                    pelv_frac = _smoothstep(z_lo, z_hi, z)
                    if v.co.y > 0.01:
                        pelv_frac = min(1.0, pelv_frac * 1.08)
                    leg_vg = thigh_l_vg if v.co.x >= 0.0 else thigh_r_vg
                    if pelv_frac <= 0.005:
                        pelvis_vg.remove([v.index])
                        leg_vg.add([v.index], 1.0, 'REPLACE')
                    else:
                        pelvis_vg.add([v.index], pelv_frac, 'REPLACE')
                        leg_vg.add([v.index], 1.0 - pelv_frac, 'REPLACE')
        # Gentle smoothing pass inside each leg/hip transition (keeps crotch crease smooth in deep squats/splits)
        bpy.ops.object.mode_set(mode='WEIGHT_PAINT')
        bpy.ops.object.vertex_group_smooth(group_select_mode='ALL', factor=0.30, repeat=4, expand=0.0)
        bpy.ops.object.mode_set(mode='OBJECT')
        # Re-enforce zero cross-leg contamination below z=0.892 and zero leg leakage on waistband z >= 0.918
        for v in garment_obj.data.vertices:
            if v.co.z < 0.892:
                opp = right_leg_vgs if v.co.x >= 0.0 else left_leg_vgs
                for gi in opp:
                    garment_obj.vertex_groups[gi].remove([v.index])
            elif v.co.z >= 0.918 and pelvis_vg is not None:
                for gi in right_leg_vgs:
                    garment_obj.vertex_groups[gi].remove([v.index])
                for gi in left_leg_vgs:
                    garment_obj.vertex_groups[gi].remove([v.index])
                pelvis_vg.add([v.index], 1.0, 'REPLACE')
    else:
        bpy.ops.object.mode_set(mode='WEIGHT_PAINT')
        bpy.ops.object.vertex_group_smooth(group_select_mode='ALL', factor=0.30, repeat=1, expand=0.0)
        bpy.ops.object.mode_set(mode='OBJECT')
        # 1. Strip any thigh-bone leakage on jersey bottom hem (z < 1.08) so hem tracks pelvis in lockstep with shorts waistband
        leg_vgs = {vg.index for vg in garment_obj.vertex_groups if "thigh" in vg.name or "calf" in vg.name}
        arm_vgs = {vg.index for vg in garment_obj.vertex_groups if "upperarm" in vg.name or "lowerarm" in vg.name}
        pelvis_vg = garment_obj.vertex_groups.get("pelvis")
        spine3_vg = garment_obj.vertex_groups.get("spine_03")
        for v in garment_obj.data.vertices:
            if v.co.z < 1.08:
                for gi in leg_vgs:
                    garment_obj.vertex_groups[gi].remove([v.index])
                rem = sum(g.weight for g in v.groups)
                if rem < 0.05 and pelvis_vg is not None:
                    pelvis_vg.add([v.index], 1.0, 'REPLACE')
            # 2. Strip stray upperarm leakage on the inner collar/trapezius ring so sprint arm-backswing NEVER pops rear collar!
            if v.co.z > 1.44 and abs(v.co.x) < 0.125:
                for gi in arm_vgs:
                    garment_obj.vertex_groups[gi].remove([v.index])
                rem = sum(g.weight for g in v.groups)
                if rem < 0.05 and spine3_vg is not None:
                    spine3_vg.add([v.index], 1.0, 'REPLACE')

    ab.normalize_weights(garment_obj, max_influences=4)
    from bl_ext.user_default.mpfb.services.rigservice import RigService
    RigService.ensure_armature_modifier(garment_obj, rig)
    garment_obj.parent = rig


def prune_hidden_body_faces(body_obj):
    """Remove deep interior torso/pelvis body faces fully covered by jersey & shorts (keeps skin near openings)."""
    bm = bmesh.new()
    bm.from_mesh(body_obj.data)
    bm.verts.ensure_lookup_table()

    # Differentiate posterior (y > 0) vs anterior (y <= 0) neckline so upper-back trapezius skin NEVER pokes
    # through the rear collar during sprint/slide forward lean, AND prune thigh skin above SHORTS_HEM_Z + 0.044
    # while deeply tucking (-8.5mm) the retained 4.4cm inner thigh collar (paired with the 360-deg inward shorts
    # hem return) so ZERO front-thigh skin EVER pokes through shorts AND ZERO green cuff pinhole is visible!
    def is_deep_hidden(co):
        neck_cut = (JERSEY_NECK_Z_BACK - 0.010) if co.y > -0.015 else (JERSEY_NECK_Z_FRONT - 0.022)
        in_torso = (
            abs(co.x) < 0.25
            and (SHORTS_HEM_Z + 0.044) < co.z < neck_cut
        )
        in_upper_arm_deep = (
            0.16 <= abs(co.x) <= (JERSEY_SLEEVE_X - 0.055)
            and 1.32 < co.z < 1.54
        )
        return in_torso or in_upper_arm_deep

    doomed = [f for f in bm.faces if all(is_deep_hidden(v.co) for v in f.verts)]
    removed = len(doomed)
    if doomed:
        bmesh.ops.delete(bm, geom=doomed, context='FACES')
        loose = [v for v in bm.verts if not v.link_faces]
        if loose:
            bmesh.ops.delete(bm, geom=loose, context='VERTS')
    # Deeply tuck retained inner-cuff thigh skin (4.4cm inside shorts hem) inward -8.5mm (17mm inside 8.5mm shorts wall!)
    # so ZERO quadriceps skin pokes through in-game crouching/sprinting AND ZERO hollow cuff pinhole peeks through!
    bm.normal_update()
    tucked = 0
    for v in bm.verts:
        if abs(v.co.x) < 0.24 and (SHORTS_HEM_Z + 0.004) < v.co.z <= (SHORTS_HEM_Z + 0.062):
            w = _smoothstep(SHORTS_HEM_Z + 0.004, SHORTS_HEM_Z + 0.030, v.co.z)
            v.co -= v.normal * (0.0085 * w)
            tucked += 1
    bm.to_mesh(body_obj.data)
    bm.free()
    body_obj.data.update()
    log(f"pruned {removed} deep interior body faces, tucked {tucked} inner-cuff thigh verts")


def assign_head_face_uvs(body_obj):
    """Assign a seamless canonical high-res cylindrical Face UV0 on the head (z > 1.52 m, seam at back of skull).

    Exact formula matched by tools/blender/generate_face_maps.py and OpenFifaKitSurface.hlsl:
      neck_01 origin in Blender = (0.0, -0.0119, 1.4906); athlete head centre in kit space = (0, 0.200, +0.024).
      kx = x; ky = z - 1.4906; kz = -(y + 0.0119) - 0.024  (+Z = front of face).
      u = 0.5 + atan2(kx, kz) / (2*pi)   (u = 0.50 = dead center nose; u = 0/1 = back of skull)
      v = clamp((ky - 0.04) / 0.31, 0, 1) (v = 0.0 = neck base; v = 1.0 = skull crown)
    """
    bm = bmesh.new()
    bm.from_mesh(body_obj.data)
    uv_layer = bm.loops.layers.uv.verify()
    head_faces = 0
    for f in bm.faces:
        cent = f.calc_center_median()
        if cent.z < 1.525 or abs(cent.x) > 0.145:
            continue
        head_faces += 1
        us = []
        vs = []
        for loop in f.loops:
            co = loop.vert.co
            kx = co.x
            ky = co.z - 1.4906
            kz = -(co.y + 0.0119) - 0.024
            u = 0.5 + math.atan2(kx, kz) / (2.0 * math.pi)
            v = max(0.0, min(1.0, (ky - 0.04) / 0.31))
            us.append(u)
            vs.append(v)
        # Unwrap faces straddling the back-of-skull seam cleanly (zero stretched seam triangles!)
        if max(us) - min(us) > 0.5:
            us = [u + 1.0 if u < 0.5 else u for u in us]
        for loop, u, v in zip(f.loops, us, vs):
            loop[uv_layer].uv = (u, v)
    bm.to_mesh(body_obj.data)
    bm.free()
    body_obj.data.update()
    log(f"assigned canonical 2K/4K Face UV0 on {head_faces} head polygons (seam at back of skull)")


def _decimate_copy(src_obj, target_tris, name, protect_rims=False, protect_head=False):
    """Copy a skinned mesh, decimate to target_tris while preserving crisp garment rims and/or full LOD0 head topology."""
    obj = src_obj.copy()
    obj.data = src_obj.data.copy()
    obj.name = obj.data.name = name
    bpy.context.collection.objects.link(obj)
    for m in list(obj.modifiers):
        if m.type == 'ARMATURE':
            obj.modifiers.remove(m)
    cur = ab.tri_count(obj)
    if cur > target_tris and target_tris > 0:
        vg_prot = None
        prot_ids = set()
        if protect_rims:
            # Protect collar, sleeve cuff, jersey hem, and shorts cuff edges from decimation collapse!
            bm = bmesh.new()
            bm.from_mesh(obj.data)
            tag_layer = bm.verts.layers.int.get("rim_tag")
            for v in bm.verts:
                if v.is_boundary or (tag_layer is not None and v[tag_layer] != 1):
                    prot_ids.add(v.index)
                    for e in v.link_edges:
                        prot_ids.add(e.other_vert(v).index)
            bm.free()
        if protect_head:
            # Preserve 100% of native MPFB2 facial topology (eyelids, nose, lips, ears, cheeks) on Athlete_LOD0!
            for v in obj.data.vertices:
                if v.co.z > 1.560 and abs(v.co.x) < 0.135:
                    prot_ids.add(v.index)
        if prot_ids:
            vg_prot = obj.vertex_groups.new(name="_dec_protect")
            vg_prot.add(list(prot_ids), 1.0, 'REPLACE')
        d = obj.modifiers.new("decimate", 'DECIMATE')
        d.decimate_type = 'COLLAPSE'
        # When vertices are protected, scale decimate ratio across the unprotected fraction to hit target_tris accurately.
        if vg_prot is not None and len(obj.data.vertices) > 0:
            unprot_frac = max(0.15, 1.0 - len(prot_ids) / len(obj.data.vertices))
            need_drop = max(0.0, (cur - target_tris) / max(cur, 1))
            d.ratio = max(0.08, min(1.0, 1.0 - need_drop / unprot_frac))
        else:
            d.ratio = max(0.05, min(1.0, target_tris / cur))
        d.use_symmetry = False
        d.delimit = {'UV'}
        if vg_prot is not None:
            d.vertex_group = vg_prot.name
            d.invert_vertex_group = True
        bpy.ops.object.select_all(action='DESELECT')
        bpy.context.view_layer.objects.active = obj
        obj.select_set(True)
        bpy.ops.object.modifier_apply(modifier=d.name)
        vg_rem = obj.vertex_groups.get("_dec_protect")
        if vg_rem is not None:
            obj.vertex_groups.remove(vg_rem)
    for p in obj.data.polygons:
        p.use_smooth = True
    return obj


def build_combined_lods(body_obj, jersey, shorts, rig, base_name, no_lods, collider_bvh=None):
    """Build Athlete_LOD0/1/2 combining pruned body + NeDO jersey + NeDO shorts into 1 skinned mesh per LOD."""
    from bl_ext.user_default.mpfb.services.rigservice import RigService
    # Ensure consistent material slot across parts (KitBodyMapPostprocessor assigns OpenFifaKitBody.mat).
    mat_body = body_obj.data.materials[0] if body_obj.data.materials else bpy.data.materials.new("M_Body")
    for g in (jersey, shorts):
        g.data.materials.clear()
        g.data.materials.append(mat_body)

    budgets = LOD_BUDGETS[:1] if no_lods else LOD_BUDGETS
    lods = []
    for i, (b_tri, j_tri, s_tri) in enumerate(budgets):
        b_copy = _decimate_copy(body_obj, b_tri, f"{base_name}_Body_L{i}", protect_rims=False, protect_head=(i == 0))
        j_copy = _decimate_copy(jersey, j_tri, f"{base_name}_Jersey_L{i}", protect_rims=(i <= 1))
        s_copy = _decimate_copy(shorts, s_tri, f"{base_name}_Shorts_L{i}", protect_rims=(i <= 1))
        # Strip any accidental cross-leg shorts face created by decimate collapse
        bm_sc = bmesh.new()
        bm_sc.from_mesh(s_copy.data)
        bad_s = [
            f for f in bm_sc.faces
            if min(v.co.z for v in f.verts) < 0.890
            and any(v.co.x > 0.001 for v in f.verts) and any(v.co.x < -0.001 for v in f.verts)
        ]
        if bad_s:
            bmesh.ops.delete(bm_sc, geom=bad_s, context='FACES')
            loose_s = [v for v in bm_sc.verts if not v.link_faces]
            if loose_s:
                bmesh.ops.delete(bm_sc, geom=loose_s, context='VERTS')
            bm_sc.to_mesh(s_copy.data)
            s_copy.data.update()
        bm_sc.free()
        if collider_bvh is not None:
            _orient_garment_normals(j_copy, collider_bvh, f"jersey_L{i}")
            _orient_garment_normals(s_copy, collider_bvh, f"shorts_L{i}")

        bpy.ops.object.select_all(action='DESELECT')
        b_copy.select_set(True)
        j_copy.select_set(True)
        s_copy.select_set(True)
        bpy.context.view_layer.objects.active = b_copy
        bpy.ops.object.join()
        lod_obj = bpy.context.view_layer.objects.active
        lod_obj.name = lod_obj.data.name = f"{base_name}_LOD{i}"

        # Triangulate any ngons (>4 verts) so FBX exports 100% clean tangent space with zero warnings.
        bm_t = bmesh.new()
        bm_t.from_mesh(lod_obj.data)
        ngons = [f for f in bm_t.faces if len(f.verts) > 4]
        if ngons:
            bmesh.ops.triangulate(bm_t, faces=ngons)
            bm_t.to_mesh(lod_obj.data)
        bm_t.free()
        lod_obj.data.update()

        # Add 6 real masculine athletic craniofacial BlendShapes (Unity imports with delta positions + delta normals!)
        # Strictly zeroed at hairline & ears so HairCapBuilder and ear anatomy stay 100% locked.
        basis = lod_obj.shape_key_add(name="Basis", from_mix=False)
        sk_names = [
            "Face_JawWide",
            "Face_Cheekbones",
            "Face_BrowStrong",
            "Face_NoseBroad",
            "Face_LipFull",
            "Face_ChinStrong",
        ]
        sks = {n: lod_obj.shape_key_add(name=n, from_mix=False) for n in sk_names}
        for vi, v in enumerate(lod_obj.data.vertices):
            co = v.co
            if co.z < 1.565 or abs(co.x) > 0.115:
                continue
            kx = co.x
            ky = co.z - 1.4906
            kz = -(co.y + 0.0119) - 0.024
            ax = abs(kx)
            sx = 1.0 if kx >= 0.0 else -1.0
            front = _smoothstep(-0.015, 0.040, kz)
            # 1. Square masculine jaw / masseter width (+8.5mm lateral, +3mm forward)
            jaw_w = front * _smoothstep(0.020, 0.048, ax) * _smoothstep(0.092, 0.068, ax) * _smoothstep(0.105, 0.132, ky) * _smoothstep(0.190, 0.160, ky)
            if jaw_w > 1e-4:
                sks["Face_JawWide"].data[vi].co = Vector((co.x + sx * 0.0085 * jaw_w, co.y - 0.0030 * jaw_w, co.z - 0.0020 * jaw_w))
            # 2. High sculpted zygomatic cheekbones (+6.5mm out & forward)
            chk_w = front * _smoothstep(0.024, 0.048, ax) * _smoothstep(0.085, 0.062, ax) * _smoothstep(0.174, 0.200, ky) * _smoothstep(0.228, 0.208, ky)
            if chk_w > 1e-4:
                sks["Face_Cheekbones"].data[vi].co = Vector((co.x + sx * 0.0062 * chk_w, co.y - 0.0042 * chk_w, co.z + 0.0015 * chk_w))
            # 3. Athletic masculine supraorbital brow ridge (+5.5mm forward, -1.5mm down)
            brw_w = _smoothstep(0.032, 0.068, kz) * _smoothstep(0.064, 0.028, ax) * _smoothstep(0.228, 0.240, ky) * _smoothstep(0.264, 0.248, ky)
            if brw_w > 1e-4:
                sks["Face_BrowStrong"].data[vi].co = Vector((co.x, co.y - 0.0055 * brw_w, co.z - 0.0014 * brw_w))
            # 4. Nose alar breadth & dorsal bridge strength (+5.2mm width, +3.5mm projection)
            nos_w = _smoothstep(0.048, 0.078, kz) * _smoothstep(0.028, 0.008, ax) * _smoothstep(0.178, 0.192, ky) * _smoothstep(0.232, 0.214, ky)
            if nos_w > 1e-4:
                sks["Face_NoseBroad"].data[vi].co = Vector((co.x + sx * 0.0048 * nos_w, co.y - 0.0032 * nos_w, co.z))
            # 5. Fuller athletic lips (+3.6mm forward, +1.6mm plump vertical spread)
            lip_w = _smoothstep(0.042, 0.070, kz) * _smoothstep(0.028, 0.010, ax) * _smoothstep(0.148, 0.156, ky) * _smoothstep(0.172, 0.164, ky)
            if lip_w > 1e-4:
                sy_l = 1.0 if ky > 0.1605 else -1.0
                sks["Face_LipFull"].data[vi].co = Vector((co.x, co.y - 0.0036 * lip_w, co.z + sy_l * 0.0016 * lip_w))
            # 6. Strong masculine chin projection & vertical length (+6.5mm forward, -5.5mm lower)
            chn_w = _smoothstep(0.020, 0.056, kz) * _smoothstep(0.042, 0.014, ax) * _smoothstep(0.102, 0.122, ky) * _smoothstep(0.152, 0.134, ky)
            if chn_w > 1e-4:
                sks["Face_ChinStrong"].data[vi].co = Vector((co.x, co.y - 0.0062 * chn_w, co.z - 0.0052 * chn_w))

        # Unify material slots cleanly to M_Body (Eyes kept if present)
        ab.normalize_weights(lod_obj, max_influences=4)
        RigService.ensure_armature_modifier(lod_obj, rig)
        lod_obj.parent = rig
        lods.append(lod_obj)
        log(f"{lod_obj.name}: {len(lod_obj.data.vertices)} verts, {ab.tri_count(lod_obj)} tris")

    # Remove intermediate source objects so only rig + LODs remain for export
    for src in (body_obj, jersey, shorts):
        bpy.data.objects.remove(src, do_unlink=True)
    return lods


def render_blender_previews(lods, rig, out_dir):
    """Render T-pose AND posed previews with high-contrast kit materials (blue jersey, white shorts, tan skin)."""
    os.makedirs(out_dir, exist_ok=True)
    lod0 = lods[0]
    # Hide all LODs and create a temporary contrast-colored copy of LOD0 so cloth-vs-skin is unmistakable!
    for o in lods:
        o.hide_render = True
    prev_obj = lod0.copy()
    prev_obj.data = lod0.data.copy()
    prev_obj.name = "Preview_Contrast"
    prev_obj.hide_render = False
    bpy.context.collection.objects.link(prev_obj)

    def _pmat(name, rgba):
        m = bpy.data.materials.new(name)
        m.diffuse_color = rgba
        return m
    pm_skin = _pmat("_PrevSkin", (0.64, 0.43, 0.30, 1.0))
    pm_jers = _pmat("_PrevJersey", (0.10, 0.30, 0.84, 1.0))
    pm_shrt = _pmat("_PrevShorts", (0.93, 0.93, 0.95, 1.0))
    pm_rim  = _pmat("_PrevRim", (0.04, 0.08, 0.22, 1.0))
    prev_obj.data.materials.clear()
    for pm in (pm_skin, pm_jers, pm_shrt, pm_rim):
        prev_obj.data.materials.append(pm)

    col_attr = prev_obj.data.color_attributes.get("Col")
    if col_attr is not None:
        for p in prev_obj.data.polygons:
            mg = sum(col_attr.data[li].color[1] for li in p.loop_indices) / len(p.loop_indices)
            ma = sum(col_attr.data[li].color[3] for li in p.loop_indices) / len(p.loop_indices)
            if mg > 0.72:
                p.material_index = 1 if ma > 0.5 else 3
            elif mg > 0.12:
                p.material_index = 2 if ma > 0.5 else 3
            else:
                p.material_index = 0

    scene = bpy.context.scene
    scene.render.engine = 'BLENDER_WORKBENCH'
    scene.display.shading.light = 'STUDIO'
    scene.display.shading.studio_light = 'studio.sl'
    scene.display.shading.color_type = 'MATERIAL'
    scene.display.shading.show_backface_culling = True
    scene.display.shading.show_cavity = True
    scene.display.shading.cavity_ridge_factor = 1.2
    scene.display.shading.cavity_valley_factor = 1.4
    scene.render.resolution_x = 960
    scene.render.resolution_y = 1080
    scene.render.image_settings.file_format = 'PNG'

    cam_data = bpy.data.cameras.new("PreviewCam")
    cam_data.lens = 65.0
    cam_obj = bpy.data.objects.new("PreviewCam", cam_data)
    bpy.context.collection.objects.link(cam_obj)
    scene.camera = cam_obj

    def snap(label, eye, target):
        cam_obj.location = eye
        direction = (target - eye).normalized()
        cam_obj.rotation_euler = direction.to_track_quat('-Z', 'Y').to_euler()
        scene.render.filepath = os.path.join(out_dir, f"cloth_{label}.png")
        bpy.ops.render.render(write_still=True)
        log("rendered preview:", scene.render.filepath)

    snap("front",   Vector((0.0, -2.55, 1.10)), Vector((0.0, 0.0, 1.05)))
    snap("back",    Vector((0.0,  2.55, 1.10)), Vector((0.0, 0.0, 1.05)))

    # Pose into athletic wide stance + arms down (-68 deg) to verify collar & shorts fit!
    bpy.context.view_layer.objects.active = rig
    bpy.ops.object.mode_set(mode='POSE')
    pbs = rig.pose.bones
    for side, sgn in (("l", 1.0), ("r", -1.0)):
        ab._rotate_bone_to(rig, pbs["upperarm_" + side], Vector((0.35 * sgn, -0.10, -0.93)))
        ab._rotate_bone_to(rig, pbs["lowerarm_" + side], Vector((0.25 * sgn, -0.25, -0.93)))
        ab._rotate_bone_to(rig, pbs["thigh_" + side], Vector((0.28 * sgn, -0.05, -0.96)))
        ab._rotate_bone_to(rig, pbs["calf_" + side], Vector((0.18 * sgn, 0.05, -0.98)))
    bpy.ops.object.mode_set(mode='OBJECT')
    bpy.context.view_layer.update()

    snap("posed_front",   Vector((0.0, -2.45, 1.05)), Vector((0.0, 0.0, 1.02)))
    snap("posed_back",    Vector((0.0,  2.45, 1.00)), Vector((0.0, 0.0, 0.92)))
    snap("posed_closeup", Vector((0.22, -1.00, 1.50)), Vector((0.0, 0.0, 1.47)))

    # Reset pose cleanly back to T-pose rest and remove temporary contrast preview before FBX export!
    bpy.context.view_layer.objects.active = rig
    bpy.ops.object.mode_set(mode='POSE')
    for pb in rig.pose.bones:
        pb.matrix_basis = Matrix.Identity(4)
    bpy.ops.object.mode_set(mode='OBJECT')
    bpy.context.view_layer.update()

    for o in lods:
        o.hide_render = False
    bpy.data.objects.remove(prev_obj, do_unlink=True)
    for pm in (pm_skin, pm_jers, pm_shrt, pm_rim):
        bpy.data.materials.remove(pm)
    bpy.data.objects.remove(cam_obj, do_unlink=True)
    bpy.data.cameras.remove(cam_data)


def main():
    args = parse_args()
    ab.reset_scene()
    SimulationSession = enable_nedo()

    # 1. Build base MPFB2 athlete body in T-pose (identical skeleton & proportions to athlete_body.py)
    basemesh, rig = ab.build_human(args)
    rig.name = rig.data.name = "Armature"
    ab.strip_helpers(basemesh)
    ab.tpose(rig, basemesh)
    ab.bootify_feet(basemesh, rig)
    ab.scale_to_height(rig, basemesh, args.height_cm / 100.0)
    pieces = ab.make_materials(basemesh)
    ab.align_neck_joint(rig, basemesh)

    # 2. Create clean static collider copy of the intact athlete body (high-res BVH + fast NeDO torso/limb proxy)
    collider = basemesh.copy()
    collider.data = basemesh.data.copy()
    collider.name = "Athlete_Collider"
    bpy.context.collection.objects.link(collider)
    for m in list(collider.modifiers):
        collider.modifiers.remove(m)
    collider.parent = None

    bm_col = bmesh.new()
    bm_col.from_mesh(collider.data)
    bmesh.ops.triangulate(bm_col, faces=bm_col.faces[:])
    collider_bvh = BVHTree.FromBMesh(bm_col)
    bm_col.free()

    # Fast NeDO simulation collider: keep only torso/upper-arms/thighs (0.55..1.58m) decimated to ~2,500 tris.
    sim_collider = collider.copy()
    sim_collider.data = collider.data.copy()
    sim_collider.name = "Athlete_SimCollider"
    bpy.context.collection.objects.link(sim_collider)
    bm_sc = bmesh.new()
    bm_sc.from_mesh(sim_collider.data)
    drop_sc = [f for f in bm_sc.faces if all(v.co.z < 0.56 or v.co.z > 1.59 or abs(v.co.x) > 0.52 for v in f.verts)]
    if drop_sc:
        bmesh.ops.delete(bm_sc, geom=drop_sc, context='FACES')
        loose_sc = [v for v in bm_sc.verts if not v.link_faces]
        if loose_sc:
            bmesh.ops.delete(bm_sc, geom=loose_sc, context='VERTS')
    bm_sc.to_mesh(sim_collider.data)
    bm_sc.free()
    if ab.tri_count(sim_collider) > 2600:
        d = sim_collider.modifiers.new("dec_col", 'DECIMATE')
        d.ratio = 2600.0 / ab.tri_count(sim_collider)
        bpy.ops.object.select_all(action='DESELECT')
        bpy.context.view_layer.objects.active = sim_collider
        sim_collider.select_set(True)
        bpy.ops.object.modifier_apply(modifier=d.name)
    log(f"NeDO sim collider: {ab.tri_count(sim_collider)} tris")

    # 3. Tailor rest jersey & shorts meshes and run coupled 2-layer NVIDIA NeDO simulation
    profile = _measure_body_profile(basemesh)
    jersey = build_tailored_jersey(basemesh, profile, collider_bvh)
    shorts = build_tailored_shorts(basemesh, profile, collider_bvh)
    sim_stats = simulate_nedo_cloth(jersey, shorts, sim_collider, args, SimulationSession)
    bpy.data.objects.remove(sim_collider, do_unlink=True)

    # 4. Enforce zero body/cloth intersections & clean layer order (jersey hem over shorts waistband)
    j_pen, j_worst = verify_no_intersections(jersey, collider_bvh, "jersey", push_margin=0.003)
    s_pen, s_worst = verify_no_intersections(shorts, collider_bvh, "shorts", push_margin=0.0025)
    ensure_jersey_over_shorts(jersey, shorts, margin=0.011)

    # 5. Add ribbed crew collar + inward-turned hem/cuff thickness, re-check post-subsurf clearance, orient outward, & UV0 atlas
    add_garment_rims_and_collar(jersey, shorts)
    # Catmull-Clark subsurf slightly shrinks curved cylinders inward — re-enforce exterior clearance so zero thigh/shoulder skin pokes through!
    for g_obj, g_lbl, g_margin in ((jersey, "jersey_post_sub", 0.0045), (shorts, "shorts_post_sub", 0.0085)):
        bm_cl = bmesh.new()
        bm_cl.from_mesh(g_obj.data)
        tag_l = bm_cl.verts.layers.int.get("rim_tag")
        pushed_sub = 0
        is_sh = (g_obj is shorts)
        for v in bm_cl.verts:
            if tag_l is not None and v[tag_l] == 0:
                continue  # leave inward-turned interior lips untouched
            orig_x = v.co.x
            loc, nrm, _, _ = collider_bvh.find_nearest(v.co)
            if loc is None:
                continue
            if (v.co - loc).dot(nrm) < g_margin:
                new_co = loc + nrm * g_margin
                # Never let inner-thigh shorts push cross x=0 into the opposite leg!
                if is_sh and new_co.z < 0.888:
                    min_x = 0.008 if new_co.z > 0.83 else 0.003
                    if orig_x >= 0.0:
                        new_co.x = max(new_co.x, min_x)
                    else:
                        new_co.x = min(new_co.x, -min_x)
                v.co = new_co
                pushed_sub += 1
        bm_cl.to_mesh(g_obj.data)
        bm_cl.free()
        g_obj.data.update()
        log(f"post-subsurf clearance [{g_lbl}]: pushed {pushed_sub} exterior verts to >={g_margin*1000:.1f} mm")
    # Re-enforce jersey hem cleanly outside shorts waistband AFTER post-subsurf push (eliminates ALL white shorts poke-through!)
    ensure_jersey_over_shorts(jersey, shorts, margin=0.011)
    _orient_garment_normals(jersey, collider_bvh, "jersey")
    _orient_garment_normals(shorts, collider_bvh, "shorts")
    assign_kit_uv_atlas(jersey, shorts)
    assign_head_face_uvs(basemesh)

    # 6. Bake high-res NeDO cloth Normal & AO maps onto Kit UV0 atlas
    if not args.skip_bake:
        bake_cloth_maps(jersey, shorts, collider, args.normal_out, args.ao_out, size=args.bake_size)

    # Remove collider now that simulation & AO bake are done
    bpy.data.objects.remove(collider, do_unlink=True)

    # 7. Smooth hip-joint skinning on body mesh + transfer smooth bone weights onto garments
    bpy.ops.object.select_all(action='DESELECT')
    bpy.context.view_layer.objects.active = basemesh
    basemesh.select_set(True)
    pelvis_b = basemesh.vertex_groups.get("pelvis")
    tl_b = basemesh.vertex_groups.get("thigh_l")
    tr_b = basemesh.vertex_groups.get("thigh_r")
    if pelvis_b is not None and tl_b is not None and tr_b is not None:
        # Smooth hip socket deformation on body mesh (eliminates trochanter/groin pinch in wide stances & kicks!)
        for v in basemesh.data.vertices:
            if 0.78 <= v.co.z <= 0.98 and abs(v.co.x) > 0.015:
                p_frac = _smoothstep(0.79, 0.96, v.co.z)
                leg_vg = tl_b if v.co.x >= 0.0 else tr_b
                opp_vg = tr_b if v.co.x >= 0.0 else tl_b
                opp_vg.remove([v.index])
                # Blend existing weight gently toward smooth anatomical hip gradient
                cur_p = 0.0
                for g in v.groups:
                    if g.group == pelvis_b.index:
                        cur_p = g.weight
                new_p = cur_p * 0.45 + p_frac * 0.55
                pelvis_b.add([v.index], new_p, 'REPLACE')
                leg_vg.add([v.index], 1.0 - new_p, 'REPLACE')
        ab.normalize_weights(basemesh, max_influences=4)

    transfer_skin_weights(jersey, basemesh, rig, is_shorts=False)
    transfer_skin_weights(shorts, basemesh, rig, is_shorts=True)
    paint_vertex_colors(basemesh, jersey, shorts)
    prune_hidden_body_faces(basemesh)

    # 8. Build combined skinned LOD0/1/2 within OpenFifa budgets (re-orienting garment normals post-decimate)
    lods = build_combined_lods(basemesh, jersey, shorts, rig, args.name, args.no_lods, collider_bvh=collider_bvh)

    if args.preview_dir:
        render_blender_previews(lods, rig, args.preview_dir)

    # 9. Export FBX (identical coordinate/scale/rig convention to athlete_body.py)
    out = os.path.abspath(args.out)
    os.makedirs(os.path.dirname(out), exist_ok=True)
    bpy.ops.object.select_all(action='DESELECT')
    rig.select_set(True)
    for o in lods:
        o.select_set(True)
    bpy.context.view_layer.objects.active = rig
    bpy.ops.export_scene.fbx(
        filepath=out, use_selection=True, object_types={'ARMATURE', 'MESH'},
        apply_unit_scale=True, apply_scale_options='FBX_SCALE_UNITS', axis_forward='-Z', axis_up='Y',
        use_mesh_modifiers=False, mesh_smooth_type='OFF', use_tspace=True, use_triangles=False,
        add_leaf_bones=False, primary_bone_axis='Y', secondary_bone_axis='X', armature_nodetype='NULL',
        use_armature_deform_only=False, bake_anim=False, path_mode='STRIP', embed_textures=False,
        colors_type='LINEAR')
    log("wrote", out)

    if args.glb:
        bpy.ops.export_scene.gltf(filepath=os.path.abspath(args.glb), use_selection=True, export_format='GLB',
                                  export_animations=False, export_skins=True, export_yup=True)
        log("wrote", args.glb)

    rep = ab.report(rig, lods, args, pieces)
    rep["generator"] = "tools/blender/athlete_cloth.py"
    rep["nedo"] = sim_stats
    rep["intersections_raw"] = {
        "jersey_verts": j_pen, "jersey_worst_mm": j_worst,
        "shorts_verts": s_pen, "shorts_worst_mm": s_worst,
    }
    if args.report:
        with open(args.report, "w") as f:
            json.dump(rep, f, indent=2)
    if args.blend:
        bpy.ops.wm.save_as_mainfile(filepath=os.path.abspath(args.blend))
    log("DONE:", json.dumps(rep["lods"]))


if __name__ == "__main__":
    main()
