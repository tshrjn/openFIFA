# SPDX-License-Identifier: AGPL-3.0-or-later
"""OpenFIFA stadium hero props: goal frame, corner flag, technical dugout, pitchside broadcast camera.

    blender -b --factory-startup --python tools/blender/build_stadium_hero_props.py -- \
        [--stage all|build|render|bake|export] [--only goal,flag,dugout,camera] [--samples 64] [--threads 6]

Every prop is built twice from the same parametric code: HIGH quality (more segments, bevels, procedural multi-layer
PBR, used for the Cycles inspection renders and as the bake source) and LOW quality (game mesh, joined, smart-UV
atlas, single bake target). High -> low bakes: Albedo / Normal (tangent, OpenGL +Y) / Roughness / AO, plus a URP
MetallicSmoothness pack (R = metallic, A = 1 - roughness).

Blend files (not in git): <review>/stadium_goal.blend, stadium_dugout.blend, stadium_kit.blend (flag + camera).
Units metres, Blender Z-up; FBX export is -Z forward / Y up with the space transform baked (Unity rotation 0).
"""
import argparse
import json
import math
import os
import sys

import bmesh
import bpy
import numpy as np
from mathutils import Matrix, Vector

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import hyperreal_lib as H  # noqa: E402

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
# Runtime-loaded props/maps go under Resources/ (it ships whole in the player); authoring-only outputs
# (the not-yet-wired goal frame, corner flag and broadcast camera, and Roughness maps already packed into MetallicSmoothness.a) go to
# ART_SRC. The goal frame waits for a rear profile matching the game's net box (top 1.0 m, ground 2.0 m deep).
ART = os.path.join(REPO, "OpenFifa", "Assets", "Resources", "Art", "Stadium")
ART_SRC = os.path.join(REPO, "OpenFifa", "Assets", "Art", "Hyperreal", "Stadium")

HIGH = dict(name="high", seg=32, seg_s=16, bev=3, curve=48, high=True)
LOW = dict(name="low", seg=16, seg_s=8, bev=1, curve=20, high=False)


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    p = argparse.ArgumentParser(prog="build_stadium_hero_props.py")
    p.add_argument("--stage", default="all", help="all, or a comma-separated list of build, render, bake, export")
    p.add_argument("--only", default="goal,flag,dugout,camera", help="comma-separated props")
    p.add_argument("--samples", type=int, default=64)
    p.add_argument("--threads", type=int, default=6)
    p.add_argument("--pct", type=int, default=100, help="render resolution percentage")
    p.add_argument("--shot", default="", help="only render stills whose file name contains this")
    p.add_argument("--review", default=os.path.expanduser("~/GameDev/review/blender-hyperreal/track_a"))
    a = p.parse_args(argv)
    for flag, value, known in (("--stage", a.stage, {"all", "build", "render", "bake", "export"}), ("--only", a.only, set(PROPS))):
        unknown = set(value.split(",")) - known
        if unknown:
            p.error(f"unknown {flag} {sorted(unknown)}; choose from {sorted(known)}")
    return vars(a)


# ================================================================================================================
# Materials (HIGH) and game slots (LOW)
# ================================================================================================================

def M(key, Q):
    """Material for a part key. LOW gets the prop's game slot(s); HIGH gets the procedural PBR material."""
    if not Q["high"]:
        slot = GAME_SLOTS.get(key, None)
        return bpy.data.materials.get(slot) or H.new_material(slot, base_color=(0.7, 0.7, 0.7, 1))
    if key in bpy.data.materials:
        return bpy.data.materials[key]
    return MAT_FACTORY[key]()


GAME_SLOTS = {}  # filled per prop: part material key -> game slot name


def mat_powdercoat_white():
    m = H.layered_metal("MAT_Goal_PowderCoat", (0.80, 0.80, 0.79), 0.36, rough_var=0.06, scratch=0.25,
                        grime=0.35, metallic=0.0, dirt_height=(0.0, 0.30))
    nt = m.node_tree
    # orange-peel texture of powder coat
    n = H.noise(nt, H.texcoord(nt, 'Object'), 900.0, 2, 0.5, (-1000, -1300))
    b = H.bsdf_of(m)
    prev = b.inputs['Normal'].links[0].from_socket
    H.lk(nt, H.bump(nt, n.outputs['Fac'], 0.00004, 0.5, normal=prev, loc=(-150, -1100)), b.inputs['Normal'])
    return m


def mat_galv_steel():
    m = H.layered_metal("MAT_Goal_GalvSteel", (0.56, 0.57, 0.58), 0.42, rough_var=0.10, scratch=0.5, grime=0.5,
                        metallic=1.0, dirt_height=(0.0, 0.25))
    nt = m.node_tree
    b = H.bsdf_of(m)
    # zinc spangle: large voronoi crystals shift roughness
    v = H.nd(nt, "ShaderNodeTexVoronoi", (-1300, 600))
    v.inputs['Scale'].default_value = 60.0
    H.lk(nt, H.texcoord(nt, 'Object'), v.inputs['Vector'])
    sp = H.map_range(nt, v.outputs['Color'], 0, 1, -0.08, 0.08, (-1100, 600))
    r_old = b.inputs['Roughness'].links[0].from_socket
    H.lk(nt, H.math_node(nt, 'ADD', r_old, sp, (-200, 500), clamp=True), b.inputs['Roughness'])
    return m


def mat_collar():
    return H.layered_metal("MAT_Goal_SocketCollar", (0.62, 0.62, 0.63), 0.30, rough_var=0.08, scratch=0.8, grime=0.6,
                           metallic=1.0, dirt_height=(0.0, 0.11))


def mat_wire():
    m = H.layered_metal("MAT_SteelWire", (0.60, 0.61, 0.62), 0.33, rough_var=0.05, scratch=0.3, grime=0.2,
                        metallic=1.0)
    nt = m.node_tree
    b = H.bsdf_of(m)
    uv = H.nd(nt, "ShaderNodeUVMap", (-1400, -1500))
    sep = H.nd(nt, "ShaderNodeSeparateXYZ", (-1200, -1500))
    H.lk(nt, uv.outputs[0], sep.inputs[0])
    # 7-strand lay: helical ridges u*7 + v*k
    t = H.math_node(nt, 'ADD', H.math_node(nt, 'MULTIPLY', sep.outputs['X'], 370.0, (-1000, -1500)),
                    H.math_node(nt, 'MULTIPLY', sep.outputs['Y'], 90.0, (-1000, -1650)), (-850, -1550))
    s = H.math_node(nt, 'SINE', H.math_node(nt, 'MULTIPLY', t, 6.2832, (-700, -1550)), None, (-550, -1550))
    prev = b.inputs['Normal'].links[0].from_socket
    H.lk(nt, H.bump(nt, s, 0.0004, 0.6, normal=prev, loc=(-300, -1500)), b.inputs['Normal'])
    return m


def mat_anchor():
    return H.layered_metal("MAT_Goal_AnchorPaint", (0.045, 0.047, 0.050), 0.55, rough_var=0.1, scratch=0.6,
                           grime=0.6, metallic=0.0, dirt_height=(0.0, 0.10))


def mat_black_nylon():
    return H.layered_metal("MAT_BlackNylon", (0.022, 0.022, 0.024), 0.48, rough_var=0.06, scratch=0.1, grime=0.2,
                           metallic=0.0)


def mat_rubber():
    m = H.layered_metal("MAT_Rubber", (0.025, 0.025, 0.026), 0.68, rough_var=0.08, scratch=0.05, grime=0.4,
                        metallic=0.0, dirt_height=(0.0, 0.08))
    return m


def mat_fiberglass_pole():
    """White gel-coat fibreglass with faint long fibres, a crimson band at the top, grass/mud at the root."""
    m = H.layered_metal("MAT_Flag_Fiberglass", (0.78, 0.78, 0.76), 0.28, rough_var=0.06, scratch=0.4, grime=0.3,
                        metallic=0.0, dirt_height=(0.0, 0.18), coat=0.4)
    nt = m.node_tree
    b = H.bsdf_of(m)
    co = H.texcoord(nt, 'Object')
    sep = H.nd(nt, "ShaderNodeSeparateXYZ", (-1300, 900))
    H.lk(nt, co, sep.inputs[0])
    z = sep.outputs['Z']
    # alternating crimson/white bands every 0.25 m (high-vis corner post)
    band = H.math_node(nt, 'MODULO', H.math_node(nt, 'FLOOR', H.math_node(nt, 'DIVIDE', z, 0.25, (-1100, 900)),
                                                 None, (-950, 900)), 2.0, (-800, 900))
    old = b.inputs['Base Color'].links[0].from_socket
    col = H.mix_rgb(nt, band, old, (0.30, 0.012, 0.03, 1), 'MIX', (-150, 700))
    H.lk(nt, col, b.inputs['Base Color'])
    return m


def mat_brass():
    return H.layered_metal("MAT_Brass", (0.80, 0.58, 0.28), 0.30, rough_var=0.1, scratch=0.6, grime=0.8,
                           metallic=1.0, dirt_color=(0.10, 0.08, 0.04))


def mat_spring_steel():
    return H.layered_metal("MAT_SpringSteel", (0.50, 0.51, 0.52), 0.35, rough_var=0.08, scratch=0.5, grime=0.7,
                           metallic=1.0, dirt_height=(0.0, 0.2))


def mat_flag_fabric():
    """Polyester flag: diagonal crimson / ember split, double-stitched hem, weave bump, sheen, slight translucency."""
    m = H.new_material("MAT_Flag_Fabric", roughness=0.62, sheen=0.4, sheen_roughness=0.35, specular=0.35)
    nt = m.node_tree
    b = H.bsdf_of(m)
    uv = H.nd(nt, "ShaderNodeUVMap", (-1600, 0))
    sep = H.nd(nt, "ShaderNodeSeparateXYZ", (-1400, 0))
    H.lk(nt, uv.outputs[0], sep.inputs[0])
    u, v = sep.outputs['X'], sep.outputs['Y']   # metres across (0 at pole) / up
    W, Hh = 0.45, 0.42
    diag = H.math_node(nt, 'GREATER_THAN', H.math_node(nt, 'ADD', H.math_node(nt, 'DIVIDE', u, W, (-1200, 200)),
                                                       H.math_node(nt, 'DIVIDE', v, Hh, (-1200, 50)), (-1050, 150)),
                       1.0, (-900, 150))
    col = H.mix_rgb(nt, diag, (0.30, 0.010, 0.026, 1), (0.56, 0.065, 0.020, 1), 'MIX', (-700, 200))
    # hem: 14 mm folded band along the three free edges (+ sleeve at pole), two stitch rows
    def edge_dist():
        d1 = H.math_node(nt, 'SUBTRACT', W, u, (-1200, -300))
        d2 = H.math_node(nt, 'SUBTRACT', Hh, v, (-1200, -450))
        dm = H.math_node(nt, 'MINIMUM', d1, d2, (-1050, -350))
        dm = H.math_node(nt, 'MINIMUM', dm, v, (-950, -350))
        return H.math_node(nt, 'MINIMUM', dm, H.math_node(nt, 'SUBTRACT', u, 0.0, (-1050, -550)), (-850, -400))
    ed = edge_dist()
    hem = H.math_node(nt, 'LESS_THAN', ed, 0.014, (-700, -300))
    # stitch rows at 4 mm and 11 mm from the edge, 3.5 mm stitch pitch along the edge
    along = H.math_node(nt, 'ADD', u, v, (-850, -650))
    dash = H.math_node(nt, 'SINE', H.math_node(nt, 'MULTIPLY', along, 2 * math.pi / 0.0035, (-700, -650)), None,
                       (-550, -650))
    dash = H.math_node(nt, 'GREATER_THAN', dash, 0.1, (-400, -650))
    row1 = H.math_node(nt, 'LESS_THAN', H.math_node(nt, 'ABSOLUTE', H.math_node(nt, 'SUBTRACT', ed, 0.004, (-700, -800)),
                                                    None, (-550, -800)), 0.0007, (-400, -800))
    row2 = H.math_node(nt, 'LESS_THAN', H.math_node(nt, 'ABSOLUTE', H.math_node(nt, 'SUBTRACT', ed, 0.011, (-700, -950)),
                                                    None, (-550, -950)), 0.0007, (-400, -950))
    st = H.math_node(nt, 'MULTIPLY', H.math_node(nt, 'MAXIMUM', row1, row2, (-250, -850)), dash, (-100, -850))
    col = H.mix_rgb(nt, H.math_node(nt, 'MULTIPLY', st, 0.7, (0, -850)), col, (0.62, 0.58, 0.50, 1), 'MIX', (100, 200))
    # weave + slight dirt toward the bottom free corner
    n = H.noise(nt, H.texcoord(nt, 'Object'), 6.0, 4, 0.6, (-900, 500))
    dirt = H.map_range(nt, n.outputs['Fac'], 0.55, 0.75, 0.0, 0.25, (-700, 500))
    col = H.mix_rgb(nt, dirt, col, (0.08, 0.06, 0.04, 1), 'MULTIPLY', (250, 200))
    H.lk(nt, col, b.inputs['Base Color'])
    wv = H.nd(nt, "ShaderNodeTexWave", (-900, -1200))
    wv.inputs['Scale'].default_value = 1500.0
    H.lk(nt, uv.outputs[0], wv.inputs['Vector'])
    h = H.math_node(nt, 'ADD', H.math_node(nt, 'MULTIPLY', wv.outputs['Fac'], 0.15, (-700, -1200)),
                    H.math_node(nt, 'MULTIPLY', hem, 0.6, (-700, -1350)), (-500, -1250))
    h = H.math_node(nt, 'ADD', h, H.math_node(nt, 'MULTIPLY', st, 0.3, (-500, -1400)), (-350, -1300))
    H.lk(nt, H.bump(nt, h, 0.0012, 1.0, loc=(-150, -1200)), b.inputs['Normal'])
    rr = H.map_range(nt, n.outputs['Fac'], 0.3, 0.7, 0.55, 0.70, (-500, -100))
    H.lk(nt, rr, b.inputs['Roughness'])
    return m


