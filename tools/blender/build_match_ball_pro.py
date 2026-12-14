"""OpenFIFA photoreal match ball: high-poly build, Cycles AgX inspection renders, 2K PBR bake, Unity FBX export.

    blender -b --factory-startup --python tools/blender/build_match_ball_pro.py -- \
        [--stage all|build|render|bake|export] [--samples 64] [--review DIR] [--threads 6]

Design (original, not a replica of any branded ball): 32 thermally bonded panels on a truncated-icosahedron layout,
seams curved by a smooth tangential warp field. 12 deep-navy pentagons with a gold inset keyline; 20 white hexagons
carrying a crimson-to-ember swept tri-blade with gold keylines and halftone fades. Valve in a hexagon gap.

Geometry
  Ball_High  cube-sphere, 6 x 72 x 72 quads (62,208 tris), r = 0.110 m (real size-5 ball, so lens/DOF/light are
             physical). Vertices displaced by the wide part of the seam profile (panel edges roll into the seam).
             The narrow seam crease, ink lips, valve relief and the micro-pebble PU grain are Cycles bump, so the
             normal bake picks them up.
  Ball_Low   cube-sphere, 6 x 16 x 16 quads -> 3,072 tris, welded, smooth, UV0 = 3x2 square-tile atlas.
Export scales Ball_Low to radius 0.500 m (diameter 1.000 m) so it replaces Unity's PrimitiveType.Sphere 1:1.

Connection map (blender-assembly):
  Ball_High surface (r=0.110, z-min=+0.0055 after placement) <-> turf fibres: fibres inside the sphere are projected
      onto its surface (+0.4 mm), so the ball presses into the pile with no interpenetration.
  turf infill (z=+0.004..+0.008) <-> plinth top (z=0.000): infill plane sits 4 mm above the plinth, fibres root
      at z=0.000 (5 mm overlap into the infill layer).
  plinth bottom (z=-0.120) <-> backdrop floor (z=-0.120): sits on floor.
"""
import math
import os
import sys

import bmesh
import bpy
import numpy as np
from mathutils import Euler, Matrix, Vector

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import hyperreal_lib as H  # noqa: E402

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ART = os.path.join(REPO, "OpenFifa", "Assets", "Resources", "Art", "Ball")

R = 0.110            # real ball radius (m)
R_MM = R * 1000.0
N_HIGH = 72
N_LOW = 16
FIELD_T = 1024       # texels per atlas tile for the procedural field maps (3x2 tiles)
FIELD_PAD = 8
WARP_A = 0.065       # tangential warp amplitude (rad) -> curved seams

FACES = [  # normal, right, up  (right x up == normal: outward CCW winding)
    ((1, 0, 0), (0, 1, 0), (0, 0, 1)),
    ((-1, 0, 0), (0, -1, 0), (0, 0, 1)),
    ((0, 1, 0), (-1, 0, 0), (0, 0, 1)),
    ((0, -1, 0), (1, 0, 0), (0, 0, 1)),
    ((0, 0, 1), (1, 0, 0), (0, 1, 0)),
    ((0, 0, -1), (1, 0, 0), (0, -1, 0)),
]


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    a = {"stage": "all", "samples": 64, "review": "/home/linuxuser/GameDev/review/blender-hyperreal/track_a",
         "threads": 6, "bake_size": 2048}
    i = 0
    while i < len(argv):
        k = argv[i].lstrip("-").replace("-", "_")
        a[k] = type(a.get(k, ""))(argv[i + 1]) if k in a else argv[i + 1]
        i += 2
    return a


# ----------------------------------------------------------------------------------------------------------------
# Panel layout (truncated icosahedron, warped)
# ----------------------------------------------------------------------------------------------------------------

