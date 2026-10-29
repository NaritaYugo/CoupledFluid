using UnityEngine;
namespace FluidSimulation
{
    internal sealed class ApicSolver
    {
        private readonly SimulationState state;
        private bool gridInitialized;
        public ApicSolver(SimulationState state)
        {
            this.state = state;
            var shader = state.apicCS;
            var kernels = state.apicKernels;
            var work = state.apicWork;
            foreach (int kernel in new[] { kernels.ClearApicGrid, kernels.ClearApicVelocities,
                kernels.ClearPressureGrid, kernels.NormalizeVel, kernels.Divergence,
                kernels.ClassifyPressureCells, kernels.BuildPressureMatrix, kernels.ProjectFaces })
                work.Bind(shader, kernel);
            shader.SetInts("_GridTileSize", work.TileSize.x, work.TileSize.y, work.TileSize.z);
            shader.SetTexture(kernels.P2G, "_GridTileMask", work.TileMask);
            foreach (int kernel in new[] { kernels.ClearGridWork, kernels.CompactGridTiles })
            {
                shader.SetTexture(kernel, "_GridTileMask", work.TileMask);
                shader.SetBuffer(kernel, "_GridTileCount", work.Counter);
            }
            shader.SetTexture(kernels.CompactGridTiles, "_GridTiles", work.Tiles);
            shader.SetBuffer(kernels.FinishGridWork, "_GridWorkArgs", work.Arguments);
            shader.SetBuffer(kernels.FinishGridWork, "_GridTileCount", work.Counter);
        }

        internal bool GridInitialized => gridInitialized;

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
            int clearPressure = state.apicKernels.ClearPressureGrid;
            BindAccumulationTextures(clearGrid);
            BindVelocityTextures(clearVelocity);
            state.apicCS.SetTexture(clearPressure, "_ApicDivergence", state.textures.divergence);
            state.apicCS.SetTexture(clearPressure, "_ApicRawDivergence", state.textures.rawDivergence);
            state.apicCS.SetTexture(clearPressure, "_ApicPressureWrite", state.textures.pressure);
            state.apicCS.SetTexture(clearPressure, "_PressureCellType", state.textures.pressureCellType);
            if (!gridInitialized)
            {
                // 未使用領域も最初だけ明示的にゼロにする。以降は前回の活動タイルを消去する。
                state.apicCS.DisableKeyword("GRID_WORK_ACTIVE");
                state.apicCS.Dispatch(clearGrid, (state.apicGridRes.x + 8) / 8,
                    (state.apicGridRes.z + 8) / 8, (state.apicGridRes.y + 8) / 8);
                state.apicCS.Dispatch(clearVelocity, (state.apicGridRes.x + 8) / 8,
                    (state.apicGridRes.z + 8) / 8, (state.apicGridRes.y + 8) / 8);
                state.apicCS.Dispatch(clearPressure, tgApic.x, tgApic.y, tgApic.z);
                state.apicCS.EnableKeyword("GRID_WORK_ACTIVE");
                gridInitialized = true;
            }
            else
            {
                state.apicWork.Dispatch(state.apicCS, clearGrid);
                state.apicWork.Dispatch(state.apicCS, clearVelocity);
                state.apicWork.Dispatch(state.apicCS, clearPressure);
            }
            var tiles = state.apicWork.TileSize;
            state.apicCS.Dispatch(state.apicKernels.ClearGridWork,
                (tiles.x + 7) / 8, (tiles.y + 7) / 8, (tiles.z + 7) / 8);
        }

