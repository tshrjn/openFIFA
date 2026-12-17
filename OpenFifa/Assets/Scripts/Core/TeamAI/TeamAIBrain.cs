using System;

namespace OpenFifa.Core
{
    /// <summary>
    /// Team AI for one side: phase machine, formation anchors and per-player utility decisions
    /// (on-ball, off-ball attacking, defending, goalkeeper). Call Decide at ~10 Hz (TeamAIDirector does this).
    /// All working memory is preallocated; Decide allocates nothing.
    /// </summary>
    public sealed class TeamAIBrain
    {
        public const float FreeKickDistance = 9.15f;
        public const float HeavyTouchDistance = 1.6f;
        /// <summary>Highest ball an outfielder can play (m), for interception points.</summary>
        public const float InterceptHeight = 1.9f;
        /// <summary>
        /// Seconds added to the straight-line time to intercept when picking a loose-ball chase point: that model starts
        /// at top speed, real players accelerate and turn. Without it the chaser aims for the last point he could
        /// just reach and arrives late (seen in full-sim matches once ball prediction became exact).
        /// </summary>
        public const float ChaseAccelerationLag = 0.3f;
        /// <summary>Scale of the adjustment drift while the ball is dead (set-piece holders, routine runners).</summary>
        public const float SetPieceDriftScale = 0.6f;
        /// <summary>Team-mates holding shape keep at least this far (m) from our carrier: support comes from 8-15 m.</summary>
        public const float CarrierSpacing = 8f;
        /// <summary>Score bonus for keeping last tick's support spot (relative to the carrier).</summary>
        public const float SupportSpotStickiness = 0.25f;
        /// <summary>Score cost per metre between a supporter and a candidate support spot.</summary>
        public const float SupportTravelCost = 0.015f;
        /// <summary>Score cost of a support spot straight down a running carrier's line (within ~30 deg).</summary>
        public const float SupportLanePenalty = 0.4f;

        public readonly int Team;
        /// <summary>The team's instructions (user or roster). The brain plays <see cref="Effective"/>: these plus the manager's mentality.</summary>
        public TeamAITactics Tactics;
        /// <summary>Tactics in force this tick: <see cref="Tactics"/> shifted by the manager's mentality.</summary>
        public readonly TeamAITactics Effective = new TeamAITactics();
        /// <summary>In-match mentality changes from score and clock (off unless the session enables it).</summary>
        public readonly TeamAIManager Manager = new TeamAIManager();
        /// <summary>Seconds a counter-attack lasts after winning the ball (scaled by <see cref="TeamAITactics.CounterBoost"/>).</summary>
        public const float CounterWindow = 6f;
        /// <summary>The side won the ball recently and is breaking (see <see cref="TeamAITactics.CounterAttack"/>).</summary>
        public bool CounterActive { get; private set; }
        private float _regainTime = -100f;
        private bool _hadBall;
        /// <summary>Ball depth below which a counter-attack can start, and up to which a running one carries on.</summary>
        public const float CounterStartDepth = 0.78f;
        public const float CounterEndDepth = 0.82f;
        /// <summary>
        /// Rest defence: outfielders who stay behind the ball. A late midfield run, or an early overlap by a
        /// commit-everyone side, only goes if at least this many team-mates are still behind the ball.
        /// </summary>
        public const int RestDefenders = 3;
        private int _restBehind;

        private float _tacticDepthForBoxGuard = 0.5f;
        /// <summary>
        /// 0..1: how hard the side defends its box, from the tactic's own line depth (0 at Depth 0.5 or higher, 1 at
        /// Depth 0.1 or lower, after mentality — strictly decoupled from short-half tempo line-height shifts so
        /// defensive presets never lose box guarding on short halves).
        /// </summary>
        public float BoxGuard => TeamAIMath.Clamp01((0.5f - _tacticDepthForBoxGuard) * 2.5f);
        /// <summary>Ball depth (0..1 from our goal) inside which box defending switches on: about 30 m from goal.</summary>
        public const float BoxDefendDepth = 0.29f;
        /// <summary>Distance (m) in front of the ball, toward goal, of a lane-blocker's spot.</summary>
        public const float LaneBlockDistance = 2.2f;
        /// <summary>Box defenders this tick (up to two outfielders screening the shot lane), -1 when unused.</summary>
        private readonly int[] _laneBlockers = { -1, -1, -1 };
        private bool _boxDefending;
        private float _boxDepth;
        /// <summary>How much further out (fraction of the pitch) a fully deep side starts defending its box: it meets
        /// the carrier at the edge of its block (about 42 m out) instead of jockeying him back to the penalty area.</summary>
        public const float BoxEngageReach = 0.11f;

        /// <summary>
        /// 0..1: how hard a pressing side (PressingIntensity above 0.5) squeezes while it is in its high press or
        /// counter-press; 0 in every other phase and for neutral or passive sides. Drives tighter cover shadows on the
        /// nearest passing options (to intercept), a closer second presser and earlier tackles.
        /// </summary>
        public float PressSqueeze =>
            Phase == TeamAIPhase.HighPress || Phase == TeamAIPhase.CounterPress
                ? TeamAIMath.Clamp01((Effective.PressingIntensity - 0.5f) * 2f)
                : 0f;
        /// <summary>Cover-shadow point: this far from the ball toward the receiver (0.4), up to 0.75 at full squeeze.</summary>
        public const float ShadowFraction = 0.4f;
        public const float SqueezeShadowFraction = 0.75f;
        /// <summary>
        /// How much lower a win chance a squeezing presser accepts before tackling (at full squeeze). 0.12 gave the
        /// lowest PPDA but 1.8x the fouls of a balanced side; 0.045 with front-cone discipline keeps fouls clean and PPDA tight.
        /// </summary>
        /// <summary>Configurable tackle-threshold shift under maximum squeeze (strict front-cone clean challenges only).</summary>
        public float SqueezeTackleShift = 0.14f;
        public TeamAIDifficulty Difficulty { get; private set; }
        public readonly TeamAIRandom Rng;
        public readonly TeamAIPhaseMachine PhaseMachine = new TeamAIPhaseMachine();
        public readonly TeamAIOnBall OnBall = new TeamAIOnBall();
        /// <summary>Corner, penalty and near-box free-kick routines (planned while a restart is pending).</summary>
        public readonly TeamAISetPieces SetPieces = new TeamAISetPieces();
        /// <summary>This tick's sim-matched free-ball prediction (built when the ball is loose).</summary>
        /// <summary>
        /// This decision tick's free-ball trajectory. <see cref="TeamAIDirector"/> gives both brains the same instance,
        /// so it is integrated once per tick instead of once per team (Build is cached per time, ball state and model).
        /// </summary>
        public TeamAIBallTrajectory Trajectory { get; set; } = new TeamAIBallTrajectory();
        /// <summary>A set-piece routine is running this tick.</summary>
        public bool SetPieceRoutineActive { get; private set; }

        private TeamAIBallModel _ballModel = TeamAIBallModel.Default;

        /// <summary>Ball timing model; set it when the sim runs a non-default <see cref="BallSimConfig"/>.</summary>
        public TeamAIBallModel BallModel
        {
            get => _ballModel;
            set { _ballModel = value ?? TeamAIBallModel.Default; OnBall.Model = _ballModel; SetPieces.Model = _ballModel; }
        }
        /// <summary>Formation anchors by slot (0..10), world space.</summary>
        public readonly SimVec3[] Anchors = new SimVec3[TeamAIFormations.SlotCount];
        /// <summary>
        /// Velocity of each shape spot (m/s, flat): how fast the block slides with the ball. Holders get it as their move
        /// target's velocity so they flow with the shape (see <see cref="TeamAIShapeMotion"/>).
        /// </summary>
        public readonly SimVec3[] AnchorVelocities = new SimVec3[TeamAIFormations.SlotCount];
        /// <summary>Where shape holders actually stand: the anchors followed with a lag at the slide speed (see UpdateShapeSpots).</summary>
        public readonly SimVec3[] ShapeSpots = new SimVec3[TeamAIFormations.SlotCount];
        private bool _shapePrimed;
        private float _shapeLineZ;
        private float _shapeLineVel;

        public TeamAIPhase Phase => PhaseMachine.Phase;
        /// <summary>Our back-line depth (0..1 from our goal) this tick.</summary>
        public float BackLineDepth { get; private set; }
        /// <summary>Offside line our attackers must stay behind (0..1 from our goal).</summary>
        public float OffsideDepth { get; private set; }
        /// <summary>A press trigger is active (seen and past the reaction delay).</summary>
        public bool PressTriggerActive { get; private set; }
        /// <summary>A press trigger condition is true in the current world (before reaction delay).</summary>
        public bool PressTriggerSeen { get; private set; }
        public int PresserIndex { get; private set; } = -1;
        public int SecondPresserIndex { get; private set; } = -1;
        public int ChaserIndex { get; private set; } = -1;

        private float _triggerSince = -1f;
        private float _triggerLastSeen = -100f;
        private int _lastOwnerId = int.MinValue;
        private float _ownerSince;
        private float _prevOffsideDepth = -1f;
        private float _lineSpeed;
        private readonly bool[] _running = new bool[TeamAIWorld.MaxPlayers];
        private readonly float[] _runStart = new float[TeamAIWorld.MaxPlayers];
        /// <summary>Lateral target of each runner's run, fixed when the run starts (the gap he attacks).</summary>
        private readonly float[] _runX = new float[TeamAIWorld.MaxPlayers];
        private readonly float[] _checkUntil = new float[TeamAIWorld.MaxPlayers];
        private readonly float[] _checkCooldown = new float[TeamAIWorld.MaxPlayers];
        private readonly float[] _spinUntil = new float[TeamAIWorld.MaxPlayers];
        private readonly int[] _checkMarker = new int[TeamAIWorld.MaxPlayers];
        private readonly bool[] _checkResolved = new bool[TeamAIWorld.MaxPlayers];
        private readonly float[] _gapEvalAt = new float[TeamAIWorld.MaxPlayers];
        private readonly bool[] _userLine = new bool[TeamAIWorld.MaxPlayers];
        private readonly float[] _tackleCooldownUntil = new float[TeamAIWorld.MaxPlayers];
        /// <summary>Persistent tracker of each opponent runner (-1 none), and since when each opponent has been running at us.</summary>
        private readonly int[] _trackerOf = new int[TeamAIWorld.MaxPlayers];
        private readonly float[] _runnerSince = new float[TeamAIWorld.MaxPlayers];
        private bool _trackPrimed;
        /// <summary>A tracked runner is released below this goalward speed (m/s): hysteresis under <see cref="TrackRunnerSpeed"/>.</summary>
        public const float TrackReleaseSpeed = 3f;
        /// <summary>Seconds between re-picking the gap of a running runner.</summary>
        public const float GapRefresh = 0.5f;
        /// <summary>Opponent runner each of our midfielders is tracking this tick (-1 none).</summary>
        private readonly int[] _trackTarget = new int[TeamAIWorld.MaxPlayers];
        private readonly float[] _gapXs = new float[TeamAIWorld.MaxPlayers + 2];
        /// <summary>Movement behaviours (on by default; tests and A/B stats switch them off one at a time).</summary>
        public bool CheckRuns = true, GapRuns = true, TrackRunners = true;
        /// <summary>A forward this close (m) to a marker checks short or spins.</summary>
        public const float TightMarkDistance = 2.2f;
        /// <summary>Seconds a check run lasts, and the wait before the same player checks again.</summary>
        public const float CheckRunSeconds = 1.1f;
        public const float CheckRunCooldown = 4f;
        /// <summary>Goalward speed (m/s) at which an opponent in our half counts as a runner to track.</summary>
        public const float TrackRunnerSpeed = 4f;
        private readonly bool[] _oppTaken = new bool[TeamAIWorld.MaxPlayers];
        private readonly int[] _supporters = new int[2];
        private readonly SimVec3[] _supportOffset = new SimVec3[TeamAIWorld.MaxPlayers];
        private readonly int[] _supportOwner = new int[TeamAIWorld.MaxPlayers];
        private SimVec3 _firstSupportSpot;
        /// <summary>AI teammate making a run a human asked for this tick, -1 when none.</summary>
        public int DirectedRunnerIndex { get; private set; } = -1;
        /// <summary>AI teammate pressing because a human asked for it this tick, -1 when none.</summary>
        public int RequestedPresserIndex { get; private set; } = -1;

