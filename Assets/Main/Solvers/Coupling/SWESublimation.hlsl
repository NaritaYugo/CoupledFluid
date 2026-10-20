#ifndef SWE_SUBLIMATION_INCLUDED
#define SWE_SUBLIMATION_INCLUDED

#include "../Math/MathConstants.hlsl"
#include "../Math/Hash.hlsl"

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

    float smooth_h = 0;
    float2 smooth_mom = float2(0, 0);

    [unroll] for (int x = -1; x <= 1; ++x)
    [unroll] for (int y = -1; y <= 1; ++y) {
        int2 nextId = clamp(id.xy + int2(x, y), 0, _SweGridRes - 1);

        SweCell sweCell = LoadSwe(int2(nextId));
        float w = 0.0625f;

        if (x == 0 && y == 0) w = 0.25f;
        else if (abs(x) + abs(y) == 1)  w = 0.125f;

        smooth_h += sweCell.U.h * w;
        smooth_mom += sweCell.U.mom * w;
    }

    float safe_dx = max(_dxSwe, 0.001f);
    float safe_h = max(smooth_h, 0.001f);

    SweCell cL = LoadSwe(clamp(id.xy - I2x, 0, _SweGridRes - 1));
    SweCell cR = LoadSwe(clamp(id.xy + I2x, 0, _SweGridRes - 1));
    SweCell cD = LoadSwe(clamp(id.xy - I2y, 0, _SweGridRes - 1));
    SweCell cU = LoadSwe(clamp(id.xy + I2y, 0, _SweGridRes - 1));

    float2 smooth_velocity = smooth_mom / safe_h;
    float u_c = smooth_velocity.x;
    float v_c = smooth_velocity.y;

    float B_L = GetBedElevation(clamp(id.xy - I2x, 0, _SweGridRes - 1));
    float B_R = GetBedElevation(clamp(id.xy + I2x, 0, _SweGridRes - 1));
    float B_D = GetBedElevation(clamp(id.xy - I2y, 0, _SweGridRes - 1));
    float B_U = GetBedElevation(clamp(id.xy + I2y, 0, _SweGridRes - 1));
    float B_C = GetBedElevation(id.xy);

    float Eta_L = cL.U.h + B_L;
    float Eta_R = cR.U.h + B_R;
    float Eta_D = cD.U.h + B_D;
    float Eta_U = cU.U.h + B_U;
    float Eta_C = current.U.h + B_C;

    float dEta_dx = (Eta_R - Eta_L) / (2.0f * safe_dx);
    float dEta_dy = (Eta_U - Eta_D) / (2.0f * safe_dx);
    float grad_mag = sqrt(max(0, dEta_dx * dEta_dx + dEta_dy * dEta_dy));
    
    float laplacian_Eta = (Eta_L + Eta_R + Eta_D + Eta_U - 4.0f * Eta_C) / (safe_dx * safe_dx);
    
    float speed = sqrt(max(0, u_c * u_c + v_c * v_c));
    float fr = speed / sqrt(GRAVITY * safe_h);

    // 昇華(砕波)の判定条件
    // 1. 水面の勾配が閾値以上
    // 2. 波の尖り具合(ラプラシアン)がマイナスの閾値以下
    // 3. フルード数が閾値以上
    bool is_breaking = false;
    if (grad_mag > grad_threshold) is_breaking = true;          
    if (laplacian_Eta < laplacian_threshold) is_breaking = true; // laplacian_h から変更
    if (fr > fr_threshold) is_breaking = true;

    if (is_breaking)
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
            float B_C = GetBedElevation(id.xy);
            float spawn_base_z = B_C + current.U.h - delta_h;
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
