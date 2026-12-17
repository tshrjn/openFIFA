using System;

namespace OpenFifa.Core
{
    /// <summary>
    /// Open-play expected goals (xG) logistic model calibrated against StatsBomb open-data shot conversion
    /// curves (~0.62 at 6 m central, ~0.31 at 11 m central open play, ~0.05 at 25 m) with rushing-keeper adjustment.
    /// </summary>
    public static class ShotQuality
    {
        /// <summary>Standard StatsBomb / Opta Premier League penalty-kick expected goals (0.77 xG).</summary>
        public const float PenaltyExpectedGoals = 0.77f;

        /// <param name="shooter">Shooter (or ball) position.</param>
        /// <param name="attackSign">+1 if the shooter attacks the +Z goal, -1 for the -Z goal.</param>
        public static float Estimate(SimVec3 shooter, int attackSign, PitchSpec pitch, float pressure, bool header,
            float keeperAdvanceFromGoalLine = 0f, bool isPenalty = false)
        {
            if (isPenalty) return PenaltyExpectedGoals;
            float goalZ = attackSign * pitch.HalfLength;
            float half = pitch.GoalWidth * 0.5f;
            float dz = SimMath.Abs(goalZ - shooter.Z);
            float dist = SimMath.Sqrt(dz * dz + shooter.X * shooter.X);
            float angle = MouthAngle(shooter.X, dz, half);
            float z = -0.62f - 0.118f * dist + 1.60f * angle;
            if (header) z -= 0.9f;
            // Rushing keeper off his line opens chip / round-the-keeper value cleanly when shooter is in range.
            if (keeperAdvanceFromGoalLine > 3.0f && dist > 6.0f && dist < 26.0f)
                z += SimMath.Clamp01((keeperAdvanceFromGoalLine - 3.0f) / 10.0f) * 1.15f;
            float xg = SimMath.Logistic(z) * (1f - 0.35f * SimMath.Clamp01(pressure));
            return SimMath.Clamp(xg, 0.005f, 0.97f);
        }

        /// <summary>Angle (radians) between the lines from the shooter to each post.</summary>
        public static float MouthAngle(float x, float depth, float halfGoal)
        {
            if (depth < 0.01f) return SimMath.Abs(x) < halfGoal ? SimMath.Pi : 0f;
            float a1 = SimMath.Atan2Deterministic(halfGoal - x, depth);
            float a2 = SimMath.Atan2Deterministic(-halfGoal - x, depth);
            return SimMath.Abs(a1 - a2);
        }
    }
}
