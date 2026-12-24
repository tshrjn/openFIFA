using System;
using System.Collections.Generic;

namespace OpenFifa.Core
{
    /// <summary>Supplies the user's control intent once per sim tick (gamepad, touch, a test bot...).</summary>
    public interface IHumanInputSource
    {
        /// <summary>
        /// Called once per sim step before the step. <paramref name="ctx"/> is the control context for the controlled
        /// player; feed it to the gamepad/touch resolver and return its intent.
        /// </summary>
        ControlIntent Read(SinglePlayerMatchSession session, HumanSlot slot, in ControlContext ctx);
    }

    /// <summary>
    /// One user-controlled seat: a team, the player selector for that seat and its input (gamepad/touch resolver or a
    /// bot). Single player uses one slot; local co-op adds more (same or opposite teams).
    /// </summary>
    public sealed class HumanSlot
    {
        public readonly SimTeam Team;
        public readonly HumanPlayerSelector Selector;
        public IHumanInputSource Input;
        /// <summary>The control intent applied on the last step.</summary>
        public ControlIntent LastControlIntent;

        public HumanSlot(SimTeam team, HumanPlayerSelector selector, IHumanInputSource input = null)
        {
            Team = team;
            Selector = selector;
            Input = input;
        }

        public int ControlledId => Selector.ControlledId;
    }

    /// <summary>Optional receiver for commentary events (the coordinator can plug any consumer in).</summary>
    public interface ICommentaryEventSink
    {
        void OnCommentaryEvent(CommentaryEvent e);
    }

    /// <summary>Start options for <see cref="SinglePlayerMatchSession"/>.</summary>
    public sealed class SinglePlayerMatchOptions
    {
        public TeamAIDifficultyLevel Level = TeamAIDifficultyLevel.Professional;
        public SimTeam HumanTeam = SimTeam.Home;
        public ulong Seed = 1UL;
        /// <summary>Null = <see cref="MatchSetup.CreateDefault"/>(Seed). The session copies attributes before changing them.</summary>
        public MatchSetup Setup;
        public MatchSimConfig Config;
        /// <summary>Match weather. Sets the pitch condition (<see cref="PitchSurfaces.ForWeather"/>) unless <see cref="Surface"/> is set.</summary>
        public WeatherType Weather = WeatherType.Clear;
        /// <summary>Explicit pitch condition (e.g. Dry for a firm summer pitch); null = from <see cref="Weather"/>.</summary>
        public PitchSurface? Surface;
        public PitchSurface EffectiveSurface => Surface ?? PitchSurfaces.ForWeather(Weather);
        /// <summary>Null = fitted to the setup's kick-off shape.</summary>
        public TeamAITactics HomeTactics;
        public TeamAITactics AwayTactics;
        /// <summary>
        /// The AI side has a manager (<see cref="TeamAIManager.ForDifficulty"/>): mentality follows the score and the
        /// clock, and its style is carried out in proportion to the difficulty. False keeps its tactics exactly as given
        /// for the whole match.
        /// </summary>
        public bool AIManager = true;
        /// <summary>Spoken/HUD names and roster ids per sim id (0-21); optional.</summary>
        public string[] PlayerNames;
        public string[] PlayerIds;
        /// <summary>Spoken club names { home, away } for commentary "{team}" lines (optional).</summary>
        public string[] TeamNames;
        /// <summary>Camera yaw (radians) used to map the stick to the pitch.</summary>
        public float CameraYaw;
        /// <summary>Longest frame time the accumulator accepts (s); longer hitches are dropped to avoid a spiral.</summary>
        public float MaxFrameTime = 0.25f;
        /// <summary>Optional matchday plan from <see cref="RosterMatchBuilder.BuildMatchPlan"/> (populates setup, tactics, names, benches if unset).</summary>
        public RosterMatchPlan MatchPlan;
        /// <summary>Optional bench player names/ids for Home and Away (indexed 0..6).</summary>
        public string[] HomeBenchNames;
        public string[] HomeBenchIds;
        public string[] AwayBenchNames;
        public string[] AwayBenchIds;
        /// <summary>Records frames into <see cref="SinglePlayerMatchSession.ReplayBuffer"/> every sim step.</summary>
        public bool EnableReplayRecording = true;
    }

    /// <summary>Final (or current) result from the user's point of view.</summary>
    public struct SinglePlayerMatchResult
    {
        public TeamAIDifficultyLevel Level;
        public SimTeam HumanTeam;
        public int HomeScore;
        public int AwayScore;
        public int HomeShots;
        public int AwayShots;
        /// <summary>Home share of possession 0..1.</summary>
        public float HomePossession;
        public bool Finished;
        public MatchStatsTracker Stats;
        public TeamMatchStats HomeStats;
        public TeamMatchStats AwayStats;
        public int ManOfTheMatchPlayerId;
        public float ManOfTheMatchRating;

        public int HumanGoals => HumanTeam == SimTeam.Home ? HomeScore : AwayScore;
        public int AIGoals => HumanTeam == SimTeam.Home ? AwayScore : HomeScore;
        /// <summary>+1 user won, 0 draw, -1 AI won.</summary>
        public int Outcome => Math.Sign(HumanGoals - AIGoals);
    }

    /// <summary>
    /// One single-player match: the user controls one player of <see cref="SinglePlayerMatchOptions.HumanTeam"/>
    /// (selected by <see cref="HumanPlayerSelector"/>), the rest of that team runs on team AI at the level's teammate
    /// theta, and the other team runs on team AI at the opponent theta. Fixed-step accumulator, pause and result.
    /// Pure C#: the MonoBehaviour calls <see cref="Advance"/> every frame; tests call <see cref="StepOnce"/>.
    /// </summary>
    public sealed class SinglePlayerMatchSession
    {
        public readonly SinglePlayerMatchOptions Options;
        public readonly SinglePlayerDifficultyProfile Profile;
        public readonly MatchSim Sim;
        public readonly SimTeamAIAdapter AI;
        public readonly TeamAIDirector Director;
        /// <summary>User seats. Slot 0 is the primary user; co-op code may add more with <see cref="AddHumanSlot"/>.</summary>
        public readonly List<HumanSlot> HumanSlots = new List<HumanSlot>(2);
        public readonly SimAnimActionTracker Animation;
        public readonly SimCommentaryAdapter Commentary;
        public readonly MatchStatsTracker Stats;
        public readonly MatchReplayBuffer ReplayBuffer;

