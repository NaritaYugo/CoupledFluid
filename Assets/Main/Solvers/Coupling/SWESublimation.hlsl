#ifndef SWE_SUBLIMATION_INCLUDED
#define SWE_SUBLIMATION_INCLUDED

#include "../Math/MathConstants.hlsl"
#include "../Math/Hash.hlsl"
#include "../Math/ScalarCross2D.hlsl"

RWStructuredBuffer<ApicParticle> _ApicParticle;
RWStructuredBuffer<uint> _ParticleCounter;
RWTexture2D<float> _SublimationDiagnosticEvents;
float fr_threshold;
float grad_threshold;
float laplacian_threshold;
float conversion_rate_multiplier;
float push_z_multiplier;
float splash_velocity_multiplier;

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

    // 中央1/4
    float bedC = GetBedElevation(id.xy);
    ScalarCross2D surface;
    surface.center = current.U.h + bedC;
    float smoothH = current.U.h * 0.25f;
    float2 smoothMom = current.U.mom * 0.25f;

    // 上下左右1/8
    [unroll] for (int x = 0; x < 2; ++x) {
        int2 offset = I2[x];
        int2 negativeId = clamp(int2(id.xy) - offset, 0, _SweGridRes - 1);
        int2 positiveId = clamp(int2(id.xy) + offset, 0, _SweGridRes - 1);
        SweCell negative = LoadSwe(negativeId);
        SweCell positive = LoadSwe(positiveId);
        surface.negative[x] = negative.U.h + GetBedElevation(negativeId);
        surface.positive[x] = positive.U.h + GetBedElevation(positiveId);
        smoothH += (negative.U.h + positive.U.h) * 0.125f;
        smoothMom += (negative.U.mom + positive.U.mom) * 0.125f;
    }

    // 対角1/16
    int2 corners[4] = {int2(-1, -1), int2(-1, 1), int2(1, -1), int2(1, 1)};
    [unroll] for (int i = 0; i < 4; ++i) {
        int2 nextId = clamp(id.xy + corners[i], 0, _SweGridRes - 1);
        SweCell diagonal = LoadSwe(nextId);
        smoothH += diagonal.U.h * 0.0625f;
        smoothMom += diagonal.U.mom * 0.0625f;
    }

    float safe_dx = max(_dxSwe, 0.001f);
    float safe_h = max(smoothH, 0.001f);

    float2 smooth_velocity = smoothMom / safe_h;
    float u_c = smooth_velocity.x;
    float v_c = smooth_velocity.y;

    float grad_mag = length(surface.Gradient(safe_dx));
    float laplacian_Eta = surface.Laplacian(safe_dx);
    
    float speed = sqrt(max(0, u_c * u_c + v_c * v_c));
    float fr = speed / sqrt(GRAVITY * safe_h);

    // 昇華(砕波)の判定条件
    // 1. 水面の勾配が閾値以上
    // 2. 波の尖り具合(ラプラシアン)がマイナスの閾値以下
    // 3. フルード数が閾値以上
    bool isBreaking = false;
    if (grad_mag > grad_threshold) isBreaking = true;
    if (laplacian_Eta < laplacian_threshold) isBreaking = true; // laplacian_h から変更
    if (fr > fr_threshold) isBreaking = true;

    if (isBreaking)
    {
        float conversion_rate = 1.0f - exp(-conversion_rate_multiplier * _dtSwe); 
        float delta_h = (current.U.h - h_min) * conversion_rate;
        if (delta_h < 0.05f) {
            StoreSwe(id.xy, current);
            return;
        }

        float sublimated_mass = delta_h * safe_dx * safe_dx; 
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
            float spawn_base_z = bedC + current.U.h - delta_h;
            p.position.z = spawn_base_z + random.z * delta_h;

            float2 flowDir = float2(u_c, v_c);
            float flow_speed = length(flowDir);
            if (flow_speed > 0.001f) flowDir /= flow_speed;
            else flowDir = float2(0, 0);

            // 連続の式を援用して鉛直速度を計算
            float c_wave = sqrt(9.81f * safe_h);
            float curl_boost = c_wave * 0.8f; 
            float push_z = clamp(max(0, -laplacian_Eta) * push_z_multiplier, 0, c_wave);

            p.velocity.xy = smooth_velocity + flowDir * curl_boost + (random.xy - 0.5) * 2 * _dxSwe;
            p.velocity.z = push_z + (random.z * splash_velocity_multiplier) * c_wave; 
            p.c1 = 0;
            p.c2 = 0;
            p.c3 = 0;

            _ApicParticle[p_idx] = p;
            spawned_count++;
        }

        float actual_sublimated_mass = mass_per_particle * (float)spawned_count;
        float actual_delta_h = actual_sublimated_mass / (safe_dx * safe_dx);
        if (_DiagnosticsEnabled != 0)
            _SublimationDiagnosticEvents[id.xy] += actual_sublimated_mass;
        current.U.h -= actual_delta_h;
        float remain_ratio = (current.U.h > 0.001f) ? (current.U.h / (current.U.h + actual_delta_h)) : 0;
        current.U.mom *= remain_ratio;
    }
    StoreSwe(id.xy, current);
}

#endif
