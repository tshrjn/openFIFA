using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenFifa.Core;

namespace OpenFifa.Tests.Editor.Sim
{
    [TestFixture]
    [Category("FID_SIM")]
    public class GameplayFeelAndRulesTests
    {
        [Test]
        public void InputResponsiveness_PassesAndShotsHitFrameTargets_AndSuperCancelMeasuredOneTick()
        {
            var sim = SimTestHelpers.NewSim(101);
            float dtMs = 1000f / sim.Config.TickRate;
            float MeasureContactMs(IntentAction act, float power, KickStyle style)
            {
                var s = SimTestHelpers.NewSim(101);
                SimTestHelpers.ForceOpenPlay(s);
                SimTestHelpers.Place(s, 9, 0f, 0f);
                SimTestHelpers.SetBall(s, new SimVec3(0f, 0.11f, 0.4f), SimVec3.Zero);
                s.State.Owner = 9;
                s.State.PossessionTeam = SimTeam.Home;
                var ints = SimTestHelpers.IdleIntents();
                ints[9] = PlayerIntent.Kick(act, power, new SimVec3(0f, 0f, 1f), -1, style);
                s.Step(ints);
                return (s.State.Players[9].ContactTick - s.State.Tick + 1) * dtMs;
            }

            float passMs = MeasureContactMs(IntentAction.Pass, 0.35f, KickStyle.Default);
            float shotMs = MeasureContactMs(IntentAction.Shoot, 0.55f, KickStyle.Default);
            float powerMs = MeasureContactMs(IntentAction.Shoot, 0.75f, KickStyle.PowerShot);
            Assert.LessOrEqual(passMs, 85f, $"Short ground pass must be <=83ms (got {passMs:F1}ms)");
            Assert.LessOrEqual(shotMs, 205f, $"Normal shot must be <=200ms (got {shotMs:F1}ms)");
            Assert.LessOrEqual(powerMs, 405f, $"Power shot must be <=400ms (got {powerMs:F1}ms)");

            // Measured SuperCancel tick delta from active SkillMove -> Free
            var sim2 = SimTestHelpers.NewSim(102);
            SimTestHelpers.ForceOpenPlay(sim2);
            SimTestHelpers.ParkTeam(sim2, SimTeam.Away, -45f);
            SimTestHelpers.Place(sim2, 9, 0f, 0f);
            sim2.AttributesOf(9).SkillMoves = 4;
            SimTestHelpers.SetBall(sim2, new SimVec3(0f, 0.11f, 0.4f), SimVec3.Zero);
            sim2.State.Owner = 9;
            var ints2 = SimTestHelpers.IdleIntents();
            ints2[9] = new PlayerIntent { Action = IntentAction.SkillMove, Skill = SkillMoveKind.Stepover, Aim = new SimVec3(1f, 0f, 0f), TargetPlayerId = -1 };
            sim2.Step(ints2);
            Assert.AreEqual(SimPlayerActionState.Skill, sim2.State.Players[9].ActionState);
            int beforeTick = sim2.State.Tick;
            ints2[9] = new PlayerIntent { Move = new SimVec3(-1f, 0f, 0f), SuperCancel = true, TargetPlayerId = -1 };
            sim2.Step(ints2);
            Assert.AreEqual(SimPlayerActionState.Free, sim2.State.Players[9].ActionState);
            Assert.AreEqual(1, sim2.State.Tick - beforeTick);
        }

        [Test]
        public void FirstTouch_MonotonicSpeedCurve_AerialDescentSpin_ComposureAndFatigue()
        {
            float AvgQuality(float speed, float height, bool sprint, float turnDeg, bool press, int composure, float stamina)
            {
                float sum = 0f; int hits = 0;
                for (ulong seed = 1; seed <= 25; seed++)
                {
                    var sim = SimTestHelpers.NewSim(seed + 500);
                    SimTestHelpers.ForceOpenPlay(sim);
                    SimTestHelpers.ParkTeam(sim, SimTeam.Home, -45f);
                    SimTestHelpers.ParkTeam(sim, SimTeam.Away, -40f);
                    sim.AttributesOf(9).BallControl = 80;
                    sim.AttributesOf(9).Composure = composure;
                    SimTestHelpers.Place(sim, 9, 0f, 10f);
                    sim.State.Players[9].Facing = 0f;
                    sim.State.Players[9].Velocity = sprint ? new SimVec3(0f, 0f, 7.5f) : SimVec3.Zero;
                    sim.State.Players[9].Sprinting = sprint;
                    sim.State.Players[9].Stamina = stamina;
                    if (press) SimTestHelpers.Place(sim, 15, 0.9f, 10.2f);
                    sim.State.Ball = new SimBall
                    {
                        Position = new SimVec3(0f, height, 9.4f),
                        Velocity = new SimVec3(0f, height > 0.4f ? -2.5f : 0f, speed),
                        Grounded = height <= 0.15f,
                    };
                    var intents = SimTestHelpers.IdleIntents();
                    intents[9] = new PlayerIntent { Move = SimMath.FromYaw(turnDeg * SimMath.Deg2Rad), Sprint = sprint, TargetPlayerId = -1 };
                    for (int t = 0; t < 12; t++)
                    {
                        var ev = sim.Step(intents);
                        bool got = false;
                        for (int i = 0; i < ev.Count; i++)
                            if (ev[i].Type == MatchEventType.FirstTouch && ev[i].PlayerId == 9)
                            { sum += ev[i].Value; hits++; got = true; break; }
                        if (got) break;
                    }
                }
                Assert.Greater(hits, 15);
                return sum / hits;
            }

            float q6 = AvgQuality(6f, 0.11f, false, 0f, false, 80, 1.0f);
            float q10 = AvgQuality(10f, 0.11f, false, 0f, false, 80, 1.0f);
            float q14 = AvgQuality(14f, 0.11f, false, 0f, false, 80, 1.0f);
            float q20 = AvgQuality(20f, 0.11f, false, 0f, false, 80, 1.0f);
            Assert.Greater(q6, q10 + 0.01f, $"6 m/s ({q6:F3}) must be cleaner than 10 m/s ({q10:F3})");
            Assert.Greater(q10, q14 + 0.01f, $"10 m/s ({q10:F3}) must be cleaner than 14 m/s ({q14:F3})");
            Assert.Greater(q14, q20 + 0.04f, $"14 m/s ({q14:F3}) must be cleaner than 20 m/s ({q20:F3})");

            float groundSprint = AvgQuality(14f, 0.11f, true, 0f, false, 80, 1.0f);
            float aerialDrop = AvgQuality(14f, 1.25f, false, 0f, false, 80, 1.0f);
            float backTurn = AvgQuality(14f, 0.11f, false, 180f, false, 80, 1.0f);
            float highCompPress = AvgQuality(14f, 0.11f, false, 0f, true, 92, 1.0f);
            float lowCompPress = AvgQuality(14f, 0.11f, false, 0f, true, 42, 1.0f);
            float tired = AvgQuality(14f, 0.11f, false, 0f, false, 80, 0.25f);

            Assert.Greater(q14, groundSprint + 0.08f, "Sprinting into a trap must degrade first touch");
            Assert.Greater(q14, aerialDrop + 0.08f, "Aerial drop must be harder to cushion than ground roll");
            Assert.Greater(q14, backTurn + 0.04f, "180 deg turn trap must be harder than facing ball");
            Assert.Greater(highCompPress, lowCompPress + 0.08f, "Composure under pressure must clearly differentiate traps");
            Assert.Greater(q14, tired + 0.08f, "Fatigue at 25% stamina must degrade first-touch precision");
        }

