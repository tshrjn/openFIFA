using System;
using NUnit.Framework;
using OpenFifa.Core;

namespace OpenFifa.Tests.Editor.Presentation
{
    /// <summary>
    /// Engine-free verification of the EA FC 26 Tele Broadcast camera rig constants, player pixel scale (~11.1%
    /// frame height at mid-pitch), stadium stand clearance, full-pitch viewport framing and far-touchline visibility.
    /// </summary>
    [TestFixture]
    [Category("FID_PRESENTATION")]
    public class EaFc26CameraScaleTests
    {
        private const float HalfWidth = 34f, HalfLength = 52.5f, Aspect = 16f / 9f;
        private const float H = BroadcastRig.EaTeleHeight;
        private const float Near = BroadcastRig.EaTeleNearSetback;
        private const float Far = BroadcastRig.EaTeleFarSetback;
        private const float Fov = BroadcastRig.EaTeleFov;
        private const float MinPitch = BroadcastRig.EaTeleMinPitchDegrees;
        private const float MaxPitch = BroadcastRig.EaTeleMaxPitchDegrees;
        private const float MaxYaw = BroadcastRig.EaTeleMaxYawDegrees;
        private const float FromTop = BroadcastRig.EaTeleBallScreenFromTop;

        private static BroadcastView EaTeleViewFor(float fx, float fz)
        {
            BroadcastRig.Pose(fx, fz, HalfWidth, HalfLength, H, Near, Far, Fov, FromTop, MaxYaw, MinPitch, MaxPitch,
                out float cx, out float cy, out float cz, out float yaw, out float pitch);
            return new BroadcastView(cx, cy, cz, yaw, pitch, Fov, Aspect);
        }

        private static float[] Xs()
        {
            var xs = new float[37];
            for (int i = 0; i < xs.Length; i++) xs[i] = -36f + 2f * i;
            return xs;
        }

        private static float[] Zs()
        {
            var zs = new float[23];
            for (int i = 0; i < zs.Length; i++) zs[i] = -55f + 5f * i;
            return zs;
        }

        [Test]
        public void EaTeleConstants_MatchEaFc26TeleBroadcastSpec_AndPreserveLegacyDefaults()
        {
            Assert.AreEqual(18.0f, BroadcastRig.EaTeleHeight, 1e-4f);
            Assert.AreEqual(23.0f, BroadcastRig.EaTeleNearSetback, 1e-4f);
            Assert.AreEqual(10.0f, BroadcastRig.EaTeleFarSetback, 1e-4f);
            Assert.AreEqual(17.5f, BroadcastRig.EaTeleFov, 1e-4f);
            Assert.AreEqual(16.0f, BroadcastRig.EaTeleMinPitchDegrees, 1e-4f);
            Assert.AreEqual(32.5f, BroadcastRig.EaTeleMaxPitchDegrees, 1e-4f);
            Assert.AreEqual(27.0f, BroadcastRig.EaTeleMaxYawDegrees, 1e-4f);
            Assert.AreEqual(0.56f, BroadcastRig.EaTeleBallScreenFromTop, 1e-4f);

            // Legacy defaults remain untouched for BroadcastCameraRigTests.
            Assert.AreEqual(22f, BroadcastRig.MinPitchDegrees, 1e-4f);
            Assert.AreEqual(30f, BroadcastRig.MaxPitchDegrees, 1e-4f);
            Assert.AreEqual(25f, BroadcastRig.DefaultHeight, 1e-4f);
            Assert.AreEqual(33f, BroadcastRig.DefaultNearSetback, 1e-4f);
            Assert.AreEqual(16f, BroadcastRig.DefaultFarSetback, 1e-4f);
            Assert.AreEqual(27f, BroadcastRig.DefaultFov, 1e-4f);
        }

