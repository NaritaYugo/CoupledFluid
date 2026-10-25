Shader "Hidden/REIMU/ApicScreenSpace"
{
    Properties
    {
        _ApicFoamIntensity ("APIC Foam Threshold", Float) = 0.4
        [HDR] _FoamColor ("Foam Color", Color) = (1, 1, 1, 1)
        _FoamBrightness ("Foam Brightness", Range(0, 5)) = 1
        _SSFRSprayRadiusScale ("孤立した泡・飛沫の半径倍率", Range(0.01, 1)) = 0.35
        _SSFRFoamConnectionScale ("集まった泡の結合半径倍率", Range(0.01, 1)) = 0.45
        _SSFRDensityThreshold ("水面を構成する粒子の最低密集度", Range(0.01, 1)) = 0.12
        _FoamNoiseScale ("泡ノイズの細かさ", Range(0.1, 20)) = 8
        _FoamNoiseStrength ("泡の境界の細部", Range(0, 1)) = 0.2
        _FoamInteriorContrast ("泡内部の明暗", Range(0, 1)) = 0.3
        _SSFRFoamLightingStrength ("泡の陰影の強さ", Range(0, 1)) = 0.8
        _SSFROpacity ("SSFRの不透明度", Range(0, 1)) = 0.85
        _SSFRReflectionScale ("APICの反射の強さ（表面・内部）", Range(0, 1)) = 1
        [HDR] _SSFRReflectionColor ("APICの反射色（空の平均色）", Color) = (0.48799, 0.676574, 0.905427, 1)
        _SSFRSweFullAngle ("SWE背景を全面的に使う俯角（度）", Range(0, 90)) = 10
        _SSFRSweZeroAngle ("SWE背景を使わなくなる俯角（度）", Range(0, 90)) = 35
        _SSFRSeamBlendWidth ("SWEとの接続ぼかし幅（m、0で無効）", Range(0, 2)) = 0.4
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        HLSLINCLUDE
        #include "Assets/Scripts/Rendering/Apic/ApicSurface.hlsl"
        #include "Assets/Scripts/Rendering/Apic/ApicScreenSpacePasses.hlsl"

        float4 Composite(Varyings input) : SV_Target
        {
            ApicSurfaceData surface;
            if (!GetApicSurfaceData(input, surface)) return surface.sceneColor;

            // 屈折して届く背景を、水中の光路に応じて減衰させる。
            float3 water = surface.waterBackground * surface.transmittance;
            float3 color = water;
            if (surface.foamCoverage > 0.001f)
            {
                float3 foam = _FoamColor.rgb * (_FoamBrightness * surface.foamLightness);
                foam *= surface.foamLighting;
                color = lerp(water, foam, surface.foamCoverage);
            }
            // 輪郭の被覆率と不透明度で背景へ合成し、界面の反射を足す。
            float3 background = lerp(surface.sceneColor.rgb, water,
                (1.0f - surface.foamCoverage) * surface.coverage * surface.visibility);
            float3 result = lerp(background, color, surface.opacity);
            if (surface.reflectionWeight > 0.001f)
                result = lerp(result, _SSFRReflectionColor.rgb, surface.reflectionWeight);
            result = lerp(surface.sceneColor.rgb, result, surface.seamVisibility);
            return float4(result, surface.sceneColor.a);
        }

        float4 CompositeFoam(Varyings input) : SV_Target
        {
            ApicFoamData foam = GetApicFoamData(input);
            float3 color = _FoamColor.rgb * (_FoamBrightness * foam.lightness);
            return float4(color * foam.lighting, foam.opacity);
        }
        ENDHLSL

        Pass
        {
            Name "ParticleDepth"
            ZWrite On
            ZTest LEqual
            Cull Off
            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex ParticleVert
            #pragma fragment ParticleDepth
            ENDHLSL
        }
        Pass
        {
            Name "ParticleThickness"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend 0 One One
            BlendOp 0 Add
            Blend 1 One One
            BlendOp 1 Max
            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex ParticleVert
            #pragma fragment ParticleThickness
            ENDHLSL
        }
        Pass
        {
            Name "BlurHorizontal"
            ZWrite Off
            ZTest Always
            Cull Off
            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex ScreenVert
            #pragma fragment BlurHorizontal
            ENDHLSL
        }
        Pass
        {
            Name "BlurVertical"
            ZWrite Off
            ZTest Always
            Cull Off
            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex ScreenVert
            #pragma fragment BlurVertical
            ENDHLSL
        }
        Pass
        {
            Name "Composite"
            ZWrite Off
            ZTest Always
            Cull Off
            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex ScreenVert
            #pragma fragment Composite
            ENDHLSL
        }
        Pass
        {
            Name "CopyOutsideTiles"
            ZWrite Off
            ZTest Always
            Cull Off
            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment CopyOutsideTiles
            ENDHLSL
        }
        Pass
        {
            Name "Spray"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend One One
            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex SprayVert
            #pragma fragment Spray
            ENDHLSL
        }
        Pass
        {
            Name "CompositeFoam"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha, Zero One
            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex ScreenVert
            #pragma fragment CompositeFoam
            ENDHLSL
        }
    }
}
