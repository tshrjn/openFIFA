namespace OpenFifa.Core
{
    /// <summary>
    /// Validated Core-owned scenario &amp; debug-capture builder so presentation/capture tools never mutate
    /// <see cref="MatchSimState"/> directly from outside <c>OpenFifa.Core</c>.
    /// </summary>
    public static class MatchScenarioBuilder
    {
        /// <summary>
        /// Sets up a legal penalty-kick restart state through the sim's own restart rules (11 m spot, defending
        /// keeper on the goal line, taker at the spot, all other players cleanly outside the penalty arc).
        /// </summary>
        public static void SetupPenaltyRestart(MatchSim sim, SimTeam attackingTeam)
        {
            if (sim == null) return;
            var s = sim.State;
            var pitch = sim.Config.Pitch;
            int sign = sim.AttackSign(attackingTeam);
            float spotZ = sign * (pitch.HalfLength - sim.Config.PenaltySpotDistance);
            SimVec3 spot = new SimVec3(0f, 0f, spotZ);

            s.Phase = SimMatchPhase.Stoppage;
            s.PendingRestart = RestartType.Penalty;
            s.RestartTeam = attackingTeam;
            s.RestartSpot = spot;
            s.PhaseEndTick = s.Tick + 1;
            s.Owner = -1;
            s.KeeperHolding = false;
            s.PassLive = false;
            s.ShotLive = false;

            // Advance one tick so MatchSim.Rules executes its authentic SetupPenalty positioning & invariants.
            var idle = new PlayerIntent[MatchSimState.PlayerCount];
            sim.Step(idle);
        }

        /// <summary>
        /// Sets up a legal attacking-third direct free kick (~22 m from goal) through the sim's own restart rules so
        /// <see cref="MatchSim"/> positions an authentic 9.15 m defensive wall and taker-to-goal sightline.
        /// </summary>
        public static void SetupAttackingDirectFreeKick(MatchSim sim, SimTeam attackingTeam)
        {
            if (sim == null) return;
            var s = sim.State;
            var pitch = sim.Config.Pitch;
            int sign = sim.AttackSign(attackingTeam);
            SimVec3 spot = new SimVec3(2.5f, 0f, sign * (pitch.HalfLength - 22.0f));

            s.Phase = SimMatchPhase.Stoppage;
            s.PendingRestart = RestartType.DirectFreeKick;
            s.RestartTeam = attackingTeam;
            s.RestartSpot = spot;
            s.PhaseEndTick = s.Tick + 1;
            s.Owner = -1;
            s.KeeperHolding = false;
            s.PassLive = false;
            s.ShotLive = false;

            var idle = new PlayerIntent[MatchSimState.PlayerCount];
            sim.Step(idle);
            // Position 3 attacking teammates on the edge of the penalty box / far post for direct & indirect FK options.
            int first = MatchSim.FirstId(attackingTeam);
            float boxEdgeZ = sign * (pitch.HalfLength - 16.0f);
            float farPostZ = sign * (pitch.HalfLength - 11.5f);
            int placed = 0;
            for (int id = first + 7; id < first + MatchSetup.PlayersPerTeam && placed < 3; id++)
            {
                if (id == s.RestartTakerId) continue;
                s.Players[id].Position = placed == 0
                    ? new SimVec3(-6.0f, 0f, boxEdgeZ)
                    : (placed == 1 ? new SimVec3(-1.5f, 0f, boxEdgeZ + sign * 1.2f) : new SimVec3(-8.5f, 0f, farPostZ));
                s.Players[id].Facing = sign > 0 ? 0f : SimMath.Pi;
                placed++;
            }
        }

        /// <summary>
        /// Sets up a legal corner-kick restart state through the sim's own restart rules (guaranteed fresh corner capture).
        /// </summary>
        public static void SetupCornerRestart(MatchSim sim, SimTeam attackingTeam)
        {
            if (sim == null) return;
            var s = sim.State;
            var pitch = sim.Config.Pitch;
            int sign = sim.AttackSign(attackingTeam);
            SimVec3 spot = new SimVec3(pitch.HalfWidth - 0.5f, 0f, sign * (pitch.HalfLength - 0.5f));

            s.Phase = SimMatchPhase.Stoppage;
            s.PendingRestart = RestartType.Corner;
            s.RestartTeam = attackingTeam;
            s.RestartSpot = spot;
            s.PhaseEndTick = s.Tick + 1;
            s.Owner = -1;
            s.KeeperHolding = false;
            s.PassLive = false;
            s.ShotLive = false;

            var idle = new PlayerIntent[MatchSimState.PlayerCount];
            sim.Step(idle);
        }

        /// <summary>
        /// Sets up a legal live diving-save shot sequence (striker firing to top corner, keeper positioned slightly
        /// off-center so lateral reach &gt; GkStandingReach guarantees a full-stretch diving save). Does NOT step raw sim
        /// internally when <paramref name="stepToSave"/> is false so callers can advance through SinglePlayerMatchSession
        /// and animate the live mid-air dive frame-by-frame.
        /// </summary>
        public static bool SetupDivingSaveMoment(MatchSim sim, bool stepToSave = true)
        {
            if (sim == null) return false;
            var s = sim.State;
            PlaceOrganicFormation(s);
            ClearLiveRestartFlags(s);
            s.Phase = SimMatchPhase.InPlay;
            s.Players[9].Position = new SimVec3(-0.5f, 0f, 34f);
            s.Players[9].Facing = 0f;
            s.Players[11].Position = new SimVec3(-0.65f, 0f, 51.0f);
            s.Players[11].Facing = SimMath.Pi;
            s.Players[11].Velocity = SimVec3.Zero;
            s.Owner = 9;
            s.PossessionTeam = SimTeam.Home;
            s.Ball = SimBall.AtRest(new SimVec3(-0.5f, 0.11f, 34.4f), sim.Config.Ball.Radius);

            if (!stepToSave) return true;

            var intents = new PlayerIntent[MatchSimState.PlayerCount];
            for (int i = 0; i < intents.Length; i++) intents[i] = PlayerIntent.Idle;
            SimVec3 aim = (new SimVec3(2.35f, 0f, 52.5f) - s.Players[9].Position).Flat.Normalized;
            intents[9] = PlayerIntent.Kick(IntentAction.FinesseShot, 0.68f, aim, -1, KickStyle.Default);
            for (int t = 0; t < 120; t++)
            {
                var ev = sim.Step(intents);
                intents[9] = PlayerIntent.Idle;
                for (int i = 0; i < ev.Count; i++)
                    if (ev[i].Type == MatchEventType.Save && ev[i].Value > sim.Config.Actions.GkStandingReach) return true;
            }
            return false;
        }

        /// <summary>
        /// Sets up a clean defender-vs-carrier tackling drill inside standing-tackle range for latency/harness tests.
        /// </summary>
        public static void SetupTackleDuel(MatchSim sim, int defenderId, int opponentCarrierId)
        {
            if (sim == null) return;
            var s = sim.State;
            PlaceOrganicFormation(s);
            ClearLiveRestartFlags(s);
            s.Phase = SimMatchPhase.InPlay;
            s.Players[defenderId].Position = new SimVec3(0f, 0f, 0f);
            s.Players[defenderId].Facing = 0f;
            s.Players[opponentCarrierId].Position = new SimVec3(0f, 0f, 1.25f);
            s.Players[opponentCarrierId].Facing = SimMath.Pi;
            s.Ball = SimBall.AtRest(new SimVec3(0f, 0f, 0.95f), sim.Config.Ball.Radius);
            s.Owner = opponentCarrierId;
            s.PossessionTeam = s.Players[opponentCarrierId].Team;
        }

        /// <summary>
        /// Sets up an open-play carrier with a clear lane for synthetic pass/shot frame-loop intent-to-event verification.
        /// </summary>
        public static void SetupOpenPlayCarrier(MatchSim sim, int carrierId, int receiverId)
        {
            if (sim == null) return;
            var s = sim.State;
            PlaceOrganicFormation(s);
            ClearLiveRestartFlags(s);
            s.Phase = SimMatchPhase.InPlay;
            s.Players[carrierId].Position = new SimVec3(0f, 0f, 20f);
            s.Players[carrierId].Facing = 0f;
            s.Players[receiverId].Position = new SimVec3(4.5f, 0f, 30f);
            s.Players[receiverId].Facing = SimMath.Pi;
            s.Ball = SimBall.AtRest(new SimVec3(0f, 0f, 20.4f), sim.Config.Ball.Radius);
            s.Owner = carrierId;
            s.PossessionTeam = s.Players[carrierId].Team;
        }

        private static void ClearLiveRestartFlags(MatchSimState s)
        {
            s.PendingRestart = RestartType.None;
            s.RestartTakerId = -1;
            s.PhaseEndTick = 0;
            s.KeeperHolding = false;
            s.PassLive = false;
            s.ShotLive = false;
            s.PenaltyKicker = -1;
            s.IndirectRestartLive = false;
        }

        private static void PlaceOrganicFormation(MatchSimState s)
        {
            // Natural 4-4-2 shapes shifted into open play so tactical radar & broadcast camera read authentically.
            float[] hx = { 0f, -18f, -7f, 7f, 18f, -20f, -8f, 8f, 20f, -6f, 6f };
            float[] hz = { -49f, -26f, -30f, -30f, -26f, -6f, -10f, -10f, -6f, 12f, 14f };
            float[] ax = { 0f, -17f, -6f, 6f, 17f, -19f, -7f, 7f, 19f, -5f, 5f };
            float[] az = { 49f, 34f, 37f, 37f, 34f, 18f, 16f, 16f, 18f, -2f, 0f };
            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                bool home = i < MatchSetup.PlayersPerTeam;
                int slot = home ? i : i - MatchSetup.PlayersPerTeam;
                s.Players[i].Position = new SimVec3(home ? hx[slot] : ax[slot], 0f, home ? hz[slot] : az[slot]);
                s.Players[i].Velocity = SimVec3.Zero;
                s.Players[i].Facing = home ? 0f : SimMath.Pi;
                s.Players[i].ActionState = SimPlayerActionState.Free;
                s.Players[i].ControlBlockedUntilTick = 0;
            }
        }
    }
}
