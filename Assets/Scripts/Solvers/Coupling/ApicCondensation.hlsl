#ifndef REIMU_APIC_CONDENSATION_INCLUDED
#define REIMU_APIC_CONDENSATION_INCLUDED

#include "Assets/Scripts/Math/MathConstants.hlsl"

RWStructuredBuffer<float2> _ParticleDiagnosticEvents;
int _DiagnosticsEnabled;
RWTexture2D<int> _DeltaHScaled;
RWTexture2D<int> _DeltaHuScaled;
RWTexture2D<int> _DeltaHvScaled;
float _HorizontalMomentumTransfer;
float _VerticalMomentumToWave;

// APICからSWE
[numthreads(64, 1, 1)]
void Condense (uint3 id : SV_DispatchThreadID) {
    uint count = _ActiveParticleCount.Load(0);
    if (id.x >= count) return;
    
    uint particleId = _ActiveParticleListRead[id.x];
    uint p_len, p_stride;
    _ApicParticle.GetDimensions(p_len, p_stride);
    if (particleId >= p_len) return;

    ApicParticle p = _ApicParticle[particleId];
    if (p.mass <= 0) return;

    p.age += _dtApic;

    // SWEの外に落ちた粒子はFFTの水面で消す
    if (!IsInsideSweArea(p.position.xy)) {
        if (p.velocity.z <= 0) {
            if (p.position.z <= GetFftHeight(p.position.xy)) {
            if (_DiagnosticsEnabled != 0) {
                    float2 events = _ParticleDiagnosticEvents[particleId];
                events.x += p.mass;
                _ParticleDiagnosticEvents[particleId] = events;
            }
            p.mass = 0;
            }
        }
        _ApicParticle[particleId] = p;
        return;
    }

    float2 sweLocalPos = p.position.xy - _WorldOffset;
    float2 swePos = sweLocalPos / _dxSwe;
    int2 centerId = clamp((int2)swePos, 0, _SweGridRes - 1);

    float terrainH = TerrainHeightMap.Load(int3(centerId, 0)).r;
    float2 cell_worldPos = _WorldOffset + float2(centerId) * _dxSwe;
    float fftY = GetFftHeight(cell_worldPos);
    float current_surface_z = terrainH + _SweStateRead.Load(int3(centerId, 0)).x + fftY;

    // Z軸で判定; 着水時の勢い（velocity.z）が強い場合は吸収させず、波として残す
    if (p.position.z <= current_surface_z && p.age > 0.1f && p.velocity.z < 2) {
        float total_weight = 0;
        [unroll] for (int i = -1; i <= 1; i++) 
        [unroll] for (int j = -1; j <= 1; j++) {
            int2 cellId = centerId + int2(i, j);
            float2 cellCenter = (float2)cellId + 0.5f;
            float2 dPos = swePos - cellCenter;
            float distSq = dot(dPos, dPos);
            float weight = max(0, 1 - distSq * 0.5f);
            total_weight += weight;
        }

        if (total_weight > 0) {
            float swe_cell_area = _dxSwe * _dxSwe;
            [unroll] for (int i = -1; i <= 1; i++)
            [unroll] for (int j = -1; j <= 1; j++) {
                int2 cellId = centerId + int2(i, j);
                float2 cellCenter = (float2)cellId + 0.5f;
                float2 dPos = swePos - cellCenter; 
                float distSq = dot(dPos, dPos);
                float weight = max(0, 1 - distSq * 0.5f) / total_weight;

                float2 radialDir = cellCenter - swePos;
                float r_len = max(length(radialDir), 0.001f);
                radialDir /= r_len; 

                cellId = clamp(cellId, 0, _SweGridRes - 1);

                float2 deltaMomMass = p.mass * p.velocity * weight * _HorizontalMomentumTransfer;
                float impactEnergy = _VerticalMomentumToWave * p.mass * abs(p.velocity.z) * weight;
                float currentH = max(_SweStateRead.Load(int3(cellId, 0)).x, 0.01f);

                float depthFactor = saturate(currentH / 1); 

                float2 deltaMomWave = impactEnergy * radialDir * depthFactor;

                float deltaH = (p.mass * weight) / swe_cell_area;
                float2 deltaMom = (deltaMomMass + deltaMomWave) / swe_cell_area;

                InterlockedAdd(_DeltaHScaled[cellId],  (int)(deltaH * ATOMIC_SCALE));
                InterlockedAdd(_DeltaHuScaled[cellId], (int)(deltaMom.x * ATOMIC_SCALE));
                InterlockedAdd(_DeltaHvScaled[cellId], (int)(deltaMom.y * ATOMIC_SCALE));
            }
        }
        if (_DiagnosticsEnabled != 0) {
            float2 events = _ParticleDiagnosticEvents[particleId];
            events.y += p.mass;
            _ParticleDiagnosticEvents[particleId] = events;
        }
        p.mass = 0;
    }
    _ApicParticle[particleId] = p;
}


#endif
