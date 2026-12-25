using System.Collections.Generic;
using OpenFifa.Core;
using UnityEngine;

namespace OpenFifa.Gameplay
{
    /// <summary>
    /// EA FC 26 Hybrid Volumetric + Feathered Hairline Groom Builder for OpenFootball heads:
    /// - High-resolution organically sculpted volumetric hair dome with analytical sculpted normals,
    ///   clean barbershop ear-arch cutout (zero ear clipping!), and seamless non-mirror anisotropic fiber UVs
    ///   (eliminates BOTH metallic pinecone/fish-scale cards AND flat Play-Doh blobs!).
    /// - Selective ultra-fine feathered forehead hairline wisps OUTSIDE the sculpted fringe edge so the
    ///   forehead transitions organically into individual strands without crown card clutter.
    /// - 2-Tier LODGroup: LOD0 (0.032+) full groom; LOD1 opaque Cull-Back Early-Z/HSR shell (OpenFifa/HairOpaque).
    /// - Live Tiny-NeDO v3 GPU Cosserat Rod binding for HairStyle.Tied ponytail ribbons + tip inertia on all styles.
    /// </summary>
    public static class HairCapBuilder
    {
        public const string HairTemplateMaterialPath = "Hair/OpenFifaHairTemplate";
        public const string HairOpaqueTemplateMaterialPath = "Hair/OpenFifaHairLOD1Template";
        public const string HairAlbedoAlphaPath = "Hair/HairCard_AlbedoAlpha";
        public const string HairNormalPath = "Hair/HairCard_Normal";
        public const string HairIDMaskPath = "Hair/HairCard_IDMask";

        public const int TiedPonytailStrandCount = 24;
        public const int TiedPonytailNodesPerStrand = 6;

        private static readonly Vector3 HeadCentreBone = new Vector3(MannequinHeadSpace.CentreBoneX, MannequinHeadSpace.CentreBoneY, MannequinHeadSpace.CentreBoneZ);
        private const float HeadCentreKitY = MannequinHeadSpace.CentreKitY;
        private const float HeadCentreKitZ = MannequinHeadSpace.CentreKitZ;
        private static readonly Vector3 KitUpInBone = new Vector3(0f, MannequinHeadSpace.UpBoneY, MannequinHeadSpace.UpBoneZ);
        private static readonly Vector3 KitFrontInBone = new Vector3(0f, MannequinHeadSpace.FrontBoneY, MannequinHeadSpace.FrontBoneZ);

        private static readonly Vector3 CraniumCentre = new Vector3(0f, 0.236f, -0.015f);
        private static readonly Vector3 CraniumRadii = new Vector3(0.0775f, 0.100f, 0.103f);

        private static readonly Dictionary<HairStyle, Mesh> Meshes = new Dictionary<HairStyle, Mesh>();
        private static readonly Dictionary<HairStyle, Mesh> Lod1Meshes = new Dictionary<HairStyle, Mesh>();
        private static readonly Dictionary<HairStyle, int> PonytailVertOffsets = new Dictionary<HairStyle, int>();
        private static readonly Dictionary<Color32, Material> Materials = new Dictionary<Color32, Material>();
        private static readonly Dictionary<Color32, Material> Lod1Materials = new Dictionary<Color32, Material>();

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int TipColorId = Shader.PropertyToID("_TipColor");
        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int BumpMapId = Shader.PropertyToID("_BumpMap");
        private static readonly int IDMaskMapId = Shader.PropertyToID("_IDMaskMap");

        private static Material _templateMat;
        private static Material _opaqueTemplateMat;
        private static Texture2D _hairAlbedoAlpha;
        private static Texture2D _hairNormal;
        private static Texture2D _hairIdMask;
        private static bool _hairResourcesLoaded;

        public static string ResourcePathFor(HairStyle style)
        {
            switch (style)
            {
                case HairStyle.Buzz:   return "Hair/Hair_BuzzFade";
                case HairStyle.Short:  return "Hair/Hair_ShortCrop";
                case HairStyle.Parted: return "Hair/Hair_Parted";
                case HairStyle.Curly:  return "Hair/Hair_Curly";
                case HairStyle.Afro:   return "Hair/Hair_Afro";
                case HairStyle.Braids: return "Hair/Hair_Braids";
                case HairStyle.Tied:   return "Hair/Hair_LongTied";
                default:               return null;
            }
        }

