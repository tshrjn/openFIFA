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
        /// <summary>Opportunistic transition break active for ANY style when opponents are caught upfield on regain.</summary>
        public bool TransitionBreakActive { get; private set; }
        /// <summary>Mean active outfield stamina (0..1) of this team on the latest decision tick.</summary>
        public float TeamStamina { get; private set; } = 1f;
        /// <summary>Number of clean open-play zonal marking handoffs executed so far.</summary>
        public int ZonalHandoffCount { get; private set; }
        /// <summary>Total defender-to-defender marking switches (unfiltered by dwell time), reported alongside strict ZonalHandoffCount.</summary>
        public int ZonalHandoffCountAll { get; private set; }
        private float _regainTime = -100f;
        private float _lossTime = -100f;
        private bool _hadBall;
        private float _prevBallDepth = -1f;
        private readonly int[] _boxSlotPlayer = { -1, -1, -1, -1 };
        private readonly float[] _boxSlotSince = { -10f, -10f, -10f, -10f };
        private readonly SimVec3[] _boxSlotTarget = new SimVec3[4];
        private readonly int[] _zoneOwnerOf = new int[TeamAIWorld.MaxPlayers];
        private readonly float[] _zoneOwnedSince = new float[TeamAIWorld.MaxPlayers];
        private readonly float[] _zoneHandoffReadySince = new float[TeamAIWorld.MaxPlayers];
        private readonly int[] _markOfDefender = new int[TeamAIWorld.MaxPlayers];
        private readonly int[] _threatOrder = new int[TeamAIWorld.MaxPlayers];
        private readonly float[] _threatScore = new float[TeamAIWorld.MaxPlayers];
        private readonly int[] _fbRunMode = new int[TeamAIWorld.MaxPlayers];
        private readonly float[] _fbRunUntil = new float[TeamAIWorld.MaxPlayers];
        private readonly int[] _sepIds = new int[TeamAIWorld.MaxPlayers];
        private readonly int[] _zoneDefIds = new int[TeamAIWorld.MaxPlayers];
        private readonly float[] _runLineBias = new float[TeamAIWorld.MaxPlayers];
        private readonly int[] _zoneMidIds = new int[TeamAIWorld.MaxPlayers];
        private readonly float[] _zoneStripX = new float[TeamAIWorld.MaxPlayers];
        private float _stepUpUntil = -10f;
        private float _stepUpMag;
        private bool _zonesPrimed;
        private int _deepLineBreaker = -1;
        private bool _thirdManActive;
        private SimVec3 _thirdManOrigin;
        private float _overlapSide;
        /// <summary>Count of coordinated offside-trap step-ups executed in open play.</summary>
        public int OffsideTrapStepUps { get; private set; }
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
        public float BoxGuard => TeamAIMath.Clamp01((0.5f - _tacticDepthForBoxGuard) * 3.0f);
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
        // 4-tick (~0.3 s) offside-line perception latency ring buffer (zero alloc): runners read the perceived line
        // with human reaction latency (~150-260 ms scaled by Reactions) instead of scripted positive overshoot!
        private readonly float[] _offsideHist = new float[4];
        private int _offsideHistHead;
        private bool _offsideHistPrimed;
        private float _offsideHistLastTime = -1f;
        private float _smoothBackLineDepth = -1f;
        private bool _gkSweepLatched;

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
        public const float CheckRunCooldown = 2.4f;
        /// <summary>Goalward speed (m/s) at which an opponent in our half counts as a runner to track.</summary>
        public const float TrackRunnerSpeed = 4f;
        private readonly bool[] _oppTaken = new bool[TeamAIWorld.MaxPlayers];
        private readonly int[] _supporters = new int[2];
        private readonly SimVec3[] _supportOffset = new SimVec3[TeamAIWorld.MaxPlayers];
        private readonly int[] _supportOwner = new int[TeamAIWorld.MaxPlayers];
        private SimVec3 _firstSupportSpot;
        private int _overlapRunnerIndex = -1;
        private float _actualBackLineDepth = 0.25f;
        private float _actualBackLineZ;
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

            // ---- Layer 0: manager (mentality from score and clock) + fatigue pacing ----
            Manager.Update(world, Team);
            TeamAIManager.Apply(Tactics, Manager.Current, Manager.Enabled ? Manager.StyleExecution : 1f, Effective);
            // Capture the tactic's own Depth for BoxGuard (invariant across half lengths since sliders are never overridden).
            _tacticDepthForBoxGuard = Effective.Depth;
            TeamStamina = ComputeMeanOutfieldStamina(world);
            // Stamina-driven pressing-pace fatigue across all shipped match lengths (zero clock scripts or length gating):
            if (Effective.PressingIntensity > 0.10f)
            {
                float stamFatigue = TeamAIMath.Clamp01((0.94f - TeamStamina) / 0.36f);
                if ((int)Effective.Mentality > 0) stamFatigue *= 0.50f;
                if (stamFatigue > 0.01f)
                {
                    float excess = Effective.PressingIntensity - 0.10f;
                    Effective.PressingIntensity = TeamAIMath.Clamp01(0.10f + excess * (1f - 0.72f * stamFatigue));
                }
            }

            // ---- Layer 1: team phase ----
            NearestTwoTeammates(world, ball, out float nearest, out float secondNearest);
            int nearMates = CountTeammatesNear(world, ball, 11.5f);
            PhaseMachine.Update(dt, Effective, hasPossession, ballDepth, nearest, secondNearest, nearMates, world.MatchPhase, world.RestartTeam, Team);
            var phase = PhaseMachine.Phase;
            bool inPossession = TeamAIFormationShape.InPossession(phase);

            // ---- Transition: break at once after winning the ball in open play; track loss time for recovery sprint ----
            bool openPlay = world.MatchPhase == TeamAIMatchPhase.InPlay;
            if (hasPossession && !_hadBall && openPlay) _regainTime = world.Time;
            else if (!hasPossession && _hadBall && openPlay) _lossTime = world.Time;
            // A restart ends any break (our own free kick is a set piece, not a counter).
            if (!openPlay) _regainTime = -100f;
            _hadBall = hasPossession;
            float boost = Effective.CounterBoost;
            // CounterActive stays strictly driven by CounterBoost so dedicated counter styles lead counter-attack volume;
            // TransitionBreakActive enables opportunistic transition breaks across all styles via continuous TransitionDrive.
            float transDrive = Effective.TransitionDrive;
            int oppsCaughtHigh = hasPossession && openPlay ? CountOpponentsAheadOfBall(world, ballDepth, sign) : 0;
            CounterActive = hasPossession && openPlay && boost > 0f && world.Time - _regainTime < CounterWindow * boost &&
                            ballDepth < (CounterActive ? CounterEndDepth : CounterStartDepth);
            float transWin = 2.4f + 3.0f * transDrive;
            bool highRegainBreak = hasPossession && openPlay && world.Time - _regainTime < 2.2f + 1.2f * transDrive &&
                                   ballDepth >= 0.46f && ballDepth < 0.78f && oppsCaughtHigh >= 4;
            TransitionBreakActive = CounterActive || highRegainBreak ||
                                   (hasPossession && openPlay && world.Time - _regainTime < transWin &&
                                    ballDepth < 0.72f && oppsCaughtHigh >= 4);
            _restBehind = CountBehindBall(world, ballDepth, ownerIndex, sign);
            float transDirBoost = CounterActive ? 0.25f * boost : (TransitionBreakActive ? 0.10f + 0.08f * transDrive : 0f);
            OnBall.Directness = TeamAIMath.Clamp01(Effective.Directness + transDirBoost);
            OnBall.CrossBias = 0.32f * TeamAIMath.Clamp01((Effective.Width - 0.6f) * 2.5f);
            OnBall.WingBias = TeamAIMath.Clamp01((Effective.Width - 0.68f) * 3.2f);
            // LeadProtection applies when the manager is actively protecting a lead (Manager.Current < 0), NOT
            // merely because a deep style like ParkTheBus carries a built-in defensive base mentality at 0-0!
            OnBall.LeadProtection = (int)Manager.Current < 0 ? TeamAIMath.Clamp01(-(int)Manager.Current * 0.55f) : 0f;
            OnBall.ForwardRuns = Math.Min(Effective.ForwardRuns, Tactics.ForwardRuns + 0.05f);
            OnBall.ChanceQuality = TeamAIOnBall.ChanceQualityFor(Effective.Directness);

            // ---- Layer 2: formation anchors + synchronized offside-trap step/drop (continuous Depth scaling, 0.7s hold) ----
            float line = TeamAIFormationShape.ComputeAnchors(phase, Effective, ball, sign, pitch, Anchors);
            if (!inPossession && ownerIndex >= 0 && ownerTeam != Team)
            {
                float pressure = NearestTeammateDistance(world, ball);
                var facing = world.Players[ownerIndex].Facing;
                bool facingUs = facing.Z * -sign > 0.3f;
                bool backPassStep = _prevBallDepth >= 0f && ballDepth - _prevBallDepth > 0.022f && ballDepth > 0.24f;
                bool facingOwnGoal = facing.Z * sign > 0.45f;
                if (pressure > 5.0f && facingUs)
                {
                    // Drop early (~5.0 m) when an unpressured opponent faces forward ready to hit a ball in behind!
                    line = Math.Max(0.06f, line - 0.048f);
                    _stepUpUntil = -10f;
                }
                else if (backPassStep || (facingOwnGoal && pressure < 6.5f))
                {
                    // Continuous step magnitude in Depth (zero 0.35 cliff), held coherently for 0.7 s across the back line.
                    float stepMag = TeamAIMath.Lerp(0.010f, 0.032f, Effective.Depth);
                    if (backPassStep || world.Time >= _stepUpUntil) OffsideTrapStepUps++;
                    _stepUpUntil = world.Time + 0.7f;
                    _stepUpMag = stepMag;
                    line = Math.Min(0.64f, line + stepMag);
                }
                else if (world.Time < _stepUpUntil)
                {
                    line = Math.Min(0.64f, line + _stepUpMag);
                }
            }
            else
            {
                _stepUpUntil = -10f;
            }
            _prevBallDepth = ballDepth;
            // Low-pass filter BackLineDepth (tau = 0.65 s) in open play to eliminate 20->55 m defensive block oscillation!
            if (_smoothBackLineDepth < 0f || world.MatchPhase != TeamAIMatchPhase.InPlay || dt <= 0f)
                _smoothBackLineDepth = line;
            else
                _smoothBackLineDepth += (line - _smoothBackLineDepth) * (1f - TeamAIMath.ExpDet(-dt / 0.65f));
            line = _smoothBackLineDepth;
            BackLineDepth = line;
            // Sending-off defensive reshape (4-4-1 / 4-3-2 / 3-4-2): if ANY defender/wing-back is sent off,
            // map the manager's reshaped replacement slot (any slot 1..10) onto the missing defender's anchor in
            // BOTH possession and defense so the 10-man side holds a real back line (including 3-5-2 wing-backs!).
            {
                bool appliedOverride = false;
                for (int j = 0; j < world.PlayerCount; j++)
                {
                    ref readonly var pj = ref world.Players[j];
                    if (pj.Team != Team || !pj.Active) continue;
                    int anchorOverride = Manager.AnchorOverrideOfSlot(pj.FormationSlot);
                    if (anchorOverride > 0 && anchorOverride < Anchors.Length)
                    {
                        Anchors[pj.FormationSlot] = Anchors[anchorOverride];
                        appliedOverride = true;
                    }
                }
                if (!appliedOverride && !inPossession)
                {
                    int missingDefSlot = -1;
                    int coverSlot = -1;
                    for (int j = 0; j < world.PlayerCount; j++)
                    {
                        ref readonly var pj = ref world.Players[j];
                        if (pj.Team != Team) continue;
                        if (!pj.Active && (pj.Role == TeamAIRole.CB || pj.Role == TeamAIRole.FB)) missingDefSlot = pj.FormationSlot;
                        else if (pj.Active && pj.FormationSlot >= 6 &&
                                 (pj.Role == TeamAIRole.W || pj.Role == TeamAIRole.AM || pj.Role == TeamAIRole.CM))
                            coverSlot = pj.FormationSlot;
                    }
                    if (missingDefSlot > 0 && coverSlot > 0) Anchors[coverSlot] = Anchors[missingDefSlot];
                }
            }
            UpdateShapeSpots(world, phase, line, sign, dt);
            // Track actual deepest active back-line defender (including reshaped red-card replacements) so block
            // compactness & recovery sync to the real back line.
            float minActualBack = 1f;
            bool foundBack = false;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                ref readonly var pj = ref world.Players[j];
                if (!pj.Active || pj.Team != Team) continue;
                var effRoleJ = Manager.EffectiveRoleOfSlot(pj.FormationSlot, pj.Role);
                if (effRoleJ != TeamAIRole.CB && effRoleJ != TeamAIRole.FB) continue;
                float d = TeamAIMath.Depth(pj.Position.Z, sign, pitch);
                if (d < minActualBack) { minActualBack = d; foundBack = true; }
            }
            _actualBackLineDepth = foundBack ? minActualBack : line;
            _actualBackLineZ = TeamAIMath.DepthToZ(_actualBackLineDepth, sign, pitch);
            OffsideDepth = ComputeOffsideDepth(world, sign, ballDepth);
            if (!_offsideHistPrimed || world.Time < _offsideHistLastTime)
            {
                for (int oh = 0; oh < 4; oh++) _offsideHist[oh] = OffsideDepth;
                _offsideHistPrimed = true;
                _offsideHistLastTime = world.Time;
            }
            else if (world.Time - _offsideHistLastTime >= 0.095f)
            {
                // Advance offside perception latency ring strictly on sim-time (~100 ms steps = 180-300 ms human latency).
                _offsideHistHead = (_offsideHistHead + 1) & 3;
                _offsideHist[_offsideHistHead] = OffsideDepth;
                _offsideHistLastTime = world.Time;
            }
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
            // Inside our own defensive penalty box (< 0.25 depth), DO NOT pull a CB/FB off goal-side box marking
            // to chase an opponent's pass that an opponent attacker will reach first!
            if (ownerIndex < 0) Trajectory.Build(world, _ballModel);
            ChaserIndex = -1;
            SimVec3 chasePoint = ball;
            if (ownerIndex < 0)
            {
                ChaserIndex = BestInterceptor(world, Team, out chasePoint);
                float chaseDepth = TeamAIMath.Depth(chasePoint.Z, sign, pitch);
                if (ChaserIndex >= 0 && !hasPossession)
                {
                    var chRole = world.Players[ChaserIndex].Role;
                    bool backFourLineRole = chRole == TeamAIRole.CB || (chRole == TeamAIRole.FB && TeamAIFormations.CentreBacks(Effective.Formation) < 3);
                    bool ballMovingFast = world.Ball.Velocity.Flat.Magnitude > 2.2f;
                    if ((ballDepth < 0.36f || chaseDepth < 0.25f) && ballMovingFast)
                    {
                        if (chRole == TeamAIRole.CB || chRole == TeamAIRole.FB || chRole == TeamAIRole.DM)
                        {
                            float ourT = TeamAIMath.TimeToIntercept(world.Players[ChaserIndex], chasePoint, 0.2f);
                            float oppBestT = 999f;
                            for (int j = 0; j < world.PlayerCount; j++)
                            {
                                ref readonly var oj = ref world.Players[j];
                                if (!oj.Active || oj.Team == Team || oj.Role == TeamAIRole.GK) continue;
                                float ot = TeamAIMath.TimeToIntercept(oj, chasePoint, 0.2f);
                                if (ot < oppBestT) oppBestT = ot;
                            }
                            if (ourT >= oppBestT + 0.12f) ChaserIndex = -1; // keep CB/FB/DM strictly goal-side marking receiver on fast opp pass!
                        }
                    }
                    else if (backFourLineRole && (chaseDepth - _actualBackLineDepth) * pitch.Length > 3.2f)
                    {
                        // Delegate midfield loose-ball chase to nearest midfielder/attacker so the back-4 stays flat
                        // WITHOUT ever leaving a loose ball unclaimed (prevents dead-ball stalls)!
                        int altChaser = -1;
                        float altBestT = float.MaxValue;
                        for (int j = 0; j < world.PlayerCount; j++)
                        {
                            ref readonly var pj = ref world.Players[j];
                            if (!pj.Active || pj.Team != Team || pj.Role == TeamAIRole.GK) continue;
                            if (pj.Role == TeamAIRole.CB || pj.Role == TeamAIRole.FB) continue;
                            float tj = TeamAIMath.TimeToIntercept(pj, chasePoint, 0.2f);
                            if (tj < altBestT) { altBestT = tj; altChaser = j; }
                        }
                        if (altChaser >= 0) ChaserIndex = altChaser;
                    }
                }
            }

            // ---- Pressers (out of possession, including in-flight wide-pass trap anticipation!) ----
            PresserIndex = -1;
            SecondPresserIndex = -1;
            RequestedPresserIndex = -1;
            if (!hasPossession && ownerIndex >= 0 && ownerTeam != Team)
            {
                SelectPressers(world, ball);
                if (world.Directives[Team].PressActive(world.Time)) ApplyPressRequest(world, ball);
            }
            else if (!hasPossession && ownerIndex < 0 && world.Ball.LastTouchTeam >= 0 && world.Ball.LastTouchTeam != Team)
            {
                // Pre-position P1 + inside-lane P2 while an opponent pass travels toward a wide touchline receiver.
                var predWide = TeamAIMath.ClampToPitch(ball + world.Ball.Velocity.Flat * 0.55f, pitch, 1.0f);
                if (TeamAIMath.Abs(predWide.X) > pitch.HalfWidth - 20.0f)
                    SelectPressers(world, predWide);
            }

            // ---- Box defending: EVERY style blocks the shot lane inside its own 18-yard penalty area (< 0.185 depth);
            // deep styles (BoxGuard > 0) extend box defending smoothly via deepShieldU (zero preset cliffs). ----
            _laneBlockers[0] = -1;
            _laneBlockers[1] = -1;
            _laneBlockers[2] = -1;
            float guard = BoxGuard;
            float deepShieldU = TeamAIMath.SmoothStep(0.72f, 1.00f, guard) * TeamAIMath.SmoothStep(0.36f, 0.12f, Effective.ForwardRuns);
            _boxDepth = BoxDefendDepth + BoxEngageReach * guard + 0.052f * deepShieldU;
            bool penaltyDanger = !hasPossession && ownerIndex >= 0 && ownerTeam != Team && ballDepth < 0.265f;
            _boxDefending = penaltyDanger || (guard > 0f && !hasPossession && ownerIndex >= 0 && ownerTeam != Team && ballDepth < _boxDepth);
            if (_boxDefending)
            {
                // Keep 2 shot-lane screeners for deep low blocks (guard > 0.35), 1 for high/mid blocks so 4+ CB/FB/DM
                // defenders stay free in AssignZonalMarks to lock onto EVERY box receiver (>= 65% marked)!
                if (SecondPresserIndex < 0 && (penaltyDanger || guard > 0.35f)) SecondPresserIndex = NearestOutfielderExcept(world, ball, PresserIndex);
                int blockerCount = guard > 0.70f ? 3 : (guard > 0.35f ? 2 : 1);
                SelectLaneBlockers(world, ball, sign, blockerCount);
            }

            // ---- Track runners: a midfielder follows an opponent bursting into our half ----
            // Keep trackers active across ball-in-flight ticks (ownerIndex < 0 && LastTouchTeam != Team) so markers
            // NEVER drop a box/midfield runner the instant a pass or cross leaves the boot!
            bool oppControlOrFlight = !hasPossession && ((ownerIndex >= 0 && ownerTeam != Team) ||
                                      (ownerIndex < 0 && world.Ball.LastTouchTeam >= 0 && world.Ball.LastTouchTeam != Team));
            for (int k = 0; k < TeamAIWorld.MaxPlayers; k++) _trackTarget[k] = -1;
            if (TrackRunners && oppControlOrFlight && world.MatchPhase == TeamAIMatchPhase.InPlay)
                AssignRunnerTrackers(world, sign, ownerIndex >= 0 ? ownerIndex : -1, ballDepth);
            else ReleaseAllTrackers();

            // ---- Human-directed run ----
            DirectedRunnerIndex = -1;
            if (hasPossession && ownerIndex >= 0 && ownerTeam == Team && world.Directives[Team].RunActive(world.Time))
                DirectedRunnerIndex = ResolveDirectedRunner(world, ownerIndex, sign);

            for (int i = 0; i < TeamAIWorld.MaxPlayers; i++) { _oppTaken[i] = false; _markOfDefender[i] = -1; }
            _deepLineBreaker = -1;
            _thirdManActive = false;
            _overlapSide = 0f;
            _overlapRunnerIndex = -1;

            if (!inPossession && openPlay)
                AssignZonalMarks(world, sign, ballDepth, ownerIndex);

            _supporters[0] = -1;
            _supporters[1] = -1;
            if (hasPossession && (ownerIndex < 0 || ownerTeam == Team))
            {
                // Pre-pass: 4-zone timed box runs stay ACTIVE through pass & cross flight (ownerIndex < 0)
                // so Near-Post / Far-Post / Cutback runners complete their runs instead of aborting mid-flight!
                float boxTrigDepth = (int)Effective.Mentality > 0 ? 0.48f : 0.60f;
                float boxTrigCentral = (int)Effective.Mentality > 0 ? 0.56f : 0.72f;
                if (openPlay && (phase == TeamAIPhase.FinalThird || ballDepth > boxTrigDepth) &&
                    ((ballDepth > boxTrigDepth && TeamAIMath.Abs(ball.X) > 7.5f) || ballDepth > boxTrigCentral))
                    AssignBoxRuns(world, ownerIndex, sign, ball);
                else
                    _boxSlotPlayer[0] = _boxSlotPlayer[1] = _boxSlotPlayer[2] = _boxSlotPlayer[3] = -1;
            }
            else
            {
                _boxSlotPlayer[0] = _boxSlotPlayer[1] = _boxSlotPlayer[2] = _boxSlotPlayer[3] = -1;
                _overlapRunnerIndex = -1;
                for (int fk = 0; fk < TeamAIWorld.MaxPlayers; fk++) { _fbRunMode[fk] = 0; _fbRunUntil[fk] = -10f; }
            }
            if (hasPossession && ownerIndex >= 0 && ownerTeam == Team)
            {
                // Pre-pass: detect active forward CheckRuns BEFORE midfielders (slots 5-7) run DecideAttackingOffBall,
                // so CMs/AMs genuinely make third-man runs into vacated channels.
                for (int j = 0; j < world.PlayerCount; j++)
                {
                    ref readonly var pj = ref world.Players[j];
                    if (!pj.Active || pj.Team != Team || j == ownerIndex) continue;
                    if ((pj.Role == TeamAIRole.ST || pj.Role == TeamAIRole.W || pj.Role == TeamAIRole.AM) && world.Time < _checkUntil[j])
                    {
                        _thirdManActive = true;
                        _thirdManOrigin = pj.Position;
                        break;
                    }
                }
                SelectSupporters(world, ownerIndex, sign, phase);
                if (_supporters[0] >= 0)
                    _firstSupportSpot = FindSupportSpot(world, pc, _supporters[0], ownerIndex, AnchorFor(world.Players[_supporters[0]]),
                        world.AttackSign(Team), false);
            }

            // Smooth GK line scale calibrated so all styles track line height (r >= 0.88) without drifting above 11 m defending.
            float gkSweepScale = TeamAIMath.Lerp(0.72f, 1.06f, Effective.Depth);
            if (_boxDefending) gkSweepScale *= 1f - 0.14f * BoxGuard;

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

                // Goalkeeper: clamp sweeper depth against ACTUAL deepest defender min(BackLineDepth, _actualBackLineDepth)
                // and pass latched sweep state so committed sweeps never abort mid-rush on ball deceleration!
                if (p.Role == TeamAIRole.GK)
                {
                    float safeGkLine = Math.Min(BackLineDepth, _actualBackLineDepth);
                    if (SetPieceRoutineActive && SetPieces.Roles[i] == TeamAISetPieceRole.Goalkeeper)
                    {
                        _gkSweepLatched = false;
                        SetMove(ref cmd, p, SetPieces.Targets[i], TeamAIMath.FlatDistance(p.Position, SetPieces.Targets[i]) > 10f,
                            TeamAIIntent.GKPosition);
                    }
                    else if (setPiece || (hasPossession && ownerIndex >= 0))
                    {
                        _gkSweepLatched = false;
                        var gkPos = TeamAIGoalkeeper.PositionTarget(ball, sign, pitch, safeGkLine, gkSweepScale);
                        float gkCurD = TeamAIMath.Depth(p.Position.Z, sign, pitch);
                        bool gkBehindDanger = gkCurD > safeGkLine - 0.045f && gkCurD > 0.07f;
                        SetMove(ref cmd, p, gkPos, gkBehindDanger, TeamAIIntent.GKPosition);
                    }
                    else
                    {
                        TeamAIGoalkeeper.Decide(world, i, safeGkLine, hasPossession, ownerIndex < 0 ? Trajectory : null,
                            _ballModel, gkSweepScale, ref _gkSweepLatched, ref cmd);
                        // When GK commits to sweeping or claiming a loose ball, suppress outfield ChaserIndex so
                        // CBs screen the attacker instead of racing their own keeper for the same ball!
                        if (cmd.Intent == TeamAIIntent.GKSweep || cmd.Intent == TeamAIIntent.GKClaim)
                            ChaserIndex = -1;
                    }
                    continue;
                }

                if (SetPieceRoutineActive && SetPieces.Roles[i] != TeamAISetPieceRole.None)
                {
                    var t = SetPieces.Targets[i];
                    var role = SetPieces.Roles[i];
                    bool marker = role == TeamAISetPieceRole.Marker;
                    float spDist = TeamAIMath.FlatDistance(p.Position, t);
                    bool spSprint = spDist > 2.2f;
                    if (RoutineRoleDrifts(role, SetPieces.Kind))
                        SetHold(ref cmd, p, world, t, SimVec3.Zero, spSprint,
                            TeamAIIntent.HoldShape, false, false, SetPieceDriftScale);
                    else
                        SetMove(ref cmd, p, t, spSprint,
                            marker ? TeamAIIntent.Mark : TeamAIIntent.HoldShape);
                    if (spSprint) { cmd.Sprint = true; cmd.SpeedLimit = p.MaxSpeed; }
                    else if (spDist < 1.6f && SetPieces.Kind != TeamAISetPieceKind.CornerAgainst) { cmd.SpeedLimit = 1.2f; }
                    if (marker && SetPieces.MarkIndex[i] >= 0) cmd.TargetPlayerId = world.Players[SetPieces.MarkIndex[i]].Id;
                    continue;
                }

                if (setPiece)
                {
                    DecideSetPiece(world, i, anchor, ball, sign, phase, ref cmd);
                    continue;
                }

                // Loose ball: the best interceptor goes for it (inside our own box, a defending CB/FB stays strictly
                // goal-side of any nearby receiver at the reception point so crosses & box passes are tightly contested!).
                if (i == ChaserIndex)
                {
                    bool ours = world.Ball.LastTouchTeam == Team && hasPossession;
                    var cp = chasePoint;
                    if (!ours && ballDepth < 0.24f && (p.Role == TeamAIRole.CB || p.Role == TeamAIRole.FB))
                    {
                        int nearAtt = NearestOpponentIndex(world, chasePoint, out float attDist);
                        if (nearAtt >= 0 && attDist < 4.5f)
                        {
                            var ownG = TeamAIMath.OwnGoal(sign, pitch);
                            cp = TeamAIMath.ClampToPitch(chasePoint + TeamAIMath.FlatDirection(chasePoint, ownG) * 0.55f, pitch, 0.4f);
                        }
                    }
                    bool urgentChase = !ours || TeamAIMath.FlatDistance(p.Position, cp) > 8.5f;
                    SetMoveTracking(ref cmd, p, cp, world.Ball.Velocity, urgentChase, ours ? TeamAIIntent.Receive : TeamAIIntent.ChaseBall);
                    continue;
                }

                if (inPossession)
                    DecideAttackingOffBall(world, pc, i, anchor, ownerIndex, phase, sign, ref runners, ref overlappers, ref cmd);
                else
                    DecideDefending(world, i, anchor, ownerIndex, phase, sign, ref cmd);
            }

            if (openPlay)
                EnforceCompactnessAndSpacing(world, phase, inPossession, ownerIndex, sign, output);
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
            if (world.IsBroadcastTempo && !setPiece && p.Role != TeamAIRole.GK)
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
                OffsideDepth = OffsideDepth,
                LineSpeed = _lineSpeed,
                HasOverlapRunner = _overlapRunnerIndex >= 0,
                OverlapRunnerIndex = _overlapRunnerIndex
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
                    _thirdManActive = true;
                    _thirdManOrigin = p.Position;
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

            // Coordinated Final-Third 4-Zone Box-Run Coordinator (stays active through pass/cross flight too!).
            if (ownerOurs || (ownerIndex < 0 && TeamAIFormationShape.InPossession(phase)))
            {
                float ballDepthNow = TeamAIMath.Depth(world.Ball.Position.Z, sign, pitch);
                for (int bs = 0; bs < 4; bs++)
                {
                    if (_boxSlotPlayer[bs] != i) continue;
                    var bTarget = _boxSlotTarget[bs];
                    float bDepth = TeamAIMath.Depth(bTarget.Z, sign, pitch);
                    if (bs < 2)
                    {
                        // Near Post (0) & Far Post (1): release cleanly into 6-yard post corridors (>= 92 m) on final-third entries.
                        float cap = (ballDepthNow >= 0.60f || (int)Effective.Mentality > 0)
                            ? Math.Max(onsideDepth - 0.004f, Math.Min(0.958f, Math.Max(ballDepthNow + 0.08f, 0.905f)))
                            : Math.Max(onsideDepth - 0.005f, ballDepthNow + 0.05f);
                        if (bDepth > cap && bDepth > 0.5f)
                            bTarget = new SimVec3(bTarget.X, 0f, TeamAIMath.DepthToZ(cap, sign, pitch));
                    }
                    else if (bs == 2)
                    {
                        // Cutback / Penalty Spot: strictly staggered behind the near/far-post runners (88.5-90.5 m, >= 5.5 m behind posts).
                        float cap = (int)Effective.Mentality > 0
                            ? Math.Min(0.875f, Math.Max(0.835f, onsideDepth - 0.025f))
                            : Math.Min(0.862f, Math.Max(0.815f, onsideDepth - 0.042f));
                        if (bDepth > cap && bDepth > 0.5f)
                            bTarget = new SimVec3(bTarget.X, 0f, TeamAIMath.DepthToZ(cap, sign, pitch));
                    }
                    else if (bs == 3 && (ballDepthNow >= 0.80f || (int)Effective.Mentality > 0))
                    {
                        // Pull edge-of-box runner cleanly up to the D / inside edge when ball reaches byline or when chasing!
                        float edgeZ = TeamAIMath.DepthToZ((int)Effective.Mentality > 0 ? 0.875f : 0.838f, sign, pitch);
                        bTarget = new SimVec3(bTarget.X, 0f, edgeZ);
                    }
                    var bIntent = bs == 0 ? TeamAIIntent.BoxNearPost
                        : bs == 1 ? TeamAIIntent.BoxFarPost
                        : bs == 2 ? TeamAIIntent.BoxCutback
                        : TeamAIIntent.BoxEdge;
                    bool bSprint = ((int)Effective.Mentality > 0 || bs < 3) && TeamAIMath.FlatDistance(p.Position, bTarget) > 1.8f && p.Stamina > 0.22f;
                    SetMove(ref cmd, p, bTarget, bSprint, bIntent);
                    if (bSprint && (bs < 2 || (int)Effective.Mentality > 0)) cmd.SpeedLimit = p.MaxSpeed;
                    else if (!bSprint) cmd.SpeedLimit = Math.Min(p.MaxSpeed, (int)Effective.Mentality > 0 ? 6.2f : 4.6f);
                    return;
                }
            }

            // Run in behind, timed right on the last defender's shoulder with a genuine curved arc through the gap.
            // Unified across all shipped match lengths (zero MatchLengthScale step forks!).
            bool behindBall = myDepth < TeamAIMath.Depth(world.Ball.Position.Z, sign, pitch) - 0.02f;
            bool lateRunner = p.Role == TeamAIRole.CM && Effective.ForwardRuns >= 0.70f &&
                              phase == TeamAIPhase.FinalThird && (_running[i] || _restBehind - (behindBall ? 1 : 0) >= RestDefenders);
            // Third-man midfielder run into vacated channel when a forward checks short to feet.
            bool thirdManRunner = _thirdManActive && (p.Role == TeamAIRole.CM || p.Role == TeamAIRole.AM) &&
                                  TeamAIMath.FlatDistance(p.Position, _thirdManOrigin) < 18f &&
                                  (_restBehind - (behindBall ? 1 : 0) >= RestDefenders);
            bool amChannelRunner = p.Role == TeamAIRole.AM && Effective.ForwardRuns >= 0.40f;
            int maxRun = Effective.MaxRunners + ((TransitionBreakActive && Effective.TransitionDrive > 0.45f) ? 1 : 0);
            if (ownerOurs && (attacking || TransitionBreakActive) && runners < maxRun &&
                (p.Role == TeamAIRole.ST || p.Role == TeamAIRole.W || amChannelRunner || lateRunner || thirdManRunner))
            {
                var owner = world.Players[ownerIndex];
                float ownerDepth = TeamAIMath.Depth(owner.Position.Z, sign, pitch);
                // Do not sprint in behind while our CB/GK is pressed in own-third BuildUp (< 0.34 depth); check short as an outlet instead!
                bool buildUpLocked = phase == TeamAIPhase.BuildUp && ownerDepth < 0.34f;
                float ownerPressure = TeamAIOnBall.NearestOpponentDistance(world, Team, owner.Position);
                bool ownerHasTime = !buildUpLocked && ownerPressure > TeamAIOnBall.BlockSafe + 0.45f && SimVec3.Dot(owner.Facing, new SimVec3(0f, 0f, sign)) > 0.15f;
                bool continuing = _running[i] && world.Time - _runStart[i] < 3.2f && myDepth < 0.96f;
                bool spinning = world.Time < _spinUntil[i];
                // On transition breaks OR shoulder runs vs any mid/high defensive line (> 38 m), ALL styles (including Possession!)
                // threaten in behind when NOT tightly marked (tightly marked forwards still CheckRun to feet first!).
                NearestOpponentIndex(world, p.Position, out float runMarkDist);
                var ownerNow = world.Players[ownerIndex];
                bool creatorFacingGoal = (ownerNow.Role == TeamAIRole.AM || ownerNow.Role == TeamAIRole.CM) &&
                                         SimVec3.Dot(ownerNow.Facing, new SimVec3(0f, 0f, sign)) > 0.25f;
                bool loneStChannelTrigger = p.Role == TeamAIRole.ST && creatorFacingGoal && OffsideDepth > 0.36f &&
                                            ownerDepth >= 0.34f && myDepth >= OffsideDepth - 0.16f && myDepth <= OffsideDepth - 0.002f;
                bool shoulderReady = loneStChannelTrigger ||
                                     ((p.Role == TeamAIRole.ST || p.Role == TeamAIRole.W) && runMarkDist >= TightMarkDistance + 0.4f &&
                                      world.Time >= _checkUntil[i] + 1.5f && OffsideDepth > 0.36f && ownerDepth >= 0.34f &&
                                      myDepth >= OffsideDepth - 0.13f && myDepth <= OffsideDepth - 0.002f);
                bool counterBurst = TransitionBreakActive && myDepth >= ownerDepth - 0.08f && myDepth < OffsideDepth - 0.015f;
                float lineWin = (spinning || thirdManRunner || lateRunner) ? 0.125f : 0.075f;
                bool nearLine = counterBurst || shoulderReady ||
                                (myDepth >= OffsideDepth - lineWin && myDepth <= OffsideDepth - 0.002f);
                if (TransitionBreakActive && !ownerHasTime) ownerHasTime = ownerPressure > TeamAIOnBall.BlockSafe;
                bool spaceBehind = OffsideDepth < 0.93f;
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
                        // Unified reaction-scaled line-perception noise (deterministic via Rng, role-agnostic):
                        // offsides emerge organically from passer-release lag + runner reaction vs defensive step-ups.
                        _runLineBias[i] = Rng.NextSigned() * 0.0046f * (1.26f - 0.55f * p.Reactions) - 0.0022f;
                    }
                    else if (GapRuns && !_userLine[i] && world.Time - _gapEvalAt[i] >= GapRefresh)
                    {
                        float nx = GapRunX(world, p, sign);
                        if (TeamAIMath.Abs(nx - _runX[i]) > 2f) _runX[i] = nx;
                        _gapEvalAt[i] = world.Time;
                    }
                    if (start && behindBall) _restBehind--;
                    runners++;
                    // Unified perception-latency offside model (200-300 ms line-read lag scaled by 1 - Reactions):
                    // offsides emerge organically from runner commitment vs defensive line step-up across all styles.
                    float delayTicks = TeamAIMath.Clamp(TeamAIMath.Lerp(2.0f, 3.0f, 1f - p.Reactions), 1.8f, 3.0f);
                    int idxA = (_offsideHistHead - (int)delayTicks) & 3;
                    int idxB = (_offsideHistHead - Math.Min(3, (int)delayTicks + 1)) & 3;
                    float frac = delayTicks - (int)delayTicks;
                    float perceivedLine = TeamAIMath.Lerp(_offsideHist[idxA], _offsideHist[idxB], frac);
                    float stepUpComp = Math.Max(0f, -_lineSpeed) * 0.22f / pitch.Length;
                    float safeLine = perceivedLine - 0.0160f - stepUpComp;
                    // Role-agnostic curved-run timing: hold slightly when carrier hasn't turned forward yet.
                    bool passerFacingFwd = !ownerOurs || SimVec3.Dot(world.Players[ownerIndex].Facing, new SimVec3(0f, 0f, sign)) > 0.28f;
                    float prematureHold = !passerFacingFwd ? 0.0032f : 0f;
                    float latGap = TeamAIMath.Abs(p.Position.X - _runX[i]);
                    float curveHold = TeamAIMath.Clamp01((latGap - 1.5f) / 6.5f) * 0.012f + prematureHold;
                    float burstDepth = latGap < 2.8f ? safeLine - prematureHold + _runLineBias[i] : safeLine - curveHold + _runLineBias[i];
                    float maxRunSpread = Math.Min(0.94f, Math.Max(BackLineDepth, _actualBackLineDepth) + TeamAIMath.Lerp(0.35f, 0.44f, Effective.Depth));
                    float targetDepth = myDepth < safeLine - 0.05f
                        ? TeamAIMath.Clamp(Math.Min(safeLine, myDepth + 0.24f), 0.50f, maxRunSpread)
                        : TeamAIMath.Clamp(burstDepth, 0.50f, maxRunSpread);
                    float targetX = _runX[i];
                    var target = TeamAIMath.ClampToPitch(new SimVec3(targetX, 0f, TeamAIMath.DepthToZ(targetDepth, sign, pitch)), pitch, 1.5f);
                    bool sprintRun = p.Stamina > 0.32f && (CounterActive || p.Role != TeamAIRole.ST || ownerDepth > 0.52f);
                    SetMoveTracking(ref cmd, p, target, LineVelocity(sign), sprintRun, TeamAIIntent.RunInBehind);
                    return;
                }
            }
            _running[i] = false;

            // Utility-driven CheckRun: tightly marked forwards check short to feet in BuildUp/Progression/FinalThird;
            // unpressured link-up checks only fire in middle-third Progression (preventing own-half ST spam & 20:1 FinalThird checks).
            if (CheckRuns && ownerOurs && (attacking || phase == TeamAIPhase.BuildUp) && i != _supporters[0] && i != _supporters[1] && forwardRole)
            {
                var owner = world.Players[ownerIndex];
                float ownerDepthCk = TeamAIMath.Depth(owner.Position.Z, sign, pitch);
                float toOwner = TeamAIMath.FlatDistance(p.Position, owner.Position);
                int marker = NearestOpponentIndex(world, p.Position, out float markDist);
                float ownerPress = TeamAIOnBall.NearestOpponentDistance(world, Team, owner.Position);
                bool partnerChecking = p.Role == TeamAIRole.ST && AnyTeammateChecking(world, i, TeamAIRole.ST);
                bool tightMark = markDist < TightMarkDistance;
                bool carrierFacingForward = SimVec3.Dot(owner.Facing, new SimVec3(0f, 0f, sign)) > 0.15f;
                bool linkOpportunity = p.Role == TeamAIRole.ST && !partnerChecking && carrierFacingForward &&
                                       ownerDepthCk >= 0.40f && ownerDepthCk < 0.64f &&
                                       (owner.Role == TeamAIRole.CM || owner.Role == TeamAIRole.DM || owner.Role == TeamAIRole.FB) &&
                                       toOwner > 11f && toOwner < 28f && (markDist > 2.6f || ownerPress < 5.5f);
                if (world.Time >= _checkCooldown[i] && toOwner > 11f && toOwner < 35f && (tightMark || linkOpportunity) &&
                    Rng.NextFloat() >= Difficulty.LapseChance)
                {
                    _checkUntil[i] = world.Time + CheckRunSeconds;
                    _checkCooldown[i] = world.Time + (tightMark ? CheckRunCooldown : 4.2f);
                    _checkMarker[i] = marker;
                    _checkResolved[i] = false;
                    var spot = p.Position + TeamAIMath.FlatDirection(p.Position, owner.Position) * 6f;
                    // Bound striker CheckRuns to central & half-space channels (never drifting onto own touchline!).
                    if (p.Role == TeamAIRole.ST) spot = new SimVec3(TeamAIMath.Clamp(spot.X, -18f, 18f), 0f, spot.Z);
                    spot = TeamAIMath.ClampToPitch(spot, pitch, 1.5f);
                    SetMove(ref cmd, p, spot, false, TeamAIIntent.CheckRun);
                    _thirdManActive = true;
                    _thirdManOrigin = p.Position;
                    return;
                }
            }

            // Full-back / Wing-back Overlap (outside touchline) & Inverted Underlap (inside half-space) + Weak-side Tuck.
            // Latched overlap sprints stay alive through friendly pass flight (ownerIndex < 0) so 4-back FBs arrive
            // past the wide carrier instead of aborting mid-stride on every pass.
            bool backThree = TeamAIFormations.CentreBacks(Effective.Formation) >= 3;
            bool restOk = _restBehind - (behindBall ? 1 : 0) >= RestDefenders || Effective.ForwardRuns >= 0.45f;
            float joinDepth = TeamAIMath.Lerp(0.70f, 0.28f, Effective.ForwardRuns);
            if (ownerOurs && p.Role == TeamAIRole.FB && (attacking || TransitionBreakActive))
            {
                SimVec3 refPos = ownerOurs ? world.Players[ownerIndex].Position : world.Ball.Position;
                float refDepth = TeamAIMath.Depth(refPos.Z, sign, pitch);
                bool sameSide = refPos.X * anchor.X > 0f && TeamAIMath.Abs(refPos.X) > 3.0f;
                bool fbCloseEnough = TeamAIMath.FlatDistance(p.Position, refPos) < 48f;
                bool carrierRole = ownerOurs &&
                    (world.Players[ownerIndex].Role == TeamAIRole.W || world.Players[ownerIndex].Role == TeamAIRole.CM ||
                     world.Players[ownerIndex].Role == TeamAIRole.AM || world.Players[ownerIndex].Role == TeamAIRole.DM ||
                     (backThree && world.Players[ownerIndex].Role == TeamAIRole.ST));
                bool latched = world.Time < _fbRunUntil[i] && _fbRunMode[i] > 0 && sameSide && refDepth > joinDepth - 0.10f && fbCloseEnough;
                if (overlappers == 0 && (latched || (restOk && sameSide && fbCloseEnough && carrierRole && refDepth > joinDepth)))
                {
                    overlappers++;
                    if (behindBall) _restBehind--;
                    float side = anchor.X > 0f ? 1f : -1f;
                    // Release the single latched ball-side FB cleanly past the wide carrier while the two CBs +
                    // weak-side FB maintain a flat 3+1 rest defence behind the ball.
                    float cbCap = backThree
                        ? 0.90f
                        : Math.Min(0.84f, Math.Max(Math.Max(BackLineDepth, _actualBackLineDepth) + (ownerOurs ? 0.20f : 0.14f), refDepth + 0.05f));
                    float maxOvlDepth = (int)Effective.Mentality > 0 ? Math.Min(onsideDepth, 0.88f) : Math.Min(onsideDepth, cbCap);
                    float depth = Math.Min(Math.Max(refDepth + 0.13f, myDepth + 0.11f), maxOvlDepth);
                    bool preferUnderlap;
                    if (latched)
                    {
                        preferUnderlap = _fbRunMode[i] == 2;
                    }
                    else
                    {
                        bool carrierPinnedTouchline = TeamAIMath.Abs(refPos.X) > 25.5f;
                        bool carrierFacingInward = ownerOurs && world.Players[ownerIndex].Facing.X * side < -0.15f;
                        bool fbInsideOrLevel = TeamAIMath.Abs(p.Position.X) <= TeamAIMath.Abs(refPos.X) + 0.5f;
                        preferUnderlap = carrierPinnedTouchline && !carrierFacingInward && fbInsideOrLevel;
                        _fbRunMode[i] = preferUnderlap ? 2 : 1;
                        _fbRunUntil[i] = world.Time + 2.9f;
                    }
                    if (!preferUnderlap) _overlapSide = side;
                    _overlapRunnerIndex = i;
                    float targetX = preferUnderlap
                        ? side * Math.Min(pitch.HalfWidth * 0.42f, Math.Max(7.0f, TeamAIMath.Abs(refPos.X) - 6.0f))
                        : side * (pitch.HalfWidth - 1.4f);
                    var target = TeamAIMath.ClampToPitch(new SimVec3(targetX, 0f, TeamAIMath.DepthToZ(depth, sign, pitch)), pitch, 1.2f);
                    bool behindCarrier = myDepth < refDepth + 0.06f;
                    bool ovlSprint = behindCarrier || (p.Stamina > 0.20f && TeamAIMath.FlatDistance(p.Position, target) > 1.8f);
                    SetMove(ref cmd, p, target, ovlSprint, preferUnderlap ? TeamAIIntent.Underlap : TeamAIIntent.Overlap);
                    if (ovlSprint) cmd.SpeedLimit = p.MaxSpeed;
                    else cmd.SpeedLimit = Math.Min(p.MaxSpeed, 5.8f);
                    return;
                }
                if (ownerOurs) _fbRunMode[i] = 0;
                // Weak-side FB rest-defense tuck-in for 4-back formations only (3-back systems already keep 3 CBs + DM
                // in rest defense so their far-side wing-back holds full touchline width & height for diagonal switches!).
                if (ownerOurs && !backThree && !sameSide && TeamAIMath.Abs(refPos.X) > 7.5f && refDepth > 0.34f)
                {
                    float side = anchor.X >= 0f ? 1f : -1f;
                    float tuckX = 10.6f;
                    float tuckDepth = TeamAIMath.Clamp(Math.Min(BackLineDepth, _actualBackLineDepth) + 0.01f, 0.18f, Math.Min(refDepth - 0.08f, 0.50f));
                    var tuckSpot = TeamAIMath.ClampToPitch(new SimVec3(side * tuckX, 0f, TeamAIMath.DepthToZ(tuckDepth, sign, pitch)), pitch, 1.5f);
                    SetHold(ref cmd, p, world, tuckSpot, AnchorVelocityFor(p), false, TeamAIIntent.HoldShape, true, false, 1.0f, ownerIndex);
                    return;
                }
            }

            // Support the ball carrier with an open passing triangle angle.
            if (ownerOurs && (i == _supporters[0] || i == _supporters[1]))
            {
                var raw = i == _supporters[0] ? _firstSupportSpot : FindSupportSpot(world, pc, i, ownerIndex, anchor, sign, true);
                var spot = SpaceFromCarrier(world, ownerIndex, raw);
                float sd = TeamAIMath.FlatDistance(p.Position, spot);
                SetMove(ref cmd, p, spot, sd > TeamAITempo.SupportSprintDistance && p.Stamina > 0.38f, TeamAIIntent.Support);
                cmd.SpeedLimit = TeamAITempo.SupportSpeed(sd, Difficulty.Theta);
                return;
            }

            // Striker CB-pinning: default high-line reference in Progression/FinalThird (continuous, zero 0.58 cliff)
            // so the number 9 always leads the attack line ahead of wingers & AM and pins opposing centre-backs at realistic jog pace.
            // Twin strikers split left/right channels (>= 7 m apart); low-depth styles cap ahead-of-line spread <= 29 m
            // so turnovers never leave strikers 55 m upfield (>50 m stretch & 14+ km mileage).
            if (ownerOurs && attacking && p.Role == TeamAIRole.ST)
            {
                float pinX = GapRunX(world, p, sign);
                float slotLat = TeamAIFormations.GetSlot(Effective.Formation, p.FormationSlot).Lateral * sign;
                if (TeamAIMath.Abs(slotLat) > 0.05f)
                    pinX = slotLat < 0f ? TeamAIMath.Clamp(pinX, -11.5f, -3.5f) : TeamAIMath.Clamp(pinX, 3.5f, 11.5f);
                else
                    pinX = TeamAIMath.Clamp(pinX, -10.5f, 10.5f);
                float maxPinAhead = TeamAIMath.Lerp(0.24f, 0.33f, Effective.Depth);
                float pinDepth = TeamAIMath.Clamp(Math.Min(onsideDepth - 0.008f, Math.Min(BackLineDepth, _actualBackLineDepth) + maxPinAhead), 0.42f, 0.92f);
                var pinSpot = TeamAIMath.ClampToPitch(new SimVec3(pinX, 0f, TeamAIMath.DepthToZ(pinDepth, sign, pitch)), pitch, 1.5f);
                SetHold(ref cmd, p, world, pinSpot, LineVelocity(sign), false,
                    TeamAIIntent.PinLine, false, false, 0.45f, ownerIndex);
                cmd.SpeedLimit = Math.Min(cmd.SpeedLimit > 0f ? cmd.SpeedLimit : 3.5f, 3.5f);
                return;
            }
            // Rest-defence lock (3+1 / 2+1): keep CBs and holding DM strictly goal-side of BOTH the ball AND the
            // deepest opposing counter outlet; high-depth Possession/HighPress CBs squeeze up to 48-56 m when safe.
            bool singlePivotDm = p.Role == TeamAIRole.DM && TeamAIFormationShape.SingleHolder(Effective.Formation) == p.FormationSlot;
            if (ownerOurs && attacking && (p.Role == TeamAIRole.CB || (p.Role == TeamAIRole.DM && (singlePivotDm || (i != _supporters[0] && i != _supporters[1])))))
            {
                var rdSpot = ShapeSpotFor(p);
                float deepestOppAtt = 0.99f;
                for (int oj = 0; oj < world.PlayerCount; oj++)
                {
                    ref readonly var op = ref world.Players[oj];
                    if (!op.Active || op.Team == Team || op.Role == TeamAIRole.GK) continue;
                    float od = TeamAIMath.Depth(op.Position.Z, sign, pitch);
                    if (od < deepestOppAtt) deepestOppAtt = od;
                }
                float ballD = TeamAIMath.Depth(world.Ball.Position.Z, sign, pitch);
                float highLineCap = TeamAIMath.Lerp(0.42f, 0.56f, Effective.Depth);
                float minSqueezeFloor = Math.Max(0.24f, Math.Min(highLineCap, ballD - 0.28f));
                float oppCbCeiling = Math.Max(0.16f, deepestOppAtt - 0.045f);
                float oppDmCeiling = Math.Max(0.20f, deepestOppAtt - 0.015f);
                float maxRestDepth = p.Role == TeamAIRole.CB
                    ? Math.Min(oppCbCeiling, Math.Max(minSqueezeFloor, Math.Min(highLineCap, ballD - 0.15f)))
                    : Math.Min(oppDmCeiling, Math.Max(minSqueezeFloor + 0.04f, Math.Min(highLineCap + 0.04f, ballD - 0.10f)));
                if ((int)Effective.Mentality >= 2) maxRestDepth += 0.04f;
                float rdDepth = Math.Min(TeamAIMath.Depth(rdSpot.Z, sign, pitch), maxRestDepth);
                rdSpot = new SimVec3(rdSpot.X, 0f, TeamAIMath.DepthToZ(rdDepth, sign, pitch));
                bool rdUrgent = TeamAIMath.Depth(p.Position.Z, sign, pitch) > rdDepth + 0.05f;
                SetHold(ref cmd, p, world, rdSpot, AnchorVelocityFor(p), rdUrgent, TeamAIIntent.HoldShape, false, false, 1.0f, ownerIndex);
                if (rdUrgent) { cmd.Sprint = true; cmd.SpeedLimit = p.MaxSpeed; }
                return;
            }
            // Low-commitment defensive styles (ParkTheBus / deep Counter): keep midfielders/FBs behind the ball
            // in Progression & FinalThird so at least 6 players protect against transition counters (Bus Rec6 p90 <= 3.0 s)!
            if (ownerOurs && (phase == TeamAIPhase.Progression || phase == TeamAIPhase.FinalThird) && Effective.ForwardRuns < 0.36f && (int)Effective.Mentality <= 0 &&
                (p.Role == TeamAIRole.FB || p.Role == TeamAIRole.CM || p.Role == TeamAIRole.DM) && _restBehind < 6)
            {
                float ballD = TeamAIMath.Depth(world.Ball.Position.Z, sign, pitch);
                var shapeHold = ShapeSpotFor(p);
                float capD = Math.Min(TeamAIMath.Depth(shapeHold.Z, sign, pitch), Math.Max(0.20f, ballD - 0.04f));
                var holdBehind = new SimVec3(shapeHold.X, 0f, TeamAIMath.DepthToZ(capD, sign, pitch));
                SetHold(ref cmd, p, world, holdBehind, AnchorVelocityFor(p), false, TeamAIIntent.HoldShape, false, false, 1.0f, ownerIndex);
                return;
            }
            // Trailing late-game attacking surge: when chasing a goal (Mentality > 0) and ball enters the attacking third,
            // push free CMs/AMs/Wingers/FBs outside the 4 box slots into STAGGERED lanes so 3.5-4.5 players flood the box
            // WITHOUT stacking onto the same depth line!
            if (ownerOurs && (int)Effective.Mentality > 0 && (p.Role == TeamAIRole.CM || p.Role == TeamAIRole.AM || p.Role == TeamAIRole.W || p.Role == TeamAIRole.FB))
            {
                float bDepthCh = TeamAIMath.Depth(world.Ball.Position.Z, sign, pitch);
                if (bDepthCh >= 0.55f && myDepth < 0.85f)
                {
                    float chX = TeamAIMath.Clamp(anchor.X * 0.80f, -18f, 18f);
                    float roleDepth = p.Role == TeamAIRole.W ? 0.885f : (p.Role == TeamAIRole.AM ? 0.850f : 0.812f);
                    float chDepth = Math.Min(onsideDepth - 0.01f, roleDepth);
                    var chSpot = TeamAIMath.ClampToPitch(new SimVec3(chX, 0f, TeamAIMath.DepthToZ(chDepth, sign, pitch)), pitch, 1.5f);
                    SetMove(ref cmd, p, chSpot, TeamAIMath.FlatDistance(p.Position, chSpot) > 2.0f, TeamAIIntent.BoxEdge);
                    cmd.SpeedLimit = p.MaxSpeed;
                    return;
                }
            }

            // Wingers & between-the-lines AM:
            // - Possession wingers (Width <= 0.42) invert into half-spaces (~13-16 m), while WingPlay holds touchlines;
            // - AM reads opponent defensive and midfield lines live to occupy the half-space pocket between the lines!
            var shapeSpot = ShapeSpotFor(p);
            var t = shapeSpot;
            var intent = TeamAIIntent.HoldShape;
            if (p.Role == TeamAIRole.AM && ownerOurs && attacking)
            {
                float oppDefSum = 0f, oppMidSum = 0f;
                int oppDefCnt = 0, oppMidCnt = 0;
                for (int oj = 0; oj < world.PlayerCount; oj++)
                {
                    ref readonly var op = ref world.Players[oj];
                    if (!op.Active || op.Team == Team || op.Role == TeamAIRole.GK) continue;
                    float od = TeamAIMath.Depth(op.Position.Z, sign, pitch);
                    if (op.Role == TeamAIRole.CB || op.Role == TeamAIRole.FB) { oppDefSum += od; oppDefCnt++; }
                    else if (op.Role == TeamAIRole.DM || op.Role == TeamAIRole.CM) { oppMidSum += od; oppMidCnt++; }
                }
                float oppDefLine = oppDefCnt > 0 ? oppDefSum / oppDefCnt : OffsideDepth;
                float oppMidLine = oppMidCnt > 0 ? oppMidSum / oppMidCnt : Math.Max(0.45f, oppDefLine - 0.14f);
                float betweenDepth = TeamAIMath.Clamp(0.5f * (oppDefLine + oppMidLine), 0.46f, Math.Min(onsideDepth - 0.025f, 0.80f));
                // Occupy the half-space opposite the ball-side winger (or ball-side half-space when ball is central).
                var ballFlatAm = TeamAIMath.Flat(world.Ball.Position);
                float hsSign = TeamAIMath.Abs(ballFlatAm.X) > 14f ? (ballFlatAm.X >= 0f ? -1f : 1f) : (ballFlatAm.X >= 0f ? 1f : -1f);
                t = new SimVec3(hsSign * 13.8f, 0f, TeamAIMath.DepthToZ(betweenDepth, sign, pitch));
            }
            if (p.Role == TeamAIRole.W)
            {
                var ballFlat = TeamAIMath.Flat(world.Ball.Position);
                float mySide = anchor.X >= 0f ? 1f : -1f;
                bool farWinger = TeamAIMath.Abs(ballFlat.X) > 8f && anchor.X * ballFlat.X < 0f;
                bool fbOverlappingMySide = _overlapSide * mySide > 0.5f;
                bool invertPossessionWinger = Effective.Width <= 0.42f && phase != TeamAIPhase.BuildUp;
                if (fbOverlappingMySide || invertPossessionWinger || (farWinger && phase == TeamAIPhase.FinalThird))
                {
                    float insideX = fbOverlappingMySide ? pitch.HalfWidth * 0.40f : pitch.HalfWidth * 0.44f;
                    t = new SimVec3(mySide * insideX, 0f, shapeSpot.Z);
                    intent = TeamAIIntent.HoldShape;
                }
                else
                {
                    float wWideX = TeamAIMath.Lerp(pitch.HalfWidth * 0.48f, pitch.HalfWidth - 2.3f, TeamAIMath.Clamp01((Effective.Width - 0.34f) / 0.62f));
                    t = new SimVec3(mySide * wWideX, 0f, shapeSpot.Z);
                    intent = TeamAIIntent.HoldWidth;
                }
            }
            float tDepth = TeamAIMath.Depth(t.Z, sign, pitch);
            if (tDepth > onsideDepth - 0.012f && tDepth > 0.5f)
                t = new SimVec3(t.X, 0f, TeamAIMath.DepthToZ(Math.Max(onsideDepth - 0.012f, 0.5f), sign, pitch)); // drift room
            bool isMid = p.Role == TeamAIRole.CM || p.Role == TeamAIRole.DM || p.Role == TeamAIRole.AM;
            bool isWb3 = backThree && p.Role == TeamAIRole.FB;
            float holdDist = TeamAIMath.FlatDistance(p.Position, t);
            SetHold(ref cmd, p, world, t, AnchorVelocityFor(p), holdDist > (isMid || isWb3 ? 11.5f : 15f) && p.Stamina > 0.38f, intent,
                false, intent == TeamAIIntent.HoldWidth, 1f, ownerOurs ? ownerIndex : -1);
            float jogFloor = isWb3 ? 3.7f : 5.0f;
            if ((isMid || isWb3) && holdDist > 4.0f && cmd.SpeedLimit > 0f && cmd.SpeedLimit < jogFloor)
                cmd.SpeedLimit = jogFloor;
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
                    if (avoidFirst && (TeamAIMath.FlatDistance(c, _firstSupportSpot) < 10.5f ||
                                       SimVec3.Dot(TeamAIMath.FlatDirection(from, c), firstDir) > 0.55f)) continue;
                    float control = pc.ControlAt(Team, c);
                    if (control < 0.28f && bestScore > 0.35f) continue;
                    float lane = TeamAIOnBall.InterceptionRisk(world, Team, from, c,
                        _ballModel.GroundPassTime(radius), false);
                    float drift = TeamAIMath.FlatDistance(c, anchor);
                    float score = control + 0.8f * (cDepth - ownerDepth) - 0.7f * lane -
                                  0.02f * Math.Max(0f, drift - 10f);
                    // Explicit angular sector spacing & anti-trio guard (>= 10.5 m from 1st supporter, >= 5.5 m from
                    // any other teammate so trio_4m_pct stays <= 1.5% and min_spacing p10 >= 2.4 m!).
                    if (avoidFirst)
                    {
                        float triDot = SimVec3.Dot(TeamAIMath.FlatDirection(from, c), firstDir);
                        if (triDot > -0.55f && triDot < 0.40f) score += 0.52f;
                        else score -= 0.45f;
                        if (TeamAIMath.FlatDistance(c, _firstSupportSpot) < 11.5f) score -= 0.70f;
                    }
                    for (int tm = 0; tm < world.PlayerCount; tm++)
                    {
                        if (tm == i || tm == ownerIndex || !world.Players[tm].Active || world.Players[tm].Team != Team || world.Players[tm].Role == TeamAIRole.GK) continue;
                        if (TeamAIMath.FlatSqrDistance(c, world.Players[tm].Position) < 30.25f) { score -= 0.85f; break; }
                    }
                    // Half-space pocket occupation & formation integrity on REALIZED support spots:
                    var myRole = world.Players[i].Role;
                    if (myRole == TeamAIRole.CB && ownerDepth < 0.40f)
                    {
                        for (int oc = 0; oc < world.PlayerCount; oc++)
                        {
                            if (oc == i || !world.Players[oc].Active || world.Players[oc].Team != Team || world.Players[oc].Role != TeamAIRole.CB) continue;
                            if (TeamAIMath.Abs(c.X - world.Players[oc].Position.X) < 12.0f) score -= 1.50f;
                        }
                    }
                    if (myRole == TeamAIRole.CM && TeamAIFormations.CentreBacks(Effective.Formation) >= 3)
                    {
                        float ax = TeamAIMath.Abs(c.X);
                        if (ax >= 10.0f && ax <= 16.5f) score += 0.72f;
                        else if (ax > 18.0f || ax < 8.0f) score -= 0.95f;
                    }
                    else if ((myRole == TeamAIRole.CM || myRole == TeamAIRole.AM) &&
                        TeamAIMath.Abs(c.X) >= 10.0f && TeamAIMath.Abs(c.X) <= 18.0f && cDepth >= ownerDepth - 0.03f)
                        score += 0.60f;
                    else if (myRole == TeamAIRole.DM && TeamAIFormationShape.SingleHolder(Effective.Formation) < 0 &&
                             TeamAIMath.Abs(c.X) >= 10.0f && TeamAIMath.Abs(c.X) <= 17.5f)
                        score += 0.52f;
                    else if (myRole == TeamAIRole.DM && TeamAIFormationShape.SingleHolder(Effective.Formation) >= 0 && TeamAIMath.Abs(c.X) > 13.5f)
                        score -= 0.45f;
                    if (myRole == TeamAIRole.AM && cDepth > OffsideDepth - 0.14f) score -= 1.05f;
                    if (myRole == TeamAIRole.AM && TeamAIMath.Abs(c.X) >= 10.0f && TeamAIMath.Abs(c.X) <= 17.5f && cDepth <= OffsideDepth - 0.14f)
                        score += 0.52f;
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

            bool oppPassInFlight = ownerIndex < 0 && world.Ball.LastTouchTeam >= 0 && world.Ball.LastTouchTeam != Team;
            if ((oppHasBall || oppPassInFlight) && (i == PresserIndex || i == SecondPresserIndex))
            {
                if (oppHasBall)
                {
                    DecidePresser(world, i, anchor, ownerIndex, phase, sign, i == SecondPresserIndex, ref cmd);
                    return;
                }
                // In-flight wide-pass trap anticipation: P2 sprints straight into the infield cover corridor BEFORE
                // the wide receiver traps the ball so wide traps arrive organized (P2 5-8 m inside!).
                var predWide = TeamAIMath.ClampToPitch(ball + world.Ball.Velocity.Flat * 0.45f, pitch, 1.0f);
                if (i == SecondPresserIndex && TeamAIMath.Abs(predWide.X) > pitch.HalfWidth - 17.0f)
                {
                    float inSgn = predWide.X >= 0f ? -1f : 1f;
                    var trapSpot = TeamAIMath.ClampToPitch(
                        new SimVec3(predWide.X + inSgn * 5.2f, 0f, predWide.Z - sign * 1.4f), pitch, 1.0f);
                    SetMoveTracking(ref cmd, p, trapSpot, world.Ball.Velocity.Flat * 0.4f, true, TeamAIIntent.CoverShadow);
                    cmd.SpeedLimit = p.MaxSpeed;
                    return;
                }
            }

            // Box defending: primary lane-blocker (_laneBlockers[0]) ALWAYS closes down the shooting lane;
            // secondary blockers (_laneBlockers[1..2]) screen smoothly via deepShieldU or when unassigned to a box mark.
            float deepShieldBox = TeamAIMath.SmoothStep(0.72f, 1.00f, BoxGuard) * TeamAIMath.SmoothStep(0.36f, 0.12f, Effective.ForwardRuns);
            bool shieldSecondary = deepShieldBox > 0.50f;
            if (_boxDefending && (i == _laneBlockers[0] || ((i == _laneBlockers[1] || i == _laneBlockers[2]) && (shieldSecondary || _markOfDefender[i] < 0))))
            {
                var goalMid = TeamAIMath.OwnGoal(sign, pitch);
                var dir = TeamAIMath.FlatDirection(ball, goalMid);
                float baseBlockDist = ballDepth < 0.275f ? 0.60f : (BoxGuard >= 0.70f ? 1.15f : LaneBlockDistance);
                float deepBlockDist = ballDepth < 0.36f ? 0.42f : 0.68f;
                float primaryBlockDist = TeamAIMath.Lerp(baseBlockDist, deepBlockDist, deepShieldBox);
                float secondGap = TeamAIMath.Lerp(2.20f, 1.00f, deepShieldBox);
                float thirdGap = TeamAIMath.Lerp(4.40f, 2.10f, deepShieldBox);
                float dist = i == _laneBlockers[0] ? primaryBlockDist : (i == _laneBlockers[1] ? primaryBlockDist + secondGap : primaryBlockDist + thirdGap);
                var spot = ball + dir * Math.Min(dist, TeamAIMath.FlatDistance(ball, goalMid) * 0.5f);
                if (i == _laneBlockers[1] && BoxGuard < 0.70f) spot = new SimVec3(spot.X * 0.5f, 0f, spot.Z);
                if (i == _laneBlockers[2]) spot = new SimVec3(spot.X * TeamAIMath.Lerp(0.35f, 1.0f, deepShieldBox), 0f, spot.Z);
                float sprintGate = TeamAIMath.Lerp(0.50f, 0.30f, deepShieldBox);
                bool blockSprint = (ballDepth < 0.29f || BoxGuard >= 0.70f)
                    ? TeamAIMath.FlatDistance(p.Position, spot) > sprintGate
                    : TeamAIMath.FlatDistance(p.Position, spot) > 6f;
                SetMoveTracking(ref cmd, p, spot, world.Players[ownerIndex].Velocity, blockSprint,
                    BoxGuard > 0f ? TeamAIIntent.CoverShadow : TeamAIIntent.Press);
                if (blockSprint && (ballDepth < 0.29f || BoxGuard >= 0.70f)) cmd.SpeedLimit = p.MaxSpeed;
                cmd.TargetPlayerId = world.Players[ownerIndex].Id;
                return;
            }

            // Track a runner bursting past our midfield: stay goal-side of him even while opponent pass is in flight!
            bool oppAttack = oppHasBall || (ownerIndex < 0 && world.Ball.LastTouchTeam >= 0 && world.Ball.LastTouchTeam != Team);
            int run = _trackTarget[i];
            if (oppAttack && run >= 0)
            {
                var rp = world.Players[run];
                var goalSideSpot = TeamAIMath.ClampToPitch(rp.Position + TeamAIMath.FlatDirection(rp.Position, ownGoal) * 1.1f, pitch, 0.5f);
                SetMoveTracking(ref cmd, p, goalSideSpot, rp.Velocity, TeamAIMath.FlatDistance(p.Position, goalSideSpot) > 2.2f, TeamAIIntent.Mark);
                cmd.TargetPlayerId = rp.Id;
                _oppTaken[run] = true;
                return;
            }

            // Never abandon an active penalty-box marking assignment to jog back to a formation anchor during Recovery!
            bool hasDangerMark = _markOfDefender[i] >= 0 &&
                                 (ballDepth < 0.30f || TeamAIMath.Depth(world.Players[_markOfDefender[i]].Position.Z, sign, pitch) < 0.26f);

            // Recovery & vertical block discipline: immediately after possession loss (< 3.2 s) or in Recovery,
            // non-pressing outfielders ahead of the ball sprint straight goal-side (cutting transition xG & Rec6 p90),
            // and overlapping 4-back FBs > 1.6 m ahead of CB line sprint straight back along Z to keep Back-4 p90 <= 2.8 m.
            float myDepthNow = TeamAIMath.Depth(p.Position.Z, sign, pitch);
            float refBack = Math.Min(BackLineDepth, _actualBackLineDepth);
            float distAheadLine = (myDepthNow - refBack) * pitch.Length;
            float styleMaxStretch = phase == TeamAIPhase.LowBlock ? 24.5f
                : (phase == TeamAIPhase.HighPress ? 33.5f : (phase == TeamAIPhase.CounterPress ? 32.0f : TeamAIMath.Lerp(25.5f, 32.5f, Effective.Depth)));
            bool attackerRole = p.Role == TeamAIRole.ST;
            bool freshLossSprint = (world.Time - _lossTime < 3.2f) && !attackerRole && myDepthNow > ballDepth - 0.03f &&
                                   (phase != TeamAIPhase.CounterPress || TeamAIMath.FlatDistance(p.Position, ball) > 9.5f);
            bool cpDropper = phase == TeamAIPhase.CounterPress && TeamAIMath.FlatDistance(p.Position, ball) > 10.5f;
            bool isFourBackRec = TeamAIFormations.CentreBacks(Effective.Formation) == 2;
            bool fbOverlapDebt = p.Role == TeamAIRole.FB && isFourBackRec && (myDepthNow - refBack) * pitch.Length > 0.5f;
            bool wbRecoverySprint = p.Role == TeamAIRole.FB && !isFourBackRec && (myDepthNow > ballDepth - 0.04f || myDepthNow > refBack + 0.12f) && phase != TeamAIPhase.HighPress;
            bool fbAheadOfBall = fbOverlapDebt || wbRecoverySprint || (p.Role == TeamAIRole.FB && myDepthNow > ballDepth + 0.02f && phase != TeamAIPhase.HighPress);
            if (!hasDangerMark && (phase == TeamAIPhase.Recovery || PhaseMachine.RecentBypassDrop || freshLossSprint || cpDropper || fbAheadOfBall) &&
                (myDepthNow > ballDepth - 0.04f || distAheadLine > styleMaxStretch || fbOverlapDebt))
            {
                float targetD = fbOverlapDebt
                    ? Math.Max(0.08f, refBack - 0.005f)
                    : Math.Max(0.10f, Math.Min(TeamAIMath.Depth(anchor.Z, sign, pitch), ballDepth - 0.08f));
                float stTargetD = TeamAIMath.Clamp(refBack + (styleMaxStretch - 2.0f) / pitch.Length, 0.24f, 0.88f);
                // Overlapping FB recovery: sprint straight back to CB line depth along Z (zero X detour until <= 1.2 m).
                float recX = (fbOverlapDebt && (myDepthNow - refBack) * pitch.Length > 1.2f) ? p.Position.X : anchor.X;
                var recTarget = p.Role == TeamAIRole.ST
                    ? new SimVec3(anchor.X, 0f, TeamAIMath.DepthToZ(stTargetD, sign, pitch))
                    : new SimVec3(recX, 0f, TeamAIMath.DepthToZ(targetD, sign, pitch));
                recTarget = TeamAIMath.ClampToPitch(recTarget, pitch, 1.5f);
                bool recSprint = !attackerRole || distAheadLine > styleMaxStretch;
                SetMove(ref cmd, p, recTarget, recSprint, TeamAIIntent.Recover);
                if (!attackerRole || recSprint) { cmd.Sprint = true; cmd.SpeedLimit = p.MaxSpeed; }
                else if (p.Role == TeamAIRole.ST && distAheadLine <= styleMaxStretch) { cmd.Sprint = false; cmd.SpeedLimit = Math.Min(p.MaxSpeed, distAheadLine > styleMaxStretch - 1.5f ? 5.2f : 3.6f); }
                else cmd.SpeedLimit = Math.Min(p.MaxSpeed, 4.2f);
                return;
            }
            if (!hasDangerMark && distAheadLine > styleMaxStretch)
            {
                bool stJogOnly = p.Role == TeamAIRole.ST && distAheadLine <= styleMaxStretch + 1.2f;
                SetMove(ref cmd, p, anchor, !stJogOnly, TeamAIIntent.Recover);
                cmd.SpeedLimit = stJogOnly ? Math.Min(p.MaxSpeed, 5.2f) : p.MaxSpeed;
                return;
            }

            // Dedicated shot-block role inside our 30 m shooting zone (< 0.295 depth): the single closest goal-side
            // unassigned defender (DM/CM anywhere < 0.295, or a single CB/FB within 4.5 m of a central shooter < 0.255
            // when no midfielder is within 3.5 m) closes urgently to 0.85 m on the ball-to-goal line!
            bool roleEligibleBlocker = p.Role == TeamAIRole.DM || p.Role == TeamAIRole.CM || p.Role == TeamAIRole.CB || p.Role == TeamAIRole.FB;
            if (oppHasBall && ballDepth < 0.295f && roleEligibleBlocker)
            {
                float dToShooter = TeamAIMath.FlatDistance(p.Position, ball);
                bool hasCriticalBoxMark = dToShooter >= 4.5f && _markOfDefender[i] >= 0 &&
                                          TeamAIMath.Depth(world.Players[_markOfDefender[i]].Position.Z, sign, pitch) < 0.23f;
                float presserDist = PresserIndex >= 0 ? TeamAIMath.FlatDistance(world.Players[PresserIndex].Position, ball) : 99f;
                bool presserGoalSide = PresserIndex >= 0 && TeamAIMath.Depth(world.Players[PresserIndex].Position.Z, sign, pitch) <= ballDepth + 0.015f;
                bool isGoalSideOfBall = TeamAIMath.Depth(p.Position.Z, sign, pitch) <= ballDepth + 0.030f;
                bool cbFbShortStep = (p.Role == TeamAIRole.CB || p.Role == TeamAIRole.FB) &&
                                     (ballDepth < 0.215f || (ballDepth < 0.260f && TeamAIMath.Abs(ball.X) < 18f && dToShooter < 6.0f));
                bool cbFbAllowedDepth = (p.Role == TeamAIRole.DM || p.Role == TeamAIRole.CM) || cbFbShortStep;
                bool presserTooFarOrBeaten = !presserGoalSide || presserDist > 1.75f || dToShooter < presserDist - 0.15f;
                if (!hasCriticalBoxMark && cbFbAllowedDepth && isGoalSideOfBall && dToShooter < 15.0f && presserTooFarOrBeaten)
                {
                    bool someoneCloserFree = false;
                    for (int k = 0; k < world.PlayerCount; k++)
                    {
                        if (k == i || k == PresserIndex) continue;
                        ref readonly var ok = ref world.Players[k];
                        if (!ok.Active || ok.Team != Team || ok.Role == TeamAIRole.GK) continue;
                        if (_markOfDefender[k] >= 0 && TeamAIMath.Depth(world.Players[_markOfDefender[k]].Position.Z, sign, pitch) < 0.22f) continue;
                        if (TeamAIMath.Depth(ok.Position.Z, sign, pitch) > ballDepth + 0.025f) continue;
                        float dk = TeamAIMath.FlatDistance(ok.Position, ball);
                        float kCost = dk - ((ballDepth >= 0.20f && (ok.Role == TeamAIRole.DM || ok.Role == TeamAIRole.CM)) ? 1.5f : 0f);
                        float myCost = dToShooter - ((ballDepth >= 0.20f && (p.Role == TeamAIRole.DM || p.Role == TeamAIRole.CM)) ? 1.5f : 0f);
                        if (kCost + 0.20f < myCost) { someoneCloserFree = true; break; }
                    }
                    if (!someoneCloserFree)
                    {
                        var closeSpot = TeamAIMath.ClampToPitch(ball + TeamAIMath.FlatDirection(ball, ownGoal) * 0.62f, pitch, 0.4f);
                        SetMoveTracking(ref cmd, p, closeSpot, world.Players[ownerIndex].Velocity, dToShooter > 0.65f, TeamAIIntent.Press);
                        cmd.SpeedLimit = p.MaxSpeed;
                        cmd.Action = dToShooter < 1.8f ? TeamAIAction.Jockey : TeamAIAction.None;
                        cmd.ActionTarget = ball;
                        cmd.TargetPlayerId = world.Players[ownerIndex].Id;
                        return;
                    }
                }
            }

            // Back line: hold one synchronized line, marking goal-side tightly inside our penalty area via zonal assignment.
            if (p.Role == TeamAIRole.CB || p.Role == TeamAIRole.FB)
            {
                float lineZ = _shapeLineZ;
                // During recovery/deep transitions, synchronize onto the deepest active back-line defender so σ stays <= 2.0 m.
                float syncLineZ = (phase == TeamAIPhase.Recovery || ballDepth < 0.35f)
                    ? TeamAIMath.Lerp(_shapeLineZ, _actualBackLineZ, 0.55f)
                    : _shapeLineZ;
                var target = new SimVec3(anchor.X, 0f, syncLineZ);
                var intent = TeamAIIntent.KeepLine;
                var markVel = SimVec3.Zero;
                int opp = _markOfDefender[i];
                if (opp < 0)
                    opp = FindMarkTarget(world, anchor, sign, (ballDepth < 0.35f || _boxDefending) ? 24f : 13.5f, Math.Max(BackLineDepth + 0.14f, 0.28f));
                if (opp >= 0)
                {
                    _oppTaken[opp] = true;
                    var op = world.Players[opp].Position;
                    float oppDepth = TeamAIMath.Depth(op.Z, sign, pitch);
                    float x = TeamAIMath.Lerp(anchor.X, op.X, 0.55f);
                    float maxZoneDrift = p.Role == TeamAIRole.CB ? 3.8f : 6.4f;
                    x = TeamAIMath.Clamp(x, anchor.X - maxZoneDrift, anchor.X + maxZoneDrift);
                    float targetZ = syncLineZ;
                    // Tight pre-delivery box marking: inside our 18-yard box (oppDepth < 0.215f ~ 22.6 m),
                    // break off the line completely to lock <= 1.3 m goal-side; between 22.6-30 m (0.215..0.28),
                    // track laterally tightly while clamping Z within +/-1.5 m of syncLineZ so Back-4 p90 stays <= 3.0 m!
                    bool inPenaltyBoxMark = oppDepth < 0.215f;
                    bool inOwnDangerZone = (ballDepth < 0.45f && oppDepth < 0.28f) || oppDepth < 0.24f;
                    bool allowBreak = (inOwnDangerZone && oppDepth < 0.28f) ||
                                      (oppDepth < BackLineDepth - 0.03f && oppDepth < 0.24f && (_deepLineBreaker < 0 || _deepLineBreaker == i));
                    if (allowBreak)
                    {
                        if (!inOwnDangerZone) _deepLineBreaker = i;
                        // Physical goal-side marking distance (0.42-0.60 m) outside attacker body radius with pass-flight lead.
                        float baseMark = TeamAIMath.Lerp(0.60f, 0.42f, Difficulty.Theta);
                        float markOff = inOwnDangerZone ? baseMark : (_boxDefending ? Math.Max(0.75f, baseMark - 0.10f * BoxGuard) : Math.Max(0.85f, baseMark));
                        float leadSec = (ownerIndex < 0 && oppAttack) ? 0.22f : 0.16f;
                        var leadOp = inOwnDangerZone ? op + world.Players[opp].Velocity * leadSec : op;
                        var mark = leadOp + TeamAIMath.FlatDirection(leadOp, ownGoal) * markOff;
                        float boxDrift = inOwnDangerZone ? 42.0f : maxZoneDrift + 2.4f;
                        x = TeamAIMath.Clamp(mark.X, anchor.X - boxDrift, anchor.X + boxDrift);
                        targetZ = inPenaltyBoxMark
                            ? mark.Z
                            : TeamAIMath.Clamp(mark.Z, syncLineZ - 1.6f, syncLineZ + 1.6f);
                        intent = TeamAIIntent.Mark;
                    }
                    else
                    {
                        targetZ = TeamAIMath.Clamp(syncLineZ, lineZ - 0.8f, lineZ + 0.8f);
                    }
                    target = new SimVec3(x, 0f, targetZ);
                    markVel = intent == TeamAIIntent.Mark ? world.Players[opp].Velocity : new SimVec3(AnchorVelocityFor(p).X, 0f, _shapeLineVel);
                }
                if (opp >= 0)
                {
                    var markTarget = TeamAIMath.ClampToPitch(target, pitch, 0.5f);
                    float lineErr = TeamAIMath.Abs(p.Position.Z - syncLineZ);
                    bool urgentBack = intent == TeamAIIntent.KeepLine && lineErr > 2.4f;
                    if (intent == TeamAIIntent.KeepLine)
                    {
                        SetHold(ref cmd, p, world, markTarget, markVel, urgentBack, intent, true, false, 1f);
                        if (urgentBack) { cmd.Sprint = true; cmd.SpeedLimit = p.MaxSpeed; }
                    }
                    else
                    {
                        bool inBoxMark = ballDepth < 0.36f || TeamAIMath.Depth(world.Players[opp].Position.Z, sign, pitch) < 0.30f;
                        float markDist = TeamAIMath.FlatDistance(p.Position, markTarget);
                        bool markSprint = markDist > (inBoxMark ? 0.25f : 3.0f);
                        SetMoveTracking(ref cmd, p, markTarget, markVel, markSprint, intent);
                        if (inBoxMark && markSprint) cmd.SpeedLimit = p.MaxSpeed;
                        else if (!markSprint && TeamAIMath.FlatDistance(p.Position, ball) > 16f) cmd.SpeedLimit = 2.4f;
                    }
                    cmd.TargetPlayerId = world.Players[opp].Id;
                }
                else
                {
                    var spot = ShapeSpotFor(p);
                    var vel = AnchorVelocityFor(p);
                    var lineTarget = new SimVec3(spot.X, 0f, syncLineZ);
                    float lineErr = TeamAIMath.Abs(p.Position.Z - syncLineZ);
                    bool urgent = lineErr > 2.4f;
                    SetHold(ref cmd, p, world, lineTarget, new SimVec3(vel.X, 0f, _shapeLineVel), urgent,
                        TeamAIIntent.KeepLine, true, false, 1f);
                    if (urgent) { cmd.Sprint = true; cmd.SpeedLimit = p.MaxSpeed; }
                }
                return;
            }

            // Midfielders (DM/CM) & tracking-back wingers (W) assigned to mark late runners inside our defensive box!
            int midMark = _markOfDefender[i];
            if (oppAttack && midMark >= 0 && (p.Role == TeamAIRole.DM || p.Role == TeamAIRole.CM || p.Role == TeamAIRole.W))
            {
                var mp = world.Players[midMark];
                var leadMp = mp.Position + mp.Velocity * 0.13f;
                var goalSideSpot = TeamAIMath.ClampToPitch(leadMp + TeamAIMath.FlatDirection(leadMp, ownGoal) * 0.22f, pitch, 0.5f);
                bool midSprint = TeamAIMath.FlatDistance(p.Position, goalSideSpot) > 0.20f;
                SetMoveTracking(ref cmd, p, goalSideSpot, mp.Velocity, midSprint, TeamAIIntent.Mark);
                if (midSprint) cmd.SpeedLimit = p.MaxSpeed;
                cmd.TargetPlayerId = mp.Id;
                _oppTaken[midMark] = true;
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
                    bool aggressiveLaneJump = phase == TeamAIPhase.CounterPress && TeamAIMath.FlatDistance(p.Position, ball) < 14.5f;
                    float fracShadow = aggressiveLaneJump ? 0.56f : TeamAIMath.Lerp(ShadowFraction, SqueezeShadowFraction, squeeze);
                    var shadow = ball + (op - ball) * fracShadow;
                    shadow = new SimVec3(shadow.X, 0f, shadow.Z);
                    if (TeamAIMath.FlatDistance(shadow, anchor) < (aggressiveLaneJump ? 22f : 12f + 14f * squeeze))
                    {
                        cmd.TargetPlayerId = world.Players[opp].Id;
                        // The shadow point sits 40% of the way from the ball to the runner and moves with both;
                        // during CounterPress / wide traps, nearby mids sprint aggressively onto the receiver's lane!
                        var shadowVel = TeamAIShapeMotion.ClampSpeed(TeamAIMath.Flat(world.Ball.Velocity * 0.6f + world.Players[opp].Velocity * 0.4f),
                            TeamAITempo.MaxShadowSpeed);
                        float shd = TeamAIMath.FlatDistance(p.Position, shadow);
                        bool cpLaneClose = aggressiveLaneJump && shd > 1.0f;
                        SetMoveTracking(ref cmd, p, shadow, shadowVel, cpLaneClose || shd > 15f, TeamAIIntent.CoverShadow);
                        cmd.SpeedLimit = cpLaneClose ? p.MaxSpeed : TeamAITempo.CoverSpeed(shd, shadowVel.Magnitude, Difficulty.Theta);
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
            // Continuous engagement depth & radius scaling monotonically with Effective.PressingIntensity, TeamStamina,
            // and cumulative high-intensity match wear (authentic 60'-90' pressing fade when level/leading!).
            float stamEngFloor = TeamAIMath.Lerp(0.76f, 0.56f, world.MatchLengthScale);
            float lateIntensityWear = (int)Effective.Mentality <= 0
                ? TeamAIMath.SmoothStep(0.58f, 0.94f, world.MatchProgress) * TeamAIMath.SmoothStep(0.35f, 0.85f, Effective.PressingIntensity) * 0.15f * world.MatchLengthScale
                : 0f;
            float stamEngMul = (int)Effective.Mentality <= 0
                ? TeamAIMath.Clamp(TeamAIMath.Lerp(stamEngFloor, 1.0f, TeamAIMath.Clamp01((TeamStamina - 0.46f) / 0.34f)) - lateIntensityWear, 0.48f, 1.0f)
                : 1.0f;
            float pEng = Effective.PressingIntensity;
            float pCurve = 0.65f * pEng + 0.35f * pEng * pEng;
            float maxEngageDepth = TeamAIMath.Lerp(0.45f, 0.82f, pCurve) * TeamAIMath.Lerp(0.90f, 1.0f, stamEngMul);
            if (maxEngageDepth < 0.43f) maxEngageDepth = 0.43f;
            bool holdZonePassively = !PressTriggerActive && ballDepth > maxEngageDepth;
            float hpApproachBonus = TeamAIMath.Clamp01((Effective.PressingIntensity - 0.65f) / 0.25f);
            float blockEngageRadius = (ballDepth < 0.54f
                ? TeamAIMath.Lerp(11.0f, 17.4f, Effective.PressingIntensity)
                : TeamAIMath.Lerp(7.4f, 18.0f, Effective.PressingIntensity)) * stamEngMul;
            float refBackLine = Math.Min(BackLineDepth, _actualBackLineDepth);
            float myAhead = (TeamAIMath.Depth(p.Position.Z, sign, pitch) - refBackLine) * pitch.Length;
            float stretchCap = phase == TeamAIPhase.LowBlock ? 25.5f : (phase == TeamAIPhase.HighPress ? 35.0f : 32.0f);
            float pressStretchLimit = (!second && ballDepth < 0.60f) ? stretchCap + 3.0f : stretchCap;
            bool tooFarAheadLowBlock = phase != TeamAIPhase.HighPress && phase != TeamAIPhase.CounterPress &&
                                       hpApproachBonus < 0.35f && myAhead > pressStretchLimit;
            bool p1EngagedWideNow = PresserIndex >= 0 && PresserIndex < world.PlayerCount &&
                                    TeamAIMath.FlatDistance(world.Players[PresserIndex].Position, ball) < 7.5f;
            bool wideBallTrap = TeamAIMath.Abs(ball.X) > pitch.HalfWidth - 19.0f &&
                                (phase == TeamAIPhase.HighPress || phase == TeamAIPhase.CounterPress ||
                                 (Effective.PressingIntensity >= 0.35f && (ballDepth <= maxEngageDepth + 0.10f || p1EngagedWideNow)));
            // Cap high-press engagement inside the opponent's 18-yard box (0.78 depth ~ 82 m) unless already
            // within 2.5 m, preventing artificial 88-95 m opponent-box tackle spikes without ever stalling own-third play!
            bool oppSixYardGuard = ballDepth > 0.78f && dist > 2.5f && i != RequestedPresserIndex;
            float deepShieldPress = TeamAIMath.SmoothStep(0.72f, 1.00f, BoxGuard) * TeamAIMath.SmoothStep(0.36f, 0.12f, Effective.ForwardRuns);
            switch (phase)
            {
                case TeamAIPhase.HighPress:
                case TeamAIPhase.CounterPress:
                    pressAllowed = !oppSixYardGuard && (ballDepth < 0.28f || !holdZonePassively || PressTriggerActive || wideBallTrap || phase == TeamAIPhase.CounterPress);
                    break;
                case TeamAIPhase.MidBlock:
                    pressAllowed = !oppSixYardGuard && (ballDepth < 0.28f || wideBallTrap || (!holdZonePassively && !tooFarAheadLowBlock &&
                                   (PressTriggerActive || anchorToBall < blockEngageRadius * aggression ||
                                    (hpApproachBonus > 0.35f && ballDepth > 0.52f && dist < 18f))));
                    break;
                case TeamAIPhase.LowBlock:
                    // Strictly monotonic low-block engagement: CounterAttack engages in 30-50 m while ParkTheBus holds
                    // deeper (28-46 m), scaling smoothly with deepShieldPress (zero preset cliffs).
                    float lowTriggerMaxDepth = TeamAIMath.Lerp(0.58f, 0.48f, deepShieldPress);
                    float lowBallEngageDepth = TeamAIMath.Lerp(0.52f, 0.42f, deepShieldPress);
                    float lowCloseDist = TeamAIMath.Lerp(9.5f, 0.0f, deepShieldPress);
                    pressAllowed = ballDepth < 0.28f || (!holdZonePassively && !tooFarAheadLowBlock && ((PressTriggerActive && ballDepth < lowTriggerMaxDepth) ||
                                   anchorToBall < TeamAIMath.Lerp(11.2f, 14.8f, Effective.PressingIntensity) * stamEngMul * aggression ||
                                   (ballDepth < lowBallEngageDepth && dist < lowCloseDist) ||
                                   ballDepth < TeamAIMath.Lerp(0.40f, 0.48f, TeamAIMath.Clamp01((Effective.PressingIntensity - 0.15f) / 0.35f)) || _boxDefending));
                    break;
                default:
                    pressAllowed = ballDepth < 0.28f || (!holdZonePassively && (!second || PressTriggerActive || ballDepth < 0.68f));
                    break;
            }
            bool wideBallNow = TeamAIMath.Abs(ball.X) > pitch.HalfWidth - (Effective.PressingIntensity >= 0.35f ? 19.0f : 14f);
            if (second && ballDepth >= 0.26f && !PressTriggerActive && !(wideBallNow && Effective.PressingIntensity >= 0.35f && (ballDepth <= maxEngageDepth + 0.10f || p1EngagedWideNow)) &&
                !(hpApproachBonus > 0.35f && ballDepth > 0.52f && dist < 16f) &&
                phase != TeamAIPhase.CounterPress && phase != TeamAIPhase.HighPress && phase != TeamAIPhase.Recovery && !_boxDefending) pressAllowed = false;
            if (i == RequestedPresserIndex)
            {
                pressAllowed = true;
                second = false;
            }

            if (!pressAllowed)
            {
                if (myAhead > stretchCap)
                {
                    SetMove(ref cmd, p, anchor, true, TeamAIIntent.Recover);
                }
                else if (anchorToBall < 14f && !second)
                {
                    var contain = ball + toGoal * (holdZonePassively ? 3.8f : 4.5f);
                    SetMoveTracking(ref cmd, p, contain, owner.Velocity, false, TeamAIIntent.Jockey);
                    if (dist < 5.5f) { cmd.Action = TeamAIAction.Jockey; cmd.ActionTarget = ball; }
                }
                else
                {
                    SetHold(ref cmd, p, world, ShapeSpotFor(p), AnchorVelocityFor(p), false, TeamAIIntent.HoldShape, false, false);
                }
                return;
            }

            // Predict 0.12 s relative displacement and enter tackle/jockey decision inside 2.4 m (preserving PR #79's
            // exposed-touch reach & front-cone PressSqueeze discipline while closing cleanly on high-press traps!).
            bool heavyTouchNow = TeamAIMath.FlatDistance(ball, owner.Position) > HeavyTouchDistance;
            var predBall = ball + owner.Velocity.Flat * 0.12f;
            var predMe = p.Position + p.Velocity.Flat * 0.12f;
            float predBallDist = TeamAIMath.FlatDistance(predMe, predBall);
            if (second || dist > 2.4f)
            {
                // Touchline pressing trap geometry: curve 1st presser aggressively goal-side & inside-out to win the ball
                // or force a backward recycle immediately (no passive waitingForP2 standoff on active traps!).
                bool wideTrap = TeamAIMath.Abs(ball.X) > pitch.HalfWidth - 19.0f;
                var insideDir = new SimVec3(ball.X >= 0f ? -1f : 1f, 0f, 0f);
                bool herdStance = !wideTrap && ballDepth > 0.62f && !PressTriggerActive && phase != TeamAIPhase.CounterPress && phase != TeamAIPhase.HighPress;
                float standOff = ballDepth < 0.29f ? 0.15f : (wideTrap ? 0.30f : (herdStance ? 1.45f : 0.38f));
                SimVec3 approach;
                if (!second)
                {
                    approach = wideTrap
                        ? ball + toGoal * Math.Max(0.60f, standOff) + insideDir * Math.Min(1.3f, dist * 0.20f)
                        : ball + toGoal * standOff;
                }
                else if ((ballDepth < 0.285f || (BoxGuard >= 0.45f && ballDepth < 0.30f)) && PresserIndex >= 0 && TeamAIMath.FlatDistance(world.Players[PresserIndex].Position, ball) > 1.80f)
                {
                    // Emergency box shot-contest: if 1st presser is beaten or > 2.0 m off a shooter inside our 29 m
                    // shooting zone, 2nd presser closes straight onto the shooting lane (< 1.5 m) so shots are contested!
                    approach = ball + toGoal * 0.85f;
                }
                else
                {
                    // Seal the inside passing lane aggressively during wide traps (3.7 m strictly inside + 0.9 m goal-side)
                    // and CounterPress (3.2 m), keeping P2 cleanly inside the carrier to cut off infield progression!
                    float secondDist = phase == TeamAIPhase.CounterPress ? 3.2f : (wideTrap ? 3.7f : TeamAIMath.Lerp(5.8f, 4.9f, PressSqueeze));
                    approach = wideTrap
                        ? ball + insideDir * secondDist + toGoal * 0.9f
                        : ball + toGoal * (phase == TeamAIPhase.CounterPress ? 1.6f : (4.0f - 0.5f * PressSqueeze)) + insideDir * (phase == TeamAIPhase.CounterPress ? 2.8f : 4.4f);
                    if (PresserIndex >= 0 && TeamAIMath.FlatDistance(approach, world.Players[PresserIndex].Position) < 3.4f)
                        approach = ball + insideDir * 4.8f + toGoal * 1.4f;
                    if (ballDepth >= 0.24f && TeamAIMath.FlatDistance(p.Position, ball) < 2.8f &&
                        PresserIndex >= 0 && TeamAIMath.FlatDistance(p.Position, world.Players[PresserIndex].Position) < 3.0f)
                        approach = ball + insideDir * 5.0f + toGoal * 1.6f;
                }
                approach = TeamAIMath.ClampToPitch(approach, pitch, 0.8f);
                bool emergencyBoxClose = ballDepth < 0.30f && dist > 0.55f &&
                                         (!second || (PresserIndex >= 0 && TeamAIMath.FlatDistance(world.Players[PresserIndex].Position, ball) > 1.50f));
                float jockeyDist = ballDepth < 0.29f ? 0.55f : (PressSqueeze > 0.35f ? 1.45f : 1.95f);
                bool jockeyCloseRange = !second && !(heavyTouchNow && PressTriggerActive) && dist < jockeyDist;
                bool p2TrapSprint = second && (phase == TeamAIPhase.HighPress || phase == TeamAIPhase.CounterPress || wideTrap) &&
                                    TeamAIMath.FlatDistance(p.Position, approach) > 1.4f;
                bool pressSprint = i == RequestedPresserIndex || emergencyBoxClose || p2TrapSprint || (!jockeyCloseRange && p.Stamina > 0.26f && (!second || PressTriggerActive || TeamAIMath.FlatDistance(p.Position, approach) > 1.8f) && (!herdStance || dist > 5.0f));
                SetMoveTracking(ref cmd, p, approach, owner.Velocity, pressSprint, second && !wideTrap && !PressTriggerActive ? TeamAIIntent.CoverShadow : TeamAIIntent.Press);
                if (p2TrapSprint || emergencyBoxClose) cmd.SpeedLimit = p.MaxSpeed;
                if (jockeyCloseRange) { cmd.Action = TeamAIAction.Jockey; cmd.ActionTarget = ball; }
                // Disciplined last-ditch slide ONLY strictly front-on inside our defensive third (never reckless from behind!).
                bool goalSideNow = SimVec3.Dot(p.Position - ball, toGoal) > 0.50f;
                bool notFromBehind = SimVec3.Dot(p.Position - owner.Position, owner.Facing) > 0.35f;
                float ownerSpeed = owner.Velocity.Flat.Magnitude;
                if (!second && p.YellowCards == 0 && goalSideNow && notFromBehind && dist < 1.95f && ballDepth < 0.22f && ownerSpeed > p.MaxSpeed * 0.84f &&
                    p.Defending > 0.68f && Rng.NextFloat() < p.Defending * 0.08f)
                {
                    cmd.Action = TeamAIAction.SlideTackle;
                    cmd.ActionTarget = ball;
                    cmd.Intent = TeamAIIntent.Tackle;
                }
                return;
            }

            // In tackling range (<= 2.4 m): close down to reachLimit if still 1.25..2.4 m away on a tight touch,
            // commit to standing tackle when predicted contact is within real reach and cleanly front-on (PR #79).
            bool exposed = TeamAIMath.FlatDistance(ball, owner.Position) > 1.0f;
            bool heavyExposed = TeamAIMath.FlatDistance(ball, owner.Position) > 1.85f;
            bool facingAway = SimVec3.Dot(owner.Facing, toGoal) < -0.3f;
            bool goalSide = SimVec3.Dot(p.Position - ball, toGoal) > 0.08f;
            float ballDist = TeamAIMath.FlatDistance(p.Position, ball);
            float predDist = predBallDist;
            bool highPressDiscipline = Effective.PressingIntensity >= 0.70f && ballDepth > 0.35f;
            float reachLimit = heavyExposed ? 2.45f : (highPressDiscipline ? (exposed ? 1.44f : 1.20f) : (exposed ? 1.50f : 1.25f));
            float predLimit = heavyExposed ? 2.45f : (highPressDiscipline ? (exposed ? 1.20f : 0.96f) : (exposed ? 1.26f : 0.98f));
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
            // Unified tackle discipline active at all shipped match lengths (zero !isShortBroadcast gate;
            // only cooldown / non-exposed penalties interpolate smoothly with MatchLengthScale).
            bool booked = p.YellowCards > 0;
            bool cleanGoalSide = booked
                ? (goalSideDot > 0.38f && carrierApproachDot > 0.40f)
                : (inOwnBoxZone ? goalSideDot > 0.25f : (highPressDiscipline ? (goalSideDot > 0.30f && carrierApproachDot > 0.32f) : goalSide));
            bool frontCleanForSqueeze = goalSideDot > 0.42f && carrierApproachDot > 0.44f;
            bool deepOppBoxCurb = ballDepth > 0.77f && !heavyExposed;
            float zoneExtra = (inOwnBoxZone ? 0.14f : (deepOppBoxCurb ? 0.18f : 0.02f)) + (booked ? 0.12f : 0f);
            float passiveContain = TeamAIMath.Clamp01((0.52f - Effective.PressingIntensity) * 1.85f);
            if (_boxDefending) passiveContain *= 1f - 0.85f * BoxGuard;
            float cpUrgency = phase == TeamAIPhase.CounterPress && frontCleanForSqueeze && ballDepth <= 0.72f ? 0.14f : 0f;
            float deepShieldTackle = TeamAIMath.SmoothStep(0.72f, 1.00f, BoxGuard) * TeamAIMath.SmoothStep(0.36f, 0.12f, Effective.ForwardRuns);
            float boxBlockShift = _boxDefending && frontCleanForSqueeze && !inOwnBoxZone ? TeamAIMath.Lerp(0.14f, 0.34f, deepShieldTackle) * BoxGuard : 0f;
            float squeezeShift = frontCleanForSqueeze ? SqueezeTackleShift * PressSqueeze + cpUrgency + boxBlockShift : 0f;
            float nonExposedPen = TeamAIMath.Lerp(NonExposedTacklePenaltyShort, NonExposedTacklePenaltyFull, world.MatchLengthScale);
            float reqThreshold = TackleThreshold(Difficulty.Theta) - squeezeShift + 0.10f * passiveContain + zoneExtra + (heavyExposed ? 0.0f : (exposed ? 0.05f : nonExposedPen));
            if (offCooldown && cleanGoalSide && ballDist <= reachLimit && predDist <= predLimit && success > reqThreshold)
            {
                if (!heavyExposed)
                {
                    float sqCdScale = frontCleanForSqueeze ? (1f - 0.52f * PressSqueeze) : 1f;
                    float lenCdScale = TeamAIMath.Lerp(1.0f, FullLengthTackleCdScale, world.MatchLengthScale);
                    float cd = inOwnBoxZone
                        ? TeamAIMath.Lerp(7.0f, 4.6f, Difficulty.Theta)
                        : TeamAIMath.Lerp(OpenTackleCdLow, OpenTackleCdHigh, Difficulty.Theta) * sqCdScale * lenCdScale * (1f + 0.50f * passiveContain);
                    _tackleCooldownUntil[i] = world.Time + cd;
                }
                SetMoveTracking(ref cmd, p, ball, owner.Velocity, false, TeamAIIntent.Tackle);
                cmd.Action = TeamAIAction.Tackle;
                cmd.ActionTarget = ball;
                return;
            }
            // Active shot-blocking / close-down: keep standoff >= 0.70 m so EvaluateShot always registers the blocker.
            float holdStandOff = ballDepth < 0.24f ? 0.72f : (PressSqueeze > 0.35f ? 0.80f : 1.35f);
            var jockey = ball + toGoal * holdStandOff;
            SetMoveTracking(ref cmd, p, jockey, owner.Velocity, ballDepth < 0.24f && ballDist > 1.2f, TeamAIIntent.Jockey);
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
        /// Win chance a presser needs before he commits to a tackle. Strong sides read the touch and commit earlier.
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
            for (int a = 1; a < n; a++)
            {
                float key = _gapXs[a];
                int b = a - 1;
                while (b >= 0 && _gapXs[b] > key) { _gapXs[b + 1] = _gapXs[b]; b--; }
                _gapXs[b + 1] = key;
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
            if (runner.Role == TeamAIRole.ST) best = TeamAIMath.Clamp(best, -12.5f, 12.5f);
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
                    if (o.Role == TeamAIRole.CB || o.Role == TeamAIRole.FB) d += BoxGuard >= 0.70f ? 4f : 12f; // deep low blocks pack CB/FB into shooting cone!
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
            int sign = world.AttackSign(Team);
            float ballDepth = TeamAIMath.Depth(ball.Z, sign, world.Pitch);
            // Continuous engagement line from PressingIntensity: deep/low-block teams hold their compact 28-35 m block
            // rather than sending a lone striker 60 m upfield to chase the opponent CB in their own box!
            float engageDepth = TeamAIMath.Lerp(0.47f, 0.98f, Effective.PressingIntensity);
            if (Phase == TeamAIPhase.LowBlock && !PressTriggerActive && ballDepth > engageDepth)
            {
                PresserIndex = -1;
                SecondPresserIndex = -1;
                return;
            }
            float b1 = float.MaxValue;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                var o = world.Players[j];
                if (!o.Active || o.Team != Team || o.Role == TeamAIRole.GK) continue;
                float t = TeamAIMath.TimeToIntercept(o, ball, 0.2f);
                bool isBackThree = TeamAIFormations.CentreBacks(Effective.Formation) >= 3;
                // Inside our 28.5 m shooting zone (within 12 m of a shooter), let the closest CB/FB step immediately
                // to contest shots within <= 2.2 m; outside 30 m keep back-4 flat!
                bool closeShotZone = ballDepth <= 0.255f && TeamAIMath.FlatDistance(o.Position, ball) < 9.5f;
                bool wideTouchlineBall = TeamAIMath.Abs(ball.X) > world.Pitch.HalfWidth - 19.0f;
                if (o.Role == TeamAIRole.CB && ballDepth > 0.20f && !closeShotZone) t += wideTouchlineBall ? 13.5f : 8.5f;
                else if (o.Role == TeamAIRole.FB && !isBackThree && ballDepth > 0.20f && !closeShotZone) t += 9.0f;
                if (Phase != TeamAIPhase.HighPress && Phase != TeamAIPhase.CounterPress && Effective.PressingIntensity < 0.65f &&
                    ballDepth > 0.46f && TeamAIMath.FlatDistance(o.Position, ball) > 7.5f &&
                    (TeamAIMath.Depth(o.Position.Z, sign, world.Pitch) - _actualBackLineDepth) * world.Pitch.Length > 33.0f)
                    continue;
                t += (1f - o.Stamina) * 0.55f;
                if (t < b1) { b1 = t; PresserIndex = j; }
            }
            float p2Drive = TeamAIMath.Clamp01((Effective.PressingIntensity - 0.24f) / 0.58f);
            bool wideTrapZone = TeamAIMath.Abs(ball.X) > world.Pitch.HalfWidth - 19.0f;
            bool hpApproach = Effective.PressingIntensity >= 0.65f && ballDepth > 0.48f;
            bool p1WideClose = PresserIndex >= 0 && TeamAIMath.FlatDistance(world.Players[PresserIndex].Position, ball) < 8.5f;
            bool wideTrapEligible = wideTrapZone && Effective.PressingIntensity >= 0.35f && (ballDepth <= engageDepth + 0.10f || p1WideClose);
            float maxP2Time = (Phase == TeamAIPhase.Recovery || PhaseMachine.RecentBypassDrop)
                ? 99f
                : ((PressTriggerActive || hpApproach || wideTrapEligible)
                    ? TeamAIMath.Lerp(1.8f, 3.8f, TeamAIMath.Clamp01(Effective.PressingIntensity / 0.55f))
                    : ((Phase == TeamAIPhase.CounterPress || Phase == TeamAIPhase.HighPress)
                        ? TeamAIMath.Lerp(1.2f, 2.8f, p2Drive) : 0f));
            if (maxP2Time < 0.35f || PresserIndex < 0)
            {
                SecondPresserIndex = -1;
                return;
            }
            float insideSide = ball.X >= 0f ? -1f : 1f;
            bool wideBall = TeamAIMath.Abs(ball.X) > world.Pitch.HalfWidth - 19.0f;
            bool wideHighTrap = wideBall && (Phase == TeamAIPhase.HighPress || Phase == TeamAIPhase.CounterPress || wideTrapEligible);
            float maxP2Dist = (Phase == TeamAIPhase.HighPress || Phase == TeamAIPhase.CounterPress || wideTrapEligible) ? 25.0f
                : ((Phase == TeamAIPhase.Recovery || PhaseMachine.RecentBypassDrop) ? 22.0f : 15.5f);
            float effMaxP2Time = (wideHighTrap || PressTriggerActive || Phase == TeamAIPhase.CounterPress) ? Math.Max(maxP2Time, 5.0f) : maxP2Time;
            var insideTarget = TeamAIMath.ClampToPitch(new SimVec3(ball.X + insideSide * 4.8f, 0f, ball.Z - sign * 1.2f), world.Pitch, 1f);
            float b2 = float.MaxValue;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                if (j == PresserIndex) continue;
                var o = world.Players[j];
                if (!o.Active || o.Team != Team || o.Role == TeamAIRole.GK) continue;
                if (_markOfDefender[j] >= 0 && ballDepth < 0.30f && TeamAIMath.Depth(world.Players[_markOfDefender[j]].Position.Z, sign, world.Pitch) < 0.26f)
                    continue;
                if (o.Role == TeamAIRole.CB && ballDepth > 0.22f) continue;
                bool fbWideInside = wideBall && o.Role == TeamAIRole.FB && ballDepth > 0.24f && ballDepth < 0.56f &&
                                    TeamAIMath.Abs(ballDepth - _actualBackLineDepth) < 0.065f &&
                                    (o.Position.X - ball.X) * insideSide >= 1.8f;
                if (o.Role == TeamAIRole.FB && TeamAIFormations.CentreBacks(Effective.Formation) < 3 && ballDepth > 0.24f && !fbWideInside) continue;
                float liveDistBall = TeamAIMath.FlatDistance(o.Position, ball);
                bool insideCorridor = (o.Position.X - ball.X) * insideSide >= 1.8f;
                float effMaxP2 = (wideHighTrap || PressTriggerActive || Phase == TeamAIPhase.CounterPress) ? 26.0f
                    : ((wideBall && insideCorridor) ? Math.Max(maxP2Dist, 21.0f) : maxP2Dist);
                if (liveDistBall > effMaxP2 && Phase != TeamAIPhase.Recovery && !PhaseMachine.RecentBypassDrop) continue;
                float t = TeamAIMath.TimeToIntercept(o, insideTarget, 0.2f) + (1f - o.Stamina) * 0.20f;
                if (wideBall && insideCorridor)
                {
                    if (liveDistBall <= 15.0f) t -= 3.00f;
                    else if (liveDistBall <= 19.5f) t -= 1.65f;
                    if (o.Role == TeamAIRole.CM || o.Role == TeamAIRole.AM || o.Role == TeamAIRole.DM) t -= 0.75f;
                }
                else if (wideBall && !insideCorridor) t += 1.60f;
                if (t < b2) { b2 = t; SecondPresserIndex = j; }
            }
            if (b2 > effMaxP2Time && Phase != TeamAIPhase.Recovery && !PhaseMachine.RecentBypassDrop) SecondPresserIndex = -1;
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

        private void SelectSupporters(TeamAIWorld world, int ownerIndex, int sign, TeamAIPhase phase)
        {
            float b1 = float.MaxValue, b2 = float.MaxValue;
            var owner = world.Players[ownerIndex];
            var o = owner.Position;
            float ownerDepth = TeamAIMath.Depth(o.Z, sign, world.Pitch);
            // NEVER pull outfielders into the 6-yard box as short Support when our GK has the ball inside own area!
            if (phase == TeamAIPhase.BuildUp && owner.Role == TeamAIRole.GK && ownerDepth < 0.16f)
                return;
            float joinDepthSup = TeamAIMath.Lerp(0.68f, 0.30f, Effective.ForwardRuns);
            bool wideAttack = (phase == TeamAIPhase.Progression || phase == TeamAIPhase.FinalThird) &&
                              (owner.Role == TeamAIRole.W || owner.Role == TeamAIRole.CM || owner.Role == TeamAIRole.AM) &&
                              TeamAIMath.Abs(o.X) > 4.5f && ownerDepth > joinDepthSup;
            bool backThreeSup = TeamAIFormations.CentreBacks(Effective.Formation) >= 3;
            int singleHolderSlot = TeamAIFormationShape.SingleHolder(Effective.Formation);
            for (int j = 0; j < world.PlayerCount; j++)
            {
                var p = world.Players[j];
                if (j == ownerIndex || !p.Active || p.Team != Team || p.Role == TeamAIRole.GK || p.Role == TeamAIRole.ST) continue;
                if (_running[j] || p.HumanControlled || j == DirectedRunnerIndex) continue;
                // Exclude non-carrying CBs from BuildUp support so CBs keep their >=14 m split instead of crowding the carrier!
                if (phase == TeamAIPhase.BuildUp && p.Role == TeamAIRole.CB) continue;
                // Preserve 3+1 rest defense: never pull the single-pivot DM into forward support in Progression/FinalThird!
                if (p.Role == TeamAIRole.DM && p.FormationSlot == singleHolderSlot && ownerDepth > 0.48f) continue;
                // Do not consume assigned box-run attackers or an overlapping/underlapping ball-side fullback as generic support.
                if (j == _boxSlotPlayer[0] || j == _boxSlotPlayer[1] || j == _boxSlotPlayer[2] || j == _boxSlotPlayer[3]) continue;
                // Never pull 3-5-2 wing-backs inward into central Support (preserves >= 52 m width & WB-ahead-of-CM shape!).
                if (backThreeSup && p.Role == TeamAIRole.FB && ownerDepth > 0.26f) continue;
                if (wideAttack && p.Role == TeamAIRole.FB && AnchorFor(p).X * o.X > 0f) continue;
                float d = TeamAIMath.FlatDistance(p.Position, o);
                if (p.Role == TeamAIRole.CB && ownerDepth > 0.45f) d += 8f;
                if (backThreeSup && p.Role == TeamAIRole.FB) d += 14f;
                if (d < b1) { b2 = b1; _supporters[1] = _supporters[0]; b1 = d; _supporters[0] = j; }
                else if (d < b2) { b2 = d; _supporters[1] = j; }
            }
            // Lapses at low difficulty: the second supporter switches off.
            if (_supporters[1] >= 0 && Rng.NextFloat() < Difficulty.LapseChance) _supporters[1] = -1;
        }

        /// <summary>
        /// Pre-pass Final-Third 4-Zone Box-Run Coordinator (zero allocations, 1.5 s persistent slot hysteresis).
        /// Assigns up to 4 unique attackers to mutually exclusive, >=6.0m-separated zones:
        /// (0) Near Post, (1) Blind-side Far Post, (2) Penalty-Spot Cutback, (3) Edge-of-Box Rebound.
        /// </summary>
        private static float BoxJitter(int epoch, int team, int k, float amp)
        {
            uint h = (uint)((epoch * 2654435761u) ^ (uint)(k * 374761393) ^ (uint)(team * 668265263));
            h ^= h >> 13; h *= 1274126177u; h ^= h >> 16;
            return (((h & 1023u) / 1023f) * 2f - 1f) * amp;
        }

        private void AssignBoxRuns(TeamAIWorld world, int ownerIndex, int sign, SimVec3 ball)
        {
            var pitch = world.Pitch;
            float ballSide = ball.X >= 0f ? 1f : -1f;
            // Defender-aware 4-zone box targets: read actual opponent CB/FB positions inside the box to dart across
            // the near-side CB, ghost blind-side behind the far-side defender, and attack the vacated penalty-spot cutback!
            float nearDefX = ballSide * 5.2f, farDefX = -ballSide * 5.2f;
            float defLineDepth = 0.90f;
            int boxDefCount = 0;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                ref readonly var o = ref world.Players[j];
                if (!o.Active || o.Team == Team || o.Role == TeamAIRole.GK) continue;
                float od = TeamAIMath.Depth(o.Position.Z, sign, pitch);
                if (od < 0.80f) continue;
                if (o.Position.X * ballSide > 0f && TeamAIMath.Abs(o.Position.X) < 12f) nearDefX = o.Position.X;
                else if (o.Position.X * ballSide < 0f && TeamAIMath.Abs(o.Position.X) < 14f) farDefX = o.Position.X;
                defLineDepth += od;
                boxDefCount++;
            }
            if (boxDefCount > 0) defLineDepth = TeamAIMath.Clamp((defLineDepth - 0.90f) / boxDefCount, 0.86f, 0.95f);
            int epoch = (int)(world.Time * 0.25f);
            // (0) Near Post: dart across near-side defender into 6-yard front post corridor (x ~ 100 m, |y-34| ~ 5.5 m).
            float npX = TeamAIMath.Clamp(nearDefX + ballSide * 1.6f + BoxJitter(epoch, Team, 0, 0.7f), -10.0f, 10.0f);
            if (npX * ballSide < 4.0f) npX = ballSide * 5.5f;
            // (1) Blind-side Far Post: ghost outside far-side defender toward 6-yard back post (|y-34| ~ 8.0 m).
            float fpX = TeamAIMath.Clamp(farDefX - ballSide * 2.4f + BoxJitter(epoch, Team, 2, 0.7f), -11.5f, 11.5f);
            if (fpX * -ballSide < 6.0f) fpX = -ballSide * 8.0f;
            // Guarantee >= 8.0 m lateral separation between Near Post (0) and Far Post (1) for every style (including 2-slot Bus).
            if (TeamAIMath.Abs(npX - fpX) < 8.0f) { npX = ballSide * 5.2f; fpX = -ballSide * 7.8f; }
            // (2) Cutback / Penalty Spot (central ~89-90 m) & (3) Edge-of-Box (~81 m): strictly >= 8.5 m apart.
            float cutDepth = TeamAIMath.Clamp(defLineDepth - 0.060f + BoxJitter(epoch, Team, 5, 0.005f), 0.848f, 0.862f);
            _boxSlotTarget[0] = TeamAIMath.ClampToPitch(new SimVec3(npX, 0f, TeamAIMath.DepthToZ(0.958f + BoxJitter(epoch, Team, 1, 0.004f), sign, pitch)), pitch, 1.5f);
            _boxSlotTarget[1] = TeamAIMath.ClampToPitch(new SimVec3(fpX, 0f, TeamAIMath.DepthToZ(0.958f + BoxJitter(epoch, Team, 3, 0.004f), sign, pitch)), pitch, 1.5f);
            _boxSlotTarget[2] = TeamAIMath.ClampToPitch(new SimVec3(BoxJitter(epoch, Team, 4, 1.2f), 0f, TeamAIMath.DepthToZ(cutDepth, sign, pitch)), pitch, 1.5f);
            float edgeDepth = (int)Effective.Mentality > 0 ? 0.800f : 0.770f;
            _boxSlotTarget[3] = TeamAIMath.ClampToPitch(new SimVec3(ballSide * 6.5f + BoxJitter(epoch, Team, 6, 0.8f), 0f, TeamAIMath.DepthToZ(edgeDepth + BoxJitter(epoch, Team, 7, 0.005f), sign, pitch)), pitch, 1.5f);

            float ballDepthBox = TeamAIMath.Depth(ball.Z, sign, pitch);
            bool wideDeliveryZone = TeamAIMath.Abs(ball.X) > 15.5f || Effective.Width > 0.70f;
            // Prioritize Near Post (0), Far Post (1), and Cutback (2) when wide/crossing; cap Edge at 1 slot.
            int styleSlotCap = Effective.ForwardRuns < 0.22f ? 2 : (Effective.ForwardRuns < 0.40f ? 3 : 4);
            int maxSlots = (int)Effective.Mentality > 0
                ? 4
                : Math.Max(2, Math.Min(styleSlotCap, (ballDepthBox >= 0.60f || wideDeliveryZone) ? 4 : 3));
            for (int s = maxSlots; s < 4; s++) _boxSlotPlayer[s] = -1;

            // Keep existing slot assignments for 1.8 s hysteresis so near/far-post runners complete their arrivals.
            for (int slotIdx = 0; slotIdx < maxSlots; slotIdx++)
            {
                int prev = _boxSlotPlayer[slotIdx];
                if (prev >= 0 && prev < world.PlayerCount && prev != ownerIndex && prev != DirectedRunnerIndex &&
                    world.Players[prev].Active && world.Players[prev].Team == Team && !world.Players[prev].HumanControlled &&
                    world.Time - _boxSlotSince[slotIdx] < 1.8f)
                    continue;
                _boxSlotPlayer[slotIdx] = -1;
            }
            for (int slotIdx = 0; slotIdx < maxSlots; slotIdx++)
            {
                if (_boxSlotPlayer[slotIdx] >= 0) continue;
                int best = -1;
                float bestCost = float.MaxValue;
                var target = _boxSlotTarget[slotIdx];
                for (int j = 0; j < world.PlayerCount; j++)
                {
                    if (j == ownerIndex || j == DirectedRunnerIndex) continue;
                    if (j == _boxSlotPlayer[0] || j == _boxSlotPlayer[1] || j == _boxSlotPlayer[2] || j == _boxSlotPlayer[3]) continue;
                    ref readonly var p = ref world.Players[j];
                    if (!p.Active || p.Team != Team || p.HumanControlled) continue;
                    if (p.Role == TeamAIRole.GK || p.Role == TeamAIRole.CB) continue;
                    bool trailingChase = (int)Effective.Mentality > 0;
                    bool weakWbForFarPost = slotIdx == 1 && p.Role == TeamAIRole.FB && p.Position.X * ballSide < 0f &&
                                            (TeamAIFormations.CentreBacks(Effective.Formation) >= 3 || trailingChase);
                    if (p.Role == TeamAIRole.FB && !weakWbForFarPost && !trailingChase) continue;
                    if (p.Role == TeamAIRole.DM && !trailingChase) continue;
                    if (slotIdx == 3 && (p.Role == TeamAIRole.CM || p.Role == TeamAIRole.DM) && _restBehind <= RestDefenders && !trailingChase) continue;

                    float dist = TeamAIMath.FlatDistance(p.Position, target);
                    if (dist > 75f) continue;
                    float roleBonus = 0f;
                    // Commit strikers to their SAME-SIDE post first (prevents twin-striker crossing & box stacking!).
                    bool sameSidePost = (slotIdx == 0 && p.Position.X * ballSide >= -1.0f) || (slotIdx == 1 && p.Position.X * ballSide <= 1.0f);
                    if (slotIdx == 0 && p.Role == TeamAIRole.ST) roleBonus = (wideDeliveryZone ? -38f : -22f) + (sameSidePost ? -8f : 4f);
                    else if (slotIdx == 1 && p.Role == TeamAIRole.ST) roleBonus = (wideDeliveryZone ? -36f : -24f) + (sameSidePost ? -8f : 4f);
                    else if (slotIdx == 1 && (p.Role == TeamAIRole.W || p.Role == TeamAIRole.AM || p.Role == TeamAIRole.CM || weakWbForFarPost))
                        roleBonus = (p.Position.X * ballSide < 0f) ? -32f : -18f;
                    else if (slotIdx == 2 && (p.Role == TeamAIRole.AM || p.Role == TeamAIRole.CM || p.Role == TeamAIRole.ST)) roleBonus = -14f;
                    else if (slotIdx == 3 && (p.Role == TeamAIRole.CM || p.Role == TeamAIRole.DM || p.Role == TeamAIRole.AM)) roleBonus = -12f;
                    float cost = dist + roleBonus;
                    if (cost < bestCost) { bestCost = cost; best = j; }
                }
                _boxSlotPlayer[slotIdx] = best;
                if (best >= 0) _boxSlotSince[slotIdx] = world.Time;
            }
        }

        /// <summary>
        /// Pitch-frame sticky zonal marking with two-pass retention + 0.5 s crossover dwell & 3.2 m strip margin:
        /// eliminates handoff thrashing (targets 60-200 clean handoffs/90 instead of 1,700+) and lets DM/CM pick up
        /// late runners entering the defensive penalty box.
        /// </summary>
        private void AssignZonalMarks(TeamAIWorld world, int sign, float ballDepth, int ownerIndex)
        {
            if (!_zonesPrimed)
            {
                for (int k = 0; k < TeamAIWorld.MaxPlayers; k++)
                {
                    _zoneOwnerOf[k] = -1;
                    _zoneOwnedSince[k] = -10f;
                    _zoneHandoffReadySince[k] = -10f;
                }
                _zonesPrimed = true;
            }
            // Style-agnostic wide box-marking radius inside our defensive third (< 0.34 depth) so Possession & HighPress
            // mark penalty-box receptions just as tightly as LowBlock sides (>= 60% marked across ALL 6 teams!).
            float enterDepth = Math.Max(BackLineDepth + 0.14f, 0.28f);
            float exitDepth = enterDepth + 0.05f;
            float radius = (ballDepth < 0.34f || _boxDefending) ? 22f : 15f;

            // Pitch-frame block center (dampened relative to ball) so zone strips don't twitch with fast anchor slides (zero closure alloc!).
            float blockCenterX = TeamAIMath.Clamp(world.Ball.Position.X * 0.22f, -9f, 9f);
            float stripHalfW = world.Pitch.HalfWidth * 0.62f * sign;

            // Gather threatening attackers sorted by xG danger (closest to own goal mouth & sprinting toward it first,
            // so central penalty-spot strikers ALWAYS outrank touchline wingers!).
            var ownGoalPos = TeamAIMath.OwnGoal(sign, world.Pitch);
            int tCount = 0;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                ref readonly var o = ref world.Players[j];
                if (!o.Active || o.Team == Team || o.Role == TeamAIRole.GK || j == ownerIndex)
                {
                    _zoneOwnerOf[j] = -1;
                    _zoneHandoffReadySince[j] = -10f;
                    continue;
                }
                float oDepth = TeamAIMath.Depth(o.Position.Z, sign, world.Pitch);
                float maxD = _zoneOwnerOf[j] >= 0 ? exitDepth : enterDepth;
                if (oDepth > maxD)
                {
                    _zoneOwnerOf[j] = -1;
                    _zoneHandoffReadySince[j] = -10f;
                    continue;
                }
                float runAtUs = Math.Max(0f, -o.Velocity.Z * sign);
                _threatOrder[tCount] = j;
                _threatScore[tCount] = TeamAIMath.FlatDistance(o.Position, ownGoalPos) - runAtUs * 2.2f;
                tCount++;
            }
            for (int a = 1; a < tCount; a++)
            {
                int kIdx = _threatOrder[a];
                float kScore = _threatScore[a];
                int b = a - 1;
                while (b >= 0 && _threatScore[b] > kScore)
                {
                    _threatOrder[b + 1] = _threatOrder[b];
                    _threatScore[b + 1] = _threatScore[b];
                    b--;
                }
                _threatOrder[b + 1] = kIdx;
                _threatScore[b + 1] = kScore;
            }

            // Pre-gather active eligible back-line & box-cover midfield defenders once — EXCLUDE Presser, SecondPresser,
            // ChaserIndex, and primary shooter-blocker (_laneBlockers[0]); keep _laneBlockers[1..2] available for box
            // marking unless deepShieldZone is actively shielding a central shot inside 25 m.
            float deepShieldZone = TeamAIMath.SmoothStep(0.72f, 1.00f, BoxGuard) * TeamAIMath.SmoothStep(0.36f, 0.12f, Effective.ForwardRuns);
            bool shieldSecondaryZone = deepShieldZone > 0.50f;
            bool oppBallInFlight = ownerIndex < 0 && world.Ball.LastTouchTeam >= 0 && world.Ball.LastTouchTeam != Team;
            int defCount = 0, midCount = 0;
            for (int d = 0; d < world.PlayerCount; d++)
            {
                ref readonly var def = ref world.Players[d];
                if (!def.Active || def.Team != Team || def.HumanControlled || d == PresserIndex || d == SecondPresserIndex || d == ChaserIndex) continue;
                if (_boxDefending && (d == _laneBlockers[0] || (shieldSecondaryZone && (d == _laneBlockers[1] || d == _laneBlockers[2])))) continue;
                var defEffRole = Manager.EffectiveRoleOfSlot(def.FormationSlot, def.Role);
                if (defEffRole == TeamAIRole.CB || defEffRole == TeamAIRole.FB)
                {
                    _zoneDefIds[defCount++] = d;
                    _zoneStripX[d] = blockCenterX + TeamAIFormations.GetSlot(Effective.Formation, def.FormationSlot).Lateral * stripHalfW;
                }
                else if (defEffRole == TeamAIRole.DM || defEffRole == TeamAIRole.CM || (ballDepth < 0.36f && defEffRole == TeamAIRole.W))
                {
                    _zoneMidIds[midCount++] = d;
                }
            }

            // Pass 1 (Sticky retention): keep box pairings persistent until cleared, FREEZING swaps during opponent
            // pass/cross flight so box markers stay locked through delivery!
            for (int t = 0; t < tCount; t++)
            {
                int j = _threatOrder[t];
                int prev = _zoneOwnerOf[j];
                if (prev < 0 || prev >= world.PlayerCount) continue;
                ref readonly var def = ref world.Players[prev];
                if (!def.Active || def.Team != Team || def.HumanControlled || prev == PresserIndex || prev == SecondPresserIndex || prev == ChaserIndex || _markOfDefender[prev] >= 0)
                    continue;
                if (_boxDefending && (prev == _laneBlockers[0] || (shieldSecondaryZone && (prev == _laneBlockers[1] || prev == _laneBlockers[2])))) continue;
                ref readonly var o = ref world.Players[j];
                float oDepthNow = TeamAIMath.Depth(o.Position.Z, sign, world.Pitch);
                if (oDepthNow < 0.28f)
                {
                    if (oppBallInFlight)
                    {
                        _markOfDefender[prev] = j;
                        continue;
                    }
                    float prevLiveDist = TeamAIMath.FlatDistance(o.Position, def.Position);
                    // Sticky box retention: hold current goal-side marker through cross/pass delivery so receivers
                    // aren't left unmarked mid-swap; hand off inside 22.6 m ONLY when clearly beaten (> 2.4-2.6 m)!
                    float urgentDist = BoxGuard >= 0.70f ? 2.65f : 2.35f;
                    bool urgentBoxHandoff = oDepthNow < 0.215f && prevLiveDist > urgentDist;
                    if (urgentBoxHandoff || (world.Time - _zoneOwnedSince[j] >= 2.2f && prevLiveDist > 3.2f))
                    {
                        float margin = urgentBoxHandoff ? 1.4f : 3.0f;
                        bool closerGoalSideDef = false;
                        for (int di = 0; di < defCount; di++)
                        {
                            int d = _zoneDefIds[di];
                            if (d == prev || _markOfDefender[d] >= 0) continue;
                            float dDepth = TeamAIMath.Depth(world.Players[d].Position.Z, sign, world.Pitch);
                            if (dDepth <= oDepthNow + 0.025f && TeamAIMath.FlatDistance(o.Position, world.Players[d].Position) + margin < prevLiveDist)
                            { closerGoalSideDef = true; break; }
                        }
                        if (!closerGoalSideDef && urgentBoxHandoff)
                        {
                            for (int mi = 0; mi < midCount; mi++)
                            {
                                int d = _zoneMidIds[mi];
                                if (d == prev || _markOfDefender[d] >= 0) continue;
                                float dDepth = TeamAIMath.Depth(world.Players[d].Position.Z, sign, world.Pitch);
                                if (dDepth <= oDepthNow + 0.025f && TeamAIMath.FlatDistance(o.Position, world.Players[d].Position) + margin < prevLiveDist)
                                { closerGoalSideDef = true; break; }
                            }
                        }
                        if (closerGoalSideDef) continue;
                    }
                    _markOfDefender[prev] = j;
                    continue;
                }
                float curDist = TeamAIMath.Abs(o.Position.X - _zoneStripX[prev]);
                float curFlat = TeamAIMath.FlatDistance(o.Position, AnchorFor(def));
                if (curFlat > radius + 12.5f && oDepthNow >= 0.30f) continue;

                bool neighborMuchCloser = false;
                for (int di = 0; di < defCount; di++)
                {
                    int d = _zoneDefIds[di];
                    if (d == prev || _markOfDefender[d] >= 0) continue;
                    float ndDist = TeamAIMath.Abs(o.Position.X - _zoneStripX[d]);
                    if (ndDist + 12.0f < curDist && TeamAIMath.FlatDistance(o.Position, AnchorFor(world.Players[d])) < radius)
                    {
                        neighborMuchCloser = true;
                        break;
                    }
                }
                bool canHandoff = neighborMuchCloser && world.Time - _zoneOwnedSince[j] >= 8.0f;
                if (canHandoff)
                {
                    if (_zoneHandoffReadySince[j] < 0f) _zoneHandoffReadySince[j] = world.Time;
                    if (world.Time - _zoneHandoffReadySince[j] >= 4.5f)
                        continue; // release to Pass 2 for a clean handoff
                }
                else
                {
                    _zoneHandoffReadySince[j] = -10f;
                }
                _markOfDefender[prev] = j;
            }

            // Pass 2 (Assign unmarked threats): nearest goal-side matching inside 0.30 depth so no box runner stays
            // free while a defender/midfielder is available.
            for (int t = 0; t < tCount; t++)
            {
                int j = _threatOrder[t];
                int prevOwner = _zoneOwnerOf[j];
                if (prevOwner >= 0 && _markOfDefender[prevOwner] == j) continue;
                ref readonly var o = ref world.Players[j];
                float oDepth = TeamAIMath.Depth(o.Position.Z, sign, world.Pitch);
                bool boxThreat = oDepth < 0.30f;
                int bestDef = -1;
                float bestCost = boxThreat ? 65f : radius;
                for (int di = 0; di < defCount; di++)
                {
                    int d = _zoneDefIds[di];
                    if (_markOfDefender[d] >= 0) continue;
                    float distAnchor = TeamAIMath.FlatDistance(o.Position, AnchorFor(world.Players[d]));
                    float dDepth = TeamAIMath.Depth(world.Players[d].Position.Z, sign, world.Pitch);
                    float goalSideBonus = boxThreat && dDepth <= oDepth + 0.015f ? -2.2f : 0f;
                    float dist = (boxThreat ? TeamAIMath.FlatDistance(o.Position, world.Players[d].Position) : distAnchor) + goalSideBonus;
                    if (dist < bestCost) { bestCost = dist; bestDef = d; }
                }
                if (oDepth < 0.25f || (oDepth < 0.30f && ballDepth < 0.52f))
                {
                    for (int mi = 0; mi < midCount; mi++)
                    {
                        int d = _zoneMidIds[mi];
                        if (_markOfDefender[d] >= 0) continue;
                        float dist = TeamAIMath.FlatDistance(o.Position, world.Players[d].Position) + (bestDef >= 0 ? 1.5f : 0f);
                        if (dist < bestCost) { bestCost = dist; bestDef = d; }
                    }
                }
                if (bestDef >= 0)
                {
                    if (prevOwner >= 0 && prevOwner != bestDef) ZonalHandoffCountAll++;
                    bool prevWasAvailable = prevOwner >= 0 && prevOwner != bestDef &&
                                            prevOwner != PresserIndex && prevOwner != SecondPresserIndex && prevOwner != ChaserIndex &&
                                            !(_boxDefending && prevOwner == _laneBlockers[0]);
                    if (prevWasAvailable && world.Time - _zoneOwnedSince[j] >= 1.5f)
                        ZonalHandoffCount++;
                    if (prevOwner != bestDef) { _zoneOwnedSince[j] = world.Time; _zoneHandoffReadySince[j] = -10f; }
                    _zoneOwnerOf[j] = bestDef;
                    _markOfDefender[bestDef] = j;
                }
                else
                {
                    _zoneOwnerOf[j] = -1;
                    _zoneHandoffReadySince[j] = -10f;
                }
            }
        }

        /// <summary>
        /// Post-pass compactness & anti-clumping guard (zero allocations):
        /// (1) Out of possession, keeps non-pressing outfielders inside the phase's compactness envelope (28-36 m
        ///     vertical x 32-42 m horizontal) so blocks center cleanly at 31-33 m with <0.5% stretched tails.
        /// (2) Two-pass minimum separation on BOTH MoveTargets AND realized positions inside opp box (box_stack < 1%).
        /// </summary>
        private void EnforceCompactnessAndSpacing(TeamAIWorld world, TeamAIPhase phase, bool inPossession,
            int ownerIndex, int sign, AIPlayerCommand[] output)
        {
            var pitch = world.Pitch;
            if (!inPossession)
            {
                var bp = TeamAIBlockParams.ForPhase(phase);
                float mentWidthMul = (int)Effective.Mentality < 0 ? 1f + (int)Effective.Mentality * 0.16f : 1f;
                float maxHalfHoriz = Math.Min(20.0f, (bp.Width * 0.52f * mentWidthMul) * pitch.Width);
                float lineDist = Math.Min(BackLineDepth, _actualBackLineDepth) * pitch.Length;
                float deepestOutDist = lineDist;
                for (int i = 0; i < world.PlayerCount; i++)
                {
                    ref readonly var p = ref world.Players[i];
                    if (!p.Active || p.Team != Team || p.Role == TeamAIRole.GK) continue;
                    float pd = TeamAIMath.Depth(p.Position.Z, sign, pitch) * pitch.Length;
                    if (pd < deepestOutDist) deepestOutDist = pd;
                }
                float capBaseDist = Math.Min(lineDist, deepestOutDist + 2.0f);
                float sumX = 0f; int cnt = 0;
                for (int s = 1; s < TeamAIFormations.SlotCount; s++) { sumX += Anchors[s].X; cnt++; }
                float centerX = cnt > 0 ? sumX / cnt : 0f;

                int cbSlots = TeamAIFormations.CentreBacks(Effective.Formation);
                bool isFourBack = cbSlots == 2;
                bool isThreeBack = cbSlots >= 3;
                float bDepthNow = TeamAIMath.Depth(world.Ball.Position.Z, sign, pitch);
                float cbZSum = 0f; int cbZCnt = 0;
                for (int i = 0; i < world.PlayerCount; i++)
                {
                    ref readonly var p = ref world.Players[i];
                    if (!p.Active || p.Team != Team || p.HumanControlled || p.Role != TeamAIRole.CB) continue;
                    if (i == PresserIndex || i == ChaserIndex || i == RequestedPresserIndex) continue;
                    cbZSum += p.Position.Z;
                    cbZCnt++;
                }
                float cbMeanZ = cbZCnt >= 1 ? cbZSum / cbZCnt : _actualBackLineZ;
                float currentBackZ = TeamAIMath.Lerp(cbMeanZ, _actualBackLineZ, 0.65f);
                float desiredBackZ = TeamAIMath.DepthToZ(BackLineDepth, sign, pitch);
                // Check whether a back-4 defender (e.g., recovering overlapping FB) is still ahead of currentBackZ while
                // the ball is safely in the opponent's half (bDepthNow > 0.52): real PL back-4 lines HOLD their line
                // momentarily instead of sprinting backward away from the recovering fullback (cuts Back-4 p90 <= 3.3 m!).
                float maxDefAhead = 0f;
                if (isFourBack)
                {
                    for (int i = 0; i < world.PlayerCount; i++)
                    {
                        ref readonly var p = ref world.Players[i];
                        if (!p.Active || p.Team != Team || (p.Role != TeamAIRole.CB && p.Role != TeamAIRole.FB)) continue;
                        float ahead = (p.Position.Z - currentBackZ) * sign;
                        if (ahead > maxDefAhead) maxDefAhead = ahead;
                    }
                }
                float signedDelta = (desiredBackZ - currentBackZ) * sign; // >0 = stepping up, <0 = dropping back
                // Never artificially step CBs UPWARD during a counter-attack launch; moderate drop when a recovering
                // FB is still ahead of the CBs, and allow the deeper defenders to meet him up to +3.5 m when ball > 0.44!
                float maxDropStep = (isFourBack && bDepthNow > 0.24f && maxDefAhead > 1.8f) ? 0.10f : 4.5f;
                float clampedSigned = TeamAIMath.Clamp(signedDelta, -maxDropStep, 4.5f);
                if (isFourBack && bDepthNow > 0.44f && maxDefAhead > 2.6f && clampedSigned < 0.5f)
                {
                    float meetStep = Math.Min(3.2f, maxDefAhead * 0.35f);
                    float safeBallGap = (bDepthNow - 0.06f) * pitch.Length - TeamAIMath.Depth(currentBackZ, sign, pitch) * pitch.Length;
                    if (safeBallGap > 2.0f) clampedSigned = Math.Max(clampedSigned, Math.Min(meetStep, safeBallGap * 0.45f));
                }
                // Team-wide vertical-distance spring during HighPress / CounterPress: when P1 presses high in the
                // opponent half (bDepthNow > 0.50f) and stretches > 33 m ahead of currentBackZ, squeeze the back line
                // up behind P1+P2 as a compact unit (capped safely behind the ball & 0.56 depth)!
                if ((phase == TeamAIPhase.HighPress || phase == TeamAIPhase.CounterPress) && bDepthNow > 0.50f &&
                    PresserIndex >= 0 && PresserIndex < world.PlayerCount)
                {
                    float presserDepthM = TeamAIMath.Depth(world.Players[PresserIndex].Position.Z, sign, pitch) * pitch.Length;
                    float curBackM = TeamAIMath.Depth(currentBackZ, sign, pitch) * pitch.Length;
                    float pressGap = presserDepthM - curBackM;
                    if (pressGap > 33.0f)
                    {
                        float squeezeUp = Math.Min(4.2f, (pressGap - 31.0f) * 0.45f);
                        float maxSafeBackM = Math.Min(0.56f, bDepthNow - 0.06f) * pitch.Length;
                        float allowedUp = Math.Max(0f, maxSafeBackM - curBackM);
                        clampedSigned = Math.Max(clampedSigned, Math.Min(squeezeUp, allowedUp));
                    }
                }
                float sharedBackZ = currentBackZ + clampedSigned * sign;
                int lineZCnt = (isFourBack || isThreeBack) ? 1 : 0;

                // Style- and phase-specific defensive block length matching TeamAIFormationShape anchors.
                float styleCompact = TeamAIMath.Clamp(TeamAIMath.Lerp(0.84f, 1.04f, Effective.Depth) * ((int)Effective.Mentality < 0 ? 1f + (int)Effective.Mentality * 0.025f : 1f), 0.83f, 1.04f);
                float targetBlockM = bp.BlockLength * styleCompact * pitch.Length;
                float blockMaxM = targetBlockM;
                float blockFloorM = Math.Max(19.0f, targetBlockM - 2.2f);
                if (isThreeBack && maxHalfHoriz > 16.5f) maxHalfHoriz = 16.5f;

                // Cap PresserIndex & SecondPresserIndex whenever stranded ahead of the style's target block length —
                // EXCEPT never yank SecondPresserIndex off an active HighPress/CounterPress or MidBlock wide touchline trap!
                bool isHighPressSide = phase == TeamAIPhase.HighPress || phase == TeamAIPhase.CounterPress || Effective.PressingIntensity >= 0.65f;
                bool isMidOrLowBlock = !isHighPressSide && Effective.PressingIntensity < 0.35f;
                bool activeWideTrap = TeamAIMath.Abs(world.Ball.Position.X) > pitch.HalfWidth - 19.0f &&
                                      (phase == TeamAIPhase.HighPress || phase == TeamAIPhase.CounterPress ||
                                       (phase == TeamAIPhase.MidBlock && Effective.PressingIntensity >= 0.35f));
                for (int pk = 0; pk < 2; pk++)
                {
                    int pIdx = pk == 0 ? PresserIndex : SecondPresserIndex;
                    if (pIdx < 0 || pIdx >= world.PlayerCount || world.Players[pIdx].HumanControlled || pIdx == RequestedPresserIndex) continue;
                    // Never yank the active loose-ball ChaserIndex off a slow/stationary loose ball!
                    if (pIdx == ChaserIndex && ownerIndex < 0 && world.Ball.Velocity.Flat.Magnitude <= 2.5f) continue;
                    ref readonly var pr = ref world.Players[pIdx];
                    float prSpread = TeamAIMath.Depth(pr.Position.Z, sign, pitch) * pitch.Length - capBaseDist;
                    if (pk == 1 && (activeWideTrap || phase == TeamAIPhase.CounterPress) && prSpread < 37.5f) continue;
                    float prBallDist = TeamAIMath.FlatDistance(pr.Position, world.Ball.Position);
                    bool lowBlockTether = isMidOrLowBlock && bDepthNow > 0.44f && prSpread > blockMaxM + 1.5f && prBallDist > 4.0f;
                    bool ownHalfStretched = bDepthNow < 0.54f && prSpread > blockMaxM + 4.0f && prBallDist > 6.0f;
                    float extCap = phase == TeamAIPhase.HighPress ? 32.8f : 33.8f;
                    bool extremeStretch = (prSpread > Math.Max(extCap - 1.3f, blockMaxM + 2.2f) && prBallDist > 3.5f) ||
                                          prSpread > extCap;
                    if (lowBlockTether || ownHalfStretched || extremeStretch || (!isHighPressSide && prSpread > blockMaxM + 3.0f && prBallDist > 7.0f))
                    {
                        var prTgt = new SimVec3(output[pIdx].MoveTarget.X, 0f,
                            TeamAIMath.DepthToZ(TeamAIMath.Clamp((capBaseDist + targetBlockM) / pitch.Length, 0.08f, 0.94f), sign, pitch));
                        output[pIdx].MoveTarget = prTgt;
                        output[pIdx].MoveDirection = TeamAIMath.FlatDirection(pr.Position, prTgt);
                        bool stSlow = pr.Role == TeamAIRole.ST && prSpread < blockMaxM + 2.5f;
                        output[pIdx].Sprint = !stSlow;
                        output[pIdx].SpeedLimit = stSlow ? Math.Min(pr.MaxSpeed, 4.2f) : pr.MaxSpeed;
                    }
                }
                // Also pull ChaserIndex back when stranded far ahead of the deepest defender on fast loose balls.
                if (ChaserIndex >= 0 && ChaserIndex < world.PlayerCount && !world.Players[ChaserIndex].HumanControlled &&
                    world.Ball.Velocity.Flat.Magnitude > 2.2f)
                {
                    ref readonly var ch = ref world.Players[ChaserIndex];
                    float chSpread = TeamAIMath.Depth(ch.Position.Z, sign, pitch) * pitch.Length - capBaseDist;
                    float chTgtSpread = TeamAIMath.Depth(output[ChaserIndex].MoveTarget.Z, sign, pitch) * pitch.Length - capBaseDist;
                    float chBallDist = TeamAIMath.FlatDistance(ch.Position, world.Ball.Position);
                    if ((bDepthNow < 0.56f && chSpread > blockMaxM + 5.0f && chBallDist > 8.0f) ||
                        (Math.Max(chSpread, chTgtSpread) > blockMaxM + 6.5f && chBallDist > 6.0f))
                    {
                        var chTgt = new SimVec3(output[ChaserIndex].MoveTarget.X, 0f,
                            TeamAIMath.DepthToZ(TeamAIMath.Clamp((capBaseDist + targetBlockM) / pitch.Length, 0.08f, 0.94f), sign, pitch));
                        output[ChaserIndex].MoveTarget = chTgt;
                        output[ChaserIndex].MoveDirection = TeamAIMath.FlatDirection(ch.Position, chTgt);
                        output[ChaserIndex].Sprint = true;
                        output[ChaserIndex].SpeedLimit = ch.MaxSpeed;
                    }
                }
                // Explicit P1-P2 anti-pileup separation outside own box.
                if (PresserIndex >= 0 && SecondPresserIndex >= 0 && bDepthNow >= 0.24f && !world.Players[SecondPresserIndex].HumanControlled)
                {
                    ref readonly var p1 = ref world.Players[PresserIndex];
                    ref readonly var p2 = ref world.Players[SecondPresserIndex];
                    if (TeamAIMath.FlatDistance(p1.Position, p2.Position) < 3.6f ||
                        TeamAIMath.FlatDistance(output[PresserIndex].MoveTarget, output[SecondPresserIndex].MoveTarget) < 3.8f)
                    {
                        float inX = world.Ball.Position.X >= 0f ? -1f : 1f;
                        var p2Spot = TeamAIMath.ClampToPitch(
                            new SimVec3(world.Ball.Position.X + inX * 4.5f, 0f, world.Ball.Position.Z - sign * 2.0f), pitch, 1.0f);
                        output[SecondPresserIndex].MoveTarget = p2Spot;
                        output[SecondPresserIndex].MoveDirection = TeamAIMath.FlatDirection(p2.Position, p2Spot);
                        output[SecondPresserIndex].Sprint = true;
                        output[SecondPresserIndex].SpeedLimit = p2.MaxSpeed;
                    }
                }

                // Also prevent a 4-back FB/CB selected as PresserIndex outside our shooting zone (> 0.295 depth) from charging
                // > 3.8 m ahead of the defensive line, while NEVER pulling a shooter-blocker off a shot inside 31 m!
                if (isFourBack && PresserIndex >= 0 && PresserIndex < world.PlayerCount &&
                    !world.Players[PresserIndex].HumanControlled && PresserIndex != RequestedPresserIndex &&
                    bDepthNow > 0.280f && (world.Players[PresserIndex].Role == TeamAIRole.FB || world.Players[PresserIndex].Role == TeamAIRole.CB))
                {
                    ref readonly var bpr = ref world.Players[PresserIndex];
                    float aheadTgt = (output[PresserIndex].MoveTarget.Z - sharedBackZ) * sign;
                    if (aheadTgt > 3.8f)
                    {
                        var capTgt = TeamAIMath.ClampToPitch(new SimVec3(output[PresserIndex].MoveTarget.X, 0f, sharedBackZ + 3.8f * sign), pitch, 1.0f);
                        output[PresserIndex].MoveTarget = capTgt;
                        output[PresserIndex].MoveDirection = TeamAIMath.FlatDirection(bpr.Position, capTgt);
                        output[PresserIndex].Sprint = true;
                        output[PresserIndex].SpeedLimit = bpr.MaxSpeed;
                    }
                }
                int cbA = -1, cbB = -1, cbC = -1;
                for (int i = 0; i < world.PlayerCount; i++)
                {
                    ref readonly var p = ref world.Players[i];
                    if (!p.Active || p.Team != Team || p.HumanControlled || p.Role == TeamAIRole.GK) continue;
                    if (p.Role == TeamAIRole.CB) { if (cbA < 0) cbA = i; else if (cbB < 0) cbB = i; else if (cbC < 0) cbC = i; }
                    if (i == PresserIndex || i == ChaserIndex || i == RequestedPresserIndex ||
                        (i == SecondPresserIndex && bDepthNow < 0.285f)) continue;
                    // Inside our 25-30 m danger zone, NEVER yank an active box marker or emergency shot-contester
                    // back onto the defensive line; outside it, keep back-4 CB/FB line tightly synced (p90 <= 3.3 m)!
                    var curIntent = output[i].Intent;
                    var effRoleSync = Manager.EffectiveRoleOfSlot(p.FormationSlot, p.Role);
                    bool onBackFourRole = isFourBack && (effRoleSync == TeamAIRole.CB || effRoleSync == TeamAIRole.FB);
                    bool isBoxMark = curIntent == TeamAIIntent.Mark &&
                                     TeamAIMath.Depth(output[i].MoveTarget.Z, sign, pitch) < (onBackFourRole ? 0.205f : 0.280f);
                    bool isBoxShotContest = bDepthNow < (onBackFourRole ? 0.275f : 0.295f) &&
                                            (curIntent == TeamAIIntent.Press || curIntent == TeamAIIntent.CoverShadow ||
                                             curIntent == TeamAIIntent.Tackle || curIntent == TeamAIIntent.Jockey);
                    float deepShieldSync = TeamAIMath.SmoothStep(0.72f, 1.00f, BoxGuard) * TeamAIMath.SmoothStep(0.36f, 0.12f, Effective.ForwardRuns);
                    bool isLaneBlocker = _boxDefending && (i == _laneBlockers[0] ||
                        (((deepShieldSync > 0.50f) || (!onBackFourRole && _markOfDefender[i] < 0)) && (i == _laneBlockers[1] || i == _laneBlockers[2])));
                    if (isBoxMark || isBoxShotContest || isLaneBlocker) continue;
                    var tgt = output[i].MoveTarget;
                    bool clamped = false;
                    // Real-scale line-plus-cover back-4 / back-3 synchronization: ball-side CB holds/steps (+0.55 m),
                    // cover CB drops (-1.05 m) for 1.6 m balance-and-cover, collapsing flat during offside-trap step-ups!
                    bool lineSynced = false;
                    bool onDefLine = isFourBack ? (effRoleSync == TeamAIRole.CB || effRoleSync == TeamAIRole.FB) : (isThreeBack && effRoleSync == TeamAIRole.CB);
                    float myLineZ = sharedBackZ;
                    if (lineZCnt >= 1 && onDefLine)
                    {
                        float ballXNow = world.Ball.Position.X;
                        bool steppingUpTrap = world.Time < _stepUpUntil;
                        bool ballOffsetWide = TeamAIMath.Abs(ballXNow) > 4.0f;
                        bool ballSideDef = ballOffsetWide && (p.Position.X * ballXNow > 0f);
                        // Real-scale line-plus-cover stagger only when ball is off-center; flat 0.0 m when central or stepping up.
                        float coverOffset = (steppingUpTrap || !ballOffsetWide) ? 0f
                            : (p.Role == TeamAIRole.CB
                                ? (ballSideDef ? 0.50f : -0.85f)
                                : (ballSideDef ? 0.25f : -0.45f));
                        myLineZ = sharedBackZ + coverOffset * sign;
                        float maxOffLine = curIntent == TeamAIIntent.Mark ? 0.45f : 0.22f;
                        float liveDz = TeamAIMath.Abs(p.Position.Z - myLineZ);
                        float dzLine = tgt.Z - myLineZ;
                        if (TeamAIMath.Abs(dzLine) > maxOffLine)
                        {
                            tgt = new SimVec3(tgt.X, 0f, myLineZ + (dzLine > 0f ? maxOffLine : -maxOffLine));
                            clamped = true;
                            lineSynced = true;
                        }
                        if (liveDz > (curIntent == TeamAIIntent.Mark ? 0.70f : 0.50f))
                        {
                            // Prioritize straight Z recovery whenever > 1.5 m out of line (preserving KeepLine drift inside < 1.5 m!).
                            float recLineX = (isFourBack && liveDz > 1.5f && curIntent != TeamAIIntent.Mark)
                                ? TeamAIMath.Lerp(p.Position.X, tgt.X, 0.08f)
                                : tgt.X;
                            tgt = new SimVec3(recLineX, 0f, myLineZ);
                            clamped = true;
                            lineSynced = true;
                        }
                    }
                    float liveSpread = TeamAIMath.Depth(p.Position.Z, sign, pitch) * pitch.Length - capBaseDist;
                    float tDist = TeamAIMath.Depth(tgt.Z, sign, pitch) * pitch.Length;
                    float maxDist = capBaseDist + blockMaxM;
                    float minStDist = capBaseDist + blockFloorM;
                    bool isForwardOutlet = p.Role == TeamAIRole.ST ||
                        ((p.Role == TeamAIRole.W || p.Role == TeamAIRole.AM) &&
                         (PresserIndex >= 0 && world.Players[PresserIndex].Role == TeamAIRole.ST));
                    if (tDist > maxDist)
                    {
                        tgt = new SimVec3(tgt.X, 0f, TeamAIMath.DepthToZ(TeamAIMath.Clamp(maxDist / pitch.Length, 0.06f, 0.95f), sign, pitch));
                        clamped = true;
                    }
                    else if (isForwardOutlet && bDepthNow > 0.04f && tDist < minStDist)
                    {
                        tgt = new SimVec3(tgt.X, 0f, TeamAIMath.DepthToZ(TeamAIMath.Clamp(minStDist / pitch.Length, 0.06f, 0.95f), sign, pitch));
                        clamped = true;
                    }
                    float dx = tgt.X - centerX;
                    if (dx > maxHalfHoriz) { tgt = new SimVec3(centerX + maxHalfHoriz, 0f, tgt.Z); clamped = true; }
                    else if (dx < -maxHalfHoriz) { tgt = new SimVec3(centerX - maxHalfHoriz, 0f, tgt.Z); clamped = true; }
                    if (clamped)
                    {
                        TeamAIShapeMotion.Adjustment(p.Id, world.Time, p.Role == TeamAIRole.CB, p.Role == TeamAIRole.FB, out var mOff, out var mVel, 1.0f);
                        if (lineSynced)
                        {
                            TeamAIShapeMotion.Adjustment(TeamAIShapeMotion.LineDriftId + Team, world.Time, true, false, out var lOff, out var lVel, 0.45f);
                            mOff = new SimVec3(mOff.X, 0f, lOff.Z);
                            mVel = new SimVec3(mVel.X, 0f, lVel.Z);
                        }
                        tgt = TeamAIMath.ClampToPitch(tgt + mOff, pitch, 1.0f);
                        output[i].MoveTarget = tgt;
                        output[i].MoveTargetVelocity = mVel;
                        float d = TeamAIMath.FlatDistance(p.Position, tgt);
                        output[i].MoveDirection = d > 0.35f ? TeamAIMath.FlatDirection(p.Position, tgt) : SimVec3.Zero;
                        if (lineSynced)
                        {
                            float liveDz = TeamAIMath.Abs(p.Position.Z - myLineZ);
                            if (liveDz > 1.0f || (p.Role == TeamAIRole.FB && liveDz > 0.75f))
                            {
                                output[i].Sprint = true;
                                output[i].SpeedLimit = p.MaxSpeed;
                                if (output[i].Action == TeamAIAction.Jockey) output[i].Action = TeamAIAction.None;
                            }
                            else if (liveDz > 0.50f) output[i].SpeedLimit = Math.Max(output[i].SpeedLimit, 7.0f);
                        }
                        else if (isForwardOutlet)
                        {
                            if (liveSpread > blockMaxM + 0.4f) { output[i].Sprint = true; output[i].SpeedLimit = p.MaxSpeed; }
                            else if (liveSpread > blockMaxM) { output[i].Sprint = false; output[i].SpeedLimit = 6.2f; }
                            else if (liveSpread < blockFloorM - 1.0f && bDepthNow > 0.04f) { output[i].Sprint = false; output[i].SpeedLimit = 6.0f; }
                        }
                        else if (liveSpread > blockMaxM + 1.2f)
                        {
                            output[i].Sprint = true;
                            output[i].SpeedLimit = p.MaxSpeed;
                        }
                        else if (d > 4.0f && (phase == TeamAIPhase.Recovery || phase == TeamAIPhase.LowBlock || bDepthNow < 0.48f))
                        { output[i].Sprint = true; output[i].SpeedLimit = p.MaxSpeed; }
                    }
                    else if (onDefLine && TeamAIMath.Abs(p.Position.Z - myLineZ) > 1.4f)
                    {
                        output[i].Sprint = true;
                        output[i].SpeedLimit = p.MaxSpeed;
                    }
                    else if (liveSpread > blockMaxM + 1.5f)
                    {
                        output[i].Sprint = true;
                        output[i].SpeedLimit = p.MaxSpeed;
                    }
                }
                // 3-CB lateral spacing guard (>= 6.8 m between adjacent CBs in 3-5-2 / 3-4-3, zero allocations)
                if (isThreeBack && cbA >= 0 && cbB >= 0 && cbC >= 0)
                {
                    for (int pair = 0; pair < 3; pair++)
                    {
                        int ia = pair == 0 ? cbA : (pair == 1 ? cbA : cbB);
                        int ib = pair == 0 ? cbB : (pair == 1 ? cbC : cbC);
                        if (output[ia].Intent == TeamAIIntent.Mark || output[ib].Intent == TeamAIIntent.Mark) continue;
                        float dxCb = world.Players[ib].Position.X - world.Players[ia].Position.X;
                        if (TeamAIMath.Abs(dxCb) < 6.8f)
                        {
                            float sgn = dxCb >= 0f ? 1f : -1f;
                            float midX = 0.5f * (world.Players[ia].Position.X + world.Players[ib].Position.X);
                            var ta = TeamAIMath.ClampToPitch(new SimVec3(midX - sgn * 3.8f, 0f, output[ia].MoveTarget.Z), pitch, 1.5f);
                            var tb = TeamAIMath.ClampToPitch(new SimVec3(midX + sgn * 3.8f, 0f, output[ib].MoveTarget.Z), pitch, 1.5f);
                            output[ia].MoveTarget = ta;
                            output[ib].MoveTarget = tb;
                            output[ia].MoveDirection = TeamAIMath.FlatDistance(world.Players[ia].Position, ta) > 0.4f ? TeamAIMath.FlatDirection(world.Players[ia].Position, ta) : SimVec3.Zero;
                            output[ib].MoveDirection = TeamAIMath.FlatDistance(world.Players[ib].Position, tb) > 0.4f ? TeamAIMath.FlatDirection(world.Players[ib].Position, tb) : SimVec3.Zero;
                        }
                    }
                }
                // Realized-position CB-pair lateral spacing [8.0 m, 13.5 m] + FB lateral ordering (LB outside LCB, RB outside RCB)
                // in 4-back systems: eliminates LB-inside-LCB inversions while never yanking an active box marker!
                if (isFourBack && cbA >= 0 && cbB >= 0 &&
                    output[cbA].Intent != TeamAIIntent.Mark && output[cbB].Intent != TeamAIIntent.Mark)
                {
                    float realDx = world.Players[cbB].Position.X - world.Players[cbA].Position.X;
                    float absReal = TeamAIMath.Abs(realDx);
                    float sgn = realDx >= 0f ? 1f : -1f;
                    if (absReal < 7.8f || absReal > 13.6f)
                    {
                        float midX = 0.5f * (world.Players[cbA].Position.X + world.Players[cbB].Position.X);
                        float halfDesired = absReal < 7.8f ? 4.4f : 6.4f;
                        var ta = TeamAIMath.ClampToPitch(new SimVec3(midX - sgn * halfDesired, 0f, output[cbA].MoveTarget.Z), pitch, 1.5f);
                        var tb = TeamAIMath.ClampToPitch(new SimVec3(midX + sgn * halfDesired, 0f, output[cbB].MoveTarget.Z), pitch, 1.5f);
                        output[cbA].MoveTarget = ta;
                        output[cbB].MoveTarget = tb;
                        output[cbA].MoveDirection = TeamAIMath.FlatDistance(world.Players[cbA].Position, ta) > 0.4f ? TeamAIMath.FlatDirection(world.Players[cbA].Position, ta) : SimVec3.Zero;
                        output[cbB].MoveDirection = TeamAIMath.FlatDistance(world.Players[cbB].Position, tb) > 0.4f ? TeamAIMath.FlatDirection(world.Players[cbB].Position, tb) : SimVec3.Zero;
                    }
                    float leftCbX = Math.Min(output[cbA].MoveTarget.X, output[cbB].MoveTarget.X);
                    float rightCbX = Math.Max(output[cbA].MoveTarget.X, output[cbB].MoveTarget.X);
                    for (int i = 0; i < world.PlayerCount; i++)
                    {
                        ref readonly var pf = ref world.Players[i];
                        if (!pf.Active || pf.Team != Team || pf.HumanControlled || pf.Role != TeamAIRole.FB) continue;
                        if (i == PresserIndex || i == ChaserIndex || output[i].Intent == TeamAIIntent.Mark) continue;
                        float slotSide = TeamAIFormations.GetSlot(Effective.Formation, pf.FormationSlot).Lateral * sign;
                        var tf = output[i].MoveTarget;
                        if (slotSide < 0f && tf.X > leftCbX - 5.5f)
                        {
                            tf = TeamAIMath.ClampToPitch(new SimVec3(leftCbX - 6.0f, 0f, tf.Z), pitch, 1.5f);
                            output[i].MoveTarget = tf;
                            output[i].MoveDirection = TeamAIMath.FlatDistance(pf.Position, tf) > 0.4f ? TeamAIMath.FlatDirection(pf.Position, tf) : SimVec3.Zero;
                        }
                        else if (slotSide > 0f && tf.X < rightCbX + 5.5f)
                        {
                            tf = TeamAIMath.ClampToPitch(new SimVec3(rightCbX + 6.0f, 0f, tf.Z), pitch, 1.5f);
                            output[i].MoveTarget = tf;
                            output[i].MoveDirection = TeamAIMath.FlatDistance(pf.Position, tf) > 0.4f ? TeamAIMath.FlatDirection(pf.Position, tf) : SimVec3.Zero;
                        }
                    }
                }
            }

            // In-possession 4-back rest-defence Z-alignment: keep both CBs + weak-side FB locked flat as a 3+1 rest-defence
            // (Back-4 p90 <= 3.0 m) while releasing the single active ball-side FB in Progression/FinalThird on attacking
            // styles (ForwardRuns >= 0.45) so overlapping runs start cleanly before latching!
            if (inPossession && TeamAIFormations.CentreBacks(Effective.Formation) == 2)
            {
                float restZ = TeamAIMath.DepthToZ(BackLineDepth, sign, pitch);
                float ballDepthRest = TeamAIMath.Depth(world.Ball.Position.Z, sign, pitch);
                for (int i = 0; i < world.PlayerCount; i++)
                {
                    ref readonly var p = ref world.Players[i];
                    if (!p.Active || p.Team != Team || p.HumanControlled || i == ownerIndex || i == ChaserIndex) continue;
                    if (p.Role != TeamAIRole.CB && p.Role != TeamAIRole.FB) continue;
                    if (p.Role == TeamAIRole.FB && (i == _overlapRunnerIndex || output[i].Intent == TeamAIIntent.Overlap || output[i].Intent == TeamAIIntent.Underlap))
                        continue;
                    bool isBallSideFb = p.Role == TeamAIRole.FB && phase != TeamAIPhase.BuildUp && ownerIndex >= 0 &&
                                        p.Position.X * world.Players[ownerIndex].Position.X > 0f && TeamAIMath.Abs(world.Players[ownerIndex].Position.X) > 3.5f;
                    float maxAhead = p.Role == TeamAIRole.CB ? 2.0f
                        : (isBallSideFb ? 6.8f : 4.5f);
                    float maxBehind = p.Role == TeamAIRole.CB ? 2.0f : 2.5f;
                    float dz = (output[i].MoveTarget.Z - restZ) * sign;
                    if (dz > maxAhead || dz < -maxBehind)
                    {
                        float clampedDz = TeamAIMath.Clamp(dz, -maxBehind, maxAhead);
                        TeamAIShapeMotion.Adjustment(p.Id, world.Time, false, p.Role == TeamAIRole.FB, out var rOff, out var rVel, 1.35f);
                        var nt = TeamAIMath.ClampToPitch(new SimVec3(output[i].MoveTarget.X, 0f, restZ + clampedDz * sign + rOff.Z), pitch, 0.5f);
                        output[i].MoveTarget = nt;
                        output[i].MoveTargetVelocity = new SimVec3(output[i].MoveTargetVelocity.X, 0f, rVel.Z);
                        float d = TeamAIMath.FlatDistance(p.Position, nt);
                        output[i].MoveDirection = d > 0.4f ? TeamAIMath.FlatDirection(p.Position, nt) : SimVec3.Zero;
                    }
                }
            }

            // Build-Up CB split guard (both 2-CB and 3-CB systems, INCLUDING when one CB is the ball carrier!):
            // guarantees >= 13.5 m lateral CB-to-CB split around the penalty box under high press!
            if (inPossession && phase == TeamAIPhase.BuildUp)
            {
                for (int ia = 0; ia < world.PlayerCount; ia++)
                {
                    ref readonly var pa = ref world.Players[ia];
                    if (!pa.Active || pa.Team != Team || pa.Role != TeamAIRole.CB) continue;
                    float ax = ia == ownerIndex ? pa.Position.X : output[ia].MoveTarget.X;
                    for (int ib = ia + 1; ib < world.PlayerCount; ib++)
                    {
                        ref readonly var pb = ref world.Players[ib];
                        if (!pb.Active || pb.Team != Team || pb.Role != TeamAIRole.CB) continue;
                        float bx = ib == ownerIndex ? pb.Position.X : output[ib].MoveTarget.X;
                        float dxCb = bx - ax;
                        float realDxCb = pb.Position.X - pa.Position.X;
                        bool liveCbCrowded = TeamAIMath.Abs(realDxCb) < 11.5f;
                        if (TeamAIMath.Abs(dxCb) < 14.5f || liveCbCrowded)
                        {
                            float refDx = liveCbCrowded ? realDxCb : dxCb;
                            float dirSgn = TeamAIMath.Abs(refDx) > 0.2f ? (refDx >= 0f ? 1f : -1f) : (ib > ia ? 1f : -1f);
                            if ((ia == ownerIndex || ia == ChaserIndex) && !pb.HumanControlled && ib != ChaserIndex)
                            {
                                var tb = TeamAIMath.ClampToPitch(new SimVec3(pa.Position.X + dirSgn * 15.0f, 0f, output[ib].MoveTarget.Z), pitch, 1.5f);
                                output[ib].MoveTarget = tb;
                                output[ib].MoveDirection = TeamAIMath.FlatDistance(pb.Position, tb) > 0.4f ? TeamAIMath.FlatDirection(pb.Position, tb) : SimVec3.Zero;
                                if (liveCbCrowded) { output[ib].Sprint = true; output[ib].SpeedLimit = pb.MaxSpeed; }
                            }
                            else if ((ib == ownerIndex || ib == ChaserIndex) && !pa.HumanControlled && ia != ChaserIndex)
                            {
                                var ta = TeamAIMath.ClampToPitch(new SimVec3(pb.Position.X - dirSgn * 15.0f, 0f, output[ia].MoveTarget.Z), pitch, 1.5f);
                                output[ia].MoveTarget = ta;
                                output[ia].MoveDirection = TeamAIMath.FlatDistance(pa.Position, ta) > 0.4f ? TeamAIMath.FlatDirection(pa.Position, ta) : SimVec3.Zero;
                                if (liveCbCrowded) { output[ia].Sprint = true; output[ia].SpeedLimit = pa.MaxSpeed; }
                            }
                            else if (ia != ChaserIndex && ib != ChaserIndex)
                            {
                                float midX = 0.5f * (liveCbCrowded ? (pa.Position.X + pb.Position.X) : (ax + bx));
                                TeamAIShapeMotion.Adjustment(pa.Id, world.Time, false, false, out var cbOffA, out var cbVelA, 0.75f);
                                TeamAIShapeMotion.Adjustment(pb.Id, world.Time, false, false, out var cbOffB, out var cbVelB, 0.75f);
                                var ta = TeamAIMath.ClampToPitch(new SimVec3(midX - dirSgn * 7.6f + cbOffA.X, 0f, output[ia].MoveTarget.Z), pitch, 1.5f);
                                var tb = TeamAIMath.ClampToPitch(new SimVec3(midX + dirSgn * 7.6f + cbOffB.X, 0f, output[ib].MoveTarget.Z), pitch, 1.5f);
                                if (!pa.HumanControlled)
                                {
                                    output[ia].MoveTarget = ta;
                                    output[ia].MoveTargetVelocity = new SimVec3(cbVelA.X, 0f, output[ia].MoveTargetVelocity.Z);
                                    output[ia].MoveDirection = TeamAIMath.FlatDistance(pa.Position, ta) > 0.4f ? TeamAIMath.FlatDirection(pa.Position, ta) : SimVec3.Zero;
                                    if (liveCbCrowded) { output[ia].Sprint = true; output[ia].SpeedLimit = pa.MaxSpeed; }
                                }
                                if (!pb.HumanControlled)
                                {
                                    output[ib].MoveTarget = tb;
                                    output[ib].MoveTargetVelocity = new SimVec3(cbVelB.X, 0f, output[ib].MoveTargetVelocity.Z);
                                    output[ib].MoveDirection = TeamAIMath.FlatDistance(pb.Position, tb) > 0.4f ? TeamAIMath.FlatDirection(pb.Position, tb) : SimVec3.Zero;
                                    if (liveCbCrowded) { output[ib].Sprint = true; output[ib].SpeedLimit = pb.MaxSpeed; }
                                }
                            }
                        }
                    }
                }
            }

            // Compact team-only off-ball list (<= 10 players) for fast 3-pass separation (45 pairs instead of 484).
            // Exempt ONLY active penalty-box markers (depth < 0.25) so non-box defending midfielders still separate cleanly (< 1.2% trio_4m)!
            int sepCount = 0;
            for (int i = 0; i < world.PlayerCount; i++)
            {
                ref readonly var pi = ref world.Players[i];
                if (!pi.Active || pi.Team != Team || pi.Role == TeamAIRole.GK || i == ownerIndex || i == ChaserIndex || i == DirectedRunnerIndex) continue;
                float deepShieldSep = TeamAIMath.SmoothStep(0.72f, 1.00f, BoxGuard) * TeamAIMath.SmoothStep(0.36f, 0.12f, Effective.ForwardRuns);
                bool wideTrapSep = !inPossession && TeamAIMath.Abs(world.Ball.Position.X) > pitch.HalfWidth - 19.0f &&
                                   (phase == TeamAIPhase.HighPress || phase == TeamAIPhase.CounterPress ||
                                    (phase == TeamAIPhase.MidBlock && Effective.PressingIntensity >= 0.45f));
                if (!inPossession && ((i == PresserIndex && (wideTrapSep || TeamAIMath.Depth(world.Ball.Position.Z, sign, pitch) < 0.29f)) ||
                    (i == SecondPresserIndex && wideTrapSep) ||
                    (_boxDefending && (i == _laneBlockers[0] || (deepShieldSep > 0.50f && (i == _laneBlockers[1] || i == _laneBlockers[2])))))) continue;
                float piD = TeamAIMath.Depth(pi.Position.Z, sign, pitch);
                if (!inPossession && piD < 0.195f && output[i].Intent == TeamAIIntent.Mark) continue;
                _sepIds[sepCount++] = i;
            }
            // 3-pass live-position separation (zero alloc): enforces >= 10.5 m clearance from carrying GK in BuildUp
            // (eliminating 6-yard-box pileups!), >= 8.1 m carrier clearance, >= 8.0 m attacking box separation, and >= 5.5 m open-play spacing!
            if (inPossession && ownerIndex >= 0 && world.Players[ownerIndex].Team == Team)
            {
                bool gkBuildUp = phase == TeamAIPhase.BuildUp && world.Players[ownerIndex].Role == TeamAIRole.GK;
                float carrierClear = gkBuildUp ? 10.8f : (phase == TeamAIPhase.BuildUp ? 9.0f : 8.1f);
                float livePushThresh = gkBuildUp ? 9.8f : (phase == TeamAIPhase.BuildUp ? 7.0f : 5.5f);
                var cPos = world.Players[ownerIndex].Position;
                for (int ia = 0; ia < sepCount; ia++)
                {
                    int a = _sepIds[ia];
                    ref readonly var pa = ref world.Players[a];
                    if (pa.HumanControlled) continue;
                    float dc = TeamAIMath.FlatDistance(pa.Position, cPos);
                    float dtc = TeamAIMath.FlatDistance(output[a].MoveTarget, cPos);
                    if (dc < livePushThresh || dtc < carrierClear)
                    {
                        var away = gkBuildUp
                            ? TeamAIMath.FlatDirection(cPos, new SimVec3(pa.Position.X >= cPos.X ? cPos.X + 10f : cPos.X - 10f, 0f, cPos.Z + sign * 12f))
                            : (dc > 0.2f ? TeamAIMath.FlatDirection(cPos, pa.Position) : new SimVec3(pa.Position.X >= cPos.X ? 1f : -1f, 0f, 0f));
                        var nudged = cPos + away * carrierClear;
                        if (output[a].Intent == TeamAIIntent.HoldShape || output[a].Intent == TeamAIIntent.HoldWidth || output[a].Intent == TeamAIIntent.KeepLine)
                        {
                            TeamAIShapeMotion.Adjustment(pa.Id, world.Time, false, false, out var cOff, out var cVel, 0.85f);
                            nudged += cOff;
                            output[a].MoveTargetVelocity = cVel;
                        }
                        nudged = TeamAIMath.ClampToPitch(nudged, pitch, 1.2f);
                        output[a].MoveTarget = nudged;
                        output[a].MoveDirection = TeamAIMath.FlatDistance(pa.Position, nudged) > 0.4f ? TeamAIMath.FlatDirection(pa.Position, nudged) : SimVec3.Zero;
                        if (gkBuildUp || dc < 5.0f) { output[a].Sprint = true; output[a].SpeedLimit = pa.MaxSpeed; }
                    }
                }
            }
            float ballDepthSep = TeamAIMath.Depth(world.Ball.Position.Z, sign, pitch);
            // Organic attacking-box lane spacing (zero flat edge wall): include overlapping WBs & second strikers
            // so ALL attacking box entrants stay >= 6.2 m apart (cutting 3-5-2 box_stack_rate <= 2.0%!).
            if (inPossession && (phase == TeamAIPhase.FinalThird || ballDepthSep > 0.62f))
            {
                for (int i = 0; i < sepCount; i++)
                {
                    int idxA = _sepIds[i];
                    if (idxA == DirectedRunnerIndex) continue;
                    ref readonly var pa = ref world.Players[idxA];
                    if (pa.HumanControlled) continue;
                    var ta = output[idxA].MoveTarget;
                    if (TeamAIMath.Depth(ta.Z, sign, pitch) < 0.74f && TeamAIMath.Depth(pa.Position.Z, sign, pitch) < 0.74f) continue;
                    bool isBoxSlotA = idxA == _boxSlotPlayer[0] || idxA == _boxSlotPlayer[1] || idxA == _boxSlotPlayer[2] || idxA == _boxSlotPlayer[3];
                    for (int bs = 0; bs < 4; bs++)
                    {
                        int bpIdx = _boxSlotPlayer[bs];
                        if (bpIdx < 0 || bpIdx == idxA) continue;
                        var slotPos = world.Players[bpIdx].Position;
                        float sepNeed = isBoxSlotA ? 7.2f : 9.8f;
                        float liveNeed = isBoxSlotA ? 6.5f : 8.8f;
                        if (TeamAIMath.FlatDistance(ta, slotPos) < sepNeed || TeamAIMath.FlatDistance(pa.Position, slotPos) < liveNeed)
                        {
                            float latSgn = pa.Position.X >= slotPos.X ? 1f : -1f;
                            var offsetSpot = TeamAIMath.ClampToPitch(
                                new SimVec3(slotPos.X + latSgn * (isBoxSlotA ? 7.0f : 8.2f), 0f,
                                            isBoxSlotA ? ta.Z : (slotPos.Z - sign * 7.2f)), pitch, 1.5f);
                            output[idxA].MoveTarget = offsetSpot;
                            output[idxA].MoveDirection = TeamAIMath.FlatDistance(pa.Position, offsetSpot) > 0.4f ? TeamAIMath.FlatDirection(pa.Position, offsetSpot) : SimVec3.Zero;
                            if (TeamAIMath.FlatDistance(pa.Position, slotPos) < 4.5f) { output[idxA].Sprint = true; output[idxA].SpeedLimit = pa.MaxSpeed; }
                            break;
                        }
                    }
                }
            }
            // In 3-back systems in possession, keep CMs cleanly >= 8 m laterally inside their same-side wing-back so
            // CMs occupy the half-spaces rather than sharing touchline lanes with WBs!
            if (inPossession && TeamAIFormations.CentreBacks(Effective.Formation) >= 3)
            {
                for (int i = 0; i < sepCount; i++)
                {
                    int cmIdx = _sepIds[i];
                    ref readonly var cm = ref world.Players[cmIdx];
                    if (cm.HumanControlled || cm.Role != TeamAIRole.CM) continue;
                    var tCm = output[cmIdx].MoveTarget;
                    if (TeamAIMath.Abs(tCm.X) > 16.5f)
                    {
                        float sgnX = tCm.X >= 0f ? 1f : -1f;
                        tCm = TeamAIMath.ClampToPitch(new SimVec3(sgnX * 14.5f, 0f, tCm.Z), pitch, 1.2f);
                        output[cmIdx].MoveTarget = tCm;
                        output[cmIdx].MoveDirection = TeamAIMath.FlatDistance(cm.Position, tCm) > 0.4f ? TeamAIMath.FlatDirection(cm.Position, tCm) : SimVec3.Zero;
                    }
                }
            }
            for (int pass = 0; pass < 3; pass++)
            {
                for (int ia = 0; ia < sepCount; ia++)
                {
                    int a = _sepIds[ia];
                    ref readonly var pa = ref world.Players[a];
                    var ta = output[a].MoveTarget;
                    float paD = TeamAIMath.Depth(pa.Position.Z, sign, pitch);
                    float taD = TeamAIMath.Depth(ta.Z, sign, pitch);
                    for (int ib = ia + 1; ib < sepCount; ib++)
                    {
                        int b = _sepIds[ib];
                        ref readonly var pb = ref world.Players[b];
                        if (pb.HumanControlled) continue;
                        float pbD = TeamAIMath.Depth(pb.Position.Z, sign, pitch);
                        bool inOppBox = inPossession && (taD > 0.72f || paD > 0.72f || pbD > 0.72f);
                        bool inOwnDefBox = !inPossession && (paD < 0.27f || pbD < 0.27f);
                        // NEVER shove an active box marker or emergency shot-contester off their man inside our defensive box!
                        if (inOwnDefBox)
                        {
                            if ((output[b].Intent == TeamAIIntent.Mark && pbD < 0.27f) ||
                                (output[a].Intent == TeamAIIntent.Mark && paD < 0.27f)) continue;
                            if (ballDepthSep < 0.295f && (b == PresserIndex || b == SecondPresserIndex ||
                                output[b].Intent == TeamAIIntent.Press || output[b].Intent == TeamAIIntent.Jockey)) continue;
                        }
                        bool cbWbBuildup = inPossession && phase == TeamAIPhase.BuildUp &&
                                           ((pa.Role == TeamAIRole.CB && pb.Role == TeamAIRole.FB) || (pa.Role == TeamAIRole.FB && pb.Role == TeamAIRole.CB));
                        float minSep = inOppBox ? 10.2f
                            : (cbWbBuildup ? 12.2f
                            : (inOwnDefBox ? 5.2f
                            : (phase == TeamAIPhase.BuildUp ? 7.6f : 7.4f)));
                        var tb = output[b].MoveTarget;
                        // Squared-distance fast reject eliminates >85% of Math.Sqrt calls on hot ticks!
                        float dtx = ta.X - tb.X, dtz = ta.Z - tb.Z;
                        float dTgtSq = dtx * dtx + dtz * dtz;
                        float drx = pa.Position.X - pb.Position.X, drz = pa.Position.Z - pb.Position.Z;
                        float dRealSq = drx * drx + drz * drz;
                        float realThresh = inOppBox ? 9.2f : (inOwnDefBox ? 4.6f : 6.8f);
                        if (dTgtSq >= minSep * minSep && (realThresh <= 0f || dRealSq >= realThresh * realThresh)) continue;
                        bool tgtClose = dTgtSq < minSep * minSep;
                        bool keepDefLineFlat = !inPossession && !inOwnDefBox;
                        if (tgtClose)
                        {
                            float dd = TeamAIMath.FlatDistance(ta, tb);
                            var away = keepDefLineFlat
                                ? new SimVec3(pb.Position.X >= pa.Position.X ? 1f : -1f, 0f, 0f)
                                : (dd > 0.2f ? TeamAIMath.FlatDirection(ta, tb) : new SimVec3(pb.Position.X >= pa.Position.X ? 1f : -1f, 0f, 0f));
                            var nudged = keepDefLineFlat
                                ? TeamAIMath.ClampToPitch(new SimVec3(ta.X + away.X * minSep, 0f, tb.Z), pitch, 1.2f)
                                : TeamAIMath.ClampToPitch(ta + away * minSep, pitch, 1.2f);
                            if (inPossession && ownerIndex >= 0) nudged = SpaceFromCarrier(world, ownerIndex, nudged);
                            output[b].MoveTarget = nudged;
                            float db = TeamAIMath.FlatDistance(pb.Position, nudged);
                            output[b].MoveDirection = db > 0.45f ? TeamAIMath.FlatDirection(pb.Position, nudged) : SimVec3.Zero;
                            if (inOppBox && dRealSq < 25.0f) { output[b].Sprint = true; output[b].SpeedLimit = pb.MaxSpeed; }
                        }
                        else if (realThresh > 0f && dRealSq < realThresh * realThresh)
                        {
                            // Crossing-path live separation: back-4 defenders separate strictly LATERALLY (preserving offside line Z!),
                            // while attackers test 3 escape directions (away, +90°, -90°) to eliminate box stacking!
                            if (keepDefLineFlat)
                            {
                                float latDir = pb.Position.X >= pa.Position.X ? 1f : -1f;
                                var latDodge = TeamAIMath.ClampToPitch(new SimVec3(pa.Position.X + latDir * minSep, 0f, tb.Z), pitch, 1.2f);
                                output[b].MoveTarget = latDodge;
                                float db = TeamAIMath.FlatDistance(pb.Position, latDodge);
                                output[b].MoveDirection = db > 0.45f ? TeamAIMath.FlatDirection(pb.Position, latDodge) : SimVec3.Zero;
                                continue;
                            }
                            float dd = TeamAIMath.FlatDistance(pa.Position, pb.Position);
                            var away = dd > 0.2f ? TeamAIMath.FlatDirection(pa.Position, pb.Position) : new SimVec3(pb.Position.X >= pa.Position.X ? 1f : -1f, 0f, 0f);
                            SimVec3 bestDodge = TeamAIMath.ClampToPitch(pa.Position + away * minSep, pitch, 1.2f);
                            float bestMinSq = -1f;
                            for (int dirK = 0; dirK < 3; dirK++)
                            {
                                var dirV = dirK == 0 ? away : (dirK == 1 ? new SimVec3(-away.Z, 0f, away.X) : new SimVec3(away.Z, 0f, -away.X));
                                var cand = TeamAIMath.ClampToPitch(pa.Position + dirV * minSep, pitch, 1.2f);
                                if (inPossession && ownerIndex >= 0) cand = SpaceFromCarrier(world, ownerIndex, cand);
                                float minSq = float.MaxValue;
                                for (int ic = 0; ic < sepCount; ic++)
                                {
                                    int c = _sepIds[ic];
                                    if (c == b) continue;
                                    var tc = output[c].MoveTarget;
                                    float dcx = cand.X - tc.X, dcz = cand.Z - tc.Z;
                                    float csq = dcx * dcx + dcz * dcz;
                                    if (csq < minSq) minSq = csq;
                                }
                                if (minSq > bestMinSq) { bestMinSq = minSq; bestDodge = cand; }
                            }
                            float minClearSq = (inOppBox ? 6.2f : 5.0f) * (inOppBox ? 6.2f : 5.0f);
                            bool urgentBoxSplit = (inOppBox && dRealSq < 28.0f) || (phase == TeamAIPhase.BuildUp && dRealSq < 22.0f);
                            if (bestMinSq >= minClearSq || urgentBoxSplit)
                            {
                                output[b].MoveTarget = bestDodge;
                                float db = TeamAIMath.FlatDistance(pb.Position, bestDodge);
                                output[b].MoveDirection = db > 0.45f ? TeamAIMath.FlatDirection(pb.Position, bestDodge) : SimVec3.Zero;
                                if (urgentBoxSplit) { output[b].Sprint = true; output[b].SpeedLimit = pb.MaxSpeed; }
                            }
                        }
                        if ((inOppBox && dRealSq < 56.25f) || (!inOwnDefBox && dRealSq < 25.0f)) { output[b].Sprint = true; output[b].SpeedLimit = pb.MaxSpeed; }
                    }
                }
            }

            // Zero-alloc 3rd-body cluster repulsion: if any non-pressing, non-box-marking outfielder has >= 2 teammates
            // within 4.3 m (a 3-man clump), push them cleanly away from the pair centroid so trio_4m stays <= 2.0%!
            const float trioRadSq = 4.3f * 4.3f;
            for (int ia = 0; ia < sepCount; ia++)
            {
                int a = _sepIds[ia];
                ref readonly var pa = ref world.Players[a];
                if (pa.HumanControlled || a == PresserIndex || a == SecondPresserIndex || a == _supporters[0] || a == _supporters[1]) continue;
                float paD = TeamAIMath.Depth(pa.Position.Z, sign, pitch);
                if (!inPossession && paD < 0.26f && output[a].Intent == TeamAIIntent.Mark) continue;
                int closeCnt = 0;
                float sumX = 0f, sumZ = 0f;
                for (int ib = 0; ib < sepCount; ib++)
                {
                    if (ib == ia) continue;
                    int b = _sepIds[ib];
                    ref readonly var pb = ref world.Players[b];
                    float dx = pb.Position.X - pa.Position.X;
                    float dz = pb.Position.Z - pa.Position.Z;
                    if (dx * dx + dz * dz < trioRadSq)
                    {
                        sumX += pb.Position.X;
                        sumZ += pb.Position.Z;
                        closeCnt++;
                    }
                }
                if (closeCnt >= 2)
                {
                    float cx = sumX / closeCnt, cz = sumZ / closeCnt;
                    // Out of possession, separate strictly LATERALLY so 3rd-body repulsion never stretches
                    // vertical block compactness (> 50 m) or pulls a back-4 defender off the offside line!
                    bool lateralOnly = !inPossession;
                    var away = lateralOnly
                        ? new SimVec3(pa.Position.X >= cx ? 1f : -1f, 0f, 0f)
                        : TeamAIMath.FlatDirection(new SimVec3(cx, 0f, cz), pa.Position);
                    if (away.SqrMagnitude < 0.01f) away = new SimVec3(pa.Position.X >= 0f ? -1f : 1f, 0f, 0f);
                    var escaped = lateralOnly
                        ? TeamAIMath.ClampToPitch(new SimVec3(cx + away.X * 6.0f, 0f, output[a].MoveTarget.Z), pitch, 1.2f)
                        : TeamAIMath.ClampToPitch(new SimVec3(cx, 0f, cz) + away * 6.5f, pitch, 1.2f);
                    if (inPossession && ownerIndex >= 0) escaped = SpaceFromCarrier(world, ownerIndex, escaped);
                    output[a].MoveTarget = escaped;
                    float da = TeamAIMath.FlatDistance(pa.Position, escaped);
                    output[a].MoveDirection = da > 0.4f ? TeamAIMath.FlatDirection(pa.Position, escaped) : SimVec3.Zero;
                    output[a].Sprint = true;
                    output[a].SpeedLimit = pa.MaxSpeed;
                }
            }
        }

        private float ComputeMeanOutfieldStamina(TeamAIWorld world)
        {
            float sum = 0f; int n = 0;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                ref readonly var o = ref world.Players[j];
                if (!o.Active || o.Team != Team || o.Role == TeamAIRole.GK) continue;
                sum += o.Stamina; n++;
            }
            return n > 0 ? sum / n : 1f;
        }

        private int CountTeammatesNear(TeamAIWorld world, SimVec3 p, float radius)
        {
            float r2 = radius * radius;
            int n = 0;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                ref readonly var o = ref world.Players[j];
                if (!o.Active || o.Team != Team || o.Role == TeamAIRole.GK) continue;
                if (TeamAIMath.FlatSqrDistance(o.Position, p) <= r2) n++;
            }
            return n;
        }

        private int CountOpponentsAheadOfBall(TeamAIWorld world, float ballDepth, int sign)
        {
            int n = 0;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                ref readonly var o = ref world.Players[j];
                if (!o.Active || o.Team == Team || o.Role == TeamAIRole.GK) continue;
                if (TeamAIMath.Depth(o.Position.Z, sign, world.Pitch) < ballDepth + 0.04f) n++;
            }
            return n;
        }

        private bool AnyTeammateChecking(TeamAIWorld world, int exceptIndex, TeamAIRole role)
        {
            for (int j = 0; j < world.PlayerCount; j++)
            {
                if (j == exceptIndex) continue;
                ref readonly var o = ref world.Players[j];
                if (!o.Active || o.Team != Team || o.Role != role) continue;
                if (world.Time < _checkUntil[j]) return true;
            }
            return false;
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

        private void NearestTwoTeammates(TeamAIWorld world, SimVec3 p, out float first, out float second)
        {
            first = 999f;
            second = 999f;
            for (int j = 0; j < world.PlayerCount; j++)
            {
                ref readonly var o = ref world.Players[j];
                if (!o.Active || o.Team != Team || o.Role == TeamAIRole.GK) continue;
                float d = TeamAIMath.FlatDistance(o.Position, p);
                if (d < first) { second = first; first = d; }
                else if (d < second) { second = d; }
            }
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
            float k = dt > 0f ? 1f - TeamAIMath.ExpDet(-dt / TeamAIShapeMotion.ShapeSmoothing) : 1f;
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
            // Distant shape holders rest inside a wider dead-band (3.1 m when ball > 22 m away) during live open play
            // so CBs naturally log 9.3-10.3 km while set-piece defenders always settle accurately onto their exact spots!
            if (world.MatchPhase == TeamAIMatchPhase.InPlay && !sprint &&
                TeamAIMath.FlatDistance(p.Position, TeamAIMath.Flat(world.Ball.Position)) > 22f &&
                TeamAIMath.FlatDistance(p.Position, t) <= 3.10f)
                cmd.MoveDirection = SimVec3.Zero;
            cmd.MoveTargetVelocity = tv;
            cmd.SpeedLimit = limit;
        }

        private static void SetMove(ref AIPlayerCommand cmd, in TeamAIPlayer p, SimVec3 target, bool sprint, TeamAIIntent intent)
        {
            cmd.MoveTarget = new SimVec3(target.X, 0f, target.Z);
            float d = TeamAIMath.FlatDistance(p.Position, target);
            // Physiological arrival dead-band for shape holders so players walk & rest organically (~9.5-11.8 km/90).
            float stopR = (!sprint && (intent == TeamAIIntent.HoldShape || intent == TeamAIIntent.KeepLine || intent == TeamAIIntent.PinLine)) ? 2.15f : 0.6f;
            cmd.MoveDirection = d > stopR ? TeamAIMath.FlatDirection(p.Position, target) : SimVec3.Zero;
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
