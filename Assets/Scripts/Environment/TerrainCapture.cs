using System;
using UnityEngine;
namespace FluidSimulation
{
    internal sealed class TerrainCapture : IDisposable
    {
        private readonly SimulationState state;
        private const int UploadStripWidth = 8;
        private Texture2D shiftedTerrain, rowUpload, columnUpload;
        private float[] rowHeights, columnHeights;
        public TerrainCapture(SimulationState state) { this.state = state; }
        private bool isSweInitialized = false;

        public void Initialize()
        {
            int width = state.sweGridRes.x, height = state.sweGridRes.y;
            state.terrainHeightMap = CreateHeightTexture(width, height, "Terrain height map");
            shiftedTerrain = CreateHeightTexture(width, height, "Shifted terrain height map");
            // 高さのキャッシュはGPUだけに保持する。CopyTextureでCPU側の古い画像を参照させない。
            state.terrainHeightMap.Apply(false, true);
            shiftedTerrain.Apply(false, true);
            rowUpload = CreateHeightTexture(width, Mathf.Min(UploadStripWidth, height), "Terrain row upload");
            columnUpload = CreateHeightTexture(Mathf.Min(UploadStripWidth, width), height, "Terrain column upload");
            rowHeights = new float[rowUpload.width * rowUpload.height];
            columnHeights = new float[columnUpload.width * columnUpload.height];
        }