        public static bool NeedsMesh(HairStyle style, bool isAthlete = false) =>
            isAthlete
                ? style != HairStyle.Bald
                : (style == HairStyle.Short || style == HairStyle.Curly || style == HairStyle.Tied
                   || style == HairStyle.Parted || style == HairStyle.Afro || style == HairStyle.Braids);

        private static HairStyle CanonicalMeshStyle(HairStyle style)
        {
            switch (style)
            {
                case HairStyle.Curly:
                case HairStyle.Afro:
                case HairStyle.Braids:
                    return HairStyle.Curly;
                case HairStyle.Tied:
                    return HairStyle.Tied;
                default:
                    return HairStyle.Short;
            }
        }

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
            if (!NeedsMesh(style)) return null;
            var material = GetMaterial(colour);
            if (material == null) return null;

            var root = new GameObject("HairCap");
            root.transform.SetParent(head, false);
            if (AthleteBody.IsAthlete(model))
            {
                AthleteBody.MannequinHeadToAthlete(out var p, out var r);
                root.transform.localPosition = p;
                root.transform.localRotation = r;
            }

            var lod0Mesh = GetMesh(style);
            var lod0Go = new GameObject("Hair_LOD0");
            lod0Go.transform.SetParent(root.transform, false);
            lod0Go.AddComponent<MeshFilter>().sharedMesh = lod0Mesh;
            var mr0 = lod0Go.AddComponent<MeshRenderer>();
            mr0.sharedMaterial = material;
            mr0.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;

            var lod1Go = new GameObject("Hair_LOD1");
            lod1Go.transform.SetParent(root.transform, false);
            lod1Go.AddComponent<MeshFilter>().sharedMesh = GetLod1Mesh(style);
            var mr1 = lod1Go.AddComponent<MeshRenderer>();
            mr1.sharedMaterial = GetLod1Material(colour) ?? material;
            mr1.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;

            var lodGroup = root.AddComponent<LODGroup>();
            lodGroup.SetLODs(new[]
            {
                new LOD(0.032f, new Renderer[] { mr0 }),
                new LOD(0f, new Renderer[] { mr1 }), // never culled, like the body: the shell is ~340 opaque triangles
            });
            lodGroup.RecalculateBounds();

            int ponyOff = PonytailVertOffsets.TryGetValue(style, out var off) ? off : -1;
            var hairSim = model.GetComponent<TinyNedoHairSimulation>();
            if (hairSim == null) hairSim = model.AddComponent<TinyNedoHairSimulation>();
            hairSim.Initialize(head, root.transform, mr0, style, ponyOff);

            return mr0;
        }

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

        private static void EnsureHairResources()
        {
            if (_hairResourcesLoaded) return;
            _hairResourcesLoaded = true;
            _templateMat = Resources.Load<Material>(HairTemplateMaterialPath);
            _opaqueTemplateMat = Resources.Load<Material>(HairOpaqueTemplateMaterialPath);
            _hairAlbedoAlpha = Resources.Load<Texture2D>(HairAlbedoAlphaPath);
            _hairNormal = Resources.Load<Texture2D>(HairNormalPath);
            _hairIdMask = Resources.Load<Texture2D>(HairIDMaskPath);
        }

        private static Material GetMaterial(Color colour)
        {
            Color32 key = colour;
            if (Materials.TryGetValue(key, out var m) && m != null) return m;
            EnsureHairResources();

            if (_templateMat != null)
            {
                m = new Material(_templateMat) { name = "Hair_" + ColorUtility.ToHtmlStringRGB(colour), hideFlags = HideFlags.DontSave };
            }
            else
            {
                var shader = Shader.Find("OpenFifa/Hair") ?? Shader.Find("Universal Render Pipeline/Lit");
                if (shader == null) return null;
                m = new Material(shader) { name = "Hair_" + ColorUtility.ToHtmlStringRGB(colour), hideFlags = HideFlags.DontSave };
            }
            ConfigureHairColors(m, colour);
            if (_hairAlbedoAlpha != null && m.HasProperty(MainTexId)) m.SetTexture(MainTexId, _hairAlbedoAlpha);
            if (_hairNormal != null && m.HasProperty(BumpMapId)) m.SetTexture(BumpMapId, _hairNormal);
            if (_hairIdMask != null && m.HasProperty(IDMaskMapId)) m.SetTexture(IDMaskMapId, _hairIdMask);
            Materials[key] = m;
            return m;
        }

