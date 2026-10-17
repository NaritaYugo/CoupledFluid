using UnityEngine;
namespace FluidSimulation
{
    internal sealed class ApicSolver
    {
        private readonly SimulationState state;
        public ApicSolver(SimulationState state) { this.state = state; }

        public void BindWaves()
        {
            if (state.fftOcean != null && state.fftOcean.IsReady)
            {
                int[] apicFFTKernels = { state.apicKernels.BuildActiveList, state.apicKernels.Condense, state.apicKernels.Divergence };
                foreach (var k in apicFFTKernels)
                {
                    state.apicCS.SetTexture(k, "FFT_DispLOD0", state.fftOcean.GetDisplacement(0));
                    state.apicCS.SetTexture(k, "FFT_DispLOD1", state.fftOcean.GetDisplacement(1));
                    state.apicCS.SetTexture(k, "FFT_DispLOD2", state.fftOcean.GetDisplacement(2));
                    state.apicCS.SetFloat("FFT_Size0", state.fftOcean.GetDomainSize(0));
                    state.apicCS.SetFloat("FFT_Size1", state.fftOcean.GetDomainSize(1));
                    state.apicCS.SetFloat("FFT_Size2", state.fftOcean.GetDomainSize(2));
                }
            }

        }

        public void ClearGrid(Vector3Int tgApic)
        {
            int clearGrid = state.apicKernels.ClearApicGrid;
            int clearVelocity = state.apicKernels.ClearApicVelocities;
            int clearBuffers = state.apicKernels.ClearApicBuffers;
            BindAccumulationTextures(clearGrid);
            BindVelocityTextures(clearVelocity);
            state.apicCS.SetBuffer(clearBuffers, "_ApicMassInt", state.buffers.apicGridMass);
            state.apicCS.SetBuffer(clearBuffers, "_ApicVelIntX", state.buffers.apicGridVelX);
            state.apicCS.SetBuffer(clearBuffers, "_ApicVelIntY", state.buffers.apicGridVelY);
            state.apicCS.SetBuffer(clearBuffers, "_ApicVelIntZ", state.buffers.apicGridVelZ);
            state.apicCS.SetBuffer(clearBuffers, "_ApicDivergence", state.buffers.apicDivergence);
            state.apicCS.SetBuffer(clearBuffers, "_ApicPressure_W", state.buffers.apicPressureWrite);
            state.apicCS.Dispatch(state.apicKernels.ClearApicGrid,
                (state.apicGridRes.x + 8) / 8, (state.apicGridRes.z + 8) / 8,
                (state.apicGridRes.y + 8) / 8);
            state.apicCS.Dispatch(clearVelocity,
                (state.apicGridRes.x + 8) / 8, (state.apicGridRes.z + 8) / 8,
                (state.apicGridRes.y + 8) / 8);
            state.apicCS.Dispatch(clearBuffers, tgApic.x, tgApic.y, tgApic.z);

        }

        public void Advect(int tgParticles)
        {
            // Step 2: 生存粒子のリスト構築と間接ディスパッチ(DispatchIndirect)の準備
            // 無駄な計算を省くため、生きているAPIC粒子だけを抽出する
            state.buffers.activeParticleList.SetCounterValue(0);
            state.apicCS.SetBuffer(state.apicKernels.BuildActiveList, "_ApicParticle", state.buffers.apicParticle);
            state.apicCS.SetBuffer(state.apicKernels.BuildActiveList, "_ActiveParticleList_W", state.buffers.activeParticleList);
            state.apicCS.SetInt("max_particles", state.settings.Domain.ParticleCapacity);
            state.apicCS.Dispatch(state.apicKernels.BuildActiveList, tgParticles, 1, 1);

            ComputeBuffer.CopyCount(state.buffers.activeParticleList, state.buffers.activeParticleCount, 0);
            ComputeBuffer.CopyCount(state.buffers.activeParticleList, state.buffers.particleDispatchArgs, 0);
            state.apicCS.SetBuffer(state.apicKernels.SetupDispatchArgs, "_ParticleDispatchArgs", state.buffers.particleDispatchArgs);
            state.apicCS.Dispatch(state.apicKernels.SetupDispatchArgs, 1, 1, 1);

            // Step 3: APIC粒子の移流 (Advect)
            // 粒子を速度に従って移動させ、地形等との衝突判定を行う
            state.apicCS.SetBuffer(state.apicKernels.Advect, "_ActiveParticleList_R", state.buffers.activeParticleList);
            state.apicCS.SetBuffer(state.apicKernels.Advect, "_ActiveParticleCount", state.buffers.activeParticleCount);
            state.apicCS.SetBuffer(state.apicKernels.Advect, "_ApicParticle", state.buffers.apicParticle);
            state.apicCS.SetTexture(state.apicKernels.Advect, "TerrainHeightMap", state.terrainHeightMap);
            state.apicCS.DispatchIndirect(state.apicKernels.Advect, state.buffers.particleDispatchArgs);

        }

