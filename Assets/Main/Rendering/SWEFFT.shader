Shader "REIMU/SweFft"
{
    Properties
    {
        _Size0 ("FFT Near Size", Float) = 20
        _Size1 ("FFT Middle Size", Float) = 80
        _Size2 ("FFT Far Size", Float) = 320
        _MeshSize ("Clipmap Mesh Size", Float) = 150
        _CurrentGridSize ("Clipmap Cell Size", Float) = 0.78125
        _SweWidth ("SWE Width", Float) = 128
        _dxSwe ("SWE Cell Size", Float) = 0.5
        _WorldOffset ("SWE World Offset", Vector) = (0, 0, 0, 0)

        _CausticsTexture ("Caustics Texture", 2D) = "white" {}
        _WaterColor ("水の色（散乱光）", Color) = (0.31, 0.82, 0.79, 1)
        _AbsorptionColor ("吸収する色（赤を上げると赤い光が減る）", Color) = (1, 0.25, 0.08, 1)
        _Density ("吸収の強さ", Float) = 0.04
        _FoamIntensity ("Foam Threshold", Range(0, 1)) = 0.5
        _FoamNoiseScale ("Foam Fractal Frequency", Range(0.5, 20)) = 3.5
        _FoamNoiseStrength ("Foam Coastline Irregularity", Range(0, 0.8)) = 0.35
        _FoamInteriorContrast ("Foam Interior Contrast", Range(0, 1)) = 0.65
        [HDR] _FoamColor ("Foam Color", Color) = (1, 1, 1, 1)
        _FoamBrightness ("Foam Brightness", Range(0, 5)) = 1
        _CausticsIntensity ("Caustics Intensity", Float) = 2.29
        _CausticsTexSize ("Caustics Texture Scale", Float) = 3.47
        _CausticsDistortion ("コースティクス：波による歪み", Range(0, 2)) = 1
        _CausticsFocusDepth ("コースティクス：細波の集光距離 (m)", Range(0.02, 2)) = 0.35
        _CausticsWaveFocus ("コースティクス：SWEの集光変化", Range(0, 2)) = 0.75
        _CausticsFoamShadow ("コースティクス：泡の影", Range(0, 0.8)) = 0.25
        _CausticsAttenuation ("コースティクス：水中での減衰", Range(0, 1)) = 0.12
        _ReflectionStrength ("Reflection Strength", Range(0, 2)) = 1
        _SkyReflectionTex ("Sky Reflection", 2D) = "black" {}
        _SkyReflectionRotation ("Sky Reflection Rotation", Range(0, 360)) = 95
        _SunGlintStrength ("Sun Glint Strength", Range(0, 100)) = 1
        _SunGlintSharpness ("Sun Glint Sharpness", Range(64, 2048)) = 512
        _FullQualityDistance ("Full Detail Distance (m)", Float) = 90
        _LodBlendDistance ("Detail Blend Distance (m)", Float) = 30
        _NormalSampleDistance ("Smooth Normal Sample Distance (m)", Range(0.1, 2)) = 0.5
        _SweFftBlendWidth ("SWE to FFT Blend Width (m)", Range(1, 16)) = 8
        _HorizonFogColor ("Horizon Fog Color", Color) = (0.45, 0.62, 0.68, 1)
        [HideInInspector] _WaveFadeStart ("Wave Fade Start", Float) = 0
        [HideInInspector] _WaveFadeEnd ("Wave Fade End", Float) = 0
        [HideInInspector] _StaticHorizon ("Static Horizon", Float) = 0
        [HideInInspector] _HorizonFogStart ("Horizon Fog Start", Float) = 0
        [HideInInspector] _HorizonFogEnd ("Horizon Fog End", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent" }
        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            // クリップマップの各リングは別Renderer。水面は不透明なので、近いリングの
            // 深度を書き、後から描くFFTリングが手前のSWEを覆わないようにする。
            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Assets/Main/Rendering/ShaderFunctions/SweFftFunctions.hlsl"
            #include "Assets/Main/Rendering/ShaderFunctions/FluidSurface.hlsl"
            #include "Assets/Main/Rendering/ShaderFunctions/SunGlint.hlsl"

            float _Size0, _Size1, _Size2;
            float _MeshSize, _CurrentGridSize;
            float _SweWidth, _dxSwe;
            float4 _WorldOffset;
            TEXTURE2D(_SkyReflectionTex);
            SAMPLER(sampler_SkyReflectionTex);
            float _SkyReflectionRotation;
            float _SunGlintStrength, _SunGlintSharpness;
            float _FullQualityDistance, _LodBlendDistance;
            float _NormalSampleDistance;
            float _WaveFadeStart, _WaveFadeEnd, _StaticHorizon;
            float _HorizonFogStart, _HorizonFogEnd;
            float4 _HorizonFogColor;

            struct Attributes
            {
                float3 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float eyeDepth : TEXCOORD1;
                float3 normalWS : TEXCOORD2;
            };

            float3 GetSurfacePosition(float3 samplePos, float3 gridCenter)
            {
                float3 displacedPos;
                GetUnifiedOcean_float(samplePos, _Size0, _Size1, _Size2,
                    _SweWidth, _dxSwe, _WorldOffset.xy, displacedPos);
                if (_WaveFadeEnd > _WaveFadeStart)
                {
                    float2 relativePos = samplePos.xz - gridCenter.xz;
                    float radius = max(abs(relativePos.x), abs(relativePos.y));
                    float fade = smoothstep(_WaveFadeStart, _WaveFadeEnd, radius);
                    displacedPos = lerp(displacedPos, samplePos, fade);
                }
                return displacedPos;
            }

            Varyings Vert(Attributes input)
            {
                Varyings output;
                float3 worldPos = TransformObjectToWorld(input.positionOS);
                float3 gridCenter = TransformObjectToWorld(float3(0, 0, 0));
                float3 morphedPos;
                GetClipmapMorph_float(worldPos, gridCenter,
                    _MeshSize, _CurrentGridSize, morphedPos);
                [branch]
                if (_StaticHorizon > 0.5f)
                {
                    output.positionWS = morphedPos;
                    output.normalWS = float3(0, 1, 0);
                }
                else
                {
                    output.positionWS = GetSurfacePosition(morphedPos, gridCenter);

                    // 同じ連続した波面の傾きを各頂点で求め、面内ではGPUに補間させる。
                    float sampleDistance = max(_NormalSampleDistance, 0.05);
                    float3 positionX = GetSurfacePosition(morphedPos + float3(sampleDistance, 0, 0), gridCenter);
                    float3 positionZ = GetSurfacePosition(morphedPos + float3(0, 0, sampleDistance), gridCenter);
                    output.normalWS = normalize(cross(positionZ - output.positionWS,
                        positionX - output.positionWS));
                }
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.eyeDepth = -TransformWorldToView(output.positionWS).z;
                return output;
            }

            half4 ApplySkyReflection(half4 color, float3 worldPos, float3 normalWS, float foamCoverage)
            {
                // このシーンの2Dパノラマスカイボックスからは、有効な反射プローブの
                // キューブマップが得られないことがあるため、パノラマを直接参照する。
                float3 viewDir = GetWorldSpaceNormalizeViewDir(worldPos);
                if (dot(normalWS, viewDir) < 0.0)
                    normalWS = -normalWS;
                float3 reflectionDir = reflect(-viewDir, normalWS);
                float s, c;
                sincos(radians(_SkyReflectionRotation), s, c);
                reflectionDir.xz = float2(c * reflectionDir.x - s * reflectionDir.z,
                    s * reflectionDir.x + c * reflectionDir.z);
                float2 skyUV;
                GetPanoramicUV_float(reflectionDir, skyUV);
                float3 sky = SAMPLE_TEXTURE2D(_SkyReflectionTex, sampler_SkyReflectionTex, skyUV).rgb;
                float NoV = saturate(dot(normalWS, viewDir));
                float fresnel = pow(1.0 - NoV, 3.0);
                float reflectionAmount = saturate(_ReflectionStrength * (0.25 + 0.65 * fresnel)
                    * (1.0 - saturate(foamCoverage)));
                color.rgb = lerp(color.rgb, sky, reflectionAmount);
                return color;
            }

            half4 ApplySunGlint(half4 color, float3 worldPos, float3 normalWS,
                float foamCoverage)
            {
                Light sun = GetMainLight();
                float3 viewDirection = GetWorldSpaceNormalizeViewDir(worldPos);
                color.rgb += EvaluateSunGlint(normalWS, viewDirection, sun.direction,
                    sun.color, _SunGlintStrength, _SunGlintSharpness, foamCoverage);
                return color;
            }

            half4 ShadeDistantSurface(float3 worldPos, float3 normalWS)
            {
                // 遠景の水面は空の反射を残し、シーン深度・不透明色・泡・
                // コースティクス・物理ベースのライティング処理を省く。
                float fog = 0.0;
                if (_HorizonFogEnd > _HorizonFogStart)
                {
                    float2 relativePos = worldPos.xz - TransformObjectToWorld(float3(0, 0, 0)).xz;
                    float radius = max(abs(relativePos.x), abs(relativePos.y));
                    fog = smoothstep(_HorizonFogStart, _HorizonFogEnd, radius);
                    if (fog >= 1.0) return half4(_HorizonFogColor.rgb, 1.0);
                }
                float3 viewDirection = GetWorldSpaceNormalizeViewDir(worldPos);
                half4 water = half4(EvaluateDeepWaterScattering(viewDirection), 1.0);
                water = ApplySkyReflection(water, worldPos, normalWS, 0.0);
                water = ApplySunGlint(water, worldPos, normalWS, 0.0);
                water.rgb = lerp(water.rgb, _HorizonFogColor.rgb, fog);
                return water;
            }

            float4 Frag(Varyings input) : SV_Target
            {
                float3 normalWS = normalize(input.normalWS);
                float cameraDistance = distance(_WorldSpaceCameraPos, input.positionWS);
                float blendWidth = max(_LodBlendDistance, 0.001);
                float distantWeight = saturate((cameraDistance - _FullQualityDistance) / blendWidth);

                [branch]
                if (distantWeight >= 1.0)
                    return ShadeDistantSurface(input.positionWS, normalWS);

                float foamMask;
                GetUnifiedFoam_float(input.positionWS, _Size0, _Size1, _Size2,
                    _SweWidth, _dxSwe, _WorldOffset.xy, foamMask);
                FluidSurfaceData surface = EvaluateFluidSurface(input.positionWS, normalWS,
                    input.positionCS, input.eyeDepth, foamMask, false);
                half4 nearColor = ShadeFluidSurface(surface, input.positionWS, normalWS,
                    input.positionCS, false);
                nearColor = ApplySkyReflection(nearColor, input.positionWS, normalWS, surface.foamCoverage);
                nearColor = ApplySunGlint(nearColor, input.positionWS, normalWS,
                    surface.foamCoverage);
                if (distantWeight > 0.0)
                    return lerp(nearColor, ShadeDistantSurface(input.positionWS, normalWS), distantWeight);
                return nearColor;
            }
            ENDHLSL
        }
    }
}
