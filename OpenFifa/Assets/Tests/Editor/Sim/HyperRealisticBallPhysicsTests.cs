using NUnit.Framework;
using OpenFifa.Core;

namespace OpenFifa.Tests.Editor.Sim
{
    [TestFixture]
    [Category("FID_SIM")]
    public class HyperRealisticBallPhysicsTests
    {
        private const float Dt = SimTestHelpers.BallDt;
        private static PitchSpec Huge => SimTestHelpers.HugePitch;

        [Test]
        public void DragCrisis_IsSmoothAcrossTransitionSpeeds()
        {
            var cfg = new BallSimConfig();
            Assert.AreEqual(cfg.DragCoefficientLowSpeed, BallIntegrator.DragCoefficient(cfg, cfg.DragCrisisStartSpeed), 1e-6f);
            Assert.AreEqual(cfg.DragCoefficientHighSpeed, BallIntegrator.DragCoefficient(cfg, cfg.DragCrisisEndSpeed), 1e-6f);

            // Monotonically decreasing across [Start, End] with C2 flat slopes at both endpoints.
            float prev = BallIntegrator.DragCoefficient(cfg, cfg.DragCrisisStartSpeed);
            for (float v = cfg.DragCrisisStartSpeed + 0.25f; v <= cfg.DragCrisisEndSpeed; v += 0.25f)
            {
                float cur = BallIntegrator.DragCoefficient(cfg, v);
                Assert.LessOrEqual(cur, prev, $"monotonic at v={v}");
                prev = cur;
            }

            float eps = 0.05f;
            float slopeStart = System.Math.Abs(
                BallIntegrator.DragCoefficient(cfg, cfg.DragCrisisStartSpeed + eps)
                - BallIntegrator.DragCoefficient(cfg, cfg.DragCrisisStartSpeed)) / eps;
            float slopeEnd = System.Math.Abs(
                BallIntegrator.DragCoefficient(cfg, cfg.DragCrisisEndSpeed)
                - BallIntegrator.DragCoefficient(cfg, cfg.DragCrisisEndSpeed - eps)) / eps;
            float avgSlope = (cfg.DragCoefficientLowSpeed - cfg.DragCoefficientHighSpeed)
                             / (cfg.DragCrisisEndSpeed - cfg.DragCrisisStartSpeed);
            Assert.Less(slopeStart, avgSlope * 0.05f, "C2 zero derivative at drag crisis entry");
            Assert.Less(slopeEnd, avgSlope * 0.05f, "C2 zero derivative at drag crisis exit");

            // Spin shifts drag-crisis threshold downward, clamped >= 1 m/s.
            float cdNoSpin = BallIntegrator.DragCoefficient(cfg, 10f, 0f);
            float cdWithSpin = BallIntegrator.DragCoefficient(cfg, 10f, 0.4f);
            Assert.Less(cdWithSpin, cdNoSpin, "spin triggers early boundary-layer transition");

            var extreme = new BallSimConfig { SpinDragCrisisShift = 50f };
            Assert.AreEqual(extreme.DragCoefficientLowSpeed, BallIntegrator.DragCoefficient(extreme, 0.9f, 0.6f), 1e-6f,
                "shifted drag crisis threshold remains clamped >= 1 m/s");
        }

        [Test]
        public void WindVelocity_CrosswindDriftsLoftedBallLaterally()
        {
            SimBall LaunchLofted()
            {
                float e = 25f * SimMath.Deg2Rad;
                return new SimBall
                {
                    Position = new SimVec3(0f, 0.11f, 0f),
                    Velocity = new SimVec3(0f, 25f * (float)System.Math.Sin(e), 25f * (float)System.Math.Cos(e)),
                    Spin = SimVec3.Zero,
                };
            }

            var calmCfg = new BallSimConfig();
            var crossPosCfg = new BallSimConfig { WindVelocity = new SimVec3(8f, 0f, 0f) };
            var crossNegCfg = new BallSimConfig { WindVelocity = new SimVec3(-8f, 0f, 0f) };
            var headCfg = new BallSimConfig { WindVelocity = new SimVec3(0f, 0f, -8f) };
            var tailCfg = new BallSimConfig { WindVelocity = new SimVec3(0f, 0f, 8f) };

            var calm = SimTestHelpers.FlyUntilFirstBounce(LaunchLofted(), calmCfg, Huge);
            var crossPos = SimTestHelpers.FlyUntilFirstBounce(LaunchLofted(), crossPosCfg, Huge);
            var crossNeg = SimTestHelpers.FlyUntilFirstBounce(LaunchLofted(), crossNegCfg, Huge);
            var head = SimTestHelpers.FlyUntilFirstBounce(LaunchLofted(), headCfg, Huge);
            var tail = SimTestHelpers.FlyUntilFirstBounce(LaunchLofted(), tailCfg, Huge);

            Assert.AreEqual(0f, calm.Position.X, 1e-4f);
            Assert.Greater(crossPos.Position.X, 0.4f, "crosswind drifts ball laterally");
            Assert.AreEqual(-crossPos.Position.X, crossNeg.Position.X, 1e-3f, "opposite crosswind mirrors drift");
            Assert.Less(head.Position.Z, calm.Position.Z - 1f, "headwind shortens carry");
            Assert.Greater(tail.Position.Z, calm.Position.Z + 1f, "tailwind lengthens carry");
        }

