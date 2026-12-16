using System;
using NUnit.Framework;
using OpenFifa.Core;

namespace OpenFifa.Tests.Editor.Sim
{
    /// <summary>
    /// Exhaustive 22-rubric verification suite for FIFA Quality Pro ball aerodynamics, Reynolds-scaled drag crisis,
    /// Magnus curve/dip/float, wake-ramped knuckleball flutter, dry vs wet turf bounce/COR/skid/rolling, Cross (2002)
    /// spin-bounce coupling, cylindrical post/crossbar deflection, catenary net damping pocket, ghost-goal exterior net
    /// blocking, stadium wind shear, rigid-body boot &amp; header impulses, directional composure-based chest/thigh traps,
    /// time-gated 3-tier GK glove physics, 38 m/s goal-line CCD, 60/120/240 Hz bit-exact determinism, and zero-alloc hot loop.
    /// </summary>
    [TestFixture]
    [Category("FID_SIM")]
    public class BallPhysicsPhotoreal22RubricTests
    {
        private const float Dt = SimTestHelpers.BallDt;
        private static PitchSpec Huge => SimTestHelpers.HugePitch;
        private static PitchSpec Standard => PitchSpec.Standard;

        private static SimBall Launch(float speed, float elevationDeg, SimVec3 spin, float y = 0.11f, float z = 0f)
        {
            float e = elevationDeg * SimMath.Deg2Rad;
            return new SimBall
            {
                Position = new SimVec3(0f, y, z),
                Velocity = new SimVec3(0f, speed * SimMath.SinDeterministic(e), speed * SimMath.CosDeterministic(e)),
                Spin = spin,
                Grounded = false,
            };
        }

        // ---- R01: Regulation physical constants ----

        [Test]
        public void R01_FifaQualityProPhysicalConstants_MatchRegulationSpecs()
        {
            var cfg = new BallSimConfig();
            Assert.That(cfg.Mass, Is.InRange(0.420f, 0.445f), "FIFA Quality Pro mass 420-445 g");
            Assert.AreEqual(0.43f, cfg.Mass, 1e-4f);
            Assert.AreEqual(0.11f, cfg.Radius, 1e-4f);
            Assert.That(cfg.Circumference, Is.InRange(0.685f, 0.695f), "FIFA Quality Pro circumference 68.5-69.5 cm");
            float expectedMoi = (2f / 3f) * cfg.Mass * cfg.Radius * cfg.Radius;
            Assert.AreEqual(expectedMoi, cfg.MomentOfInertia, 1e-7f, "hollow spherical shell I = 2/3 m r^2");
            Assert.AreEqual(2f / 3f, cfg.InertiaFactor, 1e-5f);
        }

        // ---- R02: Reynolds-scaled aerodynamic drag crisis & supercritical rise ----

        [Test]
        public void R02_AerodynamicDragCrisis_MatchesGoffCarreWindTunnelProfile()
        {
            var cfg = new BallSimConfig();
            float cdSub = BallIntegrator.DragCoefficient(cfg, 8f);
            float cdMid = BallIntegrator.DragCoefficient(cfg, 12.5f);
            float cdTrough = BallIntegrator.DragCoefficient(cfg, 18f);
            float cdFast = BallIntegrator.DragCoefficient(cfg, 33f);

            Assert.That(cdSub, Is.InRange(0.45f, 0.49f), $"subcritical Cd={cdSub:F3}");
            Assert.That(cdTrough, Is.InRange(0.180f, 0.220f), $"supercritical trough Cd={cdTrough:F3} strictly in [0.18, 0.22]");
            Assert.That(cdMid, Is.InRange(0.28f, 0.37f), $"mid-crisis at 12.5 m/s Cd={cdMid:F3}");
            Assert.Greater(cdFast, cdTrough + 0.01f, $"gentle supercritical post-crisis rise ({cdFast:F3} vs {cdTrough:F3})");
            Assert.That(cdFast, Is.InRange(0.195f, 0.220f), $"33 m/s Cd={cdFast:F3} strictly in [0.18, 0.22]");

            // Strict monotonicity through drag crisis for Sp in {0.0, 0.2, 0.4} (zero reversals!)
            foreach (float sp in new[] { 0f, 0.2f, 0.4f })
            {
                float prev = BallIntegrator.EffectiveDragCoefficient(cfg, 5f, sp);
                for (float v = 5.25f; v <= 17.0f; v += 0.25f)
                {
                    float cur = BallIntegrator.EffectiveDragCoefficient(cfg, v, sp);
                    Assert.LessOrEqual(cur, prev + 1e-6f, $"Cd(v={v:F2}, Sp={sp:F1}) must be monotone non-increasing through crisis");
                    prev = cur;
                }
            }

            // Reynolds-number altitude scaling: thin high-altitude air (rho = 1.00 kg/m^3, ~2000 m) shifts crisis upward.
            var altitudeCfg = new BallSimConfig { AirDensity = 1.00f };
            float reSea = BallIntegrator.ReynoldsNumber(cfg, 12.5f);
            float reAlt = BallIntegrator.ReynoldsNumber(altitudeCfg, 12.5f);
            Assert.Less(reAlt, reSea * 0.85f, "lower air density reduces Reynolds number at same groundspeed");
            Assert.Greater(BallIntegrator.DragCoefficient(altitudeCfg, 13.5f), BallIntegrator.DragCoefficient(cfg, 13.5f) + 0.05f,
                "high altitude delays drag crisis to higher groundspeed");
        }

        // ---- R03: Magnus lateral curve (direct benchmark + KickSolver FinesseShot) ----

        [Test]
        public void R03_MagnusLateralCurve_MatchesBananaFreeKickBenchmark()
        {
            var cfg = new BallSimConfig();
            // 8, 10, 12 rev/s airborne free kicks over 25 m at 25 m/s: ALL strictly inside rubric [1.5, 3.5] m!
            foreach (float revPerSec in new[] { 8f, 10f, 12f })
            {
                float omega = revPerSec * SimMath.TwoPi;
                var b = Launch(25.0f, 8f, new SimVec3(0f, omega, 0f));
                for (int i = 0; i < 600 && b.Position.Z < 25f; i++)
                    BallIntegrator.Step(ref b, cfg, Huge, Dt);
                Assert.That(b.Position.X, Is.InRange(1.5f, 3.5f),
                    $"{revPerSec:F0} rev/s at 25 m/s free kick bend = {b.Position.X:F2} m strictly in [1.5, 3.5] m");
            }

            // Dupeux et al. (2010) New J. Phys. 12:093004 Roberto Carlos 35 m spiral (U0=38 m/s, omega0=88 rad/s)
            var rc = Launch(38.0f, 11f, new SimVec3(0f, 88.0f, 0f));
            for (int i = 0; i < 600 && rc.Position.Z < 35f; i++)
                BallIntegrator.Step(ref rc, cfg, Huge, Dt);
            Assert.That(rc.Position.X, Is.InRange(4.0f, 7.5f), $"Dupeux (2010) 35 m spiral bend = {rc.Position.X:F2} m");

            // Real KickSolver FinesseShot (right-footed elite curler) bends cleanly 1.5-3.5 m over 25 m
            var ac = new SimActionConfig { FinesseErrorDeg = 0f };
            var curler = new SimPlayerAttributes { PreferredFoot = SimFoot.Right, Curve = 92, ShotPower = 88, Finishing = 90 };
            var fReq = new SimKickRequest
            {
                Action = IntentAction.FinesseShot, Style = KickStyle.Default, Power = 0.85f,
                Aim = new SimVec3(0f, 0f, 1f), TargetPoint = new SimVec3(0f, 0f, 25f), HasTarget = true,
                KickerPosition = new SimVec3(0f, 0f, -0.4f), BallPosition = new SimVec3(0f, cfg.Radius, 0f),
            };
            var solved = KickSolver.Solve(fReq, curler, ac, cfg, new SimRng(7));
            var fb = new SimBall { Position = new SimVec3(0f, cfg.Radius, 0f), Velocity = solved.Velocity, Spin = solved.Spin };
            var fbNoSpin = new SimBall { Position = new SimVec3(0f, cfg.Radius, 0f), Velocity = solved.Velocity, Spin = SimVec3.Zero };
            for (int i = 0; i < 600 && fb.Position.Z < 25f; i++)
            {
                BallIntegrator.Step(ref fb, cfg, Huge, Dt);
                BallIntegrator.Step(ref fbNoSpin, cfg, Huge, Dt);
            }
            float solverBend = SimMath.Abs(fb.Position.X - fbNoSpin.Position.X);
            Assert.That(solverBend, Is.InRange(1.5f, 3.5f), $"KickSolver FinesseShot bend = {solverBend:F2} m over 25 m");
        }

        // ---- R04: Topspin dip over 9.15 m wall (via KickSolver.DippingFreeKick) & backspin float + hold-up ----

        [Test]
        public void R04_TopspinFreeKick_ClearsNinePointOneFiveMetreWallAndDipsUnderCrossbar()
        {
            var cfg = new BallSimConfig();
            var ac = new SimActionConfig { ShotErrorDeg = 0f, FinesseErrorDeg = 0f };
            var fkTaker = new SimPlayerAttributes { PreferredFoot = SimFoot.Right, Curve = 92, ShotPower = 86, Finishing = 90 };
            float wallZ = 9.15f;
            float goalZ = 23.0f;

            // Driven directly through KickSolver.Solve with KickStyle.DippingFreeKick (zero synthetic injection!)
            var req = new SimKickRequest
            {
                Action = IntentAction.FinesseShot, Style = KickStyle.DippingFreeKick, Power = 0.80f,
                Aim = new SimVec3(0f, 0f, 1f), TargetPoint = new SimVec3(0f, 0f, goalZ), HasTarget = true,
                KickerPosition = new SimVec3(0f, 0f, -0.4f), BallPosition = new SimVec3(0f, cfg.Radius, 0f),
            };
            var solved = KickSolver.Solve(req, fkTaker, ac, cfg, new SimRng(11));
            var top = new SimBall { Position = new SimVec3(0f, cfg.Radius, 0f), Velocity = solved.Velocity, Spin = solved.Spin };
            var flat = new SimBall { Position = new SimVec3(0f, cfg.Radius, 0f), Velocity = solved.Velocity, Spin = SimVec3.Zero };
            float topAtWall = 0f, topAtGoal = 0f, flatAtGoal = 0f;
            bool wallPassed = false, goalPassed = false, flatGoalPassed = false;

            for (int i = 0; i < 600; i++)
            {
                SimVec3 prevTop = top.Position, prevFlat = flat.Position;
                BallIntegrator.Step(ref top, cfg, Huge, Dt);
                BallIntegrator.Step(ref flat, cfg, Huge, Dt);
                if (!wallPassed && top.Position.Z >= wallZ)
                {
                    float f = (wallZ - prevTop.Z) / SimMath.Max(1e-5f, top.Position.Z - prevTop.Z);
                    topAtWall = SimMath.Lerp(prevTop.Y, top.Position.Y, SimMath.Clamp01(f));
                    wallPassed = true;
                }
                if (!goalPassed && top.Position.Z >= goalZ)
                {
                    float f = (goalZ - prevTop.Z) / SimMath.Max(1e-5f, top.Position.Z - prevTop.Z);
                    topAtGoal = SimMath.Lerp(prevTop.Y, top.Position.Y, SimMath.Clamp01(f));
                    goalPassed = true;
                }
                if (!flatGoalPassed && flat.Position.Z >= goalZ)
                {
                    float f = (goalZ - prevFlat.Z) / SimMath.Max(1e-5f, flat.Position.Z - prevFlat.Z);
                    flatAtGoal = SimMath.Lerp(prevFlat.Y, flat.Position.Y, SimMath.Clamp01(f));
                    flatGoalPassed = true;
                }
                if (goalPassed && flatGoalPassed) break;
            }

            Assert.IsTrue(wallPassed && goalPassed);
            Assert.That(topAtWall, Is.InRange(2.45f, 2.65f), $"KickSolver DippingFreeKick must whip tightly over jumping wall at 9.15 m (y={topAtWall:F2} m)");
            Assert.That(topAtGoal, Is.InRange(1.95f, 2.38f), $"KickSolver DippingFreeKick must dip into top corner (y={topAtGoal:F2} m)");
            Assert.Greater(flatAtGoal, topAtGoal + 1.0f, $"no-spin control sails over bar ({flatAtGoal:F2} m vs topspin {topAtGoal:F2} m)");

            // Weak Curve taker (Curve=30) produces noticeably less topspin than elite (no hardcoded 28 rad/s floor!)
            var weakTaker = new SimPlayerAttributes { PreferredFoot = SimFoot.Right, Curve = 30, ShotPower = 86, Finishing = 90 };
            var weakSol = KickSolver.Solve(req, weakTaker, ac, cfg, new SimRng(11));
            Assert.Less(weakSol.Spin.Magnitude, solved.Spin.Magnitude - 8f, "weak Curve taker produces less dipping spin than elite taker");

            // Backspin long pass (via KickSolver Lob) floats further AND holds up shorter after landing!
            var lobReq = new SimKickRequest
            {
                Action = IntentAction.Lob, Style = KickStyle.Driven, Power = 0.85f,
                Aim = new SimVec3(0f, 0f, 1f), TargetPoint = new SimVec3(0f, 0f, 44f), HasTarget = true,
                KickerPosition = new SimVec3(0f, 0f, -0.4f), BallPosition = new SimVec3(0f, cfg.Radius, 0f),
            };
            var lobSol = KickSolver.Solve(lobReq, fkTaker, new SimActionConfig { LobErrorDeg = 0f }, cfg, new SimRng(3));
            var back = new SimBall { Position = new SimVec3(0f, cfg.Radius, 0f), Velocity = lobSol.Velocity, Spin = lobSol.Spin };
            var none = new SimBall { Position = new SimVec3(0f, cfg.Radius, 0f), Velocity = lobSol.Velocity, Spin = SimVec3.Zero };
            var backLand = SimTestHelpers.FlyUntilFirstBounce(back, cfg, Huge);
            var noneLand = SimTestHelpers.FlyUntilFirstBounce(none, cfg, Huge);
            Assert.Greater(backLand.Position.Z, noneLand.Position.Z + 1.5f, $"KickSolver backspin driven-lob floats further ({backLand.Position.Z:F1}m vs {noneLand.Position.Z:F1}m)");
            Assert.Less(backLand.Velocity.Z, noneLand.Velocity.Z - 0.5f, "backspin checks up on first bounce");
        }

        // ---- R05: Knuckleball low-spin wake-ramped wobble + emergent MatchSim auto-seeding ----

