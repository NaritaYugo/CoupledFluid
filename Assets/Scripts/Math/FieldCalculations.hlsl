#ifndef COUPLING_FLUID_APIC_GRID_FIELDS_INCLUDED
#define COUPLING_FLUID_APIC_GRID_FIELDS_INCLUDED

#include "Assets/Scripts/Math/MathConstants.hlsl"
#include "Assets/Scripts/Math/LinearSampler.hlsl"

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

// =============================================================================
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
    
    SweConserved_1x5 MinModGradient() {
        SweConserved_1x5 gradU = (SweConserved_1x5)0;
        gradU.Set(-1, MinMod(diff(-1, -2), diff(0, -1)));
        gradU.Set( 0, MinMod(diff( 0, -1), diff(1,  0)));
        gradU.Set( 1, MinMod(diff( 1,  0), diff(2,  1)));
        return gradU;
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
    
    Float2_1x5 MinModGradient() {
        Float2_1x5 gradV = (Float2_1x5)0;
        gradV.Set(-1, _MinMod(Get(-1) - Get(-2), Get(0) - Get(-1)));
        gradV.Set( 0, _MinMod(Get( 0) - Get(-1), Get(1) - Get( 0)));
        gradV.Set( 1, _MinMod(Get( 1) - Get( 0), Get(2) - Get( 1)));
        return gradV;
    }
};

// =============================================================================

// APICの格子座標はGetAPICOrigin()を原点とし、_dxApicを単位とする
// セル中心は(i + 0.5, j + 0.5, k + 0.5)。各面の位置はオフセットだけが異なり、
// 保存領域には端の面も含める。これらの型はSWEに依存しないため、呼び出す前にワールド座標を変換する

float3 GridPosition(float3 worldPosition, float3 gridOrigin, float cellSize) {
    return (worldPosition - gridOrigin) / cellSize;
}

// 整数テクスチャには質量と補間重みの積の総和を保存し、セルの占有判定に使う
// 各セル面の正規化重みは、それぞれ別に保持する
struct ScalarScatter3D {
    RWTexture3D<int> tex;
    int3 dimensions;
    float3 offset;

    void Add(float3 gridPosition, float value, float atomicScale) {
        float3 coordinate = gridPosition - offset;
        int3 baseIndex = (int3)floor(coordinate);
        float3 fraction = frac(coordinate);

        [unroll] for (int z = 0; z <= 1; z++)
        [unroll] for (int y = 0; y <= 1; y++)
        [unroll] for (int x = 0; x <= 1; x++) {
            int3 corner = int3(x, y, z);
            int3 index = baseIndex + corner;
            float weight = TrilinearWeight(fraction, corner);
            int fixedValue = (int)round(value * weight * atomicScale);
            if (fixedValue != 0)
                InterlockedAdd(tex[clamp(index, 0, dimensions - 1)], fixedValue);
        }
    }
};

// APICのP2Gではm*wとm*w*(v + C*(x_face-x_particle))をそれぞれ加算する
// Cと位置差は粒子の既存の表現に合わせ、格子単位で扱う
struct FaceScatter3D
{
    RWTexture3D<int> momentum;
    RWTexture3D<int> weight;
    int3 dimensions;
    float3 offset;
    int component;

    void Add(float3 gridPosition, float mass, float3 velocity,
        float3 affineRow, float weightScale, float momentumScale)
    {
        float3 coordinate = gridPosition - offset;
        int3 baseIndex = (int3)floor(coordinate);
        float3 fraction = frac(coordinate);

        [unroll] for (int z = 0; z <= 1; z++)
        [unroll] for (int y = 0; y <= 1; y++)
        [unroll] for (int x = 0; x <= 1; x++) {
            int3 corner = int3(x, y, z);
            int3 index = baseIndex + corner;
            float interpolationWeight = TrilinearWeight(fraction, corner);
            float weightedMass = mass * interpolationWeight;
            int fixedWeight = (int)round(weightedMass * weightScale);
            if (fixedWeight == 0) continue;

            int3 storageIndex = clamp(index, 0, dimensions - 1);
            float3 faceDisplacement = offset + storageIndex - gridPosition;
            float faceVelocity = velocity[component] + dot(affineRow, faceDisplacement);
            int fixedMomentum = (int)round(weightedMass * faceVelocity
                * momentumScale);
            InterlockedAdd(weight[storageIndex], fixedWeight);
            
            if (fixedMomentum != 0)
                InterlockedAdd(momentum[storageIndex], fixedMomentum);
        }
    }
};

