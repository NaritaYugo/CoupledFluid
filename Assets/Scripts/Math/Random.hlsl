#ifndef COUPLING_FLUID_MATH_RANDOM_INCLUDED
#define COUPLING_FLUID_MATH_RANDOM_INCLUDED

#include "Assets/Scripts/Math/MathConstants.hlsl"
#include "Assets/Scripts/Math/Hash.hlsl"

float NextRandomFloat(inout uint state) {
    state = PcgHash(state);
    return float(state) / 4294967296.0;
}

// Box-Muller変換。一様乱数2個から、平均0・分散1の正規乱数2個を作る
float2 GaussianFromUniform(float2 samples) {
    float u1 = max(1e-6, samples.x);
    float u2 = samples.y;
    float r = sqrt(-2.0 * log(u1));
    float theta = 2.0 * PI * u2;
    return float2(r * cos(theta), r * sin(theta));
}

float2 NextGaussianPair(inout uint state) {
    float2 samples;
    samples.x = NextRandomFloat(state);
    samples.y = NextRandomFloat(state);
    return GaussianFromUniform(samples);
}

#endif
