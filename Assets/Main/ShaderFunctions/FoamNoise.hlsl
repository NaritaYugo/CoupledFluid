#ifndef FOAM_NOISE_INCLUDED
#define FOAM_NOISE_INCLUDED

// 画像を使わず、格子点ごとに八方向の勾配を選ぶ。
uint FoamNoiseHash(int2 cell)
{
    uint h = (uint)cell.x * 0x9e3779b9u ^ (uint)cell.y * 0x85ebca6bu;
    h ^= h >> 16;
    h *= 0x7feb352du;
    h ^= h >> 15;
    return h;
}

float2 FoamNoiseGradient(int2 cell)
{
    uint h = FoamNoiseHash(cell);
    float sx = (h & 1u) == 0u ? 1.0f : -1.0f;
    float sy = (h & 2u) == 0u ? 1.0f : -1.0f;
    float2 axis = (h & 2u) == 0u ? float2(sx, 0.0f) : float2(0.0f, sx);
    float2 diagonal = float2(sx, sy) * 0.70710678f;
    return (h & 4u) == 0u ? axis : diagonal;
}

float FoamGradientNoise(float2 position)
{
    int2 cell = int2(floor(position));
    float2 f = frac(position);
    float2 fade = f * f * f * (f * (f * 6.0f - 15.0f) + 10.0f);

    float n00 = dot(FoamNoiseGradient(cell), f);
    float n10 = dot(FoamNoiseGradient(cell + int2(1, 0)), f - float2(1, 0));
    float n01 = dot(FoamNoiseGradient(cell + int2(0, 1)), f - float2(0, 1));
    float n11 = dot(FoamNoiseGradient(cell + int2(1, 1)), f - float2(1, 1));
    return lerp(lerp(n00, n10, fade.x), lerp(n01, n11, fade.x), fade.y);
}

float2 RotateFoamNoise(float2 position)
{
    return float2(0.8f * position.x - 0.6f * position.y,
        0.6f * position.x + 0.8f * position.y);
}

float CoastalFoamNoise(float2 position, float pixelFootprint)
{
    // 大きな入り江を作り、その内側へ中・小の切れ込みを重ねる。
    // スケールごとに回転し、格子に沿った模様が目立たないようにする。
    float2 broadPos = position * 0.35f;
    float broad = FoamGradientNoise(broadPos);

    float2 middlePos = RotateFoamNoise(broadPos) * 2.3f
        + float2(broad, -broad) * 0.45f;
    float middle = FoamGradientNoise(middlePos);

    // 画素より細かい模様はちらつきの原因になるので、遠方では計算を省く。
    float fineBlend = 1.0f - smoothstep(0.12f, 0.32f, pixelFootprint);
    float fine = 0.0f;
    if (fineBlend > 0.0f)
    {
        float2 finePos = RotateFoamNoise(middlePos) * 2.3f
            + float2(-middle, middle) * 0.35f;
        fine = FoamGradientNoise(finePos);
    }

    // absの折れ目を使い、丸い島状の輪郭ではなく細く尖った枝を作る。
    float coast = 0.60f * broad + 0.27f * middle + 0.13f * fine * fineBlend;
    float ridges = 0.30f * (0.24f - abs(middle))
        + 0.17f * (0.24f - abs(fine)) * fineBlend;
    return saturate(0.5f + 1.7f * (coast + ridges));
}

#endif