        public const float QuickTacticToastDuration = 3.0f;

        private readonly PlayerIntent[] _intents = new PlayerIntent[MatchSimState.PlayerCount];
        private readonly List<MatchEvent> _frameEvents = new List<MatchEvent>(64);
        private readonly List<MatchEvent> _pendingExternalEvents = new List<MatchEvent>(8);
        private readonly List<CommentaryEvent> _frameCommentary = new List<CommentaryEvent>(32);
        private double _accumulator;
        private ICommentaryEventSink _commentarySink;
        private CommentaryEngine _commentaryEngine;
        private readonly List<CommentaryCue> _frameCues = new List<CommentaryCue>(16);
        private string _quickTacticToast;

        public SinglePlayerMatchSession(SinglePlayerMatchOptions options)
        {
            Options = options ?? new SinglePlayerMatchOptions();
            if (Options.HumanTeam == SimTeam.None) throw new ArgumentException("HumanTeam must be Home or Away");
            var plan = Options.MatchPlan;
            var baseSetup = Options.Setup ?? plan?.Setup ?? MatchSetup.CreateDefault(Options.Seed);
            var homeTactics = Options.HomeTactics ?? plan?.HomeSheet?.Tactics;
            var awayTactics = Options.AwayTactics ?? plan?.AwaySheet?.Tactics;
            var playerNames = Options.PlayerNames ?? plan?.PlayerNames;
            var playerIds = Options.PlayerIds ?? plan?.PlayerIds;
            var teamNames = Options.TeamNames ?? plan?.TeamNames;
            if (Options.HomeBenchNames == null && plan != null) Options.HomeBenchNames = plan.HomeBenchNames;
            if (Options.HomeBenchIds == null && plan != null) Options.HomeBenchIds = plan.HomeBenchIds;
            if (Options.AwayBenchNames == null && plan != null) Options.AwayBenchNames = plan.AwayBenchNames;
            if (Options.AwayBenchIds == null && plan != null) Options.AwayBenchIds = plan.AwayBenchIds;

            Profile = SinglePlayerDifficulty.For(Options.Level);
            // Resolve explicit surface overrides or weather-driven continuous water-film + seeded wind ONCE inside
            // MatchSim, then build the TeamAIBallModel from Sim.Config.Ball so sim and AI share exact physics parity.
            var baseCfg = Options.Config ?? new MatchSimConfig();
            var cfg = Options.Surface.HasValue
                ? baseCfg.ForSurface(Options.Surface.Value)
                : baseCfg.ForSurface(PitchSurface.Normal);
            KickSolver.PrewarmLoftTables(cfg.Ball, cfg.Actions);
            var setup = PrepareSetup(baseSetup, Options.Seed, Options.HumanTeam, Profile);
            setup.Weather = Options.Weather;
            setup.ExplicitSurfaceOverride = Options.Surface.HasValue;

            Sim = new MatchSim(cfg, setup);
            AI = new SimTeamAIAdapter(Sim, homeTactics, awayTactics);
            // The ladder profile (thetas + opponent reaction bonus) goes to the team AI as one unit.
            Director = TeamAIDirector.ForSinglePlayer(Sim.Config.Pitch, AI.HomeTactics, AI.AwayTactics,
                SimTeamAIAdapter.TeamIndex(Options.HumanTeam), Profile.Ladder, setup.Seed);
            // AI ball timing must come from this match's resolved ball and kick config, never stale defaults.
            var ballModel = new TeamAIBallModel(Sim.Config.Ball, Sim.Config.Actions);
            Director.Brains[0].BallModel = ballModel;
            Director.Brains[1].BallModel = ballModel;
            AddHumanSlot(Options.HumanTeam);
            // The AI side has a manager on the touchline: it changes mentality with the score and the clock. The human's
            // AI team-mates keep the user's tactics.
            if (Options.AIManager)
                Director.Brains[SimTeamAIAdapter.TeamIndex(AITeam)].Manager.ForDifficulty(Profile.Ladder.OpponentTheta);
            Animation = new SimAnimActionTracker();
            Commentary = new SimCommentaryAdapter(Sim, playerNames, playerIds, teamNames);
            Stats = new MatchStatsTracker(playerNames, playerIds);
            ReplayBuffer = new MatchReplayBuffer();
            CameraYaw = Options.CameraYaw;
            SavePreviousSnapshot();
        }

        /// <summary>
        /// Changes live match weather deterministically across both <see cref="Sim"/> and both AI brains'
        /// <see cref="TeamAIBallModel"/> instances so sim physics and AI predictions stay in lockstep parity.
        /// </summary>
        public void SetWeather(WeatherType weather)
        {
            Options.Weather = weather;
            Sim.ApplyWeather(weather, preserveExplicitSurface: Options.Surface.HasValue);
            var ballModel = new TeamAIBallModel(Sim.Config.Ball, Sim.Config.Actions);
            Director.Brains[0].BallModel = ballModel;
            Director.Brains[1].BallModel = ballModel;
        }

        /// <summary>
        /// Copies the setup and applies the level's goalkeeper, AI outfield and AI finishing adjustments (1-99 clamped).
        /// The caller's setup is not modified.
        /// </summary>
        public static MatchSetup PrepareSetup(MatchSetup src, ulong seed, SimTeam humanTeam, in SinglePlayerDifficultyProfile profile)
        {
            var s = new MatchSetup
            {
                Seed = src.Seed != 0 ? src.Seed : seed,
                HomeFormation = (SimVec3[])src.HomeFormation.Clone(),
                AwayFormation = (SimVec3[])src.AwayFormation.Clone(),
                HomeBench = CloneBench(src.HomeBench),
                AwayBench = CloneBench(src.AwayBench),
                FirstKickOff = src.FirstKickOff,
                Weather = src.Weather,
                KickOffTakerSlot = src.KickOffTakerSlot,
            };
            for (int i = 0; i < MatchSetup.PlayersPerTeam; i++)
            {
                s.Home[i] = src.Home[i].Clone();
                s.Away[i] = src.Away[i].Clone();
            }
            var human = humanTeam == SimTeam.Home ? s.Home : s.Away;
            var ai = humanTeam == SimTeam.Home ? s.Away : s.Home;
            var humanBench = humanTeam == SimTeam.Home ? s.HomeBench : s.AwayBench;
            var aiBench = humanTeam == SimTeam.Home ? s.AwayBench : s.HomeBench;
            Keeper(ai[0], profile.OpponentKeeperReflexDelta);
            Keeper(human[0], profile.HumanKeeperReflexDelta);
            if (profile.OpponentOutfieldDelta != 0)
                for (int i = 0; i < MatchSetup.PlayersPerTeam; i++)
                    if (!ai[i].IsGoalkeeper) Outfield(ai[i], profile.OpponentOutfieldDelta);
            if (profile.OpponentFinishingDelta != 0)
                for (int i = 0; i < MatchSetup.PlayersPerTeam; i++)
                    if (!ai[i].IsGoalkeeper) Finishing(ai[i], profile.OpponentFinishingDelta);

            ApplyBenchDeltas(humanBench, 0, 0, profile.HumanKeeperReflexDelta);
            ApplyBenchDeltas(aiBench, profile.OpponentOutfieldDelta, profile.OpponentFinishingDelta, profile.OpponentKeeperReflexDelta);
            return s;
        }