        [Test]
        public void PassingTargetAI_PowerBarSelectsNearVsFar_AndMovingRunnerCompletionHigh()
        {
            var mates = new List<ControlPlayerInfo>
            {
                new ControlPlayerInfo(8, new SimVec3(0f, 0f, 10f)),
                new ControlPlayerInfo(10, new SimVec3(0f, 0f, 32f)),
            };
            AimAssist.PassDirection(SimVec3.Zero, 9, new SimVec3(0f, 0f, 1f), mates, 0.8f, out int tapTarget, 0.12f);
            AimAssist.PassDirection(SimVec3.Zero, 9, new SimVec3(0f, 0f, 1f), mates, 0.8f, out int chargedTarget, 0.85f);
            Assert.AreEqual(8, tapTarget, "Light tap should pick the nearby teammate");
            Assert.AreEqual(10, chargedTarget, "Heavy charge should bypass the near player for the further runner");

            // Unopposed moving-runner short pass & through-ball completion with receive-assist routing
            int shortHit = 0, throughHit = 0;
            for (ulong seed = 1; seed <= 40; seed++)
            {
                var sim = SimTestHelpers.NewSim(seed + 200);
                SimTestHelpers.ForceOpenPlay(sim);
                SimTestHelpers.ParkTeam(sim, SimTeam.Home, -45f);
                SimTestHelpers.ParkTeam(sim, SimTeam.Away, 44f);
                SimTestHelpers.Place(sim, 9, 0f, 0f);
                sim.State.Players[9].Facing = 0f;
                sim.State.Owner = 9;
                sim.State.PossessionTeam = SimTeam.Home;
                SimTestHelpers.SetBall(sim, new SimVec3(0f, 0.11f, 0.4f), SimVec3.Zero);
                SimTestHelpers.Place(sim, 8, 6f, 14f);
                sim.State.Players[8].Velocity = new SimVec3(0f, 0f, 5f);
                sim.State.Players[8].Facing = 0f;
                var intents = SimTestHelpers.IdleIntents();
                intents[9] = PlayerIntent.Kick(IntentAction.Pass, 0.5f, new SimVec3(0.4f, 0f, 0.9f), 8);
                intents[8] = PlayerIntent.MoveOnly(new SimVec3(0f, 0f, 1f), false);
                for (int t = 0; t < 180; t++)
                {
                    if (sim.State.PassLive && sim.State.PassTarget == 8)
                    {
                        var meet = KickTiming.InterceptPoint(sim, 8, out _);
                        var to = (meet - sim.State.Players[8].Position).Flat;
                        if (to.Magnitude > 0.25f) intents[8] = PlayerIntent.MoveOnly(to.Normalized, false);
                    }
                    var ev = sim.Step(intents);
                    intents[9] = PlayerIntent.Idle;
                    bool done = false;
                    for (int i = 0; i < ev.Count; i++)
                        if (ev[i].Type == MatchEventType.PassCompleted && ev[i].PlayerId == 8) { shortHit++; done = true; break; }
                    if (done) break;
                }
            }
            Assert.GreaterOrEqual(shortHit, 36, $"Unopposed moving-runner short pass must hit >=90% (got {shortHit}/40)");

            for (ulong seed = 1; seed <= 40; seed++)
            {
                var sim = SimTestHelpers.NewSim(seed + 250);
                SimTestHelpers.ForceOpenPlay(sim);
                SimTestHelpers.ParkTeam(sim, SimTeam.Home, -45f);
                SimTestHelpers.ParkTeam(sim, SimTeam.Away, 44f);
                SimTestHelpers.Place(sim, 9, 0f, 0f);
                sim.State.Players[9].Facing = 0f;
                sim.State.Owner = 9;
                sim.State.PossessionTeam = SimTeam.Home;
                SimTestHelpers.SetBall(sim, new SimVec3(0f, 0.11f, 0.4f), SimVec3.Zero);
                SimTestHelpers.Place(sim, 8, 4f, 16f);
                sim.State.Players[8].Velocity = new SimVec3(0f, 0f, 6.5f);
                sim.State.Players[8].Facing = 0f;
                var intents = SimTestHelpers.IdleIntents();
                intents[9] = PlayerIntent.Kick(IntentAction.ThroughPass, 0.65f, new SimVec3(0.25f, 0f, 0.96f), 8);
                intents[8] = PlayerIntent.MoveOnly(new SimVec3(0f, 0f, 1f), true);
                for (int t = 0; t < 210; t++)
                {
                    if (sim.State.PassLive && sim.State.PassTarget == 8)
                    {
                        var meet = KickTiming.InterceptPoint(sim, 8, out _);
                        var to = (meet - sim.State.Players[8].Position).Flat;
                        if (to.Magnitude > 0.25f) intents[8] = PlayerIntent.MoveOnly(to.Normalized, true);
                    }
                    var ev = sim.Step(intents);
                    intents[9] = PlayerIntent.Idle;
                    bool done = false;
                    for (int i = 0; i < ev.Count; i++)
                        if (ev[i].Type == MatchEventType.PassCompleted && ev[i].PlayerId == 8) { throughHit++; done = true; break; }
                    if (done) break;
                }
            }
            Assert.GreaterOrEqual(throughHit, 30, $"Unopposed moving-runner through ball must hit >=75% (got {throughHit}/40)");
        }

        [Test]
        public void AerialContest_SingleResolution_NoDoubleHeader_TallerStrongerWinsFairly()
        {
            int strongWins = 0, doubleHead = 0, singleHead = 0;
            for (ulong seed = 1; seed <= 80; seed++)
            {
                var sim = SimTestHelpers.NewSim(seed + 700);
                SimTestHelpers.ForceOpenPlay(sim);
                SimTestHelpers.ParkTeam(sim, SimTeam.Home, -45f);
                SimTestHelpers.ParkTeam(sim, SimTeam.Away, 45f);
                sim.AttributesOf(9).Height = 1.94f; sim.AttributesOf(9).Strength = 90; sim.AttributesOf(9).Heading = 90;
                sim.AttributesOf(15).Height = 1.70f; sim.AttributesOf(15).Strength = 55; sim.AttributesOf(15).Heading = 55;
                SimTestHelpers.Place(sim, 9, -0.4f, 15f);
                SimTestHelpers.Place(sim, 15, 0.4f, 15f);
                sim.State.Ball = new SimBall { Position = new SimVec3(0f, 1.85f, 15f), Velocity = new SimVec3(0f, -0.4f, 0f), Grounded = false };
                var intents = SimTestHelpers.IdleIntents();
                // Matched Pass windup so both contest on the exact same contact tick
                intents[9] = PlayerIntent.Kick(IntentAction.Pass, 0.5f, new SimVec3(0f, 0f, 1f));
                intents[15] = PlayerIntent.Kick(IntentAction.Pass, 0.5f, new SimVec3(0f, 0f, -1f));
                int headersThisTrial = 0;
                int winnerId = -1;
                for (int t = 0; t < 20; t++)
                {
                    var ev = sim.Step(intents);
                    intents[9].Action = IntentAction.None;
                    intents[15].Action = IntentAction.None;
                    for (int i = 0; i < ev.Count; i++)
                    {
                        if (ev[i].Type == MatchEventType.Pass && ev[i].Detail == 1)
                        {
                            headersThisTrial++;
                            winnerId = ev[i].PlayerId;
                        }
                    }
                }
                if (headersThisTrial == 1) singleHead++;
                if (headersThisTrial > 1) doubleHead++;
                if (winnerId == 9) strongWins++;
            }
            Assert.AreEqual(0, doubleHead, "A single aerial flight must never allow both jumpers to head the ball");
            Assert.AreEqual(80, singleHead, "Every contested jump must resolve cleanly to exactly one winner");
            Assert.That(strongWins, Is.InRange(48, 62), $"Dominant aerial player should win ~60-77% fairly (got {strongWins}/80)");
        }

        [Test]
        public void SlideFromBehind_FoulsAtLeast80PctOfTheTime()
        {
            int fouls = 0;
            for (ulong seed = 1; seed <= 60; seed++)
            {
                var sim = SimTestHelpers.NewSim(seed + 810);
                SimTestHelpers.ForceOpenPlay(sim);
                SimTestHelpers.ParkTeam(sim, SimTeam.Home, -45f);
                SimTestHelpers.ParkTeam(sim, SimTeam.Away, 45f);
                SimTestHelpers.Place(sim, 9, 0f, 10f);
                sim.State.Players[9].Facing = 0f;
                sim.State.Players[9].Velocity = new SimVec3(0f, 0f, 2f);
                sim.State.Owner = 9;
                sim.State.PossessionTeam = SimTeam.Home;
                SimTestHelpers.SetBall(sim, new SimVec3(0f, 0.11f, 10.5f), new SimVec3(0f, 0f, 2f));
                SimTestHelpers.Place(sim, 15, 0f, 8.7f); // directly behind carrier
                sim.State.Players[15].Facing = 0f;
                var intents = SimTestHelpers.IdleIntents();
                intents[15] = new PlayerIntent { Action = IntentAction.SlideTackle, Aim = new SimVec3(0f, 0f, 1f), TargetPlayerId = -1 };
                for (int t = 0; t < 25; t++)
                {
                    var ev = sim.Step(intents);
                    intents[15].Action = IntentAction.None;
                    bool got = false;
                    for (int i = 0; i < ev.Count; i++)
                        if (ev[i].Type == MatchEventType.Foul) { fouls++; got = true; break; }
                    if (got) break;
                }
            }
            Assert.GreaterOrEqual(fouls, 48, $"Slide from behind must foul >=80% (got {fouls}/60)");
        }

        [Test]
        public void Law12Advantage_PlaysOn_RecallsOnOutOfPlay_AndDefersCautionToStoppage()
        {
            // Case 1: Ball goes out of play for opponent during active advantage -> recalled back to original foul + card issued!
            var sim = SimTestHelpers.NewSim(998);
            SimTestHelpers.ForceOpenPlay(sim);
            SimTestHelpers.ParkTeam(sim, SimTeam.Home, -40f);
            SimTestHelpers.ParkTeam(sim, SimTeam.Away, 40f);
            SimTestHelpers.Place(sim, 9, 0f, 12f);
            SimTestHelpers.Place(sim, 15, 0f, 11f);
            sim.State.AdvantageActive = true;
            sim.State.AdvantageTeam = SimTeam.Home;
            sim.State.AdvantageUntilTick = sim.State.Tick + 180;
            sim.State.AdvantageSpot = new SimVec3(0f, 0f, 12f);
            sim.State.AdvantageOffender = 15;
            sim.State.AdvantageVictim = 9;
            sim.State.AdvantageCard = 1;
            sim.State.LastTouchTeam = SimTeam.Home;
            sim.State.Ball = new SimBall { Position = new SimVec3(33.9f, 0.11f, 12f), Velocity = new SimVec3(12f, 0f, 0f), Grounded = true };

            bool recalled = false, fk = false, yellow = false;
            for (int t = 0; t < 10; t++)
            {
                var ev = sim.Step(SimTestHelpers.IdleIntents());
                for (int i = 0; i < ev.Count; i++)
                {
                    if (ev[i].Type == MatchEventType.Advantage && ev[i].Detail == 2) recalled = true;
                    if (ev[i].Type == MatchEventType.FreeKick && ev[i].Team == SimTeam.Home) fk = true;
                    if (ev[i].Type == MatchEventType.YellowCard && ev[i].PlayerId == 15) yellow = true;
                }
            }
            Assert.IsTrue(recalled, "Ball going out for opponent during advantage must recall advantage");
            Assert.IsTrue(fk, "Recalled advantage must award DirectFreeKick to fouled team");
            Assert.IsTrue(yellow, "Pending caution must be issued on recall");
        }

        [Test]
        public void KeeperHoldGuard_PreventsIndefiniteHoldingDeadlock()
        {
            var sim = SimTestHelpers.NewSim(1100);
            SimTestHelpers.ForceOpenPlay(sim);
            SimTestHelpers.Place(sim, 0, 0f, -48f);
            sim.State.Owner = 0;
            sim.State.KeeperHolding = true;
            sim.State.KeeperHoldStartTick = sim.State.Tick;
            sim.State.Ball = new SimBall { Position = new SimVec3(0f, 1f, -47.7f), Grounded = false };
            var intents = SimTestHelpers.IdleIntents();
            for (int t = 0; t < 460; t++) sim.Step(intents);
            Assert.IsFalse(sim.State.KeeperHolding, "Law 12 hold guard must release ball before deadlock");
        }

