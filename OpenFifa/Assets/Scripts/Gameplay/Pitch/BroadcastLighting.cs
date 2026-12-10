using OpenFifa.Core;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace OpenFifa.Gameplay
{
    /// <summary>Time-of-day atmosphere presets for the stadium match environment.</summary>
    public enum StadiumTimeOfDay
    {
        Daylight = 0,
        Dusk = 1,
        Night = 2,
    }

    /// <summary>Resolved lighting, floodlight, and sky dome palette for a <see cref="StadiumTimeOfDay"/>.</summary>
    public struct StadiumLightingPreset
    {
        public StadiumTimeOfDay TimeOfDay;
        public Vector3 SunEuler;
        public Color SunColor;
        public float SunIntensity;
        public float ShadowStrength;
        public Color AmbientSkyLinear;
        public Color AmbientEquatorLinear;
        public Color AmbientGroundLinear;
        public float FloodlightStrength;
        public float VolumetricConeAlpha;
        public Color FloodlightBeamColor;
        public Color SkyZenithColor;
        public Color SkyMidColor;
        public Color SkyHorizonColor;
        public Color SkyGroundColor;
        public Color SkySunColor;
        public float SkySunDiscThreshold;
        public float SkySunGlowPower;
        public float SkySunGlowIntensity;
        public bool SkyMoonMode;
        public Color SkyCloudColor;
        public Color SkyCloudShadeColor;
        public float SkyCloudCoverage;
        public float SkyHorizonPower;
        public float SkyStarIntensity;
        public float SkyStadiumGlow;
        public Color SkyStadiumGlowColor;
        public float WhiteBalanceTemperature;
        public float BloomIntensity;
        public float ColorExposure;
        public float ColorContrast;
        public float ColorSaturation;
    }

    /// <summary>
    /// Broadcast lighting for the match: golden-hour directional sunlight with rich shadow contrast, cool sky shadow fill,
    /// and crisp ACES post-grade. Also provides <see cref="StadiumTimeOfDay"/> lighting &amp; sky presets (Daylight, Dusk, Night).
    /// Called by SinglePlayerMatchController after it positions the sun and camera. Values are in one place to tune.
    /// <para>
    /// Quality tier (<see cref="RenderQualityTiers"/>): desktop and captures keep the high tier (SMAA High over MSAA 4x,
    /// 4096 four-cascade shadows, high soft-shadow filter, SSAO); iOS/mobile, or <c>-spQuality low</c>, gets FXAA,
    /// MSAA 2x, a 2048 two-cascade shadow map, medium soft shadows and no SSAO (<see cref="ApplyQualityTier"/>).
    /// </para>
    /// </summary>
    public static class BroadcastLighting
    {
        public const float SunIntensity = 1.28f;
        public const float ShadowStrength = 0.82f;
        public static readonly Color SunColour = new Color(1f, 0.945f, 0.855f);   // golden late-afternoon stadium sun

        // Ambient (linear). Cool sky shadow fill contrasting warm key light + natural turf bounce.
        public static readonly Color AmbientSkyLinear = new Color(0.24f, 0.34f, 0.50f);
        public static readonly Color AmbientEquatorLinear = new Color(0.28f, 0.30f, 0.31f);
        public static readonly Color AmbientGroundLinear = new Color(0.09f, 0.12f, 0.07f);

        /// <summary>Returns the tuned broadcast lighting and sky dome preset for <paramref name="timeOfDay"/>.</summary>
        public static StadiumLightingPreset GetPreset(StadiumTimeOfDay timeOfDay)
        {
            switch (timeOfDay)
            {
                case StadiumTimeOfDay.Dusk:
                    return new StadiumLightingPreset
                    {
                        TimeOfDay = StadiumTimeOfDay.Dusk,
                        SunEuler = new Vector3(24f, -52f, 0f),
                        SunColor = new Color(1f, 0.68f, 0.38f),
                        SunIntensity = 1.28f,
                        ShadowStrength = 0.78f,
                        AmbientSkyLinear = new Color(0.22f, 0.20f, 0.38f),
                        AmbientEquatorLinear = new Color(0.34f, 0.25f, 0.28f),
                        AmbientGroundLinear = new Color(0.10f, 0.09f, 0.12f),
                        FloodlightStrength = 0.75f,
                        VolumetricConeAlpha = 0.46f,
                        FloodlightBeamColor = new Color(1f, 0.92f, 0.76f, 1f),
                        SkyZenithColor = new Color(0.075f, 0.11f, 0.28f),
                        SkyMidColor = new Color(0.26f, 0.19f, 0.41f),
                        SkyHorizonColor = new Color(0.94f, 0.48f, 0.24f),
                        SkyGroundColor = new Color(0.14f, 0.12f, 0.18f),
                        SkySunColor = new Color(1.0f, 0.70f, 0.36f),
                        SkySunDiscThreshold = 0.9978f,
                        SkySunGlowPower = 18f,
                        SkySunGlowIntensity = 0.90f,
                        SkyMoonMode = false,
                        SkyCloudColor = new Color(0.98f, 0.74f, 0.52f),
                        SkyCloudShadeColor = new Color(0.34f, 0.28f, 0.46f),
                        SkyCloudCoverage = 0.46f,
                        SkyHorizonPower = 3.2f,
                        SkyStarIntensity = 0.20f,
                        SkyStadiumGlow = 0.26f,
                        SkyStadiumGlowColor = new Color(0.95f, 0.82f, 0.62f),
                        WhiteBalanceTemperature = 16f,
                        BloomIntensity = 0.54f,
                        ColorExposure = 0.09f,
                        ColorContrast = 14f,
                        ColorSaturation = 10f,
                    };

                case StadiumTimeOfDay.Night:
                    return new StadiumLightingPreset
                    {
                        TimeOfDay = StadiumTimeOfDay.Night,
                        SunEuler = new Vector3(50f, -72f, 0f),
                        SunColor = new Color(0.86f, 0.93f, 1.0f),
                        SunIntensity = 1.10f,
                        ShadowStrength = 0.76f,
                        AmbientSkyLinear = new Color(0.15f, 0.21f, 0.34f),
                        AmbientEquatorLinear = new Color(0.22f, 0.25f, 0.30f),
                        AmbientGroundLinear = new Color(0.08f, 0.10f, 0.11f),
                        FloodlightStrength = 1.0f,
                        VolumetricConeAlpha = 0.86f,
                        FloodlightBeamColor = new Color(0.88f, 0.95f, 1.0f, 1f),
                        SkyZenithColor = new Color(0.022f, 0.038f, 0.095f),
                        SkyMidColor = new Color(0.055f, 0.10f, 0.21f),
                        SkyHorizonColor = new Color(0.12f, 0.20f, 0.35f),
                        SkyGroundColor = new Color(0.05f, 0.07f, 0.11f),
                        SkySunColor = new Color(0.88f, 0.93f, 1.0f),
                        SkySunDiscThreshold = 0.9988f,
                        SkySunGlowPower = 48f,
                        SkySunGlowIntensity = 0.34f,
                        SkyMoonMode = true,
                        SkyCloudColor = new Color(0.32f, 0.40f, 0.56f),
                        SkyCloudShadeColor = new Color(0.10f, 0.14f, 0.24f),
                        SkyCloudCoverage = 0.36f,
                        SkyHorizonPower = 4.2f,
                        SkyStarIntensity = 0.85f,
                        SkyStadiumGlow = 0.46f,
                        SkyStadiumGlowColor = new Color(0.68f, 0.84f, 1.0f),
                        WhiteBalanceTemperature = -5f,
                        BloomIntensity = 0.62f,
                        ColorExposure = 0.11f,
                        ColorContrast = 15f,
                        ColorSaturation = 6f,
                    };

                default: // Daylight
                    return new StadiumLightingPreset
                    {
                        TimeOfDay = StadiumTimeOfDay.Daylight,
                        SunEuler = new Vector3(31f, -54f, 0f),
                        SunColor = SunColour,
                        SunIntensity = SunIntensity,
                        ShadowStrength = ShadowStrength,
                        AmbientSkyLinear = AmbientSkyLinear,
                        AmbientEquatorLinear = AmbientEquatorLinear,
                        AmbientGroundLinear = AmbientGroundLinear,
                        FloodlightStrength = 0f,
                        VolumetricConeAlpha = 0f,
                        FloodlightBeamColor = new Color(1f, 0.98f, 0.92f, 0f),
                        SkyZenithColor = new Color(0.13f, 0.36f, 0.72f),
                        SkyMidColor = new Color(0.35f, 0.60f, 0.88f),
                        SkyHorizonColor = new Color(0.76f, 0.85f, 0.93f),
                        SkyGroundColor = new Color(0.20f, 0.25f, 0.22f),
                        SkySunColor = new Color(1f, 0.95f, 0.84f),
                        SkySunDiscThreshold = 0.9985f,
                        SkySunGlowPower = 24f,
                        SkySunGlowIntensity = 0.68f,
                        SkyMoonMode = false,
                        SkyCloudColor = new Color(1f, 0.99f, 0.96f),
                        SkyCloudShadeColor = new Color(0.62f, 0.71f, 0.82f),
                        SkyCloudCoverage = 0.38f,
                        SkyHorizonPower = 4.0f,
                        SkyStarIntensity = 0f,
                        SkyStadiumGlow = 0.06f,
                        SkyStadiumGlowColor = new Color(0.85f, 0.92f, 1.0f),
                        WhiteBalanceTemperature = 8f,
                        BloomIntensity = 0.40f,
                        ColorExposure = 0.08f,
                        ColorContrast = 15f,
                        ColorSaturation = 8f,
                    };
            }
        }

        private static bool s_tierResolved;
        private static RenderQualityProfile s_profile;

        /// <summary>The tier's settings: <c>-spQuality low|high</c> on the command line, else mobile platforms get the mobile tier.</summary>
        public static RenderQualityProfile Quality
        {
            get
            {
                if (!s_tierResolved)
                {
                    string[] args = null;
                    try { args = System.Environment.GetCommandLineArgs(); } catch (System.Exception) { /* not available */ }
                    s_profile = RenderQualityTiers.For(RenderQualityTiers.Resolve(args, Application.isMobilePlatform));
                    s_tierResolved = true;
                }
                return s_profile;
            }
        }

        // URP asset values before the tier changed them (restored on quit in the Editor, where the asset is a project file).
        private static UniversalRenderPipelineAsset s_tierAsset;
        private static int s_origMsaa, s_origShadowRes, s_origCascades;
        private static float s_origShadowDistance, s_origCascade2Split;
        private static readonly System.Collections.Generic.List<ScriptableRendererFeature> s_disabledFeatures =
            new System.Collections.Generic.List<ScriptableRendererFeature>();

        /// <summary>
        /// Applies the tier to the active URP asset (MSAA, shadow map size, cascades, distance) and its renderer features
        /// (SSAO off on the mobile tier). The high tier leaves the asset as authored. Safe to call more than once.
        /// </summary>
        public static void ApplyQualityTier()
        {
            var q = Quality;
            Debug.Log($"[BroadcastLighting] render quality tier {q.Tier} (override with {RenderQualityTiers.Argument} low|high)");
            if (q.Tier == RenderQualityTier.High || s_tierAsset != null) return;
            var asset = (QualitySettings.renderPipeline ?? GraphicsSettings.defaultRenderPipeline) as UniversalRenderPipelineAsset;
            if (asset == null) return;
            s_tierAsset = asset;
            s_origMsaa = asset.msaaSampleCount;
            s_origShadowRes = asset.mainLightShadowmapResolution;
            s_origCascades = asset.shadowCascadeCount;
            s_origShadowDistance = asset.shadowDistance;
            s_origCascade2Split = asset.cascade2Split;
            asset.msaaSampleCount = q.MsaaSamples;
            asset.mainLightShadowmapResolution = q.ShadowResolution;
            asset.shadowCascadeCount = q.ShadowCascades;
            asset.shadowDistance = q.ShadowDistance;
            if (q.ShadowCascades == 2) asset.cascade2Split = 0.3f;
            if (!q.Ssao)
            {
                foreach (var data in asset.rendererDataList)
                {
                    if (data == null) continue;
                    foreach (var f in data.rendererFeatures)
                    {
                        if (f == null || !f.isActive || f.GetType().Name != "ScreenSpaceAmbientOcclusion") continue;
                        f.SetActive(false);
                        s_disabledFeatures.Add(f);
                    }
                }
            }
            if (Application.isEditor) Application.quitting += RestoreQualityTier;
        }

        /// <summary>Puts the URP asset and renderer features back as authored (Editor play mode must not leave the project changed).</summary>
        public static void RestoreQualityTier()
        {
            Application.quitting -= RestoreQualityTier;
            if (s_tierAsset != null)
            {
                s_tierAsset.msaaSampleCount = s_origMsaa;
                s_tierAsset.mainLightShadowmapResolution = s_origShadowRes;
                s_tierAsset.shadowCascadeCount = s_origCascades;
                s_tierAsset.shadowDistance = s_origShadowDistance;
                s_tierAsset.cascade2Split = s_origCascade2Split;
                s_tierAsset = null;
            }
            foreach (var f in s_disabledFeatures) if (f != null) f.SetActive(true);
            s_disabledFeatures.Clear();
        }

        /// <summary>Sun: warm tint, soft filtered shadows (high filter; medium on the mobile tier), lighter shadow strength.</summary>
        public static void ConfigureSun(Light sun)
            => ConfigureSun(sun, StadiumTimeOfDay.Daylight, 1f, 1f, rotateSun: false);

        /// <summary>Configures the directional light for a <see cref="StadiumTimeOfDay"/> preset with optional weather scaling.</summary>
        public static void ConfigureSun(Light sun, StadiumTimeOfDay timeOfDay, float intensityScale = 1f, float shadowScale = 1f, bool rotateSun = true)
        {
            if (sun == null) return;
            var preset = GetPreset(timeOfDay);
            if (rotateSun) sun.transform.rotation = Quaternion.Euler(preset.SunEuler);
            sun.color = preset.SunColor;
            sun.intensity = preset.SunIntensity * Mathf.Max(0f, intensityScale);
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = Mathf.Clamp01(preset.ShadowStrength * Mathf.Max(0f, shadowScale));
            var data = sun.GetComponent<UniversalAdditionalLightData>();
            if (data == null) data = sun.gameObject.AddComponent<UniversalAdditionalLightData>();
            data.softShadowQuality = Quality.SoftShadowQuality >= 3 ? SoftShadowQuality.High
                : (Quality.SoftShadowQuality == 2 ? SoftShadowQuality.Medium : SoftShadowQuality.Low);
        }

        /// <summary>
        /// Trilight ambient plus an explicit ambient probe built from the same colours (no baked lighting data exists at
        /// runtime, so the skybox probe cannot be relied on). <paramref name="scale"/> multiplies the three linear
        /// colours (weather dims the fill: <see cref="WeatherLook.AmbientScale"/>); ambientIntensity does nothing under
        /// Trilight, so the colours themselves are scaled.
        /// </summary>
        public static void ApplyAmbient(float scale = 1f)
            => ApplyAmbient(StadiumTimeOfDay.Daylight, scale);

        /// <summary>Applies trilight ambient + SH probe for <paramref name="timeOfDay"/> scaled by <paramref name="scale"/>.</summary>
        public static void ApplyAmbient(StadiumTimeOfDay timeOfDay, float scale = 1f)
        {
            var preset = GetPreset(timeOfDay);
            scale = Mathf.Max(0f, scale);
            Color sky = Scale(preset.AmbientSkyLinear, scale);
            Color equator = Scale(preset.AmbientEquatorLinear, scale);
            Color ground = Scale(preset.AmbientGroundLinear, scale);
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientIntensity = 1f;
            RenderSettings.ambientSkyColor = sky.gamma;
            RenderSettings.ambientEquatorColor = equator.gamma;
            RenderSettings.ambientGroundColor = ground.gamma;
            RenderSettings.ambientProbe = BuildTrilightProbe(sky, equator, ground);
        }

        private static Color Scale(Color c, float s) => new Color(c.r * s, c.g * s, c.b * s, c.a);

        /// <summary>SH probe: equator everywhere, plus up and down lobes towards sky and ground colours.</summary>
        public static SphericalHarmonicsL2 BuildTrilightProbe(Color sky, Color equator, Color ground)
        {
            var sh = new SphericalHarmonicsL2();
            sh.Clear();
            sh.AddAmbientLight(equator);
            sh.AddDirectionalLight(Vector3.up, sky - equator, 1f);
            sh.AddDirectionalLight(Vector3.down, ground - equator, 1f);
            return sh;
        }

        /// <summary>SMAA (high) on top of the URP asset's MSAA 4x: cleans line, net and stand-edge crawl; the mobile tier
        /// uses FXAA over MSAA 2x. TAA is not used: it needs MSAA off and motion vectors for every procedural mesh, and
        /// ghosts the small fast ball.</summary>
        public static void ConfigureAntialiasing(UniversalAdditionalCameraData camData)
        {
            if (camData == null) return;
            switch (Quality.PostAa)
            {
                case PostAntialiasing.None:
                    camData.antialiasing = AntialiasingMode.None;
                    break;
                case PostAntialiasing.Fxaa:
                    camData.antialiasing = AntialiasingMode.FastApproximateAntialiasing;
                    break;
                case PostAntialiasing.SmaaLow:
                    camData.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
                    camData.antialiasingQuality = AntialiasingQuality.Low;
                    break;
                default:
                    camData.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
                    camData.antialiasingQuality = AntialiasingQuality.High;
                    break;
            }
        }
    }
}
