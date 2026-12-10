"""Face, Skin SSS LUT, and Hair Strand texture baker/generator (Blender 5.2 + NumPy, headless).

Generates 5 textures in `OpenFifa/Assets/Resources/Face/`:
  - AthleteFace_AOData.png  (1024x1024 RGBA on MakeHuman UV0):
      R = Cycles-baked ambient occlusion + nostril/ear/lip/mouth-cavity shadow
      G = anatomical lip / cheek / nose-bridge / ear hemoglobin warmth mask
      B = eyebrow strand hairs + upper/lower eyelash margin mask
      A = facial & body roughness map (T-zone oiliness, damp lips, matte cheeks)
  - AthleteFace_Normal.png  (1024x1024 tangent-space normal map on MakeHuman UV0):
      fine skin pores on forehead/cheeks/nose, vertical lip creases, eyebrow grain
  - SkinSSS_LUT.png         (256x256 RGB):
      Penner (2011) Pre-Integrated Skin Subsurface Scattering LUT (N.L vs curvature 1/R)
  - HairStrand_Alpha.png    (512x512 RGBA):
      multi-strand tapered hair alpha + subtle strand-to-strand shade variation
  - HairStrand_Normal.png   (512x512 RGB tangent-space normal map):
      cylindrical strand cross-section normal + cuticle slope

Usage (from repo root):
  blender -b --factory-startup --python tools/blender/bake_face_maps.py
"""
import argparse
import os
import sys

import bmesh
import bpy
import numpy as np
from mathutils import Vector

MPFB = "bl_ext.user_default.mpfb"


def log(*a):
    print("[bake_face]", *a, flush=True)


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument("--athlete", default="OpenFifa/Assets/Art/Characters/Athlete/Athlete.fbx")
    p.add_argument("--out-dir", default="OpenFifa/Assets/Resources/Face")
    p.add_argument("--samples", type=int, default=24)
    return p.parse_args(argv)


def save_rgba_png(path, arr_float_bottom_up):
    """Save (H, W, 4) float32 [0..1] bottom-to-top array via Blender's PNG writer (8-bit RGBA)."""
    h, w, c = arr_float_bottom_up.shape
    assert c == 4
    arr = np.clip(arr_float_bottom_up, 0.0, 1.0).astype(np.float32)
    img = bpy.data.images.new("_tmp_export", width=w, height=h, alpha=True)
    # Keep linear buffer so Blender writes exact 8-bit values without double-gamma conversion.
    img.colorspace_settings.name = 'Non-Color'
    img.pixels.foreach_set(arr.ravel())
    img.filepath_raw = os.path.abspath(path)
    img.file_format = 'PNG'
    img.save()
    bpy.data.images.remove(img)
    log(f"wrote {path} ({w}x{h})")


def save_rgb_png(path, arr_float_bottom_up):
    """Save (H, W, 3) float32 [0..1] bottom-to-top array via Blender's PNG writer (8-bit RGB)."""
    h, w, c = arr_float_bottom_up.shape
    assert c == 3
    rgba = np.ones((h, w, 4), dtype=np.float32)
    rgba[:, :, :3] = np.clip(arr_float_bottom_up, 0.0, 1.0)
    img = bpy.data.images.new("_tmp_export_rgb", width=w, height=h, alpha=False)
    img.colorspace_settings.name = 'Non-Color'
    img.pixels.foreach_set(rgba.ravel())
    img.filepath_raw = os.path.abspath(path)
    img.file_format = 'PNG'
    img.save()
    bpy.data.images.remove(img)
    log(f"wrote {path} ({w}x{h})")


def smoothstep_np(e0, e1, x):
    t = np.clip((x - e0) / np.maximum(e1 - e0, 1e-6), 0.0, 1.0)
    return t * t * (3.0 - 2.0 * t)


def hash_3d(ix, iy, iz):
    n = ix.astype(np.int64) * 15731 + iy.astype(np.int64) * 789221 + iz.astype(np.int64) * 1376312589
    n = ((n << 13) ^ n) & 0x7FFFFFFF
    m = (n * (n * n * 15731 + 789221) + 1376312589) & 0x7FFFFFFF
    return 1.0 - m.astype(np.float32) / 1073741824.0