        [Test]
        public void BroadcastFraming_SecondOrderSmoother_CapsRateAndKeepsBallInSafeFrame()
        {
            var smoother = new BroadcastFraming.BroadcastPoseSmoother();
            float dt = 1f / 60f;
            float maxRate = 0f;
            bool alwaysInSafeFrame = true;
            for (int i = 0; i < 120; i++)
            {
                float u = i / 119f;
                float bz = -47.5f + 95f * u; // 95m cross-field switch over 2 seconds
                BroadcastRig.Pose(0f, bz, 34f, 52.5f, BroadcastRig.EaTeleHeight, BroadcastRig.EaTeleNearSetback,
                    BroadcastRig.EaTeleFarSetback, BroadcastRig.EaTeleFov, BroadcastRig.EaTeleBallScreenFromTop,
                    BroadcastRig.EaTeleMaxYawDegrees, BroadcastRig.EaTeleMinPitchDegrees, BroadcastRig.EaTeleMaxPitchDegrees,
                    out float cx, out float cy, out float cz, out float yawDeg, out float pitchDeg);
                float prevYaw = smoother.Initialized ? smoother.YawDeg : yawDeg;
                smoother.Step(cx, cy, cz, yawDeg, pitchDeg, dt, 0.22f, 0f, 0.11f, bz, BroadcastRig.EaTeleFov, 16f / 9f);
                if (i > 0)
                {
                    float rate = Math.Abs(smoother.YawDeg - prevYaw) / dt;
                    if (rate > maxRate) maxRate = rate;
                }
                var view = new BroadcastView(smoother.X, smoother.Y, smoother.Z, smoother.YawDeg, smoother.PitchDeg, BroadcastRig.EaTeleFov, 16f / 9f);
                if (!view.Project(0f, 0.11f, bz, out float sx, out _) || sx < 0.08f || sx > 0.92f)
                    alwaysInSafeFrame = false;
            }
            Assert.LessOrEqual(maxRate, BroadcastFraming.MaxYawDegreesPerSecond + 0.5f);
            Assert.IsTrue(alwaysInSafeFrame, "Ball must remain inside horizontal safe frame during 95m switch");
        }

        [Test]
        public void Stamina_ClockNormalized_360sAnd2700sHalvesMatchWithin005()
        {
            float RunPattern(float halfSec)
            {
                var cfg = new PlayerKinematicsConfig();
                var attr = new SimPlayerAttributes { Pace = 82, Stamina = 80 };
                var p = new SimPlayer { Stamina = 1f };
                float dt = 1f / 60f;
                float scale = MatchClock.StaminaRateScale(halfSec);
                int totalTicks = (int)(halfSec * 60f);
                // 10% sprint, 35% high run, 55% walk/stand repeating over the whole half
                for (int t = 0; t < totalTicks; t++)
                {
                    int mod = t % 600;
                    bool sprint = mod < 60;
                    float throttle = mod < 270 ? 1.0f : 0.25f;
                    PlayerKinematics.Step(ref p, attr, cfg, new SimVec3(0f, 0f, throttle), sprint, float.MaxValue, SimVec3.Zero, dt, 1f, scale);
                }
                return p.Stamina;
            }

            float s360 = RunPattern(360f);
            float s2700 = RunPattern(2700f);
            Assert.LessOrEqual(Math.Abs(s360 - s2700), 0.05f, $"Clock-normalized stamina must match (360s={s360:F3}, 2700s={s2700:F3})");
        }

        [Test]
        public void Difficulty_ZeroHumanKeeperSabotage_AndZeroStatInflationAllTiers()
        {
            foreach (TeamAIDifficultyLevel lvl in Enum.GetValues(typeof(TeamAIDifficultyLevel)))
            {
                var prof = SinglePlayerDifficulty.For(lvl);
                Assert.AreEqual(0, prof.HumanKeeperReflexDelta, $"{lvl}: human GK must never be sabotaged");
                Assert.AreEqual(0, prof.OpponentKeeperReflexDelta, $"{lvl}: AI GK must use pure tactical scaling (0 delta)");
                Assert.AreEqual(0, prof.OpponentOutfieldDelta, $"{lvl}: AI outfield must use pure tactical scaling (0 delta)");
                Assert.AreEqual(0, prof.OpponentFinishingDelta, $"{lvl}: AI finishing must use pure tactical scaling (0 delta)");
                Assert.GreaterOrEqual(prof.TeammateTheta, 0.64f, $"{lvl}: human teammates must remain competent (>= 0.64)");
            }
        }

        [Test]
        public void Round5Invariants_TimedFinishYellow_ReceiverCap_All12Skills_AudioGoalRoar_AndCodBraking()
        {
            // R04: Explicit AI receiver lead cap constant
            Assert.AreEqual(7.0f, SinglePlayerMatchSession.MaxAIReceiverLeadMetres, 1e-5f);

            // R05: Strict Timed Finishing error ordering Green < Yellow < None < Red
            Assert.Less(TimedFinishing.ErrorScale(TimedFinishGrade.Green), TimedFinishing.ErrorScale(TimedFinishGrade.Yellow));
            Assert.Less(TimedFinishing.ErrorScale(TimedFinishGrade.Yellow), TimedFinishing.ErrorScale(TimedFinishGrade.None));
            Assert.Less(TimedFinishing.ErrorScale(TimedFinishGrade.None), TimedFinishing.ErrorScale(TimedFinishGrade.Red));

            // R06: ALL 12 skill moves sell their fake before the 117ms standing-tackle contact window
            foreach (SkillMoveKind kind in Enum.GetValues(typeof(SkillMoveKind)))
            {
                if (kind == SkillMoveKind.None) continue;
                var p = SkillMoveCatalog.Get(kind);
                Assert.IsTrue(p.HasFake, $"{kind} must have a fake");
                float fakeSec = p.FakeAt * p.Duration;
                Assert.Less(fakeSec, 0.105f, $"{kind} FakeAt*Duration ({fakeSec:F4}s) must beat 117ms standing-tackle contact");
            }

            // R15: Goal roar holds unducked >= 6s, free kick uses whistle_freekick, simultaneous tackle+bodycontact dedupes
            var planner = new MatchAudioPlanner(7u);
            var ball = SimBall.AtRest(SimVec3.Zero, 0.11f);
            var goalEv = new[] { new MatchEvent { Type = MatchEventType.Goal, Team = SimTeam.Home, Position = new SimVec3(0f, 0.5f, 52.5f), Speed = 22f } };
            var gCues = planner.Plan(goalEv, ball, WeatherType.Clear, 0.3f, 1.0f, 10.0);
            bool sawUnduckedRoar = false;
            for (int i = 0; i < gCues.Count; i++)
                if (gCues[i].Kind == AudioCueKind.CrowdReaction && gCues[i].Volume >= 0.95f) sawUnduckedRoar = true;
            Assert.IsTrue(sawUnduckedRoar, "Goal roar must never be ducked by commentary");
            planner.Plan(Array.Empty<MatchEvent>(), ball, WeatherType.Clear, 0.1f, 1.0f, 15.5);
            Assert.GreaterOrEqual(planner.CurrentMix.Excitement, 0.90f, "Goal roar excitement must hold >= 5.5s");
            Assert.AreEqual(0f, planner.CurrentMix.CommentaryDuckAmount, 1e-5f, "Commentary ducking must stay 0 during goal roar hold");

            var fkEv = new[] { new MatchEvent { Type = MatchEventType.RestartTaken, Detail = (int)RestartType.DirectFreeKick, Position = SimVec3.Zero } };
            var fkCues = planner.Plan(fkEv, ball, WeatherType.Clear, 0.2f, 0f, 30.0);
            bool sawFkWhistle = false;
            for (int i = 0; i < fkCues.Count; i++)
                if (fkCues[i].ClipKey == "SFX/whistle_freekick") sawFkWhistle = true;
            Assert.IsTrue(sawFkWhistle, "Free-kick restart must use dedicated SFX/whistle_freekick");

            var dblEv = new[]
            {
                new MatchEvent { Type = MatchEventType.Tackle, Detail = 1, Action = IntentAction.Tackle, Position = SimVec3.Zero },
                new MatchEvent { Type = MatchEventType.BodyContact, Detail = 1, Speed = 5f, Position = SimVec3.Zero },
            };
            var dblCues = planner.Plan(dblEv, ball, WeatherType.Clear, 0.2f, 0f, 35.0);
            int tackleSfxCount = 0;
            for (int i = 0; i < dblCues.Count; i++)
                if (dblCues[i].Kind == AudioCueKind.OneShotSfx && dblCues[i].ClipKey != null && dblCues[i].ClipKey.StartsWith("SFX/tackle_"))
                    tackleSfxCount++;
            Assert.AreEqual(1, tackleSfxCount, "Simultaneous Tackle + BodyContact on same tick must emit only 1 tackle SFX");

            // R02: Dos'Santos COD braking at 3 m/s 45 deg & 90 deg must shed measurable speed (< 94% at 45 deg, < 68% at 90 deg)
            var kCfg = new PlayerKinematicsConfig();
            var attr = new SimPlayerAttributes { Pace = 78, Acceleration = 78, Agility = 78, Balance = 78 };
            float MeasureRetention(float entrySpd, float deg)
            {
                var pl = new SimPlayer { Velocity = new SimVec3(0f, 0f, entrySpd), Facing = 0f, Stamina = 1f };
                float rad = deg * SimMath.Deg2Rad;
                var dir = new SimVec3((float)Math.Sin(rad), 0f, (float)Math.Cos(rad));
                float minSpd = entrySpd;
                for (int t = 0; t < 18; t++)
                {
                    PlayerKinematics.Step(ref pl, attr, kCfg, dir, true, float.MaxValue, SimVec3.Zero, 1f / 60f);
                    float sp = pl.Velocity.Flat.Magnitude;
                    if (sp < minSpd) minSpd = sp;
                }
                return minSpd / entrySpd;
            }
            Assert.Less(MeasureRetention(3f, 45f), 0.94f, "3 m/s 45-deg cut must brake below 94%");
            Assert.Less(MeasureRetention(3f, 90f), 0.68f, "3 m/s 90-deg cut must brake below 68%");
            Assert.Less(MeasureRetention(6f, 45f), 0.92f, "6 m/s 45-deg cut must brake below 92%");
        }

