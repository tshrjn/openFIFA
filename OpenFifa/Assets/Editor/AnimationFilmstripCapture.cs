using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenFifa.Core;
using OpenFifa.Gameplay;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.Rendering;

namespace OpenFifa.Editor
{
    /// <summary>
    /// Fast batchmode visual filmstrip renderer for every clip in Animations/Generated (the polished Quaternius
    /// clips and all generated football clips), as committed.
    /// Evaluates every Humanoid clip through Unity's real PlayableGraph (identical to PlayMode Animator) and
    /// renders a crisp 7-frame dual-angle (Top: 3/4 Front, Bottom: Side Profile) PNG filmstrip on the real
    /// dressed Athlete.fbx (3D NeDO jersey/shorts/hair/face) over a 0.5m pitch reference grid with a football
    /// placed at the clip's exact ActionClipProfile.ContactOffset.
    ///
    /// Usage:
    ///   OPENFIFA_ANIM_OUT=/abs/out/dir xvfb-run -a -s "-screen 0 1280x720x24" "$UNITY" -batchmode -quit \
    ///     -projectPath OpenFifa -executeMethod OpenFifa.Editor.AnimationFilmstripCapture.CaptureAll
    /// Set OPENFIFA_ANIM_REBUILD=1 to run FootballAnimationBuilder.BuildAll first. That rewrites every generated clip
    /// and recreates Footballer.controller in the working tree.
    /// </summary>
    public static class AnimationFilmstripCapture
    {
        private const int CellW = 240;
        private const int CellH = 300;
        private const int Frames = 7;

        public static void CaptureAll()
        {
            int code = 0;
            try { RunCapture(); }
            catch (Exception e) { Debug.LogException(e); code = 1; }
            if (Application.isBatchMode) EditorApplication.Exit(code);
        }

        private struct ClipEntry
        {
            public string Key;
            public string Source;
            public AnimationClip Clip;
            public AnimActionKind Kind;
            public bool Reverse;
        }

        private static void RunCapture()
        {
            string outDir = Environment.GetEnvironmentVariable("OPENFIFA_ANIM_OUT");
            if (string.IsNullOrEmpty(outDir))
                outDir = Path.Combine(Path.GetTempPath(), "openfifa-anim-filmstrips");
            Directory.CreateDirectory(outDir);

            if (Environment.GetEnvironmentVariable("OPENFIFA_ANIM_REBUILD") == "1")
                FootballAnimationBuilder.BuildAll();

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Pitch ground plane + 0.5m white reference grid lines so foot-grounding & stride distance are unmistakable!
            var lit = Shader.Find("Universal Render Pipeline/Lit");
            Material MakeMat(Color c, float sm = 0.12f)
            {
                var m = new Material(lit);
                m.SetColor("_BaseColor", c);
                m.SetFloat("_Smoothness", sm);
                return m;
            }
            var grass = GameObject.CreatePrimitive(PrimitiveType.Plane);
            grass.transform.position = Vector3.zero;
            grass.transform.localScale = new Vector3(4f, 1f, 4f);
            grass.GetComponent<Renderer>().sharedMaterial = MakeMat(new Color(0.18f, 0.42f, 0.16f));

            var lineMat = MakeMat(new Color(0.92f, 0.94f, 0.92f), 0.05f);
            for (int i = -4; i <= 4; i++)
            {
                float d = i * 0.5f;
                var lx = GameObject.CreatePrimitive(PrimitiveType.Cube);
                lx.transform.position = new Vector3(0f, 0.002f, d);
                lx.transform.localScale = new Vector3(4.5f, 0.004f, i == 0 ? 0.025f : 0.010f);
                lx.GetComponent<Renderer>().sharedMaterial = lineMat;
                var lz = GameObject.CreatePrimitive(PrimitiveType.Cube);
                lz.transform.position = new Vector3(d, 0.002f, 0f);
                lz.transform.localScale = new Vector3(i == 0 ? 0.025f : 0.010f, 0.004f, 4.5f);
                lz.GetComponent<Renderer>().sharedMaterial = lineMat;
            }

            // Football sphere (radius 0.11m) positioned at action ContactOffset during action clips
            var ball = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            ball.name = "ContactBall";
            ball.transform.localScale = Vector3.one * 0.22f;
            ball.GetComponent<Renderer>().sharedMaterial = MakeMat(new Color(0.95f, 0.95f, 0.93f), 0.35f);

            // Clean studio-stadium 3-point lighting so hip/thigh/knee/foot anatomy reads with maximum clarity!
            var sun = new GameObject("KeySun").AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 1.40f;
            sun.color = new Color(1.0f, 0.97f, 0.92f);
            sun.shadows = LightShadows.Soft;
            sun.transform.rotation = Quaternion.Euler(40f, -35f, 0f);

            var rim = new GameObject("RimLight").AddComponent<Light>();
            rim.type = LightType.Directional;
            rim.intensity = 0.60f;
            rim.color = new Color(0.75f, 0.86f, 1.0f);
            rim.shadows = LightShadows.None;
            rim.transform.rotation = Quaternion.Euler(28f, 155f, 0f);

            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.50f, 0.56f, 0.66f);
            RenderSettings.ambientEquatorColor = new Color(0.38f, 0.40f, 0.44f);
            RenderSettings.ambientGroundColor = new Color(0.22f, 0.28f, 0.20f);

