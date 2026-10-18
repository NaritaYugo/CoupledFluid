using UnityEngine;
namespace FluidSimulation
{
    internal sealed class FluidCoupling
    {
        private readonly SimulationState state;
        public FluidCoupling(SimulationState state) { this.state = state; }

        public void Condense()
        {
            // Step 4: APIC → SWE 凝縮 (Condensation)
            // 水面に落下したAPIC粒子を消滅させ、運動量をSWEの中間バッファに書き込む
            state.apicCS.SetTexture(state.apicKernels.Condense, "TerrainHeightMap", state.terrainHeightMap);
            state.apicCS.SetBuffer(state.apicKernels.Condense, "_ActiveParticleList_R", state.buffers.activeParticleList);
            state.apicCS.SetBuffer(state.apicKernels.Condense, "_ActiveParticleCount", state.buffers.activeParticleCount);
            state.apicCS.SetTexture(state.apicKernels.Condense, "_SweState_R", state.textures.sweStateRead);
            state.apicCS.SetTexture(state.apicKernels.Condense, "_DeltaHInt", state.textures.deltaH);
            state.apicCS.SetTexture(state.apicKernels.Condense, "_DeltaHuInt", state.textures.deltaHu);
            state.apicCS.SetTexture(state.apicKernels.Condense, "_DeltaHvInt", state.textures.deltaHv);
            state.apicCS.SetBuffer(state.apicKernels.Condense, "_ApicParticle", state.buffers.apicParticle);
            state.apicCS.SetFloat("horizontal_momentum_transfer", state.settings.Coupling.HorizontalMomentumTransfer);
            state.apicCS.SetFloat("vertical_momentum_to_wave", state.settings.Coupling.VerticalMomentumTransfer);
            state.apicCS.DispatchIndirect(state.apicKernels.Condense, state.buffers.particleDispatchArgs);

        }

        public void Sublimate(Vector2Int tgSwe)
        {
            // Step 7: SWE → APIC 昇華 (Sublimation)
            // 波が激しくなった領域のSWEの体積を削り、APIC粒子をスポーンさせる
            state.sweCS.SetFloat("fr_threshold", state.settings.Coupling.FroudeThreshold);
            state.sweCS.SetFloat("grad_threshold", state.settings.Coupling.GradientThreshold);
            state.sweCS.SetFloat("laplacian_threshold", state.settings.Coupling.LaplacianThreshold);
            state.sweCS.SetFloat("conversion_rate_multiplier", state.settings.Coupling.SublimationRate);
            state.sweCS.SetFloat("push_z_multiplier", state.settings.Coupling.VerticalVelocityMultiplier);
            state.sweCS.SetFloat("splash_velocity_multiplier", state.settings.Coupling.SplashVelocityMultiplier);
            state.sweCS.SetInt("max_particles", state.settings.Domain.ParticleCapacity);
            state.sweCS.SetTexture(state.sweKernels.Sublimate, "_SweState_R", state.textures.sweStateRead);
            state.sweCS.SetTexture(state.sweKernels.Sublimate, "_SweState_W", state.textures.sweStateWrite);
            state.sweCS.SetBuffer(state.sweKernels.Sublimate, "_ApicParticle", state.buffers.apicParticle);
            state.sweCS.SetBuffer(state.sweKernels.Sublimate, "_ParticleCounter", state.buffers.particleCounter);
            state.sweCS.Dispatch(state.sweKernels.Sublimate, tgSwe.x, tgSwe.y, 1);
            state.SwapSweBuffers();

        }
    }
}
