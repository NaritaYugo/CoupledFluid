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
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            // 影は不透明な背景の深度ではなく、水面自身のワールド位置で受ける。
            #define _SURFACE_TYPE_TRANSPARENT 1
            #include "Assets/Scripts/Rendering/SweFft/SweFftSurface.hlsl"

            half4 ShadeSurface(Varyings input, float3 normalWS)
            {
                FluidSurfaceData surface = GetSweFftSurfaceData(input, normalWS);
                float3 water = surface.bottomColor * surface.optics.bottomTransmission + surface.optics.scattering;
                float3 foam = _FoamColor.rgb * (_FoamBrightness * surface.foamLightness);
                foam *= surface.foamLighting;
                half4 color = half4(water * (1.0f - surface.foamCoverage)
                    + foam * saturate(surface.foamCoverage), 1);
                SkyReflection reflection = GetSkyReflection(input.positionWS, normalWS, surface.foamCoverage);
                color.rgb = lerp(color.rgb, reflection.color, reflection.weight);
                return color;
            }

            half4 ShadeDistantSurface(float3 worldPos, float3 normalWS)
            {
                DistantSurfaceData surface = GetDistantSurfaceData(worldPos, normalWS);
                half4 color = half4(surface.scattering, 1);
                color.rgb = lerp(color.rgb, surface.reflection.color, surface.reflection.weight);
                color.rgb = lerp(color.rgb, _HorizonFogColor.rgb, surface.fog);
                return color;
            }

            float4 Frag(Varyings input) : SV_Target
            {
                float3 normalWS = normalize(input.normalWS);
                float distantWeight = GetDistantWeight(input.positionWS);
                [branch]
                if (distantWeight >= 1.0f)
                    return ShadeDistantSurface(input.positionWS, normalWS);
                half4 nearColor = ShadeSurface(input, normalWS);
                if (distantWeight > 0.0f)
                    return lerp(nearColor, ShadeDistantSurface(input.positionWS, normalWS), distantWeight);
                return nearColor;
            }
            ENDHLSL
        }
    }
}
