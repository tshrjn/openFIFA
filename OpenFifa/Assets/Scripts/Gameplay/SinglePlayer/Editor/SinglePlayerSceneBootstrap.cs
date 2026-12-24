using System;
using System.IO;
using System.Linq;
using OpenFifa.Core;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace OpenFifa.Gameplay.SinglePlayer.Editor
{
    /// <summary>
    /// Creates Assets/Scenes/SinglePlayerMatch.unity and puts it into builds without editing the committed
    /// EditorBuildSettings asset: the build wrappers prepend the scene for the duration of one build and restore the list.
    /// Batch: -executeMethod OpenFifa.Gameplay.SinglePlayer.Editor.SinglePlayerSceneBootstrap.CreateSceneBatch
    ///        -executeMethod OpenFifa.Gameplay.SinglePlayer.Editor.SinglePlayerSceneBootstrap.BuildLinuxCapture [-spBuildOut path]
    /// </summary>
    public static class SinglePlayerSceneBootstrap
    {
        public const string ScenePath = "Assets/Scenes/SinglePlayerMatch.unity";
        public const string AthleteModelPath = "Assets/Art/Characters/Athlete/Athlete.fbx";
        public const string MannequinModelPath = "Assets/Animations/Quaternius/UAL2/UAL2_Standard.fbx";

        /// <summary>
        /// Player model baked into the scene: the Blender athlete body (tools/blender/athlete_body.py), or the
        /// Quaternius mannequin with OPENFIFA_PLAYER_MODEL=mannequin (A/B renders). Any other value is an asset path.
        /// </summary>
        public static string ModelPath
        {
            get
            {
                string v = Environment.GetEnvironmentVariable("OPENFIFA_PLAYER_MODEL");
                if (string.IsNullOrEmpty(v) || v == "athlete") return AthleteModelPath;
                if (v == "mannequin") return MannequinModelPath;
                return v;
            }
        }
        public const string ControllerPath = "Assets/Animations/Controllers/Footballer.controller";
        public const string DefaultLinuxOut = "build/LinuxCapture/OpenFootball.x86_64";
        public const string RendererDataPath = "Assets/Settings/URPRendererData.asset";
        public const string VolumeProfilePath = "Assets/Settings/SinglePlayerVolumeProfile.asset";
        public const string PostProcessDataPath = "Packages/com.unity.render-pipelines.universal/Runtime/Data/PostProcessData.asset";

        [MenuItem("OpenFootball/Scenes/Create Single Player Match")]
        public static void CreateSceneMenu()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            CreateScene();
        }

        public static void CreateSceneBatch()
        {
            try
            {
                CreateScene();
                EditorApplication.Exit(0);
            }
            catch (Exception e)
            {
                Debug.LogError("[OpenFootball] scene creation failed: " + e);
                EditorApplication.Exit(1);
            }
        }

        /// <summary>Re-imports Athlete.fbx, rebuilds animations/controller, ensures shader keeps, and saves SinglePlayerMatch.unity.</summary>
        public static void RebuildAllAssetsBatch()
        {
            int code = 1;
            try
            {
                EnsureShaderKeepMaterials();
                AssetDatabase.ImportAsset(AthleteModelPath, ImportAssetOptions.ForceUpdate);
                OpenFifa.Editor.FootballAnimationBuilder.BuildAll();
                AssetDatabase.Refresh();
                CreateScene();
                Debug.Log(OpenFifa.Editor.AthleteImportReport.Report(AthleteModelPath));
                var athlete = AssetDatabase.LoadAssetAtPath<GameObject>(AthleteModelPath);
                if (athlete != null)
                {
                    foreach (var smr in athlete.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    {
                        var m = smr.sharedMesh;
                        if (m != null)
                            Debug.Log($"[AthleteImport] {smr.name}: blendShapes={m.blendShapeCount}, tris={m.triangles.Length / 3}, verts={m.vertexCount}");
                    }
                }
                AssetDatabase.SaveAssets();
                code = 0;
            }
            catch (Exception e)
            {
                Debug.LogError("[OpenFootball] asset rebuild failed: " + e);
            }
            EditorApplication.Exit(code);
        }

        /// <summary>Builds the scene from scratch (idempotent) and saves it. Returns the scene path.</summary>
        public static string CreateScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var camGo = new GameObject("Broadcast Camera");
            camGo.tag = "MainCamera";
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = BroadcastRig.EaTeleFov;
            var camData = camGo.AddComponent<UniversalAdditionalCameraData>();
            camData.renderPostProcessing = true;
            camGo.AddComponent<AudioListener>();
            camGo.AddComponent<SinglePlayerCamera>();

            var sun = new GameObject("Sun").AddComponent<Light>();
            sun.type = LightType.Directional;
            BroadcastLighting.ConfigureSun(sun, StadiumTimeOfDay.Daylight, 1f, 1f, rotateSun: true);

            EnsureRendererSetup();
            EnsureShaderKeepMaterials();
            var volumeGo = new GameObject("Global Volume");
            var volume = volumeGo.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 0f;
            volume.sharedProfile = EnsureVolumeProfile();

            OpenFifa.Gameplay.SinglePlayer.UI.EaFcTheme.EnsureEventSystem();

            var root = new GameObject("SinglePlayerMatch");
            var controller = root.AddComponent<SinglePlayerMatchController>();
            root.AddComponent<SinglePlayerHud>();
            root.AddComponent<SinglePlayerHudCanvas>();
            root.AddComponent<OpenFifa.Gameplay.SinglePlayer.UI.EaFcUiDirector>();
            root.AddComponent<SinglePlayerCapture>();

            // Use the mannequin only when the animator controller exists; otherwise the capsules read better than a T-pose.
            var anim = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(ControllerPath);
            if (anim == null) anim = TryBuildAnimator();
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
            if (anim != null && model != null)
            {
                controller.PlayerModelPrefab = model;
                controller.AnimatorController = anim;
            }
            Debug.Log($"[OpenFootball] single player scene: model {(controller.PlayerModelPrefab != null ? ModelPath : "capsules")}, " +
                      $"animator {(anim != null ? ControllerPath : "none")}");

            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets();
            return ScenePath;
        }

        /// <summary>
        /// Renderer: assigns URP's PostProcessData (it was empty, so Volume effects such as tonemapping never ran) and
        /// adds Screen Space Ambient Occlusion once. Idempotent; saves the renderer asset.
        /// </summary>
        public static void EnsureRendererSetup()
        {
            var rd = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(RendererDataPath);
            if (rd == null)
            {
                Debug.LogWarning("[OpenFootball] renderer data not found at " + RendererDataPath);
                return;
            }
            bool dirty = false;
            if (rd.postProcessData == null)
            {
                rd.postProcessData = AssetDatabase.LoadAssetAtPath<PostProcessData>(PostProcessDataPath);
                dirty = rd.postProcessData != null;
            }
            if (!rd.rendererFeatures.Any(f => f is ScreenSpaceAmbientOcclusion))
            {
                var ssao = ScriptableObject.CreateInstance<ScreenSpaceAmbientOcclusion>();
                ssao.name = "ScreenSpaceAmbientOcclusion";
                AssetDatabase.AddObjectToAsset(ssao, rd);
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(ssao, out _, out long localId);
                var so = new SerializedObject(rd);
                var features = so.FindProperty("m_RendererFeatures");
                var map = so.FindProperty("m_RendererFeatureMap");
                features.arraySize++;
                features.GetArrayElementAtIndex(features.arraySize - 1).objectReferenceValue = ssao;
                map.arraySize++;
                map.GetArrayElementAtIndex(map.arraySize - 1).longValue = localId;
                so.ApplyModifiedPropertiesWithoutUndo();
                dirty = true;
            }
            if (dirty)
            {
                EditorUtility.SetDirty(rd);
                AssetDatabase.SaveAssets();
                Debug.Log("[OpenFootball] renderer: post-process data " + (rd.postProcessData != null ? "set" : "missing") + ", SSAO on");
            }
        }

        /// <summary>
        /// Global volume profile for the match (created or topped up, idempotent): ACES tonemapping, a slight warm grade
        /// with a little less saturation, and mild bloom so the floodlight lamps and halos glow.
        /// </summary>
        public static VolumeProfile EnsureVolumeProfile()
        {
            var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeProfilePath);
            if (profile == null)
            {
                profile = ScriptableObject.CreateInstance<VolumeProfile>();
                AssetDatabase.CreateAsset(profile, VolumeProfilePath);
            }
            bool changed = false;
            var tone = profile.Has<Tonemapping>() ? GetComponentFromProfile<Tonemapping>(profile) : AddComponent<Tonemapping>(profile);
            if (tone.mode.value != TonemappingMode.ACES || !tone.mode.overrideState) { tone.mode.Override(TonemappingMode.ACES); changed = true; }

            bool addedColour = !profile.Has<ColorAdjustments>();
            var colour = addedColour ? AddComponent<ColorAdjustments>(profile) : GetComponentFromProfile<ColorAdjustments>(profile);
            if (addedColour || !Mathf.Approximately(colour.saturation.value, 8f) || !Mathf.Approximately(colour.contrast.value, 15f))
            {
                colour.postExposure.Override(0.08f);
                colour.contrast.Override(15f);
                colour.saturation.Override(8f);
                changed = true;
            }

            bool addedWb = !profile.Has<WhiteBalance>();
            var wb = addedWb ? AddComponent<WhiteBalance>(profile) : GetComponentFromProfile<WhiteBalance>(profile);
            if (addedWb || !Mathf.Approximately(wb.temperature.value, 8f))
            {
                wb.temperature.Override(8f);
                changed = true;
            }

            if (!profile.Has<LiftGammaGain>())
            {
                var lgg = AddComponent<LiftGammaGain>(profile);
                lgg.lift.Override(new Vector4(1f, 0.995f, 0.98f, 0.02f));
                lgg.gain.Override(new Vector4(1f, 0.995f, 0.985f, 0f));
                changed = true;
            }

            bool addedVig = !profile.Has<Vignette>();
            var vig = addedVig ? AddComponent<Vignette>(profile) : GetComponentFromProfile<Vignette>(profile);
            if (addedVig || !Mathf.Approximately(vig.intensity.value, 0.13f))
            {
                vig.intensity.Override(0.13f);
                vig.smoothness.Override(0.45f);
                changed = true;
            }

            bool addedBloom = !profile.Has<Bloom>();
            var bloom = addedBloom ? AddComponent<Bloom>(profile) : GetComponentFromProfile<Bloom>(profile);
            if (addedBloom || !Mathf.Approximately(bloom.intensity.value, 0.40f))
            {
                bloom.threshold.Override(1.05f);
                bloom.intensity.Override(0.40f);
                bloom.scatter.Override(0.62f);
                changed = true;
            }
            if (changed)
            {
                EditorUtility.SetDirty(profile);
                AssetDatabase.SaveAssets();
            }
            return profile;
        }

        private static T GetComponentFromProfile<T>(VolumeProfile profile) where T : VolumeComponent
            => profile.TryGet<T>(out var comp) ? comp : AddComponent<T>(profile);

        private static T AddComponent<T>(VolumeProfile profile) where T : VolumeComponent
        {
            var c = profile.Add<T>(true);
            c.name = typeof(T).Name;
            AssetDatabase.AddObjectToAsset(c, profile);
            return c;
        }

        public const string ShaderKeepFolder = "Assets/Resources/OpenFootball/ShaderKeep";

        /// <summary>
        /// Player builds only ship shaders (and keyword variants) that some included asset uses. The stadium's LED
        /// boards, lamps and halos use URP/Unlit created at runtime, so keep materials under Resources (always in
        /// the build): opaque Unlit, transparent additive Unlit and alpha-blended Particles/Unlit (rain, snow). Idempotent; no ProjectSettings edits.
        /// </summary>
        public static void EnsureShaderKeepMaterials()
        {
            var unlit = Shader.Find("Universal Render Pipeline/Unlit");
            if (unlit == null) return;
            Directory.CreateDirectory(ShaderKeepFolder);
            string opaquePath = ShaderKeepFolder + "/KeepUnlitOpaque.mat", addPath = ShaderKeepFolder + "/KeepUnlitAdditive.mat";
            if (AssetDatabase.LoadAssetAtPath<Material>(opaquePath) == null)
                AssetDatabase.CreateAsset(new Material(unlit) { name = "KeepUnlitOpaque" }, opaquePath);
            if (AssetDatabase.LoadAssetAtPath<Material>(addPath) == null)
            {
                var m = new Material(unlit) { name = "KeepUnlitAdditive" };
                m.SetFloat("_Surface", 1f);
                m.SetFloat("_Blend", 2f);
                m.SetFloat("_SrcBlend", (float)BlendMode.One);
                m.SetFloat("_DstBlend", (float)BlendMode.One);
                m.SetFloat("_ZWrite", 0f);
                m.SetFloat("_Cull", (float)CullMode.Off);
                m.SetOverrideTag("RenderType", "Transparent");
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.renderQueue = (int)RenderQueue.Transparent;
                AssetDatabase.CreateAsset(m, addPath);
            }
            // Rain/snow: URP Particles/Unlit, alpha blended (SinglePlayerMatchController clones it at runtime).
            string particlesPath = ShaderKeepFolder + "/KeepParticlesUnlit.mat";
            var particles = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if (particles != null && AssetDatabase.LoadAssetAtPath<Material>(particlesPath) == null)
            {
                var m = new Material(particles) { name = "KeepParticlesUnlit" };
                m.SetFloat("_Surface", 1f);
                m.SetFloat("_Blend", 0f);
                m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                m.SetFloat("_ZWrite", 0f);
                m.SetOverrideTag("RenderType", "Transparent");
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.renderQueue = (int)RenderQueue.Transparent;
                AssetDatabase.CreateAsset(m, particlesPath);
            }
            EnsureHeroPropShaderKeep();
            EnsureSimpleShaderKeep("OpenFifa/Eye", ShaderKeepFolder + "/KeepEye.mat", "KeepEye");
            EnsureSimpleShaderKeep("OpenFifa/Hair", ShaderKeepFolder + "/KeepHair.mat", "KeepHair");
            EnsureSimpleShaderKeep("OpenFifa/SkyDome", ShaderKeepFolder + "/KeepSkyDome.mat", "KeepSkyDome");
            EnsureSimpleShaderKeep("OpenFifa/Turf", ShaderKeepFolder + "/KeepTurfCustom.mat", "KeepTurfCustom");
            AssetDatabase.SaveAssets();
        }

        /// <summary>
        /// URP/Lit templates for HyperrealAssetBinder's stadium hero props (goal frame, dugout, broadcast camera):
        /// opaque PBR (_NORMALMAP, _METALLICSPECGLOSSMAP, _OCCLUSIONMAP) and the transparent dugout polycarbonate.
        /// </summary>
        private static void EnsureHeroPropShaderKeep()
        {
            var lit = Shader.Find("Universal Render Pipeline/Lit");
            if (lit == null) return;
            string opaquePath = ShaderKeepFolder + "/KeepHeroPropLit.mat";
            if (AssetDatabase.LoadAssetAtPath<Material>(opaquePath) == null)
            {
                var m = new Material(lit) { name = "KeepHeroPropLit" };
                m.EnableKeyword("_NORMALMAP");
                m.EnableKeyword("_METALLICSPECGLOSSMAP");
                m.EnableKeyword("_OCCLUSIONMAP");
                AssetDatabase.CreateAsset(m, opaquePath);
            }
            string transparentPath = ShaderKeepFolder + "/KeepHeroPropLitTransparent.mat";
            if (AssetDatabase.LoadAssetAtPath<Material>(transparentPath) == null)
            {
                var m = new Material(lit) { name = "KeepHeroPropLitTransparent" };
                m.SetFloat("_Surface", 1f);
                m.SetFloat("_Blend", 0f);
                m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                m.SetFloat("_ZWrite", 0f);
                m.SetFloat("_Cull", (float)CullMode.Off);
                m.SetOverrideTag("RenderType", "Transparent");
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.renderQueue = (int)RenderQueue.Transparent;
                AssetDatabase.CreateAsset(m, transparentPath);
            }
        }

        private static void EnsureSimpleShaderKeep(string shaderName, string assetPath, string matName)
        {
            if (AssetDatabase.LoadAssetAtPath<Material>(assetPath) != null) return;
            var s = Shader.Find(shaderName);
            if (s == null)
            {
                Debug.LogWarning("[OpenFootball] custom shader missing for Keep material: " + shaderName);
                return;
            }
            AssetDatabase.CreateAsset(new Material(s) { name = matName }, assetPath);
        }

        private static RuntimeAnimatorController TryBuildAnimator()
        {
            try
            {
                if (AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath) == null) return null;
                OpenFifa.Editor.FootballAnimationBuilder.BuildAll();
                AssetDatabase.Refresh();
                return AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(ControllerPath);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[OpenFootball] animator build skipped: " + e.Message);
                return null;
            }
        }

        /// <summary>Linux player with only the single-player scene (review captures under Xvfb).</summary>
        public static void BuildLinuxCapture()
        {
            int code = 1;
            try
            {
                CreateScene();
                string outPath = ArgValue("-spBuildOut") ?? DefaultLinuxOut;
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath)));
                // The project defaults to IL2CPP (iOS); the Linux editor here only ships Mono for standalone.
                var standalone = UnityEditor.Build.NamedBuildTarget.Standalone;
                var backend = PlayerSettings.GetScriptingBackend(standalone);
                BuildReport report;
                try
                {
                    PlayerSettings.SetScriptingBackend(standalone, ScriptingImplementation.Mono2x);
                    report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                    {
                        scenes = new[] { ScenePath },
                        locationPathName = outPath,
                        target = BuildTarget.StandaloneLinux64,
                        options = BuildOptions.None,
                    });
                }
                finally
                {
                    PlayerSettings.SetScriptingBackend(standalone, backend);
                }
                Debug.Log($"[OpenFootball] Linux capture build: {report.summary.result}, {report.summary.totalErrors} errors -> {outPath}");
                code = report.summary.result == BuildResult.Succeeded ? 0 : 1;
            }
            catch (Exception e)
            {
                Debug.LogError("[OpenFootball] Linux capture build failed: " + e);
            }
            EditorApplication.Exit(code);
        }

        [MenuItem("OpenFootball/Build/iOS with Single Player")]
        public static void BuildIOSWithSinglePlayer() => WithSinglePlayerScene(OpenFifa.Editor.BuildScript.BuildIOS);

        [MenuItem("OpenFootball/Build/macOS Dev with Single Player")]
        public static void BuildMacOSDevWithSinglePlayer() => WithSinglePlayerScene(OpenFifa.Editor.BuildScript.BuildMacOSDev);

        /// <summary>For the iOS export pipeline: -executeMethod ...SinglePlayerSceneBootstrap.ExportIOSWithSinglePlayer.</summary>
        public static void ExportIOSWithSinglePlayer() => WithSinglePlayerScene(OpenFifa.Editor.IosBuild.ExportFromCommandLine);

        /// <summary>
        /// Creates the scene, makes it the first build scene (LocalMultiplayerMatch second) for one build, then restores
        /// the original list.
        /// </summary>
        public static void WithSinglePlayerScene(Action build)
        {
            var original = EditorBuildSettings.scenes;
            try
            {
                CreateScene();
                // SinglePlayerMatch first, LocalMultiplayerMatch second, then the rest (BuildSceneOrder); disabled
                // entries are dropped for the build and come back with the original list.
                EditorBuildSettings.scenes = BuildSceneOrder.For(
                        original.Where(s => s.enabled).Select(s => s.path), p => File.Exists(p))
                    .Select(p => new EditorBuildSettingsScene(p, true)).ToArray();
                build();
            }
            finally
            {
                EditorBuildSettings.scenes = original;
            }
        }

        private static string ArgValue(string name)
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == name) return args[i + 1];
            return null;
        }
    }
}