        private static SimPlayerAttributes[] CloneBench(SimPlayerAttributes[] src)
        {
            if (src == null) return null;
            var dst = new SimPlayerAttributes[src.Length];
            for (int i = 0; i < src.Length; i++) dst[i] = src[i]?.Clone();
            return dst;
        }

        private static void ApplyBenchDeltas(SimPlayerAttributes[] bench, int outfieldDelta, int finishingDelta, int keeperDelta)
        {
            if (bench == null) return;
            for (int i = 0; i < bench.Length; i++)
            {
                var b = bench[i];
                if (b == null) continue;
                if (b.IsGoalkeeper)
                {
                    if (keeperDelta != 0) Keeper(b, keeperDelta);
                }
                else
                {
                    if (outfieldDelta != 0) Outfield(b, outfieldDelta);
                    if (finishingDelta != 0) Finishing(b, finishingDelta);
                }
            }
        }

        /// <summary>Shifts an outfield player's outfield ratings (not the keeper ones, height or foot) by delta.</summary>
        private static void Outfield(SimPlayerAttributes a, int d)
        {
            a.Pace = Clamp99(a.Pace + d); a.Acceleration = Clamp99(a.Acceleration + d); a.Agility = Clamp99(a.Agility + d);
            a.Balance = Clamp99(a.Balance + d); a.Stamina = Clamp99(a.Stamina + d); a.Strength = Clamp99(a.Strength + d);
            a.Reactions = Clamp99(a.Reactions + d); a.Dribbling = Clamp99(a.Dribbling + d);
            a.BallControl = Clamp99(a.BallControl + d); a.ShortPassing = Clamp99(a.ShortPassing + d);
            a.LongPassing = Clamp99(a.LongPassing + d); a.Crossing = Clamp99(a.Crossing + d); a.Vision = Clamp99(a.Vision + d);
            a.Finishing = Clamp99(a.Finishing + d); a.ShotPower = Clamp99(a.ShotPower + d); a.LongShots = Clamp99(a.LongShots + d);
            a.Curve = Clamp99(a.Curve + d); a.Heading = Clamp99(a.Heading + d); a.Composure = Clamp99(a.Composure + d);
            a.StandingTackle = Clamp99(a.StandingTackle + d); a.SlidingTackle = Clamp99(a.SlidingTackle + d);
            a.Aggression = Clamp99(a.Aggression + d);
        }

        /// <summary>Shifts the ratings that set shot accuracy (KickSolver: Finishing, LongShots, Composure) by delta.</summary>
        private static void Finishing(SimPlayerAttributes a, int d)
        {
            a.Finishing = Clamp99(a.Finishing + d);
            a.LongShots = Clamp99(a.LongShots + d);
            a.Composure = Clamp99(a.Composure + d);
        }

        private static void Keeper(SimPlayerAttributes gk, int delta)
        {
            gk.GkReflexes = Clamp99(gk.GkReflexes + delta);
            gk.GkDiving = Clamp99(gk.GkDiving + delta);
        }

        private static int Clamp99(int v) => v < 1 ? 1 : (v > 99 ? 99 : v);

        /// <summary>
        /// Adds a user seat on <paramref name="team"/>, starting on the free outfielder nearest the ball. Returns it.
        /// AI theta for that team stays as constructed (teammate theta for the primary team, opponent theta otherwise).
        /// </summary>
        public HumanSlot AddHumanSlot(SimTeam team, IHumanInputSource input = null)
        {
            int start = HumanPlayerSelector.InitialPlayer(Sim, team);
            for (int k = 0; k < HumanSlots.Count; k++)
                if (HumanSlots[k].ControlledId == start) start = NextFree(team, start);
            var slot = new HumanSlot(team, new HumanPlayerSelector(team, start), input);
            HumanSlots.Add(slot);
            return slot;
        }

        private int NextFree(SimTeam team, int taken)
        {
            int first = MatchSim.FirstId(team);
            for (int id = first + 1; id < first + MatchSetup.PlayersPerTeam; id++)
            {
                bool used = id == taken;
                for (int k = 0; k < HumanSlots.Count && !used; k++) used = HumanSlots[k].ControlledId == id;
                if (!used) return id;
            }
            return taken;
        }

        /// <summary>
        /// Bit i set: player i is user-controlled this tick. A slot without an input is left to the team AI
        /// (attract mode, or a disconnected pad), so its player is not masked.
        /// </summary>
        public long HumanMask
        {
            get
            {
                long m = 0;
                for (int k = 0; k < HumanSlots.Count; k++)
                    if (HumanSlots[k].ControlledId >= 0 && HumanSlots[k].Input != null) m |= 1L << HumanSlots[k].ControlledId;
                return m;
            }
        }

