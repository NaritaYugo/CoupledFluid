#ifndef SWE_TILE_INCLUDED
#define SWE_TILE_INCLUDED

// 更新する8×8セルと、MUSCLの再構築に必要な周囲2セルを共有する。
// 元のテクスチャと同じ精度・境界クランプを使い、数値計算の式は変えない。
groupshared float4 sweTileState[12 * 12];
groupshared float sweTileBed[12 * 12];

void LoadSweTile(int2 origin, uint groupIndex) {
    for (uint i = groupIndex; i < 12 * 12; i += 64) {
        int2 cell = origin + int2(i % 12, i / 12) - 2;
        cell = clamp(cell, 0, _SweGridRes - 1);
        sweTileState[i] = _SweStateRead.Load(int3(cell, 0));
        sweTileBed[i] = TerrainHeightMap.Load(int3(cell, 0)).r;
    }
    GroupMemoryBarrierWithGroupSync();
}

float4 SweTileState(int2 cell) {
    return sweTileState[cell.y * 12 + cell.x];
}

float SweTileBed(int2 cell) {
    return sweTileBed[cell.y * 12 + cell.x];
}

#endif
