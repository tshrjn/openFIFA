using System;
using System.Collections.Generic;

namespace OpenFifa.Core
{
    public enum AnimDomain
    {
        OffBall = 0,
        OnBall = 1,
        Goalkeeper = 2,
    }

    /// <summary>
    /// Locomotion & athletic stride archetype (EA FC AcceleRATE / HyperMotion style) driving generalizable
    /// animation variant selection across all players without hardcoding per-player clips.
    /// </summary>
    public enum StrideArchetype
    {
        Controlled = 0,
        Explosive = 1,
        Lengthy = 2,
        TechnicalAgile = 3,
        StockyPower = 4,
    }

    public enum ContactSide
    {
        None = 0,
        Left = 1,
        Right = 2,
        Front = 3,
        Back = 4,
    }

    public enum SetPieceAnimContext
    {
        None = 0,
        Corner = 1,
        FreeKick = 2,
        Penalty = 3,
        ThrowIn = 4,
        GoalKick = 5,
    }

    /// <summary>
    /// All 44 football animation categories across Off-Ball (16), On-Ball (16), and Goalkeeper (12),
    /// each backed by at least 5 parameter-driven variants in <see cref="AnimationVariantCatalog"/>.
    /// </summary>
    public enum AnimCategory
    {
        // Off-Ball (16)
        OffBall_Stand = 0,
        OffBall_Walk = 1,
        OffBall_Run = 2,
        OffBall_Sprint = 3,
        OffBall_StartsStopsCuts = 4,
        OffBall_Jockey = 5,
        OffBall_JumpAerial = 6,
        OffBall_PushJostle = 7,
        OffBall_ShoulderChallenge = 8,
        OffBall_StandingTackle = 9,
        OffBall_SlideTackle = 10,
        OffBall_InterceptBlock = 11,
        OffBall_FallStumbleRecover = 12,
        OffBall_CallsReactions = 13,
        OffBall_Celebrate = 14,
        OffBall_SetPiece = 15,

        // On-Ball (16)
        OnBall_FirstTouch = 16,
        OnBall_Dribble = 17,
        OnBall_Shield = 18,
        OnBall_Pass = 19,
        OnBall_LowPass = 20,
        OnBall_ThroughBall = 21,
        OnBall_ChipLobPass = 22,
        OnBall_Cross = 23,
        OnBall_Shot = 24,
        OnBall_ChipShot = 25,
        OnBall_VolleyHeader = 26,
        OnBall_Skill1Star = 27,
        OnBall_Skill2StarBodyFeint = 28,
        OnBall_Skill2StarStepover = 29,
        OnBall_Skill2StarRollsDrags = 30,
        OnBall_Skill3Star = 31,

        // Goalkeeper (12)
        Gk_SetFootwork = 32,
        Gk_SaveLow = 33,
        Gk_SaveMid = 34,
        Gk_SaveHigh = 35,
        Gk_ReflexLegStar = 36,
        Gk_ParryGrounded = 37,
        Gk_CatchCrossAerial = 38,
        Gk_PunchClear = 39,
        Gk_SmotherSweeper = 40,
        Gk_ThrowDistribution = 41,
        Gk_FootDistribution = 42,
        Gk_ReactionsRecovery = 43,
    }

    public readonly struct PlayerAnimProfile
    {
        public readonly StrideArchetype Stride;
        public readonly int HeightCm;
        public readonly ActionSide PreferredFoot;
        public readonly int SkillStars;
        public readonly float Composure01;
        public readonly float Aggression01;
        public readonly float Fatigue01;
        public readonly bool IsGoalkeeper;
        public readonly int Seed;

        public PlayerAnimProfile(
            StrideArchetype stride = StrideArchetype.Controlled,
            int heightCm = 183,
            ActionSide preferredFoot = ActionSide.Right,
            int skillStars = 3,
            float composure01 = 0.7f,
            float aggression01 = 0.5f,
            float fatigue01 = 0.1f,
            bool isGoalkeeper = false,
            int seed = 0)
        {
            Stride = stride;
            HeightCm = heightCm > 0 ? heightCm : 183;
            PreferredFoot = preferredFoot;
            SkillStars = SimMath.Clamp(skillStars, 1, 5);
            Composure01 = SimMath.Clamp01(composure01);
            Aggression01 = SimMath.Clamp01(aggression01);
            Fatigue01 = SimMath.Clamp01(fatigue01);
            IsGoalkeeper = isGoalkeeper;
            Seed = seed;
        }
    }

    public readonly struct AnimScenarioContext
    {
        public readonly float SpeedRatio;
        public readonly float TurnAngleDeg;
        public readonly float BallHeightM;
        public readonly float BallSpeedMps;
        public readonly float ApproachAngleDeg;
        public readonly float PressureDistM;
        public readonly ContactSide ContactSide;
        public readonly bool WetTurf;
        public readonly float Urgency01;
        public readonly SetPieceAnimContext SetPiece;
        public readonly ActionSide RequestedSide;
        public readonly float TargetDistM;

        public AnimScenarioContext(
            float speedRatio = 0f,
            float turnAngleDeg = 0f,
            float ballHeightM = 0.11f,
            float ballSpeedMps = 0f,
            float approachAngleDeg = 0f,
            float pressureDistM = 4.0f,
            ContactSide contactSide = ContactSide.None,
            bool wetTurf = false,
            float urgency01 = 0.3f,
            SetPieceAnimContext setPiece = SetPieceAnimContext.None,
            ActionSide requestedSide = ActionSide.Right,
            float targetDistM = 12f)
        {
            SpeedRatio = SimMath.Clamp01(speedRatio);
            TurnAngleDeg = turnAngleDeg;
            BallHeightM = ballHeightM < 0f ? 0f : ballHeightM;
            BallSpeedMps = ballSpeedMps < 0f ? 0f : ballSpeedMps;
            ApproachAngleDeg = approachAngleDeg;
            PressureDistM = pressureDistM < 0f ? 0f : pressureDistM;
            ContactSide = contactSide;
            WetTurf = wetTurf;
            Urgency01 = SimMath.Clamp01(urgency01);
            SetPiece = setPiece;
            RequestedSide = requestedSide;
            TargetDistM = targetDistM < 0f ? 0f : targetDistM;
        }
    }

    [Flags]
    public enum AnimVariantTags
    {
        None = 0,
        Fatigued = 1 << 0,
        HighPressure = 1 << 1,
        HighUrgency = 1 << 2,
        WetTurf = 1 << 3,
        SharpTurn = 1 << 4,
        ExplosiveStride = 1 << 5,
        LengthyStride = 1 << 6,
        AgileStride = 1 << 7,
        PowerStride = 1 << 8,
        HighComposure = 1 << 9,
        HighAggression = 1 << 10,
        AerialHigh = 1 << 11,
        MidHeight = 1 << 12,
        LowGround = 1 << 13,
        HighBallSpeed = 1 << 14,
        ContactDuel = 1 << 15,
        SetPiece = 1 << 16,
        WeakFoot = 1 << 17,
        LongDistance = 1 << 18,
        ShortDistance = 1 << 19,
        Standing = 1 << 20,
        Sprinting = 1 << 21,
    }

    public readonly struct AnimVariantSpec
    {
        public readonly AnimDomain Domain;
        public readonly AnimCategory Category;
        public readonly string ClipId;
        public readonly string FallbackState;
        public readonly int MinSkillStars;
        public readonly float DurationSec;
        public readonly float ContactFraction;
        public readonly AnimVariantTags Tags;

        public AnimVariantSpec(
            AnimDomain domain,
            AnimCategory category,
            string clipId,
            string fallbackState,
            float durationSec,
            float contactFraction,
            AnimVariantTags tags = AnimVariantTags.None,
            int minSkillStars = 1)
        {
            Domain = domain;
            Category = category;
            ClipId = clipId;
            FallbackState = fallbackState;
            DurationSec = durationSec;
            ContactFraction = contactFraction;
            Tags = tags;
            MinSkillStars = minSkillStars;
        }
    }

