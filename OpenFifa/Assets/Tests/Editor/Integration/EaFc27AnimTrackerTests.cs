using System.Collections.Generic;
using NUnit.Framework;
using OpenFifa.Core;

namespace OpenFifa.Tests.Editor.Integration
{
    /// <summary>
    /// Verification tests for EA FC 27 SimAnimActionTracker extensions: skill moves, volleys, power shots,
    /// keeper catch/high/low dives, throw-ins, keeper throws/releases, shield loops, stumbles, and team celebrations.
    /// Pure C# (runs in both run_pure_tests.sh and Unity EditMode).
    /// </summary>
    [TestFixture]
    [Category("FID_INTEGRATION")]
    public class EaFc27AnimTrackerTests
    {
        private static MatchSim NewOpenPlaySim(ulong seed = 1)
        {
            var sim = new MatchSim(new MatchSimConfig(), MatchSetup.CreateDefault(seed));
            var s = sim.State;
            s.Phase = SimMatchPhase.InPlay;
            s.PendingRestart = RestartType.None;
            s.RestartTakerId = -1;
            s.Owner = -1;
            s.KeeperHolding = false;
            return sim;
        }

        [Test]
        public void KindOf_HandlesVolleyPowerShotAndHeaderThresholds()
        {
            Assert.AreEqual(AnimActionKind.Shot, SimAnimActionTracker.KindOf(IntentAction.Shoot, 0.11f, KickStyle.Default));
            Assert.AreEqual(AnimActionKind.PowerShot, SimAnimActionTracker.KindOf(IntentAction.Shoot, 0.11f, KickStyle.PowerShot));
            Assert.AreEqual(AnimActionKind.Volley, SimAnimActionTracker.KindOf(IntentAction.Shoot, 0.75f, KickStyle.Default));
            Assert.AreEqual(AnimActionKind.Volley, SimAnimActionTracker.KindOf(IntentAction.Pass, 0.65f, KickStyle.Default));
            Assert.AreEqual(AnimActionKind.Header, SimAnimActionTracker.KindOf(IntentAction.Shoot, 1.40f, KickStyle.Default));
        }

        [Test]
        public void SkillMove_Event_TracksDistinctSkillAndState()
        {
            var sim = NewOpenPlaySim(2);
            var tracker = new SimAnimActionTracker();
            var states = new HashSet<string>();

            SkillMoveKind[] all =
            {
                SkillMoveKind.BodyFeint, SkillMoveKind.Stepover, SkillMoveKind.BallRoll, SkillMoveKind.DragBack,
                SkillMoveKind.HeelChop, SkillMoveKind.Roulette, SkillMoveKind.LaCroqueta, SkillMoveKind.Elastico,
                SkillMoveKind.BerbaSpin, SkillMoveKind.HeelToHeel, SkillMoveKind.RainbowFlick,
            };

            foreach (var sk in all)
            {
                string st = SimAnimActionTracker.SkillStateFor(sk);
                Assert.IsTrue(states.Add(st), $"Duplicate skill state for {sk}: {st}");
                var ev = new[]
                {
                    new MatchEvent
                    {
                        Type = MatchEventType.SkillMove,
                        Tick = sim.State.Tick,
                        PlayerId = 9,
                        Detail = (int)sk,
                        Speed = 0.55f,
                    },
                };
                tracker.Update(sim, ev);
                var a = tracker.Get(9);
                Assert.AreEqual(AnimActionKind.SkillMove, a.Kind);
                Assert.AreEqual(sk, a.Skill);
            }
        }

        [Test]
        public void PowerShot_And_Volley_KickWindup_MapToExpectedKinds()
        {
            var sim = NewOpenPlaySim(3);
            var tracker = new SimAnimActionTracker();
            sim.State.Owner = -1;
            sim.State.Ball.Position = new SimVec3(0f, 0.80f, 20f);
            sim.State.Ball.Velocity = SimVec3.Zero;
            sim.State.Players[9].Position = new SimVec3(0f, 0f, 19.5f);
            sim.State.Players[9].Facing = 0f;

            // Volley (ball above 0.55m)
            tracker.Update(sim, new[]
            {
                new MatchEvent
                {
                    Type = MatchEventType.KickWindup,
                    Tick = sim.State.Tick,
                    PlayerId = 9,
                    Action = IntentAction.Shoot,
                    Style = KickStyle.Default,
                    Detail = sim.State.Tick + 10,
                },
            });
            Assert.AreEqual(AnimActionKind.Volley, tracker.Get(9).Kind);

            // PowerShot (owner with ball on ground)
            sim.State.Owner = 9;
            sim.State.Ball.Position = new SimVec3(0f, 0.11f, 20f);
            tracker.Update(sim, new[]
            {
                new MatchEvent
                {
                    Type = MatchEventType.KickWindup,
                    Tick = sim.State.Tick,
                    PlayerId = 9,
                    Action = IntentAction.Shoot,
                    Style = KickStyle.PowerShot,
                    Detail = sim.State.Tick + 12,
                },
            });
            Assert.AreEqual(AnimActionKind.PowerShot, tracker.Get(9).Kind);
        }

