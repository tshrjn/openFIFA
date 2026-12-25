#ifndef OPENFIFA_KIT_INPUT_INCLUDED
#define OPENFIFA_KIT_INPUT_INCLUDED

// Shared material inputs for every pass of OpenFifa/Kit.
// All non-texture properties live in UnityPerMaterial so the shader stays SRP Batcher compatible.
// Keep this block identical for all passes (it is, since every pass includes this file).

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

CBUFFER_START(UnityPerMaterial)
    // Kit colours (sRGB authored; Unity converts Color properties to linear in linear colour space)
    half4 _PrimaryColor;
    half4 _SecondaryColor;
    half4 _TertiaryColor;
    half4 _ShortsColor;
    half4 _SocksColor;
    half4 _SkinColor;
    half4 _BootColor;
    half4 _GloveColor;
    half4 _BootAccentColor;

    // Pattern
    float _PatternType;      // OpenFifa.Core.JerseyPattern
    float _PatternScale;
    float _CollarStyle;      // OpenFifa.Core.CollarStyle

    // Mapping
    float _MappingMode;      // 0 = object space (capsule / full-body proxy), 1 = mesh UV (jersey mesh), 2 = skinned body map
    float _FacingAngle;      // object mode: kit front direction around object Y, radians
    float4 _BodyLines;       // object mode, object-space Y: x neckline, y shirt hem, z shorts hem, w boot top
    float4 _BackPrintRect;   // object mode: centre x/y, width, height in metres. UV mode: uv min xy, size zw
    float4 _FrontPrintRect;  // same convention as _BackPrintRect, for the front panel
    float4 _BodyLimbLimits;  // skinned mode: x sleeve end armT, y glove start armT, z shorts hem legT, w sock top legT
    float4 _BodyTorsoLines;  // skinned mode: x waist Y (kit space), y boot top legT, z torso half width, w half depth
    float _BodyEdgeSoftness; // skinned mode: extra edge blur in limb-parameter / metre units
    half _SkinWrap;
    half4 _HairColor;
    float4 _HeadStyle;       // x hair style (0 bald, 1 buzz, 2 short), y facial hair (0 none, 1 stubble, 2 beard, 3 goatee), z hairline offset, w eye tone
    float4 _HeadParams;      // kit-space head centre y, centre z, half width, half depth          // wrap-diffuse amount on skin (soft subsurface-like terminator)

    // Name / number print
    half4 _NumberColor;
    half4 _NumberOutlineColor;
    float _UseNameNumber;
    half _PrintSmoothness;
    half _PrintBevel;

    // Decals (rects in front-panel normalized space: centre xy, size zw)
    float _UseCrest;
    float4 _CrestRect;
    float _UseSponsor;
    float4 _SponsorRect;

    // Fabric
    half _FabricSmoothness;
    half _KnitScale;
    half _KnitStrength;
    half _WrinkleStrength;
    half4 _SheenColor;
    half _SheenStrength;
    half _SheenRoughness;

    // Licensed texture overrides
    float _UseLicensedTextures;
    float _LicensedHasNormal;
    float _LicensedHasMask;
    half _LicensedNormalScale;

    // Match wear
    half _Sweat;
    half _Dirt;
    half4 _DirtColor;

    // 3D NeDO garment meshes (Vertex Color: R=pin, G=garmentID 0/0.38/1 linear, B=AO, A=0 interior / 0.58 collar / 1 exterior)
    float _HasGarmentMesh;
    float _HasClothNormalMap;
    float _HasClothAOMap;
    half _ClothNormalScale;
    half _ClothAOStrength;
    float _HasClothKnitTile;

    // Super-high-resolution facial detail maps (2K/4K canonical Face UV0 + 512px MicroTile + 1K Iris/Brow atlas)
    float _HasFaceDetailNormal;
    half _FaceDetailNormalScale;
    float _HasFaceDetailMask;
    float _HasFaceMicroTile;
    float _HasFaceIrisBrow;
    float _HasFaceAlbedoOverride;
    half _FaceDetailStrength;
    float4 _FaceMorph;       // subtle residual morph (primary craniofacial sculpting driven by 6 real FBX BlendShapes)