        [Test]
        public void EaTele_MidPitchPlayerHeight_MatchesEaFc26ScaleAt720p()
        {
            foreach (float x in new[] { -10f, -5f, 0f, 5f, 10f })
            {
                float camX = HalfWidth + BroadcastRig.Setback(x, HalfWidth, Near, Far);
                float d = (float)Math.Sqrt((camX - x) * (camX - x) + H * H);
                float px720 = BroadcastFraming.Pixels(1.83f, d, Fov, 720f);
                Assert.That(px720, Is.InRange(68f, 95f), $"1.83m player at x = {x}");
            }

            float centerCamX = HalfWidth + BroadcastRig.Setback(0f, HalfWidth, Near, Far);
            float centerDist = (float)Math.Sqrt(centerCamX * centerCamX + H * H);
            float centerPx720 = BroadcastFraming.Pixels(1.83f, centerDist, Fov, 720f);
            Assert.That(centerPx720, Is.GreaterThanOrEqualTo(77f), "center-spot player height ~79.8px (~11.1% of 720p)");

            // Legacy reference comparison: ~43px at mid-pitch vs ~80px in EA Tele.
            float legacyCamX = HalfWidth + BroadcastRig.Setback(0f, HalfWidth, BroadcastRig.DefaultNearSetback, BroadcastRig.DefaultFarSetback);
            float legacyDist = (float)Math.Sqrt(legacyCamX * legacyCamX + BroadcastRig.DefaultHeight * BroadcastRig.DefaultHeight);
            float legacyPx720 = BroadcastFraming.Pixels(1.83f, legacyDist, BroadcastRig.DefaultFov, 720f);
            Assert.Greater(centerPx720, legacyPx720 * 1.75f);
        }

        [Test]
        public void EaTele_OverWholeDollyRangeAndPitchSweep_ClearsMainStandAndSeesNearTouchline()
        {
            var layout = StadiumLayout.Create(PitchSpec.Standard);
            var stand = layout.MainStand;
            var solids = layout.SightlineSolids(StandSide.Near);

            foreach (float x in Xs())
            foreach (float z in Zs())
            {
                float fx = Math.Max(-HalfWidth, Math.Min(HalfWidth, x));
                BroadcastRig.Pose(fx, z, HalfWidth, HalfLength, H, Near, Far, Fov, FromTop, MaxYaw, MinPitch, MaxPitch,
                    out float cx, out float cy, out _, out _, out float pitch);
                float d = cx - HalfWidth;
                Assert.AreEqual(H, cy, 1e-5f, "EaTele height must stay constant");
                Assert.That(pitch, Is.InRange(MinPitch - 1e-4f, MaxPitch + 1e-4f), $"EaTele pitch at ({x}, {z})");
                Assert.IsFalse(stand.Contains(d, cy, true), $"camera inside main stand at ({x}, {z}), depth {d}");
                Assert.That(cy, Is.LessThanOrEqualTo(stand.RoofUndersideAt(d) - 1.0f), $"roof clearance at depth {d}");
                Assert.IsTrue(StadiumLayout.SegmentClear(solids, d, cy, 0f, 0f), $"near touchline occluded at depth {d}");
                Assert.IsTrue(StadiumLayout.SegmentClear(solids, d, cy, 0f, 1.8f), $"touchline player head occluded at depth {d}");
            }
        }

        [Test]
        public void EaTele_BallAnywhereOnPitch_ProjectsCleanlyInsideViewport()
        {
            for (float x = -HalfWidth; x <= HalfWidth + 1e-3f; x += 2f)
            for (float z = -HalfLength; z <= HalfLength + 1e-3f; z += 3.5f)
            {
                var view = EaTeleViewFor(x, z);
                Assert.IsTrue(view.Project(x, 0.11f, z, out float u, out float v), $"ball at ({x}, {z}) behind camera");
                Assert.That(u, Is.InRange(0.05f, 0.95f), $"on-pitch ball u at ({x}, {z})");
                Assert.That(v, Is.InRange(0.15f, 0.88f), $"on-pitch ball v at ({x}, {z})");
            }

            foreach (float x in Xs())
            foreach (float z in Zs())
            {
                float fx = Math.Max(-HalfWidth, Math.Min(HalfWidth, x));
                var view = EaTeleViewFor(fx, z);
                Assert.IsTrue(view.Project(x, 0.11f, z, out float u, out float v), $"ball at ({x}, {z}) behind camera");
                Assert.That(u, Is.InRange(0.05f, 0.95f), $"extended sweep ball u at ({x}, {z})");
                Assert.That(v, Is.InRange(0.15f, 0.97f), $"extended sweep ball v at ({x}, {z})");
            }
        }

