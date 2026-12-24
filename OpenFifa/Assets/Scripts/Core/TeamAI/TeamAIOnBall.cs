using System;

namespace OpenFifa.Core
{
    /// <summary>Scored on-ball option (for debugging and tests).</summary>
    public struct TeamAIOption
    {
        public TeamAIAction Action;
        public TeamAIIntent Intent;
        public SimVec3 Target;
        public int TargetIndex;
        public float Score;
        public float Control;
        public float Risk;
        public float Power;
        /// <summary>Risk (0..1) that the kick is blocked at the foot (see <see cref="TeamAIOnBall.BlockRisk"/>).</summary>
        public float Block;
    }

    /// <summary>Context flags for the on-ball decision.</summary>
    public struct TeamAIOnBallContext
    {
        public bool IsGoalkeeper;
        public bool SetPiece;
        public TeamAIMatchPhase MatchPhase;
        /// <summary>Offside line depth for our attackers (0..1 from our goal).</summary>
        public float OffsideDepth;
        /// <summary>Speed of the opponent offside line (m/s toward opponent goal; negative when stepping up).</summary>
        public float LineSpeed;
        /// <summary>A human teammate is calling for the ball (see <see cref="CalledReceiver"/>).</summary>
        public bool HasCall;
        /// <summary>World index of the teammate calling for the ball; only read when <see cref="HasCall"/>.</summary>
        public int CalledReceiver;
        /// <summary>The caller asked for a through ball rather than to feet.</summary>
        public bool CalledThrough;
        /// <summary>An overlapping/underlapping FB/WB teammate is making an active run (see <see cref="OverlapRunnerIndex"/>).</summary>
        public bool HasOverlapRunner;
        /// <summary>World index of an active overlapping/underlapping FB/WB teammate; only read when <see cref="HasOverlapRunner"/>.</summary>
        public int OverlapRunnerIndex;
    }

    /// <summary>
    /// On-ball utility AI: scores passes (ground, through, lob, cross) by pitch control at the receiver,
    /// progression, threat and interception risk; shots by an xG-style model; carries, shielding and
    /// clearances. Allocation-free.
    /// </summary>
    public sealed class TeamAIOnBall
    {
        public const float ShotWeight = 4.55f;
        public float RealLengthShotScale = 0.355f;
        public float MidRangeShotScale = 1.14f;
        public float ShortHalfShotBoost = 1.85f;
        public float ShortHalfBoxShotBoost = 2.50f;
        public float ShortHalfForwardBonus = 1.55f;
        public float ShortHalfThroughBallBonus = 1.85f;
        public float ShortHalfBoxEntryPassBonus = 3.70f;
        public float ShortHalfCarryForwardBonus = 1.65f;
        public float ShortHalfRiskDiscount = 0.94f;
        public float ShortHalfPostInsetMetres = 0.40f;
        public float CarryTouchlineMarginMetres = 11.4f;
        public const float MaxGroundPass = 42f;
        public const float MaxLobPass = 60f;
        /// <summary>Score per unit of depth (0..1 of the pitch) a pass gains.</summary>
        public const float ProgressionWeight = 0.85f;
        /// <summary>Score per unit of depth a forward pass gains.</summary>
        public const float ForwardProgressionWeight = 1.72f;
        /// <summary>Weight of the receiving spot's threat (<see cref="Threat"/>) in a pass score.</summary>
        public const float ThreatWeight = 4.2f;
        /// <summary>Weight of interception risk in a ground/through pass score (crosses keep a lower weight).</summary>
        public const float RiskWeight = 0.66f;
        public const float CrossRiskWeight = 0.45f;
        /// <summary>
        /// Seconds from an on-ball decision to the ball leaving the foot (decision interval, latch and wind-up), used to
        /// predict where a closing opponent will be at contact.
        /// </summary>
        public const float PassLaunchDelay = 0.22f;
        public const float LobLaunchDelay = 0.3f;
        public const float ShotLaunchDelay = 0.36f;
        /// <summary>
        /// The sim gives the ball to any opponent within its control radius (0.85 m) as it leaves the foot, and body
        /// contact blocks anything struck through him. Opponents whose predicted position is within
        /// <see cref="BlockSafe"/> of the ball's first 1.5 m of flight make the kick risky, fully blocked inside
        /// <see cref="BlockSure"/>.
        /// </summary>
        public const float BlockSure = 0.75f;
        public const float BlockSafe = 1.6f;
        /// <summary>Same thresholds for an opponent behind the ball's line: the ball leaves him, so only one at the ball takes it.</summary>
        public const float BehindSure = 0.5f;
        /// <summary>Opponents this close to the passer are judged by <see cref="BlockRisk"/>, not the lane model.</summary>
        public const float NearPasserRadius = 2.5f;
        public const float BehindSafe = 0.95f;

        /// <summary>Best pass option of the last decision.</summary>
        public TeamAIOption LastBestPass;
        /// <summary>Shot option of the last decision (Score = -1 when not considered).</summary>
        public TeamAIOption LastShot;
        /// <summary>Best carry option of the last decision.</summary>
        public TeamAIOption LastCarry;
        /// <summary>Chosen option of the last decision.</summary>
        public TeamAIOption LastChoice;
        /// <summary>Least blocked pass of the last decision (Block = 999 when none was considered).</summary>
        public TeamAIOption LastSafestPass;
        /// <summary>
        /// Seconds the current carrier has been keeping the ball (shielding, or carrying because every kick was
        /// blocked) at the last decision; 0 when he is not keeping it.
        /// </summary>
        public float KeepSeconds { get; private set; }

        private int _keepOwnerId = -1;
        private float _keepSince = -1f;
        private float _keepLastSeen = -100f;
        private int _carryOwnerId = -1;
        private float _carrySince = -1f;
        private SimVec3 _carryStartPos;
        private float _carryStartDepth;
        private float _skillCooldownUntil = -100f;
        // Zero-allocation 2-pass recent-partner loop breaker (prevents CB-FB-CB ping-pong & backpass loops).
        private int _lastCarrierId = -1;
        private int _prevCarrierId = -1;
        private int _repeatPairCount;

        /// <summary>Ball timing model (sim-matched). Set by the brain; defaults to the default ball config.</summary>
        public TeamAIBallModel Model = TeamAIBallModel.Default;
        /// <summary>
        /// Team build-up directness this tick (0..1, see <see cref="TeamAITactics.Directness"/>); the brain sets it.
        /// 0.5 is neutral. Higher values weigh a pass's forward progress more and its interception risk less, and make
        /// lofted balls forward more attractive.
        /// </summary>
        public float Directness = 0.5f;

        /// <summary>Extra score for a cross (0 = neutral); wing-play sides set it from their width.</summary>
        public float CrossBias;
        /// <summary>Extra score for progressive passes into wide flank channels (WingPlay style).</summary>
        public float WingBias;
        /// <summary>Retention/tempo bias when protecting a late lead (0 = neutral, 0.5..1 = see out the game).</summary>
        public float LeadProtection;
        public float ForwardRuns = 0.5f;
        /// <summary>
        /// 0..1 final-third chance quality (patient sides, see <see cref="ChanceQualityFor"/>): in the final third the
        /// threat at the receiver counts up to 60% more, cut-backs from the byline earn a bonus, and low-xG shots are
        /// passed up for a better chance. 0 = neutral.
        /// </summary>
        public float ChanceQuality;

        /// <summary>Chance quality of a side from its directness: 0 at 0.5 and above, 1 at 0.25 and below.</summary>
        public static float ChanceQualityFor(float directness) => TeamAIMath.Clamp01((0.5f - directness) * 4f);

        /// <summary>Ball depth (0..1 from own goal) from which directness below neutral no longer holds passes back.</summary>
        public const float FinalThirdDepth = 0.66f;
        /// <summary>Ball depth up to which a patient side's low directness holds (build-up and progression circulation).</summary>
        public const float PatientBuildUpDepth = 0.62f;

        /// <summary>
        /// Multiplier on forward progress for a directness (1 at 0.5; 0.75 .. 1.25). The wider 0.6 .. 1.4 range made
        /// direct sides (long ball, counter, even park-the-bus) the strongest attacks in the game.
        /// </summary>
        public static float DirectProgress(float directness) => 0.75f + 0.5f * TeamAIMath.Clamp01(directness);
        /// <summary>Multiplier on interception risk for a directness (1 at 0.5; 1.2 .. 0.8).</summary>
        public static float DirectRisk(float directness) => 1.2f - 0.4f * TeamAIMath.Clamp01(directness);

        private int _calledReceiver = -1;
        private bool _calledThrough;
        private int _overlapRunnerIndex = -1;

        /// <summary>Approximate expected threat of having the ball at a point (0..~0.2).</summary>
        public static float Threat(SimVec3 p, int attackSign, PitchSpec pitch)
        {
            float d = TeamAIMath.Clamp01(TeamAIMath.Depth(p.Z, attackSign, pitch));
            float central = 1f - 0.6f * TeamAIMath.Clamp01(TeamAIMath.Abs(p.X) / pitch.HalfWidth);
            float d2 = d * d;
            return 0.01f + 0.15f * d2 * d2 * d2 * central;
        }

        /// <summary>xG-style shot value from distance and goal angle (logistic fit, open play).</summary>
        public static float ExpectedGoals(SimVec3 from, int attackSign, PitchSpec pitch)
        {
            var goal = TeamAIMath.OpponentGoal(attackSign, pitch);
            float dist = TeamAIMath.FlatDistance(from, goal);
            float angle = TeamAIMath.GoalAngle(from, goal, pitch.GoalWidth);
            return TeamAIMath.Sigmoid(-1.25f + 1.6f * angle - 0.08f * dist);
        }

        // The static helpers below use the default ball config only; brain code uses its own Model (wet/dry pitch).
        /// <summary>Seconds for an AI ground pass of this length, from the sim's ball integrator (default config).</summary>
        [System.Obsolete("Use the brain's TeamAIBallModel")]
        public static float GroundPassTime(float dist) => TeamAIBallModel.Default.GroundPassTime(dist);

