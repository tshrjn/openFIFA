using System.Collections.Generic;
using OpenFifa.Core;
using UnityEngine;

namespace OpenFifa.Gameplay
{
    /// <summary>
    /// Procedural 3D strand-textured sculpted hair volume + feathered silhouette breakup cards for OpenFootball
    /// (<see cref="HairStyle.Short"/>, <see cref="HairStyle.Curly"/>, and <see cref="HairStyle.Tied"/>).
    /// Matches EA FC 26 hair architecture:
    /// - High-resolution organically sculpted hair volume mesh (continuous smooth crown + barbershop temple/nape fade,
    ///   zero fish-scale shingle grid, zero crown gap) textured with high-frequency anisotropic hair fibers.
    /// - Selective ultra-fine feathered silhouette/fringe breakup cards around the forehead hairline & crown edge.
    /// - 2-tier LODGroup (LOD0 detailed close-up hair, LOD1 ~320-tri opaque broadcast shell for iPad TBDR).
    /// - <see cref="TinyNedoHairSimulation"/> (quadratic tip sway on all styles + GPU Tiny-NeDO v3 Cosserat rods on Tied).
    /// </summary>
    public static class HairCapBuilder
    {
        public const string HairTemplateMaterialPath = "Hair/OpenFifaHairTemplate";
        public const string HairAlbedoAlphaPath = "Hair/HairCard_AlbedoAlpha";
        public const string HairNormalPath = "Hair/HairCard_Normal";
        public const string HairIDMaskPath = "Hair/HairCard_IDMask";

        private static readonly Vector3 HeadCentreBone = new Vector3(MannequinHeadSpace.CentreBoneX, MannequinHeadSpace.CentreBoneY, MannequinHeadSpace.CentreBoneZ);
        private const float HeadCentreKitY = MannequinHeadSpace.CentreKitY;
        private const float HeadCentreKitZ = MannequinHeadSpace.CentreKitZ;
        private static readonly Vector3 KitUpInBone = new Vector3(0f, MannequinHeadSpace.UpBoneY, MannequinHeadSpace.UpBoneZ);
        private static readonly Vector3 KitFrontInBone = new Vector3(0f, MannequinHeadSpace.FrontBoneY, MannequinHeadSpace.FrontBoneZ);

        private static readonly Vector3 CraniumCentre = new Vector3(0f, 0.240f, -0.012f);
        private static readonly Vector3 CraniumRadii = new Vector3(0.090f, 0.106f, 0.121f);

        private static readonly Dictionary<HairStyle, Mesh> Meshes = new Dictionary<HairStyle, Mesh>();
        private static readonly Dictionary<HairStyle, Mesh> Lod1Meshes = new Dictionary<HairStyle, Mesh>();
        private static readonly Dictionary<Color32, Material> Materials = new Dictionary<Color32, Material>();

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int TipColorId = Shader.PropertyToID("_TipColor");
        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int BumpMapId = Shader.PropertyToID("_BumpMap");
        private static readonly int IDMaskMapId = Shader.PropertyToID("_IDMaskMap");

        private static Material _templateMat;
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

        /// <summary>
        /// Adds (or replaces) the 2-tier LOD 3D strand hair under the model's head bone and binds Tiny-NeDO hair dynamics.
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

            var lod0Go = new GameObject("Hair_LOD0");
            lod0Go.transform.SetParent(root.transform, false);
            lod0Go.AddComponent<MeshFilter>().sharedMesh = GetMesh(style);
            var mr0 = lod0Go.AddComponent<MeshRenderer>();
            mr0.sharedMaterial = material;
            mr0.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;

            var lod1Go = new GameObject("Hair_LOD1");
            lod1Go.transform.SetParent(root.transform, false);
            lod1Go.AddComponent<MeshFilter>().sharedMesh = GetLod1Mesh(style);
            var mr1 = lod1Go.AddComponent<MeshRenderer>();
            mr1.sharedMaterial = material;
            mr1.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;

            var lodGroup = root.AddComponent<LODGroup>();
            lodGroup.SetLODs(new[]
            {
                new LOD(0.06f, new Renderer[] { mr0 }),
                new LOD(0.01f, new Renderer[] { mr1 }),
            });
            lodGroup.RecalculateBounds();

            var hairSim = model.GetComponent<TinyNedoHairSimulation>();
            if (hairSim == null) hairSim = model.AddComponent<TinyNedoHairSimulation>();
            hairSim.Initialize(head, root.transform, mr0, style);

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

