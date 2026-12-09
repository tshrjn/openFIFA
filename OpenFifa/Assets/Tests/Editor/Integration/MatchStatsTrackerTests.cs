using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenFifa.Core;

namespace OpenFifa.Tests.Editor.Integration
{
    [TestFixture]
    [Category("FID_INTEGRATION")]
    public class MatchStatsTrackerTests
    {
        private static MatchSim NewSim(ulong seed = 1, float halfSeconds = 360f)
        {
            var cfg = new MatchSimConfig { HalfDurationSeconds = halfSeconds };
            var setup = MatchSetup.CreateDefault(seed);
            setup.HomeBench = MatchSetup.CreateDefaultBench(7);
            setup.AwayBench = MatchSetup.CreateDefaultBench(7);
            return new MatchSim(cfg, setup);
        }

        [Test]
        public void Observe_TeamAndPlayerEvents_TracksAllTotalsTimelinesAndRatings()
        {
            var sim = NewSim();
            sim.State.Phase = SimMatchPhase.InPlay;
            sim.State.Half = 1;
            sim.State.Clock = 120f; // minute 16
            var names = new string[MatchSimState.PlayerCount];
            var ids = new string[MatchSimState.PlayerCount];
            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                names[i] = "Player" + i;
                ids[i] = "id-" + i;
            }
            var tracker = new MatchStatsTracker(names, ids);

            var events = new List<MatchEvent>
            {
                // Home pass completed by 6 -> 9
                new MatchEvent { Type = MatchEventType.Pass, PlayerId = 6, OtherPlayerId = 9, Team = SimTeam.Home, Half = 1, Time = 100f, Tick = 10 },
                new MatchEvent { Type = MatchEventType.PassCompleted, PlayerId = 9, OtherPlayerId = 6, Team = SimTeam.Home, Half = 1, Time = 101f, Tick = 20 },
                // Skill move started and completed
                new MatchEvent { Type = MatchEventType.SkillMove, PlayerId = 9, Team = SimTeam.Home, Half = 1, Time = 105f, Tick = 30 },
                new MatchEvent { Type = MatchEventType.DribbleTouch, PlayerId = 9, Team = SimTeam.Home, Half = 1, Time = 106f, Tick = 40 },
                // Big chance shot (xG 0.42 >= 0.30) saved by Away GK 11
                new MatchEvent { Type = MatchEventType.Shot, PlayerId = 9, Team = SimTeam.Home, Value = 0.42f, Speed = 26f, Half = 1, Time = 108f, Tick = 50 },
                new MatchEvent { Type = MatchEventType.Save, PlayerId = 11, OtherPlayerId = 9, Team = SimTeam.Away, Half = 1, Time = 109f, Tick = 55 },
                // Corner for Home
                new MatchEvent { Type = MatchEventType.Corner, Team = SimTeam.Home, Half = 1, Time = 110f, Tick = 60 },
                // Home big chance shot scored by 9 assisted by 10
                new MatchEvent { Type = MatchEventType.Shot, PlayerId = 9, Team = SimTeam.Home, Value = 0.55f, Speed = 28f, Half = 1, Time = 119f, Tick = 70 },
                new MatchEvent { Type = MatchEventType.Goal, PlayerId = 9, OtherPlayerId = 10, Team = SimTeam.Home, Speed = 27f, Detail = 0, Half = 1, Time = 120f, Tick = 75 },
                // Away tackle, interception, foul, offside, yellow card, red card
                new MatchEvent { Type = MatchEventType.Tackle, PlayerId = 14, OtherPlayerId = 9, Team = SimTeam.Away, Detail = 1, Half = 1, Time = 130f, Tick = 80 },
                new MatchEvent { Type = MatchEventType.Tackle, PlayerId = 14, OtherPlayerId = 10, Team = SimTeam.Away, Detail = 0, Half = 1, Time = 131f, Tick = 85 },
                new MatchEvent { Type = MatchEventType.Interception, PlayerId = 15, OtherPlayerId = 6, Team = SimTeam.Away, Half = 1, Time = 132f, Tick = 90 },
                new MatchEvent { Type = MatchEventType.Foul, PlayerId = 13, OtherPlayerId = 9, Team = SimTeam.Away, Detail = 1, Half = 1, Time = 133f, Tick = 95 },
                new MatchEvent { Type = MatchEventType.YellowCard, PlayerId = 13, OtherPlayerId = 9, Team = SimTeam.Away, Detail = 1, Half = 1, Time = 133f, Tick = 95 },
                new MatchEvent { Type = MatchEventType.RedCard, PlayerId = 13, OtherPlayerId = 9, Team = SimTeam.Away, Half = 1, Time = 150f, Tick = 100 },
                new MatchEvent { Type = MatchEventType.Offside, PlayerId = 19, OtherPlayerId = 18, Team = SimTeam.Away, Half = 1, Time = 160f, Tick = 110 },
            };

