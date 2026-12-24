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
        public float PassWindup = 0.044f;
        public float PassWindupPerPower = 0.028f;
        public float LobWindup = 0.14f;
        public float CrossWindup = 0.16f;
        public float ShotWindup = 0.130f;
        public float ShotWindupPerPower = 0.088f;
        public float FinesseWindup = 0.195f;
        public float DrivenWindup = 0.175f;
        public float PowerShotWindup = 0.27f;
        public float PowerShotWindupPerPower = 0.11f;
        public float TackleWindup = 0.066f;
        public float SlideWindup = 0.133f;

        /// <summary>Recovery after a kick before the kicker can act again (s).</summary>
        public float KickRecovery = 0.12f;
        /// <summary>Fraction of KickRecovery that is locked before movement/action cancel opens (0.5 = final 50% cancellable).</summary>
        public float KickRecoveryCancelFraction = 0.5f;

        /// <summary>The kicker cannot re-control the ball for this long after the contact frame (s).</summary>
        public float KickerControlCooldown = 0.30f;

        // ---- Error cones: sd (degrees) before skill, pressure, weak foot and power scaling. ----
        public float PassErrorDeg = 2.05f;
        public float ThroughErrorDeg = 1.25f;
        public float LobErrorDeg = 2.4f;
        public float CrossErrorDeg = 5.8f;
        public float ShotErrorDeg = 2.35f;
        public float FinesseErrorDeg = 1.85f;
        public float DrivenErrorDeg = 3.85f;

        /// <summary>Error multiplier at full pressure (opponent touching distance), reduced by composure.</summary>
        public float PressureErrorFactor = 13.50f;

        /// <summary>Error grows with power^2 by this factor (power shots are wilder).</summary>
        public float PowerErrorFactor = 0.8f;

        /// <summary>Error multiplier per missing weak-foot star (5 stars = 1x).</summary>
        public float WeakFootErrorPerStar = 0.22f;

        public float HeaderErrorFactor = 8.20f;
        /// <summary>Error multiplier for aerial volleys (ball above 0.45 m) reflecting real mid-air strike difficulty.</summary>
        public float VolleyErrorFactor = 8.40f;
        public float TrivelaErrorScale = 6.20f;
        public float LowDrivenErrorScale = 3.10f;

        /// <summary>Distance (m) at which an opponent applies zero pressure; full pressure at 0.5 m.</summary>
        public float PressureRadius = 3.0f;

        // ---- Forward rigid-body boot-ball impulse parameters (Asai & Nunome 2012: ball/foot ratio 1.25-1.35, foot 18-28 m/s). ----
        /// <summary>Effective striking foot+shank mass (kg). Combined with BootRestitution gives ~1.285x ball-to-foot speed ratio.</summary>
        public float BootEffectiveMass = 1.65f;
        /// <summary>Boot-ball normal coefficient of restitution (Asai &amp; Nunome 2012: ~0.55-0.65 effective spring restitution).</summary>
        public float BootRestitution = 0.62f;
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
        public float ShotSoftCapStart = 33.8f;
        public float ShotSpeedHardCap = 35.0f;
        /// <summary>Physical speed cap (m/s) on lofted passes, crosses, and lobs.</summary>
        public float LoftedPassMaxSpeed = 42.5f;
        /// <summary>Plain ground pass launch spin fraction of pure rolling spin (0.18 = ~18-26 rad/s off side-foot, letting grass spin it up).</summary>
        public float GroundPassLaunchSpinFraction = 0.18f;
        /// <summary>Driven ground pass launch spin fraction of pure rolling spin (0.20 = ~26-38 rad/s off instep, strictly below chip backspin).</summary>
        public float DrivenPassLaunchSpinFraction = 0.16f;
        /// <summary>Side-spin base &amp; Curve-attribute span (rad/s) for curled ground/driven/through passes.</summary>
        public float GroundPassCurveSpinBase = 8f;
        public float GroundPassCurveSpinSpan = 10f;
        /// <summary>Throw-in launch elevation (deg) and max release speed (m/s).</summary>
        public float ThrowInElevationDeg = 25f;
        public float ThrowInMaxSpeed = 15f;
        /// <summary>Run-up horizontal foot-speed transfer fraction onto unconstrained strikes.</summary>
        public float RunUpVelocityTransfer = 0.085f;
        /// <summary>Oblique rifle/screw spin ratio for assisted target-solved crosses/free kicks.</summary>
        public float ObliqueScrewSpinRatio = 0.22f;

        // ---- Pass & loft tuning (distance-adaptive lob elevation: 21-27 deg for 30-50 m long diagonals, 38-42 deg for short clips). ----
        public float PassArrivalSpeedMin = 4.0f;
        public float PassArrivalSpeedRange = 5.2f;
        public float PassMinLaunchSpeed = 10.2f;
        public float PassMaxSpeed = 26.5f;
        public float ShortPassDistanceCap = 25.0f;
        public float ShortPassMaxLaunchSpeed = 15.8f;
        public float UnassistedPassMinDistance = 6f;
        public float UnassistedPassDistanceRange = 34f;
        public float ThroughLeadDistance = 2.2f;
        public float ThroughArrivalSpeedFactor = 1.00f;
        public float LobElevationDeg = 27f;
        public float LobShortClipElevationDeg = 27f;
        public float LobLongDiagElevationDeg = 24f;
        public float LobShortClipDistance = 18f;
        public float LobLongDiagDistance = 38f;
        public float LobBackSpin = 44f;
        public float DrivenLobBackSpin = 28f;
        public float LobbedThroughBackSpin = 52f;
        public float CrossElevationDeg = 22f;
        public float CrossBackSpin = 5f;
        public float CrossSideSpin = 36f;

        // ---- Forward boot-head swing speed (m/s) & 3D contact geometry tables (Asai & Nunome 2012: 15-27.5 m/s). ----
        public float ShotFootSpeedMin = 15.2f;
        public float ShotFootSpeedRange = 5.4f;
        public float ShotContactOffsetYBase = -0.006f;
        public float ShotContactOffsetYPower = -0.012f;
        public float ShotBrushBaseDeg = 5.8f;
        public float ShotBrushCurveDeg = 4.2f;
        public float LowShotBrushDeg = 3.2f;

        public float FinesseFootSpeedMin = 16.0f;
        public float FinesseFootSpeedRange = 6.2f;
        public float FinesseContactOffsetXMin = 0.016f;
        public float FinesseContactOffsetXCurve = 0.008f;
        public float FinesseContactOffsetY = -0.024f;
        public float FinesseAttackAngleBaseDeg = 12f;
        public float FinesseAttackAngleCurveDeg = 10f;
        public float FinesseBrushYBaseDeg = 12f;
        public float FinesseBrushYCurveDeg = 6f;

        public float DrivenFootSpeedMin = 16.0f;
        public float DrivenFootSpeedRange = 6.6f;
        public float DrivenContactOffsetY = -0.006f;
        public float DrivenBrushBaseDeg = 4.5f;
        public float DrivenBrushCurveDeg = 3.5f;

        public float TrivelaFootSpeedMin = 19.2f;
        public float TrivelaFootSpeedRange = 5.6f;
        public float TrivelaSpeedMax = 27.0f;
        public float TrivelaContactOffsetXMin = 0.022f;
        public float TrivelaContactOffsetXCurve = 0.011f;
        public float TrivelaContactOffsetY = -0.020f;
        public float TrivelaAttackAngleBaseDeg = 16f;
        public float TrivelaAttackAngleCurveDeg = 12f;
        public float TrivelaBrushYBaseDeg = 19f;
        public float TrivelaBrushYCurveDeg = 9f;

        public float PowerShotFootSpeedMin = 14.0f;
        public float PowerShotFootSpeedBaseMax = 18.0f;
        public float PowerShotFootSpeedAttrSpan = 9.0f;
        public float PowerShotPowerExponent = 0.66f;
        /// <summary>Slightly below-center instep contact for authentic low-backspin flat power laser (Asai &amp; Nunome 2012: 8-22 rad/s backspin).</summary>
        public float PowerShotContactOffsetY = -0.010f;
        public float PowerShotBrushBaseDeg = -9.0f;
        public float PowerShotBrushLowTechDeg = -3.0f;
        public float PowerShotKnuckleMinPower = 0.88f;
        public float PowerShotKnuckleMinSkill = 0.72f;
        public float KnuckleBrushOffsetDeg = 0.45f;

        /// <summary>Dipping free-kick solver: clears wall and dips via topspin into the top corner (2.02-2.28 m).</summary>
        public float DippingFreeKickFootSpeedMin = 21.2f;
        public float DippingFreeKickFootSpeedRange = 3.8f;
        public float DippingFreeKickContactOffsetXBase = 0.012f;
        public float DippingFreeKickContactOffsetXCurve = 0.010f;
        public float DippingFreeKickContactOffsetY = -0.024f;
        public float DippingFreeKickSweepXBaseDeg = 7f;
        public float DippingFreeKickSweepXCurveDeg = 8f;
        public float DippingFreeKickSweepYBaseDeg = 15f;
        public float DippingFreeKickSweepYCurveDeg = 12f;
        public float DippingFreeKickMinDist = 17f;
        public float DippingFreeKickMaxDist = 33f;
        public float DippingFreeKickWallDistance = 9.15f;
        public float DippingFreeKickWallClearance = 2.50f;
        public float DippingFreeKickWallMaxY = 2.62f;
        public float DippingFreeKickTargetMinY = 2.02f;
        public float DippingFreeKickTargetMaxY = 2.28f;

        /// <summary>Chip shot forward deep under-ball scoop geometry (derives 50-62 rad/s backspin directly from r_c x J_t / I).</summary>
        public float ChipContactOffsetY = -0.072f;
        public float ChipScoopSweepDeg = -10f;
        /// <summary>Lofted pass forward under-ball contact geometry (derives backspin from r_c x J_t / I).</summary>
        public float LobContactOffsetY = -0.062f;
        public float LobScoopSweepDeg = -24f;
        /// <summary>Cross forward inside/outside whip contact geometry (derives curl + screw + slight backspin from r_c x J_t / I).</summary>
        public float CrossContactOffsetXBase = 0.016f;
        public float CrossContactOffsetXSpan = 0.010f;
        public float CrossContactOffsetY = -0.036f;
        public float CrossAttackAngleBaseDeg = 10f;
        public float CrossAttackAngleSpanDeg = 10f;
        public float CrossBrushYDeg = -6f;

        /// <summary>Header target geometry &amp; pitch clamps (data-driven, zero inline literals in KickSolver).</summary>
        public float HeaderDefaultTargetDistance = 9f;
        public float HeaderTargetHeightOffset = 0.65f;
        public float HeaderShotPitchMinDeg = -14f;
        public float HeaderShotPitchMaxDeg = 2f;
        public float HeaderPassPitchMinDeg = -8f;
        public float HeaderPassPitchMaxDeg = 24f;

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
        public float DrivenLobElevationDeg = 14.5f;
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
        public float SprintTouchLead = 1.05f;
        /// <summary>Extra lead added at sprint for a 0-dribbling player (loose touches).</summary>
        public float SprintTouchLeadLowSkill = 0.90f;
        /// <summary>Attachment cap: a touch can never send the ball faster than player speed + this.</summary>
        public float MaxTouchSpeedOverPlayer = 3.0f;
        public float RetouchTurnDeg = 40f;
        public float MinTouchInterval = 0.12f;
        /// <summary>Touch cadence (s) and ball lead (m) while holding RB Controlled Sprint (strictly between Close and Sprint lead).</summary>
        public float ControlledSprintTouchInterval = 0.24f;
        public float ControlledSprintTouchLead = 0.56f;
        /// <summary>Touch cadence (s) and ball lead (m) while holding LB Agile Strafe Dribble.</summary>
        public float AgileStrafeTouchInterval = 0.26f;
        public float AgileStrafeTouchLead = 0.40f;

        /// <summary>First touch: smooth speed threshold &amp; ramp parameters so touch degrades monotonically from soft passes to rockets.</summary>
        public float FirstTouchBaselineSpeed = 5.0f;
        public float FirstTouchCleanSpeedMin = 6f;
        public float FirstTouchCleanSpeedRange = 12f;
        public float FirstTouchGentleSpeedSlope = 0.042f;
        public float FirstTouchErrorPerSpeed = 0.16f;
        /// <summary>Extra first-touch error when sprinting into a trap (punishes holding Sprint on reception).</summary>
        public float FirstTouchSprintError = 0.72f;
        /// <summary>Extra first-touch error per metre of ball height above ground cushion height.</summary>
        public float FirstTouchAerialErrorPerMetre = 0.48f;
        /// <summary>Extra first-touch error per m/s of downward ball velocity when trapping an aerial ball.</summary>
        public float FirstTouchDescentErrorPerMs = 0.06f;
        /// <summary>Extra first-touch error per rad/s of ball spin above 10 rad/s.</summary>
        public float FirstTouchSpinErrorPerRad = 0.008f;
        /// <summary>Extra first-touch error when trapping while turning 180 deg away from facing/incoming path.</summary>
        public float FirstTouchTurnErrorMax = 1.15f;
        /// <summary>Weight of blind-side incoming-ball penalty when receiving from behind body facing.</summary>
        public float FirstTouchIncomingAngleWeight = 0.45f;
        /// <summary>Composure-weighted pressure error addition on first touch.</summary>
        public float FirstTouchPressureError = 1.15f;
        /// <summary>Pressure multiplier on first-touch error (mitigated by player Composure).</summary>
        public float FirstTouchPressureFactor = 0.45f;
        /// <summary>Additional first-touch error when severely fatigued (low stamina).</summary>
        public float FirstTouchFatigueError = 3.10f;
        /// <summary>Law 12 advantage play-on window after a foul when the fouled side retains attacking momentum (s).</summary>
        public float AdvantageWindowSeconds = 3.0f;
        /// <summary>Attacking-third threshold (m from halfway) above which a foul can trigger Law 12 advantage.</summary>
        public float AdvantageMinAttackCoord = -6f;
        /// <summary>Max distance (m) from foul spot to carrier retaining ball for advantage to start.</summary>
        public float AdvantageMaxBallDist = 12f;
        /// <summary>Forward progress (m) gained during advantage window that confirms advantage realized.</summary>
        public float AdvantageRealizedGainMetres = 6f;
        /// <summary>Min forward progress (m) at window expiry to confirm advantage rather than pulling play back.</summary>
        public float AdvantageExpiryGainMetres = 1f;
        /// <summary>Flat reach (m) within which two opponents contest an aerial ball (height >= HeaderMinHeight).</summary>
        public float AerialDuelReach = 1.55f;
        /// <summary>Logistic slope and jump-reach weights for contested aerial duels.</summary>
        public float AerialDuelLogisticSlope = 2.8f;
        public float AerialReachWeight = 0.26f;
        public float AerialJumpBaseMetres = 0.42f;
        public float AerialJumpSkillRangeMetres = 0.40f;
        public float AerialRunupBonusPerMs = 0.025f;
        public float AerialHeadingWeight = 0.30f;
        public float AerialStrengthWeight = 0.20f;
        public float AerialBalanceWeight = 0.14f;
        public float AerialTimingWeight = 0.22f;
        /// <summary>Shielding leverage multipliers when body is between tackler and ball vs ball-side.</summary>
        public float ShieldLeverageMax = 1.38f;
        public float ShieldLeverageMin = 0.45f;
        /// <summary>Shoulder-barge lateral impulse transfer fraction on carrier contacts and logistic balance slope.</summary>
        public float CarrierLateralBargeFactor = 0.28f;
        public float KnockBodyLogisticSlope = 2.4f;

        /// <summary>
        /// First touch on a ball above the grass (chest, thigh, a bouncing ball): it is cushioned down from where it was
        /// met rather than snapped to the turf. Downward speed (m/s) of a clean cushion.
        /// </summary>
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
        /// <summary>Config-driven first-touch heavy-knock &amp; weak-foot parameters (14 m/s sprint trap -> ~1.5 m separation).</summary>
        public float FirstTouchSprintClosingScale = 3.25f;
        public float FirstTouchSpeedTermMax = 3.75f;
        public float FirstTouchHeavyBase = 0.62f;
        public float FirstTouchSprintStickKnock = 1.95f;
        public float FirstTouchSprintIdleKnock = 2.05f;
        public float FirstTouchWeakFootError = 0.35f;

        // ---- Tackles. ----
        public float StandingTackleRange = 2.75f;
        public float SlideTackleRange = 1.85f;
        public float SlideSpeed = 6.8f;
        public float SlideDuration = 0.5f;
        public float SlideGroundTime = 0.9f;
        public float TackleMissStagger = 0.70f;
        public float TackledStagger = 0.35f;
        public float TackleSkillScale = 14f;
        public float TackleStandingBaseLogit = 2.34f;
        public float JockeyTackleBonus = 0.98f;
        public float ShieldTackleMalus = 1.55f;
        public float FoulBaseStanding = 0.64f;
        public float FoulBaseSlide = 0.38f;
        public float FoulFromBehind = 0.90f;
        public float FoulOnMissedBall = 0.72f;
        public float TackleFrontWonFoulScale = 0.16f;
        public float TackleFrontSlideWonFoulScale = 0.24f;
        public float TackleFrontSlideMissFoulScale = 0.65f;
        public float TackleBehindStandFoulMul = 0.52f;
        public float TackleSideWonFoulScale = 0.44f;
        public float TackleWonFoulScale = 0.62f;
        public float TackleSideFoulMul = 1.15f;
        /// <summary>Base scale for strength- &amp; leverage-weighted contact fouls against a shielding carrier.</summary>
        public float ShieldContactFoulScale = 0.15f;
        public float YellowFromBehindSlide = 0.90f;
        public float YellowFromBehindStanding = 0.66f;
        public float YellowRecklessSlide = 0.44f;
        public float YellowSpaChance = 0.82f;
        /// <summary>Config-driven Law 12 card severity &amp; second-yellow dismissal thresholds.</summary>
        public float CardSeverityImpactRef = 5.5f;
        public float CardSeverityMin = 0.55f;
        public float CardSeverityMax = 1.45f;
        public float RedRecklessImpactSpeed = 7.2f;
        public float RedRecklessChance = 0.08f;
        public float YellowSpaMinAttackCoord = 12.0f;
        public float YellowSpaMinVictimSpeed = 3.5f;
        public float SecondYellowFromBehindSpeed = 5.0f;
        public float SecondYellowMarginalSpareChance = 0.92f;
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
        /// <summary>Explosive lateral leg push-off dive acceleration (m/s^2, Ibrahim et al. 2019: ~13-21 m/s^2) and pre-dive lateral shuffle speed (m/s).</summary>
        public float GkDiveAccelerationBase = 16.0f;
        public float GkDiveAccelerationSkillRange = 5.0f;
        public float GkPreDiveShuffleSpeedBase = 2.6f;
        public float GkPreDiveShuffleSpeedSkillRange = 1.0f;
        public float GkDivePhaseDuration = 0.48f;
        public float GkMaxPreDiveShuffleDist = 1.35f;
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
        /// <summary>Reach-timing margin weights (reflexes bonus, standing bonus, beat threshold — no double speed penalty).</summary>
        public float GkReachReflexBonus = 0.16f;
        public float GkReachSpeedPenaltyStart = 20.0f;
        public float GkReachSpeedPenaltySlope = 0.0f;
        public float GkReachStandingBonus = 0.22f;
        public float GkReachMinMargin = 0.12f;
        /// <summary>Maximum ball speed (m/s) a 99-Handling keeper can cleanly catch inside standing reach, plus central chest-backed catch bonus.</summary>
        public float GkHandlingCatchSpeedMax = 26.5f;
        public float GkCentralCatchHalfWidth = 0.52f;
        public float GkCentralCatchSpeedBonus = 2.2f;
        public float GkCentralCatchMinHeight = 0.70f;
        public float GkCentralCatchMaxHeight = 1.75f;
        public float GkGripHandlingBase = 0.58f;
        public float GkGripHandlingSkill = 0.42f;
        public float GkGripStretchDrop = 0.32f;
        public float GkCatchMaxStretch = 0.80f;
        /// <summary>Stretch ratio (0..1) above which contact occurs on the fingertips rather than the full palm.</summary>
        public float GkFingertipStretchThreshold = 0.72f;
        /// <summary>Small stochastic skill noise (+/- fraction) on reach/grip evaluation so GK reach maps stay physically monotonic.</summary>
        public float GkSaveSkillNoise = 0.05f;
        /// <summary>Config-driven HeadingAtGoal detection thresholds (including Magnus curl lookahead).</summary>
        public float HeadingAtGoalMinSpeedZ = 3.0f;
        public float HeadingAtGoalMinMass = 0.05f;
        public float HeadingAtGoalMaxMagnusTime = 1.5f;
        public float HeadingAtGoalPostMargin = 0.45f;
        /// <summary>Config-driven Timed Finishing launch vertical discipline (ball-side physics only; GK reads ball velocity &amp; position).</summary>
        public float TimedGreenYScale = 0.88f;
        public float TimedYellowYScale = 0.96f;
        /// <summary>Law 12 maximum time (s) a keeper may hold the ball in hands before forced release (prevents deadlocks).</summary>
        public float GkMaxHoldSeconds = 6.5f;
        public float GkReleaseProtectRadius = 2f;
        public float GkReleaseProtectSeconds = 0.25f;

        // ---- Bodies (ball-vs-player deflection and player-player separation). ----
        public float PlayerBodyRadius = 0.3f;
        public float PlayerSeparationRadius = 0.38f;
        public float PlayerHeadHeight = 1.9f;
        public float BodyRestitution = 0.35f;
        public float BodyDeflectionSpinTransfer = 0.6f;

        /// <summary>Knuckle shot (<see cref="KickStyle.Knuckle"/>): pace bonus over a plain shot (residual spin derived from forward r_c x J_t / I).</summary>
        public float KnuckleShotSpeedFactor = 1.05f;

        // ---- Skill moves. ----
        public bool SkillMovesEnabled = true;
        public float SkillCooldown = 0.5f;
        public float SkillStartReach = 1.3f;
        public float SkillBiteRadius = 4.0f;
        /// <summary>Bite logit at full fake strength for an even matchup, and how much skill vs reading moves it.</summary>
        public float SkillBiteBase = -2.22f;
        public float SkillBiteFakeScale = 0.58f;
        public float SkillBiteStarBonus = 0.28f;
        public float SkillBiteTimingScale = 2.15f;
        public float SkillBiteCommitmentScale = 0.42f;
        public float SkillBiteLungeBonus = 0.55f;
        public float SkillBiteSkillScale = 26f;
        /// <summary>Bite logit shift for a jockeying defender (he is set and side-on, harder to sell).</summary>
        public float SkillBiteJockeyMalus = 1.55f;
        /// <summary>How long a bitten defender stays wrong-footed (s), and his lunge toward the fake (m/s).</summary>
        public float WrongFootSeconds = 0.42f;
        public float WrongFootLunge = 1.05f;
        /// <summary>Turn rate and acceleration multiplier while wrong-footed or off balance.</summary>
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
        /// <summary>Speed change (m/s) a 0-balance / 99-balance player absorbs before stumbling.</summary>
        public float StumbleDeltaVMin = 1.72f;
        public float StumbleDeltaVRange = 2.20f;
        /// <summary>Speed change (m/s) above the stumble limit at which a player goes down instead.</summary>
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
