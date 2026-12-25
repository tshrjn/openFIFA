# SPDX-License-Identifier: AGPL-3.0-or-later
"""Shared helpers for the hyperreal Blender bakers (turf, concrete, hair atlas) and the props' map downsampling.

The core tool is `ortho_capture`: an orthographic Cycles camera that frames an exact square of the scene so
each render pixel is one texel of the target unit quad. Every material registers its albedo / roughness /
alpha sockets with `install_capture`; a pass renders those sockets as pure emission with zero light bounces,
so the pixel value is the exact (anti-aliased) shader quantity on the first surface hit from above. For a flat
Z-up target quad whose UVs run along +X/+Y, world-space normals are the tangent-space normals (OpenGL, +Y up).
"""
import math
import os
import time

import bpy
import numpy as np


def log(*a):
    print("[hr]", *a, flush=True)


# ------------------------------------------------------------------------------------------------ noise
def periodic_noise(n, rng, scale_px, octaves=4, persistence=0.55, aniso=(1.0, 1.0)):
    """Tileable fBm-like field in [0,1], n x n. FFT-filtered white noise is exactly periodic."""
    out = np.zeros((n, n), np.float64)
    amp, total = 1.0, 0.0
    fy = np.fft.fftfreq(n)[:, None] * aniso[1]
    fx = np.fft.fftfreq(n)[None, :] * aniso[0]
    f = np.sqrt(fx * fx + fy * fy)
    s = scale_px
    for _ in range(octaves):
        white = rng.standard_normal((n, n))
        filt = np.exp(-(f * max(s, 1.0)) ** 2 * 2.0)
        layer = np.real(np.fft.ifft2(np.fft.fft2(white) * filt))
        layer /= (layer.std() + 1e-9)
        out += amp * layer
        total += amp
        amp *= persistence
        s *= 0.5
    out /= total
    return (out - out.min()) / (out.max() - out.min() + 1e-9)


def sample_periodic(field, x, y):
    """Bilinear sample of a periodic field (row = y) at tile coords x, y (any real values)."""
    n = field.shape[0]
    fx = np.mod(x, 1.0) * n - 0.5
    fy = np.mod(y, 1.0) * n - 0.5
    x0 = np.floor(fx).astype(int)
    y0 = np.floor(fy).astype(int)
    tx, ty = fx - x0, fy - y0
    x0 %= n
    y0 %= n
    x1, y1 = (x0 + 1) % n, (y0 + 1) % n
    a = field[y0, x0] * (1 - tx) + field[y0, x1] * tx
    b = field[y1, x0] * (1 - tx) + field[y1, x1] * tx
    return a * (1 - ty) + b * ty


# ------------------------------------------------------------------------------------------------ scene
def reset_scene(collections=("Hero", "Foreground", "Midground", "Background", "Lights", "Cameras", "Bake")):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    sc = bpy.context.scene
    sc.unit_settings.system = 'METRIC'
    sc.unit_settings.scale_length = 1.0
    sc.render.engine = 'CYCLES'
    sc.cycles.device = 'CPU'
    set_agx(sc)
    for cname in collections:
        col = bpy.data.collections.new(cname)
        sc.collection.children.link(col)
    CAPTURE.clear()
    return sc


def set_agx(sc):
    sc.view_settings.view_transform = 'AgX'
    for look in ('AgX - Medium High Contrast', 'Medium High Contrast'):
        try:
            sc.view_settings.look = look
            break
        except TypeError:
            pass


def coll(name):
    return bpy.data.collections[name]


