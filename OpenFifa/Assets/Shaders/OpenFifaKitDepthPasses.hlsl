#ifndef OPENFIFA_KIT_DEPTH_PASSES_INCLUDED
#define OPENFIFA_KIT_DEPTH_PASSES_INCLUDED

// ShadowCaster, DepthOnly and DepthNormals for OpenFifa/Kit.
// Mirrors URP 17 Lit (ShadowCasterPass.hlsl / DepthOnlyPass.hlsl / LitDepthNormalsPass.hlsl)
// minus alpha test, which kits never need.

#include "OpenFifaKitInput.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
#if defined(LOD_FADE_CROSSFADE)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
#endif

struct KitDepthAttributes
{
    float4 positionOS : POSITION;
    float3 normalOS   : NORMAL;
    float4 bodyMap1   : TEXCOORD3;
    half4  color      : COLOR;
    uint   vertexID   : SV_VertexID;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct KitDepthVaryings
{
    float4 positionCS : SV_POSITION;
    float3 normalWS   : TEXCOORD0;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

// ---------------------------------------------------------------- ShadowCaster
float3 _LightDirection;
float3 _LightPosition;

KitDepthVaryings KitShadowPassVertex(KitDepthAttributes input)
{
    KitDepthVaryings output = (KitDepthVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);

    float3 morphedOS = ApplyFaceMorphOS(input.positionOS.xyz, input.normalOS, input.bodyMap1, input.color);
    float3 positionWS = TransformObjectToWorld(morphedOS);
    float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
#if defined(_TINY_NEDO_CLOTH)
    float4 nedoPos = _TinyNedoPositions[input.vertexID];
    if (nedoPos.w > 0.5)
    {
        positionWS = nedoPos.xyz;
        float4 nedoNrm = _TinyNedoNormals[input.vertexID];
        if (dot(nedoNrm.xyz, nedoNrm.xyz) > 1e-6) normalWS = normalize(nedoNrm.xyz);
    }
#endif

#if _CASTING_PUNCTUAL_LIGHT_SHADOW
    float3 lightDirectionWS = normalize(_LightPosition - positionWS);
#else
    float3 lightDirectionWS = _LightDirection;
#endif

    float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS));
    output.positionCS = ApplyShadowClamping(positionCS);
    output.normalWS = normalWS;
    return output;
}

half4 KitShadowPassFragment(KitDepthVaryings input) : SV_TARGET
{
    UNITY_SETUP_INSTANCE_ID(input);
#if defined(LOD_FADE_CROSSFADE)
    LODFadeCrossFade(input.positionCS);
#endif
    return 0;
}

// ---------------------------------------------------------------- DepthOnly / DepthNormals
KitDepthVaryings KitDepthVertex(KitDepthAttributes input)
{
    KitDepthVaryings output = (KitDepthVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    float3 morphedOS = ApplyFaceMorphOS(input.positionOS.xyz, input.normalOS, input.bodyMap1, input.color);
    float3 positionWS = TransformObjectToWorld(morphedOS);
    float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
#if defined(_TINY_NEDO_CLOTH)
    float4 nedoPos = _TinyNedoPositions[input.vertexID];
    if (nedoPos.w > 0.5)
    {
        positionWS = nedoPos.xyz;
        float4 nedoNrm = _TinyNedoNormals[input.vertexID];
        if (dot(nedoNrm.xyz, nedoNrm.xyz) > 1e-6) normalWS = normalize(nedoNrm.xyz);
    }
#endif
    output.positionCS = TransformWorldToHClip(positionWS);
    output.normalWS = normalWS;
    return output;
}

half KitDepthOnlyFragment(KitDepthVaryings input) : SV_TARGET
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
#if defined(LOD_FADE_CROSSFADE)
    LODFadeCrossFade(input.positionCS);
#endif
    return input.positionCS.z;
}

