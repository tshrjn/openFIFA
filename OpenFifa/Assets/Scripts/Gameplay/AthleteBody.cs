using System;
using OpenFifa.Core;
using UnityEngine;

namespace OpenFifa.Gameplay
{
    /// <summary>
    /// Helpers for the Blender athlete body (see <see cref="AthleteHeadSpace"/>): detection, the kit shader's head
    /// parameters, per-player height/build/facial morphs, runtime expression/sweat updates, and the transform that
    /// carries mannequin head-bone-space meshes (hair caps) onto the athlete head.
    /// </summary>
    public static class AthleteBody
    {
        /// <summary>
        /// Stride of the locomotion clips on the UAL2 mannequin relative to the athlete, which the gait table
        /// (<see cref="LocomotionGaitTable"/>) is measured on. Foot fore-aft excursion per cycle, LocomotionClipMeasure
        /// -measureDump, 2026-11-14: athlete / mannequin = walk 1.025, jog 1.049, sprint 1.057. The athlete's legs are
        /// longer (hip to ankle 0.93 m vs 0.83 m) and Humanoid retargeting keeps joint angles.
        /// </summary>
        public const float MannequinGaitScale = 1f / 1.05f;

        /// <summary>Value for <see cref="PlayerAnimationDriver.GaitScale"/> on this model.</summary>
        public static float GaitScaleFor(GameObject model) => IsAthlete(model) ? 1f : MannequinGaitScale;

        /// <summary>Reference height (cm) of the unscaled Athlete.fbx (1.83 m).</summary>
        public const float ReferenceHeightCm = 183f;
        public const float MinHeightScale = 0.90f;
        public const float MaxHeightScale = 1.14f;

        private const string BuildSlimShape = "Build_Slim";
        private const string BuildStockyShape = "Build_Stocky";
        private const string ExprBlinkShape = "Expr_Blink";
        private const string ExprEffortShape = "Expr_Effort";
        private const string ExprShoutShape = "Expr_Shout";
        private const string ExprSmileShape = "Expr_Smile";

        public const string ClothNormalResourcePath = "Cloth/AthleteCloth_Normal";
        public const string ClothAOResourcePath = "Cloth/AthleteCloth_AO";
        public const string ClothKnitTileResourcePath = "Cloth/AthleteCloth_KnitTile";
        public const string FaceDetailNormalResourcePath = "Face/AthleteFace_DetailNormal";
        public const string FaceDetailMaskResourcePath = "Face/AthleteFace_DetailMask";
        public const string FaceMicroTileResourcePath = "Face/AthleteFace_MicroTile";
        public const string FaceIrisBrowResourcePath = "Face/AthleteFace_IrisAndBrow";

        private static readonly int HeadParamsId = KitShaderIds.HeadParams;
        private static Texture2D _cachedClothNormal;
        private static Texture2D _cachedClothAO;
        private static Texture2D _cachedClothKnitTile;
        private static bool _clothMapsLoaded;
        private static Texture2D _cachedFaceNormal;
        private static Texture2D _cachedFaceMask;
        private static Texture2D _cachedFaceMicroTile;
        private static Texture2D _cachedFaceIrisBrow;
        private static bool _faceMapsLoaded;

        /// <summary>True when any skinned renderer under the model is an athlete body LOD.</summary>
        public static bool IsAthlete(GameObject model)
        {
            if (model == null) return false;
            foreach (var smr in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (smr.sharedMesh != null && smr.sharedMesh.name.StartsWith(AthleteHeadSpace.MeshPrefix)) return true;
            return false;
        }

        /// <summary>
        /// True when the athlete model carries 3D NeDO garment meshes encoded via Vertex Color G
        /// (0 = body, 0.38 linear = shorts, 1.0 = jersey; produced by tools/blender/athlete_cloth.py).
        /// </summary>
        public static bool HasGarmentMesh(GameObject model)
        {
            if (model == null) return false;
            foreach (var smr in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mesh = smr.sharedMesh;
                if (mesh == null || !mesh.name.StartsWith(AthleteHeadSpace.MeshPrefix)) continue;
                if (!mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color)) continue;
                if (!mesh.isReadable) return true; // baked with vertex color attribute from athlete_cloth.py
                var colors = mesh.colors32;
                if (colors != null && colors.Length > 0)
                {
                    bool hasBody = false, hasCloth = false;
                    for (int i = 0; i < colors.Length; i++)
                    {
                        byte g = colors[i].g;
                        if (g < 40) hasBody = true;
                        else if (g > 180) hasCloth = true;
                        if (hasBody && hasCloth) return true;
                    }
                }
            }
            return false;
        }

        /// <summary>Kit shader head parameters (centre y, centre z, half width, half depth) for the athlete head.</summary>
        public static Vector4 HeadParams =>
            new Vector4(AthleteHeadSpace.CentreKitY, AthleteHeadSpace.CentreKitZ, AthleteHeadSpace.HalfWidth, AthleteHeadSpace.HalfDepth);