def new_mesh_object(name, verts, faces, collection, attrs=None, uvs=None, smooth=True):
    me = bpy.data.meshes.new(name)
    verts = np.asarray(verts, np.float32)
    faces = np.asarray(faces, np.int32)
    k = faces.shape[1]
    me.vertices.add(len(verts))
    me.vertices.foreach_set("co", verts.ravel())
    me.loops.add(faces.size)
    me.loops.foreach_set("vertex_index", faces.ravel())
    me.polygons.add(len(faces))
    me.polygons.foreach_set("loop_start", np.arange(0, faces.size, k, dtype=np.int32))
    me.polygons.foreach_set("loop_total", np.full(len(faces), k, np.int32))
    me.update(calc_edges=True)
    me.validate(clean_customdata=False)
    for an, (domain, vals) in (attrs or {}).items():
        vals = np.asarray(vals, np.float32)
        if vals.ndim == 1:
            a = me.attributes.new(an, 'FLOAT', domain)
            a.data.foreach_set("value", vals)
        else:
            a = me.attributes.new(an, 'FLOAT_VECTOR', domain)
            a.data.foreach_set("vector", vals.ravel())
    if uvs is not None:
        uvl = me.uv_layers.new(name="UVMap")
        uvl.data.foreach_set("uv", np.asarray(uvs, np.float32).ravel())
    me.polygons.foreach_set("use_smooth", np.full(len(faces), smooth, bool))
    ob = bpy.data.objects.new(name, me)
    collection.objects.link(ob)
    return ob


class NB:
    """Tiny node-building helper for shader trees."""

    def __init__(self, mat):
        mat.use_nodes = True
        self.mat = mat
        self.nt = mat.node_tree
        self.nt.nodes.clear()
        self.x = 0

    def n(self, kind, **inputs):
        node = self.nt.nodes.new(kind)
        node.location = (self.x, 0)
        self.x += 200
        for k, v in inputs.items():
            if k.startswith("_"):
                setattr(node, k[1:], v)
            else:
                node.inputs[k].default_value = v
        return node

    def link(self, a, b):
        self.nt.links.new(a, b)

    def attr(self, name):
        return self.n("ShaderNodeAttribute", _attribute_name=name)

    def maprange(self, src, a0, a1, b0, b1, clamp=True):
        m = self.n("ShaderNodeMapRange", **{"From Min": a0, "From Max": a1, "To Min": b0, "To Max": b1})
        m.clamp = clamp
        self.link(src, m.inputs["Value"])
        return m.outputs["Result"]

    def math(self, op, a, b=None, c=None):
        m = self.n("ShaderNodeMath", _operation=op)
        for i, v in enumerate((a, b, c)):
            if v is None:
                continue
            if isinstance(v, (int, float)):
                m.inputs[i].default_value = v
            else:
                self.link(v, m.inputs[i])
        return m.outputs["Value"]

    def mix(self, fac, a, b, blend='MIX'):
        m = self.n("ShaderNodeMix", _data_type='RGBA', _blend_type=blend)
        for sock, v in ((m.inputs["Factor"], fac), (m.inputs[6], a), (m.inputs[7], b)):
            if isinstance(v, (int, float)):
                sock.default_value = v
            elif isinstance(v, tuple):
                sock.default_value = v
            else:
                self.link(v, sock)
        return m.outputs[2]

    def ramp(self, src, stops, interp='LINEAR'):
        r = self.n("ShaderNodeValToRGB")
        cr = r.color_ramp
        cr.interpolation = interp
        while len(cr.elements) > 1:
            cr.elements.remove(cr.elements[-1])
        cr.elements[0].position = stops[0][0]
        cr.elements[0].color = stops[0][1]
        for pos, col in stops[1:]:
            e = cr.elements.new(pos)
            e.color = col
        self.link(src, r.inputs["Fac"])
        return r.outputs["Color"]


def np_to_image(name, arr, colorspace='Non-Color'):
    """arr HxW or HxWx3/4 float, row 0 = bottom. Packed float image."""
    h, w = arr.shape[:2]
    old = bpy.data.images.get(name)
    if old:
        bpy.data.images.remove(old)
    img = bpy.data.images.new(name, w, h, alpha=True, float_buffer=True)
    img.colorspace_settings.name = colorspace
    rgba = np.ones((h, w, 4), np.float32)
    if arr.ndim == 2:
        rgba[..., 0] = rgba[..., 1] = rgba[..., 2] = arr
    else:
        rgba[..., :arr.shape[2]] = arr
    img.pixels.foreach_set(rgba.ravel())
    img.pack()
    return img


# ------------------------------------------------------------------------------------------------ capture
CAPTURE = []