            // Instantiate Athlete.fbx and keep ONLY Athlete_LOD0 active
            var athleteAsset = AssetDatabase.LoadAssetAtPath<GameObject>(QuaterniusImportPostprocessor.AthleteRoot + "Athlete.fbx");
            if (athleteAsset == null) throw new Exception("Athlete.fbx not found at " + QuaterniusImportPostprocessor.AthleteRoot);
            var player = UnityEngine.Object.Instantiate(athleteAsset, Vector3.zero, Quaternion.identity);
            player.name = "AnimReviewAthlete";

            SkinnedMeshRenderer lod0Smr = null;
            foreach (var smr in player.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                bool isLod0 = smr.name.IndexOf("LOD0", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isLod0 && lod0Smr == null)
                {
                    lod0Smr = smr;
                    smr.updateWhenOffscreen = true;
                    smr.forceMatrixRecalculationPerRender = true;
                }
                else
                {
                    smr.gameObject.SetActive(false);
                }
            }
            if (lod0Smr == null) throw new Exception("Athlete_LOD0 SkinnedMeshRenderer not found!");

            var lodGroup = player.GetComponentInChildren<LODGroup>();
            if (lodGroup != null) lodGroup.enabled = false;

            // Dress with rich Arsenal home kit (bright red jersey, crisp white shorts, red socks) using OpenFifaKitBody.mat
            // so hip/shorts/thigh silhouette & deformation contrast unmistakably against green pitch!
            var bodyMatTemplate = Resources.Load<Material>("Kits/OpenFifaKitBody");
            var kitMat = bodyMatTemplate != null ? new Material(bodyMatTemplate) : new Material(lod0Smr.sharedMaterial);
            kitMat.SetFloat(KitShaderIds.MappingMode, 2f);
            kitMat.SetFloat(KitShaderIds.HasGarmentMesh, 1f);
            kitMat.SetColor(KitShaderIds.PrimaryColor, new Color(0.78f, 0.10f, 0.14f));
            kitMat.SetColor(KitShaderIds.SecondaryColor, new Color(0.96f, 0.96f, 0.97f));
            kitMat.SetColor(KitShaderIds.TertiaryColor, new Color(0.96f, 0.96f, 0.97f));
            kitMat.SetColor(KitShaderIds.ShortsColor, new Color(0.95f, 0.95f, 0.96f));
            kitMat.SetColor(KitShaderIds.SocksColor, new Color(0.78f, 0.10f, 0.14f));
            kitMat.SetColor(KitShaderIds.SkinColor, new Color(0.68f, 0.49f, 0.36f));
            kitMat.SetColor(KitShaderIds.BootColor, new Color(0.08f, 0.08f, 0.10f));
            kitMat.SetColor(KitShaderIds.BootAccentColor, new Color(0.95f, 0.85f, 0.15f));
            kitMat.SetColor(KitShaderIds.HairColor, new Color(0.07f, 0.05f, 0.04f));
            kitMat.SetVector(KitShaderIds.HeadStyle, new Vector4(2f, 1f, 0f, 0.25f));
            var clothNormal = Resources.Load<Texture2D>("Cloth/AthleteCloth_Normal");
            var clothAO = Resources.Load<Texture2D>("Cloth/AthleteCloth_AO");
            var clothKnit = Resources.Load<Texture2D>("Cloth/AthleteCloth_KnitTile");
            if (clothNormal != null) { kitMat.SetTexture(KitShaderIds.ClothNormalMap, clothNormal); kitMat.SetFloat(KitShaderIds.HasClothNormalMap, 1f); }
            if (clothAO != null) { kitMat.SetTexture(KitShaderIds.ClothAOMap, clothAO); kitMat.SetFloat(KitShaderIds.HasClothAOMap, 1f); }
            if (clothKnit != null) { kitMat.SetTexture(KitShaderIds.ClothKnitTile, clothKnit); kitMat.SetFloat(KitShaderIds.HasClothKnitTile, 1f); }
            var faceNrm = Resources.Load<Texture2D>("Face/AthleteFace_DetailNormal");
            var faceMask = Resources.Load<Texture2D>("Face/AthleteFace_DetailMask");
            var faceMicro = Resources.Load<Texture2D>("Face/AthleteFace_MicroTile");
            var faceIris = Resources.Load<Texture2D>("Face/AthleteFace_IrisAndBrow");
            if (faceNrm != null) { kitMat.SetTexture(KitShaderIds.FaceDetailNormal, faceNrm); kitMat.SetFloat(KitShaderIds.HasFaceDetailNormal, 1f); }
            if (faceMask != null) { kitMat.SetTexture(KitShaderIds.FaceDetailMask, faceMask); kitMat.SetFloat(KitShaderIds.HasFaceDetailMask, 1f); }
            if (faceMicro != null) { kitMat.SetTexture(KitShaderIds.FaceMicroTile, faceMicro); kitMat.SetFloat(KitShaderIds.HasFaceMicroTile, 1f); }
            if (faceIris != null) { kitMat.SetTexture(KitShaderIds.FaceIrisBrowTex, faceIris); kitMat.SetFloat(KitShaderIds.HasFaceIrisBrow, 1f); }
            lod0Smr.sharedMaterial = kitMat;