def ti_layout():
    phi = (1 + 5 ** 0.5) / 2
    v = []
    for a in (-1, 1):
        for b in (-1, 1):
            v += [(0, a, b * phi), (a, b * phi, 0), (b * phi, 0, a)]
    ico = np.array(v, float)
    tris = []
    for i in range(12):
        for j in range(i + 1, 12):
            for k in range(j + 1, 12):
                if all(abs(np.linalg.norm(ico[p] - ico[q]) - 2.0) < 1e-6 for p, q in ((i, j), (j, k), (i, k))):
                    tris.append((i, j, k))
    assert len(tris) == 20
    icon = ico / np.linalg.norm(ico, axis=1, keepdims=True)
    hexn = np.array([icon[list(t)].sum(0) for t in tris])
    hexn /= np.linalg.norm(hexn, axis=1, keepdims=True)
    # plane distances of a unit-edge truncated icosahedron: pentagon 2.3275, hexagon 2.2673
    centers = np.vstack([icon, hexn])
    dist = np.array([2.3275] * 12 + [2.2673] * 20)
    G = centers / dist[:, None]
    # local reference axes: hexagon -> towards its first pentagon (blade 0), pentagon -> any hexagon neighbour
    ref = np.zeros_like(centers)
    for h, t in enumerate(tris):
        ref[12 + h] = icon[t[0]]
    for p in range(12):
        hn = next(h for h, t in enumerate(tris) if p in t)
        ref[p] = hexn[hn]
    e1 = ref - (ref * centers).sum(1, keepdims=True) * centers
    e1 /= np.linalg.norm(e1, axis=1, keepdims=True)
    e2 = np.cross(centers, e1)
    return centers, G, e1, e2


def warp(u):
    f = np.stack([np.sin(3.1 * u[:, 1] + 0.7) + 0.5 * np.sin(5.3 * u[:, 2] + 2.2),
                  np.sin(2.7 * u[:, 2] + 1.9) + 0.5 * np.sin(4.9 * u[:, 0] + 0.4),
                  np.sin(3.3 * u[:, 0] + 2.6) + 0.5 * np.sin(5.1 * u[:, 1] + 1.3)], axis=1)
    f -= (f * u).sum(1, keepdims=True) * u
    w = u + WARP_A * f
    return w / np.linalg.norm(w, axis=1, keepdims=True)


def panel_query(u, lay):
    centers, G, e1, e2 = lay
    w = warp(u)
    S = w @ G.T
    top2 = np.argpartition(-S, 1, axis=1)[:, :2]
    s_a = np.take_along_axis(S, top2, 1)
    order = np.argsort(-s_a, axis=1)
    top2 = np.take_along_axis(top2, order, 1)
    s_a = np.take_along_axis(s_a, order, 1)
    i1, i2 = top2[:, 0], top2[:, 1]
    g = G[i1] - G[i2]
    gt = g - (g * w).sum(1, keepdims=True) * w
    d_mm = (s_a[:, 0] - s_a[:, 1]) / np.maximum(np.linalg.norm(gt, axis=1), 1e-9) * R_MM
    c = centers[i1]
    cosr = np.clip((w * c).sum(1), -1, 1)
    rho_ang = np.arccos(cosr)
    p = w - cosr[:, None] * c
    x = (p * e1[i1]).sum(1)
    y = (p * e2[i1]).sum(1)
    phi = np.arctan2(y, x)
    return i1, d_mm, rho_ang, phi, x * R_MM, y * R_MM


def valve_dir(lay):
    centers, G, e1, e2 = lay
    h = 12 + 7
    c, a, b = centers[h], e1[h], e2[h]
    swirl = 1.05
    rho = 0.58 * 0.365
    ang = math.pi / 3 + swirl * 0.58
    t = a * math.cos(ang) + b * math.sin(ang)
    v = c * math.cos(rho) + t * math.sin(rho)
    # the warp moves panels; invert approximately by a few fixed-point iterations so the valve sits in the gap
    u = v.copy()
    for _ in range(6):
        u = u + (v - warp(u[None])[0])
        u /= np.linalg.norm(u)
    return u


def smoothstep(e0, e1, x):
    t = np.clip((x - e0) / (e1 - e0), 0, 1)
    return t * t * (3 - 2 * t)


