using System;

namespace OpenFifa.Core
{
    /// <summary>
    /// Off-ball tempo: how fast players move when they are not pressing, chasing or running in behind. Real outfield
    /// players average about 2 m/s over a match and walk or stand 40-50 % of the time; sprints are for pressing triggers,
    /// chases, runs in behind and recovery. The sim's plain "jog" is 62 % of a player's top speed (4-6 m/s), so without a
    /// limit every 4 m shape correction became a run. These limits (m/s, applied by the adapter on non-sprint moves):
    /// <list type="bullet">
    /// <item>shape holders walk small corrections and jog larger ones (<see cref="ShapeSpeed"/>), slower far from the
    /// ball, quicker when defending near our goal or in a transition; a long shift only becomes a sprint when it is
    /// urgent (out of possession, ball in our half, spot more than <see cref="UrgentShiftDistance"/> m away);</item>
    /// <item>an attack in progress pushes on (<see cref="AttackUrgency"/>); supporting players jog (<see cref="SupportSpeed"/>),
    /// cover-shadow players jog with the lane;</item>
    /// <item>the limit never drops below the spot's own speed plus a margin, so nobody falls behind a sliding block.</item>
    /// </list>
    /// Scaled by difficulty (<see cref="DifficultyFactor"/>: a stronger side shifts quicker). Pure, deterministic, allocation-free.
    /// </summary>
    public static class TeamAITempo
    {
        public const float WalkSpeed = 0.85f;
        /// <summary>A brisk walk (m/s), reached <see cref="BriskWalkDistance"/> m from the spot.</summary>
        public const float BriskWalk = 1.40f;
        public const float BriskWalkDistance = 7f;
        public const float EasyJog = 2.05f;
        public const float Jog = 2.75f;
        /// <summary>Distance (m) at which a holder reaches an easy jog.</summary>
        public const float WalkToJogDistance = 13f;
        /// <summary>A shape spot this far away (m) is a real shift: full jog.</summary>
        public const float ShiftDistance = 23f;
        public const float UrgentShiftDistance = 24f;
        /// <summary>Margin (m/s) over a moving spot's own speed, so a holder keeps up with the block.</summary>
        public const float TrackMargin = 0.25f;
        public const float SupportSprintDistance = 38f;
        public const float MaxShadowSpeed = 4.0f;
        /// <summary>Tempo multiplier for an attack in progress (Progression, FinalThird).</summary>
        public const float AttackUrgency = 1.06f;

        /// <summary>
        /// Difficulty factor on all limits and on the block's slide speed: 0.8 (theta 0) to 1.2 (theta 1). A weak side
        /// shifts late and leaves space; a strong one is always in shape.
        /// </summary>
        public static float DifficultyFactor(float theta) => 0.72f + 0.48f * TeamAIMath.Clamp01(theta);

        /// <summary>Speed limit for a shape holder going to <paramref name="target"/>; may set or clear the sprint flag.</summary>
        public static float ShapeSpeed(TeamAIWorld world, int team, in TeamAIPlayer p, SimVec3 target, SimVec3 targetVelocity,
            TeamAIPhase phase, float theta, bool deadBall, ref bool sprint)
        {
            float d = TeamAIMath.FlatDistance(p.Position, target);
            var ball = TeamAIMath.Flat(world.Ball.Position);
            float ballDist = TeamAIMath.FlatDistance(p.Position, ball);
            int sign = world.AttackSign(team);
            float ballDepth = TeamAIMath.Depth(ball.Z, sign, world.Pitch);
            bool inPossession = TeamAIFormationShape.InPossession(phase);

            float v;
            if (d <= 2.4f) v = WalkSpeed;
            else if (d < BriskWalkDistance) v = WalkSpeed + (BriskWalk - WalkSpeed) * (d - 2.4f) / (BriskWalkDistance - 2.4f);
            else if (d < WalkToJogDistance) v = BriskWalk + (EasyJog - BriskWalk) * (d - BriskWalkDistance) / (WalkToJogDistance - BriskWalkDistance);
            else if (d < ShiftDistance) v = EasyJog + (Jog - EasyJog) * (d - WalkToJogDistance) / (ShiftDistance - WalkToJogDistance);
            else v = Jog;

            // Urgency: defending with the ball in our half, or a transition, moves quicker; distant play rests in shape
            // organically (no role-hardcoded speed hacks: distance differences emerge naturally from work done!).
            bool transition = phase == TeamAIPhase.Recovery || phase == TeamAIPhase.CounterPress;
            if (!inPossession && (ballDepth < 0.45f || transition)) v *= 1.15f;
            bool attacking = phase == TeamAIPhase.Progression || phase == TeamAIPhase.FinalThird;
            if (attacking && ballDist < 32f) v *= AttackUrgency;
            if (ballDist > 28f && !transition && d < 8f) v = Math.Min(v, WalkSpeed);
            else if (ballDist > 34f && !transition) v = Math.Min(v, BriskWalk);
            if (deadBall && d <= ShiftDistance) v = Math.Min(v, EasyJog);
            v *= DifficultyFactor(theta);

            // Never fall behind a moving spot; when already near target with distant play, avoid chasing micro-drift.
            float maxTrack = ballDist > 24f ? EasyJog : (transition ? 3.8f : 3.4f);
            float spotTrackSpeed = (ballDist > 24f && d < 4.5f && !transition)
                ? 0f
                : Math.Min(targetVelocity.Magnitude + TrackMargin, maxTrack);
            if (v < spotTrackSpeed) v = spotTrackSpeed;

            // Sprint only for an urgent long shift.
            sprint = sprint && !deadBall && !inPossession && d > UrgentShiftDistance && ballDepth < 0.5f;
            return v;
        }

        /// <summary>Supporters jog: 2.85 m/s plus 0.10 m/s per metre to the spot, up to 4.40 m/s, times the difficulty factor.</summary>
        public static float SupportSpeed(float distance, float theta) =>
            TeamAIMath.Clamp(2.85f + 0.10f * distance, 2.85f, 4.40f) * DifficultyFactor(theta);

        /// <summary>Cover-shadow players jog with the lane they cut: its speed plus a margin, at least an easy jog.</summary>
        public static float CoverSpeed(float distance, float laneSpeed, float theta) =>
            Math.Max(EasyJog + 0.08f * distance, Math.Min(laneSpeed + TrackMargin, MaxShadowSpeed)) * DifficultyFactor(theta);
    }
}
