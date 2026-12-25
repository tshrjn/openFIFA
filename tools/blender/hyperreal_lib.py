# SPDX-License-Identifier: AGPL-3.0-or-later
"""Shared helpers for the hyperreal prop pipeline (headless Blender 5.2, Cycles CPU).

Used by build_stadium_hero_props.py. Covers:
  * scene / Cycles / AgX setup and a numpy post pass (grain + vignette, no compositor API dependency)
  * blender-assembly helpers: size=2 boxes, make_beam, swept tubes with mitred corners, verify_bounds/overlap, audit
  * Principled material + node helpers (Blender 4.x/5.x socket names)
  * high->low Cycles baking (albedo / roughness / metallic via emission rewiring, tangent normal, AO)
  * Unity FBX export (-Z forward, Y up, FBX_SCALE_ALL, baked space transform) and re-import verification
  * a numpy grass-blade generator for photo plinths / pitch dressing

Units are metres, Blender Z-up.
"""
import math
import os
import random

import bmesh
import bpy
import numpy as np
from mathutils import Matrix, Vector

# ----------------------------------------------------------------------------------------------------------------
# Scene / render
# ----------------------------------------------------------------------------------------------------------------


def reset_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    s = bpy.context.scene
    s.unit_settings.system = 'METRIC'
    s.unit_settings.scale_length = 1.0
    return s


def setup_cycles(scene, res=(960, 540), samples=64, threads=6, exposure=0.0, look='AgX - Medium High Contrast'):
    scene.render.engine = 'CYCLES'
    scene.cycles.device = 'CPU'
    scene.cycles.samples = samples
    scene.cycles.use_adaptive_sampling = True
    scene.cycles.adaptive_threshold = 0.02
    scene.cycles.use_denoising = True
    scene.cycles.denoiser = 'OPENIMAGEDENOISE'
    try:
        scene.cycles.denoising_input_passes = 'RGB_ALBEDO_NORMAL'
    except Exception:
        pass
    scene.cycles.max_bounces = 8
    scene.cycles.glossy_bounces = 4
    scene.cycles.transmission_bounces = 8
    scene.cycles.transparent_max_bounces = 16
    scene.cycles.sample_clamp_indirect = 10.0
    scene.cycles.blur_glossy = 0.5
    scene.render.threads_mode = 'FIXED'
    scene.render.threads = threads
    scene.render.resolution_x, scene.render.resolution_y = res
    scene.render.resolution_percentage = 100
    scene.render.film_transparent = False
    scene.view_settings.view_transform = 'AgX'
    for lk in (look, look.replace('AgX - ', '')):
        try:
            scene.view_settings.look = lk
            break
        except TypeError:
            continue
    scene.view_settings.exposure = exposure
    scene.render.image_settings.file_format = 'PNG'
    scene.render.image_settings.color_depth = '8'


def get_collection(name, parent=None):
    col = bpy.data.collections.get(name)
    if col is None:
        col = bpy.data.collections.new(name)
        (parent or bpy.context.scene.collection).children.link(col)
    return col


def link(obj, col):
    for c in list(obj.users_collection):
        c.objects.unlink(obj)
    col.objects.link(obj)
    return obj


def add_camera(name, loc, target, lens=85.0, fstop=4.0, focus_target=None, col=None, sensor=36.0):
    cam_data = bpy.data.cameras.new(name)
    cam = bpy.data.objects.new(name, cam_data)
    (col or bpy.context.scene.collection).objects.link(cam)
    cam.location = Vector(loc)
    direction = Vector(target) - Vector(loc)
    cam.rotation_euler = direction.to_track_quat('-Z', 'Y').to_euler()
    cam_data.lens = lens
    cam_data.sensor_width = sensor
    cam_data.clip_start = 0.01
    cam_data.clip_end = 500
    cam_data.dof.use_dof = True
    cam_data.dof.aperture_fstop = fstop
    cam_data.dof.aperture_blades = 7
    empty = bpy.data.objects.new(name + "_Focus", None)
    (col or bpy.context.scene.collection).objects.link(empty)
    empty.location = Vector(focus_target if focus_target is not None else target)
    cam_data.dof.focus_object = empty
    return cam


def area_light(name, loc, target, size, power, kelvin=5600, col=None, size_y=None):
    ld = bpy.data.lights.new(name, 'AREA')
    ld.energy = power
    ld.size = size
    if size_y:
        ld.shape = 'RECTANGLE'
        ld.size_y = size_y
    ld.color = kelvin_rgb(kelvin)
    lo = bpy.data.objects.new(name, ld)
    (col or bpy.context.scene.collection).objects.link(lo)
    lo.location = Vector(loc)
    lo.rotation_euler = (Vector(target) - Vector(loc)).to_track_quat('-Z', 'Y').to_euler()
    return lo


def sun_light(name, elevation_deg, azimuth_deg, strength, angle_deg=0.55, kelvin=5500, col=None):
    ld = bpy.data.lights.new(name, 'SUN')
    ld.energy = strength
    ld.angle = math.radians(angle_deg)
    ld.color = kelvin_rgb(kelvin)
    lo = bpy.data.objects.new(name, ld)
    (col or bpy.context.scene.collection).objects.link(lo)
    el, az = math.radians(elevation_deg), math.radians(azimuth_deg)
    d = Vector((math.cos(el) * math.sin(az), -math.cos(el) * math.cos(az), math.sin(el)))  # direction TO the sun
    lo.rotation_euler = (-d).to_track_quat('-Z', 'Y').to_euler()
    return lo


def kelvin_rgb(k):
    """Approximate blackbody colour (linear, normalised) for light colours."""
    t = k / 100.0
    if t <= 66:
        r = 255
        g = 99.4708025861 * math.log(t) - 161.1195681661
        b = 0 if t <= 19 else 138.5177312231 * math.log(t - 10) - 305.0447927307
    else:
        r = 329.698727446 * ((t - 60) ** -0.1332047592)
        g = 288.1221695283 * ((t - 60) ** -0.0755148492)
        b = 255
    c = [max(0, min(255, v)) / 255.0 for v in (r, g, b)]
    c = [v ** 2.2 for v in c]
    m = max(c)
    return tuple(v / m for v in c)


def world_sky(scene, sun_elev_deg=38, sun_rot_deg=40, strength=1.0, hdri_mix=None):
    w = bpy.data.worlds.new("WLD_Sky")
    scene.world = w
    nt = w.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputWorld")
    bg = nt.nodes.new("ShaderNodeBackground")
    sky = nt.nodes.new("ShaderNodeTexSky")
    for st in ('MULTIPLE_SCATTERING', 'SINGLE_SCATTERING', 'HOSEK_WILKIE'):
        try:
            sky.sky_type = st
            break
        except TypeError:
            continue
    try:
        sky.sun_elevation = math.radians(sun_elev_deg)
        sky.sun_rotation = math.radians(sun_rot_deg)
        sky.sun_disc = False
        sky.altitude = 50
        sky.aerosol_density = 1.6
    except Exception as e:
        print("[warn] sky props", e)
    nt.links.new(sky.outputs[0], bg.inputs[0])
    bg.inputs[1].default_value = strength
    nt.links.new(bg.outputs[0], out.inputs[0])
    return w


