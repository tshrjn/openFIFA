using NUnit.Framework;
using OpenFifa.Core;
using OpenFifa.Gameplay;
using OpenFifa.Gameplay.SinglePlayer;
using UnityEditor;
using UnityEngine;

namespace OpenFifa.Tests.Editor
{
    /// <summary>The single-player mannequin dressed through MatchKitBinder gets one kit material on every slot.</summary>
    [TestFixture]
    [Category("Kits")]
    public class MannequinKitTests
    {
        private const string ModelPath = "Assets/Animations/Quaternius/UAL2/UAL2_Standard.fbx";
        private const string AthletePath = "Assets/Art/Characters/Athlete/Athlete.fbx";
        private GameObject _model;

        [TearDown]
        public void TearDown()
        {
            if (_model != null) Object.DestroyImmediate(_model);
            SinglePlayerKitDresser.HomeKitSlotOverride = null;
            SinglePlayerKitDresser.AwayKitSlotOverride = null;
            MatchKitBinder.Reset();
        }

        private static RosterClub Club(string id, string primary, string secondary, string away) =>
            new RosterClub(id, id, id.Substring(0, 3).ToUpperInvariant(), primary, secondary, away, "", 0, "4-3-3", 3, new RosterPlayer[0]);

        [Test]
        public void AttachPlayer_Mannequin_SkinnedBodyKitOnEverySlot()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
            if (prefab == null) Assert.Ignore("Mannequin model not in project.");
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("No graphics device (-nographics): shaders are not compiled, so kits fall back to the tint.");
            _model = Object.Instantiate(prefab);

            Assert.IsTrue(MatchKitBinder.SetMatchClubs(Club("kingsmere", "#B3122E", "#FFFFFF", "#1C1C24"),
                Club("ashbury", "#1B3F8F", "#F2C230", "#FFFFFF")), "kit selection");
            var jersey = MatchKitBinder.AttachPlayer(_model, true, false, "Sabeic", 9, "kingsmere-09");
            Assert.IsNotNull(jersey, "dressed");
            Assert.AreEqual(KitMappingMode.SkinnedBody, jersey.MappingMode);
            foreach (var smr in _model.GetComponentsInChildren<SkinnedMeshRenderer>())
                foreach (var m in smr.sharedMaterials)
                    Assert.AreSame(jersey.KitMaterial, m, smr.name);

            var keeper = MatchKitBinder.AttachPlayer(Object.Instantiate(prefab), false, true, "Orrbourne", 1, "ashbury-01");
            Assert.IsNotNull(keeper);
            Assert.AreEqual(KitVariant.Goalkeeper, keeper.CurrentKit.Variant);
            Object.DestroyImmediate(keeper.gameObject);
        }

