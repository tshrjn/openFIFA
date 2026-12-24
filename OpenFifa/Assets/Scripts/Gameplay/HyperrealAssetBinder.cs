using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace OpenFifa.Gameplay
{
    /// <summary>
    /// Loads and caches Blender-authored hyperreal stadium hero meshes and Cycles-baked PBR maps from
    /// <c>Resources/Art/</c>, binding them to URP/Lit materials with graceful fallback when any asset is absent
    /// (e.g. stripped headless builds or unit tests).
    /// </summary>
    /// <remarks>
    /// Materials are cloned from the ShaderKeep templates (<see cref="PropLitTemplateResource"/>,
    /// <see cref="PropTransparentTemplateResource"/>) so the player build keeps the URP/Lit keyword variants they use;
    /// a bare <c>new Material(URP/Lit)</c> with runtime keywords would hit stripped variants outside the editor.
    /// Mesh extents (goal depth, dugout back wall) are read from the imported meshes, not copied from the Blender
    /// script, so a re-export cannot silently drift from the placement code.
    /// </remarks>
    public static class HyperrealAssetBinder
    {
        public const string GoalFrameResource = "Art/Stadium/GoalFrame_Pro";
        public const string DugoutResource = "Art/Stadium/Dugout_Pro";
        public const string BroadcastCameraResource = "Art/Stadium/BroadcastCamera_Pro";
        public const string TurfBladeNormalResource = "Art/Turf/Turf_Blades_Normal";
        public const string PropLitTemplateResource = "OpenFootball/ShaderKeep/KeepHeroPropLit";
        public const string PropTransparentTemplateResource = "OpenFootball/ShaderKeep/KeepHeroPropLitTransparent";

        /// <summary>Inner opening the goal frame is modelled at (FIFA 7.32 m x 2.44 m); used to fit other goal sizes.</summary>
        public const float GoalFrameModelInnerWidth = 7.32f, GoalFrameModelInnerHeight = 2.44f;

        /// <summary>World size of one tile of the baked turf blade normal map (bake_hyperreal_turf.py: 1 m periodic patch).</summary>
        public const float TurfBladeTileMetres = 1f;

        private static readonly Dictionary<string, Material> MaterialCache = new Dictionary<string, Material>(StringComparer.Ordinal);
        private static readonly HashSet<string> WarnedMissing = new HashSet<string>(StringComparer.Ordinal);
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
        /// Instantiates the Blender goal frame (curved rear D-stanchions) behind the goal line at <paramref name="goalLineZ"/>.
        /// The frame is fitted to the goal size and its depth is scaled so the rear ground/anchor bar sits on
        /// <paramref name="netBottomDepth"/>, where the procedural net's bottom edge (and the ball sim's net) ends.
        /// Returns null if the asset is not present.
        /// </summary>
        public static GameObject TryInstantiateGoalFrame(Transform parent, int side, float goalLineZ, float goalWidth,
            float goalHeight, float netBottomDepth)
        {
            var prefab = Load<GameObject>(GoalFrameResource);
            if (prefab == null) return null;

            var go = UnityEngine.Object.Instantiate(prefab, parent, false);
            go.name = "GoalFrame_Pro";
            float depthScale = GoalFrameDepthScale(LocalBounds(go), netBottomDepth);
            go.transform.localPosition = new Vector3(0f, 0f, goalLineZ);
            go.transform.localRotation = GoalFrameRotation(side);
            go.transform.localScale = new Vector3(goalWidth / GoalFrameModelInnerWidth,
                goalHeight / GoalFrameModelInnerHeight, depthScale);

            var mat = GetOrBuildPbrMaterial("Art/Stadium/GoalFrame", defaultSmoothness: 0.55f, bumpScale: 0.9f);
            if (mat != null) ApplyMaterial(go, mat, polycarbSlotName: null, ShadowCastingMode.On);
            return go;
        }

        /// <summary>
        /// Rotation that puts the goal frame's depth behind the goal line of the goal at <c>side * HalfLength</c>.
        /// GoalFrame_Pro.fbx is exported with axis_forward=-Z, axis_up=Y: Blender +Y (behind the goal line) imports as
        /// Unity local -Z, so the +Z goal is turned 180 degrees and the -Z goal keeps the import orientation.
        /// </summary>
        public static Quaternion GoalFrameRotation(int side) =>
            side > 0 ? Quaternion.Euler(0f, 180f, 0f) : Quaternion.identity;

        /// <summary>
        /// Z scale that brings the frame's rearmost point (local <c>-bounds.min.z</c>) to <paramref name="netBottomDepth"/>.
        /// Returns 1 for a degenerate mesh.
        /// </summary>
        public static float GoalFrameDepthScale(Bounds localBounds, float netBottomDepth)
        {
            float depth = -localBounds.min.z;
            return depth > 0.1f && netBottomDepth > 0f ? netBottomDepth / depth : 1f;
        }

        /// <summary>
        /// Instantiates the Blender technical-area dugout (translucent polycarbonate canopy, 8 seats) at native scale.
        /// The opening faces local +Z, so pass a <paramref name="facing"/> whose forward points at the pitch; the back
        /// wall (local <c>bounds.min.z</c>) is placed on <paramref name="backWallCentre"/>. Shadows are off, like the
        /// rest of the near-side furniture that <c>NearSideOccluderCuller</c> hides and shows.
        /// </summary>
        public static GameObject TryInstantiateDugout(Transform parent, string name, Vector3 backWallCentre, Quaternion facing)
        {
            var prefab = Load<GameObject>(DugoutResource);
            if (prefab == null) return null;

            var go = UnityEngine.Object.Instantiate(prefab, parent, false);
            go.name = name;
            float backDepth = -LocalBounds(go).min.z;
            go.transform.localRotation = facing;
            go.transform.localPosition = backWallCentre + facing * new Vector3(0f, 0f, backDepth);

            var mat = GetOrBuildPbrMaterial("Art/Stadium/Dugout", defaultSmoothness: 0.52f, bumpScale: 0.95f);
            if (mat != null) ApplyMaterial(go, mat, polycarbSlotName: "M_Dugout_Polycarb", ShadowCastingMode.Off);
            return go;
        }

        /// <summary>
        /// Instantiates the Blender pitchside broadcast box-lens camera on its carbon-fibre tripod (lens along local +Z).
        /// </summary>
        public static GameObject TryInstantiateBroadcastCamera(Transform parent, string name, Vector3 position, Quaternion rotation)
        {
            var prefab = Load<GameObject>(BroadcastCameraResource);
            if (prefab == null) return null;

            var go = UnityEngine.Object.Instantiate(prefab, parent, false);
            go.name = name;
            go.transform.localPosition = position;
            go.transform.localRotation = rotation;

            var mat = GetOrBuildPbrMaterial("Art/Stadium/BroadcastCamera", defaultSmoothness: 0.55f, bumpScale: 0.9f);
            if (mat != null) ApplyMaterial(go, mat, polycarbSlotName: null, ShadowCastingMode.On);
            return go;
        }

        /// <summary>
        /// Loads the Cycles-baked 2K physical 3D ryegrass blade normal map (tangent space, <see cref="TurfBladeTileMetres"/>
        /// per tile) when present. The baked albedo is not offered: it is a full-colour map, not a neutral x2 detail albedo.
        /// </summary>
        public static bool TryLoadTurfBladeDetailNormal(out Texture2D normal)
        {
            normal = Load<Texture2D>(TurfBladeNormalResource);
            return normal != null;
        }

        /// <summary>Axis-aligned bounds of every mesh under <paramref name="root"/>, in <paramref name="root"/>'s local space.</summary>
        public static Bounds LocalBounds(GameObject root)
        {
            var toRoot = root.transform.worldToLocalMatrix;
            bool any = false;
            var result = new Bounds();
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null) continue;
                var b = mf.sharedMesh.bounds;
                var m = toRoot * mf.transform.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    var c = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1f : 1f,
                        (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
                    var p = m.MultiplyPoint3x4(c);
                    if (!any) { result = new Bounds(p, Vector3.zero); any = true; }
                    else result.Encapsulate(p);
                }
            }
            return result;
        }

        /// <summary>
        /// Resources.Load that warns once per path (editor and development builds) when the asset is missing, so a
        /// silent fall back to the procedural props is visible in the console and capture logs.
        /// </summary>
        private static T Load<T>(string path) where T : UnityEngine.Object
        {
            var asset = Resources.Load<T>(path);
            if (asset == null && Debug.isDebugBuild && WarnedMissing.Add(path))
                Debug.LogWarning($"[HyperrealAssetBinder] Resources/{path} ({typeof(T).Name}) not found; using the procedural fallback.");
            return asset;
        }

        private static Material NewLitMaterial(string templateResource)
        {
            var template = Resources.Load<Material>(templateResource);
            if (template != null) return new Material(template);
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            return shader != null ? new Material(shader) : null;
        }

        private static Material GetOrBuildPbrMaterial(string resourcePrefix, float defaultSmoothness, float bumpScale)
        {
            if (MaterialCache.TryGetValue(resourcePrefix, out var cached) && cached != null) return cached;

            var mat = NewLitMaterial(PropLitTemplateResource);
            if (mat == null) return null;
            mat.name = resourcePrefix.Replace('/', '_');
            var albedo = Load<Texture2D>(resourcePrefix + "_Albedo");
            var normal = Load<Texture2D>(resourcePrefix + "_Normal");
            var metSmooth = Load<Texture2D>(resourcePrefix + "_MetallicSmoothness");
            var ao = Load<Texture2D>(resourcePrefix + "_AO");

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
            else mat.DisableKeyword("_NORMALMAP");

            if (metSmooth != null && mat.HasProperty(MetallicGlossMapId))
            {
                mat.SetTexture(MetallicGlossMapId, metSmooth);
                mat.EnableKeyword("_METALLICSPECGLOSSMAP");
                // With the map, URP Lit takes metallic from R and smoothness = A * _Smoothness. _Metallic stays 0 so a
                // variant without the map degrades to dielectric rather than chrome.
                if (mat.HasProperty(MetallicId)) mat.SetFloat(MetallicId, 0f);
                if (mat.HasProperty(SmoothnessId)) mat.SetFloat(SmoothnessId, 1f);
            }
            else
            {
                mat.DisableKeyword("_METALLICSPECGLOSSMAP");
                if (mat.HasProperty(MetallicId)) mat.SetFloat(MetallicId, 0f);
                if (mat.HasProperty(SmoothnessId)) mat.SetFloat(SmoothnessId, defaultSmoothness);
            }

            if (ao != null && mat.HasProperty(OcclusionMapId))
            {
                mat.SetTexture(OcclusionMapId, ao);
                if (mat.HasProperty(OcclusionStrengthId)) mat.SetFloat(OcclusionStrengthId, 0.85f);
                mat.EnableKeyword("_OCCLUSIONMAP");
            }
            else mat.DisableKeyword("_OCCLUSIONMAP");

            MaterialCache[resourcePrefix] = mat;
            return mat;
        }

        private static Material GetOrBuildPolycarbMaterial()
        {
            if (_polycarbMat != null) return _polycarbMat;
            var m = NewLitMaterial(PropTransparentTemplateResource);
            if (m == null) return null;
            m.name = "Dugout_Polycarb";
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

        private static void ApplyMaterial(GameObject root, Material mainMat, string polycarbSlotName, ShadowCastingMode shadows)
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
                r.shadowCastingMode = shadows;
                r.receiveShadows = true;
            }
        }
    }
}
