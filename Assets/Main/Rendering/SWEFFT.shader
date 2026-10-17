Shader "REIMU/SWEFFT"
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

        _FoamTexure ("Foam Texture", 2D) = "white" {}
        _CausticsTexture ("Caustics Texture", 2D) = "white" {}
        _WaterColor ("Water Color", Color) = (0.31, 0.82, 0.79, 1)
        _FoamIntensity ("Foam Threshold", Float) = 0.1
        _FoamTexSize ("Foam Texture Scale", Float) = 0.89
        _CausticsIntensity ("Caustics Intensity", Float) = 2.29
        _CausticsTexSize ("Caustics Texture Scale", Float) = 3.47
        _Density ("Water Density", Float) = 0.04
        _ReflectionStrength ("Reflection Strength", Range(0, 2)) = 1
        _SkyReflectionTex ("Sky Reflection", 2D) = "black" {}
        _SkyReflectionRotation ("Sky Reflection Rotation", Range(0, 360)) = 95
        _FullQualityDistance ("Full Detail Distance (m)", Float) = 90
        _LodBlendDistance ("Detail Blend Distance (m)", Float) = 30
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
            #include "Assets/Main/ShaderFunctions/SWEFFTFunctions.hlsl"
            #include "Assets/Main/ShaderFunctions/FluidSurface.hlsl"

            float _Size0, _Size1, _Size2;
            float _MeshSize, _CurrentGridSize;
            float _SweWidth, _dxSwe;
            float4 _WorldOffset;
            TEXTURE2D(_SkyReflectionTex);
            SAMPLER(sampler_SkyReflectionTex);
            float _SkyReflectionRotation;
            float _FullQualityDistance, _LodBlendDistance;

            struct Attributes
            {
                float3 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float eyeDepth : TEXCOORD1;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                float3 worldPos = TransformObjectToWorld(input.positionOS);
                float3 morphedPos;
                GetClipmapMorph_float(worldPos, TransformObjectToWorld(float3(0, 0, 0)),
                    _MeshSize, _CurrentGridSize, morphedPos);
                GetUnifiedOcean_float(morphedPos, _Size0, _Size1, _Size2,
                    _SweWidth, _dxSwe, _WorldOffset.xy, output.positionWS);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.eyeDepth = -TransformWorldToView(output.positionWS).z;
                return output;
            }

            half4 ApplySkyReflection(half4 color, float3 worldPos, float3 normalWS, float foamCoverage)
            {
                // The scene uses a panoramic 2D skybox, which may not provide a
                // usable reflection-probe cubemap. Sample that panorama directly.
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

            half4 ShadeDistantSurface(float3 worldPos, float3 normalWS)
            {
                // Distant water keeps the sky reflection but skips scene depth,
                // opaque color, foam, caustics and the PBR lighting path.
                half4 water = half4(_WaterColor.rgb, 1.0);
                return ApplySkyReflection(water, worldPos, normalWS, 0.0);
            }

            float4 Frag(Varyings input) : SV_Target
            {
                float3 normalWS = normalize(cross(ddy(input.positionWS), ddx(input.positionWS)));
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

                [branch]
                if (distantWeight > 0.0)
                    return lerp(nearColor, ShadeDistantSurface(input.positionWS, normalWS), distantWeight);

                return nearColor;
            }
            ENDHLSL
        }
    }
}
