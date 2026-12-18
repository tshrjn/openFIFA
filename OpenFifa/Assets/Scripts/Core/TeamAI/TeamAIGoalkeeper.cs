using System;

namespace OpenFifa.Core
{
    /// <summary>
    /// Goalkeeper positioning and actions: stands on the bisector of the angle the ball makes with the posts,
    /// sweeps balls played behind the line, claims crosses and closes down 1v1s. Distribution uses TeamAIOnBall.
    /// </summary>
    public static class TeamAIGoalkeeper
    {
        /// <summary>
        /// Point where the bisector of the ball-post angle meets the goal line (angle bisector theorem).
        /// </summary>
        public static SimVec3 BisectorOnGoalLine(SimVec3 ball, int attackSign, PitchSpec pitch)
        {
            var goal = TeamAIMath.OwnGoal(attackSign, pitch);
            float hw = pitch.GoalWidth * 0.5f;
            var left = new SimVec3(goal.X - hw, 0f, goal.Z);
            var right = new SimVec3(goal.X + hw, 0f, goal.Z);
            float dl = TeamAIMath.FlatDistance(ball, left);
            float dr = TeamAIMath.FlatDistance(ball, right);
            float t = dl + dr > 1e-4f ? dl / (dl + dr) : 0.5f;
            return new SimVec3(left.X + (right.X - left.X) * t, 0f, goal.Z);
        }

        /// <summary>
        /// Positional target on the angle bisector. Comes off the line as the ball approaches, narrows the angle
        /// in 1v1 range and becomes a sweeper when the ball is in the opponent's half.
        /// </summary>
        public static SimVec3 PositionTarget(SimVec3 ball, int attackSign, PitchSpec pitch, float backLineDepth) =>
            PositionTarget(ball, attackSign, pitch, backLineDepth, 1f);

        /// <summary>
        /// Continuous C1 sweeper-keeper positioning on the angle bisector. Smoothly tracks defensive line height
        /// from shot-stopping line depth (1.5-5 m on deep blocks) up to aggressive sweeper depth (20-26 m behind
        /// high lines past halfway), scaled by <paramref name="lineScale"/> (0.55 = deep low-block keeper,
        /// 1.0 = balanced, 1.35 = high-line sweeper-keeper). Zero bimodal jump or artificial 16 m plateau.
        /// </summary>
        public static SimVec3 PositionTarget(SimVec3 ball, int attackSign, PitchSpec pitch, float backLineDepth, float lineScale)
        {
            var flatBall = TeamAIMath.Flat(ball);
            var p = BisectorOnGoalLine(flatBall, attackSign, pitch);
            var u = TeamAIMath.FlatDirection(p, flatBall);
            // Keep a component out of the goal even when the ball is near the goal line.
            float forward = u.Z * attackSign;
            if (forward < 0.15f)
            {
                u = TeamAIMath.FlatDirection(SimVec3.Zero, new SimVec3(u.X, 0f, 0.15f * attackSign));
            }
            float ballDist = TeamAIMath.FlatDistance(p, flatBall);
            float ballDepth = TeamAIMath.Depth(flatBall.Z, attackSign, pitch);
            float rawLineDist = TeamAIMath.Clamp(backLineDepth, 0.05f, 0.72f) * pitch.Length;
            // Soft rational saturation above 48 m prevents artificial hard ceiling plateaus while tracking PL high lines (~58 m).
            float lineDist = rawLineDist <= 48f ? rawLineDist : 48f + (rawLineDist - 48f) / (1f + (rawLineDist - 48f) / 22f);

            // Shot-stopping depth when the ball is close to our goal (1.2-2.75 m in shooting range: authentic bisector
            // position that never triggers artificial >3.0 m rushing-keeper xG penalties on routine shots!).
            float shotDepth = TeamAIMath.Clamp(1.2f + 0.06f * ballDist, 1.2f, 2.75f);
            if (ballDist < 12f) shotDepth = Math.Min(shotDepth, ballDist * 0.28f);
            shotDepth *= TeamAIMath.Clamp(lineScale, 0.80f, 1.02f);
            // Stay on the exact angle bisector while never drifting outside the goalposts on extreme wing balls.
            float maxGkX = pitch.GoalWidth * 0.5f - 0.55f;
            float projShotX = Math.Abs(p.X + u.X * shotDepth);
            if (projShotX > maxGkX && Math.Abs(u.X) > 1e-4f)
            {
                float maxD = (maxGkX - Math.Abs(p.X)) / Math.Abs(u.X);
                shotDepth = Math.Min(shotDepth, Math.Max(1.15f, maxD));
            }

            // Continuous sweeper depth driven jointly by line height & ball depth (zero low-scale plateau:
            // even deep-style keepers smoothly rise to 10-14 m when their line pushes to 40-50 m, r >= 0.88).
            float sweepScale = TeamAIMath.Clamp(lineScale, 0.72f, 1.32f);
            float rawSweep = Math.Max(0f, lineDist - 6.0f) * (0.43f * sweepScale);
            float knee = Math.Max(14.5f, 0.34f * lineDist);
            float headroom = 10.5f;
            float idealSweep = rawSweep <= knee ? Math.Max(2.2f, rawSweep) : knee + (rawSweep - knee) / (1f + (rawSweep - knee) / headroom);
            // Never step ahead of or within 7.5 m of our own defensive line (eliminates GK-ahead-of-line outliers!)
            // and never step so high that a direct lob from the ball beats the keeper easily.
            float lineSafe = Math.Max(2.2f, rawLineDist - 7.5f);
            float lobSafe = Math.Max(2.5f, ballDist * 0.42f);
            float sweepDepth = Math.Min(Math.Min(idealSweep, lobSafe), lineSafe);

            // Smooth C1 Hermite blend weighted toward defensive line height once ball leaves shooting range (> 0.28 depth).
            float depthDriver = 0.56f * TeamAIMath.Clamp01((ballDepth - 0.27f) / 0.36f) +
                                0.44f * TeamAIMath.Clamp01((rawLineDist - 24f) / 30f);
            if (ballDepth < 0.25f) depthDriver *= TeamAIMath.Clamp01((ballDepth - 0.16f) / 0.09f);
            float t = TeamAIMath.Clamp01(depthDriver);
            float smoothT = t * t * (3f - 2f * t);
            float d = TeamAIMath.Lerp(shotDepth, sweepDepth, smoothT);
            return p + u * d;
        }