        /// <summary>Flight time of an AI lob of this length, from the sim's ball integrator (default config).</summary>
        [System.Obsolete("Use the brain's TeamAIBallModel")]
        public static float LobPassTime(float dist) => TeamAIBallModel.Default.LobPassTime(dist);

        /// <summary>Flight time of a cross of this length, from the sim's ball integrator (default config).</summary>
        [System.Obsolete("Use the brain's TeamAIBallModel")]
        public static float CrossTime(float dist) => TeamAIBallModel.Default.CrossTime(dist);

        /// <summary>
        /// Multiplier on the value of forward passes: 0.75 at theta 0 rising to 1.2 at theta 1, slowly at first, so
        /// the middle of the ladder stays measured and only the top levels play forward relentlessly.
        /// </summary>
        public static float Ambition(float theta)
        {
            float t = TeamAIMath.Clamp01(theta);
            return TeamAIMath.Lerp(0.74f, 1.20f, TeamAIMath.Pow125Det(t));
        }

        /// <summary>
        /// How much of a kick's block risk the side perceives (theta 0 = 0.4, theta 1 = 1): weaker sides play into a
        /// closing presser more often.
        /// </summary>
        public static float PressAwareness(float theta) => TeamAIMath.Lerp(0.4f, 1f, TeamAIMath.Clamp01(theta));

        /// <summary>
        /// Risk (0..1) that a kick from <paramref name="ball"/> along <paramref name="dir"/> is blocked or picked off at
        /// the foot by an opponent closing in during the <paramref name="launchDelay"/> before contact.
        /// </summary>
        public static float BlockRisk(TeamAIWorld world, int team, SimVec3 ball, SimVec3 dir, float launchDelay)
            => BlockRisk(world, team, ball, dir, launchDelay, false);

        /// <summary>
        /// <paramref name="fromHands"/>: the keeper releases from his hands, which opponents may not take (Law 12; the
        /// sim protects the release), so only a body square in the ball's path blocks it.
        /// </summary>
        public static float BlockRisk(TeamAIWorld world, int team, SimVec3 ball, SimVec3 dir, float launchDelay, bool fromHands)
        {
            float worst = 0f;
            var players = world.Players;
            for (int i = 0; i < world.PlayerCount; i++)
            {
                if (!players[i].Active || players[i].Team == team) continue;
                var pos = players[i].Position;
                float dist = TeamAIMath.FlatDistance(pos, ball);
                if (dist > 6f) continue;
                // Where he will be at contact: on his current velocity, but he stops at the ball.
                var move = players[i].Velocity * launchDelay;
                move = new SimVec3(move.X, 0f, move.Z);
                float m = move.Magnitude;
                float maxMove = Math.Max(0f, dist - 0.4f);
                if (m > maxMove && m > 1e-4f) move = move * (maxMove / m);
                var q = pos + move;
                float along = (q.X - ball.X) * dir.X + (q.Z - ball.Z) * dir.Z;
                if (fromHands && along < 0.2f) continue;
                float s = TeamAIMath.Clamp(along, 0f, 1.5f);
                var c = new SimVec3(ball.X + dir.X * s, 0f, ball.Z + dir.Z * s);
                float d = TeamAIMath.FlatDistance(q, c);
                float sure = BlockSure, safe = BlockSafe;
                if (fromHands) { sure = 0.45f; safe = 0.9f; }
                else if (along < 0f) { sure = BehindSure; safe = BehindSafe; } // the ball runs away from him
                float risk = 1f - TeamAIMath.Clamp01((d - sure) / (safe - sure));
                if (risk > worst) worst = risk;
            }
            return worst;
        }

        /// <summary>
        /// Probability-like risk (0..1) that an opponent intercepts a pass from `from` to `to` arriving after
        /// `travelTime`. Lobs ignore opponents under the flight path except near the passer and the landing zone.
        /// </summary>
        public static float InterceptionRisk(TeamAIWorld world, int team, SimVec3 from, SimVec3 to, float travelTime, bool lob)
            => InterceptionRisk(world, team, from, to, travelTime, lob, 0f);

        /// <summary>
        /// As above; opponents within <paramref name="ignoreNear"/> m of the passer are skipped (the caller scores them
        /// with <see cref="BlockRisk"/>, which knows which side of the ball they are on).
        /// </summary>
        public static float InterceptionRisk(TeamAIWorld world, int team, SimVec3 from, SimVec3 to, float travelTime, bool lob,
            float ignoreNear) => InterceptionRisk(world, team, from, to, travelTime, lob, ignoreNear, null, 0f);

        /// <summary>
        /// As above. With a <paramref name="rollModel"/> and the pass's <paramref name="launchSpeed"/>, the ball's time to
        /// each point of a ground pass comes from the sim's rolling curve (fast early, slow late) instead of a straight
        /// share of the travel time, which overstated the risk near the passer.
        /// </summary>
        public static float InterceptionRisk(TeamAIWorld world, int team, SimVec3 from, SimVec3 to, float travelTime, bool lob,
            float ignoreNear, TeamAIBallModel rollModel, float launchSpeed)
        {
            float length = TeamAIMath.FlatDistance(from, to);
            float worst = 0f;
            var players = world.Players;
            for (int i = 0; i < world.PlayerCount; i++)
            {
                if (!players[i].Active || players[i].Team == team) continue;
                var pos = players[i].Position;
                if (ignoreNear > 0f && TeamAIMath.FlatDistance(from, pos) < ignoreNear) continue;
                float s = TeamAIMath.SegmentParam(from, to, pos);
                if (lob && s > 0.08f && s < 0.8f) continue;
                if (s <= 0f && TeamAIMath.FlatDistance(from, pos) > 1.5f) continue; // behind the passer
                var point = new SimVec3(from.X + (to.X - from.X) * s, 0f, from.Z + (to.Z - from.Z) * s);
                float tb = travelTime * s;
                if (rollModel != null && !lob)
                {
                    float tr = rollModel.RollTime(launchSpeed, s * length);
                    if (tr < tb) tb = tr;
                }
                // Fast squared-distance reject: opponents > (tb + 1.15s) * maxSpeed away have risk < 0.004.
                float maxReach = (tb + 1.15f) * Math.Max(players[i].MaxSpeed, 0.5f) + 1.5f;
                float dxP = pos.X - point.X, dzP = pos.Z - point.Z;
                if (dxP * dxP + dzP * dzP > maxReach * maxReach) continue;
                // 0.25 s reaction (watching the ball) and ~1 m reach.
                float tOpp = TeamAIMath.TimeToIntercept(players[i], point, 0.25f) - 1.0f / Math.Max(players[i].MaxSpeed, 0.5f);
                float risk = TeamAIMath.Sigmoid((tb - tOpp) * 5f);
                if (risk > worst) worst = risk;
            }
            return worst;
        }

