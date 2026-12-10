using System.Collections.Generic;
using OpenFifa.Core;
using UnityEngine;

namespace OpenFifa.Gameplay
{
    /// <summary>
    /// Hair attachment for player heads:
    /// - On the Blender athlete (<see cref="AthleteBody.IsAthlete"/>), loads the matching UV-mapped hair FBX from
    ///   <c>Resources/Hair/</c> (<c>Hair_BuzzFade</c>, <c>Hair_ShortCrop</c>, <c>Hair_Parted</c>, <c>Hair_Curly</c>,
    ///   <c>Hair_Afro</c>, <c>Hair_Braids</c>, <c>Hair_LongTied</c>) using <c>OpenFifaHair.mat</c> with per-player
    ///   <c>_HairColor</c>, parented directly to the head bone with zero local offset. <see cref="HairStyle.Bald"/>
    ///   spawns no hair mesh (leaving clean scalp skin).
    /// - Falls back to procedural ellipsoid hair caps (<see cref="GetMesh"/>) in isolated tests or on Quaternius
    ///   mannequins (where styles with volume: <see cref="HairStyle.Curly"/> and <see cref="HairStyle.Tied"/> get caps
    ///   and shorter styles are painted by the kit shader).
    ///
    /// Head constants are the Quaternius mannequin's, as logged by KitBodyMapPostprocessor ("head-bone space").
    /// </summary>
    public static class HairCapBuilder
    {
        /// <summary>Head-bone-space position of the kit-space point (0, 0.201, -0.012) (head centre incl. neck).</summary>
        private static readonly Vector3 HeadCentreBone = new Vector3(MannequinHeadSpace.CentreBoneX, MannequinHeadSpace.CentreBoneY, MannequinHeadSpace.CentreBoneZ);
        private const float HeadCentreKitY = MannequinHeadSpace.CentreKitY;
        private const float HeadCentreKitZ = MannequinHeadSpace.CentreKitZ;
        private static readonly Vector3 KitUpInBone = new Vector3(0f, MannequinHeadSpace.UpBoneY, MannequinHeadSpace.UpBoneZ);
        private static readonly Vector3 KitFrontInBone = new Vector3(0f, MannequinHeadSpace.FrontBoneY, MannequinHeadSpace.FrontBoneZ);

        /// <summary>Cranium ellipsoid in kit space (centre y/z, radii x/y/z), metres.</summary>
        private static readonly Vector3 CraniumCentre = new Vector3(0f, 0.240f, -0.012f);
        private static readonly Vector3 CraniumRadii = new Vector3(0.090f, 0.106f, 0.121f);

        private static readonly Dictionary<HairStyle, Mesh> Meshes = new Dictionary<HairStyle, Mesh>();
        private static readonly Dictionary<HairStyle, Mesh> LoadedMeshes = new Dictionary<HairStyle, Mesh>();
        private static readonly Dictionary<Color32, Material> Materials = new Dictionary<Color32, Material>();
        private static readonly Dictionary<Color32, Material> HairShaderMaterials = new Dictionary<Color32, Material>();
        private static Material _hairMaterialTemplate;
        private static bool _hairTemplateLoaded;
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int SmoothnessId = Shader.PropertyToID("_Smoothness");
        private static readonly int CullId = Shader.PropertyToID("_Cull");

        /// <summary>Resources path for the Blender hair FBX matching <paramref name="style"/>, or null for Bald.</summary>
        public static string ResourcePathFor(HairStyle style)
        {
            switch (style)
            {
                case HairStyle.Buzz: return "Hair/Hair_BuzzFade";
                case HairStyle.Short: return "Hair/Hair_ShortCrop";
                case HairStyle.Parted: return "Hair/Hair_Parted";
                case HairStyle.Curly: return "Hair/Hair_Curly";
                case HairStyle.Afro: return "Hair/Hair_Afro";
                case HairStyle.Braids: return "Hair/Hair_Braids";
                case HairStyle.Tied: return "Hair/Hair_LongTied";
                default: return null;
            }
        }

        /// <summary>Loads and caches the Blender hair FBX mesh for <paramref name="style"/>, or null if Bald/missing.</summary>
        public static Mesh LoadHairMesh(HairStyle style)
        {
            string path = ResourcePathFor(style);
            if (string.IsNullOrEmpty(path)) return null;
            if (LoadedMeshes.TryGetValue(style, out var cached) && cached != null) return cached;
            var prefab = Resources.Load<GameObject>(path);
            var mf = prefab != null ? prefab.GetComponentInChildren<MeshFilter>(true) : null;
            Mesh mesh = mf != null ? mf.sharedMesh : Resources.Load<Mesh>(path);
            if (mesh != null) LoadedMeshes[style] = mesh;
            return mesh;
        }

        /// <summary>True for mannequin styles that need a procedural hair cap mesh.</summary>
        public static bool NeedsMesh(HairStyle style) => style == HairStyle.Curly || style == HairStyle.Tied;

