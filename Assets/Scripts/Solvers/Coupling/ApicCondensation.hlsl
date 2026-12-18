#ifndef COUPLING_FLUID_APIC_CONDENSATION_INCLUDED
#define COUPLING_FLUID_APIC_CONDENSATION_INCLUDED

#include "Assets/Scripts/Math/LinearSampler.hlsl"

RWStructuredBuffer<float2> _ParticleDiagnosticEvents;
int _DiagnosticsEnabled;
RWTexture2D<int> _DeltaHScaled;
RWTexture2D<int> _DeltaHuScaled;
RWTexture2D<int> _DeltaHvScaled;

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

    // 上昇中の粒子はSWEに戻さず、3次元の運動を続ける
    if (p.velocity.z > 0) {
        _ApicParticle[particleId] = p;
        return;
    }

    // SWEの外に落ちた粒子はFFTの水面で消す
    if (!IsInsideSweArea(p.position.xy)) {
        if (p.position.z <= GetFftHeight(p.position.xy)) {
            if (_DiagnosticsEnabled != 0) {
                float2 events = _ParticleDiagnosticEvents[particleId];
                events.x += p.mass;
                _ParticleDiagnosticEvents[particleId] = events;
            }
            p.mass = 0;
        }
        _ApicParticle[particleId] = p;
        return;
    }

    // SWEと地形はセル中心にある。水面判定も分配も同じ4点の重みを使う
    float2 coordinate = (p.position.xy - _WorldOffset) / _dxSwe - 0.5f;
    float terrainH = SampleBilinear(TerrainHeightMap, coordinate, (int2)_SweGridRes);
    float waterDepth = SampleBilinear(_SweStateRead, coordinate, (int2)_SweGridRes).x;
    float surfaceHeight = terrainH + waterDepth + GetFftHeight(p.position.xy);
    if (p.position.z > surfaceHeight) {
        _ApicParticle[particleId] = p;
        return;
    }

    float cellArea = _dxSwe * _dxSwe;
    // 体積と水平運動量を全量戻す。鉛直運動量とアフィン成分はSWEに格納できないため破棄する
    // 放射状の力は追加せず、体積の流入による水位変化をSWE自身に解かせる。
    int3 totalChange = (int3)round(p.mass * float3(1, p.velocity.xy) * (ATOMIC_SCALE / cellArea));
    int3 distributed = 0;
    float cumulativeWeight = 0;
    int2 baseIndex = (int2)floor(coordinate);
    float2 fraction = frac(coordinate);

    [unroll] for (int y = 0; y <= 1; y++)
    [unroll] for (int x = 0; x <= 1; x++) {
        int2 corner = int2(x, y);
        int2 cellId = clamp(baseIndex + corner, 0, (int2)_SweGridRes - 1);
        cumulativeWeight += BilinearWeight(fraction, corner);

        // 累積値を丸めて差分を配る。水深増分を非負に保ち、整数化後も合計をtotalChangeに揃える
        int3 cumulativeChange = (int3)round((float3)totalChange * saturate(cumulativeWeight));
        if (x == 1 && y == 1) cumulativeChange = totalChange;
        int3 delta = cumulativeChange - distributed;
        distributed = cumulativeChange;
        if (delta.x != 0) InterlockedAdd(_DeltaHScaled[cellId], delta.x);
        if (delta.y != 0) InterlockedAdd(_DeltaHuScaled[cellId], delta.y);
        if (delta.z != 0) InterlockedAdd(_DeltaHvScaled[cellId], delta.z);
    }

    if (_DiagnosticsEnabled != 0) {
        float2 events = _ParticleDiagnosticEvents[particleId];
        events.y += p.mass;
        _ParticleDiagnosticEvents[particleId] = events;
    }
    p.mass = 0;
    _ApicParticle[particleId] = p;
}


#endif
