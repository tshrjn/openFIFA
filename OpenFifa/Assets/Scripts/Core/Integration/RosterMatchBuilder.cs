using System;
using System.Collections.Generic;

namespace OpenFifa.Core
{
    /// <summary>A club turned into a sim squad: 11 starters in sim slot order, up to 7 bench subs, plus names and tactics.</summary>
    public sealed class RosterTeamSheet
    {
        public RosterClub Club;
        /// <summary>Starters in sim slot order (0 = GK).</summary>
        public RosterPlayer[] Starters = new RosterPlayer[MatchSetup.PlayersPerTeam];
        public SimPlayerAttributes[] Attributes = new SimPlayerAttributes[MatchSetup.PlayersPerTeam];
        /// <summary>Kick-off spots in the attack frame, same order.</summary>
        public SimVec3[] Formation = new SimVec3[MatchSetup.PlayersPerTeam];
        public TeamAIFormation FormationTemplate = TeamAIFormation.F433;
        public TeamAITactics Tactics;
        public int KickOffTakerSlot = 10;
        /// <summary>Substitute players (up to <see cref="MatchSetup.MaxBenchPlayers"/>).</summary>
        public RosterPlayer[] Bench = Array.Empty<RosterPlayer>();
        public SimPlayerAttributes[] BenchAttributes = Array.Empty<SimPlayerAttributes>();
        /// <summary>Remaining squad players not in the matchday 18.</summary>
        public RosterPlayer[] Reserves = Array.Empty<RosterPlayer>();

        public string[] GetBenchNames()
        {
            var names = new string[Bench.Length];
            for (int i = 0; i < Bench.Length; i++) names[i] = Bench[i]?.KnownAs;
            return names;
        }

        public string[] GetBenchIds()
        {
            var ids = new string[Bench.Length];
            for (int i = 0; i < Bench.Length; i++) ids[i] = Bench[i]?.Id;
            return ids;
        }
    }

    /// <summary>Complete matchday roster plan ready to feed into <see cref="SinglePlayerMatchOptions"/>.</summary>
    public sealed class RosterMatchPlan
    {
        public MatchSetup Setup;
        public RosterTeamSheet HomeSheet;
        public RosterTeamSheet AwaySheet;
        public string[] PlayerNames;
        public string[] PlayerIds;
        public string[] TeamNames;
        public SimPlayerAttributes[] HomeBench;
        public SimPlayerAttributes[] AwayBench;
        public RosterPlayer[] HomeBenchRoster;
        public RosterPlayer[] AwayBenchRoster;
        public string[] HomeBenchNames;
        public string[] HomeBenchIds;
        public string[] AwayBenchNames;
        public string[] AwayBenchIds;
    }

    /// <summary>
    /// Builds a <see cref="MatchSetup"/> from two roster clubs: picks a starting XI for the club's formation, maps the
    /// roster's 1-20 attributes to the sim's 1-99 scale, and produces names for HUD and commentary.
    /// </summary>
    public static class RosterMatchBuilder
    {
        /// <summary>Roster 1-20 to sim 1-99: 1 -> 15, 14 -> 72, 20 -> 99 (linear).</summary>
        public static int ToSimRating(int roster)
        {
            int r = roster < 1 ? 1 : (roster > 20 ? 20 : roster);
            return 15 + (int)Math.Round((r - 1) * 84.0 / 19.0, MidpointRounding.AwayFromZero);
        }

        public static TeamAIFormation ParseFormation(string shape)
        {
            switch ((shape ?? string.Empty).Trim())
            {
                case "4-2-3-1": return TeamAIFormation.F4231;
                case "4-4-2":
                case "4-4-1-1": return TeamAIFormation.F442;
                case "3-5-2":
                case "3-4-1-2": return TeamAIFormation.F352;
                case "3-4-3":
                case "3-4-2-1": return TeamAIFormation.F343;
                case "5-3-2":
                case "5-4-1": return TeamAIFormation.F532;
                case "4-1-4-1":
                case "4-5-1": return TeamAIFormation.F4141;
                case "4-1-2-1-2":
                case "4-3-1-2": return TeamAIFormation.F41212;
                case "4-3-3":
                default: return TeamAIFormation.F433;
            }
        }

