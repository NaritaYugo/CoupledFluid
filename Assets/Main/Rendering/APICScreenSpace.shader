Shader "Hidden/REIMU/ApicScreenSpace"
{
    Properties
    {
        _ApicFoamIntensity ("APIC Foam Threshold", Float) = 0.4
        [HDR] _FoamColor ("Foam Color", Color) = (1, 1, 1, 1)
        _FoamBrightness ("Foam Brightness", Range(0, 5)) = 1
        _SSFRSprayRadiusScale ("孤立した飛沫の半径倍率", Range(0.01, 1)) = 0.35
        _SSFRDensityThreshold ("水塊としてつなぐ密集度", Range(0.01, 1)) = 0.12
        _FoamNoiseScale ("泡ノイズの細かさ", Range(0.1, 20)) = 8
        _FoamNoiseStrength ("泡の境界の細部", Range(0, 1)) = 0.2
        _FoamInteriorContrast ("泡内部の明暗", Range(0, 1)) = 0.3
        _SSFROpacity ("SSFR Water Opacity", Range(0, 1)) = 0.85
        _SSFRCoreTransmission ("Dense Core Background Transmission", Range(0, 1)) = 0.65
        _SSFRCoreThickness ("Dense Core Thickness (Particle Diameters)", Range(1, 4)) = 1
        _SSFRRefractionStrength ("屈折の強さ", Range(0, 2)) = 1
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
        #include "Assets/Main/Rendering/ShaderFunctions/SunGlint.hlsl"
        #include "Assets/Main/Rendering/ShaderFunctions/WaterOptics.hlsl"
        #include "Assets/Main/Math/LinearSampler.hlsl"
        #include "Assets/Main/Math/Noise.hlsl"

        struct ApicParticle
        {
            float3 position; float mass;
            float3 velocity; float age;
            float3 c1; float padC1;
            float3 c2; float padC2;
            float3 c3; float padC3;
        };

        StructuredBuffer<ApicParticle> _ApicParticle;
        StructuredBuffer<uint> _ActiveParticleListRead;
        float _SSFRParticleRadius;
        float _SSFRBlurRadius;
        float _SSFRDepthEdgeScale;
        float _SSFRSprayRadiusScale;
        float _SSFRDensityThreshold;
        Texture3D<int> _ApicCellMassRead;
        float3 _SSFRGridOrigin;
        float3 _SSFRGridSize;
        float _SSFRCellSize;
        float _SSFRInverseAtomicScale;
        float _SSFROpacity;
        float _SSFRCoreTransmission;
        float _SSFRCoreThickness;
        float _SSFRRefractionStrength;
        float4 _SSFRInvSize;
        float4 _FoamColor;
        float _FoamBrightness;
        float _FoamNoiseScale, _FoamNoiseStrength, _FoamInteriorContrast;
        float _ApicFoamIntensity;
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
            nointerpolation float radius : TEXCOORD2;
            nointerpolation float density : TEXCOORD3;
        };

        float ParticleDensity(ApicParticle particle)
        {
            float3 gridPosition = (particle.position - _SSFRGridOrigin) / _SSFRCellSize;
            float3 distanceToEdge = min(gridPosition, (float3)_SSFRGridSize - gridPosition);
            float edgeDistance = min(distanceToEdge.x, min(distanceToEdge.y, distanceToEdge.z));
            // 領域外の弾道粒子は小さな飛沫として描く。端の質量を領域外へ引き延ばさない。
            if (edgeDistance <= 0.1f) return 0.0f;

            float3 coordinate = gridPosition - 0.5f;
            int3 baseIndex = (int3)floor(coordinate);
            float3 fraction = frac(coordinate);
            float mass = 0.0f;
            [unroll] for (int z = 0; z <= 1; z++)
            [unroll] for (int y = 0; y <= 1; y++)
            [unroll] for (int x = 0; x <= 1; x++)
            {
                int3 corner = int3(x, y, z);
                int3 index = clamp(baseIndex + corner, 0, (int3)_SSFRGridSize - 1);
                mass += (float)_ApicCellMassRead.Load(int4(index, 0))
                    * TrilinearWeight(fraction, corner) * _SSFRInverseAtomicScale;
            }

            // P2Gと同じ重みで読み、自分が書いた質量を除く。
            // 境界で複数の重みが同じセルへ集まる場合は、その軸の重みの和が1になる。
            float3 selfWeight = fraction * fraction + (1.0f - fraction) * (1.0f - fraction);
            if (baseIndex.x < 0 || baseIndex.x >= _SSFRGridSize.x - 1) selfWeight.x = 1.0f;
            if (baseIndex.y < 0 || baseIndex.y >= _SSFRGridSize.y - 1) selfWeight.y = 1.0f;
            if (baseIndex.z < 0 || baseIndex.z >= _SSFRGridSize.z - 1) selfWeight.z = 1.0f;
            float selfMass = particle.mass * selfWeight.x * selfWeight.y * selfWeight.z;
            float cellVolume = _SSFRCellSize * _SSFRCellSize * _SSFRCellSize;
            float density = max(mass - selfMass - _SSFRInverseAtomicScale, 0.0f)
                / max(cellVolume, 1e-6f);
            float connected = smoothstep(_SSFRDensityThreshold * 0.2f,
                _SSFRDensityThreshold, density);
            return connected * smoothstep(0.1f, 0.6f, edgeDistance);
        }

        float GetParticleRadius(float density)
        {
            return _SSFRParticleRadius * lerp(_SSFRSprayRadiusScale, 1.0f, density);
        }

        ParticleVaryings ParticleVert(uint vertexID : SV_VertexID)
        {
            ParticleVaryings output;
            uint particleIndex = _ActiveParticleListRead[vertexID / 6];
            ApicParticle particle = _ApicParticle[particleIndex];
            uint cornerIndex = vertexID % 6;
            float2 corners[6] = {
                float2(-1, -1), float2(1, -1), float2(-1, 1),
                float2(-1, 1), float2(1, -1), float2(1, 1)
            };
            output.corner = corners[cornerIndex];
            output.density = particle.mass > 0.0f ? ParticleDensity(particle) : 0.0f;
            output.radius = GetParticleRadius(output.density);
            float3 worldPos = float3(particle.position.x, particle.position.z, particle.position.y);
            output.centerVS = TransformWorldToView(worldPos);

            float3 quadVS = output.centerVS + float3(output.corner * output.radius, 0);
            output.positionCS = mul(UNITY_MATRIX_P, float4(quadVS, 1));
            if (particle.mass <= 0.0f)
                output.positionCS = float4(0, -99999, 0, 1);
            return output;
        }

        struct DepthOutput
        {
            // 深度・被覆率・密集度・半径。被覆率を先に掛け、空画素との補間で深度が手前へ寄らないようにする。
            float4 depthCoverage : SV_Target;
            float deviceDepth : SV_Depth;
        };

        DepthOutput ParticleDepth(ParticleVaryings input)
        {
            float r2 = dot(input.corner, input.corner);
            clip(1.0f - r2);
            float coverage = saturate((1.0f - r2) / max(fwidth(r2), 1e-4f));
            float frontZ = input.centerVS.z + input.radius * sqrt(1.0f - r2);
            float3 frontVS = float3(input.centerVS.xy + input.corner * input.radius, frontZ);
            float4 clipPos = mul(UNITY_MATRIX_P, float4(frontVS, 1));
            DepthOutput output;
            output.depthCoverage = float4(-frontZ, 1.0f, input.density, input.radius) * coverage;
            output.deviceDepth = clipPos.z / clipPos.w;
            return output;
        }

        float ParticleThickness(ParticleVaryings input) : SV_Target
        {
            float r2 = dot(input.corner, input.corner);
            clip(1.0f - r2);
            return 2.0f * input.radius * sqrt(1.0f - r2);
        }

        float4 FilterDepth(float2 uv, float2 direction, bool readRawThickness)
        {
            float4 center = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv);
            // 元の粒子がない画素へ、離れたサンプルの像を増やさない。
            if (center.y <= 1e-5f) return 0.0f;
            float centerDepth = center.x / center.y;
            // 最初のパスは粒子の密集度、次のパスは横方向に平滑化した密集度を読む。
            float density = saturate((readRawThickness ? center.b : center.a) / center.y);
            float centerRadius = GetParticleRadius(density);
            float projectedRadius = abs(UNITY_MATRIX_P._m11) * _SSFRInvSize.w
                * centerRadius / max(2.0f * centerDepth, 1e-5f);
            // 近距離では粒子が大きく映るので、深度のぼかし幅も投影半径に合わせて広げる。
            // 読み取り点は最大17点に保ち、泡の輪郭を決める被覆率は隣接画素から別に求める。
            float depthSigma = lerp(0.5f,
                clamp(max(_SSFRBlurRadius, projectedRadius / 3.0f), 0.5f, 64.0f), density);
            float depthStep = max(1.0f, depthSigma / 4.0f);
            float kernelSigma = depthSigma / depthStep;
            float coverageSigma = min(depthSigma, 1.25f);
            int filterRadius = (int)ceil(2.0f * kernelSigma);
            float depthSum = 0.0f;
            float depthWeight = 0.0f;
            float coverageSum = 0.0f;
            float thicknessSum = 0.0f;
            float spatialSum = 0.0f;
            float coverageWeight = 0.0f;
            float densitySum = 0.0f;

            [loop] for (int i = -filterRadius; i <= filterRadius; i++)
            {
                float2 sampleUV = uv + direction * (i * depthStep);
                float4 sampleValue = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, sampleUV, 0);
                float sampleDepth = sampleValue.x / max(sampleValue.y, 1e-5f);
                float thicknessSample = readRawThickness
                    ? SAMPLE_TEXTURE2D_X_LOD(_SSFRThickness, sampler_LinearClamp, sampleUV, 0).r
                    : sampleValue.b;
                float spatial = exp(-0.5f * i * i / (kernelSigma * kernelSigma));
                float depthDifference = (centerDepth - sampleDepth)
                    / max(_SSFRDepthEdgeScale, 0.01f);
                float edge = exp(-0.5f * depthDifference * depthDifference);
                float weight = spatial * saturate(sampleValue.y) * edge;
                depthSum += sampleDepth * weight;
                depthWeight += weight;
                float sampleDensity = (readRawThickness ? sampleValue.b : sampleValue.a)
                    / max(sampleValue.y, 1e-5f);
                densitySum += sampleDensity * weight;
                // 被覆率を飛び飛びに読むと、孤立粒子の複製が格子状に並ぶ。
                // 深度の広い読み取り間隔を、輪郭のフィルターには使わない。
                if (abs(i) <= 3)
                {
                    float coverageSample = sampleValue.y;
                    if (depthStep > 1.0f)
                        coverageSample = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp,
                            uv + direction * i, 0).y;
                    float coverageSpatial = exp(-0.5f * i * i / (coverageSigma * coverageSigma));
                    coverageSum += coverageSample * coverageSpatial;
                    coverageWeight += coverageSpatial;
                }
                thicknessSum += thicknessSample * spatial;
                spatialSum += spatial;
            }
            float coverage = coverageSum / coverageWeight;
            // 深度と密集度は、次のパスと拡大時にも無効画素を混ぜず補間できる形式にする。
            // 密集度も平滑化し、手前に来た粒子の切り替わりが泡色の境界として残るのを避ける。
            return float4(depthSum / max(depthWeight, 1e-5f) * coverage,
                coverage, thicknessSum / spatialSum,
                densitySum / max(depthWeight, 1e-5f) * coverage);
        }

        float4 BlurHorizontal(Varyings input) : SV_Target
        {
            return FilterDepth(input.texcoord, float2(_SSFRInvSize.x, 0), true);
        }

        float4 BlurVertical(Varyings input) : SV_Target
        {
            return FilterDepth(input.texcoord, float2(0, _SSFRInvSize.y), false);
        }

        float3 RefractBackground(float2 uv, float3 background, float sceneDeviceDepth,
            float3 surfaceWS, float3 normalWS, float3 viewDirectionWS, float thickness, float coreMask)
        {
            if (_SSFRRefractionStrength <= 0.0f || coreMask <= 0.001f) return background;

            // 再構成した面で視線を屈折させ、水塊内を進む間の横ずれを求める。
            float3 incidentVS = -TransformWorldToViewDir(viewDirectionWS, true);
            float3 normalVS = TransformWorldToViewDir(normalWS, true);
            float3 refractedVS = refract(incidentVS, normalVS, 1.0f / 1.333f);
            if (refractedVS.z >= -0.1f) return background;

            float3 surfaceVS = TransformWorldToView(surfaceWS);
            float3 receiverWS = ComputeWorldSpacePosition(uv, sceneDeviceDepth, UNITY_MATRIX_I_VP);
            float3 receiverVS = TransformWorldToView(receiverWS);
            float waterDepth = min(max(thickness, 0.0f), max(surfaceVS.z - receiverVS.z, 0.0f));
            float3 displacementVS = waterDepth * (refractedVS / -refractedVS.z
                - incidentVS / max(-incidentVS.z, 0.1f));
            float3 samplePositionVS = receiverVS + displacementVS * (_SSFRRefractionStrength * coreMask);
            float2 refractedUV = ComputeNormalizedDeviceCoordinates(samplePositionVS, UNITY_MATRIX_P);

            // 画面外や大きく傾いた面から、離れた背景を引き込まないようにする。
            float2 offset = refractedUV - uv;
            offset *= min(1.0f, 0.05f * rsqrt(max(dot(offset, offset), 1e-8f)));
            refractedUV = uv + offset;
            float2 border = _SSFRInvSize.xy * 0.5f;
            if (any(refractedUV < border) || any(refractedUV > 1.0f - border)) return background;

            // 屈折先が水面より手前の人物や地形なら、元の背景を使う。
            float refractedDepth = LinearEyeDepth(SAMPLE_TEXTURE2D_X(
                _SSFRSceneDepth, sampler_PointClamp, refractedUV).r, _ZBufferParams);
            float depthMargin = refractedDepth + surfaceVS.z - 0.02f;
            if (depthMargin <= 0.0f) return background;
            float visibility = saturate(depthMargin / max(_SSFRParticleRadius * 0.5f, 0.05f));
            float3 refractedBackground = SAMPLE_TEXTURE2D_X_LOD(
                _BlitTexture, sampler_LinearClamp, refractedUV, 0).rgb;
            return lerp(background, refractedBackground, visibility);
        }

        float4 Composite(Varyings input) : SV_Target
        {
            float2 uv = input.texcoord;
            float4 background = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv);
            float4 surface = SAMPLE_TEXTURE2D_X(_SSFRFilteredDepth, sampler_LinearClamp, uv);
            if (surface.x <= 0.0f || surface.y < 0.005f) return background;
            surface.x /= surface.y;
            float surfaceDensity = saturate(surface.a / surface.y);
            float particleRadius = max(GetParticleRadius(surfaceDensity), 0.001f);

            // 遮蔽物で隣の画素が早期終了する前に、連続した水面から法線を求める。
            float4 clipCenter = mul(UNITY_MATRIX_P, float4(0, 0, -surface.x, 1));
            float deviceDepth = clipCenter.z / clipCenter.w;
            float3 worldPos = ComputeWorldSpacePosition(uv, deviceDepth, UNITY_MATRIX_I_VP);
            float3 viewDirection = GetWorldSpaceNormalizeViewDir(worldPos);
            float3 normal = normalize(cross(ddy(worldPos), ddx(worldPos)));
            if (dot(normal, viewDirection) < 0.0f) normal = -normal;

            // 描画済みの水面も書き込まれた深度を使う。カメラ深度のコピーは
            // 不透明物だけを含む場合があり、水中の粒子を隠せない。
            float sceneDeviceDepth = SAMPLE_TEXTURE2D_X(_SSFRSceneDepth, sampler_PointClamp, uv).r;
            float sceneEyeDepth = LinearEyeDepth(sceneDeviceDepth, _ZBufferParams);
            // 平滑化した輪郭が水面や地形の手前へにじんでも、元の粒子が
            // その奥なら描画しない。
            float4 rawParticle = SAMPLE_TEXTURE2D_X(_SSFRParticleDepth, sampler_PointClamp, uv);
            float rawParticleDepth = rawParticle.r / max(rawParticle.g, 1e-5f);
            bool hasSceneSurface = sceneEyeDepth < _ProjectionParams.z - 0.1f;
            if ((rawParticleDepth <= 0.0f && hasSceneSurface) ||
                (rawParticleDepth > 0.0f && rawParticleDepth >= sceneEyeDepth - 0.02f))
                return background;
            if (surface.x >= sceneEyeDepth - 0.02f) return background;

            float thickness = SAMPLE_TEXTURE2D_X(_SSFRThickness, sampler_LinearClamp, uv).r;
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

            float normalizedThickness = max(smoothThickness
                / (2.0f * particleRadius), coverage * 0.8f);
            float opticalDepth = -log(max(1.0f - saturate(_SSFROpacity), 0.001f));
            float waterOpacity = 1.0f - exp(-opticalDepth * normalizedThickness);
            // 平滑化した被覆率から内側を判定し、横・縦の最小値による四角い泡帯を避ける。
            float coreInterior = smoothstep(0.8f, 0.995f, surface.y);
            // 薄い飛沫と水塊の輪郭を泡色へ寄せ、厚い内部は水色を残す。
            float thinFoam = 1.0f - smoothstep(0.5f, 2.0f, normalizedThickness);
            float edgeFoam = 1.0f - coreInterior;
            float foam = saturate(max(thinFoam, edgeFoam) - _ApicFoamIntensity);
            float spray = 1.0f - surfaceDensity;
            // 孤立した白い飛沫では、元の球面に沿う鏡面反射を残さない。
            foam = lerp(foam, 1.0f, spray);

            float foamLightness = 1.0f;
            if (foam > 0.001f && (_FoamNoiseStrength > 0.0f || _FoamInteriorContrast > 0.0f))
            {
                // 高さも混ぜた斜めの投影で、側面の模様が縦縞になるのを避ける。
                // SWEと同じノイズを一度だけ評価し、泡の境界と内部の明暗に使う。
                float2 noisePosition = float2(worldPos.x + worldPos.y * 0.61f,
                    worldPos.z + worldPos.y * 0.37f) * _FoamNoiseScale;
                float footprint = length(fwidth(noisePosition));
                float noise = FractalRidgeNoise2D(noisePosition, footprint);
                float detail = (noise - 0.5f) * _FoamNoiseStrength;
                foam = saturate(foam + detail * (4.0f * foam * (1.0f - foam)) * (1.0f - spray));
                foamLightness = lerp(1.0f, 0.7f + 0.5f * smoothstep(0.25f, 0.75f, noise),
                    _FoamInteriorContrast);
            }
            float surfaceVisibility = smoothstep(0.02f, max(particleRadius * 0.5f, 0.05f),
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
            // 背後のSWEが描いたコースティクスも、背景と一緒に水塊越しに歪ませる。
            if (hasSceneSurface && coreMask > 0.001f)
            {
                background.rgb = RefractBackground(uv, background.rgb, sceneDeviceDepth,
                    worldPos, normal, viewDirection, smoothThickness, coreMask);
            }
            // 水塊でもSWE・FFTと共通の吸収と散乱を使う。鉛直の光路は視線の傾きで近似する。
            WaterOptics optics = EvaluateWaterOptics(smoothThickness,
                smoothThickness * abs(viewDirection.y));
            float3 waterColor = ApplyWaterOptics(background.rgb, optics);
            float3 color = lerp(waterColor,
                _FoamColor.rgb * (_FoamBrightness * foamLightness), foam);
            float fresnel = pow(1.0f - saturate(dot(normal, viewDirection)), 3.0f);
            float reflectionAmount = saturate(_ReflectionStrength * (0.25f + 0.65f * fresnel)
                * (1.0f - foam));
            color = lerp(color, sky, reflectionAmount);
            // 中央の透過を強めても水中の光の減衰は残す。白い飛沫には掛けない。
            background.rgb = lerp(background.rgb, waterColor,
                coreMask * coverage * surfaceVisibility);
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
