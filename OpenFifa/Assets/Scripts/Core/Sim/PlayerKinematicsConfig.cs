namespace OpenFifa.Core
{
    /// <summary>
    /// Tuning for attribute-driven player movement. APPROXIMATIONS chosen for game feel: elite sprinters in
    /// football top out near 9.5-10 m/s; the numbers below map 1-99 ratings into that range.
    /// </summary>
    public sealed class PlayerKinematicsConfig
    {
        /// <summary>Sprint top speed = SprintSpeedMin + SprintSpeedRange * pace.</summary>
        public float SprintSpeedMin = 6.6f;
        public float SprintSpeedRange = 3.1f;

        /// <summary>Jog (no sprint) top speed as a fraction of sprint speed.</summary>
        public float JogFraction = 0.62f;

        /// <summary>Top speed fraction while dribbling: close control, agile strafe, controlled sprint and full sprint-dribble.</summary>
        public float DribbleJogFraction = 0.55f;
        public float AgileStrafeFraction = 0.62f;
        public float DribbleControlledSprintFraction = 0.78f;
        public float DribbleSprintFraction = 0.90f;

        /// <summary>Speed caps for jockeying, sprint-jockey fraction of sprint speed, and shielding.</summary>
        public float JockeySpeed = 3.6f;
        public float SprintJockeyFraction = 0.78f;
        public float ShieldSpeed = 2.6f;

        /// <summary>Peak forward acceleration = AccelMin + AccelRange * acceleration (m/s^2).</summary>
        public float AccelMin = 3.2f;
        public float AccelRange = 4.2f;

        /// <summary>Braking = DecelMin + DecelRange * agility (m/s^2).</summary>
        public float DecelMin = 6.0f;
        public float DecelRange = 4.0f;

        /// <summary>Turn rate at standstill = TurnRateMin + TurnRateRange * agility (rad/s); falls with speed.</summary>
        public float TurnRateMin = 4.6f;
        public float TurnRateRange = 2.5f;

        /// <summary>Speed (m/s) at which turn rate is halved.</summary>
        public float TurnRateHalfSpeed = 3.6f;

        /// <summary>
        /// Max sideways (centripetal) acceleration at low speed = LateralAccelMin + LateralAccelRange * agility (m/s^2).
        /// Falls smoothly with speed via <see cref="LateralAccelHighSpeedScale"/> so sprinting players must plant and brake to cut sharply.
        /// </summary>
        public float LateralAccelMin = 7.4f;
        public float LateralAccelRange = 4.8f;

        /// <summary>Fraction of low-speed lateral acceleration available at <see cref="LateralAccelDecaySpeed"/> m/s.</summary>
        public float LateralAccelHighSpeedScale = 0.58f;
        public float LateralAccelDecaySpeed = 9.0f;

        /// <summary>Sharp change-of-direction (COD) brake-plant parameters: cuts >= angle at speed > threshold shed pace cleanly.</summary>
        public float SharpCutMinAngleRad = 1.309f; // 75 deg
        public float SharpCutMinSpeed = 5.6f;
        public float SharpCutSpeedKeepMin = 0.52f;
        public float SharpCutSpeedKeepRange = 0.14f;
        public float SharpCutBrakeMultiplier = 1.15f;
        /// <summary>C1 smoothstep onset edges (rad) &amp; speed-blend/drop parameters for analog 360-deg COD &amp; 180-deg plant-and-turn.</summary>
        public float CodCutOnsetStartRad = 0.26f;
        public float CodCutOnsetEndRad = 0.60f;
        public float CodPlantStartRad = 2.356f;
        public float CodPlantEndRad = 2.88f;
        public float CodPlantBrakeStart = 0.80f;
        public float CodPlantBrakeEnd = 0.95f;
        public float CodPlantArcRadPerSec = 0.08f;
        public float CodStandstillPivotBoost = 4.2f;
        public float CodAlignStartRad = 0.45f;
        public float CodAlignEndRad = 0.75f;
        public float CodLowSpeedBlendStart = 0.80f;
        public float CodLowSpeedBlendEnd = 1.60f;
        public float CodLowSpeedTurnBoost = 0.15f;
        public float CodLowSpeedTurnBoostRange = 1.50f;
        public float CodNearRestHigh = 0.70f;
        public float CodNearRestLow = 0.22f;
        public float CodDropBase = 0.72f;
        public float CodDropSpeedScale = 0.11f;
        public float CodDropSpeedMin = 2.50f;
        public float CodDropSpeedRange = 6.50f;
        public float CodDropAgilityBase = 1.12f;
        public float CodDropAgilityScale = 0.22f;
        public float CodDropExponent = 1.38f;
        public float CodReleaseHighRad = 1.20f;
        public float CodReleaseLowRad = 0.25f;
        public float CodBrakeRampLowFactor = 0.85f;
        public float CodBrakeRampHighFactor = 1.15f;
        public float CodFloorDecayHighRad = 0.65f;
        public float CodFloorDecayLowRad = 0.20f;
        public float StrafeTurnRateMultiplier = 2.5f;
        public float FacingTurnRateMultiplier = 1.5f;
        public float CodKeepMin = 0.05f;
        public float CodKeepMax = 0.96f;
        /// <summary>C1 continuous 180-deg plant-and-turn floor keep fraction (config-driven, zero plant-zone discontinuity).</summary>
        public float CodPlantExitKeepMin = 0.095f;
        public float CodPlantExitKeepRange = 0.04f;
        /// <summary>Plant-and-push apex exit speed fraction on 180-deg reversals (scaled by Agility+Balance, Dos'Santos 6-14%).</summary>
        public float PlantExitSpeedFraction = 0.105f;
        public float PlantAgilityScaleBase = 0.75f;
        public float PlantAgilityScaleRange = 0.50f;
        public float CodBioDecelBase = 0.90f;
        public float CodBioDecelAgilityScale = 0.16f;
        /// <summary>Biomechanical cap on peak sprint braking deceleration (m/s^2).</summary>
        public float CodMaxBrakeAccel = 8.0f;

        /// <summary>Stamina drain per second at full sprint (at 360 s reference half; clock-normalized via MatchClock).</summary>
        public float SprintDrainPerSecond = 0.0086f;

        /// <summary>Aerobic stamina drain per second during sustained running above <see cref="HighRunSpeedThreshold"/> (box-to-box midfield workload).</summary>
        public float HighRunDrainPerSecond = 0.0030f;
        public float HighRunSpeedThreshold = 3.8f;

        /// <summary>Gentle aerobic glycogen drain during sustained jogging/walking locomotion above threshold.</summary>
        public float AerobicDrainPerSecond = 0.00062f;
        public float AerobicSpeedThreshold = 2.0f;

        /// <summary>Mild transient stamina recovery when standing/slow-walking below <see cref="RecoverySpeedThreshold"/>.</summary>
        public float RecoveryPerSecond = 0.00080f;
        public float RecoverySpeedThreshold = 1.80f;
        public float StandRecoverySpeedThreshold = 0.45f;
        public float StandRecoveryMultiplier = 1.25f;

        /// <summary>Stamina cost of a full-stretch goalkeeper dive save (mild fatigue over 90 minutes) and shuffling drain.</summary>
        public float GkDiveStaminaCost = 0.015f;
        public float GkShuffleSpeedThreshold = 0.35f;
        public float GkShuffleDrainPerSecond = 0.00018f;

        /// <summary>Config-driven stamina shaping, fatigue error knee, agility weights, and AcceleRATE curve endpoints.</summary>
        public float StaminaSqrtWeight = 0.35f;
        public float FatigueErrorKnee = 0.72f;
        public float FatigueErrorLinearWeight = 0.50f;
        public float StaminaAccelFloor = 0.66f;
        public float AgilityLateralWeight = 0.75f;
        public float AgilityCodWeight = 0.60f;
        public float StaminaResistBase = 1.45f;
        public float StaminaResistRange = 0.65f;
        public float GlycogenLoadScale = 0.68f;
        public float GlycogenKnee = 0.75f;

        /// <summary>Config-driven 7-tier AcceleRATE curve endpoints (start burst a0 -> high-speed pull a1).</summary>
        public float AccelExplosiveStart = 1.40f, AccelExplosiveEnd = 0.40f;
        public float AccelMostlyExplosiveStart = 1.26f, AccelMostlyExplosiveEnd = 0.43f;
        public float AccelControlledExplosiveStart = 1.13f, AccelControlledExplosiveEnd = 0.47f;
        public float AccelControlledStart = 1.00f, AccelControlledEnd = 0.50f;
        public float AccelControlledLengthyStart = 0.92f, AccelControlledLengthyEnd = 0.57f;
        public float AccelMostlyLengthyStart = 0.85f, AccelMostlyLengthyEnd = 0.64f;
        public float AccelLengthyStart = 0.78f, AccelLengthyEnd = 0.70f;

        /// <summary>At zero stamina, peak top speed is multiplied by this (delivers authentic ~5.5-7.5% late-90' sprint softening).</summary>
        public float ExhaustedFactor = 0.66f;

        /// <summary>Clock-normalized stamina scaling config (hoisted from MatchClock so zero inline literals remain).</summary>
        public float ShortHalfStaminaTempoFloor = 0.72f;
        /// <summary>Broadcast short-half outfield pace multiplier (1.00x at 2700s and in non-broadcast configs; 1.14x at 360s for brisk EA FC broadcast cadence).</summary>
        public float ShortHalfBroadcastPaceScale = 1.14f;
        public float StoppageStaminaDrainFraction = 0.15f;
        public float StaminaBiPMinClamp = 0.45f;
        public float StaminaBiPMaxClamp = 0.95f;

        public static readonly PlayerKinematicsConfig Default = new PlayerKinematicsConfig();

        public PlayerKinematicsConfig Clone() => (PlayerKinematicsConfig)MemberwiseClone();
    }
}