def value_noise_3d(x, y, z):
    ix = np.floor(x).astype(np.int32)
    iy = np.floor(y).astype(np.int32)
    iz = np.floor(z).astype(np.int32)
    fx = x - ix
    fy = y - iy
    fz = z - iz
    ux = fx * fx * (3.0 - 2.0 * fx)
    uy = fy * fy * (3.0 - 2.0 * fy)
    uz = fz * fz * (3.0 - 2.0 * fz)

    c000 = hash_3d(ix, iy, iz)
    c100 = hash_3d(ix + 1, iy, iz)
    c010 = hash_3d(ix, iy + 1, iz)
    c110 = hash_3d(ix + 1, iy + 1, iz)
    c001 = hash_3d(ix, iy, iz + 1)
    c101 = hash_3d(ix + 1, iy, iz + 1)
    c011 = hash_3d(ix, iy + 1, iz + 1)
    c111 = hash_3d(ix + 1, iy + 1, iz + 1)

    nx00 = c000 + (c100 - c000) * ux
    nx10 = c010 + (c110 - c010) * ux
    nx01 = c001 + (c101 - c001) * ux
    nx11 = c011 + (c111 - c011) * ux
    nxy0 = nx00 + (nx10 - nx00) * uy
    nxy1 = nx01 + (nx11 - nx01) * uy
    return 0.5 + 0.5 * (nxy0 + (nxy1 - nxy0) * uz)


def rasterize_uv_geometry(me, res):
    """Rasterize M_Body triangles onto (res, res) UV0 space to get exact 3D position and normal per pixel."""
    bm = bmesh.new()
    bm.from_mesh(me)
    bm.faces.ensure_lookup_table()
    # Delete M_Eyes faces so only M_Body UVs are rasterized.
    bmesh.ops.delete(bm, geom=[f for f in bm.faces if f.material_index != 0], context='FACES_ONLY')
    bmesh.ops.triangulate(bm, faces=bm.faces[:])
    bm.verts.ensure_lookup_table()
    bm.faces.ensure_lookup_table()
    bm.normal_update()

    uv_lay = bm.loops.layers.uv.active
    pos_buf = np.zeros((res, res, 3), dtype=np.float32)
    nrm_buf = np.zeros((res, res, 3), dtype=np.float32)
    mask = np.zeros((res, res), dtype=bool)

    for f in bm.faces:
        l0, l1, l2 = f.loops[0], f.loops[1], f.loops[2]
        uv0 = l0[uv_lay].uv
        uv1 = l1[uv_lay].uv
        uv2 = l2[uv_lay].uv
        x0, y0 = uv0.x * res, uv0.y * res
        x1, y1 = uv1.x * res, uv1.y * res
        x2, y2 = uv2.x * res, uv2.y * res

        denom = (y1 - y2) * (x0 - x2) + (x2 - x1) * (y0 - y2)
        if abs(denom) < 1e-6:
            continue

        ix_min = max(0, int(np.floor(min(x0, x1, x2))))
        ix_max = min(res - 1, int(np.ceil(max(x0, x1, x2))))
        iy_min = max(0, int(np.floor(min(y0, y1, y2))))
        iy_max = min(res - 1, int(np.ceil(max(y0, y1, y2))))
        if ix_min > ix_max or iy_min > iy_max:
            continue

        xs = np.arange(ix_min, ix_max + 1, dtype=np.float32) + 0.5
        ys = np.arange(iy_min, iy_max + 1, dtype=np.float32) + 0.5
        gx, gy = np.meshgrid(xs, ys)

        w0 = ((y1 - y2) * (gx - x2) + (x2 - x1) * (gy - y2)) / denom
        w1 = ((y2 - y0) * (gx - x2) + (x0 - x2) * (gy - y2)) / denom
        w2 = 1.0 - w0 - w1
        inside = (w0 >= -1e-3) & (w1 >= -1e-3) & (w2 >= -1e-3)
        if not np.any(inside):
            continue

        p0 = np.array(l0.vert.co, dtype=np.float32)
        p1 = np.array(l1.vert.co, dtype=np.float32)
        p2 = np.array(l2.vert.co, dtype=np.float32)
        n0 = np.array(l0.vert.normal, dtype=np.float32)
        n1 = np.array(l1.vert.normal, dtype=np.float32)
        n2 = np.array(l2.vert.normal, dtype=np.float32)

        sub_p = (
            w0[inside, None] * p0[None, :]
            + w1[inside, None] * p1[None, :]
            + w2[inside, None] * p2[None, :]
        )
        sub_n = (
            w0[inside, None] * n0[None, :]
            + w1[inside, None] * n1[None, :]
            + w2[inside, None] * n2[None, :]
        )
        sub_n /= np.maximum(np.linalg.norm(sub_n, axis=1, keepdims=True), 1e-6)

        sub_mask = mask[iy_min:iy_max + 1, ix_min:ix_max + 1]
        sub_pos = pos_buf[iy_min:iy_max + 1, ix_min:ix_max + 1]
        sub_nrm = nrm_buf[iy_min:iy_max + 1, ix_min:ix_max + 1]
        sub_pos[inside] = sub_p
        sub_nrm[inside] = sub_n
        sub_mask[inside] = True

    bm.free()

    # Dilate mask by 6 pixels to eliminate UV seam mip bleeding.
    cur_mask = mask.copy()
    for _ in range(6):
        grown = cur_mask.copy()
        for dy, dx in ((-1, 0), (1, 0), (0, -1), (0, 1)):
            sm = np.roll(cur_mask, (dy, dx), axis=(0, 1))
            sp = np.roll(pos_buf, (dy, dx), axis=(0, 1))
            sn = np.roll(nrm_buf, (dy, dx), axis=(0, 1))
            fill = (~grown) & sm
            pos_buf[fill] = sp[fill]
            nrm_buf[fill] = sn[fill]
            grown |= fill
        cur_mask = grown

    return pos_buf, nrm_buf, mask, cur_mask


