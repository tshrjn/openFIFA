# Blender asset pipeline

Headless Blender scripts that build game assets reproducibly. The `.py` files are the source of truth; the exported
FBX files in `OpenFifa/Assets/Art/Characters/` are build outputs, committed so a Unity checkout works without Blender.

## Setup (once per machine, no sudo)

```bash
# Blender 5.2 LTS, portable
curl -LO https://download.blender.org/release/Blender5.2/blender-5.2.4-linux-x64.tar.xz   # check the .sha256 next to it
tar -xf blender-5.2.4-linux-x64.tar.xz -C ~/Blender && ln -sfn ~/Blender/blender-5.2.4-linux-x64/blender ~/.local/bin/blender
# MPFB 2.0.18 (MakeHuman for Blender) from extensions.blender.org
blender -b --factory-startup --command extension install-file -r user_default --enable add-on-mpfb-v2.0.18.zip
# NeDO Neural Physics add-on for Blender (Ni-zav/nedo-blender v1.6.0, powered by NVIDIA/DUT zhojyu/nedo)
blender -b --factory-startup --command extension install-file -r user_default --enable nedo_sim-1.6.0-linux-x64.zip
# Optional on older glibc Linux boxes: compile the native C99 AVX2/FMA accelerator locally
cc -O3 -march=native -ffast-math -shared -fPIC \
    ~/.config/blender/5.2/extensions/user_default/nedo_sim/core/native/nedo_core.c \
    -o ~/.config/blender/5.2/extensions/user_default/nedo_sim/core/native/libnedo_core_x86_64.so -lm -lpthread
```

Scripts enable MPFB themselves. Don't pass `--addons` on the command line: MPFB fails to register before its
preferences exist.

## athlete_body.py: the player body (asset 1)

```bash
blender -b --factory-startup --python tools/blender/athlete_body.py -- \
    [--out OpenFifa/Assets/Art/Characters/Athlete/Athlete.fbx] [--height-cm 183] [--build slim|average|stocky] \
    [--glb out.glb] [--report out.json] [--blend out.blend]
```

The script takes about 7 s and is deterministic. It runs these steps:

1. MPFB human: male, 25 y, "ideal" proportions, muscle/weight per `--build`, plus footballer targets (thighs,
   calves, V-taper, flat stomach, neck).
2. MPFB `game_engine` rig: 53 bones with Unreal-style names (`pelvis`, `spine_01..03`, `neck_01`, `head`,
   `upperarm_l`, `thigh_l`, `ball_l`, fingers). Unity Humanoid auto-maps these, and `KitBodyMapPostprocessor`
   already has them as fallback names.
3. Strips the MakeHuman helper geometry (joint cubes, teeth, tongue, tights) but keeps the eyeballs.
4. Poses the rig into a T-pose (arms along ±X, legs straight) and applies it as the rest pose, because the Quaternius
   clips and Unity's Humanoid muscle space assume a T-pose.
5. Boots: each foot below the ankle becomes a smooth shell (foot hull → voxel remesh → inflate), skinned from the
   nearest foot weights, and the hidden toe faces are deleted. The kit shader paints it as a boot.
6. Scales to `--height-cm` (default 183, the height the locomotion gait was measured on).
7. Moves `neck_01` so the modelled eyes sit 0.226 m above it, the height where `KitPaintHead` paints them. This also
   puts the crew collar at the base of the neck and the neck pivot where the clips expect it.
8. LODs: `Athlete_LOD0/1/2` (≈22k / 8k / 3k triangles), made with symmetric collapse decimation, which
   interpolates the skin weights. Each LOD keeps at most 4 influences per vertex, normalised. Unity builds the LOD
   Group from the suffixes.
9. FBX export: metres, -Z forward, Y up, no leaf bones, no animation, and two material slots (`M_Body`, `M_Eyes`).
   On import, `KitBodyMapPostprocessor` replaces both slots with the kit body material.

### Unity side

- `Assets/Art/Characters/Athlete/` is handled like the Quaternius folders (`QuaterniusImportPostprocessor.AthleteRoot`):
  Humanoid avatar created from the model, file scale 1:1, and the kit body map baked into UV2/UV3 on import.
- The capture scene uses the athlete unless `OPENFIFA_PLAYER_MODEL=mannequin` is set at build time (for A/B renders).
- Check an import with
  `Unity -batchmode -projectPath OpenFifa -executeMethod OpenFifa.Editor.AthleteImportReport.Run`.

## athlete_cloth.py: NeDO neural cloth jersey & shorts (asset 5)

```bash
blender -b --factory-startup --python tools/blender/athlete_cloth.py -- \
    [--out OpenFifa/Assets/Art/Characters/Athlete/Athlete.fbx] \
    [--normal-out OpenFifa/Assets/Resources/Cloth/AthleteCloth_Normal.png] \
    [--ao-out OpenFifa/Assets/Resources/Cloth/AthleteCloth_AO.png] \
    [--preview-dir /tmp/cloth_preview] [--report out.json]
```

