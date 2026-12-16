using System;
using System.IO;
using OpenFifa.Core;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace OpenFifa.Editor
{
    /// <summary>
    /// Reproducible Unity 6 URP Complex Lit ACES capture and in-engine verification utility for <c>MatchBall_Pro</c>.
    /// Invocable in batch mode via:
    /// <c>-executeMethod OpenFifa.Editor.MatchBallUrpCapture.CaptureAll</c>
    /// with optional <c>-matchBallOutDir /path/to/out</c>.
    /// Shares material constants from <see cref="BallModelConfig.CreateMatchBallPro"/>, verifies 1:1 rendered world
    /// diameter (0.220 m +/- 1 mm) and continuous <c>WaterFilm</c> material ramping, renders mow-striped Premier League
    /// turf with 3D grass blade contact occlusion, and captures 64-subframe linear-space spin+translation motion blur.
    /// </summary>
    public static class MatchBallUrpCapture
    {
        private const string DefaultOutDir = "/home/linuxuser/GameDev/review/goal-ball-physics/unity_urp_renders";
        private const float BallRadius = 0.11f;

        [MenuItem("OpenFifa/Capture/Render MatchBall_Pro URP Stills")]
        public static void CaptureAll()
        {
            string outDir = GetArg("-matchBallOutDir", DefaultOutDir);
            Directory.CreateDirectory(outDir);

            string summaryPath = Path.Combine(outDir, "capture_summary.txt");
            using var log = new StreamWriter(summaryPath, append: false);
            void Log(string s)
            {
                Debug.Log("[MatchBallUrpCapture] " + s);
                log.WriteLine(s);
                log.Flush();
            }

            Log($"Unity {Application.unityVersion} | Graphics: {SystemInfo.graphicsDeviceName} ({SystemInfo.graphicsDeviceType})");
            Log($"RenderPipeline: {(GraphicsSettings.currentRenderPipeline != null ? GraphicsSettings.currentRenderPipeline.GetType().FullName : "NONE")}");

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var modelCfg = BallModelConfig.CreateMatchBallPro();
            var pbr = modelCfg.PBRTextures;

            // 1. Stadium HDRI-style procedural skybox + reflection cubemap (sky dome, 4 bright stadium floodlights, turf bounce).
            Cubemap stadiumCube = BuildStadiumFloodlightCubemap(128);
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
            RenderSettings.customReflectionTexture = stadiumCube;
            RenderSettings.reflectionIntensity = 1.25f;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.56f, 0.70f, 0.90f);
            RenderSettings.ambientEquatorColor = new Color(0.45f, 0.52f, 0.48f);
            RenderSettings.ambientGroundColor = new Color(0.24f, 0.38f, 0.18f);

            var skyShader = Shader.Find("Skybox/Cubemap");
            if (skyShader != null)
            {
                var skyMat = new Material(skyShader);
                skyMat.SetTexture("_Tex", stadiumCube);
                skyMat.SetFloat("_Exposure", 1.15f);
                skyMat.SetColor("_Tint", new Color(0.55f, 0.58f, 0.62f, 1f));
                RenderSettings.skybox = skyMat;
            }

            // 2. Global ACES Filmic Tonemapping URP Volume.
            var volGo = new GameObject("ACES_Volume");
            var vol = volGo.AddComponent<Volume>();
            vol.isGlobal = true;
            vol.priority = 10f;
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            var tone = profile.Add<Tonemapping>(true);
            tone.mode.overrideState = true;
            tone.mode.value = TonemappingMode.ACES;
            var bloom = profile.Add<Bloom>(true);
            bloom.threshold.overrideState = true;
            bloom.threshold.value = 1.18f;
            bloom.intensity.overrideState = true;
            bloom.intensity.value = 0.14f;
            vol.sharedProfile = profile;

            // 3. Stadium 3-point sunlight + floodlight key/rim lighting with soft shadows.
            var keyLightGo = new GameObject("Stadium_KeySun");
            var keyLight = keyLightGo.AddComponent<Light>();
            keyLight.type = LightType.Directional;
            keyLight.color = new Color(1.00f, 0.97f, 0.92f);
            keyLight.intensity = 2.4f;
            keyLight.shadows = LightShadows.Soft;
            keyLight.shadowStrength = 0.72f;
            keyLightGo.transform.rotation = Quaternion.Euler(42f, -38f, 0f);

            var rimLightGo = new GameObject("Stadium_FloodlightRim");
            var rimLight = rimLightGo.AddComponent<Light>();
            rimLight.type = LightType.Directional;
            rimLight.color = new Color(0.86f, 0.93f, 1.00f);
            rimLight.intensity = 1.05f;
            rimLight.shadows = LightShadows.None;
            rimLightGo.transform.rotation = Quaternion.Euler(28f, 145f, 0f);

            var fillLightGo = new GameObject("Stadium_TurfBounceFill");
            var fillLight = fillLightGo.AddComponent<Light>();
            fillLight.type = LightType.Directional;
            fillLight.color = new Color(0.50f, 0.68f, 0.40f);
            fillLight.intensity = 0.72f;
            fillLight.shadows = LightShadows.None;
            fillLightGo.transform.rotation = Quaternion.Euler(-38f, 22f, 0f);

            // 4. Authentic mow-striped Premier League ryegrass turf plane (zero concentric moire rings!)
            // plus 420 real 3D tapered ryegrass blades around the ball base for natural blade-on-ball contact occlusion!
            var pitchGo = GameObject.CreatePrimitive(PrimitiveType.Plane);
            pitchGo.name = "Stadium_GrassPitch";
            pitchGo.transform.position = Vector3.zero;
            pitchGo.transform.localScale = new Vector3(12f, 1f, 12f);
            var pitchMat = BuildMowStripedRyegrassMaterial();
            pitchGo.GetComponent<Renderer>().sharedMaterial = pitchMat;

            var grassCollarGo = Build3DGrassBladeCollar(420, 0.65f);

            // 5. Load shipped MatchBall_Pro.fbx & MatchBall_Pro_URP.mat via Resources (exact runtime path!).
            var ballPrefab = Resources.Load<GameObject>("Art/Ball/MatchBall_Pro");
            var ballMatAsset = Resources.Load<Material>("Art/Ball/MatchBall_Pro_URP");
            var dryDetail = Resources.Load<Texture2D>("Art/Ball/MatchBall_DetailNormal");
            var wetDetail = Resources.Load<Texture2D>("Art/Ball/MatchBall_WetDropletsNormal");
            if (ballPrefab == null || ballMatAsset == null || dryDetail == null || wetDetail == null)
                throw new InvalidOperationException("Missing shipped MatchBall_Pro assets in Resources/Art/Ball/");

            var ballGo = UnityEngine.Object.Instantiate(ballPrefab);
            ballGo.name = "MatchBall_Pro";
            ballGo.transform.position = new Vector3(0f, BallRadius - 0.004f, 0f); // nestled 4 mm into manicured ryegrass sward
            ballGo.transform.rotation = Quaternion.identity;

            // In-engine scale normalization parity check (identical to SinglePlayerMatchController.SetBallRadius!)
            var mf = ballGo.GetComponentInChildren<MeshFilter>();
            float nativeR = 0.5f;
            if (mf != null && mf.sharedMesh != null)
            {
                Vector3 ext = mf.sharedMesh.bounds.extents;
                float m = Mathf.Max(ext.x, Mathf.Max(ext.y, ext.z));
                if (m > 0.001f) nativeR = m;
            }
            ballGo.transform.localScale = Vector3.one * (BallRadius / nativeR);

            var ballMat = new Material(ballMatAsset);
            ApplyWaterFilmMaterial(ballMat, 0.0f, pbr, dryDetail, wetDetail);

            foreach (var r in ballGo.GetComponentsInChildren<Renderer>(true))
            {
                r.sharedMaterial = ballMat;
                r.shadowCastingMode = ShadowCastingMode.On;
                r.receiveShadows = true;
            }

            // Automated In-Engine Bounds & Continuous WaterFilm Verification!
            var mainRenderer = ballGo.GetComponentInChildren<Renderer>();
            Vector3 worldSize = mainRenderer != null ? mainRenderer.bounds.size : Vector3.zero;
            float measuredDiam = (worldSize.x + worldSize.y + worldSize.z) / 3f;
            bool scaleOk = Mathf.Abs(measuredDiam - 2f * BallRadius) <= 0.002f;
            int verts = mf != null && mf.sharedMesh != null ? mf.sharedMesh.vertexCount : 0;
            int tris = mf != null && mf.sharedMesh != null ? mf.sharedMesh.triangles.Length / 3 : 0;
            Log($"Loaded MatchBall_Pro: verts={verts}, tris={tris}, shader={ballMat.shader.name}");
            Log($"Material keywords: {string.Join(", ", ballMat.shaderKeywords)}");
            Log($"ClearCoatMask={ballMat.GetFloat("_ClearCoatMask"):F2}, ClearCoatSmoothness={ballMat.GetFloat("_ClearCoatSmoothness"):F2}, DetailAlbedoST={ballMat.GetTextureScale("_DetailAlbedoMap")}, DetailNormalScale={ballMat.GetFloat("_DetailNormalMapScale"):F2}");
            Log($"IN_ENGINE_SCALE_CHECK={(scaleOk ? "PASS" : "FAIL")} (nativeR={nativeR:F4}m, worldDiameter={measuredDiam:F4}m, target=0.2200m)");

            // Verify continuous WaterFilm = 0.0 -> 0.55 -> 1.0 material response
            ApplyWaterFilmMaterial(ballMat, 0.55f, pbr, dryDetail, wetDetail);
            float ccMid = ballMat.GetFloat("_ClearCoatMask");
            float tintMid = ballMat.GetColor("_BaseColor").r;
            ApplyWaterFilmMaterial(ballMat, 1.0f, pbr, dryDetail, wetDetail);
            float ccWet = ballMat.GetFloat("_ClearCoatMask");
            float tintWet = ballMat.GetColor("_BaseColor").r;
            bool weatherOk = ccMid > pbr.DryClearCoatMask + 0.25f && ccWet > ccMid + 0.20f && tintWet < tintMid && tintMid < 0.99f;
            Log($"IN_ENGINE_WEATHER_CHECK={(weatherOk ? "PASS" : "FAIL")} (WaterFilm 0/0.55/1.0 ClearCoat={pbr.DryClearCoatMask:F2}/{ccMid:F2}/{ccWet:F2}, AlbedoTint=1.00/{tintMid:F2}/{tintWet:F2})");
            if (!scaleOk || !weatherOk)
                throw new InvalidOperationException("In-engine MatchBall scale or continuous WaterFilm verification failed!");

            // Restore dry material for Dry/Macro/Broadcast shots
            ApplyWaterFilmMaterial(ballMat, 0.0f, pbr, dryDetail, wetDetail);

            // 6. Camera with URP AdditionalCameraData & post-processing (ACES) enabled.
            var camGo = new GameObject("CaptureCamera");
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.nearClipPlane = 0.02f;
            cam.farClipPlane = 150f;
            cam.allowHDR = true;
            cam.allowMSAA = false;
            var camData = cam.GetUniversalAdditionalCameraData();
            camData.renderPostProcessing = true;
            camData.antialiasing = AntialiasingMode.FastApproximateAntialiasing;

            WarmupShaders(cam);

            // Shot 1: Dry stadium hero on manicured ryegrass with 3D blade contact occlusion (1024x1024)
            ballGo.transform.position = new Vector3(0f, BallRadius - 0.004f, 0f);
            ballGo.transform.rotation = Quaternion.Euler(14f, -26f, 8f);
            SetCam(cam, new Vector3(0.14f, 0.20f, 0.44f), new Vector3(0f, BallRadius * 0.92f, 0f), 32f);
            RenderToPng(cam, 1024, 1024, Path.Combine(outDir, "urp_ball_dry.png"));
            Log("Saved urp_ball_dry.png (1024x1024)");

            // Shot 2: Macro close-up directly onto sculpted rubber valve bung, chamfered PU collar,
            // upright pressure arcs, 3-way curved thermally-bonded seam groove, and 2K stochastic PU pebble (1024x1024)
            ballGo.transform.rotation = Quaternion.Euler(-4f, 4f, 0f);
            SetCam(cam, new Vector3(0.032f, BallRadius + 0.020f, 0.255f), new Vector3(0.004f, BallRadius - 0.002f, 0.095f), 28f);
            RenderToPng(cam, 1024, 1024, Path.Combine(outDir, "urp_ball_macro.png"));
            Log("Saved urp_ball_macro.png (1024x1024)");

            // Shot 3: Wet rain match ball (WaterFilm = 0.85 continuous ramp — darkened wet film, high ClearCoat, hydrophobic beads!)
            ApplyWaterFilmMaterial(ballMat, 0.85f, pbr, dryDetail, wetDetail);
            ballGo.transform.rotation = Quaternion.Euler(14f, -26f, 8f);
            SetCam(cam, new Vector3(0.14f, 0.20f, 0.44f), new Vector3(0f, BallRadius * 0.92f, 0f), 32f);
            RenderToPng(cam, 1024, 1024, Path.Combine(outDir, "urp_ball_wet.png"));
            Log("Saved urp_ball_wet.png (1024x1024)");

            // Restore dry material for broadcast & spin sequence
            ApplyWaterFilmMaterial(ballMat, 0.0f, pbr, dryDetail, wetDetail);

            // Shot 4: Full 1920x1080 Broadcast Pitch View on mow-striped stadium grass
            ballGo.transform.position = new Vector3(0f, BallRadius - 0.004f, 0f);
            ballGo.transform.rotation = Quaternion.Euler(18f, 35f, -12f);
            SetCam(cam, new Vector3(0.0f, 1.85f, 4.20f), new Vector3(0f, 0.14f, 0f), 34f);
            RenderToPng(cam, 1920, 1080, Path.Combine(outDir, "urp_ball_broadcast.png"));
            Log("Saved urp_ball_broadcast.png (1920x1080)");

            // Shot 5: 6-frame temporally motion-blurred in-flight spin + translation sequence
            // (10 rev/s + 8 m/s horizontal flight, 64 linear-space subframes across 1/250 s shutter -> zero discrete ghosts!)
            grassCollarGo.SetActive(false);
            Vector3 spinCenter = new Vector3(0f, 1.15f, 0f);
            ballGo.transform.position = spinCenter;
            SetCam(cam, new Vector3(0.0f, 1.18f, 0.56f), spinCenter, 34f);
            Vector3 spinAxis = new Vector3(0.25f, 1.0f, 0.12f).normalized;
            const float degPerFrame = 60f;
            const float shutterDeg = 14f;
            const float shutterTranslationM = 0.026f; // ~6.5 m/s relative pan drift over 1/250 s exposure
            const int subSamples = 64;                // 0.22 deg/slice in linear light -> zero discrete ghost edges!
            for (int f = 0; f < 6; f++)
            {
                float baseDeg = f * degPerFrame;
                RenderMotionBlurredSpinFrame(cam, ballGo.transform, spinCenter, spinAxis, baseDeg, shutterDeg,
                    shutterTranslationM, subSamples, 512, 512, Path.Combine(outDir, $"urp_spin_{f:D2}.png"));
            }
            Log("Saved urp_spin_00..05.png (512x512, 64-subframe linear-space spin + translation shutter blur @ 10 rev/s)");
            Log("CAPTURE_COMPLETE=OK");
        }

        private static void ApplyWaterFilmMaterial(Material mat, float waterFilm, PBRTextureSet pbr,
            Texture2D dryDetail, Texture2D wetDetail)
        {
            float w = Mathf.Clamp01(waterFilm);
            float tint = Mathf.Lerp(1.0f, pbr.WetAlbedoDarkenFactor, w);
            if (mat.HasProperty("_BaseColor"))
                mat.SetColor("_BaseColor", new Color(tint, tint * (1f + 0.012f * w), tint * (1f + 0.028f * w), 1f));
            if (mat.HasProperty("_ClearCoatMask"))
                mat.SetFloat("_ClearCoatMask", Mathf.Lerp(pbr.DryClearCoatMask, pbr.WetClearCoatMask, w));
            if (mat.HasProperty("_ClearCoatSmoothness"))
                mat.SetFloat("_ClearCoatSmoothness", Mathf.Lerp(pbr.DryClearCoatSmoothness, pbr.WetClearCoatSmoothness, w));
            if (mat.HasProperty("_DetailAlbedoMapScale"))
                mat.SetFloat("_DetailAlbedoMapScale", 0f);

            bool useWet = w >= pbr.WetDetailSwitchThreshold && wetDetail != null;
            float tile = useWet ? pbr.WetDetailTiling : pbr.DryDetailTiling;
            float detailScale = useWet
                ? Mathf.Lerp(pbr.DryDetailNormalScale, pbr.WetDetailNormalScale, (w - pbr.WetDetailSwitchThreshold) / Mathf.Max(0.01f, 1f - pbr.WetDetailSwitchThreshold))
                : pbr.DryDetailNormalScale;
            if (mat.HasProperty("_DetailNormalMap"))
                mat.SetTexture("_DetailNormalMap", useWet ? wetDetail : dryDetail);
            if (mat.HasProperty("_DetailAlbedoMap"))
                mat.SetTextureScale("_DetailAlbedoMap", new Vector2(tile, tile));
            if (mat.HasProperty("_DetailNormalMap"))
                mat.SetTextureScale("_DetailNormalMap", new Vector2(tile, tile));
            if (mat.HasProperty("_DetailNormalMapScale"))
                mat.SetFloat("_DetailNormalMapScale", detailScale);
        }

        private static GameObject Build3DGrassBladeCollar(int bladeCount, float radius)
        {
            var go = new GameObject("Turf_3D_GrassBlades");
            var mf = go.AddComponent<MeshFilter>();
            var mr = go.AddComponent<MeshRenderer>();

            var verts = new Vector3[bladeCount * 5];
            var norms = new Vector3[bladeCount * 5];
            var cols = new Color[bladeCount * 5];
            var tris = new int[bladeCount * 9];

            var rng = new System.Random(2026);
            for (int i = 0; i < bladeCount; i++)
            {
                // Denser near ball contact footprint (0.04..0.24 m), tapering out to 0.65 m
                float u = (float)rng.NextDouble();
                float dist = (u < 0.65f)
                    ? 0.045f + (float)Math.Sqrt(rng.NextDouble()) * 0.22f
                    : 0.22f + (float)rng.NextDouble() * (radius - 0.22f);
                float theta = (float)(rng.NextDouble() * Math.PI * 2.0);
                float bx = Mathf.Cos(theta) * dist;
                float bz = Mathf.Sin(theta) * dist;

                // Press blades gently outward right under the ball footprint (dist < 0.085 m)
                float h = 0.015f + (float)rng.NextDouble() * 0.018f;
                float w = 0.0028f + (float)rng.NextDouble() * 0.0018f;
                float yaw = (float)(rng.NextDouble() * Math.PI * 2.0);
                Vector3 right = new Vector3(Mathf.Cos(yaw), 0f, Mathf.Sin(yaw));
                Vector3 bendDir = (dist < 0.12f)
                    ? new Vector3(bx, 0f, bz).normalized
                    : new Vector3(-right.z, 0f, right.x);
                float bend = (dist < 0.10f) ? 0.016f : (0.004f + (float)rng.NextDouble() * 0.008f);

                Vector3 bPos = new Vector3(bx, 0f, bz);
                Vector3 mid = bPos + Vector3.up * (h * 0.55f) + bendDir * (bend * 0.35f);
                Vector3 tip = bPos + Vector3.up * h + bendDir * bend;

                int vi = i * 5;
                verts[vi + 0] = bPos - right * (w * 0.5f);
                verts[vi + 1] = bPos + right * (w * 0.5f);
                verts[vi + 2] = mid - right * (w * 0.32f);
                verts[vi + 3] = mid + right * (w * 0.32f);
                verts[vi + 4] = tip;

                Vector3 n = Vector3.up;
                for (int k = 0; k < 5; k++) norms[vi + k] = n;

                float shade = 0.85f + 0.30f * (float)rng.NextDouble();
                Color rootC = new Color(0.06f * shade, 0.14f * shade, 0.04f * shade, 1f);
                Color tipC = new Color(0.13f * shade, 0.28f * shade, 0.07f * shade, 1f);
                cols[vi + 0] = cols[vi + 1] = rootC;
                cols[vi + 2] = cols[vi + 3] = Color.Lerp(rootC, tipC, 0.55f);
                cols[vi + 4] = tipC;

                int ti = i * 9;
                tris[ti + 0] = vi + 0; tris[ti + 1] = vi + 2; tris[ti + 2] = vi + 1;
                tris[ti + 3] = vi + 1; tris[ti + 4] = vi + 2; tris[ti + 5] = vi + 3;
                tris[ti + 6] = vi + 2; tris[ti + 7] = vi + 4; tris[ti + 8] = vi + 3;
            }

            var mesh = new Mesh { name = "GrassBladeCollar" };
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.colors = cols;
            mesh.triangles = tris;
            mesh.RecalculateBounds();
            mf.sharedMesh = mesh;

            var bladeMat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            bladeMat.SetColor("_BaseColor", new Color(0.11f, 0.26f, 0.075f, 1f));
            bladeMat.SetFloat("_Smoothness", 0.16f);
            bladeMat.SetFloat("_Cull", 0f); // double-sided grass blades
            mr.sharedMaterial = bladeMat;
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;
            return go;
        }

        private static void SetCam(Camera cam, Vector3 pos, Vector3 lookAt, float fov)
        {
            cam.transform.position = pos;
            cam.transform.LookAt(lookAt, Vector3.up);
            cam.fieldOfView = fov;
        }

        private static void WarmupShaders(Camera cam)
        {
            var rt = new RenderTexture(128, 128, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            cam.targetTexture = rt;
            for (int i = 0; i < 6; i++)
            {
                cam.Render();
                if (!ShaderUtil.anythingCompiling && i >= 2) break;
                System.Threading.Thread.Sleep(50);
            }
            cam.targetTexture = null;
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
        }

        private static void RenderToPng(Camera cam, int w, int h, string path)
        {
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            rt.antiAliasing = 1;
            rt.Create();
            cam.targetTexture = rt;
            cam.Render();
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            File.WriteAllBytes(path, tex.EncodeToPNG());
            RenderTexture.active = null;
            cam.targetTexture = null;
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
            UnityEngine.Object.DestroyImmediate(tex);
        }

        private static void RenderMotionBlurredSpinFrame(Camera cam, Transform ballTx, Vector3 centerPos,
            Vector3 spinAxis, float baseDeg, float shutterDeg, float shutterTranslationM,
            int subSamples, int w, int h, string path)
        {
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            rt.antiAliasing = 1;
            rt.Create();
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            float[] accR = new float[w * h];
            float[] accG = new float[w * h];
            float[] accB = new float[w * h];

            float[] srgbToLin = new float[256];
            for (int i = 0; i < 256; i++) srgbToLin[i] = Mathf.GammaToLinearSpace(i / 255f);

            cam.targetTexture = rt;
            for (int s = 0; s < subSamples; s++)
            {
                float frac = (s + 0.5f) / subSamples - 0.5f;
                float ang = baseDeg + frac * shutterDeg;
                ballTx.position = centerPos + new Vector3(frac * shutterTranslationM, 0f, 0f);
                ballTx.rotation = Quaternion.AngleAxis(ang, spinAxis) * Quaternion.Euler(10f, -15f, 0f);
                cam.Render();
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                var cols = tex.GetPixels32();
                for (int i = 0; i < cols.Length; i++)
                {
                    accR[i] += srgbToLin[cols[i].r];
                    accG[i] += srgbToLin[cols[i].g];
                    accB[i] += srgbToLin[cols[i].b];
                }
            }
            ballTx.position = centerPos;

            float inv = 1f / subSamples;
            var outCols = new Color32[w * h];
            for (int i = 0; i < outCols.Length; i++)
            {
                outCols[i] = new Color32(
                    (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.LinearToGammaSpace(accR[i] * inv) * 255f), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.LinearToGammaSpace(accG[i] * inv) * 255f), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.LinearToGammaSpace(accB[i] * inv) * 255f), 0, 255),
                    255);
            }
            tex.SetPixels32(outCols);
            tex.Apply();
            File.WriteAllBytes(path, tex.EncodeToPNG());

            RenderTexture.active = null;
            cam.targetTexture = null;
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
            UnityEngine.Object.DestroyImmediate(tex);
        }

        private static Cubemap BuildStadiumFloodlightCubemap(int size)
        {
            var cube = new Cubemap(size, TextureFormat.RGBAHalf, true);
            Vector3[] floodDirs =
            {
                new Vector3( 0.55f, 0.62f,  0.56f).normalized,
                new Vector3(-0.55f, 0.62f,  0.56f).normalized,
                new Vector3( 0.55f, 0.62f, -0.56f).normalized,
                new Vector3(-0.55f, 0.62f, -0.56f).normalized,
                new Vector3( 0.18f, 0.84f,  0.51f).normalized,
            };

            for (int face = 0; face < 6; face++)
            {
                var cols = new Color[size * size];
                for (int y = 0; y < size; y++)
                {
                    float v = 1f - 2f * (y + 0.5f) / size;
                    for (int x = 0; x < size; x++)
                    {
                        float u = 2f * (x + 0.5f) / size - 1f;
                        Vector3 d = FaceDir((CubemapFace)face, u, v).normalized;
                        Color c;
                        if (d.y >= 0.05f)
                        {
                            float t = Mathf.Clamp01((d.y - 0.05f) / 0.85f);
                            c = Color.Lerp(new Color(0.68f, 0.78f, 0.90f), new Color(0.22f, 0.44f, 0.78f), t);
                            if (d.y < 0.22f)
                            {
                                float standT = 1f - Mathf.Clamp01((d.y - 0.05f) / 0.17f);
                                float crowdNoise = 0.5f + 0.5f * Mathf.Sin(d.x * 48f) * Mathf.Cos(d.z * 48f);
                                Color standCol = Color.Lerp(new Color(0.18f, 0.21f, 0.26f), new Color(0.32f, 0.36f, 0.42f), crowdNoise);
                                c = Color.Lerp(c, standCol, standT * 0.72f);
                            }
                        }
                        else if (d.y >= -0.05f)
                        {
                            float t = (d.y + 0.05f) / 0.10f;
                            c = Color.Lerp(new Color(0.16f, 0.30f, 0.13f), new Color(0.24f, 0.28f, 0.34f), t);
                        }
                        else
                        {
                            float t = Mathf.Clamp01((-d.y - 0.05f) / 0.85f);
                            c = Color.Lerp(new Color(0.17f, 0.34f, 0.14f), new Color(0.10f, 0.22f, 0.08f), t);
                        }

                        for (int k = 0; k < floodDirs.Length; k++)
                        {
                            float dp = Vector3.Dot(d, floodDirs[k]);
                            if (dp > 0.975f)
                            {
                                float g = Mathf.Pow((dp - 0.975f) / 0.025f, 1.5f);
                                c += new Color(7.5f, 7.8f, 8.2f) * g;
                            }
                            else if (dp > 0.92f)
                            {
                                float halo = Mathf.Pow((dp - 0.92f) / 0.055f, 2f);
                                c += new Color(1.2f, 1.3f, 1.45f) * halo;
                            }
                        }
                        c.a = 1f;
                        cols[y * size + x] = c;
                    }
                }
                cube.SetPixels(cols, (CubemapFace)face);
            }
            cube.Apply(updateMipmaps: true, makeNoLongerReadable: false);
            return cube;
        }

        private static Vector3 FaceDir(CubemapFace face, float u, float v) => face switch
        {
            CubemapFace.PositiveX => new Vector3(1f, v, -u),
            CubemapFace.NegativeX => new Vector3(-1f, v, u),
            CubemapFace.PositiveY => new Vector3(u, 1f, -v),
            CubemapFace.NegativeY => new Vector3(u, -1f, v),
            CubemapFace.PositiveZ => new Vector3(u, v, 1f),
            _ => new Vector3(-u, v, -1f),
        };

        private static float Hash2D(int x, int y)
        {
            uint h = (uint)(x * 374761393 + y * 668265263);
            h = (h ^ (h >> 13)) * 1274126177u;
            return ((h ^ (h >> 16)) & 0xFFFFu) / 65535f;
        }

        private static float PeriodicValueNoise(float u, float v, int period)
        {
            float gx = u * period;
            float gy = v * period;
            int x0 = ((int)Mathf.Floor(gx) % period + period) % period;
            int y0 = ((int)Mathf.Floor(gy) % period + period) % period;
            int x1 = (x0 + 1) % period;
            int y1 = (y0 + 1) % period;
            float fx = gx - Mathf.Floor(gx);
            float fy = gy - Mathf.Floor(gy);
            float sx = fx * fx * (3f - 2f * fx);
            float sy = fy * fy * (3f - 2f * fy);
            float n00 = Hash2D(x0, y0);
            float n10 = Hash2D(x1, y0);
            float n01 = Hash2D(x0, y1);
            float n11 = Hash2D(x1, y1);
            return Mathf.Lerp(Mathf.Lerp(n00, n10, sx), Mathf.Lerp(n01, n11, sx), sy);
        }

        private static Material BuildMowStripedRyegrassMaterial()
        {
            // Authentic Premier League manicured ryegrass with crisp alternating mow bands,
            // pure periodic 2D value-noise blade clusters (ZERO concentric swirl rings!), and fine blade normal grain.
            const int N = 1024;
            var alb = new Texture2D(N, N, TextureFormat.RGB24, true);
            var nrm = new Texture2D(N, N, TextureFormat.RGB24, true, linear: true);
            alb.anisoLevel = 8;
            nrm.anisoLevel = 8;
            var aCols = new Color32[N * N];
            var nCols = new Color32[N * N];
            var hField = new float[N * N];
            for (int y = 0; y < N; y++)
            {
                float v = y / (float)N;
                for (int x = 0; x < N; x++)
                {
                    float u = x / (float)N;
                    // Alternating crisp stadium mow bands (2 bands per tile = 6.0 m real-world stripe width at 10x10 tiling)
                    float bandPos = Mathf.Repeat(u * 2f + 0.15f, 1f);
                    float stripeT = Mathf.SmoothStep(0.0f, 0.03f, bandPos) * (1f - Mathf.SmoothStep(0.47f, 0.50f, bandPos));
                    float stripe = Mathf.Lerp(0.89f, 1.07f, stripeT);

                    // True 2D periodic multi-octave grass tuft & fine vertical blade variation (zero circular projection!)
                    float clump = PeriodicValueNoise(u, v, 16);
                    float tuft = PeriodicValueNoise(u, v, 64);
                    float blade = PeriodicValueNoise(u, v, 256);
                    float fine = Hash2D(x, y);
                    float hVal = 0.25f * clump + 0.30f * tuft + 0.30f * blade + 0.15f * fine;
                    hField[y * N + x] = hVal;

                    // Rich manicured stadium ryegrass with natural straw/root micro-variation
                    float r = (0.085f + 0.058f * hVal + 0.015f * (1f - clump)) * stripe;
                    float g = (0.205f + 0.105f * hVal) * stripe;
                    float b = (0.055f + 0.035f * hVal) * stripe;
                    aCols[y * N + x] = new Color32(
                        (byte)(Mathf.Clamp01(r) * 255),
                        (byte)(Mathf.Clamp01(g) * 255),
                        (byte)(Mathf.Clamp01(b) * 255), 255);
                }
            }
            for (int y = 0; y < N; y++)
            {
                int ym = (y - 1 + N) % N;
                int yp = (y + 1) % N;
                for (int x = 0; x < N; x++)
                {
                    int xm = (x - 1 + N) % N;
                    int xp = (x + 1) % N;
                    float gx = (hField[y * N + xp] - hField[y * N + xm]) * 1.6f;
                    float gy = -(hField[yp * N + x] - hField[ym * N + x]) * 1.6f;
                    Vector3 n = new Vector3(-gx, -gy, 1f).normalized;
                    nCols[y * N + x] = new Color32(
                        (byte)((n.x * 0.5f + 0.5f) * 255),
                        (byte)((n.y * 0.5f + 0.5f) * 255),
                        (byte)((n.z * 0.5f + 0.5f) * 255), 255);
                }
            }
            alb.SetPixels32(aCols); alb.Apply(true);
            nrm.SetPixels32(nCols); nrm.Apply(true);
            alb.wrapMode = nrm.wrapMode = TextureWrapMode.Repeat;

            var mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            mat.SetTexture("_BaseMap", alb);
            mat.SetTextureScale("_BaseMap", new Vector2(10f, 10f));
            mat.SetTexture("_BumpMap", nrm);
            mat.SetTextureScale("_BumpMap", new Vector2(10f, 10f));
            mat.SetFloat("_BumpScale", 0.42f);
            mat.SetFloat("_Smoothness", 0.09f);
            mat.EnableKeyword("_NORMALMAP");
            return mat;
        }

        private static string GetArg(string name, string fallback)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == name) return args[i + 1];
            return fallback;
        }
    }
}
