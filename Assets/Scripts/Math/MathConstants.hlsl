#ifndef MATH_CONSTANTS_HLSL
#define MATH_CONSTANTS_HLSL

#ifndef PI
    #define PI 3.14159265359
#endif

// 略記用の単位行列
// for (int x = 0; x < 3; ++x) と、I3[x]を組み合わせることで、x成分について書けば3成分書いたことになる
static const int3 I3x = int3(1, 0, 0);
static const int3 I3y = int3(0, 1, 0);
static const int3 I3z = int3(0, 0, 1);
static const int3x3 I3 = {I3x, I3y, I3z};

static const int2 I2x = int2(1, 0);
static const int2 I2y = int2(0, 1);
static const int2x2 I2 = {I2x, I2y};

#endif