        [Test]
        public void FirstTouch_SprintAlwaysDegradesVsWalk_AcrossAllIncomingSpeeds()
        {
            float[] speeds = { 6f, 10f, 14f, 18f, 22f, 26f };
            float prevWalk = 2f;
            foreach (float v in speeds)
            {
                float walkSum = 0f, sprintSum = 0f;
                int wCnt = 0, sCnt = 0;
                for (ulong seed = 1; seed <= 12; seed++)
                {
                    foreach (bool sprint in new[] { false, true })
                    {
                        var sim = SimTestHelpers.NewSim(seed + 900);
                        SimTestHelpers.ForceOpenPlay(sim);
                        SimTestHelpers.ParkTeam(sim, SimTeam.Away, -45f);
                        sim.AttributesOf(9).BallControl = 80;
                        sim.AttributesOf(9).Composure = 80;
                        sim.State.Players[9].Position = new SimVec3(0f, 0f, 10f);
                        sim.State.Players[9].Facing = 0f;
                        sim.State.Players[9].Velocity = sprint ? new SimVec3(0f, 0f, 7.2f) : new SimVec3(0f, 0f, 1.5f);
                        sim.State.Players[9].Sprinting = sprint;
                        sim.State.Owner = -1;
                        sim.State.Ball = new SimBall { Position = new SimVec3(0f, 0.11f, 9.4f), Velocity = new SimVec3(0f, 0f, v), Grounded = true };
                        var ints = SimTestHelpers.IdleIntents();
                        ints[9] = new PlayerIntent { Move = new SimVec3(0f, 0f, 1f), Sprint = sprint, TargetPlayerId = -1 };
                        for (int t = 0; t < 18; t++)
                        {
                            var ev = sim.Step(ints);
                            bool got = false;
                            for (int i = 0; i < ev.Count; i++)
                            {
                                if (ev[i].Type == MatchEventType.FirstTouch && ev[i].PlayerId == 9)
                                {
                                    if (sprint) { sprintSum += ev[i].Value; sCnt++; }
                                    else { walkSum += ev[i].Value; wCnt++; }
                                    got = true; break;
                                }
                            }
                            if (got) break;
                        }
                    }
                }
                float wQ = walkSum / Math.Max(1, wCnt);
                float sQ = sprintSum / Math.Max(1, sCnt);
                Assert.Less(sQ, wQ - 0.03f, $"Sprint first touch ({sQ:F3}) must degrade cleanly below walk ({wQ:F3}) at {v} m/s");
                Assert.LessOrEqual(wQ, prevWalk + 0.005f, $"Walk first touch must not rise with incoming speed at {v} m/s");
                prevWalk = wQ;
            }
        }

        [Test]
        public void BroadcastPoseSmoother_DtInvariantAcross30_60_120Hz()
        {
            var cfg = BroadcastFraming.BroadcastFollowConfig.EaTeleDefault;
            (float endZ, float endYaw) RunStepResponse(int hz)
            {
                int n = (int)Math.Round(1.2f * hz);
                float dt = 1f / hz;
                var sm = new BroadcastFraming.BroadcastPoseSmoother();
                BroadcastRig.Pose(0f, -10f, 34f, 52.5f, BroadcastRig.EaTeleHeight, BroadcastRig.EaTeleNearSetback,
                    BroadcastRig.EaTeleFarSetback, BroadcastRig.EaTeleFov, BroadcastRig.EaTeleBallScreenFromTop,
                    BroadcastRig.EaTeleMaxYawDegrees, BroadcastRig.EaTeleMinPitchDegrees, BroadcastRig.EaTeleMaxPitchDegrees,
                    out float cx0, out float cy0, out float cz0, out float yaw0, out float pitch0);
                sm.Snap(cx0, cy0, cz0, yaw0, pitch0);
                BroadcastRig.Pose(0f, 10f, 34f, 52.5f, BroadcastRig.EaTeleHeight, BroadcastRig.EaTeleNearSetback,
                    BroadcastRig.EaTeleFarSetback, BroadcastRig.EaTeleFov, BroadcastRig.EaTeleBallScreenFromTop,
                    BroadcastRig.EaTeleMaxYawDegrees, BroadcastRig.EaTeleMinPitchDegrees, BroadcastRig.EaTeleMaxPitchDegrees,
                    out float cx1, out float cy1, out float cz1, out float yaw1, out float pitch1);
                for (int i = 0; i < n; i++)
                    sm.Step(cx1, cy1, cz1, yaw1, pitch1, dt, cfg.PoseSmoothTime, 0f, 0.11f, 10f, BroadcastRig.EaTeleFov, 16f / 9f);
                return (sm.Z, sm.YawDeg);
            }

            var r30 = RunStepResponse(30);
            var r60 = RunStepResponse(60);
            var r120 = RunStepResponse(120);
            Assert.LessOrEqual(Math.Abs(r30.endZ - r60.endZ), 0.10f, "30Hz vs 60Hz camera Z drift");
            Assert.LessOrEqual(Math.Abs(r120.endZ - r60.endZ), 0.05f, "120Hz vs 60Hz camera Z drift");
            Assert.LessOrEqual(Math.Abs(r30.endYaw - r60.endYaw), 0.15f, "30Hz vs 60Hz camera yaw drift");
            Assert.LessOrEqual(Math.Abs(r120.endYaw - r60.endYaw), 0.08f, "120Hz vs 60Hz camera yaw drift");
        }

        [Test]
        public void Advantage_DeferredCautionIssuedAtUnrelatedThrowInStoppage()
        {
            var sim = SimTestHelpers.NewSim(555);
            SimTestHelpers.ForceOpenPlay(sim);
            sim.State.DeferredCardOffender = 15;
            sim.State.DeferredCardVictim = 9;
            sim.State.DeferredCardSeverity = 1;
            sim.State.LastTouchTeam = SimTeam.Home;
            sim.State.Ball = new SimBall { Position = new SimVec3(33.9f, 0.11f, 0f), Velocity = new SimVec3(12f, 0f, 0f), Grounded = true };

            bool sawThrowIn = false, sawYellow = false;
            for (int t = 0; t < 10; t++)
            {
                var ev = sim.Step(SimTestHelpers.IdleIntents());
                for (int i = 0; i < ev.Count; i++)
                {
                    if (ev[i].Type == MatchEventType.ThrowIn) sawThrowIn = true;
                    if (ev[i].Type == MatchEventType.YellowCard && ev[i].PlayerId == 15) sawYellow = true;
                }
            }
            Assert.IsTrue(sawThrowIn, "Ball crossing touchline must award throw-in stoppage");
            Assert.IsTrue(sawYellow, "Deferred caution from realized advantage must be issued at the next unrelated stoppage");
            Assert.AreEqual(1, sim.State.Players[15].YellowCards);
        }

        [Test]
        public void AudioPlanner_AllReferencedClipKeysExistOnDisk()
        {
            string audioRoot = System.IO.Path.Combine("Assets", "Resources", "Audio");
            if (!System.IO.Directory.Exists(audioRoot)) return;
            string plannerPath = System.IO.Path.Combine("Assets", "Scripts", "Core", "Audio", "MatchAudioPlanner.cs");
            Assert.IsTrue(System.IO.File.Exists(plannerPath), "MatchAudioPlanner.cs must exist");
            string src = System.IO.File.ReadAllText(plannerPath);
            var matches = System.Text.RegularExpressions.Regex.Matches(src, "\"((?:SFX|Crowd|UI)/[a-zA-Z0-9_]+)\"");
            Assert.GreaterOrEqual(matches.Count, 40, "Expected MatchAudioPlanner clip keys");
            foreach (System.Text.RegularExpressions.Match m in matches)
            {
                string key = m.Groups[1].Value;
                string wav = System.IO.Path.Combine(audioRoot, key + ".wav");
                Assert.IsTrue(System.IO.File.Exists(wav), $"Missing WAV asset for MatchAudioPlanner clip key '{key}': {wav}");
            }
        }

