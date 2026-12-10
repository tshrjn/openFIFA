using System;
using System.Collections.Generic;
using System.Linq;
using OpenFifa.Core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace OpenFifa.Editor
{
    /// <summary>
    /// Builds the footballer animation set on first import:
    ///  1. Placeholder humanoid action clips (muscle-curve blockouts) for the actions the CC0 libraries lack
    ///     (pass, shot, cross, first touch, header, standing tackle, goalkeeper dive, jockey). Each clip keys its contact
    ///     pose at <see cref="ActionClipProfile.ContactTime"/> and fires <see cref="AnimStateNames.ContactEvent"/> there.
    ///  2. Assets/Animations/Controllers/Footballer.controller: locomotion blend tree (Quaternius idle/walk/jog/sprint +
    ///     jockey) and one state per action, with the parameter names PlayerAnimationDriver expects.
    /// Menu: OpenFifa/Animation/Build Footballer Animator. Batchmode: -executeMethod OpenFifa.Editor.FootballAnimationBuilder.BuildAll
    /// Clip poses are deltas on top of the Quaternius idle pose, so they stay plausible on any humanoid. They are
    /// blockouts to be replaced by mocap; tune the deltas in <see cref="Poses"/>.
    /// </summary>
    public static class FootballAnimationBuilder
    {
        public const string GeneratedDir = "Assets/Animations/Generated";
        public const string ControllerDir = "Assets/Animations/Controllers";
        public const string ControllerPath = ControllerDir + "/Footballer.controller";
        public const string Ual1Path = "Assets/Animations/Quaternius/UAL1/UAL1_Standard.fbx";
        public const string Ual2Path = "Assets/Animations/Quaternius/UAL2/UAL2_Standard.fbx";

        /// <summary>
        /// Natural speeds (m/s) used as blend-tree positions: the measured clip speeds in <see cref="LocomotionGaitTable"/>
        /// (PlayerAnimationDriver's <see cref="LocomotionGaitSolver"/> uses the same table to set the playback rate).
        /// </summary>
        public static readonly float WalkSpeed = LocomotionGaitTable.WalkSpeed, JogSpeed = LocomotionGaitTable.JogSpeed,
            SprintSpeed = LocomotionGaitTable.SprintSpeed, JockeySpeed = LocomotionGaitTable.JockeySpeed,
            BackpedalSpeed = LocomotionGaitTable.BackpedalSpeed;

        [MenuItem("OpenFootball/Animation/Build Footballer Animator")]
        public static void BuildAll()
        {
            EnsureFolder(GeneratedDir);
            EnsureFolder(ControllerDir);
            ReimportIfStale(Ual1Path);
            ReimportIfStale(Ual2Path);
            var neutral = NeutralPose.Sample();
            var clips = new Dictionary<string, AnimationClip>();
            foreach (ClipSpec spec in Poses.All())
                clips[spec.StateName] = WriteClip(spec, neutral);
            BuildController(clips);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log($"[FootballAnimationBuilder] Built {clips.Count} generated clips and {ControllerPath}");
            CheckMeasuredSpeeds(clips.TryGetValue("Jockey", out AnimationClip jk) ? jk : null,
                clips.TryGetValue(SideStepState, out AnimationClip sst) ? sst : null);
        }

        /// <summary>
        /// Reimports a Quaternius FBX whose stored clip settings predate the current postprocessor (e.g. root rotation
        /// still "Original"), so the controller is never built on clips that face the wrong way.
        /// </summary>
        private static void ReimportIfStale(string fbxPath)
        {
            if (!(AssetImporter.GetAtPath(fbxPath) is ModelImporter importer)) return;
            bool stale = importer.clipAnimations.Any(c => !c.keepOriginalOrientation || !c.lockRootRotation ||
                Mathf.Abs(Mathf.DeltaAngle(c.rotationOffset, QuaterniusImportPostprocessor.OrientationOffsetDeg)) > 0.5f);
            if (!stale) return;
            Debug.Log($"[FootballAnimationBuilder] Reimporting {fbxPath} (clip root settings are stale)");
            AssetDatabase.ImportAsset(fbxPath, ImportAssetOptions.ForceUpdate);
        }

        /// <summary>Warns when a clip's measured natural speed drifts from LocomotionGaitTable by more than 12%.</summary>
        private static void CheckMeasuredSpeeds(AnimationClip jockey, AnimationClip sideStep)
        {
            void Check(AnimationClip clip, float table, bool lateral)
            {
                if (clip == null) return;
                float measured = Mathf.Abs(LocomotionClipMeasure.Measure(clip, lateral).StanceSpeed);
                string msg = $"[FootballAnimationBuilder] {clip.name}: measured {measured:F2} m/s, table {table:F2} m/s";
                if (Mathf.Abs(measured - table) > 0.12f * table) Debug.LogWarning(msg + " -> update LocomotionGaitTable");
                else Debug.Log(msg);
            }
            Check(LibraryClip(Ual1Path, "Walk_Loop"), WalkSpeed, false);
            Check(LibraryClip(Ual1Path, "Jog_Fwd_Loop"), JogSpeed, false);
            Check(LibraryClip(Ual1Path, "Sprint_Loop"), SprintSpeed, false);
            Check(jockey, JockeySpeed, true);
            Check(sideStep, JockeySpeed, true); // shares the jockey's slot in the tree
            string facing = LocomotionClipMeasure.RuntimeFacingReport();
            if (facing.Contains("BACKWARDS")) Debug.LogError("[FootballAnimationBuilder] Locomotion runs backwards:\n" + facing);
            else Debug.Log("[FootballAnimationBuilder] Runtime facing:\n" + facing);
        }

        // ------------------------------------------------------------------ clip writing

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

            // Every muscle that any key touches, plus root channels, is written as a curve over all keys.
            var channels = new HashSet<string>(spec.Keys.SelectMany(k => k.Deltas.Keys));
            foreach (string ch in channels)
            {
                var curve = new AnimationCurve();
                foreach (PoseKey k in spec.Keys)
                {
                    float baseValue = neutral.Get(ch);
                    float delta = k.Deltas.TryGetValue(ch, out float d) ? d : 0f;
                    float v = ch.StartsWith("Root", StringComparison.Ordinal) ? baseValue + delta : Mathf.Clamp(baseValue + delta, -1f, 1f);
                    curve.AddKey(new Keyframe(k.Time, v));
                }
                for (int i = 0; i < curve.length; i++)
                {
                    AnimationUtility.SetKeyLeftTangentMode(curve, i, AnimationUtility.TangentMode.ClampedAuto);
                    AnimationUtility.SetKeyRightTangentMode(curve, i, AnimationUtility.TangentMode.ClampedAuto);
                }
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), ch), curve);
            }

            // Root channels not keyed by the spec hold the neutral body position/rotation (keeps feet on the ground).
            foreach (string q in new[] { "RootT.x", "RootT.y", "RootT.z", "RootQ.x", "RootQ.y", "RootQ.z", "RootQ.w" })
            {
                if (channels.Contains(q)) continue;
                var c = AnimationCurve.Constant(0f, spec.Length, neutral.Get(q));
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), q), c);
            }

            AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = spec.Loop;
            settings.loopBlend = spec.Loop;
            settings.loopBlendOrientation = true;
            settings.loopBlendPositionY = true;
            settings.loopBlendPositionXZ = true;
            settings.keepOriginalOrientation = true;
            settings.keepOriginalPositionY = true;
            settings.keepOriginalPositionXZ = true;
            settings.stopTime = spec.Length;
            AnimationUtility.SetAnimationClipSettings(clip, settings);

            AnimationUtility.SetAnimationEvents(clip, spec.ContactTime > 0f
                ? new[] { new AnimationEvent { time = spec.ContactTime, functionName = AnimStateNames.ContactEvent } }
                : Array.Empty<AnimationEvent>());

            EditorUtility.SetDirty(clip);
            return clip;
        }

        // ------------------------------------------------------------------ controller

        private static void BuildController(Dictionary<string, AnimationClip> generated)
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
            layers[0].iKPass = true; // PlayerAnimationDriver applies contact/plant IK in OnAnimatorIK
            ctrl.layers = layers;
            AnimatorStateMachine sm = ctrl.layers[0].stateMachine;

            // Locomotion
            AnimatorState loco = ctrl.CreateBlendTreeInController(AnimStateNames.Locomotion, out BlendTree tree, 0);
            tree.blendType = BlendTreeType.FreeformDirectional2D;
            tree.blendParameter = AnimStateNames.ParamStrafe;
            tree.blendParameterY = AnimStateNames.ParamForward;
            tree.useAutomaticThresholds = false;
            AnimationClip idle = LibraryClip(Ual1Path, "Idle_Loop");
            AnimationClip walk = LibraryClip(Ual1Path, "Walk_Loop");
            AnimationClip jog = LibraryClip(Ual1Path, "Jog_Fwd_Loop");
            AnimationClip sprint = LibraryClip(Ual1Path, "Sprint_Loop");
            generated.TryGetValue("Jockey", out AnimationClip jockey);
            generated.TryGetValue(SideStepState, out AnimationClip sideStep);
            AddIdleTree(tree, idle, Gen(generated, IdleWeightShiftState), Gen(generated, IdleReadyState));
            AddChild(tree, walk, new Vector2(0f, WalkSpeed), 1f, false);
            AddChild(tree, jog, new Vector2(0f, JogSpeed), 1f, false);
            AddChild(tree, sprint, new Vector2(0f, SprintSpeed), 1f, false);
            AddChild(tree, walk, new Vector2(0f, -BackpedalSpeed), -1f, false); // backpedal: walk reversed
            AddSideTree(tree, sideStep, jockey, JockeySpeed, false);
            AddSideTree(tree, sideStep, jockey, -JockeySpeed, true);
            loco.speedParameterActive = true;
            loco.speedParameter = AnimStateNames.ParamLocoRate;
            sm.defaultState = loco;

            // Actions
            AnimatorState getUp = AddAction(sm, AnimStateNames.GetUp, LibraryClip(Ual2Path, "LayToIdle"), loco, 0.9f, false);
            AddAction(sm, AnimStateNames.Pass, Gen(generated, AnimStateNames.Pass), loco, 0.85f, true);
            AddAction(sm, AnimStateNames.Shot, Gen(generated, AnimStateNames.Shot), loco, 0.85f, true);
            AddAction(sm, AnimStateNames.Cross, Gen(generated, AnimStateNames.Cross), loco, 0.85f, true);
            AddAction(sm, AnimStateNames.FirstTouch, Gen(generated, AnimStateNames.FirstTouch), loco, 0.8f, true);
            AddAction(sm, AnimStateNames.Header, Gen(generated, AnimStateNames.Header), loco, 0.9f, true);
            AddAction(sm, AnimStateNames.StandingTackle, Gen(generated, AnimStateNames.StandingTackle), loco, 0.85f, true);
            AnimatorState slide = AddAction(sm, AnimStateNames.SlideTackle, LibraryClip(Ual2Path, "Slide_Start"), null, 0f, true);
            AnimatorState slideExit = sm.AddState("TackleSlideExit");
            slideExit.motion = LibraryClip(Ual2Path, "Slide_Exit");
            Exit(slide, slideExit, 0.95f, 0.05f);
            Exit(slideExit, loco, 0.9f, 0.15f);
            AnimatorState dive = AddAction(sm, AnimStateNames.GoalkeeperDive, Gen(generated, AnimStateNames.GoalkeeperDive), null, 0f, true);
            Exit(dive, getUp, 0.98f, 0.2f);
            AnimatorState fall = AddAction(sm, AnimStateNames.Fall, LibraryClip(Ual2Path, "Hit_Knockback"), null, 0f, true);
            Exit(fall, getUp, 0.95f, 0.15f);
            AnimatorState celebrate = AddAction(sm, AnimStateNames.Celebrate, LibraryClip(Ual1Path, "Dance_Loop"), null, 0f, true);
            Exit(celebrate, loco, 2.5f, 0.3f); // Dance_Loop is 1 s: play it 2.5 times
            AddAction(sm, AnimStateNames.GoalkeeperThrow, LibraryClip(Ual2Path, "OverhandThrow"), loco, 0.9f, true);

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

        /// <summary>Generated idle clips (not action states): keys into the generated-clip dictionary.</summary>
        public const string IdleWeightShiftState = "IdleWeightShift", IdleReadyState = "IdleReady";

        /// <summary>
        /// The idle slot of the locomotion tree, as nested 1D trees: Ready (0 = standing idles, 1 = ready stance) over
        /// IdleVariant (0 = Quaternius Idle_Loop, 1 = weight-shift idle). PlayerAnimationDriver drives both from
        /// <see cref="IdleVariety"/> and offsets/varies each player's idle phase and rate, so players never idle in sync.
        /// Missing generated clips fall back to the plain idle.
        /// </summary>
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

        /// <summary>Generated upright side-step (not an action state): key into the generated-clip dictionary.</summary>
        public const string SideStepState = "SideStep";

        /// <summary>
        /// A sideways slot of the locomotion tree as a 1D tree over Guard: the upright side-step (0, attackers moving
        /// across while watching the ball) to the low jockey shuffle (1, defenders). Both clips cover the same lateral
        /// speed, so the slot keeps its place in the 2D tree. The left slot mirrors both.
        /// </summary>
        private static void AddSideTree(BlendTree loco, AnimationClip sideStep, AnimationClip jockey, float x, bool mirror)
        {
            if (jockey == null) return;
            if (sideStep == null)
            {
                AddChild(loco, jockey, new Vector2(x, 0f), 1f, mirror);
                return;
            }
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

        private static void AddFloat(AnimatorController ctrl, string name, float defaultValue)
        {
            ctrl.AddParameter(new AnimatorControllerParameter
            {
                name = name,
                type = AnimatorControllerParameterType.Float,
                defaultFloat = defaultValue,
            });
        }

        private static void AddChild(BlendTree tree, Motion motion, Vector2 position, float timeScale, bool mirror)
        {
            if (motion == null) return;
            tree.AddChild(motion, position);
            ChildMotion[] children = tree.children;
            children[children.Length - 1].timeScale = timeScale;
            children[children.Length - 1].mirror = mirror;
            tree.children = children;
        }

        private static AnimatorState AddAction(AnimatorStateMachine sm, string name, Motion motion, AnimatorState exitTo,
            float exitTime, bool rateAndMirror)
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

        // ------------------------------------------------------------------ neutral pose

        /// <summary>Muscle values of the Quaternius idle pose; generated poses are deltas on top of it.</summary>
        private sealed class NeutralPose
        {
            private readonly Dictionary<string, float> _values = new Dictionary<string, float>();

            public float Get(string channel) => _values.TryGetValue(channel, out float v) ? v : Default(channel);

            private static float Default(string channel)
            {
                switch (channel)
                {
                    case "RootT.y": return 1f;      // normalized body height of a standing humanoid
                    case "RootQ.w": return 1f;
                    default: return 0f;
                }
            }

            public static NeutralPose Sample()
            {
                var pose = new NeutralPose();
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(Ual2Path);
                AnimationClip idle = LibraryClip(Ual1Path, "Idle_Loop");
                if (model == null || idle == null)
                {
                    Debug.LogWarning("[FootballAnimationBuilder] Could not sample the idle pose; using zero muscles.");
                    return pose;
                }

                GameObject go = UnityEngine.Object.Instantiate(model);
                go.hideFlags = HideFlags.HideAndDontSave;
                try
                {
                    var animator = go.GetComponent<Animator>();
                    if (animator == null || animator.avatar == null || !animator.avatar.isHuman)
                    {
                        Debug.LogWarning("[FootballAnimationBuilder] UAL2 model has no humanoid avatar yet; import it as Humanoid first.");
                        return pose;
                    }
                    go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                    idle.SampleAnimation(go, 0f);
                    var handler = new HumanPoseHandler(animator.avatar, go.transform);
                    var hp = new HumanPose();
                    handler.GetHumanPose(ref hp);
                    for (int i = 0; i < hp.muscles.Length && i < HumanTrait.MuscleCount; i++)
                        pose._values[HumanTrait.MuscleName[i]] = hp.muscles[i];
                    float scale = animator.humanScale > 1e-4f ? animator.humanScale : 1f;
                    float bodyY = hp.bodyPosition.y / scale;
                    if (bodyY > 0.6f && bodyY < 1.4f) pose._values["RootT.y"] = bodyY;
                    handler.Dispose();
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(go);
                }
                return pose;
            }
        }

        // ------------------------------------------------------------------ pose specs

        private sealed class PoseKey
        {
            public readonly float Time;
            public readonly Dictionary<string, float> Deltas;
            public PoseKey(float time, Dictionary<string, float> deltas) { Time = time; Deltas = deltas; }
        }

        private sealed class ClipSpec
        {
            public string StateName;
            public string ClipName;
            public float Length;
            public float ContactTime;
            public bool Loop;
            public List<PoseKey> Keys = new List<PoseKey>();
        }

        /// <summary>
        /// Blockout key poses, right-side versions (left uses the Mirror parameter). Values are muscle deltas in [-1,1]
        /// from the idle pose. Unity muscle signs: Upper Leg Front-Back + = leg forward; Lower Leg Stretch - = knee bent;
        /// Spine/Chest Front-Back + = lean forward; Arm Down-Up + = arm up; RootT is body offset in normalized units.
        /// </summary>
        private static class Poses
        {
            private const string RULfb = "Right Upper Leg Front-Back", RULio = "Right Upper Leg In-Out", RULtw = "Right Upper Leg Twist In-Out";
            private const string RLL = "Right Lower Leg Stretch", RFoot = "Right Foot Up-Down";
            private const string LULfb = "Left Upper Leg Front-Back", LULio = "Left Upper Leg In-Out", LULtw = "Left Upper Leg Twist In-Out", LLL = "Left Lower Leg Stretch", LFoot = "Left Foot Up-Down";
            private const string SpFB = "Spine Front-Back", SpLR = "Spine Left-Right", SpTw = "Spine Twist Left-Right";
            private const string ChFB = "Chest Front-Back", Nod = "Head Nod Down-Up";
            private const string LArmDU = "Left Arm Down-Up", LArmFB = "Left Arm Front-Back", RArmDU = "Right Arm Down-Up", RArmFB = "Right Arm Front-Back";

            private static Dictionary<string, float> P(params object[] kv)
            {
                var d = new Dictionary<string, float>();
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
                    Length = length > 0f ? length : p.ClipLength,
                    ContactTime = kind == AnimActionKind.None ? 0f : p.ContactTime,
                    Loop = loop,
                };
            }

            private static ClipSpec Kick(string state, string clip, AnimActionKind kind, float swing, float follow, float open, float lean)
            {
                ClipSpec s = Spec(state, clip, kind);
                float c = s.ContactTime, len = s.Length;
                var rest = P(RULfb, 0, RLL, 0);
                s.Keys.Add(new PoseKey(0f, rest));
                s.Keys.Add(new PoseKey(c * 0.55f, P(RULfb, -0.55f * swing, RLL, -0.9f * swing, RULtw, open, LLL, -0.15f,
                    SpFB, 0.1f, SpTw, -0.15f * swing, LArmDU, 0.35f, LArmFB, 0.3f, RArmDU, 0.2f, RArmFB, -0.2f, "RootT.y", -0.03f)));
                s.Keys.Add(new PoseKey(c, P(RULfb, 0.35f * swing, RLL, -0.05f, RULtw, open, RULio, -0.1f, RFoot, -0.3f * swing,
                    LLL, -0.25f, SpFB, 0.15f + lean, SpTw, 0.1f, Nod, -0.35f, LArmDU, 0.45f, LArmFB, 0.1f, RArmDU, 0.25f, "RootT.y", -0.05f)));
                s.Keys.Add(new PoseKey(c + (len - c) * 0.45f, P(RULfb, 0.35f * swing + follow, RLL, -0.1f, RULtw, open * 0.5f,
                    LLL, -0.15f, SpFB, 0.05f, SpTw, 0.2f, Nod, -0.15f, LArmDU, 0.25f, RArmDU, 0.15f, "RootT.y", -0.02f)));
                s.Keys.Add(new PoseKey(len, rest));
                return s;
            }

            public static IEnumerable<ClipSpec> All()
            {
                yield return Kick(AnimStateNames.Pass, "Gen_Pass_R", AnimActionKind.Pass, swing: 0.7f, follow: 0.15f, open: 0.55f, lean: 0.05f);
                yield return Kick(AnimStateNames.Shot, "Gen_Shot_R", AnimActionKind.Shot, swing: 1.0f, follow: 0.45f, open: 0.05f, lean: 0.1f);
                yield return Kick(AnimStateNames.Cross, "Gen_Cross_R", AnimActionKind.Cross, swing: 0.95f, follow: 0.35f, open: 0.35f, lean: -0.1f);
                yield return Kick(AnimStateNames.FirstTouch, "Gen_FirstTouch_R", AnimActionKind.FirstTouch, swing: 0.35f, follow: 0.0f, open: 0.5f, lean: 0.1f);

                // Header: crouch, jump, arch back, snap forward through the ball, land.
                ClipSpec h = Spec(AnimStateNames.Header, "Gen_Header", AnimActionKind.Header);
                float hc = h.ContactTime;
                h.Keys.Add(new PoseKey(0f, P("RootT.y", 0f, LLL, 0f, RLL, 0f, LULfb, 0f, RULfb, 0f)));
                h.Keys.Add(new PoseKey(hc * 0.4f, P("RootT.y", -0.12f, LLL, -0.6f, RLL, -0.6f, LULfb, 0.35f, RULfb, 0.35f, SpFB, 0.2f, LArmDU, -0.1f, RArmDU, -0.1f)));
                h.Keys.Add(new PoseKey(hc * 0.75f, P("RootT.y", 0.25f, LLL, 0f, RLL, -0.2f, RULfb, 0.2f, SpFB, -0.35f, ChFB, -0.3f, Nod, 0.3f, LArmDU, 0.5f, RArmDU, 0.5f)));
                h.Keys.Add(new PoseKey(hc, P("RootT.y", 0.3f, LLL, -0.1f, RLL, -0.3f, RULfb, 0.3f, SpFB, 0.3f, ChFB, 0.25f, Nod, -0.4f, LArmDU, 0.3f, RArmDU, 0.3f)));
                h.Keys.Add(new PoseKey(hc + 0.3f, P("RootT.y", -0.1f, LLL, -0.5f, RLL, -0.5f, LULfb, 0.3f, RULfb, 0.3f, SpFB, 0.15f)));
                h.Keys.Add(new PoseKey(h.Length, P("RootT.y", 0f, LLL, 0f, RLL, 0f, LULfb, 0f, RULfb, 0f)));
                yield return h;

                // Standing tackle: lunge and poke the ball with the right foot, support knee bent.
                ClipSpec t = Spec(AnimStateNames.StandingTackle, "Gen_TackleStand_R", AnimActionKind.StandingTackle);
                float tc = t.ContactTime;
                t.Keys.Add(new PoseKey(0f, P(RULfb, 0f, LLL, 0f, RLL, 0f, "RootT.y", 0f)));
                t.Keys.Add(new PoseKey(tc * 0.5f, P(RULfb, 0.2f, RLL, -0.5f, LLL, -0.35f, SpFB, 0.25f, "RootT.y", -0.08f, LArmDU, 0.3f, RArmDU, 0.3f)));
                t.Keys.Add(new PoseKey(tc, P(RULfb, 0.75f, RLL, -0.05f, RULtw, 0.3f, RFoot, 0.2f, LLL, -0.6f, LULfb, -0.1f, SpFB, 0.35f, "RootT.y", -0.18f, LArmDU, 0.45f, RArmDU, 0.35f, Nod, -0.3f)));
                t.Keys.Add(new PoseKey(tc + 0.25f, P(RULfb, 0.5f, RLL, -0.2f, LLL, -0.45f, SpFB, 0.25f, "RootT.y", -0.12f)));
                t.Keys.Add(new PoseKey(t.Length, P(RULfb, 0f, LLL, 0f, RLL, 0f, "RootT.y", 0f)));
                yield return t;

                // Goalkeeper dive to the right: load, launch sideways with arms up, land on the side.
                ClipSpec g = Spec(AnimStateNames.GoalkeeperDive, "Gen_GkDive_R", AnimActionKind.GoalkeeperDive);
                float gc = g.ContactTime;
                g.Keys.Add(new PoseKey(0f, P("RootT.x", 0f, "RootT.y", 0f, SpLR, 0f, LArmDU, 0f, RArmDU, 0f, LLL, 0f, RLL, 0f)));
                g.Keys.Add(new PoseKey(gc * 0.35f, P("RootT.x", 0.05f, "RootT.y", -0.15f, LLL, -0.6f, RLL, -0.5f, LULfb, 0.3f, RULfb, 0.3f, SpFB, 0.2f, LArmDU, 0.2f, RArmDU, 0.2f)));
                g.Keys.Add(new PoseKey(gc, P("RootT.x", 0.75f, "RootT.y", -0.25f, SpLR, 0.6f, LArmDU, 1f, RArmDU, 1f, LArmFB, 0.3f, RArmFB, 0.3f, LLL, 0f, RLL, -0.2f, LULio, 0.3f, Nod, 0.2f)));
                g.Keys.Add(new PoseKey(gc + 0.4f, P("RootT.x", 1.0f, "RootT.y", -0.75f, SpLR, 0.5f, LArmDU, 0.8f, RArmDU, 0.8f, LLL, -0.2f, RLL, -0.4f)));
                g.Keys.Add(new PoseKey(g.Length, P("RootT.x", 1.0f, "RootT.y", -0.8f, SpLR, 0.3f, LArmDU, 0.4f, RArmDU, 0.5f, LLL, -0.4f, RLL, -0.5f)));
                yield return g;

                // Jockey: low side-shuffle to the right (mirrored in the blend tree for the left), 0.7 s loop. Unlike the
                // first blockout (legs splayed in place, 0.4 m/s of foot travel), the planted foot sweeps toward the body's
                // centre while the other leg steps out, so the shuffle covers ground: LocomotionClipMeasure reads its
                // natural lateral speed into LocomotionGaitTable.JockeySpeed.
                ClipSpec j = Spec("Jockey", "Gen_Jockey_R_Loop", AnimActionKind.None, loop: true, length: 0.7f);
                Dictionary<string, float> J(float rio, float lio, float rLift, float lLift, float y) => P(
                    "RootT.y", y, RULio, rio, LULio, lio,
                    RLL, -0.4f - 0.3f * rLift, LLL, -0.4f - 0.3f * lLift,
                    RULfb, 0.25f + 0.15f * rLift, LULfb, 0.25f + 0.15f * lLift,
                    SpFB, 0.2f, SpLR, 0.04f * (rio - lio), LArmDU, 0.2f, RArmDU, 0.2f, LArmFB, 0.15f, RArmFB, 0.15f);
                j.Keys.Add(new PoseKey(0f, J(0.45f, 0.35f, 0f, 0f, -0.1f)));      // wide: right foot just landed
                j.Keys.Add(new PoseKey(0.175f, J(0.25f, 0.12f, 0f, 1f, -0.07f))); // left foot lifts and closes in
                j.Keys.Add(new PoseKey(0.35f, J(0.02f, 0.02f, 0f, 0f, -0.06f)));  // feet together, left lands
                j.Keys.Add(new PoseKey(0.525f, J(0.28f, 0.16f, 1f, 0f, -0.08f))); // right foot lifts and steps out
                j.Keys.Add(new PoseKey(0.7f, J(0.45f, 0.35f, 0f, 0f, -0.1f)));
                yield return j;

                // Side-step (0.7 s loop): the jockey's foot pattern (same lateral travel, so the same natural speed) but
                // upright and relaxed: knees only soft, no crouch or hips back, trunk tall, arms loose. Attackers moving
                // across while they watch the ball use it; the defensive jockey is for the side without the ball.
                ClipSpec ss = Spec(SideStepState, "Gen_SideStep_R_Loop", AnimActionKind.None, loop: true, length: 0.7f);
                Dictionary<string, float> S(float rio, float lio, float rLift, float lLift, float y) => P(
                    "RootT.y", y, RULio, rio, LULio, lio,
                    RLL, -0.12f - 0.3f * rLift, LLL, -0.12f - 0.3f * lLift,
                    RULfb, 0.06f + 0.15f * rLift, LULfb, 0.06f + 0.15f * lLift,
                    SpFB, 0.03f, SpLR, 0.03f * (rio - lio), LArmDU, 0.04f, RArmDU, 0.04f, LArmFB, 0.05f, RArmFB, 0.05f);
                ss.Keys.Add(new PoseKey(0f, S(0.45f, 0.35f, 0f, 0f, -0.02f)));
                ss.Keys.Add(new PoseKey(0.175f, S(0.25f, 0.12f, 0f, 1f, 0f)));
                ss.Keys.Add(new PoseKey(0.35f, S(0.02f, 0.02f, 0f, 0f, 0.01f)));
                ss.Keys.Add(new PoseKey(0.525f, S(0.28f, 0.16f, 1f, 0f, 0f)));
                ss.Keys.Add(new PoseKey(0.7f, S(0.45f, 0.35f, 0f, 0f, -0.02f)));
                yield return ss;

                // Weight-shift idle (3 s loop): the weight rocks onto the left leg, back to centre, onto the right; the
                // free knee softens, the trunk counters, the head settles. Blended against Idle_Loop by IdleVariant.
                ClipSpec ws = Spec(IdleWeightShiftState, "Gen_Idle_WeightShift_Loop", AnimActionKind.None, loop: true, length: 3f);
                Dictionary<string, float> W(float shift) => P(
                    "RootT.x", 0.035f * shift, SpLR, -0.06f * shift, ChFB, 0.02f,
                    LLL, shift > 0f ? -0.18f * shift : 0f, RLL, shift < 0f ? 0.18f * shift : 0f,
                    LULio, 0.04f * shift, RULio, -0.04f * shift, Nod, -0.03f, LArmDU, 0.03f * shift, RArmDU, -0.03f * shift);
                ws.Keys.Add(new PoseKey(0f, W(0f)));
                ws.Keys.Add(new PoseKey(0.75f, W(-1f)));   // onto the left leg (right knee soft)
                ws.Keys.Add(new PoseKey(1.5f, W(0f)));
                ws.Keys.Add(new PoseKey(2.25f, W(1f)));    // onto the right leg
                ws.Keys.Add(new PoseKey(3f, W(0f)));
                yield return ws;

                // Ready stance (1.2 s loop): knees bent, hips back, chest over the toes, arms off the body, a small bounce
                // on the balls of the feet. Blended in by Ready when the ball is within 12-20 m.
                ClipSpec rd = Spec(IdleReadyState, "Gen_Ready_Loop", AnimActionKind.None, loop: true, length: 1.2f);
                Dictionary<string, float> R(float bounce) => P(
                    "RootT.y", -0.07f - 0.015f * bounce, LLL, -0.35f - 0.06f * bounce, RLL, -0.35f - 0.06f * bounce,
                    LULfb, 0.22f + 0.03f * bounce, RULfb, 0.22f + 0.03f * bounce, LULio, 0.08f, RULio, 0.08f,
                    SpFB, 0.18f, ChFB, 0.08f, Nod, 0.12f, LArmDU, 0.18f, RArmDU, 0.18f, LArmFB, 0.12f, RArmFB, 0.12f,
                    RFoot, 0.08f);
                rd.Keys.Add(new PoseKey(0f, R(0f)));
                rd.Keys.Add(new PoseKey(0.3f, R(1f)));
                rd.Keys.Add(new PoseKey(0.6f, R(0f)));
                rd.Keys.Add(new PoseKey(0.9f, R(1f)));
                rd.Keys.Add(new PoseKey(1.2f, R(0f)));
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
                yield return cj;
            }
        }
    }
}
