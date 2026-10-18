using UnityEngine;
namespace FluidSimulation
{
    internal sealed class SweSolver
    {
        private readonly SimulationState state;
        public SweSolver(SimulationState state) { this.state = state; }

        public void ClearTransfers(Vector2Int tgSwe)
        {
            // Step 1: バッファの初期化・クリア
            state.sweCS.Dispatch(state.sweKernels.ClearIntermediates, tgSwe.x, tgSwe.y, 1);

        }

        public void ApplyTransfersAndInteraction(Vector2Int tgSwe, int mouseActive)
        {
            // Step 5: SWE 凝縮・マウスインタラクションの適用
            // 中間バッファに溜まった凝縮の衝撃やマウスの力をSWE本体のステートに反映する
            state.sweCS.SetTexture(state.sweKernels.ApplyCondensation, "_SweState_R", state.textures.sweStateRead);
            state.sweCS.SetTexture(state.sweKernels.ApplyCondensation, "_SweState_W", state.textures.sweStateWrite);
            state.sweCS.SetTexture(state.sweKernels.ApplyCondensation, "_DeltaHInt", state.textures.deltaH);
            state.sweCS.SetTexture(state.sweKernels.ApplyCondensation, "_DeltaHuInt", state.textures.deltaHu);
            state.sweCS.SetTexture(state.sweKernels.ApplyCondensation, "_DeltaHvInt", state.textures.deltaHv);
            state.sweCS.Dispatch(state.sweKernels.ApplyCondensation, tgSwe.x, tgSwe.y, 1);
            state.SwapSweBuffers();

            if (mouseActive == 1)
            {
                state.sweCS.SetTexture(state.sweKernels.InteractSwe, "_SweState_R", state.textures.sweStateRead);
                state.sweCS.SetTexture(state.sweKernels.InteractSwe, "_SweState_W", state.textures.sweStateWrite);
                state.sweCS.Dispatch(state.sweKernels.InteractSwe, tgSwe.x, tgSwe.y, 1);
                state.SwapSweBuffers();
            }

        }

        public void Advance(Vector2Int tgSwe, int subSteps)
        {
            // Step 6: SWE サブサイクリング更新
            // 高速な波の伝播を安定させるため、細かいタイムステップで複数回更新する
            state.sweCS.SetTexture(state.sweKernels.UpdateSwe, "TerrainHeightMap", state.terrainHeightMap);
            state.sweCS.SetTexture(state.sweKernels.Sublimate, "TerrainHeightMap", state.terrainHeightMap);

            if (state.fftOcean != null && state.fftOcean.IsReady)
            {
                state.sweCS.SetTexture(state.sweKernels.UpdateSwe, "FFT_DispLOD0", state.fftOcean.GetDisplacement(0));
                state.sweCS.SetTexture(state.sweKernels.UpdateSwe, "FFT_DispLOD1", state.fftOcean.GetDisplacement(1));
                state.sweCS.SetTexture(state.sweKernels.UpdateSwe, "FFT_DispLOD2", state.fftOcean.GetDisplacement(2));
                state.sweCS.SetFloat("FFT_Size0", state.fftOcean.GetDomainSize(0));
                state.sweCS.SetFloat("FFT_Size1", state.fftOcean.GetDomainSize(1));
                state.sweCS.SetFloat("FFT_Size2", state.fftOcean.GetDomainSize(2));
            }
            for (int i = 0; i < subSteps; i++)
            {
                state.sweCS.SetTexture(state.sweKernels.UpdateSwe, "_SweState_R", state.textures.sweStateRead);
                state.sweCS.SetTexture(state.sweKernels.UpdateSwe, "_SweState_W", state.textures.sweStateWrite);
                state.sweCS.Dispatch(state.sweKernels.UpdateSwe, tgSwe.x, tgSwe.y, 1);
                state.SwapSweBuffers();
            }

        }
    }
}