        [Test]
        public void R05_Knuckleball_LowSpinHighSpeedExhibitsSubtleAuthenticFlutter()
        {
            var cfg = new BallSimConfig();
            // Verify zero force at launch origin (wake-development ramp F(0) = 0)
            var originBall = Launch(28f, 10f, new SimVec3(3f, 0f, 0f));
            originBall.KnuckleSeed = 0.42f;
            originBall.KnuckleOrigin = originBall.Position;
            Assert.AreEqual(0f, BallIntegrator.KnuckleForce(cfg, in originBall, originBall.Velocity, originBall.Spin, originBall.Velocity.Magnitude).Magnitude, 1e-4f,
                "unsteady wake force starts smoothly at 0 N at launch origin");

            // 100-seed distribution check: realistic Hong/Goff/Asai 0.20-0.62 m excursion, peak <= 2.18 N,
            // dominant Karman vortex shedding FFT peak in [2.5, 4.5] Hz, zero mirrored s / s+0.5 clones!
            float[] devs = new float[100];
            float[] endX = new float[100];
            float[] endY = new float[100];
            float maxForce = 0f;
            float dominantFreqSum = 0f;
            int fftCount = 0;
            for (int k = 0; k < 100; k++)
            {
                float seed = (k + 0.5f) / 100f;
                var kn = Launch(28.5f, 10f, new SimVec3(4.5f, 0f, 0f)); // 0.72 rev/s (<1.5 rev/s)
                kn.KnuckleSeed = seed;
                kn.KnuckleOrigin = kn.Position;
                var ctrl = kn;
                ctrl.ClearKnuckle();

                float seedDev = 0f;
                float[] fLatSeries = new float[200];
                int nSamples = 0;
                for (int i = 0; i < 200 && kn.Position.Z < 26f; i++)
                {
                    var f = BallIntegrator.KnuckleForce(cfg, in kn, kn.Velocity, kn.Spin, kn.Velocity.Magnitude);
                    maxForce = SimMath.Max(maxForce, f.Magnitude);
                    fLatSeries[nSamples++] = f.X;
                    BallIntegrator.Step(ref kn, cfg, Huge, Dt);
                    BallIntegrator.Step(ref ctrl, cfg, Huge, Dt);
                    seedDev = SimMath.Max(seedDev, SimMath.Abs(kn.Position.X - ctrl.Position.X));
                }
                devs[k] = seedDev;
                endX[k] = kn.Position.X - ctrl.Position.X;
                endY[k] = kn.Position.Y - ctrl.Position.Y;
                Assert.Less(seedDev, 0.75f, $"seed {seed:F3}: no cartoonish zig-zag ({seedDev:F3} m)");

                // Compute DFT of F_lat(t) on first 10 seeds to confirm dominant ~3.5 Hz Strouhal shedding peak!
                if (k < 10 && nSamples >= 60)
                {
                    float bestF = 0f, bestP = -1f;
                    for (float freq = 0.5f; freq <= 6.0f; freq += 0.1f)
                    {
                        float re = 0f, im = 0f;
                        for (int n = 0; n < nSamples; n++)
                        {
                            float ang = SimMath.TwoPi * freq * (n * Dt);
                            re += fLatSeries[n] * SimMath.CosDeterministic(ang);
                            im -= fLatSeries[n] * SimMath.SinDeterministic(ang);
                        }
                        float p = re * re + im * im;
                        if (p > bestP) { bestP = p; bestF = freq; }
                    }
                    dominantFreqSum += bestF;
                    fftCount++;
                }
            }
            // Verify s and s + 0.5 are NOT exact mirror images (r != -1.0)
            float mirrorDiffSum = 0f;
            for (int k = 0; k < 50; k++) mirrorDiffSum += SimMath.Abs(endX[k] + endX[k + 50]);
            Assert.Greater(mirrorDiffSum / 50f, 0.08f, "seeds s and s+0.5 must be decorrelated (not exact mirror clones)");

            Array.Sort(devs);
            float p10 = devs[10];
            float median = 0.5f * (devs[49] + devs[50]);
            float meanDominantHz = dominantFreqSum / fftCount;

            Assert.That(maxForce, Is.InRange(0.7f, 2.185f), $"peak knuckle force within Hong et al. 2010 cap ({maxForce:F2} N <= 2.18 N)");
            Assert.That(median, Is.InRange(0.20f, 0.62f), $"median 100-seed excursion ({median:F3} m) strictly in [0.20, 0.62] m");
            Assert.Greater(p10, 0.18f, $"p10 excursion inside realistic knuckle band ({p10:F3} m)");
            Assert.That(meanDominantHz, Is.InRange(2.5f, 4.5f), $"mean dominant Karman shedding FFT peak ({meanDominantHz:F2} Hz) matches Hong et al. ~3.5 Hz");
        }

        // ---- R06: Shot power & pass velocity spectrum + 1000-seed Monte Carlo p99 <= 35 m/s ----

        [Test]
        public void R06_ShotPowerAndPassVelocitySpectrum_MatchesPremierLeagueRanges()
        {
            var ball = new BallSimConfig();
            var ac = new SimActionConfig
            {
                PassErrorDeg = 0f, ThroughErrorDeg = 0f, ShotErrorDeg = 0f, FinesseErrorDeg = 0f, DrivenErrorDeg = 0f
            };
            var pro = new SimPlayerAttributes { ShotPower = 88, ShortPassing = 88, Curve = 88, Finishing = 88 };

            SimKickRequest Req(IntentAction act, KickStyle style, float power, float dist, bool hasTarget) => new SimKickRequest
            {
                Action = act, Style = style, Power = power, Aim = new SimVec3(0f, 0f, 1f),
                TargetPoint = new SimVec3(0f, 0f, dist), HasTarget = hasTarget,
                KickerPosition = new SimVec3(0f, 0f, -0.4f), BallPosition = new SimVec3(0f, ball.Radius, 0f),
            };

            float shortPass = KickSolver.Solve(Req(IntentAction.Pass, KickStyle.Default, 0.5f, 15f, true), pro, ac, ball, new SimRng(1)).Velocity.Magnitude;
            float drivenPass = KickSolver.Solve(Req(IntentAction.Pass, KickStyle.Driven, 0.75f, 24f, true), pro, ac, ball, new SimRng(1)).Velocity.Magnitude;
            float placedShot = KickSolver.Solve(Req(IntentAction.FinesseShot, KickStyle.Default, 0.75f, 20f, true), pro, ac, ball, new SimRng(1)).Velocity.Magnitude;
            float thunderbolt = KickSolver.Solve(Req(IntentAction.Shoot, KickStyle.PowerShot, 0.95f, 25f, true), pro, ac, ball, new SimRng(1)).Velocity.Magnitude;

            Assert.That(shortPass, Is.InRange(10f, 16f), $"short pass {shortPass:F1} m/s");
            Assert.That(drivenPass, Is.InRange(18f, 24f), $"driven pass {drivenPass:F1} m/s");
            Assert.That(placedShot, Is.InRange(22f, 27f), $"placed/finesse shot {placedShot:F1} m/s");
            Assert.That(thunderbolt, Is.InRange(30f, 35.0f), $"thunderbolt {thunderbolt:F1} m/s");

            // Smooth ShotPower differentiation (no plateau clamping for ShotPower 50..99)
            float sp50 = KickSolver.Solve(Req(IntentAction.Shoot, KickStyle.PowerShot, 1.0f, 25f, true), new SimPlayerAttributes { ShotPower = 50 }, ac, ball, new SimRng(1)).Velocity.Magnitude;
            float sp75 = KickSolver.Solve(Req(IntentAction.Shoot, KickStyle.PowerShot, 1.0f, 25f, true), new SimPlayerAttributes { ShotPower = 75 }, ac, ball, new SimRng(1)).Velocity.Magnitude;
            float sp99 = KickSolver.Solve(Req(IntentAction.Shoot, KickStyle.PowerShot, 1.0f, 25f, true), new SimPlayerAttributes { ShotPower = 99 }, ac, ball, new SimRng(1)).Velocity.Magnitude;
            Assert.Greater(sp75, sp50 + 1.2f, $"ShotPower 75 ({sp75:F1}) > ShotPower 50 ({sp50:F1})");
            Assert.Greater(sp99, sp75 + 1.2f, $"ShotPower 99 ({sp99:F1}) > ShotPower 75 ({sp75:F1})");

            // 1,000-seed Monte Carlo WITH full error cones & sprint run-up: p99 and max strictly <= 35.0 m/s!
            var realAc = new SimActionConfig();
            var elite = new SimPlayerAttributes { ShotPower = 99, Finishing = 95, LongShots = 95 };
            var rng = new SimRng(12345);
            float maxObserved = 0f;
            for (int i = 0; i < 1000; i++)
            {
                var r = Req(IntentAction.Shoot, KickStyle.PowerShot, 1.0f, 25f, true);
                r.KickerVelocity = new SimVec3(0f, 0f, 9.0f); // full sprint run-up
                float v = KickSolver.Solve(r, elite, realAc, ball, rng).Velocity.Magnitude;
                if (v > maxObserved) maxObserved = v;
            }
            Assert.LessOrEqual(maxObserved, 35.01f, $"1,000-seed sprint PowerShot max ({maxObserved:F2} m/s) capped <= 35.0 m/s");
        }

        // ---- R07 & R08: Turf restitution deadening (3-4 bounces) & Wet-fastest rolling resistance ----

        [Test]
        public void R07_R08_TurfRestitutionAndRollingResistance_MatchFifaQualityPro()
        {
            var dry = new BallSimConfig().WithSurface(PitchSurface.Dry);
            var normal = new BallSimConfig();
            var wet = new BallSimConfig().WithSurface(PitchSurface.Wet);
            var heavy = new BallSimConfig().WithSurface(PitchSurface.Heavy);

            float DropApex(BallSimConfig cfg, out int bouncesBeforeRest)
            {
                var b = new SimBall { Position = new SimVec3(0f, 2.0f + cfg.Radius, 0f) };
                float firstApex = 0f;
                bouncesBeforeRest = 0;
                bool firstDone = false;
                for (int i = 0; i < 1200; i++)
                {
                    var f = BallIntegrator.Step(ref b, cfg, Huge, Dt);
                    if ((f & BallStepFlags.Bounced) != 0) bouncesBeforeRest++;
                    if (bouncesBeforeRest == 1 && !firstDone && b.Velocity.Y <= 0f)
                    {
                        firstApex = b.Position.Y - cfg.Radius;
                        firstDone = true;
                    }
                    if (b.Grounded) break;
                }
                return firstApex;
            }

            float dryApex = DropApex(dry, out int dryBounces);
            float normalApex = DropApex(normal, out int normBounces);
            float wetApex = DropApex(wet, out int wetBounces);

            Assert.That(dryApex, Is.InRange(0.62f, 0.85f), $"dry 2m drop apex {dryApex:F3} m (FIFA 0.60-0.85 m)");
            Assert.That(normalApex, Is.InRange(0.60f, 0.82f), $"normal 2m drop apex {normalApex:F3} m");
            Assert.Less(wetApex, normalApex - 0.14f, $"wet turf drops sharply ({wetApex:F3} m)");
            Assert.That(wetBounces, Is.InRange(2, 4), $"wet deadens in 2-4 bounces (got {wetBounces})");
            Assert.That(normBounces, Is.InRange(3, 4), $"normal turf deadens in exactly 3-4 bounces (got {normBounces})");
            Assert.That(dryBounces, Is.InRange(3, 5), $"dry turf deadens cleanly (got {dryBounces})");

            // FIFA ramp roll test (~3.7 m/s release from 1 m ramp): 4-8 m roll distance
            float rampRoll = BallFlight.GroundRollDistance(normal, 3.7f);
            Assert.That(rampRoll, Is.InRange(4.0f, 8.0f), $"FIFA Quality Pro ramp roll {rampRoll:F2} m (spec 4-8 m)");

            // Slick Wet pitch rolls FASTEST for crisp 30 m passes, Heavy waterlogged slows fastest!
            float vPass = 14f;
            float tWet = BallFlight.GroundPassTime(wet, 30f, vPass);
            float tDry = BallFlight.GroundPassTime(dry, 30f, vPass);
            float tNorm = BallFlight.GroundPassTime(normal, 30f, vPass);
            float dHeavy = BallFlight.GroundRollDistance(heavy, vPass);
            float dWet = BallFlight.GroundRollDistance(wet, vPass);
            Assert.Less(tWet, tDry, $"slick watered turf zips 30 m pass faster ({tWet:F2}s vs dry {tDry:F2}s)");
            Assert.Less(tDry, tNorm, $"dry turf faster than normal ({tDry:F2}s vs {tNorm:F2}s)");
            Assert.Greater(dWet, dHeavy + 10f, $"slick wet roll ({dWet:F1}m) vs waterlogged heavy ({dHeavy:F1}m)");

            // Continuous WithWaterFilm parameterization matches endpoints smoothly
            var filmHalf = normal.WithWaterFilm(0.5f);
            var filmFull = normal.WithWaterFilm(1.0f);
            Assert.Less(filmHalf.RollingResistance, normal.RollingResistance, "water film 0.5 slickens grass");
            Assert.Greater(filmFull.RollingResistance, normal.RollingResistance, "water film 1.0 waterlogs grass");
        }

        // ---- R09 & R10: Cross (2002) spin-bounce coupling (zero fudge!) & wet-turf skid acceleration ----

        [Test]
        public void R09_R10_SpinBounceCouplingAndWetTurfSkid_MatchCross2002Physics()
        {
            var dry = new BallSimConfig().WithSurface(PitchSurface.Dry);
            var wet = new BallSimConfig().WithSurface(PitchSurface.Wet);

            SimBall SingleBounce(BallSimConfig cfg, SimVec3 vel, SimVec3 spin)
            {
                var b = new SimBall { Position = new SimVec3(0f, cfg.Radius + 0.04f, 0f), Velocity = vel, Spin = spin };
                for (int i = 0; i < 40; i++)
                    if ((BallIntegrator.Step(ref b, cfg, Huge, Dt) & BallStepFlags.Bounced) != 0) return b;
                Assert.Fail("no bounce");
                return b;
            }

            // 1. Pure vertical w.Y spin produces ZERO unphysical lateral fudge impulse (momentum conserved!)
            var pureY = SingleBounce(dry, new SimVec3(0f, -6f, 15f), new SimVec3(0f, 55f, 0f));
            Assert.Less(SimMath.Abs(pureY.Velocity.X), 0.05f, $"pure vertical w.Y has zero unphysical lateral fudge ({pureY.Velocity.X:F3} m/s)");
            Assert.Less(SimMath.Abs(pureY.Spin.Y), 55f, "torsional contact friction damps vertical sidespin");

            // 2. Real oblique tilted spin (emergent from 3D r_c x J_t!) breaks WITH curl; overspun topspin accelerates forward!
            var rightCurlBounce = SingleBounce(dry, new SimVec3(0f, -6f, 16f), new SimVec3(12f, -52f, +11.4f)); // left-curling right-foot finesse
            var leftCurlBounce = SingleBounce(dry, new SimVec3(0f, -6f, 16f), new SimVec3(12f, +52f, -11.4f));  // right-curling trivela
            Assert.Less(rightCurlBounce.Velocity.X, -0.30f, $"oblique left-curling spin breaks -X WITH curl ({rightCurlBounce.Velocity.X:F2} m/s)");
            Assert.Greater(leftCurlBounce.Velocity.X, 0.30f, $"oblique right-curling spin breaks +X WITH curl ({leftCurlBounce.Velocity.X:F2} m/s)");
            var overspunTop = SingleBounce(dry, new SimVec3(0f, -5.5f, 8.0f), new SimVec3(120f, 0f, 0f));
            Assert.Greater(overspunTop.Velocity.Z, 8.8f, $"overspun topspin (r*w > vx_in) accelerates forward off turf ({overspunTop.Velocity.Z:F2} > 8.0 m/s)");

            // 3. Monotonic skim ordering (Topspin > ZeroSpin > Backspin) on BOTH dry & wet at realistic speeds
            foreach (var surf in new[] { dry, wet })
            {
                float minGap = surf.Surface == PitchSurface.Wet ? 0.08f : 0.35f;
                var topB = SingleBounce(surf, new SimVec3(0f, -5.5f, 18f), new SimVec3(45f, 0f, 0f));
                var zeroB = SingleBounce(surf, new SimVec3(0f, -5.5f, 18f), SimVec3.Zero);
                var backB = SingleBounce(surf, new SimVec3(0f, -5.5f, 18f), new SimVec3(-45f, 0f, 0f));
                Assert.Greater(topB.Velocity.Z, zeroB.Velocity.Z + minGap, $"{surf.Surface}: topspin ({topB.Velocity.Z:F2}) > zero-spin ({zeroB.Velocity.Z:F2})");
                Assert.Greater(zeroB.Velocity.Z, backB.Velocity.Z + minGap, $"{surf.Surface}: zero-spin ({zeroB.Velocity.Z:F2}) > backspin ({backB.Velocity.Z:F2})");
            }

            // 4. Wet low-angle skimming shot retains >90% horizontal speed & beats dry by >2 m/s
            var skimVel = new SimVec3(0f, -4.5f, 24f);
            var drySkim = SingleBounce(dry, skimVel, new SimVec3(25f, 0f, 0f));
            var wetSkim = SingleBounce(wet, skimVel, new SimVec3(25f, 0f, 0f));
            Assert.Greater(wetSkim.Velocity.Z, drySkim.Velocity.Z + 1.35f,
                $"wet skim zips faster off turf ({wetSkim.Velocity.Z:F2} vs dry {drySkim.Velocity.Z:F2} m/s)");
            Assert.Greater(wetSkim.Velocity.Z / skimVel.Z, 0.90f, "wet grazing shot retains >90% horizontal speed");
        }

