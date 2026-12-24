using NUnit.Framework;
using OpenFifa.Gameplay;
using UnityEngine;

namespace OpenFifa.Tests.Editor.Stadium
{
    /// <summary>
    /// Orientation contract for the Blender hero props: GoalFrame_Pro.fbx and Dugout_Pro.fbx put their depth
    /// (Blender +Y) on Unity local -Z, so the binder must turn them so that depth points away from the pitch.
    /// </summary>
    [Category("Stadium")]
    public class HyperrealAssetBinderTests
    {
        [TestCase(1)]
        [TestCase(-1)]
        public void GoalFrameRotation_FrameDepth_PointsAwayFromPitchCentre(int side)
        {
            Vector3 depth = HyperrealAssetBinder.GoalFrameRotation(side) * Vector3.back;
            Assert.That(depth.z * side, Is.GreaterThan(0.99f),
                $"Goal frame depth for side {side} points along {depth}: the stanchions would stand on the pitch.");
        }

        [Test]
        public void DugoutBackDepth_MatchesExportedMeshExtent()
        {
            // Dugout_Pro.fbx spans local z = -1.5 (back wall) .. +0.5 (canopy lip).
            Assert.That(HyperrealAssetBinder.DugoutBackDepth, Is.EqualTo(1.5f).Within(0.05f));
        }
    }
}
