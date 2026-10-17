using UnityEngine;
namespace FluidSimulation
{
    internal sealed class PcgPressureSolver
    {
        private readonly SimulationState state;
        private static readonly uint[] Zero = { 0 };
        public PcgPressureSolver(SimulationState state) { this.state = state; }
        public void Solve(Vector3Int tgApic)
        {
            state.buffers.pcgDotResult.SetData(Zero);
            state.apicCS.SetBuffer(state.apicKernels.BuildDiag, "_ApicMassInt", state.buffers.apicGridMass);
            state.apicCS.SetBuffer(state.apicKernels.BuildDiag, "_PcgPrecon", state.buffers.pcgPrecon);
            state.apicCS.SetTexture(state.apicKernels.BuildDiag, "TerrainHeightMap", state.terrainHeightMap);
            state.apicCS.SetBuffer(state.apicKernels.BuildDiag, "_SweState_R", state.buffers.sweStateRead);
            state.apicCS.Dispatch(state.apicKernels.BuildDiag, tgApic.x, tgApic.y, tgApic.z);

            state.apicCS.SetTexture(state.apicKernels.InitCG, "TerrainHeightMap", state.terrainHeightMap);
            state.apicCS.SetBuffer(state.apicKernels.InitCG, "_ApicMassInt", state.buffers.apicGridMass);
            state.apicCS.SetBuffer(state.apicKernels.InitCG, "_ApicDivergence", state.buffers.apicDivergence);
            state.apicCS.SetBuffer(state.apicKernels.InitCG, "_ApicPressure_W", state.buffers.apicPressureWrite);
            state.apicCS.SetBuffer(state.apicKernels.InitCG, "_PcgR", state.buffers.pcgR);
            state.apicCS.SetBuffer(state.apicKernels.InitCG, "_PcgP", state.buffers.pcgP);
            state.apicCS.SetBuffer(state.apicKernels.InitCG, "_PcgQ", state.buffers.pcgQ);
            state.apicCS.SetBuffer(state.apicKernels.InitCG, "_PcgPrecon", state.buffers.pcgPrecon);
            state.apicCS.Dispatch(state.apicKernels.InitCG, tgApic.x, tgApic.y, tgApic.z);

            state.apicCS.SetTexture(state.apicKernels.DotProductPrecon, "TerrainHeightMap", state.terrainHeightMap);
            state.apicCS.SetBuffer(state.apicKernels.DotProductPrecon, "_ApicMassInt", state.buffers.apicGridMass);
            state.apicCS.SetBuffer(state.apicKernels.DotProductPrecon, "_PcgR", state.buffers.pcgR);
            state.apicCS.SetBuffer(state.apicKernels.DotProductPrecon, "_PcgPrecon", state.buffers.pcgPrecon);
            state.apicCS.SetBuffer(state.apicKernels.DotProductPrecon, "_PcgDotResult", state.buffers.pcgDotResult);
            state.apicCS.Dispatch(state.apicKernels.DotProductPrecon, tgApic.x, tgApic.y, tgApic.z);

            state.apicCS.SetBuffer(state.apicKernels.InitRTr, "_PcgDotResult", state.buffers.pcgDotResult);
            state.apicCS.SetBuffer(state.apicKernels.InitRTr, "_PcgScalars", state.buffers.pcgScalars);
            state.apicCS.Dispatch(state.apicKernels.InitRTr, 1, 1, 1);

            // =========================================================
            // Step 11: APIC 圧力ポアソン方程式の反復計算 (PCGループ)
            // 質量保存を満たすための圧力を求める(最も負荷が高いステップ)
            // =========================================================
            for (int i = 0; i < state.settings.Pressure.Iterations; i++)
            {
                state.apicCS.SetBuffer(state.apicKernels.ApplyA, "_ApicMassInt", state.buffers.apicGridMass);
                state.apicCS.SetBuffer(state.apicKernels.ApplyA, "_PcgP", state.buffers.pcgP);
                state.apicCS.SetBuffer(state.apicKernels.ApplyA, "_PcgQ", state.buffers.pcgQ);
                state.apicCS.SetTexture(state.apicKernels.ApplyA, "TerrainHeightMap", state.terrainHeightMap);
                state.apicCS.SetBuffer(state.apicKernels.ApplyA, "_SweState_R", state.buffers.sweStateRead);
                state.apicCS.Dispatch(state.apicKernels.ApplyA, tgApic.x, tgApic.y, tgApic.z);

                state.apicCS.SetTexture(state.apicKernels.DotProductGeneric, "TerrainHeightMap", state.terrainHeightMap);
                state.apicCS.SetBuffer(state.apicKernels.DotProductGeneric, "_ApicMassInt", state.buffers.apicGridMass);
                state.apicCS.SetBuffer(state.apicKernels.DotProductGeneric, "_PcgP", state.buffers.pcgP);
                state.apicCS.SetBuffer(state.apicKernels.DotProductGeneric, "_PcgQ", state.buffers.pcgQ);
                state.apicCS.SetBuffer(state.apicKernels.DotProductGeneric, "_PcgDotResult", state.buffers.pcgDotResult);
                state.apicCS.Dispatch(state.apicKernels.DotProductGeneric, tgApic.x, tgApic.y, tgApic.z);

                state.apicCS.SetBuffer(state.apicKernels.CalculateAlpha, "_PcgDotResult", state.buffers.pcgDotResult);
                state.apicCS.SetBuffer(state.apicKernels.CalculateAlpha, "_PcgScalars", state.buffers.pcgScalars);
                state.apicCS.Dispatch(state.apicKernels.CalculateAlpha, 1, 1, 1);

                state.apicCS.SetTexture(state.apicKernels.UpdatePR, "TerrainHeightMap", state.terrainHeightMap);
                state.apicCS.SetBuffer(state.apicKernels.UpdatePR, "_ApicMassInt", state.buffers.apicGridMass);
                state.apicCS.SetBuffer(state.apicKernels.UpdatePR, "_ApicPressure_W", state.buffers.apicPressureWrite);
                state.apicCS.SetBuffer(state.apicKernels.UpdatePR, "_PcgP", state.buffers.pcgP);
                state.apicCS.SetBuffer(state.apicKernels.UpdatePR, "_PcgQ", state.buffers.pcgQ);
                state.apicCS.SetBuffer(state.apicKernels.UpdatePR, "_PcgR", state.buffers.pcgR);
                state.apicCS.SetBuffer(state.apicKernels.UpdatePR, "_PcgScalars", state.buffers.pcgScalars);
                state.apicCS.Dispatch(state.apicKernels.UpdatePR, tgApic.x, tgApic.y, tgApic.z);

                state.apicCS.SetBuffer(state.apicKernels.DotProductPrecon, "_ApicMassInt", state.buffers.apicGridMass);
                state.apicCS.SetBuffer(state.apicKernels.DotProductPrecon, "_PcgR", state.buffers.pcgR);
                state.apicCS.SetBuffer(state.apicKernels.DotProductPrecon, "_PcgPrecon", state.buffers.pcgPrecon);
                state.apicCS.SetBuffer(state.apicKernels.DotProductPrecon, "_PcgDotResult", state.buffers.pcgDotResult);
                state.apicCS.Dispatch(state.apicKernels.DotProductPrecon, tgApic.x, tgApic.y, tgApic.z);

                state.apicCS.SetBuffer(state.apicKernels.CalculateBeta, "_PcgDotResult", state.buffers.pcgDotResult);
                state.apicCS.SetBuffer(state.apicKernels.CalculateBeta, "_PcgScalars", state.buffers.pcgScalars);
                state.apicCS.Dispatch(state.apicKernels.CalculateBeta, 1, 1, 1);

                state.apicCS.SetTexture(state.apicKernels.UpdateD, "TerrainHeightMap", state.terrainHeightMap);
                state.apicCS.SetBuffer(state.apicKernels.UpdateD, "_ApicMassInt", state.buffers.apicGridMass);
                state.apicCS.SetBuffer(state.apicKernels.UpdateD, "_PcgP", state.buffers.pcgP);
                state.apicCS.SetBuffer(state.apicKernels.UpdateD, "_PcgR", state.buffers.pcgR);
                state.apicCS.SetBuffer(state.apicKernels.UpdateD, "_PcgPrecon", state.buffers.pcgPrecon);
                state.apicCS.SetBuffer(state.apicKernels.UpdateD, "_PcgScalars", state.buffers.pcgScalars);
                state.apicCS.Dispatch(state.apicKernels.UpdateD, tgApic.x, tgApic.y, tgApic.z);
            }

        }
    }
}