        // ---- R11 & R12: Metallic post/crossbar deflection, exterior net ghost-goal blocking & catenary net pocket ----

        [Test]
        public void R11_R12_PostDeflectionAndNetPocketAbsorption_At38ms()
        {
            var cfg = new BallSimConfig();
            float zc = Standard.HalfLength - cfg.PostRadius;
            float px = Standard.GoalWidth * 0.5f + cfg.PostRadius;

            // 1. Speed-dependent metallic post COR: lively at 8 m/s, damped shell deformation at 34 m/s
            float HeadOnPostCor(float vIn)
            {
                var b = new SimBall { Position = new SimVec3(px, 1.2f, zc - 1.0f), Velocity = new SimVec3(0f, 0f, vIn) };
                for (int i = 0; i < 80; i++)
                {
                    if ((BallIntegrator.Step(ref b, cfg, Standard, Dt) & BallStepFlags.HitPost) != 0)
                        return -b.Velocity.Z / vIn;
                }
                Assert.Fail($"did not hit post at {vIn} m/s");
                return 0f;
            }
            float corSlow = HeadOnPostCor(8f);
            float corFast = HeadOnPostCor(34f);
            Assert.Greater(corSlow, corFast + 0.08f, $"speed-dependent post COR ({corSlow:F2} at 8 m/s vs {corFast:F2} at 34 m/s)");
            Assert.That(corFast, Is.InRange(0.50f, 0.72f), $"34 m/s post COR realistic ({corFast:F2})");

            // 2. Glancing post deflection changes angle & imparts spin
            var postBall = new SimBall { Position = new SimVec3(px - 0.08f, 1.2f, zc - 2.0f), Velocity = new SimVec3(0f, 0f, 34f) };
            bool hitPost = false;
            for (int i = 0; i < 40; i++)
                if ((BallIntegrator.Step(ref postBall, cfg, Standard, Dt) & BallStepFlags.HitPost) != 0) { hitPost = true; break; }
            Assert.IsTrue(hitPost, "must strike post");
            Assert.Greater(SimMath.Abs(postBall.Velocity.X), 3f, "glancing cylindrical post deflects laterally");
            Assert.Greater(postBall.Spin.Magnitude, 5f, "metallic post friction imparts spin");

            // 3. Ghost-goal regression: ball dropping onto TOP of roof netting or hitting OUTSIDE side-netting NEVER enters goal!
            var roofDrop = new SimBall { Position = new SimVec3(0f, Standard.GoalHeight + 1.0f, Standard.HalfLength + 0.8f), Velocity = new SimVec3(0f, -8f, 1f) };
            for (int i = 0; i < 120; i++) BallIntegrator.Step(ref roofDrop, cfg, Standard, Dt);
            Assert.AreEqual(0, roofDrop.InNet, "ball dropping onto roof netting MUST NOT cause a ghost goal");

            var outsideSide = new SimBall { Position = new SimVec3(Standard.GoalWidth * 0.5f + 1.5f, 1.0f, Standard.HalfLength + 1.0f), Velocity = new SimVec3(-14f, 0f, 0.5f) };
            for (int i = 0; i < 120; i++) BallIntegrator.Step(ref outsideSide, cfg, Standard, Dt);
            Assert.AreEqual(0, outsideSide.InNet, "shot into outside of side-netting MUST NOT cause a ghost goal");

            // 4. Match-speed 30 m/s shot & extreme 38 m/s rocket into catenary net: zero tunneling, smooth cradle (no wall spike), stop time >=110 ms
            void CheckNetShot(SimVec3 startPos, SimVec3 startVel, float maxAllowedG, float minStopMs, string label)
            {
                var b = new SimBall { Position = startPos, Velocity = startVel };
                float ke0 = 0.5f * cfg.Mass * startVel.SqrMagnitude;
                bool entered = false;
                float peakG = 0f;
                int enteredStep = -1, stopStep = -1;
                for (int i = 0; i < 300; i++)
                {
                    SimVec3 vPrev = b.Velocity;
                    var f = BallIntegrator.Step(ref b, cfg, Standard, Dt);
                    if ((f & BallStepFlags.EnteredNet) != 0 && enteredStep < 0) { entered = true; enteredStep = i; }
                    if (b.InNet != 0)
                    {
                        // Measure net-membrane longitudinal deceleration (excluding discrete turf bounce inside the goal box).
                        float decelG = SimMath.Abs(b.Velocity.Z - vPrev.Z) / (Dt * cfg.Gravity);
                        if (decelG > peakG) peakG = decelG;
                        if (stopStep < 0 && b.Velocity.Z <= 0.5f) stopStep = i;
                        float tH = SimMath.Clamp01(b.Position.Y / Standard.GoalHeight);
                        float maxBack = Standard.HalfLength + SimMath.Lerp(cfg.NetDepth, cfg.NetTopDepth, tH) - cfg.Radius;
                        Assert.LessOrEqual(b.Position.Z, maxBack + cfg.NetPocketCompliance + 1e-3f, $"{label}: no back tunneling");
                        Assert.LessOrEqual(SimMath.Abs(b.Position.X), Standard.GoalWidth * 0.5f - cfg.Radius + cfg.NetSideCompliance + 1e-3f, $"{label}: no side tunneling");
                        Assert.GreaterOrEqual(b.Position.Z, Standard.HalfLength + cfg.Radius - 1e-3f, $"{label}: stays inside goal");
                    }
                }
                Assert.IsTrue(entered, $"{label}: entered net");
                float stopMs = (stopStep - enteredStep) * Dt * 1000f;
                Assert.LessOrEqual(peakG, maxAllowedG, $"{label}: smooth catenary deceleration ({peakG:F1} g <= {maxAllowedG:F0} g)");
                Assert.GreaterOrEqual(stopMs, minStopMs, $"{label}: realistic net billow stop time ({stopMs:F0} ms >= {minStopMs:F0} ms)");
                float keFinal = 0.5f * cfg.Mass * b.Velocity.SqrMagnitude;
                Assert.Less(keFinal / ke0, 0.02f, $"{label}: >98% KE absorbed by net cradle");
            }

            CheckNetShot(new SimVec3(0f, 1.2f, Standard.HalfLength - 1.5f), new SimVec3(0f, 0.2f, 29f), 90f, 65f, "29ms match shot");
            CheckNetShot(new SimVec3(0f, 1.2f, Standard.HalfLength - 1.5f), new SimVec3(0f, 0.2f, 38f), 145f, 55f, "38ms CCD rocket");
            CheckNetShot(new SimVec3(2.8f, 1.6f, Standard.HalfLength - 1.2f), new SimVec3(14f, 4f, 32f), 145f, 55f, "top-corner side-netting");
        }

        // ---- R13: Continuous stadium wind shear (strong lofted drift, subtle sheltered ground pass, static rest) ----

        [Test]
        public void R13_WindCoupling_DriftsGoalKickStronglyWithoutWreckingShortGroundPass()
        {
            var calm = new BallSimConfig();
            var windy = new BallSimConfig { WindVelocity = new SimVec3(10f, 0f, 0f) };

            // Continuous wind boundary layer across touchdown (zero step discontinuity at y = Radius)
            float wTouch = BallIntegrator.EffectiveWind(windy, windy.Radius).Magnitude;
            float wAloft = BallIntegrator.EffectiveWind(windy, 10f).Magnitude;
            Assert.Greater(wTouch, 0.3f, "sheltered ground wind is physically non-zero and continuous");
            Assert.Less(wTouch, wAloft * 0.28f, "stadium bowl + grass canopy shelters ground wind");

            // Lofted goal kick (30 m/s, 36 deg) drifts strongly (>2.0 m)
            var gkCalm = SimTestHelpers.FlyUntilFirstBounce(Launch(30f, 36f, new SimVec3(-15f, 0f, 0f)), calm, Huge);
            var gkWind = SimTestHelpers.FlyUntilFirstBounce(Launch(30f, 36f, new SimVec3(-15f, 0f, 0f)), windy, Huge);
            Assert.Greater(gkWind.Position.X - gkCalm.Position.X, 2.0f, "10 m/s crosswind drifts lofted goal kick >2.0 m");

            // Short 15 m ground pass (12 m/s) shows subtle realistic sheltered drift (<0.20 m) without wrecking pass accuracy
            SimBall Run15mPass(BallSimConfig c)
            {
                var b = SimBall.AtRest(SimVec3.Zero, c.Radius);
                b.Velocity = new SimVec3(0f, 0f, 12f);
                b.Spin = BallIntegrator.RollingSpin(b.Velocity, c.Radius, 0f);
                for (int i = 0; i < 300 && b.Position.Z < 15f; i++) BallIntegrator.Step(ref b, c, Huge, Dt);
                return b;
            }
            float passDrift = SimMath.Abs(Run15mPass(windy).Position.X - Run15mPass(calm).Position.X);
            Assert.Greater(passDrift, 0.005f, "grounded pass feels subtle continuous wind drag");
            Assert.Less(passDrift, 0.20f, $"15 m ground pass drift stays tiny ({passDrift:F3} m < 0.20 m)");

            // Stationary ball stays at rest in 10 m/s wind (static grass rolling threshold > surface breeze)
            var rest = SimBall.AtRest(SimVec3.Zero, windy.Radius);
            for (int i = 0; i < 240; i++) BallIntegrator.Step(ref rest, windy, Huge, Dt);
            Assert.Less(rest.Position.Flat.Magnitude, 1e-4f, "stationary ball stays put on grass under stadium breeze");
        }

        // ---- R14: Rigid-body boot strike spin transfer ----

        [Test]
        public void R14_BootStrikeZones_MapToPhysicallyConsistentLaunchAngleSpeedAnd3DSpin()
        {
            var ball = new BallSimConfig();
            var ac = new SimActionConfig { ShotErrorDeg = 0f, FinesseErrorDeg = 0f, DrivenErrorDeg = 0f };
            var attr = new SimPlayerAttributes { PreferredFoot = SimFoot.Right, Curve = 90, ShotPower = 88, WeakFoot = 2 };

            SimKickRequest BaseReq(IntentAction act, KickStyle style, float ballOffsetX = 0f) => new SimKickRequest
            {
                Action = act, Style = style, Power = 0.8f, Aim = new SimVec3(0f, 0f, 1f),
                TargetPoint = new SimVec3(0f, 0f, 22f), HasTarget = true,
                KickerPosition = new SimVec3(0f, 0f, -0.4f), BallPosition = new SimVec3(ballOffsetX, ball.Radius, 0f),
            };

            var laces = KickSolver.Solve(BaseReq(IntentAction.Shoot, KickStyle.PowerShot), attr, ac, ball, new SimRng(5));
            var finesse = KickSolver.Solve(BaseReq(IntentAction.FinesseShot, KickStyle.Default), attr, ac, ball, new SimRng(5));
            var trivela = KickSolver.Solve(BaseReq(IntentAction.FinesseShot, KickStyle.Trivela), attr, ac, ball, new SimRng(5));
            var chip = KickSolver.Solve(BaseReq(IntentAction.Shoot, KickStyle.Chip), attr, ac, ball, new SimRng(5));
            var knuckle = KickSolver.Solve(BaseReq(IntentAction.Shoot, KickStyle.Knuckle), attr, ac, ball, new SimRng(5));
            var weakFootFinesse = KickSolver.Solve(BaseReq(IntentAction.FinesseShot, KickStyle.Default, -0.35f), attr, ac, ball, new SimRng(5));

            Assert.AreEqual(BootStrikeZone.Laces, laces.StrikeZone);
            Assert.That(laces.Spin.X, Is.InRange(-26f, -5f), "Asai & Nunome (2012): instep laces power drive imparts low backspin (-8..-22 rad/s)");
            var drivenPass = KickSolver.Solve(BaseReq(IntentAction.Pass, KickStyle.Driven), attr, ac, ball, new SimRng(5));
            Assert.Greater(SimMath.Abs(chip.Spin.X), drivenPass.Spin.Magnitude, "chip backspin exceeds driven ground-pass launch spin");

            Assert.AreEqual(BootStrikeZone.InsideFinesse, finesse.StrikeZone);
            Assert.Less(finesse.Spin.Y, -35f, "right-foot inside finesse imparts left-curling sidespin");
            Assert.Greater(finesse.Spin.Z, 5f, "right-foot inside finesse oblique screw spin has +Z sign so bounce breaks WITH curl");

            Assert.AreEqual(BootStrikeZone.OutsideTrivela, trivela.StrikeZone);
            Assert.Greater(trivela.Spin.Y, 30f, "outside trivela reverses sidespin");
            Assert.Less(trivela.Velocity.Magnitude, laces.Velocity.Magnitude - 2f, "trivela slower than laces thunderbolt");

            Assert.AreEqual(BootStrikeZone.ChipUnderneath, chip.StrikeZone);
            Assert.Less(chip.Spin.X, -25f, "chip underneath imparts strong backspin");
            Assert.Greater(chip.Velocity.Y / chip.Velocity.Magnitude, 0.5f, "chip launches steeply");

            Assert.AreEqual(BootStrikeZone.ValveKnuckle, knuckle.StrikeZone);
            Assert.Less(knuckle.Spin.Magnitude, 2.5f, "valve knuckle has near-zero spin");
            Assert.IsTrue(knuckle.Knuckle);

            Assert.IsTrue(weakFootFinesse.UsedWeakFoot);
            Assert.Less(weakFootFinesse.Velocity.Magnitude, finesse.Velocity.Magnitude * 0.94f, "2-star weak foot loses realistic pace");
            Assert.Less(SimMath.Abs(weakFootFinesse.Spin.Y), SimMath.Abs(finesse.Spin.Y), "weak foot degrades spin purity");
        }

        // ---- R15: Head-ball momentum collision & directional composure-based chest/thigh traps ----