def ball_fields(u, lay, vdir):
    """Per-direction albedo (linear), height (0..1), seam-dirt mask, gloss class."""
    i1, d, rho_ang, phi, xm, ym = panel_query(u, lay)
    n = len(u)
    is_pent = i1 < 12
    white = np.array([0.80, 0.80, 0.775])
    navy = np.array([0.011, 0.021, 0.062])
    navy_edge = np.array([0.020, 0.036, 0.095])
    crim = np.array([0.30, 0.010, 0.026])
    ember = np.array([0.52, 0.060, 0.020])
    gold = np.array([0.62, 0.40, 0.085])
    alb = np.tile(white, (n, 1))
    ink = np.zeros(n)
    # pentagons: navy with lighter rim + gold inset keyline
    t_edge = smoothstep(0, 9.0, d)[:, None]
    pen_col = navy_edge * (1 - t_edge) + navy * t_edge
    gold_line = (d > 3.4) & (d < 4.4)
    alb[is_pent] = pen_col[is_pent]
    ink[is_pent] = 1.0
    gl = is_pent & gold_line
    alb[gl] = gold
    # hexagons: swept tri-blade
    hx = ~is_pent
    rho = rho_ang / 0.365
    swirl = 1.05
    q = phi - swirl * rho
    psi = np.abs(np.mod(q + np.pi / 3, 2 * np.pi / 3) - np.pi / 3)
    width = 0.07 + 0.42 * np.clip(rho, 0, 1.3) ** 1.25
    arc = rho_ang * R_MM  # radial distance in mm
    off_mm = (psi - width) * np.maximum(arc, 1e-3)  # lateral distance outside the blade edge, mm
    blade = hx & (psi < width) & (rho > 0.17)
    tcol = np.clip((rho - 0.17) / 0.85, 0, 1)[:, None]
    bcol = crim * (1 - tcol) + ember * tcol
    alb[blade] = bcol[blade]
    ink[blade] = 1.0
    key = hx & ~blade & (off_mm > 0.7) & (off_mm < 1.6) & (rho > 0.22)
    alb[key] = gold
    ink[key] = 1.0
    # halftone fade outside the blade edge
    P = 2.4
    cx = np.round(xm / P) * P
    cy = np.round(ym / P) * P
    dd = np.hypot(xm - cx, ym - cy)
    t_h = np.clip((off_mm - 2.4) / 9.0, 0, 1)
    dot_r = P * 0.46 * (1 - t_h) ** 1.3
    vd = np.arccos(np.clip(u @ vdir, -1, 1)) * R_MM
    dots = hx & ~blade & ~key & (off_mm > 2.4) & (dd < dot_r) & (rho > 0.25) & (vd > 9.0)
    dcol = crim * 0.55 + white * 0.45 * np.array([1.0, 0.55, 0.55])
    alb[dots] = dcol
    ink[dots] = 1.0
    # height: thermally bonded seam crease (narrow part; the wide roll-off is in the geometry)
    h = 0.85 * (1 - np.exp(-(d / 0.75) ** 2))
    h += 0.025 * ink  # printed ink stands proud by a few microns: catches light at edges
    seam_dirt = np.exp(-(d / 2.2) ** 2)
    gloss = np.where(ink > 0, 0.5, 0.0)
    # valve: rubber plug, raised white rim, printed gold ring
    plug = vd < 2.3
    rim = (vd >= 2.3) & (vd < 3.5)
    vring = (vd > 5.4) & (vd < 6.2)
    alb[plug] = np.array([0.032, 0.032, 0.034])
    alb[rim] = np.array([0.70, 0.70, 0.68])
    alb[vring] = gold
    gloss[plug] = 1.0
    h = np.where(plug, 0.55 - 0.35 * np.exp(-(vd / 0.55) ** 2), h)
    h = np.where(rim, 0.85 + 0.15 * np.sin(np.clip((vd - 2.3) / 1.2, 0, 1) * np.pi), h)
    return alb, h, seam_dirt, gloss, d


# ----------------------------------------------------------------------------------------------------------------
# Cube-sphere meshes + atlas
# ----------------------------------------------------------------------------------------------------------------

def tile_origin(f, cols=3):
    return f % cols, f // cols


def cube_sphere(name, N, radius, uv_mode, col, disp_fn=None):
    """uv_mode 'field': 3x2 tiles in a 3:2 atlas (inset by FIELD_PAD); 'game': 3x2 square tiles in a square."""
    verts, faces, uvs = [], [], []
    vbase = 0
    for f, (nrm, rt, up) in enumerate(FACES):
        nrm, rt, up = map(np.array, (nrm, rt, up))
        a = (np.linspace(0, 1, N + 1) * 2 - 1) * np.pi / 4
        A, B = np.meshgrid(a, a, indexing='ij')   # i along right, j along up
        d = nrm + np.tan(A)[..., None] * rt + np.tan(B)[..., None] * up
        d /= np.linalg.norm(d, axis=-1, keepdims=True)
        verts.append(d.reshape(-1, 3))
        s = (A / (np.pi / 2) + 0.5)
        t = (B / (np.pi / 2) + 0.5)
        tc, tr = tile_origin(f)
        if uv_mode == 'field':
            W, Hh = 3 * FIELD_T, 2 * FIELD_T
            px = tc * FIELD_T + FIELD_PAD + s * (FIELD_T - 2 * FIELD_PAD)
            py = tr * FIELD_T + FIELD_PAD + t * (FIELD_T - 2 * FIELD_PAD)
            U, V = px / W, py / Hh
        else:
            pad = 8.0 / 2048
            tile = 1.0 / 3
            U = tc * tile + pad + s * (tile - 2 * pad)
            V = (1.0 / 6) + tr * tile + pad + t * (tile - 2 * pad)
        uv = np.stack([U, V], -1).reshape(-1, 2)
        idx = np.arange((N + 1) ** 2).reshape(N + 1, N + 1)
        q = np.stack([idx[:-1, :-1], idx[1:, :-1], idx[1:, 1:], idx[:-1, 1:]], -1).reshape(-1, 4)
        faces.append(q + vbase)
        uvs.append(uv[q.ravel()])
        vbase += (N + 1) ** 2
    V = np.vstack(verts)
    F = np.vstack(faces)
    UV = np.vstack(uvs)
    rad = np.full(len(V), radius)
    if disp_fn is not None:
        rad = rad + disp_fn(V)
    obj = H.mesh_from_arrays(name, V * rad[:, None], F, col=col, uvs=UV)
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=1e-7)
    bm.to_mesh(obj.data)
    bm.free()
    H.shade_smooth(obj)
    return obj