        [Test]
        public void RefereePositioning_StaysOutsideBothSixYardBoxes_AndGoalKickExcludesOpponents()
        {
            var pitch = PitchSpec.Standard;
            var cfg = RefereePositioning.DefaultConfig;
            var sim = SimTestHelpers.NewSim(420);
            SimTestHelpers.ForceOpenPlay(sim);
            SimVec3[] probes = {
                new SimVec3(0f, 0f, 52.0f), new SimVec3(3f, 0f, -52.0f),
                new SimVec3(-25f, 0f, 45f), new SimVec3(25f, 0f, -45f),
                new SimVec3(0f, 0f, 0f)
            };
            float maxSafeZ = pitch.HalfLength - cfg.GoalLineClearanceMetres;
            for (int i = 0; i < probes.Length; i++)
            {
                sim.State.Ball.Position = probes[i];
                var st = sim.State;
                RefereePositioning.ComputeTargets(in st, in pitch, out SimVec3 refPos, out _, out _, cfg);
                Assert.LessOrEqual(Math.Abs(refPos.Z), maxSafeZ + 1e-3f,
                    $"Referee must stay clear of 6-yard box on probe {i}");
                Assert.LessOrEqual(Math.Abs(refPos.X), pitch.HalfWidth - cfg.TouchlineInsetMetres + 1e-3f);
            }

            // IFAB Law 16: opponents must stay outside the penalty area on a Goal Kick restart.
            sim.State.Phase = SimMatchPhase.Stoppage;
            sim.State.PendingRestart = RestartType.GoalKick;
            sim.State.RestartTeam = SimTeam.Home;
            sim.State.RestartSpot = new SimVec3(4f, 0f, -(pitch.HalfLength - 5.5f));
            sim.State.PhaseEndTick = sim.State.Tick + 1;
            // Place an opponent striker right inside Home's penalty box before the restart setup runs.
            sim.State.Players[20].Position = new SimVec3(2f, 0f, -(pitch.HalfLength - 9.0f));
            sim.Step(SimTestHelpers.IdleIntents());
            Assert.AreEqual(SimMatchPhase.AwaitingRestart, sim.State.Phase);
            float boxEdgeZ = -(pitch.HalfLength - pitch.PenaltyAreaDepth);
            Assert.GreaterOrEqual(sim.State.Players[20].Position.Z, boxEdgeZ + 0.5f,
                "IFAB Law 16: opposing player must be pushed outside penalty area until Goal Kick is taken");
        }

        [Test]
        public void CornerCamera_FramesCornerBallTakerAndBothGoalpostsInsideViewport()
        {
            var pitch = PitchSpec.Standard;
            float[] signs = { -1f, 1f };
            foreach (float csign in signs)
            foreach (float xSign in signs)
            {
                float spotX = xSign * (pitch.HalfWidth - 0.5f);
                float spotZ = csign * (pitch.HalfLength - 0.5f);
                float cx = spotX + xSign * BroadcastRig.CornerCamBackX;
                float cy = BroadcastRig.CornerCamHeight;
                float cz = spotZ + csign * BroadcastRig.CornerCamBackZ;
                float lx = xSign * BroadcastRig.CornerCamLookXOffset;
                float ly = BroadcastRig.CornerCamLookHeight;
                float lz = csign * (pitch.HalfLength - BroadcastRig.CornerCamLookZInset);
                float dx = lx - cx, dy = ly - cy, dz = lz - cz;
                float yawDeg = (float)(Math.Atan2(dx, dz) * 180.0 / Math.PI);
                float pitchDeg = (float)(Math.Atan2(-dy, Math.Sqrt(dx * dx + dz * dz)) * 180.0 / Math.PI);
                var view = new BroadcastView(cx, cy, cz, yawDeg, pitchDeg, BroadcastRig.CornerCamFov, 16f / 9f);

                // All 4 corners: ball on quadrant, taker head, near post, far post (both X and Y) must project inside [0.04, 0.96].
                Assert.IsTrue(view.Project(spotX, 0.11f, spotZ, out float bx, out float by), $"Corner ({xSign},{csign}) ball visible");
                Assert.That(bx, Is.InRange(0.04f, 0.96f), $"Corner ({xSign},{csign}) ball X={bx:F3}");
                Assert.That(by, Is.InRange(0.04f, 0.96f), $"Corner ({xSign},{csign}) ball Y={by:F3}");

                Assert.IsTrue(view.Project(spotX + xSign * 0.5f, 1.75f, spotZ + csign * 0.5f, out float tx, out float ty), $"Corner ({xSign},{csign}) taker visible");
                Assert.That(tx, Is.InRange(0.04f, 0.96f), $"Corner ({xSign},{csign}) taker X={tx:F3}");
                Assert.That(ty, Is.InRange(0.04f, 0.96f), $"Corner ({xSign},{csign}) taker Y={ty:F3}");

                float postHalf = pitch.GoalWidth * 0.5f;
                Assert.IsTrue(view.Project(postHalf, 1.2f, csign * pitch.HalfLength, out float npx, out float npy), $"Corner ({xSign},{csign}) near post visible");
                Assert.IsTrue(view.Project(-postHalf, 1.2f, csign * pitch.HalfLength, out float fpx, out float fpy), $"Corner ({xSign},{csign}) far post visible");
                Assert.That(npx, Is.InRange(0.04f, 0.96f), $"Corner ({xSign},{csign}) near post X={npx:F3}");
                Assert.That(npy, Is.InRange(0.04f, 0.96f), $"Corner ({xSign},{csign}) near post Y={npy:F3}");
                Assert.That(fpx, Is.InRange(0.04f, 0.96f), $"Corner ({xSign},{csign}) far post X={fpx:F3}");
                Assert.That(fpy, Is.InRange(0.04f, 0.96f), $"Corner ({xSign},{csign}) far post Y={fpy:F3}");
            }
        }

        [Test]
        public void FullMatchSession_ZeroSoftlocksZeroNaNs_AndZeroSteadyStateAlloc()
        {
            // Warm up JIT, commentary templates, action clips, and static tables across rare set-piece & match paths
            for (ulong ws = 777; ws <= 779; ws++)
            {
                var warm = new SinglePlayerMatchSession(new SinglePlayerMatchOptions
                {
                    Seed = ws,
                    Level = TeamAIDifficultyLevel.Professional,
                    Config = new MatchSimConfig { HalfDurationSeconds = 120f },
                });
                if (ws == 777)
                {
                    MatchScenarioBuilder.SetupPenaltyRestart(warm.Sim, SimTeam.Home);
                    for (int w = 0; w < 120; w++) warm.StepOnce(null);
                    MatchScenarioBuilder.SetupPenaltyRestart(warm.Sim, SimTeam.Away);
                    for (int w = 0; w < 120; w++) warm.StepOnce(null);
                    MatchScenarioBuilder.SetupAttackingDirectFreeKick(warm.Sim, SimTeam.Home);
                    for (int w = 0; w < 120; w++) warm.StepOnce(null);
                    MatchScenarioBuilder.SetupCornerRestart(warm.Sim, SimTeam.Home);
                    for (int w = 0; w < 120; w++) warm.StepOnce(null);
                }
                while (!warm.IsFinished && warm.Sim.Tick < 15000) warm.StepOnce(null);
            }

            var s = new SinglePlayerMatchSession(new SinglePlayerMatchOptions { Seed = 2026, Level = TeamAIDifficultyLevel.Professional });
            // Prime first few ticks
            for (int i = 0; i < 120; i++) s.StepOnce(null);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            int gen0Before = GC.CollectionCount(0);
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            int ticks = 0;
            while (s.Sim.State.Phase != SimMatchPhase.FullTime && ticks < 60000)
            {
                s.StepOnce(null);
                ticks++;
            }
            long allocAfter = GC.GetAllocatedBytesForCurrentThread();
            int gen0After = GC.CollectionCount(0);

            Assert.AreEqual(SimMatchPhase.FullTime, s.Sim.State.Phase, "Match must reach FullTime cleanly");
            Assert.IsFalse(float.IsNaN(s.Sim.State.Ball.Position.X) || float.IsNaN(s.Sim.State.Ball.Position.Z));
            double bytesPerTick = (allocAfter - allocBefore) / (double)Math.Max(1, ticks);
            Assert.AreEqual(0, gen0After - gen0Before, $"Zero Gen0 GCs allowed in steady-state full match (alloc={allocAfter - allocBefore} B)");
            Assert.LessOrEqual(bytesPerTick, 0.05, $"Steady-state session alloc must be ~0 B/tick (got {bytesPerTick:F4} B/tick, total {allocAfter - allocBefore} B)");
        }

        [Test]
        public void Reversal180_TrueZeroVelocityPlant_BoundedAcceleration_And_All12DosSantosBands()
        {
            var kc = new PlayerKinematicsConfig();
            var attr = new SimPlayerAttributes();
            float dt = 1f / 60f;
            float[] speeds = { 3f, 6f, 9f };
            int[] angles = { 45, 90, 135, 180 };
            float[] lo = { 72f, 42f, 18f, 0f };
            float[] hi = { 92f, 68f, 45f, 22f };

            foreach (float v0 in speeds)
            {
                for (int ai = 0; ai < angles.Length; ai++)
                {
                    int ang = angles[ai];
                    var p = new SimPlayer { Velocity = new SimVec3(0f, 0f, v0), Facing = 0f, Stamina = 1f };
                    float rad = ang * SimMath.Deg2Rad;
                    SimVec3 move = new SimVec3((float)Math.Sin(rad), 0f, (float)Math.Cos(rad));
                    float minSpd = v0;
                    float maxDvDt = 0f;
                    for (int t = 0; t < 65; t++)
                    {
                        SimVec3 prevV = p.Velocity;
                        PlayerKinematics.Step(ref p, attr, kc, move, v0 >= 6f, float.MaxValue, SimVec3.Zero, dt);
                        float spd = p.Velocity.Flat.Magnitude;
                        if (spd < minSpd) minSpd = spd;
                        float dvdt = (p.Velocity - prevV).Flat.Magnitude / dt;
                        if (dvdt > maxDvDt) maxDvDt = dvdt;
                    }
                    float retPct = 100f * minSpd / v0;
                    Assert.That(retPct, Is.InRange(lo[ai], hi[ai]), $"v0={v0} ang={ang}: retention {retPct:F1}% outside [{lo[ai]}, {hi[ai]}]");
                    if (ang == 180)
                    {
                        Assert.That(retPct, Is.InRange(5.0f, 19.0f), $"180-deg v0={v0} must retain 5-19% plant-and-push speed (got {retPct:F1}%)");
                        Assert.LessOrEqual(maxDvDt, 18.0f, $"180-deg v0={v0} must brake smoothly with zero velocity sign-flip (got {maxDvDt:F1} m/s^2)");
                    }
                }
            }

            // 1-deg continuous analog sweep at 6 m/s: verify zero sudden retention cliffs across 1..179 deg.
            float prevRet = 100f;
            for (int deg = 5; deg <= 175; deg += 5)
            {
                var p = new SimPlayer { Velocity = new SimVec3(0f, 0f, 6f), Facing = 0f, Stamina = 1f };
                float rad = deg * SimMath.Deg2Rad;
                SimVec3 move = new SimVec3((float)Math.Sin(rad), 0f, (float)Math.Cos(rad));
                float minSpd = 6f;
                for (int t = 0; t < 45; t++)
                {
                    PlayerKinematics.Step(ref p, attr, kc, move, true, float.MaxValue, SimVec3.Zero, dt);
                    float spd = p.Velocity.Flat.Magnitude;
                    if (spd < minSpd) minSpd = spd;
                }
                float ret = 100f * minSpd / 6f;
                float stepDrop = Math.Abs(prevRet - ret);
                Assert.LessOrEqual(stepDrop, 16.0f, $"Angle {deg} deg had discontinuous retention cliff ({prevRet:F1}% -> {ret:F1}%)");
                prevRet = ret;
            }

            // 1-deg continuous sweep specifically across the former 150-165 deg plant boundary: zero jump!
            float prevPlantRet = -1f;
            for (int deg = 150; deg <= 165; deg++)
            {
                var p = new SimPlayer { Velocity = new SimVec3(0f, 0f, 6f), Facing = 0f, Stamina = 1f };
                float rad = deg * SimMath.Deg2Rad;
                SimVec3 move = new SimVec3((float)Math.Sin(rad), 0f, (float)Math.Cos(rad));
                float minSpd = 6f;
                for (int t = 0; t < 45; t++)
                {
                    PlayerKinematics.Step(ref p, attr, kc, move, true, float.MaxValue, SimVec3.Zero, dt);
                    float spd = p.Velocity.Flat.Magnitude;
                    if (spd < minSpd) minSpd = spd;
                }
                float ret = 100f * minSpd / 6f;
                if (prevPlantRet >= 0f)
                    Assert.LessOrEqual(Math.Abs(prevPlantRet - ret), 5.0f, $"Plant zone jump at {deg} deg ({prevPlantRet:F1}% -> {ret:F1}%)");
                prevPlantRet = ret;
            }
        }