        public TeamAIBrain(int team, TeamAITactics tactics, float difficulty, ulong seed)
            : this(team, tactics, new TeamAIDifficulty(difficulty), seed) { }

        public TeamAIBrain(int team, TeamAITactics tactics, TeamAIDifficulty difficulty, ulong seed)
        {
            Team = team;
            Tactics = tactics ?? new TeamAITactics();
            Difficulty = difficulty;
            Rng = new TeamAIRandom(seed);
            for (int k = 0; k < _supportOwner.Length; k++) _supportOwner[k] = -1;
        }

        public void SetDifficulty(float theta) => Difficulty = new TeamAIDifficulty(theta);
        public void SetDifficulty(TeamAIDifficulty difficulty) => Difficulty = difficulty;

        /// <summary>
        /// Run one decision tick for this team and write commands for its players into `output`
        /// (indexed like world.Players). Other teams' entries are left untouched.
        /// </summary>
        public void Decide(TeamAIWorld world, TeamAIPitchControl pc, float dt, bool hasPossession, AIPlayerCommand[] output)
        {
            var pitch = world.Pitch;
            int sign = world.AttackSign(Team);
            var ball = TeamAIMath.Flat(world.Ball.Position);
            float ballDepth = TeamAIMath.Depth(ball.Z, sign, pitch);
            int ownerIndex = world.OwnerIndex;
            int ownerTeam = ownerIndex >= 0 ? world.Players[ownerIndex].Team : -1;

            if (world.Ball.OwnerId != _lastOwnerId)
            {
                _lastOwnerId = world.Ball.OwnerId;
                _ownerSince = world.Time;
            }

            // ---- Layer 0: manager (mentality from score and clock) ----
            Manager.Update(world, Team);
            TeamAIManager.Apply(Tactics, Manager.Current, Manager.Enabled ? Manager.StyleExecution : 1f, Effective);
            // Capture the tactic's own Depth before any short-half tempo line shift so BoxGuard is 100% invariant.
            _tacticDepthForBoxGuard = Effective.Depth;
            // Half-length broadcast tempo layer: short broadcast halves accelerate attacking transitions and
            // off-ball runs while calibrating pressing gently so tackles_won/ipm & fouls/ipm match full 90-min
            // rates within +/-20% (zero GK handicap, zero BoxGuard nerf; full 90-min 2700s is 100% untouched).
            float shortBroadcastU = (world.IsBroadcastTempo && world.MatchLengthScale < 0.99f)
                ? (1f - world.MatchLengthScale)
                : 0f;
            if (shortBroadcastU > 0.01f)
            {
                Effective.Directness = TeamAIMath.Clamp01(Effective.Directness + 0.18f * shortBroadcastU);
                Effective.ForwardRuns = TeamAIMath.Clamp01(Effective.ForwardRuns + 0.62f * shortBroadcastU);
                Effective.Depth = TeamAIMath.Clamp01(Effective.Depth + 0.10f * shortBroadcastU);
                Effective.Width = TeamAIMath.Clamp01(Effective.Width + 0.14f * shortBroadcastU);
                // Calibrate pressing gently (-0.19) to offset higher pass/run tempo on short halves so
                // tackles_won/ipm and fouls/ipm stay within +/-20% of real-length 2700s rates across 240/360/600s.
                Effective.PressingIntensity = TeamAIMath.Clamp01(Effective.PressingIntensity - 0.19f * shortBroadcastU);
            }

            // ---- Layer 1: team phase ----
            float nearest = NearestTeammateDistance(world, ball);
            PhaseMachine.Update(dt, Effective, hasPossession, ballDepth, nearest, world.MatchPhase, world.RestartTeam, Team);
            var phase = PhaseMachine.Phase;
            bool inPossession = TeamAIFormationShape.InPossession(phase);

            // ---- Transition: break at once after winning the ball in open play ----
            bool openPlay = world.MatchPhase == TeamAIMatchPhase.InPlay;
            if (hasPossession && !_hadBall && openPlay) _regainTime = world.Time;
            // A restart ends any break (our own free kick is a set piece, not a counter).
            if (!openPlay) _regainTime = -100f;
            _hadBall = hasPossession;
            float boost = Effective.CounterBoost + (shortBroadcastU > 0.01f ? 0.36f * shortBroadcastU : 0f);
            // Hysteresis on the depth limit: a break that reached 0.78 runs on to 0.82 instead of flickering at the edge.
            CounterActive = hasPossession && openPlay && boost > 0f && world.Time - _regainTime < CounterWindow * boost &&
                            ballDepth < (CounterActive ? CounterEndDepth : CounterStartDepth);
            _restBehind = CountBehindBall(world, ballDepth, ownerIndex, sign);
            OnBall.Directness = TeamAIMath.Clamp01(Effective.Directness + (CounterActive ? 0.25f * boost : 0f));
            OnBall.CrossBias = 0.3f * TeamAIMath.Clamp01((Effective.Width - 0.6f) * 2.5f);
            OnBall.ChanceQuality = TeamAIOnBall.ChanceQualityFor(Effective.Directness);

            // ---- Layer 2: formation anchors ----
            float line = TeamAIFormationShape.ComputeAnchors(phase, Effective, ball, sign, pitch, Anchors);
            if (!inPossession && ownerIndex >= 0 && ownerTeam != Team)
            {
                // Ball pressure rule: drop the line when the carrier is unpressured and facing our goal.
                float pressure = NearestTeammateDistance(world, ball);
                var facing = world.Players[ownerIndex].Facing;
                bool facingUs = facing.Z * -sign > 0.3f;
                if (pressure > 5f && facingUs) line = Math.Max(0.05f, line - 0.04f);
            }
            BackLineDepth = line;
            UpdateShapeSpots(world, phase, line, sign, dt);
            OffsideDepth = ComputeOffsideDepth(world, sign, ballDepth);
            // Speed of the offside line (m/s toward the opponent goal), for runners timing a run in behind it.
            _lineSpeed = _prevOffsideDepth >= 0f && dt > 1e-4f
                ? TeamAIMath.Clamp((OffsideDepth - _prevOffsideDepth) * 2f * pitch.HalfLength / dt, -9f, 9f)
                : 0f;
            _prevOffsideDepth = OffsideDepth;

            // ---- Press triggers (with reaction delay) ----
            bool trigger = !hasPossession && DetectPressTrigger(world, sign, ownerIndex, ownerTeam);
            PressTriggerSeen = trigger;
            if (trigger)
            {
                if (_triggerSince < 0f) _triggerSince = world.Time;
                _triggerLastSeen = world.Time;
            }
            else if (world.Time - _triggerLastSeen > 1.5f)
            {
                _triggerSince = -1f;
            }
            PressTriggerActive = _triggerSince >= 0f && world.Time - _triggerSince >= Difficulty.ReactionDelay;

            // ---- Ball chaser / receiver for loose balls ----
            if (ownerIndex < 0) Trajectory.Build(world, _ballModel);
            ChaserIndex = -1;
            SimVec3 chasePoint = ball;
            if (ownerIndex < 0) ChaserIndex = BestInterceptor(world, Team, out chasePoint);

            // ---- Pressers (out of possession) ----
            PresserIndex = -1;
            SecondPresserIndex = -1;
            RequestedPresserIndex = -1;
            if (!hasPossession && ownerIndex >= 0 && ownerTeam != Team)
            {
                SelectPressers(world, ball);
                if (world.Directives[Team].PressActive(world.Time)) ApplyPressRequest(world, ball);
            }

            // ---- Box defending (deep sides): screen the shot lane, double the carrier ----
            _laneBlockers[0] = -1;
            _laneBlockers[1] = -1;
            _laneBlockers[2] = -1;
            float guard = Difficulty.Theta >= 0.95f ? Math.Max(BoxGuard, 0.85f)
                : (Difficulty.Theta >= 0.86f ? Math.Max(BoxGuard, 0.30f) : BoxGuard);
            _boxDepth = BoxDefendDepth + BoxEngageReach * guard;
            // Deep/defensive blocks screen outside the area via BoxGuard; inside the penalty area (<0.18 depth = 18.9m)
            // every defending side naturally steps into the shot lane to contest close-range box finishes.
            bool inPenaltyBox = ballDepth < 0.18f;
            _boxDefending = !hasPossession && ownerIndex >= 0 && ownerTeam != Team &&
                            ((guard > 0f && ballDepth < _boxDepth) || inPenaltyBox);
            if (_boxDefending)
            {
                SelectLaneBlockers(world, ball, sign, guard >= 0.8f ? 3 : (guard >= 0.5f ? 2 : 1));
                // In the box the second man doubles up on the carrier instead of covering.
                if (SecondPresserIndex < 0 && guard >= 0.5f) SecondPresserIndex = NearestOutfielderExcept(world, ball, PresserIndex);
            }

            // ---- Track runners: a midfielder follows an opponent bursting into our half ----
            for (int k = 0; k < TeamAIWorld.MaxPlayers; k++) _trackTarget[k] = -1;
            if (TrackRunners && !hasPossession && ownerIndex >= 0 && ownerTeam != Team && world.MatchPhase == TeamAIMatchPhase.InPlay)
                AssignRunnerTrackers(world, sign, ownerIndex, ballDepth);
            else ReleaseAllTrackers();

            // ---- Human-directed run ----
            DirectedRunnerIndex = -1;
            if (hasPossession && ownerIndex >= 0 && ownerTeam == Team && world.Directives[Team].RunActive(world.Time))
                DirectedRunnerIndex = ResolveDirectedRunner(world, ownerIndex, sign);

            for (int i = 0; i < TeamAIWorld.MaxPlayers; i++) _oppTaken[i] = false;
            _supporters[0] = -1;
            _supporters[1] = -1;
            if (hasPossession && ownerIndex >= 0 && ownerTeam == Team)
            {
                SelectSupporters(world, ownerIndex);
                // The first supporter's spot is fixed before anyone moves, so the second one (whatever his index) avoids
                // this tick's spot, not last tick's.
                if (_supporters[0] >= 0)
                    _firstSupportSpot = FindSupportSpot(world, pc, _supporters[0], ownerIndex, AnchorFor(world.Players[_supporters[0]]),
                        world.AttackSign(Team), false);
            }

            int runners = 0;
            int overlappers = 0;
            bool setPiece = phase == TeamAIPhase.SetPieceFor || phase == TeamAIPhase.SetPieceAgainst;
            int taker = phase == TeamAIPhase.SetPieceFor && ownerIndex < 0 ? SetPieceTaker(world, ball) : -1;
            int routineTaker = ownerIndex >= 0 && ownerTeam == Team ? ownerIndex : taker;
            SetPieceRoutineActive = setPiece && SetPieces.Plan(world, Team, routineTaker, Rng, Difficulty);

            for (int i = 0; i < world.PlayerCount; i++)
            {
                ref var p = ref world.Players[i];
                if (p.Team != Team) continue;
                ref var cmd = ref output[i];
                cmd = AIPlayerCommand.Idle(p.Id, p.Position);
                cmd.LookAt = ball;
                cmd.FaceLookAt = true;
                if (!p.Active || p.HumanControlled) continue; // humans move themselves; the adapter ignores their command

                var anchor = AnchorFor(p);

                // On the ball.
                if (i == ownerIndex)
                {
                    DecideOnBall(world, i, phase, setPiece, ref cmd);
                    continue;
                }

                // Set piece taker walks to the ball.
                if (i == taker)
                {
                    SetMove(ref cmd, p, ball, false, TeamAIIntent.SetPieceTaker);
                    continue;
                }

                // Goalkeeper.
                if (p.Role == TeamAIRole.GK)
                {
                    if (SetPieceRoutineActive && SetPieces.Roles[i] == TeamAISetPieceRole.Goalkeeper)
                    {
                        SetMove(ref cmd, p, SetPieces.Targets[i], TeamAIMath.FlatDistance(p.Position, SetPieces.Targets[i]) > 10f,
                            TeamAIIntent.GKPosition);
                    }
                    else if (setPiece || (hasPossession && ownerIndex >= 0))
                    {
                        var gkPos = TeamAIGoalkeeper.PositionTarget(ball, sign, pitch, BackLineDepth);
                        SetMove(ref cmd, p, gkPos, false, TeamAIIntent.GKPosition);
                    }
                    else
                    {
                        TeamAIGoalkeeper.Decide(world, i, BackLineDepth, hasPossession, ownerIndex < 0 ? Trajectory : null,
                            _ballModel, _boxDefending ? 1f - 0.35f * BoxGuard : 1f, ref cmd);
                    }
                    continue;
                }

                if (SetPieceRoutineActive && SetPieces.Roles[i] != TeamAISetPieceRole.None)
                {
                    var t = SetPieces.Targets[i];
                    var role = SetPieces.Roles[i];
                    bool marker = role == TeamAISetPieceRole.Marker;
                    if (RoutineRoleDrifts(role, SetPieces.Kind))
                        SetHold(ref cmd, p, world, t, SimVec3.Zero, TeamAIMath.FlatDistance(p.Position, t) > 12f,
                            TeamAIIntent.HoldShape, false, false, SetPieceDriftScale);
                    else
                        SetMove(ref cmd, p, t, TeamAIMath.FlatDistance(p.Position, t) > 12f,
                            marker ? TeamAIIntent.Mark : TeamAIIntent.HoldShape);
                    if (marker && SetPieces.MarkIndex[i] >= 0) cmd.TargetPlayerId = world.Players[SetPieces.MarkIndex[i]].Id;
                    continue;
                }

                if (setPiece)
                {
                    DecideSetPiece(world, i, anchor, ball, sign, phase, ref cmd);
                    continue;
                }

                // Loose ball: the best interceptor goes for it.
                if (i == ChaserIndex)
                {
                    bool ours = world.Ball.LastTouchTeam == Team && hasPossession;
                    bool urgentChase = !ours || TeamAIMath.FlatDistance(p.Position, chasePoint) > 8.5f;
                    SetMoveTracking(ref cmd, p, chasePoint, world.Ball.Velocity, urgentChase, ours ? TeamAIIntent.Receive : TeamAIIntent.ChaseBall);
                    continue;
                }

                if (inPossession)
                    DecideAttackingOffBall(world, pc, i, anchor, ownerIndex, phase, sign, ref runners, ref overlappers, ref cmd);
                else
                    DecideDefending(world, i, anchor, ownerIndex, phase, sign, ref cmd);
            }
        }

