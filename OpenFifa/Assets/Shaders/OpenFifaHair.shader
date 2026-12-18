// OpenFifa Anisotropic Strand Hair Shader (URP 17 / Unity 6.3).
//
// Marschner / Kajiya-Kay dual-lobe anisotropic specular (primary cuticle R lobe +
// warm melanin-tinted TRT secondary lobe + backlit stadium Fresnel rim halo),
// MSAA AlphaToMask feathered tips, per-strand melanin jitter, root-to-tip AO,
// _HairInertia dynamic tip sway, live Tiny-NeDO v3 GPU Cosserat Rod vertex pulling
// (_TINY_NEDO_HAIR_RODS), URP Forward+ cluster lighting, and compliant Shadow/Depth/DepthNormals.
Shader "OpenFifa/Hair"
{
    Properties
    {
        _BaseColor("Hair Base Colour", Color) = (0.09, 0.06, 0.04, 1)
        _TipColor("Hair Tip Tint", Color) = (0.16, 0.12, 0.09, 1)
        [NoScaleOffset] _MainTex("Hair Card Albedo/Alpha", 2D) = "white" {}
        [NoScaleOffset][Normal] _BumpMap("Hair Card Normal", 2D) = "bump" {}
        [NoScaleOffset] _IDMaskMap("Hair Card ID/RootTip/Depth/Trans", 2D) = "white" {}
        _Cutoff("Alpha Cutoff", Range(0.05, 0.85)) = 0.28
        _BumpScale("Normal Scale", Range(0, 2)) = 0.90
        _PrimaryShift("Primary Spec Shift", Range(-1, 1)) = -0.08
        _SecondaryShift("Secondary Spec Shift", Range(-1, 1)) = 0.20
        _PrimaryExp("Primary Spec Exponent", Range(8, 256)) = 92
        _SecondaryExp("Secondary Spec Exponent", Range(4, 128)) = 24
        _PrimarySpec("Primary Spec Strength", Range(0, 2.0)) = 0.36
        _SecondarySpec("Secondary Spec Strength", Range(0, 2.0)) = 0.36
        _RimStrength("Backlit Rim / Transmission", Range(0, 2.0)) = 0.50
        _RootAO("Root AO Darkening", Range(0, 1)) = 0.40
        _StrandVariation("Per-Strand Melanin Jitter", Range(0, 0.5)) = 0.26
        _HairInertia("Dynamic Tip Sway OS (xyz, scale)", Vector) = (0, 0, 0, 0)
        _RibbonVertOffset("Cosserat Rod Ribbon Vertex Offset", Float) = -1
        _RibbonVertCount("Cosserat Rod Ribbon Vertex Count", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "TransparentCutout"
            "Queue" = "AlphaTest"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }
        LOD 250

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor;
            half4 _TipColor;
            half _Cutoff;
            half _BumpScale;
            half _PrimaryShift;
            half _SecondaryShift;
            half _PrimaryExp;
            half _SecondaryExp;
            half _PrimarySpec;
            half _SecondarySpec;
            half _RimStrength;
            half _RootAO;
            half _StrandVariation;
            float4 _HairInertia;
            float _RibbonVertOffset;
            float _RibbonVertCount;
        CBUFFER_END

        TEXTURE2D(_MainTex);
        TEXTURE2D(_BumpMap);
        TEXTURE2D(_IDMaskMap);

        #if defined(_TINY_NEDO_HAIR_RODS)
        StructuredBuffer<float4> _RibbonPos;
        StructuredBuffer<float4> _RibbonNorm;
        #endif

        float3 ApplyHairTipInertia(float3 posOS, half4 vcol)
        {
            // Pin inner scalp-blocker (vcol.a > 0.5) & strand roots (vcol.r == 0) rigidly to cranium;
            // sway outer card tips quadratically with per-lock phase modulation from vcol.b!
            float tipW = (1.0 - step(0.5, vcol.a)) * (vcol.r * vcol.r) * (0.75 + 0.50 * vcol.b);
            return posOS + _HairInertia.xyz * (tipW * _HairInertia.w);
        }

        // Pull live GPU Cosserat Rod world positions/normals for HairStyle.Tied ponytail ribbons when active.
        void ApplyHairCosseratRodWS(uint vertexID, inout float3 posWS, inout float3 nrmWS)
        {
        #if defined(_TINY_NEDO_HAIR_RODS)
            float rel = (float)vertexID - _RibbonVertOffset;
            if (_RibbonVertOffset >= 0.0 && rel >= 0.0 && rel < _RibbonVertCount)
            {
                uint rIdx = (uint)rel;
                float4 rp = _RibbonPos[rIdx];
                float4 rn = _RibbonNorm[rIdx];
                if (dot(rp.xyz, rp.xyz) > 1e-4)
                {
                    posWS = rp.xyz;
                    if (dot(rn.xyz, rn.xyz) > 1e-6) nrmWS = normalize(rn.xyz);
                }
            }
        #endif
        }

        // Seamless non-mirror UV mapping for inner scalp-blocker (never reverses V strand growth tangent!).
        float2 ResolveHairUV(float2 rawUV, half4 vcol)
        {
            half isSolid = step(0.5, vcol.a);
            if (isSolid < 0.5) return rawUV;
            float stripOffset = (vcol.b > 0.5) ? 0.75 : 0.0;
            return float2(stripOffset + 0.02 + frac(rawUV.x) * 0.21, saturate(rawUV.y) * 0.90 + 0.04);
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off
            ZWrite On
            AlphaToMask On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex HairVert
            #pragma fragment HairFrag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_instancing
            #pragma multi_compile_local_vertex _ _TINY_NEDO_HAIR_RODS
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct HairAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 tangentOS  : TANGENT;
                float2 uv         : TEXCOORD0;
                half4  color      : COLOR;
                uint   vertexID   : SV_VertexID;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct HairVaryings
            {
                float2 uv           : TEXCOORD0;
                float3 positionWS   : TEXCOORD1;
                float3 normalWS     : TEXCOORD2;
                float4 tangentWS    : TEXCOORD3;
                float3 bitangentWS  : TEXCOORD4;
                half4  color        : COLOR;
                half   fogFactor    : TEXCOORD5;
                DECLARE_LIGHTMAP_OR_SH(staticLightmapUV, vertexSH, 6);
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                float4 shadowCoord  : TEXCOORD7;
            #endif
                float4 positionCS   : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            HairVaryings HairVert(HairAttributes input)
            {
                HairVaryings o = (HairVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float3 posOS = ApplyHairTipInertia(input.positionOS.xyz, input.color);
                VertexPositionInputs posIn = GetVertexPositionInputs(posOS);
                VertexNormalInputs nrmIn = GetVertexNormalInputs(input.normalOS, input.tangentOS);

                float3 posWS = posIn.positionWS;
                float3 nrmWS = nrmIn.normalWS;
                ApplyHairCosseratRodWS(input.vertexID, posWS, nrmWS);

                o.positionWS = posWS;
                o.positionCS = TransformWorldToHClip(posWS);
                o.normalWS = nrmWS;
                real sign = input.tangentOS.w * GetOddNegativeScale();
                float3 tanWS = SafeNormalize(nrmIn.tangentWS.xyz - nrmWS * dot(nrmWS, nrmIn.tangentWS.xyz));
                o.tangentWS = float4(tanWS, sign);
                o.bitangentWS = sign * cross(nrmWS, tanWS);
                o.uv = input.uv;
                o.color = input.color;
                o.fogFactor = ComputeFogFactor(o.positionCS.z);

                half3 probeOcc = 0;
                OUTPUT_SH4(posWS, o.normalWS, GetWorldSpaceNormalizeViewDir(posWS), o.vertexSH, probeOcc);
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                o.shadowCoord = TransformWorldToShadowCoord(posWS);
            #endif
                return o;
            }

            half KajiyaStrandSpec(half3 T, half3 V, half3 L, half exponent)
            {
                half3 H = SafeNormalize(L + V);
                half dotTH = clamp(dot(T, H), -1.0, 1.0);
                half sinTH = sqrt(max(0.0, 1.0 - dotTH * dotTH));
                half dirAtten = smoothstep(-1.0, 0.0, dotTH);
                return dirAtten * pow(sinTH, exponent);
            }

            half3 EvalHairLight(half3 baseCol, half3 primaryCol, half3 secondaryCol, half3 normalWS, half3 T1, half3 T2, half3 V, half3 L, half3 lightCol, half ao, half transMask)
            {
                half ndl = dot(normalWS, L);
                half diffuseWrap = saturate((ndl + 0.45) / 1.45);
                half spec1 = KajiyaStrandSpec(T1, V, L, _PrimaryExp) * _PrimarySpec;
                half spec2 = KajiyaStrandSpec(T2, V, L, _SecondaryExp) * _SecondarySpec;
                // Decouple cuticle R specular from deep root AO so silky anisotropic sheen reads crisply on dark hair!
                half specMask = saturate(ndl * 2.0 + 0.25) * lerp(0.58, 1.0, ao);
                half fres = pow(1.0 - saturate(dot(normalWS, V)), 2.6);
                half backGlow = pow(saturate(dot(V, -L)), 2.2) * 0.72 + 0.28;
                half3 rim = lightCol * backGlow * fres * _RimStrength * lerp(0.60, 1.45, transMask)
                          * max(baseCol * 1.8 + 0.08, half3(0.11, 0.105, 0.10));
                return baseCol * lightCol * diffuseWrap * ao
                     + lightCol * (primaryCol * spec1 + secondaryCol * spec2) * specMask
                     + rim;
            }

            half4 HairFrag(HairVaryings input, half facing : VFACE) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                half isSolidVol = step(0.5, input.color.a);
                float2 uv = ResolveHairUV(input.uv, input.color);

                half4 cardTex = SAMPLE_TEXTURE2D(_MainTex, sampler_LinearClamp, uv);
                half4 idMask  = SAMPLE_TEXTURE2D(_IDMaskMap, sampler_LinearClamp, uv);
                half3 nTS     = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_LinearClamp, uv), _BumpScale);

                half alpha = lerp(cardTex.a, 1.0, isSolidVol);
                // Smooth alpha-to-coverage feathering around cutoff (soft MSAA tips!)
                half covAlpha = saturate((alpha - _Cutoff) / max(fwidth(alpha), 0.06) + 0.5);
                clip(alpha - _Cutoff * 0.72);

                float3 N = SafeNormalize(input.normalWS) * (facing >= 0.0 ? 1.0 : -1.0);
                float3 rawT = input.tangentWS.xyz;
                float3 orthoT = rawT - N * dot(N, rawT);
                float3 T = dot(orthoT, orthoT) > 1e-5 ? normalize(orthoT) : SafeNormalize(cross(N, float3(0.0, 1.0, 0.0)));
                float3 B = SafeNormalize(input.tangentWS.w * cross(N, T));
                half3x3 tbn = half3x3(T, B, N);
                half3 normalWS = SafeNormalize(TransformTangentToWorld(nTS, tbn));
                half3 strandT = B;

                // Per-strand melanin variation + natural lifted floor so dark hair never crushes to flat charcoal!
                half rootToTip = lerp(idMask.g, input.color.r, lerp(0.42, 0.65, isSolidVol));
                half strandRnd = frac(idMask.r + input.color.b * (1.0 - isSolidVol)) - 0.5;
                half3 rawCol = lerp(_BaseColor.rgb, _TipColor.rgb, rootToTip);
                half3 baseCol = max(rawCol, half3(0.036, 0.030, 0.026));
                baseCol *= (1.0 + strandRnd * _StrandVariation) * lerp(0.62, 1.28, cardTex.r);

                half ao = lerp(1.0 - _RootAO, 1.0, saturate(rootToTip * 1.40))
                        * lerp(0.66, 1.0, idMask.b)
                        * lerp(0.68, 1.0, input.color.g);

                // Cohesive silky Marschner sheen across BOTH sculpted volume (0.88) AND feathered hairline wisps (0.82)!
                half specWeight = lerp(0.82, 0.88, isSolidVol);
                half shiftNoise = (idMask.r - 0.5) * 0.24;
                half3 T1 = SafeNormalize(strandT + normalWS * (_PrimaryShift + shiftNoise));
                half3 T2 = SafeNormalize(strandT + normalWS * (_SecondaryShift + shiftNoise * 1.20));
                half3 primaryCol = lerp(half3(0.82, 0.84, 0.90), baseCol + 0.25, 0.30) * specWeight;
                half3 secondaryCol = max(baseCol * 2.2, half3(0.12, 0.09, 0.06)) * specWeight;

                float4 shadowCoord = 0;
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                shadowCoord = input.shadowCoord;
            #elif defined(MAIN_LIGHT_CALCULATE_SHADOWS)
                shadowCoord = TransformWorldToShadowCoord(input.positionWS);
            #endif
                Light mainLight = GetMainLight(shadowCoord, input.positionWS, half4(1, 1, 1, 1));
                half3 V = GetWorldSpaceNormalizeViewDir(input.positionWS);
                half3 mainCol = mainLight.color * mainLight.distanceAttenuation * lerp(0.45, 1.0, mainLight.shadowAttenuation);
                half3 gi = SAMPLE_GI(0, input.vertexSH, normalWS);

                half3 col = baseCol * gi * 1.05 * ao
                          + EvalHairLight(baseCol, primaryCol, secondaryCol, normalWS, T1, T2, V, mainLight.direction, mainCol, ao, idMask.a);

                // Cool stadium floodlight backlit silhouette halo (separates dark hair crisply from dark crowd stands!)
                half skyFres = pow(1.0 - saturate(dot(normalWS, V)), 2.7) * specWeight;
                col += (gi * 0.55 + half3(0.16, 0.19, 0.24)) * skyFres * _RimStrength * 0.34;

            #if defined(_ADDITIONAL_LIGHTS)
                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                uint pixelLightCount = GetAdditionalLightsCount();
                LIGHT_LOOP_BEGIN(pixelLightCount)
                    Light addL = GetAdditionalLight(lightIndex, input.positionWS, half4(1, 1, 1, 1));
                    half3 addCol = addL.color * addL.distanceAttenuation * addL.shadowAttenuation;
                    col += EvalHairLight(baseCol, primaryCol, secondaryCol, normalWS, T1, T2, V, addL.direction, addCol, ao, idMask.a);
                LIGHT_LOOP_END
            #endif

                col = MixFog(col, input.fogFactor);
                bool finite = all(col >= 0.0 && col <= 1e5);
                col = finite ? min(col, 4.5) : (baseCol * 0.25);
                return half4(col, lerp(covAlpha, 1.0, isSolidVol));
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
            Cull Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #pragma multi_compile_local_vertex _ _TINY_NEDO_HAIR_RODS
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct Attr { float4 pos : POSITION; float3 nrm : NORMAL; float2 uv : TEXCOORD0; half4 col : COLOR; uint vertexID : SV_VertexID; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Vary { float4 posCS : SV_POSITION; float2 uv : TEXCOORD0; half isSolid : TEXCOORD1; UNITY_VERTEX_INPUT_INSTANCE_ID };

            Vary ShadowVert(Attr i)
            {
                Vary o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                float3 posOS = ApplyHairTipInertia(i.pos.xyz, i.col);
                float3 posWS = TransformObjectToWorld(posOS);
                float3 nrmWS = TransformObjectToWorldNormal(i.nrm);
                ApplyHairCosseratRodWS(i.vertexID, posWS, nrmWS);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 lightDirWS = SafeNormalize(_LightPosition - posWS);
            #else
                float3 lightDirWS = _LightDirection;
            #endif
                float4 posCS = TransformWorldToHClip(ApplyShadowBias(posWS, nrmWS, lightDirWS));
                o.posCS = ApplyShadowClamping(posCS);
                o.uv = i.uv;
                o.isSolid = step(0.5, i.col.a);
                return o;
            }

            half4 ShadowFrag(Vary i) : SV_Target
            {
                half a = lerp(SAMPLE_TEXTURE2D(_MainTex, sampler_LinearClamp, i.uv).a, 1.0, i.isSolid);
                clip(a - _Cutoff);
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
            Cull Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma multi_compile_instancing
            #pragma multi_compile_local_vertex _ _TINY_NEDO_HAIR_RODS

            struct Attr { float4 pos : POSITION; float3 nrm : NORMAL; float2 uv : TEXCOORD0; half4 col : COLOR; uint vertexID : SV_VertexID; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Vary { float4 posCS : SV_POSITION; float2 uv : TEXCOORD0; half isSolid : TEXCOORD1; UNITY_VERTEX_INPUT_INSTANCE_ID };

            Vary DepthVert(Attr i)
            {
                Vary o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                float3 posOS = ApplyHairTipInertia(i.pos.xyz, i.col);
                float3 posWS = TransformObjectToWorld(posOS);
                float3 nrmWS = TransformObjectToWorldNormal(i.nrm);
                ApplyHairCosseratRodWS(i.vertexID, posWS, nrmWS);
                o.posCS = TransformWorldToHClip(posWS);
                o.uv = i.uv;
                o.isSolid = step(0.5, i.col.a);
                return o;
            }

            half DepthFrag(Vary i) : SV_Target
            {
                half a = lerp(SAMPLE_TEXTURE2D(_MainTex, sampler_LinearClamp, i.uv).a, 1.0, i.isSolid);
                clip(a - _Cutoff);
                return i.posCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DNVert
            #pragma fragment DNFrag
            #pragma multi_compile_instancing
            #pragma multi_compile_local_vertex _ _TINY_NEDO_HAIR_RODS
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"

            struct Attr { float4 pos : POSITION; float3 nrm : NORMAL; float2 uv : TEXCOORD0; half4 col : COLOR; uint vertexID : SV_VertexID; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Vary { float4 posCS : SV_POSITION; float3 nrmWS : TEXCOORD0; float2 uv : TEXCOORD1; half isSolid : TEXCOORD2; UNITY_VERTEX_INPUT_INSTANCE_ID };

            Vary DNVert(Attr i)
            {
                Vary o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                float3 posOS = ApplyHairTipInertia(i.pos.xyz, i.col);
                float3 posWS = TransformObjectToWorld(posOS);
                float3 nrmWS = TransformObjectToWorldNormal(i.nrm);
                ApplyHairCosseratRodWS(i.vertexID, posWS, nrmWS);
                o.posCS = TransformWorldToHClip(posWS);
                o.nrmWS = nrmWS;
                o.uv = i.uv;
                o.isSolid = step(0.5, i.col.a);
                return o;
            }

            void DNFrag(
                Vary i,
                half facing : VFACE,
                out half4 outNormalWS : SV_Target0
            #ifdef _WRITE_RENDERING_LAYERS
                , out uint outRenderingLayers : SV_Target1
            #endif
            )
            {
                half a = lerp(SAMPLE_TEXTURE2D(_MainTex, sampler_LinearClamp, i.uv).a, 1.0, i.isSolid);
                clip(a - _Cutoff);
                float3 nWS = NormalizeNormalPerPixel(i.nrmWS * (facing >= 0.0 ? 1.0 : -1.0));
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