void KitDepthNormalsFragment(
    KitDepthVaryings input
    , out half4 outNormalWS : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
#if defined(LOD_FADE_CROSSFADE)
    LODFadeCrossFade(input.positionCS);
#endif

    // Geometric normal only: the knit micro-normal is far below SSAO resolution.
    float3 normalWS = NormalizeNormalPerPixel(input.normalWS);
#if defined(_GBUFFER_NORMALS_OCT)
    float2 octNormalWS = PackNormalOctQuadEncode(normalWS);
    float2 remappedOctNormalWS = saturate(octNormalWS * 0.5 + 0.5);
    half3 packedNormalWS = PackFloat2To888(remappedOctNormalWS);
    outNormalWS = half4(packedNormalWS, 0.0);
#else
    outNormalWS = half4(normalWS, 0.0);
#endif

#ifdef _WRITE_RENDERING_LAYERS
    outRenderingLayers = EncodeMeshRenderingLayer();
#endif
}

// ---------------------------------------------------------------- MotionVectors (tracks ApplyFaceMorphOS + _TINY_NEDO_CLOTH)
// Mirrors URP 17 ObjectMotionVectors.hlsl: skinned meshes get last frame's skinned position in TEXCOORD4
// (used when unity_MotionVectorsParams.x == 1), and the NDC delta is y-flipped on UV-starts-at-top APIs (Metal).
struct KitMVAttributes
{
    float4 positionOS  : POSITION;
    float3 normalOS    : NORMAL;
    float4 bodyMap1    : TEXCOORD3;
    float3 positionOld : TEXCOORD4;
    half4  color       : COLOR;
    uint   vertexID    : SV_VertexID;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct KitMVVaryings
{
    float4 positionCS : SV_POSITION;
    float4 curPosCS   : TEXCOORD0;
    float4 prevPosCS  : TEXCOORD1;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

KitMVVaryings KitMotionVectorVert(KitMVAttributes input)
{
    KitMVVaryings o = (KitMVVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, o);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

    float3 morphedOS = ApplyFaceMorphOS(input.positionOS.xyz, input.normalOS, input.bodyMap1, input.color);
    float3 prevOS = (unity_MotionVectorsParams.x == 1.0) ? input.positionOld : input.positionOS.xyz;
    float3 prevMorphedOS = ApplyFaceMorphOS(prevOS, input.normalOS, input.bodyMap1, input.color);
    float3 posWS = TransformObjectToWorld(morphedOS);
    float3 prevWS = mul(UNITY_PREV_MATRIX_M, float4(prevMorphedOS, 1.0)).xyz;
#if defined(_TINY_NEDO_CLOTH)
    // No previous-frame cloth buffer: simulated vertices report camera-only motion.
    float4 nedoPos = _TinyNedoPositions[input.vertexID];
    if (nedoPos.w > 0.5) { posWS = nedoPos.xyz; prevWS = posWS; }
#endif
    o.positionCS = TransformWorldToHClip(posWS);
    o.curPosCS = mul(_NonJitteredViewProjMatrix, float4(posWS, 1.0));
    o.prevPosCS = mul(_PrevViewProjMatrix, float4(prevWS, 1.0));
    return o;
}

half4 KitMotionVectorFrag(KitMVVaryings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
#if defined(LOD_FADE_CROSSFADE)
    LODFadeCrossFade(input.positionCS);
#endif
    // unity_MotionVectorsParams.y == 0 means "force no motion" (same contract as URP's CalcNdcMotionVectorFromCsPositions).
    if (unity_MotionVectorsParams.y == 0.0) return half4(0.0, 0.0, 0.0, 0.0);
    float2 curNdc = input.curPosCS.xy / input.curPosCS.w;
    float2 prevNdc = input.prevPosCS.xy / input.prevPosCS.w;
    float2 velocity = curNdc - prevNdc;
#if UNITY_UV_STARTS_AT_TOP
    velocity.y = -velocity.y;
#endif
    return half4(velocity * 0.5, 0.0, 0.0);
}

#endif // OPENFIFA_KIT_DEPTH_PASSES_INCLUDED