        /// <summary>True for styles that attach a 3D hair mesh (all non-Bald styles on Athlete).</summary>
        public static bool NeedsMesh(HairStyle style, bool isAthlete) =>
            isAthlete ? style != HairStyle.Bald : NeedsMesh(style);

        /// <summary>
        /// Adds (or replaces) the hair mesh under the model's head bone. Returns the renderer, or null when the style
        /// is Bald / painted-only or the model has no humanoid head bone.
        /// </summary>
        public static MeshRenderer Attach(GameObject model, HairStyle style, Color colour)
        {
            if (model == null) return null;
            var head = FindHeadBone(model);
            if (head == null) return null;
            var old = head.Find("HairCap");
            if (old != null)
            {
                if (Application.isPlaying) Object.Destroy(old.gameObject);
                else Object.DestroyImmediate(old.gameObject);
            }

            bool isAthlete = AthleteBody.IsAthlete(model);
            if (!NeedsMesh(style, isAthlete)) return null;

            Mesh mesh = isAthlete ? LoadHairMesh(style) : null;
            bool usingBlenderHair = mesh != null;
            Material material;
            if (usingBlenderHair)
            {
                material = GetHairShaderMaterial(colour) ?? GetMaterial(colour);
            }
            else
            {
                mesh = GetMesh(style);
                material = GetMaterial(colour);
            }
            if (mesh == null || material == null) return null;

            var go = new GameObject("HairCap");
            go.transform.SetParent(head, false);
            if (isAthlete && !usingBlenderHair)
            {
                // Procedural fallback caps are built in mannequin head-bone space: carry them onto the athlete head frame.
                AthleteBody.MannequinHeadToAthlete(out var p, out var r);
                go.transform.localPosition = p;
                go.transform.localRotation = r;
            }
            else
            {
                go.transform.localPosition = Vector3.zero;
                go.transform.localRotation = Quaternion.identity;
            }
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = material;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            return mr;
        }

        /// <summary>The model's head bone (humanoid mapping, else common names), or null.</summary>
        public static Transform FindHeadBone(GameObject model)
        {
            var animator = model.GetComponentInChildren<Animator>();
            if (animator != null && animator.isHuman)
            {
                var t = animator.GetBoneTransform(HumanBodyBones.Head);
                if (t != null) return t;
            }
            foreach (var t in model.GetComponentsInChildren<Transform>(true))
                if (t.name == "DEF-head" || t.name == "head" || t.name == "Head") return t;
            return null;
        }

        private static Material GetHairShaderMaterial(Color colour)
        {
            Color32 key = colour;
            if (HairShaderMaterials.TryGetValue(key, out var cached) && cached != null) return cached;
            if (!_hairTemplateLoaded)
            {
                _hairTemplateLoaded = true;
                _hairMaterialTemplate = Resources.Load<Material>(KitShaderIds.HairMaterialResourcePath);
            }
            Material m = null;
            if (_hairMaterialTemplate != null && JerseyRenderer.IsUsable(_hairMaterialTemplate.shader))
            {
                m = new Material(_hairMaterialTemplate);
            }
            else
            {
                var shader = Shader.Find("OpenFifa/Hair");
                if (JerseyRenderer.IsUsable(shader)) m = new Material(shader);
            }
            if (m == null) return null;
            m.name = "OpenFifaHair_" + ColorUtility.ToHtmlStringRGB(colour);
            m.hideFlags = HideFlags.DontSave;
            if (m.HasProperty(KitShaderIds.HairColor)) m.SetColor(KitShaderIds.HairColor, colour);
            if (m.HasProperty(KitShaderIds.RootColor)) m.SetColor(KitShaderIds.RootColor, colour * 0.38f);
            if (m.HasProperty(KitShaderIds.SpecColor2))
                m.SetColor(KitShaderIds.SpecColor2, Color.Lerp(colour, new Color(0.85f, 0.75f, 0.65f, 1f), 0.35f));
            HairShaderMaterials[key] = m;
            return m;
        }

        private static Material GetMaterial(Color colour)
        {
            Color32 key = colour;
            if (Materials.TryGetValue(key, out var m) && m != null) return m;
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) return null;
            m = new Material(shader) { name = "Hair_" + ColorUtility.ToHtmlStringRGB(colour), hideFlags = HideFlags.DontSave };
            if (m.HasProperty(BaseColorId)) m.SetColor(BaseColorId, colour);
            if (m.HasProperty(SmoothnessId)) m.SetFloat(SmoothnessId, 0.28f);
            if (m.HasProperty(CullId)) m.SetFloat(CullId, 0f); // both faces: the cap is a thin open shell
            Materials[key] = m;
            return m;
        }

        /// <summary>Shared mesh for a style (built on first use).</summary>
        public static Mesh GetMesh(HairStyle style)
        {
            if (Meshes.TryGetValue(style, out var mesh) && mesh != null) return mesh;
            var verts = new List<Vector3>();
            var normals = new List<Vector3>();
            var tris = new List<int>();
            if (style == HairStyle.Curly)
            {
                AddShell(verts, normals, tris, 0.012f, 0.012f);
            }
            else
            {
                AddShell(verts, normals, tris, 0.005f, 0f);
                AddEllipsoid(verts, normals, tris, new Vector3(0f, 0.300f, -0.125f), new Vector3(0.034f, 0.030f, 0.032f), 12, 8);
            }
            mesh = new Mesh { name = "HairCap_" + style, hideFlags = HideFlags.DontSave };
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            Meshes[style] = mesh;
            return mesh;
        }

