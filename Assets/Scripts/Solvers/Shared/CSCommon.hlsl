#ifndef CS_COMMON_HLSL
#define CS_COMMON_HLSL

Texture2D<float> TerrainHeightMap;

// =============================================================================
// データ構造体
// =============================================================================
struct SweConserved {
    float h;
    float2 mom;
};

struct SweCell {
    SweConserved U;
    float foam;
};

struct ApicParticle {
    float3 position;
    float mass;
    float3 velocity;
    float age;
    float3 c1; float pad_c1;
    float3 c2; float pad_c2;
    float3 c3; float pad_c3;
};

// =============================================================================
// 共通の定数
// =============================================================================
static const float GRAVITY = 9.8;
static const float H_MIN = 0.001;
static const float ATOMIC_SCALE = 10000.0;
// 軽い粒子の小さい運動量が0に丸められるのを抑えるため、運動量だけ細かく刻む。
// 質量・SWEの移送量とは倍率を分ける。int32の運動量の表現範囲は従来の1/64になる。
static const float APIC_MOMENTUM_SCALE = ATOMIC_SCALE * 64.0;

// セルタイプ
static const int AIR = 0;
static const int SOLID = 1;
static const int FLUID = 2;

// 面タイプ
static const int SOLID_SOLID = 11;
static const int SOLID_FLUID = 12;
static const int FLUID_SOLID = 21;
static const int FLUID_FLUID = 22;

// =============================================================================
// 共通のシミュレーション変数
// =============================================================================
float2 _SweGridRes;
float3 _ApicGridRes;
float _dxSwe;
float _dxApic;

float _dtApic;
float _dtSwe;
float2 _WorldOffset; // 領域追従用

// =============================================================================
// 共通のヘルパー関数
// =============================================================================
// 海面(0m)より上に全高の2/3、下に1/3を配置する
inline float3 GetAPICOrigin() {
    return float3(
        _WorldOffset.x,
        _WorldOffset.y,
        - (_ApicGridRes.z / 3.0) * _dxApic
    );
}

inline bool IsObstacle(uint3 id) {
    float3 apic_origin = GetAPICOrigin();
    float2 cellWorldPos = apic_origin.xy + (float2(id.x, id.y) + 0.5) * _dxApic;

    float2 swePos = cellWorldPos - _WorldOffset;
    int2 sweId = clamp((int2)(swePos / _dxSwe), 0, _SweGridRes - 1);
    
    float b_c = TerrainHeightMap.Load(int3(sweId, 0)).r;
    float z_bottom = apic_origin.z + id.z * _dxApic;
    
    // SWEの水深は含めず、純粋な地形のみを障害物とする
    return z_bottom <= b_c;
}

#endif