        [Test]
        public void BodyContact_Detail1TriggersStumble_Detail2TriggersFall()
        {
            var sim = NewOpenPlaySim(4);
            var tracker = new SimAnimActionTracker();
            tracker.Update(sim, new[]
            {
                new MatchEvent { Type = MatchEventType.BodyContact, Tick = sim.State.Tick, PlayerId = 7, Detail = 1 },
                new MatchEvent { Type = MatchEventType.BodyContact, Tick = sim.State.Tick, PlayerId = 8, Detail = 2 },
            });
            Assert.AreEqual(AnimActionKind.Stumble, tracker.Get(7).Kind);
            Assert.AreEqual(AnimActionKind.Fall, tracker.Get(8).Kind);
        }

        [Test]
        public void SaveEvent_SelectsGkCatch_GkDiveHigh_And_GkDiveLow()
        {
            var sim = NewOpenPlaySim(5);
            var tracker = new SimAnimActionTracker();

            tracker.Update(sim, new[]
            {
                new MatchEvent { Type = MatchEventType.Save, Tick = sim.State.Tick, PlayerId = 0, Detail = 1, Position = new SimVec3(0f, 1.0f, -50f) },
            });
            Assert.AreEqual(AnimActionKind.GkCatch, tracker.Get(0).Kind);

            tracker.Update(sim, new[]
            {
                new MatchEvent { Type = MatchEventType.Save, Tick = sim.State.Tick, PlayerId = 11, Detail = 0, Position = new SimVec3(1.2f, 1.6f, 50f) },
            });
            Assert.AreEqual(AnimActionKind.GkDiveHigh, tracker.Get(11).Kind);

            tracker.Update(sim, new[]
            {
                new MatchEvent { Type = MatchEventType.Save, Tick = sim.State.Tick, PlayerId = 11, Detail = 0, Position = new SimVec3(-1.2f, 0.3f, 50f) },
            });
            Assert.AreEqual(AnimActionKind.GkDiveLow, tracker.Get(11).Kind);
        }

        [Test]
        public void Restarts_And_KeeperHoldingRelease_MapToThrowInAndGoalkeeperThrow()
        {
            var sim = NewOpenPlaySim(6);
            var tracker = new SimAnimActionTracker();

            // Throw-in
            sim.State.Phase = SimMatchPhase.AwaitingRestart;
            sim.State.PendingRestart = RestartType.ThrowIn;
            sim.State.RestartTakerId = 3;
            tracker.Update(sim, new[]
            {
                new MatchEvent { Type = MatchEventType.KickWindup, Tick = sim.State.Tick, PlayerId = 3, Action = IntentAction.Pass, Detail = sim.State.Tick + 10 },
            });
            Assert.AreEqual(AnimActionKind.ThrowIn, tracker.Get(3).Kind);

            // Goal kick -> GoalkeeperThrow
            sim.State.PendingRestart = RestartType.GoalKick;
            sim.State.RestartTakerId = 0;
            tracker.Update(sim, new[]
            {
                new MatchEvent { Type = MatchEventType.KickWindup, Tick = sim.State.Tick, PlayerId = 0, Action = IntentAction.Pass, Detail = sim.State.Tick + 10 },
            });
            Assert.AreEqual(AnimActionKind.GoalkeeperThrow, tracker.Get(0).Kind);

            // Keeper holding in open play -> GoalkeeperThrow
            sim.State.Phase = SimMatchPhase.InPlay;
            sim.State.PendingRestart = RestartType.None;
            sim.State.RestartTakerId = -1;
            sim.State.Owner = 11;
            sim.State.KeeperHolding = true;
            tracker.Update(sim, new[]
            {
                new MatchEvent { Type = MatchEventType.KickWindup, Tick = sim.State.Tick, PlayerId = 11, Action = IntentAction.Pass, Detail = sim.State.Tick + 10 },
            });
            Assert.AreEqual(AnimActionKind.GoalkeeperThrow, tracker.Get(11).Kind);
        }

        [Test]
        public void Shielding_EntersShieldLoop_AndClearsWhenReleased()
        {
            var sim = NewOpenPlaySim(7);
            var tracker = new SimAnimActionTracker();
            sim.State.Owner = 9;
            sim.State.Players[9].Shielding = true;
            tracker.Update(sim, new MatchEvent[0]);
            var a = tracker.Get(9);
            Assert.AreEqual(AnimActionKind.Shield, a.Kind);

            sim.State.Players[9].Shielding = false;
            tracker.Update(sim, new MatchEvent[0]);
            Assert.IsTrue(tracker.Get(9).IsNone);
        }

        [Test]
        public void Goal_TriggersScorerAndNearestTeammatesCelebrations()
        {
            var sim = NewOpenPlaySim(8);
            var tracker = new SimAnimActionTracker();
            sim.State.Phase = SimMatchPhase.Stoppage;
            for (int i = 0; i < 11; i++) sim.State.Players[i].Position = new SimVec3(i * 3f, 0f, 30f);

            tracker.Update(sim, new[]
            {
                new MatchEvent { Type = MatchEventType.Goal, Tick = 100, PlayerId = 9, Team = SimTeam.Home, Detail = 0 },
            });

            var scorer = tracker.Get(9);
            Assert.IsTrue(scorer.Kind == AnimActionKind.CelebrateSlide || scorer.Kind == AnimActionKind.CelebrateJump);
            int mateCelebs = 0;
            for (int i = 0; i < 11; i++)
            {
                if (i == 9) continue;
                var k = tracker.Get(i).Kind;
                if (k == AnimActionKind.Celebrate || k == AnimActionKind.CelebrateJump || k == AnimActionKind.CelebrateSlide)
                    mateCelebs++;
            }
            Assert.AreEqual(4, mateCelebs);
        }
    }
}