    public readonly struct SelectedAnimVariant
    {
        public readonly AnimVariantSpec Spec;
        public readonly bool Mirror;
        public readonly float SpeedScale;
        public readonly float Score;

        public SelectedAnimVariant(AnimVariantSpec spec, bool mirror, float speedScale, float score)
        {
            Spec = spec;
            Mirror = mirror;
            SpeedScale = speedScale;
            Score = score;
        }

        /// <summary>
        /// False when no variant in the category is eligible for the player (e.g. a 1★ player asking for a
        /// 2★/3★ skill move). Callers must check this and fall back to a different action.
        /// </summary>
        public bool IsValid => Spec.ClipId != null;
    }

    /// <summary>
    /// Engine-free, allocation-free, deterministic 5x+ variant football animation catalog and selector.
    /// Maps player attributes and live match scenario parameters to biomechanically appropriate animation variants
    /// across Off-Ball (16 categories), On-Ball including EA FC 1-3 star skills (16 categories), and Goalkeeper (12 categories).
    /// </summary>
    public static class AnimationVariantCatalog
    {
        public const int MinVariantsPerCategory = 5;

        private static readonly AnimVariantSpec[][] ByCategory;
        private static readonly int TotalCount;

        static AnimationVariantCatalog()
        {
            int count = Enum.GetValues(typeof(AnimCategory)).Length;
            var lists = new List<AnimVariantSpec>[count];
            for (int i = 0; i < count; i++) lists[i] = new List<AnimVariantSpec>(8);

            void Add(AnimDomain d, AnimCategory c, string id, string fb, float dur, float contact,
                AnimVariantTags tags = AnimVariantTags.None, int stars = 1)
            {
                lists[(int)c].Add(new AnimVariantSpec(d, c, id, fb, dur, contact, tags, stars));
            }

            // ======================== OFF-BALL (16 CATEGORIES) ========================
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Stand, "Off_Stand_BallWatch", AnimStateNames.Locomotion, 2.4f, 0f, AnimVariantTags.Standing);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Stand, "Off_Stand_Scan360", AnimStateNames.Locomotion, 3.0f, 0f, AnimVariantTags.HighComposure | AnimVariantTags.Standing);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Stand, "Off_Stand_ReadyCrouch", AnimStateNames.Locomotion, 1.2f, 0f, AnimVariantTags.HighPressure | AnimVariantTags.HighUrgency);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Stand, "Off_Stand_FatigueHips", AnimStateNames.Locomotion, 2.8f, 0f, AnimVariantTags.Fatigued);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Stand, "Off_Stand_CallForPass", AnimStateNames.Locomotion, 1.6f, 0f, AnimVariantTags.HighUrgency | AnimVariantTags.LongDistance);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Stand, "Off_Stand_OrganizePoint", AnimStateNames.Locomotion, 2.0f, 0f, AnimVariantTags.HighComposure | AnimVariantTags.SetPiece);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Stand, "Off_Stand_SetPieceBounce", AnimStateNames.Locomotion, 1.4f, 0f, AnimVariantTags.SetPiece);

            Add(AnimDomain.OffBall, AnimCategory.OffBall_Walk, "Off_Walk_RelaxedUpright", AnimStateNames.Locomotion, 1.25f, 0f, AnimVariantTags.None);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Walk, "Off_Walk_TacticalScan", AnimStateNames.Locomotion, 1.30f, 0f, AnimVariantTags.HighComposure);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Walk, "Off_Walk_FatiguedHeavy", AnimStateNames.Locomotion, 1.40f, 0f, AnimVariantTags.Fatigued);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Walk, "Off_Walk_BackpedalDrift", AnimStateNames.Locomotion, 1.15f, 0f, AnimVariantTags.SharpTurn);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Walk, "Off_Walk_LateralDrift", AnimStateNames.Locomotion, 1.10f, 0f, AnimVariantTags.HighPressure);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Walk, "Off_Walk_SetPieceApproach", AnimStateNames.Locomotion, 1.20f, 0f, AnimVariantTags.SetPiece);

            Add(AnimDomain.OffBall, AnimCategory.OffBall_Run, "Off_Run_MidfielderSmooth", AnimStateNames.Locomotion, 0.78f, 0f, AnimVariantTags.HighComposure);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Run, "Off_Run_PresserCompact", AnimStateNames.Locomotion, 0.70f, 0f, AnimVariantTags.HighAggression | AnimVariantTags.HighPressure);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Run, "Off_Run_CurvedArcChannel", AnimStateNames.Locomotion, 0.76f, 0f, AnimVariantTags.SharpTurn | AnimVariantTags.AgileStride);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Run, "Off_Run_BackpedalTrack", AnimStateNames.Locomotion, 0.80f, 0f, AnimVariantTags.HighPressure | AnimVariantTags.ShortDistance);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Run, "Off_Run_LateralCover", AnimStateNames.Locomotion, 0.74f, 0f, AnimVariantTags.AgileStride);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Run, "Off_Run_FatiguedHeavy", AnimStateNames.Locomotion, 0.86f, 0f, AnimVariantTags.Fatigued);

            Add(AnimDomain.OffBall, AnimCategory.OffBall_Sprint, "Off_Sprint_ExplosiveLowDrive", AnimStateNames.Locomotion, 0.54f, 0f, AnimVariantTags.ExplosiveStride | AnimVariantTags.Sprinting);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Sprint, "Off_Sprint_LengthyPower", AnimStateNames.Locomotion, 0.62f, 0f, AnimVariantTags.LengthyStride | AnimVariantTags.PowerStride | AnimVariantTags.Sprinting);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Sprint, "Off_Sprint_TechnicalGlide", AnimStateNames.Locomotion, 0.58f, 0f, AnimVariantTags.AgileStride | AnimVariantTags.HighComposure | AnimVariantTags.Sprinting);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Sprint, "Off_Sprint_CurvedInBehind", AnimStateNames.Locomotion, 0.58f, 0f, AnimVariantTags.SharpTurn | AnimVariantTags.Sprinting);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Sprint, "Off_Sprint_EmergencyChase", AnimStateNames.Locomotion, 0.52f, 0f, AnimVariantTags.HighUrgency | AnimVariantTags.Sprinting);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Sprint, "Off_Sprint_ShoulderLocked", AnimStateNames.Locomotion, 0.58f, 0f, AnimVariantTags.ContactDuel | AnimVariantTags.HighAggression | AnimVariantTags.Sprinting);

            Add(AnimDomain.OffBall, AnimCategory.OffBall_StartsStopsCuts, "Off_Cut_ExplosiveLaunch3Step", AnimStateNames.Locomotion, 0.55f, 0.25f, AnimVariantTags.ExplosiveStride | AnimVariantTags.HighUrgency);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_StartsStopsCuts, "Off_Cut_HardTwoFootBrake", AnimStateNames.Locomotion, 0.48f, 0.40f, AnimVariantTags.Sprinting | AnimVariantTags.HighPressure);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_StartsStopsCuts, "Off_Cut_Sharp90OutsidePlant", AnimStateNames.Locomotion, 0.45f, 0.35f, AnimVariantTags.SharpTurn | AnimVariantTags.AgileStride);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_StartsStopsCuts, "Off_Cut_180DropHipPivot", AnimStateNames.Locomotion, 0.58f, 0.42f, AnimVariantTags.SharpTurn | AnimVariantTags.HighUrgency);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_StartsStopsCuts, "Off_Cut_WrongFootRecover", AnimStateNames.Stumble, 0.52f, 0.30f, AnimVariantTags.WetTurf | AnimVariantTags.Fatigued);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_StartsStopsCuts, "Off_Cut_CurvedDecelDrift", AnimStateNames.Locomotion, 0.60f, 0.45f, AnimVariantTags.LengthyStride);

            Add(AnimDomain.OffBall, AnimCategory.OffBall_Jockey, "Off_Jockey_LowWideShuffle", AnimStateNames.Locomotion, 0.68f, 0f, AnimVariantTags.HighPressure);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Jockey, "Off_Jockey_SprintCloseDown", AnimStateNames.Locomotion, 0.58f, 0f, AnimVariantTags.Sprinting | AnimVariantTags.HighAggression);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Jockey, "Off_Jockey_BackpedalDelay", AnimStateNames.Locomotion, 0.72f, 0f, AnimVariantTags.HighComposure | AnimVariantTags.LengthyStride);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Jockey, "Off_Jockey_HalfTurnShowWide", AnimStateNames.Locomotion, 0.66f, 0f, AnimVariantTags.SharpTurn | AnimVariantTags.AgileStride);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Jockey, "Off_Jockey_FeintBiteRecover", AnimStateNames.Stumble, 0.55f, 0.35f, AnimVariantTags.HighUrgency | AnimVariantTags.Fatigued);

            Add(AnimDomain.OffBall, AnimCategory.OffBall_JumpAerial, "Off_Jump_StandingVertical", AnimStateNames.Header, 0.88f, 0.45f, AnimVariantTags.Standing | AnimVariantTags.AerialHigh);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_JumpAerial, "Off_Jump_RunningOneFootSoar", AnimStateNames.Header, 0.94f, 0.46f, AnimVariantTags.Sprinting | AnimVariantTags.ExplosiveStride | AnimVariantTags.AerialHigh);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_JumpAerial, "Off_Jump_ContestedShoulderClash", AnimStateNames.Header, 0.92f, 0.44f, AnimVariantTags.ContactDuel | AnimVariantTags.HighAggression | AnimVariantTags.AerialHigh);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_JumpAerial, "Off_Jump_BackwardsArch", AnimStateNames.Header, 0.90f, 0.48f, AnimVariantTags.SharpTurn | AnimVariantTags.AerialHigh);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_JumpAerial, "Off_Jump_HighKneeChallenge", AnimStateNames.Header, 0.92f, 0.45f, AnimVariantTags.SetPiece | AnimVariantTags.PowerStride);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_JumpAerial, "Off_Jump_CushionLanding", AnimStateNames.Header, 0.78f, 0.42f, AnimVariantTags.Fatigued);

            Add(AnimDomain.OffBall, AnimCategory.OffBall_PushJostle, "Off_Push_ForearmSpaceCheck", AnimStateNames.Shield, 0.55f, 0.40f, AnimVariantTags.ContactDuel | AnimVariantTags.HighComposure);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_PushJostle, "Off_Push_BoxSetPieceJostle", AnimStateNames.Shield, 0.85f, 0.45f, AnimVariantTags.SetPiece | AnimVariantTags.ContactDuel);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_PushJostle, "Off_Push_RunBlockScreen", AnimStateNames.Shield, 0.65f, 0.35f, AnimVariantTags.PowerStride | AnimVariantTags.HighPressure);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_PushJostle, "Off_Push_ShirtTugGrapple", AnimStateNames.Shield, 0.70f, 0.40f, AnimVariantTags.HighAggression | AnimVariantTags.HighUrgency);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_PushJostle, "Off_Push_HeavyPushRecoil", AnimStateNames.Stumble, 0.58f, 0.30f, AnimVariantTags.Fatigued);

            Add(AnimDomain.OffBall, AnimCategory.OffBall_ShoulderChallenge, "Off_Shoulder_SprintBarge", AnimStateNames.StandingTackle, 0.52f, 0.38f, AnimVariantTags.Sprinting | AnimVariantTags.HighAggression | AnimVariantTags.ContactDuel);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_ShoulderChallenge, "Off_Shoulder_LowCGSealOut", AnimStateNames.Shield, 0.58f, 0.40f, AnimVariantTags.PowerStride | AnimVariantTags.ContactDuel);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_ShoulderChallenge, "Off_Shoulder_StepAcrossLean", AnimStateNames.StandingTackle, 0.50f, 0.36f, AnimVariantTags.HighComposure | AnimVariantTags.AgileStride);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_ShoulderChallenge, "Off_Shoulder_BumpStumble", AnimStateNames.Stumble, 0.54f, 0.32f, AnimVariantTags.Fatigued | AnimVariantTags.WetTurf);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_ShoulderChallenge, "Off_Shoulder_HeavyRebound", AnimStateNames.Stumble, 0.60f, 0.35f, AnimVariantTags.HighUrgency | AnimVariantTags.LengthyStride);

            Add(AnimDomain.OffBall, AnimCategory.OffBall_StandingTackle, "Off_TackleStand_FrontBlock", AnimStateNames.StandingTackle, 0.65f, 0.48f, AnimVariantTags.PowerStride | AnimVariantTags.HighComposure);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_StandingTackle, "Off_TackleStand_PokeToeLunge", AnimStateNames.StandingTackle, 0.55f, 0.42f, AnimVariantTags.ExplosiveStride | AnimVariantTags.HighUrgency);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_StandingTackle, "Off_TackleStand_SideWrapHook", AnimStateNames.StandingTackle, 0.68f, 0.50f, AnimVariantTags.SharpTurn | AnimVariantTags.LengthyStride);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_StandingTackle, "Off_TackleStand_TrailingFlick", AnimStateNames.StandingTackle, 0.60f, 0.44f, AnimVariantTags.Sprinting | AnimVariantTags.HighAggression);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_StandingTackle, "Off_TackleStand_MissReachStumble", AnimStateNames.Stumble, 0.72f, 0.52f, AnimVariantTags.Fatigued | AnimVariantTags.WetTurf);

            Add(AnimDomain.OffBall, AnimCategory.OffBall_SlideTackle, "Off_TackleSlide_ClassicSideHook", AnimStateNames.SlideTackle, 1.05f, 0.38f, AnimVariantTags.HighComposure | AnimVariantTags.Sprinting);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_SlideTackle, "Off_TackleSlide_DesperationBlock", AnimStateNames.SlideTackle, 1.10f, 0.34f, AnimVariantTags.HighUrgency | AnimVariantTags.HighAggression);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_SlideTackle, "Off_TackleSlide_FrontToePoke", AnimStateNames.SlideTackle, 0.96f, 0.36f, AnimVariantTags.ShortDistance | AnimVariantTags.ExplosiveStride);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_SlideTackle, "Off_TackleSlide_WetHydroplane", AnimStateNames.SlideTackle, 1.24f, 0.32f, AnimVariantTags.WetTurf | AnimVariantTags.Sprinting);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_SlideTackle, "Off_TackleSlide_LateScrambleUp", AnimStateNames.SlideTackle, 1.15f, 0.40f, AnimVariantTags.Fatigued);

            Add(AnimDomain.OffBall, AnimCategory.OffBall_InterceptBlock, "Off_Intercept_LowBootStretch", AnimStateNames.FirstTouch, 0.52f, 0.42f, AnimVariantTags.LowGround | AnimVariantTags.LengthyStride);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_InterceptBlock, "Off_Intercept_MidAirThighCut", AnimStateNames.FirstTouch, 0.56f, 0.45f, AnimVariantTags.MidHeight);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_InterceptBlock, "Off_Intercept_SlidingLaneCut", AnimStateNames.SlideTackle, 0.95f, 0.36f, AnimVariantTags.HighBallSpeed | AnimVariantTags.WetTurf);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_InterceptBlock, "Off_Block_TorsoTurnCrouch", AnimStateNames.StandingTackle, 0.58f, 0.40f, AnimVariantTags.HighBallSpeed | AnimVariantTags.HighPressure);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_InterceptBlock, "Off_Block_SplitLegGoalLine", AnimStateNames.SlideTackle, 0.82f, 0.38f, AnimVariantTags.HighUrgency | AnimVariantTags.HighAggression);

            Add(AnimDomain.OffBall, AnimCategory.OffBall_FallStumbleRecover, "Off_Fall_AnkleClipTrip", AnimStateNames.Fall, 1.15f, 0.25f, AnimVariantTags.Sprinting);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_FallStumbleRecover, "Off_Fall_ShoulderSideRoll", AnimStateNames.Fall, 1.22f, 0.28f, AnimVariantTags.ContactDuel);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_FallStumbleRecover, "Off_Stumble_StayUpRecover", AnimStateNames.Stumble, 0.58f, 0.32f, AnimVariantTags.HighComposure | AnimVariantTags.AgileStride);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_FallStumbleRecover, "Off_Fall_FoulTumble", AnimStateNames.Fall, 1.35f, 0.24f, AnimVariantTags.HighAggression | AnimVariantTags.WetTurf);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_FallStumbleRecover, "Off_GetUp_RapidPushSprint", AnimStateNames.GetUp, 0.85f, 0.55f, AnimVariantTags.HighUrgency);

            Add(AnimDomain.OffBall, AnimCategory.OffBall_CallsReactions, "Off_React_ArmRaiseRunCall", AnimStateNames.Locomotion, 1.20f, 0f, AnimVariantTags.Sprinting | AnimVariantTags.LongDistance);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_CallsReactions, "Off_React_DoubleHandFeetDemand", AnimStateNames.Locomotion, 1.10f, 0f, AnimVariantTags.Standing | AnimVariantTags.ShortDistance);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_CallsReactions, "Off_React_OffsideLineRaise", AnimStateNames.Locomotion, 1.30f, 0f, AnimVariantTags.HighComposure);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_CallsReactions, "Off_React_MissedChanceHandsHead", AnimStateNames.Locomotion, 1.80f, 0f, AnimVariantTags.HighUrgency);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_CallsReactions, "Off_React_RefAppealFrustration", AnimStateNames.Locomotion, 1.60f, 0f, AnimVariantTags.HighAggression);

            Add(AnimDomain.OffBall, AnimCategory.OffBall_Celebrate, "Off_Celeb_KneeSlide", AnimStateNames.CelebrateSlide, 2.40f, 0.25f, AnimVariantTags.Sprinting | AnimVariantTags.WetTurf);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Celebrate, "Off_Celeb_JumpFistPump", AnimStateNames.CelebrateJump, 1.80f, 0.35f, AnimVariantTags.HighUrgency | AnimVariantTags.ExplosiveStride);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Celebrate, "Off_Celeb_ArmsWideCornerRun", AnimStateNames.Celebrate, 2.50f, 0f, AnimVariantTags.LongDistance | AnimVariantTags.LengthyStride);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Celebrate, "Off_Celeb_CalmDownJog", AnimStateNames.Celebrate, 2.20f, 0f, AnimVariantTags.HighComposure);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_Celebrate, "Off_Celeb_TeammateGroupHug", AnimStateNames.Celebrate, 2.60f, 0f, AnimVariantTags.Standing);

            Add(AnimDomain.OffBall, AnimCategory.OffBall_SetPiece, "Off_SetPiece_WallJumpProtect", AnimStateNames.Header, 0.95f, 0.45f, AnimVariantTags.SetPiece | AnimVariantTags.Standing);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_SetPiece, "Off_SetPiece_ShortCornerDecoy", AnimStateNames.Locomotion, 1.10f, 0f, AnimVariantTags.SetPiece | AnimVariantTags.ShortDistance);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_SetPiece, "Off_SetPiece_NearPostDart", AnimStateNames.Locomotion, 0.85f, 0f, AnimVariantTags.SetPiece | AnimVariantTags.ExplosiveStride | AnimVariantTags.Sprinting);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_SetPiece, "Off_SetPiece_BoxEdgeReady", AnimStateNames.Locomotion, 1.40f, 0f, AnimVariantTags.SetPiece | AnimVariantTags.HighComposure);
            Add(AnimDomain.OffBall, AnimCategory.OffBall_SetPiece, "Off_SetPiece_ThrowInLaunch", AnimStateNames.ThrowIn, 1.15f, 0.55f, AnimVariantTags.SetPiece | AnimVariantTags.LongDistance);

            // ======================== ON-BALL (16 CATEGORIES) ========================
            Add(AnimDomain.OnBall, AnimCategory.OnBall_FirstTouch, "On_Touch_VelvetInsideCushion", AnimStateNames.FirstTouch, 0.55f, 0.40f, AnimVariantTags.LowGround | AnimVariantTags.HighComposure);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_FirstTouch, "On_Touch_DirectionalTurnOneTouch", AnimStateNames.FirstTouch, 0.58f, 0.38f, AnimVariantTags.SharpTurn | AnimVariantTags.AgileStride);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_FirstTouch, "On_Touch_OutsideFlickIntoStride", AnimStateNames.FirstTouch, 0.52f, 0.40f, AnimVariantTags.Sprinting | AnimVariantTags.ExplosiveStride);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_FirstTouch, "On_Touch_ChestTrapDrop", AnimStateNames.FirstTouch, 0.72f, 0.44f, AnimVariantTags.AerialHigh);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_FirstTouch, "On_Touch_ThighCushion", AnimStateNames.FirstTouch, 0.65f, 0.42f, AnimVariantTags.MidHeight);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_FirstTouch, "On_Touch_SoleDeadStop", AnimStateNames.FirstTouch, 0.50f, 0.40f, AnimVariantTags.Standing | AnimVariantTags.HighPressure);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_FirstTouch, "On_Touch_StretchedRescue", AnimStateNames.FirstTouch, 0.62f, 0.45f, AnimVariantTags.HighBallSpeed | AnimVariantTags.Fatigued);

            Add(AnimDomain.OnBall, AnimCategory.OnBall_Dribble, "On_Drib_TightAgileControl", AnimStateNames.Locomotion, 0.65f, 0.40f, AnimVariantTags.AgileStride | AnimVariantTags.HighPressure);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Dribble, "On_Drib_ControlledMidfieldJog", AnimStateNames.Locomotion, 0.74f, 0.42f, AnimVariantTags.HighComposure);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Dribble, "On_Drib_KnockOnSprintPush", AnimStateNames.Locomotion, 0.56f, 0.35f, AnimVariantTags.Sprinting | AnimVariantTags.LengthyStride);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Dribble, "On_Drib_ExplosiveWingerWeave", AnimStateNames.Locomotion, 0.58f, 0.38f, AnimVariantTags.ExplosiveStride | AnimVariantTags.SharpTurn);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Dribble, "On_Drib_OutsideBootCarry", AnimStateNames.Locomotion, 0.68f, 0.40f, AnimVariantTags.SharpTurn | AnimVariantTags.HighComposure);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Dribble, "On_Drib_FatiguedHeavyTouch", AnimStateNames.Locomotion, 0.80f, 0.45f, AnimVariantTags.Fatigued);

            Add(AnimDomain.OnBall, AnimCategory.OnBall_Shield, "On_Shield_BackToGoalWidePin", AnimStateNames.Shield, 0.80f, 0.30f, AnimVariantTags.ContactDuel | AnimVariantTags.PowerStride);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Shield, "On_Shield_SideRollOff", AnimStateNames.Shield, 0.68f, 0.40f, AnimVariantTags.SharpTurn | AnimVariantTags.AgileStride);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Shield, "On_Shield_SoleTrapTurn", AnimStateNames.Shield, 0.72f, 0.42f, AnimVariantTags.HighComposure | AnimVariantTags.Standing);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Shield, "On_Shield_ForearmFendPress", AnimStateNames.Shield, 0.75f, 0.35f, AnimVariantTags.HighAggression | AnimVariantTags.HighPressure);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Shield, "On_Shield_FatiguedStumbleHold", AnimStateNames.Shield, 0.85f, 0.38f, AnimVariantTags.Fatigued);

            Add(AnimDomain.OnBall, AnimCategory.OnBall_Pass, "On_Pass_CrispInsideShort", AnimStateNames.Pass, 0.62f, 0.42f, AnimVariantTags.ShortDistance | AnimVariantTags.HighComposure);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Pass, "On_Pass_FirstTimeCushionLayoff", AnimStateNames.Pass, 0.50f, 0.40f, AnimVariantTags.HighPressure | AnimVariantTags.ShortDistance);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Pass, "On_Pass_NoLookDisguised", AnimStateNames.Pass, 0.60f, 0.42f, AnimVariantTags.HighComposure | AnimVariantTags.AgileStride, 3);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Pass, "On_Pass_OpenHipReverse", AnimStateNames.Pass, 0.64f, 0.44f, AnimVariantTags.SharpTurn);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Pass, "On_Pass_OffBalanceEmergency", AnimStateNames.Pass, 0.58f, 0.46f, AnimVariantTags.WeakFoot | AnimVariantTags.HighUrgency | AnimVariantTags.Fatigued);

            Add(AnimDomain.OnBall, AnimCategory.OnBall_LowPass, "On_LowPass_LacesLaserFizz", AnimStateNames.Pass, 0.64f, 0.44f, AnimVariantTags.LongDistance | AnimVariantTags.HighBallSpeed);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_LowPass, "On_LowPass_SkimmingLineBreaker", AnimStateNames.Pass, 0.60f, 0.42f, AnimVariantTags.HighComposure | AnimVariantTags.LowGround);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_LowPass, "On_LowPass_FirmInsidePunch", AnimStateNames.Pass, 0.58f, 0.42f, AnimVariantTags.ShortDistance | AnimVariantTags.LowGround);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_LowPass, "On_LowPass_DrivenBoxCutback", AnimStateNames.Pass, 0.62f, 0.45f, AnimVariantTags.SharpTurn | AnimVariantTags.Sprinting);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_LowPass, "On_LowPass_WeakFootHurried", AnimStateNames.Pass, 0.54f, 0.44f, AnimVariantTags.WeakFoot | AnimVariantTags.HighPressure);

            Add(AnimDomain.OnBall, AnimCategory.OnBall_ThroughBall, "On_Through_OutsideFootCurl", AnimStateNames.Pass, 0.68f, 0.44f, AnimVariantTags.HighComposure | AnimVariantTags.SharpTurn, 3);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_ThroughBall, "On_Through_DisguisedInsideSlide", AnimStateNames.Pass, 0.62f, 0.42f, AnimVariantTags.LowGround | AnimVariantTags.HighComposure);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_ThroughBall, "On_Through_LoftedChipOverTop", AnimStateNames.Cross, 0.72f, 0.45f, AnimVariantTags.AerialHigh | AnimVariantTags.LongDistance);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_ThroughBall, "On_Through_FirstTimeRoundCorner", AnimStateNames.Pass, 0.54f, 0.40f, AnimVariantTags.HighPressure | AnimVariantTags.HighUrgency);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_ThroughBall, "On_Through_SprintAngledWeight", AnimStateNames.Pass, 0.64f, 0.42f, AnimVariantTags.Sprinting);

            Add(AnimDomain.OnBall, AnimCategory.OnBall_ChipLobPass, "On_ChipPass_DiagonalSwitchPing", AnimStateNames.Cross, 0.78f, 0.46f, AnimVariantTags.LongDistance | AnimVariantTags.HighComposure);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_ChipLobPass, "On_ChipPass_ClippedHalfVolley", AnimStateNames.Volley, 0.68f, 0.44f, AnimVariantTags.MidHeight);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_ChipLobPass, "On_ChipPass_DinkOverSlide", AnimStateNames.Pass, 0.56f, 0.42f, AnimVariantTags.HighPressure | AnimVariantTags.ShortDistance);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_ChipLobPass, "On_ChipPass_BackspinLongBall", AnimStateNames.Cross, 0.76f, 0.46f, AnimVariantTags.LongDistance | AnimVariantTags.LengthyStride);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_ChipLobPass, "On_ChipPass_PressuredScoop", AnimStateNames.Cross, 0.62f, 0.44f, AnimVariantTags.HighUrgency | AnimVariantTags.WeakFoot);

            Add(AnimDomain.OnBall, AnimCategory.OnBall_Cross, "On_Cross_EarlyWhippedInswing", AnimStateNames.Cross, 0.76f, 0.46f, AnimVariantTags.LongDistance | AnimVariantTags.HighComposure);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Cross, "On_Cross_BylineDrivenLow", AnimStateNames.Cross, 0.68f, 0.44f, AnimVariantTags.LowGround | AnimVariantTags.Sprinting);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Cross, "On_Cross_BackPostFloated", AnimStateNames.Cross, 0.78f, 0.46f, AnimVariantTags.AerialHigh);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Cross, "On_Cross_CutBackPullback", AnimStateNames.Pass, 0.62f, 0.42f, AnimVariantTags.SharpTurn | AnimVariantTags.ShortDistance);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Cross, "On_Cross_StretchedTouchline", AnimStateNames.Cross, 0.72f, 0.48f, AnimVariantTags.HighUrgency | AnimVariantTags.HighPressure);

            Add(AnimDomain.OnBall, AnimCategory.OnBall_Shot, "On_Shot_FullLacesPower", AnimStateNames.PowerShot, 0.80f, 0.46f, AnimVariantTags.HighBallSpeed | AnimVariantTags.PowerStride | AnimVariantTags.LongDistance);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Shot, "On_Shot_InsideFinesseCurl", AnimStateNames.Shot, 0.74f, 0.44f, AnimVariantTags.HighComposure | AnimVariantTags.AgileStride);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Shot, "On_Shot_LowDrivenAcrossGK", AnimStateNames.Shot, 0.68f, 0.44f, AnimVariantTags.LowGround | AnimVariantTags.Sprinting);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Shot, "On_Shot_QuickTriggerSnap", AnimStateNames.Shot, 0.52f, 0.38f, AnimVariantTags.HighPressure | AnimVariantTags.ShortDistance);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Shot, "On_Shot_TrivelaOutsideBend", AnimStateNames.Shot, 0.74f, 0.45f, AnimVariantTags.SharpTurn | AnimVariantTags.HighComposure, 3);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Shot, "On_Shot_OffBalanceFalling", AnimStateNames.Shot, 0.72f, 0.46f, AnimVariantTags.WeakFoot | AnimVariantTags.ContactDuel | AnimVariantTags.HighUrgency);

            Add(AnimDomain.OnBall, AnimCategory.OnBall_ChipShot, "On_ChipShot_ClassicScoopOverGK", AnimStateNames.Shot, 0.64f, 0.42f, AnimVariantTags.HighComposure | AnimVariantTags.ShortDistance);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_ChipShot, "On_ChipShot_TightAngleDink", AnimStateNames.Shot, 0.58f, 0.40f, AnimVariantTags.SharpTurn | AnimVariantTags.AgileStride);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_ChipShot, "On_ChipShot_ToePokeLob", AnimStateNames.Shot, 0.50f, 0.38f, AnimVariantTags.HighPressure | AnimVariantTags.HighUrgency);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_ChipShot, "On_ChipShot_InStrideDelicate", AnimStateNames.Shot, 0.62f, 0.42f, AnimVariantTags.Sprinting | AnimVariantTags.ExplosiveStride);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_ChipShot, "On_ChipShot_FirstTimeLift", AnimStateNames.Shot, 0.54f, 0.40f, AnimVariantTags.WeakFoot | AnimVariantTags.MidHeight);

            Add(AnimDomain.OnBall, AnimCategory.OnBall_VolleyHeader, "On_Volley_SideWinderWaist", AnimStateNames.Volley, 0.76f, 0.46f, AnimVariantTags.MidHeight | AnimVariantTags.HighBallSpeed);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_VolleyHeader, "On_Volley_RisingHalfVolley", AnimStateNames.Volley, 0.70f, 0.44f, AnimVariantTags.MidHeight | AnimVariantTags.HighComposure);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_VolleyHeader, "On_Volley_AcrobaticScissor", AnimStateNames.Volley, 0.92f, 0.48f, AnimVariantTags.AerialHigh | AnimVariantTags.AgileStride | AnimVariantTags.HighUrgency, 3);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_VolleyHeader, "On_Header_ToweringPowerDown", AnimStateNames.Header, 0.88f, 0.45f, AnimVariantTags.AerialHigh | AnimVariantTags.LengthyStride | AnimVariantTags.PowerStride);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_VolleyHeader, "On_Header_GlancingNearPost", AnimStateNames.Header, 0.82f, 0.44f, AnimVariantTags.AerialHigh | AnimVariantTags.SharpTurn);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_VolleyHeader, "On_Header_DivingHorizontal", AnimStateNames.Header, 0.96f, 0.42f, AnimVariantTags.MidHeight | AnimVariantTags.HighUrgency | AnimVariantTags.HighAggression);

            // EA FC 1-Star Skills (5)
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill1Star, "On_Skill1_DirectionalNutmeg", AnimStateNames.SkillMove, 0.48f, 0.35f, AnimVariantTags.HighPressure | AnimVariantTags.Sprinting, 1);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill1Star, "On_Skill1_StandingJuggleTap", AnimStateNames.SkillMove, 0.60f, 0.40f, AnimVariantTags.Standing | AnimVariantTags.HighComposure, 1);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill1Star, "On_Skill1_OpenUpFakeShot", AnimStateNames.SkillMove, 0.52f, 0.36f, AnimVariantTags.SharpTurn, 1);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill1Star, "On_Skill1_FlickUpLift", AnimStateNames.SkillMove, 0.54f, 0.40f, AnimVariantTags.Standing | AnimVariantTags.MidHeight, 1);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill1Star, "On_Skill1_FirstTimeFeintTurn", AnimStateNames.SkillMove, 0.50f, 0.34f, AnimVariantTags.HighPressure | AnimVariantTags.SharpTurn, 1);

            // EA FC 2-Star Body Feints (5 variants)
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill2StarBodyFeint, "On_Feint_SubtleShoulderDrop", "Skill_BodyFeint", 0.44f, 0.32f, AnimVariantTags.HighComposure, 2);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill2StarBodyFeint, "On_Feint_ExplosiveDeepLean", "Skill_BodyFeint", 0.42f, 0.30f, AnimVariantTags.ExplosiveStride | AnimVariantTags.HighUrgency, 2);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill2StarBodyFeint, "On_Feint_StandingDoubleFeint", "Skill_BodyFeint", 0.58f, 0.38f, AnimVariantTags.Standing | AnimVariantTags.HighPressure, 2);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill2StarBodyFeint, "On_Feint_TightAgileSway", "Skill_BodyFeint", 0.46f, 0.32f, AnimVariantTags.AgileStride | AnimVariantTags.SharpTurn, 2);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill2StarBodyFeint, "On_Feint_SprintDipCut", "Skill_BodyFeint", 0.45f, 0.30f, AnimVariantTags.Sprinting, 2);

            // EA FC 2-Star Stepovers (5 variants)
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill2StarStepover, "On_Stepover_SingleCrisp", "Skill_Stepover", 0.50f, 0.36f, AnimVariantTags.HighComposure, 2);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill2StarStepover, "On_Stepover_DoubleScissors", "Skill_Stepover", 0.64f, 0.44f, AnimVariantTags.AgileStride | AnimVariantTags.HighPressure, 2);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill2StarStepover, "On_Stepover_ExplosiveBurst", "Skill_Stepover", 0.46f, 0.34f, AnimVariantTags.ExplosiveStride | AnimVariantTags.Sprinting, 2);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill2StarStepover, "On_Stepover_StandingSlowBait", "Skill_Stepover", 0.62f, 0.42f, AnimVariantTags.Standing, 2);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill2StarStepover, "On_Stepover_ReverseOut", "Skill_Stepover", 0.54f, 0.38f, AnimVariantTags.SharpTurn, 2);

            // EA FC 2-Star Ball Rolls, Drag Backs & Stop-Go (6)
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill2StarRollsDrags, "On_Skill2_BallRollLateral", "Skill_BallRoll", 0.48f, 0.35f, AnimVariantTags.HighPressure | AnimVariantTags.HighComposure, 2);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill2StarRollsDrags, "On_Skill2_QuickBallRolls", "Skill_BallRoll", 0.56f, 0.32f, AnimVariantTags.AgileStride, 2);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill2StarRollsDrags, "On_Skill2_DragBack180", "Skill_DragBack", 0.58f, 0.40f, AnimVariantTags.Standing | AnimVariantTags.SharpTurn, 2);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill2StarRollsDrags, "On_Skill2_FeintForwardTurn", "Skill_DragBack", 0.54f, 0.38f, AnimVariantTags.SharpTurn, 2);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill2StarRollsDrags, "On_Skill2_BigFeintStride", "Skill_BodyFeint", 0.52f, 0.36f, AnimVariantTags.LengthyStride | AnimVariantTags.Sprinting, 2);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill2StarRollsDrags, "On_Skill2_StopAndGoBurst", "Skill_BodyFeint", 0.50f, 0.34f, AnimVariantTags.ExplosiveStride | AnimVariantTags.HighUrgency, 2);

            // EA FC 3-Star Skills (8)
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill3Star, "On_Skill3_HeelFlick", "Skill_HeelToHeel", 0.44f, 0.32f, AnimVariantTags.Sprinting | AnimVariantTags.ExplosiveStride, 3);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill3Star, "On_Skill3_Roulette360", "Skill_Roulette", 0.68f, 0.38f, AnimVariantTags.HighPressure | AnimVariantTags.AgileStride, 3);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill3Star, "On_Skill3_FakeLeftGoRight", "Skill_BodyFeint", 0.54f, 0.36f, AnimVariantTags.Standing, 3);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill3Star, "On_Skill3_HeelChopCut", "Skill_HeelChop", 0.46f, 0.34f, AnimVariantTags.SharpTurn | AnimVariantTags.Sprinting, 3);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill3Star, "On_Skill3_LateralHeelToHeel", "Skill_HeelToHeel", 0.48f, 0.34f, AnimVariantTags.HighComposure | AnimVariantTags.AgileStride, 3);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill3Star, "On_Skill3_RonaldoChop", "Skill_HeelChop", 0.48f, 0.34f, AnimVariantTags.SharpTurn | AnimVariantTags.LengthyStride | AnimVariantTags.PowerStride, 3);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill3Star, "On_Skill3_BerbaSpinTurn", "Skill_BerbaSpin", 0.60f, 0.36f, AnimVariantTags.SharpTurn | AnimVariantTags.HighComposure, 3);
            Add(AnimDomain.OnBall, AnimCategory.OnBall_Skill3Star, "On_Skill3_ExplosiveStepover", "Skill_Stepover", 0.46f, 0.32f, AnimVariantTags.ExplosiveStride | AnimVariantTags.HighUrgency, 3);

            // ======================== GOALKEEPER (12 CATEGORIES) ========================
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SetFootwork, "Gk_Move_AthleticSetStance", AnimStateNames.Locomotion, 1.20f, 0f, AnimVariantTags.Standing);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SetFootwork, "Gk_Move_RapidLateralShuffle", AnimStateNames.Locomotion, 0.62f, 0f, AnimVariantTags.HighUrgency);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SetFootwork, "Gk_Move_CrossStepReposition", AnimStateNames.Locomotion, 0.58f, 0f, AnimVariantTags.Sprinting | AnimVariantTags.SharpTurn);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SetFootwork, "Gk_Move_LobBackpedalRetreat", AnimStateNames.Locomotion, 0.72f, 0f, AnimVariantTags.AerialHigh);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SetFootwork, "Gk_Move_1v1NarrowCrouchStalk", AnimStateNames.Locomotion, 0.90f, 0f, AnimVariantTags.HighPressure | AnimVariantTags.ShortDistance);

            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SaveLow, "Gk_SaveLow_SharpCollapseDrop", AnimStateNames.GkDiveLow, 0.92f, 0.34f, AnimVariantTags.LowGround | AnimVariantTags.ShortDistance);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SaveLow, "Gk_SaveLow_FullExtBottomCorner", AnimStateNames.GkDiveLow, 1.08f, 0.38f, AnimVariantTags.LowGround | AnimVariantTags.LongDistance);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SaveLow, "Gk_SaveLow_LateFingertipPush", AnimStateNames.GkDiveLow, 1.02f, 0.36f, AnimVariantTags.HighBallSpeed | AnimVariantTags.HighUrgency);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SaveLow, "Gk_SaveLow_SmotherHoldTuck", AnimStateNames.GkDiveLow, 1.00f, 0.40f, AnimVariantTags.HighComposure | AnimVariantTags.LowGround);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SaveLow, "Gk_SaveLow_WetTurfSlideGather", AnimStateNames.GkDiveLow, 1.15f, 0.36f, AnimVariantTags.WetTurf | AnimVariantTags.LowGround);

            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SaveMid, "Gk_SaveMid_TwoHandStrongCatch", AnimStateNames.GoalkeeperDive, 1.04f, 0.38f, AnimVariantTags.MidHeight | AnimVariantTags.HighComposure);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SaveMid, "Gk_SaveMid_SingleHandParryWide", AnimStateNames.GoalkeeperDive, 1.00f, 0.36f, AnimVariantTags.MidHeight | AnimVariantTags.HighBallSpeed);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SaveMid, "Gk_SaveMid_CloseReflexPalm", AnimStateNames.GoalkeeperDive, 0.86f, 0.32f, AnimVariantTags.ShortDistance | AnimVariantTags.HighUrgency);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SaveMid, "Gk_SaveMid_WrongFootReverseDive", AnimStateNames.GoalkeeperDive, 1.08f, 0.40f, AnimVariantTags.SharpTurn);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SaveMid, "Gk_SaveMid_GatherRollCushion", AnimStateNames.GoalkeeperDive, 1.12f, 0.38f, AnimVariantTags.WetTurf);

            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SaveHigh, "Gk_SaveHigh_TopHandTipOverBar", AnimStateNames.GkDiveHigh, 1.12f, 0.40f, AnimVariantTags.AerialHigh | AnimVariantTags.HighBallSpeed);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SaveHigh, "Gk_SaveHigh_BackpedalLobTip", AnimStateNames.GkDiveHigh, 1.18f, 0.44f, AnimVariantTags.AerialHigh | AnimVariantTags.SharpTurn);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SaveHigh, "Gk_SaveHigh_TwoHandCornerSnatch", AnimStateNames.GkDiveHigh, 1.10f, 0.40f, AnimVariantTags.AerialHigh | AnimVariantTags.HighComposure);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SaveHigh, "Gk_SaveHigh_CrossBodyReach", AnimStateNames.GkDiveHigh, 1.14f, 0.42f, AnimVariantTags.AerialHigh | AnimVariantTags.HighUrgency);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SaveHigh, "Gk_SaveHigh_ArcingFullStretch", AnimStateNames.GkDiveHigh, 1.16f, 0.40f, AnimVariantTags.AerialHigh | AnimVariantTags.LengthyStride);

            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_ReflexLegStar, "Gk_Reflex_SplitLegKickSave", AnimStateNames.GkDiveLow, 0.68f, 0.32f, AnimVariantTags.LowGround | AnimVariantTags.ShortDistance | AnimVariantTags.HighBallSpeed);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_ReflexLegStar, "Gk_Reflex_SpreadingStarBlock", AnimStateNames.GoalkeeperDive, 0.74f, 0.35f, AnimVariantTags.HighPressure | AnimVariantTags.ShortDistance);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_ReflexLegStar, "Gk_Reflex_PointBlankChestParry", AnimStateNames.GkCatch, 0.62f, 0.30f, AnimVariantTags.MidHeight | AnimVariantTags.HighBallSpeed);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_ReflexLegStar, "Gk_Reflex_KneelingTrailLeg", AnimStateNames.GkDiveLow, 0.72f, 0.34f, AnimVariantTags.LowGround | AnimVariantTags.SharpTurn);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_ReflexLegStar, "Gk_Reflex_DoubleSaveScramble", AnimStateNames.GkDiveLow, 0.84f, 0.36f, AnimVariantTags.HighUrgency | AnimVariantTags.Fatigued);

            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_ParryGrounded, "Gk_Parry_SafeLateralPalmCorner", AnimStateNames.GkDiveLow, 0.88f, 0.36f, AnimVariantTags.LowGround | AnimVariantTags.HighComposure);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_ParryGrounded, "Gk_Parry_GroundedCrossTipFar", AnimStateNames.GkDiveLow, 0.94f, 0.36f, AnimVariantTags.LowGround | AnimVariantTags.SharpTurn | AnimVariantTags.HighUrgency);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_ParryGrounded, "Gk_Parry_CrouchDownCushion", AnimStateNames.GkCatch, 0.74f, 0.38f, AnimVariantTags.LowGround | AnimVariantTags.ShortDistance);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_ParryGrounded, "Gk_Parry_StretchedBootCutback", AnimStateNames.GkDiveLow, 0.78f, 0.34f, AnimVariantTags.LowGround | AnimVariantTags.HighBallSpeed);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_ParryGrounded, "Gk_Parry_BouncingSkidderDeflect", AnimStateNames.GkDiveLow, 0.92f, 0.36f, AnimVariantTags.WetTurf | AnimVariantTags.LowGround);

            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_CatchCrossAerial, "Gk_Catch_HighKneeDominantClaim", AnimStateNames.GkCatch, 0.96f, 0.44f, AnimVariantTags.AerialHigh | AnimVariantTags.HighComposure);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_CatchCrossAerial, "Gk_Catch_ContestedTrafficLeap", AnimStateNames.GkCatch, 1.00f, 0.44f, AnimVariantTags.AerialHigh | AnimVariantTags.ContactDuel | AnimVariantTags.HighPressure);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_CatchCrossAerial, "Gk_Catch_RunOutPluckSixYard", AnimStateNames.GkCatch, 0.94f, 0.42f, AnimVariantTags.AerialHigh | AnimVariantTags.Sprinting);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_CatchCrossAerial, "Gk_Catch_BackpedalUnderBar", AnimStateNames.GkCatch, 1.02f, 0.46f, AnimVariantTags.AerialHigh | AnimVariantTags.SharpTurn);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_CatchCrossAerial, "Gk_Catch_ChestGatherClean", AnimStateNames.GkCatch, 0.76f, 0.40f, AnimVariantTags.MidHeight);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_CatchCrossAerial, "Gk_Catch_WetBobbleReSecure", AnimStateNames.GkCatch, 1.08f, 0.40f, AnimVariantTags.WetTurf);

            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_PunchClear, "Gk_Punch_TwoFistPowerClear", AnimStateNames.GkCatch, 0.88f, 0.42f, AnimVariantTags.AerialHigh | AnimVariantTags.HighAggression);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_PunchClear, "Gk_Punch_SingleFistFlyingOver", AnimStateNames.GkDiveHigh, 0.96f, 0.42f, AnimVariantTags.AerialHigh | AnimVariantTags.Sprinting | AnimVariantTags.HighUrgency);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_PunchClear, "Gk_Punch_BackSafetyCorner", AnimStateNames.GkDiveHigh, 0.94f, 0.44f, AnimVariantTags.SharpTurn | AnimVariantTags.WetTurf);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_PunchClear, "Gk_Punch_ContestedBodyShield", AnimStateNames.GkCatch, 0.92f, 0.42f, AnimVariantTags.AerialHigh | AnimVariantTags.ContactDuel | AnimVariantTags.HighPressure);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_PunchClear, "Gk_Punch_LowDivingFistOffHead", AnimStateNames.GoalkeeperDive, 0.90f, 0.38f, AnimVariantTags.MidHeight | AnimVariantTags.HighAggression);

            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SmotherSweeper, "Gk_1v1_SlidingFeetSmother", AnimStateNames.GkDiveLow, 0.96f, 0.36f, AnimVariantTags.LowGround | AnimVariantTags.HighPressure | AnimVariantTags.ShortDistance);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SmotherSweeper, "Gk_1v1_BraveSnatchThroughLegs", AnimStateNames.GkDiveLow, 0.90f, 0.38f, AnimVariantTags.HighAggression | AnimVariantTags.ContactDuel);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SmotherSweeper, "Gk_Sweeper_OutsideBoxSlideClear", AnimStateNames.SlideTackle, 1.08f, 0.36f, AnimVariantTags.Sprinting | AnimVariantTags.HighUrgency);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SmotherSweeper, "Gk_Sweeper_RushHeaderClear", AnimStateNames.Header, 0.92f, 0.44f, AnimVariantTags.AerialHigh | AnimVariantTags.Sprinting);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_SmotherSweeper, "Gk_1v1_DelayStandSpread", AnimStateNames.Locomotion, 0.80f, 0f, AnimVariantTags.HighComposure | AnimVariantTags.Standing);

            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_ThrowDistribution, "Gk_Throw_UnderarmBowlRoll", AnimStateNames.GoalkeeperThrow, 0.82f, 0.48f, AnimVariantTags.ShortDistance | AnimVariantTags.LowGround);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_ThrowDistribution, "Gk_Throw_SideArmFullbackSling", AnimStateNames.GoalkeeperThrow, 0.88f, 0.46f, AnimVariantTags.HighComposure);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_ThrowDistribution, "Gk_Throw_JavelinOverarmCounter", AnimStateNames.GoalkeeperThrow, 1.02f, 0.50f, AnimVariantTags.LongDistance | AnimVariantTags.HighUrgency);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_ThrowDistribution, "Gk_Throw_BaseballFlatLong", AnimStateNames.GoalkeeperThrow, 0.96f, 0.48f, AnimVariantTags.LongDistance | AnimVariantTags.HighBallSpeed);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_ThrowDistribution, "Gk_Throw_FakePumpHold", AnimStateNames.GoalkeeperThrow, 0.78f, 0.42f, AnimVariantTags.HighPressure);

            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_FootDistribution, "Gk_Kick_LowDrivenSideVolley", AnimStateNames.Volley, 0.86f, 0.46f, AnimVariantTags.LongDistance | AnimVariantTags.HighUrgency | AnimVariantTags.MidHeight);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_FootDistribution, "Gk_Kick_LoftedDropKickPunt", AnimStateNames.Cross, 0.94f, 0.48f, AnimVariantTags.LongDistance | AnimVariantTags.AerialHigh);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_FootDistribution, "Gk_Kick_RollOutShortPass", AnimStateNames.Pass, 0.64f, 0.42f, AnimVariantTags.ShortDistance | AnimVariantTags.HighComposure);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_FootDistribution, "Gk_Kick_PressuredFirstTimeHoof", AnimStateNames.Cross, 0.68f, 0.44f, AnimVariantTags.HighPressure | AnimVariantTags.HighUrgency);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_FootDistribution, "Gk_Kick_GoalKickRunUpStrike", AnimStateNames.Cross, 1.15f, 0.56f, AnimVariantTags.SetPiece | AnimVariantTags.LongDistance);

            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_ReactionsRecovery, "Gk_React_RapidDiveToFeetUp", AnimStateNames.GetUp, 0.78f, 0.50f, AnimVariantTags.HighUrgency);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_ReactionsRecovery, "Gk_React_PushUpLineDoubleWave", AnimStateNames.Locomotion, 1.50f, 0f, AnimVariantTags.HighComposure);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_ReactionsRecovery, "Gk_React_PostConcedeGroundSlam", AnimStateNames.Locomotion, 1.70f, 0f, AnimVariantTags.HighAggression);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_ReactionsRecovery, "Gk_React_FreeKickWallPoint", AnimStateNames.Locomotion, 1.60f, 0f, AnimVariantTags.SetPiece);
            Add(AnimDomain.Goalkeeper, AnimCategory.Gk_ReactionsRecovery, "Gk_React_BigSaveFistPump", AnimStateNames.CelebrateJump, 1.40f, 0f, AnimVariantTags.Standing);

            ByCategory = new AnimVariantSpec[count][];
            int total = 0;
            for (int i = 0; i < count; i++)
            {
                ByCategory[i] = lists[i].ToArray();
                total += ByCategory[i].Length;
            }
            TotalCount = total;
        }

        public static int TotalVariantCount => TotalCount;

        public static int CategoryCount => ByCategory.Length;

        public static ReadOnlySpan<AnimVariantSpec> GetVariants(AnimCategory category) => ByCategory[(int)category];

        /// <summary>
        /// Deterministically selects the highest-scoring animation variant for a player &amp; match scenario,
        /// computing mirror state and biomechanical playback speed scale (e.g. shorter explosive players step faster;
        /// fatigued players slow slightly). Returns a result with <see cref="SelectedAnimVariant.IsValid"/> false
        /// when the player's skill stars are below every variant's <see cref="AnimVariantSpec.MinSkillStars"/>.
        /// </summary>
        public static SelectedAnimVariant SelectVariant(
            AnimCategory category,
            in PlayerAnimProfile player,
            in AnimScenarioContext ctx)
        {
            var variants = ByCategory[(int)category];
            AnimVariantTags activeTags = ComputeActiveTags(in player, in ctx);

            int bestIdx = -1;
            float bestScore = float.NegativeInfinity;

            for (int i = 0; i < variants.Length; i++)
            {
                ref readonly var v = ref variants[i];
                if (v.MinSkillStars > player.SkillStars) continue;

                float score = ScoreTags(v.Tags, activeTags);
                // Deterministic subtle player-seed tie-breaker so teammates with identical states vary naturally.
                uint hash = (uint)((player.Seed * 73856093) ^ ((int)category * 19349663) ^ (i * 83492791));
                hash ^= hash >> 13;
                // Kept below the smallest real score gap (0.05) so it only breaks genuine ties and never
                // overrides a contextually better variant: max 255 * 0.0001 = 0.0255.
                score += (hash & 0xFFu) * 0.0001f;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestIdx = i;
                }
            }

            if (bestIdx < 0) return default;

            bool mirror = ctx.RequestedSide == ActionSide.Left;
            float heightFactor = 183f / SimMath.Clamp(player.HeightCm, 165, 205);
            float fatigueFactor = 1f - 0.10f * player.Fatigue01;
            float urgencyFactor = 1f + 0.08f * ctx.Urgency01;
            float speedScale = SimMath.Clamp(heightFactor * fatigueFactor * urgencyFactor, 0.85f, 1.18f);

            return new SelectedAnimVariant(variants[bestIdx], mirror, speedScale, bestScore);
        }

        private static AnimVariantTags ComputeActiveTags(in PlayerAnimProfile p, in AnimScenarioContext c)
        {
            AnimVariantTags t = AnimVariantTags.None;

            if (p.Fatigue01 >= 0.65f) t |= AnimVariantTags.Fatigued;
            if (p.Composure01 >= 0.72f) t |= AnimVariantTags.HighComposure;
            if (p.Aggression01 >= 0.68f) t |= AnimVariantTags.HighAggression;

            switch (p.Stride)
            {
                case StrideArchetype.Explosive: t |= AnimVariantTags.ExplosiveStride; break;
                case StrideArchetype.Lengthy: t |= AnimVariantTags.LengthyStride; break;
                case StrideArchetype.TechnicalAgile: t |= AnimVariantTags.AgileStride; break;
                case StrideArchetype.StockyPower: t |= AnimVariantTags.PowerStride; break;
            }

            if (c.PressureDistM <= 1.8f) t |= AnimVariantTags.HighPressure;
            if (c.Urgency01 >= 0.72f) t |= AnimVariantTags.HighUrgency;
            if (c.WetTurf) t |= AnimVariantTags.WetTurf;
            if (SimMath.Abs(c.TurnAngleDeg) >= 55f || SimMath.Abs(c.ApproachAngleDeg) >= 55f) t |= AnimVariantTags.SharpTurn;
            if (c.ContactSide != ContactSide.None) t |= AnimVariantTags.ContactDuel;
            if (c.SetPiece != SetPieceAnimContext.None) t |= AnimVariantTags.SetPiece;
            if (c.RequestedSide != p.PreferredFoot) t |= AnimVariantTags.WeakFoot;

            if (c.BallHeightM >= 1.35f) t |= AnimVariantTags.AerialHigh;
            else if (c.BallHeightM >= 0.50f) t |= AnimVariantTags.MidHeight;
            else t |= AnimVariantTags.LowGround;

            if (c.BallSpeedMps >= 18f) t |= AnimVariantTags.HighBallSpeed;
            if (c.TargetDistM >= 22f) t |= AnimVariantTags.LongDistance;
            else if (c.TargetDistM <= 9f) t |= AnimVariantTags.ShortDistance;

            if (c.SpeedRatio <= 0.12f) t |= AnimVariantTags.Standing;
            else if (c.SpeedRatio >= 0.78f) t |= AnimVariantTags.Sprinting;

            return t;
        }

        private const AnimVariantTags SituationalOverrideTags =
            AnimVariantTags.WetTurf |
            AnimVariantTags.SetPiece |
            AnimVariantTags.ContactDuel |
            AnimVariantTags.HighPressure |
            AnimVariantTags.SharpTurn |
            AnimVariantTags.HighUrgency |
            AnimVariantTags.WeakFoot;

        private static float ScoreTags(AnimVariantTags variantTags, AnimVariantTags activeTags)
        {
            if (variantTags == AnimVariantTags.None) return 0.25f;
            AnimVariantTags matchedMask = variantTags & activeTags;
            int matched = PopCount((uint)matchedMask);
            int situationalMatched = PopCount((uint)(matchedMask & SituationalOverrideTags));
            int total = PopCount((uint)variantTags);
            int missed = total - matched;
            // High precision bonus for matching exact scenario/player flags, plus contextual specificity
            // weight so wet turf / duels / pressure / set-pieces override generic baseline player traits.
            return matched * 2.0f + situationalMatched * 0.6f - missed * 0.65f;
        }

        private static int PopCount(uint v)
        {
            int c = 0;
            while (v != 0u)
            {
                v &= v - 1u;
                c++;
            }
            return c;
        }
    }
}