        /// <summary>
        /// Team instructions for a club: its roster style when it names one, shifted by reputation (a 5-star side presses
        /// 0.1 harder and holds its line 0.06 higher than a 3-star side with the same style, a 1-star side as much lower),
        /// so two clubs with one style still differ. Without a style (or "balanced"): sliders from reputation alone.
        /// </summary>
        public static TeamAITactics TacticsFor(RosterClub club, TeamAIFormation formation)
        {
            if (TeamAITactics.TryParseStyle(club.Style, out var style) && style != TeamAIStyle.Balanced)
            {
                var t = TeamAITactics.FromStyle(style, formation);
                int rep = club.Reputation - 3;
                t.PressingIntensity = TeamAIMath.Clamp01(t.PressingIntensity + 0.05f * rep);
                t.Depth = TeamAIMath.Clamp01(t.Depth + 0.03f * rep);
                return t;
            }
            float press = 0.35f + 0.1f * club.Reputation;
            return new TeamAITactics(formation, 0.5f, 0.4f + 0.04f * club.Reputation, press);
        }

        public static SimPlayerAttributes ToSimAttributes(RosterPlayer p)
        {
            int G(RosterAttribute a) => ToSimRating(p.Get(a));
            var a = new SimPlayerAttributes
            {
                Pace = G(RosterAttribute.TopSpeed),
                Acceleration = G(RosterAttribute.Acceleration),
                Agility = G(RosterAttribute.Agility),
                Balance = G(RosterAttribute.Balance),
                Stamina = G(RosterAttribute.Stamina),
                Strength = G(RosterAttribute.Strength),
                Reactions = G(RosterAttribute.Reactions),
                Dribbling = G(RosterAttribute.Dribbling),
                BallControl = G(RosterAttribute.FirstTouch),
                ShortPassing = G(RosterAttribute.ShortPassing),
                LongPassing = G(RosterAttribute.LongPassing),
                Crossing = G(RosterAttribute.Crossing),
                Vision = G(RosterAttribute.Vision),
                Finishing = G(RosterAttribute.Finishing),
                ShotPower = G(RosterAttribute.ShotPower),
                LongShots = G(RosterAttribute.LongShots),
                Curve = G(RosterAttribute.Curl),
                Heading = G(RosterAttribute.Heading),
                Composure = G(RosterAttribute.Composure),
                StandingTackle = G(RosterAttribute.StandingTackle),
                SlidingTackle = G(RosterAttribute.SlidingTackle),
                Aggression = G(RosterAttribute.Aggression),
                GkDiving = G(RosterAttribute.GkDiving),
                GkHandling = G(RosterAttribute.GkHandling),
                GkReflexes = G(RosterAttribute.GkReflexes),
                GkPositioning = G(RosterAttribute.GkPositioning),
                WeakFoot = p.WeakFoot,
                SkillMoves = p.SkillMoves,
                PreferredFoot = p.PreferredFoot == PreferredFoot.Left ? SimFoot.Left : SimFoot.Right,
                Height = p.HeightCm / 100f,
                IsGoalkeeper = p.PrimaryPosition == RosterPosition.GK,
            };
            return a;
        }

        /// <summary>Roster position that best describes a team AI slot.</summary>
        public static RosterPosition PositionFor(TeamAISlot slot)
        {
            bool left = slot.Lateral < -0.1f, right = slot.Lateral > 0.1f;
            switch (slot.Role)
            {
                case TeamAIRole.GK: return RosterPosition.GK;
                case TeamAIRole.CB: return RosterPosition.CB;
                case TeamAIRole.FB: return left ? RosterPosition.LB : RosterPosition.RB;
                case TeamAIRole.DM: return RosterPosition.CDM;
                case TeamAIRole.CM: return RosterPosition.CM;
                case TeamAIRole.AM: return RosterPosition.CAM;
                case TeamAIRole.W: return left ? RosterPosition.LW : (right ? RosterPosition.RW : RosterPosition.CAM);
                default: return RosterPosition.ST;
            }
        }

        /// <summary>
        /// Picks the XI slot by slot (template order; keeper first) taking the best unused player by
        /// OverallTenthsAt(slot position), ties to the roster order. Deterministic.
        /// </summary>
        public static RosterTeamSheet BuildSheet(RosterClub club, PitchSpec pitch = null) =>
            BuildSheet(club, pitch, null, null);