        // ------------------------------------------------------------------ on ball

        private const float ShortHalfDwellScale = 0.10f;
        private const float CalmDwellHighThetaStart = 0.52f;
        private const float CalmDwellHighThetaSpan = 0.48f;
        private const float CalmDwellOpenSeconds = 3.55f;
        private const float CalmDwellMidSeconds = 1.25f;
        private const float NonExposedTacklePenaltyShort = 0.24f;
        private const float NonExposedTacklePenaltyFull = 0.34f;
        private const float OpenTackleCdLow = 9.0f;
        private const float OpenTackleCdHigh = 5.5f;
        private const float FullLengthTackleCdScale = 1.22f;

        private void DecideOnBall(TeamAIWorld world, int i, TeamAIPhase phase, bool setPiece, ref AIPlayerCommand cmd)
        {
            ref var p = ref world.Players[i];
            int sign = world.AttackSign(Team);
            float delayFloor = Difficulty.Theta >= 0.95f ? 0.06f : 0.18f;
            float delay = Math.Max(delayFloor, Difficulty.ReactionDelay * (1.3f - 0.6f * p.Reactions));
            if (world.IsBroadcastTempo && world.MatchLengthScale < 0.99f && !setPiece && p.Role != TeamAIRole.GK)
                delay *= TeamAIMath.Lerp(0.41f, 1.0f, world.MatchLengthScale);
            // Authentic football rhythm: match-length-aware build-up dwell so full 90-min halves have realistic
            // composed possession spells while short broadcast halves preserve crisp build-up and chance creation.
            if (!setPiece && !CounterActive && p.Role != TeamAIRole.GK && !world.Directives[Team].PassCallActive(world.Time))
            {
                float depth = TeamAIMath.Depth(p.Position.Z, sign, world.Pitch);
                float pressure = TeamAIOnBall.NearestOpponentDistance(world, Team, p.Position);
                float shortDwell = world.IsBroadcastTempo ? ShortHalfDwellScale : 0.02f;
                float lenScale = TeamAIMath.Lerp(shortDwell, 1.00f, world.MatchLengthScale);
                float highU = TeamAIMath.Clamp01((Difficulty.Theta - CalmDwellHighThetaStart) / CalmDwellHighThetaSpan);
                if (depth >= 0.28f && depth < 0.70f && pressure > 3.1f)
                {
                    float tempoScale = TeamAIMath.Lerp(1.05f, 0.05f, highU) * lenScale;
                    float calmDwell = CalmDwellOpenSeconds * (1f - 0.24f * Effective.Directness) * tempoScale;
                    if (calmDwell > delay) delay = calmDwell;
                }
                else if (depth >= 0.26f && depth < 0.62f && pressure > 2.2f)
                {
                    float tempoScale = TeamAIMath.Lerp(1.05f, 0.06f, highU) * lenScale;
                    float calmDwell = CalmDwellMidSeconds * (1f - 0.22f * Effective.Directness) * tempoScale;
                    if (calmDwell > delay) delay = calmDwell;
                }
            }
            if (world.Time - _ownerSince < delay)
            {
                // Still reacting / taking a composed touch: glide forward (and gently infield near touchlines) while protecting the ball.
                float inwardX = Math.Abs(p.Position.X) > world.Pitch.HalfWidth - 9.0f ? -Math.Sign(p.Position.X) * 2.8f : 0f;
                var ahead = TeamAIMath.ClampToPitch(p.Position + new SimVec3(inwardX, 0f, sign * 2.6f), world.Pitch, 4.2f);
                SetMove(ref cmd, p, setPiece ? p.Position : ahead, false, TeamAIIntent.Carry);
                return;
            }
            var ctx = new TeamAIOnBallContext
            {
                IsGoalkeeper = p.Role == TeamAIRole.GK,
                SetPiece = setPiece,
                MatchPhase = world.MatchPhase,
                OffsideDepth = OffsideDepth
            };
            if (setPiece && SetPieceRoutineActive)
            {
                var kind = SetPieces.Kind;
                bool ours = kind == TeamAISetPieceKind.CornerFor || kind == TeamAISetPieceKind.PenaltyFor ||
                            kind == TeamAISetPieceKind.FreeKickFor;
                if (ours)
                {
                    if (!SetPieces.ReadyToTake(world))
                    {
                        SetMove(ref cmd, p, p.Position, false, TeamAIIntent.SetPieceTaker);
                        return;
                    }
                    if (SetPieces.ChooseTakerOption(world, i, Difficulty, Rng, out var opt))
                    {
                        OnBall.LastChoice = opt;
                        TeamAIOnBall.ApplyOption(world, i, opt, Difficulty, Rng, ctx, ref cmd);
                        return;
                    }
                }
            }
            ref readonly var calls = ref world.Directives[Team];
            if (calls.PassCallActive(world.Time))
            {
                int caller = world.IndexOfId(calls.PassCallerId);
                if (caller >= 0 && caller != i && world.Players[caller].Team == Team && world.Players[caller].Active)
                {
                    ctx.HasCall = true;
                    ctx.CalledReceiver = caller;
                    ctx.CalledThrough = calls.PassCallThrough;
                }
            }
            OnBall.Decide(world, i, phase, Difficulty, Rng, ctx, ref cmd);
        }

        // ------------------------------------------------------------------ attacking off the ball

