using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenFifa.Core;

namespace OpenFifa.Tests.Editor.Integration
{
    [TestFixture]
    [Category("FID_INTEGRATION")]
    public class MatchTacticsAndSubsIntegrationTests
    {
        private sealed class FixedInputSource : IHumanInputSource
        {
            public ControlIntent NextIntent;
            public ControlIntent Read(SinglePlayerMatchSession session, HumanSlot slot, in ControlContext ctx)
            {
                var c = NextIntent;
                NextIntent = default;
                return c;
            }
        }

        private static IReadOnlyList<RosterClub> LoadClubs()
        {
            var problems = new List<string>();
            var leagues = RosterMatchBuilder.LoadLeagues(RosterTestData.StreamingAssets, null, problems);
            Assert.AreEqual(0, problems.Count, string.Join("; ", problems));
            return leagues[0].Clubs;
        }

        [Test]
        public void RosterMatchBuilder_BuildMatchPlan_PopulatesBenchAndSupportsCustomFormationAndXI()
        {
            var clubs = LoadClubs();
            var home = clubs[0];
            var away = clubs[1];

            int[] customIndices = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 };
            var plan = RosterMatchBuilder.BuildMatchPlan(home, away, 42UL,
                homeFormation: TeamAIFormation.F352, homeStarterIndices: customIndices,
                awayFormation: TeamAIFormation.F4231);

            Assert.AreEqual(TeamAIFormation.F352, plan.HomeSheet.FormationTemplate);
            Assert.AreEqual(TeamAIFormation.F352, plan.HomeSheet.Tactics.Formation);
            Assert.AreEqual(TeamAIFormation.F4231, plan.AwaySheet.FormationTemplate);
            Assert.AreEqual(MatchSetup.MaxBenchPlayers, plan.HomeBench.Length);
            Assert.AreEqual(MatchSetup.MaxBenchPlayers, plan.AwayBench.Length);
            Assert.AreEqual(MatchSetup.MaxBenchPlayers, plan.HomeBenchRoster.Length);
            Assert.AreEqual(MatchSetup.MaxBenchPlayers, plan.AwayBenchRoster.Length);
            Assert.AreSame(plan.HomeBench, plan.Setup.HomeBench);

            for (int s = 0; s < MatchSetup.PlayersPerTeam; s++)
                Assert.AreEqual(home.Players[s].Id, plan.HomeSheet.Starters[s].Id);

            // No bench player duplicates a starter
            var starterIds = new HashSet<string>();
            foreach (var p in plan.HomeSheet.Starters) starterIds.Add(p.Id);
            foreach (var b in plan.HomeBenchRoster) Assert.IsFalse(starterIds.Contains(b.Id));

            // Swap helpers
            string beforeStarterId = plan.HomeSheet.Starters[9].Id;
            string beforeBenchId = plan.HomeBenchRoster[1].Id;
            RosterMatchBuilder.SwapStarterWithBench(plan.HomeSheet, 9, 1);
            Assert.AreEqual(beforeBenchId, plan.HomeSheet.Starters[9].Id);
            Assert.AreEqual(beforeStarterId, plan.HomeSheet.Bench[1].Id);
        }

        [Test]
        public void SimTeamAIAdapter_SetFormation_UpdatesRolesAndWorldWithoutAllocation()
        {
            var sim = new MatchSim(new MatchSimConfig(), MatchSetup.CreateDefault(3));
            var adapter = new SimTeamAIAdapter(sim);

            // Warm up
            adapter.SetFormation(0, TeamAIFormation.F352);

            long before = GC.GetAllocatedBytesForCurrentThread();
            adapter.SetFormation(0, TeamAIFormation.F4231);
            adapter.SetFormation(0, TeamAIFormation.F532);
            adapter.SetFormation(1, TeamAIFormation.F343);
            long alloc = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.AreEqual(0L, alloc, "SetFormation must allocate 0 bytes");
            Assert.AreEqual(TeamAIFormation.F532, adapter.HomeTactics.Formation);
            Assert.AreEqual(TeamAIFormation.F343, adapter.AwayTactics.Formation);

            // Verify 3 CBs in 5-3-2 for Home and World matches SlotOfPlayer/RoleOfPlayer
            int cbs = 0;
            var seenSlots = new HashSet<int>();
            for (int id = 0; id < MatchSetup.PlayersPerTeam; id++)
            {
                Assert.IsTrue(seenSlots.Add(adapter.SlotOfPlayer[id]));
                Assert.AreEqual(adapter.SlotOfPlayer[id], adapter.World.Players[id].FormationSlot);
                Assert.AreEqual(adapter.RoleOfPlayer[id], adapter.World.Players[id].Role);
                if (adapter.RoleOfPlayer[id] == TeamAIRole.CB) cbs++;
            }
            Assert.AreEqual(3, cbs);
        }