        public static void ApplyHeadParams(Material material)
        {
            if (material == null) return;
            if (material.HasProperty(HeadParamsId)) material.SetVector(HeadParamsId, HeadParams);
            ApplyFaceDetailMaps(material);
        }

        /// <summary>Binds the 2K/4K facial micro-pore normal, zone specular/SSS mask, and 1K iris/brow atlas.</summary>
        public static void ApplyFaceDetailMaps(Material material, Texture2D customFaceAlbedo = null)
        {
            if (material == null || !material.HasProperty(KitShaderIds.HasFaceDetailNormal)) return;
            if (!_faceMapsLoaded)
            {
                _faceMapsLoaded = true;
                _cachedFaceNormal = Resources.Load<Texture2D>(FaceDetailNormalResourcePath);
                _cachedFaceMask = Resources.Load<Texture2D>(FaceDetailMaskResourcePath);
                _cachedFaceMicroTile = Resources.Load<Texture2D>(FaceMicroTileResourcePath);
                _cachedFaceIrisBrow = Resources.Load<Texture2D>(FaceIrisBrowResourcePath);
            }
            if (_cachedFaceNormal != null)
            {
                material.SetTexture(KitShaderIds.FaceDetailNormal, _cachedFaceNormal);
                material.SetFloat(KitShaderIds.HasFaceDetailNormal, 1f);
            }
            if (_cachedFaceMask != null)
            {
                material.SetTexture(KitShaderIds.FaceDetailMask, _cachedFaceMask);
                material.SetFloat(KitShaderIds.HasFaceDetailMask, 1f);
            }
            if (_cachedFaceMicroTile != null && material.HasProperty(KitShaderIds.HasFaceMicroTile))
            {
                material.SetTexture(KitShaderIds.FaceMicroTile, _cachedFaceMicroTile);
                material.SetFloat(KitShaderIds.HasFaceMicroTile, 1f);
            }
            if (_cachedFaceIrisBrow != null)
            {
                material.SetTexture(KitShaderIds.FaceIrisBrowTex, _cachedFaceIrisBrow);
                material.SetFloat(KitShaderIds.HasFaceIrisBrow, 1f);
            }
            if (customFaceAlbedo != null)
            {
                material.SetTexture(KitShaderIds.FaceAlbedoOverride, customFaceAlbedo);
                material.SetFloat(KitShaderIds.HasFaceAlbedoOverride, 1f);
            }
        }

        /// <summary>Enables 3D NeDO garment shading and binds the baked cloth Normal/AO maps when present.</summary>
        public static void ApplyGarmentMaps(Material material, bool hasGarment)
        {
            if (material == null || !material.HasProperty(KitShaderIds.HasGarmentMesh)) return;
            material.SetFloat(KitShaderIds.HasGarmentMesh, hasGarment ? 1f : 0f);
            if (!hasGarment) return;

            if (!_clothMapsLoaded)
            {
                _clothMapsLoaded = true;
                _cachedClothNormal = Resources.Load<Texture2D>(ClothNormalResourcePath);
                _cachedClothAO = Resources.Load<Texture2D>(ClothAOResourcePath);
                _cachedClothKnitTile = Resources.Load<Texture2D>(ClothKnitTileResourcePath);
            }
            if (_cachedClothNormal != null)
            {
                material.SetTexture(KitShaderIds.ClothNormalMap, _cachedClothNormal);
                material.SetFloat(KitShaderIds.HasClothNormalMap, 1f);
            }
            if (_cachedClothAO != null)
            {
                material.SetTexture(KitShaderIds.ClothAOMap, _cachedClothAO);
                material.SetFloat(KitShaderIds.HasClothAOMap, 1f);
            }
            if (_cachedClothKnitTile != null && material.HasProperty(KitShaderIds.HasClothKnitTile))
            {
                material.SetTexture(KitShaderIds.ClothKnitTile, _cachedClothKnitTile);
                material.SetFloat(KitShaderIds.HasClothKnitTile, 1f);
            }
        }

        /// <summary>Clamped uniform scale factor for a player's height in cm relative to the 183 cm athlete rig.</summary>
        public static float HeightScale(int heightCm) =>
            heightCm > 0 ? Mathf.Clamp(heightCm / ReferenceHeightCm, MinHeightScale, MaxHeightScale) : 1f;

        /// <summary>
        /// Applies per-player height scaling to the model/visual transform without disturbing any parent physics/collider root.
        /// </summary>
        public static void ApplyHeightScale(GameObject model, int heightCm)
        {
            if (model == null) return;
            float scale = HeightScale(heightCm);
            model.transform.localScale = new Vector3(scale, scale, scale);
        }

