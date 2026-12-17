namespace OpenFifa.Core
{
    /// <summary>
    /// Pure engine-free diagonal-system match-official positioning solver (zero UnityEngine references, zero-alloc).
    /// Keeps the center referee off shot lanes and strictly outside both six-yard goal areas while aligning both
    /// assistant referees with the second-last defender / ball offside line.
    /// </summary>
    public static class RefereePositioning
    {
        public static readonly RefereePositioningConfig DefaultConfig = new RefereePositioningConfig();

        public static void ComputeTargets(
            in MatchSimState state,
            in PitchSpec pitch,
            out SimVec3 refereeTarget,
            out SimVec3 farAssistantTarget,
            out SimVec3 nearAssistantTarget,
            RefereePositioningConfig config = null)
        {
            var cfg = config ?? DefaultConfig;
            SimVec3 ball = state.Ball.Position.Flat;

            float maxArZ = pitch.HalfLength - cfg.AssistantGoalLineInsetMetres;
            float farArZ = SimMath.Clamp(ball.Z, 0f, maxArZ);
            float nearArZ = SimMath.Clamp(ball.Z, -maxArZ, 0f);
            for (int id = 0; id < MatchSimState.PlayerCount; id++)
            {
                if (state.Players[id].SentOff) continue;
                float pz = state.Players[id].Position.Z;
                if (id < MatchSetup.PlayersPerTeam && pz > 0f && pz < farArZ + cfg.AssistantOffsideSearchMarginMetres)
                    farArZ = SimMath.Max(farArZ, SimMath.Min(pz, maxArZ));
                else if (id >= MatchSetup.PlayersPerTeam && pz < 0f && pz > nearArZ - cfg.AssistantOffsideSearchMarginMetres)
                    nearArZ = SimMath.Min(nearArZ, SimMath.Max(pz, -maxArZ));
            }

            float refZSign = ball.Z >= 0f ? -1f : 1f;
            float refXSign = ball.X >= 0f ? -1f : 1f;
            float maxRefX = pitch.HalfWidth - cfg.TouchlineInsetMetres;
            float maxRefZ = pitch.HalfLength - cfg.GoalLineClearanceMetres;
            SimVec3 rt = new SimVec3(
                SimMath.Clamp(ball.X + refXSign * cfg.LateralOffsetMetres, -maxRefX, maxRefX),
                0f,
                SimMath.Clamp(ball.Z + refZSign * cfg.LongitudinalOffsetMetres, -maxRefZ, maxRefZ));

            SimVec3 toRef = rt - ball;
            bool isTouchlineRestart = state.Phase == SimMatchPhase.AwaitingRestart
                && (state.PendingRestart == RestartType.ThrowIn
                    || state.PendingRestart == RestartType.Corner
                    || state.PendingRestart == RestartType.DirectFreeKick
                    || state.PendingRestart == RestartType.IndirectFreeKick);
            float minClear = isTouchlineRestart
                ? SimMath.Max(cfg.MinBallClearanceMetres, cfg.RestartRefereeClearanceMetres)
                : cfg.MinBallClearanceMetres;
            float minClearSq = minClear * minClear;
            if (toRef.SqrMagnitude < minClearSq)
            {
                SimVec3 pushDir = toRef.SqrMagnitude > 0.01f
                    ? toRef.Normalized
                    : new SimVec3(refXSign * 0.7071f, 0f, refZSign * 0.7071f);
                rt = ball + pushDir * minClear;
            }
            // Keep center referee strictly outside both penalty areas on goal kicks.
            if (state.Phase == SimMatchPhase.AwaitingRestart && state.PendingRestart == RestartType.GoalKick)
            {
                float maxGkRefZ = pitch.HalfLength - pitch.PenaltyAreaDepth - cfg.GoalKickBoxClearanceMetres;
                rt = new SimVec3(rt.X, 0f, SimMath.Clamp(rt.Z, -maxGkRefZ, maxGkRefZ));
            }
            refereeTarget = new SimVec3(
                SimMath.Clamp(rt.X, -maxRefX, maxRefX),
                0f,
                SimMath.Clamp(rt.Z, -maxRefZ, maxRefZ));

            // IFAB throw-in run-up clearance: offset same-side assistant referee longitudinally along Z so the
            // linesman never stands inside the throw-in taker's indicator ring or overlaps his shoulder.
            if (state.Phase == SimMatchPhase.AwaitingRestart && state.PendingRestart == RestartType.ThrowIn)
            {
                float spotZ = state.RestartSpot.Z;
                float clearZ = cfg.ThrowInAssistantClearanceMetres;
                if (state.RestartSpot.X >= 0f)
                {
                    if (SimMath.Abs(nearArZ - spotZ) < clearZ)
                    {
                        float shiftDir = spotZ <= -maxArZ + clearZ ? 1f : -1f;
                        nearArZ = SimMath.Clamp(spotZ + shiftDir * clearZ, -maxArZ, 0f);
                        if (SimMath.Abs(nearArZ - spotZ) < clearZ)
                            nearArZ = SimMath.Clamp(spotZ - shiftDir * clearZ, -maxArZ, maxArZ);
                    }
                }
                else
                {
                    if (SimMath.Abs(farArZ - spotZ) < clearZ)
                    {
                        float shiftDir = spotZ >= maxArZ - clearZ ? -1f : 1f;
                        farArZ = SimMath.Clamp(spotZ + shiftDir * clearZ, 0f, maxArZ);
                        if (SimMath.Abs(farArZ - spotZ) < clearZ)
                            farArZ = SimMath.Clamp(spotZ - shiftDir * clearZ, -maxArZ, maxArZ);
                    }
                }
            }
            farAssistantTarget = new SimVec3(-(pitch.HalfWidth + cfg.AssistantTouchlineOffsetMetres), 0f, farArZ);
            nearAssistantTarget = new SimVec3(pitch.HalfWidth + cfg.AssistantTouchlineOffsetMetres, 0f, nearArZ);
        }
    }
}
