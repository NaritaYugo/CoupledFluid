#ifndef APIC_SURFACE_DENSITY_INCLUDED
#define APIC_SURFACE_DENSITY_INCLUDED

#include "Assets/Scripts/Math/LinearSampler.hlsl"

RWTexture2D<float2> _ApicSurfaceDensity;
uint _ApicSurfaceDensityWidth;

// 生の密集度と領域端のフェードを粒子ごとに保存する
// 描画側のしきい値をここでは適用せず、停止中のマテリアル変更にも対応する
float2 ComputeSurfaceDensity(ApicParticle particle) {
    float3 gridPosition = (particle.position - GetAPICOrigin()) / _dxApic;
    float3 distanceToEdge = min(gridPosition, (float3)_ApicGridRes - gridPosition);
    float edgeDistance = min(distanceToEdge.x, min(distanceToEdge.y, distanceToEdge.z));

    // 領域外の弾道粒子は小さな飛沫として描く。端の質量を領域外へ引き延ばさない
    if (edgeDistance <= 0.1f) return float2(0, 0);

    float3 coordinate = gridPosition - 0.5f;
    int3 baseIndex = (int3)floor(coordinate);
    float3 fraction = frac(coordinate);
    float mass = 0.0f;
    [unroll] for (int z = 0; z <= 1; z++)
    [unroll] for (int y = 0; y <= 1; y++)
    [unroll] for (int x = 0; x <= 1; x++)
    {
        int3 corner = int3(x, y, z);
        int3 index = clamp(baseIndex + corner, 0, (int3)_ApicGridRes - 1);
        mass += (float)_ApicCellMassRead.Load(int4(index, 0))
            * TrilinearWeight(fraction, corner) * (1.0f / ATOMIC_SCALE);
    }

    // P2Gと同じ重みで読み、自分が書いた質量を除く
    // 境界で複数の重みが同じセルへ集まる場合は、その軸の重みの和が1になる
    float3 selfWeight = fraction * fraction + (1.0f - fraction) * (1.0f - fraction);
    if (baseIndex.x < 0 || baseIndex.x >= _ApicGridRes.x - 1) selfWeight.x = 1.0f;
    if (baseIndex.y < 0 || baseIndex.y >= _ApicGridRes.y - 1) selfWeight.y = 1.0f;
    if (baseIndex.z < 0 || baseIndex.z >= _ApicGridRes.z - 1) selfWeight.z = 1.0f;
    
    float selfMass = particle.mass * selfWeight.x * selfWeight.y * selfWeight.z;
    float cellVolume = _dxApic * _dxApic * _dxApic;
    // 固定小数点の丸め誤差1単位を除き、自分だけで正の密集度が付くのを防ぐ。
    // 格子幅は設定検証で正なので、体積に別の下限を加える必要はない。
    float density = max(mass - selfMass - (1.0f / ATOMIC_SCALE), 0.0f) / cellVolume;
    return float2(density, smoothstep(0.1f, 0.6f, edgeDistance));
}

[numthreads(64, 1, 1)]
void PrepareSurfaceDensity(uint3 id : SV_DispatchThreadID) {
    if (id.x >= _ActiveParticleCount.Load(0)) return;
    
    uint particleId = _ActiveParticleListRead[id.x];
    ApicParticle particle = _ApicParticleRead[particleId];
    uint2 texel = uint2(particleId % _ApicSurfaceDensityWidth, particleId / _ApicSurfaceDensityWidth);
    _ApicSurfaceDensity[texel] = particle.mass > 0 ? ComputeSurfaceDensity(particle) : float2(0, 0);
}

#endif