        /// <summary>
        /// Decide what the ball owner does. Writes the action fields of `cmd` (and a carry move when dribbling).
        /// </summary>
        public void Decide(TeamAIWorld world, int ownerIndex, TeamAIPhase phase, in TeamAIDifficulty diff,
            TeamAIRandom rng, in TeamAIOnBallContext ctx, ref AIPlayerCommand cmd)
        {
            var players = world.Players;
            var owner = players[ownerIndex];
            if (owner.Id != _lastCarrierId)
            {
                if (owner.Id == _prevCarrierId && _lastCarrierId >= 0) _repeatPairCount++;
                else _repeatPairCount = 0;
                _prevCarrierId = _lastCarrierId;
                _lastCarrierId = owner.Id;
            }
            int team = owner.Team;
            int sign = world.AttackSign(team);
            var pitch = world.Pitch;
            var ballPos = TeamAIMath.Flat(world.Ball.Position);
            var attackDir = new SimVec3(0f, 0f, sign);
            float ownerDepth = TeamAIMath.Depth(ballPos.Z, sign, pitch);
            float pressure = NearestOpponentDistance(world, team, ballPos);

            _calledReceiver = ctx.HasCall && ctx.CalledReceiver >= 0 && ctx.CalledReceiver != ownerIndex ? ctx.CalledReceiver : -1;
            _calledThrough = ctx.CalledThrough;
            _overlapRunnerIndex = ctx.HasOverlapRunner && ctx.OverlapRunnerIndex >= 0 && ctx.OverlapRunnerIndex != ownerIndex ? ctx.OverlapRunnerIndex : -1;
            LastBestPass = new TeamAIOption { Score = -999f, TargetIndex = -1 };
            LastShot = new TeamAIOption { Score = -999f, TargetIndex = -1 };
            LastCarry = new TeamAIOption { Score = -999f, TargetIndex = -1 };
            LastSafestPass = new TeamAIOption { Score = -999f, TargetIndex = -1, Block = 999f };

            // ---- Passes ----
            // Detect high press during own-third build-up (at least 2 opponents pressing inside our defensive third).
            bool highPressedInBuildup = false;
            if (ownerDepth < 0.36f && !ctx.SetPiece)
            {
                int pressersNear = 0;
                for (int k = 0; k < world.PlayerCount; k++)
                {
                    if (!players[k].Active || players[k].Team == team || players[k].Role == TeamAIRole.GK) continue;
                    if (TeamAIMath.FlatDistance(players[k].Position, ballPos) < 16f) pressersNear++;
                }
                highPressedInBuildup = pressersNear >= 2;
            }
            bool crossZone = ownerDepth > 0.74f && TeamAIMath.Abs(ballPos.X) > pitch.PenaltyAreaWidth * 0.5f - 3f;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                if (j == ownerIndex || !players[j].Active || players[j].Team != team) continue;
                var rec = players[j];
                // Unified human offside perception (reaction-scaled launch-windup read; zero style-keyed slack):
                // offside calls emerge organically from runner shoulder-timing vs defensive step-up across all styles.
                float curRecDepth = TeamAIMath.Depth(rec.Position.Z, sign, pitch);
                float launchDelay = TeamAIMath.Lerp(0.17f, 0.12f, owner.Passing);
                float estRecDepth = TeamAIMath.Depth(rec.Position.Z + rec.Velocity.Z * launchDelay, sign, pitch);
                float effOffsideLine = ctx.OffsideDepth + (ctx.LineSpeed * launchDelay) / pitch.Length;
                bool offside = estRecDepth > effOffsideLine + 0.0012f && curRecDepth > 0.5f && !ctx.SetPiece;
                if (rec.Role == TeamAIRole.GK && ownerDepth > 0.45f) continue;

                // Passes are judged where the sim will send them: it leads the receiver along his run by the ball's real
                // flight time (MatchSim.PassLeadPoint / KickSolver.PassFlightTime), so a runner is found in space.
                if (!offside)
                {
                    var feet = LeadPoint(rec, ballPos, TeamAIAction.Pass, attackDir, pitch);
                    float dist = TeamAIMath.FlatDistance(ballPos, feet);
                    if (dist > 4f && dist < MaxGroundPass)
                        Consider(world, ownerIndex, j, feet, TeamAIAction.Pass, dist, false, owner, sign, ownerDepth, pressure, diff, rng, highPressedInBuildup);
                    var drop = LeadPoint(rec, ballPos, TeamAIAction.LobPass, attackDir, pitch);
                    float lobDist = TeamAIMath.FlatDistance(ballPos, drop);
                    if (lobDist > 22f && lobDist < MaxLobPass && !ctx.IsGoalkeeper)
                        Consider(world, ownerIndex, j, drop, TeamAIAction.LobPass, lobDist, true, owner, sign, ownerDepth, pressure, diff, rng, highPressedInBuildup);
                    if (ctx.IsGoalkeeper && lobDist > 22f && lobDist < MaxLobPass + 12f)
                        Consider(world, ownerIndex, j, drop, TeamAIAction.LobPass, lobDist, true, owner, sign, ownerDepth, pressure, diff, rng, highPressedInBuildup);
                }

                // Through ball into space for forward-minded players attacking the defensive line shoulder.
                bool forwardRole = rec.Role == TeamAIRole.ST || rec.Role == TeamAIRole.W || rec.Role == TeamAIRole.AM ||
                                   (rec.Role == TeamAIRole.FB && phase != TeamAIPhase.BuildUp) ||
                                   (j == _calledReceiver && _calledThrough);
                bool throughSafe = !offside && estRecDepth < effOffsideLine + 0.0015f;
                if (throughSafe && forwardRole && curRecDepth > ownerDepth - 0.02f && !ctx.IsGoalkeeper && curRecDepth < 0.93f)
                {
                    var through = LeadPoint(rec, ballPos, TeamAIAction.ThroughPass, attackDir, pitch);
                    float dist = TeamAIMath.FlatDistance(ballPos, through);
                    if (dist > 8f && dist < MaxGroundPass)
                    {
                        float tBall = Model.GroundPassTimeTo(dist, rec.BallControl);
                        float tRec = TeamAIMath.TimeToIntercept(rec, through, 0.15f);
                        if (tRec <= tBall + 0.5f)
                            Consider(world, ownerIndex, j, through, TeamAIAction.ThroughPass, dist, false, owner, sign, ownerDepth, pressure, diff, rng, highPressedInBuildup);
                    }
                }

                // Cross from wide areas to a runner in the box (near post, far post, cutback zone).
                if (crossZone && !offside && curRecDepth > 0.81f &&
                    TeamAIMath.Abs(rec.Position.X) < pitch.PenaltyAreaWidth * 0.5f + 1f)
                {
                    var goal = TeamAIMath.OpponentGoal(sign, pitch);
                    var spot = rec.Position + TeamAIMath.FlatDirection(rec.Position, goal) * 1.3f;
                    float dist = TeamAIMath.FlatDistance(ballPos, spot);
                    if (dist < 46f)
                        Consider(world, ownerIndex, j, spot, TeamAIAction.Cross, dist, true, owner, sign, ownerDepth, pressure, diff, rng, highPressedInBuildup);
                }
            }

            // ---- Shot ----
            bool shotAllowed = !ctx.IsGoalkeeper && ownerDepth > 0.60f &&
                               (!ctx.SetPiece || ctx.MatchPhase == TeamAIMatchPhase.Penalty || ctx.MatchPhase == TeamAIMatchPhase.FreeKick);
            if (shotAllowed) EvaluateShot(world, ownerIndex, sign, diff, rng);

            // ---- Carry ----
            bool carryAllowed = !ctx.IsGoalkeeper && !ctx.SetPiece;
            if (carryAllowed) EvaluateCarry(world, ownerIndex, sign, ownerDepth, pressure, diff, rng);

            // ---- Choose ----
            TeamAIOption best = LastBestPass;
            if (LastShot.Score > best.Score) best = LastShot;
            if (LastCarry.Score > best.Score) best = LastCarry;

            // Occasional authentic 1v1 skill move by technical attackers in isolated final-third duels (~14-18/90m).
            SkillMoveKind chosenSkill = SkillMoveKind.None;
            if (carryAllowed && ownerDepth > 0.56f && owner.Dribbling >= 0.68f &&
                pressure > 1.35f && pressure < 3.4f &&
                best.Intent == TeamAIIntent.Carry && world.Time >= _skillCooldownUntil &&
                rng.NextFloat() < (0.07f + 0.07f * diff.Theta))
            {
                float r = rng.NextFloat();
                if (r < 0.26f) chosenSkill = SkillMoveKind.BodyFeint;
                else if (r < 0.50f) chosenSkill = SkillMoveKind.BallRoll;
                else if (r < 0.72f) chosenSkill = SkillMoveKind.Stepover;
                else if (r < 0.88f) chosenSkill = SkillMoveKind.HeelChop;
                else chosenSkill = SkillMoveKind.DragBack;
                _skillCooldownUntil = world.Time + 24.0f;
                best = new TeamAIOption
                {
                    Action = TeamAIAction.SkillMove,
                    Intent = TeamAIIntent.Carry,
                    Target = LastCarry.Target,
                    TargetIndex = -1,
                    Score = LastCarry.Score,
                    Control = LastCarry.Control,
                    Risk = LastCarry.Risk,
                    Power = 0f
                };
            }

            // Clearance: deep, pressed and no good option.
            // The clearance goes to whichever channel (own side, middle, far side) the nearest opponent cannot block;
            // when every channel is blocked, a hoof only hands him the ball in front of goal, so keep it instead.
            SimVec3 clearTo = default;
            bool canClear = false;
            // Composure scales with difficulty and Directness: patient sides play out of pressure, direct/low-block sides clear earlier.
            float directClearBoost = TeamAIMath.Clamp01((Directness - 0.55f) / 0.35f);
            float clearDepthCap = 0.22f + 0.09f * directClearBoost;
            float clearPressRad = 2.5f + 1.5f * (1f - diff.Theta) + 1.4f * directClearBoost;
            float clearScoreCap = 0.15f - 0.15f * diff.Theta + 0.32f * directClearBoost;
            if (!ctx.SetPiece && ownerDepth < clearDepthCap && pressure < clearPressRad &&
                best.Score < clearScoreCap)
                canClear = PickClearance(world, team, ballPos, sign, out clearTo);
            bool keeping = false;
            if (canClear)
            {
                best = new TeamAIOption
                {
                    Action = TeamAIAction.LobPass, Intent = TeamAIIntent.Clear, Target = clearTo, TargetIndex = -1,
                    Score = best.Score, Power = 1f
                };
            }
            // Every kick would be smothered at the foot: keep the ball (turn away, or shield) until a lane opens.
            else if (!ctx.SetPiece && best.Action != TeamAIAction.None && best.Block > 0.6f * PressAwareness(diff.Theta))
            {
                keeping = true;
                if (LastCarry.Score > -998f && LastCarry.Risk < 0.85f) best = LastCarry;
                else
                {
                    best = new TeamAIOption
                    {
                        Action = ctx.IsGoalkeeper ? TeamAIAction.None : TeamAIAction.Shield,
                        Intent = ctx.IsGoalkeeper ? TeamAIIntent.GKDistribute : TeamAIIntent.Shield,
                        Target = ballPos, TargetIndex = -1, Score = best.Score
                    };
                }
            }
            // Shield or tight-pressure keep: tight pressure and not releasing — track KeepSeconds so the carrier
            // escalates to a pass or clearance instead of shielding/carrying forever under constant pressure.
            else if (!ctx.SetPiece && !ctx.IsGoalkeeper && pressure < 1.8f && (best.Score < 0.12f || best.Action == TeamAIAction.None))
            {
                keeping = true;
                if (best.Score < 0.12f)
                {
                    best = new TeamAIOption
                    {
                        Action = TeamAIAction.Shield, Intent = TeamAIIntent.Shield, Target = ballPos, TargetIndex = -1,
                        Score = best.Score
                    };
                }
            }
            // Stagnant carry/hold breaker: if a carrier holds/dribbles without gaining >= 8.4 m FORWARD progression
            // over > 4.2 s (eliminating lateral own-third pacing standoffs like Bus vs Possession!), force escalation!
            if (!ctx.SetPiece && best.Action == TeamAIAction.None)
            {
                if (owner.Id != _carryOwnerId || _carrySince < 0f || (ownerDepth - _carryStartDepth) >= 0.08f)
                {
                    _carryOwnerId = owner.Id;
                    _carrySince = world.Time;
                    _carryStartPos = owner.Position;
                    _carryStartDepth = ownerDepth;
                }
                else if (world.Time - _carrySince >= (ctx.IsGoalkeeper ? 2.8f : 3.6f))
                {
                    keeping = true;
                }
            }
            else
            {
                _carryOwnerId = -1;
                _carrySince = -1f;
            }
            if (best.Score <= -998f)
            {
                // Nothing evaluated (e.g. set piece with no receiver): hold the ball.
                best = new TeamAIOption { Action = TeamAIAction.None, Intent = TeamAIIntent.Carry, Target = ballPos, TargetIndex = -1 };
            }

