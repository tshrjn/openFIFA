"""Athlete body generator for OpenFootball (Blender 5.2 + MPFB 2.0.18, headless).

Builds a footballer body from the MakeHuman base mesh (CC0) with MPFB macros and targets, rigs it with MPFB's
Unreal-style "game_engine" skeleton (bone names KitBodyMapPostprocessor and Unity Humanoid auto-mapping already know),
poses it into the T-pose the Quaternius animation clips assume, turns the bare feet into boot lasts, scales it to the
requested height, preserves full facial topology on LOD0, maps M_Eyes UVs onto [0,1]^2, adds 16 facial/build/expression
blendshapes on LOD0 & LOD1, and exports one FBX with three skinned LODs (Unity builds the LOD Group from _LODn).

Usage (from the repo root):
  blender -b --factory-startup --python tools/blender/athlete_body.py -- \
      [--out OpenFifa/Assets/Art/Characters/Athlete/Athlete.fbx] [--height-cm 183] [--build average] \
      [--glb path.glb] [--report path.json] [--blend path.blend]

Deterministic: the same arguments give the same mesh. See tools/blender/README.md.
"""
import argparse
import inspect
import json
import math
import os
import sys

import addon_utils
import bmesh
import bpy
from mathutils import Matrix, Vector
from mathutils.bvhtree import BVHTree
from mathutils.geometry import intersect_point_tri_2d
from mathutils.kdtree import KDTree

MPFB = "bl_ext.user_default.mpfb"

# Per-build MPFB macros (0..1). MakeHuman: age 0.5 = 25 years, proportions 1 = "ideal", weight 0.5 = average.
BUILDS = {
    "slim":    {"muscle": 0.72, "weight": 0.40},
    "average": {"muscle": 0.86, "weight": 0.48},
    "stocky":  {"muscle": 0.95, "weight": 0.60},
}

# Footballer detail targets (name -> weight): strong thighs and calves, broad shoulders over a narrow male pelvis
# (flat glutes, straight waist), short solid neck.
ATHLETE_TARGETS = {
    "l-upperleg-muscle-incr": 0.55, "r-upperleg-muscle-incr": 0.55,
    "l-lowerleg-muscle-incr": 0.50, "r-lowerleg-muscle-incr": 0.50,
    "torso-vshape-incr": 0.50,
    "measure-shoulder-dist-incr": 0.65,
    "torso-scale-horiz-incr": 0.25,
    "stomach-pregnant-decr": 0.30,
    "measure-waist-circ-incr": 0.60,
    "hip-scale-horiz-decr": 0.55,
    "measure-hips-circ-decr": 0.40,
    "buttocks-volume-decr": 1.00,
    "pelvis-tone-decr": 0.30,
    "measure-neck-circ-incr": 0.55,
    "measure-neck-height-decr": 0.40,
    "l-upperarm-shoulder-muscle-incr": 0.40, "r-upperarm-shoulder-muscle-incr": 0.40,
    "l-upperarm-muscle-incr": 0.25, "r-upperarm-muscle-incr": 0.25,
    "l-lowerarm-muscle-incr": 0.25, "r-lowerarm-muscle-incr": 0.25,
}

# 10 facial identity morphs, 2 physique build morphs, 4 expression morphs (exported un-baked on LOD0 and LOD1).
IDENTITY_SHAPE_SPECS = {
    "Face_JawWide": [
        ("head-angle-out", 0.90), ("chin-width-incr", 0.70), ("chin-bones-incr", 0.45), ("head-square", 0.45),
    ],
    "Face_JawNarrow": [
        ("head-angle-in", 0.90), ("chin-width-decr", 0.65), ("head-oval", 0.45),
    ],
    "Face_ChinStrong": [
        ("chin-prominent-incr", 0.90), ("chin-height-incr", 0.75), ("chin-bones-incr", 0.50),
    ],
    "Face_CheekbonesHigh": [
        ("l-cheek-bones-incr", 1.25), ("r-cheek-bones-incr", 1.25),
        ("l-cheek-trans-up", 0.90), ("r-cheek-trans-up", 0.90),
        ("l-cheek-inner-decr", 0.55), ("r-cheek-inner-decr", 0.55),
    ],
    "Face_FaceRound": [
        ("head-round", 0.90), ("l-cheek-volume-incr", 0.70), ("r-cheek-volume-incr", 0.70), ("head-fat-incr", 0.40),
    ],
    "Face_NoseWide": [
        ("nose-width1-incr", 0.70), ("nose-width2-incr", 0.85), ("nose-width3-incr", 0.90),
        ("nose-flaring-incr", 0.80), ("nose-nostrils-width-incr", 0.80),
    ],
    "Face_NoseLong": [
        ("nose-scale-vert-incr", 0.90), ("nose-point-down", 0.60), ("nose-base-down", 0.40),
    ],
    "Face_NoseBridgeHigh": [
        ("nose-scale-depth-incr", 0.80), ("nose-greek-incr", 0.75),
        ("nose-hump-incr", 0.45), ("nose-trans-forward", 0.35),
    ],
    "Face_BrowHeavy": [
        ("eyebrows-trans-down", 0.85), ("eyebrows-trans-forward", 0.90), ("forehead-nubian-incr", 0.40),
        ("l-eye-eyefold-down", 0.55), ("r-eye-eyefold-down", 0.55),
    ],
    "Face_LipsFull": [
        ("mouth-upperlip-volume-incr", 1.05), ("mouth-lowerlip-volume-incr", 1.05),
        ("mouth-upperlip-height-incr", 0.85), ("mouth-lowerlip-height-incr", 0.85),
        ("mouth-scale-depth-incr", 0.30),
    ],
}

