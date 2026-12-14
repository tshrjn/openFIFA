// Procedural stadium sky dome shader (URP 17 / Unity 6.3).
// Renders an atmospheric sky gradient, glowing horizon band, sun/moon disc with Mie halo,
// procedural drifting clouds, night stars, and corner-floodlight stadium sky glow.
// Kept in builds via Resources/OpenFootball/ShaderKeep/KeepSkyDome.mat.
Shader "OpenFifa/SkyDome"
{
    Properties
    {
        _ZenithColor("Zenith Color", Color) = (0.12, 0.34, 0.72, 1)
        _MidSkyColor("Mid Sky Color", Color) = (0.32, 0.56, 0.86, 1)
        _HorizonColor("Horizon Color", Color) = (0.72, 0.84, 0.96, 1)
        _GroundColor("Ground Color", Color) = (0.14, 0.17, 0.22, 1)
        _SunDir("Sun/Moon Direction", Vector) = (0.55, 0.52, -0.35, 0)
        _SunColor("Sun/Moon Color", Color) = (1.0, 0.95, 0.86, 1)
        _SunParams("Disc Threshold, Glow Power, Glow Intensity, Moon Mode", Vector) = (0.9985, 24.0, 0.65, 0.0)
        _CloudColor("Cloud Lit Color", Color) = (1.0, 0.99, 0.97, 1)
        _CloudShadeColor("Cloud Shade Color", Color) = (0.58, 0.66, 0.78, 1)
        _CloudParams("Coverage, Opacity, Speed, Scale", Vector) = (0.42, 0.78, 0.010, 1.35)
        _AtmosphereParams("Horizon Power, Star Intensity, Stadium Glow, Weather Haze", Vector) = (4.0, 0.0, 0.12, 0.0)
        _StadiumGlowColor("Stadium Glow Color", Color) = (0.70, 0.84, 1.0, 1)
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Background+10"
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Cull Front
        ZWrite Off
        ZTest LEqual

        Pass
        {
            Name "SkyDome"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex SkyVertex
            #pragma fragment SkyFragment

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _ZenithColor;
                half4 _MidSkyColor;
                half4 _HorizonColor;
                half4 _GroundColor;
                float4 _SunDir;
                half4 _SunColor;
                float4 _SunParams;
                half4 _CloudColor;
                half4 _CloudShadeColor;
                float4 _CloudParams;
                float4 _AtmosphereParams;
                half4 _StadiumGlowColor;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 worldPos   : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float Hash31(float3 p)
            {
                p = frac(p * float3(103.1, 103.0, 97.3));
                p += dot(p, p.yxz + 33.33);
                return frac((p.x + p.y) * p.z);
            }

            float ValueNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                float a = Hash21(i);
                float b = Hash21(i + float2(1.0, 0.0));
                float c = Hash21(i + float2(0.0, 1.0));
                float d = Hash21(i + float2(1.0, 1.0));
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            float CloudFbm(float2 p)
            {
                float sum = 0.0;
                float amp = 0.5;
                float2 shift = float2(17.3, 9.7);
                for (int i = 0; i < 4; i++)
                {
                    sum += amp * ValueNoise(p);
                    p = p * 2.04 + shift;
                    amp *= 0.5;
                }
                return sum;
            }

            Varyings SkyVertex(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                VertexPositionInputs posInputs = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = posInputs.positionCS;
                output.worldPos = posInputs.positionWS;
                return output;
            }

            half4 SkyFragment(Varyings input) : SV_Target
            {
                float3 dir = normalize(input.worldPos - _WorldSpaceCameraPos);
                float3 sunDir = normalize(_SunDir.xyz);
                float up = dir.y;

                // Sky vertical gradient: horizon -> mid sky -> zenith
                float horizonPower = max(1.0, _AtmosphereParams.x);
                float hMask = pow(1.0 - saturate(up), horizonPower);
                float zMask = smoothstep(0.08, 0.88, saturate(up));
                half3 sky = lerp(_MidSkyColor.rgb, _ZenithColor.rgb, zMask);
                sky = lerp(sky, _HorizonColor.rgb, hMask);

                // Below horizon fade cleanly to dark ground bounce color
                float below = smoothstep(0.0, -0.25, up);
                sky = lerp(sky, _GroundColor.rgb, below);

                // Subtle stadium floodlight sky scatter around lower dome
                float stadiumScatter = exp(-abs(up) * 5.2) * _AtmosphereParams.z;
                sky += _StadiumGlowColor.rgb * stadiumScatter;

                // Sun / Moon directional glow & disc
                float sunDot = dot(dir, sunDir);
                float sunHorizonBoost = pow(saturate(sunDot), max(2.0, _SunParams.y * 0.35)) * hMask * 0.45;
                float sunHalo = pow(saturate(sunDot), _SunParams.y) * _SunParams.z;
                float sunDisc = smoothstep(_SunParams.x - 0.0009, _SunParams.x + 0.0005, sunDot);
                float weatherMask = 1.0 - saturate(_AtmosphereParams.w * 0.85);
                float aboveHorizon = smoothstep(-0.04, 0.05, up);
                sky += _SunColor.rgb * (sunHalo + sunHorizonBoost) * weatherMask * aboveHorizon;
                sky += _SunColor.rgb * (sunDisc * (_SunParams.w > 0.5 ? 1.8 : 4.0)) * weatherMask * aboveHorizon;

                // Procedural clouds (ray-plane projection above horizon)
                float cloudCoverage = saturate(_CloudParams.x + _AtmosphereParams.w * 0.38);
                float cloudOpacity = saturate(_CloudParams.y);
                float cloudBand = smoothstep(0.015, 0.16, up);
                float cloudMask = 0.0;
                if (cloudBand > 0.001 && cloudCoverage > 0.01)
                {
                    float denom = max(up, 0.06) + 0.14;
                    float2 cloudUV = (dir.xz / denom) * _CloudParams.w;
                    float t = _Time.y * _CloudParams.z;
                    cloudUV += float2(t, t * 0.38);
                    float n1 = CloudFbm(cloudUV);
                    float n2 = CloudFbm(cloudUV * 2.15 - float2(t * 0.6, t * 0.25));
                    float density = n1 * 0.72 + n2 * 0.28;
                    float threshold = lerp(0.82, 0.28, cloudCoverage);
                    cloudMask = smoothstep(threshold, threshold + 0.30, density) * cloudBand * cloudOpacity;

                    float sunLit = saturate(0.35 + 0.65 * saturate(sunDot * 0.5 + 0.5));
                    float cloudLight = saturate(n2 * 0.55 + 0.45 * sunLit);
                    half3 cCol = lerp(_CloudShadeColor.rgb, _CloudColor.rgb, cloudLight);
                    cCol += _SunColor.rgb * pow(saturate(sunDot), 8.0) * (1.0 - density * 0.5) * 0.35 * weatherMask;
                    cCol += _StadiumGlowColor.rgb * stadiumScatter * 0.6;
                    sky = lerp(sky, cCol, cloudMask);
                }

                // Night stars above horizon where clouds are clear
                float starPower = _AtmosphereParams.y;
                if (starPower > 0.005 && up > 0.06)
                {
                    float3 starCell = floor(dir * 190.0);
                    float rnd = Hash31(starCell);
                    if (rnd > 0.992)
                    {
                        float3 cellCenter = normalize(starCell + 0.5);
                        float angular = length(dir - cellCenter) * 190.0;
                        float pointMask = saturate(1.0 - angular * 2.4);
                        float twinkle = 0.65 + 0.35 * sin(_Time.y * 2.2 + rnd * 120.0);
                        float starFade = smoothstep(0.06, 0.32, up) * (1.0 - cloudMask) * weatherMask;
                        sky += half3(0.85, 0.90, 1.0) * (pointMask * pointMask * starPower * twinkle * starFade);
                    }
                }

                // Weather haze / overcast blending near horizon
                if (_AtmosphereParams.w > 0.001)
                {
                    half3 overcastHaze = lerp(_HorizonColor.rgb, half3(0.42, 0.46, 0.51), 0.55);
                    sky = lerp(sky, overcastHaze, saturate(_AtmosphereParams.w * (0.45 + 0.45 * hMask)));
                }

                return half4(sky, 1.0);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
