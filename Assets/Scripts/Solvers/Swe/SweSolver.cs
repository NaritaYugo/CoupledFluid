using UnityEngine;
namespace FluidSimulation
{
    internal sealed class SweSolver : System.IDisposable
    {
        private const int MaxFoamUpdatesPerFrame = 3;
        private readonly SimulationState state;
        private float stepDeltaTime;
        private readonly SweTimeStep timeStep;
        public SweTimeStep TimeStep => timeStep;
        public SweSolver(SimulationState state)
        {
            this.state = state;
            timeStep = new SweTimeStep(state);
            state.sweCS.SetTexture(state.sweKernels.ClearIntermediates, "_DeltaHScaled", state.textures.deltaH);
            state.sweCS.SetTexture(state.sweKernels.ClearIntermediates, "_DeltaHuScaled", state.textures.deltaHu);
            state.sweCS.SetTexture(state.sweKernels.ClearIntermediates, "_DeltaHvScaled", state.textures.deltaHv);
        }

        public WaterInteraction FilterInteraction(WaterInteraction interaction)
            => state.settings.Interaction.Force != 0 && interaction.IntersectsGrid(state.worldOffset,
                state.sweGridRes, state.dxSwe, state.settings.Interaction.Radius) ? interaction : default;

        public int PrepareTimeStep(float frameDeltaTime, WaterInteraction interaction)
        {
            float inputBlend = interaction.Active
                ? 1.0f - Mathf.Exp(-Mathf.Abs(state.settings.Interaction.Force) * frameDeltaTime) : 0;
            float targetSpeed = interaction.Active ? interaction.Velocity.magnitude : 0;
            state.sweCS.SetFloat("_MouseBlend", inputBlend);
            int substeps = timeStep.GetSubsteps(frameDeltaTime, targetSpeed, inputBlend);
            int referenceSubsteps = SweTimeStep.GetReferenceSubsteps(frameDeltaTime, state.dxSwe);
            stepDeltaTime = frameDeltaTime / substeps;
            state.sweCS.SetFloat("_dtSwe", stepDeltaTime);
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
            state.sweCS.SetTexture(state.sweKernels.UpdateSwe, "_SweFoamSourceWrite", state.textures.sweFoamSource);
            state.sweCS.SetTexture(state.sweKernels.UpdateFoam, "_SweFoamSourceRead", state.textures.sweFoamSource);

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
            int foamUpdates = Mathf.Min(MaxFoamUpdatesPerFrame, subSteps);
            int step = 0;
            state.sweCS.SetInt("_WriteSweOptics", 0);
            for (int foamStep = 0; foamStep < foamUpdates; foamStep++)
            {
                // 端数も含めて均等に区切り、泡の積分時間の合計を流体本体と一致させる。
                int firstStep = step;
                int endStep = (foamStep + 1) * subSteps / foamUpdates;
                float foamDeltaTime = (endStep - step) * stepDeltaTime;
                state.sweCS.SetInt("_ResetSweFoamSource", 1);
                for (; step < endStep; step++)
                {
                    if (step == subSteps - 1) state.sweCS.SetInt("_WriteSweOptics", 1);
                    if (step == firstStep + 1) state.sweCS.SetInt("_ResetSweFoamSource", 0);
                    DispatchState(state.sweKernels.UpdateSwe, tgSwe);
                }
                state.sweCS.SetFloat("_dtSweFoam", foamDeltaTime);
                DispatchState(state.sweKernels.UpdateFoam, tgSwe);
            }
            timeStep.Measure(tgSwe);
        }

        private void DispatchState(int kernel, Vector2Int groups)
        {
            state.sweCS.SetTexture(kernel, "_SweStateRead", state.textures.sweStateRead);
            state.sweCS.SetTexture(kernel, "_SweStateWrite", state.textures.sweStateWrite);
            state.sweCS.Dispatch(kernel, groups.x, groups.y, 1);
            state.SwapSweBuffers();
        }

        public void Dispose() => timeStep.Dispose();
    }
}