BUILD_SHAPE_SPECS = {
    "Build_Slim": [
        ("torso-scale-horiz-decr", 0.70), ("torso-scale-depth-decr", 0.60), ("measure-waist-circ-decr", 0.65),
        ("measure-shoulder-dist-decr", 0.45), ("torso-muscle-pectoral-decr", 0.50), ("torso-muscle-dorsi-decr", 0.50),
        ("l-upperarm-muscle-decr", 0.60), ("r-upperarm-muscle-decr", 0.60),
        ("l-lowerarm-muscle-decr", 0.60), ("r-lowerarm-muscle-decr", 0.60),
        ("l-upperleg-muscle-decr", 0.60), ("r-upperleg-muscle-decr", 0.60),
        ("l-lowerleg-muscle-decr", 0.60), ("r-lowerleg-muscle-decr", 0.60),
        ("l-upperarm-fat-decr", 0.50), ("r-upperarm-fat-decr", 0.50),
        ("l-upperleg-fat-decr", 0.50), ("r-upperleg-fat-decr", 0.50),
        ("neck-scale-horiz-decr", 0.45), ("neck-scale-depth-decr", 0.45),
    ],
    "Build_Stocky": [
        ("torso-scale-horiz-incr", 0.85), ("torso-scale-depth-incr", 0.75), ("measure-waist-circ-incr", 0.75),
        ("measure-shoulder-dist-incr", 0.55), ("torso-muscle-pectoral-incr", 0.70), ("torso-muscle-dorsi-incr", 0.70),
        ("l-upperarm-muscle-incr", 0.70), ("r-upperarm-muscle-incr", 0.70),
        ("l-lowerarm-muscle-incr", 0.65), ("r-lowerarm-muscle-incr", 0.65),
        ("l-upperleg-muscle-incr", 0.70), ("r-upperleg-muscle-incr", 0.70),
        ("l-lowerleg-muscle-incr", 0.65), ("r-lowerleg-muscle-incr", 0.65),
        ("l-upperarm-fat-incr", 0.45), ("r-upperarm-fat-incr", 0.45),
        ("l-upperleg-fat-incr", 0.45), ("r-upperleg-fat-incr", 0.45),
        ("neck-scale-horiz-incr", 0.55), ("neck-scale-depth-incr", 0.55),
    ],
}

EXPRESSION_SHAPE_SPECS = {
    "Expr_Blink": [
        ("exp:eye-left-closure.target.gz", 1.00), ("exp:eye-right-closure.target.gz", 1.00),
    ],
    "Expr_Shout": [
        ("exp:mouth-open.target.gz", 0.85), ("exp:mouth-part-later.target.gz", 0.45),
        ("exp:mouth-protusion.target.gz", 0.25), ("exp:eyebrows-left-down.target.gz", 0.70),
        ("exp:eyebrows-right-down.target.gz", 0.70), ("exp:nose-compression.target.gz", 0.40),
    ],
    "Expr_Effort": [
        ("exp:eyebrows-left-down.target.gz", 0.80), ("exp:eyebrows-right-down.target.gz", 0.80),
        ("exp:eye-left-slit.target.gz", 0.50), ("exp:eye-right-slit.target.gz", 0.50),
        ("exp:mouth-compression.target.gz", 0.60), ("exp:mouth-retraction.target.gz", 0.35),
        ("exp:nose-compression.target.gz", 0.45),
    ],
    "Expr_Smile": [
        ("exp:mouth-corner-puller.target.gz", 0.90), ("exp:mouth-elevation.target.gz", 0.45),
        ("exp:eye-left-slit.target.gz", 0.30), ("exp:eye-right-slit.target.gz", 0.30),
    ],
}

SHAPE_KEY_ORDER = (
    list(IDENTITY_SHAPE_SPECS.keys())
    + list(BUILD_SHAPE_SPECS.keys())
    + list(EXPRESSION_SHAPE_SPECS.keys())
)

# Triangle budgets (LOD0 / LOD1 / LOD2) for 22 skinned players on iPad-class GPUs.
LOD_TRIS = (22000, 9000, 3500)

# Vertex groups of MakeHuman helper geometry we keep: eyeballs, so the eye openings are not see-through.
KEEP_HELPERS = ("helper-l-eye", "helper-r-eye")


def log(*a):
    print("[athlete]", *a, flush=True)


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument("--out", default="OpenFifa/Assets/Art/Characters/Athlete/Athlete.fbx")
    p.add_argument("--height-cm", type=float, default=183.0)
    p.add_argument("--build", choices=sorted(BUILDS), default="average")
    p.add_argument("--name", default="Athlete")
    p.add_argument("--glb", default="")
    p.add_argument("--report", default="")
    p.add_argument("--blend", default="")
    p.add_argument("--no-lods", action="store_true")
    return p.parse_args(argv)


def mpfb():
    addon_utils.enable(MPFB, default_set=True)
    from bl_ext.user_default.mpfb.services.humanservice import HumanService
    from bl_ext.user_default.mpfb.services.targetservice import TargetService
    return HumanService, TargetService