            if (m.HasProperty(BaseColorId)) m.SetColor(BaseColorId, colour);
            if (m.HasProperty(TipColorId))
            {
                var tip = new Color(
                    Mathf.Clamp01(colour.r * 1.32f + 0.022f),
                    Mathf.Clamp01(colour.g * 1.28f + 0.018f),
                    Mathf.Clamp01(colour.b * 1.22f + 0.014f),
                    1f);
                m.SetColor(TipColorId, tip);
            }
            if (_hairAlbedoAlpha != null && m.HasProperty(MainTexId)) m.SetTexture(MainTexId, _hairAlbedoAlpha);
            if (_hairNormal != null && m.HasProperty(BumpMapId)) m.SetTexture(BumpMapId, _hairNormal);
            if (_hairIdMask != null && m.HasProperty(IDMaskMapId)) m.SetTexture(IDMaskMapId, _hairIdMask);
            Materials[key] = m;
            return m;
        }

        public static Mesh GetMesh(HairStyle style)
        {
            if (Meshes.TryGetValue(style, out var mesh) && mesh != null) return mesh;

            var verts = new List<Vector3>(2048);
            var normals = new List<Vector3>(2048);
            var uvs = new List<Vector2>(2048);
            var colors = new List<Color>(2048);
            var tris = new List<int>(4096);

            if (style == HairStyle.Short || style == HairStyle.Parted)
            {
                // High-res sculpted athletic textured crop + sleek barbershop fade + fine forehead fringe wisps
                AddSculptedHairVolume(verts, normals, uvs, colors, tris, HairStyle.Short, 48, 22);
                AddShortFringeBreakupWisps(verts, normals, uvs, colors, tris);
            }
            else if (style == HairStyle.Curly || style == HairStyle.Afro || style == HairStyle.Braids)
            {
                // High-res multi-scale sculpted tight afro-curl crown + clean temple fade + fuzzy silhouette micro-curls
                AddSculptedHairVolume(verts, normals, uvs, colors, tris, HairStyle.Curly, 48, 24);
                AddCurlySilhouetteWisps(verts, normals, uvs, colors, tris);
            }
            else
            {
                // Sleek pulled-back volume + directional swept strands + bun + Tiny-NeDO Cosserat rod ponytail
                AddSculptedHairVolume(verts, normals, uvs, colors, tris, HairStyle.Tied, 40, 18);
                AddTiedStrandCards(verts, normals, uvs, colors, tris);
            }

            mesh = new Mesh { name = "HairCap_" + style, hideFlags = HideFlags.DontSave };
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(colors);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals(); // smooth normals across sculpted organic waves & curl domes!
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            Meshes[style] = mesh;
            return mesh;
        }

