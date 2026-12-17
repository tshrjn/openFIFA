using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace OpenFifa.Core
{
    /// <summary>
    /// Deterministic fixed-step 11v11 match simulation. Call <see cref="Step"/> once per tick with one
    /// <see cref="PlayerIntent"/> per player (index = player id; Home 0-10, Away 11-21, slot 0 = keeper).
    /// Same config + setup + seed + intents gives bit-identical state and events on the same runtime.
    /// The presentation layer reads <see cref="State"/> and the event list and never writes back.
    /// All transcendental math in <c>Core/Sim</c> routes through pure-float <see cref="SimMath"/> polynomials
    /// (<c>SinDeterministic</c>, <c>CosDeterministic</c>, <c>Atan2Deterministic</c>, <c>AcosDeterministic</c>,
    /// <c>ExpDeterministic</c>, <c>LnDeterministic</c>, <c>PowDeterministic</c>) alongside IEEE-754 <see cref="Math.Sqrt"/>
    /// (which is correctly rounded to 0.5 ULP across x64 and ARM64), eliminating platform libm drift. For multi-device
    /// cross-compiler (Mono vs IL2CPP FMA) netplay, periodic snapshots (<see cref="CaptureSnapshot"/>) provide hard resync.
    /// Possession ties are broken with the seeded RNG, never by player order.
    /// </summary>
    public sealed partial class MatchSim
    {
        private MatchSimConfig _cfg;
        private readonly MatchSetup _setup;
        private readonly SimPlayerAttributes[] _starterHome = new SimPlayerAttributes[MatchSetup.PlayersPerTeam];
        private readonly SimPlayerAttributes[] _starterAway = new SimPlayerAttributes[MatchSetup.PlayersPerTeam];
        private readonly SimPlayerAttributes[] _homeBench;
        private readonly SimPlayerAttributes[] _awayBench;
        private readonly SimPlayerAttributes[] _homeSubScratch = new SimPlayerAttributes[MatchSetup.PlayersPerTeam];
        private readonly SimPlayerAttributes[] _awaySubScratch = new SimPlayerAttributes[MatchSetup.PlayersPerTeam];
        private readonly List<MatchEvent> _events = new List<MatchEvent>(64);
        private readonly float[] _scratchCoords = new float[MatchSetup.PlayersPerTeam];
        private readonly int[] _scratchContacts = new int[MatchSimState.PlayerCount];
        private readonly BallSimConfig _normalBallSource;
        private float _targetWaterFilm;
        private bool _preserveExplicitSurface;
        private MatchSimState _s;

        public MatchSim(MatchSimConfig config, MatchSetup setup)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            _setup = setup ?? throw new ArgumentNullException(nameof(setup));
            _normalBallSource = config.Ball.Surface == PitchSurface.Normal ? config.Ball : (config.Ball.NormalSource ?? config.Ball);
            // Apply deterministic Weather wind & water-film directly in Core so headless/lockstep matches
            // reproduce identical weather physics without MonoBehaviour intervention (preserving explicit surface overrides).
            _preserveExplicitSurface = setup.ExplicitSurfaceOverride || config.Ball.Surface != PitchSurface.Normal;
            _cfg = setup.Weather != WeatherType.Clear
                ? config.ForWeather(setup.Weather, setup.Seed, preserveExplicitSurface: _preserveExplicitSurface)
                : config;
            if (setup.HasWindOverride)
            {
                var c = _cfg.CloneForMutation();
                c.Ball.WindVelocity = setup.WindVelocityOverride;
                c.Ball.WindGustAmplitude = setup.WindGustOverride;
                c.Ball.WindGustPhase = (float)((setup.Seed * 2654435761UL + 1013904223UL) & 0xFFFFUL) * (SimMath.TwoPi / 65536f);
                _cfg = c;
            }
            _targetWaterFilm = _cfg.Ball.WaterFilm;
            if (setup.Home.Length != MatchSetup.PlayersPerTeam || setup.Away.Length != MatchSetup.PlayersPerTeam)
                throw new ArgumentException("Each squad needs exactly 11 players.");

            for (int i = 0; i < MatchSetup.PlayersPerTeam; i++)
            {
                _starterHome[i] = setup.Home[i];
                _starterAway[i] = setup.Away[i];
                _homeSubScratch[i] = new SimPlayerAttributes();
                _awaySubScratch[i] = new SimPlayerAttributes();
            }
            _homeBench = CopyBench(setup.HomeBench);
            _awayBench = CopyBench(setup.AwayBench);
            // Pre-warm lofted and ground flight lookup tables before tick 1 so zero lazy heap allocations occur mid-match.
            KickSolver.PrewarmLoftTables(_cfg.Ball, _cfg.Actions);
            BallFlight.GroundPassTime(_cfg.Ball, 10f, 10f);

            _s = new MatchSimState { Rng = new SimRng(setup.Seed) };
            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                if (AttributesOf(i) == null) throw new ArgumentException($"Missing attributes for player {i}.");
                _s.Players[i] = new SimPlayer
                {
                    Id = i,
                    Team = TeamOf(i),
                    Stamina = 1f,
                    PendingTarget = -1,
                };
            }

            BeginKickOff(setup.FirstKickOff);
        }

        private static SimPlayerAttributes[] CopyBench(SimPlayerAttributes[] src)
        {
            if (src == null || src.Length == 0) return Array.Empty<SimPlayerAttributes>();
            int n = src.Length > MatchSetup.MaxBenchPlayers ? MatchSetup.MaxBenchPlayers : src.Length;
            var dst = new SimPlayerAttributes[n];
            for (int i = 0; i < n; i++) dst[i] = src[i]?.Clone();
            return dst;
        }

        public MatchSimConfig Config => _cfg;
        public MatchSetup Setup => _setup;

        /// <summary>
        /// Updates the live match weather. Before kick-off (<c>Tick == 0</c>) or when <paramref name="immediate"/> is true,
        /// applies the equilibrium surface water-film immediately; during active play (<c>Tick &gt; 0</c>), updates the
        /// target film so <see cref="Step"/> smoothly ramps <see cref="BallSimConfig.WaterFilm"/> over match time
        /// along the continuous C1 Hermite curve rather than snapping friction in one tick under a rolling ball.
        /// </summary>
        public void ApplyWeather(WeatherType weather, bool preserveExplicitSurface = false, bool immediate = false)
        {
            _setup.Weather = weather;
            _preserveExplicitSurface = preserveExplicitSurface;
            float targetFilm = MatchSimConfig.WaterFilmFor(weather);
            if (immediate || _s.Tick == 0 || preserveExplicitSurface)
            {
                _cfg = _cfg.ForWeather(weather, _setup.Seed, preserveExplicitSurface: preserveExplicitSurface);
                _targetWaterFilm = _cfg.Ball.WaterFilm;
            }
            else
            {
                _targetWaterFilm = targetFilm;
                var c = _cfg.CloneForMutation();
                MatchSimConfig.ApplyWeatherWind(c.Ball, weather, _setup.Seed, _cfg);
                _cfg = c;
            }
        }

        private void StepWaterFilm(float dt)
        {
            if (_preserveExplicitSurface) return;
            float cur = _cfg.Ball.WaterFilm;
            float diff = _targetWaterFilm - cur;
            if (SimMath.Abs(diff) <= 1e-4f) return;
            float rate = diff > 0f ? _cfg.WaterFilmWetRatePerSec : _cfg.WaterFilmDryRatePerSec;
            float step = SimMath.Min(SimMath.Abs(diff), rate * dt);
            float nextFilm = SimMath.Clamp01(cur + (diff > 0f ? step : -step));
            var c = _cfg.CloneForMutation();
            var wind = c.Ball.WindVelocity;
            float gustAmp = c.Ball.WindGustAmplitude;
            float gustPhase = c.Ball.WindGustPhase;
            c.Ball = _normalBallSource.WithWaterFilm(nextFilm);
            c.Ball.WindVelocity = wind;
            c.Ball.WindGustAmplitude = gustAmp;
            c.Ball.WindGustPhase = gustPhase;
            _cfg = c;
        }

        /// <summary>Live state. Treat as read-only outside the sim.</summary>
        public MatchSimState State => _s;

        /// <summary>Events emitted by the most recent <see cref="Step"/>.</summary>
        public IReadOnlyList<MatchEvent> Events => _events;

        public int Tick => _s.Tick;
        public SimMatchPhase Phase => _s.Phase;
        public float Dt => _cfg.Dt;
        public int AddedTimeMinutes => _s.AddedTimeMinutes;
        public float AddedTimeSeconds => _cfg.EnableStoppageTime ? _s.AddedTimeMinutes * (_cfg.HalfDurationSeconds / 45f) : 0f;

        public static SimTeam TeamOf(int id) => id < MatchSetup.PlayersPerTeam ? SimTeam.Home : SimTeam.Away;
        public static SimTeam Opponent(SimTeam t) => t == SimTeam.Home ? SimTeam.Away : (t == SimTeam.Away ? SimTeam.Home : SimTeam.None);
        public static int FirstId(SimTeam t) => t == SimTeam.Home ? 0 : MatchSetup.PlayersPerTeam;
        public static int KeeperId(SimTeam t) => FirstId(t);

        public SimPlayerAttributes AttributesOf(int id) =>
            id < MatchSetup.PlayersPerTeam ? _setup.Home[id] : _setup.Away[id - MatchSetup.PlayersPerTeam];

        /// <summary>Zero-allocation internal bench reference for AI substitution planning (do not mutate).</summary>
        internal SimPlayerAttributes[] GetBenchPlayersReadOnly(int team) =>
            team == 0 ? _homeBench : (team == 1 ? _awayBench : Array.Empty<SimPlayerAttributes>());

        public SimPlayerAttributes[] GetBenchPlayers(int team)
        {
            if (team != 0 && team != 1) return Array.Empty<SimPlayerAttributes>();
            var src = team == 0 ? _homeBench : _awayBench;
            if (src.Length == 0) return Array.Empty<SimPlayerAttributes>();
            var copy = new SimPlayerAttributes[src.Length];
            for (int i = 0; i < src.Length; i++) copy[i] = src[i]?.Clone();
            return copy;
        }

        public SimPlayerAttributes[] GetBenchPlayers(SimTeam team) =>
            GetBenchPlayers(team == SimTeam.Home ? 0 : (team == SimTeam.Away ? 1 : -1));

        public int SubsUsed(int team) => team == 0 ? _s.HomeSubsUsed : (team == 1 ? _s.AwaySubsUsed : 0);

        public int SubsUsed(SimTeam team) => SubsUsed(team == SimTeam.Home ? 0 : (team == SimTeam.Away ? 1 : -1));

        public bool IsBenchUsed(int team, int benchIndex)
        {
            if (team != 0 && team != 1) return false;
            var bench = team == 0 ? _homeBench : _awayBench;
            if (benchIndex < 0 || benchIndex >= bench.Length) return false;
            int mask = team == 0 ? _s.HomeBenchUsedMask : _s.AwayBenchUsedMask;
            return (mask & (1 << benchIndex)) != 0;
        }

        public bool CanSubstitute(int team)
        {
            if (team != 0 && team != 1) return false;
            if (_s.Phase == SimMatchPhase.FullTime) return false;
            if (SubsUsed(team) >= MatchSetup.MaxSubstitutions) return false;
            var bench = team == 0 ? _homeBench : _awayBench;
            int mask = team == 0 ? _s.HomeBenchUsedMask : _s.AwayBenchUsedMask;
            for (int i = 0; i < bench.Length; i++)
                if (bench[i] != null && (mask & (1 << i)) == 0) return true;
            return false;
        }

        public bool CanSubstitute(SimTeam team) =>
            CanSubstitute(team == SimTeam.Home ? 0 : (team == SimTeam.Away ? 1 : -1));

        /// <summary>+1 if the team attacks the +Z goal in the current half, -1 otherwise.</summary>
        public int AttackSign(SimTeam team)
        {
            int s = team == SimTeam.Home ? 1 : -1;
            return _s.Half == 1 ? s : -s;
        }

        /// <summary>Distance along the team's attacking direction (halfway = 0, opponents' goal line = +HalfLength).</summary>
        public float AttackCoord(SimTeam team, SimVec3 p) => p.Z * AttackSign(team);

        /// <summary>Advances the match by one tick.</summary>
        public IReadOnlyList<MatchEvent> Step(PlayerIntent[] intents)
        {
            _events.Clear();
            if (_s.Phase == SimMatchPhase.FullTime) return _events;

            _s.Tick++;
            if (_s.Phase == SimMatchPhase.HalfTime)
            {
                if (!_cfg.HoldAtHalfTime && _s.Tick >= _s.PhaseEndTick) StartSecondHalf();
                return _events;
            }

            _s.Clock += _cfg.Dt;
            StepWaterFilm(_cfg.Dt);
            if (_s.Phase == SimMatchPhase.Stoppage || _s.Phase == SimMatchPhase.AwaitingRestart)
                _s.HalfDeadBallTicks++;
            if (_s.Phase != SimMatchPhase.HalfTime && _s.Phase != SimMatchPhase.FullTime)
            {
                _s.TotalMatchTicks++;
                if (_s.Phase == SimMatchPhase.InPlay) _s.InPlayMatchTicks++;
            }
            if (_s.Phase == SimMatchPhase.Stoppage && _s.Tick >= _s.PhaseEndTick) SetupRestart();

            UpdatePlayers(intents);
            SeparatePlayers();
            if (_s.Phase == SimMatchPhase.AwaitingRestart) EnforceRestartPositions();
            ResolveContacts();
            if (_s.Phase == SimMatchPhase.InPlay) UpdateDribble();
            StepBall();
            if (_s.Phase == SimMatchPhase.InPlay)
            {
                UpdatePossession();
                UpdateAdvantage();
                CheckBallOutOfPlay();
            }

            if (_s.PossessionTeam == SimTeam.Home) _s.HomePossessionTicks++;
            else if (_s.PossessionTeam == SimTeam.Away) _s.AwayPossessionTicks++;

            CheckClock();
            return _events;
        }

        /// <summary>Deep copy of the full state (for replays, rewinds, rollback).</summary>
        public MatchSimState CaptureSnapshot() => _s.Clone();

        /// <summary>Restores a snapshot taken from a sim with the same config and setup.</summary>
        public void RestoreSnapshot(MatchSimState snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            _s = snapshot.Clone();
            for (int s = 0; s < MatchSetup.PlayersPerTeam; s++)
            {
                int hb = _s.SlotBenchIndex[s];
                if (hb >= 0 && hb < _homeBench.Length && _homeBench[hb] != null)
                {
                    var attr = _homeBench[hb].Clone();
                    attr.IsGoalkeeper = s == 0;
                    _setup.Home[s] = attr;
                }
                else
                {
                    _setup.Home[s] = _starterHome[s];
                }

                int ab = _s.SlotBenchIndex[s + MatchSetup.PlayersPerTeam];
                if (ab >= 0 && ab < _awayBench.Length && _awayBench[ab] != null)
                {
                    var attr = _awayBench[ab].Clone();
                    attr.IsGoalkeeper = s == 0;
                    _setup.Away[s] = attr;
                }
                else
                {
                    _setup.Away[s] = _starterAway[s];
                }
            }
            _events.Clear();
        }

        /// <summary>
        /// Ball state after <paramref name="seconds"/> of free flight (no players), for AI interception. Allocation-free.
        /// Ground-pass timing and speed helpers for the AI are in <see cref="BallFlight"/>.
        /// </summary>
        public SimBall PredictBall(float seconds)
        {
            int steps = (int)(seconds / _cfg.BallDt + 0.5f);
            float startTime = _s.Tick * _cfg.Dt;
            return BallIntegrator.Predict(_s.Ball, _cfg.Ball, _cfg.Pitch, _cfg.BallDt, steps, startTime);
        }

        /// <summary>64-bit FNV-1a hash over every field of the state, bit-exact for floats.</summary>
        public ulong ComputeStateHash()
        {
            var h = new StateHasher();
            h.Add(_s.Tick); h.Add(_s.Half); h.Add(_s.Clock); h.Add((int)_s.Phase); h.Add(_s.PhaseEndTick);
            h.Add((int)_s.PendingRestart); h.Add((int)_s.RestartTeam); h.Add(_s.RestartSpot); h.Add(_s.RestartTakerId);
            h.Add((int)_s.LastKickRestart); h.Add(_s.HomeScore); h.Add(_s.AwayScore);
            h.Add(_s.Ball.Position); h.Add(_s.Ball.Velocity); h.Add(_s.Ball.Spin); h.Add(_s.Ball.InNet); h.Add(_s.Ball.Grounded ? 1 : 0);
            h.Add(_s.Ball.KnuckleSeed); h.Add(_s.Ball.KnuckleOrigin);
            h.Add((int)_cfg.Ball.Surface); h.Add(_cfg.Ball.WaterFilm);
            h.Add(_cfg.Ball.WindVelocity); h.Add(_cfg.Ball.WindGustAmplitude); h.Add(_cfg.Ball.WindGustPhase);
            h.Add((long)_s.Rng.State); h.Add((long)_s.Rng.Increment);
            h.Add(_s.Owner); h.Add(_s.KeeperHolding ? 1 : 0); h.Add(_s.KeeperHoldStartTick);
            h.Add(_s.LastTouchPlayer); h.Add((int)_s.LastTouchTeam);
            h.Add((int)_s.PossessionTeam);
            h.Add(_s.AdvantageActive ? 1 : 0); h.Add((int)_s.AdvantageTeam); h.Add(_s.AdvantageUntilTick);
            h.Add(_s.AdvantageSpot); h.Add(_s.AdvantageOffender); h.Add(_s.AdvantageVictim);
            h.Add(_s.AdvantageCard); h.Add(_s.AdvantageSlide ? 1 : 0); h.Add(_s.AdvantageFromBehind ? 1 : 0);
            h.Add(_s.DeferredCardOffender); h.Add(_s.DeferredCardVictim); h.Add(_s.DeferredCardSeverity);
            h.Add(_s.OffsideMask); h.Add(_s.OffsidePasser); h.Add(_s.OffsideDefenderLineZ); h.Add(_s.OffsideBallLineZ);
            h.Add(_s.PassLive ? 1 : 0); h.Add(_s.PassFrom); h.Add(_s.PassTarget); h.Add((int)_s.PassTeam); h.Add(_s.AssistCandidate);
            h.Add(_s.ShotLive ? 1 : 0); h.Add(_s.Shooter); h.Add(_s.ShotOrigin); h.Add(_s.PenaltyKicker); h.Add(_s.PenaltyKickTick);
            h.Add(_s.IndirectRestartLive ? 1 : 0); h.Add(_s.KickSerial); h.Add(_s.HomeSaveSerial); h.Add(_s.AwaySaveSerial);
            h.Add(_s.LastKickTick); h.Add(_s.LastKickPosition);
            h.Add(_s.AerialContestKickSerial); h.Add(_s.AerialContestWinner);
            h.Add(_s.HomeShots); h.Add(_s.AwayShots); h.Add(_s.HomePossessionTicks); h.Add(_s.AwayPossessionTicks);
            h.Add(_s.HalfStoppages); h.Add(_s.HalfGoalsAndCards); h.Add(_s.HalfDeadBallTicks); h.Add(_s.AddedTimeMinutes);
            h.Add(_s.HomeSubsUsed); h.Add(_s.AwaySubsUsed); h.Add(_s.HomeBenchUsedMask); h.Add(_s.AwayBenchUsedMask);
            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                ref SimPlayer p = ref _s.Players[i];
                h.Add(p.Position); h.Add(p.Velocity); h.Add(p.Facing); h.Add(p.Stamina); h.Add((int)p.ActionState);
                h.Add((int)p.PendingAction); h.Add(p.PendingPower); h.Add(p.PendingAim); h.Add(p.PendingTarget); h.Add((int)p.PendingStyle);
                h.Add(p.ContactTick); h.Add(p.StateEndTick); h.Add(p.ControlBlockedUntilTick); h.Add(p.NextTouchTick);
                h.Add(p.LastTouchTick); h.Add(p.LastTouchYaw); h.Add(p.Jockeying ? 1 : 0); h.Add(p.Shielding ? 1 : 0); h.Add(p.Sprinting ? 1 : 0);
                h.Add(p.YellowCards); h.Add(p.SentOff ? 1 : 0);
                h.Add((int)p.Skill); h.Add(p.SkillStartTick); h.Add(p.SkillEntryYaw); h.Add(p.SkillExitYaw); h.Add(p.SkillEntryFacing);
                h.Add(p.SkillEntrySpeed); h.Add(p.SkillBallFrom); h.Add(p.SkillQuality); h.Add(p.WrongFootedUntilTick); h.Add(p.OffBalanceUntilTick);
                h.Add(p.KnockImmuneUntilTick); h.Add(p.NextSkillTick);
                h.Add(_s.OffsidePositions[i]); h.Add(_s.OffsideMargins[i]); h.Add(_s.SlotBenchIndex[i]);
            }

            return h.Value;
        }

        private void Emit(MatchEventType type, int player, int other, SimTeam team, SimVec3 pos,
            float speed = 0f, float value = 0f, int detail = 0, IntentAction action = IntentAction.None,
            KickStyle style = KickStyle.Default, float defenderLineZ = 0f, float ballLineZ = 0f)
        {
            _events.Add(new MatchEvent
            {
                Type = type,
                Tick = _s.Tick,
                Time = _s.Clock,
                Half = _s.Half,
                PlayerId = player,
                OtherPlayerId = other,
                Team = team,
                Position = pos,
                Speed = speed,
                Value = value,
                Detail = detail,
                Action = action,
                Style = style,
                DefenderLineZ = defenderLineZ,
                BallLineZ = ballLineZ,
            });
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct FloatBits
        {
            [FieldOffset(0)] public float F;
            [FieldOffset(0)] public int I;
        }

        private struct StateHasher
        {
            private ulong _h;
            private bool _init;

            public ulong Value => _init ? _h : 14695981039346656037UL;

            public void Add(long v)
            {
                if (!_init) { _h = 14695981039346656037UL; _init = true; }
                for (int i = 0; i < 8; i++)
                {
                    _h ^= (ulong)((v >> (i * 8)) & 0xFF);
                    _h = unchecked(_h * 1099511628211UL);
                }
            }

            public void Add(int v) => Add((long)v);
            public void Add(float f) => Add(new FloatBits { F = f }.I);
            public void Add(SimVec3 v) { Add(v.X); Add(v.Y); Add(v.Z); }
        }
    }
}
