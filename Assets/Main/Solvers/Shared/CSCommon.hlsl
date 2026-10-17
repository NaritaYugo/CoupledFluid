#ifndef CS_COMMON_HLSL
#define CS_COMMON_HLSL

Texture2D<float> TerrainHeightMap;
RWStructuredBuffer<int> _ApicMassInt;

// ==========================================
// データ構造体
// ==========================================
struct SWECell {
    float h;
    float hu;
    float hv;
    float foam;
};

struct APICParticle {
    float3 position;
    float mass;
    float3 velocity;
    float age;
    float3 c1; float pad_c1;
    float3 c2; float pad_c2;
    float3 c3; float pad_c3;
};

// ==========================================
// 共通の定数
// ==========================================
static const float GRAVITY = 9.81f;
static const float H_MIN = 0.001f;
static const float ATOMIC_SCALE = 10000.0f;

// ==========================================
// 共通のシミュレーション変数
// ==========================================
float2 _SweGridRes;
float3 _ApicGridRes;
float _dxSwe;
float _dxApic;

float _dtApic;
float _dtSwe;
float2 _WorldOffset; // 領域追従用

// ==========================================
// 共通のヘルパー関数
// ==========================================
// 浮動小数点型のアトミック加算
inline void AtomicAddFloat(RWStructuredBuffer<uint> buffer, uint index, float value) {
    uint comp = buffer[index];
    uint orig;
    
    [allow_uav_condition]
    while (true)
    {
        float newValue = asfloat(comp) + value;
        uint newValueUint = asuint(newValue);
        InterlockedCompareExchange(buffer[index], comp, newValueUint, orig);
        if (orig == comp) break;
        comp = orig;
    }
}

// APICの原点を海面(0m)からグリッドの高さ半分だけ下げた位置にする
inline float3 GetAPICOrigin() {
    return float3(
        _WorldOffset.x,
        _WorldOffset.y,
        - (_ApicGridRes.z * 0.5f) * _dxApic
    );
}

inline bool IsObstacle(uint3 id) {
    float3 apic_origin = GetAPICOrigin();
    float2 cell_world_pos = apic_origin.xy + (float2(id.x, id.y) + 0.5f) * _dxApic;
    float2 swe_local_pos = cell_world_pos - _WorldOffset;
    int swe_x = clamp((int)floor(swe_local_pos.x / _dxSwe), 0, (int)_SweGridRes.x - 1);
    int swe_y = clamp((int)floor(swe_local_pos.y / _dxSwe), 0, (int)_SweGridRes.y - 1);
    
    int flipped_y = (int)_SweGridRes.y - 1 - swe_y;
    float b_c = TerrainHeightMap.Load(int3(swe_x, flipped_y, 0)).r;
    float z_bottom = apic_origin.z + id.z * _dxApic;
    
    // SWEの水深(h_swe)は含めず、純粋な地形のみを障害物とする
    return z_bottom <= b_c;
}

inline uint FlattenIndex(uint3 id) {
    return id.z * (_ApicGridRes.x * _ApicGridRes.y) + id.y * _ApicGridRes.x + id.x;
}

inline bool HasParticles(uint3 id) {
    int flatIdx = FlattenIndex(id);
    return _ApicMassInt[flatIdx] > 0;
}

inline float GetData(RWStructuredBuffer<int> buffer, uint3 id, uint axis, float defaultValue) {
    if (any(id >= (uint3)_ApicGridRes) || IsObstacle(id)) return defaultValue;
    return asfloat(buffer[FlattenIndex(id)]);
}

inline float GetData(RWStructuredBuffer<float> buffer, uint3 id, uint axis, float defaultValue) {
    if (any(id >= (uint3)_ApicGridRes) || IsObstacle(id)) return defaultValue;
    return buffer[FlattenIndex(id)];
}

#endif