            // Keeping the ball has a time limit (the keeper has his 6 s): against a presser who stays on him the
            // carrier would otherwise shield forever. Past the limit he turns into space if there is any, then plays
            // the least blocked pass (often back to the keeper) or a hopeful ball / clearance.
            if (keeping)
            {
                if (owner.Id != _keepOwnerId || _keepSince < 0f || world.Time - _keepLastSeen > KeepGap)
                {
                    _keepOwnerId = owner.Id;
                    _keepSince = world.Time;
                }
                _keepLastSeen = world.Time;
                KeepSeconds = world.Time - _keepSince;
                float limit = ctx.IsGoalkeeper ? 3.2f : KeepLimit(diff.Theta);
                if (world.IsBroadcastTempo && !ctx.IsGoalkeeper)
                    limit *= TeamAIMath.Lerp(0.55f, 1.0f, world.MatchLengthScale);
                if (KeepSeconds >= limit)
                    best = Escalate(world, team, ballPos, sign, ownerDepth, best, KeepSeconds - limit);
            }
            else
            {
                _keepSince = -1f;
                KeepSeconds = 0f;
            }

            LastChoice = best;
            ApplyOption(world, ownerIndex, best, diff, rng, ctx, ref cmd);
            cmd.SkillMove = best.Action == TeamAIAction.SkillMove ? chosenSkill : SkillMoveKind.None;
        }

        /// <summary>
        /// Where the sim's pass lead puts the ball for this receiver: his position plus his velocity times the ball's
        /// flight time (fixed point, 3 rounds), plus <see cref="TeamAIBallModel.ThroughLeadDistance"/> along his run
        /// (or the attack direction when he is standing) for a through ball.
        /// </summary>
        public SimVec3 LeadPoint(in TeamAIPlayer rec, SimVec3 from, TeamAIAction action, SimVec3 attackDir, PitchSpec pitch)
        {
            var vel = new SimVec3(rec.Velocity.X, 0f, rec.Velocity.Z);
            var extra = SimVec3.Zero;
            if (action == TeamAIAction.ThroughPass)
            {
                float sp = vel.Magnitude;
                extra = (sp > 1f ? vel / sp : attackDir) * Model.ThroughLeadDistance;
            }
            var p = rec.Position + extra;
            for (int k = 0; k < 3; k++)
            {
                float dist = TeamAIMath.FlatDistance(from, p);
                float t = action == TeamAIAction.LobPass ? Model.LobPassTime(dist)
                    : action == TeamAIAction.Cross ? Model.CrossTime(dist) : Model.GroundPassTimeTo(dist, rec.BallControl);
                p = rec.Position + vel * t + extra;
            }
            return TeamAIMath.ClampToPitch(new SimVec3(p.X, 0f, p.Z), pitch, 6.2f);
        }

        /// <summary>
        /// Seconds a carrier keeps the ball (shielding, or carrying because every kick is blocked) before he forces
        /// the issue: 2.5 s at theta 0 down to 1.5 s at theta 1, since a strong side moves the ball on sooner.
        /// </summary>
        public static float KeepLimit(float theta) => TeamAIMath.Lerp(2.5f, 1.5f, TeamAIMath.Clamp01(theta));

        /// <summary>Seconds past <see cref="KeepLimit"/> during which a turn into space is still tried before a kick.</summary>
        public const float KeepTurnWindow = 0.8f;
        /// <summary>A gap (s) between keeping decisions longer than this starts a new keep.</summary>
        private const float KeepGap = 0.5f;

        private TeamAIOption Escalate(TeamAIWorld world, int team, SimVec3 ballPos, int sign, float ownerDepth,
            in TeamAIOption kept, float pastLimit)
        {
            // 1. Turn and carry into space, if a lane is genuinely open (and he is not already carrying).
            if (pastLimit < KeepTurnWindow && kept.Intent != TeamAIIntent.Carry && LastCarry.Score > -998f &&
                LastCarry.Control > 0.6f)
                return LastCarry;
            // 2. The least blocked pass, back to the keeper included.
            if (LastSafestPass.TargetIndex >= 0 && LastSafestPass.Block < 0.9f) return LastSafestPass;
            // 3. A hopeful ball forward (a clearance from deep), into the least blocked channel.
            float depth = TeamAIMath.Clamp(ownerDepth + 0.25f, 0.62f, 0.9f);
            PickClearance(world, team, ballPos, sign, out var to, depth);
            float dist = TeamAIMath.FlatDistance(ballPos, to);
            return new TeamAIOption
            {
                Action = TeamAIAction.LobPass, Intent = TeamAIIntent.Clear, Target = to, TargetIndex = -1,
                Score = kept.Score, Power = ownerDepth < 0.3f ? 1f : TeamAIMath.Clamp(dist / MaxLobPass, 0.4f, 1f)
            };
        }

        private static bool PickClearance(TeamAIWorld world, int team, SimVec3 ballPos, int sign, out SimVec3 clearTo,
            float depth = 0.62f)
        {
            var pitch = world.Pitch;
            float side = ballPos.X >= 0f ? 1f : -1f;
            float z = TeamAIMath.DepthToZ(depth, sign, pitch);
            clearTo = new SimVec3(side * pitch.HalfWidth * 0.42f, 0f, z);
            float bestBlock = BlockRisk(world, team, ballPos, TeamAIMath.FlatDirection(ballPos, clearTo), LobLaunchDelay);
            for (int k = 0; k < 2; k++)
            {
                var c = new SimVec3(k == 0 ? 0f : -side * pitch.HalfWidth * 0.42f, 0f, z);
                float b = BlockRisk(world, team, ballPos, TeamAIMath.FlatDirection(ballPos, c), LobLaunchDelay);
                if (b < bestBlock - 0.05f) { bestBlock = b; clearTo = c; }
            }
            return bestBlock < 0.5f;
        }