def install_capture(mat, albedo, rough, normal=None, alpha=None, extra=None, ao_distance=0.025, ao_samples=4):
    """Register capture sockets for a material. `albedo`/`rough` are output sockets (or constants).
    `normal` defaults to the smooth shading normal. Cycles already turns shading normals toward the viewer on back
    faces, so nothing is flipped here."""
    nt = mat.node_tree
    nb = NB.__new__(NB)
    nb.nt, nb.mat, nb.x = nt, mat, 2000
    out = next(n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL')
    beauty = out.inputs["Surface"].links[0].from_socket if out.inputs["Surface"].links else None
    emit = nb.n("ShaderNodeEmission", Strength=1.0)
    emit.name = "CAP_EMIT"
    geo = nb.n("ShaderNodeNewGeometry")
    nsock = normal if normal is not None else geo.outputs["Normal"]
    enc = nb.n("ShaderNodeVectorMath", _operation='MULTIPLY_ADD')
    nb.link(nsock, enc.inputs[0])
    enc.inputs[1].default_value = (0.5, 0.5, 0.5)
    enc.inputs[2].default_value = (0.5, 0.5, 0.5)
    ao = nb.n("ShaderNodeAmbientOcclusion", Distance=ao_distance)
    ao.samples = ao_samples
    ao.only_local = False
    ao.inputs["Color"].default_value = (1, 1, 1, 1)
    nb.link(nsock, ao.inputs["Normal"])

    def const(v):
        rgb = nb.n("ShaderNodeRGB")
        rgb.outputs[0].default_value = (v, v, v, 1) if isinstance(v, (int, float)) else v
        return rgb.outputs[0]

    socks = {
        "albedo": albedo if not isinstance(albedo, (int, float, tuple)) else const(albedo),
        "rough": rough if not isinstance(rough, (int, float, tuple)) else const(rough),
        "normal": enc.outputs["Vector"],
        "ao": ao.outputs["Color"],
    }
    for k, v in (extra or {}).items():
        socks[k] = v if not isinstance(v, (int, float, tuple)) else const(v)
    CAPTURE.append({"mat": mat, "out": out, "emit": emit, "beauty": beauty, "socks": socks})


def set_capture_mode(mode):
    for rec in CAPTURE:
        nt = rec["mat"].node_tree
        for l in list(rec["out"].inputs["Surface"].links):
            nt.links.remove(l)
        for l in list(rec["emit"].inputs["Color"].links):
            nt.links.remove(l)
        if mode == "beauty":
            if rec["beauty"] is not None:
                nt.links.new(rec["beauty"], rec["out"].inputs["Surface"])
            continue
        sock = rec["socks"].get(mode, rec["socks"]["albedo"] if mode not in rec["socks"] else None)
        nt.links.new(sock, rec["emit"].inputs["Color"])
        nt.links.new(rec["emit"].outputs["Emission"], rec["out"].inputs["Surface"])


def ortho_capture(modes, res, x0, y0, size, z_top, samples, tmp_dir, transparent=False, filter_px=1.2,
                  res_y=None, size_y=None):
    """Render each capture mode from an ortho camera framing [x0,x0+size]x[y0,y0+size_y].
    Returns {mode: float32 array HxWx4 (row 0 = bottom)}."""
    sc = bpy.context.scene
    res_y = res_y or res
    size_y = size_y or size
    cam_d = bpy.data.cameras.new("CAP_Cam")
    cam_d.type = 'ORTHO'
    cam_d.ortho_scale = max(size, size_y)
    cam_d.sensor_fit = 'HORIZONTAL' if size >= size_y else 'VERTICAL'
    cam_d.clip_start = 0.001
    cam_d.clip_end = z_top + 10.0
    cam = bpy.data.objects.new("CAP_Cam", cam_d)
    sc.collection.objects.link(cam)
    cam.location = (x0 + size * 0.5, y0 + size_y * 0.5, z_top)
    cam.rotation_euler = (0, 0, 0)
    prev_cam = sc.camera
    sc.camera = cam
    sc.render.resolution_x, sc.render.resolution_y = res, res_y
    sc.render.resolution_percentage = 100
    sc.render.film_transparent = transparent
    sc.render.use_persistent_data = True                     # one BVH build for all capture passes
    sc.render.filter_size = filter_px
    c = sc.cycles
    c.samples = samples
    c.use_adaptive_sampling = False
    c.use_denoising = False
    c.max_bounces = 0
    c.diffuse_bounces = c.glossy_bounces = c.transmission_bounces = c.volume_bounces = 0
    c.transparent_max_bounces = 0
    c.caustics_reflective = c.caustics_refractive = False
    c.sample_clamp_direct = c.sample_clamp_indirect = 0.0
    prev_world = sc.world
    w = bpy.data.worlds.new("CAP_World")
    w.color = (0, 0, 0)
    sc.world = w
    if prev_world is not None:
        w.light_settings.distance = prev_world.light_settings.distance
    sc.render.image_settings.file_format = 'OPEN_EXR'
    sc.render.image_settings.color_depth = '32'
    sc.render.image_settings.color_mode = 'RGBA'
    os.makedirs(tmp_dir, exist_ok=True)
    out = {}
    for mode in modes:
        set_capture_mode(mode)
        path = os.path.join(tmp_dir, f"cap_{mode}.exr")
        sc.render.filepath = path
        t0 = time.time()
        bpy.ops.render.render(write_still=True)
        img = bpy.data.images.load(path, check_existing=False)
        img.colorspace_settings.name = 'Non-Color'
        out[mode] = img_array(img)
        bpy.data.images.remove(img)
        log(f"captured '{mode}' {res}x{res_y} @ {samples} spp in {time.time() - t0:.1f}s")
    set_capture_mode("beauty")
    sc.world = prev_world
    sc.camera = prev_cam
    bpy.data.objects.remove(cam)
    sc.render.film_transparent = False
    return out


def img_array(img):
    w, h = img.size
    px = np.empty(w * h * 4, np.float32)
    img.pixels.foreach_get(px)
    return px.reshape(h, w, 4)


def linear_to_srgb(x):
    x = np.clip(x, 0.0, 1.0)
    return np.where(x <= 0.0031308, x * 12.92, 1.055 * np.power(x, 1 / 2.4) - 0.055)


def srgb_to_linear(x):
    return np.where(x <= 0.04045, x / 12.92, np.power((x + 0.055) / 1.055, 2.4))


def write_png(path, u8):
    """Minimal PNG encoder (stdlib zlib). u8: HxW (gray) / HxWx3 / HxWx4 uint8, row 0 = TOP."""
    import struct
    import zlib
    h, w = u8.shape[:2]
    ch = 1 if u8.ndim == 2 else u8.shape[2]
    ctype = {1: 0, 3: 2, 4: 6}[ch]
    rows = u8.reshape(h, w * ch).astype(np.int16)
    up = np.empty_like(rows)
    up[0] = rows[0]
    up[1:] = rows[1:] - rows[:-1]          # PNG filter type 2 ("Up"); measured smaller than adaptive here
    up = (up % 256).astype(np.uint8)
    raw = np.concatenate([np.full((h, 1), 2, np.uint8), up], axis=1).tobytes()

    def chunk(tag, data):
        c = struct.pack(">I", len(data)) + tag + data
        return c + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)

    png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, ctype, 0, 0, 0))
    png += chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b"")
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "wb") as f:
        f.write(png)