        [Test]
        public void AttachPlayer_Athlete_PreservesEyeSlot_BindsFaceMaps_MorphsAndHeight()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AthletePath);
            if (prefab == null) Assert.Ignore("Athlete model not in project.");
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("No graphics device (-nographics): shaders are not compiled.");
            _model = Object.Instantiate(prefab);

            Assert.IsTrue(MatchKitBinder.SetMatchClubs(Club("kingsmere", "#B3122E", "#FFFFFF", "#1C1C24"),
                Club("ashbury", "#1B3F8F", "#F2C230", "#FFFFFF")));
            var appearance = RosterAppearance.FromFields(0.25f, "afro", "#2A1B12", "stubble", 198, "stocky", "#111111");
            var jersey = MatchKitBinder.AttachPlayer(_model, true, false, "Kovacic", 8, "kingsmere-08", appearance);
            Assert.IsNotNull(jersey);
            Assert.AreEqual(KitMappingMode.SkinnedBody, jersey.MappingMode);
            Assert.IsNotNull(jersey.EyeMaterial);
            if (AthleteBody.HasGarmentMesh(_model))
            {
                Assert.AreEqual(1f, jersey.KitMaterial.GetFloat(KitShaderIds.HasFaceDetailNormal), 1e-4f);
                Assert.IsNotNull(jersey.KitMaterial.GetTexture(KitShaderIds.FaceDetailNormal));
                Assert.IsNotNull(jersey.KitMaterial.GetTexture(KitShaderIds.FaceDetailMask));
                Assert.IsNotNull(jersey.KitMaterial.GetTexture(KitShaderIds.FaceIrisBrowTex));
                Assert.AreEqual((float)FacialHair.Stubble, jersey.KitMaterial.GetVector(KitShaderIds.HeadStyle).y, 1e-4f);
            }
            else
            {
                Assert.AreEqual(1f, jersey.KitMaterial.GetFloat(KitShaderIds.UseFaceMaps), 1e-4f);
                Assert.IsNotNull(jersey.KitMaterial.GetTexture(KitShaderIds.FaceAOData));
                Assert.IsNotNull(jersey.KitMaterial.GetTexture(KitShaderIds.FaceNormalMap));
                Assert.IsNotNull(jersey.KitMaterial.GetTexture(KitShaderIds.SkinSSSLut));
                Assert.AreEqual((float)FacialHair.Stubble, jersey.KitMaterial.GetFloat(KitShaderIds.FacialHairStyle), 1e-4f);
            }

            // Height scaling on model transform (198 / 183)
            Assert.AreEqual(198f / 183f, _model.transform.localScale.y, 1e-4f);

            // Slot 0 = KitMaterial, Slot 1 = EyeMaterial
            var lod0 = _model.GetComponentsInChildren<SkinnedMeshRenderer>(true)[0];
            Assert.AreSame(jersey.KitMaterial, lod0.sharedMaterials[0]);
            if (lod0.sharedMaterials.Length >= 2)
                Assert.AreSame(jersey.EyeMaterial, lod0.sharedMaterials[1]);

            // Build_Stocky & Face_* morphs & runtime expressions
            if (lod0.sharedMesh.blendShapeCount >= 16)
            {
                int stockyIdx = lod0.sharedMesh.GetBlendShapeIndex("Build_Stocky");
                Assert.AreEqual(100f, lod0.GetBlendShapeWeight(stockyIdx), 1e-2f);
                AthleteBody.UpdateDynamicAppearance(_model, 0.75f, true, 0.4f, 0.8f, 0f);
                Assert.AreEqual(0.75f, jersey.KitMaterial.GetFloat(KitShaderIds.SkinSweat), 1e-4f);
                Assert.AreEqual(100f, lod0.GetBlendShapeWeight(lod0.sharedMesh.GetBlendShapeIndex("Expr_Blink")), 1e-2f);
                Assert.AreEqual(80f, lod0.GetBlendShapeWeight(lod0.sharedMesh.GetBlendShapeIndex("Expr_Shout")), 1e-2f);
            }
        }

        [Test]
        public void AthleteBody_HeightScale_ClampsBetween090And114()
        {
            Assert.AreEqual(1f, AthleteBody.HeightScale(0), 1e-6f);
            Assert.AreEqual(1f, AthleteBody.HeightScale(183), 1e-4f);
            Assert.AreEqual(0.90f, AthleteBody.HeightScale(150), 1e-5f);
            Assert.AreEqual(1.14f, AthleteBody.HeightScale(220), 1e-5f);
        }

        [Test]
        public void HairCapBuilder_ResourcePaths_MapAllNonBaldStyles()
        {
            Assert.IsNull(HairCapBuilder.ResourcePathFor(HairStyle.Bald));
            Assert.IsFalse(HairCapBuilder.NeedsMesh(HairStyle.Bald, isAthlete: true));
            foreach (var style in new[] { HairStyle.Buzz, HairStyle.Short, HairStyle.Parted, HairStyle.Curly, HairStyle.Afro, HairStyle.Braids, HairStyle.Tied })
            {
                Assert.IsNotNull(HairCapBuilder.ResourcePathFor(style), style.ToString());
                Assert.IsTrue(HairCapBuilder.NeedsMesh(style, isAthlete: true), style.ToString());
            }
        }

        [Test]
        public void SinglePlayerKitDresser_KitSlotOverrides_ApplyViaMatchKitSelection()
        {
            var home = Club("kingsmere", "#B3122E", "#FFFFFF", "#1C1C24");
            var away = Club("ashbury", "#1B3F8F", "#F2C230", "#FFFFFF");
            Assert.IsTrue(SinglePlayerKitDresser.Prepare(home, away, "third", "away"));
            Assert.AreEqual(KitVariant.Third, MatchKitBinder.Selection.HomeVariant);
            Assert.AreEqual(KitVariant.Away, MatchKitBinder.Selection.AwayVariant);
        }
    }
}
