using System.Collections.Generic;
using OpenFifa.Core;
using UnityEngine;

namespace OpenFifa.Gameplay
{
    /// <summary>
    /// Runtime-generated broadcast turf on stock URP/Lit (SRP-batcher friendly, no custom shader):
    /// - _BaseMap (1024 x 512, sRGB, covers pitch + run-off once): olive base, soft mow stripes, macro variation,
    ///   goalmouth / spot wear; alpha = smoothness (stripe-dependent sheen).
    /// - _BumpMap (512 x 256): ground undulation and per-stripe blade lean (view-dependent stripe sheen).
    /// - _DetailAlbedoMap / _DetailNormalMap (512 x 512, linear, tiling every ~3 m): blade speckle; their mips fade to
    ///   neutral, which is the distance blend.
    /// All textures are mipmapped, trilinear, made non-readable after upload (no CPU copy kept). Sizes, anisotropy and
    /// compression follow the render quality tier (<see cref="BroadcastLighting.Quality"/>): desktop keeps the sizes
    /// above with aniso 4 on the base maps and 2 on the detail maps, and block-compresses the two albedo maps at runtime
    /// (Texture2D.Compress: DXT5; turf GPU memory 6.0 MiB -> 3.0 MiB); mobile halves every size (no runtime ASTC on iOS, so the
    /// maps stay small instead: 1.5 MiB) with aniso 2.
    /// Keyword variants (_NORMALMAP, _DETAIL_MULX2, _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A) ship in player builds via the
    /// template material Resources/OpenFootball/ShaderKeep/KeepTurfLit.mat, which this clones.
    /// </summary>
    public static class TurfTextures
    {
        public const string TemplateResource = "OpenFootball/ShaderKeep/KeepTurfLit";
        public const int BaseWidth = 1024, BaseHeight = 512, NormalWidth = 512, NormalHeight = 256, DetailSize = 512;

        private static readonly Dictionary<string, Material> Cache = new Dictionary<string, Material>();

        /// <summary>
        /// Mobile URP decodes normal maps as XYZ or (DXT5nm-style setting) AG; desktop decodes AG*R / RG. Writing x into
        /// alpha satisfies both mobile decoders; desktop needs alpha = 1.
        /// </summary>
        public static bool NormalAlphaHoldsX
        {
            get
            {
#if UNITY_IOS || UNITY_ANDROID || UNITY_VISIONOS || UNITY_TVOS
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>
        /// Turf material for a surface of surfaceLength x surfaceWidth (field plus run-off) whose UV0 spans it once
        /// (u along the length). Cached per geometry and settings, so rebuilding the pitch does not regenerate.
        /// </summary>
        public static Material GetMaterial(float surfaceLength, float surfaceWidth, float fieldLength, float fieldWidth, TurfSettings settings)
        {
            settings = settings ?? new TurfSettings();
            var eff = EnrichSettings(settings);
            var q = BroadcastLighting.Quality;
            string key = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}x{1}/{2}x{3}/{4}/{5}/v2",
                surfaceLength, surfaceWidth, fieldLength, fieldWidth, eff.CacheKey(), q.Tier);
            if (Cache.TryGetValue(key, out var cached) && cached != null) return cached;

            var mat = CreateBaseMaterial();
            if (mat == null) return null;
            mat.name = "ProceduralTurf";
            bool ax = NormalAlphaHoldsX;

            int bw = q.TurfBaseWidth, bh = q.TurfBaseHeight, nw = q.TurfNormalWidth, nh = q.TurfNormalHeight, ds = q.TurfDetailSize;
            bool compress = q.CompressTurf && SystemInfo.SupportsTextureFormat(TextureFormat.DXT5);
            byte[] baseBytes = TurfMath.BaseMap(bw, bh, surfaceLength, surfaceWidth, fieldLength, fieldWidth, eff);
            ApplyFieldWearEnhancement(baseBytes, bw, bh, surfaceLength, surfaceWidth, fieldLength, fieldWidth, eff);
            var baseMap = MakeTexture("TurfBase", bw, bh, false, TextureWrapMode.Clamp, q.TurfBaseAniso, compress, baseBytes);

            // Normal maps stay RGBA32: block compression bands the gentle undulation and the stripe lean.
            var normal = MakeTexture("TurfNormal", nw, nh, true, TextureWrapMode.Clamp, q.TurfBaseAniso, false,
                TurfMath.BaseNormalMap(nw, nh, surfaceLength, surfaceWidth, fieldLength, fieldWidth, eff, ax));

            byte[] detailBytes = TurfMath.DetailAlbedo(ds, eff);
            ApplyMicroBladeSpeckle(detailBytes, ds, eff.Seed);
            var detail = MakeTexture("TurfDetail", ds, ds, true, TextureWrapMode.Repeat, q.TurfDetailAniso, compress, detailBytes);
            var detailN = MakeTexture("TurfDetailNormal", ds, ds, true, TextureWrapMode.Repeat, q.TurfDetailAniso, false,
                TurfMath.DetailNormal(ds, eff, ax, 2.6f));

            SetTex(mat, "_BaseMap", baseMap);
            SetTex(mat, "_MainTex", baseMap);
            // Slightly green tint (not white) so legacy checks of material.color still read as grass; negligible on the albedo.
            SetColor(mat, "_BaseColor", new Color(0.985f, 1f, 0.985f, 1f));
            SetColor(mat, "_Color", new Color(0.985f, 1f, 0.985f, 1f));
            SetTex(mat, "_BumpMap", normal);
            SetFloat(mat, "_BumpScale", 1f);
            SetTex(mat, "_DetailAlbedoMap", detail);
            SetTex(mat, "_DetailNormalMap", detailN);
            SetFloat(mat, "_DetailAlbedoMapScale", 1.25f);
            SetFloat(mat, "_DetailNormalMapScale", 0.85f);
            TurfMath.DetailTiling(surfaceLength, surfaceWidth, eff.DetailTileMetres, out float tx, out float ty);
            if (mat.HasProperty("_DetailAlbedoMap")) mat.SetTextureScale("_DetailAlbedoMap", new Vector2(tx, ty));
            SetFloat(mat, "_Metallic", 0f);
            SetFloat(mat, "_Smoothness", 1f);               // multiplier on the base-map alpha
            SetFloat(mat, "_SmoothnessTextureChannel", 1f); // albedo alpha
            SetFloat(mat, "_SpecularHighlights", 1f);
            SetFloat(mat, "_EnvironmentReflections", 1f);
            mat.EnableKeyword("_NORMALMAP");
            mat.EnableKeyword("_DETAIL_MULX2");
            mat.DisableKeyword("_DETAIL_SCALED");
            mat.EnableKeyword("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A");

            Cache[key] = mat;
            return mat;
        }

