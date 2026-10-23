using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace FluidSimulation
{
    // 格子の確保範囲は固定したまま、処理対象のタイルと間接引数だけをGPU上で更新する。
    internal sealed class GpuGridWork : IDisposable
    {
        public Vector3Int Size { get; }
        public Vector3Int TileSize { get; }
        public int MaxVectorGroups { get; }
        internal RenderTexture TileMask { get; }
        internal RenderTexture Tiles { get; }
        internal ComputeBuffer Arguments { get; }
        internal ComputeBuffer Counter { get; }
        private bool disposed;

        public GpuGridWork(Vector3Int size)
        {
            if (size.x < 1 || size.y < 1 || size.z < 1) throw new ArgumentOutOfRangeException(nameof(size));
            Size = size;
            // スタッガード格子の最外面（座標がsizeになる面）まで含める。
            TileSize = new Vector3Int((size.x + 8) / 8, (size.y + 8) / 8, (size.z + 8) / 8);
            int tiles = checked(TileSize.x * TileSize.y * TileSize.z);
            MaxVectorGroups = checked(tiles * 2);
            if (MaxVectorGroups > 65535) throw new ArgumentOutOfRangeException(nameof(size), "活動タイルの間接ディスパッチ数がGPUの上限を超えます。");
            try
            {
                TileMask = GpuTextureFactory.Create(TileSize, GraphicsFormat.R32_UInt, "APIC active tile mask");
                int width = Mathf.Min(tiles, 1024);
                Tiles = GpuTextureFactory.Create(new Vector2Int(width, (tiles + width - 1) / width),
                    GraphicsFormat.R32G32B32A32_UInt, "Active grid tile origins");
                Counter = new ComputeBuffer(1, sizeof(uint));
                Counter.SetData(new uint[] { 0 });
                Arguments = new ComputeBuffer(7, sizeof(uint), ComputeBufferType.IndirectArguments);
                Arguments.SetData(new uint[] { 0, 1, 1, 0, 1, 1, 0 });
            }
            catch { Dispose(); throw; }
        }

        internal void Bind(ComputeShader shader, int kernel, bool coordinates = true)
        {
            shader.EnableKeyword("GRID_WORK_ACTIVE");
            shader.SetBuffer(kernel, "_GridWorkArgsRead", Arguments);
            if (!coordinates) return;
            shader.SetInt("_GridTilesWidth", Tiles.width);
            shader.SetTexture(kernel, "_GridTilesRead", Tiles);
        }

        internal void Dispatch(ComputeShader shader, int kernel, bool vector = false)
            => shader.DispatchIndirect(kernel, Arguments, vector ? 3u * sizeof(uint) : 0u);

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Arguments?.Release(); Counter?.Release();
            if (TileMask != null) { TileMask.Release(); UnityEngine.Object.Destroy(TileMask); }
            if (Tiles != null) { Tiles.Release(); UnityEngine.Object.Destroy(Tiles); }
        }
    }
}