def build_field_images(lay, vdir, review):
    cache = os.path.join(review, "ball_fields_cache.npz")
    W, Hh = 3 * FIELD_T, 2 * FIELD_T
    if os.path.exists(cache):
        z = np.load(cache)
        albedo, data = z["albedo"], z["data"]
        print("[fields] loaded cache", cache)
    else:
        albedo = np.zeros((Hh, W, 4), np.float32)
        data = np.zeros((Hh, W, 4), np.float32)
        for f, (nrm, rt, up) in enumerate(FACES):
            nrm, rt, up = map(np.array, (nrm, rt, up))
            tc, tr = tile_origin(f)
            pix = (np.arange(FIELD_T) + 0.5 - FIELD_PAD) / (FIELD_T - 2 * FIELD_PAD)
            a = (pix * 2 - 1) * np.pi / 4
            A, B = np.meshgrid(a, a, indexing='xy')  # rows = up (B), cols = right (A)
            d = nrm + np.tan(A)[..., None] * rt + np.tan(B)[..., None] * up
            d = (d / np.linalg.norm(d, axis=-1, keepdims=True)).reshape(-1, 3)
            alb, h, sd, gl, _ = ball_fields(d, lay, vdir)
            ys, xs = tr * FIELD_T, tc * FIELD_T
            albedo[ys:ys + FIELD_T, xs:xs + FIELD_T, :3] = alb.reshape(FIELD_T, FIELD_T, 3)
            albedo[ys:ys + FIELD_T, xs:xs + FIELD_T, 3] = 1
            data[ys:ys + FIELD_T, xs:xs + FIELD_T, 0] = h.reshape(FIELD_T, FIELD_T)
            data[ys:ys + FIELD_T, xs:xs + FIELD_T, 1] = sd.reshape(FIELD_T, FIELD_T)
            data[ys:ys + FIELD_T, xs:xs + FIELD_T, 2] = gl.reshape(FIELD_T, FIELD_T)
            data[ys:ys + FIELD_T, xs:xs + FIELD_T, 3] = 1
            print(f"[fields] tile {f} done")
        np.savez_compressed(cache, albedo=albedo, data=data)
    imgs = []
    for nm, arr, cs in (("IMG_BallField_Albedo", albedo, 'Linear Rec.709'), ("IMG_BallField_Data", data, 'Non-Color')):
        img = bpy.data.images.new(nm, W, Hh, alpha=False, float_buffer=True)
        try:
            img.colorspace_settings.name = cs
        except TypeError:
            img.colorspace_settings.name = 'Linear Rec.709' if cs != 'Non-Color' else 'Non-Color'
        img.pixels.foreach_set(arr.ravel())
        img.pack()
        imgs.append(img)
    return imgs