        [Test]
        public void GrazingBounce_ShallowSkimBouncesHigherFactorThanVerticalDrop()
        {
            var cfg = new BallSimConfig();

            float ReboundVerticalSpeed(float vx, float vy, float vz, out float inVy)
            {
                var b = new SimBall
                {
                    Position = new SimVec3(0f, cfg.Radius + 0.005f, 0f),
                    Velocity = new SimVec3(vx, vy, vz),
                };
                inVy = -vy;
                for (int i = 0; i < 10; i++)
                {
                    float preVy = -b.Velocity.Y;
                    if ((BallIntegrator.Step(ref b, cfg, Huge, Dt) & BallStepFlags.Bounced) != 0)
                    {
                        inVy = preVy;
                        return b.Velocity.Y;
                    }
                }

                Assert.Fail("ball never bounced");
                return 0f;
            }

            float vertOut = ReboundVerticalSpeed(0f, -6f, 0f, out float vertIn);
            float skimOut = ReboundVerticalSpeed(0f, -6f, 28f, out float skimIn);
            float vertE = vertOut / vertIn;
            float skimE = skimOut / skimIn;

            Assert.Greater(skimE, vertE + 0.03f,
                $"shallow skim e_eff ({skimE:F3}) should exceed vertical e ({vertE:F3})");
        }

        [Test]
        public void BackspinVsTopspin_DryBounceChecksBackspinAndKicksTopspin()
        {
            var dry = new BallSimConfig().WithSurface(PitchSurface.Dry);
            var wet = new BallSimConfig().WithSurface(PitchSurface.Wet);

            SimBall BounceWithSpin(BallSimConfig cfg, float spinX)
            {
                var b = new SimBall
                {
                    Position = new SimVec3(0f, cfg.Radius + 0.01f, 0f),
                    Velocity = new SimVec3(0f, -6f, 12f),
                    Spin = new SimVec3(spinX, 0f, 0f),
                };
                for (int i = 0; i < 20; i++)
                {
                    if ((BallIntegrator.Step(ref b, cfg, Huge, Dt) & BallStepFlags.Bounced) != 0) return b;
                }

                Assert.Fail("ball never bounced");
                return b;
            }

            var back = BounceWithSpin(dry, -100f);
            var none = BounceWithSpin(dry, 0f);
            var top = BounceWithSpin(dry, 130f);

            Assert.Greater(top.Velocity.Z, 12f, "heavy topspin kicks forward above incoming horizontal speed");
            Assert.Less(none.Velocity.Z, 12f, "zero-spin ball loses horizontal speed on dry bounce");
            Assert.Less(back.Velocity.Z, none.Velocity.Z - 2f, "backspin checks up sharply on dry turf");
            Assert.Greater(back.Spin.X, -100f, "contact friction converts backspin toward topspin");
            Assert.Less(top.Spin.X, 130f, "contact friction reduces excess topspin");

            // Wet surface has low friction and low tangential restitution so zero-spin skids on faster.
            var wetNone = BounceWithSpin(wet, 0f);
            Assert.Greater(wetNone.Velocity.Z, none.Velocity.Z + 1f, "wet turf skids faster than dry");
        }