        /// <summary>Primary slot's selector (single-player convenience).</summary>
        public HumanPlayerSelector Selector => HumanSlots[0].Selector;
        public SimTeam HumanTeam => Options.HumanTeam;
        public SimTeam AITeam => MatchSim.Opponent(Options.HumanTeam);
        public int ControlledId => Selector.ControlledId;
        public bool Paused { get; private set; }
        public bool IsFinished => Sim.Phase == SimMatchPhase.FullTime;
        /// <summary>Camera yaw (radians) for stick mapping; the presentation updates it as the camera moves.</summary>
        public float CameraYaw { get; set; }
        /// <summary>Monotonic sim time (tick * dt).</summary>
        public float SimTime => Sim.Tick * Sim.Dt;
        /// <summary>Fraction of a tick left in the accumulator (0..1), for render interpolation.</summary>
        public float InterpolationAlpha => (float)(_accumulator / Sim.Dt);
        /// <summary>The control intent applied on the last step.</summary>
        public ControlIntent LastControlIntent => HumanSlots[0].LastControlIntent;
        /// <summary>Sim intents sent on the last step (index = player id).</summary>
        public IReadOnlyList<PlayerIntent> LastIntents => _intents;
        /// <summary>All sim events of the steps run by the last <see cref="Advance"/> (or the last <see cref="StepOnce"/>).</summary>
        public IReadOnlyList<MatchEvent> FrameEvents => _frameEvents;
        /// <summary>Commentary events produced in the same window.</summary>
        public IReadOnlyList<CommentaryEvent> FrameCommentary => _frameCommentary;
        /// <summary>Cues returned by an attached <see cref="CommentaryEngine"/> in the same window.</summary>
        public IReadOnlyList<CommentaryCue> FrameCues => _frameCues;

        /// <summary>Active HUD toast label for the latest quick tactic, or null once expired.</summary>
        public string QuickTacticToast => SimTime <= QuickTacticToastUntil ? _quickTacticToast : null;
        /// <summary>Most recent quick tactic toast string regardless of expiry.</summary>
        public string LastQuickTacticToast => _quickTacticToast;
        /// <summary>SimTime timestamp when <see cref="QuickTacticToast"/> expires.</summary>
        public float QuickTacticToastUntil { get; private set; } = -1f;
        public TacticCommand LastQuickTactic { get; private set; }
        public bool PendingQuickSubRequest { get; private set; }
        public float OffsideTrapUntil { get; private set; } = -1f;
        public bool OffsideTrapActive => SimTime <= OffsideTrapUntil;

        public void ClearQuickSubRequest() => PendingQuickSubRequest = false;

        public void Pause() => Paused = true;
        public void Resume() => Paused = false;
        public void TogglePause() => Paused = !Paused;

        /// <summary>Resumes play from <see cref="SimMatchPhase.HalfTime"/> when <see cref="MatchSimConfig.HoldAtHalfTime"/> is active.</summary>
        public bool ResumeSecondHalf() => Sim.ResumeSecondHalf();

        /// <summary>Updates the formation for team 0 (Home) or 1 (Away) mid-match without allocation.</summary>
        public void SetUserFormation(int team, TeamAIFormation formation) => AI.SetFormation(team, formation);

        /// <summary>Updates the formation for <paramref name="team"/> mid-match without allocation.</summary>
        public void SetUserFormation(SimTeam team, TeamAIFormation formation) =>
            SetUserFormation(SimTeamAIAdapter.TeamIndex(team), formation);

        /// <summary>Applies custom <see cref="TeamAITactics"/> to team 0 (Home) or 1 (Away) mid-match.</summary>
        public void SetUserTactics(int team, TeamAITactics tactics)
        {
            if (team != 0 && team != 1) throw new ArgumentOutOfRangeException(nameof(team));
            if (tactics == null) throw new ArgumentNullException(nameof(tactics));
            var target = Director.Brains[team].Tactics;
            bool formationChanged = target.Formation != tactics.Formation;
            target.CopyFrom(tactics);
            if (formationChanged) AI.SetFormation(team, tactics.Formation);
        }

        /// <summary>Applies custom <see cref="TeamAITactics"/> to <paramref name="team"/> mid-match.</summary>
        public void SetUserTactics(SimTeam team, TeamAITactics tactics) =>
            SetUserTactics(SimTeamAIAdapter.TeamIndex(team), tactics);

        /// <summary>
        /// Substitutes on-pitch slot (0..10) with bench index (0..6) on team 0 (Home) or 1 (Away).
        /// Updates sim attributes/stamina, refreshes AI ratings, and updates <see cref="Stats"/>.
        /// </summary>
        public bool SubstitutePlayer(int team, int slot, int benchIdx)
        {
            if (!Sim.TrySubstitute(team, slot, benchIdx)) return false;
            AI.RefreshRatings();

            int id = team * MatchSetup.PlayersPerTeam + slot;
            _aiKickUntil[id] = -1;

            var names = team == 0 ? Options.HomeBenchNames : Options.AwayBenchNames;
            var ids = team == 0 ? Options.HomeBenchIds : Options.AwayBenchIds;
            string inName = names != null && benchIdx >= 0 && benchIdx < names.Length ? names[benchIdx] : null;
            string inId = ids != null && benchIdx >= 0 && benchIdx < ids.Length ? ids[benchIdx] : null;
            Stats.NotifySubstitution(Sim, id, benchIdx, inName, inId);

            var events = Sim.Events;
            if (events.Count > 0)
            {
                var subEv = events[events.Count - 1];
                if (subEv.Type == MatchEventType.Substitution) _pendingExternalEvents.Add(subEv);
            }
            return true;
        }

        /// <summary>Substitutes on-pitch slot (0..10) with bench index (0..6) on <paramref name="team"/>.</summary>
        public bool SubstitutePlayer(SimTeam team, int slot, int benchIdx) =>
            SubstitutePlayer(SimTeamAIAdapter.TeamIndex(team), slot, benchIdx);

        /// <summary>Applies a D-pad quick tactic command to the human team's AI brain and updates the HUD toast.</summary>
        public void ApplyQuickTactic(TacticCommand cmd) => ApplyQuickTactic(cmd, HumanTeam);

