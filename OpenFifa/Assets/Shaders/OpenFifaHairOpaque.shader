// Lightweight Opaque Broadcast Hair Shader for Hair_LOD1 (Apple Silicon iPad TBDR HSR compliant!).
// Zero clip(), Cull Back, Opaque queue, SRP Batcher compatible — preserves Early-Z/HSR across all 22 players!
Shader "OpenFifa/HairOpaque"
{
    Properties
    {
        _BaseColor("Hair Base Colour", Color) = (0.09, 0.06, 0.04, 1)
        _TipColor("Hair Tip Tint", Color) = (0.16, 0.12, 0.09, 1)
        [NoScaleOffset] _MainTex("Hair Card Albedo/Alpha", 2D) = "white" {}
        _PrimarySpec("Primary Spec Strength", Range(0, 2.0)) = 0.45
        _RimStrength("Backlit Rim", Range(0, 2.0)) = 0.55
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }
        LOD 150

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor;
            half4 _TipColor;
            half _PrimarySpec;
            half _RimStrength;
        CBUFFER_END
        TEXTURE2D(_MainTex);
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attr { float4 pos : POSITION; float3 nrm : NORMAL; float4 tan : TANGENT; float2 uv : TEXCOORD0; half4 col : COLOR; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Vary { float4 posCS : SV_POSITION; float3 posWS : TEXCOORD0; float3 nrmWS : TEXCOORD1; float3 bitanWS : TEXCOORD2; float2 uv : TEXCOORD3; half4 col : COLOR; half fog : TEXCOORD4; DECLARE_LIGHTMAP_OR_SH(staticLightmapUV, vertexSH, 5); UNITY_VERTEX_INPUT_INSTANCE_ID };

            Vary Vert(Attr i)
            {
                Vary o = (Vary)0;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                VertexPositionInputs p = GetVertexPositionInputs(i.pos.xyz);
                VertexNormalInputs n = GetVertexNormalInputs(i.nrm, i.tan);
                o.posCS = p.positionCS;
                o.posWS = p.positionWS;
                o.nrmWS = n.normalWS;
                o.bitanWS = (i.tan.w * GetOddNegativeScale()) * cross(n.normalWS, n.tangentWS.xyz);
                o.uv = i.uv;
                o.col = i.col;
                o.fog = ComputeFogFactor(p.positionCS.z);
                half3 occ = 0;
                OUTPUT_SH4(p.positionWS, o.nrmWS, GetWorldSpaceNormalizeViewDir(p.positionWS), o.vertexSH, occ);
                return o;
            }

            half3 ShellLight(half3 baseCol, half3 N, half3 T, half3 V, half3 dir, half3 lightCol, half ao)
            {
                half ndl = dot(N, dir);
                half3 H = SafeNormalize(dir + V);
                half dotTH = clamp(dot(T, H), -1.0, 1.0);
                half spec = pow(sqrt(max(0.0, 1.0 - dotTH * dotTH)), 56.0) * _PrimarySpec * saturate(ndl * 2.0 + 0.25);
                return baseCol * lightCol * saturate((ndl + 0.45) / 1.45) * ao + lightCol * spec * 0.55;
            }

            half4 Frag(Vary i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                float stripOff = (i.col.b > 0.5) ? 0.75 : 0.0;
                float2 uv = float2(stripOff + 0.02 + frac(i.uv.x) * 0.21, saturate(i.uv.y) * 0.90 + 0.04);
                half strand = SAMPLE_TEXTURE2D(_MainTex, sampler_LinearClamp, uv).r;
                half3 N = SafeNormalize(i.nrmWS);
                half3 T = SafeNormalize(i.bitanWS);
                half3 V = GetWorldSpaceNormalizeViewDir(i.posWS);
                Light L = GetMainLight(TransformWorldToShadowCoord(i.posWS), i.posWS, half4(1, 1, 1, 1));
                half3 lightCol = L.color * L.distanceAttenuation * lerp(0.45, 1.0, L.shadowAttenuation);
                half3 gi = SAMPLE_GI(0, i.vertexSH, N);
                half3 baseCol = max(lerp(_BaseColor.rgb, _TipColor.rgb, i.col.r), half3(0.036, 0.030, 0.026)) * lerp(0.75, 1.18, strand);
                half ao = lerp(0.65, 1.0, i.col.g);
                half fres = pow(1.0 - saturate(dot(N, V)), 2.8);
                half3 col = baseCol * gi * ao
                          + ShellLight(baseCol, N, T, V, L.direction, lightCol, ao)
                          + (gi * 0.5 + half3(0.14, 0.16, 0.20)) * fres * _RimStrength * 0.28;
            #if defined(_ADDITIONAL_LIGHTS)
                // Stadium floodlights are additional lights, same as in OpenFifa/Hair (LOD0).
                InputData inputData = (InputData)0;
                inputData.positionWS = i.posWS;
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.posCS);
                uint pixelLightCount = GetAdditionalLightsCount();
                LIGHT_LOOP_BEGIN(pixelLightCount)
                    Light addL = GetAdditionalLight(lightIndex, i.posWS, half4(1, 1, 1, 1));
                    col += ShellLight(baseCol, N, T, V, addL.direction, addL.color * addL.distanceAttenuation * addL.shadowAttenuation, ao);
                LIGHT_LOOP_END
            #endif
                col = MixFog(col, i.fog);
                bool finite = all(col >= 0.0 && col <= 1e5);
                return half4(finite ? min(col, 4.5) : baseCol * 0.25, 1.0);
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
            #pragma vertex SVert
            #pragma fragment SFrag
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float3 _LightPosition;
            struct Attr { float4 pos : POSITION; float3 nrm : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Vary { float4 posCS : SV_POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            Vary SVert(Attr i)
            {
                Vary o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                float3 posWS = TransformObjectToWorld(i.pos.xyz);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 lightDirWS = SafeNormalize(_LightPosition - posWS);
            #else
                float3 lightDirWS = _LightDirection;
            #endif
                o.posCS = ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(posWS, TransformObjectToWorldNormal(i.nrm), lightDirWS)));
                return o;
            }
            half4 SFrag(Vary i) : SV_Target { return 0; }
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
            #pragma vertex DVert
            #pragma fragment DFrag
            #pragma multi_compile_instancing
            struct Attr { float4 pos : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Vary { float4 posCS : SV_POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            Vary DVert(Attr i) { Vary o; UNITY_SETUP_INSTANCE_ID(i); UNITY_TRANSFER_INSTANCE_ID(i, o); o.posCS = TransformObjectToHClip(i.pos.xyz); return o; }
            half DFrag(Vary i) : SV_Target { return i.posCS.z; }
            ENDHLSL
        }

        // SSAO reads the DepthNormals prepass. Without its own pass the shader falls back to URP/Lit's, whose
        // material constant buffer does not match this one.
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull Back
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DNVert
            #pragma fragment DNFrag
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            struct Attr { float4 pos : POSITION; float3 nrm : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Vary { float4 posCS : SV_POSITION; float3 nrmWS : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            Vary DNVert(Attr i) { Vary o; UNITY_SETUP_INSTANCE_ID(i); UNITY_TRANSFER_INSTANCE_ID(i, o); o.posCS = TransformObjectToHClip(i.pos.xyz); o.nrmWS = TransformObjectToWorldNormal(i.nrm); return o; }
            void DNFrag(
                Vary i,
                out half4 outNormalWS : SV_Target0
            #ifdef _WRITE_RENDERING_LAYERS
                , out uint outRenderingLayers : SV_Target1
            #endif
            )
            {
                float3 nWS = NormalizeNormalPerPixel(i.nrmWS);
            #if defined(_GBUFFER_NORMALS_OCT)
                float2 octN = PackNormalOctQuadEncode(nWS);
                outNormalWS = half4(PackFloat2To888(saturate(octN * 0.5 + 0.5)), 0.0);
            #else
                outNormalWS = half4(nWS, 0.0);
            #endif
            #ifdef _WRITE_RENDERING_LAYERS
                outRenderingLayers = EncodeMeshRenderingLayer();
            #endif
            }
            ENDHLSL
        }
    }
    FallBack "Universal Render Pipeline/Lit"
}