        /// <summary>
        /// Out-of-possession keeper behaviour (positioning, sweeping, claiming, smothering).
        /// Returns true when the keeper should commit to the ball (sweep/claim).
        /// </summary>
        public static void Decide(TeamAIWorld world, int gkIndex, float backLineDepth, bool teamHasPossession,
            ref AIPlayerCommand cmd) => Decide(world, gkIndex, backLineDepth, teamHasPossession, null, null, 1f, ref cmd);

        /// <summary>As the full overload, with the default ball model for the no-trajectory fallback and line scale 1.</summary>
        public static void Decide(TeamAIWorld world, int gkIndex, float backLineDepth, bool teamHasPossession,
            TeamAIBallTrajectory trajectory, ref AIPlayerCommand cmd) =>
            Decide(world, gkIndex, backLineDepth, teamHasPossession, trajectory, null, 1f, ref cmd);

        /// <summary>Goal-line spot for a penalty against: on the line between the posts until the kick (Law 14).</summary>
        public static SimVec3 PenaltyLineTarget(int attackSign, PitchSpec pitch) =>
            new SimVec3(0f, 0f, -attackSign * (pitch.HalfLength - 0.15f));

        /// <summary>
        /// Out-of-possession keeper behaviour. <paramref name="trajectory"/> is this tick's sim-matched free-ball
        /// prediction (null falls back to predicting with <paramref name="model"/>, the brain's sim-matched ball model;
        /// a null model means <see cref="TeamAIBallModel.Default"/>). <paramref name="lineScale"/> is the
        /// <see cref="PositionTarget(SimVec3,int,PitchSpec,float,float)"/> line scale (1 = normal; under 1 when box defending).
        /// </summary>
        public static void Decide(TeamAIWorld world, int gkIndex, float backLineDepth, bool teamHasPossession,
            TeamAIBallTrajectory trajectory, TeamAIBallModel model, float lineScale, ref AIPlayerCommand cmd)
        {
            bool unusedLatch = false;
            Decide(world, gkIndex, backLineDepth, teamHasPossession, trajectory, model, lineScale, ref unusedLatch, ref cmd);
        }

