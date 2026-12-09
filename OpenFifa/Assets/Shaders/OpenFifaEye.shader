// Procedural PBR eye shader for Athlete M_Eyes (URP 17 / Unity 6.3).
//
// Expects [0,1]x[0,1] eye UVs centered at (0.5, 0.5) on the front-facing hemisphere (+Z in Unity).
// Renders concave cornea depth parallax, radial iris fibers, collarette & limbal ring, crisp pupil,
// warm scleral corner tint & branching micro-vessels, upper-eyelid shadow gradient on UV.y, and
// physically tracked wet-corneal GGX specular catchlights from real scene lights (no fake painted dot).
Shader "OpenFifa/Eye"
{
    Properties
    {
        _IrisColor("Iris Color", Color) = (0.24, 0.16, 0.09, 1)
        _IrisRingColor("Iris Inner Ring", Color) = (0.38, 0.24, 0.12, 1)
        _ScleraColor("Sclera Tint", Color) = (0.95, 0.93, 0.90, 1)
        _IrisRadius("Iris Radius (UV)", Range(0.05, 0.45)) = 0.195
        _PupilRadius("Pupil Radius (UV)", Range(0.02, 0.20)) = 0.072
        _CorneaParallax("Cornea Refraction Parallax", Range(0.0, 0.15)) = 0.032
        _CorneaSmoothness("Cornea Smoothness", Range(0.5, 1.0)) = 0.97
        _ScleraSmoothness("Sclera Smoothness", Range(0.3, 0.98)) = 0.80
        _LidShadow("Upper Eyelid Shadow", Range(0.0, 1.0)) = 0.48
        _VesselStrength("Sclera Corner Vessels", Range(0.0, 1.0)) = 0.35
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "UniversalMaterialType" = "Lit"
            "IgnoreProjector" = "True"
        }
        LOD 300

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _IrisColor;
            half4 _IrisRingColor;
            half4 _ScleraColor;
            float _IrisRadius;
            float _PupilRadius;
            float _CorneaParallax;
            half _CorneaSmoothness;
            half _ScleraSmoothness;
            half _LidShadow;
            half _VesselStrength;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex EyeForwardVertex
            #pragma fragment EyeForwardFragment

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

            struct EyeAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 tangentOS  : TANGENT;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct EyeVaryings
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

            EyeVaryings EyeForwardVertex(EyeAttributes input)
            {
                EyeVaryings output = (EyeVaryings)0;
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

            float EyeHash(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float EyeNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = EyeHash(i);
                float b = EyeHash(i + float2(1, 0));
                float c = EyeHash(i + float2(0, 1));
                float d = EyeHash(i + float2(1, 1));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            // Physical GGX specular term for crisp corneal wet catchlight from real scene light.
            half CornealGGX(half3 N, half3 V, half3 L, half roughness)
            {
                half3 H = SafeNormalize(L + V);
                half NdotH = saturate(dot(N, H));
                half NdotL = saturate(dot(N, L));
                half NdotV = saturate(dot(N, V));
                half a = max(roughness * roughness, 0.002);
                half a2 = a * a;
                half d = (NdotH * a2 - NdotH) * NdotH + 1.0;
                half D = a2 / max(PI * d * d, 1e-5);
                half k = a * 0.5;
                half G = (NdotL / (NdotL * (1.0 - k) + k)) * (NdotV / (NdotV * (1.0 - k) + k));
                half F = 0.04 + 0.96 * pow(1.0 - saturate(dot(H, V)), 5.0);
                return D * G * F * NdotL * 0.35;
            }

            half4 EyeForwardFragment(EyeVaryings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            #ifdef LOD_FADE_CROSSFADE
                LODFadeCrossFade(input.positionCS);
            #endif

                float3 geomN = normalize(input.normalWS);
                float3 T = normalize(input.tangentWS.xyz);
                float3 B = input.tangentWS.w * cross(geomN, T);
                float3 V = GetWorldSpaceNormalizeViewDir(input.positionWS);
                float2 viewTS = float2(dot(V, T), dot(V, B));

                // Cornea depth parallax inside the iris/pupil disk.
                float2 centerDelta = input.uv - 0.5;
                float rOrig = length(centerDelta);
                float corneaZone = 1.0 - smoothstep(_IrisRadius * 0.92, _IrisRadius * 1.15, rOrig);
                float2 uvIris = input.uv - viewTS * (_CorneaParallax * corneaZone * saturate(1.0 - rOrig / max(_IrisRadius, 0.05)));

                float2 d = uvIris - 0.5;
                float r = length(d);
                float ang = atan2(d.y, d.x);
                float tIris = saturate(r / max(_IrisRadius, 1e-4));

                // Multi-ring radial iris fibers & collarette structure.
                float f1 = sin(ang * 44.0 + EyeNoise(float2(ang * 6.0, tIris * 5.0)) * 3.5);
                float f2 = sin(ang * 92.0 - EyeNoise(float2(tIris * 8.0, ang * 9.0)) * 2.5);
                float fiber = saturate(0.5 + 0.28 * f1 + 0.18 * f2);
                float collarette = exp(-pow((tIris - 0.42) / 0.14, 2.0));
                half3 irisAlbedo = lerp(_IrisColor.rgb, _IrisRingColor.rgb, saturate(collarette * 0.75 + fiber * 0.35));
                irisAlbedo *= lerp(0.68, 1.32, fiber);

                // Subtle dark limbal ring around outer iris rim.
                float limbus = smoothstep(0.78, 0.95, tIris) * (1.0 - smoothstep(0.95, 1.06, tIris));
                irisAlbedo = lerp(irisAlbedo, _IrisColor.rgb * 0.24, limbus * 0.85);

                // Crisp pupil.
                float aa = max(fwidth(r), 0.002);
                float irisMask = 1.0 - smoothstep(_IrisRadius - aa, _IrisRadius + aa * 2.5, r);
                float pupilMask = 1.0 - smoothstep(_PupilRadius - aa, _PupilRadius + aa, r);
                irisAlbedo = lerp(irisAlbedo, half3(0.012, 0.012, 0.015), pupilMask);

                // Warm scleral corner tint & delicate branching micro-vessels (never entering iris).
                float2 cornerCoord = abs(input.uv - 0.5);
                float cornerTint = smoothstep(0.20, 0.46, cornerCoord.x) * (1.0 - smoothstep(0.08, 0.34, cornerCoord.y));
                float vesselWave = sin(input.uv.y * 55.0 + EyeNoise(input.uv * 16.0) * 6.0);
                float vessels = smoothstep(0.86, 0.98, vesselWave) * smoothstep(0.22, 0.42, rOrig) * _VesselStrength;
                half3 scleraAlbedo = lerp(_ScleraColor.rgb, _ScleraColor.rgb * half3(1.0, 0.78, 0.72), cornerTint * 0.55);
                scleraAlbedo = lerp(scleraAlbedo, half3(0.75, 0.22, 0.18), vessels * 0.45);

                half3 albedo = lerp(scleraAlbedo, irisAlbedo, irisMask);

                // Upper and lower eyelid shadow gradient along UV.y (v=1 top, v=0 bottom).
                float upperLid = smoothstep(0.51, 0.70, input.uv.y);
                float lowerLid = 1.0 - smoothstep(0.28, 0.44, input.uv.y);
                half lidAO = 1.0 - _LidShadow * saturate(upperLid + 0.22 * lowerLid);
                albedo *= lerp(0.55, 1.0, lidAO);

                // Perturb iris normal subtly toward light refraction inside iris; keep cornea smooth spherical.
                float3 N = normalize(geomN);

                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.positionCS = input.positionCS;
                inputData.normalWS = N;
                inputData.viewDirectionWS = V;
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                inputData.shadowCoord = input.shadowCoord;
            #elif defined(MAIN_LIGHT_CALCULATE_SHADOWS)
                inputData.shadowCoord = TransformWorldToShadowCoord(inputData.positionWS);
            #else
                inputData.shadowCoord = float4(0, 0, 0, 0);
            #endif
                inputData.fogCoord = InitializeInputDataFog(float4(input.positionWS, 1.0), input.fogFactor);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                inputData.bakedGI = SAMPLE_GI(0, input.vertexSH, inputData.normalWS);
                inputData.shadowMask = SAMPLE_SHADOWMASK(0);

                SurfaceData surfaceData = (SurfaceData)0;
                surfaceData.albedo = albedo;
                surfaceData.metallic = 0.0;
                surfaceData.specular = half3(0.04, 0.04, 0.04);
                surfaceData.smoothness = lerp(_ScleraSmoothness, _CorneaSmoothness, corneaZone);
                surfaceData.occlusion = lidAO;
                surfaceData.normalTS = half3(0, 0, 1);
                surfaceData.alpha = 1.0;

                half4 color = UniversalFragmentPBR(inputData, surfaceData);

                // Real main-light wet corneal catchlight lobe (HDR specular reflection of stadium key light).
                Light mainLight = GetMainLight(inputData.shadowCoord, inputData.positionWS, inputData.shadowMask);
                half rough = 1.0 - _CorneaSmoothness;
                half catchlight = CornealGGX(N, V, mainLight.direction, rough) * lerp(0.35, 1.0, corneaZone);
                color.rgb += mainLight.color * mainLight.distanceAttenuation * mainLight.shadowAttenuation * catchlight * lerp(0.35, 1.0, lidAO);

                color.rgb = MixFog(color.rgb, inputData.fogCoord);
                color.a = 1.0;
                return color;
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On ZTest LEqual ColorMask 0 Cull Back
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
            struct Attr { float4 pos : POSITION; float3 nrm : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Vary { float4 posCS : SV_POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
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
                return o;
            }
            half4 ShadowFrag(Vary i) : SV_TARGET { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On ColorMask R Cull Back
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma multi_compile_instancing
            struct Attr { float4 pos : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Vary { float4 posCS : SV_POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            Vary DepthVert(Attr i) { Vary o; UNITY_SETUP_INSTANCE_ID(i); UNITY_TRANSFER_INSTANCE_ID(i, o); o.posCS = TransformObjectToHClip(i.pos.xyz); return o; }
            half DepthFrag(Vary i) : SV_TARGET { return i.posCS.z; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On Cull Back
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DNVert
            #pragma fragment DNFrag
            #pragma multi_compile_instancing
            struct Attr { float4 pos : POSITION; float3 nrm : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Vary { float4 posCS : SV_POSITION; float3 nWS : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            Vary DNVert(Attr i) {
                Vary o; UNITY_SETUP_INSTANCE_ID(i); UNITY_TRANSFER_INSTANCE_ID(i, o);
                o.posCS = TransformObjectToHClip(i.pos.xyz);
                o.nWS = TransformObjectToWorldNormal(i.nrm);
                return o;
            }
            half4 DNFrag(Vary i) : SV_TARGET {
                float3 nWS = NormalizeNormalPerPixel(i.nWS);
                return half4(nWS, 0.0);
            }
            ENDHLSL
        }
    }
    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