        [Test]
        public void Session_ApplyQuickTacticAndControlIntentTactic_UpdatesBrainTacticsAndToast()
        {
            var session = new SinglePlayerMatchSession(new SinglePlayerMatchOptions { Seed = 11 });
            var input = new FixedInputSource();
            var brain = session.Director.Brains[0];
            float initPress = brain.Tactics.PressingIntensity;
            float initDepth = brain.Tactics.Depth;
            float initRuns = brain.Tactics.ForwardRuns;

            // Via ControlIntent.Tactic in StepOnce
            input.NextIntent = new ControlIntent { Tactic = TacticCommand.TeamPress };
            session.StepOnce(input);
            Assert.Greater(brain.Tactics.PressingIntensity, initPress);
            Assert.AreEqual("Team Press", session.QuickTacticToast);

            input.NextIntent = new ControlIntent { Tactic = TacticCommand.OffsideTrap };
            session.StepOnce(input);
            Assert.Greater(brain.Tactics.Depth, initDepth);
            Assert.IsTrue(session.OffsideTrapActive);
            Assert.AreEqual("Offside Trap", session.QuickTacticToast);

            session.ApplyQuickTactic(TacticCommand.ExtraStriker);
            Assert.Greater(brain.Tactics.ForwardRuns, initRuns);
            Assert.AreEqual("Extra Striker", session.QuickTacticToast);

            session.ApplyQuickTactic(TacticCommand.MentalityAttacking);
            Assert.AreEqual(TeamAIMentality.Attacking, brain.Tactics.Mentality);
            Assert.AreEqual("Attacking", session.QuickTacticToast);

            session.ApplyQuickTactic(TacticCommand.MentalityDefensive);
            Assert.AreEqual(TeamAIMentality.Defensive, brain.Tactics.Mentality);
            Assert.AreEqual("Defensive", session.QuickTacticToast);

            session.ApplyQuickTactic(TacticCommand.MentalityBalanced);
            Assert.AreEqual(TeamAIMentality.Balanced, brain.Tactics.Mentality);
            Assert.AreEqual("Balanced", session.QuickTacticToast);

            session.ApplyQuickTactic(TacticCommand.Substitution);
            Assert.IsTrue(session.PendingQuickSubRequest);
            session.ClearQuickSubRequest();
            Assert.IsFalse(session.PendingQuickSubRequest);

            // Toast expires after QuickTacticToastDuration
            for (int i = 0; i < 240; i++) session.StepOnce(input);
            Assert.IsNull(session.QuickTacticToast);
        }

        [Test]
        public void Session_SetUserFormation_SetUserTactics_And_SubstitutePlayer_WorkCleanly()
        {
            var clubs = LoadClubs();
            var plan = RosterMatchBuilder.BuildMatchPlan(clubs[0], clubs[1], 19UL);
            var session = new SinglePlayerMatchSession(new SinglePlayerMatchOptions
            {
                MatchPlan = plan,
                Level = TeamAIDifficultyLevel.Professional,
                Config = new MatchSimConfig { HalfDurationSeconds = 5f, HoldAtHalfTime = true },
            });

            session.SetUserFormation(0, TeamAIFormation.F41212);
            Assert.AreEqual(TeamAIFormation.F41212, session.AI.HomeTactics.Formation);
            Assert.AreEqual(TeamAIFormation.F41212, session.Director.Brains[0].Tactics.Formation);

            var custom = TeamAITactics.FromStyle(TeamAIStyle.HighPress, TeamAIFormation.F343);
            session.SetUserTactics(0, custom);
            Assert.AreEqual(TeamAIFormation.F343, session.AI.HomeTactics.Formation);
            Assert.AreEqual(TeamAIStyle.HighPress, session.Director.Brains[0].Tactics.Style);

            string subName = plan.HomeBenchNames[1];
            string subId = plan.HomeBenchIds[1];
            session.Sim.State.Players[9].Stamina = 0.25f;

            Assert.IsTrue(session.SubstitutePlayer(0, 9, 1));
            Assert.AreEqual(1.0f, session.Sim.State.Players[9].Stamina, 1e-5f);
            Assert.AreEqual(1, session.Stats.SubstitutedPlayers.Count);
            Assert.AreEqual(subName, session.Stats.GetPlayerStats(9).PlayerName);
            Assert.AreEqual(subId, session.Stats.GetPlayerStats(9).RosterId);

            // Play to half time -> holds until ResumeSecondHalf()
            var bot = new ScriptedGamepadBot();
            for (int i = 0; i < 1000 && session.Sim.Phase != SimMatchPhase.HalfTime; i++)
                session.StepOnce(bot);
            Assert.AreEqual(SimMatchPhase.HalfTime, session.Sim.Phase);
            for (int i = 0; i < 120; i++) session.StepOnce(bot);
            Assert.AreEqual(SimMatchPhase.HalfTime, session.Sim.Phase);

            Assert.IsTrue(session.ResumeSecondHalf());
            Assert.AreEqual(2, session.Sim.State.Half);
            Assert.AreEqual(SimMatchPhase.AwaitingRestart, session.Sim.Phase);
        }

