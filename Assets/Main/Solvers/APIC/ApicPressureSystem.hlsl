// Fluid-specific assembly only. PCG/Jacobi know nothing about these cell types.

// _PressureCellType is declared by APICSolver.compute. 0 = air, 1 = solid, 2 = fluid.
RWStructuredBuffer<float4> _PressureCoefficients; // diagonal, +x, +y, +z.
float _PressureDiagonalShift;

[numthreads(8, 8, 8)]
void ClassifyPressureCells(uint3 id : SV_DispatchThreadID) {
    if (any(id >= (uint3)_ApicGridRes)) return;

    uint index = FlattenIndex(id);
    if (IsObstacle(id)) {
        _PressureCellType[index] = 1;
    } else if (_ApicMassInt[index] > 0) {
        _PressureCellType[index] = 2;
    } else {
        _PressureCellType[index] = 0;
    }
}

[numthreads(8, 8, 8)]
void BuildPressureMatrix(uint3 id : SV_DispatchThreadID) {
    if (any(id >= (uint3)_ApicGridRes)) return;

    uint index = FlattenIndex(id);
    if (_PressureCellType[index] != 2) {
        _PressureCoefficients[index] = float4(1, 0, 0, 0); // Inactive unknown: x = 0.
        _ApicDivergence[index] = 0;
        return;
    }

    float diagonal = _PressureDiagonalShift;
    float3 positive = 0;
    int3 offsets[6] = {
        int3(1, 0, 0), int3(-1, 0, 0),
        int3(0, 1, 0), int3(0, -1, 0),
        int3(0, 0, 1), int3(0, 0, -1)
    };

    [unroll]
    for (int face = 0; face < 6; face++) {
        int3 neighbour = (int3)id + offsets[face];

        // Outside and solid: homogeneous Neumann (no pressure difference across face).
        if (any(neighbour < 0) || any(neighbour >= (int3)_ApicGridRes)) continue;

        uint kind = _PressureCellType[FlattenIndex(neighbour)];
        if (kind == 1) continue;

        diagonal += 1; // Air: Dirichlet x = 0; fluid: symmetric -1 edge.
        if (kind == 2) {
            if (face == 0) positive.x = -1;
            if (face == 2) positive.y = -1;
            if (face == 4) positive.z = -1;
        }
    }

    _PressureCoefficients[index] = float4(diagonal, positive);
}