def bake_cycles_ao(lod0, res, samples):
    """Bake real geometric Ambient Occlusion on Athlete_LOD0 (M_Body only; M_Eyes occludes rays)."""
    ao_img = bpy.data.images.new("_CyclesAO", width=res, height=res, alpha=False)
    ao_img.colorspace_settings.name = 'Non-Color'
    mat_body = lod0.data.materials[0]
    mat_body.use_nodes = True
    nt = mat_body.node_tree
    tex_node = nt.nodes.new("ShaderNodeTexImage")
    tex_node.image = ao_img
    nt.nodes.active = tex_node

    sc = bpy.context.scene
    sc.render.engine = 'CYCLES'
    sc.cycles.device = 'CPU'
    sc.cycles.samples = samples
    sc.cycles.use_denoising = False
    sc.render.bake.margin = 8
    sc.render.bake.margin_type = 'EXTEND'
    if sc.world is None:
        sc.world = bpy.data.worlds.new("World")
    sc.world.light_settings.distance = 0.22

    bpy.ops.object.select_all(action='DESELECT')
    lod0.select_set(True)
    bpy.context.view_layer.objects.active = lod0
    bpy.ops.object.bake(type='AO')

    buf = np.empty(res * res * 4, dtype=np.float32)
    ao_img.pixels.foreach_get(buf)
    ao_r = buf.reshape((res, res, 4))[:, :, 0].copy()
    bpy.data.images.remove(ao_img)
    return ao_r