def world_studio_hdri(scene, strength=0.35, rot_deg=0.0, name='studio.exr', tint=(1, 1, 1)):
    bdir = os.path.dirname(bpy.app.binary_path)
    ver = f"{bpy.app.version[0]}.{bpy.app.version[1]}"
    path = os.path.join(bdir, ver, "datafiles", "studiolights", "world", name)
    w = bpy.data.worlds.new("WLD_Studio")
    scene.world = w
    nt = w.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputWorld")
    bg = nt.nodes.new("ShaderNodeBackground")
    tc = nt.nodes.new("ShaderNodeTexCoord")
    mp = nt.nodes.new("ShaderNodeMapping")
    mp.inputs['Rotation'].default_value[2] = math.radians(rot_deg)
    env = nt.nodes.new("ShaderNodeTexEnvironment")
    if os.path.exists(path):
        env.image = bpy.data.images.load(path)
    mix = nt.nodes.new("ShaderNodeMix")
    mix.data_type = 'RGBA'
    mix.blend_type = 'MULTIPLY'
    mix.inputs['Factor'].default_value = 1.0
    mix.inputs['B'].default_value = (*tint, 1)
    nt.links.new(tc.outputs['Generated'], mp.inputs['Vector'])
    nt.links.new(mp.outputs[0], env.inputs[0])
    nt.links.new(env.outputs[0], mix.inputs['A'])
    nt.links.new(mix.outputs['Result'], bg.inputs[0])
    bg.inputs[1].default_value = strength
    nt.links.new(bg.outputs[0], out.inputs[0])
    return w


def render_still(scene, cam, path, samples=None, post=True, grain=0.010, vignette=0.10):
    scene.camera = cam
    if samples:
        scene.cycles.samples = samples
    os.makedirs(os.path.dirname(path), exist_ok=True)
    scene.render.filepath = path
    bpy.ops.render.render(write_still=True)
    if post:
        post_photo(path, grain=grain, vignette=vignette)
    print(f"[render] {path} exists={os.path.exists(path)}")
    return path


def post_photo(path, grain=0.010, vignette=0.10, seed=7):
    """Film-style finish on the AgX output: luminance-weighted grain + gentle optical vignette."""
    img = bpy.data.images.load(path, check_existing=False)
    w, h = img.size
    px = np.empty(w * h * 4, dtype=np.float32)
    img.pixels.foreach_get(px)
    px = px.reshape(h, w, 4)
    rgb = px[..., :3]
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    r = np.sqrt(((xx - w / 2) / (w / 2)) ** 2 + ((yy - h / 2) / (h / 2)) ** 2) / math.sqrt(2)
    vig = 1.0 - vignette * np.clip(r, 0, 1) ** 2.2
    rgb *= vig[..., None]
    rng = np.random.default_rng(seed)
    lum = rgb.mean(axis=2, keepdims=True)
    n = rng.normal(0, 1, (h, w, 1)).astype(np.float32)
    # slightly coarser than 1px grain: average with a shifted copy
    n = 0.6 * n + 0.4 * np.roll(n, 1, axis=1)
    rgb += grain * n * (0.35 + 0.65 * np.sqrt(np.clip(lum, 0, 1)))
    px[..., :3] = np.clip(rgb, 0, 1)
    img.pixels.foreach_set(px.ravel())
    img.filepath_raw = path
    img.file_format = 'PNG'
    img.save()
    bpy.data.images.remove(img)


# ----------------------------------------------------------------------------------------------------------------
# Geometry (blender-assembly rules)
# ----------------------------------------------------------------------------------------------------------------


def mesh_from_bm(name, bm, col=None):
    me = bpy.data.meshes.new(name + "_Mesh")
    bm.to_mesh(me)
    bm.free()
    obj = bpy.data.objects.new(name, me)
    (col or bpy.context.scene.collection).objects.link(obj)
    return obj


def mesh_from_arrays(name, verts, faces, col=None, uvs=None):
    """verts: (N,3) array; faces: list of index tuples or (M,k) array; uvs: per-loop (L,2) array."""
    me = bpy.data.meshes.new(name + "_Mesh")
    verts = np.asarray(verts, dtype=np.float32)
    faces = np.asarray(faces, dtype=np.int32)
    k = faces.shape[1]
    me.vertices.add(len(verts))
    me.vertices.foreach_set("co", verts.ravel())
    me.loops.add(faces.size)
    me.loops.foreach_set("vertex_index", faces.ravel())
    me.polygons.add(len(faces))
    me.polygons.foreach_set("loop_start", np.arange(0, faces.size, k, dtype=np.int32))
    me.polygons.foreach_set("loop_total", np.full(len(faces), k, dtype=np.int32))
    if uvs is not None:
        uvl = me.uv_layers.new(name="UVMap")
        uvl.data.foreach_set("uv", np.asarray(uvs, dtype=np.float32).ravel())
    me.update(calc_edges=True)
    me.validate()
    obj = bpy.data.objects.new(name, me)
    (col or bpy.context.scene.collection).objects.link(obj)
    return obj


def box(name, center, half, col=None, bevel=None):
    """size=2 cube: scale == half-extent (blender-assembly Rule 1). Scale applied immediately (Rule 3)."""
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=2.0)
    bmesh.ops.scale(bm, vec=Vector(half), verts=bm.verts)
    bmesh.ops.translate(bm, vec=Vector(center), verts=bm.verts)
    obj = mesh_from_bm(name, bm, col)
    if bevel:
        add_bevel(obj, bevel[0], bevel[1] if len(bevel) > 1 else 2)
    return obj


def make_beam(name, start, end, hw=0.012, hh=0.010, col=None, up=None):
    """Rectangular beam from start to end built from explicit vertices (blender-assembly Rule 2)."""
    s, e = Vector(start), Vector(end)
    f = e - s
    if f.length < 1e-6:
        return None
    f.normalize()
    u0 = Vector(up) if up is not None else (Vector((0, 0, 1)) if abs(f.z) < 0.99 else Vector((1, 0, 0)))
    r = f.cross(u0).normalized()
    upv = r.cross(f).normalized()
    bm = bmesh.new()
    vs = []
    for base in (s, e):
        for sx, sy in ((-1, -1), (1, -1), (1, 1), (-1, 1)):
            vs.append(bm.verts.new(base + r * hw * sx + upv * hh * sy))
    for fc in ((0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7), (0, 3, 2, 1), (4, 5, 6, 7)):
        bm.faces.new([vs[i] for i in fc])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    return mesh_from_bm(name, bm, col)


