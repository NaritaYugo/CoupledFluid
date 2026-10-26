#ifndef APIC_PARTICLE_LIST_INCLUDED
#define APIC_PARTICLE_LIST_INCLUDED

#include "Assets/Scripts/Rendering/Apic/ApicParticleRendering.hlsl"

RWStructuredBuffer<uint> _LiquidParticles, _FoamParticles;
RWStructuredBuffer<uint> _ScreenParticleCounts, _ScreenParticleDrawArgs;
float4x4 _ParticleViewMatrix;
float4 _ParticleFrustumPlanes[6];
int _CullScreenParticles;
groupshared uint2 particlePrefix[64];
groupshared uint2 particleGroupStart;

bool IsParticleVisible(float3 position, float radius) {
    if (_CullScreenParticles == 0) return true;
    float3 centerVS = mul(_ParticleViewMatrix, float4(position.xzy, 1)).xyz;
    [unroll] for (int i = 0; i < 6; i++) {
        float4 plane = _ParticleFrustumPlanes[i];
        // ビルボードは視点空間のXY平面上の正方形。
        float extent = radius * (abs(plane.x) + abs(plane.y));
        if (dot(plane.xyz, centerVS) + plane.w < -extent) return false;
    }
    return true;
}

[numthreads(1, 1, 1)]
void ResetScreenParticles(uint3 id : SV_DispatchThreadID) {
    _ScreenParticleCounts[0] = 0;
    _ScreenParticleCounts[1] = 0;
}

[numthreads(64, 1, 1)]
void ClassifyScreenParticles(uint i : SV_DispatchThreadID, uint lane : SV_GroupIndex) {
    uint particleIndex = 0;
    uint2 selected = 0;
    if (i < _ActiveParticleCount.Load(0)) {
        particleIndex = _ActiveParticleListRead[i];
        ApicParticle particle = _ApicParticleRead[particleIndex];
        if (particle.mass > 0) {
            float density = ParticleDensity(particleIndex);
            bool liquid = density >= _SSFRDensityThreshold;
            if (IsParticleVisible(particle.position, ParticleRadius(density, !liquid)))
                selected = liquid ? uint2(1, 0) : uint2(0, 1);
        }
    }

    // グループ内の累積和を取り、共有カウンタへの加算を各種類につき1回に抑える。
    // 範囲外のスレッドも同期に参加する。
    particlePrefix[lane] = selected;
    GroupMemoryBarrierWithGroupSync();
    for (uint stride = 1; stride < 64; stride <<= 1) {
        uint2 previous = 0;
        if (lane >= stride) previous = particlePrefix[lane - stride];
        GroupMemoryBarrierWithGroupSync();
        particlePrefix[lane] += previous;
        GroupMemoryBarrierWithGroupSync();
    }
    if (lane == 0) {
        uint2 count = particlePrefix[63];
        particleGroupStart = 0;
        if (count.x > 0) InterlockedAdd(_ScreenParticleCounts[0], count.x, particleGroupStart.x);
        if (count.y > 0) InterlockedAdd(_ScreenParticleCounts[1], count.y, particleGroupStart.y);
    }
    GroupMemoryBarrierWithGroupSync();
    uint2 index = particleGroupStart + particlePrefix[lane];
    if (selected.x != 0) _LiquidParticles[index.x - 1] = particleIndex;
    if (selected.y != 0) _FoamParticles[index.y - 1] = particleIndex;
}

[numthreads(1, 1, 1)]
void FinishScreenParticles(uint3 id : SV_DispatchThreadID) {
    // DrawProceduralIndirect用の4整数を、液体・泡の順に並べる。
    [unroll] for (uint kind = 0; kind < 2; kind++) {
        _ScreenParticleDrawArgs[kind * 4] = _ScreenParticleCounts[kind] * 6;
        _ScreenParticleDrawArgs[kind * 4 + 1] = 1;
        _ScreenParticleDrawArgs[kind * 4 + 2] = 0;
        _ScreenParticleDrawArgs[kind * 4 + 3] = 0;
    }
}

#endif
