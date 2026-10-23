#ifndef GRID_WORK_INCLUDED
#define GRID_WORK_INCLUDED

#if defined(GRID_WORK_ACTIVE)
// 8^3セルのタイル一覧。間接引数の最後に活動タイル数を置く。
uint _GridTilesWidth;
Texture2D<uint4> _GridTilesRead;
StructuredBuffer<uint> _GridWorkArgsRead;
uint3 GridTileOrigin(uint tile) {
    return _GridTilesRead.Load(int3(tile % _GridTilesWidth, tile / _GridTilesWidth, 0)).xyz;
}
#endif

uint GridWorkCount(uint denseCount) {
#if defined(GRID_WORK_ACTIVE)
    return _GridWorkArgsRead[6] * 512;
#else
    return denseCount;
#endif
}

uint3 GridDispatchCell(uint3 denseCell, uint3 group, uint3 local) {
#if defined(GRID_WORK_ACTIVE)
    return GridTileOrigin(group.x) + local;
#else
    return denseCell;
#endif
}

int3 GridVectorCell(uint i, int3 size) {
#if defined(GRID_WORK_ACTIVE)
    uint local = i % 512;
    return (int3)GridTileOrigin(i / 512) + int3(local % 8, (local / 8) % 8, local / 64);
#else
    return int3(i % size.x, (i / size.x) % size.y, i / (uint)(size.x * size.y));
#endif
}

bool ValidGridVectorCell(uint i, uint denseCount, int3 size, out int3 cell) {
    cell = 0;
    if (i >= GridWorkCount(denseCount)) return false;
    cell = GridVectorCell(i, size);
    return all(cell < size);
}

#endif
