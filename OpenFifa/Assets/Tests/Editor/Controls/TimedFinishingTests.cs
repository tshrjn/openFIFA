using System.Collections.Generic;
using NUnit.Framework;
using OpenFifa.Core;

namespace OpenFifa.Tests.Editor
{
    [TestFixture]
    [Category("FID_CONTROLS")]
    public class TimedFinishingTests
    {
        private const float Dt = 1f / 60f;

        [Test]
        public void Evaluate_TimingWindows_GradeCorrectly()
        {
            Assert.AreEqual(TimedFinishGrade.None, TimedFinishing.Evaluate(-0.01f));
            Assert.AreEqual(TimedFinishGrade.Green, TimedFinishing.Evaluate(0f));
            Assert.AreEqual(TimedFinishGrade.Green, TimedFinishing.Evaluate(0.045f));
            Assert.AreEqual(TimedFinishGrade.Yellow, TimedFinishing.Evaluate(0.046f));
            Assert.AreEqual(TimedFinishGrade.Yellow, TimedFinishing.Evaluate(0.11f));
            Assert.AreEqual(TimedFinishGrade.Red, TimedFinishing.Evaluate(0.111f));
            Assert.AreEqual(TimedFinishGrade.Red, TimedFinishing.Evaluate(0.30f));
        }

        [Test]
        public void EvaluateTicks_At60Hz_MapsTicksToGrades()
        {
            Assert.AreEqual(TimedFinishGrade.Green, TimedFinishing.EvaluateTicks(100, 100, Dt));
            Assert.AreEqual(TimedFinishGrade.Green, TimedFinishing.EvaluateTicks(98, 100, Dt)); // 0.033s
            Assert.AreEqual(TimedFinishGrade.Yellow, TimedFinishing.EvaluateTicks(96, 100, Dt)); // 0.067s
            Assert.AreEqual(TimedFinishGrade.Red, TimedFinishing.EvaluateTicks(92, 100, Dt)); // 0.133s
        }

        [Test]
        public void WindupProgress_NormalizesFromStartToContact()
        {
            Assert.AreEqual(0f, TimedFinishing.WindupProgress(10, 10, 20), 1e-5f);
            Assert.AreEqual(0.5f, TimedFinishing.WindupProgress(10, 15, 20), 1e-5f);
            Assert.AreEqual(1f, TimedFinishing.WindupProgress(10, 20, 20), 1e-5f);
        }

        private static MatchSim ShotSetup(ulong seed)
        {
            var cfg = new MatchSimConfig();
            cfg.Actions.ShotErrorDeg = 6f;
            var sim = new MatchSim(cfg, MatchSetup.CreateDefault(seed));
            sim.State.Phase = SimMatchPhase.InPlay;
            sim.State.PendingRestart = RestartType.None;
            sim.State.RestartTakerId = -1;
            for (int i = 0; i < 11; i++)
                sim.State.Players[i].Position = new SimVec3(-30f + i * 2f, 0f, -45f);
            for (int i = 11; i < 22; i++)
                sim.State.Players[i].Position = new SimVec3(-30f + (i - 11) * 2f, 0f, -35f);
            sim.State.Players[9].Position = new SimVec3(0f, 0f, 30f);
            sim.State.Players[9].Velocity = SimVec3.Zero;
            sim.State.Players[9].Facing = 0f;
            sim.State.Ball = new SimBall { Position = new SimVec3(0f, 0.11f, 30.4f), Grounded = true };
            sim.State.Owner = 9;
            sim.State.PossessionTeam = SimTeam.Home;
            return sim;
        }

        private static MatchEvent ShootWithTimedTap(ulong seed, int ticksBeforeContact, out TimedFinishGrade playerGrade, out float maxProgress, out int timedEventDetail)
        {
            var sim = ShotSetup(seed);
            var intents = new PlayerIntent[MatchSimState.PlayerCount];
            for (int i = 0; i < intents.Length; i++) intents[i] = PlayerIntent.Idle;
            intents[9] = PlayerIntent.Kick(IntentAction.Shoot, 0.7f, new SimVec3(0f, 0f, 1f));
            sim.Step(intents);
            int contactTick = sim.State.Players[9].ContactTick;
            intents[9] = PlayerIntent.Idle;
            playerGrade = TimedFinishGrade.None;
            maxProgress = 0f;
            timedEventDetail = 0;
            for (int t = 0; t < 40; t++)
            {
                if (ticksBeforeContact >= 0 && sim.State.Tick + 1 == contactTick - ticksBeforeContact)
                    intents[9].TimedFinishPressed = true;
                else
                    intents[9].TimedFinishPressed = false;

                var ev = sim.Step(intents);
                if (sim.State.Players[9].TimedFinishProgress > maxProgress)
                    maxProgress = sim.State.Players[9].TimedFinishProgress;
                bool foundShot = false;
                MatchEvent shotEv = default;
                for (int i = 0; i < ev.Count; i++)
                {
                    if (ev[i].Type == MatchEventType.Shot && ev[i].PlayerId == 9)
                    {
                        playerGrade = sim.State.Players[9].TimedFinishGrade;
                        shotEv = ev[i];
                        foundShot = true;
                    }
                    else if (ev[i].Type == MatchEventType.TimedFinish && ev[i].PlayerId == 9)
                    {
                        timedEventDetail = ev[i].Detail;
                    }
                }
                if (foundShot) return shotEv;
            }
            Assert.Fail("Shot never resolved");
            return default;
        }

