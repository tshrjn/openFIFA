using System;
using System.Collections.Generic;

namespace OpenFifa.Core
{
    /// <summary>Per-team live and full-time match statistics tracked by <see cref="MatchStatsTracker"/>.</summary>
    public struct TeamMatchStats
    {
        public int Goals;
        public int Shots;
        public int ShotsOnTarget;
        public float ExpectedGoals;
        public int PossessionTicks;
        public float PossessionPercent;
        public int Passes;
        public int PassesCompleted;
        public int TacklesAttempted;
        public int TacklesWon;
        public int Interceptions;
        public int Saves;
        public int Corners;
        public int Fouls;
        public int Offsides;
        public int YellowCards;
        public int RedCards;
        public int SkillMovesCompleted;
        public int BigChances;

        public float PassAccuracyPercent => Passes > 0 ? (PassesCompleted * 100f) / Passes : 0f;
        public float PossessionFraction => PossessionPercent * 0.01f;
    }

    /// <summary>One goal entry on the match timeline.</summary>
    public struct MatchGoalRecord
    {
        public SimTeam Team;
        public int ScorerId;
        public int AssistId;
        public int Minute;
        public int AddedMinute;
        public bool IsOwnGoal;
        public float XG;
        public float ShotSpeed;
        public int Half;
        public int Tick;

        public float ExpectedGoals => XG;
    }

    /// <summary>One yellow or red card entry on the match timeline.</summary>
    public struct MatchCardRecord
    {
        public SimTeam Team;
        public int PlayerId;
        public int Minute;
        public int AddedMinute;
        public bool IsRed;
        public int Half;
        public int Tick;
    }

    /// <summary>Per-player match statistics and dynamic EA FC match rating (4.0..10.0).</summary>
    public struct PlayerMatchStats
    {
        public int SlotId;
        public string RosterId;
        public string PlayerName;
        public SimTeam Team;
        public bool IsGoalkeeper;
        public bool IsSubbedOff;
        public bool IsSubbedOn;
        public int SubbedMinute;
        public int BenchIndex;
        public int TicksPlayed;
        public int Goals;
        public int OwnGoals;
        public int Assists;
        public int Shots;
        public int ShotsOnTarget;
        public float ExpectedGoals;
        public int PassesAttempted;
        public int PassesCompleted;
        public int TacklesAttempted;
        public int TacklesWon;
        public int Interceptions;
        public int Saves;
        public int Fouls;
        public int YellowCards;
        public int RedCards;
        public int SkillMovesCompleted;
        public float Rating;

        public float PassAccuracyPercent => PassesAttempted > 0 ? (PassesCompleted * 100f) / PassesAttempted : 0f;
    }

    /// <summary>
    /// Comprehensive live match statistics, timelines, per-player EA FC ratings (4.0..10.0), Man of the Match,
    /// and 12x8 normalized tactical heatmaps. Allocation-free per tick in <see cref="Observe"/>.
    /// </summary>
    public sealed class MatchStatsTracker
    {
        public const int HeatmapCols = 12;
        public const int HeatmapRows = 8;
        public const int HeatmapSize = HeatmapCols * HeatmapRows;
        public const float BigChanceXG = 0.30f;
        public const float MinRating = 4.0f;
        public const float BaseRating = 6.0f;
        public const float MaxRating = 10.0f;

        private readonly TeamMatchStats[] _teams = new TeamMatchStats[2];
        private readonly PlayerMatchStats[] _players = new PlayerMatchStats[MatchSimState.PlayerCount];
        private readonly List<PlayerMatchStats> _substitutedOff = new List<PlayerMatchStats>(16);
        private readonly List<MatchGoalRecord> _goalTimeline = new List<MatchGoalRecord>(64);
        private readonly List<MatchCardRecord> _cardTimeline = new List<MatchCardRecord>(64);