def save_png(arr, path, srgb=False, alpha=False, gray=False):
    """Write a float array (row 0 = bottom, Blender convention) as an 8-bit PNG. No colour management is
    applied except the explicit sRGB OETF when `srgb` is set (albedo maps)."""
    a = np.asarray(arr, np.float32)
    if a.ndim == 3 and gray:
        a = a[..., 0]
    elif a.ndim == 3:
        a = a[..., :4] if alpha else a[..., :3]
    if srgb:
        if a.ndim == 3:
            a = a.copy()
            a[..., :3] = linear_to_srgb(a[..., :3])
        else:
            a = linear_to_srgb(a)
    u8 = (np.clip(a, 0, 1) * 255.0 + 0.5).astype(np.uint8)[::-1]
    write_png(path, np.ascontiguousarray(u8))
    log(f"wrote {path} ({u8.shape[1]}x{u8.shape[0]}, {os.path.getsize(path) / 1e6:.2f} MB)")


def seam_report(arr, label):
    """Wrap-edge discontinuity / typical neighbour difference. ~1.0 means the edge is indistinguishable."""
    a = arr[..., :3].astype(np.float64)
    rx = np.abs(a[:, 0] - a[:, -1]).mean() / (np.abs(a[:, 1:] - a[:, :-1]).mean() + 1e-9)
    ry = np.abs(a[0, :] - a[-1, :]).mean() / (np.abs(a[1:, :] - a[:-1, :]).mean() + 1e-9)
    log(f"seam {label}: x-wrap {rx:.3f}, y-wrap {ry:.3f} (1.0 = seamless)")
    return rx, ry


