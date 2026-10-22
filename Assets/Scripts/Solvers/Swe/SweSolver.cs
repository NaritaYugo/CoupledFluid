using UnityEngine;
namespace FluidSimulation
{
    internal sealed class SweSolver : System.IDisposable
    {
        private readonly SimulationState state;
        private readonly SweTimeStep timeStep;
        public SweSolver(SimulationState state)
        {
            this.state = state;
            timeStep = new SweTimeStep(state);
            state.sweCS.SetTexture(state.sweKernels.ClearIntermediates, "_DeltaHScaled", state.textures.deltaH);
            state.sweCS.SetTexture(state.sweKernels.ClearIntermediates, "_DeltaHuScaled", state.textures.deltaHu);
            state.sweCS.SetTexture(state.sweKernels.ClearIntermediates, "_DeltaHvScaled", state.textures.deltaHv);
        }

        public int PrepareTimeStep(float frameDeltaTime, WaterInteraction interaction)
        {
            float inputVelocityIncrease = interaction.Active
                ? interaction.Velocity.magnitude * Mathf.Abs(state.settings.Interaction.Force) * frameDeltaTime : 0;
            int substeps = timeStep.GetSubsteps(frameDeltaTime, inputVelocityIncrease);
            int referenceSubsteps = SweTimeStep.GetReferenceSubsteps(frameDeltaTime, state.dxSwe);
            state.sweCS.SetFloat("_dtSwe", frameDeltaTime / substeps);
            state.sweCS.SetFloat("_dtSublimation", frameDeltaTime / referenceSubsteps);
            state.sweCS.SetFloat("_SweSpongeStepScale", (float)referenceSubsteps / substeps);
            return substeps;
        }

        public void ClearTransfers(Vector2Int tgSwe)
        {
            // 手順1: バッファの初期化・クリア
            state.sweCS.Dispatch(state.sweKernels.ClearIntermediates, tgSwe.x, tgSwe.y, 1);

        }

        public void ApplyTransfersAndInteraction(Vector2Int tgSwe, int mouseActive)
        {
            // 手順5: SWEに凝縮・マウス操作を反映
            // 中間バッファに溜まった凝縮の衝撃やマウスの力をSWE本体のステートに反映する
            state.sweCS.SetTexture(state.sweKernels.ApplyCondensation, "_SweStateRead", state.textures.sweStateRead);
            state.sweCS.SetTexture(state.sweKernels.ApplyCondensation, "_SweStateWrite", state.textures.sweStateWrite);
            state.sweCS.SetTexture(state.sweKernels.ApplyCondensation, "_DeltaHScaled", state.textures.deltaH);
            state.sweCS.SetTexture(state.sweKernels.ApplyCondensation, "_DeltaHuScaled", state.textures.deltaHu);
            state.sweCS.SetTexture(state.sweKernels.ApplyCondensation, "_DeltaHvScaled", state.textures.deltaHv);
            state.sweCS.Dispatch(state.sweKernels.ApplyCondensation, tgSwe.x, tgSwe.y, 1);
            state.SwapSweBuffers();

            if (mouseActive == 1)
            {
                state.sweCS.SetTexture(state.sweKernels.InteractSwe, "_SweStateRead", state.textures.sweStateRead);
                state.sweCS.SetTexture(state.sweKernels.InteractSwe, "_SweStateWrite", state.textures.sweStateWrite);
                state.sweCS.Dispatch(state.sweKernels.InteractSwe, tgSwe.x, tgSwe.y, 1);
                state.SwapSweBuffers();
            }
        }

        public void Advance(Vector2Int tgSwe, int subSteps)
        {
            // 手順6: SWEのサブサイクリング更新
            // 高速な波の伝播を安定させるため、細かいタイムステップで複数回更新する
            state.sweCS.SetTexture(state.sweKernels.UpdateSwe, "TerrainHeightMap", state.terrainHeightMap);
            state.sweCS.SetTexture(state.sweKernels.Sublimate, "TerrainHeightMap", state.terrainHeightMap);
            state.sweCS.SetTexture(state.sweKernels.UpdateSwe, "_SweOpticsWrite", state.textures.sweOptics);

            bool hasFft = state.fftOcean != null && state.fftOcean.IsReady;
            state.sweCS.SetInt("_HasFftOptics", hasFft ? 1 : 0);
            if (hasFft)
            {
                state.sweCS.SetTexture(state.sweKernels.UpdateSwe, "FFT_DispLOD0", state.fftOcean.GetDisplacement(0));
                state.sweCS.SetTexture(state.sweKernels.UpdateSwe, "FFT_DispLOD1", state.fftOcean.GetDisplacement(1));
                state.sweCS.SetTexture(state.sweKernels.UpdateSwe, "FFT_DispLOD2", state.fftOcean.GetDisplacement(2));
                state.sweCS.SetFloat("FFT_Size0", state.fftOcean.GetDomainSize(0));
                state.sweCS.SetFloat("FFT_Size1", state.fftOcean.GetDomainSize(1));
                state.sweCS.SetFloat("FFT_Size2", state.fftOcean.GetDomainSize(2));
            }
            else
            {
                state.sweCS.SetTexture(state.sweKernels.UpdateSwe, "FFT_DispLOD0", Texture2D.blackTexture);
                state.sweCS.SetTexture(state.sweKernels.UpdateSwe, "FFT_DispLOD1", Texture2D.blackTexture);
                state.sweCS.SetTexture(state.sweKernels.UpdateSwe, "FFT_DispLOD2", Texture2D.blackTexture);
                state.sweCS.SetFloat("FFT_Size0", 1f);
                state.sweCS.SetFloat("FFT_Size1", 1f);
                state.sweCS.SetFloat("FFT_Size2", 1f);
            }
            state.sweCS.SetInt("_WriteSweOptics", 0);
            for (int i = 0; i < subSteps; i++)
            {
                if (i == subSteps - 1) state.sweCS.SetInt("_WriteSweOptics", 1);
                state.sweCS.SetTexture(state.sweKernels.UpdateSwe, "_SweStateRead", state.textures.sweStateRead);
                state.sweCS.SetTexture(state.sweKernels.UpdateSwe, "_SweStateWrite", state.textures.sweStateWrite);
                state.sweCS.Dispatch(state.sweKernels.UpdateSwe, tgSwe.x, tgSwe.y, 1);
                state.SwapSweBuffers();
            }
            timeStep.Measure(tgSwe);
        }

        public void Dispose() => timeStep.Dispose();
    }
}