        [Test]
        public void CrossbarUnderside_TopspinShotDeflectsDownward()
        {
            var cfg = new BallSimConfig();
            var pitch = PitchSpec.Standard;
            float barY = pitch.GoalHeight + cfg.PostRadius;
            float zc = pitch.HalfLength - cfg.PostRadius;

            // Aimed to clip the underside of the crossbar with heavy topspin.
            var b = new SimBall
            {
                Position = new SimVec3(0f, barY - 0.14f, zc - 0.8f),
                Velocity = new SimVec3(0f, 2.2f, 26f),
                Spin = new SimVec3(65f, 0f, 0f),
            };
            BallStepFlags all = BallStepFlags.None;
            for (int i = 0; i < 30; i++)
            {
                BallStepFlags f = BallIntegrator.Step(ref b, cfg, pitch, Dt);
                all |= f;
                if ((f & BallStepFlags.HitCrossbar) != 0) break;
            }

            Assert.IsTrue((all & BallStepFlags.HitCrossbar) != 0, "must strike the crossbar");
            Assert.Less(b.Velocity.Y, -1.0f, "underside crossbar hit deflects ball downward");

            // Spin-coupled goalpost reflection: opposite sidespins produce distinct post-impact velocities.
            float px = pitch.GoalWidth * 0.5f + cfg.PostRadius;
            SimBall HitPost(float sideSpin)
            {
                var p = new SimBall
                {
                    Position = new SimVec3(px, 1.0f, zc - 0.8f),
                    Velocity = new SimVec3(0f, 0f, 22f),
                    Spin = new SimVec3(0f, sideSpin, 0f),
                };
                for (int i = 0; i < 20; i++)
                {
                    if ((BallIntegrator.Step(ref p, cfg, pitch, Dt) & BallStepFlags.HitPost) != 0) return p;
                }
                Assert.Fail("ball missed post");
                return p;
            }

            var posSpin = HitPost(70f);
            var negSpin = HitPost(-70f);
            Assert.Greater(SimVec3.Distance(posSpin.Velocity, negSpin.Velocity), 1.0f,
                "post friction couples spin into rebound direction");
            Assert.Less(posSpin.Velocity.X, -0.5f, "+Y spin on +Z ball kicks -X off the post");
            Assert.Greater(negSpin.Velocity.X, 0.5f, "-Y spin on +Z ball kicks +X off the post");
        }

        [Test]
        public void SlopedNet_FastShotCapturesInsideCompliancePocketWithoutTunneling()
        {
            var cfg = new BallSimConfig();
            var pitch = PitchSpec.Standard;

            void VerifyShot(float startY, float vy)
            {
                var b = new SimBall
                {
                    Position = new SimVec3(0f, startY, pitch.HalfLength - 2f),
                    Velocity = new SimVec3(0f, vy, 32f),
                };
                bool entered = false;
                float maxZ = float.MinValue;
                for (int i = 0; i < 360; i++)
                {
                    BallStepFlags f = BallIntegrator.Step(ref b, cfg, pitch, Dt);
                    if ((f & BallStepFlags.EnteredNet) != 0) entered = true;
                    if (b.InNet != 0)
                    {
                        float tHeight = SimMath.Clamp01(b.Position.Y / pitch.GoalHeight);
                        float netZ = pitch.HalfLength + SimMath.Lerp(cfg.NetDepth, cfg.NetTopDepth, tHeight);
                        float maxBackZ = netZ - cfg.Radius;
                        Assert.LessOrEqual(b.Position.Z, maxBackZ + cfg.NetPocketCompliance + 1e-4f,
                            $"step {i}: ball tunneled beyond net compliance pocket");
                        Assert.GreaterOrEqual(b.Position.Z, pitch.HalfLength + cfg.Radius - 1e-4f,
                            $"step {i}: ball escaped back onto pitch");
                        if (b.Position.Z > maxZ) maxZ = b.Position.Z;
                    }
                }

                Assert.IsTrue(entered);
                Assert.AreEqual(1, b.InNet);
                Assert.IsTrue(b.Grounded, "ball drops onto turf inside goal");
                Assert.AreEqual(cfg.Radius, b.Position.Y, 1e-3f);
                Assert.Less(b.Velocity.Magnitude, 0.5f);
            }

            VerifyShot(2.0f, 0.5f);
            VerifyShot(0.25f, 0f);
        }

