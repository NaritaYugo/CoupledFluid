Shader "REIMU/SweFft"
{
    Properties
    {
        [HideInInspector] _Size0 ("FFT Near Size", Float) = 20
        [HideInInspector] _Size1 ("FFT Middle Size", Float) = 80
        [HideInInspector] _Size2 ("FFT Far Size", Float) = 320
        [HideInInspector] _MeshSize ("Clipmap Mesh Size", Float) = 150
        [HideInInspector] _CurrentGridSize ("Clipmap Cell Size", Float) = 0.78125
        [HideInInspector] _SweWidth ("SWE Width", Float) = 128
        [HideInInspector] _dxSwe ("SWE Cell Size", Float) = 0.5
        [HideInInspector] _WorldOffset ("SWE World Offset", Vector) = (0, 0, 0, 0)

        _CausticsTexture ("Caustics Texture", 2D) = "white" {}
        _WaterColor ("散乱光の色（RGB係数比）", Color) = (0.31, 0.82, 0.79, 1)
        _AbsorptionColor ("吸収する色（赤を上げると赤い光が減る）", Color) = (1, 0.25, 0.08, 1)
        _Density ("吸収の強さ", Float) = 0.25
        _SingleScattering ("散乱係数（1/m、0で無効）", Range(0, 4)) = 0.35
        _ScatteringAnisotropy ("太陽光の前方散乱（0で等方的）", Range(-0.9, 0.9)) = 0.6
        _FoamIntensity ("Foam Threshold", Range(0, 1)) = 0.5
        _FoamNoiseScale ("Foam Fractal Frequency", Range(0.5, 20)) = 3.5
        _FoamNoiseStrength ("Foam Coastline Irregularity", Range(0, 0.8)) = 0.35
        _FoamInteriorContrast ("Foam Interior Contrast", Range(0, 1)) = 0.65
        [HDR] _FoamColor ("Foam Color", Color) = (1, 1, 1, 1)
        _FoamBrightness ("Foam Brightness", Range(0, 5)) = 1
        _FoamLightingStrength ("泡の陰影の強さ", Range(0, 1)) = 0.8
        _CausticsIntensity ("Caustics Intensity", Float) = 2.29
        _CausticsTexSize ("Caustics Texture Scale", Float) = 3.47
        _CausticsDistortion ("コースティクス：波による歪み", Range(0, 2)) = 1
        _CausticsFocusDepth ("コースティクス：細波の集光距離 (m)", Range(0.02, 2)) = 0.35
        _CausticsWaveFocus ("コースティクス：SWEの集光変化", Range(0, 2)) = 0.75
        _CausticsFoamShadow ("コースティクス：泡の影", Range(0, 0.8)) = 0.25
        _CausticsAttenuation ("コースティクス：水中での減衰", Range(0, 1)) = 0.12
        _ReflectionStrength ("表面反射倍率（1でフレネル反射）", Range(0, 2)) = 1
        _SkyReflectionTex ("Sky Reflection", 2D) = "black" {}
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
            // 背景との透過合成はシェーダー内で完了しており、出力アルファは常に1。
            Blend Off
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
            // 影は不透明な背景の深度ではなく、水面自身のワールド位置で受ける。
            #define _SURFACE_TYPE_TRANSPARENT 1
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Assets/Scripts/Rendering/ShaderFunctions/SweFftFunctions.hlsl"
            #include "Assets/Scripts/Rendering/ShaderFunctions/FluidSurface.hlsl"

            float _Size0, _Size1, _Size2;
            float _MeshSize, _CurrentGridSize;
            float _SweWidth, _dxSwe;
            float4 _WorldOffset;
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
                // 泡に隠れる反射や無効な反射のために、空を読み取らない。
                [branch]
                if (foamCoverage < 1.0f && _ReflectionStrength > 0.0f)
                {
                    // このシーンの2Dパノラマスカイボックスからは、有効な反射プローブの
                    // キューブマップが得られないことがあるため、パノラマを直接参照する。
                    float3 viewDir = GetWorldSpaceNormalizeViewDir(worldPos);
                    if (dot(normalWS, viewDir) < 0.0)
                        normalWS = -normalWS;
                    float3 reflectionDir = reflect(-viewDir, normalWS);
                    float3 sky = SampleWaterSky(reflectionDir);
                    float reflectionAmount = WaterReflectionAmount(dot(normalWS, viewDir))
                        * (1.0f - saturate(foamCoverage));
                    color.rgb = lerp(color.rgb, sky, reflectionAmount);
                }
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
                // 海底が見えない遠景でも、水面近くで散乱して届く光は残る。
                half4 water = half4(EvaluateDistantWaterScattering(), 1);
                water = ApplySkyReflection(water, worldPos, normalWS, 0.0);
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
                    input.positionCS, input.eyeDepth, foamMask);
                half4 nearColor = ShadeFluidSurface(surface, normalWS, input.positionWS);
                nearColor = ApplySkyReflection(nearColor, input.positionWS, normalWS, surface.foamCoverage);
                if (distantWeight > 0.0)
                    return lerp(nearColor, ShadeDistantSurface(input.positionWS, normalWS), distantWeight);
                return nearColor;
            }
            ENDHLSL
        }
    }
}
