using System;
using UnityEditor;
using UnityEngine;

namespace OpenFifa.Editor
{
    /// <summary>
    /// Enforces deterministic PBR texture and FBX import settings for Blender-authored hyperreal assets
    /// under <c>Assets/Resources/Art/</c> (match ball, stadium props, Cycles-baked turf &amp; hair maps).
    /// </summary>
    public sealed class HyperrealAssetImportPostprocessor : AssetPostprocessor
    {
        private const string ArtRoot = "Assets/Resources/Art/";

        public override uint GetVersion() => 1u;

        private bool IsHyperrealAsset => assetPath.StartsWith(ArtRoot, StringComparison.OrdinalIgnoreCase);

        private void OnPreprocessModel()
        {
            if (!IsHyperrealAsset || !assetPath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) return;
            var mi = (ModelImporter)assetImporter;
            mi.importAnimation = false;
            mi.importCameras = false;
            mi.importLights = false;
            mi.globalScale = 1f;
            mi.useFileScale = true;
            mi.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
        }

        private void OnPreprocessTexture()
        {
            if (!IsHyperrealAsset) return;
            var ti = (TextureImporter)assetImporter;
            bool isTiling = assetPath.IndexOf("/Turf/", StringComparison.OrdinalIgnoreCase) >= 0
                         || assetPath.IndexOf("StadiumConcrete", StringComparison.OrdinalIgnoreCase) >= 0;

            ti.wrapMode = isTiling ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
            ti.mipmapEnabled = true;
            ti.anisoLevel = 8;
            ti.maxTextureSize = 2048;

            if (assetPath.EndsWith("_Normal.png", StringComparison.OrdinalIgnoreCase))
            {
                ti.textureType = TextureImporterType.NormalMap;
                ti.sRGBTexture = false;
                ti.textureCompression = TextureImporterCompression.CompressedHQ;
            }
            else if (assetPath.EndsWith("_Roughness.png", StringComparison.OrdinalIgnoreCase)
                  || assetPath.EndsWith("_AO.png", StringComparison.OrdinalIgnoreCase)
                  || assetPath.EndsWith("_MetallicSmoothness.png", StringComparison.OrdinalIgnoreCase)
                  || assetPath.EndsWith("_ID_AO.png", StringComparison.OrdinalIgnoreCase))
            {
                ti.textureType = TextureImporterType.Default;
                ti.sRGBTexture = false;
                ti.textureCompression = TextureImporterCompression.CompressedHQ;
            }
            else if (assetPath.EndsWith("_AlbedoAlpha.png", StringComparison.OrdinalIgnoreCase))
            {
                ti.textureType = TextureImporterType.Default;
                ti.sRGBTexture = true;
                ti.alphaIsTransparency = true;
                ti.mipMapsPreserveCoverage = true;
                ti.alphaTestReferenceValue = 0.25f;
                ti.textureCompression = TextureImporterCompression.CompressedHQ;
            }
            else if (assetPath.EndsWith("_Albedo.png", StringComparison.OrdinalIgnoreCase))
            {
                ti.textureType = TextureImporterType.Default;
                ti.sRGBTexture = true;
                ti.textureCompression = TextureImporterCompression.CompressedHQ;
            }
        }
    }
}