            // Deterministic EditMode-safe baked proxy renderer: BakeMesh(bakedMesh, true) reads the exact
            // current skeletal pose into world/local vertices so batchmode llvmpipe ALWAYS renders the real pose!
            var bakedMesh = new Mesh { name = "AnimFilmstripBakedPose" };
            var bakedGo = new GameObject("BakedAthletePose");
            var bakedMf = bakedGo.AddComponent<MeshFilter>();
            bakedMf.sharedMesh = bakedMesh;
            var bakedMr = bakedGo.AddComponent<MeshRenderer>();
            bakedMr.sharedMaterials = lod0Smr.sharedMaterials; // kit on slot 0, eyes on slot 1
            lod0Smr.enabled = true;
            lod0Smr.gameObject.layer = 31; // keep SMR active for BakeMesh, exclude from camera to prevent double-draw!

            HairCapBuilder.Attach(player, HairStyle.Short, new Color(0.07f, 0.05f, 0.04f));

            var animator = player.GetComponentInChildren<Animator>();
            if (animator == null) throw new Exception("Animator not found on Athlete.fbx!");
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.applyRootMotion = false;

            var cam = new GameObject("FilmstripCam").AddComponent<Camera>();
            cam.cullingMask = ~(1 << 31);
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.11f, 0.14f, 0.19f);
            cam.fieldOfView = 30f;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 100f;
            cam.allowHDR = false;
            var rt = new RenderTexture(CellW, CellH, 24, RenderTextureFormat.ARGB32);
            cam.targetTexture = rt;

            var entries = CollectAllClips();
            var manifest = new StringBuilder();
            manifest.AppendLine("[");

            var stripTex = new Texture2D(CellW * Frames, CellH * 2, TextureFormat.RGB24, false);
            var cellTex = new Texture2D(CellW, CellH, TextureFormat.RGB24, false);

            // Single warm-up render so shader/shadow/mipmap pipelines settle cleanly before Frame 0 of Clip 0!
            cam.transform.position = new Vector3(1.8f, 1.2f, 3.2f);
            cam.transform.LookAt(new Vector3(0f, 0.92f, 0f));
            cam.Render();