        /// <summary>Lightweight opaque broadcast LOD1 hair shell (~320 tris, zero clip overdraw on iPad TBDR).</summary>
        public static Mesh GetLod1Mesh(HairStyle style)
        {
            if (Lod1Meshes.TryGetValue(style, out var mesh) && mesh != null) return mesh;
            var verts = new List<Vector3>(256);
            var normals = new List<Vector3>(256);
            var uvs = new List<Vector2>(256);
            var colors = new List<Color>(256);
            var tris = new List<int>(512);

            AddSculptedHairVolume(verts, normals, uvs, colors, tris, style, 18, 10);
            if (style == HairStyle.Tied)
            {
                AddBunEllipsoid(verts, normals, uvs, colors, tris, new Vector3(0f, 0.282f, -0.116f), new Vector3(0.032f, 0.028f, 0.030f), 10, 7);
            }

            mesh = new Mesh { name = "HairCap_LOD1_" + style, hideFlags = HideFlags.DontSave };
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(colors);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            Lod1Meshes[style] = mesh;
            return mesh;
        }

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
        /// High-resolution organically sculpted volumetric hair dome with barbershop taper fade,
        /// multi-octave sculpted hair waves / tight afro-curl clusters, and continuous tiled hair-strand UVs.
        /// Eliminates both flat plastic blobs AND metallic fish-scale card shingles!
        /// </summary>
        private static void AddSculptedHairVolume(
            List<Vector3> verts, List<Vector3> normals, List<Vector2> uvs, List<Color> colors, List<int> tris,
            HairStyle style, int lon, int lat)
        {
            int baseIndex = verts.Count;
            var keep = new bool[(lon + 1) * (lat + 1)];
            float stripSelect = (style == HairStyle.Curly) ? 0.75f : 0.0f;

            for (int j = 0; j <= lat; j++)
            {
                float v = j / (float)lat;
                float phi = 0.012f + v * (Mathf.PI * 0.76f);
                for (int i = 0; i <= lon; i++)
                {
                    float uFrac = i / (float)lon;
                    float theta = uFrac * Mathf.PI * 2f;
                    CraniumPoint(phi, theta, out var surface, out var n);

                    float hl = Hairline(surface.x, surface.z);
                    float above = surface.y - hl;
                    // Smooth taper flush into the painted barbershop fade right at the hairline (zero hard rim!)
                    float edgeFade = Smooth(-0.004f, 0.028f, above);
                    float crownWeight = 1f - Smooth(0.45f, 1.15f, phi);
                    float frontBoost = Smooth(-0.02f, 0.08f, surface.z) * crownWeight;

                    float height;
                    float aoVal;
                    if (style == HairStyle.Curly)
                    {
                        // Modern athletic curly taper fade (Bellingham / Saka): tight temples, plush bumpy afro-curl crown!
                        float baseThick = Mathf.Lerp(0.0022f, 0.0135f, Smooth(0.08f, 0.72f, crownWeight)) + frontBoost * 0.003f;
                        // 5 non-aligned 3D curl harmonics -> organic tight afro-curl clusters (never regular stripes!)
                        float px = surface.x * 115f, py = surface.y * 115f, pz = surface.z * 115f;
                        float c1 = Mathf.Sin(px * 1.1f + pz * 0.9f) * Mathf.Cos(py * 1.3f - px * 0.7f);
                        float c2 = Mathf.Sin(px * 1.9f - py * 1.6f + 1.2f) * Mathf.Sin(pz * 2.1f + px * 0.8f);
                        float c3 = Mathf.Cos(px * 2.8f + py * 2.4f - pz * 2.5f);
                        float c4 = Mathf.Sin(theta * 13f + phi * 11f) * Mathf.Cos(theta * 7f - phi * 15f);
                        float curlRelief = (0.36f * c1 + 0.30f * c2 + 0.22f * c3 + 0.12f * c4);
                        float curlAmp = Mathf.Lerp(0.0012f, 0.0048f, crownWeight);
                        height = (baseThick + curlRelief * curlAmp) * edgeFade;
                        // Subtle darker crevices in between curl clusters -> deep tactile 3D curl definition!
                        aoVal = Mathf.Clamp01(0.68f + 0.32f * curlRelief);
                    }
                    else if (style == HairStyle.Short)
                    {
                        // Athletic textured crop (Cole Palmer / Saliba / Raya): tight barbershop fade on sides, swept wave top!
                        float baseThick = Mathf.Lerp(0.0018f, 0.0095f, Smooth(0.05f, 0.75f, crownWeight)) + frontBoost * 0.0042f;
                        // Asymmetric forward-swept layered locks & natural slight parting wave
                        float px = surface.x * 75f, py = surface.y * 75f, pz = surface.z * 75f;
                        float w1 = Mathf.Sin(px * 1.3f + pz * 0.45f + 0.6f) * Mathf.Cos(pz * 0.95f - px * 0.35f);
                        float w2 = Mathf.Sin(px * 2.5f - pz * 1.1f + py * 0.8f);
                        float w3 = Mathf.Cos(theta * 9f + phi * 4f);
                        float waveRelief = 0.50f * w1 + 0.32f * w2 + 0.18f * w3;
                        float waveAmp = Mathf.Lerp(0.0006f, 0.0026f, crownWeight);
                        height = (baseThick + waveRelief * waveAmp) * edgeFade;
                        aoVal = Mathf.Clamp01(0.76f + 0.22f * waveRelief);
                    }
                    else
                    {
                        // Tied (Van Dijk): sleek tight pulled-back hair with subtle swept-back tension grooves
                        float baseThick = Mathf.Lerp(0.0020f, 0.0052f, crownWeight);
                        float groove = Mathf.Sin(theta * 18f) * 0.0007f + Mathf.Cos(theta * 31f + phi * 3f) * 0.0004f;
                        height = (baseThick + groove) * edgeFade;
                        aoVal = Mathf.Clamp01(0.80f + 0.16f * Mathf.Sin(theta * 18f));
                    }

                    // Pull vertices gently inward right below hairline so outer seam tucks invisibly into the head
                    float sink = (above < 0.002f) ? -0.0018f : 0f;
                    var p = surface + n * (height + sink);
                    keep[j * (lon + 1) + i] = above > -0.003f;

                    verts.Add(KitToBone(p));
                    normals.Add(KitDirToBone(n));
                    // High-frequency tiled UVs along scalp flow (mirror-repeated cleanly inside ResolveHairUV)
                    float uTile = style == HairStyle.Curly ? 9.0f : 7.0f;
                    float vTile = style == HairStyle.Curly ? 5.0f : 3.5f;
                    uvs.Add(new Vector2(uFrac * uTile, v * vTile));
                    // R = rootToTip (higher on crown peaks), G = sculpted crease AO, B = strip selector, A = 1.0 (solid volume)
                    colors.Add(new Color(Mathf.Lerp(0.25f, 0.78f, crownWeight * edgeFade), aoVal, stripSelect, 1.0f));
                }
            }

            for (int j = 0; j < lat; j++)
            {
                for (int i = 0; i < lon; i++)
                {
                    int a = j * (lon + 1) + i, b = a + 1, c = a + lon + 1, d = c + 1;
                    if (!(keep[a] && keep[b] && keep[c] && keep[d])) continue;
                    tris.Add(baseIndex + a); tris.Add(baseIndex + c); tris.Add(baseIndex + b);
                    tris.Add(baseIndex + b); tris.Add(baseIndex + c); tris.Add(baseIndex + d);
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

                float backClamp = surfP.z < -0.06f ? 0.55f : 1.0f;
                float loft = baseHeight + (archHeight * Mathf.Sin(t * Mathf.PI) + tipLoft * t * (1f - 0.35f * t)) * backClamp;
                float curlLat = curlAmp * Mathf.Sin(t * Mathf.PI * 2.5f + seed * 6.28318f) * t;
                float curlOut = curlAmp * 0.40f * Mathf.Cos(t * Mathf.PI * 2.5f + seed * 6.28318f) * t * backClamp;

                Vector3 cur = surfP + surfN * (loft + curlOut) + side * curlLat;

                float hw = halfWidth * (1f - 0.42f * t * t);
                Vector3 pL = cur - side * hw - surfN * (hw * 0.14f);
                Vector3 pR = cur + side * hw - surfN * (hw * 0.14f);
                Vector3 nL = (surfN - side * 0.22f).normalized;
                Vector3 nR = (surfN + side * 0.22f).normalized;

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
        /// Ultra-fine feathered fringe & silhouette breakup wisps for Short hair (Cole Palmer textured hairline),
        /// with ZERO shiny fish-scale shingle grid across the top of the head!
        /// </summary>
        private static void AddShortFringeBreakupWisps(
            List<Vector3> verts, List<Vector3> normals, List<Vector2> uvs, List<Color> colors, List<int> tris)
        {
            int seedIdx = 200;
            // 1. Feathered forehead fringe wisps breaking up the front hairline naturally
            for (int i = 0; i < 24; i++)
            {
                float s1 = Hash(seedIdx++);
                float s2 = Hash(seedIdx++);
                float s3 = Hash(seedIdx++);
                float u = (i + 0.5f) / 24f;
                float theta = Mathf.Lerp(-0.92f, 0.92f, u) + (s1 - 0.5f) * 0.06f;
                float phi = Mathf.Lerp(0.62f, 0.78f, s2);
                CraniumPoint(phi, theta, out var surf, out var nrm);
                Vector3 flow = new Vector3(0.28f + (s3 - 0.5f) * 0.35f, -0.68f, 0.65f).normalized;
                AddHairCard(verts, normals, uvs, colors, tris, surf, nrm, flow,
                    0.024f + 0.012f * s2, 0.0085f, 0.0065f, 0.0040f, 0.0022f, 0.0018f, 2, 0.90f, s1);
            }

            // 2. Soft silhouette flyaway locks along upper crown ridge (breaks up outer profile edge!)
            for (int i = 0; i < 22; i++)
            {
                float s1 = Hash(seedIdx++);
                float s2 = Hash(seedIdx++);
                float s3 = Hash(seedIdx++);
                float theta = (i / 22f) * Mathf.PI * 2f + s1 * 0.2f;
                float phi = Mathf.Lerp(0.24f, 0.56f, s2);
                CraniumPoint(phi, theta, out var surf, out var nrm);
                Vector3 flow = new Vector3(Mathf.Sin(theta) * 0.45f + 0.22f, -0.25f, Mathf.Cos(theta) * 0.45f + 0.55f).normalized;
                AddHairCard(verts, normals, uvs, colors, tris, surf, nrm, flow,
                    0.028f + 0.010f * s3, 0.0090f, 0.0085f, 0.0038f, 0.0025f, 0.0020f, 2, 0.94f, s1);
            }
        }

        /// <summary>
        /// Soft outer silhouette micro-curl wisps hugging the high curly crown & hairline edge
        /// (gives authentic fuzzy backlit curl silhouette with ZERO shiny crown glare blotch!).
        /// </summary>
        private static void AddCurlySilhouetteWisps(
            List<Vector3> verts, List<Vector3> normals, List<Vector2> uvs, List<Color> colors, List<int> tris)
        {
            int seedIdx = 600;
            // Ring 1: Forehead hairline micro-curls
            for (int i = 0; i < 24; i++)
            {
                float s1 = Hash(seedIdx++);
                float s2 = Hash(seedIdx++);
                float s3 = Hash(seedIdx++);
                float theta = Mathf.Lerp(-1.15f, 1.15f, (i + 0.5f) / 24f) + (s1 - 0.5f) * 0.08f;
                float phi = Mathf.Lerp(0.64f, 0.80f, s2);
                CraniumPoint(phi, theta, out var surf, out var nrm);
                Vector3 flow = new Vector3((s3 - 0.5f) * 0.7f, -0.55f, 0.75f).normalized;
                AddHairCard(verts, normals, uvs, colors, tris, surf, nrm, flow,
                    0.020f + 0.009f * s2, 0.0095f, 0.0095f, 0.0045f, 0.0035f, 0.0042f, 3, 0.88f, s1);
            }

            // Ring 2: Outer upper-crown silhouette curl halo (strictly along mid-phi silhouette, NOT flat cards on top pole!)
            for (int i = 0; i < 32; i++)
            {
                float s1 = Hash(seedIdx++);
                float s2 = Hash(seedIdx++);
                float s3 = Hash(seedIdx++);
                float theta = (i / 32f) * Mathf.PI * 2f + (s1 - 0.5f) * 0.18f;
                float phi = Mathf.Lerp(0.32f, 0.68f, s2);
                CraniumPoint(phi, theta, out var surf, out var nrm);
                float swirl = theta + (s3 - 0.5f) * 1.8f;
                Vector3 flow = new Vector3(Mathf.Sin(swirl) * 0.7f, 0.25f, Mathf.Cos(swirl) * 0.7f).normalized;
                AddHairCard(verts, normals, uvs, colors, tris, surf, nrm, flow,
                    0.022f + 0.010f * s3, 0.0095f, 0.0125f, 0.0055f, 0.0040f, 0.0050f, 3, 0.92f, s1);
            }
        }

        private static void AddTiedStrandCards(
            List<Vector3> verts, List<Vector3> normals, List<Vector2> uvs, List<Color> colors, List<int> tris)
        {
            Vector3 knotKit = new Vector3(0f, 0.278f, -0.118f);
            int seedIdx = 900;
            // Fine pulled-back flyaway strands converging into the occipital bun
            float[] ringPhis = { 0.42f, 0.72f };
            int[] ringCounts = { 22, 24 };
            for (int r = 0; r < ringPhis.Length; r++)
            {
                for (int i = 0; i < ringCounts[r]; i++)
                {
                    float s1 = Hash(seedIdx++);
                    float theta = ((i + r * 0.5f) / ringCounts[r]) * Mathf.PI * 2f;
                    CraniumPoint(ringPhis[r], theta, out var surf, out var nrm);
                    if (surf.y < Hairline(surf.x, surf.z) + 0.010f) continue;
                    Vector3 toKnot = (knotKit - surf).normalized;
                    float len = Mathf.Clamp(Vector3.Distance(surf, knotKit) * 0.45f, 0.026f, 0.056f);
                    AddHairCard(verts, normals, uvs, colors, tris, surf, nrm, toKnot,
                        len, 0.010f, 0.0042f, 0.0022f, 0.0015f, 0.0008f, 2, 0.90f, s1);
                }
            }

            // Sculpted textured bun + soft downward-draping layered ponytail (driven by Tiny-NeDO v3 Cosserat rods!)
            AddBunEllipsoid(verts, normals, uvs, colors, tris, knotKit, new Vector3(0.031f, 0.027f, 0.028f), 14, 10);
            for (int i = 0; i < 24; i++)
            {
                float s1 = Hash(seedIdx++);
                float s2 = Hash(seedIdx++);
                float ang = (i / 24f) * Mathf.PI * 2f;
                Vector3 start = knotKit + new Vector3(Mathf.Cos(ang) * 0.015f, Mathf.Sin(ang) * 0.012f, -0.012f);
                AddFreePonytailRibbon(verts, normals, uvs, colors, tris, start, ang, 0.068f + 0.030f * s1, 0.011f, i % 3 == 0 ? 2 : 1, s2);
            }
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
                    uvs.Add(new Vector2(u * 4.0f, v * 2.0f));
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
            const int Segs = 5;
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
