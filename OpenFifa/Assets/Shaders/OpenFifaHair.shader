// OpenFifa Anisotropic Strand Hair Shader (URP 17 / Unity 6.3).
//
// Kajiya-Kay / Marschner dual-lobe anisotropic specular (primary shifted R lobe +
// warm melanin-tinted TRT secondary lobe + restrained backlit Fresnel rim),
// seamless high-frequency strand-textured sculpted volume + feathered silhouette breakup cards,
// per-strand melanin color jitter, root-to-tip AO darkening, _HairInertia tip sway,
// additional lights, and DepthNormals/ShadowCaster/DepthOnly passes.
Shader "OpenFifa/Hair"
{
    Properties
    {
        _BaseColor("Hair Base Colour", Color) = (0.09, 0.06, 0.04, 1)
        _TipColor("Hair Tip Tint", Color) = (0.15, 0.11, 0.08, 1)
        [NoScaleOffset] _MainTex("Hair Card Albedo/Alpha", 2D) = "white" {}
        [NoScaleOffset][Normal] _BumpMap("Hair Card Normal", 2D) = "bump" {}
        [NoScaleOffset] _IDMaskMap("Hair Card ID/RootTip/Depth/Trans", 2D) = "white" {}
        _Cutoff("Alpha Cutoff", Range(0.05, 0.85)) = 0.30
        _BumpScale("Normal Scale", Range(0, 2)) = 0.90
        _PrimaryShift("Primary Spec Shift", Range(-1, 1)) = -0.10
        _SecondaryShift("Secondary Spec Shift", Range(-1, 1)) = 0.22
        _PrimaryExp("Primary Spec Exponent", Range(8, 256)) = 112
        _SecondaryExp("Secondary Spec Exponent", Range(4, 128)) = 28
        _PrimarySpec("Primary Spec Strength", Range(0, 2.0)) = 0.24
        _SecondarySpec("Secondary Spec Strength", Range(0, 2.0)) = 0.28
        _RimStrength("Backlit Rim / Transmission", Range(0, 2.0)) = 0.36
        _RootAO("Root AO Darkening", Range(0, 1)) = 0.44
        _StrandVariation("Per-Strand Melanin Jitter", Range(0, 0.5)) = 0.26
        _HairInertia("Dynamic Tip Sway OS (xyz, scale)", Vector) = (0, 0, 0, 0)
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
        CBUFFER_END

        TEXTURE2D(_MainTex);
        TEXTURE2D(_BumpMap);
        TEXTURE2D(_IDMaskMap);

        float3 ApplyHairTipInertia(float3 posOS, half4 vcol)
        {
            // Pin sculpted volume (vcol.a > 0.5) & strand roots (vcol.r == 0) rigidly to the skull;
            // sway outer strand tips quadratically by head acceleration (zero scalp clipping!).
            float tipW = (1.0 - step(0.5, vcol.a)) * (vcol.r * vcol.r);
            return posOS + _HairInertia.xyz * (tipW * _HairInertia.w);
        }

        // Continuous C0 mirror-repeat UV mapping inside one 0.25-wide atlas strip (zero mip-wrap seam!).
        float2 ResolveHairUV(float2 rawUV, half4 vcol)
        {
            half isSolid = step(0.5, vcol.a);
            if (isSolid < 0.5) return rawUV;
            // vcol.b selects strip offset: 0.0 = Strip 0 (dense straight/wavy), 0.75 = Strip 3 (dense curly coils)
            float stripOffset = (vcol.b > 0.5) ? 0.75 : 0.0;
            float triU = abs(frac(rawUV.x * 0.5) * 2.0 - 1.0);
            float triV = abs(frac(rawUV.y * 0.5) * 2.0 - 1.0);
            return float2(stripOffset + 0.015 + triU * 0.22, 0.04 + triV * 0.88);
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex HairVert
            #pragma fragment HairFrag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct HairAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 tangentOS  : TANGENT;
                float2 uv         : TEXCOORD0;
                half4  color      : COLOR;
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

                o.positionWS = posIn.positionWS;
                o.positionCS = posIn.positionCS;
                o.normalWS = nrmIn.normalWS;
                real sign = input.tangentOS.w * GetOddNegativeScale();
                o.tangentWS = float4(nrmIn.tangentWS.xyz, sign);
                o.bitangentWS = sign * cross(nrmIn.normalWS, nrmIn.tangentWS.xyz);
                o.uv = input.uv;
                o.color = input.color;
                o.fogFactor = ComputeFogFactor(posIn.positionCS.z);

                half3 probeOcc = 0;
                OUTPUT_SH4(posIn.positionWS, o.normalWS, GetWorldSpaceNormalizeViewDir(posIn.positionWS), o.vertexSH, probeOcc);
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                o.shadowCoord = GetShadowCoord(posIn);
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
                half diffuseWrap = saturate((ndl + 0.44) / 1.44);
                half spec1 = KajiyaStrandSpec(T1, V, L, _PrimaryExp) * _PrimarySpec;
                half spec2 = KajiyaStrandSpec(T2, V, L, _SecondaryExp) * _SecondarySpec;
                half specMask = saturate(ndl * 2.4 + 0.15) * ao;
                half fres = pow(1.0 - saturate(dot(normalWS, V)), 3.2);
                half backGlow = pow(saturate(dot(V, -L)), 2.8) * 0.65 + 0.25;
                half3 rim = lightCol * backGlow * fres * _RimStrength * lerp(0.50, 1.35, transMask)
                          * max(baseCol * 1.4 + 0.04, half3(0.06, 0.055, 0.05));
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
                clip(alpha - _Cutoff);

                float3 N = SafeNormalize(input.normalWS) * (facing >= 0.0 ? 1.0 : -1.0);
                float3 rawT = input.tangentWS.xyz;
                float3 orthoT = rawT - N * dot(N, rawT);
                float3 T = dot(orthoT, orthoT) > 1e-5 ? normalize(orthoT) : SafeNormalize(cross(N, float3(0.0, 1.0, 0.0)));
                float3 B = SafeNormalize(input.tangentWS.w * cross(N, T));
                half3x3 tbn = half3x3(T, B, N);
                half3 normalWS = SafeNormalize(TransformTangentToWorld(nTS, tbn));
                half3 strandT = B;

                // Per-strand melanin color variation + root-to-tip gradient + natural dark hair floor
                half rootToTip = lerp(idMask.g, input.color.r, lerp(0.45, 0.65, isSolidVol));
                half strandRnd = frac(idMask.r + input.color.b * (1.0 - isSolidVol)) - 0.5;
                half3 rawCol = lerp(_BaseColor.rgb, _TipColor.rgb, rootToTip);
                half3 baseCol = max(rawCol, half3(0.024, 0.020, 0.018));
                baseCol *= (1.0 + strandRnd * _StrandVariation) * lerp(0.68, 1.18, cardTex.r);

                half ao = lerp(1.0 - _RootAO, 1.0, saturate(rootToTip * 1.35))
                        * lerp(0.62, 1.0, idMask.b)
                        * lerp(0.58, 1.0, input.color.g);

                // Calibrated silky anisotropic sheen: cohesive across sculpted volume AND feathered silhouette wisps!
                half specWeight = lerp(0.95, 0.78, isSolidVol);
                half shiftNoise = (idMask.r - 0.5) * 0.24;
                half3 T1 = SafeNormalize(strandT + normalWS * (_PrimaryShift + shiftNoise));
                half3 T2 = SafeNormalize(strandT + normalWS * (_SecondaryShift + shiftNoise * 1.20));
                half3 primaryCol = lerp(half3(0.78, 0.80, 0.85), baseCol + 0.22, 0.35) * specWeight;
                half3 secondaryCol = max(baseCol * 1.9, half3(0.09, 0.07, 0.05)) * specWeight;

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

                half3 col = baseCol * gi * 0.90 * ao
                          + EvalHairLight(baseCol, primaryCol, secondaryCol, normalWS, T1, T2, V, mainLight.direction, mainCol, ao, idMask.a);

                // Subtle grazing ambient sky rim so dark hair silhouettes read cleanly without turning grey/metallic!
                half skyFres = pow(1.0 - saturate(dot(normalWS, V)), 3.4) * specWeight;
                col += gi * skyFres * _RimStrength * 0.26 * max(baseCol * 1.3 + 0.04, half3(0.06, 0.06, 0.065));

            #ifdef _ADDITIONAL_LIGHTS
                uint addCount = GetAdditionalLightsCount();
                for (uint li = 0u; li < addCount; ++li)
                {
                    Light addL = GetAdditionalLight(li, input.positionWS, half4(1, 1, 1, 1));
                    half3 addCol = addL.color * addL.distanceAttenuation * addL.shadowAttenuation;
                    col += EvalHairLight(baseCol, primaryCol, secondaryCol, normalWS, T1, T2, V, addL.direction, addCol, ao, idMask.a);
                }
            #endif

                col = MixFog(col, input.fogFactor);
                if (any(isnan(col) || isinf(col))) col = baseCol * 0.25;
                col = clamp(col, 0.0, 4.5);
                return half4(col, 1.0);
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
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct Attr { float4 pos : POSITION; float3 nrm : NORMAL; float2 uv : TEXCOORD0; half4 col : COLOR; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Vary { float4 posCS : SV_POSITION; float2 uv : TEXCOORD0; half isSolid : TEXCOORD1; UNITY_VERTEX_INPUT_INSTANCE_ID };

            Vary ShadowVert(Attr i)
            {
                Vary o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                float3 posOS = ApplyHairTipInertia(i.pos.xyz, i.col);
                float3 posWS = TransformObjectToWorld(posOS);
                float3 nrmWS = TransformObjectToWorldNormal(i.nrm);
                o.posCS = TransformWorldToHClip(ApplyShadowBias(posWS, nrmWS, _LightDirection));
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

            struct Attr { float4 pos : POSITION; float2 uv : TEXCOORD0; half4 col : COLOR; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Vary { float4 posCS : SV_POSITION; float2 uv : TEXCOORD0; half isSolid : TEXCOORD1; UNITY_VERTEX_INPUT_INSTANCE_ID };

            Vary DepthVert(Attr i)
            {
                Vary o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                o.posCS = TransformObjectToHClip(ApplyHairTipInertia(i.pos.xyz, i.col));
                o.uv = i.uv;
                o.isSolid = step(0.5, i.col.a);
                return o;
            }

            half DepthFrag(Vary i) : SV_Target
            {
                half a = lerp(SAMPLE_TEXTURE2D(_MainTex, sampler_LinearClamp, i.uv).a, 1.0, i.isSolid);
                clip(a - _Cutoff);
                return 0;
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

            struct Attr { float4 pos : POSITION; float3 nrm : NORMAL; float2 uv : TEXCOORD0; half4 col : COLOR; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Vary { float4 posCS : SV_POSITION; float3 nrmWS : TEXCOORD0; float2 uv : TEXCOORD1; half isSolid : TEXCOORD2; UNITY_VERTEX_INPUT_INSTANCE_ID };

            Vary DNVert(Attr i)
            {
                Vary o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                o.posCS = TransformObjectToHClip(ApplyHairTipInertia(i.pos.xyz, i.col));
                o.nrmWS = TransformObjectToWorldNormal(i.nrm);
                o.uv = i.uv;
                o.isSolid = step(0.5, i.col.a);
                return o;
            }

            half4 DNFrag(Vary i) : SV_Target
            {
                half a = lerp(SAMPLE_TEXTURE2D(_MainTex, sampler_LinearClamp, i.uv).a, 1.0, i.isSolid);
                clip(a - _Cutoff);
                return half4(NormalizeNormalPerPixel(i.nrmWS), 0.0);
            }
            ENDHLSL
        }
    }
    FallBack "Universal Render Pipeline/Lit"
}