def generate_face_maps(athlete_path, out_dir, samples):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    sc = bpy.context.scene
    sc.unit_settings.system = 'METRIC'
    sc.unit_settings.scale_length = 1.0
    bpy.ops.import_scene.fbx(filepath=os.path.abspath(athlete_path))

    lod0 = bpy.data.objects["Athlete_LOD0"]
    # Remove lower LODs from scene before Cycles bake so LOD1/LOD2 do not self-occlude LOD0!
    for obj_name in ("Athlete_LOD1", "Athlete_LOD2"):
        other = bpy.data.objects.get(obj_name)
        if other is not None:
            bpy.data.objects.remove(other, do_unlink=True)
    me = lod0.data

    # Extract exact eyeball centers on Athlete_LOD0.
    eye_l = [me.vertices[vi].co.copy() for p in me.polygons if p.material_index == 1 for vi in p.vertices if me.vertices[vi].co.x > 0]
    eye_r = [me.vertices[vi].co.copy() for p in me.polygons if p.material_index == 1 for vi in p.vertices if me.vertices[vi].co.x < 0]
    ec_l = sum(eye_l, Vector()) / len(eye_l)
    ec_r = sum(eye_r, Vector()) / len(eye_r)
    er_l = sum((v - ec_l).length for v in eye_l) / len(eye_l)
    er_r = sum((v - ec_r).length for v in eye_r) / len(eye_r)
    log(f"L eye center={ec_l[:]} radius={er_l:.4f}")

    res = 1024
    log("Baking Cycles AO (1024x1024)...")
    ao_r = bake_cycles_ao(lod0, res, samples)

    log("Rasterizing UV0 3D positions & normals...")
    pos, nrm, raw_mask, valid_mask = rasterize_uv_geometry(me, res)
    px, py, pz = pos[:, :, 0], pos[:, :, 1], pos[:, :, 2]
    nx, ny, nz = nrm[:, :, 0], nrm[:, :, 1], nrm[:, :, 2]
    ax = np.abs(px)

    # Face mask (front-facing head region).
    on_head = valid_mask & (pz > 1.54)
    front_face = on_head & (py < -0.07) & (ny < 0.2)

    # --- R: Baked AO + subtle crevice darkening (nostrils, lip parting seam, without boxy mouth stain) ---
    ao = np.where(valid_mask, np.clip(ao_r, 0.0, 1.0), 1.0)
    # Oral crease inside tight elliptical mouth opening only (smoothly fades to zero outside lip corners).
    lip_line_dist = np.sqrt((ax / 0.022) ** 2 + ((pz - 1.6485) / 0.0022) ** 2)
    mouth_cavity = front_face * (1.0 - smoothstep_np(0.45, 1.0, lip_line_dist)) * smoothstep_np(-0.156, -0.145, py)
    ao *= 1.0 - 0.32 * mouth_cavity
    # Nostril hollows.
    d_nostril = np.sqrt(((ax - 0.0092) / 0.0052) ** 2 + ((py + 0.163) / 0.0046) ** 2 + ((pz - 1.6695) / 0.0036) ** 2)
    nostril_cav = (1.0 - smoothstep_np(0.45, 1.05, d_nostril)) * front_face * np.clip(-nz * 1.5 + 0.3, 0.0, 1.0)
    ao *= 1.0 - 0.45 * nostril_cav
    # Lip parting seam shadow (softly tapered at mouth corners).
    corner_fade = 1.0 - smoothstep_np(0.012, 0.024, ax)
    lip_seam = front_face * corner_fade * (1.0 - smoothstep_np(0.0004, 0.0018, np.abs(pz - 1.6485)))
    ao *= 1.0 - 0.30 * lip_seam
    ao = np.clip(ao, 0.14, 1.0)

    # --- G: Soft anatomical hemoglobin warmth (lips, cheeks, nose tip/bridge, ears, chin) ---
    warmth = np.full((res, res), 0.04, dtype=np.float32)
    # Anatomical lip contour: cupid's bow & lower lip fullness around mouth center z=1.6485, y<-0.150.
    bow_lift = 0.0014 * np.cos(np.clip(ax / 0.012, 0.0, 1.0) * np.pi) * (pz > 1.6485)
    lip_w = 0.0235 * (1.0 - 0.14 * np.clip((pz - 1.6485) / 0.008, -1.0, 1.0))
    lip_h = np.where(pz > 1.6485, 0.0064 + bow_lift, 0.0076)
    d_lip = np.sqrt((ax / np.maximum(lip_w, 1e-4)) ** 2 + ((pz - 1.6485) / np.maximum(lip_h, 1e-4)) ** 2)
    lips_mask = (1.0 - smoothstep_np(0.55, 1.02, d_lip)) * front_face * (1.0 - smoothstep_np(-0.160, -0.150, py))
    upper_lip_mask = lips_mask * smoothstep_np(1.647, 1.651, pz)
    warmth = np.maximum(warmth, 0.62 * lips_mask + 0.12 * upper_lip_mask)

    # Cheeks (soft zygomatic apple warmth).
    d_cheek = np.sqrt(((ax - 0.042) / 0.032) ** 2 + ((pz - 1.682) / 0.028) ** 2 + ((py + 0.142) / 0.028) ** 2)
    cheek_mask = (1.0 - smoothstep_np(0.0, 1.0, d_cheek)) * front_face
    warmth = np.maximum(warmth, 0.28 * cheek_mask)

    # Nose bridge & tip warmth.
    d_nose = np.sqrt((ax / 0.015) ** 2 + ((pz - 1.684) / 0.024) ** 2)
    nose_mask = (1.0 - smoothstep_np(0.15, 1.0, d_nose)) * front_face * (1.0 - smoothstep_np(-0.168, -0.154, py))
    warmth = np.maximum(warmth, 0.28 * nose_mask)

    # Ear cartilage warmth.
    ear_mask = on_head & (ax > 0.071) & (py > -0.052) & (py < -0.010) & (pz > 1.672) & (pz < 1.748)
    warmth = np.maximum(warmth, 0.30 * ear_mask.astype(np.float32))

    # Chin / brow subtle flush.
    d_chin = np.sqrt((ax / 0.024) ** 2 + ((pz - 1.618) / 0.016) ** 2)
    warmth = np.maximum(warmth, 0.16 * (1.0 - smoothstep_np(0.15, 1.0, d_chin)) * front_face)

    # --- B: Natural organic eyebrow hair tufts + subtle upper/lower eyelash margin ---
    t_bx = np.clip((ax - 0.0145) / 0.0395, 0.0, 1.0)
    z_brow = 1.7385 + 0.0024 * np.sin(t_bx * np.pi) - 0.0042 * (t_bx ** 1.7)
    brow_half_h = 0.0044 * (1.0 - 0.58 * (t_bx ** 1.35))
    in_brow_x = smoothstep_np(0.0130, 0.0195, ax) * (1.0 - smoothstep_np(0.044, 0.055, ax))
    in_brow_z = 1.0 - smoothstep_np(brow_half_h * 0.28, brow_half_h * 1.15, np.abs(pz - z_brow))
    brow_env = in_brow_x * in_brow_z * front_face * (1.0 - smoothstep_np(-0.145, -0.130, py))

    # Soft multi-scale organic hair density (avoids repeating vertical barcode stripes).
    ca, sa = np.cos(0.42), np.sin(0.42)
    bu = ax * ca + (pz - z_brow) * sa
    bv = -ax * sa + (pz - z_brow) * ca
    hair_wave = value_noise_3d(bu * 460.0, bv * 1550.0, py * 420.0)
    hair_fine = value_noise_3d(bu * 920.0 + 3.7, bv * 2900.0 - 1.9, py * 750.0)
    brow_strands = smoothstep_np(0.24, 0.80, 0.58 * hair_wave + 0.42 * hair_fine)
    brow_mask = brow_env * (0.48 + 0.52 * brow_strands)

    # Upper & lower eyelash margin around the true 3D eyeball proximity.
    dist_l = np.sqrt((px - ec_l.x) ** 2 + (py - ec_l.y) ** 2 + (pz - ec_l.z) ** 2) - er_l
    dist_r = np.sqrt((px - ec_r.x) ** 2 + (py - ec_r.y) ** 2 + (pz - ec_r.z) ** 2) - er_r
    dist_eye = np.minimum(dist_l, dist_r)
    near_lid = (1.0 - smoothstep_np(0.0004, 0.0028, dist_eye)) * front_face * (1.0 - smoothstep_np(-0.145, -0.138, py))
    upper_lid = near_lid * smoothstep_np(ec_l.z - 0.001, ec_l.z + 0.004, pz)
    lower_lid = near_lid * (1.0 - smoothstep_np(ec_l.z - 0.004, ec_l.z + 0.001, pz)) * 0.40
    lash_strands = 0.65 + 0.35 * smoothstep_np(0.3, 0.8, np.sin(ax * 5200.0 + pz * 800.0) * 0.5 + 0.5)
    lash_mask = np.maximum(upper_lid, lower_lid) * lash_strands

    brow_lash = np.clip(np.maximum(brow_mask * 0.92, lash_mask * 0.88), 0.0, 1.0)

    # --- A: Facial & body skin roughness (T-zone oiliness, damp lips, matte cheeks) ---
    roughness = np.full((res, res), 0.58, dtype=np.float32)
    # T-zone: forehead center + nose bridge/tip + inner chin.
    d_forehead = np.sqrt((ax / 0.032) ** 2 + ((pz - 1.760) / 0.022) ** 2)
    tzone_fh = (1.0 - smoothstep_np(0.2, 1.0, d_forehead)) * front_face
    tzone_nose = nose_mask
    tzone_chin = (1.0 - smoothstep_np(0.2, 1.0, d_chin)) * front_face
    tzone = np.clip(np.maximum(tzone_fh, np.maximum(tzone_nose, 0.7 * tzone_chin)), 0.0, 1.0)
    # Subtle micro-oiliness breakup so specular never looks plasticky.
    sebum_var = value_noise_3d(px * 420.0, py * 420.0, pz * 420.0)
    roughness = roughness - 0.16 * tzone + 0.04 * (sebum_var - 0.5)
    roughness = roughness * (1.0 - lips_mask) + (0.30 + 0.03 * sebum_var) * lips_mask
    roughness = roughness * (1.0 - brow_mask * 0.6) + 0.72 * (brow_mask * 0.6)
    roughness = np.clip(roughness, 0.24, 0.85)

    ao_data = np.stack([ao, warmth, brow_lash, roughness], axis=-1)
    save_rgba_png(os.path.join(out_dir, "AthleteFace_AOData.png"), ao_data)

    # --- Tangent-space Normal Map (AthleteFace_Normal.png) ---
    log("Generating AthleteFace_Normal.png (1024x1024)...")
    # Multi-scale 3D skin pores + vertical lip creases + eyebrow hair grain.
    p_fine = value_noise_3d(px * 2600.0, py * 2600.0, pz * 2600.0)
    p_med = value_noise_3d(px * 1300.0 + 7.1, py * 1300.0 - 3.4, pz * 1300.0 + 2.9)
    # Pore dimples (inverted sharp peaks -> small recessed pores).
    pores = -((1.0 - np.abs(p_fine * 2.0 - 1.0)) ** 2) * 0.55 - ((1.0 - np.abs(p_med * 2.0 - 1.0)) ** 2) * 0.45

    pore_weight = (0.18 + 0.82 * front_face.astype(np.float32)) * (1.0 - 0.85 * lips_mask)
    pore_weight *= 0.65 + 0.55 * tzone  # sharper pores on nose/forehead/inner cheeks

    # Vertical lip creases along X across lips.
    lip_creases = (np.sin(px * 2200.0 + p_med * 3.2) * 0.65 + np.sin(px * 4100.0 + p_fine * 2.0) * 0.35) * lips_mask

    # Eyebrow directional hair ridges.
    brow_ridges = (hair_fine * 2.0 - 1.0) * brow_env * 0.8

    height = (pores * pore_weight * 0.00042) + (lip_creases * 0.00055) + (brow_ridges * 0.00045)
    # Zero out outside valid UV islands.
    height *= valid_mask.astype(np.float32)

    # Compute gradients along UV +U (x) and +V (y) divided by physical UV texel step (m).
    dp_du = np.linalg.norm(np.roll(pos, -1, axis=1) - np.roll(pos, 1, axis=1), axis=-1) * 0.5
    dp_dv = np.linalg.norm(np.roll(pos, -1, axis=0) - np.roll(pos, 1, axis=0), axis=-1) * 0.5
    dh_du = (np.roll(height, -1, axis=1) - np.roll(height, 1, axis=1)) / np.maximum(dp_du * 2.0, 2e-4)
    dh_dv = (np.roll(height, -1, axis=0) - np.roll(height, 1, axis=0)) / np.maximum(dp_dv * 2.0, 2e-4)

    # Suppress spikes right across UV island boundaries where pos jumps.
    seam_jump = (dp_du > 0.006) | (dp_dv > 0.006) | (~raw_mask)
    dh_du[seam_jump] = 0.0
    dh_dv[seam_jump] = 0.0

    # Clamp extreme slopes for clean 8-bit quantization.
    dh_du = np.clip(dh_du, -0.75, 0.75)
    dh_dv = np.clip(dh_dv, -0.75, 0.75)

    tnx = -dh_du
    tny = -dh_dv
    tnz = np.ones_like(tnx)
    tlen = np.sqrt(tnx * tnx + tny * tny + tnz * tnz)
    nrm_rgb = np.stack([
        0.5 + 0.5 * (tnx / tlen),
        0.5 + 0.5 * (tny / tlen),
        0.5 + 0.5 * (tnz / tlen),
    ], axis=-1)
    save_rgb_png(os.path.join(out_dir, "AthleteFace_Normal.png"), nrm_rgb)


