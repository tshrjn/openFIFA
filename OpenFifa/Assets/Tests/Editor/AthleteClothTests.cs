using System.Linq;
using NUnit.Framework;
using OpenFifa.Core;
using OpenFifa.Editor;
using OpenFifa.Gameplay;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace OpenFifa.Tests.Editor
{
    /// <summary>
    /// Verifies the NeDO-simulated 3D jersey &amp; shorts garment meshes in Athlete.fbx, baked cloth maps,
    /// and Tiny-NeDO multigrid cloth graph extraction (tools/blender/athlete_cloth.py).
    /// </summary>
    [TestFixture]
    [Category("Kits")]
    public class AthleteClothTests
    {
        private const string AthletePath = QuaterniusImportPostprocessor.AthleteRoot + "Athlete.fbx";

        private static GameObject LoadAthlete()
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(AthletePath);
            Assert.IsNotNull(model, AthletePath + " missing: run tools/blender/athlete_cloth.py");
            return model;
        }

        [Test]
        public void Athlete_Has3DGarmentLayers_JerseyShortsAndBody()
        {
            var model = LoadAthlete();
            Assert.IsTrue(AthleteBody.HasGarmentMesh(model), "AthleteBody.HasGarmentMesh should detect 3D cloth");

            var lod = model.GetComponentInChildren<LODGroup>();
            Assert.IsNotNull(lod);
            var lods = lod.GetLODs();
            for (int i = 0; i < lods.Length; i++)
            {
                var smr = lods[i].renderers.Single() as SkinnedMeshRenderer;
                Assert.IsNotNull(smr);
                var mesh = smr.sharedMesh;
                Assert.IsTrue(mesh.isReadable, mesh.name + " should be readable for Tiny-NeDO topology build");
                Assert.IsTrue(mesh.HasVertexAttribute(VertexAttribute.Color), mesh.name + " lacks garment vertex colors");

                var cols = mesh.colors32;
                int body = 0, shorts = 0, jersey = 0;
                for (int v = 0; v < cols.Length; v++)
                {
                    byte g = cols[v].g;
                    if (g < 40) body++;
                    else if (g < 190) shorts++;
                    else jersey++;
                }
                Assert.Greater(body, 200, mesh.name + " body vertex count");
                Assert.Greater(shorts, 80, mesh.name + " shorts vertex count");
                Assert.Greater(jersey, 150, mesh.name + " jersey vertex count");
            }
        }

        [Test]
        public void TinyNedoResources_WeightsAndComputeShadersLoad()
        {
            var w2 = Resources.Load<TextAsset>(TinyNedoJerseyCloth.WeightsV2ResourcePath);
            Assert.IsNotNull(w2, "tiny_nedo_v2_w32.f16.bytes missing from Resources/Cloth");
            Assert.AreEqual(22544, w2.bytes.Length, "Tiny-NeDO v2 FP16 weight size");

            var w3 = Resources.Load<TextAsset>("Cloth/tiny_nedo_v3_w32.f16");
            Assert.IsNotNull(w3, "tiny_nedo_v3_w32.f16.bytes missing from Resources/Cloth");
            Assert.AreEqual(26768, w3.bytes.Length, "Tiny-NeDO v3 FP16 weight size");

            Assert.IsNotNull(Resources.Load<ComputeShader>(TinyNedoJerseyCloth.NedoV2ShaderResourcePath), "TinyNedoV2.compute missing");
            Assert.IsNotNull(Resources.Load<ComputeShader>(TinyNedoJerseyCloth.PhysicsShaderResourcePath), "TinyNedoPhysics.compute missing");
            Assert.IsNotNull(Resources.Load<Texture2D>(AthleteBody.ClothNormalResourcePath), "AthleteCloth_Normal.png missing");
            Assert.IsNotNull(Resources.Load<Texture2D>(AthleteBody.ClothAOResourcePath), "AthleteCloth_AO.png missing");
        }

        [Test]
        public void TinyNedoMeshBuilder_ExtractsValidMultigridGraphFromAthleteLod0()
        {
            var model = LoadAthlete();
            var lod0 = model.GetComponentInChildren<LODGroup>().GetLODs()[0].renderers.Single() as SkinnedMeshRenderer;
            Assert.IsNotNull(lod0);

            var topo = TinyNedoMeshBuilder.BuildFromGarmentMesh(lod0.sharedMesh, lod0.transform);
            Assert.IsTrue(topo.IsValid, "Tiny-NeDO cloth topology should be valid");
            Assert.AreEqual(lod0.sharedMesh.vertexCount, topo.FullVertexCount);
            Assert.Greater(topo.Positions.Length, 500, "cloth vertex count");
            Assert.Greater(topo.FaceArea.Length, 500, "cloth face count");
            Assert.Greater(topo.HingeWeights.Length, 500, "cloth hinge count");
            Assert.Greater(topo.ClusterInvSize.Length, 10, "coarse V-cycle clusters");
            Assert.IsNotNull(topo.SuperInvSize, "Tiny-NeDO v3 Level-2 super-clusters missing");
            Assert.GreaterOrEqual(topo.SuperInvSize.Length, 1, "Tiny-NeDO v3 super-cluster count");
            Assert.GreaterOrEqual(lod0.sharedMesh.blendShapeCount, 6, "Athlete_LOD0 should carry 6 craniofacial BlendShapes");

            int pinned = 0, free = 0;
            for (int i = 0; i < topo.Pinned.Length; i++)
            {
                Assert.Less((int)topo.ClothToFullMap[i], topo.FullVertexCount);
                Assert.IsTrue(float.IsFinite(topo.Positions[i].x) && float.IsFinite(topo.Positions[i].w));
                if (topo.Pinned[i] > 0.5f) pinned++;
                else free++;
            }
            Assert.Greater(pinned, 20, "collar/shoulder/waistband pinned vertices");
            Assert.Greater(free, 300, "free-draping cloth vertices");
        }

        [Test]
        public void HighResFaceAndNedoHairResources_LoadAndBuildCleanly()
        {
            var faceNorm = Resources.Load<Texture2D>(AthleteBody.FaceDetailNormalResourcePath);
            var faceMask = Resources.Load<Texture2D>(AthleteBody.FaceDetailMaskResourcePath);
            var irisBrow = Resources.Load<Texture2D>(AthleteBody.FaceIrisBrowResourcePath);
            Assert.IsNotNull(faceNorm, "AthleteFace_DetailNormal missing");
            Assert.IsNotNull(faceMask, "AthleteFace_DetailMask missing");
            Assert.IsNotNull(irisBrow, "AthleteFace_IrisAndBrow missing");
            Assert.GreaterOrEqual(faceNorm.width, 2048, "Face detail normal should be >= 2K");
            Assert.GreaterOrEqual(faceMask.width, 2048, "Face detail mask should be >= 2K");
            Assert.GreaterOrEqual(irisBrow.width, 1024, "Iris/brow atlas should be >= 1K");

            Assert.IsNotNull(Resources.Load<Texture2D>(AthleteBody.FaceMicroTileResourcePath), "AthleteFace_MicroTile missing");
            Assert.IsNotNull(Resources.Load<Texture2D>(AthleteBody.ClothKnitTileResourcePath), "AthleteCloth_KnitTile missing");
            Assert.IsNotNull(Resources.Load<ComputeShader>(TinyNedoJerseyCloth.NedoV3SuperShaderResourcePath), "TinyNedoV3Super.compute missing");
            Assert.IsNotNull(Resources.Load<ComputeShader>(TinyNedoHairSimulation.HairRodsComputePath), "TinyNedoHairRods.compute missing");
            Assert.IsNotNull(Resources.Load<Texture2D>(HairCapBuilder.HairAlbedoAlphaPath), "HairCard_AlbedoAlpha missing");
            Assert.IsNotNull(Resources.Load<Texture2D>(HairCapBuilder.HairNormalPath), "HairCard_Normal missing");
            Assert.IsNotNull(Resources.Load<Texture2D>(HairCapBuilder.HairIDMaskPath), "HairCard_IDMask missing");
            Assert.IsNotNull(Shader.Find("OpenFifa/Hair"), "OpenFifa/Hair shader missing");
            Assert.IsNotNull(Shader.Find("OpenFifa/HairOpaque"), "OpenFifa/HairOpaque shader missing");

            foreach (var style in new[] { HairStyle.Short, HairStyle.Curly, HairStyle.Tied })
            {
                Assert.IsTrue(HairCapBuilder.NeedsMesh(style), style + " should use 3D strand hair mesh");
                var m = HairCapBuilder.GetMesh(style);
                Assert.IsNotNull(m, style + " mesh null");
                Assert.Greater(m.vertexCount, 400, style + " 3D hair card vertex count");
                Assert.Greater(m.triangles.Length / 3, 400, style + " 3D hair card triangle count");
            }
        }
    }
}
