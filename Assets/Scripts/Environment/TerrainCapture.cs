using System;
using UnityEngine;
namespace FluidSimulation
{
    internal sealed class TerrainCapture : IDisposable
    {
        private readonly SimulationState state;
        private float[] heights;
        public TerrainCapture(SimulationState state) { this.state = state; }
        private bool isSweInitialized = false;

        public void Initialize()
        {
            state.terrainHeightMap = new Texture2D(state.sweGridRes.x, state.sweGridRes.y, TextureFormat.RFloat, false)
            {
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
                CaptureTerrainHeight();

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
                CaptureTerrainHeight();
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

        private void CaptureTerrainHeight()
        {
            if (state.terrainHeightMap == null) return;
            heights ??= new float[state.sweGridRes.x * state.sweGridRes.y];
            float startX = state.worldOffset.x + state.dxSwe * 0.5f;
            float startZ = state.worldOffset.y + state.dxSwe * 0.5f;

            float waterSurfaceY = 0f;
            float maxSimulationDepth = SimulationState.MaxInitialWaterDepth;
            float lowestSimulationBedY = waterSurfaceY - maxSimulationDepth;

            for (int y = 0; y < state.sweGridRes.y; y++)
            {
                for (int x = 0; x < state.sweGridRes.x; x++)
                {
                    float worldX = startX + x * state.dxSwe;
                    float worldZ = startZ + y * state.dxSwe;
                    // 上空(Y=1000)から真下へレイを飛ばす
                    Vector3 rayStart = new(worldX, 1000f, worldZ);

                    if (Physics.Raycast(rayStart, Vector3.down, out RaycastHit hit, 2000f, state.terrainLayer))
                    {
                        // シミュレーションの底を突き抜けないように最大値を取る
                        heights[y * state.sweGridRes.x + x] = Mathf.Max(hit.point.y, lowestSimulationBedY);
                    }
                    else
                    {
                        heights[y * state.sweGridRes.x + x] = lowestSimulationBedY;
                    }
                }
            }
            state.terrainHeightMap.SetPixelData(heights, 0);
            state.terrainHeightMap.Apply();

        }

        public void Dispose()
        {
            if (state.terrainHeightMap != null) UnityEngine.Object.Destroy(state.terrainHeightMap);
            state.terrainHeightMap = null;
        }
    }
}
