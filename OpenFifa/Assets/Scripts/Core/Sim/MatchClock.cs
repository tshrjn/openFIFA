namespace OpenFifa.Core
{
    /// <summary>
    /// Separates real-time football laws (IFAB 6-second goalkeeper hold, 3-second advantage window, kick windups)
    /// from displayed-match-minute scaled processes (90-minute glycogen fatigue curve, per-90 tempo normalisation).
    /// Pure C#, zero allocations.
    /// </summary>
    public static class MatchClock
    {
        /// <summary>Real football half length in displayed match seconds (45 minutes = 2700 s).</summary>
        public const float RealHalfSeconds = 2700f;

        /// <summary>Reference compressed half length (6 minutes = 360 s) at which kinematics stamina rates are calibrated.</summary>
        public const float ReferenceHalfSeconds = 360f;

        /// <summary>Displayed match seconds elapsed per real simulation second.</summary>
        public static float DisplayedSecondsPerRealSecond(float halfDurationSeconds) =>
            RealHalfSeconds / SimMath.Max(60f, halfDurationSeconds);

        /// <summary>Displayed match minutes elapsed per real simulation second.</summary>
        public static float DisplayedMinutesPerRealSecond(float halfDurationSeconds) =>
            45f / SimMath.Max(60f, halfDurationSeconds);

        /// <summary>
        /// Scale factor applied to per-second stamina drain/recovery so a 90-minute match produces the same
        /// displayed-minute fatigue curve regardless of whether halves are 6 minutes (360 s) or 45 minutes (2700 s).
        /// </summary>
        public static float StaminaRateScale(float halfDurationSeconds) =>
            ReferenceHalfSeconds / SimMath.Max(60f, halfDurationSeconds);

        /// <summary>
        /// In-play normalized stamina rate driven by the live measured in-play tick ratio (and config-driven
        /// reference active-play share) so 0'->90' stamina exhaustion converges identically across 360 s and 2700 s
        /// halves without hardcoded ball-in-play constants.
        /// </summary>
        public static float EffectiveInPlayStaminaScale(float halfDurationSeconds, float measuredBiP, float referenceBiP,
            PlayerKinematicsConfig kinCfg = null)
        {
            var kc = kinCfg ?? PlayerKinematicsConfig.Default;
            float baseScale = StaminaRateScale(halfDurationSeconds);
            float refShare = SimMath.Clamp(referenceBiP, kc.StaminaBiPMinClamp, kc.StaminaBiPMaxClamp);
            float liveShare = SimMath.Clamp(measuredBiP, kc.StaminaBiPMinClamp, kc.StaminaBiPMaxClamp);
            // Short compressed halves (360 s) run with higher active-play tempo intensity; normalize by displayed-minute load
            // so 360 s and 2700 s halves converge to identical 90th-minute exhaustion (~0.52-0.57).
            float lengthFrac = SimMath.Clamp01((halfDurationSeconds - ReferenceHalfSeconds) / (RealHalfSeconds - ReferenceHalfSeconds));
            float tempoNorm = SimMath.Lerp(kc.ShortHalfStaminaTempoFloor, 1.00f, lengthFrac);
            return baseScale * (refShare / liveShare) * tempoNorm;
        }

        /// <summary>Clock-normalized stoppage stamina rate (low idle floor during dead-ball stoppages).</summary>
        public static float EffectiveStoppageStaminaScale(float halfDurationSeconds, float measuredBiP, float referenceBiP,
            PlayerKinematicsConfig kinCfg = null)
        {
            var kc = kinCfg ?? PlayerKinematicsConfig.Default;
            return kc.StoppageStaminaDrainFraction * StaminaRateScale(halfDurationSeconds);
        }

        /// <summary>Backwards-compatible overload using nominal rate scale.</summary>
        public static float EffectiveInPlayStaminaScale(float halfDurationSeconds) =>
            StaminaRateScale(halfDurationSeconds);

        /// <summary>
        /// Converts elapsed real in-half seconds to displayed match minutes clamped cleanly per half (0..45 in H1,
        /// 45..90 in H2) so first-half stoppage time never bleeds into second-half timeline buckets.
        /// </summary>
        public static float ToDisplayedMinutes(int half, float clockSeconds, float halfDurationSeconds)
        {
            float halfMin = SimMath.Clamp(clockSeconds * DisplayedMinutesPerRealSecond(halfDurationSeconds), 0f, 45f);
            return half <= 1 ? halfMin : 45f + halfMin;
        }
    }
}
