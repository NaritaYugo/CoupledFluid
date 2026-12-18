#ifndef COUPLING_FLUID_MATH_HASH_INCLUDED
#define COUPLING_FLUID_MATH_HASH_INCLUDED

// 整数格子座標を混ぜる。負の座標もuintへ変換して扱う
uint GridHash2D(int2 cell) {
    uint h = (uint)cell.x * 0x9e3779b9u ^ (uint)cell.y * 0x85ebca6bu;
    h ^= h >> 16;
    h *= 0x7feb352du;
    h ^= h >> 15;
    return h;
}

// 32ビット整数から別の32ビット整数へのPCGハッシュ
uint PcgHash(uint seed) {
    uint state = seed * 747796405u + 2891336453u;
    uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return (word >> 22u) ^ word;
}

// 与えられた位相から0～1の値を作る
float SineHash(float phase) {
    return frac(sin(phase) * 43758.5453f);
}

float3 SineHash33(int3 id) {
    float rx = SineHash((id.x + id.z) * 12.9898f + id.y * 78.233f);
    float ry = SineHash(id.x * 93.989f + (id.y + id.z) * 67.345f);
    float rz = SineHash((id.x * id.y) * 45.123f + id.z * 13.567f);

    return float3(rx, ry, rz);
}

#endif
