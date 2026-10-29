#ifndef SIMULATION_WORKLOAD_INCLUDED
#define SIMULATION_WORKLOAD_INCLUDED

// 粒子ごとのアトミック加算は使わず、活動一覧をグループ単位で数える。
StructuredBuffer<uint> _WorkloadParticleList;
ByteAddressBuffer _WorkloadParticleCount;
RWStructuredBuffer<uint2> _WorkloadPartials;
RWStructuredBuffer<uint4> _WorkloadStats;
int _WorkloadFirstClear, _WorkloadTotalTiles, _WorkloadPaused, _WorkloadOutputOffset;
groupshared uint2 _WorkloadShared[256];

[numthreads(1, 1, 1)]
void BeginWorkload(uint3 id : SV_DispatchThreadID) {
    _WorkloadStats[5] = uint4(_WorkloadFirstClear ? (uint)_WorkloadTotalTiles : _GridWorkArgsRead[6], 0, 0, 0);
}

[numthreads(64, 1, 1)]
void CountWorkloadParticles(uint3 id : SV_DispatchThreadID, uint lane : SV_GroupIndex, uint3 group : SV_GroupID) {
    uint2 count = 0;
    if (id.x < _WorkloadParticleCount.Load(0)) {
        ApicParticle particle = _Particles[_WorkloadParticleList[id.x]];
        if (particle.mass > 0) {
            // P2Gの判定と揃える。凝縮で消えた粒子や、未登録の新生粒子は含めない。
            float3 origin = GetAPICOrigin();
            float3 end = origin + _ApicGridRes * _dxApic;
            bool inside = all(particle.position >= origin + 0.1f) && all(particle.position <= end - 0.1f);
            count = inside ? uint2(1, 0) : uint2(0, 1);
        }
    }
    _WorkloadShared[lane] = count;
    GroupMemoryBarrierWithGroupSync();
    for (uint stride = 32; stride > 0; stride >>= 1) {
        if (lane < stride) _WorkloadShared[lane] += _WorkloadShared[lane + stride];
        GroupMemoryBarrierWithGroupSync();
    }
    if (lane == 0) _WorkloadPartials[group.x] = _WorkloadShared[0];
}

void AccumulateWorkload(uint metric, uint value) {
    uint4 stat = _WorkloadStats[metric];
    // 上位桁を持たせ、長い集計区間でも32bitの合計をあふれさせない。
    uint low = stat.x + value;
    stat.y += low < stat.x ? 1u : 0u;
    stat.x = low;
    stat.z = max(stat.z, value);
    stat.w++;
    _WorkloadStats[metric] = stat;
}

[numthreads(256, 1, 1)]
void FinishWorkload(uint lane : SV_GroupIndex) {
    uint particles = _WorkloadPaused ? 0 : _WorkloadParticleCount.Load(0);
    uint groups = (particles + 63) / 64;
    uint2 count = 0;
    for (uint group = lane; group < groups; group += 256)
        count += _WorkloadPartials[group];
    _WorkloadShared[lane] = count;
    GroupMemoryBarrierWithGroupSync();
    for (uint stride = 128; stride > 0; stride >>= 1) {
        if (lane < stride) _WorkloadShared[lane] += _WorkloadShared[lane + stride];
        GroupMemoryBarrierWithGroupSync();
    }
    if (lane == 0) {
        AccumulateWorkload(0, particles);
        AccumulateWorkload(1, _WorkloadShared[0].x);
        AccumulateWorkload(2, _WorkloadShared[0].y);
        AccumulateWorkload(3, _WorkloadPaused ? 0 : _GridWorkArgsRead[6]);
        AccumulateWorkload(4, _WorkloadPaused ? 0 : _WorkloadStats[5].x);
    }
}

[numthreads(1, 1, 1)]
void SnapshotWorkload(uint3 id : SV_DispatchThreadID) {
    for (uint metric = 0; metric < 5; metric++) {
        // 既存のfloat4読み戻し領域に、整数のビット列をそのまま保存する。
        _Partials[_WorkloadOutputOffset + metric] = asfloat(_WorkloadStats[metric]);
        _WorkloadStats[metric] = 0;
    }
}

#endif