def generate_skin_sss_lut(out_dir):
    """Penner (2011) Pre-Integrated Skin Subsurface Scattering LUT (256x256 RGB).
    U = 0.5 * (N.L) + 0.5, V = curvature (1/R, normalized)."""
    res = 256
    # Sum-of-Gaussians skin reflectance diffusion profile (variance mm^2, RGB weights).
    gaussians = [
        (0.0064, np.array([0.233, 0.455, 0.649], dtype=np.float32)),
        (0.0484, np.array([0.100, 0.336, 0.344], dtype=np.float32)),
        (0.1870, np.array([0.118, 0.198, 0.000], dtype=np.float32)),
        (0.5670, np.array([0.113, 0.007, 0.007], dtype=np.float32)),
        (1.9900, np.array([0.358, 0.004, 0.000], dtype=np.float32)),
        (7.4100, np.array([0.078, 0.000, 0.000], dtype=np.float32)),
    ]

    u = (np.arange(res, dtype=np.float32) + 0.5) / res
    v = (np.arange(res, dtype=np.float32) + 0.5) / res
    cos_theta = np.clip(u * 2.0 - 1.0, -1.0, 1.0)
    theta = np.arccos(cos_theta)  # (W,)

    # Curvature 1/R in mm^-1: v=0 -> R=80mm (flat forehead/cheek), v=1 -> R=0.6mm (sharp ear/nose alae).
    curv = 0.0125 + (v ** 1.35) * 1.65  # (H,)
    radii = (1.0 / curv)[:, None]       # (H, 1)

    alpha = np.linspace(-np.pi, np.pi, 361, dtype=np.float32)  # integration angle
    chord = 2.0 * np.sin(np.abs(alpha) * 0.5)[None, :]         # (1, A)
    r_mm = radii * chord                                        # (H, A)

    # Evaluate diffusion kernel R(r_mm) for each row (H, A, 3).
    diff_rgb = np.zeros((res, res, 3), dtype=np.float32)
    kernel = np.zeros((res, len(alpha), 3), dtype=np.float32)
    for var, w in gaussians:
        g = np.exp(-(r_mm * r_mm) / (2.0 * var))[:, :, None]
        kernel += g * w[None, None, :]
    denom = np.sum(kernel, axis=1, keepdims=True)  # (H, 1, 3)
    kernel /= np.maximum(denom, 1e-8)

    # Convolve over cos(theta + alpha): result (H, W, 3).
    # angle_sum: (W, A)
    ndotl_ring = np.maximum(0.0, np.cos(theta[:, None] + alpha[None, :]))  # (W, A)
    for ch in range(3):
        diff_rgb[:, :, ch] = kernel[:, :, ch] @ ndotl_ring.T

    # Encode linear irradiance into sRGB for standard Unity color LUT texture sampling.
    diff_srgb = np.power(np.clip(diff_rgb, 0.0, 1.0), 1.0 / 2.2)
    save_rgb_png(os.path.join(out_dir, "SkinSSS_LUT.png"), diff_srgb)


