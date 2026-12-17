namespace OpenFifa.Core
{
    /// <summary>
    /// All mutable match state. <see cref="MatchSim.CaptureSnapshot"/> returns a deep copy and
    /// <see cref="MatchSim.RestoreSnapshot"/> puts one back, so replays and rewinds are exact.
    /// </summary>
    public sealed class MatchSimState
    {
        public const int PlayerCount = 22;

        public int Tick;
        public int Half = 1;

        /// <summary>Sim seconds elapsed in the current half.</summary>
        public float Clock;

        public SimMatchPhase Phase;

        /// <summary>Tick at which the current Stoppage / HalfTime ends, or the restart is auto-taken.</summary>
        public int PhaseEndTick;

        public RestartType PendingRestart;
        public SimTeam RestartTeam = SimTeam.None;
        public SimVec3 RestartSpot;
        public int RestartTakerId = -1;

        /// <summary>The restart type of the most recent kick (None for open play); used by offside.</summary>
        public RestartType LastKickRestart;

        public int HomeScore;
        public int AwayScore;

        public SimBall Ball;
        public SimPlayer[] Players = new SimPlayer[PlayerCount];
        public SimRng Rng;

        /// <summary>Player in possession (dribbling or holding), -1 if loose.</summary>
        public int Owner = -1;
        public bool KeeperHolding;
        /// <summary>Tick at which the goalkeeper took the ball into his hands (Law 12 hold limit).</summary>
        public int KeeperHoldStartTick;
        public int LastTouchPlayer = -1;
        public SimTeam LastTouchTeam = SimTeam.None;
        public SimTeam PossessionTeam = SimTeam.None;

        /// <summary>Active Law 12 advantage play-on window after a foul.</summary>
        public bool AdvantageActive;
        public SimTeam AdvantageTeam = SimTeam.None;
        public int AdvantageUntilTick;
        public SimVec3 AdvantageSpot;
        public int AdvantageOffender = -1;
        public int AdvantageVictim = -1;
        public int AdvantageCard;
        public bool AdvantageSlide;
        public bool AdvantageFromBehind;

        /// <summary>Deferred Law 12 caution queued when advantage was realised; issued cleanly at the next stoppage.</summary>
        public int DeferredCardOffender = -1;
        public int DeferredCardVictim = -1;
        public int DeferredCardSeverity;

        /// <summary>Bit i set: player i was in an offside position at the last kick by a teammate.</summary>
        public int OffsideMask;
        public SimVec3[] OffsidePositions = new SimVec3[PlayerCount];
        public float[] OffsideMargins = new float[PlayerCount];
        public int OffsidePasser = -1;
        /// <summary>World Z of the second-last defender and of the ball at that kick (for the offside lines overlay).</summary>
        public float OffsideDefenderLineZ;
        public float OffsideBallLineZ;

        public bool PassLive;
        public int PassFrom = -1;
        public int PassTarget = -1;
        public SimTeam PassTeam = SimTeam.None;
        public int AssistCandidate = -1;

        /// <summary>
        /// A shot is on its way. Stays true through keeper saves (parries) and deflections off opponents, so a parried
        /// ball that still goes in is the shooter's goal; any controlled touch or a teammate's deflection ends it.
        /// </summary>
        public bool ShotLive;
        public int Shooter = -1;
        /// <summary>Pitch position at the strike frame of the current live shot (used by GK reaction-time physics).</summary>
        public SimVec3 ShotOrigin;
        /// <summary>Timed-finishing grade &amp; kick style of the current live shot (used by GK deception &amp; parry-spill physics).</summary>
        public TimedFinishGrade ShotTimedFinish = TimedFinishGrade.None;
        public KickStyle ShotStyle = KickStyle.Default;

        /// <summary>
        /// Taker of a penalty whose outcome is still open (-1 none): set at the contact frame, cleared once the ball
        /// is dead, stops, is held, or is touched by anyone other than the defending keeper. The half cannot end
        /// while it is set (a penalty at the whistle is played out).
        /// </summary>
        public int PenaltyKicker = -1;
        public int PenaltyKickTick;

        /// <summary>
        /// The last kick was an indirect free kick or a throw-in and nobody else has touched the ball since:
        /// it cannot score directly (goal kick, or a corner if it went into the kicker's own goal).
        /// </summary>
        public bool IndirectRestartLive;

        public bool PenaltyInProgress => PenaltyKicker >= 0;

        /// <summary>Incremented on every kick; a keeper gets one save attempt per kick.</summary>
        public int KickSerial;
        public int LastKickTick = -1;
        public SimVec3 LastKickPosition;
        public int HomeSaveSerial = -1;
        public int AwaySaveSerial = -1;
        /// <summary>Single-resolution aerial duel latch keyed by <see cref="KickSerial"/>.</summary>
        public int AerialContestKickSerial = -1;
        public int AerialContestWinner = -1;

        public int HomeShots;
        public int AwayShots;
        public int HomePossessionTicks;
        public int AwayPossessionTicks;

        /// <summary>Stoppage / substitution / goal / card counters in the current half, used to compute <see cref="AddedTimeMinutes"/>.</summary>
        public int HalfStoppages;
        public int HalfGoalsAndCards;
        public int HalfDeadBallTicks;
        /// <summary>Live cumulative match ticks and active in-play ticks (used by live-measured MatchClock stamina scaling).</summary>
        public int TotalMatchTicks;
        public int InPlayMatchTicks;
        /// <summary>Added stoppage time for the current half (1..5 football minutes).</summary>
        public int AddedTimeMinutes = 1;
        /// <summary>Count of stalled-restart watchdog auto-takes fired in this match.</summary>
        public int RestartAutoTakeFires;

        public int HomeSubsUsed;
        public int AwaySubsUsed;
        public int HomeBenchUsedMask;
        public int AwayBenchUsedMask;
        /// <summary>Per active player slot (0..21): -1 = starter, 0..6 = bench index currently playing in this slot.</summary>
        public int[] SlotBenchIndex = NewMinusOneArray();

        private static int[] NewMinusOneArray()
        {
            var a = new int[PlayerCount];
            for (int i = 0; i < PlayerCount; i++) a[i] = -1;
            return a;
        }

        public MatchSimState Clone()
        {
            var c = (MatchSimState)MemberwiseClone();
            c.Players = (SimPlayer[])Players.Clone();
            c.OffsidePositions = (SimVec3[])OffsidePositions.Clone();
            c.OffsideMargins = (float[])OffsideMargins.Clone();
            c.SlotBenchIndex = (int[])SlotBenchIndex.Clone();
            c.Rng = Rng?.Clone();
            return c;
        }
    }
}