            tracker.Observe(sim, events);

            var h = tracker.Home;
            var a = tracker.Away;
            Assert.AreEqual(1, h.Goals);
            Assert.AreEqual(2, h.Shots);
            Assert.AreEqual(2, h.ShotsOnTarget);
            Assert.AreEqual(0.97f, h.ExpectedGoals, 1e-4f);
            Assert.AreEqual(2, h.BigChances);
            Assert.AreEqual(1, h.Passes);
            Assert.AreEqual(1, h.PassesCompleted);
            Assert.AreEqual(100f, h.PassAccuracyPercent, 1e-3f);
            Assert.AreEqual(1, h.Corners);
            Assert.AreEqual(1, h.SkillMovesCompleted);

            Assert.AreEqual(1, a.Saves);
            Assert.AreEqual(2, a.TacklesAttempted);
            Assert.AreEqual(1, a.TacklesWon);
            Assert.AreEqual(1, a.Interceptions);
            Assert.AreEqual(1, a.Fouls);
            Assert.AreEqual(1, a.YellowCards);
            Assert.AreEqual(1, a.RedCards);
            Assert.AreEqual(1, a.Offsides);

            // Goal timeline
            Assert.AreEqual(1, tracker.GoalTimeline.Count);
            var g = tracker.GoalTimeline[0];
            Assert.AreEqual(SimTeam.Home, g.Team);
            Assert.AreEqual(9, g.ScorerId);
            Assert.AreEqual(10, g.AssistId);
            Assert.AreEqual(16, g.Minute);
            Assert.IsFalse(g.IsOwnGoal);
            Assert.AreEqual(0.55f, g.XG, 1e-4f);
            Assert.AreEqual(27f, g.ShotSpeed, 1e-4f);

            // Card timeline
            Assert.AreEqual(2, tracker.CardTimeline.Count);
            Assert.AreEqual(13, tracker.CardTimeline[0].PlayerId);
            Assert.IsFalse(tracker.CardTimeline[0].IsRed);
            Assert.AreEqual(13, tracker.CardTimeline[1].PlayerId);
            Assert.IsTrue(tracker.CardTimeline[1].IsRed);

            // PassCompleted credits passer (6), NOT receiver (9)
            var p6 = tracker.GetPlayerStats(6);
            var p9 = tracker.GetPlayerStats(9);
            var p10 = tracker.GetPlayerStats(10);
            var p11 = tracker.GetPlayerStats(11);
            var p13 = tracker.GetPlayerStats(13);
            Assert.AreEqual(1, p6.PassesAttempted);
            Assert.AreEqual(1, p6.PassesCompleted);
            Assert.AreEqual(0, p9.PassesCompleted);
            Assert.AreEqual(1, p9.Goals);
            Assert.AreEqual(2, p9.Shots);
            Assert.AreEqual(1, p9.SkillMovesCompleted);
            Assert.AreEqual(1, p10.Assists);
            Assert.AreEqual(1, p11.Saves);
            Assert.AreEqual(1, p13.YellowCards);
            Assert.AreEqual(1, p13.RedCards);

