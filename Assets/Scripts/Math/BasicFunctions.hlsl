#ifndef BASIC_FUNCTIONS_HLSL
#define BASIC_FUNCTIONS_HLSL

inline float divide(float divident, float divisor) {
    return sign(divisor) * divident / max(abs(divisor), 1e-5);
}

inline float2 divide(float2 divident, float2 divisor) {
    return sign(divisor) * divident / max(abs(divisor), 1e-5);
}


#endif