struct FaceScatterField3D
{
    RWTexture3D<int> xMomentum, yMomentum, zMomentum;
    RWTexture3D<int> xWeight, yWeight, zWeight;
    int3 cellResolution;

    void Add(float3 gridPosition, float mass, float3 velocity,
        float3 affineX, float3 affineY, float3 affineZ, float weightScale, float momentumScale)
    {
        FaceScatter3D x = { xMomentum, xWeight,
            cellResolution + I3x, float3(0, 0.5, 0.5), 0 };
        FaceScatter3D y = { yMomentum, yWeight,
            cellResolution + I3y, float3(0.5, 0, 0.5), 1 };
        FaceScatter3D z = { zMomentum, zWeight,
            cellResolution + I3z, float3(0.5, 0.5, 0), 2 };

        x.Add(gridPosition, mass, velocity, affineX, weightScale, momentumScale);
        y.Add(gridPosition, mass, velocity, affineY, weightScale, momentumScale);
        z.Add(gridPosition, mass, velocity, affineZ, weightScale, momentumScale);
    }
};

struct ScalarField3D
{
    Texture3D<float> tex;
    int3 dimensions;
    float3 offset;

    float Get(int3 index)
    {
        return tex.Load(int4(clamp(index, 0, dimensions - 1), 0));
    }

    float Sample(float3 gridPosition)
    {
        return SampleTrilinear(tex, gridPosition - offset, dimensions);
    }

    void SampleAffine(float3 gridPosition, out float value, out float3 affineRow)
    {
        float3 coordinate = gridPosition - offset;
        int3 baseIndex = (int3)floor(coordinate);
        float3 fraction = frac(coordinate);
        value = 0;
        affineRow = 0;
        [unroll] for (int z = 0; z <= 1; z++)
        [unroll] for (int y = 0; y <= 1; y++)
        [unroll] for (int x = 0; x <= 1; x++) {
            int3 corner = int3(x, y, z);
            int3 index = baseIndex + corner;
            float weight = TrilinearWeight(fraction, corner);
            float sampleValue = Get(index);
            value += weight * sampleValue;
            // 線形重みでは二次モーメントが位置で変わるので、補間値の勾配を直接求める。
            affineRow += sampleValue * TrilinearGradientWeight(fraction, corner);
        }
    }
};

struct Float3Field3D
{
    Texture3D<float> x, y, z;
    int3 cellResolution;

    float3 Sample(float3 gridPosition)
    {
        // スタッガードぶんずらす
        ScalarField3D xField = { x, cellResolution + I3x, float3(0, 0.5, 0.5) };
        ScalarField3D yField = { y, cellResolution + I3y, float3(0.5, 0, 0.5) };
        ScalarField3D zField = { z, cellResolution + I3z, float3(0.5, 0.5, 0) };

        return float3(xField.Sample(gridPosition), yField.Sample(gridPosition),
            zField.Sample(gridPosition));
    }

    void SampleAffine(float3 gridPosition, out float3 velocity,
        out float3 affineX, out float3 affineY, out float3 affineZ)
    {
        ScalarField3D xField = { x, cellResolution + I3x, float3(0, 0.5, 0.5) };
        ScalarField3D yField = { y, cellResolution + I3y, float3(0.5, 0, 0.5) };
        ScalarField3D zField = { z, cellResolution + I3z, float3(0.5, 0.5, 0) };

        float vx, vy, vz;
        xField.SampleAffine(gridPosition, vx, affineX);
        yField.SampleAffine(gridPosition, vy, affineY);
        zField.SampleAffine(gridPosition, vz, affineZ);
        velocity = float3(vx, vy, vz);
    }

    float Divergence(int3 cell, float cellSize)
    {
        ScalarField3D xField = { x, cellResolution + I3x, float3(0, 0, 0) };
        ScalarField3D yField = { y, cellResolution + I3y, float3(0, 0, 0) };
        ScalarField3D zField = { z, cellResolution + I3z, float3(0, 0, 0) };
        
        return (xField.Get(cell + I3x) - xField.Get(cell)
            + yField.Get(cell + I3y) - yField.Get(cell)
            + zField.Get(cell + I3z) - zField.Get(cell)) / cellSize;
    }
};

#endif
