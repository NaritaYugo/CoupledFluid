static const float PI = 3.14159265359;

struct _int3x3 {
    int3 x;
    int3 y;
    int3 z;
};

// 3次元単位行列
static const _int3x3 I3 = {int3(1, 0, 0), int3(0, 1, 0), int3(0, 0, 1)};