        public void BuildVelocityAndDivergence(Vector3Int tgApic)
        {
            BindAccumulationTextures(state.apicKernels.P2G);
            // Step 8: APIC P2G (Particle to Grid)
            // 粒子の持つ質量と運動量を、圧力計算用の3Dグリッドに転写する
            state.apicCS.SetBuffer(state.apicKernels.P2G, "_ActiveParticleList_R", state.buffers.activeParticleList);
            state.apicCS.SetBuffer(state.apicKernels.P2G, "_ActiveParticleCount", state.buffers.activeParticleCount);
            state.apicCS.SetBuffer(state.apicKernels.P2G, "_ApicParticleRead", state.buffers.apicParticle);
            state.apicCS.DispatchIndirect(state.apicKernels.P2G, state.buffers.particleDispatchArgs);

            // Step 9: APIC 速度の正規化と発散(Divergence)計算
            // グリッドの速度を質量で割り、非圧縮性流体のための発散を計算する
            state.apicCS.SetBuffer(state.apicKernels.NormalizeVel, "_ApicMassInt", state.buffers.apicGridMass);
            BindAccumulationReads(state.apicKernels.NormalizeVel);
            BindVelocityTextures(state.apicKernels.NormalizeVel);
            state.apicCS.SetTexture(state.apicKernels.NormalizeVel, "TerrainHeightMap", state.terrainHeightMap);
            state.apicCS.Dispatch(state.apicKernels.NormalizeVel,
                (state.apicGridRes.x + 8) / 8, (state.apicGridRes.z + 8) / 8,
                (state.apicGridRes.y + 8) / 8);

            state.apicCS.SetTexture(state.apicKernels.Divergence, "TerrainHeightMap", state.terrainHeightMap);
            BindVelocityReads(state.apicKernels.Divergence);
            state.apicCS.SetBuffer(state.apicKernels.Divergence, "_ApicVelIntX", state.buffers.apicGridVelX);
            state.apicCS.SetBuffer(state.apicKernels.Divergence, "_ApicVelIntY", state.buffers.apicGridVelY);
            state.apicCS.SetBuffer(state.apicKernels.Divergence, "_ApicVelIntZ", state.buffers.apicGridVelZ);
            state.apicCS.SetBuffer(state.apicKernels.Divergence, "_ApicDivergence", state.buffers.apicDivergence);
            state.apicCS.SetBuffer(state.apicKernels.Divergence, "_ApicMassInt", state.buffers.apicGridMass);
            state.apicCS.SetBuffer(state.apicKernels.Divergence, "_SweState_R", state.buffers.sweStateRead);
            state.apicCS.Dispatch(state.apicKernels.Divergence, tgApic.x, tgApic.y, tgApic.z);

        }

        public void TransferToParticles()
        {
            BindVelocityReads(state.apicKernels.G2P);
            // Step 12: APIC G2P (Grid to Particle)
            // 計算された圧力から速度場を修正し、粒子の速度とアフィン行列を更新する
            state.apicCS.SetBuffer(state.apicKernels.G2P, "_ActiveParticleList_R", state.buffers.activeParticleList);
            state.apicCS.SetBuffer(state.apicKernels.G2P, "_ActiveParticleCount", state.buffers.activeParticleCount);
            state.apicCS.SetBuffer(state.apicKernels.G2P, "_ApicParticle", state.buffers.apicParticle);
            state.apicCS.SetTexture(state.apicKernels.G2P, "TerrainHeightMap", state.terrainHeightMap);
            state.apicCS.DispatchIndirect(state.apicKernels.G2P, state.buffers.particleDispatchArgs);

        }

        private void BindAccumulationTextures(int kernel)
        {
            var textures = state.textures;
            var shader = state.apicCS;
            shader.SetTexture(kernel, "_ApicCellMass", textures.cellMass);
            shader.SetTexture(kernel, "_ApicXMomentum", textures.xMomentum);
            shader.SetTexture(kernel, "_ApicYMomentum", textures.yMomentum);
            shader.SetTexture(kernel, "_ApicZMomentum", textures.zMomentum);
            shader.SetTexture(kernel, "_ApicXWeight", textures.xWeight);
            shader.SetTexture(kernel, "_ApicYWeight", textures.yWeight);
            shader.SetTexture(kernel, "_ApicZWeight", textures.zWeight);
        }

        private void BindAccumulationReads(int kernel)
        {
            var textures = state.textures;
            var shader = state.apicCS;
            shader.SetTexture(kernel, "_ApicCellMassRead", textures.cellMass);
            shader.SetTexture(kernel, "_ApicXMomentumRead", textures.xMomentum);
            shader.SetTexture(kernel, "_ApicYMomentumRead", textures.yMomentum);
            shader.SetTexture(kernel, "_ApicZMomentumRead", textures.zMomentum);
            shader.SetTexture(kernel, "_ApicXWeightRead", textures.xWeight);
            shader.SetTexture(kernel, "_ApicYWeightRead", textures.yWeight);
            shader.SetTexture(kernel, "_ApicZWeightRead", textures.zWeight);
        }

        private void BindVelocityTextures(int kernel)
        {
            var textures = state.textures;
            var shader = state.apicCS;
            shader.SetTexture(kernel, "_ApicXVelocity", textures.xVelocity);
            shader.SetTexture(kernel, "_ApicYVelocity", textures.yVelocity);
            shader.SetTexture(kernel, "_ApicZVelocity", textures.zVelocity);
        }

        private void BindVelocityReads(int kernel)
        {
            var textures = state.textures;
            var shader = state.apicCS;
            shader.SetTexture(kernel, "_ApicXVelocityRead", textures.xVelocity);
            shader.SetTexture(kernel, "_ApicYVelocityRead", textures.yVelocity);
            shader.SetTexture(kernel, "_ApicZVelocityRead", textures.zVelocity);
        }
    }
}