def resolve_target_path(TargetService, HumanService, spec):
    if spec.startswith("exp:"):
        fname = spec[4:]
        mpfb_pkg = os.path.dirname(os.path.dirname(inspect.getfile(HumanService)))
        path = os.path.join(mpfb_pkg, "data", "targets", "expression", "units", "caucasian", fname)
        if not os.path.exists(path):
            raise RuntimeError("MPFB expression target not found: " + path)
        return path
    path = TargetService.target_full_path(spec)
    if path is None:
        raise RuntimeError("MPFB target not found: " + spec)
    return path


def reset_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    addon_utils.enable(MPFB, default_set=True)
    sc = bpy.context.scene
    sc.unit_settings.system = 'METRIC'
    sc.unit_settings.scale_length = 1.0


def build_human(args):
    HumanService, TargetService = mpfb()
    macro = TargetService.get_default_macro_info_dict()
    macro.update({"gender": 1.0, "age": 0.5, "proportions": 1.0, "height": 0.6})
    macro.update(BUILDS[args.build])
    basemesh = HumanService.create_human(scale=0.1, macro_detail_dict=macro)
    for name, w in ATHLETE_TARGETS.items():
        path = TargetService.target_full_path(name)
        if path is None:
            raise RuntimeError("MPFB target not found: " + name)
        TargetService.load_target(basemesh, path, weight=w, name=name)
    rig = HumanService.add_builtin_rig(basemesh, "game_engine")
    TargetService.bake_targets(basemesh)
    return basemesh, rig


def compute_target_combo_deltas(basemesh, specs):
    """Evaluate weighted MPFB target combination on a temporary copy of the un-stripped basemesh."""
    HumanService, TargetService = mpfb()
    tmp = basemesh.copy()
    tmp.data = basemesh.data.copy()
    bpy.context.collection.objects.link(tmp)
    n = len(tmp.data.vertices)
    base_co = [v.co.copy() for v in tmp.data.vertices]
    out = {}
    try:
        for key_name, items in specs.items():
            acc = [Vector((0.0, 0.0, 0.0)) for _ in range(n)]
            for tspec, w in items:
                path = resolve_target_path(TargetService, HumanService, tspec)
                TargetService.load_target(tmp, path, weight=1.0, name="_tmp_target")
                kb = tmp.data.shape_keys.key_blocks["_tmp_target"]
                for i in range(n):
                    d = kb.data[i].co - base_co[i]
                    if d.length_squared > 1e-12:
                        acc[i] += d * w
                tmp.shape_key_remove(kb)
            if tmp.data.shape_keys:
                tmp.shape_key_clear()
            out[key_name] = acc
    finally:
        bpy.data.objects.remove(tmp, do_unlink=True)
    return out


def strip_helpers(basemesh, remove_extra_vgs=True):
    """Delete MakeHuman helper geometry (joint cubes, teeth, tongue, tights/skirt/hair helpers) but keep the eyes."""
    for m in list(basemesh.modifiers):
        if m.type == 'MASK':
            basemesh.modifiers.remove(m)
    keep = {basemesh.vertex_groups[g].index for g in ("body",) + KEEP_HELPERS}
    me = basemesh.data
    bm = bmesh.new()
    bm.from_mesh(me)
    deform = bm.verts.layers.deform.verify()
    doomed = [v for v in bm.verts if not any(g in keep and w > 0.5 for g, w in v[deform].items())]
    bmesh.ops.delete(bm, geom=doomed, context='VERTS')
    bm.to_mesh(me)
    bm.free()
    if remove_extra_vgs:
        # Drop non-bone vertex groups (helper/joint/extra groups): FBX would export them as nothing but noise.
        for vg in list(basemesh.vertex_groups):
            if vg.name.startswith(("helper-", "joint-")) or vg.name in (
                "body", "HelperGeometry", "JointCubes", "Left", "Mid", "Right"
            ):
                basemesh.vertex_groups.remove(vg)
        bone_names = {b.name for b in basemesh.parent.data.bones}
        for vg in list(basemesh.vertex_groups):
            if vg.name not in bone_names:
                basemesh.vertex_groups.remove(vg)
    me.update()


def _rotate_bone_to(rig, pb, target_dir):
    """Rotate pose bone pb about its head so its (current, posed) direction becomes target_dir (armature space)."""
    bpy.context.view_layer.update()
    head = pb.head.copy()
    cur = (pb.tail - pb.head).normalized()
    q = cur.rotation_difference(target_dir.normalized())
    m = Matrix.Translation(head) @ q.to_matrix().to_4x4() @ Matrix.Translation(-head)
    pb.matrix = m @ pb.matrix
    bpy.context.view_layer.update()


