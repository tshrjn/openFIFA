namespace OpenFifa.Core
{
    /// <summary>
    /// Config-driven broadcast camera smoother, cut-detection, yaw-aware rail containment,
    /// aerial pitch tracking, and dynamic FOV widening tunables (zero inline literals in the integrator).
    /// </summary>
    public sealed class BroadcastFramingConfig
    {
        public static readonly BroadcastFramingConfig Default = new BroadcastFramingConfig();

        /// <summary>Squared ball displacement (m^2) treated as a broadcast camera-cut teleport (e.g. kickoff reset).</summary>
        public float TeleportBallDistSq = 144f;
        /// <summary>Target rail/depth jump thresholds (m) treated as a broadcast camera cut.</summary>
        public float CutTargetDeltaZ = 22f;
        public float CutTargetDeltaX = 18f;
        /// <summary>Maximum number of dt-invariant integration substeps per Step call.</summary>
        public int MaxSubsteps = 32;

        /// <summary>Viewport safe margins (NDC) where predictive containment smoothly engages inside the capped integrator.</summary>
        public float SafeMinX = 0.22f;
        public float SafeMaxX = 0.78f;
        public float SafeMinY = 0.18f;
        public float SafeMaxY = 0.82f;
        /// <summary>Excess NDC scale over which containment urgency ramps smoothly from 0 to 1.</summary>
        public float ExcessRampSpan = 0.12f;

        /// <summary>Base critically-damped integrator speed &amp; acceleration caps (hoisted from static constants).</summary>
        public float DefaultSmoothTime = 0.22f;
        public float BaseMaxPosSpeedMetresPerSecond = 25.5f;
        public float MaxTotalLinearSpeedMetresPerSecond = 27.8f;
        public float BaseMaxPosAccelMetresPerSecond2 = 55f;
        public float BaseMaxYawDegreesPerSecond = 34f;
        public float BaseMaxYawAccelDegreesPerSecond2 = 90f;
        public float BaseMaxPitchDegreesPerSecond = 26f;
        public float BaseMaxPitchAccelDegreesPerSecond2 = 68f;
        public float BrakingAccelMultiplier = 1.35f;
        public float StopSettleAccelMultiplier = 1.50f;
        /// <summary>Travel-direction look-ahead time (s) applied smoothly to ball Z velocity on fast cross-field switches.</summary>
        public float SwitchLookAheadSeconds = 0.50f;
        public float SwitchLookAheadMaxMetres = 18.0f;
        /// <summary>Proactive switch zoom-out &amp; pre-yaw thresholds so 95 m cross-field switches stay strictly inside 0.85 NDC.</summary>
        public float SwitchPreZoomVelThreshold = 16.0f;
        public float SwitchPreZoomVelSpan = 22.0f;
        public float SwitchPreZoomExtraFovDeg = 12.5f;
        public float SwitchPreZoomExtraDollyX = 7.2f;
        public float SwitchPreYawMaxWeight = 0.65f;

        /// <summary>Capped-integrator response scaling under high containment urgency (strictly inside SmoothDampCapped).</summary>
        public float PosSmoothTightenScale = 9.5f;
        public float YawSmoothTightenScale = 3.2f;
        public float PitchSmoothTightenScale = 9.0f;
        public float PosSpeedUrgencyBoost = 0.08f;
        public float PosAccelUrgencyBoost = 5.5f;
        public float PitchSpeedUrgencyBoost = 1.2f;
        public float PitchAccelUrgencyBoost = 2.2f;

        /// <summary>Horizontal yaw-aware rail tracking trigger and blend bounds.</summary>
        public float RailEngageMinX = 0.20f;
        public float RailEngageMaxX = 0.80f;
        public float RailPullThreshold = 0.01f;
        public float RailPullSpan = 0.08f;
        public float RailPullMaxWeight = 0.92f;
        public float MinSinYawAbs = 0.25f;

        /// <summary>Yaw and pitch pull weights when ball approaches viewport edges or climbs high.</summary>
        public float AimEngageMinY = 0.16f;
        public float AimEngageMaxY = 0.84f;
        public float MinFlatDistMetres = 0.5f;
        public float PitchMinFlatDistMetres = 4.0f;
        public float AimPullThreshold = 0.02f;
        public float AimPullSpan = 0.09f;
        public float YawPullMaxWeight = 0.78f;
        public float PitchPullMaxWeight = 0.96f;
        public float AerialBallHeightThreshold = 0.8f;
        public float MinGroundPitchDeg = 2.0f;
        public float MinAerialPitchDeg = -8.0f;
        public float AerialHeightFullTiltMetres = 8.0f;

        /// <summary>Smooth dynamic FOV widening and depth setback on extreme near-touchline / high-loft clearances.</summary>
        public float DynamicFovMaxExtraDeg = 15.0f;
        public float DynamicFovSmoothTime = 0.12f;
        public float DynamicFovMaxSpeedDegPerSec = 32.0f;
        public float DynamicFovMaxAccelDegPerSec2 = 160.0f;
        public float DynamicDollyMaxExtraX = 10.0f;
        public float BallAltitudePitchWeight = 0.85f;
    }
}
