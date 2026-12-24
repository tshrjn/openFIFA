using System;
using UnityEditor;
using UnityEngine;

namespace OpenFifa.Editor
{
    /// <summary>
    /// Enforces deterministic PBR texture and FBX import settings for Blender-authored hyperreal assets
    /// under <c>Assets/Resources/Art/{Stadium,Turf}/</c> (runtime-loaded) and <c>Assets/Art/Hyperreal/</c>
    /// (authoring-only: every bake nothing loads yet, kept out of the player build).
    /// <c>Art/Ball/</c> is deliberately excluded: the 12-panel MatchBall_Pro owns its import settings in its
    /// .meta files (4K maps, URP material asset) and must not be clamped or re-wrapped here.
    /// </summary>
    public sealed class HyperrealAssetImportPostprocessor : AssetPostprocessor
    {
        private static readonly string[] Roots =
        {
            "Assets/Resources/Art/Stadium/",
            "Assets/Resources/Art/Turf/",
            "Assets/Art/Hyperreal/",
        };

        public override uint GetVersion() => 5u;

        private bool IsHyperrealAsset
        {
            get
            {
                foreach (var root in Roots)
                    if (assetPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }
        }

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
            // Runtime maps import at 1024: the turf blade normal (1 m tile, ~1 mm/texel) then costs the same 1.33 MiB as
            // the 512 RGBA32 procedural detail normal it replaces (RenderQualityTiers.TurfBytes), and the dugout's four
            // maps (~5.3 MiB together, every tier) are ample for a 6 m prop seen from the broadcast camera. Authoring
            // sources keep 2048.
            ti.maxTextureSize = assetPath.StartsWith("Assets/Resources/", StringComparison.Ordinal) ? 1024 : 2048;

            if (assetPath.EndsWith("_Normal.png", StringComparison.OrdinalIgnoreCase))
            {
                ti.textureType = TextureImporterType.NormalMap;
                ti.sRGBTexture = false;
                ti.textureCompression = TextureImporterCompression.CompressedHQ;
            }
            else if (assetPath.EndsWith("_Roughness.png", StringComparison.OrdinalIgnoreCase)
                  || assetPath.EndsWith("_AO.png", StringComparison.OrdinalIgnoreCase)
                  || assetPath.EndsWith("_MetallicSmoothness.png", StringComparison.OrdinalIgnoreCase))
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