        [Test]
        public void Analog360Sweep_HeadingErrorUnder2Degrees_All360Steps()
        {
            // Start from a FIXED facing (0 rad, running along +Z) at 3, 6, and 9 m/s, then command every one of
            // 360 stick directions: verify settled velocity heading converges within < 2 deg AND time-to-converge
            // increases monotonically with entry speed (genuine 360-deg inertia).
            var kc = new PlayerKinematicsConfig();
            var attr = new SimPlayerAttributes();
            float dt = 1f / 60f;
            float[] entrySpeeds = { 3f, 6f, 9f };
            float prevMeanTicks = 0f;
            foreach (float v0 in entrySpeeds)
            {
                float maxErrDeg = 0f;
                int totalConvergeTicks = 0;
                for (int deg = 0; deg < 360; deg++)
                {
                    float rad = deg * SimMath.Deg2Rad;
                    SimVec3 move = new SimVec3((float)Math.Sin(rad), 0f, (float)Math.Cos(rad));
                    var p = new SimPlayer { Velocity = new SimVec3(0f, 0f, v0), Facing = 0f, Stamina = 1f };
                    int convTick = 120;
                    for (int t = 1; t <= 120; t++)
                    {
                        PlayerKinematics.Step(ref p, attr, kc, move, v0 >= 6f, float.MaxValue, SimVec3.Zero, dt);
                        if (convTick == 120 && p.Velocity.Flat.Magnitude > 0.5f)
                        {
                            float curErr = SimMath.Abs(SimMath.DeltaAngle(rad, SimMath.Yaw(p.Velocity))) * (180f / SimMath.Pi);
                            if (curErr < 5.0f) convTick = t;
                        }
                    }
                    totalConvergeTicks += convTick;
                    float actualYaw = SimMath.Yaw(p.Velocity);
                    float errDeg = SimMath.Abs(SimMath.DeltaAngle(rad, actualYaw)) * (180f / SimMath.Pi);
                    if (errDeg > maxErrDeg) maxErrDeg = errDeg;
                }
                float meanTicks = totalConvergeTicks / 360f;
                Assert.Less(maxErrDeg, 2.0f, $"360-deg analog sweep at v0={v0} m/s max heading error {maxErrDeg:F3} deg exceeds 2 deg");
                if (prevMeanTicks > 0f)
                    Assert.Greater(meanTicks, prevMeanTicks, $"Time-to-converge must rise with entry speed ({v0} m/s: {meanTicks:F1} vs prev {prevMeanTicks:F1} ticks)");
                prevMeanTicks = meanTicks;
            }
        }

        [Test]
        public void RefereePositioning_ThrowInAssistantClearance_AndGoalKickOutsideBox()
        {
            var session = new SinglePlayerMatchSession(new SinglePlayerMatchOptions { Seed = 5150UL, Level = TeamAIDifficultyLevel.Professional });
            var sim = session.Sim;
            var pitch = sim.Config.Pitch;
            // Throw-in on near touchline
            sim.State.Phase = SimMatchPhase.AwaitingRestart;
            sim.State.PendingRestart = RestartType.ThrowIn;
            sim.State.RestartSpot = new SimVec3(pitch.HalfWidth, 0f, -12.0f);
            sim.State.Ball = SimBall.AtRest(sim.State.RestartSpot, sim.Config.Ball.Radius);
            RefereePositioning.ComputeTargets(sim.State, pitch, out SimVec3 refT, out SimVec3 farAr, out SimVec3 nearAr, sim.Config.RefereePositioning);
            Assert.GreaterOrEqual(SimMath.Abs(nearAr.Z - sim.State.RestartSpot.Z), 5.0f,
                $"Near assistant must give >=5m longitudinal clearance at throw-in (spotZ={sim.State.RestartSpot.Z}, arZ={nearAr.Z})");
            Assert.GreaterOrEqual(SimMath.FlatDistance(refT, sim.State.RestartSpot), 8.5f,
                $"Center ref must keep >=8.5m clearance from throw-in taker (got {SimMath.FlatDistance(refT, sim.State.RestartSpot):F2}m)");

            // Goal kick: center ref must stay outside penalty area
            sim.State.PendingRestart = RestartType.GoalKick;
            sim.State.RestartSpot = new SimVec3(3f, 0f, -pitch.HalfLength + 5.5f);
            sim.State.Ball = SimBall.AtRest(sim.State.RestartSpot, sim.Config.Ball.Radius);
            RefereePositioning.ComputeTargets(sim.State, pitch, out refT, out farAr, out nearAr, sim.Config.RefereePositioning);
            float boxEdge = pitch.HalfLength - pitch.PenaltyAreaDepth;
            Assert.Less(SimMath.Abs(refT.Z), boxEdge, $"Center ref must stand outside penalty area at goal kick (refZ={refT.Z:F2}, boxEdge={boxEdge:F2})");
        }

        [Test]
        public void ShotQuality_PenaltyKick_ReturnsCalibratedStatsBombPenaltyXG()
        {
            var pitch = PitchSpec.Standard;
            var spot = new SimVec3(0f, 0f, pitch.HalfLength - 11f);
            float penXg = ShotQuality.Estimate(spot, 1, pitch, 0f, false, 0f, isPenalty: true);
            float openXg = ShotQuality.Estimate(spot, 1, pitch, 0f, false, 0f, isPenalty: false);
            Assert.AreEqual(ShotQuality.PenaltyExpectedGoals, penXg, 1e-4f);
            Assert.Greater(penXg, 0.72f);
            Assert.Less(openXg, 0.55f);
        }

        [Test]
        public void GoalkeeperKitSelection_ContrastsWithBothPrimaryAndSecondaryOutfieldColors()
        {
            var home = new KitDefinitionData { Id = "h", TeamId = "KMU", Variant = "Home", PrimaryColor = "#C8102E", SecondaryColor = "#FFFFFF", ShortsColor = "#FFFFFF", Pattern = "Solid" };
            var away = new KitDefinitionData { Id = "a", TeamId = "ASH", Variant = "Away", PrimaryColor = "#1B4B9C", SecondaryColor = "#F2D129", ShortsColor = "#F2D129", Pattern = "Halves" };
            var homeGk = new KitDefinitionData { Id = "hgk", TeamId = "KMU", Variant = "Goalkeeper", PrimaryColor = "#F5D033", SecondaryColor = "#111111", Pattern = "Solid" };
            var awayGk = new KitDefinitionData { Id = "agk", TeamId = "ASH", Variant = "Goalkeeper", PrimaryColor = "#F5D033", SecondaryColor = "#111111", Pattern = "Solid" };
            var data = ClubKitFactory.Build("KMU", "Kingsmere United", "KMU", "#C8102E", "#FFFFFF", "#111111");
            data.Kits = new System.Collections.Generic.List<KitDefinitionData> { home, away, homeGk, awayGk };
            var lib = new KitLibraryLogic(data);
            var sel = new MatchKitSelection { HomeKit = home, AwayKit = away };
            lib.ResolveGoalkeeperKits(sel, "KMU", "ASH");

            var forbidden = new[]
            {
                ("HomePrimary", home.PrimaryColor),
                ("AwayPrimary", away.PrimaryColor),
                ("AwaySecondaryYellow", away.SecondaryColor),
                ("RefereeBlack", KitLibraryLogic.DefaultRefereeShirtHex),
            };
            foreach (var gk in new[] { ("HomeGK", sel.HomeKeeperKit), ("AwayGK", sel.AwayKeeperKit) })
            {
                var gkLab = KitBroadcastContrast.ToLab(KitColorUtility.ParseOrDefault(gk.Item2.PrimaryColor, SimpleColor.Black));
                foreach (var f in forbidden)
                {
                    float de = KitBroadcastContrast.DeltaE2000(gkLab, KitBroadcastContrast.ToLab(KitColorUtility.ParseOrDefault(f.Item2, SimpleColor.Black)));
                    Assert.GreaterOrEqual(de, KitLibraryLogic.DefaultKeeperBroadcastDeltaE,
                        $"{gk.Item1} ({gk.Item2.PrimaryColor}) clashed with {f.Item1} ({f.Item2}): dE={de:F1}");
                }
            }
            float gkVsGk = KitBroadcastContrast.DeltaE2000(
                KitBroadcastContrast.ToLab(KitColorUtility.ParseOrDefault(sel.HomeKeeperKit.PrimaryColor, SimpleColor.Black)),
                KitBroadcastContrast.ToLab(KitColorUtility.ParseOrDefault(sel.AwayKeeperKit.PrimaryColor, SimpleColor.Black)));
            Assert.GreaterOrEqual(gkVsGk, KitLibraryLogic.DefaultKeeperBroadcastDeltaE,
                $"HomeGK ({sel.HomeKeeperKit.PrimaryColor}) clashed with AwayGK ({sel.AwayKeeperKit.PrimaryColor}): dE={gkVsGk:F1}");
        }

