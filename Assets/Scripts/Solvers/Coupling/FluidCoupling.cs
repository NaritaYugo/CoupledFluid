using UnityEngine;
namespace FluidSimulation
{
    internal sealed class FluidCoupling
    {
        private readonly SimulationState state;
        public FluidCoupling(SimulationState state) { this.state = state; }

        public void Condense()
        {
            // APIC → SWE 凝縮
            // 水面に戻ったAPIC粒子の体積と水平運動量をSWEへ全量移す
            state.apicCS.SetTexture(state.apicKernels.Condense, "TerrainHeightMap", state.terrainHeightMap);
            state.apicCS.SetBuffer(state.apicKernels.Condense, "_ActiveParticleListRead", state.buffers.activeParticleList);
            state.apicCS.SetBuffer(state.apicKernels.Condense, "_ActiveParticleCount", state.buffers.activeParticleCount);
            state.apicCS.SetTexture(state.apicKernels.Condense, "_SweStateRead", state.textures.sweStateRead);
            state.apicCS.SetTexture(state.apicKernels.Condense, "_DeltaHScaled", state.textures.deltaH);
            state.apicCS.SetTexture(state.apicKernels.Condense, "_DeltaHuScaled", state.textures.deltaHu);
            state.apicCS.SetTexture(state.apicKernels.Condense, "_DeltaHvScaled", state.textures.deltaHv);
            state.apicCS.SetBuffer(state.apicKernels.Condense, "_ApicParticle", state.buffers.apicParticle);
            state.apicCS.DispatchIndirect(state.apicKernels.Condense, state.buffers.particleDispatchArgs);

        }

        public void Sublimate(Vector2Int tgSwe)
        {
            // SWE → APIC 昇華
            // 波が激しくなった領域のSWEの体積を削り、APIC粒子をスポーンさせる
            int begin = state.sweKernels.BeginSublimation;
            state.sweCS.SetBuffer(begin, "_ApicParticle", state.buffers.apicParticle);
            state.sweCS.SetBuffer(begin, "_ParticleCounter", state.buffers.particleCounter);
            state.sweCS.Dispatch(begin, 1, 1, 1);

            state.sweCS.SetFloat("_FroudeThreshold", state.settings.Coupling.FroudeThreshold);
            state.sweCS.SetFloat("_GradThreshold", state.settings.Coupling.GradientThreshold);
            state.sweCS.SetFloat("_LaplacianThreshold", state.settings.Coupling.LaplacianThreshold);
            state.sweCS.SetFloat("_ConversionRateMultiplier", state.settings.Coupling.SublimationRate);
            state.sweCS.SetFloat("_TargetParticleVolume", state.settings.Coupling.TargetParticleVolume);
            state.sweCS.SetInt("_MaxSublimationParticlesPerCell", state.settings.Coupling.MaxSublimationParticlesPerCell);
            state.sweCS.SetTexture(state.sweKernels.Sublimate, "_SweStateRead", state.textures.sweStateRead);
            state.sweCS.SetTexture(state.sweKernels.Sublimate, "_SweStateWrite", state.textures.sweStateWrite);
            state.sweCS.SetBuffer(state.sweKernels.Sublimate, "_ApicParticle", state.buffers.apicParticle);
            state.sweCS.SetBuffer(state.sweKernels.Sublimate, "_ParticleCounter", state.buffers.particleCounter);
            state.sweCS.Dispatch(state.sweKernels.Sublimate, tgSwe.x, tgSwe.y, 1);
            state.SwapSweBuffers();

        }
    }
}
