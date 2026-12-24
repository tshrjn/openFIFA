using NUnit.Framework;
using OpenFifa.Gameplay;
using OpenFifa.Gameplay.SinglePlayer;
using UnityEditor;
using UnityEngine;

namespace OpenFifa.Tests.Editor.Stadium
{
    /// <summary>
    /// Contract between the Blender hero props in Resources/Art/Stadium and the placement code in
    /// <see cref="HyperrealAssetBinder"/>: the tests read the imported meshes, so a re-export that flips an axis or
    /// changes a depth fails here instead of standing the goal frame on the pitch or the dugout in the stand.
    /// </summary>
    [Category("FID_STADIUM")]
    public class HyperrealAssetBinderTests
    {
        private const string GoalFramePath = "Assets/Resources/" + HyperrealAssetBinder.GoalFrameResource + ".fbx";
        private const string DugoutPath = "Assets/Resources/" + HyperrealAssetBinder.DugoutResource + ".fbx";
        private const string CameraPath = "Assets/Resources/" + HyperrealAssetBinder.BroadcastCameraResource + ".fbx";
        private const string TurfNormalPath = "Assets/Resources/" + HyperrealAssetBinder.TurfBladeNormalResource + ".png";

        private static Bounds ModelBounds(string path)
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (model == null) Assert.Inconclusive($"{path} is not in the project.");
            return HyperrealAssetBinder.LocalBounds(model);
        }

        [TestCase(1)]
        [TestCase(-1)]
        public void GoalFrameRotation_ImportedFrameDepth_EndsBehindGoalLine(int side)
        {
            var b = ModelBounds(GoalFramePath);
            Assert.That(b.min.z, Is.LessThan(-1.5f), $"GoalFrame_Pro depth should be on local -Z, bounds {b}.");
            Assert.That(b.max.z, Is.LessThan(0.2f), $"GoalFrame_Pro should not reach in front of its goal line, bounds {b}.");

            Vector3 rear = HyperrealAssetBinder.GoalFrameRotation(side) * new Vector3(0f, 0f, b.min.z);
            Assert.That(rear.z * side, Is.GreaterThan(1.5f),
                $"Goal {side:+0;-0}: frame rear point maps to {rear}; it must be behind the goal line (away from centre).");
        }

        [Test]
        public void GoalFrame_ImportedInnerOpening_MatchesModelConstants()
        {
            var b = ModelBounds(GoalFramePath);
            // Posts are ~0.1 m wide tubes outside the inner opening on each side, the crossbar ~0.1 m above it.
            Assert.That(b.size.x, Is.InRange(HyperrealAssetBinder.GoalFrameModelInnerWidth + 0.1f,
                HyperrealAssetBinder.GoalFrameModelInnerWidth + 0.5f), $"GoalFrame_Pro width {b.size.x}");
            Assert.That(b.max.y, Is.InRange(HyperrealAssetBinder.GoalFrameModelInnerHeight + 0.05f,
                HyperrealAssetBinder.GoalFrameModelInnerHeight + 0.2f), $"GoalFrame_Pro height {b.max.y}");
        }

        [Test]
        public void GoalFrameDepthScale_ImportedFrame_PutsRearBarOnNetBottomEdge()
        {
            var b = ModelBounds(GoalFramePath);
            float scale = HyperrealAssetBinder.GoalFrameDepthScale(b, SinglePlayerMatchController.NetBottomDepth);
            Assert.That(-b.min.z * scale, Is.EqualTo(SinglePlayerMatchController.NetBottomDepth).Within(1e-4f));
            Assert.That(scale, Is.InRange(0.7f, 1.3f), $"Depth scale {scale} distorts the frame too much; re-export it.");
        }

        [Test]
        public void GoalFrameDepthScale_DegenerateBounds_ReturnsOne()
        {
            Assert.That(HyperrealAssetBinder.GoalFrameDepthScale(new Bounds(Vector3.zero, Vector3.zero), 2f), Is.EqualTo(1f));
        }

        [Test]
        public void Dugout_ImportedModel_OpensTowardLocalPlusZWithBackWallBehind()
        {
            var b = ModelBounds(DugoutPath);
            Assert.That(b.min.z, Is.InRange(-2.5f, -1.0f), $"Dugout_Pro back wall should be ~1.5 m behind its origin, bounds {b}.");
            Assert.That(b.max.z, Is.InRange(0f, 1.0f), $"Dugout_Pro canopy lip should overhang local +Z, bounds {b}.");
            Assert.That(b.size.z, Is.LessThan(new OpenFifa.Core.StadiumLayoutSpec().DugoutDepth + 0.3f),
                $"Dugout_Pro depth {b.size.z} no longer fits the procedural dugout slot.");
        }

        [Test]
        public void BroadcastCamera_ImportedModel_LensPointsAlongLocalPlusZ()
        {
            var b = ModelBounds(CameraPath);
            // Lens + sun hood reach ~0.86 m forward of the tripod axis; the operator side is behind.
            Assert.That(b.max.z, Is.GreaterThan(0.6f), $"BroadcastCamera_Pro lens should face local +Z, bounds {b}.");
        }

        [Test]
        public void TurfBladeNormal_Imported_IsNormalMapWithRepeatWrap()
        {
            var importer = AssetImporter.GetAtPath(TurfNormalPath) as TextureImporter;
            if (importer == null) Assert.Inconclusive($"{TurfNormalPath} is not in the project.");
            Assert.That(importer.textureType, Is.EqualTo(TextureImporterType.NormalMap));
            Assert.That(importer.wrapMode, Is.EqualTo(TextureWrapMode.Repeat));
        }

        [TestCase(HyperrealAssetBinder.PropLitTemplateResource, "_METALLICSPECGLOSSMAP")]
        [TestCase(HyperrealAssetBinder.PropTransparentTemplateResource, "_SURFACE_TYPE_TRANSPARENT")]
        public void ShaderKeepTemplate_Present_KeepsRuntimeKeyword(string resource, string keyword)
        {
            var template = Resources.Load<Material>(resource);
            Assert.That(template, Is.Not.Null, $"Resources/{resource}.mat keeps the URP/Lit variant for player builds.");
            Assert.That(template.IsKeywordEnabled(keyword), Is.True, $"{resource} must enable {keyword}.");
        }
    }
}
