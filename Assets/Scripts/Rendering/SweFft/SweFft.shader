Shader "CoupledFluid/SweFft"
{
    Properties
    {
        [HideInInspector] _Size0 ("FFT Near Size", Float) = 20
        [HideInInspector] _Size1 ("FFT Middle Size", Float) = 80
        [HideInInspector] _Size2 ("FFT Far Size", Float) = 320
        [HideInInspector] _MeshSize ("Clipmap Mesh Size", Float) = 150
        [HideInInspector] _CurrentGridSize ("Clipmap Cell Size", Float) = 0.78125
        [HideInInspector] _CoarseGridSize ("Next Clipmap Cell Size", Float) = 1.5625
        [HideInInspector] _ClipmapBaseGridSize ("Clipmap Base Cell Size", Float) = 0.78125
        [HideInInspector] _SweWidth ("SWE Width", Float) = 128
        [HideInInspector] _dxSwe ("SWE Cell Size", Float) = 0.5
        [HideInInspector] _WorldOffset ("SWE World Offset", Vector) = (0, 0, 0, 0)

        _NormalSampleDistance ("水：法線の平滑化距離 (m)", Range(0.1, 2)) = 0.5
        _WaterColor ("水：散乱光の色（RGB係数比）", Color) = (0.31, 0.82, 0.79, 1)
        _AbsorptionColor ("水：吸収する色（赤を上げると赤い光が減る）", Color) = (1, 0.25, 0.08, 1)
        _Density ("水：吸収の強さ", Float) = 0.25
        _SingleScattering ("水：散乱係数（1/m、0で無効）", Range(0, 4)) = 0.35
        _ScatteringAnisotropy ("水：太陽光の前方散乱（0で等方的）", Range(-0.9, 0.9)) = 0.6
        _ReflectionStrength ("水：表面反射倍率（1でフレネル反射）", Range(0, 2)) = 1
        _FoamIntensity ("泡：泡としてレンダリングする密度の閾値", Range(0, 1)) = 0.5
        [HDR] _FoamColor ("泡：色", Color) = (1, 1, 1, 1)
        _FoamBrightness ("泡：明るさ", Range(0, 5)) = 1
        _FoamLightingStrength ("泡：陰影の強さ", Range(0, 1)) = 0.8
        _FoamNoiseScale ("泡：ノイズの細かさ", Range(0.5, 20)) = 3.5
        _FoamNoiseStrength ("泡：境界の不規則さ", Range(0, 0.8)) = 0.35
        _FoamInteriorContrast ("泡：ノイズ内部のコントラスト", Range(0, 1)) = 0.65
        _CausticsTexture ("コースティクス：テクスチャ", 2D) = "white" {}
        _CausticsIntensity ("コースティクス：明るさ", Float) = 2.29
        _CausticsTexSize ("コースティクス：スケール", Float) = 3.47
        _CausticsDistortion ("コースティクス：波による歪み", Range(0, 2)) = 1
        _CausticsFocusDepth ("コースティクス：細波の集光距離 (m)", Range(0.02, 2)) = 0.35
        _CausticsWaveFocus ("コースティクス：SWEの集光変化", Range(0, 2)) = 0.75
        _CausticsFoamShadow ("コースティクス：泡の影", Range(0, 0.8)) = 0.25
        _CausticsAttenuation ("コースティクス：水中での減衰", Range(0, 1)) = 0.12
        _SkyReflectionTex ("環境：空テクスチャ", 2D) = "black" {}
        _HorizonFogColor ("環境：フォグの色", Color) = (0.45, 0.62, 0.68, 1)
        _HorizonFogStart ("環境：フォグ開始距離 (m)", Float) = 100
        _HorizonFogEnd ("環境：フォグ終了距離 (m)", Float) = 600
        _HorizonFogStrength ("環境：フォグの強さ", Range(0, 1)) = 1
        _LodBlendDistance ("LOD：詳細を省き始める距離 (m)", Float) = 30
        _FullQualityDistance ("LOD：詳細を省く距離 (m)", Float) = 90
        _SweFftBlendWidth ("LOD：SWEとFFTの境界でのブレンド幅 (m)", Range(1, 16)) = 8
        [HideInInspector] _WaveFadeStart ("Wave Fade Start", Float) = 0
        [HideInInspector] _WaveFadeEnd ("Wave Fade End", Float) = 0
        [HideInInspector] _StaticHorizon ("Static Horizon", Float) = 0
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
                return color;
            }

            float4 Frag(Varyings input) : SV_Target
            {
                float3 normalWS = normalize(input.normalWS);
                float cameraDistance = distance(_WorldSpaceCameraPos, input.positionWS);
                float fog = GetOceanFogWeight(cameraDistance);
                // 完全に霧で隠れる画素では、水中の色や反射を求める必要がない。
                [branch]
                if (fog >= 1.0f)
                    return float4(_HorizonFogColor.rgb, 1);

                float distantWeight = GetDistantWeight(cameraDistance);
                half4 color;
                [branch]
                if (distantWeight >= 1.0f)
                    color = ShadeDistantSurface(input.positionWS, normalWS);
                else {
                    color = ShadeSurface(input, normalWS);
                    if (distantWeight > 0.0f)
                        color = lerp(color, ShadeDistantSurface(input.positionWS, normalWS), distantWeight);
                }
                // LODのブレンド後に一度だけ適用し、詳細描画の水面にも同じ霧を掛ける。
                color.rgb = lerp(color.rgb, _HorizonFogColor.rgb, fog);
                return color;
            }
            ENDHLSL
        }
    }
}
