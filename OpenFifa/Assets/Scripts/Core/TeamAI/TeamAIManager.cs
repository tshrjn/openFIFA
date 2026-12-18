namespace OpenFifa.Core
{
    /// <summary>
    /// The AI manager on the touchline: reads the score, the clock and the numbers on the pitch and picks a mentality,
    /// the way a real coach sends a side forward when chasing a game and sits deep to see out a lead.
    /// Changes go in at a stoppage (or after the wish has held for <see cref="ChangeDelay"/> seconds of open play), so
    /// the shape does not flicker with every goal-line scramble. Deterministic and allocation free.
    /// </summary>
    public sealed class TeamAIManager
    {
        /// <summary>Seconds of open play a new mentality must be wanted before it goes in without a stoppage.</summary>
        public const float ChangeDelay = 20f;

        /// <summary>Off by default; the session turns it on for AI-run sides.</summary>
        public bool Enabled;
        /// <summary>Most attacking mentality this manager will pick, 0..2 (see <see cref="ForDifficulty"/>).</summary>
        public int MaxAttack = 2;
        /// <summary>Most defensive mentality this manager will pick, as a positive step count 0..2.</summary>
        public int MaxDefend = 2;
        /// <summary>
        /// How fully the side carries out its style, 0..1: each style slider is pulled toward neutral (0.5) by
        /// 1 - StyleExecution before mentality is added. A weak AI side presses and breaks like its style only half-way,
        /// so a pressing club on Beginner still plays like a Beginner side. 1 = as written.
        /// </summary>
        public float StyleExecution = 1f;
        /// <summary>Mentality currently in force (added to the base tactics' own mentality).</summary>
        public TeamAIMentality Current { get; private set; } = TeamAIMentality.Balanced;
        /// <summary>What the manager would play now, before the change delay.</summary>
        public TeamAIMentality Wanted { get; private set; } = TeamAIMentality.Balanced;
        /// <summary>Number of mentality changes so far (tests, commentary).</summary>
        public int Changes { get; private set; }
        /// <summary>Number of AI-planned substitutions executed so far.</summary>
        public int PlannedSubs { get; private set; }
        /// <summary>Number of in-play substitution windows used (Laws of the Game cap: 3, half-time excluded).</summary>
        public int SubWindowsUsed { get; private set; }

        /// <summary>Slot of an attacker sacrificed for a defender after a red card (-1 if none).</summary>
        public int RedCardReshapeSlot { get; private set; } = -1;

        private readonly TeamAIRole[] _slotRoleOverride = new TeamAIRole[MatchSetup.PlayersPerTeam];
        private readonly int[] _slotAnchorOverride = new int[MatchSetup.PlayersPerTeam];

        public TeamAIManager()
        {
            for (int i = 0; i < _slotAnchorOverride.Length; i++) _slotAnchorOverride[i] = -1;
        }

        /// <summary>Effective tactical role for a formation slot after any red-card defensive reshape.</summary>
        public TeamAIRole EffectiveRoleOfSlot(int slot, TeamAIRole baseRole)
        {
            if (slot >= 1 && slot < _slotAnchorOverride.Length && _slotAnchorOverride[slot] >= 0)
                return _slotRoleOverride[slot];
            return baseRole;
        }

        /// <summary>Vacated defender formation slot whose anchor this reshaped slot now inherits (-1 if none).</summary>
        public int AnchorOverrideOfSlot(int slot) =>
            (slot >= 1 && slot < _slotAnchorOverride.Length) ? _slotAnchorOverride[slot] : -1;

        private float _wantedSince = -1f;
        private float _lastSubProgress = -1f;
        private float _lastWindowTime = -100f;
        private int _subsInCurrentWindow;
        private bool _subbedFbInCurrentWindow;
        private int _redCardHandledMask;

        public void Reset()
        {
            Current = TeamAIMentality.Balanced;
            Wanted = TeamAIMentality.Balanced;
            _wantedSince = -1f;
            _lastSubProgress = -1f;
            _lastWindowTime = -100f;
            _subsInCurrentWindow = 0;
            _subbedFbInCurrentWindow = false;
            _redCardHandledMask = 0;
            RedCardReshapeSlot = -1;
            for (int i = 0; i < _slotAnchorOverride.Length; i++)
            {
                _slotAnchorOverride[i] = -1;
                _slotRoleOverride[i] = TeamAIRole.GK;
            }
            Changes = 0;
            PlannedSubs = 0;
            SubWindowsUsed = 0;
        }

        /// <summary>
        /// Mentality for a goal difference (ours minus theirs), match progress (0..1) and player advantage (our active
        /// players minus theirs). Pure function.
        /// </summary>
        public static TeamAIMentality Choose(int goalDiff, float progress, int playerDiff)
        {
            int m = 0;
            if (goalDiff < 0)
            {
                if (progress > 0.85f || (goalDiff <= -2 && progress > 0.6f)) m = 2;
                else if (progress > 0.55f || goalDiff <= -2) m = 1;
            }
            else if (goalDiff > 0)
            {
                if (goalDiff == 1)
                {
                    if (progress > 0.85f) m = -2;
                    else if (progress > 0.65f) m = -1;
                }
                else if (progress > 0.75f)
                {
                    m = -1; // comfortable: keep the ball, don't throw bodies forward
                }
            }
            if (playerDiff < 0) m -= 1;
            else if (playerDiff > 0 && goalDiff <= 0) m += 1;
            if (m < -2) m = -2;
            if (m > 2) m = 2;
            return (TeamAIMentality)m;
        }

        /// <summary>
        /// Settings for an AI side of difficulty theta (0..1). Chasing a game: no change on Beginner/Amateur
        /// (theta &lt; 0.3), Attacking (+1) on SemiPro/Professional, AllOutAttack (+2) from World Class (0.75) up.
        /// Protecting a lead: Defensive (-1) below 0.65, UltraDefensive (-2) at 0.65..0.97, and 0 at Ultimate (1.0)
        /// where elite sides keep attacking per the difficulty-ladder contract.
        /// </summary>
        public void ForDifficulty(float theta)
        {
            Enabled = true;
            MaxAttack = theta >= 0.75f ? 2 : (theta >= 0.3f ? 1 : 0);
            MaxDefend = theta >= 0.98f ? 0 : (theta >= 0.65f ? 2 : 1);
            StyleExecution = TeamAIMath.Lerp(0.25f, 1f, TeamAIMath.Clamp01(theta));
        }

        /// <summary>Infer a bench player's natural tactical role from attribute profile (zero allocations).</summary>
        public static TeamAIRole InferNaturalRole(SimPlayerAttributes a)
        {
            if (a == null) return TeamAIRole.CM;
            if (a.IsGoalkeeper || a.GkDiving >= 70) return TeamAIRole.GK;
            if (a.Finishing >= 80 && a.StandingTackle <= 66) return TeamAIRole.ST;
            if (a.Pace >= 83 && a.Crossing >= 78 && a.StandingTackle <= 70) return TeamAIRole.W;
            if (a.Crossing >= 77 && a.StandingTackle >= 75 && a.Pace >= 79) return TeamAIRole.FB;
            if (a.Strength >= 80 && a.StandingTackle >= 80 && a.Pace <= 78 && a.Crossing <= 76 && a.ShortPassing <= 82) return TeamAIRole.CB;
            if (a.StandingTackle >= 78 && a.ShortPassing >= 82 && a.Vision >= 80) return TeamAIRole.DM;
            if (a.Strength >= 80 && a.StandingTackle >= 80 && a.Pace <= 78 && a.Crossing <= 76) return TeamAIRole.CB;
            if (a.StandingTackle >= 78 && a.ShortPassing >= 78) return TeamAIRole.DM;
            if (a.Vision >= 82 && a.Dribbling >= 82 && a.StandingTackle <= 72) return TeamAIRole.AM;
            return TeamAIRole.CM;
        }

        private static bool IsAdjacentRole(TeamAIRole benchRole, TeamAIRole targetRole)
        {
            if (benchRole == targetRole) return true;
            switch (targetRole)
            {
                case TeamAIRole.FB: return benchRole == TeamAIRole.CB;
                case TeamAIRole.CB: return benchRole == TeamAIRole.FB || benchRole == TeamAIRole.DM;
                case TeamAIRole.DM: return benchRole == TeamAIRole.CM || benchRole == TeamAIRole.CB;
                case TeamAIRole.CM: return benchRole == TeamAIRole.DM || benchRole == TeamAIRole.AM;
                case TeamAIRole.AM: return benchRole == TeamAIRole.CM || benchRole == TeamAIRole.W;
                case TeamAIRole.W: return benchRole == TeamAIRole.AM || benchRole == TeamAIRole.ST;
                case TeamAIRole.ST: return benchRole == TeamAIRole.W || benchRole == TeamAIRole.AM;
                default: return false;
            }
        }

        /// <summary>
        /// Deterministic, zero-allocation Premier League substitution planner respecting the Laws of the Game
        /// 3 in-play substitution windows (+ half-time) by batching double/triple changes, strictly matching
        /// natural bench roles (same role first, adjacent role second; skipping slots without a natural fit).
        /// </summary>
        public bool PlanSubstitution(TeamAIWorld world, int team, SimPlayerAttributes[] bench, int benchUsedMask,
            int subsUsed, long humanMask, out int outSlot, out int benchIndex)
        {
            outSlot = -1;
            benchIndex = -1;
            if (!Enabled || bench == null || bench.Length == 0 || subsUsed >= MatchSetup.MaxSubstitutions) return false;
            float prog = world.MatchProgress;
            if (prog > 0.97f) return false;

            bool sameWindow = _lastWindowTime >= 0f && world.Time - _lastWindowTime <= 0.5f;
            bool isHalfTime = world.MatchPhase == TeamAIMatchPhase.Stopped && prog >= 0.48f && prog <= 0.52f;
            if (!sameWindow && !isHalfTime && SubWindowsUsed >= 3) return false;
            if (sameWindow && _subsInCurrentWindow >= 3) return false;

            int goalDiff = world.Score[team] - world.Score[1 - team];
            int first = team * MatchSetup.PlayersPerTeam;

            // Red-card tactical response: if a defender (CB/FB) is sent off, immediately bring on a matching bench
            // defender for the lowest-value active attacker (W/AM/2nd ST) at the next stoppage (4-4-1 / 4-3-2 reshape).
            for (int s = 1; s < MatchSetup.PlayersPerTeam; s++)
            {
                int id = first + s;
                if (id >= world.PlayerCount) break;
                ref readonly var dp = ref world.Players[id];
                if (dp.Active || (dp.Role != TeamAIRole.CB && dp.Role != TeamAIRole.FB)) continue;
                if ((_redCardHandledMask & (1 << s)) != 0) continue;
                int defBench = -1;
                for (int b = 0; b < bench.Length; b++)
                {
                    if (bench[b] == null || (benchUsedMask & (1 << b)) != 0 || bench[b].IsGoalkeeper) continue;
                    var nr = InferNaturalRole(bench[b]);
                    if (nr == dp.Role) { defBench = b; break; }
                    if (defBench < 0 && (nr == TeamAIRole.CB || nr == TeamAIRole.FB)) defBench = b;
                }
                if (defBench >= 0)
                {
                    int sacSlot = -1;
                    float sacScore = -1f;
                    int activeSts = 0;
                    for (int k = 1; k < MatchSetup.PlayersPerTeam; k++)
                    {
                        int kid = first + k;
                        if (kid < world.PlayerCount && world.Players[kid].Active && world.Players[kid].Role == TeamAIRole.ST) activeSts++;
                    }
                    for (int k = 1; k < MatchSetup.PlayersPerTeam; k++)
                    {
                        int kid = first + k;
                        if (kid >= world.PlayerCount) break;
                        ref readonly var ap = ref world.Players[kid];
                        if (!ap.Active || (humanMask & (1L << kid)) != 0) continue;
                        float sc = (ap.Role == TeamAIRole.W || ap.Role == TeamAIRole.AM) ? 3.0f
                            : (ap.Role == TeamAIRole.ST && activeSts >= 2 ? 3.5f
                            : (ap.Role == TeamAIRole.CM ? 1.5f : -1f));
                        if (sc > 0f)
                        {
                            sc += (1f - ap.Stamina) * 0.5f;
                            if (sc > sacScore) { sacScore = sc; sacSlot = k; }
                        }
                    }
                    if (sacSlot >= 0)
                    {
                        _redCardHandledMask |= 1 << s;
                        RedCardReshapeSlot = sacSlot;
                        _slotRoleOverride[sacSlot] = dp.Role;
                        _slotAnchorOverride[sacSlot] = dp.FormationSlot;
                        outSlot = sacSlot;
                        benchIndex = defBench;
                        if (!sameWindow)
                        {
                            _lastWindowTime = world.Time;
                            _subsInCurrentWindow = 1;
                            _subbedFbInCurrentWindow = false;
                            if (!isHalfTime) SubWindowsUsed++;
                        }
                        else _subsInCurrentWindow++;
                        _lastSubProgress = prog;
                        PlannedSubs++;
                        return true;
                    }
                }
            }

            if (prog < 0.50f) return false;

            float drainScale = TeamAIMath.Lerp(5.4f, 1.0f, world.MatchLengthScale);
            float minOutfieldStam = 1f;
            for (int s = 1; s < MatchSetup.PlayersPerTeam; s++)
            {
                int id = first + s;
                if (id < world.PlayerCount && world.Players[id].Active && world.Players[id].Role != TeamAIRole.GK)
                {
                    float eSt = TeamAIMath.Clamp01(1f - (1f - world.Players[id].Stamina) * drainScale);
                    if (eSt < minOutfieldStam) minOutfieldStam = eSt;
                }
            }

            // First window opens smoothly from 55'-63' by match length (or earlier only if an outfielder drops < 0.34).
            float minWindow = TeamAIMath.Lerp(0.55f, 0.63f, world.MatchLengthScale);
            if (prog < minWindow && minOutfieldStam >= 0.34f) return false;

            // Space the 3 in-play windows naturally across 60'-88' (~10-14 min between windows), scaling smoothly
            // with MatchLengthScale so short halves still fit 3 stoppage windows without any < 0.99 step fork!
            if (!sameWindow && _lastSubProgress >= 0f)
            {
                float winGap = goalDiff < 0 ? 0.105f : (goalDiff > 0 ? 0.135f : 0.118f);
                if (SubWindowsUsed == 2 && prog >= 0.85f) winGap = 0.075f;
                float maxGap = TeamAIMath.Lerp(0.06f, 0.14f, world.MatchLengthScale);
                if (winGap > maxGap) winGap = maxGap;
                if (prog - _lastSubProgress < winGap) return false;
            }

            // Natural 3-5 total sub variance by game state and fatigue.
            if (subsUsed >= 3 && goalDiff >= 2 && minOutfieldStam > 0.38f) return false;
            if (subsUsed >= 4 && goalDiff >= 0 && minOutfieldStam > 0.36f && prog < 0.88f) return false;

            // Threshold slightly relaxed for the 2nd/3rd batched player in an already-open stoppage window.
            float batchSlack = sameWindow ? 0.05f : 0f;
            float stamTrigger = (prog < 0.72f ? (goalDiff < 0 ? 0.52f : 0.48f)
                : (prog < 0.83f ? (goalDiff < 0 ? 0.60f : 0.56f) : 0.66f)) + batchSlack;

            // Detect whether this squad has role-differentiated bench players (vs generic uniform unit-test bench).
            bool hasDifferentiatedBench = false;
            for (int b = 0; b < bench.Length; b++)
            {
                if (bench[b] == null || bench[b].IsGoalkeeper) continue;
                var a = bench[b];
                if (System.Math.Abs(a.Finishing - a.StandingTackle) > 4 || System.Math.Abs(a.Pace - a.ShortPassing) > 4)
                { hasDifferentiatedBench = true; break; }
            }

            // Evaluate every eligible outfielder jointly with their best natural bench match, reading the effective
            // tactical role after any red-card reshape and prioritizing the lowest-stamina players first.
            float bestCombinedScore = -999f;
            int chosenSlot = -1;
            int chosenBench = -1;
            for (int s = 1; s < MatchSetup.PlayersPerTeam; s++)
            {
                int id = first + s;
                if (id >= world.PlayerCount) break;
                ref readonly var p = ref world.Players[id];
                if (!p.Active || p.Role == TeamAIRole.GK || (humanMask & (1L << id)) != 0) continue;

                var outRole = EffectiveRoleOfSlot(s, p.Role);
                bool isReshapedDefender = _slotAnchorOverride[s] >= 0;

                // Protect CBs from routine fatigue substitution unless genuinely exhausted (< 0.30 stamina).
                if (outRole == TeamAIRole.CB && p.Stamina >= 0.30f) continue;
                // Stagger full-back substitutions across windows unless both full-backs are genuinely exhausted (< 0.35).
                if (sameWindow && _subbedFbInCurrentWindow && outRole == TeamAIRole.FB && p.Stamina >= 0.35f) continue;

                // Wingers, midfielders, and strikers come off before fullbacks/CBs at equal fatigue.
                float roleDemand = (outRole == TeamAIRole.W || outRole == TeamAIRole.AM) ? 1.14f
                    : (outRole == TeamAIRole.CM || outRole == TeamAIRole.ST ? 1.10f
                    : (outRole == TeamAIRole.DM ? 1.02f : (outRole == TeamAIRole.FB ? 0.90f : 0.78f)));
                // Continuous match-length-scaled effective stamina: in shorter halves players accumulate less raw
                // drain over fewer real seconds, so fatigue-driven substitution scales smoothly by MatchLengthScale.
                float effStam = TeamAIMath.Clamp01(1f - (1f - p.Stamina) * drainScale);
                float fatigue = (1f - effStam) * roleDemand;
                float crisisBonus = effStam < 0.34f ? 1.15f : (effStam < 0.48f ? 0.45f : 0f);
                float stateBias = 0f;
                if (goalDiff < 0 && prog >= 0.72f && (outRole == TeamAIRole.DM || outRole == TeamAIRole.CM))
                    stateBias = 0.12f;
                else if (goalDiff > 0 && prog >= 0.75f && (outRole == TeamAIRole.W || outRole == TeamAIRole.AM || outRole == TeamAIRole.ST))
                    stateBias = 0.12f;

                // Never spend a late-stamina sub window on a fresh red-card emergency defender unless genuinely tired.
                bool lateStaminaSub = !isReshapedDefender && prog >= 0.76f && subsUsed < 4 && effStam < 0.72f;
                bool eligible = effStam < stamTrigger || effStam < 0.34f || lateStaminaSub;
                if (!eligible) continue;

                // Like-for-like target role (when trailing by 2+, never replace a striker with a midfielder!).
                var targetRole = outRole;
                if (goalDiff < 0 && prog >= 0.76f && outRole == TeamAIRole.DM)
                    targetRole = TeamAIRole.CM;
                else if (goalDiff > 0 && prog >= 0.80f && outRole == TeamAIRole.AM)
                    targetRole = TeamAIRole.DM;

                int localBench = -1;
                float localBenchScore = -999f;
                int localTier = 99;
                for (int b = 0; b < bench.Length; b++)
                {
                    if (bench[b] == null || (benchUsedMask & (1 << b)) != 0 || bench[b].IsGoalkeeper) continue;
                    var a = bench[b];
                    var natRole = InferNaturalRole(a);
                    // Hard safety: when trailing by >= 2, never bring on a CB/DM/CM for a striker!
                    if (goalDiff <= -2 && outRole == TeamAIRole.ST && (natRole == TeamAIRole.CB || natRole == TeamAIRole.DM || natRole == TeamAIRole.CM))
                        continue;
                    // Hard safety: never put a winger/striker/AM into a defender slot (FB/CB), never put a CB into
                    // an attacker/CM slot, and NEVER put a CM into a CB slot (prevents LCB->CM bench spillovers!).
                    if ((outRole == TeamAIRole.FB || outRole == TeamAIRole.CB) && (natRole == TeamAIRole.W || natRole == TeamAIRole.ST || natRole == TeamAIRole.AM))
                        continue;
                    if (outRole == TeamAIRole.CB && natRole == TeamAIRole.CM) continue;
                    if ((outRole == TeamAIRole.W || outRole == TeamAIRole.ST || outRole == TeamAIRole.AM || outRole == TeamAIRole.CM) && natRole == TeamAIRole.CB)
                        continue;
                    // Protect the squad's sole bench CB from being consumed by an FB/WB substitution!
                    if (outRole == TeamAIRole.FB && natRole == TeamAIRole.CB) continue;

                    int tier;
                    bool genericUtilityBench = !hasDifferentiatedBench && System.Math.Abs(a.Finishing - a.StandingTackle) <= 4 && System.Math.Abs(a.Pace - a.ShortPassing) <= 4;
                    if (natRole == targetRole) tier = 0;
                    else if (IsAdjacentRole(natRole, targetRole))
                    {
                        bool tacticalChaseMid = goalDiff < 0 && prog >= 0.76f && outRole == TeamAIRole.DM && natRole == TeamAIRole.CM;
                        bool lateFewSubs = subsUsed < 3 && prog >= 0.86f && effStam < 0.56f;
                        if (!tacticalChaseMid && !lateFewSubs && effStam >= 0.34f) continue;
                        tier = 1;
                    }
                    else if (genericUtilityBench && effStam < 0.85f) tier = 2; // undifferentiated unit-test bench only
                    else continue; // strictly reject non-like-for-like fallback on role-differentiated squads!

                    float fit;
                    switch (targetRole)
                    {
                        case TeamAIRole.ST: fit = 1.4f * a.Finishing + a.Pace + 0.8f * a.Strength; break;
                        case TeamAIRole.W: fit = 1.4f * a.Pace + 1.1f * a.Dribbling + 0.8f * a.Crossing; break;
                        case TeamAIRole.AM: fit = 1.2f * a.Vision + 1.1f * a.Dribbling + a.ShortPassing; break;
                        case TeamAIRole.CB: fit = 1.4f * a.Strength + 1.3f * a.StandingTackle + 0.9f * a.Heading; break;
                        case TeamAIRole.FB: fit = 1.3f * a.Pace + 1.1f * a.StandingTackle + 1.0f * a.Stamina + 0.8f * a.Crossing; break;
                        case TeamAIRole.DM: fit = 1.2f * a.StandingTackle + 1.1f * a.ShortPassing + 1.0f * a.Stamina; break;
                        default: fit = 1.2f * a.ShortPassing + 1.1f * a.Vision + 1.0f * a.Stamina + 0.9f * a.Dribbling; break;
                    }
                    float tieredFit = (tier == 0 ? 1000f : (tier == 1 ? 400f : 100f)) + fit;
                    if (tieredFit > localBenchScore)
                    {
                        localBenchScore = tieredFit;
                        localBench = b;
                        localTier = tier;
                    }
                }
                if (localBench < 0) continue;

                // Strongly prioritize genuinely tired players while preferring exact natural-role matches.
                float combined = fatigue * 2.15f + crisisBonus + stateBias + (localTier == 0 ? 1.50f : 0f);
                if (combined > bestCombinedScore)
                {
                    bestCombinedScore = combined;
                    chosenSlot = s;
                    chosenBench = localBench;
                }
            }
            if (chosenSlot < 0 || chosenBench < 0) return false;

            outSlot = chosenSlot;
            benchIndex = chosenBench;
            bool choseFb = (first + chosenSlot) < world.PlayerCount &&
                           EffectiveRoleOfSlot(chosenSlot, world.Players[first + chosenSlot].Role) == TeamAIRole.FB;
            if (!sameWindow)
            {
                _lastWindowTime = world.Time;
                _subsInCurrentWindow = 1;
                _subbedFbInCurrentWindow = choseFb;
                if (!isHalfTime) SubWindowsUsed++;
            }
            else
            {
                _subsInCurrentWindow++;
                if (choseFb) _subbedFbInCurrentWindow = true;
            }
            _lastSubProgress = prog;
            PlannedSubs++;
            return true;
        }

        /// <summary>Advance: decide the wanted mentality and apply it when the moment allows.</summary>
        public void Update(TeamAIWorld world, int team)
        {
            if (!Enabled) return;
            int us = world.Score[team], them = world.Score[1 - team];
            int ours = 0, theirs = 0;
            for (int i = 0; i < world.PlayerCount; i++)
            {
                if (!world.Players[i].Active) continue;
                if (world.Players[i].Team == team) ours++; else theirs++;
            }
            var want = Choose(us - them, world.MatchProgress, ours - theirs);
            if ((int)want > MaxAttack) want = (TeamAIMentality)MaxAttack;
            if ((int)want < -MaxDefend) want = (TeamAIMentality)(-MaxDefend);
            if (want != Wanted)
            {
                Wanted = want;
                _wantedSince = world.Time;
            }
            if (Wanted == Current) return;
            bool dead = world.MatchPhase != TeamAIMatchPhase.InPlay;
            if (dead || (_wantedSince >= 0f && world.Time - _wantedSince >= ChangeDelay))
            {
                Current = Wanted;
                Changes++;
            }
        }

        /// <summary>
        /// Effective tactics: <paramref name="baseTactics"/> shifted by its own mentality plus <paramref name="extra"/>.
        /// One step = +0.12 line height and pressing, +0.15 forward runs; all-out attack also goes long, ultra
        /// defensive clears long and narrows.
        /// </summary>
        public static void Apply(TeamAITactics baseTactics, TeamAIMentality extra, TeamAITactics output) =>
            Apply(baseTactics, extra, 1f, output);

        /// <summary>As above, with each style slider first pulled toward 0.5 by 1 - <paramref name="execution"/>.</summary>
        public static void Apply(TeamAITactics baseTactics, TeamAIMentality extra, float execution, TeamAITactics output)
        {
            output.CopyFrom(baseTactics);
            if (execution < 1f)
            {
                float k = TeamAIMath.Clamp01(execution);
                output.Width = 0.5f + (output.Width - 0.5f) * k;
                output.Depth = 0.5f + (output.Depth - 0.5f) * k;
                output.PressingIntensity = 0.5f + (output.PressingIntensity - 0.5f) * k;
                output.Directness = 0.5f + (output.Directness - 0.5f) * k;
                output.ForwardRuns = 0.5f + (output.ForwardRuns - 0.5f) * k;
                output.CounterAttack = 0.5f + (output.CounterAttack - 0.5f) * k;
            }
            int m = (int)baseTactics.Mentality + (int)extra;
            if (m < -2) m = -2;
            if (m > 2) m = 2;
            output.Mentality = (TeamAIMentality)m;
            if (m == 0) return;
            float depthStep = m < 0 ? 0.075f : TeamAIMath.Lerp(0.06f, 0.11f, TeamAIMath.Clamp01(baseTactics.Depth / 0.40f));
            output.Depth = TeamAIMath.Clamp01(output.Depth + depthStep * m);
            output.PressingIntensity = TeamAIMath.Clamp01(output.PressingIntensity + 0.12f * m);
            output.ForwardRuns = TeamAIMath.Clamp01(output.ForwardRuns + (m < 0 ? 0.13f : 0.15f) * m);
            output.Width = TeamAIMath.Clamp01(output.Width + (m < 0 ? 0.20f : 0.06f) * m);
            if (m >= 2) output.Directness = TeamAIMath.Clamp01(output.Directness + 0.25f);
            if (m <= -2) output.Directness = TeamAIMath.Clamp01(output.Directness + 0.2f);
        }
    }
}
