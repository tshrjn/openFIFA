using NUnit.Framework;
using OpenFifa.Gameplay;
using UnityEditor;
using UnityEngine;

namespace OpenFifa.Tests.Editor.Stadium
{
    /// <summary>
    /// Contract between the Blender hero props in Resources/Art/Stadium and the placement code in
    /// <see cref="HyperrealAssetBinder"/>: the tests read the imported meshes, so a re-export that flips an axis or
    /// changes a depth fails here instead of standing the dugout in the stand or the camera backwards.
    /// </summary>
    [Category("FID_STADIUM")]
    public class HyperrealAssetBinderTests
    {
        private const string DugoutPath = "Assets/Resources/" + HyperrealAssetBinder.DugoutResource + ".fbx";
        private const string CameraPath = "Assets/Resources/" + HyperrealAssetBinder.BroadcastCameraResource + ".fbx";
        private const string TurfNormalPath = "Assets/Resources/" + HyperrealAssetBinder.TurfBladeNormalResource + ".png";

        private static Bounds ModelBounds(string path)
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (model == null) Assert.Inconclusive($"{path} is not in the project.");
            return HyperrealAssetBinder.LocalBounds(model);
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
            Assert.That(importer.maxTextureSize, Is.LessThanOrEqualTo(1024),
                "Turf_Blades_Normal above 1024 exceeds the detail-normal bytes RenderQualityTiers.TurfBytes counts.");
        }

        [Test]
        public void PitchsideCameraSetback_Default_StandsBehindBoardsBeforeEndStand()
        {
            var spec = new OpenFifa.Core.StadiumLayoutSpec();
            var pitch = OpenFifa.Core.PitchSpec.Standard;
            var b = ModelBounds(CameraPath);
            // Same placement as ProceduralStadium.BuildPitchsideBroadcastCameras, in (lateral, depth behind goal line)
            // coordinates; the prop is yawed towards the aim point, so test its rotated footprint (both mirrorings).
            float s = spec.PitchsideCameraSetback;
            float lateral = (pitch.HalfWidth + spec.SideSetback) * spec.PitchsideCameraLateralFraction;
            var fwd = new Vector2(-lateral, -(s + spec.PitchsideCameraAimDistance)).normalized;
            foreach (float mirror in new[] { 1f, -1f })
            {
                var right = new Vector2(fwd.y, -fwd.x) * mirror;
                float near = float.MaxValue, far = float.MinValue;
                foreach (float x in new[] { b.min.x, b.max.x })
                foreach (float z in new[] { b.min.z, b.max.z })
                {
                    float d = s + x * right.y + z * fwd.y;
                    near = Mathf.Min(near, d);
                    far = Mathf.Max(far, d);
                }
                // The prop has no collider: the boards must stop the ball before it could reach the tripod.
                Assert.That(near, Is.GreaterThan(spec.BoardSetback + spec.BoardThickness),
                    $"Camera prop reaches {near:F2} m behind the line, in front of the boards (bounds {b}).");
                Assert.That(far, Is.LessThan(spec.EndSetback), $"Camera prop reaches {far:F2} m, into the end stand (bounds {b}).");
            }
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
