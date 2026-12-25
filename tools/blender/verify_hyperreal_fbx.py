# SPDX-License-Identifier: AGPL-3.0-or-later
"""Re-import every hyperreal prop FBX the way Unity sees it and print a report.

    blender -b --factory-startup --python-exit-code 1 --python tools/blender/verify_hyperreal_fbx.py -- [--out report.json]

Imports with axis_forward=-Z / axis_up=Y and bake_space_transform so the object transform must come back as
identity (rotation 0, scale 1) if the export baked the space transform correctly. Reports triangles, UV layers and
range, overlapping-UV ratio, non-manifold edges, bounds (in Blender axes) and the texture files next to each FBX.
Exits 1 if the runtime dugout or one of its maps is missing, or if any FBX has no mesh, no UV layer, a non-identity
transform, UVs outside 0-1 or overlapping UVs. Authoring-only props that were not built are listed as skipped.
"""
import json
import os
import sys

import bmesh
import bpy
import numpy as np

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ART = os.path.join(REPO, "OpenFifa", "Assets", "Resources", "Art", "Stadium")       # runtime-loaded props
ART_SRC = os.path.join(REPO, "OpenFifa", "Assets", "Art", "Hyperreal", "Stadium")  # authoring-only props
ASSETS = [(ART_SRC, "GoalFrame_Pro.fbx", "GoalFrame"),
          (ART_SRC, "CornerFlag_Pro.fbx", "CornerFlag"), (ART, "Dugout_Pro.fbx", "Dugout"),
          (ART_SRC, "BroadcastCamera_Pro.fbx", "BroadcastCamera")]


def uv_overlap_ratio(me, res=1024):
    """Fraction of covered UV texels hit by more than one triangle (0 = no overlap)."""
    me.calc_loop_triangles()
    uv = np.empty(len(me.loops) * 2)
    me.uv_layers[0].data.foreach_get("uv", uv)
    uv = uv.reshape(-1, 2) * res
    cnt = np.zeros((res, res), np.int32)
    for t in me.loop_triangles:
        p = uv[list(t.loops)]
        x0, y0 = np.floor(p.min(0)).astype(int)
        x1, y1 = np.ceil(p.max(0)).astype(int)
        xs, ys = np.meshgrid(np.arange(max(0, x0), min(res, x1)) + 0.5, np.arange(max(0, y0), min(res, y1)) + 0.5)
        if xs.size == 0:
            continue
        a, b, c = p
        d = (b[1] - c[1]) * (a[0] - c[0]) + (c[0] - b[0]) * (a[1] - c[1])
        if abs(d) < 1e-12:
            continue
        l1 = ((b[1] - c[1]) * (xs - c[0]) + (c[0] - b[0]) * (ys - c[1])) / d
        l2 = ((c[1] - a[1]) * (xs - c[0]) + (a[0] - c[0]) * (ys - c[1])) / d
        inside = (l1 > 1e-3) & (l2 > 1e-3) & (1 - l1 - l2 > 1e-3)
        cnt[ys[inside].astype(int), xs[inside].astype(int)] += 1
    covered = (cnt > 0).sum()
    return float((cnt > 1).sum() / max(1, covered)), float(covered / res / res)


def main():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    out = argv[argv.index("--out") + 1] if "--out" in argv else None
    report = {}
    problems = []
    for folder, fbx, prefix in ASSETS:
        path = os.path.join(folder, fbx)
        if not os.path.exists(path):
            report[fbx] = {"missing": True}
            if folder == ART:
                problems.append(f"{fbx}: missing at {path}")
            else:
                print(fbx, "skipped (not built)", path)
            continue
        bpy.ops.wm.read_factory_settings(use_empty=True)
        bpy.ops.import_scene.fbx(filepath=path, axis_forward='-Z', axis_up='Y', bake_space_transform=True)
        objs = [o for o in bpy.data.objects if o.type == 'MESH']
        rep = {"size_mb": round(os.path.getsize(path) / 1e6, 3), "objects": []}
        if not objs:
            problems.append(f"{fbx}: no mesh")
        for o in objs:
            me = o.data
            if not me.uv_layers:
                problems.append(f"{fbx}: {o.name} has no UV layer")
                continue
            me.calc_loop_triangles()
            bm = bmesh.new()
            bm.from_mesh(me)
            nm = sum(1 for e in bm.edges if not e.is_manifold)
            bm.free()
            co = np.empty(len(me.vertices) * 3)
            me.vertices.foreach_get("co", co)
            co = co.reshape(-1, 3)
            uv = np.empty(len(me.loops) * 2)
            me.uv_layers[0].data.foreach_get("uv", uv)
            ov, cov = uv_overlap_ratio(me)
            rep["objects"].append({
                "name": o.name, "tris": len(me.loop_triangles), "verts": len(me.vertices),
                "location": [round(v, 5) for v in o.location], "rotation": [round(v, 5) for v in o.rotation_euler],
                "scale": [round(v, 5) for v in o.scale], "uv_layers": len(me.uv_layers),
                "uv_min": round(float(uv.min()), 4), "uv_max": round(float(uv.max()), 4),
                "uv_overlap_ratio": round(ov, 5), "uv_coverage": round(cov, 3),
                "non_manifold_edges": nm, "material_slots": [s.material.name for s in o.material_slots if s.material],
                "bounds_min": [round(float(v), 4) for v in co.min(0)], "bounds_max": [round(float(v), 4) for v in co.max(0)],
                "size": [round(float(v), 4) for v in co.max(0) - co.min(0)],
            })
            if any(abs(v) > 1e-4 for v in (*o.location, *o.rotation_euler)) or any(abs(v - 1) > 1e-4 for v in o.scale):
                problems.append(f"{fbx}: {o.name} transform is not identity")
            if uv.min() < 0 or uv.max() > 1:
                problems.append(f"{fbx}: {o.name} UVs outside 0-1")
            if ov > 0.01:
                problems.append(f"{fbx}: {o.name} UV overlap {ov:.3f}")
        tex = sorted(f for f in os.listdir(folder) if f.startswith(prefix + "_") and f.endswith(".png"))
        if folder == ART:
            problems += [f"{fbx}: {prefix}_{m}.png missing" for m in ("Albedo", "Normal", "AO", "MetallicSmoothness")
                         if f"{prefix}_{m}.png" not in tex]
        rep["textures"] = {f: round(os.path.getsize(os.path.join(folder, f)) / 1e6, 2) for f in tex}
        report[fbx] = rep
        print(fbx, json.dumps(rep))
    if out:
        with open(out, "w") as f:
            json.dump(report, f, indent=2)
    if problems:
        print("FAILED:\n  " + "\n  ".join(problems))
        sys.exit(1)


main()
