#ifndef REIMU_TRILINEAR_WEIGHTS_INCLUDED
#define REIMU_TRILINEAR_WEIGHTS_INCLUDED

// fractionは基準格子点からの距離、cornerは隣接する8格子点のいずれかを表す
float TrilinearWeight(float3 fraction, int3 corner) {
    float3 w = lerp(1.0f - fraction, fraction, (float3)corner);
    return w.x * w.y * w.z;
}

// トリリニア補間を格子座標で微分した重み
float3 TrilinearGradientWeight(float3 fraction, int3 corner) {
    float3 w = lerp(1.0f - fraction, fraction, (float3)corner);
    float3 sign = (float3)corner * 2.0f - 1.0f;
    return sign * float3(w.y * w.z, w.x * w.z, w.x * w.y);
}

#endif