        [Test]
        public void MatchKitSelection_SlotOverrides_ForceKitSlotsAndKeepAutoContrastWhenNull()
        {
            var data = new KitLibraryData
            {
                DefaultHomeTeamId = "blues",
                DefaultAwayTeamId = "reds",
                Teams = new List<KitTeamData>
                {
                    new KitTeamData { Id = "blues", Name = "Blues", Initials = "BL" },
                    new KitTeamData { Id = "reds", Name = "Reds", Initials = "RD" },
                },
                Kits = new List<KitDefinitionData>
                {
                    new KitDefinitionData { Id = "blues-home", TeamId = "blues", Variant = "Home", PrimaryColor = "#1F4FC9", ShortsColor = "#1F4FC9" },
                    new KitDefinitionData { Id = "blues-away", TeamId = "blues", Variant = "Away", PrimaryColor = "#FFFFFF", ShortsColor = "#FFFFFF" },
                    new KitDefinitionData { Id = "blues-third", TeamId = "blues", Variant = "Third", PrimaryColor = "#F2C230", ShortsColor = "#111111" },
                    new KitDefinitionData { Id = "reds-home", TeamId = "reds", Variant = "Home", PrimaryColor = "#C8182B", ShortsColor = "#C8182B" },
                    new KitDefinitionData { Id = "reds-away", TeamId = "reds", Variant = "Away", PrimaryColor = "#14213D", ShortsColor = "#14213D" },
                    new KitDefinitionData { Id = "reds-third", TeamId = "reds", Variant = "Third", PrimaryColor = "#2ECC71", ShortsColor = "#2ECC71" },
                },
            };
            var logic = new KitLibraryLogic(data);

            // Auto-contrast (null overrides)
            var autoSel = MatchKitSelection.ResolveWithOverrides(logic, "blues", "reds");
            Assert.IsNull(autoSel.HomeKitSlotOverride);
            Assert.IsNull(autoSel.AwayKitSlotOverride);
            Assert.AreEqual(KitVariant.Home, autoSel.HomeVariant);
            Assert.AreEqual(KitVariant.Home, autoSel.AwayVariant);

            // Force Home = third, Away = third
            var forced = MatchKitSelection.ResolveWithOverrides(logic, "blues", "reds", "third", "Third");
            Assert.AreEqual("third", forced.HomeKitSlotOverride);
            Assert.AreEqual("third", forced.AwayKitSlotOverride);
            Assert.AreEqual(KitVariant.Third, forced.HomeVariant);
            Assert.AreEqual("blues-third", forced.HomeKit.Id);
            Assert.AreEqual(KitVariant.Third, forced.AwayVariant);
            Assert.AreEqual("reds-third", forced.AwayKit.Id);

            // Force Home = away (#FFFFFF), leave Away auto -> Away picks non-clashing home (#C8182B)
            var homeForcedOnly = MatchKitSelection.ResolveWithOverrides(logic, "blues", "reds", "away", null);
            Assert.AreEqual(KitVariant.Away, homeForcedOnly.HomeVariant);
            Assert.AreEqual("blues-away", homeForcedOnly.HomeKit.Id);
            Assert.IsNull(homeForcedOnly.AwayKitSlotOverride);
            Assert.IsNotNull(homeForcedOnly.AwayKit);
            Assert.IsNotNull(homeForcedOnly.HomeKeeperKit);
            Assert.IsNotNull(homeForcedOnly.AwayKeeperKit);
        }
    }
}