        /// <summary>Hairline height (kit space) at a point, matching KitPaintHead in OpenFifaKitSurface.hlsl.</summary>
        public static float Hairline(float x, float z)
        {
            float nz = MannequinHeadSpace.Frontness(z);
            float hl = Mathf.Lerp(0.150f, 0.288f, Smooth(-0.55f, 0.75f, nz));
            float ax = Mathf.Abs(x);
            return Mathf.Min(hl, Mathf.Lerp(0.288f, 0.252f, Smooth(0.055f, 0.08f, ax) * Smooth(0.8f, 0.2f, nz)));
        }

        private static float Smooth(float a, float b, float x)
        {
            float t = Mathf.Clamp01((x - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        private static void AddShell(List<Vector3> verts, List<Vector3> normals, List<int> tris, float offset, float curl)
        {
            const int Lon = 28, Lat = 16;
            int baseIndex = verts.Count;
            var keep = new bool[(Lon + 1) * (Lat + 1)];
            for (int j = 0; j <= Lat; j++)
            {
                float v = j / (float)Lat;                    // 0 top .. 1 bottom
                float phi = v * Mathf.PI * 0.82f;            // stop above the jaw
                for (int i = 0; i <= Lon; i++)
                {
                    float theta = i / (float)Lon * Mathf.PI * 2f;
                    var dir = new Vector3(Mathf.Sin(phi) * Mathf.Sin(theta), Mathf.Cos(phi), Mathf.Sin(phi) * Mathf.Cos(theta));
                    var surface = Vector3.Scale(dir, CraniumRadii) + CraniumCentre;
                    var n = new Vector3(dir.x / CraniumRadii.x, dir.y / CraniumRadii.y, dir.z / CraniumRadii.z).normalized;
                    float bump = curl * (0.6f + 0.4f * Mathf.Abs(Mathf.Sin(theta * 7f + phi * 3f) * Mathf.Sin(phi * 9f)))
                                 * Mathf.Clamp01(1.2f - v);
                    var p = surface + n * (offset + bump);
                    keep[j * (Lon + 1) + i] = surface.y > Hairline(surface.x, surface.z) - 0.004f;
                    verts.Add(KitToBone(p));
                    normals.Add(KitDirToBone(n));
                }
            }
            for (int j = 0; j < Lat; j++)
            {
                for (int i = 0; i < Lon; i++)
                {
                    int a = j * (Lon + 1) + i, b = a + 1, c = a + Lon + 1, d = c + 1;
                    if (!(keep[a] && keep[b] && keep[c] && keep[d])) continue;
                    tris.Add(baseIndex + a); tris.Add(baseIndex + c); tris.Add(baseIndex + b);
                    tris.Add(baseIndex + b); tris.Add(baseIndex + c); tris.Add(baseIndex + d);
                }
            }
        }

        private static void AddEllipsoid(List<Vector3> verts, List<Vector3> normals, List<int> tris, Vector3 centre, Vector3 radii, int lon, int lat)
        {
            int baseIndex = verts.Count;
            for (int j = 0; j <= lat; j++)
            {
                float phi = j / (float)lat * Mathf.PI;
                for (int i = 0; i <= lon; i++)
                {
                    float theta = i / (float)lon * Mathf.PI * 2f;
                    var dir = new Vector3(Mathf.Sin(phi) * Mathf.Sin(theta), Mathf.Cos(phi), Mathf.Sin(phi) * Mathf.Cos(theta));
                    verts.Add(KitToBone(Vector3.Scale(dir, radii) + centre));
                    normals.Add(KitDirToBone(new Vector3(dir.x / radii.x, dir.y / radii.y, dir.z / radii.z).normalized));
                }
            }
            for (int j = 0; j < lat; j++)
            {
                for (int i = 0; i < lon; i++)
                {
                    int a = j * (lon + 1) + i, b = a + 1, c = a + lon + 1, d = c + 1;
                    tris.Add(baseIndex + a); tris.Add(baseIndex + c); tris.Add(baseIndex + b);
                    tris.Add(baseIndex + b); tris.Add(baseIndex + c); tris.Add(baseIndex + d);
                }
            }
        }

        /// <summary>Kit-space head point to head-bone space (also used by <see cref="EarBuilder"/>).</summary>
        public static Vector3 KitToBone(Vector3 k)
        {
            return HeadCentreBone + Vector3.right * k.x + KitUpInBone * (k.y - HeadCentreKitY) + KitFrontInBone * (k.z - HeadCentreKitZ);
        }

        /// <summary>Kit-space direction to head-bone space.</summary>
        public static Vector3 KitDirToBone(Vector3 d) => (Vector3.right * d.x + KitUpInBone * d.y + KitFrontInBone * d.z).normalized;
    }
}