def _frames(pts, side=None):
    """Tangents, normals, binormals along a polyline. side: fixed binormal for planar paths; else parallel transport."""
    P = [Vector(p) for p in pts]
    n = len(P)
    T = []
    for i in range(n):
        if i == 0:
            t = P[1] - P[0]
        elif i == n - 1:
            t = P[-1] - P[-2]
        else:
            a = (P[i] - P[i - 1]).normalized()
            b = (P[i + 1] - P[i]).normalized()
            t = a + b
            if t.length < 1e-6:
                t = b
        T.append(t.normalized())
    B, N = [], []
    if side is not None:
        sv = Vector(side).normalized()
        for t in T:
            b = (sv - t * sv.dot(t)).normalized()
            B.append(b)
            N.append(b.cross(t).normalized())
    else:
        ref = Vector((0, 0, 1)) if abs(T[0].z) < 0.9 else Vector((1, 0, 0))
        b = T[0].cross(ref).normalized()
        for i, t in enumerate(T):
            if i > 0:
                b = b - t * b.dot(t)
                if b.length < 1e-6:
                    b = t.orthogonal()
                b.normalize()
            B.append(b.copy())
            N.append(b.cross(t).normalized())
    # mitre scale: compensate the cross-section at corners so wall thickness stays constant
    S = []
    for i in range(n):
        if 0 < i < n - 1:
            seg = (P[i + 1] - P[i]).normalized()
            S.append(1.0 / max(0.3, abs(seg.dot(T[i]))))
        else:
            S.append(1.0)
    return P, T, N, B, S


UV_CHUNK = 0.8   # metres per UV island along swept strips; 0 disables (high-poly render meshes)


