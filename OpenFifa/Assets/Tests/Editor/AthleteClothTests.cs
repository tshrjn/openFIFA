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
        public void TinyNedoMeshBuilder_UvSeamCopies_ShareOneParticle()
        {
            // Two quads joined along x = 1, where the shared edge is duplicated the way Unity splits a UV seam.
            var mesh = new Mesh
            {
                vertices = new[]
                {
                    new Vector3(0f, 0f, 0f), new Vector3(1f, 0f, 0f), new Vector3(0f, 1f, 0f), new Vector3(1f, 1f, 0f),
                    new Vector3(1f, 0f, 0f), new Vector3(2f, 0f, 0f), new Vector3(1f, 1f, 0f), new Vector3(2f, 1f, 0f),
                },
                triangles = new[] { 0, 2, 1, 1, 2, 3, 4, 6, 5, 5, 6, 7 },
            };
            try
            {
                var topo = TinyNedoMeshBuilder.BuildFromGarmentMesh(mesh);
                Assert.AreEqual(6, topo.Positions.Length, "seam copies must weld into one particle");
                Assert.AreEqual(3, topo.HingeWeights.Length, "the seam edge must bend like any interior edge");

                Assert.AreEqual(8 * 2, topo.ScatterMap.Length, "every mesh vertex receives a simulated position");
                var particleOf = new int[8];
                for (int i = 0; i < 8; i++) particleOf[topo.ScatterMap[i * 2]] = (int)topo.ScatterMap[i * 2 + 1];
                Assert.AreEqual(particleOf[1], particleOf[4]);
                Assert.AreEqual(particleOf[3], particleOf[6]);
                Assert.AreNotEqual(particleOf[1], particleOf[3]);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void TinyNedoMeshBuilder_AthleteLod0_ScatterCoversEveryClothFaceVertex()
        {
            var lod0 = LoadAthlete().GetComponentInChildren<LODGroup>().GetLODs()[0].renderers.Single() as SkinnedMeshRenderer;
            var topo = TinyNedoMeshBuilder.BuildFromGarmentMesh(lod0.sharedMesh, lod0.transform);
            var colors = lod0.sharedMesh.colors;
            var verts = lod0.sharedMesh.vertices;
            int garment = colors.Count(c => c.g > 0.25f);
            Assert.AreEqual(garment * 2, topo.ScatterMap.Length);
            Assert.Less(topo.Positions.Length, garment, "the kit atlas has UV seams, so some vertices must weld");
            for (int i = 0; i < topo.ScatterMap.Length; i += 2)
            {
                Vector3 own = verts[topo.ScatterMap[i]];
                Vector3 particle = verts[topo.ClothToFullMap[topo.ScatterMap[i + 1]]];
                Assert.Less(Vector3.Distance(own, particle), 1e-4f, "vertex mapped to a particle at another position");
            }
        }

        [Test]
        public void RuntimeCloth_IsOffByDefault_AndLeavesTheKitMaterialAlone()
        {
            Assert.IsFalse(TinyNedoJerseyCloth.GlobalEnabled, "the runtime cloth solver is opt-in until it converges on the garment");
            var go = Object.Instantiate(LoadAthlete());
            var kit = new Material(Shader.Find("OpenFifa/Kit"));
            try
            {
                Assert.IsFalse(go.AddComponent<TinyNedoJerseyCloth>().Initialize(kit));
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(kit);
            }
        }

        [Test]
        public void ReplaceSlots_SwapsOnlyTheKitSlot_KeepsTheEyeMaterial()
        {
            var shader = Shader.Find("OpenFifa/Kit");
            var kit = new Material(shader);
            var eye = new Material(shader);
            var cloth = new Material(shader);
            var go = new GameObject("slots", typeof(MeshRenderer));
            try
            {
                var r = go.GetComponent<MeshRenderer>();
                r.sharedMaterials = new[] { kit, eye };
                Assert.AreEqual(1, TinyNedoJerseyCloth.ReplaceSlots(r, kit, cloth));
                CollectionAssert.AreEqual(new[] { cloth, eye }, r.sharedMaterials);
                Assert.AreEqual(0, TinyNedoJerseyCloth.ReplaceSlots(r, kit, cloth), "already swapped");
                Assert.AreEqual(1, TinyNedoJerseyCloth.ReplaceSlots(r, cloth, kit));
                CollectionAssert.AreEqual(new[] { kit, eye }, r.sharedMaterials);
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(kit);
                Object.DestroyImmediate(eye);
                Object.DestroyImmediate(cloth);
            }
        }

        [Test]
        public void ApplyFaceMorphs_DoesNotOverwriteTheCalibratedCraniofacialWeights()
        {
            var go = Object.Instantiate(LoadAthlete());
            try
            {
                var smr = go.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                    .First(r => JerseyRenderer.HasCraniofacialShapes(r.sharedMesh));
                int jaw = smr.sharedMesh.GetBlendShapeIndex("Face_JawWide");
                Assert.GreaterOrEqual(jaw, 0);
                smr.SetBlendShapeWeight(jaw, 17f);
                var look = new PlayerLook { FaceMorphWeights = Enumerable.Repeat(1f, PlayerLook.FaceMorphNames.Length).ToArray() };
                AthleteBody.ApplyFaceMorphs(go, look);
                Assert.AreEqual(17f, smr.GetBlendShapeWeight(jaw), 1e-3f);
            }
            finally { Object.DestroyImmediate(go); }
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
