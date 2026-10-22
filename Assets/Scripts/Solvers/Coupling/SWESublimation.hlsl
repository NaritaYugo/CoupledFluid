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
float _PushZMultiplier;
float _SplashVelocityMultiplier;
float _dtSublimation;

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

    float h_min = _dxSwe * 0.5f;
    if (current.U.h <= h_min + 0.1f) {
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
    float safeH = max(smoothH, 0.001f);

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
        // 昇華は1フレームに1回。SWEの更新回数を変えても、既存設定の発生量を変えない。
        float conversion_rate = 1.0f - exp(-_ConversionRateMultiplier * _dtSublimation);
        float delta_h = (current.U.h - h_min) * conversion_rate;
        if (delta_h < 0.05f) {
            StoreSwe(id.xy, current);
            return;
        }

        float sublimated_mass = delta_h * safeDx * safeDx; 
        uint count = (uint)max(1.0f, sublimated_mass);
        count = min(count, 50);

        float mass_per_particle = sublimated_mass / max(1.0f, (float)count);

        uint p_len, p_stride;
        _ApicParticle.GetDimensions(p_len, p_stride);
        
        uint start_idx;
        InterlockedAdd(_ParticleCounter[0], count, start_idx);
        uint spawned_count = 0;

        // 質量保存を満たすように生成すべき粒子数を逆算
        for (uint i = 0; i < count; i++) {
            uint p_idx = (start_idx + i) % p_len;
            if (_ApicParticle[p_idx].mass > 0.001f) continue; 

            ApicParticle p = (ApicParticle)0;
            p.mass = mass_per_particle;
            p.age = 0;

            float3 random = SineHash33(int3(id.xy, i));

            p.position.xy = _WorldOffset.xy + ((float2)id.xy + random.xy) * _dxSwe;
            float spawn_base_z = GetBedElevation(id.xy) + current.U.h - delta_h;
            p.position.z = spawn_base_z + random.z * delta_h;

            float2 flowDir = smoothVel;
            float flow_speed = length(flowDir);
            if (flow_speed > 0.001f) flowDir /= flow_speed;
            else flowDir = float2(0, 0);

            // 連続の式を援用して鉛直速度を計算
            float c_wave = sqrt(9.81f * safeH);
            float curl_boost = c_wave * 0.8f; 
            float push_z = clamp(max(0, -laplacian_Eta) * _PushZMultiplier, 0, c_wave);

            p.velocity.xy = smoothVel + flowDir * curl_boost + (random.xy - 0.5) * 2 * _dxSwe;
            p.velocity.z = push_z + (random.z * _SplashVelocityMultiplier) * c_wave; 
            p.c1 = 0;
            p.c2 = 0;
            p.c3 = 0;

            _ApicParticle[p_idx] = p;
            spawned_count++;
        }

        float actual_sublimated_mass = mass_per_particle * (float)spawned_count;
        float actual_delta_h = actual_sublimated_mass / (safeDx * safeDx);
        if (_DiagnosticsEnabled != 0)
            _SublimationDiagnosticEvents[id.xy] += actual_sublimated_mass;
        current.U.h -= actual_delta_h;
        float remain_ratio = (current.U.h > 0.001f) ? (current.U.h / (current.U.h + actual_delta_h)) : 0;
        current.U.mom *= remain_ratio;
    }
    StoreSwe(id.xy, current);
}

#endif
