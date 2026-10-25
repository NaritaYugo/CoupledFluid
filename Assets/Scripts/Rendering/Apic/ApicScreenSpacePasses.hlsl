#ifndef APIC_SCREEN_SPACE_PASSES_INCLUDED
#define APIC_SCREEN_SPACE_PASSES_INCLUDED

#include "Assets/Scripts/Rendering/Apic/ApicScreenSpaceCommon.hlsl"

// 粒子の描画、深度・厚みの平滑化、泡密度の生成
struct ParticleVaryings {
    float4 positionCS : SV_POSITION;
    float3 centerVS : TEXCOORD0;
    float2 corner : TEXCOORD1;
    nointerpolation float radius : TEXCOORD2;
    nointerpolation float volumeDensity : TEXCOORD3;
};

float ParticleDensity(uint particleIndex) {
    uint2 texel = uint2(particleIndex % _ApicSurfaceDensityWidth,
        particleIndex / _ApicSurfaceDensityWidth);
    float2 cached = _ApicSurfaceDensityRead.Load(int3(texel, 0));
    return cached.x * cached.y;
}

ParticleVaryings BuildParticleVertex(uint vertexID, bool spray) {
    ParticleVaryings OUT = (ParticleVaryings)0;
    uint particleIndex = _ActiveParticleListRead[vertexID / 6];
    ApicParticle particle = _ApicParticle[particleIndex];
    float density = ParticleDensity(particleIndex);
    bool liquid = density >= _SSFRDensityThreshold;

    // 水面用と泡用は粒子単位で分ける。泡の小さな球を深度やブラーへ混ぜない
    if (particle.mass <= 0 || liquid == spray){
        OUT.positionCS = float4(0, -99999, 0, 1);
        return OUT;
    }

    uint cornerIndex = vertexID % 6;
    float2 corners[6] = {
        float2(-1, -1), float2(1, -1), float2(-1, 1),
        float2(-1, 1), float2(1, -1), float2(1, 1)
    };
    OUT.corner = corners[cornerIndex];

    float radiusScale = 1.0f;
    if (spray) {
        // 閾値を0に設定しても、smoothstepの両端が一致しないようにする。
        float grouped = smoothstep(0.0f, max(_SSFRDensityThreshold, 0.001f), density);
        radiusScale = lerp(_SSFRSprayRadiusScale,
            max(_SSFRSprayRadiusScale, _SSFRFoamConnectionScale), grouped) * FOAM_SUPPORT_SCALE;
    }
    // 泡用の縮小後も半径を正に保ち、球の体積や輪郭の計算が潰れるのを防ぐ。
    OUT.radius = max(_SSFRParticleRadius * radiusScale, 0.001f);
    
    // 描画用の球は粒子の実体積より大きい。球内の密度を補正し、
    // 球の大きさや重なりを、そのまま水の実体積として数えない。
    float sphereVolume = (4.0f / 3.0f) * PI * OUT.radius * OUT.radius * OUT.radius;
    // 無効粒子は上で除外済みで、半径にも下限があるので質量・体積の再制限は不要。
    OUT.volumeDensity = particle.mass / sphereVolume;
    float3 worldPos = float3(particle.position.x, particle.position.z, particle.position.y);
    OUT.centerVS = TransformWorldToView(worldPos);

    float3 quadVS = OUT.centerVS + float3(OUT.corner * OUT.radius, 0);
    OUT.positionCS = mul(UNITY_MATRIX_P, float4(quadVS, 1));
    return OUT;
}

ParticleVaryings ParticleVert(uint vertexID : SV_VertexID) {
    return BuildParticleVertex(vertexID, false);
}

ParticleVaryings SprayVert(uint vertexID : SV_VertexID) {
    return BuildParticleVertex(vertexID, true);
}

struct DepthOutput {
    // 深度・被覆率; 被覆率を先に掛け、空画素との補間で深度が手前へ寄らないようにする
    float4 depthCoverage : SV_Target;
    float deviceDepth : SV_Depth;
};

DepthOutput ParticleDepth(ParticleVaryings input) {
    float r2 = dot(input.corner, input.corner);
    clip(1.0f - r2);
    // 球の中心で微分が0に近づいても、輪郭の被覆率が0除算にならないようにする。
    float coverage = saturate((1.0f - r2) / max(fwidth(r2), 1e-4f));
    float frontZ = input.centerVS.z + input.radius * sqrt(1.0f - r2);
    float3 frontVS = float3(input.centerVS.xy + input.corner * input.radius, frontZ);
    float4 clipPos = mul(UNITY_MATRIX_P, float4(frontVS, 1));
    DepthOutput OUT;
    OUT.depthCoverage = float4(-frontZ, 1.0f, 0, 0) * coverage;
    OUT.deviceDepth = clipPos.z / clipPos.w;
    return OUT;
}

struct ThicknessOutput {
    float2 thickness : SV_Target0;
    float backDepth : SV_Target1;
};