        private static Material GetLod1Material(Color colour)
        {
            Color32 key = colour;
            if (Lod1Materials.TryGetValue(key, out var m) && m != null) return m;
            EnsureHairResources();

            if (_opaqueTemplateMat != null)
            {
                m = new Material(_opaqueTemplateMat) { name = "HairLOD1_" + ColorUtility.ToHtmlStringRGB(colour), hideFlags = HideFlags.DontSave };
            }
            else
            {
                var shader = Shader.Find("OpenFifa/HairOpaque");
                if (shader == null) return null;
                m = new Material(shader) { name = "HairLOD1_" + ColorUtility.ToHtmlStringRGB(colour), hideFlags = HideFlags.DontSave };
            }
            ConfigureHairColors(m, colour);
            if (_hairAlbedoAlpha != null && m.HasProperty(MainTexId)) m.SetTexture(MainTexId, _hairAlbedoAlpha);
            Lod1Materials[key] = m;
            return m;
        }

        private static void ConfigureHairColors(Material m, Color colour)
        {
            if (m.HasProperty(BaseColorId)) m.SetColor(BaseColorId, colour);
            if (m.HasProperty(TipColorId))
            {
                var tip = new Color(
                    Mathf.Clamp01(colour.r * 1.40f + 0.028f),
                    Mathf.Clamp01(colour.g * 1.34f + 0.022f),
                    Mathf.Clamp01(colour.b * 1.26f + 0.016f),
                    1f);
                m.SetColor(TipColorId, tip);
            }
        }

        public static Mesh GetMesh(HairStyle style)
        {
            if (Meshes.TryGetValue(style, out var mesh) && mesh != null) return mesh;

            var verts = new List<Vector3>(2400);
            var normals = new List<Vector3>(2400);
            var uvs = new List<Vector2>(2400);
            var colors = new List<Color>(2400);
            var tris = new List<int>(4800);

            var canonical = CanonicalMeshStyle(style);
            int ponyOffset = -1;
            if (canonical == HairStyle.Short)
            {
                // High-res organically sculpted textured crop with barbershop ear arch + feathered forehead hairline wisps!
                AddSculptedHairVolume(verts, normals, uvs, colors, tris, HairStyle.Short, 48, 22);
                AddForeheadHairlineWisps(verts, normals, uvs, colors, tris, HairStyle.Short);
            }
            else if (canonical == HairStyle.Curly)
            {
                // High-res multi-scale sculpted tight afro-curl crown + barbershop temple/ear fade + delicate hairline coils!
                AddSculptedHairVolume(verts, normals, uvs, colors, tris, HairStyle.Curly, 48, 24);
                AddForeheadHairlineWisps(verts, normals, uvs, colors, tris, HairStyle.Curly);
            }
            else
            {
                // Sleek pulled-back sculpted volume + bun + 24 live GPU Cosserat Rod ponytail ribbons!
                AddSculptedHairVolume(verts, normals, uvs, colors, tris, HairStyle.Tied, 42, 18);
                ponyOffset = AddTiedBunAndPonytail(verts, normals, uvs, colors, tris);
            }

            PonytailVertOffsets[style] = ponyOffset;

            mesh = new Mesh { name = "HairCap_" + style, hideFlags = HideFlags.DontSave };
            mesh.SetVertices(verts);
            mesh.SetNormals(normals); // sculpted-surface normals + the cards' own tube normals
            mesh.SetUVs(0, uvs);
            mesh.SetColors(colors);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            Meshes[style] = mesh;
            return mesh;
        }

        /// <summary>Lightweight OPAQUE Cull-Back LOD1 hair shell (~340 tris, zero clip/overdraw on iPad TBDR).</summary>
        public static Mesh GetLod1Mesh(HairStyle style)
        {
            if (Lod1Meshes.TryGetValue(style, out var mesh) && mesh != null) return mesh;
            var verts = new List<Vector3>(320);
            var normals = new List<Vector3>(320);
            var uvs = new List<Vector2>(320);
            var colors = new List<Color>(320);
            var tris = new List<int>(640);

            var canonical = CanonicalMeshStyle(style);
            AddSculptedHairVolume(verts, normals, uvs, colors, tris, canonical, 18, 10);
            if (canonical == HairStyle.Tied)
            {
                AddBunEllipsoid(verts, normals, uvs, colors, tris, new Vector3(0f, 0.280f, -0.118f), new Vector3(0.032f, 0.028f, 0.030f), 10, 7);
            }

            mesh = new Mesh { name = "HairCap_LOD1_" + style, hideFlags = HideFlags.DontSave };
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(colors);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            Lod1Meshes[style] = mesh;
            return mesh;
        }