def tpose(rig, basemesh, build_clones=()):
    """Arms straight out along +-X (palms down), legs straight down: the rest pose of the Quaternius clips."""
    from bl_ext.user_default.mpfb.services.rigservice import RigService
    bpy.context.view_layer.objects.active = rig
    bpy.ops.object.mode_set(mode='POSE')
    pbs = rig.pose.bones
    for side in ("l", "r"):
        out = Vector((math.copysign(1.0, pbs["upperarm_" + side].head.x), 0.0, 0.0))
        for bone in ("upperarm_", "lowerarm_", "hand_"):
            _rotate_bone_to(rig, pbs[bone + side], out)
        for f in ("index", "middle", "ring", "pinky"):
            for i in (1, 2, 3):
                _rotate_bone_to(rig, pbs[f"{f}_0{i}_{side}"], out)
        for bone in ("thigh_", "calf_"):
            _rotate_bone_to(rig, pbs[bone + side], Vector((0.0, 0.0, -1.0)))
    bpy.ops.object.mode_set(mode='OBJECT')

    # Apply the exact same T-pose bone deformations to any build morph clones before resetting pose to rest.
    for clone in build_clones:
        bpy.ops.object.select_all(action='DESELECT')
        bpy.context.view_layer.objects.active = clone
        clone.select_set(True)
        for mod in list(clone.modifiers):
            if mod.type == 'ARMATURE':
                bpy.ops.object.modifier_apply(modifier=mod.name)

    RigService.apply_pose_as_rest_pose(rig)


BOOT_INFLATE = 0.004       # m the boot shell sits outside the foot
BOOT_VOXEL = 0.006         # m voxel size of the boot remesh
BOOT_TRIS = 700            # triangles per boot shell (LOD0)


def _boot_shell(foot_pts, name):
    """Smooth closed boot last around foot_pts: convex hull -> voxel remesh -> smooth -> inflate -> decimate."""
    hb = bmesh.new()
    for co in foot_pts:
        hb.verts.new(co)
    bmesh.ops.convex_hull(hb, input=hb.verts[:])
    hme = bpy.data.meshes.new(name)
    hb.to_mesh(hme)
    hb.free()
    shell = bpy.data.objects.new(name, hme)
    bpy.context.collection.objects.link(shell)
    steps = []
    m = shell.modifiers.new("remesh", 'REMESH'); m.mode = 'VOXEL'; m.voxel_size = BOOT_VOXEL; steps.append(m.name)
    m = shell.modifiers.new("smooth", 'SMOOTH'); m.factor = 0.8; m.iterations = 10; steps.append(m.name)
    m = shell.modifiers.new("inflate", 'DISPLACE'); m.strength = BOOT_INFLATE + 0.002; m.mid_level = 0.0; steps.append(m.name)
    bpy.ops.object.select_all(action='DESELECT')
    bpy.context.view_layer.objects.active = shell
    shell.select_set(True)
    for n in steps:
        bpy.ops.object.modifier_apply(modifier=n)
    tris = sum(len(p.vertices) - 2 for p in hme.polygons)
    if tris > BOOT_TRIS:
        m = shell.modifiers.new("decimate", 'DECIMATE'); m.ratio = BOOT_TRIS / tris
        bpy.ops.object.modifier_apply(modifier=m.name)
    for v in hme.vertices:
        v.co.z = max(0.0, v.co.z)
    return shell


def bootify_feet(basemesh, rig):
    """Football boots instead of bare feet, with UV0 placed cleanly in (0.02..0.135, 0.02..0.135)
    so boot polygons have zero UV0 overlap with the MakeHuman lower face / chin / lips."""
    me = basemesh.data
    bones = rig.data.bones
    gi = {vg.name: vg.index for vg in basemesh.vertex_groups}
    shells = []
    for side in ("l", "r"):
        foot = bones["foot_" + side]
        cut = foot.head_local.z * 1.15
        foot_groups = (gi["foot_" + side], gi["ball_" + side])
        idx = []
        for v in me.vertices:
            if v.co.z <= cut and any(g.group in foot_groups and g.weight > 0.3 for g in v.groups):
                idx.append(v.index)
        shell = _boot_shell([me.vertices[i].co.copy() for i in idx], "_boot_" + side)
        kd = KDTree(len(idx))
        for i in idx:
            kd.insert(me.vertices[i].co, i)
        kd.balance()
        for vg in basemesh.vertex_groups:
            shell.vertex_groups.new(name=vg.name)
        for sv in shell.data.vertices:
            acc = {}
            near = kd.find_n(sv.co, 6)
            tot = 0.0
            for co, i, d in near:
                k = 1.0 / max(d, 1e-4)
                tot += k
                for g in me.vertices[i].groups:
                    acc[g.group] = acc.get(g.group, 0.0) + k * g.weight
            for g, w in acc.items():
                if w / tot > 0.01:
                    shell.vertex_groups[g].add([sv.index], w / tot, 'REPLACE')
        inside = set(idx)
        bm = bmesh.new()
        bm.from_mesh(me)
        bm.faces.ensure_lookup_table()
        doomed = [f for f in bm.faces if all(v.index in inside for v in f.verts)
                  and max(v.co.z for v in f.verts) < cut * 0.85]
        bmesh.ops.delete(bm, geom=doomed, context='FACES_ONLY')
        loose = [v for v in bm.verts if not v.link_faces]
        bmesh.ops.delete(bm, geom=loose, context='VERTS')
        bm.to_mesh(me)
        bm.free()
        me.update()
        log(f"boot {side}: shell {len(shell.data.vertices)} verts, {len(doomed)} foot faces removed, boot line {cut:.3f} m")
        shells.append(shell)

    # Map boot UVs into the vacant lower-left MakeHuman foot patch (0.02..0.135, 0.02..0.135) inside (0.02..0.16)^2.
    # Split left/right boots cleanly side-by-side in U so they don't overlap each other or any ankle/face polys.
    for s_idx, shell in enumerate(shells):
        uv = shell.data.uv_layers.new(name="UVMap")
        ys = [v.co.y for v in shell.data.vertices]
        zs = [v.co.z for v in shell.data.vertices]
        y0, y1 = min(ys), max(ys)
        z0, z1 = min(zs), max(zs)
        dy = max(y1 - y0, 1e-4)
        dz = max(z1 - z0, 1e-4)
        u_base = 0.020 if s_idx == 0 else 0.080
        u_span = 0.052
        for loop in shell.data.loops:
            co = shell.data.vertices[loop.vertex_index].co
            u = u_base + u_span * ((co.y - y0) / dy)
            v_uv = 0.020 + 0.112 * ((co.z - z0) / dz)
            uv.data[loop.index].uv = (u, v_uv)
        for p in shell.data.polygons:
            p.use_smooth = True

    bpy.ops.object.select_all(action='DESELECT')
    for shell in shells:
        shell.select_set(True)
    basemesh.select_set(True)
    bpy.context.view_layer.objects.active = basemesh
    bpy.ops.object.join()