def downsample_normal_map(enc, size):
    """Average a square 2^n encoded normal map down to at most size x size. X and Y are averaged (so the mean tilt
    stays put and unresolved detail flattens, like a mip) and Z is rebuilt from them."""
    f = max(1, enc.shape[0] // size)
    h, w = enc.shape[0] // f, enc.shape[1] // f
    n = enc[..., :3].reshape(h, f, w, f, 3).mean((1, 3)) * 2.0 - 1.0
    n[..., 2] = np.sqrt(np.clip(1.0 - n[..., 0] ** 2 - n[..., 1] ** 2, 0.0, 1.0))
    return (n + 1.0) * 0.5


def downsample_png(path, size):
    """Average a square 2^n PNG in place down to at most size x size, by its <name>_<Map>.png suffix: normals through
    downsample_normal_map, albedo in linear light, anything else as stored (alpha kept for MetallicSmoothness)."""
    img = bpy.data.images.load(path, check_existing=False)
    img.alpha_mode = 'CHANNEL_PACKED'
    a = img_array(img)
    bpy.data.images.remove(img)
    f = a.shape[0] // size
    if f <= 1:
        return
    if path.endswith("_Normal.png"):
        save_png(downsample_normal_map(a, size), path)
        return
    srgb = path.endswith("_Albedo.png")
    if srgb:
        a = srgb_to_linear(a)
    a = a.reshape(a.shape[0] // f, f, a.shape[1] // f, f, 4).mean((1, 3))
    save_png(a, path, srgb=srgb, alpha=path.endswith("_MetallicSmoothness.png"))


def normalize_normal_map(enc):
    """enc: HxWx>=3 in [0,1] (averaged encoded normals) -> renormalised encoded map."""
    n = enc[..., :3] * 2.0 - 1.0
    n[..., 2] = np.maximum(n[..., 2], 0.05)
    n /= np.linalg.norm(n, axis=-1, keepdims=True) + 1e-9
    return n * 0.5 + 0.5


def look_at(obj, target):
    from mathutils import Vector
    d = Vector(target) - obj.location
    obj.rotation_euler = d.to_track_quat('-Z', 'Y').to_euler()
    return d.length


def compose_rows(paths, out_path):
    """Stack equally-wide PNG renders vertically (first path on top)."""
    arrs = []
    for p in paths:
        img = bpy.data.images.load(p, check_existing=False)
        arrs.append(img_array(img).copy())
        bpy.data.images.remove(img)
    stacked = np.concatenate(arrs[::-1], axis=0)  # row 0 = bottom
    h, w = stacked.shape[:2]
    img = bpy.data.images.new("compose", w, h, alpha=False)
    img.pixels.foreach_set(stacked.ravel())
    img.filepath_raw = out_path
    img.file_format = 'PNG'
    img.save()
    bpy.data.images.remove(img)
    log(f"composed {out_path} ({w}x{h})")


def compose_grid(paths, cols, out_path):
    """Compose equally-sized PNG renders into a grid (row-major, top-left first)."""
    arrs = []
    for p in paths:
        img = bpy.data.images.load(p, check_existing=False)
        arrs.append(img_array(img).copy())
        bpy.data.images.remove(img)
    h, w = arrs[0].shape[:2]
    rows = math.ceil(len(arrs) / cols)
    canvas = np.zeros((rows * h, cols * w, 4), np.float32)
    canvas[..., 3] = 1
    for i, a in enumerate(arrs):
        r, c = divmod(i, cols)
        r_img = rows - 1 - r
        canvas[r_img * h:(r_img + 1) * h, c * w:(c + 1) * w] = a
    img = bpy.data.images.new("grid", cols * w, rows * h, alpha=False)
    img.pixels.foreach_set(canvas.ravel())
    img.filepath_raw = out_path
    img.file_format = 'PNG'
    img.save()
    bpy.data.images.remove(img)
    log(f"composed {out_path} ({cols * w}x{rows * h})")