        private static TurfSettings EnrichSettings(TurfSettings src)
        {
            return new TurfSettings
            {
                BaseR = src.BaseR,
                BaseG = src.BaseG,
                BaseB = src.BaseB,
                WornR = src.WornR,
                WornG = src.WornG,
                WornB = src.WornB,
                StripeWidth = src.StripeWidth,
                StripeContrast = src.StripeContrast <= 0.11f ? 0.155f : src.StripeContrast,
                StripeEdge = src.StripeEdge >= 0.30f ? 0.19f : src.StripeEdge,
                CrossMow = src.CrossMow,
                MacroAmount = src.MacroAmount,
                WearAmount = src.WearAmount,
                SheenTilt = Mathf.Max(src.SheenTilt, 0.075f),
                Smoothness = src.Smoothness,
                StripeSmoothness = Mathf.Max(src.StripeSmoothness, 0.068f),
                WearSmoothnessLoss = src.WearSmoothnessLoss,
                DetailTileMetres = src.DetailTileMetres,
                PenaltySpotDistance = src.PenaltySpotDistance,
                Seed = src.Seed,
            };
        }

        /// <summary>
        /// Adds subtle dry-soil / traffic tinting around the penalty-box 18-yard edge, 6-yard keeper zone,
        /// and center-circle ring without mutating Core TurfMath.
        /// </summary>
        private static void ApplyFieldWearEnhancement(byte[] data, int w, int h, float surfaceLength, float surfaceWidth,
            float fieldLength, float fieldWidth, TurfSettings s)
        {
            if (s.WearAmount <= 0f || data == null) return;
            float hl = fieldLength * 0.5f;
            bool fullPitch = fieldLength >= 90f;
            float penaltyDepth = fullPitch ? 16.5f : Mathf.Min(10f, fieldLength * 0.2f);
            float penaltyHalfW = fullPitch ? 20.16f : Mathf.Min(8f, fieldWidth * 0.25f);
            float centerRadius = fullPitch ? 9.15f : 3f;

            for (int j = 0; j < h; j++)
            {
                for (int i = 0; i < w; i++)
                {
                    TurfMath.TexelToWorld(i, j, w, h, surfaceLength, surfaceWidth, out float x, out float z);
                    if (Mathf.Abs(x) > hl + 0.5f || Mathf.Abs(z) > fieldWidth * 0.5f + 0.5f) continue;

                    float ax = Mathf.Abs(x);
                    float az = Mathf.Abs(z);

                    // Subtle box-edge / penalty-arc traffic wear
                    float boxDist = Mathf.Abs(ax - (hl - penaltyDepth));
                    float boxWear = (az < penaltyHalfW && boxDist < 1.6f)
                        ? Mathf.Exp(-(boxDist * boxDist) / 1.1f) * 0.26f
                        : 0f;

                    // Subtle center-circle & halfway-line traffic wear
                    float rCenter = Mathf.Sqrt(x * x + z * z);
                    float ringDist = Mathf.Abs(rCenter - centerRadius);
                    float ringWear = ringDist < 1.2f ? Mathf.Exp(-(ringDist * ringDist) / 0.65f) * 0.20f : 0f;
                    float midfieldWear = (Mathf.Abs(x) < 2.2f && az < centerRadius * 0.85f)
                        ? Mathf.Exp(-(x * x) / 1.8f) * 0.14f
                        : 0f;

                    float extra = Mathf.Max(boxWear, Mathf.Max(ringWear, midfieldWear));
                    if (extra <= 0.01f) continue;

                    float n = TurfMath.Fbm(x / 1.1f + 9.4f, z / 1.1f - 3.7f, s.Seed + 97u, 2) * 0.5f + 0.5f;
                    float blend = Mathf.Clamp01(extra * (0.45f + 0.85f * n) * s.WearAmount);
                    if (blend <= 0.01f) continue;

                    int o = (j * w + i) * 4;
                    float r = data[o] / 255f;
                    float g = data[o + 1] / 255f;
                    float b = data[o + 2] / 255f;
                    float sm = data[o + 3] / 255f;

                    r += (s.WornR - r) * blend * 0.52f;
                    g += (s.WornG - g) * blend * 0.52f;
                    b += (s.WornB - b) * blend * 0.52f;
                    sm = Mathf.Clamp01(sm - s.WearSmoothnessLoss * blend * 0.65f);

                    data[o] = (byte)Mathf.RoundToInt(Mathf.Clamp01(r) * 255f);
                    data[o + 1] = (byte)Mathf.RoundToInt(Mathf.Clamp01(g) * 255f);
                    data[o + 2] = (byte)Mathf.RoundToInt(Mathf.Clamp01(b) * 255f);
                    data[o + 3] = (byte)Mathf.RoundToInt(sm * 255f);
                }
            }
        }