def mat_anodized_dark():
    return H.layered_metal("MAT_Dugout_AnodizedRib", (0.035, 0.037, 0.040), 0.32, rough_var=0.07, scratch=0.6,
                           grime=0.5, metallic=1.0)


def mat_polycarb():
    m = H.new_material("MAT_Dugout_Polycarb", base_color=(0.80, 0.82, 0.85, 1), roughness=0.07, ior=1.585,
                       transmission=1.0, specular=0.5)
    nt = m.node_tree
    b = H.bsdf_of(m)
    co = H.texcoord(nt, 'Object')
    n = H.noise(nt, co, 3.0, 5, 0.6, (-800, -100))
    # dried water spots / dust film: roughness patches
    vor = H.nd(nt, "ShaderNodeTexVoronoi", (-800, -400))
    vor.inputs['Scale'].default_value = 140
    H.lk(nt, co, vor.inputs['Vector'])
    spots = H.map_range(nt, vor.outputs['Distance'], 0.0, 0.12, 0.25, 0.0, (-600, -400))
    dust = H.map_range(nt, n.outputs["Fac"], 0.4, 0.7, 0.05, 0.18, (-600, -100))
    H.lk(nt, H.math_node(nt, 'ADD', dust, spots, (-400, -200), clamp=True), b.inputs['Roughness'])
    # thin tinted sheet: let shadow rays through (Cycles has no cheap refractive caustics, so a transmissive
    # sheet would otherwise shadow the whole dugout like an opaque roof)
    lp = H.nd(nt, "ShaderNodeLightPath", (0, 400))
    tr = H.nd(nt, "ShaderNodeBsdfTransparent", (0, 200))
    tr.inputs['Color'].default_value = (0.70, 0.72, 0.75, 1)
    mx = H.nd(nt, "ShaderNodeMixShader", (300, 100))
    out = next(n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL')
    H.lk(nt, lp.outputs['Is Shadow Ray'], mx.inputs[0])
    H.lk(nt, b.outputs[0], mx.inputs[1])
    H.lk(nt, tr.outputs[0], mx.inputs[2])
    H.lk(nt, mx.outputs[0], out.inputs['Surface'])
    return m


def mat_diamond_plate():
    """Aluminium tread plate: raised diamond lugs alternating +-45 deg (shader-built), scuffed, dirt in the valleys."""
    m = H.new_material("MAT_Dugout_DiamondPlate", base_color=(0.72, 0.72, 0.73, 1), metallic=1.0, roughness=0.32)
    nt = m.node_tree
    b = H.bsdf_of(m)
    co = H.texcoord(nt, 'Object')
    sep = H.nd(nt, "ShaderNodeSeparateXYZ", (-1800, 0))
    H.lk(nt, co, sep.inputs[0])
    k = 1.0 / 0.032
    uu = H.math_node(nt, 'MULTIPLY', sep.outputs['X'], k, (-1600, 100))
    vv = H.math_node(nt, 'MULTIPLY', sep.outputs['Y'], k, (-1600, -100))
    fu = H.math_node(nt, 'SUBTRACT', H.math_node(nt, 'FRACT', uu, None, (-1450, 100)), 0.5, (-1300, 100))
    fv = H.math_node(nt, 'SUBTRACT', H.math_node(nt, 'FRACT', vv, None, (-1450, -100)), 0.5, (-1300, -100))
    par = H.math_node(nt, 'MODULO', H.math_node(nt, 'ADD', H.math_node(nt, 'FLOOR', uu, None, (-1450, 250)),
                                                H.math_node(nt, 'FLOOR', vv, None, (-1450, -250)), (-1300, 250)),
                      2.0, (-1150, 250))
    r1 = H.math_node(nt, 'MULTIPLY', H.math_node(nt, 'ADD', fu, fv, (-1150, 100)), 0.7071, (-1000, 100))
    r2 = H.math_node(nt, 'MULTIPLY', H.math_node(nt, 'SUBTRACT', fu, fv, (-1150, -100)), 0.7071, (-1000, -100))
    # choose long axis by parity
    a = H.mix_rgb(nt, par, (0, 0, 0, 1), (1, 1, 1, 1), 'MIX', (-900, 300))
    sel = H.nd(nt, "ShaderNodeSeparateColor", (-750, 300))
    H.lk(nt, a, sel.inputs[0])
    p = sel.outputs[0]
    long_ = H.math_node(nt, 'ADD', H.math_node(nt, 'MULTIPLY', r1, H.math_node(nt, 'SUBTRACT', 1.0, p, (-750, 150)),
                                               (-600, 150)),
                        H.math_node(nt, 'MULTIPLY', r2, p, (-600, 0)), (-450, 100))
    short_ = H.math_node(nt, 'ADD', H.math_node(nt, 'MULTIPLY', r2, H.math_node(nt, 'SUBTRACT', 1.0, p, (-750, -250)),
                                                (-600, -250)),
                         H.math_node(nt, 'MULTIPLY', r1, p, (-600, -400)), (-450, -300))
    e = H.math_node(nt, 'ADD', H.math_node(nt, 'POWER', H.math_node(nt, 'DIVIDE', long_, 0.30, (-300, 100)), 2.0,
                                           (-150, 100)),
                    H.math_node(nt, 'POWER', H.math_node(nt, 'DIVIDE', short_, 0.075, (-300, -300)), 2.0,
                                (-150, -300)), (0, -100))
    lug = H.map_range(nt, e, 1.0, 0.55, 0.0, 1.0, (150, -100), interp='SMOOTHSTEP')
    n = H.noise(nt, co, 4.0, 6, 0.6, (-600, 700))
    scuff = H.map_range(nt, n.outputs['Fac'], 0.4, 0.7, 0.0, 1.0, (-400, 700))
    # dirt in the valleys, polish on lug tops
    col = H.mix_rgb(nt, H.math_node(nt, 'MULTIPLY', H.math_node(nt, 'SUBTRACT', 1.0, lug, (300, 300)), scuff,
                                    (450, 300)),
                    (0.70, 0.70, 0.71, 1), (0.16, 0.14, 0.11, 1), 'MIX', (600, 400))
    H.lk(nt, col, b.inputs['Base Color'])
    rough = H.math_node(nt, 'ADD', H.math_node(nt, 'MULTIPLY', lug, -0.12, (450, 0)),
                        H.math_node(nt, 'MULTIPLY', scuff, 0.35, (450, -150)), (600, -50))
    H.lk(nt, H.math_node(nt, 'ADD', rough, 0.38, (750, -50), clamp=True), b.inputs['Roughness'])
    H.lk(nt, H.bump(nt, lug, 0.0016, 1.0, loc=(600, -300)), b.inputs['Normal'])
    return m


def mat_leather():
    """Sports-seat leather: charcoal bolsters, neutral grey quilted centre insert (clashes with no club), contrast stitching, grain bump."""
    m = H.new_material("MAT_Dugout_Leather", roughness=0.48, specular=0.45, coat=0.08, coat_roughness=0.3,
                       sheen=0.15)
    nt = m.node_tree
    b = H.bsdf_of(m)
    co = H.texcoord(nt, 'Object')
    sep = H.nd(nt, "ShaderNodeSeparateXYZ", (-1800, 0))
    H.lk(nt, co, sep.inputs[0])
    ax = H.math_node(nt, 'ABSOLUTE', sep.outputs['X'], None, (-1600, 200))
    insert = H.math_node(nt, 'LESS_THAN', ax, 0.155, (-1400, 200))
    # quilting channels across the insert (along local Y+Z arc length approx by Y+Z)
    t = H.math_node(nt, 'ADD', sep.outputs['Y'], sep.outputs['Z'], (-1600, -100))
    ch = H.math_node(nt, 'FRACT', H.math_node(nt, 'DIVIDE', t, 0.06, (-1450, -100)), None, (-1300, -100))
    groove = H.map_range(nt, H.math_node(nt, 'ABSOLUTE', H.math_node(nt, 'SUBTRACT', ch, 0.5, (-1150, -100)), None,
                                         (-1000, -100)), 0.40, 0.5, 0.0, 1.0, (-850, -100), interp='SMOOTHSTEP')
    groove = H.math_node(nt, 'MULTIPLY', groove, insert, (-700, -100))
    # stitch lines: either side of the insert seam and along channel grooves
    seam_d = H.math_node(nt, 'ABSOLUTE', H.math_node(nt, 'SUBTRACT', ax, 0.165, (-1400, -400)), None, (-1250, -400))
    srow = H.math_node(nt, 'LESS_THAN', H.math_node(nt, 'ABSOLUTE', H.math_node(nt, 'SUBTRACT', seam_d, 0.007,
                                                                                (-1100, -400)), None, (-950, -400)),
                       0.0012, (-800, -400))
    dash = H.math_node(nt, 'GREATER_THAN', H.math_node(nt, 'SINE', H.math_node(nt, 'MULTIPLY', t, 2 * math.pi / 0.006,
                                                                               (-1100, -600)), None, (-950, -600)),
                       0.2, (-800, -600))
    stitch = H.math_node(nt, 'MULTIPLY', srow, dash, (-650, -500))
    seam_groove = H.map_range(nt, seam_d, 0.0, 0.004, 1.0, 0.0, (-650, -350), interp='SMOOTHSTEP')
    base = H.mix_rgb(nt, insert, (0.022, 0.022, 0.024, 1), (0.046, 0.048, 0.053, 1), 'MIX', (-500, 300))
    base = H.mix_rgb(nt, stitch, base, (0.55, 0.53, 0.50, 1), 'MIX', (-300, 300))
    # wear: lighter, glossier patches on bolster tops (entry/exit rub)
    n = H.noise(nt, co, 9.0, 5, 0.6, (-900, 700))
    rub = H.math_node(nt, 'MULTIPLY', H.map_range(nt, n.outputs['Fac'], 0.55, 0.72, 0.0, 1.0, (-700, 700)),
                      H.math_node(nt, 'SUBTRACT', 1.0, insert, (-700, 850)), (-500, 750))
    base = H.mix_rgb(nt, H.math_node(nt, 'MULTIPLY', rub, 0.5, (-350, 750)), base, (0.07, 0.068, 0.065, 1), 'MIX',
                     (-150, 300))
    H.lk(nt, base, b.inputs['Base Color'])
    rr = H.math_node(nt, 'ADD', H.math_node(nt, 'MULTIPLY', rub, -0.15, (-350, 500)), 0.50, (-200, 500))
    rr = H.math_node(nt, 'ADD', rr, H.math_node(nt, 'MULTIPLY', groove, 0.12, (-350, 400)), (-100, 450))
    H.lk(nt, rr, b.inputs['Roughness'])
    vor = H.nd(nt, "ShaderNodeTexVoronoi", (-1000, -900))
    vor.inputs['Scale'].default_value = 700
    H.lk(nt, co, vor.inputs['Vector'])
    grain = H.math_node(nt, 'MULTIPLY', vor.outputs['Distance'], 0.08, (-800, -900))
    h = H.math_node(nt, 'SUBTRACT', grain, H.math_node(nt, 'MULTIPLY', groove, 0.9, (-650, -800)), (-500, -850))
    h = H.math_node(nt, 'SUBTRACT', h, H.math_node(nt, 'MULTIPLY', seam_groove, 1.0, (-650, -950)), (-400, -900))
    h = H.math_node(nt, 'ADD', h, H.math_node(nt, 'MULTIPLY', stitch, 0.25, (-500, -1050)), (-300, -950))
    H.lk(nt, H.bump(nt, h, 0.0025, 1.0, loc=(-100, -900)), b.inputs['Normal'])
    return m


def mat_concrete():
    m = H.new_material("MAT_Concrete", base_color=(0.30, 0.29, 0.27, 1), roughness=0.85)
    nt = m.node_tree
    b = H.bsdf_of(m)
    co = H.texcoord(nt, 'Object')
    n1 = H.noise(nt, co, 2.0, 8, 0.65, (-800, 200))
    n2 = H.noise(nt, co, 90.0, 4, 0.6, (-800, -200))
    c = H.mix_rgb(nt, H.map_range(nt, n1.outputs['Fac'], 0.3, 0.7, 0.0, 1.0, (-600, 200)),
                  (0.22, 0.215, 0.20, 1), (0.36, 0.35, 0.33, 1), 'MIX', (-400, 200))
    H.lk(nt, c, b.inputs['Base Color'])
    H.lk(nt, H.bump(nt, n2.outputs['Fac'], 0.002, 0.5, loc=(-300, -200)), b.inputs['Normal'])
    return m


def mat_carbon():
    """Carbon-fibre tube: 2x2 twill weave from tube UVs (u around, v along), deep clear coat."""
    m = H.new_material("MAT_Cam_CarbonFibre", base_color=(0.018, 0.018, 0.020, 1), roughness=0.35, coat=1.0,
                       coat_roughness=0.06, specular=0.5)
    nt = m.node_tree
    b = H.bsdf_of(m)
    uv = H.nd(nt, "ShaderNodeUVMap", (-1400, 0))
    sep = H.nd(nt, "ShaderNodeSeparateXYZ", (-1200, 0))
    H.lk(nt, uv.outputs[0], sep.inputs[0])
    u = H.math_node(nt, 'MULTIPLY', sep.outputs['X'], 280.0, (-1000, 100))   # u = metres around the tube
    v = H.math_node(nt, 'MULTIPLY', sep.outputs['Y'], 160.0, (-1000, -100))
    tw = H.math_node(nt, 'MODULO', H.math_node(nt, 'FLOOR', H.math_node(nt, 'DIVIDE', H.math_node(
        nt, 'ADD', u, v, (-850, 0)), 2.0, (-700, 0)), None, (-550, 0)), 2.0, (-400, 0))
    col = H.mix_rgb(nt, tw, (0.014, 0.014, 0.016, 1), (0.040, 0.040, 0.044, 1), 'MIX', (-250, 200))
    H.lk(nt, col, b.inputs['Base Color'])
    H.lk(nt, H.map_range(nt, tw, 0, 1, 0.28, 0.42, (-250, 0)), b.inputs['Roughness'])
    try:
        b.inputs['Anisotropic'].default_value = 0.6
    except KeyError:
        pass
    n = H.noise(nt, H.texcoord(nt, 'Object'), 40, 3, 0.5, (-600, -400))
    H.lk(nt, H.bump(nt, n.outputs['Fac'], 0.0001, 0.3, loc=(-200, -400)), b.inputs['Coat Normal'])
    return m


def mat_cam_body():
    return H.layered_metal("MAT_Cam_BodyPaint", (0.055, 0.057, 0.060), 0.45, rough_var=0.08, scratch=0.7, grime=0.4,
                           metallic=0.0)


def mat_lens_paint():
    return H.layered_metal("MAT_Cam_LensPaint", (0.58, 0.58, 0.56), 0.40, rough_var=0.07, scratch=0.5, grime=0.5,
                           metallic=0.0)


def mat_black_anod():
    return H.layered_metal("MAT_Cam_BlackAnodized", (0.03, 0.031, 0.033), 0.34, rough_var=0.06, scratch=0.6,
                           grime=0.3, metallic=1.0)


def mat_alu():
    return H.layered_metal("MAT_Alu_Brushed", (0.82, 0.82, 0.83), 0.30, rough_var=0.06, scratch=0.9, grime=0.4,
                           metallic=1.0, dirt_height=(0.0, 0.08))


def mat_glass_coated():
    return H.new_material("MAT_Cam_LensGlass", base_color=(0.15, 0.17, 0.2, 1), metallic=0.0, roughness=0.02,
                          specular=0.8, coat=1.0, coat_roughness=0.0)


def mat_screen():
    m = H.new_material("MAT_Cam_Screen", base_color=(0.01, 0.012, 0.012, 1), roughness=0.08,
                       emission_color=(0.10, 0.30, 0.10, 1), emission_strength=0.8)
    return m


def mat_tally():
    return H.new_material("MAT_Cam_Tally", base_color=(0.5, 0.02, 0.02, 1), roughness=0.15,
                          emission_color=(1.0, 0.04, 0.02, 1), emission_strength=6.0)


MAT_FACTORY = {
    "MAT_Goal_PowderCoat": mat_powdercoat_white, "MAT_Goal_GalvSteel": mat_galv_steel,
    "MAT_Goal_SocketCollar": mat_collar, "MAT_SteelWire": mat_wire, "MAT_Goal_AnchorPaint": mat_anchor,
    "MAT_BlackNylon": mat_black_nylon, "MAT_Rubber": mat_rubber, "MAT_Flag_Fiberglass": mat_fiberglass_pole,
    "MAT_Brass": mat_brass, "MAT_SpringSteel": mat_spring_steel, "MAT_Flag_Fabric": mat_flag_fabric,
    "MAT_Dugout_AnodizedRib": mat_anodized_dark, "MAT_Dugout_Polycarb": mat_polycarb,
    "MAT_Dugout_DiamondPlate": mat_diamond_plate, "MAT_Dugout_Leather": mat_leather, "MAT_Concrete": mat_concrete,
    "MAT_Cam_CarbonFibre": mat_carbon, "MAT_Cam_BodyPaint": mat_cam_body, "MAT_Cam_LensPaint": mat_lens_paint,
    "MAT_Cam_BlackAnodized": mat_black_anod, "MAT_Alu_Brushed": mat_alu, "MAT_Cam_LensGlass": mat_glass_coated,
    "MAT_Cam_Screen": mat_screen, "MAT_Cam_Tally": mat_tally,
}


def part(obj, key, Q, bevel=None, smooth=True, wn=True):
    obj.data.materials.append(M(key, Q))
    if bevel and Q["high"]:
        H.add_bevel(obj, bevel, Q["bev"])
    elif bevel and bevel >= 0.004:
        H.add_bevel(obj, bevel, 1)
    if smooth:
        H.shade_smooth(obj)
    if wn and bevel:
        H.add_weighted_normal(obj)
    return obj


# ================================================================================================================
# 1. GOAL FRAME
# ================================================================================================================
"""
Connection map — GoalFrame_Pro (Blender: X across, +Y back from the goal line, Z up; base at Z=0):
  Frame_Main (oval 100 x 120 mm sweep, mitred corners)   centre line x=+-3.71, crossbar z=2.49
      inner opening: X[-3.66,+3.66] (7.32 m), Z[0,2.44] (2.44 m)
  Weld_Bead_L/R  <-> Frame_Main corner mitre loop          bead r=4 mm centred 1 mm outside the tube wall: 3 mm overlap
  NetChannel     <-> Frame_Main rear face (y=+0.060)       channel y[+0.052,+0.076]: 6-8 mm into the oval wall
  NetHook_*      <-> NetChannel rear face (y=+0.076)       hooks start at y=+0.070: 6 mm overlap
  SocketCollar_* <-> Frame_Main post base                  collar oval 130x150 encloses the post Z[0,0.075]
  SocketFlange_* <-> ground (z=0) / collar                 flange Z[0,0.012]; collar overlaps 12 mm
  Stanchion_L/R  <-> Frame_Main post/corner rear           starts at (x,0.03,2.40): inside the post (y<=0.06) 30 mm
  Stanchion foot <-> GroundBar & AnchorBar                 stanchion ends at z=0.025 inside both (r=25/30 mm)
  GroundBar_L/R  <-> SocketCollar (y=0) & AnchorBar (y=2.2) spans y[-0.02,2.22]
  AnchorBar      <-> GroundBar ends & stanchion feet       box y[2.155,2.245] z[0,0.06]
  AnchorWeight_* <-> AnchorBar top (z=0.06)                weights z[0.055,0.105]: 5 mm overlap
  Brace_Low_L/R  <-> Stanchion (theta=45deg) & GroundBar   end points inside both tubes
  Brace_Top_L/R  <-> Frame_Main post (y<0.06) & Stanchion top run
  Wire_Top / Wire_Back <-> Stanchions                      wire ends inside stanchion tubes (r=24 mm) by 15 mm
  Turnbuckle_*   <-> wires                                 coaxial sleeves
"""

GOAL_X = 3.66 + 0.05      # post centre line
BAR_Z = 2.44 + 0.05       # crossbar centre line


def stanchion_path(x, n):
    pts = [(x, 0.03, 2.40), (x, 0.85, 2.40)]
    for i in range(1, n + 1):
        th = math.pi / 2 * (1 - i / n)
        pts.append((x, 0.85 + 1.35 * math.cos(th), 0.95 + 1.45 * math.sin(th)))
    pts.append((x, 2.20, 0.025))
    return pts


def build_goal(Q, col):
    parts = []
    seg = Q["seg"]
    frame_path = [(-GOAL_X, 0, 0.0), (-GOAL_X, 0, BAR_Z), (GOAL_X, 0, BAR_Z), (GOAL_X, 0, 0.0)]
    if True:   # extra rings along the straights: clean bevel normals (high) and chunkable UV strips (low)
        fp = []
        for a, b in zip(frame_path[:-1], frame_path[1:]):
            for t in np.linspace(0, 1, 6)[:-1]:
                fp.append(tuple(np.array(a) + (np.array(b) - np.array(a)) * t))
        fp.append(frame_path[-1])
        frame_path = fp
    main = H.sweep("Goal_Frame_Main", frame_path, H.ellipse_profile(0.05, 0.06, max(seg, 24)), col=col,
                   side=(0, 1, 0))
    parts.append(part(main, "MAT_Goal_PowderCoat", Q, bevel=0.006))
    # weld beads around both mitre loops
    for sx, nm in ((-1, "L"), (1, "R")):
        c = Vector((sx * GOAL_X, 0, BAR_Z))
        loop = []
        for i in range(seg):
            a = 2 * math.pi * i / seg
            ca, sa = math.cos(a), math.sin(a)
            # mitre ring: a along (sx,0,1)/sqrt2 scaled by sqrt2, b along Y
            p = c + Vector((sx, 0, 1)) * (0.051 * ca) + Vector((0, 1, 0)) * (0.061 * sa)
            loop.append(tuple(p))
        bead = H.sweep(f"Goal_Weld_Bead_{nm}", loop, H.ellipse_profile(0.004, 0.004, 6 if not Q["high"] else 10),
                       col=col, closed_path=True, cap=False)
        parts.append(part(bead, "MAT_Goal_PowderCoat", Q))
    # rear net channel
    ch_path = [(-GOAL_X, 0.064, 0.02), (-GOAL_X, 0.064, BAR_Z), (GOAL_X, 0.064, BAR_Z), (GOAL_X, 0.064, 0.02)]
    chn = H.sweep("Goal_NetChannel", H.densify(ch_path, 0.5), H.rounded_rect_profile(0.013, 0.012, 0.003, 2 if Q["high"] else 1),
                  col=col, side=(0, 1, 0))
    parts.append(part(chn, "MAT_Goal_PowderCoat", Q, bevel=0.0015))
    # net hooks (J) along the channel
    hooks = []
    hk_seg = 8 if Q["high"] else 4
    positions = [(-GOAL_X, z) for z in np.arange(0.25, 2.40, 0.33)] + [(GOAL_X, z) for z in np.arange(0.25, 2.40, 0.33)]
    xs = [(x, BAR_Z) for x in np.arange(-3.4, 3.41, 0.34)]
    for i, (x, z) in enumerate(positions + xs):
        on_bar = abs(z - BAR_Z) < 1e-6
        if on_bar:
            pts = [(x, 0.070, z + 0.0), (x, 0.092, z + 0.0), (x, 0.100, z + 0.012), (x, 0.094, z + 0.022)]
        else:
            pts = [(x, 0.070, z), (x, 0.092, z), (x, 0.100, z + 0.012), (x, 0.094, z + 0.022)]
        h = H.sweep(f"Goal_NetHook_{i:02d}", pts, H.ellipse_profile(0.0035, 0.0035, hk_seg), col=col)
        hooks.append(h)
    hk = H.join(hooks, "Goal_NetHooks")
    parts.append(part(hk, "MAT_BlackNylon", Q))
    # ground socket collars + flanges + bolts
    for sx, nm in ((-1, "L"), (1, "R")):
        x = sx * GOAL_X
        cprof = H.ellipse_profile(0.065, 0.075, seg)
        col_o = H.sweep(f"Goal_SocketCollar_{nm}", [(x, 0, 0.0), (x, 0, 0.075)], cprof, col=col, side=(0, 1, 0))
        parts.append(part(col_o, "MAT_Goal_SocketCollar", Q, bevel=0.004))
        fl = H.sweep(f"Goal_SocketFlange_{nm}", [(x, 0, 0.0), (x, 0, 0.012)], H.ellipse_profile(0.11, 0.12, seg),
                     col=col, side=(0, 1, 0))
        parts.append(part(fl, "MAT_Goal_SocketCollar", Q, bevel=0.003))
        for k, (dx, dy) in enumerate(((0.088, 0), (-0.088, 0), (0, 0.098), (0, -0.098))):
            bolt = H.cylinder_z(f"Goal_FlangeBolt_{nm}{k}", (x + dx, dy), 0.008, 0.019, 0.009, segs=6, col=col)
            parts.append(part(bolt, "MAT_Goal_SocketCollar", Q, bevel=0.0012))
    # D-stanchions, ground bars, braces
    for sx, nm in ((-1, "L"), (1, "R")):
        x = sx * GOAL_X
        sp = stanchion_path(x, Q["curve"] // 2)
        st = H.sweep(f"Goal_Stanchion_{nm}", sp, H.ellipse_profile(0.024, 0.024, Q["seg_s"] + 4), col=col)
        parts.append(part(st, "MAT_Goal_GalvSteel", Q))
        gb = H.tube(f"Goal_GroundBar_{nm}", (x, -0.02, 0.025), (x, 2.22, 0.025), 0.025, Q["seg_s"] + 4, col=col)
        parts.append(part(gb, "MAT_Goal_GalvSteel", Q))
        th = math.radians(45)
        p_st = (x, 0.85 + 1.35 * math.cos(th), 0.95 + 1.45 * math.sin(th))
        br = H.tube(f"Goal_Brace_Low_{nm}", p_st, (x, 0.95, 0.03), 0.018, Q["seg_s"], col=col)
        parts.append(part(br, "MAT_Goal_GalvSteel", Q))
        bt = H.tube(f"Goal_Brace_Top_{nm}", (x, 0.035, 1.80), (x, 0.60, 2.39), 0.016, Q["seg_s"], col=col)
        parts.append(part(bt, "MAT_Goal_GalvSteel", Q))
    # weighted anchor bar + weights
    ab = H.sweep("Goal_AnchorBar", H.densify([(-GOAL_X - 0.05, 2.20, 0.03), (GOAL_X + 0.05, 2.20, 0.03)], 0.5),
                 H.rounded_rect_profile(0.045, 0.03, 0.004, 1), col=col, side=(0, 0, 1))
    parts.append(part(ab, "MAT_Goal_AnchorPaint", Q, bevel=0.006))
    for k, x in enumerate((-2.2, 0.0, 2.2)):
        w = H.box(f"Goal_AnchorWeight_{k}", (x, 2.20, 0.08), (0.16, 0.055, 0.025), col=col)
        parts.append(part(w, "MAT_Rubber", Q, bevel=0.008))
    # tension wires + turnbuckles
    wseg = 8 if Q["high"] else 5
    for nm, y, z in (("Top", 0.85, 2.40), ("Back", 2.20, 0.95)):
        wobj = H.tube(f"Goal_Wire_{nm}", (-GOAL_X + 0.009, y, z), (GOAL_X - 0.009, y, z), 0.003, wseg, col=col)
        wobj.data.materials.append(M("MAT_SteelWire", Q))
        H.shade_smooth(wobj)
        parts.append(wobj)
        for sx in (-1, 1):
            x0 = sx * (GOAL_X - 0.20)
            tb = H.tube(f"Goal_Turnbuckle_{nm}_{sx:+d}", (x0 - 0.05, y, z), (x0 + 0.05, y, z), 0.007, wseg + 2, col=col)
            parts.append(part(tb, "MAT_SteelWire", Q))
    return parts


def goal_net(col):
    """Render-only net (not exported): top, back and side panels with a procedural knotted mesh mask."""
    mat = H.new_material("MAT_Goal_Net", base_color=(0.80, 0.80, 0.78, 1), roughness=0.7, sheen=0.5)
    nt = mat.node_tree
    b = H.bsdf_of(mat)
    uv = H.nd(nt, "ShaderNodeUVMap", (-1200, 0))
    sep = H.nd(nt, "ShaderNodeSeparateXYZ", (-1000, 0))
    H.lk(nt, uv.outputs[0], sep.inputs[0])
    cell = 0.12
    # diamond mesh: rotate 45 deg
    a = H.math_node(nt, 'DIVIDE', H.math_node(nt, 'ADD', sep.outputs['X'], sep.outputs['Y'], (-850, 100)), cell, (-700, 100))
    c = H.math_node(nt, 'DIVIDE', H.math_node(nt, 'SUBTRACT', sep.outputs['X'], sep.outputs['Y'], (-850, -100)), cell, (-700, -100))

    def line(v, loc):
        f = H.math_node(nt, 'ABSOLUTE', H.math_node(nt, 'SUBTRACT', H.math_node(nt, 'FRACT', v, None, loc), 0.5,
                                                    (loc[0] + 150, loc[1])), None, (loc[0] + 300, loc[1]))
        return H.math_node(nt, 'GREATER_THAN', f, 0.5 - 0.024, (loc[0] + 450, loc[1]))
    mask = H.math_node(nt, 'MAXIMUM', line(a, (-550, 100)), line(c, (-550, -100)), (0, 0))
    tr = H.nd(nt, "ShaderNodeBsdfTransparent", (0, -300))
    mix = H.nd(nt, "ShaderNodeMixShader", (300, 0))
    out = next(n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL')
    H.lk(nt, mask, mix.inputs[0])
    H.lk(nt, tr.outputs[0], mix.inputs[1])
    H.lk(nt, b.outputs[0], mix.inputs[2])
    H.lk(nt, mix.outputs[0], out.inputs['Surface'])
    objs = []
    # back panel: follows the stanchion curve (top run + arc + vertical), across X, with a little sag
    prof = [(p[1] + 0.03, p[2] - 0.02) for p in stanchion_path(0, 24)]
    prof[0] = (0.07, 2.47)
    arc = [0.0]
    for i in range(1, len(prof)):
        arc.append(arc[-1] + math.dist(prof[i], prof[i - 1]))
    nx = 60
    xs = np.linspace(-GOAL_X, GOAL_X, nx)
    V, UV = [], []
    for j, (y, z) in enumerate(prof):
        for x in xs:
            sag = 0.05 * math.sin(math.pi * (x + GOAL_X) / (2 * GOAL_X)) * math.sin(math.pi * min(1, arc[j] / arc[-1]))
            V.append((x, y + sag * 0.6, z - sag))
            UV.append((x, arc[j]))
    F = []
    for j in range(len(prof) - 1):
        for i in range(nx - 1):
            a0 = j * nx + i
            F.append((a0, a0 + 1, a0 + nx + 1, a0 + nx))
    uvs = np.array(UV)[np.array(F).ravel()]
    o = H.mesh_from_arrays("Net_Back", np.array(V), np.array(F), col=col, uvs=uvs)
    o.data.materials.append(mat)
    objs.append(o)
    # side panels: fill between post (y~0.07) and stanchion profile
    for sx in (-1, 1):
        x = sx * (GOAL_X - 0.01)
        F = []
        # sides are bounded below by the ground: re-param vertically
        V, UV = [], []
        nz = 30
        for j, (y, z) in enumerate(prof):
            for i in range(nz):
                zz = 0.01 + (z - 0.01) * i / (nz - 1)
                V.append((x, y, zz))
                UV.append((y, zz))
        for j in range(len(prof) - 1):
            for i in range(nz - 1):
                a0 = j * nz + i
                F.append((a0, a0 + nz, a0 + nz + 1, a0 + 1))
        uvs = np.array(UV)[np.array(F).ravel()]
        o = H.mesh_from_arrays(f"Net_Side_{sx:+d}", np.array(V), np.array(F), col=col, uvs=uvs)
        o.data.materials.append(mat)
        objs.append(o)
    return objs


# ================================================================================================================
# 2. CORNER FLAG
# ================================================================================================================
"""
Connection map — CornerFlag_Pro (pole axis at x=y=0, ground z=0):
  Flag_GroundSocket (z[-0.05,0.008]) <-> ground                 flush steel cup, 8 mm proud
  Flag_RubberBase   (z[0.0,0.12])    <-> GroundSocket (overlap 8 mm), pole (encloses pole root)
  Flag_Spring       (z[0.10,0.24])   <-> RubberBase top (20 mm overlap), coil r=19 mm wire 3 mm around pole r=12.5 mm
                                         (coil inner radius 16 mm: 3.5 mm air gap to pole, joined through base + cap)
  Flag_SpringCap    (z[0.225,0.255]) <-> spring top (15 mm overlap) & pole (encloses)
  Flag_Pole         (z[0.0,1.55])    bends +X by 30 mm at the tip (flex); tip cap z[1.53,1.56]
  Flag_Pennant      pole-side edge at r=12 mm from the pole axis (wraps 1 mm into the pole), z[1.10,1.52]
  Flag_Grommet_T/B  <-> pennant pole edge (rings pierce the cloth), Flag_Tie_T/B rings encircle the pole
"""

POLE_H = 1.55


def pole_x(z):
    return 0.030 * (z / POLE_H) ** 2


def build_flag(Q, col):
    parts = []
    seg = 16 if Q["high"] else 10
    sk = H.cylinder_z("Flag_GroundSocket", (0, 0), -0.05, 0.008, 0.032, segs=seg * 2, col=col)
    parts.append(part(sk, "MAT_Goal_SocketCollar", Q, bevel=0.003))
    rb = H.cylinder_z("Flag_RubberBase", (0, 0), 0.0, 0.12, 0.040, segs=seg * 2, col=col, r_top=0.024)
    parts.append(part(rb, "MAT_Rubber", Q, bevel=0.005))
    # spring coil
    turns = 9
    n = turns * (16 if Q["high"] else 8)
    sp = [(0.0185 * math.cos(2 * math.pi * turns * i / n), 0.0185 * math.sin(2 * math.pi * turns * i / n),
           0.10 + 0.14 * i / n) for i in range(n + 1)]
    spring = H.sweep("Flag_Spring", sp, H.ellipse_profile(0.0028, 0.0028, 8 if Q["high"] else 4), col=col)
    parts.append(part(spring, "MAT_SpringSteel", Q))
    cap = H.cylinder_z("Flag_SpringCap", (0, 0), 0.225, 0.255, 0.022, segs=seg * 2, col=col)
    parts.append(part(cap, "MAT_SpringSteel", Q, bevel=0.003))
    # pole: bent fibreglass sweep
    nz = 24 if Q["high"] else 12
    pp = [(pole_x(z), 0, z) for z in np.linspace(0.0, POLE_H - 0.01, nz)]
    pole = H.sweep("Flag_Pole", pp, H.ellipse_profile(0.0125, 0.0125, seg), col=col, uv_scale=1.0)
    parts.append(part(pole, "MAT_Flag_Fiberglass", Q))
    tip = H.cylinder_z("Flag_PoleTip", (pole_x(POLE_H), 0), POLE_H - 0.02, POLE_H + 0.01, 0.0135, segs=seg, col=col,
                       r_top=0.009)
    parts.append(part(tip, "MAT_Rubber", Q, bevel=0.003))
    # pennant: wind-billowed cloth, W x H, pole edge at the pole surface
    W, Hh = 0.45, 0.42
    z0 = 1.10
    nu, nv = (36, 32) if Q["high"] else (16, 14)
    V, UV = [], []
    for j in range(nv + 1):
        v = Hh * j / nv
        for i in range(nu + 1):
            u = W * i / nu
            t = u / W
            z = z0 + v
            px = pole_x(z) + 0.011 + u * 0.97
            billow = 0.055 * t ** 1.2 * math.sin(math.pi * 1.25 * t + 0.6) + 0.02 * t * math.sin(6.0 * v + 3 * t)
            fold = 0.009 * t * math.sin(2 * math.pi * (u * 0.82 + v * 0.55) / 0.11)
            droop = -0.06 * t ** 2 * (1 - v / Hh) - 0.02 * t ** 2
            y = billow + fold
            V.append((px - 0.02 * t * abs(billow), y, z + droop))
            UV.append((u, v))
    F = []
    for j in range(nv):
        for i in range(nu):
            a0 = j * (nu + 1) + i
            F.append((a0, a0 + 1, a0 + nu + 2, a0 + nu + 1))
    uvs = np.array(UV)[np.array(F).ravel()]
    pen = H.mesh_from_arrays("Flag_Pennant", np.array(V), np.array(F), col=col, uvs=uvs)
    sol = pen.modifiers.new("Solidify", 'SOLIDIFY')
    sol.thickness = 0.0016
    sol.offset = 0.0
    pen.data.materials.append(M("MAT_Flag_Fabric", Q))
    H.shade_smooth(pen)
    parts.append(pen)
    # grommets (pierce the cloth near the pole edge) + ties around the pole
    for nm, zz in (("T", z0 + Hh - 0.02), ("B", z0 + 0.02)):
        cx = pole_x(zz) + 0.011 + 0.016
        ring = [(cx + 0.0065 * math.cos(a), 0.0, zz + 0.0065 * math.sin(a))
                for a in np.linspace(0, 2 * math.pi, 12 if Q["high"] else 8, endpoint=False)]
        g = H.sweep(f"Flag_Grommet_{nm}", ring, H.ellipse_profile(0.0022, 0.0022, 8 if Q["high"] else 4), col=col,
                    closed_path=True, cap=False)
        parts.append(part(g, "MAT_Brass", Q))
        # tie: loop through the grommet around the pole
        tie = [(pole_x(zz) + 0.0145 * math.cos(a), 0.0145 * math.sin(a), zz) for a in
               np.linspace(0, 2 * math.pi, 14 if Q["high"] else 8, endpoint=False)]
        t_o = H.sweep(f"Flag_Tie_{nm}", tie, H.ellipse_profile(0.0018, 0.0018, 6 if Q["high"] else 4), col=col,
                      closed_path=True, cap=False)
        parts.append(part(t_o, "MAT_BlackNylon", Q))
        link = H.tube(f"Flag_TieLink_{nm}", (pole_x(zz) + 0.012, 0, zz), (cx - 0.004, 0, zz), 0.0018,
                      6 if Q["high"] else 4, col=col)
        parts.append(part(link, "MAT_BlackNylon", Q))
    return parts


# ================================================================================================================
# 3. TECHNICAL DUGOUT
# ================================================================================================================
"""
Connection map — Dugout_Pro (6.0 m along X, opens towards -Y (pitch), back at +Y, ground z=0):
  Dugout_Deck (diamond plate box X[-3.0,3.0] Y[-0.35,1.50] Z[0,0.12])      <-> ground
  Dugout_Rib_k (7 C-ribs, 90 x 50 mm rounded box section, x=-2.97..+2.97)  feet at z=0.0 inside the deck (120 mm)
  Dugout_Roof (polycarb 8 mm, follows rib outer face; inner face 4 mm *into* the ribs)
  Dugout_Side_L/R (polycarb 10 mm at |x| in [2.990,3.000]) <-> end ribs |x| in [2.945,2.995]: 5 mm overlap
  Dugout_SideFrame_L/R (front edge alu beam tip->deck)   <-> side panel edge + deck top (10 mm into deck)
  Dugout_Rail (seat beam, y=1.00 z[0.27,0.33]) <-> Dugout_RailFoot_k (z[0.10,0.30]) <-> deck top (20 mm overlap)
  Dugout_SeatPost_k (z[0.30,0.42]) <-> rail top (30 mm overlap) & seat shell underside (z~0.40)
  Dugout_Seat_k (8 bucket seats, pitch 0.75 m, x=-2.625..+2.625)
"""

def dugout_profile(n):
    def bez(p0, p1, p2, p3, t):
        return tuple((1 - t) ** 3 * a + 3 * (1 - t) ** 2 * t * b + 3 * (1 - t) * t ** 2 * c + t ** 3 * d
                     for a, b, c, d in zip(p0, p1, p2, p3))
    pts = [bez((1.45, 0.0), (1.45, 1.9), (1.25, 2.36), (0.45, 2.38), i / n) for i in range(n)]
    pts += [bez((0.45, 2.38), (-0.05, 2.39), (-0.33, 2.28), (-0.46, 2.06), i / (n // 2)) for i in range(n // 2 + 1)]
    return pts   # (y, z)


def offset_profile(prof, d):
    out = []
    for i, (y, z) in enumerate(prof):
        a = prof[max(0, i - 1)]
        b = prof[min(len(prof) - 1, i + 1)]
        ty, tz = b[0] - a[0], b[1] - a[1]
        L = math.hypot(ty, tz)
        ny, nz = tz / L, -ty / L          # right-hand normal; outward for this CCW-from-back profile
        if (y + ny * 0.1 - 0.5) ** 2 + (z + nz * 0.1 - 1.2) ** 2 < (y - 0.5) ** 2 + (z - 1.2) ** 2:
            ny, nz = -ny, -nz
        out.append((y + ny * d, z + nz * d))
    return out


def seat_mesh(name, Q, col, loc):
    """Bucket seat: grid surface along a side profile (pan -> curved back) with bolsters, solidified."""
    prof = []
    m = 14 if Q["high"] else 8
    for i in range(m + 1):
        t = i / m
        if t < 0.42:   # seat pan, front (y=-0.26) to back (y=0.10), slight rise at the front lip
            s = t / 0.42
            prof.append((-0.26 + 0.36 * s, 0.035 * (1 - s) ** 2 + 0.0))
        else:          # curved transition into the reclined back
            s = (t - 0.42) / 0.58
            ang = math.radians(8 + 92 * min(1, s * 1.6))
            r = 0.09
            if s < 0.35:
                a = s / 0.35 * math.pi / 2 * 0.9
                prof.append((0.10 + r * math.sin(a), r - r * math.cos(a)))
            else:
                k = (s - 0.35) / 0.65
                prof.append((0.10 + r * math.sin(math.pi / 2 * 0.9) + 0.10 * k, r + 0.58 * k))
    xs_h = [-0.265, -0.25, -0.225, -0.19, -0.165, -0.15, -0.08, 0.0, 0.08, 0.15, 0.165, 0.19, 0.225, 0.25, 0.265]
    xs_l = [-0.265, -0.225, -0.165, -0.15, 0.0, 0.15, 0.165, 0.225, 0.265]
    xs = xs_h if Q["high"] else xs_l

    def bolster(x, t):
        ax = abs(x)
        if ax < 0.15:
            return 0.0
        k = min(1.0, (ax - 0.15) / 0.06)
        return 0.075 * math.sin(k * math.pi * 0.85) * (0.6 + 0.4 * t)
    V, F, UV = [], [], []
    nx = len(xs)
    for j, (py, pz) in enumerate(prof):
        a = prof[max(0, j - 1)]
        b = prof[min(len(prof) - 1, j + 1)]
        ty, tz = b[0] - a[0], b[1] - a[1]
        L = math.hypot(ty, tz)
        ny, nz = -tz / L, ty / L   # up/forward normal (towards the occupant)
        t = j / m
        for x in xs:
            h = bolster(x, t)
            V.append((x, py + ny * h, pz + nz * h))
            UV.append((x, t))
    for j in range(len(prof) - 1):
        for i in range(nx - 1):
            a0 = j * nx + i
            F.append((a0, a0 + nx, a0 + nx + 1, a0 + 1))
    uvs = np.array(UV)[np.array(F).ravel()]
    o = H.mesh_from_arrays(name, np.array(V), np.array(F), col=col, uvs=uvs)
    sol = o.modifiers.new("Solidify", 'SOLIDIFY')
    sol.thickness = 0.055
    sol.offset = -1.0
    sol.use_even_offset = True
    if Q["high"]:
        H.add_subsurf(o, 2)
    else:
        H.add_subsurf(o, 1)
    o.location = loc
    return o


def build_dugout(Q, col):
    parts = []
    deck = H.box("Dugout_Deck", (0, 0.575, 0.06), (3.0, 0.925, 0.06), col=col)
    parts.append(part(deck, "MAT_Dugout_DiamondPlate", Q, bevel=0.008))
    prof = dugout_profile(Q["curve"])
    rib_prof = H.rounded_rect_profile(0.045, 0.025, 0.008, 2 if Q["high"] else 1)
    xs = [-2.97, -1.98, -0.99, 0.0, 0.99, 1.98, 2.97]
    for k, x in enumerate(xs):
        pts = [(x, y, z) for (y, z) in prof]
        r = H.sweep(f"Dugout_Rib_{k}", pts, rib_prof, col=col, side=(1, 0, 0))
        parts.append(part(r, "MAT_Dugout_AnodizedRib", Q, bevel=0.002 if Q["high"] else None))
    # roof shell: outer offset of the rib profile (inner face 4 mm inside the rib's outer face)
    roof_prof = offset_profile(prof, 0.045)[1:]
    nxr = 2
    V, UV, F = [], [], []
    arc = [0.0]
    for i in range(1, len(roof_prof)):
        arc.append(arc[-1] + math.dist(roof_prof[i], roof_prof[i - 1]))
    for j, (y, z) in enumerate(roof_prof):
        for x in (-3.0, 3.0):
            V.append((x, y, z))
            UV.append((x, arc[j]))
    for j in range(len(roof_prof) - 1):
        a0 = j * 2
        F.append((a0, a0 + 1, a0 + 3, a0 + 2))
    uvs = np.array(UV)[np.array(F).ravel()]
    roof = H.mesh_from_arrays("Dugout_Roof", np.array(V), np.array(F), col=col, uvs=uvs)
    s = roof.modifiers.new("Solidify", 'SOLIDIFY')
    s.thickness = 0.008
    s.offset = 0.0
    s.use_even_offset = True
    parts.append(part(roof, "MAT_Dugout_Polycarb", Q, bevel=None))
    if Q["high"]:   # thin shell: split the rims sharp, otherwise every (boundary) vertex normal tilts 45 deg
        H.apply_modifiers(roof)
        H.shade_smooth(roof, auto_angle=30)
    # side panels (flat polycarb) bounded by the roof profile and the front edge
    for sx, nm in ((-1, "L"), (1, "R")):
        bm = bmesh.new()
        outline = [(y, z) for (y, z) in offset_profile(prof, 0.03)] + [(-0.30, 0.12), (1.45, 0.12)]
        outline = [p for p in outline if p[1] >= 0.11]
        vs = [bm.verts.new((sx * 2.995, y, z)) for (y, z) in outline]
        f = bm.faces.new(vs)
        bmesh.ops.triangulate(bm, faces=[f], quad_method='BEAUTY', ngon_method='EAR_CLIP')
        uv_l = bm.loops.layers.uv.new("UVMap")
        for fc in bm.faces:
            for lp in fc.loops:
                lp[uv_l].uv = (lp.vert.co.y, lp.vert.co.z)
        sp = H.mesh_from_bm(f"Dugout_Side_{nm}", bm, col)
        so = sp.modifiers.new("Solidify", 'SOLIDIFY')
        so.thickness = 0.010
        so.offset = 0.0
        parts.append(part(sp, "MAT_Dugout_Polycarb", Q))
        if Q["high"]:
            H.apply_modifiers(sp)
            H.shade_smooth(sp, auto_angle=30)
        tip = offset_profile(prof, 0.0)[-1]
        fr = H.make_beam(f"Dugout_SideFrame_{nm}", (sx * 2.97, tip[0], tip[1] + 0.02), (sx * 2.97, -0.30, 0.11),
                         hw=0.025, hh=0.03, col=col, up=(1, 0, 0))
        parts.append(part(fr, "MAT_Dugout_AnodizedRib", Q, bevel=0.004))
    # seat rail, feet, posts, seats
    rail = H.make_beam("Dugout_Rail", (-2.95, 1.00, 0.30), (2.95, 1.00, 0.30), hw=0.05, hh=0.03, col=col)
    parts.append(part(rail, "MAT_Alu_Brushed", Q, bevel=0.005))
    for k, x in enumerate(np.linspace(-2.9, 2.9, 5)):
        ft = H.box(f"Dugout_RailFoot_{k}", (x, 1.00, 0.20), (0.035, 0.035, 0.10), col=col)
        parts.append(part(ft, "MAT_Alu_Brushed", Q, bevel=0.004))
    seat_xs = [-2.625 + 0.75 * i for i in range(8)]
    for k, x in enumerate(seat_xs):
        po = H.box(f"Dugout_SeatPost_{k}", (x, 0.90, 0.37), (0.05, 0.04, 0.07), col=col)
        parts.append(part(po, "MAT_Alu_Brushed", Q, bevel=0.004))
        st = seat_mesh(f"Dugout_Seat_{k}", Q, col, (x, 0.88, 0.43))
        st.data.materials.append(M("MAT_Dugout_Leather", Q))
        H.shade_smooth(st)
        parts.append(st)
        # mounting rails under each seat (two short alu runners)
        for sxr in (-1, 1):
            rr = H.make_beam(f"Dugout_SeatRunner_{k}_{sxr:+d}", (x + sxr * 0.12, 0.66, 0.435),
                             (x + sxr * 0.12, 0.96, 0.435), hw=0.012, hh=0.012, col=col)
            parts.append(part(rr, "MAT_Alu_Brushed", Q, bevel=0.003))
    return parts


# ================================================================================================================
# 4. BROADCAST CAMERA
# ================================================================================================================
"""
Connection map — BroadcastCamera_Pro (lens points -Y, operator at +Y, ground z=0):
  Spreader_Arm_k (ground, hub -> foot)        <-> Tripod_Foot_k (foot pads z[0,0.03]) and Spreader_Hub
  Spreader_Weight (z[0.03,0.09])               <-> Spreader_Hub top (z=0.035): 5 mm overlap
  Tripod_Leg_k upper twin tubes (bowl ring z=1.19 -> clamp z=0.62) <-> Tripod_Clamp_k (box around both tubes)
  Tripod_Leg_k lower tube (clamp -> foot)      <-> clamp (40 mm inside) and foot pad
  Tripod_Crown (ring z[1.16,1.22])             <-> leg tops (tubes start inside the crown)
  Head_Bowl (z[1.20,1.27]) <-> Head_Base (z[1.265,1.37]) <-> Head_TiltPlate (z[1.365,1.40])
  Cam_Body (z[1.395,1.635]) sits on the tilt plate (5 mm overlap)
  Cam_Lens box (y[-0.705,-0.145]) <-> body front face (y=-0.15): 5 mm overlap; Lens_Support under it to the plate
  Lens_Hood (y[-0.86,-0.695]) <-> lens front (10 mm overlap); Lens_FrontGlass recessed inside the hood throat
  Tally_Housing <-> lens top (z=1.65); Viewfinder <-> VF_Arm <-> body top; PanHandle <-> Head_Base rear
  VF_Hood (92 x 64 mm, y[0.195,0.27]) starts 5 mm inside the viewfinder housing (95 x 68 mm, back y=0.20)
  Coil_Cable starts inside the body rear connector, ends on the ground
"""

def build_camera(Q, col):
    parts = []
    s = Q["seg_s"]
    foot_r = 0.55
    for k in range(3):
        a = math.radians(90 + 120 * k)
        ca, sa = math.cos(a), math.sin(a)
        top = Vector((0.075 * ca, 0.075 * sa, 1.19))
        foot = Vector((foot_r * ca, foot_r * sa, 0.03))
        clamp = top.lerp(foot, 0.52)
        side = Vector((-sa, ca, 0))
        for d in (-0.022, 0.022):
            t = H.tube(f"Cam_Tripod_LegUpper_{k}_{'a' if d < 0 else 'b'}", top + side * d, clamp + side * d,
                       0.0135, s, col=col)
            parts.append(part(t, "MAT_Cam_CarbonFibre", Q))
        cl_obj = H.make_beam(f"Cam_Tripod_Clamp_{k}", clamp + (clamp - top).normalized() * -0.03,
                             clamp + (clamp - top).normalized() * 0.05, hw=0.045, hh=0.024, col=col)
        parts.append(part(cl_obj, "MAT_Cam_BlackAnodized", Q, bevel=0.004))
        lo = H.tube(f"Cam_Tripod_LegLower_{k}", clamp - (clamp - top).normalized() * 0.04, foot + Vector((0, 0, 0.02)),
                    0.012, s, col=col)
        parts.append(part(lo, "MAT_Cam_CarbonFibre", Q))
        ft = H.cylinder_z(f"Cam_Tripod_Foot_{k}", (foot.x, foot.y), 0.0, 0.045, 0.022, segs=s, col=col, r_top=0.016)
        parts.append(part(ft, "MAT_Rubber", Q, bevel=0.004))
        arm = H.make_beam(f"Cam_Spreader_Arm_{k}", (0.03 * ca, 0.03 * sa, 0.02), (foot.x - 0.01 * ca, foot.y - 0.01 * sa,
                                                                                   0.02), hw=0.014, hh=0.012, col=col)
        parts.append(part(arm, "MAT_Alu_Brushed", Q, bevel=0.003))
    hub = H.cylinder_z("Cam_Spreader_Hub", (0, 0), 0.005, 0.04, 0.05, segs=s * 2, col=col)
    parts.append(part(hub, "MAT_Alu_Brushed", Q, bevel=0.004))
    wt = H.cylinder_z("Cam_Spreader_Weight", (0, 0), 0.035, 0.09, 0.085, segs=s * 2, col=col)
    parts.append(part(wt, "MAT_Rubber", Q, bevel=0.008))
    crown = H.cylinder_z("Cam_Tripod_Crown", (0, 0), 1.16, 1.22, 0.10, segs=s * 2, col=col)
    parts.append(part(crown, "MAT_Cam_BlackAnodized", Q, bevel=0.005))
    bowl = H.cylinder_z("Cam_Head_Bowl", (0, 0), 1.20, 1.27, 0.078, segs=s * 2, col=col, r_top=0.085)
    parts.append(part(bowl, "MAT_Cam_BlackAnodized", Q, bevel=0.004))
    base = H.cylinder_z("Cam_Head_Base", (0, 0), 1.265, 1.37, 0.092, segs=s * 2, col=col)
    parts.append(part(base, "MAT_Cam_BlackAnodized", Q, bevel=0.006))
    for sx in (-1, 1):
        kn = H.tube(f"Cam_Head_DragKnob_{sx:+d}", (sx * 0.085, 0, 1.32), (sx * 0.125, 0, 1.32), 0.022, s, col=col)
        parts.append(part(kn, "MAT_Rubber", Q, bevel=0.003))
    plate = H.box("Cam_Head_TiltPlate", (0, 0.0, 1.3825), (0.085, 0.17, 0.0175), col=col)
    parts.append(part(plate, "MAT_Alu_Brushed", Q, bevel=0.004))
    # camera body + handle
    body = H.box("Cam_Body", (0, 0.02, 1.515), (0.075, 0.17, 0.12), col=col)
    parts.append(part(body, "MAT_Cam_BodyPaint", Q, bevel=0.012))
    hd = H.sweep("Cam_Body_Handle", [(0, -0.10, 1.625), (0, -0.09, 1.68), (0, 0.12, 1.68), (0, 0.13, 1.625)],
                 H.rounded_rect_profile(0.012, 0.016, 0.005, 2 if Q["high"] else 1), col=col, side=(1, 0, 0))
    parts.append(part(hd, "MAT_Cam_BlackAnodized", Q, bevel=0.002))
    # box lens
    lens = H.box("Cam_Lens", (0, -0.425, 1.53), (0.11, 0.28, 0.12), col=col)
    parts.append(part(lens, "MAT_Cam_LensPaint", Q, bevel=0.025))
    sup = H.box("Cam_Lens_Support", (0, -0.30, 1.405), (0.05, 0.15, 0.012), col=col)
    parts.append(part(sup, "MAT_Cam_BlackAnodized", Q, bevel=0.003))
    # sun hood: flared rounded-rect tube, open, with wall thickness
    hprof = H.rounded_rect_profile(0.098, 0.105, 0.03, 3 if Q["high"] else 1)
    hood = H.sweep("Cam_Lens_Hood", [(0, -0.695, 1.53), (0, -0.86, 1.53)], hprof, col=col, cap=False,
                   radius_fn=lambda t: 1.0 + 0.28 * t, side=(0, 0, 1))
    so = hood.modifiers.new("Solidify", 'SOLIDIFY')
    so.thickness = 0.004
    so.offset = 1.0
    parts.append(part(hood, "MAT_Cam_BlackAnodized", Q))
    glass = H.sweep("Cam_Lens_FrontGlass", [(0, -0.70, 1.53), (0, -0.71, 1.53)], H.ellipse_profile(0.085, 0.085, s * 2),
                    col=col)
    parts.append(part(glass, "MAT_Cam_LensGlass", Q))
    rim = H.sweep("Cam_Lens_FrontRim", [(0, -0.695, 1.53), (0, -0.715, 1.53)], H.ellipse_profile(0.093, 0.093, s * 2),
                  col=col, cap=False)
    sr = rim.modifiers.new("Solidify", 'SOLIDIFY')
    sr.thickness = 0.008
    parts.append(part(rim, "MAT_Cam_BlackAnodized", Q))
    # lens rings / zoom servo box on the side
    servo = H.box("Cam_Lens_Servo", (0.125, -0.30, 1.50), (0.025, 0.10, 0.06), col=col)
    parts.append(part(servo, "MAT_Cam_BodyPaint", Q, bevel=0.006))
    # tally light
    th = H.box("Cam_Tally_Housing", (0, -0.62, 1.66), (0.028, 0.022, 0.016), col=col)
    parts.append(part(th, "MAT_Cam_BodyPaint", Q, bevel=0.004))
    tl = H.box("Cam_Tally_Lens", (0, -0.642, 1.662), (0.020, 0.004, 0.009), col=col)
    parts.append(part(tl, "MAT_Cam_Tally", Q, bevel=0.002))
    # viewfinder + arm + hood
    arm = H.make_beam("Cam_VF_Arm", (0, 0.10, 1.63), (0, 0.16, 1.70), hw=0.015, hh=0.01, col=col)
    parts.append(part(arm, "MAT_Cam_BlackAnodized", Q, bevel=0.002))
    vf = H.box("Cam_Viewfinder", (0, 0.17, 1.76), (0.095, 0.03, 0.068), col=col)
    parts.append(part(vf, "MAT_Cam_BodyPaint", Q, bevel=0.008))
    scr = H.box("Cam_VF_Screen", (0, 0.199, 1.76), (0.080, 0.003, 0.054), col=col)
    parts.append(part(scr, "MAT_Cam_Screen", Q, bevel=0.001))
    vfh = H.sweep("Cam_VF_Hood", [(0, 0.195, 1.76), (0, 0.27, 1.76)], H.rounded_rect_profile(0.092, 0.064, 0.008, 1),
                  col=col, cap=False, side=(0, 0, 1))   # walls sink 3 mm into the housing
    sv = vfh.modifiers.new("Solidify", 'SOLIDIFY')
    sv.thickness = 0.003
    parts.append(part(vfh, "MAT_Rubber", Q))
    # pan handle with rubber grip
    ph = H.tube("Cam_PanHandle", (0.05, 0.06, 1.33), (0.16, 0.58, 1.12), 0.013, s, col=col)
    parts.append(part(ph, "MAT_Alu_Brushed", Q))
    d = (Vector((0.16, 0.58, 1.12)) - Vector((0.05, 0.06, 1.33))).normalized()
    g0 = Vector((0.16, 0.58, 1.12)) - d * 0.22
    grip = H.tube("Cam_PanHandle_Grip", g0, Vector((0.16, 0.58, 1.12)) + d * 0.01, 0.018, s, col=col)
    parts.append(part(grip, "MAT_Rubber", Q))
    # coiled cable: helix around a curved spine from the body rear connector down to the ground
    conn = H.cylinder_z("Cam_Body_Connector", (0.06, 0.19), 1.44, 1.47, 0.012, segs=s, col=col)
    parts.append(part(conn, "MAT_Alu_Brushed", Q, bevel=0.002))
    spine = []
    for i in range(41):
        t = i / 40
        p0, p1, p2, p3 = Vector((0.06, 0.19, 1.44)), Vector((0.10, 0.32, 1.10)), Vector((0.30, 0.30, 0.55)), \
            Vector((0.42, 0.45, 0.25))
        spine.append((1 - t) ** 3 * p0 + 3 * (1 - t) ** 2 * t * p1 + 3 * (1 - t) * t ** 2 * p2 + t ** 3 * p3)
    P, T, N, B, S = H._frames([tuple(p) for p in spine])
    L = sum((spine[i] - spine[i - 1]).length for i in range(1, len(spine)))
    pitch = 0.014 if Q["high"] else 0.03
    per_turn = 12 if Q["high"] else 7
    nturn = int(L / pitch)
    hel = []
    cum = [0.0]
    for i in range(1, len(spine)):
        cum.append(cum[-1] + (spine[i] - spine[i - 1]).length)
    for k in range(nturn * per_turn + 1):
        sl = k / (nturn * per_turn) * L
        j = min(len(spine) - 2, max(0, np.searchsorted(cum, sl) - 1))
        f = (sl - cum[j]) / max(1e-9, cum[j + 1] - cum[j])
        c = P[j].lerp(P[j + 1], f)
        n_ = N[j].lerp(N[j + 1], f).normalized()
        b_ = B[j].lerp(B[j + 1], f).normalized()
        th = 2 * math.pi * k / per_turn
        rr = 0.018 * (min(1, sl / 0.05))
        hel.append(tuple(c + n_ * rr * math.cos(th) + b_ * rr * math.sin(th)))
    tail = [tuple(spine[-1]), (0.55, 0.60, 0.012), (0.85, 0.95, 0.008), (1.25, 1.10, 0.008)]
    coil = H.sweep("Cam_Coil_Cable", hel + tail[1:], H.ellipse_profile(0.0045, 0.0045, 6 if Q["high"] else 4), col=col)
    parts.append(part(coil, "MAT_Rubber", Q))
    return parts


# ================================================================================================================
# Environment (render only)
# ================================================================================================================

def line_mask(nt, pos, rects, arcs=()):
    """Painted pitch lines from world position: rects [(x0,x1,y0,y1)], arcs [(cx,cy,r,w,qx,qy)]."""
    sep = H.nd(nt, "ShaderNodeSeparateXYZ", (-2200, -1600))
    H.lk(nt, pos, sep.inputs[0])
    x, y = sep.outputs['X'], sep.outputs['Y']
    acc = None
    for i, (x0, x1, y0, y1) in enumerate(rects):
        m = H.math_node(nt, 'MULTIPLY', H.math_node(nt, 'GREATER_THAN', x, x0), H.math_node(nt, 'LESS_THAN', x, x1))
        m2 = H.math_node(nt, 'MULTIPLY', H.math_node(nt, 'GREATER_THAN', y, y0), H.math_node(nt, 'LESS_THAN', y, y1))
        m = H.math_node(nt, 'MULTIPLY', m, m2)
        acc = m if acc is None else H.math_node(nt, 'MAXIMUM', acc, m)
    for (cx, cy, r, w, qx, qy) in arcs:
        dx = H.math_node(nt, 'SUBTRACT', x, cx)
        dy = H.math_node(nt, 'SUBTRACT', y, cy)
        d = H.math_node(nt, 'SQRT', H.math_node(nt, 'ADD', H.math_node(nt, 'MULTIPLY', dx, dx),
                                                 H.math_node(nt, 'MULTIPLY', dy, dy)))
        m = H.math_node(nt, 'LESS_THAN', H.math_node(nt, 'ABSOLUTE', H.math_node(nt, 'SUBTRACT', d, r)), w / 2)
        m = H.math_node(nt, 'MULTIPLY', m, H.math_node(nt, 'GREATER_THAN', H.math_node(nt, 'MULTIPLY', dx, qx), 0.0))
        m = H.math_node(nt, 'MULTIPLY', m, H.math_node(nt, 'GREATER_THAN', H.math_node(nt, 'MULTIPLY', dy, qy), 0.0))
        acc = m if acc is None else H.math_node(nt, 'MAXIMUM', acc, m)
    return acc


def paint_lines(mat, rects, arcs=(), paint=(0.72, 0.72, 0.70)):
    nt = mat.node_tree
    b = H.bsdf_of(mat)
    geo = H.nd(nt, "ShaderNodeNewGeometry", (-2400, -1600))
    m = line_mask(nt, geo.outputs['Position'], rects, arcs)
    src = b.inputs['Base Color'].links[0].from_socket
    H.lk(nt, H.mix_rgb(nt, H.math_node(nt, 'MULTIPLY', m, 0.72), src, (*paint, 1), 'MIX', (200, 0)),
         b.inputs['Base Color'])


def build_pitch_env(scene, tile_region, rects, arcs=(), stand_y=14.0, boards_y=4.0, boards_x=(-16, 16),
                    sun=(33, -35), sky_strength=0.20, sun_strength=4.2, tile_count=11000, extra=None):
    env = H.get_collection("Environment")
    H.world_sky(scene, sun_elev_deg=sun[0], sun_rot_deg=sun[1] + 180, strength=sky_strength)
    H.sun_light("LGT_Sun", sun[0], sun[1], sun_strength, angle_deg=0.6, kelvin=5600, col=env)
    lawn = H.box("Env_Lawn", (0, 0, -0.002), (90, 70, 0.002), col=env)
    lm = H.lawn_material("MAT_Lawn", stripe_width=5.5, stripe_axis='Y')
    paint_lines(lm, rects, arcs)
    lawn.data.materials.append(lm)
    gm = H.grass_material("MAT_Grass_Blades", natural=True)
    paint_lines(gm, rects, arcs, paint=(0.50, 0.52, 0.47))
    tile = H.grass_patch("Env_GrassTile", 1.0, 1.0, tile_count, length=(0.022, 0.034), width=0.0034, seed=3, col=env,
                         lean=0.45, segments=3)
    tile.data.materials.append(gm)
    x0, x1, y0, y1 = tile_region
    rng = np.random.default_rng(5)
    k = 0
    for xi in range(int(x0), int(x1)):
        for yi in range(int(y0), int(y1)):
            o = tile if k == 0 else bpy.data.objects.new(f"Env_GrassTile.{k:03d}", tile.data)
            if k:
                env.objects.link(o)
            o.location = (xi + 0.5, yi + 0.5, 0.0)
            o.rotation_euler = (0, 0, rng.integers(0, 4) * math.pi / 2)
            k += 1
    print(f"[env] grass tiles: {k}")
    # LED advertising boards (abstract gradient graphics, emissive)
    bm_mat = H.new_material("MAT_LED_Board", base_color=(0.01, 0.01, 0.01, 1), roughness=0.3,
                            emission_strength=1.3)
    nt = bm_mat.node_tree
    b = H.bsdf_of(bm_mat)
    co = H.texcoord(nt, 'Object')
    sep = H.nd(nt, "ShaderNodeSeparateXYZ", (-900, 0))
    H.lk(nt, co, sep.inputs[0])
    seg = H.math_node(nt, 'FRACT', H.math_node(nt, 'DIVIDE', sep.outputs['X'], 7.0))
    blk = H.math_node(nt, 'GREATER_THAN', H.math_node(nt, 'FRACT', H.math_node(nt, 'DIVIDE', sep.outputs['X'], 0.55)), 0.62)
    band = H.math_node(nt, 'MULTIPLY', blk, H.math_node(nt, 'LESS_THAN', H.math_node(nt, 'ABSOLUTE', sep.outputs['Z']), 0.12))
    c = H.mix_rgb(nt, seg, (0.30, 0.01, 0.03, 1), (0.55, 0.07, 0.02, 1), 'MIX', (-400, 100))
    c = H.mix_rgb(nt, band, c, (0.75, 0.72, 0.65, 1), 'MIX', (-250, 100))
    H.lk(nt, c, b.inputs['Emission Color'])
    bx = H.box("Env_LED_Boards", ((boards_x[0] + boards_x[1]) / 2, boards_y, 0.45),
               ((boards_x[1] - boards_x[0]) / 2, 0.08, 0.45), col=env)
    bx.data.materials.append(bm_mat)
    # generic stand: stepped tiers with seat rows
    nt_t = 26
    V, F = [], []
    W = 70
    prof = [(stand_y, 0.0), (stand_y, 1.4)]
    for i in range(nt_t):
        y = stand_y + 0.3 + i * 0.85
        z = 1.4 + i * 0.42
        prof += [(y - 0.3, z), (y + 0.55, z), (y + 0.55, z + 0.42)]
    prof.append((prof[-1][0], prof[-1][1] + 3.0))
    for (y, z) in prof:
        V += [(-W, y, z), (W, y, z)]
    for j in range(len(prof) - 1):
        F.append((2 * j, 2 * j + 1, 2 * j + 3, 2 * j + 2))
    stand = H.mesh_from_arrays("Env_Stand", np.array(V), np.array(F), col=env)
    sm = H.new_material("MAT_Stand_Seats", roughness=0.6)
    nt = sm.node_tree
    b = H.bsdf_of(sm)
    br = H.nd(nt, "ShaderNodeTexBrick", (-600, 0))
    br.inputs['Scale'].default_value = 1.0
    br.inputs['Brick Width'].default_value = 0.5
    br.inputs['Row Height'].default_value = 0.42
    br.inputs['Mortar Size'].default_value = 0.03
    br.inputs['Color1'].default_value = (0.030, 0.045, 0.120, 1)
    br.inputs['Color2'].default_value = (0.036, 0.052, 0.135, 1)
    br.inputs['Mortar'].default_value = (0.04, 0.04, 0.045, 1)
    H.lk(nt, H.texcoord(nt, 'Object'), br.inputs['Vector'])
    # empty seating: seat grid (brick pattern) with a slow sun-fade variation across the bowl
    n = H.noise(nt, H.texcoord(nt, 'Object'), 0.35, 3, 0.5, (-600, -300))
    fade = H.map_range(nt, n.outputs['Fac'], 0.3, 0.7, 0.75, 1.1, (-400, -300))
    cf = H.nd(nt, "ShaderNodeCombineColor", (-250, -300))
    for i in range(3):
        H.lk(nt, fade, cf.inputs[i])
    dim = H.mix_rgb(nt, 1.0, br.outputs['Color'], cf.outputs[0], 'MULTIPLY', (-50, 0))
    H.lk(nt, dim, b.inputs['Base Color'])
    stand.data.materials.append(sm)
    roof = H.box("Env_StandRoof", (0, stand_y + nt_t * 0.85 * 0.55, 1.4 + nt_t * 0.42 + 6.5),
                 (W, nt_t * 0.85 * 0.6, 0.4), col=env)
    roof.data.materials.append(H.new_material("MAT_StandRoof", base_color=(0.05, 0.05, 0.055, 1), roughness=0.6))
    return env


# ================================================================================================================
# Pipeline
# ================================================================================================================

PROPS = {
    "goal": dict(builder=build_goal, prefix="GoalFrame", fbx="GoalFrame_Pro.fbx", tex=2048, budget=18000,
                 slots={"default": "M_GoalFrame"}, ext=0.008, ray=0.02, blend="stadium_goal.blend", out=ART_SRC),
    "flag": dict(builder=build_flag, prefix="CornerFlag", fbx="CornerFlag_Pro.fbx", tex=1024, budget=3000,
                 slots={"default": "M_CornerFlag"}, ext=0.006, ray=0.012, blend="stadium_kit.blend", out=ART_SRC),
    "camera": dict(builder=build_camera, prefix="BroadcastCamera", fbx="BroadcastCamera_Pro.fbx", tex=1024,
                   budget=10000, slots={"default": "M_BroadcastCamera"}, ext=0.006, ray=0.015,
                   blend="stadium_kit.blend", out=ART_SRC),
    "dugout": dict(builder=build_dugout, prefix="Dugout", fbx="Dugout_Pro.fbx", tex=2048, budget=20000,
                   slots={"default": "M_Dugout", "MAT_Dugout_Polycarb": "M_Dugout_Polycarb"}, ext=0.01, ray=0.03,
                   blend="stadium_dugout.blend"),
}


def prop_dir(spec):
    """Output folder of a prop's FBX and runtime maps: Resources/Art/Stadium unless the spec says otherwise."""
    return spec.get("out", ART)


def set_slots(spec):
    GAME_SLOTS.clear()
    for k in MAT_FACTORY:
        GAME_SLOTS[k] = spec["slots"].get(k, spec["slots"]["default"])


def build_prop(key, root_loc=(0, 0, 0), root_rot=0.0):
    spec = PROPS[key]
    set_slots(spec)
    hcol = H.get_collection(f"Hero_{key}")
    lcol = H.get_collection(f"Game_{key}")
    root = bpy.data.objects.new(f"ROOT_{key}", None)
    bpy.context.scene.collection.objects.link(root)
    H.UV_CHUNK = 0.0
    high = spec["builder"](HIGH, hcol)
    H.UV_CHUNK = 0.8
    low_parts = spec["builder"](LOW, lcol)
    for o in low_parts:
        # boxes / cylinders / beams have no UVs yet, and solidified / subdivided shells fold their UVs back onto
        # themselves: bake the modifiers in and unwrap each such part on its own (angle-based split front/back)
        folded = any(m.type in ('SOLIDIFY', 'SUBSURF') for m in o.modifiers)
        if folded:
            H.apply_modifiers(o)
            while o.data.uv_layers:
                o.data.uv_layers.remove(o.data.uv_layers[0])
        if not o.data.uv_layers:
            unwrap_part(o)
    low = H.join(low_parts, f"{spec['prefix']}_Low")
    # one material slot per game slot (merge duplicates)
    H.triangulate(low)
    for uvl in list(low.data.uv_layers)[1:]:
        low.data.uv_layers.remove(uvl)
    if not low.data.uv_layers:
        low.data.uv_layers.new(name="UVMap")
    low.data.uv_layers[0].name = "UVMap"
    smart_uv(low)
    H.shade_smooth(low, auto_angle=40)
    low.hide_render = True
    print(f"[{key}] high parts={len(high)} high tris={sum(H.tri_count(o) for o in high)}  low tris={H.tri_count(low)}"
          f" (budget {spec['budget']})")
    for o in high + [low]:
        o.parent = root
    root.location = root_loc
    root.rotation_euler = (0, 0, root_rot)
    H.audit_all(high + [low])
    return root, high, low


def unwrap_part(obj):
    bpy.ops.object.select_all(action='DESELECT')
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj
    bpy.ops.object.mode_set(mode='EDIT')
    bpy.ops.mesh.select_all(action='SELECT')
    bpy.ops.uv.smart_project(angle_limit=math.radians(55), island_margin=0.0, area_weight=0.0,
                             correct_aspect=True, scale_to_bounds=False)
    bpy.ops.object.mode_set(mode='OBJECT')


def smart_uv(obj):
    """Joined game mesh: islands already exist (metric sweep strips + per-part unwraps). Equalise texel density
    to 3D area, then pack into the 0-1 square with rotation."""
    bpy.ops.object.select_all(action='DESELECT')
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj
    bpy.ops.object.mode_set(mode='EDIT')
    bpy.ops.mesh.select_all(action='SELECT')
    bpy.ops.uv.select_all(action='SELECT')
    bpy.ops.uv.average_islands_scale()
    bpy.ops.uv.pack_islands(rotate=True, margin=0.003)
    bpy.ops.object.mode_set(mode='OBJECT')
    me = obj.data
    me.calc_loop_triangles()
    uv = np.empty(len(me.loops) * 2)
    me.uv_layers[0].data.foreach_get("uv", uv)
    uv = uv.reshape(-1, 2)
    area = 0.0
    for t in me.loop_triangles:
        a, b, c = uv[list(t.loops)]
        area += abs((b[0] - a[0]) * (c[1] - a[1]) - (c[0] - a[0]) * (b[1] - a[1])) / 2
    print(f"[uv] {obj.name}: UV area used {area:.3f} of the 0-1 square")


def scene_goal(a):
    scene = H.reset_scene()
    H.setup_cycles(scene, samples=a["samples"], threads=a["threads"])
    root, high, low = build_prop("goal")
    net = goal_net(H.get_collection("Hero_goal_net"))
    gx = 3.66 + 5.5
    rects = [(-30, 30, -0.06, 0.06), (-gx - 0.06, -gx + 0.06, -5.5, 0), (gx - 0.06, gx + 0.06, -5.5, 0),
             (-gx, gx, -5.56, -5.44), (-20.22, -20.1, -16.5, 0), (20.1, 20.22, -16.5, 0)]
    build_pitch_env(scene, (-9, 7, -13, 4), rects, stand_y=12.0, boards_y=4.5, boards_x=(-18, 18), sun=(27, -105))
    # mud worn patch at the goal mouth: soil decal plane
    mud = H.box("Env_GoalmouthMud", (-0.4, -0.9, 0.0005), (1.6, 0.7, 0.0005), col=H.get_collection("Environment"))
    mm = H.mud_material("MAT_Mud")
    nt = mm.node_tree
    out = next(n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL')
    b = H.bsdf_of(mm)
    co = H.texcoord(nt, 'Object')
    nn = H.noise(nt, co, 1.4, 6, 0.65, (-900, 400))
    sepm = H.nd(nt, "ShaderNodeSeparateXYZ", (-900, 600))
    H.lk(nt, H.texcoord(nt, 'Generated'), sepm.inputs[0])
    edge = H.math_node(nt, 'MULTIPLY', H.math_node(nt, 'SINE', H.math_node(nt, 'MULTIPLY', sepm.outputs['X'], 3.1416)),
                       H.math_node(nt, 'SINE', H.math_node(nt, 'MULTIPLY', sepm.outputs['Y'], 3.1416)))
    alpha = H.map_range(nt, H.math_node(nt, 'MULTIPLY', nn.outputs['Fac'], edge), 0.25, 0.4, 0.0, 1.0, (-500, 400))
    tr = H.nd(nt, "ShaderNodeBsdfTransparent", (0, 300))
    mx = H.nd(nt, "ShaderNodeMixShader", (300, 100))
    H.lk(nt, alpha, mx.inputs[0])
    H.lk(nt, tr.outputs[0], mx.inputs[1])
    H.lk(nt, b.outputs[0], mx.inputs[2])
    H.lk(nt, mx.outputs[0], out.inputs['Surface'])
    mud.data.materials.append(mm)
    cc = H.get_collection("Cameras")
    H.add_camera("CAM_GoalHero", (-6.3, -8.4, 1.62), (0.35, 0.9, 1.10), lens=35, fstop=4.5,
                 focus_target=(-1.2, 0.3, 1.2), col=cc)
    H.add_camera("CAM_GoalCornerMacro", (-4.55, -0.95, 0.30), (-3.71, 0.06, 0.10), lens=85, fstop=4.0,
                 focus_target=(-3.71, -0.05, 0.06), col=cc)
    H.save_blend(os.path.join(a["review"], PROPS["goal"]["blend"]))


def scene_dugout(a):
    scene = H.reset_scene()
    H.setup_cycles(scene, samples=a["samples"], threads=a["threads"])
    root, high, low = build_prop("dugout", root_loc=(0, 0.0, 0.0))
    env_rects = [(-40, 40, -2.06, -1.94)]  # touchline-ish line in front
    build_pitch_env(scene, (-9, 7, -9, -1), env_rects, stand_y=6.0, boards_y=3.4, boards_x=(-25, 25),
                    sun=(36, -55))
    pad = H.box("Env_ConcretePad", (0, 0.4, -0.001), (4.2, 1.6, 0.0012), col=H.get_collection("Environment"))
    pad.data.materials.append(M("MAT_Concrete", HIGH))
    cc = H.get_collection("Cameras")
    H.add_camera("CAM_DugoutHero", (-4.6, -6.9, 1.55), (0.15, 0.55, 1.05), lens=32, fstop=5.6,
                 focus_target=(-0.6, 0.6, 0.9), col=cc)
    H.save_blend(os.path.join(a["review"], PROPS["dugout"]["blend"]))


def scene_kit(a):
    scene = H.reset_scene()
    H.setup_cycles(scene, samples=a["samples"], threads=a["threads"])
    build_prop("flag", root_loc=(0, 0, 0))
    build_prop("camera", root_loc=(-2.05, -0.55, 0), root_rot=math.radians(68))
    rects = [(-0.06, 40, -0.06, 0.06), (-0.06, 0.06, -40, 0.06)]
    arcs = [(0, 0, 1.0, 0.12, 1, -1)]
    build_pitch_env(scene, (-5, 6, -7, 4), rects, arcs, stand_y=9.0, boards_y=3.6, boards_x=(-25, 25), sun=(34, -30))
    # match ball inside the corner arc (appended from the ball build, real size)
    ball_blend = os.path.join(a["review"], "match_ball_pro.blend")
    if os.path.exists(ball_blend):
        with bpy.data.libraries.load(ball_blend, link=False) as (src, dst):
            dst.objects = ["Ball_High"]
        for o in dst.objects:
            if o:
                H.get_collection("Hero_ball").objects.link(o)
                o.location = (0.62, -0.48, 0.110)
                o.rotation_euler = (0.2, 0.7, 2.1)
    cc = H.get_collection("Cameras")
    H.add_camera("CAM_PropsKit", (2.55, -3.35, 0.95), (-0.95, 0.05, 0.80), lens=36, fstop=5.6,
                 focus_target=(-0.6, -0.2, 0.8), col=cc)
    # close-up of the broadcast camera head, lens and viewfinder (3/4 from the operator side)
    H.add_camera("CAM_BroadcastCloseup", (-0.75, -3.45, 1.85), (-2.05, -0.50, 1.32), lens=50, fstop=4.0,
                 focus_target=(-1.85, -0.62, 1.52), col=cc)
    H.save_blend(os.path.join(a["review"], PROPS["flag"]["blend"]))


SCENES = {"goal": (scene_goal, ["goal"]), "dugout": (scene_dugout, ["dugout"]), "kit": (scene_kit, ["flag", "camera"])}


def selected_scenes(a):
    only = set(a["only"].split(","))
    out = []
    for sk, (fn, props) in SCENES.items():
        if only & set(props) or sk in only:
            out.append(sk)
    return out


def stage_build(a):
    for sk in selected_scenes(a):
        SCENES[sk][0](a)


RENDERS = {"goal": [("CAM_GoalHero", "goal_hero.png"), ("CAM_GoalCornerMacro", "goal_corner_macro.png")],
           "dugout": [("CAM_DugoutHero", "dugout_hero.png")],
           "kit": [("CAM_PropsKit", "props_kit.png"), ("CAM_BroadcastCloseup", "props_broadcast_camera.png")]}


def open_scene(a, sk):
    blend = PROPS[SCENES[sk][1][0]]["blend"]
    bpy.ops.wm.open_mainfile(filepath=os.path.join(a["review"], blend))
    return bpy.context.scene


def stage_render(a):
    for sk in selected_scenes(a):
        scene = open_scene(a, sk)
        H.setup_cycles(scene, samples=a["samples"], threads=a["threads"])
        scene.render.resolution_percentage = a["pct"]
        for cam, fn in RENDERS[sk]:
            if a.get("shot") and a["shot"] not in fn:
                continue
            H.render_still(scene, bpy.data.objects[cam], os.path.join(a["review"], fn))


def stage_bake(a):
    for sk in selected_scenes(a):
        scene = open_scene(a, sk)
        H.setup_cycles(scene, samples=16, threads=a["threads"])
        for key in SCENES[sk][1]:
            spec = PROPS[key]
            high = [o for o in bpy.data.collections[f"Hero_{key}"].objects if o.type == 'MESH']
            low = bpy.data.objects[f"{spec['prefix']}_Low"]
            out = prop_dir(spec)
            maps = H.bake_maps(high, low, out, spec["prefix"], size=spec["tex"],
                               maps=('Albedo', 'Normal', 'Roughness', 'AO', 'Metallic'),
                               extrusion=spec["ext"], max_ray=spec["ray"], ao_samples=48)
            H.pack_metallic_smoothness(maps['Metallic'], maps['Roughness'],
                                       os.path.join(out, f"{spec['prefix']}_MetallicSmoothness.png"))
            os.remove(maps['Metallic'])
            # Roughness is already in MetallicSmoothness.a: keep the raw map out of Resources/.
            os.makedirs(ART_SRC, exist_ok=True)
            os.replace(maps['Roughness'], os.path.join(ART_SRC, f"{spec['prefix']}_Roughness.png"))
            tmp = bpy.data.images.get(f"{spec['prefix']}_Metallic")
            if tmp:
                bpy.data.images.remove(tmp)
        H.save_blend(os.path.join(a["review"], PROPS[SCENES[sk][1][0]]["blend"]))


def stage_export(a):
    reports = {}
    rp = os.path.join(a["review"], "props_export_report.json")
    if os.path.exists(rp):
        reports = json.load(open(rp))
    for sk in selected_scenes(a):
        scene = open_scene(a, sk)
        for key in SCENES[sk][1]:
            spec = PROPS[key]
            low = bpy.data.objects[f"{spec['prefix']}_Low"]
            ex = bpy.data.objects.new(spec["fbx"][:-4], low.data.copy())
            scene.collection.objects.link(ex)
            ex.data.name = spec["fbx"][:-4] + "_Mesh"
            path = H.export_fbx(ex, os.path.join(prop_dir(spec), spec["fbx"]))
            bpy.data.objects.remove(ex)
            rep = H.verify_fbx(path)
            rep["tri_budget"] = spec["budget"]
            reports[key] = rep
        # bake-check render: game meshes with baked maps, from the scene's hero camera
        for key in SCENES[sk][1]:
            spec = PROPS[key]
            low = bpy.data.objects[f"{spec['prefix']}_Low"]
            maps = {k: os.path.join(prop_dir(spec), f"{spec['prefix']}_{k}.png") for k in ("Albedo", "Normal", "AO")}
            maps["Roughness"] = os.path.join(ART_SRC, f"{spec['prefix']}_Roughness.png")
            pm = H.baked_preview_material(f"MAT_BakeCheck_{key}", maps)
            nt = pm.node_tree
            msn = H.nd(nt, "ShaderNodeTexImage", (-600, -900))
            msn.image = bpy.data.images.load(os.path.join(prop_dir(spec), f"{spec['prefix']}_MetallicSmoothness.png"))
            msn.image.colorspace_settings.name = 'Non-Color'
            H.lk(nt, msn.outputs['Color'], H.bsdf_of(pm).inputs['Metallic'])
            for i in range(len(low.material_slots)):
                if "Polycarb" in (low.material_slots[i].material.name if low.material_slots[i].material else ""):
                    pc = bpy.data.materials.get("MAT_Dugout_Polycarb")
                    if pc:
                        low.material_slots[i].material = pc
                    continue
                low.material_slots[i].material = pm
            for o in bpy.data.collections[f"Hero_{key}"].objects:
                o.hide_render = True
            low.hide_render = False
        H.setup_cycles(scene, samples=40, threads=a["threads"])
        cam, fn = RENDERS[sk][0]
        H.render_still(scene, bpy.data.objects[cam], os.path.join(a["review"], fn.replace(".png", "_bakecheck.png")))
    with open(rp, "w") as f:
        json.dump(reports, f, indent=2)


if __name__ == "__main__":
    args = parse_args()
    st = args["stage"]
    for name, fn in (("build", stage_build), ("render", stage_render), ("bake", stage_bake), ("export", stage_export)):
        if st in ("all", name) or name in st.split(","):
            print(f"===== stage {name} =====")
            fn(args)