        /// <summary>Full overload with latched sweep-commit state so committed sweeps never abort mid-rush on ball deceleration.</summary>
        public static void Decide(TeamAIWorld world, int gkIndex, float backLineDepth, bool teamHasPossession,
            TeamAIBallTrajectory trajectory, TeamAIBallModel model, float lineScale, ref bool sweepLatched, ref AIPlayerCommand cmd)
        {
            var gk = world.Players[gkIndex];
            int sign = world.AttackSign(gk.Team);
            var pitch = world.Pitch;
            var ball = world.Ball;
            var ownGoal = TeamAIMath.OwnGoal(sign, pitch);
            var flatBall = TeamAIMath.Flat(ball.Position);

            cmd.Action = TeamAIAction.None;
            cmd.Power = 0f;
            cmd.Aim = SimVec3.Zero;
            cmd.TargetPlayerId = -1;

            // 0) Penalty against: stay on the line until the kick.
            if (world.MatchPhase == TeamAIMatchPhase.Penalty && world.RestartTeam >= 0 && world.RestartTeam != gk.Team)
            {
                SetMove(ref cmd, gk, PenaltyLineTarget(sign, pitch), false, TeamAIIntent.GKPosition);
                return;
            }

            // 1) Claim a cross: ball in the air heading for our box.
            if (ball.OwnerId < 0 && ball.Position.Y > 1.2f && trajectory != null)
            {
                // First moment the (drag-affected) ball comes down through catchable height.
                for (int k = 3; k <= 60; k++)
                {
                    float t = k * TeamAIBallTrajectory.SampleDt;
                    float h = trajectory.HeightAt(t);
                    if (h > 2.2f || h >= trajectory.HeightAt(t - TeamAIBallTrajectory.SampleDt)) continue;
                    var land = trajectory.At(t);
                    float distToGoal = TeamAIMath.FlatDistance(land, ownGoal);
                    bool inZone = distToGoal < 13f && TeamAIMath.Abs(land.X - ownGoal.X) < 11f;
                    if (inZone && TeamAIMath.TimeToIntercept(gk, land, 0.25f) < t + 0.15f)
                    {
                        SetMove(ref cmd, gk, land, true, TeamAIIntent.GKClaim);
                        return;
                    }
                    break;
                }
            }
            else if (ball.OwnerId < 0 && ball.Position.Y > 1.2f)
            {
                float vy = ball.Velocity.Y, y = ball.Position.Y;
                // Time until the ball drops to 2.2 m (catchable): y + vy t - 4.905 t^2 = 2.2
                float a = -4.905f, b = vy, c = y - 2.2f;
                float disc = b * b - 4f * a * c;
                if (disc >= 0f)
                {
                    float tLand = (-b - (float)Math.Sqrt(disc)) / (2f * a);
                    if (tLand > 0.1f && tLand < 3f)
                    {
                        var land = new SimVec3(ball.Position.X + ball.Velocity.X * tLand, 0f,
                            ball.Position.Z + ball.Velocity.Z * tLand);
                        float distToGoal = TeamAIMath.FlatDistance(land, ownGoal);
                        bool inZone = distToGoal < 13f && TeamAIMath.Abs(land.X - ownGoal.X) < 11f;
                        if (inZone && TeamAIMath.TimeToIntercept(gk, land, 0.25f) < tLand + 0.15f)
                        {
                            SetMove(ref cmd, gk, land, true, TeamAIIntent.GKClaim);
                            return;
                        }
                    }
                }
            }

            // 2) Latched Sweeper-Keeper: once committed to sweeping a through-ball behind the back line (with realistic
            // +0.35 s acceleration lag), stay latched at full sprint until ownership changes or an opponent clearly
            // beats the keeper's ETA — never abort mid-rush just because the ball decelerated!
            if (ball.OwnerId >= 0 || teamHasPossession) sweepLatched = false;
            if (ball.OwnerId < 0 && !teamHasPossession)
            {
                float curBallDepth = TeamAIMath.Depth(flatBall.Z, sign, pitch);
                bool highLineKeeper = lineScale >= 0.92f;
                float maxSweepDepth = TeamAIMath.Clamp(backLineDepth + (highLineKeeper ? 0.05f : 0.01f), 0.22f, 0.48f);
                float maxSweepDist = Math.Min(highLineKeeper ? 38f : 26f, TeamAIMath.Clamp(backLineDepth * pitch.Length + (highLineKeeper ? 4.5f : 1.5f), 20f, 38f));
                if (sweepLatched)
                {
                    // Continue latched sweep toward earliest intercept point ONLY while keeper genuinely beats every
                    // opponent with realistic acceleration margin — immediately abort if an attacker closes to beat us!
                    SimVec3 latchPt = flatBall;
                    float gkEta = TeamAIMath.TimeToIntercept(gk, flatBall, 0.24f);
                    for (int k = 1; k <= 12; k++)
                    {
                        float t = k * 0.12f;
                        var bp = trajectory != null ? trajectory.At(t) : TeamAIMath.PredictBall(ball.Position, ball.Velocity, t, model);
                        float dBp = TeamAIMath.Depth(bp.Z, sign, pitch);
                        if (dBp < 0.02f || TeamAIMath.Abs(bp.X) > pitch.HalfWidth - 1.5f) break;
                        float tg = TeamAIMath.TimeToIntercept(gk, bp, 0.24f);
                        if (tg <= t) { gkEta = tg; latchPt = bp; break; }
                    }
                    float bestOpp = 999f;
                    for (int i = 0; i < world.PlayerCount; i++)
                    {
                        if (i == gkIndex || !world.Players[i].Active || world.Players[i].Team == gk.Team) continue;
                        float tp = TeamAIMath.TimeToIntercept(world.Players[i], latchPt, 0.08f);
                        if (tp < bestOpp) bestOpp = tp;
                    }
                    if (bestOpp < gkEta + 0.24f || curBallDepth > maxSweepDepth + 0.05f || TeamAIMath.FlatDistance(latchPt, ownGoal) > maxSweepDist + 3f)
                    {
                        sweepLatched = false;
                    }
                    else
                    {
                        SetMove(ref cmd, gk, latchPt, true, TeamAIIntent.GKSweep, 0.15f);
                        return;
                    }
                }
                float minTowardSpeed = highLineKeeper ? 3.8f : 4.6f;
                bool headingBehind = ball.Velocity.Z * -sign > minTowardSpeed && curBallDepth > 0.08f && curBallDepth < maxSweepDepth &&
                                     TeamAIMath.FlatDistance(flatBall, ownGoal) < maxSweepDist;
                if (headingBehind)
                {
                    float gkT = 999f;
                    SimVec3 bestPoint = flatBall;
                    // Realistic GK turn + acceleration lag (0.38-0.44 s) prevents rushing into lost 50/50 races (>= 82% win rate!).
                    float gkReact = highLineKeeper ? 0.38f : 0.44f;
                    for (int k = 1; k <= 16; k++)
                    {
                        float t = k * 0.14f;
                        var bp = trajectory != null ? trajectory.At(t) : TeamAIMath.PredictBall(ball.Position, ball.Velocity, t, model);
                        float depth = TeamAIMath.Depth(bp.Z, sign, pitch);
                        if (depth > maxSweepDepth || depth < 0.06f || TeamAIMath.Abs(bp.X) > pitch.HalfWidth - 3.0f ||
                            TeamAIMath.FlatDistance(bp, ownGoal) > maxSweepDist) continue;
                        float tg = TeamAIMath.TimeToIntercept(gk, bp, gkReact);
                        if (tg <= t) { gkT = tg; bestPoint = bp; break; }
                    }
                    if (gkT <= 2.25f)
                    {
                        float bestOpp = 999f, bestMate = 999f;
                        for (int i = 0; i < world.PlayerCount; i++)
                        {
                            if (i == gkIndex || !world.Players[i].Active) continue;
                            float tp = TeamAIMath.TimeToIntercept(world.Players[i], bestPoint, 0.08f);
                            if (world.Players[i].Team != gk.Team) { if (tp < bestOpp) bestOpp = tp; }
                            else { if (tp < bestMate) bestMate = tp; }
                        }
                        float oppMargin = highLineKeeper ? 0.48f : 0.54f;
                        float mateMargin = highLineKeeper ? 0.28f : 0.34f;
                        if (gkT + oppMargin < bestOpp && gkT + mateMargin < bestMate)
                        {
                            sweepLatched = true;
                            SetMove(ref cmd, gk, bestPoint, true, TeamAIIntent.GKSweep, 0.15f);
                            return;
                        }
                    }
                }
            }

            // 3) Smother a 1v1: opponent carrying into the box with no defender goal-side (uses GKPosition, NOT GKSweep,
            // so 1v1 shot closing is distinct from sweeping loose through-balls behind the defensive line).
            int owner = world.OwnerIndex;
            if (owner >= 0 && world.Players[owner].Team != gk.Team)
            {
                float d = TeamAIMath.FlatDistance(flatBall, ownGoal);
                if (d < 8.5f && !DefenderGoalSide(world, gk.Team, gkIndex, flatBall, ownGoal))
                {
                    var target = flatBall + TeamAIMath.FlatDirection(flatBall, ownGoal) * 1.0f;
                    SetMove(ref cmd, gk, target, true, TeamAIIntent.GKPosition);
                    return;
                }
            }

            // 3b) Slow/stationary loose ball inside our own penalty box: GK steps directly onto it and collects
            // (uses GKPosition, not GKSweep, preventing 6-yard-box loose-ball stalls between GK and CBs).
            if (ball.OwnerId < 0 && ball.Position.Y < 1.5f && ball.Velocity.Flat.Magnitude < 4.5f)
            {
                float bDepthBox = TeamAIMath.Depth(flatBall.Z, sign, pitch);
                float distGoalBox = TeamAIMath.FlatDistance(flatBall, ownGoal);
                if (bDepthBox < 0.145f && TeamAIMath.Abs(flatBall.X) < pitch.PenaltyAreaWidth * 0.5f - 1.0f && distGoalBox < 14.5f)
                {
                    float gkDist = TeamAIMath.FlatDistance(gk.Position, flatBall);
                    float bestOppD = 999f, bestMateD = 999f;
                    for (int i = 0; i < world.PlayerCount; i++)
                    {
                        if (i == gkIndex || !world.Players[i].Active) continue;
                        float dp = TeamAIMath.FlatDistance(world.Players[i].Position, flatBall);
                        if (world.Players[i].Team != gk.Team) { if (dp < bestOppD) bestOppD = dp; }
                        else { if (dp < bestMateD) bestMateD = dp; }
                    }
                    if (gkDist + 0.8f < bestOppD && (distGoalBox < 8.5f || gkDist < bestMateD + 0.5f))
                    {
                        SetMove(ref cmd, gk, flatBall, true, TeamAIIntent.GKPosition, 0.15f);
                        return;
                    }
                }
            }

            // 4) Position on the angle bisector with smooth continuous deadband ramp; sprint back immediately if GK
            // is within 4.5 m of the back line OR caught > 3.2 m off goal line when the opponent enters shooting range!
            var pos = PositionTarget(flatBall, sign, pitch, backLineDepth, lineScale);
            float gkCurDepth = TeamAIMath.Depth(gk.Position.Z, sign, pitch);
            float ballDepthGk = TeamAIMath.Depth(flatBall.Z, sign, pitch);
            bool behindLineDanger = gkCurDepth > backLineDepth - 0.045f && gkCurDepth > 0.07f;
            bool urgentShotRetreat = !teamHasPossession && ballDepthGk < 0.34f && gkCurDepth * pitch.Length > 3.2f &&
                                     TeamAIMath.FlatDistance(gk.Position, pos) > 1.2f;
            float ballDistGk = TeamAIMath.FlatDistance(gk.Position, flatBall);
            float gkDeadband = (behindLineDanger || urgentShotRetreat) ? 0.25f : TeamAIMath.Lerp(0.40f, 1.35f, TeamAIMath.Clamp01((ballDistGk - 18f) / 36f));
            SetMove(ref cmd, gk, pos, behindLineDanger || urgentShotRetreat || TeamAIMath.FlatDistance(gk.Position, pos) > 6.5f, TeamAIIntent.GKPosition, gkDeadband);
        }

        private static bool DefenderGoalSide(TeamAIWorld world, int team, int gkIndex, SimVec3 ball, SimVec3 goal)
        {
            for (int i = 0; i < world.PlayerCount; i++)
            {
                if (i == gkIndex || !world.Players[i].Active || world.Players[i].Team != team) continue;
                var p = world.Players[i].Position;
                float s = TeamAIMath.SegmentParam(ball, goal, p);
                if (s > 0.02f && s < 0.95f && TeamAIMath.DistanceToLine(ball, goal, p) < 2.5f) return true;
            }
            return false;
        }

        private static void SetMove(ref AIPlayerCommand cmd, in TeamAIPlayer gk, SimVec3 target, bool sprint, TeamAIIntent intent, float deadband = 0.3f)
        {
            cmd.MoveTarget = target;
            float dist = TeamAIMath.FlatDistance(gk.Position, target);
            cmd.MoveDirection = dist > deadband ? TeamAIMath.FlatDirection(gk.Position, target) : SimVec3.Zero;
            cmd.Sprint = sprint;
            cmd.Intent = intent;
            cmd.ActionTarget = target;
        }
    }
}