        /// <summary>
        /// Anatomical barbershop hairline with explicit EAR-ARCH CUTOUT so 3D hair geometry NEVER clips or overlaps
        /// the upper ear helix in 3/4 or profile views!
        /// </summary>
        public static float Hairline(float x, float z)
        {
            float nz = MannequinHeadSpace.Frontness(z);
            float hl = Mathf.Lerp(0.152f, 0.288f, Smooth(-0.55f, 0.75f, nz));
            float ax = Mathf.Abs(x);
            hl = Mathf.Min(hl, Mathf.Lerp(0.288f, 0.254f, Smooth(0.055f, 0.080f, ax) * Smooth(0.80f, 0.22f, nz)));

            // Clean barbershop arch snugly above the ear helix (ear sits at z=-0.022, y=0.214, |x|>0.068 — zero bald canyon!)
            float earBandZ = Smooth(-0.058f, -0.040f, z) * Smooth(0.020f, -0.002f, z);
            float earSideX = Smooth(0.054f, 0.068f, ax);
            float earArchY = 0.232f;
            hl = Mathf.Lerp(hl, Mathf.Max(hl, earArchY), earBandZ * earSideX);
            return hl;
        }

        private static float Smooth(float a, float b, float x)
        {
            float t = Mathf.Clamp01((x - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        private static float Hash(int seed)
        {
            uint x = (uint)(seed * 747796405 + 2891336453);
            x = ((x >> ((int)(x >> 28) + 4)) ^ x) * 277803737u;
            x = (x >> 22) ^ x;
            return (x & 0x00FFFFFFu) / 16777215f;
        }

        private static void CraniumPoint(float phi, float theta, out Vector3 surface, out Vector3 normal)
        {
            var dir = new Vector3(
                Mathf.Sin(phi) * Mathf.Sin(theta),
                Mathf.Cos(phi),
                Mathf.Sin(phi) * Mathf.Cos(theta));
            surface = Vector3.Scale(dir, CraniumRadii) + CraniumCentre;
            normal = new Vector3(dir.x / CraniumRadii.x, dir.y / CraniumRadii.y, dir.z / CraniumRadii.z).normalized;
        }

        /// <summary>
        /// Evaluates the exact smooth polar angle phi where the barbershop hairline sits at azimuth theta,
        /// with a natural masculine athletic M-temple recession and clean barbershop arch ABOVE the ears!
        /// </summary>
        private static float HairlinePhiAt(float theta, HairStyle style)
        {
            // Binary-search exact phi where cranium surface.y == Hairline(surface.x, surface.z)
            float lo = 0.25f, hi = 2.45f;
            for (int iter = 0; iter < 10; iter++)
            {
                float mid = 0.5f * (lo + hi);
                CraniumPoint(mid, theta, out var s, out _);
                float hl = Hairline(s.x, s.z);
                // Natural masculine slight temple recession + soft organic hairline variation (zero ruler-flat monk bangs!)
                float frontW = Smooth(0.02f, 0.09f, s.z);
                float templeRecess = frontW * Smooth(0.028f, 0.062f, Mathf.Abs(s.x)) * (style == HairStyle.Curly ? 0.004f : 0.008f);
                float orgWave = (Mathf.Sin(theta * 11f) * 0.0022f + Mathf.Cos(theta * 19f + 0.8f) * 0.0016f) * frontW;
                if (s.y > hl + templeRecess + orgWave) lo = mid;
                else hi = mid;
            }
            return 0.5f * (lo + hi);
        }

        private static Vector3 EvalSculptedPoint(HairStyle style, float phi, float theta, float maxPhi, out float crownWeight, out float edgeFade, out float aoVal)
        {
            CraniumPoint(phi, theta, out var surface, out var n);
            // Smooth distance from exact continuous hairline curve (0 at boundary -> 1 well inside scalp)
            float fromEdge = Mathf.Max(0f, maxPhi - phi);
            // Soft gradual taper over the front/temple 0.30 rad so there is NEVER a thick blunt monk-bangs shelf!
            float frontW = Smooth(0.01f, 0.09f, surface.z);
            float taperSpan = Mathf.Lerp(0.18f, 0.34f, frontW);
            edgeFade = Smooth(0.0f, taperSpan, fromEdge);
            crownWeight = 1f - Smooth(0.45f, 1.15f, phi);
            float frontBoost = Smooth(-0.02f, 0.08f, surface.z) * crownWeight * edgeFade;

            float height;
            if (style == HairStyle.Curly)
            {
                // Athletic Bellingham/Saka curly taper fade: tapered temples, plush multi-scale afro-curl crown!
                float baseThick = Mathf.Lerp(0.0014f, 0.0140f, Smooth(0.08f, 0.72f, crownWeight)) + frontBoost * 0.0025f;
                float px = surface.x * 118f, py = surface.y * 118f, pz = surface.z * 118f;
                float c1 = Mathf.Sin(px * 1.1f + pz * 0.9f) * Mathf.Cos(py * 1.3f - px * 0.7f);
                float c2 = Mathf.Sin(px * 1.9f - py * 1.6f + 1.2f) * Mathf.Sin(pz * 2.1f + px * 0.8f);
                float c3 = Mathf.Cos(px * 2.8f + py * 2.4f - pz * 2.5f);
                float c4 = Mathf.Sin(theta * 13f + phi * 11f) * Mathf.Cos(theta * 7f - phi * 15f);
                float curlRelief = 0.36f * c1 + 0.30f * c2 + 0.22f * c3 + 0.12f * c4;
                float curlAmp = Mathf.Lerp(0.0010f, 0.0052f, crownWeight);
                height = (baseThick + curlRelief * curlAmp) * edgeFade;
                aoVal = Mathf.Clamp01(0.70f + 0.28f * curlRelief);
            }
            else if (style == HairStyle.Short)
            {
                // Modern athletic textured crop (Cole Palmer / Saliba): sleek tapered fade sides, sculpted swept top!
                float baseThick = Mathf.Lerp(0.0012f, 0.0095f, Smooth(0.06f, 0.75f, crownWeight)) + frontBoost * 0.0032f;
                float px = surface.x * 78f, py = surface.y * 78f, pz = surface.z * 78f;
                float w1 = Mathf.Sin(px * 1.3f + pz * 0.45f + 0.6f) * Mathf.Cos(pz * 0.95f - px * 0.35f);
                float w2 = Mathf.Sin(px * 2.5f - pz * 1.1f + py * 0.8f);
                float w3 = Mathf.Cos(theta * 9f + phi * 4f);
                float waveRelief = 0.50f * w1 + 0.32f * w2 + 0.18f * w3;
                float waveAmp = Mathf.Lerp(0.0005f, 0.0028f, crownWeight);
                height = (baseThick + waveRelief * waveAmp) * edgeFade;
                aoVal = Mathf.Clamp01(0.78f + 0.20f * waveRelief);
            }
            else
            {
                // Sleek pulled-back Van Dijk Tied hair with subtle swept-back tension grooves
                float baseThick = Mathf.Lerp(0.0012f, 0.0052f, crownWeight);
                float groove = Mathf.Sin(theta * 18f) * 0.0007f + Mathf.Cos(theta * 31f + phi * 3f) * 0.0004f;
                height = (baseThick + groove) * edgeFade;
                aoVal = Mathf.Clamp01(0.82f + 0.14f * Mathf.Sin(theta * 18f));
            }

            // Tuck boundary ring flush -3.8mm into the scalp fade so temples/forehead NEVER float off the skull!
            float sink = Mathf.Lerp(-0.0038f, 0f, Smooth(0.0f, 0.10f, fromEdge));
            return surface + n * (height + sink);
        }

        private static void AddSculptedHairVolume(
            List<Vector3> verts, List<Vector3> normals, List<Vector2> uvs, List<Color> colors, List<int> tris,
            HairStyle style, int lon, int lat)
        {
            int baseIndex = verts.Count;
            float stripSelect = (style == HairStyle.Curly) ? 0.75f : 0.0f;

            // Precompute exact smooth hairline phi per longitude column -> ZERO stair-step grid boundary!
            var maxPhis = new float[lon + 1];
            for (int i = 0; i <= lon; i++)
            {
                float theta = (i / (float)lon) * Mathf.PI * 2f;
                maxPhis[i] = HairlinePhiAt(theta, style);
            }

            for (int j = 0; j <= lat; j++)
            {
                float v = j / (float)lat;
                for (int i = 0; i <= lon; i++)
                {
                    float uFrac = i / (float)lon;
                    float theta = uFrac * Mathf.PI * 2f;
                    float maxPhi = maxPhis[i];
                    float phi = Mathf.Lerp(0.015f, maxPhi, v);

                    Vector3 p = EvalSculptedPoint(style, phi, theta, maxPhi, out float crownW, out float edgeFade, out float aoVal);
                    CraniumPoint(phi, theta, out _, out var n); // replaced below by the sculpted surface normal

                    verts.Add(KitToBone(p));
                    normals.Add(KitDirToBone(n));
                    float uTile = style == HairStyle.Curly ? 9.0f : 7.0f;
                    uvs.Add(new Vector2(uFrac * uTile, v));
                    colors.Add(new Color(Mathf.Lerp(0.28f, 0.80f, crownW * edgeFade), aoVal, stripSelect, 1.0f));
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
            SetSculptedNormals(verts, normals, baseIndex, lon, lat);
        }

        /// <summary>
        /// Area-weighted smooth normals of the sculpted grid, so light follows the curls and waves. Only this grid is
        /// touched: cards and tubes added to the same mesh keep their own normals. The seam column is stored twice and
        /// shares one normal. On entry the normals hold the cranium direction, which picks the outward side.
        /// </summary>
        private static void SetSculptedNormals(List<Vector3> verts, List<Vector3> normals, int baseIndex, int lon, int lat)
        {
            int stride = lon + 1;
            var sum = new Vector3[stride * (lat + 1)];
            for (int j = 0; j < lat; j++)
            {
                for (int i = 0; i < lon; i++)
                {
                    int a = j * stride + i, b = a + 1, c = a + stride, d = c + 1;
                    Vector3 pa = verts[baseIndex + a], pb = verts[baseIndex + b], pc = verts[baseIndex + c], pd = verts[baseIndex + d];
                    Vector3 acb = Vector3.Cross(pc - pa, pb - pa), bcd = Vector3.Cross(pc - pb, pd - pb);
                    sum[a] += acb; sum[c] += acb + bcd; sum[b] += acb + bcd; sum[d] += bcd;
                }
            }
            for (int j = 0; j <= lat; j++)
            {
                int first = j * stride, last = first + lon;
                sum[first] += sum[last];
                sum[last] = sum[first];
                for (int k = first; k <= last; k++)
                {
                    float len = sum[k].magnitude;
                    if (len < 1e-12f) continue;
                    Vector3 n = sum[k] / len;
                    normals[baseIndex + k] = Vector3.Dot(n, normals[baseIndex + k]) < 0f ? -n : n;
                }
            }
        }

        private static void AddHairCard(
            List<Vector3> verts, List<Vector3> normals, List<Vector2> uvs, List<Color> colors, List<int> tris,
            Vector3 rootKit, Vector3 rootNormal, Vector3 flowDir,
            float length, float halfWidth, float baseHeight, float archHeight, float tipLoft, float curlAmp,
            int stripIndex, float layerAO, float seed)
        {
            const int Segs = 4;
            int baseIndex = verts.Count;

            Vector3 nrm = rootNormal.normalized;
            Vector3 tang = flowDir - nrm * Vector3.Dot(flowDir, nrm);
            if (tang.sqrMagnitude < 1e-6f) tang = Vector3.Cross(nrm, Vector3.right);
            tang.Normalize();
            Vector3 side = Vector3.Cross(nrm, tang).normalized;

            float u0 = stripIndex * 0.25f + 0.008f;
            float u1 = (stripIndex + 1) * 0.25f - 0.008f;

            for (int k = 0; k <= Segs; k++)
            {
                float t = k / (float)Segs;
                Vector3 rawP = rootKit + tang * (length * t);
                Vector3 fromC = rawP - CraniumCentre;
                Vector3 ellDir = new Vector3(fromC.x / CraniumRadii.x, fromC.y / CraniumRadii.y, fromC.z / CraniumRadii.z);
                float ellLen = Mathf.Max(ellDir.magnitude, 1e-4f);
                Vector3 surfP = CraniumCentre + Vector3.Scale(ellDir / ellLen, CraniumRadii);
                Vector3 surfN = new Vector3(ellDir.x / (CraniumRadii.x * ellLen), ellDir.y / (CraniumRadii.y * ellLen), ellDir.z / (CraniumRadii.z * ellLen)).normalized;

                float loft = baseHeight + (archHeight * Mathf.Sin(t * Mathf.PI) + tipLoft * t * (1f - 0.55f * t));
                float curlLat = curlAmp * Mathf.Sin(t * Mathf.PI * 2.2f + seed * 6.28318f) * t;
                Vector3 cur = surfP + surfN * loft + side * curlLat;

                float hw = halfWidth * (1f - 0.45f * t * t);
                Vector3 pL = cur - side * hw;
                Vector3 pR = cur + side * hw;
                Vector3 nL = (surfN - side * 0.16f).normalized;
                Vector3 nR = (surfN + side * 0.16f).normalized;

                verts.Add(KitToBone(pL));
                verts.Add(KitToBone(pR));
                normals.Add(KitDirToBone(nL));
                normals.Add(KitDirToBone(nR));
                uvs.Add(new Vector2(u0, t));
                uvs.Add(new Vector2(u1, t));
                var c = new Color(t, layerAO, seed, 0.0f);
                colors.Add(c);
                colors.Add(c);
            }

            for (int k = 0; k < Segs; k++)
            {
                int a = baseIndex + k * 2;
                tris.Add(a); tris.Add(a + 2); tris.Add(a + 1);
                tris.Add(a + 1); tris.Add(a + 2); tris.Add(a + 3);
            }
        }

        /// <summary>
        /// Organic diagonal feathered forehead fringe wisps seated smoothly at the tapered hairline
        /// (breaks up the forehead hairline naturally like Cole Palmer / Bellingham with ZERO monk-bangs wall!).
        /// </summary>
        private static void AddForeheadHairlineWisps(
            List<Vector3> verts, List<Vector3> normals, List<Vector2> uvs, List<Color> colors, List<int> tris,
            HairStyle style)
        {
            int seedIdx = style == HairStyle.Curly ? 620 : 220;
            int strip = style == HairStyle.Curly ? 3 : 2;
            float baseH = style == HairStyle.Curly ? 0.0042f : 0.0032f;
            float curlA = style == HairStyle.Curly ? 0.0028f : 0.0014f;

            for (int i = 0; i < 38; i++)
            {
                float s1 = Hash(seedIdx++);
                float s2 = Hash(seedIdx++);
                float s3 = Hash(seedIdx++);
                float u = (i + 0.5f) / 38f;
                float theta = Mathf.Lerp(-0.92f, 0.92f, u) + (s1 - 0.5f) * 0.045f;
                float maxPhi = HairlinePhiAt(theta, style);
                float phi = maxPhi - Mathf.Lerp(0.08f, 0.22f, s2);
                CraniumPoint(phi, theta, out var surf, out var nrm);
                // Asymmetric diagonal textured sweep across forehead (Cole Palmer style, zero straight bangs!)
                float sweepX = style == HairStyle.Curly ? ((s3 - 0.5f) * 0.55f) : (0.34f + (s3 - 0.5f) * 0.30f);
                Vector3 flow = new Vector3(sweepX, -0.74f, 0.58f).normalized;
                AddHairCard(verts, normals, uvs, colors, tris, surf, nrm, flow,
                    0.017f + 0.011f * s2, 0.0065f, baseH, 0.0020f, 0.0004f, curlA, strip, 0.90f, s1);
            }
        }

        private static int AddTiedBunAndPonytail(
            List<Vector3> verts, List<Vector3> normals, List<Vector2> uvs, List<Color> colors, List<int> tris)
        {
            Vector3 knotKit = new Vector3(0f, 0.278f, -0.118f);
            AddBunEllipsoid(verts, normals, uvs, colors, tris, knotKit, new Vector3(0.031f, 0.027f, 0.028f), 14, 10);

            int seedIdx = 900;
            int ponyStartVert = verts.Count;
            for (int i = 0; i < TiedPonytailStrandCount; i++)
            {
                float s1 = Hash(seedIdx++);
                float s2 = Hash(seedIdx++);
                float ang = (i / (float)TiedPonytailStrandCount) * Mathf.PI * 2f;
                Vector3 start = knotKit + new Vector3(Mathf.Cos(ang) * 0.015f, Mathf.Sin(ang) * 0.012f, -0.012f);
                AddFreePonytailRibbon(verts, normals, uvs, colors, tris, start, ang, 0.072f + 0.028f * s1, 0.011f, i % 3 == 0 ? 2 : 1, s2);
            }
            return ponyStartVert;
        }

        private static void AddBunEllipsoid(
            List<Vector3> verts, List<Vector3> normals, List<Vector2> uvs, List<Color> colors, List<int> tris,
            Vector3 centre, Vector3 radii, int lon, int lat)
        {
            int baseIndex = verts.Count;
            for (int j = 0; j <= lat; j++)
            {
                float v = j / (float)lat;
                float phi = 0.02f + v * (Mathf.PI - 0.04f);
                for (int i = 0; i <= lon; i++)
                {
                    float u = i / (float)lon;
                    float theta = u * Mathf.PI * 2f;
                    var dir = new Vector3(Mathf.Sin(phi) * Mathf.Sin(theta), Mathf.Cos(phi), Mathf.Sin(phi) * Mathf.Cos(theta));
                    verts.Add(KitToBone(Vector3.Scale(dir, radii) + centre));
                    normals.Add(KitDirToBone(new Vector3(dir.x / radii.x, dir.y / radii.y, dir.z / radii.z).normalized));
                    uvs.Add(new Vector2(u * 4.0f, v));
                    colors.Add(new Color(0.55f, 0.85f, 0.0f, 1.0f));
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

        private static void AddFreePonytailRibbon(
            List<Vector3> verts, List<Vector3> normals, List<Vector2> uvs, List<Color> colors, List<int> tris,
            Vector3 root, float radialAng, float length, float halfWidth, int stripIndex, float seed)
        {
            const int Segs = TiedPonytailNodesPerStrand - 1;
            int baseIndex = verts.Count;
            Vector3 outDir = new Vector3(Mathf.Cos(radialAng) * 0.30f, -0.25f, -0.55f).normalized;
            Vector3 side = Vector3.Cross(outDir, Vector3.down);
            if (side.sqrMagnitude < 1e-5f) side = Vector3.right;
            side.Normalize();

            float u0 = stripIndex * 0.25f + 0.008f;
            float u1 = (stripIndex + 1) * 0.25f - 0.008f;

            for (int k = 0; k <= Segs; k++)
            {
                float t = k / (float)Segs;
                Vector3 p = root + outDir * (length * 0.35f * t) + Vector3.down * (length * 0.92f * t * t);
                p += side * (Mathf.Sin(t * 5.0f + seed * 6.28f) * 0.004f * t);
                Vector3 nrm = (outDir * (1f - 0.4f * t) + Vector3.back * 0.4f).normalized;
                float hw = halfWidth * (1f - 0.65f * t * t);

                verts.Add(KitToBone(p - side * hw));
                verts.Add(KitToBone(p + side * hw));
                normals.Add(KitDirToBone((nrm - side * 0.25f).normalized));
                normals.Add(KitDirToBone((nrm + side * 0.25f).normalized));
                uvs.Add(new Vector2(u0, t));
                uvs.Add(new Vector2(u1, t));
                var c = new Color(t, 0.92f, seed, 0.0f);
                colors.Add(c);
                colors.Add(c);
            }
            for (int k = 0; k < Segs; k++)
            {
                int a = baseIndex + k * 2;
                tris.Add(a); tris.Add(a + 2); tris.Add(a + 1);
                tris.Add(a + 1); tris.Add(a + 2); tris.Add(a + 3);
            }
        }

        public static Vector3 KitToBone(Vector3 k)
        {
            return HeadCentreBone + Vector3.right * k.x + KitUpInBone * (k.y - HeadCentreKitY) + KitFrontInBone * (k.z - HeadCentreKitZ);
        }

        public static Vector3 KitDirToBone(Vector3 d) => (Vector3.right * d.x + KitUpInBone * d.y + KitFrontInBone * d.z).normalized;
    }
}
