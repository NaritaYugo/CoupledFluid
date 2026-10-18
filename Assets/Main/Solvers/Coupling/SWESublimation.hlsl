#ifndef SWE_SUBLIMATION_INCLUDED
#define SWE_SUBLIMATION_INCLUDED

RWStructuredBuffer<APICParticle> _ApicParticle;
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

    SWECell current = LoadSwe(id.xy);

    uint margin = 14; 
    if (any(id.xy < margin) || any(id.xy >= (uint2)_SweGridRes - margin)) {
        StoreSwe(id.xy, current);
        return;
    }

    float h_min = _dxSwe * 0.5f;
    if (current.h <= h_min + 0.1f) {
        StoreSwe(id.xy, current);
        return;
    }

    float smooth_h = 0;
    float smooth_hu = 0;
    float smooth_hv = 0;
    // 中心・上下左右・斜めの重みの合計は1
    [unroll]
    for (int i = -1; i <= 1; i++) {
        [unroll]
        for (int j = -1; j <= 1; j++) {
            int nx = clamp(id.x + i, 0, _SweGridRes.x - 1);
            int ny = clamp(id.y + j, 0, _SweGridRes.y - 1);
            SWECell n_swe = LoadSwe(int2(nx, ny));
            float w = 0.0625f;
            if (i == 0 && j == 0) {
                w = 0.25f;
            } else if (abs(i) + abs(j) == 1) {
                w = 0.125f;
            }
            smooth_h += n_swe.h * w;
            smooth_hu += n_swe.hu * w;
            smooth_hv += n_swe.hv * w;
        }
    }

    float safe_dx = max(_dxSwe, 0.001f);
    float safe_h = max(smooth_h, 0.001f);

    SWECell cL = LoadSwe(int2(max((int)id.x - 1, 0), id.y));
    SWECell cR = LoadSwe(int2(min((int)id.x + 1, _SweGridRes.x - 1), id.y));
    SWECell cD = LoadSwe(int2(id.x, max((int)id.y - 1, 0)));
    SWECell cU = LoadSwe(int2(id.x, min((int)id.y + 1, _SweGridRes.y - 1)));

    float u_c = smooth_hu / safe_h;
    float v_c = smooth_hv / safe_h;

    float B_L = GetBedElevation(max(id.xy - uint2(1, 0), 0));
    float B_R = GetBedElevation(min(id.xy + uint2(1, 0), _SweGridRes - 1));
    float B_D = GetBedElevation(max(id.xy - uint2(0, 1), 0));
    float B_U = GetBedElevation(min(id.xy + uint2(0, 1), _SweGridRes - 1));
    float B_C = GetBedElevation(id.xy);

    float Eta_L = cL.h + B_L;
    float Eta_R = cR.h + B_R;
    float Eta_D = cD.h + B_D;
    float Eta_U = cU.h + B_U;
    float Eta_C = current.h + B_C;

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
        float delta_h = (current.h - h_min) * conversion_rate;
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
        for (uint i = 0; i < count; i++)
        {
            uint p_idx = (start_idx + i) % p_len;
            if (_ApicParticle[p_idx].mass > 0.001f) continue; 

            APICParticle p = (APICParticle)0;
            p.mass = mass_per_particle;
            p.age = 0;

            float rx = frac(sin((id.x + i) * 12.9898f + id.y * 78.233f) * 43758.5453f);
            float ry = frac(sin(id.x * 93.989f  + (id.y + i) * 67.345f) * 43758.5453f);
            float rz = frac(sin((id.x * id.y) * 45.123f + i * 13.567f) * 43758.5453f);

            p.position.x = _WorldOffset.x + ((float)id.x + rx) * _dxSwe;
            p.position.y = _WorldOffset.y + ((float)id.y + ry) * _dxSwe;
            float B_C = GetBedElevation(id.xy);
            float spawn_base_z = B_C + current.h - delta_h; 
            p.position.z = spawn_base_z + rz * delta_h;

            float2 flow_dir = float2(u_c, v_c);
            float flow_speed = length(flow_dir);
            if (flow_speed > 0.001f) flow_dir /= flow_speed;
            else flow_dir = float2(0, 0);

            // 連続の式を援用して鉛直速度を計算
            float c_wave = sqrt(9.81f * safe_h);
            float curl_boost = c_wave * 0.8f; 
            float push_z = clamp(max(0, -laplacian_Eta) * push_z_multiplier, 0, c_wave);

            p.velocity.x = u_c + flow_dir.x * curl_boost + (rx - 0.5f) * 2.0f * _dxSwe; 
            p.velocity.y = v_c + flow_dir.y * curl_boost + (ry - 0.5f) * 2.0f * _dxSwe;
            p.velocity.z = push_z + (rz * splash_velocity_multiplier) * c_wave; 
            p.c1 = float3(0, 0, 0);
            p.c2 = float3(0, 0, 0);
            p.c3 = float3(0, 0, 0);

            _ApicParticle[p_idx] = p;
            spawned_count++;
        }

        float actual_sublimated_mass = mass_per_particle * (float)spawned_count;
        float actual_delta_h = actual_sublimated_mass / (safe_dx * safe_dx);
        if (_DiagnosticsEnabled != 0)
            _SublimationDiagnosticEvents[id.xy] += actual_sublimated_mass;
        current.h -= actual_delta_h;
        float remain_ratio = (current.h > 0.001f) ? (current.h / (current.h + actual_delta_h)) : 0;
        current.hu *= remain_ratio;
        current.hv *= remain_ratio;
    }
    StoreSwe(id.xy, current);
}

#endif
