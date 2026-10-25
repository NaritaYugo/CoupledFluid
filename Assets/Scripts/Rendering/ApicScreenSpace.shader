Shader "Hidden/REIMU/ApicScreenSpace"
{
    Properties
    {
        // 色の型もSWEと揃える。値の編集はSWEFFTマテリアルで行う。
        [HideInInspector] _WaterColor ("共通の水の色", Color) = (0.31, 0.82, 0.79, 1)
        [HideInInspector] _AbsorptionColor ("共通の吸収色", Color) = (1, 0.25, 0.08, 1)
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
        _SSFROpacity ("SSFR Water Opacity", Range(0, 1)) = 0.85
        _SSFRReflectionScale ("APICの反射の強さ（表面・内部）", Range(0, 1)) = 1
        [HDR] _SSFRReflectionColor ("APICの反射色（空の平均色）", Color) = (0.48799, 0.676574, 0.905427, 1)
        _SSFRScatteringScale ("APICの散乱光の明るさ", Range(0, 1)) = 1
        [Enum(Off,0,Environment,1,Transmittance,2,BackNormal,3,AirExit,4,Scattering,5,AmbientLight,6)]
        _SSFRDebugView ("SSFRの光学デバッグ表示", Float) = 0
        _SSFRSweFullAngle ("SWE背景を全面的に使う俯角（度）", Range(0, 90)) = 10
        _SSFRSweZeroAngle ("SWE背景を使わなくなる俯角（度）", Range(0, 90)) = 35
        _SSFRSeamBlendWidth ("SWEとの接続ぼかし幅（m、0で無効）", Range(0, 2)) = 0.4
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        HLSLINCLUDE
        #define USE_FULL_PRECISION_BLIT_TEXTURE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
        #include "Assets/Scripts/Rendering/ShaderFunctions/WaterOptics.hlsl"
        #include "Assets/Scripts/Math/LinearSampler.hlsl"
        #include "Assets/Scripts/Math/Noise.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
        Texture2D<float4> _SweStateRead;
        float _SweFftBlendWidth;
        float _FoamIntensity;
        // 内部反射の反復中には画素の微分が定義できないため、模様のLODを明示する。
        #define CAUSTICS_EXPLICIT_LOD
        #include "Assets/Scripts/Rendering/ShaderFunctions/Caustics.hlsl"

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
        float _SSFRFoamConnectionScale;
        float _SSFRDensityThreshold;
        Texture2D<float2> _ApicSurfaceDensityRead;
        uint _ApicSurfaceDensityWidth;
        float _SSFROpacity;
        float _SSFRReflectionScale;
        float4 _SSFRReflectionColor;
        float _SSFRScatteringScale;
        float _SSFRDebugView;
        float _SSFRSweFullAngle, _SSFRSweZeroAngle;
        float _SSFRSeamBlendWidth;
        float4 _SSFRInvSize;
        float4 _FoamColor;
        float _FoamBrightness;
        float _FoamNoiseScale, _FoamNoiseStrength, _FoamInteriorContrast;
        float _SSFRFoamLightingStrength;
        float _ApicFoamIntensity;
        TEXTURE2D_X_FLOAT(_SSFRFilteredDepth);
        TEXTURE2D_X_FLOAT(_SSFRParticleDepth);
        TEXTURE2D_X_FLOAT(_SSFRThickness);
        TEXTURE2D_X_FLOAT(_SSFROpticalThickness);
        TEXTURE2D_X_FLOAT(_SSFRBackDepth);
        TEXTURE2D_X_FLOAT(_SSFRSceneDepth);
        Texture2D<uint2> _SSFRScreenTiles;
        Texture2D<uint> _SSFRScreenTileMask;
        float _SSFRUseTiles;
        float4 _SSFROutputTexelSize;
        // 密度0.5の輪郭が指定半径付近になるよう、滑らかな重みの支持範囲を広げる。
        static const float FOAM_SUPPORT_SCALE = 1.85f;

        float SampleOpaqueDepth(float2 uv)
        {
            uv = ClampAndScaleUVForBilinear(UnityStereoTransformScreenSpaceTex(uv),
                _CameraDepthTexture_TexelSize.xy);
            return SAMPLE_TEXTURE2D_X_LOD(_CameraDepthTexture, sampler_PointClamp, uv, 0).r;
        }

        float3 SampleOpaqueColor(float2 uv)
        {
            uv = ClampAndScaleUVForBilinear(UnityStereoTransformScreenSpaceTex(uv),
                _CameraOpaqueTexture_TexelSize.xy);
            return SAMPLE_TEXTURE2D_X_LOD(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, uv, 0).rgb;
        }

        float2 ScreenUV(Varyings input)
        {
            // 三角形の大きさによるUV補間の丸め差を、法線の微分へ持ち込まない。
            // 動的解像度などの従来経路ではBlitterのスケール・バイアスを保つ。
            if (_SSFROutputTexelSize.x <= 0.0f) return input.texcoord;
            return input.positionCS.xy * _SSFROutputTexelSize.xy;
        }

        Varyings ScreenVert(Attributes input, uint instanceID : SV_InstanceID)
        {
            if (_SSFRUseTiles == 0.0f) return Vert(input);
            Varyings output = (Varyings)0;
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
            uint columns = ((uint)_SSFRInvSize.z + 15) / 16;
            uint2 origin = _SSFRScreenTiles.Load(int3(instanceID % columns, instanceID / columns, 0));
            float2 corners[6] = {
                float2(0, 0), float2(1, 0), float2(0, 1),
                float2(0, 1), float2(1, 0), float2(1, 1)
            };
            float2 uv = min(origin + corners[input.vertexID] * 16.0f, _SSFRInvSize.zw) * _SSFRInvSize.xy;
            output.positionCS = float4(uv * 2.0f - 1.0f, 0, 1);
            #if UNITY_UV_STARTS_AT_TOP
                output.positionCS.y = -output.positionCS.y;
            #endif
            output.texcoord = uv;
            return output;
        }

        struct ParticleVaryings
        {
            float4 positionCS : SV_POSITION;
            float3 centerVS : TEXCOORD0;
            float2 corner : TEXCOORD1;
            nointerpolation float radius : TEXCOORD2;
            nointerpolation float volumeDensity : TEXCOORD3;
        };

        float ParticleDensity(uint particleIndex)
        {
            uint2 texel = uint2(particleIndex % _ApicSurfaceDensityWidth,
                particleIndex / _ApicSurfaceDensityWidth);
            float2 cached = _ApicSurfaceDensityRead.Load(int3(texel, 0));
            return cached.x * cached.y;
        }

        ParticleVaryings BuildParticleVertex(uint vertexID, bool spray)
        {
            ParticleVaryings output = (ParticleVaryings)0;
            uint particleIndex = _ActiveParticleListRead[vertexID / 6];
            ApicParticle particle = _ApicParticle[particleIndex];
            float density = ParticleDensity(particleIndex);
            bool liquid = density >= _SSFRDensityThreshold;
            // 水面用と泡用は粒子単位で分ける。泡の小さな球を深度やブラーへ混ぜない。
            if (particle.mass <= 0.0f || liquid == spray)
            {
                output.positionCS = float4(0, -99999, 0, 1);
                return output;
            }
            uint cornerIndex = vertexID % 6;
            float2 corners[6] = {
                float2(-1, -1), float2(1, -1), float2(-1, 1),
                float2(-1, 1), float2(1, -1), float2(1, 1)
            };
            output.corner = corners[cornerIndex];
            float radiusScale = 1.0f;
            if (spray)
            {
                float grouped = smoothstep(0.0f, max(_SSFRDensityThreshold, 0.001f), density);
                radiusScale = lerp(_SSFRSprayRadiusScale,
                    max(_SSFRSprayRadiusScale, _SSFRFoamConnectionScale), grouped) * FOAM_SUPPORT_SCALE;
            }
            output.radius = max(_SSFRParticleRadius * radiusScale, 0.001f);
            // 描画用の球は粒子の実体積より大きい。球内の密度を補正し、
            // 球の大きさや重なりを、そのまま水の実体積として数えない。
            float sphereVolume = (4.0f / 3.0f) * PI * output.radius * output.radius * output.radius;
            output.volumeDensity = max(particle.mass, 0.0f) / max(sphereVolume, 1e-8f);
            float3 worldPos = float3(particle.position.x, particle.position.z, particle.position.y);
            output.centerVS = TransformWorldToView(worldPos);

            float3 quadVS = output.centerVS + float3(output.corner * output.radius, 0);
            output.positionCS = mul(UNITY_MATRIX_P, float4(quadVS, 1));
            return output;
        }

        ParticleVaryings ParticleVert(uint vertexID : SV_VertexID)
        {
            return BuildParticleVertex(vertexID, false);
        }

        ParticleVaryings SprayVert(uint vertexID : SV_VertexID)
        {
            return BuildParticleVertex(vertexID, true);
        }

        struct DepthOutput
        {
            // 深度・被覆率。被覆率を先に掛け、空画素との補間で深度が手前へ寄らないようにする。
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
            output.depthCoverage = float4(-frontZ, 1.0f, 0, 0) * coverage;
            output.deviceDepth = clipPos.z / clipPos.w;
            return output;
        }

        struct ThicknessOutput
        {
            float2 thickness : SV_Target0;
            float backDepth : SV_Target1;
        };

        ThicknessOutput ParticleThickness(ParticleVaryings input)
        {
            float r2 = dot(input.corner, input.corner);
            clip(1.0f - r2);
            float halfChord = input.radius * sqrt(1.0f - r2);
            float frontDepth = max(-input.centerVS.z - halfChord, _ProjectionParams.y);
            float2 uv = input.positionCS.xy * _SSFRInvSize.xy;
            float sceneDepth = LinearEyeDepth(SAMPLE_TEXTURE2D_X(
                _SSFRSceneDepth, sampler_PointClamp, uv).r, _ZBufferParams);
            // SWE以下の水中区間は合成時に別に数える。粒子はSWEや地形より手前の区間だけ加算する。
            float backDepth = min(-input.centerVS.z + halfChord, sceneDepth);
            float thickness = max(backDepth - frontDepth, 0.0f);
            // R: 泡・不透明度を決める描画球の厚み、G: 粒子体積から求める吸収用の厚み。
            // 手前に水がある粒子だけを使い、地形・SWEの奥の裏面を拾わない。
            clip(thickness - 1e-6f);
            ThicknessOutput output;
            output.thickness = float2(thickness, thickness * input.volumeDensity);
            output.backDepth = backDepth;
            return output;
        }

        struct FilterOutput
        {
            float4 surface : SV_Target0;
            float2 opticalThickness : SV_Target1;
        };

        FilterOutput FilterDepth(float2 uv, float2 direction, bool readRawThickness)
        {
            float4 center = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv);
            // 元の粒子がない画素へ、離れたサンプルの像を増やさない。
            if (center.y <= 1e-5f) return (FilterOutput)0;
            float centerDepth = center.x / center.y;
            float centerRadius = max(_SSFRParticleRadius, 0.001f);
            float projectedRadius = abs(UNITY_MATRIX_P._m11) * _SSFRInvSize.w
                * centerRadius / max(2.0f * centerDepth, 1e-5f);
            // 近距離では粒子が大きく映るので、深度のぼかし幅も投影半径に合わせて広げる。
            // 読み取り点は最大17点に保ち、泡の輪郭を決める被覆率は隣接画素から別に求める。
            float depthSigma = clamp(max(_SSFRBlurRadius, projectedRadius / 3.0f), 0.5f, 64.0f);
            float depthStep = max(1.0f, depthSigma / 4.0f);
            float kernelSigma = depthSigma / depthStep;
            float coverageSigma = min(depthSigma, 1.25f);
            int filterRadius = (int)ceil(2.0f * kernelSigma);
            float depthSum = 0.0f;
            float depthWeight = 0.0f;
            float coverageSum = 0.0f;
            float thicknessSum = 0.0f;
            float2 opticalThicknessSum = 0.0f;
            float spatialSum = 0.0f;
            float coverageWeight = 0.0f;

            [loop] for (int i = -filterRadius; i <= filterRadius; i++)
            {
                float2 sampleUV = uv + direction * (i * depthStep);
                float4 sampleValue = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, sampleUV, 0);
                float sampleDepth = sampleValue.x / max(sampleValue.y, 1e-5f);
                float thicknessSample;
                float2 opticalThicknessSample;
                if (readRawThickness)
                {
                    float2 thickness = SAMPLE_TEXTURE2D_X_LOD(
                        _SSFRThickness, sampler_LinearClamp, sampleUV, 0).rg;
                    thicknessSample = thickness.r;
                    opticalThicknessSample = float2(thickness.g,
                        SAMPLE_TEXTURE2D_X_LOD(_SSFRBackDepth, sampler_LinearClamp, sampleUV, 0).r);
                }
                else
                {
                    thicknessSample = sampleValue.b;
                    opticalThicknessSample = SAMPLE_TEXTURE2D_X_LOD(
                        _SSFROpticalThickness, sampler_LinearClamp, sampleUV, 0).rg
                        / max(sampleValue.y, 1e-5f);
                }
                float spatial = exp(-0.5f * i * i / (kernelSigma * kernelSigma));
                float depthDifference = (centerDepth - sampleDepth)
                    / max(_SSFRDepthEdgeScale, 0.01f);
                float edge = exp(-0.5f * depthDifference * depthDifference);
                float weight = spatial * saturate(sampleValue.y) * edge;
                depthSum += sampleDepth * weight;
                depthWeight += weight;
                // 光路も深度と同じ重みでぼかし、離れた水塊の厚みを混ぜない。
                opticalThicknessSum += opticalThicknessSample * weight;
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
            // 深度は、次のパスと拡大時にも無効画素を混ぜず補間できる形式にする。
            FilterOutput output;
            output.surface = float4(depthSum / max(depthWeight, 1e-5f) * coverage,
                coverage, thicknessSum / spatialSum, 0);
            output.opticalThickness = opticalThicknessSum / max(depthWeight, 1e-5f) * coverage;
            return output;
        }

        FilterOutput BlurHorizontal(Varyings input)
        {
            return FilterDepth(ScreenUV(input), float2(_SSFRInvSize.x, 0), true);
        }

        FilterOutput BlurVertical(Varyings input)
        {
            return FilterDepth(ScreenUV(input), float2(0, _SSFRInvSize.y), false);
        }

        float GetSweBackgroundWeight(float3 viewDirectionWS)
        {
            // 面の法線やカメラの向きではなく、水面からカメラへの視線で俯角を測る。
            // asinを画素ごとに計算せず、角度のsinと視線の鉛直成分を比較する。
            float fullAngle = clamp(min(_SSFRSweFullAngle, _SSFRSweZeroAngle), 0.0f, 89.9f);
            float zeroAngle = clamp(max(_SSFRSweFullAngle, _SSFRSweZeroAngle), fullAngle + 0.1f, 90.0f);
            float2 limits = sin(radians(float2(fullAngle, zeroAngle)));
            return saturate(1.0f - smoothstep(limits.x, limits.y, saturate(viewDirectionWS.y)));
        }

        float GetSweSeamVisibility(float2 uv, float3 worldPosition, float sceneEyeDepth)
        {
            if (_SSFRSeamBlendWidth <= 0.0f) return 1.0f;
            float2 localPosition = worldPosition.xz - _SweOpticsDomain.xy;
            if (any(localPosition < 0.0f) || any(localPosition >= _SweOpticsDomain.zw)) return 1.0f;

            // SWEが非表示のときや背景が陸地のときは、APICを薄くしない。
            // シーン深度だけが不透明物より手前なら、描画済みの水面がある。
            float opaqueEyeDepth = LinearEyeDepth(SampleOpaqueDepth(uv), _ZBufferParams);
            if (sceneEyeDepth >= _ProjectionParams.z - 0.1f
                || sceneEyeDepth + 0.001f >= opaqueEyeDepth) return 1.0f;

            float2 sweUV = GetCausticsSweUV(worldPosition.xz);
            float depth = _SweStateRead.SampleLevel(sampler_SweOptics, sweUV, 0).x;
            float wet = smoothstep(0.001f, 0.01f, depth);
            float4 optics = SAMPLE_TEXTURE2D_LOD(_SweOptics, sampler_SweOptics, sweUV, 0);
            // zにはFFT追従分を含む水面高さが入る。勾配で補正し、斜面でも
            // 水面の法線方向に同じ幅を持つ接続帯として近似する。
            float surfaceDistance = max(worldPosition.y - optics.z, 0.0f)
                * rsqrt(1.0f + dot(optics.xy, optics.xy));
            float visibility = smoothstep(0.0f, _SSFRSeamBlendWidth, surfaceDistance);
            return lerp(1.0f, visibility, wet);
        }

        float3 SampleOpaqueWaterBackground(float2 sampleUV, float3 normalWS)
        {
            float3 background = SampleOpaqueColor(sampleUV);
            float opaqueDeviceDepth = SampleOpaqueDepth(sampleUV);
            float opaqueEyeDepth = LinearEyeDepth(opaqueDeviceDepth, _ZBufferParams);
            float sceneDeviceDepth = SAMPLE_TEXTURE2D_X_LOD(
                _SSFRSceneDepth, sampler_PointClamp, sampleUV, 0).r;
            float sceneEyeDepth = LinearEyeDepth(sceneDeviceDepth, _ZBufferParams);
            // SWEが不透明物より手前にある場合、その下の水中区間も一度だけ吸収させる。
            // SWEの表面色・反射・泡は参照せず、深度から水中の経路だけを求める。
            bool hasUnderlyingWater = sceneEyeDepth + 0.02f < opaqueEyeDepth;
            bool hasReceiver = opaqueEyeDepth < _ProjectionParams.z - 0.1f;
            float waterDistance = 0.0f;
            float waterDepth = 0.0f;
            float3 receiverWS = 0.0f;
            float3 waterEntryWS = 0.0f;
            if (hasUnderlyingWater && hasReceiver)
            {
                receiverWS = ComputeWorldSpacePosition(sampleUV, opaqueDeviceDepth, UNITY_MATRIX_I_VP);
                waterEntryWS = ComputeWorldSpacePosition(sampleUV, sceneDeviceDepth, UNITY_MATRIX_I_VP);
                waterDistance = distance(waterEntryWS, receiverWS);
                waterDepth = max(waterEntryWS.y - receiverWS.y, 0.0f);
            }

            float3 result = background;
            if (hasUnderlyingWater)
            {
                // ここでは背景側のSWEだけを評価する。APIC区間は背景選択後に共通で掛ける。
                float totalDistance = hasReceiver ? waterDistance : 100000.0f;
                float totalDepth = hasReceiver ? waterDepth : 100000.0f;
                OceanWaterOptics optics = EvaluateOceanWaterOptics(totalDistance, totalDepth);
                float maxTransmittance = max(optics.bottomTransmission.r,
                    max(optics.bottomTransmission.g, optics.bottomTransmission.b));
                if (hasReceiver && maxTransmittance > 0.005f)
                    background = ApplyWaterCaustics(background, receiverWS, waterEntryWS, normalWS, _FoamIntensity);
                if (!hasReceiver) background = 0.0f;
                result = ApplyOceanWaterOptics(background, optics);
            }
            return result;
        }

        float InternalWaterFresnel(float cosine)
        {
            // 水から空気へ出る界面。臨界角を超える場合は全反射する。
            const float eta = 1.333f;
            float ci = saturate(cosine);
            float sinSquared = eta * eta * (1.0f - ci * ci);
            if (sinSquared >= 1.0f) return 1.0f;
            float ct = sqrt(1.0f - sinSquared);
            float rs = (eta * ci - ct) / max(eta * ci + ct, 1e-6f);
            float rp = (ci - eta * ct) / max(ci + eta * ct, 1e-6f);
            return 0.5f * (rs * rs + rp * rp);
        }

        float3 SampleExitEnvironment(float3 direction, bool internalReflection)
        {
            // 背景を取得できなかった場合だけ空を読む。内部反射で見える空は平均色を使う。
            float3 result = _SSFRReflectionColor.rgb;
            [branch]
            if (!internalReflection) result = SampleWaterEnvironment(direction);
            return result;
        }

        bool TrySampleExitBackground(float2 originalUV, float3 exitPosition,
            float3 direction, float3 frontNormal, float sweWeight, out float3 background)
        {
            background = 0.0f;
            float3 exitVS = TransformWorldToView(exitPosition);
            float3 directionVS = TransformWorldToViewDir(direction, true);
            if (directionVS.z >= -0.01f) return false;

            // 出射後の光線と背景深度の交点を2回更新する。
            // 元の画素が空でも、屈折後の方向には海がある場合がある。
            // まず遠クリップ面まで投影し、その位置の背景を次の反復で読む。
            float2 sampleUV = originalUV;
            float rayDistance = 0.0f;
            float3 pointVS = exitVS;
            [unroll]
            for (int i = 0; i < 2; i++)
            {
                float opaqueDepth = LinearEyeDepth(SampleOpaqueDepth(sampleUV), _ZBufferParams);
                float sceneDeviceDepth = SAMPLE_TEXTURE2D_X_LOD(
                    _SSFRSceneDepth, sampler_PointClamp, sampleUV, 0).r;
                float sceneDepth = LinearEyeDepth(sceneDeviceDepth, _ZBufferParams);
                float receiverDepth = lerp(opaqueDepth, sceneDepth, sweWeight);
                rayDistance = (-receiverDepth - exitVS.z) / directionVS.z;
                if (sweWeight > 0.0f && sceneDepth < _ProjectionParams.z - 0.1f
                    && sceneDepth + 0.02f < opaqueDepth && abs(direction.y) > 0.001f)
                {
                    // 水平に近い視線ではZ深度だけの反復が振動しやすい。
                    // 描画済みの水面の高さで局所的な水平面を作り、交点を補正する。
                    float3 receiverWS = ComputeWorldSpacePosition(sampleUV, sceneDeviceDepth, UNITY_MATRIX_I_VP);
                    float waterDistance = (receiverWS.y - exitPosition.y) / direction.y;
                    if (waterDistance > 0.0f)
                        rayDistance = lerp(rayDistance, waterDistance, sweWeight);
                }
                if (rayDistance <= 0.0f) return false;
                pointVS = exitVS + rayDistance * directionVS;
                sampleUV = ComputeNormalizedDeviceCoordinates(pointVS, UNITY_MATRIX_P);
                if (any(sampleUV <= 0.0f) || any(sampleUV >= 1.0f))
                    return false;
            }
            float opaqueDepth = LinearEyeDepth(SampleOpaqueDepth(sampleUV), _ZBufferParams);
            float sceneDepth = LinearEyeDepth(SAMPLE_TEXTURE2D_X_LOD(
                _SSFRSceneDepth, sampler_PointClamp, sampleUV, 0).r, _ZBufferParams);
            float depth = lerp(opaqueDepth, sceneDepth, sweWeight);
            // 2回の反復で波面との交点が完全に一致するとは限らない。
            // 深度誤差だけを理由に、取得できた海面を空の色へ置き換えない。
            // 水塊より手前の物体と、実際に背景が空である場合は除外する。
            if (depth >= _ProjectionParams.z - 0.1f || depth <= -exitVS.z + 0.02f)
                return false;

            float3 direct = 0.0f;
            if (sweWeight < 1.0f)
                direct = SampleOpaqueWaterBackground(sampleUV, frontNormal);
            float3 swe = 0.0f;
            if (sweWeight > 0.0f)
                swe = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, sampleUV, 0).rgb;
            background = lerp(direct, swe, sweWeight);
            return true;
        }

        float3 SampleExitBackground(float2 originalUV, float3 exitPosition,
            float3 direction, float3 frontNormal, float sweWeight, bool internalReflection)
        {
            float3 background = 0.0f;
            [branch]
            if (!TrySampleExitBackground(originalUV, exitPosition, direction, frontNormal, sweWeight, background))
                background = SampleExitEnvironment(direction, internalReflection);
            return background;
        }

        float3 SampleWaterBackground(float2 uv, float3 surfaceWS, float3 normalWS,
            float3 viewDirectionWS)
        {
            // 海へつながる水には、空気へ戻る裏面を仮定しない。
            // 前面で屈折した光線を背景深度まで進める。厚み分だけの横ずれでは、
            // 遠くの背景で歪みが消え、水平線がそのまま見えてしまう。
            float3 direction = normalize(refract(-viewDirectionWS, normalWS, 1.0f / 1.333f));
            return SampleExitBackground(uv, surfaceWS, direction, normalWS,
                GetSweBackgroundWeight(viewDirectionWS), false);
        }

        bool ReadBoundaryPoint(float2 uv, bool rear, out float3 position)
        {
            position = 0.0f;
            if (any(uv <= 0.0f) || any(uv >= 1.0f)) return false;
            float2 surface = SAMPLE_TEXTURE2D_X_LOD(_SSFRFilteredDepth, sampler_LinearClamp, uv, 0).xy;
            if (surface.y < 0.15f) return false;
            float eyeDepth = surface.x / surface.y;
            if (rear)
                eyeDepth = SAMPLE_TEXTURE2D_X_LOD(_SSFROpticalThickness,
                    sampler_LinearClamp, uv, 0).g / surface.y;
            float4 clip = mul(UNITY_MATRIX_P, float4(0, 0, -eyeDepth, 1));
            position = ComputeWorldSpacePosition(uv, clip.z / clip.w, UNITY_MATRIX_I_VP);
            return eyeDepth > 0.0f;
        }

        bool RefineBoundaryHit(float3 origin, float3 direction, bool rear,
            inout float rayDistance, inout float3 normal)
        {
            float3 originVS = TransformWorldToView(origin);
            float3 directionVS = TransformWorldToViewDir(direction, true);
            if (abs(directionVS.z) < 0.03f) return false;
            float2 sampleUV = 0.0f;
            float3 boundaryPoint = origin;
            // 屈折で横へ動いた先の裏面を参照する。
            // 元の画素の裏面法線を使い続けると、球でも誤った全反射が起きる。
            [loop]
            for (int i = 0; i < 5; i++)
            {
                float3 rayPointVS = originVS + directionVS * rayDistance;
                sampleUV = ComputeNormalizedDeviceCoordinates(rayPointVS, UNITY_MATRIX_P);
                if (!ReadBoundaryPoint(sampleUV, rear, boundaryPoint)) return false;
                float previousDistance = rayDistance;
                rayDistance = (TransformWorldToView(boundaryPoint).z - originVS.z) / directionVS.z;
                if (rayDistance <= 0.0f) return false;
                if (i > 0 && abs(rayDistance - previousDistance) < max(1e-4f, rayDistance * 0.001f)) break;
            }
            float3 adjacentX, adjacentY;
            if (!ReadBoundaryPoint(sampleUV + float2(_SSFRInvSize.x, 0), rear, adjacentX)
                || !ReadBoundaryPoint(sampleUV + float2(0, _SSFRInvSize.y), rear, adjacentY)) return false;
            float3 crossNormal = cross(adjacentY - boundaryPoint, adjacentX - boundaryPoint);
            float lengthSquared = dot(crossNormal, crossNormal);
            if (lengthSquared < 1e-12f) return false;
            normal = crossNormal * rsqrt(lengthSquared);
            float3 toCamera = GetWorldSpaceNormalizeViewDir(boundaryPoint);
            if ((dot(normal, toCamera) > 0.0f) == rear) normal = -normal;
            return true;
        }

        float3 TraceWaterInterfaces(float2 uv, float3 frontPosition, float3 frontNormal,
            float3 backPosition, float3 backNormal, float3 viewDirection, float opticalDistance)
        {
            // 裏面までの幾何学的な距離と、粒子体積から求めた水の光路を区別する。
            // 屈折方向は形状、吸収は体積密度で決め、描画半径だけで水を濃くしない。
            float geometricDistance = max(distance(frontPosition, backPosition), 1e-4f);
            float volumeDensity = opticalDistance / geometricDistance;
            float3 incident = -viewDirection;
            float3 direction = normalize(refract(incident, frontNormal, 1.0f / 1.333f));
            float3 position = frontPosition;
            float pathLength = 0.0f;
            float throughput = 1.0f;
            float3 color = 0.0f;
            float sweWeight = GetSweBackgroundWeight(viewDirection);
            float reflectionScale = saturate(_SSFRReflectionScale);
            float3 transmissionBackground = 0.0f;
            bool hasTransmissionBackground = false;

            // 前面と裏面の深度画像から交点を近似する。各出射光をフレネルの割合で足し、
            // 内部反射する残りだけを追う。4回で打ち切るため、厳密な多重反射ではない。
            [loop]
            for (int bounce = 0; bounce < 4; bounce++)
            {
                bool rear = (bounce & 1) == 0;
                float3 planePosition = rear ? backPosition : frontPosition;
                float3 outwardNormal = rear ? backNormal : frontNormal;
                float directionZ = TransformWorldToViewDir(direction, true).z;
                if (abs(directionZ) < 0.03f) break;
                float segment = (TransformWorldToView(planePosition).z - TransformWorldToView(position).z) / directionZ;
                if (segment <= 0.0f) break;
                if (!RefineBoundaryHit(position, direction, rear, segment, outwardNormal)) break;
                float cosine = dot(direction, outwardNormal);
                if (cosine <= 1e-4f) break;
                float3 nextPosition = position + direction * segment;
                float opticalSegment = segment * volumeDensity;
                position = nextPosition;
                pathLength += opticalSegment;

                float reflection = InternalWaterFresnel(cosine);
                if (reflection < 0.9999f)
                {
                    float3 exitDirection = normalize(refract(direction, -outwardNormal, 1.333f));
                    float3 background = SampleExitBackground(uv, position, exitDirection, frontNormal,
                        sweWeight, bounce > 0);
                    // 基本の厚みに対する減衰は合成時に必ず掛ける。反射で増えた分だけをここで評価する。
                    float extraDistance = max(pathLength - opticalDistance, 0.0f);
                    background *= EvaluateWaterTransmittance(extraDistance);
                    if (bounce == 0)
                    {
                        // 反射色を弱める際の戻し先にも、屈折後の背景を使う。
                        transmissionBackground = background;
                        hasTransmissionBackground = true;
                    }
                    else
                    {
                        background = lerp(transmissionBackground, background, reflectionScale);
                    }
                    color += throughput * (1.0f - reflection) * background;
                }
                throughput *= reflection;
                if (throughput < 0.001f) break;
                if (bounce == 0 && reflectionScale < 1.0f && !hasTransmissionBackground)
                {
                    // 最初の裏面で全反射した場合にも、前面の屈折による歪みを保つ。
                    transmissionBackground = SampleWaterBackground(uv, frontPosition, frontNormal, viewDirection);
                    hasTransmissionBackground = true;
                }
                direction = reflect(direction, outwardNormal);
            }
            // 深度画像に裏面がない場合や反射回数の上限では、残った光線の方向で背景を読む。
            // 元の視線へ戻すと、追跡できた領域との境目で水平線や背景の波が途切れる。
            // これは未取得の出射面を省く近似であり、空だけを反射色として足す処理ではない。
            if (throughput >= 0.001f)
            {
                float3 transmittedBackground = SampleExitBackground(uv, position, direction, frontNormal,
                    sweWeight, pathLength > 0.0f);
                float extraDistance = max(pathLength - opticalDistance, 0.0f);
                transmittedBackground *= EvaluateWaterTransmittance(extraDistance);
                if (pathLength > 0.0f)
                    transmittedBackground = lerp(transmissionBackground, transmittedBackground, reflectionScale);
                color += throughput * transmittedBackground;
            }
            return color;
        }

        float3 ReconstructSurfaceNormal(float eyeDepth, float2 slope, float3 viewRay)
        {
            float2 projectionScale = 2.0f / float2(UNITY_MATRIX_P._m00, UNITY_MATRIX_P._m11);
            #if UNITY_UV_STARTS_AT_TOP
                projectionScale.y = -projectionScale.y;
            #endif
            float3 tangentX, tangentY;
            if (unity_OrthoParams.w > 0.5f)
            {
                tangentX = float3(projectionScale.x, 0, -slope.x);
                tangentY = float3(0, projectionScale.y, -slope.y);
            }
            else
            {
                tangentX = float3(projectionScale.x * eyeDepth, 0, 0) + viewRay * slope.x;
                tangentY = float3(0, projectionScale.y * eyeDepth, 0) + viewRay * slope.y;
            }
            float3 normalVS = cross(tangentY, tangentX);
            return normalize(mul((float3x3)UNITY_MATRIX_I_V, normalVS));
        }

        float2 ReadFrontDepthForNormal(float2 uv, float centerDepth)
        {
            float2 sampleValue = SAMPLE_TEXTURE2D_X_LOD(_SSFRFilteredDepth, sampler_LinearClamp, uv, 0).xy;
            float valid = step(1e-5f, sampleValue.y);
            float depth = lerp(centerDepth, sampleValue.x / max(sampleValue.y, 1e-5f), valid);
            float difference = (depth - centerDepth) / max(_SSFRDepthEdgeScale, 0.01f);
            float weight = valid * saturate(sampleValue.y) * exp(-0.5f * difference * difference);
            return float2(depth, weight);
        }

        float3 ReconstructFrontNormal(float2 uv, float eyeDepth, float3 worldPosition)
        {
            // ddx/ddyの2x2画素単位の勾配を照明に使うと、強い散乱に格子状の線が残る。
            // 平滑化済みの深度を左右・上下から読み、離れた水塊は連続した重みで除く。
            float2 left = ReadFrontDepthForNormal(uv - float2(_SSFRInvSize.x, 0), eyeDepth);
            float2 right = ReadFrontDepthForNormal(uv + float2(_SSFRInvSize.x, 0), eyeDepth);
            float2 top = ReadFrontDepthForNormal(uv - float2(0, _SSFRInvSize.y), eyeDepth);
            float2 bottom = ReadFrontDepthForNormal(uv + float2(0, _SSFRInvSize.y), eyeDepth);
            float2 slope;
            slope.x = ((eyeDepth - left.x) * left.y + (right.x - eyeDepth) * right.y)
                / max(left.y + right.y, 1e-5f) / _SSFRInvSize.x;
            slope.y = ((eyeDepth - top.x) * top.y + (bottom.x - eyeDepth) * bottom.y)
                / max(top.y + bottom.y, 1e-5f) / _SSFRInvSize.y;
            float3 viewRay = TransformWorldToView(worldPosition) / max(eyeDepth, 1e-5f);
            return ReconstructSurfaceNormal(eyeDepth, slope, viewRay);
        }

        float2 GetFoamNoisePosition(float3 worldPosition)
        {
            // 高さも混ぜた斜めの投影で、側面の模様が縦縞になるのを避ける。
            return float2(worldPosition.x + worldPosition.y * 0.61f,
                worldPosition.z + worldPosition.y * 0.37f) * _FoamNoiseScale;
        }

        float GetFoamLightness(float noise)
        {
            return lerp(1.0f, 0.7f + 0.5f * smoothstep(0.25f, 0.75f, noise), _FoamInteriorContrast);
        }

        float GetFoamShadingDepth(float2 field)
        {
            float eyeDepth = field.y / max(field.x, 1e-5f);
            // 密度が高い部分を少し手前へ膨らませ、結合後の泡全体の凹凸を近似する。
            // この深度は照明専用で、遮蔽や輪郭の位置は動かさない。
            float heightScale = _SSFRParticleRadius
                * max(_SSFRSprayRadiusScale, _SSFRFoamConnectionScale) * 0.35f;
            float height = heightScale * field.x / (1.0f + field.x);
            return eyeDepth - min(height, eyeDepth * 0.25f);
        }

        float2 ReadFoamDepthForNormal(float2 uv, float centerDepth)
        {
            float2 field = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, uv, 0).rg;
            float valid = step(0.01f, field.x);
            float depth = lerp(centerDepth, GetFoamShadingDepth(field), valid);
            float difference = (depth - centerDepth) / max(_SSFRDepthEdgeScale, 0.01f);
            float weight = valid * saturate(field.x * 2.0f) * exp(-0.5f * difference * difference);
            return float2(depth, weight);
        }

        float3 ReconstructFoamNormal(float2 uv, float2 field, float3 worldPosition)
        {
            float depth = GetFoamShadingDepth(field);
            // 半解像度の2画素間隔で読み、小さな粒子や画素ごとの法線の揺れを抑える。
            float2 normalStep = _SSFRInvSize.xy * 2.0f;
            float2 left = ReadFoamDepthForNormal(uv - float2(normalStep.x, 0), depth);
            float2 right = ReadFoamDepthForNormal(uv + float2(normalStep.x, 0), depth);
            float2 top = ReadFoamDepthForNormal(uv - float2(0, normalStep.y), depth);
            float2 bottom = ReadFoamDepthForNormal(uv + float2(0, normalStep.y), depth);
            float2 slope;
            slope.x = ((depth - left.x) * left.y + (right.x - depth) * right.y)
                / max(left.y + right.y, 1e-5f) / normalStep.x;
            slope.y = ((depth - top.x) * top.y + (bottom.x - depth) * bottom.y)
                / max(top.y + bottom.y, 1e-5f) / normalStep.y;
            float eyeDepth = field.y / max(field.x, 1e-5f);
            float3 viewRay = TransformWorldToView(worldPosition) / max(eyeDepth, 1e-5f);
            return ReconstructSurfaceNormal(depth, slope, viewRay);
        }

        float3 ShadeApicFoam(float3 normal, float lightness)
        {
            float3 color = _FoamColor.rgb * (_FoamBrightness * lightness);
            return color * EvaluateOceanFoamLighting(normal, _SSFRFoamLightingStrength);
        }

        float GetFoamVisibility(float2 uv, float eyeDepth)
        {
            float sceneDepth = LinearEyeDepth(SAMPLE_TEXTURE2D_X_LOD(
                _SSFRSceneDepth, sampler_PointClamp, uv, 0).r, _ZBufferParams);
            float visibility = step(_ProjectionParams.y, eyeDepth) * step(eyeDepth + 0.02f, sceneDepth);
            float2 surface = SAMPLE_TEXTURE2D_X_LOD(
                _SSFRFilteredDepth, sampler_LinearClamp, uv, 0).rg;
            float surfaceDepth = surface.x / max(surface.y, 1e-5f);
            float waterCoverage = smoothstep(0.015f, 0.15f, surface.y);
            return visibility * (1.0f - waterCoverage * step(surfaceDepth, eyeDepth));
        }

        float2 Spray(ParticleVaryings input) : SV_Target
        {
            float r2 = dot(input.corner, input.corner);
            clip(1.0f - r2);
            float2 uv = input.positionCS.xy * _SSFROutputTexelSize.xy;
            float eyeDepth = -input.centerVS.z;
            // 支持範囲を広げた球の手前ではなく、粒子の位置で水面との前後を判定する。
            // 水中の泡が、結合半径を広げたことだけで水面を突き抜けるのを避ける。
            float visibility = GetFoamVisibility(uv, eyeDepth);
            clip(visibility - 0.001f);
            float weight = (1.0f - r2) * (1.0f - r2) * visibility;
            // 色をぼかさず、滑らかな密度とその重み付き深度を足す。
            return float2(weight, eyeDepth * weight);
        }

        float4 CompositeFoam(Varyings input) : SV_Target
        {
            float2 uv = ScreenUV(input);
            float2 field = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, uv, 0).rg;
            float edgeWidth = clamp(fwidth(field.x) * 0.5f, 0.005f, 0.1f);
            clip(field.x - 0.01f);
            float eyeDepth = field.y / max(field.x, 1e-5f);
            float visibility = GetFoamVisibility(uv, eyeDepth);
            clip(visibility - 0.001f);

            float3 worldPosition = 0.0f;
            if (_FoamNoiseStrength > 0.0f || _FoamInteriorContrast > 0.0f || _SSFRFoamLightingStrength > 0.0f)
            {
                float4 clipPosition = mul(UNITY_MATRIX_P, float4(0, 0, -eyeDepth, 1));
                worldPosition = ComputeWorldSpacePosition(uv, clipPosition.z / clipPosition.w,
                    UNITY_MATRIX_I_VP);
            }
            // ノイズを省く画素と同じ2x2画素群でも、微分は分岐前に揃えて求める。
            float2 noisePosition = GetFoamNoisePosition(worldPosition);
            float noiseFootprint = length(fwidth(noisePosition));
            float thresholdRange = 0.25f * abs(_FoamNoiseStrength);
            clip(field.x - (0.5f - thresholdRange - edgeWidth));
            bool needsBoundaryNoise = field.x < 0.5f + thresholdRange + edgeWidth;
            float noise = 0.5f;
            [branch]
            if (_FoamInteriorContrast > 0.0f || (_FoamNoiseStrength > 0.0f && needsBoundaryNoise))
                noise = FractalRidgeNoise2D(noisePosition, noiseFootprint);
            // 密度の等値線で形を作る。淡い裾は白い半透明の膜として残さない。
            float threshold = 0.5f * (1.0f + (noise - 0.5f) * _FoamNoiseStrength);
            float coverage = smoothstep(threshold - edgeWidth, threshold + edgeWidth, field.x);
            clip(coverage - 0.001f);
            float3 normal = float3(0, 1, 0);
            if (_SSFRFoamLightingStrength > 0.0f)
                normal = ReconstructFoamNormal(uv, field, worldPosition);
            float3 color = ShadeApicFoam(normal, GetFoamLightness(noise));
            return float4(color, coverage * visibility);
        }

        float3 EvaluateScaledApicScattering(float3 normal, float3 viewDirection, float waterDistance)
        {
            float3 scattering = 0.0f;
            [branch]
            if (_SSFRScatteringScale > 0.0f)
                scattering = EvaluateApicSingleScattering(normal, viewDirection, waterDistance)
                    * saturate(_SSFRScatteringScale);
            return scattering;
        }

        float4 Composite(Varyings input) : SV_Target
        {
            float2 uv = ScreenUV(input);
            float4 background = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv);
            // 合成途中でbackgroundを書き換えるため、描画済みSWEの元の色を保持する。
            float3 sceneColor = background.rgb;
            float4 surface = SAMPLE_TEXTURE2D_X(_SSFRFilteredDepth, sampler_LinearClamp, uv);
            if (surface.x <= 0.0f || surface.y < 0.005f) return background;
            surface.x /= surface.y;
            float particleRadius = max(_SSFRParticleRadius, 0.001f);

            // 平滑化した水面から、画素の組み合わせに依存しない法線を求める。
            float4 clipCenter = mul(UNITY_MATRIX_P, float4(0, 0, -surface.x, 1));
            float deviceDepth = clipCenter.z / clipCenter.w;
            float3 worldPos = ComputeWorldSpacePosition(uv, deviceDepth, UNITY_MATRIX_I_VP);
            float3 viewDirection = GetWorldSpaceNormalizeViewDir(worldPos);
            float3 normal = ReconstructFrontNormal(uv, surface.x, worldPos);
            if (dot(normal, viewDirection) < 0.0f) normal = -normal;
            float2 opticalSurface = SAMPLE_TEXTURE2D_X(
                _SSFROpticalThickness, sampler_LinearClamp, uv).rg / surface.y;
            float backEyeDepth = max(opticalSurface.y, surface.x);
            float4 backClip = mul(UNITY_MATRIX_P, float4(0, 0, -backEyeDepth, 1));
            float3 backPosition = ComputeWorldSpacePosition(uv, backClip.z / backClip.w, UNITY_MATRIX_I_VP);
            float3 backCross = cross(ddy(backPosition), ddx(backPosition));
            float3 backNormal = backCross * rsqrt(max(dot(backCross, backCross), 1e-12f));
            if (dot(backNormal, viewDirection) > 0.0f) backNormal = -backNormal;
            // 継ぎ目で早期終了しても、残る画素のノイズの微分を変えない。
            float2 noisePosition = GetFoamNoisePosition(worldPos);
            float noiseFootprint = length(fwidth(noisePosition));

            // 描画済みの水面も書き込まれた深度を使う。カメラ深度のコピーは
            // 不透明物だけを含む場合があり、水中の粒子を隠せない。
            float sceneDeviceDepth = SAMPLE_TEXTURE2D_X_LOD(_SSFRSceneDepth, sampler_PointClamp, uv, 0).r;
            float sceneEyeDepth = LinearEyeDepth(sceneDeviceDepth, _ZBufferParams);
            float seamVisibility = GetSweSeamVisibility(uv, worldPos, sceneEyeDepth);
            [branch]
            if (seamVisibility <= 0.0f && _SSFRDebugView <= 0.5f) return background;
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

            // 粒子半径で厚みを正規化し、粒子を小さくしても中心の濃さを保つ。
            float coverage = smoothstep(0.015f, 0.15f, surface.y);
            // 内部は平滑化した厚みを使い、粒子の重なりによる濃さを球形の模様なしで残す。
            float interior = smoothstep(0.6f, 0.95f, surface.y);
            float smoothThickness = lerp(thickness, surface.z, interior);

            // 吸収に使う厚みは描画球の大きさから独立させる。
            // ぼかした被覆率を先に掛けた形式なので、補間後に戻す。
            float opticalEyeThickness = opticalSurface.x;
            opticalEyeThickness = clamp(opticalEyeThickness, 0.0f, max(sceneEyeDepth - surface.x, 0.0f));
            // 深度方向の長さを視線に沿った距離へ変換し、SWEと同じメートル単位で吸収を評価する。
            float viewCosine = abs(TransformWorldToViewDir(viewDirection, true).z);
            float waterDistance = opticalEyeThickness / max(viewCosine, 1e-4f);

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

            float foamLightness = 1.0f;
            if (foam > 0.001f && (_FoamNoiseStrength > 0.0f || _FoamInteriorContrast > 0.0f))
            {
                // SWEと同じノイズを一度だけ評価し、泡の境界と内部の明暗に使う。
                float noise = FractalRidgeNoise2D(noisePosition, noiseFootprint);
                float detail = (noise - 0.5f) * _FoamNoiseStrength;
                foam = saturate(foam + detail * (4.0f * foam * (1.0f - foam)));
                foamLightness = GetFoamLightness(noise);
            }
            float surfaceVisibility = smoothstep(0.02f, max(particleRadius * 0.5f, 0.05f),
                sceneEyeDepth - surface.x);
            // 泡は水の薄さに引きずられないようにし、飛沫の白さを保つ。
            // ぼかした被覆率は輪郭にのみ使い、粒子中心を二重に薄くしない。
            float foamOpacity = lerp(waterOpacity, max(waterOpacity, 0.75f), foam);
            float alpha = saturate(foamOpacity * coverage * surfaceVisibility);
            float3 waterColor = background.rgb;
            // 裏面がSWE深度を横切るところで、描画方式を二値で切り替えない。
            float exitBlendWidth = max(particleRadius * 0.5f, 0.05f);
            float airExitWeight = smoothstep(0.02f, 0.02f + exitBlendWidth, sceneEyeDepth - backEyeDepth);
            if (backEyeDepth <= surface.x + 0.001f || dot(backNormal, backNormal) <= 0.5f)
                airExitWeight = 0.0f;
            bool hasAirExit = airExitWeight > 0.0f;
            if (foam < 0.999f)
            {
                float3 connectedWater = 0.0f;
                if (airExitWeight < 1.0f)
                    connectedWater = SampleWaterBackground(uv, worldPos, normal, viewDirection);
                float3 airWater = 0.0f;
                if (hasAirExit)
                    airWater = TraceWaterInterfaces(uv, worldPos, normal, backPosition, backNormal,
                        viewDirection, waterDistance);
                waterColor = lerp(connectedWater, airWater, airExitWeight);
                // 散乱光が無効でも、背景の吸収・散乱による減衰は残す。
                float3 scattering = EvaluateScaledApicScattering(normal, viewDirection, waterDistance);
                waterColor = waterColor * EvaluateWaterTransmittance(waterDistance) + scattering;
            }
            if (_SSFRDebugView > 0.5f)
            {
                if (_SSFRDebugView < 1.5f) return float4(SampleWaterEnvironment(float3(0, 1, 0)), 1);
                if (_SSFRDebugView < 2.5f) return float4(EvaluateWaterTransmittance(waterDistance), 1);
                if (_SSFRDebugView < 3.5f) return float4(backNormal * 0.5f + 0.5f, 1);
                if (_SSFRDebugView < 4.5f)
                    return float4(1.0f - airExitWeight, airExitWeight, 0, 1);
                if (_SSFRDebugView < 5.5f)
                    return float4(EvaluateScaledApicScattering(normal, viewDirection, waterDistance), 1);
                return float4(SampleWaterAmbient(normal), 1);
            }
            float3 color = waterColor;
            if (foam > 0.001f)
                color = lerp(waterColor, ShadeApicFoam(normal, foamLightness), foam);
            // 水塊の透過先にも光学処理後の色を使い、不透明度で吸収量が変わるのを防ぐ。
            // 輪郭と白い飛沫では元の画面との被覆率を保つ。
            background.rgb = lerp(background.rgb, waterColor,
                (1.0f - foam) * coverage * surfaceVisibility);
            float3 result = lerp(background.rgb, color, alpha);
            // 界面で反射する光は、内部の散乱や描画上の不透明度から独立させる。
            // SWEと同じ反射設定を使う。散乱光は水中の色に含め、反射色には足さない。
            float reflectionAmount = WaterReflectionAmount(dot(normal, viewDirection))
                * saturate(_SSFRReflectionScale) * (1.0f - foam) * coverage * surfaceVisibility;
            if (reflectionAmount > 0.001f)
            {
                // 法線が粗くても空の模様が斑点にならないよう、反射には平均色を使う。
                result = lerp(result, _SSFRReflectionColor.rgb, reflectionAmount);
            }
            // 接続端ではSWEの実際の描画結果へ戻す。反射・屈折・泡の全てを
            // 最後にまとめて混ぜ、異なる近似で計算した色の差を継ぎ目に残さない。
            result = lerp(sceneColor, result, seamVisibility);
            return float4(result, background.a);
        }

        float4 CopyOutsideTiles(Varyings input) : SV_Target
        {
            float2 uv = ScreenUV(input);
            uint2 tile = (uint2)(uv * _SSFRInvSize.zw) / 16;
            if (_SSFRScreenTileMask.Load(int3(tile, 0)) != 0) discard;
            return SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv);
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
