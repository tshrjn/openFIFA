using NUnit.Framework;
using OpenFifa.Core;

namespace OpenFifa.Tests.Editor.Sim
{
    [TestFixture]
    [Category("FID_SIM")]
    public class EaFc27PhysicsAndPlayTests
    {
        private static readonly BallSimConfig Ball = new BallSimConfig();

        private static SimActionConfig NoError()
        {
            var c = new SimActionConfig();
            c.PassErrorDeg = c.ThroughErrorDeg = c.LobErrorDeg = c.CrossErrorDeg = 0f;
            c.ShotErrorDeg = c.FinesseErrorDeg = c.DrivenErrorDeg = 0f;
            return c;
        }

        [Test]
        public void Trivela_ReversesCurlRelativeToFinesse_AndDipsWithTopspin()
        {
            var req = new SimKickRequest
            {
                Action = IntentAction.FinesseShot,
                Power = 0.7f,
                Aim = new SimVec3(0f, 0f, 1f),
                TargetPoint = new SimVec3(0f, 0f, 22f),
                HasTarget = true,
                KickerPosition = new SimVec3(0f, 0f, -0.4f),
                BallPosition = new SimVec3(0f, Ball.Radius, 0f),
            };
            var attr = new SimPlayerAttributes { PreferredFoot = SimFoot.Right, Curve = 85, Finishing = 85 };
            var finesse = KickSolver.Solve(req, attr, NoError(), Ball, new SimRng(4));

            req.Action = IntentAction.Shoot;
            req.Style = KickStyle.Trivela;
            var trivela = KickSolver.Solve(req, attr, NoError(), Ball, new SimRng(4));

            // Right-footed Finesse curls left (Spin.Y < 0); Right-footed Trivela curls right (Spin.Y > 0).
            Assert.Less(finesse.Spin.Y, -10f);
            Assert.Greater(trivela.Spin.Y, 10f);
            // Trivela carries strong topspin dip (Spin.X > Finesse Spin.X)
            Assert.Greater(trivela.Spin.X, finesse.Spin.X + 10f);
            // Pre-aimed to the left (-X) so positive Spin.Y curls back onto target at X ~ 0
            Assert.Less(trivela.Velocity.X, 0f);
            var b = new SimBall { Position = new SimVec3(0f, Ball.Radius, 0f), Velocity = trivela.Velocity, Spin = trivela.Spin };
            for (int i = 0; i < 600 && b.Position.Z < 22f; i++) BallIntegrator.Step(ref b, Ball, SimTestHelpers.HugePitch, SimTestHelpers.BallDt);
            Assert.AreEqual(0f, b.Position.X, 1.2f);
        }

        [Test]
        public void PowerShot_FasterAndFlatterLaserWithLongerWindup()
        {
            var ac = NoError();
            var req = new SimKickRequest
            {
                Action = IntentAction.Shoot,
                Style = KickStyle.Default,
                Power = 0.65f,
                Aim = new SimVec3(0f, 0f, 1f),
                KickerPosition = new SimVec3(0f, 0f, -0.4f),
                BallPosition = new SimVec3(0f, Ball.Radius, 0f),
            };
            var attr = new SimPlayerAttributes { ShotPower = 85 };
            var normal = KickSolver.Solve(req, attr, ac, Ball, new SimRng(2));
            req.Style = KickStyle.PowerShot;
            var power = KickSolver.Solve(req, attr, ac, Ball, new SimRng(2));

            Assert.That(power.Velocity.Magnitude, Is.InRange(22f, 36f));
            Assert.GreaterOrEqual(power.Velocity.Magnitude, normal.Velocity.Magnitude * 1.15f);
            float normalElev = (float)System.Math.Atan2(normal.Velocity.Y, normal.Velocity.Flat.Magnitude);
            float powerElev = (float)System.Math.Atan2(power.Velocity.Y, power.Velocity.Flat.Magnitude);
            Assert.Less(powerElev, normalElev, "PowerShot flies flatter than normal shot at same power");

            // MatchSim wind-up is longer for PowerShot
            var s1 = SimTestHelpers.NewSim(1);
            var s2 = SimTestHelpers.NewSim(1);
            SimTestHelpers.ForceOpenPlay(s1);
            SimTestHelpers.ForceOpenPlay(s2);
            SimTestHelpers.Place(s1, 9, 0f, 0f);
            SimTestHelpers.Place(s2, 9, 0f, 0f);
            SimTestHelpers.SetBall(s1, new SimVec3(0f, 0.11f, 0.4f), SimVec3.Zero);
            SimTestHelpers.SetBall(s2, new SimVec3(0f, 0.11f, 0.4f), SimVec3.Zero);
            s1.State.Owner = s2.State.Owner = 9;
            var i1 = SimTestHelpers.IdleIntents();
            var i2 = SimTestHelpers.IdleIntents();
            i1[9] = PlayerIntent.Kick(IntentAction.Shoot, 0.7f, new SimVec3(0f, 0f, 1f), -1, KickStyle.Default);
            i2[9] = PlayerIntent.Kick(IntentAction.Shoot, 0.7f, new SimVec3(0f, 0f, 1f), -1, KickStyle.PowerShot);
            s1.Step(i1);
            s2.Step(i2);
            Assert.Greater(s2.State.Players[9].ContactTick, s1.State.Players[9].ContactTick + 4);
        }