        /// <summary>Sets Build_Slim / Build_Stocky blendshape weights on all skinned LODs with blendshapes.</summary>
        public static void ApplyBuild(GameObject model, string build)
        {
            if (model == null) return;
            float slim = string.Equals(build, "slim", StringComparison.OrdinalIgnoreCase) ? 100f : 0f;
            float stocky = string.Equals(build, "stocky", StringComparison.OrdinalIgnoreCase) ? 100f : 0f;
            foreach (var smr in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mesh = smr.sharedMesh;
                if (mesh == null || mesh.blendShapeCount == 0) continue;
                int iSlim = mesh.GetBlendShapeIndex(BuildSlimShape);
                if (iSlim >= 0) smr.SetBlendShapeWeight(iSlim, slim);
                int iStocky = mesh.GetBlendShapeIndex(BuildStockyShape);
                if (iStocky >= 0) smr.SetBlendShapeWeight(iStocky, stocky);
            }
        }

        /// <summary>Applies the 10 deterministic Face_* identity blendshape weights from <paramref name="look"/>.</summary>
        public static void ApplyFaceMorphs(GameObject model, PlayerLook look)
        {
            if (model == null || look == null || look.FaceMorphWeights == null) return;
            int count = Mathf.Min(PlayerLook.FaceMorphNames.Length, look.FaceMorphWeights.Length);
            foreach (var smr in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mesh = smr.sharedMesh;
                if (mesh == null || mesh.blendShapeCount == 0) continue;
                // JerseyRenderer drives this shape set with its own calibrated weights; two names overlap.
                if (JerseyRenderer.HasCraniofacialShapes(mesh)) continue;
                for (int i = 0; i < count; i++)
                {
                    int idx = mesh.GetBlendShapeIndex(PlayerLook.FaceMorphNames[i]);
                    if (idx >= 0) smr.SetBlendShapeWeight(idx, Mathf.Clamp01(look.FaceMorphWeights[i]) * 100f);
                }
            }
        }

        /// <summary>
        /// Lightweight runtime update driving skin sweat gloss (_SkinSweat) and facial expression blendshapes
        /// (Expr_Blink, Expr_Effort, Expr_Shout, Expr_Smile) across Athlete_LOD0 and Athlete_LOD1.
        /// </summary>
        public static void UpdateDynamicAppearance(GameObject model, float sweat01, bool blink, float effort, float shout, float smile)
        {
            if (model == null) return;
            var jersey = model.GetComponent<JerseyRenderer>();
            if (jersey != null)
            {
                jersey.UpdateDynamicAppearance(sweat01, blink, effort, shout, smile);
                return;
            }

            float sweat = Mathf.Clamp01(sweat01);
            float wBlink = blink ? 100f : 0f;
            float wEffort = Mathf.Clamp01(effort) * 100f;
            float wShout = Mathf.Clamp01(shout) * 100f;
            float wSmile = Mathf.Clamp01(smile) * 100f;

            foreach (var smr in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mats = smr.sharedMaterials;
                if (mats != null && mats.Length > 0 && mats[0] != null && mats[0].HasProperty(KitShaderIds.SkinSweat))
                    mats[0].SetFloat(KitShaderIds.SkinSweat, sweat);

                var mesh = smr.sharedMesh;
                if (mesh == null || mesh.blendShapeCount == 0) continue;
                SetBlendIfPresent(smr, mesh, ExprBlinkShape, wBlink);
                SetBlendIfPresent(smr, mesh, ExprEffortShape, wEffort);
                SetBlendIfPresent(smr, mesh, ExprShoutShape, wShout);
                SetBlendIfPresent(smr, mesh, ExprSmileShape, wSmile);
            }
        }

        private static void SetBlendIfPresent(SkinnedMeshRenderer smr, Mesh mesh, string shapeName, float weight)
        {
            int idx = mesh.GetBlendShapeIndex(shapeName);
            if (idx >= 0) smr.SetBlendShapeWeight(idx, weight);
        }

        /// <summary>
        /// Local pose for a child of the athlete head bone whose mesh was built in mannequin head-bone space around the
        /// mannequin head centre: maps the mannequin head frame onto the athlete head frame (same kit-space offsets).
        /// </summary>
        public static void MannequinHeadToAthlete(out Vector3 localPosition, out Quaternion localRotation)
        {
            var mFront = new Vector3(0f, MannequinHeadSpace.FrontBoneY, MannequinHeadSpace.FrontBoneZ);
            var mUp = new Vector3(0f, MannequinHeadSpace.UpBoneY, MannequinHeadSpace.UpBoneZ);
            var aFront = new Vector3(0f, AthleteHeadSpace.FrontBoneY, AthleteHeadSpace.FrontBoneZ);
            var aUp = new Vector3(0f, AthleteHeadSpace.UpBoneY, AthleteHeadSpace.UpBoneZ);
            localRotation = Quaternion.LookRotation(aFront, aUp) * Quaternion.Inverse(Quaternion.LookRotation(mFront, mUp));
            var mCentre = new Vector3(MannequinHeadSpace.CentreBoneX, MannequinHeadSpace.CentreBoneY, MannequinHeadSpace.CentreBoneZ);
            var aCentre = new Vector3(AthleteHeadSpace.CentreBoneX, AthleteHeadSpace.CentreBoneY, AthleteHeadSpace.CentreBoneZ);
            localPosition = aCentre - localRotation * mCentre;
        }
    }
}
