using UnityEngine;

namespace OpenFifa.Gameplay
{
    /// <summary>
    /// Cached property IDs for OpenFifaKit.shader ("OpenFifa/Kit").
    /// </summary>
    public static class KitShaderIds
    {
        public const string ShaderName = "OpenFifa/Kit";

        /// <summary>Resources path of the template material (keeps the shader in player builds).</summary>
        public const string MaterialResourcePath = "Kits/OpenFifaKit";
        public const string EyeMaterialResourcePath = "Kits/OpenFifaEye";
        public const string HairMaterialResourcePath = "Kits/OpenFifaHair";
        public const string FaceAODataResourcePath = "Face/AthleteFace_AOData";
        public const string FaceNormalResourcePath = "Face/AthleteFace_Normal";
        public const string SkinSSSLutResourcePath = "Face/SkinSSS_LUT";

        public static readonly int PrimaryColor = Shader.PropertyToID("_PrimaryColor");
        public static readonly int SecondaryColor = Shader.PropertyToID("_SecondaryColor");
        public static readonly int TertiaryColor = Shader.PropertyToID("_TertiaryColor");
        public static readonly int ShortsColor = Shader.PropertyToID("_ShortsColor");
        public static readonly int SocksColor = Shader.PropertyToID("_SocksColor");
        public static readonly int SkinColor = Shader.PropertyToID("_SkinColor");
        public static readonly int BootColor = Shader.PropertyToID("_BootColor");
        public static readonly int GloveColor = Shader.PropertyToID("_GloveColor");
        public static readonly int BootAccentColor = Shader.PropertyToID("_BootAccentColor");
        public static readonly int HairColor = Shader.PropertyToID("_HairColor");
        public static readonly int HeadStyle = Shader.PropertyToID("_HeadStyle");
        public static readonly int HeadParams = Shader.PropertyToID("_HeadParams");
        public static readonly int UseFaceMaps = Shader.PropertyToID("_UseFaceMaps");
        public static readonly int FaceAOData = Shader.PropertyToID("_FaceAOData");
        public static readonly int FaceNormalMap = Shader.PropertyToID("_FaceNormalMap");
        public static readonly int SkinSSSLut = Shader.PropertyToID("_SkinSSSLut");
        public static readonly int SkinPoreScale = Shader.PropertyToID("_SkinPoreScale");
        public static readonly int SkinSweat = Shader.PropertyToID("_SkinSweat");
        public static readonly int FacialHairStyle = Shader.PropertyToID("_FacialHairStyle");
        public static readonly int IrisColor = Shader.PropertyToID("_IrisColor");
        public static readonly int IrisRingColor = Shader.PropertyToID("_IrisRingColor");
        public static readonly int RootColor = Shader.PropertyToID("_RootColor");
        public static readonly int SpecColor2 = Shader.PropertyToID("_SpecColor2");
        public static readonly int PatternType = Shader.PropertyToID("_PatternType");
        public static readonly int PatternScale = Shader.PropertyToID("_PatternScale");
        public static readonly int CollarStyle = Shader.PropertyToID("_CollarStyle");

        public static readonly int MappingMode = Shader.PropertyToID("_MappingMode");
        public static readonly int FacingAngle = Shader.PropertyToID("_FacingAngle");
        public static readonly int BackPrintRect = Shader.PropertyToID("_BackPrintRect");
        public static readonly int FrontPrintRect = Shader.PropertyToID("_FrontPrintRect");
        public static readonly int BodyLimbLimits = Shader.PropertyToID("_BodyLimbLimits");
        public static readonly int BodyTorsoLines = Shader.PropertyToID("_BodyTorsoLines");

        public static readonly int NameNumberTex = Shader.PropertyToID("_NameNumberTex");
        public static readonly int UseNameNumber = Shader.PropertyToID("_UseNameNumber");
        public static readonly int NumberColor = Shader.PropertyToID("_NumberColor");
        public static readonly int NumberOutlineColor = Shader.PropertyToID("_NumberOutlineColor");

        public static readonly int CrestTex = Shader.PropertyToID("_CrestTex");
        public static readonly int UseCrest = Shader.PropertyToID("_UseCrest");
        public static readonly int SponsorTex = Shader.PropertyToID("_SponsorTex");
        public static readonly int UseSponsor = Shader.PropertyToID("_UseSponsor");

        public static readonly int SheenStrength = Shader.PropertyToID("_SheenStrength");

        public static readonly int UseLicensedTextures = Shader.PropertyToID("_UseLicensedTextures");
        public static readonly int KitAlbedo = Shader.PropertyToID("_KitAlbedo");
        public static readonly int KitNormal = Shader.PropertyToID("_KitNormal");
        public static readonly int KitMask = Shader.PropertyToID("_KitMask");
        public static readonly int LicensedHasNormal = Shader.PropertyToID("_LicensedHasNormal");
        public static readonly int LicensedHasMask = Shader.PropertyToID("_LicensedHasMask");

        public static readonly int Sweat = Shader.PropertyToID("_Sweat");
        public static readonly int Dirt = Shader.PropertyToID("_Dirt");

        public static readonly int HasGarmentMesh = Shader.PropertyToID("_HasGarmentMesh");
        public static readonly int ClothNormalMap = Shader.PropertyToID("_ClothNormalMap");
        public static readonly int HasClothNormalMap = Shader.PropertyToID("_HasClothNormalMap");
        public static readonly int ClothNormalScale = Shader.PropertyToID("_ClothNormalScale");
        public static readonly int ClothAOMap = Shader.PropertyToID("_ClothAOMap");
        public static readonly int HasClothAOMap = Shader.PropertyToID("_HasClothAOMap");
        public static readonly int ClothAOStrength = Shader.PropertyToID("_ClothAOStrength");
        public static readonly int ClothKnitTile = Shader.PropertyToID("_ClothKnitTile");
        public static readonly int HasClothKnitTile = Shader.PropertyToID("_HasClothKnitTile");
        public static readonly int TinyNedoPositions = Shader.PropertyToID("_TinyNedoPositions");
        public static readonly int TinyNedoNormals = Shader.PropertyToID("_TinyNedoNormals");

        public static readonly int FaceDetailNormal = Shader.PropertyToID("_FaceDetailNormal");
        public static readonly int HasFaceDetailNormal = Shader.PropertyToID("_HasFaceDetailNormal");
        public static readonly int FaceDetailNormalScale = Shader.PropertyToID("_FaceDetailNormalScale");
        public static readonly int FaceDetailMask = Shader.PropertyToID("_FaceDetailMask");
        public static readonly int HasFaceDetailMask = Shader.PropertyToID("_HasFaceDetailMask");
        public static readonly int FaceMicroTile = Shader.PropertyToID("_FaceMicroTile");
        public static readonly int HasFaceMicroTile = Shader.PropertyToID("_HasFaceMicroTile");
        public static readonly int FaceIrisBrowTex = Shader.PropertyToID("_FaceIrisBrowTex");
        public static readonly int HasFaceIrisBrow = Shader.PropertyToID("_HasFaceIrisBrow");
        public static readonly int FaceAlbedoOverride = Shader.PropertyToID("_FaceAlbedoOverride");
        public static readonly int HasFaceAlbedoOverride = Shader.PropertyToID("_HasFaceAlbedoOverride");
        public static readonly int FaceDetailStrength = Shader.PropertyToID("_FaceDetailStrength");
        public static readonly int FaceMorph = Shader.PropertyToID("_FaceMorph");
    }
}