        /// <summary>Applies a D-pad quick tactic command to <paramref name="team"/>'s AI brain and updates the HUD toast.</summary>
        public void ApplyQuickTactic(TacticCommand cmd, SimTeam team)
        {
            if (cmd == TacticCommand.None) return;
            int idx = SimTeamAIAdapter.TeamIndex(team);
            if (idx < 0 || idx > 1) return;
            var tactics = Director.Brains[idx].Tactics;
            float now = SimTime;
            LastQuickTactic = cmd;
            QuickTacticToastUntil = now + QuickTacticToastDuration;

            switch (cmd)
            {
                case TacticCommand.OffsideTrap:
                    tactics.Depth = TeamAIMath.Clamp01(Math.Max(tactics.Depth + 0.25f, 0.85f));
                    OffsideTrapUntil = now + 5.0f;
                    _quickTacticToast = "Offside Trap";
                    break;
                case TacticCommand.TeamPress:
                    tactics.PressingIntensity = TeamAIMath.Clamp01(Math.Max(tactics.PressingIntensity + 0.25f, 0.85f));
                    _quickTacticToast = "Team Press";
                    break;
                case TacticCommand.ExtraStriker:
                    tactics.ForwardRuns = TeamAIMath.Clamp01(Math.Max(tactics.ForwardRuns + 0.25f, 0.90f));
                    tactics.CounterAttack = TeamAIMath.Clamp01(Math.Max(tactics.CounterAttack, 0.70f));
                    _quickTacticToast = "Extra Striker";
                    break;
                case TacticCommand.GetInTheBox:
                    tactics.ForwardRuns = TeamAIMath.Clamp01(Math.Max(tactics.ForwardRuns + 0.20f, 0.80f));
                    tactics.Width = TeamAIMath.Clamp01(tactics.Width - 0.05f);
                    _quickTacticToast = "Get In The Box";
                    break;
                case TacticCommand.MentalityBalanced:
                    tactics.Mentality = TeamAIMentality.Balanced;
                    _quickTacticToast = "Balanced";
                    break;
                case TacticCommand.MentalityDefensive:
                    tactics.Mentality = TeamAIMentality.Defensive;
                    _quickTacticToast = "Defensive";
                    break;
                case TacticCommand.MentalityAttacking:
                    tactics.Mentality = TeamAIMentality.Attacking;
                    _quickTacticToast = "Attacking";
                    break;
                case TacticCommand.Substitution:
                    PendingQuickSubRequest = true;
                    _quickTacticToast = "Quick Sub";
                    break;
            }
        }

        /// <summary>Route converted commentary events to a sink (e.g. the coordinator's audio bridge).</summary>
        public void SetCommentarySink(ICommentaryEventSink sink) => _commentarySink = sink;

        /// <summary>Push commentary events straight into an engine; its cues land in <see cref="FrameCues"/>.</summary>
        public void AttachCommentaryEngine(CommentaryEngine engine) => _commentaryEngine = engine;

        /// <summary>Control context for the controlled player right now.</summary>
        public ControlContext CurrentContext(int slot = 0) =>
            HumanControlAdapter.BuildContext(Sim, HumanSlots[slot].Team, HumanSlots[slot].ControlledId);

        public SinglePlayerMatchResult Result
        {
            get
            {
                var s = Sim.State;
                int total = s.HomePossessionTicks + s.AwayPossessionTicks;
                return new SinglePlayerMatchResult
                {
                    Level = Profile.Level,
                    HumanTeam = HumanTeam,
                    HomeScore = s.HomeScore,
                    AwayScore = s.AwayScore,
                    HomeShots = s.HomeShots,
                    AwayShots = s.AwayShots,
                    HomePossession = total > 0 ? s.HomePossessionTicks / (float)total : 0.5f,
                    Finished = IsFinished,
                    Stats = Stats,
                    HomeStats = Stats.Home,
                    AwayStats = Stats.Away,
                    ManOfTheMatchPlayerId = Stats.ManOfTheMatchPlayerId,
                    ManOfTheMatchRating = Stats.ManOfTheMatchRating,
                };
            }
        }

        /// <summary>
        /// Advance by real frame time. Runs zero or more fixed sim steps; returns how many ran. A non-null
        /// <paramref name="input"/> replaces slot 0's input (single-player convenience).
        /// <paramref name="commentaryNow"/> is the commentary clock (monotonic real seconds); pass a negative value to use sim time.
        /// </summary>
        public int Advance(double frameSeconds, IHumanInputSource input, double commentaryNow = -1)
        {
            _frameEvents.Clear();
            _frameCommentary.Clear();
            _frameCues.Clear();
            FlushExternalEvents(commentaryNow);
            if (input != null) HumanSlots[0].Input = input;
            if (Paused || IsFinished) return 0;
            if (frameSeconds > Options.MaxFrameTime) frameSeconds = Options.MaxFrameTime;
            if (frameSeconds < 0) frameSeconds = 0;
            _accumulator += frameSeconds;
            int steps = 0;
            double dt = Sim.Dt;
            while (_accumulator + 1e-9 >= dt && !IsFinished)
            {
                _accumulator -= dt;
                StepInternal(commentaryNow);
                steps++;
            }
            // The engine's Tick/Push results are views it reuses on the next call: copy them (AddRange), never keep them.
            if (_commentaryEngine != null) _frameCues.AddRange(_commentaryEngine.Tick(commentaryNow >= 0 ? commentaryNow : SimTime));
            return steps;
        }

        /// <summary>Run exactly one sim step (ignores pause). Clears and refills the frame lists.</summary>
        public IReadOnlyList<MatchEvent> StepOnce(IHumanInputSource input)
        {
            _frameEvents.Clear();
            _frameCommentary.Clear();
            _frameCues.Clear();
            FlushExternalEvents(-1);
            if (input != null) HumanSlots[0].Input = input;
            if (!IsFinished) StepInternal(-1);
            return _frameEvents;
        }

        private void FlushExternalEvents(double commentaryNow)
        {
            if (_pendingExternalEvents.Count == 0) return;
            for (int i = 0; i < _pendingExternalEvents.Count; i++) _frameEvents.Add(_pendingExternalEvents[i]);
            PushCommentary(_pendingExternalEvents, commentaryNow);
            _pendingExternalEvents.Clear();
        }

