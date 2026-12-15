using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace OpenFifa.Editor
{
    /// <summary>
    /// Reproducible Unity 6 URP Complex Lit ACES capture utility for <c>MatchBall_Pro</c>.
    /// Invocable in batch mode via:
    /// <c>-executeMethod OpenFifa.Editor.MatchBallUrpCapture.CaptureAll</c>
    /// with optional <c>-matchBallOutDir /path/to/out</c>.
    /// Renders dry, wet (ClearCoat 0.96/0.98 + droplet beading), valve-socket macro, 1920x1080 broadcast pitch,
    /// and a 6-frame temporally motion-blurred 10 rev/s spin readability sequence under a stadium sky &amp; floodlight cubemap.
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
            bloom.threshold.value = 1.15f;
            bloom.intensity.overrideState = true;
            bloom.intensity.value = 0.15f;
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
            fillLight.color = new Color(0.52f, 0.70f, 0.42f);
            fillLight.intensity = 0.74f;
            fillLight.shadows = LightShadows.None;
            fillLightGo.transform.rotation = Quaternion.Euler(-38f, 22f, 0f);

            // 4. Realistic stadium grass turf plane with mow stripes, blade grain, and subtle chalk touchline.
            var pitchGo = GameObject.CreatePrimitive(PrimitiveType.Plane);
            pitchGo.name = "Stadium_GrassPitch";
            pitchGo.transform.position = Vector3.zero;
            pitchGo.transform.localScale = new Vector3(12f, 1f, 12f);
            var pitchMat = BuildGrassTurfMaterial();
            pitchGo.GetComponent<Renderer>().sharedMaterial = pitchMat;

            // 5. Load shipped MatchBall_Pro.fbx & MatchBall_Pro_URP.mat via Resources (exact runtime path!).
            var ballPrefab = Resources.Load<GameObject>("Art/Ball/MatchBall_Pro");
            var ballMatAsset = Resources.Load<Material>("Art/Ball/MatchBall_Pro_URP");
            if (ballPrefab == null || ballMatAsset == null)
                throw new InvalidOperationException($"Missing Resources/Art/Ball/MatchBall_Pro ({ballPrefab != null}) or MatchBall_Pro_URP ({ballMatAsset != null})");

            var ballGo = UnityEngine.Object.Instantiate(ballPrefab);
            ballGo.name = "MatchBall_Pro";
            ballGo.transform.position = new Vector3(0f, BallRadius, 0f);
            ballGo.transform.rotation = Quaternion.identity;

            var dryMat = new Material(ballMatAsset);
            // Enforce exact URP Complex Lit _DetailAlbedoMap_ST tiling (LitInput.hlsl:239,285)
            if (dryMat.HasProperty("_DetailAlbedoMap"))
                dryMat.SetTextureScale("_DetailAlbedoMap", new Vector2(16f, 16f));
            if (dryMat.HasProperty("_DetailNormalMap"))
                dryMat.SetTextureScale("_DetailNormalMap", new Vector2(16f, 16f));
            if (dryMat.HasProperty("_DetailAlbedoMapScale"))
                dryMat.SetFloat("_DetailAlbedoMapScale", 0f);

            var mf = ballGo.GetComponentInChildren<MeshFilter>();
            int verts = mf != null && mf.sharedMesh != null ? mf.sharedMesh.vertexCount : 0;
            int tris = mf != null && mf.sharedMesh != null ? mf.sharedMesh.triangles.Length / 3 : 0;
            Log($"Loaded MatchBall_Pro: verts={verts}, tris={tris}, shader={dryMat.shader.name}");
            Log($"Material keywords: {string.Join(", ", dryMat.shaderKeywords)}");
            Log($"ClearCoatMask={dryMat.GetFloat("_ClearCoatMask"):F2}, ClearCoatSmoothness={dryMat.GetFloat("_ClearCoatSmoothness"):F2}, DetailAlbedoST={dryMat.GetTextureScale("_DetailAlbedoMap")}, DetailNormalScale={dryMat.GetFloat("_DetailNormalMapScale"):F2}");

            foreach (var r in ballGo.GetComponentsInChildren<Renderer>(true))
            {
                r.sharedMaterial = dryMat;
                r.shadowCastingMode = ShadowCastingMode.On;
                r.receiveShadows = true;
            }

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

            // Shot 1: Dry studio/stadium hero on turf (1024x1024) — rotated 30 deg so graphics + thermal seams + valve edge all show!
            ballGo.transform.position = new Vector3(0f, BallRadius, 0f);
            ballGo.transform.rotation = Quaternion.Euler(14f, -26f, 8f);
            SetCam(cam, new Vector3(0.14f, 0.21f, 0.44f), new Vector3(0f, BallRadius * 0.96f, 0f), 32f);
            RenderToPng(cam, 1024, 1024, Path.Combine(outDir, "urp_ball_dry.png"));
            Log("Saved urp_ball_dry.png (1024x1024)");

            // Shot 2: Macro close-up directly onto Panel #0 recessed rubber inflation valve socket, pressure ring,
            // thermal seam groove intersection, and 0.5 mm micro-dimple PU grain (1024x1024)!
            ballGo.transform.rotation = Quaternion.Euler(-4f, 4f, 0f);
            SetCam(cam, new Vector3(0.032f, BallRadius + 0.024f, 0.255f), new Vector3(0.004f, BallRadius + 0.002f, 0.095f), 28f);
            RenderToPng(cam, 1024, 1024, Path.Combine(outDir, "urp_ball_macro.png"));
            Log("Saved urp_ball_macro.png (1024x1024)");

            // Shot 3: Wet rain match ball — exact runtime parity loading shipped MatchBall_WetDropletsNormal.png!
            var wetMat = new Material(dryMat);
            wetMat.SetColor("_BaseColor", new Color(0.88f, 0.90f, 0.93f, 1f));
            wetMat.SetFloat("_ClearCoatMask", 0.96f);
            wetMat.SetFloat("_ClearCoatSmoothness", 0.98f);
            var wetDetail = Resources.Load<Texture2D>("Art/Ball/MatchBall_WetDropletsNormal");
            if (wetDetail == null)
                throw new InvalidOperationException("Missing shipped Resources/Art/Ball/MatchBall_WetDropletsNormal.png");
            wetMat.SetTexture("_DetailNormalMap", wetDetail);
            wetMat.SetTextureScale("_DetailAlbedoMap", new Vector2(8f, 8f));
            wetMat.SetTextureScale("_DetailNormalMap", new Vector2(8f, 8f));
            wetMat.SetFloat("_DetailNormalMapScale", 0.32f);
            foreach (var r in ballGo.GetComponentsInChildren<Renderer>(true)) r.sharedMaterial = wetMat;

            ballGo.transform.rotation = Quaternion.Euler(14f, -26f, 8f);
            SetCam(cam, new Vector3(0.14f, 0.21f, 0.44f), new Vector3(0f, BallRadius * 0.96f, 0f), 32f);
            RenderToPng(cam, 1024, 1024, Path.Combine(outDir, "urp_ball_wet.png"));
            Log("Saved urp_ball_wet.png (1024x1024)");

            // Restore dry material for broadcast & spin sequence
            foreach (var r in ballGo.GetComponentsInChildren<Renderer>(true)) r.sharedMaterial = dryMat;

            // Shot 4: Full 1920x1080 Broadcast Pitch View (ball on sunlit stadium turf at realistic telecast framing)
            ballGo.transform.position = new Vector3(0f, BallRadius, 0f);
            ballGo.transform.rotation = Quaternion.Euler(18f, 35f, -12f);
            SetCam(cam, new Vector3(0.0f, 1.85f, 4.20f), new Vector3(0f, 0.14f, 0f), 34f);
            RenderToPng(cam, 1920, 1080, Path.Combine(outDir, "urp_ball_broadcast.png"));
            Log("Saved urp_ball_broadcast.png (1920x1080)");

            // Shot 5: 6-frame temporally motion-blurred in-flight spin sequence (10 rev/s = 60 deg/frame at 60 fps,
            // 32 linear-space subframes across a 14 deg shutter = 0.44 deg/slice -> buttery continuous blur, zero ghosting!)
            ballGo.transform.position = new Vector3(0f, 1.15f, 0f);
            SetCam(cam, new Vector3(0.0f, 1.18f, 0.52f), new Vector3(0f, 1.15f, 0f), 34f);
            Vector3 spinAxis = new Vector3(0.25f, 1.0f, 0.12f).normalized;
            const float degPerFrame = 60f;      // 10 rev/s at 60 fps
            const float shutterDeg = 14f;       // ~1/250 s broadcast sports shutter exposure
            const int subSamples = 32;          // 0.44 deg/slice in linear light -> continuous streak, zero strobing!
            for (int f = 0; f < 6; f++)
            {
                float baseDeg = f * degPerFrame;
                RenderMotionBlurredSpinFrame(cam, ballGo.transform, spinAxis, baseDeg, shutterDeg, subSamples,
                    512, 512, Path.Combine(outDir, $"urp_spin_{f:D2}.png"));
            }
            Log("Saved urp_spin_00..05.png (512x512, 32-subframe linear-space temporal shutter motion blur @ 10 rev/s)");
            Log("CAPTURE_COMPLETE=OK");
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

        private static void RenderMotionBlurredSpinFrame(Camera cam, Transform ballTx, Vector3 spinAxis,
            float baseDeg, float shutterDeg, int subSamples, int w, int h, string path)
        {
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            rt.antiAliasing = 1;
            rt.Create();
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            float[] accR = new float[w * h];
            float[] accG = new float[w * h];
            float[] accB = new float[w * h];

            // Precompute sRGB -> linear LUT for physically accurate linear-space shutter accumulation!
            float[] srgbToLin = new float[256];
            for (int i = 0; i < 256; i++) srgbToLin[i] = Mathf.GammaToLinearSpace(i / 255f);

            cam.targetTexture = rt;
            for (int s = 0; s < subSamples; s++)
            {
                float frac = (s + 0.5f) / subSamples - 0.5f;
                float ang = baseDeg + frac * shutterDeg;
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
                new Vector3( 0.18f, 0.84f,  0.51f).normalized, // overhead stadium canopy ribbon light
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
                            // Crisp late-afternoon stadium sky gradient + bright horizon haze
                            float t = Mathf.Clamp01((d.y - 0.05f) / 0.85f);
                            c = Color.Lerp(new Color(0.68f, 0.78f, 0.90f), new Color(0.22f, 0.44f, 0.78f), t);
                            // Stadium roof truss silhouette band near low elevation (y = 0.05..0.22)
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
                            // Stadium lower tier / advertising horizon
                            float t = (d.y + 0.05f) / 0.10f;
                            c = Color.Lerp(new Color(0.16f, 0.30f, 0.13f), new Color(0.24f, 0.28f, 0.34f), t);
                        }
                        else
                        {
                            // Rich green turf bounce hemisphere
                            float t = Mathf.Clamp01((-d.y - 0.05f) / 0.85f);
                            c = Color.Lerp(new Color(0.17f, 0.34f, 0.14f), new Color(0.10f, 0.22f, 0.08f), t);
                        }

                        // Bright HDR stadium floodlight towers (create crisp wet ClearCoat specular reflections!)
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

        private static Material BuildGrassTurfMaterial()
        {
            // Seamless calibrated stadium ryegrass (zero lime plastic sheen, zero center-frame stripe seam!)
            const int N = 512;
            var alb = new Texture2D(N, N, TextureFormat.RGB24, true);
            var nrm = new Texture2D(N, N, TextureFormat.RGB24, true, linear: true);
            var aCols = new Color32[N * N];
            var nCols = new Color32[N * N];
            var hField = new float[N * N];
            for (int y = 0; y < N; y++)
            {
                float v = y / (float)N;
                for (int x = 0; x < N; x++)
                {
                    float u = x / (float)N;
                    // Smooth cosine mow bands (periodic across [0,1], phase-shifted off center x=0.5!)
                    float stripe = 0.94f + 0.06f * Mathf.Cos((u + 0.17f) * Mathf.PI * 2f);
                    // Periodic multi-frequency fine grass blade grain (using sin/cos torus coords so zero tile seam!)
                    float angU = u * Mathf.PI * 2f;
                    float angV = v * Mathf.PI * 2f;
                    float p1 = Mathf.PerlinNoise(Mathf.Cos(angU) * 3.5f + 10f, Mathf.Sin(angU) * 3.5f + Mathf.Cos(angV) * 3.5f + 10f);
                    float p2 = Mathf.PerlinNoise(Mathf.Cos(angU * 4f) * 5.0f + 30f, Mathf.Sin(angV * 4f) * 5.0f + 30f);
                    float fine = ((x * 73856093 ^ y * 19349663) & 255) / 255f;
                    float blade = 0.45f * p1 + 0.35f * p2 + 0.20f * fine;
                    hField[y * N + x] = blade;

                    // Authentic deep Premier League manicured ryegrass (sRGB ~26, 62, 19 to 44, 88, 28)
                    float r = (0.095f + 0.065f * blade) * stripe;
                    float g = (0.225f + 0.105f * blade) * stripe;
                    float b = (0.068f + 0.040f * blade) * stripe;
                    aCols[y * N + x] = new Color32((byte)(Mathf.Clamp01(r) * 255), (byte)(Mathf.Clamp01(g) * 255), (byte)(Mathf.Clamp01(b) * 255), 255);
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
                    float gx = (hField[y * N + xp] - hField[y * N + xm]) * 1.1f;
                    float gy = -(hField[yp * N + x] - hField[ym * N + x]) * 1.1f;
                    Vector3 n = new Vector3(-gx, -gy, 1f).normalized;
                    nCols[y * N + x] = new Color32((byte)((n.x * 0.5f + 0.5f) * 255), (byte)((n.y * 0.5f + 0.5f) * 255), (byte)((n.z * 0.5f + 0.5f) * 255), 255);
                }
            }
            alb.SetPixels32(aCols); alb.Apply(true);
            nrm.SetPixels32(nCols); nrm.Apply(true);
            alb.wrapMode = nrm.wrapMode = TextureWrapMode.Repeat;

            var mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            mat.SetTexture("_BaseMap", alb);
            mat.SetTextureScale("_BaseMap", new Vector2(14f, 14f));
            mat.SetTexture("_BumpMap", nrm);
            mat.SetTextureScale("_BumpMap", new Vector2(14f, 14f));
            mat.SetFloat("_BumpScale", 0.28f);
            mat.SetFloat("_Smoothness", 0.08f);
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
