// SPDX-License-Identifier: AGPL-3.0-or-later
using NUnit.Framework;
using OpenFifa.Gameplay;
using UnityEditor;
using UnityEngine;

namespace OpenFifa.Tests.Editor.Stadium
{
    /// <summary>
    /// Contract between the Blender hero props in Resources/Art/Stadium and the placement code in
    /// <see cref="HyperrealAssetBinder"/>: the tests read the imported meshes, so a re-export that flips an axis or
    /// changes a depth fails here instead of standing the dugout in the stand.
    /// </summary>
    [Category("FID_STADIUM")]
    public class HyperrealAssetBinderTests
    {
        private const string DugoutPath = "Assets/Resources/" + HyperrealAssetBinder.DugoutResource + ".fbx";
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
        public void Dugout_ImportedModel_IsOneRendererInsideTheOccluderBox()
        {
            var b = ModelBounds(DugoutPath);
            var spec = new OpenFifa.Core.StadiumLayoutSpec();
            Assert.That(b.min.y, Is.InRange(-0.05f, 0.05f), $"Dugout_Pro should stand on the ground, bounds {b}.");
            Assert.That(b.max.y, Is.LessThanOrEqualTo(spec.DugoutHeight + 0.15f),
                "Dugout_Pro is taller than the NearSideOcclusion box, so its roof would show when the box is judged out of shot.");
            Assert.That(b.size.x, Is.LessThanOrEqualTo(spec.DugoutWidth), $"Dugout_Pro is wider than its slot, bounds {b}.");
            var renderers = AssetDatabase.LoadAssetAtPath<GameObject>(DugoutPath).GetComponentsInChildren<Renderer>(true);
            Assert.That(renderers.Length, Is.EqualTo(1), "ProceduralStadium registers one renderer per near-side occluder.");
        }

        [Test]
        public void TurfBladeNormal_Imported_IsNormalMapWithRepeatWrap()
        {
            var importer = AssetImporter.GetAtPath(TurfNormalPath) as TextureImporter;
            if (importer == null) Assert.Inconclusive($"{TurfNormalPath} is not in the project.");
            Assert.That(importer.textureType, Is.EqualTo(TextureImporterType.NormalMap));
            Assert.That(importer.wrapMode, Is.EqualTo(TextureWrapMode.Repeat));
            Assert.That(importer.filterMode, Is.EqualTo(FilterMode.Trilinear), "Bilinear shows the mip steps as bands on the pitch.");
            Assert.That(importer.maxTextureSize, Is.LessThanOrEqualTo(OpenFifa.Core.RenderQualityTiers.BladeNormalSize),
                "Turf_Blades_Normal is bigger than the size RenderQualityTiers.BladeNormalBytes counts.");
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