        private void Consider(TeamAIWorld world, int ownerIndex, int recIndex, SimVec3 target, TeamAIAction action,
            float dist, bool lofted, in TeamAIPlayer owner, int sign, float ownerDepth, float ownerPressNow, in TeamAIDifficulty diff,
            TeamAIRandom rng, bool highPressedInBuildup = false)
        {
            var pitch = world.Pitch;
            var from = TeamAIMath.Flat(world.Ball.Position);
            bool fromHands = owner.Role == TeamAIRole.GK && world.Ball.Position.Y > 0.5f;
            float block = BlockRisk(world, owner.Team, from, TeamAIMath.FlatDirection(from, target),
                lofted ? LobLaunchDelay : PassLaunchDelay, fromHands);
            // Reading the presser is a skill: a weak side half-ignores him and gets its kicks charged down.
            block *= PressAwareness(diff.Theta);
            // Fast prune: completely blocked pass when we already have a cleaner option & safer fallback.
            if (block > 0.88f && LastBestPass.Score > 0.25f && LastSafestPass.TargetIndex >= 0 && LastSafestPass.Block <= block && recIndex != _calledReceiver)
                return;
            // Ground passes arrive no faster than the receiver can take cleanly (TeamAIBallModel.GroundPassPower).
            float recControl = world.Players[recIndex].BallControl;
            float groundPower = lofted ? 0f : Model.GroundPassPower(dist, recControl);
            float tBall = action == TeamAIAction.Cross ? Model.CrossTime(dist)
                : lofted ? Model.LobPassTime(dist) : Model.GroundPassTime(dist, Model.ArrivalSpeedForPower(groundPower));
            float control = TeamAIPitchControl.Evaluate(world, owner.Team, target, tBall, ownerIndex);
            float launch = lofted ? 0f : Model.GroundLaunchSpeed(dist, Model.ArrivalSpeedForPower(groundPower));
            float risk = InterceptionRisk(world, owner.Team, from, target, tBall, lofted, NearPasserRadius, lofted ? null : Model, launch);
            if (block > risk) risk = block;
            float targetDepth = TeamAIMath.Depth(target.Z, sign, pitch);
            float progression = targetDepth - ownerDepth;
            float threat = Threat(target, sign, pitch);

            float technique = 0.6f + 0.4f * owner.Passing;
            float distPenalty = dist > 25f ? (dist - 25f) * 0.006f * (1.5f - owner.Passing) : 0f;
            float prog = progression > 0f ? ForwardProgressionWeight * progression : ProgressionWeight * progression;
            float directness = Directness;
            if (directness < 0.5f)
            {
                if (ownerDepth > FinalThirdDepth) directness = 0.5f + 1.0f * (0.5f - directness);
                else if (ownerDepth > PatientBuildUpDepth) directness = TeamAIMath.Lerp(directness, 0.5f, 0.5f);
            }
            float shortBroadcastU = world.IsBroadcastTempo ? TeamAIMath.Clamp01(1f - world.MatchLengthScale) : 0f;
            float baseRiskWeight = action == TeamAIAction.Cross ? CrossRiskWeight : RiskWeight;
            float riskWeight = baseRiskWeight * DirectRisk(directness) * TeamAIMath.Lerp(1.0f, ShortHalfRiskDiscount, shortBroadcastU);
            // Continuous patience vs directness risk & progression balance (zero threshold cliffs):
            // Keep Possession progressive & decisive (80-85% pass comp, 12-17 shots) rather than 92% sterile sideways loops!
            float patience = TeamAIMath.Clamp01((0.50f - Directness) / 0.38f);
            float directPush = TeamAIMath.Clamp01((Directness - 0.50f) / 0.38f);
            if (ownerDepth < 0.52f)
                riskWeight *= 1f + 0.14f * patience - 0.18f * directPush;
            if (LeadProtection > 0f) riskWeight *= 1f + 0.42f * LeadProtection;
            if (progression > 0f) prog *= Ambition(diff.Theta) * DirectProgress(directness);
            float threatWeight = ThreatWeight;
            if (ChanceQuality > 0f && ownerDepth > FinalThirdDepth)
            {
                threatWeight *= 1f + 0.75f * ChanceQuality;
                // Cut-back: from near the byline, back to a team-mate arriving around the penalty spot.
                if (ownerDepth > 0.85f && progression < 0f && targetDepth > 0.80f && TeamAIMath.Abs(target.X) < 10f)
                    prog += 0.34f * ChanceQuality;
            }
            float score = control * (0.35f + threatWeight * threat) + prog - riskWeight * risk - 0.6f * block - distPenalty;
            // Short-half broadcast tempo forward/through/box bonuses (PR #79; zero effect on full 90-min matches).
            if (progression > 0f && shortBroadcastU > 0.01f && ownerDepth < 0.72f)
            {
                score += progression * ShortHalfForwardBonus * shortBroadcastU;
                if (action == TeamAIAction.ThroughPass && risk < 0.48f)
                    score += ShortHalfThroughBallBonus * shortBroadcastU;
                if (targetDepth >= 0.74f && risk < 0.42f)
                    score += ShortHalfBoxEntryPassBonus * shortBroadcastU * threat;
            }
            // Final-third penetration & balanced circulation: gently discourage sterile sideways recycling without
            // forcing reckless vertical box-spam; patient possession sides recycle in midfield while direct low-block
            // sides prioritize wide outlets over hitting central strikers to feet in their own half.
            if (ownerDepth > 0.54f && progression <= 0.02f && ownerPressNow > 2.0f && action != TeamAIAction.Cross && recIndex != _overlapRunnerIndex && recIndex != _calledReceiver)
                score -= 0.12f - 0.04f * patience;
            if (!lofted && dist < 13.5f && progression < 0.05f && ownerPressNow > 2.6f && !highPressedInBuildup && action != TeamAIAction.Cross && recIndex != _overlapRunnerIndex && recIndex != _calledReceiver)
                score -= 0.05f - 0.03f * patience;
            if (ownerDepth > 0.34f && progression > 0.10f && control > 0.38f && risk < 0.46f && _calledReceiver < 0)
                score += 0.12f + 0.06f * patience;
            if (ownerDepth > 0.44f && targetDepth > 0.72f && control > 0.38f && risk < 0.48f)
                score += 0.16f + 0.12f * patience;
            if (patience > 0.01f && ownerDepth < FinalThirdDepth && !lofted && control > 0.50f && risk < 0.42f)
            {
                if (progression >= 0.05f) score += 0.22f * patience;
                else if (ownerDepth >= 0.42f && progression >= -0.04f && dist >= 7.5f && dist <= 22f) score += 0.08f * patience;
                else if (highPressedInBuildup) score += 0.06f * patience;
            }
            // Gently curb sterile unpressured CB-CB / CB-GK own-third recycling (never when carrier has held > 1.2 s)
            // and reward crisp line-breaking progression out of BuildUp!
            if (!highPressedInBuildup && ownerDepth < 0.40f && progression <= 0.02f && ownerPressNow > 5.0f && KeepSeconds < 1.2f &&
                recIndex != _calledReceiver && recIndex != _overlapRunnerIndex &&
                (world.Players[recIndex].Role == TeamAIRole.CB || world.Players[recIndex].Role == TeamAIRole.GK))
                score -= 0.10f;
            if (!highPressedInBuildup && ownerDepth < 0.48f && progression > 0.08f && control > 0.45f && risk < 0.42f && _calledReceiver < 0)
                score += 0.30f;
            var recPlayer = world.Players[recIndex];
            var recRole = recPlayer.Role;
            // Direct / low-block regains in own half: route the first outlet pass wide (W/FB) before hammering central ST feet.
            if (directPush > 0.30f && ownerDepth < 0.48f && progression > 0.02f && control > 0.38f && risk < 0.48f)
            {
                if ((recRole == TeamAIRole.W || recRole == TeamAIRole.FB) && TeamAIMath.Abs(target.X) > 15f)
                    score += 0.20f * directPush;
                else if (recRole == TeamAIRole.ST && targetDepth < 0.58f && TeamAIMath.Abs(target.X) < 10f && action != TeamAIAction.ThroughPass)
                    score -= 0.14f * directPush;
            }
            // Space-weighted overlap / underlap release: when an overlapping FB is surging past the wide carrier,
            // discourage premature backward recycling while he closes, then reward releasing him into space ahead.
            bool geomOverlapNow = recRole == TeamAIRole.FB && TeamAIMath.Abs(from.X) > 5.0f &&
                                  recPlayer.Position.X * from.X > 0f && dist < 28f &&
                                  recPlayer.Velocity.Z * sign > 1.0f && targetDepth >= ownerDepth + 0.010f;
            if ((recIndex == _overlapRunnerIndex && targetDepth >= ownerDepth + 0.008f || geomOverlapNow) && !lofted && control > 0.14f && risk < 0.80f)
                score += 2.85f + 0.80f * control;
            else if (_overlapRunnerIndex >= 0 && recIndex != _overlapRunnerIndex && recIndex != _calledReceiver &&
                     progression <= 0.02f && ownerPressNow > 2.4f && KeepSeconds < 1.8f)
            {
                float ovlLag = (from.Z - world.Players[_overlapRunnerIndex].Position.Z) * sign;
                if (ovlLag > -1.0f && ovlLag < 15.0f) score -= 0.34f;
            }
            // Central pivot (DM) & between-the-lines #10 (AM/CM) progression hub (scaled by 1 - WingBias so WingPlay
            // still channels 58%+ through its wide wing-backs while Possession/HighPress progress through the central spine!).
            float centralHubScale = _calledReceiver >= 0 ? 0f : TeamAIMath.Clamp01(1f - WingBias);
            if (recRole == TeamAIRole.DM && TeamAIMath.Abs(target.X) < 15.5f && ownerDepth < 0.70f && !lofted && control > 0.46f && risk < 0.40f)
                score += 0.28f * centralHubScale;
            if ((recRole == TeamAIRole.AM || recRole == TeamAIRole.CM) && TeamAIMath.Abs(target.X) < 19.5f &&
                ownerDepth < 0.74f && progression > 0.02f && !lofted && control > 0.44f && risk < 0.42f)
                score += (recRole == TeamAIRole.AM && targetDepth > 0.48f ? 0.58f : 0.36f) * centralHubScale;
            // Reward incisive vertical through-balls onto shoulder-riding attackers (especially AM/CM/W -> lone ST in behind!).
            if (action == TeamAIAction.ThroughPass && (recRole == TeamAIRole.ST || recRole == TeamAIRole.W) &&
                targetDepth > 0.56f && progression > 0.07f && control > 0.24f && risk < 0.64f && _calledReceiver < 0)
            {
                bool stBursting = recRole == TeamAIRole.ST && recPlayer.Velocity.Z * sign > 2.2f;
                bool creatorToSt = recRole == TeamAIRole.ST && (owner.Role == TeamAIRole.AM || owner.Role == TeamAIRole.CM || owner.Role == TeamAIRole.W);
                score += creatorToSt ? (stBursting ? 0.66f : 0.54f) : (stBursting ? 0.44f : 0.32f);
            }
            // Route build-up and midfield progression through CBs/CMs/wide outlets instead of spamming passes into ST feet
            // (keeps Bus/4-4-2 ST feet-reception share realistic while rewarding FinalThird box service into ST!).
            if (recRole == TeamAIRole.ST && recIndex != _calledReceiver && ownerDepth < 0.62f && !lofted && action != TeamAIAction.ThroughPass)
                score -= (control < 0.72f ? 0.76f : 0.56f) + 0.30f * directPush;
            else if (recRole == TeamAIRole.ST && recIndex != _calledReceiver && ownerDepth < 0.70f && progression < 0.14f && !lofted && action != TeamAIAction.ThroughPass)
                score -= 0.40f;
            else if (recRole == TeamAIRole.ST && ownerDepth >= 0.60f && targetDepth >= 0.76f && control > 0.26f && risk < 0.58f && _calledReceiver < 0)
                score += 0.36f + 0.38f * patience;
            // Route first transition pass of deep direct sides (Counter/Bus) to wide outlets (W/FB) rather than central ST post-up.
            if (directPush > 0.35f && ownerDepth < 0.52f && (recRole == TeamAIRole.W || recRole == TeamAIRole.FB) && progression > 0.08f && control > 0.38f && risk < 0.48f)
                score += 0.34f * directPush;
            // Suppress unrealistic ST-to-ST lateral ping-pong passes without forward progression.
            if (owner.Role == TeamAIRole.ST && recRole == TeamAIRole.ST && progression < 0.08f)
                score -= 0.78f;
            if (LeadProtection > 0f && !lofted && control > 0.66f && risk < 0.24f)
                score += 0.16f * LeadProtection;
            // Backpass-loop breaker: penalize returning ball to exact same partner without forward progression.
            if (world.Players[recIndex].Id == _prevCarrierId && progression < 0.03f && !highPressedInBuildup)
                score -= 0.26f + 0.18f * _repeatPairCount;
            // Direct / low-block vertical release: moderate verticality so CounterAttack & ParkTheBus break purposefully
            // without turning every recovery into an unopposed 35-shot barrage.
            if (directPush > 0.01f && ownerDepth < 0.58f)
            {
                float busHoof = LeadProtection > 0f ? 0.14f * LeadProtection : 0f;
                if (progression > 0.14f) score += (0.34f + busHoof) * directPush * (lofted ? 1.25f : 1.0f);
                else if (progression <= 0.04f && !highPressedInBuildup) score -= 0.28f * directPush;
            }

            // WingPlay progression bias: reward moving the ball into open wide flank channels & delivering crosses into the box!
            if (WingBias > 0f && ownerDepth > 0.16f && TeamAIMath.Abs(target.X) > pitch.HalfWidth - 17.5f && control > 0.44f)
                score += WingBias * 0.64f;
            if (WingBias > 0.35f && action == TeamAIAction.Cross && control > 0.22f && risk < 0.62f)
                score += WingBias * 0.52f;
            // Central / half-space spine for Possession & HighPress in full 11v11 play: keep wide_channel_share <= 44%,
            // while NEVER penalizing passes to an active or geometric overlapping FB on the flank!
            if (WingBias < 0.25f && ownerDepth > 0.22f && world.PlayerCount >= 18 && _calledReceiver < 0)
            {
                float centralStrength = 1f - WingBias * 4f;
                if (TeamAIMath.Abs(target.X) < 15.2f && progression > 0.01f && control > 0.45f)
                    score += 0.34f * centralStrength;
                else if (TeamAIMath.Abs(target.X) > 15.8f && action != TeamAIAction.Cross &&
                         recIndex != _overlapRunnerIndex && !geomOverlapNow && recIndex != _calledReceiver && !highPressedInBuildup)
                    score -= 0.46f * centralStrength;
            }
            // Build-up switch of play: reward crisp cross-field switches in own half when weak-side CB/FB has space (>= 0.45 control).
            float latSpan = TeamAIMath.Abs(target.X - from.X);
            if (ownerDepth < 0.48f && latSpan > 18f && control >= 0.45f && risk < 0.42f)
                score += 0.72f;
            if (action != TeamAIAction.Cross && latSpan > 24f && !highPressedInBuildup && control < 0.68f && WingBias < 0.5f && ownerDepth >= 0.48f)
                score -= 0.14f;

            // Build-up under high press: reward GK recycling (+1 outlet), diagonal switches to the weak side,
            // and targeted direct balls to a forward/winger when short options are pressed.
            if (highPressedInBuildup)
            {
                if (recRole == TeamAIRole.GK && control > 0.58f && risk < 0.34f) score += 0.28f;
                float switchWidth = TeamAIMath.Abs(target.X - from.X);
                if (switchWidth > 16f && control > 0.40f && risk < 0.44f) score += 0.82f;
                if (lofted && (recRole == TeamAIRole.ST || recRole == TeamAIRole.W || recRole == TeamAIRole.FB) && progression > 0.16f && control > 0.32f)
                    score += 0.64f + 0.45f * Directness;
                // Penalize short risky passes into active pressing traps while keeping build-up realistically pressable (~4-7% turnover).
                if (!lofted && dist < 16f && risk > 0.24f) score -= 0.72f;
            }
            else if (owner.Role == TeamAIRole.GK && ownerDepth < 0.22f && !lofted && (recRole == TeamAIRole.CB || recRole == TeamAIRole.FB || recRole == TeamAIRole.DM))
            {
                // Organized build-up from the back: GK plays cleanly to split CBs, fullbacks, or dropping pivot.
                score += 0.16f * (1.2f - Directness);
            }

            float loftPenalty = (0.06f + 0.10f * (0.5f - TeamAIMath.Clamp01(directness))) * (1f - 0.75f * directPush);
            if (lofted) score -= loftPenalty; // harder to control; direct sides accept it
            // A lofted ball backwards or square gives the ball away for nothing; going back to the keeper is a reset.
            if (lofted && progression < 0.05f && action != TeamAIAction.Cross) score -= 0.25f;
            // Backpass safety (football fundamentals, PR #79): never aim a pass back to the keeper directly between the posts
            // on the goal line; lead him cleanly in front of the 6-yard box within easy reach so it never rolls for a corner.
            if (recRole == TeamAIRole.GK)
            {
                float safeZ = Math.Max(-pitch.HalfLength + 8.5f, Math.Min(pitch.HalfLength - 8.5f, target.Z));
                float safeX = target.X;
                if (TeamAIMath.Abs(safeX) < pitch.GoalWidth * 0.5f)
                {
                    float safeSide = from.X >= 0f ? 1f : -1f;
                    safeX = safeSide * (pitch.GoalWidth * 0.5f + 0.35f);
                }
                target = new SimVec3(safeX, 0f, safeZ);
            }
            // Prevent artificial GK-CB horseshoe loops (90 GK passes/90): only recycle to GK when genuinely pressed!
            if (recRole == TeamAIRole.GK && ownerPressNow > 3.5f) score -= 0.28f;
            else if (recRole == TeamAIRole.GK && ownerDepth > 0.25f && !highPressedInBuildup) score -= 0.14f;
            if (action == TeamAIAction.Cross) score += 0.10f + CrossBias * 0.65f + WingBias * 0.16f;
            score *= technique;
            score += rng.NextSigned() * diff.DecisionNoise;
            if (recIndex == _calledReceiver)
            {
                // A human teammate is calling for it: strongly prefer the requested kind of pass.
                bool kindMatches = _calledThrough ? action == TeamAIAction.ThroughPass : action != TeamAIAction.ThroughPass;
                score += kindMatches ? TeamAIUserDirectives.PassCallBonus : TeamAIUserDirectives.PassCallBonus * 0.5f;
            }

            bool bestSoFar = score > LastBestPass.Score;
            // Least blocked pass, ties (within 0.05) broken by score: the way out for a carrier kept too long.
            bool safest = block < LastSafestPass.Block - 0.05f ||
                          (block < LastSafestPass.Block + 0.05f && score > LastSafestPass.Score);
            if (bestSoFar || safest)
            {
                float power = action == TeamAIAction.LobPass ? TeamAIMath.Clamp(dist / MaxLobPass, 0.25f, 1f)
                    : action == TeamAIAction.Cross ? TeamAIMath.Clamp(dist / 45f, 0.35f, 1f)
                    : TeamAIMath.Clamp(groundPower * (1f + 0.28f * shortBroadcastU), 0.15f, 1f);
                var opt = new TeamAIOption
                {
                    Action = action, Intent = TeamAIIntent.Pass, Target = target, TargetIndex = recIndex,
                    Score = score, Control = control, Risk = risk, Power = power, Block = block
                };
                if (bestSoFar) LastBestPass = opt;
                if (safest) LastSafestPass = opt;
            }
        }

