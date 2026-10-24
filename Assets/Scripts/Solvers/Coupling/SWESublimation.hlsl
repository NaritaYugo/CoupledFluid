#ifndef SWE_SUBLIMATION_INCLUDED
#define SWE_SUBLIMATION_INCLUDED

#include "Assets/Scripts/Math/MathConstants.hlsl"
#include "Assets/Scripts/Math/Hash.hlsl"
#include "Assets/Scripts/Math/FieldCalculations.hlsl"

RWStructuredBuffer<ApicParticle> _ApicParticle;
RWStructuredBuffer<uint> _ParticleCounter;
RWTexture2D<float> _SublimationDiagnosticEvents;
float _FroudeThreshold;
float _GradThreshold;
float _LaplacianThreshold;
float _ConversionRateMultiplier;
float _TargetParticleVolume;
int _MaxSublimationParticlesPerCell;

float2 GetSublimationVelocity(float depth, float2 momentum, float2 fallback) {
    // 乾いた隣接セルは中央の速度で外挿し、乾湿境界に偽の速度勾配を作らない。
    if (depth <= H_MIN) return fallback;
    return momentum / depth;
}

// SWEの深さ方向に一様な水平流を、局所的な3次元速度場へ再構成する。
// 海底は平面、水平速度はアフィン場として近似する。
struct SweColumnVelocity {
    float2 horizontal;
    float2 gradientX;
    float2 gradientY;
    float2 bedSlope;

    void Apply(inout ApicParticle particle, float2 offsetFromCentroid,
        float heightAboveBed) {
        float divergence = gradientX.x + gradientY.y;
        particle.velocity.xy = horizontal
            + gradientX * offsetFromCentroid.x + gradientY * offsetFromCentroid.y;

        // ∂w/∂z = -div(u)、海底で w = u・grad(B)。鉛直運動量の保存ではなく運動学的な再構成。
        particle.velocity.z = dot(particle.velocity.xy, bedSlope)
            - heightAboveBed * divergence;

        // P2Gは格子単位の位置差を使うため、物理座標の速度勾配にdxを掛ける。
        // 海底と水平速度の局所近似を微分した行列で、対角成分の和は0になる。
        particle.c1 = float3(gradientX.x, gradientY.x, 0) * _dxApic;
        particle.c2 = float3(gradientX.y, gradientY.y, 0) * _dxApic;
        particle.c3 = float3(dot(gradientX, bedSlope) + bedSlope.x * divergence,
            dot(gradientY, bedSlope) + bedSlope.y * divergence, -divergence) * _dxApic;
    }
};