def sweep(name, pts, profile, col=None, side=None, cap=True, closed_path=False, radius_fn=None, uv_scale=1.0,
          chunk=None):
    """Sweep a closed 2D profile [(a,b),...] (a along the path normal N, b along binormal B) along pts.
    Corners get mitred rings (profile stretched along the in-plane normal by 1/cos(theta/2)).
    UVs are metric (u = perimeter distance, v = arc length, both * uv_scale) and the strip is cut into separate
    islands every `chunk` metres so long tubes pack tightly; caps get planar UVs from the profile coordinates."""
    chunk = UV_CHUNK if chunk is None else chunk
    P, T, N, B, S = _frames(pts, side)
    m = len(profile)
    bm = bmesh.new()
    rings = []
    for i, (p, n_, b_, s) in enumerate(zip(P, N, B, S)):
        k = radius_fn(i / max(1, len(P) - 1)) if radius_fn else 1.0
        ring = []
        for (a, bb) in profile:
            ring.append(bm.verts.new(p + n_ * (a * k * s) + b_ * (bb * k)))
        rings.append(ring)
    uv_layer = bm.loops.layers.uv.new("UVMap")
    perim = [0.0]
    for j in range(m):
        a0, a1 = profile[j], profile[(j + 1) % m]
        perim.append(perim[-1] + math.hypot(a1[0] - a0[0], a1[1] - a0[1]))
    lengths = [0.0]
    for i in range(1, len(P)):
        lengths.append(lengths[-1] + (P[i] - P[i - 1]).length)
    if closed_path:
        lengths.append(lengths[-1] + (P[0] - P[-1]).length)
    nseg = len(rings) if closed_path else len(rings) - 1
    for i in range(nseg):
        r0, r1 = rings[i], rings[(i + 1) % len(rings)]
        c = int(lengths[i] // chunk) if chunk else 0
        base = c * chunk if chunk else 0.0
        uoff = c * (perim[-1] + 0.05)          # keep chunks apart before packing
        v0 = (lengths[i] - base) * uv_scale
        v1 = (lengths[i + 1] - base) * uv_scale
        for j in range(m):
            j2 = (j + 1) % m
            f = bm.faces.new((r0[j], r0[j2], r1[j2], r1[j]))
            u0 = (perim[j] + uoff) * uv_scale
            u1 = (perim[j + 1] + uoff) * uv_scale
            for loop, uv in zip(f.loops, ((u0, v0), (u1, v0), (u1, v1), (u0, v1))):
                loop[uv_layer].uv = uv
    if cap and not closed_path:
        for ci, ring in enumerate((rings[0], rings[-1])):
            f = bm.faces.new(ring)
            for loop, (a, bb) in zip(f.loops, profile):
                loop[uv_layer].uv = ((a + 10 + ci) * uv_scale, (bb - 10) * uv_scale)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    return mesh_from_bm(name, bm, col)


def densify(pts, step=0.4):
    """Insert points so no polyline segment is longer than `step` (keeps the original corners)."""
    out = [tuple(pts[0])]
    for a, b in zip(pts[:-1], pts[1:]):
        a, b = Vector(a), Vector(b)
        n = max(1, int(math.ceil((b - a).length / step)))
        out += [tuple(a.lerp(b, k / n)) for k in range(1, n + 1)]
    return out


def ellipse_profile(ra, rb, segs):
    return [(ra * math.cos(2 * math.pi * i / segs), rb * math.sin(2 * math.pi * i / segs)) for i in range(segs)]


def rounded_rect_profile(ha, hb, r, segs_per_corner=3):
    pts = []
    for cx, cy, a0 in ((ha - r, hb - r, 0), (-ha + r, hb - r, 90), (-ha + r, -hb + r, 180), (ha - r, -hb + r, 270)):
        for k in range(segs_per_corner + 1):
            a = math.radians(a0 + 90 * k / segs_per_corner)
            pts.append((cx + r * math.cos(a), cy + r * math.sin(a)))
    return pts


def tube(name, a, b, r, segs=16, col=None, cap=True, ring_spacing=0.4):
    """Round tube from point a to point b (bmesh sweep, no Euler rotation). Long tubes get intermediate rings so
    their UV strip can be split into packable islands."""
    a, b = Vector(a), Vector(b)
    n = max(2, int(math.ceil((b - a).length / ring_spacing)) + 1)
    pts = [tuple(a.lerp(b, t)) for t in np.linspace(0, 1, n)]
    return sweep(name, pts, ellipse_profile(r, r, segs), col=col, cap=cap)


def cylinder_z(name, center_xy, z0, z1, r, segs=32, col=None, r_top=None):
    bm = bmesh.new()
    bmesh.ops.create_cone(bm, cap_ends=True, cap_tris=False, segments=segs, radius1=r,
                          radius2=r if r_top is None else r_top, depth=z1 - z0)
    bmesh.ops.translate(bm, vec=Vector((center_xy[0], center_xy[1], (z0 + z1) / 2)), verts=bm.verts)
    return mesh_from_bm(name, bm, col)


def add_bevel(obj, width=0.002, segments=2, angle=30, harden=True):
    m = obj.modifiers.new("Bevel", 'BEVEL')
    m.width = width
    m.segments = segments
    m.limit_method = 'ANGLE'
    m.angle_limit = math.radians(angle)
    m.use_clamp_overlap = True
    try:
        m.harden_normals = harden
    except AttributeError:
        pass
    return m


def add_subsurf(obj, levels=2):
    m = obj.modifiers.new("Subsurf", 'SUBSURF')
    m.levels = levels
    m.render_levels = levels
    return m


def add_weighted_normal(obj):
    m = obj.modifiers.new("WeightedNormal", 'WEIGHTED_NORMAL')
    m.keep_sharp = True
    m.weight = 50
    return m


def shade_smooth(obj, auto_angle=None):
    me = obj.data
    me.polygons.foreach_set("use_smooth", np.ones(len(me.polygons), dtype=bool))
    if auto_angle is not None:
        try:
            me.set_sharp_from_angle(angle=math.radians(auto_angle))
        except Exception:
            pass
    me.update()


def apply_modifiers(obj):
    dg = bpy.context.evaluated_depsgraph_get()
    ev = obj.evaluated_get(dg)
    me = bpy.data.meshes.new_from_object(ev, preserve_all_data_layers=True, depsgraph=dg)
    old = obj.data
    obj.modifiers.clear()
    obj.data = me
    if old.users == 0:
        bpy.data.meshes.remove(old)
    return obj


def join(objs, name):
    """Apply modifiers + transforms, join meshes into one object (keeps material slots)."""
    objs = [o for o in objs if o is not None]
    for o in objs:
        apply_modifiers(o)
        o.data.transform(o.matrix_world)
        o.matrix_world = Matrix.Identity(4)
    bpy.ops.object.select_all(action='DESELECT')
    for o in objs:
        o.select_set(True)
    bpy.context.view_layer.objects.active = objs[0]
    if len(objs) > 1:
        bpy.ops.object.join()
    j = bpy.context.view_layer.objects.active
    j.name = name
    j.data.name = name + "_Mesh"
    return j


def verify_bounds(obj_or_name, quiet=False):
    obj = bpy.data.objects[obj_or_name] if isinstance(obj_or_name, str) else obj_or_name
    dg = bpy.context.evaluated_depsgraph_get()
    ev = obj.evaluated_get(dg)
    me = ev.to_mesh()
    co = np.empty(len(me.vertices) * 3, dtype=np.float64)
    me.vertices.foreach_get("co", co)
    ev.to_mesh_clear()
    co = co.reshape(-1, 3)
    mw = np.array(obj.matrix_world)
    co = co @ mw[:3, :3].T + mw[:3, 3]
    b = {'x': (co[:, 0].min(), co[:, 0].max()), 'y': (co[:, 1].min(), co[:, 1].max()),
         'z': (co[:, 2].min(), co[:, 2].max())}
    if not quiet:
        print(f"  {obj.name:28s} X[{b['x'][0]:+.4f},{b['x'][1]:+.4f}] Y[{b['y'][0]:+.4f},{b['y'][1]:+.4f}] "
              f"Z[{b['z'][0]:+.4f},{b['z'][1]:+.4f}]")
    return b


def verify_overlap(a, b, axis='z', min_overlap=0.005):
    ba, bb = verify_bounds(a, quiet=True), verify_bounds(b, quiet=True)
    ov = min(ba[axis][1], bb[axis][1]) - max(ba[axis][0], bb[axis][0])
    ok = ov >= min_overlap
    an = a if isinstance(a, str) else a.name
    bn = b if isinstance(b, str) else b.name
    print(f"  joint {an} <-> {bn} [{axis.upper()}]: {'OK' if ok else 'GAP WARNING'} ({ov:.4f}m)")
    return ok


def min_surface_gap(a, b, samples=400):
    """Closest distance from sampled verts of a to the surface of b (BVH). <=0.0005 means touching/overlapping."""
    from mathutils.bvhtree import BVHTree
    dg = bpy.context.evaluated_depsgraph_get()
    tb = BVHTree.FromObject(b, dg)
    ea = a.evaluated_get(dg)
    me = ea.to_mesh()
    mw, mbi = a.matrix_world, b.matrix_world.inverted()
    vs = list(me.vertices)
    step = max(1, len(vs) // samples)
    best = 1e9
    for v in vs[::step]:
        p = mbi @ (mw @ v.co)
        hit = tb.find_nearest(p)
        if hit[0] is not None:
            best = min(best, hit[3])
    ea.to_mesh_clear()
    return best


def audit_all(objs=None):
    meshes = sorted(objs or [o for o in bpy.data.objects if o.type == 'MESH'], key=lambda o: o.name)
    ok_all = True
    for o in meshes:
        rot = tuple(round(c, 3) for c in o.rotation_euler)
        scl = tuple(round(c, 3) for c in o.scale)
        ok = rot == (0.0, 0.0, 0.0) and scl == (1.0, 1.0, 1.0)
        ok_all &= ok
        if not ok:
            print(f"  [!!] {o.name:30s} rot={rot} scl={scl}")
    print(f"  transforms clean: {ok_all} ({len(meshes)} meshes)")
    return ok_all


def tri_count(obj):
    dg = bpy.context.evaluated_depsgraph_get()
    ev = obj.evaluated_get(dg)
    me = ev.to_mesh()
    me.calc_loop_triangles()
    n = len(me.loop_triangles)
    ev.to_mesh_clear()
    return n


def triangulate(obj):
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    bmesh.ops.triangulate(bm, faces=bm.faces[:], quad_method='BEAUTY', ngon_method='BEAUTY')
    bm.to_mesh(obj.data)
    bm.free()


# ----------------------------------------------------------------------------------------------------------------
# Materials
# ----------------------------------------------------------------------------------------------------------------

_ALIASES = {
    "base_color": ["Base Color"], "metallic": ["Metallic"], "roughness": ["Roughness"], "ior": ["IOR"],
    "alpha": ["Alpha"], "transmission": ["Transmission Weight"], "subsurface": ["Subsurface Weight"],
    "subsurface_radius": ["Subsurface Radius"], "coat": ["Coat Weight"], "coat_roughness": ["Coat Roughness"],
    "sheen": ["Sheen Weight"], "sheen_roughness": ["Sheen Roughness"], "specular": ["Specular IOR Level"],
    "anisotropic": ["Anisotropic"], "emission_color": ["Emission Color"], "emission_strength": ["Emission Strength"],
}


def new_material(name, **inputs):
    mat = bpy.data.materials.get(name) or bpy.data.materials.new(name)
    nt = mat.node_tree
    bsdf = next(n for n in nt.nodes if n.type == 'BSDF_PRINCIPLED')
    for key, val in inputs.items():
        for sock in _ALIASES.get(key, [key]):
            if sock in bsdf.inputs:
                bsdf.inputs[sock].default_value = val
                break
        else:
            print(f"[warn] {name}: no socket for {key}")
    return mat


def bsdf_of(mat):
    return next(n for n in mat.node_tree.nodes if n.type == 'BSDF_PRINCIPLED')


def nd(nt, type_, loc=(0, 0), **props):
    n = nt.nodes.new(type_)
    n.location = loc
    for k, v in props.items():
        setattr(n, k, v)
    return n


def lk(nt, a, b):
    nt.links.new(a, b)


def math_node(nt, op, a=None, b=None, loc=(0, 0), clamp=False):
    n = nt.nodes.new("ShaderNodeMath")
    n.operation = op
    n.location = loc
    n.use_clamp = clamp
    for i, v in enumerate((a, b)):
        if v is None:
            continue
        if isinstance(v, (int, float)):
            n.inputs[i].default_value = v
        else:
            nt.links.new(v, n.inputs[i])
    return n.outputs[0]


def mix_rgb(nt, fac, a, b, blend='MIX', loc=(0, 0)):
    n = nt.nodes.new("ShaderNodeMix")
    n.data_type = 'RGBA'
    n.blend_type = blend
    n.location = loc
    for sock, v in (("Factor", fac), ("A", a), ("B", b)):
        s = n.inputs[sock] if sock == "Factor" else next(i for i in n.inputs if i.name == sock and i.type == 'RGBA')
        if isinstance(v, (int, float)):
            s.default_value = v
        elif isinstance(v, tuple):
            s.default_value = v if len(v) == 4 else (*v, 1)
        else:
            nt.links.new(v, s)
    return next(o for o in n.outputs if o.type == 'RGBA')


def map_range(nt, val, f0, f1, t0, t1, loc=(0, 0), interp='LINEAR'):
    n = nt.nodes.new("ShaderNodeMapRange")
    n.interpolation_type = interp
    n.location = loc
    nt.links.new(val, n.inputs['Value'])
    n.inputs['From Min'].default_value = f0
    n.inputs['From Max'].default_value = f1
    n.inputs['To Min'].default_value = t0
    n.inputs['To Max'].default_value = t1
    return n.outputs[0]


def noise(nt, vec, scale, detail=4.0, rough=0.55, loc=(0, 0), dims='3D', distortion=0.0):
    n = nt.nodes.new("ShaderNodeTexNoise")
    n.location = loc
    n.noise_dimensions = dims
    n.inputs['Scale'].default_value = scale
    n.inputs['Detail'].default_value = detail
    n.inputs['Roughness'].default_value = rough
    n.inputs['Distortion'].default_value = distortion
    if vec is not None:
        nt.links.new(vec, n.inputs['Vector'])
    return n


def texcoord(nt, kind='Object', loc=(-1400, 0)):
    tc = nt.nodes.get("TexCoord") or nd(nt, "ShaderNodeTexCoord", loc)
    tc.name = "TexCoord"
    return tc.outputs[kind]


def bump(nt, height, distance, strength=1.0, normal=None, loc=(0, 0)):
    b = nd(nt, "ShaderNodeBump", loc)
    b.inputs['Strength'].default_value = strength
    b.inputs['Distance'].default_value = distance
    nt.links.new(height, b.inputs['Height'])
    if normal is not None:
        nt.links.new(normal, b.inputs['Normal'])
    return b.outputs[0]


def layered_metal(name, color, rough, rough_var=0.08, scratch=0.5, grime=0.3, edge_wear_color=None,
                  metallic=1.0, coat=0.0, scale=1.0, dirt_color=(0.06, 0.05, 0.04), dirt_height=None):
    """Multi-layer PBR: base + roughness breakup + directional micro scratches (bump) + AO cavity grime
    + optional up-from-ground dirt band (dirt_height=(z0,z1) in object space)."""
    mat = new_material(name, base_color=(*color, 1), metallic=metallic, roughness=rough)
    if coat:
        new_material(name, coat=coat, coat_roughness=0.08)
    nt = mat.node_tree
    bsdf = bsdf_of(mat)
    obj_co = texcoord(nt, 'Object')
    n1 = noise(nt, obj_co, 6.0 * scale, 6, 0.6, (-1000, 300))
    n2 = noise(nt, obj_co, 45.0 * scale, 4, 0.5, (-1000, 0))
    rv = map_range(nt, n1.outputs['Fac'], 0.3, 0.7, rough - rough_var, rough + rough_var, (-800, 300))
    sm = map_range(nt, n2.outputs['Fac'], 0.45, 0.75, 0.0, 0.06, (-800, 100))
    r_total = math_node(nt, 'ADD', rv, sm, (-600, 250))
    # cavity grime from AO
    ao = nd(nt, "ShaderNodeAmbientOcclusion", (-1000, -300))
    ao.inputs['Distance'].default_value = 0.05 * scale ** -1 if scale else 0.05
    ao.samples = 8
    cav = math_node(nt, 'SUBTRACT', 1.0, ao.outputs['AO'], (-800, -300), clamp=True)
    cav = math_node(nt, 'MULTIPLY', cav, grime * 1.6, (-650, -300), clamp=True)
    col = mix_rgb(nt, cav, (*color, 1), (*dirt_color, 1), 'MIX', (-450, -100))
    r_total = math_node(nt, 'ADD', r_total, math_node(nt, 'MULTIPLY', cav, 0.25, (-650, -450)), (-450, 250))
    if dirt_height:
        sep = nd(nt, "ShaderNodeSeparateXYZ", (-1000, -600))
        lk(nt, obj_co, sep.inputs[0])
        band = map_range(nt, sep.outputs['Z'], dirt_height[1], dirt_height[0], 0.0, 1.0, (-800, -600))
        band = math_node(nt, 'POWER', band, 2.0, (-700, -600))
        # splatter specks (sparse, small) + a thin solid mud line right at the ground
        n3 = noise(nt, obj_co, 70.0, 8, 0.7, (-1000, -800), distortion=0.6)
        spl = map_range(nt, n3.outputs['Fac'], 0.58, 0.66, 0.0, 1.0, (-800, -800))
        solid = map_range(nt, sep.outputs['Z'], dirt_height[0] + 0.035, dirt_height[0] + 0.005, 0.0, 1.0,
                          (-800, -900))
        dm = math_node(nt, 'MAXIMUM', math_node(nt, 'MULTIPLY', band, spl, (-650, -700)), solid, (-600, -650))
        dm = math_node(nt, 'MINIMUM', dm, 1.0, (-500, -650))
        col = mix_rgb(nt, dm, col, (0.070, 0.058, 0.030, 1), 'MIX', (-300, -300))
        r_total = math_node(nt, 'MAXIMUM', r_total, math_node(nt, 'MULTIPLY', dm, 0.85, (-400, -700)), (-300, 250))
        mm = math_node(nt, 'SUBTRACT', metallic, math_node(nt, 'MULTIPLY', dm, metallic, (-400, -800)), (-250, -800))
        lk(nt, mm, bsdf.inputs['Metallic'])
    lk(nt, col, bsdf.inputs['Base Color'])
    lk(nt, r_total, bsdf.inputs['Roughness'])
    # anisotropic-ish micro scratches: stretched noise into bump
    mp = nd(nt, "ShaderNodeMapping", (-1200, -1000))
    mp.inputs['Scale'].default_value = (220 * scale, 220 * scale, 8 * scale)
    lk(nt, obj_co, mp.inputs['Vector'])
    n4 = noise(nt, mp.outputs[0], 1.0, 2, 0.5, (-1000, -1000))
    scr = map_range(nt, n4.outputs['Fac'], 0.62, 0.75, 0.0, 1.0, (-800, -1000))
    scr = math_node(nt, 'MULTIPLY', scr, scratch, (-650, -1000))
    lk(nt, bump(nt, scr, 0.00015, 0.4, loc=(-300, -900)), bsdf.inputs['Normal'])
    return mat


# ----------------------------------------------------------------------------------------------------------------
# Baking
# ----------------------------------------------------------------------------------------------------------------


def new_image(name, size, non_color=False, alpha=False, float_buffer=False):
    img = bpy.data.images.get(name)
    if img:
        bpy.data.images.remove(img)
    img = bpy.data.images.new(name, size, size, alpha=alpha, float_buffer=float_buffer)
    img.colorspace_settings.name = 'Non-Color' if non_color else 'sRGB'
    return img


def _set_bake_target(low, img):
    for slot in low.material_slots:
        m = slot.material
        nt = m.node_tree
        n = nt.nodes.get("__BakeTarget") or nt.nodes.new("ShaderNodeTexImage")
        n.name = "__BakeTarget"
        n.image = img
        nt.nodes.active = n
        for other in nt.nodes:
            other.select = False
        n.select = True


def _clear_bake_target(low):
    for slot in low.material_slots:
        nt = slot.material.node_tree
        n = nt.nodes.get("__BakeTarget")
        if n:
            nt.nodes.remove(n)


def _rewire_emission(mats, socket_name):
    """Route a Principled input (linked source or constant) into an Emission shader on the output. Returns undo info."""
    undo = []
    for m in mats:
        nt = m.node_tree
        out = next(n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL' and n.is_active_output)
        old_link = out.inputs['Surface'].links[0].from_socket if out.inputs['Surface'].links else None
        bsdfs = [n for n in nt.nodes if n.type == 'BSDF_PRINCIPLED']
        em = nt.nodes.new("ShaderNodeEmission")
        em.name = "__BakeEmit"
        em.inputs['Strength'].default_value = 1.0
        if bsdfs:
            src = bsdfs[0].inputs[socket_name]
            if src.links:
                nt.links.new(src.links[0].from_socket, em.inputs['Color'])
            else:
                v = src.default_value
                em.inputs['Color'].default_value = (v[0], v[1], v[2], 1) if hasattr(v, '__len__') else (v, v, v, 1)
        nt.links.new(em.outputs[0], out.inputs['Surface'])
        undo.append((m, old_link))
    return undo


def _restore(undo):
    for m, old in undo:
        nt = m.node_tree
        out = next(n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL' and n.is_active_output)
        em = nt.nodes.get("__BakeEmit")
        if em:
            nt.nodes.remove(em)
        if old is not None:
            nt.links.new(old, out.inputs['Surface'])


def bake_maps(high_objs, low, out_dir, prefix, size=2048, maps=('Albedo', 'Normal', 'Roughness', 'AO'),
              extrusion=0.01, max_ray=0.03, margin=16, ao_samples=48, hide=()):
    """Bake high->low via Cycles. Albedo/Roughness/Metallic through emission rewiring (exact Principled inputs),
    Normal = tangent space OpenGL (+Y), AO = Cycles AO pass. Saves PNGs as <prefix>_<Map>.png."""
    scene = bpy.context.scene
    scene.render.engine = 'CYCLES'
    bk = scene.render.bake
    bk.use_selected_to_active = True
    bk.cage_extrusion = extrusion
    bk.max_ray_distance = max_ray
    bk.margin = margin
    try:
        bk.margin_type = 'EXTEND'
    except Exception:
        pass
    bk.use_clear = True
    bk.target = 'IMAGE_TEXTURES'
    bk.normal_space = 'TANGENT'
    bk.normal_r, bk.normal_g, bk.normal_b = 'POS_X', 'POS_Y', 'POS_Z'
    hidden = []
    for o in scene.objects:
        if o not in high_objs and o is not low and not o.hide_render and o.type in ('MESH', 'CURVE'):
            o.hide_render = True
            hidden.append(o)
    for o in hide:
        o.hide_render = True
    vis_before = {o.name: o.hide_render for o in list(high_objs) + [low]}
    for o in list(high_objs) + [low]:
        o.hide_render = False
        o.hide_set(False)
    mats = list({s.material for o in high_objs for s in o.material_slots if s.material})
    os.makedirs(out_dir, exist_ok=True)
    results = {}
    for mp in maps:
        non_color = mp != 'Albedo'
        img = new_image(f"{prefix}_{mp}", size, non_color=non_color)
        _set_bake_target(low, img)
        bpy.ops.object.select_all(action='DESELECT')
        for o in high_objs:
            o.select_set(True)
        low.select_set(True)
        bpy.context.view_layer.objects.active = low
        undo = []
        if mp in ('Albedo', 'Roughness', 'Metallic'):
            sock = {'Albedo': 'Base Color', 'Roughness': 'Roughness', 'Metallic': 'Metallic'}[mp]
            undo = _rewire_emission(mats, sock)
            scene.cycles.samples = 4
            bpy.ops.object.bake(type='EMIT')
        elif mp == 'Normal':
            scene.cycles.samples = 4
            bpy.ops.object.bake(type='NORMAL')
        elif mp == 'AO':
            scene.cycles.samples = ao_samples
            bpy.ops.object.bake(type='AO')
        _restore(undo)
        path = os.path.join(out_dir, f"{prefix}_{mp}.png")
        img.filepath_raw = path
        img.file_format = 'PNG'
        img.save()
        results[mp] = path
        print(f"[bake] {mp}: {path} ({os.path.getsize(path) / 1e6:.2f} MB)")
    _clear_bake_target(low)
    for o in hidden:
        o.hide_render = False
    for o in list(high_objs) + [low]:   # the game mesh stays out of the beauty renders
        o.hide_render = vis_before[o.name]
    return results


def pack_metallic_smoothness(metal_png, rough_png, out_png):
    """Unity URP Lit MetallicGlossMap: R = metallic, A = smoothness (1 - roughness)."""
    a = bpy.data.images.load(metal_png, check_existing=False)
    b = bpy.data.images.load(rough_png, check_existing=False)
    w, h = a.size
    pa = np.empty(w * h * 4, np.float32)
    pb = np.empty(w * h * 4, np.float32)
    a.pixels.foreach_get(pa)
    b.pixels.foreach_get(pb)
    pa, pb = pa.reshape(-1, 4), pb.reshape(-1, 4)
    out = np.zeros_like(pa)
    out[:, 0] = pa[:, 0]
    out[:, 1] = pa[:, 0]
    out[:, 2] = pa[:, 0]
    out[:, 3] = 1.0 - pb[:, 0]
    img = bpy.data.images.new("MS_pack", w, h, alpha=True)
    img.colorspace_settings.name = 'Non-Color'
    img.alpha_mode = 'CHANNEL_PACKED'
    img.pixels.foreach_set(out.ravel())
    img.filepath_raw = out_png
    img.file_format = 'PNG'
    img.save()
    for i in (a, b, img):
        bpy.data.images.remove(i)
    print(f"[bake] MetallicSmoothness: {out_png}")


def baked_preview_material(name, maps, metallic_png=None):
    """Principled material driven by baked maps (to visually verify the game asset in Cycles)."""
    mat = new_material(name)
    nt = mat.node_tree
    b = bsdf_of(mat)
    uv = nd(nt, "ShaderNodeUVMap", (-900, 0))

    def tex(path, nc, loc):
        n = nd(nt, "ShaderNodeTexImage", loc)
        n.image = bpy.data.images.load(path, check_existing=True)
        n.image.colorspace_settings.name = 'Non-Color' if nc else 'sRGB'
        lk(nt, uv.outputs[0], n.inputs[0])
        return n
    al = tex(maps['Albedo'], False, (-600, 300))
    ao = tex(maps['AO'], True, (-600, 0))
    mul = mix_rgb(nt, 1.0, al.outputs[0], ao.outputs[0], 'MULTIPLY', (-300, 300))
    # AO in Unity multiplies indirect only; here a soft multiply for the preview
    soft = mix_rgb(nt, 0.6, al.outputs[0], mul, 'MIX', (-150, 300))
    lk(nt, soft, b.inputs['Base Color'])
    lk(nt, tex(maps['Roughness'], True, (-600, -300)).outputs[0], b.inputs['Roughness'])
    nm = nd(nt, "ShaderNodeNormalMap", (-250, -550))
    lk(nt, tex(maps['Normal'], True, (-600, -600)).outputs[0], nm.inputs['Color'])
    lk(nt, nm.outputs[0], b.inputs['Normal'])
    if metallic_png:
        lk(nt, tex(metallic_png, True, (-600, -900)).outputs[0], b.inputs['Metallic'])
    return mat


# ----------------------------------------------------------------------------------------------------------------
# Export / verification
# ----------------------------------------------------------------------------------------------------------------


def export_fbx(obj, path):
    """Static mesh FBX for Unity: metres, -Z forward / Y up baked into vertices, FBX_SCALE_ALL, no root rotation."""
    os.makedirs(os.path.dirname(path), exist_ok=True)
    bpy.ops.object.select_all(action='DESELECT')
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj
    bpy.ops.export_scene.fbx(
        filepath=path, use_selection=True, object_types={'MESH'}, apply_unit_scale=True,
        apply_scale_options='FBX_SCALE_ALL', axis_forward='-Z', axis_up='Y', bake_space_transform=True,
        use_mesh_modifiers=True, mesh_smooth_type='FACE', use_tspace=True, add_leaf_bones=False,
        path_mode='STRIP', embed_textures=False, use_custom_props=False, bake_anim=False)
    print(f"[export] {path} ({os.path.getsize(path) / 1e6:.2f} MB)")
    return path


def verify_fbx(path):
    """Re-import into an empty scene and check triangles, UVs, normals, scale, bounds. Returns dict."""
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=path)
    new = [o for o in bpy.data.objects if o not in before and o.type == 'MESH']
    rep = {"file": path, "size_mb": round(os.path.getsize(path) / 1e6, 3), "objects": []}
    for o in new:
        me = o.data
        me.calc_loop_triangles()
        bm = bmesh.new()
        bm.from_mesh(me)
        non_manifold = sum(1 for e in bm.edges if not e.is_manifold)
        bm.free()
        co = np.empty(len(me.vertices) * 3)
        me.vertices.foreach_get("co", co)
        co = co.reshape(-1, 3)
        mw = np.array(o.matrix_world)
        wc = co @ mw[:3, :3].T + mw[:3, 3]
        uv_ok = len(me.uv_layers) > 0
        uv_in = None
        if uv_ok:
            uv = np.empty(len(me.loops) * 2)
            me.uv_layers[0].data.foreach_get("uv", uv)
            uv_in = bool((uv.min() >= -1e-4) and (uv.max() <= 1 + 1e-4))
        rep["objects"].append({
            "name": o.name, "tris": len(me.loop_triangles), "verts": len(me.vertices),
            "uv_layers": [u.name for u in me.uv_layers], "uv_in_0_1": uv_in,
            "materials": [s.material.name if s.material else None for s in o.material_slots],
            "scale": [round(v, 4) for v in o.scale], "rot_deg": [round(math.degrees(v), 3) for v in o.rotation_euler],
            "bounds_min": [round(v, 4) for v in wc.min(0)], "bounds_max": [round(v, 4) for v in wc.max(0)],
            "non_manifold_edges": non_manifold,
            "has_custom_normals": bool(getattr(me, "has_custom_normals", False)),
        })
    for o in new:
        bpy.data.objects.remove(o)
    print(f"[verify] {rep}")
    return rep


# ----------------------------------------------------------------------------------------------------------------
# Grass blades (numpy) — natural pitch grass or artificial turf ribbons
# ----------------------------------------------------------------------------------------------------------------


def grass_patch(name, size_x, size_y, count, length=(0.022, 0.032), width=0.0028, seed=1, col=None,
                center=(0, 0, 0), lean=0.35, segments=3, avoid_sphere=None, mask_fn=None, droop=1.0):
    """Tapered curved blades as one mesh. avoid_sphere=(center, radius): blades are pushed out of the sphere.
    mask_fn(x, y) -> bool array keeps blades where True. UV.x = across blade, UV.y = height (0 root .. 1 tip)."""
    rng = np.random.default_rng(seed)
    x = rng.uniform(-size_x / 2, size_x / 2, count)
    y = rng.uniform(-size_y / 2, size_y / 2, count)
    if mask_fn is not None:
        keep = mask_fn(x, y)
        x, y = x[keep], y[keep]
    n = len(x)
    L = rng.uniform(*length, n)
    yaw = rng.uniform(0, 2 * np.pi, n)
    tilt = rng.uniform(0.05, lean, n)
    w = width * rng.uniform(0.7, 1.25, n)
    seg = segments
    rows = seg + 1
    t = np.linspace(0, 1, rows)
    # centreline: lean grows quadratically (blade bends under its own weight)
    dirx, diry = np.cos(yaw), np.sin(yaw)
    bend = (tilt[:, None] * t[None, :] + 0.6 * droop * tilt[:, None] ** 2 * t[None, :] ** 2)
    cx = x[:, None] + dirx[:, None] * bend * L[:, None]
    cy = y[:, None] + diry[:, None] * bend * L[:, None]
    cz = L[:, None] * (t[None, :] - 0.5 * (tilt[:, None] * t[None, :]) ** 2)
    # width direction perpendicular to lean, with a little twist
    twist = rng.uniform(-0.6, 0.6, n)[:, None] * t[None, :]
    px, py = -np.sin(yaw)[:, None], np.cos(yaw)[:, None]
    pxr = px * np.cos(twist) - py * np.sin(twist)
    pyr = px * np.sin(twist) + py * np.cos(twist)
    hw = (w[:, None] / 2) * (1 - t[None, :] ** 1.6 * 0.92)
    V = np.zeros((n, rows, 2, 3), np.float32)
    V[:, :, 0, 0] = cx - pxr * hw
    V[:, :, 0, 1] = cy - pyr * hw
    V[:, :, 1, 0] = cx + pxr * hw
    V[:, :, 1, 1] = cy + pyr * hw
    V[:, :, :, 2] = cz[:, :, None]
    V += np.array(center, np.float32)
    if avoid_sphere is not None:
        c = np.array(avoid_sphere[0], np.float32)
        r = avoid_sphere[1]
        d = V - c
        dist = np.linalg.norm(d, axis=-1, keepdims=True)
        inside = dist < r
        V = np.where(inside, c + d / np.maximum(dist, 1e-6) * (r + 0.0004), V)
    verts = V.reshape(-1, 3)
    base = (np.arange(n) * rows * 2)[:, None]
    i0 = base + np.arange(seg)[None, :] * 2
    faces = np.stack([i0, i0 + 1, i0 + 3, i0 + 2], axis=-1).reshape(-1, 4)
    # per-loop UVs
    uv_rows = np.zeros((rows, 2, 2), np.float32)
    uv_rows[:, 0, 0] = 0
    uv_rows[:, 1, 0] = 1
    uv_rows[:, :, 1] = t[:, None]
    uvv = np.tile(uv_rows.reshape(-1, 2), (n, 1))
    uvs = uvv[faces.ravel()]
    obj = mesh_from_arrays(name, verts, faces, col=col, uvs=uvs)
    # per-blade random attribute for colour variation
    rnd = np.repeat(rng.uniform(0, 1, n).astype(np.float32), seg)
    at = obj.data.attributes.new("blade_rand", 'FLOAT', 'FACE')
    at.data.foreach_set("value", rnd)
    shade_smooth(obj)
    print(f"[grass] {name}: {n} blades, {len(faces) * 2} tris")
    return obj


def grass_material(name, natural=True):
    """Two-sided translucent grass: per-blade hue variation, darker roots, glossy waxy cuticle."""
    mat = new_material(name, roughness=0.42, specular=0.45)
    nt = mat.node_tree
    b = bsdf_of(mat)
    attr = nd(nt, "ShaderNodeAttribute", (-1100, 200))
    attr.attribute_name = "blade_rand"
    attr.attribute_type = 'GEOMETRY'
    uv = nd(nt, "ShaderNodeUVMap", (-1100, -100))
    sep = nd(nt, "ShaderNodeSeparateXYZ", (-900, -100))
    lk(nt, uv.outputs[0], sep.inputs[0])
    ramp = nd(nt, "ShaderNodeValToRGB", (-800, 200))
    cr = ramp.color_ramp
    if natural:
        cols = [(0.0, (0.030, 0.085, 0.016)), (0.45, (0.052, 0.135, 0.024)), (0.8, (0.085, 0.165, 0.030)),
                (1.0, (0.13, 0.17, 0.045))]
    else:  # artificial turf ribbons (more saturated, slightly bluish green)
        cols = [(0.0, (0.020, 0.090, 0.020)), (0.5, (0.035, 0.150, 0.032)), (1.0, (0.075, 0.200, 0.050))]
    cr.elements[0].position, cr.elements[0].color = cols[0][0], (*cols[0][1], 1)
    cr.elements[1].position, cr.elements[1].color = cols[-1][0], (*cols[-1][1], 1)
    for p, c in cols[1:-1]:
        e = cr.elements.new(p)
        e.color = (*c, 1)
    lk(nt, attr.outputs['Fac'], ramp.inputs[0])
    root = map_range(nt, sep.outputs['Y'], 0.0, 0.45, 0.35, 1.0, (-600, -100))
    col = mix_rgb(nt, 1.0, ramp.outputs[0], (0, 0, 0, 1), 'MIX', (-400, 100))
    # multiply by root darkening (self shadowing / thatch)
    mul = nd(nt, "ShaderNodeMix", (-400, 100))
    mul.data_type = 'RGBA'
    mul.blend_type = 'MULTIPLY'
    mul.inputs['Factor'].default_value = 1.0
    lk(nt, ramp.outputs[0], next(i for i in mul.inputs if i.name == 'A' and i.type == 'RGBA'))
    cmb = nd(nt, "ShaderNodeCombineColor", (-500, -100))
    for i in range(3):
        lk(nt, root, cmb.inputs[i])
    lk(nt, cmb.outputs[0], next(i for i in mul.inputs if i.name == 'B' and i.type == 'RGBA'))
    out_col = next(o for o in mul.outputs if o.type == 'RGBA')
    # dry tips on natural grass
    if natural:
        tip = map_range(nt, sep.outputs['Y'], 0.82, 1.0, 0.0, 0.35, (-600, -300))
        out_col = mix_rgb(nt, tip, out_col, (0.16, 0.15, 0.06, 1), 'MIX', (-250, 0))
    lk(nt, out_col, b.inputs['Base Color'])
    try:
        b.inputs['Transmission Weight'].default_value = 0.0
        b.inputs['Subsurface Weight'].default_value = 0.0
    except KeyError:
        pass
    # thin translucent leaf: mix with translucent BSDF
    tr = nd(nt, "ShaderNodeBsdfTranslucent", (-100, -300))
    lk(nt, out_col, tr.inputs['Color'])
    mixs = nd(nt, "ShaderNodeMixShader", (200, 0))
    mixs.inputs[0].default_value = 0.28
    out = next(n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL')
    lk(nt, b.outputs[0], mixs.inputs[1])
    lk(nt, tr.outputs[0], mixs.inputs[2])
    lk(nt, mixs.outputs[0], out.inputs['Surface'])
    rr = map_range(nt, attr.outputs['Fac'], 0, 1, 0.32, 0.55, (-400, -400))
    lk(nt, rr, b.inputs['Roughness'])
    return mat


def lawn_material(name, stripe_width=5.0, stripe_axis='X'):
    """Ground under the blades / distant pitch: mow stripes + soil showing through + fine bump."""
    mat = new_material(name, roughness=0.8)
    nt = mat.node_tree
    b = bsdf_of(mat)
    co = texcoord(nt, 'Object')
    sep = nd(nt, "ShaderNodeSeparateXYZ", (-1100, 0))
    lk(nt, co, sep.inputs[0])
    ax = sep.outputs['X' if stripe_axis == 'X' else 'Y']
    st = math_node(nt, 'DIVIDE', ax, stripe_width, (-900, 0))
    st = math_node(nt, 'FLOOR', st, None, (-750, 0))
    st = math_node(nt, 'MODULO', st, 2.0, (-600, 0))
    n1 = noise(nt, co, 0.8, 5, 0.6, (-900, -250))
    n2 = noise(nt, co, 60.0, 3, 0.6, (-900, -500))
    c_light, c_dark = (0.055, 0.125, 0.025, 1), (0.036, 0.090, 0.019, 1)
    base = mix_rgb(nt, st, c_dark, c_light, 'MIX', (-400, 100))
    var = map_range(nt, n1.outputs['Fac'], 0.3, 0.7, 0.85, 1.12, (-600, -250))
    cmb = nd(nt, "ShaderNodeCombineColor", (-450, -250))
    for i in range(3):
        lk(nt, var, cmb.inputs[i])
    base = mix_rgb(nt, 1.0, base, cmb.outputs[0], 'MULTIPLY', (-250, 0))
    soil = map_range(nt, n2.outputs['Fac'], 0.62, 0.75, 0.0, 0.35, (-600, -500))
    base = mix_rgb(nt, soil, base, (0.06, 0.045, 0.025, 1), 'MIX', (-100, 0))
    lk(nt, base, b.inputs['Base Color'])
    lk(nt, bump(nt, n2.outputs['Fac'], 0.003, 0.6, loc=(-100, -400)), b.inputs['Normal'])
    return mat


def mud_material(name):
    mat = new_material(name, base_color=(0.07, 0.05, 0.03, 1), roughness=0.75)
    nt = mat.node_tree
    b = bsdf_of(mat)
    co = texcoord(nt, 'Object')
    n = noise(nt, co, 35, 8, 0.7, (-800, 0))
    lk(nt, map_range(nt, n.outputs['Fac'], 0.3, 0.7, 0.55, 0.95, (-500, -100)), b.inputs['Roughness'])
    lk(nt, bump(nt, n.outputs['Fac'], 0.004, 0.8, loc=(-300, -300)), b.inputs['Normal'])
    return mat


def save_blend(path):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    try:
        bpy.ops.file.pack_all()
    except Exception as e:
        print("[warn] pack_all", e)
    bpy.ops.wm.save_as_mainfile(filepath=path, compress=True)
    print(f"[blend] saved {bpy.data.filepath}")


def seed_all(s=7):
    random.seed(s)
    np.random.seed(s)
