Shader "REIMU/APICMesh"
{
    Properties
    {
        _APICFoamIntensity ("APIC Foam Threshold", Float) = 0.4
        _FoamTexure ("Foam Texture", 2D) = "white" {}
        _CausticsTexture ("Caustics Texture", 2D) = "white" {}
        _WaterColor ("Water Color", Color) = (0, 0, 0, 1)
        _FoamIntensity ("Foam Threshold", Float) = 0
        _FoamTexSize ("Foam Texture Scale", Float) = 0
        [HDR] _FoamColor ("Foam Color", Color) = (1, 1, 1, 1)
        _FoamBrightness ("Foam Brightness", Range(0, 5)) = 1
        _CausticsIntensity ("Caustics Intensity", Float) = 1
        _CausticsTexSize ("Caustics Texture Scale", Float) = 1
        _Density ("Water Density / Alpha", Float) = 0
        _SSFROpacity ("SSFR Water Opacity", Range(0, 1)) = 0.85
        _ReflectionStrength ("Reflection Strength", Range(0, 2)) = 0.5
    }

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent" }
        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Assets/Main/ShaderFunctions/SWEFFTFunctions.hlsl"
            #include "Assets/Main/ShaderFunctions/APICMeshFunctions.hlsl"
            #include "Assets/Main/ShaderFunctions/FluidSurface.hlsl"

            float _APICFoamIntensity;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float foamValue : TEXCOORD2;
                float eyeDepth : TEXCOORD3;
            };

            Varyings Vert(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID)
            {
                Varyings output;
                float3 positionOS, normalOS, velocityData;
                GetFluidData_float(vertexID, instanceID, positionOS, normalOS, velocityData);
                output.positionWS = TransformObjectToWorld(positionOS);
                output.normalWS = TransformObjectToWorldNormal(normalOS);
                output.foamValue = velocityData.x;
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.eyeDepth = -TransformWorldToView(output.positionWS).z;
                return output;
            }

            float4 Frag(Varyings input) : SV_Target
            {
                float foamMask = smoothstep(_APICFoamIntensity,
                    _APICFoamIntensity + 0.05, input.foamValue);

                FluidSurfaceData surface = EvaluateFluidSurface(input.positionWS,
                    -normalize(input.normalWS), input.positionCS, input.eyeDepth, foamMask, true);
                    
                // 泡の発光を加え、泡の部分を完全に不透明にする。
                surface.emission += _FoamColor.rgb * _FoamBrightness * foamMask;
                surface.alpha = lerp(surface.alpha, 1.0, foamMask);
                return ShadeFluidSurface(surface, input.positionWS, -normalize(input.normalWS), input.positionCS, true);
            }
            ENDHLSL
        }
    }
}