        private void DecideAttackingOffBall(TeamAIWorld world, TeamAIPitchControl pc, int i, SimVec3 anchor, int ownerIndex,
            TeamAIPhase phase, int sign, ref int runners, ref int overlappers, ref AIPlayerCommand cmd)
        {
            ref var p = ref world.Players[i];
            var pitch = world.Pitch;
            float onsideDepth = OffsideDepth - 0.008f;
            bool attacking = phase == TeamAIPhase.Progression || phase == TeamAIPhase.FinalThird || CounterActive;
            bool ownerOurs = ownerIndex >= 0 && world.Players[ownerIndex].Team == Team;
            float myDepth = TeamAIMath.Depth(p.Position.Z, sign, pitch);

            // A human asked for this run: go now, regardless of timing (the user owns the offside risk).
            if (i == DirectedRunnerIndex)
            {
                ref readonly var d = ref world.Directives[Team];
                runners++;
                _running[i] = true;
                _runStart[i] = world.Time;
                _runX[i] = d.RunHasTarget ? d.RunTarget.X : (GapRuns ? GapRunX(world, p, sign) : TeamAIMath.Lerp(p.Position.X, 0f, 0.3f));
                // A run the user aimed keeps the user's line to the end; an un-aimed call may re-pick its gap.
                _userLine[i] = d.RunHasTarget;
                _gapEvalAt[i] = world.Time;
                SimVec3 target;
                if (d.RunHasTarget)
                {
                    target = TeamAIMath.ClampToPitch(d.RunTarget, pitch, 1.5f);
                }
                else
                {
                    float targetDepth = Math.Min(Math.Max(OffsideDepth, myDepth) + 0.12f, 0.95f);
                    target = TeamAIMath.ClampToPitch(new SimVec3(_runX[i], 0f,
                        TeamAIMath.DepthToZ(targetDepth, sign, pitch)), pitch, 1.5f);
                }
                SetMoveTracking(ref cmd, p, target, d.RunHasTarget ? SimVec3.Zero : LineVelocity(sign), true,
                    TeamAIIntent.RunInBehind);
                return;
            }

            // A check run in progress carries on for its full length (it is not cut short by a run in behind).
            bool forwardRole = p.Role == TeamAIRole.ST || p.Role == TeamAIRole.W || p.Role == TeamAIRole.AM;
            if (CheckRuns && ownerOurs && forwardRole)
            {
                if (world.Time < _checkUntil[i])
                {
                    var o = world.Players[ownerIndex];
                    var spot = TeamAIMath.ClampToPitch(p.Position + TeamAIMath.FlatDirection(p.Position, o.Position) * 6f, pitch, 1.5f);
                    SetMove(ref cmd, p, spot, false, TeamAIIntent.CheckRun);
                    return;
                }
                if (!_checkResolved[i] && _checkUntil[i] > 0f)
                {
                    // Check over: spin in behind only if the marker came with him.
                    _checkResolved[i] = true;
                    int mk = _checkMarker[i];
                    if (mk >= 0 && world.Players[mk].Active &&
                        TeamAIMath.FlatDistance(world.Players[mk].Position, p.Position) < TightMarkDistance + 1f)
                        _spinUntil[i] = world.Time + 1.2f;
                }
            }

            // Run in behind, timed against the offside line.
            // Late runs from midfield join in when the team commits players forward (high ForwardRuns) in the final third.
            bool behindBall = myDepth < TeamAIMath.Depth(world.Ball.Position.Z, sign, pitch) - 0.02f;
            bool lateRunner = p.Role == TeamAIRole.CM && Effective.ForwardRuns >= 0.7f && phase == TeamAIPhase.FinalThird &&
                              (_running[i] || _restBehind - (behindBall ? 1 : 0) >= RestDefenders);
            bool shortAttackTempo = world.IsBroadcastTempo && world.MatchLengthScale < 0.99f;
            int maxRunners = Effective.MaxRunners + (shortAttackTempo ? 2 : 0);
            if (ownerOurs && attacking && runners < maxRunners &&
                (p.Role == TeamAIRole.ST || p.Role == TeamAIRole.W || p.Role == TeamAIRole.AM || lateRunner))
            {
                var owner = world.Players[ownerIndex];
                float ownerDepth = TeamAIMath.Depth(owner.Position.Z, sign, pitch);
                float ownerPressure = TeamAIOnBall.NearestOpponentDistance(world, Team, owner.Position);
                // The carrier can play the ball once no one is close enough to smother the kick (see TeamAIOnBall.BlockRisk);
                // waiting for a free carrier means a team pressed by one man never runs in behind.
                bool ownerHasTime = ownerPressure > TeamAIOnBall.BlockSafe + 0.6f && SimVec3.Dot(owner.Facing, new SimVec3(0f, 0f, sign)) > 0.2f;
                bool continuing = _running[i] && world.Time - _runStart[i] < 3f && myDepth < 0.96f;
                // On a counter the forwards go from deeper: anyone within reach of the line breaks.
                // A forward who has just checked short and been followed spins in behind from where he is.
                bool spinning = world.Time < _spinUntil[i];
                float lineWindow = (CounterActive || spinning || shortAttackTempo) ? 0.13f : 0.038f;
                bool nearLine = myDepth >= OffsideDepth - lineWindow && myDepth <= OffsideDepth - 0.001f;
                if (CounterActive && !ownerHasTime) ownerHasTime = ownerPressure > TeamAIOnBall.BlockSafe;
                bool spaceBehind = OffsideDepth < 0.9f;
                bool start = !continuing && ownerHasTime && nearLine && spaceBehind && ownerDepth < OffsideDepth &&
                             world.Time >= _checkUntil[i] && Rng.NextFloat() >= Difficulty.LapseChance;
                if (continuing || start)
                {
                    if (start)
                    {
                        _running[i] = true;
                        _runStart[i] = world.Time;
                        _runX[i] = GapRuns ? GapRunX(world, p, sign) : TeamAIMath.Lerp(p.Position.X, 0f, 0.3f);
                        _gapEvalAt[i] = world.Time;
                        _userLine[i] = false;
                    }
                    else if (GapRuns && !_userLine[i] && world.Time - _gapEvalAt[i] >= GapRefresh)
                    {
                        // The line moves: re-pick the gap, but only switch for a clearly better one (2 m).
                        float nx = GapRunX(world, p, sign);
                        if (TeamAIMath.Abs(nx - _runX[i]) > 2f) _runX[i] = nx;
                        _gapEvalAt[i] = world.Time;
                    }
                    if (start && behindBall) _restBehind--;
                    runners++;
                    float targetDepth = Math.Min(OffsideDepth + 0.12f, 0.95f);
                    // Into the gap he picked when the run started (between two defenders, or the channel outside one).
                    float x = _runX[i];
                    var target = TeamAIMath.ClampToPitch(new SimVec3(x, 0f, TeamAIMath.DepthToZ(targetDepth, sign, pitch)), pitch, 1.5f);
                    bool sprintRun = CounterActive || p.Role != TeamAIRole.ST || ownerDepth > (shortAttackTempo ? 0.42f : 0.65f);
                    SetMoveTracking(ref cmd, p, target, LineVelocity(sign), sprintRun, TeamAIIntent.RunInBehind);
                    return;
                }
            }
            _running[i] = false;

            // Check run: a tightly marked forward comes short toward the ball to receive to feet; if his marker follows,
            // he spins in behind afterwards (see spinning above).
            if (CheckRuns && ownerOurs && attacking && forwardRole && i != _supporters[0] && i != _supporters[1])
            {
                var owner = world.Players[ownerIndex];
                float toOwner = TeamAIMath.FlatDistance(p.Position, owner.Position);
                int marker = NearestOpponentIndex(world, p.Position, out float markDist);
                if (world.Time >= _checkCooldown[i] && toOwner > 12f && toOwner < 35f && markDist < TightMarkDistance &&
                    Rng.NextFloat() >= Difficulty.LapseChance)
                {
                    _checkUntil[i] = world.Time + CheckRunSeconds;
                    _checkCooldown[i] = world.Time + CheckRunCooldown;
                    _checkMarker[i] = marker;
                    _checkResolved[i] = false;
                    var spot = TeamAIMath.ClampToPitch(p.Position + TeamAIMath.FlatDirection(p.Position, owner.Position) * 6f, pitch, 1.5f);
                    SetMove(ref cmd, p, spot, false, TeamAIIntent.CheckRun);
                    return;
                }
            }

            // Support the ball carrier with an open angle.
            if (ownerOurs && (i == _supporters[0] || i == _supporters[1]))
            {
                var raw = i == _supporters[0] ? _firstSupportSpot : FindSupportSpot(world, pc, i, ownerIndex, anchor, sign, true);
                var spot = SpaceFromCarrier(world, ownerIndex, raw);
                // The spot is relative to the carrier: it moves with him, so the supporter keeps his 8-15 m distance
                // (and angle) while the carrier dribbles instead of being run onto.
                // Supporting players jog to their spot; only a long way off (a fast break) do they sprint.
                float sd = TeamAIMath.FlatDistance(p.Position, spot);
                bool midRole = p.Role == TeamAIRole.CM || p.Role == TeamAIRole.DM || p.Role == TeamAIRole.AM;
                float sprintDist = shortAttackTempo ? 5.5f : (midRole ? 7.5f : TeamAITempo.SupportSprintDistance);
                SetMove(ref cmd, p, spot, sd > sprintDist, TeamAIIntent.Support);
                float supSpd = TeamAITempo.SupportSpeed(sd, Difficulty.Theta);
                float minSup = shortAttackTempo ? 6.2f : (midRole && sd > 4.0f ? 4.9f : 0f);
                cmd.SpeedLimit = Math.Max(supSpd, minSup);
                return;
            }

            // Overlap: ball-side full-back runs outside a wide carrier in the opponent half.
            bool restOk = Effective.ForwardRuns < 0.75f || _restBehind - (behindBall ? 1 : 0) >= RestDefenders;
            if (ownerOurs && p.Role == TeamAIRole.FB && overlappers == 0 && attacking && Effective.ForwardRuns >= 0.25f && restOk)
            {
                var owner = world.Players[ownerIndex];
                float ownerDepth = TeamAIMath.Depth(owner.Position.Z, sign, pitch);
                bool sameSide = owner.Position.X * anchor.X > 0f && TeamAIMath.Abs(owner.Position.X) > 6f;
                bool carrierRole = owner.Role == TeamAIRole.W || owner.Role == TeamAIRole.CM || owner.Role == TeamAIRole.AM;
                if (sameSide && carrierRole && ownerDepth > (Effective.ForwardRuns >= 0.75f ? 0.4f : 0.5f))
                {
                    overlappers++;
                    if (behindBall) _restBehind--;
                    float side = anchor.X > 0f ? 1f : -1f;
                    float depth = Math.Min(ownerDepth + 0.1f, onsideDepth);
                    var target = new SimVec3(side * (pitch.HalfWidth - 3f), 0f, TeamAIMath.DepthToZ(depth, sign, pitch));
                    SetMove(ref cmd, p, target, TeamAIMath.FlatDistance(p.Position, target) > 9.0f, TeamAIIntent.Overlap);
                    return;
                }
            }

            // Wingers hold the width; everyone else holds the shape, staying onside.
            var shapeSpot = ShapeSpotFor(p);
            var t = shapeSpot;
            var intent = TeamAIIntent.HoldShape;
            if (p.Role == TeamAIRole.W)
            {
                t = new SimVec3((anchor.X >= 0f ? 1f : -1f) * (pitch.HalfWidth - 2.5f), 0f, shapeSpot.Z);
                intent = TeamAIIntent.HoldWidth;
            }
            float tDepth = TeamAIMath.Depth(t.Z, sign, pitch);
            if (tDepth > onsideDepth - 0.012f && tDepth > 0.5f)
                t = new SimVec3(t.X, 0f, TeamAIMath.DepthToZ(Math.Max(onsideDepth - 0.012f, 0.5f), sign, pitch)); // drift room
            bool isMid = p.Role == TeamAIRole.CM || p.Role == TeamAIRole.DM || p.Role == TeamAIRole.AM;
            float holdDist = TeamAIMath.FlatDistance(p.Position, t);
            SetHold(ref cmd, p, world, t, AnchorVelocityFor(p), holdDist > (isMid ? 9.5f : 15f), intent,
                false, intent == TeamAIIntent.HoldWidth, 1f, ownerOurs ? ownerIndex : -1);
            if (isMid && holdDist > 4.2f && cmd.SpeedLimit > 0f && cmd.SpeedLimit < 4.8f)
                cmd.SpeedLimit = 4.8f;
        }

        private SimVec3 FindSupportSpot(TeamAIWorld world, TeamAIPitchControl pc, int i, int ownerIndex, SimVec3 anchor,
            int sign, bool avoidFirst)
        {
            var pitch = world.Pitch;
            var owner = world.Players[ownerIndex];
            var from = TeamAIMath.Flat(owner.Position);
            float ownerDepth = TeamAIMath.Depth(from.Z, sign, pitch);
            var best = anchor;
            float bestScore = float.MinValue;
            var forward = new SimVec3(0f, 0f, sign);
            // Support comes from 8-15 m (a closed-down carrier gets the short 8 m outlet first). Closer than that a
            // supporter only brings his marker into the carrier's space; the second supporter takes a different line
            // (at least 50 deg round from the first, and 8 m from his spot).
            bool pressed = TeamAIOnBall.NearestOpponentDistance(world, Team, from) < 2.5f;
            var me = TeamAIMath.Flat(world.Players[i].Position);
            bool keep = _supportOwner[i] == world.Ball.OwnerId && world.Ball.OwnerId >= 0;
            var prevOffset = _supportOffset[i];
            var carrierVel = TeamAIMath.Flat(owner.Velocity);
            bool carrierRunning = carrierVel.SqrMagnitude > 4f;
            var carrierDir = carrierRunning ? carrierVel.Normalized : SimVec3.Zero;
            var firstDir = TeamAIMath.FlatDirection(from, _firstSupportSpot);
            for (int ring = 0; ring < 2; ring++)
            {
                float radius = ring == 0 ? (pressed ? 8f : 10f) : (pressed ? 12f : 15f);
                for (int k = 0; k < 8; k++)
                {
                    var dir = TeamAIMath.RotateFlat(forward, k * 0.785398f);
                    var c = TeamAIMath.ClampToPitch(from + dir * radius, pitch, 2f);
                    float cDepth = TeamAIMath.Depth(c.Z, sign, pitch);
                    if (cDepth > OffsideDepth - 0.008f && cDepth > 0.5f) continue;
                    if (avoidFirst && (TeamAIMath.FlatDistance(c, _firstSupportSpot) < 8f ||
                                       SimVec3.Dot(TeamAIMath.FlatDirection(from, c), firstDir) > 0.64f)) continue;
                    float control = pc.ControlAt(Team, c);
                    float lane = TeamAIOnBall.InterceptionRisk(world, Team, from, c,
                        _ballModel.GroundPassTime(radius), false);
                    float drift = TeamAIMath.FlatDistance(c, anchor);
                    float score = control + 0.8f * (cDepth - ownerDepth) - 0.7f * lane -
                                  0.02f * Math.Max(0f, drift - 10f);
                    score += Rng.NextSigned() * Difficulty.DecisionNoise * 0.5f;
                    // Commit to a line: a spot near the one picked last tick (relative to the carrier) is preferred, and
                    // spots on the far side of the carrier cost the trip. A supporter whose spot flips round the carrier
                    // every 0.1 s never gets out of his space.
                    if (keep && TeamAIMath.FlatDistance(c, from + prevOffset) < 4f) score += SupportSpotStickiness;
                    score -= SupportTravelCost * TeamAIMath.FlatDistance(c, me);
                    // Not in the carrier's running lane: he would dribble straight into his supporter.
                    if (carrierRunning && SimVec3.Dot(dir, carrierDir) > 0.85f) score -= SupportLanePenalty;
                    if (score > bestScore) { bestScore = score; best = c; }
                }
            }
            _supportOffset[i] = best - from;
            _supportOwner[i] = world.Ball.OwnerId;
            return best;
        }

