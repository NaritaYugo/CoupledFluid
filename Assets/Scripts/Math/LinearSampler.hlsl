#ifndef LINEAR_SAMPLER_HLSL
#define LINEAR_SAMPLER_HLSL

float BilinearWeight(float2 fraction, int2 corner) {
    float2 w = lerp(1.0f - fraction, fraction, (float2)corner);
    return w.x * w.y;
}

float SampleBilinear(Texture2D<float> tex, float2 texelPos, int2 dimensions) {
    int2 basePos = (int2)floor(texelPos);
    float2 fraction = frac(texelPos);
    float value = 0;
    [unroll] for (int y = 0; y <= 1; ++y)
    [unroll] for (int x = 0; x <= 1; ++x) {
        int2 corner = int2(x, y);
        int2 index = clamp(basePos + corner, 0, dimensions - 1);
        value += tex.Load(int3(index, 0)) * BilinearWeight(fraction, corner);
    }

    return value;
}

float4 SampleBilinear(Texture2D<float4> tex, float2 texelPos, int2 dimensions) {
    int2 basePos = (int2)floor(texelPos);
    float2 fraction = frac(texelPos);
    float4 value = 0;
    [unroll] for (int y = 0; y <= 1; ++y)
    [unroll] for (int x = 0; x <= 1; ++x) {
        int2 corner = int2(x, y);
        int2 index = clamp(basePos + corner, 0, dimensions - 1);
        value += tex.Load(int3(index, 0)) * BilinearWeight(fraction, corner);
    }

    return value;
}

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


float SampleTrilinear(Texture3D<float> tex, float3 texelPos, int3 dimensions) {
    int3 basePos = (int3)floor(texelPos);
    float3 fraction = frac(texelPos);
    float value = 0;

    [unroll] for (int z = 0; z <= 1; ++z)
    [unroll] for (int y = 0; y <= 1; ++y)
    [unroll] for (int x = 0; x <= 1; ++x) {
        int3 corner = int3(x, y, z);
        int3 index = clamp(basePos + corner, 0, dimensions - 1);
        value += tex.Load(int4(index, 0)) * TrilinearWeight(fraction, corner);
    }

    return value;
}

#endif