def ball_material(img_alb, img_data):
    """Thermally bonded TPU skin: field albedo + grass stains + scuffs + seam dirt; varied roughness;
    thin clear coat; bump = seam crease + ink lips + valve + Voronoi micro-pebble grain."""
    mat = H.new_material("MAT_MatchBall_TPU", roughness=0.42, specular=0.5, coat=0.22, coat_roughness=0.16)
    nt = mat.node_tree
    b = H.bsdf_of(mat)
    uv = H.nd(nt, "ShaderNodeUVMap", (-1800, 200))
    ta = H.nd(nt, "ShaderNodeTexImage", (-1500, 400))
    ta.image = img_alb
    ta.interpolation = 'Cubic'
    td = H.nd(nt, "ShaderNodeTexImage", (-1500, 0))
    td.image = img_data
    td.interpolation = 'Cubic'
    H.lk(nt, uv.outputs[0], ta.inputs[0])
    H.lk(nt, uv.outputs[0], td.inputs[0])
    sep = H.nd(nt, "ShaderNodeSeparateColor", (-1250, 0))
    H.lk(nt, td.outputs['Color'], sep.inputs[0])
    height, seam, gloss = sep.outputs[0], sep.outputs[1], sep.outputs[2]
    co = H.texcoord(nt, 'Object', (-2000, -400))
    # grass stains: large soft patches, yellow-green, multiplied (translucent chlorophyll)
    n_st = H.noise(nt, co, 9.0, 6, 0.62, (-1500, -400))
    st = H.map_range(nt, n_st.outputs['Fac'], 0.52, 0.72, 0.0, 0.7, (-1250, -400))
    n_st2 = H.noise(nt, co, 55.0, 4, 0.6, (-1500, -650))
    st2 = H.map_range(nt, n_st2.outputs['Fac'], 0.35, 0.7, 0.3, 1.0, (-1250, -650))
    st = H.math_node(nt, 'MULTIPLY', st, st2, (-1050, -500), clamp=True)
    col = H.mix_rgb(nt, st, ta.outputs['Color'], (0.38, 0.47, 0.20, 1), 'MULTIPLY', (-900, 400))
    # scuffs: abrasion streaks, greyer + rougher
    mp = H.nd(nt, "ShaderNodeMapping", (-1700, -900))
    mp.inputs['Scale'].default_value = (90, 14, 90)
    mp.inputs['Rotation'].default_value = (0.4, 0.9, 0.2)
    H.lk(nt, co, mp.inputs['Vector'])
    n_sc = H.noise(nt, mp.outputs[0], 1.0, 5, 0.6, (-1500, -900))
    sc = H.map_range(nt, n_sc.outputs['Fac'], 0.62, 0.76, 0.0, 1.0, (-1250, -900))
    n_scm = H.noise(nt, co, 6.0, 3, 0.5, (-1500, -1150))
    scm = H.map_range(nt, n_scm.outputs['Fac'], 0.45, 0.62, 0.0, 1.0, (-1250, -1150))
    sc = H.math_node(nt, 'MULTIPLY', sc, scm, (-1050, -1000), clamp=True)
    col = H.mix_rgb(nt, H.math_node(nt, 'MULTIPLY', sc, 0.5, (-950, -1000)), col, (0.52, 0.50, 0.46, 1), 'MIX',
                    (-750, 300))
    # seam dirt
    sd = H.math_node(nt, 'MULTIPLY', seam, 0.75, (-1050, 100))
    col = H.mix_rgb(nt, sd, col, (0.30, 0.27, 0.22, 1), 'MULTIPLY', (-600, 300))
    # subtle panel-to-panel tonal variation (separately cut TPU panels)
    n_v = H.noise(nt, co, 3.0, 2, 0.5, (-900, 700))
    var = H.map_range(nt, n_v.outputs['Fac'], 0.3, 0.7, 0.96, 1.03, (-700, 700))
    cv = H.nd(nt, "ShaderNodeCombineColor", (-550, 700))
    for i in range(3):
        H.lk(nt, var, cv.inputs[i])
    col = H.mix_rgb(nt, 1.0, col, cv.outputs[0], 'MULTIPLY', (-400, 400))
    H.lk(nt, col, b.inputs['Base Color'])
    # roughness: PU 0.44, ink 0.33, rubber valve 0.62; +seam +stains +scuffs; micro smudge variation
    r_gl = H.nd(nt, "ShaderNodeMapRange", (-1000, -200))
    r_gl.interpolation_type = 'LINEAR'
    r_gl.clamp = False
    H.lk(nt, gloss, r_gl.inputs['Value'])
    r_gl.inputs['From Min'].default_value, r_gl.inputs['From Max'].default_value = 0.0, 0.5
    r_gl.inputs['To Min'].default_value, r_gl.inputs['To Max'].default_value = 0.44, 0.33
    rough = r_gl.outputs[0]
    valve_r = H.map_range(nt, gloss, 0.75, 1.0, 0.0, 0.40, (-1000, -300))
    rough = H.math_node(nt, 'ADD', rough, valve_r, (-850, -250))
    rough = H.math_node(nt, 'ADD', rough, H.math_node(nt, 'MULTIPLY', seam, 0.22, (-950, -150)), (-750, -250))
    rough = H.math_node(nt, 'ADD', rough, H.math_node(nt, 'MULTIPLY', st, 0.15, (-950, -450)), (-650, -250))
    rough = H.math_node(nt, 'ADD', rough, H.math_node(nt, 'MULTIPLY', sc, 0.22, (-950, -550)), (-550, -250))
    n_sm = H.noise(nt, co, 25.0, 6, 0.7, (-900, -1300))
    smv = H.map_range(nt, n_sm.outputs['Fac'], 0.3, 0.7, -0.05, 0.05, (-700, -1300))
    rough = H.math_node(nt, 'ADD', rough, smv, (-450, -250), clamp=True)
    H.lk(nt, rough, b.inputs['Roughness'])
    # bump: seam crease + ink + valve (height map) and micro-pebble grain (Voronoi domes, ~0.9 mm cells)
    vor = H.nd(nt, "ShaderNodeTexVoronoi", (-1500, -1500))
    vor.feature = 'F1'
    vor.inputs['Scale'].default_value = 1150.0
    vor.inputs['Randomness'].default_value = 0.9
    H.lk(nt, co, vor.inputs['Vector'])
    peb = H.math_node(nt, 'POWER', vor.outputs['Distance'], 2.0, (-1250, -1500))
    peb = H.math_node(nt, 'SUBTRACT', 1.0, peb, (-1100, -1500))
    peb = H.math_node(nt, 'MULTIPLY', peb, 0.055, (-950, -1500))
    # pebble flattened where ink is printed, and absent in the seam floor
    pk = H.math_node(nt, 'SUBTRACT', 1.0, H.math_node(nt, 'MULTIPLY', gloss, 0.8, (-1100, -1650)), (-950, -1650))
    peb = H.math_node(nt, 'MULTIPLY', peb, pk, (-800, -1550))
    htot = H.math_node(nt, 'ADD', height, peb, (-650, -1200))
    bn = H.bump(nt, htot, 0.0008, 1.0, loc=(-400, -1000))
    H.lk(nt, bn, b.inputs['Normal'])
    try:
        H.lk(nt, bn, b.inputs['Coat Normal'])
    except KeyError:
        pass
    return mat