def scale_to_height(rig, basemesh, height_m):
    bpy.context.view_layer.update()
    zs = [(basemesh.matrix_world @ v.co).z for v in basemesh.data.vertices]
    h = max(zs) - min(zs)
    s = height_m / h
    for o in (rig, basemesh):
        o.select_set(True)
    rig.scale = (s, s, s)
    rig.location.z -= min(zs) * s
    bpy.context.view_layer.update()
    bpy.ops.object.select_all(action='DESELECT')
    rig.select_set(True)
    basemesh.select_set(True)
    bpy.context.view_layer.objects.active = rig
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    log(f"height {h:.3f} m -> {height_m:.3f} m (x{s:.4f})")
    return s


KIT_EYE_HEIGHT = 0.226


def align_neck_joint(rig, basemesh):
    me = basemesh.data
    eye = [me.vertices[i].co for p in me.polygons if p.material_index == 1 for i in p.vertices]
    eye_z = sum(c.z for c in eye) / len(eye)
    eye_x = sum(abs(c.x) for c in eye) / len(eye)
    bpy.ops.object.select_all(action='DESELECT')
    bpy.context.view_layer.objects.active = rig
    rig.select_set(True)
    bpy.ops.object.mode_set(mode='EDIT')
    neck = rig.data.edit_bones["neck_01"]
    old = neck.head.z
    neck.head.z = eye_z - KIT_EYE_HEIGHT
    bpy.ops.object.mode_set(mode='OBJECT')
    log(f"neck_01 {old:.3f} -> {eye_z - KIT_EYE_HEIGHT:.3f} m (eyes at {eye_z:.3f} m, x +-{eye_x:.3f})")
    return eye_z, eye_x


def tri_count(obj):
    return sum(len(p.vertices) - 2 for p in obj.data.polygons)


def make_materials_and_eye_uvs(basemesh):
    """Assign M_Body (slot 0) and M_Eyes (slot 1), and remap front hemisphere of each eyeball to [0,1]^2."""
    me = basemesh.data
    me.materials.clear()
    skin = bpy.data.materials.new("M_Body")
    skin.diffuse_color = (0.80, 0.62, 0.50, 1.0)
    eyes = bpy.data.materials.new("M_Eyes")
    eyes.diffuse_color = (0.92, 0.92, 0.90, 1.0)
    me.materials.append(skin)
    me.materials.append(eyes)

    bm = bmesh.new()
    bm.from_mesh(me)
    bm.faces.ensure_lookup_table()
    seen, pieces = set(), []
    for f in bm.faces:
        if f.index in seen:
            continue
        stack, piece = [f], []
        seen.add(f.index)
        while stack:
            g = stack.pop()
            piece.append(g)
            for e in g.edges:
                for h in e.link_faces:
                    if h.index not in seen:
                        seen.add(h.index)
                        stack.append(h)
        pieces.append(piece)
    pieces.sort(key=len, reverse=True)

    uv_layer = bm.loops.layers.uv.active
    eye_infos = []
    for piece in pieces[1:]:
        if sum(f.calc_center_median().z for f in piece) / len(piece) > 1.0:
            pverts = list({v for f in piece for v in f.verts})
            center = sum((v.co for v in pverts), Vector((0.0, 0.0, 0.0))) / len(pverts)
            radius = sum((v.co - center).length for v in pverts) / len(pverts)
            eye_infos.append((center, radius))
            for f in piece:
                f.material_index = 1
                if uv_layer is not None:
                    for loop in f.loops:
                        d = loop.vert.co - center
                        ln = d.length
                        if ln > 1e-8:
                            d = d / ln
                        else:
                            d = Vector((0.0, -1.0, 0.0))
                        # Front-facing hemisphere in Blender is -Y (maps to +Z forward in Unity FBX).
                        # +Z is up in Blender (+Y up in Unity), +X is athlete left (viewer right).
                        if d.y <= 0.0:
                            u = 0.5 + 0.5 * d.x
                            v_uv = 0.5 + 0.5 * d.z
                        else:
                            # Clamp back-hemisphere vertices onto the outer equator circle (sclera white).
                            r_xz = math.hypot(d.x, d.z)
                            if r_xz > 1e-6:
                                u = 0.5 + 0.5 * (d.x / r_xz)
                                v_uv = 0.5 + 0.5 * (d.z / r_xz)
                            else:
                                u, v_uv = 1.0, 0.5
                        loop[uv_layer].uv = (max(0.0, min(1.0, u)), max(0.0, min(1.0, v_uv)))

    bm.to_mesh(me)
    bm.free()
    for p in me.polygons:
        p.use_smooth = True
    me.update()
    return len(pieces), eye_infos


