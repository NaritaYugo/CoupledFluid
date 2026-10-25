#ifndef BASIC_FUNCTIONS_HLSL
#define BASIC_FUNCTIONS_HLSL

inline float divide(float divident, float divisor) {
    return sign(divisor) * divident / max(abs(divisor), 1e-5);
}

inline float2 divide(float2 divident, float2 divisor) {
    return sign(divisor) * divident / max(abs(divisor), 1e-5);
}

inline float3 divide(float3 divident, float3 divisor) {
    return sign(divisor) * divident / max(abs(divisor), 1e-5);
}


inline float sq(float v) {
    return v*v;
}

inline float sq(float2 v){
    return dot(v, v);
}

inline float sq(float3 v){
    return dot(v, v);
}


inline float2 rotate(float2 v, float deg) {
    float s, c;
    sincos(radians(deg), s, c);

    return float2(c * v.x - s * v.y, s * v.x + c * v.y);
}



#endif