        private readonly float[][] _heatmapRaw = { new float[HeatmapSize], new float[HeatmapSize] };
        private readonly float[][] _heatmapNorm = { new float[HeatmapSize], new float[HeatmapSize] };
        private readonly bool[] _heatmapDirty = new bool[2];

        private readonly bool[] _shotPending = new bool[2];
        private readonly float[] _lastShotXG = new float[2];
        private readonly float[] _lastShotSpeed = new float[2];
        private readonly int[] _lastShooterId = { -1, -1 };
        private readonly bool[] _skillPending = new bool[MatchSimState.PlayerCount];

        private readonly int[] _lastSubTick = new int[MatchSimState.PlayerCount];
        private readonly int[] _lastSubBenchIdx = new int[MatchSimState.PlayerCount];

        private bool _ratingsDirty = true;
        private bool _matchFinished;
        private int _motmPlayerId;
        private float _motmRating = BaseRating;
        private PlayerMatchStats _motmStats;

        public MatchStatsTracker(string[] playerNames = null, string[] playerIds = null)
        {
            Reset(playerNames, playerIds);
        }

        public TeamMatchStats Home => _teams[0];
        public TeamMatchStats Away => _teams[1];
        public TeamMatchStats this[SimTeam team] => _teams[team == SimTeam.Away ? 1 : 0];

        public List<MatchGoalRecord> GoalTimeline => _goalTimeline;
        public List<MatchCardRecord> CardTimeline => _cardTimeline;
        public IReadOnlyList<PlayerMatchStats> SubstitutedPlayers => _substitutedOff;

        public int ManOfTheMatchPlayerId
        {
            get
            {
                if (_ratingsDirty) RefreshRatings();
                return _motmPlayerId;
            }
        }

        public float ManOfTheMatchRating
        {
            get
            {
                if (_ratingsDirty) RefreshRatings();
                return _motmRating;
            }
        }

        public PlayerMatchStats ManOfTheMatchStats
        {
            get
            {
                if (_ratingsDirty) RefreshRatings();
                return _motmStats;
            }
        }

        public float[] HomeHeatmap => GetHeatmap(SimTeam.Home);
        public float[] AwayHeatmap => GetHeatmap(SimTeam.Away);

        public void Reset(string[] playerNames = null, string[] playerIds = null)
        {
            _teams[0] = new TeamMatchStats { PossessionPercent = 50f };
            _teams[1] = new TeamMatchStats { PossessionPercent = 50f };
            _substitutedOff.Clear();
            _goalTimeline.Clear();
            _cardTimeline.Clear();

            for (int t = 0; t < 2; t++)
            {
                Array.Clear(_heatmapRaw[t], 0, HeatmapSize);
                Array.Clear(_heatmapNorm[t], 0, HeatmapSize);
                _heatmapDirty[t] = false;
                _shotPending[t] = false;
                _lastShotXG[t] = 0f;
                _lastShotSpeed[t] = 0f;
                _lastShooterId[t] = -1;
            }

            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                _skillPending[i] = false;
                _lastSubTick[i] = -1;
                _lastSubBenchIdx[i] = -1;
                _players[i] = new PlayerMatchStats
                {
                    SlotId = i,
                    Team = MatchSim.TeamOf(i),
                    IsGoalkeeper = i == 0 || i == MatchSetup.PlayersPerTeam,
                    BenchIndex = -1,
                    PlayerName = playerNames != null && i < playerNames.Length ? playerNames[i] : null,
                    RosterId = playerIds != null && i < playerIds.Length ? playerIds[i] : null,
                    Rating = BaseRating,
                };
            }

            _matchFinished = false;
            _motmPlayerId = 0;
            _motmRating = BaseRating;
            _motmStats = _players[0];
            _ratingsDirty = true;
        }

        public void SetPlayerMetadata(int simPlayerId, string name, string rosterId)
        {
            if (simPlayerId < 0 || simPlayerId >= MatchSimState.PlayerCount) return;
            _players[simPlayerId].PlayerName = name;
            _players[simPlayerId].RosterId = rosterId;
            _ratingsDirty = true;
        }