        [Test]
        public void EaTele_MidPitchAndFarTouchline_ShowFarLedBoardsAndCrowdInTopHalf()
        {
            var midView = EaTeleViewFor(0f, 0f);
            Assert.IsTrue(midView.Project(-HalfWidth, 0f, 0f, out _, out float midFarV));
            Assert.That(midFarV, Is.InRange(0.05f, 0.25f), "far touchline from mid-pitch leaves top 5-25% for far LED boards and crowd");

            foreach (float z in Zs())
            {
                var farView = EaTeleViewFor(-HalfWidth, z);
                Assert.IsTrue(farView.Project(-HalfWidth, 0f, z, out _, out float farLineV));
                Assert.That(farLineV, Is.InRange(0.05f, 0.35f), $"far touchline v at z = {z}");
                Assert.IsTrue(farView.Project(-HalfWidth - 1f, 1.9f, z, out _, out float headV));
                Assert.That(headV, Is.GreaterThan(0.10f), $"far touchline player head v at z = {z}");
            }
        }

        [Test]
        public void PitchDegreesAndPoseOverloads_ForwardLegacyClampAndRespectExplicitBounds()
        {
            float legacyPitch = BroadcastRig.PitchDegrees(H, 45f, Fov, FromTop);
            float explicitLegacyPitch = BroadcastRig.PitchDegrees(H, 45f, Fov, FromTop,
                BroadcastRig.MinPitchDegrees, BroadcastRig.MaxPitchDegrees);
            Assert.AreEqual(legacyPitch, explicitLegacyPitch, 1e-5f);

            // At far touchline, raw pitch (~11.9 deg) clamps to MinPitchDegrees (22) on legacy vs EaTeleMinPitchDegrees (16).
            BroadcastRig.Pose(-HalfWidth, 0f, HalfWidth, HalfLength, H, Near, Far, Fov, FromTop, MaxYaw,
                out float lcx, out float lcy, out float lcz, out float lyaw, out float lpitch);
            BroadcastRig.Pose(-HalfWidth, 0f, HalfWidth, HalfLength, H, Near, Far, Fov, FromTop, MaxYaw,
                BroadcastRig.MinPitchDegrees, BroadcastRig.MaxPitchDegrees,
                out float ecx, out float ecy, out float ecz, out float eyaw, out float epitch);
            Assert.AreEqual(lcx, ecx, 1e-5f);
            Assert.AreEqual(lcy, ecy, 1e-5f);
            Assert.AreEqual(lcz, ecz, 1e-5f);
            Assert.AreEqual(lyaw, eyaw, 1e-5f);
            Assert.AreEqual(lpitch, epitch, 1e-5f);
            Assert.AreEqual(BroadcastRig.MinPitchDegrees, lpitch, 1e-4f);

            BroadcastRig.Pose(-HalfWidth, 0f, HalfWidth, HalfLength, H, Near, Far, Fov, FromTop, MaxYaw, MinPitch, MaxPitch,
                out _, out _, out _, out _, out float eaFarPitch);
            Assert.AreEqual(MinPitch, eaFarPitch, 1e-4f);

            BroadcastRig.Pose(HalfWidth, 0f, HalfWidth, HalfLength, H, Near, Far, Fov, FromTop, MaxYaw, MinPitch, MaxPitch,
                out _, out _, out _, out _, out float eaNearPitch);
            Assert.AreEqual(MaxPitch, eaNearPitch, 1e-4f);
        }
    }
}