        /// <summary>
        /// Shot composure for the low end of the ladder: 0.55 at theta 0 rising to 1 at theta 0.5 and above. It scales the
        /// shot's utility (a weak side passes up half-chances) and how far toward the post it aims (a weak side puts it
        /// nearer the keeper). Professional and above are unaffected.
        /// </summary>
        public static float ShotComposure(float theta)
        {
            float baseC = TeamAIMath.Lerp(0.42f, 1.12f, TeamAIMath.Clamp01(theta));
            return theta > 0.92f ? baseC + (theta - 0.92f) * 1.75f : baseC;
        }

        private void EvaluateShot(TeamAIWorld world, int ownerIndex, int sign, in TeamAIDifficulty diff, TeamAIRandom rng)
        {
            var pitch = world.Pitch;
            var owner = world.Players[ownerIndex];
            var from = TeamAIMath.Flat(world.Ball.Position);
            var goal = TeamAIMath.OpponentGoal(sign, pitch);
            float dist = TeamAIMath.FlatDistance(from, goal);
            float shortU = world.IsBroadcastTempo ? TeamAIMath.Clamp01(1f - world.MatchLengthScale) : 0f;
            if (dist > 28.5f) return;
            float xg = ExpectedGoals(from, sign, pitch);
            if (xg < 0.042f && dist > 21.5f) return;

            // Blockers in the shooting cone, plus tight goal-side pressure inside 2.8 m on close-range efforts.
            float block = 0f;
            int bodiesInCone = 0;
            float gkX = goal.X;
            var players = world.Players;
            for (int i = 0; i < world.PlayerCount; i++)
            {
                if (!players[i].Active || players[i].Team == owner.Team) continue;
                if (players[i].Role == TeamAIRole.GK) { gkX = players[i].Position.X; continue; }
                float s = TeamAIMath.SegmentParam(from, goal, players[i].Position);
                if (s <= 0.015f || s >= 0.98f) continue;
                float lateral = TeamAIMath.DistanceToLine(from, goal, players[i].Position);
                float coneHalf = 0.85f + s * pitch.GoalWidth * 0.56f;
                if (lateral < coneHalf)
                {
                    bodiesInCone++;
                    block += (0.50f * (1f - lateral / coneHalf) + 0.14f) * (s < 0.35f ? 1f : 0.85f);
                }
                else if (dist <= 15.5f && s < 0.35f && TeamAIMath.FlatDistance(from, players[i].Position) < 2.8f)
                {
                    block += 0.24f;
                }
            }
            if (bodiesInCone >= 2) block += 0.15f * (bodiesInCone - 1);
            if (block > 0.96f) block = 0.96f;
            // Continuous MatchLengthScale tempo interpolation (0 at 2700s -> 1 at 360s); shot contestation and
            // style selectivity stay active at every shipped half length (no step discontinuity at 0.99).
            float shotDelay = TeamAIMath.Lerp(0.18f, ShotLaunchDelay, shortU);
            float atFoot = BlockRisk(world, owner.Team, from, TeamAIMath.FlatDirection(from, goal), shotDelay);
            float effAtFoot = atFoot * TeamAIMath.Lerp(0.62f, 0.92f, shortU);
            if (effAtFoot > block) block = effAtFoot;

            float composure = ShotComposure(diff.Theta);
            float xgUtil = SimMath.PowDeterministic(Math.Max(1e-5f, xg), 0.72f);
            float lengthShotScale = TeamAIMath.Lerp(0.088f, 0.78f, shortU);
            float boxFinishBoost = (dist <= 20.5f && xg >= 0.070f) ? TeamAIMath.Lerp(1.00f, ShortHalfBoxShotBoost, shortU) : TeamAIMath.Lerp(1.00f, ShortHalfShotBoost, shortU);
            // Edge-of-box & penalty-arc shot readiness (14-23 m) with smooth ForwardRuns scaling so attackers take
            // realistic contested looks instead of passing up every shot until an uncontested 6-yard tap-in.
            float fwdShootDrive = TeamAIMath.Clamp01((ForwardRuns - 0.12f) / 0.22f);
            float midOuter = TeamAIMath.Lerp(20.5f, 22.5f, shortU);
            float midMaxBlock = TeamAIMath.Lerp(0.48f, 0.56f, shortU);
            float midRangeBoost = (dist >= 13.5f && dist <= midOuter && block < midMaxBlock)
                ? TeamAIMath.Lerp(1.00f, TeamAIMath.Lerp(3.55f, 2.85f, shortU), fwdShootDrive)
                : 1.00f;
            if (LeadProtection > 0f) midRangeBoost = TeamAIMath.Lerp(midRangeBoost, 1.00f, TeamAIMath.Clamp01(LeadProtection));
            float score = xgUtil * (0.6f + 0.6f * owner.Shooting) * (1f - block) * (ShotWeight * lengthShotScale * boxFinishBoost * midRangeBoost) * composure;
            if (dist > midOuter) score *= 0.24f;
            // Balanced contested/open box finishing: deter heavily blocked shots without suppressing normal contested efforts.
            if (dist <= 15.5f && xg >= 0.25f && block < 0.05f) score += 0.26f * fwdShootDrive;
            if (dist <= 15.5f && block >= 0.08f) score *= TeamAIMath.Clamp(1.0f - 1.10f * block, 0.10f, 0.74f);
            if (dist <= 13.5f && block >= 0.06f) score *= 0.46f;
            // Patient possession sides take clean openings and value low-xG long shots slightly less than direct sides.
            if (ChanceQuality > 0.15f && dist <= 24.0f && block < 0.52f && LeadProtection <= 0f)
                score += TeamAIMath.Lerp(0.04f, 0.10f, shortU) * ChanceQuality;
            if (ChanceQuality > 0f && dist > 19.5f && xg < 0.24f)
                score *= 1f - TeamAIMath.Lerp(0.14f, 0.22f, shortU) * ChanceQuality * (1f - xg / 0.24f);
            // Smooth continuous selectivity ramp for direct low-block / counter sides (active at every half length).
            if (Directness > 0.60f && dist > 4.5f)
                score *= TeamAIMath.Lerp(1.0f, 0.46f, TeamAIMath.Clamp01((Directness - 0.60f) / 0.18f));
            // Ultra-deep low-commitment shapes refrain from speculative efforts while keeping genuine box chances live.
            if (fwdShootDrive < 0.99f && dist > 2.5f)
                score *= TeamAIMath.Lerp(0.18f, 1.00f, fwdShootDrive);
            // WingPlay box finishes inside 22 m get clean priority.
            if (WingBias > 0.30f && dist < 22.0f && block < 0.58f) score += TeamAIMath.Lerp(0.22f, 0.24f, shortU) * WingBias;
            // Defensive / lead-protecting sides refrain from speculative efforts that sacrifice shape (strong restraint).
            if (LeadProtection > 0f) score *= dist > 8.5f ? (1f - 0.90f * LeadProtection) : (1f - 0.68f * LeadProtection);
            score += rng.NextSigned() * diff.DecisionNoise;

            // Aim at the side with the bigger gap to the keeper; smooth MatchLengthScale post-inset interpolation.
            float cornerFrac = TeamAIMath.Clamp01((composure - 0.50f) / 0.65f);
            float postInset = TeamAIMath.Lerp(1.70f, ShortHalfPostInsetMetres, shortU);
            float hw = (pitch.GoalWidth * 0.5f - postInset) * TeamAIMath.Lerp(0.45f, 1f, cornerFrac);
            float side = (gkX - goal.X) > 0f ? -1f : 1f;
            if (TeamAIMath.Abs(gkX - goal.X) < 0.2f) side = from.X >= goal.X ? -1f : 1f; // far post
            var aim = new SimVec3(goal.X + side * hw, 0f, goal.Z);

            TeamAIAction action = TeamAIAction.Shoot;
            float power = dist <= 18.5f ? TeamAIMath.Lerp(0.85f, 0.90f, shortU) : 0.85f;
            bool angled = TeamAIMath.Abs(from.X - goal.X) > 4f;
            if (dist > 22f || block > 0.4f) { action = TeamAIAction.DrivenShot; power = 1f; }
            else if (dist <= 19.0f && block < 0.28f)
            {
                // Continuous shot type & power across all match lengths (no shortU > 0.01 step fork).
                if (angled && owner.Shooting > 0.55f)
                {
                    action = TeamAIAction.FinesseShot;
                    power = TeamAIMath.Lerp(0.74f, 0.82f, shortU);
                    aim = new SimVec3(goal.X + (from.X > goal.X ? -hw : hw), 0f, goal.Z);
                }
                else
                {
                    action = TeamAIAction.DrivenShot;
                    power = TeamAIMath.Lerp(0.88f, 0.94f, shortU);
                }
            }
            else if (dist > 10f && angled && owner.Shooting > 0.6f)
            {
                action = TeamAIAction.FinesseShot;
                power = TeamAIMath.Lerp(0.72f, 0.80f, shortU);
                aim = new SimVec3(goal.X + (from.X > goal.X ? -hw : hw), 0f, goal.Z); // far post
            }

            LastShot = new TeamAIOption
            {
                Action = action, Intent = TeamAIIntent.Shoot, Target = aim, TargetIndex = -1, Score = score,
                Control = xg, Risk = block, Power = power, Block = effAtFoot
            };
        }

