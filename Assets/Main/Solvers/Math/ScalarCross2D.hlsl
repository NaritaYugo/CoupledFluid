#ifndef REIMU_SCALAR_CROSS_2D_INCLUDED
#define REIMU_SCALAR_CROSS_2D_INCLUDED

// 中心と各軸の負・正方向にある、計5点のスカラー値。
// テクスチャの読み取りや境界条件は呼び出し側で扱う。
struct ScalarCross2D {
    float center;
    float2 negative;
    float2 positive;

    float2 Gradient(float dx) {
        return (positive - negative) / (2.0f * dx);
    }

    float Laplacian(float dx) {
        float sum = negative.x + positive.x + negative.y + positive.y;
        return (sum - 4.0f * center) / (dx * dx);
    }
};

#endif
