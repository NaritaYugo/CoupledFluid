Shader "Hidden/CoupledFluid/ApicScreenSpace"
{
    Properties
    {
        _SSFROpacity ("水：不透明度", Range(0, 1)) = 0.85
        [HDR] _SSFRReflectionColor ("水面：反射に使う空の色", Color) = (0.48799, 0.676574, 0.905427, 1)
        _SSFRReflectionScale ("水：反射の強さ", Range(0, 1)) = 1
        _ApicFoamIntensity ("泡：泡としてレンダリングする密度の閾値", Float) = 0.4
        _SSFRSprayRadiusScale ("泡：孤立した粒子の半径倍率", Range(0.01, 1)) = 0.35
        _SSFRFoamConnectionScale ("泡：泡として繋ぐ最低密度", Range(0.01, 1)) = 0.45
        [HDR] _FoamColor ("泡：色", Color) = (1, 1, 1, 1)
        _FoamBrightness ("泡：明るさ", Range(0, 5)) = 1
        _SSFRFoamLightingStrength ("泡：陰影の強さ", Range(0, 1)) = 0.8
        _SSFRDensityThreshold ("水：水面として繋ぐ最低密度", Range(0.01, 1)) = 0.12
        _SSFRSweFullAngle ("SWE接続：SWE背景を全面的に使う俯角（度）", Range(0, 90)) = 10
        _SSFRSweZeroAngle ("SWE接続：SWE背景を使わなくなる俯角（度）", Range(0, 90)) = 35
        _SSFRSeamBlendWidth ("SWE接続：SWEとの接続ぼかし幅（m、0で無効）", Range(0, 2)) = 0.4
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        HLSLINCLUDE
        #include "Assets/Scripts/Rendering/Apic/ApicSurface.hlsl"
        #include "Assets/Scripts/Rendering/Apic/ApicScreenSpacePasses.hlsl"

        float4 Composite(Varyings input) : SV_Target {
            ApicSurfaceData s;
            if (!GetApicSurfaceData(input, s)) return 0;

            // 屈折して届く背景を、水中の光路に応じて減衰させる
            float3 water = s.waterBackground * s.transmittance;
            float3 foam = _FoamColor.rgb * _FoamBrightness;
            foam *= s.foamLighting;
            float3 color = lerp(water, foam, s.foamCoverage);
            
            // 界面の反射も含め、水と泡の色を乗算済みアルファで蓄積する。
            float t = (1 - s.foamCoverage) * s.coverage * s.visibility;
            float3 result = lerp(water * t, color, s.opacity);
            float opacity = lerp(t, 1.0f, s.opacity);
            result = lerp(result, _SSFRReflectionColor.rgb, s.reflectionWeight);
            opacity = lerp(opacity, 1.0f, s.reflectionWeight);
            return float4(result, opacity) * s.seamVisibility;
        }

        float4 CompositeFoam(Varyings input) : SV_Target {
            ApicFoamData foam = GetApicFoamData(input);
            float3 color = _FoamColor.rgb * _FoamBrightness;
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
            Name "BlendIntoCamera"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend One OneMinusSrcAlpha, Zero One
            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment FragBilinear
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
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex ScreenVert
            #pragma fragment CompositeFoam
            ENDHLSL
        }
    }
}