            // Ratings strictly in [4.0, 10.0], scorer highest, sent-off player lowest
            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                var ps = tracker.GetPlayerStats(i);
                Assert.That(ps.Rating, Is.InRange(4.0f, 10.0f), "player " + i);
            }
            Assert.Greater(p9.Rating, p13.Rating);
            Assert.AreEqual(9, tracker.ManOfTheMatchPlayerId);
            Assert.AreEqual(p9.Rating, tracker.ManOfTheMatchRating, 1e-4f);
        }

        [Test]
        public void Observe_AbandonedSkillMove_DoesNotCountAsCompleted()
        {
            var sim = NewSim();
            sim.State.Phase = SimMatchPhase.InPlay;
            sim.State.Players[9].ActionState = SimPlayerActionState.Skill;
            var tracker = new MatchStatsTracker();

            tracker.Observe(sim, new[] { new MatchEvent { Type = MatchEventType.SkillMove, PlayerId = 9, Team = SimTeam.Home } });
            // Tackled / abandoned into Recovery without DribbleTouch
            sim.State.Players[9].ActionState = SimPlayerActionState.Recovery;
            tracker.Observe(sim, new[] { new MatchEvent { Type = MatchEventType.Tackle, PlayerId = 14, OtherPlayerId = 9, Team = SimTeam.Away, Detail = 1 } });

            Assert.AreEqual(0, tracker.Home.SkillMovesCompleted);
            Assert.AreEqual(0, tracker.GetPlayerStats(9).SkillMovesCompleted);
        }

        [Test]
        public void Observe_OwnGoal_FlagsOwnGoalWithoutCreditingDefenderGoals()
        {
            var sim = NewSim();
            sim.State.Phase = SimMatchPhase.InPlay;
            var tracker = new MatchStatsTracker();

            tracker.Observe(sim, new[]
            {
                new MatchEvent { Type = MatchEventType.Goal, PlayerId = 13, OtherPlayerId = -1, Team = SimTeam.Home, Detail = 1, Half = 1, Time = 90f, Speed = 14f },
            });

            Assert.AreEqual(1, tracker.Home.Goals);
            Assert.AreEqual(0, tracker.Home.ShotsOnTarget);
            Assert.AreEqual(1, tracker.GoalTimeline.Count);
            Assert.IsTrue(tracker.GoalTimeline[0].IsOwnGoal);
            Assert.AreEqual(-1, tracker.GoalTimeline[0].AssistId);
            Assert.AreEqual(0f, tracker.GoalTimeline[0].XG, 1e-5f);
            Assert.AreEqual(0, tracker.GetPlayerStats(13).Goals);
            Assert.AreEqual(1, tracker.GetPlayerStats(13).OwnGoals);
        }

        [Test]
        public void Substitution_ArchivesOutgoingPlayerAndStartsSubstituteFresh()
        {
            var sim = NewSim();
            sim.State.Phase = SimMatchPhase.InPlay;
            sim.State.Clock = 200f;
            var names = new string[MatchSimState.PlayerCount];
            for (int i = 0; i < MatchSimState.PlayerCount; i++) names[i] = "Starter" + i;
            var tracker = new MatchStatsTracker(names);

            tracker.Observe(sim, new[]
            {
                new MatchEvent { Type = MatchEventType.Shot, PlayerId = 9, Team = SimTeam.Home, Value = 0.45f, Half = 1, Time = 180f },
                new MatchEvent { Type = MatchEventType.Goal, PlayerId = 9, OtherPlayerId = 10, Team = SimTeam.Home, Detail = 0, Half = 1, Time = 181f },
            });

            Assert.IsTrue(sim.TrySubstitute(0, 9, 0));
            tracker.NotifySubstitution(sim, 9, 0, "SubStriker", "sub-9");

            Assert.AreEqual(1, tracker.SubstitutedPlayers.Count);
            var archived = tracker.SubstitutedPlayers[0];
            Assert.IsTrue(archived.IsSubbedOff);
            Assert.AreEqual(9, archived.SlotId);
            Assert.AreEqual("Starter9", archived.PlayerName);
            Assert.AreEqual(1, archived.Goals);
            Assert.Greater(archived.Rating, 6.0f);

            var active = tracker.GetPlayerStats(9);
            Assert.IsTrue(active.IsSubbedOn);
            Assert.AreEqual("SubStriker", active.PlayerName);
            Assert.AreEqual(0, active.Goals);
            Assert.AreEqual(6.0f, active.Rating, 1e-4f);

            // MOTM still sees the subbed-off goalscorer if highest rated
            Assert.AreEqual(9, tracker.ManOfTheMatchPlayerId);
            Assert.IsTrue(tracker.ManOfTheMatchStats.IsSubbedOff);

            var all = new List<PlayerMatchStats>();
            tracker.CopyAllParticipants(all);
            Assert.AreEqual(23, all.Count);
        }

        [Test]
        public void Heatmap_NormalizesToZeroOneAndFlipsAttackingOrientationPerHalf()
        {
            var sim = NewSim();
            var tracker = new MatchStatsTracker();
            sim.State.Phase = SimMatchPhase.InPlay;
            sim.State.PossessionTeam = SimTeam.Home;
            // Half 1: Home attacks +Z -> place ball and Home players deep in +Z attacking third
            sim.State.Half = 1;
            sim.State.Ball.Position = new SimVec3(0f, 0.11f, 45f);
            for (int i = 1; i < 11; i++) sim.State.Players[i].Position = new SimVec3(0f, 0f, 45f);
            tracker.Observe(sim, null);

            float[] map = tracker.HomeHeatmap;
            Assert.AreEqual(12 * 8, map.Length);
            float max = 0f;
            for (int i = 0; i < map.Length; i++)
            {
                Assert.That(map[i], Is.InRange(0f, 1f));
                if (map[i] > max) max = map[i];
            }
            Assert.AreEqual(1f, max, 1e-5f);
            // Column 11 (attacking end) should hold peak, column 1 should be empty
            Assert.Greater(tracker.GetHeatmapCell(SimTeam.Home, 11, 4), 0.5f);
            Assert.AreEqual(0f, tracker.GetHeatmapCell(SimTeam.Home, 1, 4), 1e-5f);

            // Half 2: Home attacks -Z -> placing players at -45 Z still hits attacking column 11!
            sim.State.Half = 2;
            sim.State.Ball.Position = new SimVec3(0f, 0.11f, -45f);
            for (int i = 1; i < 11; i++) sim.State.Players[i].Position = new SimVec3(0f, 0f, -45f);
            tracker.Observe(sim, null);
            Assert.AreEqual(0f, tracker.GetHeatmapCell(SimTeam.Home, 1, 4), 1e-5f);
        }

        [Test]
        public void Session_TracksStatsAndExposesEnrichedResult()
        {
            var session = new SinglePlayerMatchSession(new SinglePlayerMatchOptions
            {
                Seed = 7,
                Config = new MatchSimConfig { HalfDurationSeconds = 20f },
            });
            var bot = new ScriptedGamepadBot();
            while (!session.IsFinished) session.StepOnce(bot);

            var res = session.Result;
            Assert.IsTrue(res.Finished);
            Assert.AreSame(session.Stats, res.Stats);
            Assert.AreEqual(res.HomeScore, res.HomeStats.Goals);
            Assert.AreEqual(res.AwayScore, res.AwayStats.Goals);
            Assert.AreEqual(res.HomeShots, res.HomeStats.Shots);
            Assert.That(res.ManOfTheMatchRating, Is.InRange(4.0f, 10.0f));
            Assert.That(res.HomeStats.PossessionPercent + res.AwayStats.PossessionPercent, Is.InRange(99.5f, 100.5f));
        }

        [Test]
        public void Observe_SteadyState_ZeroHeapAllocations()
        {
            var sim = NewSim();
            sim.State.Phase = SimMatchPhase.InPlay;
            sim.State.PossessionTeam = SimTeam.Home;
            var tracker = new MatchStatsTracker();
            var empty = Array.Empty<MatchEvent>();
            // Warm up
            tracker.Observe(sim, empty);
            _ = tracker.HomeHeatmap;
            _ = tracker.AwayHeatmap;

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 600; i++)
            {
                sim.State.Tick++;
                tracker.Observe(sim, empty);
            }
            long alloc = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.AreEqual(0L, alloc, "MatchStatsTracker.Observe must allocate 0 bytes per tick");
        }
    }
}