        private void EvaluateCarry(TeamAIWorld world, int ownerIndex, int sign, float ownerDepth, float pressure,
            in TeamAIDifficulty diff, TeamAIRandom rng)
        {
            var pitch = world.Pitch;
            var owner = world.Players[ownerIndex];
            var from = TeamAIMath.Flat(world.Ball.Position);
            var attackDir = new SimVec3(0f, 0f, sign);
            // Under tight pressure also look sideways and back: turning away from the presser keeps the ball.
            int span = pressure < 3f ? 5 : 2;
            for (int k = -span; k <= span; k++)
            {
                var dir = TeamAIMath.RotateFlat(attackDir, k * 0.55f);
                // Keep carries 9.4 m off the touchline so wide dribbles turn infield instead of conceding excess throw-ins.
                var target = TeamAIMath.ClampToPitch(from + dir * 8f, pitch, CarryTouchlineMarginMetres);
                // Dribbling is slower than running: the carrier arrives later than a free runner would.
                float tCarrier = 8f / Math.Max(owner.MaxSpeed * (0.6f + 0.25f * owner.Dribbling), 0.5f);
                float tOpp = 999f;
                var players = world.Players;
                for (int i = 0; i < world.PlayerCount; i++)
                {
                    if (!players[i].Active || players[i].Team == owner.Team) continue;
                    // Fast squared-distance rejection: opponents > 22 m from the carrier cannot intercept an 8 m carry.
                    float ox = players[i].Position.X - from.X, oz = players[i].Position.Z - from.Z;
                    if (ox * ox + oz * oz > 484f) continue;
                    float t = TeamAIMath.TimeToIntercept(players[i], target, 0.3f);
                    if (t < tOpp) tOpp = t;
                    // Opponents right in the carry lane.
                    float s = TeamAIMath.SegmentParam(from, target, players[i].Position);
                    if (s > 0.05f && TeamAIMath.DistanceToLine(from, target, players[i].Position) < 1.5f && s < 0.99f)
                        tOpp = Math.Min(tOpp, 0.2f);
                }
                float control = TeamAIMath.Sigmoid(2.5f * (tOpp - tCarrier));
                float targetDepth = TeamAIMath.Depth(target.Z, sign, pitch);
                float dispossess = TeamAIMath.Sigmoid((2.5f - pressure) * 1.5f) * (1f - 0.5f * owner.Dribbling);
                float score = control * (0.36f + 2.5f * Threat(target, sign, pitch)) + 0.35f * (targetDepth - ownerDepth)
                              - 0.6f * dispossess;
                float shortCarryU = world.IsBroadcastTempo ? TeamAIMath.Clamp01(1f - world.MatchLengthScale) : 0f;
                // Discourage walking through a crowded penalty box uniformly at ALL match lengths (no < 0.99 step fork!).
                if (ownerDepth > 0.78f && pressure < 4.8f && targetDepth > ownerDepth)
                    score -= 0.22f;
                if (shortCarryU > 0.001f && control > 0.54f && targetDepth > ownerDepth)
                    score += ShortHalfCarryForwardBonus * shortCarryU * (targetDepth - ownerDepth);
                // Composed progressive carrying & scan-and-settle tempo in BuildUp/Progression when unpressed
                // (also pauses slightly on the flank while an overlapping/underlapping FB closes to passing level!).
                float carryPatience = TeamAIMath.Clamp01((0.52f - Directness) / 0.36f);
                if (ownerDepth < 0.68f && carryPatience > 0.01f && pressure > 2.6f && control > 0.52f && targetDepth >= ownerDepth)
                    score += 0.26f + 0.32f * carryPatience;
                else if (ownerDepth < 0.68f && carryPatience > 0.01f && pressure > 2.4f && control > 0.50f && targetDepth >= ownerDepth - 0.02f)
                    score += 0.22f * carryPatience;
                if (_overlapRunnerIndex >= 0 && pressure > 2.4f && control > 0.45f && ownerDepth > 0.46f && KeepSeconds < 1.8f)
                {
                    float runnerLag = (from.Z - players[_overlapRunnerIndex].Position.Z) * sign;
                    if (runnerLag > -1.0f && runnerLag < 15.0f && targetDepth >= ownerDepth - 0.02f)
                    {
                        // Hold/carry slightly infield while the overlapping FB surges past outside the winger!
                        bool inwardCarry = (target.X - from.X) * (from.X >= 0f ? -1f : 1f) >= -0.5f;
                        score += inwardCarry ? 0.56f : 0.34f;
                    }
                }
                if (LeadProtection > 0f && control > 0.58f && pressure > 2.6f) score += 0.42f * LeadProtection;
                if (WingBias > 0.35f && TeamAIMath.Abs(target.X) > pitch.HalfWidth - 15f && control > 0.55f) score += 0.14f * WingBias;
                score += rng.NextSigned() * diff.DecisionNoise;
                if (score > LastCarry.Score)
                {
                    LastCarry = new TeamAIOption
                    {
                        Action = TeamAIAction.None, Intent = TeamAIIntent.Carry, Target = target, TargetIndex = -1,
                        Score = score, Control = control, Risk = dispossess, Power = 0f
                    };
                }
            }
        }

