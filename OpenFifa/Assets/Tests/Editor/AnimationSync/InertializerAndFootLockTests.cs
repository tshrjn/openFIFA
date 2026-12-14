using NUnit.Framework;
using OpenFifa.Core;

namespace OpenFifa.Tests.Editor
{
    [TestFixture]
    [Category("FID_ANIM")]
    public class InertializerAndFootLockTests
    {
        [Test]
        public void ScalarInertializer_TransitionIsContinuousAndFrameRateInvariant()
        {
            var a60 = new ScalarInertializer(0.12f);
            var a120 = new ScalarInertializer(0.12f);
            a60.Transition(0f, 2f, 10f, 0f);
            a120.Transition(0f, 2f, 10f, 0f);

            // At dt=0, value starts exactly at previous value (0) with zero pop.
            Assert.AreEqual(0f, a60.Step(10f, 0f), 1e-5f);

            float v60 = 0f, v120 = 0f;
            for (int i = 0; i < 60; i++)
            {
                v60 = a60.Step(10f, 1f / 60f);
                v120 = a120.Step(10f, 1f / 120f);
                v120 = a120.Step(10f, 1f / 120f);
                Assert.AreEqual(v60, v120, 1e-3f, $"step {i}");
            }
            Assert.AreEqual(10f, v60, 1e-2f);
            Assert.IsTrue(a60.IsSettled(0.05f, 0.2f));
        }

        [Test]
        public void ScalarInertializer_MidBlendReTransition_HasNoPop()
        {
            var s = new ScalarInertializer(0.15f);
            s.Transition(0f, 0f, 10f);
            float mid = s.Step(10f, 0.06f);
            Assert.That(mid, Is.InRange(1f, 9f));

            // Switch target abruptly from 10 to -5 while mid-transition.
            s.Transition(10f, 0f, -5f);
            float afterZeroDt = s.Step(-5f, 0f);
            Assert.AreEqual(mid, afterZeroDt, 1e-5f, "re-transition preserves current output without pop");

            for (int i = 0; i < 120; i++) mid = s.Step(-5f, 1f / 60f);
            Assert.AreEqual(-5f, mid, 1e-2f);
        }

        [Test]
        public void AngleInertializer_WrapsShortestPathAcross180Boundary()
        {
            var a = new AngleInertializer(0.10f);
            a.Transition(170f, 0f, -170f);
            float start = a.Step(-170f, 0f);
            Assert.AreEqual(170f, start, 1e-4f);

            // Must travel +170 -> +180/-180 -> -170 (never through 0!).
            for (int i = 0; i < 60; i++)
            {
                float cur = a.Step(-170f, 1f / 60f);
                Assert.Greater(System.Math.Abs(cur), 160f, $"crossed through 0 instead of 180 at step {i}: {cur}");
            }
            Assert.AreEqual(-170f, a.Step(-170f, 1f), 0.1f);
        }

        [Test]
        public void Vec3Inertializer_ConvergesSmoothlyInAllAxes()
        {
            var v = new Vec3Inertializer(0.12f);
            var start = new SimVec3(1f, -2f, 3f);
            var target = new SimVec3(4f, 1f, -1f);
            v.Transition(start, SimVec3.Zero, target);
            Assert.AreEqual(start, v.Step(target, 0f));

            SimVec3 cur = start;
            for (int i = 0; i < 120; i++) cur = v.Step(target, 1f / 60f);
            Assert.Less(SimVec3.Distance(cur, target), 0.01f);
            Assert.IsTrue(v.IsSettled(0.02f, 0.2f));
        }