def pillow_disp(V, lay):
    _, d, *_ = panel_query(V, lay)
    return -0.00042 * (1 - smoothstep(0, 6.5, d))


# ----------------------------------------------------------------------------------------------------------------
# Studio + turf plinth
# ----------------------------------------------------------------------------------------------------------------

def build_studio(scene, ball_center):
    env = H.get_collection("Environment")
    # cyclorama sweep (floor + curved wall), charcoal: explicit profile in YZ
    ys, zs = [-3.0], [0.0]
    for i in range(25):
        a = i / 24 * math.pi / 2
        ys.append(1.0 + 0.9 * math.sin(a))
        zs.append(0.9 - 0.9 * math.cos(a))
    ys.append(1.9)
    zs.append(3.0)
    verts, faces = [], []
    for x in (-4.0, 4.0):
        for y, z in zip(ys, zs):
            verts.append((x, y, z - 0.12))
    m = len(ys)
    for i in range(m - 1):
        faces.append((i, i + 1, m + i + 1, m + i))
    cyc = H.mesh_from_arrays("Studio_Cyclorama", np.array(verts), np.array(faces), col=env)
    H.shade_smooth(cyc)
    mat = H.new_material("MAT_Studio_Backdrop", base_color=(0.030, 0.031, 0.033, 1), roughness=0.85)
    nt = mat.node_tree
    nn = H.noise(nt, H.texcoord(nt, 'Object'), 4.0, 3, 0.5, (-600, 0))
    H.lk(nt, H.map_range(nt, nn.outputs['Fac'], 0.3, 0.7, 0.78, 0.92, (-400, 0)), H.bsdf_of(mat).inputs['Roughness'])
    cyc.data.materials.append(mat)

    # plinth: bevelled block, satin graphite paint
    pl = H.box("Studio_Plinth", (0, 0, -0.06), (0.33, 0.33, 0.06), col=env)
    H.add_bevel(pl, 0.006, 3)
    pm = H.layered_metal("MAT_Plinth_Paint", (0.045, 0.046, 0.048), 0.55, rough_var=0.06, scratch=0.25, grime=0.2,
                         metallic=0.0)
    pl.data.materials.append(pm)
    # rubber crumb infill bed
    inf = H.box("Turf_Infill", (0, 0, 0.004), (0.315, 0.315, 0.004), col=env)
    im = H.new_material("MAT_Turf_Infill", base_color=(0.018, 0.017, 0.016, 1), roughness=0.8)
    nt = im.node_tree
    vor = H.nd(nt, "ShaderNodeTexVoronoi", (-700, -200))
    vor.inputs['Scale'].default_value = 420
    H.lk(nt, H.texcoord(nt, 'Object'), vor.inputs['Vector'])
    H.lk(nt, H.bump(nt, vor.outputs['Distance'], 0.0012, 1.0, loc=(-300, -200)), H.bsdf_of(im).inputs['Normal'])
    cmix = H.mix_rgb(nt, H.map_range(nt, vor.outputs['Color'], 0.0, 1.0, 0.0, 1.0, (-500, 100)),
                     (0.012, 0.012, 0.012, 1), (0.05, 0.08, 0.03, 1), 'MIX', (-250, 100))
    H.lk(nt, cmix, H.bsdf_of(im).inputs['Base Color'])
    inf.data.materials.append(im)
    # turf fibres (artificial: monofilament ribbons ~1.1 mm wide, 30-42 mm pile)
    tm = H.grass_material("MAT_Turf_Fibre", natural=False)
    g = H.grass_patch("Turf_Fibres", 0.62, 0.62, 52000, length=(0.030, 0.042), width=0.0016, seed=11, col=env,
                      center=(0, 0, 0.0), lean=0.55, segments=3, avoid_sphere=(ball_center, R + 0.0004))
    g.data.materials.append(tm)
    return env