def generate_hair_strand_maps(out_dir):
    """512x512 HairStrand_Alpha.png & HairStrand_Normal.png (u across strands, v=0 root -> v=1 tip)."""
    res = 512
    u = (np.arange(res, dtype=np.float32) + 0.5) / res
    v = (np.arange(res, dtype=np.float32) + 0.5) / res
    uu, vv = np.meshgrid(u, v)  # shape (512, 512), v=0 at bottom (root), v=1 at top (tip)

    n_strands = 18
    rng = np.random.default_rng(2027)
    alpha = np.zeros((res, res), dtype=np.float32)
    shade = np.full((res, res), 0.72, dtype=np.float32)
    slope_u = np.zeros((res, res), dtype=np.float32)
    slope_v = np.zeros((res, res), dtype=np.float32)

    # Solid root under-cap band (v < 0.28) fades smoothly into separated tapered strands toward tip (v -> 1).
    root_solid = 1.0 - smoothstep_np(0.22, 0.34, vv)
    alpha = np.maximum(alpha, root_solid)

    for s in range(n_strands):
        u_c0 = (s + 0.5) / n_strands + rng.uniform(-0.012, 0.012)
        wave_amp = rng.uniform(0.008, 0.022)
        wave_freq = rng.uniform(1.2, 2.8)
        wave_ph = rng.uniform(0.0, np.pi * 2.0)
        tip_v = rng.uniform(0.72, 1.00)
        base_hw = rng.uniform(0.022, 0.036)
        tone = rng.uniform(0.68, 1.00)

        u_center = u_c0 + wave_amp * np.sin(vv * wave_freq * np.pi + wave_ph) * smoothstep_np(0.05, 0.5, vv)
        # Wrap periodic distance in u.
        du = (uu - u_center + 0.5) % 1.0 - 0.5
        t_tip = smoothstep_np(0.32, tip_v, vv)
        hw = base_hw * (1.0 - 0.88 * (t_tip ** 1.25))
        in_len = 1.0 - smoothstep_np(tip_v - 0.03, tip_v, vv)
        norm_x = du / np.maximum(hw, 1e-4)
        s_cov = (1.0 - smoothstep_np(0.70, 1.02, np.abs(norm_x))) * in_len

        alpha = np.maximum(alpha, s_cov)
        # Cylindrical cross-section normal across strand width + subtle strand tint.
        mask_s = s_cov > 0.15
        nx_cyl = np.clip(norm_x, -0.95, 0.95)
        slope_u = np.where(mask_s, nx_cyl * 0.65, slope_u)
        slope_v = np.where(mask_s, 0.14 * np.cos(vv * 24.0 + wave_ph), slope_v)
        shade = np.where(mask_s, tone * (0.78 + 0.22 * (1.0 - nx_cyl * nx_cyl)), shade)

    # Fine micro-strand modulation even inside root band so hair never looks flat.
    micro = 0.85 + 0.15 * np.sin(uu * n_strands * 4.0 * np.pi + np.sin(vv * 12.0))
    rgb_alpha = np.clip(shade * micro * (0.82 + 0.18 * smoothstep_np(0.0, 0.45, vv)), 0.0, 1.0)
    hair_rgba = np.stack([rgb_alpha, rgb_alpha, rgb_alpha, np.clip(alpha, 0.0, 1.0)], axis=-1)
    save_rgba_png(os.path.join(out_dir, "HairStrand_Alpha.png"), hair_rgba)

    nz_h = np.sqrt(np.maximum(1.0 - slope_u * slope_u - slope_v * slope_v, 0.05))
    hair_nrm = np.stack([0.5 + 0.5 * slope_u, 0.5 + 0.5 * slope_v, 0.5 + 0.5 * nz_h], axis=-1)
    save_rgb_png(os.path.join(out_dir, "HairStrand_Normal.png"), hair_nrm)


def main():
    args = parse_args()
    os.makedirs(args.out_dir, exist_ok=True)
    generate_face_maps(args.athlete, args.out_dir, args.samples)
    generate_skin_sss_lut(args.out_dir)
    generate_hair_strand_maps(args.out_dir)


if __name__ == "__main__":
    main()