        /// <summary>
        /// Builds a team sheet with an optional formation override and optional custom starter indices into <see cref="RosterClub.Players"/>.
        /// Remaining players populate up to <see cref="MatchSetup.MaxBenchPlayers"/> bench slots and reserves.
        /// </summary>
        public static RosterTeamSheet BuildSheet(RosterClub club, PitchSpec pitch,
            TeamAIFormation? overrideFormation, int[] customStarterIndices = null)
        {
            if (club == null) throw new ArgumentNullException(nameof(club));
            if (club.Players.Count < MatchSetup.PlayersPerTeam) throw new ArgumentException("club needs 11 players");
            pitch = pitch ?? PitchSpec.Standard;
            var sheet = new RosterTeamSheet { Club = club };
            var formation = overrideFormation ?? ParseFormation(club.Formation);
            sheet.FormationTemplate = formation;
            sheet.Tactics = TacticsFor(club, formation);

            var used = new bool[club.Players.Count];
            int strikerSlot = -1;
            if (customStarterIndices != null)
            {
                if (customStarterIndices.Length != MatchSetup.PlayersPerTeam)
                    throw new ArgumentException("customStarterIndices must have exactly 11 entries", nameof(customStarterIndices));
                for (int s = 0; s < MatchSetup.PlayersPerTeam; s++)
                {
                    int idx = customStarterIndices[s];
                    if (idx < 0 || idx >= club.Players.Count)
                        throw new ArgumentOutOfRangeException(nameof(customStarterIndices), $"Index {idx} out of range for club '{club.Id}'.");
                    if (used[idx])
                        throw new ArgumentException($"Duplicate starter index {idx} in customStarterIndices.", nameof(customStarterIndices));
                    used[idx] = true;
                    var slot = TeamAIFormations.GetSlot(formation, s);
                    sheet.Starters[s] = club.Players[idx];
                    sheet.Attributes[s] = ToSimAttributes(club.Players[idx]);
                    if (s == 0) sheet.Attributes[s].IsGoalkeeper = true;
                    sheet.Formation[s] = KickOffSpot(slot, pitch, s);
                    if (slot.Role == TeamAIRole.ST && strikerSlot < 0) strikerSlot = s;
                }
            }
            else
            {
                for (int s = 0; s < MatchSetup.PlayersPerTeam; s++)
                {
                    var slot = TeamAIFormations.GetSlot(formation, s);
                    var pos = PositionFor(slot);
                    int best = -1, bestScore = int.MinValue;
                    for (int i = 0; i < club.Players.Count; i++)
                    {
                        if (used[i]) continue;
                        var p = club.Players[i];
                        bool isGk = p.PrimaryPosition == RosterPosition.GK;
                        if ((s == 0) != isGk && HasAlternative(club, used, s == 0)) continue;
                        int score = p.OverallTenthsAt(pos) + (p.CanPlay(pos) ? 15 : 0);
                        if (score > bestScore) { bestScore = score; best = i; }
                    }
                    used[best] = true;
                    sheet.Starters[s] = club.Players[best];
                    sheet.Attributes[s] = ToSimAttributes(club.Players[best]);
                    if (s == 0) sheet.Attributes[s].IsGoalkeeper = true;
                    sheet.Formation[s] = KickOffSpot(slot, pitch, s);
                    if (slot.Role == TeamAIRole.ST && strikerSlot < 0) strikerSlot = s;
                }
            }
            sheet.KickOffTakerSlot = strikerSlot > 0 ? strikerSlot : 10;
            PopulateBenchAndReserves(club, used, sheet);
            return sheet;
        }

        /// <summary>Convenience helper for custom formation / starting XI without requiring a <see cref="PitchSpec"/> positional argument.</summary>
        public static RosterTeamSheet BuildCustomSheet(RosterClub club, TeamAIFormation? overrideFormation = null,
            int[] customStarterIndices = null, PitchSpec pitch = null) =>
            BuildSheet(club, pitch, overrideFormation, customStarterIndices);

        /// <summary>Swaps two starters inside an existing team sheet while keeping formation positions and tactics.</summary>
        public static void SwapStarters(RosterTeamSheet sheet, int slotA, int slotB)
        {
            if (sheet == null) throw new ArgumentNullException(nameof(sheet));
            if (slotA < 0 || slotA >= MatchSetup.PlayersPerTeam) throw new ArgumentOutOfRangeException(nameof(slotA));
            if (slotB < 0 || slotB >= MatchSetup.PlayersPerTeam) throw new ArgumentOutOfRangeException(nameof(slotB));
            if (slotA == slotB) return;

            var tmpPlayer = sheet.Starters[slotA];
            sheet.Starters[slotA] = sheet.Starters[slotB];
            sheet.Starters[slotB] = tmpPlayer;

            var tmpAttr = sheet.Attributes[slotA];
            sheet.Attributes[slotA] = sheet.Attributes[slotB];
            sheet.Attributes[slotB] = tmpAttr;

            if (sheet.Attributes[0] != null) sheet.Attributes[0].IsGoalkeeper = true;
            for (int s = 1; s < MatchSetup.PlayersPerTeam; s++)
                if (sheet.Attributes[s] != null) sheet.Attributes[s].IsGoalkeeper = false;
        }