        [Test]
        public void MatchSim_TimedFinishing_AppliesGradePaceSpinErrorAndEventDetail()
        {
            var none = ShootWithTimedTap(10, -1, out var noneG, out _, out int noneD);
            var green = ShootWithTimedTap(10, 1, out var greenG, out float progG, out int greenD);
            var yellow = ShootWithTimedTap(10, 4, out var yellowG, out _, out int yellowD);
            var red = ShootWithTimedTap(10, 10, out var redG, out _, out int redD);

            Assert.AreEqual(TimedFinishGrade.None, noneG);
            Assert.AreEqual((int)TimedFinishGrade.None, noneD);
            Assert.AreEqual(TimedFinishGrade.Green, greenG);
            Assert.AreEqual((int)TimedFinishGrade.Green, greenD);
            Assert.AreEqual(TimedFinishGrade.Yellow, yellowG);
            Assert.AreEqual((int)TimedFinishGrade.Yellow, yellowD);
            Assert.AreEqual(TimedFinishGrade.Red, redG);
            Assert.AreEqual((int)TimedFinishGrade.Red, redD);
            Assert.Greater(progG, 0.8f);
            Assert.That(green.Value, Is.InRange(0.01f, 1f)); // xG preserved in Value

            // Pace scales: Green > Yellow > None > Red
            Assert.Greater(green.Speed, none.Speed * 1.07f);
            Assert.Greater(yellow.Speed, none.Speed * 1.005f);
            Assert.Less(red.Speed, none.Speed * 0.86f);

            // Spread over 120 seeds: Green (-35%) < None < Red (+85%)
            float SpreadFor(int tapTicks)
            {
                float sum = 0f;
                for (ulong seed = 1; seed <= 120; seed++)
                {
                    var s = ShotSetup(seed);
                    var ints = new PlayerIntent[MatchSimState.PlayerCount];
                    for (int i = 0; i < ints.Length; i++) ints[i] = PlayerIntent.Idle;
                    ints[9] = PlayerIntent.Kick(IntentAction.Shoot, 0.6f, new SimVec3(0f, 0f, 1f));
                    s.Step(ints);
                    int ct = s.State.Players[9].ContactTick;
                    ints[9] = PlayerIntent.Idle;
                    for (int k = 0; k < 40; k++)
                    {
                        ints[9].TimedFinishPressed = tapTicks >= 0 && s.State.Tick + 1 == ct - tapTicks;
                        var ev = s.Step(ints);
                        bool done = false;
                        for (int i = 0; i < ev.Count; i++) if (ev[i].Type == MatchEventType.Shot) done = true;
                        if (done) break;
                    }
                    sum += System.Math.Abs(s.State.Ball.Velocity.X);
                }
                return sum / 120f;
            }

            float spreadGreen = SpreadFor(1);
            float spreadNone = SpreadFor(-1);
            float spreadRed = SpreadFor(10);
            Assert.Less(spreadGreen, spreadNone * 0.90f, $"green {spreadGreen:F3} vs none {spreadNone:F3}");
            Assert.Greater(spreadRed, spreadNone * 1.30f, $"red {spreadRed:F3} vs none {spreadNone:F3}");
        }

