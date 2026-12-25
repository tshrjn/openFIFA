using System.Collections.Generic;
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
    /// The Blender athlete body (tools/blender/athlete_body.py) imports as a Humanoid with three skinned LODs that
    /// carry the kit body map, within the triangle budget, and the game systems recognise it.
    /// </summary>
    [TestFixture]
    [Category("Kits")]
    public class AthleteBodyImportTests
    {
        private const string Path = QuaterniusImportPostprocessor.AthleteRoot + "Athlete.fbx";

        private static GameObject Load()
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(Path);
            Assert.IsNotNull(model, Path + " missing: run tools/blender/athlete_body.py");
            return model;
        }

        [Test]
        public void Avatar_IsValidHumanoid_WithFullLimbMapping()
        {
            var animator = Load().GetComponentInChildren<Animator>();
            Assert.IsNotNull(animator);
            Assert.IsTrue(animator.avatar != null && animator.avatar.isValid && animator.avatar.isHuman);
            var human = ((ModelImporter)AssetImporter.GetAtPath(Path)).humanDescription.human;
            foreach (var bone in new[] { "Hips", "Spine", "Chest", "Neck", "Head", "LeftUpperArm", "LeftHand", "RightUpperLeg",
                                         "RightFoot", "LeftToes", "Left Index Proximal" })
                Assert.IsTrue(human.Any(h => h.humanName == bone), bone + " not mapped");
        }

        [Test]
        public void Lods_AreSkinned_CarryBodyMap_AndFitTheBudget()
        {
            var model = Load();
            var lod = model.GetComponentInChildren<LODGroup>();
            Assert.IsNotNull(lod, "no LOD group");
            var lods = lod.GetLODs();
            Assert.AreEqual(3, lods.Length);
            Assert.AreEqual(0f, lods[lods.Length - 1].screenRelativeTransitionHeight, "a player must never be culled");
            int[] maxTris = { 25000, 10000, 4000 };
            for (int i = 0; i < lods.Length; i++)
            {
                var smr = lods[i].renderers.Single() as SkinnedMeshRenderer;
                Assert.IsNotNull(smr);
                var mesh = smr.sharedMesh;
                Assert.IsTrue(mesh.name.StartsWith(AthleteHeadSpace.MeshPrefix), mesh.name);
                Assert.IsTrue(mesh.HasVertexAttribute(VertexAttribute.TexCoord2) && mesh.HasVertexAttribute(VertexAttribute.TexCoord3),
                    mesh.name + " lacks the kit body map");
                Assert.LessOrEqual(mesh.triangles.Length / 3, maxTris[i], mesh.name);
                Assert.AreEqual(KitBodyMapPostprocessor.BodyMaterialPath, AssetDatabase.GetAssetPath(smr.sharedMaterial));
                if (mesh.subMeshCount >= 2)
                {
                    Assert.GreaterOrEqual(smr.sharedMaterials.Length, 2, mesh.name + " material slots");
                    Assert.AreEqual(KitBodyMapPostprocessor.EyeMaterialPath, AssetDatabase.GetAssetPath(smr.sharedMaterials[1]), mesh.name + " slot 1");
                }
            }
            Assert.GreaterOrEqual(lods[0].renderers[0].GetComponent<SkinnedMeshRenderer>().sharedMesh.triangles.Length / 3, 15000);
        }

        [Test]
        public void Importer_EnablesBlendShapes_AndLods0And1HaveTheShapesTheCodeDrives()
        {
            var model = Load();
            var importer = (ModelImporter)AssetImporter.GetAtPath(Path);
            Assert.IsNotNull(importer);
            Assert.IsTrue(importer.importBlendShapes, "Athlete must import blend shapes");

            // The garment Athlete.fbx carries the six craniofacial shapes; the plain body (athlete_body.py) carries 16.
            // Build_* and Expr_* are not in the garment mesh yet, so builds and expressions have no effect on it.
            if (AthleteBody.HasGarmentMesh(model))
            {
                Assert.IsTrue(importer.isReadable, "NeDO garment Athlete must stay CPU-readable");
                var m1 = JerseyRenderer.ComputeFaceMorph("saka");
                var m2 = JerseyRenderer.ComputeFaceMorph("saliba");
                Assert.AreNotEqual(m1, m2, "craniofacial morphs must vary per player");
                var garmentLods = model.GetComponentInChildren<LODGroup>().GetLODs();
                for (int i = 0; i < 2; i++)
                {
                    var mesh = ((SkinnedMeshRenderer)garmentLods[i].renderers.Single()).sharedMesh;
                    foreach (string shape in new[] { "Face_JawWide", "Face_Cheekbones", "Face_BrowStrong", "Face_NoseBroad", "Face_LipFull", "Face_ChinStrong" })
                        Assert.GreaterOrEqual(mesh.GetBlendShapeIndex(shape), 0, $"{mesh.name} missing {shape}");
                }
                return;
            }

            var lods = model.GetComponentInChildren<LODGroup>().GetLODs();
            string[] extraShapes = { "Build_Slim", "Build_Stocky", "Expr_Blink", "Expr_Shout", "Expr_Effort", "Expr_Smile" };
            for (int i = 0; i < 2; i++)
            {
                var smr = lods[i].renderers.Single() as SkinnedMeshRenderer;
                Assert.IsNotNull(smr);
                var mesh = smr.sharedMesh;
                Assert.GreaterOrEqual(mesh.blendShapeCount, 16, mesh.name + " blendShapeCount");
                foreach (string faceMorph in PlayerLook.FaceMorphNames)
                    Assert.GreaterOrEqual(mesh.GetBlendShapeIndex(faceMorph), 0, $"{mesh.name} missing {faceMorph}");
                foreach (string extra in extraShapes)
                    Assert.GreaterOrEqual(mesh.GetBlendShapeIndex(extra), 0, $"{mesh.name} missing {extra}");
            }
        }

        [Test]
        public void HeadAndEyeNormals_AreCleanAndPreserveDetail()
        {
            var model = Load();
            var smr = model.GetComponentInChildren<LODGroup>().GetLODs()[0].renderers.Single() as SkinnedMeshRenderer;
            var mesh = smr.sharedMesh;
            var normals = mesh.normals;
            var uv3 = new List<Vector4>();
            mesh.GetUVs(KitBodyMapPostprocessor.BodyChannel, uv3);
            Assert.AreEqual(mesh.vertexCount, normals.Length);
            Assert.AreEqual(mesh.vertexCount, uv3.Count);

            // Every normal must be finite and unit-length.
            for (int v = 0; v < normals.Length; v++)
            {
                float mag = normals[v].magnitude;
                Assert.That(mag, Is.InRange(0.95f, 1.05f), $"vertex {v} normal magnitude {mag}");
            }

            // Head vertices (kitY > 0.05) retain sharp feature curvature rather than flattening to one normal.
            Vector3 headMin = Vector3.one * float.MaxValue, headMax = Vector3.one * float.MinValue;
            int headCount = 0;
            for (int v = 0; v < uv3.Count; v++)
            {
                if (uv3[v].y <= 0.05f) continue;
                headCount++;
                headMin = Vector3.Min(headMin, normals[v]);
                headMax = Vector3.Max(headMax, normals[v]);
            }
            Assert.Greater(headCount, 500, "expected detailed head vertices on LOD0");
            Assert.Greater((headMax - headMin).magnitude, 1.5f, "head normals span sculpted directions");

            // Eyeball submesh 1 keeps clean spherical normal distribution.
            Assert.GreaterOrEqual(mesh.subMeshCount, 2, "expected M_Eyes submesh");
            var eyeIndices = mesh.GetIndices(1);
            Assert.Greater(eyeIndices.Length, 20);
            Vector3 eyeMin = Vector3.one * float.MaxValue, eyeMax = Vector3.one * float.MinValue;
            foreach (int vi in eyeIndices)
            {
                eyeMin = Vector3.Min(eyeMin, normals[vi]);
                eyeMax = Vector3.Max(eyeMax, normals[vi]);
            }
            Assert.Greater((eyeMax - eyeMin).magnitude, 1.0f, "eyeball normals preserve spherical curvature");
        }

        [Test]
        public void Height_IsTheGaitReferenceHeight()
        {
            var model = Load();
            var go = Object.Instantiate(model);
            try
            {
                // Vertex extent in world space (renderer bounds are padded for skinning).
                var smr = go.GetComponentsInChildren<SkinnedMeshRenderer>().First();
                float lo = float.MaxValue, hi = float.MinValue;
                foreach (var v in smr.sharedMesh.vertices)
                {
                    float y = smr.transform.TransformPoint(v).y;
                    lo = Mathf.Min(lo, y); hi = Mathf.Max(hi, y);
                }
                Assert.AreEqual(1.83f, hi - lo, 0.01f, "player height (m)");
                Assert.AreEqual(0f, lo, 0.01f, "feet on the ground");
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void Detection_TellsAthleteFromMannequin()
        {
            Assert.IsTrue(AthleteBody.IsAthlete(Load()));
            var mannequin = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Animations/Quaternius/UAL2/UAL2_Standard.fbx");
            Assert.IsFalse(AthleteBody.IsAthlete(mannequin));
        }

        [Test]
        public void MannequinHeadMapping_IsANearIdentityRotation()
        {
            AthleteBody.MannequinHeadToAthlete(out var p, out var r);
            Assert.Less(Quaternion.Angle(Quaternion.identity, r), 3f);
            // The mannequin head centre lands on the athlete head centre.
            var mCentre = new Vector3(MannequinHeadSpace.CentreBoneX, MannequinHeadSpace.CentreBoneY, MannequinHeadSpace.CentreBoneZ);
            var aCentre = new Vector3(AthleteHeadSpace.CentreBoneX, AthleteHeadSpace.CentreBoneY, AthleteHeadSpace.CentreBoneZ);
            Assert.Less(Vector3.Distance(p + r * mCentre, aCentre), 1e-4f);
        }
    }
}