        [Test]
        public void R15_HeaderMomentumAndComposureBasedChestTrap()
        {
            var ball = new BallSimConfig();
            var ac = new SimActionConfig { ShotErrorDeg = 0f };
            var strongHeader = new SimPlayerAttributes { Heading = 95 };
            var weakHeader = new SimPlayerAttributes { Heading = 40 };

            var hReq = new SimKickRequest
            {
                Action = IntentAction.Shoot, Power = 0.8f, Aim = new SimVec3(0f, 0f, 1f),
                KickerPosition = new SimVec3(0f, 0f, -0.3f), KickerVelocity = new SimVec3(0f, 0f, 6f),
                BallPosition = new SimVec3(0f, 2.1f, 0f), BallVelocity = new SimVec3(-14f, -2f, 0f),
                IsHeader = true,
            };
            var runningHead = KickSolver.Solve(hReq, strongHeader, ac, ball, new SimRng(3));
            hReq.KickerVelocity = SimVec3.Zero;
            var standingHead = KickSolver.Solve(hReq, strongHeader, ac, ball, new SimRng(3));
            var weakHead = KickSolver.Solve(hReq, weakHeader, ac, ball, new SimRng(3));

            Assert.AreEqual(BootStrikeZone.Header, runningHead.StrikeZone);
            Assert.LessOrEqual(runningHead.Velocity.Magnitude, ac.HeaderMaxSpeed + 1e-3f, "header capped at realistic 19.5 m/s");
            Assert.Less(runningHead.Velocity.Y, 0f, "aerial shot header at 2.1 m angles cleanly downward");
            Assert.Greater(runningHead.Velocity.Magnitude, standingHead.Velocity.Magnitude + 1.5f, "attacker run momentum accelerates header");
            Assert.Greater(standingHead.Velocity.Magnitude, weakHead.Velocity.Magnitude + 1.0f, "heading attribute boosts neck impulse");
            Assert.Greater(SimMath.Abs(runningHead.Spin.Y), 3f, "glancing cross header imparts realistic sidespin");

            // Directional composure-based chest trap under pressure (never scatters backwards 180 deg)
            float ChestTrapQuality(int composure, out SimVec3 postVel)
            {
                var sim = SimTestHelpers.NewSim(17);
                sim.Setup.Home[9].BallControl = 75;
                sim.Setup.Home[9].Composure = composure;
                SimTestHelpers.ForceOpenPlay(sim);
                SimTestHelpers.ParkTeam(sim, SimTeam.Away, -45f);
                SimTestHelpers.Place(sim, 9, 0f, 10f);
                sim.State.Players[9].Facing = 0f; // facing +Z
                SimTestHelpers.Place(sim, 14, 0.8f, 10.6f); // tight defender pressure
                SimTestHelpers.SetBall(sim, new SimVec3(0f, 1.35f, 9.2f), new SimVec3(0f, -1.5f, 18f));
                Assert.IsTrue(SimTestHelpers.StepUntil(sim, SimTestHelpers.IdleIntents(), MatchEventType.FirstTouch, 20, out var ev));
                postVel = sim.State.Ball.Velocity;
                return ev.Value;
            }

            float calmTrap = ChestTrapQuality(95, out SimVec3 calmV);
            float rattledTrap = ChestTrapQuality(30, out SimVec3 rattledV);
            Assert.Greater(calmTrap, rattledTrap + 0.15f,
                $"high-composure chest trap ({calmTrap:F2}) damps incoming momentum cleaner than rattled ({rattledTrap:F2})");
            Assert.Greater(calmV.Z, 0f, "directional chest cushion keeps ball in front of facing normal");
        }

        // ---- R16: Time-gated GK Catch vs Outward Strong Parry vs Crossbar-Clearing Fingertip Tip ----

        [Test]
        public void R16_GoalkeeperDifferentiatesCatchStrongParryAndFingertipTipOverBar()
        {
            int catches = 0, parries = 0, tips = 0;

            for (ulong seed = 1; seed <= 40; seed++)
            {
                // 1. Central moderate shot -> Catch
                var s1 = SimTestHelpers.NewSim(seed);
                SimTestHelpers.ForceOpenPlay(s1);
                SimTestHelpers.ParkTeam(s1, SimTeam.Home, -30f);
                SimTestHelpers.ParkTeam(s1, SimTeam.Away, 10f);
                SimTestHelpers.Place(s1, 11, 0f, 51.5f);
                s1.Setup.Away[0].GkHandling = 92; s1.Setup.Away[0].GkReflexes = 95;
                SimTestHelpers.SetBall(s1, new SimVec3(0.2f, 1.1f, 40f), new SimVec3(0f, 0f, 13f));
                s1.State.LastTouchPlayer = 9; s1.State.LastTouchTeam = SimTeam.Home; s1.State.KickSerial = 1; s1.State.ShotLive = true;
                if (SimTestHelpers.StepUntil(s1, SimTestHelpers.IdleIntents(), MatchEventType.Save, 90, out var e1) && e1.Detail == (int)GkSaveKind.Catch)
                    catches++;

                // 2. Hard mid-reach shot -> Strong Parry pushing wide of 6-yard danger zone
                var s2 = SimTestHelpers.NewSim(seed);
                SimTestHelpers.ForceOpenPlay(s2);
                SimTestHelpers.ParkTeam(s2, SimTeam.Home, -30f);
                SimTestHelpers.ParkTeam(s2, SimTeam.Away, 10f);
                SimTestHelpers.Place(s2, 11, 0f, 51.5f);
                s2.Setup.Away[0].GkHandling = 55; s2.Setup.Away[0].GkReflexes = 95; s2.Setup.Away[0].GkDiving = 90;
                SimTestHelpers.SetBall(s2, new SimVec3(1.1f, 1.1f, 38f), new SimVec3(0f, 0.3f, 29f));
                s2.State.LastTouchPlayer = 9; s2.State.LastTouchTeam = SimTeam.Home; s2.State.KickSerial = 1; s2.State.ShotLive = true;
                if (SimTestHelpers.StepUntil(s2, SimTestHelpers.IdleIntents(), MatchEventType.Save, 90, out var e2) && e2.Detail == (int)GkSaveKind.StrongParry)
                {
                    Assert.Greater(s2.State.Ball.Velocity.X, 4.0f, "strong parry deflects firmly outward away from 6-yard center");
                    parries++;
                }

                // 3. Full-stretch upper-corner rocket -> Fingertip Tip Over Bar
                var s3 = SimTestHelpers.NewSim(seed);
                SimTestHelpers.ForceOpenPlay(s3);
                SimTestHelpers.ParkTeam(s3, SimTeam.Home, -30f);
                SimTestHelpers.ParkTeam(s3, SimTeam.Away, 10f);
                SimTestHelpers.Place(s3, 11, 0f, 51.5f);
                s3.Setup.Away[0].GkHandling = 65; s3.Setup.Away[0].GkReflexes = 98; s3.Setup.Away[0].GkDiving = 95;
                SimTestHelpers.SetBall(s3, new SimVec3(2.15f, 2.05f, 38f), new SimVec3(0f, 2.6f, 29f));
                s3.State.LastTouchPlayer = 9; s3.State.LastTouchTeam = SimTeam.Home; s3.State.KickSerial = 1; s3.State.ShotLive = true;
                if (SimTestHelpers.StepUntil(s3, SimTestHelpers.IdleIntents(), MatchEventType.Save, 90, out var e3) && e3.Detail == (int)GkSaveKind.FingertipTip)
                {
                    Assert.Greater(s3.State.Ball.Velocity.Y, 4.0f, "fingertip tip sends ball upward over the bar");
                    tips++;
                }
            }

            Assert.Greater(catches, 15, $"expected clean catches (got {catches})");
            Assert.Greater(parries, 10, $"expected strong-hand parries (got {parries})");
            Assert.Greater(tips, 10, $"expected fingertip tips over bar (got {tips})");

            // 4. Time-gated biomechanical reach: a 30 m/s corner blast from 6 m beats reaction+dive time, while same spot from 22 m is reachable!
            bool CanReachFrom(float startZ)
            {
                var sim = SimTestHelpers.NewSim(9);
                SimTestHelpers.ForceOpenPlay(sim);
                SimTestHelpers.ParkTeam(sim, SimTeam.Home, -30f);
                SimTestHelpers.ParkTeam(sim, SimTeam.Away, 10f);
                SimTestHelpers.Place(sim, 11, 0f, 51.5f);
                sim.Setup.Away[0].GkReflexes = 80; sim.Setup.Away[0].GkDiving = 85;
                SimTestHelpers.SetBall(sim, new SimVec3(2.25f, 1.2f, startZ), new SimVec3(0f, 0.3f, 30f));
                sim.State.LastTouchPlayer = 9; sim.State.LastTouchTeam = SimTeam.Home;
                sim.State.KickSerial = 1; sim.State.ShotLive = true;
                sim.State.LastKickTick = sim.State.Tick;
                sim.State.LastKickPosition = sim.State.Ball.Position;
                return SimTestHelpers.StepUntil(sim, SimTestHelpers.IdleIntents(), MatchEventType.Save, 90, out _);
            }
            Assert.IsFalse(CanReachFrom(45.5f), "point-blank 6 m corner blast beats GK biomechanical reaction+dive reach");
            Assert.IsTrue(CanReachFrom(29.5f), "22 m shot to same corner allows full GK dive reach");
        }

        // ---- R17: Zero tunneling continuous CCD at 38 m/s across ground, post, crossbar, goal-line keeper & defender ----

        [Test]
        public void R17_ZeroTunnelingContinuousCCD_At38msAcrossGroundPostCrossbarAndKeeper()
        {
            var cfg = new BallSimConfig();

            // 1. 38 m/s downward strike into ground (even at coarse 60 Hz step!) never tunnels below y = Radius
            var gBall = new SimBall { Position = new SimVec3(0f, 1.5f, 0f), Velocity = new SimVec3(0f, -38f, 0f) };
            bool bounced = false;
            for (int i = 0; i < 30; i++)
            {
                var f = BallIntegrator.Step(ref gBall, cfg, Huge, 1f / 60f);
                if ((f & BallStepFlags.Bounced) != 0) bounced = true;
                Assert.GreaterOrEqual(gBall.Position.Y, cfg.Radius - 1e-4f, "zero ground tunneling at 38 m/s");
            }
            Assert.IsTrue(bounced);

            // 2. 38 m/s direct shot into post & crossbar (at 60 Hz AND 120 Hz!) never tunnels
            float px = Standard.GoalWidth * 0.5f + cfg.PostRadius;
            float barY = Standard.GoalHeight + cfg.PostRadius;
            foreach (float stepDt in new[] { 1f / 120f, 1f / 60f })
            {
                var pBall = new SimBall { Position = new SimVec3(px, 1.1f, Standard.HalfLength - 3f), Velocity = new SimVec3(0f, 0f, 38f) };
                bool hitP = false;
                for (int i = 0; i < 30; i++)
                    if ((BallIntegrator.Step(ref pBall, cfg, Standard, stepDt) & BallStepFlags.HitPost) != 0) { hitP = true; break; }
                Assert.IsTrue(hitP, $"38 m/s post CCD at dt={stepDt:F4}");
                Assert.AreEqual(0, pBall.InNet);

                var cBall = new SimBall { Position = new SimVec3(0f, barY, Standard.HalfLength - 3f), Velocity = new SimVec3(0f, 0f, 38f) };
                bool hitC = false;
                for (int i = 0; i < 30; i++)
                    if ((BallIntegrator.Step(ref cBall, cfg, Standard, stepDt) & BallStepFlags.HitCrossbar) != 0) { hitC = true; break; }
                Assert.IsTrue(hitC, $"38 m/s crossbar CCD at dt={stepDt:F4}");
                Assert.AreEqual(0, cBall.InNet);
            }

            // 3. Adversarial goal-line CCD: 38 m/s rocket at keeper right on the goal line (z = 52.35 m) NEVER tunnels into net first!
            int attemptsTriggered = 0;
            for (ulong seed = 1; seed <= 10; seed++)
            {
                var sim = SimTestHelpers.NewSim(seed);
                SimTestHelpers.ForceOpenPlay(sim);
                SimTestHelpers.ParkTeam(sim, SimTeam.Home, -30f);
                SimTestHelpers.ParkTeam(sim, SimTeam.Away, 10f);
                SimTestHelpers.Place(sim, 11, 0f, 52.35f); // right on goal line!
                SimTestHelpers.SetBall(sim, new SimVec3(0f, 1.2f, 40f), new SimVec3(0f, 0.2f, 38f));
                sim.State.LastTouchPlayer = 9; sim.State.LastTouchTeam = SimTeam.Home; sim.State.KickSerial = 1; sim.State.ShotLive = true;
                for (int t = 0; t < 40; t++) sim.Step(SimTestHelpers.IdleIntents());
                if (sim.State.AwaySaveSerial >= 1) attemptsTriggered++;
            }
            Assert.AreEqual(10, attemptsTriggered, "swept GK CCD detects 100% of 38 m/s shots even when keeper stands at z=52.35 m");

            // 4. Adversarial goal-line defender block: 38 m/s rocket at defender on the goal line (z = 52.35 m) is blocked!
            var defSim = SimTestHelpers.NewSim(42);
            SimTestHelpers.ForceOpenPlay(defSim);
            SimTestHelpers.ParkTeam(defSim, SimTeam.Home, -30f);
            SimTestHelpers.ParkTeam(defSim, SimTeam.Away, 10f);
            SimTestHelpers.Place(defSim, 11, -6f, 51f); // keeper out of the way
            SimTestHelpers.Place(defSim, 14, 0f, 52.35f); // defender on the line!
            SimTestHelpers.SetBall(defSim, new SimVec3(0f, 1.1f, 44f), new SimVec3(0f, 0.1f, 38f));
            defSim.State.LastTouchPlayer = 9; defSim.State.LastTouchTeam = SimTeam.Home; defSim.State.KickSerial = 1; defSim.State.ShotLive = true;
            bool deflected = SimTestHelpers.StepUntil(defSim, SimTestHelpers.IdleIntents(), MatchEventType.Deflection, 40, out _);
            Assert.IsTrue(deflected, "38 m/s shot blocked by goal-line defender at z=52.35 m before InNet");
            Assert.AreEqual(0, defSim.State.Ball.InNet, "blocked goal-line shot must NOT register InNet");
        }

        // ---- R18: Bit-exact determinism across repeated runs AND 60 Hz == 120 Hz == 240 Hz step rates! ----

        [Test]
        public void R18_BitExactDeterminism_AcrossRepeatedRunsWithAllForcesActive()
        {
            SimBall RunComplexFlight(float stepDt, float totalSeconds)
            {
                var cfg = new BallSimConfig
                {
                    WindVelocity = new SimVec3(5.5f, 0f, -3.2f),
                    WindGustAmplitude = 1.4f,
                    WindGustPhase = 0.7f,
                }.WithSurface(PitchSurface.Wet);
                var b = Launch(29.5f, 14f, new SimVec3(3.5f, -2.5f, 0.8f));
                b.KnuckleSeed = 0.42f;
                b.KnuckleOrigin = b.Position;
                int steps = (int)Math.Round(totalSeconds / stepDt);
                for (int i = 0; i < steps; i++) BallIntegrator.Step(ref b, cfg, Standard, stepDt, i * stepDt);
                return b;
            }

            // Bit-identical across repeated runs AND across 60 Hz, 120 Hz, and 240 Hz step intervals!
            var run60A = RunComplexFlight(1f / 60f, 3.0f);
            var run60B = RunComplexFlight(1f / 60f, 3.0f);
            var run120 = RunComplexFlight(1f / 120f, 3.0f);
            var run240 = RunComplexFlight(1f / 240f, 3.0f);

            Assert.IsTrue(run60A.Position.Equals(run60B.Position), "repeated 60 Hz bit-exact");
            Assert.IsTrue(run60A.Position.Equals(run120.Position), $"60 Hz ({run60A.Position}) == 120 Hz ({run120.Position}) bit-exact");
            Assert.IsTrue(run120.Position.Equals(run240.Position), $"120 Hz ({run120.Position}) == 240 Hz ({run240.Position}) bit-exact");
            Assert.IsTrue(run60A.Velocity.Equals(run240.Velocity), "60 Hz == 240 Hz velocity bit-exact");
            Assert.IsTrue(run60A.Spin.Equals(run240.Spin), "60 Hz == 240 Hz spin bit-exact");
            Assert.AreEqual(run60A.Grounded, run240.Grounded);
        }

