namespace OpenFifa.Core
{
    /// <summary>
    /// Team phase state machine (top AI layer). In possession: build-up, progression, final third.
    /// Out of possession: high press, mid block, low block. Transitions: counter-press after a loss,
    /// recovery when the counter-press is off or fails. Set pieces override everything.
    /// </summary>
    public sealed class TeamAIPhaseMachine
    {
        public TeamAIPhase Phase { get; private set; } = TeamAIPhase.MidBlock;
        /// <summary>Seconds spent in the current phase.</summary>
        public float TimeInPhase { get; private set; }
        public bool HasPossession { get; private set; }

        private const float Hysteresis = 0.03f;
        private float _counterPressStartDepth = -1f;
        /// <summary>Count of times an active counter-press was bypassed and aborted cleanly into Recovery/MidBlock.</summary>
        public int CounterPressBypasses { get; private set; }
        /// <summary>True briefly after a CounterPress bypass abort so the covering P2 stays assigned through the drop.</summary>
        public bool RecentBypassDrop => _bypassDropTimer > 0f;
        private float _bypassDropTimer;

        public void Reset(TeamAIPhase phase, bool hasPossession)
        {
            Phase = phase;
            HasPossession = hasPossession;
            TimeInPhase = 0f;
            _counterPressStartDepth = -1f;
            _bypassDropTimer = 0f;
        }

        /// <summary>Advance the machine (default 3 nearby teammates for backward-compatible callers/tests).</summary>
        public TeamAIPhase Update(float dt, TeamAITactics tactics, bool hasPossession, float ballDepth,
            float nearestToBall, TeamAIMatchPhase matchPhase, int restartTeam, int team) =>
            Update(dt, tactics, hasPossession, ballDepth, nearestToBall, nearestToBall + 2f, 3, matchPhase, restartTeam, team);

        /// <summary>Advance the machine (backward-compatible 9-arg overload).</summary>
        public TeamAIPhase Update(float dt, TeamAITactics tactics, bool hasPossession, float ballDepth,
            float nearestToBall, int teammatesNearBall, TeamAIMatchPhase matchPhase, int restartTeam, int team) =>
            Update(dt, tactics, hasPossession, ballDepth, nearestToBall, nearestToBall + 2f, teammatesNearBall, matchPhase, restartTeam, team);

        /// <summary>
        /// Advance the machine with situational high-turnover counter-press gating (requires pressing style,
        /// turnover in middle/attacking half, and tight 1st+2nd presser proximity) and press-bypass abort into MidBlock.
        /// </summary>
        public TeamAIPhase Update(float dt, TeamAITactics tactics, bool hasPossession, float ballDepth,
            float nearestToBall, float secondNearestToBall, int teammatesNearBall, TeamAIMatchPhase matchPhase, int restartTeam, int team)
        {
            TimeInPhase += dt;
            if (_bypassDropTimer > 0f) _bypassDropTimer = _bypassDropTimer > dt ? _bypassDropTimer - dt : 0f;

            if (matchPhase != TeamAIMatchPhase.InPlay && matchPhase != TeamAIMatchPhase.Stopped)
            {
                var sp = restartTeam == team ? TeamAIPhase.SetPieceFor : TeamAIPhase.SetPieceAgainst;
                HasPossession = restartTeam == team;
                Set(sp);
                return Phase;
            }

            bool wasInPossession = HasPossession;
            HasPossession = hasPossession;

            if (hasPossession)
            {
                if (!wasInPossession || !TeamAIFormationShape.InPossession(Phase) || Phase == TeamAIPhase.SetPieceFor)
                {
                    Set(InPossessionPhase(ballDepth, TeamAIPhase.Progression, true));
                }
                else
                {
                    Set(InPossessionPhase(ballDepth, Phase, false));
                }
                return Phase;
            }

            // Out of possession: continuous situational counter-press on high turnovers with local numerical support,
            // scaling height gate & duration smoothly with PressingIntensity (zero hard cliffs).
            if (wasInPossession || Phase == TeamAIPhase.SetPieceAgainst || Phase == TeamAIPhase.SetPieceFor)
            {
                // Continuous turnover-depth & proximity gate: triggers authentic high-volume counter-pressing (15-30/90
                // on HighPress/Possession) whenever a turnover occurs in the middle/attacking third with nearby support,
                // then aborts cleanly into Recovery/MidBlock on bypass (> 9 m line break) or after the 5 s window.
                float pInt = TeamAIMath.Clamp01(tactics.PressingIntensity);
                float pSq = pInt * pInt;
                float minTurnoverDepth = TeamAIMath.Lerp(0.86f, 0.45f, pSq);
                float maxFirstDist = TeamAIMath.Lerp(4.0f, 6.8f, pInt);
                float maxSecondDist = TeamAIMath.Lerp(6.2f, 10.6f, pInt);
                bool highTurnover = ballDepth >= minTurnoverDepth;
                bool hasNumbers = teammatesNearBall >= 2 && nearestToBall < maxFirstDist && secondNearestToBall < maxSecondDist;
                bool counterPress = highTurnover && hasNumbers && wasInPossession;
                if (counterPress) _counterPressStartDepth = ballDepth;
                Set(counterPress ? TeamAIPhase.CounterPress : TeamAIPhase.Recovery);
                return Phase;
            }

            if (Phase == TeamAIPhase.CounterPress)
            {
                // Bypass detector: if opponent breaks the first press line by > 8.5% pitch length (~8.9 m),
                // immediately abort counter-press and drop into compact Recovery -> MidBlock.
                bool bypassed = _counterPressStartDepth > 0f && ballDepth < _counterPressStartDepth - 0.085f;
                if (bypassed)
                {
                    CounterPressBypasses++;
                    _counterPressStartDepth = -1f;
                    _bypassDropTimer = 5.0f;
                    Set(TeamAIPhase.Recovery);
                    return Phase;
                }
                float window = 1.8f + 3.0f * TeamAIMath.Clamp01(tactics.PressingIntensity);
                if (TimeInPhase < window) return Phase;
                _counterPressStartDepth = -1f;
                Set(ballDepth < 0.5f ? TeamAIPhase.Recovery : SettledBlock(tactics, ballDepth, Phase, true));
                return Phase;
            }

            if (Phase == TeamAIPhase.Recovery)
            {
                if (TimeInPhase < 2.6f) return Phase;
                Set(SettledBlock(tactics, ballDepth, Phase, true));
                return Phase;
            }

            var nextSettled = SettledBlock(tactics, ballDepth, Phase, false);
            // Require the front press unit to actually be engaged near the ball (with hysteresis while already pressing
            // so a normal 14 m CB-to-CB build-up pass does not drop HighPress into a passive MidBlock!).
            float p1Max = Phase == TeamAIPhase.HighPress ? 20.0f : 15.0f;
            float p2Max = Phase == TeamAIPhase.HighPress ? 24.0f : 19.0f;
            if (nextSettled == TeamAIPhase.HighPress && (nearestToBall > p1Max || secondNearestToBall > p2Max))
                nextSettled = TeamAIPhase.MidBlock;
            Set(nextSettled);
            return Phase;
        }