        // ------------------------------------------------------------------ defending

        private void DecideDefending(TeamAIWorld world, int i, SimVec3 anchor, int ownerIndex, TeamAIPhase phase, int sign,
            ref AIPlayerCommand cmd)
        {
            ref var p = ref world.Players[i];
            var pitch = world.Pitch;
            var ball = TeamAIMath.Flat(world.Ball.Position);
            var ownGoal = TeamAIMath.OwnGoal(sign, pitch);
            float ballDepth = TeamAIMath.Depth(ball.Z, sign, pitch);
            bool oppHasBall = ownerIndex >= 0 && world.Players[ownerIndex].Team != Team;

            if (oppHasBall && (i == PresserIndex || i == SecondPresserIndex))
            {
                DecidePresser(world, i, anchor, ownerIndex, phase, sign, i == SecondPresserIndex, ref cmd);
                return;
            }

            // Box defending: a lane-blocker stands between the ball and the middle of the goal, on the carrier's line.
            if (_boxDefending && (i == _laneBlockers[0] || i == _laneBlockers[1] || i == _laneBlockers[2]))
            {
                var goalMid = TeamAIMath.OwnGoal(sign, pitch);
                var dir = TeamAIMath.FlatDirection(ball, goalMid);
                float dist = i == _laneBlockers[0] ? LaneBlockDistance : LaneBlockDistance + 3.5f;
                var spot = ball + dir * Math.Min(dist, TeamAIMath.FlatDistance(ball, goalMid) * 0.5f);
                // The second blocker covers the cut-back toward the penalty spot, the third the far-post side.
                if (i == _laneBlockers[1]) spot = new SimVec3(spot.X * 0.5f, 0f, spot.Z);
                if (i == _laneBlockers[2]) spot = new SimVec3(-spot.X * 0.3f, 0f, spot.Z);
                SetMoveTracking(ref cmd, p, spot, world.Players[ownerIndex].Velocity, TeamAIMath.FlatDistance(p.Position, spot) > 6f,
                    TeamAIIntent.CoverShadow);
                cmd.TargetPlayerId = world.Players[ownerIndex].Id;
                return;
            }

            // Track a runner bursting past our midfield: stay goal-side of him, at his pace.
            int run = _trackTarget[i];
            if (oppHasBall && run >= 0)
            {
                var rp = world.Players[run];
                var goalSideSpot = TeamAIMath.ClampToPitch(rp.Position + TeamAIMath.FlatDirection(rp.Position, ownGoal) * 1.5f, pitch, 0.5f);
                SetMoveTracking(ref cmd, p, goalSideSpot, rp.Velocity, TeamAIMath.FlatDistance(p.Position, goalSideSpot) > 7.5f, TeamAIIntent.Mark);
                cmd.TargetPlayerId = rp.Id;
                _oppTaken[run] = true;
                return;
            }

            // Recovery: players caught upfield of the ball sprint back to shape.
            if (phase == TeamAIPhase.Recovery || phase == TeamAIPhase.CounterPress)
            {
                float myDepth = TeamAIMath.Depth(p.Position.Z, sign, pitch);
                if (phase == TeamAIPhase.Recovery && myDepth > ballDepth + 0.03f && p.Role != TeamAIRole.ST)
                {
                    SetMove(ref cmd, p, anchor, TeamAIMath.FlatDistance(p.Position, anchor) > 9f, TeamAIIntent.Recover);
                    return;
                }
            }

            // Back line: hold one line, marking goal-side when an attacker is inside our zone.
            if (p.Role == TeamAIRole.CB || p.Role == TeamAIRole.FB)
            {
                float lineZ = TeamAIMath.DepthToZ(BackLineDepth, sign, pitch);
                var target = new SimVec3(anchor.X, 0f, lineZ);
                var intent = TeamAIIntent.KeepLine;
                var markVel = SimVec3.Zero;
                int opp = FindMarkTarget(world, anchor, sign, _boxDefending ? 11f + 5f * BoxGuard : 11f, BackLineDepth + 0.12f);
                if (opp >= 0)
                {
                    _oppTaken[opp] = true;
                    var op = world.Players[opp].Position;
                    float oppDepth = TeamAIMath.Depth(op.Z, sign, pitch);
                    float x = TeamAIMath.Lerp(anchor.X, op.X, 0.6f);
                    float depth = BackLineDepth;
                    if (oppDepth < BackLineDepth)
                    {
                        // Attacker already goal-side of the line: track him, goal-side.
                        // Goal-side marking tightens smoothly with tactical difficulty (zero stat buffs).
                        float baseMark = TeamAIMath.Lerp(2.15f, 1.05f, Difficulty.Theta);
                        var mark = op + TeamAIMath.FlatDirection(op, ownGoal) * (_boxDefending ? baseMark - 0.45f * BoxGuard : baseMark);
                        x = mark.X;
                        depth = TeamAIMath.Depth(mark.Z, sign, pitch);
                        intent = TeamAIIntent.Mark;
                    }
                    target = new SimVec3(x, 0f, TeamAIMath.DepthToZ(depth, sign, pitch));
                    markVel = intent == TeamAIIntent.Mark ? world.Players[opp].Velocity : SimVec3.Zero;
                }
                if (opp >= 0)
                {
                    var markTarget = TeamAIMath.ClampToPitch(target, pitch, 0.5f);
                    SetMoveTracking(ref cmd, p, markTarget, markVel, false, intent);
                    cmd.TargetPlayerId = world.Players[opp].Id;
                    if (intent == TeamAIIntent.KeepLine)
                    {
                        // Holding the line opposite a forward: line tempo (a goal-side Mark keeps full pace).
                        bool sp = false;
                        cmd.SpeedLimit = TeamAITempo.ShapeSpeed(world, Team, p, markTarget, SimVec3.Zero, Phase, Difficulty.Theta,
                            world.MatchPhase != TeamAIMatchPhase.InPlay, ref sp);
                    }
                }
                else
                {
                    // Nobody to pick up: hold the (smoothed) line, sliding with it and adjusting along it.
                    var spot = ShapeSpotFor(p);
                    var vel = AnchorVelocityFor(p);
                    SetHold(ref cmd, p, world, new SimVec3(spot.X, 0f, _shapeLineZ), new SimVec3(vel.X, 0f, _shapeLineVel), false,
                        intent, true, false);
                }
                return;
            }

            // Midfield: cut passing lanes (cover shadow) or mark in the low block.
            if (oppHasBall)
            {
                int opp = FindShadowTarget(world, anchor, ownerIndex, sign);
                if (opp >= 0)
                {
                    _oppTaken[opp] = true;
                    var op = world.Players[opp].Position;
                    float squeeze = PressSqueeze;
                    var shadow = ball + (op - ball) * TeamAIMath.Lerp(ShadowFraction, SqueezeShadowFraction, squeeze);
                    shadow = new SimVec3(shadow.X, 0f, shadow.Z);
                    if (TeamAIMath.FlatDistance(shadow, anchor) < 12f + 14f * squeeze)
                    {
                        cmd.TargetPlayerId = world.Players[opp].Id;
                        // The shadow point sits 40% of the way from the ball to the runner and moves with both.
                        // A pass in flight drags the point at 60% of its speed: shift with it at a jog, not a sprint.
                        var shadowVel = TeamAIShapeMotion.ClampSpeed(TeamAIMath.Flat(world.Ball.Velocity * 0.6f + world.Players[opp].Velocity * 0.4f),
                            TeamAITempo.MaxShadowSpeed);
                        float shd = TeamAIMath.FlatDistance(p.Position, shadow);
                        SetMoveTracking(ref cmd, p, shadow, shadowVel, shd > 15f, TeamAIIntent.CoverShadow);
                        cmd.SpeedLimit = TeamAITempo.CoverSpeed(shd, shadowVel.Magnitude, Difficulty.Theta);
                        return;
                    }
                }
            }

            // Strikers conserve sprint energy when ball is deep in own defensive half (real-world counter outlet discipline;
            // box-to-box midfielders cover the heavy vertical shuttling so Mid < Fwd < Def 90' stamina ordering emerges naturally).
            if (p.Role == TeamAIRole.ST && ballDepth < 0.45f)
            {
                var outletSpot = ShapeSpotFor(p);
                SetHold(ref cmd, p, world, outletSpot, AnchorVelocityFor(p), false, TeamAIIntent.HoldShape, false, false);
                return;
            }

            var holdSpot = ShapeSpotFor(p);
            SetHold(ref cmd, p, world, holdSpot, AnchorVelocityFor(p), TeamAIMath.FlatDistance(p.Position, holdSpot) > 15f,
                TeamAIIntent.HoldShape, false, false);
        }