        [Test]
        public void SuperCancel_DuringWindUp_ImmediatelyRestoresFreeMovementWithoutShot()
        {
            var sim = ShotSetup(5);
            var intents = new PlayerIntent[MatchSimState.PlayerCount];
            for (int i = 0; i < intents.Length; i++) intents[i] = PlayerIntent.Idle;
            intents[9] = PlayerIntent.Kick(IntentAction.Shoot, 0.9f, new SimVec3(0f, 0f, 1f), -1, KickStyle.PowerShot);
            sim.Step(intents);
            Assert.AreEqual(SimPlayerActionState.WindUp, sim.State.Players[9].ActionState);

            intents[9] = new PlayerIntent { Move = new SimVec3(1f, 0f, 0f), Sprint = true, SuperCancel = true, TargetPlayerId = -1 };
            int shots = 0, whiffs = 0;
            for (int t = 0; t < 60; t++)
            {
                var ev = sim.Step(intents);
                if (t == 0) Assert.AreEqual(SimPlayerActionState.Free, sim.State.Players[9].ActionState);
                for (int i = 0; i < ev.Count; i++)
                {
                    if (ev[i].Type == MatchEventType.Shot) shots++;
                    if (ev[i].Type == MatchEventType.Whiff) whiffs++;
                }
                intents[9].SuperCancel = false;
            }
            Assert.AreEqual(0, shots);
            Assert.AreEqual(0, whiffs);
            Assert.Greater(sim.State.Players[9].Position.X, 2.0f);
        }

        [Test]
        public void HumanControlAdapter_PropagatesNewFlagsAndShotStyles()
        {
            var sim = ShotSetup(12);
            var mates = new List<ControlPlayerInfo> { new ControlPlayerInfo(9, sim.State.Players[9].Position) };

            var ciPower = new ControlIntent
            {
                Action = ControlAction.PowerShot,
                Power = 0.8f,
                Aim = new ControlVec2(0f, 1f),
                TimedFinishPressed = true,
                SuperCancel = true,
                ControlledSprint = true,
                AgileStrafe = true,
                TriggerRun = true,
                CallShort = true,
                PassAndGo = true,
                KeeperRush = true,
                SprintJockey = true,
            };
            var pIntent = HumanControlAdapter.ToIntent(ciPower, 0f, sim, 9, mates, 1f, 1f);
            Assert.AreEqual(IntentAction.Shoot, pIntent.Action);
            Assert.AreEqual(KickStyle.PowerShot, pIntent.Style);
            Assert.IsTrue(pIntent.TimedFinishPressed);
            Assert.IsTrue(pIntent.SuperCancel);
            Assert.IsTrue(pIntent.ControlledSprint);
            Assert.IsTrue(pIntent.AgileStrafe);
            Assert.IsTrue(pIntent.TriggerRun);
            Assert.IsTrue(pIntent.CallShort);
            Assert.IsTrue(pIntent.PassAndGo);
            Assert.IsTrue(pIntent.KeeperRush);
            Assert.IsTrue(pIntent.SprintJockey);

            var ciTrivela = new ControlIntent { Action = ControlAction.TrivelaShot, Power = 0.7f, Aim = new ControlVec2(0f, 1f) };
            var tIntent = HumanControlAdapter.ToIntent(ciTrivela, 0f, sim, 9, mates, 1f, 1f);
            Assert.AreEqual(IntentAction.Shoot, tIntent.Action);
            Assert.AreEqual(KickStyle.Trivela, tIntent.Style);

            // BuildContext detects active shot windup
            var stepInts = new PlayerIntent[MatchSimState.PlayerCount];
            for (int i = 0; i < stepInts.Length; i++) stepInts[i] = PlayerIntent.Idle;
            stepInts[9] = PlayerIntent.Kick(IntentAction.Shoot, 0.7f, new SimVec3(0f, 0f, 1f));
            sim.Step(stepInts);
            Assert.IsTrue(HumanControlAdapter.BuildContext(sim, SimTeam.Home, 9).InShotWindup);
        }

        [Test]
        public void TouchControlScheme_TimedFinishAndSprintJockeyWork()
        {
            var touch = new TouchControlScheme();
            ControlVec2 strike = touch.Layout.GetButton(TouchSlot.Strike).Center;
            var tap = touch.Tick(new[] { new TouchPoint(1, strike, ControlTouchPhase.Began) }, ControlContext.Attack(0f, true, false, inShotWindup: true));
            Assert.IsTrue(tap.TimedFinishPressed);

            ControlVec2 press = touch.Layout.GetButton(TouchSlot.Through).Center;
            ControlVec2 sprint = touch.Layout.GetButton(TouchSlot.Sprint).Center;
            touch.Tick(new[] { new TouchPoint(2, press, ControlTouchPhase.Began), new TouchPoint(3, sprint, ControlTouchPhase.Began) }, ControlContext.Defence(1f));
            var sj = touch.Tick(new[] { new TouchPoint(2, press + new ControlVec2(0f, -0.09f), ControlTouchPhase.Moved), new TouchPoint(3, sprint, ControlTouchPhase.Stationary) }, ControlContext.Defence(1.1f));
            Assert.IsTrue(sj.SprintJockey);
            Assert.IsTrue((sj.Held & ControlHeld.SprintJockey) != 0);
        }
    }
}