        private void Set(TeamAIPhase p)
        {
            if (p == Phase) return;
            Phase = p;
            TimeInPhase = 0f;
        }

        private static TeamAIPhase InPossessionPhase(float ballDepth, TeamAIPhase current, bool fresh)
        {
            float h = fresh ? 0f : Hysteresis;
            // Thresholds: build-up below 0.36, final third above 0.66.
            switch (current)
            {
                case TeamAIPhase.BuildUp:
                    if (ballDepth > 0.66f + h) return TeamAIPhase.FinalThird;
                    if (ballDepth > 0.36f + h) return TeamAIPhase.Progression;
                    return TeamAIPhase.BuildUp;
                case TeamAIPhase.FinalThird:
                    if (ballDepth < 0.36f - h) return TeamAIPhase.BuildUp;
                    if (ballDepth < 0.66f - h) return TeamAIPhase.Progression;
                    return TeamAIPhase.FinalThird;
                default:
                    if (ballDepth > 0.66f + h) return TeamAIPhase.FinalThird;
                    if (ballDepth < 0.36f - h) return TeamAIPhase.BuildUp;
                    return TeamAIPhase.Progression;
            }
        }

        /// <summary>Settled out-of-possession block chosen from ball depth and pressing intensity.</summary>
        public static TeamAIPhase SettledBlock(TeamAITactics tactics, float ballDepth, TeamAIPhase current, bool fresh)
        {
            float h = fresh ? 0f : Hysteresis;
            // Smooth continuous pressing line driven by PressingIntensity and Depth (zero threshold cliffs):
            // at low pressDrive, pressLine rises past 1.0 so passive low-blocks never falsely enter HighPress.
            float pressDrive = 0.74f * tactics.PressingIntensity + 0.26f * tactics.Depth;
            float pressLine = TeamAIMath.Lerp(1.18f, 0.44f, pressDrive);
            // Low-block threshold scales smoothly so Park-The-Bus & CounterAttack defend in compact LowBlock (~26 m)
            // without pinning so deep inside their own third that they invite speculative edge-of-box shots.
            float lowDrive = 0.65f * tactics.Depth + 0.35f * tactics.PressingIntensity;
            float lowLine = TeamAIMath.Lerp(0.54f, 0.22f, lowDrive);

            float enter = current == TeamAIPhase.HighPress ? pressLine - h : pressLine + h;
            if (ballDepth > enter) return TeamAIPhase.HighPress;
            float lowEnter = current == TeamAIPhase.LowBlock ? lowLine + h : lowLine - h;
            if (ballDepth < lowEnter) return TeamAIPhase.LowBlock;
            return TeamAIPhase.MidBlock;
        }
    }
}