def build_lights(scene):
    lc = H.get_collection("Lights")
    H.world_studio_hdri(scene, strength=0.22, rot_deg=40, tint=(0.95, 0.97, 1.0))
    # key raked from the side (form + seam relief), weak fill, strong rim to cut the top from the backdrop
    H.area_light("LGT_Key_Softbox", (-1.25, -0.35, 0.95), (0, 0, 0.12), 0.8, 110, kelvin=5600, col=lc, size_y=0.5)
    H.area_light("LGT_Rim_Strip", (0.55, 1.10, 0.75), (0, 0, 0.14), 0.25, 110, kelvin=6200, col=lc, size_y=1.2)
    H.area_light("LGT_Fill", (1.3, -1.1, 0.30), (0, 0, 0.1), 1.6, 4, kelvin=5000, col=lc)
    H.area_light("LGT_Backdrop_Wash", (0.0, 0.6, 1.6), (0, 1.8, 0.4), 1.5, 60, kelvin=5200, col=lc)


# ----------------------------------------------------------------------------------------------------------------

def stage_build(a):
    scene = H.reset_scene()
    H.setup_cycles(scene, samples=a["samples"], threads=a["threads"])
    lay = ti_layout()
    vdir = valve_dir(lay)
    model = H.get_collection("Model_MatchBall")
    img_alb, img_data = build_field_images(lay, vdir, a["review"])
    mat = ball_material(img_alb, img_data)
    hi = cube_sphere("Ball_High", N_HIGH, R, 'field', model, disp_fn=lambda V: pillow_disp(V, lay))
    hi.data.materials.append(mat)
    lo = cube_sphere("Ball_Low", N_LOW, R, 'game', model)
    lo.data.materials.append(H.new_material("M_MatchBall", base_color=(0.8, 0.8, 0.8, 1), roughness=0.4))
    lo.hide_render = True
    print(f"[build] Ball_High tris={H.tri_count(hi)} Ball_Low tris={H.tri_count(lo)}")
    # place ball on the turf: rotate so graphics read well, valve towards the macro camera side
    rot = Euler((0.35, -0.55, 0.95))
    center = Vector((0, 0, 0.0055 + R))
    for o in (hi, lo):
        o.rotation_euler = rot
        o.location = center
    vw = rot.to_matrix() @ Vector(vdir)
    scene["valve_world"] = list(center + vw * R)
    scene["valve_normal"] = list(vw)
    build_studio(scene, tuple(center))
    build_lights(scene)
    H.verify_bounds(hi)
    H.verify_bounds("Studio_Plinth")
    H.verify_bounds("Turf_Fibres")
    H.save_blend(os.path.join(a["review"], "match_ball_pro.blend"))