        private void DecidePresser(TeamAIWorld world, int i, SimVec3 anchor, int ownerIndex, TeamAIPhase phase, int sign,
            bool second, ref AIPlayerCommand cmd)
        {
            ref var p = ref world.Players[i];
            var pitch = world.Pitch;
            var ball = TeamAIMath.Flat(world.Ball.Position);
            var owner = world.Players[ownerIndex];
            var ownGoal = TeamAIMath.OwnGoal(sign, pitch);
            var toGoal = TeamAIMath.FlatDirection(ball, ownGoal);
            float dist = TeamAIMath.FlatDistance(p.Position, ball);
            float ballDepth = TeamAIMath.Depth(ball.Z, sign, pitch);
            cmd.TargetPlayerId = owner.Id;

            bool pressAllowed;
            float aggression = Difficulty.PressAggression;
            float anchorToBall = TeamAIMath.FlatDistance(anchor, ball);
            switch (phase)
            {
                case TeamAIPhase.HighPress:
                case TeamAIPhase.CounterPress:
                    pressAllowed = true;
                    break;
                case TeamAIPhase.MidBlock:
                    pressAllowed = PressTriggerActive || anchorToBall < 5.2f * aggression;
                    break;
                case TeamAIPhase.LowBlock:
                    pressAllowed = PressTriggerActive && ballDepth < 0.4f || anchorToBall < 5f * aggression || ballDepth < 0.2f ||
                                   _boxDefending;
                    break;
                default:
                    pressAllowed = PressTriggerActive || dist < 6f;
                    break;
            }
            if (second && !PressTriggerActive && phase != TeamAIPhase.CounterPress && phase != TeamAIPhase.HighPress && !(Difficulty.Theta >= 0.75f && ballDepth < 0.65f))
                pressAllowed = false;
            if (i == RequestedPresserIndex)
            {
                // Teammate press asked for by a human: close down all the way, as the first presser would.
                pressAllowed = true;
                second = false;
            }

            if (!pressAllowed)
            {
                // Contain: sit goal-side of the ball inside our zone, no sprint.
                if (anchorToBall < 16f && !second)
                {
                    var contain = ball + toGoal * 4.5f;
                    SetMoveTracking(ref cmd, p, contain, owner.Velocity, false, TeamAIIntent.Jockey);
                    if (dist < 5.5f) { cmd.Action = TeamAIAction.Jockey; cmd.ActionTarget = ball; }
                }
                else
                {
                    SetHold(ref cmd, p, world, ShapeSpotFor(p), AnchorVelocityFor(p), false, TeamAIIntent.HoldShape, false, false);
                }
                return;
            }

            if (dist > 2.4f)
            {
                // Close down on a goal-side curve.
                var approach = ball + toGoal * (second ? 3f - 1.5f * PressSqueeze : 1.0f);
                SetMoveTracking(ref cmd, p, approach, owner.Velocity, true, TeamAIIntent.Press);
                // Slide: last-ditch, chasing a carrier who is getting away near our box.
                bool goalSideNow = SimVec3.Dot(p.Position - ball, toGoal) > 0f;
                float ownerSpeed = owner.Velocity.Flat.Magnitude;
                if (!second && !goalSideNow && dist < 3.0f && ballDepth < 0.28f && ownerSpeed > p.MaxSpeed * 0.78f &&
                    p.Defending > 0.60f && Rng.NextFloat() < p.Defending * 0.15f)
                {
                    cmd.Action = TeamAIAction.SlideTackle;
                    cmd.ActionTarget = ball;
                    cmd.Intent = TeamAIIntent.Tackle;
                }
                return;
            }

            // In tackling range: jockey first, commit to standing tackle only when predicted contact is within real reach.
            bool exposed = TeamAIMath.FlatDistance(ball, owner.Position) > 1.0f;
            bool heavyExposed = TeamAIMath.FlatDistance(ball, owner.Position) > 1.85f;
            bool facingAway = SimVec3.Dot(owner.Facing, toGoal) < -0.3f;
            bool goalSide = SimVec3.Dot(p.Position - ball, toGoal) > 0.08f;
            SimVec3 predBall = ball + owner.Velocity.Flat * 0.12f;
            SimVec3 predMe = p.Position + p.Velocity.Flat * 0.12f;
            float ballDist = TeamAIMath.FlatDistance(p.Position, ball);
            float predDist = TeamAIMath.FlatDistance(predMe, predBall);
            float reachLimit = heavyExposed ? 2.45f : (exposed ? 1.50f : 1.25f);
            float predLimit = heavyExposed ? 2.45f : (exposed ? 1.26f : 0.98f);
            float success = TackleWinChance(p, owner, ballDist) +
                            (exposed ? 0.1f : 0f) + (facingAway ? 0.05f : 0f);
            success += Rng.NextSigned() * Difficulty.DecisionNoise;
            bool offCooldown = world.Time >= _tackleCooldownUntil[i] || heavyExposed;
            bool inOwnBoxZone = ballDepth < 0.19f;
            float goalSideDot = SimVec3.Dot(p.Position - ball, toGoal);
            SimVec3 fromCarrier = (p.Position - owner.Position).Flat;
            float carrierApproachDot = fromCarrier.SqrMagnitude > 1e-4f
                ? SimVec3.Dot(owner.Facing, fromCarrier / fromCarrier.Magnitude)
                : 1f;
            // Authentic AI-side box caution & strict front-cone HighPress discipline: squeezing pressers only accept
            // an earlier tackle when cleanly in front of the carrier's facing cone (never lunging from side/behind).
            bool cleanGoalSide = inOwnBoxZone ? goalSideDot > 0.25f : goalSide;
            bool frontCleanForSqueeze = goalSideDot > 0.30f && carrierApproachDot > 0.25f;
            float zoneExtra = inOwnBoxZone ? 0.14f : 0.02f;
            float passiveContain = TeamAIMath.Clamp01((0.55f - Effective.PressingIntensity) * 2.0f);
            float squeezeShift = frontCleanForSqueeze ? SqueezeTackleShift * PressSqueeze : 0f;
            float nonExposedPen = world.IsBroadcastTempo
                ? NonExposedTacklePenaltyFull
                : TeamAIMath.Lerp(NonExposedTacklePenaltyShort, NonExposedTacklePenaltyFull, world.MatchLengthScale);
            float reqThreshold = TackleThreshold(Difficulty.Theta) - squeezeShift + 0.12f * passiveContain + zoneExtra + (heavyExposed ? 0.0f : (exposed ? 0.05f : nonExposedPen));
            if (offCooldown && cleanGoalSide && ballDist <= reachLimit && predDist <= predLimit && success > reqThreshold)
            {
                if (!heavyExposed)
                {
                    float sqCdScale = frontCleanForSqueeze ? (1f - 0.52f * PressSqueeze) : 1f;
                    float lenCdScale = world.IsBroadcastTempo
                        ? FullLengthTackleCdScale
                        : TeamAIMath.Lerp(1.0f, FullLengthTackleCdScale, world.MatchLengthScale);
                    float cd = inOwnBoxZone
                        ? TeamAIMath.Lerp(7.2f, 4.6f, Difficulty.Theta)
                        : TeamAIMath.Lerp(OpenTackleCdLow, OpenTackleCdHigh, Difficulty.Theta) * sqCdScale * lenCdScale * (1f + 0.65f * passiveContain);
                    _tackleCooldownUntil[i] = world.Time + cd;
                }
                SetMoveTracking(ref cmd, p, ball, owner.Velocity, false, TeamAIIntent.Tackle);
                cmd.Action = TeamAIAction.Tackle;
                cmd.ActionTarget = ball;
                return;
            }
            var jockey = ball + toGoal * 1.5f;
            SetMoveTracking(ref cmd, p, jockey, owner.Velocity, false, TeamAIIntent.Jockey);
            cmd.Action = TeamAIAction.Jockey;
            cmd.ActionTarget = ball;
        }

        /// <summary>
        /// Win chance of a standing tackle, mirroring the sim's resolution: skill gap on the 1-99 scale over 15, a 0.3
        /// base, part of the jockey bonus (the tackler jockeys into it), minus 0.8 x ball distance / 1.6 m range.
        /// </summary>
        public static float TackleWinChance(in TeamAIPlayer tackler, in TeamAIPlayer carrier, float ballDistance)
        {
            float z = (tackler.Defending - carrier.Dribbling) * 6.6f + 0.3f + 0.2f - 0.8f * ballDistance / 1.6f;
            return TeamAIMath.Sigmoid(z);
        }

        /// <summary>
        /// Win chance a presser needs before he commits to a tackle. A weak side jockeys and backs off; a strong side
        /// reads the touch and goes in (a missed tackle costs half a second, and the second presser covers).
        /// </summary>
        public static float TackleThreshold(float theta) => TeamAIMath.Lerp(0.66f, 0.32f, theta);

        /// <summary>
        /// Lateral target of a run in behind: the middle of the gap in the opponents' last line nearest to the runner
        /// (between two defenders, or the channel between the outermost defender and the touchline), so runs go
        /// through the line, not into a defender.
        /// </summary>
        private float GapRunX(TeamAIWorld world, in TeamAIPlayer runner, int sign)
        {
            var pitch = world.Pitch;
            int n = 0;
            float edge = pitch.HalfWidth - 4f;
            _gapXs[n++] = -edge;
            _gapXs[n++] = edge;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                var o = world.Players[j];
                if (!o.Active || o.Team == Team || o.Role == TeamAIRole.GK) continue;
                float d = TeamAIMath.Depth(o.Position.Z, sign, pitch);
                if (d < OffsideDepth - 0.08f || d > OffsideDepth + 0.04f) continue;
                if (n < _gapXs.Length) _gapXs[n++] = TeamAIMath.Clamp(o.Position.X, -edge, edge);
            }
            // Zero-alloc insertion sort (n <= 24) to avoid Array.Sort comparer/helper allocations on hot ticks.
            for (int i = 1; i < n; i++)
            {
                float key = _gapXs[i];
                int j = i - 1;
                while (j >= 0 && _gapXs[j] > key)
                {
                    _gapXs[j + 1] = _gapXs[j];
                    j--;
                }
                _gapXs[j + 1] = key;
            }
            float best = runner.Position.X, bestCost = float.MaxValue;
            for (int k = 0; k + 1 < n; k++)
            {
                float w = _gapXs[k + 1] - _gapXs[k];
                if (w < 4f) continue;
                float c = 0.5f * (_gapXs[k] + _gapXs[k + 1]);
                // Nearest gap, preferring wide-enough ones and (for central players) the ones nearer goal.
                float cost = TeamAIMath.Abs(c - runner.Position.X) - 0.5f * Math.Min(w, 14f);
                if (runner.Role == TeamAIRole.ST || runner.Role == TeamAIRole.AM) cost += 0.25f * TeamAIMath.Abs(c);
                if (cost < bestCost) { bestCost = cost; best = c; }
            }
            return best;
        }