        /// <summary>Swaps a starter slot with a bench slot inside an existing team sheet.</summary>
        public static void SwapStarterWithBench(RosterTeamSheet sheet, int starterSlot, int benchIndex)
        {
            if (sheet == null) throw new ArgumentNullException(nameof(sheet));
            if (starterSlot < 0 || starterSlot >= MatchSetup.PlayersPerTeam) throw new ArgumentOutOfRangeException(nameof(starterSlot));
            if (sheet.Bench == null || benchIndex < 0 || benchIndex >= sheet.Bench.Length) throw new ArgumentOutOfRangeException(nameof(benchIndex));

            var tmpPlayer = sheet.Starters[starterSlot];
            sheet.Starters[starterSlot] = sheet.Bench[benchIndex];
            sheet.Bench[benchIndex] = tmpPlayer;

            var incomingAttr = ToSimAttributes(sheet.Starters[starterSlot]);
            incomingAttr.IsGoalkeeper = starterSlot == 0;
            var outgoingAttr = ToSimAttributes(sheet.Bench[benchIndex]);
            sheet.Attributes[starterSlot] = incomingAttr;
            if (sheet.BenchAttributes != null && benchIndex < sheet.BenchAttributes.Length)
                sheet.BenchAttributes[benchIndex] = outgoingAttr;
        }

        private static void PopulateBenchAndReserves(RosterClub club, bool[] used, RosterTeamSheet sheet)
        {
            var remaining = new List<int>(club.Players.Count);
            for (int i = 0; i < club.Players.Count; i++)
                if (!used[i]) remaining.Add(i);
            if (remaining.Count == 0)
            {
                sheet.Bench = Array.Empty<RosterPlayer>();
                sheet.BenchAttributes = Array.Empty<SimPlayerAttributes>();
                sheet.Reserves = Array.Empty<RosterPlayer>();
                return;
            }

            // Pick best unused GK first if available, then highest overall outfielders up to MaxBenchPlayers.
            int benchCount = Math.Min(MatchSetup.MaxBenchPlayers, remaining.Count);
            var benchIndices = new List<int>(benchCount);
            int bestGkIdx = -1;
            int bestGkOvr = int.MinValue;
            for (int k = 0; k < remaining.Count; k++)
            {
                int idx = remaining[k];
                var p = club.Players[idx];
                if (p.PrimaryPosition == RosterPosition.GK && p.OverallTenths > bestGkOvr)
                {
                    bestGkOvr = p.OverallTenths;
                    bestGkIdx = idx;
                }
            }
            if (bestGkIdx >= 0)
            {
                benchIndices.Add(bestGkIdx);
                remaining.Remove(bestGkIdx);
            }

            remaining.Sort((a, b) =>
            {
                int cmp = club.Players[b].OverallTenths.CompareTo(club.Players[a].OverallTenths);
                return cmp != 0 ? cmp : a.CompareTo(b);
            });

            while (benchIndices.Count < benchCount && remaining.Count > 0)
            {
                benchIndices.Add(remaining[0]);
                remaining.RemoveAt(0);
            }

            sheet.Bench = new RosterPlayer[benchIndices.Count];
            sheet.BenchAttributes = new SimPlayerAttributes[benchIndices.Count];
            for (int i = 0; i < benchIndices.Count; i++)
            {
                var p = club.Players[benchIndices[i]];
                sheet.Bench[i] = p;
                sheet.BenchAttributes[i] = ToSimAttributes(p);
            }

            if (remaining.Count > 0)
            {
                sheet.Reserves = new RosterPlayer[remaining.Count];
                for (int i = 0; i < remaining.Count; i++) sheet.Reserves[i] = club.Players[remaining[i]];
            }
            else
            {
                sheet.Reserves = Array.Empty<RosterPlayer>();
            }
        }

        private static bool HasAlternative(RosterClub club, bool[] used, bool wantGk)
        {
            for (int i = 0; i < club.Players.Count; i++)
                if (!used[i] && (club.Players[i].PrimaryPosition == RosterPosition.GK) == wantGk) return true;
            return false;
        }

        /// <summary>Kick-off spot for a template slot: own half, outside the centre circle (sim attack frame).</summary>
        public static SimVec3 KickOffSpot(TeamAISlot slot, PitchSpec pitch, int index)
        {
            if (slot.Role == TeamAIRole.GK) return new SimVec3(0f, 0f, -pitch.HalfLength + 2.5f);
            float x = slot.Lateral * pitch.HalfWidth * 0.72f;
            float z = -36f + slot.BlockDepth * 30f;
            // Keep out of the centre circle (radius 9.15 m) with a margin.
            float r = (float)Math.Sqrt(x * x + z * z);
            if (r < 10.5f)
            {
                if (Math.Abs(x) < 1f) z = -10.5f;
                else z = -(float)Math.Sqrt(Math.Max(0.0, 10.5 * 10.5 - x * x)) - 0.5f;
            }
            return new SimVec3(x, 0f, Math.Min(z, -1f));
        }

