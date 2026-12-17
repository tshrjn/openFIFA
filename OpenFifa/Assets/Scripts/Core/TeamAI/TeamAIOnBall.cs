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
        /// <summary>A human teammate is calling for the ball (see <see cref="CalledReceiver"/>).</summary>
        public bool HasCall;
        /// <summary>World index of the teammate calling for the ball; only read when <see cref="HasCall"/>.</summary>
        public int CalledReceiver;
        /// <summary>The caller asked for a through ball rather than to feet.</summary>
        public bool CalledThrough;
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
        private float _skillCooldownUntil = -100f;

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
        /// <summary>
        /// 0..1 final-third chance quality (patient sides, see <see cref="ChanceQualityFor"/>): in the final third the
        /// threat at the receiver counts up to 60% more, cut-backs from the byline earn a bonus, and low-xG shots are
        /// passed up for a better chance. 0 = neutral.
        /// </summary>
        public float ChanceQuality;

        /// <summary>Chance quality of a side from its directness: 0 at 0.5 and above, 1 at 0.25 and below.</summary>
        public static float ChanceQualityFor(float directness) => TeamAIMath.Clamp01((0.5f - directness) * 4f);

        /// <summary>Ball depth (0..1 from own goal) from which directness below neutral no longer holds passes back.</summary>
        public const float FinalThirdDepth = 0.62f;
        /// <summary>Ball depth up to which a patient side's low directness holds (its own build-up).</summary>
        public const float PatientBuildUpDepth = 0.4f;

        /// <summary>
        /// Multiplier on forward progress for a directness (1 at 0.5; 0.75 .. 1.25). The wider 0.6 .. 1.4 range made
        /// direct sides (long ball, counter, even park-the-bus) the strongest attacks in the game.
        /// </summary>
        public static float DirectProgress(float directness) => 0.75f + 0.5f * TeamAIMath.Clamp01(directness);
        /// <summary>Multiplier on interception risk for a directness (1 at 0.5; 1.2 .. 0.8).</summary>
        public static float DirectRisk(float directness) => 1.2f - 0.4f * TeamAIMath.Clamp01(directness);

        private int _calledReceiver = -1;
        private bool _calledThrough;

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
            return TeamAIMath.Lerp(0.74f, 1.20f, (float)Math.Pow(t, 1.25));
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
            int team = owner.Team;
            int sign = world.AttackSign(team);
            var pitch = world.Pitch;
            var ballPos = TeamAIMath.Flat(world.Ball.Position);
            var attackDir = new SimVec3(0f, 0f, sign);
            float ownerDepth = TeamAIMath.Depth(ballPos.Z, sign, pitch);
            float pressure = NearestOpponentDistance(world, team, ballPos);

            _calledReceiver = ctx.HasCall && ctx.CalledReceiver >= 0 && ctx.CalledReceiver != ownerIndex ? ctx.CalledReceiver : -1;
            _calledThrough = ctx.CalledThrough;
            LastBestPass = new TeamAIOption { Score = -999f, TargetIndex = -1 };
            LastShot = new TeamAIOption { Score = -999f, TargetIndex = -1 };
            LastCarry = new TeamAIOption { Score = -999f, TargetIndex = -1 };
            LastSafestPass = new TeamAIOption { Score = -999f, TargetIndex = -1, Block = 999f };

            // ---- Passes ----
            bool crossZone = ownerDepth > 0.76f && TeamAIMath.Abs(ballPos.X) > pitch.PenaltyAreaWidth * 0.5f - 2f;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                if (j == ownerIndex || !players[j].Active || players[j].Team != team) continue;
                var rec = players[j];
                float recDepth = TeamAIMath.Depth(rec.Position.Z, sign, pitch);
                // Attackers play aggressively on the shoulder of the last defender (realistic ~3.0-3.8 PL offsides/90).
                bool offside = recDepth > ctx.OffsideDepth - 0.001f && recDepth > 0.5f && !ctx.SetPiece;
                if (rec.Role == TeamAIRole.GK && ownerDepth > 0.45f) continue;

                // Passes are judged where the sim will send them: it leads the receiver along his run by the ball's real
                // flight time (MatchSim.PassLeadPoint / KickSolver.PassFlightTime), so a runner is found in space.
                if (!offside)
                {
                    var feet = LeadPoint(rec, ballPos, TeamAIAction.Pass, attackDir, pitch);
                    float dist = TeamAIMath.FlatDistance(ballPos, feet);
                    if (dist > 4f && dist < MaxGroundPass)
                        Consider(world, ownerIndex, j, feet, TeamAIAction.Pass, dist, false, owner, sign, ownerDepth, diff, rng);
                    var drop = LeadPoint(rec, ballPos, TeamAIAction.LobPass, attackDir, pitch);
                    float lobDist = TeamAIMath.FlatDistance(ballPos, drop);
                    if (lobDist > 16f && lobDist < MaxLobPass && !ctx.IsGoalkeeper)
                        Consider(world, ownerIndex, j, drop, TeamAIAction.LobPass, lobDist, true, owner, sign, ownerDepth, diff, rng);
                    if (ctx.IsGoalkeeper && lobDist > 25f && lobDist < MaxLobPass + 10f)
                        Consider(world, ownerIndex, j, drop, TeamAIAction.LobPass, lobDist, true, owner, sign, ownerDepth, diff, rng);
                }

                // Through ball into space for forward-minded players who are onside now.
                bool forwardRole = rec.Role == TeamAIRole.ST || rec.Role == TeamAIRole.W || rec.Role == TeamAIRole.AM ||
                                   (rec.Role == TeamAIRole.FB && phase != TeamAIPhase.BuildUp) ||
                                   (j == _calledReceiver && _calledThrough);
                if (!offside && forwardRole && recDepth > ownerDepth - 0.02f && !ctx.IsGoalkeeper && recDepth < 0.93f)
                {
                    var through = LeadPoint(rec, ballPos, TeamAIAction.ThroughPass, attackDir, pitch);
                    float dist = TeamAIMath.FlatDistance(ballPos, through);
                    if (dist > 8f && dist < MaxGroundPass)
                    {
                        float tBall = Model.GroundPassTimeTo(dist, rec.BallControl);
                        float tRec = TeamAIMath.TimeToIntercept(rec, through, 0.15f);
                        if (tRec <= tBall + 0.5f)
                            Consider(world, ownerIndex, j, through, TeamAIAction.ThroughPass, dist, false, owner, sign, ownerDepth, diff, rng);
                    }
                }

                // Cross from wide areas to a runner in the box.
                if (crossZone && !offside && recDepth > 0.83f &&
                    TeamAIMath.Abs(rec.Position.X) < pitch.PenaltyAreaWidth * 0.5f)
                {
                    var goal = TeamAIMath.OpponentGoal(sign, pitch);
                    var spot = rec.Position + TeamAIMath.FlatDirection(rec.Position, goal) * 1.5f;
                    float dist = TeamAIMath.FlatDistance(ballPos, spot);
                    if (dist < 45f)
                        Consider(world, ownerIndex, j, spot, TeamAIAction.Cross, dist, true, owner, sign, ownerDepth, diff, rng);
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
            // Composure scales with difficulty: a strong side plays out of pressure, a weak one hoofs it.
            if (!ctx.SetPiece && ownerDepth < 0.22f && pressure < 2.5f + 1.5f * (1f - diff.Theta) &&
                best.Score < 0.15f - 0.15f * diff.Theta)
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
                if (world.IsBroadcastTempo && world.MatchLengthScale < 0.99f && !ctx.IsGoalkeeper)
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
            float dist, bool lofted, in TeamAIPlayer owner, int sign, float ownerDepth, in TeamAIDifficulty diff, TeamAIRandom rng)
        {
            var pitch = world.Pitch;
            var from = TeamAIMath.Flat(world.Ball.Position);
            // Ground passes arrive no faster than the receiver can take cleanly (TeamAIBallModel.GroundPassPower).
            float recControl = world.Players[recIndex].BallControl;
            float groundPower = lofted ? 0f : Model.GroundPassPower(dist, recControl);
            float tBall = action == TeamAIAction.Cross ? Model.CrossTime(dist)
                : lofted ? Model.LobPassTime(dist) : Model.GroundPassTime(dist, Model.ArrivalSpeedForPower(groundPower));
            float control = TeamAIPitchControl.Evaluate(world, owner.Team, target, tBall, ownerIndex);
            float launch = lofted ? 0f : Model.GroundLaunchSpeed(dist, Model.ArrivalSpeedForPower(groundPower));
            float risk = InterceptionRisk(world, owner.Team, from, target, tBall, lofted, NearPasserRadius, lofted ? null : Model, launch);
            bool fromHands = owner.Role == TeamAIRole.GK && world.Ball.Position.Y > 0.5f;
            float block = BlockRisk(world, owner.Team, from, TeamAIMath.FlatDirection(from, target),
                lofted ? LobLaunchDelay : PassLaunchDelay, fromHands);
            // Reading the presser is a skill: a weak side half-ignores him and gets its kicks charged down.
            block *= PressAwareness(diff.Theta);
            if (block > risk) risk = block;
            float targetDepth = TeamAIMath.Depth(target.Z, sign, pitch);
            float progression = targetDepth - ownerDepth;
            float threat = Threat(target, sign, pitch);

            float technique = 0.6f + 0.4f * owner.Passing;
            float distPenalty = dist > 25f ? (dist - 25f) * 0.006f * (1.5f - owner.Passing) : 0f;
            // Gaining ground is worth more than losing it costs: a side that only weighs both the same recycles the
            // ball backwards against any screen in front of it.
            float prog = progression > 0f ? ForwardProgressionWeight * progression : ProgressionWeight * progression;
            // Ambition scales with difficulty: a strong side looks for the forward ball and accepts some lane risk to
            // play it; a weak one recycles sideways.
            // A patient side (directness below neutral) is patient in its own half only: through midfield it plays
            // like anyone else, and in the final third it plays for the chance it has worked, above neutral
            // (0.25 -> 0.8). Holding back everywhere made the possession style the least dangerous in the game.
            float directness = Directness;
            if (directness < 0.5f)
            {
                if (ownerDepth > FinalThirdDepth) directness = 0.5f + 1.2f * (0.5f - directness);
                else if (ownerDepth > PatientBuildUpDepth) directness = 0.5f;
            }
            float shortBroadcastU = (world.IsBroadcastTempo && world.MatchLengthScale < 0.99f) ? (1f - world.MatchLengthScale) : 0f;
            float baseRiskWeight = action == TeamAIAction.Cross ? CrossRiskWeight : RiskWeight;
            float riskWeight = baseRiskWeight * DirectRisk(directness) * TeamAIMath.Lerp(1.0f, ShortHalfRiskDiscount, shortBroadcastU);
            if (progression > 0f) prog *= Ambition(diff.Theta) * DirectProgress(directness);
            float threatWeight = ThreatWeight;
            if (ChanceQuality > 0f && ownerDepth > FinalThirdDepth)
            {
                threatWeight *= 1f + 0.6f * ChanceQuality;
                // Cut-back: from near the byline, back to a team-mate arriving around the penalty spot.
                if (ownerDepth > 0.88f && progression < 0f && targetDepth > 0.82f && TeamAIMath.Abs(target.X) < 9f)
                    prog += 0.2f * ChanceQuality;
            }
            float score = control * (0.35f + threatWeight * threat) + prog - riskWeight * risk - 0.6f * block - distPenalty;
            // Discourage endless <9.5m sideways ping-pong passes in favor of authentic Premier League progressive circulation.
            if (dist < 9.5f && progression < 0.02f && ownerDepth > 0.25f) score -= 0.14f;
            if (progression > 0f && shortBroadcastU > 0.01f && ownerDepth < 0.72f)
            {
                score += progression * ShortHalfForwardBonus * shortBroadcastU;
                if (action == TeamAIAction.ThroughPass && risk < 0.48f)
                    score += ShortHalfThroughBallBonus * shortBroadcastU;
                if (targetDepth >= 0.74f && risk < 0.42f)
                    score += ShortHalfBoxEntryPassBonus * shortBroadcastU * threat;
            }
            if (lofted) score -= 0.22f + 0.12f * (0.5f - TeamAIMath.Clamp01(directness)); // harder to control; direct sides accept it
            // A lofted ball backwards or square gives the ball away for nothing; going back to the keeper is a reset.
            if (lofted && progression < 0.05f && action != TeamAIAction.Cross) score -= 0.25f;
            // Backpass safety (football fundamentals): never aim a pass back to the keeper directly between the posts
            // on the goal line; lead him cleanly in front of the 6-yard box within easy reach so it never rolls for a corner.
            if (world.Players[recIndex].Role == TeamAIRole.GK)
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
            if (world.Players[recIndex].Role == TeamAIRole.GK && ownerDepth > 0.2f) score -= 0.12f;
            if (action == TeamAIAction.Cross) score += 0.05f + CrossBias;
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
            float shortU = (world.IsBroadcastTempo && world.MatchLengthScale < 0.99f) ? (1f - world.MatchLengthScale) : 0f;
            if (dist > 28.5f) return;
            float xg = ExpectedGoals(from, sign, pitch);
            if (xg < 0.045f && dist > 23.5f) return;

            // Blockers in the shooting cone, and the keeper's position to pick the aim side.
            float block = 0f;
            float gkX = goal.X;
            var players = world.Players;
            for (int i = 0; i < world.PlayerCount; i++)
            {
                if (!players[i].Active || players[i].Team == owner.Team) continue;
                if (players[i].Role == TeamAIRole.GK) { gkX = players[i].Position.X; continue; }
                float s = TeamAIMath.SegmentParam(from, goal, players[i].Position);
                if (s <= 0.02f || s >= 0.98f) continue;
                float lateral = TeamAIMath.DistanceToLine(from, goal, players[i].Position);
                float coneHalf = 0.6f + s * pitch.GoalWidth * 0.5f;
                // A defender near the shooter covers the whole cone; one near the goal only part of the target.
                if (lateral < coneHalf) block += (0.25f * (1f - lateral / coneHalf) + 0.05f) * (s < 0.3f ? 1f : 0.7f);
            }
            if (block > 0.9f) block = 0.9f;
            // A defender closing on the ball blocks the strike at the foot.
            float atFoot = BlockRisk(world, owner.Team, from, TeamAIMath.FlatDirection(from, goal), ShotLaunchDelay);
            if (atFoot > block) block = atFoot;

            float composure = ShotComposure(diff.Theta);
            // Concave xG utility models authentic Premier League shot distribution (~15-16m average shot distance,
            // ~0.11 xG/shot) so players strike open 16-24m looks instead of walking every attack into the 6-yard box.
            float xgUtil = (float)Math.Pow(Math.Max(0f, xg), 0.72);
            // Authentic length-normalized shooting cadence: RealLengthShotScale (0.365) paces 90-min (2700s) games
            // to Premier League volume (~27 shots/90m); shorter broadcast halves smoothly lift that 90-min suppression
            // toward 1.0 plus a calibrated <=2.5x priority on high-xG box finishes (<= 21.5m, xg >= 0.06).
            float realScale = world.IsBroadcastTempo ? RealLengthShotScale : 0.365f;
            float lengthShotScale = TeamAIMath.Lerp(realScale, 1.00f, shortU);
            float boxFinishBoost = (dist <= 20.5f && xg >= 0.070f) ? TeamAIMath.Lerp(1.00f, ShortHalfBoxShotBoost, shortU) : TeamAIMath.Lerp(1.00f, ShortHalfShotBoost, shortU);
            float midRangeBoost = (dist >= 14f && dist <= 24f) ? TeamAIMath.Lerp(MidRangeShotScale, 1.14f, shortU) : 1.00f;
            float score = xgUtil * (0.6f + 0.6f * owner.Shooting) * (1f - block) * (ShotWeight * lengthShotScale * boxFinishBoost * midRangeBoost) * composure;
            // A patient side passes up a long-range or tight-angle shot (xG under 0.3) for a better chance.
            if (ChanceQuality > 0f && xg < 0.3f) score *= 1f - 0.4f * ChanceQuality * (1f - xg / 0.3f);
            score += rng.NextSigned() * diff.DecisionNoise;

            // Aim at the side with the bigger gap to the keeper; full 90m keeps shots inside the goalframe
            // for realistic PL xG conversion while short 12-min halves aim sharper toward the corners for authentic match tempo.
            float cornerFrac = TeamAIMath.Clamp01((composure - 0.50f) / 0.65f);
            float realInset = world.IsBroadcastTempo ? 1.78f : 1.68f;
            float postInset = TeamAIMath.Lerp(realInset, ShortHalfPostInsetMetres, shortU);
            float hw = (pitch.GoalWidth * 0.5f - postInset) * TeamAIMath.Lerp(0.45f, 1f, cornerFrac);
            float side = (gkX - goal.X) > 0f ? -1f : 1f;
            if (TeamAIMath.Abs(gkX - goal.X) < 0.2f) side = from.X >= goal.X ? -1f : 1f; // far post
            var aim = new SimVec3(goal.X + side * hw, 0f, goal.Z);

            TeamAIAction action = TeamAIAction.Shoot;
            float power = (shortU > 0.01f && dist <= 18.5f) ? 0.90f : 0.85f;
            bool angled = TeamAIMath.Abs(from.X - goal.X) > 4f;
            if (dist > 22f || block > 0.4f) { action = TeamAIAction.DrivenShot; power = 1f; }
            else if (shortU > 0.01f && dist <= 19.0f && block < 0.28f)
            {
                // Clinical short-half box finishing: use authentic FinesseShot (angled) or DrivenShot (central) on open looks.
                if (angled)
                {
                    action = TeamAIAction.FinesseShot;
                    power = 0.82f;
                    aim = new SimVec3(goal.X + (from.X > goal.X ? -hw : hw), 0f, goal.Z);
                }
                else
                {
                    action = TeamAIAction.DrivenShot;
                    power = 0.94f;
                }
            }
            else if (dist > 10f && angled && owner.Shooting > 0.6f)
            {
                action = TeamAIAction.FinesseShot;
                power = (shortU > 0.01f) ? 0.80f : 0.72f;
                aim = new SimVec3(goal.X + (from.X > goal.X ? -hw : hw), 0f, goal.Z); // far post
            }

            LastShot = new TeamAIOption
            {
                Action = action, Intent = TeamAIIntent.Shoot, Target = aim, TargetIndex = -1, Score = score,
                Control = xg, Risk = block, Power = power, Block = atFoot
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
                float score = control * (0.3f + 2.5f * Threat(target, sign, pitch)) + 0.35f * (targetDepth - ownerDepth)
                              - 0.6f * dispossess;
                if (world.IsBroadcastTempo && world.MatchLengthScale < 0.99f && control > 0.54f && targetDepth > ownerDepth)
                    score += ShortHalfCarryForwardBonus * (1f - world.MatchLengthScale) * (targetDepth - ownerDepth);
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
                    bool shortTempoCarry = world.IsBroadcastTempo && world.MatchLengthScale < 0.99f;
                    cmd.Sprint = shortTempoCarry
                        ? (opt.Control > 0.56f && opt.Risk < 0.38f)
                        : (opt.Control > 0.80f && opt.Risk < 0.24f);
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

            // Kicks: aim and power with skill- and difficulty-scaled error.
            bool shot = opt.Action == TeamAIAction.Shoot || opt.Action == TeamAIAction.FinesseShot ||
                        opt.Action == TeamAIAction.DrivenShot;
            float skill = shot ? owner.Shooting : owner.Passing;
            float aimSd = diff.AimError * (1.4f - 0.8f * skill);
            if (shot && world.IsBroadcastTempo && world.MatchLengthScale < 0.99f)
            {
                // Preserve full shot-accuracy separation across Beginner/Amateur/Semi-Pro (Theta <= 0.50);
                // smoothly tighten composure only for Professional+ (Theta >= 0.67) on short broadcast halves.
                float thetaGate = TeamAIMath.Clamp01((diff.Theta - 0.50f) / 0.17f);
                aimSd *= TeamAIMath.Lerp(1.0f, TeamAIMath.Lerp(0.42f, 1.0f, world.MatchLengthScale), thetaGate);
            }
            var dir = TeamAIMath.FlatDirection(ballPos, opt.Target);
            dir = TeamAIMath.RotateFlat(dir, rng.NextGaussian() * aimSd);
            float power = opt.Power * (1f + rng.NextGaussian() * diff.PowerError * (1.3f - 0.6f * skill));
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