CBUFFER_END

// Pose-invariant per-player 3D craniofacial bone-structure morph (displaces strictly along skinned normalOS
// using rest-pose kit-space bodyMap1.xyz masks so head rotations & animations stay 100% rig-safe).
float3 ApplyFaceMorphOS(float3 positionOS, float3 normalOS, float4 bodyMap1, half4 vertexColor)
{
    if (_MappingMode < 1.5 || dot(_FaceMorph, _FaceMorph) < 1e-5) return positionOS;
    if (_HasGarmentMesh > 0.5 && vertexColor.g > 0.12) return positionOS;
    if (bodyMap1.y < 0.095) return positionOS;

    float3 kp = bodyMap1.xyz;
    kp.z -= _HeadParams.y - (-0.012);
    float ax = abs(kp.x);
    float front = smoothstep(-0.025, 0.035, kp.z);

    // 1. Jaw squareness / width (+-4.2 mm along cheek/jaw normal, strictly below ears & hairline)
    float jawM = front * smoothstep(0.022, 0.052, ax) * smoothstep(0.088, 0.068, ax)
               * smoothstep(0.105, 0.132, kp.y) * smoothstep(0.188, 0.162, kp.y);
    // 2. Zygomatic / cheekbone prominence (+-3.4 mm)
    float cheekM = front * smoothstep(0.026, 0.048, ax) * smoothstep(0.082, 0.062, ax)
                 * smoothstep(0.175, 0.198, kp.y) * smoothstep(0.228, 0.210, kp.y);
    // 3. Brow ridge & chin projection (+-3.0 mm)
    float browM = smoothstep(0.030, 0.065, kp.z) * smoothstep(0.060, 0.028, ax)
                * smoothstep(0.226, 0.238, kp.y) * smoothstep(0.258, 0.244, kp.y);
    float chinM = smoothstep(0.020, 0.055, kp.z) * smoothstep(0.036, 0.012, ax)
                * smoothstep(0.108, 0.124, kp.y) * smoothstep(0.150, 0.134, kp.y);
    // 4. Nasal bridge & lip volume (+-2.2 mm)
    float noseM = smoothstep(0.050, 0.078, kp.z) * smoothstep(0.024, 0.008, ax)
                * smoothstep(0.178, 0.192, kp.y) * smoothstep(0.230, 0.216, kp.y);
    float lipM  = smoothstep(0.045, 0.072, kp.z) * smoothstep(0.028, 0.012, ax)
                * smoothstep(0.148, 0.158, kp.y) * smoothstep(0.172, 0.164, kp.y);

    float disp = _FaceMorph.x * jawM * 0.0042
               + _FaceMorph.y * cheekM * 0.0034
               + _FaceMorph.z * (browM + chinM) * 0.0030
               + _FaceMorph.w * (noseM + lipM * 0.75) * 0.0022;
    return positionOS + SafeNormalize(normalOS) * disp;
}

// Shared built-in URP samplers (sampler_LinearClamp / sampler_LinearRepeat from Core.hlsl) keep OpenFifa/Kit
// strictly under the 16-sampler ps_4_0/5_0/Metal ceiling even with _LIGHT_COOKIES + _SCREEN_SPACE_OCCLUSION.
TEXTURE2D(_NameNumberTex);
TEXTURE2D(_CrestTex);
TEXTURE2D(_SponsorTex);
TEXTURE2D(_KitAlbedo);
TEXTURE2D(_KitNormal);
TEXTURE2D(_KitMask);
TEXTURE2D(_ClothNormalMap);
TEXTURE2D(_ClothAOMap);
TEXTURE2D(_ClothKnitTile);
TEXTURE2D(_FaceDetailNormal);
TEXTURE2D(_FaceDetailMask);
TEXTURE2D(_FaceMicroTile);
TEXTURE2D(_FaceIrisBrowTex);
TEXTURE2D(_FaceAlbedoOverride);

#if defined(_TINY_NEDO_CLOTH)
StructuredBuffer<float4> _TinyNedoPositions;
StructuredBuffer<float4> _TinyNedoNormals;
#endif

#endif // OPENFIFA_KIT_INPUT_INCLUDED
