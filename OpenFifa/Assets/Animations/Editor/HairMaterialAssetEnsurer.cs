using UnityEditor;
using UnityEngine;

namespace OpenFifa.Editor
{
    /// <summary>
    /// Ensures the Resources template materials (OpenFifaHairTemplate.mat + OpenFifaHairLOD1Template.mat)
    /// exist with calibrated Marschner/Kajiya-Kay properties so Unity player builds never strip
    /// OpenFifa/Hair or OpenFifa/HairOpaque.
    /// </summary>
    [InitializeOnLoad]
    public static class HairMaterialAssetEnsurer
    {
        public const string TemplateAssetPath = "Assets/Resources/Hair/OpenFifaHairTemplate.mat";
        public const string OpaqueTemplateAssetPath = "Assets/Resources/Hair/OpenFifaHairLOD1Template.mat";

        static HairMaterialAssetEnsurer()
        {
            EditorApplication.delayCall += () => EnsureTemplateMaterial();
        }

        public static Material EnsureTemplateMaterial()
        {
            var mainTex = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Resources/Hair/HairCard_AlbedoAlpha.png");
            var normTex = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Resources/Hair/HairCard_Normal.png");
            var idTex = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Resources/Hair/HairCard_IDMask.png");

            var mat = EnsureOne(TemplateAssetPath, "OpenFifa/Hair", "OpenFifaHairTemplate", out bool dirty);
            if (mat != null)
            {
                if (mainTex != null && mat.GetTexture("_MainTex") != mainTex) { mat.SetTexture("_MainTex", mainTex); dirty = true; }
                if (normTex != null && mat.GetTexture("_BumpMap") != normTex) { mat.SetTexture("_BumpMap", normTex); dirty = true; }
                if (idTex != null && mat.GetTexture("_IDMaskMap") != idTex) { mat.SetTexture("_IDMaskMap", idTex); dirty = true; }

                dirty |= SyncFloat(mat, "_Cutoff", 0.28f);
                dirty |= SyncFloat(mat, "_BumpScale", 0.90f);
                dirty |= SyncFloat(mat, "_PrimaryShift", -0.08f);
                dirty |= SyncFloat(mat, "_SecondaryShift", 0.20f);
                dirty |= SyncFloat(mat, "_PrimaryExp", 92f);
                dirty |= SyncFloat(mat, "_SecondaryExp", 24f);
                dirty |= SyncFloat(mat, "_PrimarySpec", 0.36f);
                dirty |= SyncFloat(mat, "_SecondarySpec", 0.36f);
                dirty |= SyncFloat(mat, "_RimStrength", 0.50f);
                dirty |= SyncFloat(mat, "_RootAO", 0.40f);
                dirty |= SyncFloat(mat, "_StrandVariation", 0.26f);
                if (dirty) EditorUtility.SetDirty(mat);
            }

            var lod1Mat = EnsureOne(OpaqueTemplateAssetPath, "OpenFifa/HairOpaque", "OpenFifaHairLOD1Template", out bool dirty1);
            if (lod1Mat != null)
            {
                if (mainTex != null && lod1Mat.GetTexture("_MainTex") != mainTex) { lod1Mat.SetTexture("_MainTex", mainTex); dirty1 = true; }
                dirty1 |= SyncFloat(lod1Mat, "_PrimarySpec", 0.45f);
                dirty1 |= SyncFloat(lod1Mat, "_RimStrength", 0.55f);
                if (dirty1) EditorUtility.SetDirty(lod1Mat);
            }

            if (dirty || dirty1) AssetDatabase.SaveAssets();
            return mat;
        }

        private static Material EnsureOne(string assetPath, string shaderName, string matName, out bool dirty)
        {
            dirty = false;
            var shader = Shader.Find(shaderName);
            if (shader == null) return null;

            var mat = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
            if (mat == null)
            {
                if (!AssetDatabase.IsValidFolder("Assets/Resources/Hair"))
                {
                    if (!AssetDatabase.IsValidFolder("Assets/Resources"))
                        AssetDatabase.CreateFolder("Assets", "Resources");
                    AssetDatabase.CreateFolder("Assets/Resources", "Hair");
                }
                mat = new Material(shader) { name = matName };
                AssetDatabase.CreateAsset(mat, assetPath);
                dirty = true;
            }
            else if (mat.shader != shader)
            {
                mat.shader = shader;
                dirty = true;
            }
            return mat;
        }

        private static bool SyncFloat(Material mat, string prop, float target)
        {
            if (!mat.HasProperty(prop) || Mathf.Approximately(mat.GetFloat(prop), target)) return false;
            mat.SetFloat(prop, target);
            return true;
        }
    }
}
