using UnityEditor;
using UnityEngine;

namespace OpenFifa.Editor
{
    /// <summary>
    /// Ensures the Resources template material Assets/Resources/Hair/OpenFifaHairTemplate.mat exists
    /// referencing the OpenFifa/Hair shader and HairCard textures so Unity player builds never strip
    /// the custom anisotropic hair shader.
    /// </summary>
    [InitializeOnLoad]
    public static class HairMaterialAssetEnsurer
    {
        public const string TemplateAssetPath = "Assets/Resources/Hair/OpenFifaHairTemplate.mat";

        static HairMaterialAssetEnsurer()
        {
            EditorApplication.delayCall += () => EnsureTemplateMaterial();
        }

        public static Material EnsureTemplateMaterial()
        {
            var shader = Shader.Find("OpenFifa/Hair");
            if (shader == null) return null;

            var mat = AssetDatabase.LoadAssetAtPath<Material>(TemplateAssetPath);
            bool dirty = false;
            if (mat == null)
            {
                if (!AssetDatabase.IsValidFolder("Assets/Resources/Hair"))
                {
                    if (!AssetDatabase.IsValidFolder("Assets/Resources"))
                        AssetDatabase.CreateFolder("Assets", "Resources");
                    AssetDatabase.CreateFolder("Assets/Resources", "Hair");
                }
                mat = new Material(shader) { name = "OpenFifaHairTemplate" };
                AssetDatabase.CreateAsset(mat, TemplateAssetPath);
                dirty = true;
            }
            else if (mat.shader != shader)
            {
                mat.shader = shader;
                dirty = true;
            }

            var mainTex = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Resources/Hair/HairCard_AlbedoAlpha.png");
            var normTex = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Resources/Hair/HairCard_Normal.png");
            var idTex = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Resources/Hair/HairCard_IDMask.png");
            if (mainTex != null && mat.GetTexture("_MainTex") != mainTex) { mat.SetTexture("_MainTex", mainTex); dirty = true; }
            if (normTex != null && mat.GetTexture("_BumpMap") != normTex) { mat.SetTexture("_BumpMap", normTex); dirty = true; }
            if (idTex != null && mat.GetTexture("_IDMaskMap") != idTex) { mat.SetTexture("_IDMaskMap", idTex); dirty = true; }

            dirty |= SyncFloat(mat, "_Cutoff", 0.30f);
            dirty |= SyncFloat(mat, "_BumpScale", 0.90f);
            dirty |= SyncFloat(mat, "_PrimaryShift", -0.10f);
            dirty |= SyncFloat(mat, "_SecondaryShift", 0.22f);
            dirty |= SyncFloat(mat, "_PrimaryExp", 112f);
            dirty |= SyncFloat(mat, "_SecondaryExp", 28f);
            dirty |= SyncFloat(mat, "_PrimarySpec", 0.24f);
            dirty |= SyncFloat(mat, "_SecondarySpec", 0.28f);
            dirty |= SyncFloat(mat, "_RimStrength", 0.36f);
            dirty |= SyncFloat(mat, "_RootAO", 0.44f);
            dirty |= SyncFloat(mat, "_StrandVariation", 0.26f);

            if (dirty)
            {
                EditorUtility.SetDirty(mat);
                AssetDatabase.SaveAssets();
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