ThicknessOutput ParticleThickness(ParticleVaryings input) {
    float r2 = dot(input.corner, input.corner);
    clip(1.0f - r2);
    float halfChord = input.radius * sqrt(1.0f - r2);
    float frontDepth = max(-input.centerVS.z - halfChord, _ProjectionParams.y);
    float2 uv = input.positionCS.xy * _SSFRInvSize.xy;
    float sceneDepth = LinearEyeDepth(SAMPLE_TEXTURE2D_X(
        _SSFRSceneDepth, sampler_PointClamp, uv).r, _ZBufferParams);

    // SWE以下の水中区間は合成時に別に数える。粒子はSWEや地形より手前の区間だけ加算する。
    float backDepth = min(-input.centerVS.z + halfChord, sceneDepth);
    float thickness = backDepth - frontDepth;

    // R: 泡・不透明度を決める描画球の厚み、G: 粒子体積から求める吸収用の厚み。
    // 手前に水がある粒子だけを使い、地形・SWEの奥の裏面を拾わない。
    // 背景より奥の区間と、半精度テクスチャで無視できる厚みを描画しない。
    clip(thickness - 1e-6f);
    ThicknessOutput OUT;
    OUT.thickness = float2(thickness, thickness * input.volumeDensity);
    OUT.backDepth = backDepth;
    return OUT;
}

struct FilterOutput {
    float4 surface : SV_Target0;
    float2 opticalThickness : SV_Target1;
};

FilterOutput FilterDepth(float2 uv, float2 direction, bool readRawThickness) {
    float4 center = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv);

    // 元の粒子がない画素へ、離れたサンプルの像を増やさない。
    if (center.y <= 1e-5f) return (FilterOutput)0;
    float centerDepth = center.x / center.y;
    float centerRadius = _SSFRParticleRadius;
    // 球がカメラをまたぐ場合も、投影半径の計算を正の深度で行う。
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

    [loop]
    for (int i = -filterRadius; i <= filterRadius; i++) {
        float2 sampleUV = uv + direction * (i * depthStep);
        float4 sampleValue = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, sampleUV, 0);
        // 周辺には空画素もある。無効な0/0を後から重み0で消そうとしてもNaNが残る。
        float sampleCoverage = max(sampleValue.y, 1e-5f);
        float sampleDepth = sampleValue.x / sampleCoverage;
        float thicknessSample;
        float2 opticalThicknessSample;

        if (readRawThickness) {
            float2 thickness = SAMPLE_TEXTURE2D_X_LOD(
                _SSFRThickness, sampler_LinearClamp, sampleUV, 0).rg;
            thicknessSample = thickness.r;
            opticalThicknessSample = float2(thickness.g,
                SAMPLE_TEXTURE2D_X_LOD(_SSFRBackDepth, sampler_LinearClamp, sampleUV, 0).r);
        } else {
            thicknessSample = sampleValue.b;
            opticalThicknessSample = SAMPLE_TEXTURE2D_X_LOD(
                _SSFROpticalThickness, sampler_LinearClamp, sampleUV, 0).rg
                / sampleCoverage;
        }

        float spatial = exp(-0.5f * i * i / (kernelSigma * kernelSigma));
        float depthDifference = (centerDepth - sampleDepth)
            / _SSFRDepthEdgeScale;
        float edge = exp(-0.5f * depthDifference * depthDifference);
        float weight = spatial * saturate(sampleValue.y) * edge;
        depthSum += sampleDepth * weight;
        depthWeight += weight;

        // 光路も深度と同じ重みでぼかし、離れた水塊の厚みを混ぜない
        opticalThicknessSum += opticalThicknessSample * weight;

        // 被覆率を飛び飛びに読むと、孤立粒子の複製が格子状に並ぶ
        // 深度の広い読み取り間隔を、輪郭のフィルターには使わない
        if (abs(i) <= 3) {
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

    // 深度は、次のパスと拡大時にも無効画素を混ぜず補間できる形式にする
    FilterOutput OUT;
    // i=0の中心サンプルは必ず入り、depthWeightは冒頭で確認した被覆率以上になる。
    OUT.surface = float4(depthSum / depthWeight * coverage,
        coverage, thicknessSum / spatialSum, 0);
    OUT.opticalThickness = opticalThicknessSum / depthWeight * coverage;
    return OUT;
}

FilterOutput BlurHorizontal(Varyings input) {
    return FilterDepth(ScreenUV(input), float2(_SSFRInvSize.x, 0), true);
}

FilterOutput BlurVertical(Varyings input) {
    return FilterDepth(ScreenUV(input), float2(0, _SSFRInvSize.y), false);
}

float2 Spray(ParticleVaryings input) : SV_Target {
    float r2 = dot(input.corner, input.corner);
    clip(1.0f - r2);
    float2 uv = input.positionCS.xy * _SSFROutputTexelSize.xy;
    float eyeDepth = -input.centerVS.z;

    // 支持範囲を広げた球の手前ではなく、粒子の位置で水面との前後を判定する。
    // 水中の泡が、結合半径を広げたことだけで水面を突き抜けるのを避ける。
    float visibility = GetFoamVisibility(uv, eyeDepth);
    // 遮蔽でほぼ消える泡は、密度場にも加えず後段の処理対象から外す。
    clip(visibility - 0.001f);
    float weight = (1.0f - r2) * (1.0f - r2) * visibility;

    // 色をぼかさず、滑らかな密度とその重み付き深度を足す。
    return float2(weight, eyeDepth * weight);
}

float4 CopyOutsideTiles(Varyings input) : SV_Target {
    float2 uv = ScreenUV(input);
    uint2 tile = (uint2)(uv * _SSFRInvSize.zw) / 16;
    if (_SSFRScreenTileMask.Load(int3(tile, 0)) != 0) discard;
    return SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv);
}

#endif