        /// <summary>
        /// Steps the match up to <paramref name="tick"/> (or full time) without rendering, e.g. a capture skipping to its
        /// window. Commentary is fed on a clock that starts at <paramref name="commentaryStart"/> and advances with sim time,
        /// and the returned value is that clock after the last step: keep using it as the commentary clock, so the engine
        /// never sees time run backwards. (Stepping with <see cref="StepOnce"/> stamps commentary with sim time instead; a
        /// caller whose clock then resumes from an earlier real time leaves every cooldown and the current line "in the
        /// future", and the commentators go quiet until the clock catches up.)
        /// <paramref name="afterStep"/>, if set, runs after every step (e.g. recording the offside pass history).
        /// </summary>
        public double FastForward(int tick, double commentaryStart, Action<MatchSimState> afterStep = null)
        {
            double clock = commentaryStart;
            double dt = Sim.Dt;
            while (Sim.Tick < tick && !IsFinished)
            {
                _frameEvents.Clear();
                _frameCommentary.Clear();
                _frameCues.Clear();
                clock += dt;
                StepInternal(clock);
                afterStep?.Invoke(Sim.State);
            }
            if (_commentaryEngine != null) _frameCues.AddRange(_commentaryEngine.Tick(clock));
            return clock;
        }

        /// <summary>Diagnostics: AI shot decisions latched (one per decision tick), released to the sim, and dropped (window never opened or the AI changed its mind).</summary>
        public int AIShotsLatched, AIShotsReleased, AIShotsDropped;

        /// <summary>How long an AI kick or tackle decision waits for its window (s).</summary>
        public const float AIKickLatchSeconds = 0.6f;
        /// <summary>
        /// How long a shot decision waits (s). A carrier at pace has the ball up to a stride ahead, so the strike window
        /// can take longer than a pass's to open; dropping the shot after 0.6 s threw away about a third of them.
        /// </summary>
        public const float AIShotLatchSeconds = 1.0f;
        private readonly PlayerIntent[] _aiKick = new PlayerIntent[MatchSimState.PlayerCount];
        private readonly int[] _aiKickUntil = NewFilled(MatchSimState.PlayerCount, -1);

        private static int[] NewFilled(int n, int v)
        {
            var a = new int[n];
            for (int i = 0; i < n; i++) a[i] = v;
            return a;
        }

        private readonly ControlIntent[] _slotIntents = new ControlIntent[8];

        /// <summary>Player positions of the previous fixed-step snapshot (render interpolation: lerp(prev, current, alpha)).</summary>
        public readonly SimVec3[] PreviousPositions = new SimVec3[MatchSimState.PlayerCount];
        /// <summary>Player facings (radians) of the previous snapshot.</summary>
        public readonly float[] PreviousFacing = new float[MatchSimState.PlayerCount];
        /// <summary>Ball position of the previous snapshot.</summary>
        public SimVec3 PreviousBall { get; private set; }

        /// <summary>Copies current player and ball transforms into the previous-tick snapshot so interpolation alpha=0 renders exact current positions (e.g., after scenario/restart teleports).</summary>
        public void SnapInterpolationToCurrent() => SavePreviousSnapshot();

        private void SavePreviousSnapshot()
        {
            var st = Sim.State;
            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                PreviousPositions[i] = st.Players[i].Position;
                PreviousFacing[i] = st.Players[i].Facing;
            }
            PreviousBall = st.Ball.Position;
        }