        public PlayerMatchStats GetPlayerStats(int simPlayerId)
        {
            if (simPlayerId < 0 || simPlayerId >= MatchSimState.PlayerCount)
                throw new ArgumentOutOfRangeException(nameof(simPlayerId));
            if (_ratingsDirty) RefreshRatings();
            return _players[simPlayerId];
        }

        /// <summary>Copies all 22 current slot players plus any substituted-off players into <paramref name="destination"/>.</summary>
        public void CopyAllParticipants(List<PlayerMatchStats> destination)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            if (_ratingsDirty) RefreshRatings();
            destination.Clear();
            for (int i = 0; i < MatchSimState.PlayerCount; i++)
                destination.Add(_players[i]);
            for (int i = 0; i < _substitutedOff.Count; i++)
                destination.Add(_substitutedOff[i]);
        }

        /// <summary>Returns the pre-allocated 12x8 normalized (0..1) heatmap array for <paramref name="team"/>.</summary>
        public float[] GetHeatmap(SimTeam team)
        {
            int t = team == SimTeam.Away ? 1 : 0;
            if (_heatmapDirty[t]) NormalizeHeatmap(t);
            return _heatmapNorm[t];
        }

        /// <summary>Copies the 12x8 normalized heatmap for <paramref name="team"/> into <paramref name="destination"/>.</summary>
        public void CopyHeatmap(SimTeam team, float[] destination)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            if (destination.Length < HeatmapSize) throw new ArgumentException("Need at least " + HeatmapSize + " elements", nameof(destination));
            var src = GetHeatmap(team);
            Array.Copy(src, 0, destination, 0, HeatmapSize);
        }

        public float GetHeatmapCell(SimTeam team, int col, int row)
        {
            if (col < 0 || col >= HeatmapCols || row < 0 || row >= HeatmapRows) return 0f;
            var map = GetHeatmap(team);
            return map[row * HeatmapCols + col];
        }

        /// <summary>
        /// Updates stats, timelines, heatmaps and skill/shot tracking for one sim step. Zero heap allocation.
        /// </summary>
        public void Observe(MatchSim sim, IReadOnlyList<MatchEvent> events)
        {
            if (sim == null) return;
            var s = sim.State;
            var cfg = sim.Config;
            float halfDur = cfg.HalfDurationSeconds;

            if (events != null)
            {
                for (int i = 0; i < events.Count; i++)
                {
                    ProcessEvent(sim, events[i], halfDur);
                }
            }

            // Abandonment check: if a player's skill move was cancelled into Recovery or Grounded without DribbleTouch, clear pending.
            for (int id = 0; id < MatchSimState.PlayerCount; id++)
            {
                if (_skillPending[id])
                {
                    var st = s.Players[id].ActionState;
                    if (st == SimPlayerActionState.Recovery || st == SimPlayerActionState.Grounded)
                        _skillPending[id] = false;
                }
            }

            if (s.Phase == SimMatchPhase.FullTime && !_matchFinished)
            {
                _matchFinished = true;
                _ratingsDirty = true;
            }

            if (s.Phase != SimMatchPhase.InPlay) return;

            if (s.PossessionTeam == SimTeam.Home) _teams[0].PossessionTicks++;
            else if (s.PossessionTeam == SimTeam.Away) _teams[1].PossessionTicks++;

            int totalPoss = _teams[0].PossessionTicks + _teams[1].PossessionTicks;
            if (totalPoss > 0)
            {
                _teams[0].PossessionPercent = _teams[0].PossessionTicks * 100f / totalPoss;
                _teams[1].PossessionPercent = 100f - _teams[0].PossessionPercent;
            }
            else
            {
                _teams[0].PossessionPercent = 50f;
                _teams[1].PossessionPercent = 50f;
            }

            var pitch = cfg.Pitch;
            int homeSign = sim.AttackSign(SimTeam.Home);
            int awaySign = -homeSign;

            for (int id = 0; id < MatchSimState.PlayerCount; id++)
            {
                ref readonly var p = ref s.Players[id];
                if (p.SentOff) continue;
                _players[id].TicksPlayed++;
                int teamIdx = id < MatchSetup.PlayersPerTeam ? 0 : 1;
                int sign = teamIdx == 0 ? homeSign : awaySign;
                AddHeatmapSample(teamIdx, p.Position, sign, pitch, 1f);
            }

            if (s.PossessionTeam == SimTeam.Home)
                AddHeatmapSample(0, s.Ball.Position, homeSign, pitch, 2f);
            else if (s.PossessionTeam == SimTeam.Away)
                AddHeatmapSample(1, s.Ball.Position, awaySign, pitch, 2f);
            else if (s.LastTouchTeam == SimTeam.Home)
                AddHeatmapSample(0, s.Ball.Position, homeSign, pitch, 1f);
            else if (s.LastTouchTeam == SimTeam.Away)
                AddHeatmapSample(1, s.Ball.Position, awaySign, pitch, 1f);

            if ((s.Tick & 63) == 0) _ratingsDirty = true;
        }

        /// <summary>
        /// Records a player substitution immediately (e.g. when called between ticks via <see cref="SinglePlayerMatchSession.SubstitutePlayer"/>)
        /// and prevents double-counting if the same tick's <see cref="MatchEventType.Substitution"/> event is later observed.
        /// </summary>
        public void NotifySubstitution(MatchSim sim, int simPlayerId, int benchIndex, string incomingName = null, string incomingId = null)
        {
            if (sim == null || simPlayerId < 0 || simPlayerId >= MatchSimState.PlayerCount) return;
            var s = sim.State;
            if (_lastSubTick[simPlayerId] == s.Tick && _lastSubBenchIdx[simPlayerId] == benchIndex) return;
            _lastSubTick[simPlayerId] = s.Tick;
            _lastSubBenchIdx[simPlayerId] = benchIndex;

            ComputeClockMinute(s.Clock, s.Half, sim.Config.HalfDurationSeconds, out int minute, out _);
            ArchiveAndResetSlot(simPlayerId, benchIndex, minute, incomingName, incomingId);
        }

        public void RefreshRatings()
        {
            bool homeWon = _teams[0].Goals > _teams[1].Goals;
            bool awayWon = _teams[1].Goals > _teams[0].Goals;
            bool homeClean = _teams[1].Goals == 0;
            bool awayClean = _teams[0].Goals == 0;

            float bestRating = -1f;
            int bestId = 0;
            PlayerMatchStats bestStats = _players[0];

            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                bool isHome = _players[i].Team == SimTeam.Home;
                bool won = _matchFinished && (isHome ? homeWon : awayWon);
                bool clean = _matchFinished && (isHome ? homeClean : awayClean);
                float r = ComputePlayerRating(_players[i], won, clean);
                _players[i].Rating = r;
                if (IsBetterMotm(_players[i], r, bestStats, bestRating))
                {
                    bestRating = r;
                    bestId = _players[i].SlotId;
                    bestStats = _players[i];
                }
            }

            for (int i = 0; i < _substitutedOff.Count; i++)
            {
                var p = _substitutedOff[i];
                bool isHome = p.Team == SimTeam.Home;
                bool won = _matchFinished && (isHome ? homeWon : awayWon);
                bool clean = _matchFinished && (isHome ? homeClean : awayClean);
                float r = ComputePlayerRating(p, won, clean);
                p.Rating = r;
                _substitutedOff[i] = p;
                if (IsBetterMotm(p, r, bestStats, bestRating))
                {
                    bestRating = r;
                    bestId = p.SlotId;
                    bestStats = p;
                }
            }

            _motmPlayerId = bestId;
            _motmRating = bestRating >= MinRating ? bestRating : BaseRating;
            _motmStats = bestStats;
            _ratingsDirty = false;
        }

        private static bool IsBetterMotm(in PlayerMatchStats cand, float candRating, in PlayerMatchStats curBest, float bestRating)
        {
            if (candRating > bestRating + 1e-4f) return true;
            if (Math.Abs(candRating - bestRating) <= 1e-4f)
            {
                if (cand.Goals != curBest.Goals) return cand.Goals > curBest.Goals;
                if (cand.Assists != curBest.Assists) return cand.Assists > curBest.Assists;
                if (cand.TicksPlayed != curBest.TicksPlayed) return cand.TicksPlayed > curBest.TicksPlayed;
                return cand.SlotId < curBest.SlotId;
            }
            return false;
        }

        public static float ComputePlayerRating(in PlayerMatchStats p, bool teamWon, bool teamCleanSheet)
        {
            float r = BaseRating;
            r += 1.10f * p.Goals;
            r += 0.70f * p.Assists;
            r += 0.25f * p.ShotsOnTarget;
            int offTargetShots = p.Shots > p.ShotsOnTarget ? p.Shots - p.ShotsOnTarget : 0;
            r += 0.08f * offTargetShots;
            float passBonus = 0.04f * p.PassesCompleted;
            r += passBonus > 1.20f ? 1.20f : passBonus;
            float tackleBonus = 0.25f * p.TacklesWon;
            r += tackleBonus > 1.25f ? 1.25f : tackleBonus;
            float intBonus = 0.20f * p.Interceptions;
            r += intBonus > 1.00f ? 1.00f : intBonus;
            float saveBonus = 0.35f * p.Saves;
            r += saveBonus > 2.10f ? 2.10f : saveBonus;
            float skillBonus = 0.15f * p.SkillMovesCompleted;
            r += skillBonus > 0.60f ? 0.60f : skillBonus;

            if (teamWon && p.TicksPlayed > 0) r += 0.20f;
            if (teamCleanSheet && p.TicksPlayed > 0 && p.IsGoalkeeper) r += 0.35f;

            int missedPasses = p.PassesAttempted > p.PassesCompleted ? p.PassesAttempted - p.PassesCompleted : 0;
            r -= 0.03f * missedPasses;
            int missedTackles = p.TacklesAttempted > p.TacklesWon ? p.TacklesAttempted - p.TacklesWon : 0;
            r -= 0.10f * missedTackles;
            r -= 0.15f * p.Fouls;
            r -= 0.40f * p.YellowCards;
            r -= 1.50f * p.RedCards;
            r -= 0.80f * p.OwnGoals;

            return SimMath.Clamp(r, MinRating, MaxRating);
        }

        public static void ComputeClockMinute(float clock, int half, float halfDurationSeconds, out int minute, out int addedMinute)
        {
            if (halfDurationSeconds <= 0f)
            {
                minute = half >= 2 ? 46 : 1;
                addedMinute = 0;
                return;
            }
            if (clock >= halfDurationSeconds)
            {
                minute = half >= 2 ? 90 : 45;
                float extra = (clock - halfDurationSeconds) / halfDurationSeconds * 45f;
                int add = (int)Math.Ceiling(extra - 1e-4f);
                addedMinute = add < 1 ? 1 : add;
                return;
            }
            float raw = clock / halfDurationSeconds * 45f;
            int m = (int)Math.Floor(raw + 1e-5f) + 1;
            if (half >= 2)
            {
                minute = SimMath.Clamp(45 + m, 46, 90);
            }
            else
            {
                minute = SimMath.Clamp(m, 1, 45);
            }
            addedMinute = 0;
        }

        private void ProcessEvent(MatchSim sim, in MatchEvent e, float halfDuration)
        {
            int t = e.Team == SimTeam.Home ? 0 : (e.Team == SimTeam.Away ? 1 : -1);
            int o = t >= 0 ? 1 - t : -1;
            bool validPlayer = e.PlayerId >= 0 && e.PlayerId < MatchSimState.PlayerCount;
            bool validOther = e.OtherPlayerId >= 0 && e.OtherPlayerId < MatchSimState.PlayerCount;

            switch (e.Type)
            {
                case MatchEventType.Pass:
                    _shotPending[0] = _shotPending[1] = false;
                    if (t >= 0) _teams[t].Passes++;
                    if (validPlayer) _players[e.PlayerId].PassesAttempted++;
                    _ratingsDirty = true;
                    break;

                case MatchEventType.PassCompleted:
                    if (t >= 0) _teams[t].PassesCompleted++;
                    // On PassCompleted, PlayerId is receiver and OtherPlayerId is passer.
                    if (validOther) _players[e.OtherPlayerId].PassesCompleted++;
                    _ratingsDirty = true;
                    break;

                case MatchEventType.Shot:
                    _shotPending[0] = _shotPending[1] = false;
                    if (t >= 0)
                    {
                        _shotPending[t] = true;
                        _lastShotXG[t] = e.Value;
                        _lastShotSpeed[t] = e.Speed;
                        _lastShooterId[t] = e.PlayerId;
                        _teams[t].Shots++;
                        _teams[t].ExpectedGoals += e.Value;
                        if (e.Value >= BigChanceXG) _teams[t].BigChances++;
                    }
                    if (validPlayer)
                    {
                        _players[e.PlayerId].Shots++;
                        _players[e.PlayerId].ExpectedGoals += e.Value;
                    }
                    _ratingsDirty = true;
                    break;

                case MatchEventType.Save:
                    if (t >= 0)
                    {
                        _teams[t].Saves++;
                        if (_shotPending[o])
                        {
                            _teams[o].ShotsOnTarget++;
                            int shooter = _lastShooterId[o];
                            if (shooter >= 0 && shooter < MatchSimState.PlayerCount)
                                _players[shooter].ShotsOnTarget++;
                            _shotPending[o] = false;
                        }
                    }
                    if (validPlayer) _players[e.PlayerId].Saves++;
                    _ratingsDirty = true;
                    break;

                case MatchEventType.Goal:
                {
                    bool ownGoal = e.Detail == 1;
                    ComputeClockMinute(e.Time, e.Half, halfDuration, out int minute, out int added);
                    float xg = 0f;
                    float shotSpeed = e.Speed;
                    if (t >= 0)
                    {
                        _teams[t].Goals++;
                        if (!ownGoal)
                        {
                            xg = _lastShotXG[t];
                            if (shotSpeed <= 0f) shotSpeed = _lastShotSpeed[t];
                            if (_shotPending[t])
                            {
                                _teams[t].ShotsOnTarget++;
                                int shooter = _lastShooterId[t];
                                if (shooter >= 0 && shooter < MatchSimState.PlayerCount)
                                    _players[shooter].ShotsOnTarget++;
                            }
                        }
                        _shotPending[t] = false;
                        _lastShotXG[t] = 0f;
                        _lastShotSpeed[t] = 0f;
                        _lastShooterId[t] = -1;
                    }
                    if (ownGoal)
                    {
                        if (validPlayer) _players[e.PlayerId].OwnGoals++;
                    }
                    else
                    {
                        if (validPlayer) _players[e.PlayerId].Goals++;
                        if (validOther && e.OtherPlayerId != e.PlayerId) _players[e.OtherPlayerId].Assists++;
                    }
                    _goalTimeline.Add(new MatchGoalRecord
                    {
                        Team = e.Team,
                        ScorerId = e.PlayerId,
                        AssistId = ownGoal ? -1 : e.OtherPlayerId,
                        Minute = minute,
                        AddedMinute = added,
                        IsOwnGoal = ownGoal,
                        XG = xg,
                        ShotSpeed = shotSpeed,
                        Half = e.Half,
                        Tick = e.Tick,
                    });
                    _ratingsDirty = true;
                    break;
                }

                case MatchEventType.Tackle:
                    if (t >= 0)
                    {
                        _teams[t].TacklesAttempted++;
                        if (e.Detail == 1) _teams[t].TacklesWon++;
                    }
                    if (validPlayer)
                    {
                        _players[e.PlayerId].TacklesAttempted++;
                        if (e.Detail == 1) _players[e.PlayerId].TacklesWon++;
                    }
                    if (e.Detail == 1 && validOther) _skillPending[e.OtherPlayerId] = false;
                    _ratingsDirty = true;
                    break;

                case MatchEventType.Interception:
                    if (t >= 0) _teams[t].Interceptions++;
                    if (validPlayer) _players[e.PlayerId].Interceptions++;
                    _ratingsDirty = true;
                    break;

                case MatchEventType.Corner:
                    if (t >= 0) _teams[t].Corners++;
                    break;

                case MatchEventType.Foul:
                    if (t >= 0) _teams[t].Fouls++;
                    if (validPlayer) _players[e.PlayerId].Fouls++;
                    if (validOther) _skillPending[e.OtherPlayerId] = false;
                    _ratingsDirty = true;
                    break;

                case MatchEventType.Offside:
                    if (t >= 0) _teams[t].Offsides++;
                    break;

                case MatchEventType.YellowCard:
                {
                    if (t >= 0) _teams[t].YellowCards++;
                    if (validPlayer) _players[e.PlayerId].YellowCards++;
                    ComputeClockMinute(e.Time, e.Half, halfDuration, out int minute, out int added);
                    _cardTimeline.Add(new MatchCardRecord
                    {
                        Team = e.Team,
                        PlayerId = e.PlayerId,
                        Minute = minute,
                        AddedMinute = added,
                        IsRed = false,
                        Half = e.Half,
                        Tick = e.Tick,
                    });
                    _ratingsDirty = true;
                    break;
                }

                case MatchEventType.RedCard:
                {
                    if (t >= 0) _teams[t].RedCards++;
                    if (validPlayer) _players[e.PlayerId].RedCards++;
                    ComputeClockMinute(e.Time, e.Half, halfDuration, out int minute, out int added);
                    _cardTimeline.Add(new MatchCardRecord
                    {
                        Team = e.Team,
                        PlayerId = e.PlayerId,
                        Minute = minute,
                        AddedMinute = added,
                        IsRed = true,
                        Half = e.Half,
                        Tick = e.Tick,
                    });
                    _ratingsDirty = true;
                    break;
                }

                case MatchEventType.SkillMove:
                    if (validPlayer) _skillPending[e.PlayerId] = true;
                    break;

                case MatchEventType.DribbleTouch:
                    if (validPlayer && _skillPending[e.PlayerId])
                    {
                        _skillPending[e.PlayerId] = false;
                        if (t >= 0) _teams[t].SkillMovesCompleted++;
                        _players[e.PlayerId].SkillMovesCompleted++;
                        _ratingsDirty = true;
                    }
                    break;

                case MatchEventType.FirstTouch:
                case MatchEventType.PossessionChange:
                    if (!validPlayer || (e.PlayerId != 0 && e.PlayerId != MatchSetup.PlayersPerTeam))
                    {
                        _shotPending[0] = _shotPending[1] = false;
                        if (e.Type == MatchEventType.PossessionChange)
                        {
                            _lastShotXG[0] = _lastShotXG[1] = 0f;
                            _lastShotSpeed[0] = _lastShotSpeed[1] = 0f;
                            _lastShooterId[0] = _lastShooterId[1] = -1;
                        }
                    }
                    break;

                case MatchEventType.OutOfPlay:
                    _shotPending[0] = _shotPending[1] = false;
                    _lastShotXG[0] = _lastShotXG[1] = 0f;
                    ClearPendingSkills();
                    break;

                case MatchEventType.HalfTime:
                    _shotPending[0] = _shotPending[1] = false;
                    ClearPendingSkills();
                    _ratingsDirty = true;
                    break;

                case MatchEventType.FullTime:
                    _shotPending[0] = _shotPending[1] = false;
                    ClearPendingSkills();
                    _matchFinished = true;
                    _ratingsDirty = true;
                    break;

                case MatchEventType.Substitution:
                    if (validPlayer)
                    {
                        int benchIdx = e.OtherPlayerId;
                        if (_lastSubTick[e.PlayerId] != e.Tick || _lastSubBenchIdx[e.PlayerId] != benchIdx)
                        {
                            _lastSubTick[e.PlayerId] = e.Tick;
                            _lastSubBenchIdx[e.PlayerId] = benchIdx;
                            ComputeClockMinute(e.Time, e.Half, halfDuration, out int minute, out _);
                            ArchiveAndResetSlot(e.PlayerId, benchIdx, minute, null, null);
                        }
                    }
                    break;
            }
        }

        private void ArchiveAndResetSlot(int simPlayerId, int benchIndex, int minute, string incomingName, string incomingId)
        {
            var outgoing = _players[simPlayerId];
            bool isHome = outgoing.Team == SimTeam.Home;
            bool won = _matchFinished && (isHome ? _teams[0].Goals > _teams[1].Goals : _teams[1].Goals > _teams[0].Goals);
            bool clean = _matchFinished && (isHome ? _teams[1].Goals == 0 : _teams[0].Goals == 0);
            outgoing.Rating = ComputePlayerRating(outgoing, won, clean);
            outgoing.IsSubbedOff = true;
            outgoing.SubbedMinute = minute;
            _substitutedOff.Add(outgoing);

            _skillPending[simPlayerId] = false;
            _players[simPlayerId] = new PlayerMatchStats
            {
                SlotId = simPlayerId,
                Team = outgoing.Team,
                IsGoalkeeper = outgoing.IsGoalkeeper,
                IsSubbedOn = true,
                SubbedMinute = minute,
                BenchIndex = benchIndex,
                PlayerName = incomingName,
                RosterId = incomingId,
                Rating = BaseRating,
            };
            _ratingsDirty = true;
        }

        private void ClearPendingSkills()
        {
            for (int i = 0; i < MatchSimState.PlayerCount; i++) _skillPending[i] = false;
        }

        private void AddHeatmapSample(int teamIdx, SimVec3 pos, int attackSign, PitchSpec pitch, float weight)
        {
            float len = pitch.Length > 1e-3f ? pitch.Length : 105f;
            float wid = pitch.Width > 1e-3f ? pitch.Width : 68f;
            float u = (pos.Z * attackSign + pitch.HalfLength) / len;
            float v = (pos.X * attackSign + pitch.HalfWidth) / wid;
            int col = SimMath.Clamp((int)(u * HeatmapCols), 0, HeatmapCols - 1);
            int row = SimMath.Clamp((int)(v * HeatmapRows), 0, HeatmapRows - 1);
            _heatmapRaw[teamIdx][row * HeatmapCols + col] += weight;
            _heatmapDirty[teamIdx] = true;
        }

        private void NormalizeHeatmap(int teamIdx)
        {
            var raw = _heatmapRaw[teamIdx];
            var norm = _heatmapNorm[teamIdx];
            float max = 0f;
            for (int i = 0; i < HeatmapSize; i++)
                if (raw[i] > max) max = raw[i];
            if (max > 1e-6f)
            {
                float inv = 1f / max;
                for (int i = 0; i < HeatmapSize; i++) norm[i] = raw[i] * inv;
            }
            else
            {
                Array.Clear(norm, 0, HeatmapSize);
            }
            _heatmapDirty[teamIdx] = false;
        }
    }
}