def build_full_mesh_shape_deltas(basemesh, rig, scale_s, head_morphs, build_morphs, eye_infos):
    """Map the 16 shape key delta arrays onto the un-decimated, scaled, bootified basemesh via orig_vid."""
    me = basemesh.data
    attr = me.attributes.get("orig_vid")
    if attr is None:
        raise RuntimeError("Missing orig_vid vertex attribute")
    n = len(me.vertices)
    full_deltas = {}
    head_z = rig.data.bones["head"].head_local.z
    foot_z = max(rig.data.bones["foot_l"].head_local.z, rig.data.bones["foot_r"].head_local.z)

    eye_vert_set = {vi for p in me.polygons if p.material_index == 1 for vi in p.vertices}

    for name in SHAPE_KEY_ORDER:
        deltas = [Vector((0.0, 0.0, 0.0)) for _ in range(n)]
        if name in head_morphs:
            src = head_morphs[name]
            for vi in range(n):
                oid = attr.data[vi].value
                if oid > 0:
                    deltas[vi] = src[oid - 1] * scale_s
        elif name in build_morphs:
            src = build_morphs[name]
            for vi in range(n):
                if vi in eye_vert_set:
                    continue
                oid = attr.data[vi].value
                if oid <= 0:
                    continue
                co = me.vertices[vi].co
                # Fade smoothly to 0 above lower jaw so hair cap fit & eye sockets stay locked.
                if co.z >= head_z - 0.02:
                    continue
                head_fade = 1.0
                if co.z > head_z - 0.12:
                    head_fade = (head_z - 0.02 - co.z) / 0.10
                # Fade smoothly to 0 near boot cuff so boot shell stays planted and watertight.
                foot_fade = 1.0
                if co.z < foot_z + 0.06:
                    foot_fade = max(0.0, (co.z - (foot_z + 0.01)) / 0.05)
                w = head_fade * foot_fade
                if w > 1e-4:
                    deltas[vi] = src[oid - 1] * (scale_s * w)
        full_deltas[name] = deltas

    # Guarantee Expr_Blink upper eyelids never clip through eyeballs at weight 1.0.
    if "Expr_Blink" in full_deltas and eye_infos:
        blink = full_deltas["Expr_Blink"]
        for vi in range(n):
            if vi in eye_vert_set:
                continue
            d = blink[vi]
            if d.length < 5e-4:
                continue
            p1 = me.vertices[vi].co + d
            best_c, best_r = min(eye_infos, key=lambda er: (p1 - er[0]).length)
            offset = p1 - best_c
            min_r = best_r + 0.0014
            if offset.length < min_r and offset.length > 1e-6:
                p_safe = best_c + offset.normalized() * min_r
                blink[vi] = p_safe - me.vertices[vi].co

    # Clean up temporary orig_vid attribute before LOD creation & export.
    me.attributes.remove(attr)
    return full_deltas


def prepare_lod0_protection_group(basemesh, rig):
    """Create _decimate_body (weight=1.0 on body/limbs/boots, absent=0.0 on head/face/eyeballs)
    so LOD0 decimation preserves 100% of face/head/eyeball topology."""
    me = basemesh.data
    head_idx = basemesh.vertex_groups["head"].index
    eye_verts = {vi for p in me.polygons if p.material_index == 1 for vi in p.vertices}
    neck_cut = rig.data.bones["neck_01"].head_local.z

    vg_body = basemesh.vertex_groups.new(name="_decimate_body")
    vg_eyes_low = basemesh.vertex_groups.new(name="_decimate_lod1")
    prot_count = 0
    for v in me.vertices:
        is_head = any(g.group == head_idx and g.weight > 0.12 for g in v.groups) and v.co.z > neck_cut
        is_eye = v.index in eye_verts
        if is_head or is_eye:
            prot_count += 1
            # On LOD1 allow gentle decimation on head, still heavily biasing body collapse first.
            vg_eyes_low.add([v.index], 0.0 if is_eye else 0.35, 'REPLACE')
        else:
            vg_body.add([v.index], 1.0, 'REPLACE')
            vg_eyes_low.add([v.index], 1.0, 'REPLACE')
    log(f"LOD0 head+eye protected verts: {prot_count} / {len(me.vertices)}")
    return vg_body.name, vg_eyes_low.name


