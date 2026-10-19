Shader "Hidden/REIMU/APICScreenSpace"
{
    Properties
    {
        _APICFoamIntensity ("APIC Foam Threshold", Float) = 0.4
        [HDR] _FoamColor ("Foam Color", Color) = (1, 1, 1, 1)
        _FoamBrightness ("Foam Brightness", Range(0, 5)) = 1
        _SSFROpacity ("SSFR Water Opacity", Range(0, 1)) = 0.85
        _SSFRCoreTransmission ("Dense Core Background Transmission", Range(0, 1)) = 0.65
        _SSFRCoreThickness ("Dense Core Thickness (Particle Diameters)", Range(1, 4)) = 1
        _ReflectionStrength ("Reflection Strength", Range(0, 10)) = 1
        _SkyReflectionTex ("Sky Reflection", 2D) = "black" {}
        _SkyReflectionRotation ("Sky Reflection Rotation", Range(0, 360)) = 95
        _SunGlintStrength ("Sun Glint Strength", Range(0, 100)) = 1
        _SunGlintSharpness ("Sun Glint Sharpness", Range(64, 2048)) = 512
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        HLSLINCLUDE
        #define USE_FULL_PRECISION_BLIT_TEXTURE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
        #include "Assets/Main/ShaderFunctions/SunGlint.hlsl"

        struct APICParticle
        {
            float3 position; float mass;
            float3 velocity; float age;
            float3 c1; float padC1;
            float3 c2; float padC2;
            float3 c3; float padC3;
        };

        StructuredBuffer<APICParticle> _ApicParticle;
        StructuredBuffer<uint> _ActiveParticleListRead;
        float _SSFRParticleRadius;
        float _SSFRBlurRadius;
        float _SSFRDepthEdgeScale;
        float _SSFROpacity;
        float _SSFRCoreTransmission;
        float _SSFRCoreThickness;
        float4 _SSFRInvSize;
        float4 _WaterColor;
        float4 _FoamColor;
        float _FoamBrightness;
        float _APICFoamIntensity;
        float _ReflectionStrength;
        float _SkyReflectionRotation;
        float _SunGlintStrength, _SunGlintSharpness;
        TEXTURE2D(_SkyReflectionTex);
        SAMPLER(sampler_SkyReflectionTex);
        TEXTURE2D_X_FLOAT(_SSFRFilteredDepth);
        TEXTURE2D_X_FLOAT(_SSFRParticleDepth);
        TEXTURE2D_X_FLOAT(_SSFRThickness);
        TEXTURE2D_X_FLOAT(_SSFRSceneDepth);

        struct ParticleVaryings
        {
            float4 positionCS : SV_POSITION;
            float3 centerVS : TEXCOORD0;
            float2 corner : TEXCOORD1;
        };

        ParticleVaryings ParticleVert(uint vertexID : SV_VertexID)
        {
            ParticleVaryings output;
            uint particleIndex = _ActiveParticleListRead[vertexID / 6];
            APICParticle particle = _ApicParticle[particleIndex];
            uint cornerIndex = vertexID % 6;
            float2 corners[6] = {
                float2(-1, -1), float2(1, -1), float2(-1, 1),
                float2(-1, 1), float2(1, -1), float2(1, 1)
            };
            output.corner = corners[cornerIndex];
            float3 worldPos = float3(particle.position.x, particle.position.z, particle.position.y);
            output.centerVS = TransformWorldToView(worldPos);

            _SSFRParticleRadius *= max(2 - worldPos.y, 1);
            float3 quadVS = output.centerVS + float3(output.corner * _SSFRParticleRadius, 0);
            output.positionCS = mul(UNITY_MATRIX_P, float4(quadVS, 1));
            if (particle.mass <= 0.0f)
                output.positionCS = float4(0, -99999, 0, 1);
            return output;
        }

        struct DepthOutput
        {
            float2 depthCoverage : SV_Target;
            float deviceDepth : SV_Depth;
        };

        DepthOutput ParticleDepth(ParticleVaryings input)
        {
            float r2 = dot(input.corner, input.corner);
            clip(1.0f - r2);
            float frontZ = input.centerVS.z + _SSFRParticleRadius * sqrt(1.0f - r2);
            float3 frontVS = float3(input.centerVS.xy + input.corner * _SSFRParticleRadius, frontZ);
            float4 clipPos = mul(UNITY_MATRIX_P, float4(frontVS, 1));
            DepthOutput output;
            output.depthCoverage = float2(-frontZ, 1.0f);
            output.deviceDepth = clipPos.z / clipPos.w;
            return output;
        }

        float ParticleThickness(ParticleVaryings input) : SV_Target
        {
            float r2 = dot(input.corner, input.corner);
            clip(1.0f - r2);
            return 2.0f * _SSFRParticleRadius * sqrt(1.0f - r2);
        }

        float4 FilterDepth(float2 uv, float2 direction, bool readRawThickness)
        {
            float4 center = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_PointClamp, uv);
            // 粒子が画面上で大きいときは、粒子の投影半径に合わせて深度だけを広く平滑化する。
            // 被覆率は従来の間隔で求め、外周のぼけ幅を粒子サイズに連動させない。
            float projectedRadius = center.x > 0.0f
                ? abs(UNITY_MATRIX_P._m11) * _SSFRInvSize.w * _SSFRParticleRadius / (2.0f * center.x)
                : 0.0f;
            float depthStep = min(max(_SSFRBlurRadius, projectedRadius / 3.0f), 16.0f);
            float depthSum = 0.0f;
            float depthWeight = 0.0f;
            float coverageSum = 0.0f;
            float thicknessSum = 0.0f;
            float spatialSum = 0.0f;
            float coreCoverage = 1.0f;

            [unroll] for (int i = -3; i <= 3; i++)
            {
                float2 sampleUV = uv + direction * i * depthStep;
                float4 sampleValue = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_PointClamp, sampleUV);
                float2 coverageUV = uv + direction * i * _SSFRBlurRadius;
                float4 coverageValue = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_PointClamp,
                    coverageUV);
                float coverageSample = coverageValue.g;
                // 水塊の輪郭から離れた画素だけを残す。横方向の結果を縦方向でも絞る。
                coreCoverage = min(coreCoverage, readRawThickness
                    ? coverageSample : coverageValue.a);
                float thicknessSample = readRawThickness
                    ? SAMPLE_TEXTURE2D_X(_SSFRThickness, sampler_LinearClamp, sampleUV).r
                    : sampleValue.b;
                float spatial = exp(-0.5f * i * i);
                float depthDifference = (center.x - sampleValue.x)
                    / max(_SSFRDepthEdgeScale, 0.01f);
                float edge = exp(-0.5f * depthDifference * depthDifference);
                float weight = spatial * saturate(sampleValue.y) * edge;
                depthSum += sampleValue.x * weight;
                depthWeight += weight;
                coverageSum += coverageSample * spatial;
                thicknessSum += thicknessSample * spatial;
                spatialSum += spatial;
            }
            return float4(depthWeight > 1e-5f ? depthSum / depthWeight : 0.0f,
                coverageSum / spatialSum, thicknessSum / spatialSum, coreCoverage);
        }

        float4 BlurHorizontal(Varyings input) : SV_Target
        {
            return FilterDepth(input.texcoord, float2(_SSFRInvSize.x, 0), true);
        }

        float4 BlurVertical(Varyings input) : SV_Target
        {
            return FilterDepth(input.texcoord, float2(0, _SSFRInvSize.y), false);
        }

        float4 Composite(Varyings input) : SV_Target
        {
            float2 uv = input.texcoord;
            float4 background = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv);
            float4 surface = SAMPLE_TEXTURE2D_X(_SSFRFilteredDepth, sampler_LinearClamp, uv);
            if (surface.x <= 0.0f || surface.y < 0.005f) return background;

            // 描画済みの水面も書き込まれた深度を使う。カメラ深度のコピーは
            // 不透明物だけを含む場合があり、水中の粒子を隠せない。
            float sceneEyeDepth = LinearEyeDepth(
                SAMPLE_TEXTURE2D_X(_SSFRSceneDepth, sampler_PointClamp, uv).r, _ZBufferParams);
            // 平滑化した輪郭が水面や地形の手前へにじんでも、元の粒子が
            // その奥なら描画しない。
            float rawParticleDepth = SAMPLE_TEXTURE2D_X(_SSFRParticleDepth,
                sampler_PointClamp, uv).r;
            bool hasSceneSurface = sceneEyeDepth < _ProjectionParams.z - 0.1f;
            if ((rawParticleDepth <= 0.0f && hasSceneSurface) ||
                (rawParticleDepth > 0.0f && rawParticleDepth >= sceneEyeDepth - 0.02f))
                return background;
            if (surface.x >= sceneEyeDepth - 0.02f) return background;

            float thickness = SAMPLE_TEXTURE2D_X(_SSFRThickness, sampler_LinearClamp, uv).r;
            float4 clipCenter = mul(UNITY_MATRIX_P, float4(0, 0, -surface.x, 1));
            float deviceDepth = clipCenter.z / clipCenter.w;
            float3 worldPos = ComputeWorldSpacePosition(uv, deviceDepth, UNITY_MATRIX_I_VP);
            float3 viewDirection = GetWorldSpaceNormalizeViewDir(worldPos);

            float3 normal = normalize(cross(ddy(worldPos), ddx(worldPos)));
            if (dot(normal, viewDirection) < 0.0f) normal = -normal;
            float3 reflectionDir = reflect(-viewDirection, normal);
            float s, c;
            sincos(radians(_SkyReflectionRotation), s, c);
            reflectionDir.xz = float2(c * reflectionDir.x - s * reflectionDir.z,
                s * reflectionDir.x + c * reflectionDir.z);
            float2 skyUV = float2(atan2(reflectionDir.x, reflectionDir.z) / (2.0f * PI) + 0.5f,
                asin(clamp(reflectionDir.y, -1.0f, 1.0f)) / PI + 0.5f);
            // APICの側面でもパノラマの地面色を拾わず、空の半球を反射する。
            skyUV.y = max(skyUV.y, 0.5f);
            float3 sky = SAMPLE_TEXTURE2D(_SkyReflectionTex, sampler_SkyReflectionTex, skyUV).rgb;

            // 粒子半径で厚みを正規化し、粒子を小さくしても中心の濃さを保つ。
            float coverage = smoothstep(0.015f, 0.15f, surface.y);
            // 内部は平滑化した厚みを使い、粒子の重なりによる濃さを球形の模様なしで残す。
            float interior = smoothstep(0.6f, 0.95f, surface.y);
            float smoothThickness = lerp(thickness, surface.z, interior);

            _SSFRParticleRadius *= max(2 - worldPos.y, 1);
            float normalizedThickness = max(smoothThickness
                / max(2.0f * _SSFRParticleRadius, 0.001f), coverage * 0.8f);
            float opticalDepth = -log(max(1.0f - saturate(_SSFROpacity), 0.001f));
            float waterOpacity = 1.0f - exp(-opticalDepth * normalizedThickness);
            float coreInterior = smoothstep(0.5f, 0.95f, surface.a);
            // 薄い飛沫と水塊の輪郭を泡色へ寄せ、厚い内部は水色を残す。
            float thinFoam = 1.0f - smoothstep(0.5f, 2.0f, normalizedThickness);
            float edgeFoam = 1.0f - coreInterior;
            float foam = saturate(max(thinFoam, edgeFoam) - _APICFoamIntensity);
            float3 color = lerp(_WaterColor.rgb, _FoamColor.rgb * _FoamBrightness, foam);
            float fresnel = pow(1.0f - saturate(dot(normal, viewDirection)), 3.0f);
            float reflectionAmount = saturate(_ReflectionStrength * (0.25f + 0.65f * fresnel)
                * (1.0f - foam));
            color = lerp(color, sky, reflectionAmount);

            float surfaceVisibility = smoothstep(0.02f, max(_SSFRParticleRadius * 0.5f, 0.05f),
                sceneEyeDepth - surface.x);
            // 泡は水の薄さに引きずられないようにし、飛沫の白さを保つ。
            // ぼかした被覆率は輪郭にのみ使い、粒子中心を二重に薄くしない。
            float foamOpacity = lerp(waterOpacity, max(waterOpacity, 0.75f), foam);
            float alpha = saturate(foamOpacity * coverage * surfaceVisibility);
            // 一粒分の厚みでは透過させず、輪郭から離れた密集部にだけ
            // 背後のSWEのコースティクスを通す。飛沫と泡の濃さは維持する。
            float coreThickness = smoothstep(_SSFRCoreThickness,
                _SSFRCoreThickness + 1.0f, normalizedThickness);
            float coreMask = coreThickness * coreInterior * (1.0f - foam);
            alpha *= 1.0f - saturate(_SSFRCoreTransmission) * coreMask;
            // 鏡面反射は薄い水面でも見えるため、厚みによる透明度とは分けて加算する。
            Light sun = GetMainLight();
            float3 sunGlint = EvaluateSunGlint(normal, viewDirection, sun.direction,
                sun.color, _SunGlintStrength, _SunGlintSharpness, foam);
            float3 result = lerp(background.rgb, color, alpha)
                + sunGlint * coverage * surfaceVisibility;
            return float4(result, background.a);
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
            Blend One One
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
            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment BlurHorizontal
            ENDHLSL
        }
        Pass
        {
            Name "BlurVertical"
            ZWrite Off
            ZTest Always
            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment BlurVertical
            ENDHLSL
        }
        Pass
        {
            Name "Composite"
            ZWrite Off
            ZTest Always
            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Composite
            ENDHLSL
        }
    }
}