Builds tailored 3D football jersey (ribbed crew collar, athletic short sleeves, overhanging cylindrical hem) and
shorts (elastic waistband, separated athletic thigh cuffs) meshes around the MPFB2 athlete body, runs a coupled
2-layer **NVIDIA NeDO** cloth simulation (`nedo_sim` native C99 AVX2/FMA solver with BVH body collider, self-collision,
and DAT contact truncation), bakes high-res tangent-space Normal (`1024x1024`) and smoothed AO (`512x512`) maps onto a
standardized Kit UV0 atlas (front/back torso, left/right sleeves, shorts), transfers smooth `game_engine` skeleton
weights with strict collar-yoke and per-leg shorts separation, encodes Vertex Color channels (`R=Tiny-NeDO pin`,
`G=garment ID 0/0.65/1.0` sRGB (shorts read as 0.38 linear), `B=AO`, `A=0 interior / 0.58 collar / 1 exterior`), prunes deep hidden interior torso faces, and exports skinned
`Athlete_LOD0/1/2` (~17.0k / 7.7k / 3.4k tris) within iPad budgets.

The maps go straight to `Resources/Cloth/`, where `AthleteBody.ApplyGarmentMaps` loads them. Commit them together with
the FBX of the same run. `athlete_body.py` builds only the body this script starts from, but its default `--out` is the
same `Athlete.fbx`: pass another path, or the 3D kit is lost.

The face maps, `AthleteFace_MicroTile.png` and `AthleteCloth_KnitTile.png` come from `generate_face_maps.py` (plain
Python with numpy and Pillow).

 Runtime GPU cloth (`TinyNedoJerseyCloth`)
uses the compressed Apache-2.0 `tiny_nedo_v2_w32.f16.bytes` (`22.5 KB`) / `tiny_nedo_v3_w32.f16.bytes` (`26.8 KB`)
weights and compute shaders in `OpenFifa/Assets/Resources/Cloth/`. It is off by default
(`TinyNedoJerseyCloth.GlobalEnabled`): the solver does not yet converge on this garment mesh, so matches render the
skinned, offline-draped garment.

## Conventions for further assets

- **Units and axes**: metres, Blender Z-up / -Y front. Export FBX with `-Z` forward and `Y` up; don't bake space
  transforms on armatures.
