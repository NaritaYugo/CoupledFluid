#ifndef MIN_LIMITER_HLSL
#define MIN_LIMITER_HLSL

// MinModリミッター
inline float _MinMod(float a, float b) {
    return 0.5f * (sign(a) + sign(b)) * min(abs(a), abs(b));
}

inline float2 _MinMod(float2 a, float2 b) {
    return 0.5f * (sign(a) + sign(b)) * min(abs(a), abs(b));
}

inline SweConserved MinMod(SweConserved a, SweConserved b) {
    SweConserved res;
    res.h = _MinMod(a.h, b.h);
    res.mom = _MinMod(a.mom, b.mom);
    return res;
}

#endif