def make_lods(basemesh, rig, name, no_lods, vg_lod0, vg_lod1):
    from bl_ext.user_default.mpfb.services.rigservice import RigService
    lods = []
    budgets = LOD_TRIS[:1] if no_lods else LOD_TRIS
    full = tri_count(basemesh)
    for i, budget in enumerate(budgets):
        if i == 0:
            obj = basemesh
        else:
            obj = basemesh.copy()
            obj.data = basemesh.data.copy()
            bpy.context.collection.objects.link(obj)
        obj.name = obj.data.name = f"{name}_LOD{i}"
        ratio = min(1.0, budget / full)
        if ratio < 0.999:
            for m in list(obj.modifiers):
                if m.type == 'ARMATURE':
                    obj.modifiers.remove(m)
            d = obj.modifiers.new("decimate", 'DECIMATE')
            d.decimate_type = 'COLLAPSE'
            d.ratio = ratio
            d.use_symmetry = True
            d.symmetry_axis = 'X'
            d.delimit = {'UV', 'SEAM', 'MATERIAL'}
            d.use_collapse_triangulate = False
            if i == 0:
                d.vertex_group = vg_lod0
                d.invert_vertex_group = False
                d.vertex_group_factor = 1.0
            elif i == 1:
                d.vertex_group = vg_lod1
                d.invert_vertex_group = False
                d.vertex_group_factor = 1.0
            bpy.ops.object.select_all(action='DESELECT')
            bpy.context.view_layer.objects.active = obj
            obj.select_set(True)
            bpy.ops.object.modifier_apply(modifier=d.name)
            RigService.ensure_armature_modifier(obj, rig)
        for tmp_vg in (vg_lod0, vg_lod1):
            vg = obj.vertex_groups.get(tmp_vg)
            if vg is not None:
                obj.vertex_groups.remove(vg)
        obj.parent = rig
        lods.append(obj)
        log(f"{obj.name}: {len(obj.data.vertices)} verts, {tri_count(obj)} tris")
    return lods


def transfer_shape_keys_to_lod(lod_obj, src_me, full_deltas):
    """Transfer all 16 shape keys from the un-decimated source mesh to a decimated LOD using exact
    vertex correspondence where preserved (< 1e-5 m) and BVHTree surface triangle barycentric interpolation elsewhere."""
    src_bm = bmesh.new()
    src_bm.from_mesh(src_me)
    bmesh.ops.triangulate(src_bm, faces=src_bm.faces[:])
    src_bm.verts.ensure_lookup_table()
    src_bm.faces.ensure_lookup_table()

    # Track original vertex index for each triangulated bmesh vertex (bmesh vertices preserve mesh order).
    bvh = BVHTree.FromBMesh(src_bm)
    kd = KDTree(len(src_me.vertices))
    for i, v in enumerate(src_me.vertices):
        kd.insert(v.co, i)
    kd.balance()

    lod_me = lod_obj.data
    n_lod = len(lod_me.vertices)
    # Precompute surface mapping (vid_a, vid_b, vid_c, w_a, w_b, w_c) for each LOD vertex.
    mapping = []
    for lv in lod_me.vertices:
        _, idx, dist = kd.find(lv.co)
        if dist < 1e-5:
            mapping.append((idx, idx, idx, 1.0, 0.0, 0.0))
            continue
        loc, _, f_idx, _ = bvh.find_nearest(lv.co)
        if f_idx is None:
            mapping.append((idx, idx, idx, 1.0, 0.0, 0.0))
            continue
        f = src_bm.faces[f_idx]
        v0, v1, v2 = f.verts[0], f.verts[1], f.verts[2]
        # Compute 3D barycentric coordinates of loc in triangle (v0.co, v1.co, v2.co).
        e0 = v1.co - v0.co
        e1 = v2.co - v0.co
        ep = loc - v0.co
        d00 = e0.dot(e0)
        d01 = e0.dot(e1)
        d11 = e1.dot(e1)
        d20 = ep.dot(e0)
        d21 = ep.dot(e1)
        denom = d00 * d11 - d01 * d01
        if abs(denom) < 1e-12:
            mapping.append((idx, idx, idx, 1.0, 0.0, 0.0))
            continue
        wb = max(0.0, min(1.0, (d11 * d20 - d01 * d21) / denom))
        wc = max(0.0, min(1.0, (d00 * d21 - d01 * d20) / denom))
        wa = max(0.0, 1.0 - wb - wc)
        s_w = wa + wb + wc
        wa, wb, wc = wa / s_w, wb / s_w, wc / s_w
        mapping.append((v0.index, v1.index, v2.index, wa, wb, wc))

    src_bm.free()

    lod_obj.shape_key_add(name="Basis", from_mix=False)
    for kname in SHAPE_KEY_ORDER:
        deltas = full_deltas[kname]
        kb = lod_obj.shape_key_add(name=kname, from_mix=False)
        kb.value = 0.0
        for vi in range(n_lod):
            ia, ib, ic, wa, wb, wc = mapping[vi]
            d = deltas[ia] * wa + deltas[ib] * wb + deltas[ic] * wc
            kb.data[vi].co = lod_me.vertices[vi].co + d
    log(f"{lod_obj.name}: transferred {len(SHAPE_KEY_ORDER)} shape keys")


def normalize_weights(obj, max_influences=4):
    """Unity skins with 4 bones per vertex by default: keep the 4 strongest and renormalise, so import does not."""
    bpy.ops.object.select_all(action='DESELECT')
    bpy.context.view_layer.objects.active = obj
    obj.select_set(True)
    bpy.ops.object.vertex_group_limit_total(group_select_mode='ALL', limit=max_influences)
    bpy.ops.object.vertex_group_normalize_all(group_select_mode='ALL', lock_active=False)
    bpy.ops.object.vertex_group_clean(group_select_mode='ALL', limit=0.001)
    bpy.ops.object.vertex_group_normalize_all(group_select_mode='ALL', lock_active=False)