- **Format**: use FBX for anything skinned (Unity's native importer, Humanoid avatars). glTF (`com.unity.cloud.gltfast`)
  is only worth adding for static props that need PBR materials to come across automatically.
- **Rig**: the MPFB `game_engine` skeleton for every human (players, referees, crowd impostors), in a T-pose rest
  pose, at most 4 weights per vertex.
- **Materials**: the project is URP (17.3, `URPRendererData`). Export placeholder materials only, and assign URP
  Lit or kit shader materials in an import postprocessor so a re-import never loses them.
- **Naming**: `<Asset>_LOD<n>` for LOD meshes, `M_<Name>` for material slots, and one folder per asset under
  `Assets/Art/`.
- **Binaries**: the repo doesn't use git-lfs yet. Keep the FBX small (Athlete.fbx is about 2.5 MB). Commit only
  maps the game loads (`Resources/Art/Ball`, `Stadium`, `Turf`: about 13 MB of plain blobs with their FBX). Bigger sets, or bakes nothing
  loads yet, need git-lfs first (`*.fbx *.png *.exr *.blend filter=lfs` in `.gitattributes`).
- **Licences**: MakeHuman / MPFB assets (base mesh, targets, rigs, weights) are CC0. The MPFB code is GPL-3 but
  it never ships in the game; only its output does.

## Hyperreal props: stadium hero props

Shared helpers live in `hyperreal_lib.py` (Cycles/AgX setup, blender-assembly sweeps and checks, high-to-low baking,
Unity FBX export and re-import verification, numpy grass) and `hyperreal_capture.py` (orthographic capture, PNG output
and downsampling). The scripts run in stages so a single stage can be re-run. Editable `.blend` files and inspection
renders go to the review directory (default `~/GameDev/review/blender-hyperreal/track_a`, `track_b` for turf and hair,
override with `--review`), never into git.
The bake and export stages write straight over the maps and FBX in `Assets/`, also at low `--samples` / `--res`: check
`git status` after a trial run.

```bash
# goal frame, corner flag, dugout, broadcast camera (scenes: goal, dugout, kit = flag + camera)
blender -b --factory-startup --python tools/blender/build_stadium_hero_props.py -- \
    --stage all [--only goal,flag,dugout,camera] [--samples 64] [--pct 50]
```

Only what the game loads at runtime goes under `Resources/` (Unity ships that folder whole in the player). Authoring
outputs nothing loads yet go to `Assets/Art/Hyperreal/`, which is git-ignored: re-run the scripts to get them, or restore
the bakes made for PR #73 with
`git fetch origin pull/73/head && git restore --source=efd3ded05ba3aeffba78c60364099c700c3f8da9 -- OpenFifa/Assets/Art/Hyperreal OpenFifa/Assets/Art/Hyperreal.meta`.

| Asset | FBX | Maps | Notes |
|---|---|---|---|
| Goal frame | `Art/Hyperreal/Stadium/GoalFrame_Pro.fbx` | `GoalFrame_*` 2048 | inner opening 7.32 x 2.44 m, depth 2.255 m; not wired: its curved rear D-stanchions (top run 0.85 m, ground 2.20 m) do not follow the game's flat net / sim net box (roof to 1.0 m, straight slope to 2.0 m at the ground). Re-export with a matching rear profile before wiring it in |
| Dugout | `Resources/Art/Stadium/Dugout_Pro.fbx` | `Dugout_*` 1024 (baked at 2048, averaged down) | slots `M_Dugout` + `M_Dugout_Polycarb` (transparent); opens toward Unity +Z, back wall at z = -1.5 |
| Broadcast camera | `Art/Hyperreal/Stadium/BroadcastCamera_Pro.fbx` | `BroadcastCamera_*` 1024 | lens faces Unity +Z (forward); not wired: its ~2 m footprint does not fit behind the goal line between the sim's dead-ball containment (6 m) and the end-stand fascia (7.7 m), so it needs a stand-platform placement |
| Corner flag | `Art/Hyperreal/Stadium/CornerFlag_Pro.fbx` | `CornerFlag_*` 1024 | pole 1.55 m; not wired yet |
| Raw roughness | | `Art/Hyperreal/Stadium/*_Roughness.png` | already packed into `*_MetallicSmoothness.png` alpha |

Runtime materials clone the URP/Lit templates in `Resources/OpenFootball/ShaderKeep/KeepHeroPropLit*.mat` so the player
build keeps their keyword variants; add a keep material if you bind a new keyword set.

- Import settings come from `Assets/Editor/HyperrealAssetImportPostprocessor.cs`, by path and file suffix (`_Albedo`,
  `_Normal`, `_AO`, `_Roughness`, `_MetallicSmoothness`, `_AlbedoAlpha`). Change them there: Inspector edits are reverted
  on reimport.
- Normal maps are tangent space, OpenGL (+Y): no green flip.
- `*_MetallicSmoothness.png` is the URP Lit metallic map: R = metallic, A = smoothness (1 - roughness). Albedo is
  sRGB; Normal, Roughness, AO and MetallicSmoothness are linear.
- Commit runtime maps at their import size (dugout 1024, turf 512): the importer drops anything above it.
- The dugout seats are neutral grey so they clash with no club: the dugout does not take club colours. The committed
  `Dugout_Albedo.png` was recoloured to match `mat_leather()`, so a `stadium_dugout.blend` built before that needs
  `--only dugout --stage build,bake,export`: `bake` alone brings the crimson seats back, and without `export` the new maps may not fit
  the committed FBX (Blender versions pack the UVs differently).
- Axes: exported with -Z forward / Y up and the space transform baked, so the Unity import has rotation 0 and scale 1.
  Blender +Y (goal depth, dugout back) becomes Unity -Z, and Blender +X becomes Unity -X.
- The match ball is not built here: `Resources/Art/Ball/` holds the 12-panel `MatchBall_Pro` (r = 0.11 m) from the
  ball-physics work, with its own URP material and import settings.
- The goal net, grass, stands and LED boards in the renders are render-only set dressing; they are not exported.
- Verify the exports the way Unity sees them (identity transform, tris, UV overlap, manifold, sizes):
  `blender -b --factory-startup --python-exit-code 1 --python tools/blender/verify_hyperreal_fbx.py -- --out report.json`

### Turf, concrete and hair bakes

```bash
blender -b --factory-startup --python tools/blender/bake_hyperreal_turf.py -- --stage all          # turf + concrete
blender -b --factory-startup --python tools/blender/build_hyperreal_hair_grooms.py -- --stage all  # hair atlas + grooms
```

- `Resources/Art/Turf/Turf_Blades_Normal.png` is the only runtime turf map: a 1 m periodic tile, imported at 512. The
  `OpenFifa/Turf` shader fades it in for close-ups only (`_BladeNormalMap`, under about 1 cm per pixel, tiers with
  `TurfDetailSize >= 512`). Its 2-4 mm blades average out to flat turf at broadcast distance, so the procedural detail
  normal stays in charge there. The bake re-centres it so its mean normal is +Z
  (the mowing lean comes from the game's per-stripe base normal). The baked albedo is full-colour, not a neutral x2
  detail albedo, so it stays in `Art/Hyperreal/Turf/` with the AO and roughness.
- Concrete (`Art/Hyperreal/Stadium/StadiumConcrete_*`) and the hair grooms (`Art/Hyperreal/Hair/`) are not wired into
  the game yet.