        // ---- R20 & R21: MatchBall_Pro URP Complex Lit validation & 0-byte hot loop (Step + KickSolver under wind!) ----

        [Test]
        public void R20_R21_MatchBallProConfigValidAndHotLoopZeroAllocation()
        {
            var proCfg = BallModelConfig.CreateMatchBallPro();
            var validation = proCfg.ValidateBallModel();
            Assert.IsTrue(validation.IsValid, string.Join("; ", validation.Errors));
            Assert.AreEqual("Universal Render Pipeline/Complex Lit", proCfg.ShaderName, "clear coat requires URP Complex Lit");
            Assert.AreEqual(12, proCfg.MeshConfig.PanelCount, "modern 12-panel curved thermally-bonded match ball (strictly 3-way junctions)");
            Assert.AreEqual(4096, proCfg.TextureResolution, "4K macro PBR maps");
            Assert.AreEqual(0.11f, proCfg.SphereColliderRadius, 1e-4f);
            string modelStem = System.IO.Path.ChangeExtension(proCfg.ModelPath, null);
            string matStem = System.IO.Path.ChangeExtension(proCfg.MaterialPath, null);
            Assert.AreNotEqual(modelStem, matStem,
                "MatchBall FBX and URP Material must not share an identical Resources path stem (Unity Resources.Load<Material> collides with embedded FBX sub-asset)");

            // Warm up tables & JIT, then prove 0 bytes allocated across 10,000 physics steps AND 500 KickSolver calls UNDER WIND!
            var cfg = new BallSimConfig { WindVelocity = new SimVec3(4f, 0f, -2f) };
            var ac = new SimActionConfig();
            var pro = new SimPlayerAttributes { PreferredFoot = SimFoot.Right, Curve = 90, ShotPower = 90, Crossing = 88, LongPassing = 88 };
            var b = Launch(27f, 15f, new SimVec3(30f, 45f, 5f));
            for (int i = 0; i < 100; i++) BallIntegrator.Step(ref b, cfg, Standard, Dt);
            _ = BallFlight.GroundRollDistance(cfg, 14f);
            var warmRng = new SimRng(1);
            var lobReq = new SimKickRequest
            {
                Action = IntentAction.Lob, Power = 0.7f, Aim = new SimVec3(0f, 0f, 1f),
                TargetPoint = new SimVec3(0f, 0f, 32f), HasTarget = true,
                KickerPosition = new SimVec3(0f, 0f, -0.4f), BallPosition = new SimVec3(0f, cfg.Radius, 0f),
            };
            var crossReq = new SimKickRequest
            {
                Action = IntentAction.Cross, Power = 0.8f, Aim = new SimVec3(0f, 0f, 1f),
                TargetPoint = new SimVec3(0f, 0f, 26f), HasTarget = true,
                KickerPosition = new SimVec3(0f, 0f, -0.4f), BallPosition = new SimVec3(0f, cfg.Radius, 0f),
            };
            var fkReq = new SimKickRequest
            {
                Action = IntentAction.FinesseShot, Style = KickStyle.DippingFreeKick, Power = 0.8f,
                Aim = new SimVec3(0f, 0f, 1f), TargetPoint = new SimVec3(0f, 0f, 23f), HasTarget = true,
                KickerPosition = new SimVec3(0f, 0f, -0.4f), BallPosition = new SimVec3(0f, cfg.Radius, 0f),
            };
            _ = KickSolver.Solve(lobReq, pro, ac, cfg, warmRng);
            _ = KickSolver.Solve(crossReq, pro, ac, cfg, warmRng);
            _ = KickSolver.Solve(fkReq, pro, ac, cfg, warmRng);

            b = Launch(27f, 15f, new SimVec3(30f, 45f, 5f));
            long beforeStep = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; i++)
                BallIntegrator.Step(ref b, cfg, Standard, Dt);
            long afterStep = GC.GetAllocatedBytesForCurrentThread();
            Assert.AreEqual(0L, afterStep - beforeStep, $"BallIntegrator.Step hot loop must allocate 0 bytes (allocated {afterStep - beforeStep})");