        [Test]
        public void DrivenGroundPass_CarriesSkidUnderspinAndGentleSideCurl()
        {
            var ac = new SimActionConfig { PassErrorDeg = 0f, ThroughErrorDeg = 0f };
            var ball = new BallSimConfig();
            var attr = new SimPlayerAttributes { PreferredFoot = SimFoot.Right, Curve = 85 };

            SimKickRequest MakeReq(IntentAction act, KickStyle style) => new SimKickRequest
            {
                Action = act,
                Style = style,
                Power = 0.7f,
                Aim = new SimVec3(0f, 0f, 1f),
                TargetPoint = new SimVec3(0f, 0f, 25f),
                HasTarget = true,
                KickerPosition = new SimVec3(0f, 0f, -0.4f),
                KickerFacing = 0f,
                BallPosition = new SimVec3(0f, ball.Radius, 0f),
            };

            var plain = KickSolver.Solve(MakeReq(IntentAction.Pass, KickStyle.Default), attr, ac, ball, new SimRng(3));
            var driven = KickSolver.Solve(MakeReq(IntentAction.Pass, KickStyle.Driven), attr, ac, ball, new SimRng(3));
            var trivela = KickSolver.Solve(MakeReq(IntentAction.Pass, KickStyle.Trivela), attr, ac, ball, new SimRng(3));
            var through = KickSolver.Solve(MakeReq(IntentAction.ThroughPass, KickStyle.Default), attr, ac, ball, new SimRng(3));
            var throughLow = KickSolver.Solve(MakeReq(IntentAction.ThroughPass, KickStyle.Low), attr, ac, ball, new SimRng(3));

            Assert.AreEqual(0f, driven.Velocity.Y, 1e-4f);
            Assert.AreEqual(0f, plain.Spin.Y, 1e-4f, "plain ground pass carries zero sidespin");
            Assert.Less(driven.Spin.Y, -8f, "right-foot driven ground pass carries inside sidespin");
            Assert.Greater(trivela.Spin.Y, 8f, "trivela ground pass reverses sidespin");
            Assert.Less(through.Spin.Y, -8f, "through pass carries curve-scaled sidespin");
            Assert.AreEqual(0f, throughLow.Spin.Y, 1e-4f, "low-style through pass suppresses sidespin");

            float pureRollSpin = driven.Velocity.Flat.Magnitude / ball.Radius;
            float drivenRollSpin = SimMath.Sqrt(driven.Spin.X * driven.Spin.X + driven.Spin.Z * driven.Spin.Z);
            Assert.AreEqual(pureRollSpin * ac.DrivenPassLaunchSpinFraction, drivenRollSpin, 0.5f,
                $"driven pass launches with {ac.DrivenPassLaunchSpinFraction:F2}x under-rolling spin");

            var b = new SimBall
            {
                Position = new SimVec3(0f, ball.Radius, 0f),
                Velocity = driven.Velocity,
                Spin = driven.Spin,
                Grounded = true,
            };
            float initialSlip = BallIntegrator.ContactSlip(b.Velocity, b.Spin, ball.Radius).Magnitude;
            Assert.Greater(initialSlip, 1.0f, "driven pass skids initially on turf");
            for (int i = 0; i < 360 && b.Position.Z < 25f; i++)
                BallIntegrator.Step(ref b, ball, Huge, Dt);
            Assert.That(b.Position.X, Is.InRange(-0.9f, -0.02f), $"driven pass curls gently left ({b.Position.X:F3} m)");

            // Forward kicker momentum transfers onto open strikes, while targeted lobs preserve carry and headers add 0.28x opposing ball momentum.
            var openReq = new SimKickRequest
            {
                Action = IntentAction.Shoot,
                Power = 0.7f,
                Aim = new SimVec3(0f, 0f, 1f),
                KickerPosition = new SimVec3(0f, 0f, -0.4f),
                BallPosition = new SimVec3(0f, ball.Radius, 0f),
            };
            ac.ShotErrorDeg = 0f;
            var staticShot = KickSolver.Solve(openReq, attr, ac, ball, new SimRng(7));
            openReq.KickerVelocity = new SimVec3(0f, 0f, 8f);
            var sprintShot = KickSolver.Solve(openReq, attr, ac, ball, new SimRng(7));
            Assert.AreEqual(0.96f, sprintShot.Velocity.Magnitude - staticShot.Velocity.Magnitude, 0.1f);

            var headerReq = openReq;
            headerReq.IsHeader = true;
            headerReq.KickerVelocity = SimVec3.Zero;
            var staticHeader = KickSolver.Solve(headerReq, attr, ac, ball, new SimRng(7));
            headerReq.BallVelocity = new SimVec3(0f, 0f, -15f);
            var incomingHeader = KickSolver.Solve(headerReq, attr, ac, ball, new SimRng(7));
            Assert.Greater(incomingHeader.Velocity.Magnitude - staticHeader.Velocity.Magnitude, 6.5f);
        }