        internal static void ApplyOption(TeamAIWorld world, int ownerIndex, in TeamAIOption opt, in TeamAIDifficulty diff,
            TeamAIRandom rng, in TeamAIOnBallContext ctx, ref AIPlayerCommand cmd)
        {
            var owner = world.Players[ownerIndex];
            var ballPos = TeamAIMath.Flat(world.Ball.Position);
            cmd.Action = opt.Action;
            cmd.ActionTarget = opt.Target;
            cmd.TargetPlayerId = opt.TargetIndex >= 0 ? world.Players[opt.TargetIndex].Id : -1;
            cmd.Intent = ctx.IsGoalkeeper && opt.Intent == TeamAIIntent.Pass ? TeamAIIntent.GKDistribute : opt.Intent;

            if (opt.Action == TeamAIAction.None || opt.Action == TeamAIAction.Shield)
            {
                cmd.Power = 0f;
                cmd.Aim = SimVec3.Zero;
                if (opt.Intent == TeamAIIntent.Carry && !ctx.SetPiece && !ctx.IsGoalkeeper)
                {
                    cmd.MoveTarget = opt.Target;
                    cmd.MoveDirection = TeamAIMath.FlatDirection(owner.Position, opt.Target);
                    float shortCarryU = world.IsBroadcastTempo ? TeamAIMath.Clamp01(1f - world.MatchLengthScale) : 0f;
                    cmd.Sprint = opt.Control > TeamAIMath.Lerp(0.80f, 0.56f, shortCarryU) &&
                                 opt.Risk < TeamAIMath.Lerp(0.24f, 0.38f, shortCarryU);
                }
                else if (opt.Action == TeamAIAction.Shield)
                {
                    // Turn the back to the nearest opponent and hold the ball.
                    int opp = NearestOpponentIndex(world, owner.Team, ballPos);
                    var away = opp >= 0 ? TeamAIMath.FlatDirection(world.Players[opp].Position, owner.Position) : SimVec3.Zero;
                    cmd.MoveTarget = owner.Position + away * 1.0f;
                    cmd.MoveDirection = away;
                    cmd.Sprint = false;
                }
                else if (ctx.IsGoalkeeper && opt.Intent == TeamAIIntent.GKDistribute)
                {
                    // Keeper waiting to release: step away from the opponent standing on him, inside the box.
                    var pitch = world.Pitch;
                    int sign = world.AttackSign(owner.Team);
                    int opp = NearestOpponentIndex(world, owner.Team, ballPos);
                    var away = opp >= 0 ? TeamAIMath.FlatDirection(world.Players[opp].Position, owner.Position) : SimVec3.Zero;
                    var t = owner.Position + away * 2f;
                    float hw = pitch.PenaltyAreaWidth * 0.5f - 1.5f;
                    float depthM = TeamAIMath.Clamp((t.Z + sign * pitch.HalfLength) * sign, 1f, pitch.PenaltyAreaDepth - 1.5f);
                    t = new SimVec3(TeamAIMath.Clamp(t.X, -hw, hw), 0f, sign * (depthM - pitch.HalfLength));
                    cmd.MoveTarget = t;
                    cmd.MoveDirection = TeamAIMath.FlatDistance(owner.Position, t) > 0.3f ? TeamAIMath.FlatDirection(owner.Position, t) : SimVec3.Zero;
                    cmd.Sprint = false;
                }
                else
                {
                    cmd.MoveTarget = owner.Position;
                    cmd.MoveDirection = SimVec3.Zero;
                    cmd.Sprint = false;
                }
                return;
            }

            if (opt.Action == TeamAIAction.SkillMove)
            {
                cmd.Power = 0f;
                var dirSkill = TeamAIMath.FlatDirection(owner.Position, opt.Target);
                cmd.Aim = dirSkill.SqrMagnitude > 1e-6f ? dirSkill : owner.Facing;
                cmd.MoveTarget = opt.Target;
                cmd.MoveDirection = cmd.Aim;
                cmd.Sprint = false;
                return;
            }

            // Kicks: aim and power with skill-, difficulty-, pressure- and distance-scaled error
            // (preserves PR #79 short-half composure while matching PL 74-86% pass completion on full 90-min play).
            bool shot = opt.Action == TeamAIAction.Shoot || opt.Action == TeamAIAction.FinesseShot ||
                        opt.Action == TeamAIAction.DrivenShot;
            float skill = shot ? owner.Shooting : owner.Passing;
            float kickDist = TeamAIMath.FlatDistance(ballPos, opt.Target);
            int nearestOpp = ctx.SetPiece ? -1 : NearestOpponentIndex(world, owner.Team, ballPos);
            float oppDist = nearestOpp >= 0 ? TeamAIMath.FlatDistance(world.Players[nearestOpp].Position, ballPos) : 99f;
            float closingSpeed = 0f;
            if (nearestOpp >= 0 && oppDist < 8f && oppDist > 0.05f)
            {
                var toBall = TeamAIMath.FlatDirection(world.Players[nearestOpp].Position, ballPos);
                closingSpeed = Math.Max(0f, SimVec3.Dot(world.Players[nearestOpp].Velocity.Flat, toBall));
            }
            float pressFac = TeamAIMath.Clamp01((5.4f - oppDist) / 4.0f) + 0.32f * TeamAIMath.Clamp01(closingSpeed / 6.5f) * TeamAIMath.Clamp01((6.8f - oppDist) / 4.5f);
            float aimSd = diff.AimError * (1.4f - 0.8f * skill);
            float powerSd = diff.PowerError * (1.3f - 0.6f * skill);
            float shortU = world.IsBroadcastTempo ? TeamAIMath.Clamp01(1f - world.MatchLengthScale) : 0f;
            if (!ctx.SetPiece)
            {
                if (shot)
                {
                    // Continuous pressure + distance shot execution variance active at every half length;
                    // preserves Beginner..Ultimate accuracy ladder while gently tightening short-half composure.
                    float thetaGate = TeamAIMath.Clamp01((diff.Theta - 0.50f) / 0.17f);
                    float shortShotScale = TeamAIMath.Lerp(1.0f, TeamAIMath.Lerp(0.58f, 1.0f, world.MatchLengthScale), thetaGate * shortU);
                    aimSd = (aimSd + 0.048f + pressFac * 0.115f + TeamAIMath.Clamp01((kickDist - 9f) / 20f) * 0.052f) * shortShotScale;
                    powerSd += (0.060f + pressFac * 0.125f) * TeamAIMath.Lerp(1.0f, 0.78f, shortU);
                }
                else
                {
                    float distFac = TeamAIMath.Clamp01((kickDist - 10f) / 30f);
                    float recOppDist = NearestOpponentDistance(world, owner.Team, opt.Target);
                    float recPress = TeamAIMath.Clamp01((3.2f - recOppDist) / 2.6f) * world.MatchLengthScale;
                    float typeErr = (opt.Action == TeamAIAction.LobPass || opt.Action == TeamAIAction.ThroughPass || opt.Action == TeamAIAction.Cross) ? 0.072f : 0f;
                    // Continuous difficulty-scaled carrier + receiver pressure & distance pass variance at all match lengths.
                    float thetaPassScale = diff.Theta >= 0.96f
                        ? TeamAIMath.Lerp(0.76f, 0.14f, (diff.Theta - 0.96f) / 0.04f)
                        : TeamAIMath.Clamp(1.30f - 0.55f * diff.Theta, 0.74f, 1.30f);
                    float basePassSd = TeamAIMath.Lerp(0.048f, 0.054f, world.MatchLengthScale);
                    float pressPassSd = TeamAIMath.Lerp(0.185f, 0.235f, world.MatchLengthScale);
                    float distPassSd = TeamAIMath.Lerp(0.095f, 0.118f, world.MatchLengthScale);
                    aimSd += (basePassSd * (1.4f - 0.8f * skill) + pressFac * pressPassSd + recPress * 0.075f + distFac * distPassSd + typeErr) * thetaPassScale;
                    powerSd += (pressFac * TeamAIMath.Lerp(0.22f, 0.25f, world.MatchLengthScale) + recPress * 0.068f + distFac * 0.12f) * thetaPassScale;
                }
            }
            var dir = TeamAIMath.FlatDirection(ballPos, opt.Target);
            float aimErr = rng.NextGaussian() * aimSd;
            dir = TeamAIMath.RotateFlat(dir, aimErr);
            // Continuous physical reception-corridor check active at all match lengths: if the perturbed kick direction
            // misses the receiver's reception envelope at kickDist, release TargetPlayerId so the sim kicks along the
            // true perturbed vector (no artificial angle step jump).
            if (!shot && !ctx.SetPiece && cmd.TargetPlayerId >= 0)
            {
                int ownerSign = world.AttackSign(owner.Team);
                float passOwnerDepth = TeamAIMath.Depth(ballPos.Z, ownerSign, world.Pitch);
                bool deepBoxExit = opt.Intent == TeamAIIntent.Clear || (passOwnerDepth < 0.22f && opt.Action == TeamAIAction.LobPass);
                float envRadius = TeamAIMath.Lerp(1.55f, 1.15f, TeamAIMath.Clamp01(pressFac));
                float corridorRad = TeamAIMath.Clamp(envRadius / Math.Max(6.0f, kickDist), 0.055f, 0.155f);
                if (!deepBoxExit && Math.Abs(aimErr) > corridorRad)
                {
                    cmd.TargetPlayerId = -1;
                }
            }
            float power = opt.Power * (1f + rng.NextGaussian() * powerSd);
            cmd.Aim = dir;
            cmd.Power = TeamAIMath.Clamp01(power);
            cmd.MoveTarget = owner.Position;
            cmd.MoveDirection = SimVec3.Zero;
            cmd.Sprint = false;
        }

        public static float NearestOpponentDistance(TeamAIWorld world, int team, SimVec3 p)
        {
            int i = NearestOpponentIndex(world, team, p);
            return i >= 0 ? TeamAIMath.FlatDistance(world.Players[i].Position, p) : 999f;
        }

        public static int NearestOpponentIndex(TeamAIWorld world, int team, SimVec3 p)
        {
            int best = -1;
            float bd = float.MaxValue;
            for (int i = 0; i < world.PlayerCount; i++)
            {
                if (!world.Players[i].Active || world.Players[i].Team == team) continue;
                float d = TeamAIMath.FlatSqrDistance(world.Players[i].Position, p);
                if (d < bd) { bd = d; best = i; }
            }
            return best;
        }
    }
}