def cameras(scene):
    cc = H.get_collection("Cameras")
    c = Vector((0, 0, 0.0055 + R))
    hero = H.add_camera("CAM_Hero", (0.62, -1.02, 0.43), (0.0, 0.02, 0.105), lens=85, fstop=5.6,
                        focus_target=(0.03, -0.06, 0.13), col=cc)
    vw = Vector(scene["valve_world"])
    vn = Vector(scene["valve_normal"])
    # macro: 100 mm, 0.30 m from the valve, slightly off-axis so the seam relief rakes in the key light
    side = vn.cross(Vector((0, 0, 1))).normalized()
    cam_pos = vw + vn * 0.30 + side * 0.06 + Vector((0, 0, 0.05))
    macro = H.add_camera("CAM_Macro", tuple(cam_pos), tuple(vw + side * 0.012), lens=100, fstop=8.0,
                         focus_target=tuple(vw), col=cc)
    return hero, macro, c


def stage_render(a):
    bpy.ops.wm.open_mainfile(filepath=os.path.join(a["review"], "match_ball_pro.blend"))
    scene = bpy.context.scene
    H.setup_cycles(scene, samples=a["samples"], threads=a["threads"])
    hero, macro, c = cameras(scene)
    H.render_still(scene, hero, os.path.join(a["review"], "ball_hero.png"))
    H.render_still(scene, macro, os.path.join(a["review"], "ball_macro.png"))
    H.save_blend(os.path.join(a["review"], "match_ball_pro.blend"))


def stage_bake(a):
    bpy.ops.wm.open_mainfile(filepath=os.path.join(a["review"], "match_ball_pro.blend"))
    scene = bpy.context.scene
    H.setup_cycles(scene, samples=16, threads=a["threads"])
    hi, lo = bpy.data.objects["Ball_High"], bpy.data.objects["Ball_Low"]
    # bake at the origin, unrotated: identical result, keeps the low-poly transform clean
    saved = [(o, o.location.copy(), o.rotation_euler.copy()) for o in (hi, lo)]
    for o in (hi, lo):
        o.location = (0, 0, 0)
        o.rotation_euler = (0, 0, 0)
    maps = H.bake_maps([hi], lo, ART, "MatchBall", size=a["bake_size"], extrusion=0.003, max_ray=0.006,
                       ao_samples=64)
    for o, l, r in saved:
        o.location, o.rotation_euler = l, r
    scene["bake_maps"] = str(maps)
    H.save_blend(os.path.join(a["review"], "match_ball_pro.blend"))


def stage_export(a):
    bpy.ops.wm.open_mainfile(filepath=os.path.join(a["review"], "match_ball_pro.blend"))
    scene = bpy.context.scene
    lo = bpy.data.objects["Ball_Low"]
    ex = lo.copy()
    ex.data = lo.data.copy()
    scene.collection.objects.link(ex)
    ex.name = "MatchBall_Pro"
    ex.data.name = "MatchBall_Pro_Mesh"
    ex.location = (0, 0, 0)
    ex.rotation_euler = (0, 0, 0)
    ex.data.transform(Matrix.Scale(0.5 / R, 4))
    H.triangulate(ex)
    H.shade_smooth(ex)
    ex.data.materials.clear()
    ex.data.materials.append(bpy.data.materials.get("M_MatchBall"))
    b = H.verify_bounds(ex)
    print(f"[export] diameter X={b['x'][1] - b['x'][0]:.4f} Y={b['y'][1] - b['y'][0]:.4f} Z={b['z'][1] - b['z'][0]:.4f}")
    path = H.export_fbx(ex, os.path.join(ART, "MatchBall_Pro.fbx"))
    bpy.data.objects.remove(ex)
    rep = H.verify_fbx(path)
    import json
    with open(os.path.join(a["review"], "ball_export_report.json"), "w") as f:
        json.dump(rep, f, indent=2)
    # bake check render: low-poly + baked maps in the hero setup
    maps = {k: os.path.join(ART, f"MatchBall_{k}.png") for k in ("Albedo", "Normal", "Roughness", "AO")}
    pm = H.baked_preview_material("MAT_BakeCheck", maps)
    hi = bpy.data.objects["Ball_High"]
    hi.hide_render = True
    lo.hide_render = False
    lo.data.materials[0] = pm
    H.setup_cycles(scene, samples=48, threads=a["threads"])
    H.render_still(scene, bpy.data.objects["CAM_Hero"], os.path.join(a["review"], "ball_lowpoly_bakecheck.png"))


if __name__ == "__main__":
    args = parse_args()
    os.makedirs(args["review"], exist_ok=True)
    st = args["stage"]
    for name, fn in (("build", stage_build), ("render", stage_render), ("bake", stage_bake), ("export", stage_export)):
        if st in ("all", name) or name in st.split(","):
            print(f"===== stage {name} =====")
            fn(args)