        /// <summary>Full match setup for two clubs. Names/ids are indexed by sim player id (0-21).</summary>
        public static MatchSetup BuildSetup(RosterClub home, RosterClub away, ulong seed,
            out RosterTeamSheet homeSheet, out RosterTeamSheet awaySheet, out string[] names, out string[] ids)
        {
            homeSheet = BuildSheet(home);
            awaySheet = BuildSheet(away);
            return BuildSetupFromSheets(homeSheet, awaySheet, seed, out names, out ids);
        }

        /// <summary>Builds a complete <see cref="RosterMatchPlan"/> including starters, benches (up to 7 subs), names, ids and tactics.</summary>
        public static RosterMatchPlan BuildMatchPlan(RosterClub home, RosterClub away, ulong seed,
            TeamAIFormation? homeFormation = null, int[] homeStarterIndices = null,
            TeamAIFormation? awayFormation = null, int[] awayStarterIndices = null, PitchSpec pitch = null)
        {
            var homeSheet = BuildSheet(home, pitch, homeFormation, homeStarterIndices);
            var awaySheet = BuildSheet(away, pitch, awayFormation, awayStarterIndices);
            var setup = BuildSetupFromSheets(homeSheet, awaySheet, seed, out var names, out var ids);
            return new RosterMatchPlan
            {
                Setup = setup,
                HomeSheet = homeSheet,
                AwaySheet = awaySheet,
                PlayerNames = names,
                PlayerIds = ids,
                TeamNames = new[] { home.Name, away.Name },
                HomeBench = setup.HomeBench,
                AwayBench = setup.AwayBench,
                HomeBenchRoster = homeSheet.Bench,
                AwayBenchRoster = awaySheet.Bench,
                HomeBenchNames = homeSheet.GetBenchNames(),
                HomeBenchIds = homeSheet.GetBenchIds(),
                AwayBenchNames = awaySheet.GetBenchNames(),
                AwayBenchIds = awaySheet.GetBenchIds(),
            };
        }

        private static MatchSetup BuildSetupFromSheets(RosterTeamSheet homeSheet, RosterTeamSheet awaySheet, ulong seed,
            out string[] names, out string[] ids)
        {
            var setup = new MatchSetup
            {
                Seed = seed,
                Home = homeSheet.Attributes,
                Away = awaySheet.Attributes,
                HomeBench = homeSheet.BenchAttributes,
                AwayBench = awaySheet.BenchAttributes,
                HomeFormation = homeSheet.Formation,
                AwayFormation = awaySheet.Formation,
                KickOffTakerSlot = homeSheet.KickOffTakerSlot,
            };
            names = new string[MatchSimState.PlayerCount];
            ids = new string[MatchSimState.PlayerCount];
            for (int s = 0; s < MatchSetup.PlayersPerTeam; s++)
            {
                names[s] = homeSheet.Starters[s].KnownAs;
                ids[s] = homeSheet.Starters[s].Id;
                names[s + MatchSetup.PlayersPerTeam] = awaySheet.Starters[s].KnownAs;
                ids[s + MatchSetup.PlayersPerTeam] = awaySheet.Starters[s].Id;
            }
            return setup;
        }

        /// <summary>
        /// Loads the bundled leagues plus any user leagues. Order: shipped league packs (Rosters/Packs/*.roster.json,
        /// by file name, so the Premier League pack is the default when present), then the fictional default league,
        /// then the user's local files by name. Appends every failure report to <paramref name="problems"/>.
        /// </summary>
        public static List<RosterLeague> LoadLeagues(string streamingAssetsRoot, string documentsDir, List<string> problems)
        {
            var sources = new List<IRosterSource>();
            if (streamingAssetsRoot != null)
            {
                sources.AddRange(BundledRosterSource.DiscoverPacks(streamingAssetsRoot));
                sources.Add(new BundledRosterSource(streamingAssetsRoot));
            }
            sources.AddRange(LocalFileRosterSource.Discover(documentsDir));
            var leagues = new List<RosterLeague>();
            foreach (var src in sources)
            {
                var r = src.Load();
                if (r.Success) leagues.Add(r.League);
                else problems?.Add(r.Describe());
            }
            return leagues;
        }
    }
}