        [Test]
        public void VolleyDeadZoneFixed_WaistHighBallsConnectAndTransferHorizontalVelocity()
        {
            foreach (float height in new[] { 0.95f, 1.05f, 1.20f, 1.32f })
            {
                var sim = SimTestHelpers.NewSim(15);
                SimTestHelpers.ForceOpenPlay(sim);
                SimTestHelpers.ParkTeam(sim, SimTeam.Home, -45f);
                SimTestHelpers.ParkTeam(sim, SimTeam.Away, 45f);
                SimTestHelpers.Place(sim, 9, 0f, 20f);
                // Place ball so after wind-up it sits right at 'height' (slight upward arc or near apex)
                SimTestHelpers.SetBall(sim, new SimVec3(0f, height, 20.5f), new SimVec3(0f, 1.2f, 0f));
                sim.State.Ball = new SimBall { Position = new SimVec3(0f, height, 20.5f), Velocity = new SimVec3(0f, 1.2f, 0f), Grounded = false };
                var intents = SimTestHelpers.IdleIntents();
                intents[9] = PlayerIntent.Kick(IntentAction.Shoot, 0.7f, new SimVec3(0f, 0f, 1f));
                bool shot = false, whiff = false;
                for (int t = 0; t < 30; t++)
                {
                    foreach (var e in sim.Step(intents))
                    {
                        if (e.Type == MatchEventType.Shot) shot = true;
                        if (e.Type == MatchEventType.Whiff) whiff = true;
                    }
                    intents[9] = PlayerIntent.Idle;
                }
                Assert.IsTrue(shot, $"volley at h={height} must connect");
                Assert.IsFalse(whiff, $"volley at h={height} must not whiff");
            }

            // Incoming horizontal ball velocity transfer (0.25f): compare cross from left (+8 X) vs stationary
            SimVec3 VolleyWithIncoming(SimVec3 incomingVel)
            {
                var cfg = new MatchSimConfig();
                cfg.Actions.ShotErrorDeg = 0f;
                var sim = SimTestHelpers.NewSim(20, cfg);
                SimTestHelpers.ForceOpenPlay(sim);
                SimTestHelpers.ParkTeam(sim, SimTeam.Home, -45f);
                SimTestHelpers.ParkTeam(sim, SimTeam.Away, 45f);
                SimTestHelpers.Place(sim, 9, 0f, 20f);
                sim.State.Ball = new SimBall { Position = new SimVec3(-0.2f, 1.15f, 20.4f), Velocity = incomingVel, Grounded = false };
                var intents = SimTestHelpers.IdleIntents();
                intents[9] = PlayerIntent.Kick(IntentAction.Shoot, 0.6f, new SimVec3(0f, 0f, 1f));
                sim.Step(intents);
                // Put ball right in front of shooter at contact tick with exact incoming velocity
                int ct = sim.State.Players[9].ContactTick;
                intents[9] = PlayerIntent.Idle;
                while (sim.State.Tick + 1 < ct) sim.Step(intents);
                sim.State.Ball = new SimBall
                {
                    Position = new SimVec3(sim.State.Players[9].Position.X, 1.1f, sim.State.Players[9].Position.Z + 0.4f),
                    Velocity = incomingVel,
                    Grounded = false,
                };
                sim.Step(intents);
                return sim.State.Ball.Velocity;
            }

            SimVec3 stationary = VolleyWithIncoming(new SimVec3(0f, 0f, 0f));
            SimVec3 movingSide = VolleyWithIncoming(new SimVec3(8f, 0f, 0f));
            Assert.AreEqual(2.0f, movingSide.X - stationary.X, 0.1f, "25% horizontal ball velocity transfer");
        }

        [Test]
        public void DirectionalFirstTouch_WithStickIntent_CushionsAlongStickDirection()
        {
            SimVec3 FirstTouchVel(SimVec3 moveStick, int ballControl)
            {
                var sim = SimTestHelpers.NewSim(4);
                sim.AttributesOf(9).BallControl = ballControl;
                SimTestHelpers.ForceOpenPlay(sim);
                SimTestHelpers.ParkTeam(sim, SimTeam.Away, -45f);
                SimTestHelpers.Place(sim, 9, 0f, 10f);
                sim.State.Players[9].Facing = 0f; // facing +Z
                SimTestHelpers.SetBall(sim, new SimVec3(0f, 0.11f, 9.2f), new SimVec3(0f, 0f, 6f));
                var intents = SimTestHelpers.IdleIntents();
                intents[9] = PlayerIntent.MoveOnly(moveStick);
                Assert.IsTrue(SimTestHelpers.StepUntil(sim, intents, MatchEventType.FirstTouch, 10, out _));
                return sim.State.Ball.Velocity;
            }

            SimVec3 touchRight = FirstTouchVel(new SimVec3(1f, 0f, 0f), 90);
            Assert.Greater(touchRight.X, 0.5f, $"cushion moves along +X stick ({touchRight})");
            Assert.Greater(touchRight.X, System.Math.Abs(touchRight.Z), "primarily along stick direction");

            SimVec3 touchLeft = FirstTouchVel(new SimVec3(-1f, 0f, 0f), 90);
            Assert.Less(touchLeft.X, -0.5f, $"cushion moves along -X stick ({touchLeft})");
        }

