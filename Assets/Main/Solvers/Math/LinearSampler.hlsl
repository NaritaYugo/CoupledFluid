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


#endif