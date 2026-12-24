using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace OpenFifa.Gameplay
{
    /// <summary>
    /// Loads and caches Blender-authored hyperreal stadium hero meshes and Cycles-baked 2K PBR maps from
    /// <c>Resources/Art/</c>, binding them cleanly to URP/Lit materials with graceful fallback when
    /// any asset is absent (e.g. stripped headless builds or unit tests).
    /// </summary>
    public static class HyperrealAssetBinder
    {
        private static readonly Dictionary<string, Material> MaterialCache = new Dictionary<string, Material>(StringComparer.Ordinal);
        private static Material _polycarbMat;

        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int BumpMapId = Shader.PropertyToID("_BumpMap");
        private static readonly int BumpScaleId = Shader.PropertyToID("_BumpScale");
        private static readonly int MetallicGlossMapId = Shader.PropertyToID("_MetallicGlossMap");
        private static readonly int OcclusionMapId = Shader.PropertyToID("_OcclusionMap");
        private static readonly int OcclusionStrengthId = Shader.PropertyToID("_OcclusionStrength");
        private static readonly int MetallicId = Shader.PropertyToID("_Metallic");
        private static readonly int SmoothnessId = Shader.PropertyToID("_Smoothness");

        /// <summary>
        /// Instantiates the FIFA-regulation (7.32m x 2.44m) Blender goal frame with curved rear stanchions and 2K PBR maps.
        /// Returns null if the asset is not present.
        /// </summary>
        public static GameObject TryInstantiateGoalFrame(Transform parent, int side, float goalLineZ, float goalWidth, float goalHeight)
        {
            var prefab = Resources.Load<GameObject>("Art/Stadium/GoalFrame_Pro");
            if (prefab == null) return null;

            var go = UnityEngine.Object.Instantiate(prefab, parent, false);
            go.name = "GoalFrame_Pro";
            go.transform.localPosition = new Vector3(0f, 0f, goalLineZ);
            // Exported with axis_forward=-Z, axis_up=Y: Blender +Y (behind the goal line) imports as Unity local -Z
            // (the FBX spans z = -2.25..+0.12), so the +Z goal (side > 0) is turned 180 degrees to put the frame
            // behind its goal line and the -Z goal keeps the import orientation.
            go.transform.localRotation = GoalFrameRotation(side);
            float sx = goalWidth / 7.32f;
            float sy = goalHeight / 2.44f;
            go.transform.localScale = new Vector3(sx, sy, 1f);

            var mat = GetOrBuildPbrMaterial("Art/Stadium/GoalFrame", defaultSmoothness: 0.55f, bumpScale: 0.9f);
            if (mat != null) ApplyMaterial(go, mat, polycarbSlotName: null);
            return go;
        }

        /// <summary>
        /// Rotation that puts the goal frame's depth (FBX local -Z) behind the goal line of the goal at
        /// <c>side * HalfLength</c>, i.e. pointing away from the pitch centre.
        /// </summary>
        public static Quaternion GoalFrameRotation(int side) =>
            side > 0 ? Quaternion.Euler(0f, 180f, 0f) : Quaternion.identity;

        /// <summary>Distance from the Dugout_Pro origin to its back wall (FBX local -Z), in metres.</summary>
        public const float DugoutBackDepth = 1.5f;

        /// <summary>
        /// Instantiates the 6.0m Blender technical-area dugout with translucent polycarbonate canopy and 8 Recaro seats.
        /// The opening faces local +Z, so pass a rotation whose forward points at the pitch.
        /// </summary>
        public static GameObject TryInstantiateDugout(Transform parent, string name, Vector3 position, Quaternion rotation, float targetWidth)
        {
            var prefab = Resources.Load<GameObject>("Art/Stadium/Dugout_Pro");
            if (prefab == null) return null;

            var go = UnityEngine.Object.Instantiate(prefab, parent, false);
            go.name = name;
            go.transform.localPosition = position;
            go.transform.localRotation = rotation;
            float sx = targetWidth > 0.5f ? targetWidth / 6.0f : 1f;
            go.transform.localScale = new Vector3(sx, 1f, 1f);

            var mat = GetOrBuildPbrMaterial("Art/Stadium/Dugout", defaultSmoothness: 0.52f, bumpScale: 0.95f);
            if (mat != null) ApplyMaterial(go, mat, polycarbSlotName: "M_Dugout_Polycarb");
            return go;
        }

        /// <summary>
        /// Instantiates the Blender pitchside broadcast box-lens camera on carbon-fiber fluid-head tripod.
        /// </summary>
        public static GameObject TryInstantiateBroadcastCamera(Transform parent, string name, Vector3 position, Quaternion rotation)
        {
            var prefab = Resources.Load<GameObject>("Art/Stadium/BroadcastCamera_Pro");
            if (prefab == null) return null;

            var go = UnityEngine.Object.Instantiate(prefab, parent, false);
            go.name = name;
            go.transform.localPosition = position;
            go.transform.localRotation = rotation;

            var mat = GetOrBuildPbrMaterial("Art/Stadium/BroadcastCamera", defaultSmoothness: 0.55f, bumpScale: 0.9f);
            if (mat != null) ApplyMaterial(go, mat, polycarbSlotName: null);
            return go;
        }

        /// <summary>
        /// Loads the Cycles-baked 2K physical 3D ryegrass blade normal map (tangent space, 1 m tile) when present.
        /// The baked albedo is not offered: it is a full-colour map, not a neutral x2 detail albedo.
        /// </summary>
        public static bool TryLoadTurfBladeDetailNormal(out Texture2D normal)
        {
            normal = Resources.Load<Texture2D>("Art/Turf/Turf_Blades_Normal");
            return normal != null;
        }

        private static Material GetOrBuildPbrMaterial(string resourcePrefix, float defaultSmoothness, float bumpScale)
        {
            if (MaterialCache.TryGetValue(resourcePrefix, out var cached) && cached != null) return cached;

            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            if (shader == null) return null;

            var mat = new Material(shader) { name = resourcePrefix.Replace('/', '_') };
            var albedo = Resources.Load<Texture2D>(resourcePrefix + "_Albedo");
            var normal = Resources.Load<Texture2D>(resourcePrefix + "_Normal");
            var metSmooth = Resources.Load<Texture2D>(resourcePrefix + "_MetallicSmoothness");
            var ao = Resources.Load<Texture2D>(resourcePrefix + "_AO");

            if (albedo != null)
            {
                if (mat.HasProperty(BaseMapId)) mat.SetTexture(BaseMapId, albedo);
                if (mat.HasProperty(MainTexId)) mat.SetTexture(MainTexId, albedo);
            }
            if (mat.HasProperty(BaseColorId)) mat.SetColor(BaseColorId, Color.white);
            if (mat.HasProperty(ColorId)) mat.SetColor(ColorId, Color.white);

            if (normal != null && mat.HasProperty(BumpMapId))
            {
                mat.SetTexture(BumpMapId, normal);
                if (mat.HasProperty(BumpScaleId)) mat.SetFloat(BumpScaleId, bumpScale);
                mat.EnableKeyword("_NORMALMAP");
            }
            if (metSmooth != null && mat.HasProperty(MetallicGlossMapId))
            {
                mat.SetTexture(MetallicGlossMapId, metSmooth);
                mat.EnableKeyword("_METALLICSPECGLOSSMAP");
                if (mat.HasProperty(MetallicId)) mat.SetFloat(MetallicId, 1f);
                if (mat.HasProperty(SmoothnessId)) mat.SetFloat(SmoothnessId, 1f);
            }
            else
            {
                if (mat.HasProperty(MetallicId)) mat.SetFloat(MetallicId, 0f);
                if (mat.HasProperty(SmoothnessId)) mat.SetFloat(SmoothnessId, defaultSmoothness);
            }
            if (ao != null && mat.HasProperty(OcclusionMapId))
            {
                mat.SetTexture(OcclusionMapId, ao);
                if (mat.HasProperty(OcclusionStrengthId)) mat.SetFloat(OcclusionStrengthId, 0.85f);
                mat.EnableKeyword("_OCCLUSIONMAP");
            }

            MaterialCache[resourcePrefix] = mat;
            return mat;
        }

        private static Material GetOrBuildPolycarbMaterial()
        {
            if (_polycarbMat != null) return _polycarbMat;
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            if (shader == null) return null;

            var m = new Material(shader) { name = "Dugout_Polycarb" };
            if (m.HasProperty("_Surface")) m.SetFloat("_Surface", 1f);
            if (m.HasProperty("_Blend")) m.SetFloat("_Blend", 0f);
            if (m.HasProperty("_SrcBlend")) m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            if (m.HasProperty("_DstBlend")) m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            if (m.HasProperty("_ZWrite")) m.SetFloat("_ZWrite", 0f);
            if (m.HasProperty("_Cull")) m.SetFloat("_Cull", (float)CullMode.Off);
            if (m.HasProperty(BaseColorId)) m.SetColor(BaseColorId, new Color(0.55f, 0.64f, 0.72f, 0.28f));
            if (m.HasProperty(SmoothnessId)) m.SetFloat(SmoothnessId, 0.90f);
            if (m.HasProperty(MetallicId)) m.SetFloat(MetallicId, 0.05f);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.SetOverrideTag("RenderType", "Transparent");
            m.renderQueue = (int)RenderQueue.Transparent;
            _polycarbMat = m;
            return m;
        }

        private static void ApplyMaterial(GameObject root, Material mainMat, string polycarbSlotName)
        {
            Material polyMat = !string.IsNullOrEmpty(polycarbSlotName) ? GetOrBuildPolycarbMaterial() : null;
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                var src = r.sharedMaterials;
                var dst = new Material[Mathf.Max(1, src.Length)];
                for (int i = 0; i < dst.Length; i++)
                {
                    bool isPoly = polyMat != null && i < src.Length && src[i] != null
                               && src[i].name.IndexOf(polycarbSlotName, StringComparison.OrdinalIgnoreCase) >= 0;
                    dst[i] = isPoly ? polyMat : mainMat;
                }
                r.sharedMaterials = dst;
                r.shadowCastingMode = ShadowCastingMode.On;
                r.receiveShadows = true;
            }
        }
    }
}
