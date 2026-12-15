namespace OpenFifa.Core
{
    /// <summary>
    /// Data-driven configuration for boot-ball contact impulse, headers, traps, error cones, dribbling, tackles,
    /// and goalkeeper saves. Biomechanical contact ratios are calibrated against published football kick, header,
    /// and goalkeeper literature (Asai &amp; Nunome 2012; Goff &amp; Carré 2010; FIFA Quality Pro). Units are SI.
    /// </summary>
    public sealed class SimActionConfig
    {
        // ---- Wind-up (seconds from request to contact frame); animation syncs to the KickWindup event. ----
        public float PassWindup = 0.10f;
        public float PassWindupPerPower = 0.08f;
        public float LobWindup = 0.18f;
        public float CrossWindup = 0.22f;
        public float ShotWindup = 0.20f;
        public float ShotWindupPerPower = 0.15f;
        public float FinesseWindup = 0.24f;
        public float DrivenWindup = 0.22f;
        public float PowerShotWindup = 0.34f;
        public float PowerShotWindupPerPower = 0.16f;
        public float TackleWindup = 0.15f;
        public float SlideWindup = 0.12f;

        /// <summary>Recovery after a kick before the kicker can act again (s).</summary>
        public float KickRecovery = 0.15f;

        /// <summary>The kicker cannot re-control the ball for this long after the contact frame (s).</summary>
        public float KickerControlCooldown = 0.30f;

        // ---- Error cones: sd (degrees) before skill, pressure, weak foot and power scaling. ----
        public float PassErrorDeg = 5f;
        public float ThroughErrorDeg = 6f;
        public float LobErrorDeg = 7f;
        public float CrossErrorDeg = 8f;
        public float ShotErrorDeg = 7f;
        public float FinesseErrorDeg = 6f;
        public float DrivenErrorDeg = 8f;

        /// <summary>Error multiplier at full pressure (opponent touching distance), reduced by composure.</summary>
        public float PressureErrorFactor = 0.9f;

        /// <summary>Error grows with power^2 by this factor (power shots are wilder).</summary>
        public float PowerErrorFactor = 0.8f;

        /// <summary>Error multiplier per missing weak-foot star (5 stars = 1x).</summary>
        public float WeakFootErrorPerStar = 0.22f;

        public float HeaderErrorFactor = 1.6f;

        /// <summary>Distance (m) at which an opponent applies zero pressure; full pressure at 0.5 m.</summary>
        public float PressureRadius = 3.0f;

        // ---- Forward rigid-body boot-ball impulse parameters (Asai & Nunome 2012). ----
        /// <summary>Effective striking foot+shank mass (kg). Combined with BootRestitution gives ~1.17x ball-to-foot speed ratio.</summary>
        public float BootEffectiveMass = 1.45f;
        /// <summary>Boot-ball normal coefficient of restitution (Asai &amp; Nunome 2012: ~0.50-0.55).</summary>
        public float BootRestitution = 0.52f;
        /// <summary>Boot-ball effective tangential friction &amp; deformation grip coefficient.</summary>
        public float BootFriction = 0.55f;
        /// <summary>Deformable boot-ball tangential torque transfer efficiency (Asai &amp; Nunome 2012: ~0.35 during 10 ms impact compression).</summary>
        public float BootSpinTransferEfficiency = 0.36f;
        /// <summary>Linear launch coupling factor for tangential brush impulse (jTang) into total launch velocity magnitude.</summary>
        public float BootTangentialSpeedCoupling = 0.12f;
        /// <summary>Normal-impulse vertical-offset launch lift factor (1.0 = exact rigid-body vLaunch.Y geometry).</summary>
        public float BootContactElevationScale = 1.0f;
        /// <summary>Stochastic contact-point offset scatter amplitude (m) for low-skill strikes (reduced cleanly by technique).</summary>
        public float BootContactScatterMax = 0.016f;
        /// <summary>Extra contact-point scatter multiplier on weak-foot mishits.</summary>
        public float WeakFootContactScatterScale = 0.75f;
        /// <summary>Smooth tanh soft-saturation knee (m/s) and physical upper ceiling (m/s) on struck shots.</summary>
        public float ShotSoftCapStart = 33.6f;
        public float ShotSpeedHardCap = 35.0f;
        /// <summary>Physical speed cap (m/s) on lofted passes, crosses, and lobs.</summary>
        public float LoftedPassMaxSpeed = 42.5f;
        /// <summary>Plain ground pass launch spin fraction of pure rolling spin (0.18 = ~18-26 rad/s off side-foot, letting grass spin it up).</summary>
        public float GroundPassLaunchSpinFraction = 0.18f;
        /// <summary>Driven ground pass launch spin fraction of pure rolling spin (0.26 = ~40-50 rad/s off instep, well below Coulomb ceiling).</summary>
        public float DrivenPassLaunchSpinFraction = 0.26f;
        /// <summary>Run-up horizontal foot-speed transfer fraction onto unconstrained strikes.</summary>
        public float RunUpVelocityTransfer = 0.102f;
        /// <summary>Oblique rifle/screw spin ratio for assisted target-solved crosses/free kicks.</summary>
        public float ObliqueScrewSpinRatio = 0.22f;

        // ---- Pass & loft tuning. ----
        public float PassArrivalSpeedMin = 5.4f;
        public float PassArrivalSpeedRange = 3.8f;
        public float PassMinLaunchSpeed = 10.2f;
        public float PassMaxSpeed = 22.0f;
        public float ShortPassDistanceCap = 25.0f;
        public float ShortPassMaxLaunchSpeed = 15.8f;
        public float UnassistedPassMinDistance = 6f;
        public float UnassistedPassDistanceRange = 34f;
        public float ThroughLeadDistance = 5f;
        public float LobElevationDeg = 40f;
        public float LobBackSpin = 48f;
        public float DrivenLobBackSpin = 28f;
        public float LobbedThroughBackSpin = 52f;
        public float CrossElevationDeg = 22f;
        public float CrossBackSpin = 5f;
        public float CrossSideSpin = 36f;

        // ---- Forward boot-head swing speed (m/s) & 3D contact geometry tables (Asai & Nunome 2012: 14-26 m/s). ----
        public float ShotFootSpeedMin = 17.0f;
        public float ShotFootSpeedRange = 8.4f;
        public float ShotContactOffsetYBase = -0.006f;
        public float ShotContactOffsetYPower = -0.014f;
        public float ShotBrushBaseDeg = 6.8f;
        public float ShotBrushCurveDeg = 4.8f;
        public float LowShotBrushDeg = 3.5f;

        public float FinesseFootSpeedMin = 18.4f;
        public float FinesseFootSpeedRange = 7.6f;
        public float FinesseContactOffsetXMin = 0.016f;
        public float FinesseContactOffsetXCurve = 0.008f;
        public float FinesseContactOffsetY = -0.024f;
        public float FinesseAttackAngleBaseDeg = 12f;
        public float FinesseAttackAngleCurveDeg = 10f;
        public float FinesseBrushYBaseDeg = 12f;
        public float FinesseBrushYCurveDeg = 6f;

        public float DrivenFootSpeedMin = 18.2f;
        public float DrivenFootSpeedRange = 8.4f;
        public float DrivenContactOffsetY = -0.005f;
        public float DrivenBrushBaseDeg = 5.0f;
        public float DrivenBrushCurveDeg = 4.0f;

        public float TrivelaFootSpeedMin = 21.8f;
        public float TrivelaFootSpeedRange = 6.2f;
        public float TrivelaSpeedMax = 27.0f;
        public float TrivelaContactOffsetXMin = 0.022f;
        public float TrivelaContactOffsetXCurve = 0.011f;
        public float TrivelaContactOffsetY = -0.020f;
        public float TrivelaAttackAngleBaseDeg = 16f;
        public float TrivelaAttackAngleCurveDeg = 12f;
        public float TrivelaBrushYBaseDeg = 19f;
        public float TrivelaBrushYCurveDeg = 9f;

        public float PowerShotFootSpeedMin = 15.5f;
        public float PowerShotFootSpeedBaseMax = 20.4f;
        public float PowerShotFootSpeedAttrSpan = 10.2f;
        public float PowerShotPowerExponent = 0.66f;
        public float PowerShotContactOffsetY = -0.0045f;
        public float PowerShotBrushBaseDeg = 5.5f;
        public float PowerShotBrushCurveDeg = 3.5f;
        public float PowerShotBrushLowTechDeg = 4.0f;
        public float PowerShotKnuckleMinPower = 0.88f;
        public float PowerShotKnuckleMinSkill = 0.72f;
        public float PowerShotKnuckleMaxCurve = 0.65f;
        public float KnuckleBrushOffsetDeg = 0.45f;

        /// <summary>Dipping free-kick solver: clears a 9.15 m jumping wall at 2.48-2.62 m and dips via topspin into the top corner (2.02-2.28 m).</summary>
        public float DippingFreeKickFootSpeedMin = 23.6f;
        public float DippingFreeKickFootSpeedRange = 4.2f;
        public float DippingFreeKickContactOffsetXBase = 0.012f;
        public float DippingFreeKickContactOffsetXCurve = 0.010f;
        public float DippingFreeKickContactOffsetY = -0.024f;
        public float DippingFreeKickSweepXBaseDeg = 7f;
        public float DippingFreeKickSweepXCurveDeg = 8f;
        public float DippingFreeKickSweepYBaseDeg = 15f;
        public float DippingFreeKickSweepYCurveDeg = 12f;
        public float DippingFreeKickWallDistance = 9.15f;
        public float DippingFreeKickWallClearance = 2.50f;
        public float DippingFreeKickWallMaxY = 2.62f;
        public float DippingFreeKickTargetMinY = 2.02f;
        public float DippingFreeKickTargetMaxY = 2.28f;

        /// <summary>Chip shot forward under-ball scoop geometry (derives backspin directly from r_c x J_t / I).</summary>
        public float ChipContactOffsetY = -0.056f;
        public float ChipScoopSweepDeg = -18f;

        /// <summary>Emergent knuckleball activation thresholds (data-driven, zero inline literals in MatchSim.Actions).</summary>
        public float EmergentKnuckleMinVy = 0.25f;
        public float EmergentKnuckleMinSpeed = 24.0f;

        /// <summary>Half-volley dip bonus thresholds and release heights (data-driven, zero inline literals in MatchSim.Actions).</summary>
        public float HalfVolleyMinRisingVy = 0.3f;
        public float HalfVolleyMaxHeight = 0.65f;
        public float HalfVolleyTopSpinBonus = 8f;
        public float ThrowInReleaseHeight = 1.9f;
        public float GkReleaseHeight = 1.0f;

        /// <summary>Header 3D oblique rigid-body collision parameters (head+neck mass, forehead COR, neck-snap speed, friction, spin efficiency, hard cap).</summary>
        public float HeaderHeadMass = 6.5f;
        public float HeaderRestitution = 0.54f;
        public float HeaderNeckSnapSpeedMin = 2.4f;
        public float HeaderNeckSnapSpeedRange = 5.6f;
        public float HeaderMaxSpeed = 19.5f;
        public float HeaderTangentialFriction = 0.35f;
        public float HeaderSpinTransferEfficiency = 0.48f;
        public float HeaderPassNormalTiltBaseDeg = 7f;
        public float HeaderPassNormalTiltPowerDeg = 7f;
        public float HeaderRunInTransfer = 0.85f;

        // ---- Kick variants (KickStyle). ----
        public float DrivenPassArrivalBonus = 6.5f;
        public float DrivenPassMinLaunchSpeed = 18.2f;
        public float DrivenPassMaxSpeed = 24.0f;
        public float DrivenLobElevationDeg = 20f;
        public float LobbedThroughElevationDeg = 32f;
        public float ChipElevationDeg = 38f;
        public float ChipBackSpin = 48f;
        public float ChipMaxSpeed = 23f;
        public float LowShotContactOffsetY = 0.002f;
        public float LowShotSpeedFactor = 0.92f;

        /// <summary>Kick reach: ball centre within this flat distance at the contact frame.</summary>
        public float KickReach = 1.1f;
        public float VolleyMaxHeight = 1.35f;
        public float VolleyBallVelocityTransfer = 0.25f;
        public float HeaderMinHeight = 1.2f;
        public float HeaderMaxHeight = 2.6f;

        /// <summary>Assisted pass: max angle (deg) between aim and a teammate for auto-targeting.</summary>
        public float PassAssistConeDeg = 35f;

        // ---- Dribbling and possession. ----
        public float ControlRadius = 0.85f;
        public float ControlMaxHeight = 1.9f;
        public float LooseRadius = 2.8f;
        public float TouchIntervalSlow = 0.55f;
        public float TouchIntervalFast = 0.32f;
        public float SprintTouchIntervalFactor = 1.5f;
        public float CloseTouchLead = 0.45f;
        public float SprintTouchLead = 1.4f;
        public float SprintTouchLeadLowSkill = 1.6f;
        public float MaxTouchSpeedOverPlayer = 3.0f;
        public float RetouchTurnDeg = 40f;
        public float MinTouchInterval = 0.12f;
        public float ControlledSprintTouchInterval = 0.24f;
        public float ControlledSprintTouchLead = 0.42f;
        public float AgileStrafeTouchInterval = 0.26f;
        public float AgileStrafeTouchLead = 0.40f;

        /// <summary>First touch: incoming relative speed (m/s) a 0 / 99 control player can kill cleanly.</summary>
        public float FirstTouchCleanSpeedMin = 4.5f;
        public float FirstTouchCleanSpeedRange = 13.5f;
        public float FirstTouchErrorPerSpeed = 0.30f;
        public float FirstTouchCushionDropSpeed = 0.6f;
        public float FirstTouchPopPerError = 1.1f;
        public float FirstTouchGroundPopThreshold = 0.8f;
        public float FirstTouchCushionBackSpin = 10f;
        public float HighSpeedBodyBlockMinSpeed = 32f;

        /// <summary>Anatomical soft-body trap thresholds (m), normal restitutions, plane tilts (deg), and composure give parameters.</summary>
        public float ChestTrapHeightMin = 1.05f;
        public float ThighTrapHeightMin = 0.55f;
        public float ChestTrapRestitution = 0.09f;
        public float ThighTrapRestitution = 0.17f;
        public float FootTrapRestitution = 0.14f;
        public float ChestTrapPlaneTiltDeg = 22f;
        public float ThighTrapPlaneTiltDeg = 58f;
        public float FootTrapPlaneTiltDeg = 75f;
        public float TrapTangentialRetentionBase = 0.16f;
        public float TrapComposureGiveFactor = 0.78f;
        public float TrapControlSkillWeight = 0.55f;
        public float TrapComposureSkillWeight = 0.45f;
        public float TrapChestBackSpinScale = 1.25f;
        public float ChestTrapErrorScale = 0.82f;
        public float ThighTrapErrorScale = 1.12f;
        public float TrapDirectionalSpreadMax = 0.52f;
        public float TrapCarryBlendBase = 0.45f;
        public float TrapCarryBlendSkill = 0.35f;
        public float TrapNudgeBase = 0.35f;
        public float TrapNudgeStick = 0.35f;
        public float TrapScatterStickScale = 1.05f;
        public float TrapScatterIdleScale = 1.28f;
        public float TrapEliteMaxExitSpeed = 1.9f;

        // ---- Tackles. ----
        public float StandingTackleRange = 1.6f;
        public float SlideTackleRange = 1.4f;
        public float SlideSpeed = 6.5f;
        public float SlideDuration = 0.5f;
        public float SlideGroundTime = 0.9f;
        public float TackleMissStagger = 0.5f;
        public float TackledStagger = 0.35f;
        public float TackleSkillScale = 15f;
        public float JockeyTackleBonus = 0.4f;
        public float ShieldTackleMalus = 0.6f;
        public float FoulBaseStanding = 0.05f;
        public float FoulBaseSlide = 0.12f;
        public float FoulFromBehind = 0.45f;
        public float FoulOnMissedBall = 0.25f;
        public float YellowFromBehindSlide = 0.5f;
        public float YellowFromBehindStanding = 0.2f;
        public float LostTackleControlCooldown = 0.6f;

        // ---- Goalkeeper kinematic glove-contact parameters. ----
        public float GkStandingReach = 0.9f;
        public float GkDiveReachRange = 2.1f;
        public float GkMaxReachHeight = 2.5f;
        public float GkShoulderHeight = 1.42f;
        /// <summary>Height (m) below which getting down to low corner shots incurs a dive-down reach/time penalty.</summary>
        public float GkLowDiveThresholdHeight = 0.65f;
        public float GkLowDiveVerticalPenalty = 0.85f;
        public float GkLowDiveTimePenalty = 0.055f;
        public float GkReactionTimeBase = 0.25f;
        public float GkReactionTimeSkillReduction = 0.07f;
        public float GkDiveSpeedBase = 5.4f;
        public float GkDiveSpeedSkillRange = 2.2f;
        /// <summary>Explosive lateral leg push-off dive acceleration (m/s^2, Ibrahim et al. 2019: ~13-21 m/s^2) so time-gated dive reach scales realistically with shot speed.</summary>
        public float GkDiveAccelerationBase = 16.0f;
        public float GkDiveAccelerationSkillRange = 5.0f;
        public float GkParryCooldownSeconds = 0.4f;
        public float GkBeatenCooldownSeconds = 0.3f;
        public float GkCatchProbTransitionBand = 0.28f;
        public float GkCatchStretchFadeWidth = 0.28f;
        public float GkGloveRestitution = 0.36f;
        public float GkTipRestitutionScale = 0.55f;
        public float GkGloveFriction = 0.48f;
        public float GkParryOutwardAngleDeg = 42f;
        public float GkParryOutwardNormalScale = 0.68f;
        public float GkParryNormalLiftBase = 0.24f;
        public float GkParryNormalLiftHigh = 0.18f;
        public float GkHighShotBarFraction = 0.62f;
        /// <summary>Hand velocity components (m/s) during dive contact for latex-glove rigid-body collision.</summary>
        public float GkHandLateralSpeedFactor = 0.55f;
        public float GkHandTipOverBarVy = 2.8f;
        public float GkHandHighDiveVy = 1.4f;
        public float GkHandLowDiveVy = 0.35f;
        public float GkHandTipForwardVz = 1.0f;
        public float GkHandParryForwardVz = 1.8f;
        /// <summary>Fingertip palm normal components (over-bar vs wide-post deflection).</summary>
        public float GkTipOverBarNormalX = 0.30f;
        public float GkTipOverBarNormalY = 0.85f;
        public float GkTipOverBarNormalZ = 0.43f;
        public float GkTipWideNormalX = 0.82f;
        public float GkTipWideNormalY = 0.28f;
        public float GkTipWideNormalZ = 0.50f;
        /// <summary>Reach-timing margin weights (reflexes bonus, high-speed penalty above 20 m/s, standing bonus, beat threshold).</summary>
        public float GkReachReflexBonus = 0.16f;
        public float GkReachSpeedPenaltyStart = 20.0f;
        public float GkReachSpeedPenaltySlope = 0.012f;
        public float GkReachStandingBonus = 0.22f;
        public float GkReachMinMargin = 0.12f;
        /// <summary>Maximum ball speed (m/s) a 99-Handling keeper can cleanly catch inside standing reach before impulse forces a parry.</summary>
        public float GkHandlingCatchSpeedMax = 26.5f;
        public float GkGripHandlingBase = 0.58f;
        public float GkGripHandlingSkill = 0.42f;
        public float GkGripStretchDrop = 0.32f;
        public float GkCatchMaxStretch = 0.80f;
        /// <summary>Stretch ratio (0..1) above which contact occurs on the fingertips rather than the full palm.</summary>
        public float GkFingertipStretchThreshold = 0.72f;
        /// <summary>Small stochastic skill noise (+/- fraction) on reach/grip evaluation so GK reach maps stay physically monotonic.</summary>
        public float GkSaveSkillNoise = 0.05f;
        public float GkReleaseProtectRadius = 2f;
        public float GkReleaseProtectSeconds = 0.25f;

        // ---- Bodies (ball-vs-player deflection and player-player separation). ----
        public float PlayerBodyRadius = 0.3f;
        public float PlayerSeparationRadius = 0.38f;
        public float PlayerHeadHeight = 1.9f;
        public float BodyRestitution = 0.35f;
        public float BodyDeflectionSpinTransfer = 0.6f;

        /// <summary>Knuckle shot (<see cref="KickStyle.Knuckle"/>): pace bonus over a plain shot and residual spin (&lt;1.5 rev/s).</summary>
        public float KnuckleShotSpeedFactor = 1.05f;
        public float KnuckleShotResidualSpin = 1.2f;

        // ---- Skill moves. ----
        public bool SkillMovesEnabled = true;
        public float SkillCooldown = 0.5f;
        public float SkillStartReach = 1.3f;
        public float SkillBiteRadius = 4.0f;
        public float SkillBiteBase = 0.4f;
        public float SkillBiteSkillScale = 22f;
        public float SkillBiteJockeyMalus = 0.5f;
        public float WrongFootSeconds = 0.5f;
        public float WrongFootLunge = 1.6f;
        public float WrongFootResponsiveness = 0.3f;
        public float WrongFootTackleMalus = 1.2f;
        public float SkillReleaseErrorDeg = 25f;
        public float SkillBotchLead = 1.6f;
        public float SkillReleaseTouchGap = 0.3f;

        // ---- Body contact (shoulder to shoulder, collisions). ----
        public float BodyContactAbsorb = 0.85f;
        public float BracedMassFactor = 4f;
        public float SeparationMassWeight = 0f;
        public float BodyContactMinSpeed = 1.2f;
        public float BodyContactEventSpeed = 4.0f;
        public float StumbleDeltaVMin = 2.0f;
        public float StumbleDeltaVRange = 2.5f;
        public float FallDeltaVOver = 2.5f;
        public float StumbleSeconds = 0.45f;
        public float ContactFallGroundTime = 2.4f;
        public float SpillControlBase = 1.1f;
        public float StumbleSpillSpeed = 2.5f;
        public float ShieldMassBonus = 0.6f;

        // ---- Tackle body outcomes. ----
        public float SlideWinFallChance = 0.35f;
        public float StandingWinFallChance = 0.05f;
        public float TackleFallGroundTime = 2.4f;
        public float GetUpGraceSeconds = 1.0f;
        public float GkGatherSpeed = 6f;

        public SimActionConfig Clone() => (SimActionConfig)MemberwiseClone();
    }
}