        [Test]
        public void BodyDeflectionAndParry_ImpartsAndCouplesSpin()
        {
            // 1. Spinning ball hitting a defender body deflects laterally via true contact-surface velocity coupling.
            SimVec3 DeflectedVelocity(float incomingSpinY)
            {
                var sim = SimTestHelpers.NewSim(41);
                SimTestHelpers.ForceOpenPlay(sim);
                SimTestHelpers.ParkTeam(sim, SimTeam.Home, -45f);
                SimTestHelpers.ParkTeam(sim, SimTeam.Away, 45f);
                SimTestHelpers.Place(sim, 11, 0f, 51f);
                SimTestHelpers.Place(sim, 16, 0f, 20f);
                sim.State.Players[16].ControlBlockedUntilTick = 100000;
                sim.State.Ball = new SimBall
                {
                    Position = new SimVec3(0f, 1.0f, 18f),
                    Velocity = new SimVec3(0f, 0f, 20f),
                    Spin = new SimVec3(0f, incomingSpinY, 0f),
                };
                sim.State.LastTouchPlayer = 5;
                sim.State.LastTouchTeam = SimTeam.Home;
                Assert.IsTrue(SimTestHelpers.StepUntil(sim, SimTestHelpers.IdleIntents(), MatchEventType.Deflection, 30, out _));
                return sim.State.Ball.Velocity;
            }

            SimVec3 posSpinDeflect = DeflectedVelocity(60f);
            SimVec3 negSpinDeflect = DeflectedVelocity(-60f);
            Assert.Less(posSpinDeflect.X, -0.5f, "+Y spin whips off shin toward -X");
            Assert.Greater(negSpinDeflect.X, 0.5f, "-Y spin whips off shin toward +X");

            // 2. Keeper parry imparts realistic glancing palm spin (non-zero) and rising half-volley adds topspin.
            bool parriedWithSpin = false;
            for (ulong seed = 1; seed <= 50 && !parriedWithSpin; seed++)
            {
                var sim = SimTestHelpers.NewSim(seed);
                SimTestHelpers.ForceOpenPlay(sim);
                SimTestHelpers.ParkTeam(sim, SimTeam.Home, -30f);
                SimTestHelpers.ParkTeam(sim, SimTeam.Away, 10f);
                SimTestHelpers.Place(sim, 11, 0f, 51.5f);
                sim.State.Players[11].Facing = SimMath.Pi;
                SimTestHelpers.SetBall(sim, new SimVec3(1.2f, 2.0f, 36.5f), new SimVec3(0f, 1.0f, 26f));
                sim.State.LastTouchPlayer = 9;
                sim.State.LastTouchTeam = SimTeam.Home;
                sim.State.KickSerial = 1;
                sim.State.ShotLive = true;
                sim.State.Shooter = 9;
                if (SimTestHelpers.StepUntil(sim, SimTestHelpers.IdleIntents(), MatchEventType.Save, 90, out var ev) && ev.Detail == 0)
                {
                    Assert.Greater(sim.State.Ball.Spin.Magnitude, 5f, "parried ball receives glancing palm spin");
                    parriedWithSpin = true;
                }
            }
            Assert.IsTrue(parriedWithSpin, "expected at least one parry across seeds");

            // 3. Rising half-volley imparts extra dipping topspin compared to non-rising low strike.
            SimVec3 HalfVolleySpin(float ballY, float ballVy)
            {
                var cfg = new MatchSimConfig();
                cfg.Actions.ShotErrorDeg = 0f;
                var sim = SimTestHelpers.NewSim(19, cfg);
                SimTestHelpers.ForceOpenPlay(sim);
                SimTestHelpers.ParkTeam(sim, SimTeam.Home, -45f);
                SimTestHelpers.ParkTeam(sim, SimTeam.Away, 45f);
                SimTestHelpers.Place(sim, 9, 0f, 20f);
                SimTestHelpers.SetBall(sim, new SimVec3(0f, ballY, 20.4f), new SimVec3(0f, ballVy, 0f));
                var intents = SimTestHelpers.IdleIntents();
                intents[9] = PlayerIntent.Kick(IntentAction.Shoot, 0.7f, new SimVec3(0f, 0f, 1f));
                sim.Step(intents);
                int ct = sim.State.Players[9].ContactTick;
                intents[9] = PlayerIntent.Idle;
                while (sim.State.Tick + 1 < ct) sim.Step(intents);
                sim.State.Owner = -1;
                sim.State.Ball = new SimBall
                {
                    Position = new SimVec3(0f, ballY, 20.4f),
                    Velocity = new SimVec3(0f, ballVy, 0f),
                    Grounded = ballY <= cfg.Ball.Radius + 0.01f,
                };
                sim.Step(intents);
                return sim.State.Ball.Spin;
            }

            SimVec3 fallingVolley = HalfVolleySpin(0.50f, -0.5f);
            SimVec3 risingHalfVolley = HalfVolleySpin(0.50f, 2.0f);
            Assert.Greater(risingHalfVolley.X - fallingVolley.X, 7f,
                "rising half-volley adds dipping topspin");
        }
    }
}