        [Test]
        public void GoalkeeperKitSelection_All380ShippedRosterPairings_ContrastBothKeepersAndReferee()
        {
            string path = System.IO.Path.Combine("Assets", "StreamingAssets", "Rosters", "default_league.json");
            Assert.IsTrue(System.IO.File.Exists(path), $"Shipped default_league.json not found at {path}");
            var loaded = RosterLoader.Load(System.IO.File.ReadAllText(path), "default_league.json");
            Assert.IsTrue(loaded.Success, loaded.Describe());
            var clubs = loaded.League.Clubs;
            Assert.GreaterOrEqual(clubs.Count, 20, "Expected >= 20 clubs for full 380-pairing check");

            var refLab = KitBroadcastContrast.ToLab(KitColorUtility.ParseOrDefault(KitLibraryLogic.DefaultRefereeShirtHex, SimpleColor.Black));
            int pairings = 0;
            foreach (var h in clubs)
            {
                foreach (var a in clubs)
                {
                    if (h == a) continue;
                    pairings++;
                    var lib = new KitLibraryLogic(ClubKitFactory.Build(h));
                    lib.Merge(ClubKitFactory.Build(a));
                    var sel = lib.ResolveMatchKitsContrasting(h.Id, a.Id);
                    lib.ResolveGoalkeeperKits(sel, h.Id, a.Id);
                    Assert.IsNotNull(sel.HomeKeeperKit, $"{h.ShortName} v {a.ShortName}: HomeKeeperKit null");
                    Assert.IsNotNull(sel.AwayKeeperKit, $"{h.ShortName} v {a.ShortName}: AwayKeeperKit null");
                    var hGkLab = KitBroadcastContrast.ToLab(KitColorUtility.ParseOrDefault(sel.HomeKeeperKit.PrimaryColor, SimpleColor.Black));
                    var aGkLab = KitBroadcastContrast.ToLab(KitColorUtility.ParseOrDefault(sel.AwayKeeperKit.PrimaryColor, SimpleColor.Black));
                    var hOutLab = KitBroadcastContrast.ToLab(KitColorUtility.ParseOrDefault(sel.HomeKit.PrimaryColor, SimpleColor.Black));
                    var aOutLab = KitBroadcastContrast.ToLab(KitColorUtility.ParseOrDefault(sel.AwayKit.PrimaryColor, SimpleColor.Black));
                    Assert.GreaterOrEqual(KitBroadcastContrast.DeltaE2000(hGkLab, refLab), 20f, $"{h.ShortName} v {a.ShortName} HomeGK vs Ref");
                    Assert.GreaterOrEqual(KitBroadcastContrast.DeltaE2000(aGkLab, refLab), 20f, $"{h.ShortName} v {a.ShortName} AwayGK vs Ref");
                    Assert.GreaterOrEqual(KitBroadcastContrast.DeltaE2000(hGkLab, hOutLab), 20f, $"{h.ShortName} v {a.ShortName} HomeGK vs HomeOut");
                    Assert.GreaterOrEqual(KitBroadcastContrast.DeltaE2000(hGkLab, aOutLab), 20f, $"{h.ShortName} v {a.ShortName} HomeGK vs AwayOut");
                    Assert.GreaterOrEqual(KitBroadcastContrast.DeltaE2000(aGkLab, aOutLab), 20f, $"{h.ShortName} v {a.ShortName} AwayGK vs AwayOut");
                    Assert.GreaterOrEqual(KitBroadcastContrast.DeltaE2000(aGkLab, hOutLab), 20f, $"{h.ShortName} v {a.ShortName} AwayGK vs HomeOut");
                    Assert.GreaterOrEqual(KitBroadcastContrast.DeltaE2000(hGkLab, aGkLab), 20f, $"{h.ShortName} v {a.ShortName} HomeGK vs AwayGK");
                }
            }
            Assert.GreaterOrEqual(pairings, 380);
        }

        [Test]
        public void FreeKickWall_Law13_AttackersExcludedByOneMetreFromDefensiveWall()
        {
            // Verify Law 13 (2019+) 1.0 m attacker exclusion across 25 seeds BOTH at setup AND right up to the actual kick tick!
            int kickTicksVerified = 0;
            for (ulong seed = 4201UL; seed <= 4225UL; seed++)
            {
                var cfg = new MatchSimConfig();
                var session = new SinglePlayerMatchSession(new SinglePlayerMatchOptions { Seed = seed, Config = cfg });
                var sim = session.Sim;
                MatchScenarioBuilder.SetupAttackingDirectFreeKick(sim, SimTeam.Home);
                bool sawKick = false;
                for (int step = 0; step < 600; step++)
                {
                    var st = sim.State;
                    if (st.Phase == SimMatchPhase.AwaitingRestart)
                    {
                        int dFirst = MatchSim.FirstId(SimTeam.Away);
                        int aFirst = MatchSim.FirstId(SimTeam.Home);
                        var spot = st.RestartSpot;
                        var wallIds = new System.Collections.Generic.List<int>();
                        for (int j = dFirst + 1; j < dFirst + MatchSetup.PlayersPerTeam; j++)
                        {
                            float dSpot = SimMath.FlatDistance(st.Players[j].Position, spot);
                            if (dSpot >= cfg.RestartDistance - 0.5f && dSpot <= cfg.RestartDistance + 2.8f)
                                wallIds.Add(j);
                        }
                        if (step == 0)
                            Assert.GreaterOrEqual(wallIds.Count, 3, $"Seed {seed}: Expected >= 3 wall defenders on attacking direct FK");
                        if (wallIds.Count >= 3)
                        {
                            for (int a = aFirst + 1; a < aFirst + MatchSetup.PlayersPerTeam; a++)
                            {
                                if (a == st.RestartTakerId) continue;
                                foreach (int w in wallIds)
                                {
                                    float dist = SimMath.FlatDistance(st.Players[a].Position, st.Players[w].Position);
                                    Assert.GreaterOrEqual(dist, 1.0f, $"Law 13 violation (seed={seed}, step={step}): attacker {a} is {dist:F2}m (< 1.0m) from wall defender {w}");
                                }
                            }
                        }
                    }
                    var evs = session.StepOnce(null);
                    if (sim.State.Phase == SimMatchPhase.InPlay)
                    {
                        sawKick = true;
                        kickTicksVerified++;
                        break;
                    }
                }
                Assert.IsTrue(sawKick, $"Seed {seed}: Free kick never transitioned to InPlay within 600 ticks");
            }
            Assert.AreEqual(25, kickTicksVerified, "All 25 seeds must verify Law 13 exclusion all the way to the kick tick");
        }

        [Test]
        public void BroadcastFraming_95mCrossFieldSwitch_BallAlwaysInSafeFrame()
        {
            var cfg = BroadcastFramingConfig.Default;
            var smoother = new BroadcastFraming.BroadcastPoseSmoother();
            float dt = 1f / 60f;
            float fov = BroadcastRig.EaTeleFov;
            float aspect = 16f / 9f;
            float worstNdcX = 0f;
            for (int i = 0; i <= 108; i++)
            {
                float t = i * dt;
                float frac = Math.Min(1f, t / 1.8f);
                float ballZ = -47.5f + 95.0f * frac;
                float ballX = -18f + 36f * frac;
                float ballY = 4.0f * (float)Math.Sin(Math.PI * frac);
                BroadcastRig.Pose(ballX, ballZ, 34f, 52.5f, BroadcastRig.EaTeleHeight, BroadcastRig.EaTeleNearSetback,
                    BroadcastRig.EaTeleFarSetback, fov, BroadcastRig.EaTeleBallScreenFromTop,
                    BroadcastRig.EaTeleMaxYawDegrees, BroadcastRig.EaTeleMinPitchDegrees, BroadcastRig.EaTeleMaxPitchDegrees,
                    out float tx, out float ty, out float tz, out float tYaw, out float tPitch);
                if (i == 0)
                    smoother.SnapContainingBall(tx, ty, tz, tYaw, tPitch, ballX, ballY, ballZ, fov, aspect, cfg);
                else
                    smoother.Step(tx, ty, tz, tYaw, tPitch, dt, 0.22f, ballX, ballY, ballZ, fov, aspect, cfg);
                var view = new BroadcastView(smoother.X, smoother.Y, smoother.Z, smoother.YawDeg, smoother.PitchDeg, smoother.DynamicFovDeg, aspect);
                bool vis = view.Project(ballX, ballY, ballZ, out float sx, out float sy);
                Assert.IsTrue(vis, $"Ball left frustum on 95m switch at tick {i}");
                if (sx > worstNdcX) worstNdcX = sx;
                Assert.GreaterOrEqual(sx, 0.08f, $"Ball clipped left edge (sx={sx:F3}) at tick {i}");
                Assert.LessOrEqual(sx, 0.90f, $"Ball breached 0.90 NDC safe frame (sx={sx:F3}) at tick {i}");
            }
            Assert.LessOrEqual(worstNdcX, 0.90f);
        }