def report(rig, lods, args, pieces):
    bones = rig.data.bones
    r = {
        "generator": "tools/blender/athlete_body.py",
        "blender": bpy.app.version_string,
        "mpfb": "2.0.18",
        "build": args.build,
        "height_cm": args.height_cm,
        "macros": dict(gender=1.0, age=0.5, proportions=1.0, height=0.6, **BUILDS[args.build]),
        "targets": ATHLETE_TARGETS,
        "lods": {
            o.name: {
                "verts": len(o.data.vertices),
                "tris": tri_count(o),
                "shape_keys": [k.name for k in o.data.shape_keys.key_blocks if k.name != "Basis"]
                if o.data.shape_keys else [],
            }
            for o in lods
        },
        "mesh_pieces": pieces,
        "bones": len(bones),
        "joints_m": {
            n: [round(c, 4) for c in bones[n].head_local]
            for n in (
                "pelvis", "spine_03", "neck_01", "head",
                "upperarm_l", "hand_l", "thigh_l", "calf_l", "foot_l", "ball_l",
            )
        },
    }
    return r


def _apply_deltas_to_copy(basemesh, rig, deltas_by_vid):
    """Create a mesh copy with target deltas baked in, rigged to `rig` for synchronized T-pose deformation."""
    clone = basemesh.copy()
    clone.data = basemesh.data.copy()
    bpy.context.collection.objects.link(clone)
    clone.parent = rig
    for i, d in enumerate(deltas_by_vid):
        clone.data.vertices[i].co += d
    return clone


def main():
    args = parse_args()
    reset_scene()
    basemesh, rig = build_human(args)
    rig.name = rig.data.name = "Armature"

    # Compute the 14 head/expression deltas on the un-stripped basemesh (indices 0..19157).
    head_specs = {}
    head_specs.update(IDENTITY_SHAPE_SPECS)
    head_specs.update(EXPRESSION_SHAPE_SPECS)
    head_morphs = compute_target_combo_deltas(basemesh, head_specs)

    # Compute Build_Slim / Build_Stocky on clones so they undergo the exact same T-pose arm/leg rotations.
    raw_build_morphs = compute_target_combo_deltas(basemesh, BUILD_SHAPE_SPECS)
    slim_clone = _apply_deltas_to_copy(basemesh, rig, raw_build_morphs["Build_Slim"])
    stocky_clone = _apply_deltas_to_copy(basemesh, rig, raw_build_morphs["Build_Stocky"])

    # Tag original vertex indices (1-based; 0 = non-MakeHuman shell vertex) before stripping helpers.
    attr = basemesh.data.attributes.new(name="orig_vid", type='INT', domain='POINT')
    for i in range(len(basemesh.data.vertices)):
        attr.data[i].value = i + 1

    strip_helpers(basemesh, remove_extra_vgs=True)
    strip_helpers(slim_clone, remove_extra_vgs=False)
    strip_helpers(stocky_clone, remove_extra_vgs=False)

    tpose(rig, basemesh, build_clones=(slim_clone, stocky_clone))

    # Extract T-posed Build_Slim / Build_Stocky deltas mapped back to orig_vid (before bootify_feet removes toes).
    attr = basemesh.data.attributes["orig_vid"]
    build_morphs = {"Build_Slim": [Vector((0.0, 0.0, 0.0))] * 20000, "Build_Stocky": [Vector((0.0, 0.0, 0.0))] * 20000}
    for i, v in enumerate(basemesh.data.vertices):
        oid = attr.data[i].value - 1
        build_morphs["Build_Slim"][oid] = slim_clone.data.vertices[i].co - v.co
        build_morphs["Build_Stocky"][oid] = stocky_clone.data.vertices[i].co - v.co
    bpy.data.objects.remove(slim_clone, do_unlink=True)
    bpy.data.objects.remove(stocky_clone, do_unlink=True)

    bootify_feet(basemesh, rig)
    scale_s = scale_to_height(rig, basemesh, args.height_cm / 100.0)
    pieces, eye_infos = make_materials_and_eye_uvs(basemesh)
    align_neck_joint(rig, basemesh)

    # Snapshot the un-decimated, scaled mesh & compute the 16 exact deltas before LOD decimation.
    full_deltas = build_full_mesh_shape_deltas(basemesh, rig, scale_s, head_morphs, build_morphs, eye_infos)
    full_src_me = basemesh.data.copy()

    vg_lod0, vg_lod1 = prepare_lod0_protection_group(basemesh, rig)
    lods = make_lods(basemesh, rig, args.name, args.no_lods, vg_lod0, vg_lod1)

    for i, o in enumerate(lods):
        normalize_weights(o)
        if i in (0, 1):
            transfer_shape_keys_to_lod(o, full_src_me, full_deltas)
    bpy.data.meshes.remove(full_src_me)

    rep = report(rig, lods, args, pieces)
    log(json.dumps(rep["lods"]), "joints", json.dumps(rep["joints_m"]))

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
        use_armature_deform_only=False, bake_anim=False, path_mode='STRIP', embed_textures=False)
    log("wrote", out)
    if args.glb:
        bpy.ops.export_scene.gltf(filepath=os.path.abspath(args.glb), use_selection=True, export_format='GLB',
                                  export_animations=False, export_skins=True, export_yup=True)
        log("wrote", args.glb)
    if args.report:
        with open(args.report, "w") as f:
            json.dump(rep, f, indent=2)
    if args.blend:
        bpy.ops.wm.save_as_mainfile(filepath=os.path.abspath(args.blend))


if __name__ == "__main__":
    main()
