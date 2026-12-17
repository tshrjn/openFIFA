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

        private float _wantedSince = -1f;
        private float _lastSubProgress = -1f;

        public void Reset()
        {
            Current = TeamAIMentality.Balanced;
            Wanted = TeamAIMentality.Balanced;
            _wantedSince = -1f;
            _lastSubProgress = -1f;
            Changes = 0;
            PlannedSubs = 0;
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

        /// <summary>
        /// Deterministic, zero-allocation Premier League substitution planner. Triggers 3-5 like-for-like or
        /// score-driven tactical substitutions between minutes 55' and 87' (MatchProgress 0.60..0.96) at stoppages
        /// (or urgent fatigue windows), prioritizing the most fatigued high-workrate outfielder and matching to the
        /// best available outfield bench player (never subbing a GK onto outfield).
        /// </summary>
        public bool PlanSubstitution(TeamAIWorld world, int team, SimPlayerAttributes[] bench, int benchUsedMask,
            int subsUsed, long humanMask, out int outSlot, out int benchIndex)
        {
            outSlot = -1;
            benchIndex = -1;
            if (!Enabled || bench == null || bench.Length == 0 || subsUsed >= MatchSetup.MaxSubstitutions) return false;
            float prog = world.MatchProgress;
            if (prog < 0.50f || prog > 0.97f) return false;

            int goalDiff = world.Score[team] - world.Score[1 - team];
            int first = team * MatchSetup.PlayersPerTeam;

            // Compute genuine team fatigue urgency from the most exhausted active outfielder (drives organic,
            // non-synchronized substitution timing — high-tempo sides naturally sub earlier than low blocks!).
            float minOutfieldStam = 1f;
            for (int s = 1; s < MatchSetup.PlayersPerTeam; s++)
            {
                int id = first + s;
                if (id < world.PlayerCount && world.Players[id].Active && world.Players[id].Role != TeamAIRole.GK)
                    if (world.Players[id].Stamina < minOutfieldStam) minOutfieldStam = world.Players[id].Stamina;
            }

            // Organic PL substitution window: 54'-88' (0.60..0.97) on full 90-min matches, allowing earlier crisis sub
            // ONLY if an outfielder drops below 0.35 stamina (eliminates artificial 45'-50' halftime pileups!).
            float minWindow = world.MatchLengthScale < 0.99f ? 0.54f : 0.60f;
            if (prog < minWindow && minOutfieldStam >= 0.35f) return false;

            // Dynamic spacing between subs driven by player fatigue & score state (never a shared fixed timer).
            float fatigueUrgency = TeamAIMath.Clamp01((0.54f - minOutfieldStam) / 0.22f);
            float baseGap = goalDiff < 0 ? 0.060f : (goalDiff > 0 ? 0.095f : 0.082f);
            float minGap = TeamAIMath.Lerp(baseGap, 0.042f, fatigueUrgency) + (team == 1 ? 0.013f : 0f);
            if (subsUsed < 3 && prog >= 0.72f && minGap > 0.055f) minGap = 0.055f;
            if (world.MatchLengthScale < 0.99f && subsUsed < 3 && minGap > 0.035f) minGap = 0.035f;
            if (_lastSubProgress >= 0f && prog - _lastSubProgress < minGap) return false;

            // Natural 3-5 sub variance by game state and fatigue: comfortable/leading/low-tempo sides stop at 3-4,
            // while trailing or high-intensity pressing sides use 4-5.
            if (subsUsed >= 3 && goalDiff >= 1 && minOutfieldStam > 0.40f) return false;
            if (subsUsed >= 3 && goalDiff == 0 && minOutfieldStam > 0.48f && prog < 0.88f) return false;
            if (subsUsed >= 4 && goalDiff >= 0 && minOutfieldStam > 0.38f && prog < 0.92f) return false;

            // Genuine per-player fatigue threshold: early subs (< 68') ONLY fire when a player genuinely drops below
            // 0.46 stamina (or crisis < 0.35 before 54').
            float stamTrigger = prog < 0.72f ? (goalDiff < 0 ? 0.49f : 0.45f)
                : (prog < 0.83f ? (goalDiff < 0 ? 0.58f : 0.54f) : 0.64f);

            // 1. Pick the most genuinely fatigued outfielder relative to role workrate demand, with unconditional
            // priority for anyone below 0.34 stamina (never leave an exhausted CB/FB/ST on the pitch!) and late
            // tactical score-driven selection (chasing -> pull tired DM/FB for attacker; protecting -> pull tired W/ST for defender).
            float bestScore = -999f;
            int bestSimId = -1;
            for (int s = 1; s < MatchSetup.PlayersPerTeam; s++)
            {
                int id = first + s;
                if (id >= world.PlayerCount) break;
                ref readonly var p = ref world.Players[id];
                if (!p.Active || p.Role == TeamAIRole.GK || (humanMask & (1L << id)) != 0) continue;

                float roleDemand = (p.Role == TeamAIRole.W || p.Role == TeamAIRole.CM || p.Role == TeamAIRole.AM) ? 1.06f
                    : (p.Role == TeamAIRole.FB || p.Role == TeamAIRole.DM ? 1.04f : (p.Role == TeamAIRole.ST ? 1.02f : 0.96f));
                float fatigue = (1f - p.Stamina) * roleDemand;
                float crisisBonus = p.Stamina < 0.34f ? 0.60f : 0f;
                float stateBias = 0f;
                if (goalDiff < 0 && prog >= 0.75f && (p.Role == TeamAIRole.DM || p.Role == TeamAIRole.FB || p.Role == TeamAIRole.CM))
                    stateBias = 0.08f; // chase the game: sacrifice a tired defensive/holding player for attacking thrust
                else if (goalDiff > 0 && prog >= 0.78f && (p.Role == TeamAIRole.W || p.Role == TeamAIRole.AM || p.Role == TeamAIRole.ST))
                    stateBias = 0.08f; // lock down a lead: sacrifice a tired attacker for defensive legs

                float score = fatigue * 1.40f + crisisBonus + stateBias;
                bool shortMatchSubFallback = world.MatchLengthScale < 0.99f && prog >= 0.56f && subsUsed < 3 && p.Stamina < 0.90f;
                bool fullMatchSubFallback = prog >= 0.78f && subsUsed < 3 && p.Stamina < 0.58f;
                bool eligible = p.Stamina < stamTrigger || p.Stamina < 0.35f || shortMatchSubFallback || fullMatchSubFallback;
                if (eligible && score > bestScore)
                {
                    bestScore = score;
                    bestSimId = id;
                    outSlot = s;
                }
            }
            if (outSlot < 0 || bestSimId < 0) return false;

            // 2. Match to best available outfield bench player: like-for-like by default, or genuine tactical
            // attack/defence shift late when chasing/protecting a scoreline!
            var outRole = world.Players[bestSimId].Role;
            var targetRole = outRole;
            if (goalDiff < 0 && prog >= 0.75f && (outRole == TeamAIRole.DM || outRole == TeamAIRole.FB || outRole == TeamAIRole.CM))
                targetRole = outRole == TeamAIRole.FB ? TeamAIRole.W : TeamAIRole.ST;
            else if (goalDiff > 0 && prog >= 0.78f && (outRole == TeamAIRole.W || outRole == TeamAIRole.AM || outRole == TeamAIRole.ST))
                targetRole = outRole == TeamAIRole.ST ? TeamAIRole.DM : TeamAIRole.CB;

            float bestBenchScore = -999f;
            for (int b = 0; b < bench.Length; b++)
            {
                if (bench[b] == null || (benchUsedMask & (1 << b)) != 0) continue;
                if (bench[b].IsGoalkeeper) continue;
                var a = bench[b];
                float fit;
                switch (targetRole)
                {
                    case TeamAIRole.ST:
                        fit = 1.4f * a.Finishing + a.Pace + 0.8f * a.Strength + (goalDiff < 0 ? 15f : 0f);
                        break;
                    case TeamAIRole.W:
                        fit = 1.4f * a.Pace + 1.1f * a.Dribbling + 0.8f * a.Crossing + (goalDiff < 0 ? 12f : 0f);
                        break;
                    case TeamAIRole.AM:
                        fit = 1.2f * a.Vision + 1.1f * a.Dribbling + a.ShortPassing + (goalDiff < 0 ? 10f : 0f);
                        break;
                    case TeamAIRole.CB:
                        fit = 1.4f * a.Strength + 1.3f * a.StandingTackle + 0.9f * a.Heading + (goalDiff > 0 ? 12f : 0f);
                        break;
                    case TeamAIRole.FB:
                        fit = 1.3f * a.Pace + 1.1f * a.StandingTackle + 1.0f * a.Stamina + 0.8f * a.Crossing;
                        break;
                    case TeamAIRole.DM:
                        fit = 1.2f * a.StandingTackle + 1.1f * a.ShortPassing + 1.0f * a.Stamina + (goalDiff > 0 ? 12f : 0f);
                        break;
                    default:
                        fit = 1.2f * a.ShortPassing + 1.1f * a.Vision + 1.0f * a.Stamina + 0.9f * a.Dribbling;
                        break;
                }
                if (fit > bestBenchScore)
                {
                    bestBenchScore = fit;
                    benchIndex = b;
                }
            }
            if (benchIndex < 0) { outSlot = -1; return false; }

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
            float depthStep = TeamAIMath.Lerp(0.06f, 0.11f, TeamAIMath.Clamp01(baseTactics.Depth / 0.40f));
            output.Depth = TeamAIMath.Clamp01(output.Depth + depthStep * m);
            output.PressingIntensity = TeamAIMath.Clamp01(output.PressingIntensity + 0.12f * m);
            output.ForwardRuns = TeamAIMath.Clamp01(output.ForwardRuns + 0.15f * m);
            output.Width = TeamAIMath.Clamp01(output.Width + (m < 0 ? 0.24f : 0.06f) * m);
            if (m >= 2) output.Directness = TeamAIMath.Clamp01(output.Directness + 0.25f);
            if (m <= -2) output.Directness = TeamAIMath.Clamp01(output.Directness + 0.2f);
        }
    }
}
