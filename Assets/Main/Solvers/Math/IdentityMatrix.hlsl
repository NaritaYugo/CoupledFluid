#ifndef IDENTITY_MATRIX_HLSL
#define IDENTITY_MATRIX_HLSL

// 略記用の3次元単位行列
// for (int x = 0; x < 3; ++x) と、I3[x]を組み合わせることで、x成分について書けば3成分書いたことになる
int3 I3x = int3(1, 0, 0);
int3 I3y = int3(0, 1, 0);
int3 I3z = int3(0, 0, 1);
static const int3x3 I3 = {I3x, I3y, I3z};

#endif