        [Test]
        public void FootLockSolver_WorldPinHoldsPosition_ClampsReach_AndReleasesSmoothly()
        {
            var cfg = FootLockConfig.Default;
            var lockState = new FootLockSolver();
            var root = SimVec3.Zero;
            var animFoot = new SimVec3(0.12f, 0.08f, 0.20f);

            // Plant and blend in: world pin stays at (0.12, 0.08, 0.20) even as animFoot slides forward!
            SimVec3 target = SimVec3.Zero;
            float w = 0f;
            for (int i = 0; i < 6; i++)
                target = lockState.Update(true, animFoot + new SimVec3(0f, 0f, i * 0.05f), root, 0f, 1f / 60f, cfg, out w);

            Assert.IsTrue(lockState.IsPlanted);
            Assert.AreEqual(1f, w, 1e-5f);
            Assert.AreEqual(0.12f, target.X, 1e-4f);
            Assert.AreEqual(0.20f, target.Z, 1e-4f);
            Assert.AreEqual(cfg.AnkleHeight, target.Y, 1e-5f);

            // Root moves 2m away: pinned position clamps within MaxReach (0.65m) of root.
            var farRoot = new SimVec3(0f, 0f, 2.0f);
            target = lockState.Update(true, animFoot, farRoot, 0f, 1f / 60f, cfg, out w);
            Assert.LessOrEqual((target - farRoot).Flat.Magnitude, cfg.MaxReach + 1e-4f);
            Assert.AreEqual(cfg.AnkleHeight, target.Y, 1e-5f);

            // Lift-off: weight releases smoothly over ReleaseSeconds rather than dropping to 0 in 1 tick.
            var nextAnim = farRoot + new SimVec3(0.1f, 0.25f, 0.3f);
            target = lockState.Update(false, nextAnim, farRoot, 0f, 1f / 60f, cfg, out w);
            Assert.IsFalse(lockState.IsPlanted);
            Assert.That(w, Is.InRange(0.5f, 0.99f), "smooth release on first lift-off frame");
            for (int i = 0; i < 10; i++)
                target = lockState.Update(false, nextAnim, farRoot, 0f, 1f / 60f, cfg, out w);
            Assert.AreEqual(0f, w, 1e-5f);
            Assert.AreEqual(nextAnim, target);
        }

        [Test]
        public void BipedFootLock_TracksLeftAndRightIndependently()
        {
            var cfg = FootLockConfig.Default;
            var biped = new BipedFootLock();
            var lTarget = biped.UpdateFoot(ActionSide.Left, true, new SimVec3(-0.15f, 0.08f, 0.1f), SimVec3.Zero, 0f, 0.1f, cfg, out float lw);
            var rTarget = biped.UpdateFoot(ActionSide.Right, false, new SimVec3(0.15f, 0.30f, 0.2f), SimVec3.Zero, 0f, 0.1f, cfg, out float rw);
            Assert.AreEqual(1f, lw, 1e-5f);
            Assert.AreEqual(0f, rw, 1e-5f);
            Assert.AreEqual(-0.15f, lTarget.X, 1e-5f);
            Assert.AreEqual(0.30f, rTarget.Y, 1e-5f);
        }

        [Test]
        public void ExpandedAnimActionKinds_AllHaveValidProfilesStatesAndEffectors()
        {
            AnimActionKind[] newKinds =
            {
                AnimActionKind.SkillMove, AnimActionKind.Stumble, AnimActionKind.ThrowIn,
                AnimActionKind.GkCatch, AnimActionKind.GkDiveHigh, AnimActionKind.GkDiveLow,
                AnimActionKind.Shield, AnimActionKind.Volley, AnimActionKind.PowerShot,
                AnimActionKind.CelebrateSlide, AnimActionKind.CelebrateJump,
            };

            foreach (var k in newKinds)
            {
                Assert.AreNotEqual(AnimStateNames.Locomotion, AnimStateNames.StateFor(k), k.ToString());
                var prof = ActionClipLibrary.Default(k);
                Assert.AreEqual(k, prof.Kind);
                Assert.Greater(prof.ClipLength, 0f, k.ToString());
                Assert.GreaterOrEqual(prof.MaxRate, 1f, k.ToString());
                Assert.LessOrEqual(prof.MinRate, 1f, k.ToString());
                if (prof.ContactTime > 0f)
                {
                    Assert.Less(prof.ContactTime, prof.ClipLength, k.ToString());
                    Assert.LessOrEqual(prof.MinWindup, prof.ContactTime, k.ToString());
                    Assert.AreNotEqual(ContactEffector.None, ContactIkSolver.StrikeEffectorFor(k, ActionSide.Right), k.ToString());
                }
            }
        }
    }
}
