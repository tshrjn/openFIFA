// Custom URP 17 PBR broadcast grass turf shader (Unity 6.3 / URP 17.3).
//
// Features:
// - Samples TurfTextures procedural base map (RGB albedo + A smoothness), base normal (mow lean + undulation),
//   tiling detail albedo and detail normal.
// - Anti-aliased world-space procedural grass micro-relief (4 cm blade clusters faded smoothly by pixel footprint,
//   25 cm warm-olive/deep-emerald tuft variation, 4.5 m stadium field variation) + micro-normal relief & mow lean.
// - Full URP 17 PBR lighting (4-cascade shadows, additional floodlight spot lights, Forward+/cluster loop, SSAO, fog).
// - Backlit grass blade subsurface scattering & velvet grazing sheen.
// - Physical rain wetness & procedural puddle darkening/flattening/reflections driven by _Wetness (0..1).
// - SRP Batcher compatible (all non-texture properties inside UnityPerMaterial CBUFFER across all passes).
Shader "OpenFifa/Turf"
{
    Properties
    {
        [MainTexture] _BaseMap ("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor ("Base Color", Color) = (0.985, 1, 0.985, 1)
        [Normal] _BumpMap ("Normal Map", 2D) = "bump" {}
        _BumpScale ("Normal Scale", Float) = 1
        _DetailAlbedoMap ("Detail Albedo", 2D) = "gray" {}
        [Normal] _DetailNormalMap ("Detail Normal", 2D) = "bump" {}
        [Normal] _BladeNormalMap ("Close-up Blade Normal", 2D) = "bump" {}
        _BladeNormalScale ("Close-up Blade Normal Scale (0 = off)", Float) = 0
        _DetailAlbedoMapScale ("Detail Albedo Scale", Float) = 1.25
        _DetailNormalMapScale ("Detail Normal Scale", Float) = 0.85
        _Smoothness ("Smoothness", Range(0, 1)) = 1
        _Metallic ("Metallic", Range(0, 1)) = 0
        _Wetness ("Wetness", Range(0, 1)) = 0
        _MowSheenStrength ("Mow Sheen Strength", Range(0, 1)) = 0.35
        _SubsurfaceStrength ("Blade Subsurface", Range(0, 1)) = 0.42
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Geometry"
            "UniversalMaterialType" = "Lit"
            "IgnoreProjector" = "True"
        }
        LOD 300

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            float4 _BumpMap_ST;
            float4 _DetailAlbedoMap_ST;
            float4 _DetailNormalMap_ST;
            float4 _BladeNormalMap_ST;
            half4 _BaseColor;
            half _BumpScale;
            half _DetailAlbedoMapScale;
            half _DetailNormalMapScale;
            half _BladeNormalScale;
            half _Smoothness;
            half _Metallic;
            half _Wetness;
            half _MowSheenStrength;
            half _SubsurfaceStrength;
        CBUFFER_END

        TEXTURE2D(_BaseMap);          SAMPLER(sampler_BaseMap);
        TEXTURE2D(_BumpMap);          SAMPLER(sampler_BumpMap);
        TEXTURE2D(_DetailAlbedoMap);  SAMPLER(sampler_DetailAlbedoMap);
        TEXTURE2D(_DetailNormalMap);  SAMPLER(sampler_DetailNormalMap);
        TEXTURE2D(_BladeNormalMap);   SAMPLER(sampler_BladeNormalMap);
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex TurfForwardVertex
            #pragma fragment TurfForwardFragment

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"

            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #pragma multi_compile_instancing
            #pragma instancing_options renderinglayer

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/CommonMaterial.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #if defined(LOD_FADE_CROSSFADE)
                #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
            #endif

            struct TurfAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 tangentOS  : TANGENT;
                float2 texcoord   : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct TurfVaryings
            {
                float2 uv                : TEXCOORD0;
                float3 positionWS        : TEXCOORD1;
                float3 normalWS          : TEXCOORD2;
                half4  tangentWS         : TEXCOORD3;
            #ifdef _ADDITIONAL_LIGHTS_VERTEX
                half4  fogFactorAndVertexLight : TEXCOORD4;
            #else
                half   fogFactor         : TEXCOORD4;
            #endif
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                float4 shadowCoord       : TEXCOORD5;
            #endif
                DECLARE_LIGHTMAP_OR_SH(staticLightmapUV, vertexSH, 6);
            #ifdef USE_APV_PROBE_OCCLUSION
                float4 probeOcclusion    : TEXCOORD7;
            #endif
                float4 positionCS        : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            float TurfHash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float TurfValueNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = TurfHash21(i);
                float b = TurfHash21(i + float2(1.0, 0.0));
                float c = TurfHash21(i + float2(0.0, 1.0));
                float d = TurfHash21(i + float2(1.0, 1.0));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            TurfVaryings TurfForwardVertex(TurfAttributes input)
            {
                TurfVaryings output = (TurfVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                VertexPositionInputs vertexInput = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs normalInput = GetVertexNormalInputs(input.normalOS, input.tangentOS);

                half fogFactor = 0;
            #if !defined(_FOG_FRAGMENT)
                fogFactor = ComputeFogFactor(vertexInput.positionCS.z);
            #endif

                output.uv = input.texcoord;
                output.positionWS = vertexInput.positionWS;
                output.normalWS = normalInput.normalWS;
                real sign = input.tangentOS.w * GetOddNegativeScale();
                output.tangentWS = half4(normalInput.tangentWS.xyz, sign);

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

            void TurfForwardFragment(
                TurfVaryings input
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

                float2 baseUV = TRANSFORM_TEX(input.uv, _BaseMap);
                float2 bumpUV = TRANSFORM_TEX(input.uv, _BumpMap);
                float2 detailUV = TRANSFORM_TEX(input.uv, _DetailAlbedoMap);

                half4 baseSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, baseUV);
                half3 baseAlbedo = baseSample.rgb * _BaseColor.rgb;
                half3 baseNormalTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, bumpUV), _BumpScale);

                // Amplify mow-stripe normal lean for directional view-dependent grass sheen
                baseNormalTS.xy *= (1.0 + _MowSheenStrength * 0.9);
                baseNormalTS = normalize(baseNormalTS);

                half3 detailAlbedo = SAMPLE_TEXTURE2D(_DetailAlbedoMap, sampler_DetailAlbedoMap, detailUV).rgb;
                half3 detailMod = half(2.0) * detailAlbedo * _DetailAlbedoMapScale - _DetailAlbedoMapScale + half(1.0);
                half3 detailNormalTS = normalize(UnpackNormalScale(SAMPLE_TEXTURE2D(_DetailNormalMap, sampler_DetailNormalMap, detailUV), _DetailNormalMapScale));

                // World-space anti-aliased multi-scale grass micro-relief
                float2 posXZ = input.positionWS.xz;
                float footprint = fwidth(posXZ.x) + fwidth(posXZ.y);
                float bladeFade = 1.0 - smoothstep(0.03, 0.25, footprint);

                // Close-ups only: the Cycles-baked blade normal is added on top of the detail normal, never in place of
                // it: the 2-4 mm blades average out as pixels grow, so replacing would flatten the grass. footprint sums
                // x and z, so for square pixels the fade runs from about 10 mm to 3 mm per pixel.
                UNITY_BRANCH
                if (_BladeNormalScale > 0.0)
                {
                    float2 bladeUV = TRANSFORM_TEX(input.uv, _BladeNormalMap);
                    half3 bladeNormalTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_BladeNormalMap, sampler_BladeNormalMap, bladeUV), _BladeNormalScale);
                    half closeUp = half(1.0 - smoothstep(0.006, 0.02, footprint));
                    detailNormalTS = BlendNormalRNM(detailNormalTS, normalize(lerp(half3(0, 0, 1), bladeNormalTS, closeUp)));
                }
                half3 normalTS = BlendNormalRNM(baseNormalTS, detailNormalTS);

                float blade = TurfValueNoise(posXZ * 26.0);
                float bladeDx = TurfValueNoise((posXZ + float2(0.015, 0.0)) * 26.0) - blade;
                float bladeDz = TurfValueNoise((posXZ + float2(0.0, 0.015)) * 26.0) - blade;
                float tuft = TurfValueNoise(posXZ * 3.8 + float2(11.3, 7.1));
                float patchVar = TurfValueNoise(posXZ * 0.22 + float2(3.7, 19.4));

                // Organic grass colour variation: 25 cm tuft tint (±5% warm-olive vs deep emerald) + 4.5 m field patch + 4 cm blade relief
                half3 tuftTint = lerp(half3(0.955, 1.015, 1.045), half3(1.045, 0.985, 0.955), (half)tuft);
                half patchShade = lerp(half(0.96), half(1.04), (half)patchVar);
                half bladeContrast = half(1.0) + ((half)blade - half(0.5)) * half(0.14) * (half)bladeFade;
                half3 albedo = baseAlbedo * detailMod * tuftTint * patchShade * bladeContrast;

                // Tangent-space to world-space normal + anti-aliased procedural blade micro-normal tilt
                float3 geomNormalWS = normalize(input.normalWS);
                float3 tangentWS = normalize(input.tangentWS.xyz);
                float3 bitangentWS = input.tangentWS.w * cross(geomNormalWS, tangentWS);
                float3 normalWS = TransformTangentToWorld(normalTS, half3x3(tangentWS, bitangentWS, geomNormalWS));
                normalWS += float3(-bladeDx, 0.0, -bladeDz) * (bladeFade * 1.15);
                normalWS = NormalizeNormalPerPixel(normalWS);

                // Physical rain wetness & procedural puddle reflections
                half wet = saturate(_Wetness);
                float p1 = TurfValueNoise(posXZ * 0.16 + float2(2.3, 8.9));
                float p2 = TurfValueNoise(posXZ * 0.39 + float2(14.1, 4.7));
                float puddleMask = p1 * 0.72 + p2 * 0.28;
                half puddleFactor = smoothstep(half(0.54) - half(0.18) * wet, half(0.80) - half(0.18) * wet, (half)puddleMask)
                                  * smoothstep(half(0.15), half(0.75), wet);

                albedo *= lerp(half(1.0), half(0.84), wet * (half(0.55) + half(0.45) * (half)puddleMask));
                albedo *= lerp(half(1.0), half(0.64), puddleFactor);

                half baseSmoothness = saturate(baseSample.a * _Smoothness);
                half wetGrassSmooth = lerp(baseSmoothness, max(baseSmoothness, half(0.54)), wet * half(0.72));
                half puddleSmooth = lerp(half(0.68), half(0.90), (half)puddleMask);
                half smoothness = lerp(wetGrassSmooth, puddleSmooth, puddleFactor);

                normalWS = normalize(lerp(normalWS, float3(0.0, 1.0, 0.0), (float)puddleFactor * 0.92));

                // URP InputData & SurfaceData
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
                inputData.bakedGI = SAMPLE_GI(0, input.vertexSH, inputData.normalWS);
                inputData.shadowMask = SAMPLE_SHADOWMASK(0);

                SurfaceData surfaceData = (SurfaceData)0;
                surfaceData.albedo = albedo;
                surfaceData.metallic = _Metallic;
                surfaceData.specular = half3(0.0, 0.0, 0.0);
                surfaceData.smoothness = smoothness;
                surfaceData.normalTS = half3(0.0, 0.0, 1.0);
                surfaceData.occlusion = 1.0;
                surfaceData.emission = 0.0;
                surfaceData.alpha = 1.0;

                half4 color = UniversalFragmentPBR(inputData, surfaceData);

                // Backlit grass blade subsurface scattering + velvet grazing sheen
                Light mainLight = GetMainLight(inputData.shadowCoord, inputData.positionWS, inputData.shadowMask);
                half3 V = inputData.viewDirectionWS;
                half sssBack = pow(saturate(dot(V, -mainLight.direction + normalWS * 0.45)), 3.0);
                half sssAtten = saturate(half(1.0) - wet * half(0.5)) * (half(1.0) - puddleFactor);
                color.rgb += sssBack * sssAtten * _SubsurfaceStrength * half3(0.42, 0.72, 0.14)
                           * mainLight.color * (mainLight.distanceAttenuation * mainLight.shadowAttenuation);

                half ndv = saturate(dot(normalWS, V));
                half velvet = pow(half(1.0) - ndv, half(3.0)) * _MowSheenStrength * (half(1.0) - puddleFactor) * saturate(half(1.0) - wet * half(0.55));
                half3 velvetLight = mainLight.color * (mainLight.distanceAttenuation * mainLight.shadowAttenuation * half(0.45)) + inputData.bakedGI * half(0.65);
                color.rgb += albedo * half3(1.12, 1.22, 0.85) * velvet * velvetLight * half(0.30);

                color.rgb = MixFog(color.rgb, inputData.fogCoord);
                color.a = 1.0;
                outColor = color;

            #ifdef _WRITE_RENDERING_LAYERS
                outRenderingLayers = EncodeMeshRenderingLayer();
            #endif
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex TurfShadowPassVertex
            #pragma fragment TurfShadowPassFragment

            #pragma multi_compile_instancing
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            #if defined(LOD_FADE_CROSSFADE)
                #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
            #endif

            float3 _LightDirection;
            float3 _LightPosition;

            struct TurfDepthAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct TurfDepthVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS   : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TurfDepthVaryings TurfShadowPassVertex(TurfDepthAttributes input)
            {
                TurfDepthVaryings output = (TurfDepthVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);

                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);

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

            half4 TurfShadowPassFragment(TurfDepthVaryings input) : SV_TARGET
            {
                UNITY_SETUP_INSTANCE_ID(input);
            #if defined(LOD_FADE_CROSSFADE)
                LODFadeCrossFade(input.positionCS);
            #endif
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            ZWrite On
            ColorMask R
            Cull Back

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex TurfDepthVertex
            #pragma fragment TurfDepthOnlyFragment

            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing

            #if defined(LOD_FADE_CROSSFADE)
                #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
            #endif

            struct TurfDepthAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct TurfDepthVaryings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TurfDepthVaryings TurfDepthVertex(TurfDepthAttributes input)
            {
                TurfDepthVaryings output = (TurfDepthVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                return output;
            }

            half TurfDepthOnlyFragment(TurfDepthVaryings input) : SV_TARGET
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            #if defined(LOD_FADE_CROSSFADE)
                LODFadeCrossFade(input.positionCS);
            #endif
                return input.positionCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex TurfDepthNormalsVertex
            #pragma fragment TurfDepthNormalsFragment

            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #pragma multi_compile_instancing

            #if defined(LOD_FADE_CROSSFADE)
                #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
            #endif

            struct TurfDepthAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct TurfDepthVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS   : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TurfDepthVaryings TurfDepthNormalsVertex(TurfDepthAttributes input)
            {
                TurfDepthVaryings output = (TurfDepthVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return output;
            }

            void TurfDepthNormalsFragment(
                TurfDepthVaryings input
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
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
