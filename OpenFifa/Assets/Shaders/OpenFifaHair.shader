// Anisotropic Kajiya-Kay / Marschner hair strand shader for OpenFifa 3D hair meshes (URP 17 / Unity 6.3).
//
// Features:
// - Alpha-clipped strand tapering via _HairAlphaTex (_Cutout) in ForwardLit, ShadowCaster, DepthOnly, DepthNormals.
// - Cull Off double-sided shading with face normal flip.
// - Dual-lobe Kajiya-Kay / Marschner anisotropic specular highlight shifted along hair strand tangent (UV.v flow).
// - Root-to-tip ambient occlusion darkening, soft wrap diffuse, per-strand color jitter, _HairColor.
Shader "OpenFifa/Hair"
{
    Properties
    {
        _HairColor("Hair Color", Color) = (0.14, 0.10, 0.07, 1)
        _RootColor("Root AO Tint", Color) = (0.05, 0.04, 0.03, 1)
        _SpecColor1("Primary Cuticle Specular", Color) = (0.95, 0.90, 0.85, 1)
        _SpecColor2("Secondary Scatter Specular", Color) = (0.75, 0.55, 0.38, 1)
        [NoScaleOffset] _HairAlphaTex("Hair Strand Alpha (RGB shade, A alpha)", 2D) = "white" {}
        [NoScaleOffset][Normal] _HairNormalTex("Hair Strand Normal", 2D) = "bump" {}
        _Cutout("Alpha Clip Cutoff", Range(0.05, 0.95)) = 0.36
        _NormalScale("Strand Normal Scale", Range(0.0, 2.0)) = 0.75
        _SpecShift1("Primary Tangent Shift", Range(-0.5, 0.5)) = -0.09
        _SpecShift2("Secondary Tangent Shift", Range(-0.5, 0.5)) = 0.14
        _SpecExp1("Primary Specular Exponent", Range(8, 256)) = 84
        _SpecExp2("Secondary Specular Exponent", Range(4, 128)) = 22
        _SpecStrength("Specular Strength", Range(0.0, 1.5)) = 0.45
        _Jitter("Per-Strand Color Jitter", Range(0.0, 0.4)) = 0.15
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "TransparentCutout"
            "Queue" = "AlphaTest"
            "RenderPipeline" = "UniversalPipeline"
            "UniversalMaterialType" = "Lit"
            "IgnoreProjector" = "True"
        }
        LOD 300

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _HairColor;
            half4 _RootColor;
            half4 _SpecColor1;
            half4 _SpecColor2;
            float _Cutout;
            half _NormalScale;
            half _SpecShift1;
            half _SpecShift2;
            half _SpecExp1;
            half _SpecExp2;
            half _SpecStrength;
            half _Jitter;
        CBUFFER_END

        TEXTURE2D(_HairAlphaTex);  SAMPLER(sampler_HairAlphaTex);
        TEXTURE2D(_HairNormalTex); SAMPLER(sampler_HairNormalTex);
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            Cull Off
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex HairForwardVertex
            #pragma fragment HairForwardFragment

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #if defined(LOD_FADE_CROSSFADE)
                #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
            #endif

            struct HairAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 tangentOS  : TANGENT;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct HairVaryings
            {
                float2 uv         : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float3 normalWS   : TEXCOORD2;
                half4  tangentWS  : TEXCOORD3;
                half   fogFactor  : TEXCOORD4;
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                float4 shadowCoord : TEXCOORD5;
            #endif
                DECLARE_LIGHTMAP_OR_SH(staticLightmapUV, vertexSH, 6);
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            HairVaryings HairForwardVertex(HairAttributes input)
            {
                HairVaryings output = (HairVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                VertexPositionInputs vtx = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs nrm = GetVertexNormalInputs(input.normalOS, input.tangentOS);

                output.uv = input.uv;
                output.positionWS = vtx.positionWS;
                output.normalWS = nrm.normalWS;
                real sign = input.tangentOS.w * GetOddNegativeScale();
                output.tangentWS = half4(nrm.tangentWS.xyz, sign);
                output.fogFactor = ComputeFogFactor(vtx.positionCS.z);
                OUTPUT_SH(output.normalWS, output.vertexSH);
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                output.shadowCoord = GetShadowCoord(vtx);
            #endif
                output.positionCS = vtx.positionCS;
                return output;
            }

            half KajiyaKaySpecular(half3 T, half3 V, half3 L, half exponent)
            {
                half3 H = SafeNormalize(L + V);
                half dotTH = dot(T, H);
                half sinTH = sqrt(max(0.0, 1.0 - dotTH * dotTH));
                half dirAtten = smoothstep(-1.0, 0.0, dotTH);
                return dirAtten * pow(sinTH, exponent);
            }

            half3 EvaluateHairLight(Light light, half3 albedo, half3 N, half3 B, half3 V, half shiftNoise)
            {
                half3 L = light.direction;
                half3 atten = light.color * (light.distanceAttenuation * light.shadowAttenuation);

                // Soft wrap diffuse with subtle forward-scatter backlight transmission.
                half wrap = saturate((dot(N, L) + 0.35) / 1.35);
                half backRim = pow(saturate(dot(V, -L)), 3.0) * 0.22;
                half3 diff = albedo * (wrap + backRim);

                // Dual-lobe Kajiya-Kay / Marschner anisotropic highlights along strand flow bitangent (UV.v).
                half3 T1 = normalize(B + (_SpecShift1 + shiftNoise) * N);
                half3 T2 = normalize(B + (_SpecShift2 + shiftNoise) * N);
                half spec1 = KajiyaKaySpecular(T1, V, L, _SpecExp1);
                half spec2 = KajiyaKaySpecular(T2, V, L, _SpecExp2);
                half nDotLMask = saturate(dot(N, L) * 1.6 + 0.35);
                half3 spec = (_SpecColor1.rgb * spec1 + _SpecColor2.rgb * albedo * 2.2 * spec2) * _SpecStrength * nDotLMask;

                return (diff + spec) * atten;
            }

            half4 HairForwardFragment(HairVaryings input, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            #ifdef LOD_FADE_CROSSFADE
                LODFadeCrossFade(input.positionCS);
            #endif

                half4 hairSample = SAMPLE_TEXTURE2D(_HairAlphaTex, sampler_HairAlphaTex, input.uv);
                clip(hairSample.a - _Cutout);

                float3 geomN = normalize(input.normalWS);
                geomN = IS_FRONT_VFACE(facing, geomN, -geomN);

                float3 T_u = normalize(input.tangentWS.xyz);
                float3 B_v = normalize(input.tangentWS.w * cross(geomN, T_u));
                half3 strandNrmTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_HairNormalTex, sampler_HairNormalTex, input.uv), _NormalScale);
                float3 N = normalize(TransformTangentToWorld(strandNrmTS, half3x3(T_u, B_v, geomN)));
                float3 V = GetWorldSpaceNormalizeViewDir(input.positionWS);

                // Root-to-tip AO darkening + per-strand value/hue variation.
                half vTip = saturate(input.uv.y);
                half rootAO = lerp(0.45, 1.0, smoothstep(0.0, 0.72, vTip));
                half strandVar = (hairSample.r - 0.78) * 2.5;
                half jitter = 1.0 + strandVar * _Jitter;
                half3 hairAlbedo = lerp(_RootColor.rgb * _HairColor.rgb * 4.0, _HairColor.rgb * jitter, smoothstep(0.0, 0.45, vTip));
                hairAlbedo *= lerp(0.82, 1.15, hairSample.r) * rootAO;

                float4 shadowCoord = float4(0, 0, 0, 0);
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                shadowCoord = input.shadowCoord;
            #elif defined(MAIN_LIGHT_CALCULATE_SHADOWS)
                shadowCoord = TransformWorldToShadowCoord(input.positionWS);
            #endif
                half4 shadowMask = SAMPLE_SHADOWMASK(0);
                Light mainLight = GetMainLight(shadowCoord, input.positionWS, shadowMask);

                half shiftNoise = (hairSample.r - 0.78) * 0.35;
                half3 color = EvaluateHairLight(mainLight, hairAlbedo, N, B_v, V, shiftNoise);

            #if defined(_ADDITIONAL_LIGHTS)
                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                uint count = GetAdditionalLightsCount();
                LIGHT_LOOP_BEGIN(count)
                    Light addLight = GetAdditionalLight(lightIndex, input.positionWS, shadowMask);
                    color += EvaluateHairLight(addLight, hairAlbedo, N, B_v, V, shiftNoise);
                LIGHT_LOOP_END
            #endif

                half3 gi = SAMPLE_GI(0, input.vertexSH, N);
                color += hairAlbedo * gi * rootAO;

                half fogFactor = InitializeInputDataFog(float4(input.positionWS, 1.0), input.fogFactor);
                color = MixFog(color, fogFactor);
                return half4(color, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On ZTest LEqual ColorMask 0 Cull Off
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_instancing
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float3 _LightPosition;
            struct Attr { float4 pos : POSITION; float3 nrm : NORMAL; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Vary { float4 posCS : SV_POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            Vary ShadowVert(Attr i) {
                Vary o = (Vary)0;
                UNITY_SETUP_INSTANCE_ID(i); UNITY_TRANSFER_INSTANCE_ID(i, o);
                float3 pWS = TransformObjectToWorld(i.pos.xyz);
                float3 nWS = TransformObjectToWorldNormal(i.nrm);
                #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                    float3 lDir = normalize(_LightPosition - pWS);
                #else
                    float3 lDir = _LightDirection;
                #endif
                o.posCS = ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(pWS, nWS, lDir)));
                o.uv = i.uv;
                return o;
            }
            half4 ShadowFrag(Vary i) : SV_TARGET {
                half a = SAMPLE_TEXTURE2D(_HairAlphaTex, sampler_HairAlphaTex, i.uv).a;
                clip(a - _Cutout);
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On ColorMask R Cull Off
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma multi_compile_instancing
            struct Attr { float4 pos : POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Vary { float4 posCS : SV_POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            Vary DepthVert(Attr i) { Vary o; UNITY_SETUP_INSTANCE_ID(i); UNITY_TRANSFER_INSTANCE_ID(i, o); o.posCS = TransformObjectToHClip(i.pos.xyz); o.uv = i.uv; return o; }
            half DepthFrag(Vary i) : SV_TARGET {
                half a = SAMPLE_TEXTURE2D(_HairAlphaTex, sampler_HairAlphaTex, i.uv).a;
                clip(a - _Cutout);
                return i.posCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On Cull Off
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DNVert
            #pragma fragment DNFrag
            #pragma multi_compile_instancing
            struct Attr { float4 pos : POSITION; float3 nrm : NORMAL; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Vary { float4 posCS : SV_POSITION; float3 nWS : TEXCOORD0; float2 uv : TEXCOORD1; UNITY_VERTEX_INPUT_INSTANCE_ID };
            Vary DNVert(Attr i) {
                Vary o; UNITY_SETUP_INSTANCE_ID(i); UNITY_TRANSFER_INSTANCE_ID(i, o);
                o.posCS = TransformObjectToHClip(i.pos.xyz);
                o.nWS = TransformObjectToWorldNormal(i.nrm);
                o.uv = i.uv;
                return o;
            }
            half4 DNFrag(Vary i, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_TARGET {
                half a = SAMPLE_TEXTURE2D(_HairAlphaTex, sampler_HairAlphaTex, i.uv).a;
                clip(a - _Cutout);
                float3 nWS = NormalizeNormalPerPixel(i.nWS);
                nWS = IS_FRONT_VFACE(facing, nWS, -nWS);
                return half4(nWS, 0.0);
            }
            ENDHLSL
        }
    }
    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