// SWEからAPIC
[numthreads(8, 8, 1)]
void Sublimate (uint3 id : SV_DispatchThreadID) {
    if (any(id.xy >= (uint2)_SweGridRes)) return;

    SweCell current = LoadSwe(id.xy);

    uint margin = 14; 
    if (any(id.xy < margin) || any(id.xy >= (uint2)_SweGridRes - margin)) {
        StoreSwe(id.xy, current);
        return;
    }

    if (current.U.h <= H_MIN) {
        StoreSwe(id.xy, current);
        return;
    }

    Float_3x3 surfaceH = (Float_3x3)0;
    Float_3x3 waterDepth = (Float_3x3)0;
    Float2_3x3 momentum = (Float2_3x3)0;
    [unroll] for (int x = -1; x <=1; ++x)
    [unroll] for (int y = -1; y <=1; ++y) {
        int2 offset = int2(x, y);
        int2 nextId = clamp(int2(id.xy) + offset, 0, _SweGridRes - 1);
        SweCell cell = LoadSwe(nextId);
        surfaceH.Set(offset, cell.U.h + GetBedElevation(nextId));
        waterDepth.Set(offset, cell.U.h);
        momentum.Set(offset, cell.U.mom);
    }

    float smoothH = waterDepth.GetSmoothedVal();
    float2 smoothMom = momentum.GetSmoothedVal();

    float safeDx = max(_dxSwe, 0.001f);
    float safeH = max(smoothH, H_MIN);

    float2 smoothVel = smoothMom / safeH;

    float grad_mag = length(surfaceH.Gradient(safeDx));
    float laplacian_Eta = surfaceH.Laplacian(safeDx);
    
    float speed = sqrt(max(0, dot(smoothVel, smoothVel)));
    float fr = speed / sqrt(GRAVITY * safeH);

    // 昇華の判定条件
    // ・水面の勾配が閾値以上
    // ・ラプラシアン(～波の尖り具合)が閾値以上
    // ・フルード数(～流れの激しさ)が閾値以上
    
    // 閾値をすべて「以上」で判定するためラプラシアンはマイナスを付ける
    bool isBreaking = false;
    if (grad_mag > _GradThreshold) isBreaking = true;
    if (-laplacian_Eta > _LaplacianThreshold) isBreaking = true;
    if (fr > _FroudeThreshold) isBreaking = true;

    if (isBreaking)
    {
        // 昇華は連成の1更新につき1回。SWEのサブステップ数によらず、連成が進める時間で変換する。
        float conversion_rate = 1.0f - exp(-_ConversionRateMultiplier * _dtApic);
        float delta_h = (current.U.h - H_MIN) * conversion_rate;
        if (delta_h <= 0) {
            StoreSwe(id.xy, current);
            return;
        }

        // 質量は密度1として体積で表している。目標体積から生成数を決める。
        // 上限に達しても粒子を重くせず、移しきれない水はSWEに残す。
        uint p_len, p_stride;
        _ApicParticle.GetDimensions(p_len, p_stride);
        uint maxCount = min((uint)max(_MaxSublimationParticlesPerCell, 1), p_len);
        if (maxCount == 0) {
            StoreSwe(id.xy, current);
            return;
        }
        float targetVolume = max(_TargetParticleVolume, 0.001f);
        float requestedVolume = delta_h * safeDx * safeDx;
        float transferVolume = min(requestedVolume, (float)maxCount * targetVolume);
        uint count = min((uint)max(floor(transferVolume / targetVolume + 0.5f), 1.0f), maxCount);

        // 粒子数は整数なので、端数を均等に分けて目標に近い体積にする。
        // 目標より少量しか昇華しない場合も、小さい粒子として移す。
        float mass_per_particle = transferVolume / (float)count;
        // P2Gは8点へ固定小数点で分配する。均等分配時に1点1単位になる体積を下限とし、
        // 丸めですべて0になり得る極小粒子を増やさない。移さない体積はSWEに残す。
        float minParticleVolume = 8.0f / ATOMIC_SCALE;
        if (mass_per_particle < minParticleVolume) {
            StoreSwe(id.xy, current);
            return;
        }

        // 判定用の平滑化速度とは分け、移す運動量には昇華元セルの速度を使う。
        SweColumnVelocity column;
        column.horizontal = current.U.mom / current.U.h;
        float2 velocityL = GetSublimationVelocity(waterDepth.Get(-I2x), momentum.Get(-I2x), column.horizontal);
        float2 velocityR = GetSublimationVelocity(waterDepth.Get( I2x), momentum.Get( I2x), column.horizontal);
        float2 velocityB = GetSublimationVelocity(waterDepth.Get(-I2y), momentum.Get(-I2y), column.horizontal);
        float2 velocityT = GetSublimationVelocity(waterDepth.Get( I2y), momentum.Get( I2y), column.horizontal);
        // 衝撃波付近の過大な速度勾配を抑えるため、SWEと同じminmod制限を使う。
        column.gradientX = _MinMod(column.horizontal - velocityL, velocityR - column.horizontal) / safeDx;
        column.gradientY = _MinMod(column.horizontal - velocityB, velocityT - column.horizontal) / safeDx;
        column.bedSlope = surfaceH.Gradient(safeDx) - waterDepth.Gradient(safeDx);
        float bedHeight = surfaceH.Get(int2(0, 0)) - current.U.h;

        uint start_idx;
        InterlockedAdd(_ParticleCounter[0], count, start_idx);

        // 記録用のマスクに収まる64個ずつ処理し、生成上限には固定の制限を設けない。
        // 各組で体積と水平運動量を移すため、全体の収支も保たれる。
        for (uint batchStart = 0; batchStart < count; batchStart += 64) {
            uint batchCount = min(64u, count - batchStart);
            uint spawned_count = 0;
            uint2 spawnedMask = 0;
            float2 offsetSum = 0;

            for (uint i = 0; i < batchCount; i++) {
                uint spawnIndex = batchStart + i;
                uint p_idx = (start_idx + spawnIndex) % p_len;
                if (_ApicParticle[p_idx].mass > 0) continue;

                ApicParticle p = (ApicParticle)0;
                p.mass = mass_per_particle;
                p.age = 0;

                float3 random = SineHash33(int3(id.xy, spawnIndex));

                _ApicParticle[p_idx] = p;
                uint bit = 1u << (i & 31u);
                if (i < 32) spawnedMask.x |= bit;
                else spawnedMask.y |= bit;
                offsetSum += (random.xy - 0.5f) * _dxSwe;
                spawned_count++;
            }

            float actual_sublimated_mass = mass_per_particle * (float)spawned_count;
            float actual_delta_h = actual_sublimated_mass / (safeDx * safeDx);
            float2 spawnCenterOffset = offsetSum / max(1.0f, (float)spawned_count);
            float2 transferredMomentum = 0;

            for (uint j = 0; j < batchCount; j++) {
                uint mask = (j < 32) ? spawnedMask.x : spawnedMask.y;
                if ((mask & (1u << (j & 31u))) == 0) continue;

                uint spawnIndex = batchStart + j;
                uint p_idx = (start_idx + spawnIndex) % p_len;
                ApicParticle p = _ApicParticle[p_idx];
                float3 random = SineHash33(int3(id.xy, spawnIndex));
                float2 offset = (random.xy - 0.5f) * _dxSwe;
                float localBed = bedHeight + dot(column.bedSlope, offset);

                // 枠不足でも、実際に取り除いた層の中に生成する。
                float heightAboveBed = current.U.h - actual_delta_h + random.z * actual_delta_h;
                p.position.xy = _WorldOffset.xy + ((float2)id.xy + random.xy) * _dxSwe;
                p.position.z = localBed + heightAboveBed;
                // 同じ組の粒子は等質量。組の重心からのずれを使い、
                // 速度勾配を持たせても平均水平速度を元セルの速度と一致させる。
                column.Apply(p, offset - spawnCenterOffset, heightAboveBed);
                transferredMomentum += p.mass * p.velocity.xy;
                _ApicParticle[p_idx] = p;
            }

            if (_DiagnosticsEnabled != 0)
                _SublimationDiagnosticEvents[id.xy] += actual_sublimated_mass;
            current.U.h -= actual_delta_h;
            current.U.mom -= transferredMomentum / (safeDx * safeDx);
        }
    }
    StoreSwe(id.xy, current);
}

#endif
