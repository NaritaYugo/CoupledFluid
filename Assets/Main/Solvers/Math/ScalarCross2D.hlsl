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

    void Set(int2 relPos, float v) {
        val[(relPos.y + 1) * 3 + (relPos.x + 1)] = v;
    }

    float Get(int2 relPos) {
        return val[(relPos.y + 1) * 3 + (relPos.x + 1)];
    }

    float GetSmoothedVal() {
        float smoothed = 0;
        // 中央1/4
        smoothed += Get(int2( 0,  0)) * 0.25;

        // 上下左右1/8
        smoothed += Get(int2( 1,  0)) * 0.125;
        smoothed += Get(int2(-1,  0)) * 0.125;
        smoothed += Get(int2( 0,  1)) * 0.125;
        smoothed += Get(int2( 0, -1)) * 0.125;

        // 対角1/16
        smoothed += Get(int2(-1, -1)) * 0.0625;
        smoothed += Get(int2(-1,  1)) * 0.0625;
        smoothed += Get(int2( 1, -1)) * 0.0625;
        smoothed += Get(int2( 1,  1)) * 0.0625;
        return smoothed;
    }

    float2 Gradient(float dx) {
        float2 grad;
        grad.x = Get(int2(1, 0)) - Get(int2(-1, 0));
        grad.y = Get(int2(0, 1)) - Get(int2(0, -1));
        return grad / (2 * dx);
    }

    float Laplacian(float dx) {
        float sum = Get(int2(-1, 0)) + Get(int2(1, 0)) + Get(int2(0, -1)) + Get(int2(0, 1));
        return (sum - 4 * Get(int2(0, 0))) / (dx * dx);
    }
};

struct Float2_3x3 {
    float2 val[9];

    void Set(int2 relPos, float2 v) {
        val[(relPos.y + 1) * 3 + (relPos.x + 1)] = v;
    }

    float2 Get(int2 relPos) {
        return val[(relPos.y + 1) * 3 + (relPos.x + 1)];
    }

    float2 GetSmoothedVal() {
        float2 smoothed = 0;
        // 中央1/4
        smoothed += Get(int2( 0,  0)) * 0.25;

        // 上下左右1/8
        smoothed += Get(int2( 1,  0)) * 0.125;
        smoothed += Get(int2(-1,  0)) * 0.125;
        smoothed += Get(int2( 0,  1)) * 0.125;
        smoothed += Get(int2( 0, -1)) * 0.125;

        // 対角1/16
        smoothed += Get(int2(-1, -1)) * 0.0625;
        smoothed += Get(int2(-1,  1)) * 0.0625;
        smoothed += Get(int2( 1, -1)) * 0.0625;
        smoothed += Get(int2( 1,  1)) * 0.0625;
        return smoothed;
    }
};

struct SweConserved_3x3 {
    SweConserved val[9];

    void Set(int2 relPos, SweConserved v) {
        val[(relPos.y + 1) * 3 + (relPos.x + 1)] = v;
    }

    SweConserved Get(int2 relPos) {
        return val[(relPos.y + 1) * 3 + (relPos.x + 1)];
    }
};

struct SweConserved_1x5 {
    SweConserved val[5];

    void Set(int offset, SweConserved value) {
        val[offset + 2] = value;
    }

    SweConserved Get(int offset) {
        return val[offset + 2];
    }

    SweConserved diff(int id1, int id2) {
        SweConserved U1 = Get(id1);
        SweConserved U2 = Get(id2);
        SweConserved res = {U1.h - U2.h, U1.mom - U2.mom};
        return res;
    }
};

struct Float_1x5 {
    float val[5];

    void Set(int offset, float value) {
        val[offset + 2] = value;
    }

    float Get(int offset) {
        return val[offset + 2];
    }
};

struct Float2_1x5 {
    float2 val[5];

    void Set(int offset, float2 value) {
        val[offset + 2] = value;
    }

    float2 Get(int offset) {
        return val[offset + 2];
    }
};

#endif