            for (int ei = 0; ei < entries.Count; ei++)
            {
                var e = entries[ei];
                if (e.Clip == null) continue;

                ActionClipProfile profile = e.Kind != AnimActionKind.None ? ActionClipLibrary.Default(e.Kind) : null;
                bool showBall = profile != null && (profile.ContactOffset.X != 0f || profile.ContactOffset.Y != 0f || profile.ContactOffset.Z != 0f);
                ball.SetActive(showBall);
                if (showBall)
                    ball.transform.position = new Vector3(profile.ContactOffset.X, profile.ContactOffset.Y, profile.ContactOffset.Z);

                float len = Mathf.Max(e.Clip.length, 0.05f);
                float[] times = BuildSampleTimes(len, profile != null ? profile.ContactTime : -1f);
                float minFootY = float.MaxValue, maxFootY = float.MinValue;
                float minBakedY = float.MaxValue, maxBakedY = float.MinValue;

                // Evaluate via real PlayableGraph (exact PlayMode Humanoid retargeting pipeline)
                var graph = PlayableGraph.Create($"Filmstrip_{e.Key}");
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var playableOutput = AnimationPlayableOutput.Create(graph, "AnimOut", animator);
                var clipPlayable = AnimationClipPlayable.Create(graph, e.Clip);
                clipPlayable.SetApplyFootIK(false);
                playableOutput.SetSourcePlayable(clipPlayable);

                for (int fi = 0; fi < Frames; fi++)
                {
                    float t = e.Reverse ? (len - times[fi]) : times[fi];
                    player.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                    clipPlayable.SetTime(Mathf.Clamp(t, 0f, len));
                    graph.Evaluate(0f);

                    // Bake deformed skin mesh at exact current bone transforms
                    lod0Smr.BakeMesh(bakedMesh, true);
                    bakedGo.transform.SetPositionAndRotation(lod0Smr.transform.position, lod0Smr.transform.rotation);
                    bakedGo.transform.localScale = Vector3.one;
                    bakedMesh.RecalculateBounds();
                    minBakedY = Mathf.Min(minBakedY, bakedMesh.bounds.min.y + bakedGo.transform.position.y);
                    maxBakedY = Mathf.Max(maxBakedY, bakedMesh.bounds.max.y + bakedGo.transform.position.y);

                    // Measure foot-to-ground height on real Athlete skeleton
                    Vector3 aim = new Vector3(0f, 0.92f, 0f);
                    if (animator.isHuman)
                    {
                        var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
                        var lf = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
                        var rf = animator.GetBoneTransform(HumanBodyBones.RightFoot);
                        if (hips != null) aim = new Vector3(hips.position.x, Mathf.Clamp(hips.position.y, 0.42f, 1.25f), hips.position.z);
                        if (lf != null && rf != null)
                        {
                            float fy = Mathf.Min(lf.position.y, rf.position.y);
                            minFootY = Mathf.Min(minFootY, fy);
                            maxFootY = Mathf.Max(maxFootY, fy);
                        }
                    }

                    // Top row (y = CellH..2*CellH): 3/4 Front Camera (shows hip/thigh alignment, torso rotation, arms, ball contact)
                    float dist = (e.Kind == AnimActionKind.GoalkeeperDive || e.Kind == AnimActionKind.Header || e.Kind == AnimActionKind.SlideTackle) ? 4.4f : 3.8f;
                    cam.transform.position = aim + new Vector3(dist * 0.46f, 0.30f, dist * 0.88f);
                    cam.transform.LookAt(aim);
                    RenderCell(cam, rt, cellTex, stripTex, fi * CellW, CellH);

                    // Bottom row (y = 0..CellH): Clean Side Profile Camera (shows spinal lean, knee bend, hip flexion, foot grounding!)
                    cam.transform.position = aim + new Vector3(dist * 0.98f, 0.16f, 0.12f);
                    cam.transform.LookAt(aim);
                    RenderCell(cam, rt, cellTex, stripTex, fi * CellW, 0);
                }

                graph.Destroy();

                stripTex.Apply(false);
                string fileName = $"anim_{e.Key}.png";
                File.WriteAllBytes(Path.Combine(outDir, fileName), stripTex.EncodeToPNG());

                manifest.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                    "  {{\"key\":\"{0}\",\"clip\":\"{1}\",\"source\":\"{2}\",\"length\":{3:F3},\"contactTime\":{4:F3},\"minFootBoneY\":{5:F3},\"maxFootBoneY\":{6:F3},\"minMeshY\":{7:F3},\"maxMeshY\":{8:F3},\"file\":\"{9}\"}}{10}\n",
                    e.Key, e.Clip.name, e.Source, len, profile != null ? profile.ContactTime : 0f,
                    minFootY < 100f ? minFootY : 0f, maxFootY > -100f ? maxFootY : 0f,
                    minBakedY < 100f ? minBakedY : 0f, maxBakedY > -100f ? maxBakedY : 0f,
                    fileName, ei + 1 < entries.Count ? "," : "");
            }

            manifest.AppendLine("]");
            File.WriteAllText(Path.Combine(outDir, "anim_manifest.json"), manifest.ToString());
            Debug.Log($"[AnimationFilmstripCapture] Captured {entries.Count} dual-angle filmstrips -> {outDir}");

            UnityEngine.Object.DestroyImmediate(bakedMesh);
            UnityEngine.Object.DestroyImmediate(kitMat);
            UnityEngine.Object.DestroyImmediate(stripTex);
            UnityEngine.Object.DestroyImmediate(cellTex);
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
        }

        private static float[] BuildSampleTimes(float len, float contactTime)
        {
            var t = new float[Frames];
            for (int i = 0; i < Frames; i++)
                t[i] = (i / (float)(Frames - 1)) * (len * 0.96f);
            if (contactTime > 0.01f && contactTime < len)
            {
                int best = 3;
                float bestDiff = float.MaxValue;
                for (int i = 1; i < Frames - 1; i++)
                {
                    float d = Mathf.Abs(t[i] - contactTime);
                    if (d < bestDiff) { bestDiff = d; best = i; }
                }
                t[best] = contactTime;
            }
            return t;
        }

        private static void RenderCell(Camera cam, RenderTexture rt, Texture2D cellTex, Texture2D stripTex, int dstX, int dstY)
        {
            cam.Render();
            RenderTexture.active = rt;
            cellTex.ReadPixels(new Rect(0, 0, CellW, CellH), 0, 0);
            cellTex.Apply(false);
            RenderTexture.active = null;
            stripTex.SetPixels(dstX, dstY, CellW, CellH, cellTex.GetPixels());
        }

        private static AnimationClip LoadLib(string fbxPath, string name) =>
            AssetDatabase.LoadAllAssetsAtPath(fbxPath)
                .OfType<AnimationClip>()
                .FirstOrDefault(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal) &&
                                     QuaterniusImportPostprocessor.StripPrefix(c.name) == name);

        private static AnimationClip LoadGen(string name) =>
            AssetDatabase.LoadAssetAtPath<AnimationClip>($"{FootballAnimationBuilder.GeneratedDir}/{name}.anim");

        private static AnimationClip LoadPolishedOrLib(string polishedName, string fbxPath, string rawName) =>
            LoadGen(polishedName) ?? LoadLib(fbxPath, rawName);

        private static List<ClipEntry> CollectAllClips()
        {
            const string u1 = FootballAnimationBuilder.Ual1Path;
            const string u2 = FootballAnimationBuilder.Ual2Path;
            var entries = new List<ClipEntry>
            {
                // --- Locomotion & Stances (9) ---
                new ClipEntry { Key = "01_Idle_Loop", Source = "Quaternius UAL1 CC0 (Polished)", Clip = LoadPolishedOrLib("Polished_Idle_Loop", u1, "Idle_Loop") },
                new ClipEntry { Key = "02_Idle_WeightShift", Source = "Procedural (FootballAnimationBuilder)", Clip = LoadGen("Gen_Idle_WeightShift_Loop") },
                new ClipEntry { Key = "03_Idle_Ready", Source = "Procedural (FootballAnimationBuilder)", Clip = LoadGen("Gen_Ready_Loop") },
                new ClipEntry { Key = "04_Walk_Loop", Source = "Quaternius UAL1 CC0 (Polished)", Clip = LoadPolishedOrLib("Polished_Walk_Loop", u1, "Walk_Loop") },
                new ClipEntry { Key = "05_Backpedal", Source = "Procedural (FootballAnimationBuilder)", Clip = LoadGen("Gen_Backpedal_Loop") },
                new ClipEntry { Key = "06_Jog_Fwd_Loop", Source = "Quaternius UAL1 CC0 (Polished)", Clip = LoadPolishedOrLib("Polished_Jog_Fwd_Loop", u1, "Jog_Fwd_Loop") },
                new ClipEntry { Key = "07_Sprint_Loop", Source = "Quaternius UAL1 CC0 (Polished)", Clip = LoadPolishedOrLib("Polished_Sprint_Loop", u1, "Sprint_Loop") },
                new ClipEntry { Key = "08_Jockey_Shuffle", Source = "Procedural (FootballAnimationBuilder)", Clip = LoadGen("Gen_Jockey_R_Loop") },
                new ClipEntry { Key = "09_SideStep", Source = "Procedural (FootballAnimationBuilder)", Clip = LoadGen("Gen_SideStep_R_Loop") },

                // --- Football Actions (13) ---
                new ClipEntry { Key = "10_Pass", Source = "Procedural (FootballAnimationBuilder)", Clip = LoadGen("Gen_Pass_R"), Kind = AnimActionKind.Pass },
                new ClipEntry { Key = "11_Shot", Source = "Procedural (FootballAnimationBuilder)", Clip = LoadGen("Gen_Shot_R"), Kind = AnimActionKind.Shot },
                new ClipEntry { Key = "12_Cross", Source = "Procedural (FootballAnimationBuilder)", Clip = LoadGen("Gen_Cross_R"), Kind = AnimActionKind.Cross },
                new ClipEntry { Key = "13_FirstTouch", Source = "Procedural (FootballAnimationBuilder)", Clip = LoadGen("Gen_FirstTouch_R"), Kind = AnimActionKind.FirstTouch },
                new ClipEntry { Key = "14_Header", Source = "Procedural (FootballAnimationBuilder)", Clip = LoadGen("Gen_Header"), Kind = AnimActionKind.Header },
                new ClipEntry { Key = "15_StandingTackle", Source = "Procedural (FootballAnimationBuilder)", Clip = LoadGen("Gen_TackleStand_R"), Kind = AnimActionKind.StandingTackle },
                new ClipEntry { Key = "16_SlideTackle_Start", Source = "Quaternius UAL2 CC0 (Polished)", Clip = LoadPolishedOrLib("Polished_Slide_Start", u2, "Slide_Start"), Kind = AnimActionKind.SlideTackle },
                new ClipEntry { Key = "17_SlideTackle_Exit", Source = "Quaternius UAL2 CC0 (Polished)", Clip = LoadPolishedOrLib("Polished_Slide_Exit", u2, "Slide_Exit") },
                new ClipEntry { Key = "18_GkDive", Source = "Procedural (FootballAnimationBuilder)", Clip = LoadGen("Gen_GkDive_R"), Kind = AnimActionKind.GoalkeeperDive },
                new ClipEntry { Key = "19_GkThrow", Source = "Procedural (FootballAnimationBuilder)", Clip = LoadGen("Gen_GkThrow_R"), Kind = AnimActionKind.GoalkeeperThrow },
                new ClipEntry { Key = "20_Fall_Knockback", Source = "Procedural (FootballAnimationBuilder)", Clip = LoadGen("Gen_Fall_Trip"), Kind = AnimActionKind.Fall },
                new ClipEntry { Key = "21_GetUp", Source = "Quaternius UAL2 CC0 (Polished)", Clip = LoadPolishedOrLib("Polished_LayToIdle", u2, "LayToIdle") },
                new ClipEntry { Key = "22_Celebrate", Source = "Procedural (FootballAnimationBuilder)", Clip = LoadGen("Gen_Celebrate"), Kind = AnimActionKind.Celebrate },
            };

            // Everything else in Generated/ (skill moves, extra goalkeeper actions, celebrations, ...), without a ball.
            var listed = new HashSet<AnimationClip>(entries.Where(e => e.Clip != null).Select(e => e.Clip));
            int next = entries.Count + 1;
            foreach (string path in AssetDatabase.FindAssets("t:AnimationClip", new[] { FootballAnimationBuilder.GeneratedDir })
                         .Select(AssetDatabase.GUIDToAssetPath).OrderBy(x => x, StringComparer.Ordinal))
            {
                var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
                if (clip == null || !listed.Add(clip)) continue;
                entries.Add(new ClipEntry { Key = $"{next++:00}_{clip.name}", Source = "Procedural (FootballAnimationBuilder)", Clip = clip });
            }
            return entries;
        }
    }
}