        private static Texture2D CreateHeightTexture(int width, int height, string name)
        {
            return new Texture2D(width, height, TextureFormat.RFloat, false)
            {
                name = name,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
        }

        public void Update(Vector3 targetPosition)
        {
            Vector3 gridCenter = targetPosition;
            float targetBaseX = gridCenter.x - state.sweGridRes.x * state.dxSwe * 0.5f;
            float targetBaseZ = gridCenter.z - state.sweGridRes.y * state.dxSwe * 0.5f;

            int shiftCellsX = Mathf.RoundToInt((targetBaseX - state.worldOffset.x) / state.dxSwe);
            int shiftCellsY = Mathf.RoundToInt((targetBaseZ - state.worldOffset.y) / state.dxSwe);

            Vector2 nextWorldOffset = state.worldOffset + new Vector2(shiftCellsX * state.dxSwe, shiftCellsY * state.dxSwe);

            if (!isSweInitialized)
                state.worldOffset = nextWorldOffset;

            // グリッドが1セル以上移動した場合のみ、情報をシフト（スクロール）させる
            if (isSweInitialized && (shiftCellsX != 0 || shiftCellsY != 0))
            {
                state.worldOffset = nextWorldOffset;
                ShiftTerrainHeight(shiftCellsX, shiftCellsY);

                state.sweCS.SetInts("shift_amount", new int[] { shiftCellsX, shiftCellsY });
                state.sweCS.SetVector("_WorldOffset", state.worldOffset);

                if (state.fftOcean != null && state.fftOcean.IsReady)
                {
                    state.sweCS.SetTexture(state.sweKernels.ShiftSweGrid, "FFT_DispLOD0", state.fftOcean.GetDisplacement(0));
                    state.sweCS.SetTexture(state.sweKernels.ShiftSweGrid, "FFT_DispLOD1", state.fftOcean.GetDisplacement(1));
                    state.sweCS.SetTexture(state.sweKernels.ShiftSweGrid, "FFT_DispLOD2", state.fftOcean.GetDisplacement(2));
                    state.sweCS.SetFloat("FFT_Size0", state.fftOcean.GetDomainSize(0));
                    state.sweCS.SetFloat("FFT_Size1", state.fftOcean.GetDomainSize(1));
                    state.sweCS.SetFloat("FFT_Size2", state.fftOcean.GetDomainSize(2));
                }

                state.sweCS.SetTexture(state.sweKernels.ShiftSweGrid, "TerrainHeightMap", state.terrainHeightMap);
                state.sweCS.SetTexture(state.sweKernels.ShiftSweGrid, "_SweStateRead", state.textures.sweStateRead);
                state.sweCS.SetTexture(state.sweKernels.ShiftSweGrid, "_SweStateWrite", state.textures.sweStateWrite);
                state.sweCS.Dispatch(state.sweKernels.ShiftSweGrid, (state.sweGridRes.x + 7) / 8, (state.sweGridRes.y + 7) / 8, 1);
                state.SwapSweBuffers();
            }

            if (!isSweInitialized)
            {
                CaptureRegion(state.terrainHeightMap, new RectInt(0, 0, state.sweGridRes.x, state.sweGridRes.y), false);
                state.sweCS.SetVector("_WorldOffset", state.worldOffset);

                state.sweCS.SetTexture(state.sweKernels.InitSwe, "TerrainHeightMap", state.terrainHeightMap);
                state.sweCS.SetTexture(state.sweKernels.InitSwe, "_SweStateWrite", state.textures.sweStateWrite);
                if (state.fftOcean != null && state.fftOcean.IsReady)
                {
                    state.sweCS.SetTexture(state.sweKernels.InitSwe, "FFT_DispLOD0", state.fftOcean.GetDisplacement(0));
                    state.sweCS.SetTexture(state.sweKernels.InitSwe, "FFT_DispLOD1", state.fftOcean.GetDisplacement(1));
                    state.sweCS.SetTexture(state.sweKernels.InitSwe, "FFT_DispLOD2", state.fftOcean.GetDisplacement(2));
                }
                state.sweCS.Dispatch(state.sweKernels.InitSwe, (state.sweGridRes.x + 7) / 8, (state.sweGridRes.y + 7) / 8, 1);

                state.SwapSweBuffers();
                isSweInitialized = true;
            }
        }

        private void ShiftTerrainHeight(int shiftX, int shiftY)
        {
            int width = state.sweGridRes.x, height = state.sweGridRes.y;
            if (shiftX <= -width || shiftX >= width || shiftY <= -height || shiftY >= height)
            {
                // テレポートなどで重なりがなくなった場合は全体を取得する。
                CaptureRegion(shiftedTerrain, new RectInt(0, 0, width, height), false);
            }
            else
            {
                // 新しいセル(x,y)には、以前のセル(x+shiftX,y+shiftY)が対応する。
                var retained = new RectInt(Mathf.Max(0, -shiftX), Mathf.Max(0, -shiftY),
                    width - Mathf.Abs(shiftX), height - Mathf.Abs(shiftY));
                Graphics.CopyTexture(state.terrainHeightMap, 0, 0, retained.x + shiftX, retained.y + shiftY,
                    retained.width, retained.height, shiftedTerrain, 0, 0, retained.x, retained.y);

                // 行を全幅で取得し、列は残った行の範囲だけを取得する。斜め移動の角を二重に読まない。
                var rows = new RectInt(0, shiftY > 0 ? retained.yMax : 0, width, height - retained.height);
                var columns = new RectInt(shiftX > 0 ? retained.xMax : 0, retained.y,
                    width - retained.width, retained.height);
                CaptureRegion(shiftedTerrain, rows, false);
                CaptureRegion(shiftedTerrain, columns, true);
            }
            (state.terrainHeightMap, shiftedTerrain) = (shiftedTerrain, state.terrainHeightMap);
        }

        // 細い転送用テクスチャを使い回し、新しく見えた地形だけをCPUからGPUへ送る。
        private void CaptureRegion(Texture2D destination, RectInt region, bool columns)
        {
            Texture2D upload = columns ? columnUpload : rowUpload;
            float[] heights = columns ? columnHeights : rowHeights;
            for (int y = region.yMin; y < region.yMax; y += upload.height)
            for (int x = region.xMin; x < region.xMax; x += upload.width)
            {
                int width = Mathf.Min(upload.width, region.xMax - x);
                int height = Mathf.Min(upload.height, region.yMax - y);
                for (int row = 0; row < height; row++)
                for (int column = 0; column < width; column++)
                    heights[row * upload.width + column] = SampleHeight(x + column, y + row);
                upload.SetPixelData(heights, 0);
                upload.Apply(false, false);
                Graphics.CopyTexture(upload, 0, 0, 0, 0, width, height, destination, 0, 0, x, y);
            }
        }

        private float SampleHeight(int x, int y)
        {
            float worldX = state.worldOffset.x + (x + 0.5f) * state.dxSwe;
            float worldZ = state.worldOffset.y + (y + 0.5f) * state.dxSwe;
            // 上空から真下へレイを飛ばし、シミュレーションの底より浅い地形だけを扱う。
            Vector3 rayStart = new(worldX, 1000f, worldZ);
            float lowestBed = -SimulationState.MaxInitialWaterDepth;
            if (Physics.Raycast(rayStart, Vector3.down, out RaycastHit hit, 2000f, state.terrainLayer))
                return Mathf.Max(hit.point.y, lowestBed);
            return lowestBed;
        }

        public void Dispose()
        {
            if (state.terrainHeightMap != null) UnityEngine.Object.Destroy(state.terrainHeightMap);
            if (shiftedTerrain != null) UnityEngine.Object.Destroy(shiftedTerrain);
            if (rowUpload != null) UnityEngine.Object.Destroy(rowUpload);
            if (columnUpload != null) UnityEngine.Object.Destroy(columnUpload);
            state.terrainHeightMap = null;
            shiftedTerrain = rowUpload = columnUpload = null;
            rowHeights = columnHeights = null;
        }
    }
}
