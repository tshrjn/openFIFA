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
            // Re-orthogonalize tangentWS against live Tiny-NeDO fold normal so knit/crease normals track folds!
            float3 reT = normalInput.tangentWS.xyz - normalInput.normalWS * dot(normalInput.normalWS, normalInput.tangentWS.xyz);
            if (dot(reT, reT) > 1e-5) normalInput.tangentWS = normalize(reT);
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

    // Fetch MainLight ONCE and share across Skin SSS, Wet Corneal Eyes, and Fabric Sheen (saves 2x-3x shadow PCF taps on iPad!).
    half sheenAmount = _SheenStrength * surf.sheenMask;
    bool needCustomLight = (surf.skinMask > 0.001 && _SkinWrap > 0.001) || (surf.eyeWetMask > 0.001) || (sheenAmount > 0.001);
    Light mainLight = (Light)0;
    if (needCustomLight)
    {
        mainLight = GetMainLight(inputData.shadowCoord, inputData.positionWS, inputData.shadowMask);
    }

    // --- Skin: RGB Channel-Separated Warm SSS + Dual-Lobe Dermal Sebum Pore Glints + Stadium Rim Kick ---
    if (surf.skinMask > 0.001 && _SkinWrap > 0.001)
    {
        half ndl = dot(inputData.normalWS, mainLight.direction);
        half sssScale = lerp(0.75, 1.48, surf.sssWeight);
        half3 rgbWrap = saturate(half3(0.60, 0.30, 0.14) * (_SkinWrap * 1.85 * sssScale));
        half3 wrapDiff = saturate((ndl + rgbWrap) / (1.0 + rgbWrap));
        half3 extraSSS = max(wrapDiff - saturate(ndl), 0.0);
        half terminatorBand = exp(-abs(ndl + 0.08) * 5.0) * surf.sssWeight * 0.24;
        half3 lightCol = mainLight.color * mainLight.distanceAttenuation * lerp(0.58, 1.0, mainLight.shadowAttenuation);
        color.rgb += surf.albedo * lightCol * (extraSSS * half3(1.0, 0.58, 0.38) + terminatorBand * half3(1.0, 0.34, 0.17)) * surf.skinMask;

        // Dual-lobe dermal sebum pore micro-glints (broad dermal base + crisp oily T-zone pore specular!)
        half3 V = inputData.viewDirectionWS;
        half3 H = SafeNormalize(mainLight.direction + V);
        half ndh = saturate(dot(inputData.normalWS, H));
        half oilMask = saturate((surf.smoothness - 0.28) * 3.2 + surf.lipWetMask * 0.85);
        half specPore = pow(ndh, 110.0) * (0.04 + 0.14 * oilMask) * saturate(ndl * 3.5 + 0.15);
        half specLip = pow(ndh, 48.0) * 0.12 * surf.lipWetMask * saturate(ndl * 3.0 + 0.2);
        half fres = pow(1.0 - saturate(dot(inputData.normalWS, V)), 3.2);
        half backTrans = pow(saturate(dot(V, -mainLight.direction)), 3.0) * surf.sssWeight * 0.34;
        // Cool stadium floodlight back-rim kick (gives dark-skinned backlit faces crisp EA FC rim separation!)
        half3 rimDir = SafeNormalize(half3(-mainLight.direction.x, 0.55, -mainLight.direction.z));
        half rimNdl = saturate(dot(inputData.normalWS, rimDir) * 0.6 + 0.4);
        half3 stadiumRim = half3(0.32, 0.38, 0.48) * fres * rimNdl * (0.28 + 0.22 * oilMask);
        half3 specLight = mainLight.color * mainLight.distanceAttenuation * mainLight.shadowAttenuation;
        half3 skinAdd = specLight * (specPore + specLip)
                      + lightCol * surf.albedo * half3(1.0, 0.36, 0.20) * backTrans
                      + inputData.bakedGI * surf.occlusion * (0.09 * fres)
                      + stadiumRim;
        color.rgb += skinAdd * surf.skinMask;
    }

    // --- Photoreal Smooth Spherical Corneal Dome Clearcoat & Dual Stadium Catchlights on Eyes ---
    if (surf.eyeWetMask > 0.001)
    {
        half3 V = inputData.viewDirectionWS;
        // Analytical smooth spherical cornea dome normal -> crisp ROUND lifelike eye catchlights!
        half3 N = SafeNormalize(TransformTangentToWorld(surf.eyeDomeTS, tangentToWorld));
        half3 H1 = SafeNormalize(mainLight.direction + V);
        half3 L2 = SafeNormalize(half3(-mainLight.direction.x * 0.60 + 0.40, 0.78, mainLight.direction.z * 0.45 + 0.52));
        half3 H2 = SafeNormalize(L2 + V);
        half catch1 = pow(saturate(dot(N, H1)), 420.0) * 2.8;
        half catch2 = pow(saturate(dot(N, H2)), 240.0) * 1.10;
        half wetEnv = pow(1.0 - saturate(dot(N, V)), 3.2) * 0.26;
        color.rgb += (mainLight.color * catch1 + half3(0.90, 0.95, 1.0) * catch2 + inputData.bakedGI * wetEnv) * surf.eyeWetMask;
    }

    // --- Sheen: soft grazing highlight of polyester knit + subtle stadium rim separation ---
    if (sheenAmount > 0.001)
    {
        half3 sheenColor = _SheenColor.rgb * lerp(half3(1, 1, 1), surf.albedo, 0.5) * sheenAmount;
        half3 V = inputData.viewDirectionWS;
        half3 N = inputData.normalWS;

        half3 mainColor = mainLight.color * (mainLight.distanceAttenuation * mainLight.shadowAttenuation);
        half3 sheen = KitSheenLobe(sheenColor, _SheenRoughness, N, V, mainLight.direction, mainColor);

        // Ambient sheen + cool stadium rim brightening so navy/dark kits keep clear silhouette depth
        half fresnel = pow(1.0 - saturate(dot(N, V)), 3.8);
        sheen += sheenColor * fresnel * (inputData.bakedGI + half3(0.14, 0.17, 0.22)) * surf.occlusion;

        color.rgb += sheen;
    }

    color.rgb = MixFog(color.rgb, inputData.fogCoord);
    // Fast-math-safe finite guard + HDR headroom clamp (zero isnan() compiler warnings, zero URP Bloom explosions!).
    bool finite = all(color.rgb >= 0.0 && color.rgb <= 1e5);
    color.rgb = finite ? min(color.rgb, 5.5) : (surf.albedo * 0.25);
    color.a = 1.0;
    outColor = color;

#ifdef _WRITE_RENDERING_LAYERS
    outRenderingLayers = EncodeMeshRenderingLayer();
#endif
}

#endif // OPENFIFA_KIT_FORWARD_PASS_INCLUDED