        private void StepInternal(double commentaryNow)
        {
            SavePreviousSnapshot();
            long humanMask = HumanMask;
            AI.Fill(humanMask);
            bool decided = Director.Tick(AI.World, Sim.Dt);

            // Automated AI Manager substitutions at stoppages / dead-ball windows (Laws of the Game: up to 3 windows,
            // batching double/triple changes inside a single stoppage!).
            if (decided && Sim.State.Phase != SimMatchPhase.InPlay && Sim.State.Phase != SimMatchPhase.FullTime)
            {
                for (int t = 0; t < 2; t++)
                {
                    var mgr = Director.Brains[t].Manager;
                    if (!mgr.Enabled) continue;
                    for (int batch = 0; batch < 3 && Sim.CanSubstitute(t); batch++)
                    {
                        var bench = Sim.GetBenchPlayersReadOnly(t);
                        int usedMask = t == 0 ? Sim.State.HomeBenchUsedMask : Sim.State.AwayBenchUsedMask;
                        int subsUsed = Sim.SubsUsed(t);
                        if (!mgr.PlanSubstitution(AI.World, t, bench, usedMask, subsUsed, humanMask, out int outSlot, out int benchIdx))
                            break;
                        SubstitutePlayer(t, outSlot, benchIdx);
                        AI.Fill(humanMask);
                    }
                }
            }

            int n = HumanSlots.Count;
            for (int k = 0; k < n; k++)
            {
                var slot = HumanSlots[k];
                var ctx = HumanControlAdapter.BuildContext(Sim, slot.Team, slot.ControlledId);
                ControlIntent ci = slot.Input != null ? slot.Input.Read(this, slot, ctx) : default;
                // Play stopped: walk a seat player who wandered into the run-off back on (the team AI only repositions its own).
                if (slot.Input != null) SeatRestartGuard.Apply(Sim, slot.ControlledId, CameraYaw, ref ci);
                slot.LastControlIntent = ci;
                if (ci.Tactic != TacticCommand.None) ApplyQuickTactic(ci.Tactic, slot.Team);
                if (ci.TriggerRun)
                    AI.World.Directives[(int)slot.Team].RequestRun(-1, SimVec3.Zero, false, AI.World.Time + TeammateCallResolver.RunSeconds);
                if (ci.CallShort && slot.ControlledId >= 0)
                {
                    var cp = Sim.State.Players[slot.ControlledId].Position;
                    float sign = Sim.AttackSign(slot.Team);
                    float targetZ = SimMath.Clamp(cp.Z - sign * 6.5f, -Sim.Config.Pitch.HalfLength + 2f, Sim.Config.Pitch.HalfLength - 2f);
                    AI.World.Directives[(int)slot.Team].RequestRun(-1, new SimVec3(cp.X * 0.8f, 0f, targetZ), true, AI.World.Time + 2.0f);
                }
                if (ci.PassAndGo && ci.Action == ControlAction.Pass && slot.ControlledId >= 0)
                {
                    var cp = Sim.State.Players[slot.ControlledId].Position;
                    float sign = Sim.AttackSign(slot.Team);
                    float targetZ = SimMath.Clamp(cp.Z + sign * 16f, -Sim.Config.Pitch.HalfLength + 2f, Sim.Config.Pitch.HalfLength - 2f);
                    AI.World.Directives[(int)slot.Team].RequestRun(slot.ControlledId, new SimVec3(cp.X, 0f, targetZ), true, AI.World.Time + TeammateCallResolver.RunSeconds);
                }
                if (k < _slotIntents.Length) _slotIntents[k] = ci;
            }

            var state = Sim.State;
            for (int id = 0; id < MatchSimState.PlayerCount; id++)
            {
                if ((humanMask & (1L << id)) != 0)
                {
                    _intents[id] = PlayerIntent.Idle; // masked: AI commands are ignored for user-controlled players
                    _aiKickUntil[id] = -1;
                    continue;
                }
                var cmd = Director.Commands[id];
                AI.ApplyRecoveryRun(ref cmd, id); // a defender caught upfield sprints back whatever the phase's tempo
                var intent = SimTeamAIAdapter.ToIntent(cmd, state.Players[id], decided);
                // A latched shot is a commitment: a later decision tick that merely prefers to carry (decision noise flips
                // close calls) does not cancel it; only a new kick replaces it, and losing the ball ends it.
                bool shotCommitted = _aiKickUntil[id] >= state.Tick && PlayerIntent.IsShotAction(_aiKick[id].Action) &&
                                     state.Owner == id && !intent.IsKick;
                if (decided && !shotCommitted)
                {
                    if (_aiKickUntil[id] >= state.Tick && PlayerIntent.IsShotAction(_aiKick[id].Action) && !PlayerIntent.IsShotAction(intent.Action))
                        AIShotsDropped++;
                    _aiKickUntil[id] = -1;
                    if ((intent.IsKick || intent.Action == IntentAction.Tackle || intent.Action == IntentAction.SlideTackle) &&
                        !state.Players[id].IsFree)
                    {
                        // Already winding up or recovering: the kick in progress is the decision; re-latching it
                        // here left a stale latch behind the real shot (counted as dropped when it expired).
                        intent.Action = IntentAction.None;
                    }
                    else if (intent.IsKick || intent.Action == IntentAction.Tackle || intent.Action == IntentAction.SlideTackle)
                    {
                        // Latch the kick and release it when the strike window opens (see KickTiming).
                        if (PlayerIntent.IsShotAction(intent.Action)) AIShotsLatched++;
                        _aiKick[id] = intent;
                        float latch = PlayerIntent.IsShotAction(intent.Action) ? AIShotLatchSeconds : AIKickLatchSeconds;
                        _aiKickUntil[id] = state.Tick + Sim.Config.SecondsToTicks(latch);
                        intent.Action = IntentAction.None;
                    }
                }
                if (_aiKickUntil[id] >= state.Tick)
                {
                    var k = _aiKick[id];
                    bool open = k.IsKick
                        ? KickTiming.StrikeWindowOpen(Sim, id, KickTiming.WindupSeconds(Sim.Config.Actions, k.Action, k.Power))
                        : KickTiming.TackleWindowOpen(Sim, id, k.Action);
                    if (open)
                    {
                        if (PlayerIntent.IsShotAction(k.Action)) AIShotsReleased++;
                        intent.Action = k.Action;
                        intent.Power = k.Power;
                        intent.Aim = k.Aim;
                        intent.TargetPlayerId = k.TargetPlayerId;
                        _aiKickUntil[id] = -1;
                    }
                    else if (_aiKickUntil[id] == state.Tick && PlayerIntent.IsShotAction(k.Action))
                    {
                        AIShotsDropped++;
                    }
                    else
                    {
                        // Gather the ball first: run onto it at a controlled pace so the window opens.
                        SimVec3 to = (state.Ball.Position + state.Ball.Velocity.Flat * 0.15f - state.Players[id].Position).Flat;
                        float d = to.Magnitude;
                        if (d > 0.05f) intent.Move = to / d;
                        intent.Sprint = d > 2.5f;
                    }
                }
                _intents[id] = intent;
            }

            ApplyAIReceiverRun(humanMask);

            for (int k = 0; k < n; k++)
            {
                var slot = HumanSlots[k];
                int controlled = slot.ControlledId;
                if ((slot.LastControlIntent.Held & ControlHeld.TeammatePress) != 0) ApplyTeammatePress(slot.Team, humanMask);
                if ((slot.LastControlIntent.KeeperRush || (slot.LastControlIntent.Held & ControlHeld.KeeperRush) != 0) &&
                    Sim.State.Phase == SimMatchPhase.InPlay)
                {
                    ApplyKeeperRush(slot.Team, humanMask);
                }
                if (controlled >= 0 && slot.Input != null)
                {
                    _intents[controlled] = HumanControlAdapter.ToIntent(slot.LastControlIntent, CameraYaw, Sim, controlled,
                        slot.Selector.Teammates, Profile.PassAssist, Profile.ShotAssist, slot.Selector.Opponents);
                    HumanControlAdapter.ApplyReceiveAssist(Sim, controlled, ref _intents[controlled]);
                }
            }

            for (int id = 0; id < MatchSimState.PlayerCount; id++) SimTeamAIAdapter.SteerWindUpToBall(Sim, id, ref _intents[id]);

            var events = Sim.Step(_intents);

            for (int k = 0; k < n; k++)
            {
                var slot = HumanSlots[k];
                var ci = slot.LastControlIntent;
                if (ci.Action == ControlAction.SwitchPlayer && ci.DirectionalSwitch)
                    slot.Selector.SetFlickDirection(HumanControlAdapter.StickToPitch(ci.Aim, CameraYaw));
                long others = HumanMask & ~(slot.ControlledId >= 0 ? 1L << slot.ControlledId : 0L);
                slot.Selector.Update(Sim, events, ci, Profile.AutoSwitchOnReception, Profile.AutoSwitchDefenceDistance, others);
            }
            Animation.Update(Sim, events);
            Stats.Observe(Sim, events);
            if (Options.EnableReplayRecording) ReplayBuffer.Record(Sim, Animation, events);

            for (int i = 0; i < events.Count; i++) _frameEvents.Add(events[i]);
            PushCommentary(events, commentaryNow);
        }

        private void PushCommentary(IReadOnlyList<MatchEvent> events, double commentaryNow)
        {
            if (events == null || events.Count == 0) return;
            double now = commentaryNow >= 0 ? commentaryNow : SimTime;
            var ce = Commentary.Convert(events, now);
            for (int i = 0; i < ce.Count; i++)
            {
                _frameCommentary.Add(ce[i]);
                _commentarySink?.OnCommentaryEvent(ce[i]);
                if (_commentaryEngine != null) _frameCues.AddRange(_commentaryEngine.Push(ce[i]));
            }
        }

