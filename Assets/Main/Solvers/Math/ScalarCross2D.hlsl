#ifndef REIMU_SCALAR_CROSS_2D_INCLUDED
#define REIMU_SCALAR_CROSS_2D_INCLUDED

// 中心と各軸の負・正方向にある、計5点のスカラー値。
// テクスチャの読み取りや境界条件は呼び出し側で扱う。
struct ScalarCross2D {
    float center;
    float2 negative;
    float2 relPositive;

    float2 Gradient(float dx) {
        return (relPositive - negative) / (2.0f * dx);
    }

    float Laplacian(float dx) {
        float sum = negative.x + relPositive.x + negative.y + relPositive.y;
        return (sum - 4.0f * center) / (dx * dx);
    }
};


// relPosは中心を(0, 0)とする-1〜1の相対座標
struct Float_3x3 {
    float val[9];

    void SetVal(int2 relPos, float v) {
        val[(relPos.y + 1) * 3 + (relPos.x + 1)] = v;
    }

    float GetVal(int2 relPos) {
        return val[(relPos.y + 1) * 3 + (relPos.x + 1)];
    }

    float GetSmoothedVal() {
        float smoothed = 0;
        // 中央1/4
        smoothed += GetVal(int2( 0,  0)) * 0.25;

        // 上下左右1/8
        smoothed += GetVal(int2( 1,  0)) * 0.125;
        smoothed += GetVal(int2(-1,  0)) * 0.125;
        smoothed += GetVal(int2( 0,  1)) * 0.125;
        smoothed += GetVal(int2( 0, -1)) * 0.125;

        // 対角1/16
        smoothed += GetVal(int2(-1, -1)) * 0.0625;
        smoothed += GetVal(int2(-1,  1)) * 0.0625;
        smoothed += GetVal(int2( 1, -1)) * 0.0625;
        smoothed += GetVal(int2( 1,  1)) * 0.0625;
        return smoothed;
    }

    float2 Gradient(float dx) {
        float2 grad;
        grad.x = GetVal(int2(1, 0)) - GetVal(int2(-1, 0));
        grad.y = GetVal(int2(0, 1)) - GetVal(int2(0, -1));
        return grad / (2 * dx);
    }

    float Laplacian(float dx) {
        float sum = GetVal(int2(-1, 0)) + GetVal(int2(1, 0)) + GetVal(int2(0, -1)) + GetVal(int2(0, 1));
        return (sum - 4 * GetVal(int2(0, 0))) / (dx * dx);
    }
};

struct Float2_3x3 {
    float2 val[9];

    void SetVal(int2 relPos, float2 v) {
        val[(relPos.y + 1) * 3 + (relPos.x + 1)] = v;
    }

    float2 GetVal(int2 relPos) {
        return val[(relPos.y + 1) * 3 + (relPos.x + 1)];
    }

    float2 GetSmoothedVal() {
        float2 smoothed = 0;
        // 中央1/4
        smoothed += GetVal(int2( 0,  0)) * 0.25;

        // 上下左右1/8
        smoothed += GetVal(int2( 1,  0)) * 0.125;
        smoothed += GetVal(int2(-1,  0)) * 0.125;
        smoothed += GetVal(int2( 0,  1)) * 0.125;
        smoothed += GetVal(int2( 0, -1)) * 0.125;

        // 対角1/16
        smoothed += GetVal(int2(-1, -1)) * 0.0625;
        smoothed += GetVal(int2(-1,  1)) * 0.0625;
        smoothed += GetVal(int2( 1, -1)) * 0.0625;
        smoothed += GetVal(int2( 1,  1)) * 0.0625;
        return smoothed;
    }
};


#endif
