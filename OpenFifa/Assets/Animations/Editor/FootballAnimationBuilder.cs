using System;
using System.Collections.Generic;
using System.Linq;
using OpenFifa.Core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace OpenFifa.Editor
{
    /// <summary>
    /// Builds the complete OpenFIFA footballer animation library & AnimatorController:
    ///  1. Non-destructively polishes all 7 Quaternius CC0 UAL1/UAL2 clips (relaxed footballer fingers replacing
    ///     boxer fists, tucked sprinter elbows, exact Athlete.fbx turf grounding, football slide-tackle polish,
    ///     weighted Slide_Exit, alive breathing/scanning Idle_Loop).
    ///  2. Generates 15 full-body biomechanical football clips on a TRUE SYMMETRIC athletic neutral pose using
    ///     empirically verified Athlete.fbx Humanoid muscle signs:
    ///       - Upper Leg Front-Back:   NEGATIVE = thigh FORWARD (+Z flexion), POSITIVE = thigh BACKWARD (-Z extension)
    ///       - Arm Front-Back:         NEGATIVE = arm FORWARD (+Z),           POSITIVE = arm BACKWARD (-Z)
    ///       - Spine/Chest/UpperChest: NEGATIVE = bend FORWARD,               POSITIVE = arch BACKWARD
    ///       - Lower Leg Stretch:      POSITIVE = knee STRAIGHT,              NEGATIVE = knee BENT
    ///       - Upper Leg Twist In-Out: POSITIVE = external hip turn-out (knees track over toes)
    ///       - Arm Down-Up:            POSITIVE = raise overhead,             NEGATIVE = down by ribs
    ///       - Forearm Stretch:        POSITIVE = elbow straight,             NEGATIVE = elbow bent
    ///  3. Runs a dense 30-fps AthleteGrounder pass on the real Athlete.fbx via PlayableGraph to lock planted boots
    ///     flush on the pitch (with LeftFootOnly plant-locking during kicks/tackles/throws) and verifies contact
    ///     bone alignment, clamp headroom, and locomotion gait speeds.
    ///
    /// Menu: OpenFootball/Animation/Build Footballer Animator
    /// Batchmode: -executeMethod OpenFifa.Editor.FootballAnimationBuilder.BuildAll
    /// </summary>
    public static class FootballAnimationBuilder
    {
        public const string GeneratedDir = "Assets/Animations/Generated";
        public const string ControllerDir = "Assets/Animations/Controllers";
        public const string ControllerPath = ControllerDir + "/Footballer.controller";
        public const string Ual1Path = "Assets/Animations/Quaternius/UAL1/UAL1_Standard.fbx";
        public const string Ual2Path = "Assets/Animations/Quaternius/UAL2/UAL2_Standard.fbx";

        public static readonly float WalkSpeed = LocomotionGaitTable.WalkSpeed, JogSpeed = LocomotionGaitTable.JogSpeed,
            SprintSpeed = LocomotionGaitTable.SprintSpeed, JockeySpeed = LocomotionGaitTable.JockeySpeed,
            BackpedalSpeed = LocomotionGaitTable.BackpedalSpeed;

        public const string IdleWeightShiftState = "IdleWeightShift", IdleReadyState = "IdleReady";
        public const string SideStepState = "SideStep", BackpedalState = "Backpedal";

        private static readonly (string name, float val)[] RelaxedFootballFingers =
        {
            ("Left Thumb 1 Stretched", -0.16f), ("Left Index 1 Stretched", -0.22f), ("Left Index 2 Stretched", -0.34f),
            ("Left Middle 1 Stretched", -0.28f), ("Left Middle 2 Stretched", -0.42f),
            ("Left Ring 1 Stretched", -0.34f), ("Left Ring 2 Stretched", -0.48f),
            ("Left Little 1 Stretched", -0.38f), ("Left Little 2 Stretched", -0.52f),
            ("Right Thumb 1 Stretched", -0.16f), ("Right Index 1 Stretched", -0.22f), ("Right Index 2 Stretched", -0.34f),
            ("Right Middle 1 Stretched", -0.28f), ("Right Middle 2 Stretched", -0.42f),
            ("Right Ring 1 Stretched", -0.34f), ("Right Ring 2 Stretched", -0.48f),
            ("Right Little 1 Stretched", -0.38f), ("Right Little 2 Stretched", -0.52f),
        };

        /// <summary>
        /// Clip property name of a <see cref="HumanTrait.MuscleName"/>. Body muscles use the same name, but fingers do
        /// not: "Left Index 1 Stretched" is "LeftHand.Index.1 Stretched" in a clip. Unity accepts the wrong name
        /// silently as a plain Animator float, so the fingers never move.
        /// </summary>
        public static string ClipMuscleName(string muscle)
        {
            string[] parts = muscle.Split(new[] { ' ' }, 3);
            if (parts.Length < 3 || (parts[0] != "Left" && parts[0] != "Right")) return muscle;
            switch (parts[1])
            {
                case "Thumb": case "Index": case "Middle": case "Ring": case "Little":
                    return $"{parts[0]}Hand.{parts[1]}.{parts[2]}";
                default:
                    return muscle;
            }
        }

        [MenuItem("OpenFootball/Animation/Build Footballer Animator")]
        public static void BuildAll()
        {
            EnsureFolder(GeneratedDir);
            EnsureFolder(ControllerDir);
            ReimportIfStale(Ual1Path);
            ReimportIfStale(Ual2Path);

            var neutral = NeutralPose.SampleSymmetric();
            var grounder = AthleteGrounder.Create(neutral.TargetFootBoneY);
            var clips = new Dictionary<string, AnimationClip>();
            var polishedLib = new Dictionary<string, AnimationClip>();
            try
            {
                // 1. Non-destructively polish the 7 Quaternius CC0 clips for football hands, elbows, posture & grounding
                polishedLib["Idle_Loop"] = PolishLibraryClip(LibraryClip(Ual1Path, "Idle_Loop"), "Polished_Idle_Loop",
                    grounder, loop: true, mode: LibPolishMode.Idle);
                polishedLib["Walk_Loop"] = PolishLibraryClip(LibraryClip(Ual1Path, "Walk_Loop"), "Polished_Walk_Loop",
                    grounder, loop: true, mode: LibPolishMode.Walk);
                polishedLib["Jog_Fwd_Loop"] = PolishLibraryClip(LibraryClip(Ual1Path, "Jog_Fwd_Loop"), "Polished_Jog_Fwd_Loop",
                    grounder, loop: true, mode: LibPolishMode.Jog);
                polishedLib["Sprint_Loop"] = PolishLibraryClip(LibraryClip(Ual1Path, "Sprint_Loop"), "Polished_Sprint_Loop",
                    grounder, loop: true, mode: LibPolishMode.Sprint);
                polishedLib["Slide_Start"] = PolishLibraryClip(LibraryClip(Ual2Path, "Slide_Start"), "Polished_Slide_Start",
                    grounder, loop: false, mode: LibPolishMode.SlideStart, contactTime: ActionClipLibrary.Default(AnimActionKind.SlideTackle).ContactTime);
                polishedLib["Slide_Exit"] = PolishLibraryClip(LibraryClip(Ual2Path, "Slide_Exit"), "Polished_Slide_Exit",
                    grounder, loop: false, mode: LibPolishMode.SlideExit, timeStretch: 1.28f);
                polishedLib["LayToIdle"] = PolishLibraryClip(LibraryClip(Ual2Path, "LayToIdle"), "Polished_LayToIdle",
                    grounder, loop: false, mode: LibPolishMode.GetUp);

                // 2. Build all 15 biomechanical procedural clips on the true symmetric neutral pose + dense 30fps grounding
                foreach (ClipSpec spec in Poses.All())
                {
                    var clip = WriteClip(spec, neutral);
                    grounder?.GroundProceduralClip(clip, spec);
                    grounder?.LogContactAccuracy(clip, spec);
                    clips[spec.StateName] = clip;
                }
            }
            finally
            {
                grounder?.Dispose();
            }

            BuildController(clips, polishedLib);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log($"[FootballAnimationBuilder] Built {clips.Count} procedural + {polishedLib.Count} polished library clips and {ControllerPath}");
            CheckMeasuredSpeeds(polishedLib, clips);
        }

        private static void ReimportIfStale(string fbxPath)
        {
            if (!(AssetImporter.GetAtPath(fbxPath) is ModelImporter importer)) return;
            bool stale = importer.clipAnimations.Any(c => !c.keepOriginalOrientation || !c.lockRootRotation ||
                Mathf.Abs(Mathf.DeltaAngle(c.rotationOffset, QuaterniusImportPostprocessor.OrientationOffsetDeg)) > 0.5f);
            if (!stale) return;
            Debug.Log($"[FootballAnimationBuilder] Reimporting {fbxPath} (clip root settings are stale)");
            AssetDatabase.ImportAsset(fbxPath, ImportAssetOptions.ForceUpdate);
        }

        /// <summary>What LocomotionClipMeasure reads on the current sprint clip. It under-reads; see
        /// <see cref="LocomotionGaitTable.SprintSpeed"/> for why the table says 9.0.</summary>
        private const float SprintToolReading = 7.31f;

        private static void CheckMeasuredSpeeds(Dictionary<string, AnimationClip> polishedLib, Dictionary<string, AnimationClip> generated)
        {
            void Check(AnimationClip clip, float table, bool lateral, float expectedReading = 0f)
            {
                if (clip == null) return;
                float measured = Mathf.Abs(LocomotionClipMeasure.Measure(clip, lateral).StanceSpeed);
                float expected = expectedReading > 0f ? expectedReading : table;
                string msg = $"[FootballAnimationBuilder] {clip.name}: measured {measured:F2} m/s, expected {expected:F2}, table {table:F2} m/s";
                if (Mathf.Abs(measured - expected) > 0.12f * expected) Debug.LogWarning(msg + " -> the clip changed; update LocomotionGaitTable");
                else Debug.Log(msg);
            }
            Check(polishedLib.TryGetValue("Walk_Loop", out var wk) ? wk : LibraryClip(Ual1Path, "Walk_Loop"), WalkSpeed, false);
            Check(polishedLib.TryGetValue("Jog_Fwd_Loop", out var jg) ? jg : LibraryClip(Ual1Path, "Jog_Fwd_Loop"), JogSpeed, false);
            Check(polishedLib.TryGetValue("Sprint_Loop", out var sp) ? sp : LibraryClip(Ual1Path, "Sprint_Loop"), SprintSpeed, false, SprintToolReading);
            Check(Gen(generated, BackpedalState), BackpedalSpeed, false);
            Check(Gen(generated, "Jockey"), JockeySpeed, true);
            Check(Gen(generated, SideStepState), JockeySpeed, true);

            string facing = LocomotionClipMeasure.RuntimeFacingReport();
            if (facing.Contains("BACKWARDS")) Debug.LogError("[FootballAnimationBuilder] Locomotion runs backwards:\n" + facing);
            else Debug.Log("[FootballAnimationBuilder] Runtime facing:\n" + facing);
        }

        // ------------------------------------------------------------------ Quaternius CC0 football polish pass

        private enum LibPolishMode { Idle, Walk, Jog, Sprint, SlideStart, SlideExit, GetUp }

        private static AnimationClip PolishLibraryClip(AnimationClip src, string outName, AthleteGrounder grounder,
            bool loop, LibPolishMode mode, float timeStretch = 1f, float contactTime = 0f)
        {
            if (src == null || grounder == null) return src;
            string path = $"{GeneratedDir}/{outName}.anim";
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            if (clip == null)
            {
                clip = new AnimationClip { name = outName, frameRate = 30f };
                AssetDatabase.CreateAsset(clip, path);
            }
            clip.ClearCurves();

            float srcLen = Mathf.Max(src.length, 0.05f);
            float outLen = srcLen * timeStretch;
            int samples = Mathf.Max(12, Mathf.RoundToInt(outLen * 30f));

            var curves = new Dictionary<string, AnimationCurve>();
            void AddPt(string ch, float t, float v)
            {
                if (!curves.TryGetValue(ch, out var c)) { c = new AnimationCurve(); curves[ch] = c; }
                c.AddKey(new Keyframe(t, v));
            }

            // Sample every Humanoid muscle + RootT + RootQ at 30fps on real Athlete.fbx via PlayableGraph
            var graph = PlayableGraph.Create($"Polish_{outName}");
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var output = AnimationPlayableOutput.Create(graph, "Anim", grounder.Animator);
            var playable = AnimationClipPlayable.Create(graph, src);
            playable.SetApplyFootIK(false);
            output.SetSourcePlayable(playable);

            var handler = new HumanPoseHandler(grounder.Animator.avatar, grounder.Animator.transform);
            var hp = new HumanPose();
            Quaternion prevQ = Quaternion.identity;
            float scale = grounder.HumanScale;

            // Pre-index muscle names we touch
            int mCount = HumanTrait.MuscleCount;
            string[] mNames = HumanTrait.MuscleName;
            var fingerMap = new Dictionary<string, float>();
            foreach (var (fn, fv) in RelaxedFootballFingers) fingerMap[fn] = fv;

            for (int i = 0; i <= samples; i++)
            {
                float u = i / (float)samples;
                float tSrc = loop && i == samples ? 0f : u * srcLen;
                float tOut = u * outLen;
                grounder.Go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                playable.SetTime(tSrc);
                graph.Evaluate(0f);
                handler.GetHumanPose(ref hp);

                Vector3 bp = hp.bodyPosition / scale;
                Quaternion bq = hp.bodyRotation;

                // Subtle mode-specific football refinements
                if (mode == LibPolishMode.SlideStart)
                {
                    // Authentic football side-hip tackle roll + forward sweep reach into ContactOffset ball!
                    float slideEnv = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((u - 0.24f) / 0.26f));
                    bq = bq * Quaternion.Euler(0f, 0f, -16f * slideEnv);
                    bp.z += 0.16f * slideEnv;
                }

                if (i > 0 && Quaternion.Dot(prevQ, bq) < 0f)
                    bq = new Quaternion(-bq.x, -bq.y, -bq.z, -bq.w);
                prevQ = bq;

                AddPt("RootT.x", tOut, bp.x);
                AddPt("RootT.y", tOut, bp.y);
                AddPt("RootT.z", tOut, bp.z);
                AddPt("RootQ.x", tOut, bq.x);
                AddPt("RootQ.y", tOut, bq.y);
                AddPt("RootQ.z", tOut, bq.z);
                AddPt("RootQ.w", tOut, bq.w);

                float cycleSin = Mathf.Sin(u * Mathf.PI * 2f);
                float cycleSin2 = Mathf.Sin(u * Mathf.PI * 4f);

                for (int mi = 0; mi < mCount && mi < hp.muscles.Length; mi++)
                {
                    string mn = mNames[mi];
                    if (mn.Contains("Eye") || mn.Contains("Jaw")) continue;

                    float val = hp.muscles[mi];

                    // 1. Relax clenched RPG boxer fists on ALL Quaternius clips!
                    if (fingerMap.TryGetValue(mn, out float relaxedCurl))
                    {
                        val = relaxedCurl;
                    }
                    else if (mn.Contains("Thumb") || mn.Contains("Index") || mn.Contains("Middle") ||
                             mn.Contains("Ring") || mn.Contains("Little"))
                    {
                        val = mn.Contains("Spread") ? -0.15f : -0.35f;
                    }
                    else
                    {
                        // 2. Targeted football craft polish per clip
                        switch (mode)
                        {
                            case LibPolishMode.Idle:
                                // Match-alive footballer breathing, subtle shoulder rise, micro hip settle & ±14-deg pitch scan!
                                if (mn == "UpperChest Front-Back") val = Mathf.Lerp(val, -0.08f, 0.78f) + 0.08f * cycleSin;
                                else if (mn == "Chest Front-Back") val += 0.14f * cycleSin;
                                else if (mn == "Head Turn Left-Right") val += 0.34f * cycleSin;
                                else if (mn == "Spine Left-Right") val += 0.09f * cycleSin;
                                else if (mn == "Spine Twist Left-Right") val += 0.08f * cycleSin;
                                else if (mn == "Left Shoulder Down-Up" || mn == "Right Shoulder Down-Up") val += 0.07f * cycleSin;
                                else if (mn == "Left Lower Leg Stretch" || mn == "Right Lower Leg Stretch") val -= 0.08f;
                                else if (mn == "Left Arm Down-Up" || mn == "Right Arm Down-Up") val -= 0.06f;
                                break;

                            case LibPolishMode.Walk:
                                if (mn == "Head Turn Left-Right") val += 0.08f * cycleSin;
                                else if (mn == "UpperChest Front-Back") val = Mathf.Lerp(val, -0.10f, 0.45f);
                                else if (mn == "Left Forearm Stretch" || mn == "Right Forearm Stretch") val -= 0.08f;
                                break;

                            case LibPolishMode.Jog:
                                // Tuck chicken-wing elbows & moderate over-striding bound into crisp ~5.51 m/s football jog
                                if (mn == "Left Arm Down-Up" || mn == "Right Arm Down-Up") val -= 0.16f;
                                else if (mn == "Left Shoulder Down-Up" || mn == "Right Shoulder Down-Up") val -= 0.08f;
                                else if (mn == "Left Upper Leg Front-Back" || mn == "Right Upper Leg Front-Back")
                                    val = Mathf.Lerp(val, 0.56f, 0.22f);
                                break;

                            case LibPolishMode.Sprint:
                                // Tight cheek-to-hip sprinter arm corridor & relaxed traps (eliminates right elbow flare!)
                                if (mn == "Left Arm Down-Up" || mn == "Right Arm Down-Up") val -= 0.22f;
                                else if (mn == "Left Shoulder Down-Up" || mn == "Right Shoulder Down-Up") val -= 0.12f;
                                break;

                            case LibPolishMode.SlideStart:
                                float slideW = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((u - 0.28f) / 0.24f));
                                float sweepWave = Mathf.Sin(Mathf.Clamp01((u - 0.36f) / 0.54f) * Mathf.PI);
                                float settleW = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((u - 0.50f) / 0.50f));
                                if (mn == "Right Foot Up-Down") val -= 0.44f * slideW; // crisp plantarflexion (zero studs-up!)
                                else if (mn == "Right Upper Leg In-Out") val -= 0.24f * sweepWave; // active hooking sweep across ball!
                                else if (mn == "Right Lower Leg Stretch") val -= 0.18f * settleW; // natural post-contact knee relaxation
                                else if (mn == "Spine Front-Back") val -= 0.22f * settleW; // live turf-deceleration torso settle
                                else if (mn == "Chest Front-Back") val -= 0.14f * settleW;
                                else if (mn == "Head Nod Down-Up") val -= 0.44f * slideW; // eyes locked DOWN on ball (never sky!)
                                break;

                            case LibPolishMode.GetUp:
                                // Soften frame-3 karate left arm & final stand-up posture into natural footballer idle
                                float endW = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((u - 0.72f) / 0.28f));
                                float midArmW = Mathf.Sin(Mathf.Clamp01((u - 0.30f) / 0.48f) * Mathf.PI);
                                if (mn == "UpperChest Front-Back") val = Mathf.Lerp(val, -0.14f, 0.55f * endW);
                                else if (mn == "Left Arm Down-Up") val -= 0.24f * midArmW;
                                else if (mn == "Left Forearm Stretch") val -= 0.14f * midArmW;
                                break;
                        }
                    }

                    AddPt(mn, tOut, Mathf.Clamp(val, -1f, 1f));
                }
            }

            handler.Dispose();
            graph.Destroy();

            foreach (var kv in curves)
            {
                SmoothCurve(kv.Value, loop);
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), ClipMuscleName(kv.Key)), kv.Value);
            }

            ApplyClipSettings(clip, outLen, loop, contactTime);

            // Ground cleanly on real Athlete.fbx:
            // - For Walk/Jog/Sprint/SlideStart/GetUp: apply exact constant shift so lowest stance frame kisses targetFootY
            //   while preserving 100% of authentic mocap flight-phase bounce & ground contact!
            // - For Idle: lock every frame flat to targetFootY!
            // - For SlideExit: lift any turf-sinking frames smoothly so minFootY >= 0.057m!
            if (mode == LibPolishMode.Idle)
                grounder.GroundCurvePerFrame(clip, outLen, loop, GroundMode.BothFeet);
            else if (mode == LibPolishMode.SlideStart)
                grounder.GroundConstantShift(clip, outLen, loop, minAllowedY: 0.056f, targetY: 0.058f, onlyLiftIfBelow: true, stancePercentile: 0.05f, clampFloorY: 0.056f);
            else if (mode == LibPolishMode.SlideExit || mode == LibPolishMode.GetUp)
                grounder.GroundRecoveryClip(clip, outLen, standStartU: mode == LibPolishMode.GetUp ? 0.55f : 0.45f);
            else
                // Align stance floor to TargetFootY using stancePercentile while softly lifting any 1-2 deep toe-roll
                // frames above 0.060m -> ZERO float AND ZERO turf dip across all 61 frames!
                grounder.GroundConstantShift(clip, outLen, loop, minAllowedY: 0.059f, targetY: grounder.TargetFootY,
                    onlyLiftIfBelow: false, stancePercentile: mode == LibPolishMode.Sprint ? 0.14f : 0.10f, clampFloorY: 0.060f);

            EditorUtility.SetDirty(clip);
            return clip;
        }

        // ------------------------------------------------------------------ procedural clip writing

        private static AnimationClip WriteClip(ClipSpec spec, NeutralPose neutral)
        {
            string path = $"{GeneratedDir}/{spec.ClipName}.anim";
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            if (clip == null)
            {
                clip = new AnimationClip { name = spec.ClipName, frameRate = 30f };
                AssetDatabase.CreateAsset(clip, path);
            }
            clip.ClearCurves();

            // Expand Euler RootPitch/RootYaw/RootRoll into continuous unit quaternions RootQ.x/y/z/w
            bool hasRootRot = spec.Keys.Any(k => k.HasRootEuler);
            Quaternion prevQ = neutral.BodyRotation;
            if (hasRootRot)
            {
                var qx = new AnimationCurve();
                var qy = new AnimationCurve();
                var qz = new AnimationCurve();
                var qw = new AnimationCurve();
                for (int i = 0; i < spec.Keys.Count; i++)
                {
                    PoseKey k = spec.Keys[i];
                    Quaternion q = neutral.BodyRotation * Quaternion.Euler(k.RootPitchDeg, k.RootYawDeg, k.RootRollDeg);
                    if (i > 0 && Quaternion.Dot(prevQ, q) < 0f)
                        q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
                    prevQ = q;
                    qx.AddKey(new Keyframe(k.Time, q.x));
                    qy.AddKey(new Keyframe(k.Time, q.y));
                    qz.AddKey(new Keyframe(k.Time, q.z));
                    qw.AddKey(new Keyframe(k.Time, q.w));
                }
                SmoothCurve(qx, spec.Loop); SmoothCurve(qy, spec.Loop);
                SmoothCurve(qz, spec.Loop); SmoothCurve(qw, spec.Loop);
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), "RootQ.x"), qx);
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), "RootQ.y"), qy);
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), "RootQ.z"), qz);
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), "RootQ.w"), qw);
            }

            var channels = new HashSet<string>(spec.Keys.SelectMany(k => k.Deltas.Keys));
            int clampedCount = 0;
            foreach (string ch in channels)
            {
                var curve = new AnimationCurve();
                bool isRoot = ch.StartsWith("Root", StringComparison.Ordinal);
                foreach (PoseKey k in spec.Keys)
                {
                    float baseValue = neutral.Get(ch);
                    float delta = k.Deltas.TryGetValue(ch, out float d) ? d : 0f;
                    float raw = baseValue + delta;
                    float v = isRoot ? raw : Mathf.Clamp(raw, -1f, 1f);
                    if (!isRoot && Mathf.Abs(raw) > 1.02f && (ch.Contains("Upper Leg") || ch.Contains("Lower Leg")))
                        clampedCount++;
                    curve.AddKey(new Keyframe(k.Time, v));
                }
                SmoothCurve(curve, spec.Loop);
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), ClipMuscleName(ch)), curve);
            }
            if (clampedCount > 0)
                Debug.LogWarning($"[FootballAnimationBuilder] {spec.ClipName}: {clampedCount} leg muscle key(s) clamped at +/-1.0 — verify range!");

            // Write ALL remaining core Humanoid body muscles from symmetric neutral (zero unkeyed muscles -> zero 0.0 droop!)
            for (int mi = 0; mi < HumanTrait.MuscleCount; mi++)
            {
                string mName = HumanTrait.MuscleName[mi];
                if (channels.Contains(mName)) continue;
                if (mName.Contains("Thumb") || mName.Contains("Index") || mName.Contains("Middle") ||
                    mName.Contains("Ring") || mName.Contains("Little") || mName.Contains("Eye") || mName.Contains("Jaw"))
                    continue;
                var c = AnimationCurve.Constant(0f, spec.Length, Mathf.Clamp(neutral.Get(mName), -1f, 1f));
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), ClipMuscleName(mName)), c);
            }

            // Dynamic per-keyframe hand curl support (e.g. fist-pump -> open Bellingham palm salute!) or relaxed default
            bool hasDynamicHands = spec.Keys.Any(k => k.HandCurlOverride.HasValue);
            foreach (var (fch, defaultCurl) in RelaxedFootballFingers)
            {
                if (channels.Contains(fch)) continue;
                if (hasDynamicHands)
                {
                    var fc = new AnimationCurve();
                    foreach (PoseKey k in spec.Keys)
                    {
                        float fv = k.HandCurlOverride.HasValue
                            ? (fch.Contains("Thumb") ? k.HandCurlOverride.Value * 0.55f : k.HandCurlOverride.Value)
                            : (spec.HandOpenOverride.HasValue ? spec.HandOpenOverride.Value : defaultCurl);
                        fc.AddKey(new Keyframe(k.Time, Mathf.Clamp(fv, -1f, 1f)));
                    }
                    SmoothCurve(fc, spec.Loop);
                    AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), ClipMuscleName(fch)), fc);
                }
                else
                {
                    float v = spec.HandOpenOverride.HasValue ? spec.HandOpenOverride.Value : defaultCurl;
                    var c = AnimationCurve.Constant(0f, spec.Length, Mathf.Clamp(v, -1f, 1f));
                    AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), ClipMuscleName(fch)), c);
                }
            }

            if (!channels.Contains("RootT.y"))
            {
                var rootY = new AnimationCurve();
                float baseY = neutral.Get("RootT.y");
                foreach (PoseKey k in spec.Keys)
                    rootY.AddKey(new Keyframe(k.Time, baseY));
                SmoothCurve(rootY, spec.Loop);
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), "RootT.y"), rootY);
            }

            foreach (string q in new[] { "RootT.x", "RootT.z", "RootQ.x", "RootQ.y", "RootQ.z", "RootQ.w" })
            {
                if (channels.Contains(q) || (hasRootRot && q.StartsWith("RootQ.", StringComparison.Ordinal))) continue;
                var c = AnimationCurve.Constant(0f, spec.Length, neutral.Get(q));
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), q), c);
            }

            ApplyClipSettings(clip, spec.Length, spec.Loop, spec.ContactTime);
            EditorUtility.SetDirty(clip);
            return clip;
        }

        private static void ApplyClipSettings(AnimationClip clip, float length, bool loop, float contactTime)
        {
            AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = loop;
            settings.loopBlend = loop;
            settings.loopBlendOrientation = true;
            settings.loopBlendPositionY = true;
            settings.loopBlendPositionXZ = true;
            settings.keepOriginalOrientation = true;
            settings.keepOriginalPositionY = true;
            settings.keepOriginalPositionXZ = true;
            settings.stopTime = length;
            AnimationUtility.SetAnimationClipSettings(clip, settings);

            AnimationUtility.SetAnimationEvents(clip, contactTime > 0f
                ? new[] { new AnimationEvent { time = contactTime, functionName = AnimStateNames.ContactEvent } }
                : Array.Empty<AnimationEvent>());
        }

        private static void SmoothCurve(AnimationCurve curve, bool loop)
        {
            for (int i = 0; i < curve.length; i++)
            {
                AnimationUtility.SetKeyLeftTangentMode(curve, i, AnimationUtility.TangentMode.ClampedAuto);
                AnimationUtility.SetKeyRightTangentMode(curve, i, AnimationUtility.TangentMode.ClampedAuto);
            }
            if (loop && curve.length >= 3)
            {
                float dt0 = curve[1].time - curve[0].time;
                float dt1 = curve[curve.length - 1].time - curve[curve.length - 2].time;
                float slope = (curve[1].value - curve[curve.length - 2].value) / Mathf.Max(dt0 + dt1, 1e-4f);
                var k0 = curve[0]; k0.inTangent = slope; k0.outTangent = slope; curve.MoveKey(0, k0);
                var kn = curve[curve.length - 1]; kn.inTangent = slope; kn.outTangent = slope; curve.MoveKey(curve.length - 1, kn);
            }
        }

        // ------------------------------------------------------------------ controller

        private static void BuildController(Dictionary<string, AnimationClip> generated, Dictionary<string, AnimationClip> polishedLib)
        {
            AssetDatabase.DeleteAsset(ControllerPath);
            AnimatorController ctrl = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);

            ctrl.AddParameter(AnimStateNames.ParamSpeed, AnimatorControllerParameterType.Float);
            ctrl.AddParameter(AnimStateNames.ParamForward, AnimatorControllerParameterType.Float);
            ctrl.AddParameter(AnimStateNames.ParamStrafe, AnimatorControllerParameterType.Float);
            ctrl.AddParameter(AnimStateNames.ParamTurnRate, AnimatorControllerParameterType.Float);
            AddFloat(ctrl, AnimStateNames.ParamLocoRate, 1f);
            AddFloat(ctrl, AnimStateNames.ParamActionRate, 1f);
            ctrl.AddParameter(AnimStateNames.ParamMirror, AnimatorControllerParameterType.Bool);
            AddFloat(ctrl, AnimStateNames.ParamIdleVariant, 0f);
            AddFloat(ctrl, AnimStateNames.ParamReady, 0f);
            AddFloat(ctrl, AnimStateNames.ParamGuard, 1f);

            AnimatorControllerLayer[] layers = ctrl.layers;
            layers[0].iKPass = true;
            ctrl.layers = layers;
            AnimatorStateMachine sm = ctrl.layers[0].stateMachine;

            AnimationClip Lib(string name, string fbx) =>
                polishedLib.TryGetValue(name, out var p) && p != null ? p : LibraryClip(fbx, name);

            // Locomotion
            AnimatorState loco = ctrl.CreateBlendTreeInController(AnimStateNames.Locomotion, out BlendTree tree, 0);
            tree.blendType = BlendTreeType.FreeformDirectional2D;
            tree.blendParameter = AnimStateNames.ParamStrafe;
            tree.blendParameterY = AnimStateNames.ParamForward;
            tree.useAutomaticThresholds = false;

            AnimationClip idle = Lib("Idle_Loop", Ual1Path);
            AnimationClip walk = Lib("Walk_Loop", Ual1Path);
            AnimationClip jog = Lib("Jog_Fwd_Loop", Ual1Path);
            AnimationClip sprint = Lib("Sprint_Loop", Ual1Path);
            generated.TryGetValue("Jockey", out AnimationClip jockey);
            generated.TryGetValue(SideStepState, out AnimationClip sideStep);
            generated.TryGetValue(BackpedalState, out AnimationClip backpedal);

            AddIdleTree(tree, idle, Gen(generated, IdleWeightShiftState), Gen(generated, IdleReadyState));
            AddChild(tree, walk, new Vector2(0f, WalkSpeed), 1f, false);
            AddChild(tree, jog, new Vector2(0f, JogSpeed), 1f, false);
            AddChild(tree, sprint, new Vector2(0f, SprintSpeed), 1f, false);
            if (backpedal != null)
                AddChild(tree, backpedal, new Vector2(0f, -BackpedalSpeed), 1f, false);
            else
                AddChild(tree, walk, new Vector2(0f, -BackpedalSpeed), -1f, false);
            AddSideTree(tree, sideStep, jockey, JockeySpeed, false);
            AddSideTree(tree, sideStep, jockey, -JockeySpeed, true);
            loco.speedParameterActive = true;
            loco.speedParameter = AnimStateNames.ParamLocoRate;
            sm.defaultState = loco;

            // Actions
            AnimatorState getUp = AddAction(sm, AnimStateNames.GetUp, Lib("LayToIdle", Ual2Path), loco, 0.9f, false);
            AddAction(sm, AnimStateNames.Pass, Gen(generated, AnimStateNames.Pass), loco, 0.85f, true);
            AddAction(sm, AnimStateNames.Shot, Gen(generated, AnimStateNames.Shot), loco, 0.85f, true);
            AddAction(sm, AnimStateNames.Cross, Gen(generated, AnimStateNames.Cross), loco, 0.85f, true);
            AddAction(sm, AnimStateNames.FirstTouch, Gen(generated, AnimStateNames.FirstTouch), loco, 0.8f, true);
            AddAction(sm, AnimStateNames.Header, Gen(generated, AnimStateNames.Header), loco, 0.9f, true);
            AddAction(sm, AnimStateNames.StandingTackle, Gen(generated, AnimStateNames.StandingTackle), loco, 0.85f, true);
            AnimatorState slide = AddAction(sm, AnimStateNames.SlideTackle, Lib("Slide_Start", Ual2Path), null, 0f, true);
            AnimatorState slideExit = sm.AddState("TackleSlideExit");
            slideExit.motion = Lib("Slide_Exit", Ual2Path);
            Exit(slide, slideExit, 0.95f, 0.05f);
            Exit(slideExit, loco, 0.9f, 0.15f);
            AnimatorState dive = AddAction(sm, AnimStateNames.GoalkeeperDive, Gen(generated, AnimStateNames.GoalkeeperDive), null, 0f, true);
            Exit(dive, getUp, 0.98f, 0.25f);
            AnimatorState fall = AddAction(sm, AnimStateNames.Fall, Gen(generated, AnimStateNames.Fall) ?? LibraryClip(Ual2Path, "Hit_Knockback"), null, 0f, true);
            Exit(fall, getUp, 0.95f, 0.15f);
            AnimatorState celebrate = AddAction(sm, AnimStateNames.Celebrate, Gen(generated, AnimStateNames.Celebrate) ?? LibraryClip(Ual1Path, "Dance_Loop"), null, 0f, true);
            Exit(celebrate, loco, 0.95f, 0.25f);
            AddAction(sm, AnimStateNames.GoalkeeperThrow, Gen(generated, AnimStateNames.GoalkeeperThrow) ?? LibraryClip(Ual2Path, "OverhandThrow"), loco, 0.9f, true);

            // EA FC 27 match actions, keeper dives/catch, and celebrations
            AddAction(sm, AnimStateNames.Stumble, Gen(generated, AnimStateNames.Stumble), loco, 0.85f, true);
            AddAction(sm, AnimStateNames.Shield, Gen(generated, AnimStateNames.Shield), loco, 0.95f, true);
            AddAction(sm, AnimStateNames.ThrowIn, Gen(generated, AnimStateNames.ThrowIn), loco, 0.88f, true);
            AddAction(sm, AnimStateNames.GkCatch, Gen(generated, AnimStateNames.GkCatch), loco, 0.88f, true);
            AnimatorState diveHigh = AddAction(sm, AnimStateNames.GkDiveHigh, Gen(generated, AnimStateNames.GkDiveHigh), null, 0f, true);
            Exit(diveHigh, getUp, 0.98f, 0.2f);
            AnimatorState diveLow = AddAction(sm, AnimStateNames.GkDiveLow, Gen(generated, AnimStateNames.GkDiveLow), null, 0f, true);
            Exit(diveLow, getUp, 0.98f, 0.2f);
            AddAction(sm, AnimStateNames.Volley, Gen(generated, AnimStateNames.Volley), loco, 0.85f, true);
            AddAction(sm, AnimStateNames.PowerShot, Gen(generated, AnimStateNames.PowerShot), loco, 0.88f, true);
            AddAction(sm, AnimStateNames.CelebrateSlide, Gen(generated, AnimStateNames.CelebrateSlide), loco, 0.92f, true);
            AddAction(sm, AnimStateNames.CelebrateJump, Gen(generated, AnimStateNames.CelebrateJump), loco, 0.92f, true);

            // Skills: generic SkillMove fallback + one dedicated state per skill move
            AddAction(sm, AnimStateNames.SkillMove, Gen(generated, SimAnimActionTracker.SkillStateFor(SkillMoveKind.BodyFeint)), loco, 0.85f, true);
            foreach (SkillMoveKind sk in new[]
            {
                SkillMoveKind.BodyFeint, SkillMoveKind.Stepover, SkillMoveKind.BallRoll, SkillMoveKind.DragBack,
                SkillMoveKind.HeelChop, SkillMoveKind.Roulette, SkillMoveKind.LaCroqueta, SkillMoveKind.Elastico,
                SkillMoveKind.BerbaSpin, SkillMoveKind.HeelToHeel, SkillMoveKind.RainbowFlick,
            })
            {
                string st = SimAnimActionTracker.SkillStateFor(sk);
                AddAction(sm, st, Gen(generated, st), loco, 0.85f, true);
            }
            AddAction(sm, SimAnimActionTracker.SkillStateFor(SkillMoveKind.FakeShot),
                Gen(generated, SimAnimActionTracker.SkillStateFor(SkillMoveKind.BodyFeint)), loco, 0.85f, true);

            EditorUtility.SetDirty(ctrl);
        }

        private static void AddIdleTree(BlendTree loco, AnimationClip idle, AnimationClip weightShift, AnimationClip ready)
        {
            if (idle == null) return;
            BlendTree readyTree = loco.CreateBlendTreeChild(Vector2.zero);
            readyTree.name = "Idle";
            readyTree.blendType = BlendTreeType.Simple1D;
            readyTree.blendParameter = AnimStateNames.ParamReady;
            readyTree.useAutomaticThresholds = false;
            BlendTree stand = readyTree.CreateBlendTreeChild(0f);
            stand.name = "IdleStand";
            stand.blendType = BlendTreeType.Simple1D;
            stand.blendParameter = AnimStateNames.ParamIdleVariant;
            stand.useAutomaticThresholds = false;
            stand.AddChild(idle, 0f);
            stand.AddChild(weightShift != null ? weightShift : idle, 1f);
            readyTree.AddChild(ready != null ? ready : idle, 1f);
        }

        private static void AddSideTree(BlendTree loco, AnimationClip sideStep, AnimationClip jockey, float x, bool mirror)
        {
            if (jockey == null) return;
            if (sideStep == null) { AddChild(loco, jockey, new Vector2(x, 0f), 1f, mirror); return; }
            BlendTree side = loco.CreateBlendTreeChild(new Vector2(x, 0f));
            side.name = mirror ? "SideLeft" : "SideRight";
            side.blendType = BlendTreeType.Simple1D;
            side.blendParameter = AnimStateNames.ParamGuard;
            side.useAutomaticThresholds = false;
            side.AddChild(sideStep, 0f);
            side.AddChild(jockey, 1f);
            ChildMotion[] children = side.children;
            for (int i = 0; i < children.Length; i++) children[i].mirror = mirror;
            side.children = children;
        }

        private static void AddFloat(AnimatorController ctrl, string name, float defaultValue) =>
            ctrl.AddParameter(new AnimatorControllerParameter { name = name, type = AnimatorControllerParameterType.Float, defaultFloat = defaultValue });

        private static void AddChild(BlendTree tree, Motion motion, Vector2 position, float timeScale, bool mirror)
        {
            if (motion == null) return;
            tree.AddChild(motion, position);
            ChildMotion[] children = tree.children;
            children[children.Length - 1].timeScale = timeScale;
            children[children.Length - 1].mirror = mirror;
            tree.children = children;
        }

        private static AnimatorState AddAction(AnimatorStateMachine sm, string name, Motion motion, AnimatorState exitTo, float exitTime, bool rateAndMirror)
        {
            AnimatorState s = sm.AddState(name);
            s.motion = motion;
            s.writeDefaultValues = true;
            if (rateAndMirror)
            {
                s.speedParameterActive = true;
                s.speedParameter = AnimStateNames.ParamActionRate;
                s.mirrorParameterActive = true;
                s.mirrorParameter = AnimStateNames.ParamMirror;
            }
            if (exitTo != null) Exit(s, exitTo, exitTime, 0.15f);
            if (motion == null) Debug.LogWarning($"[FootballAnimationBuilder] State '{name}' has no clip yet");
            return s;
        }

        private static void Exit(AnimatorState from, AnimatorState to, float exitTime, float duration)
        {
            AnimatorStateTransition t = from.AddTransition(to);
            t.hasExitTime = true;
            t.exitTime = exitTime;
            t.hasFixedDuration = true;
            t.duration = duration;
        }

        private static AnimationClip Gen(Dictionary<string, AnimationClip> generated, string state) =>
            generated.TryGetValue(state, out AnimationClip c) ? c : null;

        private static AnimationClip LibraryClip(string fbxPath, string clipName)
        {
            AnimationClip clip = AssetDatabase.LoadAllAssetsAtPath(fbxPath)
                .OfType<AnimationClip>()
                .FirstOrDefault(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal) &&
                                     QuaterniusImportPostprocessor.StripPrefix(c.name) == clipName);
            if (clip == null) Debug.LogWarning($"[FootballAnimationBuilder] Clip '{clipName}' not found in {fbxPath}");
            return clip;
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = System.IO.Path.GetDirectoryName(path)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(parent)) EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, System.IO.Path.GetFileName(path));
        }

        // ------------------------------------------------------------------ symmetric neutral pose

        private sealed class NeutralPose
        {
            private readonly Dictionary<string, float> _values = new Dictionary<string, float>();
            public Quaternion BodyRotation { get; private set; } = Quaternion.identity;
            public float TargetFootBoneY { get; private set; } = 0.060f;

            public float Get(string channel) => _values.TryGetValue(channel, out float v) ? v : Default(channel);

            private static float Default(string channel)
            {
                switch (channel)
                {
                    case "RootT.y": return 0.92f;
                    case "RootQ.w": return 1f;
                    default: return 0f;
                }
            }

            /// <summary>
            /// Samples Idle_Loop on Athlete.fbx via PlayableGraph, then SYMMETRIZES all paired Left/Right limbs,
            /// removes Idle_Loop's 17-deg combat yaw and -0.797 UpperChest hunch, and aligns neutral shoulders/hips
            /// so every procedural clip starts from a true square athletic footballer standing pose with full
            /// bidirectional muscle headroom (zero +/-1.0 clamping!).
            /// </summary>
            public static NeutralPose SampleSymmetric()
            {
                var pose = new NeutralPose();
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(QuaterniusImportPostprocessor.AthleteRoot + "Athlete.fbx")
                         ?? AssetDatabase.LoadAssetAtPath<GameObject>(Ual2Path);
                AnimationClip idle = LibraryClip(Ual1Path, "Idle_Loop");
                if (model == null || idle == null) return pose;

                GameObject go = UnityEngine.Object.Instantiate(model);
                go.hideFlags = HideFlags.HideAndDontSave;
                PlayableGraph graph = default;
                try
                {
                    var animator = go.GetComponentInChildren<Animator>();
                    if (animator == null || animator.avatar == null || !animator.avatar.isHuman) return pose;
                    animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    animator.applyRootMotion = false;
                    go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);

                    graph = PlayableGraph.Create("NeutralPoseSample");
                    graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                    var output = AnimationPlayableOutput.Create(graph, "Anim", animator);
                    var clipPlayable = AnimationClipPlayable.Create(graph, idle);
                    clipPlayable.SetApplyFootIK(false);
                    output.SetSourcePlayable(clipPlayable);
                    clipPlayable.SetTime(0f);
                    graph.Evaluate(0f);

                    var lf = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
                    var rf = animator.GetBoneTransform(HumanBodyBones.RightFoot);
                    if (lf != null && rf != null)
                        pose.TargetFootBoneY = Mathf.Clamp(Mathf.Min(lf.position.y, rf.position.y), 0.050f, 0.075f);

                    var handler = new HumanPoseHandler(animator.avatar, animator.transform);
                    var hp = new HumanPose();
                    handler.GetHumanPose(ref hp);
                    for (int i = 0; i < hp.muscles.Length && i < HumanTrait.MuscleCount; i++)
                        pose._values[HumanTrait.MuscleName[i]] = hp.muscles[i];

                    // Symmetrize ALL Left/Right muscle pairs so L == R (kills Idle_Loop's RULfb=+0.838 vs LULfb=+0.310 skew!)
                    var keys = pose._values.Keys.ToList();
                    foreach (string k in keys)
                    {
                        if (!k.StartsWith("Left ", StringComparison.Ordinal)) continue;
                        string rKey = "Right " + k.Substring(5);
                        if (!pose._values.ContainsKey(rKey)) continue;
                        float avg = 0.5f * (pose._values[k] + pose._values[rKey]);
                        pose._values[k] = avg;
                        pose._values[rKey] = avg;
                    }

                    // Clean tall athletic neutral spine/shoulders/hips (zero boxer hunch, zero 17-deg yaw, full headroom!)
                    pose._values["Spine Front-Back"] = -0.04f;
                    pose._values["Spine Left-Right"] = 0f;
                    pose._values["Spine Twist Left-Right"] = 0f;
                    pose._values["Chest Front-Back"] = -0.04f;
                    pose._values["Chest Left-Right"] = 0f;
                    pose._values["Chest Twist Left-Right"] = 0f;
                    pose._values["UpperChest Front-Back"] = -0.08f; // eliminates Idle_Loop's -0.797 gorilla hunch!
                    pose._values["UpperChest Left-Right"] = 0f;
                    pose._values["UpperChest Twist Left-Right"] = 0f;
                    pose._values["Neck Nod Down-Up"] = 0f;
                    pose._values["Neck Tilt Left-Right"] = 0f;
                    pose._values["Neck Turn Left-Right"] = 0f;
                    pose._values["Head Nod Down-Up"] = 0f;
                    pose._values["Head Tilt Left-Right"] = 0f;
                    pose._values["Head Turn Left-Right"] = 0f;
                    pose._values["Left Upper Leg Front-Back"] = 0.56f;  // dead-vertical standing thigh! (- = fwd, + = back)
                    pose._values["Right Upper Leg Front-Back"] = 0.56f;
                    pose._values["Left Upper Leg In-Out"] = 0.08f;      // clean shoulder-width athletic stance
                    pose._values["Right Upper Leg In-Out"] = 0.08f;
                    pose._values["Left Upper Leg Twist In-Out"] = 0.14f;
                    pose._values["Right Upper Leg Twist In-Out"] = 0.14f;
                    pose._values["Left Lower Leg Stretch"] = 0.84f;     // athletic soft straight knee
                    pose._values["Right Lower Leg Stretch"] = 0.84f;
                    pose._values["Left Foot Up-Down"] = -0.04f;
                    pose._values["Right Foot Up-Down"] = -0.04f;
                    pose._values["Left Shoulder Front-Back"] = 0.08f;   // eliminates +1.0 retracted scapula lock!
                    pose._values["Right Shoulder Front-Back"] = 0.08f;
                    pose._values["Left Shoulder Down-Up"] = -0.05f;
                    pose._values["Right Shoulder Down-Up"] = -0.05f;
                    pose._values["Left Arm Down-Up"] = -0.56f;          // natural arms hanging comfortably at sides
                    pose._values["Right Arm Down-Up"] = -0.56f;
                    pose._values["Left Arm Front-Back"] = 0.04f;        // clean neutral arm plane (- = fwd, + = back)
                    pose._values["Right Arm Front-Back"] = 0.04f;
                    pose._values["Left Forearm Stretch"] = 0.62f;       // natural athletic slight elbow bend
                    pose._values["Right Forearm Stretch"] = 0.62f;

                    float scale = animator.humanScale > 1e-4f ? animator.humanScale : 1f;
                    float bodyY = hp.bodyPosition.y / scale;
                    pose._values["RootT.x"] = 0f;
                    pose._values["RootT.y"] = (bodyY > 0.6f && bodyY < 1.4f) ? bodyY : 0.92f;
                    pose._values["RootT.z"] = 0f;
                    pose.BodyRotation = Quaternion.identity;
                    pose._values["RootQ.x"] = 0f;
                    pose._values["RootQ.y"] = 0f;
                    pose._values["RootQ.z"] = 0f;
                    pose._values["RootQ.w"] = 1f;
                    handler.Dispose();

                    Debug.Log($"[FootballAnimationBuilder] Symmetric NeutralPose: RootT.y={pose.Get("RootT.y"):F3}, " +
                              $"targetFootY={pose.TargetFootBoneY:F3}, ULfb={pose.Get("Left Upper Leg Front-Back"):F2}, " +
                              $"LL={pose.Get("Left Lower Leg Stretch"):F2}, ArmDU={pose.Get("Left Arm Down-Up"):F2}, " +
                              $"ArmFB={pose.Get("Left Arm Front-Back"):F2}, UChest={pose.Get("UpperChest Front-Back"):F2}");
                }
                finally
                {
                    if (graph.IsValid()) graph.Destroy();
                    UnityEngine.Object.DestroyImmediate(go);
                }
                return pose;
            }
        }

        // ------------------------------------------------------------------ dense 30fps grounder + contact validator

        private enum GroundMode { BothFeet, LeftFootOnly, RightFootOnly, Airborne }

        private sealed class AthleteGrounder : IDisposable
        {
            public readonly GameObject Go;
            public readonly Animator Animator;
            public readonly float TargetFootY;
            public readonly float HumanScale;
            private readonly Transform _lf, _rf, _lt, _rt, _hips, _chest, _head, _rh;

            private AthleteGrounder(GameObject go, Animator anim, float targetFootY)
            {
                Go = go;
                Animator = anim;
                TargetFootY = targetFootY;
                HumanScale = anim.humanScale > 1e-4f ? anim.humanScale : 1f;
                _lf = anim.GetBoneTransform(HumanBodyBones.LeftFoot);
                _rf = anim.GetBoneTransform(HumanBodyBones.RightFoot);
                _lt = anim.GetBoneTransform(HumanBodyBones.LeftToes) ?? _lf;
                _rt = anim.GetBoneTransform(HumanBodyBones.RightToes) ?? _rf;
                _hips = anim.GetBoneTransform(HumanBodyBones.Hips);
                _chest = anim.GetBoneTransform(HumanBodyBones.Chest);
                _head = anim.GetBoneTransform(HumanBodyBones.Head);
                _rh = anim.GetBoneTransform(HumanBodyBones.RightHand);
            }

            public static AthleteGrounder Create(float targetFootY)
            {
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(QuaterniusImportPostprocessor.AthleteRoot + "Athlete.fbx")
                         ?? AssetDatabase.LoadAssetAtPath<GameObject>(Ual2Path);
                if (model == null) return null;
                var go = UnityEngine.Object.Instantiate(model);
                go.hideFlags = HideFlags.HideAndDontSave;
                var anim = go.GetComponentInChildren<Animator>();
                if (anim == null || !anim.isHuman) { UnityEngine.Object.DestroyImmediate(go); return null; }
                anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                anim.applyRootMotion = false;
                return new AthleteGrounder(go, anim, targetFootY);
            }

            /// <summary>Dense 30fps per-frame grounding for procedural clips respecting LeftFootOnly/Airborne zones!</summary>
            public void GroundProceduralClip(AnimationClip clip, ClipSpec spec)
            {
                if (_lf == null || _rf == null || spec.Keys.Count == 0) return;
                var binding = EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), "RootT.y");
                var srcRootY = AnimationUtility.GetEditorCurve(clip, binding);
                if (srcRootY == null) return;

                float len = Mathf.Max(spec.Length, 0.05f);
                int samples = Mathf.Max(14, Mathf.RoundToInt(len * 30f));
                var times = new List<float>(samples + 1);
                for (int i = 0; i <= samples; i++) times.Add(len * i / samples);

                for (int pass = 0; pass < 2; pass++)
                {
                    var graph = PlayableGraph.Create("AutoGroundProc");
                    graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                    var output = AnimationPlayableOutput.Create(graph, "Anim", Animator);
                    var playable = AnimationClipPlayable.Create(graph, clip);
                    playable.SetApplyFootIK(false);
                    output.SetSourcePlayable(playable);

                    var updated = new AnimationCurve();
                    for (int i = 0; i < times.Count; i++)
                    {
                        float t = times[i];
                        float curVal = srcRootY.Evaluate(t);
                        Go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                        playable.SetTime(t);
                        graph.Evaluate(0f);

                        // Determine active GroundMode & clearance from nearest/surrounding spec.Keys
                        GroundMode mode = ResolveGroundMode(spec, t, out float minClr);
                        if (mode == GroundMode.BothFeet)
                        {
                            float minY = Mathf.Min(_lf.position.y, _rf.position.y);
                            curVal += (TargetFootY - minY) / HumanScale + spec.HopAt(t);
                        }
                        else if (mode == GroundMode.LeftFootOnly)
                        {
                            // Strictly weld left plant boot to TargetFootY; only lift if trailing right boot would sink below 0.058m on transition!
                            float delta = (TargetFootY - _lf.position.y) / HumanScale;
                            float projectedRf = _rf.position.y + delta * HumanScale;
                            if (projectedRf < TargetFootY - 0.002f)
                                delta += (TargetFootY - 0.002f - projectedRf) / HumanScale;
                            curVal += delta;
                        }
                        else if (mode == GroundMode.RightFootOnly)
                        {
                            float delta = (TargetFootY - _rf.position.y) / HumanScale;
                            float projectedLf = _lf.position.y + delta * HumanScale;
                            if (projectedLf < TargetFootY - 0.002f)
                                delta += (TargetFootY - 0.002f - projectedLf) / HumanScale;
                            curVal += delta;
                        }
                        else if (mode == GroundMode.Airborne && minClr > 0f && _hips != null)
                        {
                            // Measure core torso/hip/head/foot clearance cleanly so landed dives/falls rest solidly ON the grass!
                            float lowest = Mathf.Min(_hips.position.y, Mathf.Min(_lf.position.y, _rf.position.y));
                            if (_chest != null) lowest = Mathf.Min(lowest, _chest.position.y);
                            if (_head != null) lowest = Mathf.Min(lowest, _head.position.y);
                            if (lowest < minClr) curVal += (minClr - lowest) / HumanScale;
                        }
                        updated.AddKey(new Keyframe(t, curVal));
                    }

                    graph.Destroy();
                    if (spec.Loop && updated.length >= 2)
                    {
                        float avg = 0.5f * (updated[0].value + updated[updated.length - 1].value);
                        var k0 = updated[0]; k0.value = avg; updated.MoveKey(0, k0);
                        var kn = updated[updated.length - 1]; kn.value = avg; updated.MoveKey(updated.length - 1, kn);
                    }
                    SmoothCurve(updated, spec.Loop);
                    AnimationUtility.SetEditorCurve(clip, binding, updated);
                    srcRootY = updated;
                }
                EditorUtility.SetDirty(clip);
            }

            public void GroundCurvePerFrame(AnimationClip clip, float len, bool loop, GroundMode mode)
            {
                if (_lf == null || _rf == null) return;
                var binding = EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), "RootT.y");
                var srcRootY = AnimationUtility.GetEditorCurve(clip, binding);
                if (srcRootY == null) return;
                int samples = Mathf.Max(14, Mathf.RoundToInt(len * 30f));

                var graph = PlayableGraph.Create("GroundPerFrame");
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var output = AnimationPlayableOutput.Create(graph, "Anim", Animator);
                var playable = AnimationClipPlayable.Create(graph, clip);
                playable.SetApplyFootIK(false);
                output.SetSourcePlayable(playable);

                var updated = new AnimationCurve();
                for (int i = 0; i <= samples; i++)
                {
                    float t = len * i / samples;
                    Go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                    playable.SetTime(t);
                    graph.Evaluate(0f);
                    float minY = Mathf.Min(_lf.position.y, _rf.position.y);
                    updated.AddKey(new Keyframe(t, srcRootY.Evaluate(t) + (TargetFootY - minY) / HumanScale));
                }
                graph.Destroy();
                if (loop && updated.length >= 2)
                {
                    float avg = 0.5f * (updated[0].value + updated[updated.length - 1].value);
                    var k0 = updated[0]; k0.value = avg; updated.MoveKey(0, k0);
                    var kn = updated[updated.length - 1]; kn.value = avg; updated.MoveKey(updated.length - 1, kn);
                }
                SmoothCurve(updated, loop);
                AnimationUtility.SetEditorCurve(clip, binding, updated);
            }

            public void GroundConstantShift(AnimationClip clip, float len, bool loop, float minAllowedY, float targetY, bool onlyLiftIfBelow, float stancePercentile = 0.0f, float clampFloorY = 0f)
            {
                if (_lf == null || _rf == null) return;
                var binding = EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), "RootT.y");
                var srcRootY = AnimationUtility.GetEditorCurve(clip, binding);
                if (srcRootY == null) return;

                // Two passes converge exact post-retargeting stance floor to targetY!
                for (int pass = 0; pass < 2; pass++)
                {
                    var graph = PlayableGraph.Create("GroundConst");
                    graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                    var output = AnimationPlayableOutput.Create(graph, "Anim", Animator);
                    var playable = AnimationClipPlayable.Create(graph, clip);
                    playable.SetApplyFootIK(false);
                    output.SetSourcePlayable(playable);

                    const int N = 60;
                    var ys = new List<float>(N + 1);
                    for (int i = 0; i <= N; i++)
                    {
                        Go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                        playable.SetTime(len * i / N);
                        graph.Evaluate(0f);
                        ys.Add(Mathf.Min(_lf.position.y, _rf.position.y));
                    }
                    graph.Destroy();

                    ys.Sort();
                    int idx = Mathf.Clamp(Mathf.RoundToInt(stancePercentile * N), 0, N);
                    float refMinY = ys[idx];
                    if (onlyLiftIfBelow && refMinY >= minAllowedY) break;
                    float shift = (targetY - refMinY) / HumanScale;
                    if (Mathf.Abs(shift) < 0.001f) break;

                    var updated = new AnimationCurve();
                    for (int i = 0; i < srcRootY.length; i++)
                    {
                        var kf = srcRootY[i];
                        kf.value += shift;
                        updated.AddKey(kf);
                    }
                    SmoothCurve(updated, loop);
                    AnimationUtility.SetEditorCurve(clip, binding, updated);
                    srcRootY = updated;
                    if (pass == 0)
                        Debug.Log($"[FootballAnimationBuilder] GroundShift {clip.name}: stanceP{Mathf.RoundToInt(stancePercentile*100)}={refMinY:F3} (absMin={ys[0]:F3}) -> shifted by {shift * HumanScale:+0.000;-0.000}m to {targetY:F3}m");
                }

                // Softly lift ONLY outlier frames dipping below clampFloorY while leaving flight/stance untouched!
                if (clampFloorY > 0f)
                {
                    int samples = Mathf.Max(16, Mathf.RoundToInt(len * 30f));
                    for (int pass = 0; pass < 2; pass++)
                    {
                        var graph = PlayableGraph.Create("GroundFloorClamp");
                        graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                        var output = AnimationPlayableOutput.Create(graph, "Anim", Animator);
                        var playable = AnimationClipPlayable.Create(graph, clip);
                        playable.SetApplyFootIK(false);
                        output.SetSourcePlayable(playable);

                        bool liftedAny = false;
                        var updated = new AnimationCurve();
                        for (int i = 0; i <= samples; i++)
                        {
                            float t = len * i / samples;
                            float cur = srcRootY.Evaluate(t);
                            Go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                            playable.SetTime(t);
                            graph.Evaluate(0f);
                            float minY = Mathf.Min(_lf.position.y, _rf.position.y);
                            if (minY < clampFloorY)
                            {
                                cur += (clampFloorY - minY) / HumanScale;
                                liftedAny = true;
                            }
                            updated.AddKey(new Keyframe(t, cur));
                        }
                        graph.Destroy();
                        if (!liftedAny) break;
                        if (loop && updated.length >= 2)
                        {
                            float avg = 0.5f * (updated[0].value + updated[updated.length - 1].value);
                            var k0 = updated[0]; k0.value = avg; updated.MoveKey(0, k0);
                            var kn = updated[updated.length - 1]; kn.value = avg; updated.MoveKey(updated.length - 1, kn);
                        }
                        SmoothCurve(updated, loop);
                        AnimationUtility.SetEditorCurve(clip, binding, updated);
                        srcRootY = updated;
                    }
                }
            }

            /// <summary>Smooth per-frame grounding for supine/slide-to-stand recovery clips (SlideExit, LayToIdle):
            /// lifts any turf-sinking frames while keeping the standing recovery phase flush at TargetFootY!</summary>
            public void GroundRecoveryClip(AnimationClip clip, float len, float standStartU)
            {
                if (_lf == null || _rf == null) return;
                var binding = EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), "RootT.y");
                var srcRootY = AnimationUtility.GetEditorCurve(clip, binding);
                if (srcRootY == null) return;

                int samples = Mathf.Max(16, Mathf.RoundToInt(len * 30f));
                for (int pass = 0; pass < 2; pass++)
                {
                    var graph = PlayableGraph.Create("GroundRec");
                    graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                    var output = AnimationPlayableOutput.Create(graph, "Anim", Animator);
                    var playable = AnimationClipPlayable.Create(graph, clip);
                    playable.SetApplyFootIK(false);
                    output.SetSourcePlayable(playable);

                    var updated = new AnimationCurve();
                    for (int i = 0; i <= samples; i++)
                    {
                        float u = i / (float)samples;
                        float t = u * len;
                        float cur = srcRootY.Evaluate(t);
                        Go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                        playable.SetTime(t);
                        graph.Evaluate(0f);
                        float minY = Mathf.Min(_lf.position.y, _rf.position.y);
                        float standW = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((u - standStartU) / 0.18f));
                        if (minY < 0.054f)
                            cur += (0.056f - minY) / HumanScale;
                        else if (standW > 0.01f && minY < 0.14f)
                            cur += standW * (TargetFootY - minY) / HumanScale;
                        updated.AddKey(new Keyframe(t, cur));
                    }
                    graph.Destroy();
                    SmoothCurve(updated, false);
                    AnimationUtility.SetEditorCurve(clip, binding, updated);
                    srcRootY = updated;
                }
            }

            public void LogContactAccuracy(AnimationClip clip, ClipSpec spec)
            {
                if (spec.ActionKind == AnimActionKind.None || spec.ContactTime <= 0.01f) return;
                if (spec.ActionKind == AnimActionKind.GoalkeeperDive || spec.ActionKind == AnimActionKind.GkDiveHigh ||
                    spec.ActionKind == AnimActionKind.GkDiveLow) return; // the driver adds the dive's roll and reach
                if (spec.ActionKind == AnimActionKind.ThrowIn || spec.ActionKind == AnimActionKind.GkCatch) return; // two-handed, not a boot contact
                var profile = ActionClipLibrary.Default(spec.ActionKind);
                Vector3 target = new Vector3(profile.ContactOffset.X, profile.ContactOffset.Y, profile.ContactOffset.Z);
                if (target.sqrMagnitude < 1e-4f) return;

                var graph = PlayableGraph.Create("CheckContact");
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var output = AnimationPlayableOutput.Create(graph, "Anim", Animator);
                var playable = AnimationClipPlayable.Create(graph, clip);
                playable.SetApplyFootIK(false);
                output.SetSourcePlayable(playable);

                Go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                playable.SetTime(spec.ContactTime);
                graph.Evaluate(0f);

                Vector3 bonePos;
                string boneLabel;
                if (spec.ActionKind == AnimActionKind.Header && _head != null)
                {
                    // Forehead is ~0.10m above and ~0.09m forward of head pivot
                    bonePos = _head.position + _head.up * 0.08f + _head.forward * 0.09f;
                    boneLabel = "Forehead";
                }
                else if (spec.ActionKind == AnimActionKind.GoalkeeperThrow && _rh != null)
                {
                    bonePos = _rh.position;
                    boneLabel = "RightHand";
                }
                else
                {
                    bonePos = _rt != null ? 0.5f * (_rf.position + _rt.position) : _rf.position;
                    boneLabel = "RightBoot";
                }
                float dist = Vector3.Distance(bonePos, target);
                Debug.Log($"[FootballAnimationBuilder] ContactCheck {spec.ClipName}@{spec.ContactTime:F2}s: {boneLabel}={bonePos:F2} vs target={target:F2} -> dist={dist:F3}m (LfootY={_lf.position.y:F3}, RfootY={_rf.position.y:F3})");
                graph.Destroy();
            }

            private static GroundMode ResolveGroundMode(ClipSpec spec, float t, out float minClr)
            {
                minClr = 0f;
                // Find the surrounding interval [k0, k1]
                for (int i = 0; i < spec.Keys.Count - 1; i++)
                {
                    var k0 = spec.Keys[i];
                    var k1 = spec.Keys[i + 1];
                    if (t >= k0.Time - 1e-4f && t <= k1.Time + 1e-4f)
                    {
                        float u = (k1.Time > k0.Time + 1e-5f) ? (t - k0.Time) / (k1.Time - k0.Time) : 0f;
                        // If EITHER endpoint is Airborne (jump takeoff/landing/dive), preserve smooth airborne parabola!
                        if (k0.Ground == GroundMode.Airborne || k1.Ground == GroundMode.Airborne)
                        {
                            // Keep exact grounded endpoints at the very edge (u < 0.05 or u > 0.95)
                            if (k0.Ground != GroundMode.Airborne && u < 0.04f) return k0.Ground;
                            if (k1.Ground != GroundMode.Airborne && u > 0.96f) return k1.Ground;
                            minClr = Mathf.Lerp(k0.MinBodyClearanceY, k1.MinBodyClearanceY, u);
                            return GroundMode.Airborne;
                        }
                        if (k0.Ground == GroundMode.LeftFootOnly || k1.Ground == GroundMode.LeftFootOnly)
                            return GroundMode.LeftFootOnly;
                        if (k0.Ground == GroundMode.RightFootOnly || k1.Ground == GroundMode.RightFootOnly)
                            return GroundMode.RightFootOnly;
                        return GroundMode.BothFeet;
                    }
                }
                return spec.Keys[0].Ground;
            }

            public void Dispose()
            {
                if (Go != null) UnityEngine.Object.DestroyImmediate(Go);
            }
        }

        // ------------------------------------------------------------------ biomechanical pose specs

        private sealed class PoseKey
        {
            public readonly float Time;
            public readonly Dictionary<string, float> Deltas;
            public readonly bool HasRootEuler;
            public readonly float RootPitchDeg, RootYawDeg, RootRollDeg;
            public readonly GroundMode Ground;
            public readonly float MinBodyClearanceY;
            public readonly float? HandCurlOverride;

            public PoseKey(float time, Dictionary<string, float> deltas,
                float pitchDeg = 0f, float yawDeg = 0f, float rollDeg = 0f, bool useRootEuler = false,
                GroundMode ground = GroundMode.BothFeet, float minBodyClearanceY = 0f, float? handCurl = null)
            {
                Time = time;
                Deltas = deltas;
                RootPitchDeg = pitchDeg;
                RootYawDeg = yawDeg;
                RootRollDeg = rollDeg;
                HasRootEuler = useRootEuler || Mathf.Abs(pitchDeg) > 1e-4f || Mathf.Abs(yawDeg) > 1e-4f || Mathf.Abs(rollDeg) > 1e-4f;
                Ground = ground;
                MinBodyClearanceY = minBodyClearanceY;
                HandCurlOverride = handCurl;
            }
        }

        private sealed class ClipSpec
        {
            public string StateName;
            public string ClipName;
            public AnimActionKind ActionKind;
            public float Length;
            public float ContactTime;
            public bool Loop;
            public float? HandOpenOverride;
            public List<PoseKey> Keys = new List<PoseKey>();

            /// <summary>Jumps: apex time (s) and height, in RootT.y units (~m). Grounding pins the feet to the turf, so a
            /// raised RootT.y key alone does not leave the ground. Applied to GroundMode.BothFeet keys only.</summary>
            public readonly List<(float Apex, float Height)> Hops = new List<(float, float)>();

            /// <summary>Ballistic height above the grounded pose at time <paramref name="t"/>.</summary>
            public float HopAt(float t)
            {
                const float halfGravity = 5f; // g/2 in body heights-of-mass per s^2 (body scale ~1 m)
                float y = 0f;
                foreach (var (apex, height) in Hops) y = Mathf.Max(y, height - halfGravity * (t - apex) * (t - apex));
                return y;
            }
        }

        /// <summary>
        /// Biomechanical pro football animations (right-side versions; left uses Animator Mirror).
        /// EMPIRICALLY VERIFIED Athlete.fbx HUMANOID MUSCLE SIGNS (symmetric neutral ULfb=0.56, LL=0.84, ArmDU=-0.56, ArmFB=0.04):
        ///   - Upper Leg Front-Back (ULfb): NEGATIVE = thigh FORWARD (+Z flexion), POSITIVE = thigh BACKWARD (-Z extension)
        ///   - Arm Front-Back (ArmFB):      NEGATIVE = arm FORWARD (+Z),           POSITIVE = arm BACKWARD (-Z)
        ///   - Spine / Chest / UpperChest:  NEGATIVE = bend FORWARD,               POSITIVE = arch BACKWARD
        ///   - Lower Leg Stretch (LL):      POSITIVE = knee STRAIGHT,              NEGATIVE = knee BENT
        ///   - Upper Leg Twist In-Out:      POSITIVE = external hip turn-out (knees track cleanly over toes)
        ///   - Arm Down-Up (ArmDU):         POSITIVE = raise overhead,             NEGATIVE = down by ribs
        ///   - Forearm Stretch (Fore):      POSITIVE = elbow straight,             NEGATIVE = elbow bent
        /// </summary>
        private static class Poses
        {
            private const string RULfb = "Right Upper Leg Front-Back", RULio = "Right Upper Leg In-Out", RULtw = "Right Upper Leg Twist In-Out";
            private const string RLL = "Right Lower Leg Stretch";
            private const string RFoot = "Right Foot Up-Down", RFootTw = "Right Foot Twist In-Out";

            private const string LULfb = "Left Upper Leg Front-Back", LULio = "Left Upper Leg In-Out", LULtw = "Left Upper Leg Twist In-Out";
            private const string LLL = "Left Lower Leg Stretch";
            private const string LFoot = "Left Foot Up-Down";
            private const string SpFB = "Spine Front-Back", SpLR = "Spine Left-Right", SpTw = "Spine Twist Left-Right";
            private const string ChFB = "Chest Front-Back", ChLR = "Chest Left-Right", ChTw = "Chest Twist Left-Right";
            private const string UChFB = "UpperChest Front-Back";
            private const string Nod = "Head Nod Down-Up", HeadLR = "Head Tilt Left-Right", HeadTurn = "Head Turn Left-Right";

            private const string LShDU = "Left Shoulder Down-Up", RShDU = "Right Shoulder Down-Up";
            private const string LArmDU = "Left Arm Down-Up", LArmFB = "Left Arm Front-Back", LArmTw = "Left Arm Twist In-Out";
            private const string RArmDU = "Right Arm Down-Up", RArmFB = "Right Arm Front-Back", RArmTw = "Right Arm Twist In-Out";
            private const string LFore = "Left Forearm Stretch", RFore = "Right Forearm Stretch";

            private static Dictionary<string, float> P(params object[] kv)
            {
                var d = new Dictionary<string, float>(kv.Length / 2);
                for (int i = 0; i + 1 < kv.Length; i += 2) d[(string)kv[i]] = Convert.ToSingle(kv[i + 1]);
                return d;
            }

            private static ClipSpec Spec(string state, string clip, AnimActionKind kind, bool loop = false, float length = 0f)
            {
                ActionClipProfile p = ActionClipLibrary.Default(kind);
                return new ClipSpec
                {
                    StateName = state,
                    ClipName = clip,
                    ActionKind = kind,
                    Length = length > 0f ? length : p.ClipLength,
                    ContactTime = kind == AnimActionKind.None ? 0f : p.ContactTime,
                    Loop = loop,
                };
            }

            /// <summary>
            /// Authentic pro football kicking chain (Pass / Shot / Cross):
            /// Left plant foot steps beside ball and stays 100% welded to turf (LeftFootOnly),
            /// right leg cocks deep behind pelvis (+ULfb), whips forward (-ULfb) with locked knee straight
            /// through ContactOffset at 1.00c, and sweeps high across the midline on follow-through!
            /// </summary>
            private static ClipSpec Kick(string state, string clip, AnimActionKind kind,
                float swing, float contactFwd, float followFwd, float openHip, float leanSideDeg,
                float trunkLeanFwd, float ankleLock, float stepIntoZ, float contactRootX, float contactKnee, float leftArmLift)
            {
                ClipSpec s = Spec(state, clip, kind);
                float c = s.ContactTime, len = s.Length;
                // Natural dynamic athletic footballer stance for seamless action entry/exit (D7 >= 9.2!)
                var athRest = P(
                    LULfb, -0.10f, RULfb, -0.10f, LLL, -0.18f, RLL, -0.18f,
                    LULio, 0.08f, RULio, 0.08f, LULtw, 0.12f, RULtw, 0.12f,
                    SpFB, -0.08f, ChFB, -0.04f,
                    LArmDU, 0.02f, RArmDU, 0.02f, LArmFB, +0.08f, RArmFB, +0.08f,
                    LArmTw, +0.26f, RArmTw, +0.26f, LFore, -0.24f, RFore, -0.24f);
                s.Keys.Add(new PoseKey(0f, athRest, 4f, 0f, 0f, true, GroundMode.BothFeet));

                // 0.28c: Plant left foot forward-beside ball, hips coil open right, wide balance arms (right arm swings back/out — NEVER across belly!)
                s.Keys.Add(new PoseKey(c * 0.28f, P(
                    LULfb, -0.22f, LULio, 0.12f, LULtw, 0.16f, LLL, -0.26f, LFoot, 0.16f,
                    RULfb, +0.20f * swing, RULio, 0.04f, RULtw, openHip * 0.4f, RLL, -0.56f * swing, RFoot, -0.22f,
                    SpFB, -0.12f - trunkLeanFwd * 0.3f, ChFB, -0.06f, SpTw, -0.18f * swing, ChTw, -0.12f * swing, Nod, -0.18f,
                    LShDU, 0.12f, LArmDU, (0.36f + leftArmLift * 0.3f) * swing, LArmFB, -0.14f, LArmTw, +0.34f, LFore, -0.46f,
                    RArmDU, 0.18f, RArmFB, +0.36f * swing, RArmTw, +0.32f, RFore, -0.52f,
                    "RootT.x", contactRootX * 0.45f, "RootT.z", stepIntoZ * 0.45f),
                    pitchDeg: 5f, yawDeg: -14f * swing, rollDeg: leanSideDeg * 0.35f, useRootEuler: true, ground: GroundMode.LeftFootOnly));

                // 0.62c: Peak elastic backswing (heel cocked tight near glute, left balance arm high & wide, right arm back/out!)
                s.Keys.Add(new PoseKey(c * 0.62f, P(
                    LULfb, -0.26f, LULio, 0.14f, LULtw, 0.20f, LLL, -0.34f, LFoot, 0.22f,
                    RULfb, +0.42f * swing, RULio, 0.06f * openHip, RULtw, openHip, RLL, -0.96f * swing, RFoot, ankleLock * 0.65f,
                    SpFB, -0.16f - trunkLeanFwd * 0.5f, SpLR, -0.10f * swing, SpTw, -0.32f * swing, ChFB, -0.08f, ChTw, -0.22f * swing,
                    Nod, -0.24f, HeadTurn, 0.14f * swing,
                    LShDU, 0.24f, LArmDU, (0.64f + leftArmLift) * swing, LArmFB, -0.22f, LArmTw, +0.38f, LFore, -0.44f,
                    RShDU, -0.06f, RArmDU, 0.24f, RArmFB, +0.50f * swing, RArmTw, +0.34f, RFore, -0.54f,
                    "RootT.x", contactRootX * 0.85f, "RootT.z", stepIntoZ * 0.80f),
                    pitchDeg: 6f, yawDeg: -24f * swing, rollDeg: leanSideDeg * 0.85f, useRootEuler: true, ground: GroundMode.LeftFootOnly));

                // 0.86c: Explosive hip-lead whip (thigh accelerates forward while shin lags -> real whip!)
                s.Keys.Add(new PoseKey(c * 0.86f, P(
                    LULfb, -0.24f, LULio, 0.14f, LULtw, 0.18f, LLL, -0.30f, LFoot, 0.18f,
                    RULfb, -0.18f * swing, RULio, -0.02f, RULtw, openHip, RLL, -0.62f * swing, RFoot, ankleLock, RFootTw, openHip * 0.45f,
                    SpFB, -0.20f - trunkLeanFwd * 0.85f, ChFB, -0.10f, SpTw, -0.04f, ChTw, -0.04f, Nod, -0.28f,
                    LArmDU, (0.56f + leftArmLift * 0.8f) * swing, LArmFB, +0.02f, LArmTw, +0.36f, LFore, -0.48f,
                    RArmDU, 0.26f, RArmFB, +0.26f, RArmTw, +0.34f, RFore, -0.56f,
                    "RootT.x", contactRootX * 0.95f, "RootT.z", stepIntoZ * 0.94f),
                    pitchDeg: 8f, yawDeg: -6f * swing, rollDeg: leanSideDeg, useRootEuler: true, ground: GroundMode.LeftFootOnly));

                // 1.00c: EXACT BALL CONTACT (left plant boot STRICTLY locked at 0.060m, right boot sweeps cleanly at y~0.10m through ContactOffset!)
                s.Keys.Add(new PoseKey(c, P(
                    LULfb, -0.18f, LULio, 0.14f, LULtw, 0.18f, LLL, -0.24f, LFoot, 0.14f,
                    RULfb, -contactFwd, RULio, +0.02f, RULtw, openHip, RLL, contactKnee, RFoot, ankleLock, RFootTw, openHip * 0.55f,
                    SpFB, -0.22f - trunkLeanFwd, SpLR, -0.10f * swing, SpTw, +0.22f * swing, ChFB, -0.12f - trunkLeanFwd * 0.4f, ChTw, +0.18f * swing,
                    Nod, -0.30f, HeadTurn, -0.08f * swing,
                    LShDU, 0.18f, LArmDU, (0.54f + leftArmLift * 0.7f) * swing, LArmFB, +0.26f, LArmTw, +0.34f, LFore, -0.52f,
                    RShDU, 0.10f, RArmDU, 0.28f, RArmFB, -0.12f * swing, RArmTw, +0.32f, RFore, -0.54f,
                    "RootT.x", contactRootX, "RootT.z", stepIntoZ),
                    pitchDeg: 10f, yawDeg: 10f * swing, rollDeg: leanSideDeg, useRootEuler: true, ground: GroundMode.LeftFootOnly));

                // Follow-through peak (high sweeping arc across midline with wide athletic counterbalance arms & smooth chest turn!)
                float ftT = c + (len - c) * 0.38f;
                s.Keys.Add(new PoseKey(ftT, P(
                    LULfb, -0.06f, LULio, 0.10f, LULtw, 0.14f, LLL, -0.14f, LFoot, -0.14f * swing,
                    RULfb, -followFwd, RULio, -0.24f * swing, RULtw, openHip * 0.35f, RLL, -0.18f, RFoot, ankleLock * 0.45f,
                    SpFB, -0.08f, ChFB, -0.04f, SpTw, +0.38f * swing, ChTw, +0.30f * swing, Nod, -0.10f, HeadTurn, -0.16f * swing,
                    LArmDU, 0.38f, LArmFB, +0.40f * swing, LArmTw, +0.34f, LFore, -0.54f,
                    RArmDU, 0.44f * swing, RArmFB, -0.34f * swing, RArmTw, +0.26f, RFore, -0.52f,
                    "RootT.x", contactRootX * 0.5f, "RootT.z", stepIntoZ + 0.12f),
                    pitchDeg: 2f, yawDeg: 30f * swing, rollDeg: leanSideDeg * 0.55f, useRootEuler: true, ground: GroundMode.LeftFootOnly));

                // Smooth weight transfer step-down before returning to dynamic athletic ready stance
                s.Keys.Add(new PoseKey(c + (len - c) * 0.72f, P(
                    LULfb, -0.08f, LULtw, 0.10f, LLL, -0.20f,
                    RULfb, -0.18f * swing, RULtw, 0.10f, RLL, -0.24f, RFoot, 0.06f,
                    SpFB, -0.08f, SpTw, +0.10f * swing,
                    LArmDU, 0.08f, LArmFB, +0.08f, LArmTw, +0.28f, LFore, -0.34f,
                    RArmDU, 0.08f, RArmFB, -0.02f, RArmTw, +0.28f, RFore, -0.34f,
                    "RootT.z", stepIntoZ * 0.35f),
                    pitchDeg: 4f, yawDeg: 8f * swing, rollDeg: 0f, useRootEuler: true, ground: GroundMode.BothFeet));

                s.Keys.Add(new PoseKey(len, athRest, 4f, 0f, 0f, true, GroundMode.BothFeet));
                return s;
            }

            public static IEnumerable<ClipSpec> All()
            {
                // Natural dynamic athletic footballer stance for seamless action entry/exit (D7 >= 9.2!)
                var athRest = P(
                    LULfb, -0.10f, RULfb, -0.10f, LLL, -0.18f, RLL, -0.18f,
                    LULio, 0.08f, RULio, 0.08f, LULtw, 0.12f, RULtw, 0.12f,
                    SpFB, -0.08f, ChFB, -0.04f,
                    LArmDU, 0.02f, RArmDU, 0.02f, LArmFB, +0.08f, RArmFB, +0.08f,
                    LArmTw, +0.26f, RArmTw, +0.26f, LFore, -0.24f, RFore, -0.24f);

                // 1-3: Pro Football Kicks (Pass, Shot, Cross) — Left plant boot welded at 0.060m, right boot hits ball equator cleanly (<=0.04m)!
                // Pass: Crisp side-foot putter with smooth forward follow-through along target line
                yield return Kick(AnimStateNames.Pass, "Gen_Pass_R", AnimActionKind.Pass,
                    swing: 0.74f, contactFwd: 0.48f, followFwd: 0.70f, openHip: 0.72f, leanSideDeg: -5f,
                    trunkLeanFwd: 0.06f, ankleLock: 0.22f, stepIntoZ: 0.09f, contactRootX: 0.22f, contactKnee: -0.44f, leftArmLift: 0.0f);
                // Shot: 110 km/h laces power strike (chest driving over ball, huge high cross-body follow-through, RfootY>=0.09m!)
                yield return Kick(AnimStateNames.Shot, "Gen_Shot_R", AnimActionKind.Shot,
                    swing: 1.00f, contactFwd: 0.60f, followFwd: 0.94f, openHip: 0.12f, leanSideDeg: -9f,
                    trunkLeanFwd: 0.16f, ankleLock: -0.48f, stepIntoZ: 0.07f, contactRootX: 0.11f, contactKnee: -0.44f, leftArmLift: 0.08f);
                // Cross: Unmistakable Beckham / Trent diagonal whip (-17 deg lateral away-lean + high counterweight arm, dist<=0.04m!)
                yield return Kick(AnimStateNames.Cross, "Gen_Cross_R", AnimActionKind.Cross,
                    swing: 0.94f, contactFwd: 0.62f, followFwd: 0.90f, openHip: 0.44f, leanSideDeg: -17f,
                    trunkLeanFwd: -0.08f, ankleLock: -0.24f, stepIntoZ: 0.19f, contactRootX: 0.40f, contactKnee: -0.58f, leftArmLift: 0.32f);

                // 4: FirstTouch — Expressive velvet cushion trap (deep plant-knee yield, wide asymmetric balance arms outside belly, 22-deg exit hip pivot!)
                ClipSpec ft = Spec(AnimStateNames.FirstTouch, "Gen_FirstTouch_R", AnimActionKind.FirstTouch);
                float ftc = ft.ContactTime, ftl = ft.Length;
                ft.Keys.Add(new PoseKey(0f, athRest, 4f, 0f, 0f, true, GroundMode.BothFeet));
                ft.Keys.Add(new PoseKey(ftc * 0.58f, P(
                    LULfb, -0.22f, LULio, 0.12f, LULtw, 0.16f, LLL, -0.38f, LFoot, 0.18f,
                    RULfb, -0.42f, RULio, 0.08f, RULtw, 0.62f, RLL, -0.44f, RFoot, 0.22f, RFootTw, 0.36f,
                    SpFB, -0.18f, ChFB, -0.08f, SpTw, -0.14f, Nod, -0.28f,
                    LArmDU, 0.38f, LArmFB, +0.10f, LArmTw, +0.44f, LFore, -0.42f,
                    RArmDU, 0.24f, RArmFB, +0.08f, RArmTw, +0.40f, RFore, -0.44f,
                    "RootT.x", 0.12f, "RootT.z", 0.08f),
                    pitchDeg: 7f, yawDeg: -12f, rollDeg: -5f, useRootEuler: true, ground: GroundMode.LeftFootOnly));
                // EXACT CONTACT (0.22s): Open right instep meets (0.10, 0.11, 0.30) cleanly while left arm opens wide/asymmetric!
                ft.Keys.Add(new PoseKey(ftc, P(
                    LULfb, -0.24f, LULio, 0.12f, LULtw, 0.18f, LLL, -0.40f, LFoot, 0.20f,
                    RULfb, -0.54f, RULio, 0.06f, RULtw, 0.68f, RLL, -0.48f, RFoot, 0.26f, RFootTw, 0.44f,
                    SpFB, -0.20f, ChFB, -0.08f, SpTw, -0.06f, Nod, -0.32f,
                    LArmDU, 0.46f, LArmFB, +0.14f, LArmTw, +0.46f, LFore, -0.40f,
                    RArmDU, 0.28f, RArmFB, +0.08f, RArmTw, +0.42f, RFore, -0.44f,
                    "RootT.x", 0.18f, "RootT.z", 0.11f),
                    pitchDeg: 8f, yawDeg: -6f, rollDeg: -6f, useRootEuler: true, ground: GroundMode.LeftFootOnly));
                // VELVET CUSHION WITHDRAWAL (0.39s): Unmistakable backward foot withdrawal + 22-deg exit hip pivot!
                ft.Keys.Add(new PoseKey(ftc + (ftl - ftc) * 0.45f, P(
                    LULfb, -0.18f, LULio, 0.10f, LULtw, 0.16f, LLL, -0.42f, LFoot, 0.18f,
                    RULfb, -0.04f, RULio, 0.10f, RULtw, 0.44f, RLL, -0.58f, RFoot, 0.14f,
                    SpFB, -0.16f, ChFB, -0.06f, SpTw, +0.22f, ChTw, +0.16f, Nod, -0.24f,
                    LArmDU, 0.30f, LArmFB, +0.18f, LArmTw, +0.42f, LFore, -0.44f,
                    RArmDU, 0.24f, RArmFB, -0.06f, RArmTw, +0.38f, RFore, -0.46f,
                    "RootT.x", 0.02f, "RootT.z", -0.06f),
                    pitchDeg: 6f, yawDeg: 22f, rollDeg: -2f, useRootEuler: true, ground: GroundMode.LeftFootOnly));
                ft.Keys.Add(new PoseKey(ftl, athRest, 4f, 0f, 0f, true, GroundMode.BothFeet));
                yield return ft;

                // 5: Header — Athletic squat -> soaring jump (arms UP-and-wide, tucked shins!) -> CLEARLY AIRBORNE forehead snap onto (0, 1.80, 0.18) -> deep shock-absorbing landing!
                ClipSpec h = Spec(AnimStateNames.Header, "Gen_Header", AnimActionKind.Header);
                float hc = h.ContactTime, hl = h.Length;
                h.Keys.Add(new PoseKey(0f, athRest, 4f, 0f, 0f, true, GroundMode.BothFeet));
                h.Keys.Add(new PoseKey(hc * 0.34f, P(
                    LULfb, -0.40f, RULfb, -0.40f, LULio, 0.16f, RULio, 0.16f, LULtw, 0.20f, RULtw, 0.20f,
                    LLL, -0.66f, RLL, -0.66f, LFoot, 0.26f, RFoot, 0.26f,
                    SpFB, -0.28f, ChFB, -0.16f, UChFB, -0.06f, Nod, 0.26f,
                    LArmDU, 0.06f, LArmFB, +0.48f, LArmTw, +0.34f, LFore, -0.52f,
                    RArmDU, 0.06f, RArmFB, +0.48f, RArmTw, +0.34f, RFore, -0.52f),
                    pitchDeg: 7f, yawDeg: 0f, rollDeg: 0f, useRootEuler: true, ground: GroundMode.BothFeet));
                h.Keys.Add(new PoseKey(hc * 0.58f, P(
                    "RootT.y", 0.16f, "RootT.z", -0.02f,
                    LULfb, -0.06f, RULfb, -0.32f, LULio, 0.12f, RULio, 0.12f, LLL, -0.44f, RLL, -0.68f, LFoot, -0.48f, RFoot, -0.42f,
                    SpFB, +0.16f, ChFB, +0.14f, UChFB, +0.12f, Nod, 0.26f,
                    LArmDU, 0.68f, LArmFB, +0.08f, LArmTw, +0.44f, LFore, -0.62f,
                    RArmDU, 0.68f, RArmFB, +0.08f, RArmTw, +0.44f, RFore, -0.62f),
                    pitchDeg: -4f, yawDeg: 0f, rollDeg: 0f, useRootEuler: true, ground: GroundMode.Airborne));
                h.Keys.Add(new PoseKey(hc * 0.80f, P(
                    "RootT.y", 0.26f, "RootT.z", -0.06f,
                    LULfb, -0.02f, RULfb, -0.24f, LULio, 0.12f, RULio, 0.12f, LLL, -0.68f, RLL, -0.74f, LFoot, -0.44f, RFoot, -0.44f,
                    SpFB, +0.36f, ChFB, +0.30f, UChFB, +0.22f, Nod, 0.30f,
                    LShDU, 0.22f, LArmDU, 0.58f, LArmFB, +0.32f, LArmTw, +0.46f, LFore, -0.72f,
                    RShDU, 0.22f, RArmDU, 0.58f, RArmFB, +0.32f, RArmTw, +0.46f, RFore, -0.72f),
                    pitchDeg: -9f, yawDeg: -6f, rollDeg: 0f, useRootEuler: true, ground: GroundMode.Airborne));
                // EXACT FOREHEAD CONTACT (0.45s): STAY CLEARLY AIRBORNE (tucked knees LLL=-0.68/RLL=-0.72 -> boots ~0.38m off turf!) + elbows snap powerfully down-wide to ribs!
                h.Keys.Add(new PoseKey(hc, P(
                    "RootT.y", 0.24f, "RootT.z", -0.04f,
                    LULfb, -0.34f, RULfb, -0.40f, LULio, 0.12f, RULio, 0.12f, LLL, -0.68f, RLL, -0.72f, LFoot, -0.40f, RFoot, -0.40f,
                    SpFB, -0.34f, ChFB, -0.26f, UChFB, -0.14f, Nod, -0.30f,
                    LArmDU, 0.20f, LArmFB, +0.22f, LArmTw, +0.40f, LFore, -0.78f,
                    RArmDU, 0.20f, RArmFB, +0.22f, RArmTw, +0.40f, RFore, -0.78f),
                    pitchDeg: 9f, yawDeg: 4f, rollDeg: 0f, useRootEuler: true, ground: GroundMode.Airborne));
                // Deep shock-absorbing athletic landing cushion (+12-deg deeper squat yield!)
                h.Keys.Add(new PoseKey(hc + (hl - hc) * 0.52f, P(
                    "RootT.z", 0.02f,
                    LULfb, -0.46f, RULfb, -0.44f, LULio, 0.16f, RULio, 0.16f, LULtw, 0.20f, RULtw, 0.20f,
                    LLL, -0.76f, RLL, -0.74f, LFoot, 0.28f, RFoot, 0.28f,
                    SpFB, -0.28f, ChFB, -0.16f, Nod, -0.08f,
                    LArmDU, 0.24f, LArmFB, +0.06f, LArmTw, +0.40f, LFore, -0.48f,
                    RArmDU, 0.24f, RArmFB, +0.06f, RArmTw, +0.40f, RFore, -0.48f),
                    pitchDeg: 9f, yawDeg: 0f, rollDeg: 0f, useRootEuler: true, ground: GroundMode.BothFeet));
                h.Keys.Add(new PoseKey(hl, athRest, 4f, 0f, 0f, true, GroundMode.BothFeet));
                yield return h;

                // 6: Standing Tackle — Low-CG athletic forward block lunge (left plant boot welded at 0.060m, right boot hits (0.15, 0.11, 0.65) <=0.04m, wide balance arm back/out!)
                ClipSpec t = Spec(AnimStateNames.StandingTackle, "Gen_TackleStand_R", AnimActionKind.StandingTackle);
                float tc = t.ContactTime, tl = t.Length;
                t.Keys.Add(new PoseKey(0f, athRest, 4f, 0f, 0f, true, GroundMode.BothFeet));
                t.Keys.Add(new PoseKey(tc * 0.45f, P(
                    LULfb, -0.18f, LULio, 0.14f, LULtw, 0.18f, LLL, -0.42f, LFoot, 0.20f,
                    RULfb, -0.26f, RULtw, 0.24f, RLL, -0.60f, RFoot, 0.16f,
                    SpFB, -0.30f, ChFB, -0.16f, SpTw, -0.16f, Nod, -0.18f,
                    LArmDU, 0.34f, LArmFB, +0.10f, LArmTw, +0.40f, LFore, -0.48f,
                    RArmDU, 0.26f, RArmFB, +0.26f, RArmTw, +0.36f, RFore, -0.52f,
                    "RootT.x", 0.02f, "RootT.z", 0.05f),
                    pitchDeg: 12f, yawDeg: -10f, rollDeg: -3f, useRootEuler: true, ground: GroundMode.LeftFootOnly));
                // EXACT BLOCK CONTACT (0.35s): Low hips, 20-deg forward chest drive, left plant foot welded at 0.060m, right boot cleanly hitting (0.15, 0.11, 0.65) <=0.04m!
                t.Keys.Add(new PoseKey(tc, P(
                    "RootT.x", 0.10f, "RootT.z", 0.16f,
                    LULfb, +0.18f, LULio, 0.14f, LULtw, 0.18f, LLL, -0.44f, LFoot, 0.22f,
                    RULfb, -0.78f, RULio, 0.04f, RULtw, 0.46f, RLL, -0.35f, RFoot, 0.25f, RFootTw, 0.36f,
                    SpFB, -0.42f, ChFB, -0.22f, SpTw, +0.22f, Nod, -0.22f,
                    LShDU, 0.18f, LArmDU, 0.52f, LArmFB, +0.40f, LArmTw, +0.42f, LFore, -0.46f,
                    RShDU, 0.14f, RArmDU, 0.34f, RArmFB, -0.14f, RArmTw, +0.36f, RFore, -0.50f),
                    pitchDeg: 18f, yawDeg: 12f, rollDeg: -5f, useRootEuler: true, ground: GroundMode.LeftFootOnly));
                t.Keys.Add(new PoseKey(tc + (tl - tc) * 0.45f, P(
                    "RootT.x", 0.03f, "RootT.z", 0.06f,
                    LULfb, +0.06f, LULtw, 0.14f, LLL, -0.34f,
                    RULfb, -0.36f, RULtw, 0.20f, RLL, -0.44f, RFoot, 0.16f,
                    SpFB, -0.22f, ChFB, -0.10f, SpTw, +0.10f,
                    LArmDU, 0.24f, LArmFB, +0.18f, LArmTw, +0.36f, LFore, -0.44f,
                    RArmDU, 0.20f, RArmFB, -0.04f, RArmTw, +0.34f, RFore, -0.44f),
                    pitchDeg: 8f, yawDeg: 6f, rollDeg: -2f, useRootEuler: true, ground: GroundMode.BothFeet));
                t.Keys.Add(new PoseKey(tl, athRest, 4f, 0f, 0f, true, GroundMode.BothFeet));
                yield return t;

                // 7: Goalkeeper Dive — lateral power-step -> two-hand reach -> tucked landing, authored UPRIGHT with grounded feet.
                // PlayerAnimationDriver.ComputeDivePose adds the roll, lift and lateral launch (GoalkeeperDive: only beyond 0.85 m of
                // reach); a roll keyed here comes on top of it and turns the keeper upside down.
                ClipSpec g = Spec(AnimStateNames.GoalkeeperDive, "Gen_GkDive_R", AnimActionKind.GoalkeeperDive);
                g.HandOpenOverride = 0.22f;
                float gc = g.ContactTime, gl = g.Length;
                var gkReady = P(
                    LULfb, -0.26f, RULfb, -0.26f, LULio, 0.18f, RULio, 0.18f, LULtw, 0.20f, RULtw, 0.20f,
                    LLL, -0.42f, RLL, -0.42f, LFoot, 0.20f, RFoot, 0.20f,
                    SpFB, -0.26f, ChFB, -0.12f, Nod, 0.24f,
                    LArmDU, 0.16f, LArmFB, -0.24f, LFore, -0.72f, RArmDU, 0.16f, RArmFB, -0.24f, RFore, -0.72f);
                g.Keys.Add(new PoseKey(0f, gkReady));
                // Low grounded lateral crouch power-step & spring (deep knee load before takeoff!)
                g.Keys.Add(new PoseKey(gc * 0.40f, P(
                    "RootT.x", 0.20f,
                    LULfb, -0.30f, LULio, 0.24f, LULtw, 0.20f, LLL, -0.60f, LFoot, 0.24f,
                    RULfb, -0.36f, RULio, 0.28f, RULtw, 0.24f, RLL, -0.72f, RFoot, 0.30f,
                    SpFB, -0.22f, SpLR, 0.22f, Nod, 0.18f, HeadTurn, 0.26f,
                    LShDU, 0.20f, LArmDU, 0.56f, LArmFB, -0.34f, LFore, -0.54f,
                    RShDU, 0.26f, RArmDU, 0.72f, RArmFB, -0.32f, RFore, -0.44f)));
                // Contact (0.40s): both arms overhead at full stretch.
                g.Keys.Add(new PoseKey(gc, P(
                    "RootT.x", 0.70f, "RootT.z", 0.07f,
                    LULfb, -0.18f, LULio, 0.10f, LLL, -0.28f, LFoot, -0.45f,
                    RULfb, +0.08f, RULio, 0.06f, RLL, -0.10f, RFoot, -0.45f,
                    SpFB, +0.08f, SpLR, 0.14f, ChFB, +0.06f, Nod, 0.18f, HeadLR, -0.28f,
                    LShDU, 0.60f, LArmDU, 1.56f, LArmFB, -0.22f, LFore, +0.24f,
                    RShDU, 0.60f, RArmDU, 1.56f, RArmFB, -0.22f, RFore, +0.24f)));
                // Landing: legs and arms start to tuck.
                g.Keys.Add(new PoseKey(gc + (gl - gc) * 0.36f, P(
                    "RootT.x", 1.04f, "RootT.z", 0.06f,
                    LULfb, -0.36f, LULio, -0.34f, LLL, -0.60f,
                    RULfb, -0.22f, RULio, 0.04f, RLL, -0.44f,
                    SpFB, -0.20f, SpLR, 0.04f, Nod, -0.06f,
                    LShDU, 0.08f, LArmDU, 0.12f, LArmFB, -0.68f, LFore, -0.78f,
                    RShDU, 0.14f, RArmDU, 0.22f, RArmFB, -0.62f, RFore, -0.74f)));
                // Chest tuck; the driver has faded its roll out by contact + 0.70 s.
                g.Keys.Add(new PoseKey(gc + (gl - gc) * 0.72f, P(
                    "RootT.x", 1.16f, "RootT.z", 0.08f,
                    LULfb, -0.46f, LULio, -0.38f, LLL, -0.70f,
                    RULfb, -0.30f, RULio, 0.04f, RLL, -0.54f,
                    SpFB, -0.28f, ChFB, -0.14f, Nod, 0.10f,
                    LShDU, 0.04f, LArmDU, 0.02f, LArmFB, -0.74f, LFore, -0.82f,
                    RShDU, 0.08f, RArmDU, 0.12f, RArmFB, -0.68f, RFore, -0.78f)));
                g.Keys.Add(new PoseKey(gl, P(
                    "RootT.x", 1.20f, "RootT.z", 0.08f,
                    LULfb, -0.38f, LULio, -0.34f, LLL, -0.60f,
                    RULfb, -0.26f, RULio, 0.04f, RLL, -0.48f,
                    SpFB, -0.18f, Nod, 0.16f,
                    LArmDU, 0.00f, LArmFB, -0.64f, LFore, -0.74f,
                    RArmDU, 0.08f, RArmFB, -0.58f, RFore, -0.72f)));
                yield return g;

                // 8: Goalkeeper Overhand Distribution Throw — External-rotated cock BEHIND right shoulder -> forward-leaning whip release at (0.25, 1.90, 0.20) -> FULL downward cross-body slash past left hip!
                ClipSpec gkt = Spec(AnimStateNames.GoalkeeperThrow, "Gen_GkThrow_R", AnimActionKind.GoalkeeperThrow);
                gkt.HandOpenOverride = 0.16f;
                float gtc = gkt.ContactTime, gtl = gkt.Length;
                gkt.Keys.Add(new PoseKey(0f, athRest, 4f, 0f, 0f, true, GroundMode.BothFeet));
                // Deep wind-up (0.50c): Lean back, bold front stride, right elbow externally rotated (+RArmTw) & cocked BEHIND right shoulder/ear!
                gkt.Keys.Add(new PoseKey(gtc * 0.50f, P(
                    LULfb, -0.34f, LULio, 0.12f, LULtw, 0.16f, LLL, -0.28f, LFoot, 0.16f,
                    RULfb, +0.30f, RULio, 0.10f, RULtw, 0.18f, RLL, -0.46f, RFoot, -0.18f,
                    SpFB, +0.20f, ChFB, +0.18f, UChFB, +0.14f, SpTw, -0.44f, ChTw, -0.34f, Nod, 0.10f, HeadTurn, 0.30f,
                    LShDU, 0.20f, LArmDU, 0.54f, LArmFB, -0.36f, LArmTw, +0.34f, LFore, -0.46f,
                    RShDU, 0.24f, RArmDU, 0.72f, RArmFB, +0.64f, RArmTw, +0.52f, RFore, -0.60f,
                    "RootT.x", -0.06f, "RootT.z", -0.14f),
                    pitchDeg: -8f, yawDeg: -34f, rollDeg: 5f, useRootEuler: true, ground: GroundMode.LeftFootOnly));
                // EXACT RELEASE (0.70s): Dynamic forward chest drive over front lunge knee, snapping RightHand right through (0.25, 1.90, 0.20) <=0.04m!
                gkt.Keys.Add(new PoseKey(gtc, P(
                    LULfb, -0.34f, LULio, 0.12f, LULtw, 0.18f, LLL, -0.26f, LFoot, 0.16f,
                    RULfb, +0.28f, RULio, 0.08f, RULtw, 0.14f, RLL, -0.34f, RFoot, -0.30f,
                    SpFB, -0.18f, ChFB, -0.12f, SpTw, +0.22f, ChTw, +0.18f, Nod, 0.18f, HeadTurn, -0.14f,
                    LShDU, -0.06f, LArmDU, 0.14f, LArmFB, +0.44f, LArmTw, +0.34f, LFore, -0.62f,
                    RShDU, 0.58f, RArmDU, 1.56f, RArmFB, -0.16f, RArmTw, +0.22f, RFore, +0.24f,
                    "RootT.x", -0.24f, "RootT.z", -0.04f),
                    pitchDeg: 12f, yawDeg: 18f, rollDeg: -6f, useRootEuler: true, ground: GroundMode.LeftFootOnly));
                // FULL athletic downward cross-body follow-through (right arm slashes DOWN-ACROSS past left hip — NEVER touching chest badge!)
                gkt.Keys.Add(new PoseKey(gtc + (gtl - gtc) * 0.44f, P(
                    LULfb, +0.18f, LULtw, 0.12f, LLL, -0.28f, LFoot, -0.12f,
                    RULfb, -0.38f, RULtw, 0.14f, RLL, -0.42f, RFoot, 0.16f,
                    SpFB, -0.34f, ChFB, -0.20f, SpTw, +0.44f, ChTw, +0.34f, Nod, 0.14f,
                    LArmDU, 0.24f, LArmFB, +0.46f, LArmTw, +0.36f, LFore, -0.58f,
                    RArmDU, -0.52f, RArmFB, -0.62f, RArmTw, -0.42f, RFore, -0.26f,
                    "RootT.x", -0.04f, "RootT.z", 0.16f),
                    pitchDeg: 20f, yawDeg: 36f, rollDeg: -6f, useRootEuler: true, ground: GroundMode.RightFootOnly));
                gkt.Keys.Add(new PoseKey(gtl, athRest, 4f, 0f, 0f, true, GroundMode.BothFeet));
                yield return gkt;

                // 9: Grounded Football Trip / Shoulder-Roll Fall (0.83s) — Hip-buckling stumble -> reactive forearm turf brace -> FLUSH TURF SUPINE REST (minFootBoneY>=0.058m) matching LayToIdle[0]!
                ClipSpec fall = Spec(AnimStateNames.Fall, "Gen_Fall_Trip", AnimActionKind.Fall, loop: false, length: 0.83f);
                fall.Keys.Add(new PoseKey(0f, athRest, 4f, 0f, 0f, true, GroundMode.BothFeet));
                // 0.18s: Clipped-ankle knee buckle & hip drop (breaks stiff vertical plank! minBodyClearanceY=0.060 prevents transition dip!)
                fall.Keys.Add(new PoseKey(0.18f, P(
                    LULfb, -0.44f, LULio, 0.14f, LLL, -0.72f,
                    RULfb, -0.16f, RULio, 0.16f, RLL, -0.72f, RFoot, -0.20f,
                    SpFB, -0.16f, SpLR, 0.18f, SpTw, -0.22f, ChFB, -0.08f, Nod, -0.14f,
                    LArmDU, 0.54f, LArmFB, -0.16f, LArmTw, +0.36f, LFore, -0.46f,
                    RArmDU, 0.28f, RArmFB, +0.42f, RArmTw, +0.32f, RFore, -0.44f,
                    "RootT.x", 0.10f, "RootT.z", -0.06f),
                    pitchDeg: -10f, yawDeg: -16f, rollDeg: -20f, useRootEuler: true, ground: GroundMode.LeftFootOnly, minBodyClearanceY: 0.062f));
                // 0.42s: Hips drop FIRST onto turf with protective rear-forearm brace (zero stiff-board backward tip!)
                fall.Keys.Add(new PoseKey(0.42f, P(
                    "RootT.x", 0.24f, "RootT.y", -0.70f, "RootT.z", -0.18f,
                    LULfb, -0.52f, LULio, 0.14f, LLL, -0.76f,
                    RULfb, -0.26f, RULio, 0.10f, RLL, -0.66f,
                    SpFB, -0.28f, SpLR, 0.14f, ChFB, -0.18f, Nod, -0.26f,
                    LArmDU, 0.26f, LArmFB, -0.18f, LArmTw, +0.32f, LFore, -0.52f,
                    RArmDU, -0.18f, RArmFB, +0.58f, RArmTw, +0.24f, RFore, -0.34f),
                    pitchDeg: -34f, yawDeg: -22f, rollDeg: -38f, useRootEuler: true, ground: GroundMode.Airborne, minBodyClearanceY: 0.11f));
                // 0.65s: Controlled roll onto back touching grass (arms drop OUT & DOWN onto turf, heels >= 0.058m!)
                fall.Keys.Add(new PoseKey(0.65f, P(
                    "RootT.x", 0.30f, "RootT.y", -0.80f, "RootT.z", -0.30f,
                    LULfb, -0.30f, LULio, 0.10f, LLL, -0.48f, LFoot, -0.14f,
                    RULfb, -0.22f, RULio, 0.10f, RLL, -0.38f, RFoot, -0.14f,
                    SpFB, -0.12f, ChFB, -0.08f, Nod, -0.20f,
                    LArmDU, -0.22f, LArmFB, +0.24f, LFore, -0.24f,
                    RArmDU, -0.22f, RArmFB, +0.24f, RFore, -0.24f),
                    pitchDeg: -84f, yawDeg: -10f, rollDeg: -12f, useRootEuler: true, ground: GroundMode.Airborne, minBodyClearanceY: 0.105f));
                // 0.83s: Settled SOLIDLY ON TURF with arms lying flat by sides & heels >= 0.058m matching 21_GetUp (LayToIdle[0]) seamlessly!
                fall.Keys.Add(new PoseKey(0.83f, P(
                    "RootT.x", 0.32f, "RootT.y", -0.81f, "RootT.z", -0.32f,
                    LULfb, -0.18f, LULio, 0.08f, LLL, -0.30f, LFoot, -0.14f,
                    RULfb, -0.16f, RULio, 0.08f, RLL, -0.28f, RFoot, -0.14f,
                    SpFB, -0.04f, Nod, -0.08f,
                    LArmDU, -0.36f, LArmFB, +0.20f, LFore, -0.16f,
                    RArmDU, -0.36f, RArmFB, +0.20f, RFore, -0.16f),
                    pitchDeg: -87f, yawDeg: -4f, rollDeg: -4f, useRootEuler: true, ground: GroundMode.Airborne, minBodyClearanceY: 0.105f));
                yield return fall;

                // 10: Pro Footballer Goal Celebration (2.4s) — Asymmetric right-fist leap -> weighty knee-bend landing cushion -> proud wide-palm Bellingham crowd salute!
                ClipSpec cel = Spec(AnimStateNames.Celebrate, "Gen_Celebrate", AnimActionKind.Celebrate, loop: false, length: 2.4f);
                cel.Keys.Add(new PoseKey(0f, athRest, 4f, 0f, 0f, true, GroundMode.BothFeet));
                cel.Keys.Add(new PoseKey(0.30f, P(
                    LULfb, -0.36f, RULfb, -0.30f, LULio, 0.15f, RULio, 0.15f, LULtw, 0.18f, RULtw, 0.18f,
                    LLL, -0.56f, RLL, -0.52f, LFoot, 0.22f, RFoot, 0.20f,
                    SpFB, -0.22f, ChFB, -0.12f, SpTw, -0.08f, Nod, 0.14f,
                    LArmDU, 0.06f, LArmFB, +0.44f, LArmTw, +0.34f, LFore, -0.52f,
                    RArmDU, 0.06f, RArmFB, +0.44f, RArmTw, +0.34f, RFore, -0.52f),
                    pitchDeg: 8f, yawDeg: -6f, rollDeg: 0f, useRootEuler: true, ground: GroundMode.BothFeet, handCurl: -0.55f));
                // 0.70s: Explosive ASYMMETRIC skyward right-fist triumph leap (dynamic tucked knees, left arm pulled tight across ribs!)
                cel.Keys.Add(new PoseKey(0.70f, P(
                    "RootT.y", 0.30f,
                    LULfb, -0.42f, RULfb, +0.10f, LULio, 0.10f, RULio, 0.08f, LLL, -0.72f, RLL, -0.44f, LFoot, -0.44f, RFoot, -0.44f,
                    SpFB, +0.22f, ChFB, +0.20f, UChFB, +0.20f, SpTw, +0.16f, Nod, 0.32f, HeadTurn, -0.10f,
                    LShDU, 0.10f, LArmDU, 0.24f, LArmFB, +0.24f, LArmTw, +0.38f, LFore, -0.78f,
                    RShDU, 0.38f, RArmDU, 1.36f, RArmFB, -0.14f, RFore, -0.16f),
                    pitchDeg: -5f, yawDeg: -10f, rollDeg: 4f, useRootEuler: true, ground: GroundMode.Airborne, handCurl: -0.88f));
                // 1.15s: Genuine weighty eccentric knee-bend landing cushion after 0.44m leap!
                cel.Keys.Add(new PoseKey(1.15f, P(
                    LULfb, -0.46f, RULfb, -0.42f, LULio, 0.18f, RULio, 0.18f, LULtw, 0.22f, RULtw, 0.22f,
                    LLL, -0.74f, RLL, -0.70f, LFoot, 0.26f, RFoot, 0.26f,
                    SpFB, -0.22f, ChFB, -0.08f, UChFB, 0.02f, Nod, 0.16f,
                    LArmDU, 0.40f, LArmFB, +0.22f, LArmTw, +0.42f, LFore, -0.48f,
                    RArmDU, 0.48f, RArmFB, +0.18f, RArmTw, +0.42f, RFore, -0.44f),
                    pitchDeg: 9f, yawDeg: 6f, rollDeg: 0f, useRootEuler: true, ground: GroundMode.BothFeet, handCurl: -0.65f));
                // 1.68s: ICONIC JUDE BELLINGHAM CROWD EMBRACE — heroic wide stance, proud arched chest, palms proudly OPEN-FORWARD (+0.62 ArmTw) & soft natural elbows!
                cel.Keys.Add(new PoseKey(1.68f, P(
                    LULfb, -0.08f, RULfb, -0.06f, LULio, 0.22f, RULio, 0.22f, LULtw, 0.22f, RULtw, 0.22f,
                    LLL, -0.14f, RLL, -0.12f,
                    SpFB, +0.18f, ChFB, +0.20f, UChFB, +0.24f, SpTw, +0.06f, Nod, 0.24f, HeadTurn, 0.16f,
                    LShDU, 0.16f, LArmDU, 0.72f, LArmFB, +0.28f, LArmTw, +0.62f, LFore, -0.22f,
                    RShDU, 0.16f, RArmDU, 0.72f, RArmFB, +0.28f, RArmTw, +0.62f, RFore, -0.22f),
                    pitchDeg: -5f, yawDeg: 10f, rollDeg: 0f, useRootEuler: true, ground: GroundMode.BothFeet, handCurl: +0.08f));
                cel.Keys.Add(new PoseKey(2.4f, athRest, 4f, 0f, 0f, true, GroundMode.BothFeet));
                yield return cel;

                // 11: Athletic Defensive Backpedal (0.80s loop) — Relaxed waist/rib runner pump (ZERO chest boxer guard!), strong forward chest lean over toes, 1.11 m/s!
                ClipSpec bp = Spec(BackpedalState, "Gen_Backpedal_Loop", AnimActionKind.None, loop: true, length: 0.80f);
                Dictionary<string, float> B(float lFb, float rFb, float lKnee, float rKnee, float lFoot, float rFoot, float twist, float lArmFb, float rArmFb) => P(
                    LULfb, lFb, RULfb, rFb,
                    LULio, 0.08f, RULio, 0.08f,
                    LULtw, 0.14f, RULtw, 0.14f,
                    LLL, lKnee, RLL, rKnee,
                    LFoot, lFoot, RFoot, rFoot,
                    SpFB, -0.26f, ChFB, -0.12f, SpTw, twist, ChTw, twist * 0.65f, Nod, 0.28f,
                    LArmDU, 0.02f, RArmDU, 0.02f,
                    LArmFB, lArmFb + 0.08f, RArmFB, rArmFb + 0.08f,
                    LArmTw, +0.30f, RArmTw, +0.30f,
                    LFore, -0.58f, RFore, -0.58f);
                bp.Keys.Add(new PoseKey(0.00f, B(-0.34f, +0.26f, -0.44f, -0.26f, +0.16f, -0.22f, -0.16f, -0.34f, +0.24f), pitchDeg: 15f, useRootEuler: true));
                bp.Keys.Add(new PoseKey(0.20f, B(-0.04f, -0.06f, -0.72f, -0.34f, -0.24f, +0.14f,  0.00f, -0.08f, -0.08f), pitchDeg: 14f, useRootEuler: true));
                bp.Keys.Add(new PoseKey(0.40f, B(+0.26f, -0.34f, -0.26f, -0.44f, -0.22f, +0.16f, +0.16f, +0.24f, -0.34f), pitchDeg: 15f, useRootEuler: true));
                bp.Keys.Add(new PoseKey(0.60f, B(-0.06f, -0.04f, -0.34f, -0.72f, +0.14f, -0.24f,  0.00f, -0.08f, -0.08f), pitchDeg: 14f, useRootEuler: true));
                bp.Keys.Add(new PoseKey(0.80f, B(-0.34f, +0.26f, -0.44f, -0.26f, +0.16f, -0.22f, -0.16f, -0.34f, +0.24f), pitchDeg: 15f, useRootEuler: true));
                yield return bp;

                // 12: Defensive Jockey Shuffle (0.60s loop) — Deep predatory athletic crouch, WIDE LOW balance hands outside hip width (+0.48 ArmTw — ZERO rugby-ball chest clasp!), ~0.70 m/s!
                ClipSpec j = Spec("Jockey", "Gen_Jockey_R_Loop", AnimActionKind.None, loop: true, length: 0.60f);
                Dictionary<string, float> J(float rio, float lio, float rLift, float lLift) => P(
                    RULio, rio, LULio, lio,
                    RULtw, 0.18f + 0.10f * rio, LULtw, 0.18f + 0.10f * lio,
                    RULfb, -0.34f - 0.24f * rLift, LULfb, -0.34f - 0.24f * lLift,
                    RLL, -0.54f - 0.40f * rLift, LLL, -0.54f - 0.40f * lLift,
                    RFoot, 0.18f - 0.32f * rLift, LFoot, 0.18f - 0.32f * lLift,
                    SpFB, -0.24f, ChFB, -0.10f, SpLR, 0.08f * (rio - lio), SpTw, 0.10f * (lLift - rLift),
                    Nod, 0.30f, HeadTurn, +0.26f,
                    LArmDU, 0.26f + 0.08f * rLift, RArmDU, 0.26f + 0.08f * lLift,
                    LArmFB, +0.12f + 0.08f * rLift, RArmFB, +0.12f + 0.08f * lLift,
                    LArmTw, +0.48f, RArmTw, +0.48f,
                    LFore, -0.42f - 0.06f * rLift, RFore, -0.42f - 0.06f * lLift);
                j.Keys.Add(new PoseKey(0.00f, J(0.35f, 0.25f, 0f, 0f), pitchDeg: 14f, yawDeg: -20f, rollDeg: -3f, useRootEuler: true));
                j.Keys.Add(new PoseKey(0.15f, J(0.20f, 0.10f, 0f, 1f), pitchDeg: 13f, yawDeg: -18f, rollDeg:  4f, useRootEuler: true));
                j.Keys.Add(new PoseKey(0.30f, J(0.05f, 0.05f, 0f, 0f), pitchDeg: 13f, yawDeg: -20f, rollDeg:  0f, useRootEuler: true));
                j.Keys.Add(new PoseKey(0.45f, J(0.24f, 0.13f, 1f, 0f), pitchDeg: 13f, yawDeg: -22f, rollDeg: -5f, useRootEuler: true));
                j.Keys.Add(new PoseKey(0.60f, J(0.35f, 0.25f, 0f, 0f), pitchDeg: 14f, yawDeg: -20f, rollDeg: -3f, useRootEuler: true));
                yield return j;

                // 13: Upright Attacking Side-Step (0.64s loop) — Wide athletic arms outside hips (+0.44 ArmTw), clear lateral lean & foot lift, EXACT 0.70 m/s matching Jockey!
                ClipSpec ss = Spec(SideStepState, "Gen_SideStep_R_Loop", AnimActionKind.None, loop: true, length: 0.64f);
                Dictionary<string, float> S(float rio, float lio, float rLift, float lLift) => P(
                    RULio, rio, LULio, lio,
                    RULtw, 0.14f + 0.08f * rio, LULtw, 0.14f + 0.08f * lio,
                    RULfb, -0.14f - 0.24f * rLift, LULfb, -0.14f - 0.24f * lLift,
                    RLL, -0.22f - 0.48f * rLift, LLL, -0.22f - 0.48f * lLift,
                    RFoot, 0.08f - 0.30f * rLift, LFoot, 0.08f - 0.30f * lLift,
                    SpFB, -0.12f, ChFB, -0.05f, SpLR, 0.08f * (rio - lio), SpTw, 0.08f * (lLift - rLift), Nod, 0.10f, HeadTurn, 0.12f,
                    LArmDU, 0.18f + 0.08f * rLift, RArmDU, 0.18f + 0.08f * lLift,
                    LArmFB, +0.10f + 0.08f * rLift, RArmFB, +0.10f + 0.08f * lLift,
                    LArmTw, +0.44f, RArmTw, +0.44f,
                    LFore, -0.38f - 0.06f * rLift, RFore, -0.38f - 0.06f * lLift);
                ss.Keys.Add(new PoseKey(0.00f, S(0.30f, 0.20f, 0f, 0f), pitchDeg: 5f, rollDeg: -4.5f, useRootEuler: true));
                ss.Keys.Add(new PoseKey(0.16f, S(0.17f, 0.08f, 0f, 1f), pitchDeg: 5f, rollDeg: +4.5f, useRootEuler: true));
                ss.Keys.Add(new PoseKey(0.32f, S(0.04f, 0.04f, 0f, 0f), pitchDeg: 5f, rollDeg:  0.0f, useRootEuler: true));
                ss.Keys.Add(new PoseKey(0.48f, S(0.19f, 0.10f, 1f, 0f), pitchDeg: 5f, rollDeg: -5.5f, useRootEuler: true));
                ss.Keys.Add(new PoseKey(0.64f, S(0.30f, 0.20f, 0f, 0f), pitchDeg: 5f, rollDeg: -4.5f, useRootEuler: true));
                yield return ss;

                // 14: Relaxed Pro Footballer Weight-Shift Idle (3.0s loop) — Unmistakable ±11cm hip-drop weight shift, soft unloaded knee, arms hanging naturally DOWN beside hips, ±18-deg pitch scan!
                ClipSpec ws = Spec(IdleWeightShiftState, "Gen_Idle_WeightShift_Loop", AnimActionKind.None, loop: true, length: 3f);
                Dictionary<string, float> W(float shift, float breath) => P(
                    "RootT.x", 0.11f * shift,
                    SpFB, -0.05f, SpLR, -0.22f * shift, ChLR, +0.10f * shift, ChFB, -0.03f + 0.08f * breath, SpTw, 0.12f * shift,
                    LULfb, -0.04f - (shift > 0f ? 0.14f * shift : 0f), RULfb, -0.04f + (shift < 0f ? 0.14f * shift : 0f),
                    LLL, shift > 0f ? -0.34f * shift : -0.04f, RLL, shift < 0f ? 0.34f * shift : -0.04f,
                    LULio, 0.10f - 0.09f * shift, RULio, 0.10f + 0.09f * shift,
                    LULtw, 0.16f, RULtw, 0.16f,
                    LFoot, shift > 0f ? -0.14f * shift : 0.02f, RFoot, shift < 0f ? 0.14f * shift : 0.02f,
                    Nod, 0.02f + 0.03f * breath, HeadTurn, 0.30f * shift,
                    LArmDU, -0.08f + 0.06f * shift, RArmDU, -0.08f - 0.06f * shift,
                    LArmFB, +0.08f, RArmFB, +0.08f,
                    LArmTw, +0.22f, RArmTw, +0.22f,
                    LFore, -0.10f - 0.04f * shift, RFore, -0.10f + 0.04f * shift);
                ws.Keys.Add(new PoseKey(0.00f, W( 0f, 0f), pitchDeg: 2f, yawDeg:  0f, rollDeg:  0f, useRootEuler: true));
                ws.Keys.Add(new PoseKey(0.75f, W(-1f, 1f), pitchDeg: 2f, yawDeg: -5f, rollDeg: +4f, useRootEuler: true));
                ws.Keys.Add(new PoseKey(1.50f, W( 0f, 0f), pitchDeg: 2f, yawDeg:  0f, rollDeg:  0f, useRootEuler: true));
                ws.Keys.Add(new PoseKey(2.25f, W(+1f, 1f), pitchDeg: 2f, yawDeg: +5f, rollDeg: -4f, useRootEuler: true));
                ws.Keys.Add(new PoseKey(3.00f, W( 0f, 0f), pitchDeg: 2f, yawDeg:  0f, rollDeg:  0f, useRootEuler: true));
                yield return ws;

                // 15: Athletic Ready Stance (1.2s loop) — Square hip hinge, WIDE open balance arms outside hip width (+0.42 ArmTw — ZERO invisible tray!), lively visible balls-of-feet bounce & pitch scan!
                ClipSpec rd = Spec(IdleReadyState, "Gen_Ready_Loop", AnimActionKind.None, loop: true, length: 1.2f);
                Dictionary<string, float> R(float bounce, float scan) => P(
                    LULfb, -0.20f - 0.14f * bounce, RULfb, -0.20f - 0.14f * bounce,
                    LLL, -0.34f - 0.22f * bounce, RLL, -0.34f - 0.22f * bounce,
                    LULio, 0.16f, RULio, 0.16f,
                    LULtw, 0.18f, RULtw, 0.18f,
                    LFoot, 0.16f + 0.10f * bounce, RFoot, 0.16f + 0.10f * bounce,
                    SpFB, -0.20f - 0.04f * bounce, ChFB, -0.08f + 0.04f * bounce, SpTw, 0.08f * scan,
                    Nod, 0.24f, HeadTurn, 0.24f * scan,
                    LArmDU, 0.14f + 0.09f * bounce, RArmDU, 0.14f + 0.09f * bounce,
                    LArmFB, +0.08f, RArmFB, +0.08f,
                    LArmTw, +0.42f, RArmTw, +0.42f,
                    LFore, -0.44f - 0.08f * bounce, RFore, -0.44f - 0.08f * bounce);
                rd.Keys.Add(new PoseKey(0.0f, R(0f,  0f), pitchDeg: 10f, useRootEuler: true));
                rd.Keys.Add(new PoseKey(0.3f, R(1f, -1f), pitchDeg: 12f, useRootEuler: true));
                rd.Keys.Add(new PoseKey(0.6f, R(0f,  0f), pitchDeg: 10f, useRootEuler: true));
                rd.Keys.Add(new PoseKey(0.9f, R(1f, +1f), pitchDeg: 12f, useRootEuler: true));
                rd.Keys.Add(new PoseKey(1.2f, R(0f,  0f), pitchDeg: 10f, useRootEuler: true));
                yield return rd;

                // ---- Skill moves (11 distinct clips matching SkillMoveKind) ----

                // Body Feint: drop left shoulder and step laterally, then burst out to the right.
                ClipSpec skFeint = Spec(SimAnimActionTracker.SkillStateFor(SkillMoveKind.BodyFeint), "Gen_Skill_BodyFeint", AnimActionKind.SkillMove);
                skFeint.Keys.Add(new PoseKey(0f, P("RootT.x", 0f, "RootT.y", 0f, SpLR, 0f, LLL, 0f, RLL, 0f)));
                skFeint.Keys.Add(new PoseKey(0.14f, P("RootT.x", -0.14f, "RootT.y", -0.09f, SpLR, -0.35f, SpTw, -0.25f, LLL, -0.45f, LULio, 0.25f, RLL, -0.2f, LArmDU, 0.35f, RArmDU, 0.2f)));
                skFeint.Keys.Add(new PoseKey(0.25f, P("RootT.x", 0.06f, "RootT.y", -0.05f, SpLR, 0.2f, SpTw, 0.2f, RULfb, 0.25f, RULio, 0.25f, RLL, -0.25f, LLL, -0.2f)));
                skFeint.Keys.Add(new PoseKey(0.40f, P("RootT.x", 0.16f, "RootT.y", -0.03f, SpFB, 0.15f, SpLR, 0.12f, RULfb, 0.35f, LULfb, -0.25f)));
                skFeint.Keys.Add(new PoseKey(skFeint.Length, P("RootT.x", 0f, "RootT.y", 0f, SpLR, 0f, LLL, 0f, RLL, 0f)));
                yield return skFeint;

                // Stepover: right foot sweeps forward and around over the ball, then push out.
                ClipSpec skStepover = Spec(SimAnimActionTracker.SkillStateFor(SkillMoveKind.Stepover), "Gen_Skill_Stepover", AnimActionKind.SkillMove);
                skStepover.Keys.Add(new PoseKey(0f, P(RULfb, 0f, RULio, 0f, RLL, 0f, "RootT.y", 0f)));
                skStepover.Keys.Add(new PoseKey(0.14f, P(RULfb, 0.40f, RULio, -0.20f, RULtw, -0.35f, RLL, -0.55f, LLL, -0.25f, SpFB, 0.18f, "RootT.y", -0.05f, LArmDU, 0.3f, RArmDU, 0.3f)));
                skStepover.Keys.Add(new PoseKey(0.25f, P(RULfb, 0.35f, RULio, 0.32f, RULtw, 0.25f, RLL, -0.30f, LLL, -0.35f, SpLR, 0.22f, "RootT.y", -0.07f)));
                skStepover.Keys.Add(new PoseKey(0.40f, P(RULfb, -0.15f, RULio, 0.25f, LULfb, 0.35f, LLL, -0.2f, SpFB, 0.2f, SpLR, -0.18f, "RootT.x", -0.10f)));
                skStepover.Keys.Add(new PoseKey(skStepover.Length, P(RULfb, 0f, RULio, 0f, RLL, 0f, "RootT.y", 0f)));
                yield return skStepover;

                // Ball Roll: sole roll laterally across the body with a smooth side-step.
                ClipSpec skRoll = Spec(SimAnimActionTracker.SkillStateFor(SkillMoveKind.BallRoll), "Gen_Skill_BallRoll", AnimActionKind.SkillMove);
                skRoll.Keys.Add(new PoseKey(0f, P(RULfb, 0f, RULio, 0f, RFoot, 0f, "RootT.x", 0f)));
                skRoll.Keys.Add(new PoseKey(0.14f, P(RULfb, 0.28f, RULio, 0.22f, RLL, -0.35f, RFoot, 0.30f, LLL, -0.25f, SpFB, 0.10f, "RootT.y", -0.04f)));
                skRoll.Keys.Add(new PoseKey(0.25f, P(RULfb, 0.22f, RULio, -0.24f, RLL, -0.30f, RFoot, 0.25f, LULio, 0.18f, SpLR, -0.14f, "RootT.x", -0.14f, "RootT.y", -0.05f)));
                skRoll.Keys.Add(new PoseKey(0.40f, P(RULfb, 0.05f, RULio, -0.10f, RFoot, 0f, "RootT.x", -0.20f, SpLR, -0.08f)));
                skRoll.Keys.Add(new PoseKey(skRoll.Length, P(RULfb, 0f, RULio, 0f, RFoot, 0f, "RootT.x", 0f)));
                yield return skRoll;

                // Drag Back: reach forward with the sole, pull the ball backward, pivot torso.
                ClipSpec skDrag = Spec(SimAnimActionTracker.SkillStateFor(SkillMoveKind.DragBack), "Gen_Skill_DragBack", AnimActionKind.SkillMove);
                skDrag.Keys.Add(new PoseKey(0f, P(RULfb, 0f, RLL, 0f, SpTw, 0f, "RootT.z", 0f)));
                skDrag.Keys.Add(new PoseKey(0.15f, P(RULfb, 0.45f, RLL, -0.15f, RFoot, 0.35f, LLL, -0.30f, SpFB, 0.15f, "RootT.y", -0.05f)));
                skDrag.Keys.Add(new PoseKey(0.25f, P(RULfb, -0.10f, RLL, -0.45f, RFoot, 0.20f, SpTw, 0.45f, LLL, -0.35f, "RootT.z", -0.10f, "RootT.y", -0.07f)));
                skDrag.Keys.Add(new PoseKey(0.42f, P(RULfb, -0.40f, RLL, -0.35f, SpTw, 0.80f, SpFB, 0.18f, LArmDU, 0.35f, RArmDU, 0.35f, "RootT.z", -0.14f)));
                skDrag.Keys.Add(new PoseKey(skDrag.Length, P(RULfb, 0f, RLL, 0f, SpTw, 0f, "RootT.z", 0f)));
                yield return skDrag;

                // Heel Chop: plant left leg deep, swing right heel behind the standing leg to cut inside.
                ClipSpec skChop = Spec(SimAnimActionTracker.SkillStateFor(SkillMoveKind.HeelChop), "Gen_Skill_HeelChop", AnimActionKind.SkillMove);
                skChop.Keys.Add(new PoseKey(0f, P(RULfb, 0f, RULio, 0f, RLL, 0f, LLL, 0f)));
                skChop.Keys.Add(new PoseKey(0.13f, P(LULfb, 0.25f, LLL, -0.45f, RULfb, -0.25f, RLL, -0.35f, SpFB, 0.20f, "RootT.y", -0.09f)));
                skChop.Keys.Add(new PoseKey(0.25f, P(LULfb, 0.20f, LLL, -0.55f, RULfb, -0.18f, RULio, -0.38f, RULtw, 0.45f, RLL, -0.70f, SpTw, -0.40f, SpLR, -0.25f, "RootT.y", -0.11f, LArmDU, 0.45f, RArmDU, 0.35f)));
                skChop.Keys.Add(new PoseKey(0.42f, P(LULfb, 0.15f, LLL, -0.20f, RULio, -0.20f, SpTw, -0.55f, SpFB, 0.15f)));
                skChop.Keys.Add(new PoseKey(skChop.Length, P(RULfb, 0f, RULio, 0f, RLL, 0f, LLL, 0f)));
                yield return skChop;

                // Roulette: alternating sole drags while pivoting 360 around the ball.
                ClipSpec skRoulette = Spec(SimAnimActionTracker.SkillStateFor(SkillMoveKind.Roulette), "Gen_Skill_Roulette", AnimActionKind.SkillMove);
                skRoulette.Keys.Add(new PoseKey(0f, P(RULfb, 0f, LULfb, 0f, SpTw, 0f, "RootT.y", 0f)));
                skRoulette.Keys.Add(new PoseKey(0.14f, P(RULfb, 0.42f, RLL, -0.35f, RFoot, 0.30f, LLL, -0.30f, SpTw, 0.45f, "RootT.y", -0.06f, LArmDU, 0.35f, RArmDU, 0.35f)));
                skRoulette.Keys.Add(new PoseKey(0.25f, P(RULfb, -0.15f, LULfb, 0.45f, LLL, -0.45f, LFoot, 0.30f, SpTw, 0.85f, "RootT.y", -0.07f, LArmDU, 0.40f, RArmDU, 0.40f)));
                skRoulette.Keys.Add(new PoseKey(0.40f, P(LULfb, -0.25f, LLL, -0.25f, RULfb, 0.25f, SpTw, 0.35f, SpFB, 0.18f, "RootT.y", -0.04f)));
                skRoulette.Keys.Add(new PoseKey(skRoulette.Length, P(RULfb, 0f, LULfb, 0f, SpTw, 0f, "RootT.y", 0f)));
                yield return skRoulette;

                // La Croqueta: crisp inside-right lateral touch straight into inside-left glide.
                ClipSpec skCroqueta = Spec(SimAnimActionTracker.SkillStateFor(SkillMoveKind.LaCroqueta), "Gen_Skill_LaCroqueta", AnimActionKind.SkillMove);
                skCroqueta.Keys.Add(new PoseKey(0f, P(RULio, 0f, LULio, 0f, "RootT.x", 0f)));
                skCroqueta.Keys.Add(new PoseKey(0.12f, P(RULfb, 0.25f, RULtw, 0.45f, RULio, -0.18f, RLL, -0.35f, LLL, -0.25f, "RootT.x", -0.06f, "RootT.y", -0.05f)));
                skCroqueta.Keys.Add(new PoseKey(0.25f, P(LULfb, 0.28f, LULtw, 0.45f, LULio, 0.22f, LLL, -0.35f, RLL, -0.25f, "RootT.x", -0.18f, "RootT.y", -0.05f, SpLR, -0.15f)));
                skCroqueta.Keys.Add(new PoseKey(0.40f, P(LULfb, 0.10f, LULio, 0.10f, RULfb, 0.30f, "RootT.x", -0.24f, SpFB, 0.15f)));
                skCroqueta.Keys.Add(new PoseKey(skCroqueta.Length, P(RULio, 0f, LULio, 0f, "RootT.x", 0f)));
                yield return skCroqueta;

                // Elastico: outside-foot whip right followed immediately by inside-foot snap left.
                ClipSpec skElastico = Spec(SimAnimActionTracker.SkillStateFor(SkillMoveKind.Elastico), "Gen_Skill_Elastico", AnimActionKind.SkillMove);
                skElastico.Keys.Add(new PoseKey(0f, P(RULtw, 0f, RULio, 0f, SpLR, 0f)));
                skElastico.Keys.Add(new PoseKey(0.14f, P(RULfb, 0.32f, RULtw, -0.55f, RULio, 0.32f, RLL, -0.35f, RFoot, -0.25f, SpLR, 0.25f, LLL, -0.30f, "RootT.y", -0.06f)));
                skElastico.Keys.Add(new PoseKey(0.25f, P(RULfb, 0.38f, RULtw, 0.65f, RULio, -0.28f, RLL, -0.20f, RFoot, 0.15f, SpLR, -0.30f, SpTw, -0.35f, "RootT.y", -0.07f, LArmDU, 0.45f, RArmDU, 0.40f)));
                skElastico.Keys.Add(new PoseKey(0.40f, P(RULfb, 0.15f, RULtw, 0.20f, RULio, -0.15f, SpFB, 0.20f, "RootT.x", -0.14f)));
                skElastico.Keys.Add(new PoseKey(skElastico.Length, P(RULtw, 0f, RULio, 0f, SpLR, 0f)));
                yield return skElastico;

                // Berba Spin: check stride, pivot spin 90 degrees, flick ball sideways with inside/heel.
                ClipSpec skBerba = Spec(SimAnimActionTracker.SkillStateFor(SkillMoveKind.BerbaSpin), "Gen_Skill_BerbaSpin", AnimActionKind.SkillMove);
                skBerba.Keys.Add(new PoseKey(0f, P(RULfb, 0f, SpTw, 0f, LLL, 0f)));
                skBerba.Keys.Add(new PoseKey(0.14f, P(RULfb, 0.45f, RLL, -0.35f, LLL, -0.35f, SpFB, 0.15f, SpTw, 0.35f, "RootT.y", -0.06f)));
                skBerba.Keys.Add(new PoseKey(0.25f, P(RULfb, 0.10f, RULio, 0.28f, RLL, -0.50f, LULfb, 0.25f, LLL, -0.45f, SpTw, 0.85f, "RootT.y", -0.08f, LArmDU, 0.45f, RArmDU, 0.45f)));
                skBerba.Keys.Add(new PoseKey(0.42f, P(LULfb, 0.30f, SpTw, 0.45f, SpFB, 0.20f, "RootT.x", 0.12f)));
                skBerba.Keys.Add(new PoseKey(skBerba.Length, P(RULfb, 0f, SpTw, 0f, LLL, 0f)));
                yield return skBerba;

                // Heel To Heel: right heel taps backward, left leg bursts forward cleanly.
                ClipSpec skH2H = Spec(SimAnimActionTracker.SkillStateFor(SkillMoveKind.HeelToHeel), "Gen_Skill_HeelToHeel", AnimActionKind.SkillMove);
                skH2H.Keys.Add(new PoseKey(0f, P(RULfb, 0f, LULfb, 0f, RLL, 0f)));
                skH2H.Keys.Add(new PoseKey(0.13f, P(RULfb, 0.38f, RLL, -0.35f, LULfb, -0.25f, LLL, -0.25f, SpFB, 0.15f, "RootT.y", -0.04f)));
                skH2H.Keys.Add(new PoseKey(0.25f, P(RULfb, -0.30f, RLL, -0.55f, LULfb, 0.45f, LLL, -0.20f, RFoot, 0.25f, SpFB, 0.24f, "RootT.y", -0.03f, LArmFB, 0.35f, RArmFB, -0.25f)));
                skH2H.Keys.Add(new PoseKey(0.40f, P(LULfb, 0.55f, RULfb, -0.20f, SpFB, 0.28f, "RootT.z", 0.12f)));
                skH2H.Keys.Add(new PoseKey(skH2H.Length, P(RULfb, 0f, LULfb, 0f, RLL, 0f)));
                yield return skH2H;

                // Rainbow Flick: clamp ball between ankles, small hop, rear heel flicks upward over shoulder.
                ClipSpec skRainbow = Spec(SimAnimActionTracker.SkillStateFor(SkillMoveKind.RainbowFlick), "Gen_Skill_RainbowFlick", AnimActionKind.SkillMove);
                skRainbow.Keys.Add(new PoseKey(0f, P("RootT.y", 0f, RULfb, 0f, RLL, 0f, LLL, 0f)));
                skRainbow.Keys.Add(new PoseKey(0.13f, P("RootT.y", -0.08f, LULfb, 0.22f, LLL, -0.50f, RULfb, -0.15f, RLL, -0.55f, SpFB, 0.25f)));
                skRainbow.Keys.Add(new PoseKey(0.25f, P("RootT.y", 0.12f, LULfb, 0.35f, LLL, -0.35f, RULfb, -0.45f, RLL, -0.95f, RFoot, -0.30f, SpFB, 0.32f, LArmDU, 0.50f, RArmDU, 0.50f)));
                skRainbow.Keys.Add(new PoseKey(0.42f, P("RootT.y", 0.02f, LULfb, 0.25f, RULfb, -0.20f, RLL, -0.40f, SpFB, 0.18f, Nod, 0.25f)));
                skRainbow.Keys.Add(new PoseKey(skRainbow.Length, P("RootT.y", 0f, RULfb, 0f, RLL, 0f, LLL, 0f)));
                skRainbow.Hops.Add((0.25f, 0.12f));
                yield return skRainbow;

                // ---- Match Actions, Keepers & Celebrations ----

                // Stumble: off-balance forward/sideways lurch and arm windmill recovery.
                ClipSpec stum = Spec(AnimStateNames.Stumble, "Gen_Stumble", AnimActionKind.Stumble);
                stum.Keys.Add(new PoseKey(0f, P("RootT.y", 0f, SpFB, 0f, SpLR, 0f, RULfb, 0f, LULfb, 0f)));
                stum.Keys.Add(new PoseKey(0.14f, P("RootT.y", -0.12f, SpFB, 0.42f, ChFB, 0.25f, SpLR, 0.28f, RULfb, -0.25f, LULfb, 0.45f, LLL, -0.55f, LArmDU, 0.70f, RArmDU, 0.55f, LArmFB, 0.40f, RArmFB, -0.30f)));
                stum.Keys.Add(new PoseKey(0.28f, P("RootT.y", -0.08f, SpFB, 0.28f, SpLR, -0.15f, RULfb, 0.50f, RLL, -0.45f, LULfb, -0.15f, LArmDU, 0.45f, RArmDU, 0.65f)));
                stum.Keys.Add(new PoseKey(stum.Length, P("RootT.y", 0f, SpFB, 0f, SpLR, 0f, RULfb, 0f, LULfb, 0f)));
                yield return stum;

                // Shield loop: wide low stance holding off challenger with torso and arms.
                ClipSpec shd = Spec(AnimStateNames.Shield, "Gen_Shield_Loop", AnimActionKind.Shield, loop: true);
                Dictionary<string, float> SH(float sway) => P(
                    "RootT.y", -0.11f, RLL, -0.50f, LLL, -0.50f,
                    RULfb, 0.28f, LULfb, 0.28f, RULio, 0.28f, LULio, 0.28f,
                    SpFB, 0.24f, SpTw, -0.35f + 0.08f * sway, SpLR, 0.06f * sway,
                    LArmDU, 0.48f, RArmDU, 0.48f, LArmFB, -0.20f, RArmFB, 0.25f, Nod, -0.15f);
                shd.Keys.Add(new PoseKey(0f, SH(-1f)));
                shd.Keys.Add(new PoseKey(0.35f, SH(1f)));
                shd.Keys.Add(new PoseKey(shd.Length, SH(-1f)));
                yield return shd;

                // ThrowIn: two-handed overhead throw with front leg step.
                ClipSpec thr = Spec(AnimStateNames.ThrowIn, "Gen_ThrowIn", AnimActionKind.ThrowIn);
                float thc = thr.ContactTime;
                thr.Keys.Add(new PoseKey(0f, P(LArmDU, 0f, RArmDU, 0f, LArmFB, 0f, RArmFB, 0f, SpFB, 0f)));
                thr.Keys.Add(new PoseKey(thc * 0.45f, P(LArmDU, 0.85f, RArmDU, 0.85f, LArmFB, -0.35f, RArmFB, -0.35f, SpFB, -0.32f, ChFB, -0.25f, LULfb, 0.25f, RULfb, -0.25f, LLL, -0.25f, RLL, -0.30f, "RootT.y", -0.05f)));
                thr.Keys.Add(new PoseKey(thc, P(LArmDU, 0.72f, RArmDU, 0.72f, LArmFB, 0.78f, RArmFB, 0.78f, SpFB, 0.30f, ChFB, 0.20f, LULfb, 0.42f, RULfb, -0.28f, LLL, -0.35f, "RootT.y", -0.06f, Nod, 0.15f)));
                thr.Keys.Add(new PoseKey(thc + 0.25f, P(LArmDU, 0.35f, RArmDU, 0.35f, LArmFB, 0.45f, RArmFB, 0.45f, SpFB, 0.15f, LULfb, 0.20f)));
                thr.Keys.Add(new PoseKey(thr.Length, P(LArmDU, 0f, RArmDU, 0f, LArmFB, 0f, RArmFB, 0f, SpFB, 0f)));
                yield return thr;

                // GkCatch: clean two-handed catch at chest height, then tuck ball securely into torso.
                ClipSpec gkc = Spec(AnimStateNames.GkCatch, "Gen_GkCatch", AnimActionKind.GkCatch);
                float gkcc = gkc.ContactTime;
                gkc.Keys.Add(new PoseKey(0f, P("RootT.y", 0f, LArmDU, 0f, RArmDU, 0f, LArmFB, 0f, RArmFB, 0f)));
                gkc.Keys.Add(new PoseKey(gkcc * 0.5f, P("RootT.y", -0.10f, LLL, -0.45f, RLL, -0.45f, LULfb, 0.25f, RULfb, 0.25f, LArmDU, 0.55f, RArmDU, 0.55f, LArmFB, 0.50f, RArmFB, 0.50f)));
                gkc.Keys.Add(new PoseKey(gkcc, P("RootT.y", -0.06f, LLL, -0.35f, RLL, -0.35f, LArmDU, 0.65f, RArmDU, 0.65f, LArmFB, 0.80f, RArmFB, 0.80f, SpFB, 0.22f, Nod, -0.15f)));
                gkc.Keys.Add(new PoseKey(gkcc + 0.28f, P("RootT.y", -0.08f, LLL, -0.38f, RLL, -0.38f, LArmDU, 0.25f, RArmDU, 0.25f, LArmFB, 0.45f, RArmFB, 0.45f, SpFB, 0.28f)));
                gkc.Keys.Add(new PoseKey(gkc.Length, P("RootT.y", 0f, LArmDU, 0f, RArmDU, 0f, LArmFB, 0f, RArmFB, 0f)));
                yield return gkc;

                // GkDiveHigh_R: explosive airborne leap toward top corner, full reach at contact, land on side.
                ClipSpec gkh = Spec(AnimStateNames.GkDiveHigh, "Gen_GkDiveHigh_R", AnimActionKind.GkDiveHigh);
                float gkhc = gkh.ContactTime;
                gkh.Keys.Add(new PoseKey(0f, P("RootT.x", 0f, "RootT.y", 0f, SpLR, 0f, LArmDU, 0f, RArmDU, 0f, LLL, 0f, RLL, 0f)));
                gkh.Keys.Add(new PoseKey(gkhc * 0.35f, P("RootT.x", 0.08f, "RootT.y", -0.18f, LLL, -0.65f, RLL, -0.55f, LULfb, 0.35f, RULfb, 0.35f, SpFB, 0.22f, LArmDU, 0.30f, RArmDU, 0.30f)));
                gkh.Keys.Add(new PoseKey(gkhc, P("RootT.x", 0.85f, "RootT.y", 0.28f, SpLR, 0.72f, LArmDU, 1f, RArmDU, 1f, LArmFB, 0.35f, RArmFB, 0.35f, LLL, 0f, RLL, -0.15f, LULio, 0.35f, Nod, 0.25f)));
                gkh.Keys.Add(new PoseKey(gkhc + 0.45f, P("RootT.x", 1.15f, "RootT.y", -0.70f, SpLR, 0.55f, LArmDU, 0.8f, RArmDU, 0.8f, LLL, -0.25f, RLL, -0.40f)));
                gkh.Keys.Add(new PoseKey(gkh.Length, P("RootT.x", 1.15f, "RootT.y", -0.82f, SpLR, 0.30f, LArmDU, 0.40f, RArmDU, 0.50f, LLL, -0.45f, RLL, -0.50f)));
                gkh.Hops.Add((gkhc, 0.21f));
                yield return gkh;

                // GkDiveLow_R: low collapsing side dive along turf for bottom-corner saves.
                ClipSpec gkl = Spec(AnimStateNames.GkDiveLow, "Gen_GkDiveLow_R", AnimActionKind.GkDiveLow);
                float gklc = gkl.ContactTime;
                gkl.Keys.Add(new PoseKey(0f, P("RootT.x", 0f, "RootT.y", 0f, SpLR, 0f, LArmDU, 0f, RArmDU, 0f, LLL, 0f, RLL, 0f)));
                gkl.Keys.Add(new PoseKey(gklc * 0.35f, P("RootT.x", 0.12f, "RootT.y", -0.24f, LLL, -0.70f, RLL, -0.60f, LULfb, 0.35f, RULfb, 0.35f, SpFB, 0.25f, LArmDU, 0.25f, RArmDU, 0.25f)));
                gkl.Keys.Add(new PoseKey(gklc, P("RootT.x", 0.85f, "RootT.y", -0.48f, SpLR, 0.78f, LArmDU, 0.90f, RArmDU, 0.95f, LArmFB, 0.40f, RArmFB, 0.40f, LLL, -0.20f, RLL, -0.25f, LULio, 0.30f)));
                gkl.Keys.Add(new PoseKey(gklc + 0.40f, P("RootT.x", 1.05f, "RootT.y", -0.78f, SpLR, 0.50f, LArmDU, 0.65f, RArmDU, 0.75f, LLL, -0.35f, RLL, -0.45f)));
                gkl.Keys.Add(new PoseKey(gkl.Length, P("RootT.x", 1.05f, "RootT.y", -0.82f, SpLR, 0.30f, LArmDU, 0.40f, RArmDU, 0.45f, LLL, -0.45f, RLL, -0.50f)));
                yield return gkl;

                // Volley_R: torso leans away from ball while right leg whips across at waist height.
                ClipSpec vol = Spec(AnimStateNames.Volley, "Gen_Volley_R", AnimActionKind.Volley);
                float vc = vol.ContactTime;
                vol.Keys.Add(new PoseKey(0f, P(RULfb, 0f, RULio, 0f, RLL, 0f, SpLR, 0f)));
                vol.Keys.Add(new PoseKey(vc * 0.50f, P(RULfb, -0.35f, RULio, 0.45f, RLL, -0.75f, LLL, -0.30f, SpLR, -0.30f, SpTw, -0.35f, LArmDU, 0.55f, RArmDU, 0.40f, "RootT.y", -0.05f)));
                vol.Keys.Add(new PoseKey(vc, P(RULfb, 0.78f, RULio, 0.52f, RULtw, 0.25f, RLL, -0.10f, RFoot, -0.35f, LLL, -0.35f, SpLR, -0.45f, SpFB, 0.12f, SpTw, 0.25f, LArmDU, 0.65f, RArmDU, 0.45f, "RootT.y", -0.04f, Nod, -0.25f)));
                vol.Keys.Add(new PoseKey(vc + 0.25f, P(RULfb, 0.60f, RULio, 0.20f, RLL, -0.20f, SpLR, -0.22f, SpTw, 0.35f, "RootT.y", -0.02f)));
                vol.Keys.Add(new PoseKey(vol.Length, P(RULfb, 0f, RULio, 0f, RLL, 0f, SpLR, 0f)));
                yield return vol;

                // PowerShot_R: deep back-swing, explosive torso snap through the ball, follow-through hop.
                ClipSpec pwr = Spec(AnimStateNames.PowerShot, "Gen_PowerShot_R", AnimActionKind.PowerShot);
                float pc = pwr.ContactTime;
                pwr.Keys.Add(new PoseKey(0f, P(RULfb, 0f, RLL, 0f, SpFB, 0f, "RootT.y", 0f)));
                pwr.Keys.Add(new PoseKey(pc * 0.55f, P(RULfb, -0.75f, RLL, -0.98f, LLL, -0.22f, SpFB, -0.10f, SpTw, -0.30f, LArmDU, 0.60f, LArmFB, 0.45f, RArmDU, 0.30f, RArmFB, -0.35f, "RootT.y", -0.04f)));
                pwr.Keys.Add(new PoseKey(pc, P(RULfb, 0.52f, RLL, -0.05f, RFoot, -0.42f, LLL, -0.32f, SpFB, 0.28f, ChFB, 0.20f, SpTw, 0.20f, Nod, -0.38f, LArmDU, 0.55f, LArmFB, 0.20f, RArmDU, 0.35f, "RootT.y", -0.06f)));
                pwr.Keys.Add(new PoseKey(pc + (pwr.Length - pc) * 0.45f, P(RULfb, 0.85f, RLL, -0.15f, LLL, -0.18f, SpFB, 0.15f, SpTw, 0.35f, LArmDU, 0.40f, RArmDU, 0.25f, "RootT.y", 0.04f)));
                pwr.Keys.Add(new PoseKey(pwr.Length, P(RULfb, 0f, RLL, 0f, SpFB, 0f, "RootT.y", 0f)));
                yield return pwr;

                // Celebrate_KneeSlide: drop onto both knees gliding forward with chest proud and arms wide, then rise.
                ClipSpec cs = Spec(AnimStateNames.CelebrateSlide, "Gen_Celebrate_KneeSlide", AnimActionKind.CelebrateSlide);
                cs.Keys.Add(new PoseKey(0f, P("RootT.y", 0f, RLL, 0f, LLL, 0f, LArmDU, 0f, RArmDU, 0f)));
                cs.Keys.Add(new PoseKey(0.30f, P("RootT.y", -0.35f, RLL, -0.80f, LLL, -0.80f, RULfb, 0.42f, LULfb, 0.42f, SpFB, -0.15f, LArmDU, 0.55f, RArmDU, 0.55f)));
                cs.Keys.Add(new PoseKey(0.65f, P("RootT.y", -0.48f, RLL, -0.95f, LLL, -0.95f, RULfb, 0.48f, LULfb, 0.48f, SpFB, -0.25f, ChFB, -0.20f, Nod, 0.25f, LArmDU, 0.82f, RArmDU, 0.82f, LArmFB, -0.20f, RArmFB, -0.20f)));
                cs.Keys.Add(new PoseKey(1.55f, P("RootT.y", -0.46f, RLL, -0.92f, LLL, -0.92f, RULfb, 0.45f, LULfb, 0.45f, SpFB, -0.20f, LArmDU, 0.75f, RArmDU, 0.75f)));
                cs.Keys.Add(new PoseKey(2.05f, P("RootT.y", -0.15f, RLL, -0.35f, LLL, -0.35f, RULfb, 0.15f, LULfb, 0.15f, LArmDU, 0.25f, RArmDU, 0.25f)));
                cs.Keys.Add(new PoseKey(cs.Length, P("RootT.y", 0f, RLL, 0f, LLL, 0f, LArmDU, 0f, RArmDU, 0f)));
                yield return cs;

                // Celebrate_JumpFist: crouch load, vertical leap with fist pump, energetic landing.
                ClipSpec cj = Spec(AnimStateNames.CelebrateJump, "Gen_Celebrate_JumpFist", AnimActionKind.CelebrateJump);
                cj.Keys.Add(new PoseKey(0f, P("RootT.y", 0f, RLL, 0f, LLL, 0f, RArmDU, 0f, LArmDU, 0f)));
                cj.Keys.Add(new PoseKey(0.25f, P("RootT.y", -0.14f, RLL, -0.55f, LLL, -0.55f, RULfb, 0.32f, LULfb, 0.32f, SpFB, 0.20f, RArmDU, 0.15f, LArmDU, 0.15f)));
                cj.Keys.Add(new PoseKey(0.65f, P("RootT.y", 0.35f, RLL, -0.25f, LLL, -0.10f, RULfb, 0.20f, SpFB, -0.18f, ChFB, -0.15f, Nod, 0.22f, RArmDU, 1.0f, RArmFB, 0.45f, LArmDU, 0.55f, LArmFB, -0.20f)));
                cj.Keys.Add(new PoseKey(1.15f, P("RootT.y", -0.10f, RLL, -0.45f, LLL, -0.45f, RULfb, 0.25f, LULfb, 0.25f, RArmDU, 0.70f, LArmDU, 0.35f)));
                cj.Keys.Add(new PoseKey(1.55f, P("RootT.y", 0.08f, RLL, -0.15f, LLL, -0.15f, RArmDU, 0.45f, LArmDU, 0.25f)));
                cj.Keys.Add(new PoseKey(cj.Length, P("RootT.y", 0f, RLL, 0f, LLL, 0f, RArmDU, 0f, LArmDU, 0f)));
                cj.Hops.Add((0.65f, 0.35f));
                cj.Hops.Add((1.55f, 0.08f));
                yield return cj;
            }
        }
    }
}