        /// <summary>
        /// The sim leads a pass to where the receiver will be if he keeps his run (solver flight time), but the team AI
        /// re-plans the receiver at 10 Hz and often pulls him back to shape. While a pass to an AI player is live, run
        /// him onto the ball's predicted path instead (the sim's own ball prediction), so passes are actually received.
        /// </summary>
        /// <summary>Maximum distance (m) an AI receiver is routed onto a live pass intercept (prevents magnetic warping onto stray kicks).</summary>
        public const float MaxAIReceiverLeadMetres = 7.0f;

        private void ApplyAIReceiverRun(long humanMask)
        {
            var s = Sim.State;
            int r = s.PassTarget;
            if (!s.PassLive || r < 0 || s.Owner >= 0 || s.Phase != SimMatchPhase.InPlay) return;
            if ((humanMask & (1L << r)) != 0 || !s.Players[r].IsFree) return;
            if (MatchSim.TeamOf(r) != s.PassTeam) return;
            SimVec3 meet = KickTiming.InterceptPoint(Sim, r, out float t);
            SimVec3 to = (meet - s.Players[r].Position).Flat;
            float d = to.Magnitude;
            if (d > MaxAIReceiverLeadMetres) return; // off-target pass well beyond receiver's natural reach: don't magnetically warp onto stray kicks
            if (d < 0.3f) { _intents[r].Move = SimVec3.Zero; return; }
            _intents[r].Move = to / d * SimMath.Clamp(d / 1.5f, 0.3f, 1f);
            _intents[r].Sprint = d > 4f && d / SimMath.Max(t, 0.1f) > 5f;
            AIReceiverRunTicks++;
        }

        /// <summary>Diagnostics: ticks in which an AI receiver was routed onto a live pass.</summary>
        public int AIReceiverRunTicks;

        /// <summary>Held teammate press: the nearest AI teammate to the ball sprints at it.</summary>
        private void ApplyTeammatePress(SimTeam team, long humanMask)
        {
            var s = Sim.State;
            if (s.Owner < 0 || MatchSim.TeamOf(s.Owner) == team) return;
            int first = MatchSim.FirstId(team);
            int best = -1;
            float bestD = float.MaxValue;
            for (int id = first + 1; id < first + MatchSetup.PlayersPerTeam; id++)
            {
                if ((humanMask & (1L << id)) != 0 || s.Players[id].SentOff) continue;
                float d = SimMath.FlatDistance(s.Players[id].Position, s.Ball.Position);
                if (d < bestD) { bestD = d; best = id; }
            }
            if (best < 0) return;
            SimVec3 to = (s.Ball.Position - s.Players[best].Position).Flat;
            if (to.SqrMagnitude < 1e-4f) return;
            _intents[best] = PlayerIntent.MoveOnly(to.Normalized, true);
            if (to.Magnitude < 1.6f) { _intents[best].Action = IntentAction.Jockey; }
        }

        /// <summary>Held GK rush: sends the user team's goalkeeper out toward the ball.</summary>
        private void ApplyKeeperRush(SimTeam team, long humanMask)
        {
            var s = Sim.State;
            int keeperId = MatchSim.KeeperId(team);
            if ((humanMask & (1L << keeperId)) != 0 || s.Players[keeperId].SentOff) return;
            if (s.Owner >= 0 && MatchSim.TeamOf(s.Owner) == team) return;
            SimVec3 to = (s.Ball.Position - s.Players[keeperId].Position).Flat;
            if (to.SqrMagnitude < 1e-4f) return;
            _intents[keeperId] = PlayerIntent.MoveOnly(to.Normalized, true);
        }

        /// <summary>
        /// Pure deterministic pre-match lineup &amp; formation applier (valid only at Tick == 0) so the Unity UI layer
        /// never mutates <see cref="MatchSimState"/> or <see cref="MatchSetup"/> fields directly.
        /// </summary>
        public bool ApplyPreMatchFormationAndLineup(int teamIdx, TeamAIFormation formation,
            SimPlayerAttributes[] starterAttributes, string[] starterNames, string[] starterIds,
            string[] benchNames, string[] benchIds)
        {
            if (Sim.Tick > 0 || (teamIdx != 0 && teamIdx != 1)) return false;
            var pitch = Sim.Config.Pitch;
            var targetArr = teamIdx == 0 ? Sim.Setup.Home : Sim.Setup.Away;
            var formSpots = teamIdx == 0 ? Sim.Setup.HomeFormation : Sim.Setup.AwayFormation;
            int first = teamIdx * MatchSetup.PlayersPerTeam;
            int sign = Sim.AttackSign(teamIdx == 0 ? SimTeam.Home : SimTeam.Away);

            for (int slot = 0; slot < MatchSetup.PlayersPerTeam; slot++)
            {
                var aiSlot = TeamAIFormations.GetSlot(formation, slot);
                var spot = RosterMatchBuilder.KickOffSpot(aiSlot, pitch, slot);
                formSpots[slot] = spot;
                Sim.State.Players[first + slot].Position = new SimVec3(spot.X * sign, 0f, spot.Z * sign);

                if (starterAttributes != null && slot < starterAttributes.Length && starterAttributes[slot] != null)
                {
                    var attr = starterAttributes[slot].Clone();
                    attr.IsGoalkeeper = slot == 0;
                    targetArr[slot] = attr;
                    int id = first + slot;
                    string name = starterNames != null && slot < starterNames.Length ? starterNames[slot] : null;
                    string pid = starterIds != null && slot < starterIds.Length ? starterIds[slot] : null;
                    if (Options.PlayerIds != null && id < Options.PlayerIds.Length && pid != null)
                        Options.PlayerIds[id] = pid;
                    if (name != null)
                        Stats.SetPlayerMetadata(id, name, pid);
                }
            }

            if (benchNames != null && benchNames.Length > 0)
            {
                if (teamIdx == 0) { Options.HomeBenchNames = benchNames; Options.HomeBenchIds = benchIds; }
                else { Options.AwayBenchNames = benchNames; Options.AwayBenchIds = benchIds; }
            }

            AI.SetFormation(teamIdx, formation);
            AI.RefreshRatings();
            return true;
        }
    }
}
