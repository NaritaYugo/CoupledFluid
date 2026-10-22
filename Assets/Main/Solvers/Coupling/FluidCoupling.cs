using UnityEngine;
namespace FluidSimulation
{
    internal sealed class FluidCoupling
    {
        private readonly SimulationState state;
        public FluidCoupling(SimulationState state) { this.state = state; }

        public void Condense()
        {
            // 手順4: APIC → SWE 凝縮
            // 水面に落下したAPIC粒子を消滅させ、運動量をSWEの中間バッファに書き込む
            state.apicCS.SetTexture(state.apicKernels.Condense, "TerrainHeightMap", state.terrainHeightMap);
            state.apicCS.SetBuffer(state.apicKernels.Condense, "_ActiveParticleListRead", state.buffers.activeParticleList);
            state.apicCS.SetBuffer(state.apicKernels.Condense, "_ActiveParticleCount", state.buffers.activeParticleCount);
            state.apicCS.SetTexture(state.apicKernels.Condense, "_SweStateRead", state.textures.sweStateRead);
            state.apicCS.SetTexture(state.apicKernels.Condense, "_DeltaHScaled", state.textures.deltaH);
            state.apicCS.SetTexture(state.apicKernels.Condense, "_DeltaHuScaled", state.textures.deltaHu);
            state.apicCS.SetTexture(state.apicKernels.Condense, "_DeltaHvScaled", state.textures.deltaHv);
            state.apicCS.SetBuffer(state.apicKernels.Condense, "_ApicParticle", state.buffers.apicParticle);
            state.apicCS.SetFloat("_HorizontalMomentumTransfer", state.settings.Coupling.HorizontalMomentumTransfer);
            state.apicCS.SetFloat("_VerticalMomentumToWave", state.settings.Coupling.VerticalMomentumTransfer);
            state.apicCS.DispatchIndirect(state.apicKernels.Condense, state.buffers.particleDispatchArgs);

        }

        public void Sublimate(Vector2Int tgSwe)
        {
            // 手順7: SWE → APIC 昇華
            // 波が激しくなった領域のSWEの体積を削り、APIC粒子をスポーンさせる
            state.sweCS.SetFloat("_FroudeThreshold", state.settings.Coupling.FroudeThreshold);
            state.sweCS.SetFloat("_GradThreshold", state.settings.Coupling.GradientThreshold);
            state.sweCS.SetFloat("_LaplacianThreshold", state.settings.Coupling.LaplacianThreshold);
            state.sweCS.SetFloat("_ConversionRateMultiplier", state.settings.Coupling.SublimationRate);
            state.sweCS.SetFloat("_PushZMultiplier", state.settings.Coupling.VerticalVelocityMultiplier);
            state.sweCS.SetFloat("_SplashVelocityMultiplier", state.settings.Coupling.SplashVelocityMultiplier);
            state.sweCS.SetTexture(state.sweKernels.Sublimate, "_SweStateRead", state.textures.sweStateRead);
            state.sweCS.SetTexture(state.sweKernels.Sublimate, "_SweStateWrite", state.textures.sweStateWrite);
            state.sweCS.SetBuffer(state.sweKernels.Sublimate, "_ApicParticle", state.buffers.apicParticle);
            state.sweCS.SetBuffer(state.sweKernels.Sublimate, "_ParticleCounter", state.buffers.particleCounter);
            state.sweCS.Dispatch(state.sweKernels.Sublimate, tgSwe.x, tgSwe.y, 1);
            state.SwapSweBuffers();

        }
    }
}