        public void Advect(int tgParticles)
        {
            using (state.gpuTimings.Measure(SimulationGpuTimings.Stage.ApicActiveList))
            {
                // 手順2: 生存粒子のリスト構築と間接ディスパッチの準備
                // 無駄な計算を省くため、生きているAPIC粒子だけを抽出する
                state.buffers.activeParticleList.SetCounterValue(0);
                state.apicCS.SetBuffer(state.apicKernels.BuildActiveList, "_ApicParticle", state.buffers.apicParticle);
                state.apicCS.SetBuffer(state.apicKernels.BuildActiveList, "_ActiveParticleListWrite", state.buffers.activeParticleList);
                state.apicCS.SetInt("max_particles", state.settings.Domain.ParticleCapacity);
                state.apicCS.Dispatch(state.apicKernels.BuildActiveList, tgParticles, 1, 1);

                ComputeBuffer.CopyCount(state.buffers.activeParticleList, state.buffers.activeParticleCount, 0);
                ComputeBuffer.CopyCount(state.buffers.activeParticleList, state.buffers.particleDispatchArgs, 0);
                state.apicCS.SetBuffer(state.apicKernels.SetupDispatchArgs, "_ParticleDispatchArgs", state.buffers.particleDispatchArgs);
                state.apicCS.SetBuffer(state.apicKernels.SetupDispatchArgs, "_ParticleDrawArgs", state.buffers.particleDrawArgs);
                state.apicCS.Dispatch(state.apicKernels.SetupDispatchArgs, 1, 1, 1);
            }

            using (state.gpuTimings.Measure(SimulationGpuTimings.Stage.ApicParticleAdvect))
            {
                // 手順3: APIC粒子の移流
                // 粒子を速度に従って移動させ、地形等との衝突判定を行う
                state.apicCS.SetBuffer(state.apicKernels.Advect, "_ActiveParticleListRead", state.buffers.activeParticleList);
                state.apicCS.SetBuffer(state.apicKernels.Advect, "_ActiveParticleCount", state.buffers.activeParticleCount);
                state.apicCS.SetBuffer(state.apicKernels.Advect, "_ApicParticle", state.buffers.apicParticle);
                state.apicCS.SetTexture(state.apicKernels.Advect, "TerrainHeightMap", state.terrainHeightMap);
                state.apicCS.DispatchIndirect(state.apicKernels.Advect, state.buffers.particleDispatchArgs);
            }
        }

        public void BuildVelocityAndDivergence(Vector3Int tgApic)
        {
            using (state.gpuTimings.Measure(SimulationGpuTimings.Stage.ApicScatter))
            {
                BindAccumulationTextures(state.apicKernels.P2G);
                // 手順8: APICのP2G
                // 粒子の持つ質量と運動量を、圧力計算用の3Dグリッドに転写する
                state.apicCS.SetBuffer(state.apicKernels.P2G, "_ActiveParticleListRead", state.buffers.activeParticleList);
                state.apicCS.SetBuffer(state.apicKernels.P2G, "_ActiveParticleCount", state.buffers.activeParticleCount);
                state.apicCS.SetBuffer(state.apicKernels.P2G, "_ApicParticleRead", state.buffers.apicParticle);
                state.apicCS.DispatchIndirect(state.apicKernels.P2G, state.buffers.particleDispatchArgs);
            }

            using (state.gpuTimings.Measure(SimulationGpuTimings.Stage.ApicTileBuild))
            {
                // P2Gで印を付けたタイルを詰め、今フレームの格子・線形代数の間接引数を作る。
                var tiles = state.apicWork.TileSize;
                state.apicCS.Dispatch(state.apicKernels.CompactGridTiles,
                    (tiles.x + 7) / 8, (tiles.y + 7) / 8, (tiles.z + 7) / 8);
                state.apicCS.Dispatch(state.apicKernels.FinishGridWork, 1, 1, 1);
            }

            using (state.gpuTimings.Measure(SimulationGpuTimings.Stage.ApicGridVelocity))
            {
                // 手順9: APIC速度の正規化と発散の計算
                // グリッドの速度を質量で割り、非圧縮性流体のための発散を計算する
                BindAccumulationReads(state.apicKernels.NormalizeVel, false);
                BindVelocityTextures(state.apicKernels.NormalizeVel);
                state.apicCS.SetTexture(state.apicKernels.NormalizeVel, "TerrainHeightMap", state.terrainHeightMap);
                state.apicWork.Dispatch(state.apicCS, state.apicKernels.NormalizeVel);

                state.apicCS.SetTexture(state.apicKernels.Divergence, "TerrainHeightMap", state.terrainHeightMap);
                BindVelocityReads(state.apicKernels.Divergence);
                state.apicCS.SetTexture(state.apicKernels.Divergence, "_ApicCellMassRead", state.textures.cellMass);
                state.apicCS.SetTexture(state.apicKernels.Divergence, "_ApicDivergence", state.textures.divergence);
                state.apicCS.SetTexture(state.apicKernels.Divergence, "_ApicRawDivergence", state.textures.rawDivergence);
                state.apicCS.SetTexture(state.apicKernels.Divergence, "_SweStateRead", state.textures.sweStateRead);
                state.apicWork.Dispatch(state.apicCS, state.apicKernels.Divergence);
            }
        }

        public void TransferToParticles()
        {
            BindVelocityReads(state.apicKernels.G2P);
            // 手順12: APICのG2P
            // 計算された圧力から速度場を修正し、粒子の速度とアフィン行列を更新する
            state.apicCS.SetBuffer(state.apicKernels.G2P, "_ActiveParticleListRead", state.buffers.activeParticleList);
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

        private void BindAccumulationReads(int kernel, bool includeMass = true)
        {
            var textures = state.textures;
            var shader = state.apicCS;
            if (includeMass) shader.SetTexture(kernel, "_ApicCellMassRead", textures.cellMass);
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
