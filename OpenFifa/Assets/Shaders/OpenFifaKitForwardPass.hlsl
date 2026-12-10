#ifndef OPENFIFA_KIT_FORWARD_PASS_INCLUDED
#define OPENFIFA_KIT_FORWARD_PASS_INCLUDED

// UniversalForward pass for OpenFifa/Kit. Structure mirrors URP 17 LitForwardPass.hlsl so all
// URP lighting features (shadows, additional lights, Forward+/cluster loop, SSAO, fog,
// reflection probes, light layers) behave like Lit. The fabric sheen lobe is added on top.

#include "OpenFifaKitSurface.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#if defined(LOD_FADE_CROSSFADE)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
#endif

struct KitAttributes
{
    float4 positionOS : POSITION;
    float3 normalOS   : NORMAL;
    float4 tangentOS  : TANGENT;
    float2 texcoord   : TEXCOORD0;
    float4 bodyMap0   : TEXCOORD2;   // skinned body map: armT, legT, armWeight, legWeight
    float4 bodyMap1   : TEXCOORD3;   // skinned body map: rest-pose kit-space position, w = baked
    half4  color      : COLOR;       // 3D NeDO garment channels: R=pin, G=garmentID, B=AO, A=exterior
    uint   vertexID   : SV_VertexID;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct KitVaryings
{
    float2 uv                : TEXCOORD0;
    float3 positionWS        : TEXCOORD1;
    float3 normalWS          : TEXCOORD2;
    half4  tangentWS         : TEXCOORD3;   // xyz tangent, w sign
#ifdef _ADDITIONAL_LIGHTS_VERTEX
    half4  fogFactorAndVertexLight : TEXCOORD4;
#else
    half   fogFactor         : TEXCOORD4;
#endif
#if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
    float4 shadowCoord       : TEXCOORD5;
#endif
    float3 positionOS        : TEXCOORD6;
    float3 normalOS          : TEXCOORD7;
    DECLARE_LIGHTMAP_OR_SH(staticLightmapUV, vertexSH, 8);
#ifdef USE_APV_PROBE_OCCLUSION
    float4 probeOcclusion    : TEXCOORD9;
#endif
    float4 bodyMap0          : TEXCOORD10;
    float4 bodyMap1          : TEXCOORD11;
    half4  color             : COLOR;
    float4 positionCS        : SV_POSITION;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

KitVaryings KitForwardVertex(KitAttributes input)
{
    KitVaryings output = (KitVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    float3 morphedOS = ApplyFaceMorphOS(input.positionOS.xyz, input.normalOS, input.bodyMap1, input.color);
    VertexPositionInputs vertexInput = GetVertexPositionInputs(morphedOS);
    VertexNormalInputs normalInput = GetVertexNormalInputs(input.normalOS, input.tangentOS);

#if defined(_TINY_NEDO_CLOTH)
    float4 nedoPos = _TinyNedoPositions[input.vertexID];
    if (nedoPos.w > 0.5)
    {
        vertexInput.positionWS = nedoPos.xyz;
        vertexInput.positionVS = TransformWorldToView(nedoPos.xyz);
        vertexInput.positionCS = TransformWorldToHClip(nedoPos.xyz);
        float4 nedoNrm = _TinyNedoNormals[input.vertexID];
        if (dot(nedoNrm.xyz, nedoNrm.xyz) > 1e-6)
        {
            normalInput.normalWS = normalize(nedoNrm.xyz);
        }
    }
#endif

    half fogFactor = 0;
#if !defined(_FOG_FRAGMENT)
    fogFactor = ComputeFogFactor(vertexInput.positionCS.z);
#endif

    output.uv = input.texcoord;
    output.positionWS = vertexInput.positionWS;
    output.normalWS = normalInput.normalWS;
    real sign = input.tangentOS.w * GetOddNegativeScale();
    output.tangentWS = half4(normalInput.tangentWS.xyz, sign);
    output.positionOS = input.positionOS.xyz;
    output.normalOS = input.normalOS;
    output.bodyMap0 = input.bodyMap0;
    output.bodyMap1 = input.bodyMap1;
    output.color = input.color;

    OUTPUT_SH4(vertexInput.positionWS, output.normalWS.xyz, GetWorldSpaceNormalizeViewDir(vertexInput.positionWS), output.vertexSH, output.probeOcclusion);

#ifdef _ADDITIONAL_LIGHTS_VERTEX
    half3 vertexLight = VertexLighting(vertexInput.positionWS, normalInput.normalWS);
    output.fogFactorAndVertexLight = half4(fogFactor, vertexLight);
#else
    output.fogFactor = fogFactor;
#endif

#if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
    output.shadowCoord = GetShadowCoord(vertexInput);
#endif

    output.positionCS = vertexInput.positionCS;
    return output;
}

// Charlie sheen distribution (Estevez & Kulla 2017) with the Neubelt visibility approximation.
half3 KitSheenLobe(half3 sheenColor, half roughness, half3 N, half3 V, half3 L, half3 lightColor)
{
    half3 H = SafeNormalize(L + V);
    half NdotL = saturate(dot(N, L));
    half NdotV = saturate(dot(N, V));
    half NdotH = saturate(dot(N, H));
    half invR = 1.0 / max(roughness, 0.07);
    half sin2h = max(1.0 - NdotH * NdotH, 0.0078125);
    half D = (2.0 + invR) * pow(sin2h, invR * 0.5) * INV_TWO_PI;
    half Vis = 1.0 / max(4.0 * (NdotL + NdotV - NdotL * NdotV), 0.02);
    return sheenColor * min(D * Vis * NdotL, 2.5) * lightColor;
}

void KitForwardFragment(
    KitVaryings input
    , out half4 outColor : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

#ifdef LOD_FADE_CROSSFADE
    LODFadeCrossFade(input.positionCS);
#endif

    float3 normalOS = SafeNormalize(input.normalOS);
    KitSpace kit = KitComputeSpace(input.positionOS, normalOS, input.uv, input.bodyMap0, input.bodyMap1, input.color);
    KitSurface surf = KitBuildSurface(kit);

    // --- Normal: geometric -> knit / NeDO cloth / licensed detail -> heat-press bevel -------
    // Guard every Gram-Schmidt orthogonalization against collinear tangents (fixes NaN bloom orbs on shorts seams!)
    float3 geomNormalWS = SafeNormalize(input.normalWS);
    float3 tangentWS;
    float3 bitangentWS;
    if (kit.isObjectMode > 0.5)
    {
        float3 rawT = TransformObjectToWorldDir(kit.knitTangentOS);
        float3 orthoT = rawT - geomNormalWS * dot(geomNormalWS, rawT);
        tangentWS = dot(orthoT, orthoT) > 1e-5 ? normalize(orthoT) : float3(1.0, 0.0, 0.0);
        bitangentWS = cross(geomNormalWS, tangentWS);
    }
    else if (kit.isSkinned > 0.5 && surf.useMeshTangent < 0.5)
    {
        // Knit runs around the body: horizontal tangent from the world normal (no reliance on mesh UVs).
        float3 t = cross(float3(0.0, 1.0, 0.0), geomNormalWS);
        tangentWS = dot(t, t) > 1e-5 ? normalize(t) : float3(1.0, 0.0, 0.0);
        bitangentWS = cross(geomNormalWS, tangentWS);
    }
    else
    {
        float3 rawT = input.tangentWS.xyz;
        float3 orthoT = rawT - geomNormalWS * dot(geomNormalWS, rawT);
        if (dot(orthoT, orthoT) > 1e-5)
        {
            tangentWS = normalize(orthoT);
            bitangentWS = input.tangentWS.w * cross(geomNormalWS, tangentWS);
        }
        else
        {
            float3 t = cross(float3(0.0, 1.0, 0.0), geomNormalWS);
            tangentWS = dot(t, t) > 1e-5 ? normalize(t) : float3(1.0, 0.0, 0.0);
            bitangentWS = cross(geomNormalWS, tangentWS);
        }
    }
    half3x3 tangentToWorld = half3x3(tangentWS, bitangentWS, geomNormalWS);
    float3 normalWS = SafeNormalize(TransformTangentToWorld(surf.normalTS, tangentToWorld));
    normalWS = KitPerturbNormalByHeight(normalWS, input.positionWS, surf.printHeight);
    normalWS = SafeNormalize(normalWS);

    // --- URP InputData (as LitForwardPass) --------------------------------------------------
    InputData inputData = (InputData)0;
    inputData.positionWS = input.positionWS;
    inputData.positionCS = input.positionCS;
    inputData.normalWS = normalWS;
    inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
#if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
    inputData.shadowCoord = input.shadowCoord;
#elif defined(MAIN_LIGHT_CALCULATE_SHADOWS)
    inputData.shadowCoord = TransformWorldToShadowCoord(inputData.positionWS);
#else
    inputData.shadowCoord = float4(0, 0, 0, 0);
#endif
#ifdef _ADDITIONAL_LIGHTS_VERTEX
    inputData.fogCoord = InitializeInputDataFog(float4(input.positionWS, 1.0), input.fogFactorAndVertexLight.x);
    inputData.vertexLighting = input.fogFactorAndVertexLight.yzw;
#else
    inputData.fogCoord = InitializeInputDataFog(float4(input.positionWS, 1.0), input.fogFactor);
#endif
    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
    // Players are dynamic: light probes / ambient SH only, no lightmaps.
    inputData.bakedGI = SAMPLE_GI(0, input.vertexSH, inputData.normalWS);
    inputData.shadowMask = SAMPLE_SHADOWMASK(0);

    // --- Fabric BRDF inputs: dielectric, soft, low specular -------------------------------
    SurfaceData surfaceData = (SurfaceData)0;
    surfaceData.albedo = surf.albedo;
    surfaceData.metallic = 0.0;
    surfaceData.specular = half3(0.0, 0.0, 0.0);
    surfaceData.smoothness = surf.smoothness;
    surfaceData.occlusion = surf.occlusion;
    surfaceData.normalTS = half3(0, 0, 1);
    surfaceData.emission = 0;
    surfaceData.alpha = 1.0;

    half4 color = UniversalFragmentPBR(inputData, surfaceData);

    // --- Skin: Pre-integrated-style RGB channel-separated warm Subsurface Scattering (ZERO double-specular plastic glare!) ---
    if (surf.skinMask > 0.001 && _SkinWrap > 0.001)
    {
        Light skinLight = GetMainLight(inputData.shadowCoord, inputData.positionWS, inputData.shadowMask);
        half ndl = dot(inputData.normalWS, skinLight.direction);
        half sssScale = lerp(0.70, 1.45, surf.sssWeight);
        // Channel-separated RGB wrap diffuse: Red scatters deepest through dermal blood, Blue stays sharpest!
        half3 rgbWrap = saturate(half3(0.58, 0.28, 0.13) * (_SkinWrap * 1.8 * sssScale));
        half3 wrapDiff = saturate((ndl + rgbWrap) / (1.0 + rgbWrap));
        half3 extraSSS = max(wrapDiff - saturate(ndl), 0.0);
        // Warm crimson-amber hemoglobin bleed across the light terminator (prevents chalky grey shadows on light skin!)
        half terminatorBand = exp(-abs(ndl + 0.08) * 5.2) * surf.sssWeight * 0.22;
        half3 lightCol = skinLight.color * skinLight.distanceAttenuation * lerp(0.55, 1.0, skinLight.shadowAttenuation);
        color.rgb += surf.albedo * lightCol * (extraSSS * half3(1.0, 0.56, 0.36) + terminatorBand * half3(1.0, 0.32, 0.16)) * surf.skinMask;

        // Delicate, energy-conserving secondary micro-sebum lobe + soft rim (UniversalFragmentPBR already handles primary GGX!)
        half3 V = inputData.viewDirectionWS;
        half3 H = SafeNormalize(skinLight.direction + V);
        half ndh = saturate(dot(inputData.normalWS, H));
        half oilMask = saturate((surf.smoothness - 0.28) * 3.0 + surf.lipWetMask * 0.65);
        half specMicro = pow(ndh, 72.0) * (0.025 + 0.055 * oilMask) * saturate(ndl * 4.0);
        half fres = pow(1.0 - saturate(dot(inputData.normalWS, V)), 3.6);
        half backTrans = pow(saturate(dot(V, -skinLight.direction)), 3.2) * surf.sssWeight * 0.30;
        half3 specLight = skinLight.color * skinLight.distanceAttenuation * skinLight.shadowAttenuation;
        half3 skinAdd = specLight * specMicro
                      + lightCol * surf.albedo * half3(1.0, 0.34, 0.18) * backTrans
                      + inputData.bakedGI * surf.occlusion * (0.07 * fres);
        color.rgb += skinAdd * surf.skinMask;
    }

    // --- Photoreal Wet Corneal Clearcoat & Dual Stadium Catchlights on Eyes ---
    if (surf.eyeWetMask > 0.001)
    {
        Light eyeLight = GetMainLight(inputData.shadowCoord, inputData.positionWS, inputData.shadowMask);
        half3 V = inputData.viewDirectionWS;
        half3 N = geomNormalWS; // smooth wet corneal dome (zero skin pore bump!)
        half3 H1 = SafeNormalize(eyeLight.direction + V);
        half3 L2 = SafeNormalize(half3(-eyeLight.direction.x * 0.65 + 0.35, 0.80, eyeLight.direction.z * 0.5 + 0.48));
        half3 H2 = SafeNormalize(L2 + V);
        half catch1 = pow(saturate(dot(N, H1)), 360.0) * 2.4;
        half catch2 = pow(saturate(dot(N, H2)), 220.0) * 0.90;
        half wetEnv = pow(1.0 - saturate(dot(N, V)), 3.5) * 0.20;
        color.rgb += (eyeLight.color * catch1 + half3(0.88, 0.94, 1.0) * catch2 + inputData.bakedGI * wetEnv) * surf.eyeWetMask;
    }

    // --- Sheen: soft grazing highlight of polyester knit -----------------------------------
    half sheenAmount = _SheenStrength * surf.sheenMask;
    if (sheenAmount > 0.001)
    {
        half3 sheenColor = _SheenColor.rgb * lerp(half3(1, 1, 1), surf.albedo, 0.5) * sheenAmount;
        half3 V = inputData.viewDirectionWS;
        half3 N = inputData.normalWS;

        Light mainLight = GetMainLight(inputData.shadowCoord, inputData.positionWS, inputData.shadowMask);
        half3 mainColor = mainLight.color * (mainLight.distanceAttenuation * mainLight.shadowAttenuation);
        half3 sheen = KitSheenLobe(sheenColor, _SheenRoughness, N, V, mainLight.direction, mainColor);

        // Ambient sheen: rim brightening from the sky / probes.
        half fresnel = pow(1.0 - saturate(dot(N, V)), 4.0);
        sheen += sheenColor * fresnel * inputData.bakedGI * surf.occlusion;

        color.rgb += sheen;
    }

    color.rgb = MixFog(color.rgb, inputData.fogCoord);
    // Final NaN/Inf sanitizer + HDR headroom clamp so URP Bloom can NEVER explode a grazing pixel into a white sun-orb.
    if (any(isnan(color.rgb) || isinf(color.rgb))) color.rgb = surf.albedo * 0.25;
    color.rgb = clamp(color.rgb, 0.0, 5.5);
    color.a = 1.0;
    outColor = color;

#ifdef _WRITE_RENDERING_LAYERS
    outRenderingLayers = EncodeMeshRenderingLayer();
#endif
}

#endif // OPENFIFA_KIT_FORWARD_PASS_INCLUDED