        [Test]
        public void ControlledSprint_TighterTouchCadenceAndCloseLead()
        {
            var sim = SimTestHelpers.NewSim(3);
            SimTestHelpers.ForceOpenPlay(sim);
            SimTestHelpers.ParkTeam(sim, SimTeam.Away, -45f);
            SimTestHelpers.ParkTeam(sim, SimTeam.Home, -30f);
            SimTestHelpers.Place(sim, 9, 0f, 0f);
            sim.State.Owner = 9;
            sim.State.PossessionTeam = SimTeam.Home;
            SimTestHelpers.SetBall(sim, new SimVec3(0f, 0.11f, 0.42f), SimVec3.Zero);

            var intents = SimTestHelpers.IdleIntents();
            intents[9] = new PlayerIntent { Move = new SimVec3(0f, 0f, 1f), ControlledSprint = true, TargetPlayerId = -1 };
            int touches = 0;
            float leadSum = 0f;
            int samples = 0;
            for (int t = 0; t < 240; t++)
            {
                foreach (var e in sim.Step(intents))
                    if (e.Type == MatchEventType.DribbleTouch && e.PlayerId == 9) touches++;
                if (t > 60)
                {
                    leadSum += SimMath.FlatDistance(sim.State.Ball.Position, sim.State.Players[9].Position);
                    samples++;
                }
                Assert.AreEqual(9, sim.State.Owner);
            }

            float meanLead = leadSum / samples;
            Assert.GreaterOrEqual(touches, 12, $"0.24s touch cadence should produce >=12 touches in 4s (got {touches})");
            Assert.Less(meanLead, 0.85f, $"controlled sprint keeps close lead (got {meanLead:F2}m)");
        }

        [Test]
        public void AgileStrafeDribble_KeepsGoalFacingAndCutsLaterally()
        {
            var sim = SimTestHelpers.NewSim(6);
            SimTestHelpers.ForceOpenPlay(sim);
            SimTestHelpers.ParkTeam(sim, SimTeam.Away, -45f);
            SimTestHelpers.ParkTeam(sim, SimTeam.Home, -30f);
            SimTestHelpers.Place(sim, 9, 0f, 0f);
            sim.State.Players[9].Facing = 0f;
            sim.State.Owner = 9;
            sim.State.PossessionTeam = SimTeam.Home;
            SimTestHelpers.SetBall(sim, new SimVec3(0f, 0.11f, 0.4f), SimVec3.Zero);

            var intents = SimTestHelpers.IdleIntents();
            intents[9] = new PlayerIntent { Move = new SimVec3(1f, 0f, 0f), AgileStrafe = true, TargetPlayerId = -1 };
            for (int t = 0; t < 45; t++) sim.Step(intents);

            Assert.AreEqual(9, sim.State.Owner);
            Assert.Greater(sim.State.Players[9].Position.X, 1.5f, "cuts sideways rapidly");
            Assert.Less(System.Math.Abs(sim.State.Players[9].Facing), 0.25f, "body-feint stance stays facing goal (+Z)");
        }

        [Test]
        public void SprintJockey_MovesFasterThanNormalJockeyWhileFacingBall()
        {
            float MaxSpeedFor(bool sprintJockey)
            {
                var sim = SimTestHelpers.NewSim(8);
                SimTestHelpers.ForceOpenPlay(sim);
                SimTestHelpers.ParkTeam(sim, SimTeam.Home, -45f);
                SimTestHelpers.ParkTeam(sim, SimTeam.Away, 45f);
                SimTestHelpers.Place(sim, 15, 0f, 10f);
                SimTestHelpers.SetBall(sim, new SimVec3(0f, 0.11f, 20f), SimVec3.Zero);
                var intents = SimTestHelpers.IdleIntents();
                intents[15] = new PlayerIntent
                {
                    Move = new SimVec3(1f, 0f, 0f),
                    Action = IntentAction.Jockey,
                    SprintJockey = sprintJockey,
                    TargetPlayerId = -1,
                };
                for (int t = 0; t < 90; t++) sim.Step(intents);
                return sim.State.Players[15].Speed;
            }

            float normalJockey = MaxSpeedFor(false);
            float sprintJockey = MaxSpeedFor(true);
            float maxCap = PlayerKinematics.SprintSpeed(new SimPlayerAttributes(), new PlayerKinematicsConfig(), 1f) * 0.78f;
            Assert.AreEqual(3.6f, normalJockey, 0.05f);
            Assert.Greater(sprintJockey, normalJockey + 1.0f);
            Assert.LessOrEqual(sprintJockey, maxCap + 0.05f);
        }
    }
}
