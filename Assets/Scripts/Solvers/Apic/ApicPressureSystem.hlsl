// 流体の行列構築

#include "Assets/Scripts/Math/MathConstants.hlsl"
#include "Assets/Scripts/Solvers/Shared/CSCommon.hlsl"

RWTexture3D<float4> _PressureCoefficients; // 対角成分と正のx・y・z方向の結合
float _PressureDiagonalShift;

[numthreads(8, 8, 8)]
void ClassifyPressureCells(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID, uint3 local : SV_GroupThreadID) {
    id = GridDispatchCell(id, group, local);
    if (any(id >= (uint3)_ApicGridRes)) return;

    if (IsObstacle(id)) {
        _PressureCellType[id] = SOLID;
    } else if (_ApicCellMassRead.Load(int4(id, 0)) > 0) {
        _PressureCellType[id] = FLUID;
    } else {
        _PressureCellType[id] = AIR;
    }
}

[numthreads(8, 8, 8)]
void BuildPressureMatrix(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID, uint3 local : SV_GroupThreadID) {
    id = GridDispatchCell(id, group, local);
    if (any(id >= (uint3)_ApicGridRes)) return;

    if (_PressureCellTypeRead.Load(int4(id, 0)) != FLUID) {
        _PressureCoefficients[id] = float4(1, 0, 0, 0); // 無効な未知数は x = 0 に固定する
        _ApicDivergence[id] = 0;
        return;
    }

    float diagonal = _PressureDiagonalShift;
    float3 positive = 0;
    int3 offsets[6] = {I3x, -I3x, I3y, -I3y, I3z, -I3z};

    [unroll]
    for (int face = 0; face < 6; face++) {
        int3 neighbour = (int3)id + offsets[face];

        // 上端の外側は圧力0の空気として扱い、上向きの流出を許す。
        if (face == 4 && neighbour.z == (int)_ApicGridRes.z) {
            diagonal += 1;
            continue;
        }

        // 側面・下端と固体には同次Neumann条件を適用する。
        if (any(neighbour < 0) || any(neighbour >= (int3)_ApicGridRes)) continue;

        uint kind = _PressureCellTypeRead.Load(int4(neighbour, 0));
        if (kind == SOLID) continue;

        diagonal += 1; // 空気はDirichlet条件 x = 0、流体は対称な -1 の結合。
        if (kind == FLUID) {
            if (face == 0) positive.x = -1;
            if (face == 2) positive.y = -1;
            if (face == 4) positive.z = -1;
        }
    }

    _PressureCoefficients[id] = float4(diagonal, positive);
}
