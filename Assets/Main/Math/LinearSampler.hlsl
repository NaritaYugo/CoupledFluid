#ifndef LINEAR_SAMPLER_HLSL
#define LINEAR_SAMPLER_HLSL

float SampleBilinear(Texture2D<float> tex, float2 texelPos, int2 dimensions) {
    float2 pos = clamp(texelPos, 0.0f, float2(dimensions - 1));
    int2 p0 = (int2)floor(pos);
    int2 p1 = min(p0 + 1, dimensions - 1);
    float2 f = pos - float2(p0);

    float w00 = (1 - f.x) * (1 - f.y);
    float w10 = f.x * (1 - f.y);
    float w01 = (1 - f.x) * f.y;
    float w11 = f.x * f.y;

    float v00 = tex[int2(p0.x, p0.y)];
    float v10 = tex[int2(p1.x, p0.y)];
    float v01 = tex[int2(p0.x, p1.y)];
    float v11 = tex[int2(p1.x, p1.y)];

    return w00 * v00 + w10 * v10 + w01 * v01 + v11 * w11;
}

float4 SampleBilinear(Texture2D<float4> tex, float2 texelPos, int2 dimensions) {
    float2 pos = clamp(texelPos, 0.0f, float2(dimensions - 1));
    int2 p0 = (int2)floor(pos);
    int2 p1 = min(p0 + 1, dimensions - 1);
    float2 f = pos - float2(p0);

    float w00 = (1 - f.x) * (1 - f.y);
    float w10 = f.x * (1 - f.y);
    float w01 = (1 - f.x) * f.y;
    float w11 = f.x * f.y;

    float4 v00 = tex[int2(p0.x, p0.y)];
    float4 v10 = tex[int2(p1.x, p0.y)];
    float4 v01 = tex[int2(p0.x, p1.y)];
    float4 v11 = tex[int2(p1.x, p1.y)];

    return w00 * v00 + w10 * v10 + w01 * v01 + v11 * w11;
}
// fractionは基準格子点からの距離、cornerは隣接する8格子点のいずれかを表す。
float TrilinearWeight(float3 fraction, int3 corner) {
    float3 w = lerp(1.0f - fraction, fraction, (float3)corner);
    return w.x * w.y * w.z;
}

// トリリニア補間を格子座標で微分した重み。
float3 TrilinearGradientWeight(float3 fraction, int3 corner) {
    float3 w = lerp(1.0f - fraction, fraction, (float3)corner);
    float3 sign = (float3)corner * 2.0f - 1.0f;
    return sign * float3(w.y * w.z, w.x * w.z, w.x * w.y);
}

// texelPosは整数位置がテクセル中心になる座標。境界では各参照点をclampする。
float SampleTrilinear(Texture3D<float> tex, float3 texelPos, int3 dimensions) {
    int3 basePos = (int3)floor(texelPos);
    float3 fraction = frac(texelPos);
    float value = 0;

    [unroll] for (int z = 0; z <= 1; ++z)
    [unroll] for (int y = 0; y <= 1; ++y)
    [unroll] for (int x = 0; x <= 1; ++x) {
        int3 corner = int3(x, y, z);
        int3 index = clamp(basePos + corner, 0, dimensions - 1);
        value += tex[index] * TrilinearWeight(fraction, corner);
    }

    return value;
}

#endif
