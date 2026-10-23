#ifndef APIC_ACTIVE_GRID_INCLUDED
#define APIC_ACTIVE_GRID_INCLUDED

RWTexture3D<uint> _GridTileMask;
RWTexture2D<uint4> _GridTiles;
RWStructuredBuffer<uint> _GridWorkArgs;
RWStructuredBuffer<uint> _GridTileCount;
int3 _GridTileSize;
#if !defined(GRID_WORK_ACTIVE)
uint _GridTilesWidth;
#endif

// APICをアクティブなグリッドのみで回すための処理

// P2Gの8点の支持域に加え、圧力分類と面の投影が読む隣接セルも含める
void MarkActiveGrid(float3 gridPosition) {
    int3 first = max((int3)floor(gridPosition - 0.5f) - 1, 0) / 8;
    int3 last = min((int3)floor(gridPosition) + 2, (int3)_ApicGridRes) / 8;
    [loop] for (int z = first.z; z <= last.z; ++z)
    [loop] for (int y = first.y; y <= last.y; ++y)
    [loop] for (int x = first.x; x <= last.x; ++x) {
        int3 tile = int3(x, y, z);
        // 同じタイルへ粒子が集中しても、既に立った印にはアトミック演算を繰り返さない。
        if (_GridTileMask[tile] == 0) InterlockedOr(_GridTileMask[tile], 1);
    }
}

[numthreads(8, 8, 8)]
void ClearGridWork(uint3 id : SV_DispatchThreadID) {
    if (all(id < (uint3)_GridTileSize)) _GridTileMask[id] = 0;
    if (all(id == 0)) _GridTileCount[0] = 0;
}

[numthreads(8, 8, 8)]
void CompactGridTiles(uint3 id : SV_DispatchThreadID) {
    if (any(id >= (uint3)_GridTileSize) || _GridTileMask[id] == 0) return;
    uint index;
    InterlockedAdd(_GridTileCount[0], 1, index);
    _GridTiles[uint2(index % _GridTilesWidth, index / _GridTilesWidth)] = uint4(id * 8, 0);
}

[numthreads(1, 1, 1)]
void FinishGridWork(uint3 id : SV_DispatchThreadID) {
    uint tiles = _GridTileCount[0];
    _GridWorkArgs[6] = tiles;
    _GridWorkArgs[0] = tiles;
    _GridWorkArgs[1] = 1;
    _GridWorkArgs[2] = 1;
    _GridWorkArgs[3] = tiles * 2;
    _GridWorkArgs[4] = 1;
    _GridWorkArgs[5] = 1;
}

#endif