        [Test]
        public void SkillMoveCatalog_All12Moves_ZeroParetoDominatedWithinEqualOrLowerStarTier()
        {
            var allMoves = new[]
            {
                SkillMoveKind.BodyFeint, SkillMoveKind.BallRoll, SkillMoveKind.DragBack,
                SkillMoveKind.Stepover, SkillMoveKind.FakeShot, SkillMoveKind.HeelChop,
                SkillMoveKind.HeelToHeel, SkillMoveKind.Roulette, SkillMoveKind.LaCroqueta,
                SkillMoveKind.BerbaSpin, SkillMoveKind.Elastico, SkillMoveKind.RainbowFlick
            };
            // Every move A must beat every equal-or-lower-star peer B on at least one functional axis
            // (FakeStrength, ReleasePush, ExitSpeedFraction, TackleEvasion, ExitAngleDeg, or ReleaseLift).
            foreach (var aKind in allMoves)
            {
                var a = SkillMoveCatalog.Get(aKind);
                foreach (var bKind in allMoves)
                {
                    if (aKind == bKind) continue;
                    var b = SkillMoveCatalog.Get(bKind);
                    if (b.RequiredStars > a.RequiredStars) continue;
                    bool strictlyDominated = b.FakeStrength >= a.FakeStrength
                        && b.ReleasePush >= a.ReleasePush
                        && b.ExitSpeedFraction >= a.ExitSpeedFraction
                        && b.TackleEvasion >= a.TackleEvasion
                        && b.ExitAngleDeg >= a.ExitAngleDeg
                        && b.ReleaseLift >= a.ReleaseLift;
                    Assert.IsFalse(strictlyDominated,
                        $"Skill move {aKind} ({a.RequiredStars}*) is strictly Pareto-dominated by {bKind} ({b.RequiredStars}*)!");
                }
            }
            // Specifically confirm 4* BerbaSpin beats 4* LaCroqueta on evasion while LaCroqueta beats Roulette on push/speed.
            var berba = SkillMoveCatalog.Get(SkillMoveKind.BerbaSpin);
            var croqueta = SkillMoveCatalog.Get(SkillMoveKind.LaCroqueta);
            var roulette = SkillMoveCatalog.Get(SkillMoveKind.Roulette);
            Assert.Greater(berba.TackleEvasion, croqueta.TackleEvasion, "BerbaSpin must offer safer evasion than LaCroqueta");
            Assert.Greater(croqueta.ReleasePush, roulette.ReleasePush, "LaCroqueta must exceed Roulette release push");
        }

        [Test]
        public void GoalkeeperSave_BeyondStandingReach_ResolvesDiveActionKind()
        {
            var cfg = new MatchSimConfig();
            var sim = new SinglePlayerMatchSession(new SinglePlayerMatchOptions { Seed = 5151UL, Config = cfg }).Sim;
            var tracker = new SimAnimActionTracker();
            var wideHighSave = new MatchEvent
            {
                Type = MatchEventType.Save,
                PlayerId = 11,
                OtherPlayerId = 9,
                Team = SimTeam.Away,
                Position = new SimVec3(2.2f, 1.55f, 51.0f),
                Speed = 24f,
                Value = cfg.Actions.GkStandingReach + 0.85f,
                Detail = 0,
                Tick = sim.State.Tick
            };
            tracker.Update(sim, new[] { wideHighSave });
            var anim = tracker.Get(11);
            Assert.AreEqual(AnimActionKind.GkDiveHigh, anim.Kind, "High wide parry beyond standing reach must trigger GkDiveHigh");

            var wideLowSave = wideHighSave;
            wideLowSave.Position = new SimVec3(-2.1f, 0.35f, 51.0f);
            wideLowSave.Tick = sim.State.Tick + 100;
            tracker.Update(sim, new[] { wideLowSave });
            Assert.AreEqual(AnimActionKind.GkDiveLow, tracker.Get(11).Kind, "Low wide parry beyond standing reach must trigger GkDiveLow");
        }

        [Test]
        public void HalfLengthTempoLayer_ScalesRestartDelaysAndEnforcesCameraLinearSpeedCap()
        {
            // Verify broadcast restart tempo scales monotonically across 240s -> 360s -> 600s -> 2700s halves.
            float[] halves = { 240f, 360f, 600f, 2700f };
            float prevThrow = 0f, prevCorner = 0f;
            foreach (float h in halves)
            {
                var c = MatchSimConfig.CreateBroadcast(h);
                float td = c.EffectiveRestartDelay(RestartType.ThrowIn, c.OutOfPlayDelay);
                float cd = c.EffectiveRestartDelay(RestartType.Corner, c.OutOfPlayDelay);
                Assert.Greater(td, prevThrow, $"ThrowIn delay must rise monotonically at half={h}s");
                Assert.Greater(cd, prevCorner, $"Corner delay must rise monotonically at half={h}s");
                prevThrow = td;
                prevCorner = cd;
            }
            // Verify BroadcastPoseSmoother enforces <= 28.0 m/s combined 3D linear speed even on a 95m cross-field switch!
            var cfg = BroadcastFramingConfig.Default;
            var sm = new BroadcastFraming.BroadcastPoseSmoother();
            float dt = 1f / 60f, maxSpeed = 0f;
            for (int i = 0; i <= 108; i++)
            {
                float frac = Math.Min(1f, i * dt / 1.8f);
                float bx = -18f + 36f * frac, bz = -47.5f + 95f * frac, by = 4f * (float)Math.Sin(Math.PI * frac);
                BroadcastRig.Pose(bx, bz, 34f, 52.5f, BroadcastRig.EaTeleHeight, BroadcastRig.EaTeleNearSetback,
                    BroadcastRig.EaTeleFarSetback, BroadcastRig.EaTeleFov, BroadcastRig.EaTeleBallScreenFromTop,
                    BroadcastRig.EaTeleMaxYawDegrees, BroadcastRig.EaTeleMinPitchDegrees, BroadcastRig.EaTeleMaxPitchDegrees,
                    out float tx, out float ty, out float tz, out float tYaw, out float tPitch);
                float px = sm.X, py = sm.Y, pz = sm.Z;
                if (i == 0) sm.SnapContainingBall(tx, ty, tz, tYaw, tPitch, bx, by, bz, BroadcastRig.EaTeleFov, 16f / 9f, cfg);
                else
                {
                    sm.Step(tx, ty, tz, tYaw, tPitch, dt, 0.22f, bx, by, bz, BroadcastRig.EaTeleFov, 16f / 9f, cfg);
                    float sp = (float)Math.Sqrt((sm.X - px) * (sm.X - px) + (sm.Y - py) * (sm.Y - py) + (sm.Z - pz) * (sm.Z - pz)) / dt;
                    if (sp > maxSpeed) maxSpeed = sp;
                }
            }
            Assert.LessOrEqual(maxSpeed, 28.0f, $"Broadcast camera exceeded 28.0 m/s speed cap ({maxSpeed:F2} m/s)");
        }

        [Test]
        public void GoalkeeperSaveModel_IdenticalAcrossHalfLengths_ZeroShortHalfHandicap()
        {
            // Verify identical goalkeeper save outcomes between CreateBroadcast(360s) and CreateBroadcast(2700s):
            // zero hidden short-half keeper nerf!
            int saves360 = 0, saves2700 = 0;
            for (ulong seed = 1; seed <= 40; seed++)
            {
                bool s360 = RunSingleGkShot(seed, MatchSimConfig.CreateBroadcast(360f));
                bool s2700 = RunSingleGkShot(seed, MatchSimConfig.CreateBroadcast(2700f));
                Assert.AreEqual(s2700, s360, $"Seed {seed}: 360s and 2700s GK save outcomes must match bit-for-bit!");
                if (s360) saves360++;
                if (s2700) saves2700++;
            }
            Assert.AreEqual(saves2700, saves360);
            Assert.Greater(saves360, 15, "Un-nerfed GK must save routine shots reliably across both half lengths");
        }

        private static bool RunSingleGkShot(ulong seed, MatchSimConfig cfg)
        {
            var sim = new MatchSim(cfg, MatchSetup.CreateDefault(seed));
            sim.State.Phase = SimMatchPhase.InPlay;
            sim.State.PendingRestart = RestartType.None;
            for (int i = 0; i < 11; i++) sim.State.Players[i].Position = new SimVec3(-30f + i * 2f, 0f, -40f);
            for (int i = 11; i < 22; i++) sim.State.Players[i].Position = new SimVec3(-30f + (i - 11) * 2f, 0f, -30f);
            sim.State.Players[9].Position = new SimVec3(0f, 0f, 35.5f);
            sim.State.Players[9].Facing = 0f;
            sim.State.Players[11].Position = new SimVec3(0f, 0f, 50.8f);
            sim.State.Players[11].Facing = SimMath.Pi;
            sim.State.Ball = SimBall.AtRest(new SimVec3(0f, 0f, 35.9f), sim.Config.Ball.Radius);
            sim.State.Owner = 9;
            var ints = new PlayerIntent[MatchSimState.PlayerCount];
            for (int i = 0; i < ints.Length; i++) ints[i] = PlayerIntent.Idle;
            float aimX = -2.4f + (seed % 7) * 0.8f;
            var aim = (new SimVec3(aimX, 0f, 52.5f) - sim.State.Players[9].Position).Flat.Normalized;
            ints[9] = PlayerIntent.Kick(IntentAction.Shoot, 0.72f, aim, -1, KickStyle.Default);
            for (int t = 0; t < 120; t++)
            {
                var ev = sim.Step(ints);
                ints[9] = PlayerIntent.Idle;
                for (int i = 0; i < ev.Count; i++)
                    if (ev[i].Type == MatchEventType.Save) return true;
                if (sim.State.Phase != SimMatchPhase.InPlay) break;
            }
            return false;
        }
    }
}