        /// <summary>Adds crisp high-frequency micro-blade speckle around 0.5 mean so _DETAIL_MULX2 sharpens blades without shifting base albedo.</summary>
        private static void ApplyMicroBladeSpeckle(byte[] data, int size, uint seed)
        {
            if (data == null || size <= 0) return;
            for (int j = 0; j < size; j++)
            {
                for (int i = 0; i < size; i++)
                {
                    unchecked
                    {
                        uint h = (uint)i * 0x9E3779B1u ^ (uint)j * 0x85EBCA77u ^ seed * 0xC2B2AE3Du;
                        h ^= h >> 15;
                        h *= 0x2C1B3C6Du;
                        h ^= h >> 12;
                        float s = ((h & 0xFFFF) / 65535f) * 2f - 1f; // zero-mean [-1, 1]
                        float tip = (((h >> 16) & 0xFF) / 255f) * 2f - 1f;
                        int o = (j * size + i) * 4;
                        float r = data[o] / 255f + s * 0.045f + tip * 0.014f;
                        float g = data[o + 1] / 255f + s * 0.052f;
                        float b = data[o + 2] / 255f + s * 0.040f - tip * 0.016f;
                        data[o] = (byte)Mathf.RoundToInt(Mathf.Clamp01(r) * 255f);
                        data[o + 1] = (byte)Mathf.RoundToInt(Mathf.Clamp01(g) * 255f);
                        data[o + 2] = (byte)Mathf.RoundToInt(Mathf.Clamp01(b) * 255f);
                    }
                }
            }
        }

        private static Material CreateBaseMaterial()
        {
            var template = Resources.Load<Material>(TemplateResource);
            if (template != null) return new Material(template);
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Sprites/Default"); // batch mode without URP
            return shader != null ? new Material(shader) : null;
        }

        private static Texture2D MakeTexture(string name, int w, int h, bool linear, TextureWrapMode wrap, int aniso, bool compress,
            byte[] data)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, true, linear)
            {
                name = name,
                wrapMode = wrap,
                filterMode = FilterMode.Trilinear,
                anisoLevel = aniso,
            };
            tex.SetPixelData(data, 0);
            if (compress)
            {
                // Build the mips on the CPU copy, block-compress them all (DXT5 keeps the smoothness alpha), then upload
                // and drop the CPU copy.
                tex.Apply(true, false);
                tex.Compress(true);
                tex.Apply(false, true);
            }
            else
            {
                tex.Apply(true, true);
            }
            return tex;
        }

        private static void SetTex(Material m, string p, Texture t) { if (m.HasProperty(p)) m.SetTexture(p, t); }
        private static void SetFloat(Material m, string p, float v) { if (m.HasProperty(p)) m.SetFloat(p, v); }
        private static void SetColor(Material m, string p, Color c) { if (m.HasProperty(p)) m.SetColor(p, c); }

        /// <summary>
        /// Up-facing quad for a unit cube's top face (local y = 0.5, x and z in [-0.5, 0.5]); UV u along x, v along z,
        /// tangent +x with w = -1 so the normal map's green points to +z.
        /// </summary>
        public static Mesh BuildTopQuad()
        {
            var mesh = new Mesh { name = "TurfTop" };
            mesh.vertices = new[]
            {
                new Vector3(-0.5f, 0.5f, -0.5f), new Vector3(0.5f, 0.5f, -0.5f),
                new Vector3(-0.5f, 0.5f, 0.5f), new Vector3(0.5f, 0.5f, 0.5f),
            };
            mesh.normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up };
            var t = new Vector4(1f, 0f, 0f, -1f);
            mesh.tangents = new[] { t, t, t, t };
            mesh.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) };
            mesh.triangles = new[] { 0, 2, 1, 1, 2, 3 }; // clockwise seen from above
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