        /// <summary>
        /// Runner tracking. An opponent in our half running at our goal faster than <see cref="TrackRunnerSpeed"/> for
        /// longer than our reaction delay, with none of our players (other than his tracker) within 3 m, gets the
        /// nearest midfield-line player (DM/CM/AM/W, within 15 m, not pressing or lane-blocking) as a tracker, who keeps
        /// him until he slows under <see cref="TrackReleaseSpeed"/>, gets deeper than our back line, or the tracker is
        /// needed elsewhere. At most one tracker (two from theta 0.6), none while the ball is near our box (the edge of
        /// the box stays covered for cut-backs), and a lapsing side misses some.
        /// </summary>
        private void AssignRunnerTrackers(TeamAIWorld world, int sign, int ownerIndex, float ballDepth)
        {
            var pitch = world.Pitch;
            if (!_trackPrimed) { ReleaseAllTrackers(); _trackPrimed = true; }
            int maxTrackers = Difficulty.Theta >= 0.6f ? 2 : 1;
            int active = 0;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                var o = world.Players[j];
                bool opp = o.Active && o.Team != Team && o.Role != TeamAIRole.GK && j != ownerIndex;
                float goalward = opp ? -o.Velocity.Z * sign : 0f;
                float depth = TeamAIMath.Depth(o.Position.Z, sign, pitch);
                if (!opp || goalward < TrackRunnerSpeed || depth > 0.5f) _runnerSince[j] = -1f;
                else if (_runnerSince[j] < 0f) _runnerSince[j] = world.Time;

                int t = _trackerOf[j];
                if (t >= 0)
                {
                    var m = world.Players[t];
                    bool keep = opp && goalward >= TrackReleaseSpeed && depth > BackLineDepth - 0.02f && m.Active &&
                                !m.HumanControlled && t != PresserIndex && t != SecondPresserIndex &&
                                !(_boxDefending && (t == _laneBlockers[0] || t == _laneBlockers[1] || t == _laneBlockers[2]));
                    if (keep) { _trackTarget[t] = j; active++; }
                    else _trackerOf[j] = -1;
                }
            }
            if (ballDepth < 0.3f || active >= maxTrackers) return;
            for (int j = 0; j < world.PlayerCount && active < maxTrackers; j++)
            {
                if (_trackerOf[j] >= 0 || _runnerSince[j] < 0f || world.Time - _runnerSince[j] < Difficulty.ReactionDelay) continue;
                var o = world.Players[j];
                // Same depth rule as the keep step: a runner already deeper than our back line is the back line's man.
                if (TeamAIMath.Depth(o.Position.Z, sign, pitch) <= BackLineDepth - 0.02f) continue;
                int best = -1;
                float bd = 15f;
                bool covered = false;
                for (int k = 0; k < world.PlayerCount; k++)
                {
                    var m = world.Players[k];
                    if (!m.Active || m.Team != Team || m.Role == TeamAIRole.GK || m.HumanControlled) continue;
                    float d = TeamAIMath.FlatDistance(m.Position, o.Position);
                    bool eligible = m.Role != TeamAIRole.CB && m.Role != TeamAIRole.FB && m.Role != TeamAIRole.ST &&
                                    k != PresserIndex && k != SecondPresserIndex && _trackTarget[k] < 0 &&
                                    !(_boxDefending && (k == _laneBlockers[0] || k == _laneBlockers[1] || k == _laneBlockers[2]));
                    // A midfielder right beside the runner takes him (he is the natural tracker); anyone else that close
                    // (a defender, a presser, a man already tracking) covers him already.
                    if (d < 3f && !eligible && _trackTarget[k] != j) { covered = true; break; }
                    if (!eligible) continue;
                    if (d < bd) { bd = d; best = k; }
                }
                if (covered || best < 0) continue;
                if (Rng.NextFloat() < Difficulty.LapseChance) { _runnerSince[j] = world.Time; continue; } // switched off: looks again later
                _trackerOf[j] = best;
                _trackTarget[best] = j;
                active++;
            }
        }

        private void ReleaseAllTrackers()
        {
            for (int k = 0; k < TeamAIWorld.MaxPlayers; k++) { _trackerOf[k] = -1; _runnerSince[k] = -1f; }
        }

        private int NearestOpponentIndex(TeamAIWorld world, SimVec3 p, out float dist)
        {
            int best = -1;
            dist = float.MaxValue;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                var o = world.Players[j];
                if (!o.Active || o.Team == Team) continue;
                float d = TeamAIMath.FlatDistance(o.Position, p);
                if (d < dist) { dist = d; best = j; }
            }
            return best;
        }

        /// <summary>Our active outfielders (not the carrier) more than 0.02 of the pitch behind the ball.</summary>
        private int CountBehindBall(TeamAIWorld world, float ballDepth, int ownerIndex, int sign)
        {
            int n = 0;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                ref readonly var o = ref world.Players[j];
                if (j == ownerIndex || !o.Active || o.Team != Team || o.Role == TeamAIRole.GK) continue;
                if (TeamAIMath.Depth(o.Position.Z, sign, world.Pitch) < ballDepth - 0.02f) n++;
            }
            return n;
        }

        /// <summary>Up to <paramref name="count"/> outfielders (not pressers, centre-backs last) closest to the shot lane.</summary>
        private void SelectLaneBlockers(TeamAIWorld world, SimVec3 ball, int sign, int count)
        {
            var goalMid = TeamAIMath.OwnGoal(sign, world.Pitch);
            var lanePoint = ball + TeamAIMath.FlatDirection(ball, goalMid) * LaneBlockDistance;
            for (int k = 0; k < count; k++)
            {
                int best = -1;
                float bd = float.MaxValue;
                for (int j = 0; j < world.PlayerCount; j++)
                {
                    var o = world.Players[j];
                    if (!o.Active || o.Team != Team || o.Role == TeamAIRole.GK || o.HumanControlled) continue;
                    if (j == PresserIndex || j == SecondPresserIndex || j == _laneBlockers[0] || j == _laneBlockers[1]) continue;
                    float d = TeamAIMath.FlatDistance(o.Position, lanePoint);
                    if (o.Role == TeamAIRole.CB) d += 6f; // centre-backs keep the line and the markers
                    if (d < bd) { bd = d; best = j; }
                }
                _laneBlockers[k] = best;
            }
        }

        private int NearestOutfielderExcept(TeamAIWorld world, SimVec3 ball, int except)
        {
            int best = -1;
            float bd = float.MaxValue;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                var o = world.Players[j];
                if (j == except || !o.Active || o.Team != Team || o.Role == TeamAIRole.GK || o.HumanControlled) continue;
                float t = TeamAIMath.TimeToIntercept(o, ball, 0.2f);
                if (t < bd) { bd = t; best = j; }
            }
            return best;
        }

        private int FindMarkTarget(TeamAIWorld world, SimVec3 anchor, int sign, float radius, float maxDepth)
        {
            int best = -1;
            float bestD = radius;
            int owner = world.OwnerIndex;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                var o = world.Players[j];
                if (!o.Active || o.Team == Team || o.Role == TeamAIRole.GK || _oppTaken[j] || j == owner) continue;
                float depth = TeamAIMath.Depth(o.Position.Z, sign, world.Pitch);
                if (depth > maxDepth) continue;
                float d = TeamAIMath.FlatDistance(o.Position, anchor);
                // Runners already goal-side of our line are picked up from much further away, first.
                if (depth < BackLineDepth) d -= 15f;
                if (d < bestD) { bestD = d; best = j; }
            }
            return best;
        }

        private int FindShadowTarget(TeamAIWorld world, SimVec3 anchor, int ownerIndex, int sign)
        {
            int best = -1;
            float bestScore = float.MinValue;
            var ball = world.Ball.Position;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                var o = world.Players[j];
                if (!o.Active || o.Team == Team || j == ownerIndex || o.Role == TeamAIRole.GK || _oppTaken[j]) continue;
                float dBall = TeamAIMath.FlatDistance(o.Position, ball);
                float dAnchor = TeamAIMath.FlatDistance(o.Position, anchor);
                if (dBall > 30f || dAnchor > 16f + 10f * PressSqueeze) continue;
                // Danger: closer to our goal is worse.
                float danger = 1f - TeamAIMath.Depth(o.Position.Z, sign, world.Pitch);
                float score = danger - 0.03f * dAnchor;
                if (score > bestScore) { bestScore = score; best = j; }
            }
            return best;
        }

        // ------------------------------------------------------------------ set pieces

        private void DecideSetPiece(TeamAIWorld world, int i, SimVec3 anchor, SimVec3 ball, int sign, TeamAIPhase phase,
            ref AIPlayerCommand cmd)
        {
            ref var p = ref world.Players[i];
            var pitch = world.Pitch;
            var t = anchor;
            if (world.MatchPhase == TeamAIMatchPhase.Kickoff)
            {
                float d = TeamAIMath.Depth(t.Z, sign, pitch);
                if (d > 0.49f) t = new SimVec3(t.X, 0f, TeamAIMath.DepthToZ(0.49f, sign, pitch));
            }
            bool kickoff = world.MatchPhase == TeamAIMatchPhase.Kickoff;
            var driftVel = SimVec3.Zero;
            if (!kickoff)
            {
                // Dead ball: walk small adjustments around the spot (kick-off spots stay put: the halfway line is close).
                TeamAIShapeMotion.Adjustment(p.Id, world.Time, false, false, out var off, out driftVel, SetPieceDriftScale);
                t += off;
            }
            if (phase == TeamAIPhase.SetPieceAgainst)
            {
                float d = TeamAIMath.FlatDistance(t, ball);
                if (d < FreeKickDistance + 0.5f)
                {
                    var away = TeamAIMath.FlatDirection(ball, t);
                    if (away.SqrMagnitude < 0.5f) away = TeamAIMath.FlatDirection(ball, TeamAIMath.OwnGoal(sign, pitch));
                    t = ball + away * (FreeKickDistance + 0.5f);
                }
            }
            t = TeamAIMath.ClampToPitch(t, pitch, 0.5f);
            if (kickoff) SetMove(ref cmd, p, t, false, TeamAIIntent.HoldShape);
            else SetHold(ref cmd, p, world, t, driftVel, false, TeamAIIntent.HoldShape, false, false, 0f);
        }

        /// <summary>
        /// Routine players who jostle for position while the ball is dead: box runners, zonal defenders, outlets. Walls,
        /// markers (they follow their man), keepers, the taker and every penalty role keep their exact spot.
        /// </summary>
        private static bool RoutineRoleDrifts(TeamAISetPieceRole role, TeamAISetPieceKind kind)
        {
            if (kind == TeamAISetPieceKind.PenaltyFor || kind == TeamAISetPieceKind.PenaltyAgainst) return false;
            switch (role)
            {
                case TeamAISetPieceRole.NearPost:
                case TeamAISetPieceRole.FarPost:
                case TeamAISetPieceRole.Central:
                case TeamAISetPieceRole.KeeperScreen:
                case TeamAISetPieceRole.EdgeOfBox:
                case TeamAISetPieceRole.ShortOption:
                case TeamAISetPieceRole.RestDefence:
                case TeamAISetPieceRole.Rebound:
                case TeamAISetPieceRole.ZonalPost:
                case TeamAISetPieceRole.ZonalSixYard:
                case TeamAISetPieceRole.ZonalEdge:
                case TeamAISetPieceRole.Outlet:
                    return true;
                default:
                    return false;
            }
        }

        private int SetPieceTaker(TeamAIWorld world, SimVec3 ball)
        {
            bool goalKick = world.MatchPhase == TeamAIMatchPhase.GoalKick;
            int best = -1;
            float bd = float.MaxValue;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                var o = world.Players[j];
                if (!o.Active || o.Team != Team) continue;
                bool gk = o.Role == TeamAIRole.GK;
                if (goalKick != gk) continue;
                float d = TeamAIMath.FlatSqrDistance(o.Position, ball);
                if (d < bd) { bd = d; best = j; }
            }
            return best;
        }

        // ------------------------------------------------------------------ helpers

        private SimVec3 AnchorFor(in TeamAIPlayer p)
        {
            int slot = p.FormationSlot;
            if (slot < 0 || slot >= TeamAIFormations.SlotCount) slot = 0;
            return Anchors[slot];
        }

        private bool DetectPressTrigger(TeamAIWorld world, int sign, int ownerIndex, int ownerTeam)
        {
            var ball = world.Ball;
            var pitch = world.Pitch;
            if (ownerIndex >= 0 && ownerTeam != Team)
            {
                var o = world.Players[ownerIndex];
                // Heavy touch: the ball has run away from the carrier.
                if (TeamAIMath.FlatDistance(o.Position, ball.Position) > HeavyTouchDistance) return true;
                // Back to goal: the carrier faces his own goal (our attacking direction).
                if (o.Facing.Z * sign > 0.6f && o.Velocity.Flat.SqrMagnitude < 4f && o.Role != TeamAIRole.GK) return true;
                // Touchline trap.
                if (TeamAIMath.Abs(ball.Position.X) > pitch.HalfWidth - 5f) return true;
                return false;
            }
            // Loose ball after their touch, slow and close to us.
            if (ownerIndex < 0 && ball.LastTouchTeam >= 0 && ball.LastTouchTeam != Team &&
                ball.Velocity.Flat.SqrMagnitude < 36f && NearestTeammateDistance(world, ball.Position) < 6f) return true;
            return false;
        }

        private void SelectPressers(TeamAIWorld world, SimVec3 ball)
        {
            float b1 = float.MaxValue, b2 = float.MaxValue;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                var o = world.Players[j];
                if (!o.Active || o.Team != Team || o.Role == TeamAIRole.GK) continue;
                float t = TeamAIMath.TimeToIntercept(o, ball, 0.2f);
                if (t < b1) { b2 = b1; SecondPresserIndex = PresserIndex; b1 = t; PresserIndex = j; }
                else if (t < b2) { b2 = t; SecondPresserIndex = j; }
            }
            bool twoPressers = PressTriggerActive || Phase == TeamAIPhase.CounterPress ||
                               (Phase == TeamAIPhase.HighPress && Effective.PressingIntensity >= 0.6f);
            if (!twoPressers || Effective.PressingIntensity < 0.3f) SecondPresserIndex = -1;
        }

        /// <summary>Teammate press: the AI outfielder who gets to the ball first presses it, as a second man when
        /// the first presser is a human.</summary>
        private void ApplyPressRequest(TeamAIWorld world, SimVec3 ball)
        {
            int best = -1;
            float bt = float.MaxValue;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                var o = world.Players[j];
                if (!o.Active || o.Team != Team || o.Role == TeamAIRole.GK || o.HumanControlled) continue;
                float t = TeamAIMath.TimeToIntercept(o, ball, 0.2f);
                if (t < bt) { bt = t; best = j; }
            }
            if (best < 0) return;
            RequestedPresserIndex = best;
            if (best != PresserIndex) SecondPresserIndex = best;
        }

        /// <summary>The asked-for runner if he is an active AI teammate, else the AI outfielder best placed to run
        /// beyond the ball (furthest forward, forward roles first).</summary>
        private int ResolveDirectedRunner(TeamAIWorld world, int ownerIndex, int sign)
        {
            ref readonly var d = ref world.Directives[Team];
            int asked = world.IndexOfId(d.RunnerId);
            if (asked >= 0 && asked != ownerIndex)
            {
                var a = world.Players[asked];
                if (a.Active && a.Team == Team && !a.HumanControlled && a.Role != TeamAIRole.GK) return asked;
            }
            int best = -1;
            float bestScore = float.MinValue;
            var ownerPos = world.Players[ownerIndex].Position;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                var o = world.Players[j];
                if (j == ownerIndex || !o.Active || o.Team != Team || o.HumanControlled) continue;
                if (o.Role == TeamAIRole.GK || o.Role == TeamAIRole.CB) continue;
                bool forward = o.Role == TeamAIRole.ST || o.Role == TeamAIRole.W || o.Role == TeamAIRole.AM;
                float ahead = (o.Position.Z - ownerPos.Z) * sign;
                float score = (forward ? 10f : 0f) - Math.Abs(ahead - 8f) * 0.3f - TeamAIMath.FlatDistance(o.Position, ownerPos) * 0.05f;
                if (d.RunHasTarget) score -= TeamAIMath.FlatDistance(o.Position, d.RunTarget) * 0.4f;
                if (score > bestScore) { bestScore = score; best = j; }
            }
            return best;
        }

        private void SelectSupporters(TeamAIWorld world, int ownerIndex)
        {
            float b1 = float.MaxValue, b2 = float.MaxValue;
            var o = world.Players[ownerIndex].Position;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                var p = world.Players[j];
                if (j == ownerIndex || !p.Active || p.Team != Team || p.Role == TeamAIRole.GK || p.Role == TeamAIRole.ST) continue;
                if (_running[j] || p.HumanControlled || j == DirectedRunnerIndex) continue;
                float d = TeamAIMath.FlatDistance(p.Position, o);
                if (d < b1) { b2 = b1; _supporters[1] = _supporters[0]; b1 = d; _supporters[0] = j; }
                else if (d < b2) { b2 = d; _supporters[1] = j; }
            }
            // Lapses at low difficulty: the second supporter switches off.
            if (_supporters[1] >= 0 && Rng.NextFloat() < Difficulty.LapseChance) _supporters[1] = -1;
        }

        private int BestInterceptor(TeamAIWorld world, int team, out SimVec3 point)
        {
            var ball = world.Ball;
            int best = -1;
            float bestT = float.MaxValue;
            point = TeamAIMath.Flat(ball.Position);
            for (int j = 0; j < world.PlayerCount; j++)
            {
                var o = world.Players[j];
                if (!o.Active || o.Team != team) continue;
                if (o.Role == TeamAIRole.GK) continue; // keeper logic handles its own sweeps/claims
                for (int k = 0; k <= 15; k++)
                {
                    float t = k * 0.2f;
                    if (t >= bestT) break;
                    if (Trajectory.HeightAt(t) > InterceptHeight) continue; // over everyone's head at that moment
                    var bp = Trajectory.At(t);
                    if (TeamAIMath.TimeToIntercept(o, bp, 0.2f) + ChaseAccelerationLag <= t + 0.05f)
                    {
                        bestT = t;
                        best = j;
                        point = bp;
                        break;
                    }
                }
            }
            if (best < 0)
            {
                // Nobody gets there inside 3 s: closest to the resting point goes.
                var rest = Trajectory.At(3f);
                float bd = float.MaxValue;
                for (int j = 0; j < world.PlayerCount; j++)
                {
                    var o = world.Players[j];
                    if (!o.Active || o.Team != team || o.Role == TeamAIRole.GK) continue;
                    float d = TeamAIMath.FlatSqrDistance(o.Position, rest);
                    if (d < bd) { bd = d; best = j; }
                }
                point = rest;
            }
            point = TeamAIMath.ClampToPitch(point, world.Pitch, 0.3f);
            return best;
        }

        private float ComputeOffsideDepth(TeamAIWorld world, int sign, float ballDepth)
        {
            // Second-last opponent (keeper usually the last), measured as depth from OUR goal.
            float d1 = 0f, d2 = 0f; // deepest and second deepest opponents (closest to their own goal)
            for (int j = 0; j < world.PlayerCount; j++)
            {
                var o = world.Players[j];
                if (!o.Active || o.Team == Team) continue;
                float d = TeamAIMath.Depth(o.Position.Z, sign, world.Pitch);
                if (d > d1) { d2 = d1; d1 = d; }
                else if (d > d2) d2 = d;
            }
            float line = d2;
            if (ballDepth > line) line = ballDepth;
            if (line < 0.5f) line = 0.5f;
            return line;
        }

        private float NearestTeammateDistance(TeamAIWorld world, SimVec3 p)
        {
            float best = 999f;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                var o = world.Players[j];
                if (!o.Active || o.Team != Team || o.Role == TeamAIRole.GK) continue;
                float d = TeamAIMath.FlatDistance(o.Position, p);
                if (d < best) best = d;
            }
            return best;
        }

        /// <summary>
        /// Keeps a shape spot at least <see cref="CarrierSpacing"/> from our carrier: a team-mate whose spot falls on
        /// top of the ball holds it on the same bearing 8 m out instead, so he is a passing option, not a crowd.
        /// </summary>
        private static SimVec3 SpaceFromCarrier(TeamAIWorld world, int ownerIndex, SimVec3 spot)
        {
            var c = TeamAIMath.Flat(world.Players[ownerIndex].Position);
            float d = TeamAIMath.FlatDistance(spot, c);
            if (d >= CarrierSpacing) return spot;
            var dir = d > 0.3f ? TeamAIMath.FlatDirection(c, spot) : new SimVec3(c.X > 0f ? -1f : 1f, 0f, 0f);
            return TeamAIMath.ClampToPitch(c + dir * CarrierSpacing, world.Pitch, 1.5f);
        }

        /// <summary>
        /// Shape spots: the formation anchors as the players actually track them. The anchors are an instant function of
        /// the ball, so a 30 m pass moves them 10-30 m at once; real teams slide across progressively. Each spot follows
        /// its anchor with a <see cref="TeamAIShapeMotion.ShapeSmoothing"/> s lag, never faster than the phase's slide
        /// speed (<see cref="TeamAIShapeMotion.SlideSpeed"/>), and the spot's own velocity is passed to the holder so he
        /// walks or jogs with it. Logic that reads the shape (marking zones, pressing distances) still uses
        /// <see cref="Anchors"/>; only where holders stand is smoothed. Spots snap at kick-offs.
        /// </summary>
        private void UpdateShapeSpots(TeamAIWorld world, TeamAIPhase phase, float line, int sign, float dt)
        {
            bool snap = !_shapePrimed || world.MatchPhase == TeamAIMatchPhase.Kickoff || dt <= 0f;
            _shapePrimed = true;
            float maxStep = TeamAIShapeMotion.SlideSpeed(phase, Difficulty.Theta) * dt;
            float k = dt > 0f ? 1f - (float)Math.Exp(-dt / TeamAIShapeMotion.ShapeSmoothing) : 1f;
            for (int s = 0; s < TeamAIFormations.SlotCount; s++)
            {
                if (snap)
                {
                    ShapeSpots[s] = Anchors[s];
                    AnchorVelocities[s] = SimVec3.Zero;
                    continue;
                }
                var step = TeamAIShapeMotion.ClampSpeed((Anchors[s] - ShapeSpots[s]) * k, maxStep);
                ShapeSpots[s] = ShapeSpots[s] + step;
                AnchorVelocities[s] = step * (1f / dt);
            }
            float lineZ = TeamAIMath.DepthToZ(line, sign, world.Pitch);
            if (snap) { _shapeLineZ = lineZ; _shapeLineVel = 0f; }
            else
            {
                float dz = (lineZ - _shapeLineZ) * k;
                if (dz > maxStep) dz = maxStep; else if (dz < -maxStep) dz = -maxStep;
                _shapeLineZ += dz;
                _shapeLineVel = dz / dt;
            }
        }

        private SimVec3 ShapeSpotFor(in TeamAIPlayer p)
        {
            int slot = p.FormationSlot;
            if (slot < 0 || slot >= TeamAIFormations.SlotCount) slot = 0;
            return ShapeSpots[slot];
        }

        private SimVec3 AnchorVelocityFor(in TeamAIPlayer p)
        {
            int slot = p.FormationSlot;
            if (slot < 0 || slot >= TeamAIFormations.SlotCount) return SimVec3.Zero;
            return AnchorVelocities[slot];
        }

        /// <summary>
        /// Hold a shape spot: the spot plus the player's adjustment drift, moving with the block's slide and the drift
        /// (<see cref="TeamAIShapeMotion"/>). A player far from the spot just runs there (the drift is ignored by the
        /// arrival logic until he is close; it is under 1.3 m).
        /// </summary>
        private void SetHold(ref AIPlayerCommand cmd, in TeamAIPlayer p, TeamAIWorld world, SimVec3 spot, SimVec3 spotVelocity,
            bool sprint, TeamAIIntent intent, bool lineKeeper, bool wide, float driftScale = 1f, int spaceFromCarrier = -1)
        {
            TeamAIShapeMotion.Adjustment(p.Id, world.Time, lineKeeper, wide, out var off, out var offVel, driftScale);
            if (lineKeeper)
            {
                // The back line steps up and drops together: one shared depth drift per team, so it stays level.
                TeamAIShapeMotion.Adjustment(TeamAIShapeMotion.LineDriftId + Team, world.Time, true, false, out var lineOff,
                    out var lineVel, driftScale);
                off = new SimVec3(off.X, 0f, lineOff.Z);
                offVel = new SimVec3(offVel.X, 0f, lineVel.Z);
            }
            var t = TeamAIMath.ClampToPitch(spot + off, world.Pitch, 0.5f);
            if (spaceFromCarrier >= 0) t = SpaceFromCarrier(world, spaceFromCarrier, t);
            var tv = TeamAIMath.Flat(spotVelocity + offVel);
            float limit = TeamAITempo.ShapeSpeed(world, Team, p, t, tv, Phase, Difficulty.Theta, world.MatchPhase != TeamAIMatchPhase.InPlay,
                ref sprint);
            SetMove(ref cmd, p, t, sprint, intent);
            cmd.MoveTargetVelocity = tv;
            cmd.SpeedLimit = limit;
        }

        private static void SetMove(ref AIPlayerCommand cmd, in TeamAIPlayer p, SimVec3 target, bool sprint, TeamAIIntent intent)
        {
            cmd.MoveTarget = new SimVec3(target.X, 0f, target.Z);
            float d = TeamAIMath.FlatDistance(p.Position, target);
            cmd.MoveDirection = d > 0.6f ? TeamAIMath.FlatDirection(p.Position, target) : SimVec3.Zero;
            cmd.Sprint = sprint && d > 1.5f;
            cmd.Intent = intent;
            cmd.MoveTargetVelocity = SimVec3.Zero;
            cmd.SpeedLimit = 0f;
            cmd.SprintSpeed = p.MaxSpeed;
        }

        /// <summary>Velocity of the offside line our runners time their runs against (flat, along the attack).</summary>
        private SimVec3 LineVelocity(int sign) => new SimVec3(0f, 0f, sign * _lineSpeed);

        /// <summary>SetMove for a target that moves with <paramref name="targetVelocity"/> (see <see cref="AIPlayerCommand.MoveTargetVelocity"/>).</summary>
        /// <remarks>
        /// Reading a moving target is a skill: only <see cref="TargetVelocityRead"/> of its velocity is passed on, so a
        /// weak side brakes early and pulls up short of a carrier running away while a strong one runs onto him.
        /// </remarks>
        private void SetMoveTracking(ref AIPlayerCommand cmd, in TeamAIPlayer p, SimVec3 target, SimVec3 targetVelocity,
            bool sprint, TeamAIIntent intent)
        {
            SetMove(ref cmd, p, target, sprint, intent);
            float read = TargetVelocityRead(Difficulty.Theta);
            cmd.MoveTargetVelocity = new SimVec3(targetVelocity.X * read, 0f, targetVelocity.Z * read);
        }

        /// <summary>
        /// Share (0..1) of a moving target's velocity the AI tracks: 0.35 + 1.3 x theta, so about 0.4 for Beginner,
        /// 0.85 for SemiPro and all of it from theta 0.5 up (Professional and above, and every AI teammate of the user).
        /// </summary>
        public static float TargetVelocityRead(float theta) => TeamAIMath.Clamp01(0.35f + 1.3f * theta);
    }
}