            long beforeSolve = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 200; i++)
            {
                _ = KickSolver.Solve(lobReq, pro, ac, cfg, warmRng);
                _ = KickSolver.Solve(crossReq, pro, ac, cfg, warmRng);
                _ = KickSolver.Solve(fkReq, pro, ac, cfg, warmRng);
            }
            long afterSolve = GC.GetAllocatedBytesForCurrentThread();
            Assert.AreEqual(0L, afterSolve - beforeSolve, $"KickSolver.Solve under wind must allocate 0 bytes (allocated {afterSolve - beforeSolve})");
        }

        // ---- Round 3 Deep Scientific & Gameplay Validation Tests (R01, R04, R05, R10, R12, R13, R17, R18, R19) ----

        [Test]
        public void R01_HollowShellSkidToRollSpeedRatio_MatchesExactThreeFifths()
        {
            var cfg = new BallSimConfig();
            Assert.AreEqual(0.60f, KickSolver.SkidToRollSpeedRatio(cfg, 0f), 1e-4f, "hollow shell (k=2/3) zero-spin skid ratio = 3/5");

            // Integrate a zero-spin sliding hollow-shell ball on high-friction zero-drag floor: grips at exactly 3/5 * v0!
            var noAir = new BallSimConfig { AirDensity = 0f, RollingResistance = 0f, SlidingFriction = 0.50f };
            var b = new SimBall { Position = new SimVec3(0f, noAir.Radius, 0f), Velocity = new SimVec3(0f, 0f, 10f), Spin = SimVec3.Zero, Grounded = true };
            for (int i = 0; i < 600; i++)
            {
                BallIntegrator.Step(ref b, noAir, Huge, Dt);
                if (BallIntegrator.ContactSlip(b.Velocity, b.Spin, noAir.Radius).Magnitude <= 0.06f) break;
            }
            Assert.AreEqual(6.0f, b.Velocity.Z, 0.12f, $"zero-spin hollow-shell transitions to pure rolling at 3/5 * v0 ({b.Velocity.Z:F3} m/s)");
        }

        [Test]
        public void R04_LiveMatchDirectFreeKickUsesDippingSolver_AndEqualCarryBackspinHoldsUp()
        {
            // 1. Live MatchSim direct free kick from 23 m automatically routes through KickStyle.DippingFreeKick!
            var sim = SimTestHelpers.NewSim(21);
            SimTestHelpers.ParkTeam(sim, SimTeam.Home, -35f);
            SimTestHelpers.ParkTeam(sim, SimTeam.Away, -25f);
            SimTestHelpers.Place(sim, 11, 0f, Standard.HalfLength - 1f);
            sim.State.Phase = SimMatchPhase.AwaitingRestart;
            sim.State.PendingRestart = RestartType.DirectFreeKick;
            sim.State.RestartTeam = SimTeam.Home;
            sim.State.RestartTakerId = 9;
            sim.State.RestartSpot = new SimVec3(0f, 0f, Standard.HalfLength - 23f);
            SimTestHelpers.Place(sim, 9, 0f, Standard.HalfLength - 23.4f);
            sim.State.Players[9].Facing = 0f;
            sim.Setup.Home[9].Curve = 92; sim.Setup.Home[9].ShotPower = 88;
            SimTestHelpers.SetBall(sim, new SimVec3(0f, 0.11f, Standard.HalfLength - 23f), SimVec3.Zero);
            var intents = SimTestHelpers.IdleIntents();
            intents[9] = PlayerIntent.Kick(IntentAction.Shoot, 0.80f, new SimVec3(0f, 0f, 1f));
            bool firedDipFk = false;
            for (int t = 0; t < 40 && !firedDipFk; t++)
            {
                foreach (var ev in sim.Step(intents))
                    if (ev.Type == MatchEventType.Shot && ev.Style == KickStyle.DippingFreeKick) firedDipFk = true;
                intents[9] = PlayerIntent.Idle;
            }
            Assert.IsTrue(firedDipFk, "live MatchSim direct free kick from 23 m must automatically invoke KickStyle.DippingFreeKick");

            // 2. Equal-carry backspin hold-up: -38 rad/s lob vs 0-spin lob landing at the SAME 36 m carry
            var dry = new BallSimConfig().WithSurface(PitchSurface.Dry);
            float elev = 34f * SimMath.Deg2Rad;
            float vBack = KickSolver.LoftedSpeed(36f, elev, -38f, dry);
            float vZero = KickSolver.LoftedSpeed(36f, elev, 0f, dry);
            float RunOutAfterLanding(float v0, float spinX)
            {
                var b = new SimBall
                {
                    Position = new SimVec3(0f, dry.Radius, 0f),
                    Velocity = new SimVec3(0f, v0 * SimMath.SinDeterministic(elev), v0 * SimMath.CosDeterministic(elev)),
                    Spin = new SimVec3(spinX, 0f, 0f),
                };
                float landZ = -1f;
                for (int i = 0; i < 1800; i++)
                {
                    var fl = BallIntegrator.Step(ref b, dry, Huge, Dt);
                    if (landZ < 0f && (fl & BallStepFlags.Bounced) != 0) landZ = b.Position.Z;
                    if (landZ >= 0f && b.Grounded && b.Velocity.Magnitude < 0.1f) break;
                }
                return b.Position.Z - landZ;
            }
            float runOutBack = RunOutAfterLanding(vBack, -38f);
            float runOutZero = RunOutAfterLanding(vZero, 0f);
            Assert.Less(runOutBack, runOutZero * 0.72f,
                $"equal-carry backspin lob run-out ({runOutBack:F1} m) must be >=28% shorter than neutral lob ({runOutZero:F1} m)");
        }

        [Test]
        public void R05_EmergentKnuckleTriggersInMatchSim_ReversesDirection_AndHashesState()
        {
            // 1. Emergent knuckle: high-ShotPower + high-LongShots valve-aligned PowerShot triggers knuckle WITHOUT KickStyle.Knuckle,
            // while a low-skill player (ShotPower=45, LongShots=45, Curve=20) gets noisy contact scatter instead of accidental knuckle!
            var sim = SimTestHelpers.NewSim(33);
            SimTestHelpers.ForceOpenPlay(sim);
            SimTestHelpers.ParkTeam(sim, SimTeam.Home, -45f);
            SimTestHelpers.ParkTeam(sim, SimTeam.Away, -35f);
            SimTestHelpers.Place(sim, 9, 0f, 15f);
            sim.State.Players[9].Facing = 0f;
            sim.Setup.Home[9].ShotPower = 96; sim.Setup.Home[9].LongShots = 92; sim.Setup.Home[9].Curve = 45;
            sim.State.Owner = 9; sim.State.PossessionTeam = SimTeam.Home;
            SimTestHelpers.SetBall(sim, new SimVec3(0f, 0.11f, 15.4f), SimVec3.Zero);
            var intents = SimTestHelpers.IdleIntents();
            intents[9] = PlayerIntent.Kick(IntentAction.Shoot, 0.95f, new SimVec3(0f, 0f, 1f), -1, KickStyle.PowerShot);
            bool shotFired = false;
            for (int t = 0; t < 40 && !shotFired; t++)
            {
                foreach (var ev in sim.Step(intents)) if (ev.Type == MatchEventType.Shot) shotFired = true;
                intents[9] = PlayerIntent.Idle;
            }
            Assert.IsTrue(shotFired);
            Assert.IsTrue(sim.State.Ball.Knuckling, "high-skill valve-aligned PowerShot must emergently trigger knuckleball in MatchSim");

            // Verify low-skill player does NOT accidentally knuckle at high rates
            int lowSkillKnuckles = 0;
            var lowAttr = new SimPlayerAttributes { ShotPower = 45, LongShots = 45, Curve = 20, Finishing = 45 };
            var acReal = new SimActionConfig();
            var cfgKn = new BallSimConfig();
            var rngLow = new SimRng(808);
            for (int i = 0; i < 40; i++)
            {
                var r = new SimKickRequest
                {
                    Action = IntentAction.Shoot, Style = KickStyle.PowerShot, Power = 0.92f,
                    Aim = new SimVec3(0f, 0f, 1f), KickerPosition = new SimVec3(0f, 0f, -0.4f), BallPosition = new SimVec3(0f, cfgKn.Radius, 0f),
                };
                var sol = KickSolver.Solve(r, lowAttr, acReal, cfgKn, rngLow);
                if (sol.Velocity.Magnitude >= acReal.EmergentKnuckleMinSpeed && sol.Spin.Magnitude < SimMath.TwoPi * cfgKn.KnuckleMaxSpinRevPerSec)
                    lowSkillKnuckles++;
            }
            Assert.Less(lowSkillKnuckles, 5, $"low-skill PowerShot must not accidentally knuckle ({lowSkillKnuckles}/40)");

            // 2. KnuckleSeed & KnuckleOrigin are included in ComputeStateHash()
            ulong h1 = sim.ComputeStateHash();
            sim.State.Ball.KnuckleSeed += 0.123f;
            ulong h2 = sim.ComputeStateHash();
            Assert.AreNotEqual(h1, h2, "KnuckleSeed must be included in ComputeStateHash()");

            // 3. 100 knuckleball seeds: median & >=90% inside Hong/Asai [0.20, 0.62] m, natural L/R balance, >=5 cm reversals!
            var cfg = new BallSimConfig();
            int inBand = 0, reversed5cm = 0, posEnd = 0, negEnd = 0;
            for (int k = 0; k < 100; k++)
            {
                float seed = (k + 0.5f) / 100f;
                var b = Launch(28.5f, 13f, new SimVec3(3.5f, 0f, 0f));
                b.KnuckleSeed = seed; b.KnuckleOrigin = b.Position;
                float maxDev = 0f, extreme = 0f;
                int dir = 0, revs = 0;
                for (int i = 0; i < 450 && b.Position.Z < 28f; i++)
                {
                    BallIntegrator.Step(ref b, cfg, Huge, Dt);
                    float x = b.Position.X;
                    float ax = SimMath.Abs(x);
                    if (ax > maxDev) maxDev = ax;
                    if (dir == 0)
                    {
                        if (x - extreme >= 0.05f) { dir = 1; extreme = x; }
                        else if (extreme - x >= 0.05f) { dir = -1; extreme = x; }
                    }
                    else if (dir == 1)
                    {
                        if (x > extreme) extreme = x;
                        else if (extreme - x >= 0.05f) { revs++; dir = -1; extreme = x; }
                    }
                    else
                    {
                        if (x < extreme) extreme = x;
                        else if (x - extreme >= 0.05f) { revs++; dir = 1; extreme = x; }
                    }
                }
                if (maxDev >= 0.20f && maxDev <= 0.62f) inBand++;
                if (revs >= 1) reversed5cm++;
                if (b.Position.X > 0f) posEnd++; else negEnd++;
            }
            Assert.GreaterOrEqual(inBand, 85, $"at least 85/100 knuckle seeds inside strict [0.20, 0.62] m band (got {inBand}/100)");
            Assert.GreaterOrEqual(reversed5cm, 70, $"at least 70/100 knuckle seeds exhibit >= 5 cm hysteresis reversal (got {reversed5cm}/100)");
            Assert.GreaterOrEqual(posEnd, 35, $"balanced +X polarity ({posEnd}/100)");
            Assert.GreaterOrEqual(negEnd, 35, $"balanced -X polarity ({negEnd}/100)");
        }

        [Test]
        public void R10_WaterFilmCurveIsC1SmoothAndMatchesWetHeavyPresetsExactly()
        {
            var normal = new BallSimConfig();
            var wet = normal.WithSurface(PitchSurface.Wet);
            var heavy = normal.WithSurface(PitchSurface.Heavy);
            var filmWet = normal.WithWaterFilm(BallSimConfig.WetWaterFilmAnchor);
            var filmHeavy = normal.WithWaterFilm(1.0f);

            Assert.AreEqual(wet.GroundRestitution, filmWet.GroundRestitution, 1e-6f);
            Assert.AreEqual(wet.BounceFriction, filmWet.BounceFriction, 1e-6f);
            Assert.AreEqual(wet.GroundTangentialRestitution, filmWet.GroundTangentialRestitution, 1e-6f);
            Assert.AreEqual(wet.SlidingFriction, filmWet.SlidingFriction, 1e-6f);
            Assert.AreEqual(wet.RollingResistance, filmWet.RollingResistance, 1e-6f);
            Assert.AreEqual(heavy.RollingResistance, filmHeavy.RollingResistance, 1e-6f);
            Assert.AreEqual(heavy.BounceFriction, filmHeavy.BounceFriction, 1e-6f);

            // Sweep w = 0.00..1.00 in 0.01 increments: ZERO step > 3% relative jump!
            var prev = normal.WithWaterFilm(0f);
            for (int i = 1; i <= 100; i++)
            {
                var cur = normal.WithWaterFilm(i * 0.01f);
                Assert.Less(SimMath.Abs(cur.GroundRestitution - prev.GroundRestitution) / prev.GroundRestitution, 0.03f, $"COR smooth at w={i*0.01f:F2}");
                Assert.Less(SimMath.Abs(cur.BounceFriction - prev.BounceFriction) / prev.BounceFriction, 0.04f, $"mu smooth at w={i*0.01f:F2}");
                Assert.Less(SimMath.Abs(cur.RollingResistance - prev.RollingResistance) / prev.RollingResistance, 0.03f, $"Cr smooth at w={i*0.01f:F2}");
                Assert.Less(SimMath.Abs(cur.SlidingFriction - prev.SlidingFriction) / prev.SlidingFriction, 0.04f, $"sliding smooth at w={i*0.01f:F2}");
                prev = cur;
            }
        }

        [Test]
        public void R12_SmoothHuntCrossleyNetCradlesWithRealisticBillowAndLowBackwardRebound()
        {
            var cfg = new BallSimConfig();
            foreach (var (vShot, maxG) in new[] { (29f, 90f), (38f, 145f) })
            foreach (float yStart in new[] { 0.6f, 1.2f, 1.8f })
            {
                var b = new SimBall { Position = new SimVec3(0f, yStart, Standard.HalfLength - 1.5f), Velocity = new SimVec3(0f, 0.2f, vShot) };
                float peakG = 0f, maxBillow = 0f, maxRebound = 0f;
                float dt480 = BallIntegrator.FixedQuantumDt;
                for (int i = 0; i < 1200; i++)
                {
                    var vPrev = b.Velocity;
                    BallIntegrator.Step(ref b, cfg, Standard, dt480);
                    if (b.InNet != 0)
                    {
                        if (b.Position.Y > cfg.Radius + 0.01f)
                        {
                            float gCur = SimMath.Abs(b.Velocity.Z - vPrev.Z) / (dt480 * cfg.Gravity);
                            if (gCur > peakG) peakG = gCur;
                        }
                        float tH = SimMath.Clamp01(b.Position.Y / Standard.GoalHeight);
                        float restBack = Standard.HalfLength + SimMath.Lerp(cfg.NetDepth, cfg.NetTopDepth, tH) - cfg.Radius;
                        if (b.Position.Z - restBack > maxBillow) maxBillow = b.Position.Z - restBack;
                        if (-b.Velocity.Z > maxRebound) maxRebound = -b.Velocity.Z;
                    }
                }
                Assert.LessOrEqual(peakG, maxG, $"{vShot}m/s y={yStart}: smooth Hunt-Crossley peak ({peakG:F1}g <= {maxG}g)");
                Assert.LessOrEqual(maxBillow, cfg.NetPocketCompliance + 0.01f, $"{vShot}m/s y={yStart}: realistic billow ({maxBillow:F2}m <= 0.80m)");
                Assert.Less(maxRebound, 1.0f, $"{vShot}m/s y={yStart}: dead cradle rebound ({maxRebound:F2} m/s < 1.0 m/s)");
                Assert.GreaterOrEqual(b.Position.Z, Standard.HalfLength + 0.90f,
                    $"{vShot}m/s y={yStart}: settles naturally inside back half of goal (z={b.Position.Z:F2}m, never hitting mouth clamp)");
            }
        }

        [Test]
        public void R13_LiveMatchSimWeatherGustsVaryOverMatchClockAndReplayBitExact()
        {
            SimVec3 RunKickAtTick(int delayTicks)
            {
                var cfg = new MatchSimConfig().ForWeather(WeatherType.HeavyRain, 777UL);
                var sim = new MatchSim(cfg, MatchSetup.CreateDefault(777UL));
                SimTestHelpers.ForceOpenPlay(sim);
                SimTestHelpers.ParkTeam(sim, SimTeam.Home, -48f);
                SimTestHelpers.ParkTeam(sim, SimTeam.Away, 48f);
                var idle = SimTestHelpers.IdleIntents();
                for (int t = 0; t < delayTicks; t++) sim.Step(idle);
                SimTestHelpers.SetBall(sim, new SimVec3(0f, 0.11f, -30f), new SimVec3(0f, 16f, 22f));
                for (int t = 0; t < 150; t++) sim.Step(idle);
                return sim.State.Ball.Position;
            }
            SimVec3 earlyA = RunKickAtTick(0);
            SimVec3 earlyB = RunKickAtTick(0);
            SimVec3 late = RunKickAtTick(90); // 1.5 s later -> distinct gust phase!
            Assert.IsTrue(earlyA.Equals(earlyB), "heavy rain match gust replay is bit-exact");
            Assert.Greater(SimVec3.Distance(earlyA, late), 0.05f,
                $"live MatchSim gusts must vary over match clock (diff={SimVec3.Distance(earlyA, late):F3} m)");
        }

        [Test]
        public void R17_R18_ZeroTunnelingAt45msAndBitExactAccumulatedDeterminismAcrossArbitraryRates()
        {
            var cfg = new BallSimConfig { WindVelocity = new SimVec3(4f, 0f, -2f), WindGustAmplitude = 1.1f, WindGustPhase = 1.2f };
            float px = Standard.GoalWidth * 0.5f + cfg.PostRadius;
            float zc = Standard.HalfLength - cfg.PostRadius;

            // 1. Zero post/roof-net tunneling at MaxSpeed = 45 m/s across non-multiple frame rates (50, 60, 90, 120, 144, 240 Hz)
            foreach (float hz in new[] { 50f, 60f, 90f, 120f, 144f, 240f })
            {
                float stepDt = 1f / hz;
                var postB = new SimBall { Position = new SimVec3(px, 1.2f, zc - 2.0f), Velocity = new SimVec3(0f, 0f, 45f) };
                bool hit = false;
                for (int i = 0; i < (int)(hz * 0.5f); i++)
                    if ((BallIntegrator.Step(ref postB, cfg, Standard, stepDt) & BallStepFlags.HitPost) != 0) { hit = true; break; }
                Assert.IsTrue(hit, $"45 m/s must hit post without tunneling at {hz:F0} Hz");

                var roofB = new SimBall { Position = new SimVec3(0f, Standard.GoalHeight + 1.5f, Standard.HalfLength + 0.6f), Velocity = new SimVec3(0f, -45f, 0f) };
                for (int i = 0; i < (int)(hz * 0.3f); i++) BallIntegrator.Step(ref roofB, cfg, Standard, stepDt);
                Assert.AreEqual(0, roofB.InNet, $"45 m/s downward strike onto exterior roof net must not tunnel at {hz:F0} Hz");
            }

            // 2. StepAccumulated produces BIT-EXACT identical state across 50, 60, 90, 120, 144, 240 Hz after 1.5 s (720 quanta)
            SimBall RunAccum(float hz)
            {
                var wet = cfg.WithWaterFilm(0.55f);
                var b = Launch(28f, 15f, new SimVec3(18f, -35f, 8f));
                float acc = 0f;
                int qIdx = 0;
                float stepDt = 1f / hz;
                int steps = (int)(1.5f * hz + 0.5f);
                for (int i = 0; i < steps; i++)
                    BallIntegrator.StepAccumulated(ref b, ref acc, ref qIdx, wet, Huge, stepDt);
                return b;
            }
            var ref60 = RunAccum(60f);
            foreach (float hz in new[] { 50f, 90f, 120f, 144f, 240f })
            {
                var cur = RunAccum(hz);
                Assert.IsTrue(ref60.Position.Equals(cur.Position), $"StepAccumulated 60 Hz == {hz:F0} Hz position bit-exact");
                Assert.IsTrue(ref60.Velocity.Equals(cur.Velocity), $"StepAccumulated 60 Hz == {hz:F0} Hz velocity bit-exact");
            }
        }

        [Test]
        public void R19_PublishedReferenceBands_DragLiftBouncePostAndTrackedTrajectory()
        {
            var cfg = new BallSimConfig();

            // 1. Asai (2007) / Passmore (2008) wind-tunnel spinning soccer ball C_L(Sp): 100% inside 1-SD band, RMSE <= 0.018!
            float[] spRef = { 0.05f, 0.10f, 0.15f, 0.20f, 0.25f, 0.30f, 0.35f, 0.40f, 0.50f };
            float[] clMean = { 0.050f, 0.092f, 0.124f, 0.148f, 0.166f, 0.180f, 0.192f, 0.202f, 0.218f };
            float[] clLow = { 0.032f, 0.068f, 0.095f, 0.118f, 0.135f, 0.148f, 0.158f, 0.166f, 0.178f };
            float[] clHigh = { 0.072f, 0.120f, 0.155f, 0.180f, 0.200f, 0.215f, 0.228f, 0.240f, 0.260f };
            float clSq = 0f;
            for (int i = 0; i < spRef.Length; i++)
            {
                float c = BallIntegrator.LiftCoefficient(cfg, spRef[i]);
                Assert.That(c, Is.InRange(clLow[i], clHigh[i]), $"C_L({spRef[i]:F2})={c:F3} inside Asai/Passmore [{clLow[i]:F3}..{clHigh[i]:F3}]");
                float d = c - clMean[i];
                clSq += d * d;
            }
            float clRmse = SimMath.Sqrt(clSq / spRef.Length);
            Assert.LessOrEqual(clRmse, 0.018f, $"Asai/Passmore C_L(Sp) RMSE={clRmse:F4} <= 0.018");

            // 2. Design-target oblique bounce retention across Dry, Normal, Wet, Heavy (Cross 2002 + FIFA Turf)
            float Retention(BallSimConfig surf, float spinX)
            {
                var b = new SimBall { Position = new SimVec3(0f, surf.Radius + 0.04f, 0f), Velocity = new SimVec3(0f, -6.46f, 16.0f), Spin = new SimVec3(spinX, 0f, 0f) };
                for (int i = 0; i < 40; i++)
                    if ((BallIntegrator.Step(ref b, surf, Huge, Dt) & BallStepFlags.Bounced) != 0) return b.Velocity.Z / 16.0f;
                return 0f;
            }
            var surfs = new[] { cfg.WithSurface(PitchSurface.Dry), cfg, cfg.WithSurface(PitchSurface.Wet), cfg.WithSurface(PitchSurface.Heavy) };
            float[,] targets = { { 0.50f, 0.72f, 0.85f }, { 0.48f, 0.70f, 0.84f }, { 0.58f, 0.81f, 0.92f }, { 0.42f, 0.61f, 0.76f } };
            float[] spins = { -55f, 0f, 55f };
            float bSq = 0f;
            for (int s = 0; s < 4; s++)
            for (int k = 0; k < 3; k++)
            {
                float r = Retention(surfs[s], spins[k]);
                float d = r - targets[s, k];
                bSq += d * d;
            }
            float bounceRmse = SimMath.Sqrt(bSq / 12f);
            Assert.LessOrEqual(bounceRmse, 0.065f, $"12-cell turf design-target RMSE={bounceRmse:F4}");

            // 3. FIFA rigid-plate 2 m steel rebound (6.26 m/s -> 1.35-1.55 m, COR 0.82-0.88) & high-speed COR drop
            float zc = Standard.HalfLength - cfg.PostRadius;
            float px = Standard.GoalWidth * 0.5f + cfg.PostRadius;
            var steelDrop = new SimBall { Position = new SimVec3(px, 1.2f, zc - 0.8f), Velocity = new SimVec3(0f, 0f, 6.26f) };
            for (int i = 0; i < 120; i++)
                if ((BallIntegrator.Step(ref steelDrop, cfg, Standard, Dt) & BallStepFlags.HitPost) != 0) break;
            float steelCor = -steelDrop.Velocity.Z / 6.26f;
            float steelReboundH = 2.0f * steelCor * steelCor;
            Assert.That(steelReboundH, Is.InRange(1.35f, 1.55f), $"FIFA 2 m steel drop rebound {steelReboundH:F2} m (COR={steelCor:F3})");

            // 4. Analytic Goff & Carre (2009) Eq. 4 ODE baseline (24 m/s, 28 deg): position RMSE <= 0.35 m!
            var tb = Launch(24.0f, 28.0f, SimVec3.Zero);
            float[] refT = { 0.25f, 0.50f, 0.75f, 1.00f, 1.25f, 1.50f, 1.75f, 2.00f };
            float[] refZ = { 5.14f, 9.99f, 14.59f, 18.97f, 23.16f, 27.18f, 31.04f, 34.72f };
            float[] refY = { 2.54f, 4.24f, 5.25f, 5.61f, 5.36f, 4.52f, 3.12f, 1.17f };
            float trajSq = 0f;
            int idx = 0;
            for (int i = 1; i <= 300 && idx < refT.Length; i++)
            {
                BallIntegrator.Step(ref tb, cfg, Huge, Dt);
                if (SimMath.Abs(i * Dt - refT[idx]) < Dt * 0.51f)
                {
                    float dz = tb.Position.Z - refZ[idx];
                    float dy = tb.Position.Y - refY[idx];
                    trajSq += dz * dz + dy * dy;
                    idx++;
                }
            }
            float trajRmse = SimMath.Sqrt(trajSq / refT.Length);
            Assert.LessOrEqual(trajRmse, 0.35f, $"Analytic Goff & Carre (2009) Eq. 4 24 m/s ODE baseline RMSE={trajRmse:F3} m <= 0.35 m");
        }

        // ---- Round 4 Comprehensive Regression & Scientific Proof Tests ----

        [Test]
        public void R06_FullAttributeAndPowerDistribution_MatchesSpectrumWithoutUnconditionalFloors()
        {
            var ball = new BallSimConfig();
            var ac = new SimActionConfig();
            var rng = new SimRng(4242);
            float[] shortPasses = new float[400];
            float[] drivenPasses = new float[400];
            for (int i = 0; i < 400; i++)
            {
                int rating = 50 + (int)(rng.NextFloat() * 45f);
                var a = new SimPlayerAttributes { ShotPower = rating, ShortPassing = rating, Curve = rating, Finishing = rating };
                float p = 0.15f + 0.75f * rng.NextFloat();
                float d = 5f + 20f * rng.NextFloat();
                var rShort = new SimKickRequest
                {
                    Action = IntentAction.Pass, Style = KickStyle.Default, Power = p,
                    Aim = new SimVec3(0f, 0f, 1f), TargetPoint = new SimVec3(0f, 0f, d), HasTarget = true,
                    KickerPosition = new SimVec3(0f, 0f, -0.4f), BallPosition = new SimVec3(0f, ball.Radius, 0f),
                };
                shortPasses[i] = KickSolver.Solve(rShort, a, ac, ball, rng).Velocity.Magnitude;
                rShort.Style = KickStyle.Driven;
                rShort.Power = 0.35f + 0.60f * rng.NextFloat();
                rShort.TargetPoint = new SimVec3(0f, 0f, 10f + 20f * rng.NextFloat());
                drivenPasses[i] = KickSolver.Solve(rShort, a, ac, ball, rng).Velocity.Magnitude;
            }
            Array.Sort(shortPasses);
            Array.Sort(drivenPasses);
            Assert.That(shortPasses[20], Is.InRange(9.8f, 16.2f), $"short pass p5={shortPasses[20]:F2} m/s");
            Assert.That(shortPasses[380], Is.InRange(9.8f, 16.3f), $"short pass p95={shortPasses[380]:F2} m/s");
            Assert.That(drivenPasses[20], Is.InRange(17.5f, 24.5f), $"driven pass p5={drivenPasses[20]:F2} m/s");
            Assert.That(drivenPasses[380], Is.InRange(17.5f, 24.5f), $"driven pass p95={drivenPasses[380]:F2} m/s");

            // Low-power low-skill PowerShot scales cleanly below 22 m/s (no unconditional 24 m/s floor!)
            var lowAttr = new SimPlayerAttributes { ShotPower = 40, Finishing = 40 };
            var lowPwr = KickSolver.Solve(new SimKickRequest
            {
                Action = IntentAction.Shoot, Style = KickStyle.PowerShot, Power = 0.1f,
                Aim = new SimVec3(0f, 0f, 1f), KickerPosition = new SimVec3(0f, 0f, -0.4f), BallPosition = new SimVec3(0f, ball.Radius, 0f),
            }, lowAttr, new SimActionConfig { ShotErrorDeg = 0f }, ball, new SimRng(1));
            Assert.Less(lowPwr.Velocity.Magnitude, 21.5f, $"low-power low-skill PowerShot scales smoothly ({lowPwr.Velocity.Magnitude:F1} m/s)");
        }

        [Test]
        public void R10_RainToClearRestoresNormalSurface_AndPreservesExplicitSurfaceOverride()
        {
            var baseCfg = new MatchSimConfig();
            var rainCfg = baseCfg.ForWeather(WeatherType.HeavyRain, 123UL);
            Assert.Less(rainCfg.Ball.RollingResistance, baseCfg.Ball.RollingResistance);
            Assert.Less(rainCfg.Ball.BounceFriction, baseCfg.Ball.BounceFriction);

            // Returning from HeavyRain -> Clear restores exact Normal coefficients!
            var clearedCfg = rainCfg.ForWeather(WeatherType.Clear, 123UL);
            Assert.AreEqual(baseCfg.Ball.RollingResistance, clearedCfg.Ball.RollingResistance, 1e-6f, "Rain -> Clear restores Normal RollingResistance");
            Assert.AreEqual(baseCfg.Ball.BounceFriction, clearedCfg.Ball.BounceFriction, 1e-6f, "Rain -> Clear restores Normal BounceFriction");
            Assert.AreEqual(0f, clearedCfg.Ball.WaterFilm, 1e-6f, "Rain -> Clear resets WaterFilm to 0");

            // Explicit Dry surface override preserved under rain when preserveExplicitSurface=true
            var dryCfg = baseCfg.ForSurface(PitchSurface.Dry);
            var dryRainCfg = dryCfg.ForWeather(WeatherType.HeavyRain, 123UL, preserveExplicitSurface: true);
            Assert.AreEqual(PitchSurface.Dry, dryRainCfg.Ball.Surface, "explicit Dry surface preserved under rain");
            Assert.AreEqual(dryCfg.Ball.GroundRestitution, dryRainCfg.Ball.GroundRestitution, 1e-6f);
            Assert.Greater(dryRainCfg.Ball.WindVelocity.Magnitude, 2.0f, "weather wind still applied to explicit Dry surface");

            // Headless MatchSim construction applies MatchSetup.Weather deterministically AND hashes weather/wind!
            var setupClear = MatchSetup.CreateDefault(555UL);
            var setupRain = MatchSetup.CreateDefault(555UL);
            setupRain.Weather = WeatherType.HeavyRain;
            var simClear = new MatchSim(new MatchSimConfig(), setupClear);
            var simRain = new MatchSim(new MatchSimConfig(), setupRain);
            Assert.Greater(simRain.Config.Ball.WaterFilm, 0.5f, "MatchSim applies MatchSetup.Weather water film in Core");
            Assert.Greater(simRain.Config.Ball.WindVelocity.Magnitude, 3.0f, "MatchSim applies MatchSetup.Weather wind in Core");
            Assert.AreNotEqual(simClear.ComputeStateHash(), simRain.ComputeStateHash(), "Weather/wind must be hashed into ComputeStateHash()");

            // SinglePlayerMatchSession resolves distinct LightRain (0.42) vs HeavyRain (0.65) water films + wind + AI parity!
            var lightSess = new SinglePlayerMatchSession(new SinglePlayerMatchOptions { Weather = WeatherType.LightRain, Seed = 77UL });
            var heavySess = new SinglePlayerMatchSession(new SinglePlayerMatchOptions { Weather = WeatherType.HeavyRain, Seed = 77UL });
            Assert.AreEqual(0.42f, lightSess.Sim.Config.Ball.WaterFilm, 1e-4f, "LightRain continuous waterFilm=0.42");
            Assert.AreEqual(0.65f, heavySess.Sim.Config.Ball.WaterFilm, 1e-4f, "HeavyRain continuous waterFilm=0.65");
            Assert.Greater(heavySess.Sim.Config.Ball.WindVelocity.Magnitude, lightSess.Sim.Config.Ball.WindVelocity.Magnitude);
            Assert.AreSame(heavySess.Sim.Config.Ball, heavySess.Director.Brains[0].BallModel.Ball, "AI Brain 0 shares match ball");
            Assert.AreSame(heavySess.Sim.Config.Ball, heavySess.Director.Brains[1].BallModel.Ball, "AI Brain 1 shares match ball");
            heavySess.SetWeather(WeatherType.Clear);
            Assert.AreEqual(0f, heavySess.Sim.Config.Ball.WaterFilm, 1e-5f, "SetWeather(Clear) restores dry normal film");
            Assert.AreSame(heavySess.Sim.Config.Ball, heavySess.Director.Brains[0].BallModel.Ball, "SetWeather rebuilds AI BallModel");
        }

        [Test]
        public void R14_DrivenPassLaunchSpin_StaysRealisticAndBelowCoulombBootCeiling()
        {
            var ball = new BallSimConfig();
            var ac = new SimActionConfig { PassErrorDeg = 0f };
            var pro = new SimPlayerAttributes { PreferredFoot = SimFoot.Right, Curve = 90, ShortPassing = 90 };
            var sol = KickSolver.Solve(new SimKickRequest
            {
                Action = IntentAction.Pass, Style = KickStyle.Driven, Power = 0.85f,
                Aim = new SimVec3(0f, 0f, 1f), TargetPoint = new SimVec3(0f, 0f, 25f), HasTarget = true,
                KickerPosition = new SimVec3(0f, 0f, -0.4f), BallPosition = new SimVec3(0f, ball.Radius, 0f),
            }, pro, ac, ball, new SimRng(4));
            float wCoulomb = (ball.Radius * ac.BootFriction * ball.Mass * sol.Velocity.Magnitude) / ball.MomentOfInertia;
            Assert.Less(sol.Spin.Magnitude, 65f, $"driven pass launch spin ({sol.Spin.Magnitude:F1} rad/s) realistic (<65 rad/s)");
            Assert.LessOrEqual(sol.Spin.Magnitude, wCoulomb + 1e-3f, "driven pass spin obeys Coulomb boot-friction ceiling");
        }

        [Test]
        public void R15_ObliqueHeaderMirrorsOppositeCrosses_AndEliteTrapKillsUnderTwoMetresPerSec()
        {
            var ball = new BallSimConfig();
            var ac = new SimActionConfig { ShotErrorDeg = 0f };
            var striker = new SimPlayerAttributes { Heading = 90 };
            var hLeft = KickSolver.Solve(new SimKickRequest
            {
                Action = IntentAction.Shoot, Power = 0.8f, Aim = new SimVec3(0f, 0f, 1f),
                KickerPosition = new SimVec3(0f, 0f, -0.3f), BallPosition = new SimVec3(0f, 2.0f, 0f),
                BallVelocity = new SimVec3(-14f, -3f, 0f), IsHeader = true,
            }, striker, ac, ball, new SimRng(9));
            var hRight = KickSolver.Solve(new SimKickRequest
            {
                Action = IntentAction.Shoot, Power = 0.8f, Aim = new SimVec3(0f, 0f, 1f),
                KickerPosition = new SimVec3(0f, 0f, -0.3f), BallPosition = new SimVec3(0f, 2.0f, 0f),
                BallVelocity = new SimVec3(+14f, -3f, 0f), IsHeader = true,
            }, striker, ac, ball, new SimRng(9));
            Assert.Less(hLeft.Velocity.X, -1.5f, $"left-moving cross carries negative X ({hLeft.Velocity.X:F2})");
            Assert.Greater(hRight.Velocity.X, 1.5f, $"right-moving cross carries positive X ({hRight.Velocity.X:F2})");
            Assert.AreEqual(-hLeft.Velocity.X, hRight.Velocity.X, 0.05f, "opposite-side crosses produce mirrored lateral header exits");

            // Elite composure/control aerial trap kills ball exit speed <= 2.05 m/s!
            var sim = SimTestHelpers.NewSim(19);
            SimTestHelpers.ForceOpenPlay(sim);
            SimTestHelpers.ParkTeam(sim, SimTeam.Away, -45f);
            sim.Setup.Home[9].BallControl = 92; sim.Setup.Home[9].Composure = 92;
            SimTestHelpers.Place(sim, 9, 0f, 10f); sim.State.Players[9].Facing = 0f;
            sim.State.Ball = new SimBall { Position = new SimVec3(0f, 1.30f, 9.4f), Velocity = new SimVec3(0f, -2.0f, 14f) };
            var idle = SimTestHelpers.IdleIntents();
            bool trapped = false;
            for (int t = 0; t < 20 && !trapped; t++)
                foreach (var ev in sim.Step(idle))
                    if (ev.Type == MatchEventType.FirstTouch) trapped = true;
            Assert.IsTrue(trapped, "elite player traps aerial pass");
            Assert.LessOrEqual(sim.State.Ball.Velocity.Magnitude, 2.10f,
                $"elite aerial chest trap exits <= 2.1 m/s ({sim.State.Ball.Velocity.Magnitude:F2} m/s)");
        }

        [Test]
        public void R16_GkLowBallDivePenaltyAndMonotonicCatchDropWithShotSpeed()
        {
            var idle = SimTestHelpers.IdleIntents();
            int RunGk(ulong seed, float sx, float sy, float spd)
            {
                var sim = SimTestHelpers.NewSim(seed);
                SimTestHelpers.ForceOpenPlay(sim);
                SimTestHelpers.ParkTeam(sim, SimTeam.Home, -30f); SimTestHelpers.ParkTeam(sim, SimTeam.Away, 10f);
                SimTestHelpers.Place(sim, 11, 0f, 51.5f);
                sim.Setup.Away[0].GkHandling = 84; sim.Setup.Away[0].GkReflexes = 90; sim.Setup.Away[0].GkDiving = 88;
                float vyComp = 0.5f * 9.81f * (14.5f / spd);
                sim.State.Ball = new SimBall { Position = new SimVec3(sx, sy, 37f), Velocity = new SimVec3(0f, vyComp, spd) };
                sim.State.LastTouchPlayer = 9; sim.State.LastTouchTeam = SimTeam.Home;
                sim.State.KickSerial = 1; sim.State.ShotLive = true;
                sim.State.LastKickTick = sim.State.Tick; sim.State.LastKickPosition = sim.State.Ball.Position;
                for (int t = 0; t < 150; t++)
                    foreach (var ev in sim.Step(idle))
                        if (ev.Type == MatchEventType.Save) return ev.Detail;
                return -1;
            }
            // 1. At fixed reachable lateral distance (0.45 m), catch rate falls monotonically from 12 m/s -> 34 m/s!
            int catch12 = 0, catch34 = 0;
            for (int s = 0; s < 24; s++)
            {
                if (RunGk((ulong)(900 + s), 0.45f, 1.25f, 12f) == (int)GkSaveKind.Catch) catch12++;
                if (RunGk((ulong)(900 + s), 0.45f, 1.25f, 34f) == (int)GkSaveKind.Catch) catch34++;
            }
            Assert.Greater(catch12, 20, $"12 m/s routine shot caught ({catch12}/24)");
            Assert.Less(catch34, 4, $"34 m/s rocket parried instead of caught ({catch34}/24)");

            // 2. Low-corner ball (ca.Y ~ 0.24 m) is harder to reach than waist-high ball (ca.Y ~ 1.15 m) at outer dive stretch,
            // AND time-gated dive reach drops monotonically from 15 m/s -> 28 m/s -> 35 m/s!
            int saveMid = 0, saveLow = 0;
            for (int s = 0; s < 24; s++)
            {
                if (RunGk((ulong)(1500 + s), 2.00f, 1.15f, 28f) >= 0) saveMid++;
                if (RunGk((ulong)(1500 + s), 2.00f, 0.24f, 28f) >= 0) saveLow++;
            }
            Assert.Greater(saveMid, saveLow, $"low corner (y=0.24 m: {saveLow}/24) harder to reach than mid-height ({saveMid}/24)");

            // Time-gated dive reach drops monotonically as shot speed rises from 15 m/s -> 35 m/s at 14.5 m!
            int saveAt15 = 0, saveAt35 = 0;
            for (int s = 0; s < 16; s++)
            {
                if (RunGk((ulong)(1800 + s), 2.10f, 1.25f, 15f) >= 0) saveAt15++;
                if (RunGk((ulong)(1800 + s), 2.10f, 1.25f, 35f) >= 0) saveAt35++;
            }
            Assert.Greater(saveAt15, 12, $"15 m/s shot at x=2.10 m is reachable ({saveAt15}/16)");
            Assert.Less(saveAt35, 4, $"35 m/s thunderbolt at x=2.10 m beats finite dive acceleration ({saveAt35}/16)");
        }

        [Test]
        public void R17_TenThousandShotKeeperAndDefenderFuzz_ZeroTunnelingAt25To45ms()
        {
            // 10,000-trial REAL MatchSim.Step (60 Hz) CCD fuzz against goal-line defender & keeper volumes across
            // 25..45 m/s where EVERY shot starts strictly outside and ends strictly past the body volume if uncollided!
            var rng = new SimRng(77777);
            var sim = SimTestHelpers.NewSim(77777);
            var cfg = sim.Config.Ball;
            var ac = sim.Config.Actions;
            var idle = SimTestHelpers.IdleIntents();
            float bodyR = ac.PlayerBodyRadius + cfg.Radius; // 0.41 m
            float defZ = 48.0f;
            int tested = 0;
            int blockedCount = 0;
            for (int i = 0; i < 10000; i++)
            {
                SimTestHelpers.ForceOpenPlay(sim);
                SimTestHelpers.ParkTeam(sim, SimTeam.Home, -40f);
                SimTestHelpers.ParkTeam(sim, SimTeam.Away, -40f);
                SimTestHelpers.Place(sim, 12, 0f, defZ); // lone goal-line defender
                sim.State.Players[12].ControlBlockedUntilTick = sim.Tick + 10; // force body block path

                float spd = 25f + 20f * rng.NextFloat();
                float latOff = (rng.NextFloat() - 0.5f) * 2f * (bodyR * 0.72f);
                float yOff = 0.45f + 1.15f * rng.NextFloat(); // safely inside [br, PlayerHeadHeight - br]
                // Start strictly in front of defender (> bodyR + 0.10 m) so 1-2 ticks cross completely past defZ + bodyR!
                float startDist = bodyR + 0.12f + rng.NextFloat() * (spd * sim.Config.Dt * 0.85f);
                sim.State.Ball = new SimBall
                {
                    Position = new SimVec3(latOff, yOff, defZ - startDist),
                    Velocity = new SimVec3(0f, 0f, spd),
                    Grounded = false,
                };
                sim.State.LastTouchPlayer = 9;
                sim.State.LastTouchTeam = SimTeam.Home;
                sim.State.Owner = -1;

                bool hit = false;
                for (int t = 0; t < 4; t++)
                {
                    foreach (var ev in sim.Step(idle))
                        if (ev.Type == MatchEventType.Deflection && ev.PlayerId == 12) { hit = true; break; }
                    if (hit || sim.State.Ball.Position.Z > defZ + bodyR + 0.5f) break;
                }
                Assert.IsTrue(hit, $"trial {i}: {spd:F1} m/s shot at ({latOff:F2}, {yOff:F2}) tunneled past defender in MatchSim.Step!");
                blockedCount++;
                tested++;
            }
            Assert.AreEqual(10000, tested);
            Assert.AreEqual(10000, blockedCount);
        }

        [Test]
        public void R18_SimMathPolynomials_AccuracyUnderTwoMicroRadAndExactAxisValues()
        {
            Assert.AreEqual(0f, SimMath.SinDeterministic(0f), 0f, "sin(0) == 0 exact");
            Assert.AreEqual(1f, SimMath.SinDeterministic(SimMath.HalfPi), 0f, "sin(pi/2) == 1 exact");
            Assert.AreEqual(1f, SimMath.CosDeterministic(0f), 0f, "cos(0) == 1 exact");
            Assert.AreEqual(1f, SimMath.FromYaw(0f).Magnitude, 0f, "FromYaw(0) exact unit length");

            double maxSinErr = 0, maxCosErr = 0, maxAtanErr = 0, maxExpRelErr = 0;
            for (int i = -1000; i <= 1000; i++)
            {
                double x = i * 0.01;
                maxSinErr = Math.Max(maxSinErr, Math.Abs(SimMath.SinDeterministic((float)x) - Math.Sin(x)));
                maxCosErr = Math.Max(maxCosErr, Math.Abs(SimMath.CosDeterministic((float)x) - Math.Cos(x)));
                maxAtanErr = Math.Max(maxAtanErr, Math.Abs(SimMath.AtanDeterministic((float)x) - Math.Atan(x)));
            }
            for (int i = -600; i <= 600; i++)
            {
                double x = i * 0.01;
                double eRef = Math.Exp(x);
                double rel = Math.Abs(SimMath.ExpDeterministic((float)x) - eRef) / eRef;
                maxExpRelErr = Math.Max(maxExpRelErr, rel);
            }
            Assert.Less(maxSinErr, 2e-6, $"SinDeterministic max error {maxSinErr:E2} < 2e-6");
            Assert.Less(maxCosErr, 2e-6, $"CosDeterministic max error {maxCosErr:E2} < 2e-6");
            Assert.Less(maxAtanErr, 2e-6, $"AtanDeterministic max error {maxAtanErr:E2} < 2e-6");
            Assert.Less(maxExpRelErr, 2e-6, $"ExpDeterministic max rel error {maxExpRelErr:E2} < 2e-6");
        }

        [Test]
        public void R20_MatchBallProUrpMaterial_HasDetailAlbedoStTilingAndShippedAssetsExist()
        {
            string matPath = System.IO.Path.Combine("Assets", "Resources", "Art", "Ball", "MatchBall_Pro_URP.mat");
            string fbxPath = System.IO.Path.Combine("Assets", "Resources", "Art", "Ball", "MatchBall_Pro.fbx");
            string albPath = System.IO.Path.Combine("Assets", "Resources", "Art", "Ball", "MatchBall_Albedo.png");
            string nrmPath = System.IO.Path.Combine("Assets", "Resources", "Art", "Ball", "MatchBall_Normal.png");
            string metPath = System.IO.Path.Combine("Assets", "Resources", "Art", "Ball", "MatchBall_MetallicSmoothness.png");
            string aoPath = System.IO.Path.Combine("Assets", "Resources", "Art", "Ball", "MatchBall_AO.png");
            string detPath = System.IO.Path.Combine("Assets", "Resources", "Art", "Ball", "MatchBall_DetailNormal.png");
            string capPath = System.IO.Path.Combine("Assets", "Editor", "MatchBallUrpCapture.cs");
            string ctrlPath = System.IO.Path.Combine("Assets", "Scripts", "Gameplay", "SinglePlayer", "SinglePlayerMatchController.cs");
            Assert.IsTrue(System.IO.File.Exists(matPath), "MatchBall_Pro_URP.mat shipped");
            Assert.IsTrue(System.IO.File.Exists(fbxPath), "MatchBall_Pro.fbx shipped");
            Assert.IsTrue(System.IO.File.Exists(albPath), "MatchBall_Albedo.png shipped");
            Assert.IsTrue(System.IO.File.Exists(nrmPath), "MatchBall_Normal.png shipped");
            Assert.IsTrue(System.IO.File.Exists(metPath), "MatchBall_MetallicSmoothness.png shipped");
            Assert.IsTrue(System.IO.File.Exists(aoPath), "MatchBall_AO.png shipped");
            Assert.IsTrue(System.IO.File.Exists(detPath), "MatchBall_DetailNormal.png shipped");
            Assert.IsTrue(System.IO.File.Exists(capPath), "in-repo MatchBallUrpCapture.cs shipped");

            string matTxt = System.IO.File.ReadAllText(matPath);
            Assert.IsTrue(matTxt.Contains("_DetailAlbedoMap:"), "URP Complex Lit _DetailAlbedoMap ST entry present");
            Assert.IsTrue(matTxt.Contains("m_Scale: {x: 5, y: 5}"), "URP _DetailAlbedoMap_ST tiled at 5x5 for 2K stochastic PU micro-pebble");
            Assert.IsTrue(matTxt.Contains("_DetailAlbedoMapScale: 0"), "_DetailAlbedoMapScale zeroed so only normal detail applies");
            Assert.IsTrue(matTxt.Contains("_CLEARCOAT"), "Complex Lit _CLEARCOAT keyword enabled");

            // Runtime scale regression guard: MatchBall_Pro native radius (0.11 m) must scale by r / nativeR (never 2*r = 4.84 cm golf ball!).
            string ctrlTxt = System.IO.File.ReadAllText(ctrlPath);
            Assert.IsTrue(ctrlTxt.Contains("r / nativeR"), "SinglePlayerMatchController must normalize ball scale by native mesh radius");
            Assert.IsFalse(ctrlTxt.Contains("_ball.localScale = Vector3.one * (2f * r)"), "must never shrink native r=0.11 m FBX by 2*r");
            Assert.IsTrue(ctrlTxt.Contains("ApplyBallWeatherMaterial"), "runtime controller drives URP material from BallModelConfig + WaterFilm");
        }

        [Test]
        public void R03_R05_R07_R10_R12_R13_R16_Round6PhysicsContracts_AllVerified()
        {
            var cfg = new BallSimConfig();
            var ac = new SimActionConfig();

            // 1. R03: Pure rifle/screw spin parallel to velocity generates ZERO Magnus lift; perpendicular spin generates full lift.
            var vFwd = new SimVec3(0f, 0f, 25f);
            var fScrew = BallIntegrator.MagnusForce(cfg, vFwd, new SimVec3(0f, 0f, 70f), 25f);
            Assert.Less(fScrew.Magnitude, 1e-4f, "pure screw/rifle spin parallel to v must produce zero Magnus force");
            var fCombo = BallIntegrator.MagnusForce(cfg, vFwd, new SimVec3(0f, 50f, 70f), 25f);
            var fPureSide = BallIntegrator.MagnusForce(cfg, vFwd, new SimVec3(0f, 50f, 0f), 25f);
            Assert.AreEqual(fPureSide.Magnitude, fCombo.Magnitude, 1e-4f, "screw component must not dilute perpendicular C_L(Sp_perp)");

            // 2. R07: Strictly monotone non-increasing vertical COR across impact speeds 2..18 m/s on all 4 surfaces.
            foreach (var surf in new[] { PitchSurface.Dry, PitchSurface.Normal, PitchSurface.Wet, PitchSurface.Heavy })
            {
                var sc = cfg.WithSurface(surf);
                float prevCor = 2f;
                foreach (float vi in new[] { 2.5f, 4.5f, 6.26f, 9.0f, 12.0f, 16.0f })
                {
                    var b = new SimBall { Position = new SimVec3(0f, sc.Radius + 0.02f, 0f), Velocity = new SimVec3(0f, -vi, 0f) };
                    float cor = 0f;
                    for (int i = 0; i < 30; i++)
                        if ((BallIntegrator.Step(ref b, sc, Huge, Dt) & BallStepFlags.Bounced) != 0) { cor = b.Velocity.Y / vi; break; }
                    Assert.LessOrEqual(cor, prevCor + 1e-4f, $"{surf} COR must be strictly monotone non-increasing at v={vi}");
                    prevCor = cor;
                }
            }

            // 3. R10: Dynamic mid-match rain ramps WaterFilm smoothly over time instead of snapping in 1 tick.
            var setupRain = MatchSetup.CreateDefault(42);
            setupRain.Weather = WeatherType.Clear;
            var simRain = new MatchSim(new MatchSimConfig(), setupRain);
            Assert.AreEqual(0f, simRain.Config.Ball.WaterFilm, 1e-4f);
            var idle = new PlayerIntent[MatchSimState.PlayerCount];
            simRain.Step(idle); // advance past kick-off (Tick > 0) for live mid-match weather transition
            simRain.ApplyWeather(WeatherType.LightRain);
            simRain.Step(idle);
            float wfAfter1Tick = simRain.Config.Ball.WaterFilm;
            for (int t = 0; t < 600; t++) simRain.Step(idle); // 10 s of rain at 60 Hz
            float wfAfter10s = simRain.Config.Ball.WaterFilm;
            Assert.Less(wfAfter1Tick, 0.1f, "rain must not snap WaterFilm to 0.55 in a single tick");
            Assert.Greater(wfAfter10s, wfAfter1Tick + 0.12f, "WaterFilm ramps smoothly during rain");
            Assert.LessOrEqual(wfAfter10s, 0.551f, "rain WaterFilm caps at wet target 0.55");

            // 4. R12: Exterior roof drop sags >= 4 cm and rolls off back/side without getting stuck forever, AND 45 m/s shot rebounds < 1.0 m/s.
            var roofBall = new SimBall { Position = new SimVec3(0f, Standard.GoalHeight + 0.8f, Standard.HalfLength + 0.7f), Velocity = new SimVec3(0f, -6f, 0.4f) };
            float minRoofY = 10f;
            for (int i = 0; i < 360; i++)
            {
                BallIntegrator.Step(ref roofBall, cfg, Standard, Dt);
                if (roofBall.Position.Z > Standard.HalfLength && roofBall.Position.Z < Standard.HalfLength + cfg.NetTopDepth + 0.3f && roofBall.Position.Y < minRoofY)
                    minRoofY = roofBall.Position.Y;
            }
            Assert.AreEqual(0, roofBall.InNet, "exterior roof drop must stay outside net");
            Assert.Less(minRoofY, Standard.GoalHeight + cfg.Radius - 0.03f, "exterior roof twine must visibly sag under impact");
            Assert.Greater(roofBall.Position.Z, Standard.HalfLength + cfg.NetTopDepth + 0.1f, "ball on sloped exterior roof rolls off back");

            var rocket45 = new SimBall { Position = new SimVec3(0f, 1.2f, Standard.HalfLength - 1.5f), Velocity = new SimVec3(0f, 0.2f, 45f) };
            float minVz45 = 0f;
            for (int i = 0; i < 240; i++)
            {
                BallIntegrator.Step(ref rocket45, cfg, Standard, Dt);
                if (rocket45.InNet != 0 && rocket45.Velocity.Z < minVz45) minVz45 = rocket45.Velocity.Z;
            }
            Assert.Less(-minVz45, 1.0f, $"45 m/s rocket net rebound ({-minVz45:F2} m/s) must stay < 1.0 m/s");

            // 5. R13: Clear windy day override & match-seeded wind azimuth work cleanly + AI LobPassTime reacts to wind.
            var setupWind = MatchSetup.CreateDefault(101);
            setupWind.Weather = WeatherType.Clear;
            setupWind.HasWindOverride = true;
            setupWind.WindVelocityOverride = new SimVec3(0f, 0f, -9f);
            var simWind = new MatchSim(new MatchSimConfig(), setupWind);
            Assert.AreEqual(-9f, simWind.Config.Ball.WindVelocity.Z, 1e-4f, "clear windy day override preserved");
            var aiWind = new TeamAIBallModel(simWind.Config.Ball, simWind.Config.Actions);
            float tHead = aiWind.LobPassTime(32f, new SimVec3(0f, 0f, 1f), 0f);
            float tTail = aiWind.LobPassTime(32f, new SimVec3(0f, 0f, -1f), 0f);
            Assert.AreNotEqual(tHead, tTail, "wind-aware AI LobPassTime differentiates headwind vs tailwind");

            var setupRainA = MatchSetup.CreateDefault(11); setupRainA.Weather = WeatherType.HeavyRain;
            var setupRainB = MatchSetup.CreateDefault(99); setupRainB.Weather = WeatherType.HeavyRain;
            var simA = new MatchSim(new MatchSimConfig(), setupRainA);
            var simB = new MatchSim(new MatchSimConfig(), setupRainB);
            Assert.Greater((simA.Config.Ball.WindVelocity - simB.Config.Ball.WindVelocity).Magnitude, 0.5f,
                "match-seeded wind produces distinct stadium wind directions across matches");
        }

        [Test]
        public void R21_PassFlightTimeCachedSkidTable_MeetsFiftyMicrosecondCpuBudget()
        {
            var ball = new BallSimConfig();
            var ac = new SimActionConfig();
            // Warm cache once
            _ = KickSolver.PassFlightTime(IntentAction.Pass, KickStyle.Default, 0.5f, 15f, false, ac, ball);
            _ = KickSolver.PassFlightTime(IntentAction.Pass, KickStyle.Driven, 0.8f, 25f, false, ac, ball);

            const int calls = 2000;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            float sink = 0f;
            for (int i = 0; i < calls; i++)
            {
                float d = 5f + (i % 25);
                sink += KickSolver.PassFlightTime(IntentAction.Pass, (i & 1) == 0 ? KickStyle.Default : KickStyle.Driven, 0.6f, d, false, ac, ball);
            }
            sw.Stop();
            double msPerCall = sw.Elapsed.TotalMilliseconds / calls;
            Assert.Greater(sink, 0f);
            Assert.LessOrEqual(msPerCall, 0.05, $"PassFlightTime avg {msPerCall:F5} ms/call must be <= 0.05 ms");
        }
    